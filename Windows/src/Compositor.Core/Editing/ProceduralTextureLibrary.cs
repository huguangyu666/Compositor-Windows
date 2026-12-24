namespace Compositor.Core;

/// <summary>
/// Four deterministic procedural texture generators for material, print and drafting plates: brushed
/// metal, vintage paper grain, a comic halftone dot screen and a precision blueprint grid. Every call
/// rasterizes a full canvas RGBA surface from arithmetic alone — no source image, no stock asset and no
/// download — and inserts it as one ordinary, editable raster layer clipped to
/// <c>[startFrame, endFrame)</c>, so a material plate lives in the document's own pixel space and
/// travels with the project.
/// <list type="number">
///   <item><see cref="AddBrushedMetalTexture"/>: linear brush striations under two soft highlights and a
///   few hairline scratches, the sheen a polished aluminum or steel sheet throws back.</item>
///   <item><see cref="AddVintagePaperTexture"/>: warm aged stock with broad foxing, paper fiber tooth,
///   a darkened border and a scatter of dust, at whatever grain the caller asks for.</item>
///   <item><see cref="AddComicHalftoneTexture"/>: a 45 degree dot screen whose dots swell along a
///   diagonal tone ramp, laid over a printed sheet instead of over a photograph.</item>
///   <item><see cref="AddBlueprintGridTexture"/>: a major and minor engineering lattice with a drawn
///   border frame on an exposure-graded cyanotype sheet.</item>
/// </list>
/// <para>
/// Nothing here is random: the two seeded textures (brushed metal and vintage paper) draw their
/// striations, mottling and dust from a 64 bit lattice hash keyed by the <c>seed</c> argument, and the
/// two geometric textures (comic halftone and blueprint grid) are pure lattice math. The same arguments
/// therefore always produce the same bytes on every machine and every run, which is what lets a plate be
/// regenerated or reviewed after the fact.
/// </para>
/// <para>
/// Each call opens one detached automation draft, draws its surface, imports it and closes the clip
/// there, then publishes exactly one history step: one <c>Undo()</c> removes the layer, its pixels and
/// its track and puts the timeline back as it was. Nothing is written when a request is refused — a span
/// shorter than <see cref="MinimumClipFrames"/> frames or outside <see cref="ProjectTimeline.MaxFrames"/>,
/// a color whose channels are not finite sRGB values, a dot pitch or subdivision count outside its
/// documented range, or a canvas the document pixel budget cannot afford returns <see langword="null"/>
/// and leaves the document alone. A scalar that is NaN or infinite falls back to its documented default
/// and a finite one outside its range is clamped, so no caller can poison the pixels with an arithmetic
/// accident. Each texture is opaque, because a material plate covers the canvas; the requested opacity
/// rides on the layer's own opacity instead, so the plate stays retunable in the editor afterwards.
/// The MCP tool <c>editor_procedural_texture</c> exposes all four through
/// <c>Compositor.Mcp/EditorTools.ProceduralTexture.cs</c>.
/// </para>
/// </summary>
public static class ProceduralTextureLibrary
{
    // --- Published limits and defaults: the MCP schema and the tests read these ---

    /// <summary>Frames a texture clip must hold: the clip has to stay open for at least one frame.</summary>
    public const int MinimumClipFrames = 2;

    /// <summary>Timeline length a texture creates when the document has no timeline yet, in frames.</summary>
    public const int DefaultTimelineFrames = 180;

    /// <summary>Frame rate used when the document has no timeline yet, matching the project default.</summary>
    public const int DefaultFramesPerSecond = 24;

    /// <summary>Seed a seeded texture uses when none is passed, so a plate reproduces until told otherwise.</summary>
    public const int DefaultSeed = 42;

    /// <summary>Lowest brush strength <see cref="AddBrushedMetalTexture"/> accepts; zero is a plain plate.</summary>
    public const double MinStreakIntensity = 0;

    /// <summary>Highest brush strength a metal plate accepts, where the striations are fully drawn.</summary>
    public const double MaxStreakIntensity = 1;

    /// <summary>Brush strength a metal plate uses when none is passed.</summary>
    public const double DefaultStreakIntensity = .25;

    /// <summary>Layer opacity a metal plate uses when none is passed.</summary>
    public const double DefaultMetalOpacity = 1.0;

    /// <summary>Lowest paper grain a plate accepts; zero is smooth stock with no tooth.</summary>
    public const double MinGrainAmount = 0;

    /// <summary>Highest paper grain a plate accepts, where the fiber is at its coarsest.</summary>
    public const double MaxGrainAmount = 1;

    /// <summary>Paper grain a plate uses when none is passed.</summary>
    public const double DefaultGrainAmount = .18;

    /// <summary>Layer opacity a paper plate uses when none is passed.</summary>
    public const double DefaultPaperOpacity = .85;

    /// <summary>Smallest halftone cell a plate accepts, in document pixels.</summary>
    public const int MinCellSizePx = 2;

    /// <summary>Largest halftone cell a plate accepts, in document pixels.</summary>
    public const int MaxCellSizePx = 256;

    /// <summary>Halftone cell a plate uses when none is passed.</summary>
    public const int DefaultCellSizePx = 12;

