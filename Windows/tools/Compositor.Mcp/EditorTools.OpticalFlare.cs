using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_optical_flare</c> tool: four AE Optical Flares style lens artifacts written by
/// <see cref="OpticalFlareLibrary"/> in one call each. Like <c>editor_glitch_transition</c> and
/// <c>editor_motion_graphics</c> it runs inside this server and needs no running editor — it reads
/// the package opened with <c>open_project</c>, lets the library add its clipped, blended, fully
/// keyed layer through the same single-step automation the app uses, and saves the result with the
/// same digest guard as the other package tools, so a flare never writes over a package that moved
/// on disk since the client last read it.
/// <para>
/// The four actions are the whole optical-flare grammar: <c>anamorphic_streak</c> (Cinema Scope
/// horizontal streak with a blown-out kernel), <c>hex_bokeh_flare</c> (hexagonal aperture ghosts
/// strung along the optical axis through the canvas center), <c>prism_light_leak</c> (warm orange
/// film-edge leak dispersing into a violet and cyan rainbow) and <c>spotlight_sweep</c> (a volumetric
/// cone that translates and swings across the frame). Every layer composits with Screen or Linear
/// Dodge, so a flare only adds light, and every clip is closed inside <c>[startFrame, endFrame)</c>,
/// so nothing leaks onto a neighboring frame.
/// </para>
/// <para>
/// This file extends the same <c>Program</c> partial class the other editor-tool files extend
/// (<c>EditorTools.cs</c>, <c>EditorTools.GlitchTransition.cs</c>, <c>EditorTools.CameraShake.cs</c>);
/// registering it takes exactly two lines in <c>Program.cs</c>:
/// <c>foreach (var tool in OpticalFlareTools()) ((JsonArray)result["tools"]!).Add(tool);</c> in
/// <c>ToolsList</c>, and <c>if (name == OpticalFlareToolName) return await CallOpticalFlareAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c> — the fallback expects a live editor pipe
/// and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class Program
{
    private const string OpticalFlareToolName = "editor_optical_flare";

    /// <summary>The actions the tool accepts, in the order the schema advertises them.</summary>
    private static readonly string[] OpticalFlareActions =
        ["anamorphic_streak", "hex_bokeh_flare", "prism_light_leak", "spotlight_sweep"];

    /// <summary>
    /// The library's own default strength per action, so a client that omits intensity gets the same
    /// flare the C# API builds with no arguments. The spread actions have no strength of their own and
    /// ignore it.
    /// </summary>
    private static readonly Dictionary<string, double> OpticalFlareIntensities = new(StringComparer.Ordinal)
    {
        ["anamorphic_streak"] = OpticalFlareLibrary.DefaultStreakIntensity,
        ["prism_light_leak"] = OpticalFlareLibrary.DefaultLeakIntensity,
    };

    private static IEnumerable<JsonObject> OpticalFlareTools()
    {
        yield return new JsonObject
        {
            ["name"] = OpticalFlareToolName,
            ["description"] = "Add one deterministic AE Optical Flares style lens artifact to the saved timeline in one call. Each action "
                + "generates its own procedural layer, closes it strictly inside startFrame..endFrame, keys it in and out, and composites "
                + "it with Screen or Linear Dodge, so light is added and existing pixels are never darkened. Actions: anamorphic_streak paints "
                + "a Cinema Scope horizontal flare through (xFrac, yFrac) — razor white core, crimson inner band, cyan halo and a blown-out "
                + "kernel of reachable width streakWidthFrac; hex_bokeh_flare strings hexagonal aperture ghosts along the optical axis from "
                + "(sourceXFrac, sourceYFrac) through the canvas center, alternating warm glass and cool coating tints; prism_light_leak pours a "
                + "warm orange film-edge leak in from one side that disperses into a violet and cyan rainbow as it fades across the frame; "
                + "spotlight_sweep swings a volumetric cone from startXFrac to endXFrac with a near-white lamp bloom at its source. color is an "
                + "optional sRGB [red, green, blue] tint that replaces the action's own accent while its optical signature stays. The same "
                + "arguments always render the same bytes, and applying twice stacks a second, independently named layer. Reads the package "
                + "opened with open_project and writes it back with the digest guard; no running editor is needed. Call get_project_state "
                + "afterwards: the layer list and the timeline change.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["action"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(OpticalFlareActions.Select(action => (JsonNode?)JsonValue.Create(action)).ToArray()),
                        ["description"] = "Optical flare to apply. Each one is a single timeline edit clipped to its own window.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["maximum"] = ProjectTimeline.MaxFrames - 2,
                        ["description"] = "First frame the flare is visible on, inclusive. Frames before it are untouched.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 2, ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "First frame the flare is invisible on, exclusive: the clip is startFrame..endFrame, so the window "
                            + "needs at least two frames. A window past the current duration grows the timeline instead of being clipped.",
                    },
                    ["xFrac"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["default"] = 0.5,
                        ["description"] = "anamorphic_streak: streak center across the canvas, 0 is the left edge and 1 the right.",
                    },
                    ["yFrac"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["default"] = 0.45,
                        ["description"] = "anamorphic_streak: streak center down the canvas, 0 is the top edge and 1 the bottom.",
                    },
                    ["sourceXFrac"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["default"] = 0.72,
                        ["description"] = "hex_bokeh_flare: the light source across the canvas that the ghost chain reflects away from.",
                    },
                    ["sourceYFrac"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["default"] = 0.28,
                        ["description"] = "hex_bokeh_flare: the light source down the canvas.",
                    },
                    ["ghostCount"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1, ["maximum"] = OpticalFlareLibrary.MaxGhostCount,
                        ["default"] = OpticalFlareLibrary.DefaultGhostCount,
                        ["description"] = "hex_bokeh_flare: number of ghosts in the chain.",
                    },
                    ["fromLeft"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "prism_light_leak: true leaks in from the left edge, false from the right.",
                    },
                    ["intensity"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0.05, ["maximum"] = OpticalFlareLibrary.MaxIntensity,
                        ["description"] = "anamorphic_streak/prism_light_leak: glow strength. Defaults to 0.85 for a streak and 0.75 for a leak.",
                    },
                    ["streakWidthFrac"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0.10, ["maximum"] = 1.60,
                        ["default"] = OpticalFlareLibrary.DefaultStreakWidthFrac,
                        ["description"] = "anamorphic_streak: horizontal reach of the streak as a fraction of the canvas width.",
                    },
                    ["startXFrac"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1,
                        ["default"] = OpticalFlareLibrary.DefaultSweepStartXFrac,
                        ["description"] = "spotlight_sweep: horizontal position the cone starts from.",
                    },
                    ["endXFrac"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1,
                        ["default"] = OpticalFlareLibrary.DefaultSweepEndXFrac,
                        ["description"] = "spotlight_sweep: horizontal position the cone ends on.",
                    },
                    ["coneWidthFrac"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0.04, ["maximum"] = 0.90,
                        ["default"] = OpticalFlareLibrary.DefaultConeWidthFrac,
                        ["description"] = "spotlight_sweep: cone width at the bottom edge as a fraction of the canvas width.",
                    },
                    ["color"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 3, ["maxItems"] = 3,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "Optional sRGB [red, green, blue] accent, each channel 0-1. The action's optical signature (the "
                            + "crimson band, the white core, the cool ghosts, the lamp bloom) is unaffected. Omit for the action's own tint.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False builds and validates the flare layer but writes nothing, so a client can inspect the reply "
                            + "before committing.",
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
    /// Validates one flare request, applies it to a copy of the saved package, and saves that copy when
    /// asked. Every parameter is checked here so a bad call fails with a message about the argument
    /// rather than a refused edit deeper in.
    /// </summary>
    private static async Task<JsonObject> CallOpticalFlareAsync(JsonObject arguments)
    {
        string action = ReadOpticalFlareString(arguments, "action") ?? throw new ArgumentException("'action' is required.");
        if (!OpticalFlareActions.Contains(action, StringComparer.Ordinal))
            throw new ArgumentException($"'action' must be one of {string.Join(", ", OpticalFlareActions)}; '{action}' was requested.");

        int startFrame = ReadOpticalFlareInteger(arguments, "startFrame", int.MinValue);
        if (startFrame is < 0 || startFrame >= ProjectTimeline.MaxFrames - 1)
            throw new ArgumentException($"'startFrame' must be 0 through {ProjectTimeline.MaxFrames - 2}.");
        int endFrame = ReadOpticalFlareInteger(arguments, "endFrame", int.MinValue);
        if (endFrame > ProjectTimeline.MaxFrames) throw new ArgumentException($"'endFrame' must not pass {ProjectTimeline.MaxFrames}.");
        if (endFrame < startFrame + 2L) throw new ArgumentException("'endFrame' is exclusive, so the window must hold at least two frames.");

        double intensity = ReadOpticalFlareNumber(arguments, "intensity",
            OpticalFlareIntensities.TryGetValue(action, out double documented) ? documented : OpticalFlareLibrary.DefaultStreakIntensity);
        if (intensity is < 0.05 or > OpticalFlareLibrary.MaxIntensity)
            throw new ArgumentException($"'intensity' must be 0.05 through {OpticalFlareLibrary.MaxIntensity}.");
        double strength = intensity;

        int ghostCount = ReadOpticalFlareInteger(arguments, "ghostCount", OpticalFlareLibrary.DefaultGhostCount);
        if (ghostCount is < 1 || ghostCount > OpticalFlareLibrary.MaxGhostCount)
            throw new ArgumentException($"'ghostCount' must be 1 through {OpticalFlareLibrary.MaxGhostCount}.");
        bool fromLeft = ReadOpticalFlareFlag(arguments, "fromLeft", true);
        var tint = ReadOpticalFlareColor(arguments);
        bool save = ReadOpticalFlareFlag(arguments, "save", true);

        var snapshot = await LoadOpenProjectAsync();
        var before = snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
        var document = new EditorDocument(snapshot);
        var layer = action switch
        {
            "anamorphic_streak" => OpticalFlareLibrary.ApplyAnamorphicStreak(document,
                ReadOpticalFlareNumber(arguments, "xFrac", 0.5), ReadOpticalFlareNumber(arguments, "yFrac", 0.45),
                startFrame, endFrame, tint, strength,
                ReadOpticalFlareNumber(arguments, "streakWidthFrac", OpticalFlareLibrary.DefaultStreakWidthFrac)),
            "hex_bokeh_flare" => OpticalFlareLibrary.ApplyHexBokehFlare(document,
                ReadOpticalFlareNumber(arguments, "sourceXFrac", 0.72), ReadOpticalFlareNumber(arguments, "sourceYFrac", 0.28),
                startFrame, endFrame, ghostCount, tint),
            "prism_light_leak" => OpticalFlareLibrary.ApplyPrismLightLeak(document, startFrame, endFrame, fromLeft, strength),
            _ => OpticalFlareLibrary.ApplySpotlightSweep(document,
                startFrame, endFrame,
                ReadOpticalFlareNumber(arguments, "startXFrac", OpticalFlareLibrary.DefaultSweepStartXFrac),
                ReadOpticalFlareNumber(arguments, "endXFrac", OpticalFlareLibrary.DefaultSweepEndXFrac),
                ReadOpticalFlareNumber(arguments, "coneWidthFrac", OpticalFlareLibrary.DefaultConeWidthFrac),
                tint),
        };
        if (layer is null)
            throw new ArgumentException($"The {action} flare was refused and nothing was written: startFrame must be 0 or later, "
                + $"endFrame exclusive inside {ProjectTimeline.MaxFrames}, the window at least two frames long, every coordinate inside "
                + "0-1, every tint channel inside 0-1, and the generated layer must fit this document's pixel budget.");

        var updated = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(updated.Manifest);
        var added = updated.Manifest.Layers.Where(candidate => !before.Contains(candidate.Id)).ToArray();
        if (save)
        {
            // Generated layers are new files: naming them as rewritten keeps the rest of the package
            // untouched while still encoding the pixels this call just made.
            var written = added.Select(candidate => candidate.ImageFile).OfType<string>().ToHashSet(StringComparer.Ordinal);
            await SaveAsync(updated, written);
        }

        var track = updated.Manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layer.Id);
        return TextResult(new JsonObject
        {
            ["tool"] = OpticalFlareToolName,
            ["action"] = action,
            ["window"] = new JsonObject
            {
                ["firstFrame"] = startFrame,
                ["lastFrame"] = endFrame - 1,
                ["frames"] = endFrame - startFrame,
                ["closed"] = track is not null && track.InFrame == startFrame && track.OutFrame == endFrame,
            },
            ["layer"] = new JsonObject
            {
                ["id"] = ProjectValidator.Uuid(layer.Id),
                ["name"] = layer.Name,
                ["blendMode"] = RawEnumText.Resolve<LayerBlendMode>(Enum.GetName(layer.BlendMode ?? LayerBlendMode.Normal)!),
            },
            ["keyframeCount"] = track is null ? 0
                : Enum.GetValues<AnimationProperty>().Sum(property => track.Keys(property).Count),
            ["saved"] = save,
            ["projectPath"] = projectPath,
            ["note"] = save
                ? "Saved with the package tools' digest guard. Reopen the project in the editor if it is open with unsaved changes."
                : "Dry run: the flare was built and validated but nothing was written.",
        }.ToJsonString());
    }

    private static string? ReadOpticalFlareString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static int ReadOpticalFlareInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 8.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && Math.Abs(number - Math.Round(number)) < 1e-9) return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadOpticalFlareNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadOpticalFlareFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    /// <summary>
    /// The optional sRGB tint, or null when the caller left it out. A supplied color must be three
    /// finite channels from 0 to 1 — the range the adjustment record validates.
    /// </summary>
    private static AdjustmentColor? ReadOpticalFlareColor(JsonObject arguments)
    {
        if (!arguments.TryGetPropertyValue("color", out JsonNode? node) || node is null) return null;
        if (node is not JsonArray channels || channels.Count != 3)
            throw new ArgumentException("'color' must be three sRGB channels from 0 to 1.");
        var values = new double[3];
        for (int index = 0; index < channels.Count; index++)
        {
            if (channels[index] is not JsonValue value || !value.TryGetValue(out double channel) || !double.IsFinite(channel) || channel is < 0 or > 1)
                throw new ArgumentException("'color' channels must be finite numbers from 0 to 1.");
            values[index] = channel;
        }
        return new AdjustmentColor(values[0], values[1], values[2]);
    }
}
