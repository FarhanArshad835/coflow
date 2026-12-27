using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Coflow.Core;
using static Coflow.App.Native;

namespace Coflow.App;

/// <summary>
/// A small ring around the pointer: it closes when the fingers meet, fills while they hold still, and opens when the menu
/// comes. So the eye knows what the hand cannot feel. Mouse and keys go straight through it, and it is gone when nothing happens.
/// </summary>
internal sealed class HandRing : Window
{
    private const double Side = 88;
    private readonly HandMouse mouse; private readonly Face face = new();
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);

    public HandRing(HandMouse mouse)
    {
        this.mouse = mouse;
        Title = "Coflow ring"; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false; Topmost = true;
        Width = Height = Side; Left = Top = -4000; IsHitTestVisible = false; Focusable = false; Content = face;
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            SetWindowLongPtr(h, GWL_EXSTYLE, (nint)((long)GetWindowLongPtr(h, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED | WS_EX_TOPMOST));
        };
        CompositionTarget.Rendering += Draw; Closed += (_, _) => CompositionTarget.Rendering -= Draw;
        Show();
    }

    private void Draw(object? sender, EventArgs e)
    {
        var (kind, time) = mouse.Happened; var age = HandCamera.Now - time;
        if (!face.Set(kind, age, mouse.Hold)) return;
        if (!GetCursorPos(out var p)) return;
        var dpi = VisualTreeHelper.GetDpi(this).DiscreteScale(); var half = (int)(Side * dpi / 2);
        // Position only: no size, no activation, always on top.
        SetWindowPos(new WindowInteropHelper(this).Handle, -1, p.X - half, p.Y - half, 0, 0, 0x1 | 0x10);
    }

    internal sealed class Face : FrameworkElement
    {
        private HandActKind kind; private double age, hold; private bool shown;
        private static readonly Color Light = Color.FromRgb(255, 255, 255), Warm = Color.FromRgb(120, 200, 255);

        /// <summary>False when there is nothing to show and nothing to wipe away.</summary>
        public bool Set(HandActKind kind, double age, double hold)
        {
            var on = hold > 0 || age < Life(kind);
            if (!on && !shown) return false;
            (this.kind, this.age, this.hold, shown) = (kind, age, hold, on); InvalidateVisual(); return true;
        }

        private static double Life(HandActKind k) => k switch { HandActKind.Pressed => 0.28, HandActKind.RightClick => 0.45, HandActKind.LeftDown or HandActKind.LeftUp => 0.22, _ => 0 };

        private static Pen Line(Color c, double alpha, double width) => new(new SolidColorBrush(Color.FromArgb((byte)(255 * Math.Clamp(alpha, 0, 1)), c.R, c.G, c.B)), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

        protected override void OnRender(DrawingContext d)
        {
            if (!shown) return;
            var m = new Point(Side / 2, Side / 2);
            // Dark under light, so it is seen on white pages and on black ones.
            void Circle(double r, Color c, double alpha, double w) { d.DrawEllipse(null, Line(Colors.Black, alpha * 0.35, w + 2), m, r, r); d.DrawEllipse(null, Line(c, alpha, w), m, r, r); }
            if (hold > 0)
            {
                // Tightens as it fills, like a grip.
                var r = 27 - 5 * hold; Circle(r, Light, 0.30, 3);
                var turn = Math.Min(0.9999, hold) * 2 * Math.PI; var arc = new StreamGeometry();
                using (var g = arc.Open()) { g.BeginFigure(new(m.X, m.Y - r), false, false); g.ArcTo(new(m.X + r * Math.Sin(turn), m.Y - r * Math.Cos(turn)), new(r, r), 0, turn > Math.PI, SweepDirection.Clockwise, true, false); }
                d.DrawGeometry(null, Line(Colors.Black, 0.35, 6), arc); d.DrawGeometry(null, Line(Warm, 1, 4), arc);
                return;
            }
            var u = Math.Clamp(age / Life(kind), 0, 1); var ease = 1 - Math.Pow(1 - u, 3);
            if (kind == HandActKind.Pressed) Circle(30 - 12 * ease, Light, 0.9 * (1 - u * u), 3);
            else if (kind == HandActKind.RightClick) { Circle(22 + 18 * ease, Warm, 1 - u, 4 - 2 * u); Circle(22 + 8 * ease, Light, 0.6 * (1 - u), 2); }
            else Circle(18 + 10 * ease, Light, 0.7 * (1 - u), 2.5);
        }
    }
}

internal static class DpiMore { public static double DiscreteScale(this DpiScale s) => s.DpiScaleX <= 0 ? 1 : s.DpiScaleX; }