    /// <summary>Smallest dot a halftone accepts, as a fraction of the cell's own half diagonal.</summary>
    public const double MinDotRadiusRatio = .05;

    /// <summary>Largest dot a halftone accepts; a full dot merges its cells into solid ink.</summary>
    public const double MaxDotRadiusRatio = 1;

    /// <summary>Dot size a halftone uses when none is passed.</summary>
    public const double DefaultDotRadiusRatio = .38;

    /// <summary>Layer opacity a halftone uses when none is passed, light enough to shade a shot.</summary>
    public const double DefaultHalftoneOpacity = .45;

    /// <summary>Smallest major grid pitch a blueprint accepts, in document pixels.</summary>
    public const int MinMajorGridPx = 4;

    /// <summary>Largest major grid pitch a blueprint accepts, in document pixels.</summary>
    public const int MaxMajorGridPx = 2_048;

    /// <summary>Major grid pitch a blueprint uses when none is passed.</summary>
    public const int DefaultMajorGridPx = 64;

    /// <summary>Fewest minor divisions per major cell a blueprint accepts.</summary>
    public const int MinMinorSubdivisions = 1;

    /// <summary>Most minor divisions per major cell a blueprint accepts.</summary>
    public const int MaxMinorSubdivisions = 16;

    /// <summary>Minor divisions per major cell a blueprint uses when none is passed.</summary>
    public const int DefaultMinorSubdivisions = 4;

    /// <summary>Layer opacity a blueprint uses when none is passed.</summary>
    public const double DefaultBlueprintOpacity = 1.0;

    /// <summary>Lowest layer opacity any texture accepts; zero renders a valid but invisible plate.</summary>
    public const double MinOpacity = 0;

    /// <summary>Highest layer opacity any texture accepts.</summary>
    public const double MaxOpacity = 1;

    // --- Fixed tuning ---

    /// <summary>Default metal tint: a neutral, very slightly cool aluminum.</summary>
    private static readonly ColorRgba DefaultMetalColor = new(.60, .62, .65);

    /// <summary>Default paper tint: warm, already a little yellowed.</summary>
    private static readonly ColorRgba DefaultPaperTint = new(.93, .87, .75);

    /// <summary>Default halftone ink: a black with a hint of violet, the way comic ink dries.</summary>
    private static readonly ColorRgba DefaultHalftoneInk = new(.07, .06, .09);

    /// <summary>Default halftone sheet: an uncoated white that has warmed very slightly.</summary>
    private static readonly ColorRgba DefaultHalftonePaper = new(.98, .96, .91);

    /// <summary>Default blueprint sheet: the deep Prussian blue of a cyanotype print.</summary>
    private static readonly ColorRgba DefaultBlueprintBackground = new(.05, .16, .33);

    /// <summary>Default blueprint line: the pale cyan a drawing is photographed onto the sheet in.</summary>
    private static readonly ColorRgba DefaultBlueprintLine = new(.70, .88, 1.0);

    /// <summary>Distance between the two highlights of a metal plate, in canvas heights.</summary>
    private const double MetalUpperSheenCenter = .32;

    /// <summary>Spread of the upper highlight of a metal plate, in canvas heights.</summary>
    private const double MetalUpperSheenWidth = .13;

    /// <summary>Center of the lower bounce a metal plate picks up from the floor.</summary>
    private const double MetalLowerSheenCenter = .80;

    /// <summary>Spread of that lower bounce, in canvas heights.</summary>
    private const double MetalLowerSheenWidth = .30;

    /// <summary>Share of a highlight's own strength that is lifted into the pixel on top of the tint.</summary>
    private const double MetalSheenLift = .55;

    /// <summary>Strength of the narrow specular band across the upper third of a metal plate.</summary>
    private const double MetalUpperSheenStrength = .42;

    /// <summary>Strength of the softer bounce a metal plate picks up below its mid line.</summary>
    private const double MetalLowerSheenStrength = .10;

    /// <summary>How hard the brush grain modulates the tint; the streak argument scales this.</summary>
    private const double MetalStreakGain = 1.8;

    /// <summary>How far a metal plate's edge falls into shade, as a fraction of its tint.</summary>
    private const double MetalEdgeShade = .18;

    /// <summary>Distance between the two lines of a blueprint's drafting border, in pixels.</summary>
    private const double BlueprintBorderSpacing = 5;

    /// <summary>Share of tone the exposure ramp of a blueprint adds from the bottom to the top.</summary>
    private const double BlueprintExposureRange = .10;

    /// <summary>Seed of the fixed per-pixel tooth on a halftone plate: print texture never repeats.</summary>
    private const uint HalftoneToothSeed = 0x4F1B_BCD3u;

    /// <summary>Seed of the fixed per-pixel tooth on a blueprint sheet.</summary>
    private const uint BlueprintToothSeed = 0xB1E5_2C7Du;

    /// <summary>Distance from a halftone cell's center to its corner: the longest dot a cell can hold.</summary>
    private const double DotCellHalfDiagonal = .7071067811865476;

    // --- Texture 1: brushed metal ---

