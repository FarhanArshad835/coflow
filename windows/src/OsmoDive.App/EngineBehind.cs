using System.Diagnostics;
using System.IO;
using OsmoDive.Core;

namespace OsmoDive.App;

/// <summary>
/// Working in the background: the request holds on to one window and acts in it with messages and UI Automation, so the
/// owner can go on in another window. Steps that need the real mouse or keyboard ask for them first.
/// </summary>
internal sealed partial class Engine
{
    /// <summary>The window this request works in: its own one in the background, else the one in front. Never the owner's by mistake.</summary>
    private Front? Now => job is { Quiet: true } q ? (q.Behind != 0 && Native.IsWindow(q.Behind) ? Front.Of(Behind.Top(q.Behind)) : null) : Front.Current();
    private nint NowWindow => job is { Quiet: true } ? Now?.Hwnd ?? 0 : Native.GetForegroundWindow();

    /// <summary>From here on this request stays in <paramref name="window"/> and leaves the owner's mouse and keyboard alone.</summary>
    private void Withdraw(Job j, nint window)
    {
        if (!settings.Background || j.Quiet || j.Borrowed || window == 0) return;
        j.Quiet = true; j.Behind = window;
        j.Trail.Add(Quietly.Note);
    }

    /// <summary>True when the owner's click or key belongs to them alone and the request goes on.</summary>
    private bool Theirs(nint window, bool switching)
    {
        if (!settings.Background || job is not { Borrowed: false } j || Listening) return false;
        var work = j.Quiet ? j.Behind : j.Home?.Hwnd ?? 0;
        if (work == 0 || Quietly.Stops(switching, window, work, Behind.Top(work))) return false;
        j.Touched = true;
        return true;
    }

    /// <summary>Asks for the real mouse and keyboard once. After a yes the request goes on in front, as without background work.</summary>
    private async Task Borrow(Job j, string why)
    {
        const string no = "failed: that needs the owner's mouse and keyboard, and they are using them. Do it another way or say that it is not possible in the background";
        if (j.Refused || (!settings.Asks && j.Touched)) throw new Miss(no);
        if (settings.Asks)
        {
            try { await Settle(j, new Verdict.Confirm($"I need your mouse and keyboard to {why}. Take over until this is done?")); }
            catch (DiveError) { j.Token.ThrowIfCancellationRequested(); j.Refused = true; throw new Miss(no); }
        }
        var window = Now?.Hwnd ?? j.Behind;
        if (window != 0 && !await Native.RaiseAsync(window) && !await Native.RaiseHardAsync(window)) throw new Miss("Windows did not bring that window to the front.");
        j.Quiet = false; j.Borrowed = true; j.Opened = window;
        Follow(j);
    }

    /// <summary>The result goes to the front only when the owner did nothing else meanwhile.</summary>
    private static void Present(Job j)
    {
        if (j.Quiet && !j.Touched && j.Behind != 0) Native.Raise(j.Behind);
    }

