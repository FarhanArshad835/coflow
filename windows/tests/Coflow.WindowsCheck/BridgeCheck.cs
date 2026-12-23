using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using Coflow.App;
using Coflow.Core;
using Microsoft.Win32;

namespace Coflow.WindowsCheck;

/// <summary>
/// The Coflow extension in a real browser on the invisible desktop: a profile of its own with the extension loaded, this
/// program as the native host (the same relay as Coflow.exe), then every page operation directly, then requests with the
/// real AI. The owner's own registration is put back at the end.
/// </summary>
internal static class BridgeCheck
{
    public static int Run(string outDir, string browser, string which)
    {
        var code = 1;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
            {
                try { code = await Go(outDir, browser, which); } catch (Exception e) { Console.WriteLine("FAIL bridge: " + e); }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        return code;
    }

    private static readonly string[] Keys = Bridge.Browsers;

    private static async Task<int> Go(string outDir, string browser, string which)
    {
        outDir = Path.GetFullPath(outDir);
        var site = Path.Combine(outDir, "site"); Directory.CreateDirectory(site);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "page.html"), Path.Combine(site, "page.html"), true);
        var invoice = Path.Combine(site, "invoice.txt"); File.WriteAllText(invoice, "invoice 1001");
        // This program is the host while the check runs; what was registered before comes back after.
        var before = Keys.ToDictionary(k => k, k => Registry.CurrentUser.OpenSubKey($@"{k}\NativeMessagingHosts\{Bridge.Host}")?.GetValue(null) as string);
        var bad = 0;
        Process? brave = null;
        try
        {
            Bridge.Register(Environment.ProcessPath!, Path.Combine(outDir, "host"));
            var exe = Path.GetFileName(browser);
            var had = Apps.WindowsOf(exe).Select(w => w.Window).ToHashSet();
            var url = new Uri(Path.Combine(site, "page.html")).AbsoluteUri;
            brave = Process.Start(new ProcessStartInfo(browser, $"--user-data-dir=\"{Path.Combine(outDir, "profile")}\" --no-first-run --no-default-browser-check --load-extension=\"{Path.Combine(AppContext.BaseDirectory, "extension")}\" --new-window --window-size=1000,900 \"{url}\"") { UseShellExecute = false });
            nint page = 0;
            for (int n = 0; n < 150 && page == 0; n++) { await Task.Delay(100); page = Apps.WindowsOf(exe).FirstOrDefault(w => !had.Contains(w.Window) && w.Title.StartsWith("P {")).Window; }
            if (page == 0) { Console.WriteLine("FAIL bridge: the page did not open"); return 1; }
            var pid = Native.Pid(page);
            Link? link = null;
            var up = Stopwatch.StartNew();
            while (link is null && up.Elapsed.TotalSeconds < 20) { link = Bridge.For(pid); if (link is null) await Task.Delay(250); }
            Console.WriteLine(link is null ? "FAIL the extension did not connect" : $"PASS the extension connected in {up.Elapsed.TotalSeconds:0.0} s");
            if (link is null) return 1;
            JsonNode? State() { var t = Native.Title(page); var a = t.IndexOf('{'); var b = t.LastIndexOf('}'); return a < 0 || b < a ? null : JsonNode.Parse(t[a..(b + 1)]); }
            void Check(string what, bool ok, string detail = "") { if (!ok) bad++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}{(detail.Length > 0 ? ": " + detail : "")}"); }
            // The window's title follows the page a moment later when the window is not shown: wait for it, up to 3 s.
            async Task<bool> Soon(Func<JsonNode?, bool> right) { for (int n = 0; n < 30; n++) { if (right(State())) return true; await Task.Delay(100); } return false; }

            if (which is "all" or "direct")
            {
                var token = CancellationToken.None;
                var windows = await link.Call(new JsonObject { ["op"] = "windows" }, token) as JsonArray;
                var tab = windows!.OfType<JsonObject>().SelectMany(w => w["tabs"]!.AsArray().OfType<JsonObject>()).First(t => ((string?)t["url"] ?? "").EndsWith("page.html"))["id"]!.GetValue<int>();
                JsonObject Op(string op) => new() { ["op"] = op, ["tab"] = tab };
                var read = await link.Call(Op("read"), token) as JsonObject;
                var controls = read!["controls"]!.AsArray().Select(c => (string)c!).ToList();
                string Ref(string name) => controls.First(c => c.Contains($"\"{name}\"")).Split(' ')[0];
                foreach (var c in controls) Console.WriteLine("       " + c);
                Check("read: every control, also off screen", controls.Any(c => c.Contains("Hidden deal") && c.Contains("(off screen)")) && controls.Any(c => c.Contains("(password)")), $"{controls.Count} controls");
                await link.Call(Op("fill").With("ref", Ref("Name")).With("value", "Asha Rao"), token);
                await link.Call(Op("fill").With("ref", Ref("Email")).With("value", "asha@example.com"), token);
                await link.Call(Op("choose").With("ref", Ref("City")).With("value", "pune"), token);
                await link.Call(Op("click").With("ref", Ref("Gift wrap")), token);
                await link.Call(Op("click").With("ref", Ref("Save")), token);
                await Task.Delay(300);
                var s = State();
                Check("fill, choose, click: the form", (string?)s?["name"] == "Asha Rao" && (string?)s?["email"] == "asha@example.com" && (string?)s?["city"] == "Pune" && s?["gift"]?.GetValue<bool>() == true && s?["saved"]?.GetValue<int>() == 1, s?.ToJsonString() ?? "");
                await link.Call(Op("click").With("ref", Ref("Hidden deal")), token);
                Check("click off screen", await Soon(st => (string?)st?["deal"] == "DEAL42"));
                var js = (string?)await link.Call(Op("js").With("code", "document.querySelectorAll('input').length + ' inputs'"), token);
                Check("js", js == "5 inputs", js ?? "");
                await link.Call(Op("key").With("keys", "ctrl+shift+k"), token);
                Check("key with ctrl and shift", await Soon(st => st?["k"]?.GetValue<int>() == 1));
                await link.Call(Op("drag").With("ref", "Box").With("to", "Bin"), token);
                Check("drag with the mouse, by words", await Soon(st => st?["dropped"]?.GetValue<int>() == 1));
                var html5 = (string?)await link.Call(Op("drag").With("ref", Ref("Card")).With("to", "Done column"), token);
                Check("drag with drag events", await Soon(st => st?["moved"]?.GetValue<int>() == 1), html5 ?? "");
                await link.Call(Op("upload").With("ref", Ref("Invoice")).With("files", new JsonArray(invoice)), token);
                Check("upload", await Soon(st => (string?)st?["file"] == "invoice.txt"), (string?)State()?["file"] ?? "");
                var logs = await link.Call(Op("console"), token) as JsonArray;
                Check("console", logs!.Any(l => ((string?)l!["text"] ?? "").Contains("coflow-console-check 7")) && logs!.Any(l => (string?)l!["level"] == "error"), $"{logs!.Count} messages");
                await link.Call(Op("network"), token);
                await link.Call(Op("click").With("ref", Ref("Ping")), token);
                await Task.Delay(800);
                var net = await link.Call(Op("network"), token) as JsonObject;
                Check("network", net!["requests"]!.AsArray().Any(r => ((string?)r!["url"] ?? "").Contains("ping=1")), $"{net["requests"]!.AsArray().Count} requests");
                var waited = (string?)await link.Call(Op("wait").With("text", "Your code is DEAL42").With("ms", 3000), token);
                Check("wait", waited?.Contains("DEAL42") == true);
                var zoom = (string?)await link.Call(Op("zoom").With("percent", 125), token);
                Check("zoom", zoom == "zoom 125%", zoom ?? "");
                await link.Call(Op("zoom").With("percent", 100), token);
                await link.Call(Op("release"), token);
                // A fresh page for the AI.
                await link.Call(Op("js").With("code", "location.reload(); 1"), token);
                await link.Call(Op("release"), token);
                await Task.Delay(1500);
            }

            if (which is not "direct")
            {
                using var engine = new EngineHost();
                var asks = new List<(string Id, string Ask, Func<string, JsonNode?, bool> Right)>
                {
                    ("form", "in this window, fill the order form: name Asha Rao, email asha@example.com, city Pune, gift wrap on, then press Save",
                        (_, s) => (string?)s?["name"] == "Asha Rao" && (string?)s?["email"] == "asha@example.com" && (string?)s?["city"] == "Pune" && s?["gift"]?.GetValue<bool>() == true && s?["saved"]?.GetValue<int>() == 1),
                    ("deep", "what code does the Hidden deal button far down this page give? Press it and tell me", (said, s) => said.Contains("DEAL42")),
                    ("console", "what does this page write in its console? Tell me the messages", (said, _) => said.Contains("coflow-console-check") || said.Contains("boom")),
                    ("upload", $"attach the file {invoice} as the invoice on this page", (_, s) => (string?)s?["file"] == "invoice.txt"),
                    ("shortcut", "press ctrl+shift+k in this page", (_, s) => s?["k"]?.GetValue<int>() == 1),
                    ("record", "record a GIF of what you do: in this window type Ravi as the name and press Save", (said, s) => (string?)s?["name"] == "Ravi" && GifMade(said)),
                    // The window itself, not the page: no mouse, and it stays behind the owner's window.
                    ("resize", "maximize this browser window, then restore it down and make it 800 pixels wide and 750 pixels tall. Do not click inside the page. Tell me its size",
                        (said, _) => Native.Shown(page) is var r && Math.Abs(r.Right - r.Left - 800) <= 2 && Math.Abs(r.Bottom - r.Top - 750) <= 2 && !Native.IsZoomed(page)),
                };
                await engine.Start(outDir);
                foreach (var (id, ask, right) in asks.Where(a => which == "ai" || which == "all" || which == a.Id))
                {
                    var clock = Stopwatch.StartNew();
                    var said = await engine.Engine.RunBehind(page, ask, 90);
                    await Task.Delay(400);
                    var s = State();
                    var ok = right(said, s); if (!ok) bad++;
                    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} ai {id} {clock.Elapsed.TotalSeconds:0.0} s | said: {said}\n       {s?.ToJsonString()}");
                }
            }
        }
        finally
        {
            try { brave?.Kill(true); } catch (Exception) { }
            foreach (var (k, v) in before)
            {
                if (v is null) Registry.CurrentUser.DeleteSubKeyTree($@"{k}\NativeMessagingHosts\{Bridge.Host}", false);
                else using (var key = Registry.CurrentUser.CreateSubKey($@"{k}\NativeMessagingHosts\{Bridge.Host}")) key.SetValue(null, v);
            }
        }
        Console.WriteLine($"BRIDGE {(bad == 0 ? "PASS" : "FAIL")}");
        return bad == 0 ? 0 : 1;
    }

    /// <summary>The answer names a GIF that is there, with more than one picture.</summary>
    private static bool GifMade(string said)
    {
        var m = System.Text.RegularExpressions.Regex.Match(said, @"The GIF is in (.+\.gif)");
        if (!m.Success) return false;
        for (int n = 0; n < 40 && !File.Exists(m.Groups[1].Value); n++) Thread.Sleep(250);
        if (!File.Exists(m.Groups[1].Value)) return false;
        var bytes = File.ReadAllBytes(m.Groups[1].Value);
        var frames = Enumerable.Range(0, bytes.Length - 1).Count(i => bytes[i] == 0x21 && bytes[i + 1] == 0xF9);
        Console.WriteLine($"       GIF: {frames} pictures, {bytes.Length / 1024} KB");
        return frames > 1;
    }

    /// <summary>An engine with the real AI, set up as the other checks do.</summary>
    private sealed class EngineHost : IDisposable
    {
        public Engine Engine = null!;
        public async Task Start(string outDir)
        {
            Engine = new Engine(new Settings { Asks = false, Pictures = "live" });
            var trace = Path.Combine(outDir, "bridge-ai.txt"); File.WriteAllText(trace, "");
            Engine.Trace += t => File.AppendAllText(trace, t + "\n");
            await Engine.StartAsync();
            var up = Stopwatch.StartNew();
            while (!Engine.ClaudeReady && up.Elapsed.TotalSeconds < 40) await Task.Delay(100);
        }
        public void Dispose() => Engine?.Shutdown();
    }
}
