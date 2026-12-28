using Coflow.Core;

namespace Coflow.Core.Tests;

/// <summary>From the owner's first real round with the hand as their mouse: what went wrong there may not come back.</summary>
public class HandDailyTests
{
    private const double Size = 130;
    private static PointD[] Hand(double gap, double x = 640, double y = 360, Random? r = null)
    {
        var p = new PointD[21]; double N() => r is null ? 0 : (r.NextDouble() - 0.5) * 1.6;
        void Set(int i, double a, double b) => p[i] = new(x + a * Size + N(), y + b * Size + N());
        void Finger(int k, double a) { Set(k, a, -0.3); Set(k + 1, a, -0.75); Set(k + 2, a, -0.95); Set(k + 3, a, -1.15); }
        Set(0, 0, 0.7); Finger(5, -0.25); Finger(9, 0); Finger(13, 0.2); Finger(17, 0.4); Set(1, -0.3, 0.45); Set(2, -0.5, 0.2); Set(3, -0.65, 0);
        // Thumb and index finger, this far apart in hand sizes.
        double open = gap / 1.118; Set(4, -0.4 - 0.35 * open, -0.7 + 0.55 * open); Set(8, -0.4 + 0.15 * open, -0.7 - 0.45 * open); return p;
    }

    private sealed class Play
    {
        public readonly HandPointer P = new(new(0, 0, 1920, 1080)); public readonly List<(double T, HandAct A)> Acts = new(); public PointD Cursor = new(960, 540); public double T, X = 640, Y = 360; private readonly Random r = new(4);
        public void To(double gap, double seconds, double from = double.NaN, double dx = 0) { var n = Math.Max(1, (int)Math.Round(seconds * 30)); for (var i = 1; i <= n; i++) { X += dx * Size / n; Tick(double.IsNaN(from) ? gap : from + (gap - from) * i / n); } }
        public void Tick(double gap) { T += 1 / 30.0; foreach (var a in P.Step(new HandFrame(T, Hand(gap, X, Y, r)), Cursor)) { Cursor = a.At; Acts.Add((T, a)); } }
        public int Count(HandActKind k) => Acts.Count(a => a.A.Kind == k);
        public Play Ready() { To(0.9, 1); Assert.True(P.Armed); Acts.Clear(); return this; }
    }

    /// <summary>12 of 14 lost clicks: a pinch held for 0.7 to 1.8 seconds opened a menu.</summary>
    [Theory, InlineData(0.8), InlineData(1.3), InlineData(1.8)]
    public void AClickHeldForLongIsStillAClick(double held)
    {
        var s = new Play().Ready(); s.To(0.05, 0.15, 0.9); s.To(0.05, held); s.To(0.9, 0.15, 0.05); s.To(0.9, 0.4);
        Assert.Equal(1, s.Count(HandActKind.LeftDown)); Assert.Equal(1, s.Count(HandActKind.LeftUp)); Assert.Equal(0, s.Count(HandActKind.RightClick));
    }

    /// <summary>The pointer was on the dot, the hand turned orange, and the click went back to where the pointer had been before it reached the dot.</summary>
    [Theory, InlineData(0.10), InlineData(0.16), InlineData(0.22)]
    public void AClickNeverGoesBackOffTheButtonItIsOn(double slow)
    {
        var s = new Play().Ready(); s.P.Place = _ => HandPlace.Unknown; s.To(0.30, 0.3, 0.9); s.To(0.30, 0.5); double edge = double.NaN;
        s.P.Place = at => at.X >= edge ? HandPlace.Target : HandPlace.Unknown;
        // Steered slowly to the right with the fingers nearly closed; the button begins where the pointer is halfway.
        s.To(0.30, 0.35, dx: slow); edge = s.Cursor.X + 1; s.To(0.27, 0.2, 0.30, dx: slow); var on = s.Cursor.X; Assert.True(on > edge + 3, $"{on} {edge}");
        s.To(0.08, 0.1, 0.27); s.To(0.08, 0.2); s.To(0.5, 0.15, 0.08); s.To(0.5, 0.4);
        var down = s.Acts.Single(a => a.A.Kind == HandActKind.LeftDown); Assert.True(down.A.At.X >= edge, $"clicked at {down.A.At.X:0}, the button begins at {edge:0}, the pointer was at {on:0}");
    }

    /// <summary>A hand that crosses the screen was misread for two pictures, and that clicked. The same two pictures of a hand at rest are a quick tap.</summary>
    [Fact]
    public void AFlickerOfAMovingHandClicksNothing()
    {
        int Clicks(double dx) { var s = new Play().Ready(); s.To(0.65, 0.5); s.To(0.65, 0.25, dx: dx * 0.25); foreach (var g in new[] { 0.5, 0.3, 0.1, 0.1, 0.58, 0.62 }) s.To(g, 1 / 30.0, dx: dx / 30); s.To(0.65, 0.3, dx: dx * 0.3); s.To(0.65, 0.4); return s.Count(HandActKind.LeftDown); }
        Assert.Equal(1, Clicks(0)); Assert.Equal(0, Clicks(1.6));
    }

