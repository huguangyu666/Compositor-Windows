using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_extract_palette</c> tool: the color-harmony half of
/// <see cref="PaletteHarmonyLibrary"/> — extract the dominant colors of a raster layer, receive the
/// complementary and triadic accents plus the recommended high-contrast text color, and optionally
/// publish the same palette as a polished swatch bar at the bottom of the frame — behind one MCP
/// surface.
/// <para>
/// Like <c>editor_vector_badge</c> and <c>editor_film_lut</c>, this is a local library call rather than
/// a live-editor command: it acts on the document the package tools already have open and never needs
/// the app running. The tool body is pure argument handling and dispatch — it never touches the file
/// system — which is what lets the host keep the same load, validate, digest-guarded save sequence the
/// other local tools use. Extraction alone writes nothing; <c>applySwatchBar</c> publishes exactly one
/// undoable step (the layer, its pixels, the timeline and its clip), the layer is clipped strictly
/// inside <c>[startFrame, endFrame)</c> with no keys at all, and every frame outside that window
/// evaluates exactly as it did. Registering it takes two edits in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.PaletteHarmonyTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsPaletteHarmonyTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallPaletteHarmonyAsync(document, arguments);
///     ProjectValidator.Validate(document.Snapshot.Manifest);
///     await SaveAsync(document.Snapshot);
///     return answer;
/// }
/// </code>
/// </para>
/// <para>
/// The palette is advice an agent can act on directly: subtitle fill, a red callout box, a light or a
/// gradient stop. Every color comes back as the straight sRGB channels the other tools take, as their
/// 8-bit bytes, and as uppercase <c>#RRGGBB</c>, so the next call needs no conversion. The swatches are
/// ordered by share, which makes the first one the dominant color, and the accents are normalized into
/// the band where they read as accents instead of disappearing into the plate.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The name this tool is advertised, dispatched and reported under.</summary>
    public const string PaletteHarmonyToolName = "editor_extract_palette";

    /// <summary>Clip length the swatch bar uses when the caller supplies no window.</summary>
    public const int DefaultPaletteFrames = 48;

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> PaletteHarmonyTools()
    {
        yield return new JsonObject
        {
            ["name"] = PaletteHarmonyToolName,
            ["description"] = "Extract the dominant colors of one raster layer of the project opened with open_project, and "
                + "receive the palette an agent needs to color subtitles, callout boxes, lighting and gradients that match the "
                + "plate. Swatches are ordered by share and come back as straight sRGB 0-1, 8-bit rgb and #RRGGBB; the first is "
                + "the dominant color. complementaryAccent is 180 degrees of hue away from it, triadicAccents are 120 and 240 "
                + "degrees away, and recommendedTextColor is white or near-black, whichever clears the higher WCAG contrast "
                + "against the picture's average tone. An achromatic plate has no hue to oppose, so its accent is the opposite "
                + "end of the value scale and triadicAccents is empty. With applySwatchBar the same palette is also published as "
                + "one polished swatch bar at the bottom of the canvas: a translucent slate plate carrying one rounded chip per "
                + "color, placed at the bottom and clipped strictly to [startFrame, endFrame) with no keys, so one Undo removes "
                + "it and no frame outside the window changes. A window shorter than " + PaletteHarmonyLibrary.MinimumClipFrames
                + " frames or past " + ProjectTimeline.MaxFrames + " frames, a color count outside "
                + PaletteHarmonyLibrary.MinimumColorCount + "-" + PaletteHarmonyLibrary.MaximumColorCount + ", a layer with no "
                + "stored pixels, or applySwatchBar with a colorCount other than 5 (the bar is always a five-color card) is "
                + "refused with nothing written. No running editor, upload or cloud request is needed.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["layerId"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Raster layer UUID to analyze. Omit to use the document's active layer.",
                    },
                    ["colorCount"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = PaletteHarmonyLibrary.MinimumColorCount,
                        ["maximum"] = PaletteHarmonyLibrary.MaximumColorCount,
                        ["default"] = PaletteHarmonyLibrary.DefaultColorCount,
                        ["description"] = "How many colors to look for, "
                            + PaletteHarmonyLibrary.MinimumColorCount + "-" + PaletteHarmonyLibrary.MaximumColorCount
                            + ". A flat picture reports fewer swatches instead of duplicates. Must be 5 when applySwatchBar is true.",
                    },
                    ["applySwatchBar"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = false,
                        ["description"] = "Also publish the palette as one swatch-bar layer at the bottom of the canvas, as a "
                            + "single Undo clipped to [startFrame, endFrame). The bar always carries five colors.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "First visible frame of the swatch bar, inclusive. Defaults to 0.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = PaletteHarmonyLibrary.MinimumClipFrames,
                        ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "Frame the swatch bar ends before, exclusive, so its clip is [startFrame, endFrame) "
                            + "and must hold at least " + PaletteHarmonyLibrary.MinimumClipFrames + " frames. Defaults to "
                            + "startFrame + " + DefaultPaletteFrames + ".",
                    },
                    ["durationFrames"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = PaletteHarmonyLibrary.MinimumClipFrames,
                        ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "Clip length used when endFrame is omitted. Defaults to " + DefaultPaletteFrames + " frames.",
                    },
                },
                ["required"] = new JsonArray(),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsPaletteHarmonyTool(string name) => name == PaletteHarmonyToolName;

    /// <summary>
    /// Extracts the palette of one layer of <paramref name="document"/> — and optionally applies the
    /// swatch bar — and answers with the MCP result envelope. It edits the in-memory document only: the
    /// caller validates and saves the snapshot, which is what keeps this file free of file-system state.
    /// Throws <see cref="ArgumentException"/> — which the server reports as <c>-32602 Invalid params</c>
    /// — for a layer that cannot be analyzed or a window that cannot be clipped, so a client learns
    /// what to fix.
    /// </summary>
    public static Task<JsonObject> CallPaletteHarmonyAsync(EditorDocument document, JsonObject arguments) =>
        Task.FromResult(PaletteTextResult(ApplyPaletteHarmony(document, arguments).ToJsonString()));

    /// <summary>
    /// The tool body: validates the arguments, dispatches to <see cref="PaletteHarmonyLibrary"/> and
    /// describes what was read and written. It edits only the in-memory document; the caller owns
    /// validating and saving the snapshot the same way the other local tools do.
    /// </summary>
    /// <exception cref="ArgumentException">The layer cannot be analyzed or the swatch bar was refused.</exception>
    public static JsonObject ApplyPaletteHarmony(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        int colorCount = ReadPaletteInteger(arguments, "colorCount", PaletteHarmonyLibrary.DefaultColorCount);
        if (colorCount is < PaletteHarmonyLibrary.MinimumColorCount or > PaletteHarmonyLibrary.MaximumColorCount)
            throw new ArgumentException($"colorCount must be from {PaletteHarmonyLibrary.MinimumColorCount} to "
                + $"{PaletteHarmonyLibrary.MaximumColorCount}.");
        bool applySwatchBar = ReadPaletteBoolean(arguments, "applySwatchBar", false);
        if (applySwatchBar && colorCount != PaletteHarmonyLibrary.DefaultColorCount)
            throw new ArgumentException("applySwatchBar always publishes a five-color bar: omit colorCount or set it to "
                + PaletteHarmonyLibrary.DefaultColorCount + ".");

        Guid layerId = ReadPaletteGuid(arguments, "layerId") ?? document.Snapshot.Manifest.ActiveLayerId
            ?? throw new ArgumentException("Pass layerId: the document has no active layer to analyze.");
        var layer = document.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId)
            ?? throw new ArgumentException($"No layer '{layerId}' exists in this document.");
        var palette = PaletteHarmonyLibrary.ExtractLayerPalette(document, layerId, colorCount)
            ?? throw new ArgumentException($"'{layer.Name}' has no stored pixels to analyze; choose a raster layer.");

        PaletteSwatchBarResult? bar = null;
        if (applySwatchBar)
        {
            if (palette.Swatches.Count == 0)
                throw new ArgumentException($"'{layer.Name}' has no visible pixels, so there is no palette to show.");
            int startFrame = ReadPaletteInteger(arguments, "startFrame", 0);
            int durationFrames = ReadPaletteInteger(arguments, "durationFrames", DefaultPaletteFrames);
            int? requestedEnd = arguments["endFrame"] is null ? null : ReadPaletteInteger(arguments, "endFrame", 0);
            if (requestedEnd is null && durationFrames < PaletteHarmonyLibrary.MinimumClipFrames)
                throw new ArgumentException($"durationFrames must be at least {PaletteHarmonyLibrary.MinimumClipFrames}.");
            long stop = requestedEnd ?? (long)startFrame + durationFrames;
            if (startFrame < 0 || stop > ProjectTimeline.MaxFrames
                || stop < startFrame + (long)PaletteHarmonyLibrary.MinimumClipFrames)
            {
                throw new ArgumentException($"The window [{startFrame}, {stop}) cannot hold a swatch bar: it must start at 0 "
                    + $"or later, hold at least {PaletteHarmonyLibrary.MinimumClipFrames} frames, and end inside "
                    + $"{ProjectTimeline.MaxFrames} frames. Supply startFrame plus endFrame, or startFrame plus durationFrames.");
            }
            bar = PaletteHarmonyLibrary.ApplyPaletteSwatchBar(document, layerId, startFrame, (int)stop)
                ?? throw new ArgumentException("The swatch bar was refused and nothing was written: the window has to be legal "
                    + "and the canvas has to hold another surface inside the document pixel and layer budgets.");
        }

        var reply = new JsonObject
        {
            ["tool"] = PaletteHarmonyToolName,
            ["layerId"] = ProjectValidator.Uuid(layer.Id),
            ["layerName"] = layer.Name,
            ["colorCount"] = colorCount,
            ["swatchCount"] = palette.Swatches.Count,
            ["swatches"] = PaletteSwatchNodes(palette),
            ["complementaryAccent"] = PaletteColorNode(palette.ComplementaryAccent),
            ["triadicAccents"] = new JsonArray(palette.TriadicAccents
                .Select(accent => (JsonNode?)PaletteColorNode(accent)).ToArray()),
            ["recommendedTextColor"] = PaletteColorNode(palette.RecommendedTextColor),
            ["swatchBar"] = bar is null ? null : new JsonObject
            {
                ["layerId"] = ProjectValidator.Uuid(bar.LayerId),
                ["layerName"] = document.Snapshot.Manifest.Layers
                    .FirstOrDefault(candidate => candidate.Id == bar.LayerId)?.Name ?? string.Empty,
                ["window"] = new JsonObject
                {
                    ["startFrame"] = bar.StartFrame,
                    ["endFrame"] = bar.EndFrame,
                    ["frames"] = bar.EndFrame - bar.StartFrame,
                },
                ["surface"] = new JsonObject
                {
                    ["width"] = document.Snapshot.Images.GetValueOrDefault(bar.LayerId)?.Width ?? 0,
                    ["height"] = document.Snapshot.Images.GetValueOrDefault(bar.LayerId)?.Height ?? 0,
                },
            },
            ["note"] = "Straight sRGB 0-1, 8-bit rgb and #RRGGBB name every color. Swatches are ordered by share and the first "
                + "one is dominant. Extraction alone changes nothing; applySwatchBar publishes one clipped layer as one Undo. "
                + "Save the project to keep the bar.",
        };
        return reply;
    }

    /// <summary>One swatch as the tool reports it, with every spelling an agent might need.</summary>
    private static JsonObject PaletteSwatchNode(int index, PaletteSwatch swatch) => new()
    {
        ["index"] = index,
        ["share"] = JsonValue.Create(swatch.Share),
        ["hex"] = swatch.Hex,
        ["color"] = PaletteNumbers(swatch.Color.Red, swatch.Color.Green, swatch.Color.Blue),
        ["rgb"] = PaletteNumbers(PaletteByteOf(swatch.Color.Red), PaletteByteOf(swatch.Color.Green), PaletteByteOf(swatch.Color.Blue)),
    };

    /// <summary>All swatches, in palette order.</summary>
    private static JsonArray PaletteSwatchNodes(PaletteResult palette)
    {
        var nodes = new JsonArray();
        for (int index = 0; index < palette.Swatches.Count; index++)
            nodes.Add(PaletteSwatchNode(index, palette.Swatches[index]));
        return nodes;
    }

    /// <summary>An accent or text color in the same three spellings a swatch uses.</summary>
    private static JsonObject PaletteColorNode(ColorRgba color) => new()
    {
        ["hex"] = PaletteHarmonyLibrary.HexOf(color),
        ["color"] = PaletteNumbers(color.Red, color.Green, color.Blue),
        ["rgb"] = PaletteNumbers(PaletteByteOf(color.Red), PaletteByteOf(color.Green), PaletteByteOf(color.Blue)),
    };

    /// <summary>A JSON array of numbers, built through <see cref="JsonValue"/> so no numeric type is inferred.</summary>
    private static JsonArray PaletteNumbers(params double[] values) =>
        new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());

    /// <summary>One straight channel rounded to the 8-bit value the color is painted with.</summary>
    private static byte PaletteByteOf(double channel) =>
        (byte)Math.Clamp((int)Math.Round(Math.Clamp(channel, 0, 1) * 255, MidpointRounding.AwayFromZero), 0, 255);

    private static JsonObject PaletteTextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    /// <summary>An optional layer UUID; a malformed one names the field to fix instead of silently falling back.</summary>
    private static Guid? ReadPaletteGuid(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text) && Guid.TryParse(text, out var id))
            return id;
        throw new ArgumentException($"'{name}' must be a layer UUID.");
    }

    private static bool ReadPaletteBoolean(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    private static int ReadPaletteInteger(JsonObject arguments, string name, int fallback)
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
}
