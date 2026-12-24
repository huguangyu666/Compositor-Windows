namespace Compositor.Core;

/// <summary>The five vector badges <see cref="VectorBadgeLibrary"/> rasterizes.</summary>
public enum VectorBadgeKind
{
    /// <summary>
    /// A rounded comic balloon with a pointed tail at the lower left, the talk bubble of a comic
    /// caption overlay.
    /// </summary>
    ComicSpeechBubble,

    /// <summary>A jagged high-voltage bolt with a hot halo, the flash of a lightning badge.</summary>
    LightningBolt,

    /// <summary>A dark rounded label inside a glowing neon rim, the signed-tag badge of a title card.</summary>
    NeonPillBadge,

    /// <summary>A solid arrow pointing right, the callout marker of a how-to or an annotation.</summary>
    DirectionalArrow,

    /// <summary>A twelve-point starburst seal, the price-tag burst a promo or a sale sticker stamps on.</summary>
    StarburstStamp,
}

/// <summary>
/// Resolution-independent, anti-aliased vector badges for comic dialogs, lightning effect badges,
/// directional arrows and neon labels, one undoable layer per call.
/// <para>
/// Every shape is defined as a signed distance field in a normalized unit square and rasterized by
/// evaluating that field once per output pixel, then turning the distance into coverage with a
/// <c>smoothstep</c> across a one-pixel band. Nothing is sampled from a fixed atlas and no mip level
/// is ever chosen, so the same call produces a crisp edge on a 1-pixel-wide strip and on a 30-inch
/// retina canvas: <see cref="ApplyBadge"/> asks only how large the badge should be as a fraction of
/// the canvas, and the field answers correctly at every resolution. Stroke width scales with the
/// badge, so the ink keeps its weight, while the anti-aliased band stays exactly one pixel wide.
/// </para>
/// <para>
/// The layer is transparent outside its silhouette and premultiplied inside it, so it composites
/// over any plate. <see cref="VectorBadgeKind.ComicSpeechBubble"/>,
/// <see cref="VectorBadgeKind.LightningBolt"/>, <see cref="VectorBadgeKind.DirectionalArrow"/> and
/// <see cref="VectorBadgeKind.StarburstStamp"/> draw a filled body under a contrasting ink outline;
/// <see cref="VectorBadgeKind.NeonPillBadge"/> draws a dark capsule under a glowing rim, and
/// <see cref="VectorBadgeKind.LightningBolt"/> adds a hot halo. Callers can recolor any badge by
/// passing straight sRGB <see cref="ColorRgba"/> fill and stroke colors.
/// </para>
/// <para>
/// The whole call is one <see cref="EditorDocument.PrepareAutomation"/> step: the layer, its pixels,
/// the timeline, its clip and every keyframe publish together, so a single Undo takes the badge
/// away again. The clip is closed with <see cref="EditorDocument.SetAnimationClip"/> on
/// <c>[startFrame, endFrame)</c> and every key lands strictly inside that window, which is what
/// keeps a frame before or after the badge byte-identical to the untouched document — the badge
/// pops in, holds and pops out, and nothing ever leaks across a cut. Pixels are a pure function of
/// the arguments, so the same call always bakes the same bytes.
/// </para>
/// <para>
/// Arguments are validated rather than repaired: an unknown kind, a non-finite or out-of-range
/// center or size, an inverted, one-frame or over-long window, or a color the library cannot
/// premultiply is refused with <see langword="null"/> and the document is left exactly as it was.
/// A canvas that cannot hold the generated surface inside <see cref="Limits.MaxSurfacePixels"/>,
/// the document pixel budget or <see cref="Limits.MaxLayers"/> is refused the same way, before a
/// single pixel is allocated.
/// </para>
/// </summary>
public static class VectorBadgeLibrary
{
    /// <summary>Frames per second assumed while a document has no timeline yet.</summary>
    private const int DefaultFramesPerSecond = 30;

    /// <summary>Timeline length assumed while a document has no timeline yet.</summary>
    private const int DefaultTimelineFrames = 180;

    /// <summary>Prefix every generated layer name shares, so a caller can find them again.</summary>
    public const string LayerNamePrefix = "VectorBadge_";

