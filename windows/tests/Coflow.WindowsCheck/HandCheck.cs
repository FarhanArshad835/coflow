using System.IO;
using System.Text.Json;
using Coflow.App;
using Coflow.Core;

namespace Coflow.WindowsCheck;

/// <summary>Measures the hand mouse with the real camera. Never touches the pointer and keeps no pictures, only numbers.</summary>
internal static class HandCheck
{
    /// <summary>The practice window alone, with the app's real hooks, so that typing and the real mouse take over.</summary>
    public static int Practice()
    {
        // A try-out keeps its own settings, so the owner's stay as they are.
        if (Environment.GetEnvironmentVariable("COFLOW_TEST_FOLDER") is { Length: > 0 } own) Settings.CheckFolder = own;
        // For looking at the window without a camera: gone after 4 seconds, for so many seconds.
        if (double.TryParse(Environment.GetEnvironmentVariable("COFLOW_CHECK_LOST"), out var lost)) new Thread(() => { Thread.Sleep(4000); HandCamera.Broken = 1; Thread.Sleep((int)(lost * 1000)); HandCamera.Broken = 0; }) { IsBackground = true }.Start();
        var ui = new Thread(() =>
        {
            var app = new System.Windows.Application();
            using var hooks = new Hooks(app.Dispatcher, "f20");
            app.Run(new HandPractice(null, Settings.Load()));
        });
        ui.SetApartmentState(ApartmentState.STA); ui.Start(); ui.Join();
        return 0;
    }

    /// <summary>Asks for places all over the screen what lies there. Only looks: moves nothing, and prints counts and times, never names or text.</summary>
    public static int Places(int columns)
    {
        using var automation = new FlaUI.UIA3.UIA3Automation { ConnectionTimeout = TimeSpan.FromMilliseconds(300), TransactionTimeout = TimeSpan.FromMilliseconds(300) }; using var targets = new HandTargets(() => null, 14);
        int w = Native.GetSystemMetrics(0), h = Native.GetSystemMetrics(1), rows = Math.Max(1, columns * h / w), slow = 0; var count = new Dictionary<HandPlace, int>(); var ms = new List<double>(); var map = new List<string>();
        for (var y = 0; y < rows; y++)
        {
            var line = "";
            for (var x = 0; x < columns; x++)
            {
                var t = HandCamera.Now; HandPlace p; try { targets.Around(automation, new((x + 0.5) * w / columns, (y + 0.5) * h / rows), out p); } catch (Exception) { p = HandPlace.Unknown; slow++; }
                ms.Add((HandCamera.Now - t) * 1000); count[p] = count.GetValueOrDefault(p) + 1; line += p switch { HandPlace.Target => 'B', HandPlace.Nothing => '.', _ => '?' };
            }
            map.Add(line);
        }
        Console.WriteLine($"{ms.Count} places: " + string.Join(", ", count.Select(c => $"{c.Key} {c.Value}")) + $"; no answer {slow}; ms for one {ms.Order().ElementAt(ms.Count / 2):0} (slowest twentieth {ms.Order().ElementAt((int)(ms.Count * 0.95)):0})"); map.ForEach(Console.WriteLine); return 0;
    }

