namespace Compositor.Core;

/// <summary>
/// How one chroma key is tuned: the screen color to cut out, how far around that color the
/// background reaches, how wide the transition into the subject is, and how hard the screen's spill
/// is pushed down.
/// <para>
/// The two numbers that shape the matte are one decision made twice. <see cref="Similarity"/> is the
/// radius of the region that is cut to nothing, <see cref="Smoothness"/> is the width of the band above
/// it that fades from nothing to opaque, and everything past both is the subject, untouched. Both are
/// measured in the same chrominance space as <see cref="ChromaKeyAndDespillLibrary"/>'s distance — the
/// key's own hue strength is the unit — so <c>0.45</c> means the same thing for a green screen, a blue
/// screen and a custom key color.
/// </para>
/// <para>
/// <see cref="ChromaKeyOptions.GreenScreen"/> and <see cref="ChromaKeyOptions.BlueScreen"/> are the two
/// ready-made starting points; a custom target color is any other <see cref="ColorRgba"/> in the same
/// straight 0–1 sRGB the rest of the port uses.
/// </para>
/// </summary>
public sealed record ChromaKeyOptions
{
    /// <summary>
    /// The screen color to remove, as straight 0–1 sRGB channels. The default is pure green, the color
    /// a green cyclorama is lit to. A neutral gray carries no chrominance to key against and is refused.
    /// </summary>
    public ColorRgba KeyColor { get; init; } = ChromaKeyAndDespillLibrary.GreenKeyColor;

    /// <summary>
    /// Radius of the region that is cut out completely, <see cref="ChromaKeyAndDespillLibrary.MinSimilarity"/>
    /// through <see cref="ChromaKeyAndDespillLibrary.MaxSimilarity"/>. A pixel whose chrominance sits at or
    /// below this distance from the key's becomes fully transparent; 0 removes only the exact screen color, and
    /// 1 reaches all the way to the neutral axis, so only a pixel with no chrominance at all survives it.
    /// </summary>
    public double Similarity { get; init; } = ChromaKeyAndDespillLibrary.DefaultSimilarity;

    /// <summary>
    /// Width of the feathered band above <see cref="Similarity"/>,
    /// <see cref="ChromaKeyAndDespillLibrary.MinSmoothness"/> through
    /// <see cref="ChromaKeyAndDespillLibrary.MaxSmoothness"/>. Distances between the two numbers fade from
    /// transparent to opaque through a smoothstep, which is what turns a hair edge into a gradient instead
    /// of a staircase; 0 leaves a hard edge.
    /// </summary>
    public double Smoothness { get; init; } = ChromaKeyAndDespillLibrary.DefaultSmoothness;

    /// <summary>
    /// How much of each pixel's spill is removed,
    /// <see cref="ChromaKeyAndDespillLibrary.MinDespillStrength"/> through
    /// <see cref="ChromaKeyAndDespillLibrary.MaxDespillStrength"/>. Spill is the key's own channel sitting above
    /// both of the other two; 1 pulls it all the way down to the brighter of them — the green bounce on skin,
    /// hair and wardrobe goes neutral — and 0 leaves the cast exactly where it was.
    /// </summary>
    public double DespillStrength { get; init; } = ChromaKeyAndDespillLibrary.DefaultDespillStrength;

    /// <summary>
    /// The classic green-screen setup: pure green keyed at the library's default tolerance, softness and
    /// spill suppression. Every value stays adjustable through <c>with</c>.
    /// </summary>
    public static ChromaKeyOptions GreenScreen() => new() { KeyColor = ChromaKeyAndDespillLibrary.GreenKeyColor };

    /// <summary>
    /// The classic blue-screen setup: pure blue at the same tolerance, softness and spill suppression. The
    /// matte is measured in units of the key's own chrominance, so the numbers carry over unchanged from
    /// the green preset — only the color being cut is different.
    /// </summary>
    public static ChromaKeyOptions BlueScreen() => new() { KeyColor = ChromaKeyAndDespillLibrary.BlueKeyColor };
}

