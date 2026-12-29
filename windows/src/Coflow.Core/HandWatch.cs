namespace Coflow.Core;

/// <summary>How well the camera sees the hand: what the small view in the corner says.</summary>
public enum HandSight { NoHand, Ready, Good, Edge, Far, Near }
public enum HandSide { None, Left, Right, Top, Bottom }

/// <summary>
/// Tells the owner why their hand is not followed, before it is lost. From their first recording: the hand was lost four times, always at the edge
/// of the picture, and the points of a hand that looks small shake five to ten times more. A state has to last a moment, so nothing flickers.
/// </summary>
public sealed class HandWatch
{
    // Wrist to middle knuckle, as a share of the picture's shorter side. A second limit on the way back.
    private const double FarAt = 0.15, FarBack = 0.17, NearAt = 0.44, NearBack = 0.41, EdgeAt = 0.01, EdgeBack = 0.03, Close = 0.08;
    private HandSight maybe; private HandSide maybeSide, nearest = HandSide.None; private double since = double.NaN, armed = double.MinValue, seen = double.MinValue; private bool any;

    public HandSight Sight { get; private set; } = HandSight.NoHand;
    /// <summary>The side the hand leaves on, or left on.</summary>
    public HandSide Side { get; private set; }
    /// <summary>It had the pointer a moment ago, so this is worth a glance. A hand that only rests on the keyboard is not.</summary>
    public bool Matters { get; private set; }
    /// <summary>Seconds without a hand.</summary>
    public double Gone { get; private set; }

    /// <param name="points">As the owner sees themselves: a hand that moves right has a larger x.</param>
    public void Step(double time, IReadOnlyList<PointD>? points, double width, double height, bool steering)
    {
        if (steering) armed = time;
        if (points is not null) seen = time; Gone = seen == double.MinValue ? double.MaxValue : time - seen;
        var (sight, side) = points is null ? (HandSight.NoHand, nearest) : Judge(points, width, height, steering);
        Matters = time - armed < 4 && Sight is not (HandSight.Good or HandSight.Ready);
        if (sight == Sight && side == Side && any) { since = double.NaN; return; }
        if (double.IsNaN(since) || sight != maybe || side != maybeSide) (maybe, maybeSide, since) = (sight, side, time);
        // The very first answer comes at once.
        if (any && time - since < Least(sight)) return;
        (Sight, Side, since, any) = (sight, side, double.NaN, true); Matters = time - armed < 4 && sight is not (HandSight.Good or HandSight.Ready);
    }

    /// <summary>
    /// Whether the picture cuts off a part of the hand that a pinch is measured with: the wrist, the thumb or the index finger. The model guesses
    /// what it cannot see. In the owner's first recording the gap between the fingers jumped nine times more while the wrist was below the picture,
    /// and that made 8 clicks in 5 seconds which nobody meant. Tips count a little earlier: a guess likes to stop just inside.
    /// </summary>
    /// <param name="last">8: what a pinch with the index finger needs. 12: with the middle finger too.</param>
    public static bool Cut(IReadOnlyList<PointD> p, double w, double h, int last = 8)
    {
        for (var i = 0; i <= last; i++) { double x = p[i].X / w, y = p[i].Y / h, room = i is 4 or 8 or 12 ? 0.01 : 0; if (x < room || x > 1 - room || y < room || y > 1 - room) return true; }
        return false;
    }

    private static double Least(HandSight s) => s switch { HandSight.Edge => 0.15, HandSight.NoHand => 0.3, HandSight.Far or HandSight.Near => 0.4, _ => 0.25 };

    private (HandSight, HandSide) Judge(IReadOnlyList<PointD> p, double w, double h, bool steering)
    {
        double left = double.MaxValue, right = left, top = left, bottom = left;
        for (var i = 0; i < p.Count; i++) { left = Math.Min(left, p[i].X / w); right = Math.Min(right, 1 - p[i].X / w); top = Math.Min(top, p[i].Y / h); bottom = Math.Min(bottom, 1 - p[i].Y / h); }
        var least = Math.Min(Math.Min(left, right), Math.Min(top, bottom));
        var side = least == bottom ? HandSide.Bottom : least == top ? HandSide.Top : least == left ? HandSide.Left : HandSide.Right;
        // Where it was last seen says where it went, when it goes.
        nearest = least < Close ? side : HandSide.None;
        var size = Math.Sqrt(Math.Pow(p[9].X - p[0].X, 2) + Math.Pow(p[9].Y - p[0].Y, 2)) / Math.Min(w, h); var edge = Sight == HandSight.Edge ? EdgeBack : EdgeAt;
        // Over two edges at once: it does not fit, whichever way it moves.
        if (size > (Sight == HandSight.Near ? NearBack : NearAt) || Math.Max(left, right) < edge || Math.Max(top, bottom) < edge) return (HandSight.Near, HandSide.None);
        if (least < edge) return (HandSight.Edge, side);
        if (size < (Sight == HandSight.Far ? FarBack : FarAt)) return (HandSight.Far, HandSide.None);
        return (steering ? HandSight.Good : HandSight.Ready, HandSide.None);
    }

    /// <summary>One short line: what is, and what to do.</summary>
    public static string Say(HandSight sight, HandSide side) => (sight, side) switch
    {
        (HandSight.Good, _) => "Hand tracked",
        (HandSight.Ready, _) => "Hold your hand open and still",
        (HandSight.Far, _) => "Too far: come closer",
        (HandSight.Near, _) => "Too close: move back",
        (HandSight.Edge, HandSide.Left) => "Left edge: move right",
        (HandSight.Edge, HandSide.Right) => "Right edge: move left",
        (HandSight.Edge, HandSide.Top) => "Top edge: move down",
        (HandSight.Edge, _) => "Bottom edge: move up",
        (_, HandSide.Left) => "Lost on the left: move right",
        (_, HandSide.Right) => "Lost on the right: move left",
        (_, HandSide.Top) => "Lost at the top: move down",
        (_, HandSide.Bottom) => "Lost at the bottom: move up",
        _ => "No hand in view",
    };
}
