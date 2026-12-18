using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using static OsmoDive.App.Native;

namespace OsmoDive.App;

internal static class Program
{
    private const string MutexName = "Local\\OsmoDive.Windows.SingleInstance";
    private const string ShowName = "Local\\OsmoDive.Windows.ShowSettings";

    [STAThread]
    public static int Main()
    {
        using var mutex = new Mutex(true, MutexName, out var first);
        if (!first)
        {
            // OsmoDive runs already. Started again, it opens the settings of the running one.
            try { using var show = EventWaitHandle.OpenExisting(ShowName); show.Set(); }
            catch (Exception e) { Log("second start", e); }
            return 0;
        }
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => Log("ui", e.Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => Log("task", e.Exception);
        var main = new Main(app.Dispatcher);
        app.Startup += (_, _) => main.Start();
        app.Exit += (_, _) => main.Dispose();
        var waiter = new Thread(() =>
        {
            while (signal.WaitOne()) app.Dispatcher.BeginInvoke(main.OpenSettings);
        }) { IsBackground = true, Name = "OsmoDive second start" };
        waiter.Start();
        return app.Run();
    }
}

/// <summary>Wires the parts together on the UI thread.</summary>
internal sealed class Main(Dispatcher ui) : IDisposable
{
    private const int TypeHotkey = 1;
    private readonly Settings settings = Settings.Load();
    private Engine engine = null!;
    private Overlay overlay = null!;
    private AskBox ask = null!;
    private SettingsWindow? window;
    private Tray tray = null!;
    private Hooks hooks = null!;
    private readonly Speech speech = new();
    private HwndSource? messages;
    private CancellationTokenSource? download;
    private bool downloading;

    public void Start()
    {
        engine = new Engine(settings);
        overlay = new Overlay();
        ask = new AskBox();
        tray = new Tray(settings.HotkeyName, OpenAsk, OpenSettings, () => Application.Current.Shutdown());
        overlay.Answered += yes => engine.Reply(yes);
        ask.Sent += text => { engine.StepAside(); engine.Handle(text); };
        engine.Changed += () => { overlay.Show(engine); window?.Refresh(); };
        engine.Halted += () => speech.Stop();

        hooks = new Hooks(ui, settings.Hotkey);
        hooks.Talk += (down, alone) => { if (down) TalkDown(); else _ = TalkUp(alone); };
        hooks.Touched += escape => engine.Touched(escape);
        hooks.Front += hwnd => engine.LastApp = hwnd;
        if (Front.Current() is { } f) engine.LastApp = f.Hwnd;

        // A hidden top-level window gets the typed-box hotkey, the session lock and sleep. Message-only windows miss broadcasts.
        var p = new HwndSourceParameters("OsmoDive messages") { Width = 0, Height = 0, WindowStyle = 0, ExtendedWindowStyle = (int)WS_EX_TOOLWINDOW };
        messages = new HwndSource(p);
        messages.AddHook(OnMessage);
        RegisterHotKey(messages.Handle, TypeHotkey, MOD_CONTROL | MOD_NOREPEAT, 0x20);
        WTSRegisterSessionNotification(messages.Handle, NOTIFY_FOR_THIS_SESSION);

        _ = engine.StartAsync();
    }

    private nint OnMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_HOTKEY when wParam == TypeHotkey: OpenAsk(); handled = true; break;
            // Locked, switched user or asleep: nobody watches the screen, so everything stops.
            case WM_WTSSESSION_CHANGE when (int)wParam is WTS_SESSION_LOCK or WTS_CONSOLE_DISCONNECT or WTS_REMOTE_DISCONNECT:
            case WM_POWERBROADCAST when (int)wParam == PBT_APMSUSPEND:
                engine.Stop();
                break;
        }
        return 0;
    }

    public void OpenAsk()
    {
        if (ask is null) return;
        if (!ask.IsVisible) ask.Open();
    }

    public void OpenSettings()
    {
        // The second-start signal can arrive before Start has built the parts.
        if (engine is null || hooks is null || tray is null) return;
        if (window is null)
        {
            window = new SettingsWindow(settings, engine);
            window.Saved += () => { hooks.SetKey(settings.Hotkey); tray.SetHotkey(settings.HotkeyName); };
            window.Closed += (_, _) => window = null;
        }
        window.Show();
        window.Activate();
    }

    private void TalkDown()
    {
        if (downloading) return;
        if (!ModelStore.Ready(settings.Speech)) { _ = Download(); return; }
        if (!speech.Start()) { engine.Finish("No microphone. Check Windows Settings, Privacy, Microphone, and let desktop apps use it."); return; }
        engine.BeginListening();
    }

    private async Task TalkUp(bool alone)
    {
        if (!speech.Recording) return;
        // Right Ctrl with another key is a shortcut, not talk.
        if (!alone) { speech.Stop(); engine.EndListening(null); return; }
        // Read before any await: a Stop during the mic wait must also drop these words.
        var generation = engine.Generation;
        if (await speech.Finish() is not { } got) { engine.EndListening(null); return; }
        if (engine.Generation != generation) return;
        if (got.Why is not null) { engine.EndListening(got.Why); return; }
        engine.Transcribing();
        try
        {
            var text = await speech.Transcribe(got.Audio, settings.Speech, CancellationToken.None);
            // Stop, the session lock and sleep all go through Engine.Stop: words heard before it must not run after it.
            if (engine.Generation != generation) return;
            if (text.Length == 0) engine.EndListening("I did not catch that. Try again.");
            else engine.Heard(text);
        }
        catch (Exception e)
        {
            Log("transcribe", e);
            if (engine.Generation != generation) return;
            engine.EndListening("Speech to text failed. Try the typed box: Ctrl+Space.");
        }
    }

    /// <summary>First use: fetch the speech model, with progress on the pill.</summary>
    private async Task Download()
    {
        downloading = true;
        download = new CancellationTokenSource();
        var name = settings.Speech;
        var shown = -1;
        var progress = new Progress<double>(v =>
        {
            var pct = (int)(v * 100);
            if (pct == shown) return;
            shown = pct;
            engine.Finish($"Downloading the speech model, {pct}%", true);
        });
        try
        {
            await ModelStore.Download(name, progress, download.Token);
            engine.Finish("Speech is ready. Hold " + settings.HotkeyName + " and speak.");
        }
        catch (OperationCanceledException) { }
        catch (DiveError e) { engine.Finish(e.Message); }
        catch (Exception e)
        {
            Log("download", e);
            engine.Finish("Could not download the speech model. Check the internet connection and try again.");
        }
        finally { downloading = false; window?.Refresh(); }
    }

    public void Dispose()
    {
        download?.Cancel();
        engine?.Shutdown();
        hooks?.Dispose();
        speech.Dispose();
        if (messages is not null)
        {
            UnregisterHotKey(messages.Handle, TypeHotkey);
            WTSUnRegisterSessionNotification(messages.Handle);
            messages.Dispose();
        }
        tray?.Dispose();
    }
}
