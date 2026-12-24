using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_color_histogram</c> tool: a compact, agent-facing view of
/// <see cref="ColorHistogramAnalyzer"/> — the RGB and luma histograms of one rendered frame, the
/// crushed-black, blown-highlight, dynamic-range and saturation numbers drawn from them, the
/// exposure verdict and its recommendations, and the one-call automatic correction.
/// <para>
/// This is a local library call rather than a live-editor command, like <c>editor_extract_palette</c>
/// and <c>editor_apply_film_lut</c>: it acts on the document the package tools already have open and
/// never needs the app running. The tool body is pure argument handling and dispatch — it never
/// touches the file system — which is what lets the host keep the same load, validate, digest-guarded
/// save sequence the other local tools use. <c>analyze</c> writes nothing. <c>auto_fix</c> publishes
/// at most one Exposure and one Levels adjustment layer as exactly one Undo, never edits pixels, and
/// the committed manifest passes <see cref="ProjectValidator.Validate"/> with zero errors.
/// </para>
/// <para>
/// The reply deliberately carries statistics instead of the 1,024 raw counts: the four histograms
/// are summarized by their mean, clipping shares, range, saturation and recommendation, and
/// <c>includeBins</c> can add a 16-bin overview of each row when a client wants the shape as well as
/// the numbers. Registering it takes two edits in <c>Program.cs</c>, alongside the other local
/// tools:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.ColorHistogramTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsColorHistogramTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallColorHistogramAsync(document, arguments);
///     ProjectValidator.Validate(document.Snapshot.Manifest);
///     await SaveAsync(document.Snapshot);
///     return answer;
/// }
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The name this tool is advertised, dispatched and reported under.</summary>
    public const string ColorHistogramToolName = "editor_color_histogram";

    /// <summary>Analyze the frame and report the measurements and advice, without writing anything.</summary>
    public const string ColorHistogramAnalyzeOperation = "analyze";

    /// <summary>Analyze the frame and publish the recommended correction as one Undo.</summary>
    public const string ColorHistogramAutoFixOperation = "auto_fix";

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> ColorHistogramTools()
    {
        yield return new JsonObject
        {
            ["name"] = ColorHistogramToolName,
            ["description"] = "Measure the color and exposure of one frame of the project opened with open_project: 256-bin "
                + "red, green, blue and Rec. 709 luma histograms, mean luma, the share of crushed-black and blown-highlight "
                + "pixels, dynamic range in stops, mean HSV saturation, and a stable exposure verdict (empty, underexposed, "
                + "overexposed, clipped or balanced). The reply is a compact statistics object instead of 1,024 raw counts; "
                + "includeBins adds a 16-bin overview of each row. Recommendations come as exposure stops rounded to a third of "
                + "a stop and a signed contrast fraction of the tonal span. operation=analyze changes nothing. operation=auto_fix "
                + "publishes the recommended Exposure and Levels adjustment layers as exactly one Undo, never edits pixels, and "
                + "refuses to write when the frame is already balanced; pass targetLayerId to anchor the grade to a layer, and an "
                + "existing Exposure or Levels target is updated in place instead of duplicated. Each call re-renders the frame "
                + "through the compositor at maxAnalysisWidth or less, so a 4K project is never composited at full size just to "
                + "be measured. No running editor, upload or cloud request is needed.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(ColorHistogramAnalyzeOperation, ColorHistogramAutoFixOperation),
                        ["description"] = "analyze measures the frame only; auto_fix measures it and publishes the recommended "
                            + "adjustment layers as one Undo. auto_fix refuses to write when no correction is recommended.",
                    },
                    ["frame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "Zero-based frame to render and analyze. A document without a timeline is a still, "
                            + "so frame 0 is the only meaningful value.",
                    },
                    ["maxAnalysisWidth"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = ColorHistogramAnalyzer.MinimumAnalysisWidth,
                        ["maximum"] = ColorHistogramAnalyzer.MaximumAnalysisWidth,
                        ["default"] = ColorHistogramAnalyzer.DefaultAnalysisWidth,
                        ["description"] = "Largest analyzed width in pixels, "
                            + ColorHistogramAnalyzer.MinimumAnalysisWidth + "-"
                            + ColorHistogramAnalyzer.MaximumAnalysisWidth + ". The compositor renders at the reduced scale "
                            + "directly; the default " + ColorHistogramAnalyzer.DefaultAnalysisWidth + " keeps a frame analysis "
                            + "fast on a 4K project.",
                    },
                    ["includeBins"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = false,
                        ["description"] = "Also return a folded overview of each histogram row. Off by default so the reply stays "
                            + "compact.",
                    },
                    ["binGroups"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1, ["maximum"] = ColorHistogramReport.BinCount,
                        ["default"] = ColorHistogramReport.DefaultOverviewBinCount,
                        ["description"] = "When includeBins is true, how many buckets to fold each 256-bin row into, 1-"
                            + ColorHistogramReport.BinCount + ". Default "
                            + ColorHistogramReport.DefaultOverviewBinCount + ".",
                    },
                    ["targetLayerId"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "auto_fix only: layer UUID to anchor the correction to. The new adjustment layers land "
                            + "above it, inside its folder, so a shot-local fix stays in its shot. When the target is itself an "
                            + "Exposure or Levels adjustment, that layer is updated in place instead of duplicated.",
                    },
                },
                ["required"] = new JsonArray("operation"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsColorHistogramTool(string name) => name == ColorHistogramToolName;

    /// <summary>
    /// Analyzes — and for <c>auto_fix</c>, corrects — one frame of <paramref name="document"/> and
    /// answers with the MCP result envelope. It edits the in-memory document only: the caller
    /// validates and saves the snapshot, which is what keeps this file free of file-system state.
    /// Throws <see cref="ArgumentException"/> — which the server reports as <c>-32602 Invalid
    /// params</c> — for an unknown operation, a malformed UUID or a missing target layer, so a
    /// client learns what to fix.
    /// </summary>
    public static Task<JsonObject> CallColorHistogramAsync(EditorDocument document, JsonObject arguments) =>
        Task.FromResult(ColorHistogramTextResult(ApplyColorHistogram(document, arguments).ToJsonString()));

    /// <summary>
    /// The tool body: validates the arguments, dispatches to <see cref="ColorHistogramAnalyzer"/> and
    /// describes what was measured and written. It edits only the in-memory document; the caller owns
    /// validating and saving the snapshot the same way the other local tools do.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> or <paramref name="arguments"/> is null.</exception>
    /// <exception cref="ArgumentException">The operation is unknown or an argument is not usable.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The frame or analysis width is outside its range.</exception>
    public static JsonObject ApplyColorHistogram(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string operation = ReadColorHistogramString(arguments, "operation") ?? ColorHistogramAnalyzeOperation;
        if (operation is not (ColorHistogramAnalyzeOperation or ColorHistogramAutoFixOperation))
            throw new ArgumentException($"operation must be '{ColorHistogramAnalyzeOperation}' or "
                + $"'{ColorHistogramAutoFixOperation}'.");
        int frame = ReadColorHistogramInteger(arguments, "frame", 0);
        int maxAnalysisWidth = ReadColorHistogramInteger(arguments, "maxAnalysisWidth",
            ColorHistogramAnalyzer.DefaultAnalysisWidth);
        Guid? target = arguments["targetLayerId"] is null ? null : ReadColorHistogramGuid(arguments);
        if (target is not null && operation == ColorHistogramAnalyzeOperation)
            throw new ArgumentException("targetLayerId is only meaningful with operation=auto_fix.");

        var report = ColorHistogramAnalyzer.AnalyzeFrame(document, frame, maxAnalysisWidth);
        var reply = new JsonObject
        {
            ["tool"] = ColorHistogramToolName,
            ["operation"] = operation,
            ["frame"] = frame,
        };
        if (operation == ColorHistogramAnalyzeOperation)
        {
            reply["analysis"] = ColorHistogramAnalysisNode(report);
            if (arguments["includeBins"] is not null && ReadColorHistogramBoolean(arguments, "includeBins", false))
                reply["bins"] = ColorHistogramBinsNode(report,
                    ReadColorHistogramInteger(arguments, "binGroups", ColorHistogramReport.DefaultOverviewBinCount));
            reply["note"] = "analyze changes nothing. auto_fix publishes the recommended Exposure and Levels layers as one "
                + "Undo; save the project to keep them.";
            return reply;
        }

        var beforeIds = document.Snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
        var targetKind = target is { } id
            ? document.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == id)?.Adjustment?.Kind
            : null;
        bool changed = ColorHistogramAnalyzer.ApplyAutoExposureFix(document, frame, maxAnalysisWidth, target);
        if (changed) ProjectValidator.Validate(document.Snapshot.Manifest);
        var created = changed
            ? document.Snapshot.Manifest.Layers.Where(layer => !beforeIds.Contains(layer.Id))
                .Select(ColorHistogramLayerNode).ToArray()
            : [];
        var createdNodes = new JsonArray(created.Select(node => (JsonNode?)node).ToArray());
        JsonObject? modified = null;
        if (changed && target is { } targetId
            && document.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == targetId) is { } updated
            && targetKind is AdjustmentKind.Exposure or AdjustmentKind.Levels)
        {
            modified = ColorHistogramLayerNode(updated);
        }

        reply["changed"] = changed;
        reply["before"] = ColorHistogramAnalysisNode(report);
        reply["targetLayerId"] = target is { } guid ? ProjectValidator.Uuid(guid) : null;
        reply["createdLayers"] = createdNodes;
        reply["modifiedLayer"] = modified;
        if (changed)
        {
            reply["after"] = ColorHistogramAnalysisNode(
                ColorHistogramAnalyzer.AnalyzeFrame(document, frame, maxAnalysisWidth));
            reply["note"] = "One Undo removes the whole correction. The layers are native Exposure and Levels adjustments, so "
                + "they stay editable and round-trip through save. Save the project to keep them.";
        }
        else
        {
            reply["note"] = "The frame is already inside the recommended exposure and contrast bands, so nothing was written.";
        }
        return reply;
    }

    /// <summary>The measurements of one frame as the compact JSON an agent can act on.</summary>
    private static JsonObject ColorHistogramAnalysisNode(ColorHistogramReport report) => new()
    {
        ["width"] = report.Width,
        ["height"] = report.Height,
        ["pixels"] = report.PixelCount,
        ["meanLuma"] = ColorHistogramRounded(report.MeanLuma, 4),
        ["crushedBlackPercent"] = ColorHistogramRounded(report.CrushedBlackPercent, 2),
        ["blownHighlightPercent"] = ColorHistogramRounded(report.BlownHighlightPercent, 2),
        ["dynamicRange"] = ColorHistogramRounded(report.DynamicRange, 3),
        ["meanSaturation"] = ColorHistogramRounded(report.MeanSaturation, 4),
        ["exposureVerdict"] = report.ExposureVerdict,
        ["recommendedExposureDelta"] = ColorHistogramRounded(report.RecommendedExposureDelta, 3),
        ["recommendedContrastDelta"] = ColorHistogramRounded(report.RecommendedContrastDelta, 3),
        ["blackPoint"] = report.BlackPoint,
        ["whitePoint"] = report.WhitePoint,
        ["needsCorrection"] = report.NeedsCorrection,
    };

    /// <summary>The four histogram rows folded into a few equal buckets, in RGB and luma order.</summary>
    private static JsonObject ColorHistogramBinsNode(ColorHistogramReport report, int groups)
    {
        if (groups is < 1 or > ColorHistogramReport.BinCount)
            throw new ArgumentException($"binGroups must be from 1 to {ColorHistogramReport.BinCount}.");
        return new JsonObject
        {
            ["groups"] = groups,
            ["red"] = ColorHistogramCounts(ColorHistogramReport.Collapse(report.RedBins, groups)),
            ["green"] = ColorHistogramCounts(ColorHistogramReport.Collapse(report.GreenBins, groups)),
            ["blue"] = ColorHistogramCounts(ColorHistogramReport.Collapse(report.BlueBins, groups)),
            ["luma"] = ColorHistogramCounts(ColorHistogramReport.Collapse(report.LumaBins, groups)),
        };
    }

    /// <summary>One layer of interest: its identity, its adjustment kind and the settings a fix wrote.</summary>
    private static JsonObject ColorHistogramLayerNode(ProjectLayerRecord layer)
    {
        var node = new JsonObject
        {
            ["layerId"] = ProjectValidator.Uuid(layer.Id),
            ["name"] = layer.Name,
            ["kind"] = layer.Adjustment is { } adjustment
                ? RawEnumText.Resolve<AdjustmentKind>(Enum.GetName(adjustment.Kind)!)
                : "pixel",
        };
        if (layer.Adjustment is { } settings)
        {
            if (settings.Kind == AdjustmentKind.Exposure)
                node["exposure"] = ColorHistogramRounded((settings.ExposureSettings ?? new ExposureSettings()).Exposure, 3);
            if (settings.Kind == AdjustmentKind.Levels)
            {
                var range = settings.Levels.Ranges.Count > 0 ? settings.Levels.Ranges[0] : new LevelRange();
                node["black"] = ColorHistogramRounded(range.Black, 3);
                node["white"] = ColorHistogramRounded(range.White, 3);
                node["gamma"] = ColorHistogramRounded(range.Gamma, 3);
            }
        }
        return node;
    }

    private static JsonArray ColorHistogramCounts(int[] counts) =>
        new(counts.Select(count => (JsonNode?)JsonValue.Create(count)).ToArray());

    private static JsonValue ColorHistogramRounded(double value, int digits) =>
        JsonValue.Create(Math.Round(value, digits, MidpointRounding.AwayFromZero));

    private static JsonObject ColorHistogramTextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    private static string? ReadColorHistogramString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text)) return text;
        throw new ArgumentException($"'{name}' must be a non-empty string.");
    }

    private static bool ReadColorHistogramBoolean(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    private static int ReadColorHistogramInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 3.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && Math.Abs(number - Math.Round(number)) < 1e-9)
                return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static Guid ReadColorHistogramGuid(JsonObject arguments)
    {
        if (arguments["targetLayerId"] is JsonValue value && value.TryGetValue(out string? text) && Guid.TryParse(text, out var id))
            return id;
        throw new ArgumentException("'targetLayerId' must be a layer UUID.");
    }
}
