namespace Compositor.Core;

/// <summary>
/// What <see cref="ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer"/> published: the layer it rewrote, the
/// mode that ran, the pixel grid the new asset holds, how many pixels actually moved and whether a history step
/// had to be added at all.
/// <para>
/// A layer keeps its id, name, placement, masks, effects and keyframes; only its pixel asset is replaced, at its
/// own size and with no resampling, so nothing in the picture shifts by a fraction of a pixel and one undo puts
/// the previous asset back. <see cref="Changed"/> is false when every byte would have come back identical — a
/// flat plate sharpened, a clean plate denoised or a flat color balanced — in which case no history step is added.
/// </para>
/// </summary>
/// <param name="LayerId">The raster layer whose pixels were enhanced, unchanged.</param>
/// <param name="Mode">Canonical mode token that ran: <see cref="ImageSharpenAndDenoiseLibrary.UnsharpMode"/>,
/// <see cref="ImageSharpenAndDenoiseLibrary.DenoiseMode"/> or
/// <see cref="ImageSharpenAndDenoiseLibrary.ClarityMode"/>.</param>
/// <param name="Width">Width of the enhanced asset, in pixels — the layer's own grid, never resampled.</param>
/// <param name="Height">Height of the enhanced asset, in pixels.</param>
/// <param name="ChangedPixels">Pixels whose RGBA bytes differ from the ones that went in.</param>
/// <param name="Changed">True when a new asset and one history step were published; false when the filter found
/// nothing to change and the undo stack was left alone.</param>
public sealed record ImageEnhancementLayerResult(
    Guid LayerId, string Mode, int Width, int Height, int ChangedPixels, bool Changed)
{
    /// <summary>Every pixel the filter looked at, which is the layer's pixel count.</summary>
    public int TotalPixels => Width * Height;

    /// <summary>Share of the layer's pixels the filter changed, 0–1; an empty picture reports 0 rather than NaN.</summary>
    public double ChangedShare => TotalPixels == 0 ? 0 : (double)ChangedPixels / TotalPixels;
}

/// <summary>
/// Professional image sharpening, denoising and local clarity, in one deterministic pass over an RGBA buffer.
/// <para>
/// Three filters, each the standard tool under a familiar name. Unsharp mask sharpening —
/// <see cref="ApplyUnsharpMaskRgba"/> — subtracts a blurred copy of the picture from the picture and adds the
/// difference back scaled by <c>amount</c>, which is what makes an edge steeper without touching flat areas: the
/// blurred copy and the original agree wherever the picture is flat, so the difference is zero there. Details
/// smaller than <c>threshold</c> are left alone, so film grain, sensor noise and compression mush are not
/// amplified along with the edge. Median denoising — <see cref="ApplyMedianDenoise3x3Rgba"/> — replaces every
/// pixel with the median of its 3 × 3 neighborhood. A lone white speck, a hot pixel or a dust mark is outvoted
/// by its eight neighbors and disappears exactly, while a real edge survives because at least six of the nine
/// samples sit on the same side of it. Local contrast or clarity — <see cref="ApplyClarityBoostRgba"/> — adds
/// back the difference from a much wider blur scaled by <c>strength</c> and a mid-tone weight, which opens up
/// the texture inside a face, stone or foliage instead of hard edges: the wide radius means small detail is
/// boosted while the overall tone is not, and the mid-tone weight keeps highlights and shadows from growing the
/// dark and bright halos a plain unsharp mask leaves there.
/// </para>
/// <para>
/// Two entry points per filter family. The <c>…Rgba</c> methods work on a caller's buffer and never allocate a
/// copy of the picture: rows are tightly packed <c>width * 4</c> bytes with byte 0 red, 1 green, 2 blue and 3
/// alpha, top row first, which is the layout <see cref="Surface"/> stores. That layout is premultiplied alpha —
/// the pixel currency of the whole port — so every filtered color channel is clamped into zero through its own
/// pixel's alpha as well as into 0–255, and the alpha byte itself is copied through untouched: an enhancement
/// may change how a pixel looks, never how much of it there is. Source and destination may be the same buffer;
/// an overlapping call copies the source once first so every neighborhood reads the picture as it arrived.
/// <see cref="ApplyEnhancementToLayer"/> reads one raster layer of a live document, runs the requested mode over
/// its stored pixels and publishes the result as that layer's new asset in exactly one undoable step.
/// </para>
/// <para>
/// The work is integer-exact where it can be and rounded the same way everywhere, so the same input always
/// produces the same output. Arguments are validated rather than repaired: a buffer too small for the grid it
/// describes, a non-finite or out-of-range dial or an unknown mode is refused with the exception that names it,
/// and a filter asked for a layer that cannot take one returns <see langword="null"/> with the document
/// untouched.
/// </para>
/// </summary>
public static class ImageSharpenAndDenoiseLibrary
{
    // --- Published mode names: a schema, a menu and a test all read these ---

