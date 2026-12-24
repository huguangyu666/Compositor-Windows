using System.Globalization;

namespace Compositor.Core;

/// <summary>
/// The four color-vision deficiencies <see cref="ColorBlindnessSimulationLibrary"/> can simulate, with
/// the stable mode names an MCP caller passes as strings.
/// </summary>
public static class ColorVisionMode
{
    /// <summary>Red-blind vision: the long-wavelength cone is missing.</summary>
    public const string Protanopia = "protanopia";

    /// <summary>Green-blind vision: the medium-wavelength cone is missing.</summary>
    public const string Deuteranopia = "deuteranopia";

    /// <summary>Blue-blind vision: the short-wavelength cone is missing.</summary>
    public const string Tritanopia = "tritanopia";

    /// <summary>No color vision at all: every color reduces to its relative luminance.</summary>
    public const string Achromatopsia = "achromatopsia";

    /// <summary>The four modes in the order the catalog lists them.</summary>
    public static IReadOnlyList<string> All { get; } = [Protanopia, Deuteranopia, Tritanopia, Achromatopsia];

    /// <summary>Whether a string names one of the four modes, ignoring case and surrounding whitespace.</summary>
    public static bool IsSupported(string? mode) => TryNormalize(mode, out _);

    /// <summary>
    /// Canonicalizes a mode name: trimmed, lower case, one of <see cref="All"/>. A null, empty or
    /// unknown string is refused.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="mode"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="mode"/> is empty or names no mode.</exception>
    public static string Normalize(string? mode) => TryNormalize(mode, out string normalized)
        ? normalized
        : throw new ArgumentException($"'{mode}' is not a color-vision mode; use "
            + string.Join(", ", All) + ".", nameof(mode));

    /// <summary>The display spelling of a canonical mode, for layer names and tool replies.</summary>
    public static string DisplayName(string mode) => Normalize(mode) switch
    {
        Protanopia => "Protanopia",
        Deuteranopia => "Deuteranopia",
        Tritanopia => "Tritanopia",
        _ => "Achromatopsia",
    };

    /// <summary>Canonicalizes without throwing; false for null, empty or an unknown name.</summary>
    public static bool TryNormalize(string? mode, out string normalized)
    {
        normalized = mode?.Trim().ToLowerInvariant() ?? "";
        return normalized is Protanopia or Deuteranopia or Tritanopia or Achromatopsia;
    }
}

/// <summary>
/// The WCAG 2.1 contrast verdict for one text color on one background: the exact ratio, the two
/// effective colors the ratio was measured between, and the AA, AAA and large-text AA judgments.
/// <para>
/// <see cref="Ratio"/> is always 1–21 because that is the range the WCAG formula can produce:
/// 1:1 for a color on itself and 21:1 for pure black on pure white. A translucent color is
/// composited over what sits behind it — over the background for the foreground, over white for a
/// translucent background — and <see cref="Foreground"/> and <see cref="Background"/> are those
/// opaque effective colors, so a caller can print exactly what was scored.
/// </para>
/// </summary>
/// <param name="Ratio">The contrast ratio, 1 (no contrast) through 21 (maximum).</param>
/// <param name="Foreground">The opaque text color the ratio was measured with.</param>
/// <param name="Background">The opaque background color the ratio was measured against.</param>
public readonly record struct WcagContrastResult(double Ratio, ColorRgba Foreground, ColorRgba Background)
{
    /// <summary>Whether the pair clears WCAG 2.1 AA for normal-size text (at least 4.5:1).</summary>
    public bool PassesAA => Ratio >= ColorBlindnessSimulationLibrary.WcagAaNormalTextMinimum;

    /// <summary>Whether the pair clears WCAG 2.1 AAA for normal-size text (at least 7:1).</summary>
    public bool PassesAAA => Ratio >= ColorBlindnessSimulationLibrary.WcagAaaNormalTextMinimum;

    /// <summary>Whether the pair clears WCAG 2.1 AA for large text (at least 3:1).</summary>
    public bool PassesLargeTextAA => Ratio >= ColorBlindnessSimulationLibrary.WcagAaLargeTextMinimum;

    /// <summary>Whether the pair clears WCAG 2.1 AAA for large text (at least 4.5:1).</summary>
    public bool PassesLargeTextAAA => Ratio >= ColorBlindnessSimulationLibrary.WcagAaaLargeTextMinimum;

    /// <summary>The best normal-text level the ratio reaches: <c>AAA</c>, <c>AA</c> or <c>Fail</c>.</summary>
    public string Level => PassesAAA ? "AAA" : PassesAA ? "AA" : "Fail";

    /// <summary>The best large-text level the ratio reaches: <c>AAA</c>, <c>AA</c> or <c>Fail</c>.</summary>
    public string LargeTextLevel => PassesLargeTextAAA ? "AAA" : PassesLargeTextAA ? "AA" : "Fail";

    /// <summary><see cref="Ratio"/> rounded to two decimals, for a tool reply or a sheet.</summary>
    public double RoundedRatio => Math.Round(Ratio, 2, MidpointRounding.AwayFromZero);
}

