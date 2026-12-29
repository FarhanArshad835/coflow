using System.IO;
using System.Runtime.InteropServices;
using Coflow.Core;
using static Coflow.App.Native;

namespace Coflow.App;

/// <summary>What the hand mouse sees right now, for the owner's eyes and for the practice numbers.</summary>
internal readonly record struct HandView(PointD[]? Points, double Width, double Height, bool Armed, bool Holding, double Time, double LateMs, double Reach, PointD Pointer, double Sure, float[]? World);

/// <summary>
/// The owner's hand as their mouse. Off until they turn it on. Its events carry their own mark, so the hooks count a hand's
/// click as the owner's: it stops a running request like a real click. The button always comes up again.
/// </summary>
internal sealed class HandMouse : IDisposable
{
    public static readonly nint Tag = (nint)0x05D1_7E01;
    private static volatile HandMouse? live;

    private readonly CancellationTokenSource stop = new();
    private readonly object door = new();
    private readonly HandGlide glide = new();
    private readonly HandPointer pointer;
    private readonly RectD desk;
    private PointD sent; private bool down, steering; private double downAt;
    private readonly MouseNudge nudge = new();

    /// <summary>On a worker thread, for every camera picture.</summary>
    public event Action<HandView>? Seen;
    /// <summary>The owner made the call sign: they want Coflow. On a worker thread.</summary>
    public event Action? Called;
    /// <summary>It stopped by itself, and why.</summary>
    public event Action<string>? Failed;
    /// <summary>There are no pictures, and why: once for every try. It goes on trying. Null: they came back.</summary>
    public event Action<string?>? Waiting;

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);

    /// <summary>A soft tick for every click.</summary>
    public bool Sounds { get => sounds; set { sounds = value; if (value) ThreadPool.UnsafeQueueUserWorkItem(_ => sound.Open(), null); } }
    private volatile bool sounds; private readonly HandSound sound = new();
    /// <summary>Lets the owner hear the tick, for instance after turning it on.</summary>
    public async Task Sample()
    {
        sound.Pinch(); await Task.Delay(650); sound.Pinch(); await Task.Delay(240); sound.Hold(); await Task.Delay(460); sound.Menu();
    }
    public string SoundStyle { get => sound.Style; set => sound.Style = value; }
    private double Side(PointD p) => (p.X - desk.X) / Math.Max(1, desk.Width) * 2 - 1;

    /// <summary>For the ring around the pointer: the still pinch filling up (0 to 1), and the last thing that happened.</summary>
    public double Hold { get; private set; }
    public (HandActKind Kind, double Time) Happened { get; private set; } = (HandActKind.Move, 0);

    /// <summary>False: the pointer moves, but nothing gets clicked or scrolled.</summary>
    public volatile bool Clicks = true;
    /// <summary>The practice window holds the talk key: a click now would be a click with that key. The sign still counts.</summary>
    public volatile bool Talking;

    /// <summary>How far the pointer goes for a movement: 1 is normal.</summary>
    public double Speed { get => pointer.Speed; set { lock (door) pointer.Speed = Math.Clamp(value, 0.4, 3); } }

    /// <summary>What the owner's reaches taught, to save and put back.</summary>
    public double[] Learned { get { lock (door) return pointer.Gains.Factors.ToArray(); } }
    public int Reaches => pointer.Gains.Reaches;
    public void Forget() { lock (door) pointer.Gains.Reset(); }

    private readonly HandTargets targets;
    /// <summary>Buttons Windows does not know about, such as the practice dots. Asked first.</summary>
    public Func<PointD, PointD?>? Near { get; set; }
    /// <summary>The same, as the place to light up.</summary>
    public Func<PointD, RectD?>? NearRect { get; set; }
    /// <summary>The button a pinch would click right now, on the screen, or null. Shown before the pinch, so nobody has to aim longer than needed.</summary>
    public RectD? Over => steering && Clicks && !Talking && !(down && pointer.Holding) && Cursor is var c ? NearRect?.Invoke(c) ?? targets.Rect(c) : null;
    /// <summary>
    /// What a click at this place would mean. Near only answers when a click needs help, so it says nothing in the middle of a target;
    /// asked instead of the frame it made the pointer jump off targets it was exactly on.
    /// </summary>
    internal HandPlace Under(PointD at) => !Clicks ? HandPlace.Unknown : NearRect?.Invoke(at) is not null || Near?.Invoke(at) is not null ? HandPlace.Target : targets.Place(at);
    private double Reach => 14 * Math.Max(1, GetDpiForSystem() / 96.0);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();

    /// <summary>With everything the owner chose and taught.</summary>
    public HandMouse(Settings s) : this(s.HandSpeed, s.HandGains)
    {
        Sounds = s.HandSound; SoundStyle = s.HandSoundStyle; Recording = s.HandRecord;
    }

    // ---- the recorder: only when the owner turned it on ----

    private volatile HandRecord? record;
    public static string Recordings => Path.Combine(Settings.LocalFolder, "hand", "recordings");
    /// <summary>Keeps the points of the hand and what the hand mouse did, for a week, on this PC.</summary>
    public bool Recording
    {
        get => record is not null;
        set
        {
            if (value == Recording) return;
            if (!value) { var old = record; record = null; old?.Dispose(); return; }
            record = new HandRecord(Recordings, About, e => Log("hand recorder", e));
        }
    }
    private string About() => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"version={typeof(HandMouse).Assembly.GetName().Version} at={DateTime.Now:yyyy-MM-ddTHH:mm:ss.fff} clock={HandCamera.Now:0.0000} speed={Speed:0.000} touch={pointer.LeftTouch:0.0000} desk={desk.X:0},{desk.Y:0},{desk.Width:0},{desk.Height:0} gains=") + string.Join(',', Learned.Select(g => g.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>The hand that has the pointer is the right one. Null: not sure.</summary>
    public bool? RightHand { get; private set; }
    public HandMouse(double speed, IReadOnlyList<double>? learned = null)
    {
        desk = new(GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN), GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));
        pointer = new HandPointer(desk) { Speed = Math.Clamp(speed, 0.4, 3) };
        pointer.Gains.Load(learned);
        targets = new HandTargets(() => steering && !down ? Cursor : null, Reach);
        pointer.Help = at => !Clicks ? null : Near?.Invoke(at) ?? targets.Help(at);
        pointer.Place = Under;
        live = this;
        new Thread(Watch) { IsBackground = true, Name = "Hand camera", Priority = ThreadPriority.AboveNormal }.Start();
        new Thread(Glide) { IsBackground = true, Name = "Hand pointer", Priority = ThreadPriority.AboveNormal }.Start();
    }

    // ---- the owner's real mouse and keys, from the hook thread ----

    /// <summary>A real key, click or wheel turn: the hand gives way.</summary>
    public static void Owner() => live?.Yield(0.8, false);

    /// <summary>The real mouse moved. A nudge of the desk is not a hand on the mouse.</summary>
    public static void OwnerMoved(int x, int y)
    {
        // Measured from where the pointer is now, not from where the real mouse left it: the hand has moved it since, and then the
        // smallest shake of the desk looked like a leap across the screen. In five minutes of real use that took the pointer away 13 times.
        if (live is not { } h || !GetCursorPos(out var p)) return;
        if (h.nudge.Moved(HandCamera.Now, x - p.X, y - p.Y)) h.Yield(0.8, true);
    }

    private void Yield(double seconds, bool moved)
    {
        // Never on the hook thread itself: input sent there comes back into the hook.
        ThreadPool.UnsafeQueueUserWorkItem(_ => { lock (door) { if (steering) record?.Owner(HandCamera.Now, moved); Do(pointer.Yield(HandCamera.Now, seconds)); steering = false; } }, null);
    }

    // ---- the pointer ----

    private static PointD Cursor => GetCursorPos(out var p) ? new(p.X, p.Y) : new(0, 0);

    private void Send(uint flags, PointD at, int data = 0)
    {
        double w = Math.Max(1, desk.Width - 1), h = Math.Max(1, desk.Height - 1);
        var one = new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT
        {
            dx = (int)Math.Round((at.X - desk.X) * 65535 / w), dy = (int)Math.Round((at.Y - desk.Y) * 65535 / h), mouseData = data, dwExtraInfo = Tag,
            dwFlags = flags | MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK,
        } } };
        SendInput(1, [one], Marshal.SizeOf<INPUT>());
        sent = at;
    }

    /// <summary>Under the door. A click first puts the pointer exactly where it belongs.</summary>
    internal void Do(IReadOnlyList<HandAct> acts)
    {
        foreach (var a in acts)
        {
            if (a.Kind == HandActKind.Move) { glide.Aim(a.At, HandCamera.Now); continue; }
            record?.Act(HandCamera.Now, a, Under(a.At), Clicks && !Talking);
            if (a.Kind == HandActKind.Call)
            {
                Happened = (HandActKind.RightClick, HandCamera.Now); if (sounds) sound.Menu(Side(a.At));
                // Never from here: whoever answers may send keys, and keys come back to this door.
                if (Clicks) ThreadPool.UnsafeQueueUserWorkItem(_ => { try { Called?.Invoke(); } catch (Exception e) { Log("call sign", e); } }, null);
                continue;
            }
            // Heard the moment the pinch is seen, before the click itself, so the ear is never late.
            if (a.Kind == HandActKind.Pressed) { if (sounds) sound.Pinch(Side(a.At)); Happened = (a.Kind, HandCamera.Now); continue; }
            // A button that is down still comes up.
            if (a.Kind != HandActKind.Wheel) Happened = (a.Kind, HandCamera.Now);
            if (a.Kind == HandActKind.RightClick && sounds) sound.Menu(Side(a.At));
            if ((!Clicks || Talking) && !(a.Kind == HandActKind.LeftUp && down)) { glide.Aim(a.At, HandCamera.Now); continue; }
            glide.Reset(a.At);
            switch (a.Kind)
            {
                case HandActKind.LeftDown: Send(MOUSEEVENTF_LEFTDOWN, a.At); down = true; downAt = HandCamera.Now; if (sounds && pointer.Holding) sound.Lift(Side(a.At)); break;
                case HandActKind.LeftUp: Send(MOUSEEVENTF_LEFTUP, a.At); down = false; if (sounds && HandCamera.Now - downAt > 0.1) sound.Drop(Side(a.At)); break;
                case HandActKind.RightClick: Send(MOUSEEVENTF_RIGHTDOWN, a.At); Send(MOUSEEVENTF_RIGHTUP, a.At); break;
                case HandActKind.Wheel: Send(MOUSEEVENTF_WHEEL, a.At, a.Wheel); break;
            }
        }
    }

    private void Glide()
    {
        while (!stop.IsCancellationRequested)
        {
            if (!steering) { stop.Token.WaitHandle.WaitOne(30); continue; }
            timeBeginPeriod(1);
            try
            {
                while (steering && !stop.IsCancellationRequested)
                {
                    lock (door)
                    {
                        var to = glide.At(HandCamera.Now);
                        if (steering && (Math.Abs(to.X - sent.X) >= 0.5 || Math.Abs(to.Y - sent.Y) >= 0.5)) Send(0, to);
                    }
                    Thread.Sleep(4);
                }
            }
            finally { timeEndPeriod(1); }
        }
    }

    // ---- the camera ----

    private readonly AutoResetEvent again = new(false); private int ended; private volatile bool waiting, came;

    /// <summary>The owner wants the camera now: the next try does not wait, and after a failure it starts anew.</summary>
    public void Again()
    {
        if (stop.IsCancellationRequested) return;
        if (Interlocked.Exchange(ref ended, 0) == 1) new Thread(Watch) { IsBackground = true, Name = "Hand camera", Priority = ThreadPriority.AboveNormal }.Start();
        else if (waiting) again.Set();
    }

    /// <summary>Until the next try. Often at first, then seldom, so a closed laptop is left in peace; at once when its owner is back.</summary>
    private void Rest(int tries)
    {
        var until = HandCamera.Now + (tries <= 15 ? 2 : 20); var away = Idle() > 20;
        while (HandCamera.Now < until && WaitHandle.WaitAny([stop.Token.WaitHandle, again], 300) == WaitHandle.WaitTimeout)
        {
            if (Idle() > 20) away = true; else if (away) return;
        }
        stop.Token.ThrowIfCancellationRequested();
    }

    /// <summary>Seconds since the owner last touched a key or the mouse.</summary>
    private static double Idle()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) ? unchecked((uint)Environment.TickCount - info.dwTime) / 1000.0 : 0;
    }

    private async void Watch()
    {
        try
        {
            using var model = new HandModel(); var tries = 0; var worked = false;
            while (true)
            {
                var open = false; came = false;
                try
                {
                    await using var camera = new HandCamera(HandOther.Camera);
                    await camera.Open(); worked = open = true;
                    AppLog.Info("hand", $"camera {camera.Name}");
                    await Task.Factory.StartNew(() => Look(model, camera), stop.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                    return;
                }
                // The lid was closed, the PC slept, or a call took the camera for a while: what worked before is opened again by itself.
                // It never gives up: a night with the lid closed is long, and in the morning the hand should just work.
                catch (Exception e) when (worked && (e is DiveError || !open) && !stop.IsCancellationRequested)
                {
                    Release(); model.Forget(); if (came) tries = 0;
                    var why = e is DiveError ? e.Message : "The camera does not open.";
                    if (++tries == 1) AppLog.Info("hand", "waiting for the camera: " + why + (e is DiveError ? "" : " " + e.Message));
                    waiting = true; Waiting?.Invoke(why);
                    await Task.Run(() => Rest(tries));
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Log("hand mouse", e);
            waiting = true; Interlocked.Exchange(ref ended, 1);
            if (!stop.IsCancellationRequested) Failed?.Invoke(e is DiveError ? e.Message : "The hand mouse stopped. Turn it on again.");
        }
        finally { Release(); }
    }

    private void Look(HandModel model, HandCamera camera)
    {
        Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        double hand = HandCamera.Now, picture = HandCamera.Now; var n = 0; PointD wrist = default; double moved = 0, asked = 0; PointD? second = null; var sides = new List<double>();
        while (!stop.IsCancellationRequested)
        {
            var p = camera.Next(200); var now = HandCamera.Now;
            if (camera.Broke is { } why) throw new DiveError("The camera stopped: " + why);
            if (p is null)
            {
                lock (door) { Do(pointer.Step(new HandFrame(now, null), Cursor)); steering = pointer.Armed; }
                if (now - picture > 5) throw new DiveError("The camera sends no pictures. Another app may be using it.");
                continue;
            }
            picture = now; came = true;
            if (waiting) { waiting = false; AppLog.Info("hand", "the camera is back"); Waiting?.Invoke(null); }
            // Nobody there for a while: look a few times a second, which costs next to nothing.
            if (now - hand > 10 && !model.Following && ++n % 5 != 0) continue;
            var points = model.Find(p.Value);
            if (points is { } mine)
            {
                double size = Math.Max(1, Math.Sqrt(Math.Pow(mine[9].X - mine[0].X, 2) + Math.Pow(mine[9].Y - mine[0].Y, 2))), far = Math.Sqrt(Math.Pow(mine[0].X - wrist.X, 2) + Math.Pow(mine[0].Y - wrist.Y, 2)) / size;
                wrist = mine[0]; if (far > 0.03) moved = now;
                // Which hand it is, and whether it became the other one. A right palm held up to a camera has its thumb on the left in a mirror.
                var thumb = CameraPicture.ThumbSide(mine); if (Math.Abs(thumb) > 0.25) sides.Add(thumb);
                // Asked once for each hand that comes. While it works, the thumb crosses over with every pinch and says nothing.
                if (sides.Count == 9)
                {
                    var right = sides.Order().ElementAt(4) < 0;
                    if (RightHand is null) AppLog.Info("hand", right ? "right hand" : "left hand");
                    RightHand ??= right;
                }
                // The hand that has the pointer rests and the other one moves: that is the one they use now.
                if (!down && now - moved > 0.7 && now - asked > 0.3)
                {
                    asked = now; var there = model.Other(p.Value, mine);
                    if (there is { } h && second is { } b && Math.Sqrt((h.X - b.X) * (h.X - b.X) + (h.Y - b.Y) * (h.Y - b.Y)) > 0.25 * size)
                    {
                        model.Take(); second = null; sides.Clear(); RightHand = null; moved = now; lock (door) { Do(pointer.Yield(now, 0)); steering = false; }
                        AppLog.Info("hand", "the other hand takes over"); continue;
                    }
                    second = there;
                }
                else if (now - moved < 0.3) second = null;
            }
            else if (now - hand > 0.4) { sides.Clear(); RightHand = null; }
            if (points is not null) hand = now;
            bool armed, holding; PointD from;
            lock (door)
            {
                var was = steering;
                // While the pointer still glides, where it is going is the truth, unless something else took it.
                var real = Cursor;
                var at = was && Math.Abs(real.X - sent.X) + Math.Abs(real.Y - sent.Y) <= 3 ? glide.At(double.MaxValue) : real;
                if (HandOther.Touch is { } touch) pointer.LeftTouch = touch;
                // At the edge of the picture the model guesses the fingertips it cannot see, and guessed ones like to touch.
                pointer.Cut = points is { } tips && new[] { tips[4], tips[8] }.Any(q => q.X < 0.01 * p.Value.Width || q.X > 0.99 * p.Value.Width || q.Y < 0.01 * p.Value.Height || q.Y > 0.99 * p.Value.Height);
                from = at; var acts = pointer.Step(new HandFrame(p.Value.Time, points), at);
                if (pointer.Armed && !was || at == real) { glide.Reset(real); sent = real; }
                Do(acts);
                steering = armed = pointer.Armed; holding = pointer.Holding;
                var filling = pointer.Hold;
                if (sounds && filling > 0 && Hold == 0) sound.Hold(Side(at));
                else if (filling == 0 && Hold > 0) sound.HoldOff();
                Hold = filling;
            }
            record?.Picture(new(p.Value.Time, (HandCamera.Now - p.Value.Time) * 1000, from, Under(from), armed, holding, pointer.Cut, p.Value.Width, p.Value.Height, model.Sure, points, points is null ? null : model.World));
            Seen?.Invoke(new(points, p.Value.Width, p.Value.Height, armed, holding, p.Value.Time, (HandCamera.Now - p.Value.Time) * 1000, model.Reach, Cursor, model.Sure, points is null ? null : model.World));
        }
    }

    private void Release()
    {
        lock (door)
        {
            steering = false;
            if (down) { Send(MOUSEEVENTF_LEFTUP, sent); down = false; record?.Act(HandCamera.Now, new(HandActKind.LeftUp, sent), HandPlace.Unknown, true); }
        }
    }

    public void Dispose()
    {
        if (live == this) live = null;
        stop.Cancel();
        Release(); Recording = false;
        sound.Dispose(); targets.Dispose();
    }
}
