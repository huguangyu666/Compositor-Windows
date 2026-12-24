namespace Compositor.Core;

/// <summary>
/// Four camera-lens looks authored as pure C# pixel and layer work, the fastest way to give a
/// frame the physical signature of a real piece of glass instead of a filter stack:
/// <list type="number">
///   <item><see cref="ApplyFisheyeImpact"/> — radial barrel (bulge) or pincushion (pinch) resampling
///   around the layer's optical center, sampled bilinearly with the frame pinned at its corners so
///   the picture never pulls transparent pixels in from outside its own grid.</item>
///   <item><see cref="ApplyEdgeChromaticDispersion"/> — lateral chromatic aberration: the red plane is
///   pulled toward the optical center and the blue plane pushed away from it by an amount that grows
///   with the square of the radius, so the middle of the frame stays perfectly crisp and the corners
///   carry the red/blue fringe a real wide lens gives them.</item>
///   <item><see cref="ApplyAnamorphicVignette"/> — a closed, elliptical widescreen vignette layer whose
///   falloff reaches the top and bottom edges before the sides, the Cinema Scope shade an anamorphic
///   front element casts when it is stopped down.</item>
///   <item><see cref="ApplyTiltShiftFocusBand"/> — a miniature tilt-shift look: one horizontal band
///   around the focus line stays razor sharp and everything above and below it defocuses
///   progressively, the way a fast lens renders a city that reads as a tabletop model.</item>
/// </list>
/// <para>
/// The three pixel effects rewrite the target layer's own surface and the vignette adds one layer, so
/// each call is exactly one undoable step: a single <see cref="EditorDocument.Undo"/> puts the
/// document — pixels, layers, clip and all — back as it was. The vignette is the only effect that
/// touches the timeline, and it closes the clip strictly inside <c>[startFrame, endFrame)</c> with
/// <see cref="EditorDocument.SetAnimationClip"/>, so nothing bleeds onto a neighboring frame. A linked
/// layer mask is left exactly as it is placed: these effects resample the layer's own pixels, and the
/// mask keeps the placement and the coverage it already had.
/// </para>
/// <para>
/// Every argument is checked before anything is written. A missing layer, a layer that is not a plain
/// raster (a folder, an adjustment, a live text or shape record or a web scene is refused rather than
/// baked), a locked layer, an open text draft, an unusable frame range or a canvas over the pixel
/// budget is answered with <see langword="false"/> (or <see langword="null"/>) and leaves the document
/// untouched; numeric parameters that are NaN or infinite fall back to their documented defaults and
/// finite ones are clamped into range. A parameter that would change nothing is a true identity: it
/// reports success and writes no pixels and no empty history step. The same arguments always produce
/// exactly the same bytes, and every generated pixel is premultiplied — no color channel is ever
/// allowed to carry more than its own alpha.
/// </para>
/// </summary>
public static class LensOpticsPresetLibrary
{
    /// <summary>Optical-center barrel strength: a positive <c>k1</c> bulges, a negative one pinches.</summary>
    public const double DefaultFisheyeK1 = .28;

    /// <summary>How far the fisheye slider reaches in either direction.</summary>
    public const double MaxFisheyeK1 = .75;

    /// <summary>Corner split of the default lateral chromatic aberration, in layer pixels.</summary>
    public const double DefaultChromaticShiftPx = 6;

    /// <summary>Largest corner split the chromatic effect accepts, in layer pixels.</summary>
    public const double MaxChromaticShiftPx = 48;

    /// <summary>Darkness of the default anamorphic vignette, 0 (clear) to 1 (black corners).</summary>
    public const double DefaultAnamorphicStrength = .65;

    /// <summary>Falloff width of the default anamorphic vignette, 0 (hard rim) to 1 (whole frame).</summary>
    public const double DefaultAnamorphicSoftness = .45;