    /// <summary>Plays the three sounds and records what Windows really sends to the speakers, so silence cannot pass.</summary>
    public static int Sound()
    {
        using var devices = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        using var speakers = devices.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
        Console.WriteLine($"speakers: {speakers.FriendlyName}, volume {speakers.AudioEndpointVolume.MasterVolumeLevelScalar * 100:0}%, muted {speakers.AudioEndpointVolume.Mute}");
        using var sound = new HandSound(); sound.Open(); Thread.Sleep(400);
        if (sound.Problem is { } why) { Console.WriteLine("no sound: " + why); return 1; }
        var ok = true;
        foreach (var style in HandSynth.Names)
        {
            sound.Style = style; var set = HandSynth.Make(style);
            foreach (var (name, play, wave) in new (string, Action, float[])[] { ("pinch", () => sound.Pinch(), set.Pinch[0]), ("hold", () => sound.Hold(), set.Hold), ("menu", () => sound.Menu(), set.Menu), ("pick up", () => sound.Lift(), set.Lift), ("put down", () => sound.Drop(), set.Drop) })
            {
                float peak = 0; double heard = -1; var t = HandCamera.Now; play();
                while (HandCamera.Now - t < 0.75) { var v = speakers.AudioMeterInformation.MasterPeakValue; if (v > 0.01 && heard < 0) heard = (HandCamera.Now - t) * 1000; peak = Math.Max(peak, v); Thread.Sleep(1); }
                var loud = wave.Max(Math.Abs); var clean = wave.All(float.IsFinite) && loud is > 0.1f and < 0.5f && Math.Abs(wave[^2]) < 0.001f;
                Console.WriteLine($"{style} {name}: heard {heard >= 0} after {heard:0} ms, {wave.Length / 96.0:0} ms long, made at {loud * 100:0}%, clean {clean}"); ok &= heard >= 0 && clean;
            }
        }
        // The way the owner hears it: from the camera's thread, also in the lesson, where nothing may be clicked.
        using (var mouse = new HandMouse(1) { Sounds = true, Clicks = false })
        {
            Thread.Sleep(900); float peak = 0;
            var t = new Thread(() => mouse.Do([new HandAct(HandActKind.Pressed, new PointD(0, 0))])); t.Start();
            for (var end = HandCamera.Now + 0.4; HandCamera.Now < end; Thread.Sleep(1)) peak = Math.Max(peak, speakers.AudioMeterInformation.MasterPeakValue);
            Console.WriteLine($"a pinch in the lesson: heard {peak > 0.02}, loudest {peak * 100:0}%"); ok &= peak > 0.02;
        }
        return ok ? 0 : 1;
    }

    /// <summary>The camera goes and comes back, as with the lid closed: by itself, by the button, and after it did not open at all. Only counts pictures.</summary>
    public static int CameraBack()
    {
        var ok = true; var seen = 0; var waits = new List<string>(); var back = 0; string? failed = null;
        bool Until(Func<bool> done, double seconds) { for (var end = HandCamera.Now + seconds; HandCamera.Now < end; Thread.Sleep(20)) if (done()) return true; return done(); }
        void Say(string what, bool good, double from) { ok &= good; Console.WriteLine($"{(good ? "ok" : "BAD")}: {what} ({HandCamera.Now - from:0.0} s)"); }
        HandMouse Start() { var m = new HandMouse(1) { Clicks = false }; m.Seen += _ => Interlocked.Increment(ref seen); m.Waiting += w => { if (w is null) back++; else lock (waits) waits.Add(w); }; m.Failed += w => failed = w; return m; }
        try
        {
            using (var mouse = Start())
            {
                var t = HandCamera.Now; Say("pictures at the start", Until(() => seen > 5, 15), t);
                for (var kind = 1; kind <= 2; kind++)
                {
                    var name = kind == 1 ? "no pictures" : "does not open";
                    waits.Clear(); back = 0; t = HandCamera.Now; HandCamera.Broken = 1; Say($"{name}: noticed", Until(() => waits.Count > 0, 8), t);
                    HandCamera.Broken = kind; Say($"{name}: goes on trying, {waits.Count} tries", Until(() => waits.Count > 2, 20) && failed is null, t);
                    HandCamera.Broken = 0; seen = 0; t = HandCamera.Now; if (kind == 2) mouse.Again();
                    Say($"{name}: back {(kind == 2 ? "with the button" : "by itself")}", Until(() => back == 1 && seen > 5, 12), t);
                }
            }
            Thread.Sleep(800); HandCamera.Broken = 2; seen = back = 0; failed = null;
            using (var mouse = Start())
            {
                var t = HandCamera.Now; Say("no camera at the start: says so", Until(() => failed is not null, 10), t);
                HandCamera.Broken = 0; t = HandCamera.Now; mouse.Again(); mouse.Again(); Say("then the button starts it", Until(() => back == 1 && seen > 5, 12), t);
            }
        }
        finally { HandCamera.Broken = 0; }
        // On a target is on a target, also exactly in its middle, where a click needs no help.
        using (var mouse = new HandMouse(1) { Near = p => p.X is > 86 and < 90 ? new(94, 100) : null, NearRect = p => p.X is > 86 and < 130 && p.Y is > 86 and < 130 ? new RectD(90, 90, 36, 36) : null })
        {
            bool right = mouse.Under(new(108, 108)) == HandPlace.Target && mouse.Under(new(88, 100)) == HandPlace.Target && mouse.Under(new(400, 400)) != HandPlace.Target; ok &= right; Console.WriteLine($"{(right ? "ok" : "BAD")}: the middle of a target counts as a target");
        }
        return ok ? 0 : 1;
    }

