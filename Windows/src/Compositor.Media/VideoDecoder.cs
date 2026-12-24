using Compositor.Core;
using System.Diagnostics;

namespace Compositor.Media;

/// <summary>One sequential raw-frame pipe. A distant seek restarts at its requested source timestamp.</summary>
internal sealed class VideoDecoder(FfmpegTools tools) : IDisposable
{
    private Process? process;
    private Task<string>? error;
    private string? key;
    private long firstTicks;
    private int nextIndex;
    public int ProcessStarts { get; private set; }

    public async Task<Surface> ReadAsync(string path, long ticks, int fps, double speed, int width, int height, CancellationToken cancellation)
    {
        string nextKey = $"{path}|{fps}|{speed:R}|{width}|{height}";
        int index = (int)Math.Round((ticks - firstTicks) * (double)fps / TimeSpan.TicksPerSecond / speed);
        if (key != nextKey || process is null || index < nextIndex || index - nextIndex > 8)
        {
            Dispose(); key = nextKey; firstTicks = ticks; nextIndex = index = 0;
            long speedUnits = (long)Math.Round(speed * 1_000_000);
            process = tools.Start(false, ["-nostdin", "-hide_banner", "-loglevel", "error", "-threads", "2", "-ss", FfmpegTools.Seconds(ticks),
                "-i", path, "-map", "0:v:0", "-an", "-sn", "-dn", "-vf", $"fps={fps * 1_000_000L}/{speedUnits},scale={width}:{height}:flags=bilinear",
                "-threads", "2", "-pix_fmt", "rgba", "-f", "rawvideo", "pipe:1"]);
            error = FfmpegTools.ReadBoundedAsync(process.StandardError, 65_536); ProcessStarts++;
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation); deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var stop = deadline.Token.Register(() => { if (process is { } running) FfmpegTools.Kill(running); });
        var frame = new Surface(width, height);
        try
        {
            do { await process.StandardOutput.BaseStream.ReadExactlyAsync(frame.Pixels, deadline.Token); } while (nextIndex++ < index);
        }
        catch (EndOfStreamException)
        {
            string diagnostic = error is not null ? await error : ""; Dispose();
            throw new IOException("Video ended before the requested frame. " + diagnostic);
        }
        for (int i = 0; i < frame.Pixels.Length; i += 4)
        {
            int alpha = frame.Pixels[i + 3]; if (alpha == 255) continue;
            frame.Pixels[i] = (byte)((frame.Pixels[i] * alpha + 127) / 255);
            frame.Pixels[i + 1] = (byte)((frame.Pixels[i + 1] * alpha + 127) / 255);
            frame.Pixels[i + 2] = (byte)((frame.Pixels[i + 2] * alpha + 127) / 255);
        }
        return frame;
    }

    public void Dispose()
    {
        if (process is { } running) { FfmpegTools.Kill(running); running.Dispose(); }
        process = null; key = null;
    }
}
