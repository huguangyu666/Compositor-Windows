using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The whole-library integration regression for waves 21 through 23: one file stacks the eight engines
/// those waves landed — <see cref="ChromaKeyAndDespillLibrary"/>, <see cref="ColorMatchTransferLibrary"/>,
/// <see cref="LayerAlignmentAndDistributeLibrary"/>, <see cref="TransitionPackLibrary"/>,
/// <see cref="KeyframeCleanupAndQuantizeLibrary"/>, <see cref="ChapterMarkerAndTocLibrary"/>,
/// <see cref="SocialMediaExportPresetLibrary"/> and <see cref="AudioWaveformEnvelopeLibrary"/> — on one
/// 1920 x 1080, 60 fps delivery and proves that the composed project still satisfies
/// <see cref="ProjectValidator.Validate"/>, that it composites a real frame whose pixels are the keyed
/// subject over the shot behind it, that the four camera moves hand the picture over inside their own
/// frames, that the transition curves survive simplification and quantization, that the finished timeline
/// becomes a chapter list both platforms read, that the delivery passes the audit it is aimed at and
/// builds its own encoder command, that the waveform finds the exact silences the timeline is cut on, and
/// that Undo and Redo walk the whole train back to the first frame and forward again byte for byte.
/// <para>
/// Every engine here already has its own unit suite; what is measured in this file is only what a single
/// library cannot show. The studio plate, the reference look and the cool shot are imports in the same
/// scene the lattice arranges; the lattice is what the camera moves read their rest poses from; the moves
/// are what the cleanup rewrites; the cleaned timeline is what the chapter detector turns into a table of
/// contents; the table is what the platform audit is asked about; and the audio's silence edges become the
/// act boundaries the chapters name. That is the real contract of a release train: eight independent tools,
/// one legal manifest, one undo stack, one set of pixels.
/// </para>
/// </summary>
public sealed class AllLibrariesRegressionTestsV4
{
    // ---- the delivery every fact composes on ----

    private const int Width = 1920;
    private const int Height = 1080;
    private const int Fps = 60;

    /// <summary>One minute at 60 fps: long enough that every act clears YouTube's ten-second chapter floor.</summary>
    private const int TimelineFrames = 3600;

    // ---- the smaller stages the transition and audio facts run on ----

    private const int StageWidth = 1280;
    private const int StageHeight = 720;
    private const int StageFrames = 240;

    // ---- delivery presets and audio layout ----

    private const string YouTube1080p60 = "youtube_1080p60";
    private const string InstagramReels = "instagram_reels_vertical";
    private const int SampleRate = 48_000;

    /// <summary>The screen the studio plate is keyed against.</summary>
    private static readonly (byte Red, byte Green, byte Blue) ScreenGreen = (0, 255, 0);

    /// <summary>Skin, the tone a green screen most often bleeds into and the key must keep whole.</summary>
    private static readonly (byte Red, byte Green, byte Blue) Skin = (224, 172, 138);

    /// <summary>The warm shot that opens the delivery and the cool one the color match grades.</summary>
    private static readonly (byte Red, byte Green, byte Blue) ShotARed = (206, 62, 48);
    private static readonly (byte Red, byte Green, byte Blue) ShotBBlue = (38, 88, 214);

    /// <summary>The look the cool delivery shot is matched onto, and the cool plate itself.</summary>
    private static readonly (int Red, int Green, int Blue) WarmFrom = (170, 105, 45);
    private static readonly (int Red, int Green, int Blue) WarmTo = (215, 150, 85);
    private static readonly (int Red, int Green, int Blue) CoolFrom = (30, 60, 140);
    private static readonly (int Red, int Green, int Blue) CoolTo = (80, 120, 210);

    // ---- the keyed, graded and latticed stack ----

