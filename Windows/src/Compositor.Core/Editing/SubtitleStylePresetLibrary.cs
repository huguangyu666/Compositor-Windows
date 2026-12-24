namespace Compositor.Core;

/// <summary>Straight sRGB ink, every channel from 0 to 1.</summary>
public readonly record struct SubtitleStyleInk(double Red, double Green, double Blue);

/// <summary>
/// The line a preset draws around its letters, sized as a fraction of the type size so one
/// skin reads the same on a 720p rough cut and a 4K master.
/// </summary>
public sealed record SubtitleStyleStroke(double SizeFractionOfFontSize, SubtitleStyleInk Ink, double Opacity, bool Inside);

/// <summary>The shadow a preset drops behind its letters, in the layer effect's own terms.</summary>
public sealed record SubtitleStyleShadow(double Angle, double DistanceFractionOfFontSize, double BlurFractionOfFontSize,
    SubtitleStyleInk Ink, double Opacity);

/// <summary>The bloom a preset wraps around its letters, sized as a fraction of the type size.</summary>
public sealed record SubtitleStyleGlow(double SizeFractionOfFontSize, SubtitleStyleInk Ink, double Opacity);

/// <summary>
/// How one preset typesets: the face, the type size as a fraction of the canvas height, the
/// tracking, the fill color, and the stroke, shadow and glow it asks the layer's effects for.
/// Every value here maps to a property the project format really saves, so a restyled document
/// round-trips through a save, a reopen and the macOS app.
/// </summary>
public sealed record SubtitleStyleSkin(string FontName, double SizeFraction, double Tracking,
    SubtitleStyleInk Fill, SubtitleStyleStroke? Stroke, SubtitleStyleShadow? Shadow, SubtitleStyleGlow? Glow);

/// <summary>
/// One subtitle skin: the stable id a menu, an MCP call or a saved choice names, the metadata a
/// picker shows, and the <see cref="SubtitleStyleSkin"/> it writes onto every text layer.
/// </summary>
public sealed record SubtitleStylePreset(string Id, string DisplayName, string Category, string Description,
    SubtitleStyleSkin Skin);

/// <summary>
/// Five professional film and short-video subtitle skins that restyle every text layer of a
/// document in one undoable step. A preset only writes what the format truly supports — the
/// text style's face, size, tracking and fill color, plus the layer effects' stroke, shadow and
/// outer glow — so nothing here is baked into pixels and every restyled line stays editable
/// afterwards.
/// <para>
/// The copy, the alignment, the fixed box and the per-letter color and face runs belong to the
/// artist's layout rather than to a skin: content is never rewritten (the run offsets address it),
/// and alignment and box size stay exactly as they were. Applying a preset therefore never
/// reflows a line into a different paragraph, and re-applying the same preset is a no-op.
/// </para>
/// <para>
/// One call is one history step: the layers are restyled on the
/// <see cref="EditorDocument.PrepareAutomation"/> fork, the manifest is validated, and only then
/// does the document publish the single step Undo takes back.
/// </para>
/// </summary>
public static class SubtitleStylePresetLibrary
{
    /// <summary>The history label one restyle publishes under.</summary>
    public const string OperationName = "SubtitleStyle";

    /// <summary>The smallest type size a preset writes, in document pixels.</summary>
    public const double MinFontSize = 12;

    /// <summary>The largest type size a preset writes, in document pixels.</summary>
    public const double MaxFontSize = 260;

    // The format's own ceilings for the effect settings a skin writes.
    private const double MaxStrokeSize = 500;
    private const double MaxShadowDistance = 5000;
    private const double MaxShadowBlur = 500;
    private const double MaxGlowSize = 500;

