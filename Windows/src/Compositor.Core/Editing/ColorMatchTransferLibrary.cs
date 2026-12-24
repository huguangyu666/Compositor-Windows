namespace Compositor.Core;

/// <summary>
/// What <see cref="ColorMatchTransferLibrary.ComputeStats"/> measured on one RGBA picture: the mean and
/// the standard deviation of the red, green and blue channels, of Rec. 601 luma and of the two chroma
/// channels the transfer actually moves.
/// <para>
/// Every value is in 8-bit code units, 0–255. Luma runs from 0 (black) through 255 (white), and the two
/// chroma channels carry the conventional 128-centered offset, so a perfectly neutral picture measures
/// exactly 128 on both of them and a neutral pixel of gray value <c>g</c> measures <c>g</c> on luma.
/// Fully transparent pixels are not part of the picture at all — a render's empty corners would
/// otherwise drag every average toward zero — so a picture with no visible pixel reports zero on every
/// channel and <see cref="HasVisiblePixels"/> false.
/// </para>
/// <para>
/// The deviations are population deviations: the square root of the second central moment over the very
/// same pixels the mean was taken over, because a color match treats the plate it was handed as the whole
/// population it has to reproduce, not as a sample drawn from a larger one.
/// </para>
/// </summary>
public sealed record ColorDistributionStats
{
    /// <summary>How many visible pixels the statistics were built from; fully transparent pixels are excluded.</summary>
    public int PixelCount { get; init; }

    /// <summary>Width of the measured picture, in pixels.</summary>
    public int Width { get; init; }

    /// <summary>Height of the measured picture, in pixels.</summary>
    public int Height { get; init; }

    /// <summary>Mean red, 0–255.</summary>
    public double RedMean { get; init; }

    /// <summary>Mean green, 0–255.</summary>
    public double GreenMean { get; init; }

    /// <summary>Mean blue, 0–255.</summary>
    public double BlueMean { get; init; }

    /// <summary>Mean Rec. 601 luma, 0–255.</summary>
    public double LumaMean { get; init; }

    /// <summary>Mean blue-difference chroma (Cb), 0–255 with 128 neutral.</summary>
    public double ChromaBlueMean { get; init; }

    /// <summary>Mean red-difference chroma (Cr), 0–255 with 128 neutral.</summary>
    public double ChromaRedMean { get; init; }

    /// <summary>Population standard deviation of the red channel, in code units.</summary>
    public double RedStandardDeviation { get; init; }

    /// <summary>Population standard deviation of the green channel, in code units.</summary>
    public double GreenStandardDeviation { get; init; }

    /// <summary>Population standard deviation of the blue channel, in code units.</summary>
    public double BlueStandardDeviation { get; init; }

    /// <summary>Population standard deviation of luma, in code units: the plate's contrast.</summary>
    public double LumaStandardDeviation { get; init; }

    /// <summary>Population standard deviation of Cb, in code units: how far its blues wander from neutral.</summary>
    public double ChromaBlueStandardDeviation { get; init; }

    /// <summary>Population standard deviation of Cr, in code units: how far its reds wander from neutral.</summary>
    public double ChromaRedStandardDeviation { get; init; }

    /// <summary>True when at least one visible pixel was measured.</summary>
    public bool HasVisiblePixels => PixelCount > 0;

    /// <summary>The statistics of a picture with no visible pixel: every channel zeroed.</summary>
    public static ColorDistributionStats Empty { get; } = new();
}

/// <summary>
/// What one <see cref="ColorMatchTransferLibrary.TransferColorRgba"/> pass measured and wrote: the
/// distribution the target picture arrived with, the distribution of the reference it was matched to, the
/// distribution of the bytes that were written, and the strength that blended the two.
/// </summary>
/// <param name="Target">The target picture's own distribution, measured before anything was written.</param>
/// <param name="Reference">The reference picture's distribution, the look being copied.</param>
/// <param name="Matched">The distribution of the written pixels. At strength 1 it reproduces the reference's
/// means; at strength 0 it is the target's own, because nothing was moved.</param>
/// <param name="Strength">The blend that was applied, 0 through 1.</param>
public sealed record ColorMatchTransferResult(
    ColorDistributionStats Target,
    ColorDistributionStats Reference,
    ColorDistributionStats Matched,
    double Strength);

