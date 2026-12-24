using System.Globalization;

namespace Compositor.Core;

/// <summary>
/// One color of an extracted palette: the sRGB color, the share of the analyzed pixel weight it
/// owns, and its <c>#RRGGBB</c> spelling.
/// </summary>
/// <param name="Color">The quantized sRGB color with straight alpha. An extracted swatch is always
/// opaque: a translucent source pixel is un-premultiplied and contributes its own color, not the
/// plate it happened to sit on.</param>
/// <param name="Share">Fraction of the analyzed pixel weight this color owns, 0–1. The shares of a
/// palette sum to one; they are the weights the palette was sorted by.</param>
public sealed record PaletteSwatch(ColorRgba Color, double Share)
{
    /// <summary>The color as uppercase <c>#RRGGBB</c>, ready to paste into a subtitle, a box or a light.</summary>
    public string Hex => PaletteHarmonyLibrary.HexOf(Color);
}

/// <summary>
/// What <see cref="PaletteHarmonyLibrary.ExtractPalette"/> read out of one surface: the dominant
/// colors ordered by how much of the picture they own, the complementary accent that opposes the
/// dominant one, the two triadic accents that complete its harmony, and the text color with the
/// highest contrast against the picture's average tone.
/// <para>
/// Every color is straight sRGB in 0–1 with its own <c>#RRGGBB</c> spelling, and every one of them is
/// quantized to the 8-bit value its hex names, so a caller that paints with <see cref="PaletteSwatch.Hex"/>
/// paints the exact color the palette reported. <see cref="PaletteResult.Empty"/> is the answer for a
/// surface with no visible pixels: no swatches, a white accent and white text, never a null palette.
/// </para>
/// </summary>
/// <param name="Swatches">Extracted colors, highest share first. A flat picture yields one swatch, not
/// a list padded with duplicates: only colors that own visible pixels are reported.</param>
/// <param name="ComplementaryAccent">The accent 180 degrees of hue away from the dominant swatch,
/// normalized so it stays chromatic and light enough to read as an accent. For an achromatic picture
/// there is no hue to oppose, so this is the opposite end of the value scale instead.</param>
/// <param name="TriadicAccents">The two accents 120 and 240 degrees of hue away from the dominant
/// swatch, in that order. Empty for an achromatic picture, where a triadic harmony does not exist.</param>
/// <param name="RecommendedTextColor">Pure white or near-black, whichever has the higher WCAG contrast
/// against the palette's share-weighted average tone.</param>
public sealed record PaletteResult(
    IReadOnlyList<PaletteSwatch> Swatches,
    ColorRgba ComplementaryAccent,
    IReadOnlyList<ColorRgba> TriadicAccents,
    ColorRgba RecommendedTextColor)
{
    /// <summary>The complementary accent as uppercase <c>#RRGGBB</c>.</summary>
    public string ComplementaryAccentHex => PaletteHarmonyLibrary.HexOf(ComplementaryAccent);

    /// <summary>The triadic accents as uppercase <c>#RRGGBB</c>, in the same order as the accents.</summary>
    public IReadOnlyList<string> TriadicAccentHexes =>
        [.. TriadicAccents.Select(PaletteHarmonyLibrary.HexOf)];

    /// <summary>The recommended text color as uppercase <c>#RRGGBB</c>.</summary>
    public string RecommendedTextColorHex => PaletteHarmonyLibrary.HexOf(RecommendedTextColor);

    /// <summary>The palette of a surface with no visible pixels: no swatches, white accent and text.</summary>
    public static PaletteResult Empty { get; } = new([], new ColorRgba(1, 1, 1), [], new ColorRgba(1, 1, 1));
}

/// <summary>
/// What <see cref="PaletteHarmonyLibrary.ApplyPaletteSwatchBar"/> published: the layer it created,
/// the exclusive window that layer is clipped to, and the palette the bar shows.
/// </summary>
/// <param name="LayerId">The new swatch-bar layer.</param>
/// <param name="StartFrame">First frame the bar is visible on, inclusive.</param>
/// <param name="EndFrame">Frame the bar stops before, exclusive.</param>
/// <param name="Palette">The palette extracted from the source layer; the bar shows exactly these colors.</param>
public sealed record PaletteSwatchBarResult(Guid LayerId, int StartFrame, int EndFrame, PaletteResult Palette);

