using System.Text;
using System.Text.RegularExpressions;

namespace Coflow.Core;

public enum OpenTalkKind { Ignore, Stop, Off, Request }

/// <summary>What to do with words from the always-on microphone, before any model sees them.</summary>
public static class OpenTalk
{
    private static readonly HashSet<string> Fillers = new() { "yeah", "yes", "yep", "no", "nope", "ok", "okay", "um", "uh", "hmm", "mm", "mhm", "mm hmm", "uh huh", "oh", "ah",
        "so", "and", "well", "right", "alright", "all right", "cool", "nice", "wow", "hello", "hi", "hey", "bye", "thanks", "thank you", "i", "you", "the" };
    private static readonly HashSet<string> Stops = new() { "stop", "stop it", "stop now", "stop that", "cancel", "cancel that", "wait", "wait stop", "never mind", "nevermind", "please stop" };
    private static readonly HashSet<string> Offs = new() { "stop listening", "go to sleep", "hands free off", "turn off hands free", "turn hands free off", "coflow stop listening", "co flow stop listening", "dive stop listening", "osmo dive stop listening", "stop hands free" };
    /// <summary>Ending on one of these means the owner is only drawing breath.</summary>
    private static readonly HashSet<string> Unfinished = new() { "and", "then", "the", "a", "an", "to", "for", "of", "in", "on", "with", "my", "or", "um", "uh", "so", "also", "called", "from", "at", "into", "because", "but", "that" };

    private static Regex Rx(string p) => new(p, RegexOptions.CultureInvariant);

    internal static string Key(string s)
    {
        var sb = new StringBuilder();
        foreach (var r in s.ToLowerInvariant().EnumerateRunes()) sb.Append(Core.Text.Alnum(r) ? r.ToString() : " ");
        return string.Join(" ", Core.Text.Split(sb.ToString(), ' '));
    }

    public static OpenTalkKind Kind(string text)
    {
        var k = Key(text);
        if (k.Length == 0 || Fillers.Contains(k)) return OpenTalkKind.Ignore;
        if (Offs.Contains(k)) return OpenTalkKind.Off;
        return Stops.Contains(k) ? OpenTalkKind.Stop : OpenTalkKind.Request;
    }

    /// <summary>
    /// How speech recognition writes the name. "Co flow" and "go flow" are Coflow misheard. The old name, Osmo Dive or Dive, still
    /// works for owners who learned it.
    /// </summary>
    private const string Name = @"(?i)^\s*(?:(?:hey|hi|okay|ok)[, ]+)?(?:(?:co|go|ko|cow)[ -]?(?:flow|flo|flows|floh)|(?:osmo|ozmo|asmo|osmos)[ -]?(?:dive|drive|dyve|dives|died)|dive)";
    private static readonly Regex NameOnly = Rx(Name + @"[\s,.!?:]*$");
    private static readonly Regex NameThenWords = Rx(Name + @"\b[,.!?: ]+(?=\S)");
    private static readonly Regex Into = Rx(@"(?i)^(in|into|deep|deeper|bar|down)\b");

    /// <summary>Only the name, so the request comes next.</summary>
    public static bool Calls(string text) => NameOnly.IsMatch(text);

    /// <summary>The request after Coflow's name. Then there is no doubt who the words are for.</summary>
    public static string? Direct(string text)
    {
        var m = NameThenWords.Match(text);
        if (!m.Success) return null;
        var rest = text[(m.Index + m.Length)..];
        // "Dive into the report" is ordinary speech.
        return Into.IsMatch(rest) ? null : rest;
    }

    /// <summary>The owner means the thing under the pointer.</summary>
    public static bool Points(string text) => Regex.IsMatch(text, @"(?i)\b(this|that|these|those|here|there|pointing|looking at)\b", RegexOptions.CultureInvariant);

    /// <summary>The owner is changing the work that is running, such as "no, the other one" or "stop, use Edge instead".</summary>
    public static bool Corrects(string text) => Regex.IsMatch(Key(text),
        @"^((oh|ok|okay|hey|sorry|please|and|but) )*(no|nope|not|stop|wait|hold on|actually|cancel|don t|do not|never mind|nevermind|i mean|i meant|wrong|instead|rather|leave (it|that)|forget (it|that))\b|\binstead\b|\bnot (that|this)( one)?$",
        RegexOptions.CultureInvariant);

    /// <summary>The words only make sense after the work that is still running, such as "then send it".</summary>
    public static bool Follows(string text) => Regex.IsMatch(Key(text), @"^(and then|then|after (that|this)|next|when|once)\b", RegexOptions.CultureInvariant);

    /// <summary>A bare command word such as "open" still needs its object.</summary>
    private static readonly HashSet<string> NeedsObject = new() { "open", "close", "search", "play", "type", "write", "click", "send", "find", "show", "make", "create", "set", "go", "switch", "scroll", "select",
        "launch", "start", "quit", "delete", "add", "put", "take", "copy", "paste", "read", "turn", "press", "use", "move", "drag", "tell", "ask",
        "email", "remind", "schedule", "summarize", "please", "could", "would", "where", "how", "why", "who" };
    /// <summary>A command that ends on one of these, straight after open, launch, switch to or go to, is whole.</summary>
    private static readonly HashSet<string> AppNames = new() { "notes", "safari", "chrome", "spotify", "mail", "slack", "finder", "terminal", "messages", "calendar", "music", "photos", "settings", "maps", "xcode",
        "zoom", "discord", "notion", "figma", "preview", "reminders", "whatsapp", "brave", "firefox", "arc", "telegram", "youtube", "gmail" };

    private static bool OpensApp(IReadOnlyList<string> words)
    {
        var n = words.Count;
        if (n < 2 || !AppNames.Contains(words[n - 1])) return false;
        return words[n - 2] is "open" or "launch" || (n >= 3 && words[n - 2] == "to" && words[n - 3] is "go" or "switch");
    }

    /// <summary>Seconds of quiet that end a request: long when the sentence is plainly unfinished, short only for a bare "open app". Punctuation from a partial read is a guess, so it never shortens the wait.</summary>
    public static double Pause(string after)
    {
        var words = Core.Text.Split(Key(after), ' ');
        if (words.Count == 0) return 0.8;
        var last = words[^1];
        if (Unfinished.Contains(last)) return 2.2;
        var tail = after.Trim();
        if (tail.EndsWith(',') || tail.EndsWith("...", StringComparison.Ordinal) || tail.EndsWith('\u2026') || tail.EndsWith('-')) return 1.6;
        if (NeedsObject.Contains(last)) return 1.6;
        return OpensApp(words) ? 0.6 : 0.8;
    }

    /// <summary>An open microphone hears other people and videos, so it can refuse a risky step but never approve one.</summary>
    public static bool Refuses(string text) =>
        new[] { "no", "nope", "no thanks", "don t", "cancel" }.Contains(Key(text)) || Kind(text) == OpenTalkKind.Stop;
}
