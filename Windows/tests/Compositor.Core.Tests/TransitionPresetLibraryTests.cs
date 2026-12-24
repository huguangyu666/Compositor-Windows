using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

public sealed class TransitionPresetLibraryTests
{
    private const int Width = 96;
    private const int Height = 64;

    // --- Glitch cut ---

    [Fact]
    public void GlitchCutAddsAClippedGlitchSlashThatPeaksOnTheCutInOneUndoStep()
    {
        var doc = Document(out _);
        int cut = 24;
        var (before, history, baseline) = Capture(doc, cut);

        var layer = TransitionPresetLibrary.ApplyGlitchCutTransition(doc, cut, 10);

        Assert.NotNull(layer);
        Assert.Equal(AdjustmentKind.GlitchSlash, layer!.Adjustment?.Kind);
        Assert.Equal(14, layer.Adjustment!.GlitchSlashSettings!.SliceCount);
        Assert.Equal(cut - 5, Track(doc, layer.Id).InFrame);
        Assert.Equal(cut + 5, Track(doc, layer.Id).OutFrame);
        Assert.Equal(new[] { cut - 5, cut, cut + 4 }, EffectFrames(doc, layer.Id));
        Assert.Equal(new[] { 0.0, 78.0, 0.0 }, EffectAmounts(doc, layer.Id));
        Assert.Equal("smooth", Track(doc, layer.Id).EffectAmount[0].Interpolation);

        // The transition reads the whole composite, so it is authored at the top of the stack.
        Assert.Equal(layer.Id, doc.Snapshot.Manifest.Layers[^1].Id);
        Assert.True(doc.Snapshot.Manifest.Version >= 23);
        AssertSingleUndoRestores(doc, before, history, cut, baseline);
    }

    [Fact]
    public void GlitchCutStaysClippedOutsideItsWindowAndStaysDeterministicAcrossReapply()
    {
        var doc = Document(out _);
        int cut = 24;
        var (before, history, baseline) = Capture(doc, cut);

        Assert.NotNull(TransitionPresetLibrary.ApplyGlitchCutTransition(doc, cut, 10));
        var atCut = Frame(doc, cut);
        Assert.NotEqual(baseline, atCut);

        // One frame past the clip the previous shot is byte-identical again.
        Assert.Equal(baseline, Frame(doc, cut + 5));

        // Fixed seeds: undoing and reapplying reproduces the exact same frames.
        Assert.True(doc.Undo());
        Assert.Equal(history, doc.CurrentHistoryId);
        Assert.NotNull(TransitionPresetLibrary.ApplyGlitchCutTransition(doc, cut, 10));
        Assert.Equal(atCut, Frame(doc, cut));
        Assert.True(doc.Undo());
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
    }

    // --- Film burn ---

    [Fact]
    public void FilmBurnAddsAClippedBurnThatPeaksOnTheCutInOneUndoStep()
    {
        var doc = Document(out _);
        int cut = 30;
        var (before, history, baseline) = Capture(doc, cut);

        var layer = TransitionPresetLibrary.ApplyFilmBurnTransition(doc, cut, 16);

        Assert.NotNull(layer);
        Assert.Equal(AdjustmentKind.FilmBurn, layer!.Adjustment?.Kind);
        Assert.Equal(cut - 8, Track(doc, layer.Id).InFrame);
        Assert.Equal(cut + 8, Track(doc, layer.Id).OutFrame);
        Assert.Equal(new[] { cut - 8, cut, cut + 7 }, EffectFrames(doc, layer.Id));
        Assert.Equal(new[] { 0.0, 95.0, 0.0 }, EffectAmounts(doc, layer.Id));
        Assert.True(doc.Snapshot.Manifest.Version >= 25);
        AssertSingleUndoRestores(doc, before, history, cut, baseline);
    }

