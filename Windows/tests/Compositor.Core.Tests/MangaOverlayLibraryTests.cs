using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit and stress coverage for <see cref="MangaOverlayLibrary"/>: every preset on extreme canvases,
/// rejected arguments, the closed clip range, byte-identical determinism, the rotated and drifting
/// oversized surfaces that must never uncover a canvas corner, and complete single-step undo.
/// </summary>
public sealed class MangaOverlayLibraryTests
{
    private const int Start = 20;
    private const int End = 50;
    private const int Mid = (Start + End) / 2;

    private static readonly string[] Overlays = ["radial", "directional", "halftone", "panel"];

    public static TheoryData<string> OverlayPresets()
    {
        var data = new TheoryData<string>();
        foreach (string overlay in Overlays) data.Add(overlay);
        return data;
    }

    public static TheoryData<int, int, string> CanvasPresets()
    {
        var data = new TheoryData<int, int, string>();
        foreach (var (width, height) in new[] { (320, 180), (64, 64), (1080, 1920) })
        foreach (string overlay in Overlays)
            data.Add(width, height, overlay);
        return data;
    }

    /// <summary>Applies one overlay over <c>[start, end)</c> and reports whether it was accepted.</summary>
    private static bool Apply(string overlay, EditorDocument doc, int start, int end) => overlay switch
    {
        "radial" => MangaOverlayLibrary.ApplyRadialSpeedLines(doc, start, end) is not null,
        "directional" => MangaOverlayLibrary.ApplyDirectionalActionLines(doc, start, end) is not null,
        "halftone" => MangaOverlayLibrary.ApplyHalftoneDotScreen(doc, start, end) is not null,
        "panel" => MangaOverlayLibrary.ApplyComicPanelGrid(doc, start, end) is not null,
        _ => throw new ArgumentOutOfRangeException(nameof(overlay), overlay, "Unknown overlay."),
    };

    /// <summary>Argument-checking wrappers so a rejection reads as a single boolean assertion.</summary>
    private static bool ApplyRadial(
        EditorDocument doc,
        double centerXFrac = 0.5,
        double centerYFrac = 0.5,
        int lineCount = 72,
        double innerClearRadiusFrac = 0.28,
        AdjustmentColor? color = null) =>
        MangaOverlayLibrary.ApplyRadialSpeedLines(doc, Start, End, centerXFrac, centerYFrac, lineCount, innerClearRadiusFrac, color) is not null;

    private static bool ApplyDirectional(EditorDocument doc, double angleDeg = 0, int density = 48, AdjustmentColor? color = null) =>
        MangaOverlayLibrary.ApplyDirectionalActionLines(doc, Start, End, angleDeg, density, color) is not null;

    private static bool ApplyHalftone(EditorDocument doc, int dotSpacingPx = 10, double opacity = 0.35) =>
        MangaOverlayLibrary.ApplyHalftoneDotScreen(doc, Start, End, dotSpacingPx, opacity) is not null;

    private static bool ApplyPanel(EditorDocument doc, string? layout = "2x2", int gutterPx = 14, double slantDeg = -3.0) =>
        MangaOverlayLibrary.ApplyComicPanelGrid(doc, Start, End, layout!, gutterPx, slantDeg) is not null;

