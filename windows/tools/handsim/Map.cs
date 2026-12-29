using System.Diagnostics; using System.Text.Json; using Coflow.Core;

/// <summary>
/// Counts everything that goes wrong, by what it was and by the conditions it happened in: every angle of the camera and of the hand, light, speed,
/// and how a person pinches. Only counts are kept, so it can run for as many things as there is time.
/// </summary>
static class Map
{
    /// <summary>What a person notices: 0 it was right, 1 they did something and it did not come out, 2 something happened that they did not do, 3 the pointer did not go where it should.</summary>
    public static int Kind(in Outcome o) => o.Result == Sim.Good ? 0 : o.Did == Did.Steer ? o.Result == "clicked while steering" ? 2 : 3 : o.Did >= Did.Relax ? 2 : 1;
    private static double Tilt(Person p) => Math.Acos(Math.Clamp(Math.Cos(p.Camera.Along * Math.PI / 180) * Math.Cos(p.Camera.Across * Math.PI / 180), -1, 1)) * 180 / Math.PI;
    public static readonly (string Name, double[] Edges, Func<Person, double> Of)[] Conditions =
    [
        ("where the hand is: 0 on the desk, 1 held up", [0.5], p => p.Desk ? 0 : 1), ("camera looks from the side, degrees", [10, 20, 30, 40, 50], Tilt),
        ("camera tilted along the arm, degrees", [-35, -25, -15, -5, 5, 15, 25, 35], p => p.Camera.Along), ("camera tilted across the arm, degrees", [-35, -25, -15, -5, 5, 15, 25, 35], p => p.Camera.Across),
        ("picture turned, degrees", [-30, -20, -10, 0, 10, 20, 30], p => p.Camera.Turned), ("hand rolled over, degrees", [-25, -15, -5, 5, 15, 25, 35], p => p.Roll), ("camera distance, cm", [40, 50, 60, 70, 80, 90], p => p.Camera.Far),
        ("hand beside the middle of the picture, hand sizes", [0.5, 1, 1.5, 2, 2.5], p => Math.Sqrt(p.Camera.OffX * p.Camera.OffX + p.Camera.OffY * p.Camera.OffY)), ("hand: 0 right, 1 left", [0.5], p => p.Left ? 1 : 0),
        ("noise of the hand model, share of a hand", [0.008, 0.012, 0.016, 0.02, 0.028], p => p.White + p.Slow), ("pictures a second", [15, 18, 22, 26, 29.9], p => p.Rate), ("misread pictures in 1000", [0.5, 1, 2, 3], p => p.Misread * 1000), ("lost pictures in 1000", [1, 2, 4, 8], p => p.Lost * 1000),
        ("touching fingers measure", [0.06, 0.1, 0.14, 0.18, 0.22, 0.26], p => p.Touch), ("resting fingers measure", [0.3, 0.36, 0.42, 0.5, 0.6, 0.75, 0.9], p => p.Rest), ("room between resting and touching", [0.1, 0.15, 0.2, 0.3, 0.45, 0.6], p => p.Rest - p.Touch),
        ("seconds to close the fingers", [0.08, 0.11, 0.15, 0.2, 0.3], p => p.Close), ("seconds to open them", [0.08, 0.11, 0.15, 0.19], p => p.Open), ("often parts them only a little", [0.05, 0.2, 0.4], p => p.Shy), ("often holds for long", [0.05, 0.2, 0.35], p => p.Long),
        ("other fingers curl along", [0.02, 0.04, 0.06, 0.08, 0.1], p => p.Curl), ("fingers bent while steering", [0.1, 0.2, 0.3, 0.4], p => p.Bent), ("the pinch pushes the hand", [0.01, 0.02, 0.035, 0.05], p => p.Push), ("shaking hand, share of a hand", [0.002, 0.003, 0.0045, 0.006], p => p.Tremor), ("seconds of rest before a click", [0.05, 0.1, 0.2, 0.3], p => p.Dwell),
    ];

