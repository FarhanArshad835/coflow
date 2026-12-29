using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Coflow.Core;
using static Coflow.App.Native;

namespace Coflow.App;

internal static class Program
{
    private const string MutexName = "Local\\Coflow.Windows.SingleInstance";
    private const string ShowName = "Local\\Coflow.Windows.ShowSettings";
    private static Main? running;

    [STAThread]
    public static int Main()
    {
        // Started by a browser for the Coflow extension: only relay, with nothing of the app.
        if (Bridge.Started(Environment.GetCommandLineArgs())) return Bridge.Relay();
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) { Log("crash", ex); Usage.Error(ex, "crash", true); }
            // The process ends now. Without this the tray keeps a dead icon until the mouse passes over it.
            running?.RemoveTray();
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log("task", e.Exception); Usage.Error(e.Exception, "task", false); e.SetObserved(); };

        using var mutex = new Mutex(true, MutexName, out var first);
        if (first) Settings.MoveOldFolders();
        if (!first)
        {
            // Coflow runs already. Started again, it opens the settings of the running one. This process was just started
            // by the owner, so it may hand the right to come to the front over to the running one.
            try
            {
                AllowSetForegroundWindow(ASFW_ANY);
                using var show = EventWaitHandle.OpenExisting(ShowName);
                show.Set();
            }
            catch (Exception e) { Log("second start", e); }
            return 0;
        }
        AppLog.Info("start", $"Coflow {typeof(Program).Assembly.GetName().Version} on {Environment.OSVersion.VersionString}, {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
        ClaudeSession.Diagnostics = text => AppLog.Info("claude", text);
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var main = running = new Main(app.Dispatcher);
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log("ui", e.Exception);
            Usage.Error(e.Exception, "ui", false);
            e.Handled = true;
            main.Oops();
        };
        app.Startup += (_, _) => main.Start();
        app.Exit += (_, _) => main.Dispose();
        var waiter = new Thread(() =>
        {
            while (signal.WaitOne()) app.Dispatcher.BeginInvoke(main.OpenSettings);
        }) { IsBackground = true, Name = "Coflow second start" };
        waiter.Start();
        return app.Run();
    }
}

/// <summary>Wires the parts together on the UI thread.</summary>
internal sealed class Main(Dispatcher ui) : IDisposable
{
    private const int TypeHotkey = 1;
    public Settings Settings { get; } = Settings.Load();
    public Engine Engine { get; private set; } = null!;
    private Overlay? overlay;
    private WorkFrame? frame;
    private AskBox? ask;
    private SettingsWindow? window;
    private Tray? tray;
    public Updater? Updater { get; private set; }
    private Hooks? hooks;
    private AskServer? asks;
    private Speech speech = null!;
    private HwndSource? messages;
    private Desktop.Combo? typeCombo;
    private string? typeComboTaken;

    // The talk key: the microphone starts at once, the pill only after the key was held alone for a moment.
    private DispatcherTimer? talkTimer;
    private bool talkShown, micOn, warnedClaude;

    /// <summary>The active microphones for the settings window.</summary>
    public List<MicDevice> MicDevices() => speech.Devices();

    /// <summary>The owner picked a microphone (null: follow the Windows default).</summary>
    public void SetMic(string? id)
    {
        Settings.MicDevice = id;
        speech.DeviceId = id;
        Settings.Save();
    }
    public string? HooksProblem => hooks?.Problem;

    /// <summary>What settings say about the typed-box hotkey.</summary>
    public string TypeComboText => typeCombo is null
        ? "No hotkey is free right now. Use Type a request in the tray menu."
        : typeComboTaken is null ? $"{typeCombo.Name} opens the typed box." : $"{typeComboTaken} is used by another app, so {typeCombo.Name} opens the typed box.";

