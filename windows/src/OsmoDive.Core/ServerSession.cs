using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace OsmoDive.Core;

/// <summary>
/// Any server with the OpenAI chat format: OpenAI, OpenRouter, Gemini, Ollama, LM Studio and others.
/// Each request stands alone, so one object can answer several at once.
/// </summary>
public sealed class ServerSession : IBrain, IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Uri url, root;
    /// <summary>Found on the first request to a local server.</summary>
    private bool? ollama;

    /// <summary>Ollama's default context is 4096 tokens on a PC with less than 24 GB of graphics memory. The rules and app names
    /// alone are about 2,500 tokens, so with a screen the start of the prompt was cut without a word.</summary>
    public const int Context = 16_384;
    /// <summary>A reply cut at the limit is an error, so these only stop a runaway. Other local servers may think first, so they get more.</summary>
    public const int Answer = 2_048, LocalAnswer = 8_192;
    private readonly string model;
    private readonly string? key;
    private readonly bool local;
    private readonly string system;
    private readonly HttpClient net;
    private readonly TimeSpan idle, total;
    private readonly object gate = new();
    private readonly HashSet<CancellationTokenSource> work = new();

    /// <param name="handler">For tests. The default never follows redirects, since a redirect could carry the key and the names on screen to another server.</param>
    public ServerSession(Uri server, string model, string? key, bool local, IEnumerable<string>? apps = null, HttpMessageHandler? handler = null)
    {
        url = new Uri(server.AbsoluteUri.TrimEnd('/') + "/chat/completions");
        var trimmed = server.AbsoluteUri.TrimEnd('/');
        root = new Uri((trimmed.EndsWith("/v1", StringComparison.Ordinal) ? trimmed[..^3] : trimmed) + "/");
        this.model = model.Trim(); this.key = key; this.local = local;
        system = Prompt.Instructions(apps ?? Array.Empty<string>());
        // Without a byte, then in total. A local model may first have to load, and some servers send empty lines while they wait.
        idle = TimeSpan.FromSeconds(local ? 300 : 45);
        total = TimeSpan.FromSeconds(local ? 300 : 90);
        net = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }, handler is null) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public void Dispose() { Stop(); net.Dispose(); }

    /// <summary>Loads a local model into memory. Never spends money on a paid server.</summary>
    public void Warm()
    {
        if (!local) return;
        _ = Task.Run(async () =>
        {
            try { await foreach (var _ in Lines("App: none\nTargets:\n(none)\nRequest: reply done")) { } }
            catch { }
        });
    }

    public void Stop()
    {
        List<CancellationTokenSource> all;
        lock (gate) { all = work.ToList(); work.Clear(); }
        foreach (var c in all) { try { c.Cancel(); } catch (ObjectDisposedException) { } }
    }

    public async IAsyncEnumerable<string> Lines(string turn, Glimpse? picture = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (gate) work.Add(cts);
        var channel = Channel.CreateUnbounded<string>();
        _ = Task.Run(async () =>
        {
            try
            {
                await Ask(turn, picture, line => channel.Writer.TryWrite(line), cts.Token).ConfigureAwait(false);
                channel.Writer.TryComplete();
            }
            catch (Exception e) { channel.Writer.TryComplete(Plain(e, cts.Token)); }
            finally { lock (gate) work.Remove(cts); }
        });
        try
        {
            await foreach (var line in channel.Reader.ReadAllAsync(CancellationToken.None)) yield return line;
        }
        finally
        {
            // A consumer that stops early cancels the request.
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>Ollama answers /api/version. Its own chat can set the context, keep the model loaded and turn thinking off, which /v1 cannot.</summary>
    private async Task<bool> IsOllama(CancellationToken ct)
    {
        if (ollama is { } known) return known;
        try
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(TimeSpan.FromSeconds(3));
            using var response = await net.GetAsync(new Uri(root, "api/version"), wait.Token).ConfigureAwait(false);
            var found = response.StatusCode == HttpStatusCode.OK
                && (JsonNode.Parse(await response.Content.ReadAsStringAsync(wait.Token).ConfigureAwait(false)) as JsonObject)?["version"] is JsonValue;
            ollama = found;
            return found;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || e is OperationCanceledException && !ct.IsCancellationRequested) { return false; }
    }

    /// <summary>The request body. A local Ollama gets its own chat, with thinking off: a thinking model such as Qwen3 otherwise
    /// writes thousands of hidden tokens before the first step.</summary>
    internal JsonObject Body(string turn, Glimpse? picture, bool native)
    {
        if (native)
        {
            var user = new JsonObject { ["role"] = "user", ["content"] = turn };
            if (picture is { } p) user["images"] = new JsonArray(p.Base64);
            // shift and truncate off: a prompt that does not fit fails with a clear error instead of losing its rules.
            return new JsonObject
            {
                ["model"] = model, ["stream"] = true, ["think"] = false, ["keep_alive"] = "30m", ["shift"] = false, ["truncate"] = false,
                ["options"] = new JsonObject { ["num_ctx"] = Context, ["num_predict"] = Answer },
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = system }, user),
            };
        }
        JsonNode content = picture is { } g
            ? new JsonArray(
                new JsonObject { ["type"] = "text", ["text"] = turn },
                new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = g.Link } })
            : JsonValue.Create(turn)!;
        var body = new JsonObject
        {
            ["model"] = model, ["stream"] = true,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = content }),
        };
        if (local) body["max_tokens"] = LocalAnswer;
        return body;
    }

    private async Task Ask(string turn, Glimpse? picture, Action<string> say, CancellationToken ct)
    {
        using var all = CancellationTokenSource.CreateLinkedTokenSource(ct);
        all.CancelAfter(total);
        var native = local && await IsOllama(all.Token).ConfigureAwait(false);
        var body = Body(turn, picture, native);
        using var request = new HttpRequestMessage(HttpMethod.Post, native ? new Uri(root, "api/chat") : url) { Content = new StringContent(body.ToJsonString(Json), new UTF8Encoding(false), "application/json") };
        if (!string.IsNullOrEmpty(key)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var first = CancellationTokenSource.CreateLinkedTokenSource(all.Token);
        first.CancelAfter(idle);
        using var response = await net.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, first.Token).ConfigureAwait(false);
        // The server's own words are not shown: they can repeat part of a key.
        switch ((int)response.StatusCode)
        {
            case 200: break;
            case 400 when native: throw new BrainError("The local model could not take this request. It may be too long for the model, or the model cannot chat.");
            case 401: case 403: throw new BrainError("The AI server did not accept the key.");
            case 402: throw new BrainError("The AI account has no credit left.");
            case 404: throw new BrainError($"The AI server does not have the model {model}.");
            case 429: throw new BrainError("The AI account reached its limit. Wait a little.");
            default: throw new BrainError($"The AI server answered with error {(int)response.StatusCode}.");
        }
        var reply = new Reply();
        bool ended = false, thought = false, wrote = false;
        BrainError Cut() => thought && !wrote
            ? new BrainError("The AI model spent its whole answer thinking. Turn its thinking off, or pick a model without it.")
            : new BrainError("The AI model's answer was cut off.");
        using var stream = await response.Content.ReadAsStreamAsync(all.Token).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (true)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(all.Token);
            wait.CancelAfter(idle);
            var line = await reader.ReadLineAsync(wait.Token).ConfigureAwait(false);
            if (line is null) break;
            string data;
            if (native) data = line;
            else
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                data = Text.TrimSpaces(line[5..]);
                if (data == "[DONE]") { ended = true; break; }
            }
            JsonObject? row;
            try { row = JsonNode.Parse(data) as JsonObject; } catch (JsonException) { continue; }
            if (row is null) continue;
            if (row["error"] is not null) throw new BrainError("The AI server stopped with an error.");
            JsonObject? part; string? why = null;
            if (native)
            {
                part = row["message"] as JsonObject;
                if (row["done"] is JsonValue d && d.TryGetValue<bool>(out var done) && done)
                    why = row["done_reason"] is JsonValue r && r.TryGetValue<string>(out var reason) ? reason : "stop";
            }
            else
            {
                if (row["choices"] is not JsonArray { Count: > 0 } choices || choices[0] is not JsonObject first1) continue;
                part = first1["delta"] as JsonObject;
                if (first1["finish_reason"] is JsonValue f && f.TryGetValue<string>(out var w)) why = w;
            }
            // Thinking comes in its own field and is never a step. It only explains an answer that ran out.
            if (part is not null && new[] { "thinking", "reasoning", "reasoning_content" }.Any(k => part[k] is JsonValue t && t.TryGetValue<string>(out var x) && x.Length > 0)) thought = true;
            if (part?["content"] is JsonValue c && c.TryGetValue<string>(out var more) && more.Length > 0)
            {
                wrote = true;
                foreach (var l in reply.Add(more)) say(l);
            }
            if (why is not null)
            {
                if (why != "stop") throw Cut();
                ended = true;
                if (native) break;
            }
        }
        // Half a line must never run as a step.
        if (!ended) throw new BrainError("The AI model's answer broke off.");
        foreach (var l in reply.End()) say(l);
    }

    private static Exception Plain(Exception e, CancellationToken outer)
    {
        switch (e)
        {
            case BrainError: return e;
            case OperationCanceledException when outer.IsCancellationRequested: return new OperationCanceledException(outer);
            case OperationCanceledException: return new BrainError("The AI model took too long, so I stopped. Try again.");
            case HttpRequestException h when h.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused or SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData }:
                return new BrainError("The AI server is not running or cannot be reached.");
            case HttpRequestException or IOException: return new BrainError("The connection to the AI server failed.");
            default: return e;
        }
    }

    /// <summary>The models a server offers, for the picker.</summary>
    public static async Task<List<string>> Models(Uri server, string? key, HttpMessageHandler? handler = null, CancellationToken cancellationToken = default)
    {
        using var net = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }, handler is null) { Timeout = TimeSpan.FromSeconds(8) };
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(server.AbsoluteUri.TrimEnd('/') + "/models"));
        if (!string.IsNullOrEmpty(key)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var response = await net.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK) throw new BrainError("The server did not list its models.");
            var data = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var rows = (JsonNode.Parse(data) as JsonObject)?["data"] as JsonArray ?? new JsonArray();
            return rows.Select(r => (string?)(r as JsonObject)?["id"]).Where(s => s is not null).Select(s => s!).OrderBy(s => s, StringComparer.Ordinal).ToList();
        }
        catch (Exception e) when (e is not BrainError && e is not OperationCanceledException || e is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw e is OperationCanceledException ? new BrainError("The AI model took too long, so I stopped. Try again.") : Plain(e, cancellationToken);
        }
    }
}
