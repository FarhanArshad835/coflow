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
    private sealed record Found(PointD At, IReadOnlyList<RectD> Rects, HandPlace Place);
    // Plain content. Only a browser says for these whether a click does something, so only there their silence means anything.
    private static readonly HashSet<ControlType> Still = [ControlType.Text, ControlType.Group, ControlType.Document, ControlType.Image];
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

    /// <summary>The button that a click here would land on, helped or not. Never waits.</summary>
    public RectD? Rect(PointD at)
    {
        if (found is not { } f || Math.Abs(f.At.X - at.X) + Math.Abs(f.At.Y - at.Y) > 10) return null;
        foreach (var r in f.Rects) if (r.Contains(at)) return r;
        if (ClickHelp.Choose(at, f.Rects, reach) is { } to) foreach (var r in f.Rects) if (r.Contains(to)) return r;
        return null;
    }

    /// <summary>What the pointer rests on, as far as it was read by now. Never waits: no fresh answer is Unknown.</summary>
    public HandPlace Place(PointD at) => found is { } f && Math.Abs(f.At.X - at.X) + Math.Abs(f.At.Y - at.Y) <= 10 ? f.Place : HandPlace.Unknown;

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
                try { var rects = Around(automation, at, out var place); found = new(at, rects, place); }
                catch (Exception) { found = null; stop.Token.WaitHandle.WaitOne(300); }
            }
        }
        catch (Exception e) { Native.Log("hand targets", e); }
    }

    internal IReadOnlyList<RectD> Around(UIA3Automation automation, PointD at, out HandPlace place)
    {
        var rects = new List<RectD>(); place = HandPlace.Target;
        // Already on something: the click is right as it is. In a text field every place means something.
        if (Of(automation, at, out var text) is { } here) return [here];
        if (text) return [];
        var empty = Empty(automation, at);
        for (var i = 0; i < 8 && !stop.IsCancellationRequested; i++)
        {
            var a = i * Math.PI / 4;
            if (Of(automation, new(at.X + Math.Cos(a) * reach, at.Y + Math.Sin(a) * reach), out _) is { } r && !rects.Contains(r)) rects.Add(r);
        }
        // Right beside a button counts as the button, since the click will be moved onto it.
        place = ClickHelp.Choose(at, rects, reach) is not null ? HandPlace.Target : empty && rects.Count == 0 ? HandPlace.Nothing : HandPlace.Unknown;
        return rects;
    }

    /// <summary>The app itself says that a click does nothing here. A picture, a canvas or an app that says nothing at all is not empty: nobody knows.</summary>
    private static bool Empty(UIA3Automation automation, PointD p)
    {
        var e = automation.FromPoint(new System.Drawing.Point((int)Math.Round(p.X), (int)Math.Round(p.Y)));
        for (var up = 0; up < 5 && e is not null; up++)
        {
            var kind = e.Properties.ControlType.ValueOrDefault;
            if (!Still.Contains(kind) || e.Properties.FrameworkId.ValueOrDefault != "Chrome" || kind == ControlType.Image) return false;
            if (kind == ControlType.Document) return up > 0;
            if (e.Patterns.LegacyIAccessible.PatternOrDefault is not { } old || !string.IsNullOrEmpty(old.DefaultAction.ValueOrDefault) || e.Patterns.Invoke.IsSupported || e.Properties.IsKeyboardFocusable.ValueOrDefault) return false;
            e = e.Parent;
        }
        return true;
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
