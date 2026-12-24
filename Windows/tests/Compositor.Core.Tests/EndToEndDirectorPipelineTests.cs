using System.Text;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Ticket AD: the whole new shelf in one pass, driven the way an AI director would drive it. A
/// storyboard is assembled from a shot list, a synthesized SFX track is analyzed for beats and its
/// punches are keyed onto a shot, a speed ramp re-times a move, glitch transitions and camera shake
/// hit the cuts, manga overlays, a film LUT and optical flares finish the look, a bilingual SRT is
/// typeset, motion graphics and motion shapes are dropped in, the project is audited and repaired,
/// saved to a <c>.comp</c> and loaded back byte for byte, key frames are rendered through the
/// shutter-blur path, and a storyboard contact sheet is exported and decoded again.
/// <para>
/// The two companion tests close the loop: every library publishes exactly one undo step that
/// restores the document from scratch, and a multi-shot timeline never lets the motion-blur shutter
/// window drag one shot into its neighbor.
/// </para>
/// </summary>
public sealed class EndToEndDirectorPipelineTests
{
    /// <summary>Frame rate every pipeline stage is driven at.</summary>
    private const int Fps = 30;

    /// <summary>Canvas the pipeline builds on: the reference MV frame, small enough to render often.</summary>
    private const int Width = 320;

    /// <summary>Canvas height that goes with <see cref="Width"/>.</summary>
    private const int Height = 180;

    /// <summary>
    /// A bilingual SubRip file: three cues with a Chinese translation line under each English line,
    /// which is the shape <see cref="KineticLyricsLibrary.ParseSrt"/> splits into primary and
    /// secondary text.
    /// </summary>
    private const string BilingualSrt = """
        1
        00:00:00,400 --> 00:00:01,000
        Lights come up
        灯光亮起

        2
        00:00:01,200 --> 00:00:01,800
        The city breathes
        城市呼吸

        3
        00:00:02,000 --> 00:00:02,300
        Cut to black
        归于黑暗
        """;

    // ------------------------------------------------------------------ the full director pipeline

