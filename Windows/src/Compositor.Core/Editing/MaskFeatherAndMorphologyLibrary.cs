namespace Compositor.Core;

/// <summary>
/// The five refinements <see cref="MaskFeatherAndMorphologyLibrary"/> can apply to one alpha channel.
/// <para>
/// Two of them are morphology — <see cref="Erode"/> and <see cref="Dilate"/> — and they move the edge of a
/// matte by taking the smallest or the largest coverage in a neighborhood. The other three reshape the edge
/// where it already is: <see cref="Feather"/> spreads it into a gradient, <see cref="Choke"/> hardens it, and
/// <see cref="Invert"/> swaps what is kept for what is cut.
/// </para>
/// </summary>
public enum AlphaMorphologyOperation
{
    /// <summary>
    /// Shrink the opaque region: every pixel takes the smallest coverage anywhere in its neighborhood, so the
    /// matte pulls inward by the radius. This is the operation that removes the white rim a cut-out keeps,
    /// because the rim is the half-covered band the matte selector left behind and erosion cuts it away.
    /// </summary>
    Erode,

    /// <summary>
    /// Grow the opaque region: every pixel takes the largest coverage in its neighborhood, so the matte pushes
    /// outward by the radius. It closes pinholes inside a subject and re-covers a matte that erosion went too
    /// far into, but it also re-admits the fringe erosion was there to remove.
    /// </summary>
    Dilate,

    /// <summary>
    /// Soften the edge: a separable box average of the radius spreads a hard cut into a ramp, which is what
    /// keeps a composited cut-out from looking like it was sliced out with scissors.
    /// </summary>
    Feather,

    /// <summary>
    /// Harden the edge: the coverage is remapped through a smoothstep between two cut points, so the ambiguous
    /// middle of a feathered edge is decided one way or the other and the matte pulls inward at the same time.
    /// </summary>
    Choke,

    /// <summary>
    /// Swap kept for cut: every coverage becomes its complement, which turns a matte into its hole and lets a
    /// matte authored for one side of a composite serve the other.
    /// </summary>
    Invert,
}

/// <summary>
/// What one refinement left the matte looking like, in pixels: how many it cut to nothing, how many it left
/// partly covered and how many it kept whole, plus how many actually moved.
/// <para>
/// Every pixel is counted exactly once, so the three coverage counts add up to the picture's pixel count.
/// <see cref="ChangedPixels"/> is the number of alpha bytes that came out different from the ones that went in,
/// which is what tells a caller whether the refinement did anything at all: a feather over an empty matte, an
/// erosion of a matte that is already zero and a choke of an already hard edge all leave it at zero and cost no
/// history step.
/// </para>
/// </summary>
/// <param name="TransparentPixels">Pixels the refinement left with no coverage at all.</param>
/// <param name="PartialPixels">Pixels left with partial coverage — the edge a feather creates or a choke removes.</param>
/// <param name="OpaquePixels">Pixels the refinement left fully covered.</param>
/// <param name="ChangedPixels">Pixels whose coverage differs from the coverage they arrived with.</param>
public readonly record struct AlphaRefineStats(int TransparentPixels, int PartialPixels, int OpaquePixels, int ChangedPixels)
{
    /// <summary>Every pixel the refinement looked at, which is the sum of the three coverage counts.</summary>
    public int TotalPixels => TransparentPixels + PartialPixels + OpaquePixels;

    /// <summary>Share of the picture left with no coverage, 0–1; an empty picture reports 0 rather than NaN.</summary>
    public double TransparentShare => TotalPixels == 0 ? 0 : (double)TransparentPixels / TotalPixels;

    /// <summary>Share of the picture left partly covered, 0–1 — how wide the soft edge ended up.</summary>
    public double PartialShare => TotalPixels == 0 ? 0 : (double)PartialPixels / TotalPixels;
}

/// <summary>
/// What <see cref="MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer"/> published: the layer it rewrote,
/// the grid the new asset holds, what the operation did to the matte, the radius it really used, and whether it
/// had to write anything at all.
/// </summary>
/// <param name="LayerId">The raster layer whose alpha was refined, unchanged.</param>
/// <param name="Width">Width of the rewritten asset, in pixels — the layer's own grid, never resampled.</param>
/// <param name="Height">Height of the rewritten asset, in pixels.</param>
/// <param name="Operation">The refinement that ran.</param>
/// <param name="RadiusPx">The radius the operation actually used, in pixels; choke and invert use none, so they
/// report zero rather than echoing a radius they ignored.</param>
/// <param name="Stats">What the refinement did to the layer's coverage.</param>
/// <param name="Changed">True when a new asset and one history step were published; false when every alpha byte
/// would have come back identical, so nothing was added to the undo stack.</param>
public sealed record AlphaRefineLayerResult(
    Guid LayerId, int Width, int Height, AlphaMorphologyOperation Operation, int RadiusPx, AlphaRefineStats Stats,
    bool Changed);

