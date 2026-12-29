using System.Diagnostics; using System.Text.Json; using Coflow.Core;

/// <summary>
/// An hour at the computer, the way people spend it: they point and click, read, rest their hand, talk, scratch, drink, take the phone or a pen, type and
/// leave. All 21 joints move, with the camera's errors on top. What counts is how often Coflow does something nobody meant, for each hour.
/// How long each thing takes and how often it happens is an estimate, not a measurement.
/// </summary>
sealed class Day
{
    public static readonly string[] Things = ["pointing and clicking", "scrolling", "resting, hand in view", "moving the hand back with a fist", "talking with the hand", "scratching", "drinking", "using a phone", "writing with a pen", "typing", "hand comes and goes"];
    // How often in an hour, and for how many seconds each time.
    private static readonly (double Times, double From, double To)[] Hour = [(150, 3, 9), (25, 2, 5), (70, 4, 25), (40, 1, 2), (6, 8, 30), (8, 2, 6), (4, 3, 7), (3, 10, 40), (2, 10, 30), (12, 10, 40), (12, 1, 4)];
    public sealed class Tally { public readonly double[] Seconds = new double[11]; public readonly long[] Times = new long[11], Clicks = new long[11], Menus = new long[11], Scrolls = new long[11]; public long Meant, Done, Hours; public void Add(Tally o) { for (var i = 0; i < 11; i++) { Seconds[i] += o.Seconds[i]; Times[i] += o.Times[i]; Clicks[i] += o.Clicks[i]; Menus[i] += o.Menus[i]; Scrolls[i] += o.Scrolls[i]; } Meant += o.Meant; Done += o.Done; Hours += o.Hours; } }

    private readonly Person who; private readonly Arm arm; private readonly HandPointer p; private readonly Dice r; private readonly float[] now, easy, drift = new float[21]; private readonly Tally m = new(); private double t, x, y, blur, slow, wobX, wobY; private int thing, oddFor, lostFor; private double odd = double.NaN; private bool gone, meant, typing; private int down, menu, wheel; private PointD cursor = new(960, 540); private HandPlace under;
    private double U(double a, double b) => a + (b - a) * r.NextDouble(); private double L(double a, double b) => a * Math.Pow(b / a, r.NextDouble()); private bool Often(double s) => r.NextDouble() < s;

    public Day(int seed, HandTuning tuning, HandSense? net, double agree, double clear)
    {
        r = new Dice(seed * 6151L + 3); who = new Person(new Dice(seed * 7919L + 13), 1); // At a desk of their own people put the camera about right: half the angles of the hard tests.
        var c = who.Camera; arm = new Arm(who.Tall, new(Math.Clamp(c.Far, 38, 80), c.Along / 2, c.Across / 2, c.Turned / 3, c.OffX / 3, c.OffY / 3), who.Roll / 2, who.Left); easy = arm.Easily(); now = (float[])easy.Clone(); p = new(new(0, 0, 1920, 1080), tuning) { Place = _ => under }; if (net is not null) { p.Second = new HandSense(net); p.SecondSure = (agree, 2, clear); }
    }