    /// <summary>Shortest clip a badge is animated on: a single frame has no pop to show.</summary>
    public const int MinimumClipFrames = 2;

    /// <summary>Smallest badge diameter accepted, as a fraction of the shorter canvas side.</summary>
    public const double MinimumSizeFraction = 0.05;

    /// <summary>Largest badge diameter accepted, as a fraction of the shorter canvas side.</summary>
    public const double MaximumSizeFraction = 0.95;

    /// <summary>Diameter a caller gets when none is passed: a third of the shorter canvas side.</summary>
    public const double DefaultSizeFraction = 0.34;

    /// <summary>
    /// Smallest badge radius in pixels. A thumbnail canvas still gets a badge whose ink can be seen
    /// instead of a sub-pixel smudge, which is the same floor the other procedural libraries use.
    /// </summary>
    private const double MinimumRadiusPixels = 4.0;

    /// <summary>
    /// Surface margin around the badge, as a multiple of its radius. The extra ring is where the
    /// neon and lightning halos live; the silhouette itself always stays inside the unit square.
    /// </summary>
    private const double SurfaceOverhang = 1.30;

    /// <summary>Half of the one-pixel anti-aliased band a smoothstep edge is spread across.</summary>
    private const double AntiAliasHalfPixels = 0.5;

    /// <summary>How far a neon rim's halo reaches, as a fraction of the badge radius.</summary>
    private const double GlowHaloShare = 0.055;

    /// <summary>
    /// Shortest halo, so the falloff never divides by zero. It stays sub-pixel on purpose: a badge
    /// only a few pixels across has no room for a halo, and letting one fill its whole surface would
    /// turn a tiny badge into a smear.
    /// </summary>
    private const double MinimumGlowHaloPixels = 0.5;

    /// <summary>Peak alpha of the neon rim's outer halo.</summary>
    private const double NeonGlowDepth = 0.62;

    /// <summary>Peak alpha of the bolt's hot halo.</summary>
    private const double BoltGlowDepth = 0.28;

    /// <summary>Most keys one property is given; a longer clip samples the curves instead.</summary>
    private const int MaximumKeyedFrames = 240;

    /// <summary>Share of the clip the entrance pop occupies.</summary>
    private const double EntranceShare = 0.35;

    /// <summary>Share of the clip the exit collapse occupies.</summary>
    private const double ExitShare = 0.20;

    /// <summary>Scale the entrance pop starts from, so the badge grows into place.</summary>
    private const double EntranceStartScale = 0.55;

    /// <summary>How far past its final size the entrance pop swings before it settles.</summary>
    private const double EntranceOvershoot = 0.18;

    /// <summary>Scale the exit collapse ends on, so the badge shrinks away instead of cutting.</summary>
    private const double ExitEndScale = 0.86;

    /// <summary>How far the arrow slides, as a fraction of the shorter canvas side.</summary>
    private const double ArrowSlideShare = 0.055;

    /// <summary>In-plane wind the bolt unwinds from on its first frame, in degrees.</summary>
    private const double BoltTwistDegrees = 3.5;

    /// <summary>How deep the bolt's electric flicker dips, as a fraction of its opacity.</summary>
    private const double BoltFlickerDepth = 0.10;

    /// <summary>Radians per frame the bolt flickers at.</summary>
    private const double BoltFlickerRate = 1.7;

    /// <summary>In-plane wind the starburst unwinds from on its first frame, in degrees.</summary>
    private const double StarburstTwistDegrees = 9.0;

    /// <summary>How deep the neon rim's breathing pulse dips, as a fraction of its opacity.</summary>
    private const double NeonPulseDepth = 0.06;

    /// <summary>Radians per frame the neon rim breathes at.</summary>
    private const double NeonPulseRate = 0.55;

    // --- Silhouette tuning, in the normalized unit square the distance field is evaluated in ---

    /// <summary>Corner rounding of the speech balloon's body.</summary>
    private const double BubbleCornerRounding = 0.32;

    /// <summary>How smoothly the balloon's tail melts into its body.</summary>
    private const double BubbleTailBlend = 0.12;

    /// <summary>Points the starburst seal carries.</summary>
    private const int StarburstPointCount = 12;

