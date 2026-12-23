using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using OsmoDive.App;
using OsmoDive.Core;

namespace OsmoDive.WindowsCheck;

/// <summary>
/// Background work with the real engine and the real AI: a request runs in a test page (its own browser profile) while
/// another window is in front, as when the owner switched away. That window must stay in front the whole time.
/// </summary>
internal static class BehindCheck
{
    private const string Request = "type hello there into Field A, type second line into Area T, press the button Press me, tick Tick, and press enter in Field A";

    public static int Run(string outDir, string browser, string kind)
    {
        var result = 1;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
            {
                try { result = await Go(outDir, browser, kind); }
                catch (Exception e) { Console.WriteLine("FAIL behind: " + e); }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        return result;
    }

    private static async Task<int> Go(string outDir, string browser, string kind)
    {
        var web = kind == "web";
        if (kind == "calculator" && Process.GetProcessesByName("CalculatorApp").Length > 0) { Console.WriteLine("SKIP behind: Calculator is open"); return 0; }
        if (Process.GetProcessesByName("charmap").Length > 0) { Console.WriteLine("SKIP behind: Character Map is open"); return 0; }
        var exe = Path.GetFileName(browser);
        // Never saved. Nobody is here to answer a question, so nothing may need one.
        var engine = new Engine(new Settings { Asks = false });
        var had = Apps.WindowsOf(exe).Select(w => w.Window).ToHashSet();
        var profile = Path.GetFullPath(Path.Combine(outDir, "profile-" + Environment.ProcessId));
        nint page = 0; Process? cover = null;
        try
        {
            var clock = Stopwatch.StartNew();
            await engine.StartAsync();
            while (!engine.ClaudeReady && clock.Elapsed.TotalSeconds < 60) await Task.Delay(100);
            Console.WriteLine($"claude: {engine.Claude} ({clock.ElapsedMilliseconds} ms)");
            if (!engine.ClaudeReady) return 1;

            var file = new Uri(Path.Combine(AppContext.BaseDirectory, "behind.html")).AbsoluteUri;
            using (Process.Start(new ProcessStartInfo(browser, $"--user-data-dir=\"{profile}\" --no-first-run --no-default-browser-check --window-size=1000,700 --window-position=100,100 \"{file}\"") { UseShellExecute = false })) { }
            for (int n = 0; n < 150 && page == 0; n++) { await Task.Delay(100); page = Apps.WindowsOf(exe).FirstOrDefault(w => !had.Contains(w.Window) && w.Title.StartsWith("S ")).Window; }
            if (page == 0) { Console.WriteLine("FAIL behind: no test page"); return 1; }
            Native.Raise(page); await Task.Delay(800);
            cover = Process.Start(new ProcessStartInfo("charmap.exe") { UseShellExecute = true })!;
            for (int n = 0; n < 50 && cover.MainWindowHandle == 0; n++) { await Task.Delay(50); cover.Refresh(); }
            var over = cover.MainWindowHandle;
            for (int n = 0; n < 5 && Native.GetForegroundWindow() != page; n++) { if (!Native.Raise(page)) await Native.RaiseHardAsync(page); await Task.Delay(200); }
            if (Native.GetForegroundWindow() != page) { Console.WriteLine($"SKIP behind: {Front.CurrentAny()?.Exe} kept the front from the test page"); return 2; }

            string last = "";
            engine.Changed += () => { if (engine.Status != last) Console.WriteLine($"  {clock.ElapsedMilliseconds,6} ms  {last = engine.Status}"); };
            engine.Trace += t => File.AppendAllText(Path.Combine(outDir, "trace.txt"), t + "\n");
            clock.Restart();
            engine.Handle(web ? "open example.com and tell me what the page says this domain is for" : kind == "calculator" ? "open calculator and work out 12 times 12 with its buttons, then tell me the result" : Request);
            // The owner goes on in another window at once, which covers the page.
            Native.SetWindowPos(over, 0, 90, 90, 1100, 800, 0);
            for (int n = 0; n < 5 && Native.GetForegroundWindow() != over; n++) if (!Native.Raise(over)) await Native.RaiseHardAsync(over);
            engine.Touched(false, over);
            await Task.Delay(100);
            var (steals, longest, at) = (0, 0L, -1L);
            var places = new HashSet<(double, double)>();
            var touches = Input.Touches;
            while (engine.Running && clock.Elapsed.TotalSeconds < 75)
            {
                var other = Native.GetForegroundWindow() != over;
                if (other && at < 0) { at = clock.ElapsedMilliseconds; steals++; Console.WriteLine($"  {at,6} ms  FRONT: {Front.CurrentAny()?.Exe} \"{Native.Title(Native.GetForegroundWindow())}\""); }
                if (!other && at >= 0) { longest = Math.Max(longest, clock.ElapsedMilliseconds - at); at = -1; }
                places.Add((Input.Pointer.X, Input.Pointer.Y));
                await Task.Delay(5);
            }
            if (at >= 0) longest = Math.Max(longest, clock.ElapsedMilliseconds - at);
            var ms = clock.ElapsedMilliseconds;
            await Task.Delay(300);
            var title = Native.Title(page);
            var own = web ? Apps.WindowsOf(exe).FirstOrDefault(w => !had.Contains(w.Window) && w.Title.StartsWith("Example Domain")).Window : page;
            if (kind != "calculator" && Front.Of(own) is { } drawn)
            {
                try { File.WriteAllBytes(Path.Combine(outDir, "covered.jpg"), Eyes.Take(drawn, false, true).Jpeg); Console.WriteLine("PASS behind.picture: the covered window gave a picture"); }
                catch (Miss m) { Console.WriteLine("NOTE behind.picture: " + m.Text); }
            }
            Console.WriteLine($"title: {title}");
            var did = kind == "calculator" ? last.Contains("144") : web ? last.Contains("documentation", StringComparison.OrdinalIgnoreCase)
                : title.Contains("a=hello_there") && title.Contains("t=second_line") && title.Contains("btn=1") && title.Contains("tick=1") && title.Contains("a_enter=1");
            Console.WriteLine($"{(did ? "PASS" : "FAIL")} behind.work in {ms} ms, still running {engine.Running}");
            // A new browser window comes up for a moment before the front goes back.
            var stayed = kind != "page" ? longest < 1000 : steals == 0;
            Console.WriteLine($"{(stayed ? "PASS" : "FAIL")} behind.front: taken {steals} times, at most {longest} ms");
            Console.WriteLine($"{(places.Count == 1 ? "PASS" : "NOTE")} behind.mouse: {places.Count} pointer places (more than one also when somebody moved the mouse)");
            var stops = true;
            if (kind == "page")
            {
                for (int n = 0; n < 5 && Native.GetForegroundWindow() != page; n++) { if (!Native.Raise(page)) await Native.RaiseHardAsync(page); await Task.Delay(150); }
                engine.Handle("type more words into Area T, then scroll down and up again, then press the button Press me five times");
                await Task.Delay(100); Native.Raise(over); await Task.Delay(1100);
                engine.Touched(false, over); engine.Touched(false, page, true); await Task.Delay(50);
                var went = engine.Running;
                engine.Touched(false, page); await Task.Delay(50);
                stops = went && !engine.Running;
                Console.WriteLine($"{(stops ? "PASS" : "FAIL")} behind.stop: went on while another window was used {went}, stopped for its own window {!engine.Running}");
            }
            return did && stayed && stops ? 0 : 1;
        }
        finally
        {
            engine.Shutdown();
            // Only what this check opened.
            foreach (var w in Apps.WindowsOf(exe).Where(w => !had.Contains(w.Window))) if (w.Window == page || w.Title.StartsWith("Example Domain")) Native.PostMessageW(w.Window, 0x10, 0, 0);
            if (kind == "calculator") foreach (var p in Process.GetProcessesByName("CalculatorApp")) using (p) try { p.Kill(); } catch (Exception) { }
            try { cover?.Kill(); } catch (Exception) { }
        }
    }
}
