namespace Coflow.Core.Tests;

/// <summary>A simulated hand in front of a 30 pictures a second camera, with noise, lost pictures and a person's slow reactions.</summary>
public class HandPointerTests(Xunit.Abstractions.ITestOutputHelper log)
{
    private static readonly RectD Screen = new(0, 0, 1920, 1080);

    private sealed class Sim
    {
        public const double Size = 130;
        public readonly Random R;
        public readonly HandPointer P;
        public PointD Cursor = new(960, 540), Hand = new(640, 360);
        public double T, Index = 1, Middle = 1, Ring = 1, Little = 1, Left, Right, Noise = 0.8, Shake, Lose; private double wx, wy;
        public readonly List<(double T, HandAct A)> Acts = new();
        public bool Down;
        public Sim(int seed, RectD? desk = null) { R = new Random(seed); P = new(desk ?? Screen); }
        public double Travel;
        /// <summary>Knows that a small push is enough to call the pointer.</summary>
        public bool Gentle; private double came = double.NaN;
        /// <summary>The hand speed that moves the pointer this many pixels a second: what a person learns in a minute.</summary>
        private double Learned(double px) { double lo = 0, hi = 2.2; for (var i = 0; i < 20; i++) { var m = (lo + hi) / 2; if (P.Gain(m) * m < px) lo = m; else hi = m; } return lo; }
        public double Gauss() => Math.Sqrt(-2 * Math.Log(1 - R.NextDouble())) * Math.Cos(2 * Math.PI * R.NextDouble());

        public PointD[] Points()
        {
            var p = new PointD[21];
            // The whole hand wobbles too: muscles, and a model that errs the same way for a while.
            wx = 0.8 * wx + 0.6 * Shake * Gauss(); wy = 0.8 * wy + 0.6 * Shake * Gauss();
            void Set(int i, double x, double y) => p[i] = new(Hand.X + wx + x * Size + Gauss() * Noise, Hand.Y + wy + y * Size + Gauss() * Noise);
            // Folded all the way for the call sign: the tips come back to the palm.
            void Finger(int k, double x, double open)
            {
                Set(k, x, -0.3);
                Set(k + 1, x, -0.3 - 0.25 - 0.2 * open);
                Set(k + 2, x, -0.3 - 0.15 - 0.5 * open);
                Set(k + 3, x, -0.3 - 0.05 - 0.8 * open);
            }
            Set(0, 0, 0.7);
            Finger(5, -0.25, Index); Finger(9, 0, Middle); Finger(13, 0.2, Ring); Finger(17, 0.4, Little);
            // Pinching fingers meet the thumb on the way.
            var pinch = Math.Max(Left, Right);
            // The thumb sticks out for the call sign.
            double tx = Index < 0.1 && Little > 0.9 ? -1.0 : -0.75, ty = -0.15, fx = Right > Left ? 0 : -0.25, open = Right > Left ? Middle : Index, fy = -0.35 - 0.8 * open;
            double cx = -0.4, cy = -0.7;
            Set(1, -0.3, 0.45); Set(2, -0.5, 0.2); Set(3, -0.65, 0);
            Set(4, tx + (cx - tx) * pinch, ty + (cy - ty) * pinch);
            if (pinch > 0) Set(Right > Left ? 12 : 8, fx + (cx - fx) * pinch, fy + (cy - fy) * pinch);
            return p;
        }

        public void Tick(PointD[]? given = null, bool gone = false)
        {
            T += 1 / 30.0 + (R.NextDouble() - 0.5) * 0.006;
            var lost = gone || R.NextDouble() < Lose;
            foreach (var a in P.Step(new HandFrame(T, lost ? null : given ?? Points()), Cursor))
            {
                Cursor = a.At; Acts.Add((T, a));
                if (a.Kind == HandActKind.LeftDown) { Assert.False(Down); Down = true; }
                if (a.Kind == HandActKind.LeftUp) { Assert.True(Down); Down = false; }
            }
        }
        public void Hold(double s) { for (var end = T + s; T < end;) Tick(); }
        public void Slide(double x, double y, double s) { var n = Math.Max(1, (int)(s * 30)); for (var i = 0; i < n; i++) { Hand = new(Hand.X + x * Size / n, Hand.Y + y * Size / n); Tick(); } }
        public int Count(HandActKind k) => Acts.Count(a => a.A.Kind == k);

        /// <summary>A quick pinch. The hand twitches down with it, as real hands do.</summary>
        public void Pinch(bool right = false, double twitch = 0.05)
        {
            foreach (var q in new[] { 0.25, 0.55, 0.85, 1, 1, 0.7, 0.3, 0 })
            {
                var was = Math.Max(Left, Right);
                Hand = new(Hand.X, Hand.Y + (q - was) * twitch * Size);
                if (right) Right = q; else Left = q;
                Tick();
            }
        }

        /// <summary>Moves toward a target the way a person does: from what they saw 200 ms ago, with a hand that is never exact.</summary>
        public double Reach(PointD target, double within)
        {
            var seen = new Queue<PointD>(); double from = T, still = 0;
            for (var i = 0; i < 6; i++) seen.Enqueue(Cursor);
            double vx = 0, vy = 0;
            while (T - from < 6)
            {
                var c = seen.Dequeue();
                double ex = target.X - c.X, ey = target.Y - c.Y, e = Math.Sqrt(ex * ex + ey * ey);
                var want = e < within ? 0 : Math.Max(0.06, Learned(2.6 * e));
                double wx = e > 0 ? ex / e * want : 0, wy = e > 0 ? ey / e * want : 0;
                vx += 0.45 * (wx * (1 + 0.15 * Gauss()) - vx); vy += 0.45 * (wy * (1 + 0.15 * Gauss()) - vy);
                // They wait for the pointer to come, and see it a moment later.
                if (Gentle && (P.Jumps == 0 || T - (came = double.IsNaN(came) ? T : came) < 0.23)) { var v = Math.Sqrt(vx * vx + vy * vy); if (v > 0.45) { vx *= 0.45 / v; vy *= 0.45 / v; } }
                Hand = new(Hand.X + vx * Size / 30, Hand.Y + vy * Size / 30); Travel += Math.Sqrt(vx * vx + vy * vy) / 30;
                Tick(); seen.Enqueue(Cursor);
                still = e < within ? still + 1 : 0;
                if (still >= 6) break;
            }
            return T - from;
        }
    }

