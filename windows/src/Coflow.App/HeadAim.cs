using Coflow.Core;

namespace Coflow.App;

/// <summary>
/// Where the owner's head points, from what they showed in the head test and from their own clicks since: people look where
/// they click, so it follows them when they sit differently. Used from the camera's thread only.
/// </summary>
internal sealed class HeadAim : IDisposable
{
    private const int Clicks = 60, Values = HeadFit.Count + 2;
    private readonly HeadModel model = new();
    private readonly List<(double[] F, PointD At)> shown = new(), clicked = new();
    private readonly List<(double Time, double[] F)> last = new();
    private HeadFit? fit; private int since;

    /// <summary>Dots and clicks as plain numbers, to save and put back.</summary>
    public double[][] Shown => shown.Select(Flat).ToArray();
    public double[][] Clicked => clicked.Select(Flat).ToArray();
    private static double[] Flat((double[] F, PointD At) s) => [.. s.F, s.At.X, s.At.Y];
    public static (double[], PointD)? Back(double[]? v) => v is { Length: Values } && v.All(double.IsFinite) ? (v[..HeadFit.Count], new PointD(v[^2], v[^1])) : null;

    public HeadAim(IEnumerable<double[]> dots, IEnumerable<double[]>? clicks)
    {
        foreach (var d in dots) if (Back(d) is { } s) shown.Add(s);
        foreach (var d in clicks ?? []) if (Back(d) is { } s) clicked.Add(s);
        Learn();
    }

    public bool Ready => fit is not null;
    private void Learn() => fit = HeadFit.Learn([.. shown, .. clicked]) ?? HeadFit.Learn(shown);

    /// <summary>Says where the head points once it is steady. Every picture counts: the owner's hand often starts while the head still turns.</summary>
    public PointD? See(CameraPicture p)
    {
        if (model.Find(p) is { } f && HeadFit.Features(f, p.Width, p.Height) is { } x) last.Add((p.Time, x));
        last.RemoveAll(q => p.Time - q.Time > 0.45);
        var recent = last.Where(q => p.Time - q.Time <= 0.14).ToList();
        if (fit is null || recent.Count < 3) return null;
        var spots = recent.Select(q => fit.At(q.F)).ToList(); var at = Middle(recent.Select(q => q.F).ToList());
        // Still turning: any place now would be somewhere on the way.
        var newest = spots.TakeLast(2).ToList(); if (Math.Abs(newest[0].X - newest[1].X) > 300 || Math.Abs(newest[0].Y - newest[1].Y) > 255) return null;
        return fit.At(at);
    }

    private static double[] Middle(IReadOnlyList<double[]> f) => Enumerable.Range(0, HeadFit.Count).Select(i => f.Select(q => q[i]).Order().ElementAt(f.Count / 2)).ToArray();

    /// <summary>The owner clicked here, so this is where they looked.</summary>
    public void Clicking(PointD at)
    {
        if (fit is null || last.Count < 4) return;
        var f = Middle(last.Select(q => q.F).ToList()); var guess = fit.At(f);
        // Clicked while looking elsewhere: that would teach something false.
        if (Math.Abs(guess.X - at.X) > 700 || Math.Abs(guess.Y - at.Y) > 600) return;
        clicked.Add((f, at)); if (clicked.Count > Clicks) clicked.RemoveAt(0);
        if (++since >= 5) { since = 0; Learn(); }
    }

    public void Dispose() => model.Dispose();
}
