using System.Diagnostics; using System.Text.Json; using Coflow.Core;

/// <summary>
/// No chance at all: every joint of the hand on its own, every two and every three of them together, at every degree. The hand goes there from
/// where it lies easy, stays a moment and comes back. Whatever Coflow clicks while thumb and index finger are apart is wrong.
/// </summary>
static class Sweep
{
    /// <summary>A network to ask beside the rules, and how sure it must be. Null: the rules alone.</summary>
    public static HandSense? Net; public static double Agree = 0.2, Clear = 0;
    private static HandPointer Asked(HandPointer p) { if (Net is not null) { p.Second = new HandSense(Net); p.SecondSure = (Agree, 2, Clear); } return p; }

    private sealed class Count { public long Moves, Cannot, Touch, Near, Clicks, Menus, Scrolls, Calls, NearClicks; public readonly int[] Least = [999, 999, 999], Most = [-999, -999, -999]; public void Add(Count o) { Moves += o.Moves; Cannot += o.Cannot; Touch += o.Touch; Near += o.Near; Clicks += o.Clicks; Menus += o.Menus; Scrolls += o.Scrolls; Calls += o.Calls; NearClicks += o.NearClicks; for (var i = 0; i < 3; i++) { Least[i] = Math.Min(Least[i], o.Least[i]); Most[i] = Math.Max(Most[i], o.Most[i]); } } }
    private const float Skin = 1.6f, Close = 2.6f; private const double Picture = 1 / 30.0;

