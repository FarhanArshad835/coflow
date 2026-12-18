using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using NAudio.Wave;
using Whisper.net;

namespace OsmoDive.App;

/// <summary>
/// The speech model file. Downloaded once from the official whisper.cpp repository and checked against its published
/// SHA-256 before first use. Audio never leaves the PC.
/// </summary>
internal static class ModelStore
{
    private sealed record Model(string File, long Size, string Sha256);

    // From https://huggingface.co/api/models/ggerganov/whisper.cpp/tree/main (lfs.oid is the file's SHA-256).
    private static readonly Dictionary<string, Model> Models = new()
    {
        ["base.en"] = new("ggml-base.en.bin", 147_964_211, "a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002"),
        ["small.en"] = new("ggml-small.en.bin", 487_614_201, "c6138d6d58ecc8322097e0f987c32f1be8bb0a18532a3f88f734d1bbf9c41e5d"),
    };

    public static string Folder => Path.Combine(Settings.LocalFolder, "models");

    public static string PathOf(string name) => Path.Combine(Folder, Models[Models.ContainsKey(name) ? name : "base.en"].File);

    public static bool Ready(string name) =>
        File.Exists(PathOf(name)) && new FileInfo(PathOf(name)).Length == Models[Models.ContainsKey(name) ? name : "base.en"].Size;

    public static string SizeText(string name) => $"{Models[name].Size / 1_000_000} MB";

    /// <summary>Downloads to a .part file, checks size and SHA-256, then moves it into place. Progress is 0 to 1.</summary>
    public static async Task Download(string name, IProgress<double> progress, CancellationToken token)
    {
        var m = Models[Models.ContainsKey(name) ? name : "base.en"];
        Directory.CreateDirectory(Folder);
        var target = PathOf(name);
        var part = target + ".part";
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("OsmoDive");
        var url = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/" + m.File;
        using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token))
        {
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(token);
            await using var output = File.Create(part);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1 << 16];
            long got = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, token)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), token);
                sha.AppendData(buffer, 0, read);
                got += read;
                progress.Report(Math.Min(1, (double)got / m.Size));
            }
            var hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            if (got != m.Size || hash != m.Sha256)
            {
                output.Close();
                File.Delete(part);
                throw new DiveError("The speech model download was damaged. Try again.");
            }
        }
        File.Move(part, target, true);
    }
}

/// <summary>Records while the talk key is held and turns the words into text on this PC with Whisper.</summary>
internal sealed class Speech : IDisposable
{
    private WaveIn? mic;
    private TaskCompletionSource? stopped;
    private readonly List<float> samples = new();
    private readonly object gate = new();
    private float loudest;
    private DateTime started;
    private WhisperFactory? factory;
    private string? loaded;
    private readonly SemaphoreSlim busy = new(1, 1);

    public bool Recording => mic is not null;

    /// <summary>Opens the default microphone. False when there is none or Windows privacy settings block it.</summary>
    public bool Start()
    {
        Stop();
        lock (gate) { samples.Clear(); loudest = 0; }
        try
        {
            var m = new WaveIn { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 50, NumberOfBuffers = 4 };
            m.DataAvailable += (_, e) =>
            {
                lock (gate)
                {
                    for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
                    {
                        var v = BitConverter.ToInt16(e.Buffer, i) / 32768f;
                        samples.Add(v);
                        if (Math.Abs(v) > loudest) loudest = Math.Abs(v);
                    }
                }
            };
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            m.RecordingStopped += (_, _) => done.TrySetResult();
            stopped = done;
            m.StartRecording();
            mic = m;
            started = DateTime.UtcNow;
            return true;
        }
        catch (Exception e) { Native.Log("mic", e); return false; }
    }

    /// <summary>Stops recording and returns the audio, or null for a tap, silence or a stop.</summary>
    public async Task<(float[] Audio, string? Why)?> Finish()
    {
        if (mic is null) return null;
        var held = DateTime.UtcNow - started;
        var m = mic; mic = null;
        var done = stopped;
        try { m.StopRecording(); } catch (Exception e) { Native.Log("mic stop", e); done?.TrySetResult(); }
        // The last buffer arrives before RecordingStopped. Waiting here keeps the pump free for it; the limit keeps a stuck device from hanging.
        if (done is not null) await Task.WhenAny(done.Task, Task.Delay(500));
        m.Dispose();
        lock (gate)
        {
            if (held.TotalSeconds < 0.3) return null;
            if (loudest < 0.01) return (Array.Empty<float>(), "I did not hear anything. Check the microphone in Windows Settings, Privacy, Microphone.");
            // Whisper needs at least a second of audio.
            var audio = samples.ToList();
            while (audio.Count < 16000 * 1.1) audio.Add(0);
            return (audio.ToArray(), null);
        }
    }

    public void Stop()
    {
        var m = mic; mic = null;
        if (m is null) return;
        try { m.StopRecording(); } catch (Exception e) { Native.Log("mic stop", e); }
        m.Dispose();
    }

    /// <summary>The words, on a worker thread. The model stays loaded between requests.</summary>
    public async Task<string> Transcribe(float[] audio, string model, CancellationToken token)
    {
        await busy.WaitAsync(token);
        try
        {
            return await Task.Run(async () =>
            {
                if (factory is null || loaded != model)
                {
                    factory?.Dispose();
                    factory = WhisperFactory.FromPath(ModelStore.PathOf(model));
                    loaded = model;
                }
                await using var processor = factory.CreateBuilder()
                    .WithLanguage("en")
                    .WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 8))
                    .WithNoContext()
                    .WithSingleSegment()
                    .Build();
                var words = new List<string>();
                await foreach (var segment in processor.ProcessAsync(audio, token)) words.Add(segment.Text);
                return Clean(string.Join(" ", words));
            }, token);
        }
        finally { busy.Release(); }
    }

    /// <summary>Whisper marks silence and noise in brackets, such as [BLANK_AUDIO] or (wind blowing). Those are not words.</summary>
    public static string Clean(string text)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(text, @"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*", " ");
        return System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
    }

    public void Dispose()
    {
        Stop();
        factory?.Dispose();
    }
}
