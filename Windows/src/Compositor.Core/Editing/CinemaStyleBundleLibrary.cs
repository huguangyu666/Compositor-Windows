namespace Compositor.Core;

/// <summary>
/// The five one-click blockbuster suites of the <c>CinemaStyleBundleLibrary</c>. Each name is the
/// value a menu, a saved choice or an automation command refers to; the library's
/// <see cref="CinemaStyleBundleLibrary.TryParse"/> also accepts the display spelling ("Cyberpunk
/// Neon", "retro_vhs_tape") and a short alias ("neon", "vhs"), so a hand-typed request resolves.
/// </summary>
public enum CinemaStyleBundle
{
    /// <summary>Crimson two-ink comic page: ink blacks, blood shadows, bone paper and a dot screen.</summary>
    HomelanderGraphicNovel,

    /// <summary>Neon night: crushed blacks, electric cyan shadows, magenta highlights and a wide glare.</summary>
    CyberpunkNeon,

    /// <summary>Silver nitrate noir: cold monochrome, iron contrast and a hard theatrical vignette.</summary>
    NoirDetective,

    /// <summary>Anime opening: lifted blacks, candy chroma, a soft glow and a very light vignette.</summary>
    AnimeOpeningPop,

    /// <summary>Fourth-generation tape: scanlines, tracking noise, color bleed and a washed grade.</summary>
    RetroVhsTape,
}

/// <summary>
/// The one-click blockbuster suites: each bundle is a whole delivery look — the film LUT stack, 35 mm
/// grain, an optical edge vignette, an optical glare and, when asked for, a 2.39:1 cinematic
/// letterbox — authored bottom to top in a single undoable step so an editor can dress an entire
/// timeline without building the stack by hand.
/// <para>
/// Every ingredient is a native project feature. The grade rides <see cref="AdjustmentKind.Curves"/>,
/// <see cref="AdjustmentKind.ColorBalance"/>, <see cref="AdjustmentKind.HueSaturation"/>,
/// <see cref="AdjustmentKind.BlackWhite"/>, <see cref="AdjustmentKind.Halftone"/> and
/// <see cref="AdjustmentKind.VhsCrt"/> rows; the grain is a <see cref="AdjustmentKind.Grain"/> row
/// with a fixed seed per suite, so the same request always renders the same pattern; the glare is a
/// thresholded <see cref="AdjustmentKind.Bloom"/>, which is the honest meaning of "optical glare" —
/// light spilling out of the highlights, not a frame-wide white wash. The vignette and the bars are
/// ordinary editable rasters, so a suite remains inspectable, reorderable and re-renderable instead
/// of being baked into a flattened copy.
/// </para>
/// <para>
/// The film LUT is authored as native grade rows rather than as a baked 3D table: the same color
/// transform a <c>.cube</c> would carry, except it grades the live composite instead of one copied
/// layer's pixels and stays editable afterwards. That is what makes a suite apply to a whole
/// timeline — layers that arrive later are graded too — and what keeps a dressed document round
/// tripping through a save and reopen.
/// </para>
/// <para>
/// The house rules are deliberate: the rows land above every existing layer (a delivery look covers
/// the whole frame, never only the current selection), every created layer — folder included — is
/// clipped strictly to <c>[startFrame, endFrame)</c> so nothing bleeds onto a neighboring shot, the
/// whole suite publishes exactly one history step, and every numeric parameter that is not finite,
/// every unusable range and every recipe that would break the pixel or layer budget is refused
/// before the document is touched rather than half-applied.
/// </para>
/// </summary>
public static class CinemaStyleBundleLibrary
{
    // A suite applied to a still has no timeline yet; clipping it to a frame window creates one.
    private const int FallbackFramesPerSecond = 30;
    private const int FallbackDurationFrames = 120;

    /// <summary>SMPTE scope, the widest theatrical ratio the suites are authored for.</summary>
    private const double CinemaAspect = 2.39;

    /// <summary>A clip needs at least two frames; one frame is not a shot.</summary>
    private const int MinSpanFrames = 2;

    private const double MinIntensity = 0;
    private const double MaxIntensity = 1;