    /// <summary>Not a rule, a measurement: how it holds up as the picture gets worse.</summary>
    [Fact]
    public void HowItHoldsUpAsThePictureGetsWorse()
    {
        foreach (var (noise, shake) in new[] { (0.8, 0.0), (1.5, 0.5), (2.5, 1.0), (4.0, 1.5) })
        {
            int hit = 0, one = 0, n = 300; double drift = 0;
            for (var i = 0; i < n; i++)
            {
                var s = Ready(i); s.Noise = noise; s.Shake = shake; s.Lose = 0.03;
                var c = s.Cursor; for (var k = 0; k < 60; k++) { s.Tick(); drift = Math.Max(drift, Math.Abs(s.Cursor.X - c.X)); }
                PointD t = new(s.R.Next(100, 1820), s.R.Next(100, 980));
                s.Reach(t, 9); s.Acts.Clear(); s.Pinch(); s.Hold(0.3);
                var d = s.Acts.Where(a => a.A.Kind == HandActKind.LeftDown).ToList();
                if (d.Count == 1) one++;
                if (d.Count == 1 && Math.Abs(d[0].A.At.X - t.X) <= 15 && Math.Abs(d[0].A.At.Y - t.Y) <= 15) hit++;
            }
            log.WriteLine($"noise {noise} shake {shake}: 30px buttons hit {100.0 * hit / n:0}%, one click {100.0 * one / n:0}%, most drift at rest {drift:0}px");
        }
    }

    private static Sim Ready(int seed, RectD? desk = null) { var s = new Sim(seed, desk); s.Hold(0.7); Assert.True(s.P.Armed); return s; }

    [Theory]
    [InlineData(40, 0.98), InlineData(24, 0.95), InlineData(16, 0.9)]
    public void ClicksLandOnButtonsOfThisSize(int px, double least)
    {
        int hit = 0, one = 0, n = 300; var times = new List<double>();
        for (var i = 0; i < n; i++)
        {
            var s = Ready(i); s.Lose = 0.02;
            PointD t = new(s.R.Next(100, 1820), s.R.Next(100, 980));
            times.Add(s.Reach(t, px * 0.3));
            s.Acts.Clear(); s.Pinch(); s.Hold(0.3);
            var downs = s.Acts.Where(a => a.A.Kind == HandActKind.LeftDown).ToList();
            if (downs.Count == 1) one++;
            if (downs.Count == 1 && Math.Abs(downs[0].A.At.X - t.X) <= px / 2.0 && Math.Abs(downs[0].A.At.Y - t.Y) <= px / 2.0) hit++;
        }
        times.Sort();
        log.WriteLine($"{px}px: hit {hit}/{n}, exactly one click {one}/{n}, median time to target {times[n / 2]:0.00}s, slowest tenth {times[n * 9 / 10]:0.00}s");
        Assert.True(hit >= least * n, $"{px}px: {hit}/{n}");
    }

    /// <summary>The owner's head comes within 155 px, 258 px most of the time (their own test, 36 dots on two monitors).</summary>
    [Fact]
    public void TheHeadAimsAndTheHandFinishesWithAFewCentimetres()
    {
        RectD desk = new(-1920, 0, 3840, 1080); const int n = 200;
        foreach (var way in new[] { "without the head", "head, pushing as before", "head, a small push" })
        {
        var travel = new List<double>(); int jumped = 0, hit = 0;
        for (var i = 0; i < n; i++)
        {
            var s = Ready(i, desk); s.Noise = 1.3; s.Shake = 0.5; s.Cursor = new(s.R.Next(-1800, 1800), s.R.Next(80, 1000)); s.Tick(); s.Hold(0.4);
            PointD t; do t = new(s.R.Next(-1800, 1800), s.R.Next(80, 1000)); while (Math.Abs(t.X - s.Cursor.X) < 700);
            s.Gentle = way.EndsWith("small push"); if (way != "without the head") s.P.Look = s.Cursor; s.Pinch(); s.Hold(0.8); if (way != "without the head") s.P.Look = new(t.X + 130 * s.Gauss(), t.Y + 110 * s.Gauss()); s.Travel = 0;
            s.Reach(t, 9); travel.Add(s.Travel * 9.5); jumped += Math.Min(1, s.P.Jumps); s.Acts.Clear(); s.Pinch(); s.Hold(0.3);
            var d = s.Acts.Where(a => a.A.Kind == HandActKind.LeftDown).ToList(); if (d.Count == 1 && Math.Abs(d[0].A.At.X - t.X) <= 15 && Math.Abs(d[0].A.At.Y - t.Y) <= 15) hit++;
        }
        var s2 = way.EndsWith("small push"); travel.Sort(); log.WriteLine($"{way}: {travel[n / 2]:0.0} cm of hand movement (worst tenth {travel[n * 9 / 10]:0.0}), jumped {jumped}/{n}, 30px buttons hit {hit}/{n}");
        if (way == "without the head") { Assert.Equal(0, jumped); continue; }
        Assert.True(jumped >= 0.97 * n, $"{jumped}"); Assert.True(travel[n / 2] < (s2 ? 8 : 12), $"{travel[n / 2]}"); Assert.True(hit >= 0.95 * n, $"{hit}");
        }
    }

