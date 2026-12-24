namespace Compositor.Core;

/// <summary>
/// Where one raster layer's subject actually is, measured in image pixels with the origin at the top
/// left and y growing downward. <see cref="MinX"/>, <see cref="MinY"/>, <see cref="MaxX"/> and
/// <see cref="MaxY"/> are inclusive pixel coordinates; <see cref="CenterX"/> and
/// <see cref="CenterY"/> are the centroid of the subject's pixels — the mean of each pixel's center,
/// so a filled rectangle reports the exact middle of its box — and <see cref="CoverageRatio"/> is the
/// fraction of the whole image the subject covers. <see cref="HasSubject"/> is false when no pixel
/// passes the detector, in which case the box is <see cref="Empty"/>.
/// </summary>
public readonly record struct SubjectBoundsResult(
    int MinX,
    int MinY,
    int MaxX,
    int MaxY,
    double CenterX,
    double CenterY,
    double CoverageRatio,
    bool HasSubject)
{
    /// <summary>The box of a layer with no subject pixels at all.</summary>
    public static readonly SubjectBoundsResult Empty = new(0, 0, -1, -1, 0, 0, 0, false);

    /// <summary>Inclusive pixel width of the subject box; 0 when there is no subject.</summary>
    public int Width => HasSubject ? MaxX - MinX + 1 : 0;

    /// <summary>Inclusive pixel height of the subject box; 0 when there is no subject.</summary>
    public int Height => HasSubject ? MaxY - MinY + 1 : 0;
}

/// <summary>
/// Smart cropping and classical composition: find what a raster layer is actually about, then frame
/// it on the rule-of-thirds intersections, the golden-section power points or the centered hero
/// position, scaled to a requested share of the canvas height.
/// <para>
/// <see cref="DetectSubjectBoundsRgba"/> is the measuring half. It scans the alpha channel for the
/// exact non-transparent box and centroid, so a cutout product or an isolated subject is measured by
/// its real silhouette rather than by its empty margins. When the layer is fully opaque there is no
/// matte to read, so the same call falls back to luminance salience: the border ring defines the
/// background's mean luma and a pixel becomes subject when its luma differs from that background by
/// more than <see cref="LuminanceSalienceThreshold"/>.
/// </para>
/// <para>
/// <see cref="ApplyCompositionFraming"/> is the framing half. It measures the layer's subject, scales
/// the layer uniformly so the subject's box height is <c>targetHeightFraction</c> of the canvas (72% by
/// default, which is the negative-space control), and translates the layer so the subject's centroid
/// lands exactly on the chosen composition point:
/// </para>
/// <list type="bullet">
/// <item><description><c>center-hero</c> — the canvas center.</description></item>
/// <item><description><c>rule-of-thirds-left</c> / <c>rule-of-thirds-right</c> — the upper-left and
/// upper-right thirds intersections.</description></item>
/// <item><description><c>golden-left</c> / <c>golden-right</c> — the upper-left and upper-right
/// golden-section power points (38.2% / 61.8% horizontally, 38.2% vertically).</description></item>
/// </list>
/// <para>
/// The requested height fraction is an upper bound. Before it is applied, the scale is capped so the
/// whole subject box stays inside the canvas at that anchor; a subject that would otherwise bleed past
/// an edge is shrunk, not pushed off its composition point, and the result reports the applied fraction
/// and whether the cap engaged. This is what keeps a 72% subject on a thirds intersection from losing
/// its head to the frame edge.
/// </para>
/// <para>
/// Every framing call is one <see cref="EditorDocument.PrepareAutomation"/> draft: the subject is
/// measured on the same pixels the caller sees, the resulting manifest is validated by
/// <see cref="ProjectValidator"/>, and exactly one undo step is published. A layer that cannot be
/// framed — a folder, an adjustment, a blank layer, a rotated or flipped placement, a fully
/// transparent raster, or a locked layer — is refused with nothing written.
/// </para>
/// </summary>
public static class SmartCropAndRuleOfThirdsLibrary
{
    /// <summary>The framing used when a caller does not name one.</summary>
    public const string DefaultCompositionMode = "rule-of-thirds-right";

    /// <summary>The share of the canvas height a subject occupies when a caller does not ask for one.</summary>
    public const double DefaultTargetHeightFraction = .72;

