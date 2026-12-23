using System.Text;
using System.Text.RegularExpressions;

namespace OsmoDive.Core;

/// <summary>Commands that run with no model call. Grammar ported from Freefall (instant.py) and OpenSky (commands.js), both MIT.</summary>
public abstract record Local
{
    public sealed record Steps(IReadOnlyList<Step> Items) : Local
    {
        public bool Equals(Steps? other) => other is not null && Core.Text.SeqEq(Items, other.Items);
        public override int GetHashCode() => Core.Text.SeqHash(Items);
    }
    public sealed record ClickLabel(string Label) : Local;
    public sealed record ClickPointer(int Count, bool Right) : Local;
    public sealed record Stop : Local;

    internal static Local One(Step s) => new Steps(new[] { s });
}

public sealed class Router
{
    private (double At, int Lines)? lastScroll;

    private static string Strip(string s, string pattern) => Regex.Replace(s, pattern, "", RegexOptions.CultureInvariant);
    private static bool Hit(string s, string pattern) => Regex.IsMatch(s, pattern, RegexOptions.CultureInvariant);

    public static string Clean(string raw)
    {
        var s = raw.Trim().Replace("’", "'");
        while (s.Length > 0 && ".!?,".Contains(s[^1])) s = s[..^1];
        return Strip(Strip(s, @"(?i)^(?:(?:please|hey|okay|ok|can you|could you|now)[, ]+)+"), @"(?i),? please$");
    }

    /// <summary>Words that mark a longer task, which belongs to the model.</summary>
    private static bool Tasky(string s) =>
        Hit(s, @"(?i)\b(and|then|in|into|on|onto|to|with|for|from|at|about|after|before|until|so|that|which|if)\b|[,;:!?]");

    // Mac original: cmd shortcuts. Windows uses ctrl, and redo is ctrl+y.
    private static readonly Dictionary<string, string[]> Fixed = new()
    {
        ["next tab"] = new[] { "ctrl", "tab" }, ["previous tab"] = new[] { "ctrl", "shift", "tab" }, ["new tab"] = new[] { "ctrl", "t" },
        ["zoom in"] = new[] { "ctrl", "=" }, ["zoom out"] = new[] { "ctrl", "-" }, ["copy"] = new[] { "ctrl", "c" }, ["paste"] = new[] { "ctrl", "v" },
        ["undo"] = new[] { "ctrl", "z" }, ["redo"] = new[] { "ctrl", "y" }, ["select all"] = new[] { "ctrl", "a" },
        ["page down"] = new[] { "pagedown" }, ["page up"] = new[] { "pageup" },
    };

    private static readonly string[] Gliding =
    {
        "keep scrolling", "start scrolling", "scroll slowly", "scroll down slowly", "slowly scroll down", "auto scroll", "autoscroll", "scroll continuously",
        "keep scrolling down", "start scrolling down", "scroll through this", "scroll through the page", "scroll through this page", "continue scrolling",
    };

    /// <summary>Tab and window shortcuts that also work with an app: "open a new tab in Edge" opens Edge, then presses Ctrl+T.</summary>
    private static readonly (string Pattern, string[] Keys)[] Shortcuts =
    {
        (@"(open )?(a )?new tab", new[] { "ctrl", "t" }),
        (@"(open )?(a )?new window", new[] { "ctrl", "n" }),
        (@"close (the |this |that |my )?(current )?tab", new[] { "ctrl", "w" }),
        (@"(reopen|re-open|bring back) (the )?(last )?closed tab|reopen (the )?last tab", new[] { "ctrl", "shift", "t" }),
        (@"(go to |switch to )?(the )?next tab", new[] { "ctrl", "tab" }),
        (@"(go to |switch to )?(the )?previous tab", new[] { "ctrl", "shift", "tab" }),
    };

    /// <summary>Speech can write "Control-W" for Control W.</summary>
    private static string Unhyphen(string s) => Regex.Replace(s, "(?<=[a-z0-9])-(?=[a-z0-9])", " ", RegexOptions.CultureInvariant);

    /// <summary>"Control W" or "Control-W" said alone: at least one modifier and one key.</summary>
    private static List<string>? Chord(string low) =>
        Hit(low, @"^(cmd|command|control|ctrl|option|alt|shift|win|windows)\b") && Keys.Parse(Unhyphen(low)) is { Count: >= 2 } keys ? keys : null;

    /// <summary>A shortcut, alone or "in &lt;app&gt;". The app is opened or brought to the front first, so the keys reach it.</summary>
    private static List<Step>? Shortcut(string text, string low)
    {
        foreach (var (pattern, keys) in Shortcuts)
        {
            if (Hit(low, "^(" + pattern + ")$")) return new List<Step> { new Step.Key(keys) };
            var m = Regex.Match(low, "^(" + pattern + ") (in|on) ", RegexOptions.CultureInvariant);
            if (!m.Success) continue;
            var app = Strip(text[m.Length..], @"(?i)^(the|my) | (app|application|browser)$");
            if (app.Length == 0 || Core.Text.Split(app, ' ').Count > 4 || Tasky(app)) return null;
            return new List<Step> { new Step.Open(app), new Step.Key(keys) };
        }
        return null;
    }

