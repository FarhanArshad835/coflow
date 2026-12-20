namespace OsmoDive.Core.Tests;

// Pure rules behind the Windows speed changes: the short mic tail, the quick settle check and the app-name cache.
public class WindowsSpeedTests
{
    private const int Rate = 48000;

    private static List<float> Take(float speech, int speechMs, float end, int endMs)
    {
        var list = new List<float>();
        for (int i = 0; i < Rate * speechMs / 1000; i++) list.Add(i % 2 == 0 ? speech : -speech);
        for (int i = 0; i < Rate * endMs / 1000; i++) list.Add(i % 2 == 0 ? end : -end);
        return list;
    }

    [Fact]
    public void TailEndsOnceTheLastWordIsOver()
    {
        // Talk at 0.5, then 200 ms of room noise at 1 %: quiet, the tail may end.
        Assert.True(AudioMath.TailQuiet(Take(0.5f, 800, 0.005f, 200), Rate, 0.5f));
        // Still talking at the end: keep recording.
        Assert.False(AudioMath.TailQuiet(Take(0.5f, 800, 0.5f, 200), Rate, 0.5f));
        // A soft ending such as "s" at 8 % of the peak keeps the tail going.
        Assert.False(AudioMath.TailQuiet(Take(0.5f, 800, 0.04f, 200), Rate, 0.5f));
        // Quiet for only 100 ms of the 150 ms window: a stop consonant may still come.
        Assert.False(AudioMath.TailQuiet(Take(0.5f, 800, 0.005f, 100), Rate, 0.5f));
        // A noisy room above 6 % of a quiet speaker never ends early: the full 250 ms tail runs, as before.
        Assert.False(AudioMath.TailQuiet(Take(0.1f, 800, 0.02f, 300), Rate, 0.1f));
        // Not enough audio yet to judge.
        Assert.False(AudioMath.TailQuiet(Take(0.5f, 50, 0f, 0), Rate, 0.5f));
        // A take that was never loud is silence and is dropped anyway.
        Assert.True(AudioMath.TailQuiet(Take(0.005f, 800, 0.005f, 200), Rate, 0.005f));
        Assert.False(AudioMath.TailQuiet(new List<float>(), 0, 0.5f));
    }

    private static Glance G(bool whole, params int[] nodes) => new(nodes, whole);

    [Fact]
    public void TailThresholdIsThreePercentOfTheSpokenPeak()
    {
        // 4 % of the peak at the end: still a sound, keep recording. 2 %: quiet.
        Assert.False(AudioMath.TailQuiet(Take(0.5f, 800, 0.02f, 200), Rate, 0.5f));
        Assert.True(AudioMath.TailQuiet(Take(0.5f, 800, 0.01f, 200), Rate, 0.5f));
    }

    [Fact]
    public void SpeechPeakLeavesOutKeyClicks()
    {
        var take = Take(0.2f, 1000, 0f, 0);
        take[100] = 0.9f;                 // press click in the first 100 ms
        take[take.Count - 200] = 0.95f;   // release click in the last 50 ms before key up
        Assert.Equal(0.2f, AudioMath.SpeechPeak(take, Rate, take.Count), 4);
        // A click in the middle of the speech is speech as far as the peak goes.
        take[Rate / 2] = 0.7f;
        Assert.Equal(0.7f, AudioMath.SpeechPeak(take, Rate, take.Count), 4);
        // Too short to cut: the whole take.
        var tiny = new List<float> { 0.1f, 0.3f };
        Assert.Equal(0.3f, AudioMath.SpeechPeak(tiny, Rate, 2), 4);
        Assert.Equal(0f, AudioMath.SpeechPeak(new List<float>(), Rate, 5));
        // With clicks only, the take reads as silence-level and the tail may end at once.
        var clicks = Take(0f, 1000, 0f, 0); clicks[10] = 0.9f;
        Assert.True(AudioMath.TailQuiet(clicks, Rate, AudioMath.SpeechPeak(clicks, Rate, clicks.Count)));
    }

    [Fact]
    public void PrefixChecksNeedThreeInARow()
    {
        Assert.Equal(1, Settling.Needed(G(true, 1), G(true, 1)));
        Assert.Equal(2, Settling.Needed(G(false, 1), G(true, 1)));
        Assert.Equal(2, Settling.Needed(G(true, 1), G(false, 1)));
        Assert.Equal(2, Settling.Needed(G(false, 1), G(false, 1)));
    }