    private sealed class Tally
    {
        public readonly Dictionary<(Did, string), (long N, double Cost, string At)> Kinds = new(); public readonly long[][] By = Conditions.Select(c => new long[(c.Edges.Length + 1) * 6]).ToArray(); public long N, Pictures; public readonly long[] Did = new long[Enum.GetValues<Did>().Length];
        public void Take(Person who, List<Outcome> done, int person)
        {
            Span<long> k = stackalloc long[6]; k.Clear();
            foreach (var o in done) { Did[(int)o.Did]++; N++; var kind = Map.Kind(o); k[kind]++; if (o.Did is < global::Did.Relax or global::Did.Steer) k[4]++; else k[5]++; if (kind > 0) { var key = (o.Did, o.Result); var was = Kinds.GetValueOrDefault(key); Kinds[key] = (was.N + 1, was.Cost + o.Cost, was.N < 3 ? was.At + $" {person}:{o.At}" : was.At); } }
            for (var c = 0; c < Conditions.Length; c++) { var v = Conditions[c].Of(who); var b = 0; while (b < Conditions[c].Edges.Length && v >= Conditions[c].Edges[b]) b++; for (var i = 0; i < 6; i++) By[c][b * 6 + i] += k[i]; }
        }
        public void Add(Tally o)
        {
            N += o.N; Pictures += o.Pictures; for (var i = 0; i < Did.Length; i++) Did[i] += o.Did[i]; for (var c = 0; c < By.Length; c++) for (var i = 0; i < By[c].Length; i++) By[c][i] += o.By[c][i];
            foreach (var (k, v) in o.Kinds) { var was = Kinds.GetValueOrDefault(k); Kinds[k] = (was.N + v.N, was.Cost + v.Cost, was.N < 3 ? was.At + v.At : was.At); }
        }
    }

    /// <summary>Runs until so many things are done. Writes what it has every half minute, so it can be read, or stopped, at any time.</summary>
    public static void Run(long things, int each, long first, Func<int, Sim> make, ParallelOptions par, string file, string note)
    {
        var all = new Tally(); var clock = Stopwatch.StartNew(); var saved = 0.0; var at = first; var Many = (int)Math.Clamp(things / each / 4, 1000, 20_000);
        while (all.N < things)
        {
            var from = at; at += Many;
            Parallel.For(0, Many, par, () => new Tally(), (i, _, mine) => { var s = make((int)(from + i)); mine.Take(s.Who, s.Run(each), (int)(from + i)); mine.Pictures += s.Pictures; return mine; }, mine => { lock (all) all.Add(mine); });
            if (clock.Elapsed.TotalSeconds - saved < 30 && all.N < things) continue; saved = clock.Elapsed.TotalSeconds;
            File.WriteAllText(file + ".part", JsonSerializer.Serialize(new
            {
                note, things = all.N, pictures = all.Pictures, people = at - first, seconds = Math.Round(clock.Elapsed.TotalSeconds), did = Enum.GetValues<Did>().ToDictionary(d => d.ToString(), d => all.Did[(int)d]),
                failures = all.Kinds.OrderByDescending(k => k.Value.Cost).Select(k => new { did = k.Key.Item1.ToString(), what = k.Key.Item2, kind = Kind(new(k.Key.Item1, k.Key.Item2, 0, 0, [], 0)), n = k.Value.N, cost = Math.Round(k.Value.Cost), at = string.Join(' ', k.Value.At.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(3)) }),
                conditions = Conditions.Select((c, i) => new { name = c.Name, edges = c.Edges, counts = Enumerable.Range(0, c.Edges.Length + 1).Select(b => all.By[i][(b * 6)..(b * 6 + 6)]) }),
            }));
            File.Move(file + ".part", file, true); Console.WriteLine($"{clock.Elapsed.TotalMinutes,6:0.0} min  {all.N:#,0} things, {all.N / clock.Elapsed.TotalSeconds:#,0} a second, right {100.0 * (all.N - all.Kinds.Values.Sum(v => v.N)) / all.N:0.000}%, {all.Kinds.Count} kinds of failure");
        }
        Console.WriteLine("DONE");
    }
}