    /// <summary>A pointer that jumps by itself would be worse than a slow one.</summary>
    [Fact]
    public void TheHeadAloneNeverMovesThePointer()
    {
        RectD desk = new(-1920, 0, 3840, 1080);
        for (var i = 0; i < 60; i++)
        {
            // Reading: the head goes everywhere, the hand rests.
            var s = Ready(i, desk); s.Noise = 1.3; s.Shake = 0.5;
            // Before the first click it is not known how the owner sits, so nothing jumps.
            s.P.Look = new(1800, 540); s.Hold(0.4); s.Slide(0.4, 0, 0.4); Assert.True(s.P.Jumps == 0, $"no click yet {i}");
            s.P.Look = s.Cursor; s.Hold(0.4); s.Pinch(); s.Hold(0.8); var c = s.Cursor;
            for (var k = 0; k < 300; k++) { if (k % 12 == 0) s.P.Look = new(s.R.Next(-1900, 1900), s.R.Next(0, 1080)); s.Tick(); }
            Assert.True(s.P.Jumps == 0, $"reading {i}"); Assert.True(Math.Abs(s.Cursor.X - c.X) < 15);
            // Close work: the head is near the pointer. The other way: the hand goes left while the head looks right.
            s.P.Look = new(s.Cursor.X + 250, s.Cursor.Y); s.Hold(0.4); s.Slide(0.3, 0, 0.4); Assert.True(s.P.Jumps == 0, $"near {i}");
            s.Hold(0.5); s.P.Look = new(1800, 540); s.Hold(0.3); s.Slide(-0.4, 0, 0.4); Assert.True(s.P.Jumps == 0, $"other way {i}");
            // The head arrives late, half a second after the hand set off: it still helps. But not when the hand is about to arrive.
            s.P.Look = null; s.Hold(0.5); s.Slide(-0.35, 0, 0.5); s.P.Look = new(-1850, s.Cursor.Y); var before = s.P.Jumps; s.Slide(-0.2, 0, 0.27); Assert.True(s.P.Jumps == before + 1, $"late {i}");
            s.P.Look = null; s.Hold(0.6); s.Slide(0.35, 0, 0.5); s.Slide(0.03, 0, 0.12); s.P.Look = new(1800, 540); s.Slide(0.05, 0, 0.25); Assert.True(s.P.Jumps == before + 1, $"arriving {i}"); var had = s.P.Jumps;
            // From a real round: nearly there, the head has not turned, but its point is 900 px off. The hand is left alone.
            s.P.Look = new(s.Cursor.X + 900, s.Cursor.Y); s.Hold(0.4); s.Pinch(); s.Hold(0.8); s.Slide(0.25, 0, 0.4); Assert.True(s.P.Jumps == had, $"nearly there {i}");
            // Dragging never jumps, or a file would land where the owner only glanced.
            s.Hold(0.5); s.Left = 0.6; s.Tick(); s.Left = 1; s.Hold(0.1); s.P.Look = new(-1800, 540); s.Slide(-0.6, 0, 0.6); Assert.True(s.Down); Assert.True(s.P.Jumps == had, $"drag {i}");
            s.Left = 0.3; s.Tick(); s.Left = 0; s.Hold(0.3);
        }
    }

    /// <summary>The owner has two monitors and had to wave the arm across the air.</summary>
    [Fact]
    public void TwoMonitorsNeedLittleMovement()
    {
        RectD desk = new(-1920, 0, 3840, 1080); var travel = new List<double>(); var times = new List<double>(); int hit = 0, n = 200;
        for (var i = 0; i < n; i++)
        {
            var s = Ready(i, desk); s.Noise = 1.5; s.Shake = 0.5; s.Lose = 0.02; s.Cursor = new(1700, 540); s.Tick();
            PointD t = new(-1700 + s.R.Next(300), s.R.Next(100, 980));
            times.Add(s.Reach(t, 9)); travel.Add(s.Travel); s.Acts.Clear(); s.Pinch(); s.Hold(0.3);
            var d = s.Acts.Where(a => a.A.Kind == HandActKind.LeftDown).ToList();
            if (d.Count == 1 && Math.Abs(d[0].A.At.X - t.X) <= 15 && Math.Abs(d[0].A.At.Y - t.Y) <= 15) hit++;
        }
        travel.Sort(); times.Sort();
        log.WriteLine($"across two monitors: {travel[n / 2]:0.0} hands of movement (most {travel[^1]:0.0}), {times[n / 2]:0.00}s, 30px buttons hit {hit}/{n}");
        Assert.True(travel[n / 2] < 3, $"{travel[n / 2]}"); Assert.True(hit >= 0.95 * n, $"{hit}");
    }

    [Fact]
    public void ASmallCorrectionAfterAMissMovesTheNextClick()
    {
        for (var i = 0; i < 50; i++)
        {
            var s = Ready(i); s.Pinch(); s.Slide(0.08, 0, 0.2); s.Hold(0.15); s.Pinch();
            var d = s.Acts.Where(a => a.A.Kind == HandActKind.LeftDown).ToList();
            Assert.Equal(2, d.Count); Assert.True(d[1].A.At.X - d[0].A.At.X > 8, $"{d[1].A.At.X - d[0].A.At.X}");
        }
    }