/// <summary>
/// Alpha-channel refinement for cut-outs and mattes: the feather, erode, dilate, choke and invert steps a
/// composite needs after a mask or a matte has been selected but before it is trusted at the edge.
/// <para>
/// Every operation here touches exactly one channel. The RGB bytes of a picture go through untouched — the color
/// of every pixel is the color it arrived with — and only coverage is rewritten, which is the whole point: a
/// cut-out does not need its subject repainted, it needs its edge moved. Because the edge is the only thing that
/// changes, the operations compose: erode to cut a fringe off, feather to soften what is left, and choke to pull
/// a feathered edge back down to a hard one all act on the same numbers in the same units, coverage 0–255, so
/// the order they are applied in reads off the picture rather than off their own parameters.
/// </para>
/// <para>
/// The morphology is a square neighborhood: <see cref="ErodeAlphaRgba"/> and <see cref="DilateAlphaRgba"/> take
/// the smallest and the largest coverage within <c>radiusPx</c> pixels in both directions, which pulls a matte in
/// or pushes it out by exactly that many pixels on every side. Both run as two exact one-dimensional passes —
/// rows, then columns — because the minimum of a row of minima is the minimum of the square, and the same holds
/// for the maximum. That turns a neighborhood that would otherwise cost <c>(2r+1)²</c> comparisons per pixel into
/// two sliding windows, so a full-frame erosion at radius 20 costs the same as one at radius 1, and the whole
/// library stays interactive on a 4K layer. The windows hold their border with the edge pixel rather than a zero,
/// so a matte that reaches the frame edge is cut inward from it instead of dissolving against it.
/// </para>
/// <para>
/// <see cref="FeatherAlphaRgba"/> is a separable box of the same radius: a horizontal average, then a vertical one,
/// both edge-clamped. One box pass spreads a hard step into a ramp of width <c>2r+1</c> centered on the step, which
/// is the classic feather; the sum runs in an integer accumulator, so it is exact and has no drift over a long row.
/// <see cref="ChokeAlphaRgba"/> is the opposite move and does not need a radius at all: it remaps coverage through a
/// smoothstep between two cut points, so everything under the low cut is decided transparent, everything over the
/// high cut is decided opaque, and only the band between them keeps a gradient. <see cref="InvertAlphaRgba"/> swaps
/// kept for cut.
/// </para>
/// <para>
/// Two entry points per operation. The <c>*Rgba</c> methods refine a caller's own tightly packed RGBA8 buffer and
/// write a complete picture to the destination, copying RGB and replacing alpha; source and destination may be the
/// same buffer, which is what an in-place filter call needs. <see cref="ApplyAlphaRefineToLayer"/> reads one raster
/// layer of a document, refines its coverage and publishes the result as the layer's new asset on exactly one
/// undoable step, leaving the layer's id, name, placement, masks, effects and keyframes alone.
/// </para>
/// <para>
/// A buffer is expected to hold the color the picture is meant to show. The layer path stores premultiplied pixels,
/// the way every <see cref="Surface"/> in the port does, so it unpremultiplies the layer once, hands the straight
/// picture to the same pixel loop and premultiplies the result back; the color of a pixel is therefore identical
/// before and after, and the stored invariant that no channel is brighter than its own coverage still holds.
/// Arguments are validated rather than repaired: a buffer too small for the grid it describes, a radius outside
/// the published range, a cut outside 0–1 or a low cut that does not sit below its high cut is refused with the
/// exception that names it, and an operation on a layer that cannot take one returns <see langword="null"/> with
/// the document untouched.
/// </para>
/// </summary>
public static class MaskFeatherAndMorphologyLibrary
{
    // --- Published limits and defaults: the MCP schema and the tests read these ---

    /// <summary>Smallest radius, in pixels. Zero is legal everywhere and is the identity for every operation that
    /// takes a radius, so a caller can pass a dial straight through without special-casing it.</summary>
    public const int MinRadius = 0;

    /// <summary>
    /// Largest radius, in pixels. A feather this wide already spreads across a quarter of a 4K frame, and past it
    /// a box is no longer an edge treatment; keeping the ceiling here is what lets the sliding windows stay in
    /// fixed integer arithmetic.
    /// </summary>
    public const int MaxRadius = 100;

    /// <summary>The radius a cut-out edge usually wants: two pixels of erosion clears the fringe a matte selector
    /// leaves without eating into the subject.</summary>
    public const int DefaultRadius = 2;

    /// <summary>Lowest choke cut: coverage at or under it is decided fully transparent.</summary>
    public const double MinCut = 0;

    /// <summary>Highest choke cut: coverage at or over it is decided fully opaque.</summary>
    public const double MaxCut = 1;

    /// <summary>The choke's low cut by default: everything under a fifth of full coverage is edge noise rather than
    /// subject, so it goes.</summary>
    public const double DefaultLowCut = 0.2;

    /// <summary>The choke's high cut by default: anything over four fifths is subject, so it becomes solid.</summary>
    public const double DefaultHighCut = 0.8;

    /// <summary>History label every layer refinement publishes its single step under.</summary>
    private const string Operation = "MaskMorphology";

    /// <summary>The name a reply and an error list the <paramref name="operation"/> under.</summary>
    /// <param name="operation">The refinement to name.</param>
    /// <returns>The operation's advertised spelling, camel free and lowercase.</returns>
    public static string Name(AlphaMorphologyOperation operation) => operation switch
    {
        AlphaMorphologyOperation.Dilate => "dilate",
        AlphaMorphologyOperation.Feather => "feather",
        AlphaMorphologyOperation.Choke => "choke",
        AlphaMorphologyOperation.Invert => "invert",
        _ => "erode",
    };

