namespace Coflow.Core.Tests;

// Pure rules behind the Windows quality fixes: settling, launch matching, .url links, audio and the speech model store.
public class WindowsQualityTests
{
    private static Target T(string role, string label, double x = 0) => new(role, label, null, new RectD(x, 0, 10, 10));

    [Fact]
    public void SettledIgnoresPositionsWhenBothReadsAreComplete()
    {
        var a = new[] { T("button", "OK", 0), T("field", "Name", 0) };
        var b = new[] { T("button", "OK", 40), T("field", "Name", 90) };
        Assert.True(Settling.Same(true, a, true, b, true));
        Assert.False(Settling.Same(false, a, true, b, true));
        Assert.False(Settling.Same(true, a, true, new[] { T("button", "OK") }, true));
        Assert.False(Settling.Same(true, a, true, new[] { T("button", "OK"), T("field", "Email") }, true));
        Assert.False(Settling.Same(true, Array.Empty<Target>(), true, Array.Empty<Target>(), true));
    }

    [Fact]
    public void SettledComparesTheFirstSixtyWhenAReadIsCut()
    {
        var a = Enumerable.Range(0, 80).Select(i => T("listitem", "row " + i)).ToList();
        var b = Enumerable.Range(0, 70).Select(i => T("listitem", "row " + i)).ToList();
        Assert.True(Settling.Same(true, a, false, b, false));
        b[59] = T("listitem", "changed");
        Assert.False(Settling.Same(true, a, false, b, false));
        // A short read against a long cut one is a different screen.
        Assert.False(Settling.Same(true, a, false, a.Take(10).ToList(), true));
        // Short and both incomplete but equal: fine.
        Assert.True(Settling.Same(true, a.Take(10).ToList(), false, a.Take(10).ToList(), false));
    }

    [Fact]
    public void LaunchMatching()
    {
        var none = Array.Empty<int>();
        Assert.True(Launch.AlreadyFront("lnk", "notepad.exe", "Notepad.exe"));
        Assert.False(Launch.AlreadyFront("folder", null, "explorer.exe"));
        Assert.False(Launch.AlreadyFront("lnk", "explorer.exe", "explorer.exe"));
        Assert.False(Launch.AlreadyFront("lnk", "Update.exe", "Update.exe"));
        Assert.False(Launch.AlreadyFront("store", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "CalculatorApp.exe"));

        // Process tree: the window belongs to a child of the started process.
        Assert.True(Launch.Arrived("lnk", "launcher.exe", 100, "game.exe", new[] { 300, 200, 100 }));
        Assert.False(Launch.Arrived("lnk", "launcher.exe", 100, "game.exe", new[] { 300, 200 }));
        // Squirrel and installed web apps: any new front window.
        Assert.True(Launch.Arrived("lnk", "Update.exe", null, "Discord.exe", none));
        Assert.True(Launch.Arrived("lnk", "chrome_proxy.exe", 55, "chrome.exe", new[] { 9 }));
        Assert.True(Launch.Arrived("lnk", "notepad.exe", null, "notepad.exe", none));
        Assert.False(Launch.Arrived("lnk", "notepad.exe", null, "chrome.exe", none));
        Assert.True(Launch.Arrived("apps", "Chrome._crx_abc", null, "chrome.exe", none));
        Assert.True(Launch.Arrived("url", null, null, "steam.exe", none));
        Assert.True(Launch.Arrived("folder", null, null, "explorer.exe", none));
        Assert.False(Launch.Arrived("folder", null, null, "notepad.exe", none));
        Assert.True(Launch.Arrived("apps", @"C:\Tools\tool.exe", null, "tool.exe", none));
    }

    [Fact]
    public void OpenedIsOnlySaidForAWindowInFront()
    {
        Assert.Equal("opened Brave", Launch.Record(Came.Front, "Brave"));
        foreach (var came in new[] { Came.Behind, Came.NotSeen })
        {
            Assert.DoesNotContain("opened", Launch.Record(came, "Brave"));
            Assert.Contains("Brave", Launch.Record(came, "Brave"));
        }
    }

