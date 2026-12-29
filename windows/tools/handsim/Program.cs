// Thousands of simulated people use the hand mouse: click, double-click, right-click, drag and scroll, and in between relax, make fists, wave and
// talk with their hands. The app's own click rules decide what that was. How often is it right, and what goes wrong?
using System.Diagnostics; using System.Text.Json; using Coflow.Core;
var began0 = Stopwatch.GetTimestamp(); var arg = new Dictionary<string, string>(); foreach (var a in args.Select(a => a.Split('=', 2))) arg[a[0]] = a.Length > 1 ? a[1] : "1"; double Arg(string k, double d) => arg.TryGetValue(k, out var v) ? double.Parse(v) : d;
int people = (int)Arg("people", 5000), things = arg.ContainsKey("map") ? 40 : (int)Arg("things", 40), first = (int)Arg("first", 0); double hard = Arg("hard", 1), speed = Arg("speed", 1);
var curve = arg.TryGetValue("curve", out var learned) ? JsonDocument.Parse(File.ReadAllText(learned)).RootElement.GetProperty("handCurve").EnumerateArray().Select(q => q.GetDouble()).ToArray() : null;
var kinds = typeof(HandTuning).GetProperties().ToDictionary(q => q.Name);
HandTuning Make(IEnumerable<KeyValuePair<string, double>> set) { var t = new HandTuning(); foreach (var (k, v) in set) if (kinds.TryGetValue(k, out var kind)) kind.SetValue(t, v); return t; }
var given = arg.TryGetValue("set", out var file) ? JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(file))! : arg.Where(a => kinds.ContainsKey(a.Key)).ToDictionary(a => a.Key, a => double.Parse(a.Value));
var par = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, (int)Arg("threads", Environment.ProcessorCount - 4)) };

Sim.Hands = arg.GetValueOrDefault("hands", "bones"); Sim.Lessons = arg.ContainsKey("export"); var brain = arg.TryGetValue("net", out var netFile) ? File.ReadAllText(netFile) : null;
// A set may also say how the network is used: Agree and Alone beside the rules, or Only 1 without them. Without any of these it is not asked.
Sim With(Sim s, IReadOnlyDictionary<string, double> set) { if (brain is null) return s; if (set.ContainsKey("Only")) s.Sense = new HandSense(brain); else if (set.ContainsKey("Agree")) s.Second = (new HandSense(brain), set["Agree"], set.GetValueOrDefault("Alone", 2), set.GetValueOrDefault("Clear", 0)); return s; }

if (arg.ContainsKey("shapes") && !arg.ContainsKey("sweep"))
{
    // What the rules measure of a hand that is held easy, one that curls, and one that closes into a fist, from every angle along the arm.
    foreach (var tilt in new[] { -45, -30, -15, 0, 15, 30, 45 })
    {
        var a = new Arm(1, new(55, tilt)); Console.WriteLine($"camera tilted {tilt}"); void Row(string name, double curl, double fist)
        {
            var q = (double[])Arm.Rest.Clone(); q[Arm.Curl] = curl; var o = a.See(q, 0, [fist, fist, fist], 0); double L(int i, int j) => Math.Sqrt((o[i].X - o[j].X) * (o[i].X - o[j].X) + (o[i].Y - o[j].Y) * (o[i].Y - o[j].Y)); double Out(int t, int m) => L(0, t) / L(0, m); var size = L(0, 9); var fold = (L(12, 9) + L(16, 13) + L(20, 17)) / 3 / size;
            Console.WriteLine($"  {name,-10} index {Out(8, 6):0.00} middle {Out(12, 10):0.00} ring {Out(16, 14):0.00} little {Out(20, 18):0.00} | tips from knuckles {fold:0.00} | palm length to width {size / L(5, 17):0.00}");
        }
        foreach (var c in new[] { .05, .2, .4 }) Row($"curl {c}", c, 0); foreach (var f in new[] { .5, 1 }) Row($"fist {f}", .32, f);
    }
    return;
}