/// <summary>
/// What one chroma key decided about a picture, in pixels: how many it cut to nothing, how many it left to
/// the feathered edge and how many it kept whole. Every pixel is counted exactly once, so the three numbers
/// add up to the picture's pixel count.
/// <para>
/// The counts describe the matte — what the key decided — rather than the coverage a pixel arrived with, so a
/// subject pixel that was already half-transparent is still counted with the subject. A pixel that arrived
/// with no coverage at all counts with the screen: there is nothing for a key to keep.
/// </para>
/// </summary>
/// <param name="KeyedTransparentPixels">Pixels the matte cut to nothing — the screen.</param>
/// <param name="EdgeFeatherPixels">Pixels inside the feathered transition.</param>
/// <param name="OpaquePixels">Pixels the matte kept whole — the subject.</param>
public readonly record struct ChromaKeyStats(int KeyedTransparentPixels, int EdgeFeatherPixels, int OpaquePixels)
{
    /// <summary>Every pixel the key looked at, which is the sum of the three counts.</summary>
    public int TotalPixels => KeyedTransparentPixels + EdgeFeatherPixels + OpaquePixels;

    /// <summary>Share of the picture the key removed, 0–1; an empty picture reports 0 rather than NaN.</summary>
    public double KeyedShare => TotalPixels == 0 ? 0 : (double)KeyedTransparentPixels / TotalPixels;
}

/// <summary>
/// What <see cref="ChromaKeyAndDespillLibrary.ApplyChromaKeyToLayer"/> published: the layer it rewrote, the
/// grid the new transparent asset holds, what the key did to it, and whether it had to write anything at all.
/// </summary>
/// <param name="LayerId">The raster layer whose pixels were keyed, unchanged.</param>
/// <param name="Width">Width of the keyed asset, in pixels — the layer's own grid, never resampled.</param>
/// <param name="Height">Height of the keyed asset, in pixels.</param>
/// <param name="Stats">How the key classified the layer's pixels.</param>
/// <param name="Changed">True when a new transparent asset and one history step were published; false when
/// every byte would have come back identical, so nothing was added to the undo stack.</param>
public sealed record ChromaKeyLayerResult(
    Guid LayerId, int Width, int Height, ChromaKeyStats Stats, bool Changed);

/// <summary>
/// Chroma keying and spill suppression for green screens, blue screens and any custom target color, in a
/// single pass over an RGBA buffer.
/// <para>
/// The matte is built in YCbCr chrominance distance, the space that separates a screen's hue from the
/// subject's skin, hair and wardrobe without dragging their brightness into it. Each pixel's chroma and the
/// key's are divided by their own luma before they are compared, so a cyclorama that is lit unevenly — 100%
/// at the top of the frame, 40% in the corner — lands on one value and keys out in one piece, and so does a
/// blue screen whose chrominance is a different size from a green one. The measured distance is expressed
/// in units of the key's own chrominance strength, which is why
/// <see cref="ChromaKeyOptions.Similarity"/> and <see cref="ChromaKeyOptions.Smoothness"/> mean the same
/// thing for every key color instead of needing to be re-tuned per hue. Any neutral pixel sits at a distance
/// of one, so a white shirt, a gray wall and a black lens cap are always out of reach of the key as long as
/// similarity plus smoothness stays below one.
/// </para>
/// <para>
/// Spill suppression runs over the same pass, in the key's own channel: a pixel whose key channel is brighter
/// than both of the other two carries the screen's bounce, and that excess is pulled down to the brighter of
/// the other two by <see cref="ChromaKeyOptions.DespillStrength"/> — green down to the red or blue beside it,
/// blue down to the red or green. Nothing else is touched, so the green bounce on a cheek, the rim light on a
/// shoulder and the cast inside a white shirt all come back neutral while a teal prop, an olive jacket and a
/// red shirt keep their color: their key channel never dominates, so there is no spill for the rule to find.
/// </para>
/// <para>
/// Two entry points: <see cref="ApplyChromaKeyRgba"/> keys a caller's own buffer, and
/// <see cref="ApplyChromaKeyToLayer"/> reads one raster layer of a live document, writes the keyed pixels as
/// that layer's new transparent asset and publishes it as a single undoable step. Both return how many pixels
/// landed transparent, feathered and opaque. Arguments are validated rather than repaired: a buffer too small
/// for the grid it describes, a non-finite fraction or a key color with no chrominance to cut is refused with
/// the exception that names it, and a key performed on a layer that cannot take one returns
/// <see langword="null"/> with the document untouched.
/// </para>
/// </summary>
public static class ChromaKeyAndDespillLibrary
{
    // --- Published limits and defaults: the MCP schema and the tests read these ---

