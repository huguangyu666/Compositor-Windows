using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_apply_bezier_curve</c> tool: an After Effects style cubic-bezier velocity curve
/// stamped onto one property of one layer in a saved .comp timeline. Like
/// <c>editor_apply_film_lut</c> and <c>editor_perspective_showcase</c> it runs inside this server and
/// needs no running editor — it reads the package on disk through <see cref="ProjectStore"/>, writes
/// the segment through <see cref="CubicBezierEasingLibrary"/> on a forked document, validates the
/// manifest with <see cref="ProjectValidator.Validate"/> and saves with the package digest it
/// captured before reading, so a package another writer moved on disk is refused instead of
/// overwritten.
/// <para>
/// A call names either one of the twelve classic presets (<c>snappyWhip</c>, <c>heavyLand</c>,
/// <c>overshootBack</c>, <c>anticipation</c>, <c>slowMoEase</c>, <c>exponentialInOut</c>, …) or the
/// four raw control points of its own curve. The editor receives one linear key per frame of the
/// segment, so the curve is exact under its existing evaluator and stays an ordinary editable track;
/// y handles outside 0–1 are the deliberate overshoot and anticipation, while x handles are the
/// monotone clock and must stay inside 0–1.
/// </para>
/// <para>
/// Register it in <c>Program.cs</c> the way that file registers its siblings. The namespace-qualified
/// spelling avoids the simple name <c>EditorTools</c>, which that file also uses for its live-tool
/// enumerator:
/// <code>
/// // in ToolsList:
/// foreach (var tool in Compositor.Mcp.EditorTools.BezierEasingTools()) ((JsonArray)result["tools"]!).Add(tool);
/// // in CallToolAsync, before the editor_ fallback:
/// if (name == Compositor.Mcp.EditorTools.ApplyBezierCurveToolName)
///     return await Compositor.Mcp.EditorTools.CallApplyBezierCurveAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string ApplyBezierCurveToolName = "editor_apply_bezier_curve";

    /// <summary>The properties the tool animates, in the words its schema advertises.</summary>
    private static readonly (AnimationProperty Property, string Name)[] BezierEasingProperties =
    [
        (AnimationProperty.PositionX, "positionX"), (AnimationProperty.PositionY, "positionY"),
        (AnimationProperty.ScaleX, "scaleX"), (AnimationProperty.ScaleY, "scaleY"),
        (AnimationProperty.Rotation, "rotation"), (AnimationProperty.RotateX, "rotateX"),
        (AnimationProperty.RotateY, "rotateY"), (AnimationProperty.Perspective, "perspective"),
        (AnimationProperty.Opacity, "opacity"), (AnimationProperty.EffectAmount, "effectAmount"),
    ];

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallApplyBezierCurveAsync"/> so a server that
    /// keeps its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> BezierEasingTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        var properties = new JsonArray(BezierEasingProperties
            .Select(entry => (JsonNode?)JsonValue.Create(entry.Name)).ToArray());
        var presets = new JsonArray(Enum.GetValues<BezierPreset>()
            .Select(preset => (JsonNode?)JsonValue.Create(CubicBezierEasingLibrary.Name(preset))).ToArray());

        yield return new JsonObject
        {
            ["name"] = ApplyBezierCurveToolName,
            ["description"] = "Stamp an After Effects style cubic-bezier velocity curve onto one property of one layer in a "
                + "saved .comp timeline and save it as one atomic manifest write; no running editor is needed. "
                + "Name one of twelve classic presets — linear, easeIn, easeOut, easeInOut, exponentialInOut, slowMoEase, "
                + "snappyWhip, heavyLand, overshootBack, anticipation, rubberBand, punchIn — or pass the four raw control "
                + "points x1/y1/x2/y2. The curve is sampled on every frame of startFrame..endFrame (inclusive) from "
                + "startValue to endValue, so the pose follows the exact easing rather than a two-key approximation, and "
                + "both endpoints carry the caller's values exactly. y handles may leave 0–1 on purpose: overshootBack "
                + "passes the end value before settling, anticipation winds up below the start value. x handles must stay "
                + "inside 0–1 because they are the clock. Values are clamped to what the property can hold (opacity 0–1, "
                + "scale above zero), keys outside the window are untouched, and the whole segment is one Undo in the "
                + "editor. A window past the timeline end grows the timeline; a project with no timeline gets the default "
                + "120-frame, 24 fps one. save=false computes and validates the segment but writes nothing.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string",
                        "Absolute .comp project folder (the folder holding manifest.json) to read and write."),
                    ["layerId"] = Field("string",
                        "Layer UUID whose timeline track receives the segment. Groups and adjustment layers refuse "
                        + "properties they do not carry."),
                    ["property"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = properties,
                        ["description"] = "The animated property to stamp. positionX/positionY are absolute timeline "
                            + "pixels, scaleX/scaleY are multipliers, rotation/rotateX/rotateY are degrees, perspective "
                            + "is a focal distance in pixels, opacity is 0–1 and effectAmount is a creative-effect amount.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0,
                        ["description"] = "First timeline frame of the segment, inclusive.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1,
                        ["description"] = "Last timeline frame of the segment, inclusive and strictly after startFrame. "
                            + "The segment is at most " + CubicBezierEasingLibrary.MaxCurveFrames + " frames long.",
                    },
                    ["startValue"] = Field("number",
                        "Value on startFrame, in the property's own units. Exact on the first frame of the segment."),
                    ["endValue"] = Field("number",
                        "Value on endFrame, in the property's own units. Exact on the last frame of the segment."),
                    ["preset"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = presets,
                        ["description"] = "One of the twelve classic curves. Supply either preset or all four raw "
                            + "control points, not both.",
                    },
                    ["x1"] = Field("number", "Raw curve: first handle x, inside 0–1 (the clock)."),
                    ["y1"] = Field("number", "Raw curve: first handle y; outside 0–1 is an overshoot or an anticipation dip."),
                    ["x2"] = Field("number", "Raw curve: second handle x, inside 0–1."),
                    ["y2"] = Field("number", "Raw curve: second handle y; outside 0–1 is an overshoot."),
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False computes and validates the segment but writes nothing, so a client can "
                            + "inspect the reply before committing.",
                    },
                },
                ["required"] = new JsonArray("projectPath", "layerId", "property", "startFrame", "endFrame",
                    "startValue", "endValue"),
                ["oneOf"] = new JsonArray(
                    new JsonObject { ["required"] = new JsonArray("preset"), ["not"] = new JsonObject { ["anyOf"] = RawBezierHandles() } },
                    new JsonObject { ["required"] = new JsonArray("x1", "y1", "x2", "y2"),
                        ["not"] = new JsonObject { ["required"] = new JsonArray("preset") } }),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>The four raw-handle names, as a JSON shape the schema's <c>not</c> clause can use.</summary>
    private static JsonArray RawBezierHandles() => new(
        new JsonObject { ["required"] = new JsonArray("x1") }, new JsonObject { ["required"] = new JsonArray("y1") },
        new JsonObject { ["required"] = new JsonArray("x2") }, new JsonObject { ["required"] = new JsonArray("y2") });

    /// <summary>
    /// Runs the tool. The package is read and digested, the segment is written through
    /// <see cref="CubicBezierEasingLibrary"/> on a forked <see cref="EditorDocument"/>, the resulting
    /// manifest is validated and (unless <c>save</c> is false) written through the same atomic
    /// manifest-last save every package tool uses. Every refusal happens before the package is
    /// touched.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing or malformed, the folder is not a
    /// project, the layer or property cannot carry the curve, or the segment was refused.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the resulting manifest is invalid.</exception>
    /// <exception cref="ProjectConflictException">The package changed on disk since it was read.</exception>
    /// <exception cref="IOException">The package cannot be written.</exception>
    public static async Task<JsonObject> CallApplyBezierCurveAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadBezierEasingString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to read and write.");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
        string layerText = ReadBezierEasingString(arguments, "layerId")
            ?? throw new ArgumentException("Pass layerId from get_project_state.");
        if (!Guid.TryParse(layerText, out var layerId) || layerId == Guid.Empty)
            throw new ArgumentException($"'{layerText}' is not a layer id.");
        string propertyText = ReadBezierEasingString(arguments, "property")
            ?? throw new ArgumentException("Pass property: " + string.Join(", ", BezierEasingProperties.Select(entry => entry.Name)) + ".");
        if (!TryParseBezierEasingProperty(propertyText, out var property))
            throw new ArgumentException($"'{propertyText}' is not an animatable property; use "
                + string.Join(", ", BezierEasingProperties.Select(entry => entry.Name)) + ".");

        int startFrame = ReadBezierEasingInteger(arguments, "startFrame");
        int endFrame = ReadBezierEasingInteger(arguments, "endFrame");
        double startValue = ReadBezierEasingNumber(arguments, "startValue");
        double endValue = ReadBezierEasingNumber(arguments, "endValue");

        string? presetName = ReadBezierEasingString(arguments, "preset");
        bool hasRawHandles = arguments["x1"] is not null || arguments["y1"] is not null
            || arguments["x2"] is not null || arguments["y2"] is not null;
        double x1, y1, x2, y2;
        BezierPreset? preset = null;
        if (presetName is not null)
        {
            if (hasRawHandles)
                throw new ArgumentException("Supply either preset or x1/y1/x2/y2, not both.");
            if (!CubicBezierEasingLibrary.TryParseName(presetName, out var parsed))
                throw new ArgumentException($"'{presetName}' is not a curve preset; use "
                    + string.Join(", ", Enum.GetValues<BezierPreset>().Select(CubicBezierEasingLibrary.Name)) + ".");
            preset = parsed;
            var curve = CubicBezierEasingLibrary.GetPresetControlPoints(parsed);
            (x1, y1, x2, y2) = (curve.X1, curve.Y1, curve.X2, curve.Y2);
        }
        else
        {
            if (!hasRawHandles || arguments["x1"] is null || arguments["y1"] is null
                || arguments["x2"] is null || arguments["y2"] is null)
                throw new ArgumentException("Pass preset, or all four raw control points x1/y1/x2/y2.");
            (x1, y1, x2, y2) = (ReadBezierEasingNumber(arguments, "x1"), ReadBezierEasingNumber(arguments, "y1"),
                ReadBezierEasingNumber(arguments, "x2"), ReadBezierEasingNumber(arguments, "y2"));
            if (!CubicBezierEasingLibrary.IsValidCurve(x1, y1, x2, y2))
                throw new ArgumentException($"x1 and x2 must be finite and inside 0–1 (they are the curve's clock); "
                    + $"x1={x1}, x2={x2} is not a usable handle pair. y1 and y2 may leave 0–1: that is the overshoot.");
        }
        bool save = ReadBezierEasingFlag(arguments, "save", true);

        // Capture the package before reading it: a writer racing this call makes the save refuse
        // rather than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var layer = snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId)
            ?? throw new ArgumentException($"No layer has id {layerText}; call get_project_state.");

        var document = new EditorDocument(snapshot);
        if (!CubicBezierEasingLibrary.ApplyBezierBetweenKeys(document, layerId, property, startFrame, endFrame,
            startValue, endValue, x1, y1, x2, y2))
            throw new ArgumentException($"The curve on \"{layer.Name}\" was refused and nothing was written: "
                + $"startFrame and endFrame must be an ordered window of 2–{CubicBezierEasingLibrary.MaxCurveFrames + 1} "
                + "frames inside the frame ceiling, startValue and endValue must be valid for "
                + $"{BezierEasingPropertyName(property)}, the layer must carry that property and must not be locked, and "
                + "x1/x2 must stay inside 0–1.");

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

        var writtenTrack = written.Manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        int offset = writtenTrack?.ContentOffsetFrames is { } contentOffset ? contentOffset - writtenTrack.InFrame : 0;
        int keyframeCount = writtenTrack is null ? 0 : writtenTrack.Keys(property)
            .Count(key => key.Frame >= startFrame + offset && key.Frame <= endFrame + offset);
        var (minimum, maximum) = EasedRange(x1, y1, x2, y2);

        var reply = new JsonObject
        {
            ["tool"] = ApplyBezierCurveToolName,
            ["projectPath"] = projectPath,
            ["layerId"] = ProjectValidator.Uuid(layerId),
            ["layerName"] = layer.Name,
            ["property"] = BezierEasingPropertyName(property),
            ["preset"] = preset is { } named ? CubicBezierEasingLibrary.Name(named) : null,
            ["controlPoints"] = new JsonObject
            {
                ["x1"] = Math.Round(x1, 6), ["y1"] = Math.Round(y1, 6),
                ["x2"] = Math.Round(x2, 6), ["y2"] = Math.Round(y2, 6),
            },
            ["easedRange"] = new JsonObject
            {
                ["minimum"] = Math.Round(minimum, 6), ["maximum"] = Math.Round(maximum, 6),
                ["overshoots"] = minimum < 0 || maximum > 1,
            },
            ["window"] = new JsonObject
            {
                ["startFrame"] = startFrame, ["endFrame"] = endFrame, ["frames"] = endFrame - startFrame + 1,
                ["startValue"] = startValue, ["endValue"] = endValue,
            },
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

    /// <summary>The eased y range of a curve, sampled densely enough to report overshoot honestly.</summary>
    private static (double Minimum, double Maximum) EasedRange(double x1, double y1, double x2, double y2)
    {
        double minimum = 1, maximum = 0;
        for (int i = 0; i <= 1_000; i++)
        {
            double value = CubicBezierEasingLibrary.EvaluateCubicBezier(i / 1_000.0, x1, y1, x2, y2);
            minimum = Math.Min(minimum, value);
            maximum = Math.Max(maximum, value);
        }
        return (minimum, maximum);
    }

    /// <summary>The tool's name for an animated property.</summary>
    private static string BezierEasingPropertyName(AnimationProperty property) => property switch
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

    /// <summary>Reads a property name, accepting the camelCase tool spelling and the member name.</summary>
    private static bool TryParseBezierEasingProperty(string text, out AnimationProperty property)
    {
        foreach (var entry in BezierEasingProperties)
        {
            if (string.Equals(entry.Name, text, StringComparison.OrdinalIgnoreCase)
                || string.Equals(entry.Property.ToString(), text, StringComparison.OrdinalIgnoreCase))
            {
                property = entry.Property;
                return true;
            }
        }
        property = default;
        return false;
    }

    private static string? ReadBezierEasingString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static double ReadBezierEasingNumber(JsonObject arguments, string name)
    {
        if (arguments[name] is JsonValue value)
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

    private static int ReadBezierEasingInteger(JsonObject arguments, string name)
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

    private static bool ReadBezierEasingFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
