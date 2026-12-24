using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The four branding marks: the corner bug's four anchors, its fade and the plate under it; the
/// screener watermark's row-by-column lattice, the count of tiles it writes and the one rotation they
/// all share; the social bar's two bottom corners with the handle inside the bar; and the review
/// slate's stacked version, readout and note with a timecode that matches the window. Then the
/// contract every one of them shares — a clip closed on <c>[startFrame, endFrame)</c>, keys that never
/// leave that window, no visible layer on a frame outside it, a manifest that passes the project
/// validator, and exactly one Undo step that restores the document the call found.
/// </summary>
public sealed class WatermarkAndBrandingLibraryTests
{
    private const int Width = 640;
    private const int Height = 360;
    private const int Fps = WatermarkAndBrandingLibrary.DefaultFramesPerSecond;

    // --- corner channel bug ---

    [Fact]
    public void CornerBugPinsThePlateAndTheLabelToTheTopRightByDefault()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = WatermarkAndBrandingLibrary.ApplyCornerChannelBug(doc, "ORBIT ONE", 12, 132);
        var written = result!;

        Assert.NotNull(result);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal("channel-bug", written.Operation);
        // The plate and the copy on it.
        Assert.Equal(2, written.LayerCount);
        Assert.Equal(layersBefore + 2, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(12, written.StartFrame);
        Assert.Equal(132, written.EndFrame);

        var plate = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Channel Bug Plate");
        var label = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Channel Bug Label");
        Assert.Equal("ORBIT ONE", label.Text!.Content);
        // The copy sits on the plate, not beside it.
        Assert.Equal(plate.Transform.Center.X, label.Transform.Center.X, 6);
        Assert.Equal(plate.Transform.Center.Y, label.Transform.Center.Y, 6);
        // Top right: right of the middle and above it, and the plate inside the frame.
        Assert.True(label.Transform.Center.X > Width / 2.0);
        Assert.True(label.Transform.Center.Y < Height / 2.0);
        Assert.InRange(plate.Transform.Origin.X, 0.0, Width * 1.0);
        Assert.InRange(plate.Transform.Origin.Y, 0.0, Height * 1.0);
        Assert.True(plate.Transform.Origin.X + plate.Transform.Size.Width <= Width);
        Assert.True(plate.Transform.Origin.Y + plate.Transform.Size.Height <= Height);

        Assert.Equal(plate.Id, written.LayerIds[0]);
        Assert.Equal(label.Id, written.LayerIds[1]);
        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void CornerBugHonorsAllFourAnchors()
    {
        var corners = new (string Name, bool Left, bool Top)[]
        {
            ("top-left", true, true),
            ("top-right", false, true),
            ("bottom-left", true, false),
            ("bottom-right", false, false),
        };
        foreach (var (name, left, top) in corners)
        {
            var doc = Document();
            Assert.NotNull(WatermarkAndBrandingLibrary.ApplyCornerChannelBug(doc, "ORBIT ONE", 0, 40, name));
            ProjectValidator.Validate(doc.Snapshot.Manifest);

            var plate = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Channel Bug Plate");
            var center = plate.Transform.Center;
            if (left) Assert.True(center.X < Width / 2.0, $"{name} is not on the left");
            else Assert.True(center.X > Width / 2.0, $"{name} is not on the right");
            if (top) Assert.True(center.Y < Height / 2.0, $"{name} is not at the top");
            else Assert.True(center.Y > Height / 2.0, $"{name} is not at the bottom");
            // Every anchor keeps the plate wholly inside the frame.
            Assert.True(plate.Transform.Origin.X >= 0, name);
            Assert.True(plate.Transform.Origin.Y >= 0, name);
            Assert.True(plate.Transform.Origin.X + plate.Transform.Size.Width <= Width, name);
            Assert.True(plate.Transform.Origin.Y + plate.Transform.Size.Height <= Height, name);
        }
    }

    [Fact]
    public void CornerBugFadesInAndOutAroundTheRequestedOpacity()
    {
        var doc = Document();
        Assert.NotNull(WatermarkAndBrandingLibrary.ApplyCornerChannelBug(doc, "ORBIT ONE", 12, 132,
            "top-right", .72, 12));
        var label = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Channel Bug Label");
        var plate = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Channel Bug Plate");
        var labelTrack = Track(doc, label.Id);

        // Two ramps of twelve frames: nothing at the first frame, the target thirteen frames later, the
        // target held to the tail, and nothing on the exclusive end minus one.
        Assert.Equal(0, AnimationEvaluator.Sample(labelTrack.Opacity, 12, 0), 6);
        Assert.Equal(.72, AnimationEvaluator.Sample(labelTrack.Opacity, 24, 0), 6);
        Assert.Equal(.72, AnimationEvaluator.Sample(labelTrack.Opacity, 72, 0), 6);
        Assert.Equal(.72, AnimationEvaluator.Sample(labelTrack.Opacity, 119, 0), 6);
        Assert.Equal(0, AnimationEvaluator.Sample(labelTrack.Opacity, 131, 0), 6);
        // Halfway up the ramp the ramp is halfway: the keys ramp linearly, so a scrub never pops.
        double half = AnimationEvaluator.Sample(labelTrack.Opacity, 18, 0);
        Assert.True(half is > .2 and < .5, $"{half} is not part way up the ramp");
        // The plate under the copy stays dimmer than the copy at the same frame.
        double plateLevel = AnimationEvaluator.Sample(Track(doc, plate.Id).Opacity, 72, 0);
        Assert.True(plateLevel is > 0 and < .72, $"{plateLevel} is not below the copy");
        // Outside the window the whole bug is gone.
        foreach (int frame in new[] { 0, 11, 132, 150 })
            Assert.False(Shown(doc, label.Id, frame), $"the bug leaked onto frame {frame}");
    }

    [Fact]
    public void CornerBugClampsAFadeItCannotGiveBothEnds()
    {
        var doc = Document();
        // A hundred-frame ramp cannot fit a ten-frame window: both ends get half of it, and the copy
        // still reads on the middle frames instead of never arriving.
        Assert.NotNull(WatermarkAndBrandingLibrary.ApplyCornerChannelBug(doc, "ORBIT ONE", 10, 20,
            "top-right", .6, 100));
        var label = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Channel Bug Label");
        var track = Track(doc, label.Id);
        Assert.Equal(0, AnimationEvaluator.Sample(track.Opacity, 10, 0), 6);
        Assert.Equal(.6, AnimationEvaluator.Sample(track.Opacity, 15, 0), 6);
        Assert.Equal(0, AnimationEvaluator.Sample(track.Opacity, 19, 0), 6);
    }

    // --- diagonal screener watermark ---

    [Fact]
    public void DiagonalWatermarkWritesOneTilePerCellOnTheGrid()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(doc, "DRAFT COPY", 10, 60,
            .22, -30, 3, 4);
        var written = result!;

        Assert.NotNull(result);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal("draft-watermark", written.Operation);
        // Rows times columns is the layer count, which is what "the whole frame is tiled" means.
        Assert.Equal(3, written.Rows);
        Assert.Equal(4, written.Columns);
        Assert.Equal(12, written.LayerCount);
        Assert.Equal(layersBefore + 12, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(0, written.KeyframeCount);

        var tiles = Tiles(doc);
        Assert.Equal(12, tiles.Count);
        // Every tile carries the mark, the tilt and the opacity, and none of them is a one-off.
        Assert.All(tiles, tile =>
        {
            Assert.Equal("DRAFT COPY", tile.Text!.Content);
            Assert.Equal(-30, tile.Transform.Rotation, 6);
            Assert.Equal(.22, tile.OpacityOrOne, 6);
        });
        // One tile on the center of every cell: four columns of x, three rows of y, evenly spaced.
        double cellWidth = Width / 4.0, cellHeight = Height / 3.0;
        var xs = tiles.Select(tile => Math.Round(tile.Transform.Center.X, 6)).Distinct().Order().ToArray();
        var ys = tiles.Select(tile => Math.Round(tile.Transform.Center.Y, 6)).Distinct().Order().ToArray();
        Assert.Equal(4, xs.Length);
        Assert.Equal(3, ys.Length);
        Assert.Equal(cellWidth / 2, xs[0], 6);
        Assert.Equal(Width - cellWidth / 2, xs[^1], 6);
        Assert.Equal(cellHeight / 2, ys[0], 6);
        Assert.Equal(Height - cellHeight / 2, ys[^1], 6);
        for (int index = 1; index < xs.Length; index++)
            Assert.Equal(cellWidth, xs[index] - xs[index - 1], 6);
        for (int index = 1; index < ys.Length; index++)
            Assert.Equal(cellHeight, ys[index] - ys[index - 1], 6);
        // Every tile covers part of the frame: the lattice reaches all four sides.
        Assert.True(tiles.Min(tile => tile.Transform.Center.X) < Width / 4.0);
        Assert.True(tiles.Max(tile => tile.Transform.Center.X) > Width * 3 / 4.0);
        Assert.True(tiles.Min(tile => tile.Transform.Center.Y) < Height / 3.0);
        Assert.True(tiles.Max(tile => tile.Transform.Center.Y) > Height * 2 / 3.0);

        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void DiagonalWatermarkDefaultsToNineTilesAndFoldsTheAngle()
    {
        var doc = Document();
        var written = WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(doc, "DRAFT", 0, 40)!;
        Assert.Equal(3, written.Rows);
        Assert.Equal(3, written.Columns);
        Assert.Equal(9, written.LayerCount);
        Assert.All(Tiles(doc), tile => Assert.Equal(WatermarkAndBrandingLibrary.DefaultAngleDegrees,
            tile.Transform.Rotation, 6));

        // An angle wrap is the same tilt: 330 degrees is -30, not a second revolution.
        var wrapped = Document();
        Assert.NotNull(WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(wrapped, "DRAFT", 0, 40,
            .22, 330, 1, 1));
        Assert.All(Tiles(wrapped), tile => Assert.Equal(-30, tile.Transform.Rotation, 6));

        // One row and one column is a single centered mark, the degenerate grid.
        var single = Document();
        var one = WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(single, "DRAFT", 0, 40, .22, 45, 1, 1)!;
        Assert.Equal(1, one.Rows);
        Assert.Equal(1, one.Columns);
        Assert.Equal(1, one.LayerCount);
        var tile = Tiles(single).Single();
        Assert.Equal(Width / 2.0, tile.Transform.Center.X, 6);
        Assert.Equal(Height / 2.0, tile.Transform.Center.Y, 6);
        Assert.Equal(45, tile.Transform.Rotation, 6);
    }

    // --- social handle bar ---

    [Fact]
    public void SocialBarHugsTheBottomLeftAndHoldsTheHandleInsideIt()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = WatermarkAndBrandingLibrary.ApplySocialHandleBar(doc, "@avalin", "@youtube", 12, 132);
        var written = result!;

        Assert.NotNull(result);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal("social-bar", written.Operation);
        // The bar, the chip, the tag and the handle.
        Assert.Equal(4, written.LayerCount);
        Assert.Equal(layersBefore + 4, doc.Snapshot.Manifest.Layers.Count);

        var bar = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Social Bar");
        var chip = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Social Platform Chip");
        var tag = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Social Platform Tag");
        var handle = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Social Handle");

        Assert.Equal("@youtube", tag.Text!.Content);
        Assert.Equal("@avalin", handle.Text!.Content);
        // The bar is under the picture, inside the frame, and anchored to the left edge.
        Assert.True(bar.Transform.Center.Y > Height / 2.0);
        Assert.True(bar.Transform.Origin.X < Width / 4.0);
        Assert.True(bar.Transform.Origin.Y + bar.Transform.Size.Height <= Height);
        Assert.True(bar.Transform.Origin.Y >= 0);
        // The chip and the handle both ride inside the bar, on its middle line.
        Assert.InRange(chip.Transform.Origin.X, bar.Transform.Origin.X, Right(bar));
        Assert.InRange(Right(chip), bar.Transform.Origin.X, Right(bar));
        Assert.InRange(chip.Transform.Origin.Y, bar.Transform.Origin.Y, Bottom(bar));
        Assert.InRange(handle.Transform.Origin.X, bar.Transform.Origin.X, Right(bar));
        Assert.InRange(Right(handle), bar.Transform.Origin.X, Right(bar));
        Assert.Equal(bar.Transform.Center.Y, handle.Transform.Center.Y, 6);
        Assert.Equal(bar.Transform.Center.Y, chip.Transform.Center.Y, 6);
        // The chip is the leftmost thing in the bar: the tag reads before the handle.
        Assert.True(chip.Transform.Origin.X <= handle.Transform.Origin.X);

        Assert.Equal(4, written.LayerIds.Count);
        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void SocialBarMirrorsToTheBottomRightAndDropsTheChipWhenThereIsNoPlatform()
    {
        var right = Document();
        var written = WatermarkAndBrandingLibrary.ApplySocialHandleBar(right, "@avalin", "@youtube", 12, 132,
            "bottom-right")!;
        var bar = right.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Social Bar");
        // Mirrored: the bar's right edge sits one margin in from the right edge of the frame.
        Assert.True(Right(bar) > Width * 3 / 4.0);
        Assert.True(Right(bar) <= Width);
        Assert.True(bar.Transform.Origin.Y + bar.Transform.Size.Height <= Height);
        Assert.Equal(4, written.LayerCount);

        // Without a platform tag there is no chip and no tag: the bar and the handle alone.
        var plain = Document();
        var bare = WatermarkAndBrandingLibrary.ApplySocialHandleBar(plain, "@avalin", null, 12, 132)!;
        Assert.Equal(2, bare.LayerCount);
        Assert.DoesNotContain(plain.Snapshot.Manifest.Layers, layer => layer.Name == "Social Platform Chip");
        Assert.DoesNotContain(plain.Snapshot.Manifest.Layers, layer => layer.Name == "Social Platform Tag");
        var handle = plain.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Social Handle");
        var plate = plain.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Social Bar");
        // The handle is now the last thing in the bar, still on its middle line.
        Assert.Equal(plate.Transform.Center.Y, handle.Transform.Center.Y, 6);
        Assert.InRange(Right(handle), plate.Transform.Origin.X, Right(plate));
    }

    [Fact]
    public void SocialBarRefusesATopCorner()
    {
        var doc = Document();
        // A handle bar belongs under the picture: a top anchor is refused, not silently moved.
        Assert.Null(WatermarkAndBrandingLibrary.ApplySocialHandleBar(doc, "@avalin", null, 0, 40, "top-left"));
        Assert.Null(WatermarkAndBrandingLibrary.ApplySocialHandleBar(doc, "@avalin", null, 0, 40, "top-right"));
        Assert.False(doc.CanUndo);
    }

    // --- review slate ---

    [Fact]
    public void ReviewSlateStampsTheVersionTheReadoutAndTheNote()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = WatermarkAndBrandingLibrary.ApplyReviewSlateOverlay(doc, "v2.1",
            "Sound drop at 00:12", 24, 84);
        var written = result!;

        Assert.NotNull(result);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal("review-slate", written.Operation);
        // The plate and the three lines.
        Assert.Equal(4, written.LayerCount);
        Assert.Equal(layersBefore + 4, doc.Snapshot.Manifest.Layers.Count);

        var plate = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Review Slate Plate");
        var version = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Review Version Line");
        var readout = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Review Readout Line");
        var note = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Review Note Line");

        // The version, and the readout the post house needs: resolution, rate and both timecodes.
        Assert.Contains("v2.1", version.Text!.Content, StringComparison.Ordinal);
        Assert.StartsWith("REVIEW COPY", version.Text.Content, StringComparison.Ordinal);
        Assert.Contains($"{Width} x {Height}", readout.Text!.Content, StringComparison.Ordinal);
        Assert.Contains($"{Fps} fps", readout.Text.Content, StringComparison.Ordinal);
        Assert.Contains("TC 00:00:01:00 - 00:00:03:11", readout.Text.Content, StringComparison.Ordinal);
        Assert.Equal("Sound drop at 00:12", note.Text!.Content);
        // The readout is monospaced: a timecode has to line up under itself.
        Assert.Equal("Consolas", readout.Text.FontName);

        // The slate is pinned inside the top-left safe area and totally inside the frame.
        Assert.True(plate.Transform.Center.X < Width / 2.0);
        Assert.True(plate.Transform.Center.Y < Height / 2.0);
        Assert.True(plate.Transform.Origin.X >= 0);
        Assert.True(plate.Transform.Origin.Y >= 0);
        Assert.True(Right(plate) <= Width);
        Assert.True(Bottom(plate) <= Height);
        // The three lines stack downward from the plate's top, sharing one left margin.
        Assert.Equal(version.Transform.Origin.X, readout.Transform.Origin.X, 6);
        Assert.Equal(readout.Transform.Origin.X, note.Transform.Origin.X, 6);
        Assert.True(version.Transform.Center.Y < readout.Transform.Center.Y);
        Assert.True(readout.Transform.Center.Y < note.Transform.Center.Y);
        Assert.InRange(version.Transform.Origin.X + LayerTextStyle.Padding, plate.Transform.Origin.X, Right(plate));
        Assert.InRange(Bottom(note), plate.Transform.Origin.Y, Bottom(plate));

        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void ReviewSlateDropsTheNoteWhenThereIsNone()
    {
        var doc = Document();
        var written = WatermarkAndBrandingLibrary.ApplyReviewSlateOverlay(doc, "Cut 4", null, 0, 40)!;
        // The plate, the version and the readout; no note line without a note.
        Assert.Equal(3, written.LayerCount);
        Assert.DoesNotContain(doc.Snapshot.Manifest.Layers, layer => layer.Name == "Review Note Line");

        // A note of nothing but whitespace is the same as no note at all.
        var blank = Document();
        Assert.Equal(3, WatermarkAndBrandingLibrary.ApplyReviewSlateOverlay(blank, "Cut 4", "   ", 0, 40)!.LayerCount);
    }

    [Fact]
    public void ReviewSlateWritesTheTimecodeOfTheRateItFinds()
    {
        var doc = Document();
        // A document that already runs at 30 fps keeps its rate, and the timecode counts in that rate.
        Assert.True(doc.SetAnimationSettings(120, 30, true));
        Assert.NotNull(WatermarkAndBrandingLibrary.ApplyReviewSlateOverlay(doc, "v3", null, 0, 90));
        var readout = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Review Readout Line");
        Assert.Contains("30 fps", readout.Text!.Content, StringComparison.Ordinal);
        // Frame 89 at 30 fps is 2 seconds and 29 frames.
        Assert.Contains("TC 00:00:00:00 - 00:00:02:29", readout.Text.Content, StringComparison.Ordinal);
    }

    // --- the shared contract ---

    [Fact]
    public void EveryMarkClipsInsideTheWindowAndTouchesNothingOutsideIt()
    {
        var plans = new (string Name, Func<EditorDocument, WatermarkBrandingResult?> Apply)[]
        {
            ("channel-bug", doc => WatermarkAndBrandingLibrary.ApplyCornerChannelBug(doc, "ORBIT ONE", 12, 132)),
            ("draft-watermark", doc => WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(doc, "DRAFT", 12, 132)),
            ("social-bar", doc => WatermarkAndBrandingLibrary.ApplySocialHandleBar(doc, "@avalin", "@youtube", 12, 132)),
            ("review-slate", doc => WatermarkAndBrandingLibrary.ApplyReviewSlateOverlay(doc, "v2.1", "Note", 12, 132)),
        };
        foreach (var (name, apply) in plans)
        {
            var doc = Document();
            var written = apply(doc)!;
            Assert.True(written is not null, name);
            ProjectValidator.Validate(doc.Snapshot.Manifest);
            int duration = doc.Snapshot.Manifest.Timeline!.DurationFrames;
            // The clip is the window, exactly, and every key sits inside it.
            foreach (var id in written.LayerIds)
            {
                var track = Track(doc, id);
                Assert.Equal(12, track.InFrame);
                Assert.Equal(132, track.OutFrame);
                foreach (var property in Enum.GetValues<AnimationProperty>())
                    foreach (var key in track.Keys(property))
                        Assert.InRange(key.Frame, track.InFrame, track.OutFrame - 1);
            }
            // Nothing of the authored stack is visible before the window, on its exclusive end, or after.
            foreach (int frame in new[] { 0, 11, 132, 135, duration - 1 })
                foreach (var id in written.LayerIds)
                    Assert.False(Shown(doc, id, frame), $"{name} layer {id} leaked onto frame {frame}");
            // And the middle of the window renders the stack at a visible level.
            var middle = AnimationEvaluator.Evaluate(doc.Snapshot, 72);
            Assert.Contains(written.LayerIds, id => middle.Manifest.Layers.Single(layer => layer.Id == id) is
                { IsVisible: true, OpacityOrOne: > .05 });
            Assert.Equal(doc.Snapshot.Manifest.Layers[^1].Id, doc.Snapshot.Manifest.ActiveLayerId);
        }
    }

    [Fact]
    public void LaterWindowsGrowTheTimelineAndShorterOnesKeepIt()
    {
        var doc = Document();
        Assert.NotNull(WatermarkAndBrandingLibrary.ApplyCornerChannelBug(doc, "ORBIT ONE", 12, 132));
        Assert.Equal(WatermarkAndBrandingLibrary.DefaultTimelineFrames, doc.Snapshot.Manifest.Timeline!.DurationFrames);
        Assert.Equal(Fps, doc.Snapshot.Manifest.Timeline.FramesPerSecond);

        // A window past the end of the timeline makes it longer, and never shorter.
        Assert.NotNull(WatermarkAndBrandingLibrary.ApplyReviewSlateOverlay(doc, "v2.1", null, 200, 400));
        Assert.Equal(400, doc.Snapshot.Manifest.Timeline!.DurationFrames);
        // The window an earlier call wrote is untouched by the later one.
        Assert.Equal(12, Track(doc, FirstBug(doc).Id).InFrame);
        Assert.Equal(132, Track(doc, FirstBug(doc).Id).OutFrame);
    }

    // --- refusals ---

    [Fact]
    public void ImpossibleRequestsAreRefusedWithoutTouchingTheDocument()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;

        // A window that cannot hold a clip, in every spelling a client gets wrong.
        foreach (var (start, end) in new[] { (5, 5), (9, 3), (-1, 40), (0, ProjectTimeline.MaxFrames + 1) })
        {
            Assert.Null(WatermarkAndBrandingLibrary.ApplyCornerChannelBug(doc, "ORBIT ONE", start, end));
            Assert.Null(WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(doc, "DRAFT", start, end));
            Assert.Null(WatermarkAndBrandingLibrary.ApplySocialHandleBar(doc, "@avalin", null, start, end));
            Assert.Null(WatermarkAndBrandingLibrary.ApplyReviewSlateOverlay(doc, "v2.1", null, start, end));
        }
        // Copy that is blank, missing or longer than the format accepts.
        Assert.Null(WatermarkAndBrandingLibrary.ApplyCornerChannelBug(doc, "  ", 0, 40));
        Assert.Null(WatermarkAndBrandingLibrary.ApplyCornerChannelBug(doc, new string('x', 201), 0, 40));
        Assert.Null(WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(doc, "", 0, 40));
        Assert.Null(WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(doc, new string('x', 201), 0, 40));
        Assert.Null(WatermarkAndBrandingLibrary.ApplySocialHandleBar(doc, " ", null, 0, 40));
        Assert.Null(WatermarkAndBrandingLibrary.ApplySocialHandleBar(doc, "@avalin", new string('x', 201), 0, 40));
        Assert.Null(WatermarkAndBrandingLibrary.ApplyReviewSlateOverlay(doc, " ", null, 0, 40));
        Assert.Null(WatermarkAndBrandingLibrary.ApplyReviewSlateOverlay(doc, "v2.1", new string('x', 201), 0, 40));
        // A corner the parser does not know.
        Assert.Null(WatermarkAndBrandingLibrary.ApplyCornerChannelBug(doc, "ORBIT ONE", 0, 40, "middle"));
        Assert.Null(WatermarkAndBrandingLibrary.ApplySocialHandleBar(doc, "@avalin", null, 0, 40, "middle"));
        // A tile grid outside the range it advertises.
        Assert.Null(WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(doc, "DRAFT", 0, 40, .2, -30, 0, 3));
        Assert.Null(WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(doc, "DRAFT", 0, 40, .2, -30, 3, 0));
        Assert.Null(WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(doc, "DRAFT", 0, 40, .2, -30,
            WatermarkAndBrandingLibrary.MaxRows + 1, 3));
        Assert.Null(WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(doc, "DRAFT", 0, 40, .2, -30, 3,
            WatermarkAndBrandingLibrary.MaxColumns + 1));

        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(history, doc.CurrentHistoryId);
        Assert.Single(doc.Snapshot.Manifest.Layers);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
        Assert.False(doc.CanRedo);
    }

    [Fact]
    public void MissingArgumentsAreRejectedBeforeAnythingIsWritten()
    {
        var doc = Document();

        Assert.Throws<ArgumentNullException>(() =>
            WatermarkAndBrandingLibrary.ApplyCornerChannelBug(null!, "ORBIT ONE", 0, 40));
        Assert.Throws<ArgumentNullException>(() =>
            WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(null!, "DRAFT", 0, 40));
        Assert.Throws<ArgumentNullException>(() =>
            WatermarkAndBrandingLibrary.ApplySocialHandleBar(null!, "@avalin", null, 0, 40));
        Assert.Throws<ArgumentNullException>(() =>
            WatermarkAndBrandingLibrary.ApplyReviewSlateOverlay(null!, "v2.1", null, 0, 40));
        Assert.False(doc.CanUndo);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void AnOpacityThatIsNotANumberFallsBackToTheDefault()
    {
        var doc = Document();
        var plain = WatermarkAndBrandingLibrary.ApplyCornerChannelBug(doc, "ORBIT ONE", 0, 40, "top-right",
            double.NaN)!;
        var label = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Channel Bug Label");
        Assert.Equal(WatermarkAndBrandingLibrary.DefaultBugOpacity,
            AnimationEvaluator.Sample(Track(doc, label.Id).Opacity, 20, 0), 6);
        Assert.NotNull(plain);

        // A crammed opacity is clamped into the range a manifest can hold, never refused.
        var clamped = Document();
        Assert.NotNull(WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(clamped, "DRAFT", 0, 40, 12, -30));
        Assert.All(Tiles(clamped), tile => Assert.Equal(1, tile.OpacityOrOne, 6));
        var floor = Document();
        Assert.NotNull(WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(floor, "DRAFT", 0, 40, -4, -30));
        Assert.All(Tiles(floor), tile => Assert.Equal(WatermarkAndBrandingLibrary.MinOpacity,
            tile.OpacityOrOne, 6));
    }

    // --- Shared helpers ---

    private static EditorDocument Document() => EditorDocument.Create(Width, Height);

    private static LayerAnimationTrack Track(EditorDocument doc, Guid layerId) =>
        doc.Snapshot.Manifest.Timeline!.Tracks.Single(track => track.LayerId == layerId);

    /// <summary>The tiles a screener watermark wrote, in manifest order.</summary>
    private static List<ProjectLayerRecord> Tiles(EditorDocument doc) =>
        doc.Snapshot.Manifest.Layers
            .Where(layer => layer.Name.StartsWith("Draft Watermark", StringComparison.Ordinal))
            .ToList();

    /// <summary>The corner bug's plate, which is the mark every authored layer above it follows.</summary>
    private static ProjectLayerRecord FirstBug(EditorDocument doc) =>
        doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Channel Bug Plate");

    /// <summary>Whether a layer shows at all on a frame, which is what "it did not leak" means here.</summary>
    private static bool Shown(EditorDocument doc, Guid layerId, int frame) =>
        AnimationEvaluator.Evaluate(doc.Snapshot, frame).Manifest.Layers
            .Single(layer => layer.Id == layerId).IsVisible;

    private static double Right(ProjectLayerRecord layer) =>
        layer.Transform.Origin.X + layer.Transform.Size.Width;

    private static double Bottom(ProjectLayerRecord layer) =>
        layer.Transform.Origin.Y + layer.Transform.Size.Height;

    private static void AssertSingleUndoRestores(EditorDocument doc, string before, Guid history, int layersBefore)
    {
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.CanUndo);

        Assert.True(doc.Undo());

        Assert.Equal(history, doc.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(layersBefore, doc.Snapshot.Manifest.Layers.Count);
        // The timeline arrived with the replaced manifest, so undo takes it away with it.
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
    }
}