    [Fact]
    public void BackgroundOnlyTakesKeysThatNeedNoKeyboard()
    {
        Assert.Equal(0x0D, Quietly.Key(Keys.Parse("enter")!));
        Assert.Equal(0x08, Quietly.Key(Keys.Parse("backspace")!));
        Assert.Equal(0x2E, Quietly.Key(Keys.Parse("del")!));
        Assert.Equal(0x28, Quietly.Key(Keys.Parse("down")!));
        Assert.Null(Quietly.Key(Keys.Parse("ctrl+t")!));
        Assert.Null(Quietly.Key(Keys.Parse("alt+f4")!));
    }

    [Fact]
    public void BackgroundStopsOnlyForItsOwnWindow()
    {
        Assert.True(Quietly.Stops(false, 5, 5, 5));
        Assert.True(Quietly.Stops(false, 6, 5, 6));
        Assert.False(Quietly.Stops(false, 7, 5, 6));
        Assert.False(Quietly.Stops(true, 5, 5, 5));
        Assert.False(Quietly.Stops(false, 0, 0, 0));
    }

    [Fact]
    public void BackgroundWheelAddsUp()
    {
        Assert.Equal(-480, Quietly.Notches(12).Sum());
        Assert.Equal(480, Quietly.Notches(-12).Sum());
        Assert.True(Quietly.Notches(int.MaxValue).Count <= 400);
        Assert.True(Quietly.Notches(int.MinValue).Sum() > 0);
        Assert.All(Quietly.Notches(999), n => Assert.InRange(n, -1200, 1200));
    }

    [Fact]
    public void BackgroundPagesGetTheirOwnWindow()
    {
        Assert.Equal("--new-window \"https://example.com/\"", Quietly.NewWindow("Brave.exe", "https://example.com/"));
        Assert.StartsWith("-new-window", Quietly.NewWindow("firefox.exe", "https://example.com/"));
        Assert.Null(Quietly.NewWindow("unknown.exe", "https://example.com/"));
        Assert.Null(Quietly.NewWindow("brave.exe", "https://example.com/\" --load-extension=\"x"));
    }

    [Fact]
    public void ABrowserThatAProgramDrivesIsNotTheOwners()
    {
        Assert.True(Launch.IsRobot("\"C:\\x\\brave.exe\" --user-data-dir=C:\\y --remote-debugging-pipe about:blank"));
        Assert.True(Launch.IsRobot("chrome.exe --headless=new"));
        Assert.True(Launch.IsRobot("chrome.exe --enable-automation"));
        Assert.False(Launch.IsRobot("\"C:\\x\\brave.exe\" --source-shortcut-location=start-menu"));
        Assert.False(Launch.IsRobot("chrome.exe https://example.com/?q=--headless-tips"));
        Assert.False(Launch.IsRobot(null));
    }

    [Theory]
    [InlineData("open brave", "brave")]
    [InlineData("Open Brave.", "Brave")]
    [InlineData("please open up brave", "brave")]
    [InlineData("can you open the brave app for me?", "brave")]
    [InlineData("launch brave", "brave")]
    [InlineData("start brave now", "brave")]
    [InlineData("open brave browser", "brave browser")]
    public void ManyWaysToOpenAnApp(string said, string app) =>
        Assert.Equal(new Step.Open(app), Assert.Single(Assert.IsType<Local.Steps>(new Router().Match(said, 0)).Items));

    [Theory]
    [InlineData("open brave and search shoes")]
    [InlineData("start a timer for 5 minutes")]
    [InlineData("open the file on my desktop")]
    [InlineData("launch")]
    public void LongerTasksGoToTheModel(string said) => Assert.Null(new Router().Match(said, 0));

