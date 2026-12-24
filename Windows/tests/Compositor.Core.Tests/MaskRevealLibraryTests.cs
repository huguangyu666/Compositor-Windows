using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit coverage for <see cref="MaskRevealLibrary"/>: all five matte reveals open and close on a
/// reference, a thumbnail, a portrait and both degenerate one-pixel canvases; every plate is clipped
/// to exactly the one frame it owns, so nothing leaks across a frame boundary; the analytic aperture
/// and the pixels the library actually rasterizes agree; the whole reveal is one Undo step; and every
/// malformed request — including a canvas no surface can hold and a window the pixel budget cannot
/// pay for — is refused without touching the document.
/// </summary>
public sealed class MaskRevealLibraryTests
{
    private const int Start = 20;
    private const int Duration = MaskRevealLibrary.DefaultDurationFrames;
    private const int End = Start + Duration;

    private static readonly MaskRevealKind[] Kinds = Enum.GetValues<MaskRevealKind>();

    private static readonly ColorRgba Blue = new(.25, .5, 1, 1);

    /// <summary>Canvases the library has to hold up on: reference, thumbnail, portrait 1080p, and
    /// both degenerate one-pixel sides.</summary>
    public static TheoryData<int, int, MaskRevealKind> CanvasKinds()
    {
        var data = new TheoryData<int, int, MaskRevealKind>();
        foreach (var (width, height) in new[] { (320, 180), (64, 64), (1080, 1920), (1, 800), (1024, 1) })
            foreach (var kind in Kinds)
                data.Add(width, height, kind);
        return data;
    }

    public static TheoryData<MaskRevealKind> AllKinds()
    {
        var data = new TheoryData<MaskRevealKind>();
        foreach (var kind in Kinds) data.Add(kind);
        return data;
    }

    // ---- fixtures ----

