using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using static OsmoDive.App.Native;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace OsmoDive.App;

internal static class Look
{
    public static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2));
    public static readonly Brush Soft = new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xA8));
    public static readonly Brush Panel = new SolidColorBrush(Color.FromArgb(0xEE, 0x16, 0x16, 0x18));
    public static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0xE8, 0x8A, 0x3C));

    /// <summary>Every OsmoDive window is left out of screenshots and screen recordings, so the AI and recordings never see it.</summary>
    public static void Protect(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd != 0) SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
    }
}

/// <summary>The pill at the bottom centre: listening, thinking, the current step, the result. It never takes focus or clicks, except Yes and No while it asks.</summary>
internal sealed class Overlay : Window
{
    private readonly TextBlock text = new() { Foreground = Look.Ink, FontSize = 15, TextWrapping = TextWrapping.Wrap, MaxWidth = 560, VerticalAlignment = VerticalAlignment.Center };
    private readonly Ellipse dot = new() { Width = 9, Height = 9, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 0, 0), Visibility = Visibility.Collapsed };
    private nint hwnd;
    private bool clickable;

    public event Action<bool>? Answered;

    public Overlay()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true;
        ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize; SizeToContent = SizeToContent.WidthAndHeight;
        Title = "OsmoDive";
        Button Make(string label, bool yes)
        {
            var b = new Button { Content = label, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(6, 0, 0, 0), Focusable = false };
            b.Click += (_, _) => Answered?.Invoke(yes);
            return b;
        }
        buttons.Children.Add(Make("Yes", true));
        buttons.Children.Add(Make("No", false));
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(dot); row.Children.Add(text); row.Children.Add(buttons);
        Content = new Border { Background = Look.Panel, CornerRadius = new CornerRadius(20), Padding = new Thickness(18, 10, 18, 10), Child = row };
        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            Restyle(false);
            Look.Protect(this);
        };
        SizeChanged += (_, _) => Place();
    }

    /// <summary>Click-through unless it asks a question. Never activates, never shows in Alt+Tab.</summary>
    private void Restyle(bool click)
    {
        clickable = click;
        if (hwnd == 0) return;
        var ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE) | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
        ex = click ? ex & ~WS_EX_TRANSPARENT : ex | WS_EX_TRANSPARENT;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)ex);
    }

    /// <summary>Bottom centre of the screen the front app is on, above the taskbar. Physical pixels, so every monitor scale works.</summary>
    private void Place()
    {
        if (hwnd == 0) return;
        var area = WorkArea(GetForegroundWindow());
        var me = Rect(hwnd);
        int w = me.Right - me.Left, h = me.Bottom - me.Top;
        SetWindowPos(hwnd, HWND_TOPMOST, area.Left + (area.Right - area.Left - w) / 2, area.Bottom - h - 28, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public void Show(Engine e)
    {
        if (!e.Visible) { Hide(); return; }
        text.Text = e.Status;
        dot.Fill = e.Listening ? Brushes.IndianRed : e.Phase == Phase.Idle ? Look.Soft : Look.Accent;
        var asking = e.Question is not null && !e.Listening;
        buttons.Visibility = asking ? Visibility.Visible : Visibility.Collapsed;
        if (asking != clickable) Restyle(asking);
        if (!IsVisible) Show();
        Place();
    }
}

/// <summary>The typed request box (Ctrl+Space or the tray). It hands the request back to the app that was in front.</summary>
internal sealed class AskBox : Window
{
    private readonly TextBox box = new() { FontSize = 16, Padding = new Thickness(8), BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Look.Ink, CaretBrush = Look.Ink };

    public event Action<string>? Sent;

    public AskBox()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true;
        ShowInTaskbar = false; ResizeMode = ResizeMode.NoResize; Width = 620; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen; Title = "Type a request";
        var hint = new TextBlock { Text = "Type a request, then press Enter. Esc closes.", Foreground = Look.Soft, FontSize = 12, Margin = new Thickness(8, 0, 8, 6) };
        var stack = new StackPanel();
        stack.Children.Add(box); stack.Children.Add(hint);
        Content = new Border { Background = Look.Panel, CornerRadius = new CornerRadius(14), Padding = new Thickness(10), Child = stack };
        SourceInitialized += (_, _) => Look.Protect(this);
        Deactivated += (_, _) => Hide();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
            else if (e.Key == Key.Enter && box.Text.Trim().Length > 0)
            {
                var t = box.Text.Trim();
                box.Clear();
                Hide();
                e.Handled = true;
                Sent?.Invoke(t);
            }
        };
    }

    public void Open()
    {
        Show();
        Activate();
        box.Focus();
        Keyboard.Focus(box);
    }
}

