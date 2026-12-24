using System.Globalization;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_color_match</c> tool: the statistics-based color transfer of
/// <see cref="ColorMatchTransferLibrary"/> — grade one raster layer of the project opened with
/// <c>open_project</c> to the color distribution of another, so a shot takes the palette of the shot it has
/// to cut against.
/// <para>
/// Like <c>editor_extract_palette</c>, <c>editor_chroma_key</c> and <c>editor_apply_film_lut</c>, this is a
/// local library call rather than a live-editor command: it acts on the document the package tools already
/// have open and never needs the app running. The tool body is pure argument handling and dispatch — it never
/// touches the file system — which is what lets the host keep the same load, validate, digest-guarded save
/// sequence the other local tools use. One call publishes exactly one undoable step, replacing the target
/// layer's pixel asset with the matched one at the same size and placement, so nothing in the picture moves.
/// </para>
/// <para>
/// The reply carries the three distributions the transfer measured — the target's before, the reference's and
/// the one that was written — so an agent can verify the match numerically instead of trusting a description:
/// the written means sit <c>strength</c> of the way from the target's toward the reference's on every channel.
/// When nothing would change the reply says <c>changed: false</c> and no history step is added.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the finishing surface is grouped under, the same
/// way <see cref="PaletteHarmonyTools"/> and <see cref="ChromaKeyTools"/> do. Registering it takes two edits
/// in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.ColorMatchTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsColorMatchTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var rewritten = new HashSet&lt;string&gt;(StringComparer.Ordinal);
///     var answer = await EditorTools.CallColorMatchAsync(document, arguments, rewritten);
///     ProjectValidator.Validate(document.Snapshot.Manifest);
///     if (EditorTools.ColorMatchRequestedSave(arguments)) await SaveAsync(document.Snapshot, rewritten);
///     return answer;
/// }
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string ColorMatchToolName = "editor_color_match";

    /// <summary>
    /// <see cref="ColorMatchTransferLibrary.DefaultStrength"/> as the listing spells it, so the number a client
    /// reads is the same decimal whatever culture the host runs under.
    /// </summary>
    private static readonly string DefaultStrengthText =
        ColorMatchTransferLibrary.DefaultStrength.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The one refusal a strength gets, wherever it was read from.</summary>
    private static readonly string StrengthRangeMessage =
        $"'strength' must be a finite number from {ColorMatchTransferLibrary.MinStrength} through "
        + $"{ColorMatchTransferLibrary.MaxStrength}.";

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> ColorMatchTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = ColorMatchToolName,
            ["description"] = "Match one raster layer of the project opened with open_project to the color distribution of another, "
                + "in one undoable step. Classic Reinhard statistics transfer: the reference's per-channel mean and standard deviation "
                + "are measured in YCbCr, luma carries exposure and contrast while Cb and Cr carry the blue-yellow and red-green axes, "
                + "and the target is moved onto that distribution, so a shot can take another shot's warm dusk or cool moonlight "
                + "instead of being graded by eye. strength, 0-1 and defaulting to " + DefaultStrengthText + ", is how far to move: 0 "
                + "writes the target back byte for byte, 1 copies the reference's distribution whole. The target keeps its id, name, "
                + "placement, masks, effects and keyframes; only its pixel asset changes, at its own size, with its alpha and soft "
                + "edges intact, so one undo puts the previous asset back. The reply reports the target's distribution before, the "
                + "reference's and the written one, so the match can be checked numerically. A folder, an adjustment row, editable "
                + "text, a shape, a web scene, a layer with no stored pixels and a layer locked against pixel or transparency edits "
                + "are refused with nothing written. Reads the package opened with open_project and writes it back with the digest "
                + "guard; save=false only reports what the match would do. No running editor, upload or cloud request is needed.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["targetLayerId"] = Field("string", "Raster layer UUID whose pixels are graded. Omit to use the document's active "
                        + "layer. A folder, an adjustment row, editable text, a shape or a web scene is refused: those carry editable "
                        + "content a pixel edit would retire."),
                    ["referenceLayerId"] = Field("string", "Raster layer UUID carrying the look that is copied, normally the cut or the "
                        + "next shot. It is only read, so it may be any raster layer with stored pixels — including the target itself, "
                        + "which changes nothing."),
                    ["strength"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = ColorMatchTransferLibrary.MinStrength,
                        ["maximum"] = ColorMatchTransferLibrary.MaxStrength,
                        ["default"] = ColorMatchTransferLibrary.DefaultStrength,
                        ["description"] = "How far to move toward the reference, 0-1. 0 writes the target back untouched, "
                            + DefaultStrengthText + " is a grade that reads as a look rather than a cut, and 1 reproduces the "
                            + "reference's distribution whole.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["default"] = true,
                        ["description"] = "False matches the layer and reports the result but writes nothing, so a client can inspect "
                            + "the numbers before committing.",
                    },
                },
                ["required"] = new JsonArray("referenceLayerId"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = true, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file contributes.</summary>
    public static bool IsColorMatchTool(string name) => string.Equals(name, ColorMatchToolName, StringComparison.Ordinal);

    /// <summary>
    /// The MCP entry point: validates the arguments, matches one layer of <paramref name="document"/> and
    /// answers with the MCP result envelope. It edits the in-memory document only; the caller validates and
    /// saves the snapshot, which is what keeps this file free of file-system state.
    /// </summary>
    /// <param name="document">The document the package tools already have open.</param>
    /// <param name="arguments">The tool call's arguments.</param>
    /// <param name="rewrittenAssets">Optional sink the target layer's own PNG name is added to when the pixels
    /// really changed, so the host names exactly that one file as rewritten in its save and leaves every other
    /// asset on disk untouched.</param>
    /// <exception cref="ArgumentException">A layer cannot take part in the match or an argument names something
    /// that is not a layer, so the client learns what to fix.</exception>
    public static Task<JsonObject> CallColorMatchAsync(
        EditorDocument document, JsonObject arguments, ICollection<string>? rewrittenAssets = null) =>
        Task.FromResult(ColorMatchTextResult(MatchLayers(document, arguments, rewrittenAssets).ToJsonString()));

    /// <summary>
    /// The tool body: resolves the two layers and the strength, asks
    /// <see cref="ColorMatchTransferLibrary.ApplyColorMatchToLayer"/> for the edit and describes what it
    /// measured and wrote. It edits only the in-memory document; the caller owns validating and saving the
    /// snapshot the same way the other local tools do.
    /// </summary>
    /// <param name="document">The document to edit.</param>
    /// <param name="arguments">The tool call's arguments.</param>
    /// <param name="rewrittenAssets">Optional sink receiving the target layer's PNG name when the match
    /// published new pixels.</param>
    /// <exception cref="ArgumentException">A layer cannot take part in the match, or the arguments name something
    /// that is not a layer, a UUID or a 0-1 strength.</exception>
    public static JsonObject MatchLayers(
        EditorDocument document, JsonObject arguments, ICollection<string>? rewrittenAssets = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        Guid targetLayerId = ReadColorMatchGuid(arguments, "targetLayerId") ?? document.Snapshot.Manifest.ActiveLayerId
            ?? throw new ArgumentException("Pass targetLayerId: the document has no active layer to grade.");
        var target = document.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == targetLayerId)
            ?? throw new ArgumentException($"No layer {ProjectValidator.Uuid(targetLayerId)} is in the open project; call "
                + "get_project_state for the current ids.");
        Guid referenceLayerId = ReadColorMatchGuid(arguments, "referenceLayerId")
            ?? throw new ArgumentException("'referenceLayerId' is required: the raster layer carrying the look that is copied.");
        var reference = document.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == referenceLayerId)
            ?? throw new ArgumentException($"No layer {ProjectValidator.Uuid(referenceLayerId)} is in the open project; call "
                + "get_project_state for the current ids.");
        double strength = ReadColorMatchStrength(arguments, ColorMatchTransferLibrary.DefaultStrength);

        var result = ColorMatchTransferLibrary.ApplyColorMatchToLayer(document, targetLayerId, referenceLayerId, strength)
            ?? throw new ArgumentException($"'{reference.Name}' cannot be matched to '{target.Name}' and nothing was written: the "
                + "target has to be a raster layer with stored pixels that is not locked against pixel or transparency edits, the "
                + "reference has to be a raster layer with stored pixels, and the document cannot be in the middle of a text draft.");

        if (result.Changed && target.ImageFile is { } rewritten) rewrittenAssets?.Add(rewritten);
        return new JsonObject
        {
            ["tool"] = ColorMatchToolName,
            ["targetLayerId"] = ProjectValidator.Uuid(targetLayerId),
            ["targetLayerName"] = target.Name,
            ["referenceLayerId"] = ProjectValidator.Uuid(referenceLayerId),
            ["referenceLayerName"] = reference.Name,
            ["strength"] = JsonValue.Create(strength),
            ["surface"] = new JsonObject
            {
                ["width"] = result.Width,
                ["height"] = result.Height,
            },
            ["changed"] = result.Changed,
            ["targetStats"] = ColorMatchStatsNode(result.Target),
            ["referenceStats"] = ColorMatchStatsNode(result.Reference),
            ["matchedStats"] = ColorMatchStatsNode(result.Matched),
            ["saved"] = ColorMatchRequestedSave(arguments),
            ["note"] = "Every channel is in 8-bit code units, 0-255; Cb and Cr carry the 128 offset, so 128 is neutral. The "
                + "reference only has to be a raster layer with stored pixels, and it may be the target itself, which changes "
                + "nothing. The target kept its id, name, placement, mask, effects and keyframes: only its pixel asset changed, with "
                + "its alpha untouched, so one undo puts the previous asset back. Compare matchedStats with referenceStats: their "
                + "means converge by strength, and a mean that barely moved means the two plates were already close.",
        };
    }

    /// <summary>True unless the caller asked for a dry run, so the host knows whether to write the package.</summary>
    public static bool ColorMatchRequestedSave(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments["save"] is not { } node) return true;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException("'save' must be a boolean.");
    }

    /// <summary>One distribution as the tool reports it: the pixel count, the channel means and the deviations.</summary>
    private static JsonObject ColorMatchStatsNode(ColorDistributionStats stats) => new()
    {
        ["pixelCount"] = stats.PixelCount,
        ["mean"] = new JsonObject
        {
            ["red"] = JsonValue.Create(stats.RedMean),
            ["green"] = JsonValue.Create(stats.GreenMean),
            ["blue"] = JsonValue.Create(stats.BlueMean),
            ["luma"] = JsonValue.Create(stats.LumaMean),
            ["chromaBlue"] = JsonValue.Create(stats.ChromaBlueMean),
            ["chromaRed"] = JsonValue.Create(stats.ChromaRedMean),
        },
        ["standardDeviation"] = new JsonObject
        {
            ["red"] = JsonValue.Create(stats.RedStandardDeviation),
            ["green"] = JsonValue.Create(stats.GreenStandardDeviation),
            ["blue"] = JsonValue.Create(stats.BlueStandardDeviation),
            ["luma"] = JsonValue.Create(stats.LumaStandardDeviation),
            ["chromaBlue"] = JsonValue.Create(stats.ChromaBlueStandardDeviation),
            ["chromaRed"] = JsonValue.Create(stats.ChromaRedStandardDeviation),
        },
    };

    /// <summary>An MCP text result, the envelope every tool in this server answers with.</summary>
    private static JsonObject ColorMatchTextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    /// <summary>An optional layer UUID; a malformed one names the field to fix instead of silently falling back.</summary>
    private static Guid? ReadColorMatchGuid(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text) && Guid.TryParse(text, out var id)) return id;
        throw new ArgumentException($"'{name}' must be a layer UUID.");
    }

    /// <summary>
    /// The blend, refused with its range rather than clamped behind the caller's back. Both spellings a client
    /// sends are read: a fraction, and a whole number like 1, which JSON distinguishes but a strength does not.
    /// </summary>
    private static double ReadColorMatchStrength(JsonObject arguments, double fallback)
    {
        if (arguments["strength"] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number) && double.IsFinite(number)) return CheckedStrength(number);
            if (value.TryGetValue(out int whole)) return CheckedStrength(whole);
        }
        throw new ArgumentException(StrengthRangeMessage);
    }

    /// <summary>One already-parsed strength; outside the range it names the field instead of clamping.</summary>
    private static double CheckedStrength(double strength) =>
        strength >= ColorMatchTransferLibrary.MinStrength && strength <= ColorMatchTransferLibrary.MaxStrength
            ? strength
            : throw new ArgumentException(StrengthRangeMessage);
}
