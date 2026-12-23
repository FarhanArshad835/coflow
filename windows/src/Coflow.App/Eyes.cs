using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Coflow.Core;

namespace Coflow.App;

/// <summary>
/// Takes single pictures of the front window or its whole screen (the Windows twin of Look.swift). Nothing is recorded
/// and no picture is written to disk. Coflow's own pill asks Windows to leave it out of captures, and windows of
/// password apps are painted black.
/// </summary>
internal static class Eyes
{
    private static readonly Regex Secret = new(
        @"(?i)(1password|bitwarden|keepass|dashlane|lastpass|enpass|nordpass|protonpass|proton ?pass|keeper|roboform|credentialuibroker)",
        RegexOptions.CultureInvariant);

    /// <summary>Programs whose windows never go into a picture.</summary>
    public static bool IsSecret(string? exe) => exe is { Length: > 0 } && Secret.IsMatch(Path.GetFileName(exe));

    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out Native.RECT value, int size);
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    private static RectD ToRect(Native.RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    /// <summary>The window as it shows on screen, without the invisible resize border that GetWindowRect counts.</summary>
    public static RectD WindowArea(nint hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var r, Marshal.SizeOf<Native.RECT>()) == 0 && r.Right > r.Left) return ToRect(r);
        return ToRect(Native.Rect(hwnd));
    }

    /// <summary>The whole monitor that shows most of this window.</summary>
    public static RectD ScreenOf(nint hwnd)
    {
        var mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        return Native.GetMonitorInfoW(mon, ref info) ? ToRect(info.rcMonitor) : new RectD(0, 0, 1280, 800);
    }

    internal static RectD Intersect(RectD a, RectD b)
    {
        double x = Math.Max(a.MinX, b.MinX), y = Math.Max(a.MinY, b.MinY);
        double r = Math.Min(a.MaxX, b.MaxX), bt = Math.Min(a.MaxY, b.MaxY);
        return r > x && bt > y ? new RectD(x, y, r - x, bt - y) : RectD.Zero;
    }

    /// <summary>Visible top-level windows of password apps, anywhere on the desktop.</summary>
    private static List<RectD> SecretWindows()
    {
        var found = new List<RectD>();
        var names = new Dictionary<int, bool>();
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
            var pid = Native.Pid(h);
            if (!names.TryGetValue(pid, out var secret)) names[pid] = secret = IsSecret(Native.ExePath(pid));
            if (secret) found.Add(WindowArea(h));
            return true;
        }, 0);
        return found;
    }

    /// <summary>One picture of the front window, or of the whole screen it is on. Throws a <see cref="Miss"/> the AI can hear.</summary>
    /// <param name="behind">Draws the window itself, so nothing of the owner's windows that cover it is in the picture.</param>
    public static Glimpse Take(Front front, bool whole, bool behind = false)
    {
        if (whole && behind) throw new Miss("In the background I only look at the window I work in.");
        if (IsSecret(front.Exe)) throw new Miss("I never take pictures of password apps.");
        if (Native.IsIconic(front.Hwnd)) throw new Miss("That window is minimised.");
        var screen = ScreenOf(front.Hwnd);
        var area = whole ? screen : Intersect(WindowArea(front.Hwnd), screen);
        if (area.Width < 8 || area.Height < 8) throw new Miss("That window is not on a screen.");
        int w = (int)area.Width, h = (int)area.Height;
        try
        {
            using var full = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(full))
            {
                if (behind)
                {
                    using var own = Behind.Picture(front.Hwnd, area) ?? throw new Miss("This app gives no picture in the background. Use its controls.");
                    g.DrawImageUnscaled(own, 0, 0);
                }
                else g.CopyFromScreen((int)area.X, (int)area.Y, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
                if (!behind) foreach (var s in SecretWindows())
                {
                    var hide = Intersect(s, area);
                    if (hide.Width > 0) g.FillRectangle(Brushes.Black, (float)(hide.X - area.X), (float)(hide.Y - area.Y), (float)hide.Width, (float)hide.Height);
                }
            }
            var (sw, sh) = Glimpse.Size(area);
            using var small = new Bitmap(sw, sh, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(full, new Rectangle(0, 0, sw, sh));
            }
            var d = small.LockBits(new Rectangle(0, 0, sw, sh), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb); byte[] raw; int stride = d.Stride;
            try { raw = new byte[stride * sh]; System.Runtime.InteropServices.Marshal.Copy(d.Scan0, raw, 0, raw.Length); } finally { small.UnlockBits(d); }
            var measured = System.Threading.Tasks.Task.Run(() => Runner.Boards(raw, stride, sw, sh));
            var jpeg = Jpeg(small);
            return new Glimpse(jpeg, sw, sh, area, whole) { Measured = measured.Wait(120) ? measured.Result : "" };
        }
        catch (Miss) { throw; }
        catch (Exception e)
        {
            Native.Log("picture", e);
            throw new Miss("Windows did not give me a picture.");
        }
    }

    /// <summary>A plain copy of a part of the screen. It stays in memory for a moment and goes nowhere.</summary>
    public static Bitmap Copy(RectD area)
    {
        var b = new Bitmap(Math.Max(1, (int)area.Width), Math.Max(1, (int)area.Height), PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(b);
        g.CopyFromScreen((int)area.X, (int)area.Y, 0, 0, b.Size, CopyPixelOperation.SourceCopy);
        return b;
    }

    /// <summary>
    /// The middle of what is new around <paramref name="aim"/> since <paramref name="before"/> was taken: the thing that is being
    /// carried. Null when nothing is new there, or so much that the whole surface moved, as on a map.
    /// </summary>
    public static PointD? Carried(Bitmap before, RectD area, PointD start, PointD aim, double reach)
    {
        using var now = Copy(area);
        if (now.Size != before.Size) return null;
        const int Step = 3;
        var columns = new Dictionary<int, int>(); var rows = new Dictionary<int, int>();
        int changed = 0, looked = 0;
        var box = new Rectangle(0, 0, now.Width, now.Height);
        var p = before.LockBits(box, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb); var q = now.LockBits(box, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var a = new byte[p.Stride * p.Height]; var b = new byte[q.Stride * q.Height];
            System.Runtime.InteropServices.Marshal.Copy(p.Scan0, a, 0, a.Length); System.Runtime.InteropServices.Marshal.Copy(q.Scan0, b, 0, b.Length);
            for (int y = 0; y < now.Height; y += Step)
                for (int x = 0; x < now.Width; x += Step)
                {
                    double sx = area.X + x, sy = area.Y + y;
                    if (Math.Abs(sx - aim.X) > reach || Math.Abs(sy - aim.Y) > reach) continue;
                    // The gap it left behind is new as well, but it lies nearer to the start.
                    if (Math.Pow(sx - start.X, 2) + Math.Pow(sy - start.Y, 2) < Math.Pow(sx - aim.X, 2) + Math.Pow(sy - aim.Y, 2)) continue;
                    looked++;
                    int i = y * p.Stride + x * 3;
                    if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) < 90) continue;
                    changed++;
                    columns[x] = columns.GetValueOrDefault(x) + 1; rows[y] = rows.GetValueOrDefault(y) + 1;
                }
        }
        finally { before.UnlockBits(p); now.UnlockBits(q); }
        if (looked == 0 || changed < 25 || changed > looked * 0.45) return null;
        var xs = columns.Where(c => c.Value >= 4).Select(c => c.Key).ToList(); var ys = rows.Where(c => c.Value >= 4).Select(c => c.Key).ToList();
        if (xs.Count == 0 || ys.Count == 0) return null;
        return new PointD(area.X + (xs.Min() + xs.Max()) / 2.0, area.Y + (ys.Min() + ys.Max()) / 2.0);
    }

    /// <summary>True when this part of the screen no longer looks as it did.</summary>
    public static bool Moved(Bitmap before, RectD area, int least = 90)
    {
        using var now = Copy(area);
        if (now.Size != before.Size) return true;
        var box = new Rectangle(0, 0, now.Width, now.Height); var changed = 0;
        var p = before.LockBits(box, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb); var q = now.LockBits(box, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var a = new byte[p.Stride * p.Height]; var b = new byte[q.Stride * q.Height];
            System.Runtime.InteropServices.Marshal.Copy(p.Scan0, a, 0, a.Length); System.Runtime.InteropServices.Marshal.Copy(q.Scan0, b, 0, b.Length);
            for (int y = 0; y < now.Height; y += 4)
                for (int x = 0; x < now.Width; x += 4)
                {
                    int i = y * p.Stride + x * 3;
                    if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) > least && ++changed >= 12) return true;
                }
            return false;
        }
        finally { before.UnlockBits(p); now.UnlockBits(q); }
    }

    /// <summary>True when two pictures of the same place show something different, down to a tick in a small box. A blinking text cursor is less.</summary>
    public static bool Differs(Glimpse a, Glimpse b)
    {
        if (a.Area != b.Area || a.Width != b.Width || a.Height != b.Height) return true;
        try
        {
            using var ma = new MemoryStream(a.Jpeg); using var mb = new MemoryStream(b.Jpeg);
            using var x = new Bitmap(ma); using var y = new Bitmap(mb);
            return Apart(x, y, 90, 40);
        }
        catch (Exception e) { Native.Log("differs", e); return true; }
    }

    /// <summary>
    /// A new scene: a large part of the picture changed. A clock, a time counter or a button label changes a few hundred pixels
    /// and is no scene; a cut in a video, or a new slide, changes many thousands.
    /// </summary>
    public static bool NewScene(Glimpse a, Glimpse b)
    {
        if (a.Area != b.Area || a.Width != b.Width || a.Height != b.Height) return true;
        try
        {
            using var ma = new MemoryStream(a.Jpeg); using var mb = new MemoryStream(b.Jpeg);
            using var x = new Bitmap(ma); using var y = new Bitmap(mb);
            return Apart(x, y, 90, Math.Max(40, (int)(x.Width * x.Height * Watching.SceneShare)));
        }
        catch (Exception e) { Native.Log("scene", e); return true; }
    }

    /// <summary>True when at least <paramref name="most"/> pixels of two equally large pictures are further apart than <paramref name="far"/>.</summary>
    private static bool Apart(Bitmap x, Bitmap y, int far, int most)
    {
        var box = new Rectangle(0, 0, x.Width, x.Height);
        var p = x.LockBits(box, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb); var q = y.LockBits(box, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var a = new byte[p.Stride]; var b = new byte[q.Stride]; var changed = 0;
            for (int j = 0; j < box.Height; j++)
            {
                Marshal.Copy(p.Scan0 + j * p.Stride, a, 0, a.Length); Marshal.Copy(q.Scan0 + j * q.Stride, b, 0, b.Length);
                if (a.AsSpan().SequenceEqual(b)) continue;
                for (int i = 0; i < box.Width * 3; i += 3)
                    if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) > far && ++changed >= most) return true;
            }
            return false;
        }
        finally { x.UnlockBits(p); y.UnlockBits(q); }
    }

    /// <summary>True when the band across the window at this height still looks as it does in the picture.</summary>
    /// <param name="clicked">Places clicked since. What changed right there is the owner's own work and does not count.</param>
    public static bool SameRow(Glimpse seen, PointD place, IReadOnlyList<PointD> clicked)
    {
        try
        {
            const int Half = 14, W = 320, H = 8;
            var band = new RectD(seen.Area.X, Math.Max(seen.Area.MinY, place.Y - Half), seen.Area.Width, Half * 2);
            double sy = seen.Height / seen.Area.Height;
            using var ms = new MemoryStream(seen.Jpeg); using var full = new Bitmap(ms); using var live = Copy(band);
            Bitmap Small(Bitmap from, Rectangle part)
            {
                var small = new Bitmap(W, H, PixelFormat.Format24bppRgb);
                using var g = Graphics.FromImage(small);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                // Without this the edge is mixed with black.
                using var edge = new ImageAttributes(); edge.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                g.DrawImage(from, new Rectangle(0, 0, W, H), part.X, part.Y, part.Width, part.Height, GraphicsUnit.Pixel, edge);
                return small;
            }
            using var was = Small(full, new Rectangle(0, (int)Math.Round((band.Y - seen.Area.MinY) * sy), full.Width, (int)Math.Round(Half * 2 * sy)));
            using var now = Small(live, new Rectangle(0, 0, live.Width, live.Height));
            foreach (var c in clicked)
                if (Math.Abs(c.Y - place.Y) < Half + 26 && Math.Abs(c.X - place.X) > 26)
                {
                    var hide = new RectangleF((float)((c.X - 26 - band.X) * W / band.Width), 0, (float)(52 * W / band.Width), H);
                    using var a = Graphics.FromImage(was); using var b = Graphics.FromImage(now);
                    a.FillRectangle(Brushes.White, hide); b.FillRectangle(Brushes.White, hide);
                }
            if (Apart(was, now, 120, 25)) return false;
            return true;
        }
        catch (Exception e) { Native.Log("same row", e); return false; }
    }

    private static byte[] Jpeg(Bitmap image)
    {
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var options = new EncoderParameters(1);
        options.Param[0] = new EncoderParameter(Encoder.Quality, (long)Math.Round(Glimpse.Quality * 100));
        using var ms = new MemoryStream();
        image.Save(ms, codec, options);
        return ms.ToArray();
    }

    /// <summary>The program whose window shows at this point. Coflow's own windows count as covering it.</summary>
    public static int Owner(PointD p)
    {
        var hwnd = Native.WindowFromPoint(new Native.POINT { X = (int)Math.Round(p.X), Y = (int)Math.Round(p.Y) });
        if (hwnd == 0) return 0;
        var root = Native.GetAncestor(hwnd, Native.GA_ROOT);
        return Native.Pid(root != 0 ? root : hwnd);
    }
}