    [Fact]
    public void FilmBurnUsesTheSuppliedLeakColorsAndClampsOutOfRangeChannels()
    {
        var doc = Document(out _);
        int cut = 30;
        var (before, history, baseline) = Capture(doc, cut);

        var layer = TransitionPresetLibrary.ApplyFilmBurnTransition(doc, cut, 16,
            new AdjustmentColor(1.4, .2, -.3), new AdjustmentColor(.1, .9, 1.6));

        Assert.NotNull(layer);
        var settings = layer!.Adjustment!.FilmBurnSettings!;
        Assert.Equal(1.0, settings.ColorA.Red, 6);
        Assert.Equal(.2, settings.ColorA.Green, 6);
        Assert.Equal(0.0, settings.ColorA.Blue, 6);
        Assert.Equal(.1, settings.ColorB.Red, 6);
        Assert.Equal(.9, settings.ColorB.Green, 6);
        Assert.Equal(1.0, settings.ColorB.Blue, 6);
        AssertSingleUndoRestores(doc, before, history, cut, baseline);
    }

    [Fact]
    public void FilmBurnDefaultsToTheCinemaWarmLeakWhenNoColorsAreGiven()
    {
        var doc = Document(out _);
        var layer = TransitionPresetLibrary.ApplyFilmBurnTransition(doc, 20);

        Assert.NotNull(layer);
        var settings = layer!.Adjustment!.FilmBurnSettings!;
        Assert.Equal(.95, settings.ColorA.Red, 6);
        Assert.Equal(.10, settings.ColorA.Green, 6);
        Assert.Equal(.16, settings.ColorA.Blue, 6);
        Assert.Equal(1.0, settings.ColorB.Red, 6);
        Assert.Equal(.68, settings.ColorB.Green, 6);
        Assert.Equal(.18, settings.ColorB.Blue, 6);
    }

    // --- Manga shutter ---

    [Fact]
    public void MangaShutterSweepsItsBarsAcrossTheCutInOneUndoStep()
    {
        var doc = Document(out _);
        int cut = 28;
        var (before, history, baseline) = Capture(doc, cut);

        var layer = TransitionPresetLibrary.ApplyMangaShutterTransition(doc, cut, 14, -14);

        Assert.NotNull(layer);
        Assert.Equal(AdjustmentKind.MangaShutter, layer!.Adjustment?.Kind);
        Assert.Equal(-14.0, layer.Adjustment!.MangaShutterSettings!.AngleDeg, 6);
        Assert.Equal(5, layer.Adjustment.MangaShutterSettings.BarCount);
        Assert.Equal(cut - 7, Track(doc, layer.Id).InFrame);
        Assert.Equal(cut + 7, Track(doc, layer.Id).OutFrame);
        Assert.Equal(new[] { cut - 7, cut, cut + 6 }, EffectFrames(doc, layer.Id));
        Assert.Equal(new[] { 0.0, 96.0, 0.0 }, EffectAmounts(doc, layer.Id));
        AssertSingleUndoRestores(doc, before, history, cut, baseline);
    }

    [Fact]
    public void MangaShutterClampsTheShutterAngleToItsSupportedRange()
    {
        var doc = Document(out _);
        var layer = TransitionPresetLibrary.ApplyMangaShutterTransition(doc, 20, 14, -400);
        Assert.NotNull(layer);
        Assert.Equal(-89.0, layer!.Adjustment!.MangaShutterSettings!.AngleDeg, 6);
    }

    // --- Radial eruption ---

    [Fact]
    public void RadialEruptSweepsItsInkBurstAcrossTheCutInOneUndoStep()
    {
        var doc = Document(out _);
        int cut = 26;
        var (before, history, baseline) = Capture(doc, cut);

        var layer = TransitionPresetLibrary.ApplyRadialEruptTransition(doc, cut, 14);

        Assert.NotNull(layer);
        Assert.Equal(AdjustmentKind.RadialErupt, layer!.Adjustment?.Kind);
        Assert.Equal(16, layer.Adjustment!.RadialEruptSettings!.Spokes);
        Assert.Equal(.14, layer.Adjustment.RadialEruptSettings.Jaggedness, 6);
        Assert.Equal(cut - 7, Track(doc, layer.Id).InFrame);
        Assert.Equal(cut + 7, Track(doc, layer.Id).OutFrame);
        Assert.Equal(new[] { cut - 7, cut, cut + 6 }, EffectFrames(doc, layer.Id));
        Assert.Equal(new[] { 0.0, 95.0, 0.0 }, EffectAmounts(doc, layer.Id));
        AssertSingleUndoRestores(doc, before, history, cut, baseline);
    }

