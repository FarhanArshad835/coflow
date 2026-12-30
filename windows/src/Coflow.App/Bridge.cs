using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Coflow.App;

/// <summary>
/// The link to the Coflow extension in a Chromium browser (Brave, Chrome, Edge). The browser starts Coflow.exe as the
/// extension's native messaging host; that process only relays, through a named pipe of the current user named after the
/// browser's process ID. The running Coflow connects to the browser whose window it works in. Messages are JSON, each
/// with a 4-byte length first, the same on both sides.
/// </summary>
internal static class Bridge
{
    public const string Host = "com.coflow.bridge";
    public const string ExtensionId = "nlmhdgmkdlafkknjpfgemkiephfaahna";

    public static string PipeName(int browserPid) =>
        $"Coflow.Bridge.{Environment.UserName}.{System.Diagnostics.Process.GetCurrentProcess().SessionId}.{browserPid}";

    /// <summary>The browser started this process for the extension: its first argument is the extension's origin.</summary>
    public static bool Started(string[] args) => args.Length > 1 && args[1].StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Relays between the extension (standard input and output) and whoever works in this browser: Coflow, and every Claude
    /// Code session that uses the browser tools (AgentTools). All at once: each has a pipe of its own, every request gets a
    /// number of its own on the way to the extension, and its answer goes back to the one who asked. Ends when the browser
    /// closes the port. Only the extension named in the host manifest can start it; only the same user can open the pipe.
    /// </summary>
    public static int Relay()
    {
        var browser = BrowserOf(Environment.GetCommandLineArgs());
        if (browser <= 0) return 1;
        var input = Console.OpenStandardInput();
        var output = Console.OpenStandardOutput();
        var toBrowser = new object();
        void Send(JsonObject message)
        {
            var body = System.Text.Encoding.UTF8.GetBytes(message.ToJsonString()); var head = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(head, body.Length);
            lock (toBrowser) { output.Write(head); output.Write(body); output.Flush(); }
        }
        // Number on the way to the extension -> who asked, and the number they know it by.
        var asked = new System.Collections.Concurrent.ConcurrentDictionary<int, (Stream Pipe, SemaphoreSlim Gate, int Id)>(); var next = 0; var clients = 0;
        var fromBrowser = new Thread(() =>
        {
            var head = new byte[4];
            while (true)
            {
                if (!Fill(input, head)) Environment.Exit(0);
                var size = BinaryPrimitives.ReadInt32LittleEndian(head);
                if (size < 0 || size > 64 << 20) Environment.Exit(1);
                var body = new byte[size];
                if (!Fill(input, body)) Environment.Exit(0);
                JsonObject? answer; try { answer = JsonNode.Parse(body) as JsonObject; } catch (JsonException) { continue; }
                if (answer?["id"] is not JsonValue v || !v.TryGetValue<int>(out var id) || !asked.TryRemove(id, out var to)) continue;
                answer["id"] = to.Id;
                // Whoever is slow to read holds up nobody else.
                _ = Task.Run(async () =>
                {
                    var data = System.Text.Encoding.UTF8.GetBytes(answer.ToJsonString()); var size4 = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(size4, data.Length);
                    await to.Gate.WaitAsync();
                    try { using var limit = new CancellationTokenSource(10_000); await to.Pipe.WriteAsync(size4, limit.Token); await to.Pipe.WriteAsync(data, limit.Token); await to.Pipe.FlushAsync(limit.Token); }
                    catch (Exception) { }
                    finally { to.Gate.Release(); }
                });
            }
        }) { IsBackground = true, Name = "From the extension" };
        fromBrowser.Start();
        async Task Serve(NamedPipeServerStream pipe, int client)
        {
            using var _ = pipe; var gate = new SemaphoreSlim(1, 1); var head = new byte[4];
            try
            {
                while (true)
                {
                    await pipe.ReadExactlyAsync(head); var size = BinaryPrimitives.ReadInt32LittleEndian(head);
                    if (size is < 0 or > 64 << 20) return;
                    var body = new byte[size]; await pipe.ReadExactlyAsync(body);
                    if (JsonNode.Parse(body) is not JsonObject request) continue;
                    var number = Interlocked.Increment(ref next);
                    asked[number] = (pipe, gate, request["id"]?.GetValue<int>() ?? 0);
                    request["id"] = number; request["client"] = client; Send(request);
                }
            }
            catch (Exception e) when (e is IOException or JsonException or ObjectDisposedException) { }
            finally
            {
                foreach (var (n, w) in asked) if (ReferenceEquals(w.Pipe, pipe)) asked.TryRemove(n, out var gone);
                // An agent that left leaves no tabs behind. The extension answers to nobody.
                try { Send(new JsonObject { ["id"] = 0, ["op"] = "gone", ["client"] = client }); } catch (IOException) { }
            }
        }
        while (true)
        {
            try
            {
                // Overlapped, so a write from the browser's side never waits for the read that is open on the other side.
                var server = new NamedPipeServerStream(PipeName(browser), PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
                try { server.WaitForConnectionAsync().GetAwaiter().GetResult(); } catch (IOException) { server.Dispose(); continue; }
                var client = ++clients; _ = Task.Run(() => Serve(server, client));
            }
            catch (Exception) { return 1; }
        }
    }

    /// <summary>
    /// The browser that started this host. Chromium names one of its windows (--parent-window=), whose process is the
    /// browser's; else the first process up the tree that is not the cmd.exe it starts hosts through.
    /// </summary>
    private static int BrowserOf(string[] args)
    {
        if (args.FirstOrDefault(a => a.StartsWith("--parent-window=", StringComparison.Ordinal)) is { } w
            && long.TryParse(w["--parent-window=".Length..], out var hwnd) && hwnd != 0 && Native.Pid((nint)hwnd) is var owner and > 0) return owner;
        var pid = Apps.ParentOf(Environment.ProcessId);
        for (int n = 0; n < 3 && pid > 0; n++)
        {
            string name; try { using var p = System.Diagnostics.Process.GetProcessById(pid); name = p.ProcessName; } catch (Exception) { return 0; }
            if (!name.Equals("cmd", StringComparison.OrdinalIgnoreCase) && !name.Equals("conhost", StringComparison.OrdinalIgnoreCase)) return pid;
            pid = Apps.ParentOf(pid);
        }
        return 0;
    }

    private static bool Fill(Stream s, byte[] into)
    {
        var at = 0;
        while (at < into.Length) { var n = s.Read(into, at, into.Length - at); if (n <= 0) return false; at += n; }
        return true;
    }

    /// <summary>
    /// Tells Chromium browsers where the host is: a manifest that names this program and allows only the Coflow extension,
    /// under the current user. Brave reads Chrome's key; its own is written too.
    /// </summary>
    public static void Register(string program, string? into = null, string host = Host)
    {
        try
        {
            var folder = into ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Coflow", "bridge");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, host + ".json");
            var manifest = new JsonObject
            {
                ["name"] = host,
                ["description"] = "Coflow: lets the Coflow extension reach Coflow on this PC",
                ["path"] = program,
                ["type"] = "stdio",
                ["allowed_origins"] = new JsonArray($"chrome-extension://{ExtensionId}/"),
            }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            if (!File.Exists(file) || File.ReadAllText(file) != manifest) File.WriteAllText(file, manifest);
            foreach (var key in Browsers)
            {
                using var k = Registry.CurrentUser.CreateSubKey($@"{key}\NativeMessagingHosts\{host}");
                if (k.GetValue(null) as string != file) k.SetValue(null, file);
            }
        }
        catch (Exception e) { Native.Log("bridge register", e); }
    }

    /// <summary>The browsers' places for native messaging hosts, under the current user.</summary>
    public static readonly string[] Browsers = { @"Software\Google\Chrome", @"Software\BraveSoftware\Brave-Browser", @"Software\Microsoft\Edge", @"Software\Chromium" };

    /// <summary>Where the extension's files are, to load it in the browser (Developer mode, Load unpacked).</summary>
    public static string Folder => Path.Combine(AppContext.BaseDirectory, "extension");

    // ---- Coflow's side ----------------------------------------------------------------------------------------

    private static readonly Dictionary<int, Link> links = new();

    /// <summary>The link to the extension in the browser with this process ID, or null when it is not there.</summary>
    public static Link? For(int browserPid)
    {
        lock (links)
        {
            if (links.TryGetValue(browserPid, out var known) && known.Alive) return known;
            links.Remove(browserPid);
        }
        var pipe = new NamedPipeClientStream(".", PipeName(browserPid), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { pipe.Connect(150); }
        catch (Exception) { pipe.Dispose(); return null; }
        var link = new Link(pipe);
        lock (links) { links[browserPid] = link; seen.Add(browserPid); }
        Remember(browserPid);
        return link;
    }

    private static readonly HashSet<int> seen = new();
    /// <summary>
    /// The extension answered in this browser before: a missing link now is a drop (its relay restarting, Coflow just
    /// updated), not a missing extension. Kept across Coflow's restarts by the browser's program name, as Coflow restarting
    /// is when the link is most often down for a moment.
    /// </summary>
    public static bool Seen(int browserPid, string? exe = null)
    {
        lock (links) if (seen.Contains(browserPid)) return true;
        // The window's program is known already; asking the process again can fail, and then a browser that had the
        // extension yesterday was called one that never had it.
        if (!string.IsNullOrEmpty(exe) && Known().Contains(exe)) return true;
        var path = Path.GetFileName(Native.ExePath(browserPid) ?? "");
        return path.Length > 0 && Known().Contains(path);
    }

    /// <summary>The browsers (exe names) the extension has linked from, as remembered across restarts.</summary>
    public static IReadOnlyCollection<string> KnownBrowsers() { lock (links) return Known().ToList(); }

    /// <summary>"Brave" for brave.exe: the name the AI and the owner use for a browser.</summary>
    public static string BrowserName(string exe) => exe.ToLowerInvariant() switch
    {
        "brave.exe" => "Brave",
        "chrome.exe" => "Chrome",
        "msedge.exe" => "Edge",
        "chromium.exe" => "Chromium",
        _ => Path.GetFileNameWithoutExtension(exe),
    };

    private static string SeenFile => Path.Combine(Settings.LocalFolder, "bridge", "seen.txt");
    private static HashSet<string>? known;
    private static HashSet<string> Known()
    {
        lock (links)
        {
            if (known is not null) return known;
            try { known = File.Exists(SeenFile) ? File.ReadAllLines(SeenFile).Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase); }
            catch (Exception) { known = new(StringComparer.OrdinalIgnoreCase); }
            return known;
        }
    }
    private static void Remember(int browserPid)
    {
        var exe = Path.GetFileName(Native.ExePath(browserPid) ?? "");
        if (exe.Length == 0 || Known().Contains(exe)) return;
        lock (links) known!.Add(exe);
        try { Directory.CreateDirectory(Path.GetDirectoryName(SeenFile)!); File.WriteAllLines(SeenFile, Known()); } catch (Exception e) { Native.Log("bridge seen", e); }
    }

    /// <summary>
    /// The link, waiting a little when it is not there: it drops for a moment when its relay restarts (Coflow updated, the
    /// browser restarted it), and the extension connects again within seconds. Longer for a browser that had one before.
    /// </summary>
    public static async Task<Link?> Await(int browserPid, CancellationToken token, string? exe = null)
    {
        var until = Environment.TickCount64 + (Seen(browserPid, exe) ? 12_000 : 3_000);
        while (true)
        {
            if (For(browserPid) is { } link) return link;
            if (Environment.TickCount64 > until) return null;
            await Task.Delay(400, token);
        }
    }

    /// <summary>Every link closes, as when Coflow quits.</summary>
    public static void CloseAll() { lock (links) { foreach (var l in links.Values) l.Dispose(); links.Clear(); } }
}

/// <summary>
/// One connection to the extension in one browser. Several requests may be under way at once: a slow page holds up nobody
/// who works in another tab. Answers are matched by number.
/// </summary>
internal sealed class Link : IDisposable
{
    private readonly NamedPipeClientStream pipe; private readonly SemaphoreSlim writing = new(1, 1); private int next;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, TaskCompletionSource<JsonObject>> open = new(); private volatile bool closed;

