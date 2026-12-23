using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace OsmoDive.App;

/// <summary>
/// Puts text in a field in one go. Simulated keys come too fast for some apps (Notepad on Windows 11 drops and repeats
/// letters), and slowly enough to be safe they take seconds. The owner's clipboard is put back afterwards, and clipboard
/// history is told to leave the text out. Runs on the UI thread, which the clipboard needs.
/// </summary>
internal static class Paste
{
    /// <summary>Text on the clipboard that knows when an app fetched it, so a field that takes the text and clears itself is not a failed paste.</summary>
#pragma warning disable WFO1001, WFDEV005 // The plain interface is what makes every fetch come through GetData.
    private sealed class Offer : Forms.IDataObject
    {
        private readonly Forms.DataObject inner = new();
        public System.Diagnostics.Stopwatch? Sent, Taken;
        private object? Give(object? data) { if (Sent is not null && data is string) Taken ??= System.Diagnostics.Stopwatch.StartNew(); return data; }
        public object? GetData(string format, bool autoConvert) => Give(inner.GetData(format, autoConvert));
        public object? GetData(string format) => Give(inner.GetData(format));
        public object? GetData(Type format) => Give(inner.GetData(format));
        public bool GetDataPresent(string format, bool autoConvert) => inner.GetDataPresent(format, autoConvert);
        public bool GetDataPresent(string format) => inner.GetDataPresent(format);
        public bool GetDataPresent(Type format) => inner.GetDataPresent(format);
        public string[] GetFormats(bool autoConvert) => inner.GetFormats(autoConvert);
        public string[] GetFormats() => inner.GetFormats();
        public void SetData(string format, bool autoConvert, object? data) => inner.SetData(format, autoConvert, data);
        public void SetData(string format, object? data) => inner.SetData(format, data);
        public void SetData(Type format, object? data) => inner.SetData(format, data);
        public void SetData(object? data) => inner.SetData(data);
    }

#pragma warning restore WFO1001, WFDEV005

    /// <summary>True when an app fetched the text of the last paste.</summary>
    public static bool Taken { get; private set; }

    /// <summary>What was on the clipboard, copied out. Null when it holds something that cannot be copied, so it must not be replaced.</summary>
    private static Forms.DataObject? Saved()
    {
        var copy = new Forms.DataObject();
        var now = Forms.Clipboard.GetDataObject();
        if (now is null) return copy;
        var formats = now.GetFormats(false);
        var kept = 0;
        foreach (var f in formats)
            try { if (now.GetData(f, false) is { } data) { copy.SetData(f, false, data); kept++; } }
            catch (Exception e) when (e is ExternalException or NotSupportedException or OutOfMemoryException) { }
        return formats.Length > 0 && kept == 0 ? null : copy;
    }

    /// <summary>
    /// Pastes and waits until <paramref name="landed"/> says so, at most 700 ms. False when nothing was pasted.
    /// </summary>
    public static async Task<bool> Text(string text, Action stillOk, Func<Task<bool?>> landed, CancellationToken token)
    {
        Forms.DataObject? before = null; Taken = false; Offer data;
        // Another program (clipboard history, a remote session) often holds the clipboard for a moment.
        for (int n = 0; ; n++)
        {
            try { before = Saved(); break; }
            catch (ExternalException e) { if (n == 9) { Native.Log("clipboard read", e); return false; } }
            await Task.Delay(30, token);
        }
        if (before is null) { AppLog.Info("paste", "the clipboard holds something that cannot be kept, so keys are used"); return false; }
        try
        {
            data = new Offer();
            data.SetData(Forms.DataFormats.UnicodeText, true, text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
            data.SetData("ExcludeClipboardContentFromMonitorProcessing", false, new System.IO.MemoryStream(new byte[4]));
            Forms.Clipboard.SetDataObject(data, false, 10, 30);
        }
        catch (ExternalException e) { Native.Log("clipboard", e); return false; }
        try
        {
            await Input.Ready(token);
            stillOk();
            data.Sent = System.Diagnostics.Stopwatch.StartNew();
            Input.Keys(new[] { "ctrl", "v" }, token);
            for (int n = 0; n < 23; n++)
            {
                await Task.Delay(30, token);
                Taken = data.Taken is not null;
                if (await landed() == true) return true;
                // The app has it. A field that still shows nothing has used the text already, as chat and tag fields do.
                if (data.Taken is { ElapsedMilliseconds: > 250 }) return true;
            }
            AppLog.Info("paste", $"the text did not show within 700 ms, fetched: {data.Taken is not null}");
            return true;
        }
        finally
        {
            try
            {
                if (before.GetFormats(false).Length > 0) Forms.Clipboard.SetDataObject(before, true, 10, 30);
                else Forms.Clipboard.Clear();
            }
            catch (ExternalException e) { Native.Log("clipboard back", e); }
        }
    }
}
