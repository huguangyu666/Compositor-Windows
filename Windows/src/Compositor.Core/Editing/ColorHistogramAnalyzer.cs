namespace Compositor.Core;

/// <summary>
/// The stable exposure verdicts a <see cref="ColorHistogramReport"/> can carry. They are short,
/// lowercase tokens so a panel, an MCP client or a test can switch on them without parsing prose.
/// </summary>
public static class ExposureVerdicts
{
    /// <summary>No pixel was visible, so there is nothing to judge.</summary>
    public const string Empty = "empty";

    /// <summary>The frame sits low: its mean luma is dark or most of its shadows are crushed.</summary>
    public const string Underexposed = "underexposed";

    /// <summary>The frame sits high: its mean luma is bright or most of its highlights are blown.</summary>
    public const string Overexposed = "overexposed";

    /// <summary>Both ends of the tonal range lose detail at once; exposure alone cannot restore them.</summary>
    public const string Clipped = "clipped";

    /// <summary>The frame's average tone and clipping both fall inside the healthy band.</summary>
    public const string Balanced = "balanced";
}

/// <summary>
/// What <see cref="ColorHistogramAnalyzer"/> measured on one rendered frame: the four 256-bin
/// histograms a scope draws, the quality numbers an exposure panel shows beside them, and the
/// correction the analyzer recommends.
/// <para>
/// Every percentage is a share of the visible pixels, 0–100, where a pixel counts once whatever its
/// alpha; the fully transparent pixels a render leaves around a layer are not part of the picture.
/// <see cref="MeanLuma"/> and <see cref="MeanSaturation"/> are normalized to 0–1,
/// <see cref="DynamicRange"/> is in stops, and <see cref="RecommendedExposureDelta"/> is in stops
/// (the unit <see cref="ExposureSettings.Exposure"/> takes) while
/// <see cref="RecommendedContrastDelta"/> is a signed fraction of the tonal span that
/// <see cref="ColorHistogramAnalyzer.ApplyAutoExposureFix"/> turns into Levels black and white
/// points.
/// </para>
/// </summary>
public sealed record ColorHistogramReport
{
    /// <summary>Levels per channel: the 256 values an 8-bit sRGB image can hold.</summary>
    public const int BinCount = 256;

    /// <summary>How many buckets <see cref="Collapse"/> folds a 256-bin row into by default.</summary>
    public const int DefaultOverviewBinCount = 16;

    /// <summary>Luma at or below this value counts as crushed black (the first of 256 levels).</summary>
    public const int CrushedBlackLuma = 2;

    /// <summary>Luma at or above this value counts as a blown highlight (the last of 256 levels).</summary>
    public const int BlownHighlightLuma = 253;

    /// <summary>The average tone the exposure recommendation aims at, normalized 0–1.</summary>
    public const double TargetMeanLuma = 0.46;

    /// <summary>Red channel counts, indexed by the straight 8-bit red value.</summary>
    public required int[] RedBins { get; init; }

    /// <summary>Green channel counts, indexed by the straight 8-bit green value.</summary>
    public required int[] GreenBins { get; init; }

    /// <summary>Blue channel counts, indexed by the straight 8-bit blue value.</summary>
    public required int[] BlueBins { get; init; }

    /// <summary>Rec. 709 luma counts, indexed by the rounded 8-bit luma value.</summary>
    public required int[] LumaBins { get; init; }

    /// <summary>How many visible pixels the report was built from; fully transparent pixels are excluded.</summary>
    public int PixelCount { get; init; }

    /// <summary>Width of the analyzed buffer, in pixels. A frame analysis reports the downsampled width.</summary>
    public int Width { get; init; }

    /// <summary>Height of the analyzed buffer, in pixels. A frame analysis reports the downsampled height.</summary>
    public int Height { get; init; }

    /// <summary>Mean Rec. 709 luma of the visible pixels, normalized 0–1.</summary>
    public double MeanLuma { get; init; }

    /// <summary>Share of visible pixels whose luma is at or below <see cref="CrushedBlackLuma"/>, 0–100.</summary>
    public double CrushedBlackPercent { get; init; }

