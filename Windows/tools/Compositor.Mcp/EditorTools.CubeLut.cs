using System.Text.Json.Nodes;
using Compositor.Core;
using CubeLut3D = Compositor.Core.Lut.CubeLut3D;
using CubeLutLibrary = Compositor.Core.Lut.CubeLutLibrary;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_cube_lut</c> tool: read, write or apply a standard Adobe/DaVinci <c>.cube</c> 3D
/// LUT without a running editor. Like <c>editor_apply_film_lut</c> and
/// <c>editor_export_video_hq</c>, this one runs inside the server: it reads the saved package,
/// grades the requested raster layer through <see cref="CubeLutLibrary.ApplyLutToLayer"/>, lets
/// <see cref="ProjectValidator.Validate"/> prove the manifest, and writes the result through
/// <see cref="ProjectStore.SaveAsync"/> with the package digest captured before reading, so a
/// package that another writer moved on disk is refused instead of overwritten.
/// <para>
/// Three operations share the one tool. <c>apply</c> grades one layer of a saved project in place
/// and keeps the source pixels only one undo step away. <c>write</c> bakes a built-in look, or
/// re-serializes a parsed table, to a <c>.cube</c> file. <c>inspect</c> reports a table's title,
/// size, domain and entry count. A LUT is supplied exactly one way: a <c>preset</c> id,
/// a <c>cubePath</c> on disk, or inline <c>cubeText</c>.
/// </para>
/// <para>
/// This file extends the same <c>EditorTools</c> partial class the other finishing-surface files
/// extend. Registering the tool takes exactly two edits in <c>Program.cs</c> (outside this file,
/// like every other late-bound tool surface):
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.CubeLutTools()) ((JsonArray)result["tools"]!).Add(tool);
/// // in CallToolAsync, before the editor_ fallback:
/// if (name == EditorTools.CubeLutToolName) return await EditorTools.CallCubeLutAsync(arguments);
/// </code>
/// The <c>editor_</c> fallback expects a live editor pipe, so without the second line the server
/// would answer "unknown editor tool" for this one.
/// </para>
/// <para>
/// No upload and no network: every byte comes from the package the caller opened and the
/// <c>.cube</c> file the caller named.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string CubeLutToolName = "editor_cube_lut";

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallCubeLutAsync"/> so a server that keeps
    /// its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> CubeLutTools()
    {
        static JsonObject Field(string type, string description) =>
            new() { ["type"] = type, ["description"] = description };

        var presetIds = new JsonArray(CubeLutLibrary.Presets
            .Select(preset => (JsonNode?)JsonValue.Create(preset.Id)).ToArray());

        yield return new JsonObject
        {
            ["name"] = CubeLutToolName,
            ["description"] = "Read, write or apply a standard Adobe/DaVinci .cube 3D LUT without a running editor. "
                + "operation=apply grades one raster layer of a saved .comp project in place, keeping the layer id, "
                + "placement, mask, effects and keyframes; the rewrite is one Undo and the manifest is validated before "
                + "it is saved atomically with the package digest guard. operation=write bakes a built-in look (or "
                + "re-serializes a supplied cube) to outputPath. operation=inspect reports a table's title, size, "
                + "domain and entry count. Supply exactly one of preset, cubePath or cubeText. The four built-in looks "
                + "are teal-orange (cool teal shadows under warm skin), vintage-warm (amber highlights and milky "
                + "blacks), noir-contrast (monochrome hard S) and bleach-bypass (silver-retained low chroma). "
                + "cubePath reads any standard LUT_3D_SIZE file up to 64 MiB; cubeText parses the same format inline. "
                + "strength blends 0-1 in straight color; alpha is always preserved. No upload, no network, and no "
                + "editor process is required.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray("apply", "write", "inspect"),
                        ["description"] = "apply grades a saved project's layer, write saves a .cube file, inspect reports a table.",
                    },
                    ["projectPath"] = Field("string", "apply: absolute .comp project folder (the folder holding manifest.json)."),
                    ["layerId"] = Field("string", "apply: target raster layer UUID; groups, adjustment layers, editable text, shapes and web scenes are refused."),
                    ["preset"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = presetIds,
                        ["description"] = "A built-in look id. The display spelling (\"Teal & Orange\") and snake case also resolve.",
                    },
                    ["cubePath"] = Field("string", "Absolute path to a standard LUT_3D_SIZE .cube file, at most 64 MiB."),
                    ["cubeText"] = Field("string", "Inline .cube text in the same standard format; useful for a LUT that is not on disk."),
                    ["outputPath"] = Field("string", "write: absolute destination .cube file path; its parent folder must exist."),
                    ["size"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = CubeLutLibrary.MinSize,
                        ["maximum"] = CubeLutLibrary.MaxSize,
                        ["default"] = CubeLutLibrary.DefaultSize,
                        ["description"] = "write/inspect with preset: nodes per axis of the baked table, default 17.",
                    },
                    ["strength"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["default"] = 1.0,
                        ["description"] = "apply: how much of the look is baked into the pixels; 0 changes nothing and 1 is the full look.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "apply: false computes the graded pixels and validates the manifest but writes nothing.",
                    },
                },
                ["required"] = new JsonArray("operation"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false,
                ["destructiveHint"] = true,
                ["idempotentHint"] = false,
                ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Runs the tool. Every refusal happens before the document is touched, so a failed call
    /// leaves the project exactly as it was. An applied grade is saved through the same atomic
    /// manifest-last save every other package tool uses.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing, malformed, names a layer that cannot be graded or supplies a bad LUT.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the graded manifest is invalid.</exception>
    /// <exception cref="IOException">The package or the .cube file cannot be read or written.</exception>
    public static async Task<JsonObject> CallCubeLutAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        string operation = (ReadCubeLutText(arguments, "operation") ?? "apply").ToLowerInvariant();
        return operation switch
        {
            "apply" => await ApplyCubeLutAsync(arguments).ConfigureAwait(false),
            "write" => await WriteCubeLutAsync(arguments).ConfigureAwait(false),
            "inspect" => InspectCubeLut(arguments),
            _ => throw new ArgumentException("operation must be apply, write or inspect."),
        };
    }

    private static async Task<JsonObject> ApplyCubeLutAsync(JsonObject arguments)
    {
        string projectPath = ReadCubeLutText(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to grade.");
        string layerText = ReadCubeLutText(arguments, "layerId")
            ?? throw new ArgumentException("Pass layerId: the raster layer UUID from get_project_state.");
        if (!Guid.TryParse(layerText, out var layerId))
            throw new ArgumentException($"'{layerText}' is not a layer id.");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
        double strength = ReadCubeLutNumber(arguments, "strength", 1.0);
        if (strength is < 0 or > 1)
            throw new ArgumentException("strength must be from 0 to 1; it is the blend baked into the pixels.");
        bool save = ReadCubeLutFlag(arguments, "save", true);
        var lut = ResolveCubeLut(arguments);

        // Capture the package before reading it: a writer racing this call makes the save refuse
        // rather than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var target = snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == layerId)
            ?? throw new ArgumentException($"No layer has id {layerText}; call get_project_state.");
        var document = new EditorDocument(snapshot);

        if (!CubeLutLibrary.CanApplyLutToLayer(document, layerId))
            throw new ArgumentException($"\"{target.Name}\" cannot be graded: choose an ordinary raster layer, "
                + "unlock its pixels and keep the document inside its pixel budget. Folders, adjustment layers, "
                + "editable text, shapes and web scenes are refused because rewriting them would retire their content.");

        // A false result here means the table left every byte identical (an identity table, for
        // one), not that the layer was refused: CanApplyLutToLayer already answered that.
        bool applied = CubeLutLibrary.ApplyLutToLayer(document, layerId, lut, strength);

        var graded = document.Snapshot;
        ProjectValidator.Validate(graded.Manifest);

        if (save && applied)
        {
            // Everything the package already held is still on disk; the rewritten layer's own PNG
            // is the one asset that must be encoded again.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.Id != layerId && layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(graded, projectPath, unchanged,
                cancellation: default, expectedDiskDigest: digest).ConfigureAwait(false);
        }

        var result = new JsonObject
        {
            ["tool"] = CubeLutToolName,
            ["operation"] = "apply",
            ["projectPath"] = projectPath,
            ["targetLayerId"] = ProjectValidator.Uuid(target.Id),
            ["targetLayerName"] = target.Name,
            ["lut"] = CubeLutJson(lut),
            ["strength"] = strength,
            ["applied"] = applied,
            ["saved"] = save && applied,
            ["note"] = applied
                ? (save
                    ? "Saved atomically with the package digest guard. The layer keeps its id, placement, mask and keyframes; "
                        + "one Undo restores its previous pixels."
                    : "Dry run: the graded pixels were computed and the manifest validated, but nothing was written.")
                : "Nothing changed: a zero strength or an identity table leaves every byte as it was, so no history step was added.",
        };
        return AnswerCubeLut(result);
    }

    private static async Task<JsonObject> WriteCubeLutAsync(JsonObject arguments)
    {
        string outputPath = ReadCubeLutText(arguments, "outputPath")
            ?? throw new ArgumentException("Pass outputPath: the absolute .cube file to write.");
        if (Directory.Exists(outputPath))
            throw new ArgumentException($"The output path is a folder, not a file: {outputPath}");
        string? parent = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (parent is null || !Directory.Exists(parent))
            throw new ArgumentException($"No folder exists for the .cube output path: {outputPath}");

        var lut = ResolveCubeLut(arguments);
        string text = CubeLutLibrary.FormatCube(lut);
        await File.WriteAllTextAsync(outputPath, text).ConfigureAwait(false);
        long bytes = new FileInfo(outputPath).Length;

        return AnswerCubeLut(new JsonObject
        {
            ["tool"] = CubeLutToolName,
            ["operation"] = "write",
            ["outputPath"] = Path.GetFullPath(outputPath),
            ["lut"] = CubeLutJson(lut),
            ["bytes"] = JsonValue.Create(bytes),
            ["note"] = "Wrote the standard header and every node with the red axis fastest; parsing the file returns the same table.",
        });
    }

    private static JsonObject InspectCubeLut(JsonObject arguments)
    {
        var lut = ResolveCubeLut(arguments);
        return AnswerCubeLut(new JsonObject
        {
            ["tool"] = CubeLutToolName,
            ["operation"] = "inspect",
            ["lut"] = CubeLutJson(lut),
            ["note"] = "A table is N x N x N RGB nodes in red-fastest order; DOMAIN_MIN/DOMAIN_MAX describe the input range.",
        });
    }

    /// <summary>
    /// Resolves exactly one of <c>preset</c>, <c>cubePath</c> or <c>cubeText</c> into a validated
    /// table. A malformed file is the client's parameter problem, so the format error is reported
    /// as an <see cref="ArgumentException"/> instead of an unforeseen server fault.
    /// </summary>
    private static CubeLut3D ResolveCubeLut(JsonObject arguments)
    {
        string? preset = ReadCubeLutText(arguments, "preset");
        string? cubePath = ReadCubeLutText(arguments, "cubePath");
        string? cubeText = ReadCubeLutText(arguments, "cubeText");
        int supplied = (preset is null ? 0 : 1) + (cubePath is null ? 0 : 1) + (cubeText is null ? 0 : 1);
        if (supplied != 1)
            throw new ArgumentException("Supply exactly one of preset, cubePath or cubeText.");

        try
        {
            if (preset is not null)
            {
                if (!CubeLutLibrary.TryParsePreset(preset, out var info))
                    throw new ArgumentException($"'{preset}' is not a built-in LUT preset; use "
                        + string.Join(", ", CubeLutLibrary.Presets.Select(candidate => candidate.Id)) + ".");
                int size = ReadCubeLutInteger(arguments, "size", CubeLutLibrary.DefaultSize);
                if (size is < CubeLutLibrary.MinSize or > CubeLutLibrary.MaxSize)
                    throw new ArgumentException($"size must be from {CubeLutLibrary.MinSize} to {CubeLutLibrary.MaxSize}.");
                return CubeLutLibrary.CreatePreset(info.Id, size);
            }
            if (cubePath is not null) return CubeLutLibrary.LoadCube(cubePath);
            return CubeLutLibrary.ParseCube(cubeText!);
        }
        catch (CubeLutFormatException error)
        {
            throw new ArgumentException("The .cube table is not a valid 3D LUT: " + error.Message, error);
        }
    }

    private static JsonObject CubeLutJson(CubeLut3D lut) => new()
    {
        ["title"] = lut.Title,
        ["size"] = lut.Size,
        ["entryCount"] = JsonValue.Create(lut.EntryCount),
        ["domainMin"] = new JsonArray(
            JsonValue.Create(lut.DomainMinRed),
            JsonValue.Create(lut.DomainMinGreen),
            JsonValue.Create(lut.DomainMinBlue)),
        ["domainMax"] = new JsonArray(
            JsonValue.Create(lut.DomainMaxRed),
            JsonValue.Create(lut.DomainMaxGreen),
            JsonValue.Create(lut.DomainMaxBlue)),
    };

    private static JsonObject AnswerCubeLut(JsonObject payload) => new()
    {
        ["content"] = new JsonArray(new JsonObject
        {
            ["type"] = "text",
            ["text"] = payload.ToJsonString(),
        }),
    };

    private static string? ReadCubeLutText(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static double ReadCubeLutNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static int ReadCubeLutInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out int number)) return number;
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static bool ReadCubeLutFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
