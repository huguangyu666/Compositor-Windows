using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The three finishing tools: the end-credit roll's two welded columns, its black plate that
/// dissolves at the edges, the constant speed of its single linear ramp and the fact that it crosses
/// the frame exactly once; the watermark's four corners, its faintness and the chip behind it; the
/// end card's two frames, their accent border and the staggered pop of its headline and call to
/// action. Then the contract every one of them shares — a clip closed on
/// <c>[startFrame, endFrame)</c>, keys that never leave that window, no visible layer on a frame
/// outside it, a manifest that passes the project validator, and exactly one Undo step that restores
/// the document the call found.
/// </summary>
public sealed class CreditsAndEndCardLibraryTests
{
    private const int Width = 640;
    private const int Height = 360;
    private const int Fps = CreditsAndEndCardLibrary.DefaultFramesPerSecond;

    /// <summary>A cast list long enough to prove the two columns stay welded row by row.</summary>
    private static readonly (string Role, string Name)[] Cast =
    [
        ("Directed by", "Ava Lin"),
        ("Written by", "Ava Lin"),
        ("Director of Photography", "Rui Mendes"),
        ("Edited by", "Noa Park"),
        ("Music by", "The Paper Lanterns"),
        ("Starring", "Mika Sato"),
    ];

    // --- scrolling credits ---

    [Fact]
    public void CreditsAuthorTwoWeldedColumnsATitleAndThePlateBehindThem()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = CreditsAndEndCardLibrary.ApplyScrollingCredits(doc, Cast, 12, 132, "The Long Way Home");
        var written = result!;