/// <summary>
/// What <see cref="ColorMatchTransferLibrary.ApplyColorMatchToLayer"/> published: the layer whose pixels
/// were graded, the grid they were graded at, the three distributions the transfer reported and whether a
/// new asset and a history step were written at all.
/// </summary>
/// <param name="LayerId">The target raster layer, unchanged: only its pixel asset was rewritten.</param>
/// <param name="Width">Width of the graded asset, in pixels — the target layer's own grid, never resampled.</param>
/// <param name="Height">Height of the graded asset, in pixels.</param>
/// <param name="Strength">The blend that was applied, 0 through 1.</param>
/// <param name="Target">The target layer's distribution before the match.</param>
/// <param name="Reference">The reference layer's distribution, the look that was copied.</param>
/// <param name="Matched">The distribution of the asset that was published.</param>
/// <param name="Changed">True when a new asset and one history step were published; false when every
/// visible pixel would have come back identical, so nothing was added to the undo stack.</param>
public sealed record ColorMatchLayerResult(
    Guid LayerId,
    int Width,
    int Height,
    double Strength,
    ColorDistributionStats Target,
    ColorDistributionStats Reference,
    ColorDistributionStats Matched,
    bool Changed);

/// <summary>
/// Classic Reinhard statistics-based color transfer: it measures the color distribution of a reference
/// picture — the mean and the standard deviation of each channel — and moves a target picture onto that
/// distribution, so a shot can be given the palette of another shot instead of being guessed at by eye.
/// <para>
/// The match runs in YCbCr, the luma/chroma decomposition a cinema grade is described in. Luma carries the
/// exposure and the contrast, Cb and Cr carry the blue-yellow and red-green axes, and the three are far less
/// correlated than plain RGB — which is what lets one plate take another's warmth without also taking its
/// brightness pattern. Each channel is mapped affinely,
/// <c>(value − targetMean) · referenceDeviation / targetDeviation + referenceMean</c>, so the written
/// picture reproduces the reference's mean exactly and its spread in proportion; the affine map is then
/// blended back toward the original by <c>strength</c>, which is why 0 changes nothing at all and 1 copies
/// the reference's distribution whole. Because the map is applied as a delta in YCbCr and added back to the
/// target's own RGB, a strength of 0 reproduces the target's bytes exactly rather than round-tripping them
/// through the color matrix, and a mild strength never re-quantizes the plate.
/// </para>
/// <para>
/// The ratio between the two deviations is clamped to
/// <see cref="ColorMatchTransferLibrary.MinimumScale"/>–<see cref="ColorMatchTransferLibrary.MaximumScale"/>
/// and a channel with no spread of its own is left unscaled, so a reference that happens to be nearly flat
/// cannot erase a shot's detail and a flat target cannot be turned into amplified noise. Translucent pixels
/// are measured for what they are and written with their coverage intact: only the color moves, never the
/// alpha.
/// </para>
/// <para>
/// Two entry points. <see cref="ColorMatchTransferLibrary.ComputeStats"/> and
/// <see cref="ColorMatchTransferLibrary.TransferColorRgba"/> are pure memory work on tightly packed,
/// straight (not premultiplied) RGBA8 — the layout a caller's own buffers have — and
/// <see cref="ColorMatchTransferLibrary.ApplyColorMatchToLayer"/> bridges the editor: it reads the target
/// and reference layers of a live document, un-premultiplies them, runs the same transfer and publishes the
/// graded pixels as the target layer's new asset in exactly one undoable step. Arguments are validated
/// rather than repaired: a buffer too short for the grid it describes, an unsupported side and a strength
/// outside 0–1 are refused with the exception that names them, and a layer that cannot be matched returns
/// <see langword="null"/> with the document untouched.
/// </para>
/// </summary>
public static class ColorMatchTransferLibrary
{
    // --- Published limits and defaults: the MCP schema and the tests read these ---

