using System.Diagnostics; using System.Text.Json; using Coflow.Core;

/// <summary>
/// Every action from every posture: each point of the even sequence is a way to hold the hand, all 21 joints at once, and from there the hand moves the
/// pointer, clicks, double-clicks, holds for a menu, drags, scrolls and makes a fist. Coflow has to do exactly that, and nothing else.
/// </summary>
static class Actions
{
    public static readonly string[] Names = ["move", "click", "double click", "right-click", "drag", "scroll", "fist"]; private const double Picture = 1 / 30.0; private const int Bins = 6;
    private sealed class Tally
    {
        public long Points, Impossible, Closed, Near, Used; public readonly long[] Tried = new long[7], Right = new long[7]; public readonly long[,,] By = new long[7, 24, Bins * 2]; public readonly Dictionary<(int, string), long> Wrong = new();
        public void Add(Tally o) { Points += o.Points; Impossible += o.Impossible; Closed += o.Closed; Near += o.Near; Used += o.Used; for (var i = 0; i < 7; i++) { Tried[i] += o.Tried[i]; Right[i] += o.Right[i]; for (var j = 0; j < 24; j++) for (var k = 0; k < Bins * 2; k++) By[i, j, k] += o.By[i, j, k]; } foreach (var (k, v) in o.Wrong) Wrong[k] = Wrong.GetValueOrDefault(k) + v; }
    }

    public static void Run(long count, HandTuning tuning, ParallelOptions par, string file)
    {
        const int Block = 1024; var all = new Tally(); var clock = Stopwatch.StartNew();
        // Powers of two, so that every report stands where the spread is even. When the shares no longer move from one to the next, there is nothing more to learn.
        for (long a = 0, b = Math.Min(count, 1 << 18); a < count; a = b, b = Math.Min(count, b * 2))
        {
            Parallel.For(a / Block, b / Block, par, () => new Tally(), (k, _, m) => { Postures(k * Block, Block, tuning, m); return m; }, m => { lock (all) all.Add(m); });
            Console.WriteLine($"{clock.Elapsed.TotalMinutes,6:0.0} min  {all.Points:#,0} postures, {all.Used:#,0} of an open hand, {all.Tried.Sum():#,0} actions: " + string.Join(", ", Names.Select((n, i) => $"{n} {100.0 * all.Right[i] / Math.Max(1, all.Tried[i]):0.00}%")));
            File.WriteAllText(file, JsonSerializer.Serialize(new { all.Points, all.Impossible, all.Closed, all.Near, all.Used, names = Names, all.Tried, all.Right, wrong = all.Wrong.OrderByDescending(w => w.Value).Select(w => new { action = Names[w.Key.Item1], what = w.Key.Item2, n = w.Value }), by = Enumerable.Range(0, 7).Select(i => Enumerable.Range(0, 24).Select(j => Enumerable.Range(0, Bins * 2).Select(k => all.By[i, j, k]))), joints = Arm.Every.Select(e => new { e.Name, e.Low, e.High }) }));
        }
        Console.WriteLine("DONE");
    }