/// <summary>
/// A pure C# color-harmony engine: it reads the dominant colors out of a surface, derives the
/// complementary, triadic and contrast-text colors that belong to them, and can turn the result into
/// a ready-made cinematic swatch bar at the bottom of the frame.
/// <para>
/// <see cref="ExtractPalette"/> builds a 5-bit-per-channel histogram of the visible pixels — each bin
/// remembers the exact weighted mean of the colors that fell into it, not the bin center — and then
/// refines it with weighted K-Means in sRGB: centers are seeded deterministically by the heaviest
/// remaining color times its distance to the nearest center, Lloyd iterations follow until the centers
/// settle, and the surviving clusters come back sorted by share. Sampling is a fixed stride once a
/// surface is larger than <see cref="MaximumSamples"/> pixels, so a 200-megapixel plate costs the same
/// deterministic scan as a thumbnail and always reports the same palette. Translucent pixels are
/// un-premultiplied and weighted by their alpha, so a soft edge contributes its color instead of the
/// transparent black behind it.
/// </para>
/// <para>
/// The harmony follows the dominant swatch. A chromatic dominant rotates 180 degrees in HSL for
/// <see cref="PaletteResult.ComplementaryAccent"/> and a third and two thirds of a turn for
/// <see cref="PaletteResult.TriadicAccents"/>; saturation and lightness are normalized into the
/// accent band so the result is usable as a subtitle highlight, a callout box or a light, and never a
/// muddy near-black. An achromatic picture has no hue to oppose, so its accent is the opposite end of
/// the value scale and its triadic list is empty. <see cref="PaletteResult.RecommendedTextColor"/> is
/// chosen by WCAG contrast against the share-weighted average tone: white on a dark picture, near-black
/// on a light one, with a guaranteed contrast of at least 4.5:1 on either side of the switch.
/// </para>
/// <para>
/// <see cref="ApplyPaletteSwatchBar"/> renders those swatches as one polished overlay — a translucent
/// slate plate with anti-aliased rounded corners and evenly spaced color chips — placed at the bottom of the
/// canvas and clipped strictly to <c>[startFrame, endFrame)</c> through
/// <see cref="EditorDocument.SetAnimationClip"/>. The whole call is one
/// <see cref="EditorDocument.PrepareAutomation"/> step: the layer, its pixels, the timeline and its
/// clip publish together, one <c>Undo()</c> takes them all away again, and because the bar is static
/// inside its clip and carries no keys at all, no frame before or after the window can change.
/// </para>
/// <para>
/// Arguments are validated instead of repaired. A null surface, a color count outside
/// <see cref="MinimumColorCount"/>–<see cref="MaximumColorCount"/>, a null document or an illegal
/// window throws or is refused; a layer that does not exist, is not a raster layer or has no visible
/// pixels is refused with <see langword="null"/>, and a canvas that cannot hold one more surface
/// inside <see cref="Limits.MaxSurfacePixels"/>, the document pixel budget or
/// <see cref="Limits.MaxLayers"/> is refused the same way. A refusal leaves the document untouched.
/// </para>
/// </summary>
public static class PaletteHarmonyLibrary
{
    /// <summary>Colors extracted when the caller names no other count.</summary>
    public const int DefaultColorCount = 5;

    /// <summary>Fewest colors a palette can be asked for.</summary>
    public const int MinimumColorCount = 1;

    /// <summary>Most colors a palette can be asked for; past this a "dominant" color stops being dominant.</summary>
    public const int MaximumColorCount = 8;

    /// <summary>Prefix every generated swatch-bar layer name shares, so a caller can find them again.</summary>
    public const string LayerNamePrefix = "Palette_SwatchBar";

    /// <summary>Shortest clip a swatch bar is authored on; a one-frame bar cannot be sought or held.</summary>
    public const int MinimumClipFrames = 2;

    /// <summary>Frames per second assumed while a document has no timeline yet.</summary>
    private const int DefaultFramesPerSecond = 30;

    /// <summary>Timeline length assumed while a document has no timeline yet.</summary>
    private const int DefaultTimelineFrames = 180;

    /// <summary>Bits per channel in the extraction histogram; 5 gives 32 levels and 32768 bins.</summary>
    private const int QuantizationBits = 5;

    /// <summary>Pixels the histogram samples before it switches to a fixed stride.</summary>
    private const int MaximumSamples = 400_000;

    /// <summary>Most Lloyd iterations the K-Means refinement runs before it accepts the centers.</summary>
    private const int MaximumIterations = 16;

    /// <summary>Squared center movement, in 0–1 channel units, under which the refinement has settled.</summary>
    private const double ConvergenceSquaredDistance = 1e-7;

    /// <summary>Half of the one-pixel anti-aliased band every swatch-bar edge is spread across.</summary>
    private const double AntiAliasHalfPixels = 0.5;

    /// <summary>Saturation under which a color is treated as achromatic and has no hue to rotate.</summary>
    private const double AchromaticSaturation = 0.08;

    /// <summary>Lowest saturation an accent is lifted to, so it reads as an accent and not as a tint.</summary>
    private const double AccentSaturationFloor = 0.60;

    /// <summary>Darkest lightness an accent is lifted to, so it is visible on a dark plate.</summary>
    private const double AccentLightnessFloor = 0.42;

    /// <summary>Lightest lightness an accent is kept under, so it is visible on a bright plate.</summary>
    private const double AccentLightnessCeiling = 0.68;

    /// <summary>The high-contrast text color used over a dark picture.</summary>
    private static readonly ColorRgba LightText = new(1, 1, 1);

    /// <summary>The high-contrast text color used over a light picture, <c>#111111</c>.</summary>
    private static readonly ColorRgba DarkText = new(17 / 255.0, 17 / 255.0, 17 / 255.0);

    /// <summary>Bar width as a fraction of the canvas width.</summary>
    private const double BarWidthShare = 0.86;

    /// <summary>Bar height as a fraction of the shorter canvas side.</summary>
    private const double BarHeightShare = 0.10;

    /// <summary>Smallest bar height in pixels, so the chips stay readable on a thumbnail.</summary>
    private const int MinimumBarHeight = 16;

    /// <summary>Largest bar height in pixels, so a 4K frame gets a band and not a banner.</summary>
    private const int MaximumBarHeight = 200;

    /// <summary>Distance the bar is lifted off the bottom edge, as a fraction of the canvas height.</summary>
    private const double BarBottomMarginShare = 0.035;

