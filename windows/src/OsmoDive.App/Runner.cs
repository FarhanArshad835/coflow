using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using Microsoft.ClearScript;
using Microsoft.ClearScript.JavaScript;
using Microsoft.ClearScript.V8;
using OsmoDive.Core;

namespace OsmoDive.App;

/// <summary>What a program may do. Every action goes through the same checks as a step the AI writes itself.</summary>
internal sealed class Hands
{
    /// <summary>A fresh copy of one part of the view, in screen pixels from its corner.</summary>
    public required Func<Rectangle, Bitmap> Copy;
    public required Size Full;
    /// <summary>Runs one step and says what happened, or throws a Miss.</summary>
    public required Func<Step, string?> Do;
    public required Func<IReadOnlyList<(string Name, string Role, bool? On, double X, double Y)>> Controls;
    /// <summary>The texts on screen with their middles and sizes in picture pixels.</summary>
    public required Func<IReadOnlyList<(string Text, double X, double Y, double W, double H)>> Texts;
    public required int Width, Height;
    /// <summary>Where the board is that the AI was told about, in picture pixels.</summary>
    public double[]? Board;
    public required CancellationToken Token;
}

/// <summary>
/// Runs a small program the AI wrote for a job with many similar moves. It is plain JavaScript in an engine of its own with no way
/// to files, the network or Windows. Its one door is Call below, which takes and gives plain text. All it has are those functions, in the pixels of the picture the AI saw.
/// </summary>
internal static class Runner
{
    public const int MostActions = 600, MostMoves = 6000, MostSeconds = 240, MostIdle = 25, MostWaitMs = 8000, MostStillMs = 3000;

    /// <summary>Keys that only move something. They have a limit of their own, because live things need very many of them.</summary>
    private static readonly HashSet<string> Moves = ["up", "down", "left", "right"];

