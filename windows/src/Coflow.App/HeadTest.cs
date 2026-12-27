using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Coflow.Core;
using Forms = System.Windows.Forms;

namespace Coflow.App;

/// <summary>
/// About a minute: a dot appears here and there on every monitor and the owner looks at it. Measures how near the head alone
/// could bring the pointer. Nothing is clicked or moved. Keeps five points of the face per picture, on this PC, and no pictures.
/// </summary>
internal sealed class HeadTest
{
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    private const int Dots = 36; private const double Show = 1.55, Settle = 0.75;
    private readonly List<Window> dark = new(); private readonly Window dot, card; private readonly TextBlock say = new() { FontSize = 26, Foreground = Brushes.White, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 820, LineHeight = 38 };
    private readonly Button start = new() { Content = "Start", FontSize = 20, Padding = new(30, 12, 30, 12), Margin = new(0, 26, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(20) };
    private readonly CancellationTokenSource stop = new(); private readonly object door = new(); private readonly List<string> rows = new();
    private readonly List<(double[] F, PointD At, int Screen)> seen = new(); private readonly List<double[]> now = new();
    private readonly List<(PointD At, int Screen)> plan = new(); private int at = -1; private double began, seenAt = double.NegativeInfinity; private PointD goal; private volatile bool measuring;
    private readonly Forms.Screen[] screens = Forms.Screen.AllScreens;
    public event Action? Closed;
    /// <summary>The test worked: what to save.</summary>
    public event Action<double[][]>? Learned;

    public HeadTest()
    {
        foreach (var s in screens)
        {
            var w = Plain(new SolidColorBrush(Color.FromRgb(22, 22, 25))); w.SourceInitialized += (_, _) => Place(w, s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height);
            w.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); }; dark.Add(w);
        }
        // An ordinary window until the owner starts. Only then do the monitors go dark.
        card = new Window { Title = "Head test", Width = 900, Height = 430, WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = new SolidColorBrush(Color.FromRgb(22, 22, 25)), Content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { say, start } } };
        card.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); }; card.Closed += (_, _) => Close();
        say.Text = $"Look at each dot as if you were about to click it.\n\nSit as you normally do, and turn your head the way you normally do. There are {Dots} dots on {(screens.Length > 1 ? "all your monitors" : "your screen")}, about a minute. Your hands can rest. Escape stops.";
        start.Click += (_, _) => { card.Hide(); foreach (var w in dark) w.Show(); dark[0].Activate(); at = -1; began = HandCamera.Now; timer.Start(); Next(); };
        dot = Plain(Brushes.Transparent); dot.AllowsTransparency = true; dot.Width = dot.Height = 64; dot.IsHitTestVisible = false; dot.ShowActivated = false;
        dot.Content = new Grid { Children = { new Ellipse { Fill = Brushes.Orange, Width = 44, Height = 44 }, new Ellipse { Fill = Brushes.White, Width = 9, Height = 9 } } };
        timer.Tick += (_, _) => Tick();
        var r = new Random(5);
        // Every monitor in a three by three grid, twice, never exactly on the grid, in no order.
        for (var round = 0; plan.Count < Dots; round++)
            foreach (var (gx, gy, i) in (from i in Enumerable.Range(0, screens.Length) from gx in Enumerable.Range(0, 3) from gy in Enumerable.Range(0, 3) select (gx, gy, i)).OrderBy(_ => r.Next()))
            { var b = screens[i].Bounds; plan.Add((new(b.X + b.Width * (0.08 + 0.84 * (gx + 0.15 + 0.7 * r.NextDouble()) / 3), b.Y + b.Height * (0.08 + 0.84 * (gy + 0.15 + 0.7 * r.NextDouble()) / 3)), i)); }
        plan.RemoveRange(Dots, plan.Count - Dots);
        card.Show(); card.Activate(); new Thread(Watch) { IsBackground = true, Name = "Head camera" }.Start();
    }

    private static Window Plain(Brush back) => new() { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, Background = back, Left = -5000, Top = -5000, Width = 200, Height = 200, Title = "Head test" };
    private static void Place(Window w, int x, int y, int width, int height) => SetWindowPos(new WindowInteropHelper(w).EnsureHandle(), -1, x, y, width, height, width == 0 ? 0x1u | 0x10 : 0x10u);

    private void Next()
    {
        measuring = false;
        if (at >= 0) lock (door)
            {
                // The middle value of each measurement: one odd picture changes nothing.
                if (now.Count >= 5) seen.Add((Enumerable.Range(0, HeadFit.Count).Select(i => now.Select(f => f[i]).Order().ElementAt(now.Count / 2)).ToArray(), plan[at].At, plan[at].Screen));
                now.Clear();
            }
        if (++at >= plan.Count) { Finish(); return; }
        goal = plan[at].At; began = HandCamera.Now; if (!dot.IsVisible) dot.Show();
        var half = 32 * VisualTreeHelper.GetDpi(dot).DpiScaleX; Place(dot, (int)(goal.X - half), (int)(goal.Y - half), 0, 0);
    }

    private void Tick()
    {
        var t = HandCamera.Now;
        // Nobody in view: wait, a dot nobody looked at would teach something false.
        if (t - seenAt > 0.6) { began = Math.Max(began, t - Settle); return; }
        measuring = t - began > Settle; if (t - began > Show) Next();
    }

    private async void Watch()
    {
        try
        {
            using var model = new HeadModel(); await using var camera = new HandCamera(); await camera.Open(); var ms = new List<double>();
            while (!stop.IsCancellationRequested)
            {
                if (camera.Next(300) is not { } p) continue;
                var t0 = HandCamera.Now; var f = model.Find(p); ms.Add((HandCamera.Now - t0) * 1000);
                if (f is null || HeadFit.Features(f, p.Width, p.Height) is not { } x) continue;
                seenAt = HandCamera.Now;
                lock (door)
                {
                    if (at < 0 || at >= plan.Count) continue;
                    if (measuring) now.Add(x);
                    rows.Add(string.Create(CultureInfo.InvariantCulture, $"{p.Time:0.0000},{at},{(measuring ? 1 : 0)},{plan[at].Screen},{goal.X:0},{goal.Y:0},{model.Sure:0.00},") + string.Join(",", f.Select(q => string.Create(CultureInfo.InvariantCulture, $"{q.X:0.00},{q.Y:0.00}"))));
                }
            }
            if (ms.Count > 0) AppLog.Info("head", $"{ms.Count} pictures, {ms.Order().ElementAt(ms.Count / 2):0.0} ms each");
        }
        catch (Exception e) { Native.Log("head test", e); _ = say.Dispatcher.BeginInvoke(() => { say.Text = e is DiveError ? e.Message : "The camera or the face model did not start."; Uncover(); timer.Stop(); }); }
    }

    private void Finish()
    {
        timer.Stop(); Uncover(); start.Visibility = Visibility.Collapsed; Save();
        var dots = seen.Select(s => (s.F, s.At)).ToList(); var miss = HeadFit.Misses(dots);
        if (dots.Count < Dots * 2 / 3 || miss.Any(m => double.IsNaN(m.X))) { say.Text = "The camera lost your face too often. Try again with light on your face, and without a hand in front of it. Escape closes."; return; }
        var far = miss.Select(m => Math.Sqrt(m.X * m.X + m.Y * m.Y)).Order().ToList();
        var right = seen.Zip(miss).Count(z => Forms.Screen.AllScreens.ToList().FindIndex(s => s.Bounds.Contains((int)(z.First.At.X + z.Second.X), (int)Math.Clamp(z.First.At.Y + z.Second.Y, 1, 1000))) is var k && k == z.First.Screen);
        Learned?.Invoke(seen.Select(s => new[] { s.F, [s.At.X, s.At.Y] }.SelectMany(v => v).ToArray()).ToArray());
        say.Text = $"Done. Thank you.\n\nYour head alone comes within {far[far.Count / 2]:0} px of a dot, typically, and within {far[(int)(far.Count * 0.85)]:0} px most of the time.\nThe right monitor: {100.0 * right / seen.Count:0}%.\n\nEscape closes.";
    }

    private void Uncover() { dot.Hide(); foreach (var w in dark) w.Hide(); card.Show(); card.Activate(); }

    private void Save()
    {
        try { lock (door) { if (rows.Count == 0) return; var folder = System.IO.Path.Combine(Settings.LocalFolder, "hand"); Directory.CreateDirectory(folder); File.WriteAllLines(System.IO.Path.Combine(folder, $"head-{DateTime.Now:yyyyMMdd-HHmmss}.csv"), rows); rows.Clear(); } }
        catch (Exception e) { Native.Log("head test", e); }
    }

    public void Close()
    {
        if (stop.IsCancellationRequested) return;
        stop.Cancel(); timer.Stop(); Save(); dot.Close(); foreach (var w in dark) w.Close(); card.Close(); Closed?.Invoke();
    }
}
