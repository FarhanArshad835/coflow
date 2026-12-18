using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using OsmoDive.Core;

namespace OsmoDive.App;

internal sealed record Item(Target Target, AutomationElement Element);

internal sealed record Shot(Front Front, RectD Window, IReadOnlyList<Item> Items, bool Complete, double Ms)
{
    public int Pid => Front.Pid;
    public string App => Front.Name;
    public string Bundle => Front.Exe;
    public IReadOnlyList<Target> Targets { get; } = Items.Select(i => i.Target).ToList();
    /// <summary>False when only the title bar and window buttons answered.</summary>
    public bool HasPage => Items.Any(i => i.Target.Role != "menu" && i.Target.Role != "window button");
    /// <summary>The app runs as administrator, so Windows hides and blocks it.</summary>
    public bool Blocked { get; init; }
}

/// <summary>
/// Reads the front window through UI Automation (the Windows twin of Screen.swift).
/// Every call is blocking and must run off the UI thread: UI Automation may call back into OsmoDive's own windows.
/// </summary>
internal sealed class Screen : IDisposable
{
    // Mac: 300 ms, 3000 nodes, 260 controls. UI Automation costs one cross-process call per node with children,
    // so the time budget is longer here.
    public const int ScanBudgetMs = 800, MostNodes = 3000, MostItems = 260;

    private readonly UIA3Automation automation = new();
    private readonly CacheRequest cache;
    private readonly ConditionBase controls;
    private readonly ITreeWalker walker;
    private readonly int self = Environment.ProcessId;

    private static readonly HashSet<string> WindowButtons = new(StringComparer.OrdinalIgnoreCase)
    {
        "Minimize", "Maximize", "Restore", "Close", "MinimizeButton", "MaximizeButton", "RestoreButton", "CloseButton",
    };

    // Children of these are never controls of their own, so reading them only costs time.
    private static readonly HashSet<ControlType> Leaves = new()
    {
        ControlType.Text, ControlType.Edit, ControlType.Hyperlink, ControlType.CheckBox, ControlType.RadioButton, ControlType.Button,
        ControlType.Image, ControlType.ScrollBar, ControlType.Thumb, ControlType.ProgressBar, ControlType.Slider, ControlType.Separator,
    };

