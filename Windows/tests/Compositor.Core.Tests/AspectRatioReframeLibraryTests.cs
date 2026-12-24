using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The one-click aspect-ratio reframe: the four presets and the names a tool call can use, the single
/// uniform scale-and-center transform both fit modes run through, position keys that follow the frame
/// instead of the old canvas, the blurred backdrop a fit generates, the single undo step, and every
/// illegal target refused without a byte changing.
/// </summary>
public sealed class AspectRatioReframeLibraryTests
{
    private const int Fps = 24;

    public static TheoryData<ReframeAspectPreset, int, int, string, string> Presets => new()
    {
        { ReframeAspectPreset.Vertical9x16, 1080, 1920, "9:16", "vertical9x16" },
        { ReframeAspectPreset.Square1x1, 1080, 1080, "1:1", "square1x1" },
        { ReframeAspectPreset.Widescreen16x9, 1920, 1080, "16:9", "widescreen16x9" },
        { ReframeAspectPreset.Cinema239, 2560, 1080, "2.39:1", "cinema239" },
    };

    [Theory]
    [MemberData(nameof(Presets))]
    public void PresetsAdvertiseTheirFrameNameAndLabel(ReframeAspectPreset preset, int width, int height, string label, string name)
    {
        Assert.Equal((width, height), AspectRatioReframeLibrary.Dimensions(preset));
        Assert.Equal(label, AspectRatioReframeLibrary.AspectLabel(preset));
        Assert.Equal(name, AspectRatioReframeLibrary.Name(preset));

        Assert.True(AspectRatioReframeLibrary.TryParsePreset(name, out var byName));
        Assert.Equal(preset, byName);
        Assert.True(AspectRatioReframeLibrary.TryParsePreset(preset.ToString(), out var byMember));
        Assert.Equal(preset, byMember);
        Assert.True(AspectRatioReframeLibrary.TryParsePreset(label.ToUpperInvariant(), out var byLabel));
        Assert.Equal(preset, byLabel);
    }

    [Fact]
    public void PresetAndFitModeNamesRefuseWhatTheyDoNotKnow()
    {
        Assert.False(AspectRatioReframeLibrary.TryParsePreset("banana", out _));
        Assert.False(AspectRatioReframeLibrary.TryParsePreset(null, out _));
        Assert.False(AspectRatioReframeLibrary.TryParsePreset("   ", out _));

        Assert.Equal("coverCrop", AspectRatioReframeLibrary.Name(ReframeFitMode.CoverCrop));
        Assert.Equal("fitWithBlurBackdrop", AspectRatioReframeLibrary.Name(ReframeFitMode.FitWithBlurBackdrop));
        Assert.True(AspectRatioReframeLibrary.TryParseFitMode("coverCrop", out var cover));
        Assert.Equal(ReframeFitMode.CoverCrop, cover);
        Assert.True(AspectRatioReframeLibrary.TryParseFitMode("fitWithBlurBackdrop", out var fit));
        Assert.Equal(ReframeFitMode.FitWithBlurBackdrop, fit);
        Assert.True(AspectRatioReframeLibrary.TryParseFitMode("blur backdrop", out var synonym));
        Assert.Equal(ReframeFitMode.FitWithBlurBackdrop, synonym);
        Assert.False(AspectRatioReframeLibrary.TryParseFitMode("stretch", out _));
        Assert.False(AspectRatioReframeLibrary.TryParseFitMode(null, out _));
    }

    // ---- cover crop ----

    /// <summary>
    /// 16:9 onto 9:16 by covering the frame: the taller ratio drives the scale, the sides are cropped,
    /// and whatever sat in the middle of the old canvas sits in the middle of the new one.
    /// </summary>
    [Fact]
    public void HorizontalEditReframedToVerticalCentersTheCrop()
    {
        var document = Landscape(out var subjectId);
        double scale = 640 / 360d; // the vertical ratio; the horizontal one is smaller

        var result = AspectRatioReframeLibrary.Reframe(document, 360, 640);

        Assert.Equal(360, document.Snapshot.Manifest.Width);
        Assert.Equal(640, document.Snapshot.Manifest.Height);
        Assert.Equal(scale, result.Scale, 12);
        // The scaled picture is 640 * 16:9 wide, so half of the overflow is cropped on each side.
        Assert.Equal((360 - 640 * scale) / 2, result.OffsetX, 12);
        Assert.Equal(0, result.OffsetY, 12);
        Assert.Equal(2, result.LayersReframed);
        Assert.Equal(4, result.KeyframesReframed);
        Assert.False(result.BackdropLayerId.HasValue);
        Assert.True(result.Changed);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var subject = Layer(document, subjectId);
        Assert.Equal(240 * result.Scale + result.OffsetX, subject.Transform.Origin.X, 9);
        Assert.Equal(135 * result.Scale + result.OffsetY, subject.Transform.Origin.Y, 9);
        Assert.Equal(160 * result.Scale, subject.Transform.Size.Width, 9);
        Assert.Equal(90 * result.Scale, subject.Transform.Size.Height, 9);
        // The centered subject's own center is the new canvas center, exactly.
        Assert.Equal(180, subject.Transform.Center.X, 9);
        Assert.Equal(320, subject.Transform.Center.Y, 9);
    }

