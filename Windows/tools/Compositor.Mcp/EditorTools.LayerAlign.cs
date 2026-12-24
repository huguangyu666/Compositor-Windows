using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_layer_align</c> tool: the canvas/selection alignment, center-based distribution and
/// N-column grid arrangement of <see cref="LayerAlignmentAndDistributeLibrary"/> behind one MCP surface,
/// so an agent can lay out a poster, a contact sheet or a title stack without moving pixels by hand.
/// <para>
/// Like <c>editor_smart_caption</c> and <c>editor_credits_endcard</c>, this is a local library call rather
/// than a live-editor command: it acts on the document the package tools already have open and never
/// needs the app running. The tool body is pure argument handling and dispatch — it never touches the
/// file system — which lets the host keep the same load, apply, validate, digest-guarded-save sequence
/// the other local tools use. Every successful call publishes exactly one undoable step; a malformed or
/// impossible request throws <see cref="ArgumentException"/> before anything is written.
/// </para>
/// <para>
/// Registering the tool takes two lines in <c>Program.cs</c> next to the other local library tools:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.LayerAlignTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback:
/// if (EditorTools.IsLayerAlignTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallLayerAlignAsync(document, arguments);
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
    public const string LayerAlignToolName = "editor_layer_align";

    /// <summary>The three operations this tool answers for, in the order the schema lists them.</summary>
    private static readonly string[] LayerAlignOperations = ["align", "distribute", "grid"];

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> LayerAlignTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = LayerAlignToolName,
            ["description"] = "Align, distribute or grid-arrange 1-256 live layers in one atomic manifest write and one "
                + "Undo, without touching pixels. align places every selected branch against the canvas (relativeToCanvas "
                + "true, inset by marginPx) or against the selection's own combined box (false, where the extremes stay put "
                + "and the outliers move): left, center-x, right, top, center-y, bottom, or center for both axes. "
                + "distribute sorts the branches along the chosen axis by their centers, pins the first and last exactly "
                + "where they are and writes the middle centers on the equal interval between them. grid lays the branches "
                + "in caller order into a row-major matrix of columns columns inside the canvas's padded area, with "
                + "gutterPx between cells; scaleToFitCells scales each branch uniformly so its rotated visible bounds fit "
                + "one dimension of its cell, and false keeps every size and only centers it. Every measurement uses the "
                + "rotated bounds a viewer sees, so a rotated layer aligns by its visible edge. A selected folder moves as "
                + "one branch and carries its subtree; linked masks follow and independent masks stay in document space. "
                + "Refused with nothing written for an unknown or duplicate layer, an unknown alignment, a margin outside "
                + "the canvas, fewer than three branches to distribute, a column count that leaves no usable cell, a "
                + "position-locked branch, or a placement past the supported coordinate bounds. Call get_project_state "
                + "afterwards: layer transforms change. Save the project to keep the layout.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(LayerAlignOperations.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "align: place every selected branch against the canvas or the selection box. "
                            + "distribute: equalize the centers of three or more branches along one axis. grid: lay the "
                            + "branches into an N-column matrix.",
                    },
                    ["layerIds"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["minItems"] = 1,
                        ["maxItems"] = LayerAlignmentAndDistributeLibrary.MaxLayers,
                        ["items"] = new JsonObject { ["type"] = "string" },
                        ["description"] = "1-" + LayerAlignmentAndDistributeLibrary.MaxLayers + " distinct layer UUIDs. "
                            + "A folder counts as one branch and carries its subtree; a descendant named alongside its "
                            + "ancestor is counted once. grid reads them left to right, then top to bottom.",
                    },
                    ["alignment"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(LayerAlignmentAndDistributeLibrary.AlignmentNames
                            .Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "align only, required: left, center-x, right, top, center-y, bottom, or center "
                            + "for both axes at once.",
                    },
                    ["relativeToCanvas"] = Field("boolean", "align only: true aligns against the canvas edges; false "
                        + "aligns against the selection's combined box, where the extremes stay put. Defaults to true."),
                    ["marginPx"] = Field("number", "align only: inset from the canvas edges for left/right/top/bottom, in "
                        + "document pixels; finite, non-negative and smaller than the canvas side. Centered alignments and "
                        + "selection-relative alignment ignore it. Defaults to 0."),
                    ["horizontal"] = Field("boolean", "distribute only: true equalizes centers along x, false along y. "
                        + "Defaults to true."),
                    ["columns"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["maximum"] = LayerAlignmentAndDistributeLibrary.MaxColumns,
                        ["description"] = "grid only, required: number of columns. A fixed count may exceed the "
                            + "branch count; the single row is then filled from the left.",
                    },
                    ["paddingPx"] = Field("number", "grid only: inset of the matrix from every canvas edge, in document "
                        + "pixels. Defaults to " + LayerAlignmentAndDistributeLibrary.DefaultPaddingPx + "."),
                    ["gutterPx"] = Field("number", "grid only: gap between neighboring cells on both axes, in document "
                        + "pixels. Defaults to " + LayerAlignmentAndDistributeLibrary.DefaultGutterPx + "."),
                    ["scaleToFitCells"] = Field("boolean", "grid only: true scales each branch uniformly to fit its cell, "
                        + "preserving proportions and rotation; false keeps every size and only centers it. Defaults to true."),
                },
                ["required"] = new JsonArray("operation", "layerIds"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsLayerAlignTool(string name) => string.Equals(name, LayerAlignToolName, StringComparison.Ordinal);

    /// <summary>
    /// Applies one layout gesture to <paramref name="document"/> and answers with the MCP result envelope. It
    /// edits the in-memory document only: the caller validates and saves the snapshot, which keeps this file
    /// free of file-system state. Throws <see cref="ArgumentException"/> — reported by the server as
    /// <c>-32602 Invalid params</c> — for a malformed argument or a request the library refuses.
    /// </summary>
    public static Task<JsonObject> CallLayerAlignAsync(EditorDocument document, JsonObject arguments) =>
        Task.FromResult(LayerAlignTextResult(ApplyLayerAlign(document, arguments).ToJsonString()));

    /// <summary>
    /// The tool body: validates the arguments, dispatches to <see cref="LayerAlignmentAndDistributeLibrary"/>
    /// and describes what was written. It edits only the in-memory document; the caller owns validating and
    /// saving the snapshot the same way the other local tools do.
    /// </summary>
    /// <exception cref="ArgumentException">The operation is unknown or the request cannot be applied.</exception>
    public static JsonObject ApplyLayerAlign(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string operation = ReadLayerAlignString(arguments, "operation")
            ?? throw new ArgumentException("Pass an operation: " + string.Join(", ", LayerAlignOperations) + ".");
        if (!LayerAlignOperations.Contains(operation, StringComparer.Ordinal))
            throw new ArgumentException($"'{operation}' is not a layout operation; use " + string.Join(", ", LayerAlignOperations) + ".");

        var ids = ReadLayerAlignIds(document, arguments);
        var manifest = document.Snapshot.Manifest;
        var branches = LayerAlignBranchCount(manifest, ids);
        var before = manifest.Layers.ToDictionary(layer => layer.Id, layer => LayerAlignKey.Of(layer.Transform));

        var detail = new JsonObject { ["tool"] = LayerAlignToolName, ["operation"] = operation };
        string refusal;
        bool applied;
        switch (operation)
        {
            case "align":
                string alignmentText = ReadLayerAlignString(arguments, "alignment")
                    ?? throw new ArgumentException("align needs alignment: " + string.Join(", ", LayerAlignmentAndDistributeLibrary.AlignmentNames) + ".");
                if (!LayerAlignmentAndDistributeLibrary.TryParseAlignment(alignmentText, out var alignment))
                    throw new ArgumentException($"'{alignmentText}' is not an alignment; use "
                        + string.Join(", ", LayerAlignmentAndDistributeLibrary.AlignmentNames) + ".");
                bool relativeToCanvas = ReadLayerAlignFlag(arguments, "relativeToCanvas", true);
                double marginPx = ReadLayerAlignNumber(arguments, "marginPx", 0);
                applied = LayerAlignmentAndDistributeLibrary.AlignLayers(document, ids, alignmentText, relativeToCanvas, marginPx);
                refusal = "Choose 1-" + LayerAlignmentAndDistributeLibrary.MaxLayers + " distinct existing layers, an "
                    + "advertised alignment, a finite margin smaller than the canvas side, and position-unlocked layers. "
                    + "The resulting placement must stay inside the supported coordinate bounds.";
                detail["alignment"] = LayerAlignmentAndDistributeLibrary.Name(alignment);
                detail["relativeToCanvas"] = relativeToCanvas;
                detail["marginPx"] = marginPx;
                break;
            case "distribute":
                bool horizontal = ReadLayerAlignFlag(arguments, "horizontal", true);
                applied = LayerAlignmentAndDistributeLibrary.DistributeLayers(document, ids, horizontal);
                refusal = $"Distribute needs at least three distinct unlocked branches and a placement inside the supported "
                    + $"coordinate bounds; got {branches}. Read the layer list from get_project_state.";
                detail["horizontal"] = horizontal;
                detail["axis"] = horizontal ? "x" : "y";
                break;
            default:
                int columns = ReadLayerAlignInteger(arguments, "columns")
                    ?? throw new ArgumentException("grid needs columns: the number of columns in the matrix.");
                double paddingPx = ReadLayerAlignNumber(arguments, "paddingPx", LayerAlignmentAndDistributeLibrary.DefaultPaddingPx);
                double gutterPx = ReadLayerAlignNumber(arguments, "gutterPx", LayerAlignmentAndDistributeLibrary.DefaultGutterPx);
                bool scaleToFit = ReadLayerAlignFlag(arguments, "scaleToFitCells", true);
                applied = LayerAlignmentAndDistributeLibrary.ArrangeLayersInGrid(document, ids, columns, paddingPx, gutterPx, scaleToFit);
                refusal = "Choose 1-" + LayerAlignmentAndDistributeLibrary.MaxLayers + " distinct existing layers, a column "
                    + "count from 1 through " + LayerAlignmentAndDistributeLibrary.MaxColumns + ", a finite non-negative "
                    + "padding and gutter that leave every cell at least "
                    + LayerAlignmentAndDistributeLibrary.MinCellPx + " pixel wide and high, and position-unlocked layers.";
                int rows = (branches + columns - 1) / Math.Max(1, columns);
                detail["columns"] = columns;
                detail["rows"] = rows;
                detail["paddingPx"] = paddingPx;
                detail["gutterPx"] = gutterPx;
                detail["scaleToFitCells"] = scaleToFit;
                break;
        }
        if (!applied) throw new ArgumentException($"The {operation} request was refused and nothing was written. {refusal}");

        int moved = 0;
        foreach (var layer in document.Snapshot.Manifest.Layers)
        {
            if (before.TryGetValue(layer.Id, out var old) && old != LayerAlignKey.Of(layer.Transform)) moved++;
        }
        detail["layerCount"] = ids.Count;
        detail["branchCount"] = branches;
        detail["movedLayerCount"] = moved;
        detail["layerIds"] = new JsonArray(ids
            .Select(id => (JsonNode?)JsonValue.Create(ProjectValidator.Uuid(id))).ToArray());
        detail["note"] = "Published as one Undo. Every measurement used the rotated bounds a viewer sees; linked masks "
            + "followed their layers and independent masks stayed in document space. Save the project to keep the layout.";
        return detail;
    }

    // ---- argument handling ----

    /// <summary>A value snapshot of a placement, so a call can report exactly which layers moved.</summary>
    private readonly record struct LayerAlignKey(PointD Origin, SizeD Size, double Rotation, bool FlipX, bool FlipY, LayerSampling Sampling)
    {
        public static LayerAlignKey Of(LayerTransform transform) =>
            new(transform.Origin, transform.Size, transform.Rotation, transform.FlipX, transform.FlipY, transform.Sampling);
    }

    /// <summary>Reads the layer list, refusing a malformed, empty, unknown or duplicated entry by name.</summary>
    private static IReadOnlyList<Guid> ReadLayerAlignIds(EditorDocument document, JsonObject arguments)
    {
        if (arguments["layerIds"] is not JsonArray nodes)
            throw new ArgumentException("Pass layerIds: an array of 1-" + LayerAlignmentAndDistributeLibrary.MaxLayers + " layer UUIDs.");
        if (nodes.Count is < 1 or > LayerAlignmentAndDistributeLibrary.MaxLayers)
            throw new ArgumentException($"layerIds accepts 1-{LayerAlignmentAndDistributeLibrary.MaxLayers} entries; got {nodes.Count}.");
        var existing = document.Snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
        var ids = new List<Guid>(nodes.Count);
        var seen = new HashSet<Guid>();
        foreach (var node in nodes)
        {
            if (node is not JsonValue value || !value.TryGetValue(out string? text) || !Guid.TryParse(text, out var id) || id == Guid.Empty)
                throw new ArgumentException("Every layerIds entry must be a layer UUID string. Read them from get_project_state.");
            if (!existing.Contains(id))
                throw new ArgumentException($"No layer with id {text}. Read the layer list from get_project_state.");
            if (!seen.Add(id))
                throw new ArgumentException($"layerIds contains {text} more than once; every layer must be distinct.");
            ids.Add(id);
        }
        return ids;
    }

    /// <summary>Counts the top-level branches in a selection: descendants of a selected branch are not separate.</summary>
    private static int LayerAlignBranchCount(ProjectManifest manifest, IReadOnlyList<Guid> ids)
    {
        var byId = manifest.Layers.ToDictionary(layer => layer.Id);
        var selected = ids.ToHashSet();
        int count = 0;
        foreach (var id in ids)
        {
            Guid? parent = byId[id].ParentId;
            bool covered = false;
            for (int depth = 0; parent is { } current && depth < 64; depth++)
            {
                if (selected.Contains(current)) { covered = true; break; }
                parent = byId.TryGetValue(current, out var node) ? node.ParentId : null;
            }
            if (!covered) count++;
        }
        return count;
    }

    private static JsonObject LayerAlignTextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    private static string? ReadLayerAlignString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static int? ReadLayerAlignInteger(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out int number)) return number;
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadLayerAlignNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadLayerAlignFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
