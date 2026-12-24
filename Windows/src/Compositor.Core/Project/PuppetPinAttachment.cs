using System.Text.Json.Serialization;

namespace Compositor.Core;

/// <summary>Locks a point in a layer's artwork to another layer's posed puppet pin.</summary>
public sealed record PuppetPinAttachment
{
    [JsonRequired] public Guid TargetLayerId { get; init; }
    [JsonRequired] public Guid TargetPinId { get; init; }
    [JsonRequired] public PointD Anchor { get; init; }

    public static bool Supports(ProjectLayerRecord layer, LayerAnimationTrack? track) =>
        layer.ImageFile is not null && !layer.IsGroupOrFalse && layer.Adjustment is null
        && track?.Mesh is null && track?.Media is null;

    internal bool IsValidFor(ProjectLayerRecord layer, LayerAnimationTrack track, IReadOnlyDictionary<Guid, LayerAnimationTrack> tracks) =>
        Supports(layer, track) && TargetLayerId != layer.Id
        && Anchor.X is >= 0 and <= 1 && Anchor.Y is >= 0 and <= 1
        && tracks.TryGetValue(TargetLayerId, out var target)
        && target.Mesh?.PinAnimation?.Pins.Any(pin => pin.Id == TargetPinId) == true;
}