    /// <summary>Share of visible pixels whose luma is at or above <see cref="BlownHighlightLuma"/>, 0–100.</summary>
    public double BlownHighlightPercent { get; init; }

    /// <summary>
    /// The tonal span between the 0.5% luma tails, in stops: <c>log2((high + 1) / (low + 1))</c>.
    /// A single tone has no range and reports zero; a frame with both pure black and pure white
    /// reaches the eight stops an 8-bit signal can hold.
    /// </summary>
    public double DynamicRange { get; init; }

    /// <summary>Mean HSV saturation of the visible pixels, 0–1. Neutral pixels contribute zero.</summary>
    public double MeanSaturation { get; init; }

    /// <summary>One of the <see cref="ExposureVerdicts"/> tokens describing the frame's exposure.</summary>
    public required string ExposureVerdict { get; init; }

    /// <summary>
    /// Suggested exposure correction in stops, positive to brighten. It is the gain that moves the
    /// measured mean toward <see cref="TargetMeanLuma"/> in linear light, limited to ±4 stops,
    /// rounded to a third of a stop, and held at or below zero when highlights are already blown.
    /// Zero means the frame is already inside the dead zone.
    /// </summary>
    public double RecommendedExposureDelta { get; init; }

    /// <summary>
    /// Suggested contrast correction as a signed fraction of the tonal span, positive to expand
    /// contrast and negative to soften it. Zero means the measured span already fills the range or
    /// the frame is flat and has no detail to stretch.
    /// </summary>
    public double RecommendedContrastDelta { get; init; }

    /// <summary>The 0.5% shadow tail of the luma histogram, 0–255; the Levels black point starts here.</summary>
    public int BlackPoint { get; init; }

    /// <summary>The 0.5% highlight tail of the luma histogram, 0–255; the Levels white point starts here.</summary>
    public int WhitePoint { get; init; }

    /// <summary>True when any visible pixel was measured.</summary>
    public bool HasVisiblePixels => PixelCount > 0;

    /// <summary>True when the analyzer recommends an exposure or contrast change.</summary>
    public bool NeedsCorrection => RecommendedExposureDelta != 0 || RecommendedContrastDelta != 0;

    /// <summary>The report of a frame with no visible pixels: zeroed histograms and the empty verdict.</summary>
    public static ColorHistogramReport Empty { get; } = new()
    {
        RedBins = new int[BinCount],
        GreenBins = new int[BinCount],
        BlueBins = new int[BinCount],
        LumaBins = new int[BinCount],
        ExposureVerdict = ExposureVerdicts.Empty,
    };

    /// <summary>
    /// Folds a 256-bin row into <paramref name="groups"/> buckets so a tool can describe the shape
    /// of a histogram in a few numbers instead of 256. Each source bin lands in the bucket its
    /// position maps to, and when the row does not divide evenly the extra bins spread across the
    /// buckets instead of all landing in the last one.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="bins"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="groups"/> is not 1–256.</exception>
    public static int[] Collapse(int[] bins, int groups = DefaultOverviewBinCount)
    {
        ArgumentNullException.ThrowIfNull(bins);
        if (groups is < 1 or > BinCount)
            throw new ArgumentOutOfRangeException(nameof(groups), groups, "The overview needs 1 to 256 groups.");
        var overview = new int[groups];
        for (int index = 0; index < bins.Length; index++)
        {
            int bucket = (int)((long)index * groups / bins.Length);
            overview[Math.Clamp(bucket, 0, groups - 1)] += bins[index];
        }
        return overview;
    }
}

