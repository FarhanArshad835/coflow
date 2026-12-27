using System.IO;
using System.Runtime.InteropServices;

namespace Coflow.App;

/// <summary>
/// The click you cannot feel in the air, as a short soft tick. Down, up after holding, and right-click sound different, so the
/// ear knows what happened. Made here from numbers: no files. Plays without waiting, so it never slows the pointer.
/// </summary>
internal static class HandSound
{
    private const int Rate = 44100;
    private const uint Async = 0x1, NoDefault = 0x2, Memory = 0x4;
    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")] private static extern bool PlaySound(nint sound, nint module, uint flags);

    public static readonly byte[] DownWave = Wave((0, 1900, 0.34)), UpWave = Wave((0, 1250, 0.2)), RightWave = Wave((0, 1500, 0.3), (0.055, 2100, 0.3));
    // Windows reads the sound while it plays, so its memory must never move.
    private static readonly nint down = Pin(DownWave), up = Pin(UpWave), right = Pin(RightWave);

    public static bool Down() => Play(down);
    public static bool Up() => Play(up);
    public static bool Right() => Play(right);

    private static nint Pin(byte[] wave) => GCHandle.Alloc(wave, GCHandleType.Pinned).AddrOfPinnedObject();
    private static bool Play(nint sound)
    {
        try { return PlaySound(sound, 0, Memory | Async | NoDefault); }
        catch (Exception e) { Native.Log("hand sound", e); return false; }
    }

    /// <summary>Ticks as a mono 16-bit wave. Each starts at once and is gone after about 25 ms.</summary>
    private static byte[] Wave(params (double At, double Pitch, double Loud)[] ticks)
    {
        var n = (int)((ticks.Max(t => t.At) + 0.045) * Rate); var stream = new MemoryStream(); var w = new BinaryWriter(stream);
        w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(n * 2);
        for (var i = 0; i < n; i++)
        {
            double t = (double)i / Rate, v = 0;
            foreach (var (at, pitch, loud) in ticks)
            {
                var s = t - at; if (s < 0) continue;
                // A quick rise keeps it from crackling. The lower second tone makes it sound like a key and not like a beep.
                v += loud * Math.Min(1, s / 0.0012) * Math.Exp(-s / 0.006) * (0.7 * Math.Sin(2 * Math.PI * pitch * s) + 0.3 * Math.Sin(2 * Math.PI * pitch * 0.42 * s));
            }
            w.Write((short)(Math.Clamp(v, -1, 1) * 32000));
        }
        return stream.ToArray();
    }
}
