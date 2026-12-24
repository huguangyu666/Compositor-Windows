using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_apply_style_bundle</c> tool: dress a saved project's whole timeline with one of the
/// five <see cref="CinemaStyleBundle"/> film suites — the LUT grade, 35 mm grain, the optical edge
/// vignette, the optical glare and the optional 2.39:1 cinematic letterbox — as a single undoable
/// folder of native rows.
/// <para>
/// Like <c>editor_cinema_flow</c> and <c>editor_apply_film_lut</c>, this one runs inside the server
/// and needs no running editor: it reads the package on disk, builds the suite on a
/// <see cref="EditorDocument"/>, validates the manifest with <see cref="ProjectValidator.Validate"/>
/// and saves it through <see cref="ProjectStore.SaveAsync"/> with the package digest it captured
/// before reading, so a package that another writer moved on disk is refused instead of overwritten.
/// Register it in <c>Program.cs</c> the way that file registers its siblings:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.StyleBundleTools()) ((JsonArray)result["tools"]!).Add(tool);
/// // in CallToolAsync, before the editor_ fallback:
/// if (name == EditorTools.ApplyStyleBundleToolName) return await EditorTools.CallApplyStyleBundleAsync(arguments);
/// </code>
/// </para>
/// <para>
/// The look itself is <see cref="CinemaStyleBundleLibrary"/>'s: the suite lands above every existing
/// layer, every created layer — the folder included — is clipped strictly to the requested frame
/// window, and nothing is uploaded and no network is touched.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string ApplyStyleBundleToolName = "editor_apply_style_bundle";

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallApplyStyleBundleAsync"/> so a server that
    /// keeps its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> StyleBundleTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        var bundles = new JsonArray(CinemaStyleBundleLibrary.All
            .Select(info => (JsonNode?)JsonValue.Create(info.Id)).ToArray());

        var tool = new JsonObject
        {
            ["name"] = ApplyStyleBundleToolName,
            ["description"] = "Dress a whole saved .comp timeline with one of the five one-click film suites, "
                + "without a running editor and without baking anything into the source pixels. Each suite is a "
                + "single undoable folder of native, still-editable layers: the LUT grade rows (curves, color "
                + "balance, hue/saturation, and where the look needs them black and white, halftone or VHS/CRT), "
                + "a thresholded bloom as the optical glare, 35 mm grain with a fixed per-suite seed, an optical "
                + "edge vignette, and the 2.39:1 cinematic letterbox. The suites are "
                + "homelander_graphic_novel (crimson two-ink comic page), cyberpunk_neon (crushed blacks, cyan "
                + "shadows, magenta highlights, anamorphic fringe), noir_detective (silver monochrome, hard "
                + "vignette), anime_opening_pop (lifted blacks, candy chroma, soft glow) and retro_vhs_tape "
                + "(scanlines, tracking noise, color bleed, washed magenta). The stack lands above every existing "
                + "layer; the folder and every row and raster are clipped strictly to [startFrame, endFrame), so a "
                + "frame outside the window renders exactly as it did before. intensity dials the optical layers "
                + "(grade, glare, grain, vignette) from 0 to 1; the letterbox stays fully opaque because a "
                + "half-transparent bar reads as a bug. The saved manifest is validated; an unusable range, an "
                + "unknown suite or a document that cannot take the layers fails without writing anything. "
                + "save=false is a dry run. No upload, no network, and no editor process is required.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to dress and save."),
                    ["bundle"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = bundles,
                        ["description"] = "Which suite to apply: "
                            + string.Join(", ", CinemaStyleBundleLibrary.All.Select(info => info.Id))
                            + ". The display spelling (\"Cyberpunk Neon\"), the enum name and a short alias (\"neon\", \"vhs\") are also accepted.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "First frame of the suite, inclusive. Negative values clamp to 0.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0,
                        ["description"] = "Exclusive end frame, at least two frames after startFrame. Defaults to the project's timeline duration.",
                    },
                    ["addCinemaLetterbox"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "Adds the dead-black 2.39:1 bars when the canvas is taller than the ratio. A canvas that is already 2.39:1 or wider gets no bars.",
                    },
                    ["intensity"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["default"] = 0.85,
                        ["description"] = "Opacity of the optical layers — grade rows, glare, grain and vignette. 0 authors the suite dialed out, 1 is the recipe as written. The letterbox is not scaled.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False computes and validates the suite but writes nothing, so a client can inspect the reply first.",
                    },
                },
                ["required"] = new JsonArray("projectPath", "bundle"),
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
    /// Runs the tool. The package is read, dressed, validated and (unless <c>save</c> is false) written
    /// through the same atomic manifest-last save every other package tool uses. Every refusal happens
    /// before the document is touched, so a failed call leaves the project exactly as it was.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing, malformed, names no suite, or the frame range cannot carry a suite.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the dressed manifest is invalid.</exception>
    /// <exception cref="IOException">The package cannot be read or written.</exception>
    public static async Task<JsonObject> CallApplyStyleBundleAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadStyleBundleString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to dress.");
        string bundleText = ReadStyleBundleString(arguments, "bundle")
            ?? throw new ArgumentException("Pass bundle: one of "
                + string.Join(", ", CinemaStyleBundleLibrary.All.Select(info => info.Id)) + ".");
        if (!CinemaStyleBundleLibrary.TryParse(bundleText, out var bundle))
            throw new ArgumentException($"'{bundleText}' is not a cinema style suite; use "
                + string.Join(", ", CinemaStyleBundleLibrary.All.Select(info => info.Id)) + ".");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");

        int? requestedStart = ReadStyleBundleInteger(arguments, "startFrame");
        int? requestedEnd = ReadStyleBundleInteger(arguments, "endFrame");
        bool letterbox = ReadStyleBundleFlag(arguments, "addCinemaLetterbox", true);
        double intensity = ReadStyleBundleNumber(arguments, "intensity", 0.85);
        if (intensity is < 0 or > 1)
            throw new ArgumentException("intensity must be from 0 to 1; it is the opacity of the optical layers.");
        bool save = ReadStyleBundleFlag(arguments, "save", true);

        // Capture the package before reading it: a writer racing this call makes the save refuse
        // rather than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        int startFrame = Math.Max(0, requestedStart ?? 0);
        int endFrame = requestedEnd ?? snapshot.Manifest.Timeline?.DurationFrames ?? 120;

        var document = new EditorDocument(snapshot);
        var suite = CinemaStyleBundleLibrary.ApplyBundle(document, bundle, startFrame, endFrame, letterbox, intensity)
            ?? throw new ArgumentException($"The {CinemaStyleBundleLibrary.DisplayName(bundle)} suite was refused for frames "
                + $"[{startFrame}, {endFrame}): the window must be at least two frames long and inside the timeline's frame "
                + "ceiling, and the document must have room for the suite's rows, vignette and bars.");

        var dressed = document.Snapshot;
        ProjectValidator.Validate(dressed.Manifest);

        if (save)
        {
            // Everything the package already held is still on disk; only the new rasters are encoded.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(dressed, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        var info = CinemaStyleBundleLibrary.Info(bundle);
        var timeline = dressed.Manifest.Timeline;
        var layers = new JsonArray();
        foreach (var layer in dressed.Manifest.Layers.Where(layer => layer.ParentId == suite.Id))
        {
            var entry = new JsonObject
            {
                ["layerId"] = ProjectValidator.Uuid(layer.Id),
                ["name"] = layer.Name,
                ["role"] = layer.Adjustment is { } adjustment ? adjustment.Kind.ToString() : "raster",
                ["opacity"] = layer.OpacityOrOne,
            };
            if (timeline?.Tracks.FirstOrDefault(track => track.LayerId == layer.Id) is { } track)
            {
                entry["clip"] = new JsonObject { ["inFrame"] = track.InFrame, ["outFrame"] = track.OutFrame };
            }
            layers.Add(entry);
        }

        var result = new JsonObject
        {
            ["tool"] = ApplyStyleBundleToolName,
            ["projectPath"] = projectPath,
            ["bundle"] = new JsonObject
            {
                ["id"] = info.Id,
                ["value"] = bundle.ToString(),
                ["displayName"] = info.DisplayName,
                ["description"] = info.Description,
            },
            ["suiteLayerId"] = ProjectValidator.Uuid(suite.Id),
            ["suiteLayerName"] = suite.Name,
            ["frames"] = new JsonObject { ["startFrame"] = startFrame, ["endFrame"] = endFrame },
            ["letterbox"] = new JsonObject
            {
                ["requested"] = letterbox,
                ["barPixels"] = letterbox ? CinemaStyleBundleLibrary.LetterboxBarHeight(dressed.Manifest.Width, dressed.Manifest.Height) : 0,
            },
            ["intensity"] = intensity,
            ["createdLayers"] = layers,
            ["layerCount"] = dressed.Manifest.Layers.Count,
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. The suite is one folder of native rows clipped to the frame window; undo removes it in one step."
                : "Dry run: the suite was computed and the manifest validated, but nothing was written.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.ToJsonString() }),
        };
    }

    private static string? ReadStyleBundleString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static double ReadStyleBundleNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            // A JSON number arrives either as a floating value or as an integer literal; both are numbers.
            if (value.TryGetValue(out double number) && double.IsFinite(number)) return number;
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide)) return wide;
        }
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static int? ReadStyleBundleInteger(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int number)) return number;
            if (value.TryGetValue(out double real) && double.IsFinite(real) && real == Math.Round(real)) return (int)real;
        }
        throw new ArgumentException($"'{name}' must be a whole number of frames.");
    }

    private static bool ReadStyleBundleFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
