using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The smart-crop and composition engine: exact off-center subject measurement from an alpha matte,
/// the luminance fallback an opaque raster needs, the five composition points solved at document
/// precision, the safe-fit cap that keeps a 72% subject inside the frame, fully transparent and
/// unmeasurable layers refused without a write, and the single undo step that puts the placement back.
/// </summary>
public sealed class SmartCropAndRuleOfThirdsLibraryTests
{
    // A 1000 x 800 stage and a 200 x 160 source keep every expected number exact well past nine decimals.
    private const int CanvasWidth = 1000, CanvasHeight = 800;
    private const int ImageWidth = 200, ImageHeight = 160;

    // The subject occupies the off-center box x 60..159, y 30..109 of the source: 100 by 80 pixels.
    private const int SubjectLeft = 60, SubjectTop = 30, SubjectRight = 159, SubjectBottom = 109;
    private const double SubjectCenterX = 110, SubjectCenterY = 70;

    // ---- detection ----

    [Fact]
    public void DetectionFindsTheOffCenterSubjectAndIgnoresFaintAlpha()
    {
        var surface = new Surface(64, 48);
        Fill(surface, 7, 5, 26, 14, 200, 90, 40, 255);
        // Alpha at or below the threshold is background even when it is not exactly zero.
        SetPixel(surface, 0, 0, 20, 20, 20, 8);
        SetPixel(surface, 63, 47, 20, 20, 20, SmartCropAndRuleOfThirdsLibrary.DefaultAlphaThreshold);

        var bounds = SmartCropAndRuleOfThirdsLibrary.DetectSubjectBounds(surface);

        Assert.True(bounds.HasSubject);
        Assert.Equal((7, 5, 26, 14), (bounds.MinX, bounds.MinY, bounds.MaxX, bounds.MaxY));
        Assert.Equal(20, bounds.Width);
        Assert.Equal(10, bounds.Height);
        // The centroid is the mean of the pixel centers: (7 + 27) / 2 and (5 + 15) / 2.
        Assert.Equal(17, bounds.CenterX, 12);
        Assert.Equal(10, bounds.CenterY, 12);
        Assert.Equal(200d / (64 * 48), bounds.CoverageRatio, 12);
    }

    [Fact]
    public void PackedRgbaDetectionReadsTheSameBoxAsASurface()
    {
        var surface = new Surface(40, 30);
        Fill(surface, 5, 6, 24, 25, 10, 120, 240, 255);
        var packed = new byte[40 * 30 * 4];
        for (int y = 0; y < surface.Height; y++)
            surface.Pixels.AsSpan(y * surface.Stride, 40 * 4).CopyTo(packed.AsSpan(y * 40 * 4, 40 * 4));

        var fromSpan = SmartCropAndRuleOfThirdsLibrary.DetectSubjectBoundsRgba(packed, 40, 30);
        var fromSurface = SmartCropAndRuleOfThirdsLibrary.DetectSubjectBounds(surface);

        Assert.Equal(fromSurface, fromSpan);
        Assert.Equal((5, 6, 24, 25), (fromSpan.MinX, fromSpan.MinY, fromSpan.MaxX, fromSpan.MaxY));
        Assert.Equal(15, fromSpan.Width);
        Assert.Equal(20, fromSpan.Height);
        Assert.Equal(20, fromSpan.CenterX, 12); // (5 + 25) / 2
        Assert.Equal(16, fromSpan.CenterY, 12); // (6 + 26) / 2
        Assert.Equal(300d / (40 * 30), fromSpan.CoverageRatio, 12);
    }

    [Fact]
    public void OpaquePlateFallsBackToLuminanceSalience()
    {
        // No transparency anywhere, so the alpha matte cannot say what the subject is. The black field
        // and bright interior box must still measure as the box.
        var surface = new Surface(100, 80);
        for (int y = 0; y < surface.Height; y++)
            for (int x = 0; x < surface.Width; x++)
                SetPixel(surface, x, y, 0, 0, 0, 255);
        Fill(surface, 30, 20, 59, 49, 240, 240, 240, 255);

        var bounds = SmartCropAndRuleOfThirdsLibrary.DetectSubjectBounds(surface);

        Assert.True(bounds.HasSubject);
        Assert.Equal((30, 20, 59, 49), (bounds.MinX, bounds.MinY, bounds.MaxX, bounds.MaxY));
        Assert.Equal(45, bounds.CenterX, 12);
        Assert.Equal(35, bounds.CenterY, 12);
        Assert.Equal(900d / (100 * 80), bounds.CoverageRatio, 12);
    }

