using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The frame color and exposure analyzer: exact 256-bin RGB and luma counts, the crushed-black,
/// blown-highlight and saturation measurements drawn from them, the exposure verdict and its
/// recommendations, and the two ways a project reaches the analyzer — a raw RGBA buffer and a frame
/// rendered through the compositor.
/// <para>
/// The automatic fix is covered the way the other local correction tools are: it edits the document
/// with native adjustments (never pixels), the committed manifest passes validation with zero errors,
/// one Undo puts the document back exactly as it was, a target Exposure layer is updated in place
/// instead of duplicated, and a Levels target keeps its exposure layer underneath it.
/// </para>
/// </summary>
public sealed class ColorHistogramAnalyzerTests
{
    // --- Buffer helpers ---

    /// <summary>A tightly packed RGBA buffer of one straight color.</summary>
    private static byte[] Solid(int pixels, byte red, byte green, byte blue, byte alpha = 255)
    {
        var bytes = new byte[pixels * 4];
        for (int index = 0; index < bytes.Length; index += 4)
        {
            bytes[index] = red;
            bytes[index + 1] = green;
            bytes[index + 2] = blue;
            bytes[index + 3] = alpha;
        }
        return bytes;
    }

    /// <summary>A one-row RGBA buffer whose gray values are 0, 1, 2 … in order.</summary>
    private static byte[] GrayRamp(int pixels)
    {
        var bytes = new byte[pixels * 4];
        for (int index = 0; index < pixels; index++)
        {
            byte value = (byte)Math.Round(index * 255.0 / (pixels - 1), MidpointRounding.AwayFromZero);
            int at = index * 4;
            bytes[at] = value;
            bytes[at + 1] = value;
            bytes[at + 2] = value;
            bytes[at + 3] = 255;
        }
        return bytes;
    }

    /// <summary>Writes one premultiplied pixel, the way every surface in the port stores them.</summary>
    private static void Write(Surface surface, int x, int y, byte straightRed, byte straightGreen,
        byte straightBlue, byte alpha)
    {
        int at = y * surface.Stride + x * 4;
        surface.Pixels[at] = (byte)Math.Round(straightRed * alpha / 255.0, MidpointRounding.AwayFromZero);
        surface.Pixels[at + 1] = (byte)Math.Round(straightGreen * alpha / 255.0, MidpointRounding.AwayFromZero);
        surface.Pixels[at + 2] = (byte)Math.Round(straightBlue * alpha / 255.0, MidpointRounding.AwayFromZero);
        surface.Pixels[at + 3] = alpha;
    }

    /// <summary>A surface with one vertical gray ramp from <paramref name="first"/> to <paramref name="last"/>.</summary>
    private static Surface Gradient(int width, int height, byte first, byte last)
    {
        var surface = new Surface(width, height);
        for (int x = 0; x < width; x++)
        {
            byte value = (byte)Math.Round(first + (last - first) * x / (double)(width - 1),
                MidpointRounding.AwayFromZero);
            for (int y = 0; y < height; y++) Write(surface, x, y, value, value, value, 255);
        }
        return surface;
    }

    // --- Exact histograms and clipping ---

    [Fact]
    public void PureBlackLandsInBinZeroAndIsFullyCrushed()
    {
        var report = ColorHistogramAnalyzer.AnalyzeRgbaBuffer(Solid(8, 0, 0, 0), 4, 2);

        Assert.Equal(8, report.PixelCount);
        Assert.Equal(4, report.Width);
        Assert.Equal(2, report.Height);
        Assert.Equal(8, report.RedBins[0]);
        Assert.Equal(8, report.GreenBins[0]);
        Assert.Equal(8, report.BlueBins[0]);
        Assert.Equal(8, report.LumaBins[0]);
        Assert.Equal(0, report.MeanLuma);
        Assert.Equal(100, report.CrushedBlackPercent);
        Assert.Equal(0, report.BlownHighlightPercent);
        Assert.Equal(0, report.DynamicRange);
        Assert.Equal(0, report.MeanSaturation);
        Assert.Equal(ExposureVerdicts.Underexposed, report.ExposureVerdict);
        Assert.Equal(0, report.BlackPoint);
        Assert.Equal(0, report.WhitePoint);
        // A fully black frame asks for the analyzer's maximum lift.
        Assert.Equal(4, report.RecommendedExposureDelta);
        Assert.Equal(0, report.RecommendedContrastDelta);
        Assert.True(report.NeedsCorrection);
    }