    /// <summary>Panel corner radius as a fraction of the bar height.</summary>
    private const double PanelCornerShare = 0.28;

    /// <summary>Alpha the slate plate starts at on its top edge.</summary>
    private const double PanelTopAlpha = 0.72;

    /// <summary>Alpha the slate plate fades to on its bottom edge.</summary>
    private const double PanelBottomAlpha = 0.58;

    /// <summary>Width of the plate's inner hairline, in pixels.</summary>
    private const double HairlinePixels = 1.0;

    /// <summary>Alpha of the plate's inner hairline.</summary>
    private const double HairlineAlpha = 0.10;

    /// <summary>Chip padding inside the plate, as a fraction of the bar height.</summary>
    private const double ChipPaddingShare = 0.16;

    /// <summary>Gap between chips, as a fraction of the chip padding.</summary>
    private const double ChipGapShare = 0.55;

    /// <summary>Chip corner radius as a fraction of the chip's shorter side.</summary>
    private const double ChipCornerShare = 0.28;

    /// <summary>Width of the light keyline drawn just inside every chip, in pixels.</summary>
    private const double ChipKeylinePixels = 1.0;

    /// <summary>
    /// Alpha of the chip keyline. It is what keeps a near-black swatch from disappearing into the
    /// slate plate, so a dark palette still reads as separate color cards.
    /// </summary>
    private const double ChipKeylineAlpha = 0.22;

    /// <summary>Slate the plate is drawn in, so the chips read over any plate.</summary>
    private static readonly ColorRgba PanelColor = new(0.040, 0.050, 0.070);

    // --- Extraction ---

    /// <summary>
    /// Extracts the dominant colors of <paramref name="surface"/>, orders them by share and derives
    /// the complementary, triadic and recommended-text colors from them.
    /// </summary>
    /// <param name="surface">The pixels to analyze. Translucent pixels are un-premultiplied and
    /// weighted by their alpha; fully transparent pixels are skipped.</param>
    /// <param name="colorCount">How many colors to look for, <see cref="MinimumColorCount"/> through
    /// <see cref="MaximumColorCount"/>. A surface with fewer distinct colors reports fewer swatches.</param>
    /// <returns>The palette, never a null one. A surface with no visible pixels yields
    /// <see cref="PaletteResult.Empty"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="surface"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="colorCount"/> is outside
    /// <see cref="MinimumColorCount"/>–<see cref="MaximumColorCount"/>.</exception>
    public static PaletteResult ExtractPalette(Surface surface, int colorCount = DefaultColorCount)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ValidateColorCount(colorCount);

        var bins = Histogram(surface);
        if (bins.Count == 0) return PaletteResult.Empty;
        var swatches = Cluster(bins, Math.Min(colorCount, bins.Count));
        if (swatches.Count == 0) return PaletteResult.Empty;

