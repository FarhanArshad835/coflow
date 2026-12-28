// The elbow lies on the armrest and never moves. Forearm and wrist do everything else. How far must the hand go for each of 20 boxes of the
// screen, and does a click on a 1 cm button there work? Coflow's own click rules steer; the pushes are as slow as the owner's really are.
using System.Globalization; using System.Text.Json; using Coflow.Core;
var arg = args.ToDictionary(a => a.Split('=')[0], a => a.Split('=')[1]); double Arg(string k, double d) => arg.TryGetValue(k, out var v) ? double.Parse(v, CultureInfo.InvariantCulture) : d;
double speed = Arg("speed", 1); var tries = (int)Arg("tries", 240); Arm.Slow = Arg("time", 1.5); Arm.Start = Arg("start", 48);
// The speeds somebody's Coflow learned: their settings.json. Without it, as on the first day.
var curve = arg.TryGetValue("curve", out var learned) ? JsonDocument.Parse(File.ReadAllText(learned)).RootElement.GetProperty("handCurve").EnumerateArray().Select(x => x.GetDouble()).ToArray() : null;
double P(IEnumerable<double> v, double q) { var a = v.Order().ToArray(); return a.Length == 0 ? 0 : a[(int)(q * (a.Length - 1))]; }
var par = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount - 4) };
static RectD Cm(int screen, double x, double y) => screen == 1 ? new(x * 32, y * 1080 / 34, 32, 1080.0 / 34) : new(-1920 + x * 1920 / 34, y * 1080 / 19, 1920.0 / 34, 1080.0 / 19);
Visit[] Go(string way, int screen, Func<Random, (double X, double Y)> where, bool rested, int n) { var v = new Visit[n]; Parallel.For(0, n, par, i => { var r = new Random(i * 7 + 1); var arm = new Arm(r, speed, curve, way); if (!rested) { arm.Rest(new(r.NextDouble() * 1900, r.NextDouble() * 1060)); arm.To(Cm(1, r.NextDouble() * 59, r.NextDouble() * 33)); } var (x, y) = where(r); v[i] = arm.To(Cm(screen, x, y)); }); return v; }
string Line(Visit[] v) => $"hand {P(v.Select(x => x.Net), .5),4:0.0} cm (90%: {P(v.Select(x => x.Net), .9),4:0.0}), whole way {P(v.Select(x => x.Path), .5),4:0.0} | forearm {P(v.Select(x => x.Turn), .5),2:0} deg sideways {P(v.Select(x => x.Rise), .5),2:0} up/down, wrist {P(v.Select(x => x.Wrist), .5),2:0} | {P(v.Select(x => x.Time), .5) + 0.3,3:0.0} s | fist {100.0 * v.Count(x => x.Fists > 0) / v.Length,3:0}% | clicked {100.0 * v.Count(x => x.Hit) / v.Length,5:0.0}%";
var ways = new[] { ("both", "forearm and wrist"), ("arm", "forearm only"), ("wrist", "wrist only") }; var boxes = new List<object>();
if (arg.ContainsKey("check")) { foreach (var (lo, hi) in new[] { (0, 10), (10, 20), (20, 30), (30, 60) }) { var all = new List<Visit>(); foreach (var way in new[] { "both" }) all.AddRange(Go(way, 1, r => (r.NextDouble() * 59, r.NextDouble() * 33), false, 1500)); var q = all.Where(v => v.Far >= lo && v.Far < hi).ToArray(); Console.WriteLine($"  on the screen {lo,2} to {hi} cm: {Line(q)}"); } return; }
if (arg.ContainsKey("top")) { foreach (var sp in new[] { 1, 1.2, 1.44, 1.73 }) { speed = sp; var row = new Visit[4][]; for (var k = 0; k < 4; k++) { var Y = k; row[k] = Go("both", 1, r => (r.NextDouble() * 59, Y * 8.5 + r.NextDouble() * 7.5), true, 500); } var any = Go("both", 1, r => (r.NextDouble() * 59, r.NextDouble() * 33), false, 900); Console.WriteLine($"start {Arm.Start:0} deg, speed {sp * 100:0}%: from the middle to row 1 {P(row[0].Select(v => v.Net), .5):0.0} cm, fist {100.0 * row[0].Count(v => v.Fists > 0) / 500:0}% | row 2 {P(row[1].Select(v => v.Net), .5):0.0} | row 3 {P(row[2].Select(v => v.Net), .5):0.0} | row 4 {P(row[3].Select(v => v.Net), .5):0.0}, fist {100.0 * row[3].Count(v => v.Fists > 0) / 500:0}% || any to any: {P(any.Select(v => v.Net), .5):0.0} cm, whole way {P(any.Select(v => v.Path), .5):0.0}, fist {100.0 * any.Count(v => v.Fists > 0) / 900:0}%, {P(any.Select(v => v.Time), .5) + 0.3:0.0} s, clicked {100.0 * any.Count(v => v.Hit) / 900:0.0}%"); } return; }
if (arg.ContainsKey("speeds")) { foreach (var sp in new[] { 0.8, 1, 1.2, 1.44, 1.73, 2.07 }) { speed = sp; var v = Go("both", 1, r => (r.NextDouble() * 59, r.NextDouble() * 33), false, 1500); Console.WriteLine($"speed {sp * 100:0}%: {Line(v)}"); } return; }
foreach (var (way, name) in ways)
{
    Console.WriteLine($"== {name}: big screen in 20 boxes of 12 x 8.5 cm, each {tries} times from rest with the pointer in the middle, and {tries} times from anywhere"); int hit = 0, n = 0;
    for (var by = 0; by < 4; by++) for (var bx = 0; bx < 5; bx++)
    {
        int X = bx, Y = by; (double, double) In(Random r) => (X * 12 + r.NextDouble() * 11, Y * 8.5 + r.NextDouble() * 7.5); var a = Go(way, 1, In, true, tries); var b = Go(way, 1, In, false, tries); hit += a.Concat(b).Count(v => v.Hit); n += a.Length + b.Length;
        Console.WriteLine($"  box {by * 5 + bx + 1,2}: {Line(a)} || from anywhere: hand {P(b.Select(v => v.Net), .5):0.0} cm, fist {100.0 * b.Count(v => v.Fists > 0) / b.Length:0}%, clicked {100.0 * b.Count(v => v.Hit) / b.Length:0.0}%");
        boxes.Add(new { way, box = by * 5 + bx + 1, net = P(a.Select(v => v.Net), .5), net90 = P(a.Select(v => v.Net), .9), path = P(a.Select(v => v.Path), .5), turn = P(a.Select(v => v.Turn), .5), rise = P(a.Select(v => v.Rise), .5), wrist = P(a.Select(v => v.Wrist), .5), time = P(a.Select(v => v.Time), .5) + 0.3, fist = a.Average(v => v.Fists > 0 ? 1.0 : 0), hit = a.Concat(b).Average(v => v.Hit ? 1.0 : 0), fistAny = b.Average(v => v.Fists > 0 ? 1.0 : 0), netAny = P(b.Select(v => v.Net), .5) });
    }
    Console.WriteLine($"  all: clicked {100.0 * hit / n:0.00}% of {n}");
    foreach (var (label, sc, x, y) in new[] { ("big top left", 1, 0, 0), ("big top right", 1, 59, 0), ("big bottom left", 1, 0, 33), ("big bottom right", 1, 59, 33), ("laptop top left", 0, 0, 0), ("laptop top right", 0, 33, 0), ("laptop bottom left", 0, 0, 18), ("laptop bottom right", 0, 33, 18), ("laptop middle", 0, 17, 9) })
    { var v = Go(way, sc, _ => (x, y), true, tries); Console.WriteLine($"  {label,-20}: {Line(v)}"); boxes.Add(new { way, box = 0, corner = label, net = P(v.Select(q => q.Net), .5), path = P(v.Select(q => q.Path), .5), turn = P(v.Select(q => q.Turn), .5), rise = P(v.Select(q => q.Rise), .5), wrist = P(v.Select(q => q.Wrist), .5), time = P(v.Select(q => q.Time), .5) + 0.3, fist = v.Average(q => q.Fists > 0 ? 1.0 : 0), hit = v.Average(q => q.Hit ? 1.0 : 0) }); }
}
File.WriteAllText(arg.GetValueOrDefault("out", "boxes.json"), JsonSerializer.Serialize(boxes));