    /// <summary>Smallest accepted blend: the target is written back untouched.</summary>
    public const double MinStrength = 0;

    /// <summary>Largest accepted blend: the target takes the reference's whole distribution.</summary>
    public const double MaxStrength = 1;

    /// <summary>Blend a color match uses when the caller names none: a look that reads as a grade rather than a cut.</summary>
    public const double DefaultStrength = 0.85;

    // --- Fixed tuning ---

    /// <summary>
    /// Smallest deviation-to-deviation ratio a channel is allowed to take. A reference with almost no
    /// spread must not flatten a shot into a single tone: some of the target's own contrast survives.
    /// </summary>
    private const double MinimumScale = 0.25;

    /// <summary>
    /// Largest ratio a channel is allowed to take. A target with almost no spread must not have its own
    /// dither amplified into visible noise by a high-contrast reference.
    /// </summary>
    private const double MaximumScale = 4;

    /// <summary>
    /// Deviation, in code units, under which a channel counts as flat. A flat channel has no contrast to
    /// stretch, so its (near-zero) denominator is never divided through and the channel is left unscaled.
    /// </summary>
    private const double MinimumSpread = 0.5;

    /// <summary>
    /// Variance, in squared code units, under which a channel has no spread at all: the rounding left over
    /// from subtracting two large squared totals, not a real measurement.
    /// </summary>
    private const double VarianceFloor = 1e-8;

    /// <summary>History label the layer path publishes its single step under.</summary>
    private const string Operation = "ColorMatch";

    // Rec. 601 luma and the 128-centered blue-difference and red-difference chroma, the decomposition the
    // whole transfer runs in. The inverse matrix pairs with them exactly, so the delta the transfer derives
    // in YCbCr lands back on the target's own RGB without a color-space drift of its own.
    private const double LumaRed = 0.299, LumaGreen = 0.587, LumaBlue = 0.114;
    private const double ChromaBlueRed = -0.168736, ChromaBlueGreen = -0.331264, ChromaBlueBlue = 0.5;
    private const double ChromaRedRed = 0.5, ChromaRedGreen = -0.418688, ChromaRedBlue = -0.081312;
    private const double ChromaCenter = 128;
    private const double RedFromChromaRed = 1.402;
    private const double GreenFromChromaBlue = -0.344136;
    private const double GreenFromChromaRed = -0.714136;
    private const double BlueFromChromaBlue = 1.772;

    // --- Statistics ---

    /// <summary>
    /// Measures one tightly packed, straight (not premultiplied) RGBA8 picture: the mean and the population
    /// standard deviation of red, green and blue, of Rec. 601 luma and of the two chroma channels.
    /// <para>
    /// Rows are <c>width * 4</c> bytes with no padding, byte 0 is red, 1 green, 2 blue and 3 alpha, top row
    /// first. A pixel whose alpha is zero is skipped entirely, because the empty area around a plate is not
    /// part of the look it has; a translucent pixel counts for its own color once, whatever its coverage.
    /// </para>
    /// </summary>
    /// <param name="rgbaBytes">Row-major straight RGBA8, at least <c>width * height * 4</c> bytes.</param>
    /// <param name="width">Picture width in pixels, 1 through <see cref="Limits.MaxSide"/>.</param>
    /// <param name="height">Picture height in pixels, 1 through <see cref="Limits.MaxSide"/>.</param>
    /// <returns>The measured distribution, never <see langword="null"/>; a picture with no visible pixel
    /// reports <see cref="ColorDistributionStats.HasVisiblePixels"/> false and zero on every channel.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is
    /// outside 1–<see cref="Limits.MaxSide"/>.</exception>
    /// <exception cref="ArgumentException">The buffer holds fewer bytes than the grid needs.</exception>
    public static ColorDistributionStats ComputeStats(ReadOnlySpan<byte> rgbaBytes, int width, int height)
    {
        ValidateGrid(width, height, rgbaBytes.Length, nameof(width), nameof(height), nameof(rgbaBytes));
        var measured = new DistributionCalculator();
        long bytes = (long)width * height * 4;
        for (long offset = 0; offset < bytes; offset += 4)
        {
            int at = (int)offset;
            if (rgbaBytes[at + 3] == 0) continue;
            measured.Add(rgbaBytes[at], rgbaBytes[at + 1], rgbaBytes[at + 2]);
        }
        return measured.Build(width, height);
    }

