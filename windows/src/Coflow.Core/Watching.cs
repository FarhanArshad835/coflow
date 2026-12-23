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
    /// <summary>The share of a picture that has to change for a new scene: a cut or a new slide, not a ticking clock.</summary>
    public const double SceneShare = 0.015;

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
    /// as when a video ended. A pause in a talk is shorter. A program that still plays sound (its audio session is active)
    /// has not ended, whatever the pause; one that never made a sound, such as a silent slide show, needs a longer stillness.
    /// </summary>
    public static bool Ended(double watched, double quietFor, double stillFor, bool playing = false, bool sounded = true) =>
        watched >= 4 && !playing && quietFor >= 3 && stillFor >= (sounded ? 3 : 8);

    /// <summary>
    /// Chromium browsers add "Audio playing" to the window title while a tab plays sound. When it was there and is gone, and
    /// the sound is quiet, the video ended or was paused: no need to wait for the usual quiet.
    /// </summary>
    public static bool Stopped(bool wasPlaying, string title, double quietFor) => Stopped(wasPlaying, Playing(title), quietFor);

    public static bool Stopped(bool wasPlaying, bool playing, double quietFor) => wasPlaying && quietFor >= 1 && !playing;

    public static bool Playing(string title) => title.Contains("Audio playing", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Where the sound may be cut without cutting a word: the end of the last pause of at least <paramref name="pauseMs"/>
    /// that follows speech, in samples of 16 kHz sound. -1 when there is none.
    /// </summary>
    public static int LastPause(IReadOnlyList<float> audio, int pauseMs = 300)
    {
        const int Window = AudioMath.SpeechRate / 50; // 20 ms
        var need = Math.Max(1, pauseMs / 20);
        int quiet = 0; var spoke = false; var cut = -1;
        for (int w = 0; (w + 1) * Window <= audio.Count; w++)
        {
            double power = 0;
            for (int i = w * Window; i < (w + 1) * Window; i++) power += audio[i] * audio[i];
            if (Heard(Math.Sqrt(power / Window))) { spoke = true; quiet = 0; }
            else if (spoke && ++quiet >= need) cut = (w + 1) * Window;
        }
        return cut;
    }

    /// <summary>Words heard that hold what was waited for: every word of it, in any order, letters only, so "Lantern," counts for "lantern".</summary>
    public static bool Holds(string heard, string wanted)
    {
        static IEnumerable<string> Words(string s) => System.Text.RegularExpressions.Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\p{N}]+").Select(m => m.Value);
        var have = Words(heard).ToHashSet();
        var need = Words(wanted).ToList();
        if (need.Count == 0) return false;
        if (need.All(have.Contains)) return true;
        // Speech to text writes some pairs as one word or with a hyphen: "codeword", "code-word" for "code word".
        static string Squash(string s) => System.Text.RegularExpressions.Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{N}]", "");
        return Squash(heard).Contains(Squash(wanted), StringComparison.Ordinal);
    }

    /// <summary>Words heard that the AI can already read, as in a transcript or captions on the page: most of them are in that text.</summary>
    public static bool Known(string heard, string seen)
    {
        static IEnumerable<string> Words(string s) => System.Text.RegularExpressions.Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\p{N}]{3,}").Select(m => m.Value);
        var said = Words(heard.StartsWith("heard ", StringComparison.Ordinal) && heard.IndexOf(": ", StringComparison.Ordinal) is var c and > 0 ? heard[(c + 2)..] : heard).ToList();
        if (said.Count == 0 || seen.Length == 0) return false;
        var have = Words(seen).ToHashSet();
        return said.Count(have.Contains) >= 0.6 * said.Count;
    }

    /// <summary>
    /// A piece of words heard again: the video started over, as one that plays in a loop. Only a piece of a few words
    /// counts, nearly all of them the same as one heard before.
    /// </summary>
    public static bool Again(string heard, IEnumerable<string> before)
    {
        static List<string> Words(string s) => System.Text.RegularExpressions.Regex.Matches((s.IndexOf(": ", StringComparison.Ordinal) is var c and > 0 && s.StartsWith("heard ", StringComparison.Ordinal) ? s[(c + 2)..] : s).ToLowerInvariant(), @"[\p{L}\p{N}]{3,}").Select(m => m.Value).ToList();
        var now = Words(heard);
        if (now.Count < 3) return false;
        return before.Any(b => Words(b) is var w && w.Count >= 3 && now.Count(w.Contains) >= 0.8 * now.Count && w.Count(now.Contains) >= 0.8 * w.Count);
    }

    /// <summary>A player control that sets the playback speed, by its name: "Speed 2x", "Playback speed", "1.5x".</summary>
    public static bool SpeedControl(string label) => System.Text.RegularExpressions.Regex.IsMatch(label, @"(?i)\b(speed|playback rate)\b|^\s*[0-9](\.[0-9]+)?\s*x\s*$");

    /// <summary>The speed a control sets, from its name ("Speed 2x" is 2), or null when it does not say.</summary>
    public static double? Rate(string label) => System.Text.RegularExpressions.Regex.Match(label, @"([0-9](?:\.[0-9]+)?)\s*x\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } m
        && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : null;

    /// <summary>The owner wants the video as it is, not just something out of it.</summary>
    /// <summary>A player's button that opens the video's words as text: "Show transcript", "Open transcript".</summary>
    public static bool TranscriptControl(string label) => System.Text.RegularExpressions.Regex.IsMatch(label, @"(?i)^\s*(show|open)\s+transcript\s*$");

    public static bool AsItIs(string request) => System.Text.RegularExpressions.Regex.IsMatch(request, @"(?i)normal speed|real time|listen to|enjoy|play (me )?(some|the|a) (song|music)");

    /// <summary>Loud enough to be someone speaking or a video playing, as root mean square of samples from -1 to 1.</summary>
    public static bool Heard(double rms) => rms > 0.004;
}
