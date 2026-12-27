using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Coflow.Core;
using static Coflow.App.Native;

namespace Coflow.App;

/// <summary>
/// A soft frame around the button that a pinch would click right now. It answers before the pinch: nobody has to aim longer than needed,
/// since a click just beside a button lands on it too. It is there at once and leaves a little slower, so it never flickers. Mouse and
/// keys go straight through it.
/// </summary>
internal sealed class HandHalo : Window
{
    private const double Room = 9, Out = 0.14;
    private readonly HandMouse mouse; private readonly Face face = new(); private RectD? shown; private double alpha, last; private bool visible;
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);

    public HandHalo(HandMouse mouse)
    {
        this.mouse = mouse;
        Title = "Coflow frame"; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false; Topmost = true; ResizeMode = ResizeMode.NoResize;
        Width = Height = 40; Left = Top = -4000; IsHitTestVisible = false; Focusable = false; Content = face;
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
        var now = HandCamera.Now; var dt = Math.Clamp(now - last, 0, 0.1); last = now; var to = mouse.Over;
        if (to is { } r)
        {
            // From one button to the next it jumps: sliding there would look like something is moving.
            if (shown is not { } s || s != r)
            {
                shown = r; var room = (int)Math.Round(Room * VisualTreeHelper.GetDpi(this).DiscreteScale());
                SetWindowPos(new WindowInteropHelper(this).Handle, -1, (int)Math.Round(r.X) - room, (int)Math.Round(r.Y) - room, (int)Math.Round(r.Width) + 2 * room, (int)Math.Round(r.Height) + 2 * room, 0x10);
            }
            alpha = 1;
        }
        else if (alpha > 0) { alpha = Math.Max(0, alpha - dt / Out); if (alpha == 0) shown = null; }
        if (!visible && alpha == 0) return;
        visible = alpha > 0; var (kind, time) = mouse.Happened; face.Set(alpha, kind == HandActKind.Pressed && now - time < 0.25 || mouse.Hold > 0);
    }

    private sealed class Face : FrameworkElement
    {
        private double alpha; private bool pressed;
        public void Set(double a, bool p) { if (a == alpha && p == pressed) return; (alpha, pressed) = (a, p); InvalidateVisual(); }
        protected override void OnRender(DrawingContext d)
        {
            if (alpha <= 0 || ActualWidth < 12 || ActualHeight < 12) return;
            // Tightens onto the button while the fingers are together.
            var inset = pressed ? 7.0 : 4.0; var box = new Rect(inset, inset, ActualWidth - 2 * inset, ActualHeight - 2 * inset); var round = Math.Min(10, Math.Min(box.Width, box.Height) / 2);
            Pen Line(Color c, double a, double w) => new(new SolidColorBrush(Color.FromArgb((byte)(255 * Math.Clamp(a * alpha, 0, 1)), c.R, c.G, c.B)), w);
            d.DrawRoundedRectangle(null, Line(Colors.Black, 0.35, 5), box, round, round);
            d.DrawRoundedRectangle(null, Line(Color.FromRgb(120, 200, 255), pressed ? 1 : 0.9, pressed ? 3.5 : 2.5), box, round, round);
        }
    }
}
