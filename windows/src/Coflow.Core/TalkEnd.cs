namespace Coflow.Core;

/// <summary>
/// Tells when somebody who talks without holding a key has finished. It hears only how loud each short piece of sound is.
/// A room is never silent, so loud means clearly louder than this room, and than a voice further away.
/// </summary>
public sealed class TalkEnd
{
    public enum Verdict { Listen, Done, Nothing }

    /// <summary>A pause to think is shorter than this. Nobody who called and then says nothing for Patience wanted to talk.</summary>
    public const double Quiet = 1.5, Patience = 6, Longest = 45;
    /// <summary>The first moment holds the sound that answers the sign.</summary>
    private const double Deaf = 0.35, Enough = 0.2, Window = 3;

    private readonly Queue<(double Time, double Level)> recent = new();
    private double time, even, spoken, last, voice;

    /// <summary>One piece of sound: how long it is, and its average strength (RMS, 0 to 1).</summary>
    public Verdict Hear(double seconds, double level)
    {
        // The first piece is the room as it is. Starting from silence would make a fan sound like a voice.
        if (time == 0) even = level;
        time += seconds;
        even += Math.Min(1, seconds / 0.06) * (level - even);
        recent.Enqueue((time, even)); while (time - recent.Peek().Time > Window) recent.Dequeue();
        var room = Math.Clamp(recent.Min(r => r.Level), 0.0005, 0.02);
        if (time > Deaf && even > Math.Max(Math.Max(0.006, 3 * room), 0.12 * voice))
        {
            spoken += seconds; last = time; voice = Math.Max(voice, even);
        }
        if (time >= Longest) return spoken >= Enough ? Verdict.Done : Verdict.Nothing;
        if (spoken >= Enough) return time - last >= Quiet ? Verdict.Done : Verdict.Listen;
        return time >= Patience ? Verdict.Nothing : Verdict.Listen;
    }
}
