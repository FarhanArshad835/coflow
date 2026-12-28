using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using static Coflow.App.Native;

namespace Coflow.App;

/// <summary>
/// While a request works in a window behind the owner's, an orange frame goes around that window with a badge at its top:
/// "Coflow is working here" and Take over. The owner's clicks and keys in the window never stop the request; only Take over
/// does. Both stay just above that window in the order of windows, so they never cover the owner's other windows, and both
/// are left out of screenshots, so the AI and recordings never see them. The frame lets every click through.
/// </summary>
internal sealed class WorkFrame
{
    private readonly Engine engine;
    private readonly Edge edge = new();
    private readonly Badge badge = new();
    /// <summary>For the checks: what the badge says.</summary>
    internal string BadgeText => badge.Text;
    private readonly DispatcherTimer timer;
    private nint shownFor;

    public WorkFrame(Engine engine)
    {
        this.engine = engine;
        badge.TakeOver += () => { Hide(); engine.TakeOver(); };
        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        timer.Tick += (_, _) => Follow();
    }

    /// <summary>Called when the engine changes: starts following a window, or hides.</summary>
    public void Update()
    {
        // What the request does shows here, by the window it works in, not on the pill.
        badge.Say(engine.Question is null ? engine.Status : "");
        Follow();
        if (engine.WorkWindow != 0 && !timer.IsEnabled) timer.Start();
    }

    private void Follow()
    {
        var work = engine.WorkWindow;
        if (work == 0 || !IsWindowVisible(work) || IsIconic(work) || Cloaked(work))
        {
            Hide();
            if (work == 0) timer.Stop();
            return;
        }
        var r = Shown(work);
        if (r.Right - r.Left < 40 || r.Bottom - r.Top < 40) { Hide(); return; }
        edge.Place(work, r);
        badge.Place(edge.Handle, r);
        shownFor = work;
    }

    private void Hide()
    {
        if (shownFor == 0) return;
        shownFor = 0;
        edge.Hide(); badge.Hide();
    }

    /// <summary>Puts <paramref name="me"/> right above <paramref name="below"/> in the order of windows, at a place in physical pixels.</summary>
    internal static void Above(nint me, nint below, int x, int y, int width, int height, bool size)
    {
        var flags = SWP_NOACTIVATE | (size ? 0 : SWP_NOSIZE);
        var prev = GetWindow(below, GW_HWNDPREV);
        if (prev == me) flags |= SWP_NOZORDER;
        var me0 = Rect(me);
        if ((flags & SWP_NOZORDER) != 0 && me0.Left == x && me0.Top == y && (!size || (me0.Right - me0.Left == width && me0.Bottom - me0.Top == height))) return;
        SetWindowPos(me, prev == 0 ? HWND_TOP : prev, x, y, width, height, flags);
    }

    /// <summary>A window that never takes focus and never shows in Alt+Tab or the taskbar, and that screenshots leave out.</summary>
    private static void Quiet(Window w, bool clickThrough)
    {
        var hwnd = new WindowInteropHelper(w).EnsureHandle();
        var ex = ((long)GetWindowLongPtr(hwnd, GWL_EXSTYLE) | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) & ~(long)WS_EX_TOPMOST;
        if (clickThrough) ex |= WS_EX_TRANSPARENT;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)ex);
        Look.Protect(w);
    }

    private static Window Plain() => new()
    {
        WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = false,
        ShowInTaskbar = false, ShowActivated = false, ResizeMode = ResizeMode.NoResize, Left = -32000, Top = -32000, Width = 10, Height = 10, Title = "Coflow",
    };

    /// <summary>The orange line around the window. Every click goes through it.</summary>
    private sealed class Edge
    {
        private readonly Window w = Plain();
        public nint Handle { get; }

        public Edge()
        {
            w.SizeToContent = SizeToContent.Manual;
            w.Content = new Border { BorderBrush = Look.Accent, BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, IsHitTestVisible = false };
            Handle = new WindowInteropHelper(w).EnsureHandle();
            Quiet(w, clickThrough: true);
        }

        public void Place(nint work, RECT r)
        {
            Above(Handle, work, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, size: true);
            if (!w.IsVisible) { w.Show(); Above(Handle, work, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, size: true); }
        }

        public void Hide() => w.Hide();
    }

    /// <summary>The badge at the top centre of the window, with Take over.</summary>
    private sealed class Badge
    {
        private readonly Window w = Plain();
        private readonly nint handle;
        public event Action? TakeOver;
        private readonly TextBlock status = new() { Foreground = Brushes.White, FontSize = 13, Opacity = 0.85, MaxWidth = 380, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        public string Text => "Coflow is working here" + (status.Text.Length > 0 ? " " + status.Text : "");

        /// <summary>What the request does now, after the badge's own words.</summary>
        public void Say(string text)
        {
            text = text.Replace('\n', ' ').Trim();
            status.Text = text.Length > 0 ? "· " + text : "";
            status.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        public Badge()
        {
            w.SizeToContent = SizeToContent.WidthAndHeight;
            w.FontFamily = Look.Font;
            if (Look.Styles() is { } s) w.Resources.MergedDictionaries.Add(s);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = "Coflow is working here", Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(status);
            var take = new Button { Content = "Take over", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(12, 0, 0, 0), Focusable = false, FontSize = 12 };
            System.Windows.Automation.AutomationProperties.SetName(take, "Take over from Coflow");
            take.Click += (_, _) => TakeOver?.Invoke();
            row.Children.Add(take);
            w.Content = new Border { Background = Look.Accent, CornerRadius = new CornerRadius(0, 0, 10, 10), Padding = new Thickness(16, 6, 8, 7), Child = row };
            handle = new WindowInteropHelper(w).EnsureHandle();
            Quiet(w, clickThrough: false);
        }

        public void Place(nint edge, RECT r)
        {
            if (!w.IsVisible) w.Show();
            var me = Rect(handle);
            var width = me.Right - me.Left;
            Above(handle, edge, r.Left + (r.Right - r.Left - width) / 2, r.Top, 0, 0, size: false);
        }

        public void Hide() => w.Hide();
    }
}
