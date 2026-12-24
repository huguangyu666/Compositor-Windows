using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_layer_proxy</c> tool: the offline editing proxies behind one MCP surface, so an agent can
/// turn a document full of 4K and 8K plates into something that animates and exports quickly without moving
/// a single layer on the canvas.
/// <para>
/// <c>audit</c> measures every raster layer larger than the threshold and reports what each holds, what a
/// downscale would leave and how many decoded bytes a pass would reclaim, changing nothing.
/// <c>generate</c> proxies one layer, and <c>generate_large</c> proxies every layer above the threshold in
/// one call. Both publish exactly one Undo step over the whole call, so a single undo restores every raster
/// the call replaced.
/// </para>
/// <para>
/// Nothing is reframed: the layer's placement box is left exactly as it was, which is the scale
/// compensation that keeps its share of the canvas unchanged — the layer simply covers the same box with
/// fewer pixels, so <c>canvasScaleFactor</c> reports how many document pixels one proxy pixel now covers.
/// Nothing is renamed either: the format pins each layer's raster to <c>&lt;layer UUID&gt;.png</c>, so a
/// proxy replaces that asset and the next save writes the smaller PNG under the same name. The reply reports
/// the measured bytes before and after, and a refusal (a small raster, a locked layer, an open text draft)
/// leaves the document and its history untouched.
/// </para>
/// <para>
/// Like <c>editor_asset_cleanup</c> and <c>editor_chroma_key</c>, this is a local library call rather than a
/// live-editor command: the tool body is pure argument handling and dispatch over the document it is handed,
/// and the caller keeps the usual validate-then-save sequence. Registering it takes two edits in
/// <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.LayerProxyTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe and
/// // would otherwise report an unknown live tool:
/// if (EditorTools.IsLayerProxyTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallLayerProxyAsync(document, arguments);
///     ProjectValidator.Validate(document.Snapshot.Manifest);
///     if (answer["applied"]?.GetValue&lt;bool&gt;() == true) await SaveAsync(document.Snapshot);
///     return answer;
/// }
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The name this tool is advertised, dispatched and reported under.</summary>
    public const string LayerProxyToolName = "editor_layer_proxy";

    private const string LayerProxyAuditOperation = "audit";
    private const string LayerProxyGenerateOperation = "generate";
    private const string LayerProxyGenerateLargeOperation = "generate_large";

    private static readonly string[] LayerProxyOperations =
        [LayerProxyAuditOperation, LayerProxyGenerateOperation, LayerProxyGenerateLargeOperation];

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> LayerProxyTools()
    {
        yield return new JsonObject
        {
            ["name"] = LayerProxyToolName,
            ["description"] = "Generate lightweight editing proxies for large raster layers in one call, without reframing anything. "
                + "audit measures every raster layer whose longest side exceeds widthThresholdPx (default 1920) and reports what it holds, "
                + "what a downscale would leave and how many decoded bytes a pass would reclaim, changing nothing. "
                + "generate proxies one layer named by layerId, and generate_large proxies every layer above the threshold, both as one "
                + "Undo step over the whole call. scaleFactor (default 0.5, so 50%; pass 0.25 for 25%) is the width and height fraction kept, "
                + "rounded half away from zero and never below minDimensionPx (default 64) or above the raster's own size, so a layer that is "
                + "already small is refused rather than recompressed. The proxy is the exact area average of the source pixels, so a 4K plate "
                + "reduced to 25% comes back clean instead of aliased, and the pixels stay premultiplied so a transparency edge keeps its "
                + "coverage and never picks up a dark fringe. "
                + "Nothing on the canvas moves: the layer keeps its id, name, placement box, mask, effects and keyframes, so it still covers the "
                + "same rectangle, and canvasScaleFactor reports how many document pixels one proxy pixel now covers (2 for a 50% proxy). The "
                + "format pins each layer's raster to <layer UUID>.png, so the proxy replaces that asset and the next save writes the smaller PNG "
                + "under the same name. A folder, an adjustment, editable text, a shape, a web scene, a layer with no stored raster, a layer locked "
                + "against pixel or transparency edits, an open text draft and a stale document are all refused with applied:false and no history "
                + "step. This tool never saves the project itself.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(LayerProxyOperations.Select(operation => (JsonNode?)JsonValue.Create(operation)).ToArray()),
                        ["description"] = "audit measures the large rasters and changes nothing. generate proxies one layer named by layerId. "
                            + "generate_large proxies every layer above widthThresholdPx.",
                    },
                    ["layerId"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "generate only: the UUID of the raster layer to proxy, from editor_state or get_project_state.",
                    },
                    ["scaleFactor"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["default"] = LayerProxyAndDownscaleLibrary.DefaultScaleFactor,
                        ["description"] = "The width and height fraction a proxy keeps, greater than 0 and less than 1. Defaults to 0.5 (50%); "
                            + "pass 0.25 for 25%.",
                    },
                    ["minDimensionPx"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["default"] = LayerProxyAndDownscaleLibrary.DefaultMinDimensionPx,
                        ["description"] = "generate only: the smallest side a proxy may reach, in pixels. Defaults to 64.",
                    },
                    ["widthThresholdPx"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["default"] = LayerProxyAndDownscaleLibrary.DefaultWidthThresholdPx,
                        ["description"] = "audit and generate_large: the longest side, in pixels, a raster must exceed to be measured or "
                            + "proxied. Defaults to 1920.",
                    },
                },
                ["required"] = new JsonArray((JsonNode?)JsonValue.Create("operation")),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = true, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsLayerProxyTool(string name) => name == LayerProxyToolName;

    /// <summary>
    /// Runs one <c>editor_layer_proxy</c> call against <paramref name="document"/> and answers with the MCP
    /// result envelope. It edits the in-memory document only: the caller validates the manifest and saves the
    /// snapshot when the reply says the call applied, which is what keeps this file free of file-system state.
    /// Throws <see cref="ArgumentException"/> — which the server reports as <c>-32602 Invalid params</c> — for a
    /// missing or unknown operation, a malformed layer id or a number that is not one, so a client learns what
    /// to fix.
    /// </summary>
    public static Task<JsonObject> CallLayerProxyAsync(EditorDocument document, JsonObject arguments) =>
        Task.FromResult(LayerProxyContent(ApplyLayerProxy(document, arguments).ToJsonString()));

    /// <summary>
    /// The tool body: validates the arguments, dispatches to <see cref="LayerProxyAndDownscaleLibrary"/> and
    /// describes what was measured or taken. A refusal is reported in the reply rather than thrown, because a
    /// document with no large layer in it is an answer, not a bad request.
    /// </summary>
    /// <exception cref="ArgumentException">The operation is missing or unknown, or an argument is not the name,
    /// number or boolean its field needs.</exception>
    public static JsonObject ApplyLayerProxy(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string operation = ReadLayerProxyText(arguments, "operation")
            ?? throw new ArgumentException("Pass an operation: " + string.Join(", ", LayerProxyOperations) + ".");
        if (!LayerProxyOperations.Contains(operation, StringComparer.Ordinal))
        {
            throw new ArgumentException($"'{operation}' is not a layer proxy operation; use "
                + string.Join(", ", LayerProxyOperations) + ".");
        }

        double scaleFactor = ReadLayerProxyNumber(arguments, "scaleFactor", LayerProxyAndDownscaleLibrary.DefaultScaleFactor);
        int minDimensionPx = ReadLayerProxyInteger(arguments, "minDimensionPx", LayerProxyAndDownscaleLibrary.DefaultMinDimensionPx);
        int widthThresholdPx = ReadLayerProxyInteger(arguments, "widthThresholdPx",
            LayerProxyAndDownscaleLibrary.DefaultWidthThresholdPx);
        if (operation == LayerProxyAuditOperation) return LayerProxyAuditReply(document, widthThresholdPx, scaleFactor);
        if (operation == LayerProxyGenerateOperation)
        {
            Guid layerId = ReadLayerProxyGuid(arguments, "layerId")
                ?? throw new ArgumentException("'layerId' is required for generate: the raster layer to proxy.");
            return LayerProxyGenerateReply(document, layerId, scaleFactor, minDimensionPx, widthThresholdPx);
        }
        return LayerProxyBatchReply(document, widthThresholdPx, scaleFactor);
    }

    /// <summary>The <c>audit</c> reply: the measurements, the candidates and what a pass would reclaim.</summary>
    private static JsonObject LayerProxyAuditReply(EditorDocument document, int widthThresholdPx, double scaleFactor)
    {
        var audit = LayerProxyAndDownscaleLibrary.AuditLayers(document.Snapshot, widthThresholdPx, scaleFactor);
        var reply = LayerProxyMeasurementJson(audit);
        reply["tool"] = LayerProxyToolName;
        reply["operation"] = LayerProxyAuditOperation;
        reply["summary"] = LayerProxyAuditSummary(audit);
        reply["note"] = "Read only: no raster, layer or history step was touched, and nothing was saved.";
        return reply;
    }

    /// <summary>The <c>generate</c> reply: what one layer kept, followed by a fresh audit of the document.</summary>
    private static JsonObject LayerProxyGenerateReply(EditorDocument document, Guid layerId, double scaleFactor,
        int minDimensionPx, int widthThresholdPx)
    {
        var result = LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, layerId, scaleFactor, minDimensionPx);
        var after = LayerProxyAndDownscaleLibrary.AuditLayers(document.Snapshot, widthThresholdPx, scaleFactor);
        var layer = result.Layer;
        return new JsonObject
        {
            ["tool"] = LayerProxyToolName,
            ["operation"] = LayerProxyGenerateOperation,
            ["applied"] = result.Applied,
            ["layerId"] = ProjectValidator.Uuid(layer.LayerId),
            ["layerName"] = layer.LayerName,
            ["readiness"] = LayerProxyReadinessText(layer.Readiness),
            ["sourceWidth"] = layer.SourceWidth,
            ["sourceHeight"] = layer.SourceHeight,
            ["proxyWidth"] = layer.ProxyWidth,
            ["proxyHeight"] = layer.ProxyHeight,
            ["sourceBytes"] = layer.SourceBytes,
            ["proxyBytes"] = layer.ProxyBytes,
            ["savedBytes"] = result.SavedBytes,
            ["savedShare"] = JsonValue.Create(layer.SourceBytes < 1 ? 0 : (double)result.SavedBytes / layer.SourceBytes),
            ["placementWidth"] = JsonValue.Create(result.PlacementWidth),
            ["placementHeight"] = JsonValue.Create(result.PlacementHeight),
            ["canvasScaleFactor"] = JsonValue.Create(result.CanvasScaleFactor),
            ["note"] = result.Note,
            ["summary"] = result.Applied
                ? $"{layer.LayerName} now covers the same canvas box with a {layer.ProxyWidth} × {layer.ProxyHeight} proxy instead of a "
                    + $"{layer.SourceWidth} × {layer.SourceHeight} raster, reclaiming {result.SavedBytes} byte(s) in one Undo step; "
                    + $"{after.EligibleCount} layer(s) above {widthThresholdPx} pixel(s) remain to proxy."
                : $"Nothing was proxied: {result.Note}",
            ["after"] = LayerProxyMeasurementJson(after),
        };
    }

    /// <summary>The <c>generate_large</c> reply: the layers the pass shrank, followed by a fresh audit.</summary>
    private static JsonObject LayerProxyBatchReply(EditorDocument document, int widthThresholdPx, double scaleFactor)
    {
        var result = LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers(document, widthThresholdPx, scaleFactor);
        var after = LayerProxyAndDownscaleLibrary.AuditLayers(document.Snapshot, widthThresholdPx, scaleFactor);
        return new JsonObject
        {
            ["tool"] = LayerProxyToolName,
            ["operation"] = LayerProxyGenerateLargeOperation,
            ["applied"] = result.Applied,
            ["widthThresholdPx"] = result.WidthThresholdPx,
            ["scaleFactor"] = JsonValue.Create(result.ScaleFactor),
            ["layerCount"] = result.LayerCount,
            ["sourceBytes"] = result.SourceBytes,
            ["proxyBytes"] = result.ProxyBytes,
            ["savedBytes"] = result.SavedBytes,
            ["savedShare"] = JsonValue.Create(result.SourceBytes < 1 ? 0 : (double)result.SavedBytes / result.SourceBytes),
            ["layers"] = new JsonArray(result.Proxied.Select(LayerProxyCandidateJson).ToArray<JsonNode?>()),
            ["note"] = result.Note,
            ["summary"] = result.Applied
                ? $"Proxied {result.LayerCount} layer(s) above {widthThresholdPx} pixel(s): {result.SourceBytes} byte(s) of decoded raster "
                    + $"became {result.ProxyBytes}, reclaiming {result.SavedBytes} byte(s) in one Undo step. Every placement is untouched, so "
                    + $"the canvas is unchanged; {after.EligibleCount} layer(s) above the threshold remain."
                : $"Nothing was proxied: {result.Note}",
            ["after"] = LayerProxyMeasurementJson(after),
        };
    }

    /// <summary>The measurements every reply carries, whether or not anything was changed.</summary>
    private static JsonObject LayerProxyMeasurementJson(LayerProxyAudit audit) => new()
    {
        ["widthThresholdPx"] = audit.WidthThresholdPx,
        ["scaleFactor"] = JsonValue.Create(audit.ScaleFactor),
        ["candidateCount"] = audit.Candidates.Count,
        ["eligibleCount"] = audit.EligibleCount,
        ["sourceBytes"] = audit.SourceBytes,
        ["proxyBytes"] = audit.ProxyBytes,
        ["potentialSavingsBytes"] = audit.PotentialSavingsBytes,
        ["clean"] = audit.IsClean,
        ["candidates"] = new JsonArray(audit.Candidates.Select(LayerProxyCandidateJson).ToArray<JsonNode?>()),
    };

    private static JsonObject LayerProxyCandidateJson(LayerProxyCandidate layer) => new()
    {
        ["layerId"] = ProjectValidator.Uuid(layer.LayerId),
        ["layerName"] = layer.LayerName,
        ["readiness"] = LayerProxyReadinessText(layer.Readiness),
        ["eligible"] = layer.IsEligible,
        ["sourceWidth"] = layer.SourceWidth,
        ["sourceHeight"] = layer.SourceHeight,
        ["proxyWidth"] = layer.ProxyWidth,
        ["proxyHeight"] = layer.ProxyHeight,
        ["sourceBytes"] = layer.SourceBytes,
        ["proxyBytes"] = layer.ProxyBytes,
        ["savedBytes"] = layer.SavedBytes,
        ["rasterScaleFactor"] = JsonValue.Create(layer.RasterScaleFactor),
        ["reason"] = layer.Reason,
    };

    /// <summary>The one-paragraph reading of an audit, for a client that shows prose rather than JSON.</summary>
    private static string LayerProxyAuditSummary(LayerProxyAudit audit)
    {
        if (audit.Candidates.Count == 0)
        {
            return $"No raster layer in the document has a side longer than {audit.WidthThresholdPx} pixel(s), so a proxy pass would "
                + "reclaim nothing.";
        }
        string head = $"{audit.Candidates.Count} raster layer(s) hold {audit.SourceBytes} byte(s) decoded above "
            + $"{audit.WidthThresholdPx} pixel(s).";
        if (audit.IsClean)
        {
            return head + $" At {audit.ScaleFactor * 100:0}% every one of them would land at or under the pixel floor, so a pass has "
                + "nothing to take.";
        }
        return head + $" Proxying {audit.EligibleCount} of them at {audit.ScaleFactor * 100:0}% would leave {audit.ProxyBytes} byte(s) "
            + $"and reclaim {audit.PotentialSavingsBytes} byte(s) in one Undo step, moving nothing on the canvas.";
    }

    private static string LayerProxyReadinessText(LayerProxyReadiness readiness) => readiness switch
    {
        LayerProxyReadiness.Eligible => "eligible",
        LayerProxyReadiness.UnderThreshold => "under-threshold",
        LayerProxyReadiness.AtTheFloor => "at-the-floor",
        _ => "not-a-raster",
    };

    private static JsonObject LayerProxyContent(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    private static string? ReadLayerProxyText(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static Guid? ReadLayerProxyGuid(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text) && Guid.TryParse(text, out var id)) return id;
        throw new ArgumentException($"'{name}' must be a layer UUID.");
    }

    private static double ReadLayerProxyNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.Number)
        {
            double number = value.GetValue<double>();
            if (double.IsFinite(number)) return number;
        }
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static int ReadLayerProxyInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out int number)) return number;
        throw new ArgumentException($"'{name}' must be an integer.");
    }
}
