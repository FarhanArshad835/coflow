using Coflow.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace Coflow.App;

/// <summary>
/// The buttons right around the pointer, read while the pointer slows down, so a click that just misses one can land on it.
/// Asking an app can take long, so that happens on a thread of its own and a click never waits: no answer means no help.
/// </summary>
internal sealed class HandTargets : IDisposable
{
    private sealed record Found(PointD At, IReadOnlyList<RectD> Rects);
    private static readonly HashSet<ControlType> Clickable = [ControlType.Button, ControlType.CheckBox, ControlType.RadioButton, ControlType.Hyperlink, ControlType.MenuItem,
        ControlType.TabItem, ControlType.ListItem, ControlType.TreeItem, ControlType.SplitButton, ControlType.ComboBox];
    // A click beside these must stay beside them: helping someone close or delete something is no help.
    private static readonly string[] Never = ["close", "delete", "remove", "discard", "uninstall", "log out", "sign out", "shut down", "empty", "pay", "buy", "send"];

    private readonly CancellationTokenSource stop = new();
    private readonly Func<PointD?> where; private readonly double reach;
    private volatile Found? found;

    /// <summary>Where: the pointer while the hand has it, else null.</summary>
    public HandTargets(Func<PointD?> where, double reach)
    {
        (this.where, this.reach) = (where, reach);
        new Thread(Watch) { IsBackground = true, Name = "Hand targets", Priority = ThreadPriority.BelowNormal }.Start();
    }

    public static bool Risky(string? name) => name is { Length: > 0 } && Never.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase));

    public PointD? Help(PointD at)
    {
        // An answer about another place helps nobody.
        if (found is not { } f || Math.Abs(f.At.X - at.X) + Math.Abs(f.At.Y - at.Y) > 10) return null;
        return ClickHelp.Choose(at, f.Rects, reach);
    }

    private void Watch()
    {
        try
        {
            using var automation = new UIA3Automation { ConnectionTimeout = TimeSpan.FromMilliseconds(300), TransactionTimeout = TimeSpan.FromMilliseconds(300) };
            PointD last = new(-1, -1);
            while (!stop.Token.WaitHandle.WaitOne(50))
            {
                if (where() is not { } at) { found = null; continue; }
                var moved = Math.Abs(at.X - last.X) + Math.Abs(at.Y - last.Y); last = at;
                if (moved > 12 || found is { } f && Math.Abs(f.At.X - at.X) + Math.Abs(f.At.Y - at.Y) <= 3) continue;
                try { found = new(at, Around(automation, at)); }
                catch (Exception) { found = null; stop.Token.WaitHandle.WaitOne(300); }
            }
        }
        catch (Exception e) { Native.Log("hand targets", e); }
    }

    private IReadOnlyList<RectD> Around(UIA3Automation automation, PointD at)
    {
        var rects = new List<RectD>();
        // Already on something: the click is right as it is. In a text field every place means something.
        if (Of(automation, at, out var text) is { } here) return [here];
        if (text) return [];
        for (var i = 0; i < 8 && !stop.IsCancellationRequested; i++)
        {
            var a = i * Math.PI / 4;
            if (Of(automation, new(at.X + Math.Cos(a) * reach, at.Y + Math.Sin(a) * reach), out _) is { } r && !rects.Contains(r)) rects.Add(r);
        }
        return rects;
    }

    private static RectD? Of(UIA3Automation automation, PointD p, out bool text)
    {
        text = false;
        var e = automation.FromPoint(new System.Drawing.Point((int)Math.Round(p.X), (int)Math.Round(p.Y)));
        for (var up = 0; up < 3 && e is not null; up++)
        {
            var kind = e.Properties.ControlType.ValueOrDefault;
            if (kind == ControlType.Edit) { text = true; return null; }
            if (Clickable.Contains(kind))
            {
                var b = e.Properties.BoundingRectangle.ValueOrDefault;
                if (b.Width is < 4 or > 700 || b.Height is < 4 or > 200 || !e.Properties.IsEnabled.ValueOrDefault || Risky(e.Properties.Name.ValueOrDefault)) return null;
                return new(b.X, b.Y, b.Width, b.Height);
            }
            e = e.Parent;
        }
        return null;
    }

    public void Dispose() => stop.Cancel();
}
