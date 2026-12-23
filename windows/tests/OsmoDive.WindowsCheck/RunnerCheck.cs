using System.Drawing;
using OsmoDive.App;
using OsmoDive.Core;

namespace OsmoDive.WindowsCheck;

/// <summary>Checks the engine for programs without a screen: what they see, what stops them and what they cannot reach.</summary>
internal static class RunnerCheck
{
    public static int Run()
    {
        var bad = 0;
        void Is(string name, bool ok, string got) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name}{(ok ? "" : ": " + got)}"); if (!ok) bad++; }
        double[]? given = null; IReadOnlyList<(string Text, double X, double Y, double W, double H)> shown = [("12", 10, 10, 8, 8), ("Total", 60, 40, 20, 8)]; var steps = new List<Step>(); int copies = 0, reads = 0;
        // A 200 x 100 view shown to the AI at half its size. A red square moves right by 20 with every copy after the third.
        Runner.Result Go(string code, Func<Step, string?>? act = null)
        {
            steps.Clear(); copies = 0;
            return Runner.Run(code, new Hands
            {
                Width = 100, Height = 50, Full = new Size(200, 100), Token = CancellationToken.None,
                Copy = part =>
                {
                    var b = new Bitmap(part.Width, part.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                    using var g = Graphics.FromImage(b);
                    g.Clear(Color.White); g.FillRectangle(Brushes.Red, 20 + (++copies > 3 ? 20 * (copies - 3) : 0) - part.X, 20 - part.Y, 20, 20);
                    return b;
                },
                Do = s => { steps.Add(s); return act is null ? "did it" : act(s); },
                Texts = () => { reads++; return shown; },
                Board = given, Controls = () => [("Save", "button", null, 5, 5)],
            }, null);
        }
        void Says(string name, string code, string want, Func<Step, string?>? act = null) { var r = Go(code, act); Is(name, r.Text.Contains(want), r.Text); }

        var cold = System.Diagnostics.Stopwatch.StartNew(); Runner.Warm(); var first = cold.ElapsedMilliseconds; cold.Restart(); Runner.Warm(); Console.WriteLine($"PICTURE first program {first} ms, later {cold.ElapsedMilliseconds} ms");
        Says("pixel", "return pixel(15,15).join()+' '+pixel(50,40).join()", "returned 255,0,0 255,255,255");
        Says("blobs", "const b=blobs(0,0,100,50,255,0,0);return b.length+' '+b[0].x+' '+b[0].y+' '+b[0].w", "returned 1 15 15 10");
        Says("changed sees a move", "const a=changed(0,0,100,50,500);return a+' '+blobs(0,0,100,50,255,0,0)[0].x", "returned true 25");
        Says("changed gives up", "return changed(80,40,10,5,40)", "returned false");
        Says("looking at one part keeps the rest", "look(60,30,20,10);return pixel(15,15).join()", "returned 255,0,0");
        Says("a part outside is an error", "look(500,500,10,10)", "outside the picture");
        Says("no door, files, network or .NET", "return [typeof door,typeof globalThis.door,typeof seen,typeof require,typeof fetch,typeof process,typeof host,typeof System,typeof xHost].every(t=>t==='undefined')", "returned true");
        Says("functions give no way to .NET", "return [look,click,controls].every(f=>f.constructor('return typeof door+typeof System')()==='undefinedundefined')", "returned true");
        Says("four refused drags stop it", "for(let i=0;i<50;i++)try{drag(1,1,2,2)}catch(e){}", "4 drags in a row", _ => "moved, but it went back");
        Is("  and not many more were tried", steps.Count == 4 && !steps.Any(s => s is not Step.Drag), steps.Count.ToString());
        Says("too many clicks stop it", "for(let i=0;i<900;i++)click(1,1,'x')", "600 actions");
        Is("  at the limit", steps.Count == Runner.MostActions, steps.Count.ToString());
        Says("arrow keys may be many", "for(let i=0;i<900;i++)key('up');return 'fine'", "returned fine");
        Says("other keys may not", "for(let i=0;i<900;i++)key('enter')", "600 actions");
        Says("a refused step is an error", "click(1,1,'Pay')", "not allowed", _ => throw new Miss("not allowed"));
        Says("texts in a box", "return texts(0,0,30,30).map(t=>t.text).join()", "returned 12");
        reads = 0; Go("for(let i=0;i<50;i++)texts(i,0,9,9);look();texts();click(1,1,'x');texts()"); Is("texts are read once for each view", reads == 3, reads.ToString());
        Says("clicks that show nothing stop it", "look();look();look();for(let i=0;i<300;i++){try{click(1,1,'x');look(60,30,20,10);}catch(e){}}", "changed nothing");
        Says("also when it looks only now and then", "look();look();look();for(let i=0;i<9;i++){for(let k=0;k<20;k++)click(1,1,'x');look(60,30,20,10);}", "the program did 40 actions");
        Says("only waiting stops it", "while(true){try{wait(300);}catch(e){}}", "only waited");
        Says("a still screen ends it", "look();look();look();while(true){look(60,30,20,10);wait(50);}", "nothing moved");
        Says("typing is a normal step", "type('a b ')", "ran to its end"); Is("  with its spaces", steps is [Step.Type { N: null, Text: "a b " }], steps.Count.ToString());
        Says("until gives the answer at once", "return until(()=>{const b=blobs(0,0,100,50,255,0,0)[0];return b.x>40&&b.x},2000)", "returned 45");
        Says("until gives up", "return until(()=>false,100)===null", "returned true");
        Says("board reads and measures", "const b=board(0,0,100,50,10,5);const m=b.xy(1,1);return b.read(p=>p[1]<99?1:0).map(r=>r.join('')).join()+' '+m.x+' '+m.y+' '+b.cell(15,15)", "returned 0000000000,0100000000,0000000000,0000000000,0000000000 15 15 1,1");
        Says("route goes around", "return route([0,0],[2,0],(c,r)=>!(c===1&&r===0),3,2)", "[[0,1],[1,1],[2,1],[2,0]]");
        Says("route finds no way", "return route([0,0],[2,0],(c,r)=>c!==1,3,2)===null", "returned true");
        Says("room counts what can be reached", "return room([0,0],(c,r)=>c!==2,4,2)", "returned 4");
        Says("full finds rows and columns", "return full([[1,1],[1,0]])", "{\"rows\":[0],\"cols\":[0]}");
        Says("rough prefers a tidy board", "return rough([[1,1,0],[1,1,0],[0,0,0]])<rough([[1,0,1],[0,1,0],[0,0,0]])", "returned true");
        Says("put and fits agree", "const g=[[1,0,0],[0,0,0]],l=[[0,0],[1,0],[0,1]];const f=fits(g,l);return JSON.stringify(f)+JSON.stringify(put(g,l,1,0))+put(g,l,0,0)+put(g,l,2,0)+g[0][1]", "[[1,0]][[1,1,1],[0,1,0]]nullnull0");
        Says("clear empties full lines of a copy", "const g=[[1,1],[0,1]],a=clear(g);return JSON.stringify(a)+JSON.stringify(g)", "{\"rows\":[[0,0],[0,0]],\"n\":2}[[1,1],[0,1]]");
        Says("find lists cells", "return JSON.stringify(board(0,0,100,50,10,5).find(p=>p[1]<99))", "[[1,1]]");
        Says("steer takes the short way", "return steer([0,0],[2,0],()=>false,3,3).key", "returned right");
        Says("steer keeps out of a dead end", "const w=['1,1','2,1','3,1','3,0'];return steer([0,0],[2,0],(c,r)=>w.includes(c+','+r),4,4).key", "returned down");
        Says("steer says when it is trapped", "return steer([0,0],[2,2],(c,r)=>c+r===1,3,3)===null", "returned true");
        Says("arrange places all shapes", "const b=board(0,0,30,30,3,3),m=arrange(b,[[0,0,0],[0,0,0],[0,0,0]],[{x:1,y:2,cells:[[0,0],[1,0],[2,0]]},{x:3,y:4,cells:[[0,0]]}]);return m.length+' '+m.every(k=>k.tx>0&&k.ty>0)", "returned 2 true");
        Says("arrange gives nothing when nothing fits", "return arrange(board(0,0,10,10,1,1),[[1]],[{x:1,y:1,cells:[[0,0]]}]).length", "returned 0");
        Says("number reads a box", "return number(0,0,30,30)+1", "returned 13");
        var page = shown; shown = [("Score", 10, 10, 20, 8), ("120", 30, 10, 12, 8), ("Best", 50, 10, 16, 8), ("900", 70, 10, 12, 8), ("Total: 1,240.50", 20, 30, 50, 8), ("Lives", 80, 30, 14, 8), ("3", 80, 40, 6, 8), ("Highscore", 20, 45, 30, 8), ("Level", 60, 45, 10, 8), ("Speed", 75, 45, 10, 8), ("77", 90, 45, 8, 8)];
        Says("number finds its label", "return ['Score','best','Total','Lives','Level','Coins'].map(l=>number(l)).join('|')", "returned 120|900|1240.5|3||"); shown = page;
        Says("run ends with the text", "let n=0;return run(()=>++n===3?'three':undefined)", "returned three");
        Says("run gives up on what never comes", "return run(()=>null)", "was not there");
        // Boards of many kinds, each with a box that is a little off, as an eye reads it.
        void Counts(string name, int cols, int rows, double bx, double by, double bw, double bh, Action<Graphics> paint)
        {
            using var b = new Bitmap(1280, 688, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(b)) { g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; g.Clear(Color.FromArgb(30, 34, 46)); paint(g); }
            CountsIn(name, b, cols, rows, bx, by, bw, bh);
        }
        void CountsIn(string name, Bitmap b, int cols, int rows, double bx, double by, double bw, double bh)
        {
            var d = b.LockBits(new(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            var raw = new byte[d.Stride * b.Height]; System.Runtime.InteropServices.Marshal.Copy(d.Scan0, raw, 0, raw.Length); b.UnlockBits(d);
            var wrong = new List<string>();
            foreach (var (l, t, r, u) in new[] { (0, 0, 0, 0), (-2, -2, 2, 2), (2, 1, -2, -1), (-3, 2, -1, 3), (3, 3, 3, 3) })
            {
                var c = Runner.Grid(raw, d.Stride, b.Width, b.Height, 1, 1, bx + l, by + t, bw - l + r, bh - t + u);
                if (c is not { } k || k.Cols != cols || k.Rows != rows) wrong.Add(c is { } z ? $"{z.Cols}x{z.Rows}" : "none");
            }
            Is("counts " + name, wrong.Count == 0, string.Join(' ', wrong) + $" instead of {cols}x{rows}");
        }
        // Numbers that are only painted, light on dark and dark on light, small and big.
        foreach (var (say, size, back, ink) in new[] { ("0", 38f, Color.FromArgb(169, 116, 74), Color.White), ("7", 38f, Color.FromArgb(169, 116, 74), Color.White), ("48", 38f, Color.FromArgb(169, 116, 74), Color.White), ("1005", 38f, Color.FromArgb(169, 116, 74), Color.White), ("1,240", 14f, Color.White, Color.Black), ("316", 11f, Color.FromArgb(29, 36, 48), Color.White), ("92", 14f, Color.White, Color.DarkRed) })
        {
            using var b = new Bitmap(240, 80, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(b)) { g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias; g.Clear(back); using var f = new Font("Arial", size, FontStyle.Bold); using var i = new SolidBrush(ink); g.DrawString(say, f, i, 60, 10); }
            var d = b.LockBits(new(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format24bppRgb); var raw = new byte[d.Stride * b.Height]; System.Runtime.InteropServices.Marshal.Copy(d.Scan0, raw, 0, raw.Length); b.UnlockBits(d);
            var clock = System.Diagnostics.Stopwatch.StartNew(); var got = Runner.Drawn(raw, d.Stride, new Rectangle(40, 5, 190, 70)); Is($"reads the painted {say} ({size})", got.Replace('O', '0').Trim() == say || say.Length == 1 && got.Trim().Length == 0, $"'{got}' in {clock.ElapsedMilliseconds} ms");
        }
        var rnd = new Random(5);
        Counts("a bare board with few things", 20, 20, 453, 139, 374, 374, g =>
        {
            g.FillRectangle(Brushes.SlateGray, 450, 136, 380, 380); g.FillRectangle(Brushes.Black, 453, 139, 374, 374);
            for (int i = 6; i < 9; i++) g.FillRectangle(Brushes.LimeGreen, 453 + i * 18.7f, 139 + 187, 17.7f, 17.7f);
            g.FillEllipse(Brushes.Red, 454.8f, 139 + 7 * 18.7f + 1.8f, 15, 15);
        });
        Counts("a chess board", 8, 8, 300, 100, 480, 480, g => { for (int i = 0; i < 64; i++) g.FillRectangle(((i + i / 8) & 1) == 0 ? Brushes.Beige : Brushes.SaddleBrown, 300 + i % 8 * 60, 100 + i / 8 * 60, 60, 60); });
        Counts("tiles with gaps", 9, 7, 200, 100, 450, 350, g => { for (int i = 0; i < 63; i++) g.FillRectangle(rnd.Next(3) == 0 ? Brushes.Gold : Brushes.Gray, 205 + i % 9 * 50, 105 + i / 9 * 50, 40, 40); });
        Counts("a table with lines", 5, 12, 200, 100, 700, 360, g => { g.FillRectangle(Brushes.White, 200, 100, 700, 360); using var p = new Pen(Color.Silver); for (int i = 0; i <= 5; i++) g.DrawLine(p, 200 + i * 140, 100, 200 + i * 140, 460); for (int i = 0; i <= 12; i++) g.DrawLine(p, 200, 100 + i * 30, 900, 100 + i * 30); using var f = new Font("Segoe UI", 9); for (int i = 0; i < 60; i++) g.DrawString("Item " + i, f, Brushes.Black, 206 + i % 5 * 140, 106 + i / 5 * 30); });
        Counts("a keypad of wide keys", 3, 4, 500, 200, 270, 200, g => { for (int i = 0; i < 12; i++) { g.FillRectangle(Brushes.DimGray, 504 + i % 3 * 90, 204 + i / 3 * 50, 82, 42); using var f = new Font("Segoe UI", 14); g.DrawString((i + 1).ToString(), f, Brushes.White, 534 + i % 3 * 90, 211 + i / 3 * 50); } });
        Counts("joined pieces on a bare board", 10, 16, 400, 60, 320, 512, g => { g.FillRectangle(Brushes.White, 400, 60, 320, 512); foreach (var (c, r, w, h) in new[] { (0, 15, 4, 1), (6, 14, 2, 2), (3, 2, 1, 3), (9, 9, 1, 1) }) g.FillRectangle(Brushes.Crimson, 400 + c * 32, 60 + r * 32, w * 32, h * 32); });
        Counts("lamps, round", 8, 5, 300, 200, 480, 300, g => { for (int i = 0; i < 40; i++) g.FillEllipse(i % 5 == 0 ? Brushes.Gold : Brushes.Gray, 308 + i % 8 * 60, 208 + i / 8 * 60, 44, 44); });
        if (Environment.GetEnvironmentVariable("OSMO_BOARDS") is { } pics)
            foreach (var line in pics.Split(';')) { var q = line.Split(','); using var b = new Bitmap(q[0]); CountsIn(System.IO.Path.GetFileName(q[0]), b, int.Parse(q[1]), int.Parse(q[2]), double.Parse(q[3]), double.Parse(q[4]), double.Parse(q[5]), double.Parse(q[6])); }
        if (Environment.GetEnvironmentVariable("OSMO_PICTURES") is { } many)
            foreach (var file in many.Split(';'))
            {
                using var b0 = new Bitmap(file); var part = Math.Min(1, 1280.0 / Math.Max(b0.Width, b0.Height)); using var b = new Bitmap((int)(b0.Width * part), (int)(b0.Height * part), System.Drawing.Imaging.PixelFormat.Format24bppRgb); using (var g = Graphics.FromImage(b)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality; g.DrawImage(b0, new Rectangle(0, 0, b.Width, b.Height)); }
                var d = b.LockBits(new(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format24bppRgb); var raw = new byte[d.Stride * b.Height]; System.Runtime.InteropServices.Marshal.Copy(d.Scan0, raw, 0, raw.Length); b.UnlockBits(d);
                var clock = System.Diagnostics.Stopwatch.StartNew(); var says = Runner.Boards(raw, d.Stride, b.Width, b.Height); Console.WriteLine($"PICTURE {System.IO.Path.GetFileName(file)} {b.Width}x{b.Height} {clock.ElapsedMilliseconds} ms: {says}");
            }
        Says("a board that was measured", "try{board()}catch(e){return e.message}", "no board was measured");
        given = [0, 0, 100, 50, 10, 5];
        Says("board() is the measured one", "const b=board();return b.cols+' '+JSON.stringify(b.find([255,0,0]))+b.read([255,0,0])[1].join('')", "returned 10 [[1,1]]0100000000");
        Says("a board steers", "const b=board();return b.steer([1,1],[3,1],[[2,1]])+' '+b.steer([0,0],null,[[1,0],[0,1]])", "returned true false"); Is("  with one key around the wall", steps is [Step.Key { Keys: ["up" or "down"] }], string.Join(" ", steps));
        Says("a board places", "const b=board();return b.place([{x:1,y:2,cells:[[0,0],[1,0]]}],[255,255,255])+' '+b.place([{x:1,y:2,cells:[[0,0]]}],[0,0,255])", "returned true false"); Is("  with one drag", steps is [Step.Drag], steps.Count.ToString());
        Is("reads what was said", Runner.First("x\nBoard in the picture: board(256,136,320,310) has 10 by 9 cells. Colours") is [256, 136, 320, 310, 10, 9] && Runner.First("") is null, "");
        given = null;
        Says("board without counts", "const b=board(0,0,100,50);return b.cols+' '+b.rows+' '+JSON.stringify(b.find(p=>p[1]<99))", "returned 10 5 [[1,1]]");
        try { Go("try{click(1,1,'x')}catch(e){} return 'went on'", _ => throw new DiveError("stop")); Is("a full stop cannot be swallowed", false, "it went on"); }
        catch (DiveError) { Is("a full stop cannot be swallowed", true, ""); }
        Console.WriteLine(bad == 0 ? "all runner checks passed" : $"{bad} runner checks failed");
        return bad == 0 ? 0 : 1;
    }
}
