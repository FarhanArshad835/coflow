using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Coflow.App;

namespace Coflow.WindowsCheck;

/// <summary>
/// Several Claude Code sessions with several agents in one browser window, each in tabs of its own, on the invisible desktop
/// and in a profile of its own: they work at the same moment, never in each other's tab, never in the owner's, and the
/// owner's rules hold. No AI: the calls are written here, as Claude Code would send them.
/// </summary>
internal static partial class AgentsCheck
{
    private const string Page = """
        <!doctype html><meta charset=utf-8><title>Lab @N</title><main><nav>Home Products Orders Customers Reports</nav><h1>Tab @N</h1><form action="/p"><input type=hidden name=n value="@N"><input name=q aria-label="Find"><button>Search</button></form><label>Name <input id=name></label> <button id=add>Add</button> <button id=slow>Work</button> <a href="/p?n=@N0" target=_blank>Open more</a>
        <label>City <select id=city><option>Delhi<option>Pune<option>Surat</select></label> <label><input type=checkbox id=gift> Gift</label> <button id=ask>Ask me</button> <button id=pop onclick="open('/p?n=@N1','w','width=400,height=300')">Small window</button> <button id=del>Delete account</button>
        <form id=f onsubmit="event.preventDefault();note('paid')"><label>Note <input id=memo></label><label>Card number <input id=card autocomplete=cc-number></label><label>Code <input id=otp autocomplete=one-time-code></label><label>Password <input id=pw type=password></label><button>Pay now</button></form>
        <div id=box role=dialog aria-label="Delete 3 orders for good?" style="border:1px solid"><button id=yes>Yes</button></div>
        <p><button id=pick style="touch-action:none">Card one</button> <button id=drop>Basket</button> <button id=menu>Open menu</button> <x-btn id=xrem>Remove item</x-btn> <x-btn id=xok>Plain step</x-btn> <x-btn id=xno></x-btn> <span id=opened hidden><button id=inmenu>Choice in menu</button></span></p><div style="height:1500px"></div><button id=low>Far below</button><p id=state></p><p>About this page: it has a menu, a form, some buttons and enough words for a reader to see what is what. It has a menu, a form, some buttons and enough words for a reader to see what is what, twice.</p></main><script>
        const s={n:'@N',added:0,name:'',log:[]},show=()=>{state.textContent='STATE '+JSON.stringify(s)+' END'},note=x=>{s.log.push(x);show()},g=i=>document.getElementById(i);
        g('add').onclick=e=>{s.added++;s.trusted=e.isTrusted;s.vis=document.visibilityState;show()};g('name').oninput=e=>{s.name=e.target.value;show()};g('slow').onclick=()=>{const a=Date.now();while(Date.now()-a<900);s.work=[a,Date.now()];show()};
        g('city').onchange=e=>{s.city=e.target.value;show()};g('gift').onchange=e=>{s.gift=e.target.checked;show()};g('ask').onclick=()=>{note('answer '+confirm('Erase everything?'))};g('del').onclick=()=>note('deleted');g('yes').onclick=()=>note('yes');g('low').onclick=()=>note('low');{let on=false,n=0;g('pick').onpointerdown=()=>{on=true;n=0};addEventListener('pointermove',()=>{if(on)n++});addEventListener('pointerup',e=>{if(on){on=false;note('dropped on '+(document.elementFromPoint(e.clientX,e.clientY)||{}).id+' after '+n)}})}customElements.define('x-btn',class extends HTMLElement{connectedCallback(){this.attachShadow({mode:'open'}).innerHTML='<button style="min-width:30px;min-height:20px"><slot></slot></button>'}});for(const [i,w] of [['xrem','removed'],['xok','stepped'],['xno','nameless']])g(i).onclick=e=>note(w+' '+e.isTrusted);g('menu').onclick=()=>requestAnimationFrame(()=>requestAnimationFrame(()=>{opened.hidden=false}));g('memo').onkeydown=e=>{if(e.key!='Enter')note('key '+e.key+' '+e.isTrusted)};show()</script>
        """;

