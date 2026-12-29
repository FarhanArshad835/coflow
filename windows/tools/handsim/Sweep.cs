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

    private sealed class Count { public long Moves, Touch, Near, Clicks, Menus, Scrolls, Calls, NearClicks; public readonly int[] Least = [999, 999, 999], Most = [-999, -999, -999]; public void Add(Count o) { Moves += o.Moves; Touch += o.Touch; Near += o.Near; Clicks += o.Clicks; Menus += o.Menus; Scrolls += o.Scrolls; Calls += o.Calls; NearClicks += o.NearClicks; for (var i = 0; i < 3; i++) { Least[i] = Math.Min(Least[i], o.Least[i]); Most[i] = Math.Max(Most[i], o.Most[i]); } } }
    private const float Skin = 1.6f, Close = 2.6f; private const double Picture = 1 / 30.0;

    /// <summary>Together: 1, 2 or 3 joints. Step: degrees. Seconds: how long the way there takes.</summary>
    public static void Run(int together, int step, double[] seconds, (double Along, double Across)[] cameras, HandTuning tuning, ParallelOptions par, string file, int part = 0, int parts = 1)
    {
        var sets = new List<int[]>(); for (var a = 0; a < 21; a++) { if (together == 1) sets.Add([a]); for (var b = a + 1; together > 1 && b < 21; b++) { if (together == 2) sets.Add([a, b]); for (var c = b + 1; together > 2 && c < 21; c++) sets.Add([a, b, c]); } }
        sets = sets.Where((_, i) => i % parts == part).ToList();
        var all = new Dictionary<string, Count>(); var clock = Stopwatch.StartNew(); long done = 0; var jobs = new List<(int[] Set, double S, (double, double) Cam, int First)>();
        foreach (var set in sets) foreach (var s in seconds) foreach (var cam in cameras) for (var v = Arm.Every[set[0]].Low; v <= Arm.Every[set[0]].High; v += step) jobs.Add((set, s, cam, v));
        var shown = 0.0; Console.WriteLine($"{sets.Count} sets of {together} joints, {jobs.Count:#,0} rows");
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(jobs, true), par, job =>
        {
            var c = Row(job.Set, job.First, step, job.S, job.Cam, tuning); var name = string.Join(" + ", job.Set.Select(j => Arm.Every[j].Name));
            lock (all) { if (!all.TryGetValue(name, out var was)) all[name] = was = new(); was.Add(c); done += c.Moves; if (clock.Elapsed.TotalSeconds - shown > 30) { shown = clock.Elapsed.TotalSeconds; Console.WriteLine($"{shown / 60,6:0.0} min  {done:#,0} movements, {done / shown:#,0} a second"); Save(); } }
        });
        void Save() => File.WriteAllText(file, JsonSerializer.Serialize(all.Select(q => new { joints = q.Key, q.Value.Moves, q.Value.Touch, q.Value.Near, q.Value.Clicks, q.Value.Menus, q.Value.Scrolls, q.Value.Calls, q.Value.NearClicks, q.Value.Least, q.Value.Most })));
        Save(); Console.WriteLine($"DONE {done:#,0} movements in {clock.Elapsed.TotalSeconds:0} s");
    }

    /// <summary>The first joint stays the same for a whole row; the others go through all their degrees.</summary>
    private static Count Row(int[] set, int first, int step, double seconds, (double Along, double Across) cam, HandTuning tuning, List<string>? tell = null, int[]? only = null)
    {
        var n = new Count(); var arm = new Arm(1, new(55, cam.Along, cam.Across)); var easy = arm.Easily(); var now = (float[])easy.Clone(); PointD cursor = new(960, 540); double t = 0; float least = 99; int clicks = 0, menus = 0, scrolls = 0, calls = 0;
        // Over buttons everywhere: that is where the rules click most easily.
        HandPointer? p = null; void Tick() { t += Picture; var see = arm.See(now, out var apart); least = Math.Min(least, apart); var acts = p!.Step(new HandFrame(t, see), cursor); foreach (var a in acts) { cursor = a.At; if (a.Kind == HandActKind.LeftDown) clicks++; else if (a.Kind == HandActKind.RightClick) menus++; else if (a.Kind == HandActKind.Wheel) scrolls++; else if (a.Kind == HandActKind.Call) calls++; if (a.Kind != HandActKind.Move) tell?.Add($"{t:0.00} {a.Kind}"); } }
        void Fresh() { p = Asked(new(new(0, 0, 1920, 1080), tuning) { Place = _ => HandPlace.Target }); easy.CopyTo(now, 0); for (var i = 0; i < 24; i++) Tick(); }
        var goal = new int[set.Length]; goal[0] = first; Fresh(); var way = Math.Max(1, (int)Math.Round(seconds / Picture));
        void One()
        {
            if (only is not null && !goal.SequenceEqual(only)) return;
           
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
    public static void Whole(int percent, double[] seconds, (double Along, double Across)[] cameras, HandTuning tuning, ParallelOptions par, string file)
    {
        var jobs = new List<(int A, int B, double S, (double, double) Cam, int Wrist)>(); for (var a = 0; a < Shapes.Length; a++) for (var b = 0; b < Shapes.Length; b++) if (a != b) foreach (var s in seconds) foreach (var c in cameras) foreach (var w in new[] { -1, 0, 1 }) jobs.Add((a, b, s, c, w));
        var all = new Dictionary<string, Count>(); var clock = Stopwatch.StartNew(); long done = 0; Console.WriteLine($"{jobs.Count:#,0} ways from one shape to another");
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(jobs, true), par, j => { var c = Between(Shapes[j.A].Angles, Shapes[j.B].Angles, percent, j.S, j.Cam, j.Wrist, tuning); lock (all) { var key = Shapes[j.A].Name + " > " + Shapes[j.B].Name; if (!all.TryGetValue(key, out var was)) all[key] = was = new(); was.Add(c); done += c.Moves; } });
        File.WriteAllText(file, JsonSerializer.Serialize(all.Select(q => new { joints = q.Key, q.Value.Moves, q.Value.Touch, q.Value.Near, q.Value.Clicks, q.Value.Menus, q.Value.Scrolls, q.Value.Calls, q.Value.NearClicks, q.Value.Least, q.Value.Most }))); Console.WriteLine($"DONE {done:#,0} movements in {clock.Elapsed.TotalSeconds:0} s");
    }

    private static Count Between(float[] a, float[] b, int percent, double seconds, (double Along, double Across) cam, int wrist, HandTuning tuning)
    {
        var n = new Count(); var arm = new Arm(1, new(55, cam.Along, cam.Across)); var easy = arm.Easily(); var now = (float[])easy.Clone(); PointD cursor = new(960, 540); double t = 0; float least = 99; int clicks = 0, menus = 0, scrolls = 0, calls = 0; HandPointer? p = null;
        void Put(float u) { for (var i = 0; i < 16; i++) now[5 + i] = a[i] + (b[i] - a[i]) * u; now[2] = easy[2] + 10 * wrist * u; now[3] = easy[3] + 12 * wrist * u; }
        void Tick() { t += Picture; var see = arm.See(now, out var apart); least = Math.Min(least, apart); foreach (var e in p!.Step(new HandFrame(t, see), cursor)) { cursor = e.At; if (e.Kind == HandActKind.LeftDown) clicks++; else if (e.Kind == HandActKind.RightClick) menus++; else if (e.Kind == HandActKind.Wheel) scrolls++; else if (e.Kind == HandActKind.Call) calls++; } }
        void Fresh() { p = Asked(new(new(0, 0, 1920, 1080), tuning) { Place = _ => HandPlace.Target }); easy.CopyTo(now, 0); for (var i = 0; i < 24; i++) Tick(); }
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
        Console.WriteLine($"{"held up",-24} gap  cm apart  index long  middle long  thumb-index joints  tips from knuckles  straight"); var arm = new Arm(1, new(55)); var easy = arm.Easily();
        void Show(string name, PointD[] o, float cm) { double L(int a, int b) => Math.Sqrt((o[a].X - o[b].X) * (o[a].X - o[b].X) + (o[a].Y - o[b].Y) * (o[a].Y - o[b].Y)); var z = L(0, 9); double Out(int t, int m) => L(0, t) / L(0, m); Console.WriteLine($"{name,-24} {L(4, 8) / z:0.00} {cm,8:0.0} {L(5, 8) / z,10:0.00} {L(9, 12) / z,12:0.00} {L(3, 7) / z,15:0.00} {(L(12, 9) + L(16, 13) + L(20, 17)) / 3 / z,20:0.00} {(Out(12, 10) + Out(16, 14) + Out(20, 18)) / 3,14:0.00}"); }
        foreach (var (name, a, _) in Shapes) { var now = (float[])easy.Clone(); for (var i = 0; i < 16; i++) now[5 + i] = a[i]; Show(name, arm.See(now, out var cm), cm); }
        var q = Arm.Rest; foreach (var pinch in new[] { 0, .5, .8, 1 }) Show($"real pinch {100 * pinch:0}%", arm.See(q, pinch, Arm.Open, 0), 0);
    }

    // ---- all 21 joints at once, evenly spread ----

    /// <summary>Tendons tie neighbouring fingers together: one can not be a fist while the next one is straight, unless somebody holds it.</summary>
    public static bool Natural(float[] a) { for (var f = 1; f < 3; f++) if (Math.Abs(a[5 + f * 3] - a[8 + f * 3]) > 60 || Math.Abs(a[6 + f * 3] - a[9 + f * 3]) > 70) return false; return Math.Abs(a[5] - a[8]) <= 85; }

    /// <summary>What Coflow sees of a pose: eight measures. Two poses that agree in all of them within the tolerance are the same to it.</summary>
    private static uint Alike(PointD[] o, double tolerance)
    {
        double L(int a, int b) => Math.Sqrt((o[a].X - o[b].X) * (o[a].X - o[b].X) + (o[a].Y - o[b].Y) * (o[a].Y - o[b].Y)); var z = Math.Max(1, L(0, 9)); ulong h = 1469598103934665603; void Add(double v) { h ^= (ulong)(long)Math.Floor(v / tolerance) & 0xFFFF; h *= 1099511628211; h ^= h >> 29; }
        Add(Math.Min(L(4, 8) / z, 2)); Add(Math.Min(L(5, 8) / z, 2)); Add(Math.Min(L(0, 8) / Math.Max(1, L(0, 6)), 2)); Add(Math.Min(L(12, 9) / z, 2)); Add(Math.Min(L(16, 13) / z, 2)); Add(Math.Min(L(20, 17) / z, 2)); Add(Math.Min(L(3, 7) / z, 2)); Add(Math.Min(L(5, 17) / z, 3)); return (uint)(h ^ (h >> 32));
    }

    public sealed class Tally
    {
        public long Points, Overlap, Valid, Unnatural, Touch, Near, Moves, Clicks, Menus, Scrolls, OddMoves, OddClicks, Refined, RefinedMoves, RefinedClicks; public readonly long[,] By = new long[21, 12]; public readonly long[] Far = new long[8], FarClicks = new long[8];
        public void Add(Tally o) { Points += o.Points; Overlap += o.Overlap; Valid += o.Valid; Unnatural += o.Unnatural; Touch += o.Touch; Near += o.Near; Moves += o.Moves; Clicks += o.Clicks; Menus += o.Menus; Scrolls += o.Scrolls; OddMoves += o.OddMoves; OddClicks += o.OddClicks; Refined += o.Refined; RefinedMoves += o.RefinedMoves; RefinedClicks += o.RefinedClicks; for (var j = 0; j < 21; j++) for (var k = 0; k < 12; k++) By[j, k] += o.By[j, k]; for (var k = 0; k < 8; k++) { Far[k] += o.Far[k]; FarClicks[k] += o.FarClicks[k]; } }
    }

    private static long Kinds(byte[] seen) { long all = 0; var part = seen.Length / 64; Parallel.For(0, 64, k => { long n = 0; foreach (var b in seen.AsSpan(k * part, part)) if (b > 0) n++; Interlocked.Add(ref all, n); }); return all; }

    /// <summary>
    /// The first so many points of the sequence, each a whole hand: impossible ones are left out, the hand goes there and back. Then once more over the
    /// same points: where only one pose of a kind was tried, some more are tried around it.
    /// </summary>
    public static void Spread(long from, long count, int more, HandTuning tuning, ParallelOptions par, string file, (double, double) cam)
    {
        const int Block = 4096; const uint Mask = (1u << 28) - 1; double[] tolerances = [0.1, 0.15, 0.2]; var seen = tolerances.Select(_ => new byte[Mask + 1]).ToArray(); var all = new Tally(); var clock = Stopwatch.StartNew(); var stages = new List<object>(); long tried = 0, could = 0, apart = 0, wrong = 0, before = 0; var stage = 1; var coveredNow = 0.0; var over = false;
        // For a progress bar: twice a second, how far it is. Written beside and put in place at once, so nobody ever reads half of it.
        var live = new Thread(() => { while (true) { var end = over; try { File.WriteAllText(file + ".live.part", JsonSerializer.Serialize(new { stage, done = Interlocked.Read(ref tried), total = count, possible = Interlocked.Read(ref could), apart = Interlocked.Read(ref apart), wrong = Interlocked.Read(ref wrong), covered = coveredNow, seconds = clock.Elapsed.TotalSeconds, stageSeconds = clock.Elapsed.TotalSeconds - before / 1000.0, finished = end })); File.Move(file + ".live.part", file + ".live", true); } catch (IOException) { } catch (UnauthorizedAccessException) { } if (end) return; Thread.Sleep(500); } }) { IsBackground = true }; live.Start();
        void Report(string name)
        {
            // The exam: fresh poses from much later in the sequence, which nobody tried. How many are of a kind that was tried already, and how many of a kind next to one?
            const int Fresh = 1 << 20; var known = new long[3]; var possible = 0L; Parallel.For(0, Fresh / Block, par, () => new long[4], (k, state, m) => { var arm = new Arm(1, new(55, cam.Item1, cam.Item2)); var easy = arm.Easily(); var g = new Sobol((1L << 31) + k * Block); var u = new float[21]; var a = new float[21]; for (var q = 0; q < Block; q++) { g.Next(u); for (var i = 0; i < 21; i++) a[i] = Arm.Every[i].Low + u[i] * (Arm.Every[i].High - Arm.Every[i].Low); arm.See(a, out _); if (!arm.Exists()) continue; m[3]++; for (var i = 0; i < 3; i++) if (seen[i][Alike(arm.Last, tolerances[i]) & Mask] > 0) m[i]++; } return m; }, m => { lock (stages) { for (var i = 0; i < 3; i++) known[i] += m[i]; possible += m[3]; } });
            var cover = tolerances.Select((t, i) => new { tolerance = t, kinds = Kinds(seen[i]), covered = Math.Round(100 * True(known[i] / (double)Math.Max(1, possible), Kinds(seen[i]) / (Mask + 1.0)), 3) }).ToArray();
            // Two kinds may share a place in the table. The fuller it is, the more fresh poses look known that are not: that is taken off.
            static double True(double known, double full) => Math.Max(0, (known - full) / (1 - full));
            coveredNow = cover[2].covered; stages.Add(new { stage = name, seconds = Math.Round(clock.Elapsed.TotalSeconds), points = all.Points, valid = all.Valid, cover }); Console.WriteLine($"{clock.Elapsed.TotalMinutes,6:0.0} min {name}: {all.Points:#,0} points, {all.Valid:#,0} possible, clicked {all.Clicks + all.Menus:#,0} of {all.Moves:#,0} natural ones apart; covered " + string.Join(", ", cover.Select(c => $"{c.covered:0.00}% within {c.tolerance}")));
            File.WriteAllText(file, JsonSerializer.Serialize(new { from, count, more, stages, all.Points, all.Overlap, all.Valid, all.Unnatural, all.Touch, all.Near, all.Moves, all.Clicks, all.Menus, all.Scrolls, all.OddMoves, all.OddClicks, all.Refined, all.RefinedMoves, all.RefinedClicks, all.Far, all.FarClicks, by = Enumerable.Range(0, 21).Select(j => new { joint = Arm.Every[j].Name, low = Arm.Every[j].Low, high = Arm.Every[j].High, moves = Enumerable.Range(0, 6).Select(k => all.By[j, k]), clicks = Enumerable.Range(6, 6).Select(k => all.By[j, k]) }) }));
        }
        void Pass(bool again)
        {
            // Powers of two, so that every report stands at a point where the spread is even.
            for (long a = 0, b = Math.Min(count, 1 << 21); a < count; a = b, b = Math.Min(count, b * 2))
            {
                long start = a; Parallel.For(a / Block, (b + Block - 1) / Block, par, () => new Tally(), (k, _, mine) => { long v = mine.Valid, a1 = mine.Moves, w = mine.Clicks + mine.Menus; Whole(k * Block, (int)Math.Min(Block, count - k * Block), again, mine); Interlocked.Add(ref tried, Math.Min(Block, count - k * Block)); Interlocked.Add(ref could, mine.Valid - v); Interlocked.Add(ref apart, mine.Moves - a1); Interlocked.Add(ref wrong, mine.Clicks + mine.Menus - w); return mine; }, mine => { lock (all) all.Add(mine); }); if (!again) Report("spread"); else if (b >= count) Report("refined");
            }
        }
        void Whole(long first, int n, bool again, Tally m)
        {
            var arm = new Arm(1, new(55, cam.Item1, cam.Item2)); var easy = arm.Easily(); var now = (float[])easy.Clone(); var goal = new float[21]; var there = new float[21]; var u = new float[21]; var v = new float[21]; PointD cursor = new(960, 540); double t = 0; float least = 99; int clicks = 0, menus = 0, scrolls = 0; HandPointer? p = null; var g = new Sobol(from + first); var near = new Sobol(1);
            void Tick() { t += Picture; var see = arm.See(now, out var apart); least = Math.Min(least, apart); foreach (var e in p!.Step(new HandFrame(t, see), cursor)) { cursor = e.At; if (e.Kind == HandActKind.LeftDown) clicks++; else if (e.Kind == HandActKind.RightClick) menus++; else if (e.Kind == HandActKind.Wheel) scrolls++; } }
            void Fresh() { p = Asked(new(new(0, 0, 1920, 1080), tuning) { Place = _ => HandPlace.Target }); easy.CopyTo(now, 0); for (var i = 0; i < 24; i++) Tick(); }
            bool Can(float[] a, bool count2) { arm.See(a, out _); if (!arm.Exists()) { if (count2) m.Overlap++; return false; } return true; }
            // Eight pictures there, five staying, eight back, and a rest.
            bool Go(float[] to) { if (p is null || !p.Armed) Fresh(); cursor = new(960, 540); clicks = menus = scrolls = 0; least = 99; for (var k = 1; k <= 8; k++) { var w = k / 8f; w = w * w * w * (10 - 15 * w + 6 * w * w); for (var i = 0; i < 21; i++) now[i] = easy[i] + (to[i] - easy[i]) * w; Tick(); } for (var k = 0; k < 5; k++) Tick(); for (var k = 7; k >= 0; k--) { var w = k / 8f; w = w * w * w * (10 - 15 * w + 6 * w * w); for (var i = 0; i < 21; i++) now[i] = easy[i] + (to[i] - easy[i]) * w; Tick(); } for (var k = 0; k < 13; k++) Tick(); return clicks + menus > 0; }
            for (var q = 0; q < n; q++)
            {
                g.Next(u); for (var i = 0; i < 21; i++) goal[i] = Arm.Every[i].Low + u[i] * (Arm.Every[i].High - Arm.Every[i].Low); if (!again) m.Points++; if (!Can(goal, !again)) continue; arm.See(goal, out _); var kinds = (stackalloc uint[3]); for (var i = 0; i < 3; i++) kinds[i] = Alike(arm.Last, tolerances[i]) & Mask;
                if (!again)
                {
                    m.Valid++; for (var i = 0; i < 3; i++) if (seen[i][kinds[i]] < 255) seen[i][kinds[i]]++; var natural = Natural(goal); if (!natural) m.Unnatural++; var bad = Go(goal); if (least < Skin) { m.Touch++; continue; } if (least < Close) { m.Near++; continue; } if (!natural) { m.OddMoves++; if (bad) m.OddClicks++; continue; }
                    m.Moves++; if (menus > 0) m.Menus++; else if (clicks > 0) m.Clicks++; if (scrolls > 0) m.Scrolls++; var far = Math.Min(7, (int)(least - Close)); m.Far[far]++; if (bad) m.FarClicks[far]++; for (var i = 0; i < 21; i++) { var k = Math.Min(5, (int)(u[i] * 6)); m.By[i, k]++; if (bad) m.By[i, 6 + k]++; }
                }
                else if (seen[1][kinds[1]] == 1)
                {
                    // The only one of its kind: look around it, up to an eighth of every joint's way.
                    m.Refined++; near.Next(v); for (var r = 0; r < more; r++) { near.Next(v); for (var i = 0; i < 21; i++) there[i] = Math.Clamp(goal[i] + (v[i] - 0.5f) * 0.25f * (Arm.Every[i].High - Arm.Every[i].Low), Arm.Every[i].Low, Arm.Every[i].High); if (!Can(there, false)) continue; arm.See(there, out _); for (var i = 0; i < 3; i++) { var k = Alike(arm.Last, tolerances[i]) & Mask; if (seen[i][k] < 255) seen[i][k]++; } var natural = Natural(there); var bad = Go(there); if (least < Close || !natural) { m.RefinedMoves++; continue; } m.RefinedMoves++; if (bad) m.RefinedClicks++; }
                }
            }
        }
        Pass(false); if (more > 0) { before = clock.ElapsedMilliseconds; Interlocked.Exchange(ref tried, 0); stage = 2; Pass(true); } over = true; live.Join(); Console.WriteLine("DONE");
    }

    /// <summary>Some of the poses, evenly picked from the sequence, for looking at: the points, how far away they are, and what Coflow made of the movement there and back.</summary>
    public static void Poses(int count, HandTuning tuning, string file)
    {
        var arm = new Arm(1, new(55)); var easy = arm.Easily(); var list = new List<object>(); var u = new float[21]; var goal = new float[21];
        for (var k = 0; k < count; k++)
        {
            var at = (1L << 28) / count * k + 1; var g = new Sobol(at); do { g.Next(u); at++; for (var i = 0; i < 21; i++) goal[i] = Arm.Every[i].Low + u[i] * (Arm.Every[i].High - Arm.Every[i].Low); arm.See(goal, out _); } while (!arm.Exists() || !Natural(goal));
            var see = arm.See(goal, out var apart).ToArray(); var (away, elbow) = arm.Depth(); var p = new HandPointer(new(0, 0, 1920, 1080), tuning) { Place = _ => HandPlace.Target }; PointD c = new(960, 540); double t = 0; var did = new List<string>(); var now = (float[])easy.Clone(); var least = 99f;
            void Tick() { t += Picture; foreach (var e in p.Step(new HandFrame(t, arm.See(now, out var a)), c)) { c = e.At; if (e.Kind is HandActKind.LeftDown or HandActKind.RightClick or HandActKind.Wheel) did.Add(e.Kind.ToString()); } arm.See(now, out var b); least = Math.Min(least, b); }
            for (var i = 0; i < 24; i++) Tick(); did.Clear(); least = 99; for (var w = 1; w <= 8; w++) { var q = w / 8f; q = q * q * q * (10 - 15 * q + 6 * q * q); for (var i = 0; i < 21; i++) now[i] = easy[i] + (goal[i] - easy[i]) * q; Tick(); } for (var i = 0; i < 5; i++) Tick(); for (var w = 7; w >= 0; w--) { var q = w / 8f; q = q * q * q * (10 - 15 * q + 6 * q * q); for (var i = 0; i < 21; i++) now[i] = easy[i] + (goal[i] - easy[i]) * q; Tick(); } for (var i = 0; i < 13; i++) Tick();
            list.Add(new { number = at - 1, points = see.Select(o => new[] { Math.Round(o.X, 1), Math.Round(o.Y, 1) }), away = away.Select(a => Math.Round(a, 2)), elbow = new[] { elbow.X, elbow.Y }, gap = Math.Round(apart - Skin, 1), least = Math.Round(least - Skin, 1), did, angles = goal.Select(a => Math.Round(a)) });
        }
        File.WriteAllText(file, JsonSerializer.Serialize(list)); Console.WriteLine($"{list.Count} poses");
    }
}