    [Fact]
    public void TheKeyedGradedAndLatticedStackComposesOneValidFrame()
    {
        var staged = BuildDeliveryStack();
        var document = staged.Document;
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The green cyclorama is cut to nothing, the warm subject keeps every byte it arrived with, and
        // the call is exactly one undo step on a document no wave-21-to-23 engine has touched yet.
        var key = ChromaKeyAndDespillLibrary.ApplyChromaKeyToLayer(
            document, staged.KeyedPlate, ChromaKeyOptions.GreenScreen());
        Assert.NotNull(key);
        Assert.True(key!.Changed);
        Assert.Equal(staged.KeyedPlate, key.LayerId);
        Assert.Equal(480, key.Width);
        Assert.Equal(270, key.Height);
        Assert.Equal(240 * 270, key.Stats.KeyedTransparentPixels);
        Assert.Equal(0, key.Stats.EdgeFeatherPixels);
        Assert.Equal(240 * 270, key.Stats.OpaquePixels);
        Assert.Equal(480 * 270, key.Stats.TotalPixels);
        Assert.Equal(.5, key.Stats.KeyedShare, 9);
        AssertOneStep(document, staged.Steps + 1);

        var keyed = document.Snapshot.Images[staged.KeyedPlate];
        Assert.Equal(0, keyed.Pixels[keyed.Stride * 20 + 20 * 4 + 3]);
        int subjectAt = keyed.Stride * 20 + 460 * 4;
        Assert.Equal(255, keyed.Pixels[subjectAt + 3]);
        Assert.Equal(Skin.Red, keyed.Pixels[subjectAt]);
        Assert.Equal(Skin.Green, keyed.Pixels[subjectAt + 1]);
        Assert.Equal(Skin.Blue, keyed.Pixels[subjectAt + 2]);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The cool shot takes the reference plate's palette: its means move toward the look and the
        // reference is only ever read.
        byte[] referenceBefore = (byte[])document.Snapshot.Images[staged.ReferencePlate].Pixels.Clone();
        var match = ColorMatchTransferLibrary.ApplyColorMatchToLayer(
            document, staged.GradedPlate, staged.ReferencePlate);
        Assert.NotNull(match);
        Assert.True(match!.Changed);
        Assert.Equal(staged.GradedPlate, match.LayerId);
        Assert.Equal(480, match.Width);
        Assert.Equal(270, match.Height);
        Assert.Equal(ColorMatchTransferLibrary.DefaultStrength, match.Strength, 9);
        Assert.True(match.Matched.RedMean > match.Target.RedMean,
            "The red channel did not move toward the warm reference.");
        Assert.True(Math.Abs(match.Matched.RedMean - match.Reference.RedMean)
            < Math.Abs(match.Target.RedMean - match.Reference.RedMean) * .25,
            "The match did not close the gap to the reference distribution.");
        Assert.Equal(referenceBefore, document.Snapshot.Images[staged.ReferencePlate].Pixels);
        AssertOneStep(document, staged.Steps + 2);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // Align: the three cards meet the canvas top edge at the requested margin and nothing else moves.
        Assert.True(LayerAlignmentAndDistributeLibrary.AlignLayers(document, staged.Cards, "top",
            relativeToCanvas: true, marginPx: 24));
        AssertOneStep(document, staged.Steps + 3);
        Assert.All(staged.Cards, card => Assert.Equal(24, LayerOf(document, card).Transform.Origin.Y, 6));

        // Distribute: the outer two are pinned and the middle center lands on the equal interval.
        Assert.True(LayerAlignmentAndDistributeLibrary.DistributeLayers(document, staged.Cards, horizontal: true));
        AssertOneStep(document, staged.Steps + 4);
        Assert.Equal(250, LayerOf(document, staged.Cards[0]).Transform.Center.X, 6);
        Assert.Equal(1000, LayerOf(document, staged.Cards[1]).Transform.Center.X, 6);
        Assert.Equal(1750, LayerOf(document, staged.Cards[2]).Transform.Center.X, 6);

        // Grid: six plates land on a three-column lattice of the delivery canvas, each centered in its
        // own cell, and the keyed plate carries its transparency into the arrangement.
        Assert.True(LayerAlignmentAndDistributeLibrary.ArrangeLayersInGrid(document, staged.Lattice, columns: 3));
        AssertOneStep(document, staged.Steps + 5);
        int[] columns = [336, 960, 1584, 336, 960, 1584];
        int[] rows = [282, 282, 282, 798, 798, 798];
        for (int index = 0; index < staged.Lattice.Length; index++)
        {
            var placement = LayerOf(document, staged.Lattice[index]).Transform;
            Assert.Equal(columns[index], placement.Center.X, 6);
            Assert.Equal(rows[index], placement.Center.Y, 6);
        }
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The composed stack renders the keyed plate over the shot behind it: outside the lattice cells
        // the warm shot shows, inside the keyed plate's screen half the shot shows through the matte, and
        // inside its subject half the skin survives.
        var frame = Render(document, 400);
        Assert.Equal((ShotARed.Red, ShotARed.Green, ShotARed.Blue, (byte)255), Pixel(frame, 5, 5));
        Assert.Equal((ShotARed.Red, ShotARed.Green, ShotARed.Blue, (byte)255), Pixel(frame, 100, 282));
        AssertPixelNear((Skin.Red, Skin.Green, Skin.Blue, (byte)255), Pixel(frame, 560, 282));
        var warm = Pixel(frame, 960, 282);
        Assert.InRange(warm.Red, 185, 200);
        Assert.InRange(warm.Green, 120, 140);
        Assert.InRange(warm.Blue, 60, 72);

        // One Undo puts the plates back where the distribution left them and Redo re-lays the lattice,
        // byte for byte, on a manifest the validator still accepts.
        string composed = ManifestOf(document);
        Assert.True(document.Undo());
        Assert.NotEqual(composed, ManifestOf(document));
        Assert.Equal(300, LayerOf(document, staged.KeyedPlate).Transform.Center.X, 6);
        Assert.Equal(195, LayerOf(document, staged.KeyedPlate).Transform.Center.Y, 6);
        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.True(document.Redo());
        Assert.Equal(composed, ManifestOf(document));
        Assert.Equal(336, LayerOf(document, staged.KeyedPlate).Transform.Center.X, 6);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- the camera moves ----

    [Fact]
    public void TheFourTransitionsHandTheFrameOverInsideTheirOwnWindow()
    {
        var staged = BuildDeliveryStack();
        var document = staged.Document;
        int depth = KeyAndGrade(document, staged, staged.Steps);
        depth = LayOutLattice(document, staged, depth);

        Assert.True(TransitionPackLibrary.ApplyDipToColorTransition(
            document, staged.ShotA, staged.ShotB, transitionStartFrame: 20, durationFrames: 16));
        AssertOneStep(document, ++depth);
        Assert.True(TransitionPackLibrary.ApplyWhipPushTransition(
            document, staged.ShotA, staged.ShotB, transitionStartFrame: 60, durationFrames: 14, direction: "left"));
        AssertOneStep(document, ++depth);
        Assert.True(TransitionPackLibrary.ApplyZoomPunchTransition(
            document, staged.ShotA, staged.ShotB, transitionStartFrame: 120, durationFrames: 14, peakScale: 1.45));
        AssertOneStep(document, ++depth);
        Assert.True(TransitionPackLibrary.ApplyCrossDissolveTransition(
            document, staged.ShotA, staged.ShotB, transitionStartFrame: 180, durationFrames: 18));
        AssertOneStep(document, ++depth);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // Two shots, six plates, the dip card and the two seam adjustments the pack adds.
        var manifest = document.Snapshot.Manifest;
        Assert.Equal(12, manifest.Layers.Count);
        foreach (string operation in new[] { "SceneDipToColor", "SceneWhipPush", "SceneZoomPunch", "SceneCrossDissolve" })
            Assert.Single(document.HistoryStates, state => state.Operation == operation);

        // Both shots keep the whole timeline: a transition widens a clip, it never shortens one.
        var shotA = TrackOf(document, staged.ShotA);
        var shotB = TrackOf(document, staged.ShotB);
        Assert.Equal(0, shotA.InFrame);
        Assert.Equal(TimelineFrames, shotA.OutFrame);
        Assert.Equal(0, shotB.InFrame);
        Assert.Equal(TimelineFrames, shotB.OutFrame);

        // Dip to color: a canvas card rises, sits opaque on frame 28 and drains away on frame 35 while
        // the outgoing shot goes down into it and the incoming one waits behind it.
        var dipCard = Assert.Single(manifest.Layers, layer => layer.Name == "Scene Dip Color");
        var cardTrack = TrackOf(document, dipCard.Id);
        Assert.Equal(20, cardTrack.InFrame);
        Assert.Equal(36, cardTrack.OutFrame);
        var cardOpacity = Frames(document, dipCard.Id, AnimationProperty.Opacity);
        Assert.Equal(16, cardOpacity.Count);
        Assert.Equal(20, cardOpacity[0].Frame);
        Assert.Equal(35, cardOpacity[^1].Frame);
        Assert.Equal(0, AnimationEvaluator.Sample(cardOpacity, 20, -1), 9);
        Assert.Equal(1, AnimationEvaluator.Sample(cardOpacity, 28, -1), 9);
        Assert.Equal(0, AnimationEvaluator.Sample(cardOpacity, 35, -1), 9);
        var outgoingOpacity = Frames(document, staged.ShotA, AnimationProperty.Opacity);
        Assert.Equal(1, AnimationEvaluator.Sample(outgoingOpacity, 20, -1), 9);
        Assert.Equal(0, AnimationEvaluator.Sample(outgoingOpacity, 28, -1), 9);
        var incomingOpacity = Frames(document, staged.ShotB, AnimationProperty.Opacity);
        Assert.Equal(0, AnimationEvaluator.Sample(incomingOpacity, 27, -1), 9);
        Assert.Equal(1, AnimationEvaluator.Sample(incomingOpacity, 28, -1), 9);

        // Whip push: both plates ride one curve, so the outgoing shot's trailing edge clears the frame on
        // the last frame of the window and the incoming one lands exactly on its own rest pose.
        var outgoingX = Frames(document, staged.ShotA, AnimationProperty.PositionX);
        var incomingX = Frames(document, staged.ShotB, AnimationProperty.PositionX);
        Assert.Equal(60, outgoingX[0].Frame);
        Assert.Equal(73, outgoingX[^1].Frame);
        Assert.Equal(14, outgoingX.Count);
        Assert.Equal(960 - Width, AnimationEvaluator.Sample(outgoingX, 73, 0), 6);
        Assert.Equal(960 + Width, AnimationEvaluator.Sample(incomingX, 60, 0), 6);
        Assert.Equal(960, AnimationEvaluator.Sample(incomingX, 73, 0), 6);
        var whipBlur = Assert.Single(manifest.Layers, layer => layer.Name == "Scene Whip Motion Blur");
        Assert.Equal(AdjustmentKind.MotionBlur, whipBlur.Adjustment!.Kind);
        Assert.Equal(0, whipBlur.Adjustment.MotionAngle!.Value, 9);
        Assert.Equal(66, TrackOf(document, whipBlur.Id).InFrame);
        Assert.Equal(69, TrackOf(document, whipBlur.Id).OutFrame);

        // Zoom punch: both plates carry the same magnification on the punch frame, and the incoming one
        // settles back to its own framing while the outgoing stays punched.
        var outgoingScale = Frames(document, staged.ShotA, AnimationProperty.ScaleX);
        var incomingScale = Frames(document, staged.ShotB, AnimationProperty.ScaleX);
        Assert.Equal(1, AnimationEvaluator.Sample(outgoingScale, 120, 0), 9);
        Assert.Equal(1.45, AnimationEvaluator.Sample(outgoingScale, 127, 0), 9);
        Assert.Equal(1.45, AnimationEvaluator.Sample(outgoingScale, 133, 0), 9);
        Assert.Equal(1.45, AnimationEvaluator.Sample(incomingScale, 127, 0), 9);
        Assert.Equal(1, AnimationEvaluator.Sample(incomingScale, 133, 0), 9);
        var punchBlur = Assert.Single(manifest.Layers, layer => layer.Name == "Scene Zoom Punch Blur");
        Assert.Equal(AdjustmentKind.RadialZoomBlur, punchBlur.Adjustment!.Kind);
        var punchAmount = Frames(document, punchBlur.Id, AnimationProperty.EffectAmount);
        Assert.Equal(0, AnimationEvaluator.Sample(punchAmount, 126, -1), 9);
        Assert.Equal(32, AnimationEvaluator.Sample(punchAmount, 127, -1), 9);
        Assert.Equal(0, AnimationEvaluator.Sample(punchAmount, 128, -1), 9);

        // Cross dissolve: the outgoing loses exactly the weight the incoming gains, and the look the
        // zoom punch left on the outgoing plate is the scale the dissolve reads as its rest pose.
        var outOpacity = Frames(document, staged.ShotA, AnimationProperty.Opacity);
        var inOpacity = Frames(document, staged.ShotB, AnimationProperty.Opacity);
        Assert.Equal(1, AnimationEvaluator.Sample(outOpacity, 180, -1), 9);
        Assert.Equal(0, AnimationEvaluator.Sample(outOpacity, 197, -1), 9);
        Assert.Equal(0, AnimationEvaluator.Sample(inOpacity, 180, -1), 9);
        Assert.Equal(1, AnimationEvaluator.Sample(inOpacity, 197, -1), 9);
        Assert.Equal(1.45 * 1.06, AnimationEvaluator.Sample(outgoingScale, 197, 0), 6);
        Assert.Equal(1, AnimationEvaluator.Sample(incomingScale, 197, 0), 6);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The handover is visible: frame 400 is past every window, so the frame is the incoming shot.
        var handover = Render(document, 400);
        Assert.Equal((ShotBBlue.Red, ShotBBlue.Green, ShotBBlue.Blue, (byte)255), Pixel(handover, 5, 5));
        Assert.Equal((ShotBBlue.Red, ShotBBlue.Green, ShotBBlue.Blue, (byte)255), Pixel(handover, 100, 282));
    }

    // ---- cleanup and quantize on the camera curves ----

    [Fact]
    public void TheTransitionKeysSurviveCleanupQuantizeReverseAndStretch()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        Assert.True(document.SetAnimationSettings(StageFrames, Fps, loop: true));
        Guid shotB = AddPlate(document, "Shot B", SolidSurface(StageWidth, StageHeight, ShotBBlue));
        Guid shotA = AddPlate(document, "Shot A", SolidSurface(StageWidth, StageHeight, ShotARed));
        int depth = document.HistoryStates.Count;

        // A 30-frame punch keys both plates on every frame: two curves and an opacity each, 90 keys.
        Assert.True(TransitionPackLibrary.ApplyZoomPunchTransition(
            document, shotA, shotB, transitionStartFrame: 40, durationFrames: 30, peakScale: 1.45));
        AssertOneStep(document, ++depth);
        Assert.Equal(90, CountKeys(document, shotA));

        // Simplify drops the keys a straight line already covers. The scales and the opacity ramp sit
        // inside the default half-unit tolerance, so each collapses onto the two that anchor it.
        string beforeSimplify = ManifestOf(document);
        var simplified = KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(document, shotA);
        Assert.NotNull(simplified);
        Assert.True(simplified!.Changed);
        Assert.Equal(90, simplified.KeyframesBefore);
        Assert.Equal(6, simplified.KeyframesAfter);
        Assert.Equal(84, simplified.RemovedKeyframes);
        Assert.Equal(0, simplified.MovedKeyframes);
        Assert.Equal(2, Frames(document, shotA, AnimationProperty.ScaleX).Count);
        Assert.Equal(2, Frames(document, shotA, AnimationProperty.Opacity).Count);
        AssertOneStep(document, ++depth);
        AssertUndoesTo(document, "AnimationSimplifyKeyframes", beforeSimplify);

        // Quantize snaps both anchors onto the six-frame grid and moves nothing else.
        string beforeQuantize = ManifestOf(document);
        var quantized = KeyframeCleanupAndQuantizeLibrary.QuantizeKeyframesToGrid(document, shotA, gridStepFrames: 6);
        Assert.NotNull(quantized);
        Assert.Equal(6, quantized!.KeyframesBefore);
        Assert.Equal(6, quantized.KeyframesAfter);
        Assert.Equal(6, quantized.MovedKeyframes);
        Assert.Equal(new[] { 42, 72 }, Frames(document, shotA, AnimationProperty.ScaleX).Select(key => key.Frame));
        AssertOneStep(document, ++depth);
        AssertUndoesTo(document, "AnimationQuantizeKeyframes", beforeQuantize);

        // Reverse mirrors the keys of the whole segment: the frames stay, the poses swap ends.
        string beforeReverse = ManifestOf(document);
        var reversed = KeyframeCleanupAndQuantizeLibrary.ReverseKeyframeSegment(document, shotA, 42, 72);
        Assert.NotNull(reversed);
        Assert.Equal(6, reversed!.MovedKeyframes);
        var reversedScale = Frames(document, shotA, AnimationProperty.ScaleX);
        Assert.Equal(new[] { 42, 72 }, reversedScale.Select(key => key.Frame));
        Assert.Equal(1.45, reversedScale[0].Value, 9);
        Assert.Equal(1, reversedScale[^1].Value, 9);
        AssertOneStep(document, ++depth);
        AssertUndoesTo(document, "AnimationReverseKeyframes", beforeReverse);

        // Stretch halves every interval around frame zero: the two anchors become 21 and 36.
        string beforeStretch = ManifestOf(document);
        var stretched = KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, shotA, timeScale: .5);
        Assert.NotNull(stretched);
        Assert.Equal(6, stretched!.MovedKeyframes);
        Assert.Equal(new[] { 21, 36 }, Frames(document, shotA, AnimationProperty.ScaleX).Select(key => key.Frame));
        AssertOneStep(document, ++depth);
        AssertUndoesTo(document, "AnimationStretchKeyframes", beforeStretch);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // A hand-authored linear curve is the exact case the cleanup promises: five keys on one line
        // become the two that anchor it, the reverse is its own inverse, and the stretch halves them.
        Guid camera = AddPlate(document, "Camera Card", SolidSurface(300, 200, 214, 96, 64), 500, 260);
        depth++;
        for (int index = 0; index < 5; index++)
            Assert.True(document.SetAnimationKeys(camera, index * 6,
                new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = index * 100 }));
        depth += 5;

        var authored = KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(document, camera);
        Assert.NotNull(authored);
        Assert.Equal(5, authored!.KeyframesBefore);
        Assert.Equal(2, authored.KeyframesAfter);
        Assert.Equal(3, authored.RemovedKeyframes);
        var authoredKeys = Frames(document, camera, AnimationProperty.PositionX);
        Assert.Equal(new[] { 0, 24 }, authoredKeys.Select(key => key.Frame));
        Assert.Equal(new[] { 0d, 400d }, authoredKeys.Select(key => key.Value));
        AssertOneStep(document, ++depth);

        Assert.NotNull(KeyframeCleanupAndQuantizeLibrary.ReverseKeyframeSegment(document, camera, 0, 24));
        var flipped = Frames(document, camera, AnimationProperty.PositionX);
        Assert.Equal(new[] { 400d, 0d }, flipped.Select(key => key.Value));
        AssertOneStep(document, ++depth);
        Assert.NotNull(KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, camera, .5, anchorFrame: 0));
        Assert.Equal(new[] { 0, 12 }, Frames(document, camera, AnimationProperty.PositionX).Select(key => key.Frame));
        AssertOneStep(document, ++depth);
        Assert.Equal(depth, document.HistoryStates.Count);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- the table of contents ----

    [Fact]
    public void TheFinishedTimelineBecomesAChapterListBothPlatformsRead()
    {
        var document = EditorDocument.Create(Width, Height);
        Assert.True(document.SetAnimationSettings(TimelineFrames, Fps, loop: false));
        Guid actOne = AddPlate(document, "Act One", SolidSurface(StageWidth, StageHeight, 220, 120, 60), 320, 180);
        Guid actTwo = AddPlate(document, "Act Two", SolidSurface(StageWidth, StageHeight, 60, 140, 200), 320, 180);
        Guid actThree = AddPlate(document, "Act Three", SolidSurface(StageWidth, StageHeight, 120, 190, 90), 320, 180);
        Assert.True(document.SetAnimationClip(actOne, 0, 720));
        Assert.True(document.SetAnimationClip(actTwo, 720, 1800));
        Assert.True(document.SetAnimationClip(actThree, 1800, TimelineFrames));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // Detection reads the cuts off the timeline: three contiguous acts that cover frame zero through
        // the last frame, named after the layer that opens each one.
        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(document.Snapshot);
        Assert.Equal(3, chapters.Count);
        Assert.Equal(new ChapterMarker(0, 720, "Act One"), chapters[0]);
        Assert.Equal(new ChapterMarker(720, 1800, "Act Two"), chapters[1]);
        Assert.Equal(new ChapterMarker(1800, TimelineFrames, "Act Three"), chapters[2]);
        Assert.True(chapters.Count >= ChapterMarkerAndTocLibrary.YouTubeMinimumChapters);
        Assert.All(chapters, chapter => Assert.True(chapter.IsTimed));
        Assert.All(chapters, chapter =>
            Assert.True(chapter.DurationFrames >= ChapterMarkerAndTocLibrary.YouTubeMinimumChapterSeconds * Fps,
                "A chapter is shorter than the ten seconds YouTube needs before it shows the list."));
        for (int index = 1; index < chapters.Count; index++)
            Assert.Equal(chapters[index - 1].EndFrame, chapters[index].StartFrame);

        // The description a creator pastes under the video, and the read back that proves the list is a
        // projection of the timeline rather than a text file with its own life.
        string list = ChapterMarkerAndTocLibrary.FormatYouTubeChapters(chapters, Fps);
        Assert.Equal("00:00 Act One\r\n00:12 Act Two\r\n00:30 Act Three\r\n", list);
        var pasted = ChapterMarkerAndTocLibrary.ParseYouTubeChapters(list, Fps, TimelineFrames);
        Assert.Equal(chapters, pasted);
        Assert.Equal("00:12", ChapterMarkerAndTocLibrary.FormatTimestamp(720, Fps));
        Assert.Equal("00:30", ChapterMarkerAndTocLibrary.FormatTimestamp(1800, Fps));
        Assert.Equal("01:02:03", ChapterMarkerAndTocLibrary.FormatTimestamp(3_723 * Fps, Fps));

        // The FFmpeg document carries the header, the project title, the millisecond time base and the
        // same two cut points the platforms print.
        string metadata = ChapterMarkerAndTocLibrary.FormatFfmpegMetadata(chapters, Fps, "Waves 21 to 23");
        Assert.StartsWith(";FFMETADATA1\r\ntitle=Waves 21 to 23\r\n", metadata);
        Assert.Equal(3, CountOccurrences(metadata, "[CHAPTER]\r\n"));
        Assert.Equal(3, CountOccurrences(metadata, "TIMEBASE=1/1000\r\n"));
        Assert.Contains("START=0\r\nEND=12000\r\n", metadata);
        Assert.Contains("START=12000\r\nEND=30000\r\n", metadata);
        Assert.Contains("START=30000\r\nEND=60000\r\n", metadata);
        Assert.EndsWith("title=Act Three\r\n", metadata);

        // A title holding the characters FFmpeg's own reader treats specially survives the escape.
        IReadOnlyList<ChapterMarker> special = [new(0, 48, "A = B; C # D \\ E")];
        Assert.Contains("title=A \\= B\\; C \\# D \\\\ E\r\n",
            ChapterMarkerAndTocLibrary.FormatFfmpegMetadata(special, 24));

        // A minimum longer than every act folds the whole timeline into one chapter that still covers it.
        var folded = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(document.Snapshot, minChapterFrames: 2000);
        var only = Assert.Single(folded);
        Assert.Equal(0, only.StartFrame);
        Assert.Equal(TimelineFrames, only.EndFrame);
        Assert.Equal("Act One", only.Title);
        Assert.Equal(TimelineFrames, only.DurationFrames);
    }

    // ---- the platform audit ----

    [Fact]
    public void TheDeliveryPassesItsPlatformAuditAndBuildsTheEncoderCommand()
    {
        var staged = BuildDeliveryStack();
        var document = staged.Document;
        int depth = KeyAndGrade(document, staged, staged.Steps);
        LayOutLattice(document, staged, depth);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The delivered scene is a clean YouTube 1080p60 upload: the exact canvas, the exact cadence
        // and a one-minute run well inside the platform's ceiling.
        var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(document.Snapshot, YouTube1080p60);
        Assert.True(report.IsCompliant);
        Assert.Equal(0, report.ErrorCount);
        Assert.Equal(0, report.WarningCount);
        Assert.Empty(report.Issues);
        Assert.Equal(YouTube1080p60, report.PresetId);
        Assert.Equal(Width, report.Width);
        Assert.Equal(Height, report.Height);
        Assert.Equal(Fps, report.FramesPerSecond!.Value);
        Assert.Equal(TimelineFrames / (double)Fps, report.DurationSeconds!.Value, 9);
        Assert.Equal("16:9", report.AspectRatio);
        Assert.Contains("meets the preset", report.Summary);

        // The same delivery is not a Reel: the shape, the canvas and the cadence are each named, and every
        // one of them blocks the delivery with a concrete fix.
        var vertical = SocialMediaExportPresetLibrary.AuditProjectForPreset(document.Snapshot, InstagramReels);
        Assert.False(vertical.IsCompliant);
        Assert.Equal(3, vertical.ErrorCount);
        Assert.Contains(vertical.Issues, issue => issue.Area == SocialComplianceArea.AspectRatio);
        Assert.Contains(vertical.Issues, issue => issue.Area == SocialComplianceArea.Resolution);
        Assert.Contains(vertical.Issues, issue => issue.Area == SocialComplianceArea.FrameRate);
        Assert.DoesNotContain(vertical.Issues, issue => issue.Area == SocialComplianceArea.Duration);
        Assert.All(vertical.Issues, issue => Assert.True(issue.IsBlocking));
        Assert.Equal(3, vertical.Recommendations.Count);
        Assert.Equal("9:16", SocialMediaExportPresetLibrary.GetPreset(InstagramReels).AspectRatio);

        // A still has no rate or length to audit, so the two unknowns are advice rather than a blocker,
        // and the canvas it shares with the delivery still passes.
        var still = SocialMediaExportPresetLibrary.AuditProjectForPreset(
            EditorDocument.Create(Width, Height).Snapshot, YouTube1080p60);
        Assert.True(still.IsCompliant);
        Assert.Equal(0, still.ErrorCount);
        Assert.Equal(1, still.WarningCount);
        Assert.Null(still.FramesPerSecond);
        Assert.Null(still.DurationSeconds);
        Assert.Single(still.Issues, issue => issue.Area == SocialComplianceArea.Timeline);

        // The command the preset renders: one encoder, the preset's own bitrate, level and keyframe
        // interval, the audio muxed as the second input and the output last.
        string audio = @"C:\delivery\waves-21-23.wav";
        string output = @"C:\delivery\waves-21-23.mp4";
        var software = SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset(
            YouTube1080p60, "pipe:0", audio, output);
        Assert.Equal("libx264", ArgumentAfter(software, "-c:v"));
        Assert.Equal("12000k", ArgumentAfter(software, "-b:v"));
        Assert.Equal("18000k", ArgumentAfter(software, "-maxrate"));
        Assert.Equal("24000k", ArgumentAfter(software, "-bufsize"));
        Assert.Equal("120", ArgumentAfter(software, "-g"));
        Assert.Equal("high", ArgumentAfter(software, "-profile:v"));
        Assert.Equal("4.2", ArgumentAfter(software, "-level"));
        Assert.Equal("yuv420p", ArgumentAfter(software, "-pix_fmt"));
        Assert.Equal("aac", ArgumentAfter(software, "-c:a"));
        Assert.Equal("384k", ArgumentAfter(software, "-b:a"));
        Assert.Equal("48000", ArgumentAfter(software, "-ar"));
        Assert.Equal("2", ArgumentAfter(software, "-ac"));
        Assert.Contains("-shortest", software);
        Assert.Equal(output, software[^1]);
        string filter = ArgumentAfter(software, "-vf");
        Assert.StartsWith("scale=1920:1080:force_original_aspect_ratio=decrease", filter);
        Assert.Contains("pad=1920:1080:", filter);
        Assert.EndsWith("setsar=1,fps=60", filter);

        // The hardware switch states NVENC and never pretends to fall back, and the command is
        // deterministic: the same request produces the same argument list.
        var hardware = SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset(
            YouTube1080p60, "pipe:0", audio, output, preferHardwareEncoder: true);
        Assert.Equal("h264_nvenc", ArgumentAfter(hardware, "-c:v"));
        Assert.Equal("p6", ArgumentAfter(hardware, "-preset"));
        Assert.Equal("vbr", ArgumentAfter(hardware, "-rc"));
        Assert.Equal(software, SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset(
            YouTube1080p60, "pipe:0", audio, output));
    }

    // ---- the waveform and the cut points it finds ----

    [Fact]
    public void TheWaveformSilencesBecomeTheThreeChapterBoundaries()
    {
        // A four-second cue: a one-second tone, a half-second pause, a half-second tone, a three-quarter
        // second pause, a three-quarter second tone and a half-second tail. Every edge is arithmetic.
        float[] cue = CueWithThreePauses();
        Assert.Equal(4 * SampleRate, cue.Length);

        // The envelope partitions the cue: forty-eight columns of four thousand samples, the pauses at
        // columns twelve through seventeen and every column of a pause exactly silent.
        var envelope = AudioWaveformEnvelopeLibrary.ExtractWaveformEnvelope(cue, channels: 1, bucketCount: 48);
        Assert.Equal(48, envelope.Length);
        Assert.True(envelope[11].Peak > .4f);
        Assert.Equal(0, envelope[12].Peak);
        Assert.Equal(0, envelope[17].Peak);
        Assert.True(envelope[18].Peak > .4f);
        Assert.All(envelope, bucket => Assert.InRange(bucket.Peak, 0f, .51f));

        // Silence: the three pauses, exact to the frame at the delivery's own rate, and their edges are
        // where the three acts have to be cut.
        var pauses = AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(cue, channels: 1, SampleRate, fps: Fps);
        Assert.Equal(3, pauses.Length);
        AssertSilence(pauses[0], startSeconds: 1, endSeconds: 1.5, startFrame: 60, endFrame: 90);
        AssertSilence(pauses[1], startSeconds: 2, endSeconds: 2.75, startFrame: 120, endFrame: 165);
        AssertSilence(pauses[2], startSeconds: 3.5, endSeconds: 4, startFrame: 210, endFrame: 240);
        Assert.Equal(StageFrames, pauses[^1].EndFrame);

        // Loudness: the cue's peak is the tone's amplitude, its average is that weighted by the duty
        // cycle, and nothing in it reaches full scale.
        var loudness = AudioWaveformEnvelopeLibrary.AnalyzeLoudness(cue, channels: 1, SampleRate);
        Assert.Equal(4 * SampleRate, loudness.Frames);
        Assert.Equal(4, loudness.DurationSeconds, 9);
        Assert.Equal(.5, loudness.Peak, 6);
        Assert.InRange(loudness.Rms, .25, .28);
        Assert.InRange(loudness.PeakDbfs, -6.1, -5.95);
        Assert.False(loudness.HasClipping);
        Assert.Equal(0, loudness.ClippedSampleCount);
        Assert.InRange(loudness.DynamicRangeDb, 5.3, 5.7);

        // The same cue through the file path: 16-bit PCM, a decoder that reads it back sample for
        // sample, and an analysis that agrees with the in-memory one on every edge.
        string folder = TempFolder("audio");
        try
        {
            string wav = Path.Combine(folder, "waves-21-23.wav");
            AudioDuckingAndFadeLibrary.WriteWav(wav, cue, channels: 1, sampleRate: SampleRate);
            var reloaded = AudioDuckingAndFadeLibrary.ReadWav(wav);
            Assert.Equal(1, reloaded.Channels);
            Assert.Equal(SampleRate, reloaded.SampleRate);
            Assert.Equal(cue.Length, reloaded.Samples.Length);
            for (int index = 0; index < cue.Length; index++)
                Assert.InRange(Math.Abs(reloaded.Samples[index] - cue[index]), 0, 4e-5);

            var analyzed = AudioWaveformEnvelopeLibrary.AnalyzeWaveform(wav, bucketCount: 48, fps: Fps);
            Assert.Equal(48, analyzed.Envelope.Length);
            Assert.Equal(3, analyzed.SilenceIntervals.Length);
            for (int index = 0; index < 3; index++)
                Assert.Equal((pauses[index].StartFrame, pauses[index].EndFrame),
                    (analyzed.SilenceIntervals[index].StartFrame, analyzed.SilenceIntervals[index].EndFrame));
            Assert.Equal(loudness.Frames, analyzed.Loudness.Frames);
            // The file overload of the envelope agrees with the in-memory one on the silence columns and
            // holds the requested column count, so drawing a waveform never needs the raw cue.
            var fromFile = AudioWaveformEnvelopeLibrary.ExtractWaveformEnvelope(wav, bucketCount: 48);
            Assert.Equal(48, fromFile.Length);
            Assert.Equal(0, fromFile[12].Peak);
            Assert.Equal(0, fromFile[17].Peak);
            Assert.InRange(fromFile[11].Peak, .49f, .51f);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }

        // The pause edges are the act boundaries: the detector cuts the timeline exactly where the cue
        // goes quiet, and the chapter engine names the three sections that result.
        var document = EditorDocument.Create(StageWidth, StageHeight);
        Assert.True(document.SetAnimationSettings(StageFrames, Fps, loop: false));
        Guid actOne = AddPlate(document, "Act One", SolidSurface(640, 360, 220, 120, 60), 320, 180);
        Guid actTwo = AddPlate(document, "Act Two", SolidSurface(640, 360, 60, 140, 200), 320, 180);
        Guid actThree = AddPlate(document, "Act Three", SolidSurface(640, 360, 120, 190, 90), 320, 180);
        Assert.True(document.SetAnimationClip(actOne, 0, pauses[0].EndFrame));
        Assert.True(document.SetAnimationClip(actTwo, pauses[0].EndFrame, pauses[1].EndFrame));
        Assert.True(document.SetAnimationClip(actThree, pauses[1].EndFrame, pauses[2].EndFrame));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(document.Snapshot);
        Assert.Equal(3, chapters.Count);
        Assert.Equal(new[] { 0, pauses[0].EndFrame, pauses[1].EndFrame },
            chapters.Select(chapter => chapter.StartFrame));
        Assert.Equal(new[] { "Act One", "Act Two", "Act Three" },
            chapters.Select(chapter => chapter.Title));
        Assert.Equal(StageFrames, chapters[^1].EndFrame);

        // The clock rounds to the nearest second, so the pasted list reads back within half a second of
        // the frame the audio put each cut on rather than exactly on it.
        string list = ChapterMarkerAndTocLibrary.FormatYouTubeChapters(chapters, Fps);
        Assert.Equal("00:00 Act One\r\n00:02 Act Two\r\n00:03 Act Three\r\n", list);
        var pasted = ChapterMarkerAndTocLibrary.ParseYouTubeChapters(list, Fps, StageFrames);
        Assert.Equal(3, pasted.Count);
        for (int index = 0; index < 3; index++)
        {
            Assert.InRange(pasted[index].StartFrame, chapters[index].StartFrame - Fps / 2,
                chapters[index].StartFrame + Fps / 2);
            Assert.Equal(chapters[index].Title, pasted[index].Title);
        }
    }

    // ---- the whole train, backwards and forwards ----

    [Fact]
    public void TheWholeReleaseTrainUndoesToItsFirstFrameAndRedoesBack()
    {
        var staged = BuildDeliveryStack();
        var document = staged.Document;
        int depth = KeyAndGrade(document, staged, staged.Steps);
        depth = LayOutLattice(document, staged, depth);

        // The four camera moves land on the lattices the layout just wrote, each as one named step.
        Assert.True(TransitionPackLibrary.ApplyDipToColorTransition(document, staged.ShotA, staged.ShotB, 20, 16));
        AssertOneStep(document, ++depth);
        Assert.True(TransitionPackLibrary.ApplyWhipPushTransition(document, staged.ShotA, staged.ShotB, 60, 14));
        AssertOneStep(document, ++depth);
        Assert.True(TransitionPackLibrary.ApplyZoomPunchTransition(document, staged.ShotA, staged.ShotB, 120, 14));
        AssertOneStep(document, ++depth);
        Assert.True(TransitionPackLibrary.ApplyCrossDissolveTransition(document, staged.ShotA, staged.ShotB, 180, 18));
        AssertOneStep(document, ++depth);

        // The cleanup rewrites the keys those transitions wrote, and the quantize snaps them.
        var simplified = KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(document, staged.ShotA);
        Assert.NotNull(simplified);
        Assert.True(simplified!.Changed);
        AssertOneStep(document, ++depth);
        var quantized = KeyframeCleanupAndQuantizeLibrary.QuantizeKeyframesToGrid(document, staged.ShotA, 6);
        Assert.NotNull(quantized);
        Assert.True(quantized!.MovedKeyframes > 0);
        AssertOneStep(document, ++depth);
        foreach (var property in Enum.GetValues<AnimationProperty>())
            Assert.All(Frames(document, staged.ShotA, property), key => Assert.Equal(0, key.Frame % 6));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The finished project is chaptered, audited and measured without one more byte moving. Every
        // shot runs the whole timeline, so the only cut is the dip's card twenty frames in, and that
        // boundary folds away under the default half-second minimum instead of naming a chapter of its own.
        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(document.Snapshot);
        var whole = Assert.Single(chapters);
        Assert.Equal(0, whole.StartFrame);
        Assert.Equal(TimelineFrames, whole.EndFrame);
        Assert.Equal("Shot A", whole.Title);
        var unfolded = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(document.Snapshot, minChapterFrames: 0);
        Assert.Equal(2, unfolded.Count);
        Assert.Equal(20, unfolded[1].StartFrame);
        Assert.Equal(TimelineFrames, unfolded[1].EndFrame);
        Assert.Equal("Scene Dip Color", unfolded[1].Title);
        var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(document.Snapshot, YouTube1080p60);
        Assert.True(report.IsCompliant);
        var cue = CueWithThreePauses();
        var silence = AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(cue, channels: 1, SampleRate);
        Assert.Equal(3, silence.Length);
        Assert.All(silence, pause => Assert.InRange(pause.EndFrame, 1, TimelineFrames));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The frame the whole train composites is the incoming shot with the keyed plate over it.
        var composed = Render(document, 400);
        Assert.Equal((ShotBBlue.Red, ShotBBlue.Green, ShotBBlue.Blue, (byte)255), Pixel(composed, 5, 5));
        AssertPixelNear((Skin.Red, Skin.Green, Skin.Blue, (byte)255), Pixel(composed, 560, 282));

        string finalManifest = ManifestOf(document);
        var finalPixels = CapturePixels(document);
        int finalSteps = document.HistoryStates.Count;
        Assert.Equal(depth, finalSteps);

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
        Assert.Equal(staged.InitialPixels.Count, document.Snapshot.Images.Count);
        foreach (var pair in staged.InitialPixels)
        {
            Assert.True(document.Snapshot.Images.TryGetValue(pair.Key, out var restored),
                "The first frame lost a raster on the way back.");
            Assert.Equal(pair.Value, restored!.Pixels);
        }
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // Redo the whole train: the manifest, every raster and the composited frame come back exactly.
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
        Assert.Equal(finalPixels.Count, document.Snapshot.Images.Count);
        foreach (var pair in finalPixels)
            Assert.Equal(pair.Value, document.Snapshot.Images[pair.Key].Pixels);
        Assert.Equal((ShotBBlue.Red, ShotBBlue.Green, ShotBBlue.Blue, (byte)255), Pixel(Render(document, 400), 5, 5));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // Every engine left exactly one named step on the stack.
        var operations = document.HistoryStates.Select(state => state.Operation).ToList();
        foreach (string operation in new[]
        {
            "ChromaKey", "ColorMatch", "AlignLayers", "DistributeLayers", "ArrangeLayersInGrid",
            "SceneDipToColor", "SceneWhipPush", "SceneZoomPunch", "SceneCrossDissolve",
            "AnimationSimplifyKeyframes", "AnimationQuantizeKeyframes",
        })
            Assert.Single(operations, name => name == operation);
        Assert.All(document.HistoryStates, state => Assert.False(string.IsNullOrWhiteSpace(state.Operation)));

        // The stack is symmetric: the same walk back and forward again lands on the same bytes.
        while (document.CanUndo) Assert.True(document.Undo());
        Assert.Equal(staged.InitialManifest, ManifestOf(document));
        while (document.CanRedo) Assert.True(document.Redo());
        Assert.Equal(finalManifest, ManifestOf(document));
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- fixtures ----

    /// <summary>
    /// One 1920 x 1080, one-minute delivery with its rasters and ids: a warm shot over a cool one, the
    /// studio plate to key, the reference look, the cool shot to grade and the three cards the lattice
    /// distributes. Nothing here is a wave-library call yet; the returned step count is the depth the
    /// first library edit is asserted against.
    /// </summary>
    private static StagedDelivery BuildDeliveryStack()
    {
        var document = EditorDocument.Create(Width, Height);
        string initialManifest = ManifestOf(document);
        var initialPixels = CapturePixels(document);

        var background = document.Snapshot.Manifest.Layers[0];
        Assert.True(document.FillPixels(background.Id, 12, 14, 20));
        Assert.True(document.SetAnimationSettings(TimelineFrames, Fps, loop: true));
        int depth = document.HistoryStates.Count;

        // The shots are full-frame and the warm one is imported last, so it starts on top and every
        // overlay imports above it. That is the stacking order a delivery has.
        Guid shotB = AddPlate(document, "Shot B", SolidSurface(Width, Height, ShotBBlue));
        AssertOneStep(document, ++depth);
        Guid shotA = AddPlate(document, "Shot A", SolidSurface(Width, Height, ShotARed));
        AssertOneStep(document, ++depth);

        Guid keyed = AddPlate(document, "Studio Green Plate", KeyedStudioPlate(480, 270), 60, 60);
        AssertOneStep(document, ++depth);
        Guid reference = AddPlate(document, "Reference Warm Look", Ramp(480, 270, WarmFrom, WarmTo), 700, 400);
        AssertOneStep(document, ++depth);
        Guid graded = AddPlate(document, "Cool Delivery Shot", Ramp(480, 270, CoolFrom, CoolTo), 1400, 600);
        AssertOneStep(document, ++depth);

        Guid cardNorth = AddPlate(document, "Card North", SolidSurface(300, 200, 214, 96, 64), 100, 300);
        AssertOneStep(document, ++depth);
        Guid cardMiddle = AddPlate(document, "Card Middle", SolidSurface(300, 200, 64, 150, 210), 700, 450);
        AssertOneStep(document, ++depth);
        Guid cardSouth = AddPlate(document, "Card South", SolidSurface(300, 200, 236, 196, 72), 1600, 200);
        AssertOneStep(document, ++depth);

        return new StagedDelivery(document, shotA, shotB, keyed, reference, graded,
            [keyed, reference, graded, cardNorth, cardMiddle, cardSouth],
            [cardNorth, cardMiddle, cardSouth], initialManifest, initialPixels, depth);
    }

    /// <summary>
    /// The two wave-library calls the delivery is built on: the key that cuts the cyclorama and the
    /// transfer that gives the cool shot the reference's palette. Each is proven to publish one step.
    /// </summary>
    private static int KeyAndGrade(EditorDocument document, StagedDelivery staged, int depth)
    {
        Assert.NotNull(ChromaKeyAndDespillLibrary.ApplyChromaKeyToLayer(
            document, staged.KeyedPlate, ChromaKeyOptions.GreenScreen()));
        AssertOneStep(document, ++depth);
        Assert.NotNull(ColorMatchTransferLibrary.ApplyColorMatchToLayer(
            document, staged.GradedPlate, staged.ReferencePlate));
        AssertOneStep(document, ++depth);
        return depth;
    }

    /// <summary>
    /// The three layout gestures over the staged scene, in the order a creator performs them: the cards
    /// are aligned, distributed, and the six plates are laid out on the canvas grid.
    /// </summary>
    private static int LayOutLattice(EditorDocument document, StagedDelivery staged, int depth)
    {
        Assert.True(LayerAlignmentAndDistributeLibrary.AlignLayers(document, staged.Cards, "top",
            relativeToCanvas: true, marginPx: 24));
        AssertOneStep(document, ++depth);
        Assert.True(LayerAlignmentAndDistributeLibrary.DistributeLayers(document, staged.Cards, horizontal: true));
        AssertOneStep(document, ++depth);
        Assert.True(LayerAlignmentAndDistributeLibrary.ArrangeLayersInGrid(document, staged.Lattice, columns: 3));
        AssertOneStep(document, ++depth);
        return depth;
    }

    /// <summary>An opaque plate of one color, the way a layer's pixels are stored.</summary>
    private static Surface SolidSurface(int width, int height, byte red, byte green, byte blue) =>
        SolidSurface(width, height, (red, green, blue));

    /// <summary>An opaque plate of one color, the way a layer's pixels are stored.</summary>
    private static Surface SolidSurface(int width, int height, (byte Red, byte Green, byte Blue) color)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                int at = row + x * 4;
                surface.Pixels[at] = color.Red;
                surface.Pixels[at + 1] = color.Green;
                surface.Pixels[at + 2] = color.Blue;
                surface.Pixels[at + 3] = 255;
            }
        }
        return surface;
    }

    /// <summary>
    /// The studio plate: the cyclorama fills the left half of the frame and skin the right half, so the
    /// key's classification is a count rather than a guess.
    /// </summary>
    private static Surface KeyedStudioPlate(int width, int height)
    {
        var surface = new Surface(width, height);
        int split = width / 2;
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                var color = x < split ? ScreenGreen : Skin;
                int at = row + x * 4;
                surface.Pixels[at] = color.Red;
                surface.Pixels[at + 1] = color.Green;
                surface.Pixels[at + 2] = color.Blue;
                surface.Pixels[at + 3] = 255;
            }
        }
        return surface;
    }

    /// <summary>A plate ramped from one color at its top to another at its bottom, so a mean is a value.</summary>
    private static Surface Ramp(int width, int height,
        (int Red, int Green, int Blue) from, (int Red, int Green, int Blue) to)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            double amount = height > 1 ? y / (double)(height - 1) : 0;
            byte red = (byte)Math.Round(from.Red + (to.Red - from.Red) * amount, MidpointRounding.AwayFromZero);
            byte green = (byte)Math.Round(from.Green + (to.Green - from.Green) * amount, MidpointRounding.AwayFromZero);
            byte blue = (byte)Math.Round(from.Blue + (to.Blue - from.Blue) * amount, MidpointRounding.AwayFromZero);
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                int at = row + x * 4;
                surface.Pixels[at] = red;
                surface.Pixels[at + 1] = green;
                surface.Pixels[at + 2] = blue;
                surface.Pixels[at + 3] = 255;
            }
        }
        return surface;
    }

    /// <summary>Imports one plate and places its top-left corner, then hands back its id.</summary>
    private static Guid AddPlate(EditorDocument document, string name, Surface image,
        double x = 0, double y = 0)
    {
        var layer = document.ImportImage(image, name);
        layer.Transform = new LayerTransform
        {
            Origin = new PointD(x, y),
            Size = new SizeD(image.Width, image.Height),
        };
        return layer.Id;
    }

    /// <summary>
    /// Four seconds of mono audio at the delivery's rate: three 1 kHz tone bursts separated by pauses of
    /// half, three quarters and half a second, so the silence edges are arithmetic rather than a take.
    /// </summary>
    private static float[] CueWithThreePauses()
    {
        var samples = new float[4 * SampleRate];
        WriteTone(samples, startFrame: 0, frames: SampleRate);
        WriteTone(samples, startFrame: (int)(1.5 * SampleRate), frames: SampleRate / 2);
        WriteTone(samples, startFrame: (int)(2.75 * SampleRate), frames: (int)(.75 * SampleRate));
        return samples;
    }

    /// <summary>One cosine burst starting on its peak, so a splice is never a zero crossing.</summary>
    private static void WriteTone(float[] samples, int startFrame, int frames)
    {
        for (int frame = 0; frame < frames; frame++)
            samples[startFrame + frame] = (float)(.5 * Math.Cos(2 * Math.PI * 1000 * frame / SampleRate));
    }

    /// <summary>Proves one library call published exactly one history step, and that the step is named.</summary>
    private static void AssertOneStep(EditorDocument document, int expectedDepth)
    {
        Assert.Equal(expectedDepth, document.HistoryStates.Count);
        Assert.False(string.IsNullOrWhiteSpace(document.HistoryStates[^1].Operation),
            "A library published an undo step with no operation name.");
    }

    /// <summary>
    /// Proves the step just published is the named operation, that one Undo restores the manifest it was
    /// published over, and that one Redo puts the edited manifest back.
    /// </summary>
    private static void AssertUndoesTo(EditorDocument document, string operation, string beforeManifest)
    {
        Assert.Equal(operation, document.HistoryStates.Single(state => state.IsCurrent).Operation);
        string afterManifest = ManifestOf(document);
        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.True(document.Undo(), $"{operation} should undo.");
        Assert.Equal(beforeManifest, ManifestOf(document));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.True(document.Redo(), $"{operation} should redo.");
        Assert.Equal(afterManifest, ManifestOf(document));
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    /// <summary>Asserts one detected pause against the times and frames the cue's own arithmetic predicts.</summary>
    private static void AssertSilence(SilenceInterval pause,
        double startSeconds, double endSeconds, int startFrame, int endFrame)
    {
        Assert.Equal(startSeconds, pause.StartSeconds, 6);
        Assert.Equal(endSeconds, pause.EndSeconds, 6);
        Assert.Equal(startFrame, pause.StartFrame);
        Assert.Equal(endFrame, pause.EndFrame);
        Assert.Equal(endSeconds - startSeconds, pause.DurationSeconds, 6);
        Assert.Equal(endFrame - startFrame, pause.DurationFrames);
    }

    /// <summary>Every key one layer's track holds, over every animatable property.</summary>
    private static int CountKeys(EditorDocument document, Guid layerId)
    {
        var track = TrackOf(document, layerId);
        int total = 0;
        foreach (var property in Enum.GetValues<AnimationProperty>()) total += track.Keys(property).Count;
        return total;
    }

    private static int CountOccurrences(string text, string token)
    {
        int total = 0;
        for (int index = text.IndexOf(token, StringComparison.Ordinal);
             index >= 0;
             index = text.IndexOf(token, index + token.Length, StringComparison.Ordinal))
            total++;
        return total;
    }

    /// <summary>The value after a flag in an argument list, or a failure naming the missing flag.</summary>
    private static string ArgumentAfter(IReadOnlyList<string> arguments, string flag)
    {
        for (int index = 0; index < arguments.Count - 1; index++)
            if (string.Equals(arguments[index], flag, StringComparison.Ordinal)) return arguments[index + 1];
        throw new InvalidOperationException($"The generated command has no value after {flag}.");
    }

    /// <summary>One composited frame of a project, at the project's own size.</summary>
    private static Surface Render(EditorDocument document, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(document.Snapshot, frame)).Render();

    private static (byte Red, byte Green, byte Blue, byte Alpha) Pixel(Surface surface, int x, int y)
    {
        int at = y * surface.Stride + x * 4;
        return (surface.Pixels[at], surface.Pixels[at + 1], surface.Pixels[at + 2], surface.Pixels[at + 3]);
    }

    /// <summary>
    /// Asserts a composited pixel matches a flat source color within the resampler's own rounding: a
    /// scaled plate is read through a quantized reconstruction kernel, so a flat field may land a couple
    /// of code values off even though nothing blended with it.
    /// </summary>
    private static void AssertPixelNear((byte Red, byte Green, byte Blue, byte Alpha) expected,
        (byte Red, byte Green, byte Blue, byte Alpha) actual, int tolerance = 3)
    {
        Assert.InRange(actual.Red, Math.Max(0, expected.Red - tolerance), Math.Min(255, expected.Red + tolerance));
        Assert.InRange(actual.Green, Math.Max(0, expected.Green - tolerance), Math.Min(255, expected.Green + tolerance));
        Assert.InRange(actual.Blue, Math.Max(0, expected.Blue - tolerance), Math.Min(255, expected.Blue + tolerance));
        Assert.Equal(expected.Alpha, actual.Alpha);
    }

    private static LayerAnimationTrack TrackOf(EditorDocument document, Guid layerId) =>
        (document.Snapshot.Manifest.Timeline
            ?? throw new InvalidOperationException("The document should carry a timeline by now."))
        .Tracks.Single(track => track.LayerId == layerId);

    private static List<AnimationKeyframe> Frames(EditorDocument document, Guid layerId, AnimationProperty property) =>
        TrackOf(document, layerId).Keys(property);

    private static ProjectLayerRecord LayerOf(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Layers.Single(layer => layer.Id == layerId);

    private static Dictionary<Guid, byte[]> CapturePixels(EditorDocument document) =>
        document.Snapshot.Images.ToDictionary(pair => pair.Key, pair => (byte[])pair.Value.Pixels.Clone());

    /// <summary>A fresh folder next to the test assembly, which is always writable for the runner.</summary>
    private static string TempFolder(string name) =>
        Path.Combine(AppContext.BaseDirectory, "all-libraries-v4", name + "-" + Guid.NewGuid().ToString("N"));

    private static string ManifestOf(EditorDocument document) => ManifestJson.Serialize(document.Snapshot.Manifest);

    /// <summary>The staged delivery, plus the baseline and depth an assertion needs to walk it back.</summary>
    private sealed record StagedDelivery(
        EditorDocument Document,
        Guid ShotA,
        Guid ShotB,
        Guid KeyedPlate,
        Guid ReferencePlate,
        Guid GradedPlate,
        Guid[] Lattice,
        Guid[] Cards,
        string InitialManifest,
        IReadOnlyDictionary<Guid, byte[]> InitialPixels,
        int Steps);
}