    // --- Transfer ---

    /// <summary>
    /// Matches one RGBA8 picture to the color distribution of another and writes the result, keeping every
    /// pixel's alpha exactly as the target had it.
    /// <para>
    /// Both pictures are straight RGBA8 with rows packed to <c>width * 4</c> bytes. The two may be different
    /// sizes: the reference is only ever measured, never sampled against the target, so a small still and a
    /// large plate match each other. <paramref name="targetRgba"/> and <paramref name="destRgba"/> may be the
    /// same buffer — every pixel's four source bytes are read before any of its four destination bytes are
    /// written — which is what an in-place grade needs.
    /// </para>
    /// <para>
    /// For each visible pixel the three YCbCr channels are each moved toward the reference's distribution in
    /// proportion to <paramref name="strength"/>, converted back to a delta in the target's own RGB and
    /// rounded once. A strength of 0 is the identity: the delta is exactly zero, so the written bytes are the
    /// target's bytes. A fully transparent pixel is copied verbatim. When either picture has no visible pixel
    /// there is no look to copy or nothing to grade, and the target is copied through unchanged.
    /// </para>
    /// </summary>
    /// <param name="targetRgba">The picture being graded, straight RGBA8, at least
    /// <c>targetWidth * targetHeight * 4</c> bytes.</param>
    /// <param name="referenceRgba">The picture carrying the look, straight RGBA8, at least
    /// <c>refWidth * refHeight * 4</c> bytes.</param>
    /// <param name="destRgba">Where the graded picture goes, at least
    /// <c>targetWidth * targetHeight * 4</c> bytes. May be the same buffer as
    /// <paramref name="targetRgba"/>.</param>
    /// <param name="targetWidth">Target width in pixels, 1 through <see cref="Limits.MaxSide"/>.</param>
    /// <param name="targetHeight">Target height in pixels, 1 through <see cref="Limits.MaxSide"/>.</param>
    /// <param name="refWidth">Reference width in pixels, 1 through <see cref="Limits.MaxSide"/>.</param>
    /// <param name="refHeight">Reference height in pixels, 1 through <see cref="Limits.MaxSide"/>.</param>
    /// <param name="strength">How far to move toward the reference, <see cref="MinStrength"/> through
    /// <see cref="MaxStrength"/>; defaults to <see cref="DefaultStrength"/>.</param>
    /// <returns>The target's distribution, the reference's distribution, the written picture's distribution
    /// and the strength that was applied.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A side is outside 1–<see cref="Limits.MaxSide"/>, or
    /// <paramref name="strength"/> is outside 0–1 or not a finite number.</exception>
    /// <exception cref="ArgumentException">A buffer holds fewer bytes than the grid it describes needs.</exception>
    public static ColorMatchTransferResult TransferColorRgba(
        ReadOnlySpan<byte> targetRgba,
        ReadOnlySpan<byte> referenceRgba,
        Span<byte> destRgba,
        int targetWidth,
        int targetHeight,
        int refWidth,
        int refHeight,
        double strength = DefaultStrength)
    {
        ValidateGrid(targetWidth, targetHeight, targetRgba.Length,
            nameof(targetWidth), nameof(targetHeight), nameof(targetRgba));
        ValidateGrid(refWidth, refHeight, referenceRgba.Length, nameof(refWidth), nameof(refHeight), nameof(referenceRgba));
        long targetBytes = (long)targetWidth * targetHeight * 4;
        if (destRgba.Length < targetBytes)
            throw new ArgumentException(
                $"The destination holds {destRgba.Length} bytes; {targetWidth} x {targetHeight} RGBA needs {targetBytes}.",
                nameof(destRgba));
        ValidateStrength(strength);

        var target = ComputeStats(targetRgba, targetWidth, targetHeight);
        var reference = ComputeStats(referenceRgba, refWidth, refHeight);
        if (!target.HasVisiblePixels || !reference.HasVisiblePixels)
        {
            // Nothing to grade, or nothing to copy: the target goes through untouched rather than being
            // pushed toward a distribution that does not exist.
            targetRgba[..(int)targetBytes].CopyTo(destRgba);
            return new ColorMatchTransferResult(target, reference, target, strength);
        }

        double lumaScale = Scale(target.LumaStandardDeviation, reference.LumaStandardDeviation);
        double chromaBlueScale = Scale(target.ChromaBlueStandardDeviation, reference.ChromaBlueStandardDeviation);
        double chromaRedScale = Scale(target.ChromaRedStandardDeviation, reference.ChromaRedStandardDeviation);

        var matched = new DistributionCalculator();
        for (long offset = 0; offset < targetBytes; offset += 4)
        {
            int at = (int)offset;
            int alpha = targetRgba[at + 3];
            if (alpha == 0)
            {
                // Invisible pixels carry no color: they are copied, coverage included, and left out of the
                // written picture's statistics the same way they were left out of the target's.
                destRgba[at] = targetRgba[at];
                destRgba[at + 1] = targetRgba[at + 1];
                destRgba[at + 2] = targetRgba[at + 2];
                destRgba[at + 3] = 0;
                continue;
            }

            double red = targetRgba[at], green = targetRgba[at + 1], blue = targetRgba[at + 2];
            double luma = LumaRed * red + LumaGreen * green + LumaBlue * blue;
            double chromaBlue = ChromaCenter + ChromaBlueRed * red + ChromaBlueGreen * green + ChromaBlueBlue * blue;
            double chromaRed = ChromaCenter + ChromaRedRed * red + ChromaRedGreen * green + ChromaRedBlue * blue;

            // Each channel is moved onto the reference's distribution and then blended back toward where it
            // started by the strength. At 0 the deltas are exactly zero, so the pixel keeps its own bytes.
            double deltaLuma = (Move(luma, target.LumaMean, reference.LumaMean, lumaScale) - luma) * strength;
            double deltaChromaBlue =
                (Move(chromaBlue, target.ChromaBlueMean, reference.ChromaBlueMean, chromaBlueScale) - chromaBlue) * strength;
            double deltaChromaRed =
                (Move(chromaRed, target.ChromaRedMean, reference.ChromaRedMean, chromaRedScale) - chromaRed) * strength;

            byte matchedRed = ByteOf(red + deltaLuma + RedFromChromaRed * deltaChromaRed);
            byte matchedGreen = ByteOf(green + deltaLuma
                + GreenFromChromaBlue * deltaChromaBlue + GreenFromChromaRed * deltaChromaRed);
            byte matchedBlue = ByteOf(blue + deltaLuma + BlueFromChromaBlue * deltaChromaBlue);

            destRgba[at] = matchedRed;
            destRgba[at + 1] = matchedGreen;
            destRgba[at + 2] = matchedBlue;
            destRgba[at + 3] = (byte)alpha;
            matched.Add(matchedRed, matchedGreen, matchedBlue);
        }

        return new ColorMatchTransferResult(target, reference, matched.Build(targetWidth, targetHeight), strength);
    }

