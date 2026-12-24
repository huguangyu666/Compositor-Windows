using System.Text.Json.Serialization;

namespace Compositor.Core;

public sealed record BloomSettings
{
    public double Strength { get; init; } = 1;
    public double Radius { get; init; } = 24;
    public double Threshold { get; init; } = .35;
    [JsonIgnore] public bool IsValid => double.IsFinite(Strength) && Strength is >= 0 and <= 5
        && double.IsFinite(Radius) && Radius is >= 1 and <= 128 && double.IsFinite(Threshold) && Threshold is >= 0 and <= 1;
}

public sealed record ChromaticAberrationSettings
{
    public double Amount { get; init; } = 4;
    public double Angle { get; init; }
    [JsonIgnore] public bool IsValid => double.IsFinite(Amount) && Amount is >= 0 and <= 100
        && double.IsFinite(Angle) && Angle is >= -180 and <= 180;
}

public sealed record CameraShakeSettings
{
    public double Amount { get; init; } = 12;
    public double Frequency { get; init; } = 8;
    public double Rotation { get; init; } = 1;
    public double Zoom { get; init; } = 1.03;
    public uint Seed { get; init; }
    [JsonIgnore] public bool IsValid => double.IsFinite(Amount) && Amount is >= 0 and <= 100
        && double.IsFinite(Frequency) && Frequency is >= .1 and <= 30 && double.IsFinite(Rotation) && Rotation is >= 0 and <= 10
        && double.IsFinite(Zoom) && Zoom is >= 1 and <= 1.5;
}

public sealed record GlitchSlashSettings
{
    public double Amount { get; init; } = 24;
    public int SliceCount { get; init; } = 14;
    public double ChromaticSplit { get; init; } = 10;
    public double ScanlineStrength { get; init; } = .25;
    public double Frequency { get; init; } = 12;
    public int FrameStep { get; init; } = 2;
    public uint Seed { get; init; }
    [JsonIgnore] public bool IsValid => double.IsFinite(Amount) && Amount is >= 0 and <= 100
        && SliceCount is >= 2 and <= 64 && double.IsFinite(ChromaticSplit) && ChromaticSplit is >= 0 and <= 100
        && double.IsFinite(ScanlineStrength) && ScanlineStrength is >= 0 and <= 1
        && double.IsFinite(Frequency) && Frequency is >= .1 and <= 60 && FrameStep is >= 1 and <= 12;
}

public sealed record MangaShutterSettings
{
    public double Progress { get; init; } = 50;
    public double AngleDeg { get; init; } = -13;
    public int BarCount { get; init; } = 5;
    public double BorderWidth { get; init; } = 5;
    public AdjustmentColor BarColor { get; init; } = new(.55, .02, .06);
    public AdjustmentColor BorderColor { get; init; } = new(.04, .02, .03);
    public double ScratchStrength { get; init; } = .75;
    public uint Seed { get; init; }
    [JsonIgnore] public bool IsValid => double.IsFinite(Progress) && Progress is >= 0 and <= 100
        && double.IsFinite(AngleDeg) && AngleDeg is >= -89 and <= 89 && BarCount is >= 1 and <= 12
        && double.IsFinite(BorderWidth) && BorderWidth is >= 0 and <= 32
        && BarColor.IsValid && BorderColor.IsValid
        && double.IsFinite(ScratchStrength) && ScratchStrength is >= 0 and <= 1;
}

public sealed record RadialEruptSettings
{
    public double Progress { get; init; } = 45;
    public double CenterX { get; init; } = .5;
    public double CenterY { get; init; } = .5;
    public double Jaggedness { get; init; } = .12;
    public int Spokes { get; init; } = 16;
    public double Feather { get; init; } = 8;
    public int StepCount { get; init; } = 4;
    public bool Invert { get; init; }
    public AdjustmentColor TintColor { get; init; } = new(.05, .01, .02);
    public uint Seed { get; init; }
    [JsonIgnore] public bool IsValid => double.IsFinite(Progress) && Progress is >= 0 and <= 100
        && double.IsFinite(CenterX) && CenterX is >= 0 and <= 1
        && double.IsFinite(CenterY) && CenterY is >= 0 and <= 1
        && double.IsFinite(Jaggedness) && Jaggedness is >= 0 and <= .5 && Spokes is >= 4 and <= 48
        && double.IsFinite(Feather) && Feather is >= 0 and <= 64 && StepCount is >= 0 and <= 16
        && TintColor.IsValid;
}