/// <summary>
/// One text layer measured by <see cref="ColorBlindnessSimulationLibrary.AuditTextLayersContrast"/>:
/// the worst color the line actually paints, the background behind its glyphs, the WCAG verdict and
/// enough context to explain it.
/// </summary>
public sealed record TextLayerContrastFinding
{
    /// <summary>The text layer the finding is about.</summary>
    public required Guid LayerId { get; init; }

    /// <summary>The layer's display name, as the manifest holds it.</summary>
    public required string LayerName { get; init; }

    /// <summary>The layer's editable copy. A tool reply should truncate it; the finding keeps it whole.</summary>
    public required string Content { get; init; }

    /// <summary>
    /// The lowest-contrast color the line uses: the text style's own fill, or a per-letter color run
    /// that scores worse. Opaque, so it is directly usable as a swatch.
    /// </summary>
    public required ColorRgba Foreground { get; init; }

    /// <summary>The opaque background behind the glyphs, measured or taken from the fallback plate.</summary>
    public required ColorRgba Background { get; init; }

    /// <summary>The WCAG ratio between <see cref="Foreground"/> and <see cref="Background"/>.</summary>
    public required WcagContrastResult Contrast { get; init; }

    /// <summary>Whether the layer is visible in the document.</summary>
    public required bool IsVisible { get; init; }

    /// <summary>
    /// Whether <see cref="Background"/> was measured from the layers below the text. False means the
    /// text has no visible glyph pixels, the document could not be composited, or the layer is the
    /// only content — in all three cases the caller's fallback plate is what was scored.
    /// </summary>
    public required bool HasMeasuredBackdrop { get; init; }

    /// <summary>The type size in layer pixels, exactly as <see cref="LayerTextStyle.FontSize"/> holds it.</summary>
    public required double FontSize { get; init; }

    /// <summary>The type size in points, using the document resolution (72 ppi when it is absent).</summary>
    public required double FontSizePoints { get; init; }

    /// <summary>Whether any face the line uses is a bold weight, as WCAG's large-text rule means it.</summary>
    public required bool IsBold { get; init; }

    /// <summary>How many distinct opaque colors the line uses, counting the fill and every color run.</summary>
    public required int ColorCount { get; init; }

    /// <summary>Whether the size and weight make this WCAG large text (at least 18 pt, or 14 pt bold).</summary>
    public bool IsLargeText => FontSizePoints >= ColorBlindnessSimulationLibrary.WcagLargeTextPoints
        || (FontSizePoints >= ColorBlindnessSimulationLibrary.WcagLargeTextBoldPoints && IsBold);

    /// <summary>Whether the line clears the WCAG requirement that applies to its own size and weight.</summary>
    public bool PassesRequirement => IsLargeText ? Contrast.PassesLargeTextAA : Contrast.PassesAA;

    /// <summary>The level the line reaches against its own requirement: <c>AAA</c>, <c>AA</c> or <c>Fail</c>.</summary>
    public string RequirementLevel => IsLargeText ? Contrast.LargeTextLevel : Contrast.Level;
}

/// <summary>
/// What <see cref="ColorBlindnessSimulationLibrary.AuditTextLayersContrast"/> found in one project:
/// one finding per text layer, the fallback plate used when a layer had no measurable backdrop, and
/// the summary counts a quality-control report quotes.
/// </summary>
/// <param name="Findings">One finding per text layer, in manifest order (bottom to top).</param>
/// <param name="FallbackBackground">The opaque plate scored behind text with no measurable backdrop.</param>
public sealed record TextContrastAuditReport(
    IReadOnlyList<TextLayerContrastFinding> Findings, ColorRgba FallbackBackground)
{
    /// <summary>How many text layers were audited.</summary>
    public int TextLayerCount => Findings.Count;

    /// <summary>How many lines clear the requirement for their own size and weight.</summary>
    public int PassCount => Findings.Count(finding => finding.PassesRequirement);

    /// <summary>How many lines fail the requirement for their own size and weight.</summary>
    public int FailCount => TextLayerCount - PassCount;

    /// <summary>How many lines clear WCAG AA at normal text size (4.5:1), whatever their own size is.</summary>
    public int AaPassCount => Findings.Count(finding => finding.Contrast.PassesAA);

    /// <summary>How many lines clear WCAG AAA at normal text size (7:1), whatever their own size is.</summary>
    public int AaaPassCount => Findings.Count(finding => finding.Contrast.PassesAAA);

    /// <summary>Every line clears its own requirement; true for a project with no text at all.</summary>
    public bool AllPass => FailCount == 0;

    /// <summary>The lowest ratio any text layer scored, or null when the project has no text.</summary>
    public double? MinimumRatio => WorstFinding?.Contrast.Ratio;

    /// <summary>The line with the lowest contrast ratio, or null when the project has no text.</summary>
    public TextLayerContrastFinding? WorstFinding =>
        Findings.Count == 0 ? null : Findings.MinBy(finding => finding.Contrast.Ratio);
}

