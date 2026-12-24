using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The multi-layer choreography moves: the exact keys a staggered entrance and a grid settle write,
/// the reflection a mirror produces, the seamless tiling of a back-to-back sequence, one undo step per
/// call, and refusals that never touch the document or the history.
/// </summary>
public sealed class LayerChoreographyLibraryTests
{
    // A 640 x 360 stage keeps every arrangement comfortably inside the canvas.
    private const int StageWidth = 640, StageHeight = 360;
    private const double CanvasCenterX = StageWidth / 2.0, CanvasCenterY = StageHeight / 2.0;

    // Every card is the same box, so a grid cell is exactly one card plus the gap.
    private const int CardWidth = 100, CardHeight = 60;

    [Fact]
    public void StaggerSlidesEveryLayerInOnItsOwnCueAndSettlesOnTheRestPose()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var centers = new[] { new PointD(120, 100), new PointD(240, 100), new PointD(360, 100), new PointD(480, 100) };
        var layers = centers.Select(center => AddCard(document, center)).ToArray();
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(LayerChoreographyLibrary.StaggerEntrances(document, layers, 6, stepFrames: 4, slideDurationFrames: 12, slideOffsetPx: 120));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var timeline = Timeline(document);
        Assert.Equal(120, timeline.DurationFrames);

        for (int index = 0; index < layers.Length; index++)
        {
            int entrance = 6 + index * 4, settle = entrance + 11;
            var track = Track(timeline, layers[index]);
            var keys = track.PositionX;

            // The staircase: each layer opens one step after the previous one.
            Assert.Equal(entrance, track.InFrame);
            if (index > 0) Assert.Equal(4, track.InFrame - Track(timeline, layers[index - 1]).InFrame);

            // Exactly two position keys: the offset pose on the entrance and the rest pose on the settle.
            Assert.Equal(2, keys.Count);
            Assert.Equal(entrance, keys[0].Frame);
            Assert.Equal(settle, keys[1].Frame);
            Assert.Equal(centers[index].X + 120, keys[0].Value, 6);
            Assert.Equal(centers[index].X, keys[1].Value, 6);

            // The slide eases through the middle instead of jumping, and holds after the settle.
            double middle = AnimationEvaluator.Sample(keys, entrance + 5, 0);
            Assert.InRange(middle, centers[index].X + 1, centers[index].X + 119);
            Assert.Equal(centers[index].X, AnimationEvaluator.Sample(keys, entrance + 40, 0), 6);

            // The entrance keeps the layer on screen afterwards, never cutting it away.
            Assert.Equal(timeline.DurationFrames, track.OutFrame);
            Assert.Empty(track.PositionY);
        }

        // Nothing of the stack is visible before the first cue; the entrance frame reveals it.
        Assert.False(Visible(document, layers[0], 5));
        Assert.True(Visible(document, layers[0], 6));
        Assert.False(Visible(document, layers[3], 17));
        Assert.True(Visible(document, layers[3], 18));

