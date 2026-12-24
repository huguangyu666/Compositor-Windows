using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit and stress coverage for <see cref="HomelanderVfxLibrary"/>: extreme canvases, rejected
/// arguments, closed clip ranges, byte-identical determinism and complete single-step undo.
/// </summary>
public sealed class HomelanderVfxLibraryTests
{
    private const int Start = 20;
    private const int End = 50;
    private const int Mid = (Start + End) / 2;

    private static readonly string[] Presets =
        ["sunburst", "bars", "stripes", "flood", "title", "lightning", "laser"];

    public static TheoryData<int, int, string> CanvasPresets()
    {
        var data = new TheoryData<int, int, string>();
        foreach (var (width, height) in new[] { (320, 180), (64, 64), (1080, 1920), (1, 800), (1024, 1) })
        foreach (string preset in Presets)
            data.Add(width, height, preset);
        return data;
    }

    /// <summary>Applies one preset over <c>[start, end)</c> and reports whether it was accepted.</summary>
    private static bool Apply(string preset, EditorDocument doc, int start, int end) => preset switch
    {
        "sunburst" => HomelanderVfxLibrary.ApplyPerspectiveSunburstFloor(doc, start, end) is not null,
        "bars" => HomelanderVfxLibrary.ApplySlantedCrimsonBars(doc, start, end) is not null,
        "stripes" => HomelanderVfxLibrary.ApplyCrimsonStripeBackdrop(doc, start, end) is not null,
        "flood" => HomelanderVfxLibrary.ApplyCrimsonSilhouetteFlood(doc, start, start + 6, end) is not null,
        "title" => HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(doc, "THE BOYS", start, end) is not null,
        "lightning" => HomelanderVfxLibrary.ApplyJaggedLightningSplit(doc, start, end) is not null,
        "laser" => HomelanderVfxLibrary.ApplyDualLaserEyes(doc, 0.45, 0.38, 0.55, 0.38, start, end),
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "Unknown preset."),
    };

    private static Surface Frame(EditorDocument doc, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render();

    private static byte[] FrameBytes(EditorDocument doc, int frame) => [.. Frame(doc, frame).Pixels];

    private static Surface SolidFill(int width, int height, byte r, byte g, byte b)
    {
        var surface = new Surface(width, height);
        for (int index = 0; index < surface.Pixels.Length; index += 4)
        {
            surface.Pixels[index] = r; surface.Pixels[index + 1] = g; surface.Pixels[index + 2] = b; surface.Pixels[index + 3] = 255;
        }
        return surface;
    }

    /// <summary>
    /// The laser flares only add light, which is invisible over the default white canvas, so every
    /// document that renders them first gets the dark silhouette stage they are designed for.
    /// </summary>
    private static void Prepare(string preset, EditorDocument doc)
    {
        if (preset != "laser") return;
        doc.ImportImage(SolidFill(doc.Snapshot.Manifest.Width, doc.Snapshot.Manifest.Height, 12, 10, 14), "Stage");
    }

    private static (byte R, byte G, byte B, byte A) PixelAt(Surface surface, int x, int y)
    {
        int index = y * surface.Stride + x * 4;
        return (surface.Pixels[index], surface.Pixels[index + 1], surface.Pixels[index + 2], surface.Pixels[index + 3]);
    }

    /// <summary>Asserts every track the preset added clips strictly inside the requested range.</summary>
    private static void AssertClipsInside(EditorDocument doc, int startFrame, int endFrame)
    {
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.NotEmpty(timeline.Tracks);
        foreach (var track in timeline.Tracks)
        {
            Assert.True(track.InFrame >= startFrame, $"A layer starts at {track.InFrame}, before the requested {startFrame}.");
            Assert.True(track.OutFrame <= endFrame, $"A layer runs to {track.OutFrame}, past the requested {endFrame}.");
            Assert.True(track.OutFrame > track.InFrame, "A clip must stay open for at least one frame.");
        }
    }

    [Theory]
    [MemberData(nameof(CanvasPresets))]
    public void EveryPreset_BuildsAValidProjectOnEveryCanvas(int width, int height, string preset)
    {
        var doc = EditorDocument.Create(width, height);
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(Apply(preset, doc, Start, End), $"{preset} refused a {width}x{height} canvas.");
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.Snapshot.Manifest.Layers.Count > before);
        AssertClipsInside(doc, Start, End);

        // The generated surfaces must be premultiplied: no pixel may carry more color than alpha.
        foreach (var image in doc.Snapshot.Images.Values)
            for (int i = 0; i < image.Pixels.Length; i += 4)
                Assert.True(image.Pixels[i] <= image.Pixels[i + 3] && image.Pixels[i + 1] <= image.Pixels[i + 3]
                    && image.Pixels[i + 2] <= image.Pixels[i + 3], "Generated pixels must stay premultiplied.");
    }

    [Theory]
    [InlineData("sunburst")]
    [InlineData("bars")]
    [InlineData("stripes")]
    [InlineData("flood")]
    [InlineData("title")]
    [InlineData("lightning")]
    public void InvertedShortAndOutOfBoundsRangesReturnNullWithoutTouchingTheDocument(string preset)
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count, images = doc.Snapshot.Images.Count;
        var created = preset switch
        {
            "sunburst" => HomelanderVfxLibrary.ApplyPerspectiveSunburstFloor(doc, 20, 20),
            "bars" => HomelanderVfxLibrary.ApplySlantedCrimsonBars(doc, -1, 30),
            "stripes" => HomelanderVfxLibrary.ApplyCrimsonStripeBackdrop(doc, 30, 20),
            "flood" => HomelanderVfxLibrary.ApplyCrimsonSilhouetteFlood(doc, 20, 21, 60),
            "title" => HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(doc, "THE BOYS", 20, 22),
            _ => HomelanderVfxLibrary.ApplyJaggedLightningSplit(doc, 0, ProjectTimeline.MaxFrames + 1),
        };

        Assert.Null(created);
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void LaserEyesRejectBadRangesAndNonFiniteCoordinates()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.False(HomelanderVfxLibrary.ApplyDualLaserEyes(doc, 0.45, 0.38, 0.55, 0.38, -1, 30));
        Assert.False(HomelanderVfxLibrary.ApplyDualLaserEyes(doc, 0.45, 0.38, 0.55, 0.38, 30, 20));
        Assert.False(HomelanderVfxLibrary.ApplyDualLaserEyes(doc, 0.45, 0.38, 0.55, 0.38, 10, 12));
        Assert.False(HomelanderVfxLibrary.ApplyDualLaserEyes(doc, 0.45, 0.38, 0.55, 0.38, 0, ProjectTimeline.MaxFrames + 1));
        Assert.False(HomelanderVfxLibrary.ApplyDualLaserEyes(doc, double.NaN, 0.38, 0.55, 0.38, 0, 30));
        Assert.False(HomelanderVfxLibrary.ApplyDualLaserEyes(doc, 0.45, double.PositiveInfinity, 0.55, 0.38, 0, 30));
        Assert.False(HomelanderVfxLibrary.ApplyDualLaserEyes(doc, 0.45, 0.38, double.NegativeInfinity, 0.38, 0, 30));
        Assert.False(HomelanderVfxLibrary.ApplyDualLaserEyes(doc, 0.45, 0.38, 0.55, double.NaN, 0, 30));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
    }

    [Fact]
    public void TitleCardRejectsBlankAndUnrasterizableCaptions()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.Null(HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(doc, "", 0, 30));
        Assert.Null(HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(doc, "  \t\r\n ", 0, 30));
        Assert.Null(HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(doc, new string('W', 4_000), 0, 30));
        Assert.Null(HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(doc, new string('W', 100_001), 0, 30));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
    }

    [Theory]
    [InlineData("sunburst")]
    [InlineData("bars")]
    [InlineData("stripes")]
    [InlineData("flood")]
    [InlineData("title")]
    [InlineData("lightning")]
    [InlineData("laser")]
    public void NothingRendersOutsideTheRequestedRange(string preset)
    {
        var doc = EditorDocument.Create(320, 180);
        Prepare(preset, doc);
        byte[] outsideBefore = FrameBytes(doc, Start - 1);
        byte[] endFrameBefore = FrameBytes(doc, End);

        Assert.True(Apply(preset, doc, Start, End));
        AssertClipsInside(doc, Start, End);

        // Frames on either side of the clip must be pixel-identical to the untouched frame.
        Assert.Equal(outsideBefore, FrameBytes(doc, Start - 1));
        Assert.Equal(endFrameBefore, FrameBytes(doc, End));
        Assert.Equal(outsideBefore, FrameBytes(doc, 0));
        Assert.Equal(outsideBefore, FrameBytes(doc, 179));

        // ...while the middle of the clip is unmistakably changed.
        Assert.NotEqual(outsideBefore, FrameBytes(doc, Mid));
    }

    [Theory]
    [InlineData("sunburst")]
    [InlineData("bars")]
    [InlineData("stripes")]
    [InlineData("flood")]
    [InlineData("title")]
    [InlineData("lightning")]
    [InlineData("laser")]
    public void SameArgumentsAlwaysRenderTheSameBytes(string preset)
    {
        var first = EditorDocument.Create(320, 180);
        var second = EditorDocument.Create(320, 180);
        Prepare(preset, first);
        Prepare(preset, second);

        Assert.True(Apply(preset, first, Start, End));
        Assert.True(Apply(preset, second, Start, End));

        foreach (int frame in new[] { Start, Mid, End - 1 })
            Assert.Equal(FrameBytes(first, frame), FrameBytes(second, frame));
    }

    [Theory]
    [InlineData("sunburst")]
    [InlineData("bars")]
    [InlineData("stripes")]
    [InlineData("flood")]
    [InlineData("title")]
    [InlineData("lightning")]
    [InlineData("laser")]
    public void OneUndoRestoresLayersImagesTimelineAndPixels(string preset)
    {
        var doc = EditorDocument.Create(320, 180);
        Prepare(preset, doc);
        int layers = doc.Snapshot.Manifest.Layers.Count;
        int images = doc.Snapshot.Images.Count;
        byte[] before = FrameBytes(doc, Mid);

        Assert.True(Apply(preset, doc, Start, End));
        Assert.NotEqual(before, FrameBytes(doc, Mid));

        Assert.True(doc.Undo());
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(before, FrameBytes(doc, Mid));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Theory]
    [InlineData("sunburst")]
    [InlineData("bars")]
    [InlineData("stripes")]
    [InlineData("flood")]
    [InlineData("title")]
    [InlineData("lightning")]
    [InlineData("laser")]
    public void RepeatedCallsStackWithoutConflictingNamesOrIds(string preset)
    {
        var doc = EditorDocument.Create(320, 180);
        Prepare(preset, doc);
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(Apply(preset, doc, Start, End));
        int once = doc.Snapshot.Manifest.Layers.Count;
        Assert.True(Apply(preset, doc, Start, End));
        Assert.Equal(before + 2 * (once - before), doc.Snapshot.Manifest.Layers.Count);

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Id).Distinct().Count());
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Name).Distinct().Count());
        AssertClipsInside(doc, Start, End);

        Assert.True(doc.Undo());
        Assert.Equal(once, doc.Snapshot.Manifest.Layers.Count);
        Assert.True(doc.Undo());
        Assert.Equal(before, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Theory]
    [InlineData("sunburst")]
    [InlineData("bars")]
    [InlineData("stripes")]
    [InlineData("flood")]
    [InlineData("title")]
    [InlineData("lightning")]
    [InlineData("laser")]
    public void NonFiniteParametersFallBackToTheirDefaults(string preset)
    {
        var fine = EditorDocument.Create(320, 180);
        var fallback = EditorDocument.Create(320, 180);
        Prepare(preset, fine);
        Prepare(preset, fallback);

        switch (preset)
        {
            case "sunburst":
                Assert.NotNull(HomelanderVfxLibrary.ApplyPerspectiveSunburstFloor(fine, Start, End));
                Assert.NotNull(HomelanderVfxLibrary.ApplyPerspectiveSunburstFloor(fallback, Start, End, double.NaN, 14));
                Assert.NotNull(HomelanderVfxLibrary.ApplyPerspectiveSunburstFloor(fallback, Start, End, double.PositiveInfinity, 14));
                break;
            case "bars":
                Assert.NotNull(HomelanderVfxLibrary.ApplySlantedCrimsonBars(fine, Start, End));
                Assert.NotNull(HomelanderVfxLibrary.ApplySlantedCrimsonBars(fallback, Start, End, double.NaN, double.PositiveInfinity));
                break;
            case "stripes":
                Assert.NotNull(HomelanderVfxLibrary.ApplyCrimsonStripeBackdrop(fine, Start, End));
                Assert.NotNull(HomelanderVfxLibrary.ApplyCrimsonStripeBackdrop(fallback, Start, End, 5, double.NaN));
                break;
            case "flood":
                Assert.NotNull(HomelanderVfxLibrary.ApplyCrimsonSilhouetteFlood(fine, Start, Start + 6, End));
                Assert.NotNull(HomelanderVfxLibrary.ApplyCrimsonSilhouetteFlood(fallback, Start, Start + 6, End));
                break;
            case "title":
                Assert.NotNull(HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(fine, "THE BOYS", Start, End));
                Assert.NotNull(HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(fallback, "THE BOYS", Start, End, double.NaN, double.NaN, double.NaN));
                break;
            case "lightning":
                Assert.NotNull(HomelanderVfxLibrary.ApplyJaggedLightningSplit(fine, Start, End));
                Assert.NotNull(HomelanderVfxLibrary.ApplyJaggedLightningSplit(fallback, Start, End, double.NaN, double.NegativeInfinity));
                break;
            default:
                Assert.True(HomelanderVfxLibrary.ApplyDualLaserEyes(fine, 0.45, 0.38, 0.55, 0.38, Start, End));
                Assert.True(HomelanderVfxLibrary.ApplyDualLaserEyes(fallback, 0.45, 0.38, 0.55, 0.38, Start, End, double.NaN));
                break;
        }

        Assert.Equal(FrameBytes(fine, Mid), FrameBytes(fallback, Mid));
    }

    [Fact]
    public void TwinLaserEyes_IgniteBothFlaresAndRestoreOnUndo()
    {
        var doc = EditorDocument.Create(320, 180);
        doc.ImportImage(SolidFill(320, 180, 12, 10, 14), "Stage");
        int before = doc.Snapshot.Manifest.Layers.Count;
        byte[] untouched = FrameBytes(doc, Start);

        Assert.True(HomelanderVfxLibrary.ApplyDualLaserEyes(doc, 0.35, 0.40, 0.65, 0.40, Start, End));
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(2, timeline.Tracks.Count);
        Assert.All(timeline.Tracks, track =>
        {
            Assert.Equal(Start, track.InFrame);
            Assert.Equal(End, track.OutFrame);
            Assert.NotEmpty(track.EffectAmount);
        });
        Assert.Contains(timeline.Tracks, track => track.EffectAmount.Any(key => key.Value > 80));
        Assert.Equal(untouched, FrameBytes(doc, Start));
        Assert.NotEqual(untouched, FrameBytes(doc, Start + 3));

        Assert.True(doc.Undo());
        Assert.Equal(before, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void CrimsonFlood_DarkVoidThenBloodFloodThenTitleVoid()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(HomelanderVfxLibrary.ApplyCrimsonSilhouetteFlood(doc, 0, 15, 30));
        Assert.NotNull(HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(doc, "THE BOYS", 30, 60));
        Assert.NotNull(HomelanderVfxLibrary.ApplyJaggedLightningSplit(doc, 60, 90));
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        // Frame 25 is flooded blood-red (R > 180, G < 40).
        var flooded = PixelAt(Frame(doc, 25), 0, 0);
        Assert.True(flooded.R > 180 && flooded.G < 40, $"Expected a crimson flood, got {flooded}.");

        // Frame 75 has a pitch-black left side and an opaque right side.
        var split = Frame(doc, 75);
        Assert.True(PixelAt(split, 0, 0).R < 20 && PixelAt(split, 0, 0).A == 255);
        Assert.True(PixelAt(split, 319, 179).R > 200);

        // Frame 40 sits inside the 3D title card's pitch-black void.
        var titled = PixelAt(Frame(doc, 40), 0, 179);
        Assert.True(titled.R < 40 && titled.G < 40 && titled.B < 40);
    }

    [Fact]
    public void SingleFrameTitleCardStillSatisfiesTheMinimumSpan()
    {
        var doc = EditorDocument.Create(320, 180);

        // The card needs three frames so the slam-in spring has somewhere to land.
        Assert.Null(HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(doc, "THE", 10, 12));
        Assert.NotNull(HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(doc, "THE", 10, 13));
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        var title = doc.Snapshot.Manifest.Layers.Single(layer => layer.Text is not null);
        Assert.Equal(10, doc.Snapshot.Manifest.Timeline!.Tracks.Single(track => track.LayerId == title.Id).InFrame);
        Assert.True(title.Name.Length <= 60, $"Layer names must stay short, got {title.Name.Length} characters.");
        Assert.Equal("THE", title.Text!.Content);
    }

    [Fact]
    public void LongCaptionsAreTrimmedInTheLayerName()
    {
        var doc = EditorDocument.Create(320, 180);
        string caption = new('A', 200);

        Assert.NotNull(HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(doc, caption, Start, End));
        var title = doc.Snapshot.Manifest.Layers.Single(layer => layer.Text is not null);
        Assert.True(title.Name.Length <= 60, $"Layer names must stay short, got {title.Name.Length} characters.");
        Assert.Equal(caption, title.Text!.Content);
    }

    [Fact]
    public void DollyPushAndSlamThemesRampTheirKeyframes()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(HomelanderVfxLibrary.ApplyPerspectiveSunburstFloor(doc, 0, 40));

        var track = doc.Snapshot.Manifest.Timeline!.Tracks.Single();
        Assert.Equal(1.0, track.ScaleX[0].Value, 6);
        Assert.True(track.ScaleX[^1].Value > 1.1, "The dolly push should end scaled up.");
        Assert.Equal(39, track.ScaleX[^1].Frame);
        Assert.Equal(0, track.InFrame);
        Assert.Equal(40, track.OutFrame);
    }
}
