using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Coflow.App;
using Coflow.Core;

namespace Coflow.WindowsCheck;

/// <summary>
/// Plays films of a simulated hand, whose true joints are known, through the app's own hand finder and click rules.
/// Says for each movement how far the found points are off, how steady the pointer is, and what got clicked. Touches no mouse.
/// </summary>
internal static class HandFilms
{
    private sealed record Film(string name, string light, int fps, Dictionary<string, int> want, int[] sizes, double[][] truth, JsonElement? info = null, JsonElement? cm = null, string? how = null);

    public static int Run(string folder, string outFile)
    {
        var files = Directory.GetFiles(folder, "*.bin").Order().ToArray(); var results = new System.Collections.Concurrent.ConcurrentBag<object>();
        // The finder keeps its place from picture to picture, so each film gets one of its own.
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount - 3) }, f => { try { results.Add(One(f)); } catch (Exception e) { Console.WriteLine($"{Path.GetFileName(f)}: {e.Message}"); } });
        File.WriteAllText(outFile, JsonSerializer.Serialize(results)); Console.WriteLine($"{results.Count} films"); return 0;
    }

    /// <summary>The finger positions of an earlier run through the click rules again, with other values for what a touch measures. No pictures, so it takes seconds.</summary>
    public static int Replay(string file)
    {
        using var all = JsonDocument.Parse(File.ReadAllText(file));
        foreach (var touch in new[] { 0.21, 0.24, 0.27, 0.30, 0.33, 0.36 })
        {
            int want = 0, got = 0, extra = 0, wantDrag = 0, drags = 0, falls = 0, wantRight = 0, rights = 0; var bad = new List<string>();
            foreach (var film in all.RootElement.EnumerateArray())
            {
                var name = film.GetProperty("name").GetString()!; var h = new HandPointer(new(0, 0, 1920, 1080)) { LeftTouch = touch }; PointD c = new(960, 540); int i = 0, clicks = 0, drag = 0, right = 0; double down = 0;
                foreach (var f in film.GetProperty("found").EnumerateArray())
                {
                    PointD[]? q = f.ValueKind == JsonValueKind.Null ? null : Enumerable.Range(0, 21).Select(k => new PointD(f[k * 2].GetDouble(), f[k * 2 + 1].GetDouble())).ToArray(); var t = i++ / 30.0;
                    foreach (var e in h.Step(new HandFrame(t, q), c)) { c = e.At; if (e.Kind == HandActKind.LeftDown) down = t; else if (e.Kind == HandActKind.LeftUp) { if (t - down > 0.15) drag++; else clicks++; } else if (e.Kind == HandActKind.RightClick) right++; }
                }
                int W(string k) => film.GetProperty("want").TryGetProperty(k, out var v) ? v.GetInt32() : 0;
                want += W("click"); got += Math.Min(clicks, W("click")); extra += Math.Max(0, clicks - W("click")); wantDrag += W("drag"); drags += Math.Min(drag, W("drag")); falls += Math.Max(0, drag - W("drag")); wantRight += W("right"); rights += Math.Min(right, W("right")); falls += Math.Max(0, right - W("right"));
                if (clicks != W("click") || drag != W("drag") || right != W("right")) bad.Add($"{name[5..]} ({film.GetProperty("light").GetString()}) {clicks}/{W("click")}" + (drag + W("drag") > 0 ? $" drag {drag}/{W("drag")}" : "") + (right + W("right") > 0 ? $" right {right}/{W("right")}" : ""));
            }
            Console.WriteLine($"touch {touch:0.00}: clicks {got} of {want}, unwanted clicks {extra}, drags {drags} of {wantDrag}, right clicks {rights} of {wantRight}, other unwanted {falls}\n    " + string.Join("; ", bad));
        }
        return 0;
    }

    /// <summary>The owner's own movements, saved by the practice window as points, through the click rules again: what came of every pinch that was heard.</summary>
    public static int Live(string file, (double Hold, double Drift)[] tries)
    {
        var rows = File.ReadLines(file).Select(l => l.Split(',').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray()).ToArray();
        foreach (var (hold, drift) in tries)
        {
            var h = new HandPointer(new(0, 0, 1920, 1080)) { LeftTouch = 0.30, LongPress = hold, Drift = drift }; PointD c = new(rows[0][47], rows[0][48]), at = default; int heard = 0, clicks = 0, drags = 0, right = 0; double down = 0, pressed = 0; var how = new List<string>(); bool open = false;
            foreach (var r in rows)
            {
                // A new target: the pointer starts where it really was, so an early difference does not spoil the rest.
                if (!h.Holding && !h.Maybe) c = new(r[47], r[48]);
                foreach (var e in h.Step(new HandFrame(r[0], Enumerable.Range(0, 21).Select(k => new PointD(r[4 + k * 2], r[5 + k * 2])).ToArray()), c))
                {
                    c = e.At; var t = r[0] - rows[0][0];
                    if (e.Kind == HandActKind.Pressed) { if (open) how.Add($"{pressed:0.0}s nothing"); heard++; pressed = t; open = true; }
                    else if (e.Kind == HandActKind.LeftDown) { down = t; at = e.At; }
                    else if (e.Kind == HandActKind.LeftUp) { open = false; var far = Math.Sqrt(Math.Pow(e.At.X - at.X, 2) + Math.Pow(e.At.Y - at.Y, 2)); if (t - down < 0.001) clicks++; else { drags++; how.Add($"{pressed:0.0}s carried {far:0} px in {t - down:0.0} s"); } }
                    else if (e.Kind == HandActKind.RightClick) { right++; open = false; how.Add($"{pressed:0.0}s right-click"); }
                }
            }
            if (open) how.Add($"{pressed:0.0}s nothing");
            Console.WriteLine($"right-click after {hold:0.0} s, drift {drift:0.00}: heard {heard}, clicks {clicks}, drags {drags}, right-clicks {right}, nothing {heard - clicks - drags - right}\n    " + string.Join("; ", how));
        }
        return 0;
    }

    /// <summary>Thousands of random movements, already as finger points, through the click rules. Settings are "touch" values, with a third digit for what lies under the pointer: 0 old rule, 1 unknown, 2 a button, 3 nothing; 5 to 8 the same with the network; one line of numbers for each movement and setting.</summary>
    private static string? network;
    public static int Many(string file, string outFile, double[] touches)
    {
        var all = File.ReadAllBytes(file); var n = BitConverter.ToInt32(all, 0); using var heads = JsonDocument.Parse(all.AsMemory(4, n)); var list = heads.RootElement.EnumerateArray().ToArray(); var start = 4 + n; var rows = new string[list.Length * touches.Length];
        Parallel.For(0, list.Length, i =>
        {
            int count = list[i].GetProperty("n").GetInt32(), at = start + list[i].GetProperty("at").GetInt32() * 4; var begin = list[i].GetProperty("start").GetDouble();
            for (var s = 0; s < touches.Length; s++)
            {
                var h = new HandPointer(new(0, 0, 1920, 1080)) { LeftTouch = Math.Floor(touches[s] * 100 + 0.01) / 100 , Drift = double.TryParse(Environment.GetEnvironmentVariable("DRIFT"), System.Globalization.CultureInfo.InvariantCulture, out var dr) ? dr : 0.25, LongPress = double.TryParse(Environment.GetEnvironmentVariable("LONG"), System.Globalization.CultureInfo.InvariantCulture, out var lo) ? lo : 2.0}; var where = (int)Math.Round(touches[s] * 1000) % 10; if (where >= 5) { where -= 5; h.Sense = new HandSense(network ??= File.ReadAllText(Path.Combine(Path.GetDirectoryName(file)!, "sense.json"))); } h.Place = where == 0 ? null : _ => (HandPlace)(where - 1); PointD c = new(960, 540), aim = c; int clicks = 0, drags = 0, rights = 0, calls = 0, wheels = 0, armed = 0; double down = -1, off = -1, first = -1, dragged = 0; PointD from = c;
                for (var k = 0; k < count; k++)
                {
                    float F(int j) => BitConverter.ToSingle(all, at + (k * 43 + j) * 4); var lost = F(0) < 0; var t = k / list[i].GetProperty("fps").GetDouble();
                    PointD[]? p = lost ? null : Enumerable.Range(0, 21).Select(j => new PointD(F(1 + j * 2), F(2 + j * 2))).ToArray(); if (t < begin) aim = c;
                    foreach (var e in h.Step(new HandFrame(t, p), c))
                    {
                        c = e.At;
                        if (e.Kind == HandActKind.LeftDown) { down = t; from = e.At; if (off < 0) { off = Math.Sqrt(Math.Pow(e.At.X - aim.X, 2) + Math.Pow(e.At.Y - aim.Y, 2)); first = t; } }
                        else if (e.Kind == HandActKind.LeftUp) { if (t - down > 0.15) { drags++; dragged = Math.Max(dragged, t - down); } else clicks++; }
                        else if (e.Kind == HandActKind.RightClick) rights++; else if (e.Kind == HandActKind.Call) calls++; else if (e.Kind == HandActKind.Wheel) wheels++;
                    }
                    if (h.Armed) armed++;
                }
                rows[i * touches.Length + s] = FormattableString.Invariant($"{i},{touches[s]},{clicks},{drags},{rights},{calls},{wheels},{off:0.0},{first:0.00},{dragged:0.00},{armed / (double)count:0.00}");
            }
        });
        File.WriteAllLines(outFile, rows); Console.WriteLine($"{list.Length} movements, {touches.Length} settings"); return 0;
    }

    /// <summary>
    /// Many sets of limits at once over simulated movements (bin files) and the owner's own recordings (csv: time, points from column "first").
    /// job.json: sets (name to value), sims ([file, every nth, offset]), reals ([file, first column]). Simulated: one row of numbers per set and
    /// movement as floats. Real: every act with its time.
    /// </summary>
    public static int Tune(string jobFile, string outFile)
    {
        using var job = JsonDocument.Parse(File.ReadAllText(jobFile)); var root = job.RootElement; var sets = root.GetProperty("sets").EnumerateArray().ToArray(); var kinds = typeof(HandTuning).GetProperties().ToDictionary(x => x.Name);
        HandTuning Make(int s) { var t = new HandTuning { LeftTouch = 0.30 }; foreach (var v in sets[s].EnumerateObject()) kinds[v.Name].SetValue(t, v.Value.GetDouble()); return t; }
        var tunings = Enumerable.Range(0, sets.Length).Select(Make).ToArray(); using var w = new BinaryWriter(File.Create(outFile));
        foreach (var sim in root.GetProperty("sims").EnumerateArray())
        {
            var all = File.ReadAllBytes(sim[0].GetString()!); var n = BitConverter.ToInt32(all, 0); using var heads = JsonDocument.Parse(all.AsMemory(4, n)); int every = sim[1].GetInt32(), from = sim[2].GetInt32();
            var list = heads.RootElement.EnumerateArray().Select((x, i) => (x, i)).Where(q => q.i % every == from).ToArray(); var r = new float[sets.Length * list.Length * 7];
            Parallel.For(0, list.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount - 3) }, m =>
            {
                var (h, index) = list[m]; int count = h.GetProperty("n").GetInt32(), at = 4 + n + h.GetProperty("at").GetInt32() * 4; double begin = h.GetProperty("start").GetDouble(), fps = h.GetProperty("fps").GetDouble(); var frames = new PointD[]?[count];
                for (var k = 0; k < count; k++) { float F(int j) => BitConverter.ToSingle(all, at + (k * 43 + j) * 4); if (F(0) >= 0) { var p = new PointD[21]; for (var j = 0; j < 21; j++) p[j] = new(F(1 + j * 2), F(2 + j * 2)); frames[k] = p; } }
                for (var s = 0; s < sets.Length; s++)
                {
                    var o = (s * list.Length + m) * 7; var place = (HandPlace)(index / every % 2); var hp = new HandPointer(new(0, 0, 1920, 1080), tunings[s]) { Place = _ => place }; PointD c = new(960, 540), aim = c, down = c; double pressed = -1; r[o + 5] = r[o + 6] = -1;
                    for (var k = 0; k < count; k++)
                    {
                        var t = k / fps; if (t < begin) aim = c;
                        foreach (var e in hp.Step(new HandFrame(t, frames[k]), c))
                        {
                            c = e.At;
                            if (e.Kind == HandActKind.LeftDown) { pressed = t; down = e.At; if (r[o + 5] < 0) { r[o + 5] = (float)Math.Sqrt(Math.Pow(e.At.X - aim.X, 2) + Math.Pow(e.At.Y - aim.Y, 2)); r[o + 6] = (float)(t - begin); } }
                            // Pressed and let go within a few pixels does what a click does.
                            else if (e.Kind == HandActKind.LeftUp) { if (t - pressed < 0.001 || Math.Abs(e.At.X - down.X) + Math.Abs(e.At.Y - down.Y) <= 6) r[o]++; else r[o + 1]++; }
                            else if (e.Kind == HandActKind.RightClick) r[o + 2]++; else if (e.Kind == HandActKind.Call) r[o + 3]++; else if (e.Kind == HandActKind.Wheel) r[o + 4]++;
                        }
                    }
                }
            });
            w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(r.AsSpan()));
        }
        var reals = root.GetProperty("reals").EnumerateArray().Select(x => (First: x[1].GetInt32(), Rows: File.ReadLines(x[0].GetString()!).Select(l => l.Split(',')).ToArray())).Select(x => x.Rows.Select(c => (T: double.Parse(c[0], System.Globalization.CultureInfo.InvariantCulture), P: Enumerable.Range(0, 21).Select(k => new PointD(double.Parse(c[x.First + k * 2], System.Globalization.CultureInfo.InvariantCulture), double.Parse(c[x.First + 1 + k * 2], System.Globalization.CultureInfo.InvariantCulture))).ToArray(), Dot: x.First == 4 ? Enumerable.Range(47, 5).Select(k => double.Parse(c[k], System.Globalization.CultureInfo.InvariantCulture)).ToArray() : null)).ToArray()).ToArray();
        var acts = new List<object[]>[sets.Length * reals.Length * 2];
        Parallel.For(0, acts.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount - 3) }, q =>
        {
            int s = q / (reals.Length * 2), file = q / 2 % reals.Length; var place = (HandPlace)(q % 2); var hp = new HandPointer(new(0, 0, 1920, 1080), tunings[s]) { Place = _ => place }; PointD c = new(960, 540); var list = acts[q] = new(); var why = ""; var had = false;
            // A practice round: the pointer and the dot are where they really were.
            double[]? dot = null; bool On(PointD a) => dot is { } d && Math.Abs(a.X - d[2]) <= d[4] / 2 + 14 && Math.Abs(a.Y - d[3]) <= d[4] / 2 + 14;
            if (reals[file][0].Dot is not null) { hp.Place = a => On(a) ? HandPlace.Target : HandPlace.Unknown; hp.Help = a => On(a) && Math.Sqrt(Math.Pow(a.X - dot![2], 2) + Math.Pow(a.Y - dot[3], 2)) > dot[4] * 0.45 ? new(dot[2], dot[3]) : null; }
            foreach (var (t, p, d) in reals[file]) { if (!hp.Holding && !hp.Maybe || dot is null) dot = d; if (d is not null && !hp.Holding && !hp.Maybe) c = new(d[0], d[1]); foreach (var e in hp.Step(new HandFrame(t, p), c)) { c = e.At; if (e.Kind != HandActKind.Move) list.Add([Math.Round(t, 3), (int)e.Kind, Math.Round(e.At.X), Math.Round(e.At.Y)]); }
                if (hp.Why != why && hp.Why != "") list.Add([Math.Round(t, 3), 10, hp.Why, 0]); why = hp.Why; if (hp.Armed != had) list.Add([Math.Round(t, 3), 11, had = hp.Armed, 0]); }
        });
        File.WriteAllText(outFile + ".json", JsonSerializer.Serialize(acts)); return 0;
    }

    private static object One(string file)
    {
        var all = File.ReadAllBytes(file); var n = BitConverter.ToInt32(all, 0); var film = JsonSerializer.Deserialize<Film>(Encoding.UTF8.GetString(all, 4, n))!;
        var stills = film.want.ContainsKey("stills"); using var model = new HandModel(); RectD desk = new(0, 0, 1920, 1080); var noise = new Random(5);
        // Two sets of rules: a camera that faces the owner (the palm steers), and the desk's own (the fingertips steer).
        HandPointer Face() => new(desk);
        HandPointer Desk() => new(desk) { OnDesk = true, Fingers = true, Speed = 1.5 };
        HandPointer real = Face(), ideal = Face(), deskReal = Desk(); PointD a = new(960, 540), b = a, c2 = a; var deskActs = new List<object>(); var deskPointer = new List<double[]>(); var deskArmed = new List<bool>(); var at = 4 + n;
        var found = new List<double[]?>(); var acts = new List<object>(); var idealActs = new List<object>(); var pointer = new List<double[]>(); var idealPointer = new List<double[]>(); var ms = new List<double>(); var sure = new List<double>(); var armed = new List<bool>();
        for (var i = 0; i < film.sizes.Length; i++)
        {
            var p = Picture(all, at, film.sizes[i], i / (double)film.fps, noise); at += film.sizes[i];
            var t = HandCamera.Now; if (stills) model.Forget(); var points = model.Find(p); if (stills && points is not null) points = model.Find(p); ms.Add((HandCamera.Now - t) * 1000); sure.Add(Math.Round(model.Sure, 2));
            found.Add(points?.SelectMany(q => new[] { Math.Round(q.X, 1), Math.Round(q.Y, 1) }).ToArray());
            var truth = Enumerable.Range(0, 21).Select(k => new PointD(p.Width - 1 - film.truth[i][k * 2], film.truth[i][k * 2 + 1])).ToArray();
            void Do(HandPointer h, PointD[]? q, ref PointD c, List<object> list, List<double[]> way) { foreach (var e in h.Step(new HandFrame(p.Time, q), c)) { c = e.At; if (e.Kind != HandActKind.Move) list.Add(new { t = Math.Round(p.Time, 2), kind = e.Kind.ToString(), e.Wheel }); } way.Add([Math.Round(c.X, 1), Math.Round(c.Y, 1)]); }
            Do(real, points, ref a, acts, pointer); Do(ideal, truth, ref b, idealActs, idealPointer); armed.Add(real.Armed); Do(deskReal, points, ref c2, deskActs, deskPointer); deskArmed.Add(deskReal.Armed);
        }
        return new { film.name, film.light, film.want, film.fps, film.truth, found, acts, idealActs, pointer, idealPointer, ms, sure, armed, deskActs, deskPointer, deskArmed, film.info, film.cm, film.how };
    }

    private static readonly sbyte[] Grain = MakeGrain();
    private static sbyte[] MakeGrain() { var r = new Random(5); var g = new sbyte[1 << 22]; for (var i = 0; i < g.Length; i++) g[i] = (sbyte)Math.Round((r.NextDouble() + r.NextDouble() - 1) * 7); return g; }

    /// <summary>A picture as a phone sends it: NV12, with a camera's grain.</summary>
    private static CameraPicture Picture(byte[] all, int at, int size, double time, Random noise)
    {
        using var s = new MemoryStream(all, at, size); var image = new FormatConvertedBitmap(BitmapDecoder.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0], PixelFormats.Bgr24, null, 0);
        int w = image.PixelWidth, h = image.PixelHeight; var c = new byte[w * h * 3]; image.CopyPixels(c, w * 3, 0); var d = new byte[w * h * 3 / 2];
        var g = noise.Next(1 << 22); for (var i = 0; i < w * h; i++) d[i] = (byte)Math.Clamp(((66 * c[i * 3 + 2] + 129 * c[i * 3 + 1] + 25 * c[i * 3] + 128) >> 8) + 16 + Grain[(g + i) & ((1 << 22) - 1)], 0, 255);
        for (var y = 0; y < h; y += 2) for (var x = 0; x < w; x += 2) { var i = (y * w + x) * 3; var o = w * h + (y >> 1) * w + x; d[o] = (byte)(((-38 * c[i + 2] - 74 * c[i + 1] + 112 * c[i] + 128) >> 8) + 128); d[o + 1] = (byte)(((112 * c[i + 2] - 94 * c[i + 1] - 18 * c[i] + 128) >> 8) + 128); }
        return new(d, w, h, time);
    }
}
