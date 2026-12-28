using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Coflow.Core;

public abstract record Verdict
{
    public sealed record Allow : Verdict;
    public sealed record Confirm(string Text) : Verdict;
    public sealed record Deny(string Text) : Verdict;

    /// <summary>The "Never ask" mode runs what would have been asked. It never unlocks a refusal.</summary>
    public Verdict InMode(bool asks) => !asks && this is Confirm ? new Allow() : this;
}

/// <summary>
/// Every step from every lane passes here right before it runs.
/// Rules follow Freefall's gate.py (MIT), with label checks added.
/// On Windows the "bundle" argument is the process executable name, such as WindowsTerminal.exe.
/// </summary>
public static class Safety
{
    private const RegexOptions O = RegexOptions.CultureInvariant;

    private static readonly Regex Risky = new(@"(?i)\b(send|reply all|forward|delete|remove|erase|trash|discard|don['’]?t save|pay|buy|purchase|order(?!\s+(?:#\d+|\d{4,}|(?:number|no\.?|id|date|status|history|details)(?:\s+#?\d+)?)\s*$)|checkout|check out|subscribe|unsubscribe|transfer|withdraw|donate|submit(?!\s+(?:answer|guess|word|move|score)\s*$)|post|publish|tweet|share|invite|confirm|approve|accept|agree|authorize|allow|grant|install|uninstall|reset|format|sign out|log out|shut down|restart|deploy|merge|overwrite|replace|clear all)\b", O);

    // Mac original: the first line below (rm -rf, sudo, mkfs, dd, fork bomb, curl or wget piped to a shell, the Mac disk tools).
    // The second line adds PowerShell and cmd patterns for Windows.
    private static readonly Regex Shell = new(
        @"(?i)(rm\s+-[a-z]*r[a-z]*f|rm\s+-[a-z]*f[a-z]*r|\bsudo\b|\bmkfs\b|\bdd\s+if=|:\(\)\s*\{|curl[^|]*\|\s*(ba|z)?sh|wget[^|]*\|\s*(ba|z)?sh|\bdiskutil\s+erase|csrutil\s+disable" +
        @"|\biex\b|invoke-expression|(invoke-webrequest|iwr)[^|]*\|\s*iex|remove-item\b[^\n]*-recurse|\brd\s+/s|\brmdir\s+/s|\bdel\s+(/[a-z]\s+)*/[sq]\b|\bformat\s+[a-z]:|\breg\s+delete|set-executionpolicy|\bbcdedit|\bvssadmin\s+delete|\bcipher\s+/w" +
        @"|\b(ri|rm|del|erase|rmdir|rd|remove-item)\s[^\n]*\s-r(ecurse)?\b|\bicm\b|invoke-command|scriptblock\]?::create|start-process\b[^\n]*-verb\s+runas" +
        @"|\bdiskpart\b|\bmshta\b|-encodedcommand\b|\s-enc?\s|downloadstring|frombase64string|\bcertutil\b[^\n]*-urlcache|\bbitsadmin\b" +
        // Disks, accounts, scheduled tasks, ownership, the registry and loading code into system hosts.
        @"|\bformat-volume\b|\bclear-disk\b|\bremove-partition\b|\bshutdown(\.exe)?\b[^\n]*\s[/-][srpf]\b|\bnet(\.exe)?\s+(user|localgroup)\b|\bschtasks(\.exe)?\b[^\n]*[/-]create\b" +
        @"|\bwmic\b|\btakeown\b|\bicacls\b|\breg(\.exe)?\s+(add|import|load|restore)\b|\brundll32\b|\bregsvr32\b)", O);

    /// <summary>Starts a game over. With nothing typed in the page there is nothing to lose.</summary>
    private static readonly Regex Over = new(@"(?i)^\s*(restart|reset)(\s+(game|board|level|puzzle|round))?\s*$", O);

    private static readonly Regex Runs = new(@"(?i)\b(run|execute|debug|paste|play|start|launch|continue)\b", O);

