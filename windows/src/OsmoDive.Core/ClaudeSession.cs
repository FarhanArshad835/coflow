using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using System.Runtime.CompilerServices;

namespace OsmoDive.Core;

/// <summary>Swap this to use another brain.</summary>
public interface IBrain
{
    /// <summary>
    /// Plans one turn and yields one step line at a time. Cancelling the token stops waiting for the answer.
    /// The sequence throws a <see cref="BrainError"/> for a failure the owner should hear about.
    /// </summary>
    IAsyncEnumerable<string> Lines(string turn, Glimpse? picture = null, CancellationToken cancellationToken = default);
    void Warm();
    void Stop();
    /// <summary>Drops a picture that is still part of the conversation.</summary>
    void Forget() { }
}

public sealed class BrainError : Exception
{
    public BrainError(string message) : base(message) { }
}

/// <summary>
/// A warm <c>claude.exe</c> process on the owner's own Claude Code login. It gets no
/// tools, no MCP servers and no settings: it can only return text.
/// </summary>
public sealed class ClaudeSession : IBrain, IDisposable
{
    private sealed class Request
    {
        public required string Turn { get; init; }
        public Glimpse? Picture { get; init; }
        public required ChannelWriter<string> Out { get; init; }
        public bool Finish(Exception? error = null) => error is null ? Out.TryComplete() : Out.TryComplete(error);
    }

    private readonly object gate = new();
    private readonly string model;
    private readonly bool quick;
    private readonly string folder;
    private readonly string system;
    private readonly string? executableOverride;
    private readonly List<Request> waiting = new();
    private Process? process;
    private StreamWriter? input;
    private string text = "";
    private int turns, turnId, answers;
    private long lastWord = Environment.TickCount64;
    private Request? reply;
    private bool busy, pictured, stale;

    public ClaudeSession(string model, bool quick, string folder, IEnumerable<string>? apps = null, string? executable = null)
    {
        this.model = model; this.quick = quick; this.folder = folder; executableOverride = executable;
        system = Prompt.Instructions(apps ?? Array.Empty<string>());
    }

    // ---- Finding claude.exe -------------------------------------------------------------------------------------