    private static Surface Frame(EditorDocument doc, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render();

    private static byte[] FrameBytes(EditorDocument doc, int frame) => [.. Frame(doc, frame).Pixels];

    /// <summary>The overlay's own generated pixels, which is where its ink is measurable.</summary>
    private static Surface OverlaySurface(EditorDocument doc) => doc.Snapshot.Images[OverlayLayer(doc).Id];

    /// <summary>The overlay layer a preset just added: presets insert on top of every existing layer.</summary>
    private static ProjectLayerRecord OverlayLayer(EditorDocument doc) => doc.Snapshot.Manifest.Layers[^1];

    /// <summary>Pixels carrying any ink inside a rectangle of a generated surface.</summary>
    private static int InkIn(Surface surface, int left, int top, int width, int height)
    {
        int inked = 0;
        for (int y = Math.Max(0, top); y < Math.Min(surface.Height, top + height); y++)
            for (int x = Math.Max(0, left); x < Math.Min(surface.Width, left + width); x++)
                if (surface.Pixels[y * surface.Stride + x * 4 + 3] != 0) inked++;
        return inked;
    }

    private static (byte R, byte G, byte B, byte A) PixelAt(Surface surface, int x, int y)
    {
        int index = y * surface.Stride + x * 4;
        return (surface.Pixels[index], surface.Pixels[index + 1], surface.Pixels[index + 2], surface.Pixels[index + 3]);
    }

    /// <summary>Asserts the single track the preset added closes exactly on the requested range.</summary>
    private static void AssertClipsInside(EditorDocument doc, int startFrame, int endFrame)
    {
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        var track = Assert.Single(timeline.Tracks);
        Assert.Equal(startFrame, track.InFrame);
        Assert.Equal(endFrame, track.OutFrame);
        foreach (var property in Enum.GetValues<AnimationProperty>())
            foreach (var key in track.Keys(property))
                Assert.InRange(key.Frame, startFrame, endFrame - 1);
    }

    [Theory]
    [MemberData(nameof(CanvasPresets))]
    public void EveryOverlay_BuildsAValidProjectOnEveryCanvas(int width, int height, string overlay)
    {
        var doc = EditorDocument.Create(width, height);
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(Apply(overlay, doc, Start, End), $"{overlay} refused a {width}x{height} canvas.");
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(before + 1, doc.Snapshot.Manifest.Layers.Count);
        AssertClipsInside(doc, Start, End);
        Assert.True(InkIn(OverlaySurface(doc), 0, 0, doc.Snapshot.Manifest.Width, doc.Snapshot.Manifest.Height) > 0,
            $"{overlay} generated an empty layer on a {width}x{height} canvas.");

        // The generated surfaces must be premultiplied: no pixel may carry more color than alpha.
        foreach (var image in doc.Snapshot.Images.Values)
            for (int index = 0; index < image.Pixels.Length; index += 4)
                Assert.True(image.Pixels[index] <= image.Pixels[index + 3] && image.Pixels[index + 1] <= image.Pixels[index + 3]
                    && image.Pixels[index + 2] <= image.Pixels[index + 3], "Generated pixels must stay premultiplied.");
    }

    [Theory]
    [MemberData(nameof(OverlayPresets))]
    public void EveryOverlay_PaintsInsideTheClipAndNothingOutside(string overlay)
    {
        var doc = EditorDocument.Create(320, 180);
        byte[] outsideBefore = FrameBytes(doc, Start - 1);
        byte[] endFrameBefore = FrameBytes(doc, End);
        byte[] middleBefore = FrameBytes(doc, Mid);

        Assert.True(Apply(overlay, doc, Start, End));
        AssertClipsInside(doc, Start, End);

        // Frames on either side of the clip must be pixel-identical to the untouched frames.
        Assert.Equal(outsideBefore, FrameBytes(doc, Start - 1));
        Assert.Equal(endFrameBefore, FrameBytes(doc, End));
        Assert.Equal(outsideBefore, FrameBytes(doc, 0));
        Assert.Equal(outsideBefore, FrameBytes(doc, 179));

        // ...while the middle of the clip is unmistakably painted.
        Assert.NotEqual(middleBefore, FrameBytes(doc, Mid));
    }

    [Theory]
    [InlineData(64, 64, "radial")]
    [InlineData(64, 64, "directional")]
    [InlineData(64, 64, "halftone")]
    [InlineData(64, 64, "panel")]
    [InlineData(1080, 1920, "radial")]
    [InlineData(1080, 1920, "directional")]
    [InlineData(1080, 1920, "halftone")]
    [InlineData(1080, 1920, "panel")]
    public void ExtremeCanvases_PaintNonEmptyPixels(int width, int height, string overlay)
    {
        var doc = EditorDocument.Create(width, height);
        byte[] untouched = FrameBytes(doc, Mid);
        byte[] untouchedEnd = FrameBytes(doc, End);

        Assert.True(Apply(overlay, doc, Start, End));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(InkIn(OverlaySurface(doc), 0, 0, width, height) > 0,
            $"{overlay} generated an empty layer on a {width}x{height} canvas.");

        var painted = Frame(doc, Mid);
        Assert.Equal(width, painted.Width);
        Assert.Equal(height, painted.Height);
        Assert.NotEqual(untouched, FrameBytes(doc, Mid));
        Assert.Equal(untouchedEnd, FrameBytes(doc, End));
    }

    [Theory]
    [InlineData(1, 800, "radial")]
    [InlineData(1, 800, "directional")]
    [InlineData(1, 800, "halftone")]
    [InlineData(1024, 1, "radial")]
    [InlineData(1024, 1, "directional")]
    [InlineData(1024, 1, "halftone")]
    public void ThinCanvases_StillBuildTheNonGridOverlays(int width, int height, string overlay)
    {
        var doc = EditorDocument.Create(width, height);
        Assert.True(Apply(overlay, doc, Start, End), $"{overlay} refused a {width}x{height} canvas.");
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        AssertClipsInside(doc, Start, End);

        // A gutter grid cannot survive a one-pixel side: it must refuse rather than paint over the canvas.
        int layers = doc.Snapshot.Manifest.Layers.Count;
        Assert.False(ApplyPanel(doc), "A panel grid must refuse a canvas thinner than three gutters.");
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
    }

    [Theory]
    [MemberData(nameof(OverlayPresets))]
    public void EveryOverlay_SameArgumentsRenderTheSameBytes(string overlay)
    {
        var first = EditorDocument.Create(320, 180);
        var second = EditorDocument.Create(320, 180);

        Assert.True(Apply(overlay, first, Start, End));
        Assert.True(Apply(overlay, second, Start, End));

        foreach (int frame in new[] { Start, Mid, End - 1 })
            Assert.Equal(FrameBytes(first, frame), FrameBytes(second, frame));
        Assert.Equal(OverlaySurface(first).Pixels, OverlaySurface(second).Pixels);
    }

    [Theory]
    [MemberData(nameof(OverlayPresets))]
    public void EveryOverlay_OneUndoRestoresLayersImagesTimelineAndPixels(string overlay)
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;
        int images = doc.Snapshot.Images.Count;
        byte[] before = FrameBytes(doc, Mid);

        Assert.True(Apply(overlay, doc, Start, End));
        Assert.NotEqual(before, FrameBytes(doc, Mid));

        Assert.True(doc.Undo());
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(before, FrameBytes(doc, Mid));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Theory]
    [MemberData(nameof(OverlayPresets))]
    public void EveryOverlay_RejectsInvalidArgumentsWithoutTouchingTheDocument(string overlay)
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;
        int images = doc.Snapshot.Images.Count;