        // One undo puts every clip and every key back.
        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Null(document.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void StaggerReplacesAnOlderCurveInsideItsOwnSlide()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var first = AddCard(document, new PointD(150, 120));
        var second = AddCard(document, new PointD(300, 120));
        Assert.True(document.SetAnimationSettings(120, 24, true));

        // A stale key in the middle of the second slide would fight the new curve if it survived.
        Assert.True(document.SetAnimationKeys(second, 9, Keys((AnimationProperty.PositionX, 305))));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(LayerChoreographyLibrary.StaggerEntrances(document, [first, second], 4, 4, 10, 90));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var track = Track(Timeline(document), second);
        Assert.Equal(2, track.PositionX.Count);
        Assert.DoesNotContain(track.PositionX, key => key.Frame == 9);
        Assert.Equal(8, track.InFrame);
        Assert.Equal(17, track.PositionX[1].Frame);
        Assert.Equal(300 + 90, track.PositionX[0].Value, 6);
        Assert.Equal(300, track.PositionX[^1].Value, 6);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void AnimatedGridCentersEqualCellsAndSettlesEveryLayerIntoItsSlot()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var centers = new[]
        {
            new PointD(70, 50), new PointD(210, 90), new PointD(330, 45),
            new PointD(470, 120), new PointD(90, 300), new PointD(560, 280),
        };
        var layers = centers.Select(center => AddCard(document, center)).ToArray();
        Assert.True(document.SetAnimationSettings(120, 24, true));

        // A stray key after the settle would drag its layer out of the grid, so the settle owns the tail.
        Assert.True(document.SetAnimationKeys(layers[5], 40, Keys((AnimationProperty.PositionX, 999))));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(LayerChoreographyLibrary.ArrangeAnimatedGrid(document, layers, columns: 3, startFrame: 10,
            durationFrames: 16, paddingPx: 24));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // 100 x 60 cards, 3 columns, 24 px gaps: a 348 x 144 grid centered on 640 x 360.
        var cells = new[]
        {
            new PointD(196, 138), new PointD(320, 138), new PointD(444, 138),
            new PointD(196, 222), new PointD(320, 222), new PointD(444, 222),
        };
        var timeline = Timeline(document);
        const int settle = 10 + 16 - 1;

        for (int index = 0; index < layers.Length; index++)
        {
            var track = Track(timeline, layers[index]);
            var keys = track.PositionX;
            var vertical = track.PositionY;

            // The move starts where the layer stood and lands exactly on its cell. The last layer's
            // only key sat after the move, so its start pose is that keyed pose, not its placement.
            double startX = index == 5 ? 999 : centers[index].X;
            Assert.Equal(2, keys.Count);
            Assert.Equal(10, keys[0].Frame);
            Assert.Equal(startX, keys[0].Value, 6);
            Assert.Equal(settle, keys[1].Frame);
            Assert.Equal(cells[index].X, keys[1].Value, 6);
            Assert.Equal(2, vertical.Count);
            Assert.Equal(settle, vertical[^1].Frame);
            Assert.Equal(cells[index].Y, vertical[^1].Value, 6);

            // The arrangement is the resting placement too, so the grid survives without its keys.
            var placed = Layer(document, layers[index]).Transform.Center;
            Assert.Equal(cells[index].X, placed.X, 6);
            Assert.Equal(cells[index].Y, placed.Y, 6);
        }

        // The grid is centered and evenly pitched: the cells' mean is the canvas center.
        Assert.Equal(CanvasCenterX, cells.Average(cell => cell.X), 6);
        Assert.Equal(CanvasCenterY, cells.Average(cell => cell.Y), 6);
        Assert.Equal(24.0, 320.0 - 196.0 - CardWidth, 6);
        Assert.Equal(CardHeight + 24.0, 222.0 - 138.0, 6);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void GridCellsUseTheLargestLayerSoNothingIsCropped()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var small = AddCard(document, new PointD(90, 70), 80, 40);
        var medium = AddCard(document, new PointD(300, 150), CardWidth, CardHeight);
        var large = AddCard(document, new PointD(520, 280), 120, 90);

        Assert.True(LayerChoreographyLibrary.ArrangeAnimatedGrid(document, [small, medium, large], columns: 2, startFrame: 0,
            durationFrames: 4, paddingPx: 10));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The cell is the 120 x 90 largest card: a 250 x 190 grid centered on 640 x 360.
        var cells = new[] { new PointD(255, 130), new PointD(385, 130), new PointD(255, 230) };
        var sizes = new[] { new SizeD(80, 40), new SizeD(CardWidth, CardHeight), new SizeD(120, 90) };
        var arranged = new[] { small, medium, large };

        for (int index = 0; index < arranged.Length; index++)
        {
            var layer = Layer(document, arranged[index]);
            Assert.Equal(cells[index].X, layer.Transform.Center.X, 6);
            Assert.Equal(cells[index].Y, layer.Transform.Center.Y, 6);
            // Cells are placed, never rescaled: a small card keeps its own box inside the big cell.
            Assert.Equal(sizes[index].Width, layer.Transform.Size.Width, 6);
            Assert.Equal(sizes[index].Height, layer.Transform.Size.Height, 6);
        }

        // Every move is a position animation only; nothing was scaled or turned.
        var timeline = Timeline(document);
        Assert.All(arranged, id =>
        {
            Assert.Empty(Track(timeline, id).ScaleX);
            Assert.Empty(Track(timeline, id).Rotation);
        });

        Assert.True(document.Undo());
        Assert.Null(document.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void StaggerAcceptsANegativeOffsetSoTheStackCanEnterFromTheLeft()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var first = AddCard(document, new PointD(200, 140));
        var second = AddCard(document, new PointD(400, 140));

        Assert.True(LayerChoreographyLibrary.StaggerEntrances(document, [first, second], 0, 2, 8, -75));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var timeline = Timeline(document);
        Assert.Equal(200 - 75, Track(timeline, first).PositionX[0].Value, 6);
        Assert.Equal(200, Track(timeline, first).PositionX[^1].Value, 6);
        Assert.Equal(400 - 75, Track(timeline, second).PositionX[0].Value, 6);
        Assert.Equal(2, Track(timeline, second).InFrame);
        Assert.Equal(9, Track(timeline, second).PositionX[^1].Frame);
    }

    [Fact]
    public void MirrorReflectsPositionAndRotationAboutTheCanvasCenter()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var layer = AddCard(document, new PointD(170, 140));
        Assert.True(document.SetAnimationSettings(120, 24, true));
        Assert.True(document.SetAnimationKeys(layer, 0, Keys(
            (AnimationProperty.PositionX, 170), (AnimationProperty.Rotation, 15), (AnimationProperty.RotateY, 30))));
        Assert.True(document.SetAnimationKeys(layer, 20, Keys(
            (AnimationProperty.PositionX, 330), (AnimationProperty.Rotation, -10), (AnimationProperty.RotateY, -30))));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(LayerChoreographyLibrary.MirrorHorizontalMotion(document, layer));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var track = Track(Timeline(document), layer);

        // Reflection about x = 320: 170 -> 470 and 330 -> 310, the same distance on the other side.
        Assert.Equal(470, track.PositionX[0].Value, 6);
        Assert.Equal(310, track.PositionX[1].Value, 6);
        Assert.Equal(0, track.PositionX[0].Frame);
        Assert.Equal(20, track.PositionX[1].Frame);

        // Roll and 3D yaw turn over; the layer never keyed pitch, so it stays untouched.
        Assert.Equal(-15, track.Rotation[0].Value, 6);
        Assert.Equal(10, track.Rotation[1].Value, 6);
        Assert.Equal(-30, track.RotateY[0].Value, 6);
        Assert.Equal(30, track.RotateY[1].Value, 6);
        Assert.Empty(track.RotateX);
        Assert.Empty(track.PositionY);

        // The resting placement mirrors with the motion and the artwork turns over with it.
        var placed = Layer(document, layer);
        Assert.Equal(StageWidth - 170, placed.Transform.Center.X, 6);
        Assert.Equal(140, placed.Transform.Center.Y, 6);
        Assert.True(placed.Transform.FlipX);
        Assert.False(placed.Transform.FlipY);

        // A mirror is its own inverse: reflecting twice restores the document byte for byte.
        Assert.True(LayerChoreographyLibrary.MirrorHorizontalMotion(document, layer));
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));

        // Both calls were one undo step each.
        Assert.True(document.Undo());
        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void SequenceTilesTheWindowWithoutOverlapOrGapAndCarriesEachLayersMotion()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var first = AddCard(document, new PointD(110, 110));
        var second = AddCard(document, new PointD(300, 160));
        var third = AddCard(document, new PointD(520, 260));
        Assert.True(document.SetAnimationSettings(120, 24, true));

        // Authored shots: the first is animated from frame zero, the second already starts at 40,
        // and the third was never animated at all.
        Assert.True(document.SetAnimationClip(first, 0, 20));
        Assert.True(document.SetAnimationKeys(first, 0, Keys((AnimationProperty.PositionX, 110))));
        Assert.True(document.SetAnimationKeys(first, 10, Keys((AnimationProperty.PositionX, 300))));
        Assert.True(document.SetAnimationClip(second, 40, 70));
        Assert.True(document.SetAnimationKeys(second, 45, Keys((AnimationProperty.PositionX, 260))));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(LayerChoreographyLibrary.SequenceBackToBack(document, [first, second, third], 15, 25));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var timeline = Timeline(document);
        var firstTrack = Track(timeline, first);
        var secondTrack = Track(timeline, second);
        var thirdTrack = Track(timeline, third);

        // Half-open clips tile [15, 90): each shot starts exactly where the previous one ends.
        Assert.Equal(15, firstTrack.InFrame);
        Assert.Equal(40, firstTrack.OutFrame);
        Assert.Equal(40, secondTrack.InFrame);
        Assert.Equal(65, secondTrack.OutFrame);
        Assert.Equal(65, thirdTrack.InFrame);
        Assert.Equal(90, thirdTrack.OutFrame);
        Assert.Equal(75, thirdTrack.OutFrame - firstTrack.InFrame);
        Assert.Equal(3 * 25, thirdTrack.OutFrame - firstTrack.InFrame);

        // Each layer's animation rides along: keys keep their offset from the clip's in point.
        Assert.Equal(new[] { 15, 25 }, firstTrack.PositionX.Select(key => key.Frame));
        Assert.Equal(new double[] { 110, 300 }, firstTrack.PositionX.Select(key => key.Value));
        Assert.Equal(new[] { 45 }, secondTrack.PositionX.Select(key => key.Frame));
        Assert.Equal(new double[] { 260 }, secondTrack.PositionX.Select(key => key.Value));
        Assert.Empty(thirdTrack.PositionX);

        // Frame by frame, exactly one shot of the sequence is on screen: no overlap, no gap.
        for (int frame = 15; frame < 90; frame++)
        {
            var onScreen = new[] { first, second, third }.Where(id => Visible(document, id, frame)).ToArray();
            Assert.Single(onScreen);
            Assert.Equal(frame < 40 ? first : frame < 65 ? second : third, onScreen[0]);
        }
        Assert.False(Visible(document, first, 14));
        Assert.False(Visible(document, third, 90));

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void EveryCallIsExactlyOneUndoStep()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var layers = new[] { new PointD(150, 120), new PointD(320, 160), new PointD(480, 200) }
            .Select(center => AddCard(document, center)).ToArray();
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(LayerChoreographyLibrary.StaggerEntrances(document, layers, 0));
        string staggered = ManifestJson.Serialize(document.Snapshot.Manifest);
        Assert.True(LayerChoreographyLibrary.ArrangeAnimatedGrid(document, layers, 2, 20));
        Assert.True(LayerChoreographyLibrary.SequenceBackToBack(document, layers, 40, 15));
        Assert.True(LayerChoreographyLibrary.MirrorHorizontalMotion(document, layers[0]));

        Assert.True(document.Undo());
        Assert.True(document.Undo());
        Assert.True(document.Undo());
        Assert.Equal(staggered, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.True(document.CanRedo);
    }

    [Fact]
    public void InvalidInputIsRefusedWithoutTouchingTheDocumentOrTheHistory()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var free = AddCard(document, new PointD(150, 120));
        var locked = AddCard(document, new PointD(320, 160));
        var grouped = AddCard(document, new PointD(480, 200));
        var folder = document.GroupLayers(grouped) ?? throw new InvalidOperationException("The folder was not created.");
        var adjustment = document.AddAdjustment(AdjustmentKind.Exposure);
        Assert.True(document.SetLayerLocks(locked, LayerLocks.Position));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        int layerCount = document.LayerCount;

        // Stagger: empty, duplicate, unknown, folder, adjustment, locked, and out-of-range arguments.
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [], 0));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [free, free], 0));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [free, Guid.NewGuid()], 0));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [folder.Id], 0));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [adjustment.Id], 0));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [locked], 0));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [free, locked], 0));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [free], -1));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [free], ProjectTimeline.MaxFrames));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [free], 0, stepFrames: 0));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [free], 0, stepFrames: 1000));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [free], 0, slideDurationFrames: 1));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [free], 0, slideDurationFrames: 5000));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [free], 0, slideOffsetPx: 0));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [free], 0, slideOffsetPx: double.NaN));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, [free], 0, slideOffsetPx: double.PositiveInfinity));
        Assert.False(LayerChoreographyLibrary.StaggerEntrances(document, MakeLayers(count: 65), 0));

        // Grid: columns outside the stack, and a window or gap that is not a number worth writing.
        Assert.False(LayerChoreographyLibrary.ArrangeAnimatedGrid(document, [], 1, 0));
        Assert.False(LayerChoreographyLibrary.ArrangeAnimatedGrid(document, [free], 0, 0));
        Assert.False(LayerChoreographyLibrary.ArrangeAnimatedGrid(document, [free], 2, 0));
        Assert.False(LayerChoreographyLibrary.ArrangeAnimatedGrid(document, [free], 1, -1));
        Assert.False(LayerChoreographyLibrary.ArrangeAnimatedGrid(document, [free], 1, 0, durationFrames: 1));
        Assert.False(LayerChoreographyLibrary.ArrangeAnimatedGrid(document, [free], 1, 0, durationFrames: 5000));
        Assert.False(LayerChoreographyLibrary.ArrangeAnimatedGrid(document, [free], 1, 0, paddingPx: -1));
        Assert.False(LayerChoreographyLibrary.ArrangeAnimatedGrid(document, [free], 1, 0, paddingPx: double.NaN));
        Assert.False(LayerChoreographyLibrary.ArrangeAnimatedGrid(document, [free], 1, 0, paddingPx: 5000));
        Assert.False(LayerChoreographyLibrary.ArrangeAnimatedGrid(document, [locked], 1, 0));
        Assert.False(LayerChoreographyLibrary.ArrangeAnimatedGrid(document, [folder.Id], 1, 0));

        // Mirror: an empty id, an unknown layer, a folder, and a layer with no motion to reflect.
        Assert.False(LayerChoreographyLibrary.MirrorHorizontalMotion(document, Guid.Empty));
        Assert.False(LayerChoreographyLibrary.MirrorHorizontalMotion(document, Guid.NewGuid()));
        Assert.False(LayerChoreographyLibrary.MirrorHorizontalMotion(document, folder.Id));
        Assert.False(LayerChoreographyLibrary.MirrorHorizontalMotion(document, adjustment.Id));
        Assert.False(LayerChoreographyLibrary.MirrorHorizontalMotion(document, locked));
        Assert.False(LayerChoreographyLibrary.MirrorHorizontalMotion(document, free));

        // Sequence: empty, zero-length shots, and a run that would leave the timeline.
        Assert.False(LayerChoreographyLibrary.SequenceBackToBack(document, [], 0, 10));
        Assert.False(LayerChoreographyLibrary.SequenceBackToBack(document, [free], 0, 0));
        Assert.False(LayerChoreographyLibrary.SequenceBackToBack(document, [free], 0, 7000));
        Assert.False(LayerChoreographyLibrary.SequenceBackToBack(document, [free], -1, 10));
        Assert.False(LayerChoreographyLibrary.SequenceBackToBack(document, [free, locked], 0, 10));
        Assert.False(LayerChoreographyLibrary.SequenceBackToBack(document, [folder.Id], 0, 10));
        Assert.False(LayerChoreographyLibrary.SequenceBackToBack(document, [free, locked], ProjectTimeline.MaxFrames - 10, 25));

        // Nothing was written, no timeline was invented, and no undo step was pushed.
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(layerCount, document.LayerCount);
        Assert.Null(document.Snapshot.Manifest.Timeline);
        Assert.True(document.Undo());
        Assert.Equal(layerCount - 1, document.LayerCount);
        Assert.Null(document.Snapshot.Manifest.Timeline);
    }

    // --- Fixtures ---

    private static Surface Opaque(int width, int height)
    {
        var image = new Surface(width, height);
        Array.Fill(image.Pixels, (byte)255);
        return image;
    }

    private static Guid AddCard(EditorDocument document, PointD center, int width = CardWidth, int height = CardHeight)
    {
        var layer = document.ImportImage(Opaque(width, height), "Card");
        Assert.True(document.MoveLayerBy(layer.Id, center.X - layer.Transform.Center.X, center.Y - layer.Transform.Center.Y));
        return layer.Id;
    }

    /// <summary>Sixty-five ids, so a list that is one layer too long can be refused.</summary>
    private static Guid[] MakeLayers(int count)
    {
        var ids = new Guid[count];
        for (int index = 0; index < count; index++) ids[index] = Guid.NewGuid();
        return ids;
    }

    private static Dictionary<AnimationProperty, double> Keys(params (AnimationProperty Property, double Value)[] values)
        => values.ToDictionary(entry => entry.Property, entry => entry.Value);

    private static ProjectTimeline Timeline(EditorDocument document) =>
        document.Snapshot.Manifest.Timeline ?? throw new InvalidOperationException("The choreography should have created a timeline.");

    private static LayerAnimationTrack Track(ProjectTimeline timeline, Guid layerId) =>
        timeline.Tracks.Single(track => track.LayerId == layerId);

    private static ProjectLayerRecord Layer(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Layers.Single(layer => layer.Id == layerId);

    /// <summary>Whether the layer renders on that frame, once its clip is taken into account.</summary>
    private static bool Visible(EditorDocument document, Guid layerId, int frame) =>
        AnimationEvaluator.Evaluate(document.Snapshot, frame).Manifest.Layers.Single(layer => layer.Id == layerId).IsVisible;
}
