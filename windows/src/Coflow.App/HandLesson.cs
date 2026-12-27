using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Coflow.Core;

namespace Coflow.App;

/// <summary>
/// About two minutes in which the owner shows how their hand pinches everywhere it goes in real use: a pinch measures
/// differently to the side, further away or with the hand turned. A box moves through the camera's view, the hand follows and
/// pinches there. The cue says what was asked, so every example is certain. Keeps only the 21 points of the hand, in Coflow's
/// folder on this PC. The pointer moves but cannot click.
/// </summary>
internal sealed class HandLesson
{
    /// <summary>Where the palm goes, as parts of the camera's view. Size: 1 asks for a nearer hand, -1 for one further away.</summary>
    internal readonly record struct Place(string Kind, double X, double Y, int Size, int Times);

    private enum Phase { Go, Ready, Cue, Rest, Free }

    private const double Wide = 1040, High = 585, Box = 150;
    private readonly Canvas field, view = new() { Width = Wide, Height = High, Background = new SolidColorBrush(Color.FromRgb(32, 32, 36)), ClipToBounds = true }, lines = new();
    private readonly HandMouse mouse; private readonly Action<bool, int> done;
    private readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(25) };
    private readonly Rectangle box = new() { Width = Box, Height = Box, RadiusX = 18, RadiusY = 18, StrokeThickness = 7 };
    private readonly TextBlock say = new() { FontSize = 32, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextAlignment = TextAlignment.Center, Width = 1100, TextWrapping = TextWrapping.Wrap },
        small = new() { FontSize = 17, Foreground = Brushes.LightGray, TextAlignment = TextAlignment.Center, Width = 1100 };
    private readonly List<Place> places = Plan(new Random());
    private readonly object door = new(); private readonly List<string> rows = new();
    private int at, times, cues, skipped; private double left, gone, last, seenAt = double.NegativeInfinity, usual; private Phase phase;
    private PointD palm; private double size;
    private volatile string label = "move"; private volatile int cue = -1;

    /// <summary>Twelve places over the part of the view that hands really use, then near, far, and holding. Mixed, so no two neighbours follow a pattern.</summary>
    internal static List<Place> Plan(Random r)
    {
        var all = new List<Place>();
        foreach (var y in new[] { 0.36, 0.53, 0.70 }) foreach (var x in new[] { 0.26, 0.42, 0.58, 0.74 }) all.Add(new("tap", x, y, 0, 2));
        var mixed = all.OrderBy(_ => r.Next()).ToList();
        // The first place is the easy one, in the middle.
        mixed.Insert(0, new("tap", 0.5, 0.5, 0, 2));
        mixed.AddRange([new("tap", 0.4, 0.5, 1, 2), new("tap", 0.6, 0.55, 1, 2), new("tap", 0.4, 0.5, -1, 2), new("tap", 0.62, 0.5, -1, 2)]);
        mixed.Add(new("free", 0.5, 0.5, 0, 1));
        foreach (var (x, y) in new[] { (0.5, 0.5), (0.3, 0.45), (0.7, 0.45), (0.45, 0.68) }) mixed.Add(new("hold", x, y, 0, 2));
        return mixed;
    }

    public HandLesson(Canvas field, HandMouse mouse, Action<bool, int> done)
    {
        (this.field, this.mouse, this.done) = (field, mouse, done);
        view.Children.Add(box); view.Children.Add(lines);
        timer.Tick += (_, _) => Tick();
    }

    public void Start()
    {
        mouse.Clicks = false;
        double x = (field.ActualWidth - Wide) / 2;
        foreach (var e in new UIElement[] { view, say, small }) field.Children.Add(e);
        Canvas.SetLeft(view, x); Canvas.SetTop(view, 190);
        Canvas.SetLeft(say, (field.ActualWidth - 1100) / 2); Canvas.SetTop(say, 40);
        Canvas.SetLeft(small, (field.ActualWidth - 1100) / 2); Canvas.SetTop(small, 140);
        last = HandCamera.Now; mouse.Seen += Look; Begin(); timer.Start();
    }

    private void Begin()
    {
        var p = places[at]; times = 0; gone = 0; label = "move"; cue = -1;
        phase = Phase.Go; left = 0.3;
        box.Visibility = p.Kind == "free" ? Visibility.Collapsed : Visibility.Visible;
        box.Stroke = Brushes.SteelBlue;
        Canvas.SetLeft(box, p.X * Wide - Box / 2); Canvas.SetTop(box, p.Y * High - Box / 2);
        if (p.Kind == "free") { phase = Phase.Free; left = 14; label = "free"; cue = cues++; }
        Say();
    }

    private void Say()
    {
        var p = places[at]; var what = p.Kind == "hold" ? "pinch and hold until it turns grey" : "pinch once";
        say.Text = p.Kind == "free" ? "Do not pinch now. Move around, relax your fingers, make a fist, scroll"
            : phase == Phase.Go ? p.Size > 0 ? "Bring your hand closer to the camera, into the box" : p.Size < 0 ? "Move your hand further away, into the box" : "Bring your hand into the box"
            : phase == Phase.Cue ? (p.Kind == "hold" ? "Pinch and hold" : "Pinch") : $"When the box turns orange, {what}";
    }

    private bool Inside()
    {
        var p = places[at];
        if (Math.Abs(palm.X - p.X) * Wide > Box * 0.6 || Math.Abs(palm.Y - p.Y) * High > Box * 0.6) return false;
        return p.Size == 0 || usual == 0 || (p.Size > 0 ? size > 1.2 * usual : size < 0.85 * usual);
    }

    private void Tick()
    {
        var now = HandCamera.Now; var dt = Math.Min(0.1, now - last); last = now;
        var there = now - seenAt < 0.4;
        small.Text = there ? $"{Math.Min(at + 1, places.Count)} of {places.Count}. Move as you do when you really use it. Escape goes back." : "Show your hand to the camera to go on";
        if (!there && phase != Phase.Cue) return;
        left -= dt;
        switch (phase)
        {
            case Phase.Go:
                gone += dt;
                // A place this hand cannot reach comfortably is a place it never clicks from.
                if (gone > 7) { skipped++; Next(); break; }
                if (!Inside()) { left = 0.3; break; }
                if (left > 0) break;
                // The first places tell how big this hand usually is in the picture.
                if (places[at].Size == 0) usual = usual == 0 ? size : usual + 0.3 * (size - usual);
                phase = Phase.Ready; left = 0.5 + 0.7 * Random.Shared.NextDouble(); Say();
                break;
            case Phase.Ready when left <= 0:
                phase = Phase.Cue; left = places[at].Kind == "hold" ? 1.6 : 1.15; cue = cues++; label = places[at].Kind; box.Stroke = Brushes.Orange; Say();
                break;
            case Phase.Cue when left <= 0:
                phase = Phase.Rest; left = 0.55; label = "rest"; box.Stroke = Brushes.DimGray; Say();
                break;
            case Phase.Rest when left <= 0:
                if (++times < places[at].Times) { phase = Phase.Ready; left = 0.3 + 0.6 * Random.Shared.NextDouble(); label = "move"; box.Stroke = Brushes.SteelBlue; Say(); }
                else Next();
                break;
            case Phase.Free when left <= 0: Next(); break;
        }
    }

    private void Next()
    {
        if (++at < places.Count) Begin(); else End(true);
    }

    private void Look(HandView v)
    {
        if (v.Points is not { } p || v.World is not { } w) return;
        var line = string.Create(CultureInfo.InvariantCulture, $"{v.Time:0.0000},{label},{cue},{(v.Armed ? 1 : 0)},{v.Sure:0.000},") + string.Join(",", p.Select(q => string.Create(CultureInfo.InvariantCulture, $"{q.X:0.00},{q.Y:0.00}")))
            + "," + string.Join(",", w.Select(x => x.ToString("0.00000", CultureInfo.InvariantCulture)));
        lock (door) rows.Add(line);
        field.Dispatcher.BeginInvoke(() =>
        {
            seenAt = HandCamera.Now;
            palm = new((p[0].X + p[5].X + p[9].X + p[13].X + p[17].X) / 5 / v.Width, (p[0].Y + p[5].Y + p[9].Y + p[13].Y + p[17].Y) / 5 / v.Height);
            size = Math.Sqrt(Math.Pow(p[0].X - p[9].X, 2) + Math.Pow(p[0].Y - p[9].Y, 2));
            lines.Children.Clear();
            foreach (var f in new[] { new[] { 0, 1, 2, 3, 4 }, [0, 5, 6, 7, 8], [5, 9, 10, 11, 12], [9, 13, 14, 15, 16], [13, 17, 18, 19, 20], [0, 17] })
                lines.Children.Add(new Polyline { Stroke = Brushes.LightGreen, StrokeThickness = 4, Points = new PointCollection(f.Select(i => new Point(p[i].X / v.Width * Wide, p[i].Y / v.Height * High))) });
            // The palm has to be in the box, so show which point that is.
            var dot = new Ellipse { Width = 16, Height = 16, Fill = Brushes.White };
            Canvas.SetLeft(dot, palm.X * Wide - 8); Canvas.SetTop(dot, palm.Y * High - 8); lines.Children.Add(dot);
        });
    }

    /// <summary>Finished, or closed halfway: what was shown so far is kept either way.</summary>
    public void End(bool whole)
    {
        if (!timer.IsEnabled) return;
        timer.Stop(); mouse.Seen -= Look; mouse.Clicks = true;
        foreach (var e in new UIElement[] { view, say, small }) field.Children.Remove(e);
        int n;
        lock (door)
        {
            n = rows.Count;
            try
            {
                var folder = System.IO.Path.Combine(Settings.LocalFolder, "hand"); Directory.CreateDirectory(folder);
                if (n > 0) File.WriteAllLines(System.IO.Path.Combine(folder, $"places-{DateTime.Now:yyyyMMdd-HHmmss}{(whole ? "" : "-part")}.csv"), rows);
            }
            catch (Exception e) { Native.Log("hand lesson", e); whole = false; }
        }
        done(whole && skipped <= places.Count / 3, n);
    }
}
