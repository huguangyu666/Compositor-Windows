using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_camera_shake</c> tool: After Effects grade camera shake for one layer's transform
/// track. Like <c>editor_time_remap</c> it runs inside this server and needs no running editor — it
/// reads the project opened with <c>open_project</c>, writes the preset through
/// <see cref="CameraShakeLibrary"/> and saves it with the same digest guard as the other package
/// tools, so a shake never writes over a package that moved on disk since the client last read it.
/// <para>
/// Three presets share one seeded noise field: <c>handheld</c> (organic micro-shake),
/// <c>impactTrauma</c> (a heavy hit that peaks on the impact frame and decays to exactly zero) and
/// <c>breathingDrift</c> (a slow sway plus a lens pulse that starts and ends at rest). The authored
/// motion is sampled and the preset adds its offset on top of it, so a shake composes with existing
/// keyframes; clip in and out points are never moved, exactly like an AE <c>wiggle()</c>.
/// </para>
/// <para>
/// This file extends the same <c>Program</c> partial class the other tool files extend
/// (<c>EditorTools.cs</c>, <c>EditorTools.TimeRemap.cs</c>); registering it takes exactly two lines
/// in <c>Program.cs</c>: <c>foreach (var tool in CameraShakeTools()) ((JsonArray)result["tools"]!).Add(tool);</c>
/// in <c>ToolsList</c>, and <c>if (name == CameraShakeToolName) return await CallCameraShakeAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c> — the fallback expects a live editor pipe
/// and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class Program
{
    private const string CameraShakeToolName = "editor_camera_shake";

    private static IEnumerable<JsonObject> CameraShakeTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = CameraShakeToolName,
            ["description"] = "Shake one layer's transform track with a deterministic, seeded camera shake and save it as "
                + "one atomic manifest write. Three presets: "
                + "handheld is organic handheld micro-shake from a four-octave fractal noise field (amplitudePx, rotationDeg, "
                + "frequencyHz, seed) written on every frame of startFrame..endFrame; impactTrauma is a heavy "
                + "impact that reaches the full peakAmplitudePx/peakRotationDeg on impactFrame and decays exponentially "
                + "(decayRate) to exactly zero durationFrames later, so the last frame of the window is the authored pose "
                + "again and no residual offset is left behind; breathingDrift is a quiet inhale and exhale of sway and "
                + "lens scale (amplitudePx, scalePulse) that is exactly at rest on the first and last frame. "
                + "The authored keyframes inside the window are sampled and the shake is added on top of them, so existing "
                + "motion keeps its shape; clip in and out points, pixels, masks and every other property are untouched. "
                + "The same seed and window always produce the same frames. Refused with nothing written when the layer is a "
                + "folder or an adjustment layer, is position-locked, the window is empty or longer than "
                + CameraShakeLibrary.MaxShakeFrames + " frames, or a parameter is out of range. "
                + "Reads the project opened with open_project and saves one atomic manifest write; no running editor is needed. "
                + "Call get_project_state afterwards: key times and key counts change.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["preset"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(Enum.GetValues<CameraShakePreset>()
                            .Select(preset => (JsonNode?)JsonValue.Create(CameraShakeLibrary.Name(preset))).ToArray()),
                        ["description"] = "handheld, impactTrauma or breathingDrift.",
                    },
                    ["layerId"] = Field("string", "Layer UUID from get_project_state whose transform should shake. "
                        + "Folders, adjustment layers and position-locked layers are refused."),
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "handheld/breathingDrift: first shaken frame, inclusive. Defaults to 0.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1,
                        ["description"] = "handheld/breathingDrift: last shaken frame, inclusive. Defaults to the last frame "
                            + "of the timeline; a window past the current duration grows the timeline instead of being clipped.",
                    },
                    ["impactFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "impactTrauma: the frame the hit lands on, and the frame of peak amplitude. Defaults to 0.",
                    },
                    ["durationFrames"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 2, ["maximum"] = CameraShakeLibrary.MaxImpactFrames,
                        ["default"] = CameraShakeLibrary.DefaultImpactDurationFrames,
                        ["description"] = "impactTrauma: frames of decay after the impact. The window ends on "
                            + "impactFrame + durationFrames with exactly zero offset.",
                    },
                    ["amplitudePx"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = CameraShakeLibrary.MaxAmplitudePx,
                        ["default"] = CameraShakeLibrary.DefaultHandheldAmplitudePx,
                        ["description"] = "handheld/breathingDrift: peak displacement in document pixels.",
                    },
                    ["rotationDeg"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = CameraShakeLibrary.MaxRotationDeg,
                        ["default"] = CameraShakeLibrary.DefaultHandheldRotationDeg,
                        ["description"] = "handheld: peak roll in degrees.",
                    },
                    ["frequencyHz"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = .01, ["maximum"] = CameraShakeLibrary.MaxFrequencyHz,
                        ["default"] = CameraShakeLibrary.DefaultHandheldFrequencyHz,
                        ["description"] = "handheld: wobble rate in cycles per second. 3.5 is a relaxed hand, "
                            + "12 and up is a nervous one.",
                    },
                    ["peakAmplitudePx"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = CameraShakeLibrary.MaxAmplitudePx,
                        ["default"] = CameraShakeLibrary.DefaultImpactAmplitudePx,
                        ["description"] = "impactTrauma: displacement magnitude reached on the impact frame.",
                    },
                    ["peakRotationDeg"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = CameraShakeLibrary.MaxRotationDeg,
                        ["default"] = CameraShakeLibrary.DefaultImpactRotationDeg,
                        ["description"] = "impactTrauma: roll magnitude reached on the impact frame.",
                    },
                    ["decayRate"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = .01, ["maximum"] = CameraShakeLibrary.MaxDecayRate,
                        ["default"] = CameraShakeLibrary.DefaultImpactDecayRate,
                        ["description"] = "impactTrauma: exponential decay over the window. Larger is a shorter, "
                            + "harder jolt.",
                    },
                    ["scalePulse"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = CameraShakeLibrary.MaxScalePulse,
                        ["default"] = CameraShakeLibrary.DefaultBreathingScalePulse,
                        ["description"] = "breathingDrift: lens scale pulse at the top of the breath, as a fraction of the "
                            + "layer scale (0.015 is 1.5%).",
                    },
                    ["seed"] = new JsonObject
                    {
                        ["type"] = "integer", ["default"] = CameraShakeLibrary.DefaultSeed,
                        ["description"] = "handheld/impactTrauma: deterministic seed. The same seed and window always "
                            + "reproduce exactly the same frames; change it to pick another shake.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False computes and validates the shake but writes nothing, so a client can "
                            + "inspect the reply before committing.",
                    },
                },
                ["required"] = new JsonArray("layerId", "preset"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    private static async Task<JsonObject> CallCameraShakeAsync(JsonObject arguments)
    {
        string layerText = ReadCameraShakeString(arguments, "layerId")
            ?? throw new ArgumentException("Pass layerId from get_project_state.");
        if (!Guid.TryParse(layerText, out var layerId)) throw new ArgumentException($"'{layerText}' is not a layer id.");
        string presetText = ReadCameraShakeString(arguments, "preset") ?? throw new ArgumentException("Pass a preset: "
            + string.Join(", ", Enum.GetValues<CameraShakePreset>().Select(CameraShakeLibrary.Name)) + ".");
        if (!CameraShakeLibrary.TryParseName(presetText, out var preset))
            throw new ArgumentException($"'{presetText}' is not a shake preset; use "
                + string.Join(", ", Enum.GetValues<CameraShakePreset>().Select(CameraShakeLibrary.Name)) + ".");

        var snapshot = await LoadOpenProjectAsync();
        var layer = snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId)
            ?? throw new ArgumentException($"No layer has id {layerText}; call get_project_state.");
        if (layer.IsGroupOrFalse || layer.Adjustment is not null)
            throw new ArgumentException($"\"{layer.Name}\" is a folder or an adjustment layer, so it has no transform "
                + "track to shake. Choose a drawable layer or a text layer.");

        int lastTimelineFrame = snapshot.Manifest.Timeline is { } open ? open.DurationFrames - 1 : 119;
        int startFrame = ReadCameraShakeInteger(arguments, "startFrame", 0);
        int endFrame = ReadCameraShakeInteger(arguments, "endFrame", lastTimelineFrame);
        int impactFrame = ReadCameraShakeInteger(arguments, "impactFrame", 0);
        int durationFrames = ReadCameraShakeInteger(arguments, "durationFrames", CameraShakeLibrary.DefaultImpactDurationFrames);
        int seed = ReadCameraShakeInteger(arguments, "seed", CameraShakeLibrary.DefaultSeed);
        double amplitudePx = ReadCameraShakeNumber(arguments, "amplitudePx",
            preset == CameraShakePreset.BreathingDrift
                ? CameraShakeLibrary.DefaultBreathingAmplitudePx : CameraShakeLibrary.DefaultHandheldAmplitudePx);
        double rotationDeg = ReadCameraShakeNumber(arguments, "rotationDeg", CameraShakeLibrary.DefaultHandheldRotationDeg);
        double frequencyHz = ReadCameraShakeNumber(arguments, "frequencyHz", CameraShakeLibrary.DefaultHandheldFrequencyHz);
        double peakAmplitudePx = ReadCameraShakeNumber(arguments, "peakAmplitudePx", CameraShakeLibrary.DefaultImpactAmplitudePx);
        double peakRotationDeg = ReadCameraShakeNumber(arguments, "peakRotationDeg", CameraShakeLibrary.DefaultImpactRotationDeg);
        double decayRate = ReadCameraShakeNumber(arguments, "decayRate", CameraShakeLibrary.DefaultImpactDecayRate);
        double scalePulse = ReadCameraShakeNumber(arguments, "scalePulse", CameraShakeLibrary.DefaultBreathingScalePulse);
        bool save = ReadCameraShakeFlag(arguments, "save", true);

        var document = new EditorDocument(snapshot);
        var (first, last) = Window(preset, startFrame, endFrame, impactFrame, durationFrames);
        bool applied = preset switch
        {
            CameraShakePreset.Handheld => CameraShakeLibrary.ApplyHandheldShake(document, layerId, first, last,
                amplitudePx, rotationDeg, frequencyHz, seed),
            CameraShakePreset.ImpactTrauma => CameraShakeLibrary.ApplyImpactTraumaShake(document, layerId, impactFrame,
                durationFrames, peakAmplitudePx, peakRotationDeg, decayRate, seed),
            _ => CameraShakeLibrary.ApplySubtleBreathingDrift(document, layerId, first, last, amplitudePx, scalePulse),
        };
        if (!applied)
            throw new ArgumentException($"The {CameraShakeLibrary.Name(preset)} shake of \"{layer.Name}\" was refused and "
                + $"nothing was written: the window must hold at least two frames and stay inside "
                + $"{CameraShakeLibrary.MaxShakeFrames} frames and the timeline's keyframe ceiling, an impact must last "
                + $"2–{CameraShakeLibrary.MaxImpactFrames} frames from a non-negative frame, the layer must not be "
                + $"position-locked, and every parameter must stay inside its advertised range.");

        string project = projectPath ?? throw new ArgumentException("No project is open. Call open_project first.");
        var shaken = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(shaken.Manifest);
        if (save) await SaveAsync(shaken);

        var track = shaken.Manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        var properties = ShakenProperties(preset);
        var reply = new JsonObject
        {
            ["tool"] = CameraShakeToolName,
            ["preset"] = CameraShakeLibrary.Name(preset),
            ["layerId"] = ProjectValidator.Uuid(layerId),
            ["layerName"] = layer.Name,
            ["window"] = new JsonObject
            {
                ["firstFrame"] = first,
                ["lastFrame"] = last,
                ["frames"] = last - first + 1,
            },
        };
        switch (preset)
        {
            case CameraShakePreset.Handheld:
                reply["amplitudePx"] = amplitudePx;
                reply["rotationDeg"] = rotationDeg;
                reply["frequencyHz"] = frequencyHz;
                reply["seed"] = seed;
                break;
            case CameraShakePreset.ImpactTrauma:
                reply["durationFrames"] = durationFrames;
                reply["peakAmplitudePx"] = peakAmplitudePx;
                reply["peakRotationDeg"] = peakRotationDeg;
                reply["decayRate"] = decayRate;
                reply["seed"] = seed;
                break;
            default:
                reply["amplitudePx"] = amplitudePx;
                reply["scalePulse"] = scalePulse;
                break;
        }
        reply["properties"] = new JsonArray(properties
            .Select(property => (JsonNode?)JsonValue.Create(CameraShakePropertyName(property))).ToArray());
        reply["keyframeCount"] = track is null ? 0
            : properties.Sum(property => track.Keys(property)
                .Count(key => key.Frame >= first && key.Frame <= last));
        reply["saved"] = save;
        reply["projectPath"] = project;
        reply["note"] = save
            ? "Saved with the package tools' digest guard. Reopen the project in the editor if it is open with unsaved changes."
            : "Dry run: the shake was computed and validated but nothing was written.";
        return TextResult(reply.ToJsonString());
    }

    /// <summary>The frames a preset will write: the impact window ends after its decay, not before it.</summary>
    private static (int First, int Last) Window(CameraShakePreset preset, int startFrame, int endFrame,
        int impactFrame, int durationFrames) => preset == CameraShakePreset.ImpactTrauma
        ? (impactFrame, impactFrame + durationFrames)
        : (startFrame, endFrame);

    /// <summary>The properties a preset writes, in the reply's spelling.</summary>
    private static AnimationProperty[] ShakenProperties(CameraShakePreset preset) => preset switch
    {
        CameraShakePreset.Handheld => [AnimationProperty.PositionX, AnimationProperty.PositionY, AnimationProperty.Rotation],
        CameraShakePreset.ImpactTrauma => [AnimationProperty.PositionX, AnimationProperty.PositionY, AnimationProperty.Rotation],
        _ => [AnimationProperty.PositionX, AnimationProperty.PositionY, AnimationProperty.ScaleX, AnimationProperty.ScaleY],
    };

    /// <summary>The tool's name for an animated property, matching editor_timeline's values object.</summary>
    private static string CameraShakePropertyName(AnimationProperty property) => property switch
    {
        AnimationProperty.PositionX => "positionX",
        AnimationProperty.PositionY => "positionY",
        AnimationProperty.ScaleX => "scaleX",
        AnimationProperty.ScaleY => "scaleY",
        AnimationProperty.Rotation => "rotation",
        _ => property.ToString(),
    };

    private static string? ReadCameraShakeString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static double ReadCameraShakeNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static int ReadCameraShakeInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 3.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && Math.Abs(number - Math.Round(number)) < 1e-9) return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static bool ReadCameraShakeFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