    /// <summary>
    /// 16:9 onto 1:1 at the advertised size: scale 3 puts the 640 by 360 picture at 1920 by 1080, and
    /// the square frame takes 420 pixels off each side.
    /// </summary>
    [Fact]
    public void HorizontalEditReframedToSquareCropsBothSides()
    {
        var document = Landscape(out var subjectId);

        var result = AspectRatioReframeLibrary.Reframe(document, ReframeAspectPreset.Square1x1);

        Assert.Equal(1080, document.Snapshot.Manifest.Width);
        Assert.Equal(1080, document.Snapshot.Manifest.Height);
        Assert.Equal(3, result.Scale, 12);
        Assert.Equal(-420, result.OffsetX, 12);
        Assert.Equal(0, result.OffsetY, 12);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var subject = Layer(document, subjectId);
        Assert.Equal(240 * 3 - 420, subject.Transform.Origin.X, 9);
        Assert.Equal(135 * 3, subject.Transform.Origin.Y, 9);
        Assert.Equal(480, subject.Transform.Size.Width, 9);
        Assert.Equal(270, subject.Transform.Size.Height, 9);
    }

    [Fact]
    public void RotationFlipsAndSamplingSurviveTheReframe()
    {
        var document = EditorDocument.Create(640, 360);
        var subject = Import(document, 160, 90, "Tilted");
        subject.Transform = new LayerTransform
        {
            Origin = new PointD(100, 80),
            Size = new SizeD(160, 90),
            Rotation = 30,
            FlipX = true,
            FlipY = false,
            Sampling = LayerSampling.Nearest,
        };

        var result = AspectRatioReframeLibrary.Reframe(document, 360, 640);

        // The reframe publishes a new manifest, so the live record is looked up by id.
        var reframed = Layer(document, subject.Id);
        Assert.Equal(30, reframed.Transform.Rotation);
        Assert.True(reframed.Transform.FlipX);
        Assert.False(reframed.Transform.FlipY);
        Assert.Equal(LayerSampling.Nearest, reframed.Transform.Sampling);
        Assert.Equal(100 * result.Scale + result.OffsetX, reframed.Transform.Origin.X, 9);
        Assert.Equal(80 * result.Scale + result.OffsetY, reframed.Transform.Origin.Y, 9);
    }

    // ---- fit with a blurred backdrop ----

    /// <summary>
    /// 16:9 onto 9:16 by fitting: the whole picture stays visible in the middle of the frame, a blurred
    /// copy of the composite fills the bands, and the fitted artwork keeps the exact scale the smaller
    /// ratio asks for.
    /// </summary>
    [Fact]
    public void FitKeepsTheWholePictureAndAddsABlurredBackdrop()
    {
        var document = Landscape(out var subjectId);
        int layersBefore = document.Snapshot.Manifest.Layers.Count;

        var result = AspectRatioReframeLibrary.Reframe(document, 360, 640, ReframeFitMode.FitWithBlurBackdrop);

        Assert.Equal(360, document.Snapshot.Manifest.Width);
        Assert.Equal(640, document.Snapshot.Manifest.Height);
        Assert.Equal(360 / 640d, result.Scale, 12);
        Assert.Equal(0, result.OffsetX, 12);
        Assert.Equal((640 - 360 * (360 / 640d)) / 2, result.OffsetY, 12);
        Assert.True(result.Changed);
        Assert.True(result.BackdropLayerId.HasValue);
        Assert.Equal(layersBefore + 1, document.Snapshot.Manifest.Layers.Count);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The content is centered and fully inside the frame: nothing is cropped.
        var background = document.Snapshot.Manifest.Layers[1];
        Assert.Equal(0, background.Transform.Origin.X, 9);
        Assert.Equal(result.OffsetY, background.Transform.Origin.Y, 9);
        Assert.Equal(360, background.Transform.Size.Width, 9);
        Assert.Equal(202.5, background.Transform.Size.Height, 9);
        Assert.Equal(180, Layer(document, subjectId).Transform.Center.X, 9);
        Assert.Equal(320, Layer(document, subjectId).Transform.Center.Y, 9);

        // The plate is a normal opaque raster layer at the very bottom of the panel.
        var backdrop = document.Snapshot.Manifest.Layers[0];
        Assert.Equal(result.BackdropLayerId.GetValueOrDefault(), backdrop.Id);
        Assert.Equal(AspectRatioReframeLibrary.BackdropLayerName, backdrop.Name);
        Assert.Equal(0, backdrop.Transform.Origin.X, 9);
        Assert.Equal(0, backdrop.Transform.Origin.Y, 9);
        Assert.Equal(360, backdrop.Transform.Size.Width, 9);
        Assert.Equal(640, backdrop.Transform.Size.Height, 9);
        var pixels = document.Snapshot.Images[backdrop.Id];
        Assert.Equal(360, pixels.Width);
        Assert.Equal(640, pixels.Height);
        for (int y = 0; y < pixels.Height; y += 32)
        for (int x = 0; x < pixels.Width; x += 32)
            Assert.Equal(255, pixels.Pixels[y * pixels.Stride + x * 4 + 3]);
    }