    /// <summary>
    /// Reads an operation name the way a client spells it. The advertised names are <c>erode</c>, <c>dilate</c>,
    /// <c>feather</c>, <c>choke</c> and <c>invert</c>; the everyday synonyms an agent reaches for —
    /// <c>shrink</c>, <c>contract</c>, <c>grow</c>, <c>expand</c>, <c>blur</c>, <c>soften</c>, <c>harden</c>,
    /// <c>inverse</c> — resolve to the same five, and case, spaces and punctuation are ignored.
    /// </summary>
    /// <param name="name">The spelling to read; may be <see langword="null"/>.</param>
    /// <param name="operation">The refinement it names, or <see cref="AlphaMorphologyOperation.Erode"/> when it
    /// names none.</param>
    /// <returns>True when <paramref name="name"/> named one of the five.</returns>
    public static bool TryParseName(string? name, out AlphaMorphologyOperation operation)
    {
        operation = AlphaMorphologyOperation.Erode;
        if (string.IsNullOrWhiteSpace(name)) return false;
        switch (new string([.. name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]))
        {
            case "erode" or "erosion" or "shrink" or "contract":
                operation = AlphaMorphologyOperation.Erode;
                return true;
            case "dilate" or "dilation" or "grow" or "expand" or "spread":
                operation = AlphaMorphologyOperation.Dilate;
                return true;
            case "feather" or "blur" or "soften" or "soft":
                operation = AlphaMorphologyOperation.Feather;
                return true;
            case "choke" or "harden" or "sharpen":
                operation = AlphaMorphologyOperation.Choke;
                return true;
            case "invert" or "inverse":
                operation = AlphaMorphologyOperation.Invert;
                return true;
            default:
                return false;
        }
    }

    // --- Morphology ---

    /// <summary>
    /// Shrinks the opaque region of one tightly packed RGBA8 picture by <paramref name="radiusPx"/> pixels on every
    /// side, writing the result with the RGB bytes untouched.
    /// <para>
    /// Every pixel takes the smallest alpha anywhere in the square of radius <paramref name="radiusPx"/> around it,
    /// which is the morphological erosion of the matte: a fully covered region loses a band of exactly that width
    /// from its boundary, an interior pinhole narrower than the window closes, and a half-covered fringe — the white
    /// or dark rim a cut-out keeps from its background — is cut away entirely once the radius reaches its width.
    /// The value at the frame border is carried outward rather than replaced with zero, so a matte that reaches the
    /// edge is trimmed inward by the radius instead of dissolving along the frame.
    /// </para>
    /// <para>
    /// The picture is read before it is written, so <paramref name="sourceRgba"/> and <paramref name="destRgba"/> may
    /// be the same buffer.
    /// </para>
    /// </summary>
    /// <param name="sourceRgba">The picture to erode, RGBA8 rows of <c>width * 4</c> bytes with no padding.</param>
    /// <param name="destRgba">Where the eroded picture goes; may be the same buffer as <paramref name="sourceRgba"/>.</param>
    /// <param name="width">Picture width in pixels, one or more.</param>
    /// <param name="height">Picture height in pixels, one or more.</param>
    /// <param name="radiusPx">Neighborhood radius in pixels, <see cref="MinRadius"/> through <see cref="MaxRadius"/>.</param>
    /// <returns>What the erosion left the matte looking like.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is less
    /// than one, or <paramref name="radiusPx"/> is outside the published range.</exception>
    /// <exception cref="ArgumentException">A buffer holds fewer than <c>width * height * 4</c> bytes.</exception>
    public static AlphaRefineStats ErodeAlphaRgba(
        ReadOnlySpan<byte> sourceRgba, Span<byte> destRgba, int width, int height, int radiusPx) =>
        ExtremumAlphaRgba(sourceRgba, destRgba, width, height, radiusPx, dilate: false, nameof(radiusPx));

    /// <summary>
    /// Grows the opaque region of one tightly packed RGBA8 picture by <paramref name="radiusPx"/> pixels on every
    /// side, writing the result with the RGB bytes untouched.
    /// <para>
    /// Every pixel takes the largest alpha in the square of radius <paramref name="radiusPx"/> around it — the
    /// morphological dilation of the matte. It closes holes inside a subject, fills the seam a matte left between
    /// two neighboring regions, and re-covers what an erosion one size too large cut away. It is the inverse move
    /// in shape but not in effect: the fringe an erosion removed is not restored by the dilation that follows it,
    /// because the fringe's coverage was already cut to zero.
    /// </para>
    /// <para>
    /// The picture is read before it is written, so <paramref name="sourceRgba"/> and <paramref name="destRgba"/> may
    /// be the same buffer.
    /// </para>
    /// </summary>
    /// <param name="sourceRgba">The picture to dilate, RGBA8 rows of <c>width * 4</c> bytes with no padding.</param>
    /// <param name="destRgba">Where the dilated picture goes; may be the same buffer as <paramref name="sourceRgba"/>.</param>
    /// <param name="width">Picture width in pixels, one or more.</param>
    /// <param name="height">Picture height in pixels, one or more.</param>
    /// <param name="radiusPx">Neighborhood radius in pixels, <see cref="MinRadius"/> through <see cref="MaxRadius"/>.</param>
    /// <returns>What the dilation left the matte looking like.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is less
    /// than one, or <paramref name="radiusPx"/> is outside the published range.</exception>
    /// <exception cref="ArgumentException">A buffer holds fewer than <c>width * height * 4</c> bytes.</exception>
    public static AlphaRefineStats DilateAlphaRgba(
        ReadOnlySpan<byte> sourceRgba, Span<byte> destRgba, int width, int height, int radiusPx) =>
        ExtremumAlphaRgba(sourceRgba, destRgba, width, height, radiusPx, dilate: true, nameof(radiusPx));

    // --- Feather ---

