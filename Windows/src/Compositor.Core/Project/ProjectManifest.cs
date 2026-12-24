using System.Text.Json;
using System.Text.Json.Serialization;

namespace Compositor.Core;

/// <summary>
/// One layer record in the manifest. Optional fields are null when the macOS app leaves them out,
/// and stay absent when writing back, so round trips preserve the file's own shape.
/// </summary>
public sealed class ProjectLayerRecord : IEquatable<ProjectLayerRecord>
{
    [JsonRequired]
    public Guid Id { get; set; }

    [JsonRequired]
    public string Name { get; set; } = "";

    [JsonRequired]
    public bool IsVisible { get; set; }

    [JsonRequired]
    public LayerTransform Transform { get; set; } = new();

    public string? ImageFile { get; set; }

    public Guid? ParentId { get; set; }

    public bool? IsGroup { get; set; }

    public double? Opacity { get; set; }

    [JsonConverter(typeof(RawStringEnumConverter<LayerBlendMode>))]
    public LayerBlendMode? BlendMode { get; set; }

    public string? MaskFile { get; set; }

    public bool? MaskEnabled { get; set; }

    public Guid? MaskSourceId { get; set; }

    public LayerAdjustment? Adjustment { get; set; }

    /// <summary>A mask moved apart from its layer: where it sits on the document.</summary>
    public LayerTransform? MaskPlacement { get; set; }

    /// <summary>Null (older projects) is linked.</summary>
    public bool? MaskLinked { get; set; }

    /// <summary>A shape layer's style, passed through untouched: the Windows app does not edit shapes yet.</summary>
    public JsonElement? Shape { get; set; }

    /// <summary>Stroke, shadows and glows, passed through untouched until they are rendered.</summary>
    public JsonElement? Effects { get; set; }

    public LayerTextStyle? Text { get; set; }
    public WebSceneSource? WebScene { get; set; }

    /// <summary>Render-only echo identity; never written to a project or exposed as an editable layer.</summary>
    [JsonIgnore] public Guid? AnimationSourceId { get; internal set; }

    [JsonIgnore]
    public double OpacityOrOne => Opacity ?? 1;

    [JsonIgnore]
    public bool IsGroupOrFalse => IsGroup ?? false;

    public bool Equals(ProjectLayerRecord? other) => other is not null
        && Id == other.Id && Name == other.Name && IsVisible == other.IsVisible
        && Transform.Equals(other.Transform) && ImageFile == other.ImageFile
        && ParentId == other.ParentId && IsGroup == other.IsGroup && Opacity == other.Opacity
        && BlendMode == other.BlendMode && MaskFile == other.MaskFile && MaskEnabled == other.MaskEnabled
        && MaskSourceId == other.MaskSourceId
        && (Adjustment?.Equals(other.Adjustment) ?? other.Adjustment is null)
        && (MaskPlacement?.Equals(other.MaskPlacement) ?? other.MaskPlacement is null)
        && MaskLinked == other.MaskLinked
        && JsonElementEquals(Shape, other.Shape) && JsonElementEquals(Effects, other.Effects)
        && (Text?.Equals(other.Text) ?? other.Text is null) && WebScene == other.WebScene;

    private static bool JsonElementEquals(JsonElement? left, JsonElement? right)
    {
        if (!left.HasValue) return !right.HasValue;
        return right.HasValue && JsonElement.DeepEquals(left.Value, right.Value);
    }

    public override bool Equals(object? obj) => Equals(obj as ProjectLayerRecord);

    public override int GetHashCode() => Id.GetHashCode();

    internal ProjectLayerRecord CopyForAnimation()
    {
        var copy = (ProjectLayerRecord)MemberwiseClone(); copy.Transform = TransformEdit.Copy(Transform); return copy;
    }
}

/// <summary>A user-placed alignment line. Horizontal guides sit at a document Y; vertical at a document X.</summary>
public sealed class CanvasGuide : IEquatable<CanvasGuide>
{
    [JsonRequired]
    public Guid Id { get; set; }

    [JsonRequired]
    [JsonConverter(typeof(RawStringEnumConverter<GuideAxis>))]
    public GuideAxis Axis { get; set; }

    [JsonRequired]
    public double Position { get; set; }

    public bool Equals(CanvasGuide? other) => other is not null
        && Id == other.Id && Axis == other.Axis && Position == other.Position;

    public override bool Equals(object? obj) => Equals(obj as CanvasGuide);

    public override int GetHashCode() => HashCode.Combine(Id, Axis, Position);
}

/// <summary>
/// The manifest.json of a .comp package. Versions 1 through <see cref="CurrentVersion"/> load; new
/// static documents use 11; transform animation 12, mesh 13, media 14, detached audio 15,
/// web scenes 16, creative effects 17 and character puppets 18. Extended creative effects and the
/// 2D SDF shadow morph use 23, the Wave 2 manga/AMV effects 24, and the Wave 3 native creative
/// effects (<c>InkOutline</c>, <c>FilmBurn</c>, <c>PixelSort</c>, <c>SplitScreen</c>) 25, and the
/// complex particle system (<c>ParticleSystem</c>) 26. Layer constraints use 27.
/// Layers run bottom to top.
/// </summary>
public sealed class ProjectManifest
{
    public const string FormatIdentifier = "com.compositor.project";

    /// <summary>The newest supported format version.</summary>
    public const int CurrentVersion = 27;

    [JsonRequired]
    public string Format { get; set; } = FormatIdentifier;

    [JsonRequired]
    public int Version { get; set; } = 11;

    [JsonRequired]
    public string ColorSpace { get; set; } = "sRGB";

    /// <summary>Pixels per inch, 1–9600; older version-1 projects default to 72.</summary>
    public double? Resolution { get; set; }

    [JsonRequired]
    public Guid DocumentId { get; set; }

    [JsonRequired]
    public int Width { get; set; }

    [JsonRequired]
    public int Height { get; set; }

    public Guid? ActiveLayerId { get; set; }

    [JsonRequired]
    public List<ProjectLayerRecord> Layers { get; set; } = new();

    /// <summary>Alignment guides. Missing on versions 1–7.</summary>
    public List<CanvasGuide>? Guides { get; set; }

    public ProjectTimeline? Timeline { get; set; }
    public List<ProjectMediaAsset>? Media { get; set; }
}
