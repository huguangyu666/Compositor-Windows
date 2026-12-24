using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit and stress coverage for <see cref="LensOpticsPresetLibrary"/>: every canvas from a thumbnail
/// to a one-pixel strip, the four effects' non-empty change on a real plate, the identities a zero
/// parameter must leave byte-identical, the direction a bulge and a pinch actually move a subject,
/// the strictly closed vignette clip, and a single undo that puts layers, images, clips and pixels
/// back exactly as they were.
/// </summary>
public sealed class LensOpticsPresetLibraryTests
{
    private const int Start = 20;
    private const int End = 60;
    private const int Mid = (Start + End) / 2;

    private static readonly string[] Effects = ["fisheye", "chromatic", "tiltShift", "vignette"];

    public static TheoryData<int, int, string> CanvasEffects()
    {
        var data = new TheoryData<int, int, string>();
        foreach (var (width, height) in new[] { (320, 180), (64, 64), (3, 3), (1, 800), (1024, 1) })
        foreach (string effect in Effects)
            data.Add(width, height, effect);
        return data;
    }

    public static TheoryData<string> EffectNames()
    {
        var data = new TheoryData<string>();
        foreach (string effect in Effects) data.Add(effect);
        return data;
    }

    /// <summary>A canvas-sized test plate: a soft checkerboard lit by a diagonal color ramp, so a radial
    /// resample, a channel split and a defocus all have real detail to move.</summary>
    private static Surface Plate(int width, int height)
    {
        var surface = new Surface(width, height);
        int spanX = Math.Max(1, width - 1), spanY = Math.Max(1, height - 1);
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            int tintY = y * 70 / spanY;
            for (int x = 0; x < width; x++)
            {
                bool light = ((x / 4) + (y / 4)) % 2 == 0;
                int shade = light ? 220 : 60;
                int tintX = x * 90 / spanX;
                int index = row + x * 4;
                surface.Pixels[index] = (byte)Math.Clamp(shade - tintX, 0, 255);
                surface.Pixels[index + 1] = (byte)Math.Clamp(shade - tintY, 0, 255);
                surface.Pixels[index + 2] = (byte)Math.Clamp(shade / 2 + tintX, 0, 255);
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }

    /// <summary>A black plate with one bright dot off the optical center, for measuring where the radial
    /// resample actually puts a subject.</summary>
    private static Surface DotPlate(int width, int height, int dotX, int dotY)
    {
        var surface = new Surface(width, height);
        for (int y = Math.Max(0, dotY - 2); y <= Math.Min(height - 1, dotY + 2); y++)
        {
            for (int x = Math.Max(0, dotX - 2); x <= Math.Min(width - 1, dotX + 2); x++)
            {
                int index = y * surface.Stride + x * 4;
                surface.Pixels[index] = 255;
                surface.Pixels[index + 1] = 255;
                surface.Pixels[index + 2] = 255;
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }

    /// <summary>Imports the test plate as the bottom-most drawable and returns its id.</summary>
    private static Guid PlateLayer(EditorDocument doc) =>
        doc.ImportImage(Plate(doc.Snapshot.Manifest.Width, doc.Snapshot.Manifest.Height), "Plate").Id;

    /// <summary>Applies one effect at its documented defaults and reports whether it was accepted.</summary>
    private static bool Apply(string effect, EditorDocument doc, Guid layerId) => effect switch
    {
        "fisheye" => LensOpticsPresetLibrary.ApplyFisheyeImpact(doc, layerId),
        "chromatic" => LensOpticsPresetLibrary.ApplyEdgeChromaticDispersion(doc, layerId),
        "tiltShift" => LensOpticsPresetLibrary.ApplyTiltShiftFocusBand(doc, layerId),
        "vignette" => LensOpticsPresetLibrary.ApplyAnamorphicVignette(doc, Start, End) is not null,
        _ => throw new ArgumentOutOfRangeException(nameof(effect), effect, "Unknown effect."),
    };

    /// <summary>Applies one effect with every amount at zero, the request that must be an identity.</summary>
    private static void ApplyZero(string effect, EditorDocument doc, Guid layerId)
    {
        switch (effect)
        {
            case "fisheye": Assert.True(LensOpticsPresetLibrary.ApplyFisheyeImpact(doc, layerId, 0)); break;
            case "chromatic": Assert.True(LensOpticsPresetLibrary.ApplyEdgeChromaticDispersion(doc, layerId, 0)); break;
            case "tiltShift": Assert.True(LensOpticsPresetLibrary.ApplyTiltShiftFocusBand(doc, layerId, .5, .28, 0)); break;
            case "vignette": Assert.Null(LensOpticsPresetLibrary.ApplyAnamorphicVignette(doc, Start, End, 0)); break;
            default: throw new ArgumentOutOfRangeException(nameof(effect), effect, "Unknown effect.");
        }
    }

    private static Surface Frame(EditorDocument doc, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render();

    private static byte[] FrameBytes(EditorDocument doc, int frame) => [.. Frame(doc, frame).Pixels];

    private static byte[] LayerBytes(EditorDocument doc, Guid layerId) => [.. doc.Snapshot.Images[layerId].Pixels];

    private static (byte R, byte G, byte B, byte A) PixelAt(Surface surface, int x, int y)
    {
        int index = y * surface.Stride + x * 4;
        return (surface.Pixels[index], surface.Pixels[index + 1], surface.Pixels[index + 2], surface.Pixels[index + 3]);
    }

    /// <summary>Asserts every stored surface is premultiplied: no channel may carry more than its alpha.</summary>
    private static void AssertPremultiplied(EditorDocument doc)
    {
        foreach (var image in doc.Snapshot.Images.Values)
        {
            for (int i = 0; i < image.Pixels.Length; i += 4)
            {
                Assert.True(image.Pixels[i] <= image.Pixels[i + 3] && image.Pixels[i + 1] <= image.Pixels[i + 3]
                    && image.Pixels[i + 2] <= image.Pixels[i + 3], "Generated pixels must stay premultiplied.");
            }
        }
    }

    [Theory]
    [MemberData(nameof(CanvasEffects))]
    public void EveryEffect_AppliesOnEveryCanvasAndRollsBackWithOneUndo(int width, int height, string effect)
    {
        var doc = EditorDocument.Create(width, height);
        Guid plate = PlateLayer(doc);
        int layers = doc.Snapshot.Manifest.Layers.Count, images = doc.Snapshot.Images.Count;
        byte[] pixels = LayerBytes(doc, plate);
        byte[] frame = FrameBytes(doc, Mid);

        Assert.True(Apply(effect, doc, plate), $"{effect} refused a {width}x{height} canvas.");
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        AssertPremultiplied(doc);
        Assert.Equal(effect == "vignette" ? layers + 1 : layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.True(doc.Snapshot.Images.Count >= images);

        Assert.True(doc.Undo());
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Equal(pixels, LayerBytes(doc, plate));
        Assert.Equal(frame, FrameBytes(doc, Mid));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Theory]
    [MemberData(nameof(EffectNames))]
    public void EveryEffect_ChangesWhatTheLayerOrFrameRenders(string effect)
    {
        var doc = EditorDocument.Create(320, 180);
        Guid plate = PlateLayer(doc);
        byte[] pixels = LayerBytes(doc, plate);
        byte[] frame = FrameBytes(doc, Mid);

        Assert.True(Apply(effect, doc, plate));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        if (effect == "vignette") Assert.NotEqual(frame, FrameBytes(doc, Mid));
        else Assert.NotEqual(pixels, LayerBytes(doc, plate));
    }

    [Theory]
    [MemberData(nameof(EffectNames))]
    public void EveryEffect_ZeroAmountIsAnIdentityThatWritesNothing(string effect)
    {
        var doc = EditorDocument.Create(320, 180);
        Guid plate = PlateLayer(doc);
        int layers = doc.Snapshot.Manifest.Layers.Count, images = doc.Snapshot.Images.Count;
        int history = doc.HistoryStates.Count;
        byte[] pixels = LayerBytes(doc, plate);
        byte[] frame = FrameBytes(doc, Mid);

        ApplyZero(effect, doc, plate);

        Assert.Equal(history, doc.HistoryStates.Count);
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Equal(pixels, LayerBytes(doc, plate));
        Assert.Equal(frame, FrameBytes(doc, Mid));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void Fisheye_BulgesWithPositivePowerAndPinchesWithNegative()
    {
        // A subject halfway out: a bulge must carry it further from the optical center, a pinch closer.
        var bulge = EditorDocument.Create(201, 101);
        Guid bulgeDot = bulge.ImportImage(DotPlate(201, 101, 150, 50), "Dot").Id;
        var pinch = EditorDocument.Create(201, 101);
        Guid pinchDot = pinch.ImportImage(DotPlate(201, 101, 150, 50), "Dot").Id;
        double authored = DotColumn(bulge.Snapshot.Images[bulgeDot]);
        Assert.InRange(authored, 149.5, 150.5);

        Assert.True(LensOpticsPresetLibrary.ApplyFisheyeImpact(bulge, bulgeDot, .5));
        Assert.True(LensOpticsPresetLibrary.ApplyFisheyeImpact(pinch, pinchDot, -.4));

        double bulged = DotColumn(bulge.Snapshot.Images[bulgeDot]);
        double pinched = DotColumn(pinch.Snapshot.Images[pinchDot]);
        Assert.True(bulged > authored + 3, $"Expected the subject to move outward into a bulge, got column {bulged:0.##}.");
        Assert.True(pinched < 148, $"Expected the subject to move inward into a pinch, got column {pinched:0.##}.");
        // The corner stays pinned, so neither direction invents pixels from outside the layer.
        AssertPremultiplied(bulge);
        AssertPremultiplied(pinch);
    }

    [Fact]
    public void Fisheye_KeepsAnOpaqueLayerOpaqueAcrossTheWholeGrid()
    {
        var doc = EditorDocument.Create(160, 90);
        Guid plate = doc.ImportImage(Plate(160, 90), "Plate").Id;

        Assert.True(LensOpticsPresetLibrary.ApplyFisheyeImpact(doc, plate, -.6));

        var resampled = doc.Snapshot.Images[plate];
        for (int i = 3; i < resampled.Pixels.Length; i += 4)
            Assert.Equal(255, (int)resampled.Pixels[i]);
    }

    [Fact]
    public void ChromaticSplit_KeepsTheCenterCrispAndSplitsTheCorners()
    {
        // 321 x 181 puts one pixel exactly on the optical center, where no shift exists at all.
        var doc = EditorDocument.Create(321, 181);
        Guid plate = doc.ImportImage(Plate(321, 181), "Plate").Id;
        var before = doc.Snapshot.Images[plate].Clone();

        Assert.True(LensOpticsPresetLibrary.ApplyEdgeChromaticDispersion(doc, plate, 6));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        AssertPremultiplied(doc);

        var after = doc.Snapshot.Images[plate];
        Assert.Equal(PixelAt(before, 160, 90), PixelAt(after, 160, 90));
        Assert.NotEqual(PixelAt(before, 0, 0), PixelAt(after, 0, 0));
        Assert.NotEqual(PixelAt(before, 320, 180), PixelAt(after, 320, 180));
        // Green is the plane that keeps its own pixel everywhere; only red and blue travel.
        Assert.Equal(PixelAt(before, 0, 0).A, PixelAt(after, 0, 0).A);
    }

    [Fact]
    public void TiltShift_KeepsTheFocusBandSharpAndDefocusesTowardTheEdges()
    {
        var doc = EditorDocument.Create(320, 180);
        Guid plate = doc.ImportImage(Plate(320, 180), "Plate").Id;
        var before = doc.Snapshot.Images[plate].Clone();

        // Band 0.28 of 180 rows around the middle keeps rows 65 through 114 on the focal plane.
        Assert.True(LensOpticsPresetLibrary.ApplyTiltShiftFocusBand(doc, plate, .5, .28, 6));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        AssertPremultiplied(doc);

        var after = doc.Snapshot.Images[plate];
        for (int x = 0; x < 320; x++) Assert.Equal(PixelAt(before, x, 90), PixelAt(after, x, 90));
        for (int x = 0; x < 320; x++) Assert.Equal(PixelAt(before, x, 65), PixelAt(after, x, 65));
        Assert.True(DifferingPixels(before, after) > 1_000, "Expected most of the frame to defocus.");
    }

    [Fact]
    public void TiltShift_BlursALayerWiderThanTheCanvasToo()
    {
        var doc = EditorDocument.Create(64, 64);
        Guid plate = doc.ImportImage(Plate(200, 40), "Strip").Id;
        var before = doc.Snapshot.Images[plate].Clone();

        Assert.True(LensOpticsPresetLibrary.ApplyTiltShiftFocusBand(doc, plate, .5, .2, 4));
        var after = doc.Snapshot.Images[plate];
        Assert.Equal(before.Width, after.Width);
        Assert.Equal(before.Height, after.Height);
        Assert.NotEqual(before.Pixels, after.Pixels);
    }

    [Fact]
    public void Vignette_DarkensTheTopAndBottomBeforeTheSides()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(LensOpticsPresetLibrary.ApplyAnamorphicVignette(doc, Start, End, .85, .45));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        AssertPremultiplied(doc);

        var rendered = Frame(doc, Mid);
        var center = PixelAt(rendered, 160, 90);
        var top = PixelAt(rendered, 160, 0);
        var side = PixelAt(rendered, 0, 90);
        var corner = PixelAt(rendered, 0, 0);

        Assert.True(center.G > 250, $"Expected an open middle, got {center}.");
        Assert.True(top.G < side.G, $"Expected an anamorphic shade to darken the top before the side, got top {top} and side {side}.");
        Assert.True(top.G < 200, $"Expected a shaded top edge, got {top}.");
        Assert.True(side.G > 240, $"Expected the sides to stay nearly open, got {side}.");
        Assert.True(corner.G < 120, $"Expected a dark corner, got {corner}.");
    }

    [Fact]
    public void Vignette_ClosesItsClipStrictlyInsideTheRequestedRange()
    {
        var doc = EditorDocument.Create(320, 180);
        Guid plate = PlateLayer(doc);
        var reference = EditorDocument.Create(320, 180);
        PlateLayer(reference);

        Assert.NotNull(LensOpticsPresetLibrary.ApplyAnamorphicVignette(doc, Start, End, .8));
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        var track = Assert.Single(timeline.Tracks);
        Assert.Equal(Start, track.InFrame);
        Assert.Equal(End, track.OutFrame);

        Assert.Equal(FrameBytes(reference, Start - 1), FrameBytes(doc, Start - 1));
        Assert.Equal(FrameBytes(reference, End), FrameBytes(doc, End));
        Assert.Equal(FrameBytes(reference, 0), FrameBytes(doc, 0));
        Assert.NotEqual(FrameBytes(reference, Mid), FrameBytes(doc, Mid));
        // The plate itself is never rewritten by the vignette layer.
        Assert.Equal(LayerBytes(reference, reference.Snapshot.Manifest.Layers[1].Id), LayerBytes(doc, plate));
    }

    [Fact]
    public void Vignette_RefusesUnusableRangesAndAZeroStrength()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count, history = doc.HistoryStates.Count;

        Assert.Null(LensOpticsPresetLibrary.ApplyAnamorphicVignette(doc, Start, Start));
        Assert.Null(LensOpticsPresetLibrary.ApplyAnamorphicVignette(doc, Start, Start - 10));
        Assert.Null(LensOpticsPresetLibrary.ApplyAnamorphicVignette(doc, -1, End));
        Assert.Null(LensOpticsPresetLibrary.ApplyAnamorphicVignette(doc, 0, ProjectTimeline.MaxFrames + 1));
        Assert.Null(LensOpticsPresetLibrary.ApplyAnamorphicVignette(doc, Start, End, 0));
        Assert.Null(LensOpticsPresetLibrary.ApplyAnamorphicVignette(doc, Start, End, -3));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(history, doc.HistoryStates.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void PixelEffects_RefuseLayersTheyCannotRewrite()
    {
        var doc = EditorDocument.Create(320, 180);
        Guid plate = doc.ImportImage(Plate(320, 180), "Plate").Id;
        var adjustment = doc.AddAdjustment(AdjustmentKind.CrossFlash);
        var text = doc.AddTextLayer(new LayerTextStyle { Content = "LENS", FontName = "Segoe UI", FontSize = 48 },
            new PointD(20, 40));
        Assert.NotNull(text);
        var folder = doc.GroupLayers([plate]);
        Assert.NotNull(folder);

        Guid[] refused = [Guid.NewGuid(), adjustment.Id, text!.Id, folder!.Id];
        int layers = doc.Snapshot.Manifest.Layers.Count, images = doc.Snapshot.Images.Count;
        int history = doc.HistoryStates.Count;
        foreach (var id in refused)
        {
            Assert.False(LensOpticsPresetLibrary.ApplyFisheyeImpact(doc, id));
            Assert.False(LensOpticsPresetLibrary.ApplyEdgeChromaticDispersion(doc, id));
            Assert.False(LensOpticsPresetLibrary.ApplyTiltShiftFocusBand(doc, id));
        }

        // A layer locked against pixel edits is the document's own refusal, and it writes nothing either.
        var locked = doc.ImportImage(Plate(64, 64), "Locked").Id;
        Assert.True(doc.SetLayerLocks(locked, LayerLocks.Pixels));
        byte[] pixels = LayerBytes(doc, locked);
        Assert.False(LensOpticsPresetLibrary.ApplyFisheyeImpact(doc, locked));
        Assert.False(LensOpticsPresetLibrary.ApplyEdgeChromaticDispersion(doc, locked));
        Assert.False(LensOpticsPresetLibrary.ApplyTiltShiftFocusBand(doc, locked));
        Assert.Equal(pixels, LayerBytes(doc, locked));

        Assert.Equal(layers + 1, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images + 1, doc.Snapshot.Images.Count);
        Assert.Equal(history + 1, doc.HistoryStates.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void NonFiniteAmounts_FallBackToTheDocumentedDefaults()
    {
        static (EditorDocument Doc, Guid Plate) Fixture()
        {
            var doc = EditorDocument.Create(160, 90);
            return (doc, doc.ImportImage(Plate(160, 90), "Plate").Id);
        }

        var (fallback, fallbackPlate) = Fixture();
        var (explicitDefaults, explicitPlate) = Fixture();
        Assert.True(LensOpticsPresetLibrary.ApplyFisheyeImpact(fallback, fallbackPlate, double.NaN));
        Assert.True(LensOpticsPresetLibrary.ApplyFisheyeImpact(explicitDefaults, explicitPlate));
        Assert.Equal(LayerBytes(explicitDefaults, explicitPlate), LayerBytes(fallback, fallbackPlate));

        (fallback, fallbackPlate) = Fixture();
        (explicitDefaults, explicitPlate) = Fixture();
        Assert.True(LensOpticsPresetLibrary.ApplyEdgeChromaticDispersion(fallback, fallbackPlate, double.PositiveInfinity));
        Assert.True(LensOpticsPresetLibrary.ApplyEdgeChromaticDispersion(explicitDefaults, explicitPlate));
        Assert.Equal(LayerBytes(explicitDefaults, explicitPlate), LayerBytes(fallback, fallbackPlate));

        (fallback, fallbackPlate) = Fixture();
        (explicitDefaults, explicitPlate) = Fixture();
        Assert.True(LensOpticsPresetLibrary.ApplyTiltShiftFocusBand(fallback, fallbackPlate, double.NaN, double.NaN, 6));
        Assert.True(LensOpticsPresetLibrary.ApplyTiltShiftFocusBand(explicitDefaults, explicitPlate));
        Assert.Equal(LayerBytes(explicitDefaults, explicitPlate), LayerBytes(fallback, fallbackPlate));

        var soft = EditorDocument.Create(160, 90);
        var exact = EditorDocument.Create(160, 90);
        Assert.NotNull(LensOpticsPresetLibrary.ApplyAnamorphicVignette(soft, Start, End, double.NaN, double.NaN));
        Assert.NotNull(LensOpticsPresetLibrary.ApplyAnamorphicVignette(exact, Start, End));
        Assert.Equal(FrameBytes(exact, Mid), FrameBytes(soft, Mid));
    }

    [Fact]
    public void OutOfRangeAmounts_AreClampedToTheAdvertisedRange()
    {
        static (EditorDocument Doc, Guid Plate) Fixture()
        {
            var doc = EditorDocument.Create(160, 90);
            return (doc, doc.ImportImage(Plate(160, 90), "Plate").Id);
        }

        var (clamped, clampedPlate) = Fixture();
        var (edge, edgePlate) = Fixture();
        Assert.True(LensOpticsPresetLibrary.ApplyFisheyeImpact(clamped, clampedPlate, 9999));
        Assert.True(LensOpticsPresetLibrary.ApplyFisheyeImpact(edge, edgePlate, LensOpticsPresetLibrary.MaxFisheyeK1));
        Assert.Equal(LayerBytes(edge, edgePlate), LayerBytes(clamped, clampedPlate));

        (clamped, clampedPlate) = Fixture();
        (edge, edgePlate) = Fixture();
        Assert.True(LensOpticsPresetLibrary.ApplyEdgeChromaticDispersion(clamped, clampedPlate, 9999));
        Assert.True(LensOpticsPresetLibrary.ApplyEdgeChromaticDispersion(edge, edgePlate,
            LensOpticsPresetLibrary.MaxChromaticShiftPx));
        Assert.Equal(LayerBytes(edge, edgePlate), LayerBytes(clamped, clampedPlate));

        (clamped, clampedPlate) = Fixture();
        (edge, edgePlate) = Fixture();
        Assert.True(LensOpticsPresetLibrary.ApplyTiltShiftFocusBand(clamped, clampedPlate, 4, -2, 9999));
        Assert.True(LensOpticsPresetLibrary.ApplyTiltShiftFocusBand(edge, edgePlate, 1, 0,
            LensOpticsPresetLibrary.MaxTiltShiftBlurRadius));
        Assert.Equal(LayerBytes(edge, edgePlate), LayerBytes(clamped, clampedPlate));

        var heavy = EditorDocument.Create(160, 90);
        var black = EditorDocument.Create(160, 90);
        Assert.NotNull(LensOpticsPresetLibrary.ApplyAnamorphicVignette(heavy, Start, End, 5, -5));
        Assert.NotNull(LensOpticsPresetLibrary.ApplyAnamorphicVignette(black, Start, End, 1, 0));
        Assert.Equal(FrameBytes(black, Mid), FrameBytes(heavy, Mid));
    }

    [Fact]
    public void RepeatedCalls_StackWithoutConflictingNamesOrIds()
    {
        var doc = EditorDocument.Create(320, 180);
        PlateLayer(doc);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        var first = LensOpticsPresetLibrary.ApplyAnamorphicVignette(doc, Start, End);
        var second = LensOpticsPresetLibrary.ApplyAnamorphicVignette(doc, Start, End);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first.Id, second.Id);
        Assert.NotEqual(first.Name, second.Name);
        Assert.Equal(layers + 2, doc.Snapshot.Manifest.Layers.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Id).Distinct().Count());
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Name).Distinct().Count());
        // Two vignettes land as two separate history steps.
        Assert.True(doc.Undo());
        Assert.Equal(layers + 1, doc.Snapshot.Manifest.Layers.Count);
        Assert.True(doc.Undo());
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void PixelEffects_RewriteAStripWiderThanTheCanvasAndKeepItsGrid()
    {
        var doc = EditorDocument.Create(48, 48);
        Guid strip = doc.ImportImage(Plate(180, 30), "Strip").Id;
        var source = doc.Snapshot.Images[strip];

        Assert.True(LensOpticsPresetLibrary.ApplyFisheyeImpact(doc, strip, .3));
        Assert.True(LensOpticsPresetLibrary.ApplyEdgeChromaticDispersion(doc, strip, 4));
        Assert.True(LensOpticsPresetLibrary.ApplyTiltShiftFocusBand(doc, strip, .5, .3, 3));

        var result = doc.Snapshot.Images[strip];
        Assert.Equal(source.Width, result.Width);
        Assert.Equal(source.Height, result.Height);
        Assert.NotEqual(source.Pixels, result.Pixels);
        AssertPremultiplied(doc);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Theory]
    [MemberData(nameof(EffectNames))]
    public void SameArgumentsAlwaysProduceTheSameBytes(string effect)
    {
        var first = EditorDocument.Create(320, 180);
        var second = EditorDocument.Create(320, 180);
        Guid firstPlate = PlateLayer(first), secondPlate = PlateLayer(second);

        Assert.True(Apply(effect, first, firstPlate));
        Assert.True(Apply(effect, second, secondPlate));

        foreach (int frame in new[] { Start, Mid, End - 1 })
            Assert.Equal(FrameBytes(first, frame), FrameBytes(second, frame));
    }

    /// <summary>How many pixel centers two same-sized surfaces disagree about.</summary>
    private static int DifferingPixels(Surface left, Surface right)
    {
        Assert.Equal(left.Width, right.Width);
        Assert.Equal(left.Height, right.Height);
        int differing = 0;
        for (int y = 0; y < left.Height; y++)
        {
            for (int x = 0; x < left.Width; x++)
                if (PixelAt(left, x, y) != PixelAt(right, x, y)) differing++;
        }
        return differing;
    }

    /// <summary>Where the light of the dot ended up: the x centroid of the plate's column brightness.</summary>
    private static double DotColumn(Surface surface)
    {
        double weight = 0, weighted = 0;
        for (int x = 0; x < surface.Width; x++)
        {
            int total = 0;
            for (int y = 0; y < surface.Height; y++) total += surface.Pixels[y * surface.Stride + x * 4 + 1];
            if (total == 0) continue;
            weight += total;
            weighted += (double)total * x;
        }
        return weight == 0 ? 0 : weighted / weight;
    }
}