    [Fact]
    public void GifPlaysSlowAndLoops()
    {
        byte[] frame = { 0x21, 0xF9, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 0x02, 0x02, 0x44, 0x01, 0x00 };
        var gif = "GIF89a"u8.ToArray().Concat(new byte[] { 1, 0, 1, 0, 0x80, 0, 0, 0, 0, 0, 255, 255, 255 }).Concat(frame).Concat(frame).Append((byte)0x3B).ToArray();
        var made = GifTimes.Rebuild(gif, 100);
        var text = System.Text.Encoding.ASCII.GetString(made);
        Assert.StartsWith("GIF89a", text);
        Assert.Contains("NETSCAPE2.0", text);
        Assert.Equal(2, Enumerable.Range(0, made.Length - 5).Count(i => made[i] == 0x21 && made[i + 1] == 0xF9 && made[i + 4] == 0x64 && made[i + 5] == 0));
        Assert.Equal(0x3B, made[^1]);
        Assert.Equal(new Step.Record(), Step.Parse("record"));
        // One picture per file, each with its own colors, joined: two frames, each with a table of its own.
        var single = "GIF89a"u8.ToArray().Concat(new byte[] { 1, 0, 1, 0, 0x80, 0, 0, 10, 20, 30, 255, 255, 255, 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 0x02, 0x02, 0x44, 0x01, 0x00, 0x3B }).ToArray();
        var film = GifTimes.Join(new[] { single, single }, 100);
        Assert.Equal(2, Enumerable.Range(0, film.Length - 9).Count(i => film[i] == 0x2C && (film[i + 9] & 0x80) != 0));
        Assert.Contains("NETSCAPE2.0", System.Text.Encoding.ASCII.GetString(film));
        Assert.Equal(0x3B, film[^1]);
    }

    [Fact]
    public void PageSteps()
    {
        Assert.Equal(new Step.Page("read"), Step.Parse("page"));
        Assert.Equal(new Step.Page("click", "e12"), Step.Parse("page click e12"));
        Assert.Equal(new Step.Page("click", "e12"), Step.Parse("page click e12 \"Add to cart\""));
        Assert.Equal(new Step.Page("fill", "e3", "asha@example.com"), Step.Parse("page fill e3 \"asha@example.com\""));
        Assert.Equal(new Step.Page("fill", "e3", ""), Step.Parse("page fill e3 \"\""));
        Assert.Equal(new Step.Page("choose", "e4", "Pune"), Step.Parse("page choose e4 \"Pune\""));
        Assert.Equal(new Step.Page("key", Text: "ctrl+shift+k"), Step.Parse("page key ctrl+shift+K"));
        Assert.Equal(new Step.Page("drag", "e3", To: "e9"), Step.Parse("page drag e3 to e9"));
        // A control inside a frame (an app in the Shopify admin) has its frame in the ref.
        Assert.Equal(new Step.Page("click", "f7e12"), Step.Parse("page click f7e12 \"Save\""));
        Assert.Equal(new Step.Page("fill", "f7e3", "Size issue"), Step.Parse("page fill F7E3 \"Size issue\""));
        Assert.Equal(new Step.Page("upload", "f2e4", @"C:\a.pdf"), Step.Parse("page upload f2e4 \"C:\\a.pdf\""));
        Assert.Equal(new Step.Page("drag", "f2e6", To: "f2e7"), Step.Parse("page drag f2e6 f2e7"));
        Assert.Equal(new Step.Page("js", "f7", "document.title"), Step.Parse("page js f7 \"document.title\""));
        Assert.Equal(new Step.Page("js", Text: "document.title"), Step.Parse("page js \"document.title\""));
        Assert.Null(Step.Parse("page click f7"));
        Assert.Null(Step.Parse("page click 7e12"));
        Assert.Equal(new Step.Page("drag", "e3", To: "Bin"), Step.Parse("page drag e3 \"Bin\""));
        Assert.Equal(new Step.Page("upload", "e7", @"C:\files\a.pdf"), Step.Parse(@"page upload e7 ""C:\\files\\a.pdf"""));
        Assert.Equal(new Step.Page("js", Text: "document.title"), Step.Parse("page js \"document.title\""));
        Assert.Equal(new Step.Page("zoom", Text: "125"), Step.Parse("page zoom 125%"));
        Assert.Equal(new Step.Page("console"), Step.Parse("page console"));
        Assert.Equal(new Step.Page("tabs"), Step.Parse("tabs"));
        Assert.Equal(new Step.Page("tab", Text: "2"), Step.Parse("tab 2"));
        Assert.Equal(new Step.Page("newtab", Text: "example.com"), Step.Parse("tab new \"example.com\""));
        Assert.Equal(new Step.Page("closetab"), Step.Parse("tab close"));
        Assert.Equal(new Step.Place("size", 500, 750), Step.Parse("window size 500 750"));
        Assert.Equal(new Step.Place("size", 500, 750), Step.Parse("window size 500x750"));
        Assert.Equal(new Step.Place("move", 0, 0), Step.Parse("window move 0 0"));
        Assert.Equal(new Step.Place("maximize"), Step.Parse("window maximize"));
        Assert.Equal(new Step.Place("restore"), Step.Parse("window restore"));
        Assert.Equal(new Step.Window(2), Step.Parse("window 2"));
        Assert.Null(Step.Parse("window size 0 750"));
        Assert.Null(Step.Parse("page click 12"));
        Assert.Null(Step.Parse("page zoom 9000"));
        Assert.Null(Step.Parse("page fly e3"));
    }