    // Fixed seeds keep each suite's grain and tape noise identical across renders, documents and saves.
    private const uint HomelanderGrainSeed = 0x0C69_2B11u;
    private const uint CyberpunkGrainSeed = 0x0C69_2B12u;
    private const uint NoirGrainSeed = 0x0C69_2B13u;
    private const uint AnimeGrainSeed = 0x0C69_2B14u;
    private const uint VhsGrainSeed = 0x0C69_2B15u;
    private const uint VhsTapeSeed = 0x0C69_2B21u;

    /// <summary>
    /// One suite's stable identity: the enum value, the snake_case id an automation command or a
    /// saved choice refers to, the display name the suite menu shows, and one sentence about what the
    /// suite does to the picture.
    /// </summary>
    public sealed record CinemaStyleBundleInfo(CinemaStyleBundle Bundle, string Id, string DisplayName, string Description);

    /// <summary>What one native row contributes to a suite: its kind, its row label and its settings.</summary>
    private sealed record StyleStep(AdjustmentKind Kind, string Label, Action<LayerAdjustment> Configure);

    /// <summary>How heavy a suite's optical edge vignette is, and where its falloff starts.</summary>
    private sealed record VignettePlate(double Strength, double InnerRadius);

    private static readonly CinemaStyleBundleInfo[] Bundles =
    [
        new(CinemaStyleBundle.HomelanderGraphicNovel, "homelander_graphic_novel", "Homelander Graphic Novel",
            "A crimson two-ink comic page: ink blacks, blood shadows and bone paper under a dot screen."),
        new(CinemaStyleBundle.CyberpunkNeon, "cyberpunk_neon", "Cyberpunk Neon",
            "A neon night: crushed blacks, electric cyan shadows, magenta highlights and a wide anamorphic glare."),
        new(CinemaStyleBundle.NoirDetective, "noir_detective", "Noir Detective",
            "Silver nitrate noir: cold monochrome, iron contrast and a hard theatrical vignette."),
        new(CinemaStyleBundle.AnimeOpeningPop, "anime_opening_pop", "Anime Opening Pop",
            "An anime opening: lifted blacks, candy chroma and a soft glow over a barely-there vignette."),
        new(CinemaStyleBundle.RetroVhsTape, "retro_vhs_tape", "Retro VHS Tape",
            "A fourth-generation tape: scanlines, tracking noise, color bleed and a washed magenta grade."),
    ];

    /// <summary>Every built-in suite, in the order the suite menu shows it.</summary>
    public static IReadOnlyList<CinemaStyleBundleInfo> All { get; } = Array.AsReadOnly(Bundles);

    // --- The catalog ---

    /// <summary>
    /// The suite with this value. Throws rather than inventing a look for a value that is not one of
    /// the five, because a cast integer that names nothing can only be a caller bug.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bundle"/> is not a defined suite.</exception>
    public static CinemaStyleBundleInfo Info(CinemaStyleBundle bundle) => Bundles.FirstOrDefault(candidate => candidate.Bundle == bundle)
        ?? throw new ArgumentOutOfRangeException(nameof(bundle), bundle, "That is not a cinema style suite.");

    /// <summary>The menu name of a suite, for a command result or a timeline label.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bundle"/> is not a defined suite.</exception>
    public static string DisplayName(CinemaStyleBundle bundle) => Info(bundle).DisplayName;

