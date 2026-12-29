using System.Text.Json;

namespace Coflow.Core;

/// <summary>
/// A small network that watches the 21 points over time and says for every picture how likely the hand is open, pinched, or folded
/// (a fist or another sign). It only looks back, so it adds no delay. Learned from simulated hands with the hand finder's own errors on top.
/// </summary>
public sealed class HandSense
{
    private readonly int inputs, hidden; private readonly float[] mean, scale, a, ab, ih, hh, bih, bhh, o, ob;
    private readonly float[] x, z, r, u, n, state; private readonly HandLook look = new();

    public double Open { get; private set; } = 1;
    public double Pinched { get; private set; }
    public double Folded { get; private set; }

    public HandSense(string json)
    {
        using var d = JsonDocument.Parse(json); var e = d.RootElement; float[] Read(JsonElement v) => v.EnumerateArray().Select(q => q.GetSingle()).ToArray(); var w = e.GetProperty("w"); float[] W(string name) => Read(w.GetProperty(name));
        (inputs, hidden, mean, scale) = (e.GetProperty("inputs").GetInt32(), e.GetProperty("hidden").GetInt32(), Read(e.GetProperty("mean")), Read(e.GetProperty("scale")));
        (a, ab, ih, hh, bih, bhh, o, ob) = (W("a.weight"), W("a.bias"), W("g.weight_ih_l0"), W("g.weight_hh_l0"), W("g.bias_ih_l0"), W("g.bias_hh_l0"), W("o.weight"), W("o.bias"));
        if (a.Length != inputs * hidden || ih.Length != 3 * hidden * hidden || o.Length != 3 * hidden || inputs != HandLook.Count) throw new System.IO.InvalidDataException("The hand network does not fit this version.");
        (x, z, r, u, n, state) = (new float[inputs], new float[hidden], new float[hidden], new float[hidden], new float[hidden], new float[hidden]);
    }

    /// <summary>The same network for another hand: what it learned is shared, what it remembers is its own.</summary>
    public HandSense(HandSense o)
    {
        (inputs, hidden, mean, scale, a, ab, ih, hh, bih, bhh, this.o, ob) = (o.inputs, o.hidden, o.mean, o.scale, o.a, o.ab, o.ih, o.hh, o.bih, o.bhh, o.o, o.ob);
        (x, z, r, u, n, state) = (new float[inputs], new float[hidden], new float[hidden], new float[hidden], new float[hidden], new float[hidden]);
    }

    /// <summary>Another hand, or none for a while.</summary>
    public void Reset() { Array.Clear(state); look.Reset(); (Open, Pinched, Folded) = (1, 0, 0); }

    /// <summary>One picture. Null: the hand was not found in it, so it is where it was. Seconds: since the picture before.</summary>
    public void Next(PointD[]? p, double seconds)
    {
        if (!look.Next(p, seconds)) return; var kept = look.Seen;
        for (var i = 0; i < inputs; i++) x[i] = (kept[i] - mean[i]) / scale[i];
        for (var h = 0; h < hidden; h++) z[h] = MathF.Tanh(ab[h] + Dot(a, h * inputs, x));
        static float S(float v) => 1 / (1 + MathF.Exp(-v));
        // One step of a gated recurrent unit, with the weights laid out as PyTorch keeps them: reset, update, new.
        for (var h = 0; h < hidden; h++)
        {
            float vr = bih[h] + bhh[h], vu = bih[hidden + h] + bhh[hidden + h];
            vr += Dot(ih, h * hidden, z) + Dot(hh, h * hidden, state); vu += Dot(ih, (hidden + h) * hidden, z) + Dot(hh, (hidden + h) * hidden, state);
            r[h] = S(vr); u[h] = S(vu);
        }
        for (var h = 0; h < hidden; h++)
        {
            float vi = bih[2 * hidden + h], vh = bhh[2 * hidden + h];
            vi += Dot(ih, (2 * hidden + h) * hidden, z); vh += Dot(hh, (2 * hidden + h) * hidden, state);
            n[h] = MathF.Tanh(vi + r[h] * vh);
        }
        for (var h = 0; h < hidden; h++) state[h] = (1 - u[h]) * n[h] + u[h] * state[h];
        Span<double> q = stackalloc double[3]; double most = double.NegativeInfinity, sum = 0;
        for (var k = 0; k < 3; k++) { double v = ob[k] + Dot(o, k * hidden, state); q[k] = v; most = Math.Max(most, v); }
        for (var k = 0; k < 3; k++) sum += q[k] = Math.Exp(q[k] - most);
        (Open, Pinched, Folded) = (q[0] / sum, q[1] / sum, q[2] / sum);
    }

    private static float Dot(float[] m, int from, float[] v)
    {
        var sum = System.Numerics.Vector<float>.Zero; int i = 0, w = System.Numerics.Vector<float>.Count; for (; i <= v.Length - w; i += w) sum += new System.Numerics.Vector<float>(m, from + i) * new System.Numerics.Vector<float>(v, i);
        var all = System.Numerics.Vector.Sum(sum); for (; i < v.Length; i++) all += m[from + i] * v[i]; return all;
    }
}

/// <summary>What the network is shown of a hand: where its points lie, seen from the hand itself, so that size, place and turning of the picture do not matter.</summary>
public sealed class HandLook
{
    private static readonly int[] Kept = [0, 1, 2, 3, 4, 5, 6, 7, 8, 12, 16, 20];
    public const int Count = 35; public float[] Seen { get; } = new float[Count]; private PointD palm; private bool seen;
    public void Reset() => seen = false;

    /// <summary>One picture. False: there was no hand yet.</summary>
    public bool Next(PointD[]? p, double seconds)
    {
        if (p is null) { if (!seen) return false; Seen[Count - 2] = 0; Seen[Count - 1] = (float)Math.Min(0.3, seconds) * 30; return true; }
        double D(int i, int j) => Math.Sqrt((p[i].X - p[j].X) * (p[i].X - p[j].X) + (p[i].Y - p[j].Y) * (p[i].Y - p[j].Y));
        double along = D(0, 9), across = 1.6 * D(5, 17), s = Math.Max(Math.Max(along, across), 1), l = Math.Max(along, 1e-3), ux = (p[9].X - p[0].X) / l, uy = (p[9].Y - p[0].Y) / l;
        double X(int i) => ((p[i].X - p[9].X) * ux + (p[i].Y - p[9].Y) * uy) / s; double Y(int i) => ((p[i].X - p[9].X) * -uy + (p[i].Y - p[9].Y) * ux) / s;
        var side = Y(17) - Y(5) < 0 ? -1 : 1; for (var k = 0; k < Kept.Length; k++) { Seen[k] = (float)X(Kept[k]); Seen[Kept.Length + k] = (float)(Y(Kept[k]) * side); }
        var at = 2 * Kept.Length; void Add(double v) => Seen[at++] = (float)(v / s); Add(D(4, 8)); Add(D(4, 12)); Add(D(3, 7)); Add(D(12, 9)); Add(D(16, 13)); Add(D(20, 17)); Add(D(8, 5)); Add(along); Add(across);
        PointD c = new((p[0].X + p[5].X + p[9].X + p[13].X + p[17].X) / 5, (p[0].Y + p[5].Y + p[9].Y + p[13].Y + p[17].Y) / 5);
        Seen[Count - 2] = seen ? (float)(Math.Sqrt((c.X - palm.X) * (c.X - palm.X) + (c.Y - palm.Y) * (c.Y - palm.Y)) / s) : 0; Seen[Count - 1] = (float)Math.Min(0.3, seconds) * 30; palm = c; seen = true; return true;
    }
}
