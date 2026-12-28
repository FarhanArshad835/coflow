using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Coflow.Core;

namespace Coflow.App;

/// <summary>A failure the owner sees as it is. It ends the request.</summary>
internal class DiveError(string message) : Exception(message);

/// <summary>A step that could not be done here. The plan may recover from it.</summary>
internal sealed class Miss(string text) : Exception(text)
{
    public string Text => Message;
}

internal enum Phase { Idle, Listening, Thinking, Acting, Asking }

/// <summary>
/// The request loop: look, plan, check, act (the Windows twin of Engine.swift). It runs on the UI thread; screen
/// reading runs on worker threads. One request runs at a time; later ones wait in a short queue.
/// Later: up to three requests at once, early plans while the owner is still talking, opening apps named early.
/// </summary>
internal sealed partial class Engine
{
    private sealed class Mark
    {
        public string Lane = "", Why = "";
        public double Scan;
        public bool Asked, Failed, Stopped, Said, Read, Ignored;
        public int Rounds, Mismatched, Steps, Settles, Checks;
        public double? Brain, First, Speech, Tail;
        public double Settle;
    }

    private sealed class Job(int id, string text)
    {
        public int Id { get; } = id;
        public string Text { get; } = text;
        public string Line = text;
        public readonly CancellationTokenSource Cts = new();
        public CancellationToken Token => Cts.Token;
        public readonly Mark Mark = new();
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public Front? Home;
        public string? Start;
        public List<string> Trail = new();
        public bool Ended;
        /// <summary>The newest picture the AI got, and the window it was taken of. Good only until the next step acts.</summary>
        public Draft? Draft;
        /// <summary>Every word seen on the screen during this request.</summary>
        public readonly HashSet<string> OnScreen = new();
        /// <summary>Windows where words were typed that a click could send. A search box holds nothing to send.</summary>
        public readonly HashSet<nint> Typed = new();
        public readonly HashSet<string> Agreed = new();
        /// <summary>How far beside the mouse things hang when they are carried in this window, from the last drag.</summary>
        public (nint Window, double X, double Y) Hang;
        /// <summary>Where the last carried thing was put down.</summary>
        public (nint Window, RectD Area)? Dropped;
        /// <summary>Something other than a click ran since the picture was taken, so things may have moved.</summary>
        public bool Shifted;
        /// <summary>Places clicked since the picture was taken.</summary>
        public readonly List<PointD> Dabs = new();
        /// <summary>Windows this request already worked in. Going back to one shows nothing new, so it needs no question.</summary>
        public readonly HashSet<nint> Been = new();
        /// <summary>What the window showed just before the last click or key, so the next look knows when its result is there.</summary>
        public (nint Window, string Title, Glance Glance)? Was;
        /// <summary>A program is typing. It writes short words quickly one after the other, so they go in as keys.</summary>
        public bool Quick;
        /// <summary>The last program of this request that did something, so it can go on after an advert without being written again.</summary>
        public (string Name, string Code)? Ran;
        /// <summary>The program that did most of this request. It is kept only when the request was finished.</summary>
        public (string Name, string Code, string Outcome, int Actions)? Program;
        /// <summary>The open windows the AI was shown, in its order.</summary>
        public List<(nint Hwnd, Front Front, Place Place)> Places = new();
        /// <summary>The controls stayed the same after the last steps. The next picture tells whether anything happened.</summary>
        public bool Still; public Glimpse? Before;
        /// <summary>The picture the plan of this round was made from. Drags use it all round long; the window must not move.</summary>
        public Glimpse? View; public Front? ViewFront; public RectD ViewWindow;
        /// <summary>The window an open step brought up. A new window can lose the front again while it is still starting.</summary>
        public nint Opened;
        /// <summary>That window is new and not looked at yet: it is still fading in, so a picture would show it half drawn.</summary>
        public bool Fading;
        public Glimpse? Picture;
        public Front? PictureFront;
        public RectD PictureWindow;
        public int Looks;
        public bool PictureFailed;
        /// <summary>Works in <see cref="Behind"/> without the owner's mouse and keyboard. 0 means that there is no window yet.</summary>
        public bool Quiet; public nint Behind;
        /// <summary>The owner used another window meanwhile, lent the mouse and keyboard, or did not want to.</summary>
        public bool Touched, Borrowed, Refused;
        /// <summary>The field the last background click put the cursor in.</summary>
        public Item? Field;
        /// <summary>Sent by a program on this PC (lib Ask), not typed or said by the owner. <see cref="Owners"/> are that program's windows.</summary>
        public bool External; public HashSet<nint> Owners = new();
        /// <summary>Who sent an External request, as AskerName gives it: only the same program may add to it or stop it.</summary>
        public string Asker = "";
        /// <summary>What that program added while the request ran (ask -Tell).</summary>
        public readonly List<string> Added = new();
        /// <summary>The request and what was added to it: the words the safety rules go by, as an address said in an addition counts.</summary>
        public string Said => Added.Count == 0 ? Text : Text + "\n" + string.Join("\n", Added);
        /// <summary>A video this request watches now (EngineWatch).</summary>
        public Viewing? Viewing;
        /// <summary>Windows this request watched a video in. A change there is the video going on or ending, not news.</summary>
        public readonly HashSet<nint> Watched = new();
        public bool SpeedTold, TranscriptTold;
        /// <summary>Page steps through the Coflow extension: the page read last, its controls by ref, the tab worked in.</summary>
        public string PageUrl = "";
        public readonly Dictionary<string, (string Role, string Name)> PageControls = new();
        public readonly List<string> PageText = new();
        public bool PageDebugger, PageNoted, PageStale;
        public int PageTab, PageBrowser;
        public List<int> PageTabs = new();
        public readonly HashSet<int> PageTabsOpened = new();
        /// <summary>Recorded: the pictures for the GIF.</summary>
        public bool Recording, Wrapped; public readonly List<byte[]> Film = new();
        /// <summary>The page text the AI was last given, so words it can already read are not news when heard.</summary>
        public string Seen = "";
        public TaskCompletionSource<(bool Ok, string Said)>? Result;
        /// <summary>All of its text is selected, so the next words replace it.</summary>
        public bool Selected;
        /// <summary>The drop-down this request opened. Choosing without the mouse leaves some of them open.</summary>
        public Item? Unfolded;
        public void Acted() { Mark.Steps++; Mark.First ??= Clock.Elapsed.TotalMilliseconds; }
    }

    public const string AdminText = "That app runs as administrator, so Windows blocks Coflow from controlling it.";
    public const string InstallText = "Claude Code for Windows is not installed. Open PowerShell and run: irm https://claude.ai/install.ps1 | iex. Then run claude and sign in.";
    public const string SignInText = "Open PowerShell, run claude and sign in, then try again.";

    public event Action? Changed;
    /// <summary>What a request from a program does, as it happens: each step done or failed, a question for the owner, an addition.</summary>
    public event Action<string>? Progress;
    private string lastReported = "";
    private void Report(Job j, string text)
    {
        if (!j.External || j.Ended || string.IsNullOrWhiteSpace(text) || text == lastReported) return;
        lastReported = text;
        Progress?.Invoke(text);
    }
    /// <summary>What the AI got and wrote, for the check tool only. The app never sets it, so nothing is logged.</summary>
    internal Action<string>? Trace { get; set; }
    /// <summary>For the check tool only: a click it names is reported as done but never happens, to prove that mistakes are noticed.</summary>
    internal Func<string, bool>? Lose;
    public string Status { get; private set; } = "";
    public string? Question { get; private set; }
    public bool Listening { get; private set; }
    public bool Visible { get; private set; }
    public Phase Phase { get; private set; }
    public bool Running => job is not null;
    /// <summary>The running request, or the one that just ended, came from a program: its steps and answer go back to it.</summary>
    public bool FromProgram => job is { External: true } || (job is null && lastFromProgram);
    private bool lastFromProgram;
    /// <summary>What the settings window says about the Claude plan.</summary>
    public string Claude { get; private set; } = "Checking Claude Code for Windows";
    public bool ClaudeReady { get; private set; }
    /// <summary>The owner stopped everything. Speech listens for this to drop the microphone.</summary>
    public event Action? Halted;
    /// <summary>Counts every stop. Words that were still being transcribed when it changed are dropped.</summary>
    public int Generation { get; private set; }

    private readonly Settings settings;
    // Made on a worker (MTA) thread: UI Automation calls must never wait on the UI thread, which may be the one they read.
    private readonly Screen screen = Task.Run(() => new Screen()).GetAwaiter().GetResult();
    private Apps? apps;
    private IBrain? fast, spare, strong;
    /// <summary>A second session for early plans, so finished words need not wait for the plan of half-typed ones.</summary>
    private IBrain? typist;
    private readonly Router router = new();
    /// <summary>The last eight requests, what came of them and where. Memory only, never on disk.</summary>
    private readonly List<(long At, Front? Home, Done Done)> talk = new();
    private readonly List<string> waiting = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private Job? job;
    private int count;
    private TaskCompletionSource<bool>? answer;
    private CancellationTokenSource? hide;
    private long grace;
    private Task<Shot?>? early;
    /// <summary>The last app in front that was not Coflow.</summary>
    public nint LastApp { get; set; }