    /// <summary>
    /// Grades one raster layer of <paramref name="doc"/> to the color distribution of another, publishing the
    /// result as the target layer's new asset in exactly one undoable step.
    /// <para>
    /// The target keeps its id, name, placement, masks, effects and keyframes; only its pixel asset changes,
    /// at its own size and with no resampling, so nothing in the picture moves by a fraction of a pixel and
    /// the layer's alpha — including the coverage of a soft edge — is preserved. A single
    /// <see cref="EditorDocument.Undo"/> puts the previous asset back. The edit runs through the automation
    /// draft, which validates the fork's manifest before anything is committed, so the document can never be
    /// left describing a layer whose asset the manifest disagrees with.
    /// </para>
    /// <para>
    /// The target must be a raster layer whose stored pixels may be rewritten — not a folder, an adjustment
    /// row, editable text, a shape or a web scene, and not locked against pixel or transparency edits. The
    /// reference only has to be a raster layer with stored pixels, because it is read and never written, and
    /// it may be the target itself. When no visible pixel would change, the call reports
    /// <see cref="ColorMatchLayerResult.Changed"/> false and publishes nothing.
    /// </para>
    /// </summary>
    /// <param name="doc">Document to edit; the asset and its history step publish together.</param>
    /// <param name="targetLayerId">The raster layer whose pixels are graded.</param>
    /// <param name="referenceLayerId">The raster layer carrying the look.</param>
    /// <param name="strength">How far to move toward the reference, <see cref="MinStrength"/> through
    /// <see cref="MaxStrength"/>; defaults to <see cref="DefaultStrength"/>.</param>
    /// <returns>What was published, or <see langword="null"/> when either layer cannot take part in a match —
    /// in which case the document is left exactly as it was.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="strength"/> is outside 0–1 or not a
    /// finite number.</exception>
    public static ColorMatchLayerResult? ApplyColorMatchToLayer(
        EditorDocument doc, Guid targetLayerId, Guid referenceLayerId, double strength = DefaultStrength)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ValidateStrength(strength);
        if (!TryReadRaster(doc, targetLayerId, editable: true, out var targetSurface)) return null;
        if (!TryReadRaster(doc, referenceLayerId, editable: false, out var referenceSurface)) return null;