    private static readonly SubtitleStylePreset[] Presets =
    [
        new("netflix-crisp", "Netflix Crisp", "Streaming",
            "Quiet platform white: a light grotesque, no outline and the faintest drop shadow, so the picture stays the subject.",
            new SubtitleStyleSkin("Segoe UI", 0.052, 0.6, new SubtitleStyleInk(1, 1, 1),
                Stroke: null,
                Shadow: new SubtitleStyleShadow(90, 0.06, 0.12, new SubtitleStyleInk(0, 0, 0), 0.55),
                Glow: null)),
        new("anime-gold", "Anime Gold", "Anime",
            "Broadcast Japanese animation: golden yellow with a heavy black contour and a hard offset, readable over any cel.",
            new SubtitleStyleSkin("Arial Black", 0.060, 1.2, new SubtitleStyleInk(1, 0.82, 0.13),
                Stroke: new SubtitleStyleStroke(0.10, new SubtitleStyleInk(0.05, 0.05, 0.06), 1, Inside: false),
                Shadow: new SubtitleStyleShadow(90, 0.04, 0.02, new SubtitleStyleInk(0, 0, 0), 0.75),
                Glow: null)),
        new("tiktok-pop", "TikTok Pop", "Social",
            "Feed-native punch: condensed white capitals over a thick ink band, lifted by the platform's hot highlight halo.",
            new SubtitleStyleSkin("Impact", 0.070, 0.5, new SubtitleStyleInk(0.99, 0.99, 0.99),
                Stroke: new SubtitleStyleStroke(0.14, new SubtitleStyleInk(0.02, 0.02, 0.03), 1, Inside: false),
                Shadow: null,
                Glow: new SubtitleStyleGlow(0.55, new SubtitleStyleInk(0.95, 0.98, 0.25), 0.55))),
        new("documentary-serif", "Documentary Serif", "Documentary",
            "Written-word gravity: an ivory serif with a soft traditional drop, sitting quietly over archival footage.",
            new SubtitleStyleSkin("Georgia", 0.043, 0.4, new SubtitleStyleInk(0.95, 0.93, 0.89),
                Stroke: new SubtitleStyleStroke(0.03, new SubtitleStyleInk(0.03, 0.03, 0.03), 0.55, Inside: false),
                Shadow: new SubtitleStyleShadow(90, 0.05, 0.18, new SubtitleStyleInk(0, 0, 0), 0.65),
                Glow: null)),
        new("cyberpunk-neon", "Cyberpunk Neon", "Cyberpunk",
            "Night-city signage: electric cyan letters inside a magenta rim, wide tracked and bloomed into a neon halo.",
            new SubtitleStyleSkin("Segoe UI Semibold", 0.056, 2.4, new SubtitleStyleInk(0.33, 0.95, 1.0),
                Stroke: new SubtitleStyleStroke(0.04, new SubtitleStyleInk(1, 0.18, 0.72), 0.85, Inside: false),
                Shadow: new SubtitleStyleShadow(90, 0.05, 0.20, new SubtitleStyleInk(0, 0, 0), 0.60),
                Glow: new SubtitleStyleGlow(0.85, new SubtitleStyleInk(0.30, 0.92, 1.0), 0.85))),
    ];

    private static readonly IReadOnlyList<SubtitleStylePreset> Available = Array.AsReadOnly(Presets);

    /// <summary>Every built-in skin, in the order a picker lists it.</summary>
    public static IReadOnlyList<SubtitleStylePreset> GetAvailablePresets() => Available;

