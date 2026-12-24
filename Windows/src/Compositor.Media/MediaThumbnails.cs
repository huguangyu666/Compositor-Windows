using Compositor.Core;

namespace Compositor.Media;

/// <summary>Small, cancellable source seeks on a decoder separate from playback.</summary>
public sealed class MediaThumbnails(FfmpegTools tools) : IDisposable
{
    public const int MaximumEdge = 192;
    private readonly VideoDecoder decoder = new(tools);

    public async Task<Surface> ReadAsync(ProjectMediaAsset asset, string path, long sourceTicks, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!asset.HasVideo || !asset.IsValid) throw new ArgumentException("A video source is required.", nameof(asset));
        long lastFrame = Math.Max(0, asset.DurationTicks - (long)Math.Ceiling(TimeSpan.TicksPerSecond * (double)asset.FrameRateDenominator / asset.FrameRateNumerator));
        var size = FfmpegMedia.PreviewSize(asset, MaximumEdge);
        try { return await decoder.ReadAsync(path, Math.Clamp(sourceTicks, 0, lastFrame), 24, 1, size.Width, size.Height, cancellation); }
        catch { decoder.Dispose(); throw; }
    }

    public void Dispose() => decoder.Dispose();
}
