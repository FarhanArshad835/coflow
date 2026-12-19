using System.IO;
using System.Runtime.InteropServices;
using OsmoDive.Core;
using SherpaOnnx;
using Whisper.net;

namespace OsmoDive.App;

/// <summary>One loaded speech engine. Calls are serialized by <see cref="Speech"/>; each runs on a worker thread.</summary>
internal interface IRecognizer : IDisposable
{
    SpeechEngine Engine { get; }
    /// <summary>16 kHz mono audio in, words out. <paramref name="prompt"/> lists app names; engines that cannot use it ignore it.</summary>
    Task<string> Transcribe(float[] audio, string prompt, CancellationToken token);
}

internal static class Recognizers
{
    public static int Threads => AudioMath.Threads(Environment.ProcessorCount);

    /// <summary>Loads the engine's model. Native libraries that will not load become a message the owner can act on.</summary>
    public static IRecognizer Load(SpeechEngine engine, string whisperModel)
    {
        try
        {
            return engine == SpeechEngine.Parakeet ? new Parakeet() : new WhisperEngine(SpeechModels.For(SpeechEngine.Whisper, whisperModel));
        }
        catch (Exception e) when (MissingRuntime(e))
        {
            Native.Log("speech runtime", e);
            throw new DiveError(SpeechSetup.RuntimeMessage);
        }
    }

    /// <summary>The native speech library or one it needs (the Visual C++ runtime) is missing.</summary>
    public static bool MissingRuntime(Exception e) => e switch
    {
        DllNotFoundException or BadImageFormatException or EntryPointNotFoundException => true,
        TypeInitializationException t when t.InnerException is not null => MissingRuntime(t.InnerException),
        // Whisper.net reports a native library it could not load with a plain exception that says so.
        _ => e.Message.Contains("native", StringComparison.OrdinalIgnoreCase) && e.Message.Contains("librar", StringComparison.OrdinalIgnoreCase),
    };
}

/// <summary>NVIDIA Parakeet TDT 0.6B v2 through sherpa-onnx's offline transducer recognizer.</summary>
internal sealed class Parakeet : IRecognizer
{
    private readonly OfflineRecognizer recognizer;
    public SpeechEngine Engine => SpeechEngine.Parakeet;

    public Parakeet()
    {
        var m = SpeechModels.Parakeet;
        string P(string f) => SpeechSetup.PathOf(m, f);
        var config = new OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = AudioMath.SpeechRate;
        // sherpa-onnx reads the real feature size of NeMo models from the model's metadata; 80 is its documented default.
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Transducer.Encoder = P("encoder.int8.onnx");
        config.ModelConfig.Transducer.Decoder = P("decoder.int8.onnx");
        config.ModelConfig.Transducer.Joiner = P("joiner.int8.onnx");
        config.ModelConfig.Tokens = P("tokens.txt");
        config.ModelConfig.ModelType = "nemo_transducer";
        config.ModelConfig.NumThreads = Recognizers.Threads;
        config.ModelConfig.Provider = "cpu";
        config.ModelConfig.Debug = 0;
        config.DecodingMethod = "greedy_search";
        foreach (var f in m.Files)
            if (!File.Exists(P(f))) throw new FileNotFoundException("Parakeet model file missing", f);
        recognizer = new OfflineRecognizer(config);
    }

    public Task<string> Transcribe(float[] audio, string prompt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Decode is one native call and cannot stop halfway. The caller stops waiting on cancel; the result is dropped.
        using var stream = recognizer.CreateStream();
        stream.AcceptWaveform(AudioMath.SpeechRate, audio);
        recognizer.Decode(stream);
        token.ThrowIfCancellationRequested();
        return Task.FromResult(stream.Result.Text ?? "");
    }

    public void Dispose() => recognizer.Dispose();
}

/// <summary>whisper.cpp through Whisper.net: the fallback engine, and the only one until Parakeet is downloaded.</summary>
internal sealed class WhisperEngine : IRecognizer
{
    private readonly WhisperFactory factory;
    public SpeechEngine Engine => SpeechEngine.Whisper;

    public WhisperEngine(SpeechModel model)
    {
        var path = SpeechSetup.PathOf(model, model.Files[0]);
        if (!File.Exists(path)) throw new FileNotFoundException("Whisper model missing", path);
        factory = WhisperFactory.FromPath(path);
    }

    public async Task<string> Transcribe(float[] audio, string prompt, CancellationToken token)
    {
        // Whisper needs at least a second of audio.
        if (audio.Length < AudioMath.SpeechRate * 1.1)
        {
            var padded = new float[(int)(AudioMath.SpeechRate * 1.1)];
            audio.CopyTo(padded, 0);
            audio = padded;
        }
        var builder = factory.CreateBuilder()
            .WithLanguage("en")
            .WithThreads(Recognizers.Threads)
            .WithNoContext()
            .WithSingleSegment();
        if (prompt.Length > 0) builder = builder.WithPrompt(prompt);
        await using var processor = builder.Build();
        var words = new List<string>();
        await foreach (var segment in processor.ProcessAsync(audio, token)) words.Add(segment.Text);
        return string.Join(" ", words);
    }

    public void Dispose() => factory.Dispose();
}