    /// <summary>A detailed stand-in for a finished shot: a warm/cool checkerboard, so a matte that
    /// covers it and a plate that reveals it are both unmistakable in the composite.</summary>
    private static Surface Plate(int width, int height)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                int index = row + x * 4;
                bool high = (((x / 8) + (y / 8)) & 1) == 0;
                surface.Pixels[index] = (byte)(high ? 230 : 20);
                surface.Pixels[index + 1] = (byte)(high ? 140 : 40);
                surface.Pixels[index + 2] = (byte)(high ? 60 : 150);
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }

    private static EditorDocument Stage(int width, int height)
    {
        var document = EditorDocument.Create(width, height);
        document.ImportImage(Plate(width, height), "Shot");
        return document;
    }

    private static bool Apply(
        MaskRevealKind kind, EditorDocument document, int startFrame = Start, int durationFrames = Duration,
        bool reverseClose = false, ColorRgba? matteColor = null) =>
        MaskRevealLibrary.ApplyReveal(document, kind, startFrame, durationFrames, reverseClose, matteColor);

    private static Surface Frame(EditorDocument document, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(document.Snapshot, frame)).Render();

    private static byte[] FrameBytes(EditorDocument document, int frame) => [.. Frame(document, frame).Pixels];

    private static HashSet<Guid> LayerIds(EditorDocument document) =>
        [.. document.Snapshot.Manifest.Layers.Select(layer => layer.Id)];

    /// <summary>The tracks the reveal added: the ones whose layer was not there before the call.</summary>
    private static LayerAnimationTrack[] AddedTracks(EditorDocument document, HashSet<Guid> before)
    {
        var timeline = Assert.IsType<ProjectTimeline>(document.Snapshot.Manifest.Timeline);
        return [.. timeline.Tracks.Where(track => !before.Contains(track.LayerId))];
    }

    /// <summary>The plates the reveal added, in the manifest's own bottom-to-top order.</summary>
    private static ProjectLayerRecord[] AddedLayers(EditorDocument document, HashSet<Guid> before) =>
        [.. document.Snapshot.Manifest.Layers.Where(layer => !before.Contains(layer.Id))];

    /// <summary>Asserts every added plate is clipped on exactly one frame inside the promised window.</summary>
    private static void AssertPlatesOwnOneFrameInside(EditorDocument document, HashSet<Guid> before, int first, int end)
    {
        var tracks = AddedTracks(document, before);
        Assert.NotEmpty(tracks);
        foreach (var track in tracks)
        {
            Assert.Equal(track.InFrame + 1, track.OutFrame);
            Assert.InRange(track.InFrame, first, end - 1);
            foreach (var property in Enum.GetValues<AnimationProperty>())
                Assert.Empty(track.Keys(property));
        }
    }

    /// <summary>Generated surfaces must stay premultiplied: no channel may exceed its own alpha.</summary>
    private static void AssertPremultiplied(EditorDocument document, HashSet<Guid> before)
    {
        var added = AddedLayers(document, before);
        Assert.NotEmpty(added);
        foreach (var layer in added)
        {
            Assert.True(document.Snapshot.Images.TryGetValue(layer.Id, out var surface),
                "A generated matte plate must carry its pixels.");
            Assert.Equal(document.Snapshot.Manifest.Width, surface.Width);
            Assert.Equal(document.Snapshot.Manifest.Height, surface.Height);
            var pixels = surface.Pixels;
            for (int index = 0; index < pixels.Length; index += 4)
                Assert.True(pixels[index] <= pixels[index + 3] && pixels[index + 1] <= pixels[index + 3]
                    && pixels[index + 2] <= pixels[index + 3], "Generated pixels must stay premultiplied.");
        }
    }

    /// <summary>Whether one plate is clipped on exactly <paramref name="frame"/>.</summary>
    private static bool IsClippedOn(EditorDocument document, Guid layerId, int frame) =>
        document.Snapshot.Manifest.Timeline?.Tracks
            .Any(track => track.LayerId == layerId && track.InFrame == frame) == true;

    // ---- the five reveals on every canvas ----

    [Theory]
    [MemberData(nameof(CanvasKinds))]
    public void EveryRevealOpensOnEveryCanvas(int width, int height, MaskRevealKind kind)
    {
        var document = Stage(width, height);
        var before = LayerIds(document);
        byte[] untouched = FrameBytes(document, Start);

        Assert.True(Apply(kind, document), $"{kind} refused a {width}x{height} canvas.");
        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.True(document.Snapshot.Manifest.Timeline!.IsValidFor(document.Snapshot.Manifest.Layers),
            $"{kind} published a timeline the validator refuses.");

        AssertPlatesOwnOneFrameInside(document, before, Start, End);
        AssertPremultiplied(document, before);

        // The plates sit on top of the shot, so the matte covers it instead of sitting under it.
        var added = AddedLayers(document, before);
        Assert.Equal([.. added.Select(layer => layer.Id)],
            [.. document.Snapshot.Manifest.Layers.TakeLast(added.Length).Select(layer => layer.Id)]);
        Assert.Equal(added.Length, added.Select(layer => layer.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.All(added, layer => Assert.StartsWith(MaskRevealLibrary.LayerNamePrefix, layer.Name, StringComparison.Ordinal));

        // The window's first frame is fully covered by the matte, and its last frame owns no plate at
        // all, so the frame the reveal hands over to is the shot exactly as it was.
        Assert.NotEqual(untouched, FrameBytes(document, Start));
        Assert.Equal(untouched, FrameBytes(document, End - 1));
    }

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void NothingChangesOutsideTheWindow(MaskRevealKind kind)
    {
        var document = Stage(320, 180);
        byte[] beforeStart = FrameBytes(document, Start - 1);
        byte[] atHandover = FrameBytes(document, End);
        byte[] farAfter = FrameBytes(document, End + 7);

        Assert.True(Apply(kind, document));

        // Every frame the reveal does not own is composited exactly as it was.
        Assert.Equal(beforeStart, FrameBytes(document, Start - 1));
        Assert.Equal(atHandover, FrameBytes(document, End));
        Assert.Equal(farAfter, FrameBytes(document, End + 7));
        Assert.Equal(beforeStart, FrameBytes(document, 0));
        // ... while the middle of the window unmistakably shows the matte.
        Assert.NotEqual(beforeStart, FrameBytes(document, Start + Duration / 2));
    }

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void ClosingRevealIsTheOpenRevealPlayedBackwards(MaskRevealKind kind)
    {
        var opening = Stage(320, 180);
        var closing = Stage(320, 180);
        var before = LayerIds(closing);
        byte[] untouched = FrameBytes(closing, Start);

        Assert.True(Apply(kind, opening));
        Assert.True(Apply(kind, closing, reverseClose: true));

        // A closing reveal owns no plate on the window's first frame and full coverage on its last,
        // which is exactly the opening reveal read right to left.
        Assert.Equal(untouched, FrameBytes(closing, Start));
        Assert.Equal(FrameBytes(opening, Start), FrameBytes(closing, End - 1));

        var closingTracks = AddedTracks(closing, before);
        Assert.Equal(Duration - 1, closingTracks.Length);
        Assert.DoesNotContain(closingTracks, track => track.InFrame == Start);
        Assert.Contains(closingTracks, track => track.InFrame == End - 1);
        AssertPlatesOwnOneFrameInside(closing, before, Start + 1, End);
    }

    // ---- pure aperture ----

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void TheApertureIsClosedAtZeroOpenAtOneAndNeverShrinks(MaskRevealKind kind)
    {
        const int width = 320, height = 180;
        for (int y = 0; y < height; y += Math.Max(1, height / 4))
            for (int x = 0; x < width; x += Math.Max(1, width / 8))
            {
                Assert.Equal(0, MaskRevealLibrary.ApertureCoverage(kind, x + .5, y + .5, width, height, 0));
                Assert.Equal(1, MaskRevealLibrary.ApertureCoverage(kind, x + .5, y + .5, width, height, 1));
            }

        // Walk the whole window and hold the coverage monotonic on a grid of points.
        var points = new List<(double X, double Y)>();
        for (int y = 0; y < height; y += 17)
            for (int x = 0; x < width; x += 23)
                points.Add((x + .5, y + .5));
        var last = new double[points.Count];
        for (int step = 0; step <= 20; step++)
        {
            double progress = step / 20.0;
            for (int index = 0; index < points.Count; index++)
            {
                double coverage = MaskRevealLibrary.ApertureCoverage(kind, points[index].X, points[index].Y, width, height, progress);
                Assert.InRange(coverage, 0, 1);
                Assert.True(coverage >= last[index] - 1e-12,
                    $"{kind} closed again at progress {progress:0.##} on sample {index}.");
                last[index] = coverage;
            }
        }

        // A non-finite progress is a closed matte, not a throw; a degenerate canvas reveals nothing.
        Assert.Equal(0, MaskRevealLibrary.ApertureCoverage(kind, 1, 1, width, height, double.NaN));
        Assert.Equal(0, MaskRevealLibrary.ApertureCoverage(kind, 1, 1, 0, 0, .5));
        // ... and clamping an out-of-range progress keeps the shape finite.
        Assert.Equal(0, MaskRevealLibrary.ApertureCoverage(kind, 1, 1, width, height, -3));
        Assert.Equal(1, MaskRevealLibrary.ApertureCoverage(kind, 1, 1, width, height, 3));
    }

    [Fact]
    public void FrameProgressWalksTheWindowAndMirrorsForClose()
    {
        Assert.Equal(0, MaskRevealLibrary.FrameProgress(Start, Start, Duration, false));
        Assert.Equal(1, MaskRevealLibrary.FrameProgress(End - 1, Start, Duration, false));
        Assert.Equal(1, MaskRevealLibrary.FrameProgress(Start, Start, Duration, true));
        Assert.Equal(0, MaskRevealLibrary.FrameProgress(End - 1, Start, Duration, true));

        for (int frame = Start; frame < End; frame++)
        {
            double open = MaskRevealLibrary.FrameProgress(frame, Start, Duration, false);
            double close = MaskRevealLibrary.FrameProgress(frame, Start, Duration, true);
            Assert.Equal(1, open + close, 12);
            Assert.InRange(open, 0, 1);
        }

        // One frame has no aperture to animate, and a two-frame window is fully closed then open.
        Assert.Equal(0, MaskRevealLibrary.FrameProgress(Start, Start, 1, false));
        Assert.Equal(0, MaskRevealLibrary.FrameProgress(Start, Start, 2, false));
        Assert.Equal(1, MaskRevealLibrary.FrameProgress(Start + 1, Start, 2, false));
        Assert.Equal(1, MaskRevealLibrary.FrameProgress(Start, Start, 2, true));
        Assert.Equal(0, MaskRevealLibrary.FrameProgress(Start + 1, Start, 2, true));
    }

    [Fact]
    public void EveryShapeOpensWhereItsNameSays()
    {
        const int width = 320, height = 180;
        const double mid = .5;
        double centerX = width / 2.0, centerY = height / 2.0;
        double Cover(MaskRevealKind kind, double x, double y, double progress = mid) =>
            MaskRevealLibrary.ApertureCoverage(kind, x, y, width, height, progress);

        // Iris: a disc on frame center that has not reached the corners halfway through, mirrored
        // about both axes.
        Assert.Equal(1, Cover(MaskRevealKind.IrisCircle, centerX, centerY));
        Assert.Equal(0, Cover(MaskRevealKind.IrisCircle, .5, .5));
        Assert.Equal(Cover(MaskRevealKind.IrisCircle, centerX, 30), Cover(MaskRevealKind.IrisCircle, centerX, height - 30));
        Assert.Equal(Cover(MaskRevealKind.IrisCircle, 100, 60), Cover(MaskRevealKind.IrisCircle, width - 100, height - 60));

        // Split curtain: two curtains parting from the middle, independent of the row.
        Assert.Equal(1, Cover(MaskRevealKind.SplitCurtain, centerX, 10));
        Assert.Equal(0, Cover(MaskRevealKind.SplitCurtain, .5, 10));
        Assert.Equal(Cover(MaskRevealKind.SplitCurtain, 90, 10), Cover(MaskRevealKind.SplitCurtain, 90, height - 10));
        Assert.Equal(Cover(MaskRevealKind.SplitCurtain, 90, 10), Cover(MaskRevealKind.SplitCurtain, width - 90, 10));

        // Blinds: seven slats opening from their own centerlines, independent of the column.
        double slat = height / (double)MaskRevealLibrary.BlindsSlats;
        for (int band = 0; band < MaskRevealLibrary.BlindsSlats; band++)
        {
            Assert.Equal(1, Cover(MaskRevealKind.VenetianBlinds, 10, (band + .5) * slat));
            if (band > 0) Assert.Equal(0, Cover(MaskRevealKind.VenetianBlinds, 10, band * slat));
        }
        Assert.Equal(Cover(MaskRevealKind.VenetianBlinds, 10, 7), Cover(MaskRevealKind.VenetianBlinds, 300, 7));

        // Slash: the seam through frame center is open along its whole length, and the normal
        // direction is open only up to the band's half width, both ways.
        double angle = MaskRevealLibrary.SlashAngleDeg * Math.PI / 180;
        double normalX = Math.Cos(angle), normalY = Math.Sin(angle);
        double reach = Math.Abs(normalX) * centerX + Math.Abs(normalY) * centerY;
        Assert.Equal(1, Cover(MaskRevealKind.DiagonalSlash, centerX, centerY));
        Assert.Equal(1, Cover(MaskRevealKind.DiagonalSlash, centerX - normalY * 80, centerY + normalX * 80));
        Assert.Equal(0, Cover(MaskRevealKind.DiagonalSlash,
            centerX + normalX * reach * .75, centerY + normalY * reach * .75));
        Assert.Equal(0, Cover(MaskRevealKind.DiagonalSlash,
            centerX - normalX * reach * .75, centerY - normalY * reach * .75));

        // Cross star: the four arms run further than the pinched diagonals at the same radius, and
        // the corners are the last thing the star gives up.
        double halfWidth = width / 2.0, halfHeight = height / 2.0;
        Assert.Equal(1, Cover(MaskRevealKind.CrossStarZoom, centerX, centerY));
        Assert.Equal(0, Cover(MaskRevealKind.CrossStarZoom, .5, .5));
        Assert.Equal(1, Cover(MaskRevealKind.CrossStarZoom, centerX + halfWidth * 1.1, centerY, .35));
        Assert.Equal(0, Cover(MaskRevealKind.CrossStarZoom,
            centerX + halfWidth * 1.1 / Math.Sqrt(2), centerY + halfHeight * 1.1 / Math.Sqrt(2), .35));
        Assert.Equal(0, Cover(MaskRevealKind.CrossStarZoom, .5, .5, .75));
    }

    // ---- pixels ----

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void EveryPlateIsTheShapeTheApertureDescribes(MaskRevealKind kind)
    {
        const int width = 96, height = 54;
        var document = Stage(width, height);
        var before = LayerIds(document);

        Assert.True(Apply(kind, document, matteColor: Blue));

        foreach (var track in AddedTracks(document, before))
        {
            var layer = document.Snapshot.Manifest.Layers.Single(candidate => candidate.Id == track.LayerId);
            var surface = document.Snapshot.Images[layer.Id];
            double progress = MaskRevealLibrary.FrameProgress(track.InFrame, Start, Duration, false);
            // The corners, the center and an off-center sample must match the analytic aperture the
            // library documents, on the plate it actually rasterized.
            foreach (var (x, y) in new[] { (0, 0), (width - 1, height - 1), (width / 2, height / 2), (width / 3, height / 4) })
            {
                double revealed = MaskRevealLibrary.ApertureCoverage(kind, x + .5, y + .5, width, height, progress);
                int index = y * surface.Stride + x * 4;
                Assert.Equal((byte)Math.Round((1 - revealed) * 255), surface.Pixels[index + 3]);
                if (revealed < 1)
                {
                    Assert.Equal((byte)Math.Round(Blue.Red * surface.Pixels[index + 3]), surface.Pixels[index]);
                    Assert.Equal((byte)Math.Round(Blue.Green * surface.Pixels[index + 3]), surface.Pixels[index + 1]);
                    Assert.Equal((byte)Math.Round(Blue.Blue * surface.Pixels[index + 3]), surface.Pixels[index + 2]);
                }
                else
                {
                    Assert.Equal(0, surface.Pixels[index + 3]);
                }
            }
        }
    }

    [Fact]
    public void TheMatteColorIsUsedVerbatimAndItsOpacityCarries()
    {
        const int width = 48, height = 32;
        var opaque = Stage(width, height);
        var before = LayerIds(opaque);
        Assert.True(Apply(MaskRevealKind.IrisCircle, opaque, matteColor: Blue));

        // The window's first frame is a full cover, so its plate is the matte and nothing else.
        var first = AddedLayers(opaque, before).Single(layer => IsClippedOn(opaque, layer.Id, Start));
        var surface = opaque.Snapshot.Images[first.Id];
        for (int index = 0; index < surface.Pixels.Length; index += 4)
        {
            Assert.Equal((byte)Math.Round(Blue.Red * 255), surface.Pixels[index]);
            Assert.Equal((byte)Math.Round(Blue.Green * 255), surface.Pixels[index + 1]);
            Assert.Equal((byte)Math.Round(Blue.Blue * 255), surface.Pixels[index + 2]);
            Assert.Equal(255, surface.Pixels[index + 3]);
        }

        // A translucent matte keeps its own alpha instead of being forced opaque.
        var translucent = Stage(width, height);
        var translucentBefore = LayerIds(translucent);
        Assert.True(Apply(MaskRevealKind.IrisCircle, translucent, matteColor: Blue.WithAlpha(.5)));
        var plate = AddedLayers(translucent, translucentBefore).Single(layer => IsClippedOn(translucent, layer.Id, Start));
        Assert.Equal((byte)Math.Round(.5 * 255), translucent.Snapshot.Images[plate.Id].Pixels[3]);
    }

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void TheSameArgumentsRasterizeTheSameBytes(MaskRevealKind kind)
    {
        var first = Stage(160, 90);
        var second = Stage(160, 90);
        var firstBefore = LayerIds(first);
        var secondBefore = LayerIds(second);

        Assert.True(Apply(kind, first));
        Assert.True(Apply(kind, second));

        foreach (int frame in new[] { Start, Start + Duration / 2, End - 1 })
            Assert.Equal(FrameBytes(first, frame), FrameBytes(second, frame));

        var left = AddedLayers(first, firstBefore);
        var right = AddedLayers(second, secondBefore);
        Assert.Equal(left.Length, right.Length);
        for (int index = 0; index < left.Length; index++)
            Assert.Equal(first.Snapshot.Images[left[index].Id].Pixels, second.Snapshot.Images[right[index].Id].Pixels);
    }

    // ---- history ----

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void TheWholeRevealIsExactlyOneUndoStep(MaskRevealKind kind)
    {
        var document = Stage(320, 180);
        var before = LayerIds(document);
        string manifest = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;
        int images = document.Snapshot.Images.Count;
        byte[] covered = FrameBytes(document, Start + 3);

        Assert.True(Apply(kind, document));
        Assert.NotEqual(history, document.CurrentHistoryId);
        Assert.NotEqual(manifest, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.True(document.CanUndo);

        Assert.True(document.Undo(), "The reveal should undo in one step.");
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(manifest, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(before, LayerIds(document));
        Assert.Equal(images, document.Snapshot.Images.Count);
        Assert.Null(document.Snapshot.Manifest.Timeline);
        Assert.Equal(covered, FrameBytes(document, Start + 3));

        // The step is a real redo, not a one-way trip.
        Assert.True(document.Redo());
        Assert.Equal(before.Count + Duration - 1, LayerIds(document).Count);
    }

    [Fact]
    public void AnExistingClipAndItsKeysSurviveTheReveal()
    {
        var document = Stage(160, 90);
        var shot = document.Snapshot.Manifest.Layers[0].Id;
        Assert.True(document.SetAnimationSettings(90, 24, true));
        Assert.True(document.SetAnimationClip(shot, 5, 60));
        Assert.True(document.SetAnimationKeys(shot, 12, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = 42,
            [AnimationProperty.Opacity] = .5,
        }));

        Assert.True(Apply(MaskRevealKind.SplitCurtain, document));

        var track = document.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == shot);
        Assert.Equal(5, track.InFrame);
        Assert.Equal(60, track.OutFrame);
        Assert.Equal(42, track.PositionX.Single().Value);
        Assert.Equal(.5, track.Opacity.Single().Value);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- refusals ----

    [Fact]
    public void MalformedRequestsAreRefusedWithoutTouchingTheDocument()
    {
        var document = Stage(320, 180);
        string manifest = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;
        int images = document.Snapshot.Images.Count;

        Assert.Throws<ArgumentNullException>(() => MaskRevealLibrary.ApplyReveal(null!, MaskRevealKind.IrisCircle, 0));

        // The kind has to be one this library can draw.
        Assert.False(MaskRevealLibrary.ApplyReveal(document, (MaskRevealKind)99, 0));

        // The window has to exist, to be at least two frames, and to fit the timeline.
        Assert.False(Apply(MaskRevealKind.IrisCircle, document, startFrame: -1));
        Assert.False(Apply(MaskRevealKind.IrisCircle, document, durationFrames: 0));
        Assert.False(Apply(MaskRevealKind.IrisCircle, document, durationFrames: 1));
        Assert.False(Apply(MaskRevealKind.IrisCircle, document, durationFrames: -3));
        Assert.False(Apply(MaskRevealKind.IrisCircle, document, durationFrames: MaskRevealLibrary.MaxDurationFrames + 1));
        Assert.False(Apply(MaskRevealKind.IrisCircle, document, startFrame: ProjectTimeline.MaxFrames - 1));
        Assert.False(Apply(MaskRevealKind.IrisCircle, document, startFrame: ProjectTimeline.MaxFrames));

        // Every matte channel is checked, and a NaN or an infinity is never a matte.
        Assert.False(Apply(MaskRevealKind.IrisCircle, document, matteColor: new ColorRgba(double.NaN, 0, 0)));
        Assert.False(Apply(MaskRevealKind.IrisCircle, document, matteColor: new ColorRgba(0, double.PositiveInfinity, 0)));
        Assert.False(Apply(MaskRevealKind.IrisCircle, document, matteColor: new ColorRgba(0, 0, 1.2)));
        Assert.False(Apply(MaskRevealKind.IrisCircle, document, matteColor: new ColorRgba(0, 0, 0, -1)));
        Assert.False(Apply(MaskRevealKind.IrisCircle, document, matteColor: new ColorRgba(0, 0, 0, 2)));

        // Nothing above published a history step, changed a byte or allocated a surface.
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(manifest, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(images, document.Snapshot.Images.Count);
        Assert.Equal(2, document.Snapshot.Manifest.Layers.Count);

        // The same calls succeed once the arguments are in range.
        Assert.True(Apply(MaskRevealKind.IrisCircle, document, durationFrames: MaskRevealLibrary.MinDurationFrames,
            matteColor: Blue.WithAlpha(.75)));
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void TheLongestWindowIsAcceptedWhenTheBudgetAllows()
    {
        var document = Stage(64, 64);
        var before = LayerIds(document);
        Assert.True(Apply(MaskRevealKind.DiagonalSlash, document, durationFrames: MaskRevealLibrary.MaxDurationFrames));
        AssertPlatesOwnOneFrameInside(document, before, Start, Start + MaskRevealLibrary.MaxDurationFrames);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void ACanvasNoSurfaceCanHoldIsRefusedWithoutAllocating()
    {
        // 30000 x 7000 is over the per-surface pixel ceiling, and nothing may be allocated to find out.
        var document = ManifestOnly(30000, 7000);
        Assert.False(Apply(MaskRevealKind.IrisCircle, document));
        Assert.Null(document.Snapshot.Manifest.Timeline);
        Assert.False(document.CanUndo);

        // A side past the supported length is refused the same way, before any surface exists.
        Assert.False(Apply(MaskRevealKind.IrisCircle, ManifestOnly(Limits.MaxSide + 1, 1)));

        // A canvas that is tiny on one axis is still a real reveal, not a division by zero.
        foreach (var (width, height) in new[] { (1, 1), (30000, 1), (1, 30000) })
        {
            var thin = ManifestOnly(width, height);
            Assert.True(Apply(MaskRevealKind.CrossStarZoom, thin, durationFrames: MaskRevealLibrary.MinDurationFrames),
                $"A {width}x{height} canvas should still reveal.");
            ProjectValidator.Validate(thin.Snapshot.Manifest);
            var surface = thin.Snapshot.Images.Values.Single();
            Assert.Equal(width, surface.Width);
            Assert.Equal(height, surface.Height);
        }
    }

    [Fact]
    public void AWindowThePixelBudgetCannotPayForIsRefused()
    {
        // 239 plates of a 2000 x 2000 canvas is over the 800 MP document ceiling on any machine.
        var document = Stage(2000, 2000);
        string manifest = ManifestJson.Serialize(document.Snapshot.Manifest);
        Assert.False(Apply(MaskRevealKind.VenetianBlinds, document, durationFrames: MaskRevealLibrary.MaxDurationFrames));
        Assert.Equal(manifest, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Null(document.Snapshot.Manifest.Timeline);

        // The same reveal fits once the window is short enough for the budget.
        Assert.True(Apply(MaskRevealKind.VenetianBlinds, document, durationFrames: 4));
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void ADocumentAtTheLayerCeilingIsRefused()
    {
        var document = ManifestOnly(64, 64);
        for (int index = 0; index < Limits.MaxLayers; index++)
        {
            document.Snapshot.Manifest.Layers.Add(new ProjectLayerRecord
            {
                Id = Guid.NewGuid(),
                Name = $"Filler {index}",
                IsVisible = true,
                IsGroup = false,
                Transform = new LayerTransform { Origin = new PointD(0, 0), Size = new SizeD(64, 64) },
            });
        }
        Guid history = document.CurrentHistoryId;
        Assert.False(Apply(MaskRevealKind.IrisCircle, document));
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(Limits.MaxLayers, document.Snapshot.Manifest.Layers.Count);
        Assert.Null(document.Snapshot.Manifest.Timeline);
    }

    // ---- tool-facing names ----

    [Fact]
    public void EveryKindHasAStableNameAndRoundTrips()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kind in Kinds)
        {
            string name = MaskRevealLibrary.Name(kind);
            Assert.True(seen.Add(name), $"{kind} and another kind share the name {name}.");
            Assert.False(name.Contains('_', StringComparison.Ordinal));
            Assert.True(MaskRevealLibrary.TryParseName(name, out var parsed), $"{name} does not parse back.");
            Assert.Equal(kind, parsed);

            // The snake-case spelling a client is likely to send, in any case, parses too.
            string snake = string.Concat(name.Select(character =>
                char.IsUpper(character) ? "_" + character : character.ToString())).TrimStart('_');
            Assert.True(MaskRevealLibrary.TryParseName(snake.ToUpperInvariant(), out parsed), $"{snake} does not parse.");
            Assert.Equal(kind, parsed);
        }

        Assert.False(MaskRevealLibrary.TryParseName("sparkle", out _));
        Assert.False(MaskRevealLibrary.TryParseName(null, out _));
        Assert.False(MaskRevealLibrary.TryParseName("   ", out _));
        Assert.Equal(MaskRevealKind.IrisCircle, Parse(" Iris "));
        Assert.Equal(MaskRevealKind.DiagonalSlash, Parse("diagonal-slash"));
        Assert.Equal(MaskRevealKind.VenetianBlinds, Parse("blinds"));
        Assert.Equal(MaskRevealKind.SplitCurtain, Parse("curtain"));
        Assert.Equal(MaskRevealKind.CrossStarZoom, Parse("star"));

        // The documented defaults are the ones the tool advertises.
        Assert.Equal(14, MaskRevealLibrary.DefaultDurationFrames);
        Assert.Equal(1, MaskRevealLibrary.DefaultMatteColor.Alpha);
        Assert.Equal(0, MaskRevealLibrary.DefaultMatteColor.Red);
        Assert.Equal(7, MaskRevealLibrary.BlindsSlats);
        Assert.InRange(MaskRevealLibrary.SlashAngleDeg, 1, 89);
        Assert.True(MaskRevealLibrary.MinDurationFrames < MaskRevealLibrary.DefaultDurationFrames);
        Assert.True(MaskRevealLibrary.DefaultDurationFrames < MaskRevealLibrary.MaxDurationFrames);
    }

    private static MaskRevealKind Parse(string text)
    {
        Assert.True(MaskRevealLibrary.TryParseName(text, out var kind), $"{text} does not parse.");
        return kind;
    }

    /// <summary>A document with a canvas but no pixels, for the canvases no surface can hold.</summary>
    private static EditorDocument ManifestOnly(int width, int height) => new(new ProjectSnapshot
    {
        Manifest = new ProjectManifest
        {
            DocumentId = Guid.NewGuid(),
            Width = width,
            Height = height,
            Resolution = 72,
        },
        Images = new Dictionary<Guid, Surface>(),
        Masks = new Dictionary<Guid, MaskSurface>(),
    });
}
