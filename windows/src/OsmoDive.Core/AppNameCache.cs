using System.Text;

namespace OsmoDive.Core;

/// <summary>
/// The installed app names of the last start, kept next to the AI's instructions file (which holds the same names), so
/// Claude Code can start before the apps are read again. Local only: the file never leaves the PC and is never sent
/// anywhere. One name per line.
/// </summary>
public static class AppNameCache
{
    public const string FileName = "app-names.txt";
    /// <summary>Far more than the prompt uses (150), so the names that reach the prompt are the same as from a fresh read.</summary>
    public const int Most = 1000;

    /// <summary>Names as the prompt gets them: trimmed, one line each, no blanks, at most <see cref="Most"/>.</summary>
    public static List<string> Clean(IEnumerable<string> names) =>
        names.Select(n => n.Replace('\r', ' ').Replace('\n', ' ').Trim()).Where(n => n.Length > 0).Take(Most).ToList();

    /// <summary>Both lists give the AI the same instructions, so sessions started with one are right for the other.</summary>
    public static bool SamePrompt(IEnumerable<string> a, IEnumerable<string> b) => Prompt.Instructions(a) == Prompt.Instructions(b);

    public static List<string> Parse(string text) => Clean(text.Split('\n'));

    public static string Format(IEnumerable<string> names) => string.Join("\n", Clean(names)) + "\n";

    /// <summary>A real list is a few KB. A bigger file is not ours, or is broken, and is ignored.</summary>
    public const long MostBytes = 64 * 1024;

    /// <summary>The names from the file, or none when it is missing, unreadable or over 64 KB.</summary>
    public static List<string> Read(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists && info.Length <= MostBytes ? Parse(File.ReadAllText(file, Encoding.UTF8)) : new List<string>();
        }
        catch (Exception) { return new List<string>(); }
    }

    /// <summary>Writes the names through a temporary file, so a crash never leaves half a list. Failures are ignored.</summary>
    public static void Write(string file, IEnumerable<string> names)
    {
        try
        {
            var text = Format(names);
            if (File.Exists(file) && File.ReadAllText(file, Encoding.UTF8) == text) return;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            File.Move(temp, file, true);
        }
        catch (Exception) { }
    }
}