    /// <summary>Together: 1, 2 or 3 joints. Step: degrees. Seconds: how long the way there takes.</summary>
    public static void Run(int together, int step, double[] seconds, (double Along, double Across)[] cameras, HandTuning tuning, ParallelOptions par, string file, bool[] ways, int part = 0, int parts = 1)
    {
        var sets = new List<int[]>(); for (var a = 0; a < 21; a++) { if (together == 1) sets.Add([a]); for (var b = a + 1; together > 1 && b < 21; b++) { if (together == 2) sets.Add([a, b]); for (var c = b + 1; together > 2 && c < 21; c++) sets.Add([a, b, c]); } }
        sets = sets.Where((_, i) => i % parts == part).ToList();
        var all = new Dictionary<(bool Desk, string Joints), Count>(); var clock = Stopwatch.StartNew(); long done = 0; var jobs = new List<(bool Desk, int[] Set, double S, (double, double) Cam, int First)>();
        foreach (var desk in ways) foreach (var set in sets) { if (desk && set.Contains(1)) continue; foreach (var s in seconds) foreach (var cam in cameras) for (var v = Arm.Every[set[0]].Low; v <= Arm.Every[set[0]].High; v += step) jobs.Add((desk, set, s, cam, v)); }
        var shown = 0.0; Console.WriteLine($"{sets.Count} sets of {together} joints, {jobs.Count:#,0} rows");
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(jobs, true), par, job =>
        {
            var c = Row(job.Desk, job.Set, job.First, step, job.S, job.Cam, tuning); var name = string.Join(" + ", job.Set.Select(j => Arm.Every[j].Name));
            lock (all) { if (!all.TryGetValue((job.Desk, name), out var was)) all[(job.Desk, name)] = was = new(); was.Add(c); done += c.Moves; if (clock.Elapsed.TotalSeconds - shown > 30) { shown = clock.Elapsed.TotalSeconds; Console.WriteLine($"{shown / 60,6:0.0} min  {done:#,0} movements, {done / shown:#,0} a second"); Save(); } }
        });
        void Save() => File.WriteAllText(file, JsonSerializer.Serialize(all.Select(q => new { desk = q.Key.Desk, joints = q.Key.Joints, q.Value.Moves, q.Value.Cannot, q.Value.Touch, q.Value.Near, q.Value.Clicks, q.Value.Menus, q.Value.Scrolls, q.Value.Calls, q.Value.NearClicks, q.Value.Least, q.Value.Most })));
        Save(); Console.WriteLine($"DONE {done:#,0} movements in {clock.Elapsed.TotalSeconds:0} s");
    }

    /// <summary>The first joint stays the same for a whole row; the others go through all their degrees.</summary>
    private static Count Row(bool desk, int[] set, int first, int step, double seconds, (double Along, double Across) cam, HandTuning tuning, List<string>? tell = null, int[]? only = null)
    {
        var n = new Count(); var arm = new Arm(desk, 1, new(desk ? 75 : 55, cam.Along, cam.Across)); var easy = arm.Easily(); var now = (float[])easy.Clone(); PointD cursor = new(960, 540); double t = 0; float least = 99; int clicks = 0, menus = 0, scrolls = 0, calls = 0;
        // Over buttons everywhere: that is where the rules click most easily.
        HandPointer? p = null; void Tick() { t += Picture; var see = arm.See(now, out var apart, out _); least = Math.Min(least, apart); var acts = p!.Step(new HandFrame(t, see), cursor); foreach (var a in acts) { cursor = a.At; if (a.Kind == HandActKind.LeftDown) clicks++; else if (a.Kind == HandActKind.RightClick) menus++; else if (a.Kind == HandActKind.Wheel) scrolls++; else if (a.Kind == HandActKind.Call) calls++; if (a.Kind != HandActKind.Move) tell?.Add($"{t:0.00} {a.Kind}"); } }
        void Fresh() { p = Asked(new(new(0, 0, 1920, 1080), tuning) { OnDesk = desk, Fingers = desk, Speed = desk ? 1.5 : 1, Place = _ => HandPlace.Target }); easy.CopyTo(now, 0); for (var i = 0; i < 24; i++) Tick(); }
        var goal = new int[set.Length]; goal[0] = first; Fresh(); var way = Math.Max(1, (int)Math.Round(seconds / Picture));
        void One()
        {
            if (only is not null && !goal.SequenceEqual(only)) return;
            for (var i = 0; i < set.Length; i++) now[set[i]] = goal[i]; arm.See(now, out _, out var through); for (var i = 0; i < set.Length; i++) now[set[i]] = easy[set[i]]; if (through > 0.25f) { n.Cannot++; return; }
            if (!p!.Armed) Fresh(); cursor = new(960, 540); clicks = menus = scrolls = calls = 0; least = 99;
            for (var k = 1; k <= way; k++) { var u = k / (float)way; u = u * u * u * (10 - 15 * u + 6 * u * u); for (var i = 0; i < set.Length; i++) now[set[i]] = easy[set[i]] + (goal[i] - easy[set[i]]) * u; Tick(); } for (var k = 0; k < 6; k++) Tick();
            for (var k = 1; k <= way; k++) { var u = 1 - k / (float)way; u = u * u * u * (10 - 15 * u + 6 * u * u); for (var i = 0; i < set.Length; i++) now[set[i]] = easy[set[i]] + (goal[i] - easy[set[i]]) * u; Tick(); } for (var k = 0; k < 14; k++) Tick();
            n.Moves++; if (scrolls > 0) n.Scrolls++; if (calls > 0) n.Calls++; if (least < Skin) { n.Touch++; return; } if (least < Close) { n.Near++; if (clicks + menus > 0) n.NearClicks++; return; }
            if (menus > 0) n.Menus++; else if (clicks > 0) n.Clicks++; if (clicks + menus > 0) for (var i = 0; i < set.Length; i++) { n.Least[i] = Math.Min(n.Least[i], goal[i]); n.Most[i] = Math.Max(n.Most[i], goal[i]); }
        }
        if (set.Length == 1) One(); else for (goal[1] = Arm.Every[set[1]].Low; goal[1] <= Arm.Every[set[1]].High; goal[1] += step) if (set.Length == 2) One(); else for (goal[2] = Arm.Every[set[2]].Low; goal[2] <= Arm.Every[set[2]].High; goal[2] += step) One();
        return n;
    }

    // ---- all joints at once, the way hands really move ----

    /// <summary>Whole hands: for index, middle, ring and little finger how far knuckle and middle joint bend and the finger spreads, then the thumb.</summary>
    private static readonly (string Name, float[] Angles, bool Pinch)[] Shapes = [
        ("flat hand", [0, 2, 0, 0, 2, 0, 0, 2, 0, 0, 2, 0, 0, 0, 0, 0], false), ("spread fingers", [0, 5, 12, 0, 5, 0, 0, 5, -10, 0, 8, -15, -18, -10, 0, 0], false), ("relaxed", [20, 35, 0, 25, 40, 0, 28, 42, 0, 30, 40, 0, 0, 6, 16, 18], false),
        ("fist, thumb across", [80, 98, 0, 82, 100, 0, 84, 100, 0, 85, 95, 0, 30, 25, 45, 55], false), ("fist, thumb up", [80, 98, 0, 82, 100, 0, 84, 100, 0, 85, 95, 0, -20, -20, 0, 0], false), ("loose fist", [55, 70, 0, 60, 75, 0, 62, 75, 0, 62, 70, 0, 15, 12, 30, 30], false),
        ("pointing", [5, 8, 0, 75, 95, 0, 80, 98, 0, 82, 92, 0, 28, 20, 40, 45], false), ("two fingers", [5, 6, 4, 5, 6, -2, 80, 98, 0, 82, 92, 0, 32, 22, 42, 50], false), ("holding a cup", [35, 48, 3, 38, 50, 0, 42, 52, -3, 46, 50, -6, 10, -5, 18, 20], false), ("holding a phone", [25, 60, 4, 30, 65, 0, 34, 66, -3, 38, 62, -6, -8, -8, 12, 15], false),
        ("holding a pen", [48, 55, 0, 55, 62, 0, 65, 78, 0, 70, 80, 0, 24, 14, 28, 25], false), ("typing", [22, 42, 2, 26, 45, 0, 28, 46, -2, 28, 40, -5, 0, 4, 14, 12], false), ("carrying a bag", [10, 95, 0, 12, 98, 0, 14, 98, 0, 16, 92, 0, 5, 4, 15, 15], false), ("thumb to middle finger", [18, 30, 0, 52, 50, 0, 32, 42, 0, 30, 40, 0, 20, 14, 28, 24], false),
        ("thumb to little finger", [10, 18, 0, 14, 22, 0, 35, 45, 0, 58, 55, 0, 44, 34, 35, 35], false), ("call sign", [80, 98, 0, 82, 100, 0, 82, 98, 0, 5, 5, -12, -20, -18, 0, 0], false), ("claw", [-10, 85, 4, -10, 88, 0, -10, 88, -4, -8, 80, -8, -10, 0, 20, 50], false)];

    /// <summary>From every shape to every other, stopping at every so many percent of the way, staying there, and back. All joints move at once; the wrist too when it turns along.</summary>
    public static void Whole(int percent, double[] seconds, (double Along, double Across)[] cameras, HandTuning tuning, ParallelOptions par, string file, bool[] ways)
    {
        var jobs = new List<(bool Desk, int A, int B, double S, (double, double) Cam, int Wrist)>(); foreach (var desk in ways) for (var a = 0; a < Shapes.Length; a++) for (var b = 0; b < Shapes.Length; b++) if (a != b) foreach (var s in seconds) foreach (var c in cameras) foreach (var w in new[] { -1, 0, 1 }) jobs.Add((desk, a, b, s, c, w));
        var all = new Dictionary<(bool, string), Count>(); var clock = Stopwatch.StartNew(); long done = 0; Console.WriteLine($"{jobs.Count:#,0} ways from one shape to another");
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(jobs, true), par, j => { var c = Between(j.Desk, Shapes[j.A].Angles, Shapes[j.B].Angles, percent, j.S, j.Cam, j.Wrist, tuning); lock (all) { var key = (j.Desk, Shapes[j.A].Name + " > " + Shapes[j.B].Name); if (!all.TryGetValue(key, out var was)) all[key] = was = new(); was.Add(c); done += c.Moves; } });
        File.WriteAllText(file, JsonSerializer.Serialize(all.Select(q => new { desk = q.Key.Item1, joints = q.Key.Item2, q.Value.Moves, q.Value.Cannot, q.Value.Touch, q.Value.Near, q.Value.Clicks, q.Value.Menus, q.Value.Scrolls, q.Value.Calls, q.Value.NearClicks, q.Value.Least, q.Value.Most }))); Console.WriteLine($"DONE {done:#,0} movements in {clock.Elapsed.TotalSeconds:0} s");
    }

    private static Count Between(bool desk, float[] a, float[] b, int percent, double seconds, (double Along, double Across) cam, int wrist, HandTuning tuning)
    {
        var n = new Count(); var arm = new Arm(desk, 1, new(desk ? 75 : 55, cam.Along, cam.Across)); var easy = arm.Easily(); var now = (float[])easy.Clone(); PointD cursor = new(960, 540); double t = 0; float least = 99; int clicks = 0, menus = 0, scrolls = 0, calls = 0; HandPointer? p = null;
        // On the desk a finger that is bent less than it lies would go through it: there it lies.
        void Put(float u) { for (var i = 0; i < 16; i++) now[5 + i] = a[i] + (b[i] - a[i]) * u; now[2] = easy[2] + 10 * wrist * u; now[3] = easy[3] + 12 * wrist * u; if (desk) { arm.See(now, out _, out var through); for (var k = 0; k < 12 && through > 0.2f; k++) { for (var f = 0; f < 4; f++) now[5 + f * 3] -= 4; now[18] -= 3; arm.See(now, out _, out through); } } }
        void Tick() { t += Picture; var see = arm.See(now, out var apart, out _); least = Math.Min(least, apart); foreach (var e in p!.Step(new HandFrame(t, see), cursor)) { cursor = e.At; if (e.Kind == HandActKind.LeftDown) clicks++; else if (e.Kind == HandActKind.RightClick) menus++; else if (e.Kind == HandActKind.Wheel) scrolls++; else if (e.Kind == HandActKind.Call) calls++; } }
        void Fresh() { p = Asked(new(new(0, 0, 1920, 1080), tuning) { OnDesk = desk, Fingers = desk, Speed = desk ? 1.5 : 1, Place = _ => HandPlace.Target }); easy.CopyTo(now, 0); for (var i = 0; i < 24; i++) Tick(); }
        Fresh(); var way = Math.Max(1, (int)Math.Round(seconds / Picture));
        for (var stop = percent; stop <= 100; stop += percent)
        {
            if (!p!.Armed) Fresh(); cursor = new(960, 540); var from = (float[])now.Clone(); Put(0); var start = (float[])now.Clone(); for (var k = 1; k <= 8; k++) { for (var i = 0; i < 21; i++) now[i] = from[i] + (start[i] - from[i]) * k / 8f; Tick(); } for (var k = 0; k < 8; k++) Tick();
            clicks = menus = scrolls = calls = 0; least = 99; for (var k = 1; k <= way; k++) { var u = k / (float)way; Put(u * u * u * (10 - 15 * u + 6 * u * u) * stop / 100f); Tick(); } for (var k = 0; k < 6; k++) Tick(); for (var k = way - 1; k >= 0; k--) { var u = k / (float)way; Put(u * u * u * (10 - 15 * u + 6 * u * u) * stop / 100f); Tick(); } for (var k = 0; k < 12; k++) Tick();
            n.Moves++; if (scrolls > 0) n.Scrolls++; if (calls > 0) n.Calls++; if (least < Skin) n.Touch++; else if (least < Close) { n.Near++; if (clicks + menus > 0) n.NearClicks++; } else { if (menus > 0) n.Menus++; else if (clicks > 0) n.Clicks++; if (clicks + menus > 0) { n.Least[0] = Math.Min(n.Least[0], stop); n.Most[0] = Math.Max(n.Most[0], stop); } }
        }
        return n;
    }

    /// <summary>What the rules measure of every shape.</summary>
    public static void Look()
    {
        foreach (var desk in new[] { true, false })
        {
            Console.WriteLine($"{(desk ? "on the desk" : "held up"),-24} gap  cm apart  index long  middle long  thumb-index joints  tips from knuckles  straight"); var arm = new Arm(desk, 1, new(desk ? 75 : 55)); var easy = arm.Easily();
            void Show(string name, PointD[] o, float cm) { double L(int a, int b) => Math.Sqrt((o[a].X - o[b].X) * (o[a].X - o[b].X) + (o[a].Y - o[b].Y) * (o[a].Y - o[b].Y)); var z = L(0, 9); double Out(int t, int m) => L(0, t) / L(0, m); Console.WriteLine($"{name,-24} {L(4, 8) / z:0.00} {cm,8:0.0} {L(5, 8) / z,10:0.00} {L(9, 12) / z,12:0.00} {L(3, 7) / z,15:0.00} {(L(12, 9) + L(16, 13) + L(20, 17)) / 3 / z,20:0.00} {(Out(12, 10) + Out(16, 14) + Out(20, 18)) / 3,14:0.00}"); }
            foreach (var (name, a, _) in Shapes) { var now = (float[])easy.Clone(); for (var i = 0; i < 16; i++) now[5 + i] = a[i]; Show(name, arm.See(now, out var cm, out _), cm); }
            var q = desk ? Arm.RestDesk : Arm.RestAir; foreach (var pinch in new[] { 0, .5, .8, 1 }) Show($"real pinch {100 * pinch:0}%", arm.See(q, pinch, Arm.Open, 0), 0);
        }
    }
}