    /// <summary>
    /// The places to look for claude.exe, in order: the native installer's folder under the home folder, then each PATH entry.
    /// Pure, so tests can run it on any system. claude.cmd is never a candidate: cmd.exe cuts a command line at 8,191 characters
    /// and the system prompt alone is longer.
    /// </summary>
    public static List<string> Candidates(string home, string? pathVar, char separator = ';')
    {
        var list = new List<string>();
        if (!string.IsNullOrEmpty(home)) list.Add(Path.Combine(home, ".local", "bin", "claude.exe"));
        foreach (var raw in (pathVar ?? "").Split(separator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = raw.Trim().Trim('"');
            if (dir.Length > 0) list.Add(Path.Combine(dir, "claude.exe"));
        }
        return list.Distinct().ToList();
    }

    /// <summary>The same folders, looking for the .cmd wrapper only to tell the owner what to install.</summary>
    internal static List<string> CmdCandidates(string home, string? pathVar, char separator = ';') =>
        Candidates(home, pathVar, separator).Select(p => Path.ChangeExtension(p, ".cmd")).ToList();

    /// <summary>
    /// The first claude.exe that exists, or null. Throws a <see cref="BrainError"/> when only a claude.cmd exists.
    /// </summary>
    public static string? Locate(string home, string? pathVar, Func<string, bool> exists, char separator = ';')
    {
        var exe = Candidates(home, pathVar, separator).FirstOrDefault(exists);
        if (exe is not null) return exe;
        if (CmdCandidates(home, pathVar, separator).Any(exists))
            throw new BrainError("Only claude.cmd was found. OsmoDive needs the native Claude Code for Windows (claude.exe). Install the native Claude Code, sign in, then try again.");
        return null;
    }

    public static string? Executable()
    {
        var home = Environment.GetEnvironmentVariable("USERPROFILE");
        if (string.IsNullOrEmpty(home)) home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Locate(home, Environment.GetEnvironmentVariable("PATH"), File.Exists, Path.PathSeparator);
    }

    // ---- IBrain --------------------------------------------------------------------------------------------------

    /// <summary>The first turn of a session is slow, so spend it before it is needed.</summary>
    public void Warm()
    {
        _ = Task.Run(async () =>
        {
            try { await foreach (var _ in Lines("App: none\nTargets:\n(none)\nRequest: reply done")) { } }
            catch { }
        });
    }

    public async IAsyncEnumerable<string> Lines(string turn, Glimpse? picture = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var channel = Channel.CreateUnbounded<string>();
        var request = new Request { Turn = turn, Picture = picture, Out = channel.Writer };
        lock (gate) { waiting.Add(request); Next(); }
        using var registration = cancellationToken.Register(() =>
        {
            lock (gate) { waiting.Remove(request); }
            request.Finish(new OperationCanceledException(cancellationToken));
        });
        await foreach (var line in channel.Reader.ReadAllAsync(CancellationToken.None)) yield return line;
    }

    public void Stop() { lock (gate) Teardown(null); }

    public void Dispose() => Stop();

    /// <summary>A conversation keeps its pictures. Once the request that needed them ends, start a clean one.</summary>
    public void Forget()
    {
        lock (gate)
        {
            if (!pictured) return;
            stale = true;
            if (!busy) Renew();
        }
    }

    // ---- Internals (all called with the gate held) ---------------------------------------------------------------

    private void Renew()
    {
        var old = process;
        process = null; input = null;
        Kill(old);
        if (waiting.Count == 0) Warm();
    }

    private static void Kill(Process? p)
    {
        if (p is null) return;
        try { if (!p.HasExited) p.Kill(true); } catch { }
    }

    private void Next()
    {
        if (busy || waiting.Count == 0) return;
        var req = waiting[0]; waiting.RemoveAt(0);
        try { Start(); }
        catch (Exception e) { req.Finish(e); Next(); return; }
        busy = true; text = ""; turns++; reply = req;
        turnId++; answers = 0; lastWord = Environment.TickCount64;
        if (req.Picture is not null) pictured = true;
        Watch(turnId, req.Picture is not null);
        JsonNode content = req.Picture is { } g
            ? new JsonArray(
                new JsonObject { ["type"] = "image", ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/jpeg", ["data"] = g.Base64 } },
                new JsonObject { ["type"] = "text", ["text"] = req.Turn })
            : JsonValue.Create(req.Turn)!;
        var message = new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = content } };
        try
        {
            input!.Write(message.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n");
            input.Flush();
        }
        catch (Exception) { Teardown(new BrainError("Claude stopped. Try again.")); }
    }

    /// <summary>A stalled reply ends the request. Late steps must never run on a changed screen.</summary>
    private void Watch(int id, bool slow)
    {
        _ = Task.Run(async () =>
        {
            while (true)
            {
                await Task.Delay(1000).ConfigureAwait(false);
                lock (gate)
                {
                    if (!busy || turnId != id) return;
                    // The first turn of a fresh process is slower.
                    var limit = quick ? (turns <= 1 || slow ? 20_000 : 6_000) : 60_000;
                    if (Environment.TickCount64 - lastWord < limit) continue;
                    Teardown(new BrainError("Claude took too long, so I stopped. Try again."));
                    if (!busy && waiting.Count == 0) Warm();
                    return;
                }
            }
        });
    }

    private void Start()
    {
        if (process is { HasExited: false }) return;
        var path = executableOverride ?? Executable()
            ?? throw new BrainError("Claude Code is not installed. Install it and sign in, or choose another AI model in the OsmoDive window.");
        Directory.CreateDirectory(folder);
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false),
        };
        foreach (var a in new[] { "-p", "--model", model, "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
                                  "--include-partial-messages", "--tools", "", "--strict-mcp-config", "--setting-sources", "",
                                  "--disable-slash-commands", "--no-session-persistence", "--system-prompt", system })
            info.ArgumentList.Add(a);
        if (!quick) { info.ArgumentList.Add("--effort"); info.ArgumentList.Add("low"); }
        foreach (var key in info.Environment.Keys.ToList())
            if (key.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) || key.StartsWith("ANTHROPIC", StringComparison.OrdinalIgnoreCase))
                info.Environment.Remove(key);
        if (quick) info.Environment["MAX_THINKING_TOKENS"] = "0";
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            var pathKey = info.Environment.Keys.FirstOrDefault(k => k.Equals("PATH", StringComparison.OrdinalIgnoreCase)) ?? "PATH";
            info.Environment[pathKey] = dir + Path.PathSeparator + (info.Environment.TryGetValue(pathKey, out var old) ? old : "");
        }
        var p = new Process { StartInfo = info };
        text = ""; turns = 0; pictured = false; stale = false;
        p.Start();
        process = p; input = p.StandardInput;
        input.AutoFlush = false;
        p.ErrorDataReceived += (_, _) => { };
        p.BeginErrorReadLine();
        _ = Task.Run(() => ReadLoop(p));
    }

    private async Task ReadLoop(Process p)
    {
        try
        {
            string? line;
            while ((line = await p.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                lock (gate)
                {
                    if (!ReferenceEquals(p, process)) return;
                    Read(line);
                }
            }
        }
        catch (Exception) { }
        lock (gate)
        {
            if (ReferenceEquals(p, process)) Teardown(new BrainError("Claude stopped. Open Claude Code and check you are signed in."));
        }
    }

    private void Teardown(Exception? error)
    {
        var old = process;
        process = null; input = null; busy = false;
        Kill(old);
        var r = reply; reply = null;
        r?.Finish(error ?? new OperationCanceledException());
        if (error is null)
        {
            foreach (var w in waiting) w.Finish(new OperationCanceledException());
            waiting.Clear();
        }
        else Next();
    }

    private void Read(string raw)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(raw); } catch (JsonException) { return; }
        if (node is not JsonObject ev) return;
        switch ((string?)ev["type"])
        {
            case "stream_event":
            {
                var inner = ev["event"] as JsonObject;
                // A second answer in one turn is a retry. Its steps may already have run.
                if ((string?)inner?["type"] == "message_start")
                {
                    answers++;
                    if (answers > 1) { Teardown(new BrainError("Claude's reply broke off, so I stopped. Try again.")); return; }
                }
                if (inner?["delta"] is not JsonObject delta || (string?)delta["type"] != "text_delta" || (string?)delta["text"] is not { } more) return;
                text += more; lastWord = Environment.TickCount64;
                int cut;
                while ((cut = text.IndexOf('\n')) >= 0)
                {
                    reply?.Out.TryWrite(text[..cut]);
                    text = text[(cut + 1)..];
                }
                return;
            }
            case "result":
            {
                if (ev["is_error"] is JsonValue v && v.TryGetValue<bool>(out var bad) && bad)
                {
                    var why = (string?)ev["result"] ?? "request failed";
                    reply?.Finish(new BrainError("Claude: " + Core.Text.Prefix(why, 160)));
                }
                else
                {
                    if (text.Length > 0) reply?.Out.TryWrite(text);
                    reply?.Finish();
                }
                reply = null; busy = false;
                // Old target lists only add delay and cost. Start clean.
                if (turns >= 16 || stale) Renew();
                Next();
                return;
            }
        }
    }
}
