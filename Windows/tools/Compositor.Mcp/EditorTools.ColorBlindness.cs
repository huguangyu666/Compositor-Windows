using System.Globalization;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_color_accessibility</c> tool: the color-blindness simulation and WCAG 2.1 subtitle
/// contrast engine of <see cref="ColorBlindnessSimulationLibrary"/> behind one MCP surface.
/// <c>audit_contrast</c> reads a saved <c>.comp</c> package and reports every text layer's real
/// background, its exact ratio and its AA, AAA and large-text verdicts; <c>simulate_layer</c> bakes
/// one of the four physiological simulations into a new raster layer above a source layer.
/// <para>
/// Like <c>editor_subtitle_style</c> and <c>editor_neon_stroke</c> the tool runs inside this server
/// and needs no running editor: it reads the package named by <c>projectPath</c>, edits a fork of
/// the document, validates the manifest and saves with the same digest guard the other package
/// tools use, so a package another writer moved on disk since it was read is refused instead of
/// overwritten. The audit writes nothing at all. A simulation is one undoable step inside the
/// document the library builds, and its new layer's PNG is the only asset that is re-encoded.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the color-accessibility surfaces are
/// grouped under, in the same shape as <c>EditorTools.SubtitleStyle.cs</c>. Registering it takes
/// two edits in <c>Program.cs</c> — the
/// <c>foreach (var tool in EditorTools.ColorAccessibilityTools())</c> loop that appends to
/// <c>result["tools"]</c> in <c>ToolsList</c>, and
/// <c>if (EditorTools.IsColorAccessibilityTool(name)) return await EditorTools.CallColorAccessibilityAsync(arguments);</c>
/// ahead of the <c>editor_</c> fallback in <c>CallToolAsync</c>, which expects a live editor pipe
/// and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string ColorAccessibilityToolName = "editor_color_accessibility";

    /// <summary>The two operations this tool answers for, in the order the schema lists them.</summary>
    private static readonly string[] ColorAccessibilityOperations = ["audit_contrast", "simulate_layer"];

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> ColorAccessibilityTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };

        string modes = string.Join(", ", ColorBlindnessSimulationLibrary.SupportedModes);
        yield return new JsonObject
        {
            ["name"] = ColorAccessibilityToolName,
            ["description"] = "Color-accessibility quality control for a saved .comp package, with no editor process and no download "
                + "needed. operation audit_contrast composites the layers below every text layer exactly as the canvas does and "
                + "scores the visible background under its glyphs, including per-letter color runs, returning each layer's exact WCAG "
                + "2.1 ratio, effective foreground and background colors, AA (4.5:1), AAA (7:1) and large-text AA (3:1) verdicts, "
                + "whether the line counts as large text (18 pt, or 14 pt bold at the document resolution) and whether it clears the "
                + "requirement for its own size. Text with no layer below it is scored against fallbackBackground (white unless set). "
                + "operation simulate_layer bakes protanopia, deuteranopia, tritanopia or achromatopsia into a new raster layer placed "
                + "exactly over sourceLayerId and saves the package atomically with the digest guard; the new layer is one Undo in the "
                + "document and the manifest is validated before the save. Severity 0 is the untouched picture, 1 is the full published "
                + "matrix. The simulation works in linear light on premultiplied RGBA, keeps alpha unchanged and preserves neutral gray. "
                + "Read get_project_state after a save: the layer list and manifest change.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(ColorAccessibilityOperations
                            .Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "audit_contrast: score every text layer in the package and write nothing. "
                            + "simulate_layer: bake a color-vision simulation of one layer and save it.",
                    },
                    ["projectPath"] = Field("string", "Absolute .comp package folder — the folder holding manifest.json. Required for "
                        + "both operations."),
                    ["mode"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(ColorBlindnessSimulationLibrary.SupportedModes
                            .Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["default"] = ColorVisionMode.Protanopia,
                        ["description"] = "simulate_layer only: the deficiency to bake. One of " + modes + "; matched "
                            + "case-insensitively.",
                    },
                    ["severity"] = Field("number", "simulate_layer only: how much of the deficiency to apply, 0 through 1; 1 is the full "
                        + "published matrix and 0 is a byte-for-byte copy of the source."),
                    ["layerId"] = Field("string", "simulate_layer only: the source raster layer UUID from get_project_state. Folders, "
                        + "adjustments and layers without pixels are refused."),
                    ["fallbackBackground"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "audit_contrast only: the opaque plate scored behind text with no measurable backdrop, as "
                            + "#RRGGBB or #RRGGBBAA. Defaults to opaque white.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "simulate_layer only: false creates and validates the preview layer but writes nothing, so "
                            + "a client can inspect the reply before committing.",
                    },
                },
                ["required"] = new JsonArray("operation", "projectPath"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>Whether <paramref name="name"/> is the color-accessibility tool.</summary>
    public static bool IsColorAccessibilityTool(string name) => name == ColorAccessibilityToolName;

    /// <summary>
    /// Runs the tool. <c>audit_contrast</c> only reads the named package. <c>simulate_layer</c> reads
    /// the package, adds the preview layer to a document built from it, validates the manifest and —
    /// unless <c>save</c> is false — writes it back atomically against the digest it carried before it
    /// was read. Every refusal happens before the document is touched, so a failed call leaves the
    /// project exactly as it was.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing or malformed, the operation is unknown, the layer id names
    /// no source, or <c>projectPath</c> is not a project folder.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the resulting manifest is invalid.</exception>
    /// <exception cref="IOException">The package cannot be read or written.</exception>
    public static async Task<JsonObject> CallColorAccessibilityAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        string operation = (ReadColorAccessibilityText(arguments, "operation") ?? "audit_contrast").ToLowerInvariant();
        if (!ColorAccessibilityOperations.Contains(operation))
            throw new ArgumentException($"'{operation}' is not a color-accessibility operation; use "
                + string.Join(", ", ColorAccessibilityOperations) + ".");
        string projectPath = ReadColorAccessibilityText(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to read.");

        return operation == "audit_contrast"
            ? await AuditColorAccessibilityAsync(projectPath, arguments).ConfigureAwait(false)
            : await SimulateColorAccessibilityLayerAsync(projectPath, arguments).ConfigureAwait(false);
    }

    /// <summary>Reads a package and reports every text layer's WCAG contrast without writing anything.</summary>
    private static async Task<JsonObject> AuditColorAccessibilityAsync(string projectPath, JsonObject arguments)
    {
        var snapshot = await LoadColorAccessibilityProjectAsync(projectPath).ConfigureAwait(false);
        var fallback = ReadColorAccessibilityBackground(arguments);
        var report = ColorBlindnessSimulationLibrary.AuditTextLayersContrast(snapshot, fallback);

        var findings = new JsonArray();
        foreach (var finding in report.Findings)
        {
            findings.Add(new JsonObject
            {
                ["layerId"] = ProjectValidator.Uuid(finding.LayerId),
                ["name"] = finding.LayerName,
                ["content"] = finding.Content.Length > 160 ? finding.Content[..160] : finding.Content,
                ["isVisible"] = finding.IsVisible,
                ["fontSize"] = Math.Round(finding.FontSize, 3),
                ["fontSizePoints"] = Math.Round(finding.FontSizePoints, 3),
                ["isLargeText"] = finding.IsLargeText,
                ["isBold"] = finding.IsBold,
                ["foreground"] = ColorAccessibilityHex(finding.Foreground),
                ["background"] = ColorAccessibilityHex(finding.Background),
                ["contrastRatio"] = Math.Round(finding.Contrast.Ratio, 3),
                ["roundedRatio"] = finding.Contrast.RoundedRatio,
                ["passesAA"] = finding.Contrast.PassesAA,
                ["passesAAA"] = finding.Contrast.PassesAAA,
                ["passesLargeTextAA"] = finding.Contrast.PassesLargeTextAA,
                ["level"] = finding.Contrast.Level,
                ["largeTextLevel"] = finding.Contrast.LargeTextLevel,
                ["requirement"] = finding.IsLargeText ? "largeTextAA" : "AA",
                ["requirementLevel"] = finding.RequirementLevel,
                ["passesRequirement"] = finding.PassesRequirement,
                ["colorCount"] = finding.ColorCount,
                ["hasMeasuredBackdrop"] = finding.HasMeasuredBackdrop,
            });
        }

        var result = new JsonObject
        {
            ["tool"] = ColorAccessibilityToolName,
            ["operation"] = "audit_contrast",
            ["projectPath"] = projectPath,
            ["canvas"] = new JsonObject { ["width"] = snapshot.Manifest.Width, ["height"] = snapshot.Manifest.Height },
            ["fallbackBackground"] = ColorAccessibilityHex(report.FallbackBackground),
            ["textLayerCount"] = report.TextLayerCount,
            ["passCount"] = report.PassCount,
            ["failCount"] = report.FailCount,
            ["aaPassCount"] = report.AaPassCount,
            ["aaaPassCount"] = report.AaaPassCount,
            ["allPass"] = report.AllPass,
            ["findings"] = findings,
            ["note"] = report.TextLayerCount == 0
                ? "The package has no text layers, so there is nothing to score."
                : report.AllPass
                    ? "Every text layer clears the WCAG requirement for its own size and weight. The report is read-only; nothing "
                        + "was written."
                    : report.FailCount + " of " + report.TextLayerCount + " text layers fall below their WCAG requirement. The report "
                        + "is read-only; nothing was written.",
        };
        if (report.MinimumRatio is { } minimum) result["minimumRatio"] = Math.Round(minimum, 3);
        if (report.WorstFinding is { } worst) result["worstLayerId"] = ProjectValidator.Uuid(worst.LayerId);
        return ColorAccessibilityResult(result);
    }

    /// <summary>
    /// Simulates one layer into a new preview layer, validates the manifest and saves unless the caller
    /// asked for a dry run. The reply names the layer and the pixels it was baked at.
    /// </summary>
    private static async Task<JsonObject> SimulateColorAccessibilityLayerAsync(string projectPath, JsonObject arguments)
    {
        string requestedMode = ReadColorAccessibilityText(arguments, "mode") ?? ColorVisionMode.Protanopia;
        string mode = ColorVisionMode.Normalize(requestedMode);
        double severity = ReadColorAccessibilityNumber(arguments, "severity", ColorBlindnessSimulationLibrary.DefaultSeverity);
        if (!double.IsFinite(severity) || severity is < ColorBlindnessSimulationLibrary.MinimumSeverity
            or > ColorBlindnessSimulationLibrary.MaximumSeverity)
            throw new ArgumentException("severity must be a finite number from 0 through 1.");
        Guid layerId = ReadColorAccessibilityGuid(arguments, "layerId");
        bool save = ReadColorAccessibilityFlag(arguments, "save", true);

        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
        // Capture the package before reading it: a writer racing this call makes the save refuse rather
        // than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var document = new EditorDocument(snapshot);
        var preview = ColorBlindnessSimulationLibrary.CreateSimulationPreviewLayer(document, layerId, mode, severity);
        if (preview is null)
        {
            return ColorAccessibilityResult(new JsonObject
            {
                ["tool"] = ColorAccessibilityToolName,
                ["operation"] = "simulate_layer",
                ["projectPath"] = projectPath,
                ["created"] = false,
                ["sourceLayerId"] = ProjectValidator.Uuid(layerId),
                ["mode"] = mode,
                ["severity"] = Math.Round(severity, 3),
                ["saved"] = false,
                ["reason"] = "The layer is missing, is a folder or adjustment, has no decoded pixels, or the document budget or layer "
                    + "limit refuses one more surface. Nothing was changed.",
            });
        }

        var applied = document.Snapshot;
        ProjectValidator.Validate(applied.Manifest);
        if (save)
        {
            // Everything already in the package still holds these bytes; only the preview's new PNG is
            // encoded on the way out.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(applied, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        return ColorAccessibilityResult(new JsonObject
        {
            ["tool"] = ColorAccessibilityToolName,
            ["operation"] = "simulate_layer",
            ["projectPath"] = projectPath,
            ["created"] = true,
            ["sourceLayerId"] = ProjectValidator.Uuid(preview.SourceLayerId),
            ["layerId"] = ProjectValidator.Uuid(preview.LayerId),
            ["layerName"] = preview.LayerName,
            ["mode"] = preview.Mode,
            ["severity"] = Math.Round(preview.Severity, 3),
            ["width"] = preview.Width,
            ["height"] = preview.Height,
            ["pixelCount"] = (long)preview.Width * preview.Height,
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. The preview layer's PNG was encoded; every other asset was left "
                    + "as it was. Reopen the project in the editor if it is open with unsaved changes."
                : "Dry run: the preview layer was added and the manifest validated, but nothing was written.",
        });
    }

    /// <summary>Reads and validates a package, refusing anything that is not a Compositor project.</summary>
    private static async Task<ProjectSnapshot> LoadColorAccessibilityProjectAsync(string projectPath)
    {
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
        return await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
    }

    private static JsonObject ColorAccessibilityResult(JsonObject payload) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString() }),
    };

    /// <summary>The fallback plate as the caller spelled it, or null to let the library use white.</summary>
    private static ColorRgba? ReadColorAccessibilityBackground(JsonObject arguments)
    {
        if (arguments["fallbackBackground"] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return ParseColorAccessibilityHex(text, "fallbackBackground");
        throw new ArgumentException("fallbackBackground must be a #RRGGBB or #RRGGBBAA string.");
    }

    /// <summary>Parses an RGB or RGBA hex color; alpha defaults to opaque.</summary>
    private static ColorRgba ParseColorAccessibilityHex(string text, string name)
    {
        string hex = text.Trim();
        if (hex.StartsWith('#')) hex = hex[1..];
        if (hex.Length is not (6 or 8) || !hex.All(char.IsAsciiHexDigit))
            throw new ArgumentException($"{name} must be #RRGGBB or #RRGGBBAA, not '{text}'.", name);
        int Red() => Convert.ToInt32(hex[..2], 16);
        int Green() => Convert.ToInt32(hex.Substring(2, 2), 16);
        int Blue() => Convert.ToInt32(hex.Substring(4, 2), 16);
        int alpha = hex.Length == 8 ? Convert.ToInt32(hex.Substring(6, 2), 16) : 255;
        return new ColorRgba(Red() / 255.0, Green() / 255.0, Blue() / 255.0, alpha / 255.0);
    }

    /// <summary>An opaque color as uppercase <c>#RRGGBB</c> for a tool reply.</summary>
    private static string ColorAccessibilityHex(ColorRgba color) => "#"
        + ByteOf(color.Red).ToString("X2", CultureInfo.InvariantCulture)
        + ByteOf(color.Green).ToString("X2", CultureInfo.InvariantCulture)
        + ByteOf(color.Blue).ToString("X2", CultureInfo.InvariantCulture);

    private static byte ByteOf(double channel) =>
        (byte)Math.Clamp((int)Math.Round(Math.Clamp(channel, 0, 1) * 255, MidpointRounding.AwayFromZero), 0, 255);

    private static string? ReadColorAccessibilityText(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static double ReadColorAccessibilityNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number)) return number;
        throw new ArgumentException($"'{name}' must be a number.");
    }

    private static bool ReadColorAccessibilityFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    private static Guid ReadColorAccessibilityGuid(JsonObject arguments, string name)
    {
        string text = ReadColorAccessibilityText(arguments, name)
            ?? throw new ArgumentException($"Pass {name}: the source layer UUID from get_project_state.");
        if (!Guid.TryParse(text, out var id)) throw new ArgumentException($"'{name}' must be a layer UUID, not '{text}'.");
        return id;
    }
}
