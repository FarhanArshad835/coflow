using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;

namespace OsmoDive.App;

/// <summary>
/// The window in front and the program it belongs to. <see cref="Exe"/> is what Safety calls the "bundle".
/// Store apps run inside ApplicationFrameHost.exe, so <see cref="AppPid"/> and <see cref="Exe"/> name the real app inside.
/// </summary>
internal sealed record Front(nint Hwnd, int Pid, int AppPid, string Exe, string Name)
{
    private const string FrameHost = "applicationframehost.exe";
    private static readonly ConcurrentDictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Without a frame host, the whole app counts as the same place, as on the Mac.</summary>
    public bool Same(Front? o) => o is not null && Pid == o.Pid && (!IsFrameHost || Hwnd == o.Hwnd);

    private bool IsFrameHost => string.Equals(Path.GetFileName(ExePathOf(Pid) ?? ""), FrameHost, StringComparison.OrdinalIgnoreCase);

    /// <summary>The window title. It is app text, so it never goes in the "App:" line.</summary>
    public string Title => Native.Title(Hwnd);

    /// <summary>The front window, or null when it is OsmoDive's own or there is none.</summary>
    public static Front? Current() => Of(Native.GetForegroundWindow());

    public static Front? Of(nint hwnd)
    {
        if (hwnd == 0) return null;
        var pid = Native.Pid(hwnd);
        if (pid == 0 || pid == Environment.ProcessId) return null;
        var appPid = pid;
        var path = ExePathOf(pid);
        if (string.Equals(Path.GetFileName(path ?? ""), FrameHost, StringComparison.OrdinalIgnoreCase))
        {
            // The real Store app is a child window of another process.
            var inner = 0;
            Native.EnumChildWindows(hwnd, (child, _) =>
            {
                var p = Native.Pid(child);
                if (p != pid && p != 0) { inner = p; return false; }
                return true;
            }, 0);
            if (inner != 0) { appPid = inner; path = ExePathOf(inner) ?? path; }
        }
        var exe = Path.GetFileName(path ?? "");
        return new Front(hwnd, pid, appPid, exe, NameOf(path, hwnd));
    }

    private static string? ExePathOf(int pid) => Native.ExePath(pid);

    /// <summary>The name people use for the app: the program's description ("Notepad"), else its file name.</summary>
    private static string NameOf(string? path, nint hwnd)
    {
        if (string.IsNullOrEmpty(path)) return "App";
        return Names.GetOrAdd(path, p =>
        {
            try
            {
                var d = FileVersionInfo.GetVersionInfo(p).FileDescription?.Trim();
                if (!string.IsNullOrEmpty(d) && d.Length <= 40) return d;
            }
            catch (Exception e) { Native.Log("name", e); }
            return Path.GetFileNameWithoutExtension(p);
        });
    }

    /// <summary>Other visible top-level windows of the same program that lie above this one: open menus, drop-down lists, popups.</summary>
    public List<nint> Popups(int most = 4)
    {
        var found = new List<nint>();
        var self = Hwnd;
        var pid = Pid;
        Native.EnumWindows((h, _) =>
        {
            // EnumWindows goes from the top of the Z order down, so everything before this window is above it.
            if (h == self) return false;
            if (Native.IsWindowVisible(h) && Native.Pid(h) == pid)
            {
                var r = Native.Rect(h);
                if (r.Right - r.Left > 4 && r.Bottom - r.Top > 4) found.Add(h);
            }
            return found.Count < most;
        }, 0);
        return found;
    }
}