/// <summary>
/// A professional exposure and color analyzer for one rendered frame: it counts RGB and Rec. 709
/// luma histograms straight out of an RGBA buffer, reports crushed blacks, blown highlights,
/// dynamic range and saturation, turns those measurements into an exposure verdict plus the native
/// exposure and Levels corrections that would fix it, and can publish those corrections as one
/// undoable step.
/// <para>
/// <see cref="AnalyzeRgbaBuffer"/> is pure memory work: it takes straight RGBA bytes (the layout
/// encoders and decoders hand around), skips fully transparent pixels, and never allocates a copy
/// of the image. <see cref="AnalyzeFrame"/> renders the requested frame through the compositor at a
/// bounded width — the same render path the editor and exporter use — so an animated project is
/// judged on the frame a person is actually looking at, not on its first still.
/// </para>
/// <para>
/// The recommendations are deliberately conservative. Exposure is dead-zoned and rounded to a third
/// of a stop, highlights that are already blown can only ask for less light, and contrast only
/// expands a tonal span that has room to expand: a flat plate is left alone because stretching a
/// single tone produces no detail, and a frame clipped at both ends is softened rather than pushed
/// harder. <see cref="ApplyAutoExposureFix"/> applies that advice with native adjustment layers —
/// never destructively — as one history step.
/// </para>
/// </summary>
public static class ColorHistogramAnalyzer
{
    /// <summary>The width <see cref="AnalyzeFrame"/> renders at unless the caller asks for another.</summary>
    public const int DefaultAnalysisWidth = 320;

    /// <summary>The smallest analysis width accepted; below this a histogram is sampling noise.</summary>
    public const int MinimumAnalysisWidth = 16;

    /// <summary>The largest analysis width accepted, matching the compositor's fast preview range.</summary>
    public const int MaximumAnalysisWidth = 2048;

    /// <summary>The history step name <see cref="ApplyAutoExposureFix"/> publishes.</summary>
    public const string OperationName = "ColorHistogramAutoFix";

    /// <summary>The name of the Exposure adjustment layer an automatic fix creates.</summary>
    public const string ExposureLayerName = "Auto Exposure";

    /// <summary>The name of the Levels adjustment layer an automatic fix creates.</summary>
    public const string ContrastLayerName = "Auto Contrast";

    // Half a percent of the picture at each tail: the same cut Auto Levels uses, so a handful of
    // hot pixels does not define the frame's range.
    private const double TailShare = 0.005;

    // A correction smaller than a third of a stop is noise; publishing a layer for it would be
    // busywork and a mid-gray frame would darken itself for no visible reason.
    private const double ExposureDeadZone = 1.0 / 3;
    // Below six percent of the span the contrast change is not visible; leave the frame alone.
    private const double ContrastDeadZone = 0.06;

    // The span a healthy picture fills between its tails. Contrast only expands toward it.
    private const double TargetTonalSpan = 0.90;

    /// <summary>
    /// Analyzes a tightly packed, straight (not premultiplied) RGBA8 buffer. Each visible pixel
    /// counts once regardless of its alpha, and its channels are read as the straight sRGB bytes
    /// they are. Fully transparent pixels are skipped, because a render's empty corners are not
    /// part of the picture and would otherwise drag every average toward black.
    /// </summary>
    /// <param name="rgbaBytes">Row-major RGBA bytes, at least <c>width * height * 4</c> long.</param>
    /// <param name="width">Buffer width in pixels; must be positive.</param>
    /// <param name="height">Buffer height in pixels; must be positive.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is not positive.</exception>
    /// <exception cref="ArgumentException">The buffer holds fewer bytes than the dimensions need.</exception>
    public static ColorHistogramReport AnalyzeRgbaBuffer(ReadOnlySpan<byte> rgbaBytes, int width, int height)
    {
        if (width is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(width), width, "Width must be a positive supported surface side.");
        if (height is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(height), height, "Height must be a positive supported surface side.");
        long required = (long)width * height * 4;
        if (rgbaBytes.Length < required)
            throw new ArgumentException($"The buffer holds {rgbaBytes.Length} bytes but {width}x{height} needs {required}.",
                nameof(rgbaBytes));
        return Analyze(rgbaBytes, width, height, width * 4, premultiplied: false);
    }