    [Fact]
    public void AndTwoSecondsAreARightClick()
    {
        var s = new Play().Ready(); s.To(0.05, 0.15, 0.9); s.To(0.05, 2.3); s.To(0.9, 0.15, 0.05); s.To(0.9, 0.4);
        Assert.Equal(0, s.Count(HandActKind.LeftDown)); Assert.Equal(1, s.Count(HandActKind.RightClick));
    }

    /// <summary>A hand sinks a little while it holds a pinch. That is no drag; a movement that is meant is one.</summary>
    [Fact]
    public void SlowDriftIsAClickAndAQuickMoveIsADrag()
    {
        var s = new Play().Ready(); s.To(0.05, 0.15, 0.9); s.To(0.05, 1.3, dx: 0.2); s.To(0.9, 0.15, 0.05); s.To(0.9, 0.3);
        var down = s.Acts.Single(a => a.A.Kind == HandActKind.LeftDown); var up = s.Acts.Single(a => a.A.Kind == HandActKind.LeftUp); Assert.Equal(down.T, up.T); Assert.Equal(down.A.At, up.A.At);
        var d = new Play().Ready(); d.To(0.05, 0.15, 0.9); d.To(0.05, 0.25); d.To(0.05, 0.6, dx: 0.8); d.To(0.9, 0.15, 0.05); d.To(0.9, 0.3);
        Assert.True(d.Acts.Single(a => a.A.Kind == HandActKind.LeftUp).A.At.X - d.Acts.Single(a => a.A.Kind == HandActKind.LeftDown).A.At.X > 80);
    }

    /// <summary>32 of 201 prompted pinches: the fingers parted only a little and rested there, and nobody noticed.</summary>
    [Fact]
    public void PartingTheFingersALittleLetsGo()
    {
        var s = new Play().Ready(); s.To(0.1, 0.15, 0.6); s.To(0.1, 0.2); s.To(0.27, 0.1, 0.1); s.To(0.27, 0.6);
        Assert.True(s.Count(HandActKind.LeftDown) == 1, string.Join(" ", s.Acts.Select(a => $"{a.T:0.00}:{a.A.Kind}")) + $" holding {s.P.Holding} why {s.P.Why} armed {s.P.Armed}"); Assert.Equal(1, s.Count(HandActKind.LeftUp)); Assert.Equal(0, s.Count(HandActKind.RightClick));
    }

    /// <summary>An open hand that relaxes brings the fingers as near as a loose pinch. It stays there, and that is the difference.</summary>
    [Theory, InlineData(0.45), InlineData(0.40), InlineData(0.36), InlineData(0.33)]
    public void RelaxingAnOpenHandClicksNothing(double rest)
    {
        var s = new Play().Ready(); s.To(rest, 0.15, 0.9); s.To(rest, 1.2, dx: 0.6); s.To(rest, 1.5); s.To(0.9, 0.3, rest); s.To(0.9, 0.3);
        Assert.Equal(0, s.Count(HandActKind.LeftDown) + s.Count(HandActKind.RightClick));
    }

    /// <summary>The hand turned orange and it sounded, but nothing was clicked: fingers that had only half closed. A sound is a promise.</summary>
    [Fact]
    public void WhatIsHeardIsClicked()
    {
        int heard = 0, clicks = 0;
        foreach (var rest in new[] { 0.45, 0.40, 0.36, 0.33 })
        {
            var s = new Play().Ready(); s.P.Place = _ => HandPlace.Target; s.To(rest, 0.1, 0.9); var orange = false;
            for (var i = 0; i < 45; i++) { s.Tick(rest); orange |= s.P.Holding; }
            Assert.False(orange, $"{rest}"); Assert.Equal(0, s.Count(HandActKind.Pressed)); s.To(0.06, 0.1, rest); s.To(0.06, 0.15); s.To(rest + 0.2, 0.1, 0.06); s.To(rest + 0.2, 0.5);
            heard += s.Count(HandActKind.Pressed); clicks += s.Count(HandActKind.LeftDown);
        }
        Assert.Equal(4, clicks); Assert.Equal(heard, clicks);
    }