    [Fact]
    public void AHandAtRestLeavesThePointerStill()
    {
        double worst = 0;
        for (var i = 0; i < 50; i++)
        {
            var s = Ready(i); var c = s.Cursor;
            for (var k = 0; k < 300; k++) { s.Tick(); worst = Math.Max(worst, Math.Max(Math.Abs(s.Cursor.X - c.X), Math.Abs(s.Cursor.Y - c.Y))); }
        }
        log.WriteLine($"most the pointer drifted in 10 s: {worst:0.0}px");
        Assert.True(worst < 0.5, $"{worst}");
    }

    [Fact]
    public void NoClicksWhileTheHandDoesOtherThings()
    {
        int wrong = 0; double minutes = 0;
        for (var i = 0; i < 40; i++)
        {
            var s = Ready(i); s.Lose = 0.05; var from = s.T;
            while (s.T - from < 60)
            {
                switch (s.R.Next(5))
                {
                    case 0: s.Slide(s.Gauss() * 0.8, s.Gauss() * 0.8, 0.4); break;
                    case 1: // a fist and back, thumb folding over the fingers
                        foreach (var q in new[] { 0.7, 0.4, 0.15, 0, 0, 0, 0, 0.3, 0.7, 1 })
                        { s.Index = s.Middle = s.Ring = s.Little = q; s.Left = (1 - q) * 0.9; s.Tick(); }
                        s.Left = 0; break;
                    case 2: // the model sees nonsense in one picture
                        var bad = s.Points(); bad[4] = bad[s.R.Next(2) == 0 ? 8 : 12]; s.Tick(bad); s.Tick(); break;
                    case 3: for (var k = 0; k < 20; k++) s.Tick(gone: true); break;
                    default: s.Ring = s.Little = 0; s.Slide(0, s.Gauss() * 0.4, 0.5); s.Ring = s.Little = 1; s.Hold(0.2); break;
                }
            }
            minutes += (s.T - from) / 60; wrong += s.Count(HandActKind.LeftDown) + s.Count(HandActKind.RightClick);
        }
        log.WriteLine($"wrong clicks in {minutes:0} minutes: {wrong}");
        Assert.Equal(0, wrong);
    }

    [Fact]
    public void AHandPassingByNeverGetsThePointer()
    {
        var s = new Sim(1); s.Hand = new(100, 360);
        s.Slide(8, 0, 0.8);
        Assert.False(s.P.Armed); Assert.Empty(s.Acts);
    }

    [Fact]
    public void ADoubleClickLandsTwiceOnTheSamePoint()
    {
        for (var i = 0; i < 100; i++)
        {
            var s = Ready(i); s.Pinch(); s.Pinch();
            var d = s.Acts.Where(a => a.A.Kind == HandActKind.LeftDown).ToList();
            Assert.Equal(2, d.Count); Assert.Equal(d[0].A.At, d[1].A.At); Assert.True(d[1].T - d[0].T < 0.5);
        }
    }

    /// <summary>As on a touch screen: held still means right-click, and the left button never moves.</summary>
    [Fact]
    public void HoldingAPinchStillRightClicksOnceAndNothingElse()
    {
        for (var i = 0; i < 100; i++)
        {
            var s = Ready(i); s.Noise = 1.2; s.Lose = 0.03; var c = s.Cursor;
            foreach (var q in new[] { 0.3, 0.6, 0.85 }) { s.Left = q; s.Tick(); }
            // The filling ring: rises steadily, is full at the end, and is gone afterwards.
            double ring = 0; var steps = 0; for (var k = 0; k < 48; k++) { s.Tick(); if (s.P.Hold > 0) { Assert.True(s.P.Hold >= ring); ring = s.P.Hold; steps++; } }
            Assert.True(ring > 0.85 && steps > 8, $"{ring} {steps}"); Assert.Equal(0, s.P.Hold);
            s.Left = 0.4; s.Hold(0.1); s.Left = 0; s.Hold(0.4);
            Assert.Equal(1, s.Count(HandActKind.RightClick)); Assert.Equal(1, s.Count(HandActKind.Pressed));
            Assert.Equal(0, s.Count(HandActKind.LeftDown)); Assert.Equal(0, s.Count(HandActKind.LeftUp));
            var at = s.Acts.Single(a => a.A.Kind == HandActKind.RightClick).A.At;
            Assert.True(Math.Abs(at.X - c.X) < 6 && Math.Abs(at.Y - c.Y) < 6);
        }
    }

    /// <summary>The ear hears the pinch at once. The click itself comes when the fingers part.</summary>
    [Fact]
    public void ThePinchIsHeardBeforeItClicks()
    {
        var s = Ready(1); s.Pinch(); s.Hold(0.2);
        var heard = s.Acts.Single(a => a.A.Kind == HandActKind.Pressed); var down = s.Acts.Single(a => a.A.Kind == HandActKind.LeftDown);
        Assert.True(down.T - heard.T is > 0 and < 0.25, $"{down.T - heard.T}");
    }

    /// <summary>From the owner's second lesson: a fist, closing or opening again, clicked twice.</summary>
    [Fact]
    public void FistsNeverClickEvenWhenThumbAndFingerMeetFirst()
    {
        int wrong = 0, n = 0;
        for (var i = 0; i < 100; i++)
        {
            var s = Ready(i); s.Noise = 1.2;
            for (var k = 0; k < 6; k++, n++)
            {
                foreach (var q in new[] { 0.8, 0.55, 0.35, 0.2, 0.1, 0.1, 0.1, 0.1, 0.2, 0.35, 0.6, 0.85, 1 }) { s.Middle = s.Ring = s.Little = q; s.Left = Math.Min(0.92, 1.25 * (1 - q)); s.Tick(); }
                s.Left = 0; s.Hold(0.5);
            }
            wrong += s.Acts.Count(a => a.A.Kind is HandActKind.Pressed or HandActKind.LeftDown or HandActKind.RightClick);
        }
        log.WriteLine($"{n} fists: {wrong} wrong clicks"); Assert.Equal(0, wrong);
    }