    public Link(NamedPipeClientStream pipe) { this.pipe = pipe; _ = Task.Run(Listen); }

    public bool Alive => !closed && pipe.IsConnected;

    private async Task Listen()
    {
        var head = new byte[4];
        try
        {
            while (true)
            {
                await pipe.ReadExactlyAsync(head); var data = new byte[BinaryPrimitives.ReadInt32LittleEndian(head)]; await pipe.ReadExactlyAsync(data);
                if (JsonNode.Parse(data) is JsonObject answer && answer["id"] is JsonValue v && v.TryGetValue<int>(out var id) && open.TryRemove(id, out var waiting)) waiting.TrySetResult(answer);
            }
        }
        catch (Exception) { closed = true; foreach (var (id, w) in open) if (open.TryRemove(id, out _)) w.TrySetException(new IOException("closed")); }
    }

    /// <summary>Sends one request and waits for its answer. A failed request throws with the extension's words.</summary>
    public async Task<JsonNode?> Call(JsonObject request, CancellationToken token, int seconds = 20) => (await Whole(request, token, seconds))["result"];

    /// <summary>The whole answer: with what the page asked meanwhile (notes), when it asked anything.</summary>
    public async Task<JsonObject> Whole(JsonObject request, CancellationToken token, int seconds = 20)
    {
        var id = Interlocked.Increment(ref next); var waiting = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously); open[id] = waiting;
        using var time = CancellationTokenSource.CreateLinkedTokenSource(token); time.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            request["id"] = id; var body = System.Text.Encoding.UTF8.GetBytes(request.ToJsonString()); var head = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(head, body.Length);
            if (closed) throw new IOException("closed");
            await writing.WaitAsync(time.Token);
            try { await pipe.WriteAsync(head, time.Token); await pipe.WriteAsync(body, time.Token); await pipe.FlushAsync(time.Token); } finally { writing.Release(); }
            var answer = await waiting.Task.WaitAsync(time.Token);
            if (answer["ok"]?.GetValue<bool>() != true) throw new Miss("the page did not do it: " + (string?)answer["error"]);
            return answer;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new Miss("the browser extension did not answer in time"); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { throw new Miss("the link to the browser extension closed; it reconnects within a minute"); }
        finally { open.TryRemove(id, out _); }
    }

    public void Dispose() { closed = true; pipe.Dispose(); }
}