    /// <summary>The owner steers with thumb and finger almost touching, so a pinch went from 0.26 to 0.20 and back. On the dot, for 0.7 seconds, and nothing happened.</summary>
    [Theory, InlineData(0.2), InlineData(0.4), InlineData(0.75)]
    public void ASmallSqueezeOverAButtonClicksWhenItEnds(double held)
    {
        int on = 0, off = 0; var trace = "";
        for (var i = 0; i < 40; i++)
            foreach (var place in new[] { HandPlace.Target, HandPlace.Unknown })
            {
                var r = new Random(i); double N() => (r.NextDouble() + r.NextDouble() - 1) * 0.025; var s = new Play().Ready(); s.P.Place = _ => place; s.To(0.33, 0.3, 0.9); s.To(0.33, 0.8); s.To(0.27, 0.4, 0.33); s.To(0.27, 0.3); Assert.False(s.P.Holding || s.P.Maybe); s.Acts.Clear();
                for (var k = 0; k < 20; k++) s.Tick(0.27 + N()); s.Tick(0.23 + N()); for (var k = 0; k < held * 30; k++) s.Tick(0.19 + N()); foreach (var g in new[] { 0.26, 0.32, 0.36, 0.35, 0.33, 0.33, 0.32, 0.32 }) s.Tick(g + N());
                if (place == HandPlace.Target && i < 3) trace += string.Join(" ", s.Acts.Where(a => a.A.Kind != HandActKind.Move).Select(a => $"{a.T:0.00}:{a.A.Kind}")) + $" armed {s.P.Armed} maybe {s.P.Maybe} | ";
                if (place == HandPlace.Target) on += s.Count(HandActKind.LeftDown) == 1 && s.Count(HandActKind.Pressed) == 1 ? 1 : 0; else off += s.Count(HandActKind.LeftDown);
            }
        Assert.True(on >= 36, $"{on} of 40: " + trace); Assert.True(off <= 2, $"{off} of 40 beside a button");
    }