    /// <summary>
    /// A brushed metal plate: fine horizontal striations drawn by anisotropic noise under two soft
    /// highlights, a gentle edge falloff, and two or three hairline scratches the polishing wheel left
    /// behind. The straight brush direction makes the sheet read as extruded aluminum, stainless or a
    /// titanium panel; the highlights are what let it read as metal rather than as gray noise.
    /// </summary>
    /// <param name="doc">Document to edit; the whole plate lands on one undo step.</param>
    /// <param name="startFrame">First frame the plate is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least <see cref="MinimumClipFrames"/> frames and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="baseColor">sRGB tint of the metal, each channel from 0 to 1; the highlight and shade
    /// ramp multiply into it. Its alpha is ignored, because the plate is opaque and the layer carries the
    /// opacity. <see langword="null"/> uses a neutral aluminum. A color that is not finite or falls
    /// outside 0–1 refuses the call.</param>
    /// <param name="streakIntensity">Brush strength, clamped to
    /// <see cref="MinStreakIntensity"/>–<see cref="MaxStreakIntensity"/>; zero paints a plain plate, the
    /// top of the range a heavily grained one. A NaN or infinite value falls back to
    /// <see cref="DefaultStreakIntensity"/>.</param>
    /// <param name="seed">Any integer; it alone decides where the striations, the scratches and the
    /// per-pixel sparkle land, so the same arguments always paint the same bytes.</param>
    /// <param name="opacity">Layer opacity, clamped to <see cref="MinOpacity"/>–<see cref="MaxOpacity"/>; a
    /// NaN or infinite value falls back to <see cref="DefaultMetalOpacity"/>.</param>
    /// <returns>The new plate layer, or <see langword="null"/> when the range, the color, the canvas or the
    /// document pixel budget refuses the call, in which case nothing was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? AddBrushedMetalTexture(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        ColorRgba? baseColor = null,
        double streakIntensity = DefaultStreakIntensity,
        int seed = DefaultSeed,
        double opacity = DefaultMetalOpacity)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame) || baseColor is { IsValid: false }) return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        if (!FitsBudget(doc, width, height)) return null;

        double strength = Finite(streakIntensity, DefaultStreakIntensity, MinStreakIntensity, MaxStreakIntensity);
        double layerOpacity = Finite(opacity, DefaultMetalOpacity, MinOpacity, MaxOpacity);
        var surface = BrushedMetalSurface(width, height, baseColor ?? DefaultMetalColor, strength, SeedState(seed));
        return Publish(doc, surface, "Texture_BrushedMetal", "ProceduralBrushedMetalTexture", startFrame, endFrame, layerOpacity);
    }

    // --- Texture 2: vintage paper ---

    /// <summary>
    /// An aged paper sheet: broad warm foxing mottling, paper fiber tooth at the requested grain, a
    /// darkened border where the stock has been handled and a sparse scatter of dust and fiber clumps.
    /// The plate is meant to sit over a shot — under a comic or magazine look, as a background for type,
    /// or multiply-blended to age an existing picture — which is why its default layer opacity is below
    /// one.
    /// </summary>
    /// <param name="doc">Document to edit; the whole sheet lands on one undo step.</param>
    /// <param name="startFrame">First frame the sheet is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least <see cref="MinimumClipFrames"/> frames and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="paperTint">sRGB tint of the stock, each channel from 0 to 1; the mottling and the grain
    /// modulate it. Its alpha is ignored, because the plate is opaque and the layer carries the opacity.
    /// <see langword="null"/> uses a warm yellowed cream. A color that is not finite or falls outside
    /// 0–1 refuses the call.</param>
    /// <param name="grainAmount">Fiber and tooth strength, clamped to
    /// <see cref="MinGrainAmount"/>–<see cref="MaxGrainAmount"/>; zero paints smooth stock. A NaN or
    /// infinite value falls back to <see cref="DefaultGrainAmount"/>.</param>
    /// <param name="seed">Any integer; it alone decides where the foxing, the fiber and the dust specks
    /// land, so the same arguments always paint the same bytes.</param>
    /// <param name="opacity">Layer opacity, clamped to <see cref="MinOpacity"/>–<see cref="MaxOpacity"/>; a
    /// NaN or infinite value falls back to <see cref="DefaultPaperOpacity"/>.</param>
    /// <returns>The new sheet layer, or <see langword="null"/> when the range, the tint, the canvas or the
    /// document pixel budget refuses the call, in which case nothing was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? AddVintagePaperTexture(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        ColorRgba? paperTint = null,
        double grainAmount = DefaultGrainAmount,
        int seed = DefaultSeed,
        double opacity = DefaultPaperOpacity)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame) || paperTint is { IsValid: false }) return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        if (!FitsBudget(doc, width, height)) return null;

        double grain = Finite(grainAmount, DefaultGrainAmount, MinGrainAmount, MaxGrainAmount);
        double layerOpacity = Finite(opacity, DefaultPaperOpacity, MinOpacity, MaxOpacity);
        var surface = VintagePaperSurface(width, height, paperTint ?? DefaultPaperTint, grain, SeedState(seed));
        return Publish(doc, surface, "Texture_VintagePaper", "ProceduralVintagePaperTexture", startFrame, endFrame, layerOpacity);
    }

    // --- Texture 3: comic halftone ---

    /// <summary>
    /// A comic halftone screen: a 45 degree dot lattice whose dots swell along a diagonal tone ramp and a
    /// soft corner falloff, drawn as ink on a printed sheet. The screen is a plate of its own rather than
    /// a filter over the shot, so it can shade type, form a panel background or be screen-blended over a
    /// drawing; the default opacity of 0.45 is chosen to let whatever sits under it read through.
    /// </summary>
    /// <param name="doc">Document to edit; the whole screen lands on one undo step.</param>
    /// <param name="startFrame">First frame the screen is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least <see cref="MinimumClipFrames"/> frames and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="dotColor">sRGB ink color, each channel from 0 to 1; its alpha is ignored. A color that
    /// is not finite or falls outside 0–1 refuses the call. <see langword="null"/> uses comic black.</param>
    /// <param name="bgColor">sRGB color of the sheet the dots are printed on, each channel from 0 to 1;
    /// its alpha is ignored. A color that is not finite or falls outside 0–1 refuses the call.
    /// <see langword="null"/> uses warm paper white.</param>
    /// <param name="cellSizePx">Screen pitch in document pixels, <see cref="MinCellSizePx"/> through
    /// <see cref="MaxCellSizePx"/>; a smaller cell is a finer screen. A value outside the range refuses
    /// the call.</param>
    /// <param name="dotRadiusRatio">Largest dot radius as a fraction of the cell's half diagonal, clamped
    /// to <see cref="MinDotRadiusRatio"/>–<see cref="MaxDotRadiusRatio"/>; a full dot merges its cell into
    /// solid ink at the dark end of the ramp. A NaN or infinite value falls back to
    /// <see cref="DefaultDotRadiusRatio"/>.</param>
    /// <param name="opacity">Layer opacity, clamped to <see cref="MinOpacity"/>–<see cref="MaxOpacity"/>; a
    /// NaN or infinite value falls back to <see cref="DefaultHalftoneOpacity"/>.</param>
    /// <returns>The new screen layer, or <see langword="null"/> when the range, either color, the cell
    /// size, the canvas or the document pixel budget refuses the call, in which case nothing was
    /// written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? AddComicHalftoneTexture(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        ColorRgba? dotColor = null,
        ColorRgba? bgColor = null,
        int cellSizePx = DefaultCellSizePx,
        double dotRadiusRatio = DefaultDotRadiusRatio,
        double opacity = DefaultHalftoneOpacity)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame) || dotColor is { IsValid: false } || bgColor is { IsValid: false }
            || cellSizePx is < MinCellSizePx or > MaxCellSizePx)
            return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        if (!FitsBudget(doc, width, height)) return null;

        double ratio = Finite(dotRadiusRatio, DefaultDotRadiusRatio, MinDotRadiusRatio, MaxDotRadiusRatio);
        double layerOpacity = Finite(opacity, DefaultHalftoneOpacity, MinOpacity, MaxOpacity);
        var surface = ComicHalftoneSurface(width, height, dotColor ?? DefaultHalftoneInk, bgColor ?? DefaultHalftonePaper,
            cellSizePx, ratio);
        return Publish(doc, surface, "Texture_ComicHalftone", "ProceduralComicHalftoneTexture", startFrame, endFrame, layerOpacity);
    }

    // --- Texture 4: blueprint grid ---

    /// <summary>
    /// A precision blueprint sheet: a major engineering lattice every <paramref name="majorGridPx"/> pixels
    /// with <paramref name="minorSubdivisions"/> faint subdivisions inside each cell, a drawn border frame
    /// and a soft exposure ramp on a Prussian blue cyanotype. The line contrast is carried by the colors,
    /// so the same plate serves as a drafting background, a technical title card or a HUD grid.
    /// </summary>
    /// <param name="doc">Document to edit; the whole sheet lands on one undo step.</param>
    /// <param name="startFrame">First frame the sheet is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least <see cref="MinimumClipFrames"/> frames and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="majorGridPx">Pitch of the heavy lattice in document pixels,
    /// <see cref="MinMajorGridPx"/> through <see cref="MaxMajorGridPx"/>; a value outside the range
    /// refuses the call.</param>
    /// <param name="minorSubdivisions">Faint subdivisions per heavy cell,
    /// <see cref="MinMinorSubdivisions"/> through <see cref="MaxMinorSubdivisions"/>; a value outside the
    /// range refuses the call. A pitch too fine to rasterize drops the minor family instead of aliasing it
    /// into a solid wash.</param>
    /// <param name="bgColor">sRGB sheet color, each channel from 0 to 1; its alpha is ignored. A color that
    /// is not finite or falls outside 0–1 refuses the call. <see langword="null"/> uses cyanotype blue.</param>
    /// <param name="lineColor">sRGB line color, each channel from 0 to 1; its alpha is ignored. A color that
    /// is not finite or falls outside 0–1 refuses the call. <see langword="null"/> uses pale cyan.</param>
    /// <param name="opacity">Layer opacity, clamped to <see cref="MinOpacity"/>–<see cref="MaxOpacity"/>; a
    /// NaN or infinite value falls back to <see cref="DefaultBlueprintOpacity"/>.</param>
    /// <returns>The new sheet layer, or <see langword="null"/> when the range, either color, the pitch, the
    /// subdivision count, the canvas or the document pixel budget refuses the call, in which case nothing
    /// was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? AddBlueprintGridTexture(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        int majorGridPx = DefaultMajorGridPx,
        int minorSubdivisions = DefaultMinorSubdivisions,
        ColorRgba? bgColor = null,
        ColorRgba? lineColor = null,
        double opacity = DefaultBlueprintOpacity)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame) || bgColor is { IsValid: false } || lineColor is { IsValid: false }
            || majorGridPx is < MinMajorGridPx or > MaxMajorGridPx
            || minorSubdivisions is < MinMinorSubdivisions or > MaxMinorSubdivisions)
            return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        if (!FitsBudget(doc, width, height)) return null;

        double layerOpacity = Finite(opacity, DefaultBlueprintOpacity, MinOpacity, MaxOpacity);
        var surface = BlueprintGridSurface(width, height, majorGridPx, minorSubdivisions,
            bgColor ?? DefaultBlueprintBackground, lineColor ?? DefaultBlueprintLine);
        return Publish(doc, surface, "Texture_BlueprintGrid", "ProceduralBlueprintGridTexture", startFrame, endFrame, layerOpacity);
    }

    // --- Publishing: one draft, one clip, one history step ---

    /// <summary>
    /// Imports a finished surface as one clipped raster layer and publishes a single history step. The
    /// timeline is created when the document has none and grown only when the clip needs more room, the
    /// layer is left selected so the caller can retune it at once, and nothing is published when the draft
    /// refuses a setting or the document moved underneath it.
    /// </summary>
    private static ProjectLayerRecord? Publish(
        EditorDocument doc,
        Surface surface,
        string name,
        string operation,
        int startFrame,
        int endFrame,
        double opacity)
    {
        int fps = FramesPerSecond(doc);
        int duration = Duration(doc, endFrame);
        ProjectLayerRecord? created = null;
        bool ok = true;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                ok &= draft.SetAnimationSettings(duration, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

                draft.Snapshot.Manifest.ActiveLayerId = null;
                var layer = draft.ImportImage(surface, name);
                layer.Opacity = opacity;
                ok &= draft.SetAnimationClip(layer.Id, startFrame, endFrame);
                draft.Snapshot.Manifest.ActiveLayerId = layer.Id;
                created = layer;
            }, operation);
            return ok && edit.Commit() ? created : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return null;
        }
    }

    // --- Argument, timeline and budget guards ---

    /// <summary>True when <c>[startFrame, endFrame)</c> is a legal clip of at least two frames.</summary>
    private static bool ValidClip(int startFrame, int endFrame) =>
        startFrame >= 0 && endFrame <= ProjectTimeline.MaxFrames && endFrame >= startFrame + (long)MinimumClipFrames;

    /// <summary>Reads a number, falling back when it is not finite and clamping it into its range.</summary>
    private static double Finite(double value, double fallback, double minimum, double maximum) =>
        double.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;

    /// <summary>Frame rate of the document's timeline, or the project default when it has none.</summary>
    private static int FramesPerSecond(EditorDocument doc) =>
        doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFramesPerSecond;

    /// <summary>Timeline length that holds <paramref name="endFrame"/> without shrinking the current one.</summary>
    private static int Duration(EditorDocument doc, int endFrame) =>
        Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultTimelineFrames, endFrame);

    /// <summary>Pixels the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long Pixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>
    /// True when a canvas-sized surface still fits the per-surface limit and the document pixel budget.
    /// Generating pixels the draft would reject afterwards is the one failure path this library must never
    /// take, so the check runs before a single byte is allocated.
    /// </summary>
    private static bool FitsBudget(EditorDocument doc, int width, int height)
    {
        if (width is < 1 or > Limits.MaxSide || height is < 1 or > Limits.MaxSide) return false;
        long pixels = (long)width * height;
        return pixels <= Limits.MaxSurfacePixels && pixels <= Limits.DocumentPixelBudget - Pixels(doc.Snapshot);
    }

    // --- Deterministic fields ---

    /// <summary>A 64 bit lattice hash: the same coordinates and seed always give the same value in [0, 1).</summary>
    private static double Hash(long x, long y, uint seed)
    {
        unchecked
        {
            ulong mixed = (ulong)x * 0x9E37_79B9_7F4A_7C15UL
                ^ (ulong)y * 0xC2B2_AE3D_27D4_EB4FUL
                ^ seed * 0x1656_67B1_9E37_79F9UL;
            mixed ^= mixed >> 33;
            mixed *= 0xFF51_AFD7_ED55_8CCDUL;
            mixed ^= mixed >> 33;
            mixed *= 0xC4CE_B9FE_1A85_EC53UL;
            mixed ^= mixed >> 33;
            return mixed / 18_446_744_073_709_551_616.0;
        }
    }

    /// <summary>Bilinear value noise over the lattice hash, in [0, 1).</summary>
    private static double ValueNoise(double x, double y, uint seed)
    {
        double floorX = Math.Floor(x), floorY = Math.Floor(y);
        long left = (long)floorX, top = (long)floorY;
        double fractionX = x - floorX, fractionY = y - floorY;
        double easeX = fractionX * fractionX * (3 - 2 * fractionX);
        double easeY = fractionY * fractionY * (3 - 2 * fractionY);
        double topLeft = Hash(left, top, seed), topRight = Hash(left + 1, top, seed);
        double bottomLeft = Hash(left, top + 1, seed), bottomRight = Hash(left + 1, top + 1, seed);
        double upper = Lerp(topLeft, topRight, easeX), lower = Lerp(bottomLeft, bottomRight, easeX);
        return Lerp(upper, lower, easeY);
    }

    /// <summary>One step of a xorshift generator, in [0, 1).</summary>
    private static double Next01(ref uint state)
    {
        unchecked
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return state / 4_294_967_296.0;
        }
    }

    /// <summary>A never-zero generator state for a seed, so every seed produces a different field.</summary>
    private static uint SeedState(int seed) =>
        unchecked(((uint)seed * 2_654_435_761u + 0x9E37_79B9u) | 1u);

    // --- Pixel helpers ---

    /// <summary>Clamps to 0–1, mapping a NaN to 0 so a bad sample cannot poison a whole plate.</summary>
    private static double Clamp01(double value) => double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);

    /// <summary>The classic smoothstep of a value already in 0–1.</summary>
    private static double SmoothStep(double value)
    {
        double t = Clamp01(value);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Linear interpolation between two channel values.</summary>
    private static double Lerp(double from, double to, double amount) => from + (to - from) * amount;

    /// <summary>A blurred highlight profile: 1 at <paramref name="center"/>, fading over <paramref name="width"/>.</summary>
    private static double Bell(double value, double center, double width)
    {
        double offset = (value - center) / Math.Max(.0001, width);
        return Math.Exp(-offset * offset);
    }

    /// <summary>A 0–1 channel as an 8-bit byte, rounded away from zero like the rest of the port.</summary>
    private static byte Channel(double value) =>
        (byte)Math.Clamp((int)Math.Round(Clamp01(value) * 255, MidpointRounding.AwayFromZero), 0, 255);

    /// <summary>
    /// Writes one opaque pixel. Every texture here is a material plate rather than an overlay, so the alpha
    /// byte is always 255 and the requested opacity stays on the layer where the editor can retune it.
    /// </summary>
    private static void WriteOpaque(Surface surface, int index, double red, double green, double blue)
    {
        var pixels = surface.Pixels;
        pixels[index] = Channel(red);
        pixels[index + 1] = Channel(green);
        pixels[index + 2] = Channel(blue);
        pixels[index + 3] = 255;
    }

    // --- Procedural surfaces ---

    /// <summary>
    /// The brushed metal sheet. The striations are value noise stretched along the brush direction — a few
    /// cells across the width and about one cell per row — so the grain is finest vertically and runs
    /// horizontally at every resolution. Two blurred highlights and an edge falloff ride on top as a
    /// per-row tone, plus alternate bright and dark hairline scratches, and a per-pixel sparkle keeps the
    /// grain alive on a 4K plate where the striations themselves become bands.
    /// </summary>
    private static Surface BrushedMetalSurface(int width, int height, ColorRgba baseColor, double streakIntensity, uint seed)
    {
        var surface = new Surface(width, height);
        uint lineSeed = seed ^ 0x51ED_2701u, fineSeed = seed ^ 0x9E37_79B9u;

        // Two to four hairlines the polishing wheel dragged a little harder, alternating bright and dark:
        // they are what stops a perfect noise field from looking like brushed plastic.
        var scratches = new double[height];
        uint scratchState = seed ^ 0x2545_F491u;
        int scratchCount = 2 + (int)Math.Floor(Next01(ref scratchState) * 3);
        for (int scratch = 0; scratch < scratchCount; scratch++)
        {
            int row = Math.Min(height - 1, (int)(Next01(ref scratchState) * height));
            double ink = .045 + .085 * Next01(ref scratchState);
            scratches[row] += (scratch & 1) == 0 ? ink : -ink;
        }

        for (int y = 0; y < height; y++)
        {
            double vertical = height > 1 ? (y + .5) / height : .5;
            // One narrow specular band with a softer bounce under it: that contrast is what reads as
            // polished metal instead of as a lit sheet of cloth.
            double lift = MetalUpperSheenStrength * Bell(vertical, MetalUpperSheenCenter, MetalUpperSheenWidth)
                + MetalLowerSheenStrength * Bell(vertical, MetalLowerSheenCenter, MetalLowerSheenWidth);
            double edge = -MetalEdgeShade * Math.Pow(Math.Abs(vertical - .5) * 2, 2);
            double polish = (ValueNoise(.5, (y + .5) * .42, fineSeed ^ 0x85EB_CA6Bu) - .5) * .09;
            double rowTone = 1 + edge + polish + scratches[y];
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                double horizontal = width > 1 ? (x + .5) / width : .5;
                // Broad bands along the brush and a much finer grain inside them: the two frequencies a
                // belt sander leaves, both of them stretched along the direction of travel.
                double band = ValueNoise(horizontal * 3.4, (y + .5) * .82, lineSeed);
                double fine = ValueNoise(horizontal * 118.0, (y + .5) * 1.15, fineSeed);
                double grain = (band - .5) * .62 + (fine - .5) * .62;
                double sparkle = (Hash(x, y, lineSeed ^ 0x6A09_E667u) - .5) * .035;
                double tone = rowTone * (1 + streakIntensity * grain * MetalStreakGain + sparkle);
                WriteOpaque(surface, row + x * 4,
                    baseColor.Red * tone + lift * MetalSheenLift,
                    baseColor.Green * tone + lift * MetalSheenLift,
                    baseColor.Blue * tone + lift * MetalSheenLift);
            }
        }
        return surface;
    }

    /// <summary>
    /// The aged paper sheet: a slow two dimensional value noise drives the warm foxing patches, a tight one
    /// draws the fiber tooth, and a per-pixel hash finishes the grain at the pixel scale. The border is
    /// darkened where a sheet is handled, the stained patches lose blue before red so they read warm rather
    /// than merely dark, and a bounded scatter of dark specks lands last as dust.
    /// </summary>
    private static Surface VintagePaperSurface(int width, int height, ColorRgba tint, double grainAmount, uint seed)
    {
        var surface = new Surface(width, height);
        uint mottleSeed = seed ^ 0x3C6E_F372u, fiberSeed = seed ^ 0xB529_7A4Du, toothSeed = seed ^ 0x1B87_36EFu;

        for (int y = 0; y < height; y++)
        {
            double vertical = height > 1 ? (y + .5) / height : .5;
            double edgeY = Math.Abs(vertical - .5) * 2;
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                double horizontal = width > 1 ? (x + .5) / width : .5;
                // Two octaves of mottling: broad age spots with a finer crinkle inside them.
                double mottle = ValueNoise(horizontal * 2.7, vertical * 2.3, mottleSeed) * .68
                    + ValueNoise(horizontal * 8.3, vertical * 6.9, mottleSeed ^ 0x6F4A_1D21u) * .32;
                double stains = SmoothStep((mottle - .50) / .22);
                double fiber = ValueNoise(horizontal * 46.0, vertical * 37.0, fiberSeed);
                double tooth = Hash(x, y, toothSeed) - .5;
                double grain = grainAmount * ((fiber - .5) * 1.05 + tooth * .62);
                double edge = Math.Max(edgeY, Math.Abs(horizontal - .5) * 2);
                double vignette = SmoothStep((edge - .58) / .42);
                double tone = 1 - stains * .12 - vignette * .10 + grain;
                WriteOpaque(surface, row + x * 4,
                    tint.Red * (tone + stains * .03),
                    tint.Green * (tone + stains * .005),
                    tint.Blue * (tone - stains * .05));
            }
        }

        // Dust and fiber clumps: sparse dark specks, so the sheet reads as paper rather than as noise.
        uint speckState = seed ^ 0x9E37_79B9u;
        int specks = Math.Clamp(width * height / 9_000, 0, 480);
        for (int speck = 0; speck < specks; speck++)
        {
            int x = Math.Min(width - 1, (int)(Next01(ref speckState) * width));
            int y = Math.Min(height - 1, (int)(Next01(ref speckState) * height));
            double ink = .10 + .18 * Next01(ref speckState);
            int index = y * surface.Stride + x * 4;
            surface.Pixels[index] = (byte)Math.Max(0, surface.Pixels[index] - (int)Math.Round(ink * 255));
            surface.Pixels[index + 1] = (byte)Math.Max(0, surface.Pixels[index + 1] - (int)Math.Round(ink * 235));
            surface.Pixels[index + 2] = (byte)Math.Max(0, surface.Pixels[index + 2] - (int)Math.Round(ink * 200));
        }
        return surface;
    }

    /// <summary>
    /// The comic halftone screen. The tone field is a diagonal ramp plus a soft corner falloff, the dot
    /// radius follows it, and the lattice itself is rotated 45 degrees — the angle that hides its own grid
    /// from the eye — before measuring the distance from the pixel to the nearest dot center. Coverage is
    /// feathered over a pixel, so a dot keeps a clean edge instead of a staircase, and a fixed per-pixel
    /// tooth keeps the printed sheet from looking like a flat fill.
    /// </summary>
    private static Surface ComicHalftoneSurface(
        int width, int height, ColorRgba ink, ColorRgba paper, int cellSizePx, double dotRadiusRatio)
    {
        var surface = new Surface(width, height);
        double cell = Math.Max(2, cellSizePx);
        // The screen sits on 45 degrees: cos and sin of a quarter turn are both the same root.
        double cos = Math.Sqrt(.5), sin = cos;
        double peak = cell * DotCellHalfDiagonal * dotRadiusRatio;
        for (int y = 0; y < height; y++)
        {
            double vertical = height > 1 ? (y + .5) / height : .5;
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                double horizontal = width > 1 ? (x + .5) / width : .5;
                double ramp = SmoothStep(.5 * (horizontal + vertical));
                double deltaX = horizontal - .5, deltaY = vertical - .5;
                double radial = Math.Sqrt(deltaX * deltaX + deltaY * deltaY) * 1.4142135623730951;
                double tone = Clamp01(.10 + .82 * ramp + .34 * SmoothStep(radial));
                double radius = peak * (.10 + .90 * tone);

                double pixelX = x + .5, pixelY = y + .5;
                double across = (pixelX * cos + pixelY * sin) / cell;
                double down = (pixelY * cos - pixelX * sin) / cell;
                double offsetX = across - Math.Floor(across) - .5;
                double offsetY = down - Math.Floor(down) - .5;
                double distance = Math.Sqrt(offsetX * offsetX + offsetY * offsetY) * cell;
                double coverage = Clamp01((radius - distance) / 1.05);

                double tooth = (Hash(x, y, HalftoneToothSeed) - .5) * .012;
                WriteOpaque(surface, row + x * 4,
                    Lerp(paper.Red, ink.Red, coverage) + tooth,
                    Lerp(paper.Green, ink.Green, coverage) + tooth,
                    Lerp(paper.Blue, ink.Blue, coverage) + tooth);
            }
        }
        return surface;
    }

    /// <summary>
    /// The blueprint sheet: a heavy lattice, a faint subdivision lattice and a drawn border frame, all
    /// anti-aliased by their distance to the nearest line center rather than snapped to whole pixels. The
    /// minor family fades out when its pitch drops under three pixels, because a finer raster would alias
    /// into a solid wash instead of reading as a grid. A slow exposure ramp and a per-pixel tooth keep the
    /// sheet from being a flat fill.
    /// </summary>
    private static Surface BlueprintGridSurface(
        int width, int height, int majorGridPx, int minorSubdivisions, ColorRgba background, ColorRgba line)
    {
        var surface = new Surface(width, height);
        double major = Math.Max(2, majorGridPx);
        double minor = major / Math.Max(1, minorSubdivisions);
        double minorWeight = minor >= 3 ? .52 : 0;
        double majorHalf = Math.Clamp(major * .016, .70, 2.2);
        double minorHalf = Math.Max(.28, majorHalf * .50);
        double frameHalf = Math.Max(.55, majorHalf * .95);
        double inset = Math.Min(width, height) * .045;
        bool frame = inset >= 3;
        for (int y = 0; y < height; y++)
        {
            double vertical = height > 1 ? (y + .5) / height : .5;
            double minorRow = minorWeight > 0 ? LatticeInk(y + .5, minor, minorHalf) * minorWeight : 0;
            double majorRow = LatticeInk(y + .5, major, majorHalf);
            double frameRow = frame ? Math.Max(BorderBand(y + .5, inset, frameHalf), BorderBand(height - y - .5, inset, frameHalf)) : 0;
            // Exposure is never perfectly even: the top of a sheet runs a touch lighter than its foot.
            double exposure = 1 + BlueprintExposureRange * (1 - vertical);
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                double minorColumn = minorWeight > 0 ? LatticeInk(x + .5, minor, minorHalf) * minorWeight : 0;
                double majorColumn = LatticeInk(x + .5, major, majorHalf);
                double frameColumn = frame ? Math.Max(BorderBand(x + .5, inset, frameHalf), BorderBand(width - x - .5, inset, frameHalf)) : 0;
                double ink = Math.Max(
                    Math.Max(minorRow, minorColumn),
                    Math.Max(Math.Max(majorRow, majorColumn), Math.Max(frameRow, frameColumn)));
                double tone = exposure + (Hash(x, y, BlueprintToothSeed) - .5) * .02;
                WriteOpaque(surface, row + x * 4,
                    Lerp(background.Red * tone, line.Red, ink),
                    Lerp(background.Green * tone, line.Green, ink),
                    Lerp(background.Blue * tone, line.Blue, ink));
            }
        }
        return surface;
    }

    /// <summary>Anti-aliased ink of one line lattice: 1 on a line center, 0 halfway between two lines.</summary>
    private static double LatticeInk(double position, double spacing, double halfWidth)
    {
        double offset = position % spacing;
        if (offset < 0) offset += spacing;
        double distance = Math.Min(offset, spacing - offset);
        return 1 - SmoothStep((distance - halfWidth * .62) / (halfWidth * .93 + .30));
    }

    /// <summary>Anti-aliased ink of the single line that runs <paramref name="center"/> pixels from an edge.</summary>
    private static double FrameInk(double distance, double center, double halfWidth) =>
        1 - SmoothStep((Math.Abs(distance - center) - halfWidth * .62) / (halfWidth * .93 + .30));

    /// <summary>
    /// Ink of one side of the drafting border: a heavy outer line with a lighter line just inside it, the
    /// double rule a drawing sheet is framed with. Both stay in one pass, so the border costs two distance
    /// tests per row and per column instead of four per pixel.
    /// </summary>
    private static double BorderBand(double distance, double inset, double halfWidth) =>
        Math.Max(FrameInk(distance, inset, halfWidth), FrameInk(distance, inset + BlueprintBorderSpacing, halfWidth));
}
