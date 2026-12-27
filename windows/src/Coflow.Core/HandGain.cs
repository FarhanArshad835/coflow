namespace Coflow.Core;

/// <summary>
/// The pointer speed that learns from its owner, after AutoGain (Lee, Nancel, Kim, Oulasvirta, CHI 2020). Every reach is a
/// few pushes. A push that stops short says the pointer was too slow at that hand speed, one that shoots past says too fast.
/// </summary>
public sealed class HandGain
{
    public const int Bins = 12;
    private const double Width = 0.25, Rate = 0.16, Least = 0.6;
    /// <summary>Slow movements are for small buttons and for the hand's own shaking, so they may only speed up a little.</summary>
    private static double Most(int bin) => bin switch { 0 => 1.3, 1 => 1.5, _ => 1.7 };
    /// <summary>One moment of a reach: hands a second, and where the pointer was.</summary>
    public readonly record struct Moment(double Speed, PointD At);

    private readonly double[] factors = Enumerable.Repeat(1.0, Bins).ToArray();
    /// <summary>People aim the first push a little short on purpose. Learned too.</summary>
    private double first = 0.95;
    /// <summary>Reaches learned from.</summary>
    public int Reaches { get; private set; }

    public IReadOnlyList<double> Factors => factors;
    public const double LevelLow = 0.85, LevelHigh = 1.5;
    /// <summary>The middle of the factors over the speeds that hands really use.</summary>
    public double Level => Math.Exp(factors.Skip(1).Take(8).Average(Math.Log));

    /// <summary>Puts back what was saved. Anything odd is ignored.</summary>
    public void Load(IReadOnlyList<double>? saved)
    {
        if (saved is not { Count: Bins } || saved.Any(f => !double.IsFinite(f))) return;
        for (var i = 0; i < Bins; i++) factors[i] = Math.Clamp(saved[i], Least, Most(i));
    }

    public void Reset() { Array.Fill(factors, 1); first = 0.95; Reaches = 0; }

    public double At(double speed)
    {
        var x = Math.Clamp(speed / Width - 0.5, 0, Bins - 1); var i = Math.Min((int)x, Bins - 2);
        return factors[i] + (factors[i + 1] - factors[i]) * (x - i);
    }

    private static double D(PointD a, PointD b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>One reach that ended in a click on target.</summary>
    public void Learn(IReadOnlyList<Moment> reach, PointD target)
    {
        if (reach.Count < 6) return;
        var v = new double[reach.Count];
        for (var i = 0; i < v.Length; i++) v[i] = (reach[Math.Max(0, i - 1)].Speed + 2 * reach[i].Speed + reach[Math.Min(v.Length - 1, i + 1)].Speed) / 4;
        // Valleys between pushes: clearly slower than the push before and the push after.
        var cuts = new List<int>(); double peak = 0, valley = double.PositiveInfinity; var deepest = 0;
        for (var i = 0; i < v.Length; i++)
        {
            if (v[i] < valley) { valley = v[i]; deepest = i; }
            if (peak > 0.12 && valley < 0.55 * peak && v[i] > valley + Math.Max(0.06, 0.4 * valley)) { cuts.Add(deepest); peak = v[i]; valley = v[i]; deepest = i; }
            else if (v[i] > peak) { peak = v[i]; valley = v[i]; deepest = i; }
        }
        cuts.Add(v.Length - 1);
        var pushes = new List<(int From, int To, double Peak)>(); var from = 0;
        foreach (var c in cuts) { if (c - from >= 2) pushes.Add((from, c, v[from..(c + 1)].Max())); from = c; }
        if (pushes.Count == 0) return;
        // What came before the big push was not part of this reach.
        var big = pushes.FindIndex(q => q.Peak >= pushes.Max(z => z.Peak)); pushes.RemoveRange(0, big);
        var done = new bool[Bins]; var learned = false;
        for (var k = pushes.Count - 1; k >= 0; k--)
        {
            var (a, b, _) = pushes[k]; PointD s = reach[a].At, e = reach[b].At; var far = D(s, target);
            if (far < 30 || D(s, e) < 4) continue;
            var along = ((e.X - s.X) * (target.X - s.X) + (e.Y - s.Y) * (target.Y - s.Y)) / far;
            // Not meant for this target: another direction. Far past it still counts, or a pointer that starts much too fast could never learn.
            if (along < 0.7 * D(s, e) || along > 5 * far) continue;
            var aim = k == 0 ? first * far : far;
            // Stopped before halfway: the owner changed their mind, which says nothing about speed.
            if (along < 0.35 * far) continue;
            var error = Math.Clamp((aim - along) / far, -0.5, 0.5);
            if (k == 0) first = Math.Clamp(first + 0.04 * (Math.Min(1, along / far) - first), 0.8, 1);
            var share = new double[Bins]; double all = 0;
            for (var i = a + 1; i <= b; i++) { var d = D(reach[i].At, reach[i - 1].At); share[Math.Clamp((int)(reach[i].Speed / Width), 0, Bins - 1)] += d; all += d; }
            if (all < 1) continue;
            for (var i = 0; i < Bins; i++)
            {
                if (done[i] || share[i] < 0.08 * all) continue;
                factors[i] = Math.Clamp(factors[i] * (1 + Rate * error * Math.Min(1, 0.5 + share[i] / all)), Least, Most(i)); done[i] = learned = true;
            }
        }
        if (!learned) return;
        Reaches++;
        // People get used to any pointer and push just as far as it needs. So their pushes tell the shape of the curve, and not
        // how much they want to move: that is their own choice, and learning may not take it away.
        var level = Level;
        if (level is < LevelLow or > LevelHigh) { var back = Math.Clamp(level, LevelLow, LevelHigh) / level; for (var i = 0; i < Bins; i++) factors[i] = Math.Clamp(factors[i] * back, Least, Most(i)); }
        // Neighbours stay close, so the pointer never lurches where two speeds meet.
        for (var i = 1; i < Bins; i++) factors[i] = Math.Clamp(factors[i], factors[i - 1] * 0.7, Math.Min(Most(i), factors[i - 1] * 1.45));
    }
}

/// <summary>A click just beside a button means the button.</summary>
public static class ClickHelp
{
    /// <summary>The nearest target's nearest inner point, when the click misses every target by at most reach. Null: leave the click where it is.</summary>
    public static PointD? Choose(PointD at, IReadOnlyList<RectD> targets, double reach)
    {
        PointD? best = null; double least = reach, second = double.PositiveInfinity;
        foreach (var t in targets)
        {
            if (t.Width < 4 || t.Height < 4) continue;
            if (t.Contains(at)) return null;
            double x = Math.Clamp(at.X, t.MinX, t.MaxX), y = Math.Clamp(at.Y, t.MinY, t.MaxY), d = Math.Sqrt((x - at.X) * (x - at.X) + (y - at.Y) * (y - at.Y));
            if (d > least) { second = Math.Min(second, d); continue; }
            if (best is not null) second = Math.Min(second, least);
            least = d;
            // Well inside, also for round buttons whose corners are empty.
            double ix = Math.Min(t.Width * 0.3, 8), iy = Math.Min(t.Height * 0.3, 8);
            best = new(Math.Clamp(at.X, t.MinX + ix, t.MaxX - ix), Math.Clamp(at.Y, t.MinY + iy, t.MaxY - iy));
        }
        // Halfway between two buttons nobody can know which one was meant.
        return best is not null && second - least < 3 ? null : best;
    }
}
