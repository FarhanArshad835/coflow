using Coflow.App;
using Coflow.Core;

namespace Coflow.WindowsCheck;

/// <summary>Measures the hand mouse with the real camera. Never touches the pointer and keeps no pictures, only numbers.</summary>
internal static class HandCheck
{
    /// <summary>The practice window alone, with the app's real hooks, so that typing and the real mouse take over.</summary>
    public static int Practice()
    {
        var ui = new Thread(() =>
        {
            var app = new System.Windows.Application();
            using var hooks = new Hooks(app.Dispatcher, "f20");
            app.Run(new HandPractice(null, Settings.Load().HandSpeed, Settings.Load().HandSound, (s, on) => { var all = Settings.Load(); all.HandSpeed = s; all.HandSound = on; all.Save(); }));
        });
        ui.SetApartmentState(ApartmentState.STA); ui.Start(); ui.Join();
        return 0;
    }

    /// <summary>Plays the three sounds and measures how long asking for one takes.</summary>
    public static int Sound()
    {
        var ok = true;
        foreach (var (name, play, wave) in new (string, Func<bool>, byte[])[] { ("click", HandSound.Down, HandSound.DownWave), ("let go", HandSound.Up, HandSound.UpWave), ("right-click", HandSound.Right, HandSound.RightWave) })
        {
            var worst = 0.0; var played = true;
            for (var i = 0; i < 3; i++) { var t = HandCamera.Now; played &= play(); worst = Math.Max(worst, (HandCamera.Now - t) * 1000); Thread.Sleep(350); }
            int peak = 0, start = -1;
            for (var i = 44; i + 1 < wave.Length; i += 2) { var v = Math.Abs((int)BitConverter.ToInt16(wave, i)); peak = Math.Max(peak, v); if (start < 0 && v > 1000) start = (i - 44) / 2; }
            Console.WriteLine($"{name}: played {played}, asking took at most {worst:0.0} ms, {(wave.Length - 44) / 88.2:0} ms long, loudest {peak / 327.68:0}%, heard after {start / 44.1:0.0} ms");
            ok &= played && peak < 32000;
        }
        return ok ? 0 : 1;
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