if (arg.TryGetValue("trace", out var one))
{
    // trace=person:thing shows every picture of one thing somebody did.
    var (who, what) = (int.Parse(one.Split(':')[0]), int.Parse(one.Split(':')[1])); var s = new Sim(who, Make(given), hard, speed, curve) { Trace = new() }; var done = s.Run(what + 1); var o = done[^1]; var h = s.Who; if (arg.ContainsKey("hand")) Console.WriteLine(s.Look());
    Console.WriteLine($"{o.Did}: {o.Result} | touch {h.Touch:0.00} rest {h.Rest:0.00} close {h.Close:0.00}s open {h.Open:0.00}s push {h.Push:0.00} curl {h.Curl:0.00} bent {h.Bent:0.00} rate {h.Rate:0} camera {h.Camera.Far:0} cm, tilt {h.Camera.Along:0}/{h.Camera.Across:0}, turned {h.Camera.Turned:0}, hand rolled {h.Roll:0}{(h.Left ? ", left" : "")} noise {h.White:0.000}/{h.Slow:0.000}"); var from = s.Trace.FindLastIndex(q => q.Gap == -2);
    var rows = s.Trace.Skip(from + 1).ToArray(); bool Act(int k) => rows[k].Gap == -3 || rows[k].Act.Any(char.IsUpper);
    // Only the moments around what happened, unless all is asked for.
    for (var k = 0; k < rows.Length; k++) { var (t, g, at, act) = rows[k]; if (g == -3) { Console.WriteLine($"{t,8:0.000}   -- {act}, to {at.X:0},{at.Y:0}"); continue; } if (!arg.ContainsKey("all") && !Enumerable.Range(k - 8, 24).Any(z => z >= 0 && z < rows.Length && Act(z))) continue; Console.WriteLine($"{t,8:0.000} {g,6:0.00} {new string('#', (int)(Math.Clamp(g, 0, 1.2) * 30)),-30} {at.X,5:0},{at.Y,-5:0} {act}"); }
    return;
}

