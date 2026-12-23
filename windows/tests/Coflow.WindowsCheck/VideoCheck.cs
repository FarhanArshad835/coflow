using System.Diagnostics;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Windows.Threading;
using Coflow.App;
using Coflow.Core;

namespace Coflow.WindowsCheck;

/// <summary>
/// Watching a video: a 62-second test video (spoken track and changing pictures) in a window behind the owner's, and two
/// questions with the real AI: one whose answer is said at 0:19, one about the whole video. It plays sound.
/// </summary>
internal static class VideoCheck
{
    private static readonly (int At, string Words)[] Lines =
    {
        (2, "Welcome to the fruit stand video."), (8, "First, the apples. They cost forty rupees."), (19, "The secret code word is lantern."),
        (31, "Next, the bananas, sixty rupees a dozen."), (44, "Finally, the cherries, a hundred and ten rupees a box."),
        (53, "The total for all three is two hundred and ten rupees. Thanks for watching."),
    };

    public static int Run(string outDir, string browser, string which)
    {
        var code = 1;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
            {
                try { code = await Go(outDir, browser, which); } catch (Exception e) { Console.WriteLine("FAIL video: " + e); }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        return code;
    }

    private static void Track(string file)
    {
        const int rate = 22050, total = 62;
        var all = new byte[total * rate * 2];
        foreach (var (at, words) in Lines)
        {
            using var mem = new MemoryStream();
            using (var s = new SpeechSynthesizer())
            {
                s.SetOutputToAudioStream(mem, new SpeechAudioFormatInfo(rate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                s.Speak(words);
            }
            var pcm = mem.ToArray();
            Array.Copy(pcm, 0, all, at * rate * 2, Math.Min(pcm.Length, all.Length - at * rate * 2));
        }
        using var w = new BinaryWriter(File.Create(file));
        w.Write("RIFF"u8); w.Write(36 + all.Length); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(all.Length); w.Write(all);
    }

    private static async Task<int> Go(string outDir, string browser, string which)
    {
        var site = Path.GetFullPath(Path.Combine(outDir, "site")); Directory.CreateDirectory(site);
        // A ready track (COFLOW_TEST_TRACK) where System.Speech cannot run, as in a framework-dependent build.
        if (Environment.GetEnvironmentVariable("COFLOW_TEST_TRACK") is { Length: > 0 } ready) File.Copy(ready, Path.Combine(site, "track.wav"), true); else Track(Path.Combine(site, "track.wav"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "video.html"), Path.Combine(site, "video.html"), true);
        // The speech models of the owner's Coflow, linked, never copied or changed.
        var models = Path.Combine(Settings.LocalFolder, "models"); var real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Coflow", "models");
        if (!Directory.Exists(models) && Directory.Exists(real)) { Directory.CreateDirectory(Settings.LocalFolder); Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{models}\" \"{real}\"") { CreateNoWindow = true, UseShellExecute = false })!.WaitForExit(); }
        using var speech = new Speech();
        var engine = new Engine(new Settings { Asks = false, Pictures = "live" }) { Hearing = (audio, token) => speech.Transcribe(audio, "base.en", token) };
        var trace = Path.Combine(outDir, $"video-{which}.txt"); File.WriteAllText(trace, "");
        engine.Trace += t => File.AppendAllText(trace, t + "\n");
        await engine.StartAsync();
        var up = Stopwatch.StartNew();
        while (!engine.ClaudeReady && up.Elapsed.TotalSeconds < 40) await Task.Delay(100);
        await speech.WarmUp(CancellationToken.None);
        var exe = Path.GetFileName(browser); var bad = 0; var total = 0.0;
        var questions = new List<(string Id, string Ask, Func<string, bool> Right)>
        {
            ("live", "play the video in this window and tell me the secret code word as soon as you hear it",
                s => s.Contains("lantern", StringComparison.OrdinalIgnoreCase)),
            ("whole", "play the video in this window and tell me the three fruits it shows, the colour of the door, and the total price said at the end",
                s => new[] { "apple", "banana", "cherr", "blue" }.All(w => s.Contains(w, StringComparison.OrdinalIgnoreCase)) && (s.Replace(",", "").Contains("210") || s.Contains("two hundred and ten", StringComparison.OrdinalIgnoreCase))),
        };
        foreach (var (id, ask, right) in questions.Where(q => which == "all" || which == q.Id))
        {
            var had = Apps.WindowsOf(exe).Select(w => w.Window).ToHashSet();
            var url = new Uri(Path.Combine(site, "video.html")).AbsoluteUri + "?" + id + Environment.ProcessId;
            using (Process.Start(new ProcessStartInfo(browser, $"--user-data-dir=\"{Path.Combine(outDir, "profile")}\" --no-first-run --no-default-browser-check --new-window --window-size=900,800 \"{url}\"") { UseShellExecute = false })) { }
            nint page = 0;
            for (int n = 0; n < 150 && page == 0; n++) { await Task.Delay(100); page = Apps.WindowsOf(exe).FirstOrDefault(w => !had.Contains(w.Window) && w.Title.StartsWith("V {")).Window; }
            if (page == 0) { Console.WriteLine("FAIL video: the page did not open"); return 1; }
            await Task.Delay(1500);
            var clock = Stopwatch.StartNew();
            var said = await engine.RunBehind(page, ask, 150);
            var secs = clock.Elapsed.TotalSeconds; total += secs;
            var ok = right(said); if (!ok) bad++;
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {id} {secs:0.0} s, {engine.TurnsDone} turns so far | said: {said}\n       {Native.Title(page)}");
            Native.PostMessageW(page, 0x10, 0, 0); await Task.Delay(800);
        }
        Console.WriteLine($"VIDEO {(bad == 0 ? "PASS" : "FAIL")} total {total:0.0} s");
        engine.Shutdown();
        return bad == 0 ? 0 : 1;
    }
}
