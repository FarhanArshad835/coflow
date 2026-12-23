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
    private readonly WasapiLoopbackCapture capture;
    private readonly int rate, channels;
    private readonly bool floats;
    private readonly object gate = new();
    private readonly List<float> mono = new();
    private double lastLoud;
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

    public Ears()
    {
        capture = new WasapiLoopbackCapture();
        var f = capture.WaveFormat;
        rate = f.SampleRate; channels = Math.Max(1, f.Channels);
        floats = f.Encoding == WaveFormatEncoding.IeeeFloat || (f is WaveFormatExtensible x && x.SubFormat == AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);
        if (!floats && f.BitsPerSample != 16) throw new NotSupportedException($"sound format {f.Encoding} {f.BitsPerSample} bit");
        capture.DataAvailable += (_, e) => Take(e.Buffer, e.BytesRecorded);
        capture.StartRecording();
    }

    private void Take(byte[] buffer, int bytes)
    {
        int size = floats ? 4 : 2, frame = size * channels, n = bytes / frame;
        double power = 0;
        var part = new float[n];
        for (int i = 0; i < n; i++)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++)
            {
                int at = i * frame + c * size;
                sum += floats ? BitConverter.ToSingle(buffer, at) : BitConverter.ToInt16(buffer, at) / 32768f;
            }
            part[i] = sum / channels;
            power += part[i] * part[i];
        }
        lock (gate)
        {
            mono.AddRange(part);
            if (n > 0 && Watching.Heard(Math.Sqrt(power / n))) lastLoud = clock.Elapsed.TotalSeconds;
        }
    }

    /// <summary>Seconds since the last loud sound, or since recording began.</summary>
    public double QuietFor { get { lock (gate) return clock.Elapsed.TotalSeconds - lastLoud; } }

    /// <summary>Seconds of sound recorded so far.</summary>
    public double Seconds { get { lock (gate) return mono.Count / (double)rate; } }

    /// <summary>The sound from <paramref name="fromSeconds"/> to now at 16 kHz for speech recognition, and where it ended.</summary>
    public (float[] Audio, double End) Since(double fromSeconds)
    {
        float[] raw;
        lock (gate)
        {
            var start = Math.Clamp((int)(fromSeconds * rate), 0, mono.Count);
            raw = mono.GetRange(start, mono.Count - start).ToArray();
        }
        return (AudioMath.Resample(raw, rate), fromSeconds + raw.Length / (double)rate);
    }

    public void Dispose()
    {
        try { capture.StopRecording(); } catch (Exception) { }
        capture.Dispose();
        lock (gate) mono.Clear();
    }
}
