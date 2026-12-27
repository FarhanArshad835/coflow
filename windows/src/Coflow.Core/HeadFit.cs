namespace Coflow.Core;

/// <summary>
/// Turns five points of a face (eyes, nose, corners of the mouth) into a place on the desktop. Learned from dots the owner
/// looked at. Kept as plain numbers. Rough by nature: it brings the pointer near, and the hand does the rest.
/// </summary>
public sealed class HeadFit
{
    public const int Count = 8;
    /// <summary>The smallest change that counts for each measurement. Without it, a head that hardly moved while learning would make its tiny movements look important.</summary>
    private static readonly double[] Least = [0.03, 0.03, 0.03, 0.04, 0.03, 0.03, 0.012, 0.04];

    private readonly double[] mean, scale, x, y;
    private HeadFit(double[] mean, double[] scale, double[] x, double[] y) => (this.mean, this.scale, this.x, this.y) = (mean, scale, x, y);

    /// <summary>Null when the points make no face.</summary>
    public static double[]? Features(IReadOnlyList<PointD> f, double width, double height)
    {
        if (f.Count != 5) return null;
        PointD a = f[0], b = f[1], n = f[2], c = f[3], d = f[4]; PointD eye = new((a.X + b.X) / 2, (a.Y + b.Y) / 2), mouth = new((c.X + d.X) / 2, (c.Y + d.Y) / 2);
        double ex = b.X - a.X, ey = b.Y - a.Y, across = Math.Sqrt(ex * ex + ey * ey), down = Math.Sqrt((mouth.X - eye.X) * (mouth.X - eye.X) + (mouth.Y - eye.Y) * (mouth.Y - eye.Y));
        if (across < 8 || down < 8) return null;
        // Along the face's own axes, so tilting the head changes little.
        double ux = ex / across, uy = ey / across, size = Math.Sqrt(across * down);
        double Side(PointD p, PointD o) => ((p.X - o.X) * ux + (p.Y - o.Y) * uy) / size; double Low(PointD p, PointD o) => (-(p.X - o.X) * uy + (p.Y - o.Y) * ux) / size;
        return [Side(n, eye), Low(n, eye), Side(n, mouth), across / down, eye.X / width, eye.Y / height, size / width, Math.Atan2(ey, ex)];
    }

    /// <summary>One entry for each dot looked at. Null with too few.</summary>
    public static HeadFit? Learn(IReadOnlyList<(double[] Features, PointD At)> seen, double hold = 0.6)
    {
        if (seen.Count < 8 || seen.Any(s => s.Features.Length != Count)) return null;
        var mean = new double[Count]; var scale = new double[Count];
        for (var i = 0; i < Count; i++) { mean[i] = seen.Average(s => s.Features[i]); scale[i] = Math.Max(Least[i], Math.Sqrt(seen.Average(s => Math.Pow(s.Features[i] - mean[i], 2)))); }
        var rows = seen.Select(s => Row(s.Features, mean, scale)).ToArray();
        return new(mean, scale, Ridge(rows, seen.Select(s => s.At.X).ToArray(), hold), Ridge(rows, seen.Select(s => s.At.Y).ToArray(), hold));
    }

    public PointD At(double[] f) { var r = Row(f, mean, scale); double px = 0, py = 0; for (var i = 0; i < r.Length; i++) { px += x[i] * r[i]; py += y[i] * r[i]; } return new(px, py); }

    /// <summary>How far each dot was missed by a fit that had not seen it.</summary>
    public static IReadOnlyList<PointD> Misses(IReadOnlyList<(double[] Features, PointD At)> seen) =>
        seen.Select((s, i) => Learn(seen.Where((_, k) => k != i).ToList())?.At(s.Features) is { } p ? new PointD(p.X - s.At.X, p.Y - s.At.Y) : new PointD(double.NaN, double.NaN)).ToList();

    // The nose's place is not quite even across wide angles, so its square helps for a second monitor.
    private static double[] Row(double[] f, double[] mean, double[] scale)
    {
        var z = f.Select((v, i) => Math.Clamp((v - mean[i]) / scale[i], -4, 4)).ToArray(); return [1, .. z, z[0] * z[0] - 1, z[0] * z[1]];
    }

    private static double[] Ridge(double[][] rows, double[] to, double hold)
    {
        var n = rows[0].Length; var a = new double[n, n + 1];
        foreach (var (r, t) in rows.Zip(to)) for (var i = 0; i < n; i++) { for (var j = 0; j < n; j++) a[i, j] += r[i] * r[j]; a[i, n] += r[i] * t; }
        for (var i = 1; i < n; i++) a[i, i] += hold;
        for (var i = 0; i < n; i++)
        {
            var best = i; for (var k = i + 1; k < n; k++) if (Math.Abs(a[k, i]) > Math.Abs(a[best, i])) best = k;
            if (best != i) for (var j = 0; j <= n; j++) (a[i, j], a[best, j]) = (a[best, j], a[i, j]);
            var d = Math.Abs(a[i, i]) < 1e-12 ? 1e-12 : a[i, i];
            for (var k = 0; k < n; k++) { if (k == i) continue; var m = a[k, i] / d; for (var j = i; j <= n; j++) a[k, j] -= m * a[i, j]; }
        }
        return Enumerable.Range(0, n).Select(i => a[i, n] / (Math.Abs(a[i, i]) < 1e-12 ? 1e-12 : a[i, i])).ToArray();
    }
}
