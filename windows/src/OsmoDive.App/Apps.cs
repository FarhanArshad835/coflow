using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using OsmoDive.Core;

namespace OsmoDive.App;

/// <summary>One thing that open can start.</summary>
/// <param name="Kind">lnk (a Start menu shortcut), store (a packaged app by its AUMID), exe, or folder.</param>
/// <param name="Exe">The program's file name for Safety, the AUMID for Store apps, null for a folder.</param>
internal sealed record AppEntry(string Name, string Kind, string Target, string? Exe);

/// <summary>
/// Finds an installed app or a home folder by spoken name (the Windows twin of Apps in Input.swift).
/// Reads the Start menu shortcuts of all users and this user, and every app in shell:AppsFolder (Store apps too).
/// </summary>
internal sealed class Apps
{
    private readonly Dictionary<string, AppEntry> index = new();
    public List<string> Names { get; } = new();

    private static readonly Dictionary<string, string> Alias = new()
    {
        ["files"] = "file explorer", ["explorer"] = "file explorer", ["windows explorer"] = "file explorer", ["chrome"] = "google chrome",
        ["code"] = "visual studio code", ["vs code"] = "visual studio code", ["edge"] = "microsoft edge", ["word"] = "word", ["excel"] = "excel",
        ["powerpoint"] = "powerpoint", ["outlook"] = "outlook", ["cmd"] = "command prompt", ["control panel"] = "control panel",
        ["system settings"] = "settings", ["windows settings"] = "settings", ["store"] = "microsoft store", ["teams"] = "microsoft teams",
    };