    /// <summary>Outer radius of the starburst's spikes.</summary>
    private const double StarburstOuterRadius = 0.98;

    /// <summary>Radius the starburst's notches cut back to, which is what makes the spikes read.</summary>
    private const double StarburstInnerRadius = 0.44;

    /// <summary>
    /// Applies one anti-aliased vector badge to <paramref name="doc"/> and animates it in and out
    /// over <c>[startFrame, endFrame)</c>, as a single undoable step.
    /// </summary>
    /// <param name="doc">Document to edit; the badge, its pixels, its clip and its keys land on one
    /// undo step.</param>
    /// <param name="kind">Which badge to draw.</param>
    /// <param name="centerXFrac">Badge center X as a fraction of the canvas width, 0–1; a
    /// non-finite or out-of-range value refuses the call.</param>
    /// <param name="centerYFrac">Badge center Y as a fraction of the canvas height, 0–1; a
    /// non-finite or out-of-range value refuses the call.</param>
    /// <param name="sizeFrac">Badge diameter as a fraction of the shorter canvas side,
    /// <see cref="MinimumSizeFraction"/> through <see cref="MaximumSizeFraction"/>; a NaN, an
    /// infinity or an out-of-range value refuses the call. The shape is re-rendered from its
    /// distance field at whatever resolution this fraction works out to.</param>
    /// <param name="startFrame">First frame the badge is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the
    /// span must hold at least <see cref="MinimumClipFrames"/> frames and stay inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="fillColor">Straight sRGB body color; <see langword="null"/> uses the kind's own
    /// look. Its alpha is honored, so a translucent balloon stays see-through.</param>
    /// <param name="strokeColor">Straight sRGB outline color; <see langword="null"/> uses the kind's
    /// own look.</param>
    /// <returns>The created layer, or <see langword="null"/> when an argument, the window, the
    /// canvas or the document budget refuses the call, in which case nothing was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is <see langword="null"/>.</exception>
    public static ProjectLayerRecord? ApplyBadge(
        EditorDocument doc,
        VectorBadgeKind kind,
        double centerXFrac,
        double centerYFrac,
        double sizeFrac,
        int startFrame,
        int endFrame,
        ColorRgba? fillColor = null,
        ColorRgba? strokeColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!Enum.IsDefined(kind)
            || !IsFraction(centerXFrac) || !IsFraction(centerYFrac)
            || !ValidSize(sizeFrac)
            || !ValidClip(startFrame, endFrame)
            || fillColor is { IsValid: false } || strokeColor is { IsValid: false })
            return null;

        int width = CanvasWidth(doc), height = CanvasHeight(doc);
        double radius = Math.Max(sizeFrac * Math.Min(width, height) * 0.5, MinimumRadiusPixels);
        int box = (int)Math.Min(Limits.MaxSide, Math.Ceiling(2 * radius * SurfaceOverhang));
        if (!CanAllocate(doc, box, box)) return null;