    private static void Postures(long first, int n, HandTuning tuning, Tally m)
    {
        var arm = new Arm(1, new(55)); var easy = arm.Easily(); var now = (float[])easy.Clone(); var hold = new float[21]; var goal = new float[21]; var from = new float[21]; var u = new float[21]; var g = new Sobol(first); double t = 0; PointD cursor = new(960, 540); HandPointer p = null!; int down = 0, up = 0, menu = 0, wheel = 0; PointD at1 = default, at2 = default, let = default; double when = 0;
        void Tick() { t += Picture; foreach (var e in p.Step(new HandFrame(t, arm.See(now, out _)), cursor)) { cursor = e.At; if (e.Kind == HandActKind.LeftDown) { if (down++ == 0) { at1 = e.At; when = t; } else at2 = e.At; } else if (e.Kind == HandActKind.LeftUp) { up++; let = e.At; } else if (e.Kind == HandActKind.RightClick) menu++; else if (e.Kind == HandActKind.Wheel) wheel += e.Wheel; } }
        void Stay(double s) { for (var k = (int)Math.Round(s / Picture); k > 0; k--) Tick(); }
        // All joints at once, starting and stopping softly.
        void To(float[] to, double s) { now.CopyTo(from, 0); var k = Math.Max(1, (int)Math.Round(s / Picture)); for (var i = 1; i <= k; i++) { var w = i / (float)k; w = w * w * w * (10 - 15 * w + 6 * w * w); for (var j = 0; j < 21; j++) now[j] = from[j] + (to[j] - from[j]) * w; Tick(); } }
        bool Begin() { p = new(new(0, 0, 1920, 1080), tuning) { Place = _ => HandPlace.Target }; cursor = new(960, 540); easy.CopyTo(now, 0); Stay(0.5); To(hold, 0.4); Stay(0.7); return Clean(); }
        // Between two actions: back in the posture and at rest, with the pointer in the middle again.
        bool Clean() { if (!p.Armed) return false; down = up = menu = wheel = 0; cursor = new(960, 540); Tick(); return true; }
        void Pinched(float share) { hold.CopyTo(goal, 0); Arm.Pinch(goal); if (share < 1) for (var j = 0; j < 21; j++) goal[j] = hold[j] + (goal[j] - hold[j]) * share; }
        static double Far(PointD a, PointD b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        for (var q = 0; q < n; q++)
        {
            g.Next(u); m.Points++; for (var i = 0; i < 21; i++) hold[i] = Arm.Every[i].Low + u[i] * (Arm.Every[i].High - Arm.Every[i].Low); arm.See(hold, out var apart); if (!arm.Exists() || !Sweep.Natural(hold)) { m.Impossible++; continue; }
            // A hand with folded fingers has let go of the pointer, and one whose thumb is at the finger already cannot pinch. Neither is a posture to work from.
            float Bend(int f) => Math.Max(0, hold[2 + f * 3]) + hold[3 + f * 3]; var bent = (Bend(2) + Bend(3) + Bend(4)) / 3; if (bent > 110 || Bend(2) > 140 || Bend(1) > 130) { m.Closed++; continue; } if (apart < 4) { m.Near++; continue; }
            m.Used++; var pace = ((first + q) % 3) switch { 0 => 0.08, 1 => 0.14, _ => 0.27 }; Span<int> bins = stackalloc int[24]; for (var i = 0; i < 21; i++) bins[i] = Math.Min(Bins - 1, (int)(u[i] * Bins)); bins[21] = Math.Min(Bins - 1, (int)(bent / 110 * Bins)); bins[22] = Math.Min(Bins - 1, (int)((apart - 4) / 2)); bins[23] = (int)((first + q) % 3);
            float side = u[0] < 0.5f ? 9 : -9, rise = u[1] < 0.5f ? 8 : -8;
            for (var act = 0; act < 7; act++)
            {
                if (act == 0 ? !Begin() : (act > 0 && !Ready())) { Note(act, "the hand did not have the pointer", bins); continue; }
                switch (act)
                {
                    case 0: { hold.CopyTo(goal, 0); goal[0] += side; goal[1] += rise; To(goal, 0.4); Stay(0.2); var went = Far(cursor, new(960, 540)); To(hold, 0.4); Stay(0.2); Note(act, Loud() ?? (went < 60 ? "the pointer hardly moved" : ""), bins); break; }
                    case 1: { Pinched(1); To(goal, pace); Stay(0.13); To(hold, pace); Stay(0.4); Note(act, menu > 0 ? "a menu" : down == 0 ? "nothing" : down > 1 ? "clicked twice" : Far(at1, let) > 4 ? "dragged" : Far(at1, new(960, 540)) > 25 ? "clicked beside it" : "", bins); break; }
                    case 2: { Pinched(1); To(goal, 0.09); Stay(0.07); Pinched(0.45f); To(goal, 0.09); Stay(0.03); Pinched(1); To(goal, 0.09); Stay(0.07); To(hold, 0.12); Stay(0.5); Note(act, menu > 0 ? "a menu" : down == 0 ? "nothing" : down == 1 ? "only one click" : down > 2 ? "three clicks" : Far(at1, at2) > 2.8 ? "on two spots" : "", bins); break; }
                    case 3: { Pinched(1); To(goal, pace); for (var k = 0; k < 75 && menu == 0; k++) Tick(); Stay(0.1); To(hold, 0.15); Stay(0.4); Note(act, menu == 1 && down == 0 ? "" : menu == 0 ? down > 0 ? "a click" : "nothing" : down > 0 ? "a menu and a click" : "two menus", bins); break; }
                    case 4: { Pinched(1); To(goal, pace); Stay(0.25); goal[0] += side; goal[1] += rise; To(goal, 0.4); Stay(0.2); var open = (float[])goal.Clone(); for (var j = 5; j < 8; j++) open[j] = hold[j]; for (var j = 17; j < 21; j++) open[j] = hold[j]; var before = up; To(open, 0.13); Stay(0.3); Note(act, menu > 0 ? "a menu" : down == 0 ? "nothing" : before > 0 ? "dropped on the way" : up == 0 ? "never let go" : down > 1 ? "clicked again after" : Far(at1, let) < 40 ? "a click" : "", bins); To(hold, 0.3); Stay(0.2); break; }
                    case 5: { hold.CopyTo(goal, 0); (goal[5], goal[6], goal[7], goal[8], goal[9], goal[10]) = (5, 6, 4, 5, 6, -2); (goal[11], goal[12], goal[13], goal[14], goal[15], goal[16]) = (80, 98, 0, 82, 92, 0); (goal[17], goal[18], goal[19], goal[20]) = (32, 22, 42, 50); To(goal, 0.25); Stay(0.2); goal[1] += rise; To(goal, 0.35); Stay(0.15); var turned = wheel; To(hold, 0.3); Stay(0.4); Note(act, Loud(true) ?? (turned == 0 ? "did not scroll" : ""), bins); break; }
                    default: { hold.CopyTo(goal, 0); for (var f = 0; f < 4; f++) (goal[5 + f * 3], goal[6 + f * 3], goal[7 + f * 3]) = (82, 98, 0); (goal[17], goal[18], goal[19], goal[20]) = (30, 25, 45, 55); To(goal, 0.2); Stay(0.15); var here = cursor; goal[0] += side; goal[1] += rise; To(goal, 0.4); Stay(0.1); var went = Far(here, cursor); To(hold, 0.3); Stay(0.3); Note(act, Loud() ?? (went > 40 ? "the pointer went along" : ""), bins); break; }
                }
            }
            string? Loud(bool wheelIsRight = false) => menu > 0 ? "a menu" : down > 0 ? "a click" : !wheelIsRight && wheel != 0 ? "scrolled" : null;
            bool Ready() { Stay(0.25); return p.Armed ? Clean() : Begin(); }
        }
        void Note(int act, string wrong, Span<int> bins) { m.Tried[act]++; if (wrong == "") m.Right[act]++; else m.Wrong[(act, wrong)] = m.Wrong.GetValueOrDefault((act, wrong)) + 1; for (var j = 0; j < 24; j++) { m.By[act, j, bins[j]]++; if (wrong == "") m.By[act, j, Bins + bins[j]]++; } }
    }

    /// <summary>Why a real pinch counted as nothing: what the rules measured in the posture and in the pinch, and what they said.</summary>
    public static void Why(int count, HandTuning tuning)
    {
        var said = new Dictionary<string, (long All, long Miss)>(); long miss = 0, all = 0; double L(PointD[] o, int a, int b) => Math.Sqrt((o[a].X - o[b].X) * (o[a].X - o[b].X) + (o[a].Y - o[b].Y) * (o[a].Y - o[b].Y));
        Parallel.For(0, count / 1024, k =>
        {
            var arm = new Arm(1, new(55)); var easy = arm.Easily(); var now = (float[])easy.Clone(); var hold = new float[21]; var goal = new float[21]; var u = new float[21]; var g = new Sobol(k * 1024L); var mine = new List<(string, bool)>();
            for (var q = 0; q < 1024; q++)
            {
                g.Next(u); for (var i = 0; i < 21; i++) hold[i] = Arm.Every[i].Low + u[i] * (Arm.Every[i].High - Arm.Every[i].Low); arm.See(hold, out var apart); if (!arm.Exists() || !Sweep.Natural(hold) || apart < 4) continue; float Bend(int f) => Math.Max(0, hold[2 + f * 3]) + hold[3 + f * 3]; if ((Bend(2) + Bend(3) + Bend(4)) / 3 > 110 || Bend(2) > 140 || Bend(1) > 130) continue;
                var p = new HandPointer(new(0, 0, 1920, 1080), tuning) { Place = _ => HandPlace.Target }; PointD c = new(960, 540); double t = 0; var down = 0; var why = new Dictionary<string, int>(); var from = new float[21]; void Tick() { t += Picture; foreach (var e in p.Step(new HandFrame(t, arm.See(now, out _)), c)) { c = e.At; if (e.Kind == HandActKind.LeftDown) down++; } }
                void To(float[] to, int n) { now.CopyTo(from, 0); for (var i = 1; i <= n; i++) { var w = i / (float)n; w = w * w * w * (10 - 15 * w + 6 * w * w); for (var j = 0; j < 21; j++) now[j] = from[j] + (to[j] - from[j]) * w; Tick(); } }
                easy.CopyTo(now, 0); for (var i = 0; i < 15; i++) Tick(); To(hold, 12); for (var i = 0; i < 21; i++) Tick(); if (!p.Armed) { mine.Add(("0 no pointer", true)); continue; } var o = arm.See(now, out _); var g0 = L(o, 4, 8) / L(o, 0, 9); var flat0 = L(o, 0, 9) / L(o, 5, 17); down = 0; hold.CopyTo(goal, 0); Arm.Pinch(goal); var mode = p.Pointing; To(goal, 4); if (p.Why != "") why[p.Why] = 1; for (var i = 0; i < 4; i++) { Tick(); if (p.Why != "") why[p.Why] = why.GetValueOrDefault(p.Why) + 1; } o = arm.See(now, out _); var g1 = L(o, 4, 8) / L(o, 0, 9); var held = p.Holding; To(hold, 4); for (var i = 0; i < 12; i++) Tick(); var bad = down == 0;
                mine.Add(("1 " + (!mode ? "was not pointing (taken for a fist or two fingers)" : why.Count == 0 ? held ? "it was held" : g1 >= 0.275 ? "measured too far apart" : "no reason given" : "said: " + why.MaxBy(w => w.Value).Key), bad)); mine.Add(($"2 pinch measures {Math.Min(5, (int)(g1 / 0.1)) / 10.0:0.0}+", bad)); mine.Add(($"3 before it {Math.Min(9, (int)(g0 / 0.2) * 2) / 10.0:0.0}+", bad)); mine.Add(($"4 palm looks {Math.Min(8, (int)(flat0 / 0.25)) * 0.25:0.00}+ times as long as wide", bad));
            }
            lock (said) foreach (var (w, bad) in mine) { var x = said.GetValueOrDefault(w); said[w] = (x.All + 1, x.Miss + (bad ? 1 : 0)); if (w[0] is '0' or '1') { all++; if (bad) miss++; } }
        });
        Console.WriteLine($"{all:#,0} clicks, {miss:#,0} came to nothing ({100.0 * miss / all:0.0}%)"); foreach (var (k, v) in said.OrderBy(x => x.Key[0]).ThenByDescending(x => x.Key[0] < '2' ? x.Value.Miss : 0).ThenBy(x => x.Key)) Console.WriteLine($"  {k,-58} {v.All,8:#,0}  missed {100.0 * v.Miss / v.All,5:0.0}%   {100.0 * v.Miss / miss,5:0.0}% of all misses");
    }

    /// <summary>Open hands, fists and two fingers from every angle, as points: for finding what tells them apart. One line each: kind, how bent, then x and y of the 21 points.</summary>
    public static void Kinds(int count, string file)
    {
        var arm = new Arm(1, new(55)); var g = new Sobol(1 << 20); var u = new float[21]; var a = new float[21]; using var w = new StreamWriter(file);
        for (var k = 0; k < count; k++)
        {
            g.Next(u); for (var i = 0; i < 21; i++) a[i] = Arm.Every[i].Low + u[i] * (Arm.Every[i].High - Arm.Every[i].Low); float Bend(int f) => Math.Max(0, a[2 + f * 3]) + a[3 + f * 3]; arm.See(a, out var apart); if (!arm.Exists() || !Sweep.Natural(a) || apart < 4 || (Bend(2) + Bend(3) + Bend(4)) / 3 > 110 || Bend(2) > 140 || Bend(1) > 130) continue;
            void Out(int kind, float bent) => w.WriteLine(FormattableString.Invariant($"{kind},{bent:0},") + string.Join(',', arm.See(a, out _).Select(p => FormattableString.Invariant($"{p.X:0.0},{p.Y:0.0}")))); Out(0, (Bend(3) + Bend(4)) / 2);
            for (var f = 1; f < 5; f++) { a[2 + f * 3] = 62 + 26 * u[2 + f * 3]; a[3 + f * 3] = 82 + 18 * u[3 + f * 3]; a[4 + f * 3] = 0; } (a[17], a[18], a[19], a[20]) = (10 + 25 * u[17], 5 + 25 * u[18], 20 + 30 * u[19], 20 + 40 * u[20]); Out(1, 170); (a[5], a[6], a[8], a[9]) = (15 * u[5], 20 * u[6], 15 * u[8], 20 * u[9]); Out(2, 170);
        }
    }
}