    /// <summary>Smallest and largest accepted tolerance radius, in units of the key's chrominance.</summary>
    public const double MinSimilarity = 0, MaxSimilarity = 1;

    /// <summary>Smallest and largest accepted feather width, in the same units as <see cref="MinSimilarity"/>.</summary>
    public const double MinSmoothness = 0, MaxSmoothness = 1;

    /// <summary>Smallest and largest accepted spill suppression.</summary>
    public const double MinDespillStrength = 0, MaxDespillStrength = 1;

    /// <summary>Tolerance a preset uses: wide enough to hold an unevenly lit cyclorama, narrow enough to
    /// leave a shaded purple wardrobe and every neutral alone.</summary>
    public const double DefaultSimilarity = 0.45;

    /// <summary>Feather width a preset uses: about a quarter of the key's chrominance, which is a hair edge
    /// rather than a soft focus.</summary>
    public const double DefaultSmoothness = 0.25;

    /// <summary>Spill suppression a preset uses: the screen's cast comes out completely, so no channel of the
    /// key's hue is left brighter than the colors beside it.</summary>
    public const double DefaultDespillStrength = 1;

    /// <summary>The screen color a green-screen preset cuts: pure green, 0–1 sRGB.</summary>
    public static ColorRgba GreenKeyColor { get; } = new(0, 1, 0);

    /// <summary>The screen color a blue-screen preset cuts: pure blue, 0–1 sRGB.</summary>
    public static ColorRgba BlueKeyColor { get; } = new(0, 0, 1);

    // --- Fixed tuning ---

    /// <summary>Luma floor in 0–255 units (BT.601 studio-swing black), so a near-black pixel's hue is not
    /// divided up into a value that means nothing.</summary>
    private const double LumaFloor = 16;

    /// <summary>Smallest key chrominance, in luma-normalized units, that a key can be built from. Below this
    /// the key is a neutral gray: it has no hue to cut and every division below would be noise.</summary>
    private const double MinimumKeyChroma = 0.02;

    /// <summary>History label the layer path publishes its single step under.</summary>
    private const string Operation = "ChromaKey";

    // BT.601 luma and the offset-free chrominance pair: the 128 the textbook formulas add cancels out of
    // every use here — the key's and the pixel's chroma are compared to each other, never to the axis.
    private const double LumaRed = 0.299, LumaGreen = 0.587, LumaBlue = 0.114;
    private const double ChromaBlueRed = -0.168736, ChromaBlueGreen = -0.331264, ChromaBlueBlue = 0.5;
    private const double ChromaRedRed = 0.5, ChromaRedGreen = -0.418688, ChromaRedBlue = -0.081312;

