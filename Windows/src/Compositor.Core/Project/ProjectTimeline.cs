using System.Text.Json.Serialization;

namespace Compositor.Core;

public enum AnimationProperty { PositionX, PositionY, ScaleX, ScaleY, Rotation, RotateX, RotateY, Perspective, Opacity, EffectAmount }

public sealed record AnimationKeyframe
{
    [JsonRequired] public int Frame { get; init; }
    [JsonRequired] public double Value { get; init; }
    public string Interpolation { get; init; } = "linear";
}

public sealed class LayerAnimationTrack
{
    [JsonRequired] public Guid LayerId { get; init; }
    [JsonRequired] public int InFrame { get; set; }
    [JsonRequired] public int OutFrame { get; set; }
    public List<AnimationKeyframe> PositionX { get; set; } = [];
    public List<AnimationKeyframe> PositionY { get; set; } = [];
    public List<AnimationKeyframe> ScaleX { get; set; } = [];
    public List<AnimationKeyframe> ScaleY { get; set; } = [];
    public List<AnimationKeyframe> Rotation { get; set; } = [];
    public List<AnimationKeyframe> RotateX { get; set; } = [];
    public List<AnimationKeyframe> RotateY { get; set; } = [];
    public List<AnimationKeyframe> Perspective { get; set; } = [];
    public List<AnimationKeyframe> Opacity { get; set; } = [];
    public List<AnimationKeyframe> EffectAmount { get; set; } = [];
    public MeshAnimationClip? Mesh { get; set; }
    public MediaClip? Media { get; set; }
    public int? ContentOffsetFrames { get; set; }
    public LayerMotionEffects? MotionEffects { get; set; }
    public LayerConstraint? Constraint { get; set; }
    public PuppetPinAttachment? PinAttachment { get; set; }

    public List<AnimationKeyframe> Keys(AnimationProperty property) => property switch
    {
        AnimationProperty.PositionX => PositionX, AnimationProperty.PositionY => PositionY,
        AnimationProperty.ScaleX => ScaleX, AnimationProperty.ScaleY => ScaleY,
        AnimationProperty.Rotation => Rotation,
        AnimationProperty.RotateX => RotateX, AnimationProperty.RotateY => RotateY,
        AnimationProperty.Perspective => Perspective,
        AnimationProperty.Opacity => Opacity,
        AnimationProperty.EffectAmount => EffectAmount,
        _ => throw new ArgumentOutOfRangeException(nameof(property)),
    };

    public LayerAnimationTrack Clone(Guid? layerId = null) => new()
    {
        LayerId = layerId ?? LayerId, InFrame = InFrame, OutFrame = OutFrame,
        PositionX = [.. PositionX], PositionY = [.. PositionY], ScaleX = [.. ScaleX], ScaleY = [.. ScaleY],
        Rotation = [.. Rotation], RotateX = [.. RotateX], RotateY = [.. RotateY], Perspective = [.. Perspective],
        Opacity = [.. Opacity],
        EffectAmount = [.. EffectAmount],
        Mesh = Mesh, Media = Media, ContentOffsetFrames = ContentOffsetFrames, MotionEffects = MotionEffects,
        PinAttachment = PinAttachment, Constraint = Constraint,
    };
}

public sealed class ProjectTimeline
{
    public const int MaxFrames = 216_000;
    public const int MaxKeyframes = 40_000;
    [JsonRequired] public int DurationFrames { get; set; } = 120;
    [JsonRequired] public int FramesPerSecond { get; set; } = 24;
    public bool Loop { get; set; } = true;
    public List<LayerAnimationTrack> Tracks { get; set; } = [];

    public ProjectTimeline Clone() => new()
    { DurationFrames = DurationFrames, FramesPerSecond = FramesPerSecond, Loop = Loop, Tracks = Tracks.Select(track => track.Clone()).ToList() };

