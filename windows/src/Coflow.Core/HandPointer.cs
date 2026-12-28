namespace Coflow.Core;

/// <summary>One camera picture's hand: 21 points in picture pixels, already mirrored, in the order the hand models use.</summary>
public readonly record struct HandFrame(double Time, IReadOnlyList<PointD>? Points);

/// <summary>Pressed: a pinch was seen. Nothing is clicked yet, but the owner should hear it at once.</summary>
/// Call: the call sign, thumb and little finger out, held for a moment.
public enum HandActKind { Move, Pressed, LeftDown, LeftUp, RightClick, Wheel, Call }

/// <summary>What lies under the resting pointer. Unknown: the app does not say, so nothing may be concluded from it.</summary>
public enum HandPlace { Unknown, Target, Nothing }

/// <summary>What the mouse should do. At is where the pointer is for it. Wheel is in Windows wheel units.</summary>
public readonly record struct HandAct(HandActKind Kind, PointD At, int Wheel = 0);

/// <summary>
/// Turns hand positions into mouse actions. No camera and no Windows calls, so every rule can be tested.
/// Open hand moves. Thumb and index: a short pinch clicks when it ends, moving while pinched drags, holding still right-clicks,
/// as on a touch screen. Two fingers up scroll, a fist lets go.
/// When it is not sure it does nothing: a missed move costs a moment, a wrong click costs trust.
/// </summary>
public sealed class HandPointer
{
    // Distances are in hand sizes (wrist to middle knuckle), so they hold near and far from the camera.
    // A relaxed hand keeps thumb and finger only 0.3 to 0.45 apart and drifts closer, so distance alone is no pinch:
    // a pinch also closes by itself (Fell), and it ends when the fingers part again (Part), not at a fixed distance.
    /// <summary>A hand must be held open and calm this long before it gets the pointer. A hand on its way to a cup does not.</summary>
    /// <summary>A hand that holds a pinch sinks and drifts, slowly. What it moved is forgotten at this pace (seconds), so only a movement that is meant starts a drag.</summary>
    public double Drift { get => T.Drift; set => T.Drift = value; }
    /// <summary>Faster than this (hands a second) it is no drift, and nothing is forgotten.</summary>
     private double heldPace;
    /// <summary>Smaller shifts than this are the camera's noise, not the hand.</summary>
    /// <summary>
    /// How long a still pinch is held for a right-click. Real clicks are often held for long: of the owner's first 40 on small dots, 12 lasted
    /// 0.7 to 1.8 seconds, and with 0.7 here every one of those was heard as a click and then opened a menu instead.
    /// </summary>
    public double LongPress { get => T.LongPress; set => T.LongPress = value; }
    /// <summary>How long the call sign is held. Long enough that a hand on its way to a fist never calls.</summary>
    private const double CallTime = 0.4;
    private double callFrom = double.NaN, callSeen = double.NegativeInfinity; private bool called;
    /// <summary>Pixels between two pictures that still count as resting.</summary>
    /// <summary>
    /// In a fist the other fingers fold (by 0.3 and more) or are folded (below 0.95). In a pinch they stay as they are, and in
    /// real use that is often half bent, so bent alone is no reason to ignore a click. A hand that just was a fist is still opening.
    /// </summary>
    private bool FingersOut => fists.Count > 0 && fists.Min(q => q.Straight) >= T.Fist && fists.Where(q => fists[^1].Time - q.Time <= 0.45).Max(q => q.Straight) - fists[^1].Straight < T.Folding;

    /// <summary>
    /// How far the other three fingertips are from their own knuckles, in hand sizes, over the last moment. Bent or straight, they stay
    /// where they are in a pinch. In a fist they fold in together with thumb and index finger, which then rest on each other like a long press.
    /// </summary>
    private readonly List<(double Time, double Out)> folds = new(); private double before = 1;
    /// <summary>How far apart the fingers were before the pinch, and for how many pictures they have been loose now.</summary>
    private double apart = 1, softly = double.NaN, letGoAt = double.NegativeInfinity, since; private int loose;
    /// <summary>Why the last closing of the fingers was no click. For the checks.</summary>
    public string Why { get; private set; } = "";
    private double Unfolded => folds.Count == 0 ? 1 : folds[^1].Out;
    private double Most(double now) { var most = 0.0; foreach (var f in folds) if (now - f.Time <= 0.5) most = Math.Max(most, f.Out); return most; }
    private bool FoldingNow(double now) => Unfolded < T.Kept * Most(now);

    private enum Pose { Rest, Move, Scroll }

    private readonly record struct Past(double Time, PointD At, double Left, double Right, HandPlace On = HandPlace.Unknown, PointD Where = default);

    /// <summary>The One Euro filter: steady when slow, quick when fast.</summary>
    private struct Euro
    {
        private double x, v; private bool on;
        private static double A(double cut, double dt) => 1 / (1 + 1 / (2 * Math.PI * cut * dt));
        public double Next(double raw, double dt)
        {
            if (!on) { on = true; x = raw; return x; }
            v += A(1.5, dt) * ((raw - x) / dt - v);
            x += A(1.3 + 4 * Math.Abs(v), dt) * (raw - x);
            return x;
        }
    }

    private readonly RectD bounds;
    private bool jumped; private PointD lastMove;
    private readonly List<Past> past = new();
    private readonly List<(double Time, double Left, double Right)> gaps = new();
    private Euro fx, fy;
    private PointD at, hand, sum, slacked, lastDown, held;
    private bool tracked, left, right, drag;
    private double seen = double.NegativeInfinity, last = double.NegativeInfinity, quiet = double.NegativeInfinity, calm = double.NaN, size, wheel;
    private double beforeLeft = 9, lastDownAt = double.NegativeInfinity;
    private Pose mode, next; private int count, missed; private PointD ahead, went;