    /// <summary>
    /// Unsharp mask sharpening: the edge-defining mode. Its <c>amount</c> scales the difference between the
    /// picture and its blurred copy, <c>radiusPx</c> sets how wide the blur is and therefore how large a detail
    /// the mask treats as an edge, and <c>threshold</c> holds back the smallest differences.
    /// </summary>
    public const string UnsharpMode = "unsharp";

    /// <summary>
    /// 3 × 3 median denoising: the defect-removing mode. It has no dials — the neighborhood is fixed at three by
    /// three — and removes a single-pixel impulse without softening a real edge.
    /// </summary>
    public const string DenoiseMode = "denoise";

    /// <summary>
    /// Local contrast, or clarity: the texture-opening mode. Its <c>amount</c> is the strength and
    /// <c>radiusPx</c> the width of the blur whose difference is added back, so a wider radius reaches coarser
    /// detail; <c>threshold</c> is not read.
    /// </summary>
    public const string ClarityMode = "clarity";

    /// <summary>The three mode tokens, in the order a schema and an error list them.</summary>
    public static IReadOnlyList<string> Modes { get; } =
        Array.AsReadOnly(new[] { UnsharpMode, DenoiseMode, ClarityMode });

    // --- Published limits and defaults: the MCP schema and the tests read these ---

    /// <summary>Smallest and largest accepted sharpening amount. Zero is the identity.</summary>
    public const double MinAmount = 0, MaxAmount = 5;

    /// <summary>Smallest and largest accepted clarity strength. Zero is the identity.</summary>
    public const double MinStrength = 0, MaxStrength = 3;

    /// <summary>Smallest and largest accepted blur radius, in pixels, for the two modes that take one.</summary>
    public const int MinRadiusPx = 1, MaxRadiusPx = 64;

    /// <summary>Smallest and largest accepted detail threshold, in 8-bit levels.</summary>
    public const int MinThreshold = 0, MaxThreshold = 255;

    /// <summary>Sharpening amount a plain unsharp mask call uses: full strength.</summary>
    public const double DefaultAmount = 1;

    /// <summary>Clarity strength a plain clarity call uses: enough to read, not enough to halo.</summary>
    public const double DefaultStrength = 0.35;

    /// <summary>Blur radius an unsharp mask call uses: the three-pixel neighborhood a photo editor starts at.</summary>
    public const int DefaultUnsharpRadiusPx = 1;

    /// <summary>Blur radius a clarity call uses: wide enough to open texture rather than trace edges.</summary>
    public const int DefaultClarityRadiusPx = 3;

    /// <summary>Detail threshold a plain unsharp mask call uses: four levels of grain are held back.</summary>
    public const int DefaultThreshold = 4;

    /// <summary>History label the layer path publishes its single step under.</summary>
    public const string OperationName = "ImageEnhance";

    // BT.601 luma, the same weights the rest of the port uses to decide what a pixel looks like. Clarity weights
    // its boost by the tone this luma describes, so the weights are shared with the histogram analyzer and the
    // camera raw engine rather than invented here.
    private const double LumaRed = 0.299, LumaGreen = 0.587, LumaBlue = 0.114;

    // --- Mode resolution ---

