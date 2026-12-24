namespace Compositor.Core;

/// <summary>
/// The eight built-in studio color grades. Every look is a short stack of native adjustment
/// layers — Curves for the tone and per-channel separation, Color Balance for the split tone,
/// Hue/Saturation for the chroma, and Black &amp; White, Gradient Map, Bloom or Grain where the
/// look needs them — grouped into one named folder so the grade undoes in a single step and
/// every ingredient stays editable afterwards. Nothing here is baked into pixels and nothing
/// is invented outside the project format, so a graded document still round-trips through a
/// save, a reopen and the macOS app.
/// </summary>
public static class ColorGradePresetLibrary
{
    /// <summary>
    /// One studio look: the stable id a menu, a saved choice or an automation command refers
    /// to, the name the grade menu shows, the category it is grouped under, and one sentence
    /// about what the look does to the picture.
    /// </summary>
    public sealed record ColorGradePresetInfo(string Id, string DisplayName, string Category, string Description);

    // A look applied to a still has no timeline yet; clipping it to a frame window creates one.
    private const int FallbackFramesPerSecond = 30;
    private const int FallbackDurationFrames = 120;

    // Fixed seeds keep each look's grain pattern identical across renders, documents and saves.
    private const uint FilmGrainSeed = 0x0C69_2B01u;
    private const uint WarGrainSeed = 0x0C69_2B02u;
    private const uint NeonGrainSeed = 0x0C69_2B03u;
    private const uint NightGrainSeed = 0x0C69_2B04u;

    private static readonly CurvePoint[] LinearCurve = [new(0, 0), new(255, 255)];

    /// <summary>What one native adjustment contributes to a look: its kind, its row label and its settings.</summary>
    private sealed record GradeStep(AdjustmentKind Kind, string Label, Action<LayerAdjustment> Configure, double Opacity = 1);

    private static readonly ColorGradePresetInfo[] Presets =
    [
        new("sin_city_crimson", "Sin City Crimson", "Noir",
            "Hard ink blacks and a crimson duotone bite, straight out of a graphic-novel panel."),
        new("teal_orange_blockbuster", "Teal & Orange Blockbuster", "Blockbuster",
            "Cyan shadows, warm skin and a deep trailer contrast, the summer blockbuster split."),
        new("bleach_bypass_war", "Bleach Bypass War", "War",
            "Silver-retained bleach bypass: chalk whites, iron shadows and almost no chroma."),
        new("neon_noir_night", "Neon Noir Night", "Neon",
            "Crushed blacks, electric cyan shadows and magenta highlights under a soft neon bloom."),
        new("golden_hour_film", "Golden Hour Film", "Film",
            "Amber late-sun highlights, milk-lifted blacks and fine film grain."),
        new("matrix_phosphor_green", "Matrix Phosphor", "Sci-Fi",
            "Terminal-green monochrome with silver highlights and black-green shadows."),
        new("wes_pastel_symmetry", "Pastel Symmetry", "Pastel",
            "Milky pastels, mint shadows and blush highlights with gently flattened contrast."),
        new("moonlight_blue", "Moonlight Blue", "Night",
            "Silver-blue shadows, lavender highlights and desaturated skin for the blue hour."),
    ];

    /// <summary>Every built-in look, in the order the grade menu shows it.</summary>
    public static IReadOnlyList<ColorGradePresetInfo> All { get; } = Array.AsReadOnly(Presets);

    /// <summary>Every category once, in menu order, so a grade browser can build its filter row.</summary>
    public static IReadOnlyList<string> Categories { get; } = Array.AsReadOnly(
        Presets.Select(preset => preset.Category).Distinct(StringComparer.Ordinal).ToArray());