    [Fact]
    public void PureWhiteLandsInTheLastBinAndIsFullyBlown()
    {
        var report = ColorHistogramAnalyzer.AnalyzeRgbaBuffer(Solid(6, 255, 255, 255), 3, 2);

        Assert.Equal(6, report.RedBins[255]);
        Assert.Equal(6, report.GreenBins[255]);
        Assert.Equal(6, report.BlueBins[255]);
        Assert.Equal(6, report.LumaBins[255]);
        Assert.Equal(1, report.MeanLuma);
        Assert.Equal(0, report.CrushedBlackPercent);
        Assert.Equal(100, report.BlownHighlightPercent);
        Assert.Equal(0, report.DynamicRange);
        Assert.Equal(0, report.MeanSaturation);
        Assert.Equal(ExposureVerdicts.Overexposed, report.ExposureVerdict);
        Assert.Equal(255, report.BlackPoint);
        Assert.Equal(255, report.WhitePoint);
        // The analyzer may only ask for less light when the highlights are already gone.
        Assert.True(report.RecommendedExposureDelta < 0);
        Assert.Equal(0, report.RecommendedContrastDelta);
    }

    [Fact]
    public void MidGrayLandsInBin128AndSitsInTheBalancedBand()
    {
        var report = ColorHistogramAnalyzer.AnalyzeRgbaBuffer(Solid(16, 128, 128, 128), 4, 4);

        Assert.Equal(16, report.RedBins[128]);
        Assert.Equal(16, report.GreenBins[128]);
        Assert.Equal(16, report.BlueBins[128]);
        Assert.Equal(16, report.LumaBins[128]);
        Assert.Equal(128.0 / 255.0, report.MeanLuma, 12);
        Assert.Equal(0, report.CrushedBlackPercent);
        Assert.Equal(0, report.BlownHighlightPercent);
        Assert.Equal(0, report.DynamicRange);
        Assert.Equal(0, report.MeanSaturation);
        Assert.Equal(ExposureVerdicts.Balanced, report.ExposureVerdict);
        Assert.Equal(0, report.RecommendedExposureDelta);
        // A flat plate has no detail to stretch, so contrast is left alone as well.
        Assert.Equal(0, report.RecommendedContrastDelta);
        Assert.False(report.NeedsCorrection);
    }

    [Fact]
    public void PureRedReportsFullSaturationAndRec709Luma()
    {
        var report = ColorHistogramAnalyzer.AnalyzeRgbaBuffer(Solid(5, 255, 0, 0), 5, 1);

        Assert.Equal(5, report.RedBins[255]);
        Assert.Equal(5, report.GreenBins[0]);
        Assert.Equal(5, report.BlueBins[0]);
        // 0.2126 * 255 rounds to 54 in Rec. 709 luma.
        Assert.Equal(5, report.LumaBins[54]);
        Assert.Equal(54.0 / 255.0, report.MeanLuma, 12);
        Assert.Equal(1, report.MeanSaturation);
        Assert.Equal(0, report.CrushedBlackPercent);
        Assert.Equal(0, report.BlownHighlightPercent);
        Assert.Equal(0, report.DynamicRange);
        Assert.Equal(ExposureVerdicts.Underexposed, report.ExposureVerdict);
        Assert.Equal(2.333, report.RecommendedExposureDelta, 3);
    }

    [Fact]
    public void HalfBlackHalfWhiteIsClippedAtBothEnds()
    {
        // Two crushed pixels and two blown ones: the mean is healthy, but both ends lost detail.
        var bytes = new byte[4 * 4];
        bytes[3] = bytes[7] = bytes[11] = bytes[15] = 255;
        bytes[8] = bytes[9] = bytes[10] = 255;
        bytes[12] = bytes[13] = bytes[14] = 255;
        var report = ColorHistogramAnalyzer.AnalyzeRgbaBuffer(bytes, 4, 1);

        Assert.Equal(4, report.PixelCount);
        Assert.Equal(50, report.CrushedBlackPercent);
        Assert.Equal(50, report.BlownHighlightPercent);
        Assert.Equal(0.5, report.MeanLuma, 12);
        Assert.Equal(8, report.DynamicRange, 12);
        Assert.Equal(0, report.BlackPoint);
        Assert.Equal(255, report.WhitePoint);
        Assert.Equal(ExposureVerdicts.Clipped, report.ExposureVerdict);
        // Nothing can be recovered at either end, so the advice is to soften rather than push.
        Assert.True(report.RecommendedContrastDelta < 0);
    }

