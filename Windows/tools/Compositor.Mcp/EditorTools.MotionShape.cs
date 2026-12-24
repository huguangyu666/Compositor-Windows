using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_motion_shape</c> tool: the four AE Shape Layer grade procedural motion graphics of
/// <see cref="MotionShapeLibrary"/> behind one MCP surface, so an agent can drop a shockwave, a
/// lock-on reticle, a cinema progress bar or a star burst onto the open document without writing
/// pixels itself.
/// <para>
/// Like <c>editor_cinema_flow</c>, this is a local library call rather than a live-editor command:
/// it acts on the document the package tools already have open, and never needs the app running.
/// The tool body is pure argument handling and dispatch — it never touches the file system — which
/// is what lets the host keep the same load, validate, digest-guarded-save sequence the other local
/// tools use. Each call publishes exactly one undoable step: pixels, the layer, its clip and every
/// key arrive together, and the layer is clipped strictly inside <c>[startFrame, endFrame)</c>.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the motion-graphics surface is grouped
/// under, the same way <see cref="FilmLutTools"/> does. Registering it takes two edits in
/// <c>Program.cs</c>, and the apply-then-save sequence below is the whole contract — the library
/// validates its own arguments, so the host only has to load, apply, validate and save through the
/// digest guard the other package tools already use:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.MotionShapeTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsMotionShapeTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallMotionShapeAsync(document, arguments);
///     ProjectValidator.Validate(document.Snapshot.Manifest);
///     await SaveAsync(document.Snapshot);
///     return answer;
/// }
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The name this tool is advertised, dispatched and reported under.</summary>
    public const string MotionShapeToolName = "editor_motion_shape";

    private const string ShockwaveRing = "shockwave_ring";
    private const string TargetReticle = "target_reticle";
    private const string ProgressBar = "progress_bar";
    private const string StarBurst = "star_burst";

    private static readonly string[] MotionShapes = [ShockwaveRing, TargetReticle, ProgressBar, StarBurst];

    /// <summary>The default clip length of a shape, used when neither <c>endFrame</c> nor
    /// <c>durationFrames</c> is supplied.</summary>
    private static int DefaultDuration(string shape) => shape switch
    {
        ShockwaveRing => MotionShapeLibrary.DefaultShockwaveDurationFrames,
        TargetReticle => 30,
        ProgressBar => 60,
        _ => MotionShapeLibrary.DefaultStarBurstDurationFrames,
    };

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> MotionShapeTools()
    {
        yield return new JsonObject
        {
            ["name"] = MotionShapeToolName,
            ["description"] = "Apply one of four AE Shape Layer grade procedural motion graphics to the project opened with "
                + "open_project, in one atomic manifest write and one Undo. "
                + "shockwave_ring is a hot ring that bursts out of a point on an EaseOutExpo curve and dissolves; "
                + "target_reticle is a tactical lock-on crosshair (outer ring, inner ring, crosshair arms and heavy outer "
                + "ticks) that winds in while it tightens to its locked size; progress_bar is a bottom cinema capsule whose "
                + "leading tip advances linearly with the timeline while its left edge stays pinned; star_burst is a "
                + "multi-point star that pops open with an overshoot, settles and fades on its last frames. "
                + "The clip is [startFrame, endFrame), or startFrame + durationFrames when endFrame is omitted, and it is "
                + "written with the editor's own clip operation: no frame before or after the window changes, which is what "
                + "keeps the graphic from bleeding into a neighboring shot. Centers and radii are fractions of the canvas "
                + "for 0-1. A window shorter than " + MotionShapeLibrary.MinClipFrames + " frames or past "
                + ProjectTimeline.MaxFrames + " frames, a non-finite center, or a document already at its layer ceiling is "
                + "refused with nothing written; sizes and colors are clamped into their advertised ranges, and NaN or "
                + "infinite sizing values fall back to the documented defaults. The same arguments always produce the same "
                + "pixels. No running editor and no cloud request are needed. Call get_project_state afterwards: a layer, "
                + "its pixels and its keys were added.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["shape"] = MotionShapeChoice(),
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "First visible frame, inclusive. Defaults to 0.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = MotionShapeLibrary.MinClipFrames,
                        ["description"] = "Exclusive end frame, which must stay inside " + ProjectTimeline.MaxFrames
                            + ". Omit it to use startFrame + durationFrames.",
                    },
                    ["durationFrames"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = MotionShapeLibrary.MinClipFrames,
                        ["maximum"] = MotionShapeLibrary.MaxDurationFrames,
                        ["description"] = "Clip length used when endFrame is omitted. Defaults to "
                            + MotionShapeLibrary.DefaultShockwaveDurationFrames + " for shockwave_ring, 30 for "
                            + "target_reticle, 60 for progress_bar and "
                            + MotionShapeLibrary.DefaultStarBurstDurationFrames + " for star_burst.",
                    },
                    ["centerX"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["default"] = 0.5,
                        ["description"] = "Origin, lock point or burst center X as a fraction of the canvas width. "
                            + "Ignored by progress_bar.",
                    },
                    ["centerY"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["default"] = 0.5,
                        ["description"] = "Origin, lock point or burst center Y as a fraction of the canvas height. "
                            + "Ignored by progress_bar.",
                    },
                    ["maxRadiusFrac"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = MotionShapeLibrary.MinShockwaveRadiusFrac,
                        ["maximum"] = MotionShapeLibrary.MaxShockwaveRadiusFrac,
                        ["default"] = MotionShapeLibrary.DefaultShockwaveMaxRadiusFrac,
                        ["description"] = "shockwave_ring: outer radius at full size, as a fraction of the shorter canvas "
                            + "side. 0.65 fills most of a 16:9 frame with the wave.",
                    },
                    ["strokePx"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1,
                        ["maximum"] = MotionShapeLibrary.MaxShockwaveStrokePixels,
                        ["default"] = MotionShapeLibrary.DefaultShockwaveStrokePixels,
                        ["description"] = "shockwave_ring: stroke width in pixels at the ring's full size.",
                    },
                    ["radiusFrac"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = MotionShapeLibrary.MinReticleRadiusFrac,
                        ["maximum"] = MotionShapeLibrary.MaxReticleRadiusFrac,
                        ["default"] = MotionShapeLibrary.DefaultReticleRadiusFrac,
                        ["description"] = "target_reticle: locked outer radius, as a fraction of the shorter canvas side.",
                    },
                    ["yFrac"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0.02, ["maximum"] = 0.98,
                        ["default"] = MotionShapeLibrary.DefaultProgressBarYFrac,
                        ["description"] = "progress_bar: vertical center as a fraction of the canvas height.",
                    },
                    ["heightPx"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 2,
                        ["maximum"] = MotionShapeLibrary.MaxProgressBarHeightPixels,
                        ["default"] = MotionShapeLibrary.DefaultProgressBarHeightPixels,
                        ["description"] = "progress_bar: capsule height in pixels.",
                    },
                    ["points"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = MotionShapeLibrary.MinStarBurstPoints,
                        ["maximum"] = MotionShapeLibrary.MaxStarBurstPoints,
                        ["default"] = MotionShapeLibrary.DefaultStarBurstPoints,
                        ["description"] = "star_burst: number of star points. Eight reads as a sparkle, sixteen as a "
                            + "saw-toothed detonation.",
                    },
                    ["color"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 3, ["maxItems"] = 3,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "Optional sRGB accent color as [red, green, blue] in 0-1. Defaults per shape "
                            + "(electric blue, signal green, crimson and amber); every channel is clamped, and a non-finite "
                            + "channel falls back to that default.",
                    },
                },
                ["required"] = new JsonArray("shape"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsMotionShapeTool(string name) => name == MotionShapeToolName;

    /// <summary>
    /// Applies one motion graphic to <paramref name="document"/> and answers with the MCP result
    /// envelope. It edits the in-memory document only: the caller validates and saves the snapshot,
    /// which is what keeps this file free of file-system state. Throws
    /// <see cref="ArgumentException"/> — which the server reports as <c>-32602 Invalid params</c> —
    /// for an unknown shape or a window that cannot be animated, so a client learns what to fix.
    /// </summary>
    public static Task<JsonObject> CallMotionShapeAsync(EditorDocument document, JsonObject arguments) =>
        Task.FromResult(TextResult(ApplyMotionShape(document, arguments).ToJsonString()));

    /// <summary>
    /// The tool body: validates the arguments, dispatches to <see cref="MotionShapeLibrary"/> and
    /// describes what was written. It edits only the in-memory document; the caller owns validating
    /// and saving the snapshot the same way the other local tools do.
    /// </summary>
    /// <exception cref="ArgumentException">The shape is unknown or the request cannot be animated.</exception>
    public static JsonObject ApplyMotionShape(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string shape = ReadMotionShapeString(arguments, "shape") ?? throw new ArgumentException("Pass a shape: "
            + string.Join(", ", MotionShapes) + ".");
        if (!MotionShapes.Contains(shape, StringComparer.Ordinal))
            throw new ArgumentException($"'{shape}' is not a motion shape; use " + string.Join(", ", MotionShapes) + ".");

        int startFrame = ReadMotionShapeInteger(arguments, "startFrame", 0);
        int? requestedEnd = arguments["endFrame"] is null ? null : ReadMotionShapeInteger(arguments, "endFrame", 0);
        int requestedDuration = ReadMotionShapeInteger(arguments, "durationFrames", DefaultDuration(shape));
        if (requestedEnd is null && requestedDuration > MotionShapeLibrary.MaxDurationFrames)
        {
            throw new ArgumentException($"durationFrames must be at most {MotionShapeLibrary.MaxDurationFrames}; supply "
                + "endFrame for a longer window.");
        }
        long stop = requestedEnd ?? (long)startFrame + requestedDuration;
        if (startFrame < 0 || stop > ProjectTimeline.MaxFrames
            || stop < startFrame + (long)MotionShapeLibrary.MinClipFrames)
        {
            throw new ArgumentException($"The window [{startFrame}, {stop}) cannot be animated: it must start at 0 or "
                + $"later, hold at least {MotionShapeLibrary.MinClipFrames} frames, and end inside "
                + $"{ProjectTimeline.MaxFrames} frames. Supply startFrame plus durationFrames, or startFrame plus "
                + "endFrame.");
        }
        int endFrame = (int)stop;
        int span = endFrame - startFrame;

        double centerX = ReadMotionShapeNumber(arguments, "centerX", 0.5);
        double centerY = ReadMotionShapeNumber(arguments, "centerY", 0.5);
        AdjustmentColor? color = ReadMotionShapeColor(arguments);
        ProjectLayerRecord? layer = shape switch
        {
            ShockwaveRing => MotionShapeLibrary.ApplyShockwaveRing(document, centerX, centerY, startFrame, span,
                ReadMotionShapeNumber(arguments, "maxRadiusFrac", MotionShapeLibrary.DefaultShockwaveMaxRadiusFrac),
                ReadMotionShapeInteger(arguments, "strokePx", MotionShapeLibrary.DefaultShockwaveStrokePixels),
                color),
            TargetReticle => MotionShapeLibrary.ApplyTargetReticle(document, centerX, centerY, startFrame, endFrame,
                ReadMotionShapeNumber(arguments, "radiusFrac", MotionShapeLibrary.DefaultReticleRadiusFrac), color),
            ProgressBar => MotionShapeLibrary.ApplyAnimatedProgressBar(document, startFrame, endFrame,
                ReadMotionShapeNumber(arguments, "yFrac", MotionShapeLibrary.DefaultProgressBarYFrac),
                ReadMotionShapeInteger(arguments, "heightPx", MotionShapeLibrary.DefaultProgressBarHeightPixels),
                color),
            _ => MotionShapeLibrary.ApplyStarBurstPop(document, centerX, centerY, startFrame, span,
                ReadMotionShapeInteger(arguments, "points", MotionShapeLibrary.DefaultStarBurstPoints), color),
        };
        if (layer is null)
            throw new ArgumentException($"The {shape} was refused and nothing was written: a center must be finite, and "
                + "the canvas has to hold the generated surface inside the document pixel and layer budgets.");

        var properties = AnimatedProperties(shape);
        var track = document.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layer.Id);
        return new JsonObject
        {
            ["tool"] = MotionShapeToolName,
            ["shape"] = shape,
            ["layerId"] = ProjectValidator.Uuid(layer.Id),
            ["layerName"] = layer.Name,
            ["window"] = new JsonObject
            {
                ["startFrame"] = startFrame,
                ["endFrame"] = endFrame,
                ["frames"] = span,
            },
            ["properties"] = new JsonArray(properties
                .Select(property => (JsonNode?)JsonValue.Create(MotionShapePropertyName(property))).ToArray()),
            ["keyframeCount"] = track is null ? 0 : properties.Sum(property => track.Keys(property).Count),
            ["note"] = "Clipped strictly inside the window and published as one Undo. Save the project to keep it.",
        };
    }

    /// <summary>The properties each shape animates, in the reply's spelling.</summary>
    private static AnimationProperty[] AnimatedProperties(string shape) => shape switch
    {
        ShockwaveRing => [AnimationProperty.ScaleX, AnimationProperty.ScaleY, AnimationProperty.Opacity],
        TargetReticle => [AnimationProperty.Rotation, AnimationProperty.ScaleX, AnimationProperty.ScaleY,
            AnimationProperty.Opacity],
        ProgressBar => [AnimationProperty.PositionX, AnimationProperty.ScaleX],
        _ => [AnimationProperty.ScaleX, AnimationProperty.ScaleY, AnimationProperty.Rotation, AnimationProperty.Opacity],
    };

    /// <summary>The tool's name for an animated property, matching editor_timeline's values object.</summary>
    private static string MotionShapePropertyName(AnimationProperty property) => property switch
    {
        AnimationProperty.PositionX => "positionX",
        AnimationProperty.PositionY => "positionY",
        AnimationProperty.ScaleX => "scaleX",
        AnimationProperty.ScaleY => "scaleY",
        AnimationProperty.Rotation => "rotation",
        AnimationProperty.Opacity => "opacity",
        _ => property.ToString(),
    };

    private static JsonObject MotionShapeChoice() => new()
    {
        ["type"] = "string",
        ["enum"] = new JsonArray(MotionShapes.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
        ["description"] = "Which graphic to author. shockwave_ring: an expanding, dissolving ring. target_reticle: a "
            + "lock-on crosshair that winds in. progress_bar: a bottom capsule that advances with the timeline. "
            + "star_burst: a multi-point star that pops open.",
    };

    private static JsonObject TextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    private static string? ReadMotionShapeString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static double ReadMotionShapeNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static int ReadMotionShapeInteger(JsonObject arguments, string name, int fallback)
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

    private static AdjustmentColor? ReadMotionShapeColor(JsonObject arguments)
    {
        if (arguments["color"] is not { } node) return null;
        if (node is not JsonArray channels || channels.Count != 3)
            throw new ArgumentException("'color' must be an array of three 0-1 numbers: [red, green, blue].");
        var rgb = new double[3];
        for (int index = 0; index < rgb.Length; index++)
        {
            if (channels[index] is not JsonValue value || !value.TryGetValue(out double channel) || !double.IsFinite(channel))
                throw new ArgumentException("'color' must be an array of three finite 0-1 numbers.");
            rgb[index] = channel;
        }
        return new AdjustmentColor(rgb[0], rgb[1], rgb[2]);
    }
}
