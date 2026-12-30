using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Coflow.App;

namespace Coflow.WindowsCheck;

/// <summary>The browser tools for developers, on a page with known faults: each has to be found, with its place, and secrets stay hidden.</summary>
internal static partial class AgentsCheck
{
    private const string Faulty = """
        <!doctype html><html><head><meta charset=utf-8><title>Shop</title><link rel=stylesheet href=/shop.css>
        <script>firstLine.boom()</script>
        <script src=/app.js></script></head><body><h1>Shop</h1><img src=/gone.png><img src=/dot.png alt=dot width=20 height=20><img src=/logo.svg alt=logo width=40><script src=/lib.js></script><script src=/lib-latest.js></script>
        <div id=twin></div><div id=twin></div><input id=bare><div id=wide class=wide>too wide</div>
        <button id=buy class="btn buy">Buy</button><div id=cover></div><p id=late></p><p id=busy>Loading</p>
        <script>document.getElementById('buy').addEventListener('click',function bought(){console.log('bought')});setTimeout(()=>{document.getElementById('busy').remove()},700)</script></body></html>
        """;
    private const string Script = """
        console.log('cart', {items: 2, total: 499.5}, [1, 2]);
        console.warn('old API');
        for (let i = 0; i < 3; i++) console.error('same trouble');
        function price(x) { return x.amount.value; }
        setTimeout(() => price({}), 10);
        Promise.reject(new Error('nobody caught me'));
        fetch('/api/cart?token=SECRETQUERY&page=2', { headers: { Authorization: 'Bearer SECRETHEADER123456', 'X-Shop': 'demo' } }).then(r => r.json()).then(() => {});
        fetch('/api/login', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ user: 'asha', password: 'SECRETPASS', card: '4111 1111 1111 1111' }) });
        fetch('/api/broken');
        fetch(OTHER + '/api/cart').catch(() => {});
        fetch('/api/slow');
        """;
    private const string Css = """
        .wide { width: 3000px }
        .btn { color: red; padding: 4px }

        #buy { color: rgb(0, 0, 255); position: relative }
        #cover { position: relative; margin-top: -40px; height: 60px; width: 300px; z-index: 5 }
        @media (max-width: 600px) { .btn { font-size: 30px } }
        """;