    /// <summary>
    /// A step in the background. Handled is false when the step must go the usual way: a click, which knows about the
    /// background itself, or anything after the owner lent the mouse.
    /// </summary>
    private async Task<(bool Handled, string? Did)> ActBehind(Job j, Step step, Shot? shot, Front front)
    {
        var token = j.Token;
        switch (step)
        {
            case Step.Click: return (false, null);
            case Step.Type when Safety.RunsCode(front.Exe): await Borrow(j, "type in " + front.Name); return (false, null);
            case Step.Type t: return (true, await TypeBehind(j, t, shot, front));
            case Step.Key k:
            {
                if (Quietly.Key(k.Keys) is not { } vk) { await Borrow(j, "press " + string.Join("+", k.Keys)); return (false, null); }
                NotBlocked(front);
                var was = j.Field is { } f ? await Task.Run(() => screen.Current(f.Element), token) : null;
                await Gate(j, step, null, was, front.Exe);
                token.ThrowIfCancellationRequested(); Same(front);
                await Task.Run(() => Behind.Key(front.Hwnd, vk), token);
                j.Acted();
                return (true, "pressed " + k.Keys[0]);
            }
            case Step.Point p: return (true, await PointBehind(j, p, shot, front));
            case Step.Scroll s:
            {
                NotBlocked(front);
                j.Field = null;
                var area = Eyes.WindowArea(front.Hwnd);
                Same(front);
                j.Acted();
                var before = await Task.Run(() => screen.Layout(front), token);
                await Task.Run(() => Behind.Wheel(front.Hwnd, new PointD(area.X + area.Width / 2, area.Y + area.Height / 2), s.Lines), token);
                await Task.Delay(180, token);
                if (before is null || await Task.Run(() => screen.Layout(front), token) != before) return (true, $"scrolled {s.Lines}");
                // Newer apps do not listen to wheel messages.
                var moved = await Task.Run(() => Behind.Stay(front.Hwnd, () => screen.Scroll(front, s.Lines)), token);
                return (true, moved ? $"scrolled {s.Lines}" : $"scrolled {s.Lines}, but the page did not move: that is its end");
            }
            case Step.Open o: return (true, await OpenBehind(j, o));
            case Step.Window w:
            {
                if (w.N < 1 || w.N > j.Places.Count) throw new Miss("That window is not on the list. Use windows first.");
                var (hwnd, of, place) = j.Places[w.N - 1];
                if (!j.Been.Contains(hwnd)) await Settle(j, Safety.CheckWindow(of.Name, of.Exe, j.Text, place.App), once: true);
                token.ThrowIfCancellationRequested();
                if (!Native.IsWindow(hwnd)) throw new Miss("That window is gone. Use windows again.");
                // The window the owner is busy in is theirs.
                if (j.Touched && hwnd == Native.GetForegroundWindow()) throw new Miss("the owner is using that window right now. Use another one or say so");
                j.Acted();
                Work(j, hwnd);
                return (true, "went to the window " + Prompt.Quote(place.App, 80));
            }
            case Step.Web w when await WebBehind(j, w) is { } did: return (true, did);
            case Step.Web: await Borrow(j, "open that page"); return (false, null);
            case Step.Drag: await Borrow(j, "drag"); return (false, null);
            case Step.Notifications: await Borrow(j, "open the notifications"); return (false, null);
            default: return (false, null);
        }
    }

