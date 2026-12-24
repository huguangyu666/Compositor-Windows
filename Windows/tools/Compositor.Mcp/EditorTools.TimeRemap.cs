using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_time_remap</c> tool: an After Effects style speed graph for one layer's authored
/// keyframes. Like <c>editor_export_video_hq</c> it runs inside this server and needs no running
/// editor — it reads the project opened with <c>open_project</c>, re-times the track through
/// <see cref="TimeRemapLibrary"/> and saves it with the same digest guard as the other package
/// tools, so a remap never writes over a package that moved on disk since the client last read it.
/// <para>
/// This file extends the same <c>Program</c> partial class the other tool files extend
/// (<c>EditorTools.cs</c>, <c>EditorTools.VideoExport.cs</c>); registering it takes exactly two lines
/// in <c>Program.cs</c>: <c>foreach (var tool in TimeRemapTools()) ((JsonArray)result["tools"]!).Add(tool);</c>
/// in <c>ToolsList</c>, and <c>if (name == TimeRemapToolName) return await CallTimeRemapAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c> — the fallback expects a live editor pipe
/// and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class Program
{
    private const string TimeRemapToolName = "editor_time_remap";

    private static IEnumerable<JsonObject> TimeRemapTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = TimeRemapToolName,
            ["description"] = "Re-time one layer's authored keyframes with an After Effects style speed graph. "
                + "The window is the layer track's first through last key, and every animated property keeps its authored "
                + "poses: each destination frame samples the warped clock, so the picture changes speed without any pixel, "
                + "transform, mask or clip being touched, and both endpoints keep their exact value. "
                + "Curves: easeInOutExpo (slow head, fast middle, slow tail), speedRampDip (fast, slow, fast), "
                + "speedRampPeak (slow, whip through the middle, slow — the frame rate contrast is (1 + intensity) / (1 - intensity), "
                + "nine times at the default 0.8), reverse (plays the keys backwards), stutterHold (one drawing per holdStep "
                + "frames, the anime on-twos/on-threes cadence, which always lands on the last authored pose) and "
                + "overshootElastic (springs past the tail and settles on it; the frames past the end hold the last pose). "
                + "intensity bends the clock and 0 leaves the straight line for every continuous curve. "
                + "A property with a single key is a constant and is left alone; a window longer than 2000 frames, a "
                + "position-locked layer or a track with fewer than two keys is refused with nothing written. "
                + "Reads the project opened with open_project and saves one atomic manifest write; no running editor is needed. "
                + "Call get_project_state afterwards: key times and key counts change.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["layerId"] = Field("string", "Layer UUID from get_project_state whose timeline track has at least two keys on one property."),
                    ["curve"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(Enum.GetValues<TimeRemapCurve>()
                            .Select(curve => (JsonNode?)JsonValue.Create(TimeRemapLibrary.Name(curve))).ToArray()),
                        ["description"] = "easeInOutExpo, speedRampDip, speedRampPeak, reverse, stutterHold or overshootElastic.",
                    },
                    ["intensity"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["default"] = TimeRemapLibrary.DefaultIntensity,
                        ["description"] = "How hard the curve bends the clock: 0 is the straight line and 1 the full shape "
                            + "(vertical tangents for easeInOutExpo, the widest whip for speedRampPeak). stutterHold is a cadence "
                            + "and ignores it; reverse always reverses and only eases the reversed clock.",
                    },
                    ["holdStep"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1, ["maximum"] = TimeRemapLibrary.MaxHoldStep, ["default"] = TimeRemapLibrary.DefaultHoldStep,
                        ["description"] = "stutterHold only: frames each drawing is held. 2 is on twos, 3 on threes.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False computes and validates the remapped track but writes nothing, so a client can inspect the reply before committing.",
                    },
                },
                ["required"] = new JsonArray("layerId", "curve"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    private static async Task<JsonObject> CallTimeRemapAsync(JsonObject arguments)
    {
        string layerText = ReadTimeRemapString(arguments, "layerId") ?? throw new ArgumentException("Pass layerId from get_project_state.");
        if (!Guid.TryParse(layerText, out var layerId)) throw new ArgumentException($"'{layerText}' is not a layer id.");
        string curveText = ReadTimeRemapString(arguments, "curve") ?? throw new ArgumentException("Pass a curve: "
            + string.Join(", ", Enum.GetValues<TimeRemapCurve>().Select(TimeRemapLibrary.Name)) + ".");
        if (!TimeRemapLibrary.TryParseName(curveText, out var curve))
            throw new ArgumentException($"'{curveText}' is not a speed curve; use "
                + string.Join(", ", Enum.GetValues<TimeRemapCurve>().Select(TimeRemapLibrary.Name)) + ".");
        double intensity = ReadTimeRemapNumber(arguments, "intensity", TimeRemapLibrary.DefaultIntensity);
        int holdStep = ReadTimeRemapInteger(arguments, "holdStep", TimeRemapLibrary.DefaultHoldStep);
        bool save = ReadTimeRemapFlag(arguments, "save", true);

        var snapshot = await LoadOpenProjectAsync();
        var layer = snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId)
            ?? throw new ArgumentException($"No layer has id {layerText}; call get_project_state.");
        var track = snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId)
            ?? throw new ArgumentException($"\"{layer.Name}\" has no timeline track, so there is no motion to re-time. "
                + "Add keyframes with editor_timeline first.");

        var animated = RemappedProperties(track);
        if (animated.Properties.Count == 0)
            throw new ArgumentException($"\"{layer.Name}\" has no property with two or more keys, so there is no motion to re-time.");

        var document = new EditorDocument(snapshot);
        if (!TimeRemapLibrary.ApplyTimeRemap(document, layerId, curve, intensity, holdStep))
            throw new ArgumentException($"The remap of \"{layer.Name}\" was refused and nothing was written: the window must span "
                + $"1–{TimeRemapLibrary.MaxRemapFrames} frames and still fit the timeline's keyframe ceiling, the layer must not be "
                + $"position-locked, intensity must be 0–1 and holdStep 1–{TimeRemapLibrary.MaxHoldStep}.");

        string project = projectPath ?? throw new ArgumentException("No project is open. Call open_project first.");
        var remapped = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(remapped.Manifest);
        if (save) await SaveAsync(remapped);

        return TextResult(new JsonObject
        {
            ["tool"] = TimeRemapToolName,
            ["layerId"] = ProjectValidator.Uuid(layerId),
            ["layerName"] = layer.Name,
            ["curve"] = TimeRemapLibrary.Name(curve),
            ["intensity"] = Math.Round(intensity, 6),
            ["holdStep"] = curve == TimeRemapCurve.StutterHold ? holdStep : null,
            ["window"] = new JsonObject
            {
                ["firstFrame"] = animated.First, ["lastFrame"] = animated.Last, ["frames"] = animated.Last - animated.First + 1,
            },
            ["properties"] = new JsonArray(animated.Properties
                .Select(property => (JsonNode?)JsonValue.Create(TimeRemapPropertyName(property))).ToArray()),
            ["keyframeCount"] = remapped.Manifest.Timeline?.Tracks
                .FirstOrDefault(candidate => candidate.LayerId == layerId) is { } rewritten
                ? animated.Properties.Sum(property => rewritten.Keys(property).Count) : 0,
            ["saved"] = save,
            ["projectPath"] = project,
            ["note"] = save
                ? "Saved with the package tools' digest guard. Reopen the project in the editor if it is open with unsaved changes."
                : "Dry run: the remapped track was computed and validated but nothing was written.",
        }.ToJsonString());
    }

    /// <summary>The properties a remap will rewrite, and the union window they share.</summary>
    private static (List<AnimationProperty> Properties, int First, int Last) RemappedProperties(LayerAnimationTrack track)
    {
        var properties = new List<AnimationProperty>();
        int first = int.MaxValue, last = int.MinValue;
        foreach (var property in Enum.GetValues<AnimationProperty>())
        {
            var keys = track.Keys(property);
            if (keys.Count < 2) continue;
            properties.Add(property);
            first = Math.Min(first, keys[0].Frame);
            last = Math.Max(last, keys[^1].Frame);
        }
        return (properties, first, last);
    }

    /// <summary>The tool's name for an animated property, matching editor_timeline's values object.</summary>
    private static string TimeRemapPropertyName(AnimationProperty property) => property switch
    {
        AnimationProperty.PositionX => "positionX",
        AnimationProperty.PositionY => "positionY",
        AnimationProperty.ScaleX => "scaleX",
        AnimationProperty.ScaleY => "scaleY",
        AnimationProperty.Rotation => "rotation",
        AnimationProperty.RotateX => "rotateX",
        AnimationProperty.RotateY => "rotateY",
        AnimationProperty.Perspective => "perspective",
        AnimationProperty.Opacity => "opacity",
        AnimationProperty.EffectAmount => "effectAmount",
        _ => property.ToString(),
    };

    private static string? ReadTimeRemapString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static double ReadTimeRemapNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static int ReadTimeRemapInteger(JsonObject arguments, string name, int fallback)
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

    private static bool ReadTimeRemapFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