    public static async Task<int> Debugging(string outDir, string browser)
    {
        outDir = Path.GetFullPath(outDir); Directory.CreateDirectory(outDir); var bad = 0;
        void Check(string what, bool ok, string detail = "") { if (!ok) bad++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}{(ok || detail.Length == 0 ? "" : ": " + detail.ReplaceLineEnds())}"); }
        using var site = new Bench(); using var other = new Bench(); site.Other = other.Url; const string testHost = Bridge.Host + ".agentsdev"; Bridge.Register(Environment.ProcessPath!, Path.Combine(outDir, "host"), testHost);
        var ext = Path.Combine(outDir, "extension"); Directory.CreateDirectory(ext); foreach (var f in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "extension"))) File.Copy(f, Path.Combine(ext, Path.GetFileName(f)), true);
        var js = Path.Combine(ext, "bridge.js"); File.WriteAllText(js, File.ReadAllText(js).Replace($"const HOST = '{Bridge.Host}';", $"const HOST = '{testHost}';"));
        Process? brave = null; Claude? claude = null; 
        try
        {
            brave = Process.Start(new ProcessStartInfo(browser, $"--user-data-dir=\"{Path.Combine(outDir, "profile")}\" --no-first-run --no-default-browser-check --disable-features=DisableLoadExtensionCommandLineSwitch --load-extension=\"{ext}\" --new-window --host-resolver-rules=\"MAP *.example 127.0.0.1\" --window-size=1100,800 about:blank") { UseShellExecute = false })!;
            Link? app = null; for (var i = 0; i < 100 && app is null; i++) { await Task.Delay(250); app = Bridge.For(brave.Id); }
            if (app is null) { Console.WriteLine("FAIL the extension did not connect"); return 1; }
            claude = new Claude(brave.Id); await claude.Ask("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "check", ["version"] = "1" } });
            async Task<(string Text, bool Bad, JsonArray All)> Use(string tool, string tab, string more = "") => await claude.Use(tool, JsonNode.Parse($"{{\"tabId\":\"{tab}\"{(more.Length > 0 ? "," + more : "")}}}")!.AsObject());
            async Task<(string Tab, string Said)> New(string url) { var r = await claude.Use("tabs_create", new JsonObject { ["url"] = url }); return (Regex.Match(r.Text, @"tabId (\S+?):").Groups[1].Value, r.Text); }

            // --steady: measured loads again and again, to see that no number is missing or jumps.
            if (Environment.GetCommandLineArgs().Contains("--steady"))
            {
                var (busy, _) = await New(site.Url.Replace("127.0.0.1", "admin.example") + "/admin"); for (var i = 0; i < 4; i++) { var heard = (await Use("page_check", busy, "\"loads\":5")).Text; Console.WriteLine(string.Join(" | ", Regex.Matches(heard.Split("== Frame")[^1], @"(first content after|blocked it for) [^)]*\)").Select(m => m.Value))); }
                return 0;
            }
            // Real sites, only looked at: --sites a,b,c prints what the tools say of each, side by side.
            if (Environment.GetCommandLineArgs().SkipWhile(x => x != "--sites").Skip(1).FirstOrDefault() is { } sites)
            {
                await Task.WhenAll(sites.Split(',').Select(async url => { var w = Stopwatch.StartNew(); var (tab, said) = await New(url); var a = w.ElapsedMilliseconds; var i = await Use("computer", tab, "\"action\":\"wait\",\"until\":\"network_idle\",\"duration\":15"); var b = w.ElapsedMilliseconds; var p = await Use("page_check", tab); var log = await Use("read_console_messages", tab, "\"onlyErrors\":true,\"limit\":5"); Console.WriteLine($"=== {url}: loaded {a} ms, quiet {b} ms, checked {w.ElapsedMilliseconds} ms{(i.Bad ? "\n" + i.Text : "")}\n{(p.Bad ? "ERROR " : "")}{p.Text}\n--- errors\n{log.Text}"); }));
                return 0;
            }
            // Two parts that need nothing of each other, so they can run side by side: --part page, --part frames.
            var part = Environment.GetCommandLineArgs().SkipWhile(x => x != "--part").Skip(1).FirstOrDefault();
            if (part != "page")
            {
                // An app in a frame from another site, as in the Shopify admin
                var (host, _) = await New(site.Url.Replace("127.0.0.1", "admin.example") + "/admin"); var calm = await Use("computer", host, "\"action\":\"wait\",\"until\":\"network_idle\",\"duration\":5"); Check("the network of a page with such a frame gets quiet", !calm.Bad, calm.Text); for (var i = 0; i < 30 && !(await Use("read_network_requests", host, "\"onlyFailed\":true")).Text.Contains("500 GET"); i++) await Task.Delay(250);
                var inside = (await Use("read_console_messages", host)).Text; Check("errors of an app in a frame from another site", inside.Contains("inside the app") && Regex.IsMatch(inside, @"TypeError[^\n]*app\.example[^\n]*/inner:\d+"), inside); var asked = (await Use("read_network_requests", host, "\"limit\":100")).Text; Check("and its requests", Regex.IsMatch(asked, @"500 GET http://app\.example:\d+/api/broken"), asked);
                var number = Regex.Match(asked, @"#(\d+) 500 GET").Groups[1].Value; Check("with their bodies", number.Length > 0 && (await Use("read_network_requests", host, $"\"request\":{number}")).Text.Contains("{\"error\":\"database\"}"));

                // The report tells the app in the frame from the page around it
                var both = (await Use("page_check", host)).Text; File.WriteAllText(Path.Combine(outDir, "frames.txt"), both); var parts = both.Split("\n\n== "); var outer = parts.FirstOrDefault(x => x.StartsWith("The page itself")) ?? ""; var inner = parts.FirstOrDefault(x => x.StartsWith("Frame ")) ?? "";
                Check("the app in the frame has a report of its own", inner.Contains("app.example") && inner.Contains("\"App\""), both); Check("its nameless back button is found, also one in a web component", inner.Contains("2 buttons or links without a name") && inner.Contains("button#back") && inner.Contains("in x-tool"), inner); Check("named ones are not", !inner.Contains("#named"), inner); Check("the page around it is not blamed", outer.Contains("no buttons or links without a name") && outer.Contains("no errors in the console") && outer.Contains("no failed requests"), outer);
                Check("its errors and requests are its own", inner.Contains("inside the app") && inner.Contains("500 GET http://app.example") && inner.Contains("fields without a label"), inner);
                double Num(string text, string sign) => Regex.Match(text, sign + @" (\d+) ms") is { Success: true } q ? double.Parse(q.Groups[1].Value) : -1; Check("whose scripts held things up is told apart", Num(inner, "blocked it for") is > 60 and < 6000 && Num(outer, "blocked it for") is >= 0 and < 100, inner + outer); Check("when it began, and its times from there", Num(inner, "it began") >= 400 && inner.Contains("ms after the page began"), inner);
                var alone = (await Use("page_check", host, $"\"frame\":\"{Regex.Match(both, @"== Frame (f\d+)").Groups[1].Value}\"")).Text; Check("one frame alone", alone.Contains("== Frame") && !alone.Contains("== The page itself"), alone);
                // Times to go by
                var low = new HashSet<int>(); var lifted = new HashSet<int>(); using var stop = new CancellationTokenSource(); List<(int Id, bool Idle)> Now() => Process.GetProcessesByName(Path.GetFileNameWithoutExtension(browser)).Select(p => { try { return p.StartTime >= brave.StartTime.AddSeconds(-2) ? (p.Id, p.PriorityClass == ProcessPriorityClass.Idle) : (0, false); } catch (Exception) { return (0, false); } }).Where(p => p.Item1 > 0).ToList();
                foreach (var p in Now()) if (p.Idle) low.Add(p.Id); var watch = Task.Run(async () => { while (!stop.IsCancellationRequested) { foreach (var p in Now()) if (!p.Idle && low.Contains(p.Id)) lifted.Add(p.Id); await Task.Delay(100); } });
                var three = (await Use("page_check", host, "\"loads\":3")).Text; stop.Cancel(); await watch; File.WriteAllText(Path.Combine(outDir, "loads.txt"), three); Check("the middle of three loads, for the app by itself", three.Contains("the middle of 3 loads") && Regex.IsMatch(three.Split("== Frame")[^1], @"blocked it for \d+ ms \(each: \d+, \d+, \d+\)"), three);
                var again = (await Use("page_check", host, "\"loads\":1,\"returning\":true")).Text; string Scripts(string text) => Regex.Match(text.Split("== Frame")[^1], @"Script \d+: [\d.]+ k?B").Value;
                Check("a first visit has no cache in the app's frame either, a returning one has", !Scripts(three).EndsWith(": 0 B") && Scripts(three).Length > 0 && Scripts(again).EndsWith(": 0 B") && again.Contains("returning visitor"), Scripts(three) + " and " + Scripts(again));
                Check("pages nobody sees got normal priority meanwhile, and gave it back", low.Count > 0 && lifted.Count > 0 && Now().Where(p => lifted.Contains(p.Id)).All(p => p.Idle), $"{low.Count} idle, {lifted.Count} lifted"); Check("a plain look warns about its times", both.Contains("they can be far too high"), both);

                var (late, _) = await New(site.Url.Replace("127.0.0.1", "admin.example") + "/late"); await Task.Delay(6500); var waited = (await Use("page_check", late, "\"loads\":2")).Text; Check("waits for an app that begins long after the page is quiet", Regex.IsMatch(waited.Split("== Frame")[^1], @"first content after \d+ ms \(each: \d+, \d+\)") && waited.Contains("app.example"), waited); await claude.Use("tabs_close", new JsonObject { ["tabId"] = late });

                // The same on a slow phone
                await Use("emulate", host, "\"cpu\":6,\"network\":\"slow_3g\",\"screen\":\"phone\""); var slow = (await Use("page_check", host, "\"loads\":1")).Text; File.WriteAllText(Path.Combine(outDir, "frames-slow.txt"), slow); var slowApp = slow.Split("== Frame")[^1]; var quickApp = three.Split("== Frame")[^1];
                Check("a slow processor and network reach the app in the frame", Num(slowApp, "blocked it for") is var held && Num(quickApp, "blocked it for") is var base1 && held > 4 * base1 && held < 9 * base1 && slowApp.Contains("slow request"), $"{Num(quickApp, "blocked it for")} and {Num(slowApp, "blocked it for")}: {slowApp}"); Check("the app keeps its size on a phone", slowApp.Contains(", 600 by 300."), slowApp[..Math.Min(200, slowApp.Length)]); Check("the app sees a phone from its first script on", (await Use("read_console_messages", host)).Text.Contains("agent mobile")); await Use("emulate", host, "\"reset\":true");

                // A page nobody looks at is timed as if it were in front
                var (still, _) = await New(site.Url + "/dev"); await Task.Delay(3000); var timed = (await Use("page_check", still)).Text; Check("first content is not counted late in a tab nobody sees", Num(timed, "first content after") is >= 0 and < 1000, timed); await claude.Use("tabs_close", new JsonObject { ["tabId"] = still });
            }
            if (part != "frames")
            {
                var (t, _) = await New(site.Url + "/dev"); var quiet = await Use("computer", t, "\"action\":\"wait\",\"until\":\"network_idle\""); Check("waits until the network is quiet, the slow one too", !quiet.Bad && (await Use("read_network_requests", t, "\"urlPattern\":\"slow\"")).Text.Contains(" 200 "), quiet.Text);

                // Console
                var log = (await Use("read_console_messages", t)).Text; File.WriteAllText(Path.Combine(outDir, "console.txt"), log);
                Check("the very first error of the page is there", Regex.IsMatch(log, @"error: Uncaught ReferenceError: firstLine is not defined\s+\(http://[^)]+/dev:\d+:\d+\)"), log); Check("an error names its file, line and the calls", Regex.IsMatch(log, @"error: Uncaught TypeError: [^\n]*\(http://[^)]+/app\.js:4:\d+\)\n    at price \S+/app\.js:4"), log);
                Check("a rejected promise too", log.Contains("(in promise) Error: nobody caught me"), log); Check("objects are written out", log.Contains("log: cart {items: 2, total: 499.5} [1, 2]"), log); Check("the same message is counted", log.Contains("error x3: same trouble"), log);
                var only = (await Use("read_console_messages", t, "\"onlyErrors\":true")).Text; Check("only errors", !only.Contains("cart {") && !only.Contains("old API") && only.Contains("firstLine"), only);

                // Requests
                var net = (await Use("read_network_requests", t, "\"limit\":100")).Text; File.WriteAllText(Path.Combine(outDir, "network.txt"), net);
                Check("requests from the first on", Regex.IsMatch(net, @"#1 200 GET \S+/dev \(Document, \d+ ms, "), net); Check("a file that is not there", Regex.IsMatch(net, @"404 GET \S+/gone\.png"), net); Check("why another site refused", net.Contains("FAILED blocked by CORS"), net);
                var failed = (await Use("read_network_requests", t, "\"onlyFailed\":true")).Text; Check("only the failed ones", failed.Contains("/api/broken") && failed.Contains("/gone.png") && !failed.Contains("app.js"), failed);
                var cart = Regex.Match(net, @"#(\d+) 200 GET \S+/api/cart\?").Groups[1].Value; var one = (await Use("read_network_requests", t, $"\"request\":{cart}")).Text; File.WriteAllText(Path.Combine(outDir, "request.txt"), one);
                Check("one request with headers and body", one.Contains("X-Shop: demo") && one.Contains("\"items\"") && one.Contains("asked for by") && one.Contains("app.js:7"), one);
                var login = Regex.Match(net, @"#(\d+) 200 POST \S+/api/login").Groups[1].Value; var post = (await Use("read_network_requests", t, $"\"request\":{login}")).Text; Check("what was sent", post.Contains("\"user\":\"asha\""), post);
                Check("keys, tokens, passwords and cards are hidden everywhere", !Regex.IsMatch(net + one + post + log, "SECRET|4111") && one.Contains("[hidden]") && post.Contains("[hidden]"), one + post);

                await Use("javascript_tool", t, "\"text\":\"void fetch('/api/very-slow')\""); var nearly = await Use("computer", t, "\"action\":\"wait\",\"until\":\"network_idle\""); Check("names what is still open when it calls the network quiet", !nearly.Bad && nearly.Text.Contains("apart from") && nearly.Text.Contains("/api/very-slow"), nearly.Text);

                // The whole page at a glance
                var check = (await Use("page_check", t)).Text; File.WriteAllText(Path.Combine(outDir, "check.txt"), check);
                foreach (var (what, sign) in new[] { ("console errors", "errors in the console"), ("failed requests", "failed requests"), ("a broken image", "1 broken image"), ("sideways scrolling and its cause", "div#wide.wide by "), ("a field without a label", "1 field without a label"), ("an id used twice", "#twin x2"), ("no viewport", "no viewport meta tag"), ("no lang", "no lang on <html>"), ("an image without alt", "1 image without alt"), ("the slow request", "/api/slow") }) Check("page_check finds " + what, check.Split("\nFine:")[0].Contains(sign), check);
                Check("an svg is never too large", check.Contains("no images much larger"), check); Check("and has the load times", Regex.IsMatch(check, @"largest content \(LCP\) after \d+") && Regex.IsMatch(check, @"layout shift \(CLS\) [\d.]+"), check);

                // One element
                var el = (await Use("inspect_element", t, "\"selector\":\"#buy\"")).Text; File.WriteAllText(Path.Combine(outDir, "inspect.txt"), el);
                Check("the rules of an element, strongest first, with file and line", Regex.IsMatch(el, @"Rules, the strongest first:\n  #buy \{ color: rgb\(0, 0, 255\); position: relative \}\s+\S+/shop\.css:4\n  \.btn \{ color: red; padding: 4px \}\s+\S+/shop\.css:2"), el);
                Check("what covers it", el.Contains("covered by div#cover"), el); Check("what listens", el.Contains("click: function bought()"), el); Check("a wrong selector says so", (await Use("inspect_element", t, "\"selector\":\"#nobody\"")) is { Bad: true } none && none.Text.Contains("nothing on the page"));

                await Use("navigate", t, "\"url\":\"reload\""); await Use("computer", t, "\"action\":\"wait\",\"until\":\"network_idle\""); var warm = (await Use("page_check", t)).Text; await Use("navigate", t, "\"url\":\"hard_reload\""); await Use("computer", t, "\"action\":\"wait\",\"until\":\"network_idle\""); var cold = (await Use("page_check", t)).Text;
                Check("says what came from the cache, and a hard reload has none", warm.Contains("from the cache") && !cold.Contains("from the cache"), warm + cold);

                // Other screens
                var phone = (await Use("emulate", t, "\"screen\":\"phone\",\"network\":\"slow_4g\",\"cpu\":4,\"colors\":\"dark\"")).Text; await Use("navigate", t, "\"url\":\"reload\"");
                var seen = (await Use("javascript_tool", t, "\"text\":\"[innerWidth > 390, matchMedia('(prefers-color-scheme: dark)').matches, /Mobile/.test(navigator.userAgent), 'ontouchstart' in window, document.documentElement.clientWidth, getComputedStyle(document.getElementById('buy')).fontSize].join(' ')\"")); Check("a phone on a slow network with dark colors", seen.Text.Contains("true true true true 980"), phone + " | " + seen.Text);
                Check("scripts need no yes on this PC's own address", !seen.Bad, seen.Text); var back = (await Use("emulate", t, "\"reset\":true")).Text; var now = (await Use("javascript_tool", t, "\"text\":\"[/Mobile/.test(navigator.userAgent), screen.width > 390].join(' ')\"")).Text; Check("and back", now.Contains("false true"), back + now);
                var off = await Use("emulate", t, "\"network\":\"offline\""); var cut = await Use("navigate", t, "\"url\":\"reload\""); Check("offline is offline", cut.Bad && cut.Text.Contains("ERR_INTERNET_DISCONNECTED"), cut.Text); await Use("emulate", t, "\"reset\":true"); Check("a reload brings it back", !(await Use("navigate", t, "\"url\":\"hard_reload\"")).Bad);

                // Pages that do not come
                var free = new TcpListener(IPAddress.Loopback, 0); free.Start(); var dead = ((IPEndPoint)free.LocalEndpoint).Port; free.Stop();
                var (d, said) = await New($"http://127.0.0.1:{dead}/"); Check("a server that is not running is named", d.Length > 0 && said.Contains("DID NOT LOAD: net::ERR_CONNECTION_REFUSED") && said.Contains("is the server running"), said); var missing = await Use("navigate", d, $"\"url\":\"{site.Url}/nowhere\""); Check("a 404 too", missing.Text.Contains("HTTP 404"), missing.Text);

                // Pictures and waiting
                var full = await Use("computer", t, "\"action\":\"screenshot\",\"full_page\":true,\"scale\":0.5"); Check("a picture of the whole page", full.Text.Contains("the whole page") && full.All.Any(c => (string?)c!["type"] == "image"), full.Text);
                await Use("navigate", t, "\"url\":\"reload\""); var gone = await Use("computer", t, "\"action\":\"wait\",\"text\":\"Loading\",\"until\":\"gone\",\"duration\":5"); Check("waits until a text is gone", !gone.Bad && gone.Text.Contains("no longer shows"), gone.Text);
                var page = (await Use("read_page", t)).Text; var buy = Regex.Match(page, @"^(\S+) button ""Buy""", RegexOptions.Multiline).Groups[1].Value; var bit = await Use("computer", t, $"\"action\":\"screenshot\",\"ref\":\"{buy}\",\"scale\":2"); Check("a picture of one control", bit.Text.Contains("the control " + buy), bit.Text);

                // The link breaks, as when Coflow or the extension is updated.
                using (var pipe = new System.IO.Pipes.NamedPipeClientStream(".", Bridge.PipeName(brave.Id), System.IO.Pipes.PipeDirection.InOut)) { pipe.Connect(2000); if (GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var relay)) Process.GetProcessById((int)relay).Kill(); }
                await Task.Delay(300); var clock = Stopwatch.StartNew(); (string Text, bool Bad, JsonArray All) after = default; for (var i = 0; i < 20; i++) { after = await Use("read_page", t); if (!after.Bad) break; await Task.Delay(500); }
                Check($"after a break the tabs are still the session's ({clock.ElapsedMilliseconds} ms)", !after.Bad && after.Text.Contains("button \"Buy\""), after.Text); var press = await Use("inspect_element", t, $"\"ref\":\"{buy}\""); Check("and so are the refs", !press.Bad && press.Text.Contains("id=\"buy\""), press.Text); Check("all tabs", (await claude.Use("tabs_context", new JsonObject())).Text.Split('\n').Length >= 2);
            }
        }
        catch (Exception e) { bad++; Console.WriteLine("FAIL " + e); }
        finally { claude?.Dispose(); Bridge.CloseAll(); try { brave?.Kill(true); } catch (Exception) { } foreach (var k in Bridge.Browsers) Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree($@"{k}\NativeMessagingHosts\{testHost}", false); }
        Console.WriteLine(bad == 0 ? "ALL PASS" : $"{bad} FAILED"); return bad == 0 ? 0 : 1;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(nint pipe, out uint process);

    private static string ReplaceLineEnds(this string s) => s.Length > 1500 ? s[..1500].ReplaceLineEndings(" / ") : s.ReplaceLineEndings(" / ");

    private sealed class Bench : IDisposable
    {
        private readonly TcpListener at = new(IPAddress.Loopback, 0); public string Url { get; } public string Other = "";
        public Bench()
        {
            at.Start(); Url = $"http://127.0.0.1:{((IPEndPoint)at.LocalEndpoint).Port}";
            _ = Task.Run(async () => { while (true) { TcpClient c; try { c = await at.AcceptTcpClientAsync(); } catch (Exception) { return; } _ = Task.Run(async () => { using (c) try { await Answer(c.GetStream()); } catch (Exception) { } }); } });
        }
        private async Task Answer(NetworkStream s)
        {
            var b = new byte[16384]; var n = await s.ReadAsync(b); var path = Encoding.ASCII.GetString(b, 0, n).Split(' ')[1].Split('?')[0]; if (path == "/api/slow") await Task.Delay(1300); if (path == "/api/very-slow") await Task.Delay(4000);
            var (code, type, body) = path switch
            {
                "/dev" => ("200 OK", "text/html", Faulty), "/app.js" => ("200 OK", "text/javascript", Script.Replace("OTHER", $"'{Other}'")), "/shop.css" => ("200 OK", "text/css", Css),
                "/api/cart" => ("200 OK", "application/json", "{\"items\":[1,2],\"access_token\":\"SECRETBODY\"}"), "/api/login" => ("200 OK", "application/json", "{\"ok\":true}"), "/api/slow" => ("200 OK", "application/json", "{}"), "/api/broken" => ("500 Internal Server Error", "application/json", "{\"error\":\"database\"}"),
                "/admin" => ("200 OK", "text/html", $"<!doctype html><html lang=en><title>Admin</title><meta name=viewport content='width=device-width'><h1>Admin</h1><button>Menu</button><script>setTimeout(()=>{{const f=document.createElement('iframe');f.src='{Other.Replace("127.0.0.1", "app.example")}/inner';f.width=600;f.height=300;document.body.append(f)}},500)</script>"),
                "/inner" => ("200 OK", "text/html", "<!doctype html><html lang=en><title>App</title><h1>App</h1><button id=back><svg width=16 height=16><path d='M0 0h9'/></svg></button><x-tool></x-tool><button id=named aria-label=Close><svg width=16 height=16></svg></button><button id=named2><svg width=16 height=16><title>Help</title></svg></button><x-tool label=Send></x-tool><input id=q1><input id=q2><p>one</p><p>two</p><script>customElements.define('x-tool',class extends HTMLElement{connectedCallback(){this.attachShadow({mode:'open'}).innerHTML='<button><svg width=16 height=16></svg></button>'}});console.log('agent '+(/Mobile/.test(navigator.userAgent)?'mobile':'desktop'));</script><script src=/work.js></script><script>console.error('inside the app');new Worker('/worker.js');setTimeout(()=>{fetch('/api/broken');null.x},400)</script>"),
                "/logo.svg" => ("200 OK", "image/svg+xml", "<svg xmlns='http://www.w3.org/2000/svg' width='900' height='300'/>"), "/favicon.ico" => ("200 OK", "image/svg+xml", "<svg xmlns='http://www.w3.org/2000/svg'/>"), "/work.js" => ("200 OK\r\nCache-Control: max-age=3600", "text/javascript", "function work(){let n=0;for(let i=0;i<2e6;i++)n=(n*31+i)|0;return n}const t0=performance.now();for(let i=0;i<150;i++)work();console.log('work took '+Math.round(performance.now()-t0)+' ms');"), "/late" => ("200 OK", "text/html", $"<!doctype html><html lang=en><title>Late</title><meta name=viewport content='width=device-width'><h1>Late</h1><script>setTimeout(()=>{{const f=document.createElement('iframe');f.src='{Other.Replace("127.0.0.1", "app.example")}/inner';f.width=600;f.height=300;document.body.append(f)}},4000)</script>"), "/worker.js" => ("200 OK", "text/javascript", "setInterval(()=>{},1000)"), "/lib-latest.js" => ("302 Found\r\nLocation: /lib.js", "text/plain", ""), "/lib.js" => ("200 OK\r\nCache-Control: max-age=3600", "text/javascript", "window.lib=1"),
                "/dot.png" => ("200 OK", "image/svg+xml", "<svg xmlns='http://www.w3.org/2000/svg' width='20' height='20'/>"), _ => ("404 Not Found", "text/plain", "no such page"),
            };
            var bytes = Encoding.UTF8.GetBytes(body); await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {code}\r\nContent-Type: {type}\r\nSet-Cookie: sid=SECRETCOOKIE\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n")); await s.WriteAsync(bytes);
        }
        public void Dispose() => at.Stop();
    }
}