        Assert.NotNull(result);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal("credits", written.Operation);
        // The plate, the two columns and the title.
        Assert.Equal(4, written.LayerCount);
        Assert.Equal(layersBefore + 4, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(12, written.StartFrame);
        Assert.Equal(132, written.EndFrame);

        var timeline = doc.Snapshot.Manifest.Timeline!;
        Assert.Equal(Fps, timeline.FramesPerSecond);
        Assert.Equal(CreditsAndEndCardLibrary.DefaultTimelineFrames, timeline.DurationFrames);
        Assert.Equal(4, timeline.Tracks.Count);
        Assert.All(timeline.Tracks, track =>
        {
            Assert.Equal(12, track.InFrame);
            Assert.Equal(132, track.OutFrame);
        });

        var roles = doc.Snapshot.Manifest.Layers.Single(layer => layer.Text?.Alignment == TextAlignment.Right);
        var names = doc.Snapshot.Manifest.Layers.Single(layer => layer.Text?.Alignment == TextAlignment.Left);
        var title = doc.Snapshot.Manifest.Layers.Single(layer => layer.Text?.Content == "The Long Way Home");
        var plate = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Credits Backdrop");

        // One row per cast pair, each column holding all six lines and nothing else.
        Assert.Equal(Cast.Length, roles.Text!.Content.Split('\n').Length);
        Assert.StartsWith("Directed by", roles.Text.Content, StringComparison.Ordinal);
        Assert.Equal(Cast.Length, names.Text!.Content.Split('\n').Length);
        Assert.Equal("Mika Sato", names.Text.Content.Split('\n')[^1]);
        // A serif headline above a sans roll, centered on the canvas.
        Assert.Equal("Georgia", title.Text!.FontName);
        Assert.Equal(Width / 2.0, title.Transform.Center.X, 6);
        // The role column's ink ends left of where the name column's ink starts: that is what makes two
        // columns out of two boxes that overlap in the gutter.
        double roleInkRight = roles.Transform.Origin.X + roles.Transform.Size.Width - LayerTextStyle.Padding;
        double nameInkLeft = names.Transform.Origin.X + LayerTextStyle.Padding;
        Assert.True(roleInkRight < nameInkLeft, $"{roleInkRight} is not left of {nameInkLeft}");
        // Both columns share one line height, so row n of the roles sits level with row n of the names.
        Assert.Equal(names.Transform.Size.Height, roles.Transform.Size.Height, 6);
        // The plate is the canvas, opaque black through the middle and clear at its top edge.
        Assert.Equal(Width, plate.Transform.Size.Width, 6);
        Assert.Equal(Height, plate.Transform.Size.Height, 6);
        var platePixels = doc.Snapshot.Images[plate.Id];
        int middle = (platePixels.Height / 2) * platePixels.Stride + (platePixels.Width / 2) * 4;
        Assert.Equal(255, (int)platePixels.Pixels[middle + 3]);
        // Near black rather than a flat fill: the plate carries the gradient the card is made of.
        Assert.InRange((int)platePixels.Pixels[middle], 0, 15);
        Assert.InRange((int)platePixels.Pixels[middle + 2], 0, 15);
        // And the very top row is clear, which is the edge dissolving into the shot.
        Assert.Equal(0, (int)platePixels.Pixels[3]);
        // Every authored layer carries real ink, so a render is not an empty card.
        foreach (var layer in doc.Snapshot.Manifest.Layers)
            if (layer.Text is not null || layer.Name == "Credits Backdrop")
                Assert.True(HasInk(doc.Snapshot.Images[layer.Id]), layer.Name);

        Assert.Contains(title.Id, written.LayerIds);
        Assert.Equal(plate.Id, written.LayerIds[0]);
        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void CreditsCrossTheFrameOnceAtOneConstantSpeed()
    {
        var doc = Document();
        Assert.NotNull(CreditsAndEndCardLibrary.ApplyScrollingCredits(doc, Cast, 12, 132));
        var roles = doc.Snapshot.Manifest.Layers.Single(layer => layer.Text?.Alignment == TextAlignment.Right);
        var track = Track(doc, roles.Id);

        // Two position keys are the whole scroll: linear between them, so the speed cannot drift.
        Assert.Equal(2, track.PositionY.Count);
        Assert.Equal(12, track.PositionY[0].Frame);
        Assert.Equal(131, track.PositionY[^1].Frame);
        Assert.Equal("linear", track.PositionY[0].Interpolation);
        double advance = AnimationEvaluator.Sample(track.PositionY, 22, 0)
            - AnimationEvaluator.Sample(track.PositionY, 12, 0);
        Assert.True(advance < 0);
        Assert.Equal(advance, AnimationEvaluator.Sample(track.PositionY, 32, 0)
            - AnimationEvaluator.Sample(track.PositionY, 22, 0), 6);
        Assert.Equal(advance, AnimationEvaluator.Sample(track.PositionY, 122, 0)
            - AnimationEvaluator.Sample(track.PositionY, 112, 0), 6);

        // It starts entirely below the frame and ends entirely above it, so nothing is parked on screen.
        var first = AnimationEvaluator.Evaluate(doc.Snapshot, 12).Manifest.Layers.Single(layer => layer.Id == roles.Id);
        Assert.True(first.Transform.Origin.Y >= Height - .001);
        var last = AnimationEvaluator.Evaluate(doc.Snapshot, 131).Manifest.Layers.Single(layer => layer.Id == roles.Id);
        Assert.True(last.Transform.Origin.Y + last.Transform.Size.Height <= .001);
        // Mid-roll it is on screen at full opacity.
        var middle = AnimationEvaluator.Evaluate(doc.Snapshot, 72).Manifest.Layers.Single(layer => layer.Id == roles.Id);
        Assert.True(middle.Transform.Origin.Y < Height);
        Assert.True(middle.Transform.Origin.Y + middle.Transform.Size.Height > 0);
        Assert.Equal(1, AnimationEvaluator.Sample(track.Opacity, 72, 0), 6);
    }

    [Fact]
    public void CreditsKeepAnExistingRateAndGrowOnlyForALaterWindow()
    {
        var doc = Document();
        Assert.True(doc.SetAnimationSettings(90, 25, false));

        Assert.NotNull(CreditsAndEndCardLibrary.ApplyScrollingCredits(doc, Cast, 40, 130));

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        var timeline = doc.Snapshot.Manifest.Timeline!;
        // The rate and the loop flag belong to the document, not to this call.
        Assert.Equal(25, timeline.FramesPerSecond);
        Assert.False(timeline.Loop);
        // Only the window forces the timeline longer.
        Assert.Equal(130, timeline.DurationFrames);
        var roles = doc.Snapshot.Manifest.Layers.Single(layer => layer.Text?.Alignment == TextAlignment.Right);
        Assert.Equal(40, Track(doc, roles.Id).InFrame);
        Assert.Equal(130, Track(doc, roles.Id).OutFrame);
    }

    // --- corner watermark ---

    [Fact]
    public void WatermarkPinsAFaintChipToTheRequestedCorner()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = CreditsAndEndCardLibrary.ApplyCornerWatermark(doc, "SCREENER 2026-12-05", 20, 140);
        var written = result!;

        Assert.NotNull(result);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal("watermark", written.Operation);
        Assert.Equal(2, written.LayerCount);
        Assert.Equal(layersBefore + 2, doc.Snapshot.Manifest.Layers.Count);
        var mark = doc.Snapshot.Manifest.Layers.Single(layer => layer.Text?.Content == "SCREENER 2026-12-05");
        var chip = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Watermark Plate");
        // The chip is a rounded shape rather than a raster, so resizing it later redraws it.
        Assert.NotNull(chip.Shape);
        Assert.Equal("Rectangle", chip.Shape!.Value.GetProperty("kind").GetString());
        Assert.True(chip.Shape!.Value.GetProperty("cornerRadius").GetDouble() > 0);

        // Top right: past the middle of the frame, above it, and inside the margin.
        Assert.True(mark.Transform.Center.X > Width * .6);
        Assert.True(mark.Transform.Center.Y < Height * .4);
        // The default opacity is what the badge is asked for, and the chip behind it stays fainter.
        Assert.Equal(CreditsAndEndCardLibrary.DefaultWatermarkOpacity,
            AnimationEvaluator.Sample(Track(doc, mark.Id).Opacity, 80, 0), 6);
        Assert.Equal(CreditsAndEndCardLibrary.DefaultWatermarkOpacity * .62,
            AnimationEvaluator.Sample(Track(doc, chip.Id).Opacity, 80, 0), 6);
        Assert.True(HasInk(doc.Snapshot.Images[chip.Id]));
        Assert.True(HasInk(doc.Snapshot.Images[mark.Id]));
        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void WatermarkHonorsEveryCornerAndEverySpelling()
    {
        var corners = new (string Spelling, WatermarkCorner Corner)[]
        {
            ("top-left", WatermarkCorner.TopLeft),
            ("TopRight", WatermarkCorner.TopRight),
            ("bottom_left", WatermarkCorner.BottomLeft),
            ("BOTTOM-RIGHT", WatermarkCorner.BottomRight),
        };
        foreach (var (spelling, expected) in corners)
        {
            Assert.True(CreditsAndEndCardLibrary.TryParseCorner(spelling, out var corner));
            Assert.Equal(expected, corner);
            var doc = Document();
            Assert.NotNull(CreditsAndEndCardLibrary.ApplyCornerWatermark(doc, "MARK", 0, 40, spelling, .3));
            var mark = doc.Snapshot.Manifest.Layers.Single(layer => layer.Text is not null);
            // A left corner sits in the left half, a right corner in the right half; same for top and bottom.
            bool left = expected is WatermarkCorner.TopLeft or WatermarkCorner.BottomLeft;
            bool top = expected is WatermarkCorner.TopLeft or WatermarkCorner.TopRight;
            Assert.Equal(left, mark.Transform.Center.X < Width / 2.0);
            Assert.Equal(top, mark.Transform.Center.Y < Height / 2.0);
        }
        Assert.False(CreditsAndEndCardLibrary.TryParseCorner("middle", out _));
        Assert.False(CreditsAndEndCardLibrary.TryParseCorner("", out _));
        Assert.False(CreditsAndEndCardLibrary.TryParseCorner(null, out _));
        Assert.Equal(["top-left", "top-right", "bottom-left", "bottom-right"], CreditsAndEndCardLibrary.CornerNames);
    }

    [Fact]
    public void WatermarkClampsItsOpacityIntoTheRangeItDocuments()
    {
        var faint = Document();
        Assert.NotNull(CreditsAndEndCardLibrary.ApplyCornerWatermark(faint, "MARK", 0, 40, "top-right", 0));
        Assert.Equal(CreditsAndEndCardLibrary.MinWatermarkOpacity,
            OpacityAt(faint, 20), 6);

        var loud = Document();
        Assert.NotNull(CreditsAndEndCardLibrary.ApplyCornerWatermark(loud, "MARK", 0, 40, "top-right", 4));
        Assert.Equal(1, OpacityAt(loud, 20), 6);

        var accident = Document();
        Assert.NotNull(CreditsAndEndCardLibrary.ApplyCornerWatermark(accident, "MARK", 0, 40, "top-right", double.NaN));
        Assert.Equal(CreditsAndEndCardLibrary.DefaultWatermarkOpacity, OpacityAt(accident, 20), 6);
    }

    // --- end card ---

    [Fact]
    public void EndCardBuildsTwoFramesAndPopsItsHeadlineThenItsCallToAction()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = CreditsAndEndCardLibrary.ApplyEndCardLayout(doc, "The Long Way Home", "Watch the full series",
            6, 96);
        var written = result!;

        Assert.NotNull(result);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal("endcard", written.Operation);
        Assert.Equal(5, written.LayerCount);
        Assert.Equal(layersBefore + 5, doc.Snapshot.Manifest.Layers.Count);

        var left = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "End Card Frame A");
        var right = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "End Card Frame B");
        var headline = doc.Snapshot.Manifest.Layers.Single(layer => layer.Text?.Content == "The Long Way Home");
        var call = doc.Snapshot.Manifest.Layers.Single(layer => layer.Text?.Content == "Watch the full series");
        // Two frames of one size, side by side on one line, each holding its own copy.
        Assert.Equal(left.Transform.Size.Width, right.Transform.Size.Width, 6);
        Assert.Equal(left.Transform.Size.Height, right.Transform.Size.Height, 6);
        Assert.Equal(left.Transform.Center.Y, right.Transform.Center.Y, 6);
        Assert.True(left.Transform.Center.X < right.Transform.Center.X);
        Assert.Equal(left.Transform.Center.X, headline.Transform.Center.X, 6);
        Assert.Equal(right.Transform.Center.X, call.Transform.Center.X, 6);
        Assert.True(headline.Transform.Size.Width < left.Transform.Size.Width);
        // The headline is the larger of the two, and it is the serif.
        Assert.True(headline.Text!.FontSize > call.Text!.FontSize);
        Assert.Equal("Georgia", headline.Text.FontName);
        // A pop-in: shrunken and transparent, oversized, then settled, and gone on the last frame.
        var headlineTrack = Track(doc, headline.Id);
        Assert.Equal(3, headlineTrack.ScaleX.Count);
        Assert.Equal(6, headlineTrack.ScaleX[0].Frame);
        Assert.True(headlineTrack.ScaleX[0].Value < 1);
        Assert.True(headlineTrack.ScaleX[1].Value > 1);
        Assert.Equal(1, headlineTrack.ScaleX[^1].Value, 6);
        Assert.Equal(0, AnimationEvaluator.Sample(headlineTrack.Opacity, 6, 1), 6);
        Assert.Equal(1, AnimationEvaluator.Sample(headlineTrack.Opacity, 40, 0), 6);
        Assert.Equal(0, AnimationEvaluator.Sample(headlineTrack.Opacity, 95, 1), 6);
        // The call to action follows the headline in, rather than arriving with it.
        var callTrack = Track(doc, call.Id);
        Assert.True(callTrack.ScaleX[0].Frame > headlineTrack.ScaleX[0].Frame);
        Assert.True(callTrack.ScaleX[1].Value > 1);
        Assert.True(HasInk(doc.Snapshot.Images[left.Id]));
        Assert.True(HasInk(doc.Snapshot.Images[right.Id]));
        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void EndCardDrawsItsFramesInTheAccentItIsGiven()
    {
        var doc = Document();

        Assert.NotNull(CreditsAndEndCardLibrary.ApplyEndCardLayout(doc, "Ava Lin", "Subscribe", 0, 60,
            new ColorRgba(1, 0, 0)));

        var frame = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "End Card Frame A");
        var pixels = doc.Snapshot.Images[frame.Id].Pixels;
        // Somewhere on the border there is red ink and nothing else: the accent reached the pixels.
        bool redBorder = false;
        for (int index = 0; index + 3 < pixels.Length; index += 4)
        {
            if (pixels[index + 3] < 128) continue;
            if (pixels[index] < 200 || pixels[index + 1] > 60 || pixels[index + 2] > 60) continue;
            redBorder = true;
            break;
        }
        Assert.True(redBorder);
        // An invalid color falls back to the default instead of failing: the card is still authored.
        var fallback = Document();
        Assert.NotNull(CreditsAndEndCardLibrary.ApplyEndCardLayout(fallback, "Ava Lin", "Subscribe", 0, 60,
            new ColorRgba(double.NaN, 0, 0)));
        ProjectValidator.Validate(fallback.Snapshot.Manifest);
    }

    // --- the shared contract ---

    [Fact]
    public void NoAuthoredLayerShowsOnAFrameOutsideItsWindow()
    {
        var plans = new (string Name, Func<EditorDocument, CreditsEndCardResult?> Apply)[]
        {
            ("credits", doc => CreditsAndEndCardLibrary.ApplyScrollingCredits(doc, Cast, 12, 132, "Roll")),
            ("watermark", doc => CreditsAndEndCardLibrary.ApplyCornerWatermark(doc, "MARK", 12, 132, "bottom-left", .4)),
            ("endcard", doc => CreditsAndEndCardLibrary.ApplyEndCardLayout(doc, "Ava Lin", "Subscribe", 12, 132)),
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
            {
                var evaluated = AnimationEvaluator.Evaluate(doc.Snapshot, frame);
                foreach (var id in written.LayerIds)
                    Assert.False(evaluated.Manifest.Layers.Single(layer => layer.Id == id).IsVisible,
                        $"{name} layer {id} leaked onto frame {frame}");
            }
            // And the middle of the window renders the stack.
            var middle = AnimationEvaluator.Evaluate(doc.Snapshot, 72);
            Assert.Contains(written.LayerIds, id => middle.Manifest.Layers.Single(layer => layer.Id == id) is
                { IsVisible: true, OpacityOrOne: > .05 });
        }
    }

    [Fact]
    public void ImpossibleRequestsAreRefusedWithoutTouchingTheDocument()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;

        // A window that cannot hold a clip.
        Assert.Null(CreditsAndEndCardLibrary.ApplyScrollingCredits(doc, Cast, 5, 5));
        Assert.Null(CreditsAndEndCardLibrary.ApplyScrollingCredits(doc, Cast, 9, 3));
        Assert.Null(CreditsAndEndCardLibrary.ApplyScrollingCredits(doc, Cast, -1, 40));
        Assert.Null(CreditsAndEndCardLibrary.ApplyCornerWatermark(doc, "MARK", 0, ProjectTimeline.MaxFrames + 1));
        Assert.Null(CreditsAndEndCardLibrary.ApplyEndCardLayout(doc, "Ava Lin", "Subscribe", 2,
            3 + ProjectTimeline.MaxFrames));
        // Copy that is blank, missing or longer than the format accepts.
        Assert.Null(CreditsAndEndCardLibrary.ApplyScrollingCredits(doc, [], 0, 40));
        Assert.Null(CreditsAndEndCardLibrary.ApplyScrollingCredits(doc, [("", "   ")], 0, 40));
        Assert.Null(CreditsAndEndCardLibrary.ApplyScrollingCredits(doc, Cast, 0, 40, new string('x', 201)));
        Assert.Null(CreditsAndEndCardLibrary.ApplyScrollingCredits(doc,
            ManyEntries(CreditsAndEndCardLibrary.MaxCreditsEntries + 1), 0, 40));
        Assert.Null(CreditsAndEndCardLibrary.ApplyCornerWatermark(doc, "  ", 0, 40));
        Assert.Null(CreditsAndEndCardLibrary.ApplyCornerWatermark(doc, new string('x', 201), 0, 40));
        Assert.Null(CreditsAndEndCardLibrary.ApplyCornerWatermark(doc, "MARK", 0, 40, "middle"));
        Assert.Null(CreditsAndEndCardLibrary.ApplyEndCardLayout(doc, "", "Subscribe", 0, 40));
        Assert.Null(CreditsAndEndCardLibrary.ApplyEndCardLayout(doc, "Ava Lin", " ", 0, 40));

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
            CreditsAndEndCardLibrary.ApplyScrollingCredits(null!, Cast, 0, 40));
        Assert.Throws<ArgumentNullException>(() =>
            CreditsAndEndCardLibrary.ApplyScrollingCredits(doc, null!, 0, 40));
        Assert.Throws<ArgumentNullException>(() =>
            CreditsAndEndCardLibrary.ApplyCornerWatermark(null!, "MARK", 0, 40));
        Assert.Throws<ArgumentNullException>(() =>
            CreditsAndEndCardLibrary.ApplyEndCardLayout(null!, "Ava Lin", "Subscribe", 0, 40));
        Assert.False(doc.CanUndo);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    // --- Shared helpers ---

    private static EditorDocument Document() => EditorDocument.Create(Width, Height);

    private static LayerAnimationTrack Track(EditorDocument doc, Guid layerId) =>
        doc.Snapshot.Manifest.Timeline!.Tracks.Single(track => track.LayerId == layerId);

    /// <summary>The opacity a watermark's copy carries halfway through its window.</summary>
    private static double OpacityAt(EditorDocument doc, int frame)
    {
        var mark = doc.Snapshot.Manifest.Layers.Single(layer => layer.Text is not null);
        return AnimationEvaluator.Sample(Track(doc, mark.Id).Opacity, frame, 0);
    }

    /// <summary>Whether a surface carries any ink at all, which is what "it rendered" means here.</summary>
    private static bool HasInk(Surface surface)
    {
        for (int index = 3; index < surface.Pixels.Length; index += 4)
            if (surface.Pixels[index] > 0) return true;
        return false;
    }

    /// <summary>Cast pairs one past the roll's ceiling, which is enough to prove the ceiling exists.</summary>
    private static (string Role, string Name)[] ManyEntries(int count)
    {
        var entries = new (string, string)[count];
        for (int index = 0; index < count; index++) entries[index] = ("Role " + index, "Name " + index);
        return entries;
    }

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