    /// <summary>
    /// The preset with this id, or null when there is none. The lookup ignores case and
    /// surrounding whitespace and treats underscores and spaces as the hyphens the ids use, so
    /// <c>Netflix_Crisp</c>, <c>netflix crisp</c> and <c>netflix-crisp</c> all resolve.
    /// </summary>
    public static SubtitleStylePreset? Find(string? presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId)) return null;
        string wanted = Canonical(presetId);
        foreach (var preset in Presets)
            if (string.Equals(preset.Id, wanted, StringComparison.Ordinal))
                return preset;
        return null;
    }

    /// <summary>
    /// Restyles text layers in one undoable step and reports how many it changed.
    /// <paramref name="targetLayerIds"/> null or empty means every text layer in the document;
    /// a list names the subset, and ids that are not text layers in the document are ignored.
    /// The document is untouched — no layer, no pixels, no history step — when the id names no
    /// preset or nothing matched, and a layer whose pixels a lock protects is skipped rather
    /// than broken.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static int ApplyStyleToTextLayers(EditorDocument doc, string presetId,
        IReadOnlyList<Guid>? targetLayerIds = null) =>
        ApplyStyleToTextLayers(doc, presetId, targetLayerIds, out _);

    /// <summary>
    /// As <see cref="ApplyStyleToTextLayers(EditorDocument, string, IReadOnlyList{Guid}?)"/>, also
    /// reporting the layers whose style really changed, in the order they were restyled.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static int ApplyStyleToTextLayers(EditorDocument doc, string presetId,
        IReadOnlyList<Guid>? targetLayerIds, out IReadOnlyList<Guid> restyledLayerIds)
    {
        ArgumentNullException.ThrowIfNull(doc);
        restyledLayerIds = Array.Empty<Guid>();
        if (Find(presetId) is not { } preset) return 0;

        var manifest = doc.Snapshot.Manifest;
        var targets = SelectTargets(manifest, targetLayerIds);
        if (targets.Count == 0) return 0;
        double canvasHeight = manifest.Height;
        var restyled = new List<Guid>(targets.Count);

        var edit = doc.PrepareAutomation(draft =>
        {
            foreach (var id in targets)
            {
                if (draft.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == id) is not { Text: { } text } layer)
                    continue;
                var style = StyledFor(text, preset.Skin, canvasHeight);
                bool textChanged = !text.Equals(style);
                // A refused re-rasterization (a locked layer, or type the surface ceiling cannot
                // hold) leaves the whole layer alone rather than half-restyled.
                if (textChanged && !draft.UpdateTextLayer(id, style)) continue;
                bool effectsChanged = WriteEffects(draft, layer, preset.Skin, style.FontSize);
                if (textChanged || effectsChanged) restyled.Add(id);
            }
        }, OperationName);

        if (!edit.Commit())
        {
            restyledLayerIds = Array.Empty<Guid>();
            return 0;
        }
        restyledLayerIds = restyled.AsReadOnly();
        return restyled.Count;
    }

    /// <summary>The text layers a call would touch: all of them for null/empty, else the named subset.</summary>
    private static List<Guid> SelectTargets(ProjectManifest manifest, IReadOnlyList<Guid>? requested)
    {
        var targets = new List<Guid>();
        if (requested is not { Count: > 0 })
        {
            foreach (var layer in manifest.Layers)
                if (layer.Text is not null) targets.Add(layer.Id);
            return targets;
        }

        var textLayers = manifest.Layers.Where(layer => layer.Text is not null)
            .Select(layer => layer.Id).ToHashSet();
        var seen = new HashSet<Guid>();
        foreach (var id in requested)
            if (textLayers.Contains(id) && seen.Add(id)) targets.Add(id);
        return targets;
    }

    /// <summary>
    /// The skin painted onto one layer: the preset's face, size, tracking and fill, over the
    /// layer's own copy, alignment and paragraph box. Leading goes back to Auto so the new size
    /// sets its own line height, and the per-letter runs are dropped because the skin repaints
    /// every letter of the line.
    /// </summary>
    private static LayerTextStyle StyledFor(LayerTextStyle text, SubtitleStyleSkin skin, double canvasHeight) => new()
    {
        Content = text.Content,
        FontName = skin.FontName,
        FontSize = FontSizeFor(skin, canvasHeight),
        Red = Channel(skin.Fill.Red),
        Green = Channel(skin.Fill.Green),
        Blue = Channel(skin.Fill.Blue),
        Alignment = text.Alignment,
        Tracking = Math.Clamp(double.IsFinite(skin.Tracking) ? skin.Tracking : 0, -100, 1000),
        Leading = 0,
        BoxSize = text.BoxSize is { } box ? new TextBoxSize(box.Width, box.Height) : null,
        ColorRuns = null,
        FontRuns = null,
    };

    /// <summary>The type size in document pixels: the skin's fraction of the canvas height, rounded and clamped.</summary>
    private static double FontSizeFor(SubtitleStyleSkin skin, double canvasHeight)
    {
        double size = double.IsFinite(skin.SizeFraction)
            ? Math.Round(canvasHeight * Math.Max(0, skin.SizeFraction), MidpointRounding.AwayFromZero)
            : MinFontSize;
        return Math.Clamp(size, MinFontSize, MaxFontSize);
    }

    /// <summary>
    /// Writes the skin's stroke, shadow and glow onto the layer and leaves every other effect
    /// kind — a color overlay, an inner shadow, an inner glow — exactly as the artist left it.
    /// The kinds a skin does not ask for are cleared, so switching presets never keeps the
    /// previous skin's outline. False when the effects already matched.
    /// </summary>
    private static bool WriteEffects(EditorDocument draft, ProjectLayerRecord layer, SubtitleStyleSkin skin, double fontSize)
    {
        var effects = LayerEffects.Parse(layer.Effects) ?? new LayerEffects();
        effects.Stroke = skin.Stroke is { } stroke ? new StrokeEffect
        {
            Size = Scaled(fontSize, stroke.SizeFractionOfFontSize, MaxStrokeSize),
            Red = Channel(stroke.Ink.Red),
            Green = Channel(stroke.Ink.Green),
            Blue = Channel(stroke.Ink.Blue),
            Opacity = Channel(stroke.Opacity),
            Inside = stroke.Inside,
        } : null;
        effects.Shadow = skin.Shadow is { } shadow ? new ShadowEffect
        {
            Angle = Math.Clamp(double.IsFinite(shadow.Angle) ? shadow.Angle : 90, -360, 360),
            Distance = Scaled(fontSize, shadow.DistanceFractionOfFontSize, MaxShadowDistance),
            Blur = Scaled(fontSize, shadow.BlurFractionOfFontSize, MaxShadowBlur),
            Red = Channel(shadow.Ink.Red),
            Green = Channel(shadow.Ink.Green),
            Blue = Channel(shadow.Ink.Blue),
            Opacity = Channel(shadow.Opacity),
        } : null;
        effects.OuterGlow = skin.Glow is { } glow ? new OuterGlowEffect
        {
            Size = Scaled(fontSize, glow.SizeFractionOfFontSize, MaxGlowSize),
            Red = Channel(glow.Ink.Red),
            Green = Channel(glow.Ink.Green),
            Blue = Channel(glow.Ink.Blue),
            Opacity = Channel(glow.Opacity),
        } : null;
        return draft.SetLayerEffects(layer.Id, effects);
    }

    /// <summary>
    /// A fraction of the type size in document pixels, inside the effect's own 0-to-ceiling range
    /// and rounded to thousandths so the saved effect never carries a binary-rounding tail.
    /// </summary>
    private static double Scaled(double fontSize, double fraction, double ceiling) =>
        double.IsFinite(fraction) ? Math.Round(Math.Clamp(fontSize * fraction, 0, ceiling), 3) : 0;

    /// <summary>One color or opacity channel, clamped into 0–1; a non-finite value falls back to 0.</summary>
    private static double Channel(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    /// <summary>The id spelling a lookup compares against: trimmed, lower case, underscores and spaces as hyphens.</summary>
    private static string Canonical(string presetId) =>
        presetId.Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-') switch
        {
            "netflix" => "netflix-crisp",
            "anime" => "anime-gold",
            "tiktok" => "tiktok-pop",
            "documentary" => "documentary-serif",
            "cyberpunk" => "cyberpunk-neon",
            var text => text,
        };
}
