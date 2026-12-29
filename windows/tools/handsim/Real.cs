using System.Globalization;
using Coflow.Core;

/// <summary>What the owner's recorder kept (HandRecord), read back: real hands instead of simulated ones.</summary>
static class Real
{
    public readonly record struct Shot(double Time, double Late, int Flags, PointD At, HandPlace Place, double Width, double Height, double Sure, PointD[]? Points);
    public readonly record struct Deed(double Time, string Kind, PointD At, int Wheel, HandPlace Place);
    public sealed record Take(string Name, string Head, List<Shot> Shots, List<Deed> Deeds, List<(double Time, string How)> Owner);

    public static List<Take> Load(string folder) => Directory.GetFiles(folder, "hand-*.csv.gz").Order().Select(One).Where(t => t.Shots.Count > 0).ToList();

    private static Take One(string file)
    {
        var c = CultureInfo.InvariantCulture; var t = new Take(Path.GetFileName(file), "", [], [], []); double D(string s) => double.Parse(s, c);
        foreach (var line in HandRecord.Read(file))
        {
            var q = line.Split(',');
            if (line[0] == '#') t = t with { Head = line };
            else if (q[0] == "n") t.Shots.Add(new(D(q[1]), 0, 0, default, 0, 0, 0, 0, null));
            else if (q[0] == "p" && q.Length >= 52) t.Shots.Add(new(D(q[1]), D(q[2]), int.Parse(q[3]), new(D(q[4]), D(q[5])), (HandPlace)int.Parse(q[6]), D(q[7]), D(q[8]), D(q[9]), Enumerable.Range(0, 21).Select(i => new PointD(D(q[10 + 2 * i]), D(q[11 + 2 * i]))).ToArray()));
            else if (q[0] == "a" && q.Length >= 7) t.Deeds.Add(new(D(q[1]), q[2], new(D(q[3]), D(q[4])), int.Parse(q[5]), (HandPlace)int.Parse(q[6])));
            else if (q[0] == "o") t.Owner.Add((D(q[1]), q[2]));
        }
        return t;
    }

    /// <summary>The recorded movements through the click rules as they are now, next to what really happened then.</summary>
    public static void Replay(string folder, HandTuning tuning)
    {
        foreach (var t in Load(folder))
        {
            var zero = t.Shots[0].Time; var real = t.Deeds.Where(d => d.Kind == "LeftDown").Select(d => d.Time).ToList(); Console.WriteLine($"{t.Name}: {t.Shots.Count(s => s.Points is not null) / 1800.0:0.0} min with a hand; clicked then: {real.Count}");
            foreach (var (name, cut) in new (string, Func<Shot, bool>)[] { ("as recorded", s => (s.Flags & 4) != 0), ("nothing cut off", s => HandWatch.Cut(s.Points!, s.Width, s.Height)) })
            {
                var desk = new RectD(0, 0, 1920, 1080); var p = new HandPointer(desk, tuning); var place = HandPlace.Unknown; p.Place = _ => place; var clicks = new List<double>(); var menus = new List<double>(); var pressed = 0; var steered = 0; var owner = 0;
                foreach (var s in t.Shots)
                {
                    while (owner < t.Owner.Count && t.Owner[owner].Time <= s.Time) p.Yield(t.Owner[owner++].Time, 0.8);
                    place = s.Place; p.Cut = s.Points is not null && cut(s); p.CutMiddle = s.Points is not null && HandWatch.Cut(s.Points, s.Width, s.Height, 12); foreach (var a in p.Step(new HandFrame(s.Time, s.Points), s.At)) { if (a.Kind == HandActKind.LeftDown) clicks.Add(s.Time); if (a.Kind == HandActKind.Pressed) pressed++; if (a.Kind == HandActKind.RightClick) menus.Add(s.Time); }
                    if (p.Armed) steered++;
                }
                var same = clicks.Count(c => real.Any(r => Math.Abs(r - c) < 0.2)); var gone = real.Where(r => !clicks.Any(c => Math.Abs(r - c) < 0.2)).ToList(); var extra = clicks.Where(c => !real.Any(r => Math.Abs(r - c) < 0.2)).ToList();
                Console.WriteLine($"   {name,-16} {clicks.Count} clicks, {same} at the same moments; hand has the pointer {100.0 * steered / t.Shots.Count:0}%\n      gone: {string.Join(" ", gone.Select(g => $"{g - zero:0.0}"))}\n      new:  {string.Join(" ", extra.Select(g => $"{g - zero:0.0}"))}\n      right-clicks: {string.Join(" ", menus.Select(g => $"{g - zero:0.0}"))}");
            }
        }
    }