    /// <summary>From the owner's third lesson: a hand held a little bent pinched clearly, and nothing happened.</summary>
    [Fact]
    public void ASlightlyBentHandStillClicks()
    {
        var clicks = 0;
        for (var i = 0; i < 100; i++)
        {
            var s = Ready(i); (s.Middle, s.Ring, s.Little) = (0.3, 0.35, 0.65); s.Hold(0.7); s.Acts.Clear();
            s.Pinch(); s.Hold(0.3); if (s.Count(HandActKind.LeftDown) == 1) clicks++;
        }
        log.WriteLine($"slightly bent hand: {clicks} of 100 clicks"); Assert.True(clicks >= 97, $"{clicks}");
    }

    /// <summary>From the owner's fourth lesson: half bent fingers counted as a fist, so nothing moved and nothing clicked.</summary>
    [Fact]
    public void AHalfBentHandPointsAndClicksAndAFistDoesNot()
    {
        for (var i = 0; i < 50; i++)
        {
            var s = Ready(i); (s.Middle, s.Ring, s.Little) = (0.35, 0.3, 0.35); s.Hold(0.5); var c = s.Cursor;
            s.Slide(0.5, 0, 0.5); s.Hold(0.3); Assert.True(s.Cursor.X - c.X > 100, $"{s.Cursor.X - c.X}");
            s.Acts.Clear(); s.Pinch(); s.Hold(0.3); Assert.Equal(1, s.Count(HandActKind.LeftDown));
            s.Index = s.Middle = s.Ring = s.Little = 0; s.Hold(0.3); c = s.Cursor; s.Slide(0.5, 0, 0.5); Assert.Equal(c, s.Cursor);
        }
    }

    /// <summary>The same lesson: the hand shifts a little while holding, and the fingers loosen for a picture. Still a right-click.</summary>
    [Fact]
    public void AHoldThatShiftsALittleIsStillARightClick()
    {
        var right = 0;
        for (var i = 0; i < 100; i++)
        {
            var s = Ready(i); s.Noise = 1.2; var push = 0;
            foreach (var q in new[] { 0.4, 0.8, 0.88 }) { s.Left = q; s.Hand = new(s.Hand.X, s.Hand.Y + 0.035 * Sim.Size); s.Tick(); push++; }
            for (var k = 0; k < 26; k++) { s.Left = k is 9 or 17 ? 0.7 : 0.86; s.Hand = new(s.Hand.X + 0.0015 * Sim.Size, s.Hand.Y); s.Tick(); }
            if (s.Count(HandActKind.RightClick) == 1 && s.Count(HandActKind.LeftDown) == 0) right++;
        }
        log.WriteLine($"holds that shift a little: {right} of 100 right-clicks"); Assert.True(right >= 95, $"{right}");
    }

    /// <summary>From 24,960 simulated clicks with the owner's recorded pinches: the hand pushes before the fingers visibly close.</summary>
    [Fact]
    public void AHandThatPushesBeforeItPinchesStillClicksWhereItRested()
    {
        double worst = 0;
        for (var i = 0; i < 100; i++)
        {
            var s = Ready(i); s.Slide(0.5, 0, 0.5); s.Hold(0.35); var aim = s.Cursor;
            foreach (var push in new[] { 0.02, 0.03, 0.04, 0.03 }) { s.Hand = new(s.Hand.X, s.Hand.Y + push * Sim.Size); s.Tick(); }
            s.Pinch(twitch: 0.08); s.Hold(0.2);
            var d = s.Acts.Single(a => a.A.Kind == HandActKind.LeftDown).A.At; worst = Math.Max(worst, Math.Max(Math.Abs(d.X - aim.X), Math.Abs(d.Y - aim.Y)));
        }
        log.WriteLine($"pushed before the pinch: furthest click {worst:0.0}px from the aim"); Assert.True(worst <= 8, $"{worst}");
    }

    [Fact]
    public void TheCallSignCallsOnceAndOnlyThat()
    {
        for (var i = 0; i < 60; i++)
        {
            var s = Ready(i); s.Noise = 1.2; var c = s.Cursor; s.Acts.Clear();
            s.Index = s.Middle = s.Ring = 0; s.Little = 1; s.Hold(0.25); Assert.Equal(0, s.Count(HandActKind.Call));
            s.Slide(0.3, 0, 1.5); Assert.Equal(1, s.Count(HandActKind.Call)); Assert.Equal(0, s.Count(HandActKind.Pressed) + s.Count(HandActKind.LeftDown));
            Assert.True(Math.Abs(s.Cursor.X - c.X) < 12, $"{s.Cursor.X - c.X}");
            s.Index = s.Middle = s.Ring = 1; s.Hold(0.6); s.Index = s.Middle = s.Ring = 0; s.Hold(0.8); Assert.Equal(2, s.Count(HandActKind.Call));
            // A fist, an open hand, scrolling and pinching never call.
            s.Acts.Clear(); s.Little = 0; s.Hold(0.8); s.Index = s.Middle = 1; s.Slide(0, 0.3, 0.8); s.Ring = s.Little = 1; s.Hold(1); s.Pinch(); s.Hold(0.4); Assert.Equal(0, s.Count(HandActKind.Call));
        }
    }

