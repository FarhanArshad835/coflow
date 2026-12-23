using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;

namespace Coflow.App;

/// <summary>
/// Lets a program of the same Windows user on this PC send a request, such as Claude Code with the coflow skill. A named
/// pipe that only this user can open. One line of JSON in ({"ask": "..."}), lines of JSON out: {"question": "..."} while
/// Coflow waits for the owner's answer, then {"done": true, "ok": true, "said": "..."}. Nothing is written to disk.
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
            async Task Send(JsonObject o) { try { await writer.WriteLineAsync(o.ToJsonString()); } catch (IOException) { } }
            try
            {
                var line = await reader.ReadLineAsync(stop.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
                var text = line is null ? null : (string?)JsonNode.Parse(line)?["ask"];
                if (string.IsNullOrWhiteSpace(text)) { await Send(new() { ["done"] = true, ["ok"] = false, ["said"] = "Send one line: {\"ask\": \"what to do\"}" }); return; }
                // Which program asks: its own windows are the ones Coflow stays out of.
                var asker = Native.GetNamedPipeClientProcessId(server.SafePipeHandle, out var pid) ? (int)pid : 0;
                var started = await ui.InvokeAsync(() => engine.Ask(text, asker));
                if (started is null) { await Send(new() { ["done"] = true, ["ok"] = false, ["busy"] = true, ["said"] = "Coflow is busy with another request or still starting. Try again in a moment." }); return; }
                string? told = null;
                while (!started.IsCompleted)
                {
                    await Task.WhenAny(started, Task.Delay(400));
                    var asking = await ui.InvokeAsync(() => engine.Asking);
                    if (asking is not null && asking != told) { told = asking; await Send(new() { ["question"] = asking }); }
                    if (!server.IsConnected) return;
                }
                var (ok, said) = await started;
                await Send(new() { ["done"] = true, ["ok"] = ok, ["said"] = said });
            }
            catch (Exception e) when (e is IOException or TimeoutException or JsonException or OperationCanceledException) { }
            catch (Exception e) { Native.Log("ask", e); }
        }
    }

    public void Dispose() => stop.Cancel();
}
