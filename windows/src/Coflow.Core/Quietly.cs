namespace Coflow.Core;

/// <summary>Rules for working behind the owner's window, with no Windows calls in them.</summary>
public static class Quietly
{
    /// <summary>What the AI reads once when a request goes on in the background.</summary>
    public const string Note = "note: you work in a window in the background while the owner uses the PC. Use click, type N \"text\", key return, tab, escape or an arrow, key ctrl+a to replace what a field holds, scroll, web, open, windows and window N. Avoid other shortcuts with ctrl, alt or win, drag and programs: they need the owner's mouse and keyboard. When a shortcut is the usual way, do the same with clicks: the app's menu (a browser's main menu has zoom, find, print and history), its toolbar, or its settings page. Only when no click does it, write the key: Coflow then asks the owner to lend the keyboard. The window stays behind the owner's: never ask them to bring it to the front or uncover it, as it works where it is. In a browser with the extension, page keeps the page drawn and reads it, also when its pictures look blank or old. A dialog that came up without a step of yours (the owner's doing, or the app's) is not yours to answer unless the request is about it: tell the owner what it asks. Each turn costs time: when the request names a button or field that is on another tab or page, go there and use pick \"its name\" in the same turn instead of look, and end the turn with read when you need to see the result. When the request asks what changes or what something was before, look and note it before you act. Write say only in a turn with no other step, after you saw the result: an answer next to a step that has not happened yet costs a check and two more turns.";

    /// <summary>The names of <see cref="Keys"/>: delete is Backspace, as on the Mac.</summary>
    private static readonly Dictionary<string, int> Single = new(StringComparer.OrdinalIgnoreCase)
    {
        ["return"] = 0x0D, ["tab"] = 0x09, ["escape"] = 0x1B, ["space"] = 0x20, ["delete"] = 0x08, ["forwarddelete"] = 0x2E,
        ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27, ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pagedown"] = 0x22,
    };

    /// <summary>The key code of a key that works without the real keyboard, or null. A modifier needs the real one.</summary>
    public static int? Key(IReadOnlyList<string> keys) => keys.Count == 1 && Single.TryGetValue(keys[0], out var vk) ? vk : null;

    /// <summary>
    /// The owner used the mouse or keyboard. In the background that only stops the request when it was in the window the
    /// request works in. Switching windows (Alt or Windows key held) never does.
    /// </summary>
    public static bool Stops(bool switching, long touched, long work, long dialog) => !switching && touched != 0 && (touched == work || touched == dialog);

    /// <summary>Wheel turns for a number of lines, down is positive. At most 400, which is the end of any page.</summary>
    public static List<int> Notches(int lines)
    {
        var list = new List<int>();
        long left = Math.Clamp((long)lines, -12_000, 12_000) * -40;
        while (left != 0 && list.Count < 400)
        {
            var one = (int)Math.Clamp(left, -1200, 1200);
            list.Add(one);
            left -= one;
        }
        return list;
    }

    /// <summary>The arguments that open an address in a window of its own, or null when this browser is not known.</summary>
    public static string? NewWindow(string exe, string address) => address.Contains('"') ? null : exe.ToLowerInvariant() switch
    {
        "firefox.exe" or "librewolf.exe" or "waterfox.exe" or "zen.exe" => $"-new-window \"{(address.Length == 0 ? "about:blank" : address)}\"",
        "chrome.exe" or "msedge.exe" or "brave.exe" or "vivaldi.exe" or "chromium.exe" => address.Length == 0 ? "--new-window" : $"--new-window \"{address}\"",
        _ => null,
    };
}
