using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The keyframe cleanup and quantize library: the four batch rewrites checked for the arithmetic they
/// promise — simplify really does drop only the keys a straight line already covers and leaves the
/// curve it keeps inside the tolerance, quantize really does land on its grid and merge what collides,
/// reverse is its own inverse around the window's center, and stretch multiplies intervals exactly —
/// then the document contract around them: one Undo per call, a manifest that still validates, a clip
/// window and every key value left alone, and every malformed or locked request refused with the
/// project untouched.
/// </summary>
public sealed class KeyframeCleanupAndQuantizeLibraryTests
{
    private const int StageWidth = 640, StageHeight = 360;
    private const int Fps = 24;
    private const int DurationFrames = 120;

    // ---- simplify ----

    [Fact]
    public void SimplifyDropsOnlyTheKeysAStraightLineCovers()
    {
        var document = Stage(out var layerId);
        Key(document, layerId, AnimationProperty.PositionX, 0, 0);
        Key(document, layerId, AnimationProperty.PositionX, 6, 50);
        Key(document, layerId, AnimationProperty.PositionX, 12, 100);
        Key(document, layerId, AnimationProperty.PositionX, 18, 150);
        Key(document, layerId, AnimationProperty.PositionX, 24, 200);
        double[] original = Sampled(document, layerId, AnimationProperty.PositionX, 0, 24);
        Guid history = document.CurrentHistoryId;

        var result = KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(document, layerId);

        Assert.NotNull(result);
        var edit = result!;
        // Five evenly spaced keys on one line become the two that anchor it.
        Assert.Equal(5, edit.KeyframesBefore);
        Assert.Equal(2, edit.KeyframesAfter);
        Assert.Equal(3, edit.RemovedKeyframes);
        Assert.Equal(0, edit.MovedKeyframes);
        Assert.True(edit.Changed);
        Assert.NotEqual(history, document.CurrentHistoryId);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var keys = Keys(document, layerId, AnimationProperty.PositionX);
        Assert.Equal(new[] { 0, 24 }, keys.Select(key => key.Frame));
        Assert.Equal(new[] { 0d, 200d }, keys.Select(key => key.Value));
        // Nothing the viewer sees moved: the surviving chord carries the same values frame by frame.
        double[] cleaned = Sampled(document, layerId, AnimationProperty.PositionX, 0, 24);
        for (int frame = 0; frame < original.Length; frame++) Assert.Equal(original[frame], cleaned[frame], 9);

        // One history step, and it restores every dropped key.
        Assert.True(document.Undo());
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(5, Keys(document, layerId, AnimationProperty.PositionX).Count);
    }

