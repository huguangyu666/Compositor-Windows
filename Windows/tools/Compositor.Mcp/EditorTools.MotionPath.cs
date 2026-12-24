using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_motion_path</c> tool: bakes an After Effects grade motion path onto one layer of a
/// saved project, one call per curve. Like <c>editor_choreograph_layers</c> and
/// <c>editor_camera_shake</c> it runs inside this server and needs no running editor — it reads the
/// <c>.comp</c> folder, lets <see cref="MotionPathArcLibrary"/> write the ordinary transform tracks
/// through one validated document edit, validates the manifest with <see cref="ProjectValidator.Validate"/>
/// and saves it through <see cref="ProjectStore.SaveAsync"/> with the package digest it captured before
/// reading, so a package another writer moved on disk is refused instead of overwritten.
/// <para>
/// Three actions share the one tool: <c>quadratic_arc</c> flies one Bézier arc from a start anchor
/// through a control point to an end anchor, <c>elliptical_orbit</c> sweeps an ellipse clockwise in
/// document space and closes exactly after a whole number of loops, and <c>figure_eight</c> repeats the
/// closing infinity path whose center is the crossing point. The arc and the orbit take
/// <c>orientAlongPath</c>: the tangent of the baked curve is written to <c>Rotation</c> as degrees,
/// clockwise in document space, with the layer's local +x axis pointing along the direction of travel,
/// so an aircraft or a meteor finally points where it flies. Headings are unwrapped across frames, so
/// one loop reads as one continuous clockwise turn rather than a last quarter flown backwards.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the finishing surface is grouped under, the
/// same way <c>EditorTools.Choreography.cs</c> and <c>EditorTools.LensOptics.cs</c> are. Registering it
/// takes exactly two lines in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.MotionPathTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe and
/// // would otherwise report an unknown live tool:
/// if (EditorTools.IsMotionPathTool(name)) return await EditorTools.CallMotionPathAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string MotionPathToolName = "editor_motion_path";

    /// <summary>The three curves the tool exposes, in the order the schema advertises them.</summary>
    public static IReadOnlyList<string> MotionPathActions { get; } = ["quadratic_arc", "elliptical_orbit", "figure_eight"];

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallMotionPathAsync"/> so a server that keeps its
    /// catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> MotionPathTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        static JsonObject Coordinate(string description) => new()
        {
            ["type"] = "number", ["minimum"] = -MotionPathArcLibrary.MaxCoordinatePx,
            ["maximum"] = MotionPathArcLibrary.MaxCoordinatePx, ["description"] = description,
        };
        static JsonObject Radius(string description) => new()
        {
            ["type"] = "number", ["minimum"] = MotionPathArcLibrary.MinRadiusPx,
            ["maximum"] = MotionPathArcLibrary.MaxRadiusPx, ["description"] = description,
        };
        static JsonObject Extent(string description) => new()
        {
            ["type"] = "number", ["minimum"] = MotionPathArcLibrary.MinExtentPx,
            ["maximum"] = MotionPathArcLibrary.MaxExtentPx, ["description"] = description,
        };

        yield return new JsonObject
        {
            ["name"] = MotionPathToolName,
            ["description"] = "Bake an After Effects grade motion path onto one layer of a saved .comp project, without a "
                + "running editor. action=quadratic_arc flies the layer through one smooth quadratic Bezier arc from "
                + "(startX, startY) through (controlX, controlY) to (endX, endY): the first key on startFrame is exactly "
                + "the start anchor, the last key on endFrame is exactly the end anchor, and the curve bows away from the "
                + "straight chord. action=elliptical_orbit sweeps an ellipse centered on (centerX, centerY) with radiusX and "
                + "radiusY, starting on the right of the center and turning clockwise in document space; loops=1 closes "
                + "exactly on its starting point and a fractional loops stops partway around. "
                + "action=figure_eight repeats the closing infinity path through (centerX, centerY), whose center is the "
                + "crossing point: widthPx and heightPx are the full extents, and one loop starts at the crossing, sweeps "
                + "the right lobe, crosses again, sweeps the left lobe and returns to the crossing. "
                + "orientAlongPath (quadratic_arc defaults true, elliptical_orbit defaults false) writes Rotation on every "
                + "frame from the curve's tangent, in degrees clockwise in document space with the layer's local +x axis "
                + "along the direction of travel; headings are unwrapped so a loop is one continuous turn. Every frame of "
                + "startFrame..endFrame (inclusive) becomes one linear key on PositionX and PositionY (and Rotation when "
                + "oriented), so the flight stays editable frame by frame. A layer with no track gets one spanning the "
                + "timeline and its clip is extended around the flight; keys on the written properties from startFrame on "
                + "are replaced so the landing pose holds. Each call is one atomic document edit and one Undo reverts all "
                + "of it. Refused with nothing written when the layer is a folder or an adjustment layer, is "
                + "position-locked, carries a media, mesh or pinned clip, or the window or a coordinate, radius, extent "
                + "or loop count is outside what the schema advertises. The manifest is validated, only the clip and keys "
                + "change, the save is atomic behind the package digest guard, and save=false is a dry run. No upload, no "
                + "network and no editor process is required. Call get_project_state afterwards: key times and key counts "
                + "change.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["action"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(MotionPathActions.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "quadratic_arc: one Bezier arc. elliptical_orbit: a closed ellipse. "
                            + "figure_eight: an infinity path.",
                    },
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to edit and save."),
                    ["layerId"] = Field("string", "Layer UUID from get_project_state to fly. Folders, adjustment layers, "
                        + "position-locked layers and layers with a media, mesh or pinned clip are refused."),
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "First frame of the flight, inclusive. The timeline grows instead of being clipped.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1, ["maximum"] = ProjectTimeline.MaxFrames - 1,
                        ["description"] = "Last frame of the flight, inclusive. The window must hold 2 through "
                            + MotionPathArcLibrary.MaxFlightFrames + " frames. Defaults to startFrame + "
                            + (MotionPathArcLibrary.DefaultFlightFrames - 1) + ".",
                    },
                    ["startX"] = Coordinate("quadratic_arc: center x of the first anchor. Defaults to the layer's current center x."),
                    ["startY"] = Coordinate("quadratic_arc: center y of the first anchor. Defaults to the layer's current center y."),
                    ["controlX"] = Coordinate("quadratic_arc: control-point x. Required."),
                    ["controlY"] = Coordinate("quadratic_arc: control-point y. Required."),
                    ["endX"] = Coordinate("quadratic_arc: center x of the last anchor. Required."),
                    ["endY"] = Coordinate("quadratic_arc: center y of the last anchor. Required."),
                    ["centerX"] = Coordinate("elliptical_orbit/figure_eight: center x. Defaults to the layer's current center x."),
                    ["centerY"] = Coordinate("elliptical_orbit/figure_eight: center y. Defaults to the layer's current center y."),
                    ["radiusX"] = Radius("elliptical_orbit: horizontal radius in document pixels. Required."),
                    ["radiusY"] = Radius("elliptical_orbit: vertical radius in document pixels. Required."),
                    ["widthPx"] = Extent("figure_eight: full horizontal extent in document pixels. Required."),
                    ["heightPx"] = Extent("figure_eight: full vertical extent in document pixels. Required."),
                    ["loops"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = MotionPathArcLibrary.MinLoops,
                        ["maximum"] = MotionPathArcLibrary.MaxLoops, ["default"] = 1.0,
                        ["description"] = "elliptical_orbit/figure_eight: turns to repeat. One closes exactly on the "
                            + "starting point; a fraction stops partway around.",
                    },
                    ["orientAlongPath"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["description"] = "quadratic_arc (default true) and elliptical_orbit (default false): write Rotation "
                            + "on every frame from the tangent, so the layer points along its direction of travel. "
                            + "figure_eight ignores it.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False computes and validates the path but writes nothing, so a client can inspect "
                            + "the reply first.",
                    },
                },
                ["required"] = new JsonArray("action", "projectPath", "layerId"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>Whether the name belongs to this tool, so a server can dispatch it before its live-editor fallback.</summary>
    public static bool IsMotionPathTool(string name) => string.Equals(name, MotionPathToolName, StringComparison.Ordinal);

    /// <summary>
    /// Reads the package, bakes one motion path in a single document edit, validates the result and saves
    /// it with the digest guard. Nothing is written when the path is refused, so a failed call leaves the
    /// project exactly as it was.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing, malformed, or names a layer or curve the call cannot bake.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the baked manifest is invalid.</exception>
    /// <exception cref="IOException">The package cannot be read or written.</exception>
    public static async Task<JsonObject> CallMotionPathAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string actionText = ReadMotionPathString(arguments, "action")
            ?? throw new ArgumentException("Pass action: " + string.Join(", ", MotionPathActions) + ".");
        if (!TryParseMotionPathAction(actionText, out string action))
            throw new ArgumentException($"'{actionText}' is not a motion-path action; use " + string.Join(", ", MotionPathActions) + ".");
        string projectPath = ReadMotionPathString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to edit.");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
        string layerText = ReadMotionPathString(arguments, "layerId")
            ?? throw new ArgumentException("Pass layerId from get_project_state.");
        if (!Guid.TryParse(layerText, out var layerId))
            throw new ArgumentException($"'{layerText}' is not a layer id.");
        bool save = ReadMotionPathFlag(arguments, "save", true);

        // Capture the package before reading it: a writer racing this call makes the save refuse rather
        // than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var layer = snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId)
            ?? throw new ArgumentException($"No layer has id {layerText}; call get_project_state.");
        if (layer.IsGroupOrFalse || layer.Adjustment is not null)
            throw new ArgumentException($"\"{layer.Name}\" is a folder or an adjustment layer, so it has no placement "
                + "to fly. Choose a drawable layer or a text layer.");

        int startFrame = ReadMotionPathInteger(arguments, "startFrame", 0);
        int endFrame = ReadMotionPathInteger(arguments, "endFrame",
            startFrame + MotionPathArcLibrary.DefaultFlightFrames - 1);
        double centerX = ReadMotionPathNumber(arguments, "centerX", layer.Transform.Center.X);
        double centerY = ReadMotionPathNumber(arguments, "centerY", layer.Transform.Center.Y);
        double loops = ReadMotionPathNumber(arguments, "loops", 1.0);
        bool orient = ReadMotionPathFlag(arguments, "orientAlongPath", action == "quadratic_arc");
        var document = new EditorDocument(snapshot);

        bool applied = action switch
        {
            "quadratic_arc" => MotionPathArcLibrary.ApplyQuadraticArc(document, layerId,
                ReadMotionPathNumber(arguments, "startX", layer.Transform.Center.X),
                ReadMotionPathNumber(arguments, "startY", layer.Transform.Center.Y),
                RequiredMotionPathNumber(arguments, "controlX", action),
                RequiredMotionPathNumber(arguments, "controlY", action),
                RequiredMotionPathNumber(arguments, "endX", action),
                RequiredMotionPathNumber(arguments, "endY", action),
                startFrame, endFrame, orient),
            "elliptical_orbit" => MotionPathArcLibrary.ApplyEllipticalOrbit(document, layerId,
                centerX, centerY,
                RequiredMotionPathNumber(arguments, "radiusX", action),
                RequiredMotionPathNumber(arguments, "radiusY", action),
                startFrame, endFrame, loops, orient),
            _ => MotionPathArcLibrary.ApplyFigureEightPath(document, layerId,
                centerX, centerY,
                RequiredMotionPathNumber(arguments, "widthPx", action),
                RequiredMotionPathNumber(arguments, "heightPx", action),
                startFrame, endFrame, loops),
        };
        if (!applied) throw new ArgumentException(MotionPathRefusal(action));

        var baked = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(baked.Manifest);

        if (save)
        {
            // A motion path moves clips and keys, never pixels, so every asset the package already held
            // is still on disk with these bytes and none of them is re-encoded.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var existing in snapshot.Manifest.Layers)
            {
                if (existing.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (existing.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(baked, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        var result = new JsonObject
        {
            ["tool"] = MotionPathToolName,
            ["action"] = action,
            ["projectPath"] = projectPath,
            ["layerId"] = ProjectValidator.Uuid(layerId),
            ["layerName"] = layer.Name,
            ["window"] = new JsonObject
            {
                ["firstFrame"] = startFrame,
                ["lastFrame"] = endFrame,
                ["frames"] = endFrame - startFrame + 1,
            },
            ["curve"] = DescribeMotionPathCurve(action, arguments, layer, startFrame, endFrame, loops, orient),
            ["timeline"] = DescribeMotionPathTimeline(baked.Manifest.Timeline),
            ["track"] = DescribeMotionPathTrack(baked.Manifest.Timeline, layerId),
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. The path is one document edit, so a single Undo in the editor reverts all of it."
                : "Dry run: the motion path was baked into a detached draft and validated, but nothing was saved.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.ToJsonString() }),
        };
    }

    /// <summary>
    /// The curve a call produced, in the words of its own arguments, so a client can confirm what was
    /// baked without re-reading keys: the anchors and control point, or the center, radii and loops.
    /// </summary>
    private static JsonObject DescribeMotionPathCurve(
        string action,
        JsonObject arguments,
        ProjectLayerRecord layer,
        int startFrame,
        int endFrame,
        double loops,
        bool orient)
    {
        static JsonArray Pair(double x, double y) => new(JsonValue.Create(x), JsonValue.Create(y));
        var curve = new JsonObject { ["action"] = action };
        switch (action)
        {
            case "quadratic_arc":
                curve["start"] = Pair(ReadMotionPathNumber(arguments, "startX", layer.Transform.Center.X),
                    ReadMotionPathNumber(arguments, "startY", layer.Transform.Center.Y));
                curve["control"] = Pair(RequiredMotionPathNumber(arguments, "controlX", action),
                    RequiredMotionPathNumber(arguments, "controlY", action));
                curve["end"] = Pair(RequiredMotionPathNumber(arguments, "endX", action),
                    RequiredMotionPathNumber(arguments, "endY", action));
                curve["orientAlongPath"] = orient;
                break;
            case "elliptical_orbit":
                curve["center"] = Pair(ReadMotionPathNumber(arguments, "centerX", layer.Transform.Center.X),
                    ReadMotionPathNumber(arguments, "centerY", layer.Transform.Center.Y));
                curve["radiusX"] = RequiredMotionPathNumber(arguments, "radiusX", action);
                curve["radiusY"] = RequiredMotionPathNumber(arguments, "radiusY", action);
                curve["loops"] = loops;
                curve["orientAlongPath"] = orient;
                break;
            default:
                curve["center"] = Pair(ReadMotionPathNumber(arguments, "centerX", layer.Transform.Center.X),
                    ReadMotionPathNumber(arguments, "centerY", layer.Transform.Center.Y));
                curve["widthPx"] = RequiredMotionPathNumber(arguments, "widthPx", action);
                curve["heightPx"] = RequiredMotionPathNumber(arguments, "heightPx", action);
                curve["loops"] = loops;
                break;
        }
        curve["firstFrame"] = startFrame;
        curve["lastFrame"] = endFrame;
        return curve;
    }

    /// <summary>Says which argument combination the library refused, so the client can correct it.</summary>
    private static string MotionPathRefusal(string action) => action switch
    {
        "quadratic_arc" => "The quadratic arc was refused and nothing was written: controlX/controlY, endX and endY are "
            + "required, every coordinate must stay within " + MotionPathArcLibrary.MaxCoordinatePx + " document pixels, "
            + "startFrame must be at least 0, endFrame must be later than startFrame, and the window must hold "
            + $"{MotionPathArcLibrary.MinFlightFrames}-{MotionPathArcLibrary.MaxFlightFrames} frames. Folders, adjustment "
            + "layers, locked positions and layers with a media, mesh or pinned clip are refused.",
        "elliptical_orbit" => "The elliptical orbit was refused and nothing was written: radiusX and radiusY are required, "
            + $"each {MotionPathArcLibrary.MinRadiusPx}-{MotionPathArcLibrary.MaxRadiusPx} document pixels, the whole ellipse "
            + $"must stay within {MotionPathArcLibrary.MaxCoordinatePx} pixels of the origin, loops "
            + $"{MotionPathArcLibrary.MinLoops}-{MotionPathArcLibrary.MaxLoops}, and the window must hold "
            + $"{MotionPathArcLibrary.MinFlightFrames}-{MotionPathArcLibrary.MaxFlightFrames} frames from a non-negative "
            + "startFrame. Folders, adjustment layers, locked positions and layers with a media, mesh or pinned clip are refused.",
        _ => "The figure-eight was refused and nothing was written: widthPx and heightPx are required, each "
            + $"{MotionPathArcLibrary.MinExtentPx}-{MotionPathArcLibrary.MaxExtentPx} document pixels, the whole path must "
            + $"stay within {MotionPathArcLibrary.MaxCoordinatePx} pixels of the origin, loops "
            + $"{MotionPathArcLibrary.MinLoops}-{MotionPathArcLibrary.MaxLoops}, and the window must hold "
            + $"{MotionPathArcLibrary.MinFlightFrames}-{MotionPathArcLibrary.MaxFlightFrames} frames from a non-negative "
            + "startFrame. Folders, adjustment layers, locked positions and layers with a media, mesh or pinned clip are refused.",
    };

    /// <summary>The timeline a path produced, in the shape the app's own state reporting uses.</summary>
    private static JsonObject DescribeMotionPathTimeline(ProjectTimeline? timeline) => timeline is null
        ? new JsonObject { ["exists"] = false }
        : new JsonObject
        {
            ["exists"] = true,
            ["durationFrames"] = timeline.DurationFrames,
            ["framesPerSecond"] = timeline.FramesPerSecond,
            ["loop"] = timeline.Loop,
            ["trackCount"] = timeline.Tracks.Count,
        };

    /// <summary>
    /// What the flown layer ended up with: its clip, how many keys each written property carries, and the
    /// exact pose and heading on the first and last frame, so a client can confirm the flight without
    /// parsing the manifest.
    /// </summary>
    private static JsonObject DescribeMotionPathTrack(ProjectTimeline? timeline, Guid layerId)
    {
        if (timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId) is not { } track)
            return new JsonObject { ["exists"] = false };
        var described = new JsonObject
        {
            ["exists"] = true,
            ["inFrame"] = track.InFrame,
            ["outFrame"] = track.OutFrame,
            ["positionXKeys"] = track.PositionX.Count,
            ["positionYKeys"] = track.PositionY.Count,
            ["rotationKeys"] = track.Rotation.Count,
        };
        if (track.PositionX.Count > 0 && track.PositionY.Count > 0)
        {
            described["firstPose"] = new JsonArray(JsonValue.Create(track.PositionX[0].Value), JsonValue.Create(track.PositionY[0].Value));
            described["lastPose"] = new JsonArray(JsonValue.Create(track.PositionX[^1].Value), JsonValue.Create(track.PositionY[^1].Value));
        }
        if (track.Rotation.Count > 0)
        {
            described["firstRotation"] = track.Rotation[0].Value;
            described["lastRotation"] = track.Rotation[^1].Value;
        }
        return described;
    }

    /// <summary>The canonical action name for an accepted spelling, or false when the name is unknown.</summary>
    private static bool TryParseMotionPathAction(string? text, out string action)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "quadratic_arc" or "quadraticarc" or "arc" or "bezier":
                action = "quadratic_arc";
                return true;
            case "elliptical_orbit" or "ellipticalorbit" or "orbit" or "ellipse":
                action = "elliptical_orbit";
                return true;
            case "figure_eight" or "figureeight" or "figure8" or "eight" or "infinity":
                action = "figure_eight";
                return true;
            default:
                action = "";
                return false;
        }
    }

    private static string? ReadMotionPathString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static double RequiredMotionPathNumber(JsonObject arguments, string name, string action)
    {
        if (arguments[name] is null)
            throw new ArgumentException($"action={action} needs '{name}' (see the tool schema).");
        return ReadMotionPathNumber(arguments, name, double.NaN);
    }

    private static double ReadMotionPathNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number) && double.IsFinite(number)) return number;
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide)) return wide;
        }
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static int ReadMotionPathInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int number)) return number;
            // A client that wrote 16.0 for a whole number meant the same frame.
            if (value.TryGetValue(out double whole) && whole is >= int.MinValue and <= int.MaxValue && whole == Math.Floor(whole))
                return (int)whole;
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static bool ReadMotionPathFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
