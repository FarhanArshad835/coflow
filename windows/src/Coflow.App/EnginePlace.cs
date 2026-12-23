using Coflow.Core;

namespace Coflow.App;

/// <summary>
/// Placing the window it works in: its size, its place, maximized, restored or minimized. Windows does it directly, so no
/// mouse is needed and a window behind the owner's stays behind it.
/// </summary>
internal sealed partial class Engine
{
    private async Task<string> PlaceStep(Job j, Step.Place p, Shot shot)
    {
        var hwnd = shot.Front.Hwnd;
        if (!Native.IsWindow(hwnd)) throw new Miss("that window is gone");
        if (j.External && j.Owners.Contains(hwnd)) throw new Miss("that window belongs to the program that sent the request");
        NotBlocked(shot.Front);
        var did = await Task.Run(() => Behind.Stay(hwnd, () => Place(hwnd, p)), j.Token);
        j.Acted();
        return did;
    }

    private const int SW_MAXIMIZE = 3, SW_SHOWMINNOACTIVE = 7, SW_RESTORE = 9;

    private static string Place(nint hwnd, Step.Place p)
    {
        const uint keep = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE;
        switch (p.Verb)
        {
            case "maximize": Native.ShowWindow(hwnd, SW_MAXIMIZE); break;
            case "minimize": Native.ShowWindow(hwnd, SW_SHOWMINNOACTIVE); break;
            case "restore": Native.ShowWindow(hwnd, SW_RESTORE); break;
            case "size" or "move":
            {
                // A maximized or minimized window has no size of its own to set: it is restored first.
                if (Native.IsZoomed(hwnd) || Native.IsIconic(hwnd)) { Native.ShowWindow(hwnd, SW_RESTORE); Thread.Sleep(150); }
                // The size asked is what shows; the window's rectangle also holds an invisible frame for resizing.
                var outer = Native.Rect(hwnd); var shown = Native.Shown(hwnd);
                var (left, top, right, bottom) = (shown.Left - outer.Left, shown.Top - outer.Top, outer.Right - shown.Right, outer.Bottom - shown.Bottom);
                if (p.Verb == "size") Native.SetWindowPos(hwnd, 0, 0, 0, p.A + left + right, p.B + top + bottom, keep | Native.SWP_NOMOVE);
                else Native.SetWindowPos(hwnd, 0, p.A - left, p.B - top, 0, 0, keep | Native.SWP_NOSIZE);
                break;
            }
        }
        Thread.Sleep(200);
        var now = Native.Shown(hwnd);
        var state = Native.IsIconic(hwnd) ? "minimized" : Native.IsZoomed(hwnd) ? "maximized" : "a normal window";
        var size = $"{now.Right - now.Left}x{now.Bottom - now.Top}";
        var note = p.Verb == "size" && size != $"{p.A}x{p.B}" ? $" (the app keeps it at least or at most this size; {p.A}x{p.B} was asked)" : "";
        return $"the window is now {state}, {size} at {now.Left},{now.Top}{note}";
    }
}
