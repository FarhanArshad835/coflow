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
/// Two minutes in which the owner shows how their hand pinches, and what is no pinch. The cue says what the hand was asked
/// to do, so every example is certain. Keeps only the 21 points of the hand, in Coflow's folder on this PC. The pointer moves but cannot click.
/// </summary>
internal sealed class HandLesson
{
    internal readonly record struct Step(string Kind, string Text, double Wait, double Show);

    private readonly Canvas field; private readonly HandMouse mouse; private readonly Action<bool, int> done;
    private readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(25) };
    private readonly Ellipse ring = new() { Width = 90, Height = 90, StrokeThickness = 9 };
    private readonly TextBlock say = new() { FontSize = 34, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextAlignment = TextAlignment.Center, Width = 900, TextWrapping = TextWrapping.Wrap },
        small = new() { FontSize = 17, Foreground = Brushes.LightGray, TextAlignment = TextAlignment.Center, Width = 900 };
    private readonly List<Step> steps = Plan(new Random());
    private readonly object door = new(); private readonly List<string> rows = new();
    private int at; private double left, last; private bool showing;
    private volatile string label = "wait"; private volatile int cue; private long seenAt;

    /// <summary>The cues, in an order the hand can follow. Waits differ, so nobody pinches to a beat.</summary>
    internal static List<Step> Plan(Random r)
    {
        var all = new List<Step>();
        void Add(string kind, string text, int n, double show) { for (var i = 0; i < n; i++) all.Add(new(kind, text, (i == 0 ? 2.6 : 0.9) + r.NextDouble() * 0.7, show)); }
        Add("tap", "When the ring turns orange: pinch once, as you would click", 20, 1.1);
        all.Add(new("free", "Now do not pinch. Move around and relax your fingers", 2.2, 14));
        Add("hold", "Pinch and hold while the ring is orange, then let go", 5, 1.5);
        Add("double", "Pinch twice, quickly", 5, 1.4);
        Add("right", "Touch your thumb to your middle finger", 6, 1.1);
        all.Add(new("fist", "Now do not pinch. Make a fist and open it, a few times", 2.4, 8));
        all.Add(new("scroll", "Now do not pinch. Two fingers up, move them up and down", 2.4, 7));
        return all;
    }

    public HandLesson(Canvas field, HandMouse mouse, Action<bool, int> done)
    {
        (this.field, this.mouse, this.done) = (field, mouse, done);
        timer.Tick += (_, _) => Tick();
    }

    public void Start()
    {
        mouse.Clicks = false;
        foreach (var e in new UIElement[] { ring, say, small }) field.Children.Add(e);
        Canvas.SetLeft(say, (field.ActualWidth - 900) / 2); Canvas.SetTop(say, 46);
        Canvas.SetLeft(small, (field.ActualWidth - 900) / 2); Canvas.SetTop(small, 150);
        last = HandCamera.Now; mouse.Seen += Look; Begin(); timer.Start();
    }

    private void Begin()
    {
        showing = false; left = steps[at].Wait; label = "wait"; cue = at;
        say.Text = steps[at].Text; ring.Stroke = Brushes.DimGray;
        // Near the middle: the lesson is about fingers, not about reaching.
        double w = field.ActualWidth, h = field.ActualHeight;
        Canvas.SetLeft(ring, w * (0.35 + 0.3 * Random.Shared.NextDouble()) - 45); Canvas.SetTop(ring, h * (0.4 + 0.25 * Random.Shared.NextDouble()) - 45);
    }

    private void Tick()
    {
        var now = HandCamera.Now; var dt = Math.Min(0.1, now - last); last = now;
        var there = now - BitConverter.Int64BitsToDouble(Interlocked.Read(ref seenAt)) < 0.4;
        small.Text = there ? $"{at + 1} of {steps.Count}. You do not need to aim." : "Show your hand to the camera to go on";
        // No hand, no lesson: a cue nobody could follow would teach something false.
        if (!there && !showing) return;
        left -= dt;
        if (left > 0) return;
        if (!showing) { showing = true; left = steps[at].Show; label = steps[at].Kind; ring.Stroke = steps[at].Kind is "free" or "fist" or "scroll" ? Brushes.SteelBlue : Brushes.Orange; return; }
        if (++at < steps.Count) { Begin(); return; }
        End(true);
    }

    private void Look(HandView v)
    {
        if (v.Points is not { } p || v.World is not { } w) return;
        Interlocked.Exchange(ref seenAt, BitConverter.DoubleToInt64Bits(HandCamera.Now));
        var line = string.Create(CultureInfo.InvariantCulture, $"{v.Time:0.0000},{label},{cue},{(v.Armed ? 1 : 0)},{v.Sure:0.000},") + string.Join(",", p.Select(q => string.Create(CultureInfo.InvariantCulture, $"{q.X:0.00},{q.Y:0.00}")))
            + "," + string.Join(",", w.Select(x => x.ToString("0.00000", CultureInfo.InvariantCulture)));
        lock (door) rows.Add(line);
    }

    /// <summary>Finished, or closed halfway: what was shown so far is kept either way.</summary>
    public void End(bool whole)
    {
        if (!timer.IsEnabled) return;
        timer.Stop(); mouse.Seen -= Look; mouse.Clicks = true;
        foreach (var e in new UIElement[] { ring, say, small }) field.Children.Remove(e);
        int n;
        lock (door)
        {
            n = rows.Count;
            try
            {
                var folder = System.IO.Path.Combine(Settings.LocalFolder, "hand"); Directory.CreateDirectory(folder);
                if (n > 0) File.WriteAllLines(System.IO.Path.Combine(folder, $"lesson-{DateTime.Now:yyyyMMdd-HHmmss}{(whole ? "" : "-part")}.csv"), rows);
            }
            catch (Exception e) { Native.Log("hand lesson", e); whole = false; }
        }
        done(whole, n);
    }
}