    /// <summary>An even movement of the hand is an even movement of the pointer, also with an uneven camera.</summary>
    [Fact]
    public void ThePointerDoesNotJerk()
    {
        var uneven = new List<double>();
        for (var i = 0; i < 60; i++)
        {
            var s = Ready(i); s.Noise = 1.3; s.Shake = 0.5; s.Cursor = new(300, 540); s.Tick(); var steps = new List<double>(); var was = s.Cursor.X;
            for (var k = 0; k < 24; k++) { s.Hand = new(s.Hand.X + 0.025 * Sim.Size, s.Hand.Y); s.Tick(); if (k >= 9) steps.Add(s.Cursor.X - was); was = s.Cursor.X; }
            var mean = steps.Average(); uneven.Add(Math.Sqrt(steps.Average(x => (x - mean) * (x - mean))) / mean);
        }
        log.WriteLine($"steps differ by {uneven.Average() * 100:0}% in an even movement"); Assert.True(uneven.Average() < 0.35, $"{uneven.Average()}");
    }

    [Fact]
    public void ANearMissClicksTheButtonBeside()
    {
        RectD ok = new(100, 100, 80, 24), next = new(200, 100, 80, 24);
        Assert.Null(ClickHelp.Choose(new(120, 110), [ok, next], 14));            // on it: the click stays
        Assert.True(ok.Contains(ClickHelp.Choose(new(120, 96), [ok, next], 14)!.Value));
        Assert.True(next.Contains(ClickHelp.Choose(new(196, 112), [ok, next], 14)!.Value));
        Assert.Null(ClickHelp.Choose(new(190, 112), [ok, next], 14));            // halfway: nobody can know
        Assert.Null(ClickHelp.Choose(new(120, 80), [ok, next], 14));             // too far away
        Assert.Null(ClickHelp.Choose(new(120, 80), [], 14));

        // The whole way: a click 5 px beside the button lands on it. A drag from there starts where it was.
        var s = Ready(3); var b = new RectD(s.Cursor.X + 5, s.Cursor.Y - 12, 60, 24); s.P.Help = at => ClickHelp.Choose(at, [b], 14);
        s.Pinch(); s.Hold(0.2); Assert.True(b.Contains(s.Acts.Single(a => a.A.Kind == HandActKind.LeftDown).A.At));
        var d = Ready(3); d.P.Help = s.P.Help; var c = d.Cursor;
        foreach (var q in new[] { 0.4, 0.8, 1, 1 }) { d.Left = q; d.Tick(); }
        d.Slide(0, 0.8, 0.8); Assert.False(b.Contains(d.Acts.Single(a => a.A.Kind == HandActKind.LeftDown).A.At));
    }

    /// <summary>A person who pushes the hand as far as they are used to, sees where the pointer went, and pushes again.</summary>
    [Theory]
    [InlineData(0.4), InlineData(0.7), InlineData(1.0)]
    public void ThePointerSpeedLearnsWhatTheHandMeans(double speed)
    {
        var s = Ready(11, new RectD(-1920, 0, 3840, 1080)); s.P.Speed = speed; var before = new List<double>(); var after = new List<double>();
        // What this hand is used to: pixels for one hand size.
        const double Used = 700; var landed = 0;
        double Reach(double tx)
        {
            // Within one reach people notice a wild pointer and push less or more. The next reach starts from habit again.
            double first = -1, from = Math.Abs(tx - s.Cursor.X), used = Used;
            for (var push = 0; push < 14 && Math.Abs(tx - s.Cursor.X) > 9; push++)
            {
                double want = (tx - s.Cursor.X) / used * (1 + 0.08 * s.Gauss()); var n = Math.Max(7, (int)(6 + 9 * Math.Sqrt(Math.Abs(want))));
                double done = 0, was = s.Cursor.X; for (var i = 1; i <= n; i++) { double u = (double)i / n, to = want * u * u * u * (10 - 15 * u + 6 * u * u); s.Hand = new(s.Hand.X + (to - done) * Sim.Size, s.Hand.Y); done = to; s.Tick(); }
                s.Hold(0.16); if (Math.Abs(want) > 0.03) used = Math.Clamp(0.4 * used + 0.6 * Math.Abs(s.Cursor.X - was) / Math.Abs(want), 150, 6000);
                if (push == 0) first = Math.Abs(tx - s.Cursor.X) / from;
            }
            if (Math.Abs(tx - s.Cursor.X) < 12) landed++;
            s.Pinch(); s.Hold(0.15); return first;
        }
        for (var i = 0; i < 160; i++)
        {
            var e = Reach((i % 2 == 0 ? 500 : -500) + s.R.Next(-250, 250));
            if (i < 12) before.Add(e); if (i >= 130) after.Add(e);
        }
        log.WriteLine($"start speed {speed}: the first push missed by {before.Average() * 100:0}% of the way, after 130 clicks by {after.Average() * 100:0}%, {landed} of 160 landed ({s.P.Gains.Reaches} learned, factors {string.Join(" ", s.P.Gains.Factors.Select(f => $"{f:0.0}"))})");
        // It gets better, or stays good, and never takes away how far the owner chose to go.
        Assert.True(after.Average() < Math.Max(0.2, before.Average()), $"{before.Average()} {after.Average()}"); Assert.True(landed >= 150, $"{landed}");
        Assert.InRange(s.P.Gains.Level, HandGain.LevelLow * 0.9, HandGain.LevelHigh * 1.05);
        // What it learned must not make a resting hand shake the pointer.
        s.Noise = 1.5; s.Shake = 0.5; s.Hold(0.5); var rest = s.Cursor; double drift = 0;
        for (var k = 0; k < 120; k++) { s.Tick(); drift = Math.Max(drift, Math.Abs(s.Cursor.X - rest.X)); }
        Assert.True(drift < 12, $"drift {drift}");
        var copy = new HandGain(); copy.Load(s.P.Gains.Factors); Assert.Equal(s.P.Gains.Factors, copy.Factors);
        copy.Reset(); copy.Load([double.NaN]); Assert.All(copy.Factors, f => Assert.Equal(1, f));
    }