public sealed record CrossFlashSettings
{
    public double Strength { get; init; } = 50;
    public double CenterX { get; init; } = .5;
    public double CenterY { get; init; } = .45;
    public double Radius { get; init; } = 280;
    public double AngleDeg { get; init; }
    public int Rays { get; init; } = 4;
    public double Wash { get; init; } = .25;
    public AdjustmentColor Color { get; init; } = new(1, .14, .2);
    [JsonIgnore] public bool IsValid => double.IsFinite(Strength) && Strength is >= 0 and <= 100
        && double.IsFinite(CenterX) && CenterX is >= 0 and <= 1
        && double.IsFinite(CenterY) && CenterY is >= 0 and <= 1
        && double.IsFinite(Radius) && Radius is >= 8 and <= 2000
        && double.IsFinite(AngleDeg) && AngleDeg is >= -180 and <= 180
        && Rays is 0 or 2 or 4 or 6 && double.IsFinite(Wash) && Wash is >= 0 and <= 1
        && Color.IsValid;
}

public sealed record ClothWaveSettings
{
    public double Amplitude { get; init; } = 14;
    public double FrequencyX { get; init; } = 2;
    public double FrequencyY { get; init; } = 3.2;
    public double Speed { get; init; } = 3;
    public double MaskStartY { get; init; } = .25;
    public double MaskEndY { get; init; } = .95;
    public double VerticalRatio { get; init; } = .45;
    [JsonIgnore] public bool IsValid => double.IsFinite(Amplitude) && Amplitude is >= 0 and <= 100
        && double.IsFinite(FrequencyX) && FrequencyX is >= .2 and <= 12
        && double.IsFinite(FrequencyY) && FrequencyY is >= .2 and <= 12
        && double.IsFinite(Speed) && Speed is >= .1 and <= 20
        && double.IsFinite(MaskStartY) && MaskStartY is >= 0 and <= 1
        && double.IsFinite(MaskEndY) && MaskEndY is >= 0 and <= 1 && MaskEndY > MaskStartY
        && double.IsFinite(VerticalRatio) && VerticalRatio is >= 0 and <= 1;
}

public sealed record ComicFrameSettings
{
    public double Thickness { get; init; } = 24;
    public double AccentThickness { get; init; } = 3;
    public AdjustmentColor BorderColor { get; init; } = new(.03, .03, .05);
    public AdjustmentColor AccentColor { get; init; } = new(.84, .06, .16);
    public double DiagonalSplit { get; init; }
    [JsonIgnore] public bool IsValid => double.IsFinite(Thickness) && Thickness is >= 0 and <= 100
        && double.IsFinite(AccentThickness) && AccentThickness is >= 0 and <= 24
        && BorderColor.IsValid && AccentColor.IsValid
        && double.IsFinite(DiagonalSplit) && DiagonalSplit is >= -45 and <= 45;
}

public sealed record SpeedLinesSettings
{
    public double Strength { get; init; } = 80;
    public int Mode { get; init; }
    public double Density { get; init; } = 64;
    public double InnerRadius { get; init; } = .34;
    public double Sharpness { get; init; } = .78;
    public double AngleDeg { get; init; }
    public double CenterX { get; init; } = .5;
    public double CenterY { get; init; } = .5;
    public int FrameStep { get; init; } = 2;
    public AdjustmentColor Color { get; init; } = new(.04, .04, .05);
    public uint Seed { get; init; }
    [JsonIgnore] public bool IsValid => double.IsFinite(Strength) && Strength is >= 0 and <= 100
        && Mode is 0 or 1
        && double.IsFinite(Density) && Density is >= 8 and <= 180
        && double.IsFinite(InnerRadius) && InnerRadius is >= 0 and <= .95
        && double.IsFinite(Sharpness) && Sharpness is >= .1 and <= 1
        && double.IsFinite(AngleDeg) && AngleDeg is >= -180 and <= 180
        && double.IsFinite(CenterX) && CenterX is >= 0 and <= 1
        && double.IsFinite(CenterY) && CenterY is >= 0 and <= 1
        && FrameStep is >= 1 and <= 12 && Color.IsValid;
}

