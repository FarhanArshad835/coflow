using System.IO;
using System.Runtime.InteropServices;
using Coflow.Core;

namespace Coflow.App;

/// <summary>A small model on ONNX Runtime, the engine that speech already ships. One processor thread: fast enough, and no spinning threads that eat the battery.</summary>
internal sealed unsafe class Onnx : IDisposable
{
    // Places in the C interface's table (onnxruntime_c_api.h 1.28). Entries only ever get added at the end.
    private const int GetErrorMessage = 2, CreateEnv = 3, CreateSessionFromArray = 8, RunIt = 9, CreateSessionOptions = 10, SetGraphLevel = 23, SetIntraThreads = 24,
        OutputCount = 31, InputName = 36, OutputName = 37, TensorWithData = 49, TensorData = 51, ElementCount = 64, TypeAndShape = 65, CpuMemory = 69,
        DefaultAllocator = 78, FreeStatus = 93, FreeMemory = 94, FreeSession = 95, FreeValue = 96, FreeShape = 99, FreeOptions = 100;

    [DllImport("onnxruntime", ExactSpelling = true)] private static extern nint* OrtGetApiBase();

    private static readonly Lazy<(nint Api, nint Env)> Shared = new(() =>
    {
        var api = ((delegate* unmanaged[Stdcall]<uint, nint>)OrtGetApiBase()[0])(17);
        if (api == 0) throw new DiveError("The hand models need a newer ONNX Runtime than the one that was loaded.");
        nint env;
        fixed (byte* name = "hand\0"u8) Check(api, ((delegate* unmanaged[Stdcall]<int, byte*, nint*, nint>)At(api, CreateEnv))(3, name, &env));
        return (api, env);
    });

    private static nint At(nint api, int i) => ((nint*)api)[i];
    private static void Check(nint api, nint status)
    {
        if (status == 0) return;
        var text = Marshal.PtrToStringUTF8(((delegate* unmanaged[Stdcall]<nint, nint>)At(api, GetErrorMessage))(status));
        ((delegate* unmanaged[Stdcall]<nint, void>)At(api, FreeStatus))(status);
        throw new DiveError("Hand model: " + text);
    }

    private readonly nint api, session, memory, inputName;
    private readonly nint[] outputNames;
    private readonly long[] shape;
    public readonly float[] Input;

    public Onnx(byte[] model, params long[] shape)
    {
        (api, var env) = Shared.Value;
        this.shape = shape;
        Input = GC.AllocateArray<float>((int)shape.Aggregate(1L, (a, b) => a * b), pinned: true);
        nint options, s, m, allocator, name; nuint count;
        Check(api, ((delegate* unmanaged[Stdcall]<nint*, nint>)At(api, CreateSessionOptions))(&options));
        try
        {
            Check(api, ((delegate* unmanaged[Stdcall]<nint, int, nint>)At(api, SetGraphLevel))(options, 99));
            Check(api, ((delegate* unmanaged[Stdcall]<nint, int, nint>)At(api, SetIntraThreads))(options, 1));
            fixed (byte* data = model) Check(api, ((delegate* unmanaged[Stdcall]<nint, byte*, nuint, nint, nint*, nint>)At(api, CreateSessionFromArray))(env, data, (nuint)model.Length, options, &s));
        }
        finally { ((delegate* unmanaged[Stdcall]<nint, void>)At(api, FreeOptions))(options); }
        session = s;
        Check(api, ((delegate* unmanaged[Stdcall]<int, int, nint*, nint>)At(api, CpuMemory))(1, 0, &m)); memory = m;
        Check(api, ((delegate* unmanaged[Stdcall]<nint*, nint>)At(api, DefaultAllocator))(&allocator));
        // The names live as long as the app: a few bytes, once.
        Check(api, ((delegate* unmanaged[Stdcall]<nint, nuint, nint, nint*, nint>)At(api, InputName))(session, 0, allocator, &name)); inputName = name;
        Check(api, ((delegate* unmanaged[Stdcall]<nint, nuint*, nint>)At(api, OutputCount))(session, &count));
        outputNames = new nint[(int)count];
        for (var i = 0; i < outputNames.Length; i++) { Check(api, ((delegate* unmanaged[Stdcall]<nint, nuint, nint, nint*, nint>)At(api, OutputName))(session, (nuint)i, allocator, &name)); outputNames[i] = name; }
    }

