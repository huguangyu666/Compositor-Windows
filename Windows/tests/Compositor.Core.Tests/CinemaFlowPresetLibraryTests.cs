using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

public sealed class CinemaFlowPresetLibraryTests
{
    private static Surface Checker(int w = 128, int h = 72, byte r = 180, byte g = 40, byte b = 50)
    {
        var s = new Surface(w, h);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int idx = y * s.Stride + x * 4;
            bool hi = ((x / 8) + (y / 8)) % 2 == 0;
            s.Pixels[idx] = hi ? r : (byte)(r / 3);
            s.Pixels[idx + 1] = hi ? g : (byte)(g / 3);
            s.Pixels[idx + 2] = hi ? b : (byte)(b / 3);
            s.Pixels[idx + 3] = 255;
        }
        return s;
    }

    [Theory]
    [InlineData("zoom_in")]
    [InlineData("zoom_out")]
    [InlineData("whip_left")]
    [InlineData("whip_right")]
    [InlineData("dolly_rise")]
    public void SpeedGraphFlow_AllFiveModes_ProduceValidSingleUndoAnimation(string mode)
    {
        var doc = EditorDocument.Create(320, 180);
        var layer = doc.ImportImage(Checker(320, 180), "Hero");
        int beforeLayers = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(CinemaFlowPresetLibrary.ApplySpeedGraphFlow(doc, layer.Id, 0, 40, mode, intensity: 1.0, addTransitionBlur: true));
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        var track = doc.Snapshot.Manifest.Timeline!.Tracks.Single(t => t.LayerId == layer.Id);
        Assert.True(track.ScaleX.Count >= 20);
        Assert.True(track.RotateY.Count >= 20);

        Assert.True(doc.Undo());
        Assert.Equal(beforeLayers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void MatchCutZoomAndWhipPan_BridgeTwoLayersInSingleUndo()
    {
        var doc = EditorDocument.Create(320, 180);
        var a = doc.ImportImage(Checker(320, 180, 200, 40, 40), "ShotA");
        var b = doc.ImportImage(Checker(320, 180, 40, 100, 210), "ShotB");
        int beforeCount = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(CinemaFlowPresetLibrary.ApplyMatchCutZoom(doc, a.Id, b.Id, cutFrame: 30, transitionHalfFrames: 8, zoomIn: true));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.Undo());
        Assert.Equal(beforeCount, doc.Snapshot.Manifest.Layers.Count);

        Assert.True(CinemaFlowPresetLibrary.ApplyMatchCutWhipPan(doc, a.Id, b.Id, cutFrame: 30, transitionHalfFrames: 7, moveLeft: true));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.Undo());
        Assert.Equal(beforeCount, doc.Snapshot.Manifest.Layers.Count);
    }

    [Fact]
    public void ParallaxWindowPass_ForegroundSweepsStrictlyMoreThanBackground()
    {
        var doc = EditorDocument.Create(320, 180);
        var bg = doc.ImportImage(Checker(320, 180, 120, 30, 40), "Inner");
        var fg = doc.ImportImage(Checker(320, 180, 30, 30, 40), "Window");

        Assert.True(CinemaFlowPresetLibrary.ApplyParallaxWindowPass(doc, bg.Id, fg.Id, 0, 40, sweepPx: 240, depthRatio: 2.2));
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        var bgTrack = doc.Snapshot.Manifest.Timeline!.Tracks.Single(t => t.LayerId == bg.Id);
        var fgTrack = doc.Snapshot.Manifest.Timeline!.Tracks.Single(t => t.LayerId == fg.Id);
        double bgTravel = Math.Abs(bgTrack.PositionX[0].Value - bgTrack.PositionX[^1].Value);
        double fgTravel = Math.Abs(fgTrack.PositionX[0].Value - fgTrack.PositionX[^1].Value);
        Assert.True(fgTravel > bgTravel * 1.5, $"Foreground window travel ({fgTravel}) must exceed background ({bgTravel}).");
    }

    [Fact]
    public void CinemaScopeFinish_CrimsonEyeGlint_AndBeatPulseChain_WorkCleanly()
    {
        var doc = EditorDocument.Create(320, 180);
        var plate = doc.ImportImage(Checker(320, 180, 80, 80, 90), "Plate");
        byte[] baseline = [.. new CanvasCompositor(doc.Snapshot).Render().Pixels];

        var lb = CinemaFlowPresetLibrary.ApplyCinemaScopeFinish(doc, 0, 60, letterboxPx: 24);
        Assert.NotNull(lb);
        var glint = CinemaFlowPresetLibrary.ApplyCrimsonEyeGlint(doc, 0.48, 0.45, peakFrame: 20, halfSpanFrames: 5, radiusPx: 140);
        Assert.NotNull(glint);
        Assert.True(CinemaFlowPresetLibrary.ApplyBeatPulseChain(doc, plate.Id, [10, 22, 34], pumpScale: 1.14, tiltDeg: 2.5));

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        byte[] atPeak = [.. new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, 20)).Render().Pixels];
        Assert.NotEqual(baseline, atPeak);
    }

    [Fact]
    public void InvalidInputs_ReturnFalseOrNullWithoutMutating()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.False(CinemaFlowPresetLibrary.ApplySpeedGraphFlow(doc, Guid.NewGuid(), 0, 30));
        Assert.False(CinemaFlowPresetLibrary.ApplyMatchCutZoom(doc, Guid.NewGuid(), Guid.NewGuid(), 15));
        Assert.False(CinemaFlowPresetLibrary.ApplyMatchCutWhipPan(doc, Guid.NewGuid(), Guid.NewGuid(), 15));
        Assert.False(CinemaFlowPresetLibrary.ApplyParallaxWindowPass(doc, Guid.NewGuid(), Guid.NewGuid(), 0, 30));
        Assert.Null(CinemaFlowPresetLibrary.ApplyCrimsonEyeGlint(doc, 0.5, 0.5, -1));
        Assert.False(CinemaFlowPresetLibrary.ApplyBeatPulseChain(doc, Guid.NewGuid(), [10]));
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }
}
