using System.Diagnostics;
using System.Globalization;

namespace Compositor.Media;

public sealed record FfmpegTools(string Ffmpeg, string Ffprobe)
{
    public static FfmpegTools Find()
    {
        string? explicitPath = Environment.GetEnvironmentVariable("FRAMESTAGE_FFMPEG");
        var directories = new[] { Path.Combine(AppContext.BaseDirectory, "MediaTools"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vcut", "bin") }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        var candidates = (explicitPath is null ? Enumerable.Empty<string>() : [explicitPath])
            .Concat(directories.Where(Directory.Exists).Select(path => Path.Combine(path, "ffmpeg.exe")));
        foreach (var path in candidates)
        {
            string probe = Environment.GetEnvironmentVariable("FRAMESTAGE_FFPROBE") ?? Path.Combine(Path.GetDirectoryName(path)!, "ffprobe.exe");
            if (File.Exists(path) && File.Exists(probe)) return new(Path.GetFullPath(path), Path.GetFullPath(probe));
        }
        throw new FileNotFoundException("FFmpeg and FFprobe are required. Put them in MediaTools next to the app, or set FRAMESTAGE_FFMPEG and FRAMESTAGE_FFPROBE.");
    }

    internal Process Start(bool probe, IEnumerable<string> arguments, bool input = false)
    {
        var start = new ProcessStartInfo(probe ? Ffprobe : Ffmpeg)
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = input, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8 };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new IOException("Could not start the media engine.");
    }

    public async Task<string> RunAsync(bool probe, IEnumerable<string> arguments, CancellationToken cancellation)
    {
        using var process = Start(probe, arguments);
        using var stop = cancellation.Register(() => Kill(process));
        var output = ReadBoundedAsync(process.StandardOutput, 1_048_576);
        var error = ReadBoundedAsync(process.StandardError, 65_536);
        await process.WaitForExitAsync(cancellation);
        string text = await output, diagnostic = await error;
        if (process.ExitCode != 0) throw new IOException("Media engine: " + diagnostic);
        return text;
    }

    internal static async Task<string> ReadBoundedAsync(StreamReader reader, int capacity)
    {
        var text = new System.Text.StringBuilder(); var buffer = new char[2048]; int count;
        while ((count = await reader.ReadAsync(buffer)) > 0)
            if (text.Length < capacity) text.Append(buffer, 0, Math.Min(count, capacity - text.Length));
        return text.ToString();
    }
    internal static void Kill(Process process)
    { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } }
    internal static string Seconds(long ticks) => (ticks / (decimal)TimeSpan.TicksPerSecond).ToString("0.0000000", CultureInfo.InvariantCulture);
}