    // --- Impact zoom ---

    [Fact]
    public void ImpactZoomPeaksItsRadialBlurOnTheCutInOneUndoStep()
    {
        var doc = Document(out _);
        int cut = 22;
        var (before, history, baseline) = Capture(doc, cut);

        var layer = TransitionPresetLibrary.ApplyImpactZoomTransition(doc, cut, 12);

        Assert.NotNull(layer);
        Assert.Equal(AdjustmentKind.RadialZoomBlur, layer!.Adjustment?.Kind);
        Assert.Equal(14, layer.Adjustment!.RadialZoomBlurSettings!.Samples);
        Assert.Equal(cut - 6, Track(doc, layer.Id).InFrame);
        Assert.Equal(cut + 6, Track(doc, layer.Id).OutFrame);
        Assert.Equal(new[] { cut - 6, cut, cut + 5 }, EffectFrames(doc, layer.Id));
        Assert.Equal(new[] { 0.0, 90.0, 0.0 }, EffectAmounts(doc, layer.Id));
        Assert.True(doc.Snapshot.Manifest.Version >= 24);
        AssertSingleUndoRestores(doc, before, history, cut, baseline);
    }

    // --- Whip pan ---

    [Fact]
    public void WhipPanKeysTheOutgoingLayerOffScreenAndTheIncomingLayerOntoCenterInOneUndoStep()
    {
        var doc = WhipDocument(out var outgoing, out var incoming);
        int cut = 24;
        var (before, history, baseline) = Capture(doc, cut);
        Assert.True(before.Length > 0);

        Assert.True(TransitionPresetLibrary.ApplyWhipPanTransition(doc, outgoing.Id, incoming.Id, cut, 10));

        var outTrack = Track(doc, outgoing.Id);
        var inTrack = Track(doc, incoming.Id);
        Assert.Equal(cut, outTrack.OutFrame);
        Assert.Equal(cut, inTrack.InFrame);
        Assert.True(inTrack.OutFrame > cut);
        Assert.Equal(new[] { cut - 5, cut }, outTrack.PositionX.Select(key => key.Frame).ToArray());
        Assert.Equal(40.0, outTrack.PositionX[0].Value, 6);
        Assert.Equal(Width + 20 + 24.0, outTrack.PositionX[1].Value, 6);
        Assert.Equal(new[] { cut, cut + 5 }, inTrack.PositionX.Select(key => key.Frame).ToArray());
        Assert.Equal(-20.0 - 24, inTrack.PositionX[0].Value, 6);
        Assert.Equal(70.0, inTrack.PositionX[1].Value, 6);

        // One clipped motion-blur spike covers the seam.
        var blur = doc.Snapshot.Manifest.Layers.Single(layer => layer.Adjustment?.Kind == AdjustmentKind.MotionBlur);
        Assert.Equal(0.0, blur.Adjustment!.MotionAngle ?? double.NaN, 6);
        Assert.True(blur.Adjustment.MotionDistance >= 24);
        Assert.Equal(cut - 1, Track(doc, blur.Id).InFrame);
        Assert.Equal(cut + 2, Track(doc, blur.Id).OutFrame);
        Assert.Equal(blur.Id, doc.Snapshot.Manifest.Layers[^1].Id);

        AssertSingleUndoRestores(doc, before, history, cut, baseline);
    }

    [Fact]
    public void WhipPanTravelsTheOtherWayWhenMoveRightIsFalse()
    {
        var doc = WhipDocument(out var outgoing, out var incoming);
        int cut = 24;
        var (before, history, baseline) = Capture(doc, cut);

        Assert.True(TransitionPresetLibrary.ApplyWhipPanTransition(doc, outgoing.Id, incoming.Id, cut, 10, moveRight: false));

        var outTrack = Track(doc, outgoing.Id);
        var inTrack = Track(doc, incoming.Id);
        Assert.Equal(-20.0 - 24, outTrack.PositionX[^1].Value, 6);
        Assert.Equal(Width + 20 + 24.0, inTrack.PositionX[0].Value, 6);
        AssertSingleUndoRestores(doc, before, history, cut, baseline);
    }

