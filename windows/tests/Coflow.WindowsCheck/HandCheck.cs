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
            app.Run(new HandPractice(null, Settings.Load().HandSpeed, s => { var all = Settings.Load(); all.HandSpeed = s; all.Save(); }));
        });
        ui.SetApartmentState(ApartmentState.STA); ui.Start(); ui.Join();
        return 0;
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