    /// <summary>
    /// Softens the edge of one tightly packed RGBA8 picture over <paramref name="radiusPx"/> pixels, writing the
    /// result with the RGB bytes untouched.
    /// <para>
    /// The alpha channel is box-averaged horizontally and then vertically, each over a window of
    /// <c>2 * radiusPx + 1</c> pixels, which spreads a hard step into a ramp that wide centered on the original edge.
    /// That is the classic feather: the matte still covers the same area, so nothing in the picture moves, but the
    /// transition is now a gradient instead of a staircase and the composite stops showing the cut. The rows and
    /// columns at the frame edge are averaged with the edge pixel repeated, so a matte that is fully opaque to the
    /// border stays fully opaque there instead of being darkened by an imaginary transparent margin.
    /// </para>
    /// <para>
    /// The picture is read before it is written, so <paramref name="sourceRgba"/> and <paramref name="destRgba"/> may
    /// be the same buffer.
    /// </para>
    /// </summary>
    /// <param name="sourceRgba">The picture to feather, RGBA8 rows of <c>width * 4</c> bytes with no padding.</param>
    /// <param name="destRgba">Where the feathered picture goes; may be the same buffer as
    /// <paramref name="sourceRgba"/>.</param>
    /// <param name="width">Picture width in pixels, one or more.</param>
    /// <param name="height">Picture height in pixels, one or more.</param>
    /// <param name="radiusPx">Feather radius in pixels, <see cref="MinRadius"/> through <see cref="MaxRadius"/>.</param>
    /// <returns>What the feather left the matte looking like.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is less
    /// than one, or <paramref name="radiusPx"/> is outside the published range.</exception>
    /// <exception cref="ArgumentException">A buffer holds fewer than <c>width * height * 4</c> bytes.</exception>
    public static AlphaRefineStats FeatherAlphaRgba(
        ReadOnlySpan<byte> sourceRgba, Span<byte> destRgba, int width, int height, int radiusPx)
    {
        Validate(sourceRgba, destRgba, width, height);
        ValidateRadius(radiusPx, nameof(radiusPx));
        var plane = AlphaPlane(sourceRgba, width, height);
        var refined = radiusPx == 0 ? plane : BoxPlane(plane, width, height, radiusPx);
        return Publish(sourceRgba, destRgba, refined);
    }

    // --- Choke and invert ---

    /// <summary>
    /// Hardens the edge of one tightly packed RGBA8 picture between two cut points, writing the result with the RGB
    /// bytes untouched.
    /// <para>
    /// Coverage is remapped through a smoothstep from <paramref name="lowCut"/> to <paramref name="highCut"/>: alpha
    /// at or under the low cut becomes zero, alpha at or over the high cut becomes opaque, and the band between the
    /// two keeps a gradient that is steeper than the original. Deciding the ambiguous middle of a feathered edge is
    /// what removes the halo a soft matte leaves around a subject, and because the low cut lands on zero the matte
    /// also pulls inward, which is the "choke" every matte tool offers.
    /// </para>
    /// </summary>
    /// <param name="sourceRgba">The picture to harden, RGBA8 rows of <c>width * 4</c> bytes with no padding.</param>
    /// <param name="destRgba">Where the hardened picture goes; may be the same buffer as
    /// <paramref name="sourceRgba"/>.</param>
    /// <param name="width">Picture width in pixels, one or more.</param>
    /// <param name="height">Picture height in pixels, one or more.</param>
    /// <param name="lowCut">Coverage at or under which a pixel is decided fully transparent, as a 0–1 fraction.
    /// The default is <see cref="DefaultLowCut"/>.</param>
    /// <param name="highCut">Coverage at or over which a pixel is decided fully opaque, as a 0–1 fraction, strictly
    /// above <paramref name="lowCut"/>. The default is <see cref="DefaultHighCut"/>.</param>
    /// <returns>What the choke left the matte looking like.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is less
    /// than one, or a cut is not a finite number inside 0–1.</exception>
    /// <exception cref="ArgumentException">A buffer holds fewer than <c>width * height * 4</c> bytes, or
    /// <paramref name="lowCut"/> does not sit strictly below <paramref name="highCut"/>.</exception>
    public static AlphaRefineStats ChokeAlphaRgba(
        ReadOnlySpan<byte> sourceRgba,
        Span<byte> destRgba,
        int width,
        int height,
        double lowCut = DefaultLowCut,
        double highCut = DefaultHighCut)
    {
        Validate(sourceRgba, destRgba, width, height);
        var cuts = ResolveCuts(lowCut, highCut);
        var plane = AlphaPlane(sourceRgba, width, height);
        for (int index = 0; index < plane.Length; index++)
        {
            double fraction = plane[index] / 255.0;
            double position = (fraction - cuts.Low) / (cuts.High - cuts.Low);
            // The smoothstep decides the middle softly and both ends exactly, so a 0 stays 0, a 255 stays 255 and
            // no pixel outside the band is nudged off the value its neighbor already has.
            double hardened = position <= 0 ? 0 : position >= 1 ? 1 : position * position * (3 - 2 * position);
            plane[index] = (byte)(int)(hardened * 255 + 0.5);
        }
        return Publish(sourceRgba, destRgba, plane);
    }