    /// <summary>Runs the model on <see cref="Input"/>.</summary>
    public float[][] Run()
    {
        nint value; var results = new nint[outputNames.Length]; var found = new float[results.Length][];
        fixed (float* data = Input) fixed (long* dims = shape) fixed (nint* names = outputNames) fixed (nint* outs = results)
        {
            Check(api, ((delegate* unmanaged[Stdcall]<nint, void*, nuint, long*, nuint, int, nint*, nint>)At(api, TensorWithData))(memory, data, (nuint)Input.Length * 4, dims, (nuint)shape.Length, 1, &value));
            try
            {
                var input = inputName;
                Check(api, ((delegate* unmanaged[Stdcall]<nint, nint, nint*, nint*, nuint, nint*, nuint, nint*, nint>)At(api, RunIt))(session, 0, &input, &value, 1, names, (nuint)results.Length, outs));
                for (var i = 0; i < results.Length; i++)
                {
                    nint info; nuint n; float* p;
                    Check(api, ((delegate* unmanaged[Stdcall]<nint, nint*, nint>)At(api, TypeAndShape))(results[i], &info));
                    var status = ((delegate* unmanaged[Stdcall]<nint, nuint*, nint>)At(api, ElementCount))(info, &n);
                    ((delegate* unmanaged[Stdcall]<nint, void>)At(api, FreeShape))(info);
                    Check(api, status);
                    Check(api, ((delegate* unmanaged[Stdcall]<nint, float**, nint>)At(api, TensorData))(results[i], &p));
                    found[i] = new Span<float>(p, (int)n).ToArray();
                }
            }
            finally
            {
                foreach (var r in results) if (r != 0) ((delegate* unmanaged[Stdcall]<nint, void>)At(api, FreeValue))(r);
                ((delegate* unmanaged[Stdcall]<nint, void>)At(api, FreeValue))(value);
            }
        }
        return found;
    }

    public void Dispose()
    {
        ((delegate* unmanaged[Stdcall]<nint, void>)At(api, FreeSession))(session);
        ((delegate* unmanaged[Stdcall]<nint, void>)At(api, FreeMemory))(memory);
    }
}

/// <summary>A camera picture in the camera's own NV12 format: brightness for every pixel, then colour for every four.</summary>
internal readonly record struct CameraPicture(byte[] Data, int RawWidth, int RawHeight, double Time)
{
    /// <summary>A camera that faces the owner is a mirror. One that looks down on the desk is not.</summary>
    public bool Above { get; init; }
    /// <summary>From above: quarter turns clockwise that put the far side of the desk on top, however the phone lies.</summary>
    public int Turn { get; init; }
    /// <summary>From above: the phone's app sends a mirrored picture, or the phone faces the owner.</summary>
    public bool Flip { get; init; }
    // The picture as it is looked at. Everything else works in these.
    public int Width => (Turn & 1) == 0 ? RawWidth : RawHeight;
    public int Height => (Turn & 1) == 0 ? RawHeight : RawWidth;

    /// <summary>From a place in the picture as looked at to the place in the camera's own.</summary>
    public (double X, double Y) Raw(double x, double y) => !Above ? (RawWidth - 1 - x, y) : Turned(Flip ? Width - 1 - x : x, y);

    /// <summary>
    /// Where the thumb is, seen along the fingers: above 0 is to their right. A right hand under a camera has it on the left, and a
    /// right palm held up to one has it on the right, in a picture that has to be mirrored anyway. So the thumb says it both times.
    /// </summary>
    public static double ThumbSide(PointD[] p) { double ux = p[9].X - p[0].X, uy = p[9].Y - p[0].Y, tx = p[4].X - p[0].X, ty = p[4].Y - p[0].Y; return (tx * -uy + ty * ux) / Math.Max(1, ux * ux + uy * uy); }

    private (double X, double Y) Turned(double x, double y) => (Turn & 3) switch
    {
        1 => (y, RawHeight - 1 - x), 2 => (RawWidth - 1 - x, RawHeight - 1 - y), 3 => (RawWidth - 1 - y, x), _ => (x, y),
    };

    /// <summary>The turn that makes fingers point away from the owner. Degrees: where they point now, clockwise from up, in the unturned picture.</summary>
    public static int TurnFor(double degrees) => (((int)Math.Round(-degrees / 90) % 4) + 4) % 4;
}

/// <summary>
/// Finds the 21 points of a hand (MediaPipe's palm and hand models, Apache 2.0, from OpenCV's model zoo).
/// The slow search for a palm runs only when no hand is being followed. Points come out mirrored, as the owner sees themselves.
/// </summary>
internal sealed class HandModel : IDisposable
{
    private readonly record struct Look(double X, double Y, double Size, double Turn);

    private readonly Onnx palm, hand;
    private readonly (float X, float Y)[] anchors;
    private Look? look;

