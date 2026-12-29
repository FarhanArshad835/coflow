/// <summary>
/// One simulated person: how their hand looks to the camera and how they pinch. Distances are in hand sizes, times in seconds.
/// The ranges come from what the owner's recorded use showed (see HandDailyTests): clicks held up to 1.8 s, one pinch in six that parts only
/// a little, resting gaps from 0.26 up, touching fingers that measure up to 0.30, single misread pictures.
/// </summary>
sealed class Person
{
    public readonly double Touch, Rest, Close, Open, Long, Shy, Push, PushWay, Curl, Tremor, White, Slow, Misread, Lost, Rate, Tall, Bent, Roll, Depth, Dwell, Felt, Early, Style, Reach, Loose, Evenly, Tallness, Slant, Fingers;
    /// <summary>Steers with thumb and finger almost touching, so a click is a small squeeze.</summary>
    public readonly bool Nearly, Left;
    public readonly Arm.Camera Camera;

    /// <summary>Without: what this person is spared, to see how much it costs the others. Hard 1: the usual mix of people. More: worse light, shakier hands, looser pinches.</summary>
    public Person(Dice r, double hard, string[]? without = null)
    {
        double G() => r.Gauss(); double U(double a, double b) => a + (b - a) * r.NextDouble(); double L(double a, double b) => a * Math.Pow(b / a, r.NextDouble());
        Touch = Math.Clamp(0.15 + 0.06 * hard * G(), 0.03, 0.30);
        var kind = r.NextDouble(); Nearly = kind < 0.22;
        // Fingers that rest must be apart, or there is nothing to see.
        Rest = Math.Max(Touch + (Nearly ? U(0.055, 0.12) : 0.14), Nearly ? U(0.25, 0.36) : kind < 0.45 ? U(0.33, 0.46) : U(0.45, 0.95));
        Close = r.NextDouble() < 0.22 ? U(0.2, 0.5) : L(0.06, 0.25); Open = L(0.06, 0.22);
        Long = r.NextDouble() < 0.35 ? U(0.1, 0.5) : 0.02; Shy = r.NextDouble() < 0.4 ? U(0.1, 0.6) : 0.03;
        Push = Math.Abs(0.02 * hard * G()); PushWay = Math.PI / 2 + 0.6 * G(); Curl = U(0, 0.10) * hard; Bent = U(0.02, 0.4);
        Tremor = L(0.0015, 0.007) * hard; White = L(0.002, 0.008) * hard; Slow = L(0.004, 0.016) * hard; Misread = L(0.0003, 0.004) * hard; Lost = L(0.0005, 0.006) * hard;
        Rate = r.NextDouble() < 0.7 ? 30 : r.NextDouble() < 0.7 ? U(22, 30) : U(15, 22);
        Tall = U(0.9, 1.08); Depth = U(0.012, 0.035) * hard; Dwell = L(0.03, 0.4); Felt = 1 + 0.08 * G(); Early = r.NextDouble() < 0.3 ? U(0, 0.3) : 0; Style = L(0.6, 1.6); Reach = U(0.7, 1); Loose = r.NextDouble() < 0.35 ? U(0.2, 0.8) : 0.05; Evenly = r.NextDouble() < 0.4 ? 1 : 0; Tallness = U(0.6, 1.2); Slant = U(-0.35, 0.35); Fingers = U(0.8, 1.2);
        // The camera: straight ahead for a third of the people, from anywhere for the others. Hands lie turned, some are left ones, some sit in the dark.
        var any = r.NextDouble() < 0.33 ? 0.25 : 1; Camera = new(U(32, 95), any * U(-45, 45), any * U(-45, 45), any * U(-40, 40), any * U(-3, 3), any * U(-1.2, 1.2)); Roll = any * U(-35, 35); Left = r.NextDouble() < 0.12;
        if (r.NextDouble() < 0.12) { White *= 1.8; Slow *= 1.6; Lost *= 2; Rate = U(12, 20); }
        // Good light and a calm hand: hardly any noise at all.
        else if (r.NextDouble() < 0.15) { White *= 0.3; Slow *= 0.2; Tremor *= 0.3; Misread = 0; }
        foreach (var w in without ?? []) switch (w)
        {
            case "angle": Camera = new(Camera.Far); Roll = 0; break; case "distance": Camera = Camera with { Far = 50 }; break; case "edge": Camera = Camera with { OffX = 0, OffY = 0 }; break; case "roll": Roll = 0; break; case "tilt": Camera = Camera with { Along = 0, Across = 0, Turned = 0 }; break;
            case "noise": White = 0.001; Slow = 0.002; Tremor = 0.001; break; case "misread": Misread = 0; break; case "lost": Lost = 0; break; case "slow camera": Rate = 30; break;
            case "loose touch": Touch = Math.Min(Touch, 0.12); break; case "near rest": Nearly = false; Rest = Math.Max(Rest, 0.6); Early = 0; break; case "small opening": Shy = 0; break; case "other fingers": Curl = 0; break; case "push": Push = 0; break; case "long hold": Long = 0; break; case "slow pinch": Close = Math.Min(Close, 0.15); break; case "curled hand": Bent = 0.1; break; case "hurry": Dwell = 0.4; break;
        }
    }
}