        // The editor stores premultiplied coverage; the transfer works on straight color, so both plates are
        // unpacked once, matched, and packed back with the target's own alpha.
        var target = Straighten(targetSurface);
        var reference = Straighten(referenceSurface);
        var matched = new byte[target.Length];
        var transfer = TransferColorRgba(target, reference, matched,
            targetSurface.Width, targetSurface.Height,
            referenceSurface.Width, referenceSurface.Height, strength);

        if (target.AsSpan().SequenceEqual(matched))
        {
            return new ColorMatchLayerResult(targetLayerId, targetSurface.Width, targetSurface.Height, strength,
                transfer.Target, transfer.Reference, transfer.Matched, Changed: false);
        }

        var asset = Pack(matched, targetSurface.Width, targetSurface.Height);
        bool written = false;
        var edit = doc.PrepareAutomation(draft => written = draft.ReplaceLayerImage(targetLayerId, asset), Operation);
        if (!written || !edit.Commit()) return null;
        return new ColorMatchLayerResult(targetLayerId, asset.Width, asset.Height, strength,
            transfer.Target, transfer.Reference, transfer.Matched, Changed: true);
    }

    // --- Validation ---

    /// <summary>A grid that can be measured and a buffer long enough to hold it; the field that is wrong is named.</summary>
    private static void ValidateGrid(int width, int height, int length, string widthName, string heightName, string bufferName)
    {
        if (width is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(widthName, width,
                $"The picture must be 1 through {Limits.MaxSide} pixels wide.");
        if (height is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(heightName, height,
                $"The picture must be 1 through {Limits.MaxSide} pixels tall.");
        long required = (long)width * height * 4;
        if (length < required)
            throw new ArgumentException($"The buffer holds {length} bytes; {width} x {height} RGBA needs {required}.", bufferName);
    }

    /// <summary>Refuses a blend the transfer cannot honor before a single pixel is read.</summary>
    private static void ValidateStrength(double strength)
    {
        if (!double.IsFinite(strength) || strength is < MinStrength or > MaxStrength)
            throw new ArgumentOutOfRangeException(nameof(strength), strength,
                $"The strength must be a finite number from {MinStrength} through {MaxStrength}.");
    }

    // --- The statistics pass ---

    /// <summary>
    /// Running sums for one picture: the counts, the channel totals and the channel squares the mean and the
    /// population deviation both fall out of in a single pass.
    /// </summary>
    private sealed class DistributionCalculator
    {
        private long pixels;
        private double red, green, blue, luma, chromaBlue, chromaRed;
        private double redSquares, greenSquares, blueSquares, lumaSquares, chromaBlueSquares, chromaSquares;

        /// <summary>
        /// Adds one visible pixel's straight channels. Luma and the two chroma channels are kept at full
        /// precision rather than rounded, because the transfer measures a plate with these very numbers: a
        /// rounded mean would bias every pixel it is then subtracted from.
        /// </summary>
        public void Add(int redChannel, int greenChannel, int blueChannel)
        {
            double lumaValue = LumaRed * redChannel + LumaGreen * greenChannel + LumaBlue * blueChannel;
            double blueDifference = ChromaCenter + ChromaBlueRed * redChannel + ChromaBlueGreen * greenChannel
                + ChromaBlueBlue * blueChannel;
            double redDifference = ChromaCenter + ChromaRedRed * redChannel + ChromaRedGreen * greenChannel
                + ChromaRedBlue * blueChannel;

            pixels++;
            red += redChannel;
            green += greenChannel;
            blue += blueChannel;
            luma += lumaValue;
            chromaBlue += blueDifference;
            chromaRed += redDifference;
            redSquares += (double)redChannel * redChannel;
            greenSquares += (double)greenChannel * greenChannel;
            blueSquares += (double)blueChannel * blueChannel;
            lumaSquares += lumaValue * lumaValue;
            chromaBlueSquares += blueDifference * blueDifference;
            chromaSquares += redDifference * redDifference;
        }

        /// <summary>Finalizes the sums into the report; a picture with no visible pixel reports every channel zero.</summary>
        public ColorDistributionStats Build(int width, int height)
        {
            if (pixels == 0) return new ColorDistributionStats { Width = width, Height = height };
            double count = pixels;
            double meanRed = red / count, meanGreen = green / count, meanBlue = blue / count;
            double meanLuma = luma / count, meanChromaBlue = chromaBlue / count, meanChromaRed = chromaRed / count;
            return new ColorDistributionStats
            {
                PixelCount = (int)pixels,
                Width = width,
                Height = height,
                RedMean = meanRed,
                GreenMean = meanGreen,
                BlueMean = meanBlue,
                LumaMean = meanLuma,
                ChromaBlueMean = meanChromaBlue,
                ChromaRedMean = meanChromaRed,
                RedStandardDeviation = Deviation(redSquares, count, meanRed),
                GreenStandardDeviation = Deviation(greenSquares, count, meanGreen),
                BlueStandardDeviation = Deviation(blueSquares, count, meanBlue),
                LumaStandardDeviation = Deviation(lumaSquares, count, meanLuma),
                ChromaBlueStandardDeviation = Deviation(chromaBlueSquares, count, meanChromaBlue),
                ChromaRedStandardDeviation = Deviation(chromaSquares, count, meanChromaRed),
            };
        }

        /// <summary>
        /// Population deviation from the running square total. The subtraction of two large squared sums
        /// leaves a variance of a few times ten to the minus tenth on a plate that is genuinely flat, so a
        /// variance that small is rounded to zero: the smallest spread an 8-bit plate can really hold is half
        /// a code unit, which is many orders of magnitude above this floor.
        /// </summary>
        private static double Deviation(double sumOfSquares, double count, double mean)
        {
            double variance = sumOfSquares / count - mean * mean;
            return variance <= VarianceFloor ? 0 : Math.Sqrt(variance);
        }
    }

    // --- Transfer helpers ---

    /// <summary>
    /// One channel's affine map: the reference's spread over the target's, held inside the clamp so neither a
    /// flat reference nor a flat target can wreck the picture. A channel with no spread of its own is left
    /// unscaled, because dividing through a near-zero deviation only amplifies rounding.
    /// </summary>
    private static double Scale(double targetStandardDeviation, double referenceStandardDeviation) =>
        targetStandardDeviation < MinimumSpread
            ? 1
            : Math.Clamp(referenceStandardDeviation / targetStandardDeviation, MinimumScale, MaximumScale);

    /// <summary>Moves one channel value onto the reference's distribution of that channel.</summary>
    private static double Move(double value, double targetMean, double referenceMean, double scale) =>
        (value - targetMean) * scale + referenceMean;

    /// <summary>One straight channel rounded to the byte it is written as, clamped into the 8-bit range.</summary>
    private static byte ByteOf(double channel) =>
        (byte)Math.Clamp((int)Math.Round(channel, MidpointRounding.AwayFromZero), 0, 255);

    // --- Surface bridging ---

    /// <summary>True when the layer is a raster layer with stored pixels, and may be rewritten when it asks.</summary>
    private static bool TryReadRaster(EditorDocument doc, Guid layerId, bool editable, out Surface surface)
    {
        surface = null!;
        if (doc.ActiveTextDraft is not null) return false;
        var layer = doc.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId);
        if (layer is null || layer.IsGroupOrFalse || layer.Adjustment is not null || layer.Text is not null
            || layer.Shape is not null || layer.WebScene is not null || layer.ImageFile is null) return false;
        if (!doc.Snapshot.Images.TryGetValue(layerId, out var image) || image is null) return false;
        if (editable && !doc.CanEditLayer(layerId, LayerLocks.Pixels | LayerLocks.Transparency)) return false;
        surface = image;
        return true;
    }

    /// <summary>
    /// The layer's pixels as a tightly packed straight RGBA picture, with the compositor's own un-premultiply
    /// rounding. A pixel with no coverage has no color and comes back all zeroes.
    /// </summary>
    private static byte[] Straighten(Surface surface)
    {
        int length = checked(surface.Width * surface.Height * 4);
        var straight = new byte[length];
        byte[] pixels = surface.Pixels;
        for (int y = 0; y < surface.Height; y++)
        {
            int row = y * surface.Stride;
            int straightRow = y * surface.Width * 4;
            for (int x = 0; x < surface.Width; x++)
            {
                int at = row + x * 4;
                int to = straightRow + x * 4;
                int alpha = pixels[at + 3];
                if (alpha == 0) continue;
                if (alpha == 255)
                {
                    straight[to] = pixels[at];
                    straight[to + 1] = pixels[at + 1];
                    straight[to + 2] = pixels[at + 2];
                }
                else
                {
                    straight[to] = Unpremultiply(pixels[at], alpha);
                    straight[to + 1] = Unpremultiply(pixels[at + 1], alpha);
                    straight[to + 2] = Unpremultiply(pixels[at + 2], alpha);
                }
                straight[to + 3] = (byte)alpha;
            }
        }
        return straight;
    }

    /// <summary>A straight RGBA picture packed back into a premultiplied surface, never above its own alpha.</summary>
    private static Surface Pack(byte[] straight, int width, int height)
    {
        var surface = new Surface(width, height);
        byte[] pixels = surface.Pixels;
        int length = width * height * 4;
        for (int at = 0; at < length; at += 4)
        {
            int alpha = straight[at + 3];
            pixels[at] = Premultiply(straight[at], alpha);
            pixels[at + 1] = Premultiply(straight[at + 1], alpha);
            pixels[at + 2] = Premultiply(straight[at + 2], alpha);
            pixels[at + 3] = (byte)alpha;
        }
        return surface;
    }

    /// <summary>One premultiplied channel recovered as straight color, saturating rather than wrapping.</summary>
    private static byte Unpremultiply(byte channel, int alpha) => (byte)Math.Min(255,
        (int)Math.Round(channel * 255.0 / alpha, MidpointRounding.AwayFromZero));

    /// <summary>One straight channel weighted by its coverage, never above that coverage.</summary>
    private static byte Premultiply(byte channel, int alpha) => (byte)Math.Min(alpha,
        (int)Math.Round(channel * alpha / 255.0, MidpointRounding.AwayFromZero));
}