    public void Start()
    {
        Usage.Start(Settings);
        // Speech comes first so the warm-up starts at once, with the saved choices.
        Try("speech", () =>
        {
            SpeechSetup.Preferred = Settings.Engine == "whisper" ? SpeechEngine.Whisper : SpeechEngine.Parakeet;
            SpeechSetup.WhisperModel = Settings.Speech;
            speech = new Speech { DeviceId = Settings.MicDevice };
        });
        speech ??= new Speech();
        tidy = new Timer(_ => { try { HandRecord.Clean(HandMouse.Recordings, DateTime.UtcNow); } catch (Exception e) { Log("hand recordings", e); } }, null, TimeSpan.FromSeconds(20), TimeSpan.FromHours(6));
        Screen.EnableAppAccessibility();
        // The tray comes first: whatever fails after it, the owner can still open settings, read the log or quit.
        Try("tray", () => tray = new Tray(() => ui.BeginInvoke(OpenAsk, DispatcherPriority.ApplicationIdle), OpenSettings, OpenLogs, () => Application.Current.Shutdown(), ToggleHand, PracticeHand));
        Try("engine", () =>
        {
            Engine = new Engine(Settings);
            Engine.Changed += () => { overlay?.Show(Engine); frame?.Update(); window?.Refresh(); };
            Engine.Halted += () => { CancelTalk(); speech.Stop(); };
            Engine.AppsLoaded += names => ui.BeginInvoke(() => speech.Vocabulary = names);
            asks = new AskServer(Engine, ui); asks.Start();
            // The Coflow extension's host is this program: browsers start it to relay. Written again at each start, so it follows an update.
            if (Environment.ProcessPath is { } self) Bridge.Register(self);
            // Claude Code on this PC learns how to hand tasks to Coflow.
            Skill.Install();
            Engine.Hearing = (audio, token) => speech.Transcribe(audio, Settings.Speech, token);
        });
        if (Engine is null) { UpdateTray(); return; }
        Try("overlay", () =>
        {
            overlay = new Overlay();
            overlay.Answered += yes => Engine.Reply(yes);
        });
        // The frame around the window a request works in behind the owner's, with Take over.
        Try("work frame", () => frame = new WorkFrame(Engine));
        Try("typed box", () =>
        {
            ask = new AskBox();
            ask.Drafted += (text, app) => Engine.Drafting(text, app);
            ask.Sent += (text, app) =>
            {
                // Give the request back to its app before the box goes, so the request never lands on Coflow.
                if (app != 0) Raise(app);
                ask.Hide();
                Engine.StepAside();
                Engine.Handle(text);
            };
        });
        Try("hooks", () =>
        {
            hooks = new Hooks(ui, Settings.Hotkey);
            hooks.Talk += (down, alone) => { if (down) TalkDown(); else _ = TalkUp(alone); };
            hooks.TalkJoined += TalkJoined;
            hooks.Touched += (escape, window, switching, typed) => Engine.Touched(escape, window, switching, typed);
            hooks.Front += hwnd => Engine.LastApp = hwnd;
            hooks.Health += _ => { UpdateTray(); window?.Refresh(); };
            if (Front.Current() is { } f) Engine.LastApp = f.Hwnd;
        });
        Try("messages", () =>
        {
            // A hidden top-level window gets the typed-box hotkey, the session lock and sleep. Message-only windows miss broadcasts.
            var p = new HwndSourceParameters("Coflow messages") { Width = 0, Height = 0, WindowStyle = 0, ExtendedWindowStyle = (int)WS_EX_TOOLWINDOW };
            messages = new HwndSource(p);
            messages.AddHook(OnMessage);
            RegisterTypeHotkey();
            if (!WTSRegisterSessionNotification(messages.Handle, NOTIFY_FOR_THIS_SESSION)) AppLog.Info("session", "lock notifications are off");
        });
        UpdateTray();
        Try("updates", () => { Updater = new Updater(Settings, ui, tray, () => Application.Current.Shutdown()); Updater.Start(); });
        _ = Engine.StartAsync();
        if (!Settings.Welcomed) ui.BeginInvoke(OpenWelcome, DispatcherPriority.ApplicationIdle);
    }