    /// <summary>
    /// Keys one tightly packed RGBA8 picture and writes the result, premultiplied the way
    /// <see cref="Surface"/> stores pixels, into <paramref name="destRgba"/>.
    /// <para>
    /// Rows are <c>width * 4</c> bytes with no padding: byte 0 is red, 1 green, 2 blue and 3 alpha, top row
    /// first. Source and destination may be the same buffer — every pixel's four source bytes are read before
    /// any of its four bytes are written — which is what an in-place filter call needs.
    /// </para>
    /// <para>
    /// For each pixel the matte is the smoothstep of its chrominance distance from the key between
    /// <see cref="ChromaKeyOptions.Similarity"/> and <c>Similarity + Smoothness</c>; the spill suppression
    /// runs before premultiplication, so what is left of a feathered edge is the subject's color rather than
    /// the screen's. A pixel that is already fully transparent stays transparent and is left at all zeroes.
    /// </para>
    /// </summary>
    /// <param name="sourceRgba">The picture to key, premultiplied RGBA8, at least <c>width * height * 4</c> bytes.</param>
    /// <param name="destRgba">Where the keyed picture goes, at least <c>width * height * 4</c> bytes. May be the
    /// same buffer as <paramref name="sourceRgba"/>.</param>
    /// <param name="width">Picture width in pixels, one or more.</param>
    /// <param name="height">Picture height in pixels, one or more.</param>
    /// <param name="options">The key color and its four dials; see <see cref="ChromaKeyOptions"/>.</param>
    /// <returns>How the matte classified the pixels — cut, feathered or kept. The three counts add up to
    /// <c>width * height</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is
    /// less than one, or a fraction in <paramref name="options"/> is outside 0–1 or not a finite number, or a key
    /// channel is not finite.</exception>
    /// <exception cref="ArgumentException">A buffer holds fewer than <c>width * height * 4</c> bytes, or the key
    /// color is a neutral gray with no hue to cut.</exception>
    public static ChromaKeyStats ApplyChromaKeyRgba(
        ReadOnlySpan<byte> sourceRgba,
        Span<byte> destRgba,
        int width,
        int height,
        ChromaKeyOptions options)
    {
        if (width < 1)
            throw new ArgumentOutOfRangeException(nameof(width), width, "The picture must be at least one pixel wide.");
        if (height < 1)
            throw new ArgumentOutOfRangeException(nameof(height), height, "The picture must be at least one pixel tall.");
        long bytes = (long)width * height * 4;
        if (sourceRgba.Length < bytes)
            throw new ArgumentException(
                $"The source holds {sourceRgba.Length} bytes; {width} × {height} RGBA needs {bytes}.", nameof(sourceRgba));
        if (destRgba.Length < bytes)
            throw new ArgumentException(
                $"The destination holds {destRgba.Length} bytes; {width} × {height} RGBA needs {bytes}.", nameof(destRgba));

        var key = Resolve(options);
        int transparent = 0, feathered = 0, opaque = 0;
        for (long offset = 0; offset < bytes; offset += 4)
        {
            int at = (int)offset;
            int alpha = sourceRgba[at + 3];
            if (alpha == 0)
            {
                // Nothing to recover from a pixel that carries no coverage, and a key must never invent one.
                destRgba[at] = 0;
                destRgba[at + 1] = 0;
                destRgba[at + 2] = 0;
                destRgba[at + 3] = 0;
                transparent++;
                continue;
            }

            // Un-premultiply so the distance is measured on the color the pixel actually is, not on how much
            // of it the layer happens to cover. An opaque pixel — every pixel of an imported plate — needs no
            // division at all, which is the branch that keeps a full-frame key at interactive speed.
            double scale = alpha == 255 ? 1 : 255.0 / alpha;
            double red = sourceRgba[at] * scale;
            double green = sourceRgba[at + 1] * scale;
            double blue = sourceRgba[at + 2] * scale;
            double luma = LumaRed * red + LumaGreen * green + LumaBlue * blue;
            double chromaBlue = ChromaBlueRed * red + ChromaBlueGreen * green + ChromaBlueBlue * blue;
            double chromaRed = ChromaRedRed * red + ChromaRedGreen * green + ChromaRedBlue * blue;

            double normalizedLuma = Math.Max(luma, LumaFloor);
            double deltaBlue = chromaBlue / normalizedLuma - key.ChromaBlue;
            double deltaRed = chromaRed / normalizedLuma - key.ChromaRed;
            double distance = Math.Sqrt(deltaBlue * deltaBlue + deltaRed * deltaRed) * key.InverseChroma;
            double matte = key.MatteOf(distance);

            // Despill: the key's channel loses whatever brightness it has over the brighter of the other two, so
            // the cast is pulled down to the color beside it instead of being pushed somewhere else. Every channel
            // is measured before any is written, which keeps a key with two dominant channels order-independent.
            if (key.Despill > 0)
            {
                double overRed = key.SpillRed ? red - Math.Max(green, blue) : 0;
                double overGreen = key.SpillGreen ? green - Math.Max(red, blue) : 0;
                double overBlue = key.SpillBlue ? blue - Math.Max(red, green) : 0;
                if (overRed > 0) red -= overRed * key.Despill;
                if (overGreen > 0) green -= overGreen * key.Despill;
                if (overBlue > 0) blue -= overBlue * key.Despill;
            }

            int keyed = ByteOf(matte * alpha);
            destRgba[at] = Premultiplied(red, keyed);
            destRgba[at + 1] = Premultiplied(green, keyed);
            destRgba[at + 2] = Premultiplied(blue, keyed);
            destRgba[at + 3] = (byte)keyed;
            if (matte <= 0) transparent++;
            else if (matte >= 1) opaque++;
            else feathered++;
        }

        return new ChromaKeyStats(transparent, feathered, opaque);
    }