    [Fact]
    public void WhipPanClampsItsWindowAtTheStartOfTheTimeline()
    {
        var doc = WhipDocument(out var outgoing, out var incoming);

        Assert.True(TransitionPresetLibrary.ApplyWhipPanTransition(doc, outgoing.Id, incoming.Id, cutFrame: 1, durationFrames: 10));

        var outTrack = Track(doc, outgoing.Id);
        var inTrack = Track(doc, incoming.Id);
        Assert.Equal(0, outTrack.PositionX[0].Frame);
        Assert.Equal(1, outTrack.PositionX[^1].Frame);
        Assert.Equal(1, inTrack.PositionX[0].Frame);
        Assert.Equal(6, inTrack.PositionX[^1].Frame);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    // --- Shared behavior ---

    [Fact]
    public void SpikeTransitionsClampVeryShortDurationsToTheSupportedMinimum()
    {
        var doc = Document(out _);
        var layer = TransitionPresetLibrary.ApplyGlitchCutTransition(doc, 40, 1);

        Assert.NotNull(layer);
        var track = Track(doc, layer!.Id);
        Assert.Equal(39, track.InFrame);
        Assert.Equal(42, track.OutFrame);
        Assert.Equal(new[] { 39, 40, 41 }, track.EffectAmount.Select(key => key.Frame).ToArray());
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void TransitionsBuildTheirTimelineOnAFreshDocumentAndUndoRemovesIt()
    {
        var doc = EditorDocument.Create(Width, Height);
        doc.ImportImage(Checker(Width, Height, 200, 110, 60), "Plate");
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        int cut = 10;

        var layer = TransitionPresetLibrary.ApplyGlitchCutTransition(doc, cut, 10);

        Assert.NotNull(layer);
        var timeline = doc.Snapshot.Manifest.Timeline;
        Assert.NotNull(timeline);
        Assert.Equal(120, timeline!.DurationFrames);
        Assert.Equal(30, timeline.FramesPerSecond);
        Assert.True(doc.Undo());
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void InvalidRequestsAreRefusedWithoutAddingHistory()
    {
        var doc = Document(out var plate);
        var background = doc.Snapshot.Manifest.Layers[0];
        Assert.True(doc.AddFolder());
        var folder = doc.Snapshot.Manifest.Layers.First(layer => layer.IsGroupOrFalse);
        var adjustment = doc.AddAdjustment(AdjustmentKind.Exposure);
        var history = doc.CurrentHistoryId;
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.Null(TransitionPresetLibrary.ApplyGlitchCutTransition(doc, -1));
        Assert.Null(TransitionPresetLibrary.ApplyFilmBurnTransition(doc, ProjectTimeline.MaxFrames));
        Assert.Null(TransitionPresetLibrary.ApplyRadialEruptTransition(doc, -4));
        Assert.Null(TransitionPresetLibrary.ApplyImpactZoomTransition(doc, -1));
        Assert.Null(TransitionPresetLibrary.ApplyMangaShutterTransition(doc, 8, 14, double.NaN));
        Assert.Null(TransitionPresetLibrary.ApplyMangaShutterTransition(doc, 8, 14, double.PositiveInfinity));
        Assert.False(TransitionPresetLibrary.ApplyWhipPanTransition(doc, plate.Id, plate.Id, 8));
        Assert.False(TransitionPresetLibrary.ApplyWhipPanTransition(doc, background.Id, plate.Id, 0));
        Assert.False(TransitionPresetLibrary.ApplyWhipPanTransition(doc, plate.Id, Guid.NewGuid(), 8));
        Assert.False(TransitionPresetLibrary.ApplyWhipPanTransition(doc, folder.Id, plate.Id, 8));
        Assert.False(TransitionPresetLibrary.ApplyWhipPanTransition(doc, adjustment.Id, plate.Id, 8));
        Assert.False(TransitionPresetLibrary.ApplyWhipPanTransition(doc, plate.Id, adjustment.Id, 8));

        Assert.Equal(history, doc.CurrentHistoryId);
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.False(doc.CanRedo);
    }

    [Fact]
    public async Task FilmBurnPresetSurvivesSaveAndReopenWithTheSameCutFramePixels()
    {
        var doc = Document(out _);
        int cut = 30;
        var layer = TransitionPresetLibrary.ApplyFilmBurnTransition(doc, cut);
        Assert.NotNull(layer);
        var atCut = Frame(doc, cut);
        string path = Path.Combine(Path.GetTempPath(), "transition-filmburn-" + Guid.NewGuid().ToString("N") + ".comp");
        try
        {
            await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path);
            var reopened = await ProjectStore.LoadAsync(path);

            ProjectValidator.Validate(reopened.Manifest);
            Assert.Equal(25, reopened.Manifest.Version);
            Assert.Equal(atCut, Frame(reopened, cut));
        }
        finally
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
    }

    // --- Helpers ---

    private static void AssertSingleUndoRestores(EditorDocument doc, string before, Guid history, int cut, byte[] baseline)
    {
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.NotEqual(baseline, Frame(doc, cut));
        Assert.True(doc.CanUndo);
        var committed = doc.CurrentHistoryId;
        Assert.NotEqual(history, committed);

        Assert.True(doc.Undo());

        Assert.Equal(history, doc.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(baseline, Frame(doc, cut));

        Assert.True(doc.Redo());
        Assert.Equal(committed, doc.CurrentHistoryId);
    }

    private static (string Before, Guid History, byte[] Baseline) Capture(EditorDocument doc, int frame) =>
        (ManifestJson.Serialize(doc.Snapshot.Manifest), doc.CurrentHistoryId, Frame(doc, frame));

    /// <summary>A canvas sized document with a textured plate, so the transitions have real pixels to act on.</summary>
    private static EditorDocument Document(out ProjectLayerRecord plate)
    {
        var doc = EditorDocument.Create(Width, Height);
        plate = doc.ImportImage(Checker(Width, Height, 210, 120, 60), "Plate");
        Assert.True(doc.SetAnimationSettings(120, 30, false));
        return doc;
    }

    /// <summary>Two offset plates for the whip pan, with no timeline yet.</summary>
    private static EditorDocument WhipDocument(out ProjectLayerRecord outgoing, out ProjectLayerRecord incoming)
    {
        var doc = EditorDocument.Create(Width, Height);
        doc.ImportImage(Checker(Width, Height, 60, 60, 70), "Backdrop");
        outgoing = doc.ImportImage(Checker(40, Height, 40, 200, 90), "Outgoing");
        outgoing.Transform = Placement(20, 0, 40, Height);
        incoming = doc.ImportImage(Checker(40, Height, 60, 90, 220), "Incoming");
        incoming.Transform = Placement(50, 0, 40, Height);
        return doc;
    }

    private static LayerTransform Placement(double x, double y, double width, double height) =>
        new() { Origin = new PointD(x, y), Size = new SizeD(width, height) };

    private static LayerAnimationTrack Track(EditorDocument doc, Guid layerId) =>
        doc.Snapshot.Manifest.Timeline!.Tracks.Single(track => track.LayerId == layerId);

    private static int[] EffectFrames(EditorDocument doc, Guid layerId) =>
        Track(doc, layerId).EffectAmount.Select(key => key.Frame).ToArray();

    private static double[] EffectAmounts(EditorDocument doc, Guid layerId) =>
        Track(doc, layerId).EffectAmount.Select(key => key.Value).ToArray();

    private static byte[] Frame(EditorDocument doc, int frame) => Frame(doc.Snapshot, frame);

    private static byte[] Frame(ProjectSnapshot snapshot, int frame) =>
        [.. new CanvasCompositor(AnimationEvaluator.Evaluate(snapshot, frame)).Render().Pixels];

    private static Surface Checker(int width, int height, byte red, byte green, byte blue)
    {
        var image = new Surface(width, height);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int p = y * image.Stride + x * 4;
            bool bright = (x / 6 + y / 6) % 2 == 0;
            image.Pixels[p] = bright ? red : (byte)(red / 4);
            image.Pixels[p + 1] = bright ? green : (byte)(green / 4);
            image.Pixels[p + 2] = bright ? blue : (byte)(blue / 4);
            image.Pixels[p + 3] = 255;
        }
        return image;
    }
}