    [Fact]
    public void FullyTransparentPixelsAreSkipped()
    {
        var bytes = Solid(4, 128, 128, 128);
        bytes[3] = 0;
        bytes[7] = 0;
        var report = ColorHistogramAnalyzer.AnalyzeRgbaBuffer(bytes, 2, 2);

        Assert.Equal(2, report.PixelCount);
        Assert.Equal(2, report.RedBins[128]);
        Assert.Equal(128.0 / 255.0, report.MeanLuma, 12);
        Assert.Equal(0, report.CrushedBlackPercent);
        Assert.Equal(0, report.BlownHighlightPercent);
    }

    [Fact]
    public void PartialAlphaIsReadAsItsStraightColorInABuffer()
    {
        // A straight half-alpha white is still white; only a fully clear pixel is dropped.
        var bytes = new byte[] { 255, 255, 255, 128, 255, 255, 255, 255 };
        var report = ColorHistogramAnalyzer.AnalyzeRgbaBuffer(bytes, 2, 1);

        Assert.Equal(2, report.RedBins[255]);
        Assert.Equal(2, report.PixelCount);
        Assert.Equal(1, report.MeanLuma);
    }

    [Fact]
    public void SurfacePixelsAreUnpremultipliedBeforeTheyAreCounted()
    {
        // Half-alpha white is stored as (128,128,128,128); it must read back as 255, not 128.
        var buffer = new byte[] { 128, 128, 128, 128 };
        var asBuffer = ColorHistogramAnalyzer.AnalyzeRgbaBuffer(buffer, 1, 1);
        Assert.Equal(1, asBuffer.RedBins[128]);

        var surface = new Surface(1, 1);
        surface.Pixels[0] = surface.Pixels[1] = surface.Pixels[2] = 128;
        surface.Pixels[3] = 128;
        var report = ColorHistogramAnalyzer.AnalyzeSurface(surface);
        Assert.Equal(1, report.RedBins[255]);
        Assert.Equal(1, report.GreenBins[255]);
        Assert.Equal(1, report.BlueBins[255]);
        Assert.Equal(1, report.MeanLuma);
    }

    [Fact]
    public void AGrayRampMeasuresItsTailsAndFullSpan()
    {
        var report = ColorHistogramAnalyzer.AnalyzeRgbaBuffer(GrayRamp(256), 256, 1);

        Assert.Equal(256, report.PixelCount);
        // The 0.5% tail of one pixel per level excludes the two end samples.
        Assert.Equal(1, report.BlackPoint);
        Assert.Equal(254, report.WhitePoint);
        Assert.Equal(Math.Log2(255.0 / 2.0), report.DynamicRange, 12);
        Assert.Equal(ExposureVerdicts.Balanced, report.ExposureVerdict);
        Assert.Equal(0, report.RecommendedExposureDelta);
        Assert.Equal(0, report.RecommendedContrastDelta);
    }

    [Fact]
    public void AnEmptyBufferReturnsTheEmptyReportOfTheRequestedSize()
    {
        var report = ColorHistogramAnalyzer.AnalyzeRgbaBuffer(new byte[2 * 3 * 4], 2, 3);

        Assert.Equal(0, report.PixelCount);
        Assert.False(report.HasVisiblePixels);
        Assert.False(report.NeedsCorrection);
        Assert.Equal(2, report.Width);
        Assert.Equal(3, report.Height);
        Assert.Equal(ExposureVerdicts.Empty, report.ExposureVerdict);
        Assert.Equal(0, report.MeanLuma);
        Assert.All(report.LumaBins, count => Assert.Equal(0, count));
    }