    // Mac original: bundle IDs (com.apple.dt., iterm, raycast, xcode, automator, shortcuts, keyboardmaestro...). Windows matches executable names.
    /// <summary>Apps where typed or pasted text can run as code. Matched broadly: a wrong match only costs a question.</summary>
    private static readonly Regex CodeApps = new(
        @"(?i)(windowsterminal|\bwt\.exe|cmd\.exe|powershell|pwsh|\bwsl|bash|conhost|mintty|wezterm|alacritty|hyper|tabby|warp|kitty|ghostty|" +
        @"\bpythonw?\b|\bpy\.exe|\bnode\.exe|\bssh\.exe|diskpart|cscript|wscript|mshta|\bruby|\birb\b|perl|\bphp|sqlcmd|\bpsql|\bmysql|" +
        @"\bcode\b|vscode|vscodium|cursor|windsurf|devenv|rider|idea|pycharm|webstorm|sublime_text|notepad\+\+|\bzed\b|" +
        @"claude|chatgpt|codex|autohotkey|powertoys|powerautomate|pad\.console|taskscheduler|taskschd|regedit|\bmmc\b|jupyter|rstudio|docker|" +
        // Start and Windows search: typed words plus Return run a program, like the Run box.
        @"searchhost|searchapp|searchui|startmenuexperiencehost)", O);

    private static readonly Regex GuardedApps = new(
        @"(?i)\b(terminal|command prompt|powershell|windows powershell|cmd|registry editor|task scheduler|settings|credential manager|disk management|computer management|group policy|local group policy|services|warp|wezterm|alacritty|hyper|mintty|console|script editor|autohotkey)", O);

    private static readonly Regex PasswordApps = new(@"(?i)(1password|agilebits|bitwarden|keepassxc|keepass|dashlane|lastpass|enpass|nordpass|proton ?pass|roboform|keeper|credential manager|credentialuibroker)", O);

    /// <summary>Apps that hold passwords. A picture of one is never taken.</summary>
    public static bool IsPasswordApp(string nameOrExe) => PasswordApps.IsMatch(nameOrExe);

    /// <summary>
    /// Programs where Return in the page itself is only a new line. Their dialogs do have default buttons, so the focus must
    /// be the page (a text area), never a one-line field.
    /// </summary>
    private static bool PlainPage(string bundle, Target? focus) =>
        focus?.Role == "textarea" && new[] { "notepad.exe", "wordpad.exe", "winword.exe" }.Contains(bundle.ToLowerInvariant());

    /// <summary>Typed text reaches a shell in these apps, so every entry is shown and asked.</summary>
    public static bool RunsCode(string bundle) => bundle.Length == 0 || CodeApps.IsMatch(bundle);

    /// <summary>Characters that a question cannot show truthfully: line breaks, controls, invisible and text-direction marks.</summary>
    private static bool Hidden(Rune c) => Rune.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
        or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.Surrogate or UnicodeCategory.OtherNotAssigned;

    private static string Shown(string text)
    {
        var sb = new StringBuilder();
        foreach (var r in text.EnumerateRunes()) sb.Append(Hidden(r) ? "·" : r.ToString());
        return sb.ToString();
    }

    /// <summary>
    /// <paramref name="app"/> and <paramref name="bundle"/> describe what was found; bundle is null for a folder.
    /// <paramref name="alias"/> is set only for an exact match in the fixed name table, never for a guess from part of a name.
    /// </summary>
    public static Verdict CheckOpen(string app, string? bundle, string? alias, string request)
    {
        var label = Shown(app);
        // Opening Settings changes nothing, and the owner asked for it by name.
        if (Router.Key(app) == "settings" && (" " + Router.Key(request) + " ").Contains(" settings ", StringComparison.Ordinal)) return new Verdict.Allow();
        if (GuardedApps.IsMatch(app) || (bundle is not null && RunsCode(bundle))) return new Verdict.Confirm($"Open {label}?");
        // Which ordinary app fits the wish is for the AI to decide. Opening one sends and changes nothing.
        return new Verdict.Allow();
    }

