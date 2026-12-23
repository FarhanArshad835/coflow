using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using OsmoDive.App;
using OsmoDive.Core;

namespace OsmoDive.WindowsCheck;

/// <summary>An engine with the ask pipe under another name, the test shop behind a stand-in for the owner's window. For the skill's script.</summary>
internal static class ServeCheck
{
    public static int Run(string outDir, string pipe, string browser, int seconds)
    {
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
            {
                try { await Go(outDir, pipe, browser, seconds); } catch (Exception e) { Console.WriteLine("FAIL serve: " + e); }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        return 0;
    }

    private static async Task Go(string outDir, string pipe, string browser, int seconds)
    {
        var engine = new Engine(new Settings { Asks = true, Pictures = "live" });
        File.WriteAllText(Path.Combine(outDir, "serve-trace.txt"), "");
        engine.Trace += t => File.AppendAllText(Path.Combine(outDir, "serve-trace.txt"), t + "\n");
        await engine.StartAsync();
        var up = Stopwatch.StartNew();
        while (!engine.ClaudeReady && up.Elapsed.TotalSeconds < 40) await Task.Delay(100);
        var exe = Path.GetFileName(browser);
        var file = new Uri(Path.Combine(AppContext.BaseDirectory, "shop.html")).AbsoluteUri;
        using (Process.Start(new ProcessStartInfo(browser, $"--user-data-dir=\"{Path.GetFullPath(Path.Combine(outDir, "serve-profile"))}\" --no-first-run --no-default-browser-check --new-window --window-size=1000,850 \"{file}\"") { UseShellExecute = false })) { }
        nint shop = 0;
        for (int n = 0; n < 150 && shop == 0; n++) { await Task.Delay(100); shop = Apps.WindowsOf(exe).FirstOrDefault(w => w.Title.StartsWith("A {")).Window; }
        await Task.Delay(1500);
        using var owner = Process.Start(new ProcessStartInfo("charmap.exe") { UseShellExecute = false })!;
        for (int n = 0; n < 60 && Apps.WindowsOf("charmap.exe").Count == 0; n++) await Task.Delay(50);
        var mine = Apps.WindowsOf("charmap.exe")[0].Window;
        Native.Raise(mine);
        Engine.OwnerForChecks = mine;
        Console.WriteLine($"READY pipe={pipe} shop={shop != 0} owner in front={Native.GetForegroundWindow() == mine}");
        using var server = new AskServer(engine, Dispatcher.CurrentDispatcher, pipe);
        server.Start();
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds && !File.Exists(Path.Combine(outDir, "stop"))) await Task.Delay(200);
        Console.WriteLine($"END shop: {Native.Title(shop)} | owner window title: {Native.Title(mine)}");
        engine.Shutdown(); owner.Kill(); if (Native.IsWindow(shop)) Native.PostMessageW(shop, 0x10, 0, 0);
    }
}