    [Fact]
    public void ADragSurvivesLostPicturesAndMoves()
    {
        double least = 1e9, most = 0;
        for (var i = 0; i < 100; i++)
        {
            var s = Ready(i); s.Lose = 0.1; var c = s.Cursor;
            foreach (var q in new[] { 0.4, 0.8, 1, 1, 1 }) { s.Left = q; s.Tick(); }
            // Counted from the moment the drag began: what the pointer does for each bit of hand.
            double from = double.NaN, hand = 0;
            for (var k = 0; k < 30; k++) { s.Slide(1 / 30.0, 0, 0.034); if (s.Down && double.IsNaN(from)) (from, hand) = (s.Cursor.X, s.Hand.X); }
            var each = (s.Cursor.X - from) / ((s.Hand.X - hand) / Sim.Size);
            least = Math.Min(least, each); most = Math.Max(most, each);
            Assert.Equal(0, s.Count(HandActKind.LeftUp)); Assert.True(s.Cursor.X - c.X > 0);
            foreach (var q in new[] { 0.6, 0.2, 0, 0, 0 }) { s.Left = q; s.Tick(); }
            s.Hold(0.2);
            Assert.Equal(1, s.Count(HandActKind.LeftDown)); Assert.Equal(1, s.Count(HandActKind.LeftUp));
        }
        log.WriteLine($"a drag moved {least:0} to {most:0}px for each hand of movement");
        Assert.True(least > 0.75 * most, $"{least} {most}");
    }

    [Fact]
    public void TheButtonNeverStaysDown()
    {
        var s = Ready(1); s.Left = 0.6; s.Tick(); s.Left = 1; s.Slide(0.5, 0, 0.5); Assert.True(s.Down);
        for (var k = 0; k < 12; k++) s.Tick(gone: true);
        Assert.False(s.Down); Assert.False(s.P.Armed);

        var y = Ready(2); y.Left = 0.6; y.Tick(); y.Left = 1; y.Slide(0.5, 0, 0.5); Assert.True(y.Down);
        Assert.Contains(y.P.Yield(y.T), a => a.Kind == HandActKind.LeftUp);
        y.Down = false; var c = y.Cursor; y.Left = 0; y.Slide(1, 0, 0.5);
        Assert.Equal(c, y.Cursor);
    }

    [Fact]
    public void AnOpenHandStaysOutWhileTheOwnerTypes()
    {
        var s = Ready(5);
        for (var k = 0; k < 20; k++) { s.P.Yield(s.T); s.Hold(0.1); Assert.False(s.P.Armed); }
        s.Hold(0.6); Assert.False(s.P.Armed);
        s.Hold(0.8); Assert.True(s.P.Armed);
    }

    [Fact]
    public void AClickLandsWhereTheOwnerAimedThoughThePinchPushesTheHand()
    {
        double worst = 0;
        for (var i = 0; i < 100; i++)
        {
            var s = Ready(i); s.Slide(0.5, 0, 0.5); s.Hold(0.3); var aim = s.Cursor;
            s.Pinch(twitch: 0.25);
            var d = s.Acts.Single(a => a.A.Kind == HandActKind.LeftDown).A.At;
            worst = Math.Max(worst, Math.Max(Math.Abs(d.X - aim.X), Math.Abs(d.Y - aim.Y)));
        }
        log.WriteLine($"furthest a click fell from its aim: {worst:0.0}px");
        Assert.True(worst <= 6, $"{worst}");
    }

    /// <summary>From a real round: a relaxed hand keeps thumb and finger 0.3 to 0.45 apart and drifts. That made wrong clicks and stuck buttons.</summary>
    [Fact]
    public void ARelaxedHandDriftsWithoutClickingAndItsClicksEnd()
    {
        int wrong = 0, clicks = 0; double longest = 0;
        for (var i = 0; i < 60; i++)
        {
            var s = Ready(i); s.Lose = 0.02; s.Noise = 1.5; double rest = 0.6;
            for (var k = 0; k < 600; k++) { rest = Math.Clamp(rest + 0.012 * s.Gauss(), 0.52, 0.84); s.Left = rest; s.Hand = new(s.Hand.X + s.Gauss(), s.Hand.Y); s.Tick(); }
            wrong += s.Count(HandActKind.LeftDown); s.Acts.Clear();
            s.Left = 0.5; s.Hold(0.4);
            foreach (var q in new[] { 0.65, 0.85, 1, 1, 0.9, 0.7, 0.6, 0.6, 0.6, 0.6, 0.6 }) { s.Left = q; s.Tick(); }
            var d = s.Acts.Where(a => a.A.Kind == HandActKind.LeftDown).ToList(); var u = s.Acts.Where(a => a.A.Kind == HandActKind.LeftUp).ToList();
            if (d.Count == 1 && u.Count == 1) { clicks++; longest = Math.Max(longest, u[0].T - d[0].T); }
        }
        log.WriteLine($"relaxed hand: {wrong} wrong clicks in 20 minutes, {clicks} of 60 real clicks, longest press {longest:0.00}s");
        Assert.Equal(0, wrong); Assert.True(clicks >= 58, $"{clicks}"); Assert.True(longest < 0.35, $"{longest}");
    }

