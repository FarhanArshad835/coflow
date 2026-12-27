using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Coflow.App;

/// <summary>
/// The click you cannot feel in the air, as a short soft tick. Click, letting go after a drag, and right-click sound different,
/// so the ear knows what happened. The sound path stays open while the hand mouse runs: speakers and earphones fall asleep,
/// and a tick shorter than their waking up would never be heard.
/// </summary>
internal sealed class HandSound : IDisposable
{
    private const int Rate = 48000;
    public static readonly float[] Click = Ticks((0, 1700, 0.4)), LetGo = Ticks((0, 1050, 0.3)), Right = Ticks((0, 1300, 0.35), (0.075, 2000, 0.35));

    private readonly object door = new();
    private WasapiOut? output; private readonly Source source = new(); private bool gone; private long retry;

    /// <summary>Why there is no sound, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>Opens the way to the speakers. Never throws: a PC without speakers can still use the hand mouse.</summary>
    public void Open()
    {
        lock (door)
        {
            if (gone || output is not null) return;
            retry = Environment.TickCount64;
            try
            {
                var o = new WasapiOut(AudioClientShareMode.Shared, true, 15);
                o.PlaybackStopped += (_, e) => { if (e.Exception is { } x) Native.Log("hand sound", x); lock (door) if (output == o) output = null; try { o.Dispose(); } catch (Exception) { } };
                o.Init(source); o.Play(); output = o; Problem = null;
            }
            catch (Exception e) { Problem = e.Message; Native.Log("hand sound", e); }
        }
    }

    public void Play(float[] tick)
    {
        source.Start(tick);
        // The earphones were unplugged or the speakers changed: open the new ones, off this thread, and not over and over.
        if (output is null && Environment.TickCount64 - retry > 1000) ThreadPool.UnsafeQueueUserWorkItem(_ => Open(), null);
    }

    public void Dispose()
    {
        WasapiOut? o; lock (door) { gone = true; o = output; output = null; }
        try { o?.Stop(); o?.Dispose(); } catch (Exception) { }
    }

    /// <summary>Silence that never ends, with ticks in it.</summary>
    private sealed class Source : IWaveProvider
    {
        private float[]? now; private int at; private readonly object door = new();
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);
        public void Start(float[] tick) { lock (door) { now = tick; at = 0; } }

        public int Read(Span<byte> buffer)
        {
            var to = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(buffer);
            lock (door)
                for (var i = 0; i + 1 < to.Length; i += 2) { var v = now is { } t && at < t.Length ? t[at++] : 0f; to[i] = to[i + 1] = v; }
            return buffer.Length;
        }
        public int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    }

    private static float[] Ticks(params (double At, double Pitch, double Loud)[] ticks)
    {
        var n = (int)((ticks.Max(t => t.At) + 0.09) * Rate); var wave = new float[n];
        for (var i = 0; i < n; i++)
            foreach (var (at, pitch, loud) in ticks)
            {
                var s = (double)i / Rate - at; if (s < 0) continue;
                // A quick rise keeps it from crackling. The lower second tone makes it sound like a key and not like a beep.
                wave[i] += (float)(loud * Math.Min(1, s / 0.001) * Math.Exp(-s / 0.014) * (0.65 * Math.Sin(2 * Math.PI * pitch * s) + 0.35 * Math.Sin(2 * Math.PI * pitch * 0.42 * s)));
            }
        return wave;
    }
}
