using System.Text;

namespace Compositor.Core;

public sealed partial class EditorDocument
{
    public bool SetLayerMotionEffects(Guid layerId, LayerMotionEffects? effects)
    {
        var layer = Snapshot.Manifest.Layers.FirstOrDefault(item => item.Id == layerId);
        if (ActiveTextDraft is not null || layer is null || layer.IsGroupOrFalse || layer.Adjustment is not null || layer.ImageFile is null
            || effects?.IsValid == false || !CanEditLayer(layerId, LayerLocks.Position | LayerLocks.Pixels)) return false;
        effects = effects?.IsEmpty == true ? null : effects;
        var timeline = Snapshot.Manifest.Timeline?.Clone();
        if (timeline is null && effects is null) return true;
        timeline ??= new() { DurationFrames = 120, FramesPerSecond = 30 };
        var track = AnimationTrack(timeline, layerId);
        if (track.Media is { } media && Snapshot.Manifest.Media?.FirstOrDefault(asset => asset.Id == media.AssetId)?.HasVideo != true) return false;
        if (track.MotionEffects == effects) return true;
        track.MotionEffects = effects;
        if (!timeline.IsValidFor(Snapshot.Manifest.Layers)) return false;
        var manifest = ManifestJson.Deserialize(ManifestJson.Serialize(Snapshot.Manifest));
        manifest.Timeline = timeline;
        if (effects is not null)
        {
            manifest.Version = Math.Max(manifest.Version, effects.Morph is not null ? 23 : 21);
        }
        if (Encoding.UTF8.GetByteCount(ManifestJson.Serialize(manifest)) > Limits.ManifestMaxBytes) return false;
        BeginChange(operation: nameof(SetLayerMotionEffects));
        Snapshot.Manifest.Timeline = timeline; Snapshot.Manifest.Version = manifest.Version;
        EndChange(); return true;
    }
}