    /// <summary>
    /// Inverts the coverage of one tightly packed RGBA8 picture, writing the result with the RGB bytes untouched.
    /// <para>
    /// Every alpha becomes its complement, so what the matte kept is now what it cuts and the other way around. This
    /// is how one matte serves both sides of a composite: the matte that isolates a subject also isolates the hole
    /// it was cut out of, and no second selection has to be drawn for it.
    /// </para>
    /// </summary>
    /// <param name="sourceRgba">The picture to invert, RGBA8 rows of <c>width * 4</c> bytes with no padding.</param>
    /// <param name="destRgba">Where the inverted picture goes; may be the same buffer as
    /// <paramref name="sourceRgba"/>.</param>
    /// <param name="width">Picture width in pixels, one or more.</param>
    /// <param name="height">Picture height in pixels, one or more.</param>
    /// <returns>What the inversion left the matte looking like.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is less
    /// than one.</exception>
    /// <exception cref="ArgumentException">A buffer holds fewer than <c>width * height * 4</c> bytes.</exception>
    public static AlphaRefineStats InvertAlphaRgba(
        ReadOnlySpan<byte> sourceRgba, Span<byte> destRgba, int width, int height)
    {
        Validate(sourceRgba, destRgba, width, height);
        var plane = AlphaPlane(sourceRgba, width, height);
        for (int index = 0; index < plane.Length; index++) plane[index] = (byte)(255 - plane[index]);
        return Publish(sourceRgba, destRgba, plane);
    }

    // --- Dispatch ---

    /// <summary>
    /// Runs any of the five refinements over one tightly packed RGBA8 picture, which is the single call the layer
    /// path and the MCP tool make.
    /// <para>
    /// The dials are read only by the operations that use them: <paramref name="radiusPx"/> by
    /// <see cref="AlphaMorphologyOperation.Erode"/>, <see cref="AlphaMorphologyOperation.Dilate"/> and
    /// <see cref="AlphaMorphologyOperation.Feather"/>, and <paramref name="lowCut"/> and
    /// <paramref name="highCut"/> by <see cref="AlphaMorphologyOperation.Choke"/>. A dial an operation does not read
    /// is not validated, so a caller that passes a radius along with an inversion is not refused for it.
    /// </para>
    /// </summary>
    /// <param name="sourceRgba">The picture to refine, RGBA8 rows of <c>width * 4</c> bytes with no padding.</param>
    /// <param name="destRgba">Where the refined picture goes; may be the same buffer as
    /// <paramref name="sourceRgba"/>.</param>
    /// <param name="width">Picture width in pixels, one or more.</param>
    /// <param name="height">Picture height in pixels, one or more.</param>
    /// <param name="operation">The refinement to run.</param>
    /// <param name="radiusPx">Radius in pixels for the operations that take one; ignored by choke and invert.</param>
    /// <param name="lowCut">Choke's low cut, ignored by every other operation.</param>
    /// <param name="highCut">Choke's high cut, ignored by every other operation.</param>
    /// <returns>What the refinement left the matte looking like.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A dimension is less than one, or a dial an operation reads is
    /// outside its published range.</exception>
    /// <exception cref="ArgumentException">A buffer is too small for the grid it describes, or choke's low cut does
    /// not sit strictly below its high cut.</exception>
    public static AlphaRefineStats ApplyAlphaRefineRgba(
        ReadOnlySpan<byte> sourceRgba,
        Span<byte> destRgba,
        int width,
        int height,
        AlphaMorphologyOperation operation,
        int radiusPx = DefaultRadius,
        double lowCut = DefaultLowCut,
        double highCut = DefaultHighCut) => operation switch
    {
        AlphaMorphologyOperation.Dilate => DilateAlphaRgba(sourceRgba, destRgba, width, height, radiusPx),
        AlphaMorphologyOperation.Feather => FeatherAlphaRgba(sourceRgba, destRgba, width, height, radiusPx),
        AlphaMorphologyOperation.Choke => ChokeAlphaRgba(sourceRgba, destRgba, width, height, lowCut, highCut),
        AlphaMorphologyOperation.Invert => InvertAlphaRgba(sourceRgba, destRgba, width, height),
        _ => ErodeAlphaRgba(sourceRgba, destRgba, width, height, radiusPx),
    };

    // --- The layer path ---