    /// <summary>Default focus line as a fraction of the layer height, 0 at the top, 1 at the bottom.</summary>
    public const double DefaultTiltShiftFocusYFrac = .5;

    /// <summary>Default sharp band as a fraction of the layer height.</summary>
    public const double DefaultTiltShiftBandHeightFrac = .28;

    /// <summary>Defocus radius of the default tilt-shift band, in layer pixels.</summary>
    public const int DefaultTiltShiftBlurRadius = 6;

    /// <summary>Largest defocus radius the miniature effect accepts, in layer pixels.</summary>
    public const int MaxTiltShiftBlurRadius = 96;

    /// <summary>Frames a fresh timeline gets when the vignette has to create one.</summary>
    public const int DefaultTimelineFrames = 120;

    /// <summary>Frame rate a fresh timeline gets when the vignette has to create one.</summary>
    public const int DefaultTimelineFramesPerSecond = 24;

    /// <summary>Amounts at or below this are treated as the identity and write nothing.</summary>
    private const double IdentityEpsilon = 1e-6;

    /// <summary>How much more the vignette weighs the vertical axis, which is what makes it anamorphic:
    /// a wide frame darkens top and bottom before its sides.</summary>
    private const double AnamorphicVerticalWeight = 1.45;

    /// <summary>Passes of the separable box blur that stand in for a Gaussian defocus.</summary>
    private const int BlurPasses = 3;

