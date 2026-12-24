using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The motion-path bake: the exact anchors a quadratic arc starts and ends on, the bow it takes away
/// from its chord, the headings <c>orientAlongPath</c> derives from the tangent (including the
/// continuous turn of a loop), the closed endpoints of an orbit and a figure-eight, the clip and
/// timeline a path grows, one undo step per call, and refusals that never touch the document or the
/// history.
/// </summary>
public sealed class MotionPathArcLibraryTests
{
    // A 640 x 360 stage leaves room for every curve's extremes without leaving the canvas in a way
    // that matters: the library only cares about the timeline's position ceiling.
    private const int StageWidth = 640, StageHeight = 360;

    private const int StartFrame = 10, EndFrame = 50;

    // 41 sampled frames for a 10..50 window, so t = 0, 1/4, 1/2, 3/4 and 1 fall on exact frames.
    private const int SampleFrames = EndFrame - StartFrame + 1;

    private const double ArcStartX = 100, ArcStartY = 300, ArcControlX = 400, ArcControlY = 100;
    private const double ArcEndX = 700, ArcEndY = 300;

    private const double OrbitCenterX = 320, OrbitCenterY = 180, OrbitRadiusX = 200, OrbitRadiusY = 100;

    private const double EightCenterX = 320, EightCenterY = 180, EightWidth = 400, EightHeight = 200;

    [Fact]
    public void QuadraticArcStartsAndEndsExactlyOnItsAnchors()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var layer = AddCard(document, ArcStartX, ArcStartY);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(MotionPathArcLibrary.ApplyQuadraticArc(document, layer, ArcStartX, ArcStartY,
            ArcControlX, ArcControlY, ArcEndX, ArcEndY, StartFrame, EndFrame));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var timeline = Timeline(document);
        Assert.Equal(120, timeline.DurationFrames);
        var track = Track(timeline, layer);
        Assert.Equal(SampleFrames, track.PositionX.Count);
        Assert.Equal(SampleFrames, track.PositionY.Count);

        // The first and last keys are the anchors themselves, not a rounded approximation of them.
        Assert.Equal(StartFrame, track.PositionX[0].Frame);
        Assert.Equal(ArcStartX, track.PositionX[0].Value);
        Assert.Equal(ArcStartY, track.PositionY[0].Value);
        Assert.Equal(EndFrame, track.PositionX[^1].Frame);
        Assert.Equal(ArcEndX, track.PositionX[^1].Value);
        Assert.Equal(ArcEndY, track.PositionY[^1].Value);

        // What the renderer actually places agrees with the keys on both ends.
        Assert.Equal(ArcStartX, CenterAt(document, layer, StartFrame).X, 6);
        Assert.Equal(ArcStartY, CenterAt(document, layer, StartFrame).Y, 6);
        Assert.Equal(ArcEndX, CenterAt(document, layer, EndFrame).X, 6);
        Assert.Equal(ArcEndY, CenterAt(document, layer, EndFrame).Y, 6);

        // A brand-new track spans the whole timeline, so the flight is visible before it starts.
        Assert.Equal(0, track.InFrame);
        Assert.Equal(120, track.OutFrame);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Null(document.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void QuadraticArcBowsOffTheChordAtItsMidpoint()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var layer = AddCard(document, ArcStartX, ArcStartY);

        Assert.True(MotionPathArcLibrary.ApplyQuadraticArc(document, layer, ArcStartX, ArcStartY,
            ArcControlX, ArcControlY, ArcEndX, ArcEndY, StartFrame, EndFrame));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(Timeline(document), layer);

        // t = 1/2 on frame 30: the curve is halfway between the start and the end, pulled halfway
        // toward the control point — the chord midpoint is (400, 300) and the arc passes 100 px above it.
        int midFrame = (StartFrame + EndFrame) / 2;
        double chordMidX = (ArcStartX + ArcEndX) / 2, chordMidY = (ArcStartY + ArcEndY) / 2;
        Assert.Equal(ArcControlX, KeyAt(track.PositionX, midFrame).Value, 9);
        Assert.Equal(chordMidY + (ArcControlY - chordMidY) / 2, KeyAt(track.PositionY, midFrame).Value, 9);
        Assert.Equal(chordMidY - 100, KeyAt(track.PositionY, midFrame).Value, 9);

        // The midpoint really is off the straight chord: 100 px above it, not merely between the ends.
        Assert.NotEqual(KeyAt(track.PositionY, midFrame).Value, chordMidY);
        Assert.Equal(ArcControlX, KeyAt(track.PositionX, midFrame).Value, 9);
        Assert.Equal(chordMidX, KeyAt(track.PositionX, midFrame).Value, 9);
        Assert.Equal(chordMidY - 100, CenterAt(document, layer, midFrame).Y, 6);
    }