    /// <summary>
    /// Refines the alpha of one raster layer of <paramref name="doc"/> and publishes the result as that layer's new
    /// asset on exactly one undoable step.
    /// <para>
    /// The layer keeps its id, name, placement, masks, effects and keyframes; only the coverage of its stored pixels
    /// changes, at its own size and with no resampling, so nothing in the picture moves by a fraction of a pixel. The
    /// step is labelled <c>MaskMorphology</c> in the history, and a single <see cref="EditorDocument.Undo"/> puts the
    /// previous asset back. The edit runs through the automation draft, which validates the manifest of the fork
    /// before anything is committed, so a document can never be left describing a layer whose asset the manifest does
    /// not agree with.
    /// </para>
    /// <para>
    /// The stored pixels are premultiplied, so the layer's coverage cannot be rewritten without touching its bytes:
    /// the layer is unpremultiplied once, the straight picture goes through the same pixel loop the buffer methods
    /// use, and the result is premultiplied back. The color of every pixel is therefore exactly the color it had, no
    /// channel ends up brighter than the coverage under it, and the newly transparent band an erosion cuts away is
    /// stored as all zeroes — which is what stops a sampler from dragging the fringe back in as a light rim.
    /// </para>
    /// <para>
    /// A group, an adjustment row, live text, a shape, a web scene, a layer with no stored pixels, a layer locked
    /// against pixel or transparency edits, and a document in the middle of a text draft are all refused with
    /// <see langword="null"/> and nothing written. When the refinement would leave every alpha byte exactly as it
    /// found it, the result reports <see cref="AlphaRefineLayerResult.Changed"/> false and no history step is added.
    /// </para>
    /// </summary>
    /// <param name="doc">Document to edit.</param>
    /// <param name="layerId">The raster layer whose alpha is refined.</param>
    /// <param name="operation">The refinement to run, spelled as <see cref="TryParseName"/> reads it.</param>
    /// <param name="radiusPx">Radius in pixels for the operations that take one; ignored by choke and invert.</param>
    /// <param name="lowCut">Choke's low cut, ignored by every other operation.</param>
    /// <param name="highCut">Choke's high cut, ignored by every other operation.</param>
    /// <returns>What was published, or <see langword="null"/> when the layer or the document refused the edit, in
    /// which case nothing was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="operation"/> names none of the five refinements, or
    /// choke's low cut does not sit strictly below its high cut.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A dial the operation reads is outside its published range.</exception>
    public static AlphaRefineLayerResult? ApplyAlphaRefineToLayer(
        EditorDocument doc,
        Guid layerId,
        string operation,
        int radiusPx = DefaultRadius,
        double lowCut = DefaultLowCut,
        double highCut = DefaultHighCut)
    {
        ArgumentNullException.ThrowIfNull(doc);
        // The operation and its dials are resolved before the layer is looked for, so a bad request is always
        // reported as a bad request rather than as a missing layer.
        if (!TryParseName(operation, out var kind))
            throw new ArgumentException($"'{operation}' is not an alpha refinement; use {Names()}.", nameof(operation));
        int radius = RadiusUsedBy(kind, radiusPx);
        if (kind == AlphaMorphologyOperation.Choke) ResolveCuts(lowCut, highCut);

        if (!TryReadEditableRaster(doc, layerId, out var stored)) return null;

        int width = stored.Width, height = stored.Height;
        var straight = Unpremultiplied(stored);
        var refined = new byte[straight.Length];
        var stats = ApplyAlphaRefineRgba(straight, refined, width, height, kind, radiusPx, lowCut, highCut);
        // Nothing moved: the same asset stays in place and the history does not grow by a step that changed nothing.
        if (stats.ChangedPixels == 0)
            return new AlphaRefineLayerResult(layerId, width, height, kind, radius, stats, Changed: false);

        var image = Premultiplied(refined, width, height);
        bool written = false;
        var edit = doc.PrepareAutomation(draft => written = draft.ReplaceLayerImage(layerId, image), Operation);
        if (!written || !edit.Commit()) return null;
        return new AlphaRefineLayerResult(layerId, width, height, kind, radius, stats, Changed: true);
    }

    // --- Validation ---

    /// <summary>The advertised names, in the order a reply and an error list them.</summary>
    private static string Names() => string.Join(", ", Enum.GetValues<AlphaMorphologyOperation>().Select(Name));

    /// <summary>
    /// The radius an operation really uses: the caller's for the three that take one — validated here, once, so the
    /// pixel loop never branches on a bad argument — and zero for choke and invert, which reshape coverage without
    /// looking at a neighborhood.
    /// </summary>
    private static int RadiusUsedBy(AlphaMorphologyOperation operation, int radiusPx)
    {
        if (operation is not (AlphaMorphologyOperation.Erode or AlphaMorphologyOperation.Dilate
            or AlphaMorphologyOperation.Feather)) return 0;
        ValidateRadius(radiusPx, nameof(radiusPx));
        return radiusPx;
    }

    /// <summary>One radius, refused with its published range rather than clamped behind the caller's back.</summary>
    private static void ValidateRadius(int radiusPx, string name)
    {
        if (radiusPx < MinRadius || radiusPx > MaxRadius)
            throw new ArgumentOutOfRangeException(name, radiusPx,
                $"The radius must be from {MinRadius} through {MaxRadius} pixels.");
    }

    /// <summary>
    /// The two choke cut points, in 0–1 coverage, refused unless they are finite, inside the published range and the
    /// low one really is below the high one — a band of zero width would be a division by zero rather than a cut.
    /// </summary>
    private static (double Low, double High) ResolveCuts(double lowCut, double highCut)
    {
        if (!double.IsFinite(lowCut) || lowCut < MinCut || lowCut > MaxCut)
            throw new ArgumentOutOfRangeException(nameof(lowCut), lowCut,
                $"The low cut must be a finite fraction from {MinCut} through {MaxCut}.");
        if (!double.IsFinite(highCut) || highCut < MinCut || highCut > MaxCut)
            throw new ArgumentOutOfRangeException(nameof(highCut), highCut,
                $"The high cut must be a finite fraction from {MinCut} through {MaxCut}.");
        if (lowCut >= highCut)
            throw new ArgumentException(
                $"The low cut ({lowCut}) must sit strictly below the high cut ({highCut}).", nameof(highCut));
        return (lowCut, highCut);
    }

