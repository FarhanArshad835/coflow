using Coflow.Core;

enum Did { Click, Unknown, Double, Right, Drag, Tap, Scroll, Relax, Hover, Fist, Wave, Leave, Tilt, Talk, Steer }

/// <summary>What came of one thing the person did. Notes are the numbers that may explain it.</summary>
readonly record struct Outcome(Did Did, string Result, double Cost, float Delay, float[] Notes, int At);

/// <summary>What the app knows about the screen: buttons, read 20 times a second while the pointer hardly moves, as HandTargets does it.</summary>
sealed class Desktop
{
    public readonly List<RectD> Buttons = new(); public bool Silent, Empty;
    private PointD last = new(-1, -1), foundAt, askedAt; private RectD[] found = [], asked = []; private HandPlace foundOn, askedOn; private bool has, busy; private double next, ready;
    private const double Reach = 14; private static readonly PointD[] Ring = Enumerable.Range(0, 8).Select(i => new PointD(Math.Cos(i * Math.PI / 4) * Reach, Math.Sin(i * Math.PI / 4) * Reach)).ToArray();
    private static double Off(PointD a, PointD b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);
    public void Clear() { Buttons.Clear(); has = busy = false; Silent = Empty = false; }

    /// <summary>The thread that asks the app. Its answer takes a moment.</summary>
    public void Watch(double now, PointD? at, Dice r)
    {
        if (busy && now >= ready) { (foundAt, found, foundOn, has, busy) = (askedAt, asked, askedOn, true, false); next = now + 0.05; }
        if (busy || now < next) return; next = now + 0.05;
        if (at is not { } c) { has = false; return; }
        var moved = Off(c, last); last = c; if (moved > 12 || has && Off(foundAt, c) <= 3) return;
        askedAt = c; busy = true; ready = now + 0.01 + 0.06 * r.NextDouble() * r.NextDouble(); (asked, askedOn) = Around(c);
    }
    private (RectD[], HandPlace) Around(PointD at)
    {
        if (Silent) return ([], HandPlace.Unknown);
        foreach (var b in Buttons) if (b.Contains(at)) return ([b], HandPlace.Target);
        var near = new List<RectD>(); for (var i = 0; i < 8; i++) { PointD q = new(at.X + Ring[i].X, at.Y + Ring[i].Y); foreach (var b in Buttons) if (b.Contains(q) && !near.Contains(b)) near.Add(b); }
        return ([.. near], ClickHelp.Choose(at, near, Reach) is not null ? HandPlace.Target : Empty && near.Count == 0 ? HandPlace.Nothing : HandPlace.Unknown);
    }
    public HandPlace Place(PointD at) => has && Off(foundAt, at) <= 10 ? foundOn : HandPlace.Unknown;
    public PointD? Help(PointD at) => has && Off(foundAt, at) <= 10 ? ClickHelp.Choose(at, found, Reach) : null;
}

/// <summary>A person at work: steers to buttons and pinches, and in between does what hands do. The real HandPointer decides what that was.</summary>
sealed class Sim
{
    private static readonly RectD Whole = new(0, 0, 1920, 1080);
    public const string Good = "ok";

    private readonly int seed; private Dice r = new(0); private readonly Person who; private readonly HandPointer p; private readonly Desktop desk = new(); private readonly double speed; private readonly Arm arm;
    private readonly List<(double T, HandAct A)> acts = new(); private PointD cursor = new(960, 540);
    /// <summary>The joints, and the whole arm moved over the desk, in hand sizes.</summary>
    private readonly double[] q, low, high, rest, free; private double x, y;
    private readonly double[] fist = [0, 0, 0]; private readonly double wide, met;
    private double t, gap, squeeze, wobX, wobY, slow, shakeA, blur, odd, vx, vy, wander, noisy = 1; private int oddFor, lostFor; private bool gone, pinching, steering;
    public List<(double T, double Gap, PointD At, string Act)>? Trace; public int Pictures { get; private set; }