        var fill = fillColor ?? DefaultFill(kind);
        var stroke = strokeColor ?? DefaultStroke(kind);
        var surface = BadgeSurface(kind, box, fill, stroke);
        var placement = Centered(width, height, box, box, centerXFrac, centerYFrac);

        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFramesPerSecond;
        int duration = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultTimelineFrames, endFrame);

        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(duration, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            created = draft.ImportImage(surface, LayerNamePrefix + KindLabel(kind));
            created.Transform = placement;
            ok &= draft.SetAnimationClip(created.Id, startFrame, endFrame);
            ok &= WriteEntranceAndExit(draft, created.Id, kind, startFrame, endFrame, width, height,
                Math.Clamp(centerXFrac, 0, 1) * width);
        }, LayerNamePrefix + KindLabel(kind));
        return ok && edit.Commit() ? created : null;
    }

    // --- Argument, timeline and budget guards ---

    /// <summary>Canvas width, never below the one pixel a transform needs.</summary>
    private static int CanvasWidth(EditorDocument doc) => Math.Max(1, doc.Snapshot.Manifest.Width);

    /// <summary>Canvas height, never below the one pixel a transform needs.</summary>
    private static int CanvasHeight(EditorDocument doc) => Math.Max(1, doc.Snapshot.Manifest.Height);

    /// <summary>True when the value is a finite fraction from 0 to 1.</summary>
    private static bool IsFraction(double value) => double.IsFinite(value) && value is >= 0 and <= 1;

    /// <summary>True when the caller's diameter is a finite fraction inside the advertised range.</summary>
    private static bool ValidSize(double sizeFrac) =>
        double.IsFinite(sizeFrac) && sizeFrac is >= MinimumSizeFraction and <= MaximumSizeFraction;

    /// <summary>
    /// True when <c>[startFrame, endFrame)</c> is a legal clip: a non-negative start, at least
    /// <see cref="MinimumClipFrames"/> frames, and an end inside the project's frame ceiling.
    /// </summary>
    private static bool ValidClip(int startFrame, int endFrame) =>
        startFrame >= 0 && endFrame <= ProjectTimeline.MaxFrames
        && endFrame >= startFrame + (long)MinimumClipFrames;

    /// <summary>Pixels the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long Pixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>
    /// True when one generated surface of this size can be allocated and the document still has
    /// room for one more layer. Checking first is the only way to keep "refused means untouched":
    /// <see cref="Surface"/> and the automation draft would otherwise throw after the work was done.
    /// </summary>
    private static bool CanAllocate(EditorDocument doc, int width, int height)
    {
        if (width < 1 || height < 1 || width > Limits.MaxSide || height > Limits.MaxSide) return false;
        if (doc.Snapshot.Manifest.Layers.Count >= Limits.MaxLayers) return false;
        long pixels = (long)width * height;
        return pixels <= Limits.MaxSurfacePixels && pixels <= Limits.DocumentPixelBudget - Pixels(doc.Snapshot);
    }

    /// <summary>
    /// Where a square layer of <paramref name="box"/> pixels sits when it is centered on a fraction
    /// of the canvas.
    /// </summary>
    private static LayerTransform Centered(int canvasWidth, int canvasHeight, int boxWidth, int boxHeight,
        double centerXFrac, double centerYFrac)
    {
        double centerX = Math.Clamp(centerXFrac, 0, 1) * canvasWidth;
        double centerY = Math.Clamp(centerYFrac, 0, 1) * canvasHeight;
        return new LayerTransform
        {
            Origin = new PointD(centerX - boxWidth / 2.0, centerY - boxHeight / 2.0),
            Size = new SizeD(boxWidth, boxHeight),
        };
    }

    /// <summary>The layer-name suffix a kind is known by.</summary>
    private static string KindLabel(VectorBadgeKind kind) => kind switch
    {
        VectorBadgeKind.ComicSpeechBubble => "ComicSpeechBubble",
        VectorBadgeKind.LightningBolt => "LightningBolt",
        VectorBadgeKind.NeonPillBadge => "NeonPillBadge",
        VectorBadgeKind.DirectionalArrow => "DirectionalArrow",
        _ => "StarburstStamp",
    };

    /// <summary>Body color a kind uses when the caller names none.</summary>
    private static ColorRgba DefaultFill(VectorBadgeKind kind) => kind switch
    {
        VectorBadgeKind.ComicSpeechBubble => new(0.98, 0.98, 0.95),
        VectorBadgeKind.LightningBolt => new(1.00, 0.86, 0.22),
        VectorBadgeKind.NeonPillBadge => new(0.05, 0.04, 0.10),
        VectorBadgeKind.DirectionalArrow => new(0.95, 0.24, 0.18),
        _ => new(1.00, 0.74, 0.16),
    };

    /// <summary>Outline color a kind uses when the caller names none.</summary>
    private static ColorRgba DefaultStroke(VectorBadgeKind kind) => kind switch
    {
        VectorBadgeKind.ComicSpeechBubble => new(0.05, 0.05, 0.08),
        VectorBadgeKind.LightningBolt => new(0.09, 0.07, 0.14),
        VectorBadgeKind.NeonPillBadge => new(0.32, 0.92, 1.00),
        VectorBadgeKind.DirectionalArrow => new(0.06, 0.05, 0.07),
        _ => new(0.62, 0.05, 0.12),
    };

    // --- Procedural surface (anti-aliased, premultiplied RGBA8) ---

    /// <summary>
    /// The badge silhouette as one signed distance field in the normalized unit square: negative
    /// inside the ink boundary, positive outside it, and measured in unit lengths so a stroke of a
    /// fixed unit width keeps its visual weight at every resolution.
    /// </summary>
    private static Func<double, double, double> ShapeField(VectorBadgeKind kind) => kind switch
    {
        VectorBadgeKind.ComicSpeechBubble => SpeechBubbleField(),
        VectorBadgeKind.NeonPillBadge => NeonPillDistance,
        VectorBadgeKind.DirectionalArrow => ArrowField(),
        VectorBadgeKind.LightningBolt => PolygonField(BoltVertices()),
        _ => PolygonField(StarburstVertices()),
    };

    /// <summary>Half the outline width a kind draws, in unit lengths.</summary>
    private static double StrokeHalfWidth(VectorBadgeKind kind) => kind switch
    {
        VectorBadgeKind.ComicSpeechBubble => 0.028,
        VectorBadgeKind.LightningBolt => 0.020,
        VectorBadgeKind.NeonPillBadge => 0.018,
        VectorBadgeKind.DirectionalArrow => 0.022,
        _ => 0.016,
    };

    /// <summary>Peak alpha of a kind's outer halo; zero means the badge has no halo at all.</summary>
    private static double GlowDepth(VectorBadgeKind kind) => kind switch
    {
        VectorBadgeKind.NeonPillBadge => NeonGlowDepth,
        VectorBadgeKind.LightningBolt => BoltGlowDepth,
        _ => 0,
    };

    /// <summary>
    /// The color a halo burns in: the neon rim glows in its own stroke color, while the bolt heats
    /// its fill toward white so the halo reads as current rather than as a shadow.
    /// </summary>
    private static ColorRgba GlowTint(VectorBadgeKind kind, in ColorRgba fill, in ColorRgba stroke) =>
        kind == VectorBadgeKind.NeonPillBadge
            ? stroke
            : new ColorRgba(fill.Red + (1 - fill.Red) * 0.55, fill.Green + (1 - fill.Green) * 0.55,
                fill.Blue + (1 - fill.Blue) * 0.55);

    /// <summary>
    /// Rasterizes one badge: for every pixel the field gives a signed distance in unit lengths,
    /// which is converted to pixels and passed through <see cref="SmoothStep"/> once for the body,
    /// once for the outline band and once for the halo. The three coverages are composited front to
    /// back and written premultiplied, so a channel can never carry more color than its own alpha
    /// and the pixels outside the silhouette stay perfectly transparent.
    /// </summary>
    private static Surface BadgeSurface(VectorBadgeKind kind, int box, in ColorRgba fill, in ColorRgba stroke)
    {
        var surface = new Surface(box, box);
        var field = ShapeField(kind);
        double center = box * 0.5;
        // Pixels per unit length: the silhouette spans [-1, 1] of the unit square, and the surface
        // carries SurfaceOverhang worth of halo around it.
        double scale = Math.Max(box / (2.0 * SurfaceOverhang), 0.0001);
        double strokeHalf = StrokeHalfWidth(kind) * scale;
        double glowDepth = GlowDepth(kind);
        double halo = Math.Max(MinimumGlowHaloPixels, scale * GlowHaloShare);
        var glowTint = GlowTint(kind, fill, stroke);
        byte[] pixels = surface.Pixels;

        for (int y = 0; y < box; y++)
        {
            int row = y * surface.Stride;
            double unitY = (y + 0.5 - center) / scale;
            for (int x = 0; x < box; x++)
            {
                double unitX = (x + 0.5 - center) / scale;
                double distance = field(unitX, unitY) * scale;
                double bodyCoverage = 1 - SmoothStep(-AntiAliasHalfPixels, AntiAliasHalfPixels, distance);
                double outlineCoverage = 1 - SmoothStep(strokeHalf - AntiAliasHalfPixels,
                    strokeHalf + AntiAliasHalfPixels, Math.Abs(distance));
                double glowCoverage = glowDepth <= 0
                    ? 0
                    : Math.Exp(-Math.Max(0, Math.Abs(distance) - strokeHalf) / halo) * glowDepth;

                double red = 0, green = 0, blue = 0, alpha = 0;
                if (glowCoverage > 0)
                    Over(ref red, ref green, ref blue, ref alpha, glowTint.Red, glowTint.Green, glowTint.Blue,
                        Math.Clamp(glowCoverage, 0, 1));
                if (bodyCoverage > 0)
                    Over(ref red, ref green, ref blue, ref alpha, fill.Red, fill.Green, fill.Blue,
                        Math.Clamp(bodyCoverage, 0, 1) * fill.Alpha);
                if (outlineCoverage > 0)
                    Over(ref red, ref green, ref blue, ref alpha, stroke.Red, stroke.Green, stroke.Blue,
                        Math.Clamp(outlineCoverage, 0, 1) * stroke.Alpha);
                if (alpha <= 0) continue;

                int at = row + x * 4;
                int alphaByte = (int)Math.Round(Math.Clamp(alpha, 0, 1) * 255.0, MidpointRounding.AwayFromZero);
                pixels[at] = PremultipliedByte(red, alphaByte);
                pixels[at + 1] = PremultipliedByte(green, alphaByte);
                pixels[at + 2] = PremultipliedByte(blue, alphaByte);
                pixels[at + 3] = (byte)alphaByte;
            }
        }
        return surface;
    }

    /// <summary>Composites one straight-alpha sample over the premultiplied accumulator.</summary>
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

    /// <summary>One premultiplied channel byte, never above the pixel's own alpha.</summary>
    private static byte PremultipliedByte(double channel, int alphaByte) => (byte)Math.Clamp(
        (int)Math.Round(Math.Clamp(channel, 0, 1) * 255.0, MidpointRounding.AwayFromZero), 0, alphaByte);

    /// <summary>
    /// The smoothstep the whole library edges with: a cubic Hermite ramp from 0 at
    /// <paramref name="edge0"/> to 1 at <paramref name="edge1"/>. Its zero derivative at both ends
    /// is what turns a hard distance threshold into a soft one-pixel edge.
    /// </summary>
    private static double SmoothStep(double edge0, double edge1, double value)
    {
        if (edge0 == edge1) return value < edge0 ? 0 : 1;
        double t = Math.Clamp((value - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    // --- Distance primitives (unit square, y down) ---

    /// <summary>Signed distance to a rounded box centered on the origin; negative inside.</summary>
    private static double RoundedBox(double x, double y, double halfWidth, double halfHeight, double rounding)
    {
        double qx = Math.Abs(x) - (halfWidth - rounding);
        double qy = Math.Abs(y) - (halfHeight - rounding);
        double outsideX = Math.Max(qx, 0), outsideY = Math.Max(qy, 0);
        return Math.Sqrt(outsideX * outsideX + outsideY * outsideY) + Math.Min(Math.Max(qx, qy), 0) - rounding;
    }

    /// <summary>
    /// Signed distance to a simple polygon: the exact distance to its boundary, negated inside the
    /// winding. Every silhouette that is not a rounded box goes through this one primitive, so the
    /// sign is decided once, by the crossing count, instead of by the edge a point happens to be
    /// nearest to — which is what keeps the concave corners of a bolt and the spikes of a starburst
    /// from inverting.
    /// </summary>
    private static double Polygon(double x, double y, double[] xs, double[] ys)
    {
        int count = xs.Length;
        double nearestX = xs[0] - x, nearestY = ys[0] - y;
        double squared = nearestX * nearestX + nearestY * nearestY;
        double sign = 1;
        for (int index = 0, previous = count - 1; index < count; previous = index++)
        {
            double vertexX = xs[index], vertexY = ys[index];
            double edgeX = xs[previous] - vertexX, edgeY = ys[previous] - vertexY;
            double toPixelX = x - vertexX, toPixelY = y - vertexY;
            double along = Math.Clamp((toPixelX * edgeX + toPixelY * edgeY)
                / Math.Max(edgeX * edgeX + edgeY * edgeY, 1e-12), 0, 1);
            double gapX = toPixelX - edgeX * along, gapY = toPixelY - edgeY * along;
            squared = Math.Min(squared, gapX * gapX + gapY * gapY);
            bool aboveStart = y >= vertexY, belowEnd = y < ys[previous];
            bool toTheRight = edgeX * toPixelY > edgeY * toPixelX;
            if ((aboveStart && belowEnd && toTheRight) || (!aboveStart && !belowEnd && !toTheRight)) sign = -sign;
        }
        return sign * Math.Sqrt(squared);
    }

    /// <summary>
    /// The speech balloon: a rounded body with a tail hanging off its lower left, blended with a
    /// polynomial smooth minimum so the two silhouettes join on a soft fillet instead of a seam.
    /// </summary>
    private static Func<double, double, double> SpeechBubbleField()
    {
        var (tailX, tailY) = TailVertices();
        return (x, y) => SmoothMinimum(
            RoundedBox(x, y + 0.10, 0.90, 0.68, BubbleCornerRounding),
            Polygon(x, y, tailX, tailY),
            BubbleTailBlend);
    }

    /// <summary>The neon label: one capsule, wide enough to hold a short word.</summary>
    private static double NeonPillDistance(double x, double y) => RoundedBox(x, y, 0.92, 0.44, 0.44);

    /// <summary>
    /// The arrow: a rounded shaft welded to a triangular head. The union is a hard minimum on
    /// purpose — an arrow is a sharp object, and the two solids overlap far enough that the seam
    /// never shows.
    /// </summary>
    private static Func<double, double, double> ArrowField()
    {
        var (headX, headY) = ArrowHeadVertices();
        return (x, y) => Math.Min(
            RoundedBox(x + 0.32, y, 0.68, 0.22, 0.11),
            Polygon(x, y, headX, headY));
    }

    /// <summary>Polynomial smooth minimum: the union of two fields with a rounded joint.</summary>
    private static double SmoothMinimum(double left, double right, double rounding)
    {
        double blend = Math.Clamp(0.5 + 0.5 * (right - left) / rounding, 0, 1);
        return right + (left - right) * blend - rounding * blend * (1 - blend);
    }

    /// <summary>
    /// The bolt's outline as a six-point polygon: a band from the top point down the left, a step
    /// in the middle, and the lower band down to the bottom point, which is the classic flash
    /// silhouette.
    /// </summary>
    private static (double[] Xs, double[] Ys) BoltVertices() => (
        [0.30, -0.62, -0.08, -0.30, 0.62, 0.08],
        [-0.98, 0.02, 0.02, 0.98, -0.12, -0.12]);

    /// <summary>The balloon's tail, a triangle whose two upper corners sit inside the body.</summary>
    private static (double[] Xs, double[] Ys) TailVertices() => (
        [-0.52, -0.72, 0.02],
        [0.34, 0.98, 0.46]);

    /// <summary>The arrow's head, a triangle whose left edge is buried in the shaft.</summary>
    private static (double[] Xs, double[] Ys) ArrowHeadVertices() => (
        [0.28, 1.00, 0.28],
        [0.84, 0.00, -0.84]);

    /// <summary>
    /// The starburst seal's outline: <see cref="StarburstPointCount"/> spikes alternating between
    /// the outer and inner radius, first point straight up.
    /// </summary>
    private static (double[] Xs, double[] Ys) StarburstVertices()
    {
        int count = StarburstPointCount * 2;
        var xs = new double[count];
        var ys = new double[count];
        double step = Math.PI / StarburstPointCount;
        for (int index = 0; index < count; index++)
        {
            double angle = -Math.PI / 2 + index * step;
            double radius = (index & 1) == 0 ? StarburstOuterRadius : StarburstInnerRadius;
            xs[index] = Math.Cos(angle) * radius;
            ys[index] = Math.Sin(angle) * radius;
        }
        return (xs, ys);
    }

    /// <summary>Adapts a prepared polygon to the field signature the rasterizer evaluates.</summary>
    private static Func<double, double, double> PolygonField((double[] Xs, double[] Ys) vertices) =>
        (x, y) => Polygon(x, y, vertices.Xs, vertices.Ys);

    // --- Entrance pop and exit collapse ---

    /// <summary>
    /// Writes the badge's whole motion: a sine pop that overshoots slightly before it
    /// settles, a hold, and an exit collapse that has reached nothing on the clip's last frame.
    /// Every key lands inside <c>[startFrame, endFrame)</c>, so no frame outside the clip can be
    /// affected, and the curves are sampled rather than approximated once the clip outgrows
    /// <see cref="MaximumKeyedFrames"/>.
    /// </summary>
    private static bool WriteEntranceAndExit(EditorDocument draft, Guid layerId, VectorBadgeKind kind,
        int startFrame, int endFrame, int canvasWidth, int canvasHeight, double centerX)
    {
        int span = endFrame - startFrame;
        double entranceFrames = Math.Max(1.0, (span - 1) * EntranceShare);
        double exitFrames = Math.Max(1.0, (span - 1) * ExitShare);
        double slide = kind == VectorBadgeKind.DirectionalArrow ? ArrowSlideShare * Math.Min(canvasWidth, canvasHeight) : 0;
        bool twist = kind is VectorBadgeKind.LightningBolt or VectorBadgeKind.StarburstStamp;
        double twistDegrees = kind == VectorBadgeKind.LightningBolt ? BoltTwistDegrees : StarburstTwistDegrees;

        bool ok = true;
        foreach (int frame in KeyFrames(startFrame, endFrame, MaximumKeyedFrames))
        {
            int elapsed = frame - startFrame;
            // Both ramps are already part-way open on their first frame, so a two-frame badge is
            // visible on the frame it starts instead of spending its only frame at zero.
            double entrance = Math.Clamp((elapsed + 1) / entranceFrames, 0, 1);
            double exit = Math.Clamp((endFrame - 1 - frame) / exitFrames, 0, 1);
            double pop = EntrancePop(entrance);
            double scale = (EntranceStartScale + (1 - EntranceStartScale) * pop)
                * (ExitEndScale + (1 - ExitEndScale) * exit);
            double opacity = Math.Pow(entrance, 0.8) * exit;
            opacity *= kind switch
            {
                // A bolt stutters instead of fading evenly; a neon rim breathes.
                VectorBadgeKind.LightningBolt => 1 - BoltFlickerDepth + BoltFlickerDepth * Math.Cos(elapsed * BoltFlickerRate),
                VectorBadgeKind.NeonPillBadge => 1 - NeonPulseDepth + NeonPulseDepth * Math.Cos(elapsed * NeonPulseRate),
                _ => 1.0,
            };

            var values = new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.ScaleX] = scale,
                [AnimationProperty.ScaleY] = scale,
                [AnimationProperty.Opacity] = Math.Clamp(opacity, 0, 1),
            };
            if (slide > 0)
            {
                // The arrow flies in from the left and leaves to the right, so its direction of
                // travel reinforces the way it points. The pop's overshoot is clamped away here: a
                // callout that drifted back the way it came would read as a mistake, while the
                // scale is free to swing past its final size.
                values[AnimationProperty.PositionX] = centerX - (1 - Math.Min(pop, 1.0)) * slide + (1 - exit) * slide;
            }
            if (twist)
                values[AnimationProperty.Rotation] = -twistDegrees * (1 - pop);
            ok &= draft.SetAnimationKeys(layerId, frame, values, "linear");
        }
        return ok;
    }

    /// <summary>
    /// Frames the entrance and exit are keyed on: every frame of a short clip, and an even sample
    /// of a long one — always including the first and last visible frames, so the pop opens on the
    /// frame it starts and the collapse has finished on the last frame it draws.
    /// </summary>
    private static IEnumerable<int> KeyFrames(int startFrame, int endFrame, int maximum)
    {
        int span = endFrame - startFrame;
        int count = Math.Min(span, maximum);
        if (count <= 1)
        {
            yield return startFrame;
            yield break;
        }
        for (int index = 0; index < count; index++)
            yield return startFrame + (int)Math.Round(index * (span - 1) / (double)(count - 1), MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// The entrance pop: a sine swell carrying a bell-shaped overshoot. The sine makes the first
    /// frames of the clip small, the bell swings the badge a little past its final size in the
    /// middle of the ramp, and both ends are exactly 0 and 1, so a pop never starts or lands on a
    /// discontinuity — which is what makes it read as a burst rather than as a fade.
    /// </summary>
    private static double EntrancePop(double t)
    {
        double clamped = Math.Clamp(t, 0, 1);
        return Math.Sin(clamped * Math.PI * 0.5) * (1 + EntranceOvershoot * Math.Sin(Math.PI * clamped));
    }
}
