namespace Compositor.Core;

public sealed record ProjectRangeReplacementResult(
    ProjectSnapshot Snapshot,
    Guid ReplacementLayerId,
    Guid NewAssetId,
    Guid ReplacedAssetId,
    IReadOnlyList<Guid> AddedLayerIds,
    IReadOnlyList<Guid> RemovedAssetIds);

/// <summary>Replaces a timeline video range while preserving editable layer placement.</summary>
public static class ProjectRangeReplacementLibrary
{
    public static ProjectRangeReplacementResult ReplaceVideoRange(
        ProjectSnapshot source,
        ProjectMediaAsset newAsset,
        string newMediaPath,
        Surface newPoster,
        int startFrame,
        int endFrame,
        int sourceStartFrame,
        Guid? targetLayerId = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(newAsset);
        ArgumentNullException.ThrowIfNull(newPoster);
        if (!newAsset.IsValid || !newAsset.HasVideo)
            throw new ArgumentException("The replacement must be a valid video media asset.", nameof(newAsset));
        if (string.IsNullOrWhiteSpace(newMediaPath))
            throw new ArgumentException("The replacement media path is required.", nameof(newMediaPath));
        if (source.Manifest.Timeline is not { } originalTimeline)
            throw new ArgumentException("The project has no timeline.", nameof(source));
        if (startFrame < 0 || endFrame <= startFrame || endFrame > originalTimeline.DurationFrames)
            throw new ArgumentOutOfRangeException(nameof(startFrame), "Choose a nonempty range inside the timeline.");
        if (sourceStartFrame < 0) throw new ArgumentOutOfRangeException(nameof(sourceStartFrame));
        if (source.Manifest.Media?.Any(asset => asset.Id == newAsset.Id) == true)
            throw new ArgumentException("The replacement asset ID already exists in the project.", nameof(newAsset));

        var manifest = ManifestJson.Deserialize(ManifestJson.Serialize(source.Manifest));
        var timeline = manifest.Timeline!;
        var media = manifest.Media ?? [];
        var candidates = timeline.Tracks
            .Where(track => track.Media is { AudioOnly: false } clip
                && media.FirstOrDefault(asset => asset.Id == clip.AssetId)?.HasVideo == true
                && track.InFrame <= startFrame && track.OutFrame >= endFrame)
            .Select(track => (Track: track, Order: manifest.Layers.FindIndex(layer => layer.Id == track.LayerId)))
            .Where(item => item.Order >= 0)
            .ToList();
        if (targetLayerId is { } requested)
            candidates = candidates.Where(item => item.Track.LayerId == requested).ToList();
        if (candidates.Count == 0)
            throw new ArgumentException("No single video clip covers the requested range.");
        var target = candidates.MaxBy(item => item.Order).Track;
        var originalClip = target.Media!;
        var originalLayer = manifest.Layers.Single(layer => layer.Id == target.LayerId);
        if (!source.Images.ContainsKey(originalLayer.Id))
            throw new ArgumentException("The target video layer has no poster image.", nameof(source));

        int fps = timeline.FramesPerSecond;
        long sourceTicks = (long)((Int128)sourceStartFrame * TimeSpan.TicksPerSecond / fps);
        long requiredTicks = (long)(((Int128)(endFrame - startFrame) * TimeSpan.TicksPerSecond + fps - 1) / fps);
        if (sourceTicks + requiredTicks > newAsset.DurationTicks)
            throw new ArgumentException("The replacement video is too short for the requested timeline range.");

        int originalIn = target.InFrame;
        int originalOut = target.OutFrame;
        int originalOffset = target.ContentOffsetFrames ?? 0;
        var addedLayerIds = new List<Guid>();
        var images = new Dictionary<Guid, Surface>(source.Images);
        var masks = new Dictionary<Guid, MaskSurface>(source.Masks);
        ProjectLayerRecord? beforeLayer = null;
        ProjectLayerRecord? afterLayer = null;
        LayerAnimationTrack? beforeTrack = null;
        LayerAnimationTrack? afterTrack = null;
        if (startFrame > originalIn)
        {
            beforeLayer = CloneLayer(manifest, originalLayer);
            beforeLayer.Name = UniqueLayerName(manifest, originalLayer.Name + " (before)");
            beforeTrack = target.Clone(beforeLayer.Id);
            beforeTrack.InFrame = originalIn;
            beforeTrack.OutFrame = startFrame;
            beforeTrack.ContentOffsetFrames = originalOffset;
            beforeTrack.Media = originalClip with
            {
                FadeInFrames = Math.Min(originalClip.FadeInFrames, startFrame - originalIn),
                FadeOutFrames = 0,
            };
            images[beforeLayer.Id] = source.Images[originalLayer.Id];
            if (source.Masks.TryGetValue(originalLayer.Id, out var beforeMask)) masks[beforeLayer.Id] = beforeMask;
            addedLayerIds.Add(beforeLayer.Id);
        }
        if (endFrame < originalOut)
        {
            afterLayer = CloneLayer(manifest, originalLayer);
            afterLayer.Name = UniqueLayerName(manifest, originalLayer.Name + " (after)");
            afterTrack = target.Clone(afterLayer.Id);
            afterTrack.InFrame = endFrame;
            afterTrack.OutFrame = originalOut;
            afterTrack.ContentOffsetFrames = originalOffset + endFrame - originalIn;
            afterTrack.Media = originalClip with
            {
                SourceInTicks = originalClip.SourceTicksAt(target, endFrame, fps),
                FadeInFrames = 0,
                FadeOutFrames = Math.Min(originalClip.FadeOutFrames, originalOut - endFrame),
            };
            images[afterLayer.Id] = source.Images[originalLayer.Id];
            if (source.Masks.TryGetValue(originalLayer.Id, out var afterMask)) masks[afterLayer.Id] = afterMask;
            addedLayerIds.Add(afterLayer.Id);
        }

        target.Media = originalClip with
        {
            AssetId = newAsset.Id,
            SourceInTicks = sourceTicks,
            Speed = 1,
            FadeInFrames = 0,
            FadeOutFrames = 0,
            AudioOnly = false,
        };
        target.InFrame = startFrame;
        target.OutFrame = endFrame;
        target.ContentOffsetFrames = originalOffset + startFrame - originalIn;
        if (beforeLayer is not null)
        {
            int index = manifest.Layers.FindIndex(layer => layer.Id == originalLayer.Id);
            manifest.Layers.Insert(index, beforeLayer);
        }
        if (afterLayer is not null)
        {
            int index = manifest.Layers.FindIndex(layer => layer.Id == originalLayer.Id);
            manifest.Layers.Insert(index + 1, afterLayer);
        }
        if (beforeTrack is not null) timeline.Tracks.Add(beforeTrack);
        if (afterTrack is not null) timeline.Tracks.Add(afterTrack);
        manifest.Media = [.. media, newAsset];
        manifest.ActiveLayerId = target.LayerId;
        manifest.Version = Math.Max(14, manifest.Version);

        images[target.LayerId] = newPoster;
        var mediaFiles = new Dictionary<Guid, string>(source.MediaFiles)
        {
            [newAsset.Id] = newMediaPath,
        };
        var removed = new List<Guid>();
        if (manifest.Media is not null && timeline.Tracks.All(track => track.Media?.AssetId != originalClip.AssetId))
        {
            manifest.Media.RemoveAll(asset => asset.Id == originalClip.AssetId);
            removed.Add(originalClip.AssetId);
        }
        ProjectValidator.Validate(manifest);
        var snapshot = new ProjectSnapshot
        {
            Manifest = manifest,
            Images = images,
            Masks = masks,
            MediaFiles = mediaFiles,
        };
        return new ProjectRangeReplacementResult(
            snapshot, target.LayerId, newAsset.Id, originalClip.AssetId, addedLayerIds, removed);
    }

    private static ProjectLayerRecord CloneLayer(ProjectManifest manifest, ProjectLayerRecord source)
    {
        var copy = source.CopyForAnimation();
        copy.Id = Guid.NewGuid();
        copy.ImageFile = ProjectValidator.Uuid(copy.Id) + ".png";
        if (copy.MaskFile is not null)
            copy.MaskFile = ProjectValidator.Uuid(copy.Id) + ".mask.png";
        copy.Name = UniqueLayerName(manifest, copy.Name);
        return copy;
    }

    private static string UniqueLayerName(ProjectManifest manifest, string preferred)
    {
        var names = manifest.Layers.Select(layer => layer.Name).ToHashSet(StringComparer.Ordinal);
        if (!names.Contains(preferred)) return preferred;
        for (int suffix = 2; ; suffix++)
        {
            string candidate = $"{preferred} {suffix}";
            if (!names.Contains(candidate)) return candidate;
        }
    }
}
