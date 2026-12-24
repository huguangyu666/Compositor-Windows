using System.Globalization;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_chroma_key</c> tool: cut a green screen, a blue screen or a custom color out of one raster
/// layer of the project opened with <c>open_project</c>, with <see cref="ChromaKeyAndDespillLibrary"/> doing
/// the pixel work.
/// <para>
/// Like <c>editor_extract_palette</c> and <c>editor_apply_film_lut</c>, this is a local library call rather
/// than a live-editor command: it acts on the document the package tools already have open and never needs
/// the app running. The tool body is pure argument handling and dispatch — it never touches the file system —
/// which is what lets the host keep the same load, validate, digest-guarded save sequence the other local
/// tools use. One call publishes exactly one undoable step, replacing the layer's pixel asset with a
/// transparent one at the same size and placement, so nothing in the picture moves.
/// </para>
/// <para>
/// The reply reports the key that was used and what actually happened to the pixels — how many landed fully
/// transparent, how many in the feathered edge and how many stayed opaque — so an agent can tell a clean
/// plate from a key that cut the subject. When the layer holds nothing of the key's hue the reply says
/// <c>changed: false</c> and no history step is added.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the finishing surface is grouped under, the same
/// way <see cref="PaletteHarmonyTools"/> and <see cref="AudioMixTools"/> do. Registering it takes two edits
/// in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.ChromaKeyTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsChromaKeyTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var rewritten = new HashSet&lt;string&gt;(StringComparer.Ordinal);
///     var answer = await EditorTools.CallChromaKeyAsync(document, arguments, rewritten);
///     ProjectValidator.Validate(document.Snapshot.Manifest);
///     if (EditorTools.ChromaKeyRequestedSave(arguments)) await SaveAsync(document.Snapshot, rewritten);
///     return answer;
/// }
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string ChromaKeyToolName = "editor_chroma_key";

    /// <summary>The two ready-made screen colors, in the order the schema lists them.</summary>
    private const string GreenScreenPreset = "green", BlueScreenPreset = "blue", CustomPreset = "custom";

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> ChromaKeyTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = ChromaKeyToolName,
            ["description"] = "Cut a green screen, a blue screen or a custom color out of one raster layer of the project opened "
                + "with open_project, suppress the screen's spill and write the result as the layer's new transparent asset in one "
                + "undoable step. preset picks the screen color: green (the default) cuts pure green, blue cuts pure blue, and custom "
                + "takes keyColor as #RRGGBB. Similarity is the radius that is cut to nothing and smoothness the feathered band above it; both "
                + "are measured in units of the key's own chrominance, so a pixel's brightness does not change the matte and the same "
                + "numbers work for every key color. despillStrength, 0-1, removes the spill: wherever the key's own channel sits above both "
                + "of the other two it is pulled down to the brighter of them, so green bounce on skin, hair and wardrobe goes neutral while "
                + "red, warm, teal and olive tones keep their color. Also "
                + "reports how many pixels came out transparent, feathered and opaque, so a cut that took the subject is visible in the "
                + "reply. A layer with no stored pixels, a folder, an adjustment row, editable text, a shape, a web scene and a layer "
                + "locked against pixel or transparency edits are refused with nothing written. Reads the package opened with open_project "
                + "and writes it back with the digest guard; save=false only reports what the key would do. No running editor, upload or "
                + "cloud request is needed.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["layerId"] = Field("string", "Raster layer UUID whose pixels should be keyed. A group, an adjustment row, editable "
                        + "text, a shape or a web scene is refused: those carry editable content a pixel edit would retire."),
                    ["preset"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(GreenScreenPreset, BlueScreenPreset, CustomPreset),
                        ["default"] = GreenScreenPreset,
                        ["description"] = "green: pure green screen, the default. blue: pure blue screen, same tolerance. custom: the color "
                            + "in keyColor.",
                    },
                    ["keyColor"] = Field("string", "custom only, and required there: the screen color as #RRGGBB, for example #00FF00. A "
                        + "neutral gray has no chrominance to key against and is refused."),
                    ["similarity"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = ChromaKeyAndDespillLibrary.MinSimilarity,
                        ["maximum"] = ChromaKeyAndDespillLibrary.MaxSimilarity,
                        ["default"] = ChromaKeyAndDespillLibrary.DefaultSimilarity,
                        ["description"] = "Radius cut to fully transparent, in units of the key's chrominance. Higher removes more of the "
                            + "screen and more of an unevenly lit one; the default covers a cyclorama that falls off toward the corners.",
                    },
                    ["smoothness"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = ChromaKeyAndDespillLibrary.MinSmoothness,
                        ["maximum"] = ChromaKeyAndDespillLibrary.MaxSmoothness,
                        ["default"] = ChromaKeyAndDespillLibrary.DefaultSmoothness,
                        ["description"] = "Width of the feathered band above similarity, in the same units. It is what keeps a hair edge a "
                            + "gradient; zero leaves a hard cut.",
                    },
                    ["despillStrength"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = ChromaKeyAndDespillLibrary.MinDespillStrength,
                        ["maximum"] = ChromaKeyAndDespillLibrary.MaxDespillStrength,
                        ["default"] = ChromaKeyAndDespillLibrary.DefaultDespillStrength,
                        ["description"] = "How much of each remaining pixel's key-colored chrominance is removed, 0-1. 1 takes all of it "
                            + "out, 0 leaves the spill exactly where it was.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["default"] = true,
                        ["description"] = "False keys the layer and reports the result but writes nothing, so a client can inspect the "
                            + "counts before committing.",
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
    public static bool IsChromaKeyTool(string name) => string.Equals(name, ChromaKeyToolName, StringComparison.Ordinal);

    /// <summary>
    /// The MCP entry point: validates the arguments, keys one layer of <paramref name="document"/> and answers
    /// with the MCP result envelope. It edits the in-memory document only; the caller validates and saves the
    /// snapshot, which is what keeps this file free of file-system state.
    /// </summary>
    /// <param name="document">The document the package tools already have open.</param>
    /// <param name="arguments">The tool call's arguments.</param>
    /// <param name="rewrittenAssets">Optional sink the layer's own PNG name is added to when the pixels really
    /// changed, so the host names exactly that one file as rewritten in its save and leaves every other asset
    /// on disk untouched.</param>
    /// <exception cref="ArgumentException">The layer cannot be keyed, the key color is neutral, or a fraction is
    /// out of range, so the client learns what to fix.</exception>
    public static Task<JsonObject> CallChromaKeyAsync(
        EditorDocument document, JsonObject arguments, ICollection<string>? rewrittenAssets = null) =>
        Task.FromResult(ChromaKeyTextResult(KeyLayer(document, arguments, rewrittenAssets).ToJsonString()));

    /// <summary>
    /// The tool body: resolves the screen color and the dials, asks
    /// <see cref="ChromaKeyAndDespillLibrary.ApplyChromaKeyToLayer"/> for the edit and describes what it did. It
    /// edits only the in-memory document; the caller owns validating and saving the snapshot the same way the
    /// other local tools do.
    /// </summary>
    /// <param name="document">The document to edit.</param>
    /// <param name="arguments">The tool call's arguments.</param>
    /// <param name="rewrittenAssets">Optional sink receiving the layer's PNG name when the key published pixels.</param>
    /// <exception cref="ArgumentException">The layer cannot be keyed, the key color is neutral, or the arguments
    /// name something that is not a layer, a preset, a #RRGGBB color or a 0-1 fraction.</exception>
    public static JsonObject KeyLayer(EditorDocument document, JsonObject arguments, ICollection<string>? rewrittenAssets = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        Guid layerId = ReadChromaKeyGuid(arguments, "layerId")
            ?? throw new ArgumentException("'layerId' is required: the raster layer whose pixels should be keyed.");
        var layer = document.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId)
            ?? throw new ArgumentException($"No layer {ProjectValidator.Uuid(layerId)} is in the open project; call "
                + "get_project_state for the current ids.");

        string preset = ReadChromaKeyString(arguments, "preset") ?? GreenScreenPreset;
        if (preset is not (GreenScreenPreset or BlueScreenPreset or CustomPreset))
            throw new ArgumentException($"'preset' must be {GreenScreenPreset}, {BlueScreenPreset} or {CustomPreset}; "
                + $"'{preset}' was requested.");

        ColorRgba keyColor = preset switch
        {
            GreenScreenPreset => ChromaKeyAndDespillLibrary.GreenKeyColor,
            BlueScreenPreset => ChromaKeyAndDespillLibrary.BlueKeyColor,
            _ => ReadChromaKeyColor(arguments),
        };
        var options = new ChromaKeyOptions
        {
            KeyColor = keyColor,
            Similarity = ReadChromaKeyFraction(arguments, "similarity", ChromaKeyAndDespillLibrary.DefaultSimilarity,
                ChromaKeyAndDespillLibrary.MinSimilarity, ChromaKeyAndDespillLibrary.MaxSimilarity),
            Smoothness = ReadChromaKeyFraction(arguments, "smoothness", ChromaKeyAndDespillLibrary.DefaultSmoothness,
                ChromaKeyAndDespillLibrary.MinSmoothness, ChromaKeyAndDespillLibrary.MaxSmoothness),
            DespillStrength = ReadChromaKeyFraction(arguments, "despillStrength",
                ChromaKeyAndDespillLibrary.DefaultDespillStrength, ChromaKeyAndDespillLibrary.MinDespillStrength,
                ChromaKeyAndDespillLibrary.MaxDespillStrength),
        };

        var result = ChromaKeyAndDespillLibrary.ApplyChromaKeyToLayer(document, layerId, options)
            ?? throw new ArgumentException($"'{layer.Name}' cannot be keyed and nothing was written: it has to be a raster layer "
                + "with stored pixels that is not locked against pixel or transparency edits, and the document cannot be in the middle "
                + "of a text draft.");

        var stats = result.Stats;
        if (result.Changed && layer.ImageFile is { } rewritten) rewrittenAssets?.Add(rewritten);
        return new JsonObject
        {
            ["tool"] = ChromaKeyToolName,
            ["layerId"] = ProjectValidator.Uuid(result.LayerId),
            ["layerName"] = layer.Name,
            ["key"] = new JsonObject
            {
                ["preset"] = preset,
                ["hex"] = PaletteHarmonyLibrary.HexOf(keyColor),
                ["color"] = new JsonArray(
                    JsonValue.Create(options.KeyColor.Red),
                    JsonValue.Create(options.KeyColor.Green),
                    JsonValue.Create(options.KeyColor.Blue)),
            },
            ["options"] = new JsonObject
            {
                ["similarity"] = JsonValue.Create(options.Similarity),
                ["smoothness"] = JsonValue.Create(options.Smoothness),
                ["despillStrength"] = JsonValue.Create(options.DespillStrength),
            },
            ["surface"] = new JsonObject
            {
                ["width"] = result.Width,
                ["height"] = result.Height,
            },
            ["changed"] = result.Changed,
            ["stats"] = new JsonObject
            {
                ["keyedTransparentPixels"] = stats.KeyedTransparentPixels,
                ["edgeFeatherPixels"] = stats.EdgeFeatherPixels,
                ["opaquePixels"] = stats.OpaquePixels,
                ["totalPixels"] = stats.TotalPixels,
                ["keyedShare"] = JsonValue.Create(stats.KeyedShare),
            },
            ["saved"] = ChromaKeyRequestedSave(arguments),
            ["note"] = "The layer keeps its id, name, placement, mask, effects and keyframes: only its pixel asset changed, at its own "
                + "size, so one undo puts the previous asset back. Keyed pixels are fully transparent, feathered pixels are the "
                + "transition and opaque pixels are the subject; a keyedShare near 1 means the screen really was the background, and "
                + "one near 0 means the key found nothing or the tolerance is too tight.",
        };
    }

    /// <summary>True unless the caller asked for a dry run, so the host knows whether to write the package.</summary>
    public static bool ChromaKeyRequestedSave(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments["save"] is not { } node) return true;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException("'save' must be a boolean.");
    }

    /// <summary>An MCP text result, the envelope every tool in this server answers with.</summary>
    private static JsonObject ChromaKeyTextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    /// <summary>An optional layer UUID; a malformed one names the field to fix instead of silently falling back.</summary>
    private static Guid? ReadChromaKeyGuid(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text) && Guid.TryParse(text, out var id)) return id;
        throw new ArgumentException($"'{name}' must be a layer UUID.");
    }

    private static string? ReadChromaKeyString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text.Trim();
        throw new ArgumentException($"'{name}' must be a string.");
    }

    /// <summary>
    /// The <c>custom</c> screen color as straight 0-1 sRGB. Both spellings an agent is likely to send are read:
    /// <c>#RRGGBB</c> and a flat <c>[r, g, b]</c> triplet of 0-255 bytes.
    /// </summary>
    private static ColorRgba ReadChromaKeyColor(JsonObject arguments)
    {
        if (arguments["keyColor"] is not { } node)
            throw new ArgumentException("preset 'custom' needs 'keyColor': pass the screen color as #RRGGBB, for example #00FF00.");
        if (node is JsonValue value && value.TryGetValue(out string? text))
        {
            string hex = text.TrimStart('#');
            if (hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int packed))
            {
                return new ColorRgba(
                    ((packed >> 16) & 0xFF) / 255.0, ((packed >> 8) & 0xFF) / 255.0, (packed & 0xFF) / 255.0);
            }
            throw new ArgumentException($"'keyColor' must be a #RRGGBB color; '{text}' was requested.");
        }
        if (node is JsonArray array && array.Count == 3 && array.All(entry => entry is JsonValue))
        {
            var channels = new double[3];
            for (int index = 0; index < 3; index++)
            {
                if (!array[index]!.AsValue().TryGetValue(out double channel) || !double.IsFinite(channel))
                    throw new ArgumentException("'keyColor' must be three finite numbers when it is not a #RRGGBB color.");
                channels[index] = channel;
            }
            // 0-255 bytes are what an agent reads off an image; 0-1 fractions are read as fractions.
            double scale = channels.Max() > 1 ? 255.0 : 1.0;
            return new ColorRgba(channels[0] / scale, channels[1] / scale, channels[2] / scale);
        }
        throw new ArgumentException("'keyColor' must be a #RRGGBB color or three 0-255 channels.");
    }

    /// <summary>One dial, refused with the field's range rather than clamped behind the caller's back.</summary>
    private static double ReadChromaKeyFraction(JsonObject arguments, string name, double fallback, double min, double max)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)
            && number >= min && number <= max) return number;
        throw new ArgumentException($"'{name}' must be a finite number from {min} through {max}.");
    }
}
