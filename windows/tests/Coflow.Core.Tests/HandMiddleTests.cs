using Coflow.Core;
using Xunit;

namespace Coflow.Core.Tests;

/// <summary>Thumb and middle finger: a right-click. From ten the owner made on purpose while it was recorded.</summary>
public class HandMiddleTests
{
    private const double Size = 130;
    /// <summary>The gap of the thumb to the middle finger in every picture of three of those ten, a second apart from each other in hundredths.</summary>
    private static readonly int[] Real = [36, 37, 36, 39, 38, 38, 39, 40, 37, 31, 16, 17, 13, 16, 15, 11, 12, 16, 16, 22, 22, 23, 26, 26, 28, 28, 30, 29, 29, 33, 31, 30, 29, 23, 8, 6, 6, 7, 16, 25, 23, 29, 32, 32, 33, 35, 33, 35, 33, 33, 32, 31, 33, 32, 31, 31, 28, 19, 4, 8, 6, 3, 8, 21, 28, 32, 35, 33];

    private sealed class Play(int seed = 1)
    {
        public readonly HandPointer P = new(new(0, 0, 1920, 1080)) { Place = _ => HandPlace.Target }; public readonly List<HandAct> Acts = []; public PointD Cursor = new(960, 540); public double T, X = 640, Y = 360, Folded; private readonly Random r = new(seed);
        /// <summary>Gaps from the thumb, in hand sizes: to the index and to the middle finger.</summary>
        public void Tick(double index, double middle)
        {
            var p = new PointD[21]; double N() => (r.NextDouble() - 0.5) * 1.6; void Set(int i, double a, double b) => p[i] = new(X + a * Size + N(), Y + b * Size + N());
            void Finger(int k, double a, double f) { Set(k, a, -0.3); Set(k + 1, a, -0.75 + 0.2 * f); Set(k + 2, a, -0.95 + 0.6 * f); Set(k + 3, a, -1.15 + 1.1 * f); }
            Set(0, 0, 0.7); Finger(5, -0.25, 0); Finger(9, 0, 0); Finger(13, 0.2, Folded); Finger(17, 0.4, Folded); Set(1, -0.3, 0.45); Set(2, -0.5, 0.2); Set(3, -0.55, -0.1);
            // The thumb stays; both fingertips come to it, the index finger from the side and the middle finger from above.
            Set(4, -0.45, -0.45); Set(8, -0.45 - 0.2 * index, -0.45 - 0.98 * index); Set(12, -0.45 + 0.7 * middle, -0.45 - 0.714 * middle);
            T += 1 / 30.0; foreach (var a in P.Step(new HandFrame(T, p), Cursor)) { Cursor = a.At; if (a.Kind != HandActKind.Move) Acts.Add(a); }
        }
        public void Hold(double index, double middle, double seconds) { for (var i = 0; i < seconds * 30; i++) Tick(index, middle); }
        public Play Ready() { Hold(0.7, 0.9, 1); Assert.True(P.Armed); Acts.Clear(); return this; }
        public int Count(HandActKind k) => Acts.Count(a => a.Kind == k);
        public void Pinch(bool middle, double held = 0.2) { foreach (var q in new[] { 0.6, 0.35 }) Tick(middle ? 0.5 : q, middle ? q : q + 0.25); Hold(middle ? 0.45 : 0.15, middle ? 0.1 : 0.4, held); foreach (var q in new[] { 0.35, 0.6 }) Tick(middle ? 0.5 : q, middle ? q : q + 0.25); Hold(0.7, 0.9, 0.7); }
    }

    [Fact]
    public void ThumbAndMiddleFingerRightClickOnceWhereThePointerRested()
    {
        for (var i = 0; i < 60; i++)
        {
            var s = new Play(i).Ready(); s.Hold(0.7, 0.9, 0.3); var aim = s.Cursor; s.Pinch(true, 0.12 + 0.01 * (i % 30)); var a = Assert.Single(s.Acts); Assert.Equal(HandActKind.RightClick, a.Kind); Assert.InRange(Math.Abs(a.At.X - aim.X) + Math.Abs(a.At.Y - aim.Y), 0, 8);
        }
    }

    [Fact]
    public void TheIndexFingerStillLeftClicks()
    {
        for (var i = 0; i < 60; i++) { var s = new Play(i).Ready(); s.Pinch(false); Assert.Equal((1, 1, 0), (s.Count(HandActKind.LeftDown), s.Count(HandActKind.LeftUp), s.Count(HandActKind.RightClick))); }
    }

    [Fact]
    public void TheOwnersOwnPinchesCountEachOnce()
    {
        // Between two of them the middle finger opens only to about 0.3.
        var s = new Play().Ready(); foreach (var q in Real) s.Tick(0.45, q / 100.0); Assert.Equal((3, 3), (s.Count(HandActKind.RightClick), s.Acts.Count));
    }

    [Fact]
    public void OneAfterTheOtherAndHeldForLong()
    {
        var s = new Play().Ready(); s.Pinch(true, 3); Assert.Equal((1, 1), (s.Count(HandActKind.RightClick), s.Acts.Count)); s.Pinch(false); Assert.Equal(1, s.Count(HandActKind.LeftDown)); s.Pinch(true); Assert.Equal(2, s.Count(HandActKind.RightClick)); Assert.Equal(1, s.Count(HandActKind.LeftDown));
        // The pointer follows the hand again.
        var was = s.Cursor; for (var i = 0; i < 20; i++) { s.X += 6; s.Tick(0.7, 0.9); } Assert.True(s.Cursor.X > was.X + 30);
    }

    [Fact]
    public void FistsMisreadPicturesAndACutOffFingerDoNothing()
    {
        var fist = new Play().Ready(); fist.Folded = 1; fist.Pinch(true); Assert.Equal(0, fist.Count(HandActKind.RightClick));
        var odd = new Play().Ready(); for (var i = 0; i < 20; i++) { odd.Tick(0.6, 0.1); odd.Tick(0.6, 0.1); odd.Hold(0.7, 0.9, 0.3); } Assert.Equal(0, odd.Count(HandActKind.RightClick));
        var cut = new Play().Ready(); cut.P.CutMiddle = true; cut.Pinch(true); Assert.Equal(0, cut.Count(HandActKind.RightClick));
        // Both beside each other: nobody can tell, so it is no right-click.
        var both = new Play().Ready(); both.Hold(0.2, 0.15, 0.3); Assert.Equal(0, both.Count(HandActKind.RightClick));
    }
}