    /// <summary>
    /// Keys one raster layer of <paramref name="doc"/>: reads its stored pixels, runs
    /// <see cref="ApplyChromaKeyRgba"/> over them, and publishes the result as that layer's new transparent
    /// asset — the pixels the save encodes to the layer's own PNG — as exactly one undoable step.
    /// <para>
    /// The layer keeps its id, name, placement, masks, effects and keyframes; only its pixel asset changes, at
    /// its own size and with no resampling, so nothing in the picture moves by a fraction of a pixel. A single
    /// <see cref="EditorDocument.Undo"/> puts the previous asset back. The edit runs through the automation
    /// draft, which validates the manifest of the fork before anything is committed, so a document can never be
    /// left describing a layer whose asset the manifest does not agree with.
    /// </para>
    /// <para>
    /// A group, an adjustment row, live text, a shape, a web scene, a layer with no stored pixels, a layer
    /// locked against pixel or transparency edits, and a document in the middle of a text draft are all
    /// refused with <see langword="null"/> and nothing written. When the key would change no byte at all — the
    /// layer holds nothing of the key's hue and no spill — the result reports
    /// <see cref="ChromaKeyLayerResult.Changed"/> false and no history step is added.
    /// </para>
    /// </summary>
    /// <param name="doc">Document to edit.</param>
    /// <param name="layerId">The raster layer whose pixels are keyed.</param>
    /// <param name="options">The key color and its four dials; see <see cref="ChromaKeyOptions"/>.</param>
    /// <returns>What was published, or <see langword="null"/> when the layer or the document refused the edit,
    /// in which case nothing was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> or <paramref name="options"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A fraction in <paramref name="options"/> is outside 0–1 or
    /// not a finite number, or a key channel is not finite.</exception>
    /// <exception cref="ArgumentException">The key color is a neutral gray with no hue to cut.</exception>
    public static ChromaKeyLayerResult? ApplyChromaKeyToLayer(EditorDocument doc, Guid layerId, ChromaKeyOptions options)
    {
        ArgumentNullException.ThrowIfNull(doc);
        // The options are resolved before the layer is looked for, so a bad key is always reported as a bad key
        // rather than as a missing layer.
        Resolve(options);
        if (!TryReadEditableRaster(doc, layerId, out var stored)) return null;

        var source = Packed(stored);
        var keyed = new Surface(source.Width, source.Height);
        var stats = ApplyChromaKeyRgba(source.Pixels, keyed.Pixels, source.Width, source.Height, options);
        if (source.Pixels.AsSpan().SequenceEqual(keyed.Pixels))
            return new ChromaKeyLayerResult(layerId, keyed.Width, keyed.Height, stats, Changed: false);

        bool written = false;
        var edit = doc.PrepareAutomation(draft => written = draft.ReplaceLayerImage(layerId, keyed), Operation);
        if (!written || !edit.Commit()) return null;
        return new ChromaKeyLayerResult(layerId, keyed.Width, keyed.Height, stats, Changed: true);
    }

    // --- Resolution ---

    /// <summary>
    /// Turns the four dials and the key color into the constants the pixel loop runs on: the key's chroma in
    /// luma-normalized units, the reciprocal of its strength, which channels its spill can land in and the matte
    /// window. Every value is validated here, once, so the loop itself never has to branch on a bad argument.
    /// </summary>
    private static ChromaKeyGeometry Resolve(ChromaKeyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        double similarity = FractionOf(options.Similarity, MinSimilarity, MaxSimilarity, nameof(options.Similarity));
        double smoothness = FractionOf(options.Smoothness, MinSmoothness, MaxSmoothness, nameof(options.Smoothness));
        double despill = FractionOf(options.DespillStrength, MinDespillStrength, MaxDespillStrength,
            nameof(options.DespillStrength));

        // The dials arrive as 0–1 sRGB fractions; the pixel loop works in 0–255 bytes, so the key is scaled
        // once here and never again.
        var color = options.KeyColor;
        double red = ChannelOf(color.Red, "KeyColor.Red") * 255;
        double green = ChannelOf(color.Green, "KeyColor.Green") * 255;
        double blue = ChannelOf(color.Blue, "KeyColor.Blue") * 255;

        double luma = LumaRed * red + LumaGreen * green + LumaBlue * blue;
        double chromaBlue = ChromaBlueRed * red + ChromaBlueGreen * green + ChromaBlueBlue * blue;
        double chromaRed = ChromaRedRed * red + ChromaRedGreen * green + ChromaRedBlue * blue;

        double normalizedLuma = Math.Max(luma, LumaFloor);
        double keyBlue = chromaBlue / normalizedLuma;
        double keyRed = chromaRed / normalizedLuma;
        double strength = Math.Sqrt(keyBlue * keyBlue + keyRed * keyRed);
        if (strength < MinimumKeyChroma)
            throw new ArgumentException(
                "The key color is a neutral gray: it has no chrominance to cut against. Pass a screen color with some saturation.",
                nameof(options));

        double brightest = Math.Max(red, Math.Max(green, blue));
        return new ChromaKeyGeometry(
            ChromaBlue: keyBlue,
            ChromaRed: keyRed,
            InverseChroma: 1 / strength,
            SpillRed: red >= brightest,
            SpillGreen: green >= brightest,
            SpillBlue: blue >= brightest,
            Despill: despill,
            Inner: similarity,
            // A feather of zero is a hard edge, so there is no reciprocal to divide by.
            InverseRange: smoothness > 0 ? 1 / smoothness : 0);
    }

