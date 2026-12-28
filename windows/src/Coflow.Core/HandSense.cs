using System.Text.Json;

namespace Coflow.Core;

/// <summary>
/// A small network that watches the 21 points over time and says for every picture how likely the hand is open, pinched, or folded
/// (a fist or another sign). It only looks back, so it adds no delay. Learned from simulated hands with the hand finder's own errors on top.
/// </summary>
public sealed class HandSense
{
    private readonly int inputs, hidden; private readonly float[] mean, scale, a, ab, ih, hh, bih, bhh, o, ob;
    private readonly float[] x, z, r, u, n, state; private PointD palm; private bool seen; private readonly float[] kept;

    public double Open { get; private set; } = 1;
    public double Pinched { get; private set; }
    public double Folded { get; private set; }

    public HandSense(string json)
    {
        using var d = JsonDocument.Parse(json); var e = d.RootElement; float[] Read(JsonElement v) => v.EnumerateArray().Select(q => q.GetSingle()).ToArray(); var w = e.GetProperty("w"); float[] W(string name) => Read(w.GetProperty(name));
        (inputs, hidden, mean, scale) = (e.GetProperty("inputs").GetInt32(), e.GetProperty("hidden").GetInt32(), Read(e.GetProperty("mean")), Read(e.GetProperty("scale")));
        (a, ab, ih, hh, bih, bhh, o, ob) = (W("a.weight"), W("a.bias"), W("g.weight_ih_l0"), W("g.weight_hh_l0"), W("g.bias_ih_l0"), W("g.bias_hh_l0"), W("o.weight"), W("o.bias"));
        if (a.Length != inputs * hidden || ih.Length != 3 * hidden * hidden || o.Length != 3 * hidden || inputs != Count) throw new System.IO.InvalidDataException("The hand network does not fit this version.");
        (x, z, r, u, n, state, kept) = (new float[inputs], new float[hidden], new float[hidden], new float[hidden], new float[hidden], new float[hidden], new float[inputs]);
    }

    /// <summary>Another hand, or none for a while.</summary>
    public void Reset() { Array.Clear(state); seen = false; (Open, Pinched, Folded) = (1, 0, 0); }

    private static readonly int[] Kept = [0, 1, 2, 3, 4, 5, 6, 7, 8, 12, 16, 20];
    private const int Count = 34;

    /// <summary>One picture. Null: the hand was not found in it, so it is where it was.</summary>
    public void Next(IReadOnlyList<PointD>? p)
    {
        if (p is null) { if (!seen) return; kept[Count - 1] = 0; }
        else
        {
            double D(int i, int j) => Math.Sqrt((p[i].X - p[j].X) * (p[i].X - p[j].X) + (p[i].Y - p[j].Y) * (p[i].Y - p[j].Y));
            double along = D(0, 9), across = 1.6 * D(5, 17), s = Math.Max(Math.Max(along, across), 1), l = Math.Max(along, 1e-3), ux = (p[9].X - p[0].X) / l, uy = (p[9].Y - p[0].Y) / l;
            double X(int i) => ((p[i].X - p[9].X) * ux + (p[i].Y - p[9].Y) * uy) / s; double Y(int i) => ((p[i].X - p[9].X) * -uy + (p[i].Y - p[9].Y) * ux) / s;
            var side = Math.Sign(Y(17) - Y(5) + 1e-6); if (side == 0) side = 1;
            for (var k = 0; k < Kept.Length; k++) { kept[k] = (float)X(Kept[k]); kept[Kept.Length + k] = (float)(Y(Kept[k]) * side); }
            var i0 = 2 * Kept.Length; foreach (var v in new[] { D(4, 8), D(4, 12), D(3, 7), D(12, 9), D(16, 13), D(20, 17), D(8, 5), along, across }) kept[i0++] = (float)(v / s);
            PointD c = new((p[0].X + p[5].X + p[9].X + p[13].X + p[17].X) / 5, (p[0].Y + p[5].Y + p[9].Y + p[13].Y + p[17].Y) / 5);
            kept[Count - 1] = seen ? (float)(Math.Sqrt((c.X - palm.X) * (c.X - palm.X) + (c.Y - palm.Y) * (c.Y - palm.Y)) / s) : 0; palm = c; seen = true;
        }
        for (var i = 0; i < inputs; i++) x[i] = (kept[i] - mean[i]) / scale[i];
        for (var h = 0; h < hidden; h++) { var v = ab[h]; for (var i = 0; i < inputs; i++) v += a[h * inputs + i] * x[i]; z[h] = MathF.Tanh(v); }
        static float S(float v) => 1 / (1 + MathF.Exp(-v));
        // One step of a gated recurrent unit, with the weights laid out as PyTorch keeps them: reset, update, new.
        for (var h = 0; h < hidden; h++)
        {
            float vr = bih[h] + bhh[h], vu = bih[hidden + h] + bhh[hidden + h];
            for (var i = 0; i < hidden; i++) { vr += ih[h * hidden + i] * z[i] + hh[h * hidden + i] * state[i]; vu += ih[(hidden + h) * hidden + i] * z[i] + hh[(hidden + h) * hidden + i] * state[i]; }
            r[h] = S(vr); u[h] = S(vu);
        }
        for (var h = 0; h < hidden; h++)
        {
            float vi = bih[2 * hidden + h], vh = bhh[2 * hidden + h];
            for (var i = 0; i < hidden; i++) { vi += ih[(2 * hidden + h) * hidden + i] * z[i]; vh += hh[(2 * hidden + h) * hidden + i] * state[i]; }
            n[h] = MathF.Tanh(vi + r[h] * vh);
        }
        for (var h = 0; h < hidden; h++) state[h] = (1 - u[h]) * n[h] + u[h] * state[h];
        Span<double> q = stackalloc double[3]; double most = double.NegativeInfinity, sum = 0;
        for (var k = 0; k < 3; k++) { double v = ob[k]; for (var h = 0; h < hidden; h++) v += o[k * hidden + h] * state[h]; q[k] = v; most = Math.Max(most, v); }
        for (var k = 0; k < 3; k++) sum += q[k] = Math.Exp(q[k] - most);
        (Open, Pinched, Folded) = (q[0] / sum, q[1] / sum, q[2] / sum);
    }
}