    /// <summary>The same fingers, hovering over buttons for half an hour and slowly opening and closing, click nothing.</summary>
    [Fact]
    public void FingersThatHoverAlmostClosedOverAButtonClickNothing()
    {
        int wrong = 0;
        for (var i = 0; i < 60; i++)
        {
            var r = new Random(i); double G() => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble()); var s = new Play().Ready(); s.P.Place = _ => HandPlace.Target; s.To(0.30, 0.4, 0.9); s.To(0.30, 0.6); s.Acts.Clear(); double rest = 0.30;
            for (var k = 0; k < 900; k++) { rest = Math.Clamp(rest + 0.004 * G(), 0.25, 0.38); if (k % 90 < 20) s.X += 6; else if (k % 180 < 110) s.X -= 6; s.Tick(rest + 0.012 * G()); }
            wrong += s.Count(HandActKind.LeftDown) + s.Count(HandActKind.RightClick);
        }
        Assert.True(wrong == 0, $"{wrong} wrong clicks in 30 minutes");
    }

    /// <summary>One misread picture right after a click (0.34, 0.71, 0.35) made a second click.</summary>
    [Fact]
    public void OneMisreadPictureIsNoOpening()
    {
        var s = new Play().Ready(); s.P.Place = _ => HandPlace.Target; s.To(0.45, 0.2, 0.9); s.To(0.45, 0.5); foreach (var g in new[] { 0.31, 0.2, 0.15, 0.15, 0.15, 0.4, 0.5, 0.45, 0.34, 0.31, 0.38, 0.34, 0.34, 0.34, 0.34, 0.34, 0.34, 0.71, 0.33, 0.27, 0.30, 0.34, 0.35, 0.34, 0.34, 0.34 }) s.Tick(g);
        s.To(0.34, 0.6); Assert.Equal(1, s.Count(HandActKind.LeftDown));
    }

    /// <summary>Relax first, pinch right after: the resting gap is still known.</summary>
    [Theory, InlineData(0.31), InlineData(0.36), InlineData(0.42)]
    public void APinchRightAfterRelaxingClicks(double rest)
    {
        var s = new Play().Ready(); s.To(rest, 0.03, 0.9); s.To(rest, 0.85); s.To(0.12, 0.1, rest); s.To(0.12, 0.07); s.To(rest, 0.1, 0.12); s.To(rest, 0.5);
        Assert.True(s.Count(HandActKind.LeftDown) == 1 && s.Count(HandActKind.LeftUp) == 1, string.Join(" ", s.Acts.Select(a => $"{a.T:0.00}:{a.A.Kind}")) + $" holding {s.P.Holding} why {s.P.Why}");
    }

    /// <summary>From a phone on the books, touching fingers measure 0.30. After a few clicks that is known, and they can carry something.</summary>
    [Fact]
    public void ACameraThatMeasuresTouchingFingersWiderIsLearned()
    {
        var s = new Play().Ready(); for (var i = 0; i < 8; i++) { s.To(0.29, 0.12, 0.85); s.To(0.29, 0.1); s.To(0.85, 0.12, 0.29); s.To(0.85, 0.7); }
        Assert.Equal(8, s.Count(HandActKind.LeftDown)); s.Acts.Clear(); s.To(0.29, 0.12, 0.85); s.To(0.29, 0.3); s.To(0.29, 0.6, dx: 0.8); s.To(0.85, 0.12, 0.29); s.To(0.85, 0.4);
        Assert.True(s.Acts.Single(a => a.A.Kind == HandActKind.LeftUp).A.At.X - s.Acts.Single(a => a.A.Kind == HandActKind.LeftDown).A.At.X > 80);
    }

    /// <summary>Lazy clicks from a hand that rests nearly closed must not teach that resting is touching.</summary>
    [Fact]
    public void LazyClicksDoNotMakeARestingHandAButton()
    {
        var s = new Play().Ready(); s.To(0.5, 0.8, 0.9); for (var i = 0; i < 12; i++) { s.To(0.27, 0.1, 0.5); s.To(0.27, 0.1); s.To(0.5, 0.1, 0.27); s.To(0.5, 0.6); }
        Assert.True(s.Count(HandActKind.LeftDown) >= 11); s.Acts.Clear(); s.To(0.9, 0.3, 0.5); s.To(0.38, 0.15, 0.9); s.To(0.38, 1.2, dx: 0.7); s.To(0.38, 2.5); s.To(0.5, 0.3, 0.38); s.To(0.5, 0.4);
        Assert.Equal(0, s.Count(HandActKind.LeftDown) + s.Count(HandActKind.RightClick));
    }

    /// <summary>The least tiring click: from a resting hand, a small quick step and back.</summary>
    [Theory, InlineData(0.55, 0.30), InlineData(0.45, 0.22), InlineData(0.6, 0.34)]
    public void ASmallQuickPinchFromARestingHandClicks(double rest, double near)
    {
        var s = new Play().Ready(); s.To(rest, 0.6, 0.9); s.To(rest, 1); s.Acts.Clear(); s.To(near, 0.1, rest); s.To(near, 0.1); s.To(rest, 0.1, near); s.To(rest, 0.5);
        Assert.Equal(1, s.Count(HandActKind.LeftDown)); Assert.Equal(1, s.Count(HandActKind.LeftUp));
    }

    /// <summary>The pinch itself pushed the pointer off the button: the last moments before it decide.</summary>
    [Fact]
    public void AButtonLeftOnlyByThePinchIsStillClicked()
    {
        RectD button = new(940, 520, 40, 40); var s = new Play(); s.P.Place = at => button.Contains(at) ? HandPlace.Target : HandPlace.Unknown; s.Ready(); s.To(0.9, 0.5);
        Assert.True(button.Contains(s.Cursor)); s.To(0.6, 0.1, 0.9, dx: 0.09); s.To(0.05, 0.12, 0.6, dx: 0.09); s.To(0.05, 0.1); s.To(0.9, 0.15, 0.05); s.To(0.9, 0.3);
        var at = s.Acts.Single(a => a.A.Kind == HandActKind.LeftDown).A.At; Assert.True(button.Contains(at), $"{at}, after {s.Cursor}, {string.Join(" ", s.Acts.Where(a => a.A.Kind == HandActKind.Move).Select(a => $"{a.T:0.00}:{a.A.At.X:0}").TakeLast(14))}");
    }

    [Fact]
    public void AFingertipOutsideThePictureStartsNoPinchButKeepsOne()
    {
        var s = new Play().Ready(); s.P.Cut = true; s.To(0.05, 0.15, 0.9); s.To(0.05, 0.2); s.To(0.9, 0.15, 0.05); s.To(0.9, 0.4); Assert.Equal(0, s.Count(HandActKind.Pressed));
        s.P.Cut = false; s.To(0.05, 0.15, 0.9); s.To(0.05, 0.1); s.P.Cut = true; s.To(0.05, 0.2); s.To(0.9, 0.15, 0.05); s.To(0.9, 0.3); Assert.Equal(1, s.Count(HandActKind.LeftDown));
    }

    /// <summary>13 times in five minutes a shaken desk took the pointer from the hand.</summary>
    [Fact]
    public void AShakenMouseIsNobodysHand()
    {
        var n = new MouseNudge(); var r = new Random(2);
        var taken = 0; for (var i = 0; i < 2000; i++) if (n.Moved(i * 0.03, r.Next(-1, 2), r.Next(-1, 2))) taken++; Assert.Equal(0, taken);
        var calm = new MouseNudge(); for (var i = 0; i < 500; i++) Assert.False(calm.Moved(i * 0.1, i % 2 == 0 ? 2 : -2, 1));
    }

    [Fact]
    public void AHandOnTheMouseIsNoticedAtOnce()
    {
        var n = new MouseNudge(); var t = 0.0; var moved = 0.0; while (!n.Moved(t, 3, 1)) { t += 0.008; moved += 3; Assert.True(t < 0.1); }
        Assert.True(moved <= 12); Assert.True(new MouseNudge().Moved(0, 40, 0));
    }
}
