using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_subtitle_style</c> tool: the five built-in subtitle skins of
/// <see cref="SubtitleStylePresetLibrary"/> behind one MCP surface, so an agent can list them and
/// restyle an open <c>.comp</c> package in one call. <c>apply</c> rewrites the face, type size,
/// tracking and fill color of every text layer — or of the named subset — and writes the matching
/// stroke, shadow and glow into each layer's effects, all as one Undo. The restyle never rewrites
/// the copy (the per-letter run offsets address it) and never reflows a paragraph box, so a
/// subtitle line comes out with the same words and layout in the new skin.
/// <para>
/// Like <c>editor_neon_stroke</c> and <c>editor_atmosphere_backdrop</c> the tool runs inside this
/// server and needs no running editor: it reads the package named by <c>projectPath</c>, restyles
/// a forked document, validates the manifest and saves with the same digest guard the other package
/// tools use, so a package another writer moved on disk since it was read is refused instead of
/// overwritten. The restyled layers' PNGs are re-rendered and re-encoded; every other asset is left
/// byte for byte.
/// </para>
/// <para>
/// <c>list</c> needs no project and answers with the catalogue — id, display name, category,
/// description and the skin each one writes. Given a <c>projectPath</c> it also reports the text
/// layers that an <c>apply</c> would touch, which is the quickest way to learn the layer ids and
/// see whether the project has any text at all.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the subtitle surfaces are grouped
/// under, in the same shape as <c>EditorTools.NeonStroke.cs</c>. Registering it takes two edits in
/// <c>Program.cs</c> — the <c>foreach (var tool in EditorTools.SubtitleStyleTools())</c> loop that
/// appends to <c>result["tools"]</c> in <c>ToolsList</c>, and
/// <c>if (EditorTools.IsSubtitleStyleTool(name)) return await EditorTools.CallSubtitleStyleAsync(arguments);</c>
/// ahead of the <c>editor_</c> fallback in <c>CallToolAsync</c>, which expects a live editor pipe
/// and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string SubtitleStyleToolName = "editor_subtitle_style";

    /// <summary>The two operations this tool answers for, in the order the schema lists them.</summary>
    private static readonly string[] SubtitleStyleOperations = ["list", "apply"];

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> SubtitleStyleTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };

        string catalog = string.Join(", ", SubtitleStylePresetLibrary.GetAvailablePresets()
            .Select(preset => preset.Id));
        yield return new JsonObject
        {
            ["name"] = SubtitleStyleToolName,
            ["description"] = "List or apply the five built-in subtitle style presets of a saved .comp package. No editor process and "
                + "no download are needed. operation list returns the catalogue (" + catalog + ") with each skin's face, type size "
                + "as a fraction of the canvas height, tracking, fill color and its stroke, shadow and glow; given projectPath it "
                + "also returns the text layers an apply would touch, with their ids. operation apply restyles every text layer of "
                + "the named package, or only targetLayerIds, in one Undo: it rewrites the text style's FontName, FontSize "
                + "(SizeFraction times the canvas height, clamped to " + SubtitleStylePresetLibrary.MinFontSize + "–"
                + SubtitleStylePresetLibrary.MaxFontSize + " px), Tracking and fill color, resets Leading to Auto, drops per-letter "
                + "color and face runs so the skin covers the whole line, and writes the preset's stroke, shadow and outer glow into "
                + "each layer's effects — clearing the kinds the preset does not ask for while keeping an artist's color overlay, "
                + "inner shadow or inner glow. Copy, alignment, box size and timeline clips are never changed, so re-applying the same "
                + "preset changes nothing. Restyled layers are re-rasterized, so their PNGs are re-encoded; every other asset is left "
                + "as it was, and the save refuses when another writer moved the package since it was read. preset accepts the id, "
                + "the display name, or the short name (netflix, anime, tiktok, documentary, cyberpunk), case-insensitively. A layer "
                + "whose pixels a lock protects is skipped, so a locked line keeps the skin it had. Read get_project_state "
                + "afterwards: text styles and layer effects change.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(SubtitleStyleOperations
                            .Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "list: the preset catalogue, plus the project's text layers when projectPath is given. "
                            + "apply: restyle the package at projectPath.",
                    },
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json). Required for "
                        + "apply; optional for list, where it adds the text layers currently in that package."),
                    ["preset"] = Field("string", "apply only: the preset to write. One of " + catalog + ", or a display name or short "
                        + "name; matched case-insensitively."),
                    ["targetLayerIds"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject { ["type"] = "string" },
                        ["description"] = "apply only: the text layers to restyle, as UUIDs from list or get_project_state. Omit it, or "
                            + "send an empty array, to restyle every text layer in the document. Ids that are not text layers are ignored.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "apply only: false restyles and validates but writes nothing, so a client can inspect the reply "
                            + "before committing.",
                    },
                },
                ["required"] = new JsonArray("operation"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>Whether a tool name is the one this file contributes.</summary>
    public static bool IsSubtitleStyleTool(string name) => name == SubtitleStyleToolName;

    /// <summary>
    /// Runs the tool. <c>list</c> costs nothing and reads no package unless one is named; <c>apply</c>
    /// reads the package, restyles a fork of the document, validates the manifest, and (unless
    /// <c>save</c> is false) writes it back atomically against the digest it carried before it was
    /// read. Every refusal happens before the document is touched, so a failed call leaves the
    /// project exactly as it was.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing or malformed, the operation is unknown, the preset names no
    /// skin, or <c>projectPath</c> is not a project folder.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the resulting manifest is invalid.</exception>
    /// <exception cref="IOException">The package cannot be read or written.</exception>
    public static async Task<JsonObject> CallSubtitleStyleAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        string operation = (ReadSubtitleStyleText(arguments, "operation") ?? "list").ToLowerInvariant();
        if (!SubtitleStyleOperations.Contains(operation))
            throw new ArgumentException($"'{operation}' is not a subtitle style operation; use "
                + string.Join(", ", SubtitleStyleOperations) + ".");
        string? requestedPath = ReadSubtitleStyleText(arguments, "projectPath");
        return operation == "list"
            ? await ListSubtitleStylesAsync(requestedPath).ConfigureAwait(false)
            : await ApplySubtitleStyleAsync(arguments, requestedPath).ConfigureAwait(false);
    }

    /// <summary>The catalogue, plus the named package's text layers when a path is given.</summary>
    private static async Task<JsonObject> ListSubtitleStylesAsync(string? projectPath)
    {
        var presets = new JsonArray();
        foreach (var preset in SubtitleStylePresetLibrary.GetAvailablePresets())
            presets.Add(SubtitleStylePresetJson(preset));

        var result = new JsonObject
        {
            ["tool"] = SubtitleStyleToolName,
            ["operation"] = "list",
            ["presetCount"] = SubtitleStylePresetLibrary.GetAvailablePresets().Count,
            ["presets"] = presets,
        };
        if (projectPath is null)
        {
            result["note"] = "Call again with projectPath to see the text layers an apply would touch in that package.";
            return SubtitleStyleResult(result);
        }

        var snapshot = await LoadSubtitleStyleProjectAsync(projectPath).ConfigureAwait(false);
        var textLayers = new JsonArray();
        foreach (var layer in snapshot.Manifest.Layers)
        {
            if (layer.Text is not { } text) continue;
            textLayers.Add(new JsonObject
            {
                ["layerId"] = ProjectValidator.Uuid(layer.Id),
                ["name"] = layer.Name,
                ["isVisible"] = layer.IsVisible,
                ["content"] = text.Content.Length > 120 ? text.Content[..120] : text.Content,
                ["fontName"] = text.FontName,
                ["fontSize"] = Math.Round(text.FontSize, 3),
                ["hasEffects"] = layer.Effects is not null,
            });
        }
        result["projectPath"] = projectPath;
        result["canvas"] = new JsonObject { ["width"] = snapshot.Manifest.Width, ["height"] = snapshot.Manifest.Height };
        result["textLayerCount"] = textLayers.Count;
        result["textLayers"] = textLayers;
        result["note"] = textLayers.Count == 0
            ? "The package has no text layers, so an apply would change nothing."
            : "Pass the layerId values you want as targetLayerIds, or omit them to restyle every text layer.";
        return SubtitleStyleResult(result);
    }

    /// <summary>One preset as the reply spells it: the metadata a picker shows plus the skin it writes.</summary>
    private static JsonObject SubtitleStylePresetJson(SubtitleStylePreset preset)
    {
        var skin = new JsonObject
        {
            ["fontName"] = preset.Skin.FontName,
            ["sizeFraction"] = Math.Round(preset.Skin.SizeFraction, 4),
            ["tracking"] = Math.Round(preset.Skin.Tracking, 4),
            ["fill"] = SubtitleStyleInkJson(preset.Skin.Fill),
            ["stroke"] = preset.Skin.Stroke is { } stroke ? new JsonObject
            {
                ["sizeFractionOfFontSize"] = Math.Round(stroke.SizeFractionOfFontSize, 4),
                ["color"] = SubtitleStyleInkJson(stroke.Ink),
                ["opacity"] = Math.Round(stroke.Opacity, 4),
                ["inside"] = stroke.Inside,
            } : null,
            ["shadow"] = preset.Skin.Shadow is { } shadow ? new JsonObject
            {
                ["angle"] = Math.Round(shadow.Angle, 4),
                ["distanceFractionOfFontSize"] = Math.Round(shadow.DistanceFractionOfFontSize, 4),
                ["blurFractionOfFontSize"] = Math.Round(shadow.BlurFractionOfFontSize, 4),
                ["color"] = SubtitleStyleInkJson(shadow.Ink),
                ["opacity"] = Math.Round(shadow.Opacity, 4),
            } : null,
            ["glow"] = preset.Skin.Glow is { } glow ? new JsonObject
            {
                ["sizeFractionOfFontSize"] = Math.Round(glow.SizeFractionOfFontSize, 4),
                ["color"] = SubtitleStyleInkJson(glow.Ink),
                ["opacity"] = Math.Round(glow.Opacity, 4),
            } : null,
        };
        return new JsonObject
        {
            ["id"] = preset.Id,
            ["displayName"] = preset.DisplayName,
            ["category"] = preset.Category,
            ["description"] = preset.Description,
            ["skin"] = skin,
        };
    }

    private static JsonObject SubtitleStyleInkJson(SubtitleStyleInk ink) => new()
    {
        ["red"] = Math.Round(ink.Red, 4),
        ["green"] = Math.Round(ink.Green, 4),
        ["blue"] = Math.Round(ink.Blue, 4),
    };

    /// <summary>
    /// Restyles the package's text layers in one step, validates the manifest, and saves it back
    /// unless the caller asked for a dry run. The reply names the preset, the layers it changed and
    /// the new type size, so a client can report the restyle without re-reading the project.
    /// </summary>
    private static async Task<JsonObject> ApplySubtitleStyleAsync(JsonObject arguments, string? requestedPath)
    {
        string projectPath = requestedPath
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to restyle.");
        string requested = ReadSubtitleStyleText(arguments, "preset")
            ?? throw new ArgumentException("Pass a preset: " + string.Join(", ",
                SubtitleStylePresetLibrary.GetAvailablePresets().Select(preset => preset.Id)) + ".");
        if (SubtitleStylePresetLibrary.Find(requested) is not { } preset)
            throw new ArgumentException($"'{requested}' names no subtitle style preset; use one of "
                + string.Join(", ", SubtitleStylePresetLibrary.GetAvailablePresets().Select(candidate => candidate.Id)) + ".");
        var targetLayerIds = ReadSubtitleStyleLayerIds(arguments);
        bool save = ReadSubtitleStyleFlag(arguments, "save", true);

        // Capture the package before reading it: a writer racing this call makes the save refuse
        // rather than overwrite their manifest.
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var document = new EditorDocument(snapshot);

        int updated = SubtitleStylePresetLibrary.ApplyStyleToTextLayers(document, preset.Id, targetLayerIds,
            out var restyledLayerIds);
        var applied = document.Snapshot;
        // The library validated the fork it wrote; this is the same gate the save uses, kept explicit
        // because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(applied.Manifest);

        double fontSize = 0;
        var layerIds = new JsonArray();
        var rewritten = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in restyledLayerIds)
        {
            layerIds.Add(ProjectValidator.Uuid(id));
            if (applied.Manifest.Layers.FirstOrDefault(layer => layer.Id == id) is not { Text: { } text } layer) continue;
            fontSize = text.FontSize;
            // The restyled line was re-rasterized, so its PNG no longer matches the bytes on disk.
            if (layer.ImageFile is { } imageFile) rewritten.Add(imageFile);
        }

        if (save && updated > 0)
        {
            // Everything else in the package is still on disk with these bytes; only the restyled
            // layers' own PNGs have to be encoded again.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile && !rewritten.Contains(imageFile)) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(applied, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        var result = new JsonObject
        {
            ["tool"] = SubtitleStyleToolName,
            ["operation"] = "apply",
            ["projectPath"] = projectPath,
            ["presetId"] = preset.Id,
            ["displayName"] = preset.DisplayName,
            ["category"] = preset.Category,
            ["fontName"] = preset.Skin.FontName,
            ["fontSize"] = Math.Round(fontSize, 3),
            ["updatedLayerCount"] = updated,
            ["layerIds"] = layerIds,
            ["canvas"] = new JsonObject { ["width"] = applied.Manifest.Width, ["height"] = applied.Manifest.Height },
            ["saved"] = save && updated > 0,
            ["note"] = updated == 0
                ? "Nothing changed: the package has no text layer matching the request, or every matching layer already carried "
                    + "this skin."
                : save
                    ? "Saved atomically with the package digest guard. The restyled layers' PNGs were re-rendered and re-encoded; "
                        + "every other asset was left as it was. Reopen the project in the editor if it is open with unsaved changes."
                    : "Dry run: the skin was applied and the manifest validated, but nothing was written.",
        };
        return SubtitleStyleResult(result);
    }

    /// <summary>Reads and validates a package, refusing anything that is not a Compositor project.</summary>
    private static async Task<ProjectSnapshot> LoadSubtitleStyleProjectAsync(string projectPath)
    {
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
        return await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
    }

    private static JsonObject SubtitleStyleResult(JsonObject payload) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString() }),
    };

    private static string? ReadSubtitleStyleText(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static bool ReadSubtitleStyleFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    /// <summary>The optional layer subset; null when the argument is absent, empty when it is an empty array.</summary>
    private static IReadOnlyList<Guid>? ReadSubtitleStyleLayerIds(JsonObject arguments)
    {
        if (arguments["targetLayerIds"] is not { } node) return null;
        if (node is not JsonArray array) throw new ArgumentException("'targetLayerIds' must be an array of layer UUID strings.");
        var ids = new List<Guid>(array.Count);
        foreach (var item in array)
        {
            if (item is not JsonValue value || !value.TryGetValue(out string? text) || !Guid.TryParse(text, out var id))
                throw new ArgumentException("'targetLayerIds' must be an array of layer UUID strings; read them from list or "
                    + "get_project_state.");
            ids.Add(id);
        }
        return ids;
    }
}