        Assert.False(Apply(overlay, doc, Start, Start), "A one-frame range must be refused.");
        Assert.False(Apply(overlay, doc, -1, End), "A negative in point must be refused.");
        Assert.False(Apply(overlay, doc, End, Start), "An inverted range must be refused.");
        Assert.False(Apply(overlay, doc, 0, ProjectTimeline.MaxFrames + 1), "A range past the timeline must be refused.");

        switch (overlay)
        {
            case "radial":
                Assert.False(ApplyRadial(doc, centerXFrac: double.NaN));
                Assert.False(ApplyRadial(doc, centerYFrac: double.PositiveInfinity));
                Assert.False(ApplyRadial(doc, centerXFrac: 1.5));
                Assert.False(ApplyRadial(doc, centerYFrac: -0.2));
                Assert.False(ApplyRadial(doc, lineCount: 4));
                Assert.False(ApplyRadial(doc, lineCount: 1_000));
                Assert.False(ApplyRadial(doc, innerClearRadiusFrac: 0));
                Assert.False(ApplyRadial(doc, innerClearRadiusFrac: 0.95));
                Assert.False(ApplyRadial(doc, color: new AdjustmentColor(1.5, 0, 0)));
                break;
            case "directional":
                Assert.False(ApplyDirectional(doc, angleDeg: double.NaN));
                Assert.False(ApplyDirectional(doc, angleDeg: double.NegativeInfinity));
                Assert.False(ApplyDirectional(doc, density: 2));
                Assert.False(ApplyDirectional(doc, density: 500));
                Assert.False(ApplyDirectional(doc, color: new AdjustmentColor(0, -1, 0)));
                break;
            case "halftone":
                Assert.False(ApplyHalftone(doc, dotSpacingPx: 1));
                Assert.False(ApplyHalftone(doc, dotSpacingPx: 200));
                Assert.False(ApplyHalftone(doc, opacity: 0));
                Assert.False(ApplyHalftone(doc, opacity: 1.5));
                Assert.False(ApplyHalftone(doc, opacity: double.NaN));
                break;
            default:
                Assert.False(ApplyPanel(doc, layout: "nine-grid"));
                Assert.False(ApplyPanel(doc, layout: ""));
                Assert.False(ApplyPanel(doc, layout: "   "));
                Assert.False(ApplyPanel(doc, gutterPx: 0));
                Assert.False(ApplyPanel(doc, gutterPx: 1_000));
                // 65 * 3 is wider than this canvas is tall, so the gutters would swallow the panels.
                Assert.False(ApplyPanel(doc, gutterPx: 65));
                Assert.False(ApplyPanel(doc, slantDeg: double.NaN));
                Assert.False(ApplyPanel(doc, slantDeg: 90));
                break;
        }

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void AnExistingTimelineKeepsItsRateLoopAndKeysWhenTheOverlayFitsInside()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.True(doc.SetAnimationSettings(120, 24, false));
        var background = doc.Snapshot.Manifest.Layers[0];
        Assert.True(doc.SetAnimationClip(background.Id, 0, 120));
        Assert.True(doc.SetAnimationKeys(background.Id, 10, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.Opacity] = 0.5,
        }, "linear"));

        Assert.NotNull(MangaOverlayLibrary.ApplyRadialSpeedLines(doc, 20, 50));

        var timeline = doc.Snapshot.Manifest.Timeline!;
        Assert.Equal(120, timeline.DurationFrames);
        Assert.Equal(24, timeline.FramesPerSecond);
        Assert.False(timeline.Loop);

        var existing = timeline.Tracks.Single(track => track.LayerId == background.Id);
        Assert.Equal(0, existing.InFrame);
        Assert.Equal(120, existing.OutFrame);
        Assert.Equal(10, Assert.Single(existing.Opacity).Frame);
        Assert.Equal(0.5, existing.Opacity[0].Value, 6);

        var overlay = timeline.Tracks.Single(track => track.LayerId != background.Id);
        Assert.Equal(20, overlay.InFrame);
        Assert.Equal(50, overlay.OutFrame);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void GrowingTheTimelineFollowsTheEditorsOwnOpenTailRule()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.True(doc.SetAnimationSettings(60, 24, true));
        var background = doc.Snapshot.Manifest.Layers[0];
        Assert.True(doc.SetAnimationClip(background.Id, 0, 60));
        Assert.True(doc.SetAnimationKeys(background.Id, 10, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.Opacity] = 0.5,
        }, "linear"));

        // The overlay starts past the current duration, so the timeline has to grow. A clip that ended
        // exactly on the old last frame is the editor's open tail and follows the new end; every key it
        // authored stays exactly where it was.
        Assert.NotNull(MangaOverlayLibrary.ApplyRadialSpeedLines(doc, 80, 120));

        var timeline = doc.Snapshot.Manifest.Timeline!;
        Assert.Equal(120, timeline.DurationFrames);
        Assert.Equal(24, timeline.FramesPerSecond);
        Assert.True(timeline.Loop);

        var existing = timeline.Tracks.Single(track => track.LayerId == background.Id);
        Assert.Equal(0, existing.InFrame);
        Assert.Equal(120, existing.OutFrame);
        Assert.Equal(10, Assert.Single(existing.Opacity).Frame);

        var overlay = timeline.Tracks.Single(track => track.LayerId != background.Id);
        Assert.Equal(80, overlay.InFrame);
        Assert.Equal(120, overlay.OutFrame);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void NonFinitePanelSlantAndNullLayoutAreRefusedWithoutChangingAnything()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.Null(MangaOverlayLibrary.ApplyComicPanelGrid(doc, Start, End, "2x2", 14, double.PositiveInfinity));
        Assert.Null(MangaOverlayLibrary.ApplyComicPanelGrid(doc, Start, End, null!, 14, -3));
        Assert.Null(MangaOverlayLibrary.ApplyComicPanelGrid(doc, Start, End, "2x2", 14, double.NegativeInfinity));

        Assert.Single(doc.Snapshot.Manifest.Layers);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
    }

    [Theory]
    [MemberData(nameof(OverlayPresets))]
    public void RepeatedCallsStackWithoutConflictingNamesOrIds(string overlay)
    {
        var doc = EditorDocument.Create(320, 180);
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(Apply(overlay, doc, Start, End));
        Assert.Equal(before + 1, doc.Snapshot.Manifest.Layers.Count);
        Assert.True(Apply(overlay, doc, Start, End));
        Assert.Equal(before + 2, doc.Snapshot.Manifest.Layers.Count);

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Id).Distinct().Count());
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Name).Distinct().Count());
        Assert.Equal(2, doc.Snapshot.Manifest.Timeline!.Tracks.Count);
        Assert.All(doc.Snapshot.Manifest.Timeline!.Tracks, track =>
        {
            Assert.Equal(Start, track.InFrame);
            Assert.Equal(End, track.OutFrame);
        });

        Assert.True(doc.Undo());
        Assert.Equal(before + 1, doc.Snapshot.Manifest.Layers.Count);
        Assert.True(doc.Undo());
        Assert.Equal(before, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void RadialSpeedLines_RotateWithoutUncoveringACorner()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(MangaOverlayLibrary.ApplyRadialSpeedLines(doc, Start, End, 0.42, 0.38));

        var layer = OverlayLayer(doc);
        var track = Assert.Single(doc.Snapshot.Manifest.Timeline!.Tracks);
        Assert.NotEmpty(track.Rotation);
        Assert.NotEmpty(track.Opacity);
        Assert.True(layer.Transform.Size.Width > doc.Snapshot.Manifest.Width, "The rotating surface must be wider than the canvas.");
        Assert.True(layer.Transform.Size.Height > doc.Snapshot.Manifest.Height, "The rotating surface must be taller than the canvas.");
        Assert.True(layer.Transform.Origin.X < 0 && layer.Transform.Origin.Y < 0, "The oversized layer must stay centered on the canvas.");

        // The wobble must stay small enough to read as a flicker, not as a spin.
        Assert.All(track.Rotation, key => Assert.InRange(Math.Abs(key.Value), 0, 1.0));
        Assert.All(track.Opacity, key => Assert.InRange(key.Value, 0.8, 1.0));

        AssertCoversCanvas(doc, layer, [Start, Mid, End - 1]);
    }

    [Fact]
    public void DirectionalActionLines_DriftWithoutUncoveringACorner()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(MangaOverlayLibrary.ApplyDirectionalActionLines(doc, Start, End, 32, 48));

        var layer = OverlayLayer(doc);
        var track = Assert.Single(doc.Snapshot.Manifest.Timeline!.Tracks);
        Assert.NotEmpty(track.PositionX);
        Assert.NotEmpty(track.PositionY);
        Assert.True(layer.Transform.Size.Width > doc.Snapshot.Manifest.Width, "The drifting surface must be wider than the canvas.");
        Assert.True(layer.Transform.Size.Height > doc.Snapshot.Manifest.Height, "The drifting surface must be taller than the canvas.");

        AssertCoversCanvas(doc, layer, [Start, Mid, End - 1]);
    }

    [Fact]
    public void HalftoneDotScreenCarriesTheRequestedOpacityAndWeighsItsDotsTowardTheEdges()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(MangaOverlayLibrary.ApplyHalftoneDotScreen(doc, Start, End, 6, 0.35));
        Assert.Equal(0.35, OverlayLayer(doc).Opacity ?? -1, 6);

        var opaque = EditorDocument.Create(320, 180);
        Assert.NotNull(MangaOverlayLibrary.ApplyHalftoneDotScreen(opaque, Start, End, 6, 1));
        Assert.Equal(1.0, OverlayLayer(opaque).Opacity ?? -1, 6);

        var surface = OverlaySurface(doc);
        int centerInk = InkIn(surface, 130, 60, 60, 60);
        int cornerInk = InkIn(surface, 0, 0, 60, 60);
        Assert.True(cornerInk > centerInk,
            $"The halftone screen must swell toward the edges: {cornerInk} corner pixels against {centerInk} center pixels.");
        Assert.True(InkIn(surface, 0, 0, 20, 20) > 0, "The screen must ink the frame corner.");
    }

    [Fact]
    public void RadialSpeedLinesClearTheCenterAndInkTheOuterFrame()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(MangaOverlayLibrary.ApplyRadialSpeedLines(doc, Start, End, 0.5, 0.5, 96, 0.28));

        var surface = OverlaySurface(doc);
        // 0.28 of the short side is a clear 50-pixel radius around the vanishing point, which sits at
        // the middle of the oversized surface because the layer is centered on the canvas.
        int centerX = surface.Width / 2, centerY = surface.Height / 2;
        Assert.Equal(0, InkIn(surface, centerX - 30, centerY - 30, 60, 60));
        Assert.True(InkIn(surface, 0, 0, surface.Width, 40) > 0, "The concentration burst must ink the frame around its clear center.");
    }

    [Theory]
    [InlineData("2x2")]
    [InlineData("3-strip")]
    [InlineData("diagonal-split")]
    [InlineData(" 2X2 ")]
    [InlineData("Diagonal-Split")]
    public void ComicPanelGridAcceptsEveryAdvertisedLayout(string layout)
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(MangaOverlayLibrary.ApplyComicPanelGrid(doc, Start, End, layout));
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        var layer = OverlayLayer(doc);
        Assert.StartsWith("Manga_ComicPanel_", layer.Name, StringComparison.Ordinal);
        AssertClipsInside(doc, Start, End);
        Assert.True(InkIn(OverlaySurface(doc), 0, 0, 320, 180) > 0, "A panel grid must paint its frame.");
    }

    [Fact]
    public void ComicPanelGridPaintsTheFrameAndLeavesThePanelsOpen()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(MangaOverlayLibrary.ApplyComicPanelGrid(doc, Start, End, "2x2", 14, -3.0));

        var surface = OverlaySurface(doc);
        // The outer frame is ink at full coverage...
        Assert.Equal(255, (int)PixelAt(surface, 0, 0).A);
        Assert.Equal(255, (int)PixelAt(surface, 319, 179).A);
        // ...a quarter panel stays open, and the divider between the quarters is ink.
        Assert.Equal(0, (int)PixelAt(surface, 80, 45).A);
        Assert.Equal(255, (int)PixelAt(surface, 160, 45).A);
        Assert.Equal(255, (int)PixelAt(surface, 80, 90).A);
        // The outer frame ignores the slant, so it still covers the left edge half way down.
        Assert.Equal(255, (int)PixelAt(surface, 0, 89).A);
    }

    [Fact]
    public void ACrimsonInkPaintsDifferentPixelsThanThePaperWhiteDefault()
    {
        var plain = EditorDocument.Create(320, 180);
        var crimson = EditorDocument.Create(320, 180);
        Assert.NotNull(MangaOverlayLibrary.ApplyRadialSpeedLines(plain, Start, End));
        Assert.NotNull(MangaOverlayLibrary.ApplyRadialSpeedLines(crimson, Start, End, 0.5, 0.5, 72, 0.28, new AdjustmentColor(0.92, 0.08, 0.14)));

        Assert.NotEqual(FrameBytes(plain, Mid), FrameBytes(crimson, Mid));
        Assert.NotEqual(OverlaySurface(plain).Pixels, OverlaySurface(crimson).Pixels);

        var surface = OverlaySurface(crimson);
        int opaque = 0;
        for (int index = 0; index < surface.Pixels.Length; index += 4)
        {
            if (surface.Pixels[index + 3] < 200) continue;
            Assert.True(surface.Pixels[index] > surface.Pixels[index + 1], "Crimson ink must stay red-dominant.");
            opaque++;
        }
        Assert.True(opaque > 0, "The crimson preset painted no fully opaque ink.");
    }

    [Fact]
    public void GridGuttersRejectACanvasTheyWouldSwallow()
    {
        var doc = EditorDocument.Create(64, 64);
        Assert.True(ApplyPanel(doc, gutterPx: 14), "A 14-pixel gutter still leaves panels on a 64-pixel canvas.");
        Assert.False(ApplyPanel(doc, gutterPx: 22), "Three 22-pixel gutters cannot fit a 64-pixel canvas.");

        Assert.Single(doc.Snapshot.Manifest.Timeline!.Tracks);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    /// <summary>
    /// Every canvas corner must land inside the placed overlay's own rectangle on every visible frame:
    /// that is what makes the oversized surface (rather than luck) responsible for the covered edges.
    /// </summary>
    private static void AssertCoversCanvas(EditorDocument doc, ProjectLayerRecord layer, IReadOnlyList<int> frames)
    {
        var track = doc.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == layer.Id);
        double baseWidth = layer.Transform.Size.Width, baseHeight = layer.Transform.Size.Height;
        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;

        foreach (int frame in frames)
        {
            double scaleX = AnimationEvaluator.Sample(track.ScaleX, frame, 1);
            double scaleY = AnimationEvaluator.Sample(track.ScaleY, frame, 1);
            double placedWidth = baseWidth * scaleX, placedHeight = baseHeight * scaleY;
            double centerX = AnimationEvaluator.Sample(track.PositionX, frame, layer.Transform.Center.X);
            double centerY = AnimationEvaluator.Sample(track.PositionY, frame, layer.Transform.Center.Y);
            var placed = new LayerTransform
            {
                Origin = new PointD(centerX - placedWidth / 2, centerY - placedHeight / 2),
                Size = new SizeD(placedWidth, placedHeight),
                Rotation = AnimationEvaluator.Sample(track.Rotation, frame, layer.Transform.Rotation),
            };

            foreach (double cornerX in new[] { 0.0, width - 1.0 })
            {
                foreach (double cornerY in new[] { 0.0, height - 1.0 })
                {
                    var unit = placed.InversePoint(new PointD(cornerX, cornerY));
                    Assert.InRange(unit.X, 0.0, 1.0);
                    Assert.InRange(unit.Y, 0.0, 1.0);
                }
            }
        }
    }
}
