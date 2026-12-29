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
    private bool FingersOut
    {
        get
        {
            if (fists.Count == 0) return false; var end = fists[^1]; double least = double.PositiveInfinity, most = double.NegativeInfinity;
            foreach (var q in fists) { if (end.Time - q.Time <= T.FistTime) least = Math.Min(least, q.Straight); if (end.Time - q.Time <= T.FoldTime) most = Math.Max(most, q.Straight); }
            return least >= T.Fist * Seen && most - end.Straight < T.Folding;
        }
    }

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
    /// <summary>
    /// The other fingers became another shape while thumb and index finger came nearer: a hand that lets go of something, or becomes a claw. In a
    /// pinch they stay as they are. Until the hand has settled in its new shape, where the fingers rested before says nothing.
    /// </summary>
    private double reshapedAt = double.NegativeInfinity;
    private bool Reshaped(double now) { if (T.Reshape <= 0) return false; double least = double.PositiveInfinity, most = 0; foreach (var f in folds) if (now - f.Time <= 0.35) { least = Math.Min(least, f.Out); most = Math.Max(most, f.Out); } if (most - least > T.Reshape) reshapedAt = now; return now - reshapedAt < 0.6; }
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
    /// <summary>
    /// The same network beside the rules: they decide, and it is asked. Below Agree it does not believe a pinch, and until it does nothing is heard and
    /// nothing clicks. Above Alone, twice, it is sure of one that the rules did not see.
    /// </summary>
    public HandSense? Second { get; set; }
    // Clear is the same as Agree for a hand at rest: there the rules know better how loosely this owner pinches.
    public (double Agree, double Alone, double Clear) SecondSure { get; set; } = (0.2, 2, 0);
    private double doubtLimit; private bool doubted, apartSince; private int surely;
    private bool SecondMet() { if (Second is not { } n) return false; if (n.Pinched < 0.3) apartSince = true; surely = n.Pinched >= SecondSure.Alone ? surely + 1 : 0; if (!apartSince || surely < 2) return false; tapped = unsure = dip = false; rested = 1; return true; }
    /// <summary>How sure the network must be that the fingers met: over a button, where nobody knows, and over nothing.</summary>
    public (double Button, double Unknown, double Nothing) Sureness { get; set; } = (0.5, 0.65, 0.8);
    private bool wasOpen; private int sure; private double shownAt = double.NaN;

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
        if (g1 <= g2 && g > g1 + 0.03 && g1 < closed + T.NearMiss && Widest(now, 0.4) - g1 >= T.Fell) (triedAt, triedOn) = (now, at);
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
        if (T.FoldExact > 0)
        {
            // Fingers that steer curl as well, only slower. Back over the quick part of the fold, and there it began.
            var quickest = 0.0; for (var k = i; k > 0 && fists[i].Time - fists[k].Time <= 0.4; k--) quickest = Math.Max(quickest, Fold(k));
            while (i > 0 && Fold(i) < 0.6 * quickest) i--; while (i > 0 && Fold(i) > 0.3 * quickest) i--; top = i;
        }
        else
        for (; i >= 0 && fists[i].Straight > fists[top].Straight - 0.06; i--) if (fists[i].Straight > fists[top].Straight + 0.02) top = i;
        var when = fists[top].Time; var best = at; var near = double.PositiveInfinity;
        foreach (var q in past) if (Math.Abs(q.Time - when) < near) { near = Math.Abs(q.Time - when); best = q.At; }
        return best;
    }

    /// <summary>How fast the other fingers folded up to this picture.</summary>
    private double Fold(int i) => (fists[i - 1].Straight - fists[i].Straight) / Math.Max(0.01, fists[i].Time - fists[i - 1].Time);

    /// <summary>The fingers still come out of a fist: that is no steering.</summary>
    private bool Unfolds(double now)
    {
        if (!unfolding) return false;
        (double Time, double Straight) then = default; for (var i = fists.Count - 1; i >= 0; i--) if (now - fists[i].Time >= 0.09) { then = fists[i]; break; }
        if (now - unfoldFrom > 0.6 || now - unfoldFrom > 0.05 && then.Time > 0 && Math.Abs(fists[^1].Straight - then.Straight) < 0.05) unfolding = false;
        return unfolding;
    }

    /// <summary>
    /// How straight this hand's open fingers look, as the camera sees them. From the front of the hand or from above the wrist they look half
    /// folded when they are not, so what counts as a fist goes by this and not by one number for every angle.
    /// </summary>
    private double open = 1.2;
    private double Seen => T.AngleKnown > 0 ? Math.Clamp(open / 1.2, Math.Min(1, T.AngleLeast), 1) : 1;

    /// <summary>The hand has the pointer.</summary>
    public bool Armed { get; private set; }
    public bool Holding => left && !unsure && !leapt && !doubted;
    /// <summary>The fingers may be pinching. Not shown: it may still be nothing.</summary>
    public bool Maybe => left && (unsure || leapt || doubted);
    /// <summary>How far a still pinch is on its way to a right-click: 0 to 1. Starts a moment after the pinch, so a plain click never shows it.</summary>
    public double Hold => left && !unsure && !drag && last - pressedAt > HoldShows && deepest < Together ? Math.Clamp((last - pressedAt - HoldShows) / (LongPress - HoldShows), 0.01, 1) : 0;
    private double HoldShows => LongPress - 0.46;
    /// <summary>What a hold needs: fingers that really touch, as far as is known for this owner.</summary>
    private double Together => T.OwnRoom > 0 && own.Count >= 5 ? Math.Min(LeftTouch + 0.13, Widely + T.OwnRoom + 0.03) : LeftTouch + 0.13;
    /// <summary>How far apart the owner's fingers were in the widest of their usual touches.</summary>
    private double Widely { get { Know(); return widely; } }
    private double usually, widely, restly; private bool known;
    private void Know() { if (known || own.Count == 0) return; var near = own.Select(q => q.Near).Order().ToArray(); (usually, widely) = (near[near.Length / 2], near[near.Length * 4 / 5]); restly = own.Select(q => q.Resting).Order().ElementAt(own.Count / 3); known = true; }
    private void Learn(double near) { own.Enqueue((near, restGap)); if (own.Count > 15) own.Dequeue(); known = false; }
    /// <summary>The furthest apart the fingers were in this last time.</summary>
    private double Widest(double now, double seconds) { var most = double.NegativeInfinity; for (var i = gaps.Count - 1; i >= 0 && now - gaps[i].Time <= seconds; i--) most = Math.Max(most, gaps[i].Left); return most; }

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
        left = right = drag = Armed = tracked = leapt = doubted = false;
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
        var from = 0; while (from < ways.Count && now - ways[from].Time > 0.25) from++; if (from == ways.Count) return false;
        return ways.Count - from >= T.StillCount && ways[^1].Time - ways[from].Time > 0.12 && D(ways[from].At, ways[^1].At) < T.StillBy;
    }

    /// <summary>What the camera measures when this owner's fingers really touch: it is not zero, and it differs from hand to hand. Learned in the lesson.</summary>
    public double LeftTouch { get => T.LeftTouch; set => T.LeftTouch = value; }

    /// <summary>How far apart the fingers were just now, before anything that may be a pinch began, from near to far. Asked by many rules for one picture, so it is kept.</summary>
    private List<double> Lately(double now)
    {
        if (now == latelyAt && latelyOf == gaps.Count) return lately; lately.Clear(); foreach (var q in gaps) if (now - q.Time is > 0.12 and < 0.6) lately.Add(q.Left); lately.Sort(); (latelyAt, latelyOf) = (now, gaps.Count); return lately;
    }
    private readonly List<double> lately = new(); private double latelyAt = double.NaN; private int latelyOf;

    /// <summary>The fingers closed on purpose: near now, clearly wider a moment ago, and not just one odd picture.</summary>
    private bool Pinched(double now, double closed, double strict)
    {
        var n = gaps.Count;
        if (n < 3) return false;
        tapped = false; rested = 1; unsure = dip = false;
        double g = gaps[n - 1].Left, g1 = gaps[n - 2].Left, g2 = gaps[n - 3].Left;
        if (now - gaps[n - 3].Time > 0.25) return false;
        if (T.Lone > 0)
        {
            // The picture before still shows them where they rested: a leap within one picture. Most of those are misread.
            var was = Lately(now);
            if (was.Count >= 4 && was[was.Count / 2] is var level && level - g > 0.12 && g1 > level - 0.25 * (level - g)) return false;
        }
        if (Still(now))
        {
            // How wide they were before the touch. Now does not count: fingers that only open are no tap.
            var before = 0.0; for (var i = n - 3; i >= 0 && now - gaps[i].Time <= 0.4; i--) before = Math.Max(before, gaps[i].Left);
            // A quick tap: the fingers met between two pictures and part again already. They came from far, and in more than one step.
            if (g1 < T.TapNear && g > g1 && g1 < g2 + 0.02 && n > 3 && g2 <= gaps[n - 4].Left + 0.08 && before - g1 >= T.TapFell && (before - g2 >= T.TapShown * (before - g1) || T.TapShown < 0.3 && before - g >= T.TapShown * (before - g1)) && g - g1 >= T.Bounce)
            {
                // Points that jump about everywhere are a hand the model cannot read, not a tap.
                double rough = 0;
                for (var i = Math.Max(1, n - 11); i < n; i++) rough += Math.Abs(gaps[i].Left - gaps[i - 1].Left);
                if (rough <= 3 * (before - g1) + 0.15) { tapped = true; return true; }
            }
            // A small pinch from a relaxed hand: much closer than the fingers were resting just now, twice.
            var rest = Lately(now);
            if (rest.Count >= 4 && n >= 7)
            {
                // While aiming, the fingers rest nearly closed, so a real pinch is a small step down to where they touch: quick, and seen twice.
                var usual = rest[rest.Count / 2]; var wide = NextLeast(gaps[n - 7].Left, gaps[n - 6].Left, gaps[n - 5].Left, gaps[n - 4].Left);
                // People move, stop and click. Just after a movement a small sign is enough; a hand that rests for long only drifts.
                var (limit, part, fell, quick) = now - travelled < T.AimTime ? (closed, T.AimPart, T.AimFell, T.AimQuick) : (closed - 0.07, T.SmallPart, T.SmallFell, T.Quick);
                if (g < limit && g1 < limit + 0.03 && g < part * usual && usual - g >= fell && wide - (g + g1) / 2 >= quick) { rested = Math.Max(usual, wide); return true; }
            }
        }
        if (g < strict)
        {
            var closing = g < g1 && g1 < g2 && g1 < strict + 0.25;
            if ((closing || g1 < strict + 0.03) && Widest(now, 0.3) - g >= T.Fell) return true;
            // A slow, careful pinch: the fingers really touch, and stay.
            if (g < T.Touching && g1 < T.Touching && g2 < T.Touching && Widest(now, 1) - g >= Math.Min(T.Fell, 0.2)) return true;
        }
        // Not a touch by its distance, but a clear and quick step down from where these fingers just rested.
        if (g >= T.StepLimit || g1 >= T.StepLimit + 0.05 || n < 7 || g >= closed && (T.StepStill > 0 && !Still(now) || now - reshapedAt < 0.6)) return false;
        var some = Lately(now); if (some.Count < 4) return false;
        var common = some[some.Count / 2]; var fast = 0.0; for (var i = n - 1; i >= 2 && now - gaps[i].Time <= 0.25; i--) fast = Math.Max(fast, (gaps[i - 2].Left - gaps[i].Left) / Math.Max(0.02, gaps[i].Time - gaps[i - 2].Time));
        if (g >= T.StepPart * common || common - g < T.StepFell || fast < T.StepSpeed) return false;
        rested = common; unsure = g >= closed; return true;
    }

    /// <summary>The second smallest of four.</summary>
    private static double NextLeast(double a, double b, double c, double d) { double lo = Math.Min(a, b), hi = Math.Max(a, b), lo2 = Math.Min(c, d), hi2 = Math.Max(c, d); return Math.Min(Math.Max(lo, lo2), Math.Min(hi, hi2)); }

    /// <summary>How near the fingers must come right now: to where the rules compare with their resting gap, and by plain distance.</summary>
    private (double Closed, double Strict) Limits(double now, IReadOnlyList<PointD> p, double scale)
    {
        var li = gaps[^1].Left;
        var closed = LeftTouch + T.LeftRoom;
        // What touching fingers measure differs from hand to hand and from camera to camera. After a few clicks it is known. Never near
        // where the same fingers rest, or a relaxed hand would hold the button.
        if (T.Personal > 0 && own.Count >= 5)
        {
            Know(); double touch = usually, resting = restly;
            closed = Math.Max(closed, Math.Min(closed + T.Personal * Math.Clamp(touch - Usual, 0, 0.1), 0.62 * resting));
            // Fingers that come much nearer when they touch do not touch yet where others already do. They only rest there.
            if (T.OwnRoom > 0) closed = Math.Min(closed, Math.Max(Widely + T.OwnRoom, 0.16));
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
        var rest = Lately(now); if (rest.Count < 8) return false;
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
        var wide = Widest(now, 0.35);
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

    /// <summary>
    /// The fingers were where they rest in one picture and together in the next. A quick pinch can look like that, and so do one or two misread
    /// pictures. Until it has lasted, nothing is heard and nothing moves, and when they leap back before that, it was nothing.
    /// </summary>
    private bool leapt; private double leapRest, firstApart;
    private bool Leapt(double now)
    {
        if (T.LeapTime <= 0) return false; var some = Lately(now); if (some.Count < 4) return false; var level = some[some.Count / 2]; var i = gaps.Count - 1; var near = gaps[i].Left; if (level - near < 0.12) return false;
        while (i > 0 && gaps[i].Left < (level + near) / 2) i--; leapRest = level - T.LeapWhole * (level - near); return gaps[i].Left > leapRest;
    }

    /// <summary>For the quick double click: how far apart the fingers were since they met, and for how many pictures clearly so.</summary>
    private double peak, lastDeep = 9; private int peaks;
    private void Press2() { lastDownAt = pressedAt = lastTogether = last; loose = peaks = 0; softly = double.NaN; peak = 0; held = default; heldPace = 0; }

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
        if ((Sense ?? Second) is { } network) { network.Next(frame.Points is { Count: 21 } ? frame.Points as PointD[] ?? [.. frame.Points] : null, double.IsNaN(shownAt) ? 0.033 : now - shownAt); shownAt = now; }
        if (now < quiet) return LetGo();
        var p = frame.Points as PointD[] ?? frame.Points?.ToArray() ?? []; var whole = p.Length == 21; for (var i = 0; whole && i < 21; i++) whole = double.IsFinite(p[i].X) && double.IsFinite(p[i].Y);
        if (!whole)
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
        double Long(int tip, int mid) => D(p[0], p[tip]) / Math.Max(1, D(p[0], p[mid])); var straight = Math.Max(Long(16, 14), Long(20, 18));
        if (T.AngleKnown > 0 && Armed && mode == Pose.Move) open += (straight > open ? 0.3 : Math.Min(1, dt / 5)) * (straight - open);
        var pose = straight > T.Folded * Seen ? Pose.Move : (T.AngleKnown > 0 ? Math.Min(Long(8, 6), Long(12, 10)) > Math.Max(0.9, straight + T.TwoOut) : index && middle) ? Pose.Scroll : Pose.Rest;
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

        var lastFold = Unfolded; folds.Add((now, (D(p[12], p[9]) + D(p[16], p[13]) + D(p[20], p[17])) / 3 / Math.Max(scale, 1.6 * D(p[5], p[17])))); while (now - folds[0].Time > 0.8) folds.RemoveAt(0); Reshaped(now);
        double li = D(p[4], p[8]) / scale, ri = D(p[4], p[12]) / scale;
        var wasLeft = beforeLeft;
        beforeLeft = li;
        // Fingers do not leap apart and back within one picture. Only between steady pictures: near another misread one nobody knows which is right.
        if (T.Spike > 0 && gaps.Count > 2 && now - gaps[^3].Time < 0.18 && Math.Abs(gaps[^3].Left - gaps[^2].Left) < 0.12 && Math.Abs(li - gaps[^2].Left) < 0.12 && gaps[^1].Left - Math.Max(gaps[^2].Left, li) > T.Spike) gaps[^1] = gaps[^1] with { Left = Math.Max(gaps[^2].Left, li) };
        gaps.Add((now, li, ri)); while (now - gaps[0].Time > 1) gaps.RemoveAt(0);
        ways.Add((now, rest)); while (now - ways[0].Time > 0.5) ways.RemoveAt(0);
        if (ways.Count > 4 && !Still(now)) travelled = now;
        double Out(int tip, int mid) => D(p[0], p[tip]) / Math.Max(1, D(p[0], p[mid]));
        fists.Add((now, (Out(12, 10) + Out(16, 14) + Out(20, 18)) / 3)); while (now - fists[0].Time > 0.8) fists.RemoveAt(0);

        if (!Armed)
        {
            // Before the pointer is there nobody knows the angle, so on the desk a hand counts as open as soon as it cannot be a fist.
            var least = T.AngleKnown > 0 ? T.AngleOpen : 1.0;
            var ready = OnDesk ? (T.AngleKnown > 0 ? straight > T.AngleOpen : pose == Pose.Move) && Up(8, 6, least) && Up(12, 10, least) && li > T.Relaxed : index && middle && ring && li > T.Relaxed && ri > T.Relaxed;
            var speed = Math.Sqrt(ax * ax + ay * ay) / dt;
            if (!ready || speed > T.ArmSpeed) { calm = double.NaN; return []; }
            if (double.IsNaN(calm)) calm = now;
            if (now - calm < (OnDesk ? 0.2 : T.ArmTime)) return [];
            Armed = true; open = Math.Max(0.8, straight); mode = was = Pose.Move; at = Clamp(cursor); slacked = smooth; palmSlacked = rest; unfolding = Fingers; unfoldFrom = now;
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
            loose = (Sense is { } g ? g.Pinched < 0.35 : li > part) ? loose + 1 : 0; if (loose == 0) lastTogether = now; else if (loose == 1) firstApart = li;
            // Many people part them only a little, and then rest. Not far, but it lasts: that is letting go too.
            if (Sense is null && li > deepest + Math.Max(T.SoftLeast, T.SoftShare * (apart - deepest))) { if (double.IsNaN(softly)) softly = now; } else softly = double.NaN;
            if (!double.IsNaN(softly) && now - softly >= T.SoftTime) loose = 9;
            if (doubted && Second is { } later && later.Pinched >= doubtLimit) { doubted = false; if (!unsure && !leapt) { Go(meantAt); acts.Add(new(HandActKind.Pressed, at)); } }
            if (leapt && now - pressedAt >= T.LeapTime && loose == 0) { leapt = false; if (!unsure && !doubted) { Go(meantAt); acts.Add(new(HandActKind.Pressed, at)); } }
            // The steadied gap decides: one shaky picture must not turn a resting hand into a held button.
            if (unsure && !leapt && !doubted && (dip ? li < T.Touching && wasLeft < T.Touching : deepest < sureBelow - 0.02)) { unsure = dip = false; Go(meantAt); acts.Add(new(HandActKind.Pressed, at)); }
            // It turned out to be a plain pinch: then it is heard now, and ends like one.
            if (dip)
            {
                var (rest0, limits) = (rested, Limits(now, p, scale)); var clear = Pinched(now, limits.Closed, limits.Strict) && !unsure; tapped = false;
                if (clear) { apart = Math.Max(apart, Widest(now, 0.6)); Go(meantAt); acts.Add(new(HandActKind.Pressed, at)); } else { dip = unsure = true; rested = rest0; }
            }
            // The small squeeze is over when they are back where they rested, twice.
            if (dip) { backUp = li >= dipRest - 0.01 ? backUp + 1 : 0; loose = backUp >= 2 ? 9 : 0; }
            // They stay where they went, and that is not touching: a hand that relaxed. Nothing was sent, so nothing happened.
            if (unsure && loose == 0 && (now - pressedAt > (dip ? T.DipTime : T.StepTime) || dip && !Still(now))) { left = drag = unsure = dip = false; rested = 1; var after = pressedAt + 0.12; gaps.RemoveAll(q => q.Time < after); past.Clear(); reach.Clear(); return acts; }
            // A quick double click: they parted, not far, and are together again as near as before. The first click is over and the second one begins.
            if (T.Again2 > 0 && !drag && !unsure && !dip && !leapt && !doubted)
            {
                if (li > peak) { peak = li; peaks = 0; } if (li > deepest + T.Again2) peaks++;
                if (peaks >= 2 && li < deepest + 0.05 && li < peak - T.Again2)
                {
                    Click(acts); Learn(deepest); Press2(); acts.Add(new(HandActKind.Pressed, at)); return acts;
                }
                // Together again: single loose pictures now and then do not add up.
                if (li < deepest + 0.05) (peak, peaks) = (0, 0);
            }
            // Something is being carried: fingers that only flicker keep it, fingers that really open are far apart at once or stay apart.
            if (now - pressedAt < T.Glitch && loose < 3) { }
            else if (Sense is { } y ? loose >= (drag ? 3 : 2) || y.Pinched < 0.12 : loose >= (drag ? 3 : 2) || li > part + T.LetGoFlick && wasLeft > part - 0.02)
            {
                if (drag) { Go(Before(now, q => q.Left, opening: true)); acts.Add(new(HandActKind.LeftUp, at)); reach.Clear(); }
                // Together for a picture or two, and it leapt both ways: misread. A real tap, however quick, is caught halfway on one of them.
                else if (doubted || leapt && firstApart > leapRest) { reach.Clear(); unsure = dip = leapt = doubted = false; rested = 1; left = sent = false; gaps.RemoveRange(0, gaps.Count - 1); past.Clear(); return acts; }
                else if (loose < 9 && lastTogether - pressedAt < T.FlashTime && ways.Find(w => w.Time >= pressedAt - 0.15) is var from && D(from.At, rest) > T.FlashFar) reach.Clear();
                else { if (unsure || leapt) { unsure = dip = leapt = false; Go(meantAt); acts.Add(new(HandActKind.Pressed, at)); } Click(acts); }
                // Fingers wobble as they part. Only what they do from here on can be the next click.
                gaps.RemoveRange(0, gaps.Count - 1);
                left = drag = sent = false; mode = Pose.Move; next = Pose.Move; count = 0; letGoAt = now; since = li; lastDeep = deepest; peaks = Math.Max(peaks, Math.Min(loose, 2)); Learn(deepest);
                past.Clear();
                return acts;
            }
            // The first moment is the pinch itself, which pushes the hand. A drag is what the hand does after it.
            if (now - pressedAt > 0.2) { heldPace += 0.3 * (Math.Sqrt(Fingers && T.TipsCarry > 0 ? Math.Max(mx * mx + my * my, nx * nx + ny * ny) : nx * nx + ny * ny) / dt - heldPace); var keep = drag ? 1 : Math.Exp(-dt / Drift * Math.Clamp((T.Drifting - heldPace) / 0.2, 0, 1)); var (cx, cy) = Fingers && T.TipsCarry > 0 && mx * mx + my * my > nx * nx + ny * ny ? (mx, my) : (nx, ny); held = new(held.X * keep + cx, held.Y * keep + cy); }
            // How close the fingers stay on average: a single loose picture must not end a hold.
            deepest += (li < deepest ? 0.4 : li < part && double.IsNaN(softly) ? 0.12 : 0) * (li - deepest);
            var moved = Math.Sqrt(held.X * held.X + held.Y * held.Y);
            // A quick click with a moving hand is still a click.
            if (!drag && !unsure && !leapt && !doubted && moved > T.DragStart) { drag = sent = true; acts.Add(new(HandActKind.LeftDown, at)); }
            else if (drag) Glide(mx * gain, my * gain);
            // Held still, with the fingers really together all along.
            else if (!doubted && now - pressedAt >= LongPress && (Sense is { } w ? w.Pinched > 0.6 : deepest < Together))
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
                // The second click of a double click goes exactly where the first one went: Windows allows two pixels between them.
                if (now - lastDownAt < T.DoubleClick && D(aim, lastDown) < 12) aim = lastDown;
                else if (place != HandPlace.Target && Voted(now) is { } meant) aim = meant;
                // On a button now, and on none back there: the owner just steered onto it. Going back would undo that and miss it.
                else if (place == HandPlace.Target && aim != at && past.FindLast(q => q.At == aim).On != HandPlace.Target) aim = at;
                triedAt = double.NegativeInfinity; if (tapped) unsure = false; if (!unsure) dip = false;
                leapt = !tapped && Leapt(now); doubted = Second is { } asked && asked.Pinched < (!Still(now) ? SecondSure.Agree : SecondSure.Clear); doubtLimit = !Still(now) ? SecondSure.Agree : SecondSure.Clear; apartSince = false; surely = 0; if (doubted && tapped) { tapped = false; doubted = false; past.Clear(); return acts; } if (unsure || leapt || doubted) meantAt = aim; else { Go(aim); acts.Add(new(HandActKind.Pressed, at)); }
                lastDown = Clamp(aim); lastDownAt = pressedAt = now; maybe = double.NaN;
                if (tapped) { Click(acts); gaps.RemoveRange(0, gaps.Count - 1); }
                else { var calm = Lately(now); restGap = calm.Count > 0 ? calm[calm.Count / 2] : 1; left = true; peak = 0; peaks = 0; sureBelow = closed; loose = 0; softly = double.NaN; deepest = li; lastTogether = now; apart = Widest(now, 0.6); drag = sent = false; held = default; if (place != HandPlace.Nothing) before = Most(now); }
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
            // The second pinch of a double click: right after the first, and as near again. Fingers that only wobble as they part do not come back that far.
            if (li > lastDeep + T.Again2) peaks++;
            if (T.Again2 > 0 && Sense is null && !Cut && now - letGoAt < T.WobbleTime && peaks >= 2 && li < lastDeep + 0.05 && li < since - T.Again2 && wasLeft < since - 0.02 && FingersOut) return Press(lastDown);
            if (!Cut && !wobble && (Sense is not null ? Met() : FingersOut && !FoldingNow(now) && (Pinched(now, closed + easier, strict + easier) || place == HandPlace.Target && (Meaning(now, closed) || Dipped(now)) || SecondMet())))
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
        while (now - past[0].Time > 0.75) past.RemoveAt(0);
        return acts;
    }

    /// <summary>Where the pointer was just before the fingers began to close (or, for a drop, to open).</summary>
    private PointD Before(double now, Func<Past, double> gap, bool opening)
    {
        var best = at; var began = past.Count - 1;
        var edge = opening ? double.PositiveInfinity : double.NegativeInfinity;
        double first = past.Count > 0 ? gap(past[^1]) : 0; var level = 0;
        if (T.BackExact > 0 && !opening)
        {
            // Back over the pictures in which the fingers came closer. A resting gap wavers, and whoever looks further back for a wider one
            // undoes the owner's last correction.
            for (var i = past.Count - 1; i >= 0; i--)
            {
                var g = gap(past[i]); if (g > edge + 0.015) { edge = g; best = past[i].At; began = i; level = 0; } else if (++level >= (edge - first > 0.05 ? 2 : 4)) break;
            }
        }
        else for (var i = past.Count - 1; i >= 0; i--)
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