    public bool IsValidFor(IReadOnlyList<ProjectLayerRecord> layers)
    {
        if (DurationFrames is < 1 or > MaxFrames || FramesPerSecond is < 1 or > 120 || Tracks is null || Tracks.Count > layers.Count) return false;
        var byId = layers.ToDictionary(layer => layer.Id); var ids = new HashSet<Guid>(); int total = 0;
        foreach (var track in Tracks)
        {
            if (track is null || !ids.Add(track.LayerId) || !byId.TryGetValue(track.LayerId, out var layer)
                || track.InFrame < 0 || track.OutFrame > DurationFrames || track.OutFrame <= track.InFrame) return false;
            if (track.Mesh is { } mesh && (!mesh.IsValid || layer.IsGroupOrFalse || layer.Adjustment is not null || layer.Text is not null || layer.WebScene is not null || layer.ImageFile is null)) return false;
            if (track.Media is not null && (track.Mesh is not null || layer.IsGroupOrFalse || layer.Adjustment is not null || layer.Text is not null || layer.WebScene is not null || layer.ImageFile is null
                || track.ContentOffsetFrames is null or < 0 or > MaxFrames)) return false;
            if (track.Media is null && track.ContentOffsetFrames is not null) return false;
            if (track.MotionEffects is { } motion && (!motion.IsValid || layer.IsGroupOrFalse || layer.Adjustment is not null
                || layer.ImageFile is null || track.Media?.AudioOnly == true)) return false;
            if (track.MotionEffects?.Morph is { } morph)
            {
                if (morph.TargetLayerId == layer.Id || morph.EndFrame > MaxFrames
                    || !byId.TryGetValue(morph.TargetLayerId, out var target)
                    || target.IsGroupOrFalse || target.Adjustment is not null || target.ImageFile is null)
                    return false;
            }
            foreach (var property in Enum.GetValues<AnimationProperty>())
            {
                var keys = track.Keys(property);
                if (keys is null || (total += keys.Count) > MaxKeyframes) return false;
                if (!Supports(layer, property) && keys.Count > 0) return false;
                int previous = -1;
                foreach (var key in keys)
                {
                    if (key is null || key.Frame <= previous || key.Frame >= (track.ContentOffsetFrames is null ? DurationFrames : MaxFrames) || !ValidValue(property, key.Value)
                        || property == AnimationProperty.EffectAmount && layer.Adjustment?.Kind == AdjustmentKind.Bloom && key.Value > 5
                        || !ValidInterpolation(key.Interpolation)) return false;
                    previous = key.Frame;
                }
            }
        }
        if (!Tracks.Any(track => track.PinAttachment is not null || track.Constraint is not null)) return true;
        var tracks = Tracks.ToDictionary(track => track.LayerId);
        return Tracks.All(track => (track.Constraint?.IsValid(track.LayerId, byId, tracks) ?? true)
            && (track.PinAttachment is not { } attachment || attachment.IsValidFor(byId[track.LayerId], track, tracks)));
    }

    internal void PrunePinAttachments(IReadOnlyList<ProjectLayerRecord> layers)
    {
        var byId = layers.ToDictionary(layer => layer.Id);
        foreach (var track in Tracks)
        {
            if (track.Constraint?.TargetLayerId is { } parent && !byId.ContainsKey(parent)) track.Constraint = null;
            if (track.MotionEffects?.Morph is { } morph && (!byId.TryGetValue(morph.TargetLayerId, out var target)
                || target.Id == track.LayerId || target.IsGroupOrFalse || target.Adjustment is not null || target.ImageFile is null))
            {
                var cleared = track.MotionEffects with { Morph = null };
                track.MotionEffects = cleared.IsEmpty ? null : cleared;
            }
        }
        if (!Tracks.Any(track => track.PinAttachment is not null)) return;
        var tracks = Tracks.Where(track => byId.ContainsKey(track.LayerId)).ToDictionary(track => track.LayerId);
        foreach (var track in tracks.Values)
            if (track.PinAttachment is { } attachment && !attachment.IsValidFor(byId[track.LayerId], track, tracks))
                track.PinAttachment = null;
    }

    public static bool ValidInterpolation(string? value) => value is "linear" or "hold" or "smooth";
    public static bool Supports(ProjectLayerRecord layer, AnimationProperty property) => property == AnimationProperty.EffectAmount
        ? layer.Adjustment?.IsCreativeEffect == true : property == AnimationProperty.Opacity || !layer.IsGroupOrFalse && layer.Adjustment is null;
    public static bool ValidValue(AnimationProperty property, double value) => double.IsFinite(value) && property switch
    {
        AnimationProperty.PositionX or AnimationProperty.PositionY or AnimationProperty.Rotation => Math.Abs(value) <= 1_000_000,
        AnimationProperty.RotateX or AnimationProperty.RotateY => Math.Abs(value) <= 85,
        AnimationProperty.Perspective => value is >= 100 and <= 100_000,
        AnimationProperty.ScaleX or AnimationProperty.ScaleY => value is >= .001 and <= 1000,
        AnimationProperty.Opacity => value is >= 0 and <= 1,
        AnimationProperty.EffectAmount => value is >= 0 and <= 100,
        _ => false,
    };
}
