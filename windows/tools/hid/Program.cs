using System.Runtime.InteropServices;
using System.Text;

// hid <seconds> <log file> <command line>
// Runs the command on a new desktop that nobody sees, writes its output to the log file, ends everything it started
// (a job object) after the seconds given or when it exits, then prints the log. Exit code: the command's, 8 when it ran out of time.
internal static class Hid
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb; public string? reserved, desktop, title;
        public int x, y, xSize, ySize, xChars, yChars, fill, flags;
        public short show, reserved2; public nint reserved3, input, output, error;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { public nint process, thread; public int pid, tid; }
    [StructLayout(LayoutKind.Sequential)] private struct Security { public int length; public nint descriptor; public bool inherit; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcessW(string? app, StringBuilder command, nint pa, nint ta, bool inherit, uint flags, nint env, string? dir, ref StartupInfo si, out ProcessInfo pi);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(nint handle, uint ms);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(nint process, out uint code);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateFileW(string name, uint access, uint share, ref Security sa, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")] private static extern nint CreateJobObjectW(nint attributes, nint name);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32.dll")] private static extern uint ResumeThread(nint thread);
    [DllImport("kernel32.dll")] private static extern bool TerminateJobObject(nint job, uint code);

    private static int Main(string[] args)
    {
        if (args.Length < 3) { Console.WriteLine("hid <seconds> <log file> <command line>"); return 9; }
        var name = "coflowcheck" + Environment.ProcessId;
        var desktop = CreateDesktopW(name, 0, 0, 0, 0x10000000, 0);
        if (desktop == 0) { Console.WriteLine("no desktop " + Marshal.GetLastWin32Error()); return 9; }
        var sa = new Security { length = Marshal.SizeOf<Security>(), inherit = true };
        var log = CreateFileW(args[1], 0x40000000, 3, ref sa, 2, 0, 0);
        var si = new StartupInfo { desktop = name, flags = 0x100, output = log, error = log };
        si.cb = Marshal.SizeOf<StartupInfo>();
        var job = CreateJobObjectW(0, 0);
        // Suspended first, so nothing it starts escapes the job.
        if (!CreateProcessW(null, new StringBuilder(args[2]), 0, 0, true, 4, 0, null, ref si, out var pi)) { Console.WriteLine("no process " + Marshal.GetLastWin32Error()); return 9; }
        AssignProcessToJobObject(job, pi.process);
        ResumeThread(pi.thread);
        var waited = WaitForSingleObject(pi.process, uint.Parse(args[0]) * 1000);
        GetExitCodeProcess(pi.process, out var code);
        TerminateJobObject(job, 1);
        CloseHandle(log);
        Thread.Sleep(100);
        using (var read = new StreamReader(new FileStream(args[1], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))) Console.WriteLine(read.ReadToEnd());
        Console.WriteLine(waited == 0 ? "exit " + code : "TIMED OUT");
        CloseDesktop(desktop);
        return waited == 0 ? (int)code : 8;
    }
}