    /// <summary>General helpers for every program: measuring things made of tiles, and looking several moves ahead.</summary>
    private const string Tools = """
        function tiles(list){
          const near=[];
          for(const a of list){let m=1e9;for(const b of list)if(a!==b){const dx=Math.abs(a.x-b.x),dy=Math.abs(a.y-b.y);if(dx<a.w*.4&&dy>a.h*.6)m=Math.min(m,dy);else if(dy<a.h*.4&&dx>a.w*.6)m=Math.min(m,dx);}if(m<a.w*1.7)near.push(m);}
          near.sort((a,b)=>a-b);
          const one=list.map(a=>a.w).sort((a,b)=>a-b)[list.length>>1]||0,pitch=near.length?near[near.length>>1]:one*1.1;
          const used=new Set(),out=[];
          for(const a of list){if(used.has(a))continue;used.add(a);const g=[a];
            for(let i=0;i<g.length;i++)for(const b of list)if(!used.has(b)&&Math.abs(b.x-g[i].x)<pitch*1.35&&Math.abs(b.y-g[i].y)<pitch*1.35){used.add(b);g.push(b);}
            const x0=Math.min(...g.map(c=>c.x)),x1=Math.max(...g.map(c=>c.x)),y0=Math.min(...g.map(c=>c.y)),y1=Math.max(...g.map(c=>c.y));
            out.push({x:(x0+x1)/2,y:(y0+y1)/2,cols:Math.round((x1-x0)/pitch)+1,rows:Math.round((y1-y0)/pitch)+1,pitch,cells:g.map(c=>[Math.round((c.x-x0)/pitch),Math.round((c.y-y0)/pitch)])});}
          return out;
        }
        function board(x,y,w,h,cols,rows){
          if(!cols||!rows){const g=x===undefined?grid():grid(x,y,w,h);if(!g)throw new Error(x===undefined?'board: no board was measured, give board(x,y,w,h)':'board: the cells there cannot be counted, give cols and rows as well');({x,y,w,h,cols,rows}=g);}
          const like=f=>typeof f==='function'?f:p=>Math.abs(p[0]-f[0])<=45&&Math.abs(p[1]-f[1])<=45&&Math.abs(p[2]-f[2])<=45;
          const p=w/cols,q=h/rows,xy=(c,r)=>({x:x+(c+.5)*p,y:y+(r+.5)*q});
          return {x,y,w,h,cols,rows,xy,find(f){const o=[];f=like(f);this.read((p,c,r)=>{if(f(p))o.push([c,r]);return 0;});return o;},cell:(a,b)=>[Math.floor((a-x)/p),Math.floor((b-y)/q)],
            read:f=>Array.from({length:rows},(_,r)=>Array.from({length:cols},(_,c)=>{const m=xy(c,r),v=(typeof f==='function'?f:like(f))(pixel(m.x,m.y),c,r);return typeof f==='function'?v:v?1:0;})),
            steer(from,to,walls=[]){const no=new Set(walls.map(String)),n=steer(from,to,(c,r)=>no.has(c+','+r),cols,rows);if(!n)return false;key(n.key);changed(x,y,w,h,400);return true;},
            place(shapes,ground,clears=true){const g=like(ground),m=arrange(this,this.read(p=>g(p)?0:1),shapes,clears);for(const k of m)if(!drag(k.x,k.y,k.tx,k.ty))break;return m.length>0;}};
        }
        function reach(from,free,cols,rows,to){
          const k=(c,r)=>r*cols+c,prev=new Map([[k(from[0],from[1]),null]]),q=[[from[0],from[1]]];
          for(let i=0;i<q.length;i++){const [c,r]=q[i];
            if(to&&c===to[0]&&r===to[1]){const way=[];let at=q[i];while(at&&!(at[0]===from[0]&&at[1]===from[1])){way.push(at);at=prev.get(k(at[0],at[1]));}return way.reverse();}
            for(const [a,b] of [[c+1,r],[c-1,r],[c,r+1],[c,r-1]])if(a>=0&&b>=0&&a<cols&&b<rows&&!prev.has(k(a,b))&&free(a,b)){prev.set(k(a,b),q[i]);q.push([a,b]);}}
          return to?null:q.length;
        }
        const route=(from,to,free,cols,rows)=>reach(from,free,cols,rows,to),room=(from,free,cols,rows)=>reach(from,free,cols,rows);
        function full(g){const rows=[],cols=[];g.forEach((r,i)=>{if(r.every(v=>v))rows.push(i);});if(g.length)g[0].forEach((_,c)=>{if(g.every(r=>r[c]))cols.push(c);});return {rows,cols};}
        function put(g,cells,c,r){
          const n=g.map(x=>x.slice());
          for(const [a,b] of cells){const x=c+a,y=r+b;if(y<0||x<0||y>=n.length||x>=n[0].length||n[y][x])return null;n[y][x]=1;}
          return n;
        }
        function clear(g){const f=full(g),rows=g.map(x=>x.slice());for(const r of f.rows)rows[r].fill(0);for(const c of f.cols)for(const r of rows)r[c]=0;return {rows,n:f.rows.length+f.cols.length};}
        function fits(g,cells){const out=[];for(let r=0;r<g.length;r++)for(let c=0;c<g[0].length;c++)if(cells.every(([a,b])=>g[r+b]&&g[r+b][c+a]===0||g[r+b]&&g[r+b][c+a]===false))out.push([c,r]);return out;}
        function rough(g){
          let n=0;const on=(r,c)=>r<0||c<0||r>=g.length||c>=g[0].length||g[r][c]?1:0;
          for(let r=0;r<g.length;r++)for(let c=0;c<g[0].length;c++){const v=on(r,c);if(c+1<g[0].length&&v!==on(r,c+1))n++;if(r+1<g.length&&v!==on(r+1,c))n++;if(!v&&on(r-1,c)+on(r+1,c)+on(r,c-1)+on(r,c+1)>=3)n+=3;}
          // Room for big things counts too: free squares of 3 by 3, and free lines of 5.
          const free=(r,c,h,w)=>{if(r+h>g.length||c+w>g[0].length)return 0;for(let i=0;i<h;i++)for(let j=0;j<w;j++)if(g[r+i][c+j])return 0;return 1;};
          for(let r=0;r<g.length;r++)for(let c=0;c<g[0].length;c++)n-=2*free(r,c,3,3)+free(r,c,1,5)+free(r,c,5,1);
          return n;
        }
        
        function steer(from,to,blocked,cols,rows){
          const D=[[1,0,'right'],[-1,0,'left'],[0,1,'down'],[0,-1,'up']],ok=(c,r)=>c>=0&&r>=0&&c<cols&&r<rows&&!blocked(c,r);
          const next=D.map(([a,b,key])=>({c:from[0]+a,r:from[1]+b,key})).filter(n=>ok(n.c,n.r)).map(n=>({...n,room:reach([n.c,n.r],(c,r)=>ok(c,r)&&!(c===from[0]&&r===from[1]),cols,rows)}));
          if(!next.length)return null;
          let taken=0;for(let r=0;r<rows;r++)for(let c=0;c<cols;c++)if(blocked(c,r))taken++;
          const most=Math.max(...next.map(n=>n.room)),way=to&&route(from,to,ok,cols,rows);
          const n=way&&way.length&&next.find(n=>n.c===way[0][0]&&n.r===way[0][1]);
          if(n&&n.room>=Math.min(most,taken+2))return n;
          // No good way there: stay close to things, so the free space stays in one piece.
          const near=n=>D.filter(([a,b])=>!ok(n.c+a,n.r+b)).length;
          return next.filter(n=>n.room===most).sort((a,b)=>near(b)-near(a))[0];
        }
        function arrange(b,rows,shapes,clears=true){
          const plan=ahead({g:rows,left:shapes.map((s,i)=>({i,cells:s.cells})),won:0},
            s=>s.left.flatMap((p,i)=>fits(s.g,p.cells).map(([c,r])=>({p,i,c,r}))),
            (s,m)=>{const g=put(s.g,m.p.cells,m.c,m.r);if(!g)return null;const a=clears?clear(g):{rows:g,n:0};return {g:a.rows,left:s.left.filter((_,i)=>i!==m.i),won:s.won+a.n};},
            s=>10*s.won-rough(s.g),shapes.length,20);
          return plan.map(m=>{const s=shapes[m.p.i],w=Math.max(...s.cells.map(a=>a[0])),h=Math.max(...s.cells.map(a=>a[1])),t=b.xy(m.c+w/2,m.r+h/2);return {x:s.x,y:s.y,tx:t.x,ty:t.y,c:m.c,r:m.r,shape:s};});
        }
        function number(x,y,w,h){
          const N=/-?\d[\d,]*(?:\.\d+)?/,V=m=>Number(m[0].replace(/,/g,''));
          // By its label: the number in the same text, else the nearest one to the right on that line, else the one right under it.
          if(typeof x==='string'){
            const all=texts(),want=x.trim().toLowerCase(),has=t=>{const s=t.text.toLowerCase(),i=s.indexOf(want);return i<0||/[a-z]/.test(s[i-1]||'')||/[a-z]/.test(s[i+want.length]||'')?-1:i;};
            for(const l of all.filter(t=>has(t)>=0).sort((a,b)=>a.text.length-b.text.length)){
              const m=l.text.slice(has(l)+want.length).match(N);if(m)return V(m);
              const right=all.filter(t=>t!==l&&N.test(t.text)&&Math.abs(t.y-l.y)<Math.max(t.h,l.h)*.7&&t.x>l.x).sort((a,b)=>a.x-b.x)[0];
              const word=right&&all.some(t=>t!==l&&t!==right&&!N.test(t.text)&&Math.abs(t.y-l.y)<l.h*.7&&t.x>l.x&&t.x<right.x);
              if(right&&!word)return V(right.text.match(N));
              const under=all.filter(t=>N.test(t.text)&&t.y>l.y&&t.y-l.y<l.h*3.5&&Math.abs(t.x-l.x)<Math.max(t.w,l.w)).sort((a,b)=>a.y-b.y)[0];
              if(under)return V(under.text.match(N));
            }
            return null;
          }
          for(const t of texts(x,y,w,h)){const m=t.text.match(/-?\d[\d,]*(?:\.\d+)?/);if(m)return Number(m[0].replace(/,/g,''));}return null;}
        function run(step){
          for(let miss=0;;){
            look();const r=step();
            if(typeof r==='string')return r;
            if(r===null){if(++miss>8)return 'what the program looks for was not there for a second';wait(120);}else miss=0;
            if(seconds()>200)return 'time is up';
          }
        }
        function until(test,ms=1500){
          const end=seconds()+ms/1000;
          for(;;){look();const v=test();if(v)return v;if(seconds()>end)return null;wait(8);}
        }
        function ahead(start,moves,after,worth,depth,width){
          let level=[{s:start,p:[],v:0}],best=[];
          for(let d=0;d<depth;d++){
            const next=[];
            for(const n of level)for(const m of moves(n.s,n.p)){const s=after(n.s,m);if(s)next.push({s,m,n,v:worth(s)});}
            if(!next.length)break;
            next.sort((a,b)=>b.v-a.v);
            const seen=new Set(),keep=[];
            for(const e of next){const k=JSON.stringify(e.s);if(seen.has(k))continue;seen.add(k);keep.push({s:e.s,p:e.n.p.concat([e.m]),v:e.v});if(keep.length>=width)break;}
            level=keep;best=keep[0].p;
          }
          return best;
        }
        """;

