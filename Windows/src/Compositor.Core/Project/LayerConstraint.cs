using System.Text.Json.Serialization;

namespace Compositor.Core;

/// <summary>One or two normalized artwork points. A missing target layer denotes the canvas.</summary>
public sealed record LayerConstraint
{
    public Guid? TargetLayerId { get; init; }
    [JsonRequired] public PointD Anchor { get; init; }
    [JsonRequired] public PointD TargetAnchor { get; init; }
    public PointD? SecondAnchor { get; init; }
    public PointD? SecondTargetAnchor { get; init; }

    internal bool IsValid(Guid child, IReadOnlyDictionary<Guid, ProjectLayerRecord> layers,
        IReadOnlyDictionary<Guid, LayerAnimationTrack> tracks)
    {
        static bool Unit(PointD p) => p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1;
        bool Eligible(Guid id) => layers.TryGetValue(id, out var layer) && layer.ImageFile != null
            && !layer.IsGroupOrFalse && layer.Adjustment == null
            && (!tracks.TryGetValue(id, out var t) || (t.PinAttachment == null && t.Media?.AudioOnly != true
                && t.RotateX.Count == 0 && t.RotateY.Count == 0 && t.MotionEffects?.Morph == null));
        if (!Eligible(child) || !Unit(Anchor) || !Unit(TargetAnchor)
            || SecondAnchor.HasValue != SecondTargetAnchor.HasValue) return false;
        if (SecondAnchor is { } b && SecondTargetAnchor is { } d &&
            (!Unit(b) || !Unit(d) || b == Anchor || d == TargetAnchor)) return false;
        bool Inside(Guid id, PointD p) => AnimationEvaluator.PoseAnchor(tracks.GetValueOrDefault(id), p, 0, 1, validateOnly: true) != null;
        if (!Inside(child, Anchor) || SecondAnchor is { } q && !Inside(child, q)) return false;
        if (TargetLayerId is { } target && (!Inside(target, TargetAnchor)
            || SecondTargetAnchor is { } r && !Inside(target, r))) return false;
        var parent = TargetLayerId;
        for (int depth = 0; parent is { } id; depth++)
        {
            if (depth >= 16 || id == child || !Eligible(id)) return false;
            parent = tracks.GetValueOrDefault(id)?.Constraint?.TargetLayerId;
        }
        return true;
    }
}