    [Fact]
    public void WatchSteps()
    {
        Assert.Equal(new Step.Watch(Watching.Chunk, false), Step.Parse("watch"));
        Assert.Equal(new Step.Watch(20, false), Step.Parse("watch 20"));
        Assert.Equal(new Step.Watch(20, false), Step.Parse("watch 20s"));
        Assert.Equal(new Step.Watch(Watching.Longest, true), Step.Parse("watch end"));
        Assert.Equal(new Step.Watch(Watching.Longest, false), Step.Parse("watch 99999"));
        Assert.Null(Step.Parse("watch 0"));
        Assert.Null(Step.Parse("watch the video"));
        Assert.Equal(new Step.Watch(Watching.Longest, false, "code word"), Step.Parse("watch for \"code word\""));
        Assert.Equal(new Step.Watch(30, false, "price"), Step.Parse("watch 30 for \"price\""));
        Assert.True(Watching.Holds("heard 0:06-0:10: The secret code word is Lantern.", "code word"));
        Assert.True(Watching.Holds("the word code, it said", "code word"));
        Assert.False(Watching.Holds("the secret code is out", "code word"));
        Assert.False(Watching.Holds("anything", ""));
        Assert.True(Watching.SpeedControl("Speed 2x")); Assert.True(Watching.SpeedControl("Playback speed")); Assert.True(Watching.SpeedControl("1.5x"));
        Assert.False(Watching.SpeedControl("Speedy delivery tips")); Assert.False(Watching.SpeedControl("Play")); Assert.False(Watching.SpeedControl("Max"));
        Assert.True(Watching.Known("heard 0:01-0:03: They cost 40 rupees.", "0:08 First, the apples. They cost forty rupees."));
        Assert.True(Watching.Known("heard at watch 0:01-0:03: They cost 40 rupees.", "0:08 First, the apples. They cost forty rupees.")); Assert.True(Watching.Holds("heard at watch 0:06-0:10: The secret code word", "code word"));
        Assert.False(Watching.Known("heard 0:04-0:06: The door is open now.", "0:08 First, the apples. They cost forty rupees."));
        Assert.False(Watching.Known("heard 0:01-0:03: They cost 40 rupees.", ""));
        Assert.True(Watching.TranscriptControl("Show transcript")); Assert.False(Watching.TranscriptControl("Hide transcript")); Assert.False(Watching.TranscriptControl("Transcript"));
        Assert.True(Watching.Again("heard 1:02-1:04: Welcome to the fruit stand video.", new[] { "heard 0:00-0:02: Welcome to the Fruit Stand video." }));
        Assert.False(Watching.Again("heard 0:04-0:06: First, the apples.", new[] { "heard 0:00-0:02: Welcome to the fruit stand video." }));
        Assert.False(Watching.Again("heard 0:04-0:06: Yes.", new[] { "heard 0:00-0:02: Yes." }));
        Assert.True(Watching.Holds("heard 0:04-0:08: secret codeword is Lantern.", "code word")); Assert.True(Watching.Holds("the code-word is", "code word")); Assert.False(Watching.Holds("the codex is out", "code word"));
        Assert.Equal(2.0, Watching.Rate("Speed 2x")); Assert.Equal(1.5, Watching.Rate("1.5x")); Assert.Null(Watching.Rate("Playback speed"));
        Assert.True(Watching.AsItIs("play my song at normal speed")); Assert.False(Watching.AsItIs("tell me the code word in the video"));
    }