    [Fact]
    public void BufferArgumentsAreRejectedRatherThanGuessed()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ColorHistogramAnalyzer.AnalyzeRgbaBuffer(new byte[4], 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ColorHistogramAnalyzer.AnalyzeRgbaBuffer(new byte[4], 1, 0));
        Assert.Throws<ArgumentException>(() =>
            ColorHistogramAnalyzer.AnalyzeRgbaBuffer(new byte[15], 2, 2));
        Assert.Throws<ArgumentNullException>(() => ColorHistogramAnalyzer.AnalyzeSurface(null!));
    }

    // --- The 16-bin overview a tool returns instead of 256 counts ---

    [Fact]
    public void CollapseFoldsARowIntoEqualBucketsWithoutLosingCounts()
    {
        var bins = new int[ColorHistogramReport.BinCount];
        for (int index = 0; index < bins.Length; index++) bins[index] = index;
        var overview = ColorHistogramReport.Collapse(bins);

        Assert.Equal(ColorHistogramReport.DefaultOverviewBinCount, overview.Length);
        Assert.Equal(bins.Sum(), overview.Sum());
        Assert.Equal(Enumerable.Range(0, 16).Sum(), overview[0]);
        Assert.Equal(Enumerable.Range(240, 16).Sum(), overview[^1]);
    }

    [Fact]
    public void CollapseValidatesItsArguments()
    {
        Assert.Throws<ArgumentNullException>(() => ColorHistogramReport.Collapse(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorHistogramReport.Collapse(new int[256], 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorHistogramReport.Collapse(new int[256], 257));
    }

    // --- Rendering one frame through the compositor ---

    [Fact]
    public void AnalyzeFrameRendersAtTheRequestedAnalysisWidth()
    {
        var doc = EditorDocument.Create(200, 100);

        var report = ColorHistogramAnalyzer.AnalyzeFrame(doc, 0, maxAnalysisWidth: 50);

        Assert.Equal(50, report.Width);
        Assert.Equal(25, report.Height);
        Assert.Equal(50 * 25, report.PixelCount);
        Assert.Equal(50 * 25, report.RedBins[255]);
        Assert.Equal(100, report.BlownHighlightPercent);
        Assert.Equal(ExposureVerdicts.Overexposed, report.ExposureVerdict);
    }

    [Fact]
    public void AnalyzeFrameEvaluatesTheRequestedFrameNotTheFirstStill()
    {
        var doc = EditorDocument.Create(32, 32);
        var background = doc.Snapshot.Manifest.Layers[0].Id;
        Assert.True(doc.SetAnimationSettings(24, 24, true));
        Assert.True(doc.SetAnimationKeys(background, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = 1 }));
        Assert.True(doc.SetAnimationKeys(background, 12, new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = 0 }));

        var first = ColorHistogramAnalyzer.AnalyzeFrame(doc, 0, maxAnalysisWidth: 16);
        var hidden = ColorHistogramAnalyzer.AnalyzeFrame(doc, 12, maxAnalysisWidth: 16);

        Assert.Equal(16 * 16, first.PixelCount);
        Assert.Equal(0, hidden.PixelCount);
        Assert.Equal(ExposureVerdicts.Empty, hidden.ExposureVerdict);
    }

    [Fact]
    public void AnalyzeFrameRefusesAFrameOutsideTheTimeline()
    {
        var doc = EditorDocument.Create(16, 16);
        Assert.True(doc.SetAnimationSettings(12, 24, false));

        Assert.Throws<ArgumentOutOfRangeException>(() => ColorHistogramAnalyzer.AnalyzeFrame(doc, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorHistogramAnalyzer.AnalyzeFrame(doc, 12));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ColorHistogramAnalyzer.AnalyzeFrame(doc, 0, ColorHistogramAnalyzer.MinimumAnalysisWidth - 1));
    }

    [Fact]
    public void AnalyzeSnapshotMatchesAnalyzeFrame()
    {
        var doc = EditorDocument.Create(40, 30);

        var fromDocument = ColorHistogramAnalyzer.AnalyzeFrame(doc, 0, 20);
        var fromSnapshot = ColorHistogramAnalyzer.AnalyzeSnapshot(doc.Snapshot, 0, 20);

        Assert.Equal(fromSnapshot.Width, fromDocument.Width);
        Assert.Equal(fromSnapshot.MeanLuma, fromDocument.MeanLuma);
        Assert.Equal(fromSnapshot.LumaBins, fromDocument.LumaBins);
    }

    // --- Automatic fix ---

    [Fact]
    public void ApplyAutoExposureFixPublishesANativeExposureLayerAsOneUndo()
    {
        var doc = EditorDocument.Create(64, 64);
        var background = doc.Snapshot.Manifest.Layers[0].Id;
        Assert.True(doc.FillPixels(background, 32, 32, 32));
        int layersBefore = doc.LayerCount;
        var expected = ColorHistogramAnalyzer.AnalyzeFrame(doc, 0);

        Assert.True(expected.NeedsCorrection);
        Assert.True(ColorHistogramAnalyzer.ApplyAutoExposureFix(doc, 0));

        Assert.Equal(layersBefore + 1, doc.LayerCount);
        var fix = doc.Snapshot.Manifest.Layers[^1];
        Assert.Equal(ColorHistogramAnalyzer.ExposureLayerName, fix.Name);
        Assert.Equal(AdjustmentKind.Exposure, fix.Adjustment!.Kind);
        Assert.Equal(expected.RecommendedExposureDelta, fix.Adjustment.ExposureSettings!.Exposure, 12);
        Assert.Null(fix.ImageFile);
        Assert.Equal(fix.Id, doc.Snapshot.Manifest.ActiveLayerId);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        Assert.True(doc.Undo());
        Assert.Equal(layersBefore, doc.LayerCount);
        Assert.DoesNotContain(doc.Snapshot.Manifest.Layers, layer => layer.Adjustment is not null);
    }

    [Fact]
    public void ApplyAutoExposureFixAddsContrastUnderOneUndo()
    {
        var doc = EditorDocument.Create(64, 64);
        doc.ImportImage(Gradient(64, 64, 16, 79), "Dark Gradient");
        int layersBefore = doc.LayerCount;
        var expected = ColorHistogramAnalyzer.AnalyzeFrame(doc, 0);
        Assert.True(expected.RecommendedContrastDelta > 0);

        Assert.True(ColorHistogramAnalyzer.ApplyAutoExposureFix(doc, 0));

        Assert.Equal(layersBefore + 2, doc.LayerCount);
        var exposure = doc.Snapshot.Manifest.Layers[^2];
        var contrast = doc.Snapshot.Manifest.Layers[^1];
        Assert.Equal(AdjustmentKind.Exposure, exposure.Adjustment!.Kind);
        Assert.Equal(AdjustmentKind.Levels, contrast.Adjustment!.Kind);
        Assert.Equal(ColorHistogramAnalyzer.ContrastLayerName, contrast.Name);
        // Exposure sits under the contrast layer so light is gained before the tone is shaped.
        Assert.True(doc.Snapshot.Manifest.Layers.IndexOf(exposure) < doc.Snapshot.Manifest.Layers.IndexOf(contrast));
        var range = contrast.Adjustment.Levels.Ranges[0];
        // The Levels tails are measured through the exposure first, so the grade keeps detail.
        Assert.True(range.Black < range.White);
        Assert.True(range.White - range.Black > expected.WhitePoint - expected.BlackPoint);
        Assert.True(range.White < 255);
        Assert.Equal(1, range.Gamma);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        Assert.True(doc.Undo());
        Assert.Equal(layersBefore, doc.LayerCount);
        Assert.DoesNotContain(doc.Snapshot.Manifest.Layers, layer => layer.Adjustment is not null);
    }

    [Fact]
    public void ApplyAutoExposureFixUpdatesAnExposureTargetInPlace()
    {
        var doc = EditorDocument.Create(64, 64);
        var background = doc.Snapshot.Manifest.Layers[0].Id;
        Assert.True(doc.FillPixels(background, 32, 32, 32));
        var target = doc.AddAdjustment(AdjustmentKind.Exposure);
        int layersBefore = doc.LayerCount;
        var expected = ColorHistogramAnalyzer.AnalyzeFrame(doc, 0);

        Assert.True(ColorHistogramAnalyzer.ApplyAutoExposureFix(doc, 0, target.Id));

        Assert.Equal(layersBefore, doc.LayerCount);
        var updated = Assert.Single(doc.Snapshot.Manifest.Layers, layer => layer.Id == target.Id);
        Assert.Equal(AdjustmentKind.Exposure, updated.Adjustment!.Kind);
        Assert.Equal(expected.RecommendedExposureDelta, updated.Adjustment.ExposureSettings!.Exposure, 12);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        Assert.True(doc.Undo());
        var restored = Assert.Single(doc.Snapshot.Manifest.Layers, layer => layer.Id == target.Id);
        Assert.Equal(0, restored.Adjustment!.ExposureSettings?.Exposure ?? 0, 12);
    }

    [Fact]
    public void ApplyAutoExposureFixPutsExposureUnderALevelsTarget()
    {
        var doc = EditorDocument.Create(64, 64);
        doc.ImportImage(Gradient(64, 64, 16, 79), "Dark Gradient");
        var target = doc.AddAdjustment(AdjustmentKind.Levels);
        int layersBefore = doc.LayerCount;
        var expected = ColorHistogramAnalyzer.AnalyzeFrame(doc, 0);
        Assert.True(expected.RecommendedExposureDelta > 0);
        Assert.True(expected.RecommendedContrastDelta > 0);

        Assert.True(ColorHistogramAnalyzer.ApplyAutoExposureFix(doc, 0, target.Id));

        Assert.Equal(layersBefore + 1, doc.LayerCount);
        var exposure = Assert.Single(doc.Snapshot.Manifest.Layers,
            layer => layer.Adjustment?.Kind == AdjustmentKind.Exposure);
        var modified = Assert.Single(doc.Snapshot.Manifest.Layers, layer => layer.Id == target.Id);
        Assert.Equal(AdjustmentKind.Exposure, exposure.Adjustment!.Kind);
        Assert.True(doc.Snapshot.Manifest.Layers.IndexOf(exposure) < doc.Snapshot.Manifest.Layers.IndexOf(modified));
        // The contrast lands on the target itself, not on a second Levels layer.
        Assert.True(modified.Adjustment!.Levels.Ranges[0].White > expected.WhitePoint);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        Assert.True(doc.Undo());
        Assert.Equal(layersBefore, doc.LayerCount);
    }

    [Fact]
    public void ApplyAutoExposureFixAnchorsTheCorrectionAboveARasterTarget()
    {
        var doc = EditorDocument.Create(64, 64);
        var background = doc.Snapshot.Manifest.Layers[0].Id;
        Assert.True(doc.FillPixels(background, 32, 32, 32));
        var expected = ColorHistogramAnalyzer.AnalyzeFrame(doc, 0);

        Assert.True(ColorHistogramAnalyzer.ApplyAutoExposureFix(doc, 0, background));

        Assert.Equal(2, doc.LayerCount);
        var fix = doc.Snapshot.Manifest.Layers[^1];
        Assert.Equal(background, doc.Snapshot.Manifest.Layers[0].Id);
        Assert.Equal(1, doc.Snapshot.Manifest.Layers.IndexOf(fix));
        Assert.Equal(AdjustmentKind.Exposure, fix.Adjustment!.Kind);
        Assert.Equal(expected.RecommendedExposureDelta, fix.Adjustment.ExposureSettings!.Exposure, 12);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        Assert.True(doc.Undo());
        Assert.Equal(1, doc.LayerCount);
    }

    [Fact]
    public void ApplyAutoExposureFixChangesNothingWhenTheFrameIsBalanced()
    {
        var doc = EditorDocument.Create(64, 64);
        doc.ImportImage(Gradient(64, 64, 0, 255), "Full Range");
        int layersBefore = doc.LayerCount;

        Assert.False(ColorHistogramAnalyzer.ApplyAutoExposureFix(doc, 0));

        Assert.Equal(layersBefore, doc.LayerCount);
        Assert.DoesNotContain(doc.Snapshot.Manifest.Layers, layer => layer.Adjustment is not null);
    }

    [Fact]
    public void ApplyAutoExposureFixRefusesAnUnknownTargetWithoutWriting()
    {
        var doc = EditorDocument.Create(16, 16);
        var background = doc.Snapshot.Manifest.Layers[0].Id;
        Assert.True(doc.FillPixels(background, 20, 20, 20));
        int layersBefore = doc.LayerCount;

        Assert.Throws<ArgumentException>(() =>
            ColorHistogramAnalyzer.ApplyAutoExposureFix(doc, 0, Guid.NewGuid()));

        Assert.Equal(layersBefore, doc.LayerCount);
    }
}
