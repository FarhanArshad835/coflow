using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using OsmoDive.App;
using OsmoDive.Core;

namespace OsmoDive.WindowsCheck;

/// <summary>
/// Plays programs the AI wrote against copies of two games without a screen, through the real engine: pictures, keys and drags all go
/// the usual way. A folder holds files snake*.js and blocks*.js. So the quality of play can be compared without using the PC.
/// </summary>
internal static class GamesCheck
{
    private const int W = 1920, H = 1032, VW = 1280, VH = 688;

    private abstract class Game
    {
        protected readonly object gate = new();
        public abstract void Paint(Graphics g);
        public abstract string? Do(Step s);
        public virtual IReadOnlyList<(string, double, double, double, double)> Texts() => [];
        public int Score, Games = 1, Refused; public double At = -1; public readonly Stopwatch Clock = Stopwatch.StartNew();
        public Bitmap Copy(Rectangle part)
        {
            var b = new Bitmap(part.Width, part.Height, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(b); g.TranslateTransform(-part.X, -part.Y); lock (gate) Paint(g); return b;
        }
        protected void Reached(int goal) { if (At < 0 && Score >= goal) At = Clock.Elapsed.TotalSeconds; }
    }

    private sealed class Snake : Game
    {
        private readonly Random rnd; private readonly List<(int X, int Y)> body = [(8, 10), (7, 10), (6, 10)]; private (int X, int Y) d = (1, 0), food; private readonly Queue<(int X, int Y)> next = new(); private bool on; private readonly Timer timer;
        private const int L = 681, T = 209, Z = 28;
        public bool Dead;
        public Snake(int seed) { rnd = new(seed); Food(); timer = new(_ => { lock (gate) Tick(); }, null, 120, 120); }
        public void End() => timer.Dispose();
        private void Food() { do food = (rnd.Next(20), rnd.Next(20)); while (body.Contains(food)); }
        private void Tick()
        {
            if (!on || Dead) return;
            if (next.TryDequeue(out var n)) d = n;
            var h = (X: body[0].X + d.X, Y: body[0].Y + d.Y); var eat = h == food;
            if (h.X < 0 || h.Y < 0 || h.X > 19 || h.Y > 19 || body.Take(eat ? body.Count : body.Count - 1).Contains(h)) { Dead = true; return; }
            body.Insert(0, h); if (eat) { Score += 10; Reached(300); Food(); } else body.RemoveAt(body.Count - 1);
        }
        public override string? Do(Step s)
        {
            if (s is not Step.Key { Keys: [var k] }) return "did it";
            (int X, int Y) v = k switch { "up" => (0, -1), "down" => (0, 1), "left" => (-1, 0), _ => (1, 0) };
            lock (gate) { if (!on) { if (v.X == -1) return "did it"; on = true; } var last = next.Count > 0 ? next.Last() : d; if (last.X * v.X + last.Y * v.Y == 0 && next.Count < 2) next.Enqueue(v); }
            return "did it";
        }
        public override void Paint(Graphics g)
        {
            g.Clear(Color.FromArgb(29, 36, 48)); using var edge = new SolidBrush(Color.FromArgb(85, 98, 122)); using var ground = new SolidBrush(Color.FromArgb(17, 24, 32));
            g.FillRectangle(edge, L - 4, T - 4, 568, 568); g.FillRectangle(ground, L, T, 560, 560);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; using var red = new SolidBrush(Color.FromArgb(231, 76, 60)); g.FillEllipse(red, L + food.X * Z + 3, T + food.Y * Z + 3, 22, 22); g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
            using var green = new SolidBrush(Color.FromArgb(46, 204, 113)); using var yellow = new SolidBrush(Color.FromArgb(241, 196, 15));
            for (int i = body.Count - 1; i >= 0; i--) g.FillRectangle(i > 0 ? green : yellow, L + body[i].X * Z + 1, T + body[i].Y * Z + 1, 26, 26);
        }
        public override IReadOnlyList<(string, double, double, double, double)> Texts() { lock (gate) return [("Snake", 640, 98, 50, 20), ("Score", 613, 526, 30, 14), (Score.ToString(), 635, 526, 8, 14), ("Best", 659, 526, 24, 14), (Score.ToString(), 677, 526, 8, 14)]; }
    }

