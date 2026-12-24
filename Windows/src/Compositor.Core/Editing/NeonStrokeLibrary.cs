namespace Compositor.Core;

/// <summary>
/// The three non-clipping finishes <see cref="NeonStrokeLibrary"/> paints around a transparent
/// foreground cutout:
/// <list type="number">
///   <item><see cref="ApplyStickerOutline"/>: the sharp sticker contour — a crisp band of solid ink
///   grown outward from the cutout, the cobalt-blue <c>The Boys</c> look.</item>
///   <item><see cref="ApplyNeonOuterGlow"/>: a smooth radial halo whose brightness falls off across
///   the requested radius — the neon rim of a light tube or a hot key light.</item>
///   <item><see cref="ApplyComicDropShadow"/>: the hard offset comic-book shadow, the silhouette
///   stamped a fixed distance away in one flat color.</item>
/// </list>
/// <para>
/// Every one of them replaces the usual "draw the stroke inside the layer, then clip it to the layer"
/// technique that silently cuts the outer half of the stroke off at the layer's own edges. Nothing is
/// ever painted onto the source layer. The library reads the source's alpha channel, builds an exact
/// Euclidean distance field from that silhouette, and paints a new sibling layer whose surface is
/// grown by the effect's reach on every side — so the band that falls outside the original pixels has
/// real pixels to live in, and the cutout keeps its own boundary byte for byte. The grown sibling
/// carries the source's placement scaled about the same center, so it follows a rotated, scaled or
/// flipped layer, and it is inserted directly <em>below</em> the source rather than over it: the
/// source's opaque pixels stay the top layer, and the ink only ever appears where the source was
/// transparent.
/// </para>
/// <para>
/// The whole finish is one <see cref="EditorDocument.PrepareAutomation"/> step — the new surface, the
/// new layer record and the row it occupies publish together, so a single <c>Undo()</c> takes all of
/// it away and leaves the manifest byte-identical to what it was. When the source layer owns an
/// animation clip, the finish inherits that clip and its position, scale, rotation and opacity keys,
/// so an outline on a shot never outlives the shot or drifts away from a layer that moves.
/// </para>
/// <para>
/// Arguments are refused with <see langword="null"/> rather than repaired: an unknown layer, a folder
/// or adjustment layer (neither carries pixels), an output surface past <see cref="Limits.MaxSide"/>
/// or the document's pixel budget, a width, radius, intensity or opacity outside its published range,
/// a color channel outside 0–1, and a source with no transparent pixel at all — an entirely opaque
/// layer has no outer region for an outline or a glow to grow into. A refused call leaves the document
/// untouched. Pixels come from the distance field and the color alone, so the same arguments always
/// paint the same bytes.
/// </para>
/// </summary>
public static class NeonStrokeLibrary
{
    // --- Published limits and defaults (the MCP schema and the tests read these) ---

    /// <summary>Narrowest and widest sticker contour accepted, in layer pixels.</summary>
    public const int MinStrokeWidthPx = 1, MaxStrokeWidthPx = 200;

    /// <summary>Contour width used when the caller does not ask for one.</summary>
    public const int DefaultStrokeWidthPx = 8;

    /// <summary>Smallest and largest accepted glow reach, in layer pixels.</summary>
    public const int MinGlowRadiusPx = 3, MaxGlowRadiusPx = 400;

    /// <summary>Glow reach used when the caller does not ask for one.</summary>
    public const int DefaultGlowRadiusPx = 18;

    /// <summary>Accepted glow strength at the cutout's edge: 1 is a fully opaque halo.</summary>
    public const double MinGlowIntensity = .05, MaxGlowIntensity = 1;

    /// <summary>Glow strength used when the caller does not ask for one.</summary>
    public const double DefaultGlowIntensity = .85;

    /// <summary>Farthest accepted shadow displacement on either axis, in layer pixels.</summary>
    public const int MaxShadowOffsetPx = 1024;

