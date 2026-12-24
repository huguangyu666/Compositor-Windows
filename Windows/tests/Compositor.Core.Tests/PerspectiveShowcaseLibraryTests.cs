using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The three 3D showcase moves: a loop-closed hover tilt on the real pitch/yaw/focal tracks, a
/// synchronized elliptical carousel whose depth drives magnification and fog, the classic comic page
/// turn with an exact seam, one clean undo step per move, and refusals that never touch the document
/// or the history.
/// </summary>
public sealed class PerspectiveShowcaseLibraryTests
{
    // A 640 x 360 stage keeps the carousel ring comfortably inside the canvas.
    private const int StageWidth = 640, StageHeight = 360;
    private const double FocalX = StageWidth * 0.5, FocalY = StageHeight * 0.5;

    // --- Floating card tilt ---

    [Fact]
    public void FloatingCardTiltTracesAWholeCycleAndPushesAtTheMidpoint()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var card = AddCard(document, new PointD(FocalX, FocalY));
        double cardWidth = Layer(document, card).Transform.Size.Width;
        double cardHeight = Layer(document, card).Transform.Size.Height;
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, card, 6, 42));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(Timeline(document), card);
        const int start = 6, end = 42;

        // Pitch follows the sine of the cycle and yaw its cosine, a quarter cycle apart, so every
        // extremum of both axes is keyed with the requested amplitude.
        Assert.Equal(PerspectiveShowcaseLibrary.DefaultTiltXDeg, track.RotateX.Max(key => key.Value), 6);
        Assert.Equal(-PerspectiveShowcaseLibrary.DefaultTiltXDeg, track.RotateX.Min(key => key.Value), 6);
        Assert.Equal(PerspectiveShowcaseLibrary.DefaultTiltYDeg, track.RotateY.Max(key => key.Value), 6);
        Assert.Equal(-PerspectiveShowcaseLibrary.DefaultTiltYDeg, track.RotateY.Min(key => key.Value), 6);
        Assert.Equal(0.0, At(track, AnimationProperty.RotateX, start), 6);

        // The cycle closes on the pose it opened with, so the window loops without a pop.
        Assert.Equal(track.RotateX[0].Value, track.RotateX[^1].Value, 6);
        Assert.Equal(track.RotateY[0].Value, track.RotateY[^1].Value, 6);
        Assert.Equal(track.Perspective[0].Value, track.Perspective[^1].Value, 6);
        Assert.Equal(track.ScaleX[0].Value, track.ScaleX[^1].Value, 6);

        // The push rides that same cycle: square-on at the ends, largest under the lens in the middle.
        Assert.Equal(1.0, At(track, AnimationProperty.ScaleX, start), 6);
        Assert.Equal(1.06, track.ScaleX.Max(key => key.Value), 6);
        Assert.Equal(900.0, track.Perspective[0].Value, 6);
        Assert.Equal(810.0, track.Perspective.Min(key => key.Value), 6);
        Assert.Equal(FocalY, At(track, AnimationProperty.PositionY, start), 6);
        Assert.Equal(FocalY - cardHeight * 0.018, track.PositionY.Min(key => key.Value), 6);
        Assert.Equal(cardWidth * 0.012, track.PositionX.Max(key => key.Value) - FocalX, 6);

        // Every key sits inside the requested window and eases rather than ticks.
        Assert.All(track.RotateY, key => Assert.InRange(key.Frame, start, end - 1));
        Assert.All(track.Perspective, key => Assert.InRange(key.Value, 100.0, 100_000.0));
        Assert.Equal("smooth", track.RotateX[0].Interpolation);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void FloatingCardTiltHonorsItsAmplitudesAndBaseFocalLength()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var card = AddCard(document, new PointD(FocalX, FocalY));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        // A negative pitch is a phase flip, not a refusal: the float leans the other way first.
        Assert.True(PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, card, 0, 30, -6, 22, 1200));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var track = Track(Timeline(document), card);
        Assert.Equal(6.0, track.RotateX.Max(key => key.Value), 6);
        Assert.Equal(-6.0, track.RotateX.Min(key => key.Value), 6);
        Assert.Equal(22.0, track.RotateY.Max(key => key.Value), 6);
        Assert.All(track.Perspective, key => Assert.InRange(key.Value, 1200.0 * 0.9 - 1e-9, 1200.0 + 1e-9));

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    // --- Orbit carousel ---

    [Fact]
    public void OrbitCarouselLaysEveryCardOnOneEllipseWithDepthScaleAndFog()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var near = AddCard(document, new PointD(FocalX, 120));
        var left = AddCard(document, new PointD(FocalX - 120, 200));
        var right = AddCard(document, new PointD(FocalX + 120, 280));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Guid[] cards = [near, left, right];
        Assert.True(PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, cards, 0, 48, 200, 950));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var timeline = Timeline(document);
        double radius = 200;

        foreach (var card in cards)
        {
            var track = Track(timeline, card);
            // The five orchestrated tracks; the row a card was placed on is never touched.
            Assert.NotEmpty(track.PositionX);
            Assert.NotEmpty(track.ScaleX);
            Assert.NotEmpty(track.ScaleY);
            Assert.NotEmpty(track.RotateY);
            Assert.NotEmpty(track.Opacity);
            Assert.Empty(track.PositionY);

            // One full revolution: the card sweeps the whole horizontal diameter and comes home.
            Assert.Equal(2 * radius, track.PositionX.Max(key => key.Value) - track.PositionX.Min(key => key.Value), 3);
            Assert.Equal(track.PositionX[0].Value, track.PositionX[^1].Value, 6);
            Assert.All(track.PositionX, key => Assert.InRange(key.Value, FocalX - radius - 1e-9, FocalX + radius + 1e-9));
            Assert.All(track.RotateY, key => Assert.InRange(key.Value, -60.0, 60.0));
            Assert.All(track.ScaleX, key => Assert.InRange(key.Value, 0.85, 1.25));
            Assert.All(track.Opacity, key => Assert.InRange(key.Value, 0.34, 1.0));
            // Uniform scale: the cards are never stretched, only brought near.
            Assert.Equal(track.ScaleX, track.ScaleY);
        }

        var nearTrack = Track(timeline, near);
        var leftTrack = Track(timeline, left);
        var rightTrack = Track(timeline, right);

        // The first card opens the carousel at the near point: centered, square-on, fully opaque.
        Assert.Equal(FocalX, At(nearTrack, AnimationProperty.PositionX, 0), 6);
        Assert.Equal(0.0, At(nearTrack, AnimationProperty.RotateY, 0), 6);
        Assert.Equal(1.0, At(nearTrack, AnimationProperty.Opacity, 0), 6);

        // The other two sit evenly spaced on the far half, so they share a depth, a magnification and
        // a fog level — the synchronization the carousel is for.
        Assert.Equal(At(leftTrack, AnimationProperty.ScaleX, 0), At(rightTrack, AnimationProperty.ScaleX, 0), 6);
        Assert.Equal(At(leftTrack, AnimationProperty.Opacity, 0), At(rightTrack, AnimationProperty.Opacity, 0), 6);
        Assert.True(At(nearTrack, AnimationProperty.ScaleX, 0) > At(leftTrack, AnimationProperty.ScaleX, 0));
        Assert.True(At(nearTrack, AnimationProperty.Opacity, 0) > At(leftTrack, AnimationProperty.Opacity, 0));
        Assert.InRange(At(leftTrack, AnimationProperty.Opacity, 0), 0.5, 0.53);
        // Their yaw is opposite because they are on opposite sides of the ring.
        Assert.True(At(leftTrack, AnimationProperty.RotateY, 0) * At(rightTrack, AnimationProperty.RotateY, 0) < 0);

        // The rows survive: the ring is a wall of cards, not a scatter.
        Assert.Equal(120.0, Layer(document, near).Transform.Center.Y, 6);
        Assert.Equal(280.0, Layer(document, right).Transform.Center.Y, 6);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void OrbitCarouselClampsTheRingToTheCanvas()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var card = AddCard(document, new PointD(FocalX, 100));
        var second = AddCard(document, new PointD(FocalX, 220));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        // A ring wider than the canvas is clamped to the stage rather than refused for being generous.
        Assert.True(PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, [card, second], 0, 24, 5000));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var track = Track(Timeline(document), card);
        double widest = StageWidth * 0.42;
        Assert.All(track.PositionX, key => Assert.InRange(key.Value, FocalX - widest - 1e-9, FocalX + widest + 1e-9));
        // Clamped or not, it is still a ring: the card sweeps most of the usable stage, not a dot.
        Assert.True(track.PositionX.Max(key => key.Value) - track.PositionX.Min(key => key.Value) > StageWidth * 0.8);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    // --- Comic page flip ---

    [Fact]
    public void ComicPageFlipSwapsFacesExactlyOnTheMidpoint()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var front = AddCard(document, new PointD(FocalX, FocalY));
        var back = AddCard(document, new PointD(FocalX, FocalY));
        Assert.True(document.SetVisible(back, false));
        double pageWidth = Layer(document, front).Transform.Size.Width;
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(PerspectiveShowcaseLibrary.ApplyComicPageFlip(document, front, back, 10, 18));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var timeline = Timeline(document);
        var frontTrack = Track(timeline, front);
        var backTrack = Track(timeline, back);
        const int seam = 10 + 18 / 2, end = 10 + 18;

        // The front page starts square-on and is edge-on at the crease.
        Assert.Equal(0.0, At(frontTrack, AnimationProperty.RotateY, 10), 6);
        Assert.Equal(85.0, At(frontTrack, AnimationProperty.RotateY, seam), 6);
        // The crease slant, the shortened lens and the slide toward the hinge all peak there.
        Assert.Equal(4.0, At(frontTrack, AnimationProperty.RotateX, seam), 6);
        Assert.Equal(900.0 * 0.71, At(frontTrack, AnimationProperty.Perspective, seam), 6);
        Assert.Equal(FocalX - pageWidth * 0.08, At(frontTrack, AnimationProperty.PositionX, seam), 6);
        // The yaw does the foreshortening, so the page is never scaled by hand.
        Assert.Empty(frontTrack.ScaleX);
        Assert.Empty(frontTrack.ScaleY);

        // The seam is one frame wide: full plate up to seam - 1, gone on the seam itself.
        Assert.Equal(1.0, At(frontTrack, AnimationProperty.Opacity, 10), 6);
        Assert.Equal(1.0, At(frontTrack, AnimationProperty.Opacity, seam - 1), 6);
        Assert.Equal(0.0, At(frontTrack, AnimationProperty.Opacity, seam), 6);

        // The back face is hidden until that frame, then takes over at the identical edge-on pose.
        Assert.Equal(0.0, At(backTrack, AnimationProperty.Opacity, seam - 1), 6);
        Assert.Equal(1.0, At(backTrack, AnimationProperty.Opacity, seam), 6);
        Assert.Equal(85.0, At(backTrack, AnimationProperty.RotateY, seam), 6);
        Assert.Equal(900.0 * 0.71, At(backTrack, AnimationProperty.Perspective, seam), 6);

        // ... and unfolds to square-on on the last frame inside the clip: the second half of the turn.
        Assert.Equal(0.0, At(backTrack, AnimationProperty.RotateY, end - 1), 6);
        Assert.Equal(900.0, At(backTrack, AnimationProperty.Perspective, end - 1), 6);
        Assert.Equal(FocalX, At(backTrack, AnimationProperty.PositionX, end - 1), 6);
        Assert.All(frontTrack.RotateY, key => Assert.InRange(key.Frame, 10, seam));
        Assert.All(backTrack.RotateY, key => Assert.InRange(key.Frame, seam, end - 1));

        // Both faces were made visible; the turn is one undo step.
        Assert.True(Layer(document, back).IsVisible);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.False(Layer(document, back).IsVisible);

        // An odd length puts the seam on the middle frame of the integer span, never on a rounded one.
        var oddFront = AddCard(document, new PointD(FocalX, FocalY));
        var oddBack = AddCard(document, new PointD(FocalX, FocalY));
        string beforeOdd = ManifestJson.Serialize(document.Snapshot.Manifest);
        Assert.True(PerspectiveShowcaseLibrary.ApplyComicPageFlip(document, oddFront, oddBack, 4, 17));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var oddTimeline = Timeline(document);
        int oddSeam = 4 + 17 / 2;
        Assert.Equal(1.0, At(Track(oddTimeline, oddFront), AnimationProperty.Opacity, oddSeam - 1), 6);
        Assert.Equal(0.0, At(Track(oddTimeline, oddFront), AnimationProperty.Opacity, oddSeam), 6);
        Assert.Equal(0.0, At(Track(oddTimeline, oddBack), AnimationProperty.Opacity, oddSeam - 1), 6);
        Assert.Equal(1.0, At(Track(oddTimeline, oddBack), AnimationProperty.Opacity, oddSeam), 6);

        Assert.True(document.Undo());
        Assert.Equal(beforeOdd, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    // --- Refusals ---

    [Fact]
    public void InvalidInputReturnsFalseWithoutTouchingTheDocumentOrHistory()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var card = AddCard(document, new PointD(FocalX, FocalY));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        int layerCount = document.LayerCount;

        // Floating tilt: unknown or empty layer, empty window, NaN or out-of-range amplitudes, a
        // focal length the renderer cannot use.
        Assert.False(PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, Guid.NewGuid(), 0, 30));
        Assert.False(PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, Guid.Empty, 0, 30));
        Assert.False(PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, card, 10, 10));
        Assert.False(PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, card, 0, 1));
        Assert.False(PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, card, 0, 30, double.NaN));
        Assert.False(PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, card, 0, 30, 0));
        Assert.False(PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, card, 0, 30, 60));
        Assert.False(PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, card, 0, 30, 14, 18, 50));
        Assert.False(PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, card, 0, ProjectTimeline.MaxFrames + 1));

        // Carousel: a missing list, too few or too many cards, duplicates, a stranger, a radius the
        // ring cannot use, a focal length outside the renderer's range, a window that holds no frames.
        Assert.False(PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, null!, 0, 48));
        Assert.False(PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, [], 0, 48));
        Assert.False(PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, [card], 0, 48));
        Assert.False(PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, [card, card], 0, 48));
        Assert.False(PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, [card, Guid.NewGuid()], 0, 48));
        Assert.False(PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, [card, Guid.Empty], 0, 48));
        Assert.False(PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document,
            Enumerable.Range(0, PerspectiveShowcaseLibrary.MaxCarouselLayers + 1).Select(_ => Guid.NewGuid()).ToArray(), 0, 48));
        Assert.False(PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, [card, Guid.NewGuid()], 0, 48, 0));
        Assert.False(PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, [card, Guid.NewGuid()], 0, 48, double.NaN));
        Assert.False(PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, [card, Guid.NewGuid()], 0, 48, 200, 0));
        Assert.False(PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, [card, Guid.NewGuid()], 7, 7, 200, 950));

        // Page flip: the same page twice, an unknown or empty face, a turn with no room, a window the
        // timeline cannot hold.
        Assert.False(PerspectiveShowcaseLibrary.ApplyComicPageFlip(document, card, card, 0));
        Assert.False(PerspectiveShowcaseLibrary.ApplyComicPageFlip(document, Guid.Empty, Guid.NewGuid(), 0));
        Assert.False(PerspectiveShowcaseLibrary.ApplyComicPageFlip(document, card, Guid.NewGuid(), 0));
        Assert.False(PerspectiveShowcaseLibrary.ApplyComicPageFlip(document, card, Guid.NewGuid(), 0, 1));
        Assert.False(PerspectiveShowcaseLibrary.ApplyComicPageFlip(document, card, Guid.Empty, 0, 18));
        Assert.False(PerspectiveShowcaseLibrary.ApplyComicPageFlip(document, card, Guid.NewGuid(), ProjectTimeline.MaxFrames, 18));

        // Nothing was written, no timeline was created and no undo step was pushed: the import and
        // placement that built the card are still the only two steps to unwind.
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(layerCount, document.LayerCount);
        Assert.Null(document.Snapshot.Manifest.Timeline);
        Assert.True(document.Undo());
        Assert.True(document.Undo());
        Assert.Single(document.Snapshot.Manifest.Layers);
        Assert.True(document.CanRedo);
    }

    [Fact]
    public void LockedAndGroupedLayersAreRefused()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var card = AddCard(document, new PointD(FocalX, FocalY));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        // A card whose position is locked cannot carry the move, and the refusal writes nothing.
        Assert.True(document.SetLayerLocks(card, LayerLocks.Position));
        Assert.False(PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, card, 0, 30));
        Assert.False(PerspectiveShowcaseLibrary.ApplyComicPageFlip(document, card, Guid.NewGuid(), 0, 18));
        Assert.False(PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, [card, card], 0, 30));
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.True(document.SetLayerLocks(card, LayerLocks.None));

        // A folder is not a plane with pixels, so it cannot be tilted or orbited.
        var group = document.GroupLayers([card]);
        Assert.NotNull(group);
        Assert.False(PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, group!.Id, 0, 30));
        Assert.False(PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, [group.Id, card], 0, 30));
    }

    // --- Fixtures ---

    private static Surface Opaque(int width, int height)
    {
        var image = new Surface(width, height);
        Array.Fill(image.Pixels, (byte)255);
        return image;
    }

    private static Guid AddCard(EditorDocument document, PointD center, int width = 120, int height = 90)
    {
        var layer = document.ImportImage(Opaque(width, height), "Card");
        Assert.True(document.MoveLayerBy(layer.Id,
            center.X - layer.Transform.Center.X, center.Y - layer.Transform.Center.Y));
        return layer.Id;
    }

    private static ProjectLayerRecord Layer(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Layers.Single(layer => layer.Id == layerId);

    private static ProjectTimeline Timeline(EditorDocument document) =>
        document.Snapshot.Manifest.Timeline
        ?? throw new InvalidOperationException("The 3D showcase preset should have created a timeline.");

    private static LayerAnimationTrack Track(ProjectTimeline timeline, Guid layerId) =>
        timeline.Tracks.Single(track => track.LayerId == layerId);

    private static double At(LayerAnimationTrack track, AnimationProperty property, int frame) =>
        AnimationEvaluator.Sample(track.Keys(property), frame, 0);
}
