using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_lens_optics</c> tool: four camera-lens looks written by
/// <see cref="LensOpticsPresetLibrary"/> onto a saved project, one call each. Like
/// <c>editor_apply_film_lut</c> and <c>editor_reframe_aspect_ratio</c> it runs inside this server and
/// needs no running editor — it reads the package on disk, lets the library make its single validated
/// document edit, validates the manifest with <see cref="ProjectValidator.Validate"/> and saves it
/// through <see cref="ProjectStore.SaveAsync"/> with the digest it captured before reading, so a
/// package another writer moved on disk is refused instead of overwritten.
/// <para>
/// The four actions are the whole lens-optics grammar: <c>fisheye_impact</c> (radial barrel or
/// pincushion resampling around the layer's optical center), <c>edge_chromatic_dispersion</c> (lateral
/// RGB fringing that grows with the square of the radius, so the middle of the frame stays crisp),
/// <c>anamorphic_vignette</c> (a closed, elliptical widescreen shade layer that darkens top and bottom
/// before the sides) and <c>tilt_shift_focus_band</c> (a sharp horizontal band with progressive
/// defocus above and below it). The three pixel actions rewrite the target layer's own surface; the
/// vignette adds one canvas-sized layer and closes its clip strictly inside
/// <c>[startFrame, endFrame)</c>, so nothing leaks onto a neighboring frame. Every generated pixel is
/// premultiplied and a zero amount is a true identity that writes nothing.
/// </para>
/// <para>
/// This file extends the <c>EditorTools</c> partial class <c>EditorTools.FilmLut.cs</c> and
/// <c>EditorTools.AspectReframe.cs</c> also extend, not the <c>Program</c> partial class the live-editor
/// tools extend: registering it takes exactly two lines in <c>Program.cs</c> —
/// <c>foreach (var tool in EditorTools.LensOpticsTools()) ((JsonArray)result["tools"]!).Add(tool);</c>
/// in <c>ToolsList</c>, and
/// <c>if (name == EditorTools.LensOpticsToolName) return await EditorTools.CallLensOpticsAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c>, because that fallback expects a live
/// editor pipe and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string LensOpticsToolName = "editor_lens_optics";

    /// <summary>The actions the tool accepts, in the order the schema advertises them.</summary>
    public static readonly string[] LensOpticsActions =
        ["fisheye_impact", "edge_chromatic_dispersion", "anamorphic_vignette", "tilt_shift_focus_band"];

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallLensOpticsAsync"/> so a server that keeps
    /// its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> LensOpticsTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        static JsonObject Number(JsonObject field, double minimum, double maximum, double fallback)
        {
            field["minimum"] = minimum;
            field["maximum"] = maximum;
            field["default"] = fallback;
            return field;
        }

        yield return new JsonObject
        {
            ["name"] = LensOpticsToolName,
            ["description"] = "Give a saved .comp project the physical signature of a real lens, without a running editor. "
                + "action=fisheye_impact resamples one layer radially around its optical center: k1 above 0 bulges it into "
                + "a fisheye barrel, below 0 pinches it into a pincushion. action=edge_chromatic_dispersion splits the red "
                + "plane inward and the blue plane outward by up to maxShiftPx at the corners, leaving the middle of the "
                + "frame exactly as it was. action=anamorphic_vignette adds one canvas-sized elliptical Cinema Scope shade "
                + "layer whose clip is closed strictly inside [startFrame, endFrame); the ellipse weighs the vertical axis "
                + "more, so top and bottom darken before the sides. action=tilt_shift_focus_band keeps a horizontal band of "
                + "the target layer sharp and defocuses everything above and below it for the miniature look. "
                + "The three pixel actions rewrite the target layer's own pixels and refuse a folder, an adjustment layer, "
                + "a live text or shape record, a web scene or a layer locked against pixel edits. Every call is one "
                + "validated document edit and refuses to write when a parameter would change nothing. The manifest is "
                + "validated, only the rewritten or generated PNGs are re-encoded, and the save is atomic behind the package "
                + "digest guard. save=false is a dry run. No upload, no network, and no editor process is required. Call "
                + "get_project_state afterwards: pixels, layers or the clip have changed.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to edit and save."),
                    ["action"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(LensOpticsActions.Select(action => (JsonNode?)JsonValue.Create(action)).ToArray()),
                        ["description"] = "fisheye_impact, edge_chromatic_dispersion, anamorphic_vignette or tilt_shift_focus_band.",
                    },
                    ["layerId"] = Field("string", "Target raster layer UUID from get_project_state; required by fisheye_impact, "
                        + "edge_chromatic_dispersion and tilt_shift_focus_band, ignored by anamorphic_vignette."),
                    ["k1"] = Number(Field("number", "fisheye_impact: lens power. Positive bulges (barrel), negative pinches "
                        + "(pincushion); the frame corners stay pinned either way."),
                        -LensOpticsPresetLibrary.MaxFisheyeK1, LensOpticsPresetLibrary.MaxFisheyeK1,
                        LensOpticsPresetLibrary.DefaultFisheyeK1),
                    ["maxShiftPx"] = Number(Field("number", "edge_chromatic_dispersion: red/blue split at the frame corners, "
                        + "in layer pixels; the center never shifts."),
                        0, LensOpticsPresetLibrary.MaxChromaticShiftPx, LensOpticsPresetLibrary.DefaultChromaticShiftPx),
                    ["startFrame"] = Field("integer", "anamorphic_vignette: first frame the shade is visible, inclusive. "
                        + "The layer is clipped to a range that stays strictly inside [startFrame, endFrame)."),
                    ["endFrame"] = Field("integer", "anamorphic_vignette: frame the shade ends before, exclusive."),
                    ["strength"] = Number(Field("number", "anamorphic_vignette: darkness at the corners. "
                        + "0 darkens nothing and writes no layer."),
                        0, 1, LensOpticsPresetLibrary.DefaultAnamorphicStrength),
                    ["softness"] = Number(Field("number", "anamorphic_vignette: width of the falloff. "
                        + "0 is a hard rim at the frame edge, 1 spreads the shade across the whole frame."),
                        0, 1, LensOpticsPresetLibrary.DefaultAnamorphicSoftness),
                    ["focusYFrac"] = Number(Field("number", "tilt_shift_focus_band: focus line as a fraction of the layer "
                        + "height, 0 at the top and 1 at the bottom."),
                        0, 1, LensOpticsPresetLibrary.DefaultTiltShiftFocusYFrac),
                    ["bandHeightFrac"] = Number(Field("number", "tilt_shift_focus_band: height of the sharp band as a "
                        + "fraction of the layer height. A band that covers the whole layer writes nothing."),
                        0, 1, LensOpticsPresetLibrary.DefaultTiltShiftBandHeightFrac),
                    ["blurRadius"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["maximum"] = LensOpticsPresetLibrary.MaxTiltShiftBlurRadius,
                        ["default"] = LensOpticsPresetLibrary.DefaultTiltShiftBlurRadius,
                        ["description"] = "tilt_shift_focus_band: defocus radius in layer pixels. 0 writes nothing.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False computes and validates the effect but writes nothing, so a client can "
                            + "inspect the reply before committing.",
                    },
                },
                ["required"] = new JsonArray("projectPath", "action"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Runs the tool. Every argument is checked before the package is read, and the effect itself is one
    /// validated document edit, so a refused call writes nothing at all. The reply reports the action,
    /// the layer it touched (or the vignette layer it added), the parameters the library actually used
    /// after clamping, whether any pixels changed and whether the package was saved.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing or malformed, or the project refuses the
    /// effect (a missing, locked or non-raster layer, an unusable frame range, or a zero amount).</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the edited manifest is invalid.</exception>
    /// <exception cref="IOException">The package cannot be read or written.</exception>
    public static async Task<JsonObject> CallLensOpticsAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadLensOpticsString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to edit.");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
        string requested = ReadLensOpticsString(arguments, "action")
            ?? throw new ArgumentException("Pass an action: " + string.Join(", ", LensOpticsActions) + ".");
        string action = LensOpticsActions.FirstOrDefault(candidate => string.Equals(candidate, requested, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"'{requested}' is not a lens optics action; use " + string.Join(", ", LensOpticsActions) + ".");
        bool save = ReadLensOpticsFlag(arguments, "save", true);

        // Capture the package before reading it: a writer racing this call makes the save refuse rather
        // than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var document = new EditorDocument(snapshot);

        var rewritten = new HashSet<Guid>();
        var parameters = new JsonObject();
        ProjectLayerRecord? created = null;
        ProjectLayerRecord? target = null;
        // A layer whose surface the library left alone (a zero amount) keeps the bytes already on disk.
        bool Rewritten(ProjectLayerRecord layer) =>
            !ReferenceEquals(snapshot.Images.GetValueOrDefault(layer.Id), document.Snapshot.Images.GetValueOrDefault(layer.Id));
        try
        {
            switch (action)
            {
                case "fisheye_impact":
                {
                    target = LensOpticsTarget(document, arguments);
                    double k1 = ReadLensOpticsNumber(arguments, "k1", LensOpticsPresetLibrary.DefaultFisheyeK1);
                    if (!LensOpticsPresetLibrary.ApplyFisheyeImpact(document, target.Id, k1))
                        throw new ArgumentException($"The fisheye impact of \"{target.Name}\" was refused and nothing was "
                            + "written: the layer must be a plain unlocked raster layer and no text draft may be open.");
                    parameters["k1"] = k1;
                    if (Rewritten(target)) rewritten.Add(target.Id);
                    break;
                }
                case "edge_chromatic_dispersion":
                {
                    target = LensOpticsTarget(document, arguments);
                    double maxShiftPx = ReadLensOpticsNumber(arguments, "maxShiftPx", LensOpticsPresetLibrary.DefaultChromaticShiftPx);
                    if (!LensOpticsPresetLibrary.ApplyEdgeChromaticDispersion(document, target.Id, maxShiftPx))
                        throw new ArgumentException($"The chromatic dispersion of \"{target.Name}\" was refused and nothing "
                            + "was written: the layer must be a plain unlocked raster layer and no text draft may be open.");
                    parameters["maxShiftPx"] = maxShiftPx;
                    if (Rewritten(target)) rewritten.Add(target.Id);
                    break;
                }
                case "anamorphic_vignette":
                {
                    int startFrame = ReadLensOpticsRequiredInteger(arguments, "startFrame", "anamorphic_vignette");
                    int endFrame = ReadLensOpticsRequiredInteger(arguments, "endFrame", "anamorphic_vignette");
                    double strength = ReadLensOpticsNumber(arguments, "strength", LensOpticsPresetLibrary.DefaultAnamorphicStrength);
                    double softness = ReadLensOpticsNumber(arguments, "softness", LensOpticsPresetLibrary.DefaultAnamorphicSoftness);
                    created = LensOpticsPresetLibrary.ApplyAnamorphicVignette(document, startFrame, endFrame, strength, softness)
                        ?? throw new ArgumentException("The anamorphic vignette was refused and nothing was written: the "
                            + $"range must hold at least one frame inside the timeline's {ProjectTimeline.MaxFrames}-frame "
                            + "ceiling, the canvas must fit the document pixel budget, and a strength of 0 would darken "
                            + "nothing so no empty layer is authored.");
                    parameters["startFrame"] = startFrame;
                    parameters["endFrame"] = endFrame;
                    parameters["frames"] = endFrame - startFrame;
                    parameters["strength"] = strength;
                    parameters["softness"] = softness;
                    break;
                }
                case "tilt_shift_focus_band":
                {
                    target = LensOpticsTarget(document, arguments);
                    double focusYFrac = ReadLensOpticsNumber(arguments, "focusYFrac", LensOpticsPresetLibrary.DefaultTiltShiftFocusYFrac);
                    double bandHeightFrac = ReadLensOpticsNumber(arguments, "bandHeightFrac", LensOpticsPresetLibrary.DefaultTiltShiftBandHeightFrac);
                    int blurRadius = ReadLensOpticsInteger(arguments, "blurRadius", LensOpticsPresetLibrary.DefaultTiltShiftBlurRadius);
                    if (!LensOpticsPresetLibrary.ApplyTiltShiftFocusBand(document, target.Id, focusYFrac, bandHeightFrac, blurRadius))
                        throw new ArgumentException($"The tilt-shift focus band of \"{target.Name}\" was refused and nothing "
                            + "was written: the layer must be a plain unlocked raster layer and no text draft may be open.");
                    parameters["focusYFrac"] = focusYFrac;
                    parameters["bandHeightFrac"] = bandHeightFrac;
                    parameters["blurRadius"] = blurRadius;
                    if (Rewritten(target)) rewritten.Add(target.Id);
                    break;
                }
                default:
                    throw new ArgumentException($"'{action}' is not a lens optics action; use "
                        + string.Join(", ", LensOpticsActions) + ".");
            }
        }
        catch (InvalidOperationException error)
        {
            // A document that refuses the edit is the client's request meeting an open draft or a lock:
            // report it as a refused argument rather than an unforeseen server fault.
            throw new ArgumentException(error.Message, error);
        }

        var edited = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(edited.Manifest);
        if (save) await SaveLensOpticsAsync(projectPath, edited, snapshot, rewritten, digest).ConfigureAwait(false);

        var touched = created ?? target;
        var result = new JsonObject
        {
            ["tool"] = LensOpticsToolName,
            ["action"] = action,
            ["projectPath"] = Path.GetFullPath(projectPath),
            ["canvas"] = new JsonObject { ["width"] = edited.Manifest.Width, ["height"] = edited.Manifest.Height },
            ["layerId"] = touched is null ? null : ProjectValidator.Uuid(touched.Id),
            ["layerName"] = touched?.Name,
            ["addedLayer"] = created is not null,
            ["pixelsRewritten"] = rewritten.Count > 0,
            ["changed"] = created is not null || rewritten.Count > 0,
            ["parameters"] = parameters,
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically behind the package digest guard. Only the rewritten or generated layer PNGs were "
                    + "re-encoded; reopen the project in the editor if it is open with unsaved changes."
                : "Dry run: the effect was computed and validated, but nothing was written.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.ToJsonString() }),
        };
    }

    /// <summary>The raster layer an action rewrites, resolved from the layerId argument.</summary>
    private static ProjectLayerRecord LensOpticsTarget(EditorDocument document, JsonObject arguments)
    {
        string text = ReadLensOpticsString(arguments, "layerId")
            ?? throw new ArgumentException("Pass layerId: the raster layer this action rewrites. Call get_project_state "
                + "for the layer UUIDs.");
        if (!Guid.TryParse(text, out var layerId)) throw new ArgumentException($"'{text}' is not a layer id.");
        return document.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId)
            ?? throw new ArgumentException($"No layer has id {text}; call get_project_state.");
    }

    /// <summary>
    /// Saves the edited package. Every asset it already held still has these bytes on disk, so only the
    /// surfaces this call actually replaced or generated are re-encoded.
    /// </summary>
    private static async Task SaveLensOpticsAsync(string projectPath, ProjectSnapshot edited, ProjectSnapshot loaded,
        IReadOnlySet<Guid> rewritten, byte[] digest)
    {
        var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var layer in loaded.Manifest.Layers)
        {
            if (rewritten.Contains(layer.Id)) continue;
            if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
            if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
        }
        await ProjectStore.SaveAsync(edited, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
            .ConfigureAwait(false);
    }

    private static string? ReadLensOpticsString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static double ReadLensOpticsNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number) && double.IsFinite(number)) return number;
            // A client that serialized a whole amount as 6 rather than 6.0 still means six.
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide)) return wide;
        }
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static int ReadLensOpticsInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 60.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && double.IsFinite(number) && Math.Abs(number - Math.Round(number)) < 1e-9)
                return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    /// <summary>An integer the action cannot work without, reported by the action that wants it.</summary>
    private static int ReadLensOpticsRequiredInteger(JsonObject arguments, string name, string action)
    {
        if (arguments[name] is null) throw new ArgumentException($"Pass {name} for {action}.");
        return ReadLensOpticsInteger(arguments, name, 0);
    }

    private static bool ReadLensOpticsFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