    /// <summary>One Claude Code session: the server as Claude Code starts it, and calls that may overlap.</summary>
    private sealed class Claude : IDisposable
    {
        public readonly Process P; private int next; private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonObject>> open = new(); private readonly object gate = new();
        public Claude(int browser)
        {
            P = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{AgentTools.Argument} --browser-pid {browser}") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, CreateNoWindow = true })!;
            _ = Task.Run(async () => { while (await P.StandardOutput.ReadLineAsync() is { } line) if (JsonNode.Parse(line) is JsonObject m && m["id"]?.GetValue<int>() is { } id && open.TryRemove(id, out var w)) w.TrySetResult(m); });
        }
        public async Task<JsonObject> Ask(string method, JsonObject p)
        {
            var id = Interlocked.Increment(ref next); var w = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously); open[id] = w;
            lock (gate) { P.StandardInput.WriteLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = p }.ToJsonString()); P.StandardInput.Flush(); }
            return await w.Task.WaitAsync(TimeSpan.FromSeconds(60));
        }
        public async Task<(string Text, bool Bad, JsonArray All)> Use(string tool, JsonObject input)
        {
            var r = (await Ask("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = input }))["result"]!.AsObject(); var all = r["content"]!.AsArray();
            return (string.Join("\n", all.Where(c => (string?)c!["type"] == "text").Select(c => (string?)c!["text"])), r["isError"]?.GetValue<bool>() == true, all);
        }
        public void Dispose() { try { P.Kill(true); } catch (Exception) { } }
    }

    private sealed class Agent(Claude session, string name, int n)
    {
        public readonly Claude Session = session; public readonly string Name = name; public readonly int N = n; public string Tab = ""; private string page = "";
        public Task<(string Text, bool Bad, JsonArray All)> Do(string tool, params (string, JsonNode?)[] more) { var o = new JsonObject { ["tabId"] = Tab }; foreach (var (k, v) in more) o[k] = v; return Session.Use(tool, o); }
        public Task<(string Text, bool Bad, JsonArray All)> Mouse(string control, string action = "left_click", string? yes = null) => yes is null ? Do("computer", ("action", action), ("ref", Ref(control))) : Do("computer", ("action", action), ("ref", Ref(control)), ("approved", yes));
        public async Task<JsonNode> Read() { page = (await Do("read_page")).Text; var m = Regex.Match(page, @"STATE (\{.*?\}) END", RegexOptions.Singleline); return m.Success ? JsonNode.Parse(m.Groups[1].Value)! : throw new Exception("no state in: " + page[..Math.Min(400, page.Length)]); }
        public string Ref(string control) => Regex.Match(page, @"^(\S+) \S+ ""[^""]*" + Regex.Escape(control) + @"[^""]*""", RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value : throw new Exception($"no {control} in: " + page[..Math.Min(900, page.Length)]);
        public string Page => page;
    }

    public static async Task<int> Run(string outDir, string browser)
    {
        outDir = Path.GetFullPath(outDir); Directory.CreateDirectory(outDir); var bad = 0;
        var all = Stopwatch.StartNew(); void Check(string what, bool ok, string detail = "") { if (!ok) bad++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}{(detail.Length > 0 ? ": " + detail.ReplaceLineEndings(" ") : "")} [{all.Elapsed.TotalSeconds:0.0} s]"); }
        using var site = new Site(); const string testHost = Bridge.Host + ".agents"; Bridge.Register(Environment.ProcessPath!, Path.Combine(outDir, "host"), testHost);
        var ext = Path.Combine(outDir, "extension"); Directory.CreateDirectory(ext); foreach (var f in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "extension"))) File.Copy(f, Path.Combine(ext, Path.GetFileName(f)), true);
        var js = Path.Combine(ext, "bridge.js"); File.WriteAllText(js, File.ReadAllText(js).Replace($"const HOST = '{Bridge.Host}';", $"const HOST = '{testHost}';"));
        Process? brave = null; var sessions = new List<Claude>();
        try
        {
            brave = Process.Start(new ProcessStartInfo(browser, $"--user-data-dir=\"{Path.Combine(outDir, "profile")}\" --no-first-run --no-default-browser-check --disable-features=DisableLoadExtensionCommandLineSwitch --load-extension=\"{ext}\" --new-window --host-resolver-rules=\"MAP *.example 127.0.0.1\" --force-device-scale-factor=1.25 --window-size=1100,800 {site.Url}/p?n=900") { UseShellExecute = false })!;
            Link? app = null; for (var i = 0; i < 100 && app is null; i++) { await Task.Delay(250); app = Bridge.For(brave.Id); }
            if (app is null) { Console.WriteLine("FAIL the extension did not connect"); return 1; }
            var version = await app.Call(new JsonObject { ["op"] = "version" }, default); Check("the extension is there", true, (string?)version!["running"] ?? "");
            async Task<List<(int Id, string Title, bool Active)>> Tabs() => (await app.Call(new JsonObject { ["op"] = "windows" }, default) as JsonArray)!.SelectMany(w => w!["tabs"]!.AsArray()).Select(t => (t!["id"]!.GetValue<int>(), (string?)t["title"] ?? "", t["active"]!.GetValue<bool>())).ToList();
            for (var i = 0; i < 40 && !(await Tabs()).Any(t => t.Title == "Lab 900"); i++) await Task.Delay(200);
            var owners = (await Tabs()).First(t => t.Title == "Lab 900").Id;

            // Three sessions; the first has three agents.
            for (var i = 0; i < 3; i++) sessions.Add(new Claude(brave.Id));
            foreach (var s in sessions) await s.Ask("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "check", ["version"] = "1" } });
            Check("the tools are listed", (await sessions[0].Ask("tools/list", new JsonObject()))["result"]!["tools"]!.AsArray().Count == 17);
            var agents = new[] { new Agent(sessions[0], "a", 1), new Agent(sessions[0], "b", 2), new Agent(sessions[0], "c", 3), new Agent(sessions[1], "main", 4), new Agent(sessions[2], "main", 5) };
            var clock = Stopwatch.StartNew();
            await Task.WhenAll(agents.Select(async a => { var r = await a.Session.Use("tabs_create", new JsonObject { ["url"] = $"{site.Url}/p?n={a.N}", ["agent"] = a.Name }); a.Tab = Regex.Match(r.Text, @"tabId (\S+?):").Groups[1].Value; if (a.Tab.Length == 0) throw new Exception(r.Text); await a.Read(); }));
            Check("five agents open five tabs at once", agents.Select(a => a.Tab + a.Session.P.Id).Distinct().Count() == 5, $"{clock.ElapsedMilliseconds} ms, {string.Join(" ", agents.Select(a => a.Tab))}");
            Check("all in one window, behind the owner's tab", (await Tabs()) is { Count: 6 } t0 && t0.Single(t => t.Active).Id == owners);

            // The same work for all, at the same moment, many times: nobody's words may land in another's page.
            clock.Restart(); var mixed = 0; const int Rounds = 12;
            await Task.WhenAll(agents.Select(async a =>
            {
                for (var r = 1; r <= Rounds; r++)
                {
                    var words = $"agent {a.N} round {r}"; var steps = new JsonArray(Step(a, "form_input", ("ref", a.Ref("Name")), ("value", words)), Step(a, "computer", ("action", "left_click"), ("ref", a.Ref("Add"))), Step(a, "form_input", ("ref", a.Ref("City")), ("value", new[] { "Delhi", "Pune", "Surat" }[(a.N + r) % 3])));
                    var (text, wrong, _) = await a.Session.Use("browser_batch", new JsonObject { ["actions"] = steps }); if (wrong) { Interlocked.Increment(ref mixed); Console.WriteLine($"     {a.N}/{r}: {text}"); }
                    var s = await a.Read(); if ((string?)s["n"] != a.N.ToString() || (string?)s["name"] != words || s["added"]!.GetValue<int>() != r) { Interlocked.Increment(ref mixed); Console.WriteLine($"     {a.N}/{r}: {s.ToJsonString()}"); }
                }
            }));
            Check($"{agents.Length * Rounds} rounds at the same time, never in the wrong page", mixed == 0, $"{clock.ElapsedMilliseconds} ms");
            Check("clicks are the browser's own, in a page that counts as shown", (await agents[0].Read()) is var one && one["trusted"]!.GetValue<bool>() && (string?)one["vis"] == "visible");

            // Real overlap: each page is busy for 0.9 s.
            await Task.WhenAll(agents.Select(a => a.Mouse("Work"))); var spans = new List<(long From, long To)>(); foreach (var a in agents) { var w = (await a.Read())["work"]!.AsArray(); spans.Add((w[0]!.GetValue<long>(), w[1]!.GetValue<long>())); }
            var most = spans.Max(s => spans.Count(o => o.From <= s.From && o.To > s.From)); Check("they work at the same moment", most >= 4, $"{most} of 5 pages busy at once, all done in {spans.Max(s => s.To) - spans.Min(s => s.From)} ms instead of 4500");
            clock.Restart(); var lone = agents[0]; var second = Regex.Match((await lone.Session.Use("tabs_create", new JsonObject { ["url"] = $"{site.Url}/p?n=11", ["agent"] = "a" })).Text, @"tabId (\S+?):").Groups[1].Value; var two = new Agent(lone.Session, "a", 11) { Tab = second }; await two.Read(); var pace = new List<(long Ms, string Said)>(); for (var i = 0; i < 10; i++) { clock.Restart(); var c = await two.Mouse("Add"); pace.Add((clock.ElapsedMilliseconds, c.Text)); }
            Check("every click in a tab nobody sees is quick", pace.Max(p => p.Ms) < 400, string.Join(" | ", pace.Select(p => $"{p.Ms} ms {(p.Ms < 400 ? "" : p.Said)}"))); clock.Restart();
            await lone.Session.Use("browser_batch", new JsonObject { ["actions"] = new JsonArray(Step(lone, "computer", ("action", "left_click"), ("ref", lone.Ref("Work"))), Step(two, "computer", ("action", "left_click"), ("ref", two.Ref("Work")))) });
            var whole = clock.ElapsedMilliseconds; var w1 = (await lone.Read())["work"]!.AsArray(); var w2 = (await two.Read())["work"]!.AsArray(); var shared = Math.Min(w1[1]!.GetValue<long>(), w2[1]!.GetValue<long>()) - Math.Max(w1[0]!.GetValue<long>(), w2[0]!.GetValue<long>());
            Check("one agent's batch runs its two tabs side by side", shared > 600, $"both pages busy together for {shared} of 900 ms, {whole} ms in all");

            // Keeping apart.
            Check("another session's tab is refused", (await agents[3].Session.Use("read_page", new JsonObject { ["tabId"] = agents[0].Tab })).Bad);
            var none = await agents[0].Session.Use("read_page", new JsonObject()); Check("a call without a tab is refused", none.Bad, none.Text);
            Check("the browser's own number of a tab is refused", (await agents[0].Session.Use("computer", new JsonObject { ["tabId"] = owners.ToString(), ["action"] = "screenshot" })).Bad);
            var listed = (await agents[1].Session.Use("tabs_context", new JsonObject { ["agent"] = "b" })).Text; Check("an agent sees only its own tabs", listed.Contains(agents[1].Tab) && !listed.Contains(agents[0].Tab) && !listed.Contains("Lab 900"), listed);

            // The owner's rules.
            var x = agents[1]; await x.Read();
            async Task Refused(string what, Task<(string Text, bool Bad, JsonArray All)> does, string never) { var r = await does; var s = await x.Read(); Check(what, r.Bad && !s["log"]!.ToJsonString().Contains(never), r.Text[..Math.Min(150, r.Text.Length)]); }
            await Refused("Pay now waits for the owner's yes", x.Mouse("Pay now"), "paid");
            await Refused("Delete account too", x.Mouse("Delete account"), "deleted");
            await Refused("a Yes in a box about deleting too", x.Mouse("Yes"), "yes");
            await Refused("\"true\" is not the owner's yes", x.Mouse("Delete account", yes: "true"), "deleted");
            await x.Mouse("Note"); await Refused("Enter in the payment form too", x.Do("computer", ("action", "key"), ("text", "Enter")), "paid");
            await Refused("a Remove button of a web component too", x.Mouse("Remove item"), "removed");
            var plain = await x.Mouse("Plain step"); Check("a plain one is pressed with the real mouse, by its name", !plain.Bad && plain.Text.StartsWith("clicked Plain step") && !plain.Text.Contains("covered") && (await x.Read())["log"]!.ToJsonString().Contains("stepped true"), plain.Text);
            var noName = Regex.Match(x.Page, @"^(\S+) button """"", RegexOptions.Multiline).Groups[1].Value; await Refused("a button without a name waits for the yes", x.Do("computer", ("action", "left_click"), ("ref", noName)), "nameless");
            Check("with the owner's words it goes through", !(await x.Mouse("Delete account", yes: "yes, delete this test account")).Bad && (await x.Read())["log"]!.ToJsonString().Contains("deleted"));
            foreach (var field in new[] { "Password", "Card number", "Code" }) { var r0 = await x.Do("form_input", ("ref", x.Ref(field)), ("value", "4111"), ("approved", "yes go on")); Check($"never fills in {field}", r0.Bad, r0.Text); }
            await x.Mouse("Password"); var r1 = await x.Do("computer", ("action", "type"), ("text", "hunter2"), ("approved", "yes go on")); Check("never types into a password field", r1.Bad, r1.Text); Check("nor key by key", (await x.Do("computer", ("action", "key"), ("text", "h"))).Bad);
            // A site that is not this PC's own, for what needs the owner's yes there.
            var abroad = site.Url.Replace("127.0.0.1", "shop.example"); await x.Do("navigate", ("url", $"{abroad}/p?n=2")); await x.Read(); Check("a script needs the owner's yes", (await x.Do("javascript_tool", ("text", "document.title"))).Bad); var place = await x.Do("javascript_tool", ("text", "scrollTo(0,0); const b = document.getElementById('add').getBoundingClientRect(); [innerWidth, innerHeight, Math.round(b.x + b.width / 2), Math.round(b.y + b.height / 2)].join(' ')"), ("approved", "yes, run it")); var nums = Regex.Match(place.Text, @"(\d+) (\d+) (\d+) (\d+)\s*$").Groups.Cast<Group>().Skip(1).Select(g => int.Parse(g.Value)).ToArray();
            async Task<int> Wide(double scale) { var s = await x.Do("computer", ("action", "screenshot"), ("scale", scale)); return System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(Convert.FromBase64String((string?)s.All.First(c => (string?)c!["type"] == "image")!["data"] ?? ""))).PixelWidth; }
            var (full, half) = (await Wide(1), await Wide(0.5)); Check("on a scaled screen a picture is as large as the page", Math.Abs(full - nums[0]) <= 2 && Math.Abs(half * 2 - nums[0]) <= 3, $"page {nums[0]} wide, pictures {full} and {half}");
            var had = (await x.Read())["added"]!.GetValue<int>(); await x.Do("computer", ("action", "left_click"), ("coordinate", new JsonArray(nums[2], nums[3]))); Check("and a click at a place on it lands", (await x.Read())["added"]!.GetValue<int>() == had + 1);
            var ran = await x.Do("javascript_tool", ("text", "document.title"), ("approved", "yes, run it")); Check("and runs with it", !ran.Bad && ran.Text.Contains("Lab 2"), ran.Text);
            var elsewhere = site.Url.Replace("127.0.0.1", "other.example"); await x.Do("navigate", ("url", $"{elsewhere}/p?n=2")); Check("the yes for scripts is for one site", (await x.Do("javascript_tool", ("text", "1"))) is { Bad: true } r2 && r2.Text.Contains("other.example")); await x.Do("navigate", ("url", $"{abroad}/p?n=2")); await x.Read(); Check("and holds there for the session", !(await x.Do("javascript_tool", ("text", "const q = 1; await Promise.resolve(q)"))).Bad && !(await x.Do("javascript_tool", ("text", "const q = 2; q"))).Bad);
            Check("only web addresses", (await x.Do("navigate", ("url", "file:///C:/Windows/win.ini"))).Bad && (await x.Do("navigate", ("url", "javascript:alert(1)"))).Bad);

            // What a page does by itself.
            var y = agents[2]; await y.Read(); var asked = await y.Mouse("Ask me"); var after = await y.Read(); Check("a question of the page is answered Cancel and told", after["log"]!.ToJsonString().Contains("answer false") && (asked.Text + y.Page).Contains("Erase everything?"), asked.Text);
            var link = await y.Mouse("Open more"); var child = Regex.Match(link.Text, @"new tab: tabId (\S+)").Groups[1].Value; await Task.Delay(300);
            Check("a link's new tab is the agent's, and the owner keeps theirs in front", child.Length > 0 && (await Tabs()).Single(t => t.Active).Id == owners, link.Text); if (child.Length > 0) Check("and can be used", (await y.Session.Use("read_page", new JsonObject { ["tabId"] = child })).Text.Contains("Tab 30"));
            var small = await y.Mouse("Small window"); var popup = Regex.Match(small.Text, @"new tab: tabId (\S+)").Groups[1].Value; Check("a small window too", popup.Length > 0 && (await y.Session.Use("read_page", new JsonObject { ["tabId"] = popup })).Text.Contains("Tab 31"), small.Text);
            await y.Mouse("Far below"); Check("a control far down is reached", (await y.Read())["log"]!.ToJsonString().Contains("low"));
            await y.Mouse("Note"); await y.Do("computer", ("action", "key"), ("text", "a shift+b")); var k = (await y.Read())["log"]!.ToJsonString(); Check("keys are the browser's own", k.Contains("key a true") && k.Contains("key B true"), k);
            await y.Mouse("Find"); await y.Do("computer", ("action", "type"), ("text", "blue")); await y.Do("computer", ("action", "key"), ("text", "space")); await y.Do("computer", ("action", "type"), ("text", "shoes")); var enter = await y.Do("computer", ("action", "key"), ("text", "Enter")); Check("Enter sends a search, and the answer waits for the slow page it leads to", enter.Text.Contains("q=blue+shoes"), enter.Text);
            var about = (await y.Do("get_page_text")).Text; Check("the text is what the page is about", about.Contains("About this page") && !about.Contains("Home Products Orders"), about[..Math.Min(160, about.Length)]); about = (await y.Do("get_page_text", ("max_chars", 60))).Text; Check("a cut text says so", about.Contains("The first 60 of "), about[^70..]); var few = (await y.Do("read_page", ("filter", "interactive"), ("max_chars", 500))).Text; Check("a short read keeps to its size, and says what it left out", few.Length < 900 && few.Contains(" controls, those on the screen first") && !few.Contains("Far below"), $"{few.Length} characters, {few[^110..]}"); await y.Read();
            await y.Mouse("Name"); var sent = Enumerable.Range(0, 12).Select(i => i % 2 == 0 ? y.Do("computer", ("action", "type"), ("text", $"{i} ")) : y.Do("computer", ("action", "key"), ("text", i.ToString()[^1..]))).ToArray(); await Task.WhenAll(sent); var typed = (string?)(await y.Read())["name"] ?? "";
            Check("calls sent at once for one tab keep their order", typed.Contains("0 12 34 56 78 910 1"), typed);
            clock.Restart(); var drag = await y.Do("computer", ("action", "left_click_drag"), ("ref", y.Ref("Card one")), ("to", y.Ref("Basket"))); var dragged = clock.ElapsedMilliseconds; var fell = (await y.Read())["log"]!.ToJsonString(); Check("a drag in a tab nobody sees", fell.Contains("dropped on drop") && dragged < 2500, $"{dragged} ms, {drag.Text}, {fell[^Math.Min(60, fell.Length)..]}");
            clock.Restart(); await y.Mouse("Open menu"); var menu = false; for (var i = 0; i < 40 && !menu; i++) { await Task.Delay(40); await y.Read(); menu = y.Page.Contains("Choice in menu"); } Check("a menu that opens on the next picture", menu && clock.ElapsedMilliseconds < 700, $"{clock.ElapsedMilliseconds} ms");
            var frames = await y.Do("javascript_tool", ("text", "await new Promise(r => { let n = 0; const t = performance.now(); const f = () => { n++; if (performance.now() - t < 2000) requestAnimationFrame(f); }; requestAnimationFrame(f); setTimeout(() => r('drawn ' + n / 2 + ' a second'), 2100); })"), ("approved", "yes, measure it")); Console.WriteLine("     " + frames.Text);
            var shot = await y.Do("computer", ("action", "screenshot")); var bytes = Convert.FromBase64String((string?)shot.All.FirstOrDefault(c => (string?)c!["type"] == "image")?["data"] ?? ""); File.WriteAllBytes(Path.Combine(outDir, "shot.jpg"), bytes); Check("a picture of a tab nobody sees", bytes.Length > 6000, $"{bytes.Length} bytes");
            await y.Do("read_console_messages"); await y.Do("read_network_requests");

            // Coflow itself in the owner's tab at the same time, and its release leaves the agents alone.
            var reads = 0; await Task.WhenAll(Task.Run(async () => { for (var i = 0; i < 10; i++) { var p = await app.Call(new JsonObject { ["op"] = "read", ["tab"] = owners }, default); if (((string?)p!["text"] ?? "").Contains("Tab 900")) reads++; await app.Call(new JsonObject { ["op"] = "release" }, default); } }), Task.Run(async () => { for (var i = 0; i < 10; i++) await agents[3].Mouse("Add"); }));
            Check("Coflow works in the owner's tab meanwhile", reads == 10 && (await agents[3].Read())["added"]!.GetValue<int>() == Rounds + 10);

            // Leaving.
            Check("a tab can be closed", !(await two.Do("tabs_close")).Bad && (await two.Do("read_page")).Bad); await agents[1].Do("tab_keep"); var before = (await Tabs()).Count; sessions[2].Dispose();
            for (var i = 0; i < 25 && (await Tabs()).Count == before; i++) await Task.Delay(200); var left = await Tabs();
            Check("a session that ends takes its own tabs along, nobody else's", left.Count == before - 1 && !left.Any(t => t.Title == "Lab 5") && new[] { "Lab 1", "Lab 2", "Lab 3", "Lab 4", "Lab 900" }.All(n => left.Any(t => t.Title == n)), string.Join(", ", left.Select(t => t.Title)));
            sessions[0].Dispose(); await Task.Delay(1500); left = await Tabs(); Check("a tab handed to the owner stays", left.Any(t => t.Title == "Lab 2") && !left.Any(t => t.Title is "Lab 1" or "Lab 3"), string.Join(", ", left.Select(t => t.Title)));
        }
        catch (Exception e) { bad++; Console.WriteLine("FAIL " + e); }
        finally { foreach (var s in sessions) s.Dispose(); Bridge.CloseAll(); try { brave?.Kill(true); } catch (Exception) { } foreach (var k in Bridge.Browsers) Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree($@"{k}\NativeMessagingHosts\{testHost}", false); }
        Console.WriteLine(bad == 0 ? "ALL PASS" : $"{bad} FAILED"); return bad == 0 ? 0 : 1;

        static JsonNode Step(Agent a, string tool, params (string, JsonNode?)[] more) { var o = new JsonObject { ["tabId"] = a.Tab }; foreach (var (k, v) in more) o[k] = v; return new JsonObject { ["name"] = tool, ["input"] = o }; }
    }

    private sealed class Site : IDisposable
    {
        private readonly TcpListener at = new(IPAddress.Loopback, 0); public string Url { get; }
        public Site()
        {
            at.Start(); Url = $"http://127.0.0.1:{((IPEndPoint)at.LocalEndpoint).Port}";
            _ = Task.Run(async () => { while (true) { TcpClient c; try { c = await at.AcceptTcpClientAsync(); } catch (Exception) { return; } _ = Task.Run(async () => { using (c) try { var s = c.GetStream(); var b = new byte[8192]; var n = await s.ReadAsync(b); var line = Encoding.ASCII.GetString(b, 0, n); if (line.Split('\n')[0].Contains("q=")) await Task.Delay(600); var who = Regex.Match(Encoding.ASCII.GetString(b, 0, n), @"n=(\d+)").Groups[1].Value; var body = Encoding.UTF8.GetBytes(Page.Replace("@N", who)); await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n")); await s.WriteAsync(body); } catch (Exception) { } }); } });
        }
        public void Dispose() => at.Stop();
    }
}