/// <summary>
/// What <see cref="ColorBlindnessSimulationLibrary.CreateSimulationPreviewLayer"/> published: the new
/// raster layer, the layer it was simulated from, and the mode and severity it baked.
/// </summary>
/// <param name="LayerId">The preview layer added above the source.</param>
/// <param name="SourceLayerId">The layer whose pixels were simulated.</param>
/// <param name="Mode">The canonical mode name the preview was baked with.</param>
/// <param name="Severity">The severity the preview was baked with, 0 through 1.</param>
/// <param name="Width">The preview's pixel width.</param>
/// <param name="Height">The preview's pixel height.</param>
/// <param name="LayerName">The unique name the preview landed under.</param>
public sealed record ColorVisionPreviewResult(
    Guid LayerId, Guid SourceLayerId, string Mode, double Severity, int Width, int Height, string LayerName);

/// <summary>
/// Native, dependency-free color-accessibility quality control for stills and subtitles: physiological
/// color-vision deficiency simulation and WCAG 2.1 contrast scoring of every text layer.
/// <para>
/// <see cref="SimulateColorVisionRgba"/> applies the Machado, Oliveira and Fernandes (2009) linear-RGB
/// matrices for protanopia, deuteranopia and tritanopia, and a BT.709 luminance projection for
/// achromatopsia. A pixel is un-premultiplied, converted from sRGB to linear light, transformed, clamped
/// back into gamut, converted back and re-premultiplied; its alpha is never changed. <c>severity</c>
/// interpolates the matrix from the identity (0 leaves every byte exactly as it was) to the full
/// deficiency (1), so a partial deficiency is one matrix rather than a second color model. Every mode
/// preserves neutral gray: the matrix rows sum to one.
/// </para>
/// <para>
/// <see cref="ComputeWcagContrastRatio"/> implements the WCAG 2.1 formula exactly — relative luminance
/// with the sRGB transfer function, then <c>(Lmax + 0.05) / (Lmin + 0.05)</c> — and reports the AA
/// (4.5:1), AAA (7:1) and large-text AA (3:1) verdicts beside the ratio. Translucent inputs are
/// composited to opaque colors first, because contrast is defined between what the viewer actually sees.
/// </para>
/// <para>
/// <see cref="AuditTextLayersContrast"/> measures the real backdrop behind a line rather than guessing
/// from the layer palette: the layers below each text layer are composited by the same
/// <see cref="CanvasCompositor"/> the canvas renders with, and the backdrop is averaged only under the
/// glyph coverage of the text's own raster. A layer with no glyph pixels, no layer below it, or a
/// document that cannot be composited falls back to the caller's plate, white by default. Per-letter
/// color runs are scored too, so one red word on an otherwise white line cannot hide a failure. The
/// size and weight decide whether the line needs the normal-text or the large-text threshold.
/// </para>
/// <para>
/// <see cref="CreateSimulationPreviewLayer"/> bakes the simulation into a new ordinary raster layer
/// placed exactly over its source, through one <see cref="EditorDocument.PrepareAutomation"/> step:
/// the pixels, the manifest and the new layer publish together, one <c>Undo()</c> takes them all away,
/// and <see cref="ProjectValidator.Validate"/> accepts the result. Arguments are validated instead of
/// repaired: an unknown mode, an out-of-range severity, a malformed raster or a refused budget throws
/// or returns <see langword="null"/> and leaves the document untouched.
/// </para>
/// </summary>
public static class ColorBlindnessSimulationLibrary
{
    /// <summary>WCAG 2.1 AA for normal-size text: 4.5:1.</summary>
    public const double WcagAaNormalTextMinimum = 4.5;

    /// <summary>WCAG 2.1 AAA for normal-size text: 7:1.</summary>
    public const double WcagAaaNormalTextMinimum = 7;

    /// <summary>WCAG 2.1 AA for large text: 3:1.</summary>
    public const double WcagAaLargeTextMinimum = 3;

    /// <summary>WCAG 2.1 AAA for large text: 4.5:1.</summary>
    public const double WcagAaaLargeTextMinimum = 4.5;

    /// <summary>Smallest type size WCAG calls large text, in points.</summary>
    public const double WcagLargeTextPoints = 18;

    /// <summary>Smallest bold type size WCAG calls large text, in points.</summary>
    public const double WcagLargeTextBoldPoints = 14;

    /// <summary>No simulation: the identity matrix, byte for byte.</summary>
    public const double MinimumSeverity = 0;

    /// <summary>Full deficiency, the matrix as published.</summary>
    public const double MaximumSeverity = 1;

