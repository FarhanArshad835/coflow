using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using OsmoDive.App;
using OsmoDive.Core;

namespace OsmoDive.WindowsCheck;

/// <summary>Hard cases for background work, step by step and without the AI. It needs no front window, so it also runs on an invisible desktop.</summary>
internal static class EdgeCheck
{
    private static int failed, passed;
    private static void Say(bool ok, string name, string detail) { if (ok) passed++; else failed++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: {detail}"); }

    public static int Run(string outDir, string browser)
    {
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
            {
                try { await Go(outDir, browser); } catch (Exception e) { Say(false, "check", e.ToString()); }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        Console.WriteLine($"{passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    private static async Task Go(string outDir, string browser)
    {
        var exe = Path.GetFileName(browser);
        var engine = new Engine(new Settings { Asks = false, Pictures = "off" });
        var profile = Path.GetFullPath(Path.Combine(outDir, "edge-" + Environment.ProcessId));
        var had = Apps.WindowsOf(exe).Select(w => w.Window).ToHashSet();
        var file = new Uri(Path.Combine(AppContext.BaseDirectory, "edges.html")).AbsoluteUri;
        using (Process.Start(new ProcessStartInfo(browser, $"--user-data-dir=\"{profile}\" --no-first-run --no-default-browser-check --window-size=1100,900 --window-position=40,20 \"{file}\"") { UseShellExecute = false })) { }
        nint page = 0;
        for (int n = 0; n < 150 && page == 0; n++) { await Task.Delay(100); page = Apps.WindowsOf(exe).FirstOrDefault(w => !had.Contains(w.Window) && w.Title.StartsWith("E {")).Window; }
        if (page == 0) { Say(false, "page", "it did not open"); return; }
        await Task.Delay(700);

        string? Get(string key)
        {
            var t = Native.Title(page); int a = t.IndexOf('{'), b = t.LastIndexOf('}');
            try { return a < 0 || b < a ? null : JsonDocument.Parse(t[a..(b + 1)]).RootElement.TryGetProperty(key, out var v) ? v.ToString() : null; } catch (JsonException) { return "title cut"; }
        }
        async Task Case(string name, string key, string? want, params string[] steps)
        {
            var clock = Stopwatch.StartNew();
            var did = new List<string>();
            foreach (var s in steps) did.Add(await engine.TryBehind(page, s));
            string? got = null;
            for (int n = 0; n < 12; n++) { got = Get(key); if (got == want) break; await Task.Delay(50); }
            Say(got == want, name, $"{key}={got ?? "nothing"}{(got == want ? "" : $", wanted {want ?? "nothing"}")} in {clock.ElapsedMilliseconds} ms [{string.Join(" | ", did)}]");
        }
        async Task Told(string name, string part, string step) { var did = await engine.TryBehind(page, step); Say(did.Contains(part, StringComparison.OrdinalIgnoreCase), name, did); }

        try
        {
            await Case("adds to what is there", "pre", "Hi there", "type @Prefilled \" there\"");
            await Case("Hindi, emoji, rupee", "uni", "नमस्ते 👋 ₹500", "type @Unicode \"नमस्ते 👋 ₹500\"");
            await Case("quotes and symbols", "uni", "नमस्ते 👋 ₹500 <b>&'%", "type @Unicode \" <b>&'%\"");
            await Told("too long for the field is noticed", "not show them", "type @Short \"1234567\"");
            await Told("read-only field is noticed", "not show them", "type @Fixed \"x\"");
            await Told("password is refused", "password", "type @Secret \"hunter\"");
            await Case("password stayed empty", "pw", null);
            await Case("number field", "num", "42", "type @Amount \"42\"");
            await Case("field owned by a script", "react", "abc", "type @Framework \"abc\"");
            await Case("search replaces old words", "find", "new", "type @Search box \"new\"");
            await Case("several lines", "multi", "one\ntwo", "type @Notes \"one\\ntwo\"");
            Say(Get("max") == "12345", "length limit holds", "max=" + Get("max"));
            await Case("rich text", "rich", "bold idea", "type @Rich text \"bold idea\"");
            await Case("rich text, two lines", "rich", "bold idea\nnext", "type @Rich text \"\\nnext\"");
            await Case("long text", "multi", "length 1007", "type @Notes \"" + string.Concat(Enumerable.Repeat(" word", 200)) + "\"");
            await Case("replaces rich text", "rich", "fresh", "click @Rich text", "key ctrl+a", "type ? \"fresh\"");
            await Case("select all, then type with the number", "pre", "whole", "click @Prefilled", "key ctrl+a", "type @Prefilled \"whole\"");
            await Case("tab goes to the next field", "uni", "tabbed", "click @Unicode", "key ctrl+a", "key backspace", "click @Prefilled", "key tab", "type ? \"tabbed\"");
            await Case("enter sends a form", "sent", "shoes", "type @Query \"shoes\"", "key return");
            await Case("drop-down list", "sel", "Blue", "click @Colour", "pick \"Blue\"");
            await Case("same drop-down again", "sel", "Green", "click @Colour", "pick \"Blue\"", "click @Colour", "pick \"Green\"", "click @Go");
            await Case("the option that is chosen already", "sel", "Green", "click @Colour", "pick \"Green\"", "click @Go");
            await Case("menu that opens on press", "item", "1", "click @Open menu", "pick \"Second item\"");
            await Told("two controls with one name", "no single", "pick \"Same\"");
            await Told("dead button is not offered", "not there", "click @Dead");
            await Case("button that comes late", "late", "1", "click @Appear", "pick \"New one\"");
            await Case("field inside a frame", "frame", "in", "type @Inside frame \"in\"");
            await Case("alert box is answered", "alerted", "1", "click @Alert", "pick \"OK\"");
            await Case("button far down", "bottom", "1", "scroll down end", "click @At the bottom");
            await Case("back to the top", "y", "0", "scroll up end");
            Native.ShowWindow(page, Native.SW_MINIMIZE); await Task.Delay(500);
            await Case("minimized window", "same", "1", "click @Same");
            Say(Native.GetForegroundWindow() != page, "front", "the page never took it");

            // A classic Windows app.
            using (var map = Process.Start(new ProcessStartInfo("charmap.exe") { UseShellExecute = false })!)
            {
                for (int n = 0; n < 60 && Apps.WindowsOf("charmap.exe").Count == 0; n++) await Task.Delay(50);
                var w = Apps.WindowsOf("charmap.exe").FirstOrDefault().Window;
                await Task.Delay(300);
                var typed = await engine.TryBehind(w, "type ? \"abc\"");
                var copy = await engine.TryBehind(w, "click @Copy");
                Say(typed.StartsWith("typed 3") && !typed.Contains("but"), "classic app: type", typed);
                Say(copy.StartsWith("clicked"), "classic app: button", copy);
                map.Kill();
            }

            Native.PostMessageW(page, 0x10, 0, 0); await Task.Delay(800);
            var gone = await engine.TryBehind(page, "type ? \"must go nowhere\"");
            Say(!gone.StartsWith("typed"), "closed window", gone);
        }
        finally { engine.Shutdown(); if (Native.IsWindow(page)) Native.PostMessageW(page, 0x10, 0, 0); }
    }
}