    public Local? Match(string raw, double now)
    {
        var text = Clean(raw); var low = text.ToLowerInvariant();
        if (text.Length == 0) return null;
        if (new[] { "stop", "cancel", "stop it", "never mind", "nevermind" }.Contains(low)) return new Local.Stop();
        string? Rest(string verb) => low.StartsWith(verb + " ", StringComparison.Ordinal) ? Core.Text.TrimSpaces(text[(verb.Length + 1)..]) : null;

        if (lastScroll is { } last && now - last.At < 15)
        {
            var half = new[] { "a little more", "a bit more", "little more" }.Contains(low);
            if (half || new[] { "again", "more", "scroll more" }.Contains(low))
            {
                lastScroll = (now, last.Lines);
                return Local.One(new Step.Scroll(half && Math.Abs(last.Lines) > 1 ? last.Lines / 2 : last.Lines));
            }
        }
        if (Gliding.Contains(low) || (low == "keep going" && lastScroll is { } l2 && now - l2.At < 15)) return Local.One(new Step.Glide(true, false));
        if (new[] { "keep scrolling up", "start scrolling up", "scroll up slowly" }.Contains(low)) return Local.One(new Step.Glide(false, false));
        if (Hit(low, @"^(scroll|go) (all the way )?(down )?to the (very )?(bottom|end)( of (the|this) page)?$|^scroll all the way down$")) return Local.One(new Step.Glide(true, true));
        if (Hit(low, @"^(scroll|go) (all the way )?(back )?(up )?to the (very )?top( of (the|this) page)?$|^scroll all the way up$")) return Local.One(new Step.Glide(false, true));
        if (Hit(low, @"^(open|show)( me)?( the| my)? notifications?( cent(er|re))?$")) return Local.One(new Step.Notifications());
        if (Rest("scroll")?.ToLowerInvariant() is { } what)
        {
            var words = Core.Text.Split(what, ' ');
            var amounts = new Dictionary<string, int> { [""] = 12, ["more"] = 12, ["a little"] = 4, ["a bit"] = 4, ["a little bit"] = 4, ["a lot"] = 40 };
            if (words.Count == 0 || (words[0] != "up" && words[0] != "down")) return null;
            if (!amounts.TryGetValue(string.Join(" ", words.Skip(1)), out var amount)) return null;
            var lines = words[0] == "down" ? amount : -amount;
            lastScroll = (now, lines);
            return Local.One(new Step.Scroll(lines));
        }
        lastScroll = null;
        if (Fixed.TryGetValue(low, out var keys)) return Local.One(new Step.Key(keys));
        if (Shortcut(text, low) is { } shortcut) return new Local.Steps(shortcut);
        if (Chord(low) is { } chord) return Local.One(new Step.Key(chord));
        if (Rest("press") is { } key && Keys.Parse(Unhyphen(Strip(key.ToLowerInvariant(), "^the "))) is { } pressed) return Local.One(new Step.Key(pressed));
        if (Sites.Match(text) is { } web) return Local.One(web);
        if ((Rest("open up") ?? Rest("open") ?? Rest("launch") ?? Rest("start")) is { } name)
        {
            var app = Strip(Strip(name, @"(?i) (for me|now|again)$"), @"(?i)^(the|my) | (app|application|program)$");
            if (Core.Text.Split(app, ' ').Count > 4 || Tasky(app) ||
                new[] { "it", "this", "tab", "window", "new tab", "a new tab" }.Contains(app.ToLowerInvariant())) return null;
            return Local.One(new Step.Open(app));
        }
        if (Rest("type") is { } body)
        {
            if (Step.Unquote(body) is { } quoted) return Local.One(new Step.Type(null, quoted));
            var article = Hit(body, @"(?i)^(a|an|the|my|some|this|that)\b");
            return article || Tasky(body) ? null : Local.One(new Step.Type(null, body));
        }
        switch (low)
        {
            case "click": case "click here": case "click it": case "click that": case "click this": case "click on this": case "click on that": case "click there":
                return new Local.ClickPointer(1, false);
            case "double click": case "double-click": return new Local.ClickPointer(2, false);
            case "right click": case "right-click": return new Local.ClickPointer(1, true);
        }
        foreach (var verb in new[] { "click on", "click", "tap", "press", "hit", "choose", "select" })
            if (Rest(verb) is { } label) return new Local.ClickLabel(label);
        return null;
    }

    /// <summary>Lower case letters and digits only, with digit words turned into digits.</summary>
    public static string Key(string s)
    {
        var sb = new StringBuilder();
        foreach (var r in s.ToLowerInvariant().EnumerateRunes()) sb.Append(Core.Text.Alnum(r) ? r.ToString() : " ");
        return string.Join(" ", Core.Text.Split(sb.ToString(), ' ').Select(w => Digits.TryGetValue(w, out var d) ? d : w));
    }

    /// <summary>Speech writes "seven" where a button may be named "7".</summary>
    private static readonly Dictionary<string, string> Digits = new()
    {
        ["zero"] = "0", ["one"] = "1", ["two"] = "2", ["three"] = "3", ["four"] = "4", ["five"] = "5",
        ["six"] = "6", ["seven"] = "7", ["eight"] = "8", ["nine"] = "9", ["ten"] = "10",
    };

    /// <summary>Only a single exact match clicks locally. Two matches go to the model. Returns the index or null.</summary>
    public static int? Find(string spoken, IReadOnlyList<Target> targets)
    {
        var full = Key(spoken); var noArticle = Strip(full, "^the ");
        var bare = Strip(noArticle, " (button|link|tab|checkbox|box|icon|menu|field)$");
        foreach (var wanted in new[] { full, noArticle, bare })
        {
            if (wanted.Length == 0) continue;
            var hits = Enumerable.Range(0, targets.Count).Where(i => Key(targets[i].Label) == wanted).ToList();
            if (hits.Count == 1) return hits[0];
            if (hits.Count > 1) return null;
        }
        return null;
    }
}
