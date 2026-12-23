using NAudio.CoreAudioApi;
using NAudio.Wave;
using Coflow.Core;

namespace Coflow.App;

/// <summary>
/// Records what the PC plays (the sound of a video), never the microphone. Only while a request watches a video; the sound
/// stays in memory, is turned into text on this PC and is then dropped.
/// </summary>
internal sealed class Ears : IDisposable
{
    /// <summary>One recording: its format, its sound as one channel on the real clock, and when it was last loud.</summary>
    private sealed class Track(int rate, int channels, bool floats)
    {
        public readonly int Rate = rate, Channels = Math.Max(1, channels);
        public readonly bool Floats = floats;
        public readonly List<float> Mono = new();
        public double LastLoud;
        public bool EverLoud;
    }

    private readonly WasapiLoopbackCapture capture;
    private readonly Track all;
    private WasapiRecorder? recorder;
    private Track? own;
    private bool disposed;
    private readonly object gate = new();
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>
    /// The program's own sound once it has made any, else all the PC plays. Its own leaves out a call or another video in
    /// another program; all the PC plays still works for an app whose sound comes from a process of another tree.
    /// </summary>
    private Track Use => own is { EverLoud: true } o ? o : all;

    private static readonly Dictionary<string, (long At, bool Is)> sounding = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a program plays sound now, by its Windows audio sessions. A browser's window title does not say so (only its tab does),
    /// so this is how a video is known to play, and to have stopped. Asked at most once a second for each program.
    /// </summary>
    public static bool Sounding(string exe)
    {
        lock (sounding)
            if (sounding.TryGetValue(exe, out var known) && Environment.TickCount64 - known.At < 1000) return known.Is;
        var found = false;
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var device = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var sessions = device.AudioSessionManager.Sessions;
            for (var i = 0; i < sessions.Count && !found; i++)
            {
                var s = sessions[i];
                if (s.State != NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive) continue;
                try { using var p = System.Diagnostics.Process.GetProcessById((int)s.GetProcessID); found = exe.Equals(p.ProcessName + ".exe", StringComparison.OrdinalIgnoreCase); }
                catch (ArgumentException) { }
            }
        }
        catch (Exception e) { Native.Log("sound", e); }
        lock (sounding) sounding[exe] = (Environment.TickCount64, found);
        return found;
    }

    /// <param name="processId">The program that shows the video: its sound, with its child processes', is recorded apart too.</param>
    public Ears(int processId = 0)
    {
        capture = new WasapiLoopbackCapture();
        var f = capture.WaveFormat;
        var floats = f.Encoding == WaveFormatEncoding.IeeeFloat || (f is WaveFormatExtensible x && x.SubFormat == AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);
        if (!floats && f.BitsPerSample != 16) throw new NotSupportedException($"sound format {f.Encoding} {f.BitsPerSample} bit");
        all = new Track(f.SampleRate, f.Channels, floats);
        capture.DataAvailable += (_, e) => Take(all, e.Buffer.AsSpan(0, e.BytesRecorded));
        capture.StartRecording();
        // A program's own sound needs Windows 10 2004 or later.
        if (processId > 0 && Environment.OSVersion.Version.Build >= 19041) _ = Own((uint)processId);
    }

    private async Task Own(uint processId)
    {
        try
        {
            var r = await new WasapiRecorderBuilder().WithProcessLoopback(processId, ProcessLoopbackMode.IncludeTargetProcessTree).WithFormat(new WaveFormat(44100, 16, 2)).BuildAsync();
            var t = new Track(44100, 2, false);
            r.DataAvailable += (buffer, _, _, _) => Take(t, buffer);
            lock (gate)
            {
                if (disposed) { r.Dispose(); return; }
                own = t; recorder = r;
            }
            r.StartRecording();
        }
        catch (Exception e) { Native.Log("ears own", e); }
    }

    private void Take(Track t, ReadOnlySpan<byte> buffer)
    {
        int size = t.Floats ? 4 : 2, frame = size * t.Channels, n = buffer.Length / frame;
        double power = 0;
        var part = new float[n];
        for (int i = 0; i < n; i++)
        {
            float sum = 0;
            for (int c = 0; c < t.Channels; c++)
            {
                int at = i * frame + c * size;
                sum += t.Floats ? BitConverter.ToSingle(buffer.Slice(at, 4)) : BitConverter.ToInt16(buffer.Slice(at, 2)) / 32768f;
            }
            part[i] = sum / t.Channels;
            power += part[i] * part[i];
        }
        lock (gate)
        {
            // Windows sends nothing while nothing plays. Silence fills the gap, so a time in the sound is a time on the clock.
            var start = (int)(clock.Elapsed.TotalSeconds * t.Rate) - n;
            if (start - t.Mono.Count > t.Rate / 4) t.Mono.AddRange(new float[start - t.Mono.Count]);
            t.Mono.AddRange(part);
            if (n > 0 && Watching.Heard(Math.Sqrt(power / n))) { t.LastLoud = clock.Elapsed.TotalSeconds; t.EverLoud = true; }
        }
    }

    /// <summary>Seconds since the last loud sound, or since recording began.</summary>
    public double QuietFor { get { lock (gate) return clock.Elapsed.TotalSeconds - Use.LastLoud; } }

    /// <summary>Seconds of sound recorded so far.</summary>
    public double Seconds { get { lock (gate) return Use.Mono.Count / (double)Use.Rate; } }

    /// <summary>Whether what is heard is the program's own sound, apart from the rest of the PC.</summary>
    public bool OwnSound { get { lock (gate) return own is { EverLoud: true }; } }

    /// <summary>The sound from <paramref name="fromSeconds"/> to now at 16 kHz for speech recognition, and where it ended.</summary>
    public (float[] Audio, double End) Since(double fromSeconds)
    {
        float[] raw; int rate;
        lock (gate)
        {
            var t = Use; rate = t.Rate;
            var start = Math.Clamp((int)(fromSeconds * rate), 0, t.Mono.Count);
            raw = t.Mono.GetRange(start, t.Mono.Count - start).ToArray();
        }
        return (AudioMath.Resample(raw, rate), fromSeconds + raw.Length / (double)rate);
    }

    public void Dispose()
    {
        try { capture.StopRecording(); } catch (Exception) { }
        capture.Dispose();
        WasapiRecorder? r;
        lock (gate) { disposed = true; r = recorder; recorder = null; all.Mono.Clear(); own?.Mono.Clear(); }
        try { r?.StopRecording(); } catch (Exception) { }
        r?.Dispose();
    }
}