    /// <summary>The recorder in the running hand mouse: on and off, a real file, and nothing kept while it is off. No camera, no clicks.</summary>
    public static int Record()
    {
        var ok = true; void Say(string what, bool good) { ok &= good; Console.WriteLine($"{(good ? "ok" : "BAD")}: {what}"); }
        var folder = Path.Combine(Path.GetTempPath(), "coflow-record-check-" + Guid.NewGuid()); Settings.CheckFolder = folder; HandCamera.Broken = 2;
        string[] Files() => Directory.Exists(HandMouse.Recordings) ? Directory.GetFiles(HandMouse.Recordings) : [];
        try
        {
            Say("off unless the owner turns it on", !new Settings().HandRecord && !JsonSerializer.Deserialize<Settings>("{}")!.HandRecord);
            using (var mouse = new HandMouse(new Settings { HandSound = false }) { Clicks = false }) mouse.Do([new(HandActKind.LeftDown, new(10, 20))]);
            Say("off: no file", Files().Length == 0);
            using (var mouse = new HandMouse(new Settings { HandSound = false, HandRecord = true, HandSpeed = 1.5 }) { Clicks = false })
            {
                mouse.Do([new(HandActKind.Move, new(5, 5)), new(HandActKind.LeftDown, new(10, 20)), new(HandActKind.LeftUp, new(10, 20))]); mouse.Recording = false;
                mouse.Do([new(HandActKind.RightClick, new(30, 40))]);
            }
            var files = Files(); Say("on: one file", files.Length == 1); if (files.Length != 1) return 1;
            var lines = HandRecord.Read(files[0]); foreach (var l in lines) Console.WriteLine("    " + l);
            Say("what it ran with, then the press and the release", lines.Count == 3 && lines[0].StartsWith("# version=") && lines[0].Contains("speed=1.500") && lines[1].Contains(",LeftDown,10,20,") && lines[1].EndsWith(",0") && lines[2].Contains(",LeftUp,"));
        }
        // The camera stays off until this program ends: the hand mouse may still be loading, and would open it.
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
        return ok ? 0 : 1;
    }