    /// <summary>
    /// Analyzes a compositor surface. The surface stores premultiplied alpha, so every visible pixel
    /// is un-premultiplied back to its straight color before it is counted; a partly transparent
    /// pixel contributes its own color, not the darker premultiplied one. Row padding is honored.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="surface"/> is null.</exception>
    public static ColorHistogramReport AnalyzeSurface(Surface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        return Analyze(surface.Pixels, surface.Width, surface.Height, surface.Stride, premultiplied: true);
    }

    /// <summary>
    /// Renders <paramref name="frame"/> of <paramref name="document"/> through the compositor and
    /// analyzes the result at no more than <paramref name="maxAnalysisWidth"/> pixels wide. The
    /// compositor renders at the reduced scale directly, so a 4K project does not allocate a 4K
    /// frame just to count 320 pixels of histogram. A document without a timeline renders as a still.
    /// </summary>
    /// <param name="document">The live document to render; only its snapshot is read and nothing changes.</param>
    /// <param name="frame">Zero-based frame to render.</param>
    /// <param name="maxAnalysisWidth">Largest analyzed width, 16–2048; default <see cref="DefaultAnalysisWidth"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="frame"/> is negative or past the timeline, or <paramref name="maxAnalysisWidth"/>
    /// is outside the accepted range.
    /// </exception>
    public static ColorHistogramReport AnalyzeFrame(EditorDocument document, int frame,
        int maxAnalysisWidth = DefaultAnalysisWidth)
    {
        ArgumentNullException.ThrowIfNull(document);
        return AnalyzeSnapshot(document.Snapshot, frame, maxAnalysisWidth);
    }

