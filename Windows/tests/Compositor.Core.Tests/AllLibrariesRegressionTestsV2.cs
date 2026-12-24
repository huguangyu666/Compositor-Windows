using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The whole-library integration regression for waves 14 through 17. One file stacks the thirteen
/// engines those waves landed — <see cref="ProjectTemplateFactory"/>, <see cref="ProceduralTextureLibrary"/>,
/// <see cref="SplitScreenLayoutLibrary"/>, <see cref="MotionPathArcLibrary"/>, <see cref="NeonStrokeLibrary"/>,
/// <see cref="LensOpticsPresetLibrary"/>, <see cref="WeatherAndEmbersLibrary"/>, <see cref="PaletteHarmonyLibrary"/>,
/// <see cref="KineticTitleWave2Library"/>, <see cref="SmartCaptionLayoutLibrary"/>,
/// <see cref="LayerChoreographyLibrary"/>, <see cref="TimelineEdlLibrary"/> and
/// <see cref="ColorHistogramAnalyzer"/> — on one project at a time and proves that
/// <see cref="ProjectValidator.Validate"/> still reports no error, that the composed stack composites a
/// real frame, that an edit list still exports and reads back, and that Undo and Redo walk the whole
/// stack back to the exact byte-identical project it started from.
/// <para>
/// Each of these libraries already has its own unit suite; what is measured here is only what a single
/// library cannot show: that the artifacts they leave behind (clips, tracks, adjustment layers, masks,
/// guides and sibling layers) compose without a single manifest rule breaking, and that every one of
/// the calls still publishes exactly one undo step on a document the other twelve have already edited.
/// </para>
/// </summary>
public sealed class AllLibrariesRegressionTestsV2
{
    private const int Fps = 30;
    private const int TimelineFrames = 240;

    // ---- template opening: factory + texture + split + motion path ----

    [Fact]
    public void TemplateOpeningComposesWithProceduralTextureSplitScreenAndMotionPath()
    {
        var document = EditorDocument.Create(320, 240);
        var template = ProjectTemplateFactory.RequireTemplate(ProjectTemplateFactory.YouTubeId);

        var opening = ProjectTemplateFactory.ApplyTemplateToDocument(document, template.Id, "WAVE 14 TO 17");
        Assert.NotNull(opening);

        var manifest = document.Snapshot.Manifest;
        Assert.Equal(template.Width, manifest.Width);
        Assert.Equal(template.Height, manifest.Height);
        var timeline = TimelineOf(document);
        Assert.Equal(template.FramesPerSecond, timeline.FramesPerSecond);
        Assert.Equal(template.DurationFrames, timeline.DurationFrames);
        Assert.Equal(template.Segments.Count, opening!.Segments.Count);
        Assert.All(opening.Segments, placement =>
            Assert.Equal(placement.InFrame, TrackOf(document, placement.LayerId).InFrame));

        // A procedural texture paints the plate the split is cut out of.
        var paper = ProceduralTextureLibrary.AddVintagePaperTexture(document, 0, template.DurationFrames,
            grainAmount: .22, seed: 11);
        Assert.NotNull(paper);
        Assert.Equal(new SizeD(template.Width, template.Height), paper!.Transform.Size);
        Assert.Equal((0, template.DurationFrames), (TrackOf(document, paper.Id).InFrame, TrackOf(document, paper.Id).OutFrame));

        // Two plates are imported, then the layout hands each one its panel.
        const double gutter = 24;
        var left = AddPlate(document, "Left Panel", 420, 260, 220, 72, 44, new PointD(template.Width * .30, template.Height * .50));
        var right = AddPlate(document, "Right Panel", 380, 260, 64, 132, 226, new PointD(template.Width * .70, template.Height * .50));
        string staged = ManifestOf(document);

        Assert.True(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, left, right, 60, 180,
            vertical: true, gutterPx: gutter));
        Assert.True(SplitScreenLayoutLibrary.ApplySplitDividerBars(document, 60, 180,
            vertical: true, thicknessPx: gutter, color: new ColorRgba(.96, .28, .36)));

        double startX = template.Width * .18, startY = template.Height * .28;
        double controlX = template.Width * .50, controlY = template.Height * .86;
        double endX = template.Width * .82, endY = template.Height * .62;
        Assert.True(MotionPathArcLibrary.ApplyQuadraticArc(document, left,
            startX, startY, controlX, controlY, endX, endY, startFrame: 100, endFrame: 170));

        // The acceptance bar: the stacked project is still a legal .comp manifest.
        ProjectValidator.Validate(document.Snapshot.Manifest);

        double panelWidth = (template.Width - gutter) / 2;
        var leftLayer = LayerOf(document, left);
        Assert.Equal(panelWidth, leftLayer.Transform.Size.Width, 6);
        Assert.Equal(template.Height, leftLayer.Transform.Size.Height, 6);
        Assert.Equal(template.Width - panelWidth, LayerOf(document, right).Transform.Origin.X, 6);
        Assert.Equal(template.Width, LayerOf(document, right).Transform.Origin.X + panelWidth, 6);

        // The split's entrance still opens the clip; the path owns every key from its first flight frame.
        var leftTrack = TrackOf(document, left);
        Assert.Equal(60, leftTrack.PositionX[0].Frame);
        Assert.Equal(100, leftTrack.PositionX[1].Frame);
        Assert.Equal(170, leftTrack.PositionX[^1].Frame);
        Assert.Equal(72, leftTrack.PositionX.Count);
        Assert.Equal(71, leftTrack.Rotation.Count);
        Assert.Equal((60, 180), (leftTrack.InFrame, leftTrack.OutFrame));

        Assert.Equal(startX, AnimationEvaluator.Sample(leftTrack.PositionX, 100, 0), 6);
        Assert.Equal(startY, AnimationEvaluator.Sample(leftTrack.PositionY, 100, 0), 6);
        Assert.Equal(endX, AnimationEvaluator.Sample(leftTrack.PositionX, 170, 0), 6);
        Assert.Equal(endY, AnimationEvaluator.Sample(leftTrack.PositionY, 170, 0), 6);
        double heading = Math.Atan2(endY - controlY, endX - controlX) * 180 / Math.PI;
        Assert.True(Math.Abs(AngleDelta(heading, leftTrack.Rotation[^1].Value)) < 1e-6,
            "The baked rotation does not match the arc's terminal tangent.");