    /// <summary>The severity a call uses when the caller names none.</summary>
    public const double DefaultSeverity = 1;

    /// <summary>Prefix every generated preview layer's name shares, so a caller can find them again.</summary>
    public const string PreviewLayerNamePrefix = "ColorVision";

    /// <summary>The history step name the preview publishes.</summary>
    public const string PreviewOperationName = "ColorVisionSimulationPreview";

    /// <summary>The four supported mode names, for a schema or a menu.</summary>
    public static IReadOnlyList<string> SupportedModes => ColorVisionMode.All;

    /// <summary>Samples taken under a glyph before the audit stops refining the average backdrop.</summary>
    private const int MaximumGlyphSamples = 20_000;

    /// <summary>Pixels an audit backdrop may hold; a larger canvas is rendered at a reduced scale.</summary>
    private const int MaximumBackdropPixels = 1_048_576;

    /// <summary>The opaque plate a translucent backdrop is composited over and the default fallback.</summary>
    private static readonly ColorRgba White = new(1, 1, 1);

    /// <summary>
    /// Simulates how one color-vision deficiency sees an RGBA8 picture. Every pixel is un-premultiplied,
    /// moved to linear light, multiplied by the mode's matrix at the requested severity, clamped into
    /// gamut, converted back and re-premultiplied; alpha is copied unchanged. The destination stays a
    /// legal premultiplied buffer: a color channel never exceeds its own alpha.
    /// <para>
    /// A severity of exactly zero copies the source bytes unchanged, so "no simulation" really is the
    /// identity. Rows are <c>width * 4</c> bytes with no padding, byte 0 red, 1 green, 2 blue and 3
    /// alpha, top row first, in the premultiplied order <see cref="Surface"/> stores.
    /// </para>
    /// </summary>
    /// <param name="srcRgba">The source pixels, at least <paramref name="width"/> × <paramref name="height"/> × 4 bytes.</param>
    /// <param name="dstRgba">The destination, the same minimum size. It may be the same buffer.</param>
    /// <param name="width">Source and destination width in pixels, 1 through <see cref="Limits.MaxSide"/>.</param>
    /// <param name="height">Source and destination height in pixels, 1 through <see cref="Limits.MaxSide"/>.</param>
    /// <param name="mode">One of <see cref="ColorVisionMode"/>: protanopia, deuteranopia, tritanopia or achromatopsia.</param>
    /// <param name="severity">How much of the deficiency to apply, 0 through 1; 1 is the full matrix.</param>
    /// <exception cref="ArgumentException"><paramref name="mode"/> names no mode, or a buffer is too short.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A dimension or <paramref name="severity"/> is outside its range.</exception>
    public static void SimulateColorVisionRgba(
        ReadOnlySpan<byte> srcRgba,
        Span<byte> dstRgba,
        int width,
        int height,
        string mode,
        double severity = DefaultSeverity)
    {
        string normalized = ColorVisionMode.Normalize(mode);
        RequireDimensions(width, height, nameof(width), nameof(height));
        if (!double.IsFinite(severity) || severity is < MinimumSeverity or > MaximumSeverity)
            throw new ArgumentOutOfRangeException(nameof(severity), severity,
                $"Severity must be a finite number from {MinimumSeverity} to {MaximumSeverity}.");

        long pixels = (long)width * height;
        if (pixels > Limits.MaxSurfacePixels)
            throw new ArgumentOutOfRangeException(nameof(width), "The raster exceeds the surface pixel budget.");
        int needed = checked((int)(pixels * 4));
        if (srcRgba.Length < needed)
            throw new ArgumentException($"The source buffer holds {srcRgba.Length} byte(s), but a {width} x {height} RGBA8 raster needs {needed}.", nameof(srcRgba));
        if (dstRgba.Length < needed)
            throw new ArgumentException($"The destination buffer holds {dstRgba.Length} byte(s), but a {width} x {height} RGBA8 raster needs {needed}.", nameof(dstRgba));

        ReadOnlySpan<byte> source = srcRgba[..needed];
        Span<byte> destination = dstRgba[..needed];
        if (severity == MinimumSeverity)
        {
            source.CopyTo(destination);
            return;
        }

        // A caller may hand the same buffer twice (in place) or two overlapping views; a private copy
        // is the one way to keep a shifted overlap from reading pixels this pass has already written.
        if (source.Overlaps(destination)) source = source.ToArray();

        var matrix = ColorVisionMatrix.For(normalized, severity);
        for (int at = 0; at < needed; at += 4)
        {
            byte alpha = source[at + 3];
            destination[at + 3] = alpha;
            if (alpha == 0)
            {
                destination[at] = 0;
                destination[at + 1] = 0;
                destination[at + 2] = 0;
                continue;
            }

            double inverseAlpha = 1.0 / alpha;
            var (red, green, blue) = matrix.Transform(
                SrgbToLinear(Math.Min(source[at] * inverseAlpha, 1)),
                SrgbToLinear(Math.Min(source[at + 1] * inverseAlpha, 1)),
                SrgbToLinear(Math.Min(source[at + 2] * inverseAlpha, 1)));
            destination[at] = PremultipliedByte(red, alpha);
            destination[at + 1] = PremultipliedByte(green, alpha);
            destination[at + 2] = PremultipliedByte(blue, alpha);
        }
    }

