using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OsmoDive.Core;

namespace OsmoDive.App;

/// <summary>
/// Hands for a window behind the owner's: it gets messages of its own, so the real mouse, keyboard and front window stay
/// with the owner. Browsers, Electron and classic Windows apps take these. Some newer apps only take UI Automation.
/// </summary>
internal static class Behind
{
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint hwnd, ref Native.POINT p);
    [DllImport("user32.dll")] private static extern nint ChildWindowFromPointEx(nint parent, Native.POINT p, uint flags);
    [DllImport("user32.dll")] private static extern nint GetLastActivePopup(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO { public int Size; public uint Flags; public nint Active, Focus, Capture, Menu, MoveSize, Caret; public Native.RECT Box; }

    private const long NoActivate = 0x08000000;
    private const uint WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_MOUSEWHEEL = 0x20A, WM_CHAR = 0x102;
    private const int SW_SHOWNOACTIVATE = 4;

    private static bool PostMessageW(nint hwnd, uint msg, nint w, nint l) => Native.PostMessageW(hwnd, msg, w, l);

    private static readonly object gate = new();
    /// <summary>Windows that must not come forward right now, and how many steps hold them.</summary>
    private static readonly Dictionary<nint, int> held = new();

    static Behind() => AppDomain.CurrentDomain.ProcessExit += (_, _) => { lock (gate) foreach (var h in held.Keys) Flag(h, false); };

    private static void Flag(nint hwnd, bool on)
    {
        var style = (long)Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, (nint)(on ? style | NoActivate : style & ~NoActivate));
    }

    /// <summary>
    /// Runs a UI Automation action that would bring the window forward, and keeps it where it is. The window cannot be
    /// activated for that moment only. Run it on a worker thread.
    /// </summary>
    public static T Stay<T>(nint hwnd, Func<T> act)
    {
        var user = Native.GetForegroundWindow();
        if (user == hwnd) return act();
        var touches = Input.Touches;
        lock (gate)
        {
            // A window that never activates by itself keeps its own flag.
            if (held.TryGetValue(hwnd, out var n)) held[hwnd] = n + 1;
            else if (((long)Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE) & NoActivate) == 0) { held[hwnd] = 1; Flag(hwnd, true); }
        }
        try
        {
            var result = act();
            // The app comes forward a moment after the action, not during it.
            Thread.Sleep(80);
            return result;
        }
        finally
        {
            lock (gate)
                if (held.TryGetValue(hwnd, out var n)) { if (n > 1) held[hwnd] = n - 1; else { held.Remove(hwnd); Flag(hwnd, false); } }
            if (Input.Touches == touches) GiveBack(user, hwnd);
        }
    }

    /// <summary>Puts the owner's window back in front when <paramref name="hwnd"/> took its place.</summary>
    public static void GiveBack(nint user, nint hwnd)
    {
        if (user != 0 && user != hwnd && Native.IsWindow(user) && Native.GetForegroundWindow() == hwnd) Native.Raise(user);
    }

    /// <summary>A dialog the window waits for, or the window itself.</summary>
    public static nint Top(nint hwnd)
    {
        var p = GetLastActivePopup(hwnd);
        return p != 0 && p != hwnd && Native.IsWindowVisible(p) && IsWindowEnabled(p) && Native.Pid(p) == Native.Pid(hwnd) ? p : hwnd;
    }

    /// <summary>A minimized window has no controls to read. It opens again just under the owner's window.</summary>
    public static void Unfold(nint hwnd)
    {
        if (!Native.IsIconic(hwnd)) return;
        var user = Native.GetForegroundWindow();
        Native.ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        if (user != 0 && user != hwnd) Native.SetWindowPos(hwnd, user, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    private static nint Pack(int low, int high) => (high << 16) | (low & 0xFFFF);

    private static (nint Hwnd, Native.POINT At) Child(nint hwnd, PointD at)
    {
        for (int n = 0; ; n++)
        {
            var p = new Native.POINT { X = (int)Math.Round(at.X), Y = (int)Math.Round(at.Y) };
            ScreenToClient(hwnd, ref p);
            // 3: skip hidden and disabled children.
            var inner = n < 20 ? ChildWindowFromPointEx(hwnd, p, 3) : 0;
            if (inner == 0 || inner == hwnd) return (hwnd, p);
            hwnd = inner;
        }
    }

    public static void Click(nint hwnd, PointD at)
    {
        var (child, p) = Child(hwnd, at);
        var where = Pack(p.X, p.Y);
        PostMessageW(child, WM_MOUSEMOVE, 0, where);
        PostMessageW(child, WM_LBUTTONDOWN, 1, where);
        Thread.Sleep(30);
        PostMessageW(child, WM_LBUTTONUP, 0, where);
    }

    public static void Wheel(nint hwnd, PointD at, int lines)
    {
        var (child, _) = Child(hwnd, at);
        // A notch is 120 and scrolls three lines. Up is positive.
        foreach (var delta in Quietly.Notches(lines)) { PostMessageW(child, WM_MOUSEWHEEL, Pack(0, delta), Pack((int)at.X, (int)at.Y)); Thread.Sleep(8); }
    }

    /// <summary>The part of the window that takes keys.</summary>
    private static nint KeysTo(nint hwnd)
    {
        var info = new GUITHREADINFO { Size = Marshal.SizeOf<GUITHREADINFO>() };
        if (GetGUIThreadInfo(Native.GetWindowThreadProcessId(hwnd, out _), ref info) && info.Focus != 0 && Native.GetAncestor(info.Focus, Native.GA_ROOT) == hwnd) return info.Focus;
        var r = Native.Rect(hwnd);
        return Child(hwnd, new PointD((r.Left + r.Right) / 2.0, (r.Top + r.Bottom) / 2.0)).Hwnd;
    }

    public static void Key(nint hwnd, int vk)
    {
        var to = KeysTo(hwnd);
        // Arrows, Home, End, Page keys and Delete carry the extended bit.
        nint scan = (nint)(((long)Native.MapVirtualKeyW((uint)vk, 0) << 16) | (vk is >= 0x21 and <= 0x28 or 0x2E ? 1L << 24 : 0) | 1);
        PostMessageW(to, (uint)Native.WM_KEYDOWN, vk, scan);
        Thread.Sleep(15);
        PostMessageW(to, (uint)Native.WM_KEYUP, vk, scan | unchecked((nint)0xC0000000));
    }

    public static void Text(nint hwnd, string text, Action stillOk)
    {
        int n = 0;
        foreach (var c in text.Replace("\r\n", "\n"))
        {
            if (n++ % 20 == 0) { stillOk(); Thread.Sleep(8); }
            if (c == '\n') Key(hwnd, 0x0D); else PostMessageW(KeysTo(hwnd), WM_CHAR, c, 1);
        }
    }

    /// <summary>A picture of the window itself, also when it is covered. Null when the app does not draw one.</summary>
    public static Bitmap? Picture(nint hwnd, RectD area)
    {
        var r = Native.Rect(hwnd);
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w < 8 || h < 8) return null;
        using var all = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(all))
        {
            var dc = g.GetHdc();
            // 2: also what the graphics card draws.
            try { if (!PrintWindow(hwnd, dc, 2)) return null; } finally { g.ReleaseHdc(dc); }
        }
        var first = all.GetPixel(w / 2, h / 2);
        var plain = true;
        for (int y = h / 20; y < h && plain; y += Math.Max(1, h / 20)) for (int x = w / 20; x < w && plain; x += Math.Max(1, w / 20)) plain = all.GetPixel(x, y) == first;
        if (plain) return null;
        var part = new Bitmap((int)area.Width, (int)area.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(part)) g.DrawImageUnscaled(all, r.Left - (int)area.X, r.Top - (int)area.Y);
        return part;
    }
}
