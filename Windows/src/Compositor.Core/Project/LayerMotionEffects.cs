using System.Text.Json.Serialization;

namespace Compositor.Core;

public sealed record LayerShakeSettings
{
    public bool Enabled { get; init; } = true;
    public double AmplitudeX { get; init; } = 4;
    public double AmplitudeY { get; init; } = 4;
    public double Frequency { get; init; } = 8;
    public double Rotation { get; init; }
    public double Scale { get; init; }
    public int FrameStep { get; init; } = 1;
    public uint Seed { get; init; }
    [JsonIgnore] public bool IsValid => double.IsFinite(AmplitudeX) && AmplitudeX is >= 0 and <= 500
        && double.IsFinite(AmplitudeY) && AmplitudeY is >= 0 and <= 500
        && double.IsFinite(Frequency) && Frequency is >= .1 and <= 60
        && double.IsFinite(Rotation) && Rotation is >= 0 and <= 45
        && double.IsFinite(Scale) && Scale is >= 0 and <= .5 && FrameStep is >= 1 and <= 12;
}

public sealed record LayerTrailSettings
{
    public bool Enabled { get; init; } = true;
    public double DurationFrames { get; init; } = 12;
    public int Samples { get; init; } = 12;
    public double Decay { get; init; } = .75;
    public double Opacity { get; init; } = .5;
    public double Taper { get; init; }
    public string Blend { get; init; } = "normal";
    [JsonIgnore] public bool IsValid => double.IsFinite(DurationFrames) && DurationFrames is >= .125 and <= 240
        && Samples is >= 1 and <= 32 && double.IsFinite(Decay) && Decay is > 0 and <= 1
        && double.IsFinite(Opacity) && Opacity is >= 0 and <= 1
        && double.IsFinite(Taper) && Taper is >= 0 and <= 1 && Blend is "normal" or "add";
}

public sealed record LayerShadowMorphSettings
{
    public bool Enabled { get; init; } = true;
    public Guid TargetLayerId { get; init; }
    public string Mode { get; init; } = "sdf";
    public int StartFrame { get; init; }
    public int EndFrame { get; init; } = 15;
    public double Feather { get; init; } = 2.5;
    public bool SilhouetteOnly { get; init; } = true;
    public double Red { get; init; } = .024;
    public double Green { get; init; } = .024;
    public double Blue { get; init; } = .031;
    public string Interpolation { get; init; } = "whip_in";
    public int HoldSteps { get; init; } = 1;
    [JsonIgnore] public bool IsValid => TargetLayerId != Guid.Empty && Mode is "sdf" or "hard_cut"
        && StartFrame >= 0 && EndFrame > StartFrame
        && double.IsFinite(Feather) && Feather is >= .5 and <= 32
        && double.IsFinite(Red) && Red is >= 0 and <= 1
        && double.IsFinite(Green) && Green is >= 0 and <= 1
        && double.IsFinite(Blue) && Blue is >= 0 and <= 1
        && Interpolation is "linear" or "smooth" or "whip_in" or "whip_out"
        && HoldSteps is >= 1 and <= 12;
}

/// <summary>Independent element motion and silhouette morph, layered on top of authored transform keys.</summary>
public sealed record LayerMotionEffects
{
    public LayerShakeSettings? Shake { get; init; }
    public LayerTrailSettings? Trail { get; init; }
    public LayerShadowMorphSettings? Morph { get; init; }
    [JsonIgnore] public bool IsEmpty => Shake is null && Trail is null && Morph is null;
    [JsonIgnore] public bool IsValid => (Shake?.IsValid ?? true) && (Trail?.IsValid ?? true) && (Morph?.IsValid ?? true);
}