    [Fact]
    public void FullyTransparentRasterHasNoSubjectAndFramingIsRefused()
    {
        var surface = new Surface(40, 30);
        var bounds = SmartCropAndRuleOfThirdsLibrary.DetectSubjectBounds(surface);
        Assert.False(bounds.HasSubject);
        Assert.Equal(0, bounds.Width);
        Assert.Equal(0, bounds.Height);
        Assert.Equal(0, bounds.CoverageRatio);

        var document = Document(out var layer, surface);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.Null(SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(document, layer.Id, "center-hero", .5));
        Assert.False(document.CanUndo);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void EmptyRasterAndShortBufferAreAnsweredWithoutMeasuringGarbage()
    {
        Assert.False(SmartCropAndRuleOfThirdsLibrary.DetectSubjectBoundsRgba(ReadOnlySpan<byte>.Empty, 0, 10).HasSubject);
        Assert.False(SmartCropAndRuleOfThirdsLibrary.DetectSubjectBoundsRgba(ReadOnlySpan<byte>.Empty, 10, 0).HasSubject);
        Assert.Throws<ArgumentException>(() =>
            SmartCropAndRuleOfThirdsLibrary.DetectSubjectBoundsRgba(new byte[10], 4, 4));
    }

    // ---- composition points ----

    public static TheoryData<string, double, double> CompositionPoints => new()
    {
        { "center-hero", .5, .5 },
        { "rule-of-thirds-left", 1d / 3, 1d / 3 },
        { "rule-of-thirds-right", 2d / 3, 1d / 3 },
        { "golden-left", SmartCropAndRuleOfThirdsLibrary.GoldenInset, SmartCropAndRuleOfThirdsLibrary.GoldenInset },
        { "golden-right", SmartCropAndRuleOfThirdsLibrary.GoldenSection, SmartCropAndRuleOfThirdsLibrary.GoldenInset },
    };

    /// <summary>
    /// All five composition points at a 50% subject height: the scale is the requested 5x (400 / 80),
    /// the subject centroid lands exactly on the anchor, and the subject box height is exactly half the
    /// canvas. At this fraction no safe-fit cap engages, so this is the placement math on its own.
    /// </summary>
    [Theory]
    [MemberData(nameof(CompositionPoints))]
    public void EveryCompositionPointLandsTheSubjectCentroidExactly(string mode, double anchorX, double anchorY)
    {
        var document = Document(out var layer);

        var result = SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(document, layer.Id, mode, .5);

        Assert.NotNull(result);
        Assert.Equal(mode, result.CompositionMode);
        Assert.True(result.Changed);
        Assert.False(result.Clamped);
        Assert.Equal(5, result.Scale, 9);
        Assert.Equal(.5, result.TargetHeightFraction, 12);
        Assert.Equal(.5, result.AppliedHeightFraction, 9);
        Assert.Equal(CanvasWidth * anchorX, result.AnchorX, 9);
        Assert.Equal(CanvasHeight * anchorY, result.AnchorY, 9);
        Assert.Equal(result.AnchorX, result.SubjectCenterX, 9);
        Assert.Equal(result.AnchorY, result.SubjectCenterY, 9);
        // The measured source box is reported alongside the placement that resulted from it.
        Assert.Equal((SubjectLeft, SubjectTop, SubjectRight, SubjectBottom),
            (result.Subject.MinX, result.Subject.MinY, result.Subject.MaxX, result.Subject.MaxY));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var framed = document.Snapshot.Manifest.Layers.Single();
        Assert.Equal(ImageWidth * 5, framed.Transform.Size.Width, 9);
        Assert.Equal(ImageHeight * 5, framed.Transform.Size.Height, 9);
        Assert.Equal(0, framed.Transform.Rotation);
        Assert.False(framed.Transform.FlipX);
        Assert.False(framed.Transform.FlipY);
        // Recomputed from the written transform, the centroid sits on the anchor and the box is 400 tall.
        double centroidX = framed.Transform.Origin.X + SubjectCenterX / ImageWidth * framed.Transform.Size.Width;
        double centroidY = framed.Transform.Origin.Y + SubjectCenterY / ImageHeight * framed.Transform.Size.Height;
        double subjectTop = framed.Transform.Origin.Y + SubjectTop / (double)ImageHeight * framed.Transform.Size.Height;
        double subjectBottom = framed.Transform.Origin.Y + (SubjectBottom + 1) / (double)ImageHeight * framed.Transform.Size.Height;
        Assert.Equal(CanvasWidth * anchorX, centroidX, 9);
        Assert.Equal(CanvasHeight * anchorY, centroidY, 9);
        Assert.Equal(CanvasHeight * .5, subjectBottom - subjectTop, 9);
    }

    [Fact]
    public void DefaultSeventyTwoPercentIsCappedAtAThirdsAnchorSoTheSubjectStaysInside()
    {
        // A subject centered on a thirds intersection can be at most 2/3 of the canvas tall before it
        // crosses an edge: 72% is reduced to 66.67% instead of losing the top of the subject.
        var document = Document(out var layer);

        var result = SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(document, layer.Id);

        Assert.NotNull(result);
        Assert.Equal("rule-of-thirds-right", result.CompositionMode);
        Assert.Equal(.72, result.TargetHeightFraction, 12);
        Assert.True(result.Clamped);
        Assert.Equal(2d / 3, result.AppliedHeightFraction, 9);

        var framed = document.Snapshot.Manifest.Layers.Single();
        double left = framed.Transform.Origin.X + SubjectLeft / (double)ImageWidth * framed.Transform.Size.Width;
        double right = framed.Transform.Origin.X + (SubjectRight + 1) / (double)ImageWidth * framed.Transform.Size.Width;
        double top = framed.Transform.Origin.Y + SubjectTop / (double)ImageHeight * framed.Transform.Size.Height;
        double bottom = framed.Transform.Origin.Y + (SubjectBottom + 1) / (double)ImageHeight * framed.Transform.Size.Height;
        Assert.InRange(left, 0d, (double)CanvasWidth);
        Assert.InRange(right, 0d, (double)CanvasWidth);
        Assert.InRange(top, 0d, (double)CanvasHeight);
        Assert.InRange(bottom, 0d, (double)CanvasHeight);
        Assert.Equal(CanvasWidth, right, 9);
        Assert.Equal(0, top, 9);
        Assert.Equal(result.AnchorX, framed.Transform.Origin.X + SubjectCenterX / ImageWidth * framed.Transform.Size.Width, 9);
    }

    [Fact]
    public void GoldenSectionConstantsAndModeNamesAreStable()
    {
        Assert.Equal(5, SmartCropAndRuleOfThirdsLibrary.CompositionModes.Count);
        string[] modes = ["center-hero", "rule-of-thirds-left", "rule-of-thirds-right", "golden-left", "golden-right"];
        Assert.Equal(modes, SmartCropAndRuleOfThirdsLibrary.CompositionModes);

        Assert.True(SmartCropAndRuleOfThirdsLibrary.TryParseCompositionMode("RuleOfThirdsRight", out var camel));
        Assert.Equal("rule-of-thirds-right", camel);
        Assert.True(SmartCropAndRuleOfThirdsLibrary.TryParseCompositionMode("golden_left", out var punctuation));
        Assert.Equal("golden-left", punctuation);
        Assert.False(SmartCropAndRuleOfThirdsLibrary.TryParseCompositionMode("rule-of-fifths", out _));
        Assert.False(SmartCropAndRuleOfThirdsLibrary.TryParseCompositionMode(null, out _));

        Assert.Equal((.5, .5), SmartCropAndRuleOfThirdsLibrary.CompositionAnchor("center-hero"));
        Assert.Equal((1d / 3, 1d / 3), SmartCropAndRuleOfThirdsLibrary.CompositionAnchor("rule-of-thirds-left"));
        Assert.Equal((2d / 3, 1d / 3), SmartCropAndRuleOfThirdsLibrary.CompositionAnchor("rule-of-thirds-right"));
        Assert.Equal(.6180339887498949, SmartCropAndRuleOfThirdsLibrary.GoldenSection, 12);
        Assert.Equal(1 - SmartCropAndRuleOfThirdsLibrary.GoldenSection, SmartCropAndRuleOfThirdsLibrary.GoldenInset, 12);
        Assert.Throws<ArgumentException>(() => SmartCropAndRuleOfThirdsLibrary.CompositionAnchor("rule-of-fifths"));
    }

    // ---- refusals and history ----

    [Theory]
    [InlineData("rule-of-fifths", .5)]
    [InlineData("rule-of-thirds-right", 0)]
    [InlineData("rule-of-thirds-right", 1.2)]
    [InlineData("rule-of-thirds-right", double.NaN)]
    public void UnknownModesAndImpossibleFractionsAreRefusedWithoutAWrite(string mode, double fraction)
    {
        var document = Document(out var layer);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.Null(SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(document, layer.Id, mode, fraction));
        Assert.False(document.CanUndo);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void RotatedPlacementAndNonRasterLayersAreRefused()
    {
        var rotated = Document(out var tilted);
        Current(rotated).Transform.Rotation = 12;
        Assert.Null(SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(rotated, tilted.Id, "center-hero", .5));
        Assert.False(rotated.CanUndo);

        var folder = Document(out var group);
        Current(folder).IsGroup = true;
        Current(folder).ImageFile = null;
        Assert.Null(SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(folder, group.Id, "center-hero", .5));
        Assert.False(folder.CanUndo);
    }

    [Fact]
    public void OneUndoRestoresTheOriginalPlacementAndTheSingleHistoryStep()
    {
        var document = Document(out var layer);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Assert.False(document.CanUndo);

        var result = SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(document, layer.Id, "golden-left", .5);

        Assert.NotNull(result);
        Assert.True(result.Changed);
        Assert.True(document.CanUndo);
        ProjectValidator.Validate(document.Snapshot.Manifest);
        // The framing wrote a real placement, not the source rectangle.
        Assert.NotEqual(ManifestJson.Serialize(document.Snapshot.Manifest), before);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.False(document.CanUndo);
        Assert.True(document.CanRedo);
    }

    [Fact]
    public void FramingTheSamePointTwiceWritesNothingTheSecondTime()
    {
        var document = Document(out var layer);
        Assert.NotNull(SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(document, layer.Id, "center-hero", .5));
        string after = ManifestJson.Serialize(document.Snapshot.Manifest);

        var second = SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(document, layer.Id, "center-hero", .5);

        Assert.NotNull(second);
        Assert.False(second.Changed);
        Assert.Equal(after, ManifestJson.Serialize(document.Snapshot.Manifest));
        // Already at the same composition: the first framing is the only history step.
        Assert.True(document.Undo());
        Assert.False(document.CanUndo);
    }

    // ---- fixtures ----

    private static EditorDocument Document(out ProjectLayerRecord layer, Surface? surface = null)
    {
        surface ??= Plate();
        var id = Guid.NewGuid();
        layer = new ProjectLayerRecord
        {
            Id = id,
            Name = "Hero",
            IsVisible = true,
            ImageFile = ProjectValidator.Uuid(id) + ".png",
            Opacity = 1,
            BlendMode = LayerBlendMode.Normal,
            IsGroup = false,
            Transform = new LayerTransform
            {
                Origin = new PointD(0, 0),
                Size = new SizeD(surface.Width, surface.Height),
            },
        };
        var manifest = new ProjectManifest
        {
            DocumentId = Guid.NewGuid(),
            Width = CanvasWidth,
            Height = CanvasHeight,
            ActiveLayerId = id,
            Resolution = 72,
            Layers = [layer],
        };
        return new EditorDocument(new ProjectSnapshot
        {
            Manifest = manifest,
            Images = new Dictionary<Guid, Surface> { [id] = surface },
            Masks = new Dictionary<Guid, MaskSurface>(),
        });
    }

    /// <summary>The 200 x 160 source with the off-center 100 x 80 subject used by the framing tests.</summary>
    private static Surface Plate()
    {
        var surface = new Surface(ImageWidth, ImageHeight);
        Fill(surface, SubjectLeft, SubjectTop, SubjectRight, SubjectBottom, 200, 90, 40, 255);
        return surface;
    }

    private static ProjectLayerRecord Current(EditorDocument document) => document.Snapshot.Manifest.Layers.Single();

    private static void Fill(Surface surface, int left, int top, int right, int bottom, byte red, byte green, byte blue, byte alpha)
    {
        for (int y = top; y <= bottom; y++)
            for (int x = left; x <= right; x++)
                SetPixel(surface, x, y, red, green, blue, alpha);
    }

    private static void SetPixel(Surface surface, int x, int y, byte red, byte green, byte blue, byte alpha)
    {
        int at = y * surface.Stride + x * 4;
        surface.Pixels[at] = red;
        surface.Pixels[at + 1] = green;
        surface.Pixels[at + 2] = blue;
        surface.Pixels[at + 3] = alpha;
    }
}