        var dominant = swatches[0].Color;
        return new PaletteResult(
            swatches,
            ComplementaryAccent(dominant),
            TriadicAccents(dominant),
            RecommendedTextColor(swatches));
    }

    /// <summary>
    /// Extracts the palette of one raster layer of <paramref name="doc"/>, so a caller can grade a
    /// caption against the layer it will actually sit on rather than against the white canvas.
    /// </summary>
    /// <param name="doc">Document that owns the layer.</param>
    /// <param name="sourceLayerId">A raster layer whose pixels are stored in the document.</param>
    /// <param name="colorCount">How many colors to look for, <see cref="MinimumColorCount"/> through
    /// <see cref="MaximumColorCount"/>.</param>
    /// <returns>The palette, or <see langword="null"/> when the layer does not exist, is a group or an
    /// adjustment with no stored pixels, or is not part of the document's image store.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="colorCount"/> is outside
    /// <see cref="MinimumColorCount"/>–<see cref="MaximumColorCount"/>.</exception>
    public static PaletteResult? ExtractLayerPalette(EditorDocument doc, Guid sourceLayerId,
        int colorCount = DefaultColorCount)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ValidateColorCount(colorCount);
        if (!TryFindRasterLayer(doc, sourceLayerId, out var surface)) return null;
        return ExtractPalette(surface, colorCount);
    }

    /// <summary>
    /// Renders the palette of <paramref name="sourceLayerId"/> as one polished swatch bar at the
    /// bottom of the frame, clipped strictly to <c>[startFrame, endFrame)</c>, as a single undoable step.
    /// </summary>
    /// <param name="doc">Document to edit; the layer, its pixels, the timeline and its clip land on
    /// one undo step.</param>
    /// <param name="sourceLayerId">Raster layer the palette is extracted from.</param>
    /// <param name="startFrame">First frame the bar is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must hold at least <see cref="MinimumClipFrames"/> frames and stay inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <returns>What was published, or <see langword="null"/> when the layer carries no visible pixels,
    /// the window is illegal, or the canvas cannot hold another surface inside its budget — in which
    /// case nothing was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is <see langword="null"/>.</exception>
    public static PaletteSwatchBarResult? ApplyPaletteSwatchBar(EditorDocument doc, Guid sourceLayerId,
        int startFrame, int endFrame)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame)) return null;
        if (ExtractLayerPalette(doc, sourceLayerId) is not { Swatches.Count: > 0 } palette) return null;

        int canvasWidth = Math.Max(1, doc.Snapshot.Manifest.Width);
        int canvasHeight = Math.Max(1, doc.Snapshot.Manifest.Height);
        var (barWidth, barHeight) = BarSize(canvasWidth, canvasHeight);
        if (!CanAllocate(doc, barWidth, barHeight)) return null;

        var surface = SwatchBarSurface(palette, barWidth, barHeight);
        var placement = BarPlacement(canvasWidth, canvasHeight, barWidth, barHeight);

        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            var timeline = draft.Snapshot.Manifest.Timeline;
            int fps = timeline?.FramesPerSecond ?? DefaultFramesPerSecond;
            int duration = Math.Max(timeline?.DurationFrames ?? DefaultTimelineFrames, endFrame);
            ok &= draft.SetAnimationSettings(duration, fps, timeline?.Loop ?? true);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            created = draft.ImportImage(surface, LayerNamePrefix);
            created.Transform = placement;
            ok &= draft.SetAnimationClip(created.Id, startFrame, endFrame);
        }, LayerNamePrefix);

        return ok && created is not null && edit.Commit()
            ? new PaletteSwatchBarResult(created.Id, startFrame, endFrame, palette)
            : null;
    }

    /// <summary>
    /// The uppercase <c>#RRGGBB</c> spelling of a straight sRGB color, rounded to the byte each
    /// channel is painted with.
    /// </summary>
    /// <param name="color">The color to spell; channels outside 0–1 clamp, alpha is ignored.</param>
    public static string HexOf(ColorRgba color) => "#"
        + ByteOf(color.Red).ToString("X2", CultureInfo.InvariantCulture)
        + ByteOf(color.Green).ToString("X2", CultureInfo.InvariantCulture)
        + ByteOf(color.Blue).ToString("X2", CultureInfo.InvariantCulture);

    /// <summary>True when the layer exists, is not a group, and owns stored pixels.</summary>
    private static bool TryFindRasterLayer(EditorDocument doc, Guid sourceLayerId, out Surface surface)
    {
        surface = null!;
        if (doc.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == sourceLayerId) is not { } layer
            || layer.IsGroupOrFalse || layer.ImageFile is null
            || !doc.Snapshot.Images.TryGetValue(sourceLayerId, out var stored))
            return false;
        surface = stored;
        return true;
    }

    /// <summary>Refuses a color count outside the advertised band before any pixel is read.</summary>
    private static void ValidateColorCount(int colorCount)
    {
        if (colorCount is < MinimumColorCount or > MaximumColorCount)
            throw new ArgumentOutOfRangeException(nameof(colorCount), colorCount,
                $"colorCount must be from {MinimumColorCount} to {MaximumColorCount}.");
    }

    // --- Histogram and weighted K-Means ---

    /// <summary>
    /// One quantized color bucket: the total pixel weight that landed in it and the weighted mean of
    /// the exact colors, which is what lets a flat picture report its own color and not a bin center.
    /// </summary>
    private sealed class ColorBin
    {
        /// <summary>Packed 5-bit channel levels, used only to keep ties in a deterministic order.</summary>
        public int Key;

        /// <summary>Summed pixel weight, alpha-normalized.</summary>
        public double Weight;

        /// <summary>Weighted sums of the un-premultiplied channels, 0–255.</summary>
        public double Red;
        public double Green;
        public double Blue;
    }

    /// <summary>
    /// Builds the color histogram with one deterministic stride over the surface. A surface larger
    /// than <see cref="MaximumSamples"/> pixels is read at a regular step, so the scan stays bounded
    /// while covering the whole picture.
    /// </summary>
    private static List<ColorBin> Histogram(Surface surface)
    {
        var histogram = new Dictionary<int, ColorBin>();
        int levels = 1 << QuantizationBits;
        int shift = 8 - QuantizationBits;
        long area = (long)surface.Width * surface.Height;
        int step = (int)Math.Max(1, Math.Ceiling(Math.Sqrt(area / (double)MaximumSamples)));
        byte[] pixels = surface.Pixels;

        for (int y = 0; y < surface.Height; y += step)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < surface.Width; x += step)
            {
                int at = row + x * 4;
                int alpha = pixels[at + 3];
                if (alpha == 0) continue;

                // The surface is premultiplied. Recover the color the pixel actually has so a soft
                // edge contributes its own hue instead of fading toward transparent black.
                double red = alpha == 255 ? pixels[at] : pixels[at] * 255.0 / alpha;
                double green = alpha == 255 ? pixels[at + 1] : pixels[at + 1] * 255.0 / alpha;
                double blue = alpha == 255 ? pixels[at + 2] : pixels[at + 2] * 255.0 / alpha;
                red = Math.Clamp(red, 0, 255);
                green = Math.Clamp(green, 0, 255);
                blue = Math.Clamp(blue, 0, 255);

                int redLevel = Math.Min(levels - 1, (int)red >> shift);
                int greenLevel = Math.Min(levels - 1, (int)green >> shift);
                int blueLevel = Math.Min(levels - 1, (int)blue >> shift);
                int key = (redLevel << (QuantizationBits * 2)) | (greenLevel << QuantizationBits) | blueLevel;
                if (!histogram.TryGetValue(key, out var bin))
                {
                    bin = new ColorBin { Key = key };
                    histogram[key] = bin;
                }

                double weight = alpha / 255.0;
                bin.Weight += weight;
                bin.Red += red * weight;
                bin.Green += green * weight;
                bin.Blue += blue * weight;
            }
        }

        var bins = new List<ColorBin>(histogram.Count);
        foreach (var key in histogram.Keys.Order())
        {
            var bin = histogram[key];
            if (bin.Weight <= 0) continue;
            bin.Red /= bin.Weight;
            bin.Green /= bin.Weight;
            bin.Blue /= bin.Weight;
            bins.Add(bin);
        }
        return bins;
    }

    /// <summary>
    /// Weighted K-Means in sRGB. Centers are seeded deterministically — the heaviest color first, then
    /// the color that is furthest from every center already chosen, scaled by its weight — and refined
    /// by Lloyd iterations until the centers stop moving. Clusters that end up with no pixels are
    /// dropped rather than padded with duplicates.
    /// </summary>
    private static List<PaletteSwatch> Cluster(IReadOnlyList<ColorBin> bins, int colorCount)
    {
        int count = bins.Count;
        var red = new double[count];
        var green = new double[count];
        var blue = new double[count];
        var weight = new double[count];
        for (int index = 0; index < count; index++)
        {
            red[index] = bins[index].Red / 255.0;
            green[index] = bins[index].Green / 255.0;
            blue[index] = bins[index].Blue / 255.0;
            weight[index] = bins[index].Weight;
        }

        int[] order = [.. Enumerable.Range(0, count)
            .OrderByDescending(index => weight[index])
            .ThenBy(index => bins[index].Key)];
        var centers = new double[colorCount, 3];
        centers[0, 0] = red[order[0]];
        centers[0, 1] = green[order[0]];
        centers[0, 2] = blue[order[0]];
        int seeded = 1;
        while (seeded < colorCount)
        {
            int best = -1;
            double bestScore = -1;
            foreach (int index in order)
            {
                double distance = NearestSquaredDistance(centers, seeded, red[index], green[index], blue[index]);
                double score = distance * weight[index];
                if (score <= bestScore) continue;
                bestScore = score;
                best = index;
            }
            if (best < 0 || bestScore <= 0) break;
            centers[seeded, 0] = red[best];
            centers[seeded, 1] = green[best];
            centers[seeded, 2] = blue[best];
            seeded++;
        }
        colorCount = seeded;

        var sums = new double[colorCount, 4];
        for (int iteration = 0; iteration < MaximumIterations; iteration++)
        {
            Array.Clear(sums);
            for (int index = 0; index < count; index++)
            {
                int nearest = NearestCenter(centers, colorCount, red[index], green[index], blue[index]);
                sums[nearest, 0] += red[index] * weight[index];
                sums[nearest, 1] += green[index] * weight[index];
                sums[nearest, 2] += blue[index] * weight[index];
                sums[nearest, 3] += weight[index];
            }

            bool moved = false;
            for (int center = 0; center < colorCount; center++)
            {
                if (sums[center, 3] <= 0) continue;
                double nextRed = sums[center, 0] / sums[center, 3];
                double nextGreen = sums[center, 1] / sums[center, 3];
                double nextBlue = sums[center, 2] / sums[center, 3];
                double deltaRed = nextRed - centers[center, 0];
                double deltaGreen = nextGreen - centers[center, 1];
                double deltaBlue = nextBlue - centers[center, 2];
                if (deltaRed * deltaRed + deltaGreen * deltaGreen + deltaBlue * deltaBlue > ConvergenceSquaredDistance)
                    moved = true;
                centers[center, 0] = nextRed;
                centers[center, 1] = nextGreen;
                centers[center, 2] = nextBlue;
            }
            if (!moved) break;
        }

        // One more pass over the settled centers, so the reported shares describe the final clusters.
        var finalWeight = new double[colorCount];
        for (int index = 0; index < count; index++)
        {
            int nearest = NearestCenter(centers, colorCount, red[index], green[index], blue[index]);
            finalWeight[nearest] += weight[index];
        }

        double total = 0;
        for (int center = 0; center < colorCount; center++) total += finalWeight[center];
        if (total <= 0) return [];

        var swatches = new List<PaletteSwatch>(colorCount);
        for (int center = 0; center < colorCount; center++)
        {
            if (finalWeight[center] <= 0) continue;
            var color = Quantized(centers[center, 0], centers[center, 1], centers[center, 2]);
            swatches.Add(new PaletteSwatch(color, finalWeight[center] / total));
        }
        swatches.Sort(CompareSwatches);
        return swatches;
    }

    /// <summary>Share descending, then hex ascending, which keeps ties deterministic across calls.</summary>
    private static int CompareSwatches(PaletteSwatch left, PaletteSwatch right)
    {
        int byShare = right.Share.CompareTo(left.Share);
        return byShare != 0 ? byShare : string.CompareOrdinal(left.Hex, right.Hex);
    }

    /// <summary>Squared distance from one color to the nearest of the first <paramref name="centers"/> centers.</summary>
    private static double NearestSquaredDistance(double[,] centers, int centerCount, double red, double green, double blue)
    {
        double nearest = double.MaxValue;
        for (int center = 0; center < centerCount; center++)
        {
            double deltaRed = red - centers[center, 0];
            double deltaGreen = green - centers[center, 1];
            double deltaBlue = blue - centers[center, 2];
            double distance = deltaRed * deltaRed + deltaGreen * deltaGreen + deltaBlue * deltaBlue;
            if (distance < nearest) nearest = distance;
        }
        return nearest;
    }

    /// <summary>The nearest center, with the lower index winning a tie so ties stay deterministic.</summary>
    private static int NearestCenter(double[,] centers, int centerCount, double red, double green, double blue)
    {
        int nearest = 0;
        double nearestDistance = double.MaxValue;
        for (int center = 0; center < centerCount; center++)
        {
            double deltaRed = red - centers[center, 0];
            double deltaGreen = green - centers[center, 1];
            double deltaBlue = blue - centers[center, 2];
            double distance = deltaRed * deltaRed + deltaGreen * deltaGreen + deltaBlue * deltaBlue;
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearest = center;
            }
        }
        return nearest;
    }

    // --- Harmony ---

    /// <summary>
    /// The accent opposite the dominant color. A chromatic color rotates half a turn in HSL and is
    /// lifted into the accent band; an achromatic one has no hue to oppose, so the opposite end of the
    /// value scale is used and stays a readable neutral.
    /// </summary>
    private static ColorRgba ComplementaryAccent(ColorRgba dominant)
    {
        var (hue, saturation, lightness) = ToHsl(dominant);
        if (saturation < AchromaticSaturation)
            return lightness < 0.5 ? LightText : DarkText;
        return FromHsl(hue + 0.5, saturation, lightness);
    }

    /// <summary>
    /// The two accents a third and two thirds of a turn from the dominant color, normalized into the
    /// same accent band. Empty for an achromatic color, whose triadic harmony does not exist.
    /// </summary>
    private static IReadOnlyList<ColorRgba> TriadicAccents(ColorRgba dominant)
    {
        var (hue, saturation, lightness) = ToHsl(dominant);
        if (saturation < AchromaticSaturation) return [];
        return
        [
            FromHsl(hue + 1.0 / 3.0, saturation, lightness),
            FromHsl(hue + 2.0 / 3.0, saturation, lightness),
        ];
    }

    /// <summary>
    /// White or near-black, whichever is further from the palette's share-weighted average tone in
    /// WCAG contrast. The switch sits where the two contrasts cross, so the answer is never below
    /// about 4.5:1.
    /// </summary>
    private static ColorRgba RecommendedTextColor(IReadOnlyList<PaletteSwatch> swatches)
    {
        double red = 0, green = 0, blue = 0;
        foreach (var swatch in swatches)
        {
            red += swatch.Color.Red * swatch.Share;
            green += swatch.Color.Green * swatch.Share;
            blue += swatch.Color.Blue * swatch.Share;
        }
        double luminance = RelativeLuminance(red, green, blue);
        double onWhite = ContrastRatio(luminance, 1.0);
        double onDark = ContrastRatio(luminance, RelativeLuminance(DarkText.Red, DarkText.Green, DarkText.Blue));
        return onWhite >= onDark ? LightText : DarkText;
    }

    /// <summary>WCAG 2 relative luminance of a straight sRGB color.</summary>
    private static double RelativeLuminance(double red, double green, double blue) =>
        0.2126 * Linearize(red) + 0.7152 * Linearize(green) + 0.0722 * Linearize(blue);

    /// <summary>WCAG contrast ratio between two relative luminances.</summary>
    private static double ContrastRatio(double first, double second) =>
        (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);

    /// <summary>The sRGB transfer function, inverted: one gamma-encoded channel to linear light.</summary>
    private static double Linearize(double channel)
    {
        double value = Math.Clamp(channel, 0, 1);
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    /// <summary>An accent from a hue in turns and the dominant color's saturation and lightness.</summary>
    private static ColorRgba FromHsl(double hue, double saturation, double lightness)
    {
        double normalizedSaturation = Math.Clamp(Math.Max(saturation, AccentSaturationFloor), 0, 1);
        double normalizedLightness = Math.Clamp(lightness, AccentLightnessFloor, AccentLightnessCeiling);
        var (red, green, blue) = HslToRgb(hue, normalizedSaturation, normalizedLightness);
        return Quantized(red, green, blue);
    }

    /// <summary>Straight sRGB to HSL, all three in 0–1 with the hue in turns.</summary>
    private static (double Hue, double Saturation, double Lightness) ToHsl(ColorRgba color)
    {
        double red = Math.Clamp(color.Red, 0, 1);
        double green = Math.Clamp(color.Green, 0, 1);
        double blue = Math.Clamp(color.Blue, 0, 1);
        double maximum = Math.Max(red, Math.Max(green, blue));
        double minimum = Math.Min(red, Math.Min(green, blue));
        double lightness = (maximum + minimum) / 2;
        double delta = maximum - minimum;
        if (delta <= 1e-12) return (0, 0, lightness);

        double saturation = lightness > 0.5 ? delta / (2 - maximum - minimum) : delta / (maximum + minimum);
        double hue = maximum == red ? (green - blue) / delta + (green < blue ? 6 : 0)
            : maximum == green ? (blue - red) / delta + 2
            : (red - green) / delta + 4;
        return (hue / 6, saturation, lightness);
    }

    /// <summary>HSL with the hue in turns back to straight sRGB.</summary>
    private static (double Red, double Green, double Blue) HslToRgb(double hue, double saturation, double lightness)
    {
        double wrapped = Wrap(hue);
        if (saturation <= 0) return (lightness, lightness, lightness);
        double chroma = (1 - Math.Abs(2 * lightness - 1)) * saturation;
        double second = chroma * (1 - Math.Abs(wrapped * 6 % 2 - 1));
        double match = lightness - chroma / 2;
        double sector = wrapped * 6;
        (double Red, double Green, double Blue) channels = sector switch
        {
            < 1 => (chroma, second, 0),
            < 2 => (second, chroma, 0),
            < 3 => (0, chroma, second),
            < 4 => (0, second, chroma),
            < 5 => (second, 0, chroma),
            _ => (chroma, 0, second),
        };
        return (channels.Red + match, channels.Green + match, channels.Blue + match);
    }

    /// <summary>A hue in turns wrapped into <c>[0, 1)</c>.</summary>
    private static double Wrap(double hue)
    {
        double wrapped = hue % 1.0;
        return wrapped < 0 ? wrapped + 1 : wrapped;
    }

    // --- Quantization helpers ---

    /// <summary>An 8-bit quantized opaque color, so its channels and its hex spelling always agree.</summary>
    private static ColorRgba Quantized(double red, double green, double blue) =>
        new(ByteOf(red) / 255.0, ByteOf(green) / 255.0, ByteOf(blue) / 255.0);

    /// <summary>One straight channel rounded to the byte it is painted with.</summary>
    private static byte ByteOf(double channel) => (byte)Math.Clamp(
        (int)Math.Round(Math.Clamp(channel, 0, 1) * 255.0, MidpointRounding.AwayFromZero), 0, 255);

    /// <summary>One premultiplied channel byte, never above the pixel's own alpha.</summary>
    private static byte PremultipliedByte(double channel, int alphaByte) => (byte)Math.Clamp(
        (int)Math.Round(Math.Clamp(channel, 0, 1) * alphaByte, MidpointRounding.AwayFromZero), 0, alphaByte);

    // --- Dimension, window and budget guards ---

    /// <summary>True when <c>[startFrame, endFrame)</c> is a legal clip for a swatch bar.</summary>
    private static bool ValidClip(int startFrame, int endFrame) =>
        startFrame >= 0 && endFrame <= ProjectTimeline.MaxFrames
        && endFrame >= startFrame + (long)MinimumClipFrames;

    /// <summary>The bar's own pixel size for a canvas: a wide band near the bottom, never larger than the canvas.</summary>
    private static (int Width, int Height) BarSize(int canvasWidth, int canvasHeight)
    {
        int width = (int)Math.Round(canvasWidth * BarWidthShare, MidpointRounding.AwayFromZero);
        width = Math.Clamp(width, 1, Math.Max(1, canvasWidth));
        int shortest = Math.Min(canvasWidth, canvasHeight);
        int height = (int)Math.Round(shortest * BarHeightShare, MidpointRounding.AwayFromZero);
        height = Math.Clamp(height, MinimumBarHeight, MaximumBarHeight);
        height = Math.Clamp(height, 1, Math.Max(1, canvasHeight));
        return (width, height);
    }

    /// <summary>Where the bar sits: horizontally centered, lifted off the bottom edge by a small margin.</summary>
    private static LayerTransform BarPlacement(int canvasWidth, int canvasHeight, int barWidth, int barHeight)
    {
        int margin = (int)Math.Round(canvasHeight * BarBottomMarginShare, MidpointRounding.AwayFromZero);
        margin = Math.Clamp(margin, 0, Math.Max(0, canvasHeight - barHeight));
        return new LayerTransform
        {
            Origin = new PointD(
                Math.Round((canvasWidth - barWidth) / 2.0, MidpointRounding.AwayFromZero),
                canvasHeight - barHeight - margin),
            Size = new SizeD(barWidth, barHeight),
        };
    }

    /// <summary>Pixels the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long Pixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>
    /// True when one generated surface of this size can be allocated and the document still has room
    /// for one more layer. Checking first is the only way to keep "refused means untouched".
    /// </summary>
    private static bool CanAllocate(EditorDocument doc, int width, int height)
    {
        if (width < 1 || height < 1 || width > Limits.MaxSide || height > Limits.MaxSide) return false;
        if (doc.Snapshot.Manifest.Layers.Count >= Limits.MaxLayers) return false;
        long pixels = (long)width * height;
        return pixels <= Limits.MaxSurfacePixels && pixels <= Limits.DocumentPixelBudget - Pixels(doc.Snapshot);
    }

    // --- Swatch-bar raster ---

    /// <summary>
    /// Rasterizes the bar: a translucent slate plate with a hairline and one rounded chip per swatch,
    /// all anti-aliased through the same one-pixel smoothstep edge and written premultiplied. On a bar
    /// too small to hold separate chips the swatches become equal-width bands instead, so the layer is
    /// still a usable color strip on any canvas.
    /// </summary>
    private static Surface SwatchBarSurface(PaletteResult palette, int width, int height)
    {
        int count = palette.Swatches.Count;
        int padding = Math.Max(1, (int)Math.Round(height * ChipPaddingShare, MidpointRounding.AwayFromZero));
        int gap = Math.Max(1, (int)Math.Round(padding * ChipGapShare, MidpointRounding.AwayFromZero));
        double chipHeight = height - 2.0 * padding;
        double innerWidth = width - 2.0 * padding - (count - 1) * (double)gap;
        double slot = count == 0 ? 0 : innerWidth / count;
        if (count == 0 || slot < 3 || chipHeight < 3) return SwatchBandSurface(palette, width, height);

        var surface = new Surface(width, height);
        byte[] pixels = surface.Pixels;
        double chipRadius = Math.Min(chipHeight, slot) * ChipCornerShare;
        double panelRadius = height * PanelCornerShare;
        double centerX = width / 2.0, centerY = height / 2.0;
        double halfWidth = width / 2.0, halfHeight = height / 2.0;

        for (int y = 0; y < height; y++)
        {
            double pixelY = y + 0.5;
            int row = y * surface.Stride;
            double plateAlpha = PanelTopAlpha + (PanelBottomAlpha - PanelTopAlpha) * (pixelY / height);
            for (int x = 0; x < width; x++)
            {
                double pixelX = x + 0.5;
                double panelDistance = RoundedRectDistance(pixelX, pixelY, centerX, centerY,
                    halfWidth, halfHeight, panelRadius);
                double panelCoverage = 1 - SmoothStep(-AntiAliasHalfPixels, AntiAliasHalfPixels, panelDistance);
                if (panelCoverage <= 0) continue;

                double red = PanelColor.Red, green = PanelColor.Green, blue = PanelColor.Blue;
                double alpha = plateAlpha * panelCoverage;

                // A one-pixel light hairline just inside the plate edge separates the bar from a dark
                // plate without drawing a visible border.
                double inside = 1 - SmoothStep(-AntiAliasHalfPixels, AntiAliasHalfPixels,
                    panelDistance + HairlinePixels);
                double hairline = Math.Max(0, panelCoverage - inside) * HairlineAlpha;
                if (hairline > 0) Over(ref red, ref green, ref blue, ref alpha, 1, 1, 1, hairline);

                for (int index = 0; index < count; index++)
                {
                    double chipCenter = padding + index * (slot + gap) + slot / 2;
                    double distance = RoundedRectDistance(pixelX, pixelY, chipCenter, centerY,
                        slot / 2, chipHeight / 2, chipRadius);
                    double coverage = 1 - SmoothStep(-AntiAliasHalfPixels, AntiAliasHalfPixels, distance);
                    if (coverage <= 0) continue;
                    var color = palette.Swatches[index].Color;
                    Over(ref red, ref green, ref blue, ref alpha, color.Red, color.Green, color.Blue, coverage);

                    // A one-pixel light keyline just inside the chip edge keeps a near-black swatch
                    // from dissolving into the slate plate.
                    double inner = 1 - SmoothStep(-AntiAliasHalfPixels, AntiAliasHalfPixels, distance + ChipKeylinePixels);
                    double keyline = Math.Max(0, coverage - inner) * ChipKeylineAlpha;
                    if (keyline > 0) Over(ref red, ref green, ref blue, ref alpha, 1, 1, 1, keyline);
                }

                if (alpha <= 0) continue;
                int alphaByte = ByteOf(alpha);
                if (alphaByte == 0) continue;
                int at = row + x * 4;
                pixels[at] = PremultipliedByte(red, alphaByte);
                pixels[at + 1] = PremultipliedByte(green, alphaByte);
                pixels[at + 2] = PremultipliedByte(blue, alphaByte);
                pixels[at + 3] = (byte)alphaByte;
            }
        }
        return surface;
    }

    /// <summary>
    /// The degenerate bar: equal-width vertical bands of the palette, opaque, with no plate. It is what
    /// a one-pixel-tall strip, a one-pixel-wide strip and a thumbnail bar fall back to, so the layer
    /// still carries the colors at any size.
    /// </summary>
    private static Surface SwatchBandSurface(PaletteResult palette, int width, int height)
    {
        var surface = new Surface(width, height);
        byte[] pixels = surface.Pixels;
        int count = palette.Swatches.Count;
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                int index = Math.Min(count - 1, (int)((long)x * count / width));
                var color = palette.Swatches[index].Color;
                int at = row + x * 4;
                pixels[at] = ByteOf(color.Red);
                pixels[at + 1] = ByteOf(color.Green);
                pixels[at + 2] = ByteOf(color.Blue);
                pixels[at + 3] = 255;
            }
        }
        return surface;
    }

    /// <summary>Signed distance to a rounded rectangle centered on the given point; negative inside.</summary>
    private static double RoundedRectDistance(double x, double y, double centerX, double centerY,
        double halfWidth, double halfHeight, double radius)
    {
        double safeRadius = Math.Min(radius, Math.Min(halfWidth, halfHeight));
        double qx = Math.Abs(x - centerX) - (halfWidth - safeRadius);
        double qy = Math.Abs(y - centerY) - (halfHeight - safeRadius);
        double outsideX = Math.Max(qx, 0), outsideY = Math.Max(qy, 0);
        return Math.Sqrt(outsideX * outsideX + outsideY * outsideY) + Math.Min(Math.Max(qx, qy), 0) - safeRadius;
    }

    /// <summary>The cubic Hermite ramp every bar edge is anti-aliased with.</summary>
    private static double SmoothStep(double edge0, double edge1, double value)
    {
        if (edge0 == edge1) return value < edge0 ? 0 : 1;
        double t = Math.Clamp((value - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Composites one straight-alpha sample over the straight accumulator.</summary>
    private static void Over(ref double red, ref double green, ref double blue, ref double alpha,
        double sourceRed, double sourceGreen, double sourceBlue, double sourceAlpha)
    {
        if (sourceAlpha <= 0) return;
        double keep = 1 - sourceAlpha;
        red = sourceRed * sourceAlpha + red * keep;
        green = sourceGreen * sourceAlpha + green * keep;
        blue = sourceBlue * sourceAlpha + blue * keep;
        alpha = sourceAlpha + alpha * keep;
    }
}