    /// <summary>
    /// The saved-package counterpart of <see cref="AnalyzeFrame"/>: analyzes one frame of a
    /// <see cref="ProjectSnapshot"/> without needing a live editor, which is what local MCP tools
    /// load from disk. The projection, evaluation and render path are identical.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="frame"/> is negative or past the timeline, or <paramref name="maxAnalysisWidth"/>
    /// is outside the accepted range.
    /// </exception>
    public static ColorHistogramReport AnalyzeSnapshot(ProjectSnapshot snapshot, int frame,
        int maxAnalysisWidth = DefaultAnalysisWidth)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (frame < 0) throw new ArgumentOutOfRangeException(nameof(frame), frame, "The frame must not be negative.");
        if (maxAnalysisWidth is < MinimumAnalysisWidth or > MaximumAnalysisWidth)
            throw new ArgumentOutOfRangeException(nameof(maxAnalysisWidth), maxAnalysisWidth,
                $"The analysis width must be from {MinimumAnalysisWidth} to {MaximumAnalysisWidth}.");
        var manifest = snapshot.Manifest;
        if (manifest.Timeline is { } timeline && frame >= timeline.DurationFrames)
            throw new ArgumentOutOfRangeException(nameof(frame), frame,
                $"The frame must be from 0 to {timeline.DurationFrames - 1}.");
        var evaluated = AnimationEvaluator.Evaluate(snapshot, frame);
        double scale = Math.Min(1.0, maxAnalysisWidth / (double)Math.Max(manifest.Width, manifest.Height));
        var rendered = new CanvasCompositor(evaluated, scale, cacheLayers: false).Render();
        return AnalyzeSurface(rendered);
    }

    /// <summary>
    /// Applies the report's recommendations to <paramref name="document"/> as native, editable
    /// adjustment layers in one undoable history step — or to the target layer when it already
    /// carries the matching adjustment.
    /// <para>
    /// With no target, the Exposure and Levels layers the recommendation needs are appended above
    /// every existing layer, so the grade covers the whole frame. With <paramref name="targetLayerId"/>,
    /// the new layers land beside that layer, above it, so a shot-local correction stays inside its
    /// shot; when the target is itself an Exposure adjustment its exposure is updated in place
    /// instead of stacking a second one, and the Levels layer still follows it. Exposure always sits
    /// under contrast in the stack, because light should be gained before the tonal response is
    /// shaped, and the Levels tails are measured through the exposure so the lift cannot clip the
    /// newly brighter highlights.
    /// </para>
    /// <para>
    /// Nothing is written when the analysis is balanced or when both recommendations are inside
    /// their dead zones: the method returns false and the document, its history and its pixels are
    /// untouched. A missing target is refused with an <see cref="ArgumentException"/> rather than
    /// silently retargeted. The committed manifest always passes
    /// <see cref="ProjectValidator.Validate"/> with zero errors.
    /// </para>
    /// </summary>
    /// <param name="document">The document to grade; the edit is published to it.</param>
    /// <param name="frame">Frame to analyze; the same frame the correction is authored for.</param>
    /// <param name="targetLayerId">Optional existing layer to anchor the correction to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="targetLayerId"/> names no layer in the document.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frame"/> is outside the timeline.</exception>
    public static bool ApplyAutoExposureFix(EditorDocument document, int frame, Guid? targetLayerId = null) =>
        ApplyAutoExposureFix(document, frame, DefaultAnalysisWidth, targetLayerId);

    /// <summary>
    /// The same automatic fix with an explicit analysis width, for a tool that already renders the
    /// same frame at a size of its own choosing. The correction is authored from that render, so the
    /// report a caller shows and the grade it publishes describe exactly the same pixels.
    /// </summary>
    /// <param name="document">The document to grade; the edit is published to it.</param>
    /// <param name="frame">Frame to analyze and correct.</param>
    /// <param name="maxAnalysisWidth">Largest analyzed width, 16–2048.</param>
    /// <param name="targetLayerId">Optional existing layer to anchor the correction to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="targetLayerId"/> names no layer in the document.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="frame"/> is outside the timeline, or <paramref name="maxAnalysisWidth"/> is
    /// outside the accepted range.
    /// </exception>
    public static bool ApplyAutoExposureFix(EditorDocument document, int frame, int maxAnalysisWidth,
        Guid? targetLayerId = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (targetLayerId is { } requested && !document.Snapshot.Manifest.Layers.Any(layer => layer.Id == requested))
            throw new ArgumentException($"No layer '{requested}' exists in this document.", nameof(targetLayerId));
        var report = AnalyzeFrame(document, frame, maxAnalysisWidth);
        if (!report.NeedsCorrection) return false;
        var edit = document.PrepareAutomation(draft => ApplyCorrection(draft, report, targetLayerId), OperationName);
        // A clamped in-place target can land on the value it already had; report no change then.
        return edit.HasChanges && edit.Commit();
    }

    // --- The measurement pass ---

    private static ColorHistogramReport Analyze(ReadOnlySpan<byte> bytes, int width, int height, int stride,
        bool premultiplied)
    {
        var red = new int[ColorHistogramReport.BinCount];
        var green = new int[ColorHistogramReport.BinCount];
        var blue = new int[ColorHistogramReport.BinCount];
        var luma = new int[ColorHistogramReport.BinCount];
        long lumaTotal = 0;
        double saturationTotal = 0;
        int pixels = 0, crushed = 0, blown = 0;
        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width; x++)
            {
                int at = row + x * 4;
                int alpha = bytes[at + 3];
                if (alpha == 0) continue;
                int r = bytes[at], g = bytes[at + 1], b = bytes[at + 2];
                if (premultiplied && alpha < 255)
                {
                    // Un-premultiply with the compositor's own rounding, as LevelsHistogram does.
                    r = Math.Min(255, (int)Math.Round(r * 255.0 / alpha, MidpointRounding.AwayFromZero));
                    g = Math.Min(255, (int)Math.Round(g * 255.0 / alpha, MidpointRounding.AwayFromZero));
                    b = Math.Min(255, (int)Math.Round(b * 255.0 / alpha, MidpointRounding.AwayFromZero));
                }
                red[r]++;
                green[g]++;
                blue[b]++;
                int value = (int)Math.Round(0.2126 * r + 0.7152 * g + 0.0722 * b, MidpointRounding.AwayFromZero);
                if (value is < 0 or > 255) value = Math.Clamp(value, 0, 255);
                luma[value]++;
                lumaTotal += value;
                if (value <= ColorHistogramReport.CrushedBlackLuma) crushed++;
                if (value >= ColorHistogramReport.BlownHighlightLuma) blown++;
                int maximum = Math.Max(r, Math.Max(g, b));
                if (maximum > 0) saturationTotal += (maximum - Math.Min(r, Math.Min(g, b))) / (double)maximum;
                pixels++;
            }
        }
        if (pixels == 0)
        {
            // Fresh rows, not the shared Empty instance: a caller is free to inspect or copy them.
            return new ColorHistogramReport
            {
                RedBins = new int[ColorHistogramReport.BinCount],
                GreenBins = new int[ColorHistogramReport.BinCount],
                BlueBins = new int[ColorHistogramReport.BinCount],
                LumaBins = new int[ColorHistogramReport.BinCount],
                Width = width,
                Height = height,
                ExposureVerdict = ExposureVerdicts.Empty,
            };
        }

        double meanLuma = lumaTotal / (pixels * 255.0);
        double crushedPercent = crushed * 100.0 / pixels;
        double blownPercent = blown * 100.0 / pixels;
        double meanSaturation = saturationTotal / pixels;
        var (blackPoint, whitePoint) = TailAnchors(luma, pixels);
        double dynamicRange = whitePoint > blackPoint
            ? Math.Log2((whitePoint + 1.0) / (blackPoint + 1.0))
            : 0;
        string verdict = Verdict(meanLuma, crushedPercent, blownPercent);
        return new ColorHistogramReport
        {
            RedBins = red,
            GreenBins = green,
            BlueBins = blue,
            LumaBins = luma,
            PixelCount = pixels,
            Width = width,
            Height = height,
            MeanLuma = meanLuma,
            CrushedBlackPercent = crushedPercent,
            BlownHighlightPercent = blownPercent,
            DynamicRange = dynamicRange,
            MeanSaturation = meanSaturation,
            ExposureVerdict = verdict,
            RecommendedExposureDelta = ExposureRecommendation(meanLuma, blownPercent),
            RecommendedContrastDelta = ContrastRecommendation(blackPoint, whitePoint, crushedPercent, blownPercent),
            BlackPoint = blackPoint,
            WhitePoint = whitePoint,
        };
    }

    /// <summary>The luma values inside the 0.5% tails: the reliable black and white points.</summary>
    private static (int Black, int White) TailAnchors(int[] lumaBins, int pixelCount)
    {
        int tail = Math.Max(1, (int)Math.Ceiling(pixelCount * TailShare));
        int low = 0, high = 255, seen = 0;
        for (int value = 0; value < lumaBins.Length; value++)
        {
            seen += lumaBins[value];
            if (seen < tail) continue;
            low = value;
            break;
        }
        seen = 0;
        for (int value = lumaBins.Length - 1; value >= 0; value--)
        {
            seen += lumaBins[value];
            if (seen < tail) continue;
            high = value;
            break;
        }
        return (low, Math.Max(low, high));
    }

    private static string Verdict(double meanLuma, double crushedPercent, double blownPercent)
    {
        if (crushedPercent >= 10 && blownPercent >= 10) return ExposureVerdicts.Clipped;
        if (meanLuma < 0.33 || crushedPercent >= 20) return ExposureVerdicts.Underexposed;
        if (meanLuma > 0.67 || blownPercent >= 20) return ExposureVerdicts.Overexposed;
        return ExposureVerdicts.Balanced;
    }

    private static double ExposureRecommendation(double meanLuma, double blownPercent)
    {
        // Clipped highlights cannot be recovered by adding light; never recommend more of it.
        // Exposure is a gain in linear light, not in encoded sRGB, so both the measured mean and
        // the target are converted before their ratio becomes stops.
        double meanLinear = SrgbToLinear(meanLuma);
        double delta = Math.Log2(SrgbToLinear(ColorHistogramReport.TargetMeanLuma) / Math.Max(meanLinear, 1e-7));
        if (blownPercent >= 15) delta = Math.Min(delta, 0);
        if (blownPercent >= 40) delta = Math.Min(delta, -1.0 / 3.0);
        if (Math.Abs(delta) < ExposureDeadZone) return 0;
        delta = Math.Clamp(delta, -4, 4);
        // A third of a stop is the daylight-camera unit an editor thinks in.
        return Math.Round(delta * 3, MidpointRounding.AwayFromZero) / 3;
    }

    /// <summary>The sRGB transfer function every compositor table uses: encoded 0–1 to linear.</summary>
    private static double SrgbToLinear(double encoded) =>
        encoded <= 0.04045 ? encoded / 12.92 : Math.Pow((encoded + 0.055) / 1.055, 2.4);

    private static double ContrastRecommendation(int blackPoint, int whitePoint, double crushedPercent, double blownPercent)
    {
        // A flat plate has no detail to stretch, and stretching one tone only moves it.
        if (whitePoint - blackPoint < 2) return 0;
        double span = (whitePoint - blackPoint) / 255.0;
        double delta = Math.Max(0, TargetTonalSpan - span);
        // Detail lost at both ends cannot be restored, so ask for a gentler response instead.
        double sharedClipping = Math.Min(crushedPercent, blownPercent) / 100.0;
        if (sharedClipping > ContrastDeadZone) delta = -0.5 * sharedClipping;
        if (Math.Abs(delta) < ContrastDeadZone) return 0;
        return Math.Round(Math.Clamp(delta, -0.4, 0.4), 2, MidpointRounding.AwayFromZero);
    }

    // --- Turning a recommendation into native adjustments ---

    /// <summary>
    /// Moves the measured luma tails through the Exposure lookup the compositor will apply, so the
    /// Levels layer that sits above the exposure describes the picture it actually receives. Without
    /// this, a lift plus pre-lift tails would clip the newly brighter highlights.
    /// </summary>
    private static (int Black, int White) ExposureAdjustedAnchors(ColorHistogramReport report, double exposureDelta)
    {
        if (exposureDelta == 0) return (report.BlackPoint, report.WhitePoint);
        var table = AdjustmentEngine.ExposureTable(new ExposureSettings { Exposure = exposureDelta });
        int Map(int value) => Math.Clamp(
            (int)Math.Round(table[Math.Clamp(value, 0, 255)] * 255.0, MidpointRounding.AwayFromZero), 0, 255);
        int black = Map(report.BlackPoint), white = Map(report.WhitePoint);
        return (black, Math.Max(black, white));
    }

    /// <summary>The Levels black and white points that realize a contrast recommendation.</summary>
    private static (int Black, int White) ContrastPoints(double delta, int blackPoint, int whitePoint)
    {
        double black = blackPoint, white = whitePoint;
        if (delta > 0)
        {
            black -= delta * 0.5 * blackPoint;
            white += delta * 0.5 * (255 - whitePoint);
        }
        else if (delta < 0)
        {
            double amount = -delta;
            black += amount * 0.5 * (255 - blackPoint);
            white -= amount * 0.5 * whitePoint;
        }
        if (white < black + 2)
        {
            double middle = (black + white) / 2;
            black = middle - 1;
            white = middle + 1;
        }
        return ((int)Math.Clamp(Math.Round(black), 0, 254), (int)Math.Clamp(Math.Round(white), 1, 255));
    }

    private static void ApplyCorrection(EditorDocument draft, ColorHistogramReport report, Guid? targetLayerId)
    {
        bool exposureNeeded = report.RecommendedExposureDelta != 0;
        var (anchorBlack, anchorWhite) = ExposureAdjustedAnchors(report, report.RecommendedExposureDelta);
        double contrastDelta = report.RecommendedContrastDelta;
        // The lift may already have filled the range; stacking a stretch on top would only clip.
        if (contrastDelta > 0 && (anchorWhite - anchorBlack) / 255.0 >= TargetTonalSpan) contrastDelta = 0;
        bool contrastNeeded = contrastDelta != 0;
        var (contrastBlack, contrastWhite) = contrastNeeded ? ContrastPoints(contrastDelta, anchorBlack, anchorWhite) : (0, 0);
        var target = targetLayerId is { } id
            ? draft.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == id)
            : null;
        bool targetExposure = target?.Adjustment?.Kind == AdjustmentKind.Exposure;
        bool targetLevels = target?.Adjustment?.Kind == AdjustmentKind.Levels;
        bool exposureInPlace = exposureNeeded && targetExposure;
        bool contrastInPlace = contrastNeeded && targetLevels;

        if (exposureInPlace)
        {
            var settings = target!.Adjustment!.ExposureSettings ?? new ExposureSettings();
            settings.Exposure = Math.Clamp(settings.Exposure + report.RecommendedExposureDelta,
                ExposureSettings.ExposureMin, ExposureSettings.ExposureMax);
            target.Adjustment.ExposureSettings = settings;
            target.Adjustment.MarkModified();
        }
        if (contrastInPlace)
        {
            var levels = target!.Adjustment!.Levels;
            while (levels.Ranges.Count < 4) levels.Ranges.Add(new LevelRange());
            var current = levels.Ranges[0];
            levels.Ranges[0] = new LevelRange
            {
                Black = contrastBlack,
                White = contrastWhite,
                Gamma = current.Gamma,
                OutputBlack = current.OutputBlack,
                OutputWhite = current.OutputWhite,
            }.Normalized;
            target.Adjustment.MarkModified();
        }

        // Anchor new layers on the target so a shot-local fix stays in its shot; with no target,
        // closing the active selection appends at the top of the stack and grades the whole frame.
        Guid? anchor = target?.Id;
        ProjectLayerRecord? exposureLayer = null;
        if (exposureNeeded && !exposureInPlace && !targetLevels)
        {
            exposureLayer = AddExposureLayer(draft, anchor, report.RecommendedExposureDelta);
        }
        if (contrastNeeded && !contrastInPlace)
        {
            var levelsLayer = AddAdjustmentLayer(draft, exposureLayer?.Id ?? anchor,
                AdjustmentKind.Levels, ContrastLayerName);
            levelsLayer.Adjustment!.Levels.Ranges[0] = new LevelRange
            {
                Black = contrastBlack,
                White = contrastWhite,
            }.Normalized;
            levelsLayer.Adjustment.MarkModified();
        }
        if (targetLevels && exposureNeeded)
        {
            // The target is already the Levels layer: the exposure has to sit under it, or it would
            // brighten a picture whose tonal response was just reshaped.
            var created = AddExposureLayer(draft, anchor, report.RecommendedExposureDelta);
            MoveBefore(draft, created, target!.Id);
        }
    }

    /// <summary>Adds the Exposure layer that realizes a recommended exposure delta.</summary>
    private static ProjectLayerRecord AddExposureLayer(EditorDocument draft, Guid? anchor, double delta)
    {
        var layer = AddAdjustmentLayer(draft, anchor, AdjustmentKind.Exposure, ExposureLayerName);
        layer.Adjustment!.ExposureSettings = new ExposureSettings
        {
            Exposure = Math.Clamp(delta, ExposureSettings.ExposureMin, ExposureSettings.ExposureMax),
        };
        layer.Adjustment.MarkModified();
        return layer;
    }

    /// <summary>Adds one adjustment layer above <paramref name="anchor"/>, or at the top for null.</summary>
    private static ProjectLayerRecord AddAdjustmentLayer(EditorDocument draft, Guid? anchor, AdjustmentKind kind,
        string name)
    {
        draft.Snapshot.Manifest.ActiveLayerId = anchor;
        var layer = draft.AddAdjustment(kind);
        layer.Name = name;
        return layer;
    }

    /// <summary>Moves <paramref name="layer"/> to sit directly under <paramref name="anchor"/>.</summary>
    private static void MoveBefore(EditorDocument draft, ProjectLayerRecord layer, Guid anchor)
    {
        var layers = draft.Snapshot.Manifest.Layers;
        if (!layers.Remove(layer)) return;
        int index = layers.FindIndex(candidate => candidate.Id == anchor);
        layers.Insert(index < 0 ? layers.Count : index, layer);
    }
}