    /// <summary>One fraction of a dial, refused unless it is a finite 0–1 number.</summary>
    private static double FractionOf(double value, double min, double max, string name)
    {
        if (!double.IsFinite(value) || value < min || value > max)
            throw new ArgumentOutOfRangeException(name, value,
                $"The value must be a finite number from {min} through {max}.");
        return value;
    }

    /// <summary>One key channel clamped into 0–1; a NaN or infinite channel is refused rather than repaired.</summary>
    private static double ChannelOf(double channel, string name)
    {
        if (!double.IsFinite(channel))
            throw new ArgumentOutOfRangeException(name, channel, "The key color channel must be a finite number.");
        return Math.Clamp(channel, 0, 1);
    }

    // --- Layer access ---

    /// <summary>
    /// Resolves a layer this library may rewrite in place and hands back its pixels. A folder, an adjustment
    /// row, a live text or shape record and a web scene are refused rather than baked, because rewriting their
    /// pixels would silently retire the editable content that authored them; a layer locked against pixel or
    /// transparency edits is refused by the document's own rules, which this checks up front so a refusal never
    /// leaves a half-built automation draft behind.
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
    /// already packed, so this hands back the original object; a padded grid is copied once rather than keyed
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

    // --- Pixel arithmetic ---

    /// <summary>One 0–255 value rounded half away from zero and clamped, the way the rest of the port's pixel
    /// arithmetic lands on a byte. Adding the half and truncating is the same rounding as
    /// <see cref="Math.Round(double, MidpointRounding)"/> for the non-negative values every channel here holds,
    /// without the call in the middle of the pixel loop.</summary>
    private static byte ByteOf(double value) =>
        (byte)Math.Clamp((int)(value + 0.5), 0, 255);

    /// <summary>Straight color premultiplied by its own alpha and never brighter than that alpha allows, the
    /// invariant every <see cref="Surface"/> in the port holds.</summary>
    private static byte Premultiplied(double straight, int alpha) =>
        (byte)Math.Min(alpha, ByteOf(straight * alpha / 255.0));

    /// <summary>
    /// The resolved key: the comparison target in luma-normalized chrominance, its reciprocal strength, which of
    /// its three channels are its brightest (the ones its spill can land in), and the row of the matte curve the
    /// distance lands on.
    /// </summary>
    private readonly record struct ChromaKeyGeometry(
        double ChromaBlue,
        double ChromaRed,
        double InverseChroma,
        bool SpillRed,
        bool SpillGreen,
        bool SpillBlue,
        double Despill,
        double Inner,
        double InverseRange)
    {
        /// <summary>
        /// The matte for one distance: zero inside <see cref="Inner"/>, one past the feather, and a smoothstep
        /// between the two so neither end of the transition shows a crease. A feather width of zero collapses
        /// the transition to the step it is.
        /// </summary>
        public double MatteOf(double distance)
        {
            if (InverseRange <= 0) return distance <= Inner ? 0 : 1;
            double t = (distance - Inner) * InverseRange;
            if (t <= 0) return 0;
            if (t >= 1) return 1;
            return t * t * (3 - 2 * t);
        }
    }
}