    private sealed class Blocks : Game
    {
        private const int OX = 4, OY = 114, S = 48, X = 380 + OX, Y = 90 + OY, K = 29;
        private static readonly List<(int A, int B)[]> Shapes = Make();
        private readonly Random rnd; private int[,] g0 = new int[10, 10]; private List<((int A, int B)[] S, int X, int Y)> tray = [];
        public bool Over;
        public Blocks(int seed) { rnd = new(seed); Deal(); }
        private static List<(int, int)[]> Make()
        {
            static (int, int)[] Line(int n, bool v) => Enumerable.Range(0, n).Select(i => v ? (0, i) : (i, 0)).ToArray();
            static (int, int)[] L(int n, int f) => Enumerable.Range(0, n).Select(i => (0, i)).Concat(Enumerable.Range(1, n - 1).Select(i => (i, n - 1))).Select(p => ((f & 1) != 0 ? n - 1 - p.Item1 : p.Item1, (f & 2) != 0 ? n - 1 - p.Item2 : p.Item2)).ToArray();
            var l = new List<(int, int)[]> { Line(1, false), Line(2, false), Line(2, true), Line(3, false), Line(3, true), Line(4, false), Line(4, true), Line(5, false), Line(5, true), new[] { (0, 0), (1, 0), (0, 1), (1, 1) }, Enumerable.Range(0, 9).Select(i => (i / 3, i % 3)).ToArray() };
            for (int f = 0; f < 4; f++) { l.Add(L(2, f)); l.Add(L(3, f)); }
            l.Add(L(4, 0)); l.Add(L(4, 1)); return l;
        }
        private void Deal() => tray = Enumerable.Range(0, 3).Select(i => (Shapes[rnd.Next(Shapes.Count)], X + 80 + i * 160, Y + 10 * S + 75)).ToList();
        private bool Fits((int A, int B)[] s, int a, int b) => s.All(p => a + p.A is >= 0 and < 10 && b + p.B is >= 0 and < 10 && g0[b + p.B, a + p.A] == 0);
        public override string? Do(Step s)
        {
            if (s is not Step.Drag d) return "did it";
            var (f, t) = (d.Places[0], d.Places[^1]); double sx = f.X * 1.5, sy = f.Y * 1.5, tx = t.X * 1.5, ty = t.Y * 1.5;
            lock (gate)
            {
                var i = tray.FindIndex(p => Math.Abs(sx - p.X) < 70 && Math.Abs(sy - p.Y) < 62); if (i < 0 || Over) { Refused++; return "tried, but nothing was carried"; }
                var c = tray[i]; int w = c.S.Max(p => p.A) + 1, h = c.S.Max(p => p.B) + 1, a = (int)Math.Round((tx - X) / S - w / 2.0), b = (int)Math.Round((ty - Y) / S - h / 2.0);
                if (!Fits(c.S, a, b)) { Refused++; return "dragged, but it went back"; }
                foreach (var p in c.S) g0[b + p.B, a + p.A] = 1; Score += c.S.Length; tray.RemoveAt(i);
                var R = Enumerable.Range(0, 10).Where(r => Enumerable.Range(0, 10).All(q => g0[r, q] == 1)).ToList(); var C = Enumerable.Range(0, 10).Where(q => Enumerable.Range(0, 10).All(r => g0[r, q] == 1)).ToList();
                foreach (var r in R) for (int q = 0; q < 10; q++) g0[r, q] = 0; foreach (var q in C) for (int r = 0; r < 10; r++) g0[r, q] = 0;
                Score += 10 * (R.Count + C.Count); Games++; if (tray.Count == 0) Deal(); Reached(1000);
                if (!tray.Any(p => Enumerable.Range(0, 100).Any(q => Fits(p.S, q % 10, q / 10)))) Over = true;
                return "dragged";
            }
        }
        private static void Tile(Graphics g, float a, float b, int k) { using var o = new SolidBrush(Color.FromArgb(236, 207, 148)); using var i = new SolidBrush(Color.FromArgb(247, 227, 180)); g.FillRectangle(o, a + 1, b + 1, k - 4, k - 4); g.FillRectangle(i, a + 3, b + 3, k - 9, k - 9); }
        public override void Paint(Graphics g)
        {
            void Box(int r, int gr, int b, float x, float y, float w, float h) { using var q = new SolidBrush(Color.FromArgb(r, gr, b)); g.FillRectangle(q, x, y, w, h); }
            g.Clear(Color.FromArgb(18, 22, 42)); Box(42, 42, 42, OX, OY, 1240, 860); Box(169, 116, 74, X - 40, OY, 560, 860);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias; using var f = new Font("Arial", 50, FontStyle.Bold, GraphicsUnit.Pixel); using var mid = new StringFormat { Alignment = StringAlignment.Center };
            g.DrawString(Score.ToString(), f, Brushes.White, X + 240, OY + 14, mid);
            Box(74, 32, 16, X - 8, Y - 8, 494, 494); for (int r = 0; r < 10; r++) for (int i = 0; i < 10; i++) { Box(107, 47, 22, X + i * S + 1, Y + r * S + 1, S - 3, S - 3); if (g0[r, i] == 1) Tile(g, X + i * S, Y + r * S, S); }
            Box(84, 38, 20, X - 8, Y + 492, 494, 130);
            foreach (var (s, px, py) in tray) { int w = s.Max(p => p.A) + 1, h = s.Max(p => p.B) + 1; foreach (var (a, b) in s) Tile(g, px + (a - w / 2f) * K, py + (b - h / 2f) * K, K); }
            if (Over) Box(0, 0, 0, X - 40, OY + 220, 560, 260);
        }
    }