    /// <summary>The last recording from a moment on, picture by picture: the gap, and why a near pinch does not count.</summary>
    public static void Why(string folder, HandTuning tuning, double from, double seconds, int every)
    {
        var t = Load(folder)[^1]; var p = new HandPointer(new(0, 0, 1920, 1080), tuning); var place = HandPlace.Unknown; p.Place = _ => place; var owner = 0; var zero = t.Shots[0].Time; var n = 0; double D(PointD a, PointD b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        foreach (var s in t.Shots)
        {
            while (owner < t.Owner.Count && t.Owner[owner].Time <= s.Time) p.Yield(t.Owner[owner++].Time, 0.8);
            place = s.Place; p.Cut = s.Points is not null && HandWatch.Cut(s.Points, s.Width, s.Height); p.CutMiddle = s.Points is not null && HandWatch.Cut(s.Points, s.Width, s.Height, 12); var acts = p.Step(new HandFrame(s.Time, s.Points), s.At); var at = s.Time - zero; if (at < from || at > from + seconds || s.Points is not { } q) continue;
            var did = string.Join(",", acts.Where(a => a.Kind != HandActKind.Move).Select(a => a.Kind)); if (n++ % every != 0 && did == "") continue; var size = Math.Max(D(q[0], q[9]), tuning.PalmWide * D(q[5], q[17])); double L(int a, int b) => D(q[0], q[a]) / D(q[0], q[b]);
            Console.WriteLine($"{at,7:0.00} gap {D(q[4], q[8]) / size:0.00} {new string('#', (int)Math.Min(24, 24 * D(q[4], q[8]) / size)),-24} straight: index {L(8, 6):0.00} middle {L(12, 10):0.00} ring {L(16, 14):0.00} little {L(20, 18):0.00}  {(p.Armed ? "pointer" : "-      ")} {(p.Cut ? "CUT " : "")}{place,-7} {p.Why,-13} {did}");
        }
    }

    /// <summary>What the small view in the corner would have said, how long, and how often it changed.</summary>
    public static void Watch(string folder)
    {
        foreach (var t in Load(folder))
        {
            var w = new HandWatch(); var said = new Dictionary<string, double>(); var loud = 0.0; var changes = 0; var last = ""; var before = t.Shots[0].Time; var all = 0.0; double wide = 1920, high = 1080; var shortest = new List<double>(); var since = before;
            foreach (var s in t.Shots)
            {
                if (s.Points is not null) (wide, high) = (s.Width, s.Height); w.Step(s.Time, s.Points, wide, high, (s.Flags & 3) != 0); var now = HandWatch.Say(w.Sight, w.Side); var dt = Math.Min(0.2, s.Time - before); before = s.Time; all += dt;
                said[now] = said.GetValueOrDefault(now) + dt; if (w.Matters) loud += dt; if (now != last) { if (last != "") shortest.Add(s.Time - since); since = s.Time; changes++; last = now; }
            }
            Console.WriteLine($"{t.Name}: {all / 60:0.0} min with a hand. {60 * changes / all:0.0} changes a minute, half of the messages stay longer than {(shortest.Count == 0 ? 0 : shortest.Order().ElementAt(shortest.Count / 2)):0.0} s, {shortest.Count(x => x < 0.4)} of {shortest.Count} shorter than 0.4 s. A warning is shown {100 * loud / all:0}% of the time");
            foreach (var (k, v) in said.OrderByDescending(x => x.Value)) Console.WriteLine($"   {k,-32} {v,6:0.0} s  {100 * v / all,3:0}%");
        }
    }
}
