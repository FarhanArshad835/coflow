using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using Coflow.Core;

namespace Coflow.App;

/// <summary>A request that is recorded: a picture after each step, saved as a GIF in Pictures\Coflow when it ends.</summary>
internal static class Film
{
    public const int Most = 150;

    /// <summary>In Pictures\Coflow; in a check, in the check's own folder.</summary>
    public static string NextPath() => Path.Combine(Settings.CheckFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Coflow", $"Coflow {DateTime.Now:yyyy-MM-dd HH.mm.ss}.gif");

    /// <summary>Writes the GIF on a thread of its own, which finishes it even when Coflow quits.</summary>
    public static void Start(IReadOnlyList<byte[]> jpegs, string path)
    {
        // Nothing that goes wrong here may end Coflow.
        var writer = new Thread(() => { try { Write(jpegs, path); } catch (Exception e) { Native.Log("film", e); } }) { IsBackground = false, Name = "film" };
        writer.Start();
    }

    /// <summary>Writes the pictures as one GIF, at most 960 wide, each shown for a second.</summary>
    public static void Write(IReadOnlyList<byte[]> jpegs, string path)
    {
        var frames = new List<byte[]>();
        foreach (var jpeg in jpegs)
        {
            using var source = new MemoryStream(jpeg);
            using var picture = new Bitmap(source);
            var scale = Math.Min(1.0, 960.0 / picture.Width);
            using var small = new Bitmap(picture, new System.Drawing.Size((int)(picture.Width * scale), (int)(picture.Height * scale)));
            using var one = new MemoryStream();
            small.Save(one, ImageFormat.Gif);
            frames.Add(one.ToArray());
        }
        if (frames.Count == 0) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, GifTimes.Join(frames, 100));
        AppLog.Info("film", $"{frames.Count} pictures, {new FileInfo(path).Length / 1024} KB");
    }
}
