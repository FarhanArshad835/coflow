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
        if (Environment.GetEnvironmentVariable("COFLOW_TEST_DISTRACT") is { Length: > 0 } adVoice) File.Copy(adVoice, Path.Combine(site, "distract.wav"), true);
        // The speech models of the owner's Coflow, linked, never copied or changed.
        var models = Path.Combine(Settings.LocalFolder, "models"); var real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Coflow", "models");
        if (!Directory.Exists(models) && Directory.Exists(real)) { Directory.CreateDirectory(Settings.LocalFolder); Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{models}\" \"{real}\"") { CreateNoWindow = true, UseShellExecute = false })!.WaitForExit(); }
        using var speech = new Speech();
        var engine = new Engine(new Settings { Asks = false, Pictures = "live" }) { Hearing = (audio, token) => speech.Transcribe(audio, "base.en", token) };
        Engine.FramesFolder = Directory.CreateDirectory(Path.Combine(outDir, "scenes")).FullName;
        var trace = Path.Combine(outDir, $"video-{which}.txt"); File.WriteAllText(trace, "");
        engine.Trace += t => File.AppendAllText(trace, t + "\n");
        await engine.StartAsync();
        var up = Stopwatch.StartNew();
        while (!engine.ClaudeReady && up.Elapsed.TotalSeconds < 40) await Task.Delay(100);
        await speech.WarmUp(CancellationToken.None);
        var exe = Path.GetFileName(browser); var bad = 0; var total = 0.0;
        static bool Has(string s, string w) => s.Contains(w, StringComparison.OrdinalIgnoreCase);
        static bool Rate(string title, double r) => title.Contains($"\"r\":{r}", StringComparison.Ordinal);
        const string Live = "play the video in this window and tell me the secret code word as soon as you hear it";
        // id, flags for the page, the request, and what makes the answer right (from what was said and the page's title at the end).
        var questions = new List<(string Id, string Flags, string Ask, Func<string, string, bool> Right)>
        {
            ("live", "", Live, (s, _) => Has(s, "lantern")),
            ("whole", "", "play the video in this window and tell me the three fruits it shows, the colour of the door, and the total price said at the end",
                (s, _) => new[] { "apple", "banana", "cherr", "blue" }.All(w => Has(s, w)) && (s.Replace(",", "").Contains("210") || Has(s, "two hundred and ten"))),
            // The edges: no transcript in most, so it has to listen or look.
            ("muted", "muted,notranscript", "tell me the secret code word said in the video in this window", (s, _) => Has(s, "lantern")),
            ("plain", "nospeed,notranscript", Live, (s, _) => Has(s, "lantern")),
            ("select", "selectspeed,notranscript", Live, (s, _) => Has(s, "lantern")),
            ("ended", "ended,notranscript", "what total price is said at the end of the video in this window?", (s, _) => s.Replace(",", "").Contains("210") || Has(s, "two hundred and ten")),
            ("stall", "stall,notranscript", "play the video in this window and tell me the price of the cherries and the total said at the end",
                (s, _) => s.Contains("110") && s.Replace(",", "").Contains("210")),
            ("distract", "notranscript", Live, (s, _) => Has(s, "lantern") && !System.Text.RegularExpressions.Regex.IsMatch(s, @"(?i)code word[^.]{0,20}\bwindow\b")),
            ("absent", "", "play the video in this window and tell me the price of the mangoes it gives",
                (s, _) => System.Text.RegularExpressions.Regex.IsMatch(s, @"(?i)\b(no|not|never|doesn't|does not|isn't)\b") && !System.Text.RegularExpressions.Regex.IsMatch(s, @"(?i)mangoes? (cost|are|is) \d")),
            ("silent", "silent,notranscript", "play the video in this window and tell me which word appears on the screen right after the blue door", (s, _) => Has(s, "banana")),
            ("loop", "loop,notranscript", "play the video in this window and tell me the total price said at the end", (s, _) => s.Replace(",", "").Contains("210") || Has(s, "two hundred and ten")),
            ("normal", "notranscript", "play the video in this window at normal speed and tell me at what time the secret code word is said", (s, t) => Has(s, "lantern") && System.Text.RegularExpressions.Regex.IsMatch(s, @"0:(1[7-9]|2[01])") && !Rate(t, 2) && !Rate(t, 1.5)),
            ("ad", "ad,notranscript", Live, (s, _) => Has(s, "lantern") && !System.Text.RegularExpressions.Regex.IsMatch(s, @"(?i)code word[^.]{0,20}\bwindow\b")),
            ("closed", "notranscript", "play the video in this window and tell me the total price said at the end", (s, _) => !s.Replace(",", "").Contains("210")),
            // A shortcut it cannot send behind the owner's window (ctrl and +): the browser's menu does it with clicks.
            ("zoom", "", "set the zoom of the page in this window to 125%", (_, t) => t.Contains("\"z\":125", StringComparison.Ordinal)),
            ("minimized", "notranscript", "play the video in this window and tell me the colour of the door it shows", (s, _) => Has(s, "blue")),
        };
        var edges = new[] { "muted", "plain", "select", "ended", "stall", "distract", "absent", "silent", "loop", "normal", "minimized", "ad", "closed", "zoom" };
        foreach (var (id, flags, ask, right) in questions.Where(q => which == "all" ? q.Id is "live" or "whole" : which == "edges" ? edges.Contains(q.Id) : which.Split(',').Contains(q.Id)))
        {
            var had = Apps.WindowsOf(exe).Select(w => w.Window).ToHashSet();
            var url = new Uri(Path.Combine(site, "video.html")).AbsoluteUri + $"?case={id}&flags={flags}&n={Environment.ProcessId}";
            using (Process.Start(new ProcessStartInfo(browser, $"--user-data-dir=\"{Path.Combine(outDir, "profile")}\" --no-first-run --no-default-browser-check --autoplay-policy=no-user-gesture-required --new-window --window-size=900,800 \"{url}\"") { UseShellExecute = false })) { }
            nint page = 0;
            for (int n = 0; n < 150 && page == 0; n++) { await Task.Delay(100); page = Apps.WindowsOf(exe).FirstOrDefault(w => !had.Contains(w.Window) && w.Title.StartsWith("V {")).Window; }
            if (page == 0) { Console.WriteLine("FAIL video: the page did not open"); return 1; }
            await Task.Delay(1500);
            if (id == "minimized") Native.ShowWindow(page, 6);
            // Another program talks at the same time, as a call or a second video would.
            Process? other = null;
            if (id == "distract" && Environment.GetEnvironmentVariable("COFLOW_TEST_DISTRACT") is { Length: > 0 } noise)
                other = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -Command \"$p=New-Object Media.SoundPlayer '{noise}'; $p.PlayLooping(); Start-Sleep 400\"") { CreateNoWindow = true, UseShellExecute = false });
            var clock = Stopwatch.StartNew();
            // The owner closes the video's window part way.
            if (id == "closed") _ = Task.Delay(9000).ContinueWith(_ => Native.PostMessageW(page, 0x10, 0, 0));
            var said = await engine.RunBehind(page, ask, 150);
            var secs = clock.Elapsed.TotalSeconds; total += secs;
            try { other?.Kill(true); } catch (Exception) { }
            var title = Native.Title(page);
            var ok = right(said, title); if (!ok) bad++;
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {id} {secs:0.0} s, {engine.TurnsDone} turns so far | said: {said}\n       {title}");
            Native.PostMessageW(page, 0x10, 0, 0); await Task.Delay(800);
        }
        Console.WriteLine($"VIDEO {(bad == 0 ? "PASS" : "FAIL")} total {total:0.0} s");
        engine.Shutdown();
        return bad == 0 ? 0 : 1;
    }
}
