namespace Coflow.Core;

/// <summary>One camera picture's hand: 21 points in picture pixels, already mirrored, in the order the hand models use.</summary>
public readonly record struct HandFrame(double Time, IReadOnlyList<PointD>? Points);

/// <summary>Pressed: a pinch was seen. Nothing is clicked yet, but the owner should hear it at once.</summary>
/// Jump: like Move, but far and at once, because the head pointed there.
/// Call: the call sign, thumb and little finger out, held for a moment.
public enum HandActKind { Move, Pressed, LeftDown, LeftUp, RightClick, Wheel, Call, Jump }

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
    private const double Closed = 0.22, Opened = 0.42, Fell = 0.2, Part = 0.13, Relaxed = 0.27;
    /// <summary>A hand must be held open and calm this long before it gets the pointer. A hand on its way to a cup does not.</summary>
    private const double ArmTime = 0.35, ArmSpeed = 1.2;
    private const double LostGrace = 0.3;
    private const double DragStart = 0.09;
    /// <summary>Smaller shifts than this are the camera's noise, not the hand.</summary>
    private const double Slack = 0.006;
    private const double DoubleClick = 0.6;
    private const double LongPress = 0.7;
    /// <summary>How long the call sign is held. Long enough that a hand on its way to a fist never calls.</summary>
    private const double CallTime = 0.4;
    private double callFrom = double.NaN, callSeen = double.NegativeInfinity; private bool called;
    /// <summary>Pixels between two pictures that still count as resting.</summary>
    private const double RestStep = 2.5;
    /// <summary>
    /// In a fist the other fingers fold (by 0.3 and more) or are folded (below 0.95). In a pinch they stay as they are, and in
    /// real use that is often half bent, so bent alone is no reason to ignore a click. A hand that just was a fist is still opening.
    /// </summary>
    private const double Fist = 0.95, Folding = 0.15, Folded = 0.98;
    private bool FingersOut => fists.Count > 0 && fists.Min(q => q.Straight) >= Fist && fists.Where(q => fists[^1].Time - q.Time <= 0.45).Max(q => q.Straight) - fists[^1].Straight < Folding;

    private enum Pose { Rest, Move, Scroll }

    private readonly record struct Past(double Time, PointD At, double Left, double Right);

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
    private readonly List<Past> past = new();
    private readonly List<(double Time, double Left, double Right)> gaps = new();
    private double low;
    private Euro fx, fy;
    private PointD at, hand, sum, slacked, lastDown, held;
    private bool tracked, left, right, drag;
    private double seen = double.NegativeInfinity, last = double.NegativeInfinity, quiet = double.NegativeInfinity, calm = double.NaN, size, wheel;
    private double beforeLeft = 9, lastDownAt = double.NegativeInfinity;
    private Pose mode, next; private int count;

    public HandPointer(RectD bounds) => this.bounds = bounds;

    /// <summary>The owner's own choice of how little to move: 1 is normal, 2 is twice as far for the same movement.</summary>
    public double Speed { get; set; } = 1;
    /// <summary>What the owner's own reaches taught about speed.</summary>
    public HandGain Gains { get; } = new();
    /// <summary>Moves a click that just misses a button onto it. Asked only for clicks, never for drags.</summary>
    public Func<PointD, PointD?>? Help { get; set; }
    private readonly List<HandGain.Moment> reach = new();
    private readonly List<(double Time, double Straight)> fists = new();
    private bool sent; private double pressedAt, deepest;

    // ---- the head aims, the hand finishes ----

    /// <summary>Where the owner's head points right now, set before each step. Null: not known, or not steady.</summary>
    public PointD? Look { get; set; }
    /// <summary>Jumps shorter than this are left to the hand: the head is not exact enough to help there.</summary>
    public double LookFar { get; set; } = 500;
    /// <summary>How often the head brought the pointer near.</summary>
    public int Jumps { get; private set; }
    private const double Onset = 0.05, OnsetTime = 0.35, LateTime = 0.9, Travelling = 0.5, Calm = 0.16;
    private PointD restedAt; private double restedTime = double.NegativeInfinity, jumped = double.NegativeInfinity, fastest; private bool asked; private int calmly;
    /// <summary>Where the head pointed at the last click or jump. A head that has not turned since asks for nothing.</summary>
    private PointD? lookFrom; private double pushX, pushY, paced;

    /// <summary>
    /// The hand starts off after a rest, toward the side where the head already points, and that is far away: then the pointer
    /// goes there at once and the hand only finishes. A head that turns while the hand rests or aims finely moves nothing.
    /// </summary>
    private PointD? Jump(double now, PointD smooth, double speed)
    {
        // One slow picture in the middle of a movement is no rest.
        calmly = speed < Calm ? calmly + 1 : 0;
        if (calmly >= 3 || calmly > 0 && now - restedTime < 0.05) { restedAt = smooth; restedTime = now; asked = false; fastest = 0; return null; }
        // A head that arrives late still helps a hand that is plainly on its way. A hand that slows down is arriving by itself.
        fastest = Math.Max(fastest, speed); var since = now - restedTime;
        if (asked || since > LateTime || since > OnsetTime && (speed < Travelling || speed < 0.75 * fastest)) return null;
        double dx = smooth.X - restedAt.X, dy = smooth.Y - restedAt.Y, way = Math.Sqrt(dx * dx + dy * dy);
        if (way < Onset || Look is not { } look || lookFrom is not { } from || now - lastDownAt < DoubleClick || now - jumped < 0.5) return null;
        double lx = look.X - at.X, ly = look.Y - at.Y, far = Math.Sqrt(lx * lx + ly * ly);
        // Not decided yet: the head may still be on its way.
        if (far < LookFar || (dx * lx + dy * ly) / (way * far) < 0.35) return null;
        // The turn itself has to go there, and most of the way. Otherwise the hand is close already and knows better.
        double tx = look.X - from.X, ty = look.Y - from.Y, turn = Math.Sqrt(tx * tx + ty * ty);
        if (turn < 0.55 * far || (tx * lx + ty * ly) / (turn * far) < 0.6) return null;
        asked = true; jumped = now; Jumps++; lookFrom = look; (pushX, pushY) = (dx / way, dy / way);
        return Clamp(look);
    }

    /// <summary>The hand has the pointer.</summary>
    public bool Armed { get; private set; }
    public bool Holding => left;
    /// <summary>How far a still pinch is on its way to a right-click: 0 to 1. Starts a moment after the pinch, so a plain click never shows it.</summary>
    public double Hold => left && !drag && last - pressedAt > HoldShows && deepest < LeftTouch + 0.13 ? Math.Clamp((last - pressedAt - HoldShows) / (LongPress - HoldShows), 0.01, 1) : 0;
    private const double HoldShows = 0.24;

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
        calm = double.NaN; mode = next = Pose.Rest; count = 0; wheel = 0;
        beforeLeft = 9;
        past.Clear(); gaps.Clear(); ways.Clear();
        return acts;
    }

    private const double TapNear = 0.32, TapFell = 0.25, SmallPart = 0.62, SmallFell = 0.1, AimPart = 0.72, AimFell = 0.09, AimQuick = 0.08, AimTime = 2.5, Bounce = 0.06, Quick = 0.1;
    /// <summary>The last pinch was a tap that is over already. And how far apart the fingers rested before it.</summary>
    private bool tapped; private double rested, travelled = double.NegativeInfinity;
    private readonly List<(double Time, PointD At)> ways = new();

    /// <summary>The hand is aiming, not travelling. Clicks are made at rest, so small signs count only then.</summary>
    private bool Still(double now)
    {
        var from = ways.FindIndex(w => now - w.Time <= 0.25);
        return from >= 0 && ways.Count - from >= 4 && ways[^1].Time - ways[from].Time > 0.12 && D(ways[from].At, ways[^1].At) < 0.12;
    }

    /// <summary>What the camera measures when this owner's fingers really touch: it is not zero, and it differs from hand to hand. Learned in the lesson.</summary>
    public double LeftTouch { get; set; } = 0.21;
    private const double LeftRoom = 0.06;

    /// <summary>The fingers closed on purpose: near now, clearly wider a moment ago, and not just one odd picture.</summary>
    private bool Pinched(double now, Func<(double Time, double Left, double Right), double> gap, double closed)
    {
        var n = gaps.Count;
        if (n < 3) return false;
        tapped = false; rested = 1;
        double g = gap(gaps[n - 1]), g1 = gap(gaps[n - 2]), g2 = gap(gaps[n - 3]);
        if (now - gaps[n - 3].Time > 0.25) return false;
        double Widest(double s) => gaps.Where(q => now - q.Time <= s).Max(gap);
        if (Still(now))
        {
            // How wide they were before the touch. Now does not count: fingers that only open are no tap.
            var before = gaps.Take(n - 2).Where(q => now - q.Time <= 0.4).Select(gap).DefaultIfEmpty(0).Max();
            // A quick tap: the fingers met between two pictures and part again already. They came from far, and in more than one step.
            if (g1 < TapNear && g > g1 && g1 < g2 + 0.02 && n > 3 && g2 <= gap(gaps[n - 4]) + 0.08 && before - g1 >= TapFell && before - g2 >= 0.35 * (before - g1) && g - g1 >= Bounce)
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
                var (limit, part, fell, quick) = now - travelled < AimTime ? (closed, AimPart, AimFell, AimQuick) : (closed - 0.07, SmallPart, SmallFell, Quick);
                if (g < limit && g1 < limit + 0.03 && g < part * usual && usual - g >= fell && wide - (g + g1) / 2 >= quick) { rested = Math.Max(usual, wide); return true; }
            }
        }
        if (g >= closed) return false;
        var closing = g < g1 && g1 < g2 && g1 < closed + 0.25;
        if ((closing || g1 < closed + 0.03) && Widest(0.3) - g >= Fell) return true;
        // A slow, careful pinch: the fingers really touch, and stay.
        return g < 0.14 && g1 < 0.14 && g2 < 0.14 && Widest(1) - g >= Fell;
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
        Gains.Learn(reach, to); reach.Clear(); lookFrom = Look ?? lookFrom;
        if (to != at) { at = to; acts.Add(new(HandActKind.Move, at)); }
        acts.Add(new(HandActKind.LeftDown, at)); acts.Add(new(HandActKind.LeftUp, at));
    }

    /// <summary>Call for every picture, also when no hand was found. Cursor is where the pointer really is.</summary>
    public IReadOnlyList<HandAct> Step(HandFrame frame, PointD cursor)
    {
        var now = frame.Time;
        if (now < quiet) return LetGo();
        if (frame.Points is not { Count: 21 } p || p.Any(q => !double.IsFinite(q.X) || !double.IsFinite(q.Y)))
        {
            // One lost picture must not drop a file that is being dragged.
            if (now - seen > LostGrace) return LetGo();
            // A single closed picture before a gap proves nothing. Fingers seen on their way to a pinch still count.
            if (left) beforeLeft = 0;
            else if (gaps.Count > 0 && Math.Min(gaps[^1].Left, gaps[^1].Right) < Closed + 0.03) gaps.RemoveAt(gaps.Count - 1);
            return [];
        }
        // The camera stalled: whatever the hand did meanwhile is unknown.
        if (now - seen > LostGrace && (Armed || left)) { var gone = LetGo(); seen = now; return gone; }
        var dt = Math.Clamp(now - last, 0.005, 0.1);
        last = seen = now;

        var scale = D(p[0], p[9]);
        if (scale < 1) return [];
        size = size == 0 || !Armed ? scale : size + 0.1 * (scale - size);
        PointD palm = new((p[0].X + p[5].X + p[9].X + p[13].X + p[17].X) / 5, (p[0].Y + p[5].Y + p[9].Y + p[13].Y + p[17].Y) / 5);
        double sx = 0, sy = 0;
        if (tracked)
        {
            sx = (palm.X - hand.X) / size; sy = (palm.Y - hand.Y) / size;
            // The model jumped to another hand or a face.
            if (Math.Sqrt(sx * sx + sy * sy) > 1.2) sx = sy = 0;
        }
        else { fx = default; fy = default; sum = slacked = default; }
        hand = palm;
        sum = new(sum.X + sx, sum.Y + sy);
        PointD smooth = new(fx.Next(sum.X, dt), fy.Next(sum.Y, dt));
        if (!tracked) { slacked = smooth; tracked = true; }

        bool Up(int tip, int mid, double by) => D(p[0], p[tip]) > by * D(p[0], p[mid]);
        bool index = Up(8, 6, 1.12), middle = Up(12, 10, 1.12), ring = Up(16, 14, 1.12);
        // A relaxed hand is half bent and still points. Only fingers that are really folded let go, or scroll with the other two out.
        var pose = Up(16, 14, Folded) || Up(20, 18, Folded) ? Pose.Move : index && middle ? Pose.Scroll : Pose.Rest;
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

        double li = D(p[4], p[8]) / scale, ri = D(p[4], p[12]) / scale;
        var wasLeft = beforeLeft;
        beforeLeft = li;
        gaps.Add((now, li, ri)); gaps.RemoveAll(q => now - q.Time > 1);
        ways.Add((now, smooth)); ways.RemoveAll(q => now - q.Time > 0.5);
        if (ways.Count > 4 && !Still(now)) travelled = now;
        double Out(int tip, int mid) => D(p[0], p[tip]) / Math.Max(1, D(p[0], p[mid]));
        fists.Add((now, (Out(12, 10) + Out(16, 14) + Out(20, 18)) / 3)); fists.RemoveAll(q => now - q.Time > 0.8);

        if (!Armed)
        {
            var open = index && middle && ring && li > Relaxed && ri > Relaxed;
            var speed = Math.Sqrt(sx * sx + sy * sy) / dt;
            if (!open || speed > ArmSpeed) { calm = double.NaN; return []; }
            if (double.IsNaN(calm)) calm = now;
            if (now - calm < ArmTime) return [];
            Armed = true; mode = Pose.Move; at = Clamp(cursor); slacked = smooth; restedAt = smooth; restedTime = now;
            past.Clear();
        }
        // Something else moved the pointer.
        if (!left && D(cursor, at) > 3) { at = Clamp(cursor); past.Clear(); reach.Clear(); }

        // How far the hand moved, less the noise.
        double ox = smooth.X - slacked.X, oy = smooth.Y - slacked.Y, off = Math.Sqrt(ox * ox + oy * oy);
        double mx = 0, my = 0;
        if (off > Slack) { var k = (off - Slack) / off; mx = ox * k; my = oy * k; }
        slacked = new(slacked.X + mx, slacked.Y + my);
        // Thirty pictures a second make the hand's speed uneven, and a pointer that follows every bit of that feels jerky. It gathers
        // speed over a few pictures and loses it almost at once, so stopping stays exact.
        var pace = Math.Sqrt(mx * mx + my * my) / dt; paced += (pace > paced ? 0.45 : 0.8) * (pace - paced);
        var gain = Gain(paced);

        var acts = new List<HandAct>();
        void Go(PointD to) { to = Clamp(to); if (to != at) { at = to; acts.Add(new(HandActKind.Move, at)); } }

        if (left)
        {
            // One odd picture does not let go: the fingers must have parted in two.
            var part = Math.Min(Math.Max(Relaxed - 0.02, low + Part), low + Math.Max(0.05, 0.6 * (rested - low)));
            low = Math.Min(low + 0.05 * dt, li);
            if (li > part && wasLeft > part || li > Opened + 0.1 && wasLeft > low + Part / 2)
            {
                if (drag) { Go(Before(now, q => q.Left, opening: true)); acts.Add(new(HandActKind.LeftUp, at)); reach.Clear(); }
                else Click(acts);
                // Fingers wobble as they part. Only what they do from here on can be the next click.
                gaps.RemoveRange(0, gaps.Count - 1);
                left = drag = sent = false; mode = Pose.Move; next = Pose.Move; count = 0;
                past.Clear();
                return acts;
            }
            // The first moment is the pinch itself, which pushes the hand. A drag is what the hand does after it.
            if (now - pressedAt > 0.2) held = new(held.X + mx, held.Y + my);
            // How close the fingers stay on average: a single loose picture must not end a hold.
            deepest += 0.2 * (li - deepest);
            var moved = Math.Sqrt(held.X * held.X + held.Y * held.Y);
            // A quick click with a moving hand is still a click.
            if (!drag && moved > DragStart) { drag = sent = true; acts.Add(new(HandActKind.LeftDown, at)); }
            else if (drag) Go(new(at.X + mx * gain, at.Y + my * gain));
            // Held still, with the fingers really together all along.
            else if (now - pressedAt >= LongPress && deepest < LeftTouch + 0.13)
            {
                acts.Add(new(HandActKind.RightClick, at)); left = false; right = true; reach.Clear();
            }
        }
        else if (right)
        {
            // The menu is open. Nothing moves until the fingers part, so it opens under a quiet pointer.
            if (li > Math.Max(Relaxed, LeftTouch + Part) && wasLeft > Relaxed) { right = false; past.Clear(); gaps.RemoveRange(0, gaps.Count - 1); }
        }
        else if (mode == Pose.Move)
        {
            // A closing fist also brings the thumb to the index finger, and so does one that opens. The other fingers tell.
            if (FingersOut && Pinched(now, q => q.Left, LeftTouch + LeftRoom))
            {
                // Pinching pushes the hand, so the click goes where the pointer was before the fingers moved.
                var aim = Before(now, q => q.Left, opening: false);
                if (now - lastDownAt < DoubleClick && D(aim, lastDown) < 8) aim = lastDown;
                Go(aim);
                acts.Add(new(HandActKind.Pressed, at));
                lastDown = at; lastDownAt = pressedAt = now;
                if (tapped) { Click(acts); gaps.RemoveRange(0, gaps.Count - 1); }
                else { left = true; low = deepest = li; drag = sent = false; held = default; }
                past.Clear();
                return acts;
            }
            // Changing shape: the palm's place means nothing until the new shape is clear.
            if (pose == Pose.Move)
            {
                var near = 1.0;
                // The fingers are snapping shut: this movement is the pinch pushing the hand, not the owner steering.
                if (li < wasLeft - 0.1 && wasLeft < 8) near = 0.05;
                if (Jump(now, smooth, Math.Sqrt(mx * mx + my * my) / dt) is { } there)
                {
                    // What the hand did to get going was meant for the whole way, not for the last bit.
                    at = there; acts.Add(new(HandActKind.Jump, at)); past.Clear(); reach.Clear();
                }
                double gx = mx, gy = my;
                // The push that called the jump runs out, and must not carry the pointer past its place. Any other way the hand is free at once.
                if (now - jumped < 0.3 && gx * pushX + gy * pushY is > 0 and var on) { gx -= 0.8 * on * pushX; gy -= 0.8 * on * pushY; }
                Go(new(at.X + gx * gain * near, at.Y + gy * gain * near));
                if (now - jumped >= 0.3) reach.Add(new(near < 1 ? 0 : Math.Sqrt(mx * mx + my * my) / dt, at));
                if (reach.Count > 150) reach.RemoveAt(0);
            }
        }
        else if (mode == Pose.Scroll && pose == Pose.Scroll)
        {
            reach.Clear();
            wheel -= my * 1100;
            var n = (int)(wheel / 40) * 40;
            if (n != 0) { wheel -= n; acts.Add(new(HandActKind.Wheel, at, n)); }
        }
        else reach.Clear();
        past.Add(new(now, at, li, ri));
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
                if (D(past[i].At, past[i - 1].At) < RestStep && D(past[i - 1].At, past[i - 2].At) < RestStep)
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
    private PointD from, to; private double start, length = Time;
    private const double Time = 0.028;
    public void Reset(PointD p) { from = to = p; start = double.NegativeInfinity; }
    /// <summary>A jump takes a moment, so the eye can follow it.</summary>
    public const double JumpTime = 0.11;
    public void Aim(PointD p, double now, double time = Time) { from = At(now); to = p; start = now; length = time; }
    public PointD At(double now)
    {
        var t = Math.Clamp((now - start) / length, 0, 1); if (length > Time) t = t * t * (3 - 2 * t);
        return new(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t);
    }
}
