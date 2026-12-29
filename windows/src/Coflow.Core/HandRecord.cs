using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Coflow.Core;

/// <summary>One camera picture as the recorder keeps it: where the points of the hand were. Never the picture.</summary>
public readonly record struct HandShot(double Time, double LateMs, PointD At, HandPlace Place, bool Armed, bool Holding, bool Cut, double Width, double Height, double Sure, IReadOnlyList<PointD>? Points, float[]? World);

/// <summary>
/// Keeps what the hand mouse saw and did, so it can be improved with its owner's real movements. Only when they turned it on.
/// No pictures, no sound, no names of windows and not which keys were pressed. Files older than a week go by themselves.
/// Lines: # what it ran with, p a picture with a hand, n a picture without one, a something it did, o the real mouse or a key took over.
/// </summary>
public sealed class HandRecord : IDisposable
{
    public const int Days = 7; public const long Most = 300_000_000; private const string Names = "hand-*.csv.gz"; private const double Part = 1800;
    private readonly BlockingCollection<Func<string>> lines = new(3000); private readonly string folder; private readonly Func<string> about; private readonly Action<Exception>? failed; private readonly Thread writer;
    private double seen = double.MinValue;

    /// <param name="about">What it runs with: the first line of every file. Asked on the writer's own thread.</param>
    public HandRecord(string folder, Func<string> about, Action<Exception>? failed = null)
    {
        this.folder = folder; this.about = about; this.failed = failed;
        writer = new Thread(Write) { IsBackground = true, Name = "Hand recorder", Priority = ThreadPriority.BelowNormal }; writer.Start();
    }

    /// <summary>From the camera's thread, so it only hands over. When the disk is too slow a line is lost, never a movement.</summary>
    public void Picture(HandShot s)
    {
        if (s.Points is not null) seen = s.Time;
        // An empty chair is not worth keeping: only how the hand left.
        else if (s.Time - seen > 1.5) return;
        var world = s.World?.ToArray(); Add(() => Text(s, world));
    }

    public void Act(double time, HandAct a, HandPlace place, bool sent) => Add(() => string.Create(CultureInfo.InvariantCulture, $"a,{time:0.0000},{a.Kind},{a.At.X:0},{a.At.Y:0},{a.Wheel},{(int)place},{(sent ? 1 : 0)}"));

    /// <summary>The owner's real mouse or keyboard took the pointer from the hand. Which key it was is not kept.</summary>
    public void Owner(double time, bool moved) => Add(() => string.Create(CultureInfo.InvariantCulture, $"o,{time:0.0000},{(moved ? "moved" : "used")}"));

    private void Add(Func<string> line) { try { lines.TryAdd(line); } catch (InvalidOperationException) { } }

    private static string Text(HandShot s, float[]? world)
    {
        var c = CultureInfo.InvariantCulture; if (s.Points is null) return string.Create(c, $"n,{s.Time:0.0000}");
        var b = new StringBuilder(700); b.Append(c, $"p,{s.Time:0.0000},{s.LateMs:0},{(s.Armed ? 1 : 0) + (s.Holding ? 2 : 0) + (s.Cut ? 4 : 0)},{s.At.X:0},{s.At.Y:0},{(int)s.Place},{s.Width:0},{s.Height:0},{s.Sure:0.00}");
        foreach (var p in s.Points) b.Append(c, $",{p.X:0.00},{p.Y:0.00}");
        foreach (var w in world ?? []) b.Append(c, $",{w:0.0000}");
        return b.ToString();
    }

    private void Write()
    {
        StreamWriter? to = null; long began = 0, flushed = 0; var fresh = false;
        try
        {
            while (true)
            {
                var got = lines.TryTake(out var line, 1000); var now = Environment.TickCount64;
                if (got)
                {
                    if (to is null) { Clean(folder, DateTime.UtcNow); to = Open(); began = flushed = now; to.WriteLine("# " + about()); }
                    to.WriteLine(line!()); fresh = true;
                }
                else if (lines.IsCompleted) return;
                // Often enough that a crash costs two seconds, seldom enough that the files stay small.
                if (to is not null && fresh && now - flushed > 2000) { to.Flush(); to.BaseStream.Flush(); flushed = now; fresh = false; }
                if (to is not null && now - began > Part * 1000) { to.Dispose(); to = null; }
            }
        }
        catch (Exception e) { failed?.Invoke(e); }
        finally { try { to?.Dispose(); } catch (IOException) { } }
    }

    private StreamWriter Open()
    {
        Directory.CreateDirectory(folder);
        var file = new FileStream(Path.Combine(folder, $"hand-{DateTime.Now:yyyyMMdd-HHmmss-fff}.csv.gz"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        return new StreamWriter(new GZipStream(file, CompressionLevel.Optimal), new UTF8Encoding(false), 1 << 14);
    }

    /// <summary>Deletes recordings older than a week, and the oldest when there are too many. Touches no other file. Says how many went.</summary>
    public static int Clean(string folder, DateTime utcNow, int days = Days, long most = Most)
    {
        if (!Directory.Exists(folder)) return 0; long sum = 0; var gone = 0;
        foreach (var f in new DirectoryInfo(folder).GetFiles(Names).OrderByDescending(f => f.LastWriteTimeUtc))
        {
            if ((utcNow - f.LastWriteTimeUtc).TotalDays < days && (sum += f.Length) <= most) continue;
            try { f.Delete(); gone++; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return gone;
    }

    /// <summary>The lines of one file. A file that is still being written, or was cut off, gives what is there.</summary>
    public static List<string> Read(string path)
    {
        var all = new List<string>();
        try
        {
            using var r = new StreamReader(new GZipStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), CompressionMode.Decompress));
            while (r.ReadLine() is { } line) all.Add(line);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { }
        return all;
    }

    public void Dispose() { lines.CompleteAdding(); if (Thread.CurrentThread != writer) writer.Join(2000); }
}
