using System.Diagnostics;
using System.IO;
using Coflow.Core;

namespace Coflow.App;

/// <summary>
/// Watching a video live. While a request watches, the sound of the PC is recorded and turned into text piece by piece, and
/// a picture is kept whenever the image changes. Each watch step hands the AI what is new since the last one, so it can
/// answer or act while the video goes on. Nothing is written to disk.
/// </summary>
internal sealed partial class Engine
{
    /// <summary>Speech to text for the sound of a video, on this PC. Set by the app; null where no speech engine is set up.</summary>
    public Func<float[], CancellationToken, Task<string>>? Hearing { get; set; }

    /// <summary>For checks only: a folder where each kept scene is written, to see what the AI was shown.</summary>
    internal static string? FramesFolder;

    internal sealed class Viewing : IDisposable
    {
        public readonly Front Front;
        public readonly bool Quiet;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public readonly CancellationTokenSource Stop = new();
        public Ears? Ears;
        public string? Deaf;
        public readonly List<(double At, Glimpse Picture)> Frames = new();
        public readonly List<string> Heard = new();
        public double HeardTo, StillSince;
        public int FramesTold, HeardTold;
        public bool Reminded, CheckedIn, Sounded, ToldMuted;
        public Task? Loop;
        public readonly SemaphoreSlim Hearing = new(1, 1);
        public Viewing(Front front, bool quiet) { Front = front; Quiet = quiet; }
        public void Dispose() { Stop.Cancel(); Ears?.Dispose(); }
    }

    private void StopWatching(Job j)
    {
        if (j.Viewing is not { } v) return;
        j.Viewing = null;
        v.Dispose();
    }

    private static double Rms(float[] a) { double p = 0; foreach (var x in a) p += x * x; return a.Length == 0 ? 0 : Math.Sqrt(p / a.Length); }

    /// <summary>Turns the sound since the last piece into a line of text with its times.</summary>
    private async Task HearUpTo(Viewing v, bool all)
    {
        if (v.Ears is not { } ears || Hearing is not { } hear) return;
        await v.Hearing.WaitAsync();
        try
        {
            var from = v.HeardTo;
            var (audio, end) = ears.Since(from);
            if (audio.Length < AudioMath.SpeechRate / 2) return;
            // Sentence by sentence: a piece ends at a pause, so it is there as soon as the sentence is, and no word is cut in two.
            // Without a pause it ends after Piece seconds; all takes everything, as when the watching stops.
            var pause = Watching.LastPause(audio);
            if (!all && pause < 0 && audio.Length < Watching.Piece * AudioMath.SpeechRate) return;
            if (!all && pause > 0) { audio = audio[..pause]; end = from + pause / (double)AudioMath.SpeechRate; }
            if (!all && pause < 0 && Watching.Heard(Rms(audio)) == false) { v.HeardTo = end; return; }
            v.HeardTo = end;
            var words = (await hear(audio, v.Stop.Token)).Trim();
            if (words.Length > 0) lock (v.Heard) v.Heard.Add($"heard at watch {Watching.Time(from)}-{Watching.Time(end)}: {words}");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Native.Log("hear", e); }
        finally { v.Hearing.Release(); }
    }

    private Viewing StartWatching(Job j, Front front)
    {
        var v = new Viewing(front, j.Quiet);
        try { v.Ears = new Ears(Native.Pid(front.Hwnd)); }
        catch (Exception e) { v.Deaf = "the sound of the PC could not be recorded"; Native.Log("ears", e); }
        if (Hearing is null) v.Deaf = "speech to text is not set up in Coflow, so nothing was heard";
        var pictures = settings.Pictures != "off";
        v.Loop = Task.Run(async () =>
        {
            Glimpse? last = null, before = null;
            while (!v.Stop.IsCancellationRequested)
            {
                var tick = Stopwatch.StartNew();
                if (pictures)
                {
                    try
                    {
                        var now = Eyes.Take(v.Front, false, v.Quiet);
                        // Any change means the video still moves; only a new scene is kept, so a ticking time counter neither ends a watch nor fills the turn with pictures.
                        if (before is null || Eyes.Differs(before, now)) v.StillSince = v.Clock.Elapsed.TotalSeconds;
                        before = now;
                        if (last is null || Eyes.NewScene(last, now))
                        {
                            lock (v.Frames) v.Frames.Add((v.Clock.Elapsed.TotalSeconds, now)); last = now;
                            if (FramesFolder is { } keep) try { File.WriteAllBytes(Path.Combine(keep, $"scene-{j.Id}-{v.Clock.Elapsed.TotalSeconds:000.0}.jpg"), now.Jpeg); } catch (IOException) { }
                        }
                    }
                    catch (Exception e) when (e is Miss or InvalidOperationException) { }
                }
                _ = HearUpTo(v, false);
                var rest = 1000 - (int)tick.ElapsedMilliseconds;
                if (rest > 0) try { await Task.Delay(rest, v.Stop.Token); } catch (OperationCanceledException) { }
            }
        });
        return v;
    }