    /// <summary>What a camera really delivers, and how a hand looks to the model there. Only numbers.</summary>
    public static async Task<int> Cameras(string name, int seconds)
    {
        Console.WriteLine("cameras: " + string.Join(", ", await HandCamera.Names()));
        using var model = new HandModel(); await using var camera = new HandCamera(name); await camera.Open(); Console.WriteLine($"{camera.Name}: {camera.Format}");
        var gaps = new List<double>(); var ms = new List<double>(); var late = new List<double>(); double last = 0; int n = 0, hands = 0, same = 0; ulong sum = 0; string shape = ""; double turn = 0, size = 0, sure = 0; var side = 0.0;
        for (var end = HandCamera.Now + seconds; HandCamera.Now < end;)
        {
            if (camera.Next(500) is not { } p) continue;
            n++; shape = $"{p.Width}x{p.Height}"; if (last > 0) gaps.Add((p.Time - last) * 1000); last = p.Time;
            // The same picture again is no new picture, whatever rate the driver claims.
            ulong now = 0; for (var i = p.Width * (p.Height / 3); i < p.Width * (p.Height * 2 / 3); i += 97) now = now * 31 + p.Data[i]; if (now == sum) same++; sum = now;
            var t = HandCamera.Now; var q = model.Find(p); ms.Add((HandCamera.Now - t) * 1000); late.Add((t - p.Time) * 1000);
            if (q is null) continue; hands++; double dx = q[9].X - q[0].X, dy = q[9].Y - q[0].Y; turn = Math.Atan2(dx, -dy) * 180 / Math.PI; size = Math.Sqrt(dx * dx + dy * dy); sure = model.Sure; side = ((q[4].X - q[0].X) * -dy + (q[4].Y - q[0].Y) * dx) / size / size;
        }
        static string M(List<double> l) => l.Count == 0 ? "none" : $"{l.Order().ElementAt(l.Count / 2):0.0} (slowest twentieth {l.Order().ElementAt((int)(l.Count * 0.95)):0.0})";
        Console.WriteLine($"{shape}: {n / (double)seconds:0.0} pictures a second, {same} of {n} were repeats; ms between {M(gaps)}, ms to find the hand {M(ms)}, ms waiting in Windows {M(late)}");
        Console.WriteLine($"a hand in {hands} of {n}; last one {size:0} px, fingers point {turn:0} degrees from up, thumb side {side:0.00}, sure {sure:0.00}"); return 0;
    }

    /// <summary>
    /// The whole delay, from the screen through the camera and back into this program. Point the camera at the monitor. A window
    /// changes between dark and light a little slower than once a second, and the picture's own change is timed. Keeps only times.
    /// </summary>
    public static async Task<int> Delay(string name, int times)
    {
        await using var camera = new HandCamera(name); await camera.Open(); System.Windows.Window? w = null; using var up = new ManualResetEventSlim();
        var ui = new Thread(() => { w = new System.Windows.Window { Title = "Delay check", WindowStyle = System.Windows.WindowStyle.None, Topmost = true, ShowActivated = false, ShowInTaskbar = false, Width = 900, Height = 620, WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen, Background = System.Windows.Media.Brushes.Black }; w.Loaded += (_, _) => up.Set(); w.Show(); System.Windows.Threading.Dispatcher.Run(); });
        ui.SetApartmentState(ApartmentState.STA); ui.IsBackground = true; ui.Start(); up.Wait(); Thread.Sleep(900);
        var seen = new List<double>(); var light = false; var weak = 0; const int G = 24;
        double[] Grid(CameraPicture p) { var g = new double[G * G]; for (var y = 0; y < G; y++) for (var x = 0; x < G; x++) g[y * G + x] = p.Data[(int)((y + 0.5) * p.Height / G) * p.Width + (int)((x + 0.5) * p.Width / G)]; return g; }
        for (var k = 0; k < times; k++)
        {
            double[]? before = null; for (var end = HandCamera.Now + 0.45; HandCamera.Now < end;) if (camera.Next(200) is { } p) before = Grid(p);
            if (before is null) continue; light = !light; var t = 0.0; var on = light;
            // Counted from when the new colour is drawn. The monitor adds a few milliseconds of its own.
            w!.Dispatcher.Invoke(() => { w.Background = on ? System.Windows.Media.Brushes.White : System.Windows.Media.Brushes.Black; w.UpdateLayout(); }); w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle); t = HandCamera.Now;
            var got = -1.0; for (; HandCamera.Now - t < 0.8;) { if (camera.Next(100) is not { } p) continue; var g = Grid(p); var changed = g.Zip(before, (a, b) => (on ? a - b : b - a) > 25 ? 1 : 0).Sum(); if (changed > G * G / 16) { got = (HandCamera.Now - t) * 1000; break; } }
            if (got > 0) seen.Add(got); else weak++;
        }
        w!.Dispatcher.InvokeShutdown(); seen.Sort();
        Console.WriteLine(seen.Count < 4 ? $"{camera.Name}: the picture hardly changed ({seen.Count} of {times}). Is the camera pointing at the window?" : $"{camera.Name}: whole delay {seen[seen.Count / 2]:0} ms (from {seen[0]:0} to {seen[^1]:0}), seen {seen.Count} of {times} times"); return 0;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