    private void Tick()
    {
        var dt = 1 / who.Rate + (r.NextDouble() - 0.5) * 0.004; t += dt; m.Seconds[thing] += dt; for (var i = 0; i < 21; i++) drift[i] = 0.97f * drift[i] + 0.35f * (float)r.Gauss(); var a = new float[21]; for (var i = 0; i < 21; i++) a[i] = now[i] + drift[i] * (meant && i >= 5 ? 0.2f : i < 5 ? 0.25f : 1);
        slow = 0.85 * slow + 0.53 * who.Slow * r.Gauss(); wobX = 0.8 * wobX + 0.3 * who.White * r.Gauss(); wobY = 0.8 * wobY + 0.3 * who.White * r.Gauss();
        if (oddFor > 0) oddFor--; else if (Often(who.Misread * (1 + blur))) { oddFor = Often(0.7) ? 0 : 1; odd = U(0.02, 1.1); } else odd = double.NaN; if (lostFor > 0) lostFor--; else if (Often(who.Lost * (1 + blur))) lostFor = 1 + r.Next(3);
        PointD[]? o = null; if (!gone && lostFor == 0)
        {
            var see = arm.See(a, out _); double L2(int i, int j) => Math.Sqrt((see[i].X - see[j].X) * (see[i].X - see[j].X) + (see[i].Y - see[j].Y) * (see[i].Y - see[j].Y)); var size = Math.Max(1, L2(0, 9)); var white = (who.White + blur * 0.004) * size; double tx = see[8].X - see[4].X, ty = see[8].Y - see[4].Y, far = Math.Max(1e-3, Math.Sqrt(tx * tx + ty * ty));
            // The model sees touching tips a little apart, and now and then something altogether else.
            var gap = far / size; var shown = double.IsNaN(odd) ? Math.Max(0.01, gap + Math.Max(0, who.Touch - 0.07) + slow) : odd; var k = (shown - gap) * size / 2 / far; o = new PointD[21]; for (var i = 0; i < 21; i++) o[i] = new(see[i].X + (x + wobX + who.White * 0) * size + white * r.Gauss(), see[i].Y + (y + wobY) * size + white * r.Gauss()); o[4] = new(o[4].X - tx * k, o[4].Y - ty * k); o[8] = new(o[8].X + tx * k, o[8].Y + ty * k);
            var inside = 0; foreach (var q in o) if (q.X is > 0 and < 1280 && q.Y is > 0 and < 720) inside++; if (inside < 14) o = null; else p.Cut = Edge(o[4]) || Edge(o[8]);
        }
        static bool Edge(PointD q) => q.X is < 12.8 or > 1267 || q.Y is < 7.2 or > 712;
        if (typing && Often(dt * 4)) p.Yield(t);
        foreach (var e in p.Step(new HandFrame(t, o), cursor)) { cursor = e.At; if (e.Kind == HandActKind.LeftDown) { if (meant) down++; else m.Clicks[thing]++; } else if (e.Kind == HandActKind.RightClick) { if (meant) menu++; else m.Menus[thing]++; } else if (e.Kind == HandActKind.Wheel) { if (thing == 1) wheel++; else m.Scrolls[thing]++; } }
        if (cursor.X is < 5 or > 1915 || cursor.Y is < 5 or > 1075) cursor = new(960, 540);
    }
    private void Stay(double s) { for (var end = t + s; t < end;) Tick(); }
    /// <summary>All joints toward a pose, each arriving in its own time, as hands do; the arm may move along.</summary>
    private void To(float[] to, double s, double dx = 0, double dy = 0)
    {
        var from = (float[])now.Clone(); var late = new double[21]; for (var i = 0; i < 21; i++) late[i] = U(0.75, 1); double x0 = x, y0 = y, start = t; blur = Math.Sqrt(dx * dx + dy * dy) / Math.Max(0.05, s);
        while (t < start + s) { var u = Math.Min(1, (t + 1 / who.Rate - start) / s); for (var i = 0; i < 21; i++) { var w = Math.Min(1, u / late[i]); w = w * w * w * (10 - 15 * w + 6 * w * w); now[i] = (float)(from[i] + (to[i] - from[i]) * w); } var v = u * u * u * (10 - 15 * u + 6 * u * u); x = x0 + dx * v; y = y0 + dy * v; Tick(); } blur = 0;
    }
    private float[] Shape(string name, double loose = 6) { var a = (float[])easy.Clone(); var s = Sweep.Shapes.First(q => q.Name == name).Angles; for (var i = 0; i < 16; i++) a[5 + i] = (float)(s[i] + loose * r.Gauss()); a[2] += (float)(5 * r.Gauss()); a[3] += (float)(8 * r.Gauss()); a[4] += (float)(8 * r.Gauss()); return a; }
    private float[] Easy() { var a = (float[])easy.Clone(); for (var i = 5; i < 21; i++) a[i] += (float)(3 * r.Gauss()); a[8] += (float)(who.Bent * 25); a[11] += (float)(who.Bent * 28); a[14] += (float)(who.Bent * 28); return a; }
    private void Home() { gone = false; To(Easy(), U(0.3, 0.7), -x, -y); }