    /// <summary>All the limits, in one place, so they can be trained.</summary>
    public HandTuning T { get; }
    public HandPointer(RectD bounds, HandTuning? tuning = null) { this.bounds = bounds; T = tuning ?? new(); }

    /// <summary>The owner's own choice of how little to move: 1 is normal, 2 is twice as far for the same movement.</summary>
    public double Speed { get; set; } = 1;
    /// <summary>What the owner's own reaches taught about speed.</summary>
    public HandGain Gains { get; } = new();
    /// <summary>Moves a click that just misses a button onto it. Asked only for clicks, never for drags.</summary>
    public Func<PointD, PointD?>? Help { get; set; }
    /// <summary>The network that tells pinch, open hand and fist apart by how they move. Null: the rules decide alone.</summary>
    public HandSense? Sense { get; set; }
    /// <summary>How sure the network must be that the fingers met: over a button, where nobody knows, and over nothing.</summary>
    public (double Button, double Unknown, double Nothing) Sureness { get; set; } = (0.5, 0.65, 0.8);
    private bool wasOpen; private int sure;

    /// <summary>What is under the pointer. A pinch over a button means a click; the same fingers over nothing usually mean nothing.</summary>
    public Func<PointD, HandPlace>? Place { get; set; }
    /// <summary>Over a button the fingers may stay this much further apart, if they closed quickly: this share of their gap within a quarter second.</summary>
    /// <summary>Over nothing a pinch has to be held this long before it counts.</summary>
    private double maybe = double.NaN; private PointD maybeAim;
    /// <summary>A fingertip is outside the picture and only guessed: no new pinch from that. One that is held goes on.</summary>
    public bool Cut { get; set; }

    /// <summary>
    /// Closing the fingers moves the hand, and most missed clicks are made in that moment. So the last 0.4 seconds vote: if the pointer
    /// was on a button for a good part of them, that button was meant, also when the pinch itself pushed it off. After Qiu et al. 2026,
    /// where it cut misses from 33 to 10 percent. Their rule ignores empty places; here a button needs a real share, or a pinch in mid-air
    /// that brushed one would click it.
    /// </summary>
    private PointD? Voted(double now)
    {
        PointD? on = null; int all = 0, hits = 0;
        foreach (var q in past) if (now - q.Time <= 0.4) { all++; if (q.On == HandPlace.Target) { hits++; on = q.Where; } }
        return all >= 5 && hits >= T.Vote * all && D(on!.Value, at) <= 90 ? on : null;
    }

    /// <summary>The fingers came close over a button and parted again, and nothing happened. The same again right after is meant.</summary>
    private double triedAt = double.NegativeInfinity; private PointD triedOn;
    private void Tried(double now, double closed)
    {
        var n = gaps.Count; if (n < 6) return;
        double g = gaps[n - 1].Left, g1 = gaps[n - 2].Left, g2 = gaps[n - 3].Left;
        if (g1 <= g2 && g > g1 + 0.03 && g1 < closed + T.NearMiss && gaps.Where(q => now - q.Time <= 0.4).Max(q => q.Left) - g1 >= T.Fell) (triedAt, triedOn) = (now, at);
    }
    private readonly List<HandGain.Moment> reach = new();
    private readonly List<(double Time, double Straight)> fists = new();
    private bool sent; private double pressedAt, deepest, lastTogether;
    /// <summary>This pinch is only a step down from the resting gap: it still has to prove itself.</summary>
    private bool unsure; private double sureBelow;
    /// <summary>Only a small squeeze of fingers that rest almost closed. It counts when they are back where they rested.</summary>
    private bool dip; private int backUp; private double dipRest;
    /// <summary>Where the click of a pinch that is not proven yet will go. Until then nothing moves, sounds or lights up: the sound is a promise.</summary>
    private PointD meantAt;
    /// <summary>How near the owner's fingers came in their last clicks, and what is usual.</summary>
    private readonly Queue<(double Near, double Resting)> own = new(); private const double Usual = 0.17; private double restGap = 1;

    /// <summary>The hand's speed, evened out.</summary>
    private double paced;
    /// <summary>The hand lies on the desk under a camera. It comes to point and for nothing else, and its fingers are half bent.</summary>
    public bool OnDesk { get; set; }
    /// <summary>
    /// The middle, ring and little fingertips steer instead of the palm. With the elbow resting a palm goes hardly 2 cm up and
    /// down, but fingers that stretch and curl go about 7. Not the index finger: a pinch moves it twice as much as the others.
    /// The palm still tells whether the hand rests, drags or scrolls.
    /// </summary>
    public bool Fingers { get; set; }
    private Euro qx, qy; private PointD palmSum, palmSlacked, steer; private bool unfolding; private double unfoldFrom;

    /// <summary>Folding the fingers into a fist moved the pointer too. This is where it was before they began to fold.</summary>
    private PointD BeforeFold()
    {
        var i = fists.Count - 1; var top = i;
        for (; i >= 0 && fists[i].Straight > fists[top].Straight - 0.06; i--) if (fists[i].Straight > fists[top].Straight + 0.02) top = i;
        var when = fists[top].Time; var best = at; var near = double.PositiveInfinity;
        foreach (var q in past) if (Math.Abs(q.Time - when) < near) { near = Math.Abs(q.Time - when); best = q.At; }
        return best;
    }