    /// <summary>
    /// Resolves a suite from its enum name, its snake_case id, its display spelling or a short alias,
    /// ignoring case, spaces, hyphens and underscores — so "Cyberpunk Neon", "cyberpunk_neon" and
    /// "neon" all name the same suite. A blank or unknown request resolves to nothing.
    /// </summary>
    public static bool TryParse(string? text, out CinemaStyleBundle bundle)
    {
        bundle = default;
        string key = Normalize(text);
        if (key.Length == 0) return false;
        foreach (var candidate in Bundles)
        {
            if (key == Normalize(candidate.Id) || key == Normalize(candidate.DisplayName)
                || key == Normalize(candidate.Bundle.ToString()) || Aliases(candidate.Bundle).Contains(key))
            {
                bundle = candidate.Bundle;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The letterbox bar height, in pixels, that makes this canvas exactly 2.39:1: the bar that hides
    /// the top and bottom of a taller frame. Zero when the canvas is already 2.39:1 or wider, which is
    /// the honest answer — a suite must never crop a frame that needs no crop.
    /// </summary>
    public static int LetterboxBarHeight(int canvasWidth, int canvasHeight)
    {
        if (canvasWidth < 1 || canvasHeight < 1) return 0;
        double visible = canvasWidth / CinemaAspect;
        if (visible >= canvasHeight) return 0;
        int bar = (int)Math.Round((canvasHeight - visible) / 2.0, MidpointRounding.AwayFromZero);
        // A bar that leaves less than three pixels of picture is not a ratio, it is a black frame.
        return bar < 1 || canvasHeight - bar * 2 < MinSpanFrames ? 0 : bar;
    }

    // --- Applying a suite ---

    /// <summary>
    /// Dresses <paramref name="startFrame"/>–<paramref name="endFrame"/> with one whole blockbuster
    /// suite in a single undoable step and returns the created suite folder, or <see langword="null"/>
    /// when the request was refused.
    /// <para>
    /// The stack is authored bottom to top as footage is actually finished: the film LUT grade first,
    /// so it grades the picture and not the grain; the optical glare above it, so highlights bloom
    /// before anything paints over them; 35 mm grain above that; the vignette over the grain, because a
    /// lens edge darkens what it covers; and the 2.39:1 bars on top, dead black and never grained — a
    /// grained bar is the clearest sign of a fake letterbox. The folder is pass-through, so every
    /// adjustment row still grades the whole composite below it, and the folder's own opacity dials
    /// the suite afterwards.
    /// </para>
    /// <para>
    /// <paramref name="intensity"/> dials the optical layers — the grade rows, the glare, the grain and
    /// the vignette — by scaling their opacity, so 0 authors the suite entirely dialed out and 1 is the
    /// recipe as written. The letterbox is frame structure rather than a grade and stays fully opaque:
    /// a half-transparent bar reads as a bug, not as a look.
    /// </para>
    /// <para>
    /// Every created layer — the folder and each raster as well as each row — is clipped strictly to
    /// <c>[startFrame, endFrame)</c>, so a frame outside the window renders exactly as it did before
    /// the call. Non-finite values, a range too short or past the timeline's frame ceiling, a canvas
    /// that the two authored rasters would push past the document pixel budget, and a document that
    /// cannot take the new layers are all refused with <see langword="null"/> and no history step.
    /// </para>
    /// </summary>
    /// <param name="doc">The open document; the whole suite publishes one history step.</param>
    /// <param name="bundle">Which of the five suites to apply.</param>
    /// <param name="startFrame">First frame of the suite; negative values clamp to 0.</param>
    /// <param name="endFrame">Exclusive end frame, at least two frames after <paramref name="startFrame"/>.</param>
    /// <param name="addCinemaLetterbox">Adds the 2.39:1 bars when the canvas is taller than the ratio.</param>
    /// <param name="intensity">Opacity of the optical layers, 0–1; clamped, and must be finite.</param>
    /// <returns>The created suite folder, or <see langword="null"/> when the suite was refused.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? ApplyBundle(
        EditorDocument doc,
        CinemaStyleBundle bundle,
        int startFrame,
        int endFrame,
        bool addCinemaLetterbox = true,
        double intensity = 0.85)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!Enum.IsDefined(bundle)) return null;
        if (!double.IsFinite(intensity)) return null;

        int start = Math.Max(0, startFrame);
        if (endFrame > ProjectTimeline.MaxFrames || endFrame - start < MinSpanFrames) return null;

        var manifest = doc.Snapshot.Manifest;
        int width = manifest.Width, height = manifest.Height;
        if (width < 1 || height < 1) return null;

        var info = Info(bundle);
        var steps = Rows(bundle);
        var plate = VignetteFor(bundle);
        int bar = addCinemaLetterbox ? LetterboxBarHeight(width, height) : 0;
        int rasters = bar > 0 ? 2 : 1;

        // The folder plus every row plus the authored rasters; a document that cannot hold them all
        // is refused here rather than left half-dressed by a validator exception.
        if (manifest.Layers.Count + steps.Length + rasters + 1 > Limits.MaxLayers) return null;
        if (!FitsBudget(doc, rasters)) return null;

        double amount = Math.Clamp(intensity, MinIntensity, MaxIntensity);
        var created = new List<Guid>(steps.Length + rasters + 1);
        Guid folderId = Guid.Empty;
        bool ok = true;

        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                var timeline = draft.Snapshot.Manifest.Timeline;
                int fps = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
                int duration = Math.Max(timeline?.DurationFrames ?? FallbackDurationFrames, endFrame);
                if (duration > ProjectTimeline.MaxFrames
                    || !draft.SetAnimationSettings(duration, fps, timeline?.Loop ?? true))
                {
                    ok = false;
                    return;
                }

                // With no active layer every new layer appends at the end of the drawing order, so the
                // suite lands above the whole composite instead of inside whatever is selected.
                draft.Snapshot.Manifest.ActiveLayerId = null;

                foreach (var step in steps)
                {
                    var row = draft.AddAdjustment(step.Kind);
                    row.Name = $"{info.DisplayName} - {step.Label}";
                    row.Opacity = amount;
                    step.Configure(row.Adjustment!);
                    row.Adjustment!.MarkModified();
                    if (!draft.SetAnimationClip(row.Id, start, endFrame)) { ok = false; return; }
                    created.Add(row.Id);
                }

                draft.Snapshot.Manifest.ActiveLayerId = null;
                var vignette = draft.ImportImage(
                    VignetteSurface(width, height, plate.Strength, plate.InnerRadius),
                    $"{info.DisplayName} - Vignette");
                vignette.Opacity = amount;
                if (!draft.SetAnimationClip(vignette.Id, start, endFrame)) { ok = false; return; }
                created.Add(vignette.Id);

                if (bar > 0)
                {
                    draft.Snapshot.Manifest.ActiveLayerId = null;
                    var bars = draft.ImportImage(LetterboxSurface(width, height, bar), $"{info.DisplayName} - 2.39 Letterbox");
                    // The bars are frame structure, not a grade: they stay opaque at any intensity.
                    bars.Opacity = 1;
                    if (!draft.SetAnimationClip(bars.Id, start, endFrame)) { ok = false; return; }
                    created.Add(bars.Id);
                }

                if (draft.GroupLayers(created) is not { } folder)
                {
                    ok = false;
                    return;
                }
                folder.Name = info.DisplayName;
                folder.Opacity = 1;
                // The folder carries the clip too: hiding a pass-through folder hides what is inside it,
                // so the suite is closed twice over and nothing can leak past the window.
                if (!draft.SetAnimationClip(folder.Id, start, endFrame)) { ok = false; return; }
                folderId = folder.Id;
                draft.Snapshot.Manifest.ActiveLayerId = folderId;
            }, "CinemaStyleBundle");

            if (!ok || !edit.Commit()) return null;
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return null;
        }

        return doc.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == folderId);
    }

    // --- The five recipes, bottom row first: each row sees the picture the rows below it left. ---

    private static StyleStep[] Rows(CinemaStyleBundle bundle) => bundle switch
    {
        CinemaStyleBundle.HomelanderGraphicNovel => HomelanderGraphicNovel(),
        CinemaStyleBundle.CyberpunkNeon => CyberpunkNeon(),
        CinemaStyleBundle.NoirDetective => NoirDetective(),
        CinemaStyleBundle.AnimeOpeningPop => AnimeOpeningPop(),
        CinemaStyleBundle.RetroVhsTape => RetroVhsTape(),
        _ => [],
    };

    private static VignettePlate VignetteFor(CinemaStyleBundle bundle) => bundle switch
    {
        CinemaStyleBundle.HomelanderGraphicNovel => new(0.62, 0.46),
        CinemaStyleBundle.CyberpunkNeon => new(0.42, 0.64),
        CinemaStyleBundle.NoirDetective => new(0.72, 0.40),
        CinemaStyleBundle.AnimeOpeningPop => new(0.26, 0.74),
        CinemaStyleBundle.RetroVhsTape => new(0.58, 0.52),
        _ => new(0.5, 0.5),
    };

    private static StyleStep[] HomelanderGraphicNovel() =>
    [
        Monochrome("Crimson Ink Mix", reds: 150, yellows: 90, greens: 30, cyans: 0, blues: -40, magentas: 160),
        Tone("Ink Contrast",
            Points((0, 0), (32, 4), (96, 100), (160, 194), (224, 250), (255, 255)),
            red: Points((0, 6), (128, 136), (255, 255)),
            blue: Points((0, 0), (128, 122), (255, 248))),
        SplitTone("Blood Shadows", shadows: (20, -4, -8), midtones: (10, -2, -4), highlights: (2, 0, -2)),
        InkScreen("Bone Dot Screen", strength: 60, dotSize: 7, angleDeg: 45, contrast: 1.4,
            ink: (0.14, 0.02, 0.03), paper: (0.97, 0.93, 0.87)),
        FilmGrain("35mm Grain", amount: 16, size: 1.7, roughness: 60, seed: HomelanderGrainSeed),
        Glow("Optical Glare", strength: 0.90, radius: 30, threshold: 0.72),
    ];

    private static StyleStep[] CyberpunkNeon() =>
    [
        SplitTone("Neon Split", shadows: (-22, 0, 26), midtones: (6, -6, 16), highlights: (20, -8, 22)),
        Chroma("Neon Punch", saturation: 26, lightness: -3),
        Tone("Crushed Tone",
            Points((0, 0), (28, 4), (128, 120), (210, 244), (255, 255)),
            blue: Points((0, 22), (100, 116), (255, 255))),
        Glow("Optical Glare", strength: 1.70, radius: 48, threshold: 0.48),
        Fringe("Anamorphic Fringe", amount: 12, angle: 0),
        FilmGrain("35mm Grain", amount: 12, size: 1.4, roughness: 52, seed: CyberpunkGrainSeed),
    ];

    private static StyleStep[] NoirDetective() =>
    [
        Monochrome("Silver Mix", reds: 40, yellows: 60, greens: 40, cyans: 60, blues: 20, magentas: 80),
        Tone("Noir Tone",
            Points((0, 0), (40, 10), (128, 130), (200, 232), (255, 255)),
            blue: Points((0, 8), (128, 126), (255, 252))),
        SplitTone("Cold Shadows", shadows: (-12, -2, 10), midtones: (0, 0, 2), highlights: (6, 2, -4)),
        FilmGrain("35mm Grain", amount: 24, size: 1.8, roughness: 64, seed: NoirGrainSeed),
        Glow("Optical Glare", strength: 0.75, radius: 26, threshold: 0.78),
    ];

    private static StyleStep[] AnimeOpeningPop() =>
    [
        Chroma("Pop Chroma", saturation: 30, lightness: 6),
        Tone("Lifted Tone",
            Points((0, 16), (64, 84), (128, 142), (200, 222), (255, 252)),
            red: Points((0, 8), (255, 255)),
            blue: Points((0, 10), (255, 248))),
        SplitTone("Candy Split", shadows: (-6, 4, 10), midtones: (10, -2, 2), highlights: (16, 2, -6)),
        Glow("Optical Glare", strength: 1.30, radius: 40, threshold: 0.45),
        FilmGrain("35mm Grain", amount: 8, size: 1.2, roughness: 38, seed: AnimeGrainSeed),
    ];

    private static StyleStep[] RetroVhsTape() =>
    [
        Tape("Tape Sigh", strength: 62, scanline: 0.50, colorBleed: 8, tracking: 0.34, curvature: 0.14, noise: 0.28),
        Tone("Tape Wash", Points((0, 18), (64, 86), (128, 148), (200, 214), (255, 242))),
        Chroma("Tape Chroma", saturation: -10, lightness: 2),
        SplitTone("Tape Cast", shadows: (8, -2, -4), midtones: (4, 0, 4), highlights: (10, 2, 0)),
        Fringe("Tape Fringe", amount: 18, angle: 0),
        FilmGrain("35mm Grain", amount: 18, size: 2.0, roughness: 66, seed: VhsGrainSeed),
    ];

    // --- Row builders: every call allocates fresh settings, so two suites never share state. ---

    /// <summary>A Curves row: a luminance curve plus optional per-channel curves, in 0–255 document values.</summary>
    private static StyleStep Tone(string label, IReadOnlyList<CurvePoint> master,
        IReadOnlyList<CurvePoint>? red = null, IReadOnlyList<CurvePoint>? green = null, IReadOnlyList<CurvePoint>? blue = null) =>
        new(AdjustmentKind.Curves, label, adjustment => adjustment.Curves = new CurvesSettings
        {
            Channels = new List<List<CurvePoint>>
            {
                new(master),
                new(red ?? Points((0, 0), (255, 255))),
                new(green ?? Points((0, 0), (255, 255))),
                new(blue ?? Points((0, 0), (255, 255))),
            },
        });

    /// <summary>A Color Balance row: the shadow, midtone and highlight push of the suite's split tone.</summary>
    private static StyleStep SplitTone(string label,
        (double R, double G, double B) shadows, (double R, double G, double B) midtones, (double R, double G, double B) highlights) =>
        new(AdjustmentKind.ColorBalance, label, adjustment => adjustment.ColorBalanceSettings = new ColorBalanceSettings
        {
            ShadowCyanRed = shadows.R,
            ShadowMagentaGreen = shadows.G,
            ShadowYellowBlue = shadows.B,
            MidCyanRed = midtones.R,
            MidMagentaGreen = midtones.G,
            MidYellowBlue = midtones.B,
            HighlightCyanRed = highlights.R,
            HighlightMagentaGreen = highlights.G,
            HighlightYellowBlue = highlights.B,
        });

    /// <summary>A Hue/Saturation row: master hue, saturation and lightness, written to both the sliders and the resolved settings.</summary>
    private static StyleStep Chroma(string label, double saturation, double lightness, double hue = 0) =>
        new(AdjustmentKind.HueSaturation, label, adjustment =>
        {
            adjustment.Hue = hue;
            adjustment.Saturation = saturation;
            adjustment.Lightness = lightness;
            adjustment.HsvSettings = HueSaturationSettings.FromScalars(hue, saturation, lightness, colorize: false);
        });

    /// <summary>A Black &amp; White row; a tint above zero switches on the duotone colorize path.</summary>
    private static StyleStep Monochrome(string label,
        double reds, double yellows, double greens, double cyans, double blues, double magentas,
        double tintHue = 0, double tintSaturation = 0) =>
        new(AdjustmentKind.BlackWhite, label, adjustment => adjustment.BlackWhiteSettings = new BlackWhiteSettings
        {
            Reds = reds,
            Yellows = yellows,
            Greens = greens,
            Cyans = cyans,
            Blues = blues,
            Magentas = magentas,
            Tint = tintSaturation > 0,
            TintHue = tintHue,
            TintSaturation = tintSaturation,
        });

    /// <summary>A Grain row with a fixed seed, so the pattern is stable across renders and saves.</summary>
    private static StyleStep FilmGrain(string label, double amount, double size, double roughness, uint seed) =>
        new(AdjustmentKind.Grain, label, adjustment => adjustment.GrainSettings = new GrainSettings
        {
            Amount = amount,
            Size = size,
            Roughness = roughness,
            Seed = seed,
        });

    /// <summary>A Bloom row: light spilling out of the highlights above the threshold — the optical glare.</summary>
    private static StyleStep Glow(string label, double strength, double radius, double threshold) =>
        new(AdjustmentKind.Bloom, label, adjustment => adjustment.BloomSettings = new BloomSettings
        {
            Strength = strength,
            Radius = radius,
            Threshold = threshold,
        });

    /// <summary>A Chromatic Aberration row: the lateral color fringing of a fast anamorphic or a tape head.</summary>
    private static StyleStep Fringe(string label, double amount, double angle) =>
        new(AdjustmentKind.ChromaticAberration, label, adjustment => adjustment.ChromaticAberrationSettings = new ChromaticAberrationSettings
        {
            Amount = amount,
            Angle = angle,
        });

    /// <summary>A Halftone row: the comic dot screen, inked in the suite's own two colors.</summary>
    private static StyleStep InkScreen(string label, double strength, double dotSize, double angleDeg, double contrast,
        (double R, double G, double B) ink, (double R, double G, double B) paper) =>
        new(AdjustmentKind.Halftone, label, adjustment => adjustment.HalftoneSettings = new HalftoneSettings
        {
            Strength = strength,
            Mode = 0,
            DotSize = dotSize,
            AngleDeg = angleDeg,
            Contrast = contrast,
            InkColor = new AdjustmentColor(ink.R, ink.G, ink.B),
            PaperColor = new AdjustmentColor(paper.R, paper.G, paper.B),
        });

    /// <summary>A VHS/CRT row: scanlines, color bleed, tracking noise and the curved tube.</summary>
    private static StyleStep Tape(string label, double strength, double scanline, double colorBleed,
        double tracking, double curvature, double noise) =>
        new(AdjustmentKind.VhsCrt, label, adjustment => adjustment.VhsCrtSettings = new VhsCrtSettings
        {
            Strength = strength,
            ScanlineStrength = scanline,
            ColorBleed = colorBleed,
            TrackingNoise = tracking,
            Curvature = curvature,
            NoiseStrength = noise,
            Seed = VhsTapeSeed,
        });

    private static CurvePoint[] Points(params (double X, double Y)[] points)
    {
        var curve = new CurvePoint[points.Length];
        for (int i = 0; i < points.Length; i++) curve[i] = new CurvePoint(points[i].X, points[i].Y);
        return curve;
    }

    // --- Authored rasters ---

    /// <summary>
    /// The optical edge vignette: a fully transparent center falling to the suite's weight in the
    /// corners, measured on an ellipse normalized to its corners so the falloff reads the same on a
    /// scope frame and on a square one. Premultiplied black, so a normal blend at any alpha can only
    /// darken the picture.
    /// </summary>
    private static Surface VignetteSurface(int width, int height, double strength, double innerRadius)
    {
        var image = new Surface(width, height);
        double centerX = (width - 1) / 2.0, centerY = (height - 1) / 2.0;
        double radiusX = Math.Max(1, width / 2.0), radiusY = Math.Max(1, height / 2.0);
        double inner = Math.Clamp(innerRadius, 0.05, 0.95);
        double peak = Math.Clamp(strength, 0, 1);

        for (int y = 0; y < height; y++)
        {
            double dy = (y - centerY) / radiusY;
            int row = y * image.Stride;
            for (int x = 0; x < width; x++)
            {
                double dx = (x - centerX) / radiusX;
                // Normalized elliptical radius: 0 at the center, 1 in every corner.
                double radius = Math.Sqrt((dx * dx + dy * dy) / 2.0);
                double t = Math.Clamp((radius - inner) / (1 - inner), 0, 1);
                double alpha = peak * t * t * (3 - 2 * t);
                int pixel = row + x * 4;
                image.Pixels[pixel] = 0;
                image.Pixels[pixel + 1] = 0;
                image.Pixels[pixel + 2] = 0;
                image.Pixels[pixel + 3] = ToByte(alpha);
            }
        }
        return image;
    }

    /// <summary>Two fully opaque black bands around a fully transparent 2.39:1 active area.</summary>
    private static Surface LetterboxSurface(int width, int height, int bar)
    {
        var image = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            if (y >= bar && y < height - bar) continue;
            int row = y * image.Stride;
            for (int x = 0; x < width; x++)
            {
                int pixel = row + x * 4;
                image.Pixels[pixel] = 0;
                image.Pixels[pixel + 1] = 0;
                image.Pixels[pixel + 2] = 0;
                image.Pixels[pixel + 3] = 255;
            }
        }
        return image;
    }

    // --- Shared plumbing ---

    /// <summary>The aliases a hand-typed suite request may use, already normalized.</summary>
    private static string[] Aliases(CinemaStyleBundle bundle) => bundle switch
    {
        CinemaStyleBundle.HomelanderGraphicNovel => ["homelander", "comic", "graphicnovel", "comicbook"],
        CinemaStyleBundle.CyberpunkNeon => ["cyberpunk", "neon", "neonnight"],
        CinemaStyleBundle.NoirDetective => ["noir", "detective", "blackandwhite"],
        CinemaStyleBundle.AnimeOpeningPop => ["anime", "pop", "animeopening"],
        CinemaStyleBundle.RetroVhsTape => ["vhs", "retro", "tape", "retrovhs", "vhstape"],
        _ => [],
    };

    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (char character in text)
        {
            if (char.IsAsciiLetterOrDigit(character)) builder.Append(char.ToLowerInvariant(character));
        }
        return builder.ToString();
    }

    /// <summary>Whether the suite's authored rasters still fit the document's pixel budget.</summary>
    private static bool FitsBudget(EditorDocument doc, int surfaces)
    {
        long pixels = doc.Snapshot.Images.Values.Sum(surface => surface.PixelCount)
            + doc.Snapshot.Masks.Values.Sum(mask => (long)mask.Width * mask.Height);
        long added = (long)surfaces * doc.Snapshot.Manifest.Width * doc.Snapshot.Manifest.Height;
        return pixels + added <= Limits.DocumentPixelBudget;
    }

    private static byte ToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);

    private static bool IsRefusal(Exception exception) =>
        exception is InvalidOperationException or ArgumentException or ProjectFormatException;
}
