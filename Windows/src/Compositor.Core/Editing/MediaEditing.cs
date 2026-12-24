namespace Compositor.Core;

public sealed partial class EditorDocument
{
    // Source locations survive Undo so a removed clip can be restored without copying media into history.
    private readonly Dictionary<Guid, string> mediaFiles = [];
    public IReadOnlyDictionary<Guid, string> MediaFiles => mediaFiles;

    /// <summary>Unlink an unused library source; retain its file location for Undo.</summary>
    public bool RemoveMediaAsset(Guid assetId)
    {
        if(ActiveTextDraft is not null||Snapshot.Manifest.Media?.Any(asset=>asset.Id==assetId)!=true
            ||Snapshot.Manifest.Timeline?.Tracks.Any(track=>track.Media?.AssetId==assetId)==true)return false;
        BeginChange(operation:"RemoveMediaAsset");
        var remaining=Snapshot.Manifest.Media.Where(asset=>asset.Id!=assetId).ToList();
        Snapshot.Manifest.Media=remaining.Count==0?null:remaining;
        EndChange();return true;
    }

    public ProjectLayerRecord? ImportMedia(ProjectMediaAsset asset, string sourcePath, Surface poster, int startFrame)
    {
        if (!asset.IsValid || ActiveTextDraft is not null || Snapshot.Manifest.Layers.Count >= Limits.MaxLayers
            || Snapshot.Manifest.Media?.Any(item => item.Id == asset.Id) == true || !Path.IsPathFullyQualified(sourcePath)) return null;
        var timeline = Snapshot.Manifest.Timeline?.Clone() ?? new ProjectTimeline();
        int count = Math.Max(1, (int)Math.Min(ProjectTimeline.MaxFrames, asset.DurationTicks * (decimal)timeline.FramesPerSecond / TimeSpan.TicksPerSecond));
        if (startFrame < 0 || (long)startFrame + count > ProjectTimeline.MaxFrames) return null;
        if (Snapshot.Manifest.Timeline is null) timeline.DurationFrames = startFrame + count;
        BeginChange(operation: "ImportMedia");
        mediaFiles[asset.Id] = sourcePath;
        var layer = CreateMediaLayer(asset, poster, startFrame, count, timeline);
        Snapshot.Manifest.Media = [.. Snapshot.Manifest.Media ?? [], asset];
        EndChange(); return layer;
    }

    public ProjectLayerRecord? AddMediaClip(Guid assetId, Surface poster, int startFrame)
    {
        var asset = Snapshot.Manifest.Media?.FirstOrDefault(item => item.Id == assetId);
        if (asset is null || ActiveTextDraft is not null || Snapshot.Manifest.Layers.Count >= Limits.MaxLayers) return null;
        var timeline = Snapshot.Manifest.Timeline?.Clone() ?? new ProjectTimeline();
        int count = Math.Max(1, (int)Math.Min(ProjectTimeline.MaxFrames, asset.DurationTicks * (decimal)timeline.FramesPerSecond / TimeSpan.TicksPerSecond));
        if (startFrame < 0 || (long)startFrame + count > ProjectTimeline.MaxFrames) return null;
        BeginChange(operation: "AddMediaClip"); var layer = CreateMediaLayer(asset, poster, startFrame, count, timeline);
        EndChange(); return layer;
    }

    private ProjectLayerRecord CreateMediaLayer(ProjectMediaAsset asset, Surface poster, int start, int count, ProjectTimeline timeline)
    {
        var manifest = Snapshot.Manifest; var id = Guid.NewGuid();
        double scale = asset.HasVideo ? Math.Min((double)manifest.Width / asset.Width, (double)manifest.Height / asset.Height) : 1;
        var size = asset.HasVideo ? new SizeD(asset.Width * scale, asset.Height * scale) : new SizeD(1, 1);
        var layer = new ProjectLayerRecord { Id = id, Name = UniqueName(asset.Name), IsVisible = true,
            ImageFile = ProjectValidator.Uuid(id) + ".png", Opacity = 1,
            Transform = new() { Origin = new((manifest.Width - size.Width) / 2, (manifest.Height - size.Height) / 2), Size = size } };
        manifest.Layers.Add(layer); manifest.ActiveLayerId = id; manifest.Version = Math.Max(14, manifest.Version);
        timeline.DurationFrames = Math.Max(timeline.DurationFrames, start + count);
        timeline.Tracks.Add(new() { LayerId = id, InFrame = start, OutFrame = start + count, ContentOffsetFrames = 0, Media = new() { AssetId = asset.Id } });
        manifest.Timeline = timeline;
        Snapshot = new() { Manifest = manifest, Images = new Dictionary<Guid, Surface>(Snapshot.Images) { [id] = poster }, Masks = Snapshot.Masks };
        return layer;
    }