    /// <summary>The fingers still come out of a fist: that is no steering.</summary>
    private bool Unfolds(double now)
    {
        if (!unfolding) return false;
        var then = fists.FindLast(q => now - q.Time >= 0.09);
        if (now - unfoldFrom > 0.6 || now - unfoldFrom > 0.05 && then.Time > 0 && Math.Abs(fists[^1].Straight - then.Straight) < 0.05) unfolding = false;
        return unfolding;
    }

    /// <summary>The hand has the pointer.</summary>
    public bool Armed { get; private set; }
    public bool Holding => left && !unsure;
    /// <summary>The fingers may be pinching. Not shown: it may still be nothing.</summary>
    public bool Maybe => left && unsure;
    /// <summary>How far a still pinch is on its way to a right-click: 0 to 1. Starts a moment after the pinch, so a plain click never shows it.</summary>
    public double Hold => left && !unsure && !drag && last - pressedAt > HoldShows && deepest < LeftTouch + 0.13 ? Math.Clamp((last - pressedAt - HoldShows) / (LongPress - HoldShows), 0.01, 1) : 0;
    private double HoldShows => LongPress - 0.46;

    /// <summary>The owner typed or moved the real mouse: the hand gives way at once.</summary>
    public IReadOnlyList<HandAct> Yield(double now, double seconds = 0.8)
    {
        quiet = Math.Max(quiet, now + seconds);
        return LetGo();
    }

    private List<HandAct> LetGo()
    {
        var acts = new List<HandAct>();
        if (left && sent) acts.Add(new(HandActKind.LeftUp, at));
        reach.Clear(); fists.Clear(); sent = false;
        left = right = drag = Armed = tracked = false;
        calm = double.NaN; mode = next = Pose.Rest; count = 0; wheel = 0; ahead = went = default; missed = 0; jumped = false;
        beforeLeft = 9; maybe = double.NaN; folds.Clear();
        past.Clear(); gaps.Clear(); ways.Clear();
        return acts;
    }

    /// <summary>The last pinch was a tap that is over already. And how far apart the fingers rested before it.</summary>
    private bool tapped; private double rested, travelled = double.NegativeInfinity;
    private readonly List<(double Time, PointD At)> ways = new();

    /// <summary>The hand is aiming, not travelling. Clicks are made at rest, so small signs count only then.</summary>
    private bool Still(double now)
    {
        var from = ways.FindIndex(w => now - w.Time <= 0.25);
        return from >= 0 && ways.Count - from >= 4 && ways[^1].Time - ways[from].Time > 0.12 && D(ways[from].At, ways[^1].At) < T.StillBy;
    }

    /// <summary>What the camera measures when this owner's fingers really touch: it is not zero, and it differs from hand to hand. Learned in the lesson.</summary>
    public double LeftTouch { get => T.LeftTouch; set => T.LeftTouch = value; }

    /// <summary>The fingers closed on purpose: near now, clearly wider a moment ago, and not just one odd picture.</summary>
    private bool Pinched(double now, Func<(double Time, double Left, double Right), double> gap, double closed, double strict)
    {
        var n = gaps.Count;
        if (n < 3) return false;
        tapped = false; rested = 1; unsure = dip = false;
        double g = gap(gaps[n - 1]), g1 = gap(gaps[n - 2]), g2 = gap(gaps[n - 3]);
        if (now - gaps[n - 3].Time > 0.25) return false;
        double Widest(double s) => gaps.Where(q => now - q.Time <= s).Max(gap);
        if (Still(now))
        {
            // How wide they were before the touch. Now does not count: fingers that only open are no tap.
            var before = gaps.Take(n - 2).Where(q => now - q.Time <= 0.4).Select(gap).DefaultIfEmpty(0).Max();
            // A quick tap: the fingers met between two pictures and part again already. They came from far, and in more than one step.
            if (g1 < T.TapNear && g > g1 && g1 < g2 + 0.02 && n > 3 && g2 <= gap(gaps[n - 4]) + 0.08 && before - g1 >= T.TapFell && before - g2 >= 0.35 * (before - g1) && g - g1 >= T.Bounce)
            {
                // Points that jump about everywhere are a hand the model cannot read, not a tap.
                double rough = 0;
                for (var i = Math.Max(1, n - 11); i < n; i++) rough += Math.Abs(gap(gaps[i]) - gap(gaps[i - 1]));
                if (rough <= 3 * (before - g1) + 0.15) { tapped = true; return true; }
            }
            // A small pinch from a relaxed hand: much closer than the fingers were resting just now, twice.
            var rest = gaps.Where(q => now - q.Time is > 0.12 and < 0.6).Select(gap).Order().ToList();
            if (rest.Count >= 4 && n >= 7)
            {
                // While aiming, the fingers rest nearly closed, so a real pinch is a small step down to where they touch: quick, and seen twice.
                var usual = rest[rest.Count / 2]; var wide = gaps.Skip(n - 7).Take(4).Select(gap).Order().ElementAt(1);
                // People move, stop and click. Just after a movement a small sign is enough; a hand that rests for long only drifts.
                var (limit, part, fell, quick) = now - travelled < T.AimTime ? (closed, T.AimPart, T.AimFell, T.AimQuick) : (closed - 0.07, T.SmallPart, T.SmallFell, T.Quick);
                if (g < limit && g1 < limit + 0.03 && g < part * usual && usual - g >= fell && wide - (g + g1) / 2 >= quick) { rested = Math.Max(usual, wide); return true; }
            }
        }
        if (g < strict)
        {
            var closing = g < g1 && g1 < g2 && g1 < strict + 0.25;
            if ((closing || g1 < strict + 0.03) && Widest(0.3) - g >= T.Fell) return true;
            // A slow, careful pinch: the fingers really touch, and stay.
            if (g < T.Touching && g1 < T.Touching && g2 < T.Touching && Widest(1) - g >= Math.Min(T.Fell, 0.2)) return true;
        }
        // Not a touch by its distance, but a clear and quick step down from where these fingers just rested.
        if (g >= T.StepLimit || g1 >= T.StepLimit + 0.05 || n < 7) return false;
        var lately = gaps.Where(q => now - q.Time is > 0.12 and < 0.6).Select(gap).Order().ToList(); if (lately.Count < 4) return false;
        var common = lately[lately.Count / 2]; var fast = 0.0; for (var i = n - 1; i >= 2 && now - gaps[i].Time <= 0.25; i--) fast = Math.Max(fast, (gap(gaps[i - 2]) - gap(gaps[i])) / Math.Max(0.02, gaps[i].Time - gaps[i - 2].Time));
        if (g >= T.StepPart * common || common - g < T.StepFell || fast < T.StepSpeed) return false;
        rested = common; unsure = g >= closed; return true;
    }