    [Fact]
    public void WatchKeepsFewPicturesAndKnowsTheEnd()
    {
        Assert.Equal(new[] { 0, 1, 2 }, Watching.Pick(3));
        var many = Watching.Pick(40);
        Assert.Equal(Watching.Frames, many.Count);
        Assert.Equal(0, many[0]); Assert.Equal(39, many[^1]);
        Assert.Empty(Watching.Pick(0));
        Assert.Equal("1:05", Watching.Time(65)); Assert.Equal("0:00", Watching.Time(-3));
        Assert.False(Watching.Ended(3, 9, 9));
        Assert.False(Watching.Ended(30, 2, 9));
        Assert.False(Watching.Ended(30, 9, 2));
        Assert.True(Watching.Ended(30, 3, 3));
        Assert.False(Watching.Ended(30, 9, 9, playing: true));
        Assert.False(Watching.Ended(30, 9, 5, sounded: false)); Assert.True(Watching.Ended(30, 9, 8, sounded: false));
        Assert.True(Watching.Stopped(true, "Talk - Brave", 1.5));
        Assert.False(Watching.Stopped(true, "Talk - Audio playing - Brave", 9));
        Assert.False(Watching.Stopped(false, "Talk - Brave", 9));
        Assert.False(Watching.Stopped(true, "Talk - Brave", 0.3));
        Assert.True(Watching.Stopped(true, false, 1.5)); Assert.False(Watching.Stopped(true, true, 9));
        Assert.True(Watching.Heard(0.02)); Assert.False(Watching.Heard(0.0005));
        float[] Tone(double s) => Enumerable.Range(0, (int)(s * 16000)).Select(i => (float)(0.1 * Math.Sin(i / 5.0))).ToArray();
        float[] Hush(double s) => new float[(int)(s * 16000)];
        Assert.Equal(-1, Watching.LastPause(Hush(2)));
        Assert.Equal(-1, Watching.LastPause(Tone(2)));
        Assert.Equal(-1, Watching.LastPause(Tone(1).Concat(Hush(0.1)).ToArray()));
        var cut = Watching.LastPause(Tone(1).Concat(Hush(0.5)).Concat(Tone(0.5)).ToArray());
        Assert.InRange(cut, 16000 + 4500, 16000 + 8000);
    }

    [Fact]
    public void NotificationsKeyByBuild()
    {
        Assert.Equal(new[] { "win", "n" }, Launch.NotificationKeys(22631));
        Assert.Equal(new[] { "win", "n" }, Launch.NotificationKeys(22000));
        Assert.Equal(new[] { "win", "a" }, Launch.NotificationKeys(19045));
    }

    [Fact]
    public void UrlShortcuts()
    {
        var steam = "[{000214A0-0000-0000-C000-000000000046}]\r\nProp3=19,0\r\n[InternetShortcut]\r\nIDList=\r\nIconIndex=0\r\nURL=steam://rungameid/570\r\nIconFile=C:\\Steam\\dota.ico\r\n";
        Assert.Equal("steam://rungameid/570", UrlShortcut.Parse(steam)?.OriginalString);
        Assert.Null(UrlShortcut.Program(UrlShortcut.Parse(steam)!));
        Assert.Equal("https://example.com/", UrlShortcut.Parse("[InternetShortcut]\nurl = https://example.com/\n")?.AbsoluteUri);
        Assert.Null(UrlShortcut.Parse("[Other]\nURL=https://example.com/\n"));
        Assert.Null(UrlShortcut.Parse("[InternetShortcut]\nURL=not a url\n"));
        var file = UrlShortcut.Parse("[InternetShortcut]\nURL=file:///C:/scripts/run.bat\n")!;
        Assert.Equal("run.bat", UrlShortcut.Program(file));
    }