    public HandModel()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "hand");
        palm = new Onnx(File.ReadAllBytes(Path.Combine(folder, "palm.onnx")), 1, 192, 192, 3);
        hand = new Onnx(File.ReadAllBytes(Path.Combine(folder, "hand.onnx")), 1, 224, 224, 3);
        var a = new List<(float, float)>();
        foreach (var (grid, each) in new[] { (24, 2), (12, 6) })
            for (var y = 0; y < grid; y++) for (var x = 0; x < grid; x++) for (var k = 0; k < each; k++) a.Add(((x + 0.5f) / grid, (y + 0.5f) / grid));
        anchors = a.ToArray();
    }

    /// <summary>The picture is turned from now on: look for the hand anew.</summary>
    public void Forget() { look = null; anew = true; }
    private bool anew = true, was, held;

    /// <summary>A hand is being followed, so the next picture is cheap.</summary>
    public bool Following => HandOther.On ? held : look is not null;
    public double Sure { get; private set; }
    /// <summary>Thumb to index finger in the model's own 3D guess, in centimetres. Only measured for now.</summary>
    public double Reach { get; private set; }
    /// <summary>The 21 points in the model's 3D guess, in metres: x, y, z each.</summary>
    public float[] World { get; private set; } = [];

    public PointD[]? Find(CameraPicture picture)
    {
        if (HandOther.On != was) { was = HandOther.On; look = null; anew = true; held = false; }
        if (was)
        {
            HandOther.Find(picture, anew, out var its, out var sure, out var world); anew = false; Sure = sure; held = its is not null;
            if (held) { var w = World = world; Reach = 100 * Math.Sqrt(Math.Pow(w[12] - w[24], 2) + Math.Pow(w[13] - w[25], 2) + Math.Pow(w[14] - w[26], 2)); }
            return its;
        }
        // A lost hand is searched for in the same picture, so one bad guess costs milliseconds and not a picture.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var fresh = look is null;
            if ((look ??= Palm(picture)) is not { } at) return null;
            var points = Points(picture, at);
            if (Sure > 0.5) { look = Around(points); return points; }
            look = null;
            if (fresh) return null;
        }
        return null;
    }

    internal static void Pixel(in CameraPicture p, double x, double y, Span<float> to)
    {
        // Mirrored or turned here, so nothing else needs to know.
        (x, y) = p.Raw(x, y); int wide = p.RawWidth, high = p.RawHeight;
        if (x < 0 || y < 0 || x > wide - 1 || y > high - 1) { to[0] = to[1] = to[2] = 0; return; }
        int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, wide - 1), y1 = Math.Min(y0 + 1, high - 1);
        float fx = (float)(x - x0), fy = (float)(y - y0);
        var d = p.Data; int r0 = y0 * wide, r1 = y1 * wide;
        var l = (d[r0 + x0] * (1 - fx) + d[r0 + x1] * fx) * (1 - fy) + (d[r1 + x0] * (1 - fx) + d[r1 + x1] * fx) * fy;
        var c = wide * high + (y0 >> 1) * wide + (x0 & ~1);
        float u = d[c] - 128f, v = d[c + 1] - 128f; l = 1.164f * (l - 16);
        to[0] = Math.Clamp((l + 1.596f * v) / 255, 0, 1);
        to[1] = Math.Clamp((l - 0.392f * u - 0.813f * v) / 255, 0, 1);
        to[2] = Math.Clamp((l + 2.017f * u) / 255, 0, 1);
    }

    private Look? other;
    /// <summary>Is there a second hand? Where its palm is, or null. As slow as searching, so not for every picture.</summary>
    public PointD? Other(CameraPicture p, PointD[] current)
    {
        if (HandOther.On) return null;
        PointD middle = new((current[0].X + current[9].X) / 2, (current[0].Y + current[9].Y) / 2);
        var size = Math.Sqrt(Math.Pow(current[9].X - current[0].X, 2) + Math.Pow(current[9].Y - current[0].Y, 2));
        other = Palm(p, middle, size * 1.1); return other is { } o ? new(o.X, o.Y) : null;
    }
    /// <summary>Follow the second hand from now on.</summary>
    public void Take() { if (other is { } o) look = o; other = null; }

    private Look? Palm(CameraPicture p, PointD not = default, double around = 0)
    {
        const int S = 192;
        double k = (double)Math.Max(p.Width, p.Height) / S, px = (S - p.Width / k) / 2, py = (S - p.Height / k) / 2;
        Span<float> c = stackalloc float[3];
        for (var y = 0; y < S; y++)
            for (var x = 0; x < S; x++)
            {
                var at = (y * S + x) * 3; float r = 0, g = 0, b = 0;
                // Four places per dot, so thin fingers do not vanish between the dots.
                for (var q = 0; q < 4; q++) { Pixel(p, (x + 0.25 + 0.5 * (q & 1) - px) * k, (y + 0.25 + 0.5 * (q >> 1) - py) * k, c); r += c[0]; g += c[1]; b += c[2]; }
                palm.Input[at] = r / 4; palm.Input[at + 1] = g / 4; palm.Input[at + 2] = b / 4;
            }
        var found = palm.Run();
        var boxes = found.First(f => f.Length == anchors.Length * 18); var scores = found.First(f => f.Length == anchors.Length);
        if (around > 0)
            for (var i = 0; i < scores.Length; i++)
            {
                double x = ((boxes[i * 18] / S + anchors[i].X) * S - px) * k, y = ((boxes[i * 18 + 1] / S + anchors[i].Y) * S - py) * k;
                if ((x - not.X) * (x - not.X) + (y - not.Y) * (y - not.Y) < around * around) scores[i] = -60;
            }
        var best = 0; for (var i = 1; i < scores.Length; i++) if (scores[i] > scores[best]) best = i;
        static double Chance(float s) => 1 / (1 + Math.Exp(-Math.Clamp(s, -60, 60)));
        if (Chance(scores[best]) < 0.6) return null;
        double At(int i, int f) => boxes[i * 18 + f] / S + (f is 2 or 3 ? 0 : (f & 1) == 0 ? anchors[i].X : anchors[i].Y);
        // The finder answers several times for one palm: their weighted middle is steadier than any one.
        var sum = new double[18]; double weight = 0;
        for (var i = 0; i < scores.Length; i++)
        {
            var s = Chance(scores[i]);
            if (s < 0.6 || Math.Abs(At(i, 0) - At(best, 0)) > 0.08 || Math.Abs(At(i, 1) - At(best, 1)) > 0.08) continue;
            for (var f = 0; f < 18; f++) sum[f] += s * At(i, f);
            weight += s;
        }
        PointD P(int f) => new((sum[f] / weight * S - px) * k, (sum[f + 1] / weight * S - py) * k);
        PointD middle = P(0), wrist = P(4), knuckle = P(8);
        var size = Math.Max(sum[2], sum[3]) / weight * S * k;
        var turn = Math.PI / 2 - Math.Atan2(-(knuckle.Y - wrist.Y), knuckle.X - wrist.X);
        return new(middle.X + Math.Sin(turn) * 0.5 * size, middle.Y - Math.Cos(turn) * 0.5 * size, 2.6 * size, turn);
    }

    private PointD[] Points(CameraPicture p, Look at)
    {
        const int S = 224;
        double k = at.Size / S, co = Math.Cos(at.Turn) * k, si = Math.Sin(at.Turn) * k;
        PointD Out(double x, double y) => new(at.X + co * (x - 112) - si * (y - 112), at.Y + si * (x - 112) + co * (y - 112));
        for (var y = 0; y < S; y++)
            for (var x = 0; x < S; x++) { var o = Out(x, y); Pixel(p, o.X, o.Y, hand.Input.AsSpan((y * S + x) * 3, 3)); }
        var found = hand.Run();
        Sure = found[1][0];
        var w = World = found[3]; Reach = 100 * Math.Sqrt(Math.Pow(w[12] - w[24], 2) + Math.Pow(w[13] - w[25], 2) + Math.Pow(w[14] - w[26], 2));
        var points = new PointD[21];
        for (var i = 0; i < 21; i++) points[i] = Out(found[0][i * 3], found[0][i * 3 + 1]);
        return points;
    }

    /// <summary>Where to look in the next picture: a turned square around the palm and the lower fingers, which stay put while the tips move.</summary>
    private static Look Around(PointD[] p)
    {
        double kx = ((p[5].X + p[13].X) / 2 + p[9].X) / 2, ky = ((p[5].Y + p[13].Y) / 2 + p[9].Y) / 2;
        var turn = Math.PI / 2 - Math.Atan2(-(ky - p[0].Y), kx - p[0].X);
        double co = Math.Cos(turn), si = Math.Sin(turn), x0 = 1e9, y0 = 1e9, x1 = -1e9, y1 = -1e9;
        foreach (var i in new[] { 0, 1, 2, 3, 5, 6, 9, 10, 13, 14, 17, 18 })
        {
            double x = co * p[i].X + si * p[i].Y, y = -si * p[i].X + co * p[i].Y;
            x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
        }
        var size = Math.Max(x1 - x0, y1 - y0);
        double mx = (x0 + x1) / 2, my = (y0 + y1) / 2 - 0.1 * size;
        return new(co * mx - si * my, si * mx + co * my, 2 * size, turn);
    }

    public void Dispose() { palm.Dispose(); hand.Dispose(); }
}
