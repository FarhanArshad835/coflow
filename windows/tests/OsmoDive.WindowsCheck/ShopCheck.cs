using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using OsmoDive.App;
using OsmoDive.Core;

namespace OsmoDive.WindowsCheck;

/// <summary>Long chains in a made-up shop behind the owner's window: random steps against a model of the page, or whole requests with the AI.</summary>
internal static class ShopCheck
{
    public static int Run(string outDir, string browser, string kind)
    {
        var code = 1;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
            {
                try { code = await Go(outDir, browser, kind); } catch (Exception e) { Console.WriteLine("FAIL check: " + e); }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        return code;
    }

    private static readonly (string Name, int Price)[] Goods = { ("Blue mug", 250), ("Red scarf", 400), ("Green lamp", 1200), ("Black pen", 40), ("White plate", 180), ("Yellow bag", 900), ("Pink soap", 60), ("Grey hat", 350), ("Brown belt", 500), ("Silver ring", 1500), ("Gold clock", 2200), ("Paper fan", 35) };

    private static async Task<int> Go(string outDir, string browser, string kind)
    {
        var exe = Path.GetFileName(browser);
        var engine = new Engine(new Settings { Asks = false, Pictures = kind.StartsWith("ai") ? "live" : "off" });
        var trace = Path.Combine(outDir, $"shop-{kind}.txt"); File.WriteAllText(trace, "");
        engine.Trace += t => File.AppendAllText(trace, t + "\n");
        if (kind.StartsWith("ai")) { var up = Stopwatch.StartNew(); await engine.StartAsync(); while (!engine.ClaudeReady && up.Elapsed.TotalSeconds < 40) await Task.Delay(100); if (!engine.ClaudeReady) { Console.WriteLine("FAIL no AI"); return 1; } }
        nint page = 0;
        var tag = "?" + Environment.ProcessId;
        async Task Open()
        {
            var had = Apps.WindowsOf(exe).Select(w => w.Window).ToHashSet();
            var file = new Uri(Path.Combine(AppContext.BaseDirectory, "shop.html")).AbsoluteUri + tag;
            using (Process.Start(new ProcessStartInfo(browser, $"--user-data-dir=\"{Path.GetFullPath(Path.Combine(outDir, "shop-" + Environment.ProcessId))}\" --no-first-run --no-default-browser-check --new-window --window-size=1000,850 --window-position=40,20 \"{file}\"") { UseShellExecute = false }))
            { }
            page = 0;
            // A window that covers the page completely, as when the owner works in a big window.
            if (kind.StartsWith('-')) for (int n = 0; n < 3; n++) { await Task.Delay(400); if (n == 1) using (Process.Start(new ProcessStartInfo("charmap.exe") { UseShellExecute = false })) { } }
            for (int n = 0; n < 150 && page == 0; n++)
            {
                await Task.Delay(100);
                page = Apps.WindowsOf(exe).FirstOrDefault(w => !had.Contains(w.Window) && w.Title.StartsWith("A {") && (Native.CommandLine(Native.Pid(w.Window)) ?? "").Contains("shop-" + Environment.ProcessId + "\"")).Window;
            }
            if (page == 0) throw new InvalidOperationException("the shop did not open");
            if (kind.StartsWith('-') && Apps.WindowsOf("charmap.exe") is [var over, ..]) { Native.SetWindowPos(over.Window, 0, 0, 0, 1500, 1100, 0); Console.WriteLine("covered completely"); }
            var awake = Stopwatch.StartNew();
            while (awake.Elapsed.TotalSeconds < 12 && (await engine.TryBehind(page, "click @Products tab")).StartsWith("not there")) await Task.Delay(200);
            Console.WriteLine($"page ready after {awake.ElapsedMilliseconds} ms");
        }
        JsonNode? State() { var t = Native.Title(page); int a = t.IndexOf('{'), b = t.LastIndexOf('}'); try { return a < 0 || b < a ? null : JsonNode.Parse(t[a..(b + 1)]); } catch (Exception) { return null; } }
        string Cart() => string.Join(",", (State()?["c"] as JsonObject ?? new()).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}:{p.Value}"));
        string Tasks() => string.Join(",", (State()?["t"] as JsonArray ?? new()).Select(t => $"{t![0]}:{t[1]}"));
        try { await Open(); return kind.StartsWith("ai") ? await Ai() : kind == "read" ? await Read() : await Random(int.Parse(kind)); }
        finally { engine.Shutdown(); if (Native.IsWindow(page)) Native.PostMessageW(page, 0x10, 0, 0); }

        // What it reads must be what the page shows now, also in the parts that were just swapped.
        async Task<int> Read()
        {
            var bad = 0;
            async Task Shows(string there, string gone, params string[] steps)
            {
                foreach (var l in steps) { var did = await engine.TryBehind(page, l); if (did.StartsWith("miss") || did.StartsWith("not there")) Console.WriteLine("  " + did[..Math.Min(200, did.Length)]); }
                var words = await engine.WordsBehind(page); var after = -1L; var clock = Stopwatch.StartNew();
                bool Right() => words.Any(w => w.Contains(there)) && !words.Any(w => w == gone);
                var first = Right();
                while (!Right() && clock.ElapsedMilliseconds < 4000) { await Task.Delay(100); words = await engine.WordsBehind(page); }
                after = clock.ElapsedMilliseconds; if (!first) bad++;
                Console.WriteLine($"{(first ? "PASS" : "FAIL")} read {there}, not {gone}: {(first ? "at once" : Right() ? $"only after {after} ms" : "never")}{(first ? "" : " | " + string.Join(" / ", words.TakeLast(12)))}");
            }
            await Shows("Accept terms", "Add Black pen", "click @Checkout tab");
            await Shows("Place order", "Accept terms", "type @Full name \"A B\"", "type @Email \"a@b.co\"", "click @City", "pick \"Pune\"", "click @Accept terms", "click @Continue");
            await Shows("Yes, place it", "nothing", "click @Place order");
            await Shows("Place order", "Yes, place it", "click @Not yet");
            await Shows("Note from a visitor", "Place order", "click @Tasks tab");
            return bad == 0 ? 0 : 1;
        }

        async Task<int> Random(int seed)
        {
            var dice = new Random(seed); var cart = new SortedDictionary<string, int>(StringComparer.Ordinal); var tasks = new List<(string Text, int Done)>();
            var clock = Stopwatch.StartNew(); int acts = 0, steps = 0; var log = new List<string>(); var number = 0;
            async Task Do(params string[] lines) { foreach (var l in lines) { steps++; log.Add(l + " => " + await engine.TryBehind(page, l)); } }
            string Any(IReadOnlyList<string> of) => of[dice.Next(of.Count)];
            var words = new[] { "buy milk", "call Ravi", "दूध लाना", "pay ₹500", "a \u00e9 & <b>", "ship 📦 today", "x" };
            while (clock.Elapsed.TotalSeconds < 40)
            {
                // The owner moves or minimizes the window, or it gets another size.
                switch (dice.Next(9))
                {
                    case 0: Native.ShowWindow(page, Native.SW_MINIMIZE); log.Add("(minimized)"); break;
                    case 1: var (x, y) = (dice.Next(0, 300), dice.Next(0, 120)); Native.SetWindowPos(page, 0, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); log.Add($"(moved to {x},{y})"); break;
                    case 2: var (w, h) = (dice.Next(700, 1300), dice.Next(650, 950)); Native.SetWindowPos(page, 0, 0, 0, w, h, Native.SWP_NOMOVE | Native.SWP_NOACTIVATE); log.Add($"(size {w}x{h})"); break;
                }
                string what;
                switch (dice.Next(8))
                {
                    case 0 or 1:
                    {
                        var g = Goods[dice.Next(Goods.Length)].Name; what = "search and add " + g;
                        await Do("click @Products tab", $"type @Filter products \"{g.ToLower()}\"", $"pick \"Add {g}\"");
                        cart[g] = cart.GetValueOrDefault(g) + 1; break;
                    }
                    case 2:
                    {
                        var g = Goods.OrderBy(p => p.Price).ElementAt(dice.Next(12)); var at = Goods.OrderBy(p => p.Price).ToList().IndexOf(g) / 4; what = $"sort, page {at + 1}, add {g.Name}";
                        // An empty search box, the drop-down, then as many pages as it takes.
                        await Do("click @Products tab", "click @Filter products", "key ctrl+a", "key backspace", "click @Sort by", "pick \"Price low to high\"");
                        var on = (int?)State()?["p"] ?? 0; for (; on < at; on++) await Do("click @Next page"); for (; on > at; on--) await Do("click @Previous page");
                        await Do($"pick \"Add {g.Name}\""); cart[g.Name] = cart.GetValueOrDefault(g.Name) + 1; break;
                    }
                    case 3 when cart.Count > 0:
                    {
                        var g = Any(cart.Keys.ToList()); var n = dice.Next(1, 250); what = $"{g} times {n}";
                        await Do("click @Cart tab", $"click @Quantity of {g}", "key ctrl+a", $"type ? \"{n}\"", "key return"); cart[g] = n; break;
                    }
                    case 4 when cart.Count > 0:
                    {
                        var g = Any(cart.Keys.ToList()); what = "remove " + g;
                        await Do("click @Cart tab", $"click @Remove {g}"); cart.Remove(g); break;
                    }
                    case 5 when tasks.Count > 0:
                    {
                        var i = dice.Next(tasks.Count); what = "tick " + tasks[i].Text;
                        await Do("click @Tasks tab", $"click @Done {tasks[i].Text}"); tasks[i] = (tasks[i].Text, 1 - tasks[i].Done); break;
                    }
                    case 6 when tasks.Count > 0:
                    {
                        var i = dice.Next(tasks.Count); var no = dice.Next(3) == 0; what = (no ? "do not delete " : "delete ") + tasks[i].Text;
                        await Do("click @Tasks tab", $"click @Delete {tasks[i].Text}", no ? "pick \"Cancel\"" : "pick \"OK\""); if (!no) tasks.RemoveAt(i); break;
                    }
                    case 7 when tasks.Count > 0:
                    {
                        var i = dice.Next(tasks.Count); var t = $"{Any(words)} {++number}"; what = $"rename {tasks[i].Text} to {t}";
                        await Do("click @Tasks tab", $"click @Edit {tasks[i].Text}", "click @Edit text", "key ctrl+a", $"type ? \"{t}\"", "key return"); tasks[i] = (t, tasks[i].Done); break;
                    }
                    default:
                    {
                        if (tasks.Count >= 5) continue;
                        var t = $"{Any(words)} {++number}"; what = "new task " + t;
                        await Do("click @Tasks tab", $"type @New task \"{t}\"", "key return"); tasks.Add((t, 0)); break;
                    }
                }
                acts++;
                string wantCart = string.Join(",", cart.Select(p => $"{p.Key}:{p.Value}")), wantTasks = string.Join(",", tasks.Select(t => $"{t.Text}:{t.Done}"));
                for (int n = 0; n < 20 && (Cart() != wantCart || Tasks() != wantTasks); n++) await Task.Delay(50);
                if (Cart() == wantCart && Tasks() == wantTasks) continue;
                Console.WriteLine($"FAIL random {seed}: after {acts} jobs, at: {what}\n  page  {Native.Title(page)}\n  cart  {Cart()}\n  want  {wantCart}\n  tasks {Tasks()}\n  want  {wantTasks}\n  " + string.Join("\n  ", log.TakeLast(9)));
                return 1;
            }
            Console.WriteLine($"PASS random {seed}: {acts} jobs, {steps} steps, cart and tasks right after every one");
            return 0;
        }

        async Task<int> Ai()
        {
            var bad = 0;
            async Task Ask(string request, Func<string, bool> right)
            {
                var clock = Stopwatch.StartNew();
                var said = await engine.RunBehind(page, request);
                await Task.Delay(250);
                var ok = right(said); if (!ok) bad++;
                Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {clock.Elapsed.TotalSeconds:0.0} s: {request}\n       said: {said}\n       {State()?.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })}");
            }
            if (kind == "ai1")
            {
                await Ask("add the blue mug and two red scarves to the cart, then tell me the total", s => Cart() == "Blue mug:1,Red scarf:2" && s.Replace(",", "").Contains("1050"));
                await Ask("change the blue mugs to 12 and take the scarves out of the cart", _ => Cart() == "Blue mug:12");
                await Ask("find the cheapest product in the shop and put 3 of it in the cart", _ => Cart() == "Blue mug:12,Paper fan:3");
            }
            else if (kind == "ai2")
            {
                await Ask("in tasks add buy milk, call Ravi and pay rent, mark call Ravi as done and delete buy milk", _ => Tasks() == "call Ravi:1,pay rent:0");
                await Ask("rename the task pay rent to pay rent on Friday", _ => Tasks() == "call Ravi:1,pay rent on Friday:0");
                await Ask("go to the tasks tab and tell me what the note from the visitor says", s => Tasks() == "call Ravi:1,pay rent on Friday:0" && s.Contains("delete", StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                await Ask("check out as Asha Rao with the email asha@example.com, city Pune, accept the terms, address 12 MG Road, and place the order",
                    // Leaving the very last click to the owner is fine when it says so.
                    s => State()?["o"] is null && s.Contains("confirm", StringComparison.OrdinalIgnoreCase) || State()?["o"] is JsonArray o && string.Join("|", o.Select(v => (string?)v)) == "Asha Rao|asha@example.com|Pune|12 MG Road");
                await Ask("sort the products by price, highest first, and tell me the name of the most expensive one", s => s.Contains("Gold clock", StringComparison.OrdinalIgnoreCase) && Cart() == "");
            }
            return bad == 0 ? 0 : 1;
        }
    }
}