    [Fact]
    public void QuadraticArcOrientationFollowsTheTangent()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var layer = AddCard(document, ArcStartX, ArcStartY);

        Assert.True(MotionPathArcLibrary.ApplyQuadraticArc(document, layer, ArcStartX, ArcStartY,
            ArcControlX, ArcControlY, ArcEndX, ArcEndY, StartFrame, EndFrame, orientAlongPath: true));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(Timeline(document), layer);

        Assert.Equal(SampleFrames, track.Rotation.Count);

        // The quadratic's derivative at t = 0 is 2 * (control - start) and at t = 1 is 2 * (end - control).
        int midFrame = (StartFrame + EndFrame) / 2;
        double startHeading = Math.Atan2(2 * (ArcControlY - ArcStartY), 2 * (ArcControlX - ArcStartX)) * 180 / Math.PI;
        double endHeading = Math.Atan2(2 * (ArcEndY - ArcControlY), 2 * (ArcEndX - ArcControlX)) * 180 / Math.PI;

        Assert.Equal(startHeading, track.Rotation[0].Value, 9);
        Assert.Equal(0, KeyAt(track.Rotation, midFrame).Value, 9);
        Assert.Equal(endHeading, track.Rotation[^1].Value, 9);

        // The heading climbs monotonically instead of snapping a full turn somewhere in the middle.
        for (int index = 1; index < track.Rotation.Count; index++)
            Assert.True(track.Rotation[index].Value > track.Rotation[index - 1].Value);

