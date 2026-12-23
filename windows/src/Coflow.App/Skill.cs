using System.IO;

namespace Coflow.App;

/// <summary>
/// Coflow's skill for Claude Code: how Claude Code on this PC hands a task to Coflow. When Claude Code is here, Coflow puts
/// the skill in its skills folder and keeps it up to date. A copy the owner changed (without Coflow's line) stays as it is.
/// </summary>
internal static class Skill
{
    private const string Mark = "Installed by Coflow, which keeps this file up to date.";

    public static void Install()
    {
        try
        {
            var claude = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            var from = Path.Combine(AppContext.BaseDirectory, "skill", "coflow");
            if (!Directory.Exists(claude) || !File.Exists(Path.Combine(from, "SKILL.md"))) return;
            var to = Path.Combine(claude, "skills", "coflow");
            var theirs = Path.Combine(to, "SKILL.md");
            if (File.Exists(theirs) && !File.ReadAllText(theirs).Contains(Mark, StringComparison.Ordinal)) return;
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from))
            {
                var target = Path.Combine(to, Path.GetFileName(file));
                if (!File.Exists(target) || !File.ReadAllBytes(target).AsSpan().SequenceEqual(File.ReadAllBytes(file))) File.Copy(file, target, true);
            }
        }
        catch (Exception e) { Native.Log("skill", e); }
    }
}
