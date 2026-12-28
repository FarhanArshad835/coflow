using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Coflow.Core;

namespace Coflow.App;

/// <summary>
/// Page steps: a browser page through the Coflow extension, behind the owner's window and without their mouse and keyboard.
/// The same questions as for clicks and typing come first; a script and an upload always ask.
/// </summary>
internal sealed partial class Engine
{
    /// <summary>What a page step left for the next turn: the page's controls and text, a script's result, the console.</summary>
    private static readonly Regex ControlLine = new($@"^({Step.RefPattern}) (\S+) ""(.*?)""", RegexOptions.Compiled);
    private static bool IsRef(string? s) => s is not null && Regex.IsMatch(s, $"^{Step.RefPattern}$");

    private async Task<string> PageStep(Job j, Step.Page p, Shot shot)
    {
        var front = shot.Front;
        if (!IsBrowser(front.Exe)) throw new Miss("page steps work only in a browser window");
        var link = await Bridge.Await(front.Pid, j.Token, front.Exe);
        if (link is null && !Bridge.Seen(front.Pid, front.Exe)) Native.Log("bridge none", new InvalidOperationException($"pid {front.Pid}, exe {front.Exe}, path {Native.ExePath(front.Pid) ?? "unknown"}, window {front.Hwnd}"));
        // The extension in ANOTHER browser: the AI wrote page while a Chrome window was in front, though the request
        // said Brave (seen in the log, 28 Dec 2026). Telling it to add the extension sent it nowhere; naming the
        // browser that has it sends it there.
        var elsewhere = Bridge.KnownBrowsers().Where(b => !b.Equals(front.Exe, StringComparison.OrdinalIgnoreCase)).Select(Bridge.BrowserName).ToList();
        if (link is null) throw new Miss(Bridge.Seen(front.Pid, front.Exe)
                ? "the Coflow extension in this browser is not answering right now: its link dropped, and it usually comes back within a minute. Try page again in a moment; until then use the usual steps"
                : elsewhere.Count > 0
                    ? $"this window is {Bridge.BrowserName(front.Exe)}, which has no Coflow extension; {string.Join(" and ", elsewhere)} has it. Go to a {elsewhere[0]} window first (window, or open {elsewhere[0]}), then use page there"
                    : $"the Coflow extension is not in this browser. The owner adds it once: on the browser's extensions page turn on Developer mode, choose Load unpacked and pick the folder {Bridge.Folder}. Until then use the usual steps");
        // Every page step keeps the tab drawn through the debugger while the request works (a window behind the owner's
        // is not drawn otherwise), so the debugger always comes off at the end.
        j.PageDebugger = true;
        var (tab, window) = await TabOf(j, link, front);
        JsonObject Ask(string op) => new() { ["op"] = op, ["tab"] = tab };
        string Host() => Uri.TryCreate(j.PageUrl, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host : "this page";
        (string Role, string Name) Control(string? id) =>
            id is not null && j.PageControls.TryGetValue(id, out var c) ? c : throw new Miss($"{id} is not among the page's controls: write page to read the page first");
        // A ref from before (an earlier request, or before the page was read in this one) may still be on the page: its
        // name comes from a quick read first, which the questions need.
        if (p.Verb is "click" or "fill" or "choose" or "upload" or "drag" && new[] { p.Ref, p.To }.Any(r => IsRef(r) && !j.PageControls.ContainsKey(r!)))
            if (await link.Call(Ask("read"), j.Token) is JsonObject quick)
                foreach (var line in (quick["controls"] as JsonArray ?? new()).Select(c => (string?)c ?? ""))
                    if (ControlLine.Match(line) is { Success: true } m) j.PageControls[m.Groups[1].Value] = (m.Groups[2].Value, m.Groups[3].Value);
        switch (p.Verb)
        {
            case "read":
            {
                var count = FillPage(j, await link.Call(Ask("read"), j.Token) as JsonObject ?? throw new Miss("the page gave nothing back"));
                j.PageStale = false;
                return $"read the page through the extension: {count} controls and its text, also what is off screen";
            }
            case "click":
            {
                var (role, name) = Control(p.Ref);
                await Gate(j, new Step.Click(0), new Target(role, name), null, front.Exe);
                var did = (string?)await link.Call(Ask("click").With("ref", p.Ref), j.Token);
                return Acted(j, $"page: {did}");
            }
            case "fill":
            {
                var (role, name) = Control(p.Ref);
                if (j.PageText.Any(l => l.StartsWith(p.Ref + " ", StringComparison.Ordinal) && l.EndsWith("(password)", StringComparison.Ordinal)))
                    throw new Miss("that is a password field: Coflow never types passwords. Ask the owner to type it");
                var field = new Target(role, name);
                await Gate(j, new Step.Type(null, p.Text ?? ""), field, field, front.Exe);
                var did = (string?)await link.Call(Ask("fill").With("ref", p.Ref).With("value", p.Text ?? ""), j.Token);
                j.Typed.Add(front.Hwnd);
                return Acted(j, $"page: {p.Ref} {did}");
            }
            case "choose":
            {
                var (role, name) = Control(p.Ref);
                await Gate(j, new Step.Click(0), new Target("option", p.Text ?? ""), null, front.Exe);
                var did = (string?)await link.Call(Ask("choose").With("ref", p.Ref).With("value", p.Text ?? ""), j.Token);
                return Acted(j, $"page: in {Prompt.Quote(name, 40)} {did}");
            }
            case "key":
            {
                await Gate(j, new Step.Key(p.Text!.Split('+')), null, null, front.Exe);
                j.PageDebugger = true;
                var did = (string?)await link.Call(Ask("key").With("keys", p.Text), j.Token);
                return Acted(j, $"page: {did}");
            }
            case "drag":
            {
                string Named(string? end) => IsRef(end) ? Control(end).Name : end ?? "";
                var (from, to) = (Named(p.Ref), Named(p.To));
                await Settle(j, new Verdict.Confirm($"Drag “{Native.Prefix(from, 40)}” onto “{Native.Prefix(to, 40)}” in {Host()}?"), once: true);
                j.PageDebugger = true;
                var did = (string?)await link.Call(Ask("drag").With("ref", p.Ref).With("to", p.To), j.Token);
                return Acted(j, $"page: {did}");
            }
            case "upload":
            {
                Control(p.Ref);
                var file = Environment.ExpandEnvironmentVariables(p.Text ?? "");
                if (!Path.IsPathFullyQualified(file) || !File.Exists(file)) throw new Miss($"there is no file {Prompt.Quote(file, 80)}: give its whole path, as files can list a folder");
                // A file leaving the PC is the owner's decision, every time.
                await Settle(j, new Verdict.Confirm($"Upload “{Path.GetFileName(file)}” to {Host()}?"));
                j.PageDebugger = true;
                var did = (string?)await link.Call(Ask("upload").With("ref", p.Ref).With("files", new JsonArray(file)), j.Token);
                return Acted(j, $"page: {did}");
            }
            case "js":
            {
                // A script can do anything a click can, and more: the owner says yes once for this request.
                await Settle(j, new Verdict.Confirm($"Run a script in {Host()}? It can read and change this page."), once: true);
                j.PageDebugger = true;
                var result = (string?)await link.Call(Ask("js").With("code", p.Text).With("frame", p.Ref), j.Token, 30) ?? "";
                j.PageText.RemoveAll(l => l.StartsWith("script result", StringComparison.Ordinal));
                j.PageText.Add("script result: " + result);
                j.Acted(); j.PageStale = true;
                return "ran the script in the page; its result is in the text, and your next turn shows the page as it is then";
            }
            case "wait":
                return "page: " + (string?)await link.Call(Ask("wait").With("text", p.Text).With("ms", 10000), j.Token, 15);
            case "console":
            {
                j.PageDebugger = true;
                var list = await link.Call(Ask("console"), j.Token) as JsonArray ?? new();
                j.PageText.RemoveAll(l => l.StartsWith("console ", StringComparison.Ordinal));
                j.PageText.AddRange(list.OfType<JsonObject>().Select(e => $"console {e["level"]}: {e["text"]}"));
                return $"read the page's console: {list.Count} messages, in the text";
            }
            case "network":
            {
                j.PageDebugger = true;
                var got = await link.Call(Ask("network"), j.Token) as JsonObject ?? new();
                var list = got["requests"] as JsonArray ?? new();
                j.PageText.RemoveAll(l => l.StartsWith("request ", StringComparison.Ordinal));
                j.PageText.AddRange(list.OfType<JsonObject>().Select(e => $"request {e["status"]} {e["type"]} {e["url"]}{(e["error"] is { } er ? " " + er : "")}"));
                return got["started"]?.GetValue<bool>() == true
                    ? "started recording the page's requests: act on the page, then write page network again to see them"
                    : $"read the page's requests: {list.Count}, in the text";
            }
            case "zoom":
                return "page: " + (string?)await link.Call(Ask("zoom").With("percent", int.Parse(p.Text!)), j.Token);
            case "tabs":
            {
                var tabs = await TabsOf(link, window, j.Token);
                j.PageTabs = tabs.Select(t => t.Id).ToList();
                j.PageText.RemoveAll(l => l.StartsWith("tab ", StringComparison.Ordinal));
                j.PageText.AddRange(tabs.Select((t, i) => $"tab {i + 1}: {t.Title} ({t.Url}){(t.Id == tab ? " (in front)" : "")}"));
                return $"listed the {tabs.Count} tabs of this window, in the text";
            }
            case "tab":
            {
                var n = int.Parse(p.Text!);
                if (j.PageTabs.Count == 0) j.PageTabs = (await TabsOf(link, window, j.Token)).Select(t => t.Id).ToList();
                if (n > j.PageTabs.Count) throw new Miss("that tab is not on the list: write tabs");
                await link.Call(new JsonObject { ["op"] = "activate", ["tab"] = j.PageTabs[n - 1] }, j.Token);
                j.PageTab = j.PageTabs[n - 1]; j.PageControls.Clear(); j.PageText.Clear();
                return Acted(j, $"went to tab {n}");
            }
            case "newtab":
            {
                var address = p.Text!.Contains("://", StringComparison.Ordinal) ? p.Text : "https://" + p.Text;
                // The whole address, as the web step checks it: the host alone is not what a request that names a page says,
                // so asking for apps.shopify.com/search?q=x refused that very address and ended the request.
                var site = address[(address.IndexOf("://", StringComparison.Ordinal) + 3)..];
                if (Safety.SaidAddress(site, j.Said) is null) throw new Miss(NotSaid(j));
                await Settle(j, Safety.CheckWeb(site, "", j.Said, j.OnScreen), once: true);
                var made = await link.Call(new JsonObject { ["op"] = "newtab", ["window"] = window, ["url"] = address }, j.Token) as JsonObject;
                var id = made?["id"]?.GetValue<int>() ?? 0;
                j.PageTabsOpened.Add(id); j.PageTab = id; j.PageTabs.Clear(); j.PageControls.Clear(); j.PageText.Clear();
                return Acted(j, $"opened a new tab with {address}; write page when it has loaded");
            }
            case "closetab":
                // Only what this request opened: the owner's own tabs stay.
                if (!j.PageTabsOpened.Contains(tab)) throw new Miss("only a tab this request opened can be closed; the owner's own tabs stay open");
                await link.Call(Ask("closetab"), j.Token);
                j.PageTab = 0; j.PageControls.Clear(); j.PageText.Clear();
                return Acted(j, "closed the tab");
        }
        throw new Miss("that page step is not known");
    }

    /// <summary>The page changed by a step: what was read of it is out of date, and the next turn reads it again.</summary>
    private static string Acted(Job j, string did)
    {
        // The refs stay, so a form can be filled in one turn; the page's text is out of date, so it goes.
        j.Acted();
        j.PageText.RemoveAll(l => !l.StartsWith("script result", StringComparison.Ordinal) && !ControlLine.IsMatch(l));
        j.PageStale = true;
        return did + ". Your next turn shows the page as it is then";
    }

    /// <summary>What a read gave: the controls by ref, then the page's text. Returns how many controls.</summary>
    private static int FillPage(Job j, JsonObject page)
    {
        j.PageUrl = (string?)page["url"] ?? "";
        j.PageControls.Clear(); j.PageText.RemoveAll(l => !l.StartsWith("script result", StringComparison.Ordinal));
        var controls = (page["controls"] as JsonArray ?? new()).Select(c => (string?)c ?? "").Where(c => c.Length > 0).ToList();
        foreach (var line in controls)
            if (ControlLine.Match(line) is { Success: true } m) j.PageControls[m.Groups[1].Value] = (m.Groups[2].Value, m.Groups[3].Value);
        j.PageText.Add($"page {j.PageUrl} ({page["title"]}), scrolled {page["scrolled"]}; its controls, by ref:");
        j.PageText.AddRange(controls);
        j.PageText.Add("page text:");
        j.PageText.AddRange(((string?)page["text"] ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(400));
        return controls.Count;
    }

    /// <summary>
    /// After page steps changed the page, the next turn sees it as it is now: read again once the screen has settled,
    /// instead of a turn spent on writing page (the AI otherwise answers from what it read before its steps).
    /// </summary>
    private async Task RefreshPage(Job j, Front front)
    {
        j.PageStale = false;
        if (!IsBrowser(front.Exe) || await Task.Run(() => Bridge.For(front.Pid), j.Token) is not { } link) return;
        try
        {
            var (tab, _) = await TabOf(j, link, front);
            if (await link.Call(new JsonObject { ["op"] = "read", ["tab"] = tab }, j.Token) is JsonObject page)
                Trace?.Invoke($"  PAGE AGAIN {FillPage(j, page)} controls: {string.Join(" / ", j.PageText.SkipWhile(l => l != "page text:").Skip(1).Take(40))}");
        }
        catch (Exception e) when (e is not OperationCanceledException) { Native.Log("page again", e); }
    }

    /// <summary>The tab the request works in: the one it chose, else the front tab of the window it works in, by the window's title.</summary>
    private static async Task<(int Tab, int Window)> TabOf(Job j, Link link, Front front)
    {
        var windows = await link.Call(new JsonObject { ["op"] = "windows" }, j.Token) as JsonArray ?? new();
        var title = Native.Title(front.Hwnd);
        var all = windows.OfType<JsonObject>().Select(w => (Id: w["id"]!.GetValue<int>(), Tabs: (w["tabs"] as JsonArray ?? new()).OfType<JsonObject>()
            .Select(t => (Id: t["id"]!.GetValue<int>(), Title: (string?)t["title"] ?? "", Url: (string?)t["url"] ?? "", Active: t["active"]?.GetValue<bool>() == true)).ToList())).ToList();
        if (j.PageTab != 0 && all.FirstOrDefault(w => w.Tabs.Any(t => t.Id == j.PageTab)) is { Tabs: not null } chosen)
            return (j.PageTab, chosen.Id);
        var match = all.Where(w => w.Tabs.Any(t => t.Active && t.Title.Length > 0 && title.StartsWith(t.Title, StringComparison.Ordinal))).ToList();
        var win = match.Count > 0 ? match[0] : all.Count == 1 ? all[0] : throw new Miss("the extension could not tell which window this is: write look and try again");
        var active = win.Tabs.FirstOrDefault(t => t.Active);
        if (active.Id == 0) throw new Miss("this window has no tab in front");
        if (active.Url != j.PageUrl) { j.PageControls.Clear(); j.PageText.RemoveAll(l => !l.StartsWith("script result", StringComparison.Ordinal)); }
        j.PageUrl = active.Url;
        return (active.Id, win.Id);
    }

    private static async Task<List<(int Id, string Title, string Url)>> TabsOf(Link link, int window, CancellationToken token)
    {
        var windows = await link.Call(new JsonObject { ["op"] = "windows" }, token) as JsonArray ?? new();
        return windows.OfType<JsonObject>().Where(w => w["id"]!.GetValue<int>() == window)
            .SelectMany(w => (w["tabs"] as JsonArray ?? new()).OfType<JsonObject>())
            .Select(t => (t["id"]!.GetValue<int>(), (string?)t["title"] ?? "", (string?)t["url"] ?? "")).ToList();
    }

    /// <summary>The debugger comes off the page when the request ends, so the browser's "debugging" bar goes away.</summary>
    private static void ReleasePage(Job j, int browserPid)
    {
        if (!j.PageDebugger || Bridge.For(browserPid) is not { } link) return;
        _ = Task.Run(async () => { try { await link.Call(new JsonObject { ["op"] = "release" }, CancellationToken.None, 5); } catch (Exception) { } });
    }
}

internal static class JsonWith
{
    public static JsonObject With(this JsonObject o, string key, JsonNode? value) { o[key] = value; return o; }
    public static JsonObject With(this JsonObject o, string key, string? value) { o[key] = value; return o; }
    public static JsonObject With(this JsonObject o, string key, int value) { o[key] = value; return o; }
}
