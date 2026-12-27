namespace Coflow.Core.Tests;

public class HeadFitTests(Xunit.Abstractions.ITestOutputHelper log)
{
    /// <summary>A head 60 cm from the screen that turns part of the way to what it looks at, drawn as five points.</summary>
    private static double[] Look(PointD at, Random r, double noise, double shift = 0)
    {
        double yaw = Math.Atan((at.X - 960) * 0.0277 / 60) * 0.7, pitch = Math.Atan((at.Y - 540) * 0.0277 / 60) * 0.6;
        double G() => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());
        PointD P(double x, double y, double z) { double x1 = x * Math.Cos(yaw) + z * Math.Sin(yaw), z1 = -x * Math.Sin(yaw) + z * Math.Cos(yaw), y1 = y * Math.Cos(pitch) + z1 * Math.Sin(pitch); return new(640 + shift + x1 * 22 + G() * noise, 330 + y1 * 22 + G() * noise); }
        return HeadFit.Features([P(-3.1, -3, 0), P(3.1, -3, 0), P(0, 0.3, 2.2), P(-2.4, 3.4, 0.4), P(2.4, 3.4, 0.4)], 1280, 720)!;
    }

    [Fact]
    public void LearnsWhereAHeadPointsOnTwoMonitors()
    {
        var r = new Random(1); var dots = Enumerable.Range(0, 36).Select(_ => new PointD(r.Next(-1850, 1850), r.Next(60, 1020))).Select(p => (Look(p, r, 0.3), p)).ToList();
        var miss = HeadFit.Misses(dots).Select(m => Math.Sqrt(m.X * m.X + m.Y * m.Y)).Order().ToList(); log.WriteLine($"typical miss {miss[18]:0} px, most {miss[30]:0} px");
        Assert.True(miss[18] < 200, $"{miss[18]}");
        var fit = HeadFit.Learn(dots)!; double l = fit.At(Look(new(-1200, 500), r, 0)).X, m2 = fit.At(Look(new(900, 500), r, 0)).X; Assert.True(l < -700 && m2 > 400, $"{l} {m2}");
    }

    [Fact]
    public void RefusesNonsense()
    {
        Assert.Null(HeadFit.Features([new(1, 1)], 1280, 720)); Assert.Null(HeadFit.Features([new(1, 1), new(2, 1), new(1, 2), new(1, 3), new(2, 3)], 1280, 720)); Assert.Null(HeadFit.Learn([]));
    }
}