    /// <summary>From real rounds: half the clicks on the dot were quick taps the camera never saw closed, or small pinches from a relaxed hand.</summary>
    [Fact]
    public void QuickTapsAndSmallPinchesClickOnce()
    {
        int taps = 0, small = 0, opened = 0, n = 200;
        for (var i = 0; i < n; i++)
        {
            var s = Ready(i); s.Noise = 1.2; s.Left = 0.45; s.Hold(0.7); s.Acts.Clear();
            foreach (var q in new[] { 0.62, 0.76, 0.55, 0.45, 0.45, 0.45 }) { s.Left = q; s.Tick(); }
            s.Hold(0.4); if (s.Count(HandActKind.LeftDown) == 1 && !s.Down) taps++;

            var r = Ready(i); r.Noise = 1.2; r.Left = 0.72; r.Hold(0.8); r.Acts.Clear();
            foreach (var q in new[] { 0.78, 0.85, 0.88, 0.88, 0.8, 0.72, 0.7 }) { r.Left = q; r.Tick(); }
            r.Hold(0.4); if (r.Count(HandActKind.LeftDown) == 1 && !r.Down) small++;

            // Only opening the fingers is no click.
            var o = Ready(i); o.Noise = 1.2; for (var q = 0.4; q < 0.78; q += 0.007) { o.Left = q; o.Tick(); } o.Hold(0.5); o.Acts.Clear(); o.Left = 0.3; o.Hold(0.4); opened += o.Count(HandActKind.LeftDown);
        }
        log.WriteLine($"quick taps {taps}/{n}, small pinches {small}/{n}, clicks from opening {opened}");
        Assert.True(taps >= 0.95 * n, $"taps {taps}"); Assert.True(small >= 0.85 * n, $"small {small}"); Assert.Equal(0, opened);
    }

    /// <summary>Aiming with nearly closed fingers, as people do: the pinch is only a small step. And moving about like that clicks nothing.</summary>
    [Fact]
    public void AfterAimingASmallStepClicksAndMovingAboutDoesNot()
    {
        int clicks = 0, n = 200, wrong = 0; double minutes = 0;
        for (var i = 0; i < n; i++)
        {
            var s = Ready(i); s.Noise = 1; s.Left = 0.67; s.Slide(0.6, 0, 0.5); s.Hold(0.6); s.Acts.Clear();
            foreach (var q in new[] { 0.72, 0.78, 0.79, 0.79, 0.78, 0.72, 0.67 }) { s.Left = q; s.Tick(); }
            s.Hold(0.3); if (s.Count(HandActKind.LeftDown) == 1 && !s.Down) clicks++;
        }
        for (var i = 0; i < 60; i++)
        {
            var s = Ready(i); s.Noise = 1; double rest = 0.6, way = 1, from = s.T;
            while (s.T - from < 20)
            {
                var go = s.R.Next(20, 70);
                for (var k = 0; k < go; k++)
                {
                    rest = Math.Clamp(rest + 0.008 * s.Gauss(), 0.5, 0.72); s.Left = rest;
                    if (k < 12) s.Hand = new(s.Hand.X + way * 5, s.Hand.Y); s.Tick();
                }
                way = -way;
            }
            minutes += (s.T - from) / 60; wrong += s.Count(HandActKind.LeftDown);
        }
        log.WriteLine($"small step after aiming: {clicks}/{n} clicks; moving about with relaxed fingers: {wrong} wrong in {minutes:0} minutes");
        Assert.True(clicks >= 0.9 * n, $"{clicks}"); Assert.True(wrong <= 1, $"wrong {wrong}");
    }

    /// <summary>From the owner's lesson: touching fingers measure 0.17 to 0.26, never zero.</summary>
    [Fact]
    public void FingersThatTouchButDoNotMeasureZeroStillClick()
    {
        int clicks = 0, other = 0, n = 200;
        for (var i = 0; i < n; i++)
        {
            var s = Ready(i); s.Noise = 1.2; s.Left = 0.55; s.Hold(0.7); s.Acts.Clear();
            foreach (var q in new[] { 0.6, 0.72, 0.78, 0.785, 0.78, 0.65, 0.55 }) { s.Left = q; s.Tick(); }
            s.Hold(0.3); if (s.Count(HandActKind.LeftDown) == 1 && !s.Down) clicks++; other += s.Count(HandActKind.RightClick);
        }
        log.WriteLine($"touch that measures 0.24: {clicks}/{n} clicks, right-clicks instead {other}");
        Assert.True(clicks >= 0.95 * n, $"{clicks}"); Assert.Equal(0, other);
    }

    [Fact]
    public void TwoBadPicturesAroundAGapAreNotAPinch()
    {
        foreach (var finger in new[] { 8, 12 })
        {
            var s = Ready(6);
            var bad = s.Points(); bad[4] = bad[finger];
            s.Tick(bad); s.Tick(gone: true); s.Tick(bad); s.Hold(0.3);
            Assert.Equal(0, s.Count(HandActKind.LeftDown) + s.Count(HandActKind.RightClick));
        }
    }

    [Fact]
    public void AFistMovesTheHandWithoutThePointer()
    {
        var s = Ready(3); s.Index = s.Middle = s.Ring = s.Little = 0; s.Hold(0.2);
        var c = s.Cursor; s.Slide(-1.5, 0, 0.6);
        Assert.Equal(c, s.Cursor);
    }

    [Fact]
    public void TwoFingersScrollAndDoNotMove()
    {
        var s = Ready(4); s.Ring = s.Little = 0; s.Hold(0.2); var c = s.Cursor;
        s.Slide(0, -1, 0.6);
        Assert.Equal(c, s.Cursor); Assert.True(s.Acts.Where(a => a.A.Kind == HandActKind.Wheel).Sum(a => a.A.Wheel) > 600);
    }

    [Fact]
    public void TheGlideArrivesBeforeTheNextPicture()
    {
        var g = new HandGlide(); g.Reset(new(0, 0)); g.Aim(new(100, 0), 1);
        Assert.InRange(g.At(1.014).X, 40, 60); Assert.Equal(100, g.At(1.033).X);
    }
}
