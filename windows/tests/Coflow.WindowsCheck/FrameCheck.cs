using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Coflow.App;

namespace Coflow.WindowsCheck;

/// <summary>
/// The frame around the window a program's request works in: it lies on that window and just above it, the owner's click
/// in that window does not stop the request, Take over does and answers the program, and then the frame goes.
/// </summary>
internal static class FrameCheck
{
    public static int Run(string outDir, string browser)
    {
        var failed = 0;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
            {
                try { failed = await Go(outDir, browser); } catch (Exception e) { Console.WriteLine("FAIL frame: " + e); failed = 1; }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        return failed;
    }

    private static int fails;
    private static void Check(string name, bool ok, string detail = "") { Console.WriteLine($"{(ok ? "PASS" : "FAIL")} frame.{name}{(detail.Length > 0 ? ": " + detail : "")}"); if (!ok) fails++; }

    /// <summary>The visible words of a window: its text blocks and buttons.</summary>
    private static List<string> Words(System.Windows.DependencyObject root)
    {
        var all = new List<string>();
        void Walk(object o)
        {
            if (o is System.Windows.UIElement { Visibility: not System.Windows.Visibility.Visible }) return;
            if (o is System.Windows.Controls.TextBlock t && t.Text.Length > 0) all.Add(t.Text);
            if (o is System.Windows.Controls.ContentControl { Content: string s }) all.Add(s);
            if (o is System.Windows.DependencyObject d) foreach (var k in System.Windows.LogicalTreeHelper.GetChildren(d)) Walk(k);
        }
        Walk(root);
        return all;
    }

    private static bool Ours(nint h) => h != 0 && Native.Pid(h) == Environment.ProcessId && Native.IsWindowVisible(h);

    private static async Task<int> Go(string outDir, string browser)
    {
        var engine = new Engine(new Settings { Asks = true, Pictures = "live" });
        File.WriteAllText(Path.Combine(outDir, "frame-trace.txt"), "");
        engine.Trace += t => File.AppendAllText(Path.Combine(outDir, "frame-trace.txt"), t + "\n");
        var frame = new WorkFrame(engine);
        var pill = new Overlay();
        engine.Changed += () => { frame.Update(); pill.Show(engine); };
        await engine.StartAsync();
        var up = Stopwatch.StartNew();
        while (!engine.ClaudeReady && up.Elapsed.TotalSeconds < 40) await Task.Delay(100);
        var exe = Path.GetFileName(browser);
        var file = new Uri(Path.Combine(AppContext.BaseDirectory, "shop.html")).AbsoluteUri;
        using (Process.Start(new ProcessStartInfo(browser, $"--user-data-dir=\"{Path.GetFullPath(Path.Combine(outDir, "frame-profile"))}\" --no-first-run --no-default-browser-check --new-window --window-size=1000,850 \"{file}\"") { UseShellExecute = false })) { }
        nint shop = 0;
        for (int n = 0; n < 150 && shop == 0; n++) { await Task.Delay(100); shop = Apps.WindowsOf(exe).FirstOrDefault(w => w.Title.StartsWith("A {")).Window; }
        await Task.Delay(1500);
        using var owner = Process.Start(new ProcessStartInfo("charmap.exe") { UseShellExecute = false })!;
        for (int n = 0; n < 60 && Apps.WindowsOf("charmap.exe").Count == 0; n++) await Task.Delay(50);
        var mine = Apps.WindowsOf("charmap.exe")[0].Window;
        Native.Raise(mine);
        Engine.OwnerForChecks = mine;
        Check("ready", shop != 0 && engine.ClaudeReady);

        var asked = engine.Ask("in the Brave window with the shop, read every product name and price on the page, then add the blue mug to the cart and tell me the total");
        Check("started", asked is not null);
        if (asked is null) return 1;

        // The frame comes once the request works in a window, and lies on it, just above it.
        nint work = 0, edge = 0, badge = 0;
        for (int n = 0; n < 300 && (edge == 0 || badge == 0) && !asked.IsCompleted; n++)
        {
            await Task.Delay(100);
            work = engine.WorkWindow;
            if (work == 0) continue;
            var above = Native.GetWindow(work, Native.GW_HWNDPREV);
            if (!Ours(above)) continue;
            edge = above;
            badge = Ours(Native.GetWindow(edge, Native.GW_HWNDPREV)) ? Native.GetWindow(edge, Native.GW_HWNDPREV) : 0;
        }
        Check("shown", edge != 0 && badge != 0, $"work={work} edge={edge} badge={badge} done={asked.IsCompleted}");
        if (edge != 0)
        {
            var r = Native.Shown(work); var e = Native.Rect(edge); var b = Native.Rect(badge);
            Check("on the window", e.Left == r.Left && e.Top == r.Top && e.Right == r.Right && e.Bottom == r.Bottom, $"window {r.Left},{r.Top},{r.Right},{r.Bottom} frame {e.Left},{e.Top},{e.Right},{e.Bottom}");
            Check("badge at the top", badge != 0 && b.Top == r.Top && b.Left > r.Left && b.Right < r.Right && Math.Abs((b.Left + b.Right) / 2 - (r.Left + r.Right) / 2) <= 2, $"badge {b.Left},{b.Top},{b.Right},{b.Bottom}");
            Check("not top-most", ((long)Native.GetWindowLongPtr(edge, Native.GWL_EXSTYLE) & Native.WS_EX_TOPMOST) == 0 && ((long)Native.GetWindowLongPtr(badge, Native.GWL_EXSTYLE) & Native.WS_EX_TOPMOST) == 0);
            Check("frame lets clicks through", ((long)Native.GetWindowLongPtr(edge, Native.GWL_EXSTYLE) & Native.WS_EX_TRANSPARENT) != 0);
            Check("owner window not covered", Native.GetWindow(mine, Native.GW_HWNDPREV) != edge && Native.GetWindow(mine, Native.GW_HWNDPREV) != badge);
            // The pill, which the owner always sees, has Take over too: the frame can be behind their window.
            await Task.Delay(300);
            var strip = new System.Windows.Interop.WindowInteropHelper(pill).Handle;
            Check("pill takes clicks", strip != 0 && Native.IsWindowVisible(strip) && ((long)Native.GetWindowLongPtr(strip, Native.GWL_EXSTYLE) & Native.WS_EX_TRANSPARENT) == 0);
            Check("pill names the window", Words(pill).Any(w => w == "Take over") && Words(pill).Any(w => w.StartsWith("in ", StringComparison.Ordinal)), string.Join(" / ", Words(pill)));
        }

        // The owner's click in the window the request works in is theirs and does not stop it.
        if (work != 0 && !asked.IsCompleted)
        {
            engine.Touched(false, work, false);
            await Task.Delay(600);
            Check("click goes on", !asked.IsCompleted && engine.WorkWindow != 0);
        }

        // Take over stops it, answers the program, and the frame goes.
        if (!asked.IsCompleted)
        {
            engine.TakeOver();
            var answer = await Task.WhenAny(asked, Task.Delay(3000)) == asked ? await asked : (false, "no answer");
            Check("take over answers", !answer.Item1 && answer.Item2.Contains("Take over"), answer.Item2);
            await Task.Delay(400);
            Check("frame gone", edge == 0 || !Native.IsWindowVisible(edge));
        }
        else Check("take over answers", false, "the request ended before Take over: " + (await asked).Said);

        engine.Shutdown(); owner.Kill(); if (Native.IsWindow(shop)) Native.PostMessageW(shop, 0x10, 0, 0);
        return fails;
    }
}
