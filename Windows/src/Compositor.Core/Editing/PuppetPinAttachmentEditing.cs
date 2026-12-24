using System.Text.Json;

namespace Compositor.Core;

public sealed partial class EditorDocument
{
    public bool SetPuppetPinAttachment(Guid layerId, PuppetPinAttachment? attachment)
    {
        if (ActiveTextDraft is not null || Find(layerId) is not { } layer || !CanEditLayer(layerId, LayerLocks.Position))
            return false;

        var original = Snapshot.Manifest.Timeline;
        var prior = original?.Tracks.FirstOrDefault(track => track.LayerId == layerId);
        if (prior?.PinAttachment == attachment) return true;
        if (original is null || !PuppetPinAttachment.Supports(layer, prior)) return false;

        var timeline = original.Clone();
        var track = AnimationTrack(timeline, layerId);
        if (attachment is not null && !attachment.IsValidFor(layer, track, timeline.Tracks.ToDictionary(item => item.LayerId)))
            return false;
        track.PinAttachment = attachment;
        if (!timeline.IsValidFor(Snapshot.Manifest.Layers)) return false;

        var manifest = ManifestJson.Deserialize(ManifestJson.Serialize(Snapshot.Manifest));
        manifest.Timeline = timeline;
        if (attachment is not null) manifest.Version = Math.Max(manifest.Version, 22);
        if (JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestJson.CompactOptions).Length > Limits.ManifestMaxBytes)
            return false;

        BeginChange(operation: "PuppetPinAttachment");
        Snapshot.Manifest.Timeline = timeline;
        Snapshot.Manifest.Version = manifest.Version;
        EndChange();
        return true;
    }
}
