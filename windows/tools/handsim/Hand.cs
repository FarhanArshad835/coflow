using System.Numerics; using System.Runtime.CompilerServices; using Coflow.Core;

/// <summary>A turned frame: where its x, y and z point. Turning goes around its own axes, one after the other.</summary>
readonly struct Turn3(Vector3 x, Vector3 y, Vector3 z)
{
    public readonly Vector3 X = x, Y = y, Z = z; public const float Rad = MathF.PI / 180; public static readonly Turn3 None = new(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public Vector3 To(Vector3 v) => X * v.X + Y * v.Y + Z * v.Z;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public Turn3 To(in Turn3 t) => new(To(t.X), To(t.Y), To(t.Z));
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public Turn3 AroundX(float d) { var (s, c) = MathF.SinCos(d * Rad); return new(X, Y * c + Z * s, Z * c - Y * s); }
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public Turn3 AroundY(float d) { var (s, c) = MathF.SinCos(d * Rad); return new(X * c - Z * s, Y, Z * c + X * s); }
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public Turn3 AroundZ(float d) { var (s, c) = MathF.SinCos(d * Rad); return new(X * c + Y * s, Y * c - X * s, Z); }
}

/// <summary>
/// A right arm with its real bones, in centimetres and degrees: x right, y away from the person, z up. The same model as the 3D page "Hand reach
/// on the desk" (forearm, wrist, three joints in each finger, a thumb on its saddle joint), sized for a person of 172.7 cm.
/// The elbow rests, the hand is held up and the palm faces the camera.
/// </summary>
sealed class Arm
{
    private const float Rad = Turn3.Rad, Fore = 25.2f, Hs = 172.7f * 0.108f / 19.5f, Pad = 0.62f;
    private static readonly Vector3[] Knuckle = [default, new Vector3(-2.5f, 9.2f, .2f) * Hs, new Vector3(-.4f, 9.5f, .45f) * Hs, new Vector3(1.5f, 8.9f, .25f) * Hs, new Vector3(3.2f, 8.0f, -.15f) * Hs];
    // The last bone ends where a hand model puts the tip: a little before the end of the finger.
    private static readonly Vector3[] Bone = [new Vector3(4.5f, 3.3f, 2.7f) * Hs - new Vector3(0, 0, .75f), .. new[] { new Vector3(4.3f, 2.5f, 2.2f), new(4.8f, 2.9f, 2.3f), new(4.5f, 2.8f, 2.3f), new(3.6f, 2.1f, 2.1f) }.Select(v => v * Hs - new Vector3(0, 0, Pad))];
    private static readonly float[] Fan = [0, 5, 0, -5, -11]; private static readonly Vector3 Saddle = new(-1.9f * Hs, 2.2f * Hs, -.7f); private static readonly Turn3 ThumbBase = Turn3.None.AroundZ(42).AroundX(-14).AroundY(-55);

    /// <summary>Forearm sideways and up, wrist sideways and up, and how far the fingers curl (0 to 1).</summary>
    public const int Sweep = 0, Lift = 1, Dev = 2, Ext = 3, Curl = 4;
    public static readonly double[] Low = [-18, 28, -9, -12, 0], High = [18, 65, 9, 12, .6], Rest = [0, 48, 0, 0, .2], Open = [0, 0, 0];

    /// <summary>Where the camera is: how far, tilted along the arm and across it, turned around its own line of sight, and how far off the middle of the picture the hand is (in hand sizes).</summary>
    public readonly record struct Camera(double Far, double Along = 0, double Across = 0, double Turned = 0, double OffX = 0, double OffY = 0);
    private readonly bool left; private readonly float scale, roll, shown; private const float Focal = 914; private readonly Vector3 eye, right, up, ahead;
    // Used again for every picture: whoever wants to keep one copies it.
    private readonly Vector3[] joints = new Vector3[21]; private readonly PointD[] seen = new PointD[21];

    /// <summary>Roll: the forearm turned, so the hand shows its side.</summary>
    public Arm(double scale, Camera at, double roll = 0, bool left = false)
    {
        (this.scale, this.roll, this.left) = ((float)scale, (float)roll, left);
        var o = Joints(Rest, 0, Open, 0); var aim = (o[0] + o[9] + o[12]) * (this.scale / 3); (right, up, ahead) = (Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitY);
        // How much of the space between thumb and index finger a camera sees that looks straight at the hand, against the length of the palm.
        float Flat(Vector3 v) => MathF.Sqrt(MathF.Pow(Vector3.Dot(v, right), 2) + MathF.Pow(Vector3.Dot(v, up), 2)) / v.Length(); shown = Flat(o[8] - o[4]) / Flat(o[9] - o[0]); var size = (o[9] - o[0]).Length() * this.scale;
        static (Vector3, Vector3) Swing(Vector3 a, Vector3 b, double d) { var (s, c) = MathF.SinCos((float)d * Rad); return (a * c + b * s, b * c - a * s); }
        (up, ahead) = Swing(up, ahead, at.Along); (right, ahead) = Swing(right, ahead, at.Across); (right, up) = Swing(right, up, at.Turned); eye = aim - ahead * (float)at.Far - right * (float)at.OffX * size - up * (float)at.OffY * size;
    }

    /// <summary>A finger's joints all turn around the same line, so it stays in one plane, and three angles tell where its joints are.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (Vector3 P2, Vector3 P3, Vector3 Tip, Vector3 Palm) Chain(in Turn3 m, Vector3 from, Vector3 bone, float a, float b, float c)
    {
        var (s1, c1) = MathF.SinCos(a * Rad); var (s2, c2) = MathF.SinCos((a + b) * Rad); var (s3, c3) = MathF.SinCos((a + b + c) * Rad); var p2 = from + (m.Y * c1 - m.Z * s1) * bone.X; var p3 = p2 + (m.Y * c2 - m.Z * s2) * bone.Y; return (p2, p3, p3 + (m.Y * c3 - m.Z * s3) * bone.Z, -(m.Y * s3 + m.Z * c3));
    }
    /// <summary>The first joint bends until the tip lies on a table: from such a hand the pinch is found. Its height is a cosine of the angle, so the answer is direct.</summary>
    private static float Landed(in Turn3 m, Vector3 from, Vector3 bone, float b, float c, float lie, float low, float high)
    {
        var (s1, c1) = MathF.SinCos(b * Rad); var (s2, c2) = MathF.SinCos((b + c) * Rad); float u = bone.X + bone.Y * c1 + bone.Z * c2, v = bone.Y * s1 + bone.Z * s2, y = m.Y.Z, z = m.Z.Z, p = y * u - z * v, q = -y * v - z * u;
        return Math.Clamp((MathF.Atan2(q, p) + MathF.Acos(Math.Clamp((lie - from.Z) / MathF.Sqrt(p * p + q * q), -1, 1))) / Rad, low, high);
    }

    private readonly record struct Bend(float Side, float Cmc, float Mcp, float Ip) { public Bend Toward(Bend o, float k) => new(Side + (o.Side - Side) * k, Cmc + (o.Cmc - Cmc) * k, Mcp + (o.Mcp - Mcp) * k, Ip + (o.Ip - Ip) * k); }
    // Thumb and index finger meet: joint angles found by trying, inside what the joints can do.
    private static readonly (float Mcp, float Pip, float Side, Bend T) Meet = FindMeet();
    private static (float, float, float, Bend) FindMeet()
    {
        // A hand at rest on a table, the forearm down to it.
        var f0 = Turn3.None.AroundZ(14).AroundX(MathF.Asin((2.6f - 3.7f) / Fore) / Rad); var (w, h) = (new Vector3(0, 0, 3.7f) + f0.Y * Fore, f0.AroundX(12)); var pip = 6 + .32f * 94; var from0 = Landed(h.AroundZ(Fan[1]), w + h.To(Knuckle[1]), Bone[1], pip, pip * .62f, Pad, -35, 90); float[] v = [from0 + 12, 48, 0, 12, 10, 25, 20], from = [.. v]; float[][] lim = [[0, 85], [10, 100], [-12, 12], [-20, 45], [-20, 40], [0, 55], [0, 70]];
        float Cost(float[] q)
        {
            var a = Chain(h.AroundZ(Fan[1] + q[2]), w + h.To(Knuckle[1]), Bone[1], q[0], q[1], q[1] * .62f); var b = Chain(h.To(ThumbBase).AroundZ(q[3]), w + h.To(Saddle), Bone[0], q[4], q[5], q[6]); var gap = (a.Tip + a.Palm * .55f - (b.Tip + b.Palm * .7f)).Length(); var face = Vector3.Dot(a.Palm, b.Palm); float sum = 0, la = Math.Max(0, .9f - a.Tip.Z), lb = Math.Max(0, .9f - b.Tip.Z); for (var i = 0; i < 7; i++) sum += (q[i] - from[i]) * (q[i] - from[i]) / 3600;
            return gap * gap * 30 + (face + .8f) * (face + .8f) * 2 + sum + la * la * 20 + lb * lb * 20;
        }
        var c = Cost(v); for (var step = 8f; step > .05f;) { var better = false; for (var i = 0; i < 7; i++) foreach (var s in new[] { -step, step }) { var n = (float[])v.Clone(); n[i] = Math.Clamp(n[i] + s, lim[i][0], lim[i][1]); var k = Cost(n); if (k < c - 1e-6f) { c = k; v = n; better = true; } } if (!better) step /= 2; }
        return (v[0], v[1], v[2], new(v[3], v[4], v[5], v[6]));
    }

    private (Vector3 Wrist, Turn3 Hand) Held(double[] q) => Held(q, roll);
    private static (Vector3 Wrist, Turn3 Hand) Held(double[] q, float roll) { var (sa, ca) = MathF.SinCos((float)q[Sweep] * Rad); var (sl, cl) = MathF.SinCos((float)q[Lift] * Rad); return (new Vector3(sa, ca * cl, ca * sl) * Fore, Turn3.None.AroundY((float)q[Sweep]).AroundX((float)(q[Lift] + 28 + q[Ext])).AroundY(roll).AroundZ((float)q[Dev])); }

    /// <summary>How far a free finger bends at its knuckle and in the middle.</summary>
    private static (float Mcp, float Pip) Easy(int f, float curl) => (8 + curl * 42, (6 + curl * 94) * (f is 1 or 4 ? .95f : 1));

    /// <summary>What steers, as the camera sees it: the palm.</summary>
    public PointD Steer(double[] q) { var (w, h) = Held(q); var e = Eye(w); double x = e.X, y = e.Y; for (var f = 1; f < 5; f++) { e = Eye(w + h.To(Knuckle[f])); x += e.X; y += e.Y; } return new(x / 5, y / 5); }

    /// <summary>The 21 points of a hand model, in space. Pinch: 0 open, 1 the tips meet. Fists: thumb and index, middle, ring and little; 0 open, 1 closed. Along: how far the other fingers curl with a pinch.</summary>
    private Vector3[] Joints(double[] q, double pinch, double[] fists, double along)
    {
        var (w, h) = Held(q); var o = joints; o[0] = w; float pinched = (float)pinch, with = (float)along;
        for (var f = 1; f < 5; f++)
        {
            var m = f == 1 ? h.AroundZ(Fan[1] + Meet.Side * pinched) : h.AroundZ(Fan[f]); var from = w + h.To(Knuckle[f]); var (mcp, pip) = Easy(f, Math.Min(.95f, (float)q[Curl] + (f == 1 ? 0 : with * (f == 2 ? 1 : f == 3 ? .7f : .5f))));
            if (f == 1) { mcp += (Meet.Mcp - mcp) * pinched; pip += (Meet.Pip - pip) * pinched; } var fist = (float)fists[Math.Min(f - 1, 2)]; if (fist > 0) { mcp += (72 - mcp) * fist; pip += (100 - pip) * fist; }
            var g = Chain(m, from, Bone[f], mcp, pip, pip * .62f); (o[f * 4 + 1], o[f * 4 + 2], o[f * 4 + 3], o[f * 4 + 4]) = (from, g.P2, g.P3, g.Tip);
        }
        var saddle = h.To(ThumbBase); var root = w + h.To(Saddle); var t = new Bend(0, 4, 14, 16);
        t = t.Toward(Meet.T, pinched); if (fists[0] > 0) t = t.Toward(new(20, 15, 40, 50), (float)fists[0]); var th = Chain(saddle.AroundZ(t.Side), root, Bone[0], t.Cmc, t.Mcp, t.Ip); (o[1], o[2], o[3], o[4]) = (root, th.P2, th.P3, th.Tip); return o;
    }

    /// <summary>Every joint by itself, and how far it goes in a healthy hand. Knuckle: bends; middle: the middle joint, the last one follows it as its tendon makes it; side: spreads.</summary>
    public static readonly (string Name, int Low, int High)[] Every = [("forearm sideways", -60, 40), ("forearm up", 18, 75), ("wrist sideways", -28, 19), ("wrist up and down", -74, 66), ("forearm rolls", -5, 85),
        ("index knuckle", -20, 90), ("index middle", 0, 100), ("index side", -15, 15), ("middle knuckle", -20, 90), ("middle middle", 0, 100), ("middle side", -15, 15), ("ring knuckle", -20, 90), ("ring middle", 0, 100), ("ring side", -15, 15),
        ("little knuckle", -20, 90), ("little middle", 0, 100), ("little side", -15, 15), ("thumb across", -20, 45), ("thumb root", -20, 40), ("thumb middle", 0, 55), ("thumb tip", 0, 70)];
    /// <summary>The angles of a hand that lies or is held easy: where every movement starts.</summary>
    public float[] Easily()
    {
        var a = new float[21]; (a[0], a[1], a[2], a[3], a[4]) = ((float)Rest[Sweep], (float)Rest[Lift], (float)Rest[Dev], (float)Rest[Ext], roll); for (var f = 1; f < 5; f++) (a[2 + f * 3], a[3 + f * 3]) = Easy(f, (float)Rest[Curl]); (a[17], a[18], a[19], a[20]) = (0, 4, 14, 16); return a;
    }
    /// <summary>How far from the camera each point of it is, and where the elbow lies in the picture. For drawing.</summary>
    public (float[] Away, PointD Elbow) Depth() => ([.. joints.Select(j => Vector3.Dot(j * scale - eye, ahead))], Eye(default));
    /// <summary>Thumb and index finger where they meet; every other joint stays as it is.</summary>
    public static void Pinch(float[] a) { (a[5], a[6], a[7]) = (Meet.Mcp, Meet.Pip, Meet.Side); (a[17], a[18], a[19], a[20]) = (Meet.T.Side, Meet.T.Cmc, Meet.T.Mcp, Meet.T.Ip); }
    /// <summary>The picture last seen.</summary>
    public PointD[] Last => seen;
    private readonly double[] turned = new double[5];
    /// <summary>The hand with exactly these angles, as the camera sees it. Apart: centimetres between the tips of thumb and index finger.</summary>
    public PointD[] See(float[] a, out float apart)
    {
        (turned[0], turned[1], turned[2], turned[3]) = (a[0], a[1], a[2], a[3]); var (w, h) = Held(turned, a[4]); var o = joints; o[0] = w;
        for (var f = 1; f < 5; f++) { var from = w + h.To(Knuckle[f]); var g = Chain(h.AroundZ(Fan[f] + a[4 + f * 3]), from, Bone[f], a[2 + f * 3], a[3 + f * 3], a[3 + f * 3] * .62f); (o[f * 4 + 1], o[f * 4 + 2], o[f * 4 + 3], o[f * 4 + 4]) = (from, g.P2, g.P3, g.Tip); }
        var root = w + h.To(Saddle); var t = Chain(h.To(ThumbBase).AroundZ(a[17]), root, Bone[0], a[18], a[19], a[20]); (o[1], o[2], o[3], o[4]) = (root, t.P2, t.P3, t.Tip);
        apart = (o[4] - o[8]).Length(); var s = seen; for (var i = 0; i < 21; i++) s[i] = Eye(o[i]); return s;
    }

    /// <summary>How near two bones come to each other.</summary>
    private static float Between(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
    {
        Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2; float a = d1.LengthSquared(), e = d2.LengthSquared(), f = Vector3.Dot(d2, r), c = Vector3.Dot(d1, r), b = Vector3.Dot(d1, d2), den = a * e - b * b, s = den > 1e-6f ? Math.Clamp((b * f - c * e) / den, 0, 1) : 0, t = (b * s + f) / e;
        if (t < 0) { t = 0; s = Math.Clamp(-c / a, 0, 1); } else if (t > 1) { t = 1; s = Math.Clamp((b - c) / a, 0, 1); } return (p1 + d1 * s - p2 - d2 * t).Length();
    }
    /// <summary>
    /// Whether the hand last seen can exist: no finger goes through another one, through the palm or through the thumb. Skin gives way a little, so they
    /// may come nearer than their thickness.
    /// </summary>
    public bool Exists()
    {
        var o = joints; for (var f = 1; f < 4; f++) for (var i = 1; i < 4; i++) for (var k = 1; k < 4; k++) if (Between(o[f * 4 + i], o[f * 4 + i + 1], o[f * 4 + 4 + i], o[f * 4 + 5 + i]) < 1.0f) return false;
        for (var i = 2; i < 4; i++) for (var f = 1; f < 5; f++) { for (var k = 1; k < 4; k++) if (Between(o[i], o[i + 1], o[f * 4 + k], o[f * 4 + k + 1]) < 1.0f) return false; }
        // The bones of the palm run from the wrist to the knuckles. The start of a finger belongs to its own knuckle.
        for (var f = 1; f < 5; f++) { for (var g = 1; g < 5; g++) if (Between(o[f * 4 + 3], o[f * 4 + 4], o[0], o[g * 4 + 1]) < 1.0f) return false; if (Between(o[3], o[4], o[0], o[f * 4 + 1]) < 1.1f) return false; } return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private PointD Eye(Vector3 c) { var d = c * scale - eye; var z = Focal / Math.Max(5, Vector3.Dot(d, ahead)); var x = Vector3.Dot(d, right) * z; return new(640 + (left ? -x : x), 360 - Vector3.Dot(d, up) * z); }
    /// <summary>
    /// What the camera sees of it, in a picture of 1280 by 720. Gap: how far thumb and index finger are really apart, in hand sizes, such that a
    /// camera that looks straight at the hand measures it so. From the side it sees less of it. Below 0: as the joints have it.
    /// </summary>
    public PointD Way { get; private set; }
    public PointD[] See(double[] q, double pinch, double[] fists, double along, double gap = -1)
    {
        var j = Joints(q, pinch, fists, along);
        if (gap >= 0)
        {
            // The line from thumb to finger, also when they touch: a way that only changed at the touch would be a sign no real hand gives.
            var d = j[8] - j[4]; var mid = (j[4] + j[8]) * .5f; if (d.Length() < .01f) d = up; var a = Eye(mid - d / d.Length()); var b = Eye(mid + d / d.Length()); var far = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)); Way = new((b.X - a.X) / Math.Max(far, 1e-3), (b.Y - a.Y) / Math.Max(far, 1e-3));
            var half = d * ((float)gap / shown * (j[9] - j[0]).Length() / 2 / d.Length()); (j[4], j[8]) = (mid - half, mid + half);
        }
        var o = seen; for (var i = 0; i < 21; i++) o[i] = Eye(j[i]); return o;
    }
}