    /// <summary>
    /// Scores one text color against one background with the WCAG 2.1 contrast formula. Both colors are
    /// composited to opaque effective colors first — a translucent foreground over the background, a
    /// translucent background over white — so the ratio describes what a viewer sees. The result carries
    /// the ratio, the two effective colors, and the AA, AAA and large-text AA verdicts.
    /// </summary>
    /// <param name="foreground">The text color, with any alpha in 0–1.</param>
    /// <param name="background">The background color, with any alpha in 0–1.</param>
    /// <returns>The ratio and the verdicts; never null.</returns>
    /// <exception cref="ArgumentException">A color is not finite or a channel is outside 0–1.</exception>
    public static WcagContrastResult ComputeWcagContrastRatio(ColorRgba foreground, ColorRgba background)
    {
        RequireColor(foreground, nameof(foreground));
        RequireColor(background, nameof(background));

        var plate = CompositeOver(background, White);
        var ink = CompositeOver(foreground, plate);
        double first = RelativeLuminanceOf(ink), second = RelativeLuminanceOf(plate);
        double ratio = (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
        return new WcagContrastResult(Math.Clamp(ratio, 1, 21), ink, plate);
    }

    /// <summary>WCAG 2.1 relative luminance of a straight sRGB color, 0 (black) through 1 (white).</summary>
    /// <param name="color">The color to measure; its alpha is ignored.</param>
    /// <exception cref="ArgumentException">The color is not finite or a channel is outside 0–1.</exception>
    public static double RelativeLuminance(ColorRgba color)
    {
        RequireColor(color, nameof(color));
        return RelativeLuminanceOf(color);
    }

    /// <summary>
    /// Audits every text layer in a project — saved or unsaved — against the backdrop actually behind
    /// its glyphs. The layers below each text layer are composited by the same
    /// <see cref="CanvasCompositor"/> the canvas uses, reduced to at most
    /// <see cref="MaximumBackdropPixels"/> so a 4K project stays cheap, and averaged only under the
    /// text raster's own coverage. A text layer with no glyph pixels, no layers below it, or a backdrop
    /// that cannot be composited is measured against <paramref name="fallbackBackground"/> (white when
    /// it is null). Every color the line paints — the fill and each per-letter color run — is scored,
    /// and the lowest ratio is the finding, so a single failing word cannot hide behind the rest of the
    /// line.
    /// </summary>
    /// <param name="snapshot">The project to audit; its manifest and decoded images are read, never changed.</param>
    /// <param name="fallbackBackground">The plate used when no backdrop can be measured; null means opaque white.</param>
    /// <returns>One finding per text layer plus the summary counts.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="fallbackBackground"/> is not a valid color.</exception>
    public static TextContrastAuditReport AuditTextLayersContrast(
        ProjectSnapshot snapshot, ColorRgba? fallbackBackground = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ColorRgba fallback = White;
        if (fallbackBackground is { } supplied)
        {
            RequireColor(supplied, nameof(fallbackBackground));
            fallback = CompositeOver(supplied, White);
        }

        var findings = new List<TextLayerContrastFinding>();
        foreach (var layer in snapshot.Manifest.Layers)
        {
            if (layer.Text is not { } text) continue;
            findings.Add(AuditTextLayer(snapshot, layer, text, fallback));
        }
        return new TextContrastAuditReport(findings, fallback);
    }

    /// <summary>
    /// Bakes a color-vision simulation of one layer into a new raster layer placed exactly over its
    /// source, as one undoable history step. The preview is an ordinary pixel layer — full opacity,
    /// Normal blend, no text metadata and no mask — so it can be toggled, moved or deleted with the
    /// normal tools; <see cref="ProjectValidator.Validate"/> accepts the document it makes.
    /// </summary>
    /// <param name="doc">The document to edit; the layer and its pixels publish as one history step.</param>
    /// <param name="sourceLayerId">The raster layer to simulate. A folder, an adjustment or a layer with no image is refused.</param>
    /// <param name="mode">One of <see cref="ColorVisionMode"/>.</param>
    /// <param name="severity">How much of the deficiency to bake, 0 through 1.</param>
    /// <returns>The new layer's details, or null when the source, the layer limit or the pixel budget refuses the call.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="mode"/> names no mode.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="severity"/> is outside 0–1.</exception>
    public static ColorVisionPreviewResult? CreateSimulationPreviewLayer(
        EditorDocument doc, Guid sourceLayerId, string mode, double severity = DefaultSeverity)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string normalized = ColorVisionMode.Normalize(mode);
        if (!double.IsFinite(severity) || severity is < MinimumSeverity or > MaximumSeverity)
            throw new ArgumentOutOfRangeException(nameof(severity), severity,
                $"Severity must be a finite number from {MinimumSeverity} to {MaximumSeverity}.");

        var snapshot = doc.Snapshot;
        var source = snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == sourceLayerId);
        if (source is null || source.IsGroupOrFalse || source.Adjustment is not null) return null;
        if (!snapshot.Images.TryGetValue(sourceLayerId, out var image)) return null;
        if (snapshot.Manifest.Layers.Count >= Limits.MaxLayers) return null;

