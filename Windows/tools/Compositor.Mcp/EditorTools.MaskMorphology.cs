using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_mask_morphology</c> tool: feather and reshape the edge of one raster layer's alpha with
/// <see cref="MaskFeatherAndMorphologyLibrary"/>, so a cut-out stops showing the fringe a matte selector left and
/// starts compositing like a real one.
/// <para>
/// Like <c>editor_chroma_key</c> and <c>editor_apply_film_lut</c>, this is a local library call rather than a
/// live-editor command: it acts on the document the package tools already have open and never needs the app
/// running. The tool body is pure argument handling and dispatch — it never touches the file system — which is what
/// lets the host keep the same load, validate, digest-guarded save sequence the other local tools use. One call
/// publishes exactly one undoable step, replacing the layer's asset in place at the same size and placement, so
/// nothing in the picture moves and a single undo puts the original edge back.
/// </para>
/// <para>
/// Five operations, each a different answer to the same question. <c>erode</c> takes the smallest coverage in a
/// neighborhood and pulls the matte in by <c>radiusPx</c> pixels, which is the one that removes a white or dark
/// fringe: the fringe is the half-covered band the selection left, and erosion cuts it away. <c>dilate</c> takes the
/// largest coverage and pushes the matte out, closing pinholes inside a subject. <c>feather</c> box-averages the
/// alpha over the same radius and spreads a hard cut into a ramp, which is the soft edge a composite needs.
/// <c>choke</c> hardens what a feather opened by remapping coverage through a smoothstep between <c>lowCut</c> and
/// <c>highCut</c> — everything under the low cut is decided transparent, everything over the high cut opaque — and
/// takes no radius at all. <c>invert</c> swaps kept for cut so one matte can serve both sides of a composite.
/// </para>
/// <para>
/// Every operation leaves RGB alone: only coverage is rewritten, so the color of every pixel is the color it arrived
/// with and a subject does not have to be repainted to have its edge cleaned up. The reply reports how many pixels
/// came out transparent, partly covered, opaque and actually changed, so an erosion that ate the subject is visible
/// in the numbers rather than only in the picture. When nothing moved the reply says <c>changed: false</c> and no
/// history step is added.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the finishing surface is grouped under, the same way
/// <see cref="ChromaKeyTools"/> and <see cref="MaskRevealTools"/> do. Registering it takes two edits in
/// <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.MaskMorphologyTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsMaskMorphologyTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var rewritten = new HashSet&lt;string&gt;(StringComparer.Ordinal);
///     var answer = await EditorTools.CallMaskMorphologyAsync(document, arguments, rewritten);
///     ProjectValidator.Validate(document.Snapshot.Manifest);
///     if (EditorTools.MaskMorphologyRequestedSave(arguments)) await SaveAsync(document.Snapshot, rewritten);
///     return answer;
/// }
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string MaskMorphologyToolName = "editor_mask_morphology";

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> MaskMorphologyTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = MaskMorphologyToolName,
            ["description"] = "Refine the edge of one raster layer's alpha — the cut-out cleanup step between selecting a matte and "
                + "compositing it — and write the result as that layer's new asset in one undoable step. Only coverage changes: the "
                + "color of every pixel is the color it arrived with, so a subject never has to be repainted to have its edge fixed. "
                + "Five operations. erode takes the smallest alpha in a neighborhood and pulls the matte in by radiusPx pixels, which is "
                + "what removes the white or dark fringe a matte selector leaves (the fringe is the half-covered band, and erosion cuts "
                + "it away). dilate takes the largest alpha and pushes the matte out, closing pinholes and filling a seam inside a "
                + "subject. feather box-averages alpha over the same radius and spreads a hard cut into a ramp of width 2 * radiusPx + 1 "
                + "centered on the original edge, which is the soft edge a composite needs. choke hardens what a feather opened: coverage "
                + "is remapped through a smoothstep between lowCut and highCut, so everything under the low cut is decided transparent, "
                + "everything over the high cut opaque, and the matte also pulls inward; it takes no radius. invert swaps kept for cut, "
                + "so one matte can serve both sides of a composite. radiusPx is 0-100 and is read only by erode, dilate and feather: 0 "
                + "is the identity, and 2 is the default because that is the fringe a typical selection leaves. lowCut and highCut are 0-1 "
                + "with the low one strictly below the high one, and are read only by choke. Everything is edge-clamped, so a matte that "
                + "reaches the frame border is trimmed inward from it instead of dissolving against it and a fully opaque full frame "
                + "stays fully opaque under a feather. The reply reports how many pixels came out transparent, partly covered, opaque and "
                + "actually changed, so an erosion that ate into the subject shows up in the numbers; when nothing moved it says "
                + "changed: false and no history step is added. A layer with no stored pixels, a folder, an adjustment row, editable text, "
                + "a shape, a web scene and a layer locked against pixel or transparency edits are refused with nothing written. Reads "
                + "the package opened with open_project and writes it back with the digest guard; save=false only reports what the "
                + "refinement would do. No running editor, upload or cloud request is needed.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["layerId"] = Field("string", "Raster layer UUID whose alpha should be refined. A group, an adjustment row, editable "
                        + "text, a shape or a web scene is refused: those carry editable content a pixel edit would retire."),
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(Enum.GetValues<AlphaMorphologyOperation>()
                            .Select(operation => (JsonNode?)JsonValue.Create(MaskFeatherAndMorphologyLibrary.Name(operation)))
                            .ToArray()),
                        ["description"] = "erode, dilate, feather, choke or invert. The everyday synonyms shrink, contract, grow, expand, "
                            + "blur, soften, harden and inverse are accepted too.",
                    },
                    ["radiusPx"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = MaskFeatherAndMorphologyLibrary.MinRadius,
                        ["maximum"] = MaskFeatherAndMorphologyLibrary.MaxRadius,
                        ["default"] = MaskFeatherAndMorphologyLibrary.DefaultRadius,
                        ["description"] = "Neighborhood radius in pixels for erode, dilate and feather; ignored by choke and invert. 0 is "
                            + "the identity; the default of 2 clears the fringe a typical selection leaves without eating into the subject.",
                    },
                    ["lowCut"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = MaskFeatherAndMorphologyLibrary.MinCut,
                        ["maximum"] = MaskFeatherAndMorphologyLibrary.MaxCut,
                        ["default"] = MaskFeatherAndMorphologyLibrary.DefaultLowCut,
                        ["description"] = "choke only: coverage at or under this 0-1 fraction is decided fully transparent. Must sit "
                            + "strictly below highCut.",
                    },
                    ["highCut"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = MaskFeatherAndMorphologyLibrary.MinCut,
                        ["maximum"] = MaskFeatherAndMorphologyLibrary.MaxCut,
                        ["default"] = MaskFeatherAndMorphologyLibrary.DefaultHighCut,
                        ["description"] = "choke only: coverage at or over this 0-1 fraction is decided fully opaque.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["default"] = true,
                        ["description"] = "False refines the layer and reports the result but writes nothing, so a client can inspect "
                            + "the counts before committing.",
                    },
                },
                ["required"] = new JsonArray("layerId", "operation"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = true, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file contributes.</summary>
    public static bool IsMaskMorphologyTool(string name) =>
        string.Equals(name, MaskMorphologyToolName, StringComparison.Ordinal);

    /// <summary>
    /// The MCP entry point: validates the arguments, refines the alpha of one layer of <paramref name="document"/> and
    /// answers with the MCP result envelope. It edits the in-memory document only; the caller validates and saves the
    /// snapshot, which is what keeps this file free of file-system state.
    /// </summary>
    /// <param name="document">The document the package tools already have open.</param>
    /// <param name="arguments">The tool call's arguments.</param>
    /// <param name="rewrittenAssets">Optional sink the layer's own PNG name is added to when the pixels really changed,
    /// so the host names exactly that one file as rewritten in its save and leaves every other asset on disk
    /// untouched.</param>
    /// <exception cref="ArgumentException">The layer cannot be refined, the operation is unknown, or a dial is out of
    /// range, so the client learns what to fix.</exception>
    public static Task<JsonObject> CallMaskMorphologyAsync(
        EditorDocument document, JsonObject arguments, ICollection<string>? rewrittenAssets = null) =>
        Task.FromResult(MaskMorphologyTextResult(RefineLayerAlpha(document, arguments, rewrittenAssets).ToJsonString()));

    /// <summary>
    /// The tool body: reads the operation and its dials, asks
    /// <see cref="MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer"/> for the edit and describes what it did. It
    /// edits only the in-memory document; the caller owns validating and saving the snapshot the same way the other
    /// local tools do.
    /// </summary>
    /// <param name="document">The document to edit.</param>
    /// <param name="arguments">The tool call's arguments.</param>
    /// <param name="rewrittenAssets">Optional sink receiving the layer's PNG name when the refinement published
    /// pixels.</param>
    /// <returns>The reply envelope, as a JSON object.</returns>
    /// <exception cref="ArgumentException">The layer cannot be refined, the operation is not one of the five, or the
    /// arguments name something that is not a layer, a radius of 0-100 pixels, a 0-1 cut or a boolean.</exception>
    public static JsonObject RefineLayerAlpha(
        EditorDocument document, JsonObject arguments, ICollection<string>? rewrittenAssets = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        Guid layerId = ReadMaskMorphologyGuid(arguments, "layerId")
            ?? throw new ArgumentException("'layerId' is required: the raster layer whose alpha should be refined.");
        var layer = document.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId)
            ?? throw new ArgumentException($"No layer {ProjectValidator.Uuid(layerId)} is in the open project; call "
                + "get_project_state for the current ids.");

        string operationText = ReadMaskMorphologyString(arguments, "operation")
            ?? throw new ArgumentException("'operation' is required: one of " + MaskMorphologyOperations() + ".");
        if (!MaskFeatherAndMorphologyLibrary.TryParseName(operationText, out var operation))
            throw new ArgumentException($"'{operationText}' is not an alpha refinement; use "
                + MaskMorphologyOperations() + ".");

        int radiusPx = ReadMaskMorphologyInteger(arguments, "radiusPx", MaskFeatherAndMorphologyLibrary.DefaultRadius);
        double lowCut = ReadMaskMorphologyFraction(arguments, "lowCut", MaskFeatherAndMorphologyLibrary.DefaultLowCut);
        double highCut = ReadMaskMorphologyFraction(arguments, "highCut", MaskFeatherAndMorphologyLibrary.DefaultHighCut);

        var result = MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(
                document, layerId, operationText, radiusPx, lowCut, highCut)
            ?? throw new ArgumentException($"'{layer.Name}' cannot be refined and nothing was written: it has to be a raster "
                + "layer with stored pixels that is not locked against pixel or transparency edits, and the document cannot be in "
                + "the middle of a text draft.");

        var stats = result.Stats;
        if (result.Changed && layer.ImageFile is { } rewritten) rewrittenAssets?.Add(rewritten);
        return new JsonObject
        {
            ["tool"] = MaskMorphologyToolName,
            ["layerId"] = ProjectValidator.Uuid(result.LayerId),
            ["layerName"] = layer.Name,
            ["operation"] = MaskFeatherAndMorphologyLibrary.Name(result.Operation),
            ["radiusPx"] = result.RadiusPx,
            // The cuts are echoed only for the operation that reads them, so a reply never suggests they did something.
            ["cuts"] = result.Operation == AlphaMorphologyOperation.Choke
                ? new JsonObject { ["low"] = JsonValue.Create(lowCut), ["high"] = JsonValue.Create(highCut) }
                : null,
            ["surface"] = new JsonObject
            {
                ["width"] = result.Width,
                ["height"] = result.Height,
            },
            ["changed"] = result.Changed,
            ["stats"] = new JsonObject
            {
                ["transparentPixels"] = stats.TransparentPixels,
                ["partialPixels"] = stats.PartialPixels,
                ["opaquePixels"] = stats.OpaquePixels,
                ["changedPixels"] = stats.ChangedPixels,
                ["totalPixels"] = stats.TotalPixels,
                ["transparentShare"] = JsonValue.Create(stats.TransparentShare),
                ["partialShare"] = JsonValue.Create(stats.PartialShare),
            },
            ["saved"] = MaskMorphologyRequestedSave(arguments),
            ["note"] = "The layer keeps its id, name, placement, mask, effects and keyframes: only the coverage of its pixel asset "
                + "changed, at its own size, so one undo puts the previous edge back. partialPixels is how wide the soft edge ended "
                + "up: a feather raises it, an erosion lowers it, and a choke drives it toward zero. changedPixels of zero means the "
                + "refinement found nothing to move and no history step was added.",
        };
    }

    /// <summary>True unless the caller asked for a dry run, so the host knows whether to write the package.</summary>
    /// <param name="arguments">The tool call's arguments.</param>
    /// <returns>False only when <c>save</c> was passed as false.</returns>
    /// <exception cref="ArgumentException"><c>save</c> is present and is not a boolean.</exception>
    public static bool MaskMorphologyRequestedSave(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments["save"] is not { } node) return true;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException("'save' must be a boolean.");
    }

    /// <summary>The advertised operation names, in the order a reply and an error list them.</summary>
    private static string MaskMorphologyOperations() => string.Join(", ", Enum.GetValues<AlphaMorphologyOperation>()
        .Select(MaskFeatherAndMorphologyLibrary.Name));

    /// <summary>An MCP text result, the envelope every tool in this server answers with.</summary>
    private static JsonObject MaskMorphologyTextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    /// <summary>An optional layer UUID; a malformed one names the field to fix instead of silently falling back.</summary>
    private static Guid? ReadMaskMorphologyGuid(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text) && Guid.TryParse(text, out var id)) return id;
        throw new ArgumentException($"'{name}' must be a layer UUID.");
    }

    private static string? ReadMaskMorphologyString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    /// <summary>
    /// One whole-number dial. A client that serializes 2 as 2.0 still named the integer, so an integral number is
    /// accepted rather than refused for its JSON token; anything else names the field to fix.
    /// </summary>
    private static int ReadMaskMorphologyInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide))
            {
                if (wide is >= int.MinValue and <= int.MaxValue) return (int)wide;
                throw new ArgumentException($"'{name}' must be a 32-bit integer.");
            }
            if (value.TryGetValue(out double number) && double.IsFinite(number)
                && Math.Abs(number - Math.Round(number)) < 1e-9
                && number is >= int.MinValue and <= int.MaxValue) return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    /// <summary>One 0-1 dial, refused with its range rather than clamped behind the caller's back.</summary>
    private static double ReadMaskMorphologyFraction(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            double number = double.NaN;
            if (!value.TryGetValue(out number) && value.TryGetValue(out int integer)) number = integer;
            if (double.IsFinite(number) && number is >= MaskFeatherAndMorphologyLibrary.MinCut and <= MaskFeatherAndMorphologyLibrary.MaxCut)
                return number;
        }
        throw new ArgumentException($"'{name}' must be a finite number from {MaskFeatherAndMorphologyLibrary.MinCut} "
            + $"through {MaskFeatherAndMorphologyLibrary.MaxCut}.");
    }
}