    /// <summary>
    /// Resolves a mode token to its canonical spelling. The three names are matched case-insensitively and
    /// trimmed, so <c>"UNSHARP"</c>, <c>" Unsharp "</c> and <c>"unsharp"</c> are the same filter; nothing else is
    /// accepted, and a null token resolves to nothing at all.
    /// </summary>
    /// <param name="mode">The requested mode token.</param>
    /// <param name="name">The canonical token, or <see cref="UnsharpMode"/> when the token did not resolve.</param>
    /// <returns>True when <paramref name="mode"/> names one of the three enhancements.</returns>
    public static bool TryParseMode(string? mode, out string name)
    {
        string trimmed = mode?.Trim() ?? string.Empty;
        if (string.Equals(trimmed, UnsharpMode, StringComparison.OrdinalIgnoreCase))
        {
            name = UnsharpMode;
            return true;
        }
        if (string.Equals(trimmed, DenoiseMode, StringComparison.OrdinalIgnoreCase))
        {
            name = DenoiseMode;
            return true;
        }
        if (string.Equals(trimmed, ClarityMode, StringComparison.OrdinalIgnoreCase))
        {
            name = ClarityMode;
            return true;
        }
        name = UnsharpMode;
        return false;
    }

    // --- Buffer entry points ---

    /// <summary>
    /// Sharpens one tightly packed, premultiplied RGBA8 picture with an unsharp mask and writes the result into
    /// <paramref name="dstRgba"/>.
    /// <para>
    /// For each color channel the picture is compared with a box-blurred copy of itself — a separable average
    /// over a <c>2 * radiusPx + 1</c> window, clamped at the frame border so an edge of the picture is not
    /// treated as an edge of the subject — and the difference is added back scaled by
    /// <paramref name="amount"/>. Differences of <paramref name="threshold"/> levels or less are left untouched,
    /// which is what keeps a flat wall, skin and out-of-focus background from being sharpened into noise. Alpha
    /// is copied through byte for byte; every color channel is clamped into 0–255 and into the pixel's own alpha,
    /// so the premultiplied invariant is never broken. Source and destination may be the same buffer.
    /// </para>
    /// </summary>
    /// <param name="srcRgba">The picture to sharpen, premultiplied RGBA8, at least <c>width * height * 4</c> bytes.</param>
    /// <param name="dstRgba">Where the sharpened picture goes, at least <c>width * height * 4</c> bytes. May be the
    /// same buffer as <paramref name="srcRgba"/>.</param>
    /// <param name="width">Picture width in pixels, one or more.</param>
    /// <param name="height">Picture height in pixels, one or more.</param>
    /// <param name="amount">How much of the difference is added back, <see cref="MinAmount"/> through
    /// <see cref="MaxAmount"/>; zero returns the picture unchanged.</param>
    /// <param name="radiusPx">Blur radius in pixels, <see cref="MinRadiusPx"/> through
    /// <see cref="MaxRadiusPx"/>; one is a three-pixel neighborhood.</param>
    /// <param name="threshold">Detail threshold in 0–255 levels, <see cref="MinThreshold"/> through
    /// <see cref="MaxThreshold"/>; differences at or below it are not sharpened.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/>, <paramref name="height"/>,
    /// <paramref name="amount"/>, <paramref name="radiusPx"/> or <paramref name="threshold"/> is outside its
    /// published range, or the picture exceeds the surface budget.</exception>
    /// <exception cref="ArgumentException">A buffer holds fewer than <c>width * height * 4</c> bytes.</exception>
    public static void ApplyUnsharpMaskRgba(
        ReadOnlySpan<byte> srcRgba,
        Span<byte> dstRgba,
        int width,
        int height,
        double amount = DefaultAmount,
        int radiusPx = DefaultUnsharpRadiusPx,
        int threshold = DefaultThreshold)
    {
        int byteCount = Prepare(srcRgba, dstRgba, width, height, nameof(srcRgba), nameof(dstRgba));
        ValidateAmount(amount);
        ValidateRadius(radiusPx);
        ValidateThreshold(threshold);
        CopyThenEnhance(srcRgba, dstRgba, byteCount, width, height,
            radiusPx, threshold, localContrast: false, gain: amount);
    }

