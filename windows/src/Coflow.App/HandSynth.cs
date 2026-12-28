namespace Coflow.App;

/// <summary>
/// Makes the hand mouse's sounds from numbers, so there are no files and nobody else's recordings. Each is a small struck
/// object (a few ringing tones that fade at their own pace), a soft touch in front, and a little room behind it.
/// </summary>
internal static class HandSynth
{
    public const int Rate = 48000;
    /// <summary>Left and right, one after the other.</summary>
    public sealed record Set(float[][] Pinch, float[] Hold, float[] Menu, float[] Lift, float[] Drop);

    /// <summary>Body: the main tone. Ring: how long it sings. Air: how much of the touch. Tones: which overtones, and how loud.</summary>
    private sealed record Style(double Body, double Ring, double Air, double Low, double Room, (double Ratio, double Loud, double Fade)[] Tones);

    public static readonly string[] Names = ["Glass", "Soft", "Wood"];
    private static readonly Style[] Styles =
    [
        new(880, 0.075, 0.10, 0.45, 0.30, [(1, 0.5, 1), (2.76, 0.22, 0.6), (5.4, 0.09, 0.35), (1.005, 0.3, 1.1)]),
        new(392, 0.060, 0.06, 0.75, 0.22, [(1, 0.8, 1), (2, 0.16, 0.6), (3.01, 0.05, 0.4)]),
        new(610, 0.028, 0.16, 0.65, 0.14, [(1, 0.7, 1), (2.57, 0.32, 0.6), (4.9, 0.14, 0.4)]),
    ];

    public static Set Make(string? name)
    {
        var s = Styles[Math.Max(0, Array.IndexOf(Names, name))];
        // The same sound again and again tires the ear, so every pinch is a slightly different one.
        var pinch = new[] { 1.0, 1.018, 0.985, 1.008, 0.992 }.Select((p, i) => Finish(Strike(s, p, 0.9, i + 1), s.Room, 0.30)).ToArray();
        return new(pinch, Finish(Rise(s), s.Room, 0.20), Finish(Bloom(s), s.Room * 1.5, 0.34), Finish(Slide(s, 1, 1.5), s.Room, 0.22), Finish(Slide(s, 1.33, 0.89), s.Room, 0.24));
    }

    private static double Note(double t, double hz) => Math.Sin(2 * Math.PI * hz * t);

    private static double[] Strike(Style s, double pitch, double loud, int seed, double seconds = 0.35)
    {
        var x = new double[(int)(seconds * Rate)]; var r = new Random(seed); double soft = 0;
        for (var i = 0; i < x.Length; i++)
        {
            double t = (double)i / Rate, v = 0, rise = 1 - Math.Exp(-t / 0.0012);
            foreach (var (ratio, l, fade) in s.Tones) v += l * Math.Exp(-t / (s.Ring * fade)) * Note(t, s.Body * ratio * pitch);
            // A fingertip: a low bump that drops in pitch, and a breath of noise.
            v += s.Low * Math.Exp(-t / 0.022) * Math.Sin(2 * Math.PI * (95 * t + 1.1 * (1 - Math.Exp(-t / 0.012))) * pitch);
            soft += 0.35 * ((r.NextDouble() * 2 - 1) - soft);
            v += s.Air * 3 * soft * Math.Exp(-t / 0.006);
            x[i] = loud * rise * v;
        }
        return x;
    }

    /// <summary>Half a second that climbs and never arrives: something is about to happen. The bloom is its answer.</summary>
    private static double[] Rise(Style s)
    {
        const double Long = 0.52; var x = new double[(int)(0.6 * Rate)]; double a = 0, b = 0, c = 0; var root = s.Body / 2;
        for (var i = 0; i < x.Length; i++)
        {
            double t = (double)i / Rate, u = Math.Min(1, t / Long), climb = Math.Pow(2, 7.0 / 12 * u * u);
            a += root * climb / Rate; b += root * 1.5 * climb / Rate; c += root * 3.01 * climb / Rate;
            var swell = Math.Pow(u, 1.4) * (t > Long ? Math.Exp(-(t - Long) / 0.02) : 1);
            // Flutters faster toward the end, like something filling up.
            var flutter = 1 - 0.25 * (0.5 + 0.5 * Math.Cos(2 * Math.PI * (6 * t + 14 * t * t)));
            x[i] = swell * flutter * (0.6 * Math.Sin(2 * Math.PI * a) + 0.35 * Math.Sin(2 * Math.PI * b) + 0.10 * u * Math.Sin(2 * Math.PI * c));
        }
        return x;
    }

    /// <summary>The held pinch opens into a chord.</summary>
    private static double[] Bloom(Style s)
    {
        var x = new double[(int)(0.7 * Rate)]; var k = 0;
        foreach (var (step, at, loud) in new[] { (7.0, 0.0, 0.8), (12.0, 0.035, 0.6), (16.0, 0.07, 0.5) })
        {
            var one = Strike(s with { Ring = s.Ring * 1.9, Low = k == 0 ? s.Low : 0, Air = s.Air * 0.4 }, Math.Pow(2, step / 12) / 1.5, loud, 20 + k++, 0.55);
            var from = (int)(at * Rate); for (var i = 0; i < one.Length && from + i < x.Length; i++) x[from + i] += one[i];
        }
        return x;
    }

    /// <summary>Picking up slides upward, putting down slides downward and lands.</summary>
    private static double[] Slide(Style s, double from, double to)
    {
        var x = new double[(int)(0.3 * Rate)]; double turn = 0;
        for (var i = 0; i < x.Length; i++)
        {
            double t = (double)i / Rate, u = 1 - Math.Exp(-t / 0.03); turn += s.Body * 0.75 * (from + (to - from) * u) / Rate;
            x[i] = (1 - Math.Exp(-t / 0.004)) * Math.Exp(-t / 0.055) * (Math.Sin(2 * Math.PI * turn) + 0.2 * Math.Sin(4 * Math.PI * turn)) + (to < from ? 0.6 * s.Low * Math.Exp(-t / 0.03) * Note(t, 90) : 0);
        }
        return x;
    }

    /// <summary>Adds a small room, a little different for each ear, and brings the sound to its loudness.</summary>
    private static float[] Finish(double[] dry, double room, double loud)
    {
        var n = dry.Length + (int)(0.22 * Rate); var ears = new double[2][];
        for (var e = 0; e < 2; e++)
        {
            var wet = new double[n];
            foreach (var (ms, back) in e == 0 ? new[] { (23.1, 0.52), (29.7, 0.49), (37.3, 0.45) } : [(24.7, 0.52), (31.1, 0.49), (35.9, 0.45)])
            {
                var d = (int)(ms / 1000 * Rate); var line = new double[n]; double dull = 0;
                for (var i = 0; i < n; i++) { var old = i >= d ? line[i - d] : 0; dull += 0.45 * (old - dull); line[i] = (i < dry.Length ? dry[i] : 0) + back * dull; if (i >= d) wet[i] += old / 3; }
            }
            for (var i = 0; i < n; i++) wet[i] = (i < dry.Length ? dry[i] : 0) + room * wet[i];
            ears[e] = wet;
        }
        var peak = Math.Max(1e-9, ears.Max(w => w.Max(Math.Abs))); var tail = (int)(0.03 * Rate); var both = new float[n * 2];
        for (var i = 0; i < n; i++) { var end = Math.Min(1, (double)(n - 1 - i) / tail); both[2 * i] = (float)(ears[0][i] / peak * loud * end); both[2 * i + 1] = (float)(ears[1][i] / peak * loud * end); }
        return both;
    }
}