        // The other panel kept its own entrance instead of inheriting the flight.
        var rightTrack = TrackOf(document, right);
        Assert.Equal(3, rightTrack.PositionX.Count);
        Assert.Empty(rightTrack.Rotation);

        // The composed stack draws a real frame at the template's own size.
        Assert.Equal(template.Width * template.Height * 4, Render(document, 130).Pixels.Length);

        // Each of the three library calls was exactly one undo step back to the staged project.
        Assert.True(document.Undo());
        Assert.True(document.Undo());
        Assert.True(document.Undo());
        Assert.Equal(staged, ManifestOf(document));
    }

    // ---- neon + lens + weather + palette, judged by the histogram ----

    [Fact]
    public void NeonLensWeatherAndPaletteRenderIntoAHistogram()
    {
        const int width = 480, height = 270;
        var document = CreateStage(width, height);
        var hero = AddCutout(document, "Hero", 132, 236, 92, 58, new PointD(width * .44, height * .50));

        int depth = document.HistoryStates.Count;

        var outline = NeonStrokeLibrary.ApplyStickerOutline(document, hero, strokeWidthPx: 12,
            color: new ColorRgba(.06, .32, .88));
        AssertOneStep(document, ref depth, outline is not null, nameof(NeonStrokeLibrary));
        // A finish is welded to its silhouette: the contour sits directly under the cutout it traces.
        Assert.Equal(LayerIndexOf(document, hero) - 1, LayerIndexOf(document, outline!.Id));

        AssertOneStep(document, ref depth,
            NeonStrokeLibrary.ApplyNeonOuterGlow(document, hero, radiusPx: 28,
                color: new ColorRgba(.36, .95, 1.0), intensity: .90) is not null,
            nameof(NeonStrokeLibrary));
        AssertOneStep(document, ref depth,
            NeonStrokeLibrary.ApplyComicDropShadow(document, hero, offsetX: 10, offsetY: 12,
                shadowColor: new ColorRgba(.03, .03, .06), opacity: .80) is not null,
            nameof(NeonStrokeLibrary));

        AssertOneStep(document, ref depth,
            LensOpticsPresetLibrary.ApplyFisheyeImpact(document, hero, k1: .16), nameof(LensOpticsPresetLibrary));
        AssertOneStep(document, ref depth,
            LensOpticsPresetLibrary.ApplyEdgeChromaticDispersion(document, hero, maxShiftPx: 5),
            nameof(LensOpticsPresetLibrary));
        AssertOneStep(document, ref depth,
            LensOpticsPresetLibrary.ApplyTiltShiftFocusBand(document, hero,
                focusYFrac: .50, bandHeightFrac: .30, blurRadius: 7),
            nameof(LensOpticsPresetLibrary));
        AssertOneStep(document, ref depth,
            LensOpticsPresetLibrary.ApplyAnamorphicVignette(document, 8, 96, strength: .55, softness: .40) is not null,
            nameof(LensOpticsPresetLibrary));

        // Weather lands on the composited plate, so the render has to change with it.
        byte[] beforeWeather = Render(document, 40).Pixels;
        AssertOneStep(document, ref depth,
            WeatherAndEmbersLibrary.ApplyWeather(document, WeatherParticlePreset.FireEmbers, 8, 96,
                intensity: .80, seed: 7) is not null,
            nameof(WeatherAndEmbersLibrary));
        byte[] afterWeather = Render(document, 40).Pixels;
        Assert.NotEqual(beforeWeather, afterWeather);

        // The palette is read off the graded cutout and the bar paints exactly those colors.
        var palette = PaletteHarmonyLibrary.ExtractLayerPalette(document, hero, colorCount: 5);
        Assert.NotNull(palette);
        Assert.NotEmpty(palette!.Swatches);
        Assert.Equal(1.0, palette.Swatches.Sum(swatch => swatch.Share), 6);
        Assert.All(palette.Swatches, swatch => Assert.Matches("^#[0-9A-F]{6}$", swatch.Hex));
        Assert.Matches("^#[0-9A-F]{6}$", palette.ComplementaryAccentHex);
        Assert.Matches("^#[0-9A-F]{6}$", palette.RecommendedTextColorHex);

        var bar = PaletteHarmonyLibrary.ApplyPaletteSwatchBar(document, hero, startFrame: 20, endFrame: 60);
        Assert.NotNull(bar);
        AssertOneStep(document, ref depth, bar is not null, nameof(PaletteHarmonyLibrary));
        Assert.Equal((20, 60), (bar!.StartFrame, bar.EndFrame));
        Assert.Equal(palette.Swatches.Select(swatch => swatch.Hex), bar.Palette.Swatches.Select(swatch => swatch.Hex));
        Assert.Equal((20, 60), (TrackOf(document, bar.LayerId).InFrame, TrackOf(document, bar.LayerId).OutFrame));

        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The analyzer judges the same frame the compositor draws, at the canvas's own resolution.
        var report = ColorHistogramAnalyzer.AnalyzeFrame(document, 40, maxAnalysisWidth: width);
        Assert.True(report.HasVisiblePixels);
        Assert.Equal(width, report.Width);
        Assert.Equal(height, report.Height);
        Assert.Equal(width * height, report.PixelCount);
        Assert.Equal(report.PixelCount, report.LumaBins.Sum());
        Assert.Equal(report.PixelCount, report.RedBins.Sum());
        Assert.Equal(report.PixelCount, report.GreenBins.Sum());
        Assert.Equal(report.PixelCount, report.BlueBins.Sum());
        Assert.NotEqual(ExposureVerdicts.Empty, report.ExposureVerdict);
        Assert.InRange(report.MeanLuma, 0, 1);
        Assert.InRange(report.MeanSaturation, 0, 1);
        Assert.InRange(report.DynamicRange, 0, 8);
        Assert.InRange(report.BlackPoint, 0, 255);
        Assert.InRange(report.WhitePoint, 0, 255);
        Assert.Equal(ColorHistogramAnalyzer.AnalyzeSurface(Render(document, 40)).LumaBins, report.LumaBins);

        // The automatic fix publishes exactly when the report asked for one, and always rolls back.
        string beforeFix = ManifestOf(document);
        int fixDepth = document.HistoryStates.Count;
        bool corrected = ColorHistogramAnalyzer.ApplyAutoExposureFix(document, 40);
        Assert.Equal(report.NeedsCorrection, corrected);
        Assert.Equal(fixDepth + (corrected ? 1 : 0), document.HistoryStates.Count);
        if (corrected) Assert.True(document.Undo());
        Assert.Equal(beforeFix, ManifestOf(document));
    }

    // ---- kinetic titles + captions + choreography + EDL, with the whole block reversed ----

    [Fact]
    public void KineticTitleCaptionsChoreographyAndEdlRoundTripAndUndoCompletely()
    {
        const int width = 640, height = 360;
        var document = EditorDocument.Create(width, height);
        string origin = ManifestOf(document);
        Guid originHistory = document.CurrentHistoryId;
        int originDepth = document.HistoryStates.Count;

        var background = document.Snapshot.Manifest.Layers[0];
        Assert.True(document.FillPixels(background.Id, 16, 18, 28));
        Assert.True(document.SetAnimationSettings(TimelineFrames, Fps, loop: true));
        var left = AddCutout(document, "Card Left", 120, 226, 84, 52, new PointD(width * .26, height * .44));
        var center = AddCutout(document, "Card Center", 130, 58, 148, 232, new PointD(width * .50, height * .52));
        var right = AddCutout(document, "Card Right", 110, 240, 196, 66, new PointD(width * .74, height * .44));
        Guid[] cards = [left, center, right];

        string staged = ManifestOf(document);
        Guid stagedHistory = document.CurrentHistoryId;
        int initialDepth = document.HistoryStates.Count;
        int depth = initialDepth;

        // Choreography runs first: the cards are placed, then the words measure them.
        AssertOneStep(document, ref depth,
            LayerChoreographyLibrary.StaggerEntrances(document, cards, startFrame: 6, stepFrames: 8,
                slideDurationFrames: 10, slideOffsetPx: 180),
            nameof(LayerChoreographyLibrary));
        AssertOneStep(document, ref depth,
            LayerChoreographyLibrary.ArrangeAnimatedGrid(document, cards, columns: 3, startFrame: 40,
                durationFrames: 14, paddingPx: 16),
            nameof(LayerChoreographyLibrary));
        AssertOneStep(document, ref depth,
            LayerChoreographyLibrary.MirrorHorizontalMotion(document, center),
            nameof(LayerChoreographyLibrary));

        // Kinetic titles wave 2: four looks, each authored as ordinary editable text layers.
        var glitch = KineticTitleWave2Library.ApplyGlitchJitterHeadline(document, "SHATTER THE FRAME",
            startFrame: 8, endFrame: 68, jitterPx: 9, seed: 5);
        AssertOneStep(document, ref depth, glitch is not null, nameof(KineticTitleWave2Library));
        Assert.Equal((8, 68), (glitch!.StartFrame, glitch.EndFrame));
        Assert.NotEmpty(glitch.LayerIds);
        Assert.All(glitch.LayerIds, id =>
            Assert.Equal((8, 68), (TrackOf(document, id).InFrame, TrackOf(document, id).OutFrame)));

        var typewriter = KineticTitleWave2Library.ApplyTypewriterTitle(document, "THE LAST REEL",
            startFrame: 4, endFrame: 54, yFrac: .26, showCursor: true);
        AssertOneStep(document, ref depth, typewriter is not null, nameof(KineticTitleWave2Library));
        Assert.Equal(KineticTitleWave2Library.TypewriterEffect, typewriter!.Effect);

        var scramble = KineticTitleWave2Library.ApplyScrambleDecodeTitle(document, "SYSTEM ONLINE",
            startFrame: 72, decodeFrames: 16, holdFrames: 24, seed: 9);
        AssertOneStep(document, ref depth, scramble is not null, nameof(KineticTitleWave2Library));
        Assert.Equal(KineticTitleWave2Library.ScrambleEffect, scramble!.Effect);

        var pop = KineticTitleWave2Library.ApplyWordByWordPop(document, "MAKE IT LOUD",
            startFrame: 8, framesPerWord: 7, accentColor: new ColorRgba(1.0, .62, .18));
        AssertOneStep(document, ref depth, pop is not null, nameof(KineticTitleWave2Library));
        Assert.Equal(KineticTitleWave2Library.WordPopEffect, pop!.Effect);

        // Smart captions: the safe area line, the callout beside the middle card, the ticker and karaoke.
        var subtitle = SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(document,
            "WE ARE STILL HERE", "STILL BREATHING", startFrame: 8, endFrame: 88, safeMarginFrac: .07);
        AssertOneStep(document, ref depth, subtitle is not null, nameof(SmartCaptionLayoutLibrary));
        Assert.Equal(SmartCaptionLayoutLibrary.CinematicSafeSubtitleEffect, subtitle!.Effect);
        Assert.InRange(subtitle.Bounds.Left, 0, width);
        Assert.InRange(subtitle.Bounds.Top, 0, height);
        Assert.InRange(subtitle.Bounds.Bottom, 0, height);

        var callout = SmartCaptionLayoutLibrary.ApplySubjectAvoidingCallout(document, center,
            "LOOK AT THIS", startFrame: 12, endFrame: 72, paddingPx: 20);
        AssertOneStep(document, ref depth, callout is not null, nameof(SmartCaptionLayoutLibrary));
        Assert.Equal(SmartCaptionLayoutLibrary.SubjectAvoidingCalloutEffect, callout!.Effect);
        Assert.NotNull(callout.Side);

        var ticker = SmartCaptionLayoutLibrary.ApplyTopTickerBanner(document, "BREAKING - THE WAVES LANDED",
            startFrame: 2, endFrame: 96, barHeightPx: 42, barColor: new ColorRgba(.05, .06, .11, .85));
        AssertOneStep(document, ref depth, ticker is not null, nameof(SmartCaptionLayoutLibrary));
        Assert.InRange(ticker!.Bounds.Top, 0, height);

        var karaoke = SmartCaptionLayoutLibrary.ApplyWordHighlightCaptions(document, ["HOLD", "THE", "LINE"],
            startFrame: 14, endFrame: 74, highlightColor: new ColorRgba(1.0, .68, .20));
        AssertOneStep(document, ref depth, karaoke is not null, nameof(SmartCaptionLayoutLibrary));
        Assert.Equal(SmartCaptionLayoutLibrary.WordHighlightEffect, karaoke!.Effect);

        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The edit list walks the timeline the choreography and the titles built.
        int fps = TimelineOf(document).FramesPerSecond;
        var shots = TimelineEdlLibrary.ExtractShots(document.Snapshot);
        Assert.NotEmpty(shots);
        Assert.Equal(1, shots[0].Number);
        Assert.Equal(0, shots[0].StartFrame);
        Assert.Equal(TimelineOf(document).DurationFrames, shots[^1].EndFrame);
        for (int index = 0; index + 1 < shots.Count; index++)
            Assert.Equal(shots[index].EndFrame, shots[index + 1].StartFrame);

        string edl = TimelineEdlLibrary.ExportCmx3600Edl(document.Snapshot, "ALL LIBRARIES V2");
        Assert.False(string.IsNullOrWhiteSpace(edl));
        Assert.StartsWith("TITLE:   ALL LIBRARIES V2\r\nFCM: NON-DROP FRAME\r\n\r\n", edl);
        Assert.Equal(shots, TimelineEdlLibrary.ParseCmx3600Edl(edl, fps));
        string csv = TimelineEdlLibrary.ExportCutSheetCsv(document.Snapshot);
        Assert.StartsWith(TimelineEdlLibrary.CutSheetCsvHeader + "\r\n", csv);
        Assert.Equal(shots, TimelineEdlLibrary.ParseCutSheetCsv(csv));

        string final = ManifestOf(document);
        Guid finalHistory = document.CurrentHistoryId;

        // Undo walks the block back, one step per call, to the byte-identical staged project.
        int rewound = 0;
        while (document.CurrentHistoryId != stagedHistory)
        {
            Assert.True(document.Undo());
            rewound++;
        }
        Assert.Equal(depth - initialDepth, rewound);
        Assert.Equal(staged, ManifestOf(document));
        Assert.Equal(stagedHistory, document.CurrentHistoryId);
        Assert.True(document.CanRedo);

        // Redo rebuilds the same timeline and the same edit list.
        int replayed = 0;
        while (document.CurrentHistoryId != finalHistory)
        {
            Assert.True(document.Redo());
            replayed++;
        }
        Assert.Equal(rewound, replayed);
        Assert.Equal(final, ManifestOf(document));
        Assert.Equal(shots, TimelineEdlLibrary.ExtractShots(document.Snapshot));

        // And the whole document, staging included, goes back to the project it was created as.
        int total = 0;
        while (document.CanUndo)
        {
            Assert.True(document.Undo());
            total++;
        }
        Assert.Equal(origin, ManifestOf(document));
        Assert.Equal(originHistory, document.CurrentHistoryId);
        Assert.False(document.CanUndo);

        // No history state is left unreachable: the only past is the baseline, every step is ahead.
        Assert.True(document.CanRedo);
        var past = document.HistoryStates.Where(state => !state.IsFuture).ToArray();
        var only = Assert.Single(past);
        Assert.True(only.IsCurrent);
        Assert.True(only.IsBaseline);

        // The staging steps were rewound too, so the block and its setup both came back.
        Assert.Equal(rewound + (initialDepth - originDepth), total);
        Assert.True(initialDepth > originDepth);
    }

    // ---- the full roster on one templated project ----

    [Fact]
    public void TheWholeRosterComposesOnOneTemplateProjectAndReversesExactly()
    {
        var created = ProjectTemplateFactory.CreateDocumentFromTemplate(ProjectTemplateFactory.SquarePromoId,
            "WAVE 14 TO 17");
        var document = created.Document;
        var template = created.Result.Template;

        ProjectValidator.Validate(document.Snapshot.Manifest);
        string origin = ManifestOf(document);
        Guid originHistory = document.CurrentHistoryId;
        int originDepth = document.HistoryStates.Count;

        // Four plates for the quadrant wall and the cutout hero, staged before the roster is counted.
        int cell = template.Width / 4;
        var quadrants = new List<Guid>();
        for (int index = 0; index < 4; index++)
        {
            var center = new PointD(cell * (index % 2 == 0 ? 1.0 : 2.4) + cell * .35, cell * (index < 2 ? 1.0 : 2.4) + cell * .35);
            quadrants.Add(AddPlate(document, $"Quadrant {index + 1}", cell * 2, cell * 2,
                (byte)(60 + index * 40), (byte)(190 - index * 40), (byte)(120 + index * 20), center));
        }
        var hero = AddCutout(document, "Hero", cell * 2, 240, 96, 60,
            new PointD(template.Width * .58, template.Height * .42));
        int initialDepth = document.HistoryStates.Count;
        int depth = initialDepth;

        // Procedural textures: a blueprint plate behind everything.
        AssertOneStep(document, ref depth,
            ProceduralTextureLibrary.AddBlueprintGridTexture(document, 0, template.DurationFrames,
                majorGridPx: 60, minorSubdivisions: 4, opacity: .40) is not null,
            nameof(ProceduralTextureLibrary));

        // The quadrant wall itself.
        AssertOneStep(document, ref depth,
            SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, quadrants, 20, 160, gutterPx: 12),
            nameof(SplitScreenLayoutLibrary));

        // The hero's neon finishes and the lens passes over its own pixels.
        AssertOneStep(document, ref depth,
            NeonStrokeLibrary.ApplyStickerOutline(document, hero, strokeWidthPx: 10) is not null,
            nameof(NeonStrokeLibrary));
        AssertOneStep(document, ref depth,
            NeonStrokeLibrary.ApplyNeonOuterGlow(document, hero, radiusPx: 24) is not null,
            nameof(NeonStrokeLibrary));
        AssertOneStep(document, ref depth,
            LensOpticsPresetLibrary.ApplyFisheyeImpact(document, hero, k1: .12), nameof(LensOpticsPresetLibrary));
        AssertOneStep(document, ref depth,
            LensOpticsPresetLibrary.ApplyEdgeChromaticDispersion(document, hero, maxShiftPx: 4),
            nameof(LensOpticsPresetLibrary));
        AssertOneStep(document, ref depth,
            LensOpticsPresetLibrary.ApplyAnamorphicVignette(document, 0, template.DurationFrames) is not null,
            nameof(LensOpticsPresetLibrary));

        // Weather, the palette bar and the choreography the other calls authored over.
        AssertOneStep(document, ref depth,
            WeatherAndEmbersLibrary.ApplyWeather(document, WeatherParticlePreset.SakuraPetals, 0, 300,
                intensity: .70, seed: 13) is not null,
            nameof(WeatherAndEmbersLibrary));
        AssertOneStep(document, ref depth,
            PaletteHarmonyLibrary.ApplyPaletteSwatchBar(document, hero, 200, 320) is not null,
            nameof(PaletteHarmonyLibrary));
        AssertOneStep(document, ref depth,
            LayerChoreographyLibrary.StaggerEntrances(document, quadrants, startFrame: 0, stepFrames: 4,
                slideDurationFrames: 8, slideOffsetPx: 140),
            nameof(LayerChoreographyLibrary));

        // A motion path across the second quadrant, and the picture-in-picture inset over the wall.
        AssertOneStep(document, ref depth,
            MotionPathArcLibrary.ApplyEllipticalOrbit(document, quadrants[1], template.Width * .5, template.Height * .5,
                template.Width * .28, template.Height * .22, 180, 300),
            nameof(MotionPathArcLibrary));
        AssertOneStep(document, ref depth,
            SplitScreenLayoutLibrary.ApplyPictureInPicture(document, hero, 170, 300,
                corner: "bottom-right", widthFrac: .24, marginPx: 32),
            nameof(SplitScreenLayoutLibrary));

        // The title and caption wave: kinetic words plus a cinematic subtitle inside the safe area.
        AssertOneStep(document, ref depth,
            KineticTitleWave2Library.ApplyWordByWordPop(document, "WAVE SEVENTEEN", startFrame: 40,
                framesPerWord: 8) is not null,
            nameof(KineticTitleWave2Library));
        AssertOneStep(document, ref depth,
            SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(document, "ONE PROJECT",
                "THIRTEEN LIBRARIES", startFrame: 60, endFrame: 240, safeMarginFrac: .06) is not null,
            nameof(SmartCaptionLayoutLibrary));

        // The acceptance bar for the roster: the whole stack is a legal manifest and it draws.
        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.Equal(template.Width * template.Height * 4, Render(document, 120).Pixels.Length);

        // Delivery: the edit list still reads the timeline the roster built.
        var shots = TimelineEdlLibrary.ExtractShots(document.Snapshot);
        Assert.NotEmpty(shots);
        Assert.False(string.IsNullOrWhiteSpace(TimelineEdlLibrary.ExportCmx3600Edl(document.Snapshot, "WAVE 14 TO 17")));
        Assert.False(string.IsNullOrWhiteSpace(TimelineEdlLibrary.ExportCutSheetCsv(document.Snapshot)));

        // Analysis: the graded, weathered frame still measures as a photograph.
        var report = ColorHistogramAnalyzer.AnalyzeFrame(document, 120);
        Assert.True(report.HasVisiblePixels);
        Assert.Equal(report.Width * report.Height, report.PixelCount);
        Assert.NotEqual(ExposureVerdicts.Empty, report.ExposureVerdict);

        string final = ManifestOf(document);
        Guid finalHistory = document.CurrentHistoryId;

        // One undo per call takes the roster apart again, exactly.
        int applied = depth - initialDepth;
        int staged = initialDepth - originDepth;
        int rewound = 0;
        while (document.CurrentHistoryId != originHistory)
        {
            Assert.True(document.Undo());
            rewound++;
        }
        Assert.Equal(applied + staged, rewound);
        Assert.Equal(origin, ManifestOf(document));

        int replayed = 0;
        while (document.CurrentHistoryId != finalHistory)
        {
            Assert.True(document.Redo());
            replayed++;
        }
        Assert.Equal(rewound, replayed);
        Assert.Equal(final, ManifestOf(document));
        Assert.Equal(depth, document.HistoryStates.Count);
        Assert.Equal(shots, TimelineEdlLibrary.ExtractShots(document.Snapshot));
    }

    // ---- the full roster through the real .comp package ----

    [Fact]
    public async Task TheWholeRosterSurvivesACompSaveAndReopen()
    {
        var created = ProjectTemplateFactory.CreateDocumentFromTemplate(ProjectTemplateFactory.SquarePromoId,
            "PERSISTED");
        var document = created.Document;
        var template = created.Result.Template;

        Assert.NotNull(ProceduralTextureLibrary.AddComicHalftoneTexture(document, 0, template.DurationFrames,
            cellSizePx: 10, dotRadiusRatio: .40, opacity: .50));
        int cell = template.Width / 4;
        var quadrants = new List<Guid>();
        for (int index = 0; index < 4; index++)
        {
            var center = new PointD(cell * (index % 2 == 0 ? 1.0 : 2.4) + cell * .35, cell * (index < 2 ? 1.0 : 2.4) + cell * .35);
            quadrants.Add(AddPlate(document, $"Panel {index + 1}", cell * 2, cell * 2,
                (byte)(40 + index * 30), (byte)(120 + index * 30), (byte)(220 - index * 30), center));
        }
        var hero = AddCutout(document, "Hero", cell * 2, 232, 94, 56, new PointD(template.Width * .42, template.Height * .58));

        Assert.True(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, quadrants, 0, 150, gutterPx: 10));
        Assert.True(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, hero, 30, 140,
            corner: "top-left", widthFrac: .26, marginPx: 28));
        Assert.True(MotionPathArcLibrary.ApplyFigureEightPath(document, quadrants[2],
            template.Width * .5, template.Height * .5, template.Width * .3, template.Height * .2, 160, 280,
            loops: 1.0));
        Assert.NotNull(NeonStrokeLibrary.ApplyStickerOutline(document, hero, strokeWidthPx: 10));
        Assert.NotNull(NeonStrokeLibrary.ApplyNeonOuterGlow(document, hero, radiusPx: 22));
        Assert.True(LensOpticsPresetLibrary.ApplyFisheyeImpact(document, hero, k1: .10));
        Assert.True(LensOpticsPresetLibrary.ApplyTiltShiftFocusBand(document, hero));
        Assert.NotNull(LensOpticsPresetLibrary.ApplyAnamorphicVignette(document, 0, template.DurationFrames));
        Assert.NotNull(WeatherAndEmbersLibrary.ApplyWeather(document, WeatherParticlePreset.ElectricSparks,
            0, 280, intensity: .75, seed: 31));
        Assert.NotNull(PaletteHarmonyLibrary.ApplyPaletteSwatchBar(document, hero, 40, 120));
        Assert.True(LayerChoreographyLibrary.StaggerEntrances(document, quadrants, startFrame: 0,
            stepFrames: 5, slideDurationFrames: 9, slideOffsetPx: 150));
        Assert.NotNull(KineticTitleWave2Library.ApplyGlitchJitterHeadline(document, "SAVE AND LOAD", 20, 110));
        Assert.NotNull(SmartCaptionLayoutLibrary.ApplyWordHighlightCaptions(document, ["SAVED", "AND", "LOADED"],
            24, 96));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        string expected = ManifestOf(document);
        byte[] reference = Render(document, 90).Pixels;

        // The test host's temp directory is not always writable, while the build output folder is.
        string root = Path.Combine(AppContext.BaseDirectory, "all-libraries-v2-" + Guid.NewGuid().ToString("N"));
        try
        {
            string project = Path.Combine(root, "WaveFourteenSeventeen.comp");
            await ProjectStore.SaveAsync(document.CaptureSave().Snapshot, project);
            var reopened = await ProjectStore.LoadAsync(project);

            ProjectValidator.Validate(reopened.Manifest);
            Assert.Equal(expected, ManifestJson.Serialize(reopened.Manifest));
            Assert.Equal(document.Snapshot.Images.Count, reopened.Images.Count);
            foreach (var pair in document.Snapshot.Images)
            {
                Assert.True(reopened.Images.TryGetValue(pair.Key, out var image),
                    "A saved raster is missing after the .comp was reopened.");
                Assert.Equal(pair.Value.Pixels, image!.Pixels);
            }
            Assert.Equal(document.Snapshot.Masks.Count, reopened.Masks.Count);
            Assert.Equal(template.Width, reopened.Manifest.Width);
            Assert.Equal(template.Height, reopened.Manifest.Height);
            Assert.Equal(template.DurationFrames, reopened.Manifest.Timeline!.DurationFrames);

            // The reopened package renders the same frame, frame for frame.
            Assert.Equal(reference, new CanvasCompositor(AnimationEvaluator.Evaluate(reopened, 90)).Render().Pixels);
            Assert.Equal(TimelineEdlLibrary.ExtractShots(document.Snapshot),
                TimelineEdlLibrary.ExtractShots(reopened));
            Assert.True(ColorHistogramAnalyzer.AnalyzeSnapshot(reopened, 90).HasVisiblePixels);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // ---- refusals leave the document and its history untouched ----

    [Fact]
    public void EveryLibraryRefusesInvalidRequestsWithoutTouchingTheProject()
    {
        var document = CreateStage(320, 180);
        var hero = AddCutout(document, "Hero", 90, 232, 92, 58, new PointD(160, 96));
        var text = document.AddTextLayer(new LayerTextStyle
        {
            Content = "TEXT",
            FontName = "Segoe UI",
            FontSize = 24,
            Red = 1, Green = 1, Blue = 1,
            Alignment = TextAlignment.Center,
        }, new PointD(20, 20));
        Assert.NotNull(text);

        // A folder owns no pixels: it is the one target every pixel and silhouette engine must refuse.
        var folder = document.GroupLayers(hero);
        Assert.NotNull(folder);

        string before = ManifestOf(document);
        Guid history = document.CurrentHistoryId;
        int depth = document.HistoryStates.Count;
        bool canRedo = document.CanRedo;

        // Neon: an empty target, a folder, and radii past the published limits.
        Assert.Null(NeonStrokeLibrary.ApplyStickerOutline(document, Guid.Empty));
        Assert.Null(NeonStrokeLibrary.ApplyStickerOutline(document, folder!.Id));
        Assert.Null(NeonStrokeLibrary.ApplyNeonOuterGlow(document, hero, radiusPx: NeonStrokeLibrary.MinGlowRadiusPx - 1));
        Assert.Null(NeonStrokeLibrary.ApplyNeonOuterGlow(document, hero, intensity: double.NaN));
        Assert.Null(NeonStrokeLibrary.ApplyComicDropShadow(document, hero, offsetX: NeonStrokeLibrary.MaxShadowOffsetPx + 1));

        // Lens optics: a non-raster target and a window that ends before it starts.
        Assert.False(LensOpticsPresetLibrary.ApplyFisheyeImpact(document, text.Id));
        Assert.False(LensOpticsPresetLibrary.ApplyFisheyeImpact(document, folder.Id));
        Assert.False(LensOpticsPresetLibrary.ApplyEdgeChromaticDispersion(document, Guid.Empty));
        Assert.False(LensOpticsPresetLibrary.ApplyTiltShiftFocusBand(document, Guid.Empty));
        Assert.Null(LensOpticsPresetLibrary.ApplyAnamorphicVignette(document, 60, 20));

        // Split screen and motion paths: repeated ids, a short wall and impossible geometry.
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, hero, hero, 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, hero, Guid.Empty, 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, [hero], 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, hero, 0, 40, corner: "middle"));
        Assert.False(MotionPathArcLibrary.ApplyQuadraticArc(document, hero,
            double.NaN, 0, 10, 10, 20, 20, 0, 20));
        Assert.False(MotionPathArcLibrary.ApplyEllipticalOrbit(document, hero, 90, 90, 0, 10, 0, 20));
        Assert.False(MotionPathArcLibrary.ApplyFigureEightPath(document, hero, 90, 90, 40, 40, 20, 20));

        // Weather, palette and the title/caption engines.
        Assert.Null(WeatherAndEmbersLibrary.ApplyWeather(document, (WeatherParticlePreset)99, 0, 40));
        Assert.Null(WeatherAndEmbersLibrary.ApplyWeather(document, WeatherParticlePreset.RainStorm, 10, 10));
        Assert.Null(PaletteHarmonyLibrary.ApplyPaletteSwatchBar(document, Guid.Empty, 0, 40));
        Assert.Null(PaletteHarmonyLibrary.ApplyPaletteSwatchBar(document, folder.Id, 0, 40));
        Assert.Null(PaletteHarmonyLibrary.ExtractLayerPalette(document, folder.Id));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PaletteHarmonyLibrary.ExtractPalette(new Surface(4, 4), colorCount: 0));
        Assert.Null(KineticTitleWave2Library.ApplyTypewriterTitle(document, "   ", 0, 40));
        Assert.Null(KineticTitleWave2Library.ApplyGlitchJitterHeadline(document, "", 0, 40));
        Assert.Null(KineticTitleWave2Library.ApplyWordByWordPop(document, "TOO MANY WORDS FOR ZERO FRAMES", 0, 0));
        Assert.Null(SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(document, "", null, 0, 40));
        Assert.Null(SmartCaptionLayoutLibrary.ApplyTopTickerBanner(document, "", 0, 40));
        Assert.Null(SmartCaptionLayoutLibrary.ApplyWordHighlightCaptions(document, [], 0, 40));

        // Choreography, the template factory and the analyzer.
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [hero, hero], 0));
        Assert.False(LayerChoreographyLibrary.ArrangeAnimatedGrid(document, [hero], columns: 2, startFrame: 0));
        Assert.False(LayerChoreographyLibrary.SequenceBackToBack(document, [hero], 0, framesPerLayer: 0));
        Assert.False(LayerChoreographyLibrary.MirrorHorizontalMotion(document, Guid.Empty));
        Assert.Throws<ArgumentException>(() =>
            ProjectTemplateFactory.ApplyTemplateToDocument(document, "not-a-template"));
        Assert.Throws<ArgumentException>(() => ProjectTemplateFactory.RequireTemplate("not-a-template"));
        Assert.Null(ProjectTemplateFactory.FindTemplate("not-a-template"));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ColorHistogramAnalyzer.AnalyzeFrame(document, ProjectTimeline.MaxFrames));

        // Nothing above was allowed to publish a step, a byte or a history id.
        Assert.Equal(before, ManifestOf(document));
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(depth, document.HistoryStates.Count);
        Assert.Equal(canRedo, document.CanRedo);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- a portrait canvas holds the stack and reproduces it exactly ----

    [Fact]
    public void TheStackHoldsOnAPortraitCanvasAndReproducesItselfExactly()
    {
        string firstEdl = BuildPortraitStack(out var first);
        string secondEdl = BuildPortraitStack(out var second);

        ProjectValidator.Validate(first.Snapshot.Manifest);
        ProjectValidator.Validate(second.Snapshot.Manifest);
        Assert.Equal(270, first.Snapshot.Manifest.Width);
        Assert.Equal(480, first.Snapshot.Manifest.Height);

        // The vertical plate keeps its own proportions: the split stacks, the inset stays inside the frame.
        Assert.Equal(first.Snapshot.Manifest.Layers.Count, second.Snapshot.Manifest.Layers.Count);
        var inset = first.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Inset");
        Assert.InRange(inset.Transform.Origin.X, 0, first.Snapshot.Manifest.Width - inset.Transform.Size.Width);
        Assert.InRange(inset.Transform.Origin.Y, 0, first.Snapshot.Manifest.Height - inset.Transform.Size.Height);
        Assert.InRange(inset.Transform.Size.Width, first.Snapshot.Manifest.Width * .20, first.Snapshot.Manifest.Width * .40);

        // The cinematic subtitle sits as a lower third, inside the frame it was asked to respect.
        var caption = Assert.Single(first.Snapshot.Manifest.Layers,
            layer => layer.Text?.Content == "VERTICAL EDITION");
        double captionBottom = caption.Transform.Origin.Y + caption.Transform.Size.Height;
        Assert.InRange(captionBottom, first.Snapshot.Manifest.Height * .5, first.Snapshot.Manifest.Height);
        Assert.InRange(caption.Transform.Origin.X, 0,
            first.Snapshot.Manifest.Width - caption.Transform.Size.Width);

        // Delivery and analysis agree across two independent builds of the same stack.
        Assert.False(string.IsNullOrWhiteSpace(firstEdl));
        Assert.Equal(firstEdl, secondEdl);
        var firstReport = ColorHistogramAnalyzer.AnalyzeFrame(first, 60, maxAnalysisWidth: 270);
        var secondReport = ColorHistogramAnalyzer.AnalyzeFrame(second, 60, maxAnalysisWidth: 270);
        Assert.True(firstReport.HasVisiblePixels);
        Assert.Equal(firstReport.LumaBins, secondReport.LumaBins);
        Assert.Equal(firstReport.PixelCount, firstReport.Width * firstReport.Height);

        // Every seeded look reproduces its own pixels: the whole composite is byte-identical.
        Assert.Equal(Render(first, 60).Pixels, Render(second, 60).Pixels);
        Assert.Equal(Render(first, 5).Pixels, Render(second, 5).Pixels);
    }

    // ---- fixtures ----

    /// <summary>
    /// The portrait build shared by the two determinism runs: every library in the roster except the
    /// template factory, authored on a 270 by 480 stage so the vertical branches of the split, the
    /// inset, the captions and the choreography all have to hold at once.
    /// </summary>
    private static string BuildPortraitStack(out EditorDocument document)
    {
        const int width = 270, height = 480;
        document = CreateStage(width, height);

        var top = AddCutout(document, "Top Panel", 120, 220, 92, 50, new PointD(width * .50, height * .24));
        var bottom = AddCutout(document, "Bottom Panel", 118, 44, 122, 226, new PointD(width * .50, height * .70));
        var inset = AddCutout(document, "Inset", 92, 238, 190, 72, new PointD(width * .50, height * .50));

        int depth = document.HistoryStates.Count;
        AssertOneStep(document, ref depth,
            SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, top, bottom, 0, 90,
                vertical: false, gutterPx: 8),
            nameof(SplitScreenLayoutLibrary));
        AssertOneStep(document, ref depth,
            SplitScreenLayoutLibrary.ApplyPictureInPicture(document, inset, 20, 110,
                corner: "top-right", widthFrac: .30, marginPx: 16),
            nameof(SplitScreenLayoutLibrary));
        AssertOneStep(document, ref depth,
            MotionPathArcLibrary.ApplyFigureEightPath(document, top, width * .50, height * .24,
                width * .70, height * .16, 10, 80),
            nameof(MotionPathArcLibrary));
        AssertOneStep(document, ref depth,
            NeonStrokeLibrary.ApplyNeonOuterGlow(document, inset, radiusPx: 20,
                color: new ColorRgba(.36, .95, 1.0), intensity: .85) is not null,
            nameof(NeonStrokeLibrary));
        AssertOneStep(document, ref depth,
            LensOpticsPresetLibrary.ApplyFisheyeImpact(document, inset, k1: .14), nameof(LensOpticsPresetLibrary));
        AssertOneStep(document, ref depth,
            WeatherAndEmbersLibrary.ApplyWeather(document, WeatherParticlePreset.SnowfallDrift, 0, 100,
                intensity: .65, seed: 23) is not null,
            nameof(WeatherAndEmbersLibrary));
        AssertOneStep(document, ref depth,
            ProceduralTextureLibrary.AddBrushedMetalTexture(document, 0, TimelineFrames,
                streakIntensity: .30, seed: 19, opacity: .35) is not null,
            nameof(ProceduralTextureLibrary));
        AssertOneStep(document, ref depth,
            PaletteHarmonyLibrary.ApplyPaletteSwatchBar(document, inset, 30, 90) is not null,
            nameof(PaletteHarmonyLibrary));
        AssertOneStep(document, ref depth,
            LayerChoreographyLibrary.ArrangeAnimatedGrid(document, [top, bottom], columns: 2,
                startFrame: 30, durationFrames: 12, paddingPx: 12),
            nameof(LayerChoreographyLibrary));
        AssertOneStep(document, ref depth,
            LayerChoreographyLibrary.MirrorHorizontalMotion(document, bottom),
            nameof(LayerChoreographyLibrary));
        AssertOneStep(document, ref depth,
            KineticTitleWave2Library.ApplyScrambleDecodeTitle(document, "PORTRAIT RUN",
                startFrame: 6, decodeFrames: 14, holdFrames: 20, seed: 3) is not null,
            nameof(KineticTitleWave2Library));
        AssertOneStep(document, ref depth,
            SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(document, "VERTICAL EDITION",
                "ALL LIBRARIES", startFrame: 8, endFrame: 96, safeMarginFrac: .08) is not null,
            nameof(SmartCaptionLayoutLibrary));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        return TimelineEdlLibrary.ExportCmx3600Edl(document.Snapshot, "PORTRAIT RUN");
    }

    /// <summary>
    /// A live document with a dark slate plate and a 240-frame 30 fps timeline, so every library that
    /// needs a window has one and the render has something to grade.
    /// </summary>
    private static EditorDocument CreateStage(int width, int height)
    {
        var document = EditorDocument.Create(width, height);
        var background = document.Snapshot.Manifest.Layers[0];
        Assert.True(document.FillPixels(background.Id, 18, 20, 30));
        Assert.True(document.SetAnimationSettings(TimelineFrames, Fps, loop: true));
        return document;
    }

    /// <summary>An opaque graded plate, the picture the layouts cut and the lenses bend.</summary>
    private static Guid AddPlate(EditorDocument document, string name, int width, int height,
        byte red, byte green, byte blue, PointD center)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            double down = height > 1 ? y / (double)(height - 1) : 0;
            for (int x = 0; x < width; x++)
            {
                double across = width > 1 ? x / (double)(width - 1) : 0;
                double shade = .55 + .45 * (1 - Math.Abs(across - .5) * 2 * down);
                int index = y * surface.Stride + x * 4;
                surface.Pixels[index] = (byte)Math.Clamp(Math.Round(red * shade), 0, 255);
                surface.Pixels[index + 1] = (byte)Math.Clamp(Math.Round(green * shade), 0, 255);
                surface.Pixels[index + 2] = (byte)Math.Clamp(Math.Round(blue * shade), 0, 255);
                surface.Pixels[index + 3] = 255;
            }
        }
        var layer = document.ImportImage(surface, name);
        layer.Transform = new LayerTransform
        {
            Origin = new PointD(center.X - width / 2.0, center.Y - height / 2.0),
            Size = new SizeD(width, height),
        };
        return layer.Id;
    }

    /// <summary>A premultiplied five-point cutout with a broad alpha silhouette and transparent corners.</summary>
    private static Guid AddCutout(EditorDocument document, string name, int size,
        byte red, byte green, byte blue, PointD center)
    {
        var surface = new Surface(size, size);
        double middle = (size - 1) / 2.0, radius = Math.Max(.5, size * .5);
        for (int y = 0; y < size; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < size; x++)
            {
                double dx = x - middle, dy = y - middle;
                double distance = Math.Sqrt(dx * dx + dy * dy) / radius;
                double edge = .62 + .30 * Math.Cos(5 * Math.Atan2(dy, dx));
                if (distance > edge) continue;
                double shade = .55 + .45 * (1 - Math.Min(1, distance / Math.Max(edge, .0001)));
                int index = row + x * 4;
                surface.Pixels[index] = (byte)Math.Clamp(Math.Round(red * shade), 0, 255);
                surface.Pixels[index + 1] = (byte)Math.Clamp(Math.Round(green * shade), 0, 255);
                surface.Pixels[index + 2] = (byte)Math.Clamp(Math.Round(blue * shade), 0, 255);
                surface.Pixels[index + 3] = 255;
            }
        }
        var layer = document.ImportImage(surface, name);
        layer.Transform = new LayerTransform
        {
            Origin = new PointD(center.X - size / 2.0, center.Y - size / 2.0),
            Size = new SizeD(size, size),
        };
        return layer.Id;
    }

    /// <summary>
    /// Runs one library call and proves it published exactly one undo step: the history grew by one and
    /// the new step carries an operation name.
    /// </summary>
    private static void AssertOneStep(EditorDocument document, ref int depth, bool applied, string library)
    {
        Assert.True(applied, $"{library} refused a legal request on a document the other libraries had edited.");
        Assert.Equal(depth + 1, document.HistoryStates.Count);
        Assert.False(string.IsNullOrWhiteSpace(document.HistoryStates[^1].Operation),
            $"{library} published an undo step with no operation name.");
        depth++;
    }

    private static string ManifestOf(EditorDocument document) => ManifestJson.Serialize(document.Snapshot.Manifest);

    private static ProjectTimeline TimelineOf(EditorDocument document) =>
        document.Snapshot.Manifest.Timeline
        ?? throw new InvalidOperationException("The document should carry a timeline by now.");

    private static LayerAnimationTrack TrackOf(EditorDocument document, Guid layerId) =>
        TimelineOf(document).Tracks.Single(track => track.LayerId == layerId);

    private static ProjectLayerRecord LayerOf(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Layers.Single(layer => layer.Id == layerId);

    private static int LayerIndexOf(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Layers.FindIndex(layer => layer.Id == layerId);

    private static Surface Render(EditorDocument document, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(document.Snapshot, frame)).Render();

    /// <summary>The signed degrees between two headings, wrapped into -180 through 180.</summary>
    private static double AngleDelta(double expected, double actual)
    {
        double delta = (actual - expected) % 360;
        return delta > 180 ? delta - 360 : delta < -180 ? delta + 360 : delta;
    }
}
