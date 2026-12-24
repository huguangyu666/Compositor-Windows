using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The whole-library integration regression for waves 26 through 28: one file stacks the eight engines
/// those waves landed - <see cref="SmartCropAndRuleOfThirdsLibrary"/>,
/// <see cref="ImageSharpenAndDenoiseLibrary"/>, <see cref="ColorBlindnessSimulationLibrary"/>,
/// <see cref="VignetteAndFilmFrameLibrary"/>, <see cref="TimelineMarkerAndNoteLibrary"/>,
/// <see cref="ProjectBackupAndVersionLibrary"/>, <see cref="AudioEqAndLimiterLibrary"/> and
/// <see cref="AudioPitchAndSpeedLibrary"/> - on one 1280 x 720 delivery and proves that the composed
/// project still satisfies <see cref="ProjectValidator.Validate"/> after every step, that the framing
/// lands the measured subject centroid on the rule-of-thirds intersection to the pixel, that the
/// unsharp and median passes rewrite only the plates they were asked about, that the accessibility audit
/// scores the lines against the backdrop actually behind their glyphs and bakes its simulation as a
/// normal raster layer, that the scope matte and the three film looks cover exactly their own frames,
/// that a director's notes ride in one hidden asset-free layer and export as a cut sheet, that a
/// milestone copies, verifies and restores the whole package, and that a mastered cue is mastered,
/// retimed and reversed through the shared WAV engine. Undo and Redo walk the whole train back to the
/// first frame and forward again byte for byte.
/// <para>
/// Every engine here already has its own unit suite; what this file measures is only what a single
/// library cannot show. The plate the framing moves is the plate the sharpener and the simulation read;
/// the text the audit scores is the text the review sheet annotates; the frames the matte and the film
/// strip publish sit above the very layers the composition framed; the milestone copies the marker layer
/// the notes created along with every generated frame surface; and the cue the audio engine masters is
/// the cue the review sheet records. That is the contract of a release train: eight independent tools,
/// one legal manifest, one undo stack, one set of pixels.
/// </para>
/// </summary>
public sealed class AllLibrariesRegressionTestsV6
{
    // ---- the delivery every fact composes on ----

    private const int Width = 1280;
    private const int Height = 720;
    private const int Fps = 24;

    /// <summary>Ten seconds at 24 fps: a real delivery length with edges that are arithmetic.</summary>
    private const int TimelineFrames = 240;

    // ---- the hero insert the composition pass reframes ----

    private const int HeroWidth = 400;
    private const int HeroHeight = 300;

    /// <summary>The subject's exact box inside the hero plate, in source pixels, inclusive.</summary>
    private const int SubjectLeft = 120;
    private const int SubjectTop = 45;
    private const int SubjectRight = 319;
    private const int SubjectBottom = 224;

    /// <summary>The centroid of that box: the mean of the pixel centers, so it is the box's middle.</summary>
    private const double SubjectCenterX = 220;
    private const double SubjectCenterY = 135;

    /// <summary>200 by 180 subject pixels of a 400 by 300 plate.</summary>
    private const double SubjectCoverage = .3;

    /// <summary>The default rule-of-thirds mode at 60% of the frame height, which no cap engages.</summary>
    private const string CompositionMode = "rule-of-thirds-right";
    private const double TargetHeightFraction = .6;

    // ---- the two plates the enhancement pass rewrites ----

    private const int DetailWidth = 160;
    private const int DetailHeight = 120;
    private const int DetailSplit = 80;

    private const int DustWidth = 160;
    private const int DustHeight = 120;
    private const int SpeckX = 80;
    private const int SpeckY = 60;

    // ---- the two lines the accessibility audit scores ----

    private const double TitleSize = 28;
    private const double SubtitleSize = 20;
    private const string TitleContent = "WAVES 26 TO 28";
    private const string SubtitleContent = "TEMP TRACK";

    // ---- the four looks, each clipped to its own window of the ten-second film ----

    private const int MatteStart = 24;
    private const int MatteEnd = 96;
    private const int MatteOpenFrames = 8;
    private const int MatteBarHeight = 92;

    private const int StripStart = 96;
    private const int StripEnd = 144;
    private const int SprocketCount = 8;

    private const int PrintStart = 144;
    private const int PrintEnd = 192;
    private const string CaptionText = "Waves 26 to 28";

    private const int HudStart = 192;
    private const int HudEnd = 240;
    private const string HudLabel = "SCENE 042";

    // ---- the cue the audio engine masters, retimes and reverses ----

    private const int AudioRate = 48_000;
    private const int AudioFrames = 24_000;
    private const double CueFrequency = 1_000;
    private const double CueAmplitude = .9;
    private const double CeilingDbfs = -1;
    private const string AudioPreset = AudioEqAndLimiterLibrary.VoiceClarityPreset;

    // ---- the colors every pixel assertion is written against ----

    private static readonly (byte Red, byte Green, byte Blue) Backdrop = (22, 30, 40);
    private static readonly (byte Red, byte Green, byte Blue) HeroInk = (226, 176, 96);
    private static readonly (byte Red, byte Green, byte Blue) DarkTone = (80, 80, 80);
    private static readonly (byte Red, byte Green, byte Blue) BrightTone = (180, 180, 180);
    private static readonly (byte Red, byte Green, byte Blue) DustTone = (90, 90, 90);
    private static readonly (byte Red, byte Green, byte Blue) Black = (0, 0, 0);
    private static readonly (double Red, double Green, double Blue) TitleInk = (.95, .95, .95);
    private static readonly (double Red, double Green, double Blue) SubtitleInk = (.30, .32, .34);

    // ---- the composition pass ----

