using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_reframe_aspect_ratio</c> tool: one call carries a saved 16:9 edit onto a vertical
/// 9:16 short-video frame (1080 x 1920, for TikTok/Douyin/Reels), a 1:1 square (1080 x 1080), a
/// landscape 16:9 frame or 2.39:1 cinema scope, without a running editor. Like
/// <c>editor_apply_film_lut</c> it runs inside this server: it reads the package on disk, applies
/// <see cref="AspectRatioReframeLibrary"/>'s canvas transform, validates the manifest with
/// <see cref="ProjectValidator.Validate"/> and saves it through <see cref="ProjectStore.SaveAsync"/>
/// with the digest it captured before reading, so a package another writer moved on disk is refused
/// instead of overwritten.
/// <para>
/// This file extends the <c>EditorTools</c> partial class <c>EditorTools.FilmLut.cs</c> also extends,
/// not the <c>Program</c> partial class the live-editor tools extend: registering it takes exactly
/// two lines in <c>Program.cs</c> —
/// <c>foreach (var tool in EditorTools.AspectReframeTools()) ((JsonArray)result["tools"]!).Add(tool);</c>
/// in <c>ToolsList</c>, and
/// <c>if (name == EditorTools.AspectReframeToolName) return await EditorTools.CallReframeAspectRatioAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c>, because that fallback expects a live
/// editor pipe and would otherwise report an unknown live tool.
/// </para>
/// <para>
/// The operation itself is <see cref="AspectRatioReframeLibrary"/>'s: the canvas becomes the target
/// size and every placement, placed mask, guide and PositionX/PositionY key is carried by one uniform
/// scale and centering offset, so a 16:9 horizontal edit lands as a true vertical cut instead of a
/// stretched one. <c>fitMode</c> chooses between covering the frame and cropping the overflow
/// (<c>coverCrop</c>, the social default) and keeping the whole picture inside the frame with a soft
/// blurred backdrop under the bands (<c>fitWithBlurBackdrop</c>). Nothing is uploaded.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string AspectReframeToolName = "editor_reframe_aspect_ratio";

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallReframeAspectRatioAsync"/> so a server that
    /// keeps its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> AspectReframeTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        var presets = new JsonArray(AspectRatioReframeLibrary.AllPresets
            .Select(preset => (JsonNode?)JsonValue.Create(AspectRatioReframeLibrary.Name(preset))).ToArray());
        var fitModes = new JsonArray(Enum.GetValues<ReframeFitMode>()
            .Select(mode => (JsonNode?)JsonValue.Create(AspectRatioReframeLibrary.Name(mode))).ToArray());

        yield return new JsonObject
        {
            ["name"] = AspectReframeToolName,
            ["description"] = "Reframe a saved .comp project onto a different aspect ratio in one call, without a running editor. "
                + "The canvas becomes the target size and one uniform scale plus a centering offset carries every layer placement, "
                + "placed mask, canvas guide and PositionX/PositionY keyframe, so rotation, flips, sampling and the relative layout "
                + "of the picture survive exactly and the artwork is never stretched. "
                + "Choose the frame with preset: vertical9x16 (9:16 at 1080 x 1920 — TikTok, Douyin, Reels, Shorts), square1x1 "
                + "(1:1 at 1080 x 1080), widescreen16x9 (16:9 at 1920 x 1080) or cinema239 (2.39:1 at 2560 x 1080); the aspect "
                + "labels 9:16, 1:1, 16:9 and 2.39:1 are accepted too. Or pass width and height for any other canvas the format "
                + "allows. fitMode=coverCrop (the default) scales by the larger of the two canvas ratios, filling the frame and "
                + "cropping the overflow; fitMode=fitWithBlurBackdrop scales by the smaller ratio, keeps the whole picture visible "
                + "and generates a soft, dimmed blurred copy of the current composite as a new bottom layer, so the leftover bands "
                + "read as out-of-focus artwork instead of empty matte. A fit that leaves no band adds no layer. "
                + "The reframed manifest is validated, existing layer pixels are left on disk untouched, only the backdrop (when "
                + "generated) is encoded, and the save is atomic with the package digest guard. save=false is a dry run. "
                + "No upload, no network, and no editor process is required. Call get_project_state afterwards: the canvas and "
                + "every layer transform have moved.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to reframe and save."),
                    ["preset"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = presets,
                        ["description"] = "The target frame: " + string.Join(", ", AspectRatioReframeLibrary.AllPresets
                            .Select(preset => $"{AspectRatioReframeLibrary.Name(preset)} ({AspectRatioReframeLibrary.AspectLabel(preset)}, "
                                + $"{AspectRatioReframeLibrary.Dimensions(preset).Width} x {AspectRatioReframeLibrary.Dimensions(preset).Height})"))
                            + ". Mutually exclusive with width and height.",
                    },
                    ["width"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1, ["maximum"] = Limits.MaxSide,
                        ["description"] = "Custom canvas width in pixels; requires height. Use preset for the advertised frames.",
                    },
                    ["height"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1, ["maximum"] = Limits.MaxSide,
                        ["description"] = "Custom canvas height in pixels; requires width.",
                    },
                    ["fitMode"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = fitModes, ["default"] = "coverCrop",
                        ["description"] = "coverCrop fills the frame and crops the overflow (the social default); "
                            + "fitWithBlurBackdrop keeps the whole picture and fills the leftover bands with a soft blurred backdrop.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False computes and validates the reframed manifest but writes nothing, so a client can inspect the reply first.",
                    },
                },
                ["required"] = new JsonArray("projectPath"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Runs the tool. Every argument is checked before the package is read, and the reframe itself is
    /// one validated document edit, so a refused call writes nothing at all. The reply reports the frame
    /// the project came from and landed on, the scale and offset every placement took, how much of the
    /// project moved and the backdrop layer when one was generated.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing or malformed, or the project refuses the
    /// reframe (a position-locked layer, a canvas over the pixel budget, or a placement that would leave
    /// the format's coordinate range).</exception>
    /// <exception cref="ArgumentOutOfRangeException">A target side is outside the supported canvas range.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the reframed manifest is invalid.</exception>
    /// <exception cref="IOException">The package cannot be read or written.</exception>
    public static async Task<JsonObject> CallReframeAspectRatioAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadAspectReframeString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to reframe.");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");

        var (targetWidth, targetHeight, presetName) = ReadAspectReframeTarget(arguments);
        var mode = ReadAspectReframeFitMode(arguments);
        bool save = ReadAspectReframeFlag(arguments, "save", true);

        // Capture the package before reading it: a writer racing this call makes the save refuse
        // rather than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var document = new EditorDocument(snapshot);

        AspectRatioReframeLibrary.ReframeResult reframe;
        try
        {
            reframe = AspectRatioReframeLibrary.Reframe(document, targetWidth, targetHeight, mode);
        }
        catch (InvalidOperationException error)
        {
            // A document that refuses the edit is the client's request meeting a locked layer, an open
            // draft or a budget: report it as a refused argument rather than an unforeseen server fault.
            throw new ArgumentException(error.Message, error);
        }

        var reframed = document.Snapshot;
        ProjectValidator.Validate(reframed.Manifest);

        if (save)
        {
            // Every asset the package already held is still on disk with these bytes; only the generated
            // backdrop's PNG is new and has to be encoded.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(reframed, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        string? backdropName = reframe.BackdropLayerId is { } backdropId
            ? reframed.Manifest.Layers.FirstOrDefault(layer => layer.Id == backdropId)?.Name
            : null;
        var result = new JsonObject
        {
            ["tool"] = AspectReframeToolName,
            ["projectPath"] = Path.GetFullPath(projectPath),
            ["canvas"] = new JsonObject
            {
                ["from"] = Canvas(reframe.SourceWidth, reframe.SourceHeight),
                ["to"] = Canvas(reframe.TargetWidth, reframe.TargetHeight),
            },
            ["preset"] = presetName,
            ["fitMode"] = AspectRatioReframeLibrary.Name(reframe.Mode),
            ["scale"] = Math.Round(reframe.Scale, 6),
            ["offsetX"] = Math.Round(reframe.OffsetX, 6),
            ["offsetY"] = Math.Round(reframe.OffsetY, 6),
            ["layersReframed"] = reframe.LayersReframed,
            ["maskPlacementsReframed"] = reframe.MaskPlacementsReframed,
            ["guidesReframed"] = reframe.GuidesReframed,
            ["keyframesReframed"] = reframe.KeyframesReframed,
            ["layerCount"] = reframed.Manifest.Layers.Count,
            ["backdropLayerId"] = reframe.BackdropLayerId is { } id ? ProjectValidator.Uuid(id) : null,
            ["backdropLayerName"] = backdropName,
            ["changed"] = reframe.Changed,
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. Layer pixels were left on disk untouched; reopen the project in the editor if it is open with unsaved changes."
                : "Dry run: the reframed manifest was computed and validated, but nothing was written.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.ToJsonString() }),
        };
    }

    /// <summary>One canvas side pair with the aspect ratio it stands for, as a client would report it.</summary>
    private static JsonObject Canvas(int width, int height) => new()
    {
        ["width"] = width,
        ["height"] = height,
        ["aspectRatio"] = Math.Round(width / (double)height, 6),
    };

    /// <summary>
    /// The target frame: a named preset, or an explicit width and height. Supplying both a preset and a
    /// size is refused rather than silently preferring one, because the two cannot both be what was asked.
    /// </summary>
    private static (int Width, int Height, string? Preset) ReadAspectReframeTarget(JsonObject arguments)
    {
        string? presetText = ReadAspectReframeString(arguments, "preset");
        bool hasWidth = arguments["width"] is not null, hasHeight = arguments["height"] is not null;
        if (presetText is not null && (hasWidth || hasHeight))
            throw new ArgumentException("Supply either preset or width and height, not both.");
        if (presetText is not null)
        {
            if (!AspectRatioReframeLibrary.TryParsePreset(presetText, out var preset))
                throw new ArgumentException($"'{presetText}' is not a reframe preset; use "
                    + string.Join(", ", AspectRatioReframeLibrary.AllPresets.Select(AspectRatioReframeLibrary.Name)) + ".");
            var (width, height) = AspectRatioReframeLibrary.Dimensions(preset);
            return (width, height, AspectRatioReframeLibrary.Name(preset));
        }
        if (!hasWidth || !hasHeight)
            throw new ArgumentException("Pass preset, or both width and height.");
        int targetWidth = ReadAspectReframeInteger(arguments, "width", 0);
        int targetHeight = ReadAspectReframeInteger(arguments, "height", 0);
        return (targetWidth, targetHeight, null);
    }

    private static ReframeFitMode ReadAspectReframeFitMode(JsonObject arguments)
    {
        string? text = ReadAspectReframeString(arguments, "fitMode");
        if (text is null) return ReframeFitMode.CoverCrop;
        if (!AspectRatioReframeLibrary.TryParseFitMode(text, out var mode))
            throw new ArgumentException($"'{text}' is not a fit mode; use "
                + string.Join(", ", Enum.GetValues<ReframeFitMode>().Select(AspectRatioReframeLibrary.Name)) + ".");
        return mode;
    }

    private static string? ReadAspectReframeString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadAspectReframeInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 1080.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && double.IsFinite(number) && Math.Abs(number - Math.Round(number)) < 1e-9)
                return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static bool ReadAspectReframeFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
