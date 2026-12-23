namespace Coflow.Core;

/// <summary>Rules for watching a video, with no Windows calls in them.</summary>
public static class Watching
{
    /// <summary>Seconds of one live look when the AI does not say. Short enough to answer early, long enough for a sentence.</summary>
    public const int Chunk = 15;
    /// <summary>Longest a single watch may go on, also with watch end.</summary>
    public const int Longest = 600;
    /// <summary>Most pictures handed over at once: they cost far more than words.</summary>
    public const int Frames = 6;
    /// <summary>Sound is turned into text in pieces of this many seconds while it plays.</summary>
    public const int Piece = 10;

    /// <summary>"1:05" for 65 seconds.</summary>
    public static string Time(double seconds)
    {
        var s = Math.Max(0, (int)Math.Round(seconds));
        return $"{s / 60}:{s % 60:00}";
    }

    /// <summary>Which of the kept pictures go to the AI: all when few, else spread evenly, the newest always among them.</summary>
    public static List<int> Pick(int count, int most = Frames)
    {
        if (count <= most) return Enumerable.Range(0, count).ToList();
        var picked = new SortedSet<int>();
        for (int i = 0; i < most; i++) picked.Add((int)Math.Round(i * (count - 1) / (double)(most - 1)));
        return picked.ToList();
    }

    /// <summary>
    /// Watch end stops when the sound has been quiet and the picture still for this long, after at least a few seconds,
    /// as when a video ended. A pause in a talk is shorter.
    /// </summary>
    public static bool Ended(double watched, double quietFor, double stillFor) => watched >= 4 && quietFor >= 3 && stillFor >= 3;

    /// <summary>
    /// Chromium browsers add "Audio playing" to the window title while a tab plays sound. When it was there and is gone, and
    /// the sound is quiet, the video ended or was paused: no need to wait for the usual quiet.
    /// </summary>
    public static bool Stopped(bool wasPlaying, string title, double quietFor) => wasPlaying && quietFor >= 1 && !Playing(title);

    public static bool Playing(string title) => title.Contains("Audio playing", StringComparison.OrdinalIgnoreCase);

    /// <summary>Loud enough to be someone speaking or a video playing, as root mean square of samples from -1 to 1.</summary>
    public static bool Heard(double rms) => rms > 0.004;
}