    /// <summary>
    /// For the checks: one step in a window behind the owner's, through every usual gate and without the AI. "@Name" stands
    /// for the number of the control with that name, "?" for the field that a step without a number would take.
    /// </summary>
    internal async Task<string> TryBehind(nint window, string line)
    {
        var j = new Job(++count, line) { Quiet = true, Behind = window, Touched = true, Field = tried };
        job = j;
        try
        {
            Behind.Unfold(window);
            var shot = await Look(j);
            var at = System.Text.RegularExpressions.Regex.Match(line, "@([^\"]+?)\\s*(?=\"|$)");
            if (at.Success)
            {
                var i = shot.Items.ToList().FindIndex(x => x.Target.Label.StartsWith(at.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
                if (i < 0) return $"not there: {at.Groups[1].Value} among {string.Join(", ", shot.Targets.Select(t => t.Label).TakeLast(40))}";
                line = line.Replace(at.Value, (i + 1) + (line.Contains('"') ? " " : ""));
            }
            line = line.Replace(" ? ", " ");
            if (Step.Parse(line) is not { } step) return "not a step: " + line;
            if (step is Step.Pick pick) (step, shot) = await Picked(j, pick.Name, shot);
            var did = await Perform(j, step, shot) ?? "needs a new look";
            await Settled(j);
            return did;
        }
        catch (Miss m) { return "miss: " + m.Text; }
        catch (DiveError e) { return "refused: " + e.Message; }
        finally { tried = j.Field; if (job == j) job = null; }
    }
    private Item? tried;

    /// <summary>The request goes on in this window.</summary>
    private static void Work(Job j, nint hwnd)
    {
        Behind.Unfold(hwnd);
        j.Behind = hwnd; j.Opened = hwnd; j.Field = null;
        if (!j.Touched) Native.Raise(hwnd);
    }

    /// <summary>Presses a control, or puts the cursor in a field, without the mouse.</summary>
    private async Task PressBehind(Job j, Item it, Target now, Front front)
    {
        var at = new PointD(now.Rect.X + now.Rect.Width / 2, now.Rect.Y + now.Rect.Height / 2);
        var field = now.IsField || now.Role == "password";
        await Task.Run(() =>
        {
            // A page puts the cursor where the click lands. Native fields and buttons take UI Automation.
            if (field && screen.IsWeb(it.Element)) Behind.Click(front.Hwnd, at);
            else if (field) Behind.Stay(front.Hwnd, () => screen.Enter(it.Element));
            else if (!Behind.Stay(front.Hwnd, () => screen.Press(it))) Behind.Click(front.Hwnd, at);
        }, j.Token);
        j.Field = field ? it : null;
        j.Acted();
    }

    private async Task<string?> TypeBehind(Job j, Step.Type t, Shot? shot, Front front)
    {
        var token = j.Token;
        NotBlocked(front);
        Item it;
        if (t.N is { } n) it = shot is not null && n >= 1 && n <= shot.Items.Count ? shot.Items[n - 1] : throw new Miss("That control is not on the list.");
        else if (j.Field is { } had) it = had;
        else
        {
            var fields = (await Task.Run(() => screen.Scan(front), token))?.Items.Where(i => i.Target.IsField).ToList() ?? new();
            var big = fields.Where(i => i.Target.Role == "textarea").ToList();
            it = fields.Count == 1 ? fields[0] : big.Count == 1 ? big[0] : throw new Miss("Say which field with its number: type N \"text\".");
        }
        var now = await Task.Run(() => screen.Current(it.Element), token);
        if (now is null || now.Role != it.Target.Role || (now.Label != it.Target.Label && t.N is not null)) return null;
        if (!(now.IsField || now.Role == "password")) throw new Miss("That is not a text field. Use the number of a field.");
        await Gate(j, t, null, now, front.Exe);
        if (now.Role != "search") j.Typed.Add(front.Hwnd);
        token.ThrowIfCancellationRequested(); Same(front);
        // The owner may have waited a while at the question: the field must be what was approved.
        var after = await Task.Run(() => screen.Current(it.Element), token);
        if (after is null || after.Role != now.Role || after.Label != now.Label) throw new Miss("That field changed. Look again.");
        await PressBehind(j, it, after, front);
        await Task.Delay(60, token);
        var chars = new System.Globalization.StringInfo(t.Text).LengthInTextElements;
        // Enter at the end sends or moves on, so it stays a key.
        var body = t.Text.TrimEnd('\n'); var enters = t.Text.Length - body.Length;
        var start = await Task.Run(() => screen.TextOf(it.Element), token);
        void Ok() { token.ThrowIfCancellationRequested(); if (!Native.IsWindow(front.Hwnd)) throw new Miss("That window is gone."); }
        Task<bool> Set(string text, bool replace) => Task.Run(() => Behind.Stay(front.Hwnd, () => screen.SetText(it.Element, text, replace)), token);
        Task Letters(string text) => Task.Run(() => Behind.Text(front.Hwnd, text, Ok), token);
        async Task<string?> Shown()
        {
            string? shown = null;
            for (int n = 0; n < 8; n++) { await Task.Delay(60, token); shown = await Task.Run(() => screen.TextOf(it.Element), token); if (shown is null || shown != start) break; }
            return shown;
        }
        var web = await Task.Run(() => screen.IsWeb(it.Element), token);
        string? end = start;
        if (body.Length > 0)
        {
            // Pages listen for letters: chat boxes miss text that is only put there, and a length limit counts letters only.
            if (web && body.Length <= 500 && !body.Contains('\n'))
            {
                if (now.Role == "search" && !string.IsNullOrEmpty(start)) { await Set("", true); start = ""; }
                await Task.Run(() => Behind.Key(front.Hwnd, 0x23), token);
                await Letters(body);
                end = await Shown();
                if (end is not null && end == start) { await Set(body, false); end = await Shown(); }
            }
            else
            {
                // A line break as a key would send a chat message half way, so this text goes in whole.
                var set = await Set(body, now.Role == "search");
                // One letter and Backspace tell the page about it.
                if (set && web) { await Letters(" "); await Task.Run(() => Behind.Key(front.Hwnd, 0x08), token); }
                else if (!set && (!web || !body.Contains('\n'))) await Letters(body);
                end = await Shown();
            }
        }
        if (body.Length > 0 && end is not null && !end.Contains(Screen.Even(body), StringComparison.Ordinal))
            return end == start ? $"typed {chars} characters, but the field does not show them: it may not take text in the background" : $"typed {chars} characters, but the field does not show them as written: read it and correct it";
        for (int i = 0; i < enters; i++) await Task.Run(() => Behind.Key(front.Hwnd, 0x0D), token);
        return $"typed {chars} characters";
    }

    private async Task<string?> PointBehind(Job j, Step.Point p, Shot? shot, Front front)
    {
        var token = j.Token;
        NotBlocked(front);
        var picture = j.Picture ?? (j.Shifted ? null : j.View);
        var (of, area) = j.Picture is null ? (j.ViewFront, j.ViewWindow) : (j.PictureFront, j.PictureWindow);
        if (picture?.Place(p.X, p.Y) is not { } place) throw new Miss("That place needs a new picture. Use see first.");
        j.Picture = null;
        bool Still() => of?.Hwnd == front.Hwnd && NowWindow == front.Hwnd && Eyes.WindowArea(front.Hwnd) == area;
        if (!Still()) throw new Miss("The window changed since the picture. Use see again.");
        // Other windows may lie over this one, so what is there comes from its own controls, the smallest one first.
        var control = (await Task.Run(() => screen.Scan(front), token))?.Targets.Where(t => t.Rect.Contains(place)).OrderBy(t => t.Rect.Width * t.Rect.Height).FirstOrDefault();
        await Gate(j, p, control, null, front.Exe);
        token.ThrowIfCancellationRequested(); Same(front);
        if (!Still()) throw new Miss("That place changed. Use see again.");
        await Task.Run(() => Behind.Click(front.Hwnd, place), token);
        j.Field = null; j.Dabs.Add(place);
        j.Acted();
        return $"clicked {Prompt.Quote(p.Name, 50)} in the picture";
    }

    private async Task<string> OpenBehind(Job j, Step.Open o)
    {
        if (apps!.Find(o.Name) is not { } found) throw new Miss($"I can't find an app called {o.Name}.");
        var entry = found.Entry;
        var browser = entry.Exe is { } program && Browsers.Contains(Path.GetFileName(program));
        if (!browser) await Settle(j, Safety.CheckOpen(entry.Name, entry.Kind == "folder" ? null : entry.Exe ?? "", found.Exact ? o.Name : null, j.Text), once: true);
        j.Token.ThrowIfCancellationRequested();
        j.Acted();
        var user = Native.GetForegroundWindow();
        // The browser window the owner works in stays theirs: this request gets its own.
        if (browser && j.Touched && Apps.WindowsOf(Path.GetFileName(entry.Exe!)).Any(w => w.Window == user)
            && await NewWindow(j, Native.ExePath(Native.Pid(user)), "") is { } own) { Work(j, own); return "opened " + o.Name + " in a new window"; }
        var came = await apps.Open(entry, j.Token, () => j.Touched);
        if (came.Window == 0) return Launch.Record(Came.NotSeen, o.Name);
        Work(j, came.Window);
        j.Fading = came.New;
        return "opened " + o.Name;
    }

    /// <summary>Opens an address in a new browser window. Null when it needs the usual way.</summary>
    private async Task<string?> WebBehind(Job j, Step.Web w)
    {
        // Text on a screen must not be able to send the owner to an address they never said.
        if (w.Site.Contains('.') && Safety.SaidAddress(w.Site, j.Text) is null) throw new Miss("I only open addresses you say. Use web google with their words.");
        var url = Sites.Url(w.Site, w.Query) ?? throw new Miss("I can't open that site.");
        // "Open Brave and search" stays in Brave, whatever the default browser is.
        var path = Now is { } here && Browsers.Contains(here.Exe) ? Native.ExePath(here.Pid) : Native.DefaultBrowser();
        if (url.Scheme is not ("http" or "https") || path is null || Quietly.NewWindow(Path.GetFileName(path), url.AbsoluteUri) is null) return null;
        await Settle(j, Safety.CheckWeb(w.Site, w.Query, j.Text, j.OnScreen), once: true);
        j.Token.ThrowIfCancellationRequested();
        j.Acted();
        if (await NewWindow(j, path, url.AbsoluteUri) is not { } own) throw new Miss("The browser did not show the page yet. Look at the windows list.");
        Work(j, own);
        return w.Query.Length == 0 ? "opened " + w.Site : "searched " + w.Site;
    }

    /// <summary>A browser window of the request's own. The owner's window gets the front back when they are busy.</summary>
    private static async Task<nint?> NewWindow(Job j, string? path, string address)
    {
        if (path is null || Quietly.NewWindow(Path.GetFileName(path), address) is not { } args) return null;
        var exe = Path.GetFileName(path);
        var user = Native.GetForegroundWindow();
        var had = Apps.WindowsOf(exe).Select(x => x.Window).ToHashSet();
        using (Process.Start(new ProcessStartInfo(path, args) { UseShellExecute = false })) { }
        var clock = Stopwatch.StartNew();
        nint own = 0;
        while (clock.ElapsedMilliseconds < 6000 && own == 0)
        {
            await Task.Delay(20, j.Token);
            own = Apps.WindowsOf(exe).Select(x => x.Window).FirstOrDefault(x => !had.Contains(x));
        }
        if (own == 0) return null;
        for (int n = 0; j.Touched && n < 20; n++) { Behind.GiveBack(user, own); await Task.Delay(20, j.Token); }
        return own;
    }
}