    [Fact]
    public void AudioDecodeAndDownmix()
    {
        var into = new List<float>();
        // Two stereo float frames: (1, -1) and (0.5, 0.5).
        var bytes = new[] { 1f, -1f, 0.5f, 0.5f }.SelectMany(BitConverter.GetBytes).ToArray();
        var loud = AudioMath.AppendMono(bytes, SampleKind.Float32, 2, into);
        Assert.Equal(new[] { 0f, 0.5f }, into);
        Assert.Equal(0.5f, loud);

        into.Clear();
        AudioMath.AppendMono(BitConverter.GetBytes((short)-16384), SampleKind.Int16, 1, into);
        Assert.Equal(-0.5f, into[0], 4);

        into.Clear();
        // 24-bit little endian: 0x400000 is +0.5, 0xC00000 is -0.5.
        AudioMath.AppendMono(new byte[] { 0, 0, 0x40, 0, 0, 0xC0 }, SampleKind.Int24, 1, into);
        Assert.Equal(0.5f, into[0], 4);
        Assert.Equal(-0.5f, into[1], 4);

        into.Clear();
        AudioMath.AppendMono(new byte[] { 1, 2, 3 }, SampleKind.Int16, 2, into);   // partial frame
        Assert.Empty(into);
    }

    private static float[] Sine(double hz, int rate, double seconds) =>
        Enumerable.Range(0, (int)(rate * seconds)).Select(i => (float)Math.Sin(2 * Math.PI * hz * i / rate)).ToArray();

    private static double Rms(float[] x, int skip) => Math.Sqrt(x.Skip(skip).Take(x.Length - 2 * skip).Average(v => (double)v * v));

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    [InlineData(16000)]
    [InlineData(8000)]
    public void ResampleKeepsSpeechAndLength(int rate)
    {
        var output = AudioMath.Resample(Sine(1000, rate, 0.5), rate);
        Assert.Equal(8000, output.Length);
        // A 1 kHz tone keeps its level (RMS of a unit sine is 0.707).
        Assert.InRange(Rms(output, 200), 0.68, 0.73);
        // And its pitch: about 2 zero crossings per period, 1000 periods a second, half a second.
        var crossings = 0;
        for (int i = 201; i < output.Length - 200; i++) if (Math.Sign(output[i]) != Math.Sign(output[i - 1])) crossings++;
        Assert.InRange(crossings, (int)(0.95 * 2 * 1000 * (output.Length - 400) / 16000.0), (int)(1.05 * 2 * 1000 * (output.Length - 400) / 16000.0));
    }

    [Fact]
    public void ResampleRemovesSoundAboveTheNewNyquist()
    {
        // 11 kHz would fold back to 5 kHz at 16 kHz without the filter.
        var output = AudioMath.Resample(Sine(11000, 48000, 0.5), 48000);
        Assert.True(Rms(output, 200) < 0.02, $"rms {Rms(output, 200)}");
        Assert.Empty(AudioMath.Resample(Array.Empty<float>(), 48000));
    }

    [Fact]
    public void SpeechThreads()
    {
        Assert.Equal(2, AudioMath.Threads(1));
        Assert.Equal(2, AudioMath.Threads(2));
        Assert.Equal(7, AudioMath.Threads(8));
        Assert.Equal(8, AudioMath.Threads(32));
    }

    [Fact]
    public void ParakeetIsPinned()
    {
        var m = SpeechModels.Parakeet;
        Assert.StartsWith("https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/", m.Url);
        Assert.Equal(482_440_461, m.Size);
        Assert.Equal(64, m.Sha256.Length);
        Assert.True(m.Archive);
        Assert.Same(SpeechModels.Parakeet, SpeechModels.For(SpeechEngine.Parakeet, "small.en"));
        Assert.Same(SpeechModels.WhisperSmall, SpeechModels.For(SpeechEngine.Whisper, "small.en"));
        Assert.Same(SpeechModels.WhisperBase, SpeechModels.For(SpeechEngine.Whisper, "anything"));
    }