    /// <summary>The call sign holds the talk key until the owner is done. With F24, which nothing listens to, and the real microphone.</summary>
    public static async Task<int> Talk()
    {
        var bad = 0; void Say(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "BAD  ") + what); if (!ok) bad++; }
        var key = Desktop.TalkKeys.First(k => k.Vk == 0x87); bool Down() => (GetAsyncKeyState((int)key.Vk) & 0x8000) != 0; var talking = false;
        using var talk = new HandTalk(on => talking = on, new Settings { Hotkey = key.Id });
        Say(!Down(), "the key is up at first");
        talk.Sign(); await Task.Delay(150); Say(Down() && talking, "one sign holds the key"); await Task.Delay(500);
        talk.Sign(); await Task.Delay(100); Say(!Down() && !talking, "a second sign lets go"); await Task.Delay(500);
        var clock = System.Diagnostics.Stopwatch.StartNew(); talk.Sign(); await Task.Delay(150); Say(Down(), "it can start again");
        while (Down() && clock.Elapsed.TotalSeconds < 20) await Task.Delay(50);
        Say(!Down(), $"it let go by itself after {clock.Elapsed.TotalSeconds:0.0} s"); await Task.Delay(400);
        talk.Sign(); await Task.Delay(150); talk.Dispose(); await Task.Delay(100); Say(!Down(), "closing the window lets go"); return bad;
    }

    /// <summary>Draws the ring's stages into one picture, on light and on dark.</summary>
    public static int Ring(string file)
    {
        var t = new Thread(() =>
        {
            var stages = new (HandActKind, double, double)[] { (HandActKind.Pressed, 0.02, 0), (HandActKind.Pressed, 0.12, 0), (HandActKind.Pressed, 9, 0.15), (HandActKind.Pressed, 9, 0.5), (HandActKind.Pressed, 9, 0.9), (HandActKind.RightClick, 0.05, 0), (HandActKind.RightClick, 0.2, 0), (HandActKind.LeftDown, 0.05, 0) };
            var all = new System.Windows.Controls.Primitives.UniformGrid { Rows = 2, Width = 88 * stages.Length, Height = 176 };
            foreach (var back in new[] { System.Windows.Media.Brushes.White, System.Windows.Media.Brushes.Black })
                foreach (var (kind, age, hold) in stages) { var f = new HandRing.Face { Width = 88, Height = 88 }; f.Set(kind, age, hold); all.Children.Add(new System.Windows.Controls.Border { Background = back, Child = f }); }
            var size = new System.Windows.Size(all.Width, all.Height); all.Measure(size); all.Arrange(new(size)); all.UpdateLayout();
            var b = new System.Windows.Media.Imaging.RenderTargetBitmap((int)all.Width * 2, (int)all.Height * 2, 192, 192, System.Windows.Media.PixelFormats.Pbgra32); b.Render(all);
            var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b)); using var o = System.IO.File.Create(file); e.Save(o);
        });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(); return 0;
    }

    /// <summary>The corner view in all its states, as one picture. Shows nothing on the screen.</summary>
    public static int Corner(string file)
    {
        // A held up hand: wrist, thumb, then four fingers from the palm to the tip.
        double[] hx = [0, -.28, -.48, -.6, -.62, -.24, -.3, -.33, -.35, 0, -.01, -.02, -.02, .2, .24, .26, .27, .38, .47, .52, .56], hy = [1, .82, .6, .38, .16, .05, -.35, -.6, -.82, 0, -.45, -.72, -.95, .06, -.35, -.6, -.82, .18, -.12, -.3, -.47];
        PointD[] Hand(double x, double y, double size, double w = 1920, double h = 1080) => hx.Select((q, i) => new PointD(x * w + q * size * Math.Min(w, h), y * h + hy[i] * size * Math.Min(w, h))).ToArray();
        HandCorner.Shown S(PointD[]? p, HandSight sight, HandSide side = HandSide.None, bool matters = false, double gone = 0, double w = 1920, double h = 1080, bool picture = true) => new(p, w, h, sight, side, matters, gone, picture);
        var states = new[]
        {
            S(Hand(.5, .5, .25), HandSight.Good), S(Hand(.5, .5, .25), HandSight.Ready), S(Hand(.45, .85, .25), HandSight.Edge, HandSide.Bottom, true), S(null, HandSight.NoHand, HandSide.Bottom, true, 1),
            S(Hand(.93, .5, .25), HandSight.Edge, HandSide.Right, true), S(Hand(.5, .5, .1), HandSight.Far, HandSide.None, true), S(Hand(.5, .5, .55), HandSight.Near, HandSide.None, true), S(Hand(.5, .85, .25), HandSight.Edge, HandSide.Bottom),
            S(null, HandSight.NoHand, HandSide.None, false, 20), S(null, HandSight.NoHand, picture: false), S(Hand(.5, .5, .3, 1080, 1920), HandSight.Good, w: 1080, h: 1920), S(null, HandSight.NoHand, HandSide.Right, true, 1),
        };
        var t = new Thread(() =>
        {
            var all = new System.Windows.Controls.Primitives.UniformGrid { Rows = 3, Width = (HandCorner.Wide + 16) * 4, Height = (HandCorner.High + 16) * 3, Background = System.Windows.Media.Brushes.White };
            foreach (var s in states) { var f = new HandCorner.Face { Width = HandCorner.Wide, Height = HandCorner.High }; f.Set(s); all.Children.Add(f); }
            var size = new System.Windows.Size(all.Width, all.Height); all.Measure(size); all.Arrange(new(size)); all.UpdateLayout();
            var b = new System.Windows.Media.Imaging.RenderTargetBitmap((int)all.Width * 2, (int)all.Height * 2, 192, 192, System.Windows.Media.PixelFormats.Pbgra32); b.Render(all);
            var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b)); using var o = File.Create(file); e.Save(o);
        });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(); return 0;
    }

    /// <summary>A real window with real buttons: a near miss finds the button, a dangerous one is left alone, and typing places are too.</summary>
    public static int Help()
    {
        var bad = 0;
        var ui = new Thread(() =>
        {
            var app = new System.Windows.Application();
            var ok = new System.Windows.Controls.Button { Content = "Save", Width = 90, Height = 28 }; var delete = new System.Windows.Controls.Button { Content = "Delete file", Width = 90, Height = 28 };
            var text = new System.Windows.Controls.TextBox { Width = 200, Height = 28 };
            var canvas = new System.Windows.Controls.Canvas { Background = System.Windows.Media.Brushes.White };
            foreach (var (e, x, y) in new (System.Windows.UIElement, double, double)[] { (ok, 60, 60), (delete, 60, 160), (text, 60, 260) }) { System.Windows.Controls.Canvas.SetLeft(e, x); System.Windows.Controls.Canvas.SetTop(e, y); canvas.Children.Add(e); }
            var w = new System.Windows.Window { Title = "Click help check", Width = 420, Height = 420, Content = canvas, Topmost = true, ShowActivated = false, WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen };
            w.Loaded += (_, _) =>
            {
                PointD At(System.Windows.UIElement e, double x, double y) { var p = e.PointToScreen(new System.Windows.Point(x, y)); return new(p.X, p.Y); }
                var cases = new[] { ("6 px above Save", At(ok, 40, -6), true, At(ok, 0, 0), At(ok, 90, 28)), ("on Save", At(ok, 40, 14), false, default, default), ("6 px above Delete", At(delete, 40, -6), false, default, default), ("in the text field, near its edge", At(text, 5, 14), false, default, default), ("in the middle of nothing", At(ok, 250, 60), false, default, default) };
                new Thread(() =>
                {
                    foreach (var (name, at, helps, from, to) in cases)
                    {
                        using var t = new HandTargets(() => at, 14); PointD? got = null; var began = HandCamera.Now; double ms = -1;
                        while (HandCamera.Now - began < 1.2) { got = t.Help(at); if (got is not null && ms < 0) { ms = (HandCamera.Now - began) * 1000; break; } Thread.Sleep(5); }
                        var good = helps ? got is { } g && g.X >= from.X && g.X <= to.X && g.Y >= from.Y && g.Y <= to.Y : got is null;
                        Console.WriteLine($"{(good ? "PASS" : "FAIL")} {name}: {(got is null ? "left alone" : $"moved onto the button, known after {ms:0} ms")}"); if (!good) bad++;
                    }
                    w.Dispatcher.BeginInvoke(() => app.Shutdown());
                }) { IsBackground = true }.Start();
            };
            app.Run(w);
        });
        ui.SetApartmentState(ApartmentState.STA); ui.Start(); ui.Join();
        return bad;
    }

    public static async Task<int> Probe(int seconds)
    {
        using var model = new HandModel();
        await using var camera = new HandCamera();
        await camera.Open();
        var pointer = new HandPointer(new RectD(0, 0, 1920, 1080)); PointD at = new(960, 540);
        List<double> gaps = new(), late = new(), work = new(), search = new(), jitter = new(); PointD[]? one = null, two = null;
        int pictures = 0, hands = 0; var acts = new Dictionary<string, int>(); double last = 0, armed = 0, size = 0; string shape = "";
        var cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
        for (var end = HandCamera.Now + seconds; HandCamera.Now < end;)
        {
            if (camera.Next(500) is not { } p) { Console.WriteLine("no picture for half a second " + camera.Broke); continue; }
            shape = $"{p.Width}x{p.Height}"; pictures++;
            var t = HandCamera.Now; var following = model.Following;
            var points = model.Find(p); var done = HandCamera.Now;
            (following ? work : search).Add((done - t) * 1000); late.Add((done - p.Time) * 1000);
            if (last > 0) gaps.Add((p.Time - last) * 1000); last = p.Time;
            if (points is not null)
            {
                hands++; size = Math.Sqrt(Math.Pow(points[0].X - points[9].X, 2) + Math.Pow(points[0].Y - points[9].Y, 2));
                // How far the palm is from the middle of its neighbours in time: noise, not movement.
                static double X(PointD[] q) => (q[0].X + q[5].X + q[9].X + q[13].X + q[17].X) / 5;
                if (one is not null && two is not null && Math.Abs(X(points) - X(two)) < 0.05 * size) jitter.Add(Math.Abs(X(one) - (X(points) + X(two)) / 2));
            }
            (two, one) = (one, points);
            foreach (var a in pointer.Step(new HandFrame(p.Time, points), at)) { at = a.At; acts[a.Kind.ToString()] = acts.GetValueOrDefault(a.Kind.ToString()) + 1; }
            if (pointer.Armed) armed += 1;
        }
        static string S(List<double> l) { if (l.Count == 0) return "none"; var o = l.Order().ToList(); return $"median {o[o.Count / 2]:0.0}, slowest twentieth {o[(int)(o.Count * 0.95)]:0.0}, worst {o[^1]:0.0}"; }
        Console.WriteLine($"camera {camera.Name} {shape}: {pictures} pictures in {seconds} s, a hand in {hands}, in control in {armed}, last hand size {size:0}px");
        Console.WriteLine($"ms between pictures: {S(gaps)}\nms following a hand: {S(work)}\nms searching: {S(search)}\nms from picture to answer: {S(late)}\npx of palm noise while nearly still: {S(jitter)}");
        Console.WriteLine($"processor: {(System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalSeconds / seconds * 100:0}% of one core\nwould have done: {string.Join(", ", acts.Select(a => $"{a.Key} {a.Value}"))}");
        return 0;
    }
}
