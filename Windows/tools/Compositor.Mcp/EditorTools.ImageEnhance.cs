using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_image_enhance</c> tool: sharpen, denoise or open up the local contrast of one raster layer of the
/// project opened with <c>open_project</c>, with <see cref="ImageSharpenAndDenoiseLibrary"/> doing the pixel work.
/// <para>
/// Like <c>editor_chroma_key</c> and <c>editor_mask_morphology</c>, this is a local library call rather than a
/// live-editor command: it acts on the document the package tools already have open and never needs the app
/// running. The tool body is pure argument handling and dispatch — it never touches the file system — which is what
/// lets the host keep the same load, validate, digest-guarded save sequence the other local tools use. One call
/// publishes exactly one undoable step, replacing the layer's pixel asset with an enhanced one at the same size and
/// placement, so nothing in the picture moves and a single undo puts the original back.
/// </para>
/// <para>
/// Three modes. <c>unsharp</c> is unsharp mask sharpening: it adds back the difference between the picture and a
/// blurred copy, scaled by <c>amount</c> and gated by <c>threshold</c>, which steepens an edge without amplifying
/// grain. <c>denoise</c> is a fixed 3 × 3 median: a lone white speck, hot pixel or dust mark is outvoted by its
/// neighbors and removed exactly, while a real edge survives because six of the nine samples sit on the same side
/// of it; it has no dials. <c>clarity</c> adds back the difference from a much wider blur scaled by the strength in
/// <c>amount</c> and by a mid-tone weight, which opens up texture inside a face, stone or foliage instead of
/// tracing edges; the mid-tone weight is what keeps bright and dark halos out of the highlights and shadows. Every
/// mode leaves alpha exactly where it was found, so a layer's coverage is never changed — only how its pixels look.
/// </para>
/// <para>
/// The reply reports the mode, the dials it actually read, the surface the filter ran on, how many pixels changed
/// and what share of the layer that is, so a sharpening that found only a flat wall or a denoise that found no
/// speck is visible in the numbers. When nothing would move the reply says <c>changed: false</c> and no history
/// step is added.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the finishing surface is grouped under, the same way
/// <see cref="ChromaKeyTools"/> and <see cref="MaskMorphologyTools"/> do. Registering it takes two edits in
/// <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.ImageEnhanceTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsImageEnhanceTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var rewritten = new HashSet&lt;string&gt;(StringComparer.Ordinal);
///     var answer = await EditorTools.CallImageEnhanceAsync(document, arguments, rewritten);
///     ProjectValidator.Validate(document.Snapshot.Manifest);
///     if (EditorTools.ImageEnhanceRequestedSave(arguments)) await SaveAsync(document.Snapshot, rewritten);
///     return answer;
/// }
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string ImageEnhanceToolName = "editor_image_enhance";

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> ImageEnhanceTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = ImageEnhanceToolName,
            ["description"] = "Enhance the pixels of one raster layer of the project opened with open_project — the sharpening, "
                + "denoising and local-contrast step a photo passes through before it is graded — and write the result as that "
                + "layer's new asset in one undoable step. Three modes. unsharp is unsharp mask sharpening: it adds back the "
                + "difference between the picture and a blurred copy scaled by amount and gated by threshold, which steepens an "
                + "edge without amplifying grain; radiusPx sets how wide that blur is, so a larger radius treats larger detail as "
                + "an edge. denoise is a fixed 3x3 median with no dials: a lone white speck, hot pixel or dust mark is outvoted by "
                + "its neighbors and removed exactly, while a real edge survives because six of the nine samples sit on the same "
                + "side of it. clarity is local contrast: it adds back the difference from a much wider blur scaled by the strength "
                + "in amount and by a mid-tone weight, which opens up texture inside a face, stone, fabric or foliage instead of "
                + "tracing edges, and keeps bright and dark halos out of the highlights and shadows. amount is the sharpening "
                + "amount for unsharp (0-5, default 1) and the local-contrast strength for clarity (0-3, default 0.35); radiusPx is "
                + "1-64 and defaults to 1 for unsharp and 3 for clarity; threshold is 0-255 levels, defaults to 4 and is read only "
                + "by unsharp. Every mode leaves alpha exactly where it was found, so coverage is never changed — only how the "
                + "pixels look. The reply reports the dials that were read, how many pixels changed and what share of the layer "
                + "that is; when nothing would move it says changed: false and no history step is added. A layer with no stored "
                + "pixels, a folder, an adjustment row, editable text, a shape, a web scene and a layer locked against pixel or "
                + "transparency edits are refused with nothing written. Reads the package opened with open_project and writes it "
                + "back with the digest guard; save=false only reports what the enhancement would do. No running editor, upload or "
                + "cloud request is needed.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["layerId"] = Field("string", "Raster layer UUID whose pixels should be enhanced. A group, an adjustment row, "
                        + "editable text, a shape or a web scene is refused: those carry editable content a pixel edit would retire."),
                    ["mode"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(ImageSharpenAndDenoiseLibrary.Modes
                            .Select(mode => (JsonNode?)JsonValue.Create(mode))
                            .ToArray()),
                        ["default"] = ImageSharpenAndDenoiseLibrary.UnsharpMode,
                        ["description"] = "unsharp: unsharp mask sharpening, the default. denoise: a fixed 3x3 median that removes "
                            + "single-pixel defects. clarity: local contrast that opens texture with a wide, mid-tone-weighted blur.",
                    },
                    ["amount"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = ImageSharpenAndDenoiseLibrary.MinAmount,
                        ["maximum"] = ImageSharpenAndDenoiseLibrary.MaxAmount,
                        ["default"] = ImageSharpenAndDenoiseLibrary.DefaultAmount,
                        ["description"] = "unsharp: sharpening amount, 0-5, default 1; zero leaves the picture unchanged. clarity: the "
                            + "local-contrast strength, 0-3, default 0.35. Ignored by denoise.",
                    },
                    ["radiusPx"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = ImageSharpenAndDenoiseLibrary.MinRadiusPx,
                        ["maximum"] = ImageSharpenAndDenoiseLibrary.MaxRadiusPx,
                        ["default"] = ImageSharpenAndDenoiseLibrary.DefaultUnsharpRadiusPx,
                        ["description"] = "Blur radius in pixels, 1-64: small reaches edges, large reaches texture. Defaults to 1 for "
                            + "unsharp and 3 for clarity. Ignored by denoise.",
                    },
                    ["threshold"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = ImageSharpenAndDenoiseLibrary.MinThreshold,
                        ["maximum"] = ImageSharpenAndDenoiseLibrary.MaxThreshold,
                        ["default"] = ImageSharpenAndDenoiseLibrary.DefaultThreshold,
                        ["description"] = "unsharp only: differences at or below this many levels are not sharpened, which keeps grain "
                            + "and compression mush from being amplified. Default 4. Ignored by denoise and clarity.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["default"] = true,
                        ["description"] = "False enhances the layer and reports the result but writes nothing, so a client can inspect "
                            + "the numbers before committing.",
                    },
                },
                ["required"] = new JsonArray("layerId"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = true, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file contributes.</summary>
    public static bool IsImageEnhanceTool(string name) =>
        string.Equals(name, ImageEnhanceToolName, StringComparison.Ordinal);

    /// <summary>
    /// The MCP entry point: validates the arguments, enhances one layer of <paramref name="document"/> and answers
    /// with the MCP result envelope. It edits the in-memory document only; the caller validates and saves the
    /// snapshot, which is what keeps this file free of file-system state.
    /// </summary>
    /// <param name="document">The document the package tools already have open.</param>
    /// <param name="arguments">The tool call's arguments.</param>
    /// <param name="rewrittenAssets">Optional sink the layer's own PNG name is added to when the pixels really changed,
    /// so the host names exactly that one file as rewritten in its save and leaves every other asset on disk
    /// untouched.</param>
    /// <exception cref="ArgumentException">The layer cannot be enhanced, the mode is unknown, or a dial is out of
    /// range, so the client learns what to fix.</exception>
    public static Task<JsonObject> CallImageEnhanceAsync(
        EditorDocument document, JsonObject arguments, ICollection<string>? rewrittenAssets = null) =>
        Task.FromResult(ImageEnhanceTextResult(EnhanceLayer(document, arguments, rewrittenAssets).ToJsonString()));

    /// <summary>
    /// The tool body: reads the mode and the dials that mode reads, asks
    /// <see cref="ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer"/> for the edit and describes what it did. It
    /// edits only the in-memory document; the caller owns validating and saving the snapshot the same way the other
    /// local tools do.
    /// </summary>
    /// <param name="document">The document to edit.</param>
    /// <param name="arguments">The tool call's arguments.</param>
    /// <param name="rewrittenAssets">Optional sink receiving the layer's PNG name when the enhancement published
    /// pixels.</param>
    /// <returns>The reply envelope, as a JSON object.</returns>
    /// <exception cref="ArgumentException">The layer cannot be enhanced, the mode is not one of the three, or the
    /// arguments name something that is not a layer, a number in range, an integer in range or a boolean.</exception>
    public static JsonObject EnhanceLayer(
        EditorDocument document, JsonObject arguments, ICollection<string>? rewrittenAssets = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        Guid layerId = ReadImageEnhanceGuid(arguments, "layerId")
            ?? throw new ArgumentException("'layerId' is required: the raster layer whose pixels should be enhanced.");
        var layer = document.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId)
            ?? throw new ArgumentException($"No layer {ProjectValidator.Uuid(layerId)} is in the open project; call "
                + "get_project_state for the current ids.");

        string modeText = ReadImageEnhanceString(arguments, "mode") ?? ImageSharpenAndDenoiseLibrary.UnsharpMode;
        if (!ImageSharpenAndDenoiseLibrary.TryParseMode(modeText, out string mode))
            throw new ArgumentException($"'{modeText}' is not an image enhancement; use "
                + string.Join(", ", ImageSharpenAndDenoiseLibrary.Modes) + ".");

        // Only the dials the mode reads are resolved, so a denoise call never fails on a sharpening amount it does
        // not use and a clarity call never reads the unsharp mask's threshold.
        double amount = ImageSharpenAndDenoiseLibrary.DefaultAmount;
        int radiusPx = ImageSharpenAndDenoiseLibrary.DefaultUnsharpRadiusPx;
        int threshold = ImageSharpenAndDenoiseLibrary.DefaultThreshold;
        if (mode == ImageSharpenAndDenoiseLibrary.UnsharpMode)
        {
            amount = ReadImageEnhanceNumber(arguments, "amount", ImageSharpenAndDenoiseLibrary.DefaultAmount,
                ImageSharpenAndDenoiseLibrary.MinAmount, ImageSharpenAndDenoiseLibrary.MaxAmount, " for unsharp");
            radiusPx = ReadImageEnhanceInteger(arguments, "radiusPx",
                ImageSharpenAndDenoiseLibrary.DefaultUnsharpRadiusPx, " for unsharp");
            threshold = ReadImageEnhanceInteger(arguments, "threshold",
                ImageSharpenAndDenoiseLibrary.DefaultThreshold, " for unsharp");
        }
        else if (mode == ImageSharpenAndDenoiseLibrary.ClarityMode)
        {
            amount = ReadImageEnhanceNumber(arguments, "amount", ImageSharpenAndDenoiseLibrary.DefaultStrength,
                ImageSharpenAndDenoiseLibrary.MinStrength, ImageSharpenAndDenoiseLibrary.MaxStrength, " for clarity");
            radiusPx = ReadImageEnhanceInteger(arguments, "radiusPx",
                ImageSharpenAndDenoiseLibrary.DefaultClarityRadiusPx, " for clarity");
        }

        var result = ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(
                document, layerId, mode, amount, radiusPx, threshold)
            ?? throw new ArgumentException($"'{layer.Name}' cannot be enhanced and nothing was written: it has to be a raster "
                + "layer with stored pixels that is not locked against pixel or transparency edits, and the document cannot be "
                + "in the middle of a text draft.");

        if (result.Changed && layer.ImageFile is { } rewritten) rewrittenAssets?.Add(rewritten);
        return new JsonObject
        {
            ["tool"] = ImageEnhanceToolName,
            ["layerId"] = ProjectValidator.Uuid(result.LayerId),
            ["layerName"] = layer.Name,
            ["mode"] = result.Mode,
            // A reply echoes only the dials the mode actually reads, so it never suggests an ignored value did something.
            ["dials"] = result.Mode switch
            {
                ImageSharpenAndDenoiseLibrary.DenoiseMode => null,
                ImageSharpenAndDenoiseLibrary.ClarityMode => new JsonObject
                {
                    ["strength"] = JsonValue.Create(amount),
                    ["radiusPx"] = radiusPx,
                },
                _ => new JsonObject
                {
                    ["amount"] = JsonValue.Create(amount),
                    ["radiusPx"] = radiusPx,
                    ["threshold"] = threshold,
                },
            },
            ["surface"] = new JsonObject
            {
                ["width"] = result.Width,
                ["height"] = result.Height,
            },
            ["changed"] = result.Changed,
            ["stats"] = new JsonObject
            {
                ["changedPixels"] = result.ChangedPixels,
                ["totalPixels"] = result.TotalPixels,
                ["changedShare"] = JsonValue.Create(result.ChangedShare),
            },
            ["saved"] = ImageEnhanceRequestedSave(arguments),
            ["note"] = "The layer keeps its id, name, placement, mask, effects and keyframes: only its pixel asset changed, at its "
                + "own size, so one undo puts the previous pixels back. Alpha is copied through untouched, so coverage — a cut-out "
                + "edge, a soft mask, a partly transparent layer — is exactly where it was. changedPixels of zero means the filter "
                + "found nothing to move (a flat plate, a clean plate, a flat color) and no history step was added.",
        };
    }

    /// <summary>True unless the caller asked for a dry run, so the host knows whether to write the package.</summary>
    /// <param name="arguments">The tool call's arguments.</param>
    /// <returns>False only when <c>save</c> was passed as false.</returns>
    /// <exception cref="ArgumentException"><c>save</c> is present and is not a boolean.</exception>
    public static bool ImageEnhanceRequestedSave(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments["save"] is not { } node) return true;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException("'save' must be a boolean.");
    }

    /// <summary>An MCP text result, the envelope every tool in this server answers with.</summary>
    private static JsonObject ImageEnhanceTextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    /// <summary>An optional layer UUID; a malformed one names the field to fix instead of silently falling back.</summary>
    private static Guid? ReadImageEnhanceGuid(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text) && Guid.TryParse(text, out var id)) return id;
        throw new ArgumentException($"'{name}' must be a layer UUID.");
    }

    private static string? ReadImageEnhanceString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    /// <summary>One dial, refused with the range the mode publishes rather than clamped behind the caller's back.</summary>
    private static double ReadImageEnhanceNumber(
        JsonObject arguments, string name, double fallback, double min, double max, string detail)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            double number = double.NaN;
            if (!value.TryGetValue(out number) && value.TryGetValue(out int integer)) number = integer;
            if (double.IsFinite(number) && number >= min && number <= max) return number;
        }
        throw new ArgumentException($"'{name}' must be a finite number from {min} through {max}{detail}.");
    }

    /// <summary>
    /// One whole-number dial. A client that serializes 2 as 2.0 still named the integer, so an integral number is
    /// accepted rather than refused for its JSON token; anything outside the mode's range names the field to fix.
    /// </summary>
    private static int ReadImageEnhanceInteger(JsonObject arguments, string name, int fallback, string detail)
    {
        if (arguments[name] is not { } node) return fallback;
        int min = ImageSharpenAndDenoiseLibrary.MinRadiusPx, max = ImageSharpenAndDenoiseLibrary.MaxRadiusPx;
        if (name == "threshold")
        {
            min = ImageSharpenAndDenoiseLibrary.MinThreshold;
            max = ImageSharpenAndDenoiseLibrary.MaxThreshold;
        }
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer) && integer >= min && integer <= max) return integer;
            if (value.TryGetValue(out double number) && double.IsFinite(number)
                && Math.Abs(number - Math.Round(number)) < 1e-9 && number >= min && number <= max)
                return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer from {min} through {max}{detail}.");
    }
}