    [Fact]
    public void TheCompositionPassFramesTheSubjectOnTheThirdsIntersection()
    {
        var staged = BuildDelivery();
        var document = staged.Document;
        int depth = staged.Steps;
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var framed = SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(
            document, staged.Hero, CompositionMode, TargetHeightFraction);

        Assert.NotNull(framed);
        Assert.Equal(CompositionMode, framed!.CompositionMode);
        Assert.True(framed.Changed);
        Assert.False(framed.Clamped);
        Assert.Equal(staged.Hero, framed.LayerId);
        Assert.Equal(Width, framed.CanvasWidth);
        Assert.Equal(Height, framed.CanvasHeight);
        Assert.Equal(TargetHeightFraction, framed.TargetHeightFraction, 12);

        // The measured subject is the off-center box the plate really holds, not its empty margins.
        Assert.True(framed.Subject.HasSubject);
        Assert.Equal((SubjectLeft, SubjectTop, SubjectRight, SubjectBottom),
            (framed.Subject.MinX, framed.Subject.MinY, framed.Subject.MaxX, framed.Subject.MaxY));
        Assert.Equal(SubjectWidth, framed.Subject.Width);
        Assert.Equal(SubjectHeight, framed.Subject.Height);
        Assert.Equal(SubjectCenterX, framed.Subject.CenterX, 9);
        Assert.Equal(SubjectCenterY, framed.Subject.CenterY, 9);
        Assert.Equal(SubjectCoverage, framed.Subject.CoverageRatio, 12);

        // The centroid is put exactly on the upper-right thirds intersection, and the subject box is
        // exactly the requested share of the frame height, because no side cap had to engage.
        Assert.Equal(Width * 2.0 / 3, framed.AnchorX, 9);
        Assert.Equal(Height / 3.0, framed.AnchorY, 9);
        Assert.Equal(framed.AnchorX, framed.SubjectCenterX, 9);
        Assert.Equal(framed.AnchorY, framed.SubjectCenterY, 9);
        Assert.Equal(2.4, framed.Scale, 9);
        Assert.Equal(TargetHeightFraction, framed.AppliedHeightFraction, 9);
        AssertOneStep(document, ++depth);

        // The placement the call wrote: a plate scaled by the same factor in both axes and moved so
        // only the subject, not the plate's transparent margin, sits on the composition point.
        var placed = LayerOf(document, staged.Hero).Transform;
        Assert.Equal(960, placed.Size.Width, 9);
        Assert.Equal(720, placed.Size.Height, 9);
        Assert.Equal(Width * 2.0 / 3 - 528, placed.Origin.X, 9);
        Assert.Equal(-84, placed.Origin.Y, 9);
        Assert.Equal(0, placed.Rotation);
        Assert.False(placed.FlipX);
        Assert.False(placed.FlipY);
        Assert.Equal("Hero Insert", LayerOf(document, staged.Hero).Name);
        Assert.Equal(ProjectValidator.Uuid(staged.Hero) + ".png", LayerOf(document, staged.Hero).ImageFile);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The composited frame really carries the subject where the numbers say it does, and the
        // plate's transparent margin lets the backdrop through.
        var render = Render(document, TimelineFrames / 2);
        Assert.Equal(HeroInk, RgbOf(render, 853, 240));
        Assert.Equal((byte)255, Pixel(render, 853, 240).Alpha);
        Assert.Equal(Backdrop, RgbOf(render, 350, 300));
        Assert.Equal(Backdrop, RgbOf(render, 900, 600));

        // Framing the same point again is a measurement, not an edit: no byte and no history step.
        var again = SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(
            document, staged.Hero, CompositionMode, TargetHeightFraction);
        Assert.NotNull(again);
        Assert.False(again!.Changed);
        AssertOneStep(document, depth);

        // The golden-section power point is a different placement of the same measured subject, and
        // it is one more step on the same stack.
        var golden = SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(
            document, staged.Hero, "golden-left", TargetHeightFraction);
        Assert.NotNull(golden);
        Assert.True(golden!.Changed);
        Assert.Equal(SmartCropAndRuleOfThirdsLibrary.GoldenInset * Width, golden.AnchorX, 9);
        Assert.Equal(SmartCropAndRuleOfThirdsLibrary.GoldenInset * Height, golden.AnchorY, 9);
        Assert.Equal(golden.AnchorX, golden.SubjectCenterX, 9);
        Assert.Equal(golden.AnchorY, golden.SubjectCenterY, 9);
        AssertOneStep(document, ++depth);

        // One Undo restores the thirds placement's bytes, the next restores the original plate.
        Assert.True(document.Undo());
        Assert.Equal(Width * 2.0 / 3 - 528, LayerOf(document, staged.Hero).Transform.Origin.X, 9);
        Assert.True(document.Undo());
        Assert.Equal(new PointD(700, 40), LayerOf(document, staged.Hero).Transform.Origin);
        Assert.Equal(new SizeD(HeroWidth, HeroHeight), LayerOf(document, staged.Hero).Transform.Size);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // Redo walks the same two placements forward again.
        Assert.True(document.Redo());
        Assert.Equal(Width * 2.0 / 3 - 528, LayerOf(document, staged.Hero).Transform.Origin.X, 9);
        Assert.True(document.Redo());
        Assert.Equal(SmartCropAndRuleOfThirdsLibrary.GoldenInset * Width,
            LayerOf(document, staged.Hero).Transform.Origin.X + 528, 9);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- the sharpen and denoise pass ----

    [Fact]
    public void TheSharpenAndDenoisePassesRewriteOnlyTheirOwnPlates()
    {
        var staged = BuildDelivery();
        var document = staged.Document;
        int depth = staged.Steps;

        Assert.NotNull(SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(
            document, staged.Hero, CompositionMode, TargetHeightFraction));
        AssertOneStep(document, ++depth);

        var detailBefore = (byte[])document.Snapshot.Images[staged.Detail].Pixels.Clone();
        int detailRow = DetailHeight / 2;

        var sharpened = ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(
            document, staged.Detail, ImageSharpenAndDenoiseLibrary.UnsharpMode, amount: 1, radiusPx: 1, threshold: 0);

        Assert.NotNull(sharpened);
        Assert.Equal(staged.Detail, sharpened!.LayerId);
        Assert.Equal(ImageSharpenAndDenoiseLibrary.UnsharpMode, sharpened.Mode);
        Assert.True(sharpened.Changed);
        Assert.Equal(DetailWidth, sharpened.Width);
        Assert.Equal(DetailHeight, sharpened.Height);
        Assert.Equal(DetailWidth * DetailHeight, sharpened.TotalPixels);
        // Exactly the two columns either side of the step moved: the plate away from it is flat.
        Assert.Equal(2 * DetailHeight, sharpened.ChangedPixels);
        Assert.Equal(2.0 / DetailWidth, sharpened.ChangedShare, 12);
        AssertOneStep(document, ++depth);

        var sharpenedPlate = document.Snapshot.Images[staged.Detail];
        Assert.Equal(47, RedOf(sharpenedPlate, DetailSplit - 1, detailRow));
        Assert.Equal(213, RedOf(sharpenedPlate, DetailSplit, detailRow));
        Assert.Equal(DarkTone.Red, RedOf(sharpenedPlate, DetailSplit - 3, detailRow));
        Assert.Equal(BrightTone.Red, RedOf(sharpenedPlate, DetailSplit + 2, detailRow));
        Assert.True(RedOf(sharpenedPlate, DetailSplit, detailRow) - RedOf(sharpenedPlate, DetailSplit - 1, detailRow)
            > BrightTone.Red - DarkTone.Red, "the pass has to widen the step the eye reads.");
        Assert.Equal((byte)255, AlphaOf(sharpenedPlate, DetailSplit, detailRow));
        Assert.Equal((byte)255, AlphaOf(sharpenedPlate, DetailSplit - 1, detailRow));
        // Only the asset moved: the layer record still names the same grid and the same file.
        Assert.Equal(new SizeD(DetailWidth, DetailHeight), LayerOf(document, staged.Detail).Transform.Size);
        Assert.Equal(ProjectValidator.Uuid(staged.Detail) + ".png", LayerOf(document, staged.Detail).ImageFile);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // A lone white speck on a flat plate is outvoted eight to one and removed exactly.
        var denoised = ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(
            document, staged.Dust, ImageSharpenAndDenoiseLibrary.DenoiseMode);

        Assert.NotNull(denoised);
        Assert.Equal(ImageSharpenAndDenoiseLibrary.DenoiseMode, denoised!.Mode);
        Assert.True(denoised.Changed);
        Assert.Equal(1, denoised.ChangedPixels);
        AssertOneStep(document, ++depth);

        var dustPlate = document.Snapshot.Images[staged.Dust];
        Assert.Equal(DustTone.Red, RedOf(dustPlate, SpeckX, SpeckY));
        Assert.Equal(DustTone.Green, GreenOf(dustPlate, SpeckX, SpeckY));
        Assert.Equal(DustTone.Blue, BlueOf(dustPlate, SpeckX, SpeckY));
        Assert.Equal(DustTone.Red, RedOf(dustPlate, 0, 0));
        Assert.Equal((byte)255, AlphaOf(dustPlate, SpeckX, SpeckY));

        // Denoising the now-clean plate finds nothing to change, so it publishes no step at all.
        var clean = ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(
            document, staged.Dust, ImageSharpenAndDenoiseLibrary.DenoiseMode);
        Assert.NotNull(clean);
        Assert.False(clean!.Changed);
        Assert.Equal(0, clean.ChangedPixels);
        AssertOneStep(document, depth);

        // Editable type is not a raster this pass may rewrite, and the refusal costs nothing.
        Assert.Null(ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(
            document, staged.Title, ImageSharpenAndDenoiseLibrary.UnsharpMode));
        AssertOneStep(document, depth);

        // One Undo puts the speck back, the next restores the plate's original bytes.
        Assert.True(document.Undo());
        Assert.Equal(255, RedOf(document.Snapshot.Images[staged.Dust], SpeckX, SpeckY));
        Assert.True(document.Undo());
        Assert.Equal(detailBefore, document.Snapshot.Images[staged.Detail].Pixels);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- the accessibility audit and its baked preview ----

    [Fact]
    public void TheAccessibilityAuditScoresTheLinesAndBakesItsPreviewAsARasterLayer()
    {
        var staged = BuildDelivery();
        var document = staged.Document;
        int depth = ApplyPictureWaves(document, staged, staged.Steps);

        var report = ColorBlindnessSimulationLibrary.AuditTextLayersContrast(document.Snapshot);

        Assert.Equal(2, report.TextLayerCount);
        Assert.Equal(1, report.PassCount);
        Assert.Equal(1, report.FailCount);
        Assert.Equal(1, report.AaPassCount);
        Assert.Equal(1, report.AaaPassCount);
        Assert.False(report.AllPass);
        Assert.Equal(1, report.FallbackBackground.Red, 9);

        // The title is measured against the slate the glyphs actually sit on, not a guessed palette.
        var title = Assert.Single(report.Findings, finding => finding.LayerId == staged.Title);
        Assert.Equal(TitleContent, title.Content);
        Assert.Equal(TitleContent, title.LayerName);
        Assert.True(title.IsVisible);
        Assert.True(title.HasMeasuredBackdrop);
        Assert.Equal(TitleInk.Red, title.Foreground.Red, 9);
        Assert.Equal(TitleInk.Green, title.Foreground.Green, 9);
        Assert.Equal(TitleInk.Blue, title.Foreground.Blue, 9);
        Assert.Equal(Backdrop.Red / 255.0, title.Background.Red, 9);
        Assert.Equal(Backdrop.Green / 255.0, title.Background.Green, 9);
        Assert.Equal(Backdrop.Blue / 255.0, title.Background.Blue, 9);
        Assert.Equal(15.03, title.Contrast.Ratio, 2);
        Assert.True(title.Contrast.PassesAAA);
        Assert.True(title.IsLargeText);
        Assert.True(title.PassesRequirement);
        Assert.Equal("AAA", title.RequirementLevel);
        Assert.Equal(1, title.ColorCount);
        Assert.Equal(TitleSize, title.FontSize, 9);
        Assert.Equal(TitleSize, title.FontSizePoints, 9);
        Assert.False(title.IsBold);

        // The dimmer line is the worst finding: it fails even the large-text floor, which is the
        // whole point of auditing the picture instead of trusting the style's own numbers.
        var subtitle = Assert.Single(report.Findings, finding => finding.LayerId == staged.Subtitle);
        Assert.Equal(SubtitleContent, subtitle.Content);
        Assert.True(subtitle.HasMeasuredBackdrop);
        Assert.Equal(Backdrop.Red / 255.0, subtitle.Background.Red, 9);
        Assert.Equal(2.11, subtitle.Contrast.Ratio, 2);
        Assert.InRange(subtitle.Contrast.Ratio, 2, 2.2);
        Assert.False(subtitle.Contrast.PassesLargeTextAA);
        Assert.False(subtitle.PassesRequirement);
        Assert.Equal("Fail", subtitle.RequirementLevel);
        Assert.True(subtitle.IsLargeText);
        Assert.Equal(SubtitleSize, subtitle.FontSizePoints, 9);
        Assert.Equal(subtitle.LayerId, report.WorstFinding!.LayerId);
        Assert.Equal(subtitle.Contrast.Ratio, report.MinimumRatio!.Value, 9);

        // The preview is an ordinary raster layer exactly over its source, published as one step.
        int layersBefore = document.LayerCount;
        string beforeManifest = ManifestOf(document);
        var beforeRender = Render(document, 120);
        Assert.Equal(HeroInk, RgbOf(beforeRender, 853, 240));

        var preview = ColorBlindnessSimulationLibrary.CreateSimulationPreviewLayer(
            document, staged.Hero, ColorVisionMode.Deuteranopia, .75);

        Assert.NotNull(preview);
        Assert.Equal(staged.Hero, preview!.SourceLayerId);
        Assert.Equal(ColorVisionMode.Deuteranopia, preview.Mode);
        Assert.Equal(.75, preview.Severity, 9);
        Assert.Equal(HeroWidth, preview.Width);
        Assert.Equal(HeroHeight, preview.Height);
        Assert.Equal("ColorVision Deuteranopia 75%", preview.LayerName);
        Assert.Equal(layersBefore + 1, document.LayerCount);
        AssertOneStep(document, ++depth);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var source = document.Snapshot.Images[staged.Hero];
        var simulated = document.Snapshot.Images[preview.LayerId];
        Assert.Equal(source.Pixels.Length, simulated.Pixels.Length);
        Assert.NotEqual(source.Pixels, simulated.Pixels);
        Assert.Equal((byte)255, AlphaOf(simulated, (int)SubjectCenterX, (int)SubjectCenterY));
        Assert.Equal(0, AlphaOf(simulated, 10, 10));
        var previewLayer = LayerOf(document, preview.LayerId);
        Assert.Null(previewLayer.Text);
        Assert.True(previewLayer.IsVisible);
        Assert.Equal(1, previewLayer.OpacityOrOne, 9);
        Assert.Equal(LayerBlendMode.Normal, previewLayer.BlendMode);
        var sourceLayer = LayerOf(document, staged.Hero);
        Assert.Equal(sourceLayer.Transform.Origin, previewLayer.Transform.Origin);
        Assert.Equal(sourceLayer.Transform.Size, previewLayer.Transform.Size);

        // The simulation really replaces the picture on the canvas, and it is not text, so the audit
        // still sees exactly the two authored lines.
        var afterRender = Render(document, 120);
        Assert.NotEqual(HeroInk, RgbOf(afterRender, 853, 240));
        Assert.Equal((byte)255, Pixel(afterRender, 853, 240).Alpha);
        Assert.Equal(2, ColorBlindnessSimulationLibrary.AuditTextLayersContrast(document.Snapshot).TextLayerCount);

        Assert.True(document.Undo());
        Assert.False(document.Snapshot.Images.ContainsKey(preview.LayerId));
        Assert.Equal(layersBefore, document.LayerCount);
        Assert.Equal(beforeManifest, ManifestOf(document));
        Assert.Equal(HeroInk, RgbOf(Render(document, 120), 853, 240));

        Assert.True(document.Redo());
        Assert.True(document.Snapshot.Images.ContainsKey(preview.LayerId));
        Assert.Equal(layersBefore + 1, document.LayerCount);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- the scope matte and the three film looks ----

    [Fact]
    public void TheScopeAndFilmLooksFrameExactlyTheirOwnWindows()
    {
        var staged = BuildDelivery();
        var document = staged.Document;
        var train = ApplyFrameWaves(document, ApplyPictureWaves(document, staged, staged.Steps));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.Equal(13, document.LayerCount);

        var timeline = document.Snapshot.Manifest.Timeline
            ?? throw new InvalidOperationException("The looks did not publish a timeline.");
        Assert.Equal(TimelineFrames, timeline.DurationFrames);
        Assert.Equal(Fps, timeline.FramesPerSecond);

        // Frame zero is before every window: neither look may have touched it.
        var untouched = Render(document, 0);
        Assert.Equal(Backdrop, RgbOf(untouched, 640, 20));
        Assert.Equal(HeroInk, RgbOf(untouched, 640, 360));

        // ---- the 2.39:1 scope matte ----
        var matte = train.Matte;
        Assert.Equal(FilmFrameStyle.CinemaLetterbox, matte.Style);
        Assert.Equal("cinema_letterbox", matte.StyleName);
        Assert.Equal(MatteStart, matte.StartFrame);
        Assert.Equal(MatteEnd, matte.EndFrame);
        Assert.Equal(MatteEnd - MatteStart, matte.FrameCount);
        Assert.Equal(MatteEnd - 1, matte.LastFrame);
        Assert.Equal(Width, matte.CanvasWidth);
        Assert.Equal(Height, matte.CanvasHeight);
        Assert.Equal(Width / (double)Height, matte.CanvasAspect, 12);
        Assert.Equal(2, matte.LayerCount);
        Assert.Equal(8, matte.KeyframeCount);
        Assert.Equal(MatteBarHeight, matte.BarHeight);
        Assert.Equal(VignetteAndFilmFrameLibrary.DefaultTargetAspect, matte.TargetAspect, 12);
        Assert.Equal(MatteBarHeight, VignetteAndFilmFrameLibrary.LetterboxBarHeight(Width, Height));

        var topBar = Assert.Single(matte.Layers, layer => layer.Role == VignetteAndFilmFrameLibrary.TopBarRole);
        var bottomBar = Assert.Single(matte.Layers, layer => layer.Role == VignetteAndFilmFrameLibrary.BottomBarRole);
        Assert.Equal((0d, 0d, (double)Width, (double)MatteBarHeight),
            (topBar.X, topBar.Y, topBar.Width, topBar.Height));
        Assert.Equal((0d, (double)(Height - MatteBarHeight), (double)Width, (double)MatteBarHeight),
            (bottomBar.X, bottomBar.Y, bottomBar.Width, bottomBar.Height));
        foreach (var layer in matte.Layers)
        {
            var track = Track(timeline, layer.Id);
            Assert.Equal(MatteStart, track.InFrame);
            Assert.Equal(MatteEnd, track.OutFrame);
        }

        // Closed, the two bands meet in the middle and nothing of the picture shows.
        var closed = Render(document, MatteStart);
        Assert.Equal(Black, RgbOf(closed, 640, 20));
        Assert.Equal(Black, RgbOf(closed, 640, 360));
        Assert.Equal(Black, RgbOf(closed, 640, 700));

        // Once the opening has settled, the bands hold the scope window and the picture is between them.
        var opened = Render(document, MatteStart + MatteOpenFrames + 4);
        Assert.Equal(Black, RgbOf(opened, 640, 20));
        Assert.Equal(HeroInk, RgbOf(opened, 640, 360));
        Assert.Equal(Black, RgbOf(opened, 640, 700));

        // ---- the 35 mm strip ----
        var strip = train.Strip;
        Assert.Equal(FilmFrameStyle.FilmStrip35mm, strip.Style);
        Assert.Equal("film_strip_35mm", strip.StyleName);
        Assert.Equal(1, strip.LayerCount);
        Assert.Equal(0, strip.KeyframeCount);
        var filmLayer = Assert.Single(strip.Layers);
        Assert.Equal(VignetteAndFilmFrameLibrary.FilmFrameRole, filmLayer.Role);
        Assert.Equal((0d, 0d, (double)Width, (double)Height),
            (filmLayer.X, filmLayer.Y, filmLayer.Width, filmLayer.Height));
        var filmGeometry = VignetteAndFilmFrameLibrary.FilmStripGeometry(Width, Height, SprocketCount);
        Assert.True(filmGeometry.IsUsable);
        Assert.Equal(61, filmGeometry.BorderWidth);
        Assert.Equal(61, strip.BorderWidth);
        Assert.Equal(StripStart, Track(timeline, filmLayer.Id).InFrame);
        Assert.Equal(StripEnd, Track(timeline, filmLayer.Id).OutFrame);

        var filmSurface = document.Snapshot.Images[filmLayer.Id];
        Assert.Equal(0, AlphaOf(filmSurface, 640, 360));
        Assert.Equal((byte)255, AlphaOf(filmSurface, 2, 2));
        Assert.InRange((int)RedOf(filmSurface, 2, 2), 0, 20);
        Assert.Equal(0, AlphaOf(filmSurface,
            (int)filmGeometry.LeftSprocketCenterX, (int)filmGeometry.SprocketCenterY(3)));

        var stripFrame = Render(document, StripStart + 14);
        Assert.Equal(HeroInk, RgbOf(stripFrame, 640, 360));
        Assert.InRange((int)RedOf(stripFrame, 640, 20), 0, 20);

        // ---- the instant print with its caption ----
        var print = train.Print;
        Assert.Equal(FilmFrameStyle.PolaroidPhoto, print.Style);
        Assert.Equal("polaroid_photo", print.StyleName);
        Assert.Equal(2, print.LayerCount);
        var printGeometry = VignetteAndFilmFrameLibrary.PolaroidGeometry(
            Width, Height, VignetteAndFilmFrameLibrary.DefaultBorderFraction);
        Assert.True(printGeometry.IsUsable);
        Assert.Equal(43, printGeometry.BorderWidth);
        Assert.Equal(155, printGeometry.BottomBorder);
        Assert.Equal(43, print.BorderWidth);
        Assert.Equal(155, print.BottomBorder);
        Assert.Equal(565, printGeometry.LipTop);
        Assert.Equal(155, printGeometry.LipHeight);

        var paper = Assert.Single(print.Layers, layer => layer.Role == VignetteAndFilmFrameLibrary.PaperFrameRole);
        var caption = Assert.Single(print.Layers, layer => layer.Role == VignetteAndFilmFrameLibrary.CaptionRole);
        Assert.Equal(PrintStart, Track(timeline, paper.Id).InFrame);
        Assert.Equal(PrintEnd, Track(timeline, paper.Id).OutFrame);
        Assert.Equal(PrintStart, Track(timeline, caption.Id).InFrame);
        Assert.Equal(PrintEnd, Track(timeline, caption.Id).OutFrame);

        var paperSurface = document.Snapshot.Images[paper.Id];
        Assert.Equal(0, AlphaOf(paperSurface, 640, 360));
        Assert.Equal((byte)255, AlphaOf(paperSurface, 640, 700));
        Assert.InRange((int)RedOf(paperSurface, 640, 700), 244, 247);
        Assert.True(RedOf(paperSurface, 640, 700) >= GreenOf(paperSurface, 640, 700));
        Assert.True(GreenOf(paperSurface, 640, 700) >= BlueOf(paperSurface, 640, 700));
        Assert.True(caption.Y >= printGeometry.LipTop, "the caption has to sit on the lip, not on the picture.");
        Assert.True(caption.Y + caption.Height <= Height, "the caption has to stay on the print.");
        Assert.InRange(caption.X + caption.Width / 2, Width / 2.0 - 1, Width / 2.0 + 1);
        Assert.Equal(CaptionText, LayerOf(document, caption.Id).Text!.Content);

        var printFrame = Render(document, PrintStart + 20);
        Assert.Equal(HeroInk, RgbOf(printFrame, 640, 360));
        Assert.InRange((int)RedOf(printFrame, 640, 700), 240, 250);

        // ---- the recording finder ----
        var hud = train.Hud;
        Assert.Equal(FilmFrameStyle.CameraViewfinderHud, hud.Style);
        Assert.Equal("camera_viewfinder", hud.StyleName);
        Assert.Equal(2, hud.LayerCount);
        Assert.Equal(0, hud.KeyframeCount);
        var overlay = Assert.Single(hud.Layers, layer => layer.Role == VignetteAndFilmFrameLibrary.HudRole);
        var label = Assert.Single(hud.Layers, layer => layer.Role == VignetteAndFilmFrameLibrary.LabelRole);
        var hudGeometry = VignetteAndFilmFrameLibrary.ViewfinderGeometry(Width, Height, showRecDot: true);
        Assert.True(hudGeometry.IsUsable);
        Assert.Equal(32, hudGeometry.Margin);
        Assert.Equal(4, hudGeometry.Stroke);
        Assert.Equal(72, hudGeometry.ArmLength);
        Assert.Equal(HudStart, Track(timeline, overlay.Id).InFrame);
        Assert.Equal(HudEnd, Track(timeline, overlay.Id).OutFrame);
        Assert.Equal(HudStart, Track(timeline, label.Id).InFrame);
        Assert.Equal(HudEnd, Track(timeline, label.Id).OutFrame);

        var overlaySurface = document.Snapshot.Images[overlay.Id];
        Assert.True(AlphaOf(overlaySurface, hudGeometry.Margin, hudGeometry.Margin) > 200);
        Assert.Equal(0, AlphaOf(overlaySurface, 300, 300));
        Assert.True(RedOf(overlaySurface, (int)hudGeometry.RecDotX, (int)hudGeometry.RecDotY)
            > GreenOf(overlaySurface, (int)hudGeometry.RecDotX, (int)hudGeometry.RecDotY) * 2);
        Assert.Equal(HudLabel, LayerOf(document, label.Id).Text!.Content);
        Assert.Equal(hudGeometry.LabelLeft, label.X, 9);

        var hudFrame = Render(document, HudStart + 18);
        Assert.Equal(HeroInk, RgbOf(hudFrame, 700, 200));
        Assert.True(RedOf(hudFrame, hudGeometry.Margin, hudGeometry.Margin) > 150);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- the director's review notes ----

    [Fact]
    public void TheDirectorNotesAnnotateTheFinishedFilmAndExportAsAReviewSheet()
    {
        var staged = BuildDelivery();
        var document = staged.Document;
        var train = ApplyFrameWaves(document, ApplyPictureWaves(document, staged, staged.Steps));
        int depth = train.Depth;

        var picture = Render(document, StripStart + 14);
        Assert.Null(TimelineMarkerAndNoteLibrary.FindMarkerLayer(document.Snapshot.Manifest));
        Assert.Empty(TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot));

        var audio = TimelineMarkerAndNoteLibrary.AddNote(document, 30, "audio",
            "Drop the needle", "Start the cue on the cut", "Miao");
        Assert.Equal(30, audio.Frame);
        Assert.Equal(TimelineMarkerAndNoteLibrary.AudioCategory, audio.Category);
        Assert.Equal("Drop the needle", audio.Title);
        Assert.Equal("Start the cue on the cut", audio.Body);
        Assert.Equal("Miao", audio.Owner);
        Assert.False(audio.Resolved);
        AssertOneStep(document, ++depth);

        // The first note creates the hidden, asset-free marker layer that carries the whole list.
        var marker = TimelineMarkerAndNoteLibrary.FindMarkerLayer(document.Snapshot.Manifest);
        Assert.NotNull(marker);
        Assert.Equal(TimelineMarkerAndNoteLibrary.MarkerLayerName, marker!.Name);
        Assert.False(marker.IsVisible);
        Assert.Null(marker.ImageFile);
        Assert.Null(marker.Text);
        Assert.True(TimelineMarkerAndNoteLibrary.IsMarkerLayer(marker));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var wire = TimelineMarkerAndNoteLibrary.AddNote(document, 110, "vfx",
            "Remove the wire", "Paint it out on the wide", "Ada");
        AssertOneStep(document, ++depth);
        var opening = TimelineMarkerAndNoteLibrary.AddNote(document, 160, "Review", "Trim the opening");
        AssertOneStep(document, ++depth);
        var master = TimelineMarkerAndNoteLibrary.AddNote(document, 200, "Todo", "Deliver the master");
        AssertOneStep(document, ++depth);
        Assert.Equal(14, document.LayerCount);

        var notes = TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot);
        Assert.Equal(new[] { audio.Id, wire.Id, opening.Id, master.Id }, notes.Select(note => note.Id).ToArray());
        Assert.Equal(
            new[]
            {
                TimelineMarkerAndNoteLibrary.AudioCategory, TimelineMarkerAndNoteLibrary.VfxCategory,
                TimelineMarkerAndNoteLibrary.ReviewCategory, TimelineMarkerAndNoteLibrary.TodoCategory,
            },
            notes.Select(note => note.Category).ToArray());
        Assert.Equal("00:00:04:14", TimelineMarkerAndNoteLibrary.FormatTimecode(110, Fps));

        // Category and range filters read the same store, in frame order.
        var cleanup = Assert.Single(TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot, "VFX"));
        Assert.Equal(wire.Id, cleanup.Id);
        var window = TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot, null, 30, 160);
        Assert.Equal(new[] { audio.Id, wire.Id, opening.Id }, window.Select(note => note.Id).ToArray());

        // The notes are metadata: not one byte of the composited frame moved.
        var afterNotes = Render(document, StripStart + 14);
        Assert.Equal(picture.Pixels, afterNotes.Pixels);

        // Resolving is one step; asking for the status a note already has publishes nothing.
        Assert.True(TimelineMarkerAndNoteLibrary.ResolveNote(document, wire.Id));
        AssertOneStep(document, ++depth);
        Assert.False(TimelineMarkerAndNoteLibrary.ResolveNote(document, Guid.NewGuid()));
        AssertOneStep(document, depth);

        var reviewed = TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot);
        Assert.True(reviewed.Single(note => note.Id == wire.Id).Resolved);
        string csv = TimelineMarkerAndNoteLibrary.ExportNotesCsv(reviewed, Fps);
        string[] rows = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, rows.Length);
        Assert.Equal("Id,Frame,Timecode,Category,Status,Owner,Title,Body", rows[0]);
        Assert.Contains(",30,00:00:01:06,Audio,Open,Miao,Drop the needle,Start the cue on the cut", csv);
        Assert.Contains(",110,00:00:04:14,Vfx,Resolved,Ada,Remove the wire,Paint it out on the wide", csv);
        Assert.Contains(",160,00:00:06:16,Review,Open,,Trim the opening,", csv);
        Assert.Contains(",200,00:00:08:08,Todo,Open,,Deliver the master,", csv);

        string markdown = TimelineMarkerAndNoteLibrary.ExportNotesMarkdown(reviewed, Fps);
        Assert.StartsWith("# Review notes", markdown);
        Assert.Contains("- **Notes:** 4", markdown);
        Assert.Contains("- **Open:** 3", markdown);
        Assert.Contains("- **Resolved:** 1", markdown);
        Assert.Contains("- **Categories:** Review 1, Vfx 1, Audio 1, Todo 1", markdown);
        Assert.Contains("- **Span:** frames 30-200 (00:00:01:06 to 00:00:08:08)", markdown);
        Assert.Contains("| 110 | 00:00:04:14 | Vfx | Resolved | Ada | Remove the wire | Paint it out on the wide |",
            markdown);

        // A refused note writes nothing: the store and the history keep exactly what they had.
        Assert.Throws<ArgumentException>(
            () => TimelineMarkerAndNoteLibrary.AddNote(document, 0, "Color", "A note"));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => TimelineMarkerAndNoteLibrary.AddNote(document, -1, "Review", "A note"));
        AssertOneStep(document, depth);

        // Undo reopens the note, then takes the last note away with its stored row.
        Assert.True(document.Undo());
        Assert.False(TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot)
            .Single(note => note.Id == wire.Id).Resolved);
        Assert.True(document.Undo());
        Assert.DoesNotContain(TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot),
            note => note.Id == master.Id);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // Redo puts both back on the same marker layer.
        Assert.True(document.Redo());
        Assert.True(document.Redo());
        Assert.Equal(new[] { audio.Id, wire.Id, opening.Id, master.Id },
            TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot).Select(note => note.Id).ToArray());
        Assert.Equal(14, document.LayerCount);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- the milestone backup and the rollback it guarantees ----

    [Fact]
    public async Task TheMilestoneBackupRestoresTheFinishedProject()
    {
        using var folder = new ScratchFolder();
        var staged = BuildDelivery();
        var document = staged.Document;
        int depth = ApplyPictureWaves(document, staged, staged.Steps);
        depth = ApplyPreviewWave(document, staged, depth);
        var train = ApplyFrameWaves(document, depth);
        depth = ApplyReviewNotes(document, train.Depth).Depth;
        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.Equal(15, document.LayerCount);

        string project = folder.File("waves-26-28.comp");
        await ProjectStore.SaveAsync(document.Snapshot, project);
        Assert.True(ProjectStore.IsProjectDirectory(project));

        string backupRoot = folder.File("milestones");
        var milestone = await ProjectBackupAndVersionLibrary.CreateBackupAsync(
            project, backupRoot, "Waves 26 to 28", maxRetainedBackups: 2);

        Assert.True(milestone.IsValid);
        Assert.Equal("Waves 26 to 28", milestone.Label);
        Assert.Equal(document.LayerCount, milestone.LayerCount);
        Assert.True(milestone.TotalBytes > 0);
        Assert.True(Directory.Exists(milestone.BackupPath));
        Assert.NotEqual(Path.GetFullPath(project), Path.GetFullPath(milestone.BackupPath));
        Assert.Contains("waves-26-to-28", Path.GetFileName(milestone.BackupPath));
        Assert.True(File.Exists(Path.Combine(milestone.BackupPath, ProjectStore.ManifestFileName)));
        Assert.True(File.Exists(Path.Combine(milestone.BackupPath,
            ProjectBackupAndVersionLibrary.MetadataFileName)));
        int assetCount = document.Snapshot.Images.Count;
        int copiedAssets = Directory.EnumerateFiles(
            Path.Combine(milestone.BackupPath, ProjectStore.ImagesFolderName), "*.png").Count();
        Assert.Equal(assetCount, copiedAssets);
        Assert.True(await ProjectBackupAndVersionLibrary.VerifyBackupAsync(milestone.BackupPath));

        var listed = await ProjectBackupAndVersionLibrary.ListBackupsAsync(backupRoot);
        var only = Assert.Single(listed);
        Assert.Equal(milestone.BackupPath, only.BackupPath);
        Assert.Equal(milestone.CreatedUtc, only.CreatedUtc);
        Assert.Equal(milestone.LayerCount, only.LayerCount);

        var milestoneSnapshot = await ProjectStore.LoadAsync(milestone.BackupPath);
        var milestoneNotes = TimelineMarkerAndNoteLibrary.ListNotes(milestoneSnapshot);
        Assert.Equal(
            new[] { "Drop the needle", "Remove the wire", "Trim the opening", "Deliver the master" },
            milestoneNotes.Select(note => note.Title).ToArray());

        // The work moves on: a fifth note joins the review list and the package is saved again.
        var scratch = TimelineMarkerAndNoteLibrary.AddNote(document, 4, "Todo", "Scratch note after the milestone");
        AssertOneStep(document, ++depth);
        await ProjectStore.SaveAsync(document.Snapshot, project);
        var mutated = await ProjectStore.LoadAsync(project);
        Assert.Contains(TimelineMarkerAndNoteLibrary.ListNotes(mutated), note => note.Id == scratch.Id);

        // Restoring the milestone brings the package exactly back, marker layer and all.
        var restored = await ProjectBackupAndVersionLibrary.RestoreBackupAsync(
            milestone.BackupPath, project);

        Assert.True(restored.IsValid);
        Assert.Equal(milestone.Label, restored.Label);
        Assert.Equal(milestone.CreatedUtc, restored.CreatedUtc);
        Assert.Equal(milestone.LayerCount, restored.LayerCount);
        Assert.Equal(Path.GetFullPath(project), Path.GetFullPath(restored.BackupPath));

        var reloaded = await ProjectStore.LoadAsync(project);
        ProjectValidator.Validate(reloaded.Manifest);
        Assert.Equal(milestoneSnapshot.Manifest.DocumentId, reloaded.Manifest.DocumentId);
        Assert.Equal(milestoneSnapshot.Manifest.Layers.Select(layer => layer.Id),
            reloaded.Manifest.Layers.Select(layer => layer.Id));
        Assert.Equal(milestoneSnapshot.Manifest.Layers.Select(layer => layer.Name),
            reloaded.Manifest.Layers.Select(layer => layer.Name));
        var reloadedNotes = TimelineMarkerAndNoteLibrary.ListNotes(reloaded);
        Assert.Equal(milestoneNotes.Select(note => note.Id), reloadedNotes.Select(note => note.Id));
        Assert.Equal(milestoneNotes.Select(note => note.Title), reloadedNotes.Select(note => note.Title));
        Assert.DoesNotContain(reloadedNotes, note => note.Title == "Scratch note after the milestone");
        Assert.NotNull(TimelineMarkerAndNoteLibrary.FindMarkerLayer(reloaded.Manifest));

        // The restore leaves no working folder behind in the package's parent.
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(folder.FolderPath), entry =>
        {
            string name = Path.GetFileName(entry);
            return name.StartsWith('.');
        });

        // A damaged milestone is refused and the destination keeps the project it already had.
        Directory.Delete(Path.Combine(milestone.BackupPath, ProjectStore.ImagesFolderName), recursive: true);
        await Assert.ThrowsAsync<ProjectFormatException>(() =>
            ProjectBackupAndVersionLibrary.RestoreBackupAsync(milestone.BackupPath, project));
        var survivor = await ProjectStore.LoadAsync(project);
        Assert.Equal(reloaded.Manifest.Layers.Select(layer => layer.Id),
            survivor.Manifest.Layers.Select(layer => layer.Id));
        ProjectValidator.Validate(survivor.Manifest);
    }

    // ---- the cue that ships with the delivery ----

    [Fact]
    public void TheAudioCueIsMasteredReshapedAndCutIntoTheSameDelivery()
    {
        using var folder = new ScratchFolder();
        string cue = folder.File("cue.wav");
        float[] tone = Sine(AudioFrames, channels: 1, CueFrequency, CueAmplitude, AudioRate);
        AudioDuckingAndFadeLibrary.WriteWav(cue, tone, channels: 1, sampleRate: AudioRate);

        // The preset's promise is a response, and the processor is held to it: a steady 1 kHz tone
        // comes out at exactly the gain the preset's own transfer functions predict.
        float[] shaped = (float[])tone.Clone();
        AudioEqAndLimiterLibrary.ApplyEqPreset(shaped, channels: 1, AudioRate, AudioPreset);
        int settled = AudioFrames / 2;
        double measuredDb = AudioDuckingAndFadeLibrary.ToDbfs(
            Rms(shaped.AsSpan(settled)) / Rms(tone.AsSpan(settled)));
        Assert.Equal(AudioEqAndLimiterLibrary.PredictedGainDb(AudioPreset, AudioRate, CueFrequency), measuredDb, 1);

        // The file pass chains the EQ and the limiter in that order, and the finished file is under
        // the ceiling the caller asked for, at the source's own rate and channel count.
        string masteredPath = folder.File(Path.Combine("mastered", "cue-eq.wav"));
        var eq = AudioEqAndLimiterLibrary.ApplyEqPresetWav(
            masteredPath, cue, "Voice-Clarity", limitCeilingDbfs: CeilingDbfs);

        double ceiling = AudioDuckingAndFadeLibrary.FromDbfs(CeilingDbfs);
        Assert.Equal("eq", eq.Operation);
        Assert.Equal(AudioPreset, eq.Preset);
        Assert.Equal(AudioRate, eq.SampleRate);
        Assert.Equal(1, eq.Channels);
        Assert.Equal(AudioFrames, eq.Frames);
        Assert.Equal(.5, eq.DurationSeconds, 9);
        Assert.Equal(44L + AudioFrames * 2L, eq.FileSizeBytes);
        Assert.True(eq.Limiter.HasValue);
        var limiter = eq.Limiter.Value;
        Assert.Equal(ceiling, limiter.CeilingLinear, 12);
        Assert.Equal(CeilingDbfs, limiter.CeilingDbfs, 9);
        Assert.True(limiter.Limited);
        Assert.Equal(AudioFrames, limiter.Samples);
        Assert.True(limiter.PeakAfter <= ceiling);
        Assert.True(eq.Peak <= ceiling);
        Assert.True(limiter.PeakReductionDb < 0);

        var mastered = AudioDuckingAndFadeLibrary.ReadWav(masteredPath);
        Assert.Equal(AudioFrames, mastered.Frames);
        Assert.True(AudioEqAndLimiterLibrary.MeasurePeak(mastered.Samples) <= ceiling + 1e-4);

        // The delivery is retimed to double speed, which halves the frames exactly.
        string fasterPath = folder.File("cue-eq-2x.wav");
        var speed = AudioPitchAndSpeedLibrary.ResampleSpeedWav(fasterPath, masteredPath, 2);
        Assert.Equal(AudioSpeedOperation.Speed, speed.Operation);
        Assert.Equal(AudioFrames, speed.SourceFrames);
        Assert.Equal(AudioFrames / 2, speed.Frames);
        Assert.Equal(2, speed.SpeedRatio, 9);
        Assert.Equal(.25, speed.DurationSeconds, 9);
        Assert.Equal(.5, speed.SourceDurationSeconds, 9);
        Assert.Equal(44L + AudioFrames, speed.FileSizeBytes);

        // The reverse cut is frame-accurate and keeps every channel in its own lane.
        string reversePath = folder.File("cue-eq-2x-reverse.wav");
        var reverse = AudioPitchAndSpeedLibrary.ReverseWav(reversePath, fasterPath);
        Assert.Equal(AudioSpeedOperation.Reverse, reverse.Operation);
        Assert.Equal(speed.Frames, reverse.Frames);
        Assert.Equal(1, reverse.SpeedRatio, 9);
        var forward = AudioDuckingAndFadeLibrary.ReadWav(fasterPath);
        var backwards = AudioDuckingAndFadeLibrary.ReadWav(reversePath);
        Assert.Equal(forward.Frames, backwards.Frames);
        // The reverse swaps whole frames: the file's last frame is now its first, to within the
        // single quantization step a 16-bit re-write can move an already-quantized sample by.
        Assert.Equal(forward.Samples[^1], backwards.Samples[0], 3);
        Assert.Equal(forward.Samples[0], backwards.Samples[^1], 3);

        // The in-memory moves: the loop overlaps each seam by the requested crossfade, and the trim
        // keeps only the frames between the first and last that are not silence.
        float[] loopCue = Sine(800, channels: 1, 500, .5, 8_000);
        float[] looped = AudioPitchAndSpeedLibrary.LoopSeamless(
            loopCue, channels: 1, sampleRate: 8_000, repeatCount: 3, crossfadeSeconds: .01);
        Assert.Equal(2_240, looped.Length);
        Assert.Equal(loopCue[0], looped[0]);
        Assert.True(Array.TrueForAll(looped, float.IsFinite));
        Assert.InRange(AudioEqAndLimiterLibrary.MeasurePeak(looped), .49, .51);

        var padded = new float[1_000];
        for (int at = 100; at < 600; at++) padded[at] = .5f;
        float[] trimmed = AudioPitchAndSpeedLibrary.TrimSilenceEdges(padded, channels: 1);
        Assert.Equal(500, trimmed.Length);
        Assert.Equal(.5f, trimmed[0]);
        Assert.Equal(.5f, trimmed[^1]);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => AudioPitchAndSpeedLibrary.ResampleSpeed(new float[8], channels: 1,
                AudioPitchAndSpeedLibrary.MaxSpeedRatio + 1));
        Assert.Equal(4, AudioPitchAndSpeedLibrary.MaxSpeedRatio, 9);

        // The mastered cue becomes a director's note on the same delivery, and the review sheet that
        // already carries the picture's notes carries this one too.
        var staged = BuildDelivery();
        var document = staged.Document;
        int depth = staged.Steps;
        var note = TimelineMarkerAndNoteLibrary.AddNote(document, 239, "audio",
            "Cue mastered to -1 dBFS", "Voice clarity, limited, cut at double speed, reversed", "Miao");
        AssertOneStep(document, ++depth);
        var audioNotes = TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot, TimelineMarkerAndNoteLibrary.AudioCategory);
        var stored = Assert.Single(audioNotes);
        Assert.Equal(note.Id, stored.Id);
        Assert.Equal("00:00:09:23", TimelineMarkerAndNoteLibrary.FormatTimecode(stored.Frame, Fps));
        string sheet = TimelineMarkerAndNoteLibrary.ExportNotesCsv(audioNotes, Fps);
        Assert.Contains("Cue mastered to -1 dBFS", sheet);
        Assert.Contains("00:00:09:23", sheet);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- the whole train, backwards and forwards ----

    [Fact]
    public void TheWholeWave26To28TrainUndoesToItsFirstFrameAndRedoesBack()
    {
        var staged = BuildDelivery();
        var document = staged.Document;
        int depth = ApplyPictureWaves(document, staged, staged.Steps);
        depth = ApplyPreviewWave(document, staged, depth);
        depth = ApplyFrameWaves(document, depth).Depth;
        depth = ApplyReviewNotes(document, depth).Depth;
        Assert.Equal(staged.Steps + 13, depth);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        string finalManifest = ManifestOf(document);
        var finalPixels = CapturePixels(document);
        int finalSteps = document.HistoryStates.Count;
        Assert.Equal(depth, finalSteps);
        Assert.Equal(15, document.LayerCount);

        // Every engine of waves 26 through 28 left its own named step on the one stack.
        var operations = document.HistoryStates.Select(state => state.Operation).ToList();
        Assert.Single(operations, name => name == "SmartCrop");
        Assert.Equal(
            new[] { ImageSharpenAndDenoiseLibrary.OperationName, ImageSharpenAndDenoiseLibrary.OperationName },
            operations.Where(name => name == ImageSharpenAndDenoiseLibrary.OperationName));
        Assert.Single(operations, name => name == ColorBlindnessSimulationLibrary.PreviewOperationName);
        Assert.Single(operations, name => name == "CinemaLetterbox");
        Assert.Single(operations, name => name == "FilmStrip35mmFrame");
        Assert.Single(operations, name => name == "PolaroidPhotoFrame");
        Assert.Single(operations, name => name == "CameraViewfinderHud");
        Assert.Equal(
            new[] { "Add review note", "Add review note", "Add review note", "Add review note" },
            operations.Where(name => name == "Add review note"));
        Assert.Single(operations, name => name == "Resolve review note");
        Assert.All(document.HistoryStates, state => Assert.False(string.IsNullOrWhiteSpace(state.Operation)));

        // Undo the entire release train: every library step, every import, the timeline and the fill.
        int undone = 0;
        while (document.CanUndo)
        {
            Assert.True(document.Undo(), "A published step refused to undo.");
            undone++;
        }
        Assert.Equal(finalSteps - 1, undone);
        Assert.False(document.CanUndo);
        Assert.True(document.CanRedo);
        var current = Assert.Single(document.HistoryStates, state => state.IsCurrent);
        Assert.Equal("Initial", current.Operation);
        Assert.True(current.IsBaseline);
        Assert.All(document.HistoryStates, state => Assert.Equal(!state.IsCurrent, state.IsFuture));
        Assert.Equal(staged.InitialManifest, ManifestOf(document));
        Assert.Single(document.Snapshot.Manifest.Layers);
        Assert.Equal(staged.InitialPixels.Count, document.Snapshot.Images.Count);
        foreach (var pair in staged.InitialPixels)
        {
            Assert.True(document.Snapshot.Images.TryGetValue(pair.Key, out var restored),
                "The first frame lost a raster on the way back.");
            Assert.Equal(pair.Value, restored!.Pixels);
        }
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // Redo the whole train: the manifest, the marker layer and every raster come back exactly.
        int redone = 0;
        while (document.CanRedo)
        {
            Assert.True(document.Redo(), "A published step refused to redo.");
            redone++;
        }
        Assert.Equal(undone, redone);
        Assert.False(document.CanRedo);
        Assert.Equal(finalSteps, document.HistoryStates.Count);
        Assert.Equal(finalManifest, ManifestOf(document));
        Assert.Equal(15, document.LayerCount);
        Assert.Equal(finalPixels.Count, document.Snapshot.Images.Count);
        foreach (var pair in finalPixels)
        {
            Assert.True(document.Snapshot.Images.TryGetValue(pair.Key, out var surface),
                "The last frame lost a raster on the way forward.");
            Assert.Equal(pair.Value, surface!.Pixels);
        }
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The stack is symmetric: the same walk back and forward again lands on the same bytes, and
        // the composited film still carries the scope window and the review annotation.
        while (document.CanUndo) Assert.True(document.Undo());
        Assert.Equal(staged.InitialManifest, ManifestOf(document));
        while (document.CanRedo) Assert.True(document.Redo());
        Assert.Equal(finalManifest, ManifestOf(document));
        var filmFrame = Render(document, StripStart + 14);
        Assert.Equal((byte)255, Pixel(filmFrame, 640, 360).Alpha);
        Assert.Equal(
            new[] { "Drop the needle", "Remove the wire", "Trim the opening", "Deliver the master" },
            TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot).Select(note => note.Title).ToArray());
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- fixtures ----

    private const int SubjectWidth = SubjectRight - SubjectLeft + 1;
    private const int SubjectHeight = SubjectBottom - SubjectTop + 1;

    /// <summary>
    /// One 1280 x 720, ten-second delivery with its rasters and ids: a slate fill, the hero plate the
    /// composition pass reframes, the step plate the sharpener rewrites, the dusty plate the median
    /// cleans, and the two lines the accessibility audit scores. Nothing here is a wave-26, wave-27 or
    /// wave-28 call yet; the returned step count is the depth the first library edit is asserted against.
    /// </summary>
    private static Staged BuildDelivery()
    {
        var document = EditorDocument.Create(Width, Height);
        string initialManifest = ManifestOf(document);
        var initialPixels = CapturePixels(document);

        var background = document.Snapshot.Manifest.Layers[0];
        Assert.True(document.FillPixels(background.Id, Backdrop.Red, Backdrop.Green, Backdrop.Blue));
        Assert.True(document.SetAnimationSettings(TimelineFrames, Fps, loop: true));
        int depth = document.HistoryStates.Count;

        Guid hero = AddPlate(document, "Hero Insert", HeroSurface(), 700, 40);
        AssertOneStep(document, ++depth);
        Guid detail = AddPlate(document, "Detail Plate",
            StepSurface(DetailWidth, DetailHeight, DetailSplit, DarkTone, BrightTone), 40, 40);
        AssertOneStep(document, ++depth);
        Guid dust = AddPlate(document, "Dust Plate", DustSurface(), 220, 40);
        AssertOneStep(document, ++depth);
        Guid title = AddLine(document, TitleContent, TitleSize, TitleInk, 60, 480);
        AssertOneStep(document, ++depth);
        Guid subtitle = AddLine(document, SubtitleContent, SubtitleSize, SubtitleInk, 60, 560);
        AssertOneStep(document, ++depth);

        return new Staged(document, hero, detail, dust, title, subtitle, initialManifest, initialPixels, depth);
    }

    /// <summary>
    /// The three writing calls of wave 26 that make the picture the looks are laid over: the composition
    /// pass, the unsharp mask on the step plate and the median denoise on the dusty plate. Each is proven
    /// to publish exactly one history step and to leave a manifest the validator accepts.
    /// </summary>
    private static int ApplyPictureWaves(EditorDocument document, Staged staged, int depth)
    {
        var framed = SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(
            document, staged.Hero, CompositionMode, TargetHeightFraction);
        Assert.NotNull(framed);
        Assert.True(framed!.Changed);
        AssertOneStep(document, ++depth);

        var sharpened = ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(
            document, staged.Detail, ImageSharpenAndDenoiseLibrary.UnsharpMode, amount: 1, radiusPx: 1, threshold: 0);
        Assert.NotNull(sharpened);
        Assert.True(sharpened!.Changed);
        AssertOneStep(document, ++depth);

        var denoised = ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(
            document, staged.Dust, ImageSharpenAndDenoiseLibrary.DenoiseMode);
        Assert.NotNull(denoised);
        Assert.True(denoised!.Changed);
        AssertOneStep(document, ++depth);

        ProjectValidator.Validate(document.Snapshot.Manifest);
        return depth;
    }

    /// <summary>
    /// The wave-28 accessibility step: the audit's deuteranopia simulation baked onto the framed hero as
    /// an ordinary raster layer, in one undoable step, over the picture it was measured from.
    /// </summary>
    private static int ApplyPreviewWave(EditorDocument document, Staged staged, int depth)
    {
        var preview = ColorBlindnessSimulationLibrary.CreateSimulationPreviewLayer(
            document, staged.Hero, ColorVisionMode.Deuteranopia, .75);
        Assert.NotNull(preview);
        Assert.Equal(staged.Hero, preview!.SourceLayerId);
        Assert.Equal(ColorVisionMode.Deuteranopia, preview.Mode);
        Assert.Equal(.75, preview.Severity, 9);
        Assert.Equal(HeroWidth, preview.Width);
        Assert.Equal(HeroHeight, preview.Height);
        Assert.Equal("ColorVision Deuteranopia 75%", preview.LayerName);
        AssertOneStep(document, ++depth);
        ProjectValidator.Validate(document.Snapshot.Manifest);
        return depth;
    }

    /// <summary>
    /// The four looks of wave 27 in the order a finishing pass makes them, each clipped to its own
    /// window of the same ten-second film: the scope matte, the 35 mm strip, the instant print with its
    /// caption and the recording finder. Each is one step and leaves the manifest valid.
    /// </summary>
    private static FrameTrain ApplyFrameWaves(EditorDocument document, int depth)
    {
        var matte = VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(
            document, MatteStart, MatteEnd, animateOpen: true, openFrames: MatteOpenFrames);
        Assert.NotNull(matte);
        Assert.True(matte!.Changed);
        AssertOneStep(document, ++depth);

        var strip = VignetteAndFilmFrameLibrary.ApplyFilmStrip35mmFrame(
            document, StripStart, StripEnd, SprocketCount);
        Assert.NotNull(strip);
        Assert.True(strip!.Changed);
        AssertOneStep(document, ++depth);

        var print = VignetteAndFilmFrameLibrary.ApplyPolaroidPhotoFrame(
            document, CaptionText, PrintStart, PrintEnd);
        Assert.NotNull(print);
        Assert.True(print!.Changed);
        AssertOneStep(document, ++depth);

        var hud = VignetteAndFilmFrameLibrary.ApplyCameraViewfinderHud(
            document, HudLabel, HudStart, HudEnd);
        Assert.NotNull(hud);
        Assert.True(hud!.Changed);
        AssertOneStep(document, ++depth);

        ProjectValidator.Validate(document.Snapshot.Manifest);
        return new FrameTrain(depth, matte, strip, print, hud);
    }

    /// <summary>
    /// The director's four notes and one resolve, in the order a review makes them: an audio cue, a
    /// VFX request, a trim and a delivery to-do, then the VFX note closed. Five steps, one marker layer.
    /// </summary>
    private static ReviewTrain ApplyReviewNotes(EditorDocument document, int depth)
    {
        var audio = TimelineMarkerAndNoteLibrary.AddNote(document, 30, "audio",
            "Drop the needle", "Start the cue on the cut", "Miao");
        AssertOneStep(document, ++depth);
        var vfx = TimelineMarkerAndNoteLibrary.AddNote(document, 110, "vfx",
            "Remove the wire", "Paint it out on the wide", "Ada");
        AssertOneStep(document, ++depth);
        var trim = TimelineMarkerAndNoteLibrary.AddNote(document, 160, "Review", "Trim the opening");
        AssertOneStep(document, ++depth);
        var todo = TimelineMarkerAndNoteLibrary.AddNote(document, 200, "Todo", "Deliver the master");
        AssertOneStep(document, ++depth);
        Assert.True(TimelineMarkerAndNoteLibrary.ResolveNote(document, vfx.Id));
        AssertOneStep(document, ++depth);
        ProjectValidator.Validate(document.Snapshot.Manifest);
        return new ReviewTrain(depth, audio, vfx, trim, todo);
    }

    /// <summary>
    /// The hero plate: a 200 by 180 opaque subject inset in a 400 by 300 transparent plate, so the
    /// subject's centroid is measurably off the plate's own center and the margins are matte.
    /// </summary>
    private static Surface HeroSurface()
    {
        var surface = new Surface(HeroWidth, HeroHeight);
        for (int y = SubjectTop; y <= SubjectBottom; y++)
            for (int x = SubjectLeft; x <= SubjectRight; x++)
                WritePixel(surface, x, y, HeroInk, 255);
        return surface;
    }

    /// <summary>
    /// A vertical step edge: every column left of <paramref name="split"/> is
    /// <paramref name="left"/> and every column from it on is <paramref name="right"/>, all opaque.
    /// </summary>
    private static Surface StepSurface(int width, int height, int split,
        (byte Red, byte Green, byte Blue) left, (byte Red, byte Green, byte Blue) right)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                WritePixel(surface, x, y, x < split ? left : right, 255);
        return surface;
    }

    /// <summary>A flat plate with one lone white speck: the defect the 3 by 3 median removes exactly.</summary>
    private static Surface DustSurface()
    {
        var surface = new Surface(DustWidth, DustHeight);
        for (int y = 0; y < DustHeight; y++)
            for (int x = 0; x < DustWidth; x++)
                WritePixel(surface, x, y, DustTone, 255);
        WritePixel(surface, SpeckX, SpeckY, (255, 255, 255), 255);
        return surface;
    }

    /// <summary>One premultiplied pixel from a straight color and a coverage.</summary>
    private static void WritePixel(Surface surface, int x, int y,
        (byte Red, byte Green, byte Blue) color, byte alpha)
    {
        int at = y * surface.Stride + x * 4;
        surface.Pixels[at] = Premultiplied(color.Red, alpha);
        surface.Pixels[at + 1] = Premultiplied(color.Green, alpha);
        surface.Pixels[at + 2] = Premultiplied(color.Blue, alpha);
        surface.Pixels[at + 3] = alpha;
    }

    /// <summary>One straight channel stored the way a premultiplied surface holds it, at or under its alpha.</summary>
    private static byte Premultiplied(byte channel, byte alpha) =>
        (byte)Math.Min(alpha, (int)(channel * alpha / 255.0 + 0.5));

    /// <summary>Imports one plate and places its top-left corner, then hands back its id.</summary>
    private static Guid AddPlate(EditorDocument document, string name, Surface image, double x, double y)
    {
        var layer = document.ImportImage(image, name);
        layer.Transform = new LayerTransform
        {
            Origin = new PointD(x, y),
            Size = new SizeD(image.Width, image.Height),
        };
        return layer.Id;
    }

    /// <summary>One line of point type, the un-audited state the accessibility pass starts from.</summary>
    private static Guid AddLine(EditorDocument document, string content, double fontSize,
        (double Red, double Green, double Blue) ink, double x, double y)
    {
        var layer = document.AddTextLayer(new LayerTextStyle
        {
            Content = content,
            FontName = "Segoe UI",
            FontSize = fontSize,
            Red = ink.Red,
            Green = ink.Green,
            Blue = ink.Blue,
            Alignment = TextAlignment.Left,
            Tracking = 0,
            Leading = 0,
        }, new PointD(x, y));
        Assert.NotNull(layer);
        return layer!.Id;
    }

    /// <summary>Proves one library call published exactly one history step, and that the step is named.</summary>
    private static void AssertOneStep(EditorDocument document, int expectedDepth)
    {
        Assert.Equal(expectedDepth, document.HistoryStates.Count);
        Assert.False(string.IsNullOrWhiteSpace(document.HistoryStates[^1].Operation),
            "A library published an undo step with no operation name.");
    }

    /// <summary>One composited frame of a project, at the project's own size.</summary>
    private static Surface Render(EditorDocument document, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(document.Snapshot, frame)).Render();

    private static (byte Red, byte Green, byte Blue, byte Alpha) Pixel(Surface surface, int x, int y)
    {
        int at = y * surface.Stride + x * 4;
        return (surface.Pixels[at], surface.Pixels[at + 1], surface.Pixels[at + 2], surface.Pixels[at + 3]);
    }

    private static (byte Red, byte Green, byte Blue) RgbOf(Surface surface, int x, int y)
    {
        int at = y * surface.Stride + x * 4;
        return (surface.Pixels[at], surface.Pixels[at + 1], surface.Pixels[at + 2]);
    }

    private static byte RedOf(Surface surface, int x, int y) => surface.Pixels[y * surface.Stride + x * 4];

    private static byte GreenOf(Surface surface, int x, int y) => surface.Pixels[y * surface.Stride + x * 4 + 1];

    private static byte BlueOf(Surface surface, int x, int y) => surface.Pixels[y * surface.Stride + x * 4 + 2];

    /// <summary>One pixel's coverage in a stored grid.</summary>
    private static int AlphaOf(Surface surface, int x, int y) => surface.Pixels[y * surface.Stride + x * 4 + 3];

    private static ProjectLayerRecord LayerOf(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Layers.Single(layer => layer.Id == layerId);

    private static LayerAnimationTrack Track(ProjectTimeline timeline, Guid layerId) =>
        timeline.Tracks.Single(track => track.LayerId == layerId);

    private static Dictionary<Guid, byte[]> CapturePixels(EditorDocument document) =>
        document.Snapshot.Images.ToDictionary(pair => pair.Key, pair => (byte[])pair.Value.Pixels.Clone());

    private static string ManifestOf(EditorDocument document) => ManifestJson.Serialize(document.Snapshot.Manifest);

    /// <summary>One interleaved sine cue, the material the EQ, limiter and retime passes are measured on.</summary>
    private static float[] Sine(int frames, int channels, double frequencyHz, double amplitude, int sampleRate)
    {
        var samples = new float[frames * channels];
        for (int frame = 0; frame < frames; frame++)
        {
            float value = (float)(amplitude * Math.Sin(2 * Math.PI * frequencyHz * frame / sampleRate));
            for (int channel = 0; channel < channels; channel++)
                samples[frame * channels + channel] = value;
        }
        return samples;
    }

    /// <summary>The root mean square of a span of samples, which is how a steady state's gain is read back.</summary>
    private static double Rms(ReadOnlySpan<float> samples)
    {
        double sumSquares = 0;
        foreach (float sample in samples) sumSquares += (double)sample * sample;
        return samples.Length > 0 ? Math.Sqrt(sumSquares / samples.Length) : 0;
    }

    /// <summary>The staged delivery, plus the baseline and depth an assertion needs to walk it back.</summary>
    private sealed record Staged(
        EditorDocument Document,
        Guid Hero,
        Guid Detail,
        Guid Dust,
        Guid Title,
        Guid Subtitle,
        string InitialManifest,
        IReadOnlyDictionary<Guid, byte[]> InitialPixels,
        int Steps);

    /// <summary>What the four looks published, plus the depth the next library call is asserted against.</summary>
    private sealed record FrameTrain(
        int Depth,
        FilmFrameResult Matte,
        FilmFrameResult Strip,
        FilmFrameResult Print,
        FilmFrameResult Hud);

    /// <summary>What the review notes published, plus the depth the next library call is asserted against.</summary>
    private sealed record ReviewTrain(
        int Depth,
        TimelineNoteItem Audio,
        TimelineNoteItem Vfx,
        TimelineNoteItem Trim,
        TimelineNoteItem Todo);

    /// <summary>
    /// A unique scratch folder that removes itself, so a failed assert never leaves litter. The process
    /// temp root is preferred; a hardened agent sandbox can deny it to child processes, and the test
    /// assembly's own folder is always writable, so the folder falls back there instead of failing a
    /// test for a reason that has nothing to do with the engine.
    /// </summary>
    private sealed class ScratchFolder : IDisposable
    {
        public ScratchFolder()
        {
            FolderPath = Path.Combine(Root(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(FolderPath);
        }

        public string FolderPath { get; }

        public string File(string name) => Path.Combine(FolderPath, name);

        private static string Root()
        {
            string[] candidates =
            [
                Path.Combine(Path.GetTempPath(), "compositor-waves-26-28"),
                Path.Combine(AppContext.BaseDirectory, "waves-scratch"),
            ];
            foreach (string candidate in candidates)
            {
                try
                {
                    Directory.CreateDirectory(candidate);
                    return candidate;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Try the next candidate; the last one throwing is what should fail the test.
                }
            }
            return candidates[^1];
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(FolderPath)) Directory.Delete(FolderPath, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A locked file is the test host's problem, not the assertion's.
            }
        }
    }
}