    [Fact]
    public void SettleCheckNeedsTwoReadsThatAgree()
    {
        Assert.True(Settling.Steady(G(true, 1, 2, 3), G(true, 1, 2, 3)));
        Assert.False(Settling.Steady(G(true, 1, 2, 3), G(true, 1, 2, 4)));
        // A whole read that grew (a list filled in) is not settled.
        Assert.False(Settling.Steady(G(true, 1, 2, 3), G(true, 1, 2, 3, 4)));
        Assert.False(Settling.Steady(null, G(true, 1)));
        Assert.False(Settling.Steady(G(true, 1), null));
        Assert.False(Settling.Steady(G(true), G(true)));
        // The quick checks must fit the old 1.2 s cap with room for the full read.
        Assert.True(Settling.FirstMs + Settling.EveryMs * 2 < Settling.Most);
    }

    [Fact]
    public void SettleCheckComparesTheSharedStartWhenOutOfTime()
    {
        var long1 = Enumerable.Range(0, 300).ToArray();
        var cut = long1.Take(120).ToArray();
        // A slow PC reads a different number of controls each time: the shared start decides.
        Assert.True(Settling.Steady(G(false, cut), G(false, long1)));
        Assert.True(Settling.Steady(G(true, long1), G(false, cut)));
        var changed = (int[])cut.Clone(); changed[50] = -1;
        Assert.False(Settling.Steady(G(false, changed), G(true, long1)));
        // Too short a start to judge a long window.
        Assert.False(Settling.Steady(G(false, long1.Take(20).ToArray()), G(false, long1)));
        // A small window: a cut read must hold all of it.
        Assert.False(Settling.Steady(G(false, 1, 2, 3), G(true, 1, 2, 3, 4, 5)));
        Assert.True(Settling.Steady(G(false, 1, 2, 3, 4, 5), G(true, 1, 2, 3, 4, 5)));
    }

    [Fact]
    public void AppNameCacheKeepsOrderAndCleansLines()
    {
        var names = AppNameCache.Parse("Notepad\r\n Google Chrome \n\n\nVisual Studio Code\n");
        Assert.Equal(new[] { "Notepad", "Google Chrome", "Visual Studio Code" }, names);
        Assert.Equal("Notepad\nGoogle Chrome\nVisual Studio Code\n", AppNameCache.Format(names));
        Assert.Equal(new[] { "A B" }, AppNameCache.Clean(new[] { "A\nB" }));
        Assert.Equal(AppNameCache.Most, AppNameCache.Clean(Enumerable.Range(0, 5000).Select(i => "App " + i)).Count);
    }

    [Fact]
    public void AppNameCacheMatchesOnTheInstructionsOnly()
    {
        var a = new[] { "Notepad", "Google Chrome" };
        Assert.True(AppNameCache.SamePrompt(a, new[] { "Google Chrome", "Notepad" }));   // the prompt sorts the names
        Assert.False(AppNameCache.SamePrompt(a, new[] { "Notepad", "Google Chrome", "Spotify" }));
        // Names past the first 150 never reach the prompt, so a change there keeps the early sessions.
        var many = Enumerable.Range(0, 200).Select(i => $"App {i:D3}").ToList();
        var changed = many.Take(199).Append("Something new").ToList();
        Assert.True(AppNameCache.SamePrompt(many, changed));
    }

    [Fact]
    public void AppNameCacheFileRoundTrip()
    {
        var folder = Path.Combine(Path.GetTempPath(), "osmodive-test-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(folder, AppNameCache.FileName);
        try
        {
            Assert.Empty(AppNameCache.Read(file));
            AppNameCache.Write(file, new[] { "Notepad", "Calculator" });
            Assert.Equal(new[] { "Notepad", "Calculator" }, AppNameCache.Read(file));
            AppNameCache.Write(file, new[] { "Paint" });
            Assert.Equal(new[] { "Paint" }, AppNameCache.Read(file));
            Assert.Single(Directory.GetFiles(folder));   // no temporary files left behind
            // A file over 64 KB is not read.
            File.WriteAllText(file, string.Concat(Enumerable.Repeat("Some App Name\n", 6000)));
            Assert.True(new FileInfo(file).Length > AppNameCache.MostBytes);
            Assert.Empty(AppNameCache.Read(file));
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }
}