    /// <summary>
    /// Builds one multi-shot MV from nothing, finishes it with every new creative library, audits it,
    /// round-trips it through a <c>.comp</c> package, and proves the rendered frames and the exported
    /// contact sheet survive all of that.
    /// </summary>
    [Fact]
    public async Task FullMvDirectorPipeline_BuildsValidatesSavesLoadsAndRendersCleanly()
    {
        using var scratch = new ScratchFolder();
        var doc = EditorDocument.Create(Width, Height);

        // --- 1. Storyboard assembly: four shots end to end on a 150 BPM grid. -------------------
        var assembly = TimelineStoryboardAssembler.Assemble(doc, new StoryboardSpec
        {
            Width = Width,
            Height = Height,
            Fps = Fps,
            AddFilmGrain = true,
            BeatsPerMinute = 150,
            BeatOffsetFrames = 6,
            Shots =
            [
                Shot("Opening", "#101820", 12, motion: "zoom_in"),
                Shot("Push", "#203040", 40, motion: "whip_left", transition: "flash", beatSync: true),
                Shot("Impact", "#304050", 12, transition: "chromatic_split", overlay: "sunburst"),
                Shot("Outro", "#405060", 8, motion: "dolly_rise", transition: "sweep_wipe", overlay: "slanted_bars"),
            ],
        });
        Assert.NotNull(assembly);
        Assert.Equal(72, assembly!.TotalFrames);
        Assert.Equal(4, assembly.Shots.Count);
        Assert.Equal(new[] { (0, 12), (12, 52), (52, 64), (64, 72) },
            assembly.Shots.Select(range => (range.InFrame, range.OutFrame)).ToArray());
        int firstCut = assembly.Shots[1].InFrame;
        int secondCut = assembly.Shots[2].InFrame;
        Guid movingShot = assembly.Shots[0].PlateLayerId;
        Guid pushedShot = assembly.Shots[1].PlateLayerId;
        Guid rampedShot = assembly.Shots[3].PlateLayerId;

        // --- 2. SFX synthesis: five kick hits on the same 150 BPM grid. -------------------------
        string wav = scratch.File("mv-sfx.wav");
        var summary = SfxSynthLibrary.SynthesizeTimelineSfxTrack(wav, 2.4,
        [
            new SfxEvent(0.20, SfxKind.SubBassDrop, 0.38, 0.70, 11),
            new SfxEvent(0.60, SfxKind.SubBassDrop, 0.38, 0.70, 12),
            new SfxEvent(1.00, SfxKind.SubBassDrop, 0.38, 1.00, 13),
            new SfxEvent(1.40, SfxKind.SubBassDrop, 0.38, 0.70, 14),
            new SfxEvent(1.80, SfxKind.SubBassDrop, 0.38, 0.70, 15),
        ]);
        Assert.Equal(SfxSynthLibrary.DefaultSampleRate, summary.SampleRate);
        Assert.Equal(115_200, summary.Frames);
        Assert.Equal(2.4, summary.DurationSeconds, 6);
        Assert.Equal(SfxSynthLibrary.WavHeaderBytes + 115_200L * 4, summary.FileSizeBytes);
        Assert.Equal(summary.FileSizeBytes, new FileInfo(wav).Length);
        Assert.InRange(summary.Peak, 0.2, 1.0);
        Assert.InRange(summary.Rms, 0.01, summary.Peak);
        byte[] wavBytes = await File.ReadAllBytesAsync(wav);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wavBytes, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wavBytes, 8, 4));
        Assert.Equal(1, BitConverter.ToInt16(wavBytes, 20));
        Assert.Equal(2, BitConverter.ToInt16(wavBytes, 22));
        Assert.Equal(SfxSynthLibrary.DefaultSampleRate, BitConverter.ToInt32(wavBytes, 24));
        Assert.Equal(16, BitConverter.ToInt16(wavBytes, 34));

        // --- 3. Beat detection and beat-synced punches. -----------------------------------------
        var beats = AudioBeatSyncLibrary.DetectBeats(wav, Fps);
        Assert.InRange(beats.Count, 4, 6);
        int[] grid = [6, 18, 30, 42, 54];
        foreach (var beat in beats)
        {
            Assert.InRange(beat.Frame, 0, 71);
            Assert.True(grid.Any(frame => Math.Abs(frame - beat.Frame) <= 2),
                $"The detector placed a beat on frame {beat.Frame}, which is not on the 150 BPM grid.");
        }
        Assert.Contains(beats, beat => beat.IsStrongBeat);

        var sync = AudioBeatSyncLibrary.ApplyBeatSyncedPunchesDetailed(doc, pushedShot, beats);
        Assert.NotNull(sync);
        Assert.True(sync!.BeatCount >= 2, $"Only {sync.BeatCount} detected beats landed inside the pushed shot.");
        Assert.True(sync.KeyframeCount > 0);
        Assert.NotNull(sync.FlashLayerId);
        Assert.Contains(doc.Snapshot.Manifest.Layers, layer => layer.Id == sync.FlashLayerId!.Value);
        Assert.Contains(doc.Snapshot.Manifest.Layers, layer => layer.Name == "BeatSyncRedFlash");

        // --- 4. Speed ramp on the closing move. ------------------------------------------------
        Assert.True(TimeRemapLibrary.ApplyTimeRemap(doc, rampedShot, TimeRemapCurve.SpeedRampDip, 0.75));
        var rampedTrack = Timeline(doc).Tracks.Single(track => track.LayerId == rampedShot);
        Assert.True(rampedTrack.ScaleX.Count > 2, "The speed ramp did not resample the move.");
        Assert.All(rampedTrack.ScaleX, key => Assert.InRange(key.Frame, 64, 71));

        // --- 5. Glitch transitions on both cuts. ----------------------------------------------
        Assert.True(GlitchTransitionLibrary.ApplyRgbChromaticSplit(doc, firstCut, 8));
        Assert.True(GlitchTransitionLibrary.ApplyHalftoneDissolve(doc, secondCut, 10));

        // --- 6. Camera shake: one impact hit on the opening shot. ------------------------------
        Assert.True(CameraShakeLibrary.ApplyImpactTraumaShake(doc, movingShot, 4, 6, 18, 1.6));

        // --- 7. Manga overlays: speed lines and a halftone screen. ------------------------------
        Assert.NotNull(MangaOverlayLibrary.ApplyRadialSpeedLines(doc, firstCut, 30, 0.5, 0.5, 64));
        Assert.NotNull(MangaOverlayLibrary.ApplyHalftoneDotScreen(doc, secondCut, 64, 8, 0.30));

        // --- 8. Film LUT over the pushed shot. -------------------------------------------------
        Assert.NotNull(FilmLutLibrary.ApplyPresetLut(doc, pushedShot, FilmLutPreset.TealOrangeBlockbuster, 0.85));
        Assert.Contains(doc.Snapshot.Manifest.Layers,
            layer => layer.Name == "Push - " + FilmLutLibrary.DisplayName(FilmLutPreset.TealOrangeBlockbuster));

        // --- 9. Optical flares: an anamorphic streak and a prism leak. -------------------------
        Assert.NotNull(OpticalFlareLibrary.ApplyAnamorphicStreak(doc, 0.62, 0.28, 6, 26));
        Assert.NotNull(OpticalFlareLibrary.ApplyPrismLightLeak(doc, 20, 44));

        // --- 10. Bilingual SRT subtitles. ------------------------------------------------------
        var cues = KineticLyricsLibrary.ParseSrt(BilingualSrt);
        Assert.Equal(3, cues.Count);
        Assert.All(cues, cue => Assert.False(string.IsNullOrWhiteSpace(cue.SecondaryText)));
        var lyrics = KineticLyricsLibrary.ApplyLyricsOverlay(doc, cues, LyricStylePreset.CinemaBilingual);
        Assert.NotNull(lyrics);
        Assert.Equal(3, lyrics!.CueCount);
        Assert.Equal(12, lyrics.LayerCount);
        Assert.Equal((12, 69), (lyrics.StartFrame, lyrics.EndFrame));

        // --- 11. Motion graphics and motion shapes. -------------------------------------------
        Assert.True(MotionGraphicsTemplateLibrary.ApplyLowerThird(doc, "AI DIRECTOR", "automatic assembly", 2, 20));
        Assert.True(MotionGraphicsTemplateLibrary.ApplyCameraRecHud(doc, 4, 10, "REC 30FPS"));
        Assert.NotNull(MotionShapeLibrary.ApplyShockwaveRing(doc, 0.5, 0.5, secondCut, 12));
        Assert.NotNull(HomelanderVfxLibrary.ApplySlantedCrimsonBars(doc, 30, 44));
        Assert.NotNull(TensionPresetLibrary.ApplyDramaticVignette(doc, 0, 72));

        // --- 12. Timeline and validator agree about every layer. -------------------------------
        var timeline = Timeline(doc);
        Assert.Equal(72, timeline.DurationFrames);
        Assert.Equal(Fps, timeline.FramesPerSecond);
        Assert.True(timeline.IsValidFor(doc.Snapshot.Manifest.Layers));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.LayerCount >= 20, $"The finished MV only holds {doc.LayerCount} layers.");
        AssertNoOrphanedSurfaces(doc.Snapshot);

        // --- 13. Health check, a repairable defect, and the repair. ----------------------------
        var report = ProjectHealthAdvisor.Analyze(doc.Snapshot);
        Assert.Equal(doc.LayerCount, report.LayerCount);
        Assert.True(report.KeyframeCount > 0);
        Assert.True(report.EstimatedMemoryBytes > 0);
        Assert.Equal(0, report.ErrorCount);
        Assert.DoesNotContain(report.Issues, issue => issue.Code is ProjectHealthCodes.OutOfRangeKeyframes
            or ProjectHealthCodes.OutOfRangeClip or ProjectHealthCodes.OversizedSurfaceMemory);
        Assert.InRange(report.Score, 70, ProjectHealthAdvisor.MaxScore);
        Assert.NotEqual("poor", report.Grade);

        var orphan = doc.ImportImage(new Surface(8, 8), "Orphaned Raster");
        Assert.True(doc.SetOpacity(orphan.Id, 0));
        var defective = ProjectHealthAdvisor.Analyze(doc.Snapshot);
        Assert.Contains(defective.Issues,
            issue => issue.LayerId == orphan.Id && issue.Code == ProjectHealthCodes.InvisibleOrZeroOpacityLayer && issue.AutoFixable);
        Assert.True(defective.Score < report.Score);

        Assert.True(ProjectHealthAdvisor.AutoFixSafeIssues(doc) >= 1);
        var repaired = ProjectHealthAdvisor.Analyze(doc.Snapshot);
        Assert.DoesNotContain(repaired.Issues, issue => issue.LayerId == orphan.Id);
        Assert.DoesNotContain(doc.Snapshot.Manifest.Layers, layer => layer.Id == orphan.Id);
        Assert.True(repaired.Issues.Count < defective.Issues.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        // --- 14. Export bookkeeping the renderer and the exporter share. -----------------------
        var cuts = VideoExportService.ResolveCutFrames(Timeline(doc));
        Assert.Contains(firstCut, cuts);
        Assert.Contains(secondCut, cuts);
        Assert.True(VideoExportService.CrossesCut(cuts, firstCut - 0.1, 180));
        Assert.False(VideoExportService.CrossesCut(cuts, firstCut + 0.6, 180));
        Assert.Equal(58, VideoExportService.CountOutputFrames(72, Fps, 24));
        VideoExportService.Validate(new VideoExportOptions
        {
            OutputPath = scratch.File("mv.mp4"),
            Fps = Fps,
            ShutterAngleDeg = 180,
            MotionBlurSamples = 5,
            AudioPath = wav,
        });

        // --- 15. Save to a .comp package and load it back. ------------------------------------
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, scratch.CompPath);
        Assert.True(ProjectStore.HasPackage(scratch.CompPath));
        Assert.True(File.Exists(Path.Combine(scratch.CompPath, ProjectStore.ManifestFileName)));
        var reloaded = await ProjectStore.LoadAsync(scratch.CompPath);
        ProjectValidator.Validate(reloaded.Manifest);
        Assert.Equal(before, ManifestJson.Serialize(reloaded.Manifest));

        // Nothing was leaked into the package either: one PNG per live asset, no temporary leftovers.
        string[] assetsOnDisk = Directory.GetFiles(Path.Combine(scratch.CompPath, ProjectStore.ImagesFolderName));
        Assert.Equal(reloaded.Images.Count, assetsOnDisk.Length);
        Assert.DoesNotContain(assetsOnDisk, file => file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
        AssertNoOrphanedSurfaces(reloaded);

        // --- 16. Key frames render, blurred or not, over the full canvas. ---------------------
        int[] keyFrames = [0, firstCut - 1, firstCut, secondCut + 4, 70, 71];
        foreach (int frame in keyFrames)
        {
            AssertPainted(Render(doc.Snapshot, frame), $"frame {frame}");
            AssertPainted(Render(reloaded, frame), $"reloaded frame {frame}");
            Assert.Equal(Render(doc.Snapshot, frame).Pixels, Render(reloaded, frame).Pixels);
        }
        Assert.NotEqual(Render(reloaded, 0).Pixels, Render(reloaded, 70).Pixels);

        // The shutter path is what an export actually idents, so the same frames have to survive it.
        var blurredCut = ShutterMotionBlurRenderer.RenderFrame(reloaded, firstCut, 180, 5);
        AssertPainted(blurredCut, "motion-blurred cut frame");

        // --- 17. Storyboard contact sheet: one cell per cut, then decoded independently. ------
        var storyboard = new ContactSheetOptions
        {
            Columns = 4,
            Rows = 1,
            CellWidth = 160,
            CellHeight = 90,
            SampleCount = 4,
            SampleMode = ContactSheetSampleMode.CutFrames,
        };
        ContactSheetExporter.Validate(storyboard);
        var sampled = ContactSheetExporter.SampleFrames(reloaded, storyboard);
        Assert.Equal(4, sampled.Count);
        Assert.Equal(sampled.OrderBy(frame => frame).ToArray(), sampled.ToArray());
        var cutStarts = Timeline(doc).Tracks.Select(track => track.InFrame).ToHashSet();
        Assert.All(sampled, frame => Assert.Contains(frame, cutStarts));

        var sheet = ContactSheetExporter.RenderContactSheet(reloaded, storyboard);
        Assert.Equal(storyboard.SheetWidth, sheet.Width);
        Assert.Equal(storyboard.SheetHeight, sheet.Height);
        Assert.True(Enumerable.Range(0, sheet.Width * sheet.Height)
            .All(pixel => sheet.Pixels[pixel * 4 + 3] == 255), "The review sheet is not fully opaque.");
        Assert.Contains(sheet.Pixels.Where((_, index) => index % 4 != 3), value => value != 0);

        string sheetPath = scratch.File("contact-sheet.png");
        Assert.Equal(Path.GetFullPath(sheetPath),
            await ContactSheetExporter.ExportContactSheetPngAsync(reloaded, sheetPath, storyboard));
        Assert.True(new FileInfo(sheetPath).Length > 0);
        var decoded = TinyPng.Decode(await File.ReadAllBytesAsync(sheetPath));
        Assert.Equal(storyboard.SheetWidth, decoded.Width);
        Assert.Equal(storyboard.SheetHeight, decoded.Height);

        // A one-cell sheet at the canvas size must be the document's own frame, pixel for pixel.
        var oneCell = new ContactSheetOptions
        {
            Columns = 1,
            Rows = 1,
            CellWidth = Width,
            CellHeight = Height,
            StampFrameBadge = false,
        };
        Assert.Equal([0], ContactSheetExporter.SampleFrames(reloaded, oneCell).ToArray());
        Assert.True(SameFrame(ContactSheetExporter.RenderContactSheet(reloaded, oneCell).Pixels, Render(reloaded, 0).Pixels),
            "A one-cell contact sheet is not the document's own first frame.");

        // The even grid spans the whole storyboard, first and last frame included.
        var evenGrid = new ContactSheetOptions
        {
            Columns = 3,
            Rows = 1,
            CellWidth = 96,
            CellHeight = 54,
            SampleMode = ContactSheetSampleMode.Even,
            StampFrameBadge = false,
        };
        var evenFrames = ContactSheetExporter.SampleFrames(reloaded, evenGrid);
        Assert.Equal(3, evenFrames.Count);
        Assert.Equal(0, evenFrames[0]);
        Assert.Equal(71, evenFrames[^1]);
        Assert.Equal(evenFrames.OrderBy(frame => frame).ToArray(), evenFrames.ToArray());

        // The pipeline never lost the ability to undo: the repair step is the top of the history.
        Assert.True(doc.CanUndo);
    }

    // ------------------------------------------------------------------ undo fidelity

    /// <summary>
    /// Every new library edits the document through one automation draft, so one <see cref="EditorDocument.Undo"/>
    /// has to restore the exact manifest bytes, layer count, surface set and rendered pixels. The
    /// sound-effect synthesizer is the one library that writes only to disk, so it is here to prove
    /// it leaves the document alone instead.
    /// </summary>
    /// <param name="operation">Which library drives the document.</param>
    [Theory]
    [InlineData("storyboard")]
    [InlineData("sfx")]
    [InlineData("beatSync")]
    [InlineData("timeRemap")]
    [InlineData("glitch")]
    [InlineData("cameraShake")]
    [InlineData("manga")]
    [InlineData("filmLut")]
    [InlineData("opticalFlare")]
    [InlineData("lyrics")]
    [InlineData("motionGraphics")]
    [InlineData("motionShape")]
    [InlineData("homelander")]
    [InlineData("tension")]
    [InlineData("healthFix")]
    public void AllNewVfxLibraries_UndoRestoresExactInitialState(string operation)
    {
        using var scratch = new ScratchFolder();
        var stage = DirectorStage();
        var doc = stage.Document;

        string manifestBefore = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid historyBefore = doc.CurrentHistoryId;
        int layersBefore = doc.LayerCount;
        Guid[] imagesBefore = [.. doc.Snapshot.Images.Keys.OrderBy(id => id)];
        Guid[] masksBefore = [.. doc.Snapshot.Masks.Keys.OrderBy(id => id)];
        byte[] pixelsBefore = Render(doc.Snapshot, 4).Pixels.ToArray();

        bool edited = RunOperation(operation, stage, scratch);

        if (edited)
        {
            Assert.NotEqual(historyBefore, doc.CurrentHistoryId);
            Assert.True(doc.CanUndo);
            // One Undo, not two: the whole library edit is a single history step.
            Assert.True(doc.Undo());
            Assert.Equal(historyBefore, doc.CurrentHistoryId);
        }
        else
        {
            Assert.Equal(historyBefore, doc.CurrentHistoryId);
        }

        Assert.Equal(manifestBefore, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(layersBefore, doc.LayerCount);
        Assert.Equal(imagesBefore, doc.Snapshot.Images.Keys.OrderBy(id => id).ToArray());
        Assert.Equal(masksBefore, doc.Snapshot.Masks.Keys.OrderBy(id => id).ToArray());
        Assert.Equal(pixelsBefore, Render(doc.Snapshot, 4).Pixels);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    // ------------------------------------------------------------------ multi-shot shutter safety

    /// <summary>
    /// Three butted shots on one timeline, shutters open at 360°: the motion-blur average must never
    /// contain a pixel from the neighboring shot, at the cut or anywhere else, with either the cut
    /// set the exporter resolves or one supplied explicitly. An unprotected window is exercised as a
    /// negative control so the test cannot pass by rendering nothing.
    /// </summary>
    [Fact]
    public async Task MultiShotTimeline_ZeroCrossCutBleed_WithShutterMotionBlur()
    {
        using var scratch = new ScratchFolder();
        var red = (R: (byte)255, G: (byte)0, B: (byte)0);
        var green = (R: (byte)0, G: (byte)255, B: (byte)0);
        var blue = (R: (byte)0, G: (byte)0, B: (byte)255);
        int[] starts = [0, 12, 52];
        int[] ends = [12, 52, 64];
        var colors = new[] { red, green, blue };

        var doc = EditorDocument.Create(160, 90);
        // No backing plate: each shot is the only thing on the canvas, so a leaked pixel is visible.
        Assert.True(doc.DeleteLayer(doc.Snapshot.Manifest.Layers[0].Id));
        var assembly = TimelineStoryboardAssembler.Assemble(doc, new StoryboardSpec
        {
            Width = 160,
            Height = 90,
            Fps = Fps,
            Shots =
            [
                Shot("Red", "#FF0000", 12),
                Shot("Green", "#00FF00", 40),
                Shot("Blue", "#0000FF", 12),
            ],
        });
        Assert.NotNull(assembly);
        Assert.Equal(64, assembly!.TotalFrames);
        Assert.Equal(3, assembly.LayerCount);
        Assert.Equal(starts, assembly.Shots.Select(range => range.InFrame).ToArray());
        Assert.Equal(ends, assembly.Shots.Select(range => range.OutFrame).ToArray());

        // A fading green shot gives the shutter samples real sub-frame variation to average, so a
        // pass here cannot be a pass by accident: the blur must engage and still stay on one hue.
        Guid greenPlate = assembly.Shots[1].PlateLayerId;
        Assert.True(doc.SetAnimationKeys(greenPlate, 12, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.Opacity] = 0.25,
        }, "linear"));
        Assert.True(doc.SetAnimationKeys(greenPlate, 51, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.Opacity] = 1.0,
        }, "linear"));

        var snapshot = doc.Snapshot;
        var timeline = Assert.IsType<ProjectTimeline>(snapshot.Manifest.Timeline);
        var cutFrames = VideoExportService.ResolveCutFrames(timeline);
        Assert.Equal(4, cutFrames.Count);
        foreach (int cut in new[] { 0, 12, 52, 64 }) Assert.Contains(cut, cutFrames);

        // --- Every frame, every shutter opening: exactly one shot's channels, never two. --------
        int blurChangedFrames = 0;
        for (int frame = 0; frame < 64; frame++)
        {
            int shot = ShotAt(starts, ends, frame);
            var color = colors[shot];
            var blurred = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, frame, 360, 9, cutFrames);
            var plain = Render(snapshot, frame);
            AssertPureHue(blurred, color, $"blurred frame {frame}");
            AssertPureHue(plain, color, $"plain frame {frame}");
            if (!blurred.Pixels.AsSpan().SequenceEqual(plain.Pixels)) blurChangedFrames++;
        }
        Assert.True(blurChangedFrames >= 2,
            $"The shutter never changed a frame ({blurChangedFrames}); the blur path was not exercised.");

        // --- The static shot's boundary frame is bit-identical: no sample crossed the cut. -----
        foreach (int frame in new[] { 0, 11, 52, 63 })
            Assert.Equal(Render(snapshot, frame).Pixels, ShutterMotionBlurRenderer.RenderFrameAt(snapshot, frame, 360, 9, cutFrames).Pixels);

        // --- The moving shot's first frame averages only its own sub-frames. -------------------
        var onTheCut = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 12, 360, 9, cutFrames);
        var expectedOnTheCut = ScalarAverage(snapshot, EvenSamples(12, 12.5, 9));
        Assert.True(SameFrame(onTheCut.Pixels, expectedOnTheCut),
            "The first frame of the incoming shot was not the average of its own nine sub-frames.");
        // It is a real blur, not a copy of the frame it replaced.
        Assert.False(onTheCut.Pixels.AsSpan().SequenceEqual(Render(snapshot, 12).Pixels));

        var lastOfShot = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 51, 360, 9, cutFrames);
        var expectedLast = ScalarAverage(snapshot, EvenSamples(50.5, 51.5, 9));
        Assert.True(SameFrame(lastOfShot.Pixels, expectedLast),
            "The last frame of the moving shot was not the average of its own nine sub-frames.");

        // --- The same numbers come back with no explicit set: the tracks define the cuts. -----
        for (int frame = 0; frame < 64; frame++)
            Assert.Equal(ShutterMotionBlurRenderer.RenderFrameAt(snapshot, frame, 360, 9, cutFrames).Pixels,
                ShutterMotionBlurRenderer.RenderFrameAt(snapshot, frame, 360, 9).Pixels);

        // --- Negative control: an empty set disables the clamp, and the cut does bleed. -------
        var unprotected = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 12, 360, 9, new HashSet<int>());
        Assert.False(unprotected.Pixels.AsSpan().SequenceEqual(onTheCut.Pixels));
        Assert.True(HasMixedChannels(unprotected, red, green),
            "Without cut protection the window must carry both shots, or the control proves nothing.");
        // The protection is exactly what keeps the mixed channels out of the protected render.
        Assert.False(HasMixedChannels(onTheCut, red, green));

        // --- CrossesCut answers the question the export asks before it samples. ---------------
        Assert.True(VideoExportService.CrossesCut(cutFrames, 11.9, 360));
        Assert.True(VideoExportService.CrossesCut(cutFrames, 51.9, 360));
        Assert.False(VideoExportService.CrossesCut(cutFrames, 30, 180));
        Assert.Equal(51, VideoExportService.CountOutputFrames(64, Fps, 24));

        // --- The timeline and its cuts survive the package round trip. ------------------------
        ProjectValidator.Validate(snapshot.Manifest);
        await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, scratch.CompPath);
        var reloaded = await ProjectStore.LoadAsync(scratch.CompPath);
        ProjectValidator.Validate(reloaded.Manifest);
        var reloadedCuts = VideoExportService.ResolveCutFrames(reloaded.Manifest.Timeline as ProjectTimeline);
        Assert.Equal(cutFrames.ToArray(), reloadedCuts.ToArray());
        Assert.Equal(
            ShutterMotionBlurRenderer.RenderFrameAt(reloaded, 12, 360, 9).Pixels,
            ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 12, 360, 9).Pixels);
        AssertPureHue(ShutterMotionBlurRenderer.RenderFrameAt(reloaded, 12, 360, 9), green, "reloaded cut frame");
    }

    /// <summary>The shot whose half-open clip owns <paramref name="frame"/>; the clips are butted, so one does.</summary>
    private static int ShotAt(int[] starts, int[] ends, int frame)
    {
        for (int index = 0; index < starts.Length; index++)
            if (frame >= starts[index] && frame < ends[index]) return index;
        throw new ArgumentOutOfRangeException(nameof(frame), frame, "No shot owns this frame.");
    }

    // ------------------------------------------------------------------ fixtures

    /// <summary>One storyboard shot driven by a solid plate.</summary>
    private static StoryboardShotSpec Shot(string name, string color, int frames, string motion = "static",
        string transition = "none", string overlay = "none", bool beatSync = false, double intensity = 1.0) => new()
    {
        Name = name,
        FallbackColor = color,
        DurationFrames = frames,
        MotionStyle = motion,
        MotionIntensity = intensity,
        TransitionIn = transition,
        OverlayVfx = overlay,
        BeatSync = beatSync,
    };

    /// <summary>
    /// A two-shot project with one move to re-time, one resting shot to shake, and a layer that
    /// renders nothing so the health advisor has a safe repair to make.
    /// </summary>
    private static Stage DirectorStage()
    {
        var doc = EditorDocument.Create(192, 108);
        var assembly = TimelineStoryboardAssembler.Assemble(doc, new StoryboardSpec
        {
            Width = 192,
            Height = 108,
            Fps = Fps,
            Shots =
            [
                Shot("Move", "#101820", 12, motion: "zoom_in"),
                Shot("Hold", "#203040", 8),
            ],
        });
        Assert.NotNull(assembly);
        var orphan = doc.ImportImage(new Surface(8, 8), "Orphaned Raster");
        Assert.True(doc.SetOpacity(orphan.Id, 0));
        return new Stage(doc, assembly!.Shots[0].PlateLayerId, assembly.Shots[1].PlateLayerId, orphan.Id);
    }

    /// <summary>The fixture plus the ids the undo theory drives.</summary>
    private sealed record Stage(EditorDocument Document, Guid MoveLayerId, Guid HoldLayerId, Guid OrphanLayerId);

    /// <summary>Beats that land on the <c>Move</c> shot's clip, strongest on the downbeat.</summary>
    private static AudioBeatSyncLibrary.BeatMarker[] StageBeats =>
    [
        new(2, 2 / (double)Fps, 1.0, true),
        new(6, 6 / (double)Fps, 0.5, false),
        new(10, 10 / (double)Fps, 0.5, false),
    ];

    /// <summary>
    /// Runs one library against the fixture and reports whether it edited the document. A refusal
    /// fails the theory instead of quietly counting as an untouched document.
    /// </summary>
    private static bool RunOperation(string operation, Stage stage, ScratchFolder scratch)
    {
        var doc = stage.Document;
        switch (operation)
        {
            case "storyboard":
                Assert.NotNull(TimelineStoryboardAssembler.Assemble(doc, new StoryboardSpec
                {
                    Width = 192,
                    Height = 108,
                    Fps = Fps,
                    Shots = [Shot("Riser", "#3060A0", 6, motion: "zoom_out"), Shot("Land", "#A04030", 6)],
                }));
                return true;
            case "sfx":
                string wav = scratch.File("undo-sfx.wav");
                var summary = SfxSynthLibrary.SynthesizeTimelineSfxTrack(wav, 1.0,
                    [new SfxEvent(0.1, SfxKind.LaserBlast, 0.3), new SfxEvent(0.6, SfxKind.MetallicImpact, 0.2)]);
                Assert.True(summary.FileSizeBytes > SfxSynthLibrary.WavHeaderBytes);
                Assert.Equal(summary.FileSizeBytes, new FileInfo(wav).Length);
                return false; // a WAV export has no document to undo
            case "beatSync":
                Assert.True(AudioBeatSyncLibrary.ApplyBeatSyncedPunches(doc, stage.MoveLayerId, StageBeats));
                return true;
            case "timeRemap":
                Assert.True(TimeRemapLibrary.ApplyTimeRemap(doc, stage.MoveLayerId, TimeRemapCurve.EaseInOutExpo, 0.7));
                return true;
            case "glitch":
                Assert.True(GlitchTransitionLibrary.ApplyRgbChromaticSplit(doc, 12, 6));
                return true;
            case "cameraShake":
                Assert.True(CameraShakeLibrary.ApplyImpactTraumaShake(doc, stage.HoldLayerId, 13, 6));
                return true;
            case "manga":
                Assert.NotNull(MangaOverlayLibrary.ApplyRadialSpeedLines(doc, 12, 20, 0.5, 0.5, 48));
                return true;
            case "filmLut":
                Assert.NotNull(FilmLutLibrary.ApplyPresetLut(doc, stage.MoveLayerId, FilmLutPreset.BleachedNoir, 0.9));
                return true;
            case "opticalFlare":
                Assert.NotNull(OpticalFlareLibrary.ApplyAnamorphicStreak(doc, 0.6, 0.3, 8, 16));
                return true;
            case "lyrics":
                Assert.NotNull(KineticLyricsLibrary.ApplyLyricsOverlay(doc,
                    [new LyricCue(0.2, 0.5, "HELLO", "你好"), new LyricCue(0.6, 0.9, "WORLD", "世界")]));
                return true;
            case "motionGraphics":
                Assert.True(MotionGraphicsTemplateLibrary.ApplyLowerThird(doc, "DIRECTOR", "automation", 2, 14));
                return true;
            case "motionShape":
                Assert.NotNull(MotionShapeLibrary.ApplyShockwaveRing(doc, 0.5, 0.5, 4, 8));
                return true;
            case "homelander":
                Assert.NotNull(HomelanderVfxLibrary.ApplySlantedCrimsonBars(doc, 2, 14));
                return true;
            case "tension":
                Assert.NotNull(TensionPresetLibrary.ApplyDramaticVignette(doc, 0, 20));
                return true;
            case "healthFix":
                Assert.True(ProjectHealthAdvisor.AutoFixSafeIssues(doc) >= 1);
                return true;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unknown pipeline operation.");
        }
    }

    // ------------------------------------------------------------------ rendering helpers

    private static ProjectTimeline Timeline(EditorDocument doc) =>
        Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);

    private static Surface Render(ProjectSnapshot snapshot, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(snapshot, frame)).Render();

    private static Surface RenderAt(ProjectSnapshot snapshot, double frame) =>
        new CanvasCompositor(AnimationEvaluator.EvaluateAt(snapshot, frame)).Render();

    /// <summary>Every pixel opaque and at least one pixel painted, so no frame is a hole or a blank matte.</summary>
    private static void AssertPainted(Surface frame, string context)
    {
        Assert.Equal(frame.Width * frame.Height * 4, frame.Pixels.Length);
        bool painted = false;
        for (int index = 0; index < frame.Pixels.Length; index += 4)
        {
            if (frame.Pixels[index + 3] != 255)
                Assert.Fail($"{context}: pixel {index / 4} has alpha {frame.Pixels[index + 3]}, so the canvas is not covered.");
            painted |= frame.Pixels[index] != 0 || frame.Pixels[index + 1] != 0 || frame.Pixels[index + 2] != 0;
        }
        Assert.True(painted, context + ": every pixel is still transparent black.");
    }

    /// <summary>Every pixel carries only the shot's own channels; any leaked channel fails the frame.</summary>
    private static void AssertPureHue(Surface frame, (byte R, byte G, byte B) color, string context)
    {
        for (int index = 0; index < frame.Pixels.Length; index += 4)
        {
            bool leaked = color.R == 0 && frame.Pixels[index] != 0
                || color.G == 0 && frame.Pixels[index + 1] != 0
                || color.B == 0 && frame.Pixels[index + 2] != 0;
            if (leaked)
            {
                int pixel = index / 4;
                Assert.Fail($"{context}: pixel {pixel} at ({pixel % frame.Width}, {pixel / frame.Width}) is "
                    + $"({frame.Pixels[index]}, {frame.Pixels[index + 1]}, {frame.Pixels[index + 2]}), which carries a "
                    + $"channel the {(color.R > 0 ? "red" : color.G > 0 ? "green" : "blue")} shot does not have.");
            }
        }
    }

    /// <summary>Whether any pixel carries both shots' channels at once: a cross-cut blend.</summary>
    private static bool HasMixedChannels(Surface frame, (byte R, byte G, byte B) first, (byte R, byte G, byte B) second)
    {
        int mask = (first.R > 0 ? 1 : 0) | (first.G > 0 ? 2 : 0) | (first.B > 0 ? 4 : 0)
            | (second.R > 0 ? 1 : 0) | (second.G > 0 ? 2 : 0) | (second.B > 0 ? 4 : 0);
        for (int index = 0; index < frame.Pixels.Length; index += 4)
        {
            int present = (frame.Pixels[index] > 0 ? 1 : 0) | (frame.Pixels[index + 1] > 0 ? 2 : 0) | (frame.Pixels[index + 2] > 0 ? 4 : 0);
            if ((present & mask) == mask) return true;
        }
        return false;
    }

    /// <summary>Sub-frame times spread evenly across a shutter window, the way the renderer samples it.</summary>
    private static IEnumerable<double> EvenSamples(double start, double end, int count) =>
        Enumerable.Range(0, count).Select(index => start + (end - start) * index / (count - 1));

    /// <summary>The plain composite average the shutter renderer promises, computed independently.</summary>
    private static byte[] ScalarAverage(ProjectSnapshot snapshot, IEnumerable<double> times)
    {
        var frames = times.Select(time => RenderAt(snapshot, time)).ToArray();
        Assert.NotEmpty(frames);
        int byteCount = frames[0].Pixels.Length;
        var sums = new long[byteCount];
        foreach (var frame in frames)
            for (int index = 0; index < byteCount; index++)
                sums[index] += frame.Pixels[index];
        var average = new byte[byteCount];
        for (int index = 0; index < byteCount; index++)
            average[index] = (byte)Math.Min(255, (sums[index] + frames.Length / 2) / frames.Length);
        return average;
    }

    /// <summary>Byte equality with a one-byte rounding tolerance, which is what the average allows.</summary>
    private static bool SameFrame(byte[] actual, byte[] expected)
    {
        if (actual.Length != expected.Length) return false;
        for (int index = 0; index < actual.Length; index++)
            if (Math.Abs(actual[index] - expected[index]) > 1) return false;
        return true;
    }

    /// <summary>
    /// No library collided with another: layer ids and asset names are unique, every surface belongs
    /// to a layer, and every layer's asset exists. Track-to-layer consistency is not repeated here:
    /// <see cref="ProjectTimeline.IsValidFor"/> already refuses a track whose layer is gone.
    /// </summary>
    private static void AssertNoOrphanedSurfaces(ProjectSnapshot snapshot)
    {
        var layers = snapshot.Manifest.Layers;
        Assert.Equal(layers.Count, layers.Select(layer => layer.Id).Distinct().Count());
        string[] assets = [.. layers.Select(layer => layer.ImageFile).OfType<string>()];
        Assert.Equal(assets.Length, assets.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var owners = layers.Where(layer => layer.ImageFile is not null).Select(layer => layer.Id).ToHashSet();
        foreach (var id in snapshot.Images.Keys)
            Assert.True(owners.Contains(id), $"Image {id} has no layer referencing it.");
        foreach (var id in owners)
            Assert.True(snapshot.Images.ContainsKey(id), $"Layer {id} advertises an asset that is not in the package.");
    }

    // ------------------------------------------------------------------ scratch space

    /// <summary>A scratch directory under the test assembly, deleted the way the save tests delete theirs.</summary>
    private sealed class ScratchFolder : IDisposable
    {
        public string Root { get; } = Path.Combine(AppContext.BaseDirectory,
            "director-scratch-" + Guid.NewGuid().ToString("N"));

        /// <summary>The package path the pipeline saves into and loads back from.</summary>
        public string CompPath => Path.Combine(Root, "MV.comp");

        /// <summary>An absolute path inside the scratch folder, with the folder created.</summary>
        public string File(string name)
        {
            Directory.CreateDirectory(Root);
            return Path.Combine(Root, name);
        }

        public void Dispose()
        {
            string target = Path.GetFullPath(Root);
            if (target.StartsWith(Path.GetFullPath(AppContext.BaseDirectory) + "director-scratch-", StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(target))
                Directory.Delete(target, recursive: true);
        }
    }
}
