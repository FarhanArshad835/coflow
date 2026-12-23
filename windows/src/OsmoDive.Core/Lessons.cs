using System.Text.RegularExpressions;

namespace OsmoDive.Core;

/// <summary>
/// Short hints the AI wrote for itself after something failed and another way worked. A plain text file on this PC that
/// the owner can read, change or delete. They are only hints: every step still goes through the same safety checks.
/// </summary>
public sealed class Lessons(string path)
{
    public const int Most = 40;
    private readonly object gate = new();
    private List<string>? lines;

    public IReadOnlyList<string> All
    {
        get { lock (gate) return Load().ToList(); }
    }

    private List<string> Load()
    {
        if (lines is not null) return lines;
        try { lines = File.Exists(path) ? File.ReadAllLines(path).Where(Fits).TakeLast(Most).ToList() : new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { lines = new(); }
        return lines;
    }

    /// <summary>How an app works, not what was in it: no addresses, numbers, quotes or long text, so nothing private or planted stays behind.</summary>
    public static bool Fits(string s) =>
        s.Length is >= 12 and <= 160 && !Regex.IsMatch(s, @"\d{3,}|@|://|www\.|\.(com|net|org|in|io)\b|[""“”\r\n]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
        && !Regex.IsMatch(s, @"\b(password|passcode|otp|pin|send|pay|buy|delete|install|confirm|approve|owner|user)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public bool Add(string lesson)
    {
        var s = Regex.Replace(lesson, @"\s+", " ").Trim();
        if (!Fits(s)) return false;
        lock (gate)
        {
            var all = Load();
            if (all.Any(l => Router.Key(l) == Router.Key(s))) return false;
            all.Add(s);
            if (all.Count > Most) all.RemoveAt(0);
            try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllLines(path, all); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            return true;
        }
    }
}
