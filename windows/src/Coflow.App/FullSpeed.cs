using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Coflow.App;

/// <summary>
/// While it lives, the pages of a browser nobody looks at get the processor as the one in front does. Browsers give such
/// pages the lowest priority of Windows, and Windows puts them on its slow cores: the same script then takes up to four
/// times as long, and differently each time, so load times mean nothing. Everything is put back at the end.
/// </summary>
internal sealed class FullSpeed : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct Throttle { public uint Version, Control, State; }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetProcessInformation(nint process, int kind, ref Throttle about, int size);

    private readonly string name; private readonly int browser; private readonly int session; private readonly DateTime since; private readonly Dictionary<int, Process> raised = new(); private readonly Timer timer; private readonly object gate = new(); private bool over;

    public FullSpeed(int browserPid)
    {
        browser = browserPid; using (var p = Process.GetProcessById(browserPid)) { name = p.ProcessName; session = p.SessionId; since = p.StartTime; }
        Look(); timer = new Timer(_ => Look(), null, 60, 60);
    }

    /// <summary>How many processes were raised, new ones of the page among them.</summary>
    public int Count { get { lock (gate) return raised.Count; } }

    private void Look()
    {
        // One look at a time; a late one after the end does nothing.
        if (!Monitor.TryEnter(gate)) return;
        try
        {
            if (over) return;
            foreach (var p in Process.GetProcessesByName(name))
            {
                var keep = false;
                // Only the lowest priority is touched: that is a page nobody sees. The browser itself and the page in front have more.
                try { if (p.Id != browser && p.SessionId == session && !raised.ContainsKey(p.Id) && p.StartTime >= since && p.PriorityClass == ProcessPriorityClass.Idle) { p.PriorityClass = ProcessPriorityClass.Normal; Power(p, 1); raised[p.Id] = p; keep = true; } }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
                if (!keep) p.Dispose();
            }
            // The browser lowers them again on every load, and has them save power again. The second does not show, and matters
            // most: the page and what slows it down for a phone then share one slow core, and "6 times slower" comes out as 2 to 4.
            foreach (var p in raised.Values) try { p.Refresh(); if (p.HasExited) continue; if (p.PriorityClass == ProcessPriorityClass.Idle) p.PriorityClass = ProcessPriorityClass.Normal; Power(p, 1); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        finally { Monitor.Exit(gate); }
    }

    /// <summary>1: never slowed to save power. 0: as Windows likes, which is how it was.</summary>
    private static void Power(Process p, uint control) { var t = new Throttle { Version = 1, Control = control }; SetProcessInformation(p.Handle, 4, ref t, Marshal.SizeOf<Throttle>()); }

    public void Dispose()
    {
        lock (gate)
        {
            if (over) return; over = true; timer.Dispose();
            foreach (var p in raised.Values) { try { p.Refresh(); if (!p.HasExited) { Power(p, 0); p.PriorityClass = ProcessPriorityClass.Idle; } } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } p.Dispose(); }
            raised.Clear();
        }
    }
}