public sealed record HalftoneSettings
{
    public double Strength { get; init; } = 85;
    public int Mode { get; init; }
    public double DotSize { get; init; } = 8;
    public double AngleDeg { get; init; } = 45;
    public double Contrast { get; init; } = 1.25;
    public AdjustmentColor InkColor { get; init; } = new(.06, .05, .08);
    public AdjustmentColor PaperColor { get; init; } = new(.96, .94, .90);
    [JsonIgnore] public bool IsValid => double.IsFinite(Strength) && Strength is >= 0 and <= 100
        && Mode is 0 or 1
        && double.IsFinite(DotSize) && DotSize is >= 2 and <= 32
        && double.IsFinite(AngleDeg) && AngleDeg is >= -180 and <= 180
        && double.IsFinite(Contrast) && Contrast is >= .2 and <= 3
        && InkColor.IsValid && PaperColor.IsValid;
}

public sealed record VhsCrtSettings
{
    public double Strength { get; init; } = 70;
    public double ScanlineStrength { get; init; } = .45;
    public double ColorBleed { get; init; } = 6;
    public double TrackingNoise { get; init; } = .35;
    public double Curvature { get; init; } = .12;
    public double NoiseStrength { get; init; } = .22;
    public uint Seed { get; init; }
    [JsonIgnore] public bool IsValid => double.IsFinite(Strength) && Strength is >= 0 and <= 100
        && double.IsFinite(ScanlineStrength) && ScanlineStrength is >= 0 and <= 1
        && double.IsFinite(ColorBleed) && ColorBleed is >= 0 and <= 40
        && double.IsFinite(TrackingNoise) && TrackingNoise is >= 0 and <= 1
        && double.IsFinite(Curvature) && Curvature is >= 0 and <= .4
        && double.IsFinite(NoiseStrength) && NoiseStrength is >= 0 and <= 1;
}

public sealed record RadialZoomBlurSettings
{
    public double Strength { get; init; } = 45;
    public double CenterX { get; init; } = .5;
    public double CenterY { get; init; } = .5;
    public double InnerRadius { get; init; } = .15;
    public double ChromaticShift { get; init; } = .25;
    public int Samples { get; init; } = 12;
    [JsonIgnore] public bool IsValid => double.IsFinite(Strength) && Strength is >= 0 and <= 100
        && double.IsFinite(CenterX) && CenterX is >= 0 and <= 1
        && double.IsFinite(CenterY) && CenterY is >= 0 and <= 1
        && double.IsFinite(InnerRadius) && InnerRadius is >= 0 and <= .8
        && double.IsFinite(ChromaticShift) && ChromaticShift is >= 0 and <= 1
        && Samples is >= 4 and <= 24;
}

/// <summary>A comic sticker outline grown outward from the layer's alpha silhouette.</summary>
public sealed record InkOutlineSettings
{
    public double Thickness { get; init; } = 6;
    public double Softness { get; init; } = .15;
    public AdjustmentColor Color { get; init; } = new(.15, .40, .91);
    /// <summary>True paints only outside the silhouette; false also inks its inner edge.</summary>
    public bool OuterOnly { get; init; } = true;
    [JsonIgnore] public bool IsValid => double.IsFinite(Thickness) && Thickness is >= 0 and <= 40
        && double.IsFinite(Softness) && Softness is >= 0 and <= 1 && Color.IsValid;
}

/// <summary>An organic cinema light leak and film burn screened over the frame.</summary>
public sealed record FilmBurnSettings
{
    public double Strength { get; init; } = 75;
    public double Progress { get; init; } = 50;
    public AdjustmentColor ColorA { get; init; } = new(.95, .10, .16);
    public AdjustmentColor ColorB { get; init; } = new(1.0, .68, .18);
    public uint Seed { get; init; }
    [JsonIgnore] public bool IsValid => double.IsFinite(Strength) && Strength is >= 0 and <= 100
        && double.IsFinite(Progress) && Progress is >= 0 and <= 100
        && ColorA.IsValid && ColorB.IsValid;
}

/// <summary>Cyber glitch sorting of the bright or dark spans along each row or column.</summary>
public sealed record PixelSortSettings
{
    public double Strength { get; init; } = 65;
    public double Threshold { get; init; } = .45;
    public int MaxLength { get; init; } = 64;
    public bool Vertical { get; init; }
    public bool Reverse { get; init; }
    [JsonIgnore] public bool IsValid => double.IsFinite(Strength) && Strength is >= 0 and <= 100
        && double.IsFinite(Threshold) && Threshold is >= 0 and <= 1
        && MaxLength is >= 4 and <= 240;
}

