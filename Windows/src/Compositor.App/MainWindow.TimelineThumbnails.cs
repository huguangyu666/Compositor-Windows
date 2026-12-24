using Compositor.Core;
using Compositor.Media;
using Compositor.Renderer;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Dispatching;
using System.Runtime.CompilerServices;
using Windows.Foundation;
using Windows.Graphics.DirectX;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private const long TimelineThumbnailBudget = 16L * 1024 * 1024;
    private const int TimelineThumbnailRequestLimit = 96;
    private readonly record struct TimelineThumbnailKey(Guid Source, long Ticks, int Identity = 0, int Revision = 0);
    private sealed record TimelineThumbnailRequest(TimelineThumbnailKey Key, Surface? Still, ProjectMediaAsset? Asset = null, string? Path = null, ProjectSnapshot? Composition = null);
    private readonly Dictionary<TimelineThumbnailKey, (CanvasBitmap Bitmap, long Bytes, LinkedListNode<TimelineThumbnailKey> Node)> timelineThumbnails = [];
    private readonly LinkedList<TimelineThumbnailKey> timelineThumbnailRecent = [];
    private TimelineThumbnailKey[] timelineThumbnailPlan = [];
    private EditorDocument? timelineThumbnailOwner;
    private DispatcherQueueTimer? timelineThumbnailTimer;
    private CancellationTokenSource? timelineThumbnailCancellation;
    private long timelineThumbnailBytes;
    private bool timelineResourcesReady;

    private void ScheduleTimelineThumbnails()
    {
        if (windowClosed) return;
        if (!ReferenceEquals(timelineThumbnailOwner, document))
        { ClearTimelineThumbnails(); timelineThumbnailOwner = document; }
        if (!timelineVisible || Timeline is null)
        { timelineThumbnailTimer?.Stop(); timelineThumbnailCancellation?.Cancel(); timelineThumbnailPlan = []; return; }
        if (timelineThumbnailTimer is null)
        {
            timelineThumbnailTimer = DispatcherQueue.CreateTimer(); timelineThumbnailTimer.IsRepeating = false;
            timelineThumbnailTimer.Interval = TimeSpan.FromMilliseconds(80);
            timelineThumbnailTimer.Tick += (_, _) => PrepareTimelineThumbnails();
        }
        timelineThumbnailTimer.Stop(); timelineThumbnailTimer.Start();
    }

    private void ClearTimelineThumbnails()
    {
        timelineThumbnailTimer?.Stop();
        timelineThumbnailCancellation?.Cancel(); timelineThumbnailCancellation?.Dispose(); timelineThumbnailCancellation = null;
        foreach (var entry in timelineThumbnails.Values) entry.Bitmap.Dispose();
        timelineThumbnails.Clear(); timelineThumbnailRecent.Clear(); timelineThumbnailPlan = []; timelineThumbnailBytes = 0;
    }

    private static TimelineThumbnailKey TimelineStillKey(Guid layer, Surface source) => new(layer, -1, RuntimeHelpers.GetHashCode(source), source.Revision);
    private TimelineThumbnailKey TimelinePosterKey(ProjectLayerRecord layer, Surface? source) => source is not null ? TimelineStillKey(layer.Id, source)
        : new(layer.Id, -2, 0, compositionContentRevision);
    private static double TimelineTileWidth(Surface? still, ProjectMediaAsset? asset) => Math.Clamp(
        (TimelineDetailedTrackHeight - 36) * (asset is { HasVideo: true } ? asset.Width / (double)asset.Height : still is not null ? still.Width / (double)still.Height : 16d / 9), 54, 144);

    private long TimelineThumbnailTicks(LayerAnimationTrack track, ProjectMediaAsset asset, int clipIn, int tile, double tileWidth)
    {
        var media = track.Media!;
        int origin = timelineDrag is { Kind: "clip" } moving && moving.Layer == track.LayerId ? clipIn : track.InFrame;
        double frame = clipIn + tile * tileWidth / timelinePixelsPerFrame;
        double ticks = media.SourceInTicks + (frame - origin) * TimeSpan.TicksPerSecond / (Timeline?.FramesPerSecond ?? 24) * media.Speed;
        long sourceFrame = (long)Math.Floor(Math.Max(0, ticks) * asset.FrameRateNumerator / (TimeSpan.TicksPerSecond * (double)asset.FrameRateDenominator) + 1e-7);
        long quantized = (long)((Int128)sourceFrame * TimeSpan.TicksPerSecond * asset.FrameRateDenominator / asset.FrameRateNumerator);
        long interval = (long)Math.Ceiling(TimeSpan.TicksPerSecond * (double)asset.FrameRateDenominator / asset.FrameRateNumerator);
        return Math.Clamp(quantized, 0, Math.Max(0, asset.DurationTicks - interval));
    }

    private TimelineThumbnailRequest[] VisibleTimelineThumbnailRequests()
    {
        if (document is not { } owner || Timeline is not { } timeline || timelineCanvas.ActualWidth <= TimelineNamesWidth) return [];
        var snapshot = owner.Snapshot; var layers = TimelineRows;
        var tracks = timeline.Tracks.ToDictionary(track => track.LayerId);
        var assets = snapshot.Manifest.Media?.ToDictionary(asset => asset.Id);
        var posters = new List<TimelineThumbnailRequest>(); var frames = new List<TimelineThumbnailRequest>();
        bool compact = TimelineTracksAreCompact;
        int first = (int)timelineVertical.Value;
        int count = (int)Math.Ceiling((timelineCanvas.ActualHeight - TimelineRulerHeight) / TimelineTrackHeight + timelineVertical.Value - first);
        for (int row = first; row < Math.Min(layers.Count, first + count); row++)
        {
            var layer = layers[layers.Count - row - 1]; var track = tracks.GetValueOrDefault(layer.Id);
            var asset = track?.Media is { } clip ? assets?.GetValueOrDefault(clip.AssetId) : null;
            if (track?.Media is { AudioOnly: true } || asset is { HasVideo: false }) continue;
            int clipIn = track?.InFrame ?? 0, clipOut = track?.OutFrame ?? timeline.DurationFrames;
            if (TimelineX(clipOut) < TimelineNamesWidth || TimelineX(clipIn) > timelineCanvas.ActualWidth) continue;
            var source = snapshot.Images.GetValueOrDefault(layer.Id);
            if (source is not null) posters.Add(new(TimelineStillKey(layer.Id, source), source));
            else if (layer.IsGroupOrFalse)
            {
                var key = TimelinePosterKey(layer, null);
                posters.Add(new(key, null, Composition: timelineThumbnails.ContainsKey(key) ? null : CompositionPreview.Scope(snapshot, layer.Id)));
            }
            if (compact || asset is not { HasVideo: true } || track is null || !owner.MediaFiles.TryGetValue(asset.Id, out string? path)) continue;
            double tileWidth = TimelineTileWidth(source, asset), left = TimelineX(clipIn) + 2;
            int tile = Math.Max(0, (int)Math.Floor((TimelineNamesWidth - left) / tileWidth));
            for (; left + tile * tileWidth < Math.Min(TimelineX(clipOut) - 2, timelineCanvas.ActualWidth) && frames.Count < TimelineThumbnailRequestLimit; tile++)
                frames.Add(new(new(asset.Id, TimelineThumbnailTicks(track, asset, clipIn, tile, tileWidth)), null, asset, path));
        }
        return posters.Concat(frames).DistinctBy(request => request.Key).Take(TimelineThumbnailRequestLimit).ToArray();
    }

    private void PrepareTimelineThumbnails()
    {
        if (windowClosed || !timelineResourcesReady || !timelineVisible || document is not { } owner) return;
        var requests = VisibleTimelineThumbnailRequests(); var plan = requests.Select(request => request.Key).ToArray();
        if (timelineThumbnailPlan.SequenceEqual(plan)) return;
        timelineThumbnailCancellation?.Cancel(); timelineThumbnailCancellation?.Dispose();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(mediaLifetime.Token); var token = cancellation.Token;
        timelineThumbnailCancellation = cancellation; timelineThumbnailPlan = plan;
        var missing = requests.Where(request => !timelineThumbnails.ContainsKey(request.Key)).ToArray();
        _ = Task.Run(async () =>
        {
            MediaThumbnails? reader = null;
            try
            {
                foreach (var request in missing)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        Surface pixels;
                        if (request.Composition is { } composition)
                            pixels = CompositionPreview.Render(composition, MediaThumbnails.MaximumEdge);
                        else if (request.Still is { } source)
                        {
                            if (source.Revision != request.Key.Revision) continue;
                            pixels = CanvasThumbnail.Draw(source.Width, source.Height, MediaThumbnails.MaximumEdge / 2,
                                new LayerTransform { Size = new(source.Width, source.Height) }, source);
                            if (source.Revision != request.Key.Revision) continue;
                        }
                        else
                        {
                            reader ??= new(MediaTools);
                            pixels = await reader.ReadAsync(request.Asset!, request.Path!, request.Key.Ticks, token);
                        }
                        token.ThrowIfCancellationRequested();
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (windowClosed || token.IsCancellationRequested || !ReferenceEquals(document, owner)
                                || !ReferenceEquals(timelineThumbnailCancellation, cancellation)) return;
                            if (request.Still is { } still && still.Revision != request.Key.Revision) return;
                            PublishTimelineThumbnail(request.Key, pixels);
                        });
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) when (!token.IsCancellationRequested) { App.Log("Timeline thumbnail: " + ex.Message); }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception) when (token.IsCancellationRequested) { }
            finally { reader?.Dispose(); }
        });
    }

    private void PublishTimelineThumbnail(TimelineThumbnailKey key, Surface pixels)
    {
        if (timelineThumbnails.ContainsKey(key)) return;
        long bytes = (long)pixels.Width * pixels.Height * 4;
        if (bytes > TimelineThumbnailBudget) return;
        try
        {
            var bitmap = CanvasBitmap.CreateFromBytes(timelineCanvas, pixels.Pixels, pixels.Width, pixels.Height, DirectXPixelFormat.R8G8B8A8UIntNormalized, 96);
            while (timelineThumbnailBytes + bytes > TimelineThumbnailBudget && timelineThumbnailRecent.First is { } oldest)
            {
                while (oldest.Next is not null && timelineThumbnailPlan.Contains(oldest.Value)) oldest = oldest.Next;
                var entry = timelineThumbnails[oldest.Value]; entry.Bitmap.Dispose(); timelineThumbnailBytes -= entry.Bytes;
                timelineThumbnails.Remove(oldest.Value); timelineThumbnailRecent.Remove(oldest);
            }
            timelineThumbnails[key] = (bitmap, bytes, timelineThumbnailRecent.AddLast(key)); timelineThumbnailBytes += bytes;
            timelineCanvas.Invalidate();
        }
        catch (Exception ex) { App.Log("Timeline thumbnail upload: " + ex.Message); }
    }

    private CanvasBitmap? TimelineThumbnail(TimelineThumbnailKey key)
    {
        if (!timelineThumbnails.TryGetValue(key, out var cached)) return null;
        timelineThumbnailRecent.Remove(cached.Node); timelineThumbnailRecent.AddLast(cached.Node); return cached.Bitmap;
    }

    private void DrawTimelineFilmstrip(CanvasDrawingSession draw, ProjectLayerRecord layer, LayerAnimationTrack? track, ProjectMediaAsset? asset,
        int clipIn, int clipOut, double y, double width)
    {
        var source = document!.Snapshot.Images.GetValueOrDefault(layer.Id);
        var poster = TimelineThumbnail(TimelinePosterKey(layer, source));
        double left = TimelineX(clipIn) + 2, right = Math.Min(TimelineX(clipOut) - 2, width), tileWidth = TimelineTileWidth(source, asset);
        double top = y + 28, height = TimelineTrackHeight - 36;
        if (right <= Math.Max(left, TimelineNamesWidth)) return;
        using var crop = draw.CreateLayer(1, new Rect(Math.Max(left, TimelineNamesWidth), top, right - Math.Max(left, TimelineNamesWidth), height));
        draw.FillRectangle(new Rect(Math.Max(left, TimelineNamesWidth), top, right - Math.Max(left, TimelineNamesWidth), height), Tokens.SurfaceWindow);
        int tile = Math.Max(0, (int)Math.Floor((TimelineNamesWidth - left) / tileWidth));
        for (; left + tile * tileWidth < right; tile++)
        {
            double x = left + tile * tileWidth;
            var bitmap = asset is { HasVideo: true } && track?.Media is not null
                ? TimelineThumbnail(new(asset.Id, TimelineThumbnailTicks(track, asset, clipIn, tile, tileWidth))) ?? poster : poster;
            if (bitmap is not null)
            {
                double scale = Math.Min(tileWidth / bitmap.Size.Width, height / bitmap.Size.Height);
                var target = new Rect(x + (tileWidth - bitmap.Size.Width * scale) / 2, top + (height - bitmap.Size.Height * scale) / 2,
                    bitmap.Size.Width * scale, bitmap.Size.Height * scale);
                draw.DrawImage(bitmap, target, new Rect(0, 0, bitmap.Size.Width, bitmap.Size.Height));
            }
            draw.DrawLine((float)x, (float)top, (float)x, (float)(top + height), Tokens.BorderSubtle);
        }
    }
}
