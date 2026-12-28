using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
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
        // This program is the test extension's host under a name of its own. The owner's own registration is never touched:
        // a browser that reconnects while a check runs (their Brave too) would start this program instead of Coflow, and
        // that relay died with the check's files.
        const string testHost = Bridge.Host + ".check";
        string? Owners() => string.Join("|", Keys.Select(k => Registry.CurrentUser.OpenSubKey($@"{k}\NativeMessagingHosts\{Bridge.Host}")?.GetValue(null) as string));
        var ownersBefore = Owners();
        var bad = 0;
        Process? brave = null;
        // The shape of the Shopify admin: a page on 127.0.0.1 holding an app from localhost, which is another site, so
        // the browser runs the app's frame in a process of its own.
        using var sites = FrameSite.Start(AppContext.BaseDirectory);
        var onlyFrames = which.StartsWith("frames") || which == "covered";
        // The covered case on the owner's own desktop (not the invisible one, where Chromium never counts a window covered):
        // the page window goes to the very back, inside the area the owner's front window covers.
        var ownersDesktop = Environment.GetEnvironmentVariable("COFLOW_CHECK_BEHIND") == "1";
        var ownerFront = Native.GetForegroundWindow();
        try
        {
            Bridge.Register(Environment.ProcessPath!, Path.Combine(outDir, "host"), testHost);
            var exe = Path.GetFileName(browser);
            var had = Apps.WindowsOf(exe).Select(w => w.Window).ToHashSet();
            var url = onlyFrames ? sites.Top : new Uri(Path.Combine(site, "page.html")).AbsoluteUri;
            // A copy of the extension, so the self-update check can change its files.
            var ext = Path.Combine(outDir, "extension"); Directory.CreateDirectory(ext);
            foreach (var f in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "extension"))) File.Copy(f, Path.Combine(ext, Path.GetFileName(f)), true);
            var extJs = Path.Combine(ext, "bridge.js");
            File.WriteAllText(extJs, File.ReadAllText(extJs).Replace($"const HOST = '{Bridge.Host}';", $"const HOST = '{testHost}';"));
            if (!File.ReadAllText(extJs).Contains(testHost)) { Console.WriteLine("FAIL bridge: could not point the test extension at its own host"); return 1; }
            brave = Process.Start(new ProcessStartInfo(browser, $"--user-data-dir=\"{Path.Combine(outDir, "profile")}\" --no-first-run --no-default-browser-check --load-extension=\"{ext}\" --new-window --window-size=1000,900 {Environment.GetEnvironmentVariable("COFLOW_BROWSER_FLAGS")} \"{url}\"") { UseShellExecute = false, WindowStyle = ownersDesktop ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal });
            nint page = 0;
            for (int n = 0; n < 150 && page == 0; n++) { await Task.Delay(100); page = Apps.WindowsOf(exe).FirstOrDefault(w => !had.Contains(w.Window) && w.Title.StartsWith(onlyFrames ? "F {" : "P {")).Window; }
            if (page == 0) { Console.WriteLine("FAIL bridge: the page did not open"); return 1; }
            var pid = Native.Pid(page);
            Link? link = null;
            var up = Stopwatch.StartNew();
            while (link is null && up.Elapsed.TotalSeconds < 20) { link = Bridge.For(pid); if (link is null) await Task.Delay(250); }
            Console.WriteLine(link is null ? "FAIL the extension did not connect" : $"PASS the extension connected in {up.Elapsed.TotalSeconds:0.0} s");
            if (link is null) return 1;
            if (ownersDesktop)
            {
                var under = Native.Shown(ownerFront);
                Native.ShowWindow(page, 4); // shown, not activated
                Native.SetWindowPos(page, 1, under.Left + 40, under.Top + 40, Math.Max(400, under.Right - under.Left - 80), Math.Max(300, under.Bottom - under.Top - 80), Native.SWP_NOACTIVATE);
                Native.Raise(ownerFront);
                await Task.Delay(3000);
            }
            JsonNode? State() { var t = Native.Title(page); var a = t.IndexOf('{'); var b = t.LastIndexOf('}'); return a < 0 || b < a ? null : JsonNode.Parse(t[a..(b + 1)]); }
            void Check(string what, bool ok, string detail = "") { if (!ok) bad++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}{(detail.Length > 0 ? ": " + detail : "")}"); }
            // The window's title follows the page a moment later when the window is not shown: wait for it, up to 3 s.
            async Task<bool> Soon(Func<JsonNode?, bool> right) { for (int n = 0; n < 30; n++) { if (right(State())) return true; await Task.Delay(100); } return false; }

            if (which is "covered")
            {
                // Chromium stops drawing a window that is wholly covered. Measured: the page's visibility and how many
                // animation frames it gets in about a second, uncovered, covered, and covered with a screencast running.
                var token = CancellationToken.None;
                var wins = await link.Call(new JsonObject { ["op"] = "windows" }, token) as JsonArray;
                var tab = wins!.OfType<JsonObject>().SelectMany(w => w["tabs"]!.AsArray().OfType<JsonObject>()).First()["id"]!.GetValue<int>();
                async Task<string> Probe() => (string?)await link.Call(new JsonObject { ["op"] = "js", ["tab"] = tab, ["code"] =
                    "new Promise(r => { let n = 0; const t = performance.now(); const f = () => { n++; requestAnimationFrame(f); }; requestAnimationFrame(f); setTimeout(() => r(document.visibilityState + ', ' + n + ' frames in ' + Math.round(performance.now() - t) + ' ms'), 1000); })" }, token, 20) ?? "";
                if (ownersDesktop)
                {
                    var behindNow = await Probe(); Console.WriteLine("       behind the owner's window: " + behindNow);
                    var framesNow = await link.Call(new JsonObject { ["op"] = "frames", ["tab"] = tab }, token) as JsonArray;
                    Console.WriteLine("       frames behind: " + framesNow?.ToJsonString());
                    var readNow = await link.Call(new JsonObject { ["op"] = "read", ["tab"] = tab }, token) as JsonObject;
                    Console.WriteLine($"       read behind: {readNow?["controls"]?.AsArray().Count} controls, frames {readNow?["frames"]?.ToJsonString()}");
                    Check("covered: the page is drawn behind the owner's window while Coflow works in it", behindNow.StartsWith("visible") && readNow?["frames"]?.AsArray().Count >= 2, behindNow);
                    return bad;
                }
                Console.WriteLine("       uncovered: " + await Probe());
                var r = Native.Shown(page);
                // The cover: another browser window over the whole page window, as VS Code over Brave.
                var shownBefore = Apps.WindowsOf(Path.GetFileName(browser)).Select(w => w.Window).ToHashSet();
                Process.Start(new ProcessStartInfo(browser, $"--user-data-dir=\"{Path.Combine(outDir, "profile")}\" --new-window about:blank") { UseShellExecute = false })?.Dispose();
                nint coverWin = 0;
                for (int n = 0; n < 100 && coverWin == 0; n++) { await Task.Delay(100); coverWin = Apps.WindowsOf(Path.GetFileName(browser)).Select(w => w.Window).FirstOrDefault(w => !shownBefore.Contains(w)); }
                Native.SetWindowPos(coverWin, Native.HWND_TOPMOST, r.Left - 30, r.Top - 30, r.Right - r.Left + 60, r.Bottom - r.Top + 60, Native.SWP_SHOWWINDOW);
                Console.WriteLine($"       cover window {(coverWin != 0 ? "placed" : "MISSING")}");
                await Task.Delay(4000);
                var covered = await Probe(); Console.WriteLine("       covered: " + covered);
                Native.PostMessageW(coverWin, Native.WM_CLOSE, 0, 0);
                Check("covered: measured", covered.StartsWith("visible"), covered);
            }

            if (which is "update")
            {
                // Coflow updates the extension's files in place: the extension sees a new version on disk and reloads.
                // Only the start of it can be checked here: Brave disables an extension loaded with --load-extension
                // when it reloads itself (one loaded with Load unpacked comes back), so this case runs on its own.
                var token = CancellationToken.None;
                var v0 = await link.Call(new JsonObject { ["op"] = "version" }, token) as JsonObject;
                var manifest = Path.Combine(ext, "manifest.json");
                var was = File.ReadAllText(manifest);
                var next = (string?)v0?["running"] + ".9";
                File.WriteAllText(manifest, Regex.Replace(was, "\"version\": \"[^\"]+\"", $"\"version\": \"{next}\""));
                var v1 = await link.Call(new JsonObject { ["op"] = "version" }, token) as JsonObject;
                Check("update: the extension reads the version on disk", (string?)v1?["disk"] == next, v1?.ToJsonString() ?? "");
                var closed = false; var clock = Stopwatch.StartNew();
                while (!closed && clock.Elapsed.TotalSeconds < 75)
                {
                    await Task.Delay(2000);
                    try { await link.Call(new JsonObject { ["op"] = "version" }, token, 5); } catch (Exception) { closed = true; }
                }
                Check($"update: the extension reloads itself for the new version ({clock.Elapsed.TotalSeconds:0} s)", closed);
            }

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

            if (which is not "direct" && !onlyFrames)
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

            if (which is "all" or "frames" or "frames-direct" or "frames-ai" or "frames-receive")
            {
                if (!onlyFrames)
                {
                    var wins = await link.Call(new JsonObject { ["op"] = "windows" }, CancellationToken.None) as JsonArray;
                    var win = wins!.OfType<JsonObject>().First(w => w["tabs"]!.AsArray().OfType<JsonObject>().Any(t => ((string?)t["url"] ?? "").EndsWith("page.html")))["id"]!.GetValue<int>();
                    await link.Call(new JsonObject { ["op"] = "newtab", ["window"] = win, ["url"] = sites.Top }, CancellationToken.None);
                }
                if (!await Soon(st => st?["app"] is not null)) Check("frames: the app in its frame loaded", false, Native.Title(page));
                else bad += await Frames(link, page, which, State, Soon, invoice, outDir);
            }
        }
        finally
        {
            try { brave?.Kill(true); } catch (Exception) { }
            foreach (var k in Keys) Registry.CurrentUser.DeleteSubKeyTree($@"{k}\NativeMessagingHosts\{testHost}", false);
        }
        var untouched = Owners() == ownersBefore; if (!untouched) bad++;
        Console.WriteLine($"{(untouched ? "PASS" : "FAIL")} the owner's own extension host registration was not touched");
        Console.WriteLine($"BRIDGE {(bad == 0 ? "PASS" : "FAIL")}");
        return bad == 0 ? 0 : 1;
    }

    /// <summary>
    /// Every page operation inside a frame from another site, as on a Shopify app page, then one request with the AI.
    /// Returns the number of failures.
    /// </summary>
    private static async Task<int> Frames(Link link, nint page, string which, Func<JsonNode?> State, Func<Func<JsonNode?, bool>, Task<bool>> Soon, string invoice, string outDir)
    {
        var bad = 0;
        void Check(string what, bool ok, string detail = "") { if (!ok) bad++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} frames: {what}{(detail.Length > 0 ? ": " + detail : "")}"); }
        var token = CancellationToken.None;
        if (which is not "frames-ai" and not "frames-receive")
        {
            var windows = await link.Call(new JsonObject { ["op"] = "windows" }, token) as JsonArray;
            var tab = windows!.OfType<JsonObject>().SelectMany(w => w["tabs"]!.AsArray().OfType<JsonObject>()).First(t => ((string?)t["url"] ?? "").Contains("/top.html"))["id"]!.GetValue<int>();
            JsonObject Op(string op) => new() { ["op"] = op, ["tab"] = tab };
            var clock = Stopwatch.StartNew();
            var read = await link.Call(Op("read"), token) as JsonObject;
            var controls = read!["controls"]!.AsArray().Select(c => (string)c!).ToList();
            var text = (string?)read["text"] ?? "";
            foreach (var c in controls) Console.WriteLine("       " + c);
            string Ref(string name) => controls.First(c => c.Contains($"\"{name}\"")).Split(' ')[0];
            var inFrame = controls.Where(c => Regex.IsMatch(c, @"^f\d+e\d+ ")).ToList();
            Check("read reaches the app in a frame from another site", inFrame.Any(c => c.Contains("\"Return reason\"")) && controls.Any(c => c.StartsWith("e") && c.Contains("\"Orders\"")) && text.Contains("Returns settings") && text.Contains("--- frame f"),
                $"{inFrame.Count} controls in the frame, {clock.ElapsedMilliseconds} ms");
            var framesRead = read["frames"]?.AsArray().Select(f => (string?)f!["url"] ?? "").ToList() ?? new();
            Check("a 1-pixel frame is left out, the nested one is read", framesRead.Count(u => u.Contains("/app.html")) == 1 && framesRead.Any(u => u.Contains("/nested.html")), string.Join(", ", framesRead));
            Check("a frame without scripts is read or named, never dropped", text.Contains("Locked note") || text.Contains("does not let the extension into: localhost"), framesRead.Any(u => u.Contains("note.html")) ? "read" : "named");
            var frame = Regex.Match(Ref("Return reason"), @"^(f\d+)").Groups[1].Value;
            await link.Call(Op("fill").With("ref", Ref("Return reason")).With("value", "Size issue"), token);
            await link.Call(Op("choose").With("ref", Ref("Status")).With("value", "live"), token);
            await link.Call(Op("click").With("ref", Ref("Notify customer")), token);
            await link.Call(Op("click").With("ref", Ref("Save settings")), token);
            Check("fill, choose, click inside the frame", await Soon(st => (string?)st?["reason"] == "Size issue" && (string?)st?["status"] == "Live" && st?["notify"]?.GetValue<bool>() == true && st?["saved"]?.GetValue<int>() == 1), State()?.ToJsonString() ?? "");
            // Polaris Select: the real select lies transparent (opacity 0) over a box the page draws. The read dropped
            // it as hidden, so the AI never got a ref and opened the browser's own list with the mouse, which does not
            // open behind the owner's window (28 Dec 2026, the Reason and Size lists in an app's dialog).
            var sizeList = controls.FirstOrDefault(c => c.Contains("\"Size to send\""));
            Check("a transparent select over its own box is read as a list", sizeList?.Contains(" list ") == true && sizeList.Contains("Black / 41"), sizeList ?? "not read");
            if (sizeList is not null)
            {
                await link.Call(Op("choose").With("ref", Ref("Size to send")).With("value", "Black / 41"), token);
                Check("choose sets it, and the page hears the change", await Soon(st => (string?)st?["size"] == "Black / 41"), State()?.ToJsonString() ?? "");
            }
            var waited = (string?)await link.Call(Op("wait").With("text", "Settings saved").With("ms", 3000), token);
            Check("wait finds text in the frame", waited?.Contains("in frame f") == true, waited ?? "");
            await link.Call(Op("click").With("ref", Ref("Archive old returns")), token);
            Check("click far down inside the frame", await Soon(st => st?["archived"]?.GetValue<int>() == 1));
            await link.Call(Op("fill").With("ref", Ref("Return reason")).With("value", "Size issue"), token);
            await link.Call(Op("key").With("keys", "ctrl+shift+k"), token);
            Check("keys reach the field in the frame", await Soon(st => st?["k"]?.GetValue<int>() == 1));
            var js = (string?)await link.Call(Op("js").With("code", "document.querySelectorAll('input').length + ' inputs in ' + location.host").With("frame", frame), token);
            Check("js in the frame", js?.StartsWith("3 inputs in localhost") == true, js ?? "");
            await link.Call(Op("upload").With("ref", Ref("Return label")).With("files", new JsonArray(invoice)), token);
            Check("upload into the frame", await Soon(st => (string?)st?["file"] == "invoice.txt"), (string?)State()?["file"] ?? "");
            var dragged = (string?)await link.Call(Op("drag").With("ref", Ref("Box")).With("to", Ref("Bin")), token);
            Check("drag with the mouse inside the frame", await Soon(st => st?["dropped"]?.GetValue<int>() == 1), dragged ?? "");
            var events = (string?)await link.Call(Op("drag").With("ref", Ref("Box")).With("to", Ref("Bin")).With("synthetic", true), token);
            Check("the drag's fallback with events inside the frame", await Soon(st => st?["dropped"]?.GetValue<int>() == 2), events ?? "");
            await link.Call(Op("click").With("ref", Ref("Confirm nested")), token);
            Check("click in a frame inside a frame", await Soon(st => st?["nested"]?.GetValue<int>() == 1), Ref("Confirm nested"));
            var nestedFrame = Regex.Match(Ref("Confirm nested"), @"^(f\d+)").Groups[1].Value;
            var njs = (string?)await link.Call(Op("js").With("code", "location.pathname").With("frame", nestedFrame), token);
            Check("js in a frame inside a frame", njs == "/nested.html", njs ?? "");
            await link.Call(Op("release"), token);
            await link.Call(Op("js").With("code", "location.reload(); 1"), token);
            await link.Call(Op("release"), token);
            await Task.Delay(1500);
            if (!await Soon(st => st?["app"] is not null)) { Check("the page came back", false); return bad; }
        }
        if (which is "frames-receive")
        {
            var wins = await link.Call(new JsonObject { ["op"] = "windows" }, token) as JsonArray;
            var ftab = wins!.OfType<JsonObject>().SelectMany(w => w["tabs"]!.AsArray().OfType<JsonObject>()).First(t => ((string?)t["url"] ?? "").Contains("/top.html"))["id"]!.GetValue<int>();
            async Task Probe(string when)
            {
                var fr = await link.Call(new JsonObject { ["op"] = "frames", ["tab"] = ftab }, token) as JsonArray;
                var rd = await link.Call(new JsonObject { ["op"] = "read", ["tab"] = ftab }, token) as JsonObject;
                Console.WriteLine($"       {when}: frames {fr?.ToJsonString()} | read {rd?["controls"]?.AsArray().Count} controls, {rd?["frames"]?.ToJsonString()} | minimized {Native.IsIconic(page)}");
            }
            await Probe("before the AI");
            using var engine = new EngineHost();
            await engine.Start(outDir);
            await Probe("engine ready");
            var clock = Stopwatch.StartNew();
            var said = await engine.Engine.RunBehind(page, "In the visible Brave window, on the store admin tab showing the returns app, inside the app frame: click 'Mark as Received'. In the 'Mark as received' dialog, tick the 'Reject' checkbox next to 'Beaded Strap Sandals', type 'Test: damaged on arrival' in the rejection reason box that appears under it, then click the dialog's primary button, which should read 'Receive (1 rejected)'. Then tell me the new status.", 150);
            await Task.Delay(400);
            var s = State();
            Check($"ai receives the return with one item rejected {clock.Elapsed.TotalSeconds:0.0} s", (string?)s?["received"] == "rejected" && ((string?)s?["reason"] ?? "").Contains("damaged") && said.Contains("received, 1 rejected", StringComparison.OrdinalIgnoreCase), $"said: {said} | {s?.ToJsonString()} | trail: {Path.Combine(outDir, "bridge-ai.txt")}");
            return bad;
        }
        if (which is "frames" or "frames-ai" or "all")
        {
            using var engine = new EngineHost();
            await engine.Start(outDir);
            var clock = Stopwatch.StartNew();
            var said = await engine.Engine.RunBehind(page, "In this window the store admin shows a returns app. In the app, set the return reason to Damaged, set Status to Paused, and press Save settings", 120);
            await Task.Delay(400);
            var s = State();
            Check($"ai sets the app's settings {clock.Elapsed.TotalSeconds:0.0} s", (string?)s?["reason"] == "Damaged" && (string?)s?["status"] == "Paused" && s?["saved"]?.GetValue<int>() >= 1, $"said: {said} | {s?.ToJsonString()}");
        }
        return bad;
    }

    /// <summary>Serves the two pages of the frames check: top.html for 127.0.0.1, app.html for localhost (the same port).</summary>
    private sealed class FrameSite : IDisposable
    {
        private readonly List<TcpListener> listeners = new();
        private readonly CancellationTokenSource stop = new();
        public string Top = "";
        public static FrameSite Start(string folder)
        {
            var site = new FrameSite();
            var v4 = new TcpListener(IPAddress.Loopback, 0); v4.Start(); site.listeners.Add(v4);
            var port = ((IPEndPoint)v4.LocalEndpoint).Port;
            try { var v6 = new TcpListener(IPAddress.IPv6Loopback, port); v6.Start(); site.listeners.Add(v6); } catch (SocketException) { }
            var app = $"http://localhost:{port}/app.html";
            var pages = new Dictionary<string, string>
            {
                ["/top.html"] = File.ReadAllText(Path.Combine(folder, "frames-top.html")).Replace("__APP__", app).Replace("__NOTE__", $"http://localhost:{port}/note.html"),
                ["/app.html"] = File.ReadAllText(Path.Combine(folder, "frames-app.html")).Replace("__NESTED__", $"http://127.0.0.1:{port}/nested.html"),
                ["/nested.html"] = File.ReadAllText(Path.Combine(folder, "frames-nested.html")),
                ["/note.html"] = File.ReadAllText(Path.Combine(folder, "frames-note.html")),
            };
            foreach (var l in site.listeners) _ = site.Serve(l, pages);
            site.Top = $"http://127.0.0.1:{port}/top.html";
            return site;
        }
        private async Task Serve(TcpListener l, Dictionary<string, string> pages)
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await l.AcceptTcpClientAsync(stop.Token); } catch (Exception) { return; }
                _ = Task.Run(async () =>
                {
                    using (c)
                    {
                        try
                        {
                            var s = c.GetStream();
                            var buf = new byte[8192]; var n = await s.ReadAsync(buf);
                            var path = Encoding.ASCII.GetString(buf, 0, n).Split(' ').ElementAtOrDefault(1) ?? "/";
                            var q = path.IndexOf('?'); if (q >= 0) path = path[..q];
                            var ok = pages.TryGetValue(path, out var body);
                            var bytes = Encoding.UTF8.GetBytes(body ?? "not here");
                            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {(ok ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
                            await s.WriteAsync(head); await s.WriteAsync(bytes);
                        }
                        catch (Exception) { }
                    }
                });
            }
        }
        public void Dispose() { stop.Cancel(); foreach (var l in listeners) l.Stop(); }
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
