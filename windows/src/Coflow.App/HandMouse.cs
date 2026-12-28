using System.Runtime.InteropServices;
using Coflow.Core;
using static Coflow.App.Native;

namespace Coflow.App;

/// <summary>What the hand mouse sees right now, for the owner's eyes and for the practice numbers.</summary>
internal readonly record struct HandView(PointD[]? Points, double Width, double Height, bool Armed, bool Holding, double Time, double LateMs, double Reach, PointD Pointer, double Sure, float[]? World, bool Learning = false);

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
    public HandMouse(Settings s) : this(s.HandSpeed, s.DeskCamera is null ? s.HandGains : s.DeskGains)
    {
        Sounds = s.HandSound; SoundStyle = s.HandSoundStyle;
        deskCamera = s.DeskCamera; pointer.OnDesk = deskCamera is not null; mirrored = s.DeskMirrored; if (deskCamera is not null) { pointer.Speed = Math.Clamp(s.DeskSpeed, 0.4, 3); pointer.Fingers = s.DeskFingers; }
    }

    /// <summary>
    /// Whether the desk camera's picture is a mirror. Learned once, from the first hand that lies still, taken for a right one;
    /// after that it never changes by itself, so either hand can be used.
    /// </summary>
    public bool? Mirrored { get { lock (door) return mirrored; } set { lock (door) mirrored = value; } }
    private bool? mirrored;
    /// <summary>The hand that has the pointer is the right one. Null: not sure.</summary>
    public bool? RightHand { get; private set; }
    private string? deskCamera;
    /// <summary>The hand lies on the desk under a camera of its own.</summary>
    public bool OnDesk => deskCamera is not null;
    /// <summary>The fingertips steer, not the palm.</summary>
    public bool Fingers { get => pointer.Fingers; set { lock (door) { Do(pointer.Yield(HandCamera.Now, 0.1)); pointer.Fingers = value; } } }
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
    public static void Owner() => live?.Yield(0.8);

    /// <summary>The real mouse moved. A nudge of the desk is not a hand on the mouse.</summary>
    public static void OwnerMoved(int x, int y)
    {
        // Measured from where the pointer is now, not from where the real mouse left it: the hand has moved it since, and then the
        // smallest shake of the desk looked like a leap across the screen. In five minutes of real use that took the pointer away 13 times.
        if (live is not { } h || !GetCursorPos(out var p)) return;
        if (h.nudge.Moved(HandCamera.Now, x - p.X, y - p.Y)) h.Yield(0.8);
    }

    private void Yield(double seconds)
    {
        // Never on the hook thread itself: input sent there comes back into the hook.
        ThreadPool.UnsafeQueueUserWorkItem(_ => { lock (door) { Do(pointer.Yield(HandCamera.Now, seconds)); steering = false; } }, null);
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
                    await using var camera = new HandCamera(deskCamera ?? HandOther.Camera);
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
        double hand = HandCamera.Now, picture = HandCamera.Now; var n = 0; var turn = -1; var ways = new List<double>(); var thumbs = new List<double>(); PointD wrist = default; double moved = 0, asked = 0; PointD? second = null; var sides = new List<double>();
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
            if (deskCamera is not null) p = p.Value with { Above = true, Turn = Math.Max(0, turn), Flip = turn >= 0 && Mirrored == true };
            var points = model.Find(p.Value);
            if (deskCamera is not null && points is { } lies)
            {
                // However the phone lies: the fingers of a hand at rest point away from its owner. A hand that is still coming in says nothing.
                double size = Math.Max(1, Math.Sqrt(Math.Pow(lies[9].X - lies[0].X, 2) + Math.Pow(lies[9].Y - lies[0].Y, 2))), far = Math.Sqrt(Math.Pow(lies[0].X - wrist.X, 2) + Math.Pow(lies[0].Y - wrist.Y, 2)) / size;
                if (turn < 0) wrist = lies[0];
                if (far > 0.06) { ways.Clear(); thumbs.Clear(); }
                ways.Add(Math.Atan2(lies[9].X - lies[0].X, lies[0].Y - lies[9].Y) * 180 / Math.PI); thumbs.Add(CameraPicture.ThumbSide(lies));
                // Averaged as directions, since 179 and -179 are neighbours.
                double Way() => Math.Atan2(ways.Average(a => Math.Sin(a * Math.PI / 180)), ways.Average(a => Math.Cos(a * Math.PI / 180))) * 180 / Math.PI;
                if (turn < 0 && ways.Count >= 20)
                {
                    var thumb = thumbs.Order().ElementAt(thumbs.Count / 2); Mirrored ??= thumb > 0;
                    // A right arm comes from the right, so its resting hand points a little to the left. A left one the other way.
                    var right = thumb > 0 == Mirrored; turn = CameraPicture.TurnFor(Way() + (right != Mirrored ? 20 : -20));
                    AppLog.Info("hand", $"desk camera turned by {turn * 90} degrees, {(Mirrored == true ? "mirrored" : "not mirrored")}, {(right ? "right" : "left")} hand (fingers {Way():0}, thumb {thumb:0.00})"); model.Forget(); ways.Clear(); thumbs.Clear(); continue;
                }
                // The phone was moved, or the first look was wrong: a hand that lies sideways for two seconds is asked again.
                if (turn >= 0 && ways.Count >= 60) { if (Math.Abs(Way()) > 70 && !down) { turn = -1; model.Forget(); } ways.Clear(); thumbs.Clear(); }
            }
            if (deskCamera is not null && turn < 0)
            {
                Seen?.Invoke(new(points, p.Value.Width, p.Value.Height, false, false, p.Value.Time, 0, 0, Cursor, model.Sure, null, true)); continue;
            }
            if (points is { } mine)
            {
                double size = Math.Max(1, Math.Sqrt(Math.Pow(mine[9].X - mine[0].X, 2) + Math.Pow(mine[9].Y - mine[0].Y, 2))), far = Math.Sqrt(Math.Pow(mine[0].X - wrist.X, 2) + Math.Pow(mine[0].Y - wrist.Y, 2)) / size;
                wrist = mine[0]; if (far > 0.03) moved = now;
                // Which hand it is, and whether it became the other one. In a picture that is right way round, a right hand under a
                // camera has its thumb on the left; the laptop's camera shows the palm, like a mirror, and there it is the same.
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
            bool armed, holding;
            lock (door)
            {
                var was = steering;
                // While the pointer still glides, where it is going is the truth, unless something else took it.
                var real = Cursor;
                var at = was && Math.Abs(real.X - sent.X) + Math.Abs(real.Y - sent.Y) <= 3 ? glide.At(double.MaxValue) : real;
                if (HandOther.Touch is { } touch) pointer.LeftTouch = touch;
                // At the edge of the picture the model guesses the fingertips it cannot see, and guessed ones like to touch.
                pointer.Cut = points is { } tips && new[] { tips[4], tips[8] }.Any(q => q.X < 0.01 * p.Value.Width || q.X > 0.99 * p.Value.Width || q.Y < 0.01 * p.Value.Height || q.Y > 0.99 * p.Value.Height);
                var acts = pointer.Step(new HandFrame(p.Value.Time, points), at);
                if (pointer.Armed && !was || at == real) { glide.Reset(real); sent = real; }
                Do(acts);
                steering = armed = pointer.Armed; holding = pointer.Holding;
                var filling = pointer.Hold;
                if (sounds && filling > 0 && Hold == 0) sound.Hold(Side(at));
                else if (filling == 0 && Hold > 0) sound.HoldOff();
                Hold = filling;
            }
            Seen?.Invoke(new(points, p.Value.Width, p.Value.Height, armed, holding, p.Value.Time, (HandCamera.Now - p.Value.Time) * 1000, model.Reach, Cursor, model.Sure, points is null ? null : model.World));
        }
    }

    private void Release()
    {
        lock (door)
        {
            steering = false;
            if (down) { Send(MOUSEEVENTF_LEFTUP, sent); down = false; }
        }
    }

    public void Dispose()
    {
        if (live == this) live = null;
        stop.Cancel();
        Release();
        sound.Dispose(); targets.Dispose();
    }
}
