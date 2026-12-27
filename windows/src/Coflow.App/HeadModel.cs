using System.IO;
using Coflow.Core;

namespace Coflow.App;

/// <summary>
/// Finds the eyes, nose and corners of the mouth (YuNet, from OpenCV's model zoo). First in the whole picture, small; then
/// again close up, where the points are several times more exact. Pictures stay in memory. It cannot tell who somebody is.
/// </summary>
internal sealed class HeadModel : IDisposable
{
    private const int S = 320;
    private readonly Onnx net = new(Half(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "hand", "face.onnx"))), 1, 3, S, S);
    private (double X, double Y, double Size)? near;
    public double Sure { get; private set; }

    /// <summary>
    /// The file says its picture is 640 by 640, and ONNX Runtime holds it to that, though the model works at any size. At 320 it
    /// is four times faster. Only the stated size of the input changes ("dimension 640" becomes "dimension 320"), here in memory.
    /// </summary>
    private static byte[] Half(byte[] model)
    {
        ReadOnlySpan<byte> full = [0x0A, 0x03, 0x08, 0x80, 0x05]; var changed = 0;
        for (var from = 0; from < model.Length;)
        {
            var i = model.AsSpan(from).IndexOf(full); if (i < 0) break;
            (model[from + i + 3], model[from + i + 4]) = (0xC0, 0x02); changed++; from += i + full.Length;
        }
        if (changed != 2) throw new DiveError("The face model is not the one Coflow knows.");
        return model;
    }

    public PointD[]? Find(CameraPicture p)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (near is null)
            {
                if (Look(p, p.Width / 2.0, p.Height / 2.0, p.Width) is not { } rough) return null;
                near = Around(rough);
            }
            var (x, y, size) = near.Value;
            if (Look(p, x, y, size) is { } exact) { near = Around(exact); return exact; }
            near = null;
        }
        return null;
    }

    private static (double, double, double) Around(PointD[] f)
    {
        double x = f.Average(q => q.X), y = f.Average(q => q.Y), r = f.Max(q => Math.Max(Math.Abs(q.X - x), Math.Abs(q.Y - y)));
        return (x, y, Math.Max(90, r * 6.5));
    }

    private PointD[]? Look(CameraPicture p, double cx, double cy, double size)
    {
        double k = size / S; Span<float> c = stackalloc float[3]; var fine = k > 1.5; var input = net.Input; const int N = S * S;
        for (var y = 0; y < S; y++)
            for (var x = 0; x < S; x++)
            {
                float r = 0, g = 0, b = 0; var times = fine ? 4 : 1;
                for (var q = 0; q < times; q++) { HandModel.Pixel(p, cx + (x + (fine ? 0.25 + 0.5 * (q & 1) : 0.5) - S / 2) * k, cy + (y + (fine ? 0.25 + 0.5 * (q >> 1) : 0.5) - S / 2) * k, c); r += c[0]; g += c[1]; b += c[2]; }
                // This model wants blue first, from 0 to 255.
                var i = y * S + x; input[i] = b * 255 / times; input[N + i] = g * 255 / times; input[2 * N + i] = r * 255 / times;
            }
        var o = net.Run(); double best = 0; PointD[]? points = null;
        for (var level = 0; level < 3; level++)
        {
            int step = 8 << level, n = S / step; float[] cls = o[level], obj = o[3 + level], kps = o[9 + level];
            for (var i = 0; i < n * n; i++)
            {
                var s = Math.Sqrt(Math.Clamp(cls[i], 0, 1) * Math.Clamp(obj[i], 0, 1)); if (s <= best) continue;
                best = s; int gx = i % n, gy = i / n; points = new PointD[5];
                for (var q = 0; q < 5; q++) points[q] = new(cx + ((kps[i * 10 + q * 2] + gx) * step - S / 2) * k, cy + ((kps[i * 10 + q * 2 + 1] + gy) * step - S / 2) * k);
            }
        }
        Sure = best; if (best < 0.6 || points is null) return null;
        // Left before right, whichever way the picture was mirrored.
        return points[0].X <= points[1].X ? points : [points[1], points[0], points[2], points[4], points[3]];
    }

    public void Dispose() => net.Dispose();
}