    /// <summary>Builds the index. Shell calls are made on one STA thread, the way the shell expects.</summary>
    public static Task<Apps> LoadAsync()
    {
        var done = new TaskCompletionSource<Apps>();
        var thread = new Thread(() =>
        {
            var apps = new Apps();
            try { apps.Load(); } catch (Exception e) { Native.Log("apps", e); }
            done.SetResult(apps);
        }) { IsBackground = true, Name = "OsmoDive apps" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private void Add(AppEntry e, bool shown = true)
    {
        var key = Router.Key(e.Name);
        if (key.Length == 0) return;
        // A shortcut knows its program, so it wins over the same name from the apps folder.
        if (index.TryGetValue(key, out var old) && old.Kind == "lnk" && e.Kind != "lnk") return;
        index[key] = e;
        if (shown && !Names.Contains(e.Name)) Names.Add(e.Name);
    }

    private void Load()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
        };
        foreach (var root in roots.Where(Directory.Exists))
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories).ToList(); }
            catch (Exception e) { Native.Log("start menu", e); continue; }
            foreach (var file in files)
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (Skip(name)) continue;
                var target = Shortcut(file);
                Add(new AppEntry(name, "lnk", file, target is null ? Path.GetFileName(file) : Path.GetFileName(target)));
            }
        }
        foreach (var (name, id) in AppsFolder())
        {
            if (Skip(name)) continue;
            // Packaged apps have an AUMID with "!". Others are a path or an app ID of a desktop program.
            if (id.Contains('!')) Add(new AppEntry(name, "store", id, id));
            else if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !index.ContainsKey(Router.Key(name)))
                Add(new AppEntry(name, "apps", id, Path.GetFileName(id)));
        }
        if (!index.ContainsKey("file explorer")) Add(new AppEntry("File Explorer", "exe", "explorer.exe", "explorer.exe"));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var (name, path) in new[]
        {
            ("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
            ("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            ("Downloads", Path.Combine(home, "Downloads")),
            ("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            ("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
            ("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)),
        })
            if (path.Length > 0) index[Router.Key(name)] = new AppEntry(name, "folder", path, null);
        if (index.TryGetValue("videos", out var videos)) index["movies"] = videos;
        if (Native.DefaultBrowser() is { } browser) index["browser"] = new AppEntry(Path.GetFileNameWithoutExtension(browser), "exe", browser, Path.GetFileName(browser));
    }

    private static bool Skip(string name) =>
        name.Contains("uninstall", StringComparison.OrdinalIgnoreCase) || name.Contains("readme", StringComparison.OrdinalIgnoreCase);

    /// <summary>"Find" may still become "Find My Device".</summary>
    public bool Grows(string spoken) { var key = Router.Key(spoken); return index.Keys.Any(k => k.StartsWith(key + " ", StringComparison.Ordinal)); }

    /// <summary><c>Exact</c> is false when only the start of the name matched, as on the Mac.</summary>
    public (AppEntry Entry, bool Exact)? Find(string spoken)
    {
        var key = Router.Key(spoken).Replace(" folder", "");
        if (index.TryGetValue(Alias.TryGetValue(key, out var a) ? a : key, out var hit)) return (hit, true);
        var close = index.Where(p => p.Key.StartsWith(key + " ", StringComparison.Ordinal)).Select(p => p.Value).Distinct().ToList();
        return close.Count == 1 ? (close[0], false) : null;
    }

    /// <summary>Opens or brings forward the app, and returns once it is in front (or after about three seconds).</summary>
    public async Task Open(AppEntry e, CancellationToken token)
    {
        var before = Native.GetForegroundWindow();
        int? pid = null;
        // Like the Mac, an app that runs already comes to the front instead of starting again. Folders always open.
        if (e.Kind != "folder" && e.Kind != "store" && Running(e.Exe) is { } window) Native.Raise(window);
        else if (e.Kind == "store") pid = Activate(e.Target);
        else Shell(e.Kind == "apps" ? "shell:AppsFolder\\" + e.Target : e.Target);
        for (int n = 0; n < 150; n++)
        {
            token.ThrowIfCancellationRequested();
            var now = Front.Current();
            if (now is not null && now.Hwnd != before && (Matches(now, e) || (pid is { } p && now.AppPid == p))) return;
            // Windows may start the app behind the front one. Bring its window up once it is there.
            if (n % 10 == 9 && Running(e.Exe) is { } w && w != Native.GetForegroundWindow()) Native.Raise(w);
            await Task.Delay(20, token);
        }
    }

    private static bool Matches(Front f, AppEntry e) =>
        e.Kind == "folder" ? f.Exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)
        : e.Exe is null || e.Exe.Contains('!') || e.Exe.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || f.Exe.Equals(e.Exe, StringComparison.OrdinalIgnoreCase);

    /// <summary>The main window of a running copy of this program.</summary>
    private static nint? Running(string? exe)
    {
        if (exe is null || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
                using (p) if (p.MainWindowHandle != 0 && Native.IsWindowVisible(p.MainWindowHandle)) return p.MainWindowHandle;
        }
        catch (Exception e) { Native.Log("running", e); }
        return null;
    }

    /// <summary>Opens a file, folder, shortcut or web address the way a double click would.</summary>
    public static void Shell(string target)
    {
        try { using var _ = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception e) { Native.Log("shell", e); throw new Miss("Windows could not open that."); }
    }

    // ---- COM by hand -------------------------------------------------------------------------------------------

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint pbc, ref Guid bhid, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint sigdn, out nint name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, out IShellItem item, out uint fetched);
        void Skip(uint count);
        void Reset();
        void Clone(out IEnumShellItems copy);
    }

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string? arguments, int options, out uint processId);
        void ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, nint itemArray, [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint processId);
        void ActivateForProtocol([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, nint itemArray, out uint processId);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, nint findData, uint flags);
    }

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHGetKnownFolderItem(ref Guid folder, uint flags, nint token, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object item);

    private static readonly Guid AppsFolderId = new("1e87508d-89c2-42f0-8a7e-645a0f50ca58");
    private static readonly Guid EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");
    private static readonly Guid ShellLinkClass = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid ActivationManagerClass = new("45BA127D-10A8-46EA-8AB7-56EA9078943C");
    private const uint SIGDN_NORMALDISPLAY = 0, SIGDN_PARENTRELATIVEPARSING = 0x80018001;

    /// <summary>The program a shortcut starts, or null (for example an installer-advertised shortcut).</summary>
    private static string? Shortcut(string file)
    {
        object? link = null;
        try
        {
            link = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellLinkClass)!);
            ((IPersistFile)link!).Load(file, 0);
            var sb = new StringBuilder(1024);
            ((IShellLinkW)link).GetPath(sb, sb.Capacity, 0, 0);
            var path = sb.ToString();
            return path.Length > 0 ? path : null;
        }
        catch (Exception e) { Native.Log("shortcut", e); return null; }
        finally { if (link is not null) Marshal.ReleaseComObject(link); }
    }

    private static string? Name(IShellItem item, uint kind)
    {
        try
        {
            item.GetDisplayName(kind, out var p);
            try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
        }
        catch (Exception e) { Native.Log("display name", e); return null; }
    }

    /// <summary>Every app in shell:AppsFolder: its shown name and its parsing name (the AUMID for Store apps).</summary>
    private static List<(string Name, string Id)> AppsFolder()
    {
        var list = new List<(string, string)>();
        try
        {
            var folder = AppsFolderId; var shellItem = typeof(IShellItem).GUID;
            SHGetKnownFolderItem(ref folder, 0, 0, ref shellItem, out var o);
            var root = (IShellItem)o;
            var bhid = EnumItems; var iid = typeof(IEnumShellItems).GUID;
            root.BindToHandler(0, ref bhid, ref iid, out var e);
            var items = (IEnumShellItems)e;
            while (items.Next(1, out var item, out var fetched) == 0 && fetched == 1)
            {
                if (Name(item, SIGDN_NORMALDISPLAY) is { Length: > 0 } name && Name(item, SIGDN_PARENTRELATIVEPARSING) is { Length: > 0 } id) list.Add((name, id));
                Marshal.ReleaseComObject(item);
                if (list.Count > 2000) break;
            }
            Marshal.ReleaseComObject(items);
            Marshal.ReleaseComObject(root);
        }
        catch (Exception ex) { Native.Log("apps folder", ex); }
        return list;
    }

    /// <summary>Starts a Store app by its AUMID and returns its process ID.</summary>
    private static int? Activate(string aumid)
    {
        object? manager = null;
        try
        {
            manager = Activator.CreateInstance(Type.GetTypeFromCLSID(ActivationManagerClass)!);
            ((IApplicationActivationManager)manager!).ActivateApplication(aumid, null, 0, out var pid);
            return (int)pid;
        }
        catch (Exception e)
        {
            Native.Log("activate", e);
            // The shell can start it too.
            Shell("shell:AppsFolder\\" + aumid);
            return null;
        }
        finally { if (manager is not null) Marshal.ReleaseComObject(manager); }
    }
}
