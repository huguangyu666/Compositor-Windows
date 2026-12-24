using Compositor.Core;
using System.Globalization;
using System.Text.Json;

namespace Compositor.Media;

public sealed record ImportedMedia(ProjectMediaAsset Asset, string Path, Surface Poster);

public static class FfmpegMedia
{
    public static async Task<ImportedMedia> ImportAsync(FfmpegTools tools, string source, string stagingDirectory, CancellationToken cancellation)
    {
        source = System.IO.Path.GetFullPath(source);
        string extension = System.IO.Path.GetExtension(source).ToLowerInvariant();
        if (!ProjectMediaAsset.Extensions.Contains(extension)) throw new ArgumentException("Unsupported media file extension.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation); deadline.CancelAfter(TimeSpan.FromMinutes(5));
        string json = await tools.RunAsync(true, ["-v", "error", "-show_format", "-show_streams", "-of", "json", source], deadline.Token);
        using var probe = JsonDocument.Parse(json); var root = probe.RootElement;
        var streams = root.GetProperty("streams").EnumerateArray().ToArray();
        var video = streams.FirstOrDefault(stream => Text(stream, "codec_type") == "video" &&
            (!stream.TryGetProperty("disposition", out var disposition) || !disposition.TryGetProperty("attached_pic", out var attached) || attached.GetInt32() == 0));
        bool hasVideo = video.ValueKind == JsonValueKind.Object, audio = streams.Any(stream => Text(stream, "codec_type") == "audio");
        double duration = Number(root.GetProperty("format"), "duration");
        if (duration <= 0) duration = streams.Select(stream => Number(stream, "duration")).DefaultIfEmpty().Max();
        int width = hasVideo ? video.GetProperty("width").GetInt32() : 0, height = hasVideo ? video.GetProperty("height").GetInt32() : 0;
        if (hasVideo && video.TryGetProperty("side_data_list", out var side))
            foreach (var item in side.EnumerateArray())
                if (Math.Abs(Number(item, "rotation")) % 180 == 90) (width, height) = (height, width);
        var rate = (hasVideo ? Text(video, "avg_frame_rate") : "24/1").Split('/');
        int.TryParse(rate[0], out int numerator); int denominator = 1;
        if (rate.Length > 1) int.TryParse(rate[1], out denominator);
        var asset = new ProjectMediaAsset { Id = Guid.NewGuid(), Name = System.IO.Path.GetFileNameWithoutExtension(source), Extension = extension,
            DurationTicks = double.IsFinite(duration) && duration > 0 && duration <= 7 * 86400 ? (long)(duration * TimeSpan.TicksPerSecond) : 0,
            Width = width, Height = height, HasVideo = hasVideo, HasAudio = audio,
            FrameRateNumerator = numerator > 0 ? numerator : 24, FrameRateDenominator = denominator > 0 ? denominator : 1 };
        if (!asset.IsValid) throw new IOException("The file has no supported finite audio or video stream.");
        Directory.CreateDirectory(stagingDirectory); string path = System.IO.Path.Combine(stagingDirectory, asset.FileName);
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, FileOptions.Asynchronous))
                await input.CopyToAsync(output, deadline.Token);
            Surface poster = new(1, 1);
            if (hasVideo)
            {
                using var decoder = new VideoDecoder(tools);
                var size = PreviewSize(asset, 640);
                poster = await decoder.ReadAsync(path, 0, 24, 1, size.Width, size.Height, deadline.Token);
            }
            return new(asset, path, poster);
        }
        catch { if (File.Exists(path)) File.Delete(path); throw; }
    }

    public static (int Width, int Height) PreviewSize(ProjectMediaAsset asset, int maximumEdge)
    {
        double scale = Math.Min(1, maximumEdge / (double)Math.Max(asset.Width, asset.Height));
        return (Math.Max(1, (int)Math.Round(asset.Width * scale)), Math.Max(1, (int)Math.Round(asset.Height * scale)));
    }
    private static string Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) ? value.ToString() : "";
    private static double Number(JsonElement element, string name) => double.TryParse(Text(element, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
}
