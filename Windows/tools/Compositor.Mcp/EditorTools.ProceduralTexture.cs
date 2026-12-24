using System.Globalization;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_procedural_texture</c> tool: one procedural material plate per call, rasterized by
/// <see cref="ProceduralTextureLibrary"/> — a brushed metal sheet, aged paper grain, a comic halftone
/// dot screen, or a precision blueprint grid. Nothing is downloaded and no editor process is needed:
/// the tool reads the <c>.comp</c> package named by <c>projectPath</c>, applies the texture on a forked
/// document, validates the manifest and saves it with the same digest guard the other package tools
/// use, so a package another writer moved on disk since it was read is refused instead of overwritten.
/// <para>
/// The library closes every clip on <c>[startFrame, endFrame)</c>, so the new layer renders on exactly
/// the requested frames and the pixels of a neighboring shot are never touched. The whole texture is
/// one undoable step in the editor, the plate is an ordinary editable raster layer afterwards, and a
/// refused request writes nothing at all.
/// </para>
/// <para>
/// This file declares the <c>EditorTools</c> partial class the way <c>EditorTools.Atmosphere.cs</c>
/// does, so a server that keeps its catalog elsewhere can list and dispatch the tool without
/// duplicating the schema or the argument reading. Registering it takes two lines in <c>Program.cs</c>:
/// the <c>foreach (var tool in EditorTools.ProceduralTextureTools())</c> loop that appends to
/// <c>result["tools"]</c> in <c>ToolsList</c>, and
/// <c>if (name == EditorTools.ProceduralTextureToolName) return await EditorTools.CallProceduralTextureAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c>, because that fallback expects a live
/// editor pipe and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string ProceduralTextureToolName = "editor_procedural_texture";

    /// <summary>The four textures, in the words the schema advertises.</summary>
    public static readonly string[] ProceduralTextures =
        ["brushedMetal", "vintagePaper", "comicHalftone", "blueprintGrid"];

    /// <summary>
    /// The tool's schema, kept apart from <see cref="CallProceduralTextureAsync"/> so a catalog in
    /// another file can list the tool without repeating the description.
    /// </summary>
    public static IEnumerable<JsonObject> ProceduralTextureTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        static JsonObject Bounded(string type, double minimum, double maximum, double value, string description) => new()
        {
            ["type"] = type, ["minimum"] = minimum, ["maximum"] = maximum, ["default"] = value, ["description"] = description,
        };
        static JsonObject Color(string description) => new()
        {
            ["type"] = "object",
            ["description"] = description,
            ["properties"] = new JsonObject
            {
                ["red"] = Bounded("number", 0, 1, .5, "Red channel."),
                ["green"] = Bounded("number", 0, 1, .5, "Green channel."),
                ["blue"] = Bounded("number", 0, 1, .5, "Blue channel."),
            },
            ["required"] = new JsonArray("red", "green", "blue"),
            ["additionalProperties"] = false,
        };

        yield return new JsonObject
        {
            ["name"] = ProceduralTextureToolName,
            ["description"] = "Add one deterministic procedural texture to a shot of a saved .comp project as an editable raster layer, then save it. "
                + "The plate is generated from arithmetic — no stock asset, no download, no running editor — and is an ordinary layer afterwards: "
                + "reorder it, retime it, blend it, grade it or delete it, and one Undo removes the whole plate. textures: brushedMetal is a "
                + "polished sheet with fine horizontal brush striations, two soft highlights and a few hairline scratches (baseColor, "
                + "streakIntensity, seed). vintagePaper is aged warm stock with broad foxing, paper fiber tooth, a darkened border and dust "
                + "(paperTint, grainAmount, seed). comicHalftone is a 45 degree comic dot screen whose dots swell along a diagonal tone ramp over "
                + "a printed sheet (dotColor, bgColor, cellSizePx, dotRadiusRatio). blueprintGrid is a cyanotype sheet with a heavy engineering "
                + "lattice, faint subdivisions and a drawn border frame (majorGridPx, minorSubdivisions, bgColor, lineColor). Every clip is "
                + "closed on [startFrame, endFrame), so frames before or after are byte identical to the untouched shot. Refusals are explicit "
                + "and write nothing: a span shorter than two frames, a color channel outside 0-1, a cell size or subdivision count outside its "
                + "range, or a canvas the document pixel budget cannot afford. A NaN or infinite number falls back to its documented default and "
                + "a finite one outside its range is clamped. Reads and saves the package in this server, so get_project_state afterwards shows "
                + "the new layer.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to add the texture to."),
                    ["texture"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(ProceduralTextures.Select(texture => (JsonNode?)JsonValue.Create(texture)).ToArray()),
                        ["description"] = "brushedMetal, vintagePaper, comicHalftone or blueprintGrid. "
                            + "Each texture reads only its own fields; the others are ignored.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0,
                        ["maximum"] = ProjectTimeline.MaxFrames - ProceduralTextureLibrary.MinimumClipFrames,
                        ["description"] = "First frame the plate is visible on, inclusive.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = ProceduralTextureLibrary.MinimumClipFrames,
                        ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "Frame the plate ends before, exclusive. The clip is [startFrame, endFrame) and must hold "
                            + $"at least {ProceduralTextureLibrary.MinimumClipFrames} frames.",
                    },
                    ["baseColor"] = Color("brushedMetal: sRGB tint of the metal; defaults to a neutral aluminum. The highlight and shade ramp "
                        + "multiply into it, so a mid gray reads as steel and a warm one as brass."),
                    ["streakIntensity"] = Bounded("number", ProceduralTextureLibrary.MinStreakIntensity,
                        ProceduralTextureLibrary.MaxStreakIntensity, ProceduralTextureLibrary.DefaultStreakIntensity,
                        "brushedMetal: brush strength. Zero paints a plain plate, the top of the range a heavily grained one."),
                    ["paperTint"] = Color("vintagePaper: sRGB tint of the stock; defaults to a warm yellowed cream."),
                    ["grainAmount"] = Bounded("number", ProceduralTextureLibrary.MinGrainAmount,
                        ProceduralTextureLibrary.MaxGrainAmount, ProceduralTextureLibrary.DefaultGrainAmount,
                        "vintagePaper: fiber and tooth strength. Zero paints smooth stock."),
                    ["dotColor"] = Color("comicHalftone: sRGB ink color; defaults to comic black."),
                    ["bgColor"] = Color("comicHalftone and blueprintGrid: sRGB color of the sheet the plate is printed on. "
                        + "comicHalftone defaults to warm paper white, blueprintGrid to cyanotype blue."),
                    ["cellSizePx"] = Bounded("integer", ProceduralTextureLibrary.MinCellSizePx,
                        ProceduralTextureLibrary.MaxCellSizePx, ProceduralTextureLibrary.DefaultCellSizePx,
                        "comicHalftone: screen pitch in document pixels. A smaller cell is a finer screen."),
                    ["dotRadiusRatio"] = Bounded("number", ProceduralTextureLibrary.MinDotRadiusRatio,
                        ProceduralTextureLibrary.MaxDotRadiusRatio, ProceduralTextureLibrary.DefaultDotRadiusRatio,
                        "comicHalftone: largest dot radius as a fraction of the cell's half diagonal. A full dot merges its cell into "
                        + "solid ink at the dark end of the ramp."),
                    ["majorGridPx"] = Bounded("integer", ProceduralTextureLibrary.MinMajorGridPx,
                        ProceduralTextureLibrary.MaxMajorGridPx, ProceduralTextureLibrary.DefaultMajorGridPx,
                        "blueprintGrid: pitch of the heavy lattice in document pixels."),
                    ["minorSubdivisions"] = Bounded("integer", ProceduralTextureLibrary.MinMinorSubdivisions,
                        ProceduralTextureLibrary.MaxMinorSubdivisions, ProceduralTextureLibrary.DefaultMinorSubdivisions,
                        "blueprintGrid: faint subdivisions per heavy cell. A pitch too fine to rasterize drops the minor family."),
                    ["lineColor"] = Color("blueprintGrid: sRGB line color; defaults to pale cyan."),
                    ["seed"] = new JsonObject
                    {
                        ["type"] = "integer", ["default"] = ProceduralTextureLibrary.DefaultSeed,
                        ["description"] = "brushedMetal and vintagePaper: deterministic seed. The same seed reproduces the same "
                            + "striations, scratches, foxing, fiber and dust.",
                    },
                    ["opacity"] = Bounded("number", ProceduralTextureLibrary.MinOpacity, ProceduralTextureLibrary.MaxOpacity,
                        ProceduralTextureLibrary.DefaultMetalOpacity,
                        "Layer opacity, so the plate stays retunable in the editor. Defaults: brushedMetal 1, vintagePaper .85, "
                        + "comicHalftone .45, blueprintGrid 1."),
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False builds and validates the plate but writes nothing, so a client can inspect the "
                            + "reply before committing.",
                    },
                },
                ["required"] = new JsonArray("projectPath", "texture", "startFrame", "endFrame"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Runs the tool. The package is read, the texture is applied to a fork of the document, the manifest
    /// is validated, and (unless <c>save</c> is false) the package is written atomically with the digest it
    /// carried before it was read. Every refusal happens before the document is touched, so a failed call
    /// leaves the project exactly as it was.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing, malformed, names an unknown texture, or
    /// the library refused the canvas, the range, a color or a pitch.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the resulting manifest is
    /// invalid.</exception>
    /// <exception cref="IOException">The package cannot be read or written.</exception>
    public static async Task<JsonObject> CallProceduralTextureAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadProceduralString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to add the texture to.");
        string requested = ReadProceduralString(arguments, "texture")
            ?? throw new ArgumentException("Pass a texture: " + string.Join(", ", ProceduralTextures) + ".");
        string texture = ProceduralTextureName(requested)
            ?? throw new ArgumentException($"'{requested}' is not a procedural texture; use "
                + string.Join(", ", ProceduralTextures) + ".");
        int startFrame = ReadProceduralInteger(arguments, "startFrame", 0);
        int endFrame = ReadProceduralInteger(arguments, "endFrame", startFrame + ProceduralTextureLibrary.MinimumClipFrames);
        bool save = ReadProceduralFlag(arguments, "save", true);

        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");

        // Capture the package before reading it: a writer racing this call makes the save refuse rather
        // than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var existing = snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
        var document = new EditorDocument(snapshot);

        ProjectLayerRecord? created = texture switch
        {
            "brushedMetal" => ProceduralTextureLibrary.AddBrushedMetalTexture(document, startFrame, endFrame,
                ReadProceduralColor(arguments, "baseColor"),
                ReadProceduralNumber(arguments, "streakIntensity", ProceduralTextureLibrary.DefaultStreakIntensity),
                ReadProceduralInteger(arguments, "seed", ProceduralTextureLibrary.DefaultSeed),
                ReadProceduralNumber(arguments, "opacity", ProceduralTextureLibrary.DefaultMetalOpacity)),
            "vintagePaper" => ProceduralTextureLibrary.AddVintagePaperTexture(document, startFrame, endFrame,
                ReadProceduralColor(arguments, "paperTint"),
                ReadProceduralNumber(arguments, "grainAmount", ProceduralTextureLibrary.DefaultGrainAmount),
                ReadProceduralInteger(arguments, "seed", ProceduralTextureLibrary.DefaultSeed),
                ReadProceduralNumber(arguments, "opacity", ProceduralTextureLibrary.DefaultPaperOpacity)),
            "comicHalftone" => ProceduralTextureLibrary.AddComicHalftoneTexture(document, startFrame, endFrame,
                ReadProceduralColor(arguments, "dotColor"),
                ReadProceduralColor(arguments, "bgColor"),
                ReadProceduralInteger(arguments, "cellSizePx", ProceduralTextureLibrary.DefaultCellSizePx),
                ReadProceduralNumber(arguments, "dotRadiusRatio", ProceduralTextureLibrary.DefaultDotRadiusRatio),
                ReadProceduralNumber(arguments, "opacity", ProceduralTextureLibrary.DefaultHalftoneOpacity)),
            _ => ProceduralTextureLibrary.AddBlueprintGridTexture(document, startFrame, endFrame,
                ReadProceduralInteger(arguments, "majorGridPx", ProceduralTextureLibrary.DefaultMajorGridPx),
                ReadProceduralInteger(arguments, "minorSubdivisions", ProceduralTextureLibrary.DefaultMinorSubdivisions),
                ReadProceduralColor(arguments, "bgColor"),
                ReadProceduralColor(arguments, "lineColor"),
                ReadProceduralNumber(arguments, "opacity", ProceduralTextureLibrary.DefaultBlueprintOpacity)),
        };
        if (created is null)
            throw new ArgumentException($"The {texture} texture was refused and nothing was written: {ProceduralTextureRefusal(texture)}");

        var applied = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(applied.Manifest);

        var added = applied.Manifest.Layers.Where(layer => !existing.Contains(layer.Id)).ToArray();
        var tracks = applied.Manifest.Timeline?.Tracks ?? [];
        if (save)
        {
            // Everything the package already held is still on disk with these bytes; only the plate's new
            // PNG has to be encoded. Passing the new file here instead (as rewritten) would skip exactly
            // the asset the manifest is about to name.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(applied, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        var layerIds = new JsonArray(added.Select(layer => (JsonNode?)JsonValue.Create(ProjectValidator.Uuid(layer.Id))).ToArray());
        var layerNames = new JsonArray(added.Select(layer => (JsonNode?)JsonValue.Create(layer.Name)).ToArray());
        var clip = tracks.FirstOrDefault(track => track.LayerId == added[0].Id);
        var result = new JsonObject
        {
            ["tool"] = ProceduralTextureToolName,
            ["texture"] = texture,
            ["projectPath"] = projectPath,
            ["layerIds"] = layerIds,
            ["layerNames"] = layerNames,
            ["createdLayerId"] = ProjectValidator.Uuid(created.Id),
            ["createdLayerName"] = created.Name,
            ["inFrame"] = clip?.InFrame ?? startFrame,
            ["outFrame"] = clip?.OutFrame ?? endFrame,
            ["frames"] = (clip?.OutFrame ?? endFrame) - (clip?.InFrame ?? startFrame),
            ["opacity"] = created.Opacity ?? 1,
            ["layerCount"] = applied.Manifest.Layers.Count,
            ["canvas"] = new JsonObject { ["width"] = applied.Manifest.Width, ["height"] = applied.Manifest.Height },
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. The texture is on top of the stack, its clip spans exactly the requested range, and it is an ordinary editable raster layer."
                : "Dry run: the texture was generated and the manifest validated, but nothing was written.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.ToJsonString() }),
        };
    }

    /// <summary>The canonical texture name, or <see langword="null"/> when the text names no texture.</summary>
    private static string? ProceduralTextureName(string? texture) => texture?.Trim().ToLowerInvariant() switch
    {
        "brushedmetal" or "brushed-metal" or "brushed" or "metal" or "steel" or "aluminum" => "brushedMetal",
        "vintagepaper" or "vintage-paper" or "paper" or "grain" or "aged" => "vintagePaper",
        "comichalftone" or "comic-halftone" or "halftone" or "comic" or "dots" or "screen" => "comicHalftone",
        "blueprintgrid" or "blueprint-grid" or "blueprint" or "grid" or "technical" => "blueprintGrid",
        _ => null,
    };

    /// <summary>The exact limits a refused call broke, so the client can fix the arguments in one round.</summary>
    private static string ProceduralTextureRefusal(string texture) => texture switch
    {
        "brushedMetal" =>
            $"the span must hold {ProceduralTextureLibrary.MinimumClipFrames}–{ProjectTimeline.MaxFrames} frames inside the timeline, "
            + "every baseColor channel from 0 to 1, "
            + $"streakIntensity {ProceduralRange(ProceduralTextureLibrary.MinStreakIntensity, ProceduralTextureLibrary.MaxStreakIntensity)}, "
            + "and the canvas must fit the document pixel budget.",
        "vintagePaper" =>
            $"the span must hold {ProceduralTextureLibrary.MinimumClipFrames}–{ProjectTimeline.MaxFrames} frames inside the timeline, "
            + "every paperTint channel from 0 to 1, "
            + $"grainAmount {ProceduralRange(ProceduralTextureLibrary.MinGrainAmount, ProceduralTextureLibrary.MaxGrainAmount)}, "
            + "and the canvas must fit the document pixel budget.",
        "comicHalftone" =>
            $"the span must hold {ProceduralTextureLibrary.MinimumClipFrames}–{ProjectTimeline.MaxFrames} frames inside the timeline, "
            + "every dotColor and bgColor channel from 0 to 1, "
            + $"cellSizePx {ProceduralTextureLibrary.MinCellSizePx}–{ProceduralTextureLibrary.MaxCellSizePx}, "
            + "and the canvas must fit the document pixel budget.",
        _ =>
            $"the span must hold {ProceduralTextureLibrary.MinimumClipFrames}–{ProjectTimeline.MaxFrames} frames inside the timeline, "
            + "every bgColor and lineColor channel from 0 to 1, "
            + $"majorGridPx {ProceduralTextureLibrary.MinMajorGridPx}–{ProceduralTextureLibrary.MaxMajorGridPx}, "
            + $"minorSubdivisions {ProceduralTextureLibrary.MinMinorSubdivisions}–{ProceduralTextureLibrary.MaxMinorSubdivisions}, "
            + "and the canvas must fit the document pixel budget.",
    };

    /// <summary>A culture-stable "min–max" pair for the reply text.</summary>
    private static string ProceduralRange(double minimum, double maximum) =>
        string.Create(CultureInfo.InvariantCulture, $"{minimum}–{maximum}");

    private static string? ReadProceduralString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadProceduralInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 48.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && double.IsFinite(number) && Math.Abs(number - Math.Round(number)) < 1e-9)
                return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadProceduralNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number) && double.IsFinite(number)) return number;
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide)) return wide;
        }
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadProceduralFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    /// <summary>The optional sRGB color: all three channels, or nothing at all.</summary>
    private static ColorRgba? ReadProceduralColor(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is not JsonObject color
            || !TryReadProceduralChannel(color["red"], out double red)
            || !TryReadProceduralChannel(color["green"], out double green)
            || !TryReadProceduralChannel(color["blue"], out double blue))
            throw new ArgumentException($"'{name}' must be an object with red, green and blue channels from 0 to 1.");
        return new ColorRgba(red, green, blue);
    }

    /// <summary>One 0–1 color channel, accepting the integer spelling a client may send for 0 or 1.</summary>
    private static bool TryReadProceduralChannel(JsonNode? node, out double channel)
    {
        channel = 0;
        if (node is not JsonValue value) return false;
        if (value.TryGetValue(out double number)) channel = number;
        else if (value.TryGetValue(out int integer)) channel = integer;
        else if (value.TryGetValue(out long wide)) channel = wide;
        else return false;
        return double.IsFinite(channel) && channel is >= 0 and <= 1;
    }
}