    /// <summary>How near the fingers must come right now: to where the rules compare with their resting gap, and by plain distance.</summary>
    private (double Closed, double Strict) Limits(double now, IReadOnlyList<PointD> p, double scale)
    {
        var li = gaps[^1].Left;
        var closed = LeftTouch + T.LeftRoom;
        // What touching fingers measure differs from hand to hand and from camera to camera. After a few clicks it is known. Never near
        // where the same fingers rest, or a relaxed hand would hold the button.
        if (T.Personal > 0 && own.Count >= 5)
        {
            double touch = own.Select(q => q.Near).Order().ElementAt(own.Count / 2), resting = own.Select(q => q.Resting).Order().ElementAt(own.Count / 3);
            closed = Math.Max(closed, Math.Min(closed + T.Personal * Math.Clamp(touch - Usual, 0, 0.1), 0.62 * resting));
        }
        if (T.SwiftEasier > 0 && gaps.Count > 3 && (gaps[^3].Left - li) / Math.Max(0.02, now - gaps[^3].Time) > T.SwiftSpeed) closed += T.SwiftEasier;
        // Doubt makes the plain distance rule stricter, not the rules that compare with where these fingers just rested.
        var strict = closed;
        if (T.SlowStricter > 0)
        {
            var fast = 0.0; for (var i = gaps.Count - 1; i >= 2 && now - gaps[i].Time <= 0.33; i--) fast = Math.Max(fast, (gaps[i - 2].Left - gaps[i].Left) / Math.Max(0.02, gaps[i].Time - gaps[i - 2].Time));
            if (fast < T.SlowSpeed) strict -= T.SlowStricter;
        }
        if (T.ShortStricter > 0 && D(p[5], p[8]) < T.ShortFinger * scale) strict -= T.ShortStricter;
        return (closed, strict);
    }

    /// <summary>A small squeeze of fingers that were resting almost closed, over a button.</summary>
    private bool Dipped(double now)
    {
        var n = gaps.Count; if (T.DipPart <= 0 || n < 9 || !Still(now)) return false;
        double g = gaps[n - 1].Left, g1 = gaps[n - 2].Left; if (g >= T.DipNear || g1 >= T.DipNear) return false;
        var rest = gaps.Where(q => now - q.Time is > 0.12 and < 0.6).Select(q => q.Left).Order().ToList(); if (rest.Count < 8) return false;
        var usual = rest[rest.Count / 2];
        if (Math.Max(g, g1) > T.DipPart * usual || usual - Math.Max(g, g1) < T.DipFell) return false;
        tapped = false; dip = unsure = true; rested = dipRest = usual; backUp = 0; return true;
    }

    /// <summary>Aiming at a button, and the fingers snapped together: a click, also when they do not quite measure as touching.</summary>
    private bool Meaning(double now, double closed)
    {
        var n = gaps.Count;
        if (n < 5 || !Still(now)) return false;
        double g = gaps[n - 1].Left, g1 = gaps[n - 2].Left;
        // Two pictures, and no longer closing: this is as near as they come.
        if (g >= closed + T.Readier || g1 >= closed + T.Readier + 0.04 || g1 - g > 0.05) return false;
        var wide = gaps.Where(q => now - q.Time <= 0.35).Max(q => q.Left);
        tapped = unsure = false; rested = Math.Max(0.4, wide);
        return wide - g >= T.Decisive * wide;
    }

