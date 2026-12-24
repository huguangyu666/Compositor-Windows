using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_apply_film_lut</c> tool: bake one of the six built-in cinema looks, or any standard
/// <c>.cube</c> 3D LUT, onto a copy of a saved project's layer.
/// <para>
/// Like <c>editor_time_remap</c> and <c>editor_export_video_hq</c>, this one runs inside the server
/// and needs no running editor: it reads the package on disk, bakes the graded copy, validates the
/// manifest with <see cref="ProjectValidator.Validate"/> and saves it through
/// <see cref="ProjectStore.SaveAsync"/> with the package digest it captured before reading, so a
/// package that another writer moved on disk is refused instead of overwritten. Register it in
/// <c>Program.cs</c> the way that file registers its siblings:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.FilmLutTools()) ((JsonArray)result["tools"]!).Add(tool);
/// // in CallToolAsync, before the editor_ fallback:
/// if (name == EditorTools.ApplyFilmLutToolName) return await EditorTools.CallApplyFilmLutAsync(arguments);
/// </code>
/// </para>
/// <para>
/// The layer operation itself is <see cref="FilmLutLibrary"/>'s: the target keeps its pixels, a
/// graded copy lands directly above it with the same placement and look, and the strength is baked
/// into the copy (0 leaves it identical, 1 is the full look). Nothing is uploaded and no network is
/// touched.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string ApplyFilmLutToolName = "editor_apply_film_lut";

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallApplyFilmLutAsync"/> so a server that
    /// keeps its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> FilmLutTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        var presets = new JsonArray(FilmLutLibrary.All
            .Select(preset => (JsonNode?)JsonValue.Create(preset.ToString())).ToArray());

        var tool = new JsonObject
        {
            ["name"] = ApplyFilmLutToolName,
            ["description"] = "Grade a copy of one raster layer of a saved .comp project with a film LUT, "
                + "without a running editor and without touching the source pixels. Supply exactly one of preset "
                + "or cubePath. The six built-in looks are Kodak2383 (Kodak Vision3 2383 print stock), "
                + "TealOrangeBlockbuster (teal shadows, orange skin), BleachedNoir (bleach bypass), "
                + "BloodCrimsonComic (crimson two-ink comic), CyberpunkNeon (cyan/magenta neon night) and "
                + "WarmGoldenHour (amber late sun). cubePath reads any standard LUT_3D_SIZE .cube file, "
                + "including 1D-less grading exports from other applications. The graded copy is placed "
                + "directly above the target with its placement, parent, visibility, opacity, blend mode, "
                + "effects, shape and mask, named \"<layer> - <look>\", selected, and saved as one atomic "
                + "write; the original layer is untouched. strength blends 0-1 in straight color before the "
                + "copy is re-premultiplied, so 0 is an exact copy and 1 is the full look. The saved manifest "
                + "is validated; a malformed .cube or an ungradable layer fails without writing anything. "
                + "save=false is a dry run. No upload, no network, and no editor process is required.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to grade and save."),
                    ["layerId"] = Field("string", "Target raster layer UUID; groups, adjustment layers, editable text and web scenes are refused."),
                    ["preset"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = presets,
                        ["description"] = "A built-in look: " + string.Join(", ", FilmLutLibrary.All.Select(preset => preset.ToString()))
                            + ". The display spelling (\"Kodak 2383\", \"Bleached Noir\") and snake case are also accepted.",
                    },
                    ["cubePath"] = Field("string", "Absolute path to a standard LUT_3D_SIZE .cube file, at most 64 MiB. Mutually exclusive with preset."),
                    ["strength"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["default"] = FilmLutLibrary.DefaultStrength,
                        ["description"] = "How much of the look the graded copy carries: 0 is an exact copy of the source, "
                            + "1 is the look in full. Defaults to 0.85.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False computes and validates the graded layer but writes nothing, so a client can inspect the reply first.",
                    },
                },
                ["required"] = new JsonArray("projectPath", "layerId"),
                ["oneOf"] = new JsonArray(
                    new JsonObject { ["required"] = new JsonArray("preset"), ["not"] = new JsonObject { ["required"] = new JsonArray("cubePath") } },
                    new JsonObject { ["required"] = new JsonArray("cubePath"), ["not"] = new JsonObject { ["required"] = new JsonArray("preset") } }),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
        yield return tool;
    }

    /// <summary>
    /// Runs the tool. The package is read, graded, validated and (unless <c>save</c> is false) written
    /// through the same atomic manifest-last save every other package tool uses. Every refusal happens
    /// before the document is touched, so a failed call leaves the project exactly as it was.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing, malformed or names a layer or look that cannot be graded.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the graded manifest is invalid.</exception>
    /// <exception cref="IOException">The package or the .cube file cannot be read or written.</exception>
    public static async Task<JsonObject> CallApplyFilmLutAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadFilmLutString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to grade.");
        string layerText = ReadFilmLutString(arguments, "layerId")
            ?? throw new ArgumentException("Pass layerId: the raster layer UUID from get_project_state.");
        if (!Guid.TryParse(layerText, out var layerId))
            throw new ArgumentException($"'{layerText}' is not a layer id.");

        string? presetText = ReadFilmLutString(arguments, "preset");
        string? cubePath = ReadFilmLutString(arguments, "cubePath");
        if ((presetText is null) == (cubePath is null))
            throw new ArgumentException("Supply exactly one of preset or cubePath.");
        double strength = ReadFilmLutNumber(arguments, "strength", FilmLutLibrary.DefaultStrength);
        if (strength is < 0 or > 1)
            throw new ArgumentException("strength must be from 0 to 1; it is the blend baked into the graded copy.");
        bool save = ReadFilmLutFlag(arguments, "save", true);

        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");

        FilmLutPreset? preset = null;
        if (presetText is not null)
        {
            if (!FilmLutLibrary.TryParsePreset(presetText, out var parsed))
                throw new ArgumentException($"'{presetText}' is not a built-in film look; use "
                    + string.Join(", ", FilmLutLibrary.All.Select(candidate => candidate.ToString())) + ".");
            preset = parsed;
        }

        // Capture the package before reading it: a writer racing this call makes the save refuse
        // rather than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var target = snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == layerId)
            ?? throw new ArgumentException($"No layer has id {layerText}; call get_project_state.");
        var document = new EditorDocument(snapshot);

        ProjectLayerRecord? created;
        if (preset is { } chosen)
        {
            created = FilmLutLibrary.ApplyPresetLut(document, layerId, chosen, strength);
        }
        else
        {
            try
            {
                created = FilmLutLibrary.ApplyCubeFile(document, layerId, cubePath!, strength);
            }
            catch (CubeLutFormatException error)
            {
                // A bad file is the client's parameter problem, not an unforeseen server fault.
                throw new ArgumentException("The .cube file is not a valid 3D LUT: " + error.Message, error);
            }
        }
        if (created is null)
            throw new ArgumentException($"\"{target.Name}\" cannot be graded: choose an ordinary raster layer, "
                + "unlock its pixels and keep the document inside its pixel budget. Folders, adjustment layers, "
                + "editable text and web scenes are refused because a baked copy would fail validation or vanish "
                + "on the next redraw.");

        var graded = document.Snapshot;
        ProjectValidator.Validate(graded.Manifest);

        if (save)
        {
            // Everything the package already held is still on disk; only the new copy's PNG is encoded.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(graded, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        var result = new JsonObject
        {
            ["tool"] = ApplyFilmLutToolName,
            ["projectPath"] = projectPath,
            ["targetLayerId"] = ProjectValidator.Uuid(target.Id),
            ["targetLayerName"] = target.Name,
            ["newLayerId"] = ProjectValidator.Uuid(created.Id),
            ["newLayerName"] = created.Name,
            ["layerCount"] = graded.Manifest.Layers.Count,
            ["lut"] = new JsonObject
            {
                ["kind"] = preset is null ? "cube" : "preset",
                ["preset"] = preset?.ToString(),
                ["displayName"] = preset is { } display ? FilmLutLibrary.DisplayName(display) : null,
                ["cubePath"] = cubePath,
                ["samePixelsAsSource"] = strength == 0,
            },
            ["strength"] = strength,
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. The source layer keeps its pixels; the graded copy is selected by UUID."
                : "Dry run: the graded copy was computed and the manifest validated, but nothing was written.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.ToJsonString() }),
        };
    }

    private static string? ReadFilmLutString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static double ReadFilmLutNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadFilmLutFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