    /// <summary>Shadow displacement used when the caller does not ask for one.</summary>
    public const int DefaultShadowOffsetX = 12, DefaultShadowOffsetY = 12;

    /// <summary>Accepted shadow opacity: 1 is a solid stamp, lower lets the plate show through.</summary>
    public const double MinShadowOpacity = .05, MaxShadowOpacity = 1;

    /// <summary>Shadow opacity used when the caller does not ask for one.</summary>
    public const double DefaultShadowOpacity = .85;

    /// <summary>
    /// Cobalt blue — the cold contour <c>The Boys</c> cuts its heroes out with. The default sticker
    /// ink, because a hard blue band reads as a printed sticker over any graded frame.
    /// </summary>
    public static readonly ColorRgba DefaultStickerColor = new(.06, .32, .88);

    /// <summary>Neon cyan, the default halo: a cold light that keeps its color over a dark plate.</summary>
    public static readonly ColorRgba DefaultGlowColor = new(.36, .95, 1.0);

    /// <summary>Near-black ink, the default comic shadow color.</summary>
    public static readonly ColorRgba DefaultShadowColor = new(.03, .03, .06);

    // --- Silhouette model ---

    /// <summary>
    /// Alpha at which a pixel counts as part of the silhouette. Everything below it is the transparent
    /// region the finishes grow into; the coverage ramp then uses the pixel's real alpha, so an
    /// anti-aliased edge is filled rather than stepped over.
    /// </summary>
    public const byte SilhouetteAlpha = 128;

    /// <summary>
    /// A pixel of headroom past the reach of an effect, so the outermost ring of the band still has a
    /// row of real pixels to fade into instead of being cut off by the surface it is painted on.
    /// </summary>
    private const int ReachMargin = 1;

    /// <summary>The three finishes, in the words the MCP schema advertises.</summary>
    public static readonly string[] EffectNames = ["stickerOutline", "neonOuterGlow", "comicDropShadow"];

    // --- The three finishes ---

    /// <summary>
    /// Grows a sharp sticker contour outward from <paramref name="targetLayerId"/>'s own silhouette and
    /// inserts it directly below that layer. The band is a clean disc dilation — the exact distance
    /// field, so corners round rather than square off — painted in one solid color and anti-aliased by
    /// a single pixel. The wobble is filled as well as the outside: the band's coverage is weighted by
    /// <c>1 - alpha</c>, so a feathered cutout edge becomes fully opaque ink and the sticker reads as
    /// one solid shape instead of a halo around a ragged fringe.
    /// </summary>
    /// <param name="doc">Document to edit; the whole contour publishes as one undo step on it.</param>
    /// <param name="targetLayerId">Layer whose alpha channel is the silhouette. It must exist, must not
    /// be a folder or an adjustment layer, and must have at least one pixel outside the silhouette.</param>
    /// <param name="strokeWidthPx">Reach of the ink band past the silhouette, 1–<see cref="MaxStrokeWidthPx"/>
    /// layer pixels. A layer displayed at its native size therefore gets exactly that many document
    /// pixels. A value outside the range, a NaN is impossible here, so any integer outside it refuses
    /// the call.</param>
    /// <param name="color">Straight sRGB ink and its own alpha, each channel 0–1.
    /// <see langword="null"/> uses <see cref="DefaultStickerColor"/>. A non-finite or out-of-range
    /// channel refuses the call.</param>
    /// <returns>The created contour layer, or <see langword="null"/> when the target, the width, the
    /// color, the surface size or the pixel budget refuses the call, in which case nothing was
    /// written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? ApplyStickerOutline(
        EditorDocument doc,
        Guid targetLayerId,
        int strokeWidthPx = DefaultStrokeWidthPx,
        ColorRgba? color = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (strokeWidthPx is < MinStrokeWidthPx or > MaxStrokeWidthPx) return null;

