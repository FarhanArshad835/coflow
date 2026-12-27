using Coflow.Core;

namespace Coflow.App;

/// <summary>
/// Where the owner's head points. The head test taught how a turn of the head moves across the desktop; but sitting 5 cm to the
/// side shifts everything by 900 px. So every click sets it right again: people look where they click, and from there only the
/// turn counts. Before the first click it says nothing. Used from the camera's thread only.
/// </summary>
internal sealed class HeadAim : IDisposable
{
    private const int Values = HeadFit.Count + 2;
    private readonly HeadModel model = new();
    private readonly List<(double Time, double[] F)> last = new();
    private readonly HeadFit? fit; private PointD? off; private int odd;

    public static (double[], PointD)? Back(double[]? v) => v is { Length: Values } && v.All(double.IsFinite) ? (v[..HeadFit.Count], new PointD(v[^2], v[^1])) : null;

    public HeadAim(IEnumerable<double[]> dots) => fit = HeadFit.Learn(dots.Select(Back).Where(b => b is not null).Select(b => b!.Value).ToList());

    public bool Ready => fit is not null;

    /// <summary>Says where the head points once it is steady. Every picture counts: the owner's hand often starts while the head still turns.</summary>
    public PointD? See(CameraPicture p, PointD[] hand)
    {
        last.RemoveAll(q => p.Time - q.Time > 0.45);
        if (model.Find(p) is not { } f || Covered(f, hand) || HeadFit.Features(f, p.Width, p.Height) is not { } x) return null;
        last.Add((p.Time, x));
        var recent = last.Where(q => p.Time - q.Time <= 0.14).ToList();
        if (fit is null || off is not { } o || recent.Count < 3) return null;
        // Still turning: any place now would be somewhere on the way.
        PointD a = fit.At(recent[^1].F), b = fit.At(recent[^2].F); if (Math.Abs(a.X - b.X) > 300 || Math.Abs(a.Y - b.Y) > 255) return null;
        var at = fit.At(Middle(recent.Select(q => q.F).ToList())); return new(at.X + o.X, at.Y + o.Y);
    }

    /// <summary>A hand in front of the face: the model would guess what is behind it.</summary>
    internal static bool Covered(PointD[] face, PointD[] hand)
    {
        double wide = face.Max(q => q.X) - face.Min(q => q.X), x0 = hand.Min(q => q.X) - 0.3 * wide, x1 = hand.Max(q => q.X) + 0.3 * wide, y0 = hand.Min(q => q.Y) - 0.3 * wide, y1 = hand.Max(q => q.Y) + 0.3 * wide;
        return face.Any(q => q.X > x0 && q.X < x1 && q.Y > y0 && q.Y < y1);
    }

    private static double[] Middle(IReadOnlyList<double[]> f) => Enumerable.Range(0, HeadFit.Count).Select(i => f.Select(q => q[i]).Order().ElementAt(f.Count / 2)).ToArray();

    /// <summary>The owner clicked here, so this is where they looked.</summary>
    public void Clicking(PointD at)
    {
        if (fit is null || last.Count < 4) return;
        var guess = fit.At(Middle(last.Select(q => q.F).ToList())); PointD now = new(at.X - guess.X, at.Y - guess.Y);
        // One click far off the rest: they looked elsewhere. Two in a row: they sit differently now.
        if (off is { } was && Math.Abs(now.X - was.X) + Math.Abs(now.Y - was.Y) > 800 && ++odd < 2) return;
        off = off is { } o && odd == 0 ? new((o.X + now.X) / 2, (o.Y + now.Y) / 2) : now; odd = 0;
    }

    public void Dispose() => model.Dispose();
}