    private static void Try(string part, Action a)
    {
        try { a(); }
        catch (Exception e) { Log("start " + part, e); }
    }

    /// <summary>An unexpected failure on the UI thread. It is logged; the owner sees a short line, and Coflow keeps running.</summary>
    public void Oops()
    {
        try { Engine?.Finish("Something went wrong. Try again."); } catch (Exception e) { Log("oops", e); }
    }

    /// <summary>Tries the saved combo, then the others, so a combo another app holds never leaves the box without a key.</summary>
    private void RegisterTypeHotkey()
    {
        if (messages is null) return;
        UnregisterHotKey(messages.Handle, TypeHotkey);
        typeCombo = null; typeComboTaken = null;
        foreach (var c in Desktop.TypeComboOrder(Settings.TypeHotkey))
        {
            if (RegisterHotKey(messages.Handle, TypeHotkey, c.Mods | MOD_NOREPEAT, c.Vk)) { typeCombo = c; break; }
            AppLog.Info("hotkey", $"{c.Name} is taken (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        }
        var wanted = Desktop.TypeCombo(Settings.TypeHotkey);
        if (typeCombo is not null && typeCombo != wanted) typeComboTaken = wanted.Name;
        UpdateTray();
    }

    private void UpdateTray() => tray?.SetText(Settings.HotkeyName, typeCombo?.Name, hooks?.Problem);

    private nint OnMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_HOTKEY when wParam == TypeHotkey: OpenAsk(); handled = true; break;
            // Locked, switched user or asleep: nobody watches the screen, so everything stops.
            case WM_WTSSESSION_CHANGE when (int)wParam is WTS_SESSION_LOCK or WTS_CONSOLE_DISCONNECT or WTS_REMOTE_DISCONNECT:
            case WM_POWERBROADCAST when (int)wParam == PBT_APMSUSPEND:
                Engine?.Stop();
                // The camera never stays on behind a locked screen.
                StopHand();
                break;
        }
        return 0;
    }

    /// <summary>Opens the typed box for the app that was in front.</summary>
    public void OpenAsk()
    {
        if (ask is null || Engine is null) return;
        if (ask.IsVisible) { ask.Open(Engine.LastApp); return; }
        var front = GetForegroundWindow();
        var app = front != 0 && Pid(front) != Environment.ProcessId && !Front.IsShell(front) ? front : Engine.LastApp;
        Engine.Prepare();
        ask.Open(app);
    }

    public void OpenSettings() => Open(false);

    private void OpenWelcome() => Open(true);

    private void Open(bool welcome)
    {
        // The second-start signal can arrive before Start has built the parts.
        if (Engine is null) return;
        if (window is null)
        {
            window = new SettingsWindow(this, welcome);
            window.Closed += (_, _) => window = null;
        }
        window.Bring();
    }

    /// <summary>Saves the settings and applies them: the talk key, the typed-box hotkey, the tray text.</summary>
    public void Save()
    {
        Settings.Save();
        hooks?.SetKey(Settings.Hotkey);
        if (typeCombo?.Id != Settings.TypeHotkey || typeComboTaken is not null) RegisterTypeHotkey();
        UpdateTray();
        window?.Refresh();
    }