    /// <summary>The default alpha above which an image pixel counts as subject.</summary>
    public const byte DefaultAlphaThreshold = 16;

    /// <summary>How far an opaque pixel's luma must differ from the border background to count as subject.</summary>
    public const double LuminanceSalienceThreshold = 24;

    /// <summary>The largest placement side the project format allows; a framed layer never exceeds it.</summary>
    private const double MaximumPlacementSide = 300_000;

    /// <summary>The largest placement offset the project format allows.</summary>
    private const double MaximumPlacementOffset = 1_000_000;

    /// <summary>Deltas below this many pixels are treated as already in place.</summary>
    private const double Epsilon = 1e-9;

    /// <summary>The five composition points a framing call accepts, in schema order.</summary>
    private static readonly string[] Modes =
    [
        "center-hero",
        "rule-of-thirds-left",
        "rule-of-thirds-right",
        "golden-left",
        "golden-right",
    ];

    /// <summary>Every composition mode, in the order the MCP schema lists them.</summary>
    public static IReadOnlyList<string> CompositionModes { get; } = Array.AsReadOnly(Modes);

    /// <summary>The golden section, 1/phi, or about 0.6180339887.</summary>
    public static double GoldenSection { get; } = (Math.Sqrt(5) - 1) / 2;

    /// <summary>The golden-section inset, 1 - 1/phi, or about 0.3819660113.</summary>
    public static double GoldenInset { get; } = (3 - Math.Sqrt(5)) / 2;

