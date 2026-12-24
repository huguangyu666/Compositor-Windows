using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_smart_crop</c> tool: the subject detector and composition framer of
/// <see cref="SmartCropAndRuleOfThirdsLibrary"/> behind one MCP surface, so an agent can find where a
/// raster layer's subject actually is and then place it on a rule-of-thirds intersection, a
/// golden-section power point or the centered hero position without moving pixels by hand.
/// <para>
/// Like <c>editor_layer_align</c> and <c>editor_smart_caption</c>, this is a local library call rather
/// than a live-editor command: it acts on the document the package tools already have open and never
/// needs the app running. <c>detect_bounds</c> is a pure read that measures the layer's decoded pixels
/// and changes nothing. <c>apply_framing</c> edits the in-memory document only, and every successful
/// call publishes exactly one undoable step; the host keeps its usual validate-and-save sequence.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the local library surfaces are grouped
/// under. Registering it takes two edits in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.SmartCropTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe:
/// if (EditorTools.IsSmartCropTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallSmartCropAsync(document, arguments);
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
    public const string SmartCropToolName = "editor_smart_crop";

    /// <summary>The two operations this tool answers for, in the order the schema lists them.</summary>
    private static readonly string[] SmartCropOperations = ["detect_bounds", "apply_framing"];

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> SmartCropTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = SmartCropToolName,
            ["description"] = "Measure a raster layer's effective subject and frame it on a classical composition point "
                + "in one atomic manifest write and one Undo, without touching pixels. detect_bounds scans the layer's "
                + "decoded raster and returns the exact inclusive subject box, its centroid, its pixel width and height, "
                + "its coverage ratio, and where that box and centroid sit on the canvas right now; a layer with "
                + "transparency is measured by its alpha matte, and a fully opaque layer by luminance salience against "
                + "the background sampled around its border. apply_framing measures the subject, scales the layer "
                + "uniformly so the subject box is targetHeightFraction of the canvas height (0.72 by default), and "
                + "translates it so the subject centroid lands exactly on the chosen composition point: center-hero "
                + "(the canvas center), rule-of-thirds-left or rule-of-thirds-right (the upper-left and upper-right "
                + "thirds intersections), or golden-left or golden-right (the upper golden-section power points). The "
                + "requested fraction is an upper bound: the scale is capped so the whole subject stays inside the "
                + "canvas at that anchor, and the reply reports the applied fraction and whether the cap engaged. "
                + "Rotation, flips and sampling are preserved; a linked mask placement follows and an independent mask "
                + "stays in document space. Refused with nothing written for an unknown layer, a folder, an adjustment "
                + "or blank layer, a raster with no subject at all, a rotated or flipped placement, a fraction outside "
                + "(0, 1], a position-locked layer, or a placement past the supported coordinate bounds. detect_bounds "
                + "writes nothing. Call get_project_state after apply_framing: the layer's transform changes. Save the "
                + "project to keep the framing.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(SmartCropOperations.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "detect_bounds: measure the subject and its current canvas placement without "
                            + "changing anything. apply_framing: scale and place the layer on the chosen composition point "
                            + "as one Undo.",
                    },
                    ["layerId"] = Field("string", "UUID of the raster layer to measure or frame. Groups, adjustments and "
                        + "blank layers have no raster and are refused. Read ids from get_project_state."),
                    ["compositionMode"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(SmartCropAndRuleOfThirdsLibrary.CompositionModes
                            .Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "apply_framing only: center-hero, rule-of-thirds-left, rule-of-thirds-right, "
                            + "golden-left or golden-right. Defaults to " + SmartCropAndRuleOfThirdsLibrary.DefaultCompositionMode + ".",
                    },
                    ["targetHeightFraction"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["exclusiveMinimum"] = 0,
                        ["maximum"] = 1,
                        ["description"] = "apply_framing only: the share of the canvas height the subject should occupy, "
                            + "greater than 0 and at most 1; the safe-fit cap may reduce it. Defaults to "
                            + SmartCropAndRuleOfThirdsLibrary.DefaultTargetHeightFraction + ".",
                    },
                },
                ["required"] = new JsonArray("operation", "layerId"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsSmartCropTool(string name) => string.Equals(name, SmartCropToolName, StringComparison.Ordinal);

    /// <summary>
    /// Runs one detection or framing gesture against <paramref name="document"/> and answers with the
    /// MCP result envelope. It edits the in-memory document only: the caller validates and saves the
    /// snapshot. Throws <see cref="ArgumentException"/> — reported by the server as
    /// <c>-32602 Invalid params</c> — for a malformed argument or a request the library refuses.
    /// </summary>
    public static Task<JsonObject> CallSmartCropAsync(EditorDocument document, JsonObject arguments) =>
        Task.FromResult(SmartCropTextResult(ApplySmartCrop(document, arguments).ToJsonString()));

    /// <summary>
    /// The tool body: validates the arguments, dispatches to
    /// <see cref="SmartCropAndRuleOfThirdsLibrary"/> and describes what was measured or written.
    /// </summary>
    /// <exception cref="ArgumentException">The operation is unknown, the layer has no raster, or the
    /// framing is refused.</exception>
    public static JsonObject ApplySmartCrop(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string operation = ReadSmartCropString(arguments, "operation")
            ?? throw new ArgumentException("Pass an operation: " + string.Join(", ", SmartCropOperations) + ".");
        if (!SmartCropOperations.Contains(operation, StringComparer.Ordinal))
            throw new ArgumentException($"'{operation}' is not a smart-crop operation; use " + string.Join(", ", SmartCropOperations) + ".");

        var (layer, surface) = ReadSmartCropTarget(document, arguments);
        return operation == "detect_bounds"
            ? DescribeBounds(layer, surface)
            : DescribeFraming(document, layer, arguments);
    }

    // ---- detection ----

    /// <summary>
    /// The read-only half: the measured subject plus the canvas rectangle its box currently occupies,
    /// so a client can see both the source pixels and the placement it is about to change.
    /// </summary>
    private static JsonObject DescribeBounds(ProjectLayerRecord layer, Surface surface)
    {
        var bounds = SmartCropAndRuleOfThirdsLibrary.DetectSubjectBounds(surface);
        var detail = new JsonObject
        {
            ["tool"] = SmartCropToolName,
            ["operation"] = "detect_bounds",
            ["layerId"] = ProjectValidator.Uuid(layer.Id),
            ["layerName"] = layer.Name,
            ["image"] = new JsonObject { ["width"] = surface.Width, ["height"] = surface.Height },
            ["subject"] = SubjectNode(bounds),
            ["empty"] = !bounds.HasSubject,
            ["note"] = bounds.HasSubject
                ? "Measured from the layer's decoded raster; nothing was written."
                : "No pixel passed the subject test (a fully transparent or an even opaque raster). Nothing was written.",
        };
        if (bounds.HasSubject)
        {
            var placement = layer.Transform;
            double ratioX = placement.Size.Width / surface.Width;
            double ratioY = placement.Size.Height / surface.Height;
            detail["documentBounds"] = new JsonObject
            {
                ["left"] = placement.Origin.X + bounds.MinX * ratioX,
                ["top"] = placement.Origin.Y + bounds.MinY * ratioY,
                ["right"] = placement.Origin.X + (bounds.MaxX + 1) * ratioX,
                ["bottom"] = placement.Origin.Y + (bounds.MaxY + 1) * ratioY,
                ["centerX"] = placement.Origin.X + bounds.CenterX * ratioX,
                ["centerY"] = placement.Origin.Y + bounds.CenterY * ratioY,
            };
        }
        return detail;
    }

    // ---- framing ----

    /// <summary>
    /// The editing half. The library owns the placement math and the single undo step; this method
    /// only reads the optional mode and fraction and turns the result into the reply a client reads.
    /// </summary>
    private static JsonObject DescribeFraming(EditorDocument document, ProjectLayerRecord layer, JsonObject arguments)
    {
        string mode = SmartCropAndRuleOfThirdsLibrary.DefaultCompositionMode;
        if (arguments["compositionMode"] is { } modeNode)
        {
            mode = ReadSmartCropString(arguments, "compositionMode")!;
            if (!SmartCropAndRuleOfThirdsLibrary.TryParseCompositionMode(mode, out mode))
                throw new ArgumentException($"'{modeNode}' is not a composition mode; use "
                    + string.Join(", ", SmartCropAndRuleOfThirdsLibrary.CompositionModes) + ".");
        }
        double fraction = ReadSmartCropNumber(arguments, "targetHeightFraction", SmartCropAndRuleOfThirdsLibrary.DefaultTargetHeightFraction);

        var result = SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(document, layer.Id, mode, fraction)
            ?? throw new ArgumentException("The framing request was refused and nothing was written. Choose an unlocked "
                + "raster layer with a detectable subject, an advertised composition mode, a fraction greater than 0 and at "
                + "most 1, and a placement inside the supported coordinate bounds. Rotation and flips are refused; "
                + "straighten the layer first.");

        return new JsonObject
        {
            ["tool"] = SmartCropToolName,
            ["operation"] = "apply_framing",
            ["layerId"] = ProjectValidator.Uuid(result.LayerId),
            ["layerName"] = layer.Name,
            ["compositionMode"] = result.CompositionMode,
            ["canvas"] = new JsonObject { ["width"] = result.CanvasWidth, ["height"] = result.CanvasHeight },
            ["subject"] = SubjectNode(result.Subject),
            ["scale"] = result.Scale,
            ["targetHeightFraction"] = result.TargetHeightFraction,
            ["appliedHeightFraction"] = result.AppliedHeightFraction,
            ["clamped"] = result.Clamped,
            ["anchor"] = new JsonObject { ["x"] = result.AnchorX, ["y"] = result.AnchorY },
            ["subjectCenter"] = new JsonObject { ["x"] = result.SubjectCenterX, ["y"] = result.SubjectCenterY },
            ["transform"] = new JsonObject
            {
                ["originX"] = result.OriginX,
                ["originY"] = result.OriginY,
                ["width"] = result.Width,
                ["height"] = result.Height,
            },
            ["changed"] = result.Changed,
            ["note"] = result.Clamped
                ? "Published as one Undo. The safe-fit cap reduced the requested height fraction so the whole subject "
                    + "stays inside the canvas at this anchor. Save the project to keep the framing."
                : "Published as one Undo at the requested height fraction. Save the project to keep the framing.",
        };
    }

    // ---- argument handling ----

    /// <summary>Resolves the target layer and its decoded raster, refusing anything that cannot be framed.</summary>
    private static (ProjectLayerRecord Layer, Surface Surface) ReadSmartCropTarget(EditorDocument document, JsonObject arguments)
    {
        string text = ReadSmartCropString(arguments, "layerId")
            ?? throw new ArgumentException("Pass layerId: the UUID of a raster layer. Read it from get_project_state.");
        if (!Guid.TryParse(text, out var id) || id == Guid.Empty)
            throw new ArgumentException($"'{text}' is not a layer UUID. Read the layer list from get_project_state.");
        var layer = document.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == id)
            ?? throw new ArgumentException($"No layer with id {text}. Read the layer list from get_project_state.");
        if (layer.IsGroupOrFalse)
            throw new ArgumentException($"\"{layer.Name}\" is a folder; choose the raster layer whose subject should be framed.");
        if (layer.Adjustment is not null || layer.ImageFile is null)
            throw new ArgumentException($"\"{layer.Name}\" has no raster pixels; choose a raster layer.");
        if (!document.Snapshot.Images.TryGetValue(id, out var surface))
            throw new ArgumentException($"\"{layer.Name}\" has no decoded raster; reopen the project and try again.");
        return (layer, surface);
    }

    /// <summary>The measured subject, in the same camelCase shape the rest of the reply uses.</summary>
    private static JsonObject SubjectNode(SubjectBoundsResult subject) => new()
    {
        ["hasSubject"] = subject.HasSubject,
        ["minX"] = subject.MinX,
        ["minY"] = subject.MinY,
        ["maxX"] = subject.MaxX,
        ["maxY"] = subject.MaxY,
        ["width"] = subject.Width,
        ["height"] = subject.Height,
        ["centerX"] = subject.CenterX,
        ["centerY"] = subject.CenterY,
        ["coverageRatio"] = subject.CoverageRatio,
    };

    private static JsonObject SmartCropTextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    private static string? ReadSmartCropString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static double ReadSmartCropNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }
}