    public Sim(int seed, HandTuning tuning, double hard, double speed, double[]? curve, bool onDesk, string[]? without = null)
    {
        this.seed = seed; this.speed = speed; who = new Person(new Dice(seed * 7919L + 13), hard, onDesk, without); gap = who.Rest; drawn = Hands switch { "flat" => 1, "bent" => 2, "mix" => new Dice(seed * 101L + 7).NextDouble() is var part && part < 0.4 ? 0 : 2, _ => 0 }; arm = new(onDesk, who.Tall, who.Camera, who.Roll, who.Left);
        (low, high, rest, free) = onDesk ? (Arm.LowDesk, Arm.HighDesk, (double[])Arm.RestDesk.Clone(), new[] { 1, 0, 0.5, 0.3, 1 }) : (Arm.LowAir, Arm.HighAir, (double[])Arm.RestAir.Clone(), new[] { 1, 1, 0.5, 0.5, 0 }); rest[Arm.Curl] = who.Bent; q = (double[])rest.Clone();
        wide = Apart(arm.See(q, 0, fist, 0)); met = Apart(arm.See(q, 1, fist, 0));
        p = new(Whole, tuning) { Speed = speed, Place = desk.Place, Help = desk.Help, OnDesk = onDesk, Fingers = onDesk }; p.Gains.Load(curve);
    }
    /// <summary>For teaching: more quick taps, double clicks and resting fingers than people really have.</summary>
    public static bool Lessons;
    public Person Who => who;
    /// <summary>For teaching: every picture, and what the hand really did in it. 0 open, 1 pinched, 2 folded, 255 on the way.</summary>
    public Action<PointD[]?, double, byte>? Record;
    public HandSense? Sense { set => p.Sense = value; } public (HandSense? Net, double Agree, double Alone, double Clear) Second { set { p.Second = value.Net; p.SecondSure = (value.Agree, value.Alone, value.Clear); } }
    private double G() => r.Gauss(); private double U(double a, double b) => a + (b - a) * r.NextDouble(); private double L(double a, double b) => a * Math.Pow(b / a, r.NextDouble()); private bool Often(double share) => r.NextDouble() < share;
    private static double D(PointD a, PointD b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    private static double Apart(PointD[] o) => D(o[4], o[8]) / D(o[0], o[9]);
    private static double Smooth(double u) => u * u * u * (10 - 15 * u + 6 * u * u);

    // ---- what the camera sees ----

    private double bendy;
    /// <summary>How far thumb and index finger bend for this gap. Everybody closes them in a way of their own, and never twice exactly the same.</summary>
    private double Bent(double g) => wide - met > 0.05 ? Math.Clamp(Math.Pow(Math.Clamp((wide - g) / (wide - met), 0, 1), who.Style) * who.Reach + bendy, 0, 1) : 0;

    /// <summary>The bones as the camera sees them, with thumb and index finger exactly as far apart as they should measure, and the model's own errors.</summary>
    /// <summary>
    /// How the hands are drawn. bones: the arm of this folder. flat: the one of the tests. bent: that one, stretched, slanted and with other fingers
    /// for everybody. mix: bones and bent, for lessons; flat stays unseen for the exam. Whoever only works with one of them learned the drawing and not the pinch.
    /// </summary>
    public static string Hands = "bones";
    private readonly int drawn;
    private PointD[] Flat(double g)
    {
        var see = arm.See(q, 0, fist, 0); double size = D(see[0], see[9]), dx = x + wobX, dy = y + wobY, white = (who.White + blur * 0.004) * noisy, up = drawn == 2 ? who.Tallness : 1, slant = drawn == 2 ? who.Slant : 0, far = drawn == 2 ? who.Fingers : 1, home = who.Desk ? 1.15 * up : 0.2; var mid = who.Desk ? arm.Steer(q) : new PointD((see[0].X + see[9].X) / 2, (see[0].Y + see[9].Y) / 2); var o = new PointD[21];
        void Put(int i, double a, double b) => o[i] = new(mid.X + (a + slant * b + dx + white * G()) * size, mid.Y + (b * up + home + dy + white * G()) * size);
        void Finger(int k, double a, double f) { f = 1 - f; Put(k, a, -0.3); Put(k + 1, a, -0.3 - far * (0.25 + 0.2 * f)); Put(k + 2, a, -0.3 - far * (0.15 + 0.5 * f)); Put(k + 3, a, -0.3 - far * (0.05 + 0.8 * f)); }
        var with = squeeze * who.Curl; Put(0, 0, 0.7); Finger(5, -0.25, fist[0]); Finger(9, 0, fist[1] + with); Finger(13, 0.2, fist[2] + with); Finger(17, 0.4, fist[2] + with); Put(1, -0.3, 0.45); Put(2, -0.5, 0.2); Put(3, -0.65, 0);
        // Thumb and index finger exactly as far apart as they should measure, whatever the drawing does to the rest.
        double palm = Math.Sqrt(slant * slant + up * up), ax = 0.5 - 0.0 * slant, ay = -1.0 * up, l = Math.Sqrt(ax * ax + ay * ay), cx = -0.4 - 0.7 * slant, cy = -0.7 * up; void Tip(int i, double t) => o[i] = new(mid.X + (cx + ax / l * t * g * palm + dx + white * G()) * size, mid.Y + (cy + ay / l * t * g * palm + home + dy + white * G()) * size); Tip(4, -0.55); Tip(8, 0.45); return o;
    }
    private PointD[] Points(double g)
    {
        if (drawn > 0) return Flat(g);
        // Touching fingers do not measure zero: the model sees the tips a little apart, along the same line as when they are apart. A line that
        // turned at the touch would be a sign that no real hand gives, and a network would learn nothing else.
        double b = 0.9 * who.Touch, real = Math.Max(0, g - b), off = Math.Min(b, g);
        var o = arm.See(q, Bent(g), fist, squeeze * who.Curl, real); double size = D(o[0], o[9]), white = (who.White + blur * 0.004) * noisy * size, mx = (x + wobX) * size, my = (y + wobY) * size;
        double tx = arm.Way.X, ty = arm.Way.Y; var k = off * size / 2;
        o[4] = new(o[4].X - tx * k, o[4].Y - ty * k); o[8] = new(o[8].X + tx * k, o[8].Y + ty * k);
        for (var i = 0; i < 21; i++) o[i] = new(o[i].X + mx + white * G(), o[i].Y + my + white * G()); return o;
    }

    /// <summary>The hand as it is now, in the rules' own measures.</summary>
    public string Look() { var o = Points(gap); var z = D(o[0], o[9]); double U(int a, int b) => D(o[0], o[a]) / D(o[0], o[b]); return $"index {U(8, 6):0.00} middle {U(12, 10):0.00} ring {U(16, 14):0.00} little {U(20, 18):0.00}, thumb to index {D(o[4], o[8]) / z:0.00}, thumb to middle {D(o[4], o[12]) / z:0.00}, size {z:0} px, wrist {o[0].X:0},{o[0].Y:0}, middle tip {o[12].X:0},{o[12].Y:0}"; }

    private static bool Edge(PointD o) => o.X is < 12.8 or > 1267 || o.Y is < 7.2 or > 712;

    private void Tick()
    {
        var dt = 1 / who.Rate + (r.NextDouble() - 0.5) * 0.006; t += dt; Pictures++;
        wobX = 0.8 * wobX + 0.6 * who.White * 0.5 * G(); wobY = 0.8 * wobY + 0.6 * who.White * 0.5 * G(); slow = 0.85 * slow + 0.53 * who.Slow * G(); shakeA = 0.9 * shakeA + 0.44 * G(); bendy = 0.96 * bendy + 0.018 * G();
        var shake = who.Tremor * shakeA * Math.Sin(2 * Math.PI * 9 * t); x += vx * dt; y += vy * dt;
        if (oddFor > 0) oddFor--; else if (Often(who.Misread * (1 + blur))) { oddFor = Often(0.7) ? 0 : 1; odd = U(0.02, 1.1); } else odd = double.NaN;
        if (lostFor > 0) lostFor--; else if (Often(who.Lost * (1 + blur))) lostFor = Often(0.7) ? 1 : 1 + r.Next(5);
        double ox = x, oy = y; x += shake; y += 0.7 * shake; if (pinching) wander = 0.95 * wander + 0.0025 * G(); else if (!gone) { wander = Math.Max(0.95 * wander + 0.007 * G(), who.Touch + 0.07 - gap); }
        var seen = double.IsNaN(odd) ? Math.Max(0.01, gap + slow + wander) : odd; var points = gone || lostFor > 0 ? null : Points(seen); x = ox; y = oy;
        if (points is not null) { var there = false; foreach (var o in points) if (o.X is >= -60 and <= 1340 && o.Y is >= -60 and <= 780) { there = true; break; } if (!there) points = null; }
        Record?.Invoke(points, dt, fist[1] > 0.5 || fist[2] > 0.5 ? (byte)2 : fist[1] > 0.15 || fist[2] > 0.15 ? (byte)255 : !pinching || squeeze < 0.25 ? (byte)0 : squeeze >= 0.7 ? (byte)1 : (byte)255);
        p.Cut = points is not null && (Edge(points[4]) || Edge(points[8]));
        desk.Watch(t, steering ? cursor : null, r);
        foreach (var a in p.Step(new HandFrame(t, points), cursor)) { cursor = a.At; if (a.Kind != HandActKind.Move) acts.Add((t, a)); }
        steering = p.Armed; if (pinching) { if (p.Why != "") whys[p.Why] = whys.GetValueOrDefault(p.Why) + 1; if (!p.Armed) whys["no pointer"] = 99; }
        Trace?.Add((t, points is null ? -1 : D(points[4], points[8]) / D(points[0], points[9]), cursor, acts.Count > 0 && acts[^1].T == t ? string.Join("+", acts.Where(a => a.T == t).Select(a => a.A.Kind)) : p.Why + (p.Armed ? "" : " (no pointer)")));
    }

    // ---- what the person does ----

    private void Hold(double s) { for (var end = t + s; t < end;) Tick(); }
    /// <summary>Something changes evenly from one value to another, the way muscles do it.</summary>
    private double evenly;
    private void Ease(double s, Action<double> set) { double from = t, end = t + Math.Max(0.02, s); do { var u = Math.Clamp((t + 1 / who.Rate - from) / (end - from), 0, 1); set(evenly * u + (1 - evenly) * Smooth(u)); Tick(); } while (t < end - 0.5 / who.Rate); set(1); }
    private void Gap(double to, double s) { var from = gap; evenly = who.Evenly; Ease(s, u => gap = from + (to - from) * u); evenly = 0; }

    private double Gain(double v) { var k = Math.Clamp((v - 0.12) / 2.4, 0, 1); double far = 3300 * 0.6 * speed, near = 240 * Math.Sqrt(speed); return (near + (far - near) * Math.Pow(k, 1.3)) * p.Gains.At(v); }
    private double Travel(double h, double s) { double sum = 0; const int N = 10; for (var i = 0; i < N; i++) { var u = (i + 0.5) / N; var v = h / s * 30 * u * u * (1 - u) * (1 - u); sum += Gain(v) * v * s / N; } return sum; }
    private double Needed(double px, double s) { double lo = 0, hi = 6; for (var i = 0; i < 13; i++) { var m = (lo + hi) / 2; if (Travel(m, s) < px) lo = m; else hi = m; } return hi; }
    /// <summary>The whole arm moves, in hand sizes.</summary>
    private void Move(double dx, double dy, double s) { double was = 0; var sp = Math.Sqrt(dx * dx + dy * dy) / Math.Max(0.05, s); Ease(s, u => { x += dx * (u - was); y += dy * (u - was); was = u; blur = sp; }); blur = 0; }

    /// <summary>The joints that bring it this far along the picture with the least turning, each within its easy part. Part: how much of the way that gives.</summary>
    private (double[] To, double Part) Bend(double dx, double dy)
    {
        var see = arm.See(q, 0, fist, 0); var size = D(see[0], see[9]); var o = arm.Steer(q); double tx = o.X + dx * size, ty = o.Y + dy * size; var g = (double[])q.Clone(); var J = new double[5, 2];
        for (var i = 0; i < 8; i++)
        {
            var n = arm.Steer(g); double ex = tx - n.X, ey = ty - n.Y; if (ex * ex + ey * ey < 0.3) break; double a = 0.6, b = 0, d = 0.6;
            for (var j = 0; j < 5; j++) { if (free[j] == 0) continue; var by = j == Arm.Curl ? 0.004 : 0.4; var keep = g[j]; g[j] += by; var m = arm.Steer(g); g[j] = keep; J[j, 0] = (m.X - n.X) / 0.4; J[j, 1] = (m.Y - n.Y) / 0.4; a += free[j] * J[j, 0] * J[j, 0]; b += free[j] * J[j, 0] * J[j, 1]; d += free[j] * J[j, 1] * J[j, 1]; }
            var det = a * d - b * b; double lx = (d * ex - b * ey) / det, ly = (a * ey - b * ex) / det;
            for (var j = 0; j < 5; j++) if (free[j] > 0) g[j] = Math.Clamp(g[j] + Math.Clamp(free[j] * (J[j, 0] * lx + J[j, 1] * ly), -10, 10) * (j == Arm.Curl ? 0.01 : 1), low[j], high[j]);
        }
        var end = arm.Steer(g); return (g, ((end.X - o.X) * (tx - o.X) + (end.Y - o.Y) * (ty - o.Y)) / Math.Max(1e-6, (tx - o.X) * (tx - o.X) + (ty - o.Y) * (ty - o.Y)));
    }
    private void Turn(double[] to, double s, double fast) { var from = (double[])q.Clone(); Ease(s, u => { for (var j = 0; j < 5; j++) q[j] = from[j] + (to[j] - from[j]) * u; blur = fast; }); blur = 0; }

    /// <summary>A fist lets go of the pointer, the hand goes back to where it has room, and opens. The thumb lies on the folded fingers meanwhile.</summary>
    private int stuckBefore;
    private void Clutch(double ux, double uy)
    {
        double g0 = gap, on = U(0.1, 0.45); Ease(U(0.1, 0.25), u => { fist[0] = fist[1] = fist[2] = u; gap = g0 + (on - g0) * u; }); Hold(U(0.03, 0.15)); // Back past where the hand lies easy, away from where it is going, whichever way that is in a turned picture.
        var here = (double[])q.Clone(); rest.CopyTo(q, 0); for (var j = 0; j < 3; j++) fist[j] = 0; var to = (double[])q.Clone(); foreach (var way in stuckBefore > 1 ? [0.2] : new[] { 0.9, 0.6, 0.35 }) { var (back, part) = Bend(-ux * way, -uy * way); if (part > 0.75) { to = back; break; } } here.CopyTo(q, 0); fist[0] = fist[1] = fist[2] = 1;
        Turn(to, U(0.35, 0.5), 1); Hold(U(0.03, 0.1)); g0 = gap; var open = Math.Max(who.Rest, 0.4); Ease(U(0.12, 0.3), u => { fist[0] = fist[1] = fist[2] = 1 - u; gap = g0 + (open - g0) * u; }); Hold(0.2);
    }

    /// <summary>Pushes toward a place, looks, and pushes again, with a fist when the hand runs out of room. True: the pointer rests there.</summary>
    private bool Reach(PointD aim, double w, double h, int most = 12)
    {
        var fresh = false; double was = double.NaN;
        for (var push = 0; push < most; push++)
        {
            double dx = aim.X - cursor.X, dy = aim.Y - cursor.Y, d = Math.Sqrt(dx * dx + dy * dy);
            if (Math.Abs(dx) < 0.36 * w && Math.Abs(dy) < 0.36 * h) return true;
            var s = 1.2 * Math.Clamp(0.2 + 0.075 * Math.Log2(1 + d / 40), 0.2, 0.6); var far = Needed(d * (push == 0 ? 0.95 : 1), s) * (1 + 0.08 * G()) * who.Felt; var turn = 0.05 * G();
            double ux = dx / d * Math.Cos(turn) - dy / d * Math.Sin(turn), uy = dx / d * Math.Sin(turn) + dy / d * Math.Cos(turn); var (to, part) = Bend(ux * far, uy * far);
            // A push that moved nothing: whatever it was, people lift the hand and start again.
            var stuck = Math.Abs(d - was) < 3 && d > 25; was = d; stuckBefore = stuck ? stuckBefore + 1 : 0; if ((part < 0.7 || stuck) && !fresh) { if (pinching) { Move(ux * far, uy * far, s); Hold(U(0.06, 0.18)); continue; } Clutch(ux, uy); fresh = true; continue; }
            Trace?.Add((t, -3, aim, $"push {push}: {d:0} px to go, {far:0.00} hands, room for {part:0.00}")); fresh = false; Turn(to, s, far / s); Hold(U(0.06, 0.18)); if (!p.Armed) return false;
        }
        return Math.Abs(aim.X - cursor.X) < w / 2 && Math.Abs(aim.Y - cursor.Y) < h / 2;
    }

    private readonly Dictionary<string, int> whys = new();
    /// <summary>What the rules said while the fingers were together and nothing happened.</summary>
    private string Said => whys.Count == 0 ? "never near enough" : whys.MaxBy(w => (w.Key == "gap" ? 0 : 100) + w.Value).Key;
    private double before, began, touched, parted, near;
    /// <summary>Thumb and finger meet and part again. The hand is pushed along, and the other fingers curl a little.</summary>
    private void Shut(double seconds, double to)
    {
        before = gap = gap + wander; wander = 0; pinching = true; whys.Clear(); began = t; near = to; double g0 = gap, was = 0, px = Math.Cos(who.PushWay) * who.Push, py = Math.Sin(who.PushWay) * who.Push, lead = U(0, 0.05);
        if (lead > 0.03) { x += px * 0.1; y += py * 0.1; Tick(); }
        evenly = who.Evenly; Ease(seconds, u => { gap = g0 + (to - g0) * u; x += px * (u - was); y += py * (u - was); was = u; squeeze = u; }); evenly = 0; touched = t;
    }
    private void Part(double seconds, double to, double back = 0.7)
    {
        double g0 = gap, was = 0, px = -Math.Cos(who.PushWay) * who.Push * back, py = -Math.Sin(who.PushWay) * who.Push * back; parted = t;
        evenly = who.Evenly; Ease(seconds, u => { gap = g0 + (to - g0) * u; x += px * (u - was); y += py * (u - was); was = u; squeeze = 1 - u; }); evenly = 0; pinching = false;
    }
    /// <summary>A pinch that is meant touches, but some people are lazy: their fingers come close, quickly, and part again. The owner's own did, from 0.60 to 0.34.</summary>
    private double Near() { var touch = who.Touch + who.Depth * G(); var room = gap - touch; if (room > 0.2 && Often(who.Loose)) touch += U(0.02, Math.Min(0.16, room - 0.16)); return Math.Max(0.02, Math.Min(gap - 0.05, touch)); }
    /// <summary>How far apart the fingers go afterwards.</summary>
    private double Opens(double shut) => Often(who.Shy) ? Math.Max(shut + 0.1, Math.Min(who.Rest, shut + U(0.12, 0.22))) : Math.Max(shut + 0.1, who.Rest * U(0.95, 1.3));
    private double Held() => Often(who.Long) ? U(0.6, 1.8) : Math.Clamp(0.13 * Math.Exp(0.5 * G()), 0.03, 0.5);
    private void Back() { if (Math.Abs(gap - who.Rest) > 0.02) Gap(who.Rest, U(0.15, 0.5)); }

    private RectD Target(bool silent)
    {
        desk.Clear(); double w, h; var kind = r.NextDouble(); if (kind < 0.35) w = h = U(16, 44); else if (kind < 0.75) { w = U(50, 160); h = U(20, 44); } else { w = U(120, 400); h = U(18, 36); }
        if (silent) { w = Math.Max(24, w); h = Math.Max(24, h); }
        RectD b = new(U(20, 1880 - w), U(20, 1040 - h), w, h); desk.Buttons.Add(b); desk.Silent = silent;
        // Toolbars and lists: another button right beside.
        if (Often(0.55)) { var g = U(1, 14); var row = w < 200; foreach (var k in new[] { -1, 1 }) desk.Buttons.Add(row ? new(b.X + k * (w + g), b.Y, w, h) : new(b.X, b.Y + k * (h + g), w, h)); }
        return b;
    }

    /// <summary>The hand opens until it has the pointer, and goes back to where it lies well.</summary>
    private void Ready()
    {
        gone = pinching = false; squeeze = 0; fist[0] = fist[1] = fist[2] = 0;
        for (var i = 0; i < 8 && !p.Armed; i++) { var to = (double[])rest.Clone(); to[Arm.Curl] = who.Desk ? 0.25 : 0.05; gap = Math.Max(who.Rest, 0.55 + 0.15 * Math.Min(i, 3)); if (i == 0) (x, y) = (0, 0); Turn(to, 0.15, 0); Hold(0.35); }
        if (Math.Abs(x) + Math.Abs(y) > 0.4) Move(-x, -y, 0.4); if (Math.Abs(q[Arm.Curl] - who.Bent) > 0.25) Turn(rest, 0.4, 0); Back();
    }

    public List<Outcome> Run(int things)
    {
        var all = new List<Outcome>(things); r = new(seed * 31L + 5); Hold(0.5);
        for (var i = 0; i < things; i++)
        {
            // Each thing has chances of its own, so another set of limits meets the same hand doing the same.
            r = new Dice(seed * 1000003L + i * 101); acts.Clear(); Ready(); if (!p.Armed) { all.Add(new(Did.Steer, "no pointer", 1, 0, [], i)); continue; }
            acts.Clear(); Trace?.Add((t, -2, cursor, $"#{i}")); var z = r.NextDouble(); if (Lessons && Often(0.3)) z = Often(0.4) ? 0.5 + 0.049 * z : Often(0.4) ? 0.55 + 0.069 * z : 0.82 + 0.039 * z;
            all.Add(z < 0.40 ? Click(i, Did.Click) : z < 0.49 ? Click(i, Did.Unknown) : z < 0.55 ? Click(i, Did.Tap) : z < 0.62 ? Twice(i) : z < 0.66 ? Menu(i) : z < 0.74 ? Carry(i) : z < 0.78 ? Wheel(i) : Nothing(i, z < 0.82 ? Did.Relax : z < 0.86 ? Did.Hover : z < 0.90 ? Did.Fist : z < 0.925 ? Did.Wave : z < 0.95 ? Did.Leave : z < 0.975 ? Did.Tilt : Did.Talk));
        }
        return all;
    }

    private float[] Notes(RectD b, HandPlace on) => [(float)who.Touch, (float)before, (float)(before - near), (float)((before - near) / Math.Max(0.03, touched - began)), (float)(parted - touched), (float)Math.Min(b.Width, b.Height), (float)on, (float)who.Push, (float)who.Curl, (float)who.Rate, (float)(who.White + who.Slow), (float)who.Bent, who.Nearly ? 1 : 0, (float)(gap - near)];
    public static readonly string[] Named = ["touch", "resting gap", "closed by", "closing speed", "held", "button size", "place known", "push", "curl", "pictures/s", "noise", "fingers bent", "nearly closed", "opened by"];

    /// <summary>A click while the hand was only steering is worse than none.</summary>
    private Outcome? Stray(int i, Did did)
    {
        if (acts.FirstOrDefault(a => a.A.Kind is HandActKind.LeftDown or HandActKind.RightClick) is not { T: > 0 } a) return null;
        return new(Did.Steer, "clicked while steering", Wrong(a.A), 0, [], i);
    }
    private double Wrong(HandAct a) => (desk.Silent ? 2.5 : desk.Buttons.Any(b => b.Contains(a.At)) ? 5 : desk.Empty ? 0.5 : 2) + (a.Kind == HandActKind.RightClick ? 1 : 0);

    private Outcome Click(int i, Did did)
    {
        var b = Target(did == Did.Unknown); PointD aim = new(b.X + b.Width / 2, b.Y + b.Height / 2); if (b.Width > 90) aim = new(b.X + U(0.25, 0.75) * b.Width, aim.Y);
        if (who.Early > 0) gap = Math.Max(who.Touch + 0.12, gap * (1 - who.Early));
        if (!Reach(aim, Math.Min(b.Width, 90), b.Height)) return Stray(i, did) ?? new(Did.Steer, "did not get there", 1, 0, [], i);
        Hold(who.Dwell * U(0.6, 1.6)); if (Stray(i, did) is { } s) return s; if (!p.Armed) return new(Did.Steer, "pointer lost", 1, 0, [], i);
        acts.Clear(); var on = desk.Place(cursor); var was = cursor; var shut = Near();
        if (did == Did.Tap) { Shut(U(0.05, 0.09), shut); Part(U(0.05, 0.09), Math.Max(who.Rest, shut + 0.25)); } else { Shut(who.Close * U(0.8, 1.25), shut); Hold(Held()); Part(who.Open * U(0.8, 1.25), Opens(shut)); }
        var notes = Notes(b, on); Hold(U(0.35, 0.7)); Back(); Hold(0.15); return Judge(i, did, b, was, notes);
    }

    private Outcome Judge(int i, Did did, RectD b, PointD was, float[] notes)
    {
        var downs = acts.Where(a => a.A.Kind == HandActKind.LeftDown).ToList(); var ups = acts.Where(a => a.A.Kind == HandActKind.LeftUp).ToList(); var heard = acts.FirstOrDefault(a => a.A.Kind == HandActKind.Pressed).T; var late = (float)(downs.Count > 0 ? downs[0].T - parted : 0);
        Outcome R(string what, double cost) => new(did, what, cost, late, notes, i);
        if (acts.Any(a => a.A.Kind == HandActKind.RightClick)) return R("menu instead", 2.5);
        if (downs.Count == 0) return R(heard > 0 ? "heard, not clicked" : "missed: " + Said, heard > 0 ? 1.3 : 1);
        if (downs.Count > 1) return R("clicked twice", 2);
        if (ups.Count > 0 && D(ups[0].A.At, downs[0].A.At) > 4) return R("dragged", 2);
        if (b.Contains(downs[0].A.At)) return R(Good, 0);
        return desk.Buttons.Any(o => o.Contains(downs[0].A.At)) ? R("wrong button", 5) : R("beside", 1.2);
    }

    private Outcome Twice(int i)
    {
        var b = Target(false); if (!Reach(new(b.X + b.Width / 2, b.Y + b.Height / 2), Math.Min(b.Width, 90), b.Height)) return Stray(i, Did.Double) ?? new(Did.Steer, "did not get there", 1, 0, [], i);
        Hold(who.Dwell * U(0.6, 1.6)); if (Stray(i, Did.Double) is { } s) return s; if (!p.Armed) return new(Did.Steer, "pointer lost", 1, 0, [], i);
        acts.Clear(); var on = desk.Place(cursor); var shut = Near(); var quick = U(0.055, 0.12); var apart = shut + U(0.15, 0.4);
        Shut(quick, shut); Hold(U(0, 0.07)); Part(quick, apart, 1); Hold(U(0, 0.06)); Shut(quick, Near()); Hold(U(0, 0.08)); Part(quick, Math.Max(who.Rest, shut + 0.2)); var notes = Notes(b, on); Hold(0.5); Back(); Hold(0.15);
        var downs = acts.Where(a => a.A.Kind == HandActKind.LeftDown).ToList(); Outcome R(string what, double cost) => new(Did.Double, what, cost, 0, notes, i);
        if (acts.Any(a => a.A.Kind == HandActKind.RightClick)) return R("menu instead", 2.5); if (downs.Count == 0) return R("missed: " + Said, 1); if (downs.Count == 1) return R("only one", 1); if (downs.Count > 2) return R("three", 1);
        return !b.Contains(downs[0].A.At) ? R("beside", 1.2) : D(downs[0].A.At, downs[1].A.At) > 2.8 ? R("two single clicks, apart", 1) : downs[1].T - downs[0].T > 0.5 ? R("two single clicks, too slow", 1) : R(Good, 0);
    }

    private Outcome Menu(int i)
    {
        var b = Target(Often(0.3)); if (!Reach(new(b.X + b.Width / 2, b.Y + b.Height / 2), Math.Min(b.Width, 90), b.Height)) return Stray(i, Did.Right) ?? new(Did.Steer, "did not get there", 1, 0, [], i);
        Hold(who.Dwell); if (Stray(i, Did.Right) is { } s) return s; if (!p.Armed) return new(Did.Steer, "pointer lost", 1, 0, [], i);
        acts.Clear(); var on = desk.Place(cursor); Shut(who.Close, Near()); vx = 0.02 * G(); vy = 0.02 + 0.02 * G(); for (var end = t + 3.5; t < end && !acts.Any(a => a.A.Kind == HandActKind.RightClick);) Tick(); vx = vy = 0; Hold(U(0.1, 0.4)); Part(who.Open, Math.Max(who.Rest, near + 0.2)); var notes = Notes(b, on); Hold(0.5); Back();
        var rights = acts.Count(a => a.A.Kind == HandActKind.RightClick); var downs = acts.Count(a => a.A.Kind == HandActKind.LeftDown); return new(Did.Right, rights == 1 && downs == 0 ? Good : rights == 0 ? downs > 0 ? "click instead" : "missed: " + Said : downs > 0 ? "menu and click" : "two menus", rights == 1 && downs == 0 ? 0 : downs > 0 ? 2 : 1, 0, notes, i);
    }

    private Outcome Carry(int i)
    {
        desk.Clear(); double w = U(30, 200), h = U(24, 120), tw = U(80, 300), th = U(80, 300); RectD a = new(U(20, 1880 - w), U(20, 1040 - h), w, h), to = new(U(20, 1880 - tw), U(20, 1040 - th), tw, th); desk.Buttons.Add(a); if (!Reach(new(a.X + w / 2, a.Y + h / 2), Math.Min(w, 90), Math.Min(h, 90))) return Stray(i, Did.Drag) ?? new(Did.Steer, "did not get there", 1, 0, [], i);
        Hold(who.Dwell); if (Stray(i, Did.Drag) is { } s) return s; if (!p.Armed) return new(Did.Steer, "pointer lost", 1, 0, [], i);
        if (Math.Abs(to.X + tw / 2 - cursor.X) + Math.Abs(to.Y + th / 2 - cursor.Y) < 150) to = new(cursor.X > 960 ? cursor.X - 700 : cursor.X + 400, to.Y, tw, th);
        acts.Clear(); var on = desk.Place(cursor); Shut(who.Close, Near()); Hold(U(0.05, 0.4)); var start = t; Reach(new(to.X + tw / 2, to.Y + th / 2), tw, th, 8); Hold(U(0.08, 0.35)); var let = t; Part(who.Open, Opens(near)); var notes = Notes(a, on); Hold(0.5); Back(); Hold(0.1);
        var downs = acts.Where(q => q.A.Kind == HandActKind.LeftDown).ToList(); var ups = acts.Where(q => q.A.Kind == HandActKind.LeftUp).ToList(); Outcome R(string what, double cost) => new(Did.Drag, what, cost, ups.Count > 0 ? (float)(ups[^1].T - let) : 0, notes, i);
        if (acts.Any(q => q.A.Kind == HandActKind.RightClick)) return R("menu instead", 2); if (downs.Count == 0) return R((acts.Any(q => q.A.Kind == HandActKind.Pressed) ? "heard, then nothing: " : "missed: ") + Said, 1); if (downs[0].T == ups.FirstOrDefault().T) return R("clicked instead", 2);
        if (!a.Contains(downs[0].A.At)) return R("took nothing", 1.5); if (ups.Count == 0) return R("never let go", 3); if (ups[0].T < let) return R("dropped on the way", 2.5); if (downs.Count > 1) return R("clicked after", 2); return to.Contains(ups[0].A.At) ? R(Good, 0) : R("dropped beside", 1.5);
    }

    private Outcome Wheel(int i)
    {
        desk.Clear(); desk.Silent = Often(0.5); var way = Often(0.5) ? 1 : -1; acts.Clear(); var g0 = gap; var c0 = q[Arm.Curl]; var c1 = Math.Min(c0, 0.1); Ease(0.2, u => { fist[2] = u; q[Arm.Curl] = c0 + (c1 - c0) * u; gap = g0 + (0.75 - g0) * u; }); Hold(0.15); var strokes = 1 + r.Next(3);
        for (var k = 0; k < strokes; k++) { Move(0.05 * G(), way * U(0.3, 0.9), U(0.25, 0.5)); Hold(0.1); if (k < strokes - 1) { Move(0, -way * 0.05, 0.1); } } Hold(0.1); Ease(0.2, u => { fist[2] = 1 - u; q[Arm.Curl] = c1 + (c0 - c1) * u; gap = 0.75 + (g0 - 0.75) * u; }); Hold(0.4);
        var sum = acts.Where(a => a.A.Kind == HandActKind.Wheel).Sum(a => a.A.Wheel); var wrong = acts.Where(a => a.A.Kind is HandActKind.LeftDown or HandActKind.RightClick).ToList();
        return wrong.Count > 0 ? new(Did.Scroll, "clicked", Wrong(wrong[0].A), 0, [], i) : new(Did.Scroll, sum * -way > 0 ? Good : sum == 0 ? "did not scroll" : "scrolled the other way", sum * -way > 0 ? 0 : 1, 0, [], i);
    }

    /// <summary>Things hands do that mean nothing. Anything clicked here is wrong.</summary>
    private Outcome Nothing(int i, Did did)
    {
        // Over buttons in a row, over an app that says nothing, or over an empty page.
        desk.Clear(); var over = r.NextDouble(); if (over < 0.45) for (var a = -8; a < 8; a++) for (var b = -5; b < 5; b++) desk.Buttons.Add(new(cursor.X + a * 130, cursor.Y + b * 46, 120, 38)); else if (over < 0.8) desk.Silent = true; else desk.Empty = true;
        // Hands that mean nothing close just as quickly as hands that mean it. Only the touch is missing.
        double lull = Math.Max(who.Touch + 0.1, Math.Min(who.Rest, U(0.32, 0.46)));
        acts.Clear(); switch (did)
        {
            case Did.Relax: Gap(U(0.7, 1.05), 0.2); Hold(U(0.2, 1)); Gap(lull, L(0.06, 0.7)); if (Often(0.5)) Move(U(-0.6, 0.6), U(-0.4, 0.4), U(0.3, 0.8)); Hold(U(0.6, 2)); break;
            case Did.Hover: { if (Often(0.12)) { Gap(Math.Max(who.Touch + 0.06, U(0.25, 0.4)), 0.4); for (var n = 6 + r.Next(10); n > 0; n--) { if (Often(0.5)) Move(U(-0.3, 0.3), U(-0.2, 0.2), U(0.3, 0.8)); Hold(U(0.5, 1.5)); } } var g = Math.Max(who.Touch + 0.08, U(0.24, 0.42)); Gap(g, L(0.08, 0.5)); for (var n = 2 + r.Next(4); n > 0; n--) { if (Often(0.6)) Move(U(-0.25, 0.25), U(-0.2, 0.2), U(0.2, 0.6)); Hold(U(0.2, 1)); g = Math.Clamp(g + 0.03 * G(), Math.Max(who.Touch + 0.08, 0.24), 0.46); if (Often(0.3)) Gap(U(0.4, 0.8), L(0.08, 0.4)); Gap(g, L(0.07, 0.8)); } break; }
            case Did.Fist: { var way = r.NextDouble() * 6.28; Clutch(Math.Cos(way), Math.Sin(way)); break; }
            case Did.Wave: for (var n = 3 + r.Next(5); n > 0; n--) { var sp = U(0.4, 1.1) * (n % 2 == 0 ? 1 : -1); gap = Math.Max(who.Touch + 0.12, gap + 0.06 * G()); Move(sp, 0.1 * G(), U(0.13, 0.3)); } break;
            case Did.Leave: { double way = r.NextDouble() * 6.28; noisy = 3; Move(1.5 * Math.Cos(way), 1.5 * Math.Sin(way), 0.35); gone = true; Hold(U(0.1, 1.5)); gone = false; gap = Math.Max(who.Touch + 0.13, U(0.3, 0.9)); Move(-1.5 * Math.Cos(way), -1.5 * Math.Sin(way), U(0.3, 0.6)); noisy = 1; break; }
            case Did.Tilt: { double keep = Often(0.5) ? lull + 0.03 : gap, by = U(0.15, 0.4), e0 = q[Arm.Ext], up = (who.Desk ? 45 : 35) * (Often(0.5) || who.Desk ? 1 : -1); Gap(keep, 0.3); Ease(U(0.2, 0.5), u => { q[Arm.Ext] = e0 + up * u; gap = keep * (1 + by * u); }); Hold(U(0.2, 0.8)); Ease(U(0.15, 0.5), u => { q[Arm.Ext] = e0 + up * (1 - u); gap = keep * (1 + by * (1 - u)); }); break; }
            default: for (var n = 3 + r.Next(5); n > 0; n--) { double g0 = gap, to = Math.Max(who.Touch + 0.1, U(0.26, 1.1)); double dx = U(-0.5, 0.5), dy = U(-0.4, 0.4), was = 0; var s = L(0.08, 0.4); Ease(s, u => { gap = g0 + (to - g0) * u; x += dx * (u - was); y += dy * (u - was); was = u; blur = 1; }); blur = 0; Hold(U(0, 0.25)); } break;
        }
        Hold(0.5); Back(); Hold(0.2);
        var wrong = acts.Where(a => a.A.Kind is HandActKind.LeftDown or HandActKind.RightClick).ToList(); var scrolled = acts.Any(a => a.A.Kind == HandActKind.Wheel);
        return wrong.Count > 0 ? new(did, wrong[0].A.Kind == HandActKind.RightClick ? "opened a menu" : "clicked", Wrong(wrong[0].A), 0, [], i) : scrolled ? new(did, "scrolled", 1, 0, [], i) : new(did, Good, 0, 0, [], i);
    }
}