    /// <summary>
    /// The backdrop is a soft, dimmed continuation of the picture: a red/blue seam in the source becomes
    /// a blend in the plate, while the far sides stay their own color, so the bands read as out of focus
    /// artwork rather than a flat fill.
    /// </summary>
    [Fact]
    public void BackdropIsASoftBlendOfTheComposite()
    {
        var document = TwoTone();
        var result = AspectRatioReframeLibrary.Reframe(document, 360, 640, ReframeFitMode.FitWithBlurBackdrop);
        Assert.True(result.BackdropLayerId.HasValue);
        var plate = document.Snapshot.Images[result.BackdropLayerId.GetValueOrDefault()];
        int At(int x, int y) => y * plate.Stride + x * 4;

        // The cover fit puts the old horizontal center on the middle column of the plate.
        int seam = At(180, 320);
        Assert.True(plate.Pixels[seam] > 30, $"the red side of the seam vanished: {plate.Pixels[seam]}");
        Assert.True(plate.Pixels[seam + 2] > 30, $"the blue side of the seam vanished: {plate.Pixels[seam + 2]}");

        int left = At(20, 320), right = At(340, 320);
        Assert.True(plate.Pixels[left] > plate.Pixels[left + 2], $"the left band is not the red side: {plate.Pixels[left]}/{plate.Pixels[left + 2]}");
        Assert.True(plate.Pixels[right + 2] > plate.Pixels[right], $"the right band is not the blue side: {plate.Pixels[right]}/{plate.Pixels[right + 2]}");
        // Dimmed, so neither side reaches the source's full intensity.
        Assert.True(plate.Pixels[left] < 220);
    }

    [Fact]
    public void FitOnTheSameAspectNeedsNoBackdropAndIsNotAHistoryStep()
    {
        var document = EditorDocument.Create(360, 640);

        var result = AspectRatioReframeLibrary.Reframe(document, 360, 640, ReframeFitMode.FitWithBlurBackdrop);

        Assert.False(result.Changed);
        Assert.False(result.BackdropLayerId.HasValue);
        Assert.Equal(1, result.LayersReframed);
        Assert.Equal(0, result.KeyframesReframed);
        Assert.False(document.CanUndo);
        Assert.Single(document.Snapshot.Manifest.Layers);
    }

    // ---- keyframes ----

    /// <summary>
    /// Position keys are absolute layer centers, so they take the same scale and shift the transforms
    /// do: the frame numbers, the interpolation strings and the motion itself all survive, and the
    /// evaluated picture stays where the artist put it in the new frame.
    /// </summary>
    [Fact]
    public void PositionKeysFollowTheCenteredReframe()
    {
        var document = Landscape(out var subjectId);
        var result = AspectRatioReframeLibrary.Reframe(document, 360, 640);

        var track = document.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == subjectId);
        Assert.Equal([0, 30], track.PositionX.Select(key => key.Frame).ToArray());
        Assert.Equal([0, 30], track.PositionY.Select(key => key.Frame).ToArray());
        Assert.Equal(["linear", "smooth"], track.PositionX.Select(key => key.Interpolation).ToArray());
        Assert.Equal(320 * result.Scale + result.OffsetX, track.PositionX[0].Value, 9);
        Assert.Equal(180 * result.Scale + result.OffsetY, track.PositionY[0].Value, 9);
        Assert.Equal(260 * result.Scale + result.OffsetX, track.PositionX[1].Value, 9);
        Assert.Equal(220 * result.Scale + result.OffsetY, track.PositionY[1].Value, 9);