    /// <summary>
    /// The look with this id, or null when there is none. The lookup ignores case and
    /// surrounding whitespace, so a stored or typed id still resolves.
    /// </summary>
    public static ColorGradePresetInfo? Find(string? id) => string.IsNullOrWhiteSpace(id)
        ? null
        : Presets.FirstOrDefault(preset => string.Equals(preset.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Applies the look to the whole composite in one undoable step and returns the created
    /// grade folder, or null when <paramref name="presetId"/> names no look or the edit could
    /// not be committed. The stack always lands above every existing layer — a viewing grade
    /// has to cover the full frame, not only the layers under the current selection — and it
    /// becomes the active layer so the grade rows are the first thing the panel shows.
    /// <para>
    /// <paramref name="strength"/> is the stack's opacity, 0–1, clamped. A half-strength grade
    /// is the same recipe at half opacity, which is exactly what pulling the folder opacity
    /// down afterwards does. <paramref name="startFrame"/> and <paramref name="endFrame"/>
    /// optionally clip every row to a frame window: when a window is given, the timeline is
    /// created or extended to hold it, so the look can ride one shot instead of the whole
    /// project.
    /// </para>
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="strength"/> is not a finite number.</exception>
    public static ProjectLayerRecord? Apply(EditorDocument document, string presetId,
        int startFrame = 0, int? endFrame = null, double strength = 1.0)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (Find(presetId) is not { } preset) return null;
        if (!double.IsFinite(strength))
            throw new ArgumentOutOfRangeException(nameof(strength), strength, "The grade strength must be a finite number.");

        double amount = Math.Clamp(strength, 0, 1);
        int firstFrame = Math.Max(0, startFrame);
        int? lastFrame = endFrame is { } requested ? Math.Max(firstFrame + 1, requested) : null;
        var steps = RecipeFor(preset.Id);
        var created = new List<ProjectLayerRecord>(steps.Length);
        Guid? folderId = null;
        Guid lastId = Guid.Empty;

        var edit = document.PrepareAutomation(draft =>
        {
            // Appending at the end of the drawing order puts the stack above everything: with no
            // active layer AddAdjustment inserts at the top instead of above the current row.
            draft.Snapshot.Manifest.ActiveLayerId = null;

            if (lastFrame is { } outFrame)
            {
                var timeline = draft.Snapshot.Manifest.Timeline;
                int fps = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
                int duration = Math.Max(timeline?.DurationFrames ?? FallbackDurationFrames, outFrame + 1);
                draft.SetAnimationSettings(duration, fps, timeline?.Loop ?? true);
            }

            foreach (var step in steps)
            {
                var layer = draft.AddAdjustment(step.Kind);
                layer.Name = $"{preset.DisplayName} - {step.Label}";
                layer.Opacity = Math.Clamp(step.Opacity * amount, 0, 1);
                step.Configure(layer.Adjustment!);
                layer.Adjustment!.MarkModified();
                if (lastFrame is { } clipOut) draft.SetAnimationClip(layer.Id, firstFrame, clipOut);
                created.Add(layer);
                lastId = layer.Id;
            }

            if (created.Count > 1 && draft.GroupLayers(created.Select(layer => layer.Id)) is { } folder)
            {
                folder.Name = preset.DisplayName;
                folderId = folder.Id;
            }
        }, "ColorGrade");

        if (!edit.Commit() || created.Count == 0) return null;
        Guid resultId = folderId ?? lastId;
        return document.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == resultId);
    }

    /// <summary>The same grade as <see cref="Apply"/>, reported as success — for menu commands that only need the outcome.</summary>
    public static bool ApplyGrade(EditorDocument document, string presetId,
        int startFrame = 0, int? endFrame = null, double strength = 1.0) =>
        Apply(document, presetId, startFrame, endFrame, strength) is not null;

    // --- The eight recipes, bottom row first: each step sees the picture the rows below left. ---

    private static GradeStep[] RecipeFor(string id) => id switch
    {
        "sin_city_crimson" => SinCityCrimson(),
        "teal_orange_blockbuster" => TealOrangeBlockbuster(),
        "bleach_bypass_war" => BleachBypassWar(),
        "neon_noir_night" => NeonNoirNight(),
        "golden_hour_film" => GoldenHourFilm(),
        "matrix_phosphor_green" => MatrixPhosphorGreen(),
        "wes_pastel_symmetry" => PastelSymmetry(),
        "moonlight_blue" => MoonlightBlue(),
        _ => [],
    };