    public Screen()
    {
        // A hung app must not hang OsmoDive.
        automation.ConnectionTimeout = TimeSpan.FromSeconds(2);
        automation.TransactionTimeout = TimeSpan.FromSeconds(3);
        var e = automation.PropertyLibrary.Element;
        controls = new PropertyCondition(e.IsControlElement, true);
        cache = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full, TreeFilter = controls };
        foreach (var p in new[] { e.ControlType, e.Name, e.BoundingRectangle, e.IsEnabled, e.IsOffscreen, e.HelpText, e.IsPassword, e.FrameworkId, e.AriaRole, e.AutomationId, e.ProcessId })
            cache.Add(p);
        walker = automation.TreeWalkerFactory.GetControlViewWalker();
    }

    public void Dispose() => automation.Dispose();

    private readonly record struct Info(ControlType Type, string Name, RectD Box, bool Enabled, bool Offscreen, string Help, bool Password, string Framework, string Aria, string Id);

    /// <summary>One element's properties: from the cache inside a cache scope, else live.</summary>
    private static Info? Read(AutomationElement el)
    {
        try
        {
            var p = el.Properties;
            var r = p.BoundingRectangle.ValueOrDefault;
            return new Info(p.ControlType.ValueOrDefault, p.Name.ValueOrDefault ?? "", new RectD(r.X, r.Y, r.Width, r.Height),
                p.IsEnabled.ValueOrDefault, p.IsOffscreen.ValueOrDefault, p.HelpText.ValueOrDefault ?? "", p.IsPassword.ValueOrDefault,
                p.FrameworkId.ValueOrDefault ?? "", p.AriaRole.ValueOrDefault ?? "", p.AutomationId.ValueOrDefault ?? "");
        }
        catch (Exception e) { Native.Log("read", e); return null; }
    }

    private AutomationElement[] Children(AutomationElement el)
    {
        try { return el.FindAllChildren(controls); }
        catch (Exception e) { Native.Log("children", e); return Array.Empty<AutomationElement>(); }
    }

    private static bool Intersects(RectD a, RectD b) => a.MinX < b.MaxX && b.MinX < a.MaxX && a.MinY < b.MaxY && b.MinY < a.MaxY;
    private static bool Empty(RectD r) => r.Width <= 0 || r.Height <= 0;

    /// <summary>Web pages are a Document that holds the page's controls, not a text area.</summary>
    private static bool IsPage(Info i) => i.Framework is "Chrome" or "Gecko" || i.Aria is "document" or "application";

    private static string? Role(Info i, ControlType parent) => i.Type switch
    {
        ControlType.Button or ControlType.SplitButton => parent == ControlType.TitleBar || WindowButtons.Contains(i.Id) ? "window button" : "button",
        ControlType.CheckBox => "checkbox",
        ControlType.RadioButton => "radio",
        ControlType.Hyperlink => "link",
        ControlType.ComboBox => "popup",
        ControlType.MenuItem => parent == ControlType.MenuBar ? "menu" : "menuitem",
        // The search role comes from the app or page's own role, never from a label. Safety relies on that.
        ControlType.Edit => i.Password ? "password" : i.Aria is "searchbox" ? "search" : "field",
        ControlType.Document => IsPage(i) ? null : i.Password ? "password" : "textarea",
        ControlType.TabItem => "tab",
        ControlType.ListItem => "listitem",
        ControlType.DataItem => "row",
        ControlType.TreeItem => "treeitem",
        _ => null,
    };

    private static bool IsFieldRole(string role) => role is "field" or "textarea" or "search" or "password";

    /// <summary>Mac: title, description, then placeholder and help for fields. Never what is written inside a field.</summary>
    private string Label(AutomationElement el, Info i, string role)
    {
        var label = new[] { i.Name, i.Help }.Select(s => s.Trim()).FirstOrDefault(s => s.Length > 0) ?? "";
        if (label.Length == 0 && !IsFieldRole(role))
        {
            var left = 8;
            label = TextInside(Children(el), ref left);
        }
        return Native.Prefix(label, 120);
    }

    private string TextInside(AutomationElement[] nodes, ref int left)
    {
        foreach (var node in nodes)
        {
            if (left-- <= 0) break;
            if (Read(node) is not { } i || i.Type == ControlType.Edit || i.Password) continue;
            if (i.Name.Trim() is { Length: > 0 } s) return s;
            var deeper = TextInside(Children(node), ref left);
            if (deeper.Length > 0) return deeper;
        }
        return "";
    }

    private static bool? Checked(AutomationElement el, string role)
    {
        try
        {
            if (role == "checkbox" && el.Patterns.Toggle.TryGetPattern(out var t))
                return t.ToggleState.ValueOrDefault switch { ToggleState.On => true, ToggleState.Off => false, _ => null };
            if (role == "radio" && el.Patterns.SelectionItem.TryGetPattern(out var s)) return s.IsSelected.ValueOrDefault;
        }
        catch (Exception e) { Native.Log("checked", e); }
        return null;
    }

    private AutomationElement? Root(nint hwnd)
    {
        try { return automation.FromHandle(hwnd); }
        catch (Exception e) { Native.Log("root", e); return null; }
    }

    /// <summary>The numbered control list, as the AI sees it. Open menus and drop-downs of the same app come first.</summary>
    public Shot? Scan(Front front, int budgetMs = ScanBudgetMs)
    {
        var clock = Stopwatch.StartNew();
        var found = new List<(AutomationElement El, Info Info, string Role)>();
        RectD frame;
        int index = 0, total;
        using (cache.Activate())
        {
            if (Root(front.Hwnd) is not { } root || Read(root) is not { } top) return null;
            frame = Empty(top.Box) ? new RectD(-1e6, -1e6, 2e6, 2e6) : top.Box;
            var queue = new List<(AutomationElement El, bool InWindow, ControlType Parent, bool IsRoot)>();
            foreach (var popup in front.Popups())
                if (Root(popup) is { } p) queue.Add((p, false, ControlType.Window, false));
            queue.Add((root, true, ControlType.Unknown, true));
            while (index < queue.Count && index < MostNodes && found.Count < MostItems && clock.ElapsedMilliseconds < budgetMs)
            {
                var (node, inWindow, parent, isRoot) = queue[index++];
                if ((isRoot ? top : Read(node)) is not { } info) continue;
                var box = info.Box;
                // Scrolled away or outside the window: skip it and everything in it. Menus may hang outside.
                if (inWindow && !isRoot && !Empty(box) && !Intersects(box, frame) && info.Type != ControlType.Menu) continue;
                if (Role(info, parent) is { } role && box.Width > 2 && box.Height > 2 && info.Enabled && !info.Offscreen)
                    found.Add((node, info, role));
                if (Leaves.Contains(info.Type) || (info.Type == ControlType.Document && !IsPage(info))) continue;
                var kids = Children(node);
                foreach (var k in kids.Take(400)) queue.Add((k, inWindow && info.Type != ControlType.Menu, info.Type, false));
            }
            total = queue.Count;
        }
        // Labels may need the text inside, and check marks need a pattern. Both read live, outside the cache.
        var items = new List<Item>(found.Count);
        foreach (var (el, info, role) in found)
        {
            string label;
            using (cache.Activate()) label = Label(el, info, role);
            items.Add(new Item(new Target(role, label, role is "checkbox" or "radio" ? Checked(el, role) : null, info.Box), el));
        }
        return new Shot(front, frame, items, index == total, clock.Elapsed.TotalMilliseconds);
    }

    /// <summary>The control that has the keyboard, when it belongs to this app.</summary>
    public (Target Target, AutomationElement Element)? Focus(Front front)
    {
        try
        {
            var el = automation.FocusedElement();
            if (el is null || Read(el) is not { } info) return null;
            var pid = el.Properties.ProcessId.ValueOrDefault;
            if (pid != front.Pid && pid != front.AppPid) return null;
            var role = Role(info, ControlType.Unknown) ?? info.Type.ToString().ToLowerInvariant();
            return (new Target(role, Label(el, info, role), Checked(el, role), info.Box), el);
        }
        catch (Exception e) { Native.Log("focus", e); return null; }
    }

    /// <summary>The same control read again, so a stale or renamed control never gets a click.</summary>
    public Target? Current(AutomationElement el)
    {
        if (Read(el) is not { } info) return null;
        var role = Role(info, ControlType.Unknown) ?? info.Type.ToString().ToLowerInvariant();
        return new Target(role, Label(el, info, role), Checked(el, role), info.Box);
    }

    public enum Hit { Clear, Covered, OtherApp }

    /// <summary>What a real click at this point would hit.</summary>
    public Hit HitTest(AutomationElement el, PointD at, Front front)
    {
        try
        {
            var found = automation.FromPoint(new System.Drawing.Point((int)Math.Round(at.X), (int)Math.Round(at.Y)));
            if (found is null) return Hit.Covered;
            var pid = found.Properties.ProcessId.ValueOrDefault;
            if (pid == self) return Hit.Covered;
            if (pid != front.Pid && pid != front.AppPid) return Hit.OtherApp;
            AutomationElement? walk = found;
            for (int n = 0; n < 12 && walk is not null; n++)
            {
                if (walk.Equals(el)) return Hit.Clear;
                walk = walker.GetParent(walk);
            }
            return Hit.Covered;
        }
        catch (Exception e) { Native.Log("hit", e); return Hit.Covered; }
    }

    /// <summary>
    /// Uses the control without the mouse: Toggle for check boxes, Invoke for buttons and links, then Select or Expand.
    /// Invoke can wait until a dialog it opened is closed, so it gets a short time and then counts as done.
    /// </summary>
    public bool Press(Item it)
    {
        var el = it.Element;
        try
        {
            if (it.Target.Role == "checkbox" && el.Patterns.Toggle.TryGetPattern(out var toggle)) { toggle.Toggle(); return true; }
            if (el.Patterns.Invoke.TryGetPattern(out var invoke))
            {
                var run = Task.Run(invoke.Invoke);
                try { run.Wait(1500); } catch (AggregateException) { return false; }
                return true;
            }
            if (el.Patterns.SelectionItem.TryGetPattern(out var select)) { select.Select(); return true; }
            if (el.Patterns.ExpandCollapse.TryGetPattern(out var expand))
            {
                if (expand.ExpandCollapseState.ValueOrDefault == ExpandCollapseState.Expanded) expand.Collapse(); else expand.Expand();
                return true;
            }
            if (el.Patterns.Toggle.TryGetPattern(out var other)) { other.Toggle(); return true; }
        }
        catch (Exception e) { Native.Log("press", e); }
        return false;
    }

    /// <summary>
    /// Puts text into an empty native field in one go. Never on web pages and Electron apps: their scripts may not notice.
    /// Returns false to fall back to typing.
    /// </summary>
    public bool SetEmpty(AutomationElement el, string text)
    {
        try
        {
            if (Read(el) is not { } info || info.Type != ControlType.Edit || info.Password || IsPage(info) || info.Framework is "Chrome" or "Gecko" or "") return false;
            if (!el.Patterns.Value.TryGetPattern(out var value) || value.IsReadOnly.ValueOrDefault || (value.Value.ValueOrDefault ?? "").Length > 0) return false;
            value.SetValue(text);
            if (value.Value.ValueOrDefault == text) return true;
            value.SetValue("");
            return false;
        }
        catch (Exception e) { Native.Log("set value", e); return false; }
    }

    /// <summary>The cursor is in a search field that still holds an earlier search.</summary>
    public bool OldSearch(Front front)
    {
        if (Focus(front) is not { } f || f.Target.Role != "search") return false;
        try { return f.Element.Patterns.Value.TryGetPattern(out var v) && (v.Value.ValueOrDefault ?? "").Length > 0; }
        catch (Exception e) { Native.Log("old search", e); return false; }
    }

    /// <summary>Where things are in the window. It changes when the page moves, and says nothing about the content.</summary>
    public int? Layout(Front front)
    {
        var clock = Stopwatch.StartNew();
        using (cache.Activate())
        {
            if (Root(front.Hwnd) is not { } root) return null;
            var queue = new List<AutomationElement> { root };
            var hash = new HashCode();
            int i = 0;
            while (i < queue.Count && i < 500 && clock.ElapsedMilliseconds < 120)
            {
                var node = queue[i++];
                if (Read(node) is { } info) { hash.Add((int)info.Box.X); hash.Add((int)info.Box.Y); }
                queue.AddRange(Children(node).Take(60));
            }
            return i > 3 ? hash.ToHashCode() : null;
        }
    }

    /// <summary>
    /// What the window says, in reading order, for a request that needs an answer. Never what is inside text fields.
    /// Documents with no parts of their own (Notepad, Word) give their visible text through the Text pattern.
    /// </summary>
    public List<string> Words(Front front)
    {
        var clock = Stopwatch.StartNew();
        var output = new List<string>();
        var seen = new HashSet<string>();
        var documents = new List<AutomationElement>();
        void Add(string s) { s = s.Trim(); if (s.Length > 1 && output.Count < 90 && seen.Add(s)) output.Add(s); }
        using (cache.Activate())
        {
            if (Root(front.Hwnd) is not { } root || Read(root) is not { } top) return output;
            var frame = Empty(top.Box) ? new RectD(-1e6, -1e6, 2e6, 2e6) : top.Box;
            var stack = new Stack<AutomationElement>();
            stack.Push(root);
            int count = 0;
            while (stack.Count > 0 && count < 2500 && output.Count < 90 && clock.ElapsedMilliseconds < ScanBudgetMs)
            {
                var node = stack.Pop();
                count++;
                if (Read(node) is not { } info || info.Password || info.Type is ControlType.Edit or ControlType.ComboBox or ControlType.Menu) continue;
                if (count > 1 && !Empty(info.Box) && !Intersects(info.Box, frame)) continue;
                Add(info.Name); Add(info.Help);
                var kids = Children(node);
                if (kids.Length == 0 && info.Type == ControlType.Document && documents.Count < 2) documents.Add(node);
                foreach (var k in kids.Take(300).Reverse()) stack.Push(k);
            }
        }
        foreach (var doc in documents)
        {
            try
            {
                if (!doc.Patterns.Text.TryGetPattern(out var text)) continue;
                foreach (var range in text.GetVisibleRanges())
                    foreach (var line in (range.GetText(4000) ?? "").Split('\n')) Add(line);
            }
            catch (Exception e) { Native.Log("text", e); }
        }
        return output;
    }
}