record Visit(bool Reached, bool Hit, double Time, int Fists, int Pushes, double Path, double Net, double Turn, double Rise, double Wrist, double Far, bool Out);

sealed class Arm
{
    // Centimetres and degrees. Forearm 26 cm from the elbow to the wrist (5 ft 8), middle knuckle 9.5 cm further, middle of the palm 7.6.
    const double Fore = 26, Hand = 9.5, Palm = 7.6, Rad = Math.PI / 180, Focal = 914, Far = 58; public static double Slow = 1.5, Start = 48; static readonly RectD Desk = new(-1920, 0, 3840, 1080);
    // Forearm lean and lift, wrist sideways and up/down: at rest, and how far each side is easy.
    static readonly double[] Rested = [0, 48, 0, 0], Low = [-18, 28, -9, -12], High = [18, 65, 9, 12];
    static double[] Home => [0, Start, 0, 0];
    readonly Random r; readonly HandPointer p; readonly double speed; readonly double[] free; double[] q = Home; double t, fold = 1, pinch, wx, wy, tremor, path, net, felt = 1; PointD cursor = new(960, 540); readonly double camX, camY, camZ; bool outside; RectD? button; readonly List<HandAct> acts = new(); (double X, double Y, double Z) start; readonly double[] least = new double[4], most = new double[4];
    public Arm(Random r, double speed, double[]? curve, string way)
    {
        this.r = r; this.speed = speed; free = way switch { "arm" => [1, 1, 0, 0], "wrist" => [0, 0, 1, 1], _ => [1, 1, 0.5, 0.5] }; p = new(Desk) { Speed = speed }; p.Gains.Load(curve);
        var c = At(q, Palm); camY = c.Y + Far; camX = c.X + 100 / Focal * Far; camZ = c.Z - 20 / Focal * Far;
        p.Place = a => button is { } b && a.X > b.X - 14 && a.X < b.X + b.Width + 14 && a.Y > b.Y - 14 && a.Y < b.Y + b.Height + 14 ? HandPlace.Target : HandPlace.Unknown; p.Help = a => button is { } b ? ClickHelp.Choose(a, [b], 14) : null; Open();
    }
    void Open() { pinch = 0; Hold(0.8); for (var i = 1; i <= 8; i++) { pinch = 0.6 * i / 8; Tick(); } Hold(0.3); }
    public void Rest(PointD at) { cursor = at; Hold(0.2); }
    double G() => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());
    static (double X, double Y, double Z) At(double[] q, double along) { double A = q[0] * Rad, L = q[1] * Rad, B = (q[0] + q[2]) * Rad, H = (q[1] + 20 + q[3]) * Rad; return (Fore * Math.Sin(A) + along * Math.Sin(B), Fore * Math.Cos(A) * Math.Cos(L) + along * Math.Cos(B) * Math.Cos(H), Fore * Math.Cos(A) * Math.Sin(L) + along * Math.Cos(B) * Math.Sin(H)); }
    PointD Px((double X, double Y, double Z) c) { var d = camY - c.Y; return new(640 + Focal * (c.X - camX) / d, 360 - Focal * (c.Z - camZ) / d); }
    PointD[] Points()
    {
        var o = new PointD[21]; double B = (q[0] + q[2]) * Rad, H = (q[1] + 20 + q[3]) * Rad; wx = 0.8 * wx + 0.3 * G(); wy = 0.8 * wy + 0.3 * G(); tremor = 0.9 * tremor + 0.012 * G(); var w = At(q, 0); outside = false;
        void Set(int i, double side, double down) { double along = (0.7 - down) * Hand, across = side * Hand; var s = Px((w.X + along * Math.Sin(B) + across * Math.Cos(B) + tremor, w.Y + along * Math.Cos(B) * Math.Cos(H), w.Z + along * Math.Cos(B) * Math.Sin(H) - across * Math.Sin(B))); o[i] = new(s.X + wx + 0.8 * G(), s.Y + wy + 0.8 * G()); outside |= s.X < 6 || s.X > 1274 || s.Y < 4 || s.Y > 716; }
        void Finger(int k, double x) { Set(k, x, -0.3); Set(k + 1, x, -0.55 - 0.2 * fold); Set(k + 2, x, -0.45 - 0.5 * fold); Set(k + 3, x, -0.35 - 0.8 * fold); }
        Set(0, 0, 0.7); Finger(5, -0.25); Finger(9, 0); Finger(13, 0.2); Finger(17, 0.4); Set(1, -0.3, 0.45); Set(2, -0.5, 0.2); Set(3, -0.65, 0);
        double fy = -0.35 - 0.8 * fold; Set(4, -0.75 + 0.35 * pinch, -0.15 - 0.55 * pinch); Set(8, -0.25 - 0.15 * pinch, fy + (-0.7 - fy) * pinch); return o;
    }
    void Tick() { t += 1 / 30.0; foreach (var e in p.Step(new HandFrame(t, Points()), cursor)) { cursor = e.At; if (e.Kind != HandActKind.Move) acts.Add(e); } }
    void Hold(double s) { for (var n = (int)Math.Round(s * 30); n > 0; n--) Tick(); }
    void MoveTo(double[] to, double s)
    {
        var from = (double[])q.Clone(); var n = Math.Max(2, (int)Math.Round(s * 30)); var was = At(q, Palm);
        for (var i = 1; i <= n; i++) { var u = i / (double)n; var k = u * u * u * (10 - 15 * u + 6 * u * u); for (var j = 0; j < 4; j++) { q[j] = from[j] + (to[j] - from[j]) * k; least[j] = Math.Min(least[j], q[j]); most[j] = Math.Max(most[j], q[j]); } var h = At(q, Palm); path += D(h, was); net = Math.Max(net, D(h, start)); was = h; Tick(); }
    }
    static double D((double X, double Y, double Z) a, (double X, double Y, double Z) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));
    double Gain(double v) { var k = Math.Clamp((v - 0.12) / 2.4, 0, 1); double far = 3300 * speed, near = 240 * Math.Sqrt(speed); return (near + (far - near) * Math.Pow(k, 1.3)) * p.Gains.At(v); }
    double Travel(double cm, double s) { double sum = 0; const int N = 24; for (var i = 0; i < N; i++) { var u = (i + 0.5) / N; var v = cm / Hand / s * 30 * u * u * (1 - u) * (1 - u); sum += Gain(v) * v * s / N; } return sum; }
    double Needed(double px, double s) { double lo = 0, hi = 30; for (var i = 0; i < 24; i++) { var m = (lo + hi) / 2; if (Travel(m, s) < px) lo = m; else hi = m; } return hi; }
    // The joints that push the palm this far along the picture with the least turning, each within its easy part. Part: how much of it that gives.
    (double[] Q, double Part) Push(double ux, double uy, double cm)
    {
        var size = Dist(Px(At(q, 0)), Px(At(q, Hand))); var o = Px(At(q, Palm)); double tx = o.X + ux * cm / Hand * size, ty = o.Y + uy * cm / Hand * size; var g = (double[])q.Clone(); var w = (double[])free.Clone();
        for (var i = 0; i < 14; i++)
        {
            var n = Px(At(g, Palm)); double ex = tx - n.X, ey = ty - n.Y; if (ex * ex + ey * ey < 0.3) break; var J = new double[4, 2]; for (var j = 0; j < 4; j++) { var h = (double[])g.Clone(); h[j] += 0.4; var m = Px(At(h, Palm)); J[j, 0] = (m.X - n.X) / 0.4; J[j, 1] = (m.Y - n.Y) / 0.4; }
            double a = 0.6, b = 0, d = 0.6; for (var j = 0; j < 4; j++) { a += w[j] * J[j, 0] * J[j, 0]; b += w[j] * J[j, 0] * J[j, 1]; d += w[j] * J[j, 1] * J[j, 1]; } var det = a * d - b * b; double lx = (d * ex - b * ey) / det, ly = (a * ey - b * ex) / det;
            for (var j = 0; j < 4; j++) { g[j] += Math.Clamp(w[j] * (J[j, 0] * lx + J[j, 1] * ly), -10, 10); if (g[j] <= Low[j] || g[j] >= High[j]) { g[j] = Math.Clamp(g[j], Low[j], High[j]); } }
        }
        var end = Px(At(g, Palm)); return (g, ((end.X - o.X) * (tx - o.X) + (end.Y - o.Y) * (ty - o.Y)) / Math.Max(1e-6, (tx - o.X) * (tx - o.X) + (ty - o.Y) * (ty - o.Y)));
    }
    static double Dist(PointD a, PointD b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    public Visit To(RectD c)
    {
        button = c; if (!p.Armed) { q = Home; Open(); } Hold(0.1); double from = t; int fists = 0, pushes = 0; var o = false; var fresh = false; path = net = 0; start = At(q, Palm); for (var j = 0; j < 4; j++) least[j] = most[j] = q[j]; PointD aim = new(c.X + c.Width / 2, c.Y + c.Height / 2); var far = Dist(aim, cursor) / 32; bool In() => c.Contains(cursor); acts.Clear();
        while (t - from < 14)
        {
            double dx = aim.X - cursor.X, dy = aim.Y - cursor.Y, d = Math.Sqrt(dx * dx + dy * dy); if (In() && d < 0.42 * c.Width) { Hold(0.1); if (In()) break; }
            var s = Slow * Math.Clamp(0.24 + 0.075 * Math.Log2(1 + d / 40), 0.27, 0.6); var cm = Math.Min(Needed(d * (pushes == 0 ? 0.95 : 1), s) / felt, 16) * (1 + 0.08 * G()); var turn = 0.05 * G(); double ux = dx / d * Math.Cos(turn) - dy / d * Math.Sin(turn), uy = dx / d * Math.Sin(turn) + dy / d * Math.Cos(turn);
            var (g, part) = Push(ux, uy, cm);
            if (part < 0.8 && !fresh)
            {
                // Not enough easy room left that way: a fist, the hand goes to the other side, and opens again. The pointer waits.
                fists++; fresh = true; foreach (var f in new[] { 0.6, 0.25, 0, 0 }) { fold = f; Tick(); } var room = Math.Min(cm, 12) * 0.55; var back = Home; if (free[0] > 0) { back[0] -= ux * room * 1.7; back[1] += uy * room * 1.9; } else { back[0] = q[0]; back[1] = q[1]; back[2] = -9 * ux; back[3] = 12 * uy; } for (var j = 0; j < 4; j++) back[j] = Math.Clamp(back[j], Low[j], High[j]);
                MoveTo(back, 0.45); foreach (var f in new[] { 0.3, 0.7, 1 }) { fold = f; Tick(); } Hold(0.2); if (fists > 9) break; continue;
            }
            // Less room than wanted: as far as it goes, and just as quick, so the pointer is not slower for it.
            fresh = false; pushes++; var expect = Travel(cm * Math.Clamp(part, 0.05, 1), s); MoveTo(g, s); o |= outside; Hold(0.17); var went = Math.Sqrt(Math.Pow(cursor.X - (aim.X - dx), 2) + Math.Pow(cursor.Y - (aim.Y - dy), 2)); if (part > 0.8 && d > 25 && went > 5) felt = Math.Clamp(felt * Math.Pow(went / d, 0.25), 0.6, 1.8);
        }
        var time = t - from; var there = In(); double N = net, Pa = path; double[] lo = (double[])least.Clone(), hi = (double[])most.Clone(); acts.Clear();
        foreach (var v in new[] { 0.8, 0.95, 1, 1, 1, 0.9, 0.7, 0.5, 0.5, 0.55, 0.6 }) { q[1] -= (v - pinch) * 0.5; pinch = v; Tick(); }
        var down = acts.Where(e => e.Kind == HandActKind.LeftDown).ToList(); var hit = down.Count == 1 && c.Contains(down[0].At); button = null; Hold(0.1);
        return new(there, hit, time, fists, pushes, Pa, N, hi[0] - lo[0], hi[1] - lo[1], Math.Max(hi[2] - lo[2], hi[3] - lo[3]), far, o);
    }
}