    /// <summary>
    /// Finds the effective subject box of an RGBA8 bitmap, with rows packed as
    /// <c>width * 4</c> bytes and channels in R, G, B, A order. A pixel belongs to the subject when its
    /// alpha is greater than <paramref name="alphaThreshold"/>; the centroid is the mean of the
    /// subject pixels' centers and the coverage is the subject's share of the whole image. When every
    /// pixel is opaque — an ordinary photo with no matte — the scan falls back to luminance salience
    /// against the border ring's mean luma.
    /// </summary>
    /// <param name="rgbaBytes">The packed RGBA8 pixels, top row first.</param>
    /// <param name="width">Bitmap width in pixels; must be positive.</param>
    /// <param name="height">Bitmap height in pixels; must be positive.</param>
    /// <param name="alphaThreshold">Alpha at or below this value is background. Defaults to
    /// <see cref="DefaultAlphaThreshold"/>.</param>
    /// <returns>The exact inclusive box, centroid and coverage, or <see cref="SubjectBoundsResult.Empty"/>
    /// when no pixel qualifies. A non-positive width or height also returns the empty box.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rgbaBytes"/> is the default span.</exception>
    /// <exception cref="ArgumentException"><paramref name="rgbaBytes"/> is shorter than
    /// <c>width * height * 4</c> bytes.</exception>
    public static SubjectBoundsResult DetectSubjectBoundsRgba(
        ReadOnlySpan<byte> rgbaBytes,
        int width,
        int height,
        byte alphaThreshold = DefaultAlphaThreshold)
    {
        if (width <= 0 || height <= 0) return SubjectBoundsResult.Empty;
        if (rgbaBytes.Length < (long)width * height * 4)
            throw new ArgumentException("The pixel buffer is smaller than width * height * 4 bytes.", nameof(rgbaBytes));

        long total = (long)width * height;
        long subjectPixels = 0, transparentPixels = 0;
        long sumX = 0, sumY = 0;
        int minX = width, minY = height, maxX = -1, maxY = -1;
        int stride = width * 4;
        for (int y = 0, row = 0; y < height; y++, row += stride)
        {
            for (int x = 0, at = row; x < width; x++, at += 4)
            {
                if (rgbaBytes[at + 3] > alphaThreshold)
                {
                    subjectPixels++;
                    sumX += x;
                    sumY += y;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
                else transparentPixels++;
            }
        }

        // No transparency anywhere means there is no matte to read; an ordinary photograph is measured
        // by how much each pixel departs from the background sampled around its border.
        if (subjectPixels == 0) return SubjectBoundsResult.Empty;
        if (transparentPixels == 0) return DetectLuminanceBounds(rgbaBytes, width, height, total);

        return Measured(minX, minY, maxX, maxY, sumX, sumY, subjectPixels, total);
    }

    /// <summary>
    /// Finds the effective subject box of a decoded layer surface. The surface's own stride is honored,
    /// so a row-padded bitmap is measured correctly; everything else is
    /// <see cref="DetectSubjectBoundsRgba"/>.
    /// </summary>
    /// <param name="surface">The layer's decoded pixels.</param>
    /// <param name="alphaThreshold">Alpha at or below this value is background.</param>
    /// <returns>The subject box, or <see cref="SubjectBoundsResult.Empty"/> when the surface has none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="surface"/> is null.</exception>
    public static SubjectBoundsResult DetectSubjectBounds(Surface surface, byte alphaThreshold = DefaultAlphaThreshold)
    {
        ArgumentNullException.ThrowIfNull(surface);
        int packedStride = surface.Width * 4;
        if (surface.Stride == packedStride)
            return DetectSubjectBoundsRgba(surface.Pixels, surface.Width, surface.Height, alphaThreshold);

        var packed = new byte[packedStride * surface.Height];
        for (int y = 0; y < surface.Height; y++)
            surface.Pixels.AsSpan(y * surface.Stride, packedStride).CopyTo(packed.AsSpan(y * packedStride, packedStride));
        return DetectSubjectBoundsRgba(packed, surface.Width, surface.Height, alphaThreshold);
    }

    /// <summary>
    /// Reads a composition mode from a tool call. The advertised spellings, their CamelCase forms and
    /// punctuation-free variants all resolve, so <c>rule-of-thirds-right</c>,
    /// <c>RuleOfThirdsRight</c> and <c>rule_of_thirds_right</c> name the same point.
    /// </summary>
    public static bool TryParseCompositionMode(string? text, out string compositionMode)
    {
        compositionMode = DefaultCompositionMode;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string wanted = Compact(text);
        if (wanted.Length == 0) return false;
        foreach (var candidate in Modes)
        {
            if (string.Equals(Compact(candidate), wanted, StringComparison.Ordinal))
            {
                compositionMode = candidate;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The normalized point a mode places the subject's centroid on, in canvas fractions: x grows to
    /// the right, y grows downward. <c>center-hero</c> is (0.5, 0.5); the thirds modes use the 1/3 and
    /// 2/3 lines; the golden modes use 38.2% and 61.8% horizontally and 38.2% vertically.
    /// </summary>
    /// <param name="compositionMode">One of <see cref="CompositionModes"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="compositionMode"/> is not an advertised mode.</exception>
    public static (double X, double Y) CompositionAnchor(string compositionMode) =>
        TryParseCompositionMode(compositionMode, out var mode)
            ? mode switch
            {
                "center-hero" => (.5, .5),
                "rule-of-thirds-left" => (1d / 3, 1d / 3),
                "rule-of-thirds-right" => (2d / 3, 1d / 3),
                "golden-left" => (GoldenInset, GoldenInset),
                _ => (GoldenSection, GoldenInset), // golden-right; TryParse only yields advertised modes.
            }
            : throw new ArgumentException(
                $"'{compositionMode}' is not a composition mode; use " + string.Join(", ", Modes) + ".",
                nameof(compositionMode));

    /// <summary>
    /// Frames one raster layer's subject on a composition point in one undoable step. The layer is
    /// scaled uniformly until its subject box is <paramref name="targetHeightFraction"/> of the canvas
    /// height — capped so the box never leaves the canvas at that anchor — and translated until the
    /// subject's centroid sits exactly on the point. Rotation, flips and sampling are preserved, a
    /// linked mask placement follows, and an independently placed mask keeps its own document
    /// placement.
    /// </summary>
    /// <param name="doc">Document to edit. The whole framing lands on one undo step.</param>
    /// <param name="layerId">The raster layer to frame. A folder, adjustment, blank layer or a layer
    /// without decoded pixels is refused.</param>
    /// <param name="compositionMode">The composition point: <c>center-hero</c>,
    /// <c>rule-of-thirds-left</c>, <c>rule-of-thirds-right</c>, <c>golden-left</c> or
    /// <c>golden-right</c>. Defaults to <see cref="DefaultCompositionMode"/>.</param>
    /// <param name="targetHeightFraction">The share of the canvas height the subject should occupy,
    /// greater than 0 and at most 1. Defaults to <see cref="DefaultTargetHeightFraction"/>.</param>
    /// <returns>What the framing measured and wrote, or null when the request was refused; in every
    /// refused case nothing was written and no history entry was pushed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static SmartCropFramingResult? ApplyCompositionFraming(
        EditorDocument doc,
        Guid layerId,
        string compositionMode = DefaultCompositionMode,
        double targetHeightFraction = DefaultTargetHeightFraction)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (layerId == Guid.Empty
            || !TryParseCompositionMode(compositionMode, out var mode)
            || !double.IsFinite(targetHeightFraction) || targetHeightFraction is <= 0 or > 1
            || !doc.CanEditLayer(layerId, LayerLocks.Position))
            return null;

        var source = doc.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == layerId);
        if (source is null || source.IsGroupOrFalse || source.Adjustment is not null || source.ImageFile is null
            || !doc.Snapshot.Images.ContainsKey(layerId))
            return null;

        SmartCropFramingResult? result = null;
        bool changed = false;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                var layer = draft.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId)
                    ?? throw Refused();
                if (!draft.Snapshot.Images.TryGetValue(layerId, out var surface)) throw Refused();
                var subject = DetectSubjectBounds(surface);
                if (!subject.HasSubject) throw Refused();
                var anchor = CompositionAnchor(mode);
                if (!TryPlan(draft.Snapshot.Manifest, layer, surface, subject, anchor, targetHeightFraction, out var plan))
                    throw Refused();

                var previous = layer.Transform;
                var next = Copy(previous);
                next.Origin = new PointD(plan.OriginX, plan.OriginY);
                next.Size = new SizeD(plan.Width, plan.Height);
                if (!next.IsValid) throw Refused();
                AccompanyMask(draft.Snapshot, layer, previous, next);
                layer.Transform = next;

                result = new SmartCropFramingResult(
                    layerId, mode, draft.Snapshot.Manifest.Width, draft.Snapshot.Manifest.Height, subject,
                    plan.Scale, targetHeightFraction, plan.AppliedHeightFraction, plan.AnchorX, plan.AnchorY,
                    plan.OriginX, plan.OriginY, plan.Width, plan.Height, plan.CenterX, plan.CenterY,
                    plan.Clamped, false);
            }, "SmartCrop");
            changed = edit.HasChanges;
            return edit.Commit() ? result! with { Changed = changed } : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return null;
        }
    }

    // ---- measurement ----

    /// <summary>
    /// The luminance fallback for a fully opaque layer. The border ring is the background sample; a
    /// pixel joins the subject when its luma differs from the background mean by at least
    /// <see cref="LuminanceSalienceThreshold"/>. An even field has no salient subject and returns empty.
    /// </summary>
    private static SubjectBoundsResult DetectLuminanceBounds(ReadOnlySpan<byte> rgbaBytes, int width, int height, long total)
    {
        int stride = width * 4;
        double borderSum = 0;
        long borderCount = 0;
        for (int y = 0, row = 0; y < height; y++, row += stride)
        {
            for (int x = 0, at = row; x < width; x++, at += 4)
            {
                if (x != 0 && y != 0 && x != width - 1 && y != height - 1) continue;
                borderSum += Luma(rgbaBytes[at], rgbaBytes[at + 1], rgbaBytes[at + 2]);
                borderCount++;
            }
        }
        double background = borderSum / borderCount;

        long subjectPixels = 0, sumX = 0, sumY = 0;
        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (int y = 0, row = 0; y < height; y++, row += stride)
        {
            for (int x = 0, at = row; x < width; x++, at += 4)
            {
                double difference = Math.Abs(Luma(rgbaBytes[at], rgbaBytes[at + 1], rgbaBytes[at + 2]) - background);
                if (difference < LuminanceSalienceThreshold) continue;
                subjectPixels++;
                sumX += x;
                sumY += y;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
        return subjectPixels == 0
            ? SubjectBoundsResult.Empty
            : Measured(minX, minY, maxX, maxY, sumX, sumY, subjectPixels, total);
    }

    /// <summary>Builds the result from an alpha or luminance pass, converting pixel sums to a centroid.</summary>
    private static SubjectBoundsResult Measured(
        int minX, int minY, int maxX, int maxY, long sumX, long sumY, long subjectPixels, long total) =>
        new(minX, minY, maxX, maxY,
            sumX / (double)subjectPixels + .5,
            sumY / (double)subjectPixels + .5,
            subjectPixels / (double)total,
            true);

    /// <summary>Relative luminance, Rec. 709 weights, on the 0-255 byte range.</summary>
    private static double Luma(byte red, byte green, byte blue) =>
        .2126 * red + .7152 * green + .0722 * blue;

    // ---- framing plan ----

    /// <summary>One computed placement, before it is written into a draft.</summary>
    private readonly record struct FramingPlan(
        double Scale,
        double RequestedScale,
        double AnchorX,
        double AnchorY,
        double OriginX,
        double OriginY,
        double Width,
        double Height,
        double CenterX,
        double CenterY,
        double AppliedHeightFraction,
        bool Clamped);

    /// <summary>
    /// Solves the scale-and-translate placement for one subject. The subject is measured in document
    /// pixels first (the layer may already be scaled), the requested scale comes from the subject box
    /// height, four per-side caps keep the box inside the canvas at the anchor, and the origin is
    /// solved so the centroid lands on the anchor after scaling.
    /// </summary>
    private static bool TryPlan(
        ProjectManifest manifest,
        ProjectLayerRecord layer,
        Surface surface,
        SubjectBoundsResult subject,
        (double X, double Y) anchor,
        double targetHeightFraction,
        out FramingPlan plan)
    {
        plan = default;
        var transform = layer.Transform;
        // The pixel-to-document mapping is axis aligned only without a turn or a mirror; a rotated or
        // flipped placement is refused rather than framed by the wrong corner.
        if (!transform.IsValid || transform.FlipX || transform.FlipY
            || Math.Abs(transform.Rotation % 360) > 0
            || surface.Width < 1 || surface.Height < 1)
            return false;

        double ratioX = transform.Size.Width / surface.Width;
        double ratioY = transform.Size.Height / surface.Height;
        if (!double.IsFinite(ratioX) || !double.IsFinite(ratioY) || ratioX <= 0 || ratioY <= 0) return false;

        double left = transform.Origin.X + subject.MinX * ratioX;
        double right = transform.Origin.X + (subject.MaxX + 1) * ratioX;
        double top = transform.Origin.Y + subject.MinY * ratioY;
        double bottom = transform.Origin.Y + (subject.MaxY + 1) * ratioY;
        double centerX = transform.Origin.X + subject.CenterX * ratioX;
        double centerY = transform.Origin.Y + subject.CenterY * ratioY;
        double subjectHeight = bottom - top;
        if (!double.IsFinite(left) || !double.IsFinite(right) || !double.IsFinite(top) || !double.IsFinite(bottom)
            || !double.IsFinite(centerX) || !double.IsFinite(centerY)
            || !double.IsFinite(subjectHeight) || subjectHeight <= 0)
            return false;

        double anchorX = manifest.Width * anchor.X;
        double anchorY = manifest.Height * anchor.Y;
        double requested = targetHeightFraction * manifest.Height / subjectHeight;
        if (!double.IsFinite(requested) || requested <= 0) return false;

        // The four distances from the centroid to the subject's edges grow by the same scale as the
        // layer, so each one gives the largest scale that still fits its side of the anchor.
        double cap = double.PositiveInfinity;
        cap = Math.Min(cap, SideCap(anchorX, centerX - left));
        cap = Math.Min(cap, SideCap(manifest.Width - anchorX, right - centerX));
        cap = Math.Min(cap, SideCap(anchorY, centerY - top));
        cap = Math.Min(cap, SideCap(manifest.Height - anchorY, bottom - centerY));
        double scale = Math.Min(requested, cap);
        if (!double.IsFinite(scale) || scale <= 0) return false;

        double width = transform.Size.Width * scale;
        double height = transform.Size.Height * scale;
        double originX = anchorX - subject.CenterX / surface.Width * width;
        double originY = anchorY - subject.CenterY / surface.Height * height;
        if (!double.IsFinite(width) || !double.IsFinite(height)
            || !double.IsFinite(originX) || !double.IsFinite(originY)
            || width is < 1 or > MaximumPlacementSide || height is < 1 or > MaximumPlacementSide
            || Math.Abs(originX) > MaximumPlacementOffset || Math.Abs(originY) > MaximumPlacementOffset)
            return false;

        plan = new FramingPlan(scale, requested, anchorX, anchorY, originX, originY, width, height,
            anchorX, anchorY, subjectHeight * scale / manifest.Height, scale < requested - Epsilon);
        return true;
    }

    /// <summary>The largest scale a side allows; a zero-width side poses no limit.</summary>
    private static double SideCap(double available, double distance) =>
        distance <= Epsilon ? double.PositiveInfinity : available / distance;

    /// <summary>
    /// Keeps a layer's mask coherent with the framing. An independent mask is pinned at its current
    /// document placement, a linked mask placement follows through <see cref="LayerTransform.Following"/>,
    /// and a linked mask without its own placement needs no write because it inherits the transform.
    /// </summary>
    private static void AccompanyMask(ProjectSnapshot snapshot, ProjectLayerRecord layer, LayerTransform previous, LayerTransform next)
    {
        if (!snapshot.Masks.TryGetValue(layer.Id, out var mask) || (mask.Width <= 1 && mask.Height <= 1)) return;
        if (layer.MaskLinked == false)
        {
            if (layer.MaskPlacement is null && layer.MaskFile is not null) layer.MaskPlacement = Copy(previous);
            return;
        }
        if (layer.MaskPlacement is not { } placement) return;
        var followed = placement.Following(previous, next);
        if (!followed.IsValid) throw Refused();
        layer.MaskPlacement = followed;
    }

    // ---- helpers ----

    /// <summary>The uniform exception that aborts a draft for a request the library refuses.</summary>
    private static InvalidOperationException Refused() =>
        new("The layer's subject cannot be framed with this composition.");

    /// <summary>An independent copy of a placement; transforms are small records, never shared for writing.</summary>
    private static LayerTransform Copy(LayerTransform source) => new()
    {
        Origin = source.Origin,
        Size = source.Size,
        Rotation = source.Rotation,
        FlipX = source.FlipX,
        FlipY = source.FlipY,
        Sampling = source.Sampling,
    };

    /// <summary>Letters and digits only, folded to lower case, so mode spellings compare loosely.</summary>
    private static string Compact(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (char character in text)
        {
            if (!char.IsLetterOrDigit(character)) continue;
            builder.Append(char.ToLowerInvariant(character));
        }
        return builder.ToString();
    }
}

/// <summary>
/// What one <see cref="SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming"/> call measured and
/// wrote: the detected subject, the scale it applied and the fraction that produced, the composition
/// anchor and resulting placement, and whether the safe-fit cap reduced the requested size.
/// </summary>
/// <param name="LayerId">The framed layer.</param>
/// <param name="CompositionMode">The canonical mode that was applied.</param>
/// <param name="CanvasWidth">Canvas width at the time of the framing.</param>
/// <param name="CanvasHeight">Canvas height at the time of the framing.</param>
/// <param name="Subject">The subject box in image pixels.</param>
/// <param name="Scale">The uniform factor applied to the layer's placement.</param>
/// <param name="TargetHeightFraction">The share of canvas height the caller asked for.</param>
/// <param name="AppliedHeightFraction">The share of canvas height the subject actually occupies after
/// the safe-fit cap.</param>
/// <param name="AnchorX">The composition point's x in document pixels.</param>
/// <param name="AnchorY">The composition point's y in document pixels.</param>
/// <param name="OriginX">The written placement's left edge.</param>
/// <param name="OriginY">The written placement's top edge.</param>
/// <param name="Width">The written placement's width.</param>
/// <param name="Height">The written placement's height.</param>
/// <param name="SubjectCenterX">The subject centroid's document x after the framing; it equals
/// <paramref name="AnchorX"/>.</param>
/// <param name="SubjectCenterY">The subject centroid's document y after the framing; it equals
/// <paramref name="AnchorY"/>.</param>
/// <param name="Clamped">True when the safe-fit cap reduced the requested scale so the subject stayed
/// inside the canvas.</param>
/// <param name="Changed">True when the document changed and a history step was published.</param>
public sealed record SmartCropFramingResult(
    Guid LayerId,
    string CompositionMode,
    int CanvasWidth,
    int CanvasHeight,
    SubjectBoundsResult Subject,
    double Scale,
    double TargetHeightFraction,
    double AppliedHeightFraction,
    double AnchorX,
    double AnchorY,
    double OriginX,
    double OriginY,
    double Width,
    double Height,
    double SubjectCenterX,
    double SubjectCenterY,
    bool Clamped,
    bool Changed);
