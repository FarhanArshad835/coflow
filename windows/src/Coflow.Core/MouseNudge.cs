namespace Coflow.Core;

/// <summary>
/// Tells a hand on the real mouse from a mouse that was only shaken. An elbow on the desk moves it by a pixel or two, over and over,
/// and that is no reason to take the pointer away from the hand in the air. What counts is how far it went in one direction, lately.
/// </summary>
public sealed class MouseNudge
{
    public const double Far = 12, Window = 0.25;
    private readonly List<(double Time, double X, double Y)> moves = new();

    /// <summary>One movement of the real mouse, in pixels, from where the pointer was. True: somebody is using it.</summary>
    public bool Moved(double now, double dx, double dy)
    {
        moves.RemoveAll(m => now - m.Time > Window); moves.Add((now, dx, dy));
        double x = moves.Sum(m => m.X), y = moves.Sum(m => m.Y);
        if (x * x + y * y <= Far * Far) return false;
        moves.Clear(); return true;
    }
}