    private readonly Programs programs = new(Path.Combine(Settings.LocalFolder, "programs"));
    private readonly Lessons lessons = new(Path.Combine(Settings.LocalFolder, "lessons.txt"));
    private static readonly string BrainFolder = Path.Combine(Settings.LocalFolder, "brain");
    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "brave.exe", "firefox.exe", "opera.exe", "vivaldi.exe", "arc.exe", "comet.exe",
    };
    public static bool IsBrowser(string exe) => Browsers.Contains(exe) || exe.Equals("chromium.exe", StringComparison.OrdinalIgnoreCase);
    private static readonly string[] YesWords = { "yes", "yes please", "yeah", "yep", "do it", "go ahead", "confirm" };

    /// <summary>Raised on a worker thread when the installed app names are known.</summary>
    public event Action<IReadOnlyList<string>>? AppsLoaded;

    public Engine(Settings settings) { this.settings = settings; }

    /// <summary>Bumped when the AI sessions are replaced, so a check of old sessions does not report on the new ones.</summary>
    private int brainsVersion;

    /// <summary>
    /// Reads the installed apps (their names go in the AI's instructions), starts the AI and checks the Claude sign-in.
    /// The app names of the last start are kept in a file (<see cref="AppNameCache"/>), so Claude Code can start and spend
    /// its slow first turn while the apps are still being read. When the apps on this PC changed, the sessions start again
    /// with the new names. On the first start there is no file, and the AI starts after the apps, as before.
    /// </summary>
    public async Task StartAsync()
    {
        try
        {
            var clock = Stopwatch.StartNew();
            var loading = Apps.LoadAsync();
            _ = Task.Run(Runner.Warm);
            var cached = AppNameCache.Read(Path.Combine(BrainFolder, AppNameCache.FileName));
            if (cached.Count > 0)
            {
                // A failure here is reported once the apps are read, by the start below.
                try { UseBrains(cached); }
                catch (BrainError) { cached.Clear(); }
            }
            var loaded = await loading;
            var appsMs = clock.Elapsed.TotalMilliseconds;
            var names = AppNameCache.Clean(loaded.Names);
            // Only the instructions matter: the same instructions mean the early sessions are the right ones.
            // Requests wait for apps (Handle), so no request can be using the early sessions when they are replaced here:
            // apps is set only after the swap. UseBrains marks Claude as checking (not ready) until the new check ends.
            var early = cached.Count > 0 && AppNameCache.SamePrompt(cached, names);
            if (!early && job is null) UseBrains(names);
            else if (!early) Native.Log("start", new InvalidOperationException("a request ran before the apps were read"));
            apps = loaded;
            AppsLoaded?.Invoke(loaded.Names.ToArray());
            AppNameCache.Write(Path.Combine(BrainFolder, AppNameCache.FileName), names);
            AppLog.Info("start", $"apps read in {(int)appsMs} ms ({names.Count}); AI started {(early ? "before" : "after")} the apps");
        }
        catch (BrainError e) { SetClaude(e.Message, false); }
        catch (Exception e)
        {
            Native.Log("start", e);
            SetClaude("Coflow could not start. Quit it from the tray and open it again.", false);
        }
    }

    public void Shutdown()
    {
        Stop();
        fast?.Stop(); spare?.Stop(); strong?.Stop(); typist?.Stop();
        screen.Dispose();
    }

    // ---- Claude ------------------------------------------------------------------------------------------------

    private void SetClaude(string text, bool ready) { Claude = text; ClaudeReady = ready; Changed?.Invoke(); }

    /// <summary>Starts new AI sessions with these app names, stops any earlier ones, and checks the Claude sign-in.</summary>
    private void UseBrains(IReadOnlyList<string> names)
    {
        var old = (fast, spare, strong);
        typist?.Stop();
        typist = settings.Model.Brains(BrainFolder, names, null).Spare;
        (fast, spare, strong) = settings.Model.Brains(BrainFolder, names, null);
        brainsVersion++;
        old.fast?.Stop(); old.spare?.Stop(); old.strong?.Stop();
        _ = CheckClaude();
    }

    /// <summary>
    /// Finds claude.exe, then spends the slow first turn now (the Mac warms the same way). A failure here means not installed
    /// or not signed in. The second quick session warms at the same time, as on the Mac, instead of after the check.
    /// </summary>
    public async Task CheckClaude()
    {
        if (fast is null) return;
        var version = brainsVersion;
        var clock = Stopwatch.StartNew();
        try
        {
            if (ClaudeSession.Executable() is null) { SetClaude(InstallText, false); Usage.Setup("claude_code", "failed", "not_installed"); return; }
        }
        catch (BrainError e) { SetClaude(e.Message, false); Usage.Setup("claude_code", "failed", "not_installed"); return; }
        SetClaude("Checking Claude Code for Windows", false);
        // The second quick session has its own slow first turn. Spend it now too, alongside the check.
        if (spare is not null && !ReferenceEquals(spare, fast)) spare.Warm();
        typist?.Warm();
        try
        {
            await foreach (var _ in fast.Lines("App: none\nTargets:\n(none)\nRequest: reply done")) { }
            if (version != brainsVersion) return;
            SetClaude("Claude Code for Windows, signed in", true);
            AppLog.Info("claude", $"ready in {(int)clock.Elapsed.TotalMilliseconds} ms");
            Usage.Setup("claude_code", "done");
        }
        catch (BrainError e) { if (version != brainsVersion) return; SetClaude(e.Message + " " + SignInText, false); Usage.Setup("claude_code", "failed", "signed_out"); }
        catch (OperationCanceledException) { if (version != brainsVersion) return; SetClaude("Claude Code for Windows is installed", false); }
    }

    private static string Explain(BrainError e)
    {
        try { if (ClaudeSession.Executable() is null) return InstallText; }
        catch (BrainError cmd) { return cmd.Message; }
        return e.Message.Contains("signed in", StringComparison.OrdinalIgnoreCase) ? e.Message + " " + SignInText : e.Message;
    }

    // ---- talking -----------------------------------------------------------------------------------------------

    /// <summary>The hotkey went down. Requests that run go on; a head start reads the screen while the owner talks.</summary>
    public void BeginListening()
    {
        if (Question is null)
        {
            // A running request keeps its app in front, and reads the screen itself.
            if (job is null)
            {
                StepAside();
                if (Front.Current() is { } front) early = Task.Run(() => screen.Scan(front));
            }
        }
        Listening = true;
        Phase = Phase.Listening;
        hide?.Cancel();
        Visible = true;
        Status = Question ?? "Listening";
        Changed?.Invoke();
    }

    public void Transcribing()
    {
        if (Question is null) { Status = "One moment"; Phase = Phase.Thinking; Changed?.Invoke(); }
    }

    /// <summary>The hold ended without words to act on.</summary>
    public void EndListening(string? message)
    {
        Listening = false;
        if (Question is not null) { Phase = Phase.Asking; Status = Question; Changed?.Invoke(); return; }
        if (job is not null) { Phase = Phase.Acting; Status = job.Line; Changed?.Invoke(); }
        else if (message is not null) Finish(message);
        else { Phase = Phase.Idle; Visible = false; Changed?.Invoke(); }
    }

    /// <summary>Speech times for the request that starts next. Times only.</summary>
    private (double Speech, double Tail)? heardTimes;

    /// <summary>Words from the microphone or the typed box. <paramref name="speechMs"/>: key up to words, <paramref name="tailMs"/>: the recording after key up.</summary>
    public void Heard(string text, double? speechMs = null, double? tailMs = null)
    {
        Listening = false;
        heardTimes = speechMs is { } sp ? (sp, tailMs ?? 0) : null;
        Handle(text);
        heardTimes = null;
    }

    /// <summary>Coflow's own windows, the taskbar, Start and search are never the thing to control: go back to the last app.</summary>
    public void StepAside()
    {
        var front = Native.GetForegroundWindow();
        if (LastApp != 0 && (front == 0 || Native.Pid(front) == Environment.ProcessId || Front.IsShell(front))) Native.Raise(LastApp);
    }

    /// <summary>The owner used the mouse or keyboard. While a question is open that is expected, so only Escape ends it.</summary>
    public void Touched(bool escape, nint window = 0, bool switching = false, bool typed = false)
    {
        // Typing in Coflow's browser window between requests makes it the owner's: it is not reused or closed any more.
        if (typed && !switching && window != 0 && window == kept && job is null) kept = 0;
        if (Question is not null) { if (escape) Reply(false); return; }
        // In the background they may go on working in another window.
        if (Theirs(window, switching)) return;
        if ((job is not null || Listening) && clock.ElapsedMilliseconds > grace) Halt();
    }

    /// <summary>The owner ends everything that runs.</summary>
    public void Halt()
    {
        if (job is { } j)
        {
            j.Mark.Stopped = true; Log(j);
            // A program that asked waits for an answer: without one it waits until its own time runs out.
            j.Result?.TrySetResult((false, "Stopped: the owner clicked or typed in the window this request was working in, or pressed stop. Nothing more was done."));
        }
        Stop();
        Finish("Stopped");
    }

    /// <summary>Stops the request, the queue, the question and the microphone. Used by stop, the session lock and quitting.</summary>
    public void Stop()
    {
        Generation++;
        if (job is { } j) { j.Ended = true; j.Cts.Cancel(); j.Result?.TrySetResult((false, "Stopped: Coflow was stopped, locked or closed. Nothing more was done.")); }
        job = null;
        waiting.Clear();
        early = null;
        Listening = false;
        Reply(false, grace: false);
        Halted?.Invoke();
    }

    /// <summary>The 700 ms grace covers the owner's own keys after a Yes or No. The reply that Stop makes does not get it.</summary>
    public void Reply(bool yes, bool grace = true)
    {
        Question = null;
        if (grace) this.grace = clock.ElapsedMilliseconds + 700;
        var a = answer; answer = null;
        a?.TrySetResult(yes);
        Changed?.Invoke();
    }

    public void Handle(string raw)
    {
        var text = raw.Trim();
        if (text.Length == 0) { EndListening(null); return; }
        if (Question is not null) { Reply(YesWords.Contains(Router.Key(text))); return; }
        text = OpenTalk.Direct(text) ?? text;
        if (job is not null && OpenTalk.Kind(text) == OpenTalkKind.Stop) { Halt(); return; }
        if (apps is null || fast is null || strong is null) { Finish(apps is null ? "Coflow is still starting. Try again in a moment." : Claude); return; }
        if (job is not null)
        {
            // People repeat themselves when nothing seems to happen. Doing it twice could send a message twice.
            var key = Router.Key(text);
            if (Router.Key(job.Text) == key || waiting.Any(w => Router.Key(w) == key)) { Finish("Already on it"); return; }
            // One request at a time on Windows for now. Later: up to three at once, as on the Mac.
            if (waiting.Count < 5) { waiting.Add(text); Status = "Next: " + text; Visible = true; Changed?.Invoke(); }
            return;
        }
        Begin(text);
    }

    // ---- planning while the owner types --------------------------------------------------------------------------

    /// <summary>A plan the AI makes for words still in the typed box. It is only read; nothing runs before Enter.</summary>
    private sealed class Draft(string text)
    {
        public readonly string Text = text;
        public IBrain Brain = null!;
        public readonly System.Threading.Channels.Channel<string> Lines = System.Threading.Channels.Channel.CreateUnbounded<string>();
        public Shot? Shot;
        public Glimpse? Picture;
        public RectD Window;
        public long At;
        public bool Over;
    }

    /// <summary>Early plans count toward the plan, so each request gets only a few.</summary>
    private const int MostDrafts = 5;
    private readonly List<Draft> running = new();
    private Draft? draft;
    private string? draftNext;
    private int drafts;
    private long lastTurn;

    /// <summary>The typed box opened. After a few idle minutes the AI's prompt cache is cold, so wake it while the owner types.</summary>
    public void Prepare()
    {
        draft = null; draftNext = null; drafts = 0;
        if (job is null && ClaudeReady && clock.ElapsedMilliseconds - lastTurn > 240_000) { lastTurn = clock.ElapsedMilliseconds; fast?.Warm(); spare?.Warm(); typist?.Warm(); }
    }

    /// <summary>The words in the typed box held still for a moment. Two early plans run at a time at most, each on its own session; the one for requests stays free.</summary>
    public void Drafting(string text, nint app)
    {
        text = text.Trim();
        if (job is not null || Question is not null || apps is null || spare is null || !ClaudeReady || text.Length < 4 || drafts >= MostDrafts) return;
        if (draft?.Text == text) return;
        // Stopping a turn costs a restart, so an older one is left to finish and the newest words go next.
        if ((running.All(r => r.Brain != spare) ? spare : running.All(r => r.Brain != typist) ? typist : null) is not { } free) { draftNext = text; return; }
        // These run at once without the AI, or open an app first: a plan for the screen as it is now would be wasted.
        if (OpensFirst(text) is not null || router.Match(text, clock.Elapsed.TotalSeconds) is Local.Steps or Local.Stop or Local.ClickPointer) return;
        if (Front.Of(app) is not { } front || Blocked(front)) return;
        drafts++;
        draftNext = null;
        var d = draft = new Draft(text) { Brain = free };
        running.Add(d);
        _ = Run(d, front, app);
    }

    private async Task Run(Draft d, Front front, nint app)
    {
        try
        {
            d.Shot = await Task.Run(() => screen.Scan(front));
            if (Live) { d.Window = Eyes.WindowArea(front.Hwnd); d.Picture = await Task.Run(() => Eyes.Take(front, false)); }
            if (d.Shot is null || (!d.Shot.HasPage && d.Picture is null)) throw new Miss("nothing to read");
            d.At = lastTurn = clock.ElapsedMilliseconds;
            var turn = Prompt.Turn(d.Shot.App, d.Shot.Targets, d.Text, Array.Empty<string>(), talk: Recent(), pictures: settings.Pictures != "off", picture: d.Picture);
            await foreach (var line in Step.Pieces(d.Brain.Lines(turn, d.Picture))) d.Lines.Writer.TryWrite(line);
            d.Lines.Writer.TryComplete();
        }
        catch (Exception e)
        {
            if (e is not (Miss or BrainError or OperationCanceledException)) Native.Log("draft", e);
            d.Shot = null;
            d.Lines.Writer.TryComplete(e as BrainError ?? new BrainError("The early plan did not work."));
        }
        finally
        {
            d.Over = true;
            running.Remove(d);
            if (d.Picture is not null) ForgetSoon();
            if (draftNext is { } next && job is null) { draftNext = null; Drafting(next, app); }
        }
    }

    /// <summary>The early plan for exactly these words, when it is recent.</summary>
    private Draft? Taken(string text)
    {
        var d = draft;
        draft = null; draftNext = null;
        return d is not null && d.Text == text && d.At > 0 && d.Shot is not null && clock.ElapsedMilliseconds - d.At < 10_000 ? d : null;
    }

    private static readonly System.Text.RegularExpressions.Regex OpenFirst = new(
        @"^(?:please\s+)?(?:open|launch|start)\s+(?:the\s+)?(?<app>[^,]+?)(?:\s+app)?\s*(?:,\s*(?:and\s+)?(?:then\s+)?|\s+and\s+(?:then\s+)?|\s+then\s+)\S",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>"open Calculator and ...": the app to open at once, only when its name is exact.</summary>
    private string? OpensFirst(string text) =>
        OpenFirst.Match(text) is { Success: true } m && apps?.Find(m.Groups["app"].Value) is { Exact: true } ? m.Groups["app"].Value : null;

    // ---- plans that worked before ---------------------------------------------------------------------------------

    /// <summary>
    /// What the AI wrote for exactly this request on exactly this screen, kept only when it worked. Memory only, never on
    /// disk. The picture must match to the last pixel, so what the control names do not tell (a half-typed sum) counts too.
    /// Every step still goes through the same checks and questions.
    /// </summary>
    private readonly Dictionary<string, List<string>> known = new();

    /// <summary>Words that lean on an earlier request or on the pointer mean something else each time.</summary>
    private static readonly System.Text.RegularExpressions.Regex Leans = new(
        @"\b(it|its|that|those|this|these|them|they|again|other|another|same|next|more|here|there|undo|back|no|not|instead|now|today|tomorrow|latest|new)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static string? Key(string request, Shot shot, Glimpse? picture, bool fresh, IEnumerable<string> history, int texts)
    {
        if ((picture is null && !fresh) || texts > 0 || Leans.IsMatch(request)) return null;
        var all = string.Join("\n", new[] { request, shot.Front.Exe, picture is null ? "new window" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(picture.Jpeg)) }
            .Concat(shot.Targets.Select(t => $"{t.Role} {t.Label} {t.Checked}")).Concat(history));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(all)));
    }

    /// <summary>Only plain actions can be done again. An answer, a question or a place in a picture needs a fresh look.</summary>
    private static bool Repeats(IEnumerable<string> lines) => lines.All(l => Step.Parse(l) is Step.Click or Step.Type or Step.Key or Step.Scroll or Step.Open or Step.Web or Step.Look or Step.Done);

    private static async IAsyncEnumerable<string> Again(List<string> lines) { foreach (var l in lines) yield return l; await Task.CompletedTask; }

    private CancellationTokenSource? forgetting;

    /// <summary>
    /// A conversation keeps its pictures, and a clean one means a restart of nearly two seconds. So that happens once
    /// Coflow has been quiet for a while, not right after each request when the next one may be coming.
    /// </summary>
    private void ForgetSoon()
    {
        forgetting?.Cancel();
        var mine = forgetting = new CancellationTokenSource();
        _ = Task.Delay(20_000, mine.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            if (job is not null || running.Count > 0) { ForgetSoon(); return; }
            fast?.Forget(); spare?.Forget(); strong?.Forget(); typist?.Forget();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void Begin(string text)
    {
        var j = new Job(++count, text) { Draft = Taken(text) };
        if (heardTimes is { } h) { j.Mark.Speech = h.Speech; j.Mark.Tail = h.Tail; }
        job = j;
        var scan = early; early = null;
        Show(j, text);
        _ = Run(j, scan);
    }

    private async Task Run(Job j, Task<Shot?>? scan)
    {
        try
        {
            await Work(j, scan);
            Ended(j, null);
        }
        catch (OperationCanceledException) when (j.Token.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (j.Token.IsCancellationRequested) return;
            var why = e switch
            {
                Miss m => m.Text,
                DiveError d => d.Message,
                BrainError b => Explain(b),
                OperationCanceledException => "Stopped",
                _ => "That did not work. Try again.",
            };
            if (e is not (Miss or DiveError or BrainError or OperationCanceledException)) Native.Log("request", e);
            j.Mark.Failed = true; j.Mark.Why = e.GetType().Name;
            Log(j);
            Ended(j, why);
        }
        finally
        {
            // Every way out answers a program that asked, also one this code does not know of yet.
            j.Result?.TrySetResult((false, "Stopped before it was done."));
            lastTurn = clock.ElapsedMilliseconds;
            if (j.Looks > 0) ForgetSoon();
        }
    }

    private void Ended(Job j, string? failure)
    {
        if (job != j) return;
        j.Ended = true;
        StopWatching(j);
        Wrap(j);
        Present(j);
        job = null;
        if (failure is null && !j.Mark.Failed) Log(j);
        // The next request may depend on the one that failed, such as "send it" after a missed chat.
        if (failure is not null) waiting.RemoveAll(OpenTalk.Follows);
        j.Result?.TrySetResult((failure is null && !j.Mark.Failed, failure ?? j.Line));
        // A program's request: its answer goes back to the program, so nothing more shows on the pill.
        lastFromProgram = j.External;
        Finish(failure ?? j.Line, j.Mark.Said && failure is null);
        if (Question is null && waiting.Count > 0) { var next = waiting[0]; waiting.RemoveAt(0); Begin(next); }
    }

    /// <summary>What every request does when it ends, however it ran: the page's debugger comes off, a recording becomes a GIF.</summary>
    private void Wrap(Job j)
    {
        if (j.Wrapped) return;
        j.Wrapped = true;
        ReleasePage(j, j.PageBrowser);
        if (j.Film.Count == 0) return;
        // The last picture is the result. The GIF is written meanwhile; its place goes with the answer.
        if (Here(j) is { } last) try { j.Film.Add(Eyes.Take(last, false, j.Quiet).Jpeg); } catch (Exception e) when (e is Miss or InvalidOperationException) { }
        var path = Film.NextPath(); var frames = j.Film.ToList();
        Film.Start(frames, path);
        j.Line = j.Line.TrimEnd() + $" The GIF is in {path}.";
    }

    // ---- deciding ----------------------------------------------------------------------------------------------

    private async Task Work(Job j, Task<Shot?>? scan)
    {
        var token = j.Token;
        var first = Here(j);
        j.Start = first?.Exe;
        switch (router.Match(j.Text, clock.Elapsed.TotalSeconds))
        {
            case Local.Stop: Show(j, "Stopped"); return;
            case Local.Steps s:
                // "Start music" is only about an app when one has exactly that name, and never about the Music folder.
                if (s.Items[0] is Step.Open o && (apps!.Find(o.Name) is not { } known || ((!known.Exact || known.Entry.Kind == "folder") && !Router.Clean(j.Text).StartsWith("open", StringComparison.OrdinalIgnoreCase)))) break;
                // Later: slow scrolling. The AI scrolls by lines instead.
                if (s.Items[0] is Step.Glide { ToEnd: false }) break;
                j.Mark.Lane = "instant";
                if (s.Items[0] is Step.Web { Query: "" } w && apps!.Find(w.Site) is { Exact: true }) { await Perform(j, new Step.Open(w.Site), null); return; }
                for (int n = 0; n < s.Items.Count; n++)
                {
                    await Perform(j, s.Items[n], null);
                    // The keys after open are meant for that app. Without its window they would land in another one.
                    if (s.Items[n] is Step.Open late && j.Opened == 0 && n + 1 < s.Items.Count) throw new Miss($"The window of {late.Name} has not shown yet, so I stopped there.");
                }
                return;
            case Local.ClickPointer cp:
            {
                j.Mark.Lane = "instant";
                var front = Now ?? throw new DiveError("No app in front.");
                NotBlocked(front);
                var pointer = Input.Pointer;
                var shot = await Task.Run(() => screen.Scan(front), token);
                if (shot?.Items.LastOrDefault(i => i.Target.Rect.Contains(pointer)) is { } hit)
                    await Gate(j, new Step.Click(1), hit.Target, null, front.Exe);
                token.ThrowIfCancellationRequested();
                Input.Click(pointer, cp.Count, cp.Right);
                j.Acted();
                Follow(j);
                return;
            }
            case Local.ClickLabel cl:
            {
                var shot = await Look(j, scan);
                if (shot.Complete && Router.Find(cl.Label, shot.Targets) is { } i)
                {
                    j.Mark.Lane = "instant";
                    await Perform(j, new Step.Click(i + 1), shot);
                    return;
                }
                await Plan(j, shot);
                return;
            }
        }
        if (OpensFirst(j.Text) is { } name)
        {
            Withdraw(j, first?.Hwnd ?? 0);
            // The rest of the request is planned on the app it is about, not on the one in front now.
            if (await Perform(j, new Step.Open(name), null) is { } did) j.Trail.Add(did);
            await Plan(j, await Settled(j));
            return;
        }
        if (j.Draft is { Shot: { } ready })
        {
            for (int n = 0; n < 15 && Now?.Same(ready.Front) != true; n++) await Task.Delay(20, token);
            // Every click still checks its control again, so a screen that changed meanwhile only costs a new plan.
            if (Here(j)?.Same(ready.Front) == true && (j.Draft.Picture is null || Eyes.WindowArea(ready.Front.Hwnd) == j.Draft.Window)) { await Plan(j, ready); return; }
        }
        j.Draft = null;
        await Plan(j, await Look(j, scan));
    }

    /// <summary>The app and window this request works in. Coflow's own window never counts.</summary>
    private Front? Here(Job j)
    {
        if (Now is { } f) j.Home = f;
        return j.Home;
    }

    private void Follow(Job j) { if (Now is { } f) j.Home = f; }

    private async Task<Shot> Look(Job j, Task<Shot?>? head = null)
    {
        var token = j.Token;
        for (int n = 0; n < 25 && Now is null; n++) await Task.Delay(20, token);
        var front = Here(j) ?? throw new DiveError("No app in front.");
        // The owner minimized it meanwhile. A page draws nothing then, and needs a moment after.
        if (j.Quiet && Native.IsIconic(front.Hwnd)) { Behind.Unfold(front.Hwnd); await Task.Delay(500, token); head = null; }
        if (Blocked(front)) return new Shot(front, RectD.Zero, Array.Empty<Item>(), true, 0) { Blocked = true };
        if (head is not null && await head is { } ready && ready.Front.Same(front) && (ready.HasPage || awakeWindows.Contains(front.Hwnd))) { j.Mark.Scan = ready.Ms; return ready; }
        var found = await Task.Run(() => screen.Scan(front), token);
        // A window that is still loading, or a browser that only now turns on UI Automation, lists almost nothing.
        // Per window: a new browser window or Electron window wakes on its own, even when the program is awake.
        if (!awakeWindows.Contains(front.Hwnd) && found?.HasPage != true)
        {
            // With a picture the AI can start before the names are there.
            var limit = Live ? 400 : Fresh(front.AppPid) ? 8000 : 3000;
            var waited = Stopwatch.StartNew();
            while (waited.ElapsedMilliseconds < limit && found?.HasPage != true)
            {
                await Task.Delay(200, token);
                found = await Task.Run(() => screen.Scan(front), token);
            }
        }
        // Waited once: this window does not make later looks wait again.
        if (awakeWindows.Count > 500) awakeWindows.Clear();
        awakeWindows.Add(front.Hwnd);
        var shot = found ?? new Shot(front, RectD.Zero, Array.Empty<Item>(), false, 0);
        j.Mark.Scan = shot.Ms;
        return shot;
    }

    /// <summary>The opened window goes back to the front if it lost it. The owner's own click or key stops the request, so it was not the owner.</summary>
    private static void Keep(Job j)
    {
        if (j.Quiet || j.Opened == 0) return;
        if (!Native.IsWindow(j.Opened)) { j.Opened = 0; return; }
        // A dialog or menu of the same program is where the work goes on.
        if (Front.Current() is { } now && now.Hwnd != j.Opened && Native.Pid(j.Opened) != now.Pid) Native.Raise(j.Opened);
    }

    private static bool Fresh(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return (DateTime.Now - p.StartTime).TotalSeconds < 15; }
        catch (Exception) { return false; }
    }

    /// <summary>Windows whose UI Automation tree has been woken (or waited for once). Per window, not per program.</summary>
    private readonly HashSet<nint> awakeWindows = new();

    /// <summary>
    /// After an action, wait until the screen stops changing, for at most 1.2 s, then read it once in full.
    /// Quick checks (<see cref="Screen.Check"/>: control types and names of the first 400 controls) run every 50 ms until
    /// two agree; only then the full read runs. The full read costs up to 800 ms on a slow PC, and the old loop paid it at
    /// least twice per round. When a quick check cannot read the window, the old loop runs: full reads until two agree on
    /// roles and labels (complete reads in full, a read that ran out of time on its first 60 controls).
    /// </summary>
    /// <summary>Pages with video or ads never hold still. With a picture the AI sees how far the page is, so it need not wait as long.</summary>
    private int MostSettle => Live ? 500 : Settling.Most;

    private async Task<Shot> Settled(Job j)
    {
        Keep(j);
        var clock = Stopwatch.StartNew();
        j.Mark.Settles++;
        try
        {
            // The result of a click is often there after 30 ms. Seeing it come saves the rest of the first wait. A new page or window
            // comes in parts, so it gets the whole wait.
            var was = j.Was; j.Was = null;
            // Browsers slow down a page that is covered, so its result may take longer to show.
            while (clock.ElapsedMilliseconds < (j.Quiet && was is not null ? 900 : Settling.FirstMs))
            {
                await Task.Delay(15, j.Token);
                if (was is not { } w || NowWindow != w.Window || Native.Title(w.Window) != w.Title || Now is not { } same) continue;
                if (await Task.Run(() => screen.Check(same), j.Token) is { Whole: true } now && !now.Nodes.SequenceEqual(w.Glance.Nodes)) { Trace?.Invoke($"  CAME after {clock.ElapsedMilliseconds} ms"); break; }
            }
            if (await Steady(j, clock) is { } ready) return ready;
            var last = await Look(j);
            while (clock.ElapsedMilliseconds + 70 < MostSettle)
            {
                await Task.Delay(70, j.Token);
                var next = await Look(j);
                if (Settling.Same(next.Front.Same(last.Front), last.Targets, last.Complete, next.Targets, next.Complete)) return next;
                last = next;
            }
            return last;
        }
        finally { j.Mark.Settle += clock.Elapsed.TotalMilliseconds; }
    }

    /// <summary>Quick checks until two agree or the time is up, then one full read. Null when a check could not read the window.</summary>
    private async Task<Shot?> Steady(Job j, Stopwatch clock)
    {
        var token = j.Token;
        if (Here(j) is not { } front || Blocked(front)) return null;
        Glance? last = await Task.Run(() => screen.Check(front), token);
        j.Mark.Checks++;
        if (last is null) return null;
        var agreed = 0;
        while (clock.ElapsedMilliseconds + Settling.EveryMs < MostSettle)
        {
            await Task.Delay(Settling.EveryMs, token);
            // A new window came to the front (a dialog, a new browser window): check that one from the start.
            if (Now is { } now && !now.Same(front)) { front = now; last = null; agreed = 0; }
            var next = await Task.Run(() => screen.Check(front), token);
            j.Mark.Checks++;
            if (next is null) return null;
            // Whole checks: two that agree. Checks that hashed only a prefix: three in a row.
            agreed = Settling.Steady(last, next) ? agreed + 1 : 0;
            if (last is not null && agreed >= Settling.Needed(last, next)) break;
            last = next;
        }
        return await Look(j);
    }

    /// <summary>Live: a picture goes with every round. Only when needed: up to eight per request, as on the Mac.</summary>
    private bool Live => settings.Pictures == "live";
    private int MostLooks => Live ? 220 : Glimpse.Most;

    /// <summary>Takes one picture for the next turn. <paramref name="asked"/>: the AI asked with see; a live picture fails quietly after the first time.</summary>
    private async Task See(Job j, Front front, bool whole, List<string> history, bool asked)
    {
        if (settings.Pictures == "off") { history.Add("failed: pictures are switched off. The owner can switch on Look at pictures in Coflow settings"); return; }
        if (j.Looks >= MostLooks) { if (asked) history.Add("failed: no more pictures for this request"); return; }
        try
        {
            if (asked) Show(j, "Looking at the screen");
            var window = Eyes.WindowArea(front.Hwnd);
            var picture = await Task.Run(() => Eyes.Take(front, whole, j.Quiet), j.Token);
            j.Looks++; j.Picture = picture; j.PictureFront = front; j.PictureWindow = window;
        }
        catch (Miss m)
        {
            if (asked || !j.PictureFailed) history.Add("failed: " + m.Text);
            j.PictureFailed = true;
        }
    }

    private static string NotYet(string verb) => $"{verb} is not available on Windows yet. Do it another way";

    private List<string> Recent()
    {
        var now = clock.ElapsedMilliseconds;
        return Done.Lines(talk.Select(t => (t.Done, (int)((now - t.At) / 60_000))).ToList());
    }

    private async Task Plan(Job j, Shot first, string pointing = "")
    {
        var token = j.Token;
        j.Mark.Lane = "claude";
        Withdraw(j, first.Front.Hwnd);
        var history = j.Trail;
        var request = j.Text;
        Shot shot = first;
        var text = new List<string>();
        IBrain brain = fast!;
        string? lastMiss = null;
        bool finished = false, toldBlocked = false;
        var written = new List<string>(); var before = new List<string>();
        var wordsOnly = false;
        IReadOnlyList<Target> listed = Array.Empty<Target>();
        int repeats = 0, slips = 0;
        var found = new List<string>(); var onlyFound = false; var reviews = 0; string? answer = null; var checkingAnswer = false; var onScreen = j.OnScreen; var lookups = 0;
        var learned = new List<(string Key, List<string> Lines)>(); var clean = true; bool reported = false, rechecked = false;
        var began = Stopwatch.StartNew();
        for (int round = 0; round < 200; round++)
        {
            // The same plan on the same screen again means it is stuck.
            if (written.Count > 0)
            {
                repeats = written.SequenceEqual(before) && shot.Targets.SequenceEqual(listed) ? repeats + 1 : 0;
                before = written; listed = shot.Targets; written = new List<string>();
            }
            if (repeats >= 2)
            {
                if (brain == strong) throw new DiveError(lastMiss ?? "I was not getting any further, so I stopped.");
                brain = strong!; j.Mark.Lane = "claude-strong"; repeats = 0;
                history.Add("stuck: the same steps changed nothing, so find another way"); Show(j, "Trying another way");
            }
            if (began.Elapsed > TimeSpan.FromMinutes(20)) throw new DiveError("That took over 20 minutes, so I stopped.");
            if (shot.Blocked && !toldBlocked)
            {
                toldBlocked = true;
                history.Add($"failed: {Prompt.Quote(shot.App, 40)} runs as administrator, so Windows blocks reading and using it. Open another app, or say that it is blocked");
            }
            var planned = round == 0 ? j.Draft : null;
            j.Draft = null;
            if (planned?.Picture is { } seen) { j.Looks++; j.Picture = seen; j.PictureFront = shot.Front; j.PictureWindow = planned.Window; }
            if (planned is not null) { j.Mark.Lane = "early"; Trace?.Invoke($"EARLY plan, started {clock.ElapsedMilliseconds - planned.At} ms ago"); }
            // The names are enough to start on a window that is still fading in; the next look has a picture again.
            var fading = j.Fading && shot.Front.Hwnd == j.Opened && shot.Complete && shot.Targets.Count >= 8 || onlyFound;
            j.Fading = false;
            if (planned is null && !fading && Live && j.Picture is null && !shot.Blocked) await See(j, shot.Front, false, history, false);
            if (j.Still)
            {
                j.Still = false;
                // Games, maps and videos have no controls, so only the picture can tell.
                if (j.Picture is null || j.Before is null) history.Add("notice: after these steps the title and the controls are the same as before, so they may have had no effect");
                else if (!Eyes.Differs(j.Before, j.Picture)) history.Add("mistake noticed: after these steps nothing on the screen changed, not even the picture. Find out why and do it another way");
            }
            var titleNow = Native.Title(shot.Front.Hwnd); j.Been.Add(shot.Front.Hwnd);
            // Recorded: what the window shows now, before the next steps.
            if (j.Recording && j.Film.Count < Film.Most && !shot.Blocked)
                try { j.Film.Add((j.Picture ?? await Task.Run(() => Eyes.Take(shot.Front, false, j.Quiet), token)).Jpeg); } catch (Exception e) when (e is Miss or InvalidOperationException) { }
            // A browser with the Coflow extension: the AI hears once that it can work in the page itself.
            // Tried each turn until the link answers: decided once, a link that was down for a moment kept the AI from page steps.
            if (!j.PageNoted && IsBrowser(shot.Front.Exe) && !shot.Blocked)
            {
                var pid = shot.Front.Pid;
                if ((Bridge.Seen(pid, shot.Front.Exe) ? await Bridge.Await(pid, token, shot.Front.Exe) : await Task.Run(() => Bridge.For(pid), token)) is not null)
                {
                    j.PageNoted = true;
                    history.Add("note: this browser has the Coflow extension, so page steps work here, behind the owner's window: page reads the whole page with a ref for each control, then page click, fill, choose, key, drag, upload, js, wait, console, network and zoom, and tabs, tab N, tab new, tab close");
                }
            }
            // Page steps changed the page: the turn shows it as it is now.
            if (j.PageStale && !shot.Blocked) await RefreshPage(j, shot.Front);
            var picture = j.Picture;
            j.View = picture; j.ViewFront = j.PictureFront; j.ViewWindow = j.PictureWindow; j.Shifted = false; j.Dabs.Clear();
            // A page read through the extension is the page as it is; the browser's accessibility text of it can be
            // behind, and two texts that differ mislead. So with a page read, that is the text.
            var shown = j.PageText.Count > 0 && IsBrowser(shot.Front.Exe) ? new List<string>() : text;
            var turn = Prompt.Turn(shot.App, shot.Targets, request, Prompt.Recent(history), text: shown.Concat(found).Concat(j.PageText).ToList(), pointing: pointing, talk: Recent(),
                                   windows: j.Places.Count == 0 ? null : j.Places.Select(x => x.Item1 == shot.Front.Hwnd ? x.Place with { App = x.Place.App + " (in front now)" } : x.Place).ToList(), screens: j.Places.Count == 0 ? null : Apps.Screens(),
                                   pictures: settings.Pictures != "off" && j.Looks < MostLooks, picture: picture, lessons: lessons.All, program: programs.Find(Programs.Name(shot.Front.Exe, titleNow)), fromProgram: j.External);
            Trace?.Invoke($"SCREEN {(picture is null ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(picture.Jpeg))[..8])} controls {string.Join("|", shot.Targets.Select(t => t.Label)).GetHashCode():x8} complete={shot.Complete} area={picture?.Area}"); Trace?.Invoke($"ROUND front={shot.Front.Exe} controls={shot.Targets.Count} picture={(picture is null ? "none" : $"{picture.Width}x{picture.Height}")} history=[{string.Join("; ", history)}] request={request}");
            pointing = "";
            var sent = Stopwatch.StartNew();
            j.Mark.Rounds++;
            Phase = Phase.Thinking; Changed?.Invoke();
            bool reading = false, again = false, ended = false, started = false;
            bool? seeing = null; List<string>? code = null; Step.Watch? watchFor = null;
            var stuck = new Stuck(); using var cut = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task<(string What, bool Worked)>? watch = null; CancellationTokenSource? watching = null; var quiet = 0;
            var finding = new List<Task<List<string>>>(); var stepsBefore = j.Mark.Steps; var openedBefore = j.Opened; var titleBefore = Native.Title(shot.Front.Hwnd);
            foreach (var seenLine in shot.Targets.Select(t => t.Label).Concat(text).Append(shot.App)) onScreen.UnionWith(Safety.Traces(seenLine));
            var key = Key(request, shot, picture, fading, history, text.Count + found.Count);
            var remembered = planned is null && key is not null && brain == fast && known.TryGetValue(key, out var plan) ? plan : null;
            if (remembered is not null) { j.Mark.Lane = "known"; Trace?.Invoke("KNOWN plan"); }
            try
            {
                await foreach (var line in (remembered is not null ? Again(remembered) : planned is not null ? planned.Lines.Reader.ReadAllAsync(token) : Step.Pieces(brain.Lines(turn, picture, cut.Token))).WithCancellation(token))
                {
                    token.ThrowIfCancellationRequested();
                    var trimmed = line.Trim();
                    // A model can get stuck on one meaningless line and write it for minutes. Nobody should wait for that.
                    if (stuck.Hears(trimmed, code is { Count: > 0 }))
                    {
                        Trace?.Invoke($"  STUCK on {Prompt.Quote(trimmed, 40)}, reply cut short");
                        cut.Cancel();
                        if (again || ended) break;
                        if (++slips > 3) throw new DiveError("I got a plan I could not read, so I stopped.");
                        history.Add("stopped: the reply repeated " + Prompt.Quote(trimmed, 40) + " over and over. Write plain step lines, without tags");
                        code = null; started = true; again = true;
                        break;
                    }
                    // The stream must still drain after the plan ends, whatever else it says.
                    if (again || ended || trimmed.Length == 0 || trimmed.StartsWith("```", StringComparison.Ordinal)) continue;
                    written.Add(line);
                    if (written.Count == 1) Trace?.Invoke($"  BRAIN first line after {sent.ElapsedMilliseconds} ms, turn {turn.Length} chars, picture {(picture is null ? "none" : picture.Also.Count + 1 + " ")}");
                    Trace?.Invoke("  AI: " + line);
                    j.Mark.Brain ??= sent.Elapsed.TotalMilliseconds;
                    // Words before the first step are never run. After it, an unreadable line stops everything.
                    // A program is the one step of several lines.
                    if (code is null && ProgramText.Begins(trimmed, out var bare)) { code = new(); if (!bare) code.Add(line); started = true; Show(j, "Writing a program"); continue; }
                    if (code is not null && code.Count == 0 && (trimmed.StartsWith("</invoke", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("<parameter", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("program", StringComparison.OrdinalIgnoreCase))) continue;
                    if (code is not null && !ProgramText.Ends(trimmed)) { code.Add(line); continue; }
                    var step = code is not null ? new Step.Program(string.Join('\n', code)) : Step.Parse(line);
                    code = null;
                    if (step is null && !started) continue;
                    started = true;
                    if (step is null)
                    {
                        if (++slips > 3) throw new DiveError("I got a plan I could not read, so I stopped.");
                        history.Add("stopped: a line was not a step"); again = true;
                        continue;
                    }
                    // Lookups run side by side, so more of them may follow. Anything else was written without their answers.
                    if (finding.Count > 0 && step is not (Step.Facts or Step.Files)) { again = true; continue; }
                    // A name that does not fit its number is nearly always a control that an earlier step brought up. Find it by name.
                    if (step is Step.Click miss1 && (miss1.N > shot.Targets.Count || (miss1.N >= 1 && !Step.Names(line, shot.Targets[miss1.N - 1], shot.Targets))) && Step.Said(line) is { } called)
                        step = new Step.Pick(called);
                    if (step is Step.Click c && c.N >= 1 && c.N <= shot.Targets.Count && !Step.Names(line, shot.Targets[c.N - 1], shot.Targets))
                    {
                        j.Mark.Mismatched++;
                        history.Add($"stopped: control {c.N} did not have the name you gave");
                        again = true;
                        continue;
                    }
                    switch (step)
                    {
                        case Step.Done: ended = true; break;
                        case Step.Look: again = true; break;
                        case Step.Read: again = true; reading = true; j.Mark.Read = true; break;
                        case Step.Facts fa:
                            if (++lookups > 12) { history.Add("failed: enough lookups for one request"); again = true; break; }
                            if (!Safety.MayLookUp(fa.Title, request, onScreen)) { history.Add("failed: " + Prompt.Quote(fa.Title, 60) + " has words from the screen. Use web wikipedia, which asks the owner"); again = true; break; }
                            finding.Add(Known.Facts(fa.Title, token)); history.Add("read facts " + Prompt.Quote(fa.Title, 60)); break;
                        case Step.Files fi: finding.Add(Task.Run(() => Known.Files(fi.Folder, fi.Order, request), token)); history.Add($"listed {Prompt.Quote(fi.Folder, 20)} by {fi.Order}"); break;
                        case Step.See see: again = true; seeing = see.Whole; break;
                        case Step.Place pl:
                            again = true;
                            try { history.Add(await PlaceStep(j, pl, shot)); Trace?.Invoke("  PLACE " + history[^1]); }
                            catch (Miss m) { history.Add("failed: " + m.Message); }
                            break;
                        case Step.Record:
                            j.Recording = true; again = true;
                            history.Add("recording: a picture after each step goes into a GIF when the request ends");
                            break;
                        case Step.Page pg:
                            again = true; j.PageBrowser = shot.Front.Pid;
                            try { history.Add(await PageStep(j, pg, shot)); Trace?.Invoke("  PAGE " + history[^1]); Report(j, history[^1]); }
                            catch (Miss m) { history.Add("failed: " + m.Message); Trace?.Invoke("  PAGE failed: " + m.Message); Report(j, "failed: " + m.Message); }
                            break;
                        case Step.Watch wt:
                            again = true;
                            // Before the first watch: a player with a speed control the AI did not use yet plays at its normal speed.
                            // For an answer the fastest speed halves the wait, so the AI hears that first, once.
                            if (j.Viewing is null && !j.SpeedTold && !Watching.AsItIs(j.Text) && shot.Targets.FirstOrDefault(t => Watching.SpeedControl(t.Label)) is { } speed
                                && !history.Any(h => Watching.SpeedControl(h)))
                            {
                                j.SpeedTold = true;
                                // A button that names its speed: the fastest up to 2x is pressed here, which saves a turn. Else the AI hears of it first.
                                var fastest = Enumerable.Range(0, shot.Items.Count).Where(i => Watching.Rate(shot.Targets[i].Label) is <= 2.0 and > 1.0)
                                    .OrderByDescending(i => Watching.Rate(shot.Targets[i].Label)).Cast<int?>().FirstOrDefault();
                                if (fastest is { } f && await Perform(j, new Step.Click(f + 1), shot) is { } did)
                                    history.Add(did + ", the fastest speed up to 2x, as the owner wants something out of the video (they can say normal speed)");
                                else { history.Add($"not watched yet: this player has a speed control ({Prompt.Quote(speed.Label, 30)}). For an answer, set its fastest speed up to 2x first, in the same turn as watch"); break; }
                            }
                            // Before the first watch, too: the video's words as text, when the player offers them, are exact and need no waiting.
                            // They are opened and read first, once; the AI then watches only for what they cannot tell.
                            if (j.Viewing is null && !j.TranscriptTold && !Watching.AsItIs(j.Text) && !history.Any(h => h.Contains("transcript", StringComparison.OrdinalIgnoreCase))
                                && Enumerable.Range(0, shot.Items.Count).Where(i => Watching.TranscriptControl(shot.Targets[i].Label)).Cast<int?>().FirstOrDefault() is { } words)
                            {
                                j.TranscriptTold = true;
                                if (await Perform(j, new Step.Click(words + 1), shot) is { } opened)
                                {
                                    history.Add(opened + " before watching: the video's words are in the text now. Answer from them if they tell the owner's answer; watch only for what they cannot tell");
                                    reading = true; text.Clear();
                                    break;
                                }
                            }
                            watchFor = wt; break;
                        // Later: the window list and several requests at once. The AI hears why and plans another way.
                        case Step.Windows:
                            j.Places = await Task.Run(Apps.Places, token);
                            history.Add("listed the open windows"); again = true; break;
                        case Step.Take t: history.Add("failed: " + NotYet($"take {t.Id}")); again = true; break;
                        case Step.Hard:
                            if (brain == strong) throw new DiveError("That one is too hard for now.");
                            brain = strong!; j.Mark.Lane = "claude-strong"; again = true; Show(j, "Thinking harder");
                            break;
                        case Step.Program pr:
                            again = true;
                            history.Add(await RunProgram(j, pr.Code)); Trace?.Invoke("  PROGRAM " + history[^1]);
                            j.Picture = null;
                            break;
                        case Step.Learn l: if (lessons.Add(l.Text)) Trace?.Invoke("  LEARNED: " + l.Text); break;
                        case Step.Note n: history.Add("note: " + Prompt.Quote(n.Text, 600)); break;
                        case Step.Say s: Show(j, s.Text); j.Mark.Said = true; answer = s.Text; break;
                        default:
                            // Opening something does not use the control list, so a change of app must not skip it.
                            var free = step is Step.Open or Step.Web or Step.Notifications or Step.Back or Step.Window;
                            try
                            {
                                // The step before this one should have done something. One quiet step is often harmless, such as clear on an empty
                                // field, so it only gets a moment. Two in a row mean that the plan stands on a mistake: stop here.
                                if (watch is not null)
                                {
                                    var held = Stopwatch.StartNew();
                                    if (quiet == 0) await Task.WhenAny(watch, Task.Delay(80, token));
                                    var known1 = quiet > 0 || watch.IsCompleted;
                                    var (what, worked) = known1 ? await watch : ("", false);
                                    watching?.Cancel(); watch = null;
                                    Trace?.Invoke($"  CHECK waited {held.Elapsed.TotalMilliseconds:0} ms");
                                    if (worked) quiet = 0;
                                    else if (++quiet >= 2)
                                    {
                                        history.Add($"mistake noticed: the last two steps, up to {what}, changed nothing in the window, so the rest was not done. Look at what is there and put it right");
                                        Trace?.Invoke("  NOTICED: no effect, " + what); again = true; clean = false;
                                        break;
                                    }
                                    else history.Add($"that step, {history[^1]}, may have had no effect");
                                }
                                var (act, on) = step is Step.Pick pick ? await Picked(j, pick.Name, shot)
                                    // On a canvas a click is part of the drawing. Buttons there are still refused by the drag step.
                                    : step is Step.Point dab && j.View is not null && Safety.IsDrawing(shot.Front.Exe) ? (new Step.Drag($"{dab.X} {dab.Y}"), shot) : (step, shot);
                                // Keys and words written right after open are meant for the window that just came up.
                                if (act is Step.Key or Step.Type { N: null } && j.Opened != 0 && j.Opened != openedBefore)
                                {
                                    Keep(j);
                                    if (Here(j)?.Hwnd == j.Opened) free = true;
                                }
                                var glancing = Stopwatch.StartNew(); var looked = Watched(act) && Here(j) is { } at && !Blocked(at) ? (at, await Task.Run(() => screen.Check(at), token)) : ((Front, Glance?)?)null;
                                j.Was = looked is ({ } lookedAt, { Whole: true } glanced) ? (lookedAt.Hwnd, Native.Title(lookedAt.Hwnd), glanced) : null;
                                if (looked is not null) Trace?.Invoke($"  CHECK before {glancing.Elapsed.TotalMilliseconds:0} ms"); if (await Perform(j, act, free ? null : on) is { } did) { history.Add(did);  Trace?.Invoke("  DID: " + did); Report(j, did); } else { again = true; clean = false; Trace?.Invoke("  NOT DONE, needs a new look: " + line); }
                                if (!again && looked is ({ } place, { Whole: true } was)) { watching = CancellationTokenSource.CreateLinkedTokenSource(token); watch = Effect(place, was, history[^1], watching.Token); }
                                // The rest of the plan is meant for the opened window. Without it, keys and words would land in another app.
                                if (step is Step.Open && j.Opened == 0) { history.Add("the window of that app is not in front yet, so look before you go on"); again = true; clean = false; }
                                // Anything that acted can move what the picture shows.
                                // The field used the text at once, so an Enter or a second try that was planned after it may be wrong.
                                if (step is Step.Type && history.Count > 0 && history[^1].Contains("the field took them", StringComparison.Ordinal)) again = true;
                                if (step is not Step.Point) j.Picture = null;
                                if (j.Mark.Rounds > 3) Show(j, $"Step {j.Mark.Steps}: {Native.Prefix(request, 60)}");
                            }
                            catch (Miss miss)
                            {
                                // One blocked step is not the end: tell the AI and let it find another way.
                                history.Add("failed, try another way: " + miss.Text); lastMiss = miss.Text;
                                again = true; clean = false;
                            }
                            break;
                    }
                }
            }
            catch (BrainError)
            {
                // Every step so far is in the history, so a new turn can go on from here.
                if (++slips > 2) throw;
                again = true; started = true;
            }
            Trace?.Invoke($"  BRAIN turn done after {sent.ElapsedMilliseconds} ms");
            // A stopped run ends the stream early. That is not a bad plan.
            token.ThrowIfCancellationRequested();
            // A reply of words with no step gets one more turn. A fast model sometimes answers in a sentence.
            if (!started && written.Count > 0 && !wordsOnly)
            {
                wordsOnly = true;
                history.Add("stopped: the reply had words but no step. Write only step lines; give an answer as say \"...\" then done");
                continue;
            }
            if (!started) throw new DiveError("I got a plan I could not read, so I stopped.");
            if (code is not null) { history.Add("failed: the program had no line that says end, so it did not run"); again = true; }
            if (finding.Count > 0) { again = true; ended = false; }
            // Only a plan that ends here needs this. Otherwise the next look shows it anyway.
            if (watch is not null && !again && await watch is (var idle, false))
            {
                history.Add($"mistake noticed: after {idle} nothing in the window changed. Look at what is there and put it right if it matters");
                Trace?.Invoke("  NOTICED: no effect, " + idle); again = true; ended = false; clean = false;
            }
            if (!again && !ended)
            {
                // A turn that did something is progress, not a broken plan. It only did not say how it goes on.
                if (j.Mark.Steps > stepsBefore) slips = 0;
                else if (++slips > 3) throw new DiveError("The plan broke off part way, so I stopped. Check the screen.");
                again = true;
            }
            if (key is not null && remembered is null) learned.Add((key, written.ToList()));
            var acted = j.Mark.Steps - stepsBefore;
            // The owner has the result already. One look, or one more read of the facts, makes sure it is right: actions, texts,
            // answers and pictures alike. Only opening something, scrolling or an answer from general knowledge has nothing to compare.
            var did1 = written.Select(Step.Parse).Any(x => x is not (null or Step.Open or Step.Web or Step.Scroll or Step.Say or Step.Done or Step.Note or Step.Learn or Step.Look or Step.Read));
            // An answer written after looking at the result is checked already: in 35 such checks none changed it. One written in the
            // same turn as a step was not seen yet, so that still gets a check (5 of 11 put something right).
            var told = answer is not null && reviews == 0 && acted > 0 && (text.Count > 0 || found.Count > 0);
            if (!again && reviews < 3 && remembered is null && ((acted > 0 && (did1 || acted > 1 || !clean)) || told))
            {
                reviews++; again = true; checkingAnswer = acted == 0;
                // The check needs the page as it is now. Reading it here saves a turn that would only ask to read.
                if (j.Quiet) { reading = true; text.Clear(); }
                history.Add("you wrote done. Now check your own work strictly, whatever kind of work it was. Take the request apart: every thing the owner asked for, every condition, number, name and place. Compare each with what the screen, picture and text show now, never with what you meant to do"
                    + (answer is null ? "" : $". You answered {Prompt.Quote(answer, 300)}: check every fact and sum in it")
                    + (j.Quiet && answer is null ? ". The owner did not watch this window: if all is right, write say with what you did and what the page shows now, in a few words, then done" : answer is null ? ". If all is right, write only done" : ". If all is right, write only done: your answer stays as you wrote it, and a new say would replace it") + (clean ? "" : ", with one learn line before it if you found out how to do what failed")
                    + ". If something is wrong or missing, first write note \"wrong: ...\", then only the steps that put it right, or say with the corrected answer. Undo with key ctrl+z where that helps. Never repeat a step that worked, and never send, pay or delete a second time"
                    + (Safety.IsDrawing(shot.Front.Exe) ? ". In a picture, a colour that ran over the wrong area and a part that cannot be seen are mistakes" : ""));
                Trace?.Invoke("  CHECKING own work");
            }
            // In the background nobody saw it happen. A request that ends without a word leaves the last step, such as Typing, on the pill.
            if (!again && j.Quiet && !j.Mark.Said && !reported)
            {
                reported = true; again = true; checkingAnswer = true; reading = true; text.Clear();
                history.Add("the owner did not watch this window, so tell them: write say with what you did and what the page shows now, in a few words, or what did not work, then done. Write no other step");
            }
            // The page may have changed by itself since the last look, as when a session runs out. An answer from before would be out of date.
            // A page that keeps changing by itself (a video, a clock, a live feed) is not news: only a change that then holds still is.
            // A program that is playing sound is such a page, watched or not.
            static string Sig(string title, Shot? s) => title + "\n" + string.Join("|", s?.Targets.Select(t => t.Label) ?? Array.Empty<string>());
            if (!again && j.Quiet && !rechecked && !j.Watched.Contains(shot.Front.Hwnd) && !Watching.Playing(Native.Title(shot.Front.Hwnd)) && !Ears.Sounding(shot.Front.Exe) && await Task.Run(() => screen.Scan(shot.Front), token) is { } now
                && Sig(Native.Title(shot.Front.Hwnd), now) != Sig(titleNow, shot)
                && await Task.Delay(400, token).ContinueWith(_ => Sig(Native.Title(shot.Front.Hwnd), screen.Scan(shot.Front)), token) == Sig(Native.Title(shot.Front.Hwnd), now))
            {
                rechecked = true; again = true; reading = true; text.Clear();
                history.Add("the page changed after your last look, by itself or because of a step. Check what it shows now. If your answer and the work are still right, write only done: your answer stays as you wrote it, and a new say would replace it. If not, put it right and say the whole corrected answer, then done");
                Trace?.Invoke("  CHANGED since the last look");
            }
            if (!again) { finished = true; break; }
            var wait = Stopwatch.StartNew();
            // Nothing on the screen moved, so there is nothing to wait for or look at again.
            onlyFound = (finding.Count > 0 || checkingAnswer) && j.Mark.Steps == stepsBefore && !reading && seeing is null;
            checkingAnswer = false;
            foreach (var f in finding) found.AddRange(await f);
            if (onlyFound) { Trace?.Invoke($"  found {wait.ElapsedMilliseconds} ms"); j.Picture = null; continue; }
            var frontBefore = shot.Front.Hwnd;
            var listedBefore = shot.Targets;
            shot = await Settled(j);
            j.Still = acted > 0 && shot.Front.Hwnd == frontBefore && Native.Title(frontBefore) == titleBefore && shot.Targets.SequenceEqual(listedBefore);
            j.Before = j.View;
            // The AI nearly always asked to read a page it had just opened. Reading it now saves a whole turn.
            // The same goes for a click on a link: the window's title changes with the page, and the old page's text is of no more use.
            if (written.Any(l => Step.Parse(l) is Step.Web) || (Browsers.Contains(shot.Front.Exe) && shot.Front.Hwnd == frontBefore && Native.Title(shot.Front.Hwnd) != titleBefore)) { reading = true; text.Clear(); }
            Trace?.Invoke($"  settled {wait.ElapsedMilliseconds} ms");
            j.Picture = null;
            if (seeing is { } whole && !shot.Blocked) await See(j, shot.Front, whole, history, true);
            // A turn without watch ends the watching, so the sound is not recorded a moment longer than needed.
            if (watchFor is { } wf && !shot.Blocked) await WatchStep(j, shot.Front, wf, history, text); else StopWatching(j);
            if (reading)
                foreach (var line in shot.Blocked ? new List<string>() : await Task.Run(() => screen.Words(shot.Front), token))
                    if (!text.Contains(line)) text.Add(line);
            if (text.Count > 0) j.Seen = string.Join("\n", text);
            Trace?.Invoke("  TEXT " + string.Join(" / ", text)); Trace?.Invoke($"  ready {wait.ElapsedMilliseconds} ms, {text.Count} lines of text");
        }
        // Checking may have changed the line on screen. The answer is what the owner wants to read.
        if (finished && answer is not null) Show(j, answer);
        if (!finished) throw new DiveError(lastMiss ?? "I ran out of tries, so I stopped.");
        if (j.Program is { } made) programs.Keep(made.Name, made.Code, made.Outcome);
        if (clean && slips == 0 && j.Mark.Mismatched == 0 && !j.Mark.Said && brain == fast)
        {
            if (known.Count > 300) known.Clear();
            foreach (var (k, lines) in learned) if (Repeats(lines)) known[k] = lines;
        }
        // Silence looked like a fault. Say that the words were heard and left alone.
        if (j.Mark.Steps == 0 && !j.Mark.Said)
        {
            j.Mark.Ignored = true;
            Show(j, $"Heard, not done: “{Native.Prefix(request, 60)}”");
        }
    }

    // ---- acting ------------------------------------------------------------------------------------------------

    private static bool Blocked(Front f) => Native.Blocked(f.Pid) || (f.AppPid != f.Pid && Native.Blocked(f.AppPid));

    private static void NotBlocked(Front f) { if (Blocked(f)) throw new DiveError(AdminText); }

    private async Task Gate(Job j, Step step, Target? target, Target? focus, string bundle)
    {
        var verdict = Safety.Check(step, target, focus, bundle, j.Typed.Contains(j.Home?.Hwnd ?? 0));
        var app = j.Home?.Name ?? "this app";
        if (!settings.Asks && verdict is Verdict.Confirm && Safety.RunsCode(bundle) && !Safety.MeantCode(app, bundle, j.Start, j.Said))
            throw new DiveError($"I did not type or click in {app}, because you did not name it. Say its name if you want that.");
        // Never the same question twice: one yes covers the same thing in the same window for the whole request, and a harmless
        // one until Coflow restarts. Money, programs, rights and system settings are asked every time.
        if (verdict is Verdict.Confirm c)
        {
            // A program's words are not the owner's: they never stand in for a yes.
            if (!j.External && Safety.Said(step, target, bundle, j.Text, focus)) return;
            var title = Native.Title(j.Home?.Hwnd ?? 0);
            if (!j.External && Safety.OneYes(step, target, focus, bundle, j.Text) is { } one)
            {
                var here = (one.Key, bundle, one.Lasting ? title : "");
                var now = $"{one.Key}|{bundle}|{j.Home?.Hwnd ?? 0}";
                if (j.Agreed.Contains(now) || (one.Lasting && agreed.Contains(here))) return;
                await Settle(j, new Verdict.Confirm(c.Text + " Yes also covers the next ones."));
                j.Agreed.Add(now);
                if (one.Lasting) agreed.Add(here);
                return;
            }
        }
        await Settle(j, verdict);
    }

    /// <summary>What the owner said yes to since Coflow started: the kind of step, the app and the page or window.</summary>
    private readonly HashSet<(string Kind, string Exe, string Title)> agreed = new();

    private async Task Settle(Job j, Verdict verdict, bool once = false)
    {
        if (once && verdict is Verdict.Confirm { Text: var text } && j.Agreed.Contains(text)) return;
        switch (verdict.InMode(settings.Asks || j.External))
        {
            case Verdict.Allow: return;
            case Verdict.Deny d: throw new DiveError(d.Text);
            case Verdict.Confirm c:
            {
                j.Mark.Asked = true;
                AppLog.Info("asked", string.Join(" ", c.Text.Split(' ').Take(2)) + " in " + (j.Home?.Exe ?? "?"));
                var before = j.Line;
                var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                answer = waiter;
                Question = c.Text; hide?.Cancel(); Visible = true; Status = c.Text; Phase = Phase.Asking;
                Changed?.Invoke();
                // A program's request waits for the owner up to 10 minutes: they may be busy elsewhere, and the program waits too.
                using var timer = new CancellationTokenSource(TimeSpan.FromSeconds(j.External ? 600 : 30));
                Report(j, "waiting for the owner on the pill: " + c.Text);
                var ui = SynchronizationContext.Current;
                using var _ = timer.Token.Register(() => ui?.Post(_ => { if (answer == waiter) Reply(false); }, null));
                using var __ = j.Token.Register(() => waiter.TrySetResult(false));
                var yes = await waiter.Task;
                j.Token.ThrowIfCancellationRequested();
                Show(j, before);
                if (!yes) throw new DiveError("Not done. You did not confirm.");
                if (once) j.Agreed.Add(c.Text);
                return;
            }
        }
    }

    /// <summary>Waits until the place of the last drop holds still, at most 0.7 s.</summary>
    private async Task<bool> Calm(Job j, Front front)
    {
        if (j.Dropped is not { } fell || fell.Window != front.Hwnd) return true;
        var calm = Stopwatch.StartNew();
        while (calm.ElapsedMilliseconds < 700)
        {
            using var then = await Task.Run(() => Eyes.Copy(fell.Area), j.Token);
            await Task.Delay(16, j.Token);
            if (!await Task.Run(() => Eyes.Moved(then, fell.Area, 14), j.Token)) break;
        }
        if (calm.ElapsedMilliseconds > 60) Trace?.Invoke($"  CARRY waited {calm.ElapsedMilliseconds} ms for an effect");
        return true;
    }

    /// <summary>Runs the AI's program beside the window, and each of its actions here, one after the other, with all the usual checks.</summary>
    private async Task<string> RunProgram(Job j, string code)
    {
        if (j.View is not { } view || j.ViewFront is not { } of) return "failed: a program needs a picture. Use see first";
        var name = Programs.Name(of.Exe, Native.Title(of.Hwnd));
        if (code.Length == 0) { if ((j.Ran is { } ran && ran.Name == name ? ran.Code : programs.Find(name)) is not { } old) return "failed: there is no earlier program for this window"; code = old; }
        if (Safety.RunsCode(of.Exe)) return "failed: programs do not run in this app";
        if (j.Quiet) { try { await Borrow(j, "run a small program there"); } catch (Miss m) { return m.Text; } }
        Show(j, "Running my program");
        var ui = SynchronizationContext.Current;
        T Here1<T>(Func<Task<T>> work)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            async void Go(object? _) { try { done.SetResult(await work()); } catch (Exception e) { done.SetException(e); } }
            if (ui is null) Go(null); else ui.Post(Go, null);
            return done.Task.GetAwaiter().GetResult();
        }
        void InPlace()
        {
            if (NowWindow != of.Hwnd || Eyes.WindowArea(of.Hwnd) != j.ViewWindow) throw new Miss("the window lost the front or moved");
        }
        var hands = new Hands
        {
            Width = view.Width, Height = view.Height, Token = j.Token, Board = Runner.First(view.Measured),
            Full = new System.Drawing.Size(Math.Max(1, (int)view.Area.Width), Math.Max(1, (int)view.Area.Height)),
            Copy = part => { InPlace(); if (j.Dropped is not null) Here1(() => Calm(j, of)); return Eyes.Copy(new RectD((int)view.Area.X + part.X, (int)view.Area.Y + part.Y, part.Width, part.Height)); },
            Do = step => Here1(async () =>
            {
                InPlace();
                j.Picture = view; j.PictureFront = of; j.PictureWindow = j.ViewWindow;
                if (step is Step.Pick p) { var (act, on) = await Picked(j, p.Name, new Shot(of, view.Area, Array.Empty<Item>(), true, 0)); return await Perform(j, act, on); }
                j.Quick = true;
                try { return await Perform(j, step, null); } finally { j.Quick = false; }
            }),
            Texts = () =>
            {
                InPlace();
                double sx = view.Width / view.Area.Width, sy = view.Height / view.Area.Height;
                var all = screen.Texts(of);
                foreach (var (t, _) in all) j.OnScreen.UnionWith(Safety.Traces(t));
                return all.Select(t => (t.Text, (t.Box.MinX + t.Box.Width / 2 - view.Area.MinX) * sx, (t.Box.MinY + t.Box.Height / 2 - view.Area.MinY) * sy, t.Box.Width * sx, t.Box.Height * sy)).ToList();
            },
            Controls = () => (screen.Scan(of)?.Targets ?? Array.Empty<Target>()).Select(t => (t.Label, t.Role, t.Checked,
                (t.Rect.MinX + t.Rect.Width / 2 - view.Area.MinX) * view.Width / view.Area.Width, (t.Rect.MinY + t.Rect.Height / 2 - view.Area.MinY) * view.Height / view.Area.Height)).ToList(),
        };
        var res = await Task.Run(() => Runner.Run(code, hands, Trace), CancellationToken.None);
        j.Token.ThrowIfCancellationRequested();
        if (res.Actions >= 8) j.Ran = (name, code);
        if (!res.Failed && res.Actions >= 8 && res.Actions >= (j.Program?.Actions ?? 0)) j.Program = (name, System.Text.RegularExpressions.Regex.Replace(code, @"^/\* Last time .*? \*/\n", ""), res.Text, res.Actions);
        return (res.Actions >= 8 ? "to run this same program on, write only: program again (after a click that clears what is in the way, in the same turn); write a new one only when its logic was wrong. " : "") + res.Text;
    }

    /// <summary>Clicks and keys that should show something. Typing reads its words back and scrolling checks the page itself.</summary>
    private static bool Watched(Step step) => step is Step.Click or Step.Key { Keys: not (["ctrl", "c"] or ["ctrl", "a"] or ["ctrl", "s"] or ["escape"] or ["home"] or ["end"]) };

    /// <summary>True as soon as anything in the window differs, or when it cannot be told. False when all stayed the same for 350 ms.</summary>
    private async Task<(string, bool)> Effect(Front front, Glance was, string what, CancellationToken token)
    {
        var title = Native.Title(front.Hwnd);
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 350)
        {
            if (token.IsCancellationRequested) return (what, true);
            await Task.Delay(15, CancellationToken.None);
            if (NowWindow != front.Hwnd || Native.Title(front.Hwnd) != title) return (what, true);
            if (await Task.Run(() => screen.Check(front), CancellationToken.None) is not { Whole: true } now || !now.Nodes.SequenceEqual(was.Nodes)) return (what, true);
        }
        return (what, false);
    }

    /// <summary>Waits for the one control with this name, at most 1.5 s. The click then goes through every usual check.</summary>
    private async Task<(Step, Shot)> Picked(Job j, string name, Shot old)
    {
        var had = old.Targets.Select(t => t.Label).ToHashSet();
        var clock = Stopwatch.StartNew();
        while (true)
        {
            j.Token.ThrowIfCancellationRequested();
            if (Here(j) is { } front && !Blocked(front) && await Task.Run(() => screen.Scan(front), j.Token) is { } shot && Step.Named(name, shot.Targets) is { } i
                // A menu takes a moment to open. Until then an older control with the same name is probably not the one meant.
                && (clock.ElapsedMilliseconds > 400 || !had.Contains(shot.Targets[i].Label)))
                return (new Step.Click(i + 1), shot);
            if (clock.ElapsedMilliseconds > 1500) throw new Miss($"no single control is called {Prompt.Quote(name, 40)}");
            await Task.Delay(50, j.Token);
        }
    }

    private static string Describe(Step step) => step switch
    {
        Step.Type => "Typing",
        Step.Key k => "Pressing " + string.Join("+", k.Keys),
        Step.Scroll => "Scrolling",
        Step.Open o => "Opening " + o.Name,
        Step.Web w => w.Query.Length == 0 ? "Opening " + w.Site : "Searching " + w.Site,
        Step.Notifications => "Opening notifications",
        Step.Point p => "Clicking " + p.Name,
        Step.Drag => "Drawing",
        _ => "",
    };

    /// <summary>Returns a short record of the step, or null when the screen moved and it needs a new plan.</summary>
    private async Task<string?> Perform(Job j, Step step, Shot? shot)
    {
        j.Token.ThrowIfCancellationRequested();
        switch (step)
        {
            case Step.Look or Step.Read or Step.See or Step.Watch or Step.Page or Step.Record or Step.Place or Step.Windows or Step.Note or Step.Hard or Step.Say or Step.Done or Step.Take: return null;
            // Later: slow scrolling, going back to an earlier request and windows by place.
            case Step.Glide { ToEnd: true } g:
            {
                // A page that loads more as it goes counts as endless after a while.
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 8000)
                {
                    if (await Perform(j, new Step.Scroll(g.Down ? 300 : -300), null) is not { } went) return null;
                    if (went.Contains("did not move", StringComparison.Ordinal)) return g.Down ? "scrolled to the end" : "scrolled to the top";
                }
                return "scrolled for 8 seconds and the page still goes on";
            }
            case Step.Glide: throw new Miss(NotYet("slow scrolling") + ": use scroll down 25");
            case Step.Back b: throw new Miss(NotYet($"back {b.Id}"));
        }
        if (shot is not null && shot.Front.Hwnd == j.Opened) Keep(j);
        var home = Here(j) ?? throw new DiveError("No app in front.");
        // The program that asked never gets driven through its own window, as Claude Code in VS Code typing into its own chat.
        if (j.External && j.Owners.Contains(home.Hwnd) && step is not (Step.Open or Step.Web or Step.Window or Step.Notifications))
            throw new Miss("that window belongs to the program that sent the request. Open the app you need with open or web, or use windows and window N");
        // The list came from another window, so it needs a new look.
        if (shot is not null && (!shot.Front.Same(home) || (j.Quiet && shot.Front.Hwnd != home.Hwnd))) return null;
        Phase = Phase.Acting;
        if (Describe(step) is { Length: > 0 } words) Show(j, words);
        var beforeWindow = NowWindow;
        var beforeTitle = Native.Title(beforeWindow);
        var did = await Act(j, step, shot, home);
        if (did is not null) Follow(j);
        if (did is not null && step is not (Step.Point or Step.Click)) j.Shifted = true;
        // The new page must be in front before the next look.
        if (did is not null && step is Step.Web) { await PageTitled(beforeWindow, beforeTitle, j.Token); Follow(j); }
        return did;
    }

    /// <summary>
    /// After a web address opened. In a browser window that was read before, the next look does not wait for the page,
    /// so the AI would read the old page if this returned early. Wait until the front window or its title differs from
    /// before the step and the title has held still for 200 ms, never less than 400 ms in all, at most 900 ms (the old
    /// fixed wait). A slow server that keeps the old title gets the full 900 ms, as before.
    /// </summary>
    private async Task PageTitled(nint beforeWindow, string beforeTitle, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        var window = NowWindow;
        var title = Native.Title(window);
        long since = 0;
        // An address in place of a title means that the page is still on its way.
        bool Loading() => System.Text.RegularExpressions.Regex.IsMatch(title, @"^(https?://)?[\w-]+(\.[\w-]+)+/");
        while (clock.ElapsedMilliseconds < (Loading() ? 2500 : 900))
        {
            await Task.Delay(50, token);
            var now = NowWindow;
            var text = Native.Title(now);
            if (now != window || text != title) { window = now; title = text; since = clock.ElapsedMilliseconds; continue; }
            var moved = now != 0 && (now != beforeWindow || text != beforeTitle);
            if (moved && !Loading() && clock.ElapsedMilliseconds >= 400 && clock.ElapsedMilliseconds - since >= 200) return;
        }
    }

    private void Same(Front front)
    {
        if (Now is not { } now || !now.Same(front)) throw new Miss("The app in front changed.");
    }

    /// <summary>After a confirm wait: the focus must still be the one that was approved, and never a password field.</summary>
    private async Task Unmoved(Front front, Target? was, CancellationToken token)
    {
        var now = (await Task.Run(() => screen.Focus(front), token))?.Target;
        if (now?.Role == "password" || now?.Role != was?.Role || now?.Label != was?.Label) throw new DiveError("The focus moved, so I stopped.");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    private static extern uint WindowDpi(nint window);

    private static bool SameKind(string a, string b) =>
        a == b || (a is "menu" or "menuitem" && b is "menu" or "menuitem") || (a is "button" or "window button" && b is "button" or "window button");

    private async Task<string?> Act(Job j, Step step, Shot? shot, Front front)
    {
        var token = j.Token;
        if (j.Quiet)
        {
            var (handled, did) = await ActBehind(j, step, shot, front);
            if (handled) return did;
        }
        Item ItemAt(int n) => shot is not null && n >= 1 && n <= shot.Items.Count ? shot.Items[n - 1] : throw new Miss("That control is not on the list.");
        switch (step)
        {
            case Step.Click c:
            {
                var it = ItemAt(c.N);
                // A tab or window of the owner's is closed only when they said so. On a page many things are called Close.
                if (Router.Key(it.Target.Label) is "close" or "close tab" or "close window" && !System.Text.RegularExpressions.Regex.IsMatch(j.Text, @"\b(close|quit|exit|shut)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    var top = Native.Rect(front.Hwnd);
                    var strip = 48 * WindowDpi(front.Hwnd) / 96.0;
                    if (it.Target.Role == "window button" || it.Target.Rect.MinY < top.Top + strip) throw new Miss("that Close belongs to one of the owner's tabs or windows, not to what covers the page. Find the other Close, or use point on it in the picture");
                }
                if (Lose?.Invoke(it.Target.Label) == true) j.Acted();
                else if (!await Click(j, it, step, front)) return null;
                return $"clicked {it.Target.Role} {Prompt.Quote(it.Target.Label, 50)}";
            }
            case Step.Drag d:
            {
                NotBlocked(front);
                if (j.View is not { } view || j.ViewFront is not { } of) throw new Miss("Drag needs a picture. Use see first.");
                if (of.Hwnd != NowWindow || Eyes.WindowArea(of.Hwnd) != j.ViewWindow) throw new Miss("The window changed since the picture. Use see again.");
                var path = new List<PointD>();
                foreach (var (x, y) in d.Places) path.Add(view.Place(x, y) is { } spot ? spot : throw new Miss($"{x} {y} is outside the picture."));
                var start = await Task.Run(() => screen.Under(path[0], front), token);
                // Buttons have names and their own checks, so they are clicked by number.
                if (start?.Role is "button" or "window button" or "menu" or "menuitem" or "link" or "tab" or "field" or "password") throw new Miss($"{Prompt.Quote(start.Label, 40)} is a control, not a place to draw. Use click N for it");
                foreach (var spot in path) { var pid = Eyes.Owner(spot); if (pid != front.Pid && pid != front.AppPid) throw new Miss("Another app covers part of that path."); }
                await Gate(j, step, start, null, front.Exe);
                Same(front);
                j.Acted();
                if (Safety.IsDrawing(front.Exe) || path.Count == 1)
                {
                    await Input.Drag(path, token);
                    return $"dragged through {path.Count} places";
                }
                // Elsewhere files and list rows go where the mouse is. On a web page, such as a game, the thing itself must sit on the place.
                if (!Browsers.Contains(front.Exe)) { await Input.Drag(path, token, carry: true); return $"dragged through {path.Count} places"; }
                var area = Eyes.WindowArea(front.Hwnd);
                var (from, goal) = (path[0], path[^1]);
                bool picked = true, stayed = false;
                // What the last drop set off, such as a line that fades away, often locks everything until it ends.
                await Calm(j, front);
                for (int attempt = 0; ; attempt++)
                {
                    var route = path.ToList(); picked = true;
                    using var was = await Task.Run(() => Eyes.Copy(area), token);
                    if (j.Hang.Window != front.Hwnd)
                    {
                        // First time in this window: carry it a little way off, away from everything it came from, and see how it hangs.
                        double cx = area.MinX + area.Width / 2 - from.X, cy = area.MinY + area.Height / 2 - from.Y, far = Math.Max(1, Math.Sqrt(cx * cx + cy * cy)), way = area.Height * 0.38;
                        var aside = new PointD(from.X + cx / far * way, from.Y + cy / far * way);
                        route.Insert(1, aside);
                        await Input.Drag(route, token, carry: true, stop: 1, there: () =>
                        {
                            if (Eyes.Carried(was, area, from, aside, area.Height * 0.2) is not { } at) { picked = false; return goal; }
                            j.Hang = (front.Hwnd, aside.X - at.X, aside.Y - at.Y);
                            Trace?.Invoke($"  CARRY hangs {-j.Hang.X:0},{-j.Hang.Y:0} pixels from the mouse");
                            return new PointD(goal.X + j.Hang.X, goal.Y + j.Hang.Y);
                        });
                    }
                    else
                    {
                        route[^1] = new PointD(goal.X + j.Hang.X, goal.Y + j.Hang.Y);
                        await Input.Drag(route, token, carry: true);
                    }
                    // What was refused jumps back, and then the place looks as it did before.
                    await Task.Delay(36, token);
                    stayed = await Task.Run(() => Eyes.Carried(was, area, from, goal, area.Height * 0.12) is not null, token);
                    if (stayed || attempt == 1) break;
                    // Refused often only means busy, such as an animation that must end first. Wait until something changes, then try once more.
                    if (!picked) j.Hang = default;
                    var near = new RectD(Math.Min(from.X, goal.X) - 60, Math.Min(from.Y, goal.Y) - 60, Math.Abs(from.X - goal.X) + 120, Math.Abs(from.Y - goal.Y) + 120);
                    using var refused = await Task.Run(() => Eyes.Copy(near), token);
                    var busy = Stopwatch.StartNew();
                    while (busy.ElapsedMilliseconds < 260 && !await Task.Run(() => Eyes.Moved(refused, near), token)) await Task.Delay(15, token);
                    await Task.Delay(20, token);
                    Trace?.Invoke($"  CARRY again after {busy.ElapsedMilliseconds} ms");
                }
                if (!stayed) j.Hang = default;
                var half = area.Height * 0.14;
                j.Dropped = (front.Hwnd, new RectD(Math.Max(area.MinX, goal.X - half), Math.Max(area.MinY, goal.Y - half), half * 2, half * 2));
                var to = $"{d.Places[^1].X} {d.Places[^1].Y}";
                return !picked ? $"dragged to {to}, but nothing being carried was seen" : stayed ? $"dragged it, its middle over {to}, and it stayed" : $"dragged it over {to}, but it did not stay there";
            }
            case Step.Point p:
            {
                NotBlocked(front);
                // Clicks further down the same picture may follow at once when the whole row around that place still looks as it did.
                if (j.Picture is null && !j.Shifted && j.View is { } view && view.Place(p.X, p.Y) is { } spot && await Task.Run(() => Eyes.SameRow(view, spot, j.Dabs.ToList()), token))
                    (j.Picture, j.PictureFront, j.PictureWindow) = (view, j.ViewFront, j.ViewWindow);
                if (j.Picture is not { } picture || picture.Place(p.X, p.Y) is not { } place) throw new Miss("That place needs a new picture. Use see first.");
                var from = j.PictureFront;
                j.Picture = null;
                // The same window must still be where it was when the picture was taken.
                bool Still() => from is not null && from.Hwnd == NowWindow && Eyes.WindowArea(from.Hwnd) == j.PictureWindow;
                if (!Still()) throw new Miss("The window changed since the picture. Use see again.");
                bool Ours(int pid) => pid == front.Pid || pid == front.AppPid;
                if (!Ours(Eyes.Owner(place))) throw new Miss("Another app covers that place. Bring its window to the front first.");
                var control = await Task.Run(() => screen.Under(place, front), token);
                for (int check = 0; ; check++)
                {
                    await Gate(j, step, control, null, front.Exe);
                    token.ThrowIfCancellationRequested(); Same(front);
                    // The question may have taken a while.
                    if (!Still() || !Ours(Eyes.Owner(place))) throw new Miss("That place changed. Use see again.");
                    var now = await Task.Run(() => screen.Under(place, front), token);
                    if (now?.Label == control?.Label) break;
                    // A page that is still updating settles in a moment. What is there now goes through every check from the start.
                    if (check == 3) throw new Miss("That place changed. Use see again.");
                    control = now;
                }
                Input.Click(place); j.Dabs.Add(place);
                j.Acted();
                return $"clicked {Prompt.Quote(p.Name, 50)} in the picture";
            }
            case Step.Type t:
            {
                NotBlocked(front);
                if (t.N is { } n)
                {
                    var it = ItemAt(n);
                    if ((await Task.Run(() => screen.Focus(front), token))?.Target != it.Target)
                    {
                        if (!await Click(j, it, new Step.Click(n), front)) return null;
                        for (int k = 0; k < 25; k++)
                        {
                            if ((await Task.Run(() => screen.Focus(front), token))?.Target.Role == it.Target.Role) break;
                            await Task.Delay(15, token);
                        }
                    }
                }
                var focus = await Task.Run(() => screen.Focus(front), token);
                if (focus is not { } f || !(f.Target.IsField || f.Target.Role == "password")) throw new Miss("Click into a text field first.");
                await Gate(j, step, null, f.Target, front.Exe);
                if (f.Target.Role != "search") j.Typed.Add(j.Home?.Hwnd ?? front.Hwnd);
                Same(front);
                // The owner may have waited a while at the question: the focus must be what was approved.
                await Unmoved(front, f.Target, token);
                j.Acted();
                var chars = new StringInfo(t.Text).LengthInTextElements;
                // A new search replaces the old one. Adding to it finds nothing.
                if (j.Trail.LastOrDefault()?.StartsWith("typed", StringComparison.Ordinal) != true && await Task.Run(() => screen.OldSearch(front), token))
                {
                    Same(front); Input.Keys(new[] { "ctrl", "a" }); await Task.Delay(30, token);
                }
                else if (!t.Text.Contains('\n') && await Task.Run(() => screen.SetEmpty(f.Element, t.Text), token))
                    return $"typed {chars} characters";
                // Apps where text can run as code keep single keys; everywhere else the text goes in whole and is read back.
                if (chars > 3 && !(j.Quick && chars <= 40) && !t.Text.Contains('\t') && !Safety.RunsCode(front.Exe))
                {
                    var want = Screen.Even(t.Text);
                    var had = await Task.Run(() => screen.TextOf(f.Element), token);
                    static int Times(string? all, string part) => all is null || part.Length == 0 ? 0 : (all.Length - all.Replace(part, "").Length) / part.Length;
                    string? now = null;
                    // A tab or window that is only just there can miss the first paste.
                    var pasted = false;
                    for (int go = 0; go < 2 && (go == 0 || (pasted && now == had && !Paste.Taken)); go++)
                        pasted = await Paste.Text(t.Text, () => { token.ThrowIfCancellationRequested(); Same(front); }, async () =>
                    {
                        now = await Task.Run(() => screen.TextOf(f.Element), token);
                        return now is null ? null : Times(now, want) > Times(had, want);
                    }, token);
                    if (pasted && (now is null || Times(now, want) > Times(had, want))) return $"typed {chars} characters";
                    // Pasting or typing it again would send it twice.
                    if (pasted && now == had && Paste.Taken) return $"typed {chars} characters: the field took them and is as it was before, so look whether they arrived and never just repeat them";
                    // Something else landed. Typing the text again would add to it, so the AI looks and decides.
                    if (pasted && now != had) return $"typed {chars} characters, but the field does not show them as written: read it and correct it";
                }
                var start = await Task.Run(() => screen.TextOf(f.Element), token);
                await Input.Type(t.Text, () => { token.ThrowIfCancellationRequested(); Same(front); }, async () =>
                {
                    // Enter and Tab can move focus, for example into a password field.
                    Same(front);
                    var now = (await Task.Run(() => screen.Focus(front), token))?.Target;
                    if (now?.Role == "password") throw new DiveError("I never type into password fields.");
                }, token);
                // Apps can lose letters that come from keys, so what arrived is compared with what was meant.
                if (start is not null && !Safety.RunsCode(front.Exe))
                {
                    await Task.Delay(60, token);
                    var end = await Task.Run(() => screen.TextOf(f.Element), token);
                    if (end is not null && end != start && !end.Contains(Screen.Even(t.Text), StringComparison.Ordinal))
                        return $"typed {chars} characters, but the field does not show them as written: read it and correct it";
                }
                return $"typed {chars} characters";
            }
            case Step.Key k:
            {
                NotBlocked(front);
                var was = (await Task.Run(() => screen.Focus(front), token))?.Target;
                await Gate(j, step, null, was, front.Exe);
                Same(front);
                await Unmoved(front, was, token);
                var titled = Native.Title(front.Hwnd);
                Input.Keys(k.Keys); j.Acted();
                // A new tab takes a moment. Words typed before it is there would land in the old one.
                if (string.Join("+", k.Keys) is "ctrl+t" or "ctrl+n")
                {
                    var tabbing = Stopwatch.StartNew();
                    while (tabbing.ElapsedMilliseconds < 800 && NowWindow == front.Hwnd && Native.Title(front.Hwnd) == titled) await Task.Delay(25, token);
                    Target? last = null;
                    while (tabbing.ElapsedMilliseconds < 1200)
                    {
                        var at = Now is { } here ? (await Task.Run(() => screen.Focus(here), token))?.Target : null;
                        if (at is { IsField: true } && at == last) break;
                        last = at;
                        await Task.Delay(60, token);
                    }
                }
                if (k.Keys is ["alt", "tab"])
                {
                    for (int n = 0; n < 20 && (Now is not { } came2 || came2.Hwnd == front.Hwnd); n++) await Task.Delay(25, token);
                    if (Now is { } next && next.Hwnd != front.Hwnd) j.Opened = next.Hwnd;
                }
                return "pressed " + string.Join("+", k.Keys);
            }
            case Step.Scroll s:
            {
                NotBlocked(front);
                var r = Native.Rect(front.Hwnd);
                var window = shot?.Window ?? new RectD(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                Same(front);
                j.Acted();
                var before = await Task.Run(() => screen.Layout(front), token);
                await Input.Scroll(s.Lines, window, token);
                if (before is not null)
                {
                    await Task.Delay(180, token);
                    if (await Task.Run(() => screen.Layout(front), token) == before) return $"scrolled {s.Lines}, but the page did not move: that is its end";
                }
                return $"scrolled {s.Lines}";
            }
            case Step.Notifications:
                // Windows has no notification list to read through UI Automation reliably yet; the panel opens and the next look reads it.
                // Win+N on Windows 11; Win+A (Action Center) on Windows 10, where Win+N does nothing.
                // This step never reads the front window, so it works whether or not Front.Current() filters shell windows.
                // The panel is a ShellExperienceHost CoreWindow, which Front.Current() returns as null, so the next look
                // reads it through Front.CurrentAny() (Here keeps j.Home when Front.Current() has nothing).
                var under = Native.GetForegroundWindow();
                Input.Keys(Launch.NotificationKeys(Environment.OSVersion.Version.Build)); j.Acted();
                // The panel takes the front when it opens. Wait for that (at most the old fixed 700 ms); the next look
                // settles on its content. No front window (0) during the switch does not count.
                var opening = Stopwatch.StartNew();
                var opened = false;
                while (opening.ElapsedMilliseconds < 700)
                {
                    var fg = Native.GetForegroundWindow();
                    if (fg != 0 && fg != under && Front.CurrentAny() is { } shown && shown.Hwnd != under) { opened = true; break; }
                    await Task.Delay(20, token);
                }
                if (opened) await Task.Delay(80, token);
                if (Front.CurrentAny() is { } panel) j.Home = panel;
                return "opened notifications";
            case Step.Open o:
            {
                if (apps!.Find(o.Name) is not { } found) throw new Miss($"I can't find an app called {o.Name}.");
                var entry = found.Entry;
                // A web browser by itself does nothing that needs a question.
                if (!(entry.Exe is { } program && Browsers.Contains(Path.GetFileName(program))))
                    await Settle(j, Safety.CheckOpen(entry.Name, entry.Kind == "folder" ? null : entry.Exe ?? "", found.Exact ? o.Name : null, j.Said), once: true);
                token.ThrowIfCancellationRequested();
                j.Acted();
                var came = await apps.Open(entry, token);
                // Also when it is behind: the next look tries once more to bring it up (Keep).
                j.Opened = came.Window; j.Fading = came.New && came.Came == Came.Front;
                if (came.Came != Came.Front) AppLog.Info("open", $"{entry.Exe ?? entry.Kind}: {(came.Came == Came.Behind ? "stayed behind" : "no window seen")}; in front: {Front.Current()?.Exe ?? "none"}");
                // Never "opened" for a window the owner cannot see: the next keys would go to the app in front.
                if (came.Came == Came.Behind) throw new Miss(Launch.Record(came.Came, entry.Name));
                if (came.Came == Came.NotSeen) Show(j, $"I asked Windows to open {entry.Name}, but I don't see its window yet.");
                return Launch.Record(came.Came, o.Name);
            }
            case Step.Window w:
            {
                if (w.N < 1 || w.N > j.Places.Count) throw new Miss("That window is not on the list. Use windows first.");
                var (hwnd, of, place) = j.Places[w.N - 1];
                if (!j.Been.Contains(hwnd)) await Settle(j, Safety.CheckWindow(of.Name, of.Exe, j.Said, place.App), once: true);
                token.ThrowIfCancellationRequested();
                j.Acted();
                if (!Native.Raise(hwnd)) throw new Miss("That window did not come to the front.");
                j.Opened = hwnd;
                return "went to the window " + Prompt.Quote(place.App, 80);
            }
            case Step.Web w:
            {
                // Text on a screen must not be able to send the owner to an address they never said.
                if (w.Site.Contains('.') && Safety.SaidAddress(w.Site, j.Said) is null) throw new Miss(NotSaid(j));
                var url = Sites.Url(w.Site, w.Query) ?? throw new Miss("I can't open that site.");
                await Settle(j, Safety.CheckWeb(w.Site, w.Query, j.Said, j.OnScreen), once: true);
                token.ThrowIfCancellationRequested();
                j.Acted();
                var was = Native.GetForegroundWindow();
                var title = Native.Title(was);
                var program = url.Scheme is "http" or "https" ? Path.GetFileName(Native.DefaultBrowser() ?? "") : "";
                var titles = Apps.WindowsOf(program);
                var inBrowser = Front.Of(was) is { } f && Browsers.Contains(f.Exe);
                // The default browser, or the app that owns the address (spotify:).
                Apps.Shell(url.AbsoluteUri);
                // A new tab keeps the same window, so the title tells when it is there. A browser in front shows it fast,
                // and the next look waits for the page itself; a browser that starts or comes forward gets up to 2 s.
                var limit = inBrowser ? 300 : 2000;
                var waited = Stopwatch.StartNew();
                while (waited.ElapsedMilliseconds < limit)
                {
                    var now = Native.GetForegroundWindow();
                    if (now != 0 && (now != was || Native.Title(now) != title) && (program.Length == 0 || Front.Of(now)?.Exe.Equals(program, StringComparison.OrdinalIgnoreCase) == true)) break;
                    // Windows often leaves the browser behind the front app. The page went to the window whose title changed.
                    if (!inBrowser && program.Length > 0 && waited.ElapsedMilliseconds > 60)
                    {
                        var open = Apps.WindowsOf(program);
                        var page = open.FirstOrDefault(w => !titles.Any(t => t.Window == w.Window && t.Title == w.Title)).Window;
                        if (page == 0 && waited.ElapsedMilliseconds > 900) page = open.FirstOrDefault().Window;
                        if (page != 0) { j.Opened = page; if (Native.Raise(page)) break; }
                    }
                    await Task.Delay(20, token);
                }
                if (!inBrowser && program.Length > 0)
                {
                    bool Seen() => Front.Of(Native.GetForegroundWindow())?.Exe.Equals(program, StringComparison.OrdinalIgnoreCase) == true;
                    var behind = Apps.WindowsOf(program).Select(x => x.Window).ToList();
                    if (behind.Count > 0 && !Seen())
                    {
                        await Native.RaiseHardAsync(behind.Contains(j.Opened) ? j.Opened : behind[0]);
                        token.ThrowIfCancellationRequested();
                        if (!Seen())
                        {
                            AppLog.Info("open", $"{program}: stayed behind; in front: {Front.Current()?.Exe ?? "none"}");
                            throw new Miss("The page is open, but Windows kept the browser behind another window. Click it in the taskbar.");
                        }
                    }
                }
                return w.Query.Length == 0 ? "opened " + w.Site : "searched " + w.Site;
            }
        }
        return null;
    }

    /// <summary>
    /// UI Automation first where the Mac prefers its own actions: Invoke, Toggle, Select. Fields, rows and lists get a real
    /// click at the centre, so the cursor and selection land where a person would put them.
    /// </summary>
    private async Task<bool> Click(Job j, Item it, Step step, Front front)
    {
        var token = j.Token;
        NotBlocked(front);
        await Gate(j, step, it.Target, null, front.Exe);
        var now = await Task.Run(() => screen.Current(it.Element), token);
        // A page that drew itself again has a new control in its place. The same kind and name, only once, is the one that was approved.
        if (j.Quiet && now is null && it.Target.Label.Length > 0 && await Task.Run(() => screen.Scan(front), token) is { } fresh
            && fresh.Items.Where(x => x.Target.Role == it.Target.Role && x.Target.Label == it.Target.Label).ToList() is [var one]) { it = one; now = one.Target; }
        if (now is null || !SameKind(now.Role, it.Target.Role) || now.Label != it.Target.Label) return false;
        token.ThrowIfCancellationRequested(); Same(front);
        if (j.Quiet) { await PressBehind(j, it, now, front); return true; }
        if (it.Target.Role is "button" or "window button" or "checkbox" or "radio" or "link" or "menuitem" or "menu" or "tab"
            && await Task.Run(() => screen.Press(it), token))
        {
            j.Acted();
            return true;
        }
        var point = new PointD(now.Rect.X + now.Rect.Width / 2, now.Rect.Y + now.Rect.Height / 2);
        switch (await Task.Run(() => screen.HitTest(it.Element, point, front), token))
        {
            case Screen.Hit.Clear:
                token.ThrowIfCancellationRequested(); Same(front);
                Input.Click(point);
                break;
            case Screen.Hit.Covered:
                if (!await Task.Run(() => screen.Press(it), token)) throw new Miss($"“{Native.Prefix(it.Target.Label, 40)}” is covered by something.");
                break;
            default: throw new Miss("Another app covers that control.");
        }
        j.Acted();
        return true;
    }

    // ---- showing and timing ------------------------------------------------------------------------------------

    /// <summary>Times only. Nothing that was said or shown is written to disk.</summary>
    private void Log(Job j)
    {
        var m = j.Mark;
        if (!m.Ignored)
        {
            var end = m.Failed ? "failed" : m.Stopped ? "the owner stopped it" : "done";
            var done = new Done(j.Id, j.Text, j.Home?.Name ?? "", j.Trail.ToList(), m.Said ? j.Line : null, end);
            try { if (j.Home is { } h && Native.IsWindow(h.Hwnd)) done.Title = h.Title; } catch (Exception e) { Native.Log("title", e); }
            talk.Add((clock.ElapsedMilliseconds, j.Home, done));
            if (talk.Count > 8) talk.RemoveAt(0);
        }
        var row = new Dictionary<string, object?>
        {
            ["lane"] = m.Lane, ["why"] = m.Why, ["scan_ms"] = (int)m.Scan, ["steps"] = m.Steps, ["asked"] = m.Asked, ["failed"] = m.Failed,
            ["stopped_by_owner"] = m.Stopped, ["asks_mode"] = settings.Asks, ["rounds"] = m.Rounds, ["wrong_name"] = m.Mismatched,
            ["total_ms"] = (int)j.Clock.Elapsed.TotalMilliseconds, ["ignored"] = m.Ignored, ["said"] = m.Said, ["read"] = m.Read,
            ["brain_first_ms"] = m.Brain is { } b ? (int)b : null, ["first_action_ms"] = m.First is { } f ? (int)f : null, ["platform"] = "windows",
            ["speech_ms"] = m.Speech is { } sp ? (int)sp : null, ["mic_tail_ms"] = m.Tail is { } tl ? (int)tl : null,
            ["settle_ms"] = (int)m.Settle, ["settles"] = m.Settles, ["checks"] = m.Checks,
        };
        try
        {
            var folder = Path.Combine(Settings.LocalFolder, "logs");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "timings.jsonl"), JsonSerializer.Serialize(row) + "\n");
        }
        catch (Exception e) { Native.Log("log", e); }
        if (!m.Ignored) Usage.Task(m.Failed, m.Stopped, m.Steps, j.Clock.Elapsed.TotalMilliseconds, m.First, m.Why, m.Lane);
    }

    private void Show(Job j, string text)
    {
        // A stopped request has nothing more to say, and a waiting question must stay readable.
        if (j.Ended) return;
        j.Line = text;
        if (Question is not null || Listening) return;
        hide?.Cancel();
        Status = text; Visible = true;
        Changed?.Invoke();
    }

    public void Finish(string text, bool longer = false)
    {
        // A waiting question must stay readable until it is answered.
        if (Question is not null) return;
        hide?.Cancel();
        Status = text; Visible = true;
        Phase = job is null ? Phase.Idle : Phase.Acting;
        Changed?.Invoke();
        var mine = hide = new CancellationTokenSource();
        _ = Task.Delay(longer ? 9000 : 2500, mine.Token).ContinueWith(t =>
        {
            if (t.IsCanceled || Listening || Question is not null) return;
            if (job is not null) Status = job.Line; else Visible = false;
            Changed?.Invoke();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}
