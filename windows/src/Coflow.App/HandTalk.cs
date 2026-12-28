using System.Runtime.InteropServices;
using Coflow.Core;
using static Coflow.App.Native;

namespace Coflow.App;

/// <summary>
/// For the practice window, where the Coflow that listens is another program: holds that program's talk key down while the
/// owner speaks, and lets go when they have finished. The key always comes up again.
/// </summary>
internal sealed class HandTalk : IDisposable
{
    private readonly object door = new();
    private readonly Mic mic = new(); private readonly ushort key; private readonly Action<bool> talking;
    private TalkEnd? end; private bool down, gone;

    public HandTalk(Action<bool> talking, Settings s) { this.talking = talking; key = (ushort)Desktop.Talk(s.Hotkey).Vk; mic.DeviceId = s.MicDevice; mic.Level += Hear; }

    /// <summary>The sign: start, or finish when it already listens. On a worker thread.</summary>
    public void Sign()
    {
        lock (door) { if (gone) return; if (down) { Release(); return; } }
        // Without a microphone nobody would let go of the key.
        if (!mic.Begin()) { AppLog.Info("hand", "the call sign found no microphone"); return; }
        lock (door)
        {
            if (gone || down) return;
            end = new TalkEnd(); down = true; talking(true); Press(false);
        }
    }

    private void Hear(double seconds, double level)
    {
        lock (door) if (down && end?.Hear(seconds, level) is TalkEnd.Verdict.Done or TalkEnd.Verdict.Nothing) Release();
    }

    /// <summary>Under the door.</summary>
    private void Release()
    {
        down = false; talking(false); end = null; Press(true);
        // Not from the microphone's own thread: closing it waits for that thread.
        _ = Task.Run(mic.Abort);
    }

    /// <summary>Not marked as Coflow's own typing: the other program must take it for the owner's key.</summary>
    private void Press(bool up)
    {
        uint extended = key is 0xA3 or 0xA5 ? 1u : 0;
        var one = new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = key, dwFlags = (up ? KEYEVENTF_KEYUP : 0) | extended } } };
        SendInput(1, [one], Marshal.SizeOf<INPUT>());
    }

    public void Dispose() { lock (door) { gone = true; if (down) Release(); } _ = Task.Run(() => { try { mic.Dispose(); } catch (Exception e) { Log("hand talk", e); } }); }
}
