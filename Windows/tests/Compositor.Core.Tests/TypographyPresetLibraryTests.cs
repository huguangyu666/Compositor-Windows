using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

public sealed class TypographyPresetLibraryTests
{
    private const int Width = 640;
    private const int Height = 360;

    // --- Lower third ---

    [Fact]
    public void LowerThirdCreatesTitleAndSubtitleThatSlideAndFadeInOneUndoStep()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var title = TypographyPresetLibrary.ApplyLowerThird(doc, "  Jane Doe  ", "  Chief Engineer  ",
            startFrame: 12, durationFrames: 60);

        Assert.NotNull(title);
        var titleLayer = title!;
        Assert.Equal("Jane Doe", titleLayer.Text?.Content);
        Assert.Equal(layersBefore + 2, doc.Snapshot.Manifest.Layers.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        var subtitle = Assert.Single(doc.Snapshot.Manifest.Layers, layer => layer.Text?.Content == "Chief Engineer");
        var titleTrack = Track(doc, titleLayer.Id);
        var subtitleTrack = Track(doc, subtitle.Id);
        Assert.Equal(12, titleTrack.InFrame);
        Assert.Equal(72, titleTrack.OutFrame);
        Assert.Equal(12, subtitleTrack.InFrame);
        Assert.Equal(72, subtitleTrack.OutFrame);
        Assert.Equal(3, titleTrack.PositionX.Count);
        Assert.True(AnimationEvaluator.Sample(titleTrack.PositionX, 12, 0) <
            AnimationEvaluator.Sample(titleTrack.PositionX, 72 - 12, 0));
        Assert.Equal(1.0, AnimationEvaluator.Sample(titleTrack.Opacity, 12, 1), 6);
        Assert.Equal(0.0, AnimationEvaluator.Sample(titleTrack.Opacity, 71, 1), 6);

        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void LowerThirdWithoutSubtitleCreatesOnlyTheTitleLayer()
    {
        var doc = Document();
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var title = TypographyPresetLibrary.ApplyLowerThird(doc, "NORA VALE", "   ",
            startFrame: 3, durationFrames: 45);

        Assert.NotNull(title);
        Assert.Equal(layersBefore + 1, doc.Snapshot.Manifest.Layers.Count);
        Assert.Single(doc.Snapshot.Manifest.Layers, layer => layer.Text is not null);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void LowerThirdBlankOrInvalidRequestsDoNotMutateOrPushHistory()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        Assert.Null(TypographyPresetLibrary.ApplyLowerThird(doc, "   ", "Chief Engineer"));
        Assert.Null(TypographyPresetLibrary.ApplyLowerThird(doc, "Jane Doe", "Chief Engineer", startFrame: -1));
        Assert.Null(TypographyPresetLibrary.ApplyLowerThird(doc, "Jane Doe", null, durationFrames: 0));

        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(history, doc.CurrentHistoryId);
        Assert.Equal(layersBefore, doc.Snapshot.Manifest.Layers.Count);
        Assert.False(doc.CanUndo);
        Assert.False(doc.CanRedo);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    // --- Comic action callout ---

    [Fact]
    public void ComicCalloutSlamRotationShakeAndClippedInkOutlineCommitTogether()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;
        var accent = new AdjustmentColor(0.92, 0.08, 0.05);

        var callout = TypographyPresetLibrary.ApplyComicActionCallout(doc, "BOOM!", impactFrame: 10,
            durationFrames: 36, accentColor: accent);

        Assert.NotNull(callout);
        var calloutLayer = callout!;
        Assert.Equal("BOOM!", calloutLayer.Text?.Content);
        Assert.Equal(layersBefore + 2, doc.Snapshot.Manifest.Layers.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        var track = Track(doc, calloutLayer.Id);
        Assert.Equal(10, track.InFrame);
        Assert.Equal(46, track.OutFrame);
        Assert.Equal(new[] { 10, 11, 14 }, track.ScaleX.Select(key => key.Frame).ToArray());
        Assert.Equal(2.4, track.ScaleX[0].Value, 6);
        Assert.Equal(0.94, track.ScaleX[1].Value, 6);
        Assert.Equal(1.0, track.ScaleX[2].Value, 6);
        Assert.Equal(2, track.Rotation.Count);
        Assert.True(Math.Abs(AnimationEvaluator.Sample(track.Rotation, 10, 0)) > 10);

        Assert.NotNull(track.MotionEffects?.Shake);
        var shake = track.MotionEffects!.Shake!;
        Assert.True(shake.AmplitudeX > 0 && shake.AmplitudeY > 0);
        Assert.NotEqual(0u, shake.Seed);

        var ink = Assert.Single(doc.Snapshot.Manifest.Layers, layer => layer.Adjustment?.Kind == AdjustmentKind.InkOutline);
        var inkAdjustment = ink.Adjustment!;
        Assert.Equal(AdjustmentKind.InkOutline, inkAdjustment.Kind);
        Assert.Equal(calloutLayer.Id, ink.MaskSourceId);
        Assert.Equal(10, Track(doc, ink.Id).InFrame);
        Assert.Equal(46, Track(doc, ink.Id).OutFrame);
        var settings = inkAdjustment.InkOutlineSettings!;
        Assert.True(settings.Thickness > 0);
        Assert.True(settings.OuterOnly);
        Assert.Equal(0.92, settings.Color.Red, 6);
        Assert.Equal(0.08, settings.Color.Green, 6);
        Assert.Equal(0.05, settings.Color.Blue, 6);

        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void ComicCalloutBlankOrInvalidRequestsDoNotMutate()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;

        Assert.Null(TypographyPresetLibrary.ApplyComicActionCallout(doc, "  "));
        Assert.Null(TypographyPresetLibrary.ApplyComicActionCallout(doc, "POW!", impactFrame: -3));
        Assert.Null(TypographyPresetLibrary.ApplyComicActionCallout(doc, "POW!", durationFrames: 0));

        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(history, doc.CurrentHistoryId);
        Assert.False(doc.CanUndo);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    // --- Typewriter title ---

    [Fact]
    public void TypewriterTitleSnapsInDriftsOverTheTypingWindowThenHolds()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var title = TypographyPresetLibrary.ApplyTypewriterTitle(doc, "AURORA", startFrame: 5, framesPerChar: 3);

        Assert.NotNull(title);
        var titleLayer = title!;
        Assert.Equal("AURORA", titleLayer.Text?.Content);
        Assert.Equal(layersBefore + 1, doc.Snapshot.Manifest.Layers.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        int typingEnd = 5 + "AURORA".Length * 3;
        var track = Track(doc, titleLayer.Id);
        Assert.Equal(5, track.InFrame);
        Assert.True(track.OutFrame > typingEnd, "The title must hold after the typing window.");
        Assert.Equal(0.0, AnimationEvaluator.Sample(track.Opacity, 5, 1), 6);
        Assert.Equal(1.0, AnimationEvaluator.Sample(track.Opacity, 6, 0), 6);
        Assert.Equal(2, track.PositionX.Count);
        Assert.Equal(typingEnd, track.PositionX[^1].Frame);
        Assert.True(AnimationEvaluator.Sample(track.PositionX, 5, 0) <
            AnimationEvaluator.Sample(track.PositionX, typingEnd, 0));
        Assert.Equal(AnimationEvaluator.Sample(track.PositionX, typingEnd, 0),
            AnimationEvaluator.Sample(track.PositionX, track.OutFrame - 1, 0), 6);

        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void TypewriterTitleBlankOrInvalidRequestsDoNotMutate()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;

        Assert.Null(TypographyPresetLibrary.ApplyTypewriterTitle(doc, " \t "));
        Assert.Null(TypographyPresetLibrary.ApplyTypewriterTitle(doc, "AURORA", framesPerChar: 0));
        Assert.Null(TypographyPresetLibrary.ApplyTypewriterTitle(doc, "AURORA", startFrame: -1));

        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(history, doc.CurrentHistoryId);
        Assert.False(doc.CanUndo);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    // --- Word-pop captions ---

    [Fact]
    public void WordPopCaptionsCreateOneClippedPopPerCueInOneUndoStep()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;
        (int Frame, string Word)[] cues = [(10, "ONE"), (24, "TWO"), (38, "THREE")];

        var created = TypographyPresetLibrary.ApplyWordPopCaptions(doc, cues, holdFrames: 14);

        Assert.Equal(3, created.Count);
        Assert.Equal(layersBefore + 3, doc.Snapshot.Manifest.Layers.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        var one = Assert.Single(created, layer => layer.Text?.Content == "ONE");
        var two = Assert.Single(created, layer => layer.Text?.Content == "TWO");
        var three = Assert.Single(created, layer => layer.Text?.Content == "THREE");
        var oneTrack = Track(doc, one.Id);
        var twoTrack = Track(doc, two.Id);
        var threeTrack = Track(doc, three.Id);
        Assert.Equal(10, oneTrack.InFrame);
        Assert.Equal(24, oneTrack.OutFrame);
        Assert.Equal(24, twoTrack.InFrame);
        Assert.Equal(38, twoTrack.OutFrame);
        Assert.Equal(38, threeTrack.InFrame);
        Assert.Equal(52, threeTrack.OutFrame);
        Assert.Equal(new[] { 1.35, 1.0 }, oneTrack.ScaleX.Select(key => key.Value).ToArray());
        Assert.Equal(new[] { 10, 12 }, oneTrack.ScaleX.Select(key => key.Frame).ToArray());
        Assert.Equal(new[] { 1.35, 1.0 }, oneTrack.ScaleY.Select(key => key.Value).ToArray());

        var atSecondCue = AnimationEvaluator.Evaluate(doc.Snapshot, 24);
        Assert.False(atSecondCue.Manifest.Layers.Single(layer => layer.Id == one.Id).IsVisible);
        Assert.True(atSecondCue.Manifest.Layers.Single(layer => layer.Id == two.Id).IsVisible);

        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void WordPopSkipsBlankAndOutOfRangeCuesAndEmptyInputDoesNotMutate()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        Assert.Empty(TypographyPresetLibrary.ApplyWordPopCaptions(doc, []));
        Assert.Empty(TypographyPresetLibrary.ApplyWordPopCaptions(doc, [(1, "   "), (2, "")]));
        Assert.Empty(TypographyPresetLibrary.ApplyWordPopCaptions(doc, [(0, "POW")], holdFrames: 0));
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(history, doc.CurrentHistoryId);

        var created = TypographyPresetLibrary.ApplyWordPopCaptions(doc,
            [(5, "  "), (-2, "NEGATIVE"), (10, "KEEP"), (ProjectTimeline.MaxFrames, "TOO LATE")]);

        var kept = Assert.Single(created);
        Assert.Equal("KEEP", kept.Text?.Content);
        Assert.Equal(layersBefore + 1, doc.Snapshot.Manifest.Layers.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(10, Track(doc, kept.Id).InFrame);
        Assert.Equal(24, Track(doc, kept.Id).OutFrame);

        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    // --- Shared helpers ---

    private static EditorDocument Document() => EditorDocument.Create(Width, Height);

    private static LayerAnimationTrack Track(EditorDocument doc, Guid layerId) =>
        doc.Snapshot.Manifest.Timeline!.Tracks.Single(track => track.LayerId == layerId);

    private static void AssertSingleUndoRestores(EditorDocument doc, string before, Guid history, int layersBefore)
    {
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.CanUndo);

        Assert.True(doc.Undo());

        Assert.Equal(history, doc.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(layersBefore, doc.Snapshot.Manifest.Layers.Count);
        Assert.False(doc.CanUndo);
    }
}