        var ink = color ?? DefaultStickerColor;
        if (!ink.IsValid) return null;
        if (!TryTarget(doc, targetLayerId, out var target)) return null;
        // An entirely opaque layer has no transparent pixel to grow a band outside of, and an entirely
        // transparent one has no silhouette to grow it from: both would produce an empty layer.
        if (!HasSilhouette(target.Pixels) || !HasOuterRegion(target.Pixels)) return null;

        int pad = strokeWidthPx + ReachMargin;
        if (!TryGrow(doc, target.Pixels, pad, pad, pad, pad, out var surface, out var left, out var top)) return null;

        var distances = SquaredDistances(target.Pixels, left, top, surface.Width, surface.Height, pad);
        byte[] pixels = surface.Pixels;
        for (int y = 0; y < surface.Height; y++)
        {
            int row = y * surface.Stride, grid = y * surface.Width;
            for (int x = 0; x < surface.Width; x++)
            {
                double distance = Math.Sqrt(distances[grid + x]);
                double band = Math.Clamp(strokeWidthPx + .5 - distance, 0, 1);
                if (band <= 0) continue;
                int index = row + x * 4;
                double coverage = band * (1 - AlphaOf(target.Pixels, left, top, x, y) / 255.0) * ink.Alpha;
                Write(pixels, index, ink, coverage);
            }
        }
        return Publish(doc, target, surface, $"{target.Layer.Name} Outline", nameof(ApplyStickerOutline), pad, pad);
    }

    /// <summary>
    /// Grows a smooth neon halo outward from <paramref name="targetLayerId"/>'s silhouette and inserts
    /// it directly below that layer. Brightness is the cubic bumper
    /// <c>(1 - t)² (1 + 2t)</c> over <c>t = distance / radius</c>: flat and hot against the cutout,
    /// falling to exactly zero at the requested reach, with no seam where the halo stops. Like the
    /// contour it is weighted by <c>1 - alpha</c>, so the halo lights the transparent region and never
    /// doubles the source's own color.
    /// </summary>
    /// <param name="doc">Document to edit; the whole halo publishes as one undo step on it.</param>
    /// <param name="targetLayerId">Layer whose alpha channel is the silhouette. It must exist, must not
    /// be a folder or an adjustment layer, and must have at least one pixel outside the silhouette.</param>
    /// <param name="radiusPx">Reach of the halo in layer pixels, 3–<see cref="MaxGlowRadiusPx"/>. An
    /// integer outside that range refuses the call.</param>
    /// <param name="color">Straight sRGB halo and its own alpha, each channel 0–1.
    /// <see langword="null"/> uses <see cref="DefaultGlowColor"/>.</param>
    /// <param name="intensity">Peak halo alpha right at the cutout edge,
    /// <see cref="MinGlowIntensity"/>–<see cref="MaxGlowIntensity"/>. A non-finite or out-of-range value
    /// refuses the call.</param>
    /// <returns>The created halo layer, or <see langword="null"/> when the target, the radius, the
    /// color, the intensity, the surface size or the pixel budget refuses the call, in which case
    /// nothing was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? ApplyNeonOuterGlow(
        EditorDocument doc,
        Guid targetLayerId,
        int radiusPx = DefaultGlowRadiusPx,
        ColorRgba? color = null,
        double intensity = DefaultGlowIntensity)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (radiusPx is < MinGlowRadiusPx or > MaxGlowRadiusPx) return null;
        if (!double.IsFinite(intensity) || intensity is < MinGlowIntensity or > MaxGlowIntensity) return null;

        var tint = color ?? DefaultGlowColor;
        if (!tint.IsValid) return null;
        if (!TryTarget(doc, targetLayerId, out var target)) return null;
        if (!HasSilhouette(target.Pixels) || !HasOuterRegion(target.Pixels)) return null;

        int pad = radiusPx + ReachMargin;
        if (!TryGrow(doc, target.Pixels, pad, pad, pad, pad, out var surface, out var left, out var top)) return null;

        var distances = SquaredDistances(target.Pixels, left, top, surface.Width, surface.Height, pad);
        byte[] pixels = surface.Pixels;
        for (int y = 0; y < surface.Height; y++)
        {
            int row = y * surface.Stride, grid = y * surface.Width;
            for (int x = 0; x < surface.Width; x++)
            {
                double reach = Math.Min(1, Math.Sqrt(distances[grid + x]) / radiusPx);
                double falloff = (1 - reach) * (1 - reach) * (1 + 2 * reach);
                if (falloff <= 0) continue;
                int index = row + x * 4;
                double coverage = falloff * intensity
                    * (1 - AlphaOf(target.Pixels, left, top, x, y) / 255.0) * tint.Alpha;
                Write(pixels, index, tint, coverage);
            }
        }
        return Publish(doc, target, surface, $"{target.Layer.Name} Outer Glow", nameof(ApplyNeonOuterGlow), pad, pad);
    }

    /// <summary>
    /// Stamps <paramref name="targetLayerId"/>'s silhouette a fixed distance away in one flat color and
    /// inserts the stamp directly below that layer: the hard offset shadow of a comic page, with no
    /// blur and no falloff. The displacement is measured along the layer's own axes, the same rule the
    /// editor's layer effects follow, so scaling or rotating the layer carries the stamp with it and a
    /// mirrored layer mirrors its shadow along with its picture. Only the shadow's own alpha is reduced
    /// by <paramref name="opacity"/>; the silhouette's anti-aliased edge is carried across, so the stamp
    /// keeps the cutout's exact contour.
    /// </summary>
    /// <param name="doc">Document to edit; the whole stamp publishes as one undo step on it.</param>
    /// <param name="targetLayerId">Layer whose alpha channel is stamped. It must exist, must not be a
    /// folder or an adjustment layer, and must have at least one pixel inside the silhouette.</param>
    /// <param name="offsetX">Horizontal displacement along the layer's own x axis, positive to the
    /// right of unmirrored content, -<see cref="MaxShadowOffsetPx"/> through
    /// <see cref="MaxShadowOffsetPx"/>.</param>
    /// <param name="offsetY">Vertical displacement along the layer's own y axis, positive downward,
    /// -<see cref="MaxShadowOffsetPx"/> through <see cref="MaxShadowOffsetPx"/>.</param>
    /// <param name="shadowColor">Straight sRGB stamp and its own alpha, each channel 0–1.
    /// <see langword="null"/> uses <see cref="DefaultShadowColor"/>.</param>
    /// <param name="opacity">Stamp opacity, <see cref="MinShadowOpacity"/>–<see cref="MaxShadowOpacity"/>;
    /// .85 leaves the plate faintly visible through the shadow. A non-finite or out-of-range value
    /// refuses the call.</param>
    /// <returns>The created shadow layer, or <see langword="null"/> when the target, an offset, the
    /// color, the opacity, the surface size or the pixel budget refuses the call, in which case nothing
    /// was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? ApplyComicDropShadow(
        EditorDocument doc,
        Guid targetLayerId,
        int offsetX = DefaultShadowOffsetX,
        int offsetY = DefaultShadowOffsetY,
        ColorRgba? shadowColor = null,
        double opacity = DefaultShadowOpacity)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (offsetX is < -MaxShadowOffsetPx or > MaxShadowOffsetPx
            || offsetY is < -MaxShadowOffsetPx or > MaxShadowOffsetPx)
            return null;
        if (!double.IsFinite(opacity) || opacity is < MinShadowOpacity or > MaxShadowOpacity) return null;

        var ink = shadowColor ?? DefaultShadowColor;
        if (!ink.IsValid) return null;
        if (!TryTarget(doc, targetLayerId, out var target)) return null;
        if (!HasSilhouette(target.Pixels)) return null;

        int padLeft = Math.Max(0, -offsetX) + ReachMargin, padRight = Math.Max(0, offsetX) + ReachMargin;
        int padTop = Math.Max(0, -offsetY) + ReachMargin, padBottom = Math.Max(0, offsetY) + ReachMargin;
        if (!TryGrow(doc, target.Pixels, padLeft, padTop, padRight, padBottom, out var surface, out var left, out var top))
            return null;

        byte[] pixels = surface.Pixels;
        for (int y = 0; y < surface.Height; y++)
        {
            int row = y * surface.Stride;
            int sourceY = y - top - offsetY;
            for (int x = 0; x < surface.Width; x++)
            {
                int sourceX = x - left - offsetX;
                int alpha = AlphaAt(target.Pixels, sourceX, sourceY);
                if (alpha == 0) continue;
                Write(pixels, row + x * 4, ink, alpha / 255.0 * opacity * ink.Alpha);
            }
        }
        return Publish(doc, target, surface, $"{target.Layer.Name} Drop Shadow", nameof(ApplyComicDropShadow), padLeft, padTop);
    }

    // --- The target ---

    /// <summary>A layer and the pixels its silhouette is read from.</summary>
    private readonly record struct Silhouette(ProjectLayerRecord Layer, Surface Pixels);

    /// <summary>
    /// Reads the layer a finish is grown from: it has to exist, has to be a plain pixel layer (a
    /// folder or an adjustment layer draws its own pixels from somewhere else, and Compositor keeps
    /// neither in the image dictionary), and its surface has to be present in the snapshot.
    /// </summary>
    private static bool TryTarget(EditorDocument doc, Guid targetLayerId, out Silhouette target)
    {
        target = default;
        var snapshot = doc.Snapshot;
        if (snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == targetLayerId) is not { } layer) return false;
        if (layer.IsGroupOrFalse || layer.Adjustment is not null || layer.ImageFile is null) return false;
        if (!snapshot.Images.TryGetValue(targetLayerId, out var surface)) return false;
        target = new Silhouette(layer, surface);
        return true;
    }

    // --- Sizing and guards ---

    /// <summary>
    /// Allocates the grown surface the effect is painted on and reports the source offset it sits at.
    /// The surface is the source plus the four paddings, and it has to be a legal surface: within
    /// <see cref="Limits.MaxSide"/>, within <see cref="Limits.MaxSurfacePixels"/> and affordable inside
    /// the document's pixel budget. Generating pixels the automation draft would reject afterwards is
    /// the one failure path a finish must never take, so this is checked before a byte is allocated.
    /// </summary>
    private static bool TryGrow(
        EditorDocument doc,
        Surface source,
        int padLeft,
        int padTop,
        int padRight,
        int padBottom,
        out Surface surface,
        out int left,
        out int top)
    {
        surface = null!;
        left = padLeft;
        top = padTop;
        long width = (long)source.Width + padLeft + padRight;
        long height = (long)source.Height + padTop + padBottom;
        if (width > Limits.MaxSide || height > Limits.MaxSide) return false;
        long pixels = width * height;
        if (pixels > Limits.MaxSurfacePixels || pixels > Limits.DocumentPixelBudget - UsedPixels(doc.Snapshot)) return false;
        surface = new Surface((int)width, (int)height);
        return true;
    }

    /// <summary>Pixels the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long UsedPixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>True when at least one pixel reaches <see cref="SilhouetteAlpha"/>.</summary>
    private static bool HasSilhouette(Surface source) => AnyAlpha(source, alpha => alpha >= SilhouetteAlpha);

    /// <summary>True when at least one pixel stays below <see cref="SilhouetteAlpha"/>.</summary>
    private static bool HasOuterRegion(Surface source) => AnyAlpha(source, alpha => alpha < SilhouetteAlpha);

    /// <summary>Any pixel of the source whose alpha satisfies the test.</summary>
    private static bool AnyAlpha(Surface source, Func<byte, bool> test)
    {
        byte[] pixels = source.Pixels;
        for (int index = 3; index < pixels.Length; index += 4)
            if (test(pixels[index])) return true;
        return false;
    }

    /// <summary>The source alpha at a grid position, 0 when the position falls outside the source.</summary>
    private static int AlphaOf(Surface source, int left, int top, int x, int y) =>
        AlphaAt(source, x - left, y - top);

    /// <summary>The source alpha at a source position, 0 when it falls outside the surface.</summary>
    private static int AlphaAt(Surface source, int x, int y) =>
        x < 0 || y < 0 || x >= source.Width || y >= source.Height ? 0 : source.Pixels[y * source.Stride + x * 4 + 3];

    // --- Distance field ---

    /// <summary>
    /// The squared Euclidean distance from every pixel of an effect grid to the nearest pixel of the
    /// target silhouette, saturated at <paramref name="reach"/>. The grid is the grown surface: grid
    /// pixel <c>(x, y)</c> reads source pixel <c>(x - left, y - top)</c>, and everything outside the
    /// source counts as transparent, which is what lets a band grow past the source's own border.
    /// <para>
    /// The transform is the exact separable one (Felzenszwalb and Huttenlocher): a pair of row scans
    /// turns each row into its horizontal distance to the nearest silhouette pixel, then one pass of
    /// the lower-envelope of parabolas down each column combines those rows into the true 2D distance.
    /// It is linear in the pixel count and exact to the pixel, so the contour is a disc dilation —
    /// corners round — rather than the staircase a square or chamfer dilation leaves behind. Distances
    /// past the effect's reach are clamped, which is sound: any pixel that far from the silhouette gets
    /// zero coverage from every finish, so the clamp only saves memory on the empty corners of the grid.
    /// </para>
    /// </summary>
    /// <param name="source">Layer whose alpha channel is the silhouette.</param>
    /// <param name="left">Distance from the grid's left edge to the source's left edge.</param>
    /// <param name="top">Distance from the grid's top edge to the source's top edge.</param>
    /// <param name="width">Grid width in pixels.</param>
    /// <param name="height">Grid height in pixels.</param>
    /// <param name="reach">Distance past which every result is saturated, in pixels.</param>
    /// <returns>Squared distances, one int per grid pixel, row-major.</returns>
    private static int[] SquaredDistances(Surface source, int left, int top, int width, int height, int reach)
    {
        int saturated = reach * reach;
        var grid = new int[(long)width * height];
        byte[] pixels = source.Pixels;
        for (int y = 0; y < height; y++)
        {
            int row = y * width, sourceY = y - top;
            bool inRow = sourceY >= 0 && sourceY < source.Height;
            int sourceRow = sourceY * source.Stride;
            int last = -1;
            for (int x = 0; x < width; x++)
            {
                int sourceX = x - left;
                if (inRow && sourceX >= 0 && sourceX < source.Width && pixels[sourceRow + sourceX * 4 + 3] >= SilhouetteAlpha)
                    last = x;
                int distance = last < 0 ? reach : Math.Min(reach, x - last);
                grid[row + x] = distance * distance;
            }
            int next = -1;
            for (int x = width - 1; x >= 0; x--)
            {
                int sourceX = x - left;
                if (inRow && sourceX >= 0 && sourceX < source.Width && pixels[sourceRow + sourceX * 4 + 3] >= SilhouetteAlpha)
                    next = x;
                int distance = next < 0 ? reach : Math.Min(reach, next - x);
                int squared = distance * distance;
                if (squared < grid[row + x]) grid[row + x] = squared;
            }
        }

        var column = new double[height];
        var result = new double[height];
        var envelope = new int[height];
        var boundary = new double[height + 1];
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++) column[y] = grid[y * width + x];
            LowerEnvelope(column, result, envelope, boundary, height);
            for (int y = 0; y < height; y++)
                grid[y * width + x] = (int)Math.Round(Math.Min(result[y], saturated));
        }
        return grid;
    }

    /// <summary>
    /// The one-dimensional squared distance transform: for every sample <c>q</c>, the minimum of
    /// <c>f[p] + (q - p)²</c> over all <c>p</c>. Those parabolas have a lower envelope that is read off
    /// in one left-to-right sweep, and sampling it is another, so the transform costs a constant per
    /// sample instead of a scan over every pair.
    /// </summary>
    /// <param name="f">Sampled values; must be finite, which the caller guarantees by saturating.</param>
    /// <param name="d">Receives the transform.</param>
    /// <param name="envelope">Scratch: the parabola vertices of the lower envelope, by sample index.</param>
    /// <param name="boundary">Scratch: where one parabola takes over from the previous; length is <c>n + 1</c>.</param>
    /// <param name="n">Sample count.</param>
    private static void LowerEnvelope(double[] f, double[] d, int[] envelope, double[] boundary, int n)
    {
        if (n < 1) return;
        int last = 0;
        envelope[0] = 0;
        boundary[0] = double.NegativeInfinity;
        boundary[1] = double.PositiveInfinity;
        for (int q = 1; q < n; q++)
        {
            double cross = Crossing(f, q, envelope[last]);
            while (cross <= boundary[last])
            {
                last--;
                cross = Crossing(f, q, envelope[last]);
            }
            last++;
            envelope[last] = q;
            boundary[last] = cross;
            boundary[last + 1] = double.PositiveInfinity;
        }
        last = 0;
        for (int q = 0; q < n; q++)
        {
            while (boundary[last + 1] < q) last++;
            double offset = q - envelope[last];
            d[q] = offset * offset + f[envelope[last]];
        }
    }

    /// <summary>Where the parabolas rooted at <paramref name="p"/> and <paramref name="q"/> cross.</summary>
    private static double Crossing(double[] f, int q, int p) =>
        (f[q] + (double)q * q - (f[p] + (double)p * p)) / (2.0 * q - 2.0 * p);

    // --- Painting and publishing ---

    /// <summary>
    /// Writes one premultiplied pixel from a straight color and a coverage, keeping every color channel
    /// at or below its own alpha as a premultiplied surface requires. A coverage that rounds to zero
    /// alpha paints nothing at all.
    /// </summary>
    private static void Write(byte[] pixels, int index, ColorRgba color, double coverage)
    {
        int alpha = (int)Math.Round(Math.Clamp(coverage, 0, 1) * 255);
        if (alpha <= 0) return;
        pixels[index] = (byte)Math.Round(color.Red * alpha);
        pixels[index + 1] = (byte)Math.Round(color.Green * alpha);
        pixels[index + 2] = (byte)Math.Round(color.Blue * alpha);
        pixels[index + 3] = (byte)alpha;
    }

    /// <summary>
    /// Publishes a painted surface as one new layer directly below the source layer, as a single
    /// history step. The layer is imported through the document's own path so the asset name, the
    /// unique layer name and the pixel budget all go through the same checks an import does, then the
    /// row is moved from wherever the import put it to the one place below the source: the manifest is
    /// bottom-to-top, so "below" is the index the source itself occupies. The new layer joins the
    /// source's folder, which is what keeps it transformed and composited with the layer it decorates.
    /// </summary>
    private static ProjectLayerRecord? Publish(
        EditorDocument doc,
        Silhouette target,
        Surface effect,
        string name,
        string operation,
        int padLeft,
        int padTop)
    {
        ProjectLayerRecord? created = null;
        bool ok = true;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                var layer = draft.ImportImage(effect, name);
                created = layer;
                var layers = draft.Snapshot.Manifest.Layers;
                layers.Remove(layer);
                layer.ParentId = target.Layer.ParentId;
                int below = layers.FindIndex(candidate => candidate.Id == target.Layer.Id);
                if (below < 0) { ok = false; return; }
                layers.Insert(below, layer);
                // The grown surface keeps the source's placement, so the two layers stay welded together
                // whatever the source's rotation, scale or flips are.
                layer.Transform = Grown(target.Layer.Transform, target.Pixels.Width, target.Pixels.Height,
                    effect.Width, effect.Height, padLeft, padTop);
                ok &= CopyAnimation(draft, target.Layer.Id, layer.Id);
            }, operation);
            return ok && edit.Commit() ? created : null;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            // The draft validates the whole manifest before it publishes — a project already at its
            // keyframe ceiling, a locked layer or a folder that stopped existing refuses here instead
            // of leaving a half-written step behind.
            return null;
        }
    }

    /// <summary>
    /// The placement a grown sibling needs: a size scaled by exactly the ratio the surface grew by, the
    /// source's rotation and flips, and the center shifted so the sibling's grid lands on top of the
    /// source's. A symmetric growth needs no shift at all; an asymmetric one — a shadow that reaches
    /// further to one side than the other — would otherwise slide its contents by half the difference,
    /// because a layer draws about the middle of its own bounds. The shift is measured in the layer's
    /// own axes and rotated with it, and it is mirrored with a flip, so one document pixel of the
    /// source maps to the same document pixel of the sibling whatever the placement is.
    /// </summary>
    private static LayerTransform Grown(
        LayerTransform transform,
        int sourceWidth,
        int sourceHeight,
        int surfaceWidth,
        int surfaceHeight,
        int padLeft,
        int padTop)
    {
        double scaleX = transform.Size.Width / sourceWidth, scaleY = transform.Size.Height / sourceHeight;
        var size = new SizeD(surfaceWidth * scaleX, surfaceHeight * scaleY);
        double shiftX = (surfaceWidth - sourceWidth - 2.0 * padLeft) / 2 * scaleX;
        double shiftY = (surfaceHeight - sourceHeight - 2.0 * padTop) / 2 * scaleY;
        if (transform.FlipX) shiftX = -shiftX;
        if (transform.FlipY) shiftY = -shiftY;
        double radians = transform.Radians, cos = Math.Cos(radians), sin = Math.Sin(radians);
        var center = transform.Center;
        return new LayerTransform
        {
            Origin = new PointD(
                center.X + shiftX * cos - shiftY * sin - size.Width / 2,
                center.Y + shiftX * sin + shiftY * cos - size.Height / 2),
            Size = size,
            Rotation = transform.Rotation,
            FlipX = transform.FlipX,
            FlipY = transform.FlipY,
            Sampling = transform.Sampling,
        };
    }

    /// <summary>
    /// Makes the new layer live exactly as long, and move exactly as much, as the layer it decorates:
    /// the source's clip is copied straight across, and so is every key it carries. Positions are
    /// absolute layer centers and both layers share a center, so the copied position keys land the
    /// sibling on the source; scale keys multiply each layer's own base size, which the grown
    /// placement already accounts for. A media clip keeps its keys in content time, so only its clip is
    /// copied. A layer with no track at all simply gets none.
    /// </summary>
    private static bool CopyAnimation(EditorDocument draft, Guid sourceId, Guid createdId)
    {
        var timeline = draft.Snapshot.Manifest.Timeline;
        var track = timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == sourceId);
        if (track is null) return true;
        if (!draft.SetAnimationClip(createdId, track.InFrame, track.OutFrame)) return false;
        if (track.ContentOffsetFrames is not null) return true;
        foreach (var property in Enum.GetValues<AnimationProperty>())
        {
            if (property == AnimationProperty.EffectAmount) continue;
            foreach (var key in track.Keys(property))
            {
                var values = new Dictionary<AnimationProperty, double> { [property] = key.Value };
                if (!draft.SetAnimationKeys(createdId, key.Frame, values, key.Interpolation)) return false;
            }
        }
        return true;
    }
}