    [Fact]
    public void InstalledNeedsEveryFileAndTheMarker()
    {
        var m = SpeechModels.Parakeet;
        var files = m.Files.ToDictionary(f => Path.Combine(m.Id, f), _ => (long?)1000);
        string? marker = m.Sha256;
        bool Check() => SpeechModels.Installed(m, p => files.TryGetValue(p, out var s) ? s : null, p => p == Path.Combine(m.Id, SpeechModels.Marker) ? marker : null);
        Assert.True(Check());
        marker = null;
        Assert.False(Check());
        marker = m.Sha256;
        files.Remove(Path.Combine(m.Id, "joiner.int8.onnx"));
        Assert.False(Check());

        var w = SpeechModels.WhisperBase;
        Assert.True(SpeechModels.Installed(w, p => p == "ggml-base.en.bin" ? w.Size : null, _ => null));
        Assert.False(SpeechModels.Installed(w, p => p == "ggml-base.en.bin" ? w.Size - 1 : null, _ => null));
    }

    [Fact]
    public void ResumeRules()
    {
        Assert.Equal(0, SpeechModels.ResumeFrom(0, 100));
        Assert.Equal(40, SpeechModels.ResumeFrom(40, 100));
        Assert.Equal(100, SpeechModels.ResumeFrom(100, 100));
        Assert.Equal(0, SpeechModels.ResumeFrom(140, 100));

        Assert.Equal(SpeechModels.Next.Append, SpeechModels.AfterRange(206, 40, 40, 40, 100));
        Assert.Equal(SpeechModels.Next.Restart, SpeechModels.AfterRange(206, 40, 0, 40, 100));
        Assert.Equal(SpeechModels.Next.Restart, SpeechModels.AfterRange(200, 40, null, 40, 100));
        Assert.Equal(SpeechModels.Next.Complete, SpeechModels.AfterRange(416, 100, null, 100, 100));
        Assert.Equal(SpeechModels.Next.Restart, SpeechModels.AfterRange(416, 60, null, 60, 100));
        Assert.Equal(SpeechModels.Next.Fail, SpeechModels.AfterRange(404, 40, null, 40, 100));
    }

    [Fact]
    public void ChecksumAndArchiveEntries()
    {
        var m = SpeechModels.Parakeet;
        Assert.Null(SpeechModels.Check(m, m.Size, m.Sha256.ToUpperInvariant()));
        Assert.NotNull(SpeechModels.Check(m, m.Size - 1, m.Sha256));
        Assert.NotNull(SpeechModels.Check(m, m.Size, new string('0', 64)));

        Assert.Equal("encoder.int8.onnx", SpeechModels.Entry(m, m.Folder + "/encoder.int8.onnx"));
        Assert.Equal("tokens.txt", SpeechModels.Entry(m, "./" + m.Folder + "/tokens.txt"));
        Assert.Null(SpeechModels.Entry(m, m.Folder + "/test_wavs/0.wav"));
        Assert.Null(SpeechModels.Entry(m, "../" + m.Folder + "/tokens.txt"));
        Assert.Null(SpeechModels.Entry(m, m.Folder + "/../tokens.txt"));
        Assert.Null(SpeechModels.Entry(m, "/etc/tokens.txt"));
        Assert.Null(SpeechModels.Entry(m, "other/tokens.txt"));
        Assert.True(SpeechModels.SpaceNeeded(m) > m.Size * 2);
    }

    [Fact]
    public void WhisperPromptIsShortAndUnique()
    {
        var p = SpeechModels.Prompt(new[] { "Notepad", "notepad", " ", "Google Chrome", "Visual Studio Code" });
        Assert.Equal("Notepad, Google Chrome, Visual Studio Code", p);
        Assert.True(SpeechModels.Prompt(Enumerable.Range(0, 500).Select(i => "App number " + i)).Length <= 600);
    }
}
