using System.Runtime.InteropServices;
using System.Windows.Threading;
using static OsmoDive.App.Native;

namespace OsmoDive.App;

/// <summary>
/// Low-level keyboard and mouse hooks on their own thread with its own message loop, so a busy UI thread never delays
/// the owner's typing (Windows drops hooks that answer slowly). Events go to the UI thread through the dispatcher.
/// Hold the talk key to speak. Any other real key or click means the owner took over.
/// </summary>
internal sealed class Hooks : IDisposable
{
    private readonly Dispatcher ui;
    private readonly Thread thread;
    private uint threadId;
    private nint keyboard, mouse, foreground;
    // Kept in fields: the garbage collector must not free a callback Windows still calls.
    private HookProc? keyProc, mouseProc;
    private WinEventProc? frontProc;
    private volatile uint talkKey;
    private bool holding, alone;

    /// <summary>The talk key went down (true) or up (false). False with alone=false means another key joined it.</summary>
    public event Action<bool, bool>? Talk;
    /// <summary>A real key or click by the owner. True for Escape.</summary>
    public event Action<bool>? Touched;
    /// <summary>A window of another app came to the front.</summary>
    public event Action<nint>? Front;

    public const uint RightCtrl = 0xA3, RightAlt = 0xA5;

    public Hooks(Dispatcher ui, string hotkey)
    {
        this.ui = ui;
        SetKey(hotkey);
        thread = new Thread(Loop) { IsBackground = true, Name = "OsmoDive hooks" };
        thread.Start();
    }

    public void SetKey(string hotkey) => talkKey = hotkey == "rightalt" ? RightAlt : RightCtrl;

    private void Loop()
    {
        threadId = GetCurrentThreadId();
        keyProc = OnKey; mouseProc = OnMouse; frontProc = OnFront;
        var module = GetModuleHandleW(null);
        keyboard = SetWindowsHookExW(WH_KEYBOARD_LL, keyProc, module, 0);
        mouse = SetWindowsHookExW(WH_MOUSE_LL, mouseProc, module, 0);
        foreground = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, frontProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        while (GetMessageW(out var msg, 0, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessageW(ref msg); }
        if (keyboard != 0) UnhookWindowsHookEx(keyboard);
        if (mouse != 0) UnhookWindowsHookEx(mouse);
        if (foreground != 0) UnhookWinEvent(foreground);
    }

    private void Post(Action a) => ui.BeginInvoke(a, DispatcherPriority.Input);

    private static bool IsModifier(uint vk) => vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C or 0x14;

    private nint OnKey(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            var msg = (int)wParam;
            var down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
            var up = msg is WM_KEYUP or WM_SYSKEYUP;
            // OsmoDive's own typing, and keys sent by any other program (dictation, remote tools), are not the owner.
            if ((k.flags & LLKHF_INJECTED) == 0)
            {
                if (k.vkCode == talkKey)
                {
                    if (down && !holding) { holding = true; alone = true; Post(() => Talk?.Invoke(true, true)); }
                    else if (up && holding)
                    {
                        holding = false;
                        var only = alone;
                        // Releasing right Alt alone opens the menu bar in many apps. A blank key in between stops that.
                        if (talkKey == RightAlt) Input.Blank();
                        Post(() => Talk?.Invoke(false, only));
                    }
                }
                else if (down)
                {
                    // Ctrl+C while holding right Ctrl is a shortcut, not talk.
                    if (holding) alone = false;
                    // Typing in OsmoDive's own box or settings is not a takeover.
                    else if (!IsModifier(k.vkCode) && Pid(GetForegroundWindow()) != Environment.ProcessId)
                    {
                        var escape = k.vkCode == 0x1B;
                        Post(() => Touched?.Invoke(escape));
                    }
                }
            }
        }
        return CallNextHookEx(keyboard, code, wParam, lParam);
    }

    private nint OnMouse(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && (int)wParam is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN)
        {
            var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            if ((m.flags & LLMHF_INJECTED) == 0)
            {
                // A click on OsmoDive's own windows (the settings, the typed box, the Yes button) is not a takeover.
                var hit = GetAncestor(WindowFromPoint(m.pt), 2);
                if (Pid(hit) != Environment.ProcessId) Post(() => Touched?.Invoke(false));
            }
        }
        return CallNextHookEx(mouse, code, wParam, lParam);
    }

    private void OnFront(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd != 0 && Pid(hwnd) != Environment.ProcessId) Post(() => Front?.Invoke(hwnd));
    }

    public void Dispose()
    {
        if (threadId != 0) PostThreadMessageW(threadId, WM_QUIT, 0, 0);
    }
}