    /// <summary>
    /// The grid and the two buffers, validated together before any pixel is touched. Every buffer check is done in
    /// 64-bit so a grid whose byte count does not fit an <see cref="int"/> is refused for being too small rather than
    /// wrapping into a length that passes.
    /// </summary>
    private static void Validate(ReadOnlySpan<byte> sourceRgba, Span<byte> destRgba, int width, int height)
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
    }

    // --- Pixel planes ---

    /// <summary>The alpha channel of one packed picture as its own plane, one byte per pixel.</summary>
    private static byte[] AlphaPlane(ReadOnlySpan<byte> sourceRgba, int width, int height)
    {
        int count = checked((int)((long)width * height));
        var plane = new byte[count];
        for (int index = 0; index < count; index++) plane[index] = sourceRgba[index * 4 + 3];
        return plane;
    }

    /// <summary>
    /// Copies the picture into <paramref name="destRgba"/> and replaces its alpha with
    /// <paramref name="refined"/>, counting what the new matte looks like. The copy moves the color in one block —
    /// which is what makes a full-frame plate cheap — and each pixel's old coverage is read immediately before its new
    /// one is written, so the two buffers may be the same one.
    /// </summary>
    private static AlphaRefineStats Publish(
        ReadOnlySpan<byte> sourceRgba, Span<byte> destRgba, ReadOnlySpan<byte> refined)
    {
        int count = refined.Length;
        sourceRgba[..(count * 4)].CopyTo(destRgba);
        int transparent = 0, partial = 0, opaque = 0, changed = 0;
        for (int index = 0; index < count; index++)
        {
            int at = index * 4 + 3;
            byte before = sourceRgba[at], alpha = refined[index];
            destRgba[at] = alpha;
            if (alpha != before) changed++;
            if (alpha == 0) transparent++;
            else if (alpha == 255) opaque++;
            else partial++;
        }
        return new AlphaRefineStats(transparent, partial, opaque, changed);
    }

    // --- Morphology: two exact one-dimensional window passes ---

    /// <summary>
    /// Erosion or dilation of one alpha plane, run as a window pass over the rows and then over the columns. The
    /// minimum of a row of minima is the minimum of the square and the same identity holds for the maximum, so the
    /// two one-dimensional passes are not an approximation of the neighborhood — they are exactly it, at two
    /// comparisons per pixel instead of <c>(2r+1)²</c>.
    /// </summary>
    private static AlphaRefineStats ExtremumAlphaRgba(
        ReadOnlySpan<byte> sourceRgba,
        Span<byte> destRgba,
        int width,
        int height,
        int radiusPx,
        bool dilate,
        string radiusName)
    {
        Validate(sourceRgba, destRgba, width, height);
        ValidateRadius(radiusPx, radiusName);
        var plane = AlphaPlane(sourceRgba, width, height);
        var refined = radiusPx == 0 ? plane : ExtremumPlane(plane, width, height, radiusPx, dilate);
        return Publish(sourceRgba, destRgba, refined);
    }

    /// <summary>
    /// The whole square neighborhood's smallest or largest alpha, for every pixel of the plane. Rows are filtered
    /// first into a scratch plane, then columns are gathered out of that plane, filtered and scattered back; gathering
    /// a column costs one pass over the plane per column but keeps the window itself identical for both directions.
    /// </summary>
    private static byte[] ExtremumPlane(byte[] plane, int width, int height, int radius, bool dilate)
    {
        int window = 2 * radius + 1;
        var horizontal = new byte[plane.Length];
        int rowPadded = width + 2 * radius, columnPadded = height + 2 * radius;
        var padded = new byte[Math.Max(rowPadded, columnPadded)];
        var queue = new int[padded.Length];
        for (int y = 0; y < height; y++)
        {
            WindowExtremum(plane.AsSpan(y * width, width), padded.AsSpan(0, rowPadded), queue,
                horizontal.AsSpan(y * width, width), window, dilate);
        }

        var vertical = new byte[horizontal.Length];
        var column = new byte[height];
        var filtered = new byte[height];
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++) column[y] = horizontal[y * width + x];
            WindowExtremum(column, padded.AsSpan(0, columnPadded), queue, filtered, window, dilate);
            for (int y = 0; y < height; y++) vertical[y * width + x] = filtered[y];
        }
        return vertical;
    }

    /// <summary>
    /// One line's sliding-window minimum or maximum. The line is extended outward by the radius — the border pixel
    /// repeated, so the frame edge keeps its own value instead of being pulled toward zero — and then walked once,
    /// with a monotone queue of candidate indices whose front is always the extremum of the current window. Each
    /// index enters and leaves the queue at most once, which is what makes the pass linear in the line's length.
    /// </summary>
    /// <param name="line">The line to filter, clamped at both ends.</param>
    /// <param name="padded">Scratch space of at least <c>line.Length + 2 * radius</c> bytes.</param>
    /// <param name="queue">Scratch space of at least <paramref name="padded"/>'s length indices.</param>
    /// <param name="output">Where the filtered line goes, <c>line.Length</c> bytes.</param>
    /// <param name="window">Filter width in pixels, <c>2 * radius + 1</c>.</param>
    /// <param name="dilate">True for the maximum, false for the minimum.</param>
    private static void WindowExtremum(
        ReadOnlySpan<byte> line, Span<byte> padded, Span<int> queue, Span<byte> output, int window, bool dilate)
    {
        int radius = window / 2, width = line.Length, length = width + 2 * radius;
        for (int index = 0; index < radius; index++)
        {
            padded[index] = line[0];
            padded[radius + width + index] = line[width - 1];
        }
        line.CopyTo(padded[radius..]);

        int head = 0, tail = 0;
        for (int index = 0; index < length; index++)
        {
            byte value = padded[index];
            // Everything the new value beats at the back of the queue can never be the extremum of any window this
            // value sits in, so it is dropped now rather than compared again on every following pixel.
            while (tail > head && (dilate ? padded[queue[tail - 1]] <= value : padded[queue[tail - 1]] >= value)) tail--;
            queue[tail++] = index;
            if (queue[head] + window <= index) head++;
            if (index >= window - 1) output[index - window + 1] = padded[queue[head]];
        }
    }

    // --- Feather: a separable box ---

    /// <summary>The alpha plane after one horizontal and one vertical box average of the radius.</summary>
    private static byte[] BoxPlane(byte[] plane, int width, int height, int radius)
    {
        var horizontal = new byte[plane.Length];
        for (int y = 0; y < height; y++)
            BoxLine(plane.AsSpan(y * width, width), horizontal.AsSpan(y * width, width), radius);

        var vertical = new byte[plane.Length];
        var column = new byte[height];
        var averaged = new byte[height];
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++) column[y] = horizontal[y * width + x];
            BoxLine(column, averaged, radius);
            for (int y = 0; y < height; y++) vertical[y * width + x] = averaged[y];
        }
        return vertical;
    }

    /// <summary>
    /// One line's box average. The sum is carried from pixel to pixel — one value leaves the window and one enters —
    /// so the pass is one addition and one subtraction per pixel and the result is exact; the window is clamped at
    /// both ends, so an edge pixel is averaged against itself as often as the radius demands and a uniform line comes
    /// back uniform instead of falling off toward the frame.
    /// </summary>
    private static void BoxLine(ReadOnlySpan<byte> line, Span<byte> output, int radius)
    {
        int window = 2 * radius + 1, last = line.Length - 1, sum = 0;
        for (int offset = -radius; offset <= radius; offset++) sum += line[Math.Clamp(offset, 0, last)];
        for (int index = 0; index < line.Length; index++)
        {
            output[index] = (byte)((sum + radius) / window);
            sum += line[Math.Clamp(index + radius + 1, 0, last)] - line[Math.Clamp(index - radius, 0, last)];
        }
    }

    // --- Premultiplied storage ---

    /// <summary>
    /// One layer's stored pixels as the straight picture the pixel loop works on: the color of a pixel recovered by
    /// dividing out the coverage it was stored with. A fully covered pixel needs no division at all, which is the
    /// branch that keeps a full-frame plate at full speed; a pixel with no coverage has no color to recover and stays
    /// at zero. A padded grid is repacked to <c>width * 4</c> bytes on the way.
    /// </summary>
    private static byte[] Unpremultiplied(Surface stored)
    {
        var straight = new byte[checked(stored.Width * stored.Height * 4)];
        for (int y = 0; y < stored.Height; y++)
        {
            int row = y * stored.Stride, target = y * stored.Width * 4;
            for (int x = 0; x < stored.Width; x++)
            {
                int at = row + x * 4, to = target + x * 4;
                int alpha = stored.Pixels[at + 3];
                if (alpha == 0) continue;
                if (alpha == 255)
                {
                    straight[to] = stored.Pixels[at];
                    straight[to + 1] = stored.Pixels[at + 1];
                    straight[to + 2] = stored.Pixels[at + 2];
                }
                else
                {
                    double scale = 255.0 / alpha;
                    straight[to] = Straight(stored.Pixels[at], scale);
                    straight[to + 1] = Straight(stored.Pixels[at + 1], scale);
                    straight[to + 2] = Straight(stored.Pixels[at + 2], scale);
                }
                straight[to + 3] = (byte)alpha;
            }
        }
        return straight;
    }

    /// <summary>One premultiplied channel recovered as its straight value, rounded and never past white.</summary>
    private static byte Straight(byte channel, double scale) =>
        (byte)Math.Min(255, (int)Math.Round(channel * scale, MidpointRounding.AwayFromZero));

    /// <summary>
    /// A straight picture stored the way every <see cref="Surface"/> in the port holds pixels: color multiplied by
    /// coverage and never brighter than it. A pixel the refinement cut to nothing is stored as all zeroes, so no
    /// sampler can pull its old color back in as a rim.
    /// </summary>
    private static Surface Premultiplied(ReadOnlySpan<byte> straight, int width, int height)
    {
        var surface = new Surface(width, height);
        for (long offset = 0; offset < (long)width * height * 4; offset += 4)
        {
            int at = (int)offset, alpha = straight[at + 3];
            for (int channel = 0; channel < 3; channel++)
                surface.Pixels[at + channel] = (byte)Math.Min(alpha, (int)(straight[at + channel] * alpha / 255.0 + 0.5));
            surface.Pixels[at + 3] = (byte)alpha;
        }
        return surface;
    }

    // --- Layer access ---

    /// <summary>
    /// Resolves a layer this library may rewrite in place and hands back its pixels. A folder, an adjustment row, a
    /// live text or shape record and a web scene are refused rather than baked, because rewriting their pixels would
    /// silently retire the editable content that authored them; a layer locked against pixel or transparency edits is
    /// refused by the document's own rules, which this checks up front so a refusal never leaves a half-built
    /// automation draft behind.
    /// </summary>
    private static bool TryReadEditableRaster(EditorDocument doc, Guid layerId, out Surface stored)
    {
        stored = null!;
        if (doc.ActiveTextDraft is not null) return false;
        var layer = doc.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId);
        if (layer is null || layer.IsGroupOrFalse || layer.Adjustment is not null || layer.Text is not null
            || layer.Shape is not null || layer.WebScene is not null || layer.ImageFile is null) return false;
        if (!doc.Snapshot.Images.TryGetValue(layerId, out var image) || image is null) return false;
        if (!doc.CanEditLayer(layerId, LayerLocks.Pixels | LayerLocks.Transparency)) return false;
        stored = image;
        return true;
    }
}