    public sealed record Result(string Text, int Actions, bool Failed);

    /// <summary>The first program after a start waits for the engine and the reader to load. This spends that time before it is needed.</summary>
    public static void Warm()
    {
        try
        {
            Run("const b=board(0,0,60,60,3,3);b.read([0,0,0]);arrange(b,[[0]],[{x:1,y:1,cells:[[0,0]]}]);texts(0,0,60,60);return 1", new Hands
            {
                Width = 64, Height = 64, Full = new Size(64, 64), Token = CancellationToken.None, Do = _ => null, Texts = () => [], Controls = () => [],
                Copy = part => { var b = new Bitmap(part.Width, part.Height, PixelFormat.Format24bppRgb); using var g = Graphics.FromImage(b); g.Clear(Color.White); g.FillRectangle(Brushes.Black, 20, 10, 6, 40); return b; },
            }, null);
        }
        catch (Exception e) { Native.Log("warm", e); }
    }

    public static Result Run(string code, Hands hands, Action<string>? trace)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(hands.Token);
        time.CancelAfter(TimeSpan.FromSeconds(MostSeconds));
        var clock = Stopwatch.StartNew();
        var log = new List<string>(); var actions = 0; var moves = 0; var refused = 0; var idle = 0; var acted = 0; long lastAct = 0, lastLife = 0; double acting = 0, seeing = 0;
        int fullW = hands.Full.Width, fullH = hands.Full.Height, stride = (fullW * 3 + 3) & ~3; var raw = new byte[stride * fullH]; var row = new byte[stride]; ITypedArray<byte>? mirror = null;

