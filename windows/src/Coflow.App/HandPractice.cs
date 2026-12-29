using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Coflow.Core;

namespace Coflow.App;

/// <summary>
/// Practice, and an honest score: the same dots with the hand and with the touchpad. Shows the hand as lines, never as a
/// picture. Saves only numbers (times, misses, the 21 points) in Coflow's own folder on this PC.
/// </summary>
internal sealed class HandPractice : Window
{
    private const int Dots = 16;
    private readonly Canvas field = new() { Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Arrow }, ghost = new() { Width = 320, Height = 180, IsHitTestVisible = false };
    private readonly TextBlock title = new() { FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, MaxWidth = 760 },
        help = new() { FontSize = 17, Foreground = Brushes.LightGray, TextWrapping = TextWrapping.Wrap, MaxWidth = 760, Margin = new(0, 10, 0, 14), LineHeight = 27 },
        state = new() { FontSize = 16, Foreground = Brushes.LightGray, Margin = new(0, 6, 0, 0) };
    private readonly StackPanel card, buttons = new() { Orientation = Orientation.Horizontal };
    private readonly Ellipse dot = new() { Fill = Brushes.Orange, Visibility = Visibility.Collapsed };
    private readonly Random random = new(7);
    private readonly HandMouse? mine; private readonly HandMouse mouse;
    private readonly object door = new();
    private readonly List<string> track = new();
    private readonly List<object> results = new();
    private string? way; private int n, missed; private double shown; private PointD middle; private readonly List<(double Size, double Seconds, int Misses)> hits = new();
    private readonly TextBlock corner2 = new() { FontSize = 16, Foreground = Brushes.LightGray, Margin = new(0, 4, 0, 0) }; private volatile bool byHand; private PointD goal; private double goalSize;
    private readonly List<string> events = new();

    private static string Folder => System.IO.Path.Combine(Settings.LocalFolder, "hand");

