using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Coflow.App;

/// <summary>
/// The touch you cannot feel in the air, as sound. A pinch, picking up, putting down and right-click each have their own, and
/// holding climbs until the menu opens. It comes from the side of the desktop where the pointer is. The sound path stays open
/// while the hand mouse runs: speakers and earphones fall asleep, and a short sound would be over before they wake.
/// </summary>
internal sealed class HandSound : IDisposable
{
    private HandSynth.Set set = HandSynth.Make(null); private string style = HandSynth.Names[0]; private int turn;
    /// <summary>One of HandSynth.Names.</summary>
    public string Style { get => style; set { if (value == style || !HandSynth.Names.Contains(value)) return; style = value; set = HandSynth.Make(value); } }

    /// <summary>Side: -1 is the left end of the desktop, 1 the right.</summary>
    public void Pinch(double side = 0) => Play(set.Pinch[turn++ % set.Pinch.Length], side);
    public void Hold(double side = 0) => Play(set.Hold, side, holds: true);
    /// <summary>The hold ended early: it fades away and does not break off.</summary>
    public void HoldOff() => source.Fade();
    public void Menu(double side = 0) { source.Fade(); Play(set.Menu, side); }
    public void Lift(double side = 0) { source.Fade(); Play(set.Lift, side); }
    public void Drop(double side = 0) => Play(set.Drop, side);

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

    private void Play(float[] sound, double side, bool holds = false)
    {
        source.Start(sound, side, holds);
        // The earphones were unplugged or the speakers changed: open the new ones, off this thread, and not over and over.
        if (output is null && Environment.TickCount64 - retry > 1000) ThreadPool.UnsafeQueueUserWorkItem(_ => Open(), null);
    }

    public void Dispose()
    {
        WasapiOut? o; lock (door) { gone = true; o = output; output = null; }
        try { o?.Stop(); o?.Dispose(); } catch (Exception) { }
    }

    /// <summary>Silence that never ends, with sounds in it. Several may ring at once, so a quick double click is not cut short.</summary>
    private sealed class Source : IWaveProvider
    {
        private sealed class Voice { public required float[] Sound; public float Left, Right, Gain = 1, Step; public int At; public bool Holds; }
        private readonly List<Voice> voices = new(); private readonly object door = new();
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(HandSynth.Rate, 2);

        public void Start(float[] sound, double side, bool holds)
        {
            // Gently: the other ear always hears it too.
            var pan = (float)(0.35 * Math.Clamp(side, -1, 1));
            lock (door) { if (voices.Count > 7) voices.RemoveAt(0); voices.Add(new() { Sound = sound, Left = 1 - Math.Max(0, pan), Right = 1 + Math.Min(0, pan), Holds = holds }); }
        }
        public void Fade() { lock (door) foreach (var v in voices) if (v.Holds) v.Step = 1f / (0.05f * HandSynth.Rate); }

        public int Read(Span<byte> buffer)
        {
            var to = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(buffer); to.Clear();
            lock (door)
            {
                foreach (var v in voices)
                    for (var i = 0; i + 1 < to.Length && v.At + 1 < v.Sound.Length && v.Gain > 0; i += 2, v.At += 2, v.Gain -= v.Step)
                    { to[i] += v.Sound[v.At] * v.Left * v.Gain; to[i + 1] += v.Sound[v.At + 1] * v.Right * v.Gain; }
                voices.RemoveAll(v => v.At + 1 >= v.Sound.Length || v.Gain <= 0);
            }
            for (var i = 0; i < to.Length; i++) to[i] = Math.Clamp(to[i], -1, 1);
            return buffer.Length;
        }
        public int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    }
}
