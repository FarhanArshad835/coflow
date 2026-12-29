using Coflow.Core;
using Xunit;

namespace Coflow.Core.Tests;

public class HandWatchTests
{
    private const double W = 1920, H = 1080;
    /// <summary>A hand with its middle at x, y (0 to 1) that measures so much from wrist to middle knuckle, as a share of the shorter side.</summary>
    private static PointD[] Hand(double x, double y, double size = 0.25, double w = W, double h = H)
    {
        var s = size * Math.Min(w, h); var p = new PointD[21];
        for (var i = 0; i < 21; i++) p[i] = new(x * w, y * h);
        p[0] = new(x * w, y * h + s); p[9] = new(x * w, y * h); p[12] = new(x * w, y * h - 0.9 * s); p[4] = new(x * w - 0.7 * s, y * h); p[20] = new(x * w + 0.6 * s, y * h); return p;
    }

    private sealed class Eye
    {
        public readonly HandWatch W = new(); public double T; public int Changes; private string last = "";
        public string See(PointD[]? p, double seconds, bool steering = true, double w = HandWatchTests.W, double h = H)
        {
            for (var i = 0; i < Math.Max(1, (int)Math.Round(seconds * 30)); i++) { T += 1 / 30.0; W.Step(T, p, w, h, steering && p is not null); var s = HandWatch.Say(W.Sight, W.Side); if (s != last) { last = s; Changes++; } }
            return last;
        }
    }

    [Fact]
    public void ItSaysWhatIsWrongAndWhatToDo()
    {
        var e = new Eye(); Assert.Equal("No hand in view", e.See(null, 1)); Assert.False(e.W.Matters);
        Assert.Equal("Hold your hand open and still", e.See(Hand(0.5, 0.5), 1, steering: false)); Assert.False(e.W.Matters);
        Assert.Equal("Hand tracked", e.See(Hand(0.5, 0.5), 1)); Assert.False(e.W.Matters);
        Assert.Equal("Bottom edge: move up", e.See(Hand(0.5, 0.80), 1)); Assert.True(e.W.Matters);
        Assert.Equal("Lost at the bottom: move up", e.See(null, 1)); Assert.True(e.W.Matters);
        Assert.Equal("Hand tracked", e.See(Hand(0.5, 0.5), 1));
        // It went in the middle of the picture, behind something: no side to blame.
        Assert.Equal("No hand in view", e.See(null, 1));
    }

    [Theory]
    [InlineData(0.05, 0.5, "Left edge: move right", "Lost on the left: move right")]
    [InlineData(0.95, 0.5, "Right edge: move left", "Lost on the right: move left")]
    [InlineData(0.5, 0.15, "Top edge: move down", "Lost at the top: move down")]
    public void EverySideHasItsOwnWay(double x, double y, string edge, string lost) { var e = new Eye(); Assert.Equal(edge, e.See(Hand(x, y), 1)); Assert.Equal(lost, e.See(null, 1)); }

    [Theory, InlineData(1920, 1080), InlineData(1080, 1920), InlineData(640, 480)]
    public void TooFarAndTooCloseInEveryPictureShape(double w, double h)
    {
        var e = new Eye(); Assert.Equal("Hand tracked", e.See(Hand(0.5, 0.5, 0.2, w, h), 1, true, w, h));
        Assert.Equal("Too far: come closer", e.See(Hand(0.5, 0.5, 0.12, w, h), 1, true, w, h));
        // Just past the limit is not enough to say it is fine again.
        Assert.Equal("Too far: come closer", e.See(Hand(0.5, 0.5, 0.16, w, h), 1, true, w, h));
        Assert.Equal("Hand tracked", e.See(Hand(0.5, 0.5, 0.2, w, h), 1, true, w, h));
        Assert.Equal("Too close: move back", e.See(Hand(0.5, 0.45, 0.6, w, h), 1, true, w, h));
    }

    /// <summary>From the owner's first recording: the wrist below the picture made 8 clicks nobody meant.</summary>
    [Fact]
    public void AHandThatIsCutOffIsNotTrustedForAPinch()
    {
        Assert.False(HandWatch.Cut(Hand(0.5, 0.5), W, H)); Assert.False(HandWatch.Cut(Hand(0.5, 0.745), W, H));
        var wrist = Hand(0.5, 0.5); wrist[0] = new(960, 1.02 * H); Assert.True(HandWatch.Cut(wrist, W, H));
        var thumb = Hand(0.5, 0.5); thumb[2] = new(960, 1.001 * H); Assert.True(HandWatch.Cut(thumb, W, H));
        var tip = Hand(0.5, 0.5); tip[8] = new(0.995 * W, 500); Assert.True(HandWatch.Cut(tip, W, H));
        // The little finger does not click.
        var little = Hand(0.5, 0.5); little[20] = new(1.05 * W, 500); Assert.False(HandWatch.Cut(little, W, H));
    }

    [Fact]
    public void NothingFlickers()
    {
        var e = new Eye(); e.See(Hand(0.5, 0.5), 1); var before = e.Changes;
        // One lost picture, a blink at the edge.
        for (var i = 0; i < 20; i++) { e.See(null, 0.07); e.See(Hand(0.5, 0.5), 0.3); e.See(Hand(0.5, 0.80), 0.07); e.See(Hand(0.5, 0.5), 0.3); }
        Assert.Equal(before, e.Changes);
        // A hand that trembles exactly on the limit.
        var r = new Random(1); for (var i = 0; i < 600; i++) e.See(Hand(0.5, 0.735 + 0.01 * (r.NextDouble() - 0.5)), 0.03);
        Assert.InRange(e.Changes - before, 0, 2);
    }

    [Fact]
    public void AHandThatRestsIsLeftAlone()
    {
        var e = new Eye(); e.See(Hand(0.5, 0.5), 1); e.See(Hand(0.5, 0.80), 1, steering: false); Assert.True(e.W.Matters);
        e.See(Hand(0.5, 0.80), 5, steering: false); Assert.False(e.W.Matters); Assert.Equal(HandSight.Edge, e.W.Sight);
    }
}