    /// <summary>
    /// Barrel or pincushion impact on one layer, sampled radially and bilinearly around the layer's
    /// optical center. A positive <paramref name="k1"/> bulges the middle outward like a fisheye
    /// front element and a negative one pinches it in like a telephoto, while the frame's own corners
    /// stay pinned to the corners so the effect never smears in pixels the layer does not own.
    /// <para>
    /// The sampling radius is <c>r · (1 − k1 · r²)</c> with <c>r</c> normalized so the corners sit at
    /// 1 — the first-order inverse of the Brown-Conrady radial model, so a positive lens power reads
    /// inward and magnifies the middle into a bulge while a negative one reads outward and pinches it.
    /// The reach is capped at the normalized corner radius, so no sample ever falls outside the
    /// surface and the frame corner stays where it was in either direction.
    /// </para>
    /// </summary>
    /// <param name="doc">Document to edit; the resampled pixels land on one undo step.</param>
    /// <param name="targetLayerId">Layer whose own pixels are resampled. It must exist and be a plain
    /// raster layer (not a folder, an adjustment, a live text or shape record, or a web scene) and it
    /// must not be locked against pixel or transparency edits.</param>
    /// <param name="k1">Lens power, clamped to ±<see cref="MaxFisheyeK1"/>; positive bulges (barrel),
    /// negative pinches (pincushion). A NaN or infinite value falls back to
    /// <see cref="DefaultFisheyeK1"/>. Zero is an identity and writes nothing.</param>
    /// <returns><see langword="true"/> when the layer was resampled (or when the request was already at
    /// rest and needed no edit); <see langword="false"/> when the layer or the document refuses it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is <see langword="null"/>.</exception>
    public static bool ApplyFisheyeImpact(EditorDocument doc, Guid targetLayerId, double k1 = DefaultFisheyeK1)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!TryReadEditableRaster(doc, targetLayerId, out var source)) return false;
        double power = ClampFinite(k1, -MaxFisheyeK1, MaxFisheyeK1, DefaultFisheyeK1);
        // Sampling every pixel at its own center returns the same bytes, so a zero power is a true
        // identity: report success without publishing an empty history step.
        if (Math.Abs(power) <= IdentityEpsilon) return true;
        return WritePixels(doc, targetLayerId, RadialBarrelResample(source, power), "LensOpticsFisheyeImpact");
    }

    /// <summary>
    /// Real lateral chromatic aberration on one layer: the red plane samples from nearer the optical
    /// center and the blue plane from further out, by an amount that grows with the square of the
    /// normalized radius. The center of the frame keeps its own pixels exactly, so the effect reads as
    /// a lens that resolves the middle and cannot quite focus the corners, not as a global blur.
    /// </summary>
    /// <param name="doc">Document to edit; the split planes land on one undo step.</param>
    /// <param name="targetLayerId">Layer whose own pixels are split. It must exist and be a plain raster
    /// layer and must not be locked against pixel or transparency edits.</param>
    /// <param name="maxShiftPx">Corner split in layer pixels, clamped to 0–<see cref="MaxChromaticShiftPx"/>.
    /// A NaN or infinite value falls back to <see cref="DefaultChromaticShiftPx"/>. Zero is an identity
    /// and writes nothing.</param>
    /// <returns><see langword="true"/> when the layer was split (or the request was already at rest);
    /// <see langword="false"/> when the layer or the document refuses it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is <see langword="null"/>.</exception>
    public static bool ApplyEdgeChromaticDispersion(EditorDocument doc, Guid targetLayerId, double maxShiftPx = DefaultChromaticShiftPx)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!TryReadEditableRaster(doc, targetLayerId, out var source)) return false;
        double shift = ClampFinite(maxShiftPx, 0, MaxChromaticShiftPx, DefaultChromaticShiftPx);
        if (shift <= IdentityEpsilon) return true;
        return WritePixels(doc, targetLayerId, RadialChromaticSplit(source, shift), "LensOpticsEdgeChromaticDispersion");
    }

    /// <summary>
    /// Adds the elliptical Cinema Scope vignette as a canvas-sized layer whose clip is closed strictly
    /// inside <c>[startFrame, endFrame)</c>. The falloff is measured on an ellipse that weighs the
    /// vertical axis more heavily than the horizontal one, so the top and bottom edges darken before
    /// the left and right ones — the wide, letterboxed shade an anamorphic front element casts.
    /// </summary>
    /// <param name="doc">Document to edit; the vignette layer and its clip land on one undo step.</param>
    /// <param name="startFrame">First frame the vignette is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; it must be
    /// at least one frame after <paramref name="startFrame"/> and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="strength">Darkness at the corners, clamped to 0–1. A NaN or infinite value falls back
    /// to <see cref="DefaultAnamorphicStrength"/>; zero darkens nothing and writes no empty layer.</param>
    /// <param name="softness">Width of the falloff, clamped to 0–1: 0 is a hard rim at the frame edge and
    /// 1 spreads the shade across the whole frame. A NaN or infinite value falls back to
    /// <see cref="DefaultAnamorphicSoftness"/>.</param>
    /// <returns>The created layer, or <see langword="null"/> when the range, the pixel budget, an open
    /// text draft or a zero strength refuses it; a refused call writes nothing at all.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is <see langword="null"/>.</exception>
    public static ProjectLayerRecord? ApplyAnamorphicVignette(EditorDocument doc, int startFrame, int endFrame,
        double strength = DefaultAnamorphicStrength, double softness = DefaultAnamorphicSoftness)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame) || doc.ActiveTextDraft is not null) return null;
        double amount = ClampFinite(strength, 0, 1, DefaultAnamorphicStrength);
        double falloff = ClampFinite(softness, 0, 1, DefaultAnamorphicSoftness);
        // A vignette that darkens nothing would only add an empty layer and an empty clip to the stack.
        if (amount <= IdentityEpsilon) return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        if (!FitsPixelBudget(doc, 1)) return null;
        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultTimelineFramesPerSecond;
        int duration = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultTimelineFrames, endFrame);
        var vignette = AnamorphicVignetteSurface(width, height, amount, falloff);

        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(duration, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            // No active layer means the vignette lands on top of the stack, where a lens shade belongs.
            draft.Snapshot.Manifest.ActiveLayerId = null;
            created = draft.ImportImage(vignette, "LensOptics_AnamorphicVignette");
            ok &= draft.SetAnimationClip(created.Id, startFrame, endFrame);
        }, "LensOpticsAnamorphicVignette");
        return ok && edit.Commit() ? created : null;
    }

    /// <summary>
    /// Miniature tilt-shift on one layer: the pixels inside a horizontal band around
    /// <paramref name="focusYFrac"/> stay exactly as they were and everything above and below the band
    /// defocuses progressively, reaching the full <paramref name="blurRadius"/> at the frame edge. This
    /// is the tabletop look a fast lens gives a city shot from a high angle — the band is the only thing
    /// on the focal plane.
    /// <para>
    /// The defocus itself is a three-pass separable box blur over the premultiplied surface, an
    /// approximation of a Gaussian that costs one linear pass per axis per pass, and each row blends
    /// the sharp and defocused planes by its own smoothstepped distance from the band.
    /// </para>
    /// </summary>
    /// <param name="doc">Document to edit; the defocused pixels land on one undo step.</param>
    /// <param name="targetLayerId">Layer whose own pixels are defocused. It must exist and be a plain
    /// raster layer and must not be locked against pixel or transparency edits.</param>
    /// <param name="focusYFrac">Focus line as a fraction of the layer height, clamped to 0–1; a NaN or
    /// infinite value falls back to <see cref="DefaultTiltShiftFocusYFrac"/>.</param>
    /// <param name="bandHeightFrac">Height of the sharp band as a fraction of the layer height, clamped to
    /// 0–1; a NaN or infinite value falls back to <see cref="DefaultTiltShiftBandHeightFrac"/>. A band
    /// that covers the whole layer is an identity and writes nothing.</param>
    /// <param name="blurRadius">Defocus radius in layer pixels, clamped to 0–<see cref="MaxTiltShiftBlurRadius"/>;
    /// zero is an identity and writes nothing.</param>
    /// <returns><see langword="true"/> when the layer was defocused (or the request was already at rest);
    /// <see langword="false"/> when the layer or the document refuses it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is <see langword="null"/>.</exception>
    public static bool ApplyTiltShiftFocusBand(EditorDocument doc, Guid targetLayerId,
        double focusYFrac = DefaultTiltShiftFocusYFrac, double bandHeightFrac = DefaultTiltShiftBandHeightFrac,
        int blurRadius = DefaultTiltShiftBlurRadius)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!TryReadEditableRaster(doc, targetLayerId, out var source)) return false;
        double focus = ClampFinite(focusYFrac, 0, 1, DefaultTiltShiftFocusYFrac);
        double band = ClampFinite(bandHeightFrac, 0, 1, DefaultTiltShiftBandHeightFrac);
        int radius = Math.Clamp(blurRadius, 0, MaxTiltShiftBlurRadius);

        int height = source.Height;
        double focusY = focus * height, halfBand = band * height * .5;
        // A radius of zero, or a band that already reaches both edges of the layer, leaves every row on
        // the focal plane: report success without publishing an empty history step.
        if (radius == 0 || halfBand >= Math.Max(focusY, height - focusY)) return true;
        return WritePixels(doc, targetLayerId, TiltShiftSurface(source, focusY, halfBand, radius),
            "LensOpticsTiltShiftFocusBand");
    }

    // --- Argument and budget guards ---

    /// <summary>True when <c>[startFrame, endFrame)</c> is a legal clip holding at least one frame.</summary>
    private static bool ValidClip(int startFrame, int endFrame) =>
        startFrame >= 0 && endFrame <= ProjectTimeline.MaxFrames && endFrame >= startFrame + 1L;

    /// <summary>Clamps a caller-supplied number, falling back when it is NaN or infinite.</summary>
    private static double ClampFinite(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    /// <summary>The smoothstep every falloff in this library uses: zero slope at both ends.</summary>
    private static double SmoothStep(double value)
    {
        double t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>
    /// Resolves a layer this library may rewrite in place and hands back its pixels. A folder, an
    /// adjustment layer, a live text or shape record and a web scene are refused rather than baked,
    /// because rewriting their pixels would silently retire the editable content that authored them;
    /// a layer locked against pixel or transparency edits is refused by the document's own rules, which
    /// this checks up front so a refusal never leaves a half-built automation draft behind.
    /// </summary>
    private static bool TryReadEditableRaster(EditorDocument doc, Guid targetLayerId, out Surface source)
    {
        source = null!;
        if (doc.ActiveTextDraft is not null) return false;
        var layer = doc.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == targetLayerId);
        if (layer is null || layer.IsGroupOrFalse || layer.Adjustment is not null || layer.Text is not null
            || layer.Shape is not null || layer.WebScene is not null || layer.ImageFile is null) return false;
        if (!doc.Snapshot.Images.TryGetValue(targetLayerId, out var image) || image is null) return false;
        if (!doc.CanEditLayer(targetLayerId, LayerLocks.Pixels | LayerLocks.Transparency)) return false;
        source = image;
        return true;
    }

    /// <summary>Publishes one replacement surface for one layer as a single validated undo step.</summary>
    private static bool WritePixels(EditorDocument doc, Guid layerId, Surface pixels, string operation)
    {
        bool written = false;
        var edit = doc.PrepareAutomation(draft => written = draft.ReplaceLayerImage(layerId, pixels), operation);
        return written && edit.Commit();
    }

    /// <summary>Pixels the snapshot currently holds, counted the way the automation draft counts them.</summary>
    private static long UsedPixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>
    /// True when <paramref name="canvasSurfaces"/> canvas-sized layers still fit the per-surface limit
    /// and the document pixel budget. Generating pixels the draft would reject afterwards is the one
    /// failure path this library must never take.
    /// </summary>
    private static bool FitsPixelBudget(EditorDocument doc, int canvasSurfaces)
    {
        long canvas = (long)Math.Max(1, doc.Snapshot.Manifest.Width) * Math.Max(1, doc.Snapshot.Manifest.Height);
        if (canvas > Limits.MaxSurfacePixels) return false;
        return canvas * canvasSurfaces + UsedPixels(doc.Snapshot) <= Limits.DocumentPixelBudget;
    }

    // --- Lens surfaces ---

    /// <summary>
    /// The barrel/pincushion resample. Each output pixel reads the surface at <c>r · (1 − k1 · r²)</c>
    /// of its own radius, the first-order inverse of the Brown-Conrady lens model: a positive power
    /// reads inward, which magnifies the middle and pushes features outward into a bulge, and a
    /// negative one reads outward, which pinches them toward the center. The radial reach is capped at
    /// the corner, so neither direction can sample past the surface it was handed and the frame corner
    /// stays pinned.
    /// </summary>
    private static Surface RadialBarrelResample(Surface source, double power)
    {
        int width = source.Width, height = source.Height;
        var result = new Surface(width, height);
        double centerX = width * .5, centerY = height * .5;
        // The corner sits at exactly this distance, so dividing by it normalizes the radius to 0–1.
        double maxRadius = Math.Sqrt(centerX * centerX + centerY * centerY);
        for (int y = 0; y < height; y++)
        {
            double offsetY = y + .5 - centerY;
            int row = y * result.Stride;
            for (int x = 0; x < width; x++)
            {
                double offsetX = x + .5 - centerX;
                double radius = Math.Sqrt(offsetX * offsetX + offsetY * offsetY) / maxRadius;
                double scale = 1 - power * radius * radius;
                // Sampling is clamped to the normalized corner radius, so a pinch never reads past the
                // grid and smears only the outermost ring instead of inventing pixels.
                if (radius > IdentityEpsilon) scale = Math.Min(scale, 1 / radius);
                var (red, green, blue, alpha) = SampleBilinear(source,
                    centerX + offsetX * scale, centerY + offsetY * scale);
                int index = row + x * 4;
                result.Pixels[index] = red;
                result.Pixels[index + 1] = green;
                result.Pixels[index + 2] = blue;
                result.Pixels[index + 3] = alpha;
            }
        }
        return result;
    }

    /// <summary>
    /// The lateral chromatic split: red is sampled toward the center, blue away from it and green on
    /// its own pixel, each by the corner-relative shift. Alpha comes from the green plane so the
    /// silhouette keeps its exact coverage, and the two displaced planes are clamped against it,
    /// because a premultiplied pixel can never carry more color than its own alpha.
    /// </summary>
    private static Surface RadialChromaticSplit(Surface source, double maxShift)
    {
        int width = source.Width, height = source.Height;
        var result = new Surface(width, height);
        double centerX = width * .5, centerY = height * .5;
        double maxRadius = Math.Sqrt(centerX * centerX + centerY * centerY);
        for (int y = 0; y < height; y++)
        {
            double offsetY = y + .5 - centerY;
            int row = y * result.Stride;
            for (int x = 0; x < width; x++)
            {
                double offsetX = x + .5 - centerX;
                double distance = Math.Sqrt(offsetX * offsetX + offsetY * offsetY);
                double radius = distance / maxRadius;
                double shift = maxShift * radius * radius;
                // Exactly at the optical center there is no direction to split along, and no shift either.
                double unitX = distance > IdentityEpsilon ? offsetX / distance : 0;
                double unitY = distance > IdentityEpsilon ? offsetY / distance : 0;
                double pixelX = x + .5, pixelY = y + .5;
                var (red, _, _, _) = SampleBilinear(source, pixelX - unitX * shift, pixelY - unitY * shift);
                var (_, green, _, alpha) = SampleBilinear(source, pixelX, pixelY);
                var (_, _, blue, _) = SampleBilinear(source, pixelX + unitX * shift, pixelY + unitY * shift);
                int index = row + x * 4;
                result.Pixels[index] = Math.Min(red, alpha);
                result.Pixels[index + 1] = Math.Min(green, alpha);
                result.Pixels[index + 2] = Math.Min(blue, alpha);
                result.Pixels[index + 3] = alpha;
            }
        }
        return result;
    }

    /// <summary>
    /// One canvas-sized elliptical shade. The ellipse weighs the vertical axis more heavily, so a
    /// 16:9 or 2.39:1 frame darkens top and bottom before its sides, and the falloff is a smoothstep
    /// whose start moves inward as the softness rises.
    /// </summary>
    private static Surface AnamorphicVignetteSurface(int width, int height, double strength, double softness)
    {
        var result = new Surface(Math.Max(1, width), Math.Max(1, height));
        width = result.Width;
        height = result.Height;
        // Normalizing by the corner distance of the weighted ellipse puts the frame corner at radius 1.
        double normalizer = Math.Sqrt(1 + AnamorphicVerticalWeight * AnamorphicVerticalWeight);
        // A hard shade (softness 0) begins at 82% of the way out; full softness begins near the center.
        double start = Math.Clamp(.82 - .62 * softness, .02, .98);
        double span = 1 - start;
        for (int y = 0; y < height; y++)
        {
            double normalizedY = (y + .5) / height * 2 - 1;
            int row = y * result.Stride;
            for (int x = 0; x < width; x++)
            {
                double normalizedX = (x + .5) / width * 2 - 1;
                double radius = Math.Sqrt(normalizedX * normalizedX
                    + normalizedY * normalizedY * AnamorphicVerticalWeight * AnamorphicVerticalWeight) / normalizer;
                double shade = strength * SmoothStep((radius - start) / span);
                if (shade <= IdentityEpsilon) continue;
                // Premultiplied near-black with a faint blue cast, the color of a shaded element.
                int index = row + x * 4;
                result.Pixels[index] = (byte)(6 * shade);
                result.Pixels[index + 1] = (byte)(6 * shade);
                result.Pixels[index + 2] = (byte)(10 * shade);
                result.Pixels[index + 3] = (byte)(255 * shade);
            }
        }
        return result;
    }

    /// <summary>
    /// The tilt-shift plane: a three-pass separable box blur stands in for a Gaussian defocus, and each
    /// row then blends the sharp and defocused planes by its own smoothstepped distance from the band.
    /// Rows inside the band are copied verbatim, so the focal slice is byte-identical to the source.
    /// </summary>
    private static Surface TiltShiftSurface(Surface source, double focusY, double halfBand, int radius)
    {
        int width = source.Width, height = source.Height;
        var result = new Surface(width, height);
        var defocused = DefocusedCopy(source, radius);
        // How far a row can travel before it reaches the strongest defocus: the larger of the two
        // distances from the focus line to an edge, minus the half band it already covers.
        double span = Math.Max(IdentityEpsilon, Math.Max(focusY, height - focusY) - halfBand);
        int pixelBytes = width * 4;
        for (int y = 0; y < height; y++)
        {
            int row = y * source.Stride, outRow = y * result.Stride, softRow = y * defocused.Stride;
            double amount = SmoothStep((Math.Abs(y + .5 - focusY) - halfBand) / span);
            if (amount <= IdentityEpsilon)
            {
                source.Pixels.AsSpan(row, pixelBytes).CopyTo(result.Pixels.AsSpan(outRow));
                continue;
            }
            for (int offset = 0; offset < pixelBytes; offset++)
            {
                int sharp = source.Pixels[row + offset], soft = defocused.Pixels[softRow + offset];
                result.Pixels[outRow + offset] = (byte)Math.Clamp(
                    (int)Math.Round(sharp + (soft - sharp) * amount, MidpointRounding.AwayFromZero), 0, 255);
            }
        }
        return result;
    }

    /// <summary>
    /// The fully defocused plane: repeated separable box passes over the premultiplied surface. Averaging
    /// is monotone per channel, so no pass can push a color above the alpha it is premultiplied by.
    /// </summary>
    private static Surface DefocusedCopy(Surface source, int radius)
    {
        var horizontal = new Surface(source.Width, source.Height);
        var vertical = new Surface(source.Width, source.Height);
        var input = source;
        for (int pass = 0; pass < BlurPasses; pass++)
        {
            BlurRows(input, horizontal, radius);
            BlurColumns(horizontal, vertical, radius);
            input = vertical;
        }
        return vertical;
    }

    /// <summary>One box pass along the rows, with the window clamped at both edges.</summary>
    private static void BlurRows(Surface source, Surface destination, int radius)
    {
        int width = source.Width, height = source.Height, window = radius * 2 + 1, half = window / 2;
        for (int y = 0; y < height; y++)
        {
            int row = y * source.Stride, outRow = y * destination.Stride;
            int red = 0, green = 0, blue = 0, alpha = 0;
            for (int step = -radius; step <= radius; step++)
            {
                int at = row + Math.Clamp(step, 0, width - 1) * 4;
                red += source.Pixels[at];
                green += source.Pixels[at + 1];
                blue += source.Pixels[at + 2];
                alpha += source.Pixels[at + 3];
            }
            for (int x = 0; x < width; x++)
            {
                int index = outRow + x * 4;
                destination.Pixels[index] = (byte)((red + half) / window);
                destination.Pixels[index + 1] = (byte)((green + half) / window);
                destination.Pixels[index + 2] = (byte)((blue + half) / window);
                destination.Pixels[index + 3] = (byte)((alpha + half) / window);
                int leaving = row + Math.Clamp(x - radius, 0, width - 1) * 4;
                int entering = row + Math.Clamp(x + radius + 1, 0, width - 1) * 4;
                red += source.Pixels[entering] - source.Pixels[leaving];
                green += source.Pixels[entering + 1] - source.Pixels[leaving + 1];
                blue += source.Pixels[entering + 2] - source.Pixels[leaving + 2];
                alpha += source.Pixels[entering + 3] - source.Pixels[leaving + 3];
            }
        }
    }

    /// <summary>One box pass down the columns, with the window clamped at both edges.</summary>
    private static void BlurColumns(Surface source, Surface destination, int radius)
    {
        int width = source.Width, height = source.Height, window = radius * 2 + 1, half = window / 2;
        for (int x = 0; x < width; x++)
        {
            int column = x * 4;
            int red = 0, green = 0, blue = 0, alpha = 0;
            for (int step = -radius; step <= radius; step++)
            {
                int at = Math.Clamp(step, 0, height - 1) * source.Stride + column;
                red += source.Pixels[at];
                green += source.Pixels[at + 1];
                blue += source.Pixels[at + 2];
                alpha += source.Pixels[at + 3];
            }
            for (int y = 0; y < height; y++)
            {
                int index = y * destination.Stride + column;
                destination.Pixels[index] = (byte)((red + half) / window);
                destination.Pixels[index + 1] = (byte)((green + half) / window);
                destination.Pixels[index + 2] = (byte)((blue + half) / window);
                destination.Pixels[index + 3] = (byte)((alpha + half) / window);
                int leaving = Math.Clamp(y - radius, 0, height - 1) * source.Stride + column;
                int entering = Math.Clamp(y + radius + 1, 0, height - 1) * source.Stride + column;
                red += source.Pixels[entering] - source.Pixels[leaving];
                green += source.Pixels[entering + 1] - source.Pixels[leaving + 1];
                blue += source.Pixels[entering + 2] - source.Pixels[leaving + 2];
                alpha += source.Pixels[entering + 3] - source.Pixels[leaving + 3];
            }
        }
    }

    /// <summary>
    /// Bilinear sample of the premultiplied surface at a pixel-space position, with the neighbors
    /// clamped to the grid. Interpolating premultiplied channels keeps the result premultiplied, and
    /// rounding is monotone, so a color channel still never exceeds the alpha sampled with it.
    /// </summary>
    private static (byte Red, byte Green, byte Blue, byte Alpha) SampleBilinear(Surface image, double x, double y)
    {
        double sampleX = x - .5, sampleY = y - .5;
        double floorX = Math.Floor(sampleX), floorY = Math.Floor(sampleY);
        double fractionX = sampleX - floorX, fractionY = sampleY - floorY;
        int left = Math.Clamp((int)floorX, 0, image.Width - 1), right = Math.Clamp((int)floorX + 1, 0, image.Width - 1);
        int top = Math.Clamp((int)floorY, 0, image.Height - 1) * image.Stride;
        int bottom = Math.Clamp((int)floorY + 1, 0, image.Height - 1) * image.Stride;
        int leftAt = left * 4, rightAt = right * 4;
        return (
            Blend(image.Pixels, top, bottom, leftAt, rightAt, 0, fractionX, fractionY),
            Blend(image.Pixels, top, bottom, leftAt, rightAt, 1, fractionX, fractionY),
            Blend(image.Pixels, top, bottom, leftAt, rightAt, 2, fractionX, fractionY),
            Blend(image.Pixels, top, bottom, leftAt, rightAt, 3, fractionX, fractionY));

        static byte Blend(byte[] pixels, int top, int bottom, int leftAt, int rightAt, int channel,
            double fractionX, double fractionY)
        {
            double a = pixels[top + leftAt + channel], b = pixels[top + rightAt + channel];
            double c = pixels[bottom + leftAt + channel], d = pixels[bottom + rightAt + channel];
            double upper = a + (b - a) * fractionX;
            double lower = c + (d - c) * fractionX;
            return (byte)Math.Clamp((int)Math.Round(upper + (lower - upper) * fractionY, MidpointRounding.AwayFromZero), 0, 255);
        }
    }
}