        long pixels = image.PixelCount;
        if (pixels > Limits.MaxSurfacePixels || pixels > Limits.DocumentPixelBudget - AllocatedPixels(snapshot)) return null;

        var preview = new Surface(image.Width, image.Height);
        SimulateColorVisionRgba(PackedPixels(image), preview.Pixels, image.Width, image.Height, normalized, severity);

        string name = PreviewLayerNamePrefix + " " + ColorVisionMode.DisplayName(normalized) + " "
            + (severity * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";
        Guid created = Guid.Empty;
        string createdName = "";
        var edit = doc.PrepareAutomation(draft =>
        {
            draft.Snapshot.Manifest.ActiveLayerId = sourceLayerId;
            var layer = draft.ImportImage(preview, name);
            layer.Transform = CopyTransform(source.Transform);
            layer.Opacity = 1;
            layer.BlendMode = LayerBlendMode.Normal;
            layer.IsVisible = true;
            created = layer.Id;
            createdName = layer.Name;
        }, PreviewOperationName);
        if (!edit.Commit()) return null;
        return new ColorVisionPreviewResult(created, sourceLayerId, normalized, severity, image.Width, image.Height, createdName);
    }

    // --- Simulation math ---

    /// <summary>
    /// The three linear-RGB rows one simulation multiplies a pixel by, interpolated from the identity
    /// at severity 0 to the published matrix at severity 1.
    /// </summary>
    private readonly record struct ColorVisionMatrix(
        double M00, double M01, double M02,
        double M10, double M11, double M12,
        double M20, double M21, double M22)
    {
        // Machado, Oliveira and Fernandes (2009), severe (1.0) protanopia and deuteranopia.
        private static readonly ColorVisionMatrix Protanopia = new(
            0.152286, 1.052583, -0.204868,
            0.114503, 0.786281, 0.099216,
            -0.003882, -0.048116, 1.051998);

        private static readonly ColorVisionMatrix Deuteranopia = new(
            0.367322, 0.860646, -0.227968,
            0.280085, 0.672501, 0.047413,
            -0.011820, 0.042940, 0.968881);

        private static readonly ColorVisionMatrix Tritanopia = new(
            1.255528, -0.076749, -0.178779,
            -0.078411, 0.930809, 0.147602,
            0.004733, 0.691367, 0.303900);

        // Achromatopsia keeps the relative luminance of the pixel: one BT.709 row repeated.
        private static readonly ColorVisionMatrix Achromatopsia = new(
            0.2126, 0.7152, 0.0722,
            0.2126, 0.7152, 0.0722,
            0.2126, 0.7152, 0.0722);

        public static ColorVisionMatrix For(string mode, double severity) => mode switch
        {
            ColorVisionMode.Protanopia => Blend(Protanopia, severity),
            ColorVisionMode.Deuteranopia => Blend(Deuteranopia, severity),
            ColorVisionMode.Tritanopia => Blend(Tritanopia, severity),
            _ => Blend(Achromatopsia, severity),
        };

        /// <summary>Moves each row off the identity by the severity, which is exactly zero at 0.</summary>
        private static ColorVisionMatrix Blend(ColorVisionMatrix full, double severity) => new(
            1 + (full.M00 - 1) * severity, full.M01 * severity, full.M02 * severity,
            full.M10 * severity, 1 + (full.M11 - 1) * severity, full.M12 * severity,
            full.M20 * severity, full.M21 * severity, 1 + (full.M22 - 1) * severity);

        /// <summary>Multiplies one linear-light color by the rows and clamps the result into gamut.</summary>
        public (double Red, double Green, double Blue) Transform(double red, double green, double blue) => (
            Math.Clamp(M00 * red + M01 * green + M02 * blue, 0, 1),
            Math.Clamp(M10 * red + M11 * green + M12 * blue, 0, 1),
            Math.Clamp(M20 * red + M21 * green + M22 * blue, 0, 1));
    }