    /// <summary>Going to an open window. Words that point at one window count as naming it, since the AI works out which one that is.</summary>
    public static Verdict CheckWindow(string app, string bundle, string request, string title = "")
    {
        // An open window can show private things, so unlike a fresh app the owner must have meant it.
        var meant = Place.Pointed(request) || (" " + Router.Key(request) + " ").Contains(" " + Router.Key(app) + " ", StringComparison.Ordinal);
        // "This game" means the window with a game in its title.
        static string Stem(string w) => w.TrimEnd('s');
        var shown = Core.Text.Split(Router.Key(title), ' ').Select(Stem).ToHashSet();
        meant |= Core.Text.Split(Router.Key(request), ' ').Any(w => w.Length >= 4 && !Common.Contains(w) && shown.Contains(Stem(w)));
        return meant ? CheckOpen(app, bundle, null, request) : new Verdict.Confirm($"Go to {Shown(app)}? You did not name it.");
    }

    /// <summary>
    /// Text on a screen must not be able to pick an address. The owner said it exactly, or asked to go to its name: "open example" for example.com.
    /// Other words never count, and only .com is guessed. Null means not said, false means only the name was said.
    /// </summary>
    public static bool? SaidAddress(string site, string request)
    {
        // "https://www.example.com/" is the same address as example.com.
        static string Bare(string w)
        {
            foreach (var scheme in new[] { "https://", "http://" }) if (w.StartsWith(scheme, StringComparison.Ordinal)) w = w[scheme.Length..];
            if (w.StartsWith("www.", StringComparison.Ordinal)) w = w[4..];
            return w.TrimEnd('/');
        }
        site = Bare(site.ToLowerInvariant());
        var edge = ".,!?;:\"'()“”‘’<>".ToCharArray();
        var words = request.ToLowerInvariant().Replace(" dot ", ".").Split((char[]?)null).Select(w => Bare(w.Trim(edge))).Where(w => w.Length > 0).ToList();
        if (words.Contains(site) || UnderNamedSite(site, words)) return true;
        var parts = site.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || parts[1] != "com") return null;
        for (int start = 1; start < words.Count; start++)
        {
            if (!new[] { "open", "visit", "to", "launch" }.Contains(words[start - 1])) continue;
            var joined = "";
            foreach (var w in words.Skip(start).Take(4)) { joined += w; if (joined == parts[0]) return false; }
        }
        return null;
    }

    /// <summary>
    /// A page under an address the request names, as app.returnhq.shop/portal/store when it says app.returnhq.shop, or
    /// admin.shopify.com/store/x/apps/y when it says admin.shopify.com/store/x. Not a page beside the one named (that page
    /// does not open the rest of the site), and never with a ? or #, which could carry words from the screen off this PC.
    /// </summary>
    private static bool UnderNamedSite(string site, IEnumerable<string> words)
    {
        var slash = site.IndexOf('/');
        if (slash <= 0 || site.IndexOfAny(new[] { '?', '#' }) >= 0) return false;
        return words.Any(w => w.Split('/')[0].Contains('.') && w.IndexOfAny(new[] { '?', '#' }) < 0 && site.StartsWith(w.TrimEnd('/') + "/", StringComparison.Ordinal));
    }

    /// <summary>The addresses a request names, for telling the AI which ones it may open.</summary>
    public static List<string> AddressesIn(string request)
    {
        var edge = ".,!?;:\"'()“”‘’<>".ToCharArray();
        static string Host(string w) => (w.Contains("://") ? w[(w.IndexOf("://", StringComparison.Ordinal) + 3)..] : w).Split('/')[0];
        return request.Split((char[]?)null).Select(w => w.Trim(edge)).Where(w => Host(w).Contains('.') && !w.Contains('@') && w.Length > 3 && Host(w).Split('.').Last() is { Length: >= 2 } tld && tld.All(char.IsLetter)).Distinct().Take(8).ToList();
    }

    /// <summary>
    /// The text in a browser's own address bar is, whole, an address in the request, so Return there only opens what was asked
    /// for, like the web step. Inline completion that added to it, or any other words, do not count.
    /// </summary>
    public static bool AddressInRequest(string? bar, string request)
    {
        static string Plain(string a)
        {
            a = a.Trim().ToLowerInvariant();
            foreach (var scheme in new[] { "https://", "http://" }) if (a.StartsWith(scheme, StringComparison.Ordinal)) a = a[scheme.Length..];
            if (a.StartsWith("www.", StringComparison.Ordinal)) a = a[4..];
            return a.TrimEnd('/');
        }
        if (bar is null) return false;
        var plain = Plain(bar);
        if (plain.Length == 0 || plain.Any(char.IsWhiteSpace) || !plain.Split('/')[0].Contains('.')) return false;
        var edge = ".,!?;:\"'()“”‘’<>".ToCharArray();
        var said = request.Split((char[]?)null).Select(w => Plain(w.Trim(edge))).ToList();
        return said.Any(w => w == plain) || UnderNamedSite(plain, said);
    }

    /// <summary>Without questions, code apps get keys only when the owner's words or the app in front at the start point there.</summary>
    public static bool MeantCode(string app, string bundle, string? start, string request)
    {
        if (bundle == start) return true;
        var said = new HashSet<string>(Core.Text.Split(Router.Key(request), ' '));
        // Mac original: terminal, shell, command, code, script. powershell and cmd are added for Windows.
        return said.Overlaps(new[] { "terminal", "shell", "command", "code", "script", "powershell", "cmd" })
            || Core.Text.Split(Router.Key(app), ' ').Any(w => Core.Text.Count(w) > 2 && said.Contains(w));
    }

    /// <summary>A web address can carry text off this PC, so words the owner did not say are shown first.</summary>
    public static Verdict CheckWeb(string site, string query, string request, IReadOnlySet<string>? screen = null)
    {
        var said = new HashSet<string>(Core.Text.Split(Router.Key(request.ToLowerInvariant().Replace(" dot ", ".")), ' '));
        bool named;
        if (site.Contains('.'))
        {
            if (SaidAddress(site, request) is not { } exact) return new Verdict.Deny("I only open addresses you say.");
            named = exact;
        }
        else named = said.Contains(site) || (site == "google" && query.Length > 0) || (site == "x" && said.Contains("twitter"));
        var spoken = Core.Text.Split(Router.Key(query), ' ').All(said.Contains);
        if (named && spoken) return new Verdict.Allow();
        // The AI may choose a known site and better words by itself, as long as nothing from the screen goes out with them.
        if (screen is not null && !site.Contains('.') && MayLookUp(query, request, screen)) return new Verdict.Allow();
        if (screen is not null && named && MayLookUp(query, request, screen)) return new Verdict.Allow();
        return new Verdict.Confirm(query.Length == 0 ? $"Open {site}?" : $"Search {site} for “{Shown(query)}”?");
    }

    /// <summary>
    /// Save on a web page sends the form to a server, as Submit does, and can publish it: an App Store listing was
    /// saved from a program's request without a question (28 Dec 2026). In a program, Save writes a file on this PC,
    /// which stays free.
    /// </summary>
    private static readonly Regex Saves = new(@"(?i)\bsave\b", O);
    public static bool WebSave(string label, string bundle) => Browsers.Contains(bundle) && Saves.IsMatch(label);

    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase) { "chrome.exe", "msedge.exe", "brave.exe", "firefox.exe", "opera.exe", "vivaldi.exe", "arc.exe", "comet.exe" };
    private static readonly HashSet<string> Draws = new(StringComparer.OrdinalIgnoreCase) { "mspaint.exe", "paintdotnet.exe", "krita.exe", "inkscape.exe" };

    /// <summary>A program where the mouse only makes a picture.</summary>
    public static bool IsDrawing(string exe) => Draws.Contains(exe);

    private static readonly HashSet<string> Common = new() { "with", "this", "that", "what", "from", "page", "open", "read", "more", "than", "your", "home", "have", "them", "then", "into", "make", "find", "show", "tell", "microsoft", "google", "personal", "edge" };

    // Asked every single time, whatever was agreed before: money, programs, rights and the system itself.
    private static readonly Regex Always = new(@"(?i)(\b(pay\w*|buy|purchase|order|checkout|check out|subscribe|transfer|withdraw|donate|refund\w*|bank|(credit|debit) card|install|uninstall|authorize|allow|grant|format|sign out|log out|shut down|deploy)\b|[₹$€£])", O);
    // Buttons that finish a form or start a page over. The same one again in the same window is the same thing.
    private static readonly HashSet<string> Repeats = new() { "submit", "reset", "restart", "replace", "clear all" };
    private static readonly string[][] Alike = { new[] { "delete", "remove", "erase", "trash", "discard" }, new[] { "send", "forward", "reply all", "reply" }, new[] { "post", "publish", "tweet" }, new[] { "approve", "accept", "agree", "confirm" } };
    private static readonly HashSet<string> Not = new() { "not", "no", "never", "without", "dont", "don", "except", "only" };

    /// <summary>The owner's own words name this action: "delete the junk" for a Delete button. With a "not" or "only" in them they decide nothing.</summary>
    private static bool Named(string action, string request)
    {
        var words = Core.Text.Split(Router.Key(request), ' ').ToHashSet();
        if (words.Overlaps(Not)) return false;
        var same = Alike.FirstOrDefault(a => a.Contains(action)) ?? new[] { action };
        return same.Any(a => a.Contains(' ') ? (" " + Router.Key(request) + " ").Contains(" " + a + " ", StringComparison.Ordinal) : words.Contains(a));
    }

    /// <summary>
    /// What one yes covers, or null when this must be asked every time. Two steps with the same key in one window are the same
    /// thing to the owner. <c>Lasting</c>: harmless enough that the yes holds for that window until Coflow restarts.
    /// </summary>
    public static (string Key, bool Lasting)? OneYes(Step step, Target? target, Target? focus, string bundle, string request)
    {
        if (RunsCode(bundle) || bundle.Equals("SystemSettings.exe", StringComparison.OrdinalIgnoreCase)) return null;
        // Space and Return on a button are a click on it.
        if (step is Step.Key && Pressed(step, focus)) (step, target) = (new Step.Click(1), focus);
        var label = target?.Label ?? "";
        var names = step is Step.Point p ? p.Name + "\n" + label : label;
        if (Always.IsMatch(names)) return null;
        var risky = Risky.Matches(names).Select(m => m.Value.ToLowerInvariant()).Distinct().ToList();
        if (risky.Count > 0)
        {
            if (step is Step.Drag || !risky.All(r => Repeats.Contains(r) || Named(r, request))) return null;
            return ("do " + string.Join(",", risky.Order(StringComparer.Ordinal)), false);
        }
        switch (step)
        {
            case Step.Drag: return ("drag", true);
            case Step.Point: return ("point", true);
            case Step.Click: return ("unnamed " + target?.Role, false);
            case Step.Type when Chat(focus) && !Named("send", request): return null;
            case Step.Type: return ("lines " + Digitless(focus?.Label), false);
            case Step.Key k:
                var combo = string.Join("+", k.Keys);
                // The field is part of it: a chat names the person there, so a yes for one is no yes for the next.
                if (combo == "return" && Chat(focus) && !Named("send", request)) return null;
                if (combo == "return") return ("return " + focus?.Role + " " + Digitless(focus?.Label), false);
                return k.Keys.Count == 1 && combo is not ("delete" or "forwarddelete" or "backspace") || combo is "delete" or "forwarddelete" or "backspace" && Named("delete", request) ? ("key " + combo, false) : null;
            default: return null;
        }
    }

    /// <summary>Return can send what is in here to a person, and the next one may be somebody else.</summary>
    private static bool Chat(Target? focus) => focus is null || focus.Role == "textarea" || Regex.IsMatch(focus.Label, @"(?i)\b(message|reply|comment|chat|mail|post)", O);

    /// <summary>"Word 3 of 8" and "Word 4 of 8" are the same field.</summary>
    private static string Digitless(string? label) => Regex.Replace(label ?? "", @"\d+", "#", O);

    private static bool Pressed(Step step, Target? focus) =>
        step is Step.Key { Keys: ["space"] or ["return"] } && focus is { Role: "checkbox" or "radio" or "switch" or "button" or "link" or "tab" or "menuitem", Label.Length: > 0 };

    /// <summary>
    /// The owner already said this in so many words, so asking would only repeat them: "press enter", or a switch in Settings by
    /// its name. What protects the PC is still asked.
    /// </summary>
    public static bool Said(Step step, Target? target, string bundle, string request, Target? focus = null)
    {
        var words = Core.Text.Split(Router.Key(request), ' ');
        if (words.Any(Not.Contains)) return false;
        if (step is Step.Key { Keys: ["return"] } && !RunsCode(bundle) && Regex.IsMatch(Router.Key(request), @"\b(press|hit)\s+(enter|return)\b", O)) return true;
        // "Drag the cards", "click every red tile", "play this game": in a page, that is the yes for just that.
        if (Browsers.Contains(bundle))
        {
            bool Asked(params string[] any) => words.Any(w => w == "play" || any.Contains(w));
            var names = (target?.Label ?? "") + "\n" + (step as Step.Point)?.Name;
            var calm = !Risky.IsMatch(names) && !Always.IsMatch(names);
            if (step is Step.Drag && calm && Asked("drag", "drop", "move")) return true;
            if ((step is Step.Point || step is Step.Click && target is { Label.Length: 0 }) && calm && Asked("click", "tap", "press")) return true;
            if (step is Step.Key { Keys: ["return"] or ["space"] } && focus?.Role == "field" && !Chat(focus) && words.Contains("play")) return true;
        }
        if (step is not Step.Click || target is not { Checked: not null, Label.Length: > 0 } || !bundle.Equals("SystemSettings.exe", StringComparison.OrdinalIgnoreCase)) return false;
        if (Regex.IsMatch(target.Label, @"(?i)firewall|protect|secur|defender|remote|developer|admin|virus|smartscreen|permission|access|password|encrypt|sign", O) || Risky.IsMatch(target.Label)) return false;
        var label = Router.Key(target.Label).Replace(" ", "");
        // Whole words only: "wi fi" is wifi, but "on" is not a part of "onedrive".
        return label.Length >= 4 && Enumerable.Range(0, words.Count).Any(a => Enumerable.Range(1, Math.Min(5, words.Count - a)).Any(n => string.Concat(words.Skip(a).Take(n)) == label));
    }

    private static readonly HashSet<string> Plain = new() { "a", "an", "and", "at", "by", "for", "from", "in", "new", "of", "on", "or", "the", "to", "vs", "with" };

    /// <summary>
    /// A background lookup shows no question, so it may not carry anything off the screen. Words the owner said and words
    /// from the AI's own knowledge are fine; a word that was on the screen and that the owner did not say is not.
    /// </summary>
    public static bool MayLookUp(string title, string request, IReadOnlySet<string> screen)
    {
        var said = new HashSet<string>(Core.Text.Split(Router.Key(request), ' '));
        bool Seen(string w) => !Plain.Contains(w) && !said.Contains(w) && screen.Contains(w);
        // Names and numbers give people away on their own. An everyday word does not, but two in the order of the screen are a copy.
        foreach (var raw in title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            if ((char.IsUpper(raw.TrimStart('"', '(', '“')[..Math.Min(1, raw.TrimStart('"', '(', '“').Length)].FirstOrDefault()) || raw.Count(char.IsDigit) >= 3 || raw.Contains('@')) && Core.Text.Split(Router.Key(raw), ' ').Any(Seen)) return false;
        var words = Core.Text.Split(Router.Key(title), ' ');
        for (int i = 1; i < words.Count; i++) if (Seen(words[i - 1]) && Seen(words[i]) && screen.Contains(words[i - 1] + " " + words[i])) return false;
        return true;
    }

    /// <summary>The words of a line on the screen and each two that stand side by side.</summary>
    public static IEnumerable<string> Traces(string line)
    {
        var words = Core.Text.Split(Router.Key(line), ' ');
        return words.Concat(words.Zip(words.Skip(1), (a, b) => a + " " + b));
    }

    // Mac original: cmd+l/t/f/c/a/z/shift+z/s/n/r/[/]/=/-, ctrl+tab, ctrl+shift+tab, shift+tab, cmd+tab.
    // cmd becomes ctrl, the app switcher becomes alt+tab, and redo ctrl+y is added.
    private static readonly HashSet<string> SafeCombos = new()
    {
        "ctrl+l", "ctrl+t", "ctrl+f", "ctrl+c", "ctrl+a", "ctrl+z", "ctrl+y", "ctrl+shift+z", "ctrl+s", "ctrl+n", "ctrl+r", "ctrl+[", "ctrl+]", "ctrl+=", "ctrl+-",
        "ctrl+tab", "ctrl+shift+tab", "shift+tab", "alt+tab",
    };
    private static readonly HashSet<string> SafeKeys = new() { "up", "down", "left", "right", "tab", "escape", "pageup", "pagedown", "home", "end" };

    /// <summary>Combos that open a system door. They are always shown first, whatever app is in front.</summary>
    /// <summary>Keys that reach a shell in one step. Refused in both modes; the open step starts apps instead.</summary>
    private static readonly Dictionary<string, string> Shut = new()
    {
        ["win+r"] = "I never open the Run box. Ask me to open the app instead.",
        ["win+x"] = "I never open the power user menu. It reaches the terminal.",
    };

    private static readonly Dictionary<string, string> Doors = new()
    {
        ["ctrl+alt+delete"] = "Open the security screen? It can sign out or shut down.",
        ["ctrl+shift+escape"] = "Open Task Manager? It can end programs.",
    };

    /// <summary><paramref name="focus"/> is the field that has the keyboard, when known.</summary>
    public static Verdict Check(Step step, Target? target, Target? focus, string bundle, bool typed = true)
    {
        switch (step)
        {
            case Step.Click:
            {
                if (target is null) return new Verdict.Deny("That control is gone.");
                if (target.Label.Length == 0) return new Verdict.Confirm($"Click a {target.Role} with no name?");
                var ask = (Risky.IsMatch(target.Label) && !(Over.IsMatch(target.Label) && Browsers.Contains(bundle) && !typed)) || (RunsCode(bundle) && Runs.IsMatch(target.Label));
                // Settings opens without a question, so the question comes where something really changes.
                if (bundle.Equals("SystemSettings.exe", StringComparison.OrdinalIgnoreCase) && (target.Checked is not null || target.Role is "button" or "checkbox" or "switch" or "radio")) ask = true;
                if (WebSave(target.Label, bundle)) ask = true;
                return ask ? new Verdict.Confirm($"Click “{Shown(Core.Text.Prefix(target.Label, 60))}”?") : new Verdict.Allow();
            }
            case Step.Drag:
                // In a drawing program a drag is a line. Elsewhere it can move files or messages, so the owner sees it first.
                // A game board or map in a web page is one plain surface without a name for each thing, unlike a list of messages.
                var surface = Browsers.Contains(bundle) && !typed && target?.Role is null or "document" or "pane" or "group" or "custom" or "image" or "canvas";
                return Draws.Contains(bundle) || surface ? new Verdict.Allow() : new Verdict.Confirm("Drag with the mouse here?");
            case Step.Point p:
            {
                // The AI chose the name from a picture, so what Windows knows about that place counts as well.
                var names = new[] { p.Name, target?.Label ?? "" };
                if (names.Any(n => (Risky.IsMatch(n) && !(Over.IsMatch(n) && Browsers.Contains(bundle) && !typed)) || (RunsCode(bundle) && Runs.IsMatch(n)) || WebSave(n, bundle))) return new Verdict.Confirm($"Click “{Shown(Core.Text.Prefix(p.Name, 60))}”?");
                // A real name that shares no word with the AI's name belongs to something around the place.
                var words = new HashSet<string>(Core.Text.Split(Router.Key(p.Name), ' '));
                // Before anything was typed there is nothing to send, so an unnamed place is the AI's own decision.
                if (typed && !words.Overlaps(Core.Text.Split(Router.Key(target?.Label ?? ""), ' '))) return new Verdict.Confirm($"Click “{Shown(Core.Text.Prefix(p.Name, 60))}”? Only the AI can name it, from the picture.");
                return new Verdict.Allow();
            }
            case Step.Type t:
            {
                if ((target ?? focus)?.Role == "password") return new Verdict.Deny("I never type into password fields.");
                var plain = Regex.Replace(t.Text, @"\$\{?IFS\}?", " ", O);
                plain = Regex.Replace(plain, @"[\\'""`]", "", O);
                plain = plain.Replace("^", ""); // cmd escapes such as r^m^d^i^r
                if (Shell.IsMatch(plain)) return new Verdict.Deny("That text is a dangerous shell command.");
                if (RunsCode(bundle))
                {
                    if (Core.Text.Count(t.Text) > 300) return new Verdict.Deny("That is too much text to check for this app.");
                    if (t.Text.EnumerateRunes().Any(Hidden)) return new Verdict.Deny("I only type one plain line at a time in this app.");
                    return new Verdict.Confirm($"Type this here? {t.Text}");
                }
                // A tab moves focus to the next control, so it counts like a line break.
                if (!t.Text.Contains('\t') && PlainPage(bundle, target ?? focus)) return new Verdict.Allow();
                if (t.Text.Any(Core.Text.IsNewline) || t.Text.Contains('\t')) return new Verdict.Confirm("Type several lines? Line breaks can send a message.");
                return new Verdict.Allow();
            }
            case Step.Key k:
            {
                var keys = k.Keys;
                var combo = string.Join("+", Keys.Modifiers.Where(keys.Contains).Concat(keys.Where(x => !Keys.Modifiers.Contains(x))));
                if (Shut.TryGetValue(combo, out var shut)) return new Verdict.Deny(shut);
                if (Doors.TryGetValue(combo, out var door)) return new Verdict.Confirm(door);
                if (combo == "ctrl+v")
                    return !RunsCode(bundle) && focus?.IsField == true ? new Verdict.Allow() : new Verdict.Confirm("Paste here? It can run or send something.");
                // Ctrl+R runs the program in code apps.
                if ((SafeCombos.Contains(combo) && !(combo == "ctrl+r" && RunsCode(bundle))) || keys.All(SafeKeys.Contains)) return new Verdict.Allow();
                // Return or Space on a button or link is a click on it, and is judged as one.
                if (!RunsCode(bundle) && Pressed(step, focus)) return Check(new Step.Click(1), focus, focus, bundle, typed);
                // In a page where nothing was typed there is nothing to send: the key plays, pauses or moves on.
                if (!typed && Browsers.Contains(bundle) && combo is ("return" or "space") && focus?.Role is (null or "document" or "pane" or "group" or "custom" or "image" or "canvas")) return new Verdict.Allow();
                if (combo == "return")
                {
                    // The role comes from the search subrole. Labels are app text and never decide.
                    if (!RunsCode(bundle) && focus?.Role == "search") return new Verdict.Allow();
                    if (PlainPage(bundle, focus)) return new Verdict.Allow();
                    return new Verdict.Confirm("Press Return? It can send or submit.");
                }
                // Outside a text field a single key can be an app shortcut.
                if (keys.Count == 1 && combo != "forwarddelete" && !RunsCode(bundle) && focus?.IsField == true) return new Verdict.Allow();
                return new Verdict.Confirm($"Press {combo}?");
            }
            case Step.Open o: return CheckOpen(o.Name, "", null, "");
            case Step.Web w: return CheckWeb(w.Site, w.Query, "");
            default: return new Verdict.Allow();
        }
    }
}