/// <summary>Settings: the AI, when to ask, the talk key, the speech model.</summary>
internal sealed class SettingsWindow : Window
{
    private readonly Settings settings;
    private readonly Engine engine;
    private readonly TextBlock claude = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock speechState = new() { Foreground = Brushes.DimGray, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };

    public event Action? Saved;

    public SettingsWindow(Settings settings, Engine engine)
    {
        this.settings = settings; this.engine = engine;
        Title = "OsmoDive settings"; Width = 460; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var s = new StackPanel { Margin = new Thickness(20) };

        s.Children.Add(Head("AI model"));
        s.Children.Add(Pick(new[] { "Claude plan (Claude Code for Windows)" }, 0, _ => { }));
        s.Children.Add(claude);
        var link = new TextBlock { Margin = new Thickness(0, 4, 0, 0) };
        var h = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("How to install Claude Code for Windows"));
        h.Click += (_, _) => Apps.Shell("https://code.claude.com/docs/en/setup");
        link.Inlines.Add(h);
        s.Children.Add(link);
        var check = new Button { Content = "Check again", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 6, 0, 0) };
        check.Click += (_, _) => _ = engine.CheckClaude();
        s.Children.Add(check);

        s.Children.Add(Head("Mode"));
        s.Children.Add(Pick(new[] { "Ask before risky steps", "Never ask" }, settings.Asks ? 0 : 1, i => { settings.Asks = i == 0; Save(); }));
        s.Children.Add(Note("Password fields and dangerous commands are refused in both modes."));

        s.Children.Add(Head("Talk key"));
        s.Children.Add(Pick(new[] { "Hold right Ctrl", "Hold right Alt" }, settings.Hotkey == "rightalt" ? 1 : 0, i => { settings.Hotkey = i == 1 ? "rightalt" : "rightctrl"; Save(); }));
        s.Children.Add(Note("Hold it and speak, let go to send. Ctrl+Space opens the typed box."));

        s.Children.Add(Head("Speech model"));
        s.Children.Add(Pick(new[] { "Fast (base.en)", "More accurate (small.en)" }, settings.Speech == "small.en" ? 1 : 0, i => { settings.Speech = i == 1 ? "small.en" : "base.en"; Save(); }));
        s.Children.Add(speechState);
        s.Children.Add(Note("Speech is turned into text on this PC. Audio never leaves it."));

        Content = s;
        SourceInitialized += (_, _) => Look.Protect(this);
        Refresh();
    }

    private static TextBlock Head(string t) => new() { Text = t, FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 16, 0, 6) };
    private static TextBlock Note(string t) => new() { Text = t, Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };

    private static ComboBox Pick(string[] items, int selected, Action<int> changed)
    {
        var c = new ComboBox { ItemsSource = items, SelectedIndex = selected };
        c.SelectionChanged += (_, _) => changed(c.SelectedIndex);
        return c;
    }

    private void Save() { settings.Save(); Saved?.Invoke(); Refresh(); }

    public void Refresh()
    {
        claude.Text = engine.Claude;
        claude.Foreground = engine.ClaudeReady ? Brushes.SeaGreen : Brushes.DimGray;
        speechState.Text = ModelStore.Ready(settings.Speech) ? "Downloaded." : $"Downloads on first use ({ModelStore.SizeText(settings.Speech)}).";
    }
}

/// <summary>The icon in the notification area.</summary>
internal sealed class Tray : IDisposable
{
    private readonly Forms.NotifyIcon icon;
    private readonly Forms.ToolStripMenuItem hint;

    public Tray(string hotkeyName, Action type, Action settings, Action quit)
    {
        var menu = new Forms.ContextMenuStrip();
        hint = new Forms.ToolStripMenuItem($"Hold {hotkeyName} and speak") { Enabled = false };
        menu.Items.Add(hint);
        menu.Items.Add(new Forms.ToolStripMenuItem("Any click or key press stops it") { Enabled = false });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Type a request", null, (_, _) => type());
        menu.Items.Add("Open settings", null, (_, _) => settings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit OsmoDive", null, (_, _) => quit());
        icon = new Forms.NotifyIcon { Text = "OsmoDive", Icon = Draw(), ContextMenuStrip = menu, Visible = true };
        icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) settings(); };
    }

    public void SetHotkey(string name) => hint.Text = $"Hold {name} and speak";

    /// <summary>A plain ring, drawn here so the app needs no icon file.</summary>
    private static Drawing.Icon Draw()
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);
            using var pen = new Drawing.Pen(Drawing.Color.FromArgb(232, 138, 60), 5);
            g.DrawEllipse(pen, 5, 5, 22, 22);
            using var dot = new Drawing.SolidBrush(Drawing.Color.White);
            g.FillEllipse(dot, 13, 13, 6, 6);
        }
        return Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
    }
}
