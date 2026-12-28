using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Coflow.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace Coflow.App;

/// <summary>The newest camera picture, in memory only. Nothing is saved or sent. A picture nobody took in time is dropped, never queued.</summary>
internal sealed class HandCamera : IAsyncDisposable
{
    private MediaCapture? capture; private MediaFrameReader? reader;
    private readonly AutoResetEvent arrived = new(false);
    private readonly object door = new();
    private byte[] back = [], front = [];
    private int width, height; private double time; private bool fresh;

    public string Name { get; private set; } = "";
    /// <summary>What it sends, as text.</summary>
    public string Format { get; private set; } = "";
    private readonly string? wanted;
    /// <summary>Part of a camera's name, or null for the first one Windows knows.</summary>
    public HandCamera(string? wanted = null) => this.wanted = wanted;

    /// <summary>Every camera that gives a colour picture.</summary>
    public static async Task<IReadOnlyList<string>> Names() => (await MediaFrameSourceGroup.FindAllAsync()).Where(g => g.SourceInfos.Any(i => i.SourceKind == MediaFrameSourceKind.Color)).Select(g => g.DisplayName).ToList();
    /// <summary>Why the camera stopped by itself: unplugged, or taken by another app.</summary>
    public string? Broke { get; private set; }

    /// <summary>For checks: 1, it sends nothing, as with the lid closed; 2, it does not open.</summary>
    internal static volatile int Broken;

    public static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public async Task Open()
    {
        if (Broken == 2) throw new InvalidOperationException("does not open");
        var groups = await MediaFrameSourceGroup.FindAllAsync();
        var colour = groups.Where(g => g.SourceInfos.Any(i => i.SourceKind == MediaFrameSourceKind.Color)).ToList();
        var group = (wanted is null ? colour.FirstOrDefault() : colour.FirstOrDefault(g => g.DisplayName.Contains(wanted, StringComparison.OrdinalIgnoreCase)))
            ?? throw new DiveError(wanted is null ? "No camera was found." : $"The camera {wanted} is not there. Is it connected, and is its app open?");
        Name = group.DisplayName;
        // Alone we may choose the fastest format. If a video call has the camera, share it as it is.
        foreach (var mode in new[] { MediaCaptureSharingMode.ExclusiveControl, MediaCaptureSharingMode.SharedReadOnly })
        {
            capture = new MediaCapture();
            try
            {
                await capture.InitializeAsync(new MediaCaptureInitializationSettings { SourceGroup = group, SharingMode = mode, MemoryPreference = MediaCaptureMemoryPreference.Cpu, StreamingCaptureMode = StreamingCaptureMode.Video });
                var source = capture.FrameSources.Values.First(s => s.Info.SourceKind == MediaFrameSourceKind.Color);
                if (mode == MediaCaptureSharingMode.ExclusiveControl)
                {
                    static double Rate(MediaFrameFormat f) => (double)f.FrameRate.Numerator / Math.Max(1, f.FrameRate.Denominator);
                    var best = source.SupportedFormats.Where(f => f.VideoFormat.Height is >= 480 and <= 1080 && Rate(f) >= 24)
                        .OrderByDescending(f => Math.Min(60, Math.Round(Rate(f)))).ThenBy(f => Math.Abs((int)f.VideoFormat.Height - 720)).ThenBy(f => f.Subtype == "NV12" ? 0 : 1).FirstOrDefault();
                    // A phone's app may offer nothing but its own size.
                    best ??= source.SupportedFormats.OrderByDescending(f => Math.Min(60, Math.Round(Rate(f)))).ThenBy(f => f.VideoFormat.Height).FirstOrDefault();
                    if (best is not null) await source.SetFormatAsync(best);
                    Format = string.Join("; ", source.SupportedFormats.Select(f => $"{f.VideoFormat.Width}x{f.VideoFormat.Height} {f.Subtype} {Rate(f):0}").Distinct()) + (best is null ? "" : $" -> {best.VideoFormat.Width}x{best.VideoFormat.Height} {best.Subtype} {Rate(best):0}");
                }
                reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Nv12);
                reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
                reader.FrameArrived += Arrived;
                capture.Failed += (_, e) => { Broke = e.Message; arrived.Set(); };
                if (await reader.StartAsync() != MediaFrameReaderStartStatus.Success) throw new DiveError("The camera did not start.");
                return;
            }
            catch (UnauthorizedAccessException) { await Close(); throw new DiveError("Windows does not let apps use the camera. Turn it on under Settings, Privacy & security, Camera."); }
            catch (Exception) when (mode == MediaCaptureSharingMode.ExclusiveControl) { await Close(); }
            catch { await Close(); throw; }
        }
    }

    private void Arrived(MediaFrameReader r, MediaFrameArrivedEventArgs e)
    {
        try
        {
            using var frame = r.TryAcquireLatestFrame();
            using var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (bitmap is null || bitmap.BitmapPixelFormat != BitmapPixelFormat.Nv12) return;
            var need = bitmap.PixelWidth * bitmap.PixelHeight * 3 / 2;
            lock (door)
            {
                if (back.Length != need) back = new byte[need];
                bitmap.CopyToBuffer(back.AsBuffer());
                (width, height, fresh) = (bitmap.PixelWidth, bitmap.PixelHeight, true);
                time = frame!.SystemRelativeTime?.TotalSeconds ?? Now;
            }
            arrived.Set();
        }
        catch (Exception x) { Native.Log("hand camera", x); }
    }

    /// <summary>The newest picture, or null when none came in time. It is valid until the next call.</summary>
    public CameraPicture? Next(int ms)
    {
        if (!arrived.WaitOne(ms) || Broken != 0) return null;
        lock (door)
        {
            if (!fresh) return null;
            fresh = false; (front, back) = (back, front);
            return new(front, width, height, time);
        }
    }

    private async Task Close()
    {
        if (reader is { } r) { reader = null; r.FrameArrived -= Arrived; try { await r.StopAsync(); } catch (Exception) { } r.Dispose(); }
        capture?.Dispose(); capture = null;
    }

    public async ValueTask DisposeAsync() => await Close();
}
