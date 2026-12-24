using System.Text.Json.Serialization;

namespace Compositor.Core;

/// <summary>Immutable source metadata. Encoded bytes live in the package's media folder.</summary>
public sealed record ProjectMediaAsset
{
    [JsonRequired] public Guid Id { get; init; }
    [JsonRequired] public string Name { get; init; } = "";
    [JsonRequired] public string Extension { get; init; } = ".mp4";
    [JsonRequired] public long DurationTicks { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public bool HasVideo { get; init; }
    public bool HasAudio { get; init; }
    public int FrameRateNumerator { get; init; } = 24;
    public int FrameRateDenominator { get; init; } = 1;
    [JsonIgnore] public string FileName => ProjectValidator.Uuid(Id) + Extension;
    [JsonIgnore] public bool IsValid => Id != Guid.Empty && !string.IsNullOrWhiteSpace(Name) && Name.Length <= 4096
        && Extensions.Contains(Extension) && DurationTicks is > 0 and <= TimeSpan.TicksPerDay * 7
        && (HasVideo || HasAudio) && (!HasVideo || Width is > 0 and <= 32768 && Height is > 0 and <= 32768)
        && FrameRateNumerator is > 0 and <= 1_000_000 && FrameRateDenominator is > 0 and <= 1_000_000;
    public static IReadOnlySet<string> Extensions { get; } = new HashSet<string>(StringComparer.Ordinal)
        { ".mp4", ".mov", ".mkv", ".webm", ".m4v", ".avi", ".wmv", ".mp3", ".wav", ".flac", ".aac", ".m4a", ".ogg", ".opus" };
}

public sealed record MediaClip
{
    [JsonRequired] public Guid AssetId { get; init; }
    public long SourceInTicks { get; init; }
    public double Speed { get; init; } = 1;
    public double Volume { get; init; } = 1;
    public bool Muted { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AudioOnly { get; init; }
    public int FadeInFrames { get; init; }
    public int FadeOutFrames { get; init; }

    public long SourceTicksAt(LayerAnimationTrack track, int frame, int fps) => SourceInTicks
        + (long)((Int128)(frame - track.InFrame) * TimeSpan.TicksPerSecond * (long)Math.Round(Speed * 1_000_000) / ((long)fps * 1_000_000));

    public bool IsValidFor(LayerAnimationTrack track, ProjectMediaAsset asset, int fps) => AssetId == asset.Id
        && (!AudioOnly || asset.HasAudio)
        && SourceInTicks >= 0 && double.IsFinite(Speed) && Speed is >= .125 and <= 8
        && double.IsFinite(Volume) && Volume is >= 0 and <= 4
        && FadeInFrames >= 0 && FadeOutFrames >= 0 && FadeInFrames <= track.OutFrame - track.InFrame && FadeOutFrames <= track.OutFrame - track.InFrame
        && SourceTicksAt(track, track.OutFrame, fps) <= asset.DurationTicks;
}
