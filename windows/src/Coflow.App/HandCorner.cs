using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Coflow.Core;
using static Coflow.App.Native;

namespace Coflow.App;

/// <summary>
/// A small view in the bottom left corner: the camera's picture as an empty frame with the hand in it as lines, and one line that says
/// whether the hand is followed, leaves the picture or is too far away. Quiet while all is well. Mouse and keys go straight through it,
/// and it is left out of screenshots.
/// </summary>
internal sealed class HandCorner : Window
{
    internal const double Wide = 204, High = 150; private const double Gap = 14;
    private readonly HandMouse mouse; private readonly Face face = new(); private readonly HandWatch watch = new(); private readonly DispatcherTimer still = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private Shown? next; private double came; private int waiting; private RECT placed;
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);

    /// <summary>What to draw. Null points: no hand.</summary>
    internal sealed record Shown(PointD[]? Points, double Width, double Height, HandSight Sight, HandSide Side, bool Matters, double Gone, bool Picture = true)
    {
        public string Text => Picture ? HandWatch.Say(Sight, Side) : "No picture from the camera";
    }

    public HandCorner(HandMouse mouse)
    {
        this.mouse = mouse; came = HandCamera.Now;
        Title = "Coflow hand view"; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false; Topmost = true; ResizeMode = ResizeMode.NoResize;
        Width = Wide; Height = High; Left = Top = -4000; IsHitTestVisible = false; Focusable = false; Content = face;
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            SetWindowLongPtr(h, GWL_EXSTYLE, (nint)((long)GetWindowLongPtr(h, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED | WS_EX_TOPMOST));
            Look.Protect(this);
        };
        mouse.Seen += OnSeen; still.Tick += (_, _) => Still(); Closed += (_, _) => { mouse.Seen -= OnSeen; still.Stop(); };
        face.Set(new(null, 16, 9, HandSight.NoHand, HandSide.None, false, 0)); Show(); Place(); still.Start();
    }

    /// <summary>On the camera's thread, for every picture. Draws at most one at a time: a busy screen skips pictures, it never queues them.</summary>
    private void OnSeen(HandView v)
    {
        watch.Step(v.Time, v.Points, v.Width, v.Height, v.Armed || v.Holding);
        Volatile.Write(ref next, new(v.Points, v.Width, v.Height, watch.Sight, watch.Side, watch.Matters, watch.Gone)); Volatile.Write(ref came, HandCamera.Now);
        if (Interlocked.Exchange(ref waiting, 1) == 0) Dispatcher.BeginInvoke(DispatcherPriority.Render, () => { Volatile.Write(ref waiting, 0); if (Volatile.Read(ref next) is { } s) face.Set(s); });
    }

    private void Still()
    {
        Place();
        if (HandCamera.Now - Volatile.Read(ref came) > 2) face.Set(new(null, 16, 9, HandSight.NoHand, HandSide.None, false, 0, false));
    }

    /// <summary>Above the taskbar, also when that or the screen changes.</summary>
    private void Place()
    {
        var work = WorkArea(0); if (work.Left == placed.Left && work.Top == placed.Top && work.Right == placed.Right && work.Bottom == placed.Bottom) return;
        placed = work; var dpi = VisualTreeHelper.GetDpi(this).DiscreteScale(); int gap = (int)(Gap * dpi), high = (int)Math.Ceiling(High * dpi);
        SetWindowPos(new WindowInteropHelper(this).Handle, -1, work.Left + gap, work.Bottom - gap - high, 0, 0, 0x1 | 0x10);
    }

    internal sealed class Face : FrameworkElement
    {
        private static readonly int[][] Bones = [[0, 1, 2, 3, 4], [0, 5, 6, 7, 8], [5, 9, 10, 11, 12], [9, 13, 14, 15, 16], [13, 17, 18, 19, 20], [0, 17]];
        private static readonly Rect Box = new(10, 10, Wide - 20, 104);
        private static readonly Typeface Letters = new(Coflow.App.Look.Font, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        private Shown? now;

        public void Set(Shown s)
        {
            now = s;
            // Quiet when nothing is wrong, quieter when nobody is there.
            Opacity = s.Matters || !s.Picture ? 1 : s.Sight == HandSight.NoHand && s.Gone > 10 ? 0.6 : s.Sight == HandSight.Good ? 0.8 : 0.9;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext d)
        {
            if (now is not { } s) return;
            var good = s.Picture && s.Sight == HandSight.Good; var ink = good ? Look.Good : s.Matters || !s.Picture ? Look.Warn : Look.Soft;
            d.DrawRoundedRectangle(Look.Panel, new Pen(s.Matters ? Look.Warn : Look.Line, s.Matters ? 2 : 1), new Rect(1, 1, Wide - 2, High - 2), 12, 12);
            // The camera's picture, in its own shape.
            var k = Math.Min(Box.Width / s.Width, Box.Height / s.Height); var view = new Rect(Box.X + (Box.Width - s.Width * k) / 2, Box.Y + (Box.Height - s.Height * k) / 2, s.Width * k, s.Height * k);
            d.DrawRoundedRectangle(Look.Card, new Pen(Look.Line, 1), view, 5, 5);
            // A hand that reaches out of the picture is drawn up to its edge.
            d.PushClip(new RectangleGeometry(view, 5, 5));
            if (s.Points is { } p)
            {
                Point At(int i) => new(view.X + p[i].X * k, view.Y + p[i].Y * k);
                var pen = new Pen(ink, 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                foreach (var b in Bones) for (var i = 1; i < b.Length; i++) d.DrawLine(pen, At(b[i - 1]), At(b[i]));
                // The three that click: the thumb with the index finger, or with the middle finger for a right-click.
                foreach (var tip in new[] { 4, 8, 12 }) d.DrawEllipse(Look.Ink, null, At(tip), 2.6, 2.6);
            }
            // The edge it leaves over.
            if (s.Sight is HandSight.Edge or HandSight.NoHand && s.Side != HandSide.None)
            {
                const double T = 5; var bar = s.Side switch { HandSide.Left => new Rect(view.X, view.Y, T, view.Height), HandSide.Right => new Rect(view.Right - T, view.Y, T, view.Height), HandSide.Top => new Rect(view.X, view.Y, view.Width, T), _ => new Rect(view.X, view.Bottom - T, view.Width, T) };
                d.DrawRectangle(ink, null, bar);
            }
            d.Pop();
            var text = new FormattedText(s.Text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Letters, 12.5, ink == Look.Soft ? Look.Ink : ink, VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = Wide - 20, MaxLineCount = 1, TextAlignment = TextAlignment.Center };
            d.DrawText(text, new Point(10, 122));
        }
    }
}
