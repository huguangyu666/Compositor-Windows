using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The multi-picture layouts: the exact panel geometry a two-way split and the quadrant wall hand out,
/// the four corner positions of a picture-in-picture inset with its rounded mask, stroke and shadow,
/// the bar a divider lays through the gutter, one undo step per call, the window each layout owns, and
/// refusals that never touch the document or its history.
/// </summary>
public sealed class SplitScreenLayoutLibraryTests
{
    // A 640 x 360 stage keeps every layout comfortably inside the canvas.
    private const int StageWidth = 640, StageHeight = 360;

    // The default 8-pixel gutter halves into two 316-wide panels, or two 316 x 176 quadrants.
    private const double Gutter = 8;
    private const double PanelWidth = (StageWidth - Gutter) / 2;   // 316
    private const double CellHeight = (StageHeight - Gutter) / 2;  // 176

    // The inset's picture is 200 x 100, so its aspect ratio is exactly 2 and every expectation below
    // is whole arithmetic rather than a rounded coincidence.
    private const int InsetWidth = 200, InsetHeight = 100;
    private const double InsetFraction = .28;
    private const double InsetMargin = 28;

    [Fact]
    public void TwoWaySplitPlacesBothPanelsAndSlidesThemInFromOppositeEdges()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var left = AddCard(document, new PointD(300, 200));
        var right = AddCard(document, new PointD(340, 200));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, left, right, 10, 70));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var timeline = Timeline(document);
        // The window is 60 frames, so the entrance takes its first half and settles on frame 39. The
        // timeline grew only as far as it had to: it already held the requested range.
        Assert.True(timeline.DurationFrames >= 70);
        Assert.Equal(3, timeline.Tracks.Single(track => track.LayerId == left).PositionX.Count);

        var leftLayer = Layer(document, left);
        Assert.Equal(0, leftLayer.Transform.Origin.X, 6);
        Assert.Equal(0, leftLayer.Transform.Origin.Y, 6);
        Assert.Equal(PanelWidth, leftLayer.Transform.Size.Width, 6);
        Assert.Equal(StageHeight, leftLayer.Transform.Size.Height, 6);
        Assert.Equal(0, leftLayer.Transform.Rotation, 6);
        Assert.True(leftLayer.IsVisible);

        var rightLayer = Layer(document, right);
        // The gap between the two panels is exactly the gutter: the right panel starts where the left
        // one ends plus the gutter, and runs to the frame's right edge.
        Assert.Equal(StageWidth - PanelWidth, rightLayer.Transform.Origin.X, 6);
        Assert.Equal(leftLayer.Transform.Origin.X + leftLayer.Transform.Size.Width + Gutter, rightLayer.Transform.Origin.X, 6);
        Assert.Equal(StageWidth, rightLayer.Transform.Origin.X + rightLayer.Transform.Size.Width, 6);
        Assert.Equal(PanelWidth, rightLayer.Transform.Size.Width, 6);

        var leftTrack = Track(timeline, left);
        var leftKeys = leftTrack.PositionX;
        // Two pictures parked outside the frame, then a smooth settle onto their own panels, then the
        // panel holds for the rest of the clip.
        Assert.Equal(10, leftKeys[0].Frame);
        Assert.Equal(39, leftKeys[1].Frame);
        Assert.Equal(10 + 60 - 1, leftKeys[2].Frame);
        Assert.Equal(PanelWidth / 2 - (PanelWidth + Gutter), leftKeys[0].Value, 6);
        Assert.Equal(PanelWidth / 2, leftKeys[1].Value, 6);
        Assert.Equal(PanelWidth / 2, leftKeys[2].Value, 6);
        Assert.All(leftKeys, key => Assert.Equal("smooth", key.Interpolation));
        Assert.All(leftKeys, key => Assert.True(key.Value <= PanelWidth / 2));

        var rightKeys = Track(timeline, right).PositionX;
        Assert.Equal(StageWidth - PanelWidth / 2 + (PanelWidth + Gutter), rightKeys[0].Value, 6);
        Assert.Equal(StageWidth - PanelWidth / 2, rightKeys[1].Value, 6);
        Assert.Equal(StageWidth - PanelWidth / 2, rightKeys[2].Value, 6);
        Assert.All(rightKeys, key => Assert.True(key.Value >= StageWidth - PanelWidth / 2));

        // The clip is the window itself, and nothing slides on the other axis.
        Assert.Equal((10, 70), (leftTrack.InFrame, leftTrack.OutFrame));
        Assert.Equal((10, 70), (Track(timeline, right).InFrame, Track(timeline, right).OutFrame));
        Assert.Empty(leftTrack.PositionY);
        Assert.Empty(leftTrack.Rotation);

        // Frame by frame: both panels are off before the window and on once it opens.
        Assert.False(Visible(document, left, 9));
        Assert.True(Visible(document, left, 10));
        Assert.True(Visible(document, right, 69));
        Assert.False(Visible(document, right, 70));

        // The entrance eases through the middle of its slide instead of jumping there.
        double middle = AnimationEvaluator.Sample(leftKeys, 25, 0);
        Assert.InRange(middle, leftKeys[0].Value + 1, PanelWidth / 2 - 1);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Null(document.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void TwoWaySplitStacksThePanelsWhenTheDividerIsHorizontal()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var top = AddCard(document, new PointD(320, 90));
        var bottom = AddCard(document, new PointD(320, 270));

        Assert.True(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, top, bottom, 0, 40,
            vertical: false, gutterPx: 12));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        double panelHeight = (StageHeight - 12) / 2;
        var topLayer = Layer(document, top);
        Assert.Equal(0, topLayer.Transform.Origin.Y, 6);
        Assert.Equal(StageWidth, topLayer.Transform.Size.Width, 6);
        Assert.Equal(panelHeight, topLayer.Transform.Size.Height, 6);

        var bottomLayer = Layer(document, bottom);
        Assert.Equal(StageHeight - panelHeight, bottomLayer.Transform.Origin.Y, 6);
        Assert.Equal(panelHeight, bottomLayer.Transform.Size.Height, 6);
        // A horizontal divider separates the panels by the same gutter it was asked for.
        Assert.Equal(12, bottomLayer.Transform.Origin.Y - (topLayer.Transform.Origin.Y + topLayer.Transform.Size.Height), 6);

        var timeline = Timeline(document);
        var topKeys = Track(timeline, top).PositionY;
        Assert.Equal(3, topKeys.Count);
        Assert.Equal(panelHeight / 2 - (panelHeight + 12), topKeys[0].Value, 6);
        Assert.Equal(panelHeight / 2, topKeys[1].Value, 6);
        Assert.Empty(Track(timeline, top).PositionX);

        var bottomKeys = Track(timeline, bottom).PositionY;
        Assert.Equal(StageHeight - panelHeight / 2 + (panelHeight + 12), bottomKeys[0].Value, 6);
        Assert.Equal(StageHeight - panelHeight / 2, bottomKeys[1].Value, 6);
    }

    [Fact]
    public void TwoWaySplitWithoutTheSlideWritesNothingButTheClips()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var left = AddCard(document, new PointD(300, 200));
        var right = AddCard(document, new PointD(340, 200));

        Assert.True(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, left, right, 0, 48, animateSlideIn: false));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var timeline = Timeline(document);
        foreach (var layerId in new[] { left, right })
        {
            var track = Track(timeline, layerId);
            Assert.Equal((0, 48), (track.InFrame, track.OutFrame));
            // Nothing was animated before, so nothing needs pinning: the placements alone hold.
            Assert.Empty(track.PositionX);
            Assert.Empty(track.PositionY);
            Assert.Empty(track.ScaleX);
            Assert.Empty(track.Rotation);
        }
        Assert.Equal(PanelWidth, Layer(document, left).Transform.Size.Width, 6);
        Assert.Equal(StageWidth - PanelWidth, Layer(document, right).Transform.Origin.X, 6);
    }

    [Fact]
    public void FourQuadrantGridLaysOutTheReactionWallRowMajor()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var ids = new[]
        {
            AddCard(document, new PointD(100, 80)), AddCard(document, new PointD(300, 80)),
            AddCard(document, new PointD(100, 300)), AddCard(document, new PointD(300, 300)),
        };
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, ids, 6, 96));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var expected = new[]
        {
            new PointD(0, 0), new PointD(StageWidth - PanelWidth, 0),
            new PointD(0, StageHeight - CellHeight), new PointD(StageWidth - PanelWidth, StageHeight - CellHeight),
        };
        for (int index = 0; index < ids.Length; index++)
        {
            var layer = Layer(document, ids[index]);
            Assert.Equal(expected[index].X, layer.Transform.Origin.X, 6);
            Assert.Equal(expected[index].Y, layer.Transform.Origin.Y, 6);
            // Every cell is the same box, so the wall is a true grid and not four different crops.
            Assert.Equal(PanelWidth, layer.Transform.Size.Width, 6);
            Assert.Equal(CellHeight, layer.Transform.Size.Height, 6);
            Assert.True(layer.IsVisible);
            // The gutters on both axes are the one the caller asked for: the left column ends a gutter
            // before the right one starts, and the top row ends a gutter before the bottom row does.
            if (index % 2 == 0)
                Assert.Equal(StageWidth - PanelWidth, layer.Transform.Origin.X + layer.Transform.Size.Width + Gutter, 6);
            else
                Assert.Equal(StageWidth, layer.Transform.Origin.X + layer.Transform.Size.Width, 6);
            if (index < 2)
                Assert.Equal(StageHeight - CellHeight, layer.Transform.Origin.Y + layer.Transform.Size.Height + Gutter, 6);
            else
                Assert.Equal(StageHeight, layer.Transform.Origin.Y + layer.Transform.Size.Height, 6);
        }

        var timeline = Timeline(document);
        foreach (var id in ids)
        {
            var track = Track(timeline, id);
            Assert.Equal((6, 96), (track.InFrame, track.OutFrame));
            // The wall is a placement: a layer that carried no keys gains none.
            Assert.Empty(track.PositionX);
            Assert.Empty(track.PositionY);
        }

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Null(document.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void PictureInPictureLandsInEachOfTheFourCorners()
    {
        // 640 wide at .28 is 179.2 across; the 2:1 picture is therefore 89.6 tall. Both stay well
        // inside the 584 x 304 area the 28-pixel margin leaves, so the corner is the only variable.
        double boxWidth = StageWidth * InsetFraction, boxHeight = boxWidth / 2;
        var corners = new (string Text, SplitScreenCorner Corner, double X, double Y)[]
        {
            ("top-left", SplitScreenCorner.TopLeft, InsetMargin, InsetMargin),
            ("top-right", SplitScreenCorner.TopRight, StageWidth - InsetMargin - boxWidth, InsetMargin),
            ("bottom-left", SplitScreenCorner.BottomLeft, InsetMargin, StageHeight - InsetMargin - boxHeight),
            ("bottom-right", SplitScreenCorner.BottomRight, StageWidth - InsetMargin - boxWidth, StageHeight - InsetMargin - boxHeight),
        };

        foreach (var (text, corner, x, y) in corners)
        {
            var document = EditorDocument.Create(StageWidth, StageHeight);
            var inset = AddCard(document, new PointD(320, 180), InsetWidth, InsetHeight);

            Assert.True(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, inset, 0, 60, text));
            ProjectValidator.Validate(document.Snapshot.Manifest);

            var layer = Layer(document, inset);
            Assert.Equal(x, layer.Transform.Origin.X, 6);
            Assert.Equal(y, layer.Transform.Origin.Y, 6);
            Assert.Equal(boxWidth, layer.Transform.Size.Width, 6);
            // The picture keeps its own proportions: an inset is a shrunken picture, never a squashed one.
            Assert.Equal(layer.Transform.Size.Width / InsetWidth * InsetHeight, layer.Transform.Size.Height, 6);
            // Both edges the corner touches keep exactly the margin.
            if (x == InsetMargin) Assert.Equal(InsetMargin, layer.Transform.Origin.X, 6);
            else Assert.Equal(InsetMargin, StageWidth - (layer.Transform.Origin.X + layer.Transform.Size.Width), 6);
            if (y == InsetMargin) Assert.Equal(InsetMargin, layer.Transform.Origin.Y, 6);
            else Assert.Equal(InsetMargin, StageHeight - (layer.Transform.Origin.Y + layer.Transform.Size.Height), 6);

            // The corner the caller named is the one the picture went to.
            Assert.True(SplitScreenLayoutLibrary.TryParseCorner(text, out var parsed));
            Assert.Equal(corner, parsed);
            Assert.Equal(text, SplitScreenLayoutLibrary.Name(parsed));

            // Rounded corners: a mask on the layer's own pixel grid, opaque in the middle and open in
            // the corners, so the artwork itself is never rewritten.
            Assert.NotNull(layer.MaskFile);
            Assert.True(layer.MaskEnabled);
            var mask = document.Snapshot.Masks[inset];
            Assert.Equal(InsetWidth, mask.Width);
            Assert.Equal(InsetHeight, mask.Height);
            Assert.Equal(255, mask.Pixels[mask.Width / 2 + (mask.Height / 2) * mask.Width]);
            Assert.Equal(255, mask.Pixels[mask.Width - 1 + (mask.Height / 2) * mask.Width]);
            Assert.Equal(0, mask.Pixels[0]);
            Assert.Equal(0, mask.Pixels[mask.Width - 1]);
            Assert.Equal(0, mask.Pixels[0 + (mask.Height - 1) * mask.Width]);

            // Stroke and shadow, sized into the layer's pixels: a fixed number would be invisible on a
            // 4000-pixel photo and enormous on a thumbnail, so the inset derives them from its own size.
            var effects = LayerEffects.Parse(layer.Effects);
            Assert.NotNull(effects);
            Assert.NotNull(effects.Stroke);
            Assert.NotNull(effects.Shadow);
            Assert.Equal(2, effects.Stroke.Size, 6);
            Assert.Equal(6, effects.Shadow.Distance, 6);
            Assert.Equal(9, effects.Shadow.Blur, 6);
            Assert.True(effects.Stroke.Opacity > 0);
            Assert.True(effects.Shadow.Opacity > 0);

            var track = Track(Timeline(document), inset);
            Assert.Equal((0, 60), (track.InFrame, track.OutFrame));
            Assert.Empty(track.PositionX);
        }
    }

    [Fact]
    public void PictureInPictureShrinksATallInsetToFitInsideTheMargin()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        // A 100 x 400 picture at .95 of 640 would be 608 wide and 2432 tall, far past the margin.
        var inset = AddCard(document, new PointD(320, 180), 100, 400);

        Assert.True(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, inset, 0, 30,
            "bottom-right", widthFrac: .95, marginPx: 20));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var layer = Layer(document, inset);
        // The height hits the margin first, and the width follows the picture's own aspect ratio.
        Assert.Equal(StageHeight - 2 * 20, layer.Transform.Size.Height, 6);
        Assert.Equal(layer.Transform.Size.Height / 4, layer.Transform.Size.Width, 6);
        Assert.Equal(20, StageHeight - (layer.Transform.Origin.Y + layer.Transform.Size.Height), 6);
        Assert.Equal(20, StageWidth - (layer.Transform.Origin.X + layer.Transform.Size.Width), 6);
    }

    [Fact]
    public void PictureInPictureKeepsAMaskAndEffectsTheLayerAlreadyCarries()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var inset = AddCard(document, new PointD(320, 180), InsetWidth, InsetHeight);
        var painted = new MaskSurface(InsetWidth, InsetHeight);
        Array.Fill(painted.Pixels, (byte)128);
        Assert.True(document.AddRasterMask(inset, painted));
        var stroke = new LayerEffects
        {
            Stroke = new StrokeEffect { Size = 9, Red = 1, Green = 0, Blue = 0, Opacity = 1 },
        };
        Assert.True(document.SetLayerEffects(inset, stroke));

        Assert.True(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, inset, 0, 30));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The painted mask is somebody's work, and the caller's own red stroke wins over the default.
        var mask = document.Snapshot.Masks[inset];
        Assert.Equal((byte)128, mask.Pixels[mask.Width / 2 + (mask.Height / 2) * mask.Width]);
        var effects = LayerEffects.Parse(Layer(document, inset).Effects);
        Assert.NotNull(effects);
        Assert.Equal(9, effects.Stroke!.Size, 6);
        Assert.Equal(1, effects.Stroke.Red, 6);
        // The missing shadow is still added: an inset without one sits flat on the picture behind it.
        Assert.NotNull(effects.Shadow);
    }

    [Fact]
    public void DividerBarsFillTheGutterWithATopmostLayer()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var left = AddCard(document, new PointD(150, 180));
        var right = AddCard(document, new PointD(490, 180));
        Assert.True(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, left, right, 0, 48, animateSlideIn: false));
        int layersBefore = document.LayerCount;
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(SplitScreenLayoutLibrary.ApplySplitDividerBars(document, 0, 48));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.Equal(layersBefore + 1, document.LayerCount);

        var bar = document.Snapshot.Manifest.Layers[^1];
        // A full-height ribbon down the exact middle of the frame, 8 pixels thick like the gutter.
        Assert.Equal(SplitScreenLayoutLibrary.DividerLayerName, bar.Name);
        Assert.Equal((StageWidth - Gutter) / 2, bar.Transform.Origin.X, 6);
        Assert.Equal(0, bar.Transform.Origin.Y, 6);
        Assert.Equal(Gutter, bar.Transform.Size.Width, 6);
        Assert.Equal(StageHeight, bar.Transform.Size.Height, 6);
        Assert.True(bar.IsVisible);
        // The default is an opaque white bar: an opaque pixel in every channel.
        var pixels = document.Snapshot.Images[bar.Id].Pixels;
        Assert.Equal((byte)255, pixels[0]);
        Assert.Equal((byte)255, pixels[1]);
        Assert.Equal((byte)255, pixels[2]);
        Assert.Equal((byte)255, pixels[3]);
        Assert.Equal((0, 48), (Track(Timeline(document), bar.Id).InFrame, Track(Timeline(document), bar.Id).OutFrame));

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void DividerBarsCrossTheFrameWhenTheDividerIsNotVertical()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);

        Assert.True(SplitScreenLayoutLibrary.ApplySplitDividerBars(document, 12, 36, vertical: false,
            thicknessPx: 20, color: new ColorRgba(.2, .4, .6, .5)));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var bar = document.Snapshot.Manifest.Layers[^1];
        Assert.Equal(StageWidth, bar.Transform.Size.Width, 6);
        Assert.Equal(20, bar.Transform.Size.Height, 6);
        Assert.Equal((StageHeight - 20) / 2, bar.Transform.Origin.Y, 6);
        Assert.Equal(0, bar.Transform.Origin.X, 6);

        // A translucent color is baked into premultiplied pixels: half alpha, channels times alpha.
        var pixels = document.Snapshot.Images[bar.Id].Pixels;
        Assert.Equal((byte)128, pixels[3]);
        Assert.Equal((byte)26, pixels[0]);
        Assert.Equal((byte)51, pixels[1]);
        Assert.Equal((byte)77, pixels[2]);
    }

    [Fact]
    public void EveryLayoutIsExactlyOneUndoStep()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var layers = new[]
        {
            AddCard(document, new PointD(120, 90)), AddCard(document, new PointD(320, 90)),
            AddCard(document, new PointD(120, 270)), AddCard(document, new PointD(320, 270)),
        };
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, layers[0], layers[1], 0, 40));
        string split = ManifestJson.Serialize(document.Snapshot.Manifest);
        Assert.True(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, layers, 40, 80));
        Assert.True(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, layers[2], 0, 40));
        Assert.True(SplitScreenLayoutLibrary.ApplySplitDividerBars(document, 0, 40));

        Assert.True(document.Undo());
        Assert.True(document.Undo());
        Assert.True(document.Undo());
        Assert.Equal(split, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.True(document.CanRedo);
    }

    [Fact]
    public void EachLayoutOwnsItsWindowAndTheseItsPose()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var left = AddCard(document, new PointD(300, 200));
        var right = AddCard(document, new PointD(340, 200));
        Assert.True(document.SetAnimationSettings(120, 24, true));
        // One key before the window and one after it: the split owns the range between them, and the
        // keys outside it survive untouched.
        Assert.True(document.SetAnimationKeys(left, 5, Keys((AnimationProperty.PositionX, 100))));
        Assert.True(document.SetAnimationKeys(left, 100, Keys((AnimationProperty.PositionX, 500))));

        Assert.True(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, left, right, 20, 60, animateSlideIn: false));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var keys = Track(Timeline(document), left).PositionX;
        Assert.Equal(new[] { 5, 20, 59, 100 }, keys.Select(key => key.Frame));
        Assert.Equal(new double[] { 100, PanelWidth / 2, PanelWidth / 2, 500 }, keys.Select(key => key.Value));
        // The old curves inside the window are gone, so nothing drags the panel off its own frame.
        Assert.DoesNotContain(keys, key => key.Frame > 20 && key.Frame < 59);
        Assert.Equal(PanelWidth / 2, AnimationEvaluator.Sample(keys, 30, 0), 6);
    }

    [Fact]
    public void InvalidArgumentsAreRefusedWithoutTouchingTheDocumentOrTheHistory()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var free = AddCard(document, new PointD(150, 120));
        var second = AddCard(document, new PointD(320, 160));
        var third = AddCard(document, new PointD(480, 200));
        var fourth = AddCard(document, new PointD(200, 260));
        var locked = AddCard(document, new PointD(300, 120));
        var grouped = AddCard(document, new PointD(400, 220));
        var folder = document.GroupLayers(grouped) ?? throw new InvalidOperationException("The folder was not created.");
        var adjustment = document.AddAdjustment(AdjustmentKind.Exposure);
        Assert.True(document.SetLayerLocks(locked, LayerLocks.Position));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        int layerCount = document.LayerCount;

        // Two-way split: empty, identical and unknown ids, every kind of layer a panel cannot take, a
        // window that is not a window, a gutter that is not a length, and a gutter that eats the panels.
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, Guid.Empty, second, 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, free, free, 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, free, Guid.NewGuid(), 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, folder.Id, second, 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, adjustment.Id, second, 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, locked, second, 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, free, locked, 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, free, second, -1, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, free, second, 0, 1));
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, free, second, 0, ProjectTimeline.MaxFrames + 1));
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, free, second, 0, 40, gutterPx: -1));
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, free, second, 0, 40, gutterPx: double.NaN));
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, free, second, 0, 40, gutterPx: double.PositiveInfinity));
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, free, second, 0, 40, gutterPx: 5000));
        Assert.False(SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, free, second, 0, 40, gutterPx: StageWidth));

        // Reaction wall: anything but four distinct drawable layers.
        Assert.False(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, [], 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, [free, second, third], 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, [free, second, third, fourth, locked], 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, [free, free, third, fourth], 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, [free, second, third, Guid.NewGuid()], 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, [free, second, third, folder.Id], 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, [free, second, third, adjustment.Id], 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, [free, second, third, locked], 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, [free, second, third, fourth], -1, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, [free, second, third, fourth], 0, 0));
        Assert.False(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, [free, second, third, fourth], 0, 40, gutterPx: -0.5));
        Assert.False(SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, [free, second, third, fourth], 0, 40, gutterPx: StageHeight));

        // Inset: a bad corner, a fraction or margin outside its range, and a layer it cannot place.
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, free, 0, 40, "middle"));
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, free, 0, 40, corner: ""));
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, Guid.Empty, 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, Guid.NewGuid(), 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, folder.Id, 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, adjustment.Id, 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, locked, 0, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, free, -1, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, free, 0, 0));
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, free, 0, 40, widthFrac: 0));
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, free, 0, 40, widthFrac: 1.5));
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, free, 0, 40, widthFrac: double.NaN));
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, free, 0, 40, marginPx: -1));
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, free, 0, 40, marginPx: 400));
        Assert.False(SplitScreenLayoutLibrary.ApplyPictureInPicture(document, free, 0, 40, marginPx: double.PositiveInfinity));

        // Divider: a thickness that is not a length, one thicker than the frame, and a color off the scale.
        Assert.False(SplitScreenLayoutLibrary.ApplySplitDividerBars(document, -1, 40));
        Assert.False(SplitScreenLayoutLibrary.ApplySplitDividerBars(document, 0, 0));
        Assert.False(SplitScreenLayoutLibrary.ApplySplitDividerBars(document, 0, 40, thicknessPx: 0));
        Assert.False(SplitScreenLayoutLibrary.ApplySplitDividerBars(document, 0, 40, thicknessPx: double.NaN));
        Assert.False(SplitScreenLayoutLibrary.ApplySplitDividerBars(document, 0, 40, thicknessPx: 5000));
        Assert.False(SplitScreenLayoutLibrary.ApplySplitDividerBars(document, 0, 40, thicknessPx: StageWidth + 1));
        Assert.False(SplitScreenLayoutLibrary.ApplySplitDividerBars(document, 0, 40, color: new ColorRgba(1.5, 0, 0)));
        Assert.False(SplitScreenLayoutLibrary.ApplySplitDividerBars(document, 0, 40, color: new ColorRgba(0, 0, 0, -0.1)));
        Assert.False(SplitScreenLayoutLibrary.ApplySplitDividerBars(document, 0, 40, color: new ColorRgba(double.NaN, 0, 0)));

        // Nothing was written, no timeline was invented, and no undo step was pushed.
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(layerCount, document.LayerCount);
        Assert.Null(document.Snapshot.Manifest.Timeline);
        Assert.True(document.Undo());
        Assert.Equal(layerCount - 1, document.LayerCount);
        Assert.Null(document.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void CornerSpellingsAllNameTheSameCorner()
    {
        Assert.True(SplitScreenLayoutLibrary.TryParseCorner("bottom-right", out var corner));
        Assert.Equal(SplitScreenCorner.BottomRight, corner);
        Assert.True(SplitScreenLayoutLibrary.TryParseCorner("BottomRight", out corner));
        Assert.Equal(SplitScreenCorner.BottomRight, corner);
        Assert.True(SplitScreenLayoutLibrary.TryParseCorner("  BR ", out corner));
        Assert.Equal(SplitScreenCorner.BottomRight, corner);
        Assert.True(SplitScreenLayoutLibrary.TryParseCorner("left-top", out corner));
        Assert.Equal(SplitScreenCorner.TopLeft, corner);
        Assert.True(SplitScreenLayoutLibrary.TryParseCorner("tr", out corner));
        Assert.Equal(SplitScreenCorner.TopRight, corner);
        Assert.True(SplitScreenLayoutLibrary.TryParseCorner("bottom_left", out corner));
        Assert.Equal(SplitScreenCorner.BottomLeft, corner);

        Assert.False(SplitScreenLayoutLibrary.TryParseCorner(null, out _));
        Assert.False(SplitScreenLayoutLibrary.TryParseCorner("", out _));
        Assert.False(SplitScreenLayoutLibrary.TryParseCorner("middle", out _));
        Assert.False(SplitScreenLayoutLibrary.TryParseCorner("top", out _));
        Assert.Equal(4, SplitScreenLayoutLibrary.CornerNames.Count);
    }

    // --- Fixtures ---

    private static Surface Opaque(int width, int height)
    {
        var image = new Surface(width, height);
        Array.Fill(image.Pixels, (byte)255);
        return image;
    }

    private static Guid AddCard(EditorDocument document, PointD center, int width = 100, int height = 60)
    {
        var layer = document.ImportImage(Opaque(width, height), "Card");
        Assert.True(document.MoveLayerBy(layer.Id, center.X - layer.Transform.Center.X, center.Y - layer.Transform.Center.Y));
        return layer.Id;
    }

    private static Dictionary<AnimationProperty, double> Keys(params (AnimationProperty Property, double Value)[] values)
        => values.ToDictionary(entry => entry.Property, entry => entry.Value);

    private static ProjectTimeline Timeline(EditorDocument document) =>
        document.Snapshot.Manifest.Timeline ?? throw new InvalidOperationException("The layout should have created a timeline.");

    private static LayerAnimationTrack Track(ProjectTimeline timeline, Guid layerId) =>
        timeline.Tracks.Single(track => track.LayerId == layerId);

    private static ProjectLayerRecord Layer(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Layers.Single(layer => layer.Id == layerId);

    /// <summary>Whether the layer renders on that frame, once its clip is taken into account.</summary>
    private static bool Visible(EditorDocument document, Guid layerId, int frame) =>
        AnimationEvaluator.Evaluate(document.Snapshot, frame).Manifest.Layers.Single(layer => layer.Id == layerId).IsVisible;
}