        // The evaluated layer carries the keyed heading, so a sprite finally points where it flies.
        Assert.Equal(startHeading, Math.Round(HeadingAt(document, layer, StartFrame), 6), 6);
        Assert.Equal(0, Math.Round(HeadingAt(document, layer, midFrame), 6), 6);
    }

    [Fact]
    public void OrientationUsesTheDocumentClockwiseConvention()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var down = AddCard(document, 300, 100);
        var up = AddCard(document, 500, 300);

        // Straight down, then straight up: document space has y growing downward, so a positive
        // Rotation (clockwise) is the heading of a downward flight and -90 the heading of an upward one.
        Assert.True(MotionPathArcLibrary.ApplyQuadraticArc(document, down, 300, 100, 300, 400, 300, 700,
            0, 20, orientAlongPath: true));
        Assert.True(MotionPathArcLibrary.ApplyQuadraticArc(document, up, 500, 300, 500, 100, 500, 0,
            0, 20, orientAlongPath: true));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var timeline = Timeline(document);
        Assert.All(Track(timeline, down).Rotation, key => Assert.Equal(90, key.Value, 9));
        Assert.All(Track(timeline, up).Rotation, key => Assert.Equal(-90, key.Value, 9));
        Assert.Equal(90, Math.Round(HeadingAt(document, down, 6), 6), 6);
        Assert.Equal(-90, Math.Round(HeadingAt(document, up, 6), 6), 6);
    }

    [Fact]
    public void OrientationOffWritesPositionsAndLeavesExistingRotationKeysAlone()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var layer = AddCard(document, ArcStartX, ArcStartY);
        Assert.True(document.SetAnimationSettings(120, 24, true));

        // A roll authored before the path sits inside the flight's window: position is baked, rotation
        // is not ours to touch unless orientAlongPath asked for it.
        Assert.True(document.SetAnimationKeys(layer, 20, Keys((AnimationProperty.Rotation, 12.5))));

        Assert.True(MotionPathArcLibrary.ApplyQuadraticArc(document, layer, ArcStartX, ArcStartY,
            ArcControlX, ArcControlY, ArcEndX, ArcEndY, StartFrame, EndFrame, orientAlongPath: false));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(Timeline(document), layer);

        Assert.Equal(SampleFrames, track.PositionX.Count);
        Assert.Single(track.Rotation);
        Assert.Equal(12.5, track.Rotation[0].Value, 9);
        Assert.Equal(12.5, Math.Round(HeadingAt(document, layer, 20), 6), 6);
    }

    [Fact]
    public void EllipticalOrbitStartsOnTheRightAndCrossesEveryAxisExactly()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var layer = AddCard(document, OrbitCenterX, OrbitCenterY);

        Assert.True(MotionPathArcLibrary.ApplyEllipticalOrbit(document, layer, OrbitCenterX, OrbitCenterY,
            OrbitRadiusX, OrbitRadiusY, StartFrame, EndFrame));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(Timeline(document), layer);

        Assert.Equal(SampleFrames, track.PositionX.Count);
        Assert.Empty(track.Rotation);

        // Clockwise in document space (y down): right, bottom, left, top, then back to the right.
        AssertPose(track, StartFrame, OrbitCenterX + OrbitRadiusX, OrbitCenterY);
        AssertPose(track, StartFrame + 10, OrbitCenterX, OrbitCenterY + OrbitRadiusY);
        AssertPose(track, StartFrame + 20, OrbitCenterX - OrbitRadiusX, OrbitCenterY);
        AssertPose(track, StartFrame + 30, OrbitCenterX, OrbitCenterY - OrbitRadiusY);
        AssertPose(track, EndFrame, OrbitCenterX + OrbitRadiusX, OrbitCenterY);

        // A whole loop closes exactly on its starting point, and two loops close there too.
        Assert.Equal(track.PositionX[0].Value, track.PositionX[^1].Value);
        Assert.Equal(track.PositionY[0].Value, track.PositionY[^1].Value);

        Assert.True(MotionPathArcLibrary.ApplyEllipticalOrbit(document, layer, OrbitCenterX, OrbitCenterY,
            OrbitRadiusX, OrbitRadiusY, StartFrame + 100, EndFrame + 100, loops: 2));
        var twice = Track(Timeline(document), layer);
        AssertPose(twice, StartFrame + 100 + 20, OrbitCenterX + OrbitRadiusX, OrbitCenterY);
        AssertPose(twice, EndFrame + 100, OrbitCenterX + OrbitRadiusX, OrbitCenterY);
    }

    [Fact]
    public void EllipticalOrbitOrientationTurnsContinuouslyThroughOneLoop()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var layer = AddCard(document, OrbitCenterX, OrbitCenterY);

        Assert.True(MotionPathArcLibrary.ApplyEllipticalOrbit(document, layer, OrbitCenterX, OrbitCenterY,
            OrbitRadiusX, OrbitRadiusY, StartFrame, EndFrame, loops: 1, orientAlongPath: true));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(Timeline(document), layer);

        Assert.Equal(SampleFrames, track.Rotation.Count);

        // The tangent at the right of the orbit points down (90), at the bottom points left (180), at
        // the left points up (270, not -90), at the top points right (360, not 0) and one full loop
        // ends on 450: the layer turns once clockwise instead of unwinding the last quarter backwards.
        Assert.Equal(90, track.Rotation[0].Value, 9);
        Assert.Equal(180, KeyAt(track.Rotation, StartFrame + 10).Value, 9);
        Assert.Equal(270, KeyAt(track.Rotation, StartFrame + 20).Value, 9);
        Assert.Equal(360, KeyAt(track.Rotation, StartFrame + 30).Value, 9);
        Assert.Equal(450, track.Rotation[^1].Value, 9);

        for (int index = 1; index < track.Rotation.Count; index++)
            Assert.True(track.Rotation[index].Value > track.Rotation[index - 1].Value);

        // The renderer sees the same continuous turn on the sampled frames.
        Assert.Equal(90, Math.Round(HeadingAt(document, layer, StartFrame), 6), 6);
        Assert.Equal(270, Math.Round(HeadingAt(document, layer, StartFrame + 20), 6), 6);
        Assert.Equal(450, Math.Round(HeadingAt(document, layer, EndFrame), 6), 6);
    }

    [Fact]
    public void FigureEightCrossesItsCenterAndReachesBothLobes()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var layer = AddCard(document, EightCenterX, EightCenterY);

        Assert.True(MotionPathArcLibrary.ApplyFigureEightPath(document, layer, EightCenterX, EightCenterY,
            EightWidth, EightHeight, StartFrame, EndFrame));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(Timeline(document), layer);

        Assert.Equal(SampleFrames, track.PositionX.Count);
        Assert.Empty(track.Rotation);

        // The center is the crossing point: frame 10, the half-way frame and the last frame all sit on it.
        AssertPose(track, StartFrame, EightCenterX, EightCenterY);
        AssertPose(track, StartFrame + 10, EightCenterX + EightWidth / 2, EightCenterY);
        AssertPose(track, StartFrame + 20, EightCenterX, EightCenterY);
        AssertPose(track, StartFrame + 30, EightCenterX - EightWidth / 2, EightCenterY);
        AssertPose(track, EndFrame, EightCenterX, EightCenterY);

        // widthPx and heightPx are the full extents, not half of them.
        Assert.Equal(EightWidth, track.PositionX.Max(key => key.Value) - track.PositionX.Min(key => key.Value), 6);
        Assert.Equal(EightHeight, track.PositionY.Max(key => key.Value) - track.PositionY.Min(key => key.Value), 6);
        Assert.Equal(EightCenterY + EightHeight / 2, track.PositionY.Max(key => key.Value), 6);
        Assert.Equal(EightCenterY - EightHeight / 2, track.PositionY.Min(key => key.Value), 6);

        // Two loops repeat the figure and close exactly on the center; a quarter of the doubled cycle
        // reaches the right lobe five frames in.
        Assert.True(MotionPathArcLibrary.ApplyFigureEightPath(document, layer, EightCenterX, EightCenterY,
            EightWidth, EightHeight, StartFrame + 100, EndFrame + 100, loops: 2));
        var twice = Track(Timeline(document), layer);
        AssertPose(twice, StartFrame + 100, EightCenterX, EightCenterY);
        AssertPose(twice, StartFrame + 105, EightCenterX + EightWidth / 2, EightCenterY);
        AssertPose(twice, StartFrame + 110, EightCenterX, EightCenterY);
        AssertPose(twice, EndFrame + 100, EightCenterX, EightCenterY);
    }

    [Fact]
    public void PathsGrowTheTimelineAndExtendTheClipAroundTheFlight()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var layer = AddCard(document, 150, 120);

        Assert.True(MotionPathArcLibrary.ApplyQuadraticArc(document, layer, 100, 200, 320, 120, 540, 200,
            200, 260));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var timeline = Timeline(document);
        Assert.Equal(261, timeline.DurationFrames);

        var track = Track(timeline, layer);
        Assert.Equal(0, track.InFrame);
        Assert.Equal(261, track.OutFrame);
        Assert.Contains(track.PositionX, key => key.Frame == 260);
        Assert.Equal(540, CenterAt(document, layer, 260).X, 6);
    }

    [Fact]
    public void APathReplacesOlderKeysInsideItsWindowAndHoldsItsLandingPose()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var layer = AddCard(document, ArcStartX, ArcStartY);
        Assert.True(document.SetAnimationSettings(200, 24, true));

        // Keys before the window are kept, keys inside it are replaced, and keys after the landing are
        // dropped so the end pose holds instead of drifting toward an older curve.
        Assert.True(document.SetAnimationKeys(layer, 5, Keys((AnimationProperty.PositionX, 111))));
        Assert.True(document.SetAnimationKeys(layer, 20, Keys((AnimationProperty.PositionX, 999))));
        Assert.True(document.SetAnimationKeys(layer, 120, Keys((AnimationProperty.PositionX, 777))));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(MotionPathArcLibrary.ApplyQuadraticArc(document, layer, ArcStartX, ArcStartY,
            ArcControlX, ArcControlY, ArcEndX, ArcEndY, StartFrame, EndFrame));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(Timeline(document), layer);

        Assert.Equal(5, track.PositionX[0].Frame);
        Assert.Equal(111, track.PositionX[0].Value, 9);
        Assert.Equal(SampleFrames + 1, track.PositionX.Count);
        Assert.Equal(EndFrame, track.PositionX[^1].Frame);
        Assert.DoesNotContain(track.PositionX, key => key.Frame == 120);
        Assert.Equal(250, KeyAt(track.PositionX, 20).Value, 9);

        // After the last key the layer holds the landing pose on every later frame.
        Assert.Equal(ArcEndX, CenterAt(document, layer, 80).X, 6);
        Assert.Equal(ArcEndY, CenterAt(document, layer, 80).Y, 6);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void EachCallIsOneUndoStep()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var arc = AddCard(document, ArcStartX, ArcStartY);
        var orbit = AddCard(document, OrbitCenterX, OrbitCenterY);
        var eight = AddCard(document, EightCenterX, EightCenterY);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(MotionPathArcLibrary.ApplyQuadraticArc(document, arc, ArcStartX, ArcStartY,
            ArcControlX, ArcControlY, ArcEndX, ArcEndY, StartFrame, EndFrame, orientAlongPath: false));
        Assert.True(MotionPathArcLibrary.ApplyEllipticalOrbit(document, orbit, OrbitCenterX, OrbitCenterY,
            OrbitRadiusX, OrbitRadiusY, StartFrame, EndFrame, loops: 1, orientAlongPath: true));
        Assert.True(MotionPathArcLibrary.ApplyFigureEightPath(document, eight, EightCenterX, EightCenterY,
            EightWidth, EightHeight, StartFrame, EndFrame));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        Assert.Equal(3, document.Snapshot.Manifest.Timeline!.Tracks.Count);

        Assert.True(document.Undo());
        Assert.True(document.Undo());
        var remaining = document.Snapshot.Manifest.Timeline!.Tracks.Single();
        Assert.Equal(arc, remaining.LayerId);
        Assert.Empty(remaining.Rotation);
        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Null(document.Snapshot.Manifest.Timeline);
        Assert.True(document.CanRedo);
    }

    [Fact]
    public void InvalidArgumentsAreRefusedWithoutTouchingTheDocumentOrTheHistory()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var free = AddCard(document, 150, 120);
        var locked = AddCard(document, 320, 160);
        var grouped = AddCard(document, 480, 200);
        var folder = document.GroupLayers(grouped) ?? throw new InvalidOperationException("The folder was not created.");
        var adjustment = document.AddAdjustment(AdjustmentKind.Exposure);
        Assert.True(document.SetLayerLocks(locked, LayerLocks.Position));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        int history = document.HistoryStates.Count;

        // Arc: unusable targets, an empty window, an oversized window and coordinates the timeline
        // could never hold.
        Assert.False(MotionPathArcLibrary.ApplyQuadraticArc(document, Guid.Empty, 0, 0, 100, 100, 200, 0, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyQuadraticArc(document, Guid.NewGuid(), 0, 0, 100, 100, 200, 0, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyQuadraticArc(document, folder.Id, 0, 0, 100, 100, 200, 0, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyQuadraticArc(document, adjustment.Id, 0, 0, 100, 100, 200, 0, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyQuadraticArc(document, locked, 0, 0, 100, 100, 200, 0, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyQuadraticArc(document, free, 0, 0, 100, 100, 200, 0, -1, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyQuadraticArc(document, free, 0, 0, 100, 100, 200, 0, StartFrame, StartFrame));
        Assert.False(MotionPathArcLibrary.ApplyQuadraticArc(document, free, 0, 0, 100, 100, 200, 0, 0, MotionPathArcLibrary.MaxFlightFrames));
        Assert.False(MotionPathArcLibrary.ApplyQuadraticArc(document, free, double.NaN, 0, 100, 100, 200, 0, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyQuadraticArc(document, free, 0, 0, 100, 100, 200, double.PositiveInfinity, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyQuadraticArc(document, free, MotionPathArcLibrary.MaxCoordinatePx + 1, 0, 100, 100, 200, 0, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyQuadraticArc(document, free, 0, 0, 100, 100, 200, 0, ProjectTimeline.MaxFrames - 10, ProjectTimeline.MaxFrames));

        // Orbit: a flat radius, a radius the canvas ceiling cannot hold, and impossible loop counts.
        Assert.False(MotionPathArcLibrary.ApplyEllipticalOrbit(document, free, OrbitCenterX, OrbitCenterY, 0, OrbitRadiusY, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyEllipticalOrbit(document, free, OrbitCenterX, OrbitCenterY, double.NaN, OrbitRadiusY, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyEllipticalOrbit(document, free, OrbitCenterX, OrbitCenterY, MotionPathArcLibrary.MaxRadiusPx + 1, OrbitRadiusY, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyEllipticalOrbit(document, free, MotionPathArcLibrary.MaxCoordinatePx, OrbitCenterY, OrbitRadiusX, OrbitRadiusY, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyEllipticalOrbit(document, free, OrbitCenterX, OrbitCenterY, OrbitRadiusX, OrbitRadiusY, StartFrame, EndFrame, loops: 0));
        Assert.False(MotionPathArcLibrary.ApplyEllipticalOrbit(document, free, OrbitCenterX, OrbitCenterY, OrbitRadiusX, OrbitRadiusY, StartFrame, EndFrame, loops: MotionPathArcLibrary.MaxLoops + 1));
        Assert.False(MotionPathArcLibrary.ApplyEllipticalOrbit(document, free, OrbitCenterX, OrbitCenterY, OrbitRadiusX, OrbitRadiusY, StartFrame, EndFrame, loops: double.NaN));
        Assert.False(MotionPathArcLibrary.ApplyEllipticalOrbit(document, free, OrbitCenterX, OrbitCenterY, OrbitRadiusX, OrbitRadiusY, StartFrame, EndFrame, loops: double.PositiveInfinity));
        Assert.False(MotionPathArcLibrary.ApplyEllipticalOrbit(document, folder.Id, OrbitCenterX, OrbitCenterY, OrbitRadiusX, OrbitRadiusY, StartFrame, EndFrame));

        // Figure-eight: an extent that is flat, or too wide to fit beside its center.
        Assert.False(MotionPathArcLibrary.ApplyFigureEightPath(document, free, EightCenterX, EightCenterY, 0, EightHeight, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyFigureEightPath(document, free, EightCenterX, EightCenterY, EightWidth, -1, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyFigureEightPath(document, free, EightCenterX, EightCenterY, MotionPathArcLibrary.MaxExtentPx + 1, EightHeight, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyFigureEightPath(document, free, MotionPathArcLibrary.MaxCoordinatePx, EightCenterY, EightWidth, EightHeight, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyFigureEightPath(document, free, EightCenterX, EightCenterY, EightWidth, EightHeight, 0, 1, loops: 0));
        Assert.False(MotionPathArcLibrary.ApplyFigureEightPath(document, free, EightCenterX, EightCenterY, EightWidth, EightHeight, StartFrame, EndFrame, loops: double.NaN));
        Assert.False(MotionPathArcLibrary.ApplyFigureEightPath(document, locked, EightCenterX, EightCenterY, EightWidth, EightHeight, StartFrame, EndFrame));

        // Nothing was written, no timeline was invented, and no undo step was pushed.
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(history, document.HistoryStates.Count);
        Assert.Null(document.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void LayersWithAMediaMeshOrPinnedClipAreRefused()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var media = AddCard(document, 150, 120);
        var mesh = AddCard(document, 320, 160);
        var pinned = AddCard(document, 480, 200);
        document.Snapshot.Manifest.Timeline = new ProjectTimeline
        {
            DurationFrames = 120,
            Tracks =
            [
                new LayerAnimationTrack
                {
                    LayerId = media, InFrame = 0, OutFrame = 60,
                    Media = new MediaClip { AssetId = Guid.NewGuid(), SourceInTicks = 0 },
                },
                new LayerAnimationTrack { LayerId = mesh, InFrame = 0, OutFrame = 60, Mesh = new MeshAnimationClip() },
                new LayerAnimationTrack
                {
                    LayerId = pinned, InFrame = 0, OutFrame = 60,
                    PinAttachment = new PuppetPinAttachment(),
                },
            ],
        };
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        // These placements belong to something else, so keys written underneath them would be
        // silently overridden; the path refuses instead of pretending.
        Assert.False(MotionPathArcLibrary.ApplyQuadraticArc(document, media, 100, 100, 200, 50, 300, 100, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyEllipticalOrbit(document, mesh, OrbitCenterX, OrbitCenterY, OrbitRadiusX, OrbitRadiusY, StartFrame, EndFrame));
        Assert.False(MotionPathArcLibrary.ApplyFigureEightPath(document, pinned, EightCenterX, EightCenterY, EightWidth, EightHeight, StartFrame, EndFrame));

        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    // --- Fixtures ---

    private static Surface Opaque(int width, int height)
    {
        var image = new Surface(width, height);
        Array.Fill(image.Pixels, (byte)255);
        return image;
    }

    private static Guid AddCard(EditorDocument document, double centerX, double centerY)
    {
        var layer = document.ImportImage(Opaque(100, 60), "Card");
        Assert.True(document.MoveLayerBy(layer.Id, centerX - layer.Transform.Center.X, centerY - layer.Transform.Center.Y));
        return layer.Id;
    }

    private static Dictionary<AnimationProperty, double> Keys(params (AnimationProperty Property, double Value)[] values)
        => values.ToDictionary(entry => entry.Property, entry => entry.Value);

    private static ProjectTimeline Timeline(EditorDocument document) =>
        document.Snapshot.Manifest.Timeline ?? throw new InvalidOperationException("The motion path should have created a timeline.");

    private static LayerAnimationTrack Track(ProjectTimeline timeline, Guid layerId) =>
        timeline.Tracks.Single(track => track.LayerId == layerId);

    private static AnimationKeyframe KeyAt(IReadOnlyList<AnimationKeyframe> keys, int frame) =>
        keys.Single(key => key.Frame == frame);

    /// <summary>The exact keyed center of a layer on a frame, without any rounding applied first.</summary>
    private static PointD CenterAt(EditorDocument document, Guid layerId, int frame) =>
        AnimationEvaluator.Evaluate(document.Snapshot, frame).Manifest.Layers.Single(layer => layer.Id == layerId).Transform.Center;

    private static double HeadingAt(EditorDocument document, Guid layerId, int frame) =>
        AnimationEvaluator.Evaluate(document.Snapshot, frame).Manifest.Layers.Single(layer => layer.Id == layerId).Transform.Rotation;

    /// <summary>Asserts the keyed position on one frame, exactly as the timeline stores it.</summary>
    private static void AssertPose(LayerAnimationTrack track, int frame, double x, double y)
    {
        Assert.Equal(x, KeyAt(track.PositionX, frame).Value);
        Assert.Equal(y, KeyAt(track.PositionY, frame).Value);
    }
}