    private static GradeStep[] SinCityCrimson() =>
    [
        Monochrome("Ink Mix", reds: 140, yellows: 85, greens: 25, cyans: 0, blues: -30, magentas: 150,
            tintHue: 351, tintSaturation: 26),
        Tone("Ink Tone", Points((0, 0), (38, 12), (128, 128), (214, 244), (255, 255)),
            red: Points((0, 2), (128, 130), (255, 255)),
            blue: Points((0, 0), (128, 122), (255, 248))),
        SplitTone("Crimson Shadows", shadows: (16, -4, -8), midtones: (8, -2, -4), highlights: (2, 0, -2)),
        FilmGrain("Grain", amount: 8, size: 1.2, roughness: 45, seed: FilmGrainSeed),
    ];

    private static GradeStep[] TealOrangeBlockbuster() =>
    [
        SplitTone("Split Tone", shadows: (-24, 2, 22), midtones: (6, 0, -2), highlights: (22, 4, -18)),
        Chroma("Color Boost", saturation: 14, lightness: -2),
        Tone("Cinema Tone", Points((0, 0), (56, 40), (128, 128), (200, 218), (255, 255)),
            blue: Points((0, 12), (96, 116), (255, 252))),
    ];

    private static GradeStep[] BleachBypassWar() =>
    [
        Chroma("Bleach", saturation: -62, lightness: 3),
        Tone("Silver Tone", Points((0, 2), (40, 20), (128, 132), (204, 238), (255, 255)),
            red: Points((0, 0), (128, 132), (255, 250)),
            blue: Points((0, 10), (128, 124), (255, 246))),
        SplitTone("Iron Shadows", shadows: (-10, -2, 8), midtones: (0, 0, 0), highlights: (8, 2, -6)),
        FilmGrain("Grain", amount: 24, size: 1.6, roughness: 62, seed: WarGrainSeed),
    ];

    private static GradeStep[] NeonNoirNight() =>
    [
        SplitTone("Neon Split", shadows: (-16, 0, 22), midtones: (4, -6, 14), highlights: (18, -8, 20)),
        Chroma("Neon Punch", saturation: 22, lightness: -4),
        Tone("Crushed Tone", Points((0, 0), (36, 10), (128, 122), (206, 242), (255, 255)),
            red: Points((0, 6), (128, 126), (255, 255)),
            blue: Points((0, 24), (100, 116), (255, 255))),
        Glow("Bloom", strength: 1.2, radius: 36, threshold: 0.55),
    ];

    private static GradeStep[] GoldenHourFilm() =>
    [
        SplitTone("Sun Split", shadows: (6, 0, 2), midtones: (12, 4, -6), highlights: (26, 10, -14)),
        Chroma("Warmth", saturation: 8, lightness: 2),
        Tone("Film Tone", Points((0, 12), (64, 76), (128, 136), (208, 228), (255, 250)),
            red: Points((0, 6), (128, 132), (255, 255)),
            blue: Points((0, 4), (128, 122), (255, 242))),
        FilmGrain("Grain", amount: 16, size: 1.8, roughness: 55, seed: FilmGrainSeed),
    ];

    private static GradeStep[] MatrixPhosphorGreen() =>
    [
        Monochrome("Silver Green", reds: 20, yellows: 45, greens: 120, cyans: 90, blues: 5, magentas: 25),
        Duotone("Phosphor", shadows: (0.01, 0.07, 0.03), highlights: (0.72, 1.0, 0.60)),
        Tone("Terminal Tone", Points((0, 0), (44, 18), (128, 126), (208, 240), (255, 255))),
        FilmGrain("Grain", amount: 10, size: 1.1, roughness: 40, seed: NeonGrainSeed),
    ];