if (arg.TryGetValue("tune", out var kept))
{
    // tune=file seconds=600: better limits by trying. Every round has people nobody has seen yet. A change stays only when it is clearly better
    // for the same people doing the same things and living the same hour, and again for others. No limit goes far from where the owner's own recordings put it.
    var weigh = Arg("hour", 1.5); var r = new Random((int)Arg("seed", 1)); var bell = new Dice((int)Arg("seed", 1)); var until = Arg("seconds", 600); var now = new Dictionary<string, double>(given); var start = new HandTuning(); var next = 1_000_000 * (1 + (int)Arg("seed", 1));
    string[] still = ["Closed", "Opened", "Relaxed", "LongPress", "Lone", "StepStill", "BackExact", "FoldExact", "TipsCarry", "WobbleTwice", "Glitch", "DoubleClick", "Personal", "LeftTouch", "LostGrace", "ArmTime", "ArmSpeed", "AngleKnown", "LeapTime", "StillCount", "StepPart", "StepFell", "StepLimit", "Settled", "SettledBy", "NoFist", "AngleLeast", "PalmWide", "Middle", "MiddleLead", "MiddleBack"]; var names = kinds.Keys.Except(still).ToArray(); double At(string k) => now.TryGetValue(k, out var v) ? v : (double)kinds[k].GetValue(start)!; double Home(string k) => (double)kinds[k].GetValue(start)!;
    double[] Costs(Dictionary<string, double> set, int from, int n) { var c = new double[n]; Parallel.For(0, n, par, i => { var q = from + i; var o = new Sim(q, Make(set), q % 4 == 0 ? 1.5 : 1, speed, curve).Run(things); var d = new Day(q, Make(set), null, 0, 0).Run(1500); c[i] = o.Average(z => z.Cost) + 0.01 * weigh * (d.Clicks.Sum() + d.Menus.Sum() + 0.4 * d.Scrolls.Sum()) * 3600 / 1500 + 0.15 * (1 - d.Done / Math.Max(1.0, d.Meant)); }); return c; }
    (double Gain, double Sure) Against(double[] a, double[] b) { var d = a.Zip(b, (x, y) => x - y).ToArray(); var m = d.Average(); return (100 * m, m / Math.Max(1e-9, Math.Sqrt(d.Sum(x => (x - m) * (x - m)) / (d.Length - 1) / d.Length))); }
    long tried = 0; for (var round = 0; Stopwatch.GetElapsedTime(began0).TotalSeconds < until; round++)
    {
        const int Some = 240, More = 1200; var from = next; next += Some + More; var old = Costs(now, from, Some); var best = (Gain: 0.0, Sure: 0.0, Set: now, What: ""); tried += Some;
        for (var c = 0; c < 9; c++)
        {
            var set = new Dictionary<string, double>(now); var what = new List<string>(); foreach (var k in names.OrderBy(_ => r.Next()).Take(1 + r.Next(5))) { var home = Home(k); var v = Math.Round(Math.Clamp(At(k) + 0.14 * home * bell.Gauss(), 0.6 * home, 1.5 * home), 4); set[k] = v; what.Add($"{k} {v}"); }
            var (g, z) = Against(old, Costs(set, from, Some)); tried += Some; if (g > best.Gain) best = (g, z, set, string.Join(", ", what));
        }
        if (best.Sure < 1.3) continue; var (gain, sure) = Against(Costs(now, from + Some, More), Costs(best.Set, from + Some, More)); tried += 2 * More; if (sure < 2.2) continue;
        now = best.Set; File.WriteAllText(kept, JsonSerializer.Serialize(now, new JsonSerializerOptions { WriteIndented = true })); Console.WriteLine($"{Stopwatch.GetElapsedTime(began0).TotalSeconds,5:0} s, round {round}, {tried * things:#,0} things: better by {gain:0.00} ({sure:0.0} sigma): {best.What}");
    }
    Console.WriteLine($"DONE {tried * things:#,0} things"); return;
}

