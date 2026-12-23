using System.Diagnostics;
using System.Drawing;
using System.IO;
using OsmoDive.App;
using OsmoDive.Core;
using Forms = System.Windows.Forms;

namespace OsmoDive.WindowsCheck;

// Does OsmoDive see the screen? A second process shows a window of painted shapes. UI Automation has no names for them,
// so only a picture can tell where they are. The engine gets a typed request, as from the typed box, and the window
// writes down which shape was really clicked. Needs Claude Code signed in; uses a few turns of the plan.
//
//   OsmoDive.WindowsCheck.exe --eyes --out <folder> [--pictures live|needed|off] [--ask "a request for the real desktop"]
internal static class EyesCheck
{
    private const string Title = "OsmoDive eyes check";
    private const string Request = "Click the green circle. A purple square then appears somewhere: click that too.";

    /// <summary>The window to look at. Runs in its own process, because OsmoDive never controls its own windows.</summary>
    public static int Target(string log)
    {
        Forms.Application.SetHighDpiMode(Forms.HighDpiMode.PerMonitorV2);
        var purple = false;
        var form = new Canvas { Text = Title, ClientSize = new Size(900, 600), StartPosition = Forms.FormStartPosition.CenterScreen, BackColor = Color.White, TopMost = true };
        Rectangle Red() => new(80, 80, 150, 150);
        Rectangle Green() => new(600, 330, 150, 150);
        Rectangle Blue() => new(350, 120, 150, 150);
        Rectangle Purple() => new(110, 400, 120, 120);
        form.Paint += (_, e) =>
        {
            e.Graphics.FillRectangle(Brushes.Red, Red());
            e.Graphics.FillEllipse(Brushes.Green, Green());
            e.Graphics.FillEllipse(Brushes.Blue, Blue());
            if (purple) e.Graphics.FillRectangle(Brushes.Purple, Purple());
        };
        form.MouseDown += (_, e) =>
        {
            var hit = purple && Purple().Contains(e.Location) ? "purple" : Green().Contains(e.Location) ? "green" : Red().Contains(e.Location) ? "red" : Blue().Contains(e.Location) ? "blue" : "nothing";
            File.AppendAllText(log, hit + "\n");
            if (hit == "green") { purple = true; form.Invalidate(); }
        };
        Forms.Application.Run(form);
        return 0;
    }

    private sealed class Canvas : Forms.Form { public Canvas() { DoubleBuffered = true; } }