    /// <summary>The sRGB transfer function: one gamma-encoded channel to linear light.</summary>
    private static double SrgbToLinear(double channel)
    {
        double value = Math.Clamp(channel, 0, 1);
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    /// <summary>The sRGB transfer function, inverted: one linear channel back to gamma-encoded light.</summary>
    private static double LinearToSrgb(double channel)
    {
        double value = Math.Clamp(channel, 0, 1);
        return value <= 0.0031308 ? value * 12.92 : 1.055 * Math.Pow(value, 1.0 / 2.4) - 0.055;
    }

    /// <summary>WCAG relative luminance from straight 0–1 channels.</summary>
    private static double RelativeLuminanceOf(ColorRgba color) =>
        0.2126 * SrgbToLinear(color.Red) + 0.7152 * SrgbToLinear(color.Green) + 0.0722 * SrgbToLinear(color.Blue);

    /// <summary>One linear-light channel re-premultiplied, rounded half away from zero and held at or below the alpha.</summary>
    private static byte PremultipliedByte(double linearChannel, byte alpha) =>
        (byte)Math.Clamp((int)Math.Round(LinearToSrgb(linearChannel) * alpha, MidpointRounding.AwayFromZero), 0, alpha);

    // --- WCAG compositing ---

    /// <summary>Source-over compositing in straight alpha; the engine's surfaces are premultiplied, these colors are not.</summary>
    private static ColorRgba CompositeOver(ColorRgba source, ColorRgba destination)
    {
        double sourceAlpha = Math.Clamp(source.Alpha, 0, 1);
        double destinationAlpha = Math.Clamp(destination.Alpha, 0, 1);
        double alpha = sourceAlpha + destinationAlpha * (1 - sourceAlpha);
        if (alpha <= 0) return new ColorRgba(0, 0, 0, 0);
        double red = (source.Red * sourceAlpha + destination.Red * destinationAlpha * (1 - sourceAlpha)) / alpha;
        double green = (source.Green * sourceAlpha + destination.Green * destinationAlpha * (1 - sourceAlpha)) / alpha;
        double blue = (source.Blue * sourceAlpha + destination.Blue * destinationAlpha * (1 - sourceAlpha)) / alpha;
        return new ColorRgba(Math.Clamp(red, 0, 1), Math.Clamp(green, 0, 1), Math.Clamp(blue, 0, 1), Math.Clamp(alpha, 0, 1));
    }

    // --- Text audit ---

    /// <summary>Measures one text layer and builds its finding.</summary>
    private static TextLayerContrastFinding AuditTextLayer(
        ProjectSnapshot snapshot, ProjectLayerRecord layer, LayerTextStyle text, ColorRgba fallback)
    {
        var colors = ForegroundColors(text);
        var background = MeasureBackdrop(snapshot, layer, fallback, out bool measured);

        WcagContrastResult worst = default;
        bool hasWorst = false;
        foreach (var color in colors)
        {
            var result = ComputeWcagContrastRatio(color, background);
            if (!hasWorst || result.Ratio < worst.Ratio)
            {
                worst = result;
                hasWorst = true;
            }
        }

        double resolution = snapshot.Manifest.Resolution is > 0 ? snapshot.Manifest.Resolution.Value : 72;
        return new TextLayerContrastFinding
        {
            LayerId = layer.Id,
            LayerName = layer.Name,
            Content = text.Content,
            Foreground = worst.Foreground,
            Background = background,
            Contrast = worst,
            IsVisible = layer.IsVisible,
            HasMeasuredBackdrop = measured,
            FontSize = text.FontSize,
            FontSizePoints = text.FontSize * 72 / resolution,
            IsBold = IsBoldText(text),
            ColorCount = colors.Count,
        };
    }

    /// <summary>The distinct opaque colors a line paints: its own fill plus every per-letter color run.</summary>
    private static List<ColorRgba> ForegroundColors(LayerTextStyle text)
    {
        var colors = new List<ColorRgba> { new(text.Red, text.Green, text.Blue) };
        foreach (var run in text.ColorRuns ?? [])
        {
            var color = new ColorRgba(run.Red, run.Green, run.Blue);
            if (!colors.Contains(color)) colors.Add(color);
        }
        return colors;
    }

    /// <summary>Whether the base face or any per-letter face names a bold weight.</summary>
    private static bool IsBoldText(LayerTextStyle text)
    {
        if (IsBoldFace(text.FontName)) return true;
        foreach (var run in text.FontRuns ?? [])
            if (IsBoldFace(run.FontName)) return true;
        return false;
    }

    /// <summary>The bold names OpenType and Windows both use, checked case-insensitively.</summary>
    private static bool IsBoldFace(string face) =>
        face.Contains("bold", StringComparison.OrdinalIgnoreCase)
        || face.Contains("black", StringComparison.OrdinalIgnoreCase)
        || face.Contains("heavy", StringComparison.OrdinalIgnoreCase)
        || face.Contains("demi", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Composites the layers below one text layer and averages the result under its glyph coverage. The
    /// compositor is built at a scale that keeps the backdrop inside <see cref="MaximumBackdropPixels"/>,
    /// because a contrast average does not need every pixel of a 4K frame.
    /// </summary>
    private static ColorRgba MeasureBackdrop(
        ProjectSnapshot snapshot, ProjectLayerRecord layer, ColorRgba fallback, out bool measured)
    {
        measured = false;
        if (!snapshot.Images.TryGetValue(layer.Id, out var glyphs) || glyphs.Width < 1 || glyphs.Height < 1) return fallback;
        if (snapshot.Manifest.Width < 1 || snapshot.Manifest.Height < 1 || !layer.Transform.IsValid) return fallback;

        double scale = 1;
        long canvasPixels = (long)snapshot.Manifest.Width * snapshot.Manifest.Height;
        if (canvasPixels > MaximumBackdropPixels) scale = Math.Sqrt(MaximumBackdropPixels / (double)canvasPixels);

        Surface backdrop;
        try
        {
            var compositor = new CanvasCompositor(snapshot, scale, cacheLayers: false);
            backdrop = compositor.RenderUntil(layer.Id);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
            or ProjectFormatException or OverflowException)
        {
            return fallback;
        }

        int step = SampleStep(glyphs);
        double total = 0, opaqueCoverage = 0, red = 0, green = 0, blue = 0;
        int backdropWidth = backdrop.Width, backdropHeight = backdrop.Height, stride = backdrop.Stride;
        for (int y = 0; y < glyphs.Height; y += step)
        {
            int glyphRow = y * glyphs.Stride;
            for (int x = 0; x < glyphs.Width; x += step)
            {
                byte coverage = glyphs.Pixels[glyphRow + x * 4 + 3];
                if (coverage == 0) continue;
                var point = layer.Transform.Point(new PointD((x + 0.5) / glyphs.Width, (y + 0.5) / glyphs.Height));
                int sampleX = (int)Math.Floor(point.X * scale), sampleY = (int)Math.Floor(point.Y * scale);
                if ((uint)sampleX >= (uint)backdropWidth || (uint)sampleY >= (uint)backdropHeight) continue;

                int at = sampleY * stride + sampleX * 4;
                double alpha = backdrop.Pixels[at + 3] / 255.0;
                double weight = coverage / 255.0;
                red += (backdrop.Pixels[at] / 255.0 + (1 - alpha) * fallback.Red) * weight;
                green += (backdrop.Pixels[at + 1] / 255.0 + (1 - alpha) * fallback.Green) * weight;
                blue += (backdrop.Pixels[at + 2] / 255.0 + (1 - alpha) * fallback.Blue) * weight;
                total += weight;
                opaqueCoverage += alpha * weight;
            }
        }

        if (total <= 0 || opaqueCoverage <= 0) return fallback;
        measured = true;
        return new ColorRgba(red / total, green / total, blue / total);
    }

    /// <summary>The stride that keeps a large text raster's coverage sample near <see cref="MaximumGlyphSamples"/> pixels.</summary>
    private static int SampleStep(Surface glyphs)
    {
        long pixels = glyphs.PixelCount;
        if (pixels <= MaximumGlyphSamples) return 1;
        return Math.Max(1, (int)Math.Ceiling(Math.Sqrt(pixels / (double)MaximumGlyphSamples)));
    }

    // --- Preview layer ---

    /// <summary>A surface's rows with no padding, which is what the span API reads.</summary>
    private static byte[] PackedPixels(Surface surface)
    {
        int rowBytes = surface.Width * 4;
        if (surface.Stride == rowBytes) return surface.Pixels;
        var packed = new byte[checked((long)rowBytes * surface.Height)];
        for (int y = 0; y < surface.Height; y++)
            surface.Pixels.AsSpan(y * surface.Stride, rowBytes).CopyTo(packed.AsSpan(y * rowBytes));
        return packed;
    }

    /// <summary>A transform copied by value, so the preview and its source stay independently editable.</summary>
    private static LayerTransform CopyTransform(LayerTransform source) => new()
    {
        Origin = source.Origin,
        Size = source.Size,
        Rotation = source.Rotation,
        FlipX = source.FlipX,
        FlipY = source.FlipY,
        Sampling = source.Sampling,
    };

    /// <summary>Pixels every decoded image and mask already holds, the budget the preview must fit inside.</summary>
    private static long AllocatedPixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    // --- Validation ---

    /// <summary>Refuses a canvas or raster dimension outside the surface limits.</summary>
    private static void RequireDimensions(int width, int height, string widthName, string heightName)
    {
        if (width is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(widthName, width, $"Width must be 1 through {Limits.MaxSide}.");
        if (height is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(heightName, height, $"Height must be 1 through {Limits.MaxSide}.");
    }

    /// <summary>Refuses a color that is not finite or has a channel outside 0–1.</summary>
    private static void RequireColor(ColorRgba color, string name)
    {
        if (!color.IsValid)
            throw new ArgumentException("Every color channel must be a finite number from 0 to 1.", name);
    }
}