    private static double D(PointD a, PointD b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private PointD Clamp(PointD p) => new(Math.Clamp(p.X, bounds.MinX, bounds.MaxX - 1), Math.Clamp(p.Y, bounds.MinY, bounds.MaxY - 1));

    /// <summary>Screen pixels for one hand size of movement. Slow is for small buttons, fast is for crossing the screen.</summary>
    internal double Gain(double speed)
    {
        // The faster the hand, the further each bit of it carries: a slow hand aims, a quick one crosses the desk with a flick.
        // Wider desks (two monitors) get more, only for movements that are meant to travel.
        var t = Math.Clamp((speed - 0.12) / 2.4, 0, 1);
        var far = 3300 * Math.Clamp(bounds.Width / 3840, 0.6, 1.3) * Speed;
        var near = 240 * Math.Sqrt(Speed);
        return (near + (far - near) * Math.Pow(t, 1.3)) * Gains.At(speed);
    }

    /// <summary>A whole click, on the button if one is right beside.</summary>
    private void Click(List<HandAct> acts)
    {
        var to = Help?.Invoke(at) is { } better ? Clamp(better) : at;
        Gains.Learn(reach, to); reach.Clear();
        if (to != at) { at = to; acts.Add(new(HandActKind.Move, at)); }
        acts.Add(new(HandActKind.LeftDown, at)); acts.Add(new(HandActKind.LeftUp, at));
    }

    /// <summary>Call for every picture, also when no hand was found. Cursor is where the pointer really is.</summary>
    public IReadOnlyList<HandAct> Step(HandFrame frame, PointD cursor)
    {
        var now = frame.Time;
        Why = "";
        Sense?.Next(frame.Points is { Count: 21 } ? frame.Points : null);
        if (now < quiet) return LetGo();
        if (frame.Points is not { Count: 21 } p || p.Any(q => !double.IsFinite(q.X) || !double.IsFinite(q.Y)))
        {
            // One lost picture must not drop a file that is being dragged.
            if (now - seen > T.LostGrace) return LetGo();
            // A single closed picture before a gap proves nothing. Fingers seen on their way to a pinch still count.
            if (left) beforeLeft = 0;
            else if (gaps.Count > 0 && Math.Min(gaps[^1].Left, gaps[^1].Right) < T.Closed + 0.03) gaps.RemoveAt(gaps.Count - 1);
            // One or two lost pictures: the pointer goes on as it went, and what it went ahead is taken off when the hand is back.
            if (!Armed || ++missed > 2 || (left ? !drag : mode != Pose.Move) || D(default, went) < 2) return [];
            var on = Clamp(new(at.X + went.X * 0.8, at.Y + went.Y * 0.8)); ahead = new(ahead.X + on.X - at.X, ahead.Y + on.Y - at.Y); at = on; went = new(went.X * 0.8, went.Y * 0.8);
            return [new(HandActKind.Move, at)];
        }
        // The camera stalled: whatever the hand did meanwhile is unknown.
        if (now - seen > T.LostGrace && (Armed || left)) { var gone = LetGo(); seen = now; return gone; }
        var dt = Math.Clamp(now - last, 0.005, 0.1);
        last = seen = now;

        var scale = D(p[0], p[9]);
        if (scale < 1) return [];
        size = size == 0 || !Armed ? scale : size + 0.1 * (scale - size);
        PointD palm = new((p[0].X + p[5].X + p[9].X + p[13].X + p[17].X) / 5, (p[0].Y + p[5].Y + p[9].Y + p[13].Y + p[17].Y) / 5);
        PointD tips = Fingers ? new((p[12].X + p[16].X + p[20].X) / 3, (p[12].Y + p[16].Y + p[20].Y) / 3) : palm;
        double sx = 0, sy = 0, ax = 0, ay = 0;
        if (tracked)
        {
            ax = (palm.X - hand.X) / size; ay = (palm.Y - hand.Y) / size; sx = (tips.X - steer.X) / size; sy = (tips.Y - steer.Y) / size;
            // No hand leaps like that from one picture to the next. Once is a misread picture and is left out; twice is where the hand is now.
            if (!jumped && Armed && missed == 0 && Math.Sqrt((ax - lastMove.X) * (ax - lastMove.X) + (ay - lastMove.Y) * (ay - lastMove.Y)) > T.Leap * Math.Max(1, dt * 30)) { jumped = true; return []; }
            lastMove = jumped ? new(ax / 2, ay / 2) : new(ax, ay); jumped = false;
            // The model jumped to another hand or a face.
            if (Math.Sqrt(ax * ax + ay * ay) > 1.2 || Math.Sqrt(sx * sx + sy * sy) > 1.2) sx = sy = ax = ay = 0;
        }
        else { fx = default; fy = default; qx = default; qy = default; sum = slacked = palmSum = default; }
        hand = palm; steer = tips;
        palmSum = new(palmSum.X + ax, palmSum.Y + ay);
        PointD rest = new(qx.Next(palmSum.X, dt), qy.Next(palmSum.Y, dt));
        sum = new(sum.X + sx, sum.Y + sy);
        PointD smooth = new(fx.Next(sum.X, dt), fy.Next(sum.Y, dt));
        if (!tracked) { slacked = smooth; palmSlacked = rest; tracked = true; }
        var was = mode;

        bool Up(int tip, int mid, double by) => D(p[0], p[tip]) > by * D(p[0], p[mid]);
        bool index = Up(8, 6, 1.12), middle = Up(12, 10, 1.12), ring = Up(16, 14, 1.12);
        // A relaxed hand is half bent and still points. Only fingers that are really folded let go, or scroll with the other two out.
        var pose = Up(16, 14, T.Folded) || Up(20, 18, T.Folded) ? Pose.Move : index && middle ? Pose.Scroll : Pose.Rest;
        // The call sign. The three middle fingers are folded, so it is no pointing hand, and the pointer stays where it is.
        var calling = !left && !Up(8, 6, 1.0) && !Up(12, 10, 1.0) && !Up(16, 14, 1.0) && Up(20, 18, 1.15) && D(p[4], p[5]) > 0.55 * scale;
        if (calling) pose = Pose.Rest;
        callFrom = calling ? double.IsNaN(callFrom) ? now : callFrom : double.NaN;
        // A hand that shows it need not have the pointer first. Once per sign: it has to end before it counts again.
        if (!calling && now - callSeen > 0.3) called = false; if (calling) callSeen = now;
        if (calling && !called && now - callFrom >= CallTime) { called = true; reach.Clear(); past.Clear(); return [new(HandActKind.Call, at)]; }
        count = pose == next ? count + 1 : 1;
        next = pose;
        if (!left && count >= 3 && mode != next) { mode = next; wheel = 0; }

        var lastFold = Unfolded; folds.Add((now, (D(p[12], p[9]) + D(p[16], p[13]) + D(p[20], p[17])) / 3 / Math.Max(scale, 1.6 * D(p[5], p[17])))); folds.RemoveAll(q => now - q.Time > 0.8);
        double li = D(p[4], p[8]) / scale, ri = D(p[4], p[12]) / scale;
        var wasLeft = beforeLeft;
        beforeLeft = li;
        // Fingers do not leap apart and back within one picture. Only between steady pictures: near another misread one nobody knows which is right.
        if (T.Spike > 0 && gaps.Count > 2 && now - gaps[^3].Time < 0.18 && Math.Abs(gaps[^3].Left - gaps[^2].Left) < 0.12 && Math.Abs(li - gaps[^2].Left) < 0.12 && gaps[^1].Left - Math.Max(gaps[^2].Left, li) > T.Spike) gaps[^1] = gaps[^1] with { Left = Math.Max(gaps[^2].Left, li) };
        gaps.Add((now, li, ri)); gaps.RemoveAll(q => now - q.Time > 1);
        ways.Add((now, rest)); ways.RemoveAll(q => now - q.Time > 0.5);
        if (ways.Count > 4 && !Still(now)) travelled = now;
        double Out(int tip, int mid) => D(p[0], p[tip]) / Math.Max(1, D(p[0], p[mid]));
        fists.Add((now, (Out(12, 10) + Out(16, 14) + Out(20, 18)) / 3)); fists.RemoveAll(q => now - q.Time > 0.8);

        if (!Armed)
        {
            var open = OnDesk ? pose == Pose.Move && Up(8, 6, 1.0) && Up(12, 10, 1.0) && li > T.Relaxed : index && middle && ring && li > T.Relaxed && ri > T.Relaxed;
            var speed = Math.Sqrt(ax * ax + ay * ay) / dt;
            if (!open || speed > T.ArmSpeed) { calm = double.NaN; return []; }
            if (double.IsNaN(calm)) calm = now;
            if (now - calm < (OnDesk ? 0.2 : T.ArmTime)) return [];
            Armed = true; mode = was = Pose.Move; at = Clamp(cursor); slacked = smooth; palmSlacked = rest; unfolding = Fingers; unfoldFrom = now;
            past.Clear();
        }
        // Something else moved the pointer.
        if (!left && D(cursor, at) > 3) { at = Clamp(cursor); past.Clear(); reach.Clear(); }

        // How far the hand moved, less the noise.
        double ox = smooth.X - slacked.X, oy = smooth.Y - slacked.Y, off = Math.Sqrt(ox * ox + oy * oy);
        double mx = 0, my = 0;
        if (off > T.Slack) { var k = (off - T.Slack) / off; mx = ox * k; my = oy * k; }
        slacked = new(slacked.X + mx, slacked.Y + my);
        double nx = rest.X - palmSlacked.X, ny = rest.Y - palmSlacked.Y, no = Math.Sqrt(nx * nx + ny * ny);
        if (no > T.Slack) { nx *= (no - T.Slack) / no; ny *= (no - T.Slack) / no; } else nx = ny = 0;
        palmSlacked = new(palmSlacked.X + nx, palmSlacked.Y + ny);
        // Thirty pictures a second make the hand's speed uneven, and a pointer that follows every bit of that feels jerky. It gathers
        // speed over a few pictures and loses it almost at once, so stopping stays exact.
        var pace = Math.Sqrt(mx * mx + my * my) / dt; paced += (pace > paced ? 0.45 : 0.8) * (pace - paced);
        var gain = Gain(paced);

        missed = 0;
        var acts = new List<HandAct>(); var under = HandPlace.Unknown; var where = at;
        void Go(PointD to) { to = Clamp(to); if (to != at) { at = to; acts.Add(new(HandActKind.Move, at)); } }
        void Glide(double gx, double gy) { went = new(gx, gy); Go(new(at.X + gx - ahead.X, at.Y + gy - ahead.Y)); ahead = default; }

        if (Fingers && !left && was != mode)
        {
            if (was == Pose.Move) { Go(BeforeFold()); past.Clear(); reach.Clear(); }
            else if (mode == Pose.Move) { unfolding = true; unfoldFrom = now; }
        }

        // It was a hand on its way into a fist, not a pinch. Nothing was sent yet, so nothing happened.
        if (left && !sent && (Sense is { } f ? f.Folded > 0.6 : Unfolded < T.Kept * before && lastFold < (T.Kept + 0.05) * before)) { left = drag = false; rested = 1; gaps.RemoveRange(0, gaps.Count - 1); past.Clear(); reach.Clear(); return acts; }
        if (left)
        {
            // One odd picture does not let go: the fingers must have parted in two.
            // Letting go has a limit of its own, well above where these fingers touch: halfway to how far apart they were before.
            var part = deepest + Math.Clamp(T.LetGoShare * (apart - deepest), T.LetGoLeast, T.LetGoRoom);
            loose = (Sense is { } g ? g.Pinched < 0.35 : li > part) ? loose + 1 : 0; if (loose == 0) lastTogether = now;
            // Many people part them only a little, and then rest. Not far, but it lasts: that is letting go too.
            if (Sense is null && li > deepest + Math.Max(T.SoftLeast, T.SoftShare * (apart - deepest))) { if (double.IsNaN(softly)) softly = now; } else softly = double.NaN;
            if (!double.IsNaN(softly) && now - softly >= T.SoftTime) loose = 9;
            // The steadied gap decides: one shaky picture must not turn a resting hand into a held button.
            if (unsure && (dip ? li < T.Touching && wasLeft < T.Touching : deepest < sureBelow - 0.02)) { unsure = dip = false; Go(meantAt); acts.Add(new(HandActKind.Pressed, at)); }
            // It turned out to be a plain pinch: then it is heard now, and ends like one.
            if (dip)
            {
                var (rest0, limits) = (rested, Limits(now, p, scale)); var clear = Pinched(now, q => q.Left, limits.Closed, limits.Strict) && !unsure; tapped = false;
                if (clear) { apart = Math.Max(apart, gaps.Where(q => now - q.Time <= 0.6).Max(q => q.Left)); Go(meantAt); acts.Add(new(HandActKind.Pressed, at)); } else { dip = unsure = true; rested = rest0; }
            }
            // The small squeeze is over when they are back where they rested, twice.
            if (dip) { backUp = li >= dipRest - 0.01 ? backUp + 1 : 0; loose = backUp >= 2 ? 9 : 0; }
            // They stay where they went, and that is not touching: a hand that relaxed. Nothing was sent, so nothing happened.
            if (unsure && loose == 0 && (now - pressedAt > (dip ? T.DipTime : T.StepTime) || dip && !Still(now))) { left = drag = unsure = dip = false; rested = 1; var after = pressedAt + 0.12; gaps.RemoveAll(q => q.Time < after); past.Clear(); reach.Clear(); return acts; }
            // Something is being carried: fingers that only flicker keep it, fingers that really open are far apart at once or stay apart.
            if (now - pressedAt < T.Glitch && loose < 3) { }
            else if (Sense is { } y ? loose >= (drag ? 3 : 2) || y.Pinched < 0.12 : loose >= (drag ? 3 : 2) || li > part + T.LetGoFlick && wasLeft > part - 0.02)
            {
                if (drag) { Go(Before(now, q => q.Left, opening: true)); acts.Add(new(HandActKind.LeftUp, at)); reach.Clear(); }
                else if (loose < 9 && lastTogether - pressedAt < T.FlashTime && ways.Find(w => w.Time >= pressedAt - 0.15) is var from && D(from.At, rest) > T.FlashFar) reach.Clear();
                else { if (unsure) { unsure = dip = false; Go(meantAt); acts.Add(new(HandActKind.Pressed, at)); } Click(acts); }
                // Fingers wobble as they part. Only what they do from here on can be the next click.
                gaps.RemoveRange(0, gaps.Count - 1);
                left = drag = sent = false; mode = Pose.Move; next = Pose.Move; count = 0; letGoAt = now; since = li; own.Enqueue((deepest, restGap)); if (own.Count > 15) own.Dequeue();
                past.Clear();
                return acts;
            }
            // The first moment is the pinch itself, which pushes the hand. A drag is what the hand does after it.
            if (now - pressedAt > 0.2) { heldPace += 0.3 * (Math.Sqrt(nx * nx + ny * ny) / dt - heldPace); var keep = drag ? 1 : Math.Exp(-dt / Drift * Math.Clamp((T.Drifting - heldPace) / 0.2, 0, 1)); held = new(held.X * keep + nx, held.Y * keep + ny); }
            // How close the fingers stay on average: a single loose picture must not end a hold.
            deepest += (li < deepest ? 0.4 : li < part && double.IsNaN(softly) ? 0.12 : 0) * (li - deepest);
            var moved = Math.Sqrt(held.X * held.X + held.Y * held.Y);
            // A quick click with a moving hand is still a click.
            if (!drag && !unsure && moved > T.DragStart) { drag = sent = true; acts.Add(new(HandActKind.LeftDown, at)); }
            else if (drag) Glide(mx * gain, my * gain);
            // Held still, with the fingers really together all along.
            else if (now - pressedAt >= LongPress && (Sense is { } w ? w.Pinched > 0.6 : deepest < LeftTouch + 0.13))
            {
                acts.Add(new(HandActKind.RightClick, at)); left = false; right = true; reach.Clear();
            }
        }
        else if (right)
        {
            // The menu is open. Nothing moves until the fingers part, so it opens under a quiet pointer.
            if (Sense is { } c ? c.Pinched < 0.3 : li > Math.Max(T.Relaxed, LeftTouch + T.Part) && wasLeft > T.Relaxed) { right = false; past.Clear(); gaps.RemoveRange(0, gaps.Count - 1); }
        }
        else if (mode == Pose.Move)
        {
            where = at; var place = under = Place?.Invoke(at) ?? HandPlace.Unknown;
            // The fingers met, says the network, and they were apart since the last time.
            bool Met()
            {
                if (Sense is not { } n) return false;
                if (n.Pinched < 0.3) wasOpen = true;
                var need = place switch { HandPlace.Target => Sureness.Button, HandPlace.Nothing => Sureness.Nothing, _ => Sureness.Unknown };
                sure = n.Pinched >= need ? sure + 1 : 0;
                if (!wasOpen || sure < (n.Pinched >= 0.5 + need / 2 ? 1 : 2)) return false;
                tapped = false; rested = 1; wasOpen = false; sure = 0; return true;
            }
            var (closed, strict) = Limits(now, p, scale);
            IReadOnlyList<HandAct> Press(PointD aim)
            {
                if (now - lastDownAt < T.DoubleClick && D(aim, lastDown) < 8) aim = lastDown;
                if (place != HandPlace.Target && Voted(now) is { } meant) aim = meant;
                // On a button now, and on none back there: the owner just steered onto it. Going back would undo that and miss it.
                else if (place == HandPlace.Target && aim != at && past.FindLast(q => q.At == aim).On != HandPlace.Target) aim = at;
                triedAt = double.NegativeInfinity; if (tapped) unsure = false; if (!unsure) dip = false;
                if (unsure) meantAt = aim; else { Go(aim); acts.Add(new(HandActKind.Pressed, at)); }
                lastDown = Clamp(aim); lastDownAt = pressedAt = now; maybe = double.NaN;
                if (tapped) { Click(acts); gaps.RemoveRange(0, gaps.Count - 1); }
                else { var calm = gaps.Where(q => now - q.Time is > 0.12 and < 0.6).Select(q => q.Left).Order().ToList(); restGap = calm.Count > 0 ? calm[calm.Count / 2] : 1; left = true; sureBelow = closed; loose = 0; softly = double.NaN; deepest = li; lastTogether = now; apart = gaps.Where(q => now - q.Time <= 0.6).Select(q => q.Left).DefaultIfEmpty(1).Max(); drag = sent = false; held = default; if (place != HandPlace.Nothing) before = Most(now); }
                past.Clear();
                return acts;
            }
            // A pinch over nothing waits here: it counts when the fingers stay together, and is forgotten when they part or fold.
            if (!double.IsNaN(maybe))
            {
                if (Sense is { } m ? m.Pinched < 0.4 : li > closed + 0.1 && wasLeft > closed + 0.1 || !FingersOut || Unfolded < T.Kept * before) maybe = double.NaN;
                else if (now - maybe >= T.Meant && (Sense is not null || li < closed + 0.04)) { tapped = false; return Press(maybeAim); }
                else return acts;
            }
            // A closing fist also brings the thumb to the index finger, and so does one that opens. The other fingers tell.
            var easier = place == HandPlace.Target && now - triedAt > 0.1 && now - triedAt < T.Again && D(at, triedOn) < 80 ? T.Easier : 0;
            since = Math.Max(since, T.WobbleTwice > 0 ? Math.Min(li, wasLeft) : li); var wobble = now - letGoAt < T.WobbleTime && since - li < T.WobbleWide;
            if (li < closed) Why = Cut ? "edge" : wobble ? "wobble" : !FingersOut ? "other fingers" : FoldingNow(now) ? "folding" : "gap";
            if (!Cut && !wobble && (Sense is not null ? Met() : FingersOut && !FoldingNow(now) && (Pinched(now, q => q.Left, closed + easier, strict + easier) || place == HandPlace.Target && (Meaning(now, closed) || Dipped(now)))))
            {
                // Pinching pushes the hand, so the click goes where the pointer was before the fingers moved.
                var aim = Before(now, q => q.Left, opening: false);
                if (place != HandPlace.Nothing) return Press(aim);
                if (!tapped) { maybe = now; maybeAim = aim; before = Most(now); }
                return acts;
            }
            if (place == HandPlace.Target) Tried(now, closed);
            // Changing shape: the palm's place means nothing until the new shape is clear.
            if (pose == Pose.Move && !Unfolds(now))
            {
                var near = 1.0;
                // The fingers are snapping shut: this movement is the pinch pushing the hand, not the owner steering.
                if (li < wasLeft - 0.1 && wasLeft < 8) near = 0.05;
                Glide(mx * gain * near, my * gain * near);
                reach.Add(new(near < 1 ? 0 : Math.Sqrt(mx * mx + my * my) / dt, at));
                if (reach.Count > 150) reach.RemoveAt(0);
            }
        }
        else if (mode == Pose.Scroll && pose == Pose.Scroll)
        {
            reach.Clear();
            wheel -= ny * 1100;
            var n = (int)(wheel / 40) * 40;
            if (n != 0) { wheel -= n; acts.Add(new(HandActKind.Wheel, at, n)); }
        }
        else reach.Clear();
        past.Add(new(now, at, li, ri, under, where));
        past.RemoveAll(q => now - q.Time > 0.75);
        return acts;
    }

    /// <summary>Where the pointer was just before the fingers began to close (or, for a drop, to open).</summary>
    private PointD Before(double now, Func<Past, double> gap, bool opening)
    {
        var best = at; var began = past.Count - 1;
        var edge = opening ? double.PositiveInfinity : double.NegativeInfinity;
        double first = past.Count > 0 ? gap(past[^1]) : 0; var level = 0;
        for (var i = past.Count - 1; i >= 0; i--)
        {
            var g = gap(past[i]);
            // Going back in time the gap grows until the pinch began. A small wobble does not end the search.
            if (opening ? g > edge + 0.04 : g < edge - 0.04) break;
            if (opening ? g < edge - 0.04 : g > edge + 0.04) { edge = g; best = past[i].At; began = i; level = 0; }
            // The gap no longer changes: the fingers had not started yet. Looking further back would undo the owner's last correction.
            else if (++level >= 2 && Math.Abs(edge - first) > 0.1) break;
        }
        // The hand often starts to push before the fingers visibly close. People stop before they click, so if the pointer rested
        // just before, that is the place. If it never rested, it was still being steered and the start of the pinch counts.
        if (!opening)
            for (var i = began; i >= 2 && past[began].Time - past[i].Time <= 0.3; i--)
                if (D(past[i].At, past[i - 1].At) < T.RestStep && D(past[i - 1].At, past[i - 2].At) < T.RestStep)
                {
                    if (D(past[i].At, at) <= 220) return past[i].At;
                    break;
                }
        // A long way back means the hand was travelling on purpose, not twitching.
        return D(best, at) <= 90 ? best : at;
    }
}

/// <summary>Fills in the pointer's way between two camera pictures, so 30 pictures a second do not look like 30 jumps.</summary>
public sealed class HandGlide
{
    private PointD from, to; private double start;
    private const double Time = 0.028;
    public void Reset(PointD p) { from = to = p; start = double.NegativeInfinity; }
    public void Aim(PointD p, double now) { from = At(now); to = p; start = now; }
    public PointD At(double now)
    {
        var t = Math.Clamp((now - start) / Time, 0, 1);
        return new(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t);
    }
}
