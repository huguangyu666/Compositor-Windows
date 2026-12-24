using System.Text.Json;

namespace Compositor.Core;

public sealed partial class EditorDocument
{
    /// <summary>Place an independent, editable copy of an entire source timeline into this document.</summary>
    public AutomationEdit PrepareShotInsert(EditorDocument source, string name, int startFrame, Guid? replaceGroup, out Guid shotId)
    {
        var input = source.Snapshot.Manifest;
        var sequence = input.Timeline ?? throw new ArgumentException("The source project needs a timeline.");
        var destination = Snapshot.Manifest;
        long end = (long)startFrame + sequence.DurationFrames;
        if (input.DocumentId == destination.DocumentId || input.Width != destination.Width || input.Height != destination.Height
            || startFrame < 0 || end > ProjectTimeline.MaxFrames || input.Layers.Count == 0
            || string.IsNullOrWhiteSpace(name) || name.Length > 4096
            || destination.Timeline is { } existing && existing.FramesPerSecond != sequence.FramesPerSecond)
            throw new ArgumentException("Choose a separate shot project with the same canvas size and frame rate, and a valid placement.");

        Guid inserted = Guid.Empty;
        var edit = PrepareAutomation(draft =>
        {
            var manifest = draft.Snapshot.Manifest;
            int? insertionIndex = null;
            if (replaceGroup is { } oldId)
            {
                var oldGroup = draft.Find(oldId);
                var oldTrack = manifest.Timeline?.Tracks.FirstOrDefault(track => track.LayerId == oldId);
                if (oldGroup is not { IsGroupOrFalse: true, ParentId: null } || oldTrack is null
                    || oldTrack.InFrame != startFrame || oldTrack.OutFrame != end)
                    throw new ArgumentException("Replacement requires a top-level shot group covering the same frame range.");
                var removed = draft.Descendants(oldId);
                if (manifest.Layers.Any(layer => !removed.Contains(layer.Id) && layer.MaskSourceId is { } mask && removed.Contains(mask))
                    || manifest.Timeline!.Tracks.Any(track => !removed.Contains(track.LayerId)
                        && ((track.PinAttachment is { } pin && removed.Contains(pin.TargetLayerId))
                            || (track.Constraint?.TargetLayerId is { } target && removed.Contains(target)))))
                    throw new ArgumentException("Layers outside this shot depend on it.");
                int groupIndex = manifest.Layers.FindIndex(layer => layer.Id == oldId);
                insertionIndex = manifest.Layers.Take(groupIndex).Count(layer => !removed.Contains(layer.Id));
                var shotSources = manifest.Timeline.Tracks.Where(track => removed.Contains(track.LayerId) && track.Media is not null)
                    .Select(track => track.Media!.AssetId).Distinct().ToArray();
                if (!draft.DeleteLayers([oldId])) throw new ArgumentException("The shot group is protected.");
                manifest = draft.Snapshot.Manifest;
                foreach (var id in shotSources) draft.RemoveMediaAsset(id);
            }

            var roots = input.Layers.Where(layer => layer.ParentId is null).Select(layer => layer.Id).ToArray();
            manifest.Version = Math.Max(manifest.Version, input.Version);
            var map = draft.ImportLayersFrom(source, roots, dropCenter: null, preservePlacement: true)
                ?? throw new ArgumentException("The shot exceeds the document layer or pixel budget.");
            var folder = draft.GroupLayers(roots.Select(id => map[id])) ?? throw new ArgumentException("The shot cannot be grouped.");
            inserted = folder.Id;
            folder.Name = draft.UniqueName(name);
            manifest = draft.Snapshot.Manifest;

            var timeline = manifest.Timeline ?? new ProjectTimeline
                { FramesPerSecond = sequence.FramesPerSecond, Loop = false, DurationFrames = (int)end };
            timeline.DurationFrames = Math.Max(timeline.DurationFrames, (int)end);
            timeline.Tracks.Add(new() { LayerId = folder.Id, InFrame = startFrame, OutFrame = (int)end });
            var sources = new Dictionary<Guid, Guid>();
            foreach (var asset in input.Media ?? [])
            {
                var copied = asset with { Id = Guid.NewGuid() };
                sources.Add(asset.Id, copied.Id);
                draft.mediaFiles.Add(copied.Id, source.MediaFiles[asset.Id]);
                (manifest.Media ??= []).Add(copied);
            }
            var tracks = sequence.Tracks.ToDictionary(track => track.LayerId);
            foreach (var layer in input.Layers)
            {
                if (!tracks.TryGetValue(layer.Id, out var track))
                {
                    if (layer.WebScene is not null || layer.Adjustment?.IsCreativeEffect == true)
                        timeline.Tracks.Add(new() { LayerId = map[layer.Id], InFrame = startFrame, OutFrame = (int)end });
                    continue;
                }
                var copy = track.Clone(map[layer.Id]);
                copy.InFrame += startFrame;
                copy.OutFrame += startFrame;
                if (copy.Media is { } media) copy.Media = media with { AssetId = sources[media.AssetId] };
                if (copy.PinAttachment is { } pin) copy.PinAttachment = pin with { TargetLayerId = map[pin.TargetLayerId] };
                if (copy.Constraint is { TargetLayerId: { } parent } link) copy.Constraint = link with { TargetLayerId = map[parent] };
                if (copy.ContentOffsetFrames is null && startFrame != 0)
                    foreach (var property in Enum.GetValues<AnimationProperty>())
                    {
                        var keys = copy.Keys(property);
                        for (int index = 0; index < keys.Count; index++)
                            keys[index] = keys[index] with { Frame = keys[index].Frame + startFrame };
                    }
                timeline.Tracks.Add(copy);
            }
            manifest.Version = Math.Max(manifest.Version, 12);
            manifest.Timeline = timeline;
            if (insertionIndex is { } indexInLayers)
            {
                var blockIds = map.Values.ToHashSet();
                blockIds.Add(folder.Id);
                var block = manifest.Layers.Where(layer => blockIds.Contains(layer.Id)).ToArray();
                manifest.Layers.RemoveAll(layer => blockIds.Contains(layer.Id));
                manifest.Layers.InsertRange(indexInLayers, block);
            }
            if (JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestJson.CompactOptions).LongLength > Limits.ManifestMaxBytes)
                throw new ArgumentException("The combined timeline exceeds the 4 MiB project manifest budget.");
        }, replaceGroup is null ? "InsertShot" : "ReplaceShot");
        shotId = inserted;
        return edit;
    }
}