        string? wall0 = null;
        // Read once for each view. Programs ask for one cell after the other, and every read of the app takes about 50 ms.
        IReadOnlyList<(string Text, double X, double Y, double W, double H)>? said = null;
        // Fills in one part of the view and says whether any of it differs from before. The rest keeps what was seen last.
        bool Look(Rectangle part)
        {
            time.Token.ThrowIfCancellationRequested();
            var t0 = clock.Elapsed.TotalMilliseconds;
            var differs = 0; said = null;
            using var b = hands.Copy(part);
            var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                var n = Math.Min(b.Width, part.Width) * 3;
                for (int y = 0; y < Math.Min(b.Height, part.Height); y++)
                {
                    var to = raw.AsSpan((part.Y + y) * stride + part.X * 3, n);
                    Marshal.Copy(d.Scan0 + y * d.Stride, row, 0, n);
                    var from = row.AsSpan(0, n);
                    if (from.SequenceEqual(to)) continue;
                    for (int i = 0; i < n; i++) if (Math.Abs(from[i] - to[i]) > 24) differs++;
                    from.CopyTo(to);
                }
            }
            finally { b.UnlockBits(d); }
            mirror?.WriteBytes(raw, (ulong)(part.Y * stride), (ulong)(part.Height * stride), (ulong)(part.Y * stride));
            seeing += clock.Elapsed.TotalMilliseconds - t0;
            if (differs > 30) { idle = 0; lastLife = clock.ElapsedMilliseconds; }
            // An action that shows nothing may be right, many in a row are not: the game is over, or the clicks go nowhere.
            else if (acted > 0 && (idle += acted) >= MostIdle) throw new Miss(wall0 = $"{MostIdle} actions in a row changed nothing on the screen. It may be over, or something is in the way. Look at the picture");
            acted = 0;
            return differs > 30;
        }
        Rectangle Part(double x, double y, double w, double h)
        {
            double sx = (double)fullW / hands.Width, sy = (double)fullH / hands.Height;
            var r = Rectangle.Intersect(new(0, 0, fullW, fullH), Rectangle.FromLTRB((int)Math.Clamp(x * sx, -9e4, 9e4), (int)Math.Clamp(y * sy, -9e4, 9e4), (int)Math.Clamp(Math.Ceiling((x + w) * sx), -9e4, 9e4), (int)Math.Clamp(Math.Ceiling((y + h) * sy), -9e4, 9e4)));
            return r.Width > 0 && r.Height > 0 ? r : throw new Miss("that part is outside the picture");
        }
        string? Act(Step step)
        {
            time.Token.ThrowIfCancellationRequested();
            if (step is Step.Key { Keys: [var only] } && Moves.Contains(only)) { actions++; if (++moves > MostMoves) throw new Miss($"the program pressed {MostMoves} movement keys, which is the most for one run"); }
            else if (++actions - moves > MostActions) throw new Miss($"the program did {MostActions} actions, which is the most for one run");
            var t = clock.Elapsed.TotalMilliseconds;
            said = null;
            try { var did = hands.Do(step); acted++; lastAct = lastLife = clock.ElapsedMilliseconds; return did; } finally { acting += clock.Elapsed.TotalMilliseconds - t; }
        }

        // Everything goes in and out as text, and trouble comes back as text too, so the program never holds an object of this app.
        object? Do1(string name, JsonElement a)
        {
            // A program that only waits usually waits for something that an advert or a message covers. Only a real look can tell.
            if (name is "look" or "wait" or "changed" && clock.ElapsedMilliseconds - lastAct > MostWaitMs)
                throw new Miss(wall0 = $"the program did nothing for {MostWaitMs / 1000} seconds, it only waited. Something may cover what it looks for, or it reads it wrongly. Look at the picture");
            // Nothing moves and nothing is done: it is over. A program that waits for something on purpose uses changed().
            if (name == "look" && clock.ElapsedMilliseconds - lastLife > MostStillMs)
                throw new Miss(wall0 = $"nothing moved and nothing was done for {MostStillMs / 1000} seconds. It is probably finished, or something is in the way. Look at the picture");
            if (name == "changed") lastLife = clock.ElapsedMilliseconds + (a.GetArrayLength() > 4 && a[4].ValueKind == JsonValueKind.Number ? (long)Math.Clamp(a[4].GetDouble(), 0, 10000) : 1000);
            double N(int i) => a[i].ValueKind == JsonValueKind.Number ? a[i].GetDouble() : throw new Miss($"{name}: value {i + 1} is not a number");
            string S(int i) => i < a.GetArrayLength() && a[i].ValueKind == JsonValueKind.String ? a[i].GetString()! : throw new Miss($"{name}: value {i + 1} must be text");
            switch (name)
            {
                case "look": Look(a.GetArrayLength() >= 4 ? Part(N(0), N(1), N(2), N(3)) : new(0, 0, fullW, fullH)); return null;
                case "changed":
                {
                    var part = Part(N(0), N(1), N(2), N(3)); var until = clock.ElapsedMilliseconds + (long)Math.Clamp(a.GetArrayLength() > 4 ? N(4) : 1000, 0, 10000);
                    while (!Look(part)) { if (clock.ElapsedMilliseconds >= until) return false; time.Token.WaitHandle.WaitOne(2); }
                    return true;
                }
                case "blobs":
                    return Blobs(raw, stride, fullW, fullH, (double)fullW / hands.Width, (double)fullH / hands.Height, N(0), N(1), N(2), N(3), N(4), N(5), N(6), a.GetArrayLength() > 7 && a[7].ValueKind == JsonValueKind.Number ? N(7) : 40)
                        .Select(o => new { x = o.X, y = o.Y, w = o.W, h = o.H, n = o.N });
                case "grid" when a.GetArrayLength() == 0:
                {
                    if (hands.Board is { Length: 6 } q) return new { x = q[0], y = q[1], w = q[2], h = q[3], cols = (int)q[4], rows = (int)q[5] };
                    double zx = (double)fullW / hands.Width, zy = (double)fullH / hands.Height;
                    return Measure(raw, stride, fullW, fullH).Select(o => new { x = o.At.X / zx, y = o.At.Y / zy, w = o.At.W / zx, h = o.At.H / zy, cols = o.At.Cols, rows = o.At.Rows }).FirstOrDefault();
                }
                case "grid":
                    return Grid(raw, stride, fullW, fullH, (double)fullW / hands.Width, (double)fullH / hands.Height, N(0), N(1), N(2), N(3)) is { } gr
                        ? new { x = gr.X, y = gr.Y, w = gr.W, h = gr.H, cols = gr.Cols, rows = gr.Rows } : null;
                case "drag":
                {
                    var went = Act(new Step.Drag(string.Join(' ', Enumerable.Range(0, 4).Select(i => Math.Max(0, (int)Math.Round(N(i))))))) is { } did && !did.Contains("but ", StringComparison.Ordinal);
                    // A program must not go on against a wall. Four in a row means that it reads the screen wrongly or something is in the way.
                    refused = went ? 0 : refused + 1;
                    if (refused >= 4) throw new Miss($"4 drags in a row were refused, the last from {N(0):0} {N(1):0} to {N(2):0} {N(3):0}. The program reads something wrongly or something is in the way. Compare the picture with what it assumed");
                    return went;
                }
                case "click":
                    if (a.GetArrayLength() < 3) throw new Miss("click needs a third value: a short true name of what is there");
                    Act(new Step.Point((int)Math.Round(N(0)), (int)Math.Round(N(1)), S(2))); return null;
                case "type": Act(new Step.Type(null, S(0))); return null;
                case "press": Act(new Step.Pick(S(0))); return null;
                case "key": Act(Step.Parse("key " + S(0)) ?? throw new Miss("that is not a key")); return null;
                case "wait": said = null; time.Token.WaitHandle.WaitOne((int)Math.Clamp(N(0), 0, 5000)); time.Token.ThrowIfCancellationRequested(); return null;
                case "seconds": return clock.Elapsed.TotalSeconds;
                case "log": { var t = Native.Prefix(S(0), 200); trace?.Invoke("  LOG " + t); if (log.Count == 12) log.RemoveAt(0); log.Add(t); return null; }
                case "texts":
                {
                    var all = said ??= hands.Texts(); var some = a.GetArrayLength() >= 4;
                    var there = all.Where(t => !some || t.X >= N(0) && t.Y >= N(1) && t.X <= N(0) + N(2) && t.Y <= N(1) + N(3)).Select(t => new { text = t.Text, x = t.X, y = t.Y, w = t.W, h = t.H }).ToList();
                    if (some && there.Count == 0 && Drawn(raw, stride, Part(N(0), N(1), N(2), N(3))) is { Length: > 0 } seen)
                        // The reader takes a round zero for a letter.
                        there.Add(new { text = Regex.Replace(seen, @"(?<=\d)[Oo]|\b[Oo](?=[\d.,])", "0"), x = N(0) + N(2) / 2, y = N(1) + N(3) / 2, w = N(2), h = N(3) });
                    return there;
                }
                case "controls": return hands.Controls().Select(c => new { name = c.Name, role = c.Role, on = c.On, x = c.X, y = c.Y });
                default: throw new Miss("there is no " + name);
            }
        }
        Exception? fatal = null; string? wall = null;
        string Call(string name, string args)
        {
            try
            {
                using var doc = JsonDocument.Parse(args);
                return JsonSerializer.Serialize(new { v = Do1(name, doc.RootElement) });
            }
            catch (Miss m) { if (refused >= 4 || wall0 is not null) { wall ??= m.Text; time.Cancel(); } return JsonSerializer.Serialize(new { e = m.Text }); }
            catch (Exception e) { fatal = e; time.Cancel(); return "{\"e\":\"stopped\"}"; }
        }

        string end; var failed = false;
        using var js = new V8ScriptEngine(new V8RuntimeConstraints { MaxOldSpaceSize = 256, MaxNewSpaceSize = 32 }, V8ScriptEngineFlags.DisableGlobalMembers);
        using var stop = time.Token.Register(() => js.Interrupt());
        try
        {
            Look(new(0, 0, fullW, fullH));
            js.AddHostObject("door", new Func<string, string, string>(Call));
            js.Execute($$"""
                const {look,changed,blobs,grid,drag,click,press,key,wait,seconds,log,controls,texts,type}=(function(){
                  const door=globalThis.door; delete globalThis.door; const J=JSON.stringify,P=JSON.parse;
                  const f=n=>(...a)=>{const r=P(door(n,J(a)));if(r.e!==undefined)throw new Error(r.e);return r.v;};
                  const o={};for(const n of ['look','changed','blobs','grid','drag','click','press','key','wait','seconds','controls','texts','type'])o[n]=f(n);
                  const l=f('log');o.log=(...a)=>l(a.map(v=>typeof v==='string'?v:J(v)??String(v)).join(' '));
                  return o;
                })();
                const width={{hands.Width}},height={{hands.Height}};
                const pixel=(function(){
                  const m=globalThis.seen=new Uint8Array({{raw.Length}}),W={{fullW}},H={{fullH}},S={{stride}};
                  return (x,y)=>{
                    const cx=Math.floor((x+.5)*W/width),cy=Math.floor((y+.5)*H/height);let r=0,g=0,b=0,n=0;
                    for(let j=Math.max(0,cy-1);j<=cy+1&&j<H;j++)for(let i=Math.max(0,cx-1);i<=cx+1&&i<W;i++){const k=j*S+i*3;b+=m[k];g+=m[k+1];r+=m[k+2];n++;}
                    return n?[r/n|0,g/n|0,b/n|0]:[0,0,0];
                  };
                })();
                {{Tools}}
                """);
            mirror = (ITypedArray<byte>)js.Evaluate("(()=>{const m=globalThis.seen;delete globalThis.seen;return m;})()");
            mirror.WriteBytes(raw, 0, (ulong)raw.Length, 0);
            // A function around it, so the program can end with return.
            var value = js.Evaluate("(function(){const v=(function(){\n" + code + "\n})();return v===undefined||v===null?'':typeof v==='string'?v:JSON.stringify(v);})()") as string ?? "";
            end = value.Length == 0 ? "it ran to its end" : "it returned " + Native.Prefix(value, 300);
        }
        catch (Exception) when (hands.Token.IsCancellationRequested) { throw new OperationCanceledException(hands.Token); }
        catch (Exception) when (fatal is DiveError) { throw fatal; }
        catch (Exception) when (fatal is null && time.IsCancellationRequested) { end = $"stopped after {MostSeconds} seconds"; }
        catch (ScriptEngineException e) { failed = true; end = "error: " + Native.Prefix(Regex.Replace(e.ErrorDetails ?? e.Message, @"\s+->[^\n]*|\s+at Script:[^\n]*", "").Replace("\n", " "), 260); }
        catch (Exception e) { failed = true; end = "error: " + Native.Prefix((fatal ?? e).Message, 200); }
        // A full stop or the owner's click counts even when the program caught the error and ended by itself.
        hands.Token.ThrowIfCancellationRequested();
        if (fatal is DiveError) throw fatal;
        // The program may have swallowed it, but the AI must hear it.
        if (wall is not null) { failed = true; end = "stopped: " + wall; }
        trace?.Invoke($"  TIME acting {acting:0} ms, looking {seeing:0} ms, thinking {clock.Elapsed.TotalMilliseconds - acting - seeing:0} ms for {actions} actions");
        return new Result($"the program did {actions} actions in {clock.Elapsed.TotalSeconds:0.0} s; {end}" + (log.Count == 0 ? "" : ". Its last log lines: " + string.Join(" / ", log)), actions, failed);
    }

    /// <summary>
    /// Finds boards in a whole picture: a ground or a net of lines of one colour that holds things in regular cells. Says for each where it
    /// is, how many cells it has and which colours they have. Empty when there is none, as on most pages.
    /// </summary>
    internal static string Boards(byte[] raw, int stride, int w, int h) => string.Join("\n", Measure(raw, stride, w, h).Select(o => o.Text));

    /// <summary>The numbers of the first board in what <see cref="Boards"/> said.</summary>
    internal static double[]? First(string? measured) =>
        Regex.Match(measured ?? "", @"board\((\d+),(\d+),(\d+),(\d+)\) has (\d+) by (\d+)") is { Success: true } m ? Enumerable.Range(1, 6).Select(i => double.Parse(m.Groups[i].Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray() : null;

    private static List<(Cells At, string Text)> Measure(byte[] raw, int stride, int w, int h)
    {
        var bits = new List<(double X, double Y, int W, int H, int R, int G, int B)>();
        var done = new bool[w * h]; var stack = new Stack<int>(); var found = new List<(int L, int T, int R, int B, int N)>();
        for (int y = 2; y < h; y += 4)
            for (int x = 2; x < w; x += 4)
            {
                int s = y * w + x; if (done[s]) continue;
                int k0 = y * stride + x * 3, b0 = raw[k0], g0 = raw[k0 + 1], r0 = raw[k0 + 2], n = 0, l = w, r = 0, t = h, u = 0;
                stack.Push(s); done[s] = true;
                while (stack.Count > 0)
                {
                    int p = stack.Pop(), px = p % w, py = p / w; n++;
                    if (px < l) l = px; if (px > r) r = px; if (py < t) t = py; if (py > u) u = py;
                    for (int i = 0; i < 4; i++)
                    {
                        int qx = px + (i == 0 ? 1 : i == 1 ? -1 : 0), qy = py + (i == 2 ? 1 : i == 3 ? -1 : 0);
                        if (qx < 0 || qy < 0 || qx >= w || qy >= h) continue;
                        int q = qy * w + qx; if (done[q]) continue;
                        int k = qy * stride + qx * 3; if (Math.Abs(raw[k] - b0) > 10 || Math.Abs(raw[k + 1] - g0) > 10 || Math.Abs(raw[k + 2] - r0) > 10) continue;
                        done[q] = true; stack.Push(q);
                    }
                }
                int mk = (t + u) / 2 * stride + (l + r) / 2 * 3; if (r - l is >= 7 and < 80 && u - t is >= 7 and < 80 && (r - l + 1.0) / (u - t + 1) is > .8 and < 1.25 && n > (r - l + 1) * (u - t + 1) * .7) bits.Add(((l + r + 1) / 2.0, (t + u + 1) / 2.0, r - l + 1, u - t + 1, raw[mk + 2], raw[mk + 1], raw[mk]));
                if (r - l >= 150 && u - t >= 150 && (double)(r - l) * (u - t) < .8 * w * h) found.Add((l, t, r + 1, u + 1, n));
            }
        var said = new List<(Cells, string)>(); var taken = new List<Rectangle>();
        foreach (var f in found.OrderBy(f => (long)(f.R - f.L) * (f.B - f.T)).Take(6))
        {
            var box = Rectangle.FromLTRB(f.L, f.T, f.R, f.B);
            if (taken.Any(o => Rectangle.Intersect(o, box) is { Width: > 0 }) || Grid(raw, stride, w, h, 1, 1, f.L, f.T, f.R - f.L, f.B - f.T) is not { } c || c.Cols < 3 || c.Rows < 3 || c.Cols * c.Rows < 12
                // Long thin cells are a table, whose words are read anyway, or no board at all.
                || c.W / c.Cols / (c.H / c.Rows) is < .7 or > 1.45 || c.W / c.Cols < 10) continue;
            var colours = new List<(int R, int G, int B, int N)>();
            for (int j = 0; j < c.Rows; j++)
                for (int i = 0; i < c.Cols; i++)
                {
                    int cx = (int)(c.X + (i + .5) * c.W / c.Cols), cy = (int)(c.Y + (j + .5) * c.H / c.Rows); if (cx < 0 || cy < 0 || cx >= w || cy >= h) continue;
                    int k = cy * stride + cx * 3, R = raw[k + 2], G = raw[k + 1], B = raw[k];
                    var at = colours.FindIndex(o => Math.Abs(o.R - R) + Math.Abs(o.G - G) + Math.Abs(o.B - B) < 45);
                    if (at < 0) colours.Add((R, G, B, 1)); else colours[at] = colours[at] with { N = colours[at].N + 1 };
                }
            taken.Add(box);
            var text = ($"Board in the picture: board({c.X:0},{c.Y:0},{c.W:0},{c.H:0}) has {c.Cols} by {c.Rows} cells. Colours of its cells: " + string.Join(", ", colours.OrderByDescending(o => o.N).Take(7).Select((o, i) => $"{o.R},{o.G},{o.B} ({o.N}{(i == 0 ? " cells" : "")})")));
            // Loose tiles of one colour near the board are usually what goes on it.
            double pitch = c.W / c.Cols, far = Math.Max(c.W, c.H) * .45;
            var near = bits.Where(q => q.W > pitch * .3 && q.W < pitch * 1.15 && (q.X < c.X || q.Y < c.Y || q.X > c.X + c.W || q.Y > c.Y + c.H) && q.X > c.X - far && q.X < c.X + c.W + far && q.Y > c.Y - far && q.Y < c.Y + c.H + far).ToList();
            List<(double X, double Y, int W, int H, int R, int G, int B)>? tiles = null;
            foreach (var q in near)
            {
                var alike = near.Where(o => Math.Abs(o.R - q.R) <= 24 && Math.Abs(o.G - q.G) <= 24 && Math.Abs(o.B - q.B) <= 24 && Math.Abs(o.W - q.W) <= 2 && Math.Abs(o.H - q.H) <= 2).ToList();
                if (alike.Count >= 2 && alike.Count > (tiles?.Count ?? 0)) tiles = alike;
            }
            if (tiles is not null)
            {
                var step = tiles.Max(q => q.W) * 1.6; var rest = new List<(double X, double Y, int W, int H, int R, int G, int B)>(tiles); var groups = 0;
                while (rest.Count > 0) { groups++; var go = new Queue<(double X, double Y)>(); go.Enqueue((rest[0].X, rest[0].Y)); rest.RemoveAt(0); while (go.TryDequeue(out var o)) foreach (var q in rest.Where(q => Math.Abs(q.X - o.X) < step && Math.Abs(q.Y - o.Y) < step).ToList()) { rest.Remove(q); go.Enqueue((q.X, q.Y)); } }
                // Room for three more tiles each way, because later pieces are bigger, but never into the board.
                var one = tiles[tiles.Count / 2]; double more = one.W * 3.4;
                double tl = tiles.Min(q => q.X - q.W / 2.0), tt = tiles.Min(q => q.Y - q.H / 2.0), tr = tiles.Max(q => q.X + q.W / 2.0), tb = tiles.Max(q => q.Y + q.H / 2.0);
                double bl = Math.Max(0, tl - more), bt = Math.Max(0, tt - more), br = Math.Min(w, tr + more), bb = Math.Min(h, tb + more);
                if (tt >= c.Y + c.H) bt = Math.Max(bt, c.Y + c.H + 3); else if (tb <= c.Y) bb = Math.Min(bb, c.Y - 3); else if (tl >= c.X + c.W) bl = Math.Max(bl, c.X + c.W + 3); else if (tr <= c.X) br = Math.Min(br, c.X - 3);
                text += $". Tiles beside it: tiles(blobs({bl:0},{bt:0},{br - bl:0},{bb - bt:0},{one.R},{one.G},{one.B})) gives {groups} {(groups == 1 ? "group" : "groups")} now";
            }
            said.Add((c, text));
            if (said.Count == 2) break;
        }
        return said;
    }

    private static readonly Lazy<Windows.Media.Ocr.OcrEngine?> Reader = new(() =>
    {
        try { return Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages() ?? Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US")); }
        catch (Exception e) { Native.Log("reader", e); return null; }
    });

    /// <summary>
    /// Words that are only drawn, which the app cannot be asked for: read from the pixels by Windows itself, on this PC. Made bigger
    /// and dark on light with a margin first, because it reads small or tightly cut text badly. Empty when there is nothing to read.
    /// </summary>
    internal static string Drawn(byte[] raw, int stride, Rectangle part)
    {
        if (part.Width < 4 || part.Height < 4 || (long)part.Width * part.Height > 1_500_000 || Reader.Value is not { } engine) return "";
        try
        {
            // The ground is the most common brightness. What differs from it is the text.
            var counts = new int[32]; var light = new int[part.Width * part.Height];
            for (int y = 0; y < part.Height; y++)
                for (int x = 0; x < part.Width; x++) { int k = (part.Y + y) * stride + (part.X + x) * 3, v = (raw[k] * 29 + raw[k + 1] * 150 + raw[k + 2] * 77) >> 8; light[y * part.Width + x] = v; counts[v >> 3]++; }
            int ground = Array.IndexOf(counts, counts.Max()) * 8 + 4, most = Math.Max(1, light.Max(v => Math.Abs(v - ground))); if (most < 25) return "";
            int zoom = Math.Clamp((int)Math.Round(120.0 / part.Height), 1, 4), pad = 20, w = part.Width * zoom + 2 * pad, h = part.Height * zoom + 2 * pad;
            if (w > 2500 || h > 2500) return "";
            using var small = new Bitmap(part.Width, part.Height, PixelFormat.Format32bppArgb);
            var d = small.LockBits(new Rectangle(0, 0, part.Width, part.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            var p = new int[light.Length]; for (int i = 0; i < p.Length; i++) { int v = 255 - Math.Abs(light[i] - ground) * 255 / most; p[i] = unchecked((int)0xFF000000) | v << 16 | v << 8 | v; }
            Marshal.Copy(p, 0, d.Scan0, p.Length); small.UnlockBits(d);
            using var big = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(big)) { g.Clear(Color.White); g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(small, new Rectangle(pad, pad, part.Width * zoom, part.Height * zoom)); }
            d = big.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb); var bytes = new byte[w * h * 4]; Marshal.Copy(d.Scan0, bytes, 0, bytes.Length); big.UnlockBits(d);
            using var picture = Windows.Graphics.Imaging.SoftwareBitmap.CreateCopyFromBuffer(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(bytes), Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, w, h, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore);
            // It reads one picture at a time.
            lock (Reader) return System.Threading.Tasks.Task.Run(async () => (await engine.RecognizeAsync(picture)).Text).GetAwaiter().GetResult();
        }
        catch (Exception e) { Native.Log("reader", e); return ""; }
    }

    internal readonly record struct Cells(double X, double Y, double W, double H, int Cols, int Rows);

    /// <summary>
    /// Counts the cells of a board, table or keypad inside a rough box. It takes the separate things there (tiles, pieces, buttons)
    /// and looks for the coarsest grid in which each of them sits in the middle of whole cells. So it needs no lines, and gaps
    /// between cells or round things do not matter. Null when nothing fits.
    /// </summary>
    internal static Cells? Grid(byte[] raw, int stride, int fullW, int fullH, double sx, double sy, double x, double y, double w, double h)
    {
        int x0 = Math.Clamp((int)Math.Round(x * sx), 0, fullW), y0 = Math.Clamp((int)Math.Round(y * sy), 0, fullH), x1 = Math.Clamp((int)Math.Round((x + w) * sx), 0, fullW), y1 = Math.Clamp((int)Math.Round((y + h) * sy), 0, fullH);
        if (x1 - x0 < 16 || y1 - y0 < 16) return null;
        bool Same(int ax, int ay, int bx, int by, int near)
        {
            int a = ay * stride + ax * 3, b = by * stride + bx * 3;
            return Math.Abs(raw[a] - raw[b]) <= near && Math.Abs(raw[a + 1] - raw[b + 1]) <= near && Math.Abs(raw[a + 2] - raw[b + 2]) <= near;
        }
        // The outer box was read by eye. A straight edge along nearly the whole side, close by, is the true one; the inner one of a frame.
        int Side(int at, int inward, int from, int to, bool column)
        {
            var reach = Math.Max(6, (int)Math.Round(6 * sx)); var limit = column ? fullW : fullH;
            for (int d = reach; d >= -reach; d--)
            {
                int p = at + d * inward; if (p < 1 || p >= limit) continue;
                int n = 0, all = 0;
                for (int k = from; k < to; k += 2) { all++; if (column ? !Same(p, k, p - 1, k, 14) : !Same(k, p, k, p - 1, 14)) n++; }
                if (n >= all * .985) return p;
            }
            return at;
        }
        int my = (y1 - y0) / 20, mx = (x1 - x0) / 20;
        var tight = (L: Side(x0, 1, y0 + my, y1 - my, true), T: Side(y0, 1, x0 + mx, x1 - mx, false), R: Side(x1, -1, y0 + my, y1 - my, true), B: Side(y1, -1, x0 + mx, x1 - mx, false));
        var boxes = new List<(int L, int T, int R, int B)> { tight }; if (tight != (x0, y0, x1, y1)) boxes.Add((x0, y0, x1, y1)); boxes.Add((Math.Max(0, x0 - 5), Math.Max(0, y0 - 5), Math.Min(fullW, x1 + 5), Math.Min(fullH, y1 + 5)));
        for (int round = 0, last = boxes.Count; round < boxes.Count; round++)
        {
            var (l, t, r, b) = boxes[round];
            int cw = r - l, ch = b - t; if (cw < 16 || ch < 16) continue;
            var done = new bool[cw * ch]; var stack = new Stack<int>(); var things = new List<(double X, double Y, int W, int H, int N)>();
            for (int s = 0; s < done.Length; s++)
            {
                if (done[s]) continue;
                int n = 0, a0 = cw, a1 = 0, b0 = ch, b1 = 0, ox = l + s % cw, oy = t + s / cw;
                stack.Push(s); done[s] = true;
                while (stack.Count > 0)
                {
                    int p = stack.Pop(), px = p % cw, py = p / cw;
                    n++; a0 = Math.Min(a0, px); a1 = Math.Max(a1, px); b0 = Math.Min(b0, py); b1 = Math.Max(b1, py);
                    void Try(int qx, int qy) { if (qx < 0 || qy < 0 || qx >= cw || qy >= ch) return; var q = qy * cw + qx; if (done[q] || !Same(l + qx, t + qy, ox, oy, 20)) return; done[q] = true; stack.Push(q); }
                    Try(px - 1, py); Try(px + 1, py); Try(px, py - 1); Try(px, py + 1);
                }
                int tw = a1 - a0 + 1, th = b1 - b0 + 1;
                // The ground and the net of lines are not things in it; specks, lines and letters are not either. A thing fills its box.
                if (tw < 6 || th < 6 || tw > cw * .7 && th > ch * .7 || n < tw * th * .55) continue;
                things.Add(((a0 + a1 + 1) / 2.0, (b0 + b1 + 1) / 2.0, tw, th, n));
            }
            if (things.Count == 0) continue;
            var big = things.Max(q => q.W * q.H); things.RemoveAll(q => q.W * q.H < big * .02);
            // A margin around the cells hides their size. So the last try is the box of the things themselves, with half a gap around it.
            if (round < last)
            {
                double gapX = 1e9, gapY = 1e9;
                foreach (var q in things)
                    foreach (var o in things.Take(400))
                    {
                        if (o.X > q.X && Math.Abs(o.Y - q.Y) < q.H * .3 && o.X - o.W / 2.0 - q.X - q.W / 2.0 is >= 0 and var gx) gapX = Math.Min(gapX, gx);
                        if (o.Y > q.Y && Math.Abs(o.X - q.X) < q.W * .3 && o.Y - o.H / 2.0 - q.Y - q.H / 2.0 is >= 0 and var gy) gapY = Math.Min(gapY, gy);
                    }
                int hx = gapX > 1e8 ? 0 : (int)Math.Round(gapX / 2), hy = gapY > 1e8 ? 0 : (int)Math.Round(gapY / 2);
                var own = (L: l + (int)things.Min(q => q.X - q.W / 2.0) - hx, T: t + (int)things.Min(q => q.Y - q.H / 2.0) - hy, R: l + (int)things.Max(q => q.X + q.W / 2.0) + hx, B: t + (int)things.Max(q => q.Y + q.H / 2.0) + hy);
                if (things.Count >= 6 && own.L >= 0 && own.T >= 0 && own.R <= fullW && own.B <= fullH && !boxes.Contains(own)) boxes.Add(own);
            }
            double weight = things.Sum(q => (double)q.N);
            // How well every thing sits in the middle of whole cells, 0 (not at all) to 1.
            double Fit(int count, double size, Func<(double X, double Y, int W, int H, int N), (double Mid, int Len)> of)
            {
                var pitch = size / count; double good = 0; var common = 0;
                foreach (var q in things)
                {
                    var (mid, len) = of(q); var k = Math.Max(1, (int)Math.Round(len / pitch + .15));
                    if (len < pitch * .45 * k || len > pitch * k + 3) continue;
                    var at = mid / pitch - k / 2.0; if (Math.Abs(at - Math.Round(at)) * pitch <= Math.Clamp(pitch * .1, 1, 4)) { good += q.N; int m = k, d = common; while (m > 0) (d, m) = (m, d % m); common = d; }
                }
                // When everything covers two or more cells each way, the cells are really bigger.
                return common == 1 ? good / weight : 0;
            }
            var across = Enumerable.Range(1, 80).Where(k => cw / (double)k >= 7).Select(k => (K: k, F: Fit(k, cw, q => (q.X, q.W)))).Where(k => k.F >= .93).ToList();
            var down = Enumerable.Range(1, 80).Where(k => ch / (double)k >= 7).Select(k => (K: k, F: Fit(k, ch, q => (q.Y, q.H)))).Where(k => k.F >= .93).ToList();
            if (across.Count == 0 || down.Count == 0) continue;
            // Square cells are the usual ones. Otherwise the coarsest count each way.
            var square = across.SelectMany(i => down.Select(j => (C: i.K, R: j.K))).Where(q => Math.Abs(cw / (double)q.C * q.R / ch - 1) < .04).OrderBy(q => q.C * q.R).FirstOrDefault();
            var (cols, rows) = square.C > 0 && square.C * square.R <= 9 * across[0].K * down[0].K ? square : (across[0].K, down[0].K);
            // A board often has a margin inside its box. The things themselves say where the cells really are.
            (double From, double Size) True(int count, double size, Func<(double X, double Y, int W, int H, int N), (double Mid, int Len)> of)
            {
                double pitch = size / count, su = 0, sm = 0, suu = 0, sum = 0; int n = 0; double lo = 1e9, hi = -1e9;
                foreach (var q in things)
                {
                    var (mid, len) = of(q); var k = Math.Max(1, (int)Math.Round(len / pitch + .15)); var u = Math.Round(mid / pitch - k / 2.0) + k / 2.0;
                    if (Math.Abs(mid - u * pitch) > Math.Max(1.6, pitch * .15)) continue;
                    n++; su += u; sm += mid; suu += u * u; sum += u * mid; lo = Math.Min(lo, u); hi = Math.Max(hi, u);
                }
                var det = n * suu - su * su; if (hi - lo < count * .5 || det <= 0) return (0, size);
                var one = (n * sum - su * sm) / det; return ((sm - one * su) / n, one * count);
            }
            var (fx, fw) = True(cols, cw, q => (q.X, q.W)); var (fy, fh) = True(rows, ch, q => (q.Y, q.H));
            return new((l + fx) / sx, (t + fy) / sy, fw / sx, fh / sy, cols, rows);
        }
        return null;
    }

    private readonly record struct Blob(double X, double Y, double W, double H, int N);

    /// <summary>Connected areas of nearly one colour inside a box, as middles and sizes in picture pixels, top to bottom and left to right.</summary>
    private static List<Blob> Blobs(byte[] raw, int stride, int fullW, int fullH, double sx, double sy, double x, double y, double w, double h, double r, double g, double b, double near)
    {
        int x0 = Math.Clamp((int)(x * sx), 0, fullW), y0 = Math.Clamp((int)(y * sy), 0, fullH), x1 = Math.Clamp((int)((x + w) * sx), 0, fullW), y1 = Math.Clamp((int)((y + h) * sy), 0, fullH);
        int cw = x1 - x0, ch = y1 - y0;
        var res = new List<Blob>();
        if (cw <= 0 || ch <= 0) return res;
        if (double.IsNaN(near) || near <= 0) near = 40;
        var on = new bool[cw * ch];
        for (int j = 0; j < ch; j++)
            for (int i = 0; i < cw; i++)
            {
                int k = (y0 + j) * stride + (x0 + i) * 3;
                on[j * cw + i] = Math.Abs(raw[k] - b) <= near && Math.Abs(raw[k + 1] - g) <= near && Math.Abs(raw[k + 2] - r) <= near;
            }
        var stack = new Stack<int>();
        for (int s = 0; s < on.Length; s++)
        {
            if (!on[s]) continue;
            int n = 0, l = cw, t = ch, rr = 0, bb = 0;
            stack.Push(s); on[s] = false;
            while (stack.Count > 0)
            {
                int p = stack.Pop(), px = p % cw, py = p / cw;
                n++; l = Math.Min(l, px); rr = Math.Max(rr, px); t = Math.Min(t, py); bb = Math.Max(bb, py);
                if (px > 0 && on[p - 1]) { on[p - 1] = false; stack.Push(p - 1); }
                if (px < cw - 1 && on[p + 1]) { on[p + 1] = false; stack.Push(p + 1); }
                if (py > 0 && on[p - cw]) { on[p - cw] = false; stack.Push(p - cw); }
                if (py < ch - 1 && on[p + cw]) { on[p + cw] = false; stack.Push(p + cw); }
            }
            if (n >= 20) res.Add(new((x0 + (l + rr + 1) / 2.0) / sx, (y0 + (t + bb + 1) / 2.0) / sy, (rr - l + 1) / sx, (bb - t + 1) / sy, (int)(n / sx / sy)));
            if (res.Count >= 2000) break;
        }
        return res.OrderBy(o => Math.Round(o.Y / 4)).ThenBy(o => o.X).ToList();
    }
}

/// <summary>Programs that worked, one for each kind of window, as plain files the owner can read or delete.</summary>
internal sealed class Programs(string folder)
{
    public static string Name(string exe, string title) => exe.ToLowerInvariant() + " " + Router.Key(Regex.Replace(title, @"[\d.,]+", " "));

    private string PathOf(string name) => Path.Combine(folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..16] + ".js");

    public string? Find(string name)
    {
        try { return File.Exists(PathOf(name)) ? string.Join('\n', File.ReadAllText(PathOf(name)).Split('\n').SkipWhile(l => l.StartsWith("// ", StringComparison.Ordinal))) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Keep(string name, string code, string outcome)
    {
        try { Directory.CreateDirectory(folder); File.WriteAllText(PathOf(name), $"// {Prompt.Quote(name, 100)}\n/* Last time {Native.Prefix(outcome.Replace("*/", ""), 250)} */\n{code}"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Native.Log("programs", e); }
    }
}