    /// <summary>One watch step: waits for the time asked, then puts what is new into the turn.</summary>
    private async Task WatchStep(Job j, Front front, Step.Watch w, List<string> history, List<string> text)
    {
        if (j.Viewing is { } old && old.Front.Hwnd != front.Hwnd) StopWatching(j);
        var v = j.Viewing ??= StartWatching(j, front);
        j.Watched.Add(front.Hwnd);
        Show(j, w.ToEnd ? "Watching until it ends" : w.For is { } f ? "Listening for " + Prompt.Quote(f, 30) : "Watching");
        var until = v.Clock.Elapsed.TotalSeconds + w.Seconds;
        int heardBefore; lock (v.Heard) heardBefore = v.Heard.Count;
        int framesBefore; lock (v.Frames) framesBefore = v.Frames.Count;
        var checkingIn = false; var why = "the time asked"; bool? wasNow = null; var began = v.Clock.Elapsed.TotalSeconds; var muted = false; var repeating = false; var gone = false;
        while (v.Clock.Elapsed.TotalSeconds < until)
        {
            await Task.Delay(200, j.Token);
            var t = v.Clock.Elapsed.TotalSeconds;
            // The window was closed: nothing more can play there.
            if (!Native.IsWindow(front.Hwnd)) { why = "the window closing"; gone = true; break; }
            var title = Native.Title(front.Hwnd);
            var playing = Watching.Playing(title) || Ears.Sounding(front.Exe);
            if (playing != wasNow) { Trace?.Invoke($"  SOUND {(playing ? "playing" : "not playing")} at {t:0.0} s"); wasNow = playing; }
            v.Sounded |= playing;
            var quiet = v.Ears?.QuietFor ?? 99;
            var over = Watching.Ended(t, quiet, t - v.StillSince, playing, v.Sounded) ? "the end (quiet and still)" : Watching.Stopped(v.Sounded, playing, quiet) ? "the sound stopping" : null;
            if (w.ToEnd && over is not null) { why = over; break; }
            // The first words heard come again: it started over from the beginning. To the end means once through, so that is the end.
            // Only the start counts, so a chorus or a repeated phrase in the middle does not.
            if (w.ToEnd) { List<string> all; lock (v.Heard) all = v.Heard.ToList(); if (all.Count > heardBefore && all.Count > 3 && Watching.Again(all[^1], all.Take(3))) { why = "the video repeating"; repeating = true; break; } }
            // It plays, yet not a sound came: a muted player (as sites autoplay) or the volume at 0. Waiting longer hears nothing more.
            int heardSoFar; lock (v.Heard) heardSoFar = v.Heard.Count;
            if (!v.ToldMuted && v.Ears is not null && v.Deaf is null && playing && heardSoFar == 0 && t - began >= 5 && quiet >= 5) { v.ToldMuted = muted = true; why = "silence while it plays"; break; }
            // To the end, but once at the first new scene the AI gets a look: what it wanted may be shown there, and the rest can wait.
            if (w.ToEnd && !v.CheckedIn) { int scenes; lock (v.Frames) scenes = v.Frames.Count; if (scenes > Math.Max(framesBefore, 1)) { v.CheckedIn = checkingIn = true; why = "a first new scene"; break; } }
            // Live: new words are news. The AI hears them now, not at the end of the time it asked for.
            if (!w.ToEnd)
            {
                List<string> newWords; lock (v.Heard) newWords = v.Heard.Skip(heardBefore).ToList();
                // Waiting for something: only those words end it, or the video's end. Else new words do, unless the page already shows them as text.
                // A new scene is news too, for what is shown rather than said. The first picture is the start, not a change.
                int framesNow; lock (v.Frames) framesNow = v.Frames.Count;
                var newScene = framesNow > Math.Max(framesBefore, 1);
                if (w.For is { } wanted)
                {
                    if (newWords.Any(l => Watching.Holds(l, wanted))) { why = "the words waited for"; break; }
                    if (over is not null) { why = over; break; }
                }
                else if (newWords.Any(l => !Watching.Known(l, j.Seen))) { why = "new words"; break; }
                else if (newScene) { why = "a new scene"; break; }
            }
        }
        Trace?.Invoke($"  WATCH ended by {why} at {v.Clock.Elapsed.TotalSeconds:0.0} s" + (v.Ears is { OwnSound: true } ? ", the program's own sound" : ""));
        // Going on later: only up to the last pause, so the next piece starts at a word. Ending: everything.
        await HearUpTo(v, w.ToEnd);
        List<string> words; List<(double At, Glimpse Picture)> fresh;
        lock (v.Heard) { words = v.Heard.Skip(v.HeardTold).ToList(); v.HeardTold = v.Heard.Count; }
        lock (v.Frames) { fresh = v.Frames.Skip(v.FramesTold).ToList(); v.FramesTold = v.Frames.Count; }
        var at = Watching.Time(v.Clock.Elapsed.TotalSeconds);
        if (v.Deaf is { } deaf && v.HeardTold == 0) history.Add("note: " + deaf + "; only pictures were kept");
        if (!v.Reminded && !j.Text.Contains("normal speed", StringComparison.OrdinalIgnoreCase)) { v.Reminded = true; history.Add("note: if the owner wants something out of this video and its player has a speed control, set it to the fastest up to 2x now, before you watch on"); }
        // A dialog over the video that no step of the AI's opened: the owner's doing (closing the window) or the app's. Theirs to answer.
        if (!gone && j.Quiet && Behind.Top(front.Hwnd) is var top && top != 0 && top != front.Hwnd)
            history.Add("note: a window came up over the video while you watched, not from a step of yours (perhaps the owner closing it). Do not answer it for them: tell the owner what it asks, with what you heard and saw until then");
        if (gone) history.Add("failed: the window of the video was closed while watching; say what was heard and seen until then");
        if (repeating) history.Add("note: words heard before came again, so the video started over (it may play in a loop). You have heard it once through");
        if (muted) history.Add("note: the video plays but no sound is heard. It may be muted or its volume at 0: unmute it or turn the volume up, then watch again. If it has no sound, say so and watch the pictures");
        if (words.Count == 0 && fresh.Count == 0) { history.Add($"watched until {at}: nothing new was heard or shown. The video may be paused, muted or over"); return; }
        foreach (var line in words) text.Add(line);
        // The words stay for the whole request; only the newest pictures go along, as they cost far more.
        while (text.Count(l => l.StartsWith("heard ", StringComparison.Ordinal)) > 60) text.Remove(text.First(l => l.StartsWith("heard ", StringComparison.Ordinal)));
        var picked = Watching.Pick(fresh.Count).Select(i => fresh[i]).ToList();
        if (picked.Count > 0)
        {
            var (first, rest) = (picked[0], picked.Skip(1).ToList());
            j.Picture = new Glimpse(first.Picture.Jpeg, first.Picture.Width, first.Picture.Height, first.Picture.Area, false)
            {
                Also = rest.Select(p => (p.Picture, "picture at " + Watching.Time(p.At))).ToList(),
            };
            j.PictureFront = front; j.PictureWindow = Eyes.WindowArea(front.Hwnd); j.Looks += picked.Count;
        }
        history.Add($"watched until {at}: {words.Count} new pieces of words heard, {picked.Count} pictures where the image changed" + (picked.Count > 0 ? $" (the first at {Watching.Time(picked[0].At)})" : "")
            + (checkingIn ? ". A new scene began before the end. If it shows what the owner wants, answer now; else write watch end again to go on to the end" : ". Answer or act as soon as you can; write watch again to go on"));
    }
}