        // The centered first pose is the new canvas center; the second keeps its relative offset.
        var first = AnimationEvaluator.Evaluate(document.Snapshot, 0);
        Assert.Equal(180, first.Manifest.Layers.Single(layer => layer.Id == subjectId).Transform.Center.X, 9);
        Assert.Equal(320, first.Manifest.Layers.Single(layer => layer.Id == subjectId).Transform.Center.Y, 9);

        var second = AnimationEvaluator.Evaluate(document.Snapshot, 30);
        var placed = second.Manifest.Layers.Single(layer => layer.Id == subjectId).Transform.Center;
        Assert.Equal(260 * result.Scale + result.OffsetX, placed.X, 9);
        Assert.Equal(220 * result.Scale + result.OffsetY, placed.Y, 9);
        // 60 pixels left of center in the old frame stay 60 scaled pixels left of center in the new one.
        Assert.Equal(180 - 60 * result.Scale, placed.X, 9);
        Assert.Equal(320 + 40 * result.Scale, placed.Y, 9);
    }

    // ---- masks and guides ----

    [Fact]
    public void GuidesAndPlacedMasksFollowTheCanvas()
    {
        var document = Landscape(out var subjectId);
        Assert.True(document.AddHideAllMask(subjectId));
        var subject = Layer(document, subjectId);
        subject.MaskPlacement = new LayerTransform { Origin = new PointD(10, 20), Size = new SizeD(100, 50) };
        document.AddGuide(GuideAxis.Vertical, 100);
        document.AddGuide(GuideAxis.Horizontal, 200);

        var result = AspectRatioReframeLibrary.Reframe(document, 1280, 720);

        Assert.Equal(2, result.Scale, 12);
        Assert.Equal(0, result.OffsetX, 12);
        Assert.Equal(1, result.MaskPlacementsReframed);
        Assert.Equal(2, result.GuidesReframed);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The reframe publishes a new manifest, so the placed mask is read from the live record.
        var placement = Layer(document, subjectId).MaskPlacement!;
        Assert.Equal(20, placement.Origin.X, 9);
        Assert.Equal(40, placement.Origin.Y, 9);
        Assert.Equal(200, placement.Size.Width, 9);
        Assert.Equal(100, placement.Size.Height, 9);

        var guides = document.Snapshot.Manifest.Guides!;
        Assert.Equal(200, guides.Single(guide => guide.Axis == GuideAxis.Vertical).Position, 9);
        Assert.Equal(400, guides.Single(guide => guide.Axis == GuideAxis.Horizontal).Position, 9);
    }

    // ---- undo ----

    [Fact]
    public void OneUndoRestoresTheCanvasLayersKeysAndBackdrop()
    {
        var document = Landscape(out var subjectId);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        var images = document.Snapshot.Images.ToDictionary(pair => pair.Key, pair => pair.Value);

        var result = AspectRatioReframeLibrary.Reframe(document, 360, 640, ReframeFitMode.FitWithBlurBackdrop);
        Assert.True(result.Changed);
        Assert.Equal(360, document.Snapshot.Manifest.Width);
        Assert.Equal(640, document.Snapshot.Manifest.Height);
        Assert.Equal(images.Count + 1, document.Snapshot.Images.Count);

        Assert.True(document.Undo());

        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(640, document.Snapshot.Manifest.Width);
        Assert.Equal(360, document.Snapshot.Manifest.Height);
        Assert.Equal(images.Count, document.Snapshot.Images.Count);
        foreach (var pair in images) Assert.Same(pair.Value, document.Snapshot.Images[pair.Key]);
        Assert.Equal(240, Layer(document, subjectId).Transform.Origin.X, 9);
        Assert.Equal(320, document.Snapshot.Manifest.Timeline!.Tracks
            .Single(track => track.LayerId == subjectId).PositionX[0].Value, 9);
    }

    // ---- refusals ----

    [Fact]
    public void IllegalTargetsAreRefusedWithoutTouchingTheDocument()
    {
        var document = EditorDocument.Create(64, 64);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.Throws<ArgumentNullException>(() => AspectRatioReframeLibrary.Reframe(null!, 64, 64));
        Assert.Throws<ArgumentOutOfRangeException>(() => AspectRatioReframeLibrary.Reframe(document, 0, 64));
        Assert.Throws<ArgumentOutOfRangeException>(() => AspectRatioReframeLibrary.Reframe(document, 64, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => AspectRatioReframeLibrary.Reframe(document, -5, 64));
        Assert.Throws<ArgumentOutOfRangeException>(() => AspectRatioReframeLibrary.Reframe(document, Limits.MaxSide + 1, 64));
        Assert.Throws<ArgumentOutOfRangeException>(() => AspectRatioReframeLibrary.Reframe(document, 64, Limits.MaxSide + 1));
        // Both sides are legal on their own, but the surface they ask for is not.
        Assert.Throws<ArgumentOutOfRangeException>(() => AspectRatioReframeLibrary.Reframe(document, 30_000, 10_000));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AspectRatioReframeLibrary.Reframe(document, 64, 64, (ReframeFitMode)99));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AspectRatioReframeLibrary.Reframe(document, (ReframeAspectPreset)99));

        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.False(document.IsDirty);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void PositionLockedLayerRefusesTheWholeReframe()
    {
        var document = Landscape(out var subjectId);
        Assert.True(document.SetLayerLocks(subjectId, LayerLocks.Position));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        var manifest = document.Snapshot.Manifest;

        Assert.Throws<InvalidOperationException>(() => AspectRatioReframeLibrary.Reframe(document, 360, 640));

        Assert.Same(manifest, document.Snapshot.Manifest);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void ReframingTheSameTargetTwiceIsANoOp()
    {
        var document = Landscape(out var subjectId);
        AspectRatioReframeLibrary.Reframe(document, 360, 640);

        var again = AspectRatioReframeLibrary.Reframe(document, 360, 640);

        Assert.False(again.Changed);
        Assert.False(again.BackdropLayerId.HasValue);
        Assert.Equal(360, document.Snapshot.Manifest.Width);
        Assert.Equal(2, document.Snapshot.Manifest.Layers.Count);
        Assert.Equal(180, Layer(document, subjectId).Transform.Center.X, 9);
    }

    // ---- scene helpers ----

    /// <summary>
    /// A 640 by 360 landscape edit: the white background from <see cref="EditorDocument.Create"/> plus a
    /// 160 by 90 subject centered in the frame, with two position keys that move it 60 pixels left and
    /// 40 pixels down at frame 30.
    /// </summary>
    private static EditorDocument Landscape(out Guid subjectId)
    {
        var document = EditorDocument.Create(640, 360);
        var subject = Import(document, 160, 90, "Subject");
        subject.Transform = new LayerTransform { Origin = new PointD(240, 135), Size = new SizeD(160, 90) };
        subjectId = subject.Id;
        Assert.True(document.SetAnimationSettings(120, Fps, true));
        Assert.True(document.SetAnimationKeys(subjectId, 0, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = 320,
            [AnimationProperty.PositionY] = 180,
        }));
        Assert.True(document.SetAnimationKeys(subjectId, 30, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = 260,
            [AnimationProperty.PositionY] = 220,
        }, "smooth"));
        return document;
    }

    /// <summary>
    /// A 640 by 360 edit whose picture is red on the left half and blue on the right half: the sharp
    /// color edge is what a blurred backdrop is expected to smear into a blend.
    /// </summary>
    private static EditorDocument TwoTone()
    {
        var document = EditorDocument.Create(640, 360);
        Assert.True(document.SetVisible(document.Snapshot.Manifest.Layers[0].Id, false));
        var surface = new Surface(640, 360);
        for (int y = 0; y < surface.Height; y++)
        {
            for (int x = 0; x < surface.Width; x++)
            {
                int index = y * surface.Stride + x * 4;
                surface.Pixels[index + (x < 320 ? 0 : 2)] = 255;
                surface.Pixels[index + 3] = 255;
            }
        }
        document.ImportImage(surface, "Two Tone");
        return document;
    }

    private static ProjectLayerRecord Import(EditorDocument document, int width, int height, string name)
    {
        var surface = new Surface(width, height);
        for (int index = 3; index < surface.Pixels.Length; index += 4) surface.Pixels[index] = 255;
        return document.ImportImage(surface, name);
    }

    private static ProjectLayerRecord Layer(EditorDocument document, Guid id) =>
        document.Snapshot.Manifest.Layers.Single(layer => layer.Id == id);
}
