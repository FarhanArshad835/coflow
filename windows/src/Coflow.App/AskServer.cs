using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using System.Windows.Threading;

namespace Coflow.App;

/// <summary>
/// Lets a program of the same Windows user on this PC send a request, such as Claude Code with the coflow skill, and stay
/// in touch with it while it runs. A named pipe that only this user can open. Lines of JSON both ways:
/// <list type="bullet">
/// <item>{"ask": "..."} starts a request. Coflow answers {"step": "..."} for each step as it happens, {"question": "..."}
/// while it waits for the owner on its pill, and last {"done": true, "ok": ..., "said": "..."}. While it runs, the same
/// connection takes {"tell": "..."} (added to the request, read at the AI's next turn) and {"stop": true}.</item>
/// <item>On a connection of its own: {"tell": "..."}, {"stop": true} or {"status": true} for the running request, answered
/// with one {"done": true, "ok": ..., "said": "..."}. Only the program that sent the request may add to it or stop it.</item>
/// </list>
/// Questions are answered by the owner alone, on the pill. Nothing is written to disk.
/// </summary>
internal sealed class AskServer(Engine engine, Dispatcher ui, string? name = null) : IDisposable
{
    public static string PipeName => $"Coflow.Ask.{Environment.UserName}.{System.Diagnostics.Process.GetCurrentProcess().SessionId}";
    private readonly CancellationTokenSource stop = new();
    private readonly string pipe = name ?? PipeName;

    public void Start() => _ = Task.Run(Loop);

    private async Task Loop()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                // CurrentUserOnly: another user, or another PC, cannot open it.
                var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(stop.Token);
                _ = Task.Run(() => Serve(server));
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { Native.Log("ask pipe", e); await Task.Delay(1000); }
        }
    }

    private async Task Serve(NamedPipeServerStream server)
    {
        await using (server)
        {
            var reader = new StreamReader(server, new UTF8Encoding(false));
            var writer = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            var one = new SemaphoreSlim(1, 1);
            async Task Send(JsonObject o)
            {
                await one.WaitAsync();
                try { await writer.WriteLineAsync(o.ToJsonString()); } catch (IOException) { } finally { one.Release(); }
            }
            Action<string>? onProgress = null;
            try
            {
                var line = await reader.ReadLineAsync(stop.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
                var first = line is null ? null : JsonNode.Parse(line) as JsonObject;
                // Which program asks: its own windows are the ones Coflow stays out of, and only it may change its request.
                var asker = Native.GetNamedPipeClientProcessId(server.SafePipeHandle, out var pid) ? (int)pid : 0;
                if (first is not null && first["ask"] is null && await Control(first, asker) is { } answer) { await Send(answer); return; }
                var text = (string?)first?["ask"];
                if (string.IsNullOrWhiteSpace(text)) { await Send(new() { ["done"] = true, ["ok"] = false, ["said"] = "Send one line: {\"ask\": \"what to do\"}" }); return; }

                // Steps come from the engine as they happen; they go out in order from here.
                var steps = Channel.CreateUnbounded<string>();
                onProgress = s => steps.Writer.TryWrite(s);
                engine.Progress += onProgress;
                var started = await ui.InvokeAsync(() => engine.Ask(text, asker));
                if (started is null) { await Send(new() { ["done"] = true, ["ok"] = false, ["busy"] = true, ["said"] = "Coflow is busy with another request or still starting. Try again in a moment." }); return; }

                // While it runs, the asker may add to the request or stop it on this connection.
                var listening = Task.Run(async () =>
                {
                    try
                    {
                        while (!started.IsCompleted && await reader.ReadLineAsync(stop.Token) is { } more)
                            if (JsonNode.Parse(more) is JsonObject o && await Control(o, asker) is { } reply)
                            {
                                // An answer to a line on this connection, not the end of the request.
                                reply["done"] = false; reply["reply"] = true;
                                await Send(reply);
                            }
                    }
                    catch (Exception e) when (e is IOException or JsonException or OperationCanceledException or ObjectDisposedException) { }
                });

                string? told = null;
                while (!started.IsCompleted)
                {
                    await Task.WhenAny(started, Task.Delay(250));
                    while (steps.Reader.TryRead(out var s)) await Send(new() { ["step"] = s });
                    var asking = await ui.InvokeAsync(() => engine.Asking);
                    if (asking is not null && asking != told) { told = asking; await Send(new() { ["question"] = asking }); }
                    if (asking is null) told = null;
                    if (!server.IsConnected) return;
                }
                while (steps.Reader.TryRead(out var s)) await Send(new() { ["step"] = s });
                var (ok, said) = await started;
                await Send(new() { ["done"] = true, ["ok"] = ok, ["said"] = said });
            }
            catch (Exception e) when (e is IOException or TimeoutException or JsonException or OperationCanceledException) { }
            catch (Exception e) { Native.Log("ask", e); }
            finally { if (onProgress is not null) engine.Progress -= onProgress; }
        }
    }

    /// <summary>A line that changes or asks about the running request: tell, stop or status. Null when it is none of them.</summary>
    private async Task<JsonObject?> Control(JsonObject o, int asker)
    {
        if ((string?)o["tell"] is { } tell)
        {
            var why = await ui.InvokeAsync(() => engine.Tell(tell, asker));
            return new() { ["done"] = true, ["ok"] = why is null, ["said"] = why ?? "Added to the running request. Coflow reads it at its next step." };
        }
        if (o["stop"]?.GetValue<bool>() == true)
        {
            var why = await ui.InvokeAsync(() => engine.StopAsked(asker));
            return new() { ["done"] = true, ["ok"] = why is null, ["said"] = why ?? "The running request is stopped." };
        }
        if (o["status"]?.GetValue<bool>() == true) return new() { ["done"] = true, ["ok"] = true, ["said"] = await ui.InvokeAsync(() => engine.Where()) };
        return null;
    }

    public void Dispose() => stop.Cancel();
}