    public Tally Run(double seconds)
    {
        Stay(0.5); var all = Hour.Sum(h => h.Times); while (t < seconds)
        {
            var z = r.NextDouble() * all; thing = 0; while (thing < 10 && (z -= Hour[thing].Times) > 0) thing++; m.Times[thing]++; var end = t + U(Hour[thing].From, Hour[thing].To); var lies = r.NextDouble(); under = lies < 0.35 ? HandPlace.Target : lies < 0.75 ? HandPlace.Unknown : HandPlace.Nothing;
            switch (thing)
            {
                case 0: while (t < end) { To(now, U(0.3, 0.6), U(-0.5, 0.5), U(-0.35, 0.35)); if (Often(0.5)) To(now, 0.25, U(-0.1, 0.1), U(-0.08, 0.08)); Stay(U(0.15, 1)); Pinch(); Stay(U(0.3, 1.5)); if (Math.Abs(x) + Math.Abs(y) > 0.9) To(now, 0.4, -x, -y); } break;
                case 1: { var a = Shape("two fingers", 3); To(a, 0.25); Stay(0.15); while (t < end) { var way = Often(0.5) ? 1 : -1; To(now, U(0.25, 0.4), 0, way * U(0.25, 0.6)); Stay(U(0.1, 0.5)); } To(Easy(), 0.3, -x, -y); break; }
                case 2: while (t < end) { Stay(U(1, 6)); if (Often(0.4)) To(Easy(), U(0.3, 1.2), U(-0.1, 0.1), U(-0.1, 0.1)); if (Often(0.12)) To(Shape("relaxed", 8), U(0.3, 0.9)); } Home(); break;
                case 3: { var a = Shape(Often(0.7) ? "fist, thumb across" : "loose fist", 4); To(a, U(0.12, 0.3)); To(now, U(0.3, 0.5), -x + U(-0.4, 0.4), -y + U(-0.3, 0.3)); To(Easy(), U(0.15, 0.35)); Stay(0.3); break; }
                case 4: while (t < end) { string[] ways = ["flat hand", "relaxed", "relaxed", "spread fingers", "loose fist", "pointing", "holding a cup", "claw"]; var a = Shape(ways[r.Next(8)], 9); var k = (float)U(0.3, 1); for (var i = 5; i < 21; i++) a[i] = easy[i] + (a[i] - easy[i]) * k; To(a, L(0.15, 0.7), U(-0.35, 0.35), U(-0.3, 0.3)); if (Often(0.5)) Stay(U(0.05, 0.6)); if (Math.Abs(x) + Math.Abs(y) > 0.8) To(now, 0.3, -x, -y); } Home(); break;
                case 5: { To(Shape("claw", 8), U(0.4, 0.8), U(-0.4, 0.4), U(-0.9, -0.4)); while (t < end) { var a = Shape("claw", 8); a[6] += (float)U(-15, 15); a[9] += (float)U(-15, 15); To(a, U(0.08, 0.2)); } Home(); break; }
                case 6: { var side = Often(0.5) ? 1 : -1; To(Shape("flat hand", 6), 0.5, side * 3, 0.8); gone = true; Stay(U(0.5, 1)); gone = false; now.CopyTo(now, 0); To(Shape("holding a cup", 5), 0.7, -side * 2.6, -1.1); Stay(U(1, 3)); To(now, 0.7, side * 2.6, 1.2); gone = true; Stay(0.6); Home(); break; }
                case 7: { To(Shape("holding a phone", 5), 0.8, U(-0.3, 0.3), U(-0.2, 0.3)); while (t < end) { var a = (float[])now.Clone(); a[17] = (float)U(-15, 35); a[18] = (float)U(-15, 30); a[19] = (float)U(5, 45); a[20] = (float)U(5, 55); To(a, U(0.1, 0.35)); if (Often(0.3)) Stay(U(0.2, 3)); } Home(); break; }
                case 8: { To(Shape("holding a pen", 4), 0.8, U(-0.4, 0.4), U(0.2, 0.7)); while (t < end) { var a = (float[])now.Clone(); a[5] += (float)U(-5, 5); a[6] += (float)U(-7, 7); a[19] += (float)U(-5, 5); To(a, U(0.08, 0.2), U(-0.04, 0.05), U(-0.03, 0.03)); if (Often(0.1)) Stay(U(0.3, 2)); } Home(); break; }
                case 9: { To(Shape("typing", 5), 0.6, U(-0.4, 0.4), U(0.7, 1.6)); typing = true; while (t < end) { var a = Shape("typing", 4); var f = r.Next(5); if (f < 4) { a[5 + f * 3] += 18; a[6 + f * 3] += 10; } else a[19] += 12; To(a, U(0.06, 0.14)); } typing = false; Home(); Stay(0.8); break; }
                default: { var way = r.NextDouble() * 6.28; To(Shape("relaxed", 8), 0.45, 4 * Math.Cos(way), 3 * Math.Sin(way)); gone = true; Stay(U(1, 4)); gone = false; To(Easy(), U(0.4, 0.8), -x, -y); break; }
            }
        }
        m.Hours = 1; return m;
    }

