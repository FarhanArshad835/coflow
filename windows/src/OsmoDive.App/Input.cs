using System.Runtime.InteropServices;
using OsmoDive.Core;
using static OsmoDive.App.Native;

namespace OsmoDive.App;

/// <summary>The only place that creates mouse and keyboard events (the Windows twin of Input.swift). Points are physical pixels.</summary>
internal static class Input
{
    /// <summary>Marks OsmoDive's own events. The hooks also skip every injected event, so dictation tools never count as the owner.</summary>
    public static readonly nint Tag = (nint)0x05D1_7E00;

    public static PointD Pointer => GetCursorPos(out var p) ? new PointD(p.X, p.Y) : new PointD(0, 0);

    private static void Send(params INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        // UIPI blocks input to apps that run as administrator without an error, so that case is checked before any step.
        if (sent != inputs.Length) throw new DiveError("Windows refused the input event.");
    }

    private static INPUT Mouse(uint flags, int dx = 0, int dy = 0, int data = 0) => new()
    {
        type = INPUT_MOUSE,
        u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = Tag } },
    };

    private static INPUT Key(ushort vk, bool up, ushort scan = 0, uint extra = 0) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = (up ? KEYEVENTF_KEYUP : 0) | extra, dwExtraInfo = Tag } },
    };

    /// <summary>A move to a desktop point. Absolute input is 0 to 65535 across the whole virtual desktop.</summary>
    private static INPUT MoveTo(PointD p)
    {
        double vx = GetSystemMetrics(SM_XVIRTUALSCREEN), vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        double vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN) - 1), vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN) - 1);
        var x = (int)Math.Round((p.X - vx) * 65535 / vw);
        var y = (int)Math.Round((p.Y - vy) * 65535 / vh);
        return Mouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, x, y);
    }

    public static void Click(PointD p, int count = 1, bool right = false)
    {
        var (down, up) = right ? (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP) : (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP);
        var list = new List<INPUT> { MoveTo(p) };
        for (int n = 0; n < Math.Max(1, count); n++) { list.Add(Mouse(down)); list.Add(Mouse(up)); }
        Send(list.ToArray());
    }

    // ---- keys --------------------------------------------------------------------------------------------------

    private static readonly Dictionary<string, ushort> Named = new()
    {
        ["ctrl"] = 0x11, ["alt"] = 0x12, ["shift"] = 0x10, ["win"] = 0x5B,
        ["return"] = 0x0D, ["tab"] = 0x09, ["space"] = 0x20, ["delete"] = 0x08, ["escape"] = 0x1B, ["forwarddelete"] = 0x2E,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pagedown"] = 0x22,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
    };

    /// <summary>US layout codes, used only when the owner's layout has no key for the character.</summary>
    private static readonly Dictionary<char, ushort> Oem = new()
    {
        ['='] = 0xBB, ['-'] = 0xBD, [']'] = 0xDD, ['['] = 0xDB, ['\''] = 0xDE, [';'] = 0xBA, [','] = 0xBC, ['/'] = 0xBF, ['.'] = 0xBE, ['\\'] = 0xDC, ['`'] = 0xC0,
    };

    // Arrows, Home, End, Page Up, Page Down, Insert, Delete and the Windows key sit on the extended part of the keyboard.
    private static readonly HashSet<ushort> Extended = new() { 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B };

    public static ushort Code(string name)
    {
        if (Named.TryGetValue(name, out var vk)) return vk;
        if (name.Length >= 2 && name[0] == 'f' && int.TryParse(name[1..], out var f) && f is >= 1 and <= 12) return (ushort)(0x70 + f - 1);
        if (name.Length == 1)
        {
            var c = name[0];
            if (c is >= 'a' and <= 'z') return (ushort)char.ToUpperInvariant(c);
            if (c is >= '0' and <= '9') return c;
            var scan = VkKeyScanW(c);
            if (scan != -1) return (ushort)(scan & 0xFF);
            if (Oem.TryGetValue(c, out var oem)) return oem;
        }
        throw new DiveError("Unknown key.");
    }

    private static INPUT Press(ushort vk, bool up)
    {
        var scan = (ushort)MapVirtualKeyW(vk, 0);
        return Key(vk, up, scan, Extended.Contains(vk) ? KEYEVENTF_EXTENDEDKEY : 0);
    }

    /// <summary>A key with its modifiers, from Core key names: modifiers first, the key last.</summary>
    public static void Keys(IReadOnlyList<string> keys)
    {
        if (keys.Count == 0) throw new DiveError("Unknown key.");
        var codes = keys.Select(Code).ToList();
        var list = new List<INPUT>();
        foreach (var c in codes) list.Add(Press(c, false));
        for (int i = codes.Count - 1; i >= 0; i--) list.Add(Press(codes[i], true));
        Send(list.ToArray());
    }

    /// <summary>
    /// Types text as Unicode characters, so the keyboard layout does not matter. Line breaks and tabs are real keys, and the caller checks focus after each one.
    /// Small groups keep it fast and let a stop land between them.
    /// </summary>
    public static async Task Type(string text, Action stillOk, Func<Task> afterKey, CancellationToken token)
    {
        var group = new List<INPUT>();
        void Flush()
        {
            if (group.Count == 0) return;
            stillOk();
            Send(group.ToArray());
            group.Clear();
        }
        var units = text.Replace("\r\n", "\n");
        foreach (var c in units)
        {
            if (group.Count >= 32) { Flush(); await Task.Delay(4, token); }
            // Enter and Tab can move focus, so each one goes out alone and the focus is read again before more text follows.
            if (c is '\n' or '\r' or '\t')
            {
                var vk = c == '\t' ? (ushort)0x09 : (ushort)0x0D;
                group.Add(Press(vk, false)); group.Add(Press(vk, true));
                Flush();
                token.ThrowIfCancellationRequested();
                await afterKey();
                continue;
            }
            group.Add(Key(0, false, c, KEYEVENTF_UNICODE));
            group.Add(Key(0, true, c, KEYEVENTF_UNICODE));
        }
        token.ThrowIfCancellationRequested();
        Flush();
    }

    /// <summary>A key no app uses. Pressed while right Alt is held, so its release does not open the app's menu.</summary>
    public static void Blank()
    {
        try { Send(Key(0xE8, false), Key(0xE8, true)); } catch (DiveError) { }
    }

    // ---- scrolling ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Moves the pointer into the window, so the wheel reaches it. Returns where the pointer was and where it went, or
    /// null when it was inside already and did not move.
    /// </summary>
    public static (PointD Home, PointD At)? Aim(RectD window)
    {
        if (window.Width <= 0 || window.Height <= 0 || window.Width > 1e5) return null;
        var home = Pointer;
        if (window.Contains(home)) return null;
        var at = new PointD(window.X + window.Width / 2, window.Y + window.Height / 2);
        Send(MoveTo(at));
        return (home, at);
    }

    /// <summary>
    /// Positive lines scroll down. Windows counts 120 per wheel notch and scrolls three lines per notch by default,
    /// so one line is 40. Most apps take part notches; old ones wait until 120 add up.
    /// The wheel goes to the window under the pointer, so the pointer visits the window and then goes back where the
    /// owner left it. Each move and wheel go out in order in one input stream, so the wheel lands before the move back.
    /// If the owner moved the mouse meanwhile, it stays where they put it.
    /// </summary>
    public static async Task Scroll(int lines, RectD window, CancellationToken token)
    {
        var aimed = Aim(window);
        try
        {
            var left = lines;
            while (left != 0)
            {
                token.ThrowIfCancellationRequested();
                var part = Math.Clamp(left, -6, 6);
                Send(Mouse(MOUSEEVENTF_WHEEL, data: -part * 40));
                left -= part;
                if (left != 0) await Task.Delay(8, token);
            }
        }
        finally
        {
            if (aimed is { } a)
            {
                var now = Pointer;
                if (Math.Abs(now.X - a.At.X) <= 2 && Math.Abs(now.Y - a.At.Y) <= 2)
                    try { Send(MoveTo(a.Home)); } catch (DiveError) { }
            }
        }
    }
}