    private static GradeStep[] PastelSymmetry() =>
    [
        Tone("Pastel Tone", Points((0, 26), (64, 82), (128, 144), (200, 210), (255, 244)),
            red: Points((0, 10), (255, 252)),
            blue: Points((0, 8), (255, 248))),
        SplitTone("Mint and Blush", shadows: (-6, 8, 4), midtones: (10, 2, 4), highlights: (18, 2, 10)),
        Chroma("Pastel Lift", saturation: 6, lightness: 4),
    ];

    private static GradeStep[] MoonlightBlue() =>
    [
        SplitTone("Blue Hour", shadows: (-14, -2, 26), midtones: (-6, 0, 16), highlights: (-2, 2, 12)),
        Chroma("Night Desaturation", saturation: -34, lightness: 1),
        Tone("Moon Tone", Points((0, 0), (48, 26), (128, 132), (204, 222), (255, 252)),
            blue: Points((0, 20), (128, 134), (255, 255))),
        FilmGrain("Grain", amount: 8, size: 1.3, roughness: 42, seed: NightGrainSeed),
    ];

    // --- Step builders: every call allocates fresh settings, so two applications never share state. ---

    /// <summary>A Curves row: a luminance curve plus optional per-channel curves, in 0–255 document values.</summary>
    private static GradeStep Tone(string label, IReadOnlyList<CurvePoint> master,
        IReadOnlyList<CurvePoint>? red = null, IReadOnlyList<CurvePoint>? green = null, IReadOnlyList<CurvePoint>? blue = null) =>
        new(AdjustmentKind.Curves, label, adjustment => adjustment.Curves = new CurvesSettings
        {
            Channels = new List<List<CurvePoint>>
            {
                new(master),
                new(red ?? LinearCurve),
                new(green ?? LinearCurve),
                new(blue ?? LinearCurve),
            },
        });

    /// <summary>A Color Balance row: the shadow, midtone and highlight push of the split tone.</summary>
    private static GradeStep SplitTone(string label,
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

    /// <summary>A Hue/Saturation row: master saturation and lightness, written to both the sliders and the resolved settings.</summary>
    private static GradeStep Chroma(string label, double saturation, double lightness = 0, double hue = 0) =>
        new(AdjustmentKind.HueSaturation, label, adjustment =>
        {
            adjustment.Hue = hue;
            adjustment.Saturation = saturation;
            adjustment.Lightness = lightness;
            adjustment.HsvSettings = HueSaturationSettings.FromScalars(hue, saturation, lightness, colorize: false);
        });

    /// <summary>A Black &amp; White row; a tint above zero switches on the duotone colorize path.</summary>
    private static GradeStep Monochrome(string label,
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

    /// <summary>A Gradient Map row: each pixel's brightness lands between two authored colors.</summary>
    private static GradeStep Duotone(string label, (double R, double G, double B) shadows, (double R, double G, double B) highlights) =>
        new(AdjustmentKind.GradientMap, label, adjustment => adjustment.GradientMapSettings = new GradientMapSettings
        {
            Shadows = new AdjustmentColor(shadows.R, shadows.G, shadows.B),
            Highlights = new AdjustmentColor(highlights.R, highlights.G, highlights.B),
        });

    /// <summary>A Grain row with a fixed seed, so the pattern is stable across renders and saves.</summary>
    private static GradeStep FilmGrain(string label, double amount, double size, double roughness, uint seed) =>
        new(AdjustmentKind.Grain, label, adjustment => adjustment.GrainSettings = new GrainSettings
        {
            Amount = amount,
            Size = size,
            Roughness = roughness,
            Seed = seed,
        });

    /// <summary>A Bloom row for the highlights of a neon look.</summary>
    private static GradeStep Glow(string label, double strength, double radius, double threshold) =>
        new(AdjustmentKind.Bloom, label, adjustment => adjustment.BloomSettings = new BloomSettings
        {
            Strength = strength,
            Radius = radius,
            Threshold = threshold,
        });

    private static CurvePoint[] Points(params (double X, double Y)[] points)
    {
        var curve = new CurvePoint[points.Length];
        for (int i = 0; i < points.Length; i++) curve[i] = new CurvePoint(points[i].X, points[i].Y);
        return curve;
    }
}