    public static int Run(string outDir, string pictures, string? ask = null)
    {
        var code = 1;
        // The engine lives on a UI thread with a message loop, as in the app.
        var ui = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new Forms.WindowsFormsSynchronizationContext());
            var start = new Forms.Timer { Interval = 1 };
            start.Tick += async (_, _) =>
            {
                start.Stop();
                try { code = ask == "bench" ? await Bench(outDir) : ask == "pastes" ? await Pastes() : ask is "sums" or "sums-plain" ? await Sums(pictures, ask == "sums") : ask is null ? await Go(outDir, pictures) : await Ask(ask, pictures); }
                catch (Exception e) { Console.WriteLine("FAIL eyes: " + e); }
                Forms.Application.ExitThread();
            };
            start.Start();
            Forms.Application.Run();
        });
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start(); ui.Join();
        return code;
    }

    /// <summary>Runs one typed request on the real desktop and prints every round. It acts on real apps.</summary>
    private static async Task<int> Ask(string request, string pictures)
    {
        var engine = new Engine(new Settings { Pictures = pictures });
        try
        {
            var clock = Stopwatch.StartNew();
            await engine.StartAsync();
            while (!engine.ClaudeReady && clock.Elapsed.TotalSeconds < 90) await Task.Delay(200);
            var lose = (Environment.GetEnvironmentVariable("OSMODIVE_LOSE") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            engine.Lose = name => { if (!lose.Remove(name)) return false; Console.WriteLine($"          LOST click {name}"); return true; };
            // With OSMODIVE_SHOTS set, a picture is kept from before and after every drag, to compare the aim with the result.
            var shots = Environment.GetEnvironmentVariable("OSMODIVE_SHOTS"); var drags = 0;
            void Keep(string name)
            {
                if (Front.Current() is not { } f) return;
                var r = Native.Rect(f.Hwnd);
                using var b = new Bitmap(Math.Max(1, r.Right - r.Left), Math.Max(1, r.Bottom - r.Top));
                using (var g = Graphics.FromImage(b)) g.CopyFromScreen(r.Left, r.Top, 0, 0, b.Size);
                b.Save(Path.Combine(shots!, name));
            }
            ClaudeSession.Timeline = t => Console.WriteLine($"{clock.ElapsedMilliseconds,6} ms   MODEL {t}");
            engine.Trace = t =>
            {
                Console.WriteLine($"{clock.ElapsedMilliseconds,6} ms {t}");
                if (shots is null) return;
                if (t.StartsWith("  AI: drag", StringComparison.Ordinal)) { Keep($"{++drags:00}a.png"); File.AppendAllText(Path.Combine(shots, "drags.txt"), $"{drags:00} {t.Trim()}\n"); }
                if (t.StartsWith("  DID: dragged", StringComparison.Ordinal)) { Thread.Sleep(450); Keep($"{drags:00}b.png"); }
            };
            // OSMODIVE_YES holds the start of a practice window's title. Questions are counted, and answered Yes only there and never for money.
            var yes = Environment.GetEnvironmentVariable("OSMODIVE_YES");
            string? asked = null;
            engine.Changed += () =>
            {
                if (engine.Phase != Phase.Asking) { asked = null; return; }
                if (engine.Question is null || asked == engine.Question || yes is null) return;
                asked = engine.Question;
                var ours = Front.Current() is { } f && Native.Title(f.Hwnd).StartsWith(yes, StringComparison.Ordinal) && !System.Text.RegularExpressions.Regex.IsMatch(asked ?? "", "(?i)pay|buy|order");
                Console.WriteLine($"{clock.ElapsedMilliseconds,6} ms   ASKED {asked} -> {(ours ? "yes" : "no")}");
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() => engine.Reply(ours));
            };
            // "a||b" runs one after the other. Calculator is closed in between, so each one starts cold.
            foreach (var one in request.Split("||"))
            {
                clock.Restart();
                engine.Handle(one);
                while (engine.Running && clock.Elapsed.TotalSeconds < int.Parse(Environment.GetEnvironmentVariable("OSMODIVE_SECS") ?? "60")) await Task.Delay(10);
                Console.WriteLine($"{clock.ElapsedMilliseconds,6} ms ENDED {engine.Status}; front {Front.Current()?.Exe}\n");
                if (!request.Contains("||")) continue;
                foreach (var p in Process.GetProcessesByName("CalculatorApp")) using (p) p.Kill();
                await Task.Delay(800);
            }
            return 0;
        }
        finally { engine.Shutdown(); }
    }

    /// <summary>How long each model takes to its first step and to the whole plan, with and without a picture. Calculator only; nothing is clicked.</summary>
    private static async Task<int> Bench(string outDir)
    {
        var apps = await Apps.LoadAsync();
        await apps.Open(apps.Find("Calculator")!.Value.Entry, CancellationToken.None);
        await Task.Delay(1500);
        if (Front.Current() is not { } front || !front.Exe.StartsWith("Calc", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine("Calculator is not in front"); return 1; }
        using var screen = await Task.Run(() => new Screen());
        var shot = (await Task.Run(() => screen.Scan(front)))!;
        var full = Eyes.Take(front, false);
        foreach (var model in new[] { "claude-sonnet-5-5", "claude-haiku-5-5" })
        {
            using var brain = new ClaudeSession(model, true, Path.GetFullPath(outDir), apps.Names);
            await foreach (var _ in brain.Lines("App: none\nTargets:\n(none)\nRequest: reply done")) { }
            foreach (var withPicture in new[] { true, false })
                for (int i = 0; i < 5; i++)
                {
                    int a = 12 + i, b = 8 - i % 3;
                    var picture = withPicture ? full : null;
                    var turn = Prompt.Turn(shot.App, shot.Targets, $"work out {a} times {b}", Array.Empty<string>(), pictures: withPicture, picture: picture);
                    var clock = Stopwatch.StartNew(); long first = 0; var lines = new List<string>();
                    await foreach (var line in Step.Pieces(brain.Lines(turn, picture))) { if (line.Trim().Length == 0) continue; if (first == 0) first = clock.ElapsedMilliseconds; lines.Add(line.Trim()); }
                    Console.WriteLine($"{model} picture={withPicture} first={first} all={clock.ElapsedMilliseconds} | {a}x{b}: {string.Join(" / ", lines)}");
                }
        }
        return 0;
    }

    /// <summary>Sums typed at human speed into the engine, as the typed box does it, with the answer read back from Calculator.</summary>
    private static async Task<int> Sums(string pictures, bool early)
    {
        var engine = new Engine(new Settings { Pictures = pictures });
        var wrong = 0;
        try
        {
            await engine.StartAsync();
            for (int n = 0; n < 200 && !engine.ClaudeReady; n++) await Task.Delay(100);
            var apps = await Apps.LoadAsync();
            await apps.Open(apps.Find("Calculator")!.Value.Entry, CancellationToken.None);
            await Task.Delay(1200);
            if (Front.Current() is not { } front) return 1;
            using var reader = await Task.Run(() => new Screen());
            var said = new List<string>();
            engine.Trace = said.Add;
            foreach (var (a, b) in new[] { (17, 6), (15, 8), (23, 7), (18, 9), (27, 6), (46, 3), (19, 7), (36, 8), (17, 6), (58, 4) })
            {
                said.Clear();
                var text = $"work out {a} times {b}";
                engine.Prepare();
                for (int n = 5; early && n <= text.Length; n++) { if (n % 5 == 0 || n == text.Length) engine.Drafting(text[..n], front.Hwnd); await Task.Delay(70); }
                await Task.Delay(300);
                var clock = Stopwatch.StartNew();
                engine.Handle(text);
                while (engine.Running) await Task.Delay(10);
                var ms = clock.ElapsedMilliseconds;
                await Task.Delay(200);
                var shows = string.Join(" ", await Task.Run(() => reader.Words(front))).Replace(",", "");
                var ok = System.Text.RegularExpressions.Regex.IsMatch(shows, $@"(?<!\d){a * b}(?!\d)");
                if (!ok) wrong++;
                Console.WriteLine($"{(ok ? "ok   " : "WRONG")} {a} x {b} = {a * b} in {ms} ms | {string.Join(" ", said.Select(x => x.Trim()))}{(ok ? "" : " | SHOWS " + Prompt.Quote(shows, 200))}");
            }
            Console.WriteLine($"{wrong} wrong of 10");
            return wrong == 0 ? 0 : 1;
        }
        finally { engine.Shutdown(); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool CloseClipboard();

    /// <summary>Text into new Notepad tabs, pasted with different things on the clipboard and typed key by key. The tabs are emptied and closed.</summary>
    private static async Task<int> Pastes()
    {
        var apps = await Apps.LoadAsync();
        await apps.Open(apps.Find("Notepad")!.Value.Entry, CancellationToken.None);
        await Task.Delay(800);
        using var screen = await Task.Run(() => new Screen());
        var wrong = 0;
        const string Words = "In the wild, axolotls live only in the lakes of Xochimilco and Chalco near Mexico City.\nThey are critically endangered, with roughly 50 to 1,000 adults left.";
        async Task Try(string name, bool paste)
        {
            Input.Keys(new[] { "ctrl", "n" }); await Task.Delay(500);
            if (Front.Current() is not { } front || !front.Exe.Equals("notepad.exe", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Notepad is not in front");
            var focus = await Task.Run(() => screen.Focus(front));
            var had = focus is { } f0 ? await Task.Run(() => screen.TextOf(f0.Element)) : "no focus";
            if (had is { Length: > 0 }) { Console.WriteLine($"SKIP {name}: the new tab is not empty or has no focus: {Prompt.Quote(had, 40)}"); wrong++; return; }
            var el = focus!.Value.Element;
            var clock = Stopwatch.StartNew(); var reads = 0; var did = true;
            if (paste) did = await Paste.Text(Words, () => { }, async () => { reads++; return await Task.Run(() => screen.TextOf(el)) == Screen.Even(Words); }, CancellationToken.None);
            else await Input.Type(Words, () => { }, () => Task.CompletedTask, CancellationToken.None);
            var ms = clock.ElapsedMilliseconds;
            await Task.Delay(150);
            var now = await Task.Run(() => screen.TextOf(el));
            var ok = now == Screen.Even(Words);
            if (!ok) wrong++;
            Console.WriteLine($"{(ok ? "ok   " : "WRONG")} {name}: {ms} ms, pasted={did}, reads={reads}, role={focus.Value.Target.Role}{(ok ? "" : ", shows " + (now is null ? "nothing readable" : Prompt.Quote(now, 200)))}");
            Input.Keys(new[] { "ctrl", "a" }); await Task.Delay(60); Input.Keys(new[] { "delete" }); await Task.Delay(100); Input.Keys(new[] { "ctrl", "w" }); await Task.Delay(300);
        }
        Console.WriteLine("clipboard now: " + string.Join(", ", Forms.Clipboard.GetDataObject()?.GetFormats(false) ?? Array.Empty<string>()));
        for (int i = 0; i < 2; i++) await Try("paste, clipboard as it is", true);
        // Another program holds the clipboard while the text should go in (the new tab takes 500 ms of this).
        var held = new ManualResetEventSlim();
        var holder = new Thread(() => { if (OpenClipboard(0)) { held.Set(); Thread.Sleep(900); CloseClipboard(); } else held.Set(); });
        holder.Start(); held.Wait();
        await Try("paste, clipboard busy", true);
        holder.Join();
        await Try("paste, afterwards", true);
        for (int i = 0; i < 3; i++) await Try("key by key", false);
        return wrong == 0 ? 0 : 1;
    }

    private static async Task<int> Go(string outDir, string pictures)
    {
        var log = Path.GetFullPath(Path.Combine(outDir, "clicks.txt"));
        File.WriteAllText(log, "");
        // Never saved, so the owner's own settings stay as they are. Nobody is here to answer Yes, and the only window used is ours.
        var engine = new Engine(new Settings { Pictures = pictures, Asks = false });
        using var target = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { ArgumentList = { "--target", log }, UseShellExecute = false })!;
        try
        {
            var clock = Stopwatch.StartNew();
            await engine.StartAsync();
            while (!engine.ClaudeReady && clock.Elapsed.TotalSeconds < 90) await Task.Delay(200);
            Console.WriteLine($"claude: {engine.Claude} ({clock.ElapsedMilliseconds} ms)");
            if (!engine.ClaudeReady) return 1;

            target.Refresh();
            var hwnd = target.MainWindowHandle;
            Native.Raise(hwnd);
            await Task.Delay(500);
            if (Front.Current() is not { } front || front.Pid != target.Id) { Console.WriteLine("FAIL eyes: the test window did not come to the front"); return 1; }

            clock.Restart();
            var picture = Eyes.Take(front, false);
            Console.WriteLine($"picture: {picture.Width}x{picture.Height}, {picture.Jpeg.Length / 1024} KB in {clock.ElapsedMilliseconds} ms, area {picture.Area}");
            File.WriteAllBytes(Path.Combine(outDir, "eyes.jpg"), picture.Jpeg);

            string last = "";
            engine.Changed += () => { if (engine.Status != last) Console.WriteLine($"  {clock.ElapsedMilliseconds,6} ms  {last = engine.Status}"); };
            clock.Restart();
            engine.Handle(Request);
            while (engine.Running && clock.Elapsed.TotalSeconds < 120) await Task.Delay(100);
            var clicks = File.ReadAllLines(log);
            var ok = clicks.SequenceEqual(new[] { "green", "purple" });
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")} eyes ({pictures}): clicked [{string.Join(", ", clicks)}] in {clock.ElapsedMilliseconds} ms");
            return ok ? 0 : 1;
        }
        finally
        {
            engine.Shutdown();
            if (!target.HasExited) target.Kill();
        }
    }
}