/// <summary>Razor-sharp slanted manga panel dividers with crisp accent hairlines.</summary>
public sealed record SplitScreenSettings
{
    public double Thickness { get; init; } = 10;
    public int Panels { get; init; } = 2;
    public double AngleDeg { get; init; } = -12;
    public double Offset { get; init; }
    public AdjustmentColor DividerColor { get; init; } = new(.03, .03, .05);
    public AdjustmentColor AccentColor { get; init; } = new(.89, .04, .09);
    [JsonIgnore] public bool IsValid => double.IsFinite(Thickness) && Thickness is >= 0 and <= 40
        && Panels is 2 or 3
        && double.IsFinite(AngleDeg) && AngleDeg is >= -45 and <= 45
        && double.IsFinite(Offset) && Offset is >= -.4 and <= .4
        && DividerColor.IsValid && AccentColor.IsValid;
}

/// <summary>
/// A Trapcode-style particle emitter. <see cref="Preset"/> picks the silhouette and the motion
/// character; the remaining values stay the layer's own knobs — strength, count, emitter
/// placement and spread, launch geometry, gravity, turbulence, size, life, glow, blend mode and
/// the color the particles travel through over their life.
/// </summary>
public sealed record ParticleSystemSettings
{
    /// <summary>Overall opacity of the emission, 0–100; it is also the effect's animated amount.</summary>
    public double Strength { get; init; } = 85;

    /// <summary>0 sparks, 1 snow, 2 energy orbs, 3 comic stars, 4 rain streaks, 5 embers.</summary>
    public int Preset { get; init; }

    public int Count { get; init; } = 160;

    public double EmitterX { get; init; } = .5;

    public double EmitterY { get; init; } = .75;

    /// <summary>Horizontal emitter radius as a fraction of the canvas width.</summary>
    public double SpreadX { get; init; } = .45;

    /// <summary>Vertical emitter radius as a fraction of the canvas height.</summary>
    public double SpreadY { get; init; } = .25;

    /// <summary>Launch speed in document pixels per second.</summary>
    public double Speed { get; init; } = 260;

    /// <summary>Emission heading in degrees; −90 points up and 90 points down.</summary>
    public double DirectionDeg { get; init; } = -90;

    /// <summary>Full cone width in degrees around <see cref="DirectionDeg"/>.</summary>
    public double ConeDeg { get; init; } = 65;

    /// <summary>Downward acceleration in pixels per second squared; negative floats upward.</summary>
    public double Gravity { get; init; } = 180;

    /// <summary>Amplitude of the sinusoidal drift, in pixels per second of age.</summary>
    public double Turbulence { get; init; } = 45;

    /// <summary>Particle diameter in document pixels.</summary>
    public double Size { get; init; } = 12;

    public double LifeSeconds { get; init; } = 2.2;

    public double Glow { get; init; } = .65;

    /// <summary>True screens the emission, false alpha-blends it.</summary>
    public bool Additive { get; init; } = true;

    public AdjustmentColor ColorStart { get; init; } = new(1.0, .86, .42);

    public AdjustmentColor ColorEnd { get; init; } = new(.92, .08, .14);

    public uint Seed { get; init; }

    [JsonIgnore]
    public bool IsValid => double.IsFinite(Strength) && Strength is >= 0 and <= 100
        && Preset is >= 0 and <= 5
        && Count is >= 10 and <= 600
        && double.IsFinite(EmitterX) && EmitterX is >= 0 and <= 1
        && double.IsFinite(EmitterY) && EmitterY is >= 0 and <= 1
        && double.IsFinite(SpreadX) && SpreadX is >= 0 and <= 1
        && double.IsFinite(SpreadY) && SpreadY is >= 0 and <= 1
        && double.IsFinite(Speed) && Speed is >= 0 and <= 1200
        && double.IsFinite(DirectionDeg) && DirectionDeg is >= -180 and <= 180
        && double.IsFinite(ConeDeg) && ConeDeg is >= 0 and <= 360
        && double.IsFinite(Gravity) && Gravity is >= -800 and <= 800
        && double.IsFinite(Turbulence) && Turbulence is >= 0 and <= 200
        && double.IsFinite(Size) && Size is >= 2 and <= 64
        && double.IsFinite(LifeSeconds) && LifeSeconds is >= .2 and <= 8
        && double.IsFinite(Glow) && Glow is >= 0 and <= 1
        && ColorStart.IsValid && ColorEnd.IsValid;
}
