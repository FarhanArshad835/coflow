using System.IO.MemoryMappedFiles;
using Coflow.Core;

namespace Coflow.App;

/// <summary>
/// For trying another hand model that runs in a process of its own on this PC (FAH, for personal use only: its weights may never
/// be shipped). A picture goes over in shared memory, 21 points come back. Nothing is saved or sent anywhere.
/// </summary>
internal static class HandOther
{
    private const int Head = 4096, Room = Head + 1920 * 1088 * 3 / 2;
    private static MemoryMappedFile? map; private static MemoryMappedViewAccessor? view; private static EventWaitHandle? ask, done, up; private static int late;

    /// <summary>The other model finds the points.</summary>
    public static volatile bool On = Environment.GetEnvironmentVariable("COFLOW_FAH") == "1";
    /// <summary>What a touch measures with it, and with Coflow's own model, to try another value. Null: as trained.</summary>
    public static double? Touch => On ? TouchOther : TouchOwn;
    public static double? TouchOther = Number("COFLOW_TOUCH_FAH"), TouchOwn = Number("COFLOW_TOUCH");
    /// <summary>A camera chosen by name, for a hand held up. Null: the first one.</summary>
    public static string? Camera = Environment.GetEnvironmentVariable("COFLOW_HAND_CAMERA");
    public static double Ms { get; private set; }
    private static double? Number(string name) => double.TryParse(Environment.GetEnvironmentVariable(name), System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>It is loaded and answers.</summary>
    public static bool Ready()
    {
        if (view is null)
        {
            map = MemoryMappedFile.CreateOrOpen("coflow-fah", Room); view = map.CreateViewAccessor();
            ask = new(false, EventResetMode.AutoReset, "coflow-fah-ask"); done = new(false, EventResetMode.AutoReset, "coflow-fah-done"); up = new(false, EventResetMode.ManualReset, "coflow-fah-up");
        }
        return up!.WaitOne(0);
    }

    public static bool Find(in CameraPicture p, bool forget, out PointD[]? points, out double sure, out float[] world)
    {
        points = null; sure = 0; world = [];
        var size = p.RawWidth * p.RawHeight * 3 / 2; if (!Ready() || size > Room - Head) return false;
        done!.WaitOne(0);
        view!.Write(0, p.RawWidth); view.Write(4, p.RawHeight); view.Write(8, forget ? 1 : 0); view.Write(12, 0f); view.WriteArray(Head, p.Data, 0, size); ask!.Set();
        // Too late is as good as lost. The answer to an old picture must never pass for a new one.
        if (!done.WaitOne(400)) { if (++late > 5) { On = false; up!.Reset(); late = 0; } return false; }
        late = 0; var r = new float[4 + 42 + 63]; view.ReadArray(64, r, 0, r.Length); Ms = r[2]; sure = r[1];
        if (r[0] > 0.5) { points = new PointD[21]; for (var i = 0; i < 21; i++) points[i] = new(r[4 + i * 2], r[5 + i * 2]); world = r[46..]; }
        return true;
    }
}