    public void OpenLogs()
    {
        try
        {
            Directory.CreateDirectory(AppLog.Folder);
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { AppLog.Folder }, UseShellExecute = false });
        }
        catch (Exception e) { Log("open logs", e); }
    }

    // ---- the talk key ----------------------------------------------------------------------------------------------

    private void TalkDown()
    {
        if (signed is not null) { signed = null; talkShown = false; }
        CancelTalk();
        // Recording starts now so no word is lost. Nothing shows yet: this may be right Ctrl+C.
        micOn = SpeechSetup.Status.Ready && speech.Start();
        talkTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(Desktop.TalkShowMs), DispatcherPriority.Input, (_, _) => ShowTalk(), ui);
        talkTimer.Start();
    }

    /// <summary>The key was held alone long enough: this is talk.</summary>
    private void ShowTalk()
    {
        talkTimer?.Stop(); talkTimer = null;
        if (!SpeechSetup.Status.Ready)
        {
            // The talk key never starts a download. Setup happens in the window.
            Engine.Finish(SpeechSetup.Status.Error ?? "Speech is not set up yet. Open Coflow to set up Parakeet.", true);
            if (Settings.Welcomed) OpenSettings(); else OpenWelcome();
            return;
        }
        if (!micOn)
        {
            Engine.Finish("No microphone. Check Windows Settings, Privacy, Microphone, and let desktop apps use it.", true);
            return;
        }
        // Once, say plainly that Claude Code is missing or signed out, instead of failing after the words.
        if (!warnedClaude && !Engine.ClaudeReady && !Engine.Claude.StartsWith("Checking", StringComparison.Ordinal))
        {
            warnedClaude = true;
            speech.Stop(); micOn = false;
            Engine.Finish(Engine.Claude, true);
            return;
        }
        talkShown = true;
        Engine.BeginListening();
    }

    /// <summary>Another key joined the talk key: a shortcut. Before the pill shows, drop it without a trace.</summary>
    private void TalkJoined()
    {
        if (talkShown) return;
        CancelTalk();
    }

    private void CancelTalk()
    {
        talkTimer?.Stop(); talkTimer = null;
        if (!talkShown && micOn) speech.Stop();
        micOn = false;
    }

    private async Task TalkUp(bool alone)
    {
        signed = null;
        talkTimer?.Stop(); talkTimer = null;
        if (!talkShown)
        {
            // A tap or a shortcut: nothing showed, so nothing to undo.
            if (micOn) speech.Stop();
            micOn = false;
            return;
        }
        talkShown = false; micOn = false;
        // A stop already ended the listening and dropped the microphone.
        if (!speech.Recording) return;
        // Right Ctrl with another key is a shortcut, not talk.
        if (!alone) { speech.Stop(); Engine.EndListening(null); return; }
        // Read before any await: a Stop during the mic wait must also drop these words.
        var generation = Engine.Generation;
        var released = Stopwatch.StartNew();
        if (await speech.Finish() is not { } got) { Engine.EndListening(null); return; }
        if (Engine.Generation != generation) return;
        if (got.Why is not null) { Engine.EndListening(got.Why); return; }
        Engine.Transcribing();
        try
        {
            var text = await speech.Transcribe(got.Audio, Settings.Speech, CancellationToken.None);
            // Stop, the session lock and sleep all go through Engine.Stop: words heard before it must not run after it.
            if (Engine.Generation != generation) return;
            if (text.Length == 0) Engine.EndListening("I did not catch that. Try again.");
            else Engine.Heard(text, released.Elapsed.TotalMilliseconds, got.TailMs);
        }
        catch (Exception e)
        {
            Log("transcribe", e);
            if (Engine.Generation != generation) return;
            Engine.EndListening("Speech to text failed. Try the typed box: " + (typeCombo?.Name ?? "the tray menu") + ".");
        }
    }

    /// <summary>Set while the owner talks after the call sign. No key is held then, so the words themselves say when it is over.</summary>
    private volatile TalkEnd? signed; private bool listens;

    /// <summary>The call sign: like taking a call. Once to talk, and once more to finish at once, but silence does that too.</summary>
    private void TalkBySign()
    {
        if (signed is not null && speech.Recording) { _ = TalkUp(true); return; }
        // The owner already holds the talk key.
        if (talkShown && speech.Recording) return;
        if (!listens) { listens = true; speech.Level += Hear; }
        talkShown = false;
        TalkDown(); ShowTalk();
        if (talkShown) signed = new TalkEnd();
    }

    /// <summary>On the capture thread.</summary>
    private void Hear(double seconds, double level)
    {
        if (signed is not { } s || s.Hear(seconds, level) is var v && v == TalkEnd.Verdict.Listen) return;
        // One end is enough: the sound goes on until the microphone is closed.
        if (Interlocked.CompareExchange(ref signed, null, s) != s) return;
        ui.BeginInvoke(() => _ = TalkUp(v == TalkEnd.Verdict.Done), DispatcherPriority.Input);
    }

    // ---- the hand mouse ----

    private HandRing? ring; private HandHalo? halo; private HandCorner? corner; private HandMouse? hand; private HandPractice? practice;

    /// <summary>On or off. It never starts by itself, so the camera is only on when the owner turned it on.</summary>
    private void ToggleHand()
    {
        if (hand is not null) { StopHand(); return; }
        hand = new HandMouse(Settings);
        hand.Called += () => ui.BeginInvoke(TalkBySign, DispatcherPriority.Input);
        ring = new HandRing(hand); halo = new HandHalo(hand); ShowCorner();
        hand.Failed += why => ui.BeginInvoke(() => { StopHand(); tray?.Note("Hand mouse", why); });
        // One note for each time the camera goes, not for every try.
        var told = false; hand.Waiting += why => ui.BeginInvoke(() => { if (why is not null && !told) tray?.Note("Hand mouse", why + " It goes on by itself when the camera is back."); told = why is not null; });
        tray?.SetHand(true);
    }

    /// <summary>The small view of the hand. Not over the practice window, which has its own.</summary>
    private void ShowCorner()
    {
        var on = hand is not null && Settings.HandView && practice is null;
        if (on) corner ??= new HandCorner(hand!); else { corner?.Close(); corner = null; }
    }

    public void SetHandView(bool on) { Settings.HandView = on; Settings.Save(); ShowCorner(); }

    // Old recordings go even when nobody uses the hand mouse any more.
    private Timer? tidy;

    /// <summary>The owner turned the recorder on or off. It counts at once.</summary>
    public void SetHandRecord(bool on)
    {
        Settings.HandRecord = on; Settings.Save();
        if (hand is not null) hand.Recording = on;
        practice?.Record(on);
    }

    public void OpenHandRecordings()
    {
        try { System.IO.Directory.CreateDirectory(HandMouse.Recordings); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{HandMouse.Recordings}\"") { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) { Log("hand recordings", e); }
    }

    /// <summary>Deletes every recording, also the one being made: it starts anew. Says how it went, for the button.</summary>
    public string ClearHandRecordings()
    {
        var on = Settings.HandRecord; if (hand is not null) hand.Recording = false; practice?.Record(false);
        var gone = HandRecord.Clean(HandMouse.Recordings, DateTime.UtcNow, 0);
        if (hand is not null) hand.Recording = on; practice?.Record(on);
        return gone == 0 ? "Nothing to delete" : "Deleted";
    }

    private void StopHand()
    {
        practice?.Close();
        if (hand is not null) { Settings.HandGains = hand.Learned; Settings.Save(); }
        ring?.Close(); ring = null; halo?.Close(); halo = null; corner?.Close(); corner = null;
        hand?.Dispose(); hand = null;
        tray?.SetHand(false);
    }

    private void PracticeHand()
    {
        if (practice is not null) { practice.Activate(); return; }
        practice = new HandPractice(hand, Settings);
        practice.Closed += (_, _) => { practice = null; ShowCorner(); }; ShowCorner();
        practice.Show(); practice.Activate();
    }

    public void RemoveTray()
    {
        try { tray?.Dispose(); tray = null; } catch (Exception) { }
    }

    public void Dispose()
    {
        try { StopHand(); } catch (Exception e) { Log("hand mouse", e); }
        tidy?.Dispose();
        SpeechSetup.Cancel();
        Updater?.Dispose();
        Screen.RestoreAppAccessibility();
        try { Engine?.Shutdown(); } catch (Exception e) { Log("shutdown", e); }
        hooks?.Dispose();
        asks?.Dispose();
        speech?.Dispose();
        if (messages is not null)
        {
            UnregisterHotKey(messages.Handle, TypeHotkey);
            WTSUnRegisterSessionNotification(messages.Handle);
            messages.Dispose();
        }
        RemoveTray();
        Usage.Finish();
    }
}
