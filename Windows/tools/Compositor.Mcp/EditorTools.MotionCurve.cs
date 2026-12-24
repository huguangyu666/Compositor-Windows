using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_motion_curve</c> tool: After Effects grade physical motion — damped spring
/// entrances, elastic scale pops, anticipation whips and S-curve settles — baked onto one layer of
/// a saved .comp timeline as one key per frame. Like <c>editor_apply_bezier_curve</c> and
/// <c>editor_apply_film_lut</c> it runs inside this server and needs no running editor: it reads the
/// package on disk through <see cref="ProjectStore"/>, bakes the curve through
/// <see cref="MotionCurvePresetLibrary"/> on a forked document, validates the manifest with
/// <see cref="ProjectValidator.Validate"/> and saves with the package digest it captured before
/// reading, so a package another writer moved on disk is refused instead of overwritten.
/// <para>
/// Four presets share the one tool, because they are the same operation with a different curve:
/// <c>springSlideIn</c> (a damped harmonic entrance that overshoots and rebounds onto the authored
/// pose), <c>elasticPopScale</c> (a scale that springs through its target by the requested
/// overshoot), <c>anticipationWhip</c> (a wind-up away from the travel, then a whip that crosses the
/// target and settles on it) and <c>smoothSettleRotate</c> (a quintic S-curve between two rolls).
/// The keys are ordinary linear track entries, so the editor's existing evaluator reproduces the
/// curve exactly and the whole segment stays editable; a bake that rides on authored keyframes
/// samples them and adds its offset on top.
/// </para>
/// <para>
/// Register it in <c>Program.cs</c> the way that file registers its siblings. The
/// namespace-qualified spelling avoids the simple name <c>EditorTools</c>, which that file also uses
/// for its live-tool enumerator:
/// <code>
/// // in ToolsList:
/// foreach (var tool in Compositor.Mcp.EditorTools.MotionCurveTools()) ((JsonArray)result["tools"]!).Add(tool);
/// // in CallToolAsync, before the editor_ fallback:
/// if (name == Compositor.Mcp.EditorTools.MotionCurveToolName)
///     return await Compositor.Mcp.EditorTools.CallMotionCurveAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string MotionCurveToolName = "editor_motion_curve";

    /// <summary>The properties each preset bakes, in the order the reply lists them.</summary>
    private static readonly (AnimationProperty Property, string Name)[] MotionCurveProperties =
    [
        (AnimationProperty.PositionX, "positionX"), (AnimationProperty.PositionY, "positionY"),
        (AnimationProperty.ScaleX, "scaleX"), (AnimationProperty.ScaleY, "scaleY"),
        (AnimationProperty.Rotation, "rotation"),
    ];

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallMotionCurveAsync"/> so a server that
    /// keeps its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> MotionCurveTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        var presets = new JsonArray(Enum.GetValues<MotionCurvePreset>()
            .Select(preset => (JsonNode?)JsonValue.Create(MotionCurvePresetLibrary.Name(preset))).ToArray());

        yield return new JsonObject
        {
            ["name"] = MotionCurveToolName,
            ["description"] = "Bake an After Effects grade physical motion curve onto one layer of a saved .comp timeline "
                + "and save it as one atomic manifest write; no running editor is needed. Four presets: "
                + "springSlideIn starts the layer fromOffsetX/fromOffsetY away from where it belongs and lets a damped "
                + "spring (stiffness, damping) throw it through that pose and settle it back exactly on the authored pose; "
                + "elasticPopScale springs the scale from fromScale through toScale with overshoot of the travel past the "
                + "target, then bounces it onto the target; anticipationWhip winds the layer pullbackRatio of the travel "
                + "away from its destination, fires through deltaX/deltaY at speed, rebounds once and stops on it; "
                + "smoothSettleRotate runs rotation from fromDeg to toDeg on a quintic S-curve that leaves and arrives at "
                + "rest. Every curve is sampled on every frame of startFrame..endFrame (inclusive), so it is exact under "
                + "the editor's linear evaluator; the first and last frames carry the requested values exactly. "
                + "springSlideIn and anticipationWhip sample the authored keyframes inside the window and add their offset "
                + "on top, so they compose with existing motion; elasticPopScale and smoothSettleRotate write absolute "
                + "scale and rotation. Keys outside the window, pixels, masks and every other property are untouched, and "
                + "a window that opens displaced from the pose before it is braced with one hold on the previous frame. "
                + "Refused with nothing written when the layer is a folder or an adjustment layer, is position-locked, "
                + "the window is empty or longer than " + MotionCurvePresetLibrary.MaxCurveFrames + " frames, or a "
                + "parameter is out of range. Reads the project opened with open_project and saves one atomic manifest "
                + "write. Call get_project_state afterwards: key times and key counts change.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string",
                        "Absolute .comp project folder (the folder holding manifest.json) to read and write."),
                    ["layerId"] = Field("string",
                        "Layer UUID from get_project_state whose transform track receives the curve. Folders and "
                        + "adjustment layers are refused, because they carry no placement of their own."),
                    ["preset"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = presets,
                        ["description"] = "springSlideIn, elasticPopScale, anticipationWhip or smoothSettleRotate.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0,
                        ["description"] = "First timeline frame of the curve, inclusive. It carries the start pose.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1,
                        ["description"] = "Last timeline frame of the curve, inclusive and strictly after startFrame. "
                            + "The window is at most " + MotionCurvePresetLibrary.MaxCurveFrames + " frames long, and a "
                            + "window past the current duration grows the timeline instead of being clipped.",
                    },
                    ["fromOffsetX"] = new JsonObject
                    {
                        ["type"] = "number", ["default"] = 0,
                        ["description"] = "springSlideIn: horizontal displacement on startFrame, in document pixels. "
                            + "The layer arrives from here and overshoots past its authored pose before it settles.",
                    },
                    ["fromOffsetY"] = new JsonObject
                    {
                        ["type"] = "number", ["default"] = 0,
                        ["description"] = "springSlideIn: vertical displacement on startFrame, in document pixels.",
                    },
                    ["stiffness"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = MotionCurvePresetLibrary.MinStiffness,
                        ["maximum"] = MotionCurvePresetLibrary.MaxStiffness, ["default"] = MotionCurvePresetLibrary.DefaultStiffness,
                        ["description"] = "springSlideIn: spring stiffness, as the square of its natural angular "
                            + "frequency. Larger is a faster, tighter entrance.",
                    },
                    ["damping"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = MotionCurvePresetLibrary.MinDamping,
                        ["maximum"] = MotionCurvePresetLibrary.MaxDamping, ["default"] = MotionCurvePresetLibrary.DefaultDamping,
                        ["description"] = "springSlideIn: damping coefficient of a unit mass. 14 is about 0.55 of "
                            + "critical and overshoots by roughly 15 percent; larger settles flatter.",
                    },
                    ["fromScale"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = MotionCurvePresetLibrary.MaxScale,
                        ["default"] = 0,
                        ["description"] = "elasticPopScale: scale on startFrame. 0 pops in from nothing and is held at "
                            + "the smallest scale the timeline accepts, .001.",
                    },
                    ["toScale"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = MotionCurvePresetLibrary.MinScale,
                        ["maximum"] = MotionCurvePresetLibrary.MaxScale, ["default"] = 1,
                        ["description"] = "elasticPopScale: scale on endFrame, exactly.",
                    },
                    ["overshoot"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = MotionCurvePresetLibrary.MaxOvershoot,
                        ["default"] = MotionCurvePresetLibrary.DefaultOvershoot,
                        ["description"] = "elasticPopScale: peak rebound past the target, as a fraction of the travel. "
                            + "0 is a plain settle with no bounce.",
                    },
                    ["deltaX"] = new JsonObject
                    {
                        ["type"] = "number", ["default"] = 0,
                        ["description"] = "anticipationWhip: horizontal travel, in document pixels. endFrame ends at "
                            + "the authored pose plus this travel.",
                    },
                    ["deltaY"] = new JsonObject
                    {
                        ["type"] = "number", ["default"] = 0,
                        ["description"] = "anticipationWhip: vertical travel, in document pixels.",
                    },
                    ["pullbackRatio"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = MotionCurvePresetLibrary.MaxPullbackRatio,
                        ["default"] = MotionCurvePresetLibrary.DefaultPullbackRatio,
                        ["description"] = "anticipationWhip: depth of the wind-up before the whip fires, as a fraction "
                            + "of the travel. 0.18 pulls back 18 percent first.",
                    },
                    ["fromDeg"] = new JsonObject
                    {
                        ["type"] = "number", ["default"] = 0,
                        ["description"] = "smoothSettleRotate: absolute rotation on startFrame, in degrees.",
                    },
                    ["toDeg"] = new JsonObject
                    {
                        ["type"] = "number", ["default"] = 0,
                        ["description"] = "smoothSettleRotate: absolute rotation on endFrame, in degrees.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False computes and validates the curve but writes nothing, so a client can "
                            + "inspect the reply before committing.",
                    },
                },
                ["required"] = new JsonArray("projectPath", "layerId", "preset", "startFrame", "endFrame"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Runs the tool. The package is read and digested, the curve is baked through
    /// <see cref="MotionCurvePresetLibrary"/> on a forked <see cref="EditorDocument"/>, the resulting
    /// manifest is validated and (unless <c>save</c> is false) written through the same atomic
    /// manifest-last save every package tool uses. Every refusal happens before the package is
    /// touched.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing or malformed, the folder is not a
    /// project, the layer cannot carry the curve, or the curve was refused.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the resulting manifest is invalid.</exception>
    /// <exception cref="ProjectConflictException">The package changed on disk since it was read.</exception>
    /// <exception cref="IOException">The package cannot be written.</exception>
    public static async Task<JsonObject> CallMotionCurveAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadMotionCurveString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to read and write.");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
        string layerText = ReadMotionCurveString(arguments, "layerId")
            ?? throw new ArgumentException("Pass layerId from get_project_state.");
        if (!Guid.TryParse(layerText, out var layerId) || layerId == Guid.Empty)
            throw new ArgumentException($"'{layerText}' is not a layer id.");
        string presetText = ReadMotionCurveString(arguments, "preset")
            ?? throw new ArgumentException("Pass preset: " + string.Join(", ",
                Enum.GetValues<MotionCurvePreset>().Select(MotionCurvePresetLibrary.Name)) + ".");
        if (!MotionCurvePresetLibrary.TryParseName(presetText, out var preset))
            throw new ArgumentException($"'{presetText}' is not a motion curve; use "
                + string.Join(", ", Enum.GetValues<MotionCurvePreset>().Select(MotionCurvePresetLibrary.Name)) + ".");

        int startFrame = ReadMotionCurveInteger(arguments, "startFrame");
        int endFrame = ReadMotionCurveInteger(arguments, "endFrame");

        double fromOffsetX = ReadMotionCurveNumber(arguments, "fromOffsetX", 0);
        double fromOffsetY = ReadMotionCurveNumber(arguments, "fromOffsetY", 0);
        double stiffness = ReadMotionCurveNumber(arguments, "stiffness", MotionCurvePresetLibrary.DefaultStiffness);
        double damping = ReadMotionCurveNumber(arguments, "damping", MotionCurvePresetLibrary.DefaultDamping);
        double fromScale = ReadMotionCurveNumber(arguments, "fromScale", 0);
        double toScale = ReadMotionCurveNumber(arguments, "toScale", 1);
        double overshoot = ReadMotionCurveNumber(arguments, "overshoot", MotionCurvePresetLibrary.DefaultOvershoot);
        double deltaX = ReadMotionCurveNumber(arguments, "deltaX", 0);
        double deltaY = ReadMotionCurveNumber(arguments, "deltaY", 0);
        double pullbackRatio = ReadMotionCurveNumber(arguments, "pullbackRatio", MotionCurvePresetLibrary.DefaultPullbackRatio);
        double fromDeg = ReadMotionCurveNumber(arguments, "fromDeg", 0);
        double toDeg = ReadMotionCurveNumber(arguments, "toDeg", 0);
        bool save = ReadMotionCurveFlag(arguments, "save", true);

        // Capture the package before reading it: a writer racing this call makes the save refuse
        // rather than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var layer = snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId)
            ?? throw new ArgumentException($"No layer has id {layerText}; call get_project_state.");

        var document = new EditorDocument(snapshot);
        bool applied = preset switch
        {
            MotionCurvePreset.SpringSlideIn => MotionCurvePresetLibrary.ApplySpringSlideIn(
                document, layerId, startFrame, endFrame, fromOffsetX, fromOffsetY, stiffness, damping),
            MotionCurvePreset.ElasticPopScale => MotionCurvePresetLibrary.ApplyElasticPopScale(
                document, layerId, startFrame, endFrame, fromScale, toScale, overshoot),
            MotionCurvePreset.AnticipationWhip => MotionCurvePresetLibrary.ApplyAnticipationWhip(
                document, layerId, startFrame, endFrame, deltaX, deltaY, pullbackRatio),
            MotionCurvePreset.SmoothSettleRotate => MotionCurvePresetLibrary.ApplySmoothSettleRotate(
                document, layerId, startFrame, endFrame, fromDeg, toDeg),
            _ => false,
        };
        if (!applied)
            throw new ArgumentException($"The {MotionCurvePresetLibrary.Name(preset)} curve on \"{layer.Name}\" was "
                + "refused and nothing was written: " + MotionCurveRefusal(preset));

        var properties = MotionCurvePresetProperties(preset);
        var written = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(written.Manifest);
        if (save)
        {
            // The curve writes motion only, never pixels: every asset the package already held is
            // still on disk with these exact bytes.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in snapshot.Manifest.Layers)
            {
                if (candidate.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (candidate.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(written, projectPath, unchanged, cancellation: default,
                expectedDiskDigest: digest).ConfigureAwait(false);
        }

        var track = written.Manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        int offset = track?.ContentOffsetFrames is { } contentOffset ? contentOffset - track.InFrame : 0;
        int firstKey = startFrame + offset, lastKey = endFrame + offset;
        int keyframeCount = track is null ? 0 : properties.Sum(property =>
            track.Keys(property).Count(key => key.Frame >= firstKey && key.Frame <= lastKey));
        var (minimum, maximum) = MotionCurveRange(preset, overshoot, pullbackRatio, stiffness, damping);

        var reply = new JsonObject
        {
            ["tool"] = MotionCurveToolName,
            ["projectPath"] = projectPath,
            ["layerId"] = ProjectValidator.Uuid(layerId),
            ["layerName"] = layer.Name,
            ["preset"] = MotionCurvePresetLibrary.Name(preset),
            ["window"] = new JsonObject
            {
                ["startFrame"] = startFrame, ["endFrame"] = endFrame, ["frames"] = endFrame - startFrame + 1,
            },
            ["parameters"] = MotionCurveParameters(preset, fromOffsetX, fromOffsetY, stiffness, damping,
                fromScale, toScale, overshoot, deltaX, deltaY, pullbackRatio, fromDeg, toDeg),
            ["curve"] = new JsonObject
            {
                ["minimum"] = MotionCurveRounded(minimum), ["maximum"] = MotionCurveRounded(maximum),
                ["overshoot"] = MotionCurveRounded(Math.Max(0, maximum - 1)),
                ["anticipation"] = MotionCurveRounded(Math.Min(0, minimum)),
            },
            ["properties"] = new JsonArray(properties
                .Select(property => (JsonNode?)JsonValue.Create(MotionCurvePropertyName(property))).ToArray()),
            ["endpoints"] = MotionCurveEndpoints(track, properties, firstKey, lastKey),
            ["keyframeCount"] = keyframeCount,
            ["timeline"] = new JsonObject
            {
                ["durationFrames"] = written.Manifest.Timeline?.DurationFrames ?? 0,
                ["framesPerSecond"] = written.Manifest.Timeline?.FramesPerSecond ?? 0,
            },
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. Every key is an ordinary editable track entry; one "
                    + "Undo in the editor removes the whole segment. Reopen the project if it is open with unsaved changes."
                : "Dry run: the curve was computed and validated, but nothing was written.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply.ToJsonString() }),
        };
    }

    /// <summary>The refusal message for a preset, naming every parameter it validates.</summary>
    private static string MotionCurveRefusal(MotionCurvePreset preset) => preset switch
    {
        MotionCurvePreset.SpringSlideIn => "startFrame and endFrame must be an ordered window of 2–"
            + MotionCurvePresetLibrary.MaxCurveFrames + " frames inside the frame ceiling, fromOffsetX/fromOffsetY must be "
            + "finite, inside ±" + MotionCurvePresetLibrary.MaxOffsetPx + " and not both zero, stiffness must be "
            + MotionCurvePresetLibrary.MinStiffness + "–" + MotionCurvePresetLibrary.MaxStiffness + " and damping "
            + MotionCurvePresetLibrary.MinDamping + "–" + MotionCurvePresetLibrary.MaxDamping + ", and the layer must "
            + "carry a position track and must not be locked.",
        MotionCurvePreset.ElasticPopScale => "startFrame and endFrame must be an ordered window of 2–"
            + MotionCurvePresetLibrary.MaxCurveFrames + " frames inside the frame ceiling, fromScale must be 0–"
            + MotionCurvePresetLibrary.MaxScale + " and different from toScale, toScale "
            + MotionCurvePresetLibrary.MinScale + "–" + MotionCurvePresetLibrary.MaxScale + ", overshoot 0–"
            + MotionCurvePresetLibrary.MaxOvershoot + ", and the layer must carry a scale track and must not be locked.",
        MotionCurvePreset.AnticipationWhip => "startFrame and endFrame must be an ordered window of 2–"
            + MotionCurvePresetLibrary.MaxCurveFrames + " frames inside the frame ceiling, deltaX/deltaY must be finite, "
            + "inside ±" + MotionCurvePresetLibrary.MaxOffsetPx + " and not both zero, pullbackRatio 0–"
            + MotionCurvePresetLibrary.MaxPullbackRatio + ", and the layer must carry a position track and must not be "
            + "locked.",
        _ => "startFrame and endFrame must be an ordered window of 2–" + MotionCurvePresetLibrary.MaxCurveFrames
            + " frames inside the frame ceiling, fromDeg and toDeg must be finite, inside ±"
            + MotionCurvePresetLibrary.MaxRotationDeg + " degrees and different, and the layer must carry a rotation "
            + "track and must not be locked.",
    };

    /// <summary>The properties a preset bakes.</summary>
    private static AnimationProperty[] MotionCurvePresetProperties(MotionCurvePreset preset) => preset switch
    {
        MotionCurvePreset.SpringSlideIn or MotionCurvePreset.AnticipationWhip =>
            [AnimationProperty.PositionX, AnimationProperty.PositionY],
        MotionCurvePreset.ElasticPopScale => [AnimationProperty.ScaleX, AnimationProperty.ScaleY],
        _ => [AnimationProperty.Rotation],
    };

    /// <summary>The parameters the reply echoes back, restricted to the ones the preset used.</summary>
    private static JsonObject MotionCurveParameters(MotionCurvePreset preset,
        double fromOffsetX, double fromOffsetY, double stiffness, double damping,
        double fromScale, double toScale, double overshoot,
        double deltaX, double deltaY, double pullbackRatio, double fromDeg, double toDeg) => preset switch
    {
        MotionCurvePreset.SpringSlideIn => new JsonObject
        {
            ["fromOffsetX"] = MotionCurveRounded(fromOffsetX), ["fromOffsetY"] = MotionCurveRounded(fromOffsetY),
            ["stiffness"] = MotionCurveRounded(stiffness), ["damping"] = MotionCurveRounded(damping),
        },
        MotionCurvePreset.ElasticPopScale => new JsonObject
        {
            ["fromScale"] = MotionCurveRounded(fromScale), ["toScale"] = MotionCurveRounded(toScale),
            ["overshoot"] = MotionCurveRounded(overshoot),
        },
        MotionCurvePreset.AnticipationWhip => new JsonObject
        {
            ["deltaX"] = MotionCurveRounded(deltaX), ["deltaY"] = MotionCurveRounded(deltaY),
            ["pullbackRatio"] = MotionCurveRounded(pullbackRatio),
        },
        _ => new JsonObject
        {
            ["fromDeg"] = MotionCurveRounded(fromDeg), ["toDeg"] = MotionCurveRounded(toDeg),
        },
    };

    /// <summary>
    /// The normalized range of a preset's curve, sampled densely enough to report its overshoot (and,
    /// for a whip, its anticipation) honestly. The curve measures how much of the travel is done:
    /// 0 is the start pose, 1 the target, below 0 a wind-up and above 1 an overshoot.
    /// </summary>
    private static (double Minimum, double Maximum) MotionCurveRange(MotionCurvePreset preset,
        double overshoot, double pullbackRatio, double stiffness, double damping)
    {
        Func<double, double> curve = preset switch
        {
            MotionCurvePreset.SpringSlideIn => time => MotionCurvePresetLibrary.EvaluateDampedSpring(time, stiffness, damping),
            MotionCurvePreset.ElasticPopScale => time => MotionCurvePresetLibrary.EvaluateElasticPop(time, overshoot),
            MotionCurvePreset.AnticipationWhip => time => MotionCurvePresetLibrary.EvaluateAnticipationWhip(time, pullbackRatio),
            _ => time => MotionCurvePresetLibrary.EvaluateSettleCurve(time),
        };
        double minimum = 0, maximum = 1;
        for (int index = 0; index <= 1_000; index++)
        {
            double value = curve(index / 1_000.0);
            minimum = Math.Min(minimum, value);
            maximum = Math.Max(maximum, value);
        }
        return (minimum, maximum);
    }

    /// <summary>The first and last baked value of every property the curve wrote, in the track's own units.</summary>
    private static JsonObject MotionCurveEndpoints(LayerAnimationTrack? track,
        IReadOnlyList<AnimationProperty> properties, int firstKey, int lastKey)
    {
        var endpoints = new JsonObject();
        if (track is null) return endpoints;
        foreach (var property in properties)
        {
            var keys = track.Keys(property);
            double? first = keys.FirstOrDefault(key => key.Frame == firstKey)?.Value;
            double? last = keys.FirstOrDefault(key => key.Frame == lastKey)?.Value;
            endpoints[MotionCurvePropertyName(property)] = new JsonObject
            {
                ["first"] = first is { } firstValue ? MotionCurveRounded(firstValue) : null,
                ["last"] = last is { } lastValue ? MotionCurveRounded(lastValue) : null,
            };
        }
        return endpoints;
    }

    /// <summary>The tool's name for an animated property.</summary>
    private static string MotionCurvePropertyName(AnimationProperty property)
    {
        foreach (var entry in MotionCurveProperties)
            if (entry.Property == property) return entry.Name;
        return property.ToString();
    }

    /// <summary>A value rounded for the reply, so a client sees a readable number rather than 17 digits.</summary>
    private static double MotionCurveRounded(double value) => Math.Round(value, 6);

    private static string? ReadMotionCurveString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static double ReadMotionCurveNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number) && double.IsFinite(number)) return number;
            // A JSON integer can arrive backed by int/long (a programmatic caller) rather than by a
            // JsonElement (a parsed client request); both are the same number to the tool.
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long whole)) return whole;
            if (value.TryGetValue(out System.Text.Json.JsonElement element)
                && element.ValueKind == System.Text.Json.JsonValueKind.Number
                && element.TryGetDouble(out number) && double.IsFinite(number)) return number;
        }
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static int ReadMotionCurveInteger(JsonObject arguments, string name)
    {
        if (arguments[name] is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 3.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && Math.Abs(number - Math.Round(number)) < 1e-9)
                return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static bool ReadMotionCurveFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