var without = arg.TryGetValue("without", out var spared) ? spared.Split(',') : null; Sim Person(int q) => new(q, Make(given), hard, speed, curve, without);
if (arg.TryGetValue("export", out var lessons))
{
    // export=file people=3000: what a network is shown for every picture, and what the hand really did. First all people's numbers of pictures, then their pictures (half floats), then the answers.
    var shown = new Half[people][]; var truth = new byte[people][]; Parallel.For(0, people, par, i => { var see = new List<Half>(200_000); var does = new List<byte>(6000); var look = new HandLook(); var s = new Sim(first + i, Make(given), i % 4 == 0 ? 1.4 : hard, speed, curve) { Record = (p, dt, what) => { if (!look.Next(p, dt)) return; foreach (var v in look.Seen) see.Add((Half)v); does.Add(what); } }; s.Run(things); shown[i] = [.. see]; truth[i] = [.. does]; });
    using var f = new BinaryWriter(File.Create(lessons)); f.Write(people); f.Write(HandLook.Count); foreach (var t in truth) f.Write(t.Length); foreach (var v in shown) f.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(v.AsSpan())); foreach (var t in truth) f.Write(t);
    Console.WriteLine($"{people} people, {truth.Sum(t => (long)t.Length):#,0} pictures, {100.0 * truth.Sum(t => t.Count(x => x == 1)) / truth.Sum(t => t.Length):0.0}% pinched, {100.0 * truth.Sum(t => t.Count(x => x == 2)) / truth.Sum(t => t.Length):0.0}% folded"); return;
}
if (arg.TryGetValue("spread", out var wide))
{
    // spread=out.json points=2^27: whole hands, all 21 joints at once, evenly spread over everything a hand can do. more: how many to try around a pose that was the only one of its kind.
    if (brain is not null) { Sweep.Net = new HandSense(brain); Sweep.Agree = Arg("agree", 0.2); Sweep.Clear = Arg("clear", 0); } Sweep.Spread((long)Arg("first", 0), (long)Arg("points", 1 << 22), (int)Arg("more", 4), Make(given), par, wide, (Arg("along", 0), Arg("across", 0))); return;
}
if (arg.TryGetValue("kinds", out var kinds3)) { Actions.Kinds((int)Arg("count", 200000), kinds3); return; }
// real=folder: the owner's own recordings. watch: what the small view in the corner would have said.
if (arg.TryGetValue("real", out var own)) { var kept0 = own == "" ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Coflow", "hand", "recordings") : own; if (arg.ContainsKey("why")) Real.Why(kept0, Make(given), Arg("why", 0), Arg("for", 10), (int)Arg("every", 5)); else if (arg.ContainsKey("replay")) Real.Replay(kept0, Make(given)); else Real.Watch(kept0); return; }
if (arg.ContainsKey("hour")) { Day.Report((int)Arg("people", 1000), first, Make(given), brain is null ? null : new HandSense(brain), Arg("agree", 0.2), Arg("clear", 0), par, arg.GetValueOrDefault("out"), arg.GetValueOrDefault("name", "an hour at the computer")); return; }
if (arg.ContainsKey("whynot")) { Actions.Why((int)Arg("points", 1 << 18), Make(given)); return; }
if (arg.TryGetValue("actions", out var acted)) { Actions.Run((long)Arg("points", 1 << 20), Make(given), par, acted); return; }
if (arg.TryGetValue("poses", out var some)) { Sweep.Poses((int)Arg("count", 20), Make(given), some); return; }
if (arg.TryGetValue("sobolcheck", out var points))
{
    // The first points for comparing with another program, and the promise: every combination of lower and upper halves exactly once.
    var g = new Sobol(0); var v = new float[Sobol.Dims]; File.WriteAllLines(points, Enumerable.Range(0, 5000).Select(_ => { g.Next(v); return string.Join(',', v.Select(z => z.ToString("R"))); }));
    var late = new Sobol(4321); var seq = new Sobol(0); var w = new float[Sobol.Dims]; for (var i = 0; i < 4321; i++) seq.Next(w); late.Next(v); seq.Next(w); Console.WriteLine($"starting in the middle gives the same point: {v.AsSpan().SequenceEqual(w)}");
    var hit = new byte[1 << 21]; g = new Sobol(0); for (var i = 0; i < 1 << 21; i++) { g.Next(v); var c = 0; for (var d = 0; d < 21; d++) if (v[d] >= 0.5f) c |= 1 << d; hit[c]++; } Console.WriteLine($"{hit.Length:#,0} combinations of halves: hit once {hit.Count(h => h == 1):#,0}, never {hit.Count(h => h == 0):#,0}, more often {hit.Count(h => h > 1):#,0}"); return;
}
if (arg.ContainsKey("look")) { Sweep.Look(); return; }
if (arg.TryGetValue("sweep", out var swept))
{
    // sweep=out.json joints=1|2|3 step=1 seconds=0.1,0.25,0.6 angles=0 (degrees of the camera, both ways): every joint at every degree, no chance.
    Sweep.Net = brain is null ? null : new HandSense(brain); Sweep.Agree = Arg("agree", 0.2); Sweep.Clear = Arg("clear", 0);
    var tilts = arg.GetValueOrDefault("angles", "0").Split(',').Select(double.Parse).ToArray(); if (arg.ContainsKey("shapes")) { Sweep.Whole((int)Arg("step", 1), arg.GetValueOrDefault("seconds", "0.1,0.25,0.6").Split(',').Select(double.Parse).ToArray(), (from u in tilts from v in tilts select (u, v)).ToArray(), Make(given), par, swept); return; }
    Sweep.Run((int)Arg("joints", 1), (int)Arg("step", 1), arg.GetValueOrDefault("seconds", "0.1,0.25,0.6").Split(',').Select(double.Parse).ToArray(), (from u in tilts from v in tilts select (u, v)).ToArray(), Make(given), par, swept, (int)Arg("part", 0), (int)Arg("parts", 1)); return;
}
if (arg.TryGetValue("map", out var chart)) { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; Map.Run((long)Arg("things", 1e6), 40, (long)Arg("first", 100_000_000), Person, par, chart, string.Join(' ', args)); return; }

if (arg.ContainsKey("causes"))
{
    // The same people again, each time spared one difficulty. What goes away with it was caused by it.
    string[] all3 = ["", "tilt", "roll", "angle", "edge", "distance", "noise", "misread", "lost", "slow camera", "loose touch", "near rest", "small opening", "other fingers", "push", "long hold", "slow pinch", "curled hand", "hurry"]; var sums = new double[all3.Length, people][];
    Parallel.For(0, all3.Length * people, par, k => { int w = k / people, i = k % people, q = first + i; var c = new double[5]; foreach (var o in new Sim(q, Make(given), hard, speed, curve, w == 0 ? null : [all3[w]]).Run(things)) { c[Map.Kind(o)]++; c[4] += o.Cost; } sums[w, i] = c; });
    double Sum(int w, int k) => Enumerable.Range(0, people).Sum(i => sums[w, i][k]); var n = Enumerable.Range(0, 4).Sum(k => Sum(0, k)); Console.WriteLine($"{"per 100 things",-20}     cost not done by itself pointer");
    for (var w = 0; w < all3.Length; w++) { double P(int k) => 100 * (Sum(w, k) - (w == 0 ? 0 : Sum(0, k))) / n; Console.WriteLine($"{(w == 0 ? "as it is" : "no " + all3[w]),-20} {P(4),8:+0.00;-0.00} {P(1),8:+0.00;-0.00} {P(2),8:+0.00;-0.00} {P(3),8:+0.00;-0.00}"); } return;
}

if (arg.TryGetValue("sets", out var many))
{
    // sets=file: many sets of limits, all with the same people. One line for each.
    var sets = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, double>>>(File.ReadAllText(many))!.ToArray(); var cost = new double[sets.Length, people][]; var kinds2 = Enum.GetValues<Did>();
    Parallel.For(0, sets.Length * people, par, k =>
    {
        int s = k / people, i = k % people; var o = With(new Sim(first + i, Make(sets[s].Value), hard, speed, curve, arg.TryGetValue("without", out var no) ? no.Split(',') : null), sets[s].Value).Run(things); var c = new double[kinds2.Length * 2 + 4];
        foreach (var q in o) { c[(int)q.Did * 2]++; if (q.Result == Sim.Good) c[(int)q.Did * 2 + 1]++; c[^1] += q.Cost; c[^2]++; if (q.Result == "wrong button") c[^3]++; if (q.Result == "clicked while steering") c[^4]++; } cost[s, i] = c;
    });
    if (arg.TryGetValue("out", out var to)) File.WriteAllText(to, JsonSerializer.Serialize(sets.Select((s, k) => (s.Key, V: Enumerable.Range(0, people).Select(i => Math.Round(cost[k, i][^1] / cost[k, i][^2], 5)).ToArray())).ToDictionary(q => q.Key, q => q.V)));
    if (arg.ContainsKey("quiet")) return;
    Console.WriteLine($"{"",-24}  cost  worst " + string.Join(" ", kinds2.Where(d => d != Did.Steer).Select(d => $"{d,6}"[..Math.Min(7, $"{d,6}".Length)])) + "  wrong  stray   lost");
    for (var s = 0; s < sets.Length; s++)
    {
        var who = Enumerable.Range(0, people).Select(i => cost[s, i]).ToArray(); double Sum(int k) => who.Sum(c => c[k]); int L = who[0].Length; var all2 = Sum(L - 2); var bad = who.Select(c => c[L - 1] / c[L - 2]).Order().ToArray();
        Console.WriteLine($"{sets[s].Key,-24} {100 * Sum(L - 1) / all2,5:0.00} {100 * bad[bad.Length * 9 / 10],6:0.0} " + string.Join(" ", kinds2.Where(d => d != Did.Steer).Select(d => $"{100 * Sum((int)d * 2 + 1) / Math.Max(1, Sum((int)d * 2)),6:0.00}")) + $" {100 * Sum(L - 3) / all2,6:0.00} {100 * Sum(L - 4) / all2,6:0.00} {100 * (Sum((int)Did.Steer * 2) - Sum(L - 4)) / all2,6:0.00}");
    }
    Console.WriteLine($"{sets.Length * people * (long)things:#,0} things in {Stopwatch.GetElapsedTime(began0).TotalSeconds:0} s"); return;
}

var clock = Stopwatch.StartNew(); var all = new List<Outcome>[people];
Parallel.For(0, people, par, i => all[i] = new Sim(first + i, Make(given), hard, speed, curve, arg.TryGetValue("without", out var no) ? no.Split(',') : null).Run(things));
var flat = all.SelectMany(q => q).ToList(); Console.WriteLine($"{people} people, {flat.Count} things done, {clock.Elapsed.TotalSeconds:0} s. Cost per 100: {100 * flat.Average(o => o.Cost):0.00}. {flat.Count / clock.Elapsed.TotalSeconds:#,0} a second, {GC.GetTotalAllocatedBytes() / (double)flat.Count / 1024:0} KB each, {GC.CollectionCount(0)} collections");
var costs = all.Select(q => 100 * q.Average(o => o.Cost)).Order().ToArray(); Console.WriteLine($"by person: half below {costs[people / 2]:0.0}, worst tenth above {costs[people * 9 / 10]:0.0}, worst hundredth above {costs[people * 99 / 100]:0.0}");
foreach (var g in flat.GroupBy(o => o.Did).OrderBy(g => g.Key))
{
    var n = g.Count(); Console.WriteLine($"  {g.Key,-8} {n,8}  right {100.0 * g.Count(o => o.Result == Sim.Good) / n,6:0.00}%   " + string.Join(", ", g.Where(o => o.Result != Sim.Good).GroupBy(o => o.Result).OrderByDescending(x => x.Sum(o => o.Cost)).Select(x => $"{x.Key} {100.0 * x.Count() / n:0.00}%")));
}
if (arg.ContainsKey("why"))
    foreach (var did in new[] { Did.Click, Did.Unknown, Did.Tap, Did.Double, Did.Drag, Did.Right })
    {
        var list = flat.Where(o => o.Did == did).ToArray(); Console.WriteLine($"== {did}: how often it went wrong, by");
        for (var k = 0; k < Sim.Named.Length; k++) { var by = list.OrderBy(o => o.Notes[k]).ToArray(); Console.WriteLine($"  {Sim.Named[k],-14}" + string.Join("  ", Enumerable.Range(0, 8).Select(b => by[(b * by.Length / 8)..((b + 1) * by.Length / 8)]).Select(b => $"{b[b.Length / 2].Notes[k],5:0.00}:{100.0 * b.Count(o => o.Result != Sim.Good) / b.Length,4:0.0}%"))); }
    }
if (arg.TryGetValue("show", out var show))
{
    // show=Click:missed lists some, for trace.
    var (d, w) = (show.Split(':', 2)[0], show.Split(':', 2)[1]); var hits = Enumerable.Range(0, people).SelectMany(i => all[i].Where(o => o.Did.ToString() == d && o.Result == w).Select(o => (i, o))).Take(60); foreach (var (i, o) in hits) Console.WriteLine($"  trace={first + i}:{o.At}  " + string.Join(" ", o.Notes.Select((v, k) => $"{Sim.Named[k]} {v:0.00}")));
}