    /// <summary>
    /// Removes single-pixel impulses from one tightly packed, premultiplied RGBA8 picture with a 3 × 3 median and
    /// writes the result into <paramref name="dstRgba"/>.
    /// <para>
    /// Every pixel takes, per color channel, the median of the nine values in its three-by-three neighborhood
    /// (clamped at the frame border). A lone white speck or black hot pixel is outvoted by its neighbors and is
    /// removed exactly, while a real edge is kept exactly: six of the nine samples in a three-by-three window
    /// across a straight edge sit on one side, so the median is that side's value and the edge does not move.
    /// Alpha is copied through byte for byte and every color channel is clamped into 0–255 and into the pixel's
    /// own alpha, so coverage is neither created nor destroyed. Source and destination may be the same buffer.
    /// </para>
    /// </summary>
    /// <param name="srcRgba">The picture to clean, premultiplied RGBA8, at least <c>width * height * 4</c> bytes.</param>
    /// <param name="dstRgba">Where the cleaned picture goes, at least <c>width * height * 4</c> bytes. May be the
    /// same buffer as <paramref name="srcRgba"/>.</param>
    /// <param name="width">Picture width in pixels, one or more.</param>
    /// <param name="height">Picture height in pixels, one or more.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is
    /// outside its published range, or the picture exceeds the surface budget.</exception>
    /// <exception cref="ArgumentException">A buffer holds fewer than <c>width * height * 4</c> bytes.</exception>
    public static void ApplyMedianDenoise3x3Rgba(
        ReadOnlySpan<byte> srcRgba,
        Span<byte> dstRgba,
        int width,
        int height)
    {
        int byteCount = Prepare(srcRgba, dstRgba, width, height, nameof(srcRgba), nameof(dstRgba));
        if (srcRgba.Overlaps(dstRgba)) srcRgba = srcRgba.ToArray();
        srcRgba[..byteCount].CopyTo(dstRgba);

        // The nine samples of one pixel, resorted in place for each channel. The buffer lives outside the loops
        // so a whole layer runs without allocating per pixel.
        Span<byte> samples = stackalloc byte[9];
        int lastX = width - 1, lastY = height - 1, stride = width * 4;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int at = y * stride + x * 4;
                for (int channel = 0; channel < 3; channel++)
                {
                    int sample = 0;
                    for (int offsetY = -1; offsetY <= 1; offsetY++)
                    {
                        int row = Math.Clamp(y + offsetY, 0, lastY) * stride;
                        for (int offsetX = -1; offsetX <= 1; offsetX++)
                            samples[sample++] = srcRgba[row + Math.Clamp(x + offsetX, 0, lastX) * 4 + channel];
                    }
                    SortNine(samples);
                    dstRgba[at + channel] = ClampChannel(samples[4], srcRgba[at + 3]);
                }
            }
        }
    }

    /// <summary>
    /// Opens up the local contrast of one tightly packed, premultiplied RGBA8 picture — the clarity move — and
    /// writes the result into <paramref name="dstRgba"/>.
    /// <para>
    /// The picture is compared with a box-blurred copy of itself over a wide
    /// <c>2 * radiusPx + 1</c> window, and that difference is added back scaled by
    /// <paramref name="strength"/> and by a mid-tone weight: the weight follows the tone of the pixel, peaks at
    /// mid-gray and falls to zero at black and white. A wide blur separates texture from tone, so the detail
    /// inside stone, fabric, foliage or skin opens up while the overall exposure does not move; the mid-tone
    /// weight keeps the boost out of the highlights and shadows, where an unsharp mask would grow the bright and
    /// dark halos beside them. A flat area — every pixel the same color — produces a zero difference and comes
    /// back byte-identical. Alpha is copied through byte for byte and every color channel is clamped into 0–255
    /// and into the pixel's own alpha. Source and destination may be the same buffer.
    /// </para>
    /// </summary>
    /// <param name="srcRgba">The picture to open up, premultiplied RGBA8, at least <c>width * height * 4</c> bytes.</param>
    /// <param name="dstRgba">Where the result goes, at least <c>width * height * 4</c> bytes. May be the same
    /// buffer as <paramref name="srcRgba"/>.</param>
    /// <param name="width">Picture width in pixels, one or more.</param>
    /// <param name="height">Picture height in pixels, one or more.</param>
    /// <param name="strength">Local contrast strength, <see cref="MinStrength"/> through
    /// <see cref="MaxStrength"/>; zero returns the picture unchanged.</param>
    /// <param name="radiusPx">Blur radius in pixels, <see cref="MinRadiusPx"/> through
    /// <see cref="MaxRadiusPx"/>; the default width reaches the texture rather than the edge.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/>, <paramref name="height"/>,
    /// <paramref name="strength"/> or <paramref name="radiusPx"/> is outside its published range, or the picture
    /// exceeds the surface budget.</exception>
    /// <exception cref="ArgumentException">A buffer holds fewer than <c>width * height * 4</c> bytes.</exception>
    public static void ApplyClarityBoostRgba(
        ReadOnlySpan<byte> srcRgba,
        Span<byte> dstRgba,
        int width,
        int height,
        double strength = DefaultStrength,
        int radiusPx = DefaultClarityRadiusPx)
    {
        int byteCount = Prepare(srcRgba, dstRgba, width, height, nameof(srcRgba), nameof(dstRgba));
        ValidateStrength(strength);
        ValidateRadius(radiusPx);
        CopyThenEnhance(srcRgba, dstRgba, byteCount, width, height,
            radiusPx, threshold: 0, localContrast: true, gain: strength);
    }

    // --- Layer entry point ---

    /// <summary>
    /// Enhances one raster layer of <paramref name="doc"/> in the requested mode: reads its stored pixels, runs
    /// the matching filter over them and publishes the result as that layer's new asset in exactly one undoable
    /// step.
    /// <para>
    /// <paramref name="mode"/> is one of <see cref="UnsharpMode"/>, <see cref="DenoiseMode"/> and
    /// <see cref="ClarityMode"/>, matched case-insensitively. <paramref name="amount"/> is the sharpening amount
    /// for unsharp and the local-contrast strength for clarity; <paramref name="radiusPx"/> is the blur radius for
    /// both, and <paramref name="threshold"/> belongs to unsharp alone. Denoising has no dials — the neighborhood
    /// is fixed at three by three — so it reads none of them. A dial a mode does not read is not validated for
    /// that mode, which is what lets one call site pass the published defaults for all three modes.
    /// </para>
    /// <para>
    /// A group, an adjustment row, live text, a shape, a web scene, a layer with no stored pixels, a layer locked
    /// against pixel or transparency edits, and a document in the middle of a text draft are all refused with
    /// <see langword="null"/> and nothing written. When the filter would change no byte at all — a flat plate
    /// sharpened, a clean plate denoised or a flat color given clarity — the result reports
    /// <see cref="ImageEnhancementLayerResult.Changed"/> false and no history step is added.
    /// </para>
    /// </summary>
    /// <param name="doc">Document to edit.</param>
    /// <param name="layerId">The raster layer whose pixels are enhanced.</param>
    /// <param name="mode">One of the three mode tokens; see <see cref="Modes"/>.</param>
    /// <param name="amount">Sharpening amount for unsharp, local-contrast strength for clarity; ignored by denoise.</param>
    /// <param name="radiusPx">Blur radius for unsharp and clarity; ignored by denoise.</param>
    /// <param name="threshold">Detail threshold for unsharp; ignored by denoise and clarity.</param>
    /// <returns>What was published, or <see langword="null"/> when the layer or the document refused the edit, in
    /// which case nothing was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> or <paramref name="mode"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="mode"/> names none of the three enhancements.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A dial the requested mode reads is outside its published
    /// range or not a finite number.</exception>
    public static ImageEnhancementLayerResult? ApplyEnhancementToLayer(
        EditorDocument doc,
        Guid layerId,
        string mode,
        double amount = DefaultAmount,
        int radiusPx = DefaultUnsharpRadiusPx,
        int threshold = DefaultThreshold)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(mode);
        // The mode and the dials it reads are resolved before the layer is looked for, so a bad request is always
        // reported as a bad request rather than as a missing layer.
        if (!TryParseMode(mode, out string resolved))
            throw new ArgumentException($"'{mode}' is not an image enhancement; use {string.Join(", ", Modes)}.",
                nameof(mode));
        switch (resolved)
        {
            case UnsharpMode:
                ValidateAmount(amount);
                ValidateRadius(radiusPx);
                ValidateThreshold(threshold);
                break;
            case ClarityMode:
                // The clarity dial arrives as the amount parameter on this signature, so a refusal names that field.
                ValidateStrength(amount, nameof(amount));
                ValidateRadius(radiusPx);
                break;
            default:
                // Denoising is a fixed three-by-three median: it has no dial to refuse.
                break;
        }

        if (!TryReadEditableRaster(doc, layerId, out var stored)) return null;

        var source = Packed(stored);
        var enhanced = new Surface(source.Width, source.Height);
        switch (resolved)
        {
            case UnsharpMode:
                ApplyUnsharpMaskRgba(source.Pixels, enhanced.Pixels, source.Width, source.Height,
                    amount, radiusPx, threshold);
                break;
            case DenoiseMode:
                ApplyMedianDenoise3x3Rgba(source.Pixels, enhanced.Pixels, source.Width, source.Height);
                break;
            default:
                ApplyClarityBoostRgba(source.Pixels, enhanced.Pixels, source.Width, source.Height, amount, radiusPx);
                break;
        }

        int changed = CountChangedPixels(source.Pixels, enhanced.Pixels, source.Width, source.Height);
        // Nothing moved: the same asset stays in place and the history does not grow by a step that changed nothing.
        if (changed == 0)
            return new ImageEnhancementLayerResult(layerId, resolved, enhanced.Width, enhanced.Height, changed,
                Changed: false);

        bool written = false;
        var edit = doc.PrepareAutomation(draft => written = draft.ReplaceLayerImage(layerId, enhanced), OperationName);
        if (!written || !edit.Commit()) return null;
        return new ImageEnhancementLayerResult(layerId, resolved, enhanced.Width, enhanced.Height, changed,
            Changed: true);
    }

    // --- Buffer preparation ---

    /// <summary>
    /// Validates the grid and both buffers and returns the byte count the filters work over. The dimension checks
    /// also refuse a grid larger than the port's surface budget, so a caller cannot ask for an allocation no
    /// surface could hold.
    /// </summary>
    private static int Prepare(
        ReadOnlySpan<byte> source,
        Span<byte> destination,
        int width,
        int height,
        string sourceName,
        string destinationName)
    {
        if (width is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(width), width,
                $"The picture must be from 1 through {Limits.MaxSide} pixels wide.");
        if (height is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(height), height,
                $"The picture must be from 1 through {Limits.MaxSide} pixels tall.");
        long pixels = (long)width * height;
        if (pixels > Limits.MaxSurfacePixels)
            throw new ArgumentOutOfRangeException(nameof(width), width,
                $"A {width} x {height} picture exceeds the {Limits.MaxSurfacePixels}-pixel surface budget.");
        long bytes = pixels * 4;
        if (source.Length < bytes)
            throw new ArgumentException(
                $"The source holds {source.Length} bytes; {width} x {height} RGBA needs {bytes}.", sourceName);
        if (destination.Length < bytes)
            throw new ArgumentException(
                $"The destination holds {destination.Length} bytes; {width} x {height} RGBA needs {bytes}.",
                destinationName);
        return (int)bytes;
    }

    /// <summary>
    /// Copies the source over the destination — which hands every untouched byte, alpha included, straight
    /// through — and then runs the requested enhancement over the three color channels. The copy also makes the
    /// in-place case safe: a buffer passed as both source and destination was copied once before any neighborhood
    /// was read, so every sample comes from the picture as it arrived.
    /// </summary>
    private static void CopyThenEnhance(
        ReadOnlySpan<byte> source,
        Span<byte> destination,
        int byteCount,
        int width,
        int height,
        int radiusPx,
        int threshold,
        bool localContrast,
        double gain)
    {
        if (source.Overlaps(destination)) source = source.ToArray();
        source[..byteCount].CopyTo(destination);
        if (gain == 0) return;

        // Horizontal box sums fit a ushort: the widest accepted window is 129 samples of a byte. The vertical
        // running sum is the sum of those, which fits an int with room to spare. Both arrays are allocated once
        // for the whole picture and reused by all three channels.
        var horizontal = new ushort[width * height];
        var columnSums = new int[width];
        for (int channel = 0; channel < 3; channel++)
            EnhanceChannel(source, destination, width, height, channel, radiusPx, threshold, localContrast, gain,
                horizontal, columnSums);
    }

    /// <summary>
    /// Sharpens or opens up one color channel through a separable box blur. The blur is built with integer sums
    /// and a rolling window, so the whole picture costs four passes and a flat area reproduces its own value
    /// exactly. The per-pixel gain is the sharpening amount when the threshold clears the local difference, or
    /// the mid-tone-weighted strength for clarity.
    /// </summary>
    private static void EnhanceChannel(
        ReadOnlySpan<byte> source,
        Span<byte> destination,
        int width,
        int height,
        int channel,
        int radiusPx,
        int threshold,
        bool localContrast,
        double gain,
        ushort[] horizontal,
        int[] columnSums)
    {
        int window = radiusPx * 2 + 1;
        int lastX = width - 1, lastY = height - 1, stride = width * 4;

        // First pass: the horizontal box sum of every pixel, with the window clamped at both ends. Clamping is
        // what makes the frame border behave like the picture continues rather than like a hard edge.
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            int pixels = y * stride;
            int sum = 0;
            for (int offset = -radiusPx; offset <= radiusPx; offset++)
                sum += source[pixels + Math.Clamp(offset, 0, lastX) * 4 + channel];
            for (int x = 0; x < width; x++)
            {
                horizontal[row + x] = (ushort)sum;
                sum += source[pixels + Math.Clamp(x + radiusPx + 1, 0, lastX) * 4 + channel]
                    - source[pixels + Math.Clamp(x - radiusPx, 0, lastX) * 4 + channel];
            }
        }

        // Second pass: a vertical rolling sum over the horizontal sums, which is the box average of the two
        // passes divided by the window area.
        for (int x = 0; x < width; x++)
        {
            int sum = 0;
            for (int offset = -radiusPx; offset <= radiusPx; offset++)
                sum += horizontal[Math.Clamp(offset, 0, lastY) * width + x];
            columnSums[x] = sum;
        }

        double inverseArea = 1.0 / ((double)window * window);
        for (int y = 0; y < height; y++)
        {
            int leavingRow = Math.Clamp(y - radiusPx, 0, lastY) * width;
            int enteringRow = Math.Clamp(y + radiusPx + 1, 0, lastY) * width;
            int pixels = y * stride;
            for (int x = 0; x < width; x++)
            {
                int at = pixels + x * 4;
                double original = source[at + channel];
                double difference = original - columnSums[x] * inverseArea;
                double pixelGain = localContrast
                    ? gain * MidtoneWeight(LumaOf(source[at], source[at + 1], source[at + 2]))
                    : Math.Abs(difference) <= threshold ? 0 : gain;
                destination[at + channel] = ClampChannel(original + pixelGain * difference, source[at + 3]);
            }
            for (int x = 0; x < width; x++)
                columnSums[x] += horizontal[enteringRow + x] - horizontal[leavingRow + x];
        }
    }

    // --- Pixel arithmetic ---

    /// <summary>Rec. 601 luma of one premultiplied pixel, in 0–255 units.</summary>
    private static double LumaOf(byte red, byte green, byte blue) =>
        LumaRed * red + LumaGreen * green + LumaBlue * blue;

    /// <summary>
    /// The mid-tone weight clarity scales by: one at mid-gray and zero at pure black and pure white, with the
    /// square applied so the falloff is gentle through the middle and firm at both ends. It is what keeps a
    /// highlight from growing a bright halo and a shadow from growing a dark one.
    /// </summary>
    private static double MidtoneWeight(double luma)
    {
        double tone = 1 - Math.Abs(luma * 2 / 255 - 1);
        return tone * tone;
    }

    /// <summary>
    /// One 0–255 value rounded half away from zero and clamped into 0–255 and into the pixel's own alpha. The
    /// alpha clamp is the premultiplied invariant: a filter may brighten a pixel, never make it carry more color
    /// than its coverage allows.
    /// </summary>
    private static byte ClampChannel(double value, byte alpha)
    {
        int rounded = (int)(value + 0.5);
        if (rounded < 0) return 0;
        if (rounded > alpha) return alpha;
        return (byte)rounded;
    }

    /// <summary>
    /// An insertion sort over exactly nine samples. Nine elements are too few for a generic sort to beat the
    /// unrolled loop, and the fixed comparison order is part of why the filter is deterministic.
    /// </summary>
    private static void SortNine(Span<byte> samples)
    {
        for (int index = 1; index < 9; index++)
        {
            byte value = samples[index];
            int slot = index - 1;
            while (slot >= 0 && samples[slot] > value)
            {
                samples[slot + 1] = samples[slot];
                slot--;
            }
            samples[slot + 1] = value;
        }
    }

    /// <summary>How many pixels differ in any of their four bytes between two packed grids of the same size.</summary>
    private static int CountChangedPixels(
        ReadOnlySpan<byte> before, ReadOnlySpan<byte> after, int width, int height)
    {
        int changed = 0;
        for (int index = 0, count = width * height; index < count; index++)
        {
            int at = index * 4;
            if (before[at] != after[at] || before[at + 1] != after[at + 1]
                || before[at + 2] != after[at + 2] || before[at + 3] != after[at + 3]) changed++;
        }
        return changed;
    }

    // --- Dial validation: each refuses its own published range rather than clamping behind the caller's back ---

    private static void ValidateAmount(double amount, string name = "amount")
    {
        if (!double.IsFinite(amount) || amount is < MinAmount or > MaxAmount)
            throw new ArgumentOutOfRangeException(name, amount,
                $"The amount must be a finite number from {MinAmount} through {MaxAmount}.");
    }

    private static void ValidateStrength(double strength, string name = "strength")
    {
        if (!double.IsFinite(strength) || strength is < MinStrength or > MaxStrength)
            throw new ArgumentOutOfRangeException(name, strength,
                $"The strength must be a finite number from {MinStrength} through {MaxStrength}.");
    }

    private static void ValidateRadius(int radiusPx, string name = "radiusPx")
    {
        if (radiusPx is < MinRadiusPx or > MaxRadiusPx)
            throw new ArgumentOutOfRangeException(name, radiusPx,
                $"The radius must be from {MinRadiusPx} through {MaxRadiusPx} pixels.");
    }

    private static void ValidateThreshold(int threshold, string name = "threshold")
    {
        if (threshold is < MinThreshold or > MaxThreshold)
            throw new ArgumentOutOfRangeException(name, threshold,
                $"The threshold must be from {MinThreshold} through {MaxThreshold} levels.");
    }

    // --- Layer access ---

    /// <summary>
    /// Resolves a layer this library may rewrite in place and hands back its pixels. A folder, an adjustment row,
    /// a live text or shape record and a web scene are refused rather than baked, because rewriting their pixels
    /// would silently retire the editable content that authored them; a layer locked against pixel or transparency
    /// edits is refused by the document's own rules, which this checks up front so a refusal never leaves a
    /// half-built automation draft behind.
    /// </summary>
    private static bool TryReadEditableRaster(EditorDocument doc, Guid layerId, out Surface source)
    {
        source = null!;
        if (doc.ActiveTextDraft is not null) return false;
        var layer = doc.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId);
        if (layer is null || layer.IsGroupOrFalse || layer.Adjustment is not null || layer.Text is not null
            || layer.Shape is not null || layer.WebScene is not null || layer.ImageFile is null) return false;
        if (!doc.Snapshot.Images.TryGetValue(layerId, out var image) || image is null) return false;
        if (!doc.CanEditLayer(layerId, LayerLocks.Pixels | LayerLocks.Transparency)) return false;
        source = image;
        return true;
    }

    /// <summary>
    /// The same grid with rows packed to <c>width * 4</c> bytes. Every surface the port decodes or generates is
    /// already packed, so this hands back the original object; a padded grid is copied once rather than enhanced
    /// row by row.
    /// </summary>
    private static Surface Packed(Surface surface)
    {
        if (surface.Stride == surface.Width * 4) return surface;
        var packed = new Surface(surface.Width, surface.Height);
        for (int y = 0; y < surface.Height; y++)
            surface.Pixels.AsSpan(y * surface.Stride, surface.Width * 4).CopyTo(packed.Pixels.AsSpan(y * packed.Stride));
        return packed;
    }
}
