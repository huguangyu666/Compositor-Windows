using Compositor.Core;

namespace Compositor.Media;

/// <summary>Serial decoder owner with a byte-bounded LRU shared by visible clips of the same source.</summary>
public sealed class MediaFrameProvider(FfmpegTools tools, long byteBudget = 128L * 1024 * 1024) : IDisposable
{
    private readonly SemaphoreSlim gate = new(1);
    private readonly Dictionary<string, (VideoDecoder Decoder, long Used)> decoders = [];
    private readonly Dictionary<string, (Surface Frame, LinkedListNode<string> Node)> cache = [];
    private readonly LinkedList<string> recent = [];
    private long stamp;
    public long ByteBudget { get; } = Math.Max(0, byteBudget);
    public long CachedBytes { get; private set; }
    public int ProcessStarts { get; private set; }

    public async Task<ProjectSnapshot> EvaluateAsync(ProjectSnapshot source, int frame, int maximumEdge, CancellationToken cancellation)
    {
        return await ResolveAsync(source, AnimationEvaluator.Evaluate(source, frame), frame, maximumEdge, cancellation);
    }

    public Task<ProjectSnapshot> DecodeSourcesAsync(ProjectSnapshot source, int frame, CancellationToken cancellation) =>
        ResolveAsync(source, source, frame, Limits.MaxSide, cancellation);

    private async Task<ProjectSnapshot> ResolveAsync(ProjectSnapshot source, ProjectSnapshot evaluated,
        int frame, int maximumEdge, CancellationToken cancellation)
    {
        if (source.Manifest.Media is not { Count: > 0 } assets || source.Manifest.Timeline is not { } timeline) return evaluated;
        await gate.WaitAsync(cancellation);
        try
        {
            Dictionary<Guid, Surface>? images = null;
            var currentFrames = new Dictionary<string, Surface>();
            var visible = evaluated.Manifest.Layers.Where(layer => layer.IsVisible).Select(layer => layer.Id).ToHashSet();
            foreach (var track in timeline.Tracks)
            {
                if (track.Media is not { AudioOnly: false } clip || frame < track.InFrame || frame >= track.OutFrame
                    || !visible.Contains(track.LayerId)) continue;
                var asset = assets.Single(asset => asset.Id == clip.AssetId);
                if (!asset.HasVideo) continue;
                if (!source.MediaFiles.TryGetValue(asset.Id, out var path)) throw new FileNotFoundException("Media source is unavailable: " + asset.Name);
                var file = new FileInfo(path);
                string sourceKey = $"{path}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
                var size = FfmpegMedia.PreviewSize(asset, maximumEdge);
                long ticks = clip.SourceTicksAt(track, frame, timeline.FramesPerSecond);
                string key = $"{sourceKey}|{ticks}|{timeline.FramesPerSecond}|{clip.Speed:R}|{size.Width}|{size.Height}";
                Surface pixels;
                if (currentFrames.TryGetValue(key, out var shared)) pixels = shared;
                else if (cache.TryGetValue(key, out var cached))
                { pixels = cached.Frame; recent.Remove(cached.Node); recent.AddLast(cached.Node); }
                else
                {
                    if (!decoders.TryGetValue(sourceKey, out var entry))
                    {
                        if (decoders.Count >= 4)
                        { var oldest = decoders.MinBy(pair => pair.Value.Used); oldest.Value.Decoder.Dispose(); decoders.Remove(oldest.Key); }
                        entry = (new VideoDecoder(tools), 0);
                    }
                    decoders[sourceKey] = (entry.Decoder, ++stamp);
                    int starts = entry.Decoder.ProcessStarts;
                    pixels = await entry.Decoder.ReadAsync(path, ticks, timeline.FramesPerSecond, clip.Speed, size.Width, size.Height, cancellation);
                    ProcessStarts += entry.Decoder.ProcessStarts - starts;
                    long bytes = pixels.Pixels.LongLength;
                    while (CachedBytes + bytes > ByteBudget && recent.First is { } oldest)
                    { CachedBytes -= cache[oldest.Value].Frame.Pixels.LongLength; cache.Remove(oldest.Value); recent.RemoveFirst(); }
                    if (bytes <= ByteBudget) { var node = recent.AddLast(key); cache[key] = (pixels, node); CachedBytes += bytes; }
                }
                currentFrames[key] = pixels;
                images ??= new(evaluated.Images); images[track.LayerId] = pixels;
                foreach (var echo in evaluated.Manifest.Layers.Where(layer => layer.AnimationSourceId == track.LayerId))
                    images[echo.Id] = pixels;
            }
            return images is null ? evaluated : new() { Manifest = evaluated.Manifest, Images = images, Masks = evaluated.Masks, MediaFiles = source.MediaFiles };
        }
        finally { gate.Release(); }
    }

    public void Dispose()
    {
        gate.Wait();
        try { foreach (var entry in decoders.Values) entry.Decoder.Dispose(); decoders.Clear(); cache.Clear(); recent.Clear(); CachedBytes = 0; }
        finally { gate.Release(); }
    }
}
