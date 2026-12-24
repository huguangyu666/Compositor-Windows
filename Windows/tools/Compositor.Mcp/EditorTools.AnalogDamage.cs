using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_analog_damage</c> tool: four deterministic analog-damage presets — 16mm scratches and
/// dust, CRT scanlines and vignette, VHS tape tracking failure and 35mm gate weave — applied to the
/// saved timeline in one call. Like <c>editor_glitch_transition</c> and <c>editor_export_video_hq</c> it
/// runs inside this server and needs no running editor: it reads the package opened with
/// <c>open_project</c>, lets <see cref="AnalogFilmDamageLibrary"/> build its clipped, deterministic
/// layers through the same single-step automation the app uses, and saves the result with the same
/// digest guard as the other package tools, so a preset never writes over a package that moved on disk
/// since the client last read it.
/// <para>
/// This file extends the same <c>Program</c> partial class the other tool files extend
/// (<c>EditorTools.cs</c>, <c>EditorTools.GlitchTransition.cs</c>, <c>EditorTools.VideoExport.cs</c>);
/// registering it takes exactly two lines in <c>Program.cs</c>:
/// <c>foreach (var tool in AnalogDamageTools()) ((JsonArray)result["tools"]!).Add(tool);</c>
/// in <c>ToolsList</c>, and <c>if (name == AnalogDamageToolName) return await CallAnalogDamageAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c> — the fallback expects a live editor pipe
/// and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class Program
{
    private const string AnalogDamageToolName = "editor_analog_damage";

    private const string FilmScratchesAction = "film_scratches_dust";
    private const string CrtScanlinesAction = "crt_scanlines";
    private const string VhsTrackingAction = "vhs_tracking_glitch";
    private const string FilmGateWeaveAction = "film_gate_weave";

    /// <summary>The four actions, in the order the schema lists them.</summary>
    private static readonly string[] AnalogDamageActions =
        [FilmScratchesAction, CrtScanlinesAction, VhsTrackingAction, FilmGateWeaveAction];

    private static IEnumerable<JsonObject> AnalogDamageTools()
    {
        yield return new JsonObject
        {
            ["name"] = AnalogDamageToolName,
            ["description"] = "Add one of four deterministic analog-damage looks to the saved timeline in one call: the wear an old print, a CRT "
                + "or a worn tape leaves on a shot. Every layer it adds is clipped strictly inside [startFrame, endFrame) and keyed only there, so a "
                + "frame before or after the range renders exactly as it did, and the whole preset is one history step. Actions: film_scratches_dust "
                + "lays 16mm vertical emulsion scratches and dust over the frame and jitters and flickers it across the clip (scratchCount 0-64, "
                + "dustCount 0-400, opacity, seed); crt_scanlines darkens the picture with a horizontal raster at lineSpacingPx and a lens vignette "
                + "(opacity rides on the layer, so the screen stays adjustable afterwards); vhs_tracking_glitch tears the picture sideways inside a "
                + "band rolling down the frame, with dropout snow, chroma fringes and scanlines keyed to intensity (bandCount 1-12, seed); "
                + "film_gate_weave rocks an existing layer a couple of pixels on both axes with a whisper of rotation, added on top of the position, "
                + "scale and rotation animation it already carries, and a matching cover zoom so the frame edges never open (targetLayerId, "
                + "maxOffsetPx 0-50, seed). Same arguments always render the same bytes. Reads the package opened with open_project and writes it back "
                + "with the digest guard; applying twice on one range stacks a second, independently named set of layers.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["action"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(AnalogDamageActions.Select(action => (JsonNode?)action).ToArray()),
                        ["description"] = "Preset to apply. Each one is a single timeline edit clipped to its own range.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["maximum"] = ProjectTimeline.MaxFrames - 1,
                        ["description"] = "First frame the preset is visible on. The clip is closed on [startFrame, endFrame), so this frame is "
                            + "inside the range.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 2, ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "Frame the preset stops before, so the range holds endFrame - startFrame frames and must hold at least "
                            + $"two. Frame endFrame itself is untouched.",
                    },
                    ["targetLayerId"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "film_gate_weave only, and required there: the layer whose own pixels should move. It must be a raster or "
                            + "text layer already in the project; a folder or an adjustment layer moves no picture and is refused.",
                    },
                    ["scratchCount"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = AnalogFilmDamageLibrary.MinScratchCount,
                        ["maximum"] = AnalogFilmDamageLibrary.MaxScratchCount,
                        ["default"] = AnalogFilmDamageLibrary.DefaultScratchCount,
                        ["description"] = "film_scratches_dust: vertical scratches to draw; a fraction are dark pressure marks instead of bright "
                            + "emulsion lines.",
                    },
                    ["dustCount"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = AnalogFilmDamageLibrary.MinDustCount,
                        ["maximum"] = AnalogFilmDamageLibrary.MaxDustCount,
                        ["default"] = AnalogFilmDamageLibrary.DefaultDustCount,
                        ["description"] = "film_scratches_dust: dust, dirt and hair specks to scatter. A call with no scratches and no dust is refused.",
                    },
                    ["lineSpacingPx"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = AnalogFilmDamageLibrary.MinLineSpacingPx,
                        ["maximum"] = AnalogFilmDamageLibrary.MaxLineSpacingPx,
                        ["default"] = AnalogFilmDamageLibrary.DefaultLineSpacingPx,
                        ["description"] = "crt_scanlines: distance between scanline centers in document pixels; a smaller pitch is a finer raster.",
                    },
                    ["bandCount"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = AnalogFilmDamageLibrary.MinBandCount,
                        ["maximum"] = AnalogFilmDamageLibrary.MaxBandCount,
                        ["default"] = AnalogFilmDamageLibrary.DefaultBandCount,
                        ["description"] = "vhs_tracking_glitch: tracking bars on the generated sheet.",
                    },
                    ["intensity"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = AnalogFilmDamageLibrary.MinIntensity,
                        ["maximum"] = AnalogFilmDamageLibrary.MaxIntensity,
                        ["default"] = AnalogFilmDamageLibrary.DefaultIntensity,
                        ["description"] = "vhs_tracking_glitch: failure strength. It scales the keyed tear amount, the bleed and the snow together.",
                    },
                    ["opacity"] = new JsonObject
                    {
                        ["type"] = "number", ["exclusiveMinimum"] = 0, ["maximum"] = 1,
                        ["description"] = "film_scratches_dust and crt_scanlines: layer opacity, greater than 0 through 1. Defaults: 0.55 for the film "
                            + "wear, 0.32 for the scanlines.",
                    },
                    ["maxOffsetPx"] = new JsonObject
                    {
                        ["type"] = "number", ["exclusiveMinimum"] = 0, ["maximum"] = AnalogFilmDamageLibrary.MaxGateOffsetPx,
                        ["default"] = AnalogFilmDamageLibrary.DefaultGateOffsetPx,
                        ["description"] = "film_gate_weave: peak offset on either axis in document pixels. 2.5 reads as a worn print rather than a "
                            + "camera shake.",
                    },
                    ["seed"] = new JsonObject
                    {
                        ["type"] = "integer", ["default"] = AnalogFilmDamageLibrary.DefaultSeed,
                        ["description"] = "Any integer; it alone decides where every scratch, band and wobble lands, so repeating a call with the same "
                            + "seed paints the same bytes.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False builds and validates the preset but writes nothing, so a client can inspect the reply before "
                            + "committing.",
                    },
                },
                ["required"] = new JsonArray("action", "startFrame", "endFrame"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = true, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Validates one preset request, applies it to a copy of the saved package, and saves that copy when
    /// asked. Every parameter is checked here so a bad call fails with a message about the argument rather
    /// than a refused edit deeper in.
    /// </summary>
    private static async Task<JsonObject> CallAnalogDamageAsync(JsonObject arguments)
    {
        string action = ReadAnalogDamageString(arguments, "action") ?? throw new ArgumentException("'action' is required.");
        if (!AnalogDamageActions.Contains(action, StringComparer.Ordinal))
            throw new ArgumentException($"'action' must be one of {string.Join(", ", AnalogDamageActions)}; '{action}' was requested.");

        int startFrame = ReadAnalogDamageInteger(arguments, "startFrame", int.MinValue);
        if (startFrame is < 0 || startFrame >= ProjectTimeline.MaxFrames)
            throw new ArgumentException($"'startFrame' must be 0 through {ProjectTimeline.MaxFrames - 1}.");
        int endFrame = ReadAnalogDamageInteger(arguments, "endFrame", int.MinValue);
        if (endFrame > ProjectTimeline.MaxFrames || endFrame - startFrame < AnalogFilmDamageLibrary.MinimumClipFrames)
            throw new ArgumentException($"'endFrame' must be startFrame + {AnalogFilmDamageLibrary.MinimumClipFrames} through "
                + $"{ProjectTimeline.MaxFrames}, so the clip holds at least {AnalogFilmDamageLibrary.MinimumClipFrames} frames.");

        int scratchCount = ReadAnalogDamageInteger(arguments, "scratchCount", AnalogFilmDamageLibrary.DefaultScratchCount);
        int dustCount = ReadAnalogDamageInteger(arguments, "dustCount", AnalogFilmDamageLibrary.DefaultDustCount);
        int lineSpacingPx = ReadAnalogDamageInteger(arguments, "lineSpacingPx", AnalogFilmDamageLibrary.DefaultLineSpacingPx);
        int bandCount = ReadAnalogDamageInteger(arguments, "bandCount", AnalogFilmDamageLibrary.DefaultBandCount);
        double intensity = ReadAnalogDamageNumber(arguments, "intensity", AnalogFilmDamageLibrary.DefaultIntensity);
        // The two actions that take an opacity have their own default, matching the C# API.
        double defaultOpacity = action == CrtScanlinesAction
            ? AnalogFilmDamageLibrary.DefaultScanlineOpacity : AnalogFilmDamageLibrary.DefaultScratchOpacity;
        double opacity = ReadAnalogDamageNumber(arguments, "opacity", defaultOpacity);
        double maxOffsetPx = ReadAnalogDamageNumber(arguments, "maxOffsetPx", AnalogFilmDamageLibrary.DefaultGateOffsetPx);
        int seed = ReadAnalogDamageInteger(arguments, "seed", AnalogFilmDamageLibrary.DefaultSeed);
        string? targetLayer = ReadAnalogDamageString(arguments, "targetLayerId");
        bool save = ReadAnalogDamageFlag(arguments, "save", true);

        if (scratchCount is < AnalogFilmDamageLibrary.MinScratchCount or > AnalogFilmDamageLibrary.MaxScratchCount)
            throw new ArgumentException($"'scratchCount' must be {AnalogFilmDamageLibrary.MinScratchCount} through "
                + $"{AnalogFilmDamageLibrary.MaxScratchCount}.");
        if (dustCount is < AnalogFilmDamageLibrary.MinDustCount or > AnalogFilmDamageLibrary.MaxDustCount)
            throw new ArgumentException($"'dustCount' must be {AnalogFilmDamageLibrary.MinDustCount} through "
                + $"{AnalogFilmDamageLibrary.MaxDustCount}.");
        if (action == FilmScratchesAction && (long)scratchCount + dustCount == 0)
            throw new ArgumentException("film_scratches_dust needs at least one scratch or one speck of dust.");
        if (lineSpacingPx is < AnalogFilmDamageLibrary.MinLineSpacingPx or > AnalogFilmDamageLibrary.MaxLineSpacingPx)
            throw new ArgumentException($"'lineSpacingPx' must be {AnalogFilmDamageLibrary.MinLineSpacingPx} through "
                + $"{AnalogFilmDamageLibrary.MaxLineSpacingPx} document pixels.");
        if (bandCount is < AnalogFilmDamageLibrary.MinBandCount or > AnalogFilmDamageLibrary.MaxBandCount)
            throw new ArgumentException($"'bandCount' must be {AnalogFilmDamageLibrary.MinBandCount} through "
                + $"{AnalogFilmDamageLibrary.MaxBandCount}.");
        if (intensity is < AnalogFilmDamageLibrary.MinIntensity or > AnalogFilmDamageLibrary.MaxIntensity)
            throw new ArgumentException($"'intensity' must be {AnalogFilmDamageLibrary.MinIntensity} through "
                + $"{AnalogFilmDamageLibrary.MaxIntensity}.");
        if (opacity is <= 0 or > 1)
            throw new ArgumentException("'opacity' must be greater than 0 and at most 1.");
        if (maxOffsetPx is <= 0 or > AnalogFilmDamageLibrary.MaxGateOffsetPx)
            throw new ArgumentException($"'maxOffsetPx' must be greater than 0 and at most {AnalogFilmDamageLibrary.MaxGateOffsetPx} "
                + "document pixels.");

        Guid targetLayerId = Guid.Empty;
        if (action == FilmGateWeaveAction)
        {
            if (targetLayer is null) throw new ArgumentException("film_gate_weave needs 'targetLayerId': the layer whose pixels should move.");
            if (!Guid.TryParse(targetLayer, out targetLayerId))
                throw new ArgumentException("'targetLayerId' must be the UUID of a layer in the open project.");
        }

        var snapshot = await LoadOpenProjectAsync();
        var before = snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
        if (action == FilmGateWeaveAction && !before.Contains(targetLayerId))
            throw new ArgumentException($"No layer {targetLayer} is in the open project; call get_project_state for the current ids.");
        var document = new EditorDocument(snapshot);
        bool applied = action switch
        {
            FilmScratchesAction => AnalogFilmDamageLibrary.ApplyFilmScratchesAndDust(
                document, startFrame, endFrame, scratchCount, dustCount, opacity, seed),
            CrtScanlinesAction => AnalogFilmDamageLibrary.ApplyCrtScanlines(
                document, startFrame, endFrame, lineSpacingPx, opacity),
            VhsTrackingAction => AnalogFilmDamageLibrary.ApplyVhsTrackingGlitch(
                document, startFrame, endFrame, bandCount, intensity, seed),
            _ => AnalogFilmDamageLibrary.ApplyFilmGateWeave(
                document, targetLayerId, startFrame, endFrame, maxOffsetPx, seed),
        };
        if (!applied)
            throw new ArgumentException($"The {action} preset was refused and nothing was written: the range must hold at least "
                + $"{AnalogFilmDamageLibrary.MinimumClipFrames} frames inside the timeline, every count, pitch, intensity, opacity and offset must be "
                + "in range, the gate weave needs a pixel layer it can move, and the generated layers must fit this document's pixel budget.");

        var updated = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(updated.Manifest);
        var added = updated.Manifest.Layers.Where(layer => !before.Contains(layer.Id)).ToArray();
        if (save)
        {
            // Generated layers are new files: naming them as rewritten keeps the rest of the package
            // untouched while still encoding the pixels this call just made.
            var written = added.Select(layer => layer.ImageFile).OfType<string>().ToHashSet(StringComparer.Ordinal);
            await SaveAsync(updated, written);
        }

        return TextResult(new JsonObject
        {
            ["tool"] = AnalogDamageToolName,
            ["action"] = action,
            // Every preset closes its clip on exactly the requested range, so that range is the window.
            ["window"] = new JsonObject
            {
                ["firstFrame"] = startFrame,
                ["lastFrame"] = endFrame - 1,
                ["frames"] = endFrame - startFrame,
            },
            ["targetLayerId"] = action == FilmGateWeaveAction ? ProjectValidator.Uuid(targetLayerId) : null,
            ["layers"] = new JsonArray(added.Select(layer => (JsonNode?)new JsonObject
            {
                ["id"] = ProjectValidator.Uuid(layer.Id),
                ["name"] = layer.Name,
                ["kind"] = layer.Adjustment is { } adjustment ? RawEnumText.Resolve<AdjustmentKind>(Enum.GetName(adjustment.Kind)!) : "raster",
            }).ToArray()),
            ["saved"] = save,
            ["projectPath"] = projectPath,
        }.ToJsonString());
    }

    private static string? ReadAnalogDamageString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static int ReadAnalogDamageInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 12.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && double.IsFinite(number) && Math.Abs(number - Math.Round(number)) < 1e-9)
                return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadAnalogDamageNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadAnalogDamageFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