    [Fact]
    public void SimplifyKeepsTheShapeOfACurveAndHonorsItsTolerance()
    {
        var document = Stage(out var layerId);
        // A triangle: the chord between its ends covers nothing, so no key may go at the default
        // tolerance even though the keys are evenly spaced.
        Key(document, layerId, AnimationProperty.PositionX, 0, 0);
        Key(document, layerId, AnimationProperty.PositionX, 12, 0);
        Key(document, layerId, AnimationProperty.PositionX, 24, 200);
        Guid history = document.CurrentHistoryId;

        var kept = KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(document, layerId);

        Assert.NotNull(kept);
        var untouched = kept!;
        Assert.Equal(3, untouched.KeyframesBefore);
        Assert.Equal(0, untouched.RemovedKeyframes);
        Assert.False(untouched.Changed);
        // A request that found nothing to do succeeds without publishing a history step.
        Assert.Equal(history, document.CurrentHistoryId);

        // The apex is 100 units off the chord, so the tolerance decides it: 99 is not enough, 100 is.
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(document, layerId, tolerance: -1));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(document, layerId, tolerance: double.NaN));
        var strict = KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(document, layerId, tolerance: 99);
        Assert.NotNull(strict);
        Assert.Equal(0, strict!.RemovedKeyframes);

        double[] original = Sampled(document, layerId, AnimationProperty.PositionX, 0, 24);
        var loose = KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(document, layerId, tolerance: 100);
        Assert.NotNull(loose);
        var pruned = loose!;
        Assert.Equal(1, pruned.RemovedKeyframes);
        Assert.Equal(2, pruned.KeyframesAfter);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The curve it kept is inside the tolerance it was given, on every frame.
        double[] cleaned = Sampled(document, layerId, AnimationProperty.PositionX, 0, 24);
        for (int frame = 0; frame < original.Length; frame++)
            Assert.True(Math.Abs(cleaned[frame] - original[frame]) <= 100 + 1e-9,
                $"frame {frame} drifted {Math.Abs(cleaned[frame] - original[frame]):0.###} beyond the 100 tolerance");
    }

    [Fact]
    public void ASteppedKeyIsNeverSimplifiedAway()
    {
        // The same three values, first with interpolated keys and then with a hold in the middle: only
        // the interpolated middle key sits on the chord and is redundant.
        var linear = Stage(out var linearLayer);
        Key(linear, linearLayer, AnimationProperty.PositionX, 0, 0);
        Key(linear, linearLayer, AnimationProperty.PositionX, 6, 50);
        Key(linear, linearLayer, AnimationProperty.PositionX, 12, 100);
        var linearResult = KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(linear, linearLayer);
        Assert.NotNull(linearResult);
        var linearEdit = linearResult!;
        Assert.Equal(1, linearEdit.RemovedKeyframes);
        Assert.Equal(2, linearEdit.KeyframesAfter);

        var stepped = Stage(out var steppedLayer);
        Key(stepped, steppedLayer, AnimationProperty.PositionX, 0, 0);
        Key(stepped, steppedLayer, AnimationProperty.PositionX, 6, 50, interpolation: "hold");
        Key(stepped, steppedLayer, AnimationProperty.PositionX, 12, 100);
        Guid history = stepped.CurrentHistoryId;
        var steppedResult = KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(stepped, steppedLayer);

        Assert.NotNull(steppedResult);
        var steppedEdit = steppedResult!;
        // A hold is a discontinuity, not a sample: it anchors both runs it separates.
        Assert.Equal(0, steppedEdit.RemovedKeyframes);
        Assert.False(steppedEdit.Changed);
        Assert.Equal(history, stepped.CurrentHistoryId);
        var keys = Keys(stepped, steppedLayer, AnimationProperty.PositionX);
        Assert.Equal(3, keys.Count);
        Assert.Equal("hold", keys[1].Interpolation);
    }

    [Fact]
    public void SimplifyLeavesOtherPropertiesAndEveryValueAlone()
    {
        var document = Stage(out var layerId);
        Key(document, layerId, AnimationProperty.PositionX, 0, 0);
        Key(document, layerId, AnimationProperty.PositionX, 6, 50);
        Key(document, layerId, AnimationProperty.PositionX, 12, 100);
        Key(document, layerId, AnimationProperty.Opacity, 0, 1);
        Key(document, layerId, AnimationProperty.Opacity, 6, 0);
        Key(document, layerId, AnimationProperty.Opacity, 12, 1);

        Assert.NotNull(KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(document, layerId));

        Assert.Equal(2, Keys(document, layerId, AnimationProperty.PositionX).Count);
        // The opacity curve turns twice, so simplification has nothing to take from it.
        var opacity = Keys(document, layerId, AnimationProperty.Opacity);
        Assert.Equal(new[] { 0, 6, 12 }, opacity.Select(key => key.Frame));
        Assert.Equal(new[] { 1d, 0d, 1d }, opacity.Select(key => key.Value));
        Assert.All(opacity, key => Assert.Equal("linear", key.Interpolation));
    }

    // ---- quantize ----

    [Fact]
    public void QuantizeSnapsToTheGridAndMergesTheKeysThatCollide()
    {
        var document = Stage(out var layerId);
        Key(document, layerId, AnimationProperty.PositionY, 2, 10);
        Key(document, layerId, AnimationProperty.PositionY, 11, 20);
        Key(document, layerId, AnimationProperty.PositionY, 13, 30);
        Key(document, layerId, AnimationProperty.PositionY, 23, 40);
        var before = Track(document, layerId);

        var result = KeyframeCleanupAndQuantizeLibrary.QuantizeKeyframesToGrid(document, layerId, 12);

        Assert.NotNull(result);
        var edit = result!;
        Assert.Equal(4, edit.KeyframesBefore);
        Assert.Equal(3, edit.KeyframesAfter);
        // Frames 11 and 13 both round to 12; the later pose is the one that instant shows.
        Assert.Equal(1, edit.RemovedKeyframes);
        Assert.Equal(3, edit.MovedKeyframes);
        Assert.True(edit.Changed);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var keys = Keys(document, layerId, AnimationProperty.PositionY);
        Assert.Equal(new[] { 0, 12, 24 }, keys.Select(key => key.Frame));
        Assert.Equal(new[] { 10d, 30d, 40d }, keys.Select(key => key.Value));
        // The clip window and the timeline itself are not part of a quantization.
        var after = Track(document, layerId);
        Assert.Equal(before.InFrame, after.InFrame);
        Assert.Equal(before.OutFrame, after.OutFrame);
        Assert.Equal(DurationFrames, document.Snapshot.Manifest.Timeline!.DurationFrames);
        Assert.Equal(Fps, document.Snapshot.Manifest.Timeline!.FramesPerSecond);
    }

    [Fact]
    public void QuantizeMovesTheGridByItsOffsetAndStopsAtTheLastFrame()
    {
        var document = Stage(out var layerId);
        Key(document, layerId, AnimationProperty.PositionY, 2, 10);
        Key(document, layerId, AnimationProperty.PositionY, 11, 20);
        Key(document, layerId, AnimationProperty.PositionY, 13, 30);
        Key(document, layerId, AnimationProperty.PositionY, 23, 40);

        // A phase of five puts the grid on frames 5, 17, 29 — the same step, moved onto a downbeat.
        Assert.NotNull(KeyframeCleanupAndQuantizeLibrary.QuantizeKeyframesToGrid(document, layerId, 12, offsetFrames: 5));
        var offset = Keys(document, layerId, AnimationProperty.PositionY);
        Assert.Equal(new[] { 5, 17, 29 }, offset.Select(key => key.Frame));
        Assert.Equal(new[] { 10d, 30d, 40d }, offset.Select(key => key.Value));

        // A key that would round onto the frame past the end is pulled back onto the last one the
        // timeline can hold: a quantization is a nudge, never a deletion.
        var edge = Stage(out var edgeLayer);
        Key(edge, edgeLayer, AnimationProperty.PositionY, 118, 5);
        Assert.NotNull(KeyframeCleanupAndQuantizeLibrary.QuantizeKeyframesToGrid(edge, edgeLayer, 12));
        Assert.Equal(new[] { DurationFrames - 1 },
            Keys(edge, edgeLayer, AnimationProperty.PositionY).Select(key => key.Frame));
        ProjectValidator.Validate(edge.Snapshot.Manifest);
    }

    [Fact]
    public void QuantizeIsANoOpWhenTheKeysAreAlreadyOnTheGrid()
    {
        var document = Stage(out var layerId);
        Key(document, layerId, AnimationProperty.PositionY, 0, 10);
        Key(document, layerId, AnimationProperty.PositionY, 12, 20);
        Key(document, layerId, AnimationProperty.PositionY, 24, 30);
        Guid history = document.CurrentHistoryId;

        var result = KeyframeCleanupAndQuantizeLibrary.QuantizeKeyframesToGrid(document, layerId, 12);

        Assert.NotNull(result);
        var edit = result!;
        Assert.Equal(0, edit.MovedKeyframes);
        Assert.Equal(0, edit.RemovedKeyframes);
        Assert.False(edit.Changed);
        Assert.Equal(history, document.CurrentHistoryId);
    }

    // ---- reverse ----

    [Fact]
    public void ReverseMirrorsTheWindowAndIsItsOwnInverse()
    {
        var document = Stage(out var layerId);
        for (int index = 0; index <= 4; index++)
            Key(document, layerId, AnimationProperty.PositionX, index * 6, index * 10);

        var result = KeyframeCleanupAndQuantizeLibrary.ReverseKeyframeSegment(document, layerId, 0, 24);

        Assert.NotNull(result);
        var edit = result!;
        Assert.Equal(5, edit.KeyframesBefore);
        Assert.Equal(5, edit.KeyframesAfter);
        Assert.Equal(0, edit.RemovedKeyframes);
        // The key on the exact center of the window cannot move; the other four swap ends.
        Assert.Equal(4, edit.MovedKeyframes);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var keys = Keys(document, layerId, AnimationProperty.PositionX);
        Assert.Equal(new[] { 0, 6, 12, 18, 24 }, keys.Select(key => key.Frame));
        Assert.Equal(new[] { 40d, 30d, 20d, 10d, 0d }, keys.Select(key => key.Value));

        // The mapping is its own inverse, so reversing the same window restores the original keys.
        Assert.NotNull(KeyframeCleanupAndQuantizeLibrary.ReverseKeyframeSegment(document, layerId, 0, 24));
        var restored = Keys(document, layerId, AnimationProperty.PositionX);
        Assert.Equal(new[] { 0, 6, 12, 18, 24 }, restored.Select(key => key.Frame));
        Assert.Equal(new[] { 0d, 10d, 20d, 30d, 40d }, restored.Select(key => key.Value));
    }

    [Fact]
    public void ReverseLeavesTheFramesOutsideTheWindowAlone()
    {
        var document = Stage(out var layerId);
        Key(document, layerId, AnimationProperty.PositionX, 0, 0, interpolation: "smooth");
        for (int index = 1; index <= 4; index++)
            Key(document, layerId, AnimationProperty.PositionX, index * 6, index * 10);

        Assert.NotNull(KeyframeCleanupAndQuantizeLibrary.ReverseKeyframeSegment(document, layerId, 6, 18));

        var keys = Keys(document, layerId, AnimationProperty.PositionX);
        Assert.Equal(new[] { 0, 6, 12, 18, 24 }, keys.Select(key => key.Frame));
        // Only the mirrored run moves; the keys at 0 and 24 keep their values and their interpolation.
        Assert.Equal(new[] { 0d, 30d, 20d, 10d, 40d }, keys.Select(key => key.Value));
        Assert.Equal("smooth", keys[0].Interpolation);
        Assert.Equal("linear", keys[^1].Interpolation);
    }

    [Fact]
    public void ReverseRefusesAWindowItCannotMirror()
    {
        var document = Stage(out var layerId);
        for (int index = 0; index <= 4; index++)
            Key(document, layerId, AnimationProperty.PositionX, index * 6, index * 10);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        Assert.Null(KeyframeCleanupAndQuantizeLibrary.ReverseKeyframeSegment(document, layerId, -1, 24));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.ReverseKeyframeSegment(document, layerId, 12, 12));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.ReverseKeyframeSegment(document, layerId, 18, 6));
        // The last frame of the timeline is exclusive, so a window that reaches it is refused rather
        // than silently shortened.
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.ReverseKeyframeSegment(document, layerId, 0, DurationFrames));
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(history, document.CurrentHistoryId);
    }

    // ---- stretch ----

    [Fact]
    public void StretchMultipliesEveryIntervalAroundItsAnchor()
    {
        var document = Stage(out var layerId);
        Key(document, layerId, AnimationProperty.PositionX, 10, 0);
        Key(document, layerId, AnimationProperty.PositionX, 20, 10);
        Key(document, layerId, AnimationProperty.PositionX, 30, 20);

        var result = KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layerId, 2, anchorFrame: 20);

        Assert.NotNull(result);
        var edit = result!;
        Assert.Equal(3, edit.KeyframesBefore);
        Assert.Equal(3, edit.KeyframesAfter);
        Assert.Equal(2, edit.MovedKeyframes);
        Assert.True(edit.Changed);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var keys = Keys(document, layerId, AnimationProperty.PositionX);
        // The anchored pose holds at 20 and the ten-frame intervals become twenty: 10 → 0, 30 → 40.
        Assert.Equal(new[] { 0, 20, 40 }, keys.Select(key => key.Frame));
        Assert.Equal(new[] { 0d, 10d, 20d }, keys.Select(key => key.Value));

        // Squeezing is the same arithmetic the other way. A timeline that already holds the squeezed
        // keys has the room for them.
        var roomy = Stage(out var roomyLayer);
        Key(roomy, roomyLayer, AnimationProperty.PositionX, 0, 0);
        Key(roomy, roomyLayer, AnimationProperty.PositionX, 20, 10);
        Key(roomy, roomyLayer, AnimationProperty.PositionX, 40, 20);
        Assert.NotNull(KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(roomy, roomyLayer, 0.5, anchorFrame: 0));
        Assert.Equal(new[] { 0, 10, 20 },
            Keys(roomy, roomyLayer, AnimationProperty.PositionX).Select(key => key.Frame));

        // A factor of one is a success that publishes nothing.
        Guid history = document.CurrentHistoryId;
        var unchanged = KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layerId, 1, anchorFrame: 20);
        Assert.NotNull(unchanged);
        Assert.False(unchanged!.Changed);
        Assert.Equal(history, document.CurrentHistoryId);
    }

    [Fact]
    public void StretchMergesTheKeysThatCollapseOntoOneFrame()
    {
        var document = Stage(out var layerId);
        Key(document, layerId, AnimationProperty.PositionY, 0, 0);
        Key(document, layerId, AnimationProperty.PositionY, 1, 10);
        Key(document, layerId, AnimationProperty.PositionY, 2, 20);
        Key(document, layerId, AnimationProperty.PositionY, 3, 30);

        // An eighth of frames 1, 2 and 3 is 0.125, 0.25 and 0.375, which all round back onto the
        // anchored key at frame zero.
        var result = KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layerId, 0.125, anchorFrame: 0);

        Assert.NotNull(result);
        var edit = result!;
        Assert.Equal(3, edit.RemovedKeyframes);
        var keys = Keys(document, layerId, AnimationProperty.PositionY);
        // The later pose wins the frame they all rounded onto.
        Assert.Equal(new[] { 0 }, keys.Select(key => key.Frame));
        Assert.Equal(new[] { 30d }, keys.Select(key => key.Value));
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void StretchRefusesAFactorThatWouldPushAKeyOffTheTimeline()
    {
        var document = Stage(out var layerId);
        Key(document, layerId, AnimationProperty.PositionX, 0, 0);
        Key(document, layerId, AnimationProperty.PositionX, 30, 100);
        Key(document, layerId, AnimationProperty.PositionX, 59, 200);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        // 59 frames at four times speed is frame 236, past the last frame of a 120-frame timeline.
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layerId, 4, anchorFrame: 0));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layerId, 2.5, anchorFrame: 0));
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(history, document.CurrentHistoryId);

        // Twice the timing still fits — 59 becomes 118 — and squeezing is exact too.
        Assert.NotNull(KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layerId, 2, anchorFrame: 0));
        Assert.Equal(new[] { 0, 60, 118 },
            Keys(document, layerId, AnimationProperty.PositionX).Select(key => key.Frame));
        Assert.NotNull(KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layerId, 0.125, anchorFrame: 0));
        Assert.Equal(new[] { 0, 8, 15 },
            Keys(document, layerId, AnimationProperty.PositionX).Select(key => key.Frame));
    }

    // ---- document contract ----

    [Fact]
    public void EveryBatchIsExactlyOneUndo()
    {
        AssertBatch("simplify",
            static (document, layer) => KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(document, layer),
            static (document, layer) =>
            {
                Key(document, layer, AnimationProperty.PositionX, 0, 0);
                Key(document, layer, AnimationProperty.PositionX, 6, 50);
                Key(document, layer, AnimationProperty.PositionX, 12, 100);
            });
        AssertBatch("quantize",
            static (document, layer) => KeyframeCleanupAndQuantizeLibrary.QuantizeKeyframesToGrid(document, layer, 12),
            static (document, layer) =>
            {
                for (int index = 0; index < 4; index++)
                    Key(document, layer, AnimationProperty.PositionY, index * 3 + 1, index * 10);
            });
        AssertBatch("reverse",
            static (document, layer) => KeyframeCleanupAndQuantizeLibrary.ReverseKeyframeSegment(document, layer, 0, 24),
            static (document, layer) =>
            {
                for (int index = 0; index <= 4; index++)
                    Key(document, layer, AnimationProperty.PositionX, index * 6, index * 10);
            });
        AssertBatch("stretch",
            static (document, layer) => KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layer, 2, 0),
            static (document, layer) =>
            {
                for (int index = 0; index <= 3; index++)
                    Key(document, layer, AnimationProperty.ScaleX, index * 6, 1 + index * .25);
            });
    }

    [Fact]
    public void IllegalRequestsAreRefusedWithoutTouchingTheDocument()
    {
        var document = Stage(out var layerId);
        Key(document, layerId, AnimationProperty.PositionX, 0, 0);
        Key(document, layerId, AnimationProperty.PositionX, 6, 50);
        Key(document, layerId, AnimationProperty.PositionX, 12, 100);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        // A missing document is a programming error, not a refusal.
        Assert.Throws<ArgumentNullException>(() => KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(null!, layerId));
        Assert.Throws<ArgumentNullException>(() => KeyframeCleanupAndQuantizeLibrary.QuantizeKeyframesToGrid(null!, layerId, 12));
        Assert.Throws<ArgumentNullException>(() => KeyframeCleanupAndQuantizeLibrary.ReverseKeyframeSegment(null!, layerId, 0, 12));
        Assert.Throws<ArgumentNullException>(() => KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(null!, layerId, 2));

        // An unknown layer is never a batch, and neither is an undefined grid, anchor or factor.
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(document, Guid.Empty));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(document, Guid.NewGuid()));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.QuantizeKeyframesToGrid(document, Guid.NewGuid(), 12));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.QuantizeKeyframesToGrid(document, layerId, 0));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.QuantizeKeyframesToGrid(document, layerId, -12));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.QuantizeKeyframesToGrid(document, layerId, ProjectTimeline.MaxFrames + 1));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layerId, 0));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layerId, double.NaN));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layerId, double.PositiveInfinity));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layerId,
            KeyframeCleanupAndQuantizeLibrary.MaxTimeScale + .5));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layerId,
            KeyframeCleanupAndQuantizeLibrary.MinTimeScale / 2));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layerId, 2, anchorFrame: -1));

        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(history, document.CurrentHistoryId);

        // A layer locked for position edits refuses every batch, the rule the editor's own keyframe
        // editing applies.
        Assert.True(document.SetLayerLocks(layerId, LayerLocks.Position));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(document, layerId));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.QuantizeKeyframesToGrid(document, layerId, 12));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.ReverseKeyframeSegment(document, layerId, 0, 12));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layerId, 2));
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.True(document.SetLayerLocks(layerId, LayerLocks.None));

        // A layer that was never animated has no track to clean up, and a project with no timeline has
        // nothing to address at all.
        var unwritten = Stage(out var unwrittenLayer);
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(unwritten, unwrittenLayer));
        var untimed = EditorDocument.Create(StageWidth, StageHeight);
        var untimedLayer = untimed.Snapshot.Manifest.Layers[0].Id;
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(untimed, untimedLayer));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.QuantizeKeyframesToGrid(untimed, untimedLayer, 12));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.ReverseKeyframeSegment(untimed, untimedLayer, 0, 12));
        Assert.Null(KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(untimed, untimedLayer, 2));
    }

    // ---- fixtures ----

    /// <summary>A 640 x 360 document with a 120-frame, 24 fps timeline and one animatable layer.</summary>
    private static EditorDocument Stage(out Guid layerId)
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        layerId = document.Snapshot.Manifest.Layers[0].Id;
        Assert.True(document.SetAnimationSettings(DurationFrames, Fps, true));
        return document;
    }

    /// <summary>Writes one key on one property, committing it as its own history step.</summary>
    private static void Key(EditorDocument document, Guid layerId, AnimationProperty property, int frame,
        double value, string interpolation = "linear") =>
        Assert.True(document.SetAnimationKeys(layerId, frame,
            new Dictionary<AnimationProperty, double> { [property] = value }, interpolation));

    private static LayerAnimationTrack Track(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Timeline?.Tracks.SingleOrDefault(track => track.LayerId == layerId)
        ?? throw new InvalidOperationException("The batch should have left a track.");

    private static List<AnimationKeyframe> Keys(EditorDocument document, Guid layerId, AnimationProperty property) =>
        Track(document, layerId).Keys(property);

    /// <summary>The curve a property evaluates to on every frame of a window.</summary>
    private static double[] Sampled(EditorDocument document, Guid layerId, AnimationProperty property,
        int firstFrame, int lastFrame)
    {
        var keys = Keys(document, layerId, property);
        return Enumerable.Range(firstFrame, lastFrame - firstFrame + 1)
            .Select(frame => AnimationEvaluator.Sample(keys, frame, keys[0].Value))
            .ToArray();
    }

    /// <summary>
    /// Applies one batch, proves it changed the keys and still validates, then proves one Undo
    /// restores the manifest byte for byte.
    /// </summary>
    private static void AssertBatch(string name,
        Func<EditorDocument, Guid, KeyframeCleanupAndQuantizeLibrary.KeyframeEditResult?> apply,
        Action<EditorDocument, Guid> prepare)
    {
        var document = Stage(out var layerId);
        prepare(document, layerId);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        var result = apply(document, layerId);
        Assert.NotNull(result);
        Assert.True(result!.Changed, $"the {name} batch should have changed the keys");
        Assert.NotEqual(history, document.CurrentHistoryId);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        Assert.True(document.Undo(), $"the {name} batch should undo");
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }
}