    public HandPractice(HandMouse? running, Settings settings, bool wait = false)
    {
        // The window before this one still lets go of the camera.
        if (wait) Thread.Sleep(700);
        mouse = running ?? (mine = new HandMouse(settings)); this.settings = settings;
        mouse.Near = Beside; mouse.NearRect = Dot;
        if (mine is not null)
        {
            ring = new HandRing(mouse); halo = new HandHalo(mouse);
            // Practising alone, Coflow itself may run beside: its talk key reaches it. A round is no time for that.
            talk = new HandTalk(on => mine.Talking = on, settings);
            mine.Called += () => { if (way is null && lesson is null) talk.Sign(); };
        }
        Title = "Hand mouse practice"; WindowState = WindowState.Maximized; Background = new SolidColorBrush(Color.FromRgb(24, 24, 27));
        card = new StackPanel { Margin = new(40), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { title, help, buttons, Speeds(), Models() } };
        var corner = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(20), IsHitTestVisible = false, Children = { new Border { BorderBrush = Brushes.DimGray, BorderThickness = new(1), Child = ghost }, state, corner2 } };
        field.Children.Add(dot);
        speedText.Text = Pace();
        back.Click += (_, _) => Back();
        Content = new Grid { Children = { field, card, corner, back } };
        field.MouseLeftButtonDown += Down;
        mouse.Seen += Look;
        mouse.Failed += Gone; mouse.Waiting += Lacks;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Back(); } };
        Closed += (_, _) => { closing = true; mouse.Near = null; mouse.NearRect = null; Keep(); lesson?.End(false); mouse.Seen -= Look; mouse.Failed -= Gone; mouse.Waiting -= Lacks; ring?.Close(); halo?.Close(); talk?.Dispose(); mine?.Dispose(); Save(); };
        Welcome();
    }

    private bool lost;
    private void Gone(string why) => Dispatcher.BeginInvoke(() => Lost("The camera is off", why));
    /// <summary>The camera went, or came back: then the menu is there again.</summary>
    private void Lacks(string? why) => Dispatcher.BeginInvoke(() =>
    {
        if (why is not null) { if (way != "touchpad") Lost("Waiting for the camera", why + "\nIt starts again by itself when the camera is back. You can also press the button."); }
        else if (lost) { lost = false; if (way is null && lesson is null && !closing) Welcome(); }
    });

    private void Lost(string head, string text)
    {
        if (closing) return;
        how.Text = ""; state.Text = "The camera is off"; corner2.Text = "";
        // Tried again and still nothing: only the words change, so a button is never swapped under a click.
        if (lost && way is null && lesson is null) { title.Text = head; help.Text = text; return; }
        way = null; lock (door) goalSize = 0;
        leaving = true; try { lesson?.End(false); } finally { leaving = false; lesson = null; }
        lost = true;
        Say(head, text, ("Start the camera again", () => { help.Text = "Starting the camera..."; mouse.Again(); }), ("Start with my touchpad", () => Begin("touchpad")));
    }

    private void Say(string head, string text, params (string Name, Action Go)[] choices)
    {
        title.Text = head; help.Text = text; buttons.Children.Clear();
        foreach (var (name, go) in choices)
        {
            var b = new Button { Content = name, FontSize = 18, Padding = new(22, 12, 22, 12), Margin = new(0, 0, 14, 0) };
            b.Click += (_, _) => go();
            buttons.Children.Add(b);
        }
        card.Visibility = Visibility.Visible; dot.Visibility = Visibility.Collapsed; back.Visibility = Visibility.Collapsed;
    }

    private readonly Settings settings; private readonly HandTalk? talk;
    private CheckBox? mirror;
    private void Keep() { if (mouse.OnDesk) { settings.DeskSpeed = mouse.Speed; settings.DeskMirrored = mouse.Mirrored; settings.DeskFingers = mouse.Fingers; settings.DeskGains = mouse.Learned; } else { settings.HandSpeed = mouse.Speed; settings.HandGains = mouse.Learned; } settings.HandSound = mouse.Sounds; settings.HandSoundStyle = mouse.SoundStyle; settings.Save(); }

    private RectD? Dot(PointD at)
    {
        lock (door)
        {
            if (way != "hand" || goalSize <= 0) return null;
            var r = goalSize / 2; var box = new RectD(goal.X - r, goal.Y - r, goalSize, goalSize);
            return box.Contains(at) || ClickHelp.Choose(at, [box], 14) is not null ? box : null;
        }
    }

    /// <summary>The dots are drawn, not buttons, so the practice says itself where the one to click is.</summary>
    private PointD? Beside(PointD at)
    {
        lock (door) { if (way != "hand" || goalSize <= 0) return null; var r = goalSize / 2; var box = new RectD(goal.X - r, goal.Y - r, goalSize, goalSize);
            // The frame is square and the dot is round. What the frame promises counts, so a click in its corner goes onto the dot.
            double dx = at.X - goal.X, dy = at.Y - goal.Y, off = Math.Sqrt(dx * dx + dy * dy);
            return off <= r * 0.9 || !box.Contains(at) && ClickHelp.Choose(at, [box], 14) is null ? null : new(goal.X + dx / off * r * 0.6, goal.Y + dy / off * r * 0.6); }
    }
    private readonly TextBlock how = new() { FontSize = 16, Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, Margin = new(16, 0, 0, 0) };
    /// <summary>For comparing: which model finds the fingers, and which camera looks.</summary>
    private StackPanel Models()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 14, 0, 0) };
        var ready = HandOther.Ready(); if (!ready) HandOther.On = false;
        RadioButton Pick(string text, string group, bool on, bool can, Action go) { var b = new RadioButton { Content = text, GroupName = group, IsChecked = on, IsEnabled = can, FontSize = 16, Foreground = can ? Brushes.White : Brushes.DimGray, VerticalContentAlignment = VerticalAlignment.Center, Margin = new(0, 0, 18, 0) }; b.Click += (_, _) => go(); return b; }
        RadioButton its = Pick("FAH (new)", "model", HandOther.On, ready, () => HandOther.On = true), own = Pick("Coflow today", "model", !HandOther.On, true, () => HandOther.On = false);
        // Only for somebody who runs the other model themselves. Everyone else has one, and no choice to wonder about.
        if (ready) { row.Children.Add(new TextBlock { Text = "Finger model (key F):", FontSize = 16, Foreground = Brushes.LightGray, Margin = new(0, 0, 12, 0) }); row.Children.Add(its); row.Children.Add(own); }
        PreviewKeyDown += (_, e) => { if (e.Key == Key.F && HandOther.Ready()) { e.Handled = true; HandOther.On = !HandOther.On; its.IsChecked = HandOther.On; own.IsChecked = !HandOther.On; } };
        row.Children.Add(how); _ = Cameras();
        return row;
        async Task Cameras()
        {
            try
            {
                var names = await HandCamera.Names(); if (mouse.OnDesk || names.Count < 2) return;
                row.Children.Add(new TextBlock { Text = "Camera:", FontSize = 16, Foreground = Brushes.LightGray, Margin = new(24, 0, 12, 0) });
                foreach (var name in names)
                    row.Children.Add(Pick(name, "camera", name == (HandOther.Camera ?? names[0]), true, () => { Keep(); HandOther.Camera = name; Hide(); new HandPractice(null, settings, wait: true).Show(); Close(); }));
            }
            catch (Exception e) { Native.Log("cameras", e); }
        }
    }
    private readonly Queue<double> pace = new();
    private readonly TextBlock speedText = new() { FontSize = 16, Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, Margin = new(4, 0, 0, 0) };
    private string Pace() => $"{mouse.Speed * 100:0}%" + (mouse.Reaches == 0 ? "" : $", fine-tuned from {mouse.Reaches} clicks");

    private readonly CheckBox desk = new() { FontSize = 16, Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Margin = new(20, 0, 0, 0), Visibility = Visibility.Collapsed };

    /// <summary>
    /// Offers to put a camera above the desk: the second one, or the only one, which on a PC without a camera of its own is the owner's phone.
    /// The window opens again with that camera.
    /// </summary>
    private async Task Offer()
    {
        try
        {
            var all = await HandCamera.Names(); var name = settings.DeskCamera ?? all.Skip(1).FirstOrDefault() ?? all.FirstOrDefault(); if (name is null || mine is null) return;
            desk.Content = $"Hand on the desk ({name})"; desk.IsChecked = settings.DeskCamera is not null; desk.Visibility = Visibility.Visible;
            desk.Click += (_, _) => { Keep(); settings.DeskCamera = desk.IsChecked == true ? name : null; settings.Save(); Hide(); var again = new HandPractice(null, settings, wait: true); again.Show(); Close(); };
        }
        catch (Exception e) { Native.Log("desk camera", e); }
    }

    private StackPanel Speeds()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 18, 0, 0) };
        foreach (var (name, by) in new[] { ("Less hand movement", 1.2), ("More precise", 1 / 1.2) })
        {
            var b = new Button { Content = name, FontSize = 16, Padding = new(16, 8, 16, 8), Margin = new(0, 0, 10, 0) };
            b.Click += (_, _) => { mouse.Speed *= by; Keep(); speedText.Text = Pace(); };
            row.Children.Add(b);
        }
        var again = new Button { Content = "Start learning again", FontSize = 16, Padding = new(16, 8, 16, 8), Margin = new(0, 0, 10, 0) };
        again.Click += (_, _) => { mouse.Forget(); mouse.Speed = mouse.OnDesk ? 1.5 : 1; Keep(); speedText.Text = Pace(); };
        row.Children.Add(again);
        row.Children.Add(speedText);
        var tick = new CheckBox { Content = "Click sound", IsChecked = mouse.Sounds, FontSize = 16, Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Margin = new(28, 0, 0, 0) };
        tick.Click += (_, _) => { mouse.Sounds = tick.IsChecked == true; Keep(); if (mouse.Sounds) _ = mouse.Sample(); };
        row.Children.Add(tick);
        row.Children.Add(desk);
        if (mouse.OnDesk)
        {
            var swap = new CheckBox { Content = "Mirrored picture (swaps left and right)", IsChecked = mouse.Mirrored == true, FontSize = 16, Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Margin = new(20, 0, 0, 0) };
            swap.Click += (_, _) => { mouse.Mirrored = settings.DeskMirrored = swap.IsChecked == true; settings.Save(); };
            mirror = swap;
            row.Children.Add(swap);
            var tips = new CheckBox { Content = "Fingers steer (off: the palm)", IsChecked = mouse.Fingers, FontSize = 16, Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Margin = new(20, 0, 0, 0) };
            tips.Click += (_, _) => { mouse.Fingers = tips.IsChecked == true; Keep(); Welcome(); };
            row.Children.Add(tips);
        }
        if (Settings.CheckFolder is null) _ = Offer();
        // Choosing by ear: each button plays a pinch, then a pinch held until the menu opens.
        foreach (var name in HandSynth.Names)
        {
            var b = new RadioButton { Content = name, GroupName = "sound", IsChecked = name == mouse.SoundStyle, FontSize = 16, Foreground = Brushes.LightGray, VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new(16, 0, 0, 0) };
            b.Click += (_, _) => { mouse.SoundStyle = name; Keep(); _ = mouse.Sample(); };
            row.Children.Add(b);
        }
        return row;
    }

    private readonly Button back = new() { Content = "Back to the menu (Esc)", FontSize = 16, Padding = new(16, 8, 16, 8), Margin = new(16), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, Focusable = false };

    /// <summary>Out of a round or a lesson, to the menu with all its settings. From the menu: closes.</summary>
    private void Back()
    {
        if (way is null && lesson is null) { Close(); return; }
        way = null; lock (door) goalSize = 0;
        leaving = true; try { lesson?.End(false); } finally { leaving = false; lesson = null; }
        Welcome();
    }
    private bool leaving;

    private void Welcome() => Say("Hand mouse practice",
        (mouse.OnDesk ? "Lay your hand on the desk under the phone, as on a mouse, fingers away from you. " + (mouse.Fingers ? "Keep your elbow resting. Stretch your fingers to go up, curl them a little to go down, swing your hand to go sideways.\n" : "") + "Either hand works: rest one and move the other to change. A fist lets go, so you can pull your hand back.\n\n" : "Rest your elbow on the desk and show your palm to the camera, 40 to 70 cm away.\n\n") +
        "Open hand: moves the pointer. Hold it still for a moment first.\nA blue frame around a button: pinch now, it will be clicked. No need to aim better.\nTouch thumb and index finger: click, when you let go. Keep them together and move: drag.\nKeep thumb and index finger together and still for 2 seconds: right-click.\nTwo fingers up, others folded: scroll.\nFist: lets go, so you can move your hand back.\nThumb and little finger out, like a phone: Coflow listens. Then just talk. It stops when you are done, or when you make the sign again.\n\n" +
        "Typing or touching the real mouse always takes over. Escape goes back, and from here it closes this window. Try it freely, then start.",
        ("Teach it my pinch (2 minutes)", Teach), ("Start with my hand", () => Begin("hand")), ("Start with my touchpad", () => Begin("touchpad")));

    private HandLesson? lesson;

    private void Teach()
    {
        lost = false; mouse.Again();
        way = null; card.Visibility = Visibility.Collapsed; dot.Visibility = Visibility.Collapsed; back.Visibility = Visibility.Visible;
        lesson = new HandLesson(field, mouse, (whole, n) =>
        {
            lesson = null;
            if (closing || leaving) return;
            Say(whole && n > 1200 ? "Thank you" : "Not enough yet", whole && n > 1200 ? $"{n} moments of your hand are saved on this PC, as points and not as pictures." : "Too many places were skipped, or the camera lost your hand. Try once more, with more light on your hand.",
                ("Teach it again", Teach), ("Start with my hand", () => Begin("hand")), ("Close", Close));
        });
        lesson.Start();
    }

    private bool closing; private readonly HandRing? ring; private readonly HandHalo? halo;

    private void Begin(string with)
    {
        lost = false; if (with == "hand") mouse.Again();
        way = with; n = missed = 0; hits.Clear(); card.Visibility = Visibility.Collapsed; back.Visibility = Visibility.Visible; Place();
    }

    private void Place()
    {
        double size = n % 2 == 0 ? 40 : 24, scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        size /= scale;
        double w = Math.Max(300, field.ActualWidth - 380), h = Math.Max(300, field.ActualHeight - 80); PointD was = middle;
        for (var tries = 0; tries < 50; tries++)
        {
            middle = new(40 + random.NextDouble() * w, 40 + random.NextDouble() * (h - 40));
            if (Math.Abs(middle.X - was.X) + Math.Abs(middle.Y - was.Y) > 250) break;
        }
        dot.Width = dot.Height = size; Canvas.SetLeft(dot, middle.X - size / 2); Canvas.SetTop(dot, middle.Y - size / 2);
        dot.Visibility = Visibility.Visible; shown = HandCamera.Now; missed = 0;
        var on = field.PointToScreen(new Point(middle.X, middle.Y)); lock (door) { goal = new(on.X, on.Y); goalSize = size * scale; }
    }

    private void Down(object sender, MouseButtonEventArgs e)
    {
        if (way is null || dot.Visibility != Visibility.Visible) return;
        // Only clicks made the way that is being scored.
        if (way == "hand" != byHand) return;
        var p = e.GetPosition(field); var at = field.PointToScreen(p);
        lock (door) events.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{way},{HandCamera.Now:0.0000},{at.X:0},{at.Y:0},{goal.X:0},{goal.Y:0},{goalSize:0}"));
        if (Math.Sqrt(Math.Pow(p.X - middle.X, 2) + Math.Pow(p.Y - middle.Y, 2)) > dot.Width / 2) { missed++; return; }
        hits.Add((dot.Width, HandCamera.Now - shown, missed));
        if (++n < Dots) { Place(); return; }
        speedText.Text = Pace(); Keep();
        var times = hits.Select(x => x.Seconds).Order().ToList(); int first = hits.Count(x => x.Misses == 0), wrong = hits.Sum(x => x.Misses);
        results.Add(new { way, speed = mouse.Speed, desk = mouse.OnDesk, fingers = mouse.Fingers, median = times[times.Count / 2], first, wrong, dots = Dots, hits = hits.Select(x => new { x.Size, x.Seconds, x.Misses }).ToArray() });
        way = null; Save();
        Say("Done", $"{first} of {Dots} dots hit on the first click, {wrong} misses, {times[times.Count / 2]:0.0} seconds for a typical dot.",
            ("Again with my hand", () => Begin("hand")), ("Again with my touchpad", () => Begin("touchpad")), ("Menu", Welcome));
    }

    private void Look(HandView v)
    {
        // Points only while a round with the hand runs, to tune the steadiness.
        if (way == "hand" && v.Points is { } q) lock (door) track.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{v.Time:0.0000},{v.LateMs:0.0},{(v.Armed ? 1 : 0)},{(v.Holding ? 1 : 0)},") + string.Join(",", q.Select(p => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{p.X:0.00},{p.Y:0.00}"))) + string.Create(System.Globalization.CultureInfo.InvariantCulture, $",{v.Reach:0.00},{v.Pointer.X:0},{v.Pointer.Y:0},{goal.X:0},{goal.Y:0},{goalSize:0}"));
        byHand = v.Armed || v.Holding;
        double rate; lock (pace) { if (v.Points is null) pace.Clear(); else pace.Enqueue(v.Time); while (pace.Count > 30) pace.Dequeue(); rate = pace.Count < 2 ? 0 : (pace.Count - 1) / Math.Max(0.001, pace.Last() - pace.First()); }
        Dispatcher.BeginInvoke(() =>
        {
            how.Text = v.Points is null ? "" : $"{rate:0} pictures a second, {v.LateMs:0} ms behind"; corner2.Text = !HandOther.Ready() ? how.Text : (HandOther.On ? "FAH (new)" : "Coflow today") + (how.Text == "" ? "" : ", " + how.Text);
            state.Text = v.Learning && v.Points is not null ? "Keep your hand still for a second, fingers away from you" : v.Points is null ? "No hand in view" : v.Holding ? "Holding" : v.Armed ? mouse.RightHand switch { true => "Your right hand has the pointer", false => "Your left hand has the pointer", _ => "Your hand has the pointer" } : "Hand seen: hold it open and still";
            if (mirror is not null && mouse.Mirrored is { } m && mirror.IsChecked != m) mirror.IsChecked = m;
            ghost.Children.Clear();
            if (v.Points is not { } p) return;
            var brush = v.Holding ? Brushes.Orange : v.Armed ? Brushes.LightGreen : Brushes.Gray;
            double k = Math.Min(320 / v.Width, 180 / v.Height);
            foreach (var f in new[] { new[] { 0, 1, 2, 3, 4 }, [0, 5, 6, 7, 8], [5, 9, 10, 11, 12], [9, 13, 14, 15, 16], [13, 17, 18, 19, 20], [0, 17] })
                ghost.Children.Add(new Polyline { Stroke = brush, StrokeThickness = 3, Points = new PointCollection(f.Select(i => new Point(p[i].X * k, p[i].Y * k))) });
        });
    }

    private void Save()
    {
        try
        {
            // An empty round never wipes out a real one.
            lock (door) if (results.Count == 0 && track.Count == 0) return;
            Directory.CreateDirectory(Folder);
            File.WriteAllText(System.IO.Path.Combine(Folder, "practice.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
            lock (door) { File.WriteAllLines(System.IO.Path.Combine(Folder, "points.csv"), track); File.WriteAllLines(System.IO.Path.Combine(Folder, "clicks.csv"), events); }
        }
        catch (Exception e) { Native.Log("hand practice", e); }
    }
}