    public ProjectLayerRecord? SplitMediaClip(Guid layerId, int frame)
    {
        if (Snapshot.Manifest.Timeline is not { } original || !CanEditLayer(layerId, LayerLocks.Position)
            || Snapshot.Manifest.Layers.Count >= Limits.MaxLayers) return null;
        var track = original.Tracks.FirstOrDefault(item => item.LayerId == layerId);
        if (track?.Media is not { } media || frame <= track.InFrame || frame >= track.OutFrame) return null;
        var duplicate = PrepareDuplication(Snapshot, [layerId]);
        if (duplicate is null) return null;
        var timeline = duplicate.Snapshot.Manifest.Timeline!;
        var left = timeline.Tracks.Single(item => item.LayerId == layerId);
        var right = timeline.Tracks.Single(item => item.LayerId == duplicate.Mapping[layerId]);
        right.ContentOffsetFrames = (track.ContentOffsetFrames ?? 0) + frame - track.InFrame;
        right.Media = media with { SourceInTicks = media.SourceTicksAt(track, frame, original.FramesPerSecond), FadeInFrames = 0,
            FadeOutFrames = Math.Min(media.FadeOutFrames, track.OutFrame - frame) };
        right.InFrame = frame; left.OutFrame = frame;
        left.Media = media with { FadeOutFrames = 0, FadeInFrames = Math.Min(media.FadeInFrames, frame - track.InFrame) };
        BeginChange(operation: "SplitMediaClip"); Snapshot = duplicate.Snapshot; EndChange();
        return Snapshot.Manifest.Layers.Single(item => item.Id == right.LayerId);
    }

    public bool SetMediaAudio(Guid layerId, double volume, bool muted, int fadeInFrames = 0, int fadeOutFrames = 0)
    {
        if (Snapshot.Manifest.Timeline is not { } original || !CanEditLayer(layerId, LayerLocks.None)) return false;
        var timeline = original.Clone(); var track = timeline.Tracks.FirstOrDefault(item => item.LayerId == layerId);
        if (track?.Media is not { } media) return false;
        track.Media = media with { Volume = volume, Muted = muted, FadeInFrames = fadeInFrames, FadeOutFrames = fadeOutFrames };
        return CommitTimeline(timeline, "MediaAudio");
    }

    public ProjectLayerRecord? DetachMediaAudio(Guid layerId, string? name = null)
    {
        if (ActiveTextDraft is not null || Snapshot.Manifest.Timeline is not { } original || !CanEditLayer(layerId, LayerLocks.None)
            || Snapshot.Manifest.Layers.Count >= Limits.MaxLayers) return null;
        var source = original.Tracks.FirstOrDefault(track => track.LayerId == layerId);
        if (source?.Media is not { AudioOnly: false, Muted: false } media
            || Snapshot.Manifest.Media?.FirstOrDefault(asset => asset.Id == media.AssetId) is not { HasVideo: true, HasAudio: true }) return null;
        var video = Snapshot.Manifest.Layers.Single(layer => layer.Id == layerId); var id = Guid.NewGuid();
        var layer = new ProjectLayerRecord { Id = id, Name = UniqueName(name ?? video.Name + " · Audio"), IsVisible = video.IsVisible,
            ImageFile = ProjectValidator.Uuid(id) + ".png", ParentId = video.ParentId,
            Transform = new() { Size = new(1, 1) } };
        var timeline = original.Clone();
        timeline.Tracks.Single(track => track.LayerId == layerId).Media = media with { Muted = true };
        timeline.Tracks.Add(new() { LayerId = id, InFrame = source.InFrame, OutFrame = source.OutFrame,
            ContentOffsetFrames = source.ContentOffsetFrames, Media = media with { AudioOnly = true } });
        BeginChange(operation: "DetachMediaAudio");
        var manifest = Snapshot.Manifest; manifest.Version = Math.Max(manifest.Version, 15); manifest.Timeline = timeline;
        manifest.Layers.Insert(manifest.Layers.IndexOf(video), layer); manifest.ActiveLayerId = id;
        Snapshot = new() { Manifest = manifest, Images = new Dictionary<Guid, Surface>(Snapshot.Images) { [id] = new Surface(1, 1) }, Masks = Snapshot.Masks };
        EndChange(); return layer;
    }

    private bool ValidMediaTimeline(ProjectTimeline? timeline) => timeline is null
        ? Snapshot.Manifest.Media is null || Snapshot.Manifest.Media.Count == 0
        : timeline.Tracks.All(track => track.Media is not { } media || Snapshot.Manifest.Media?.FirstOrDefault(asset => asset.Id == media.AssetId) is { } asset
            && media.IsValidFor(track, asset, timeline.FramesPerSecond));
}