    public static async Task<int> Run(string folder)
    {
        var lines = new ConcurrentBag<string>();
        var all = Directory.GetFiles(folder, "*.js").OrderBy(f => f).ToList(); var seeds = int.Parse(Environment.GetEnvironmentVariable("OSMO_SEEDS") ?? "1");
        await Parallel.ForEachAsync(all.SelectMany(f => Enumerable.Range(1, seeds).Select(s => (f, s))), new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (one, _) =>
        {
            await Task.Yield(); var (file, seed) = one; Game game = Path.GetFileName(file).StartsWith("snake", StringComparison.Ordinal) ? new Snake(seed * 7) : new Blocks(seed * 7);
            using var full = game.Copy(new(0, 0, W, H)); using var small = new Bitmap(VW, VH, PixelFormat.Format24bppRgb); using (var g = Graphics.FromImage(small)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality; g.DrawImage(full, new Rectangle(0, 0, VW, VH)); }
            var d = small.LockBits(new(0, 0, VW, VH), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb); var raw = new byte[d.Stride * VH]; System.Runtime.InteropServices.Marshal.Copy(d.Scan0, raw, 0, raw.Length); small.UnlockBits(d);
            var said = Runner.Boards(raw, d.Stride, VW, VH); if (seed == 1 && file == all.First(a => Path.GetFileName(a)[0] == Path.GetFileName(file)[0])) lines.Add("  " + said);
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(80)); Runner.Result? r = null; string end; game.Clock.Restart();
            try { r = Runner.Run(File.ReadAllText(file), new Hands { Width = VW, Height = VH, Full = new Size(W, H), Token = stop.Token, Board = Runner.First(said), Copy = game.Copy, Do = game.Do, Texts = game.Texts, Controls = () => [] }, null); end = r.Text; }
            catch (OperationCanceledException) { end = "cut off after 80 s"; }
            (game as Snake)?.End();
            lines.Add($"{Path.GetFileNameWithoutExtension(file),-14} seed {seed} score {game.Score,5} goal at {(game.At < 0 ? "never" : game.At.ToString("0.0") + " s"),8} ended {game.Clock.Elapsed.TotalSeconds,5:0.0} s refused {game.Refused}{(game is Snake { Dead: true } or Blocks { Over: true } ? " LOST" : "")} | {end[..Math.Min(150, end.Length)]}");
        });
        foreach (var l in lines.OrderBy(l => l)) Console.WriteLine(l);
        return 0;
    }
}