    private void Pinch()
    {
        var back = (float[])now.Clone(); var a = (float[])now.Clone(); Arm.Pinch(a); if (Often(who.Loose)) for (var i = 5; i < 21; i++) a[i] = back[i] + (a[i] - back[i]) * (float)U(0.8, 0.92); var with = (float)(who.Curl * 40); a[8] += with; a[11] += with * 0.7f; meant = true; down = menu = 0; m.Meant++; To(a, who.Close); Stay(Often(who.Long) ? U(0.5, 1.5) : U(0.05, 0.3)); To(back, who.Open); Stay(0.35); if (down == 1 && menu == 0) m.Done++; else if (down > 1) m.Clicks[thing] += down - 1; m.Menus[thing] += menu; meant = false;
    }

    public static void Report(int people, int first, HandTuning tuning, HandSense? net, double agree, double clear, ParallelOptions par, string? file, string name)
    {
        var all = new Tally(); var each = new double[people]; Parallel.For(0, people, par, () => new Tally(), (i, _, m) => { var d = new Day(first + i, tuning, net, agree, clear).Run(3600); each[i] = d.Clicks.Sum() + d.Menus.Sum() + d.Scrolls.Sum(); m.Add(d); return m; }, m => { lock (all) all.Add(m); }); Array.Sort(each); double h = all.Hours;
        Console.WriteLine($"{name}: {all.Hours:#,0} hours. Meant clicks that work {100.0 * all.Done / all.Meant:0.0}%. By itself in an hour: {all.Clicks.Sum() / h:0.0} clicks, {all.Menus.Sum() / h:0.0} menus, {all.Scrolls.Sum() / h:0.0} scrolls. Half of the people below {each[people / 2]:0}, one in ten above {each[people * 9 / 10]:0}");
        for (var i = 0; i < 11; i++) Console.WriteLine($"   {Things[i],-34} {all.Times[i] / h,5:0.0} times an hour, {all.Seconds[i] / h / 60,5:0.0} min   by itself in an hour: {all.Clicks[i] / h,6:0.00} clicks {all.Menus[i] / h,6:0.00} menus {all.Scrolls[i] / h,6:0.00} scrolls");
        if (file is not null) File.WriteAllText(file, JsonSerializer.Serialize(new { all.Hours, all.Meant, all.Done, Things, all.Times, all.Seconds, all.Clicks, all.Menus, all.Scrolls, half = each[people / 2], tenth = each[people * 9 / 10] }));
    }
}
