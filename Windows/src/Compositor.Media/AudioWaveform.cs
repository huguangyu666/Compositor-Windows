namespace Compositor.Media;

/// <summary>A bounded source overview. PCM is streamed and discarded after reducing each bin.</summary>
public static class AudioWaveform
{
    public static async Task<float[]> ReadAsync(FfmpegTools tools, string path, TimeSpan duration, int count, CancellationToken cancellation)
    {
        if (count is < 16 or > 8192 || duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(count));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation); deadline.CancelAfter(TimeSpan.FromMinutes(2));
        using var process = tools.Start(false, ["-nostdin", "-v", "error", "-threads", "1", "-i", path, "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "8000", "-f", "f32le", "pipe:1"]);
        using var stop = deadline.Token.Register(() => FfmpegTools.Kill(process));
        var error = FfmpegTools.ReadBoundedAsync(process.StandardError, 4096);
        var peaks = new float[count]; var bytes = new byte[8192]; int carried = 0; long sample = 0;
        double samplesPerBin = Math.Max(1, duration.TotalSeconds * 8000 / count);
        while (true)
        {
            int read = await process.StandardOutput.BaseStream.ReadAsync(bytes.AsMemory(carried), deadline.Token);
            if (read == 0) break;
            int available = read + carried, complete = available - available % 4;
            for (int i = 0; i < complete; i += 4, sample++)
            {
                int bin = Math.Min(count - 1, (int)(sample / samplesPerBin));
                float value = Math.Abs(BitConverter.ToSingle(bytes, i));
                if (float.IsFinite(value)) peaks[bin] = Math.Max(peaks[bin], Math.Min(1, value));
            }
            carried = available - complete; if (carried > 0) bytes.AsSpan(complete, carried).CopyTo(bytes);
        }
        await process.WaitForExitAsync(deadline.Token);
        if (process.ExitCode != 0) throw new IOException("Audio overview failed: " + await error);
        return peaks;
    }
}
