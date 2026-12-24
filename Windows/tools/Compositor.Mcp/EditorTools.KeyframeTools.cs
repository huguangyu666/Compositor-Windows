using System.Globalization;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_keyframe_tools</c> tool: After Effects-grade keyframe batch work on a saved
/// <c>.comp</c> project — simplifying an over-keyed curve, snapping keys to a beat or a fixed step,
/// reversing a segment in time, and stretching a layer's whole timing — through
/// <see cref="KeyframeCleanupAndQuantizeLibrary"/>.
/// <para>
/// Like <c>editor_retime_timeline</c> and <c>editor_apply_expression</c> this runs inside the MCP
/// server and needs no running editor: it reads the package from disk through
/// <see cref="ProjectStore"/>, opens it as an <see cref="EditorDocument"/>, validates the rewritten
/// manifest with <see cref="ProjectValidator.Validate"/> and saves it with the digest it captured
/// before reading, so a package another writer moved on disk is refused instead of overwritten. Only
/// frame numbers move: key values, the clip window, the media settings, masks, pixels and every other
/// layer stay exactly as they were, and the reply names the counts on both sides of the edit so a
/// client can confirm the arithmetic without re-reading the manifest.
/// </para>
/// <para>
/// One layer and one operation per call. <c>simplify</c> keeps the first and last key of every
/// property plus every stepped key and drops only the keys a straight line already covers;
/// <c>quantize</c> snaps every key to a <c>gridStepFrames</c> grid phase shifted by
/// <c>offsetFrames</c>; <c>reverse</c> mirrors the keys inside <c>startFrame</c>–<c>endFrame</c> around
/// the window's center; <c>stretch</c> moves every key to
/// <c>anchorFrame + round((frame − anchorFrame) · timeScale)</c>. Keys that land on one frame are
/// merged, keeping the later pose, so the result always validates.
/// </para>
/// <para>
/// This file declares the <c>EditorTools</c> partial class the way <c>EditorTools.SnapshotDiff.cs</c>
/// and <c>EditorTools.TimelineRetime.cs</c> do, so a server that keeps its catalog elsewhere can list
/// and dispatch the tool without duplicating the schema or the argument reading. Registering it takes
/// two lines in <c>Program.cs</c>: the <c>foreach (var tool in EditorTools.KeyframeTools())</c> loop
/// that appends to <c>result["tools"]</c> in <c>ToolsList</c>, and
/// <c>if (name == EditorTools.KeyframeToolsName) return await EditorTools.CallKeyframeToolsAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c>, because that fallback expects a live
/// editor pipe and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string KeyframeToolsName = "editor_keyframe_tools";

    /// <summary>Fewest keys a reply echoes frame by frame before it only reports the count.</summary>
    private const int KeyframeEchoLimit = 64;

    /// <summary>
    /// The tool's schema, kept apart from <see cref="CallKeyframeToolsAsync"/> so a catalog in another
    /// file can list the tool without repeating the description.
    /// </summary>
    public static IEnumerable<JsonObject> KeyframeTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        static JsonObject Choice(params string[] values) => new()
        {
            ["type"] = "string",
            ["enum"] = new JsonArray(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
        };

        yield return new JsonObject
        {
            ["name"] = KeyframeToolsName,
            ["description"] = "Batch-clean and retime one layer's keyframes on a saved .comp project, with no running editor "
                + "and no pixel touched. One operation per call, picked with operation:\n"
                + "• simplify — Ramer–Douglas–Peucker cleanup. Every property keeps its first and last key and every stepped "
                + "(hold) key; the other keys go when a straight line between their neighbors already covers them to within "
                + "tolerance, measured in the property's own unit (pixels for position/perspective, degrees for rotation, a "
                + "fraction for scale/opacity), so the default 0.5 is half a pixel or half a degree, never half a frame. Use "
                + "it to collapse evenly spaced keys a tracker or an expression left behind.\n"
                + "• quantize — snap every key to the nearest line of a grid gridStepFrames wide, phase shifted by offsetFrames, "
                + "the timing equivalent of quantizing a curve to beats (12 frames at 24 fps is half a second). Two keys that "
                + "round onto one line merge, keeping the later pose.\n"
                + "• reverse — mirror the keys inside startFrame–endFrame around the window's center, so that stretch of the "
                + "animation plays backwards. Values travel with their keys, frames outside the window stay put, and reversing "
                + "the same window twice restores the original keys exactly.\n"
                + "• stretch — move every key to anchorFrame + round((frame − anchorFrame) · timeScale): the pose on the anchor "
                + "does not move, timeScale 2 doubles every interval (slow motion), 0.5 halves them (fast motion).\n"
                + "All four rewrite frame numbers only: values, interpolation, the clip window, media settings, masks, blend "
                + "modes and every other layer are untouched, and the timeline's duration and frame rate do not change. Keys "
                + "that collide on one frame are merged keeping the later pose, so the manifest always validates. Refusals are "
                + "explicit and write nothing: a missing layer or track, a layer locked for position edits, tolerance below "
                + "zero or non-finite, a grid step outside " + KeyframeCleanupAndQuantizeLibrary.MinGridStepFrames + "–"
                + ProjectTimeline.MaxFrames + ", a reverse window that starts "
                + "before frame 0 or does not start before it ends, a timeScale outside "
                + Invariant(KeyframeCleanupAndQuantizeLibrary.MinTimeScale) + "–"
                + Invariant(KeyframeCleanupAndQuantizeLibrary.MaxTimeScale)
                + ", or a stretch that would push an authored key off the timeline. Read get_project_state afterwards for the "
                + "new key counts; save=false computes and validates the edit without touching the package. No upload and no "
                + "network.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string",
                        "Absolute .comp project folder (the folder holding manifest.json) to read and edit."),
                    ["layerId"] = Field("string", "Layer UUID from get_project_state whose keyframes are batched."),
                    ["operation"] = Choice("simplify", "quantize", "reverse", "stretch"),
                    ["tolerance"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0,
                        ["default"] = KeyframeCleanupAndQuantizeLibrary.DefaultSimplifyTolerance,
                        ["description"] = "simplify only: largest value error a removed key may introduce, in the property's "
                            + "own unit. 0 removes only keys that sit exactly on the chord; the default 0.5 is half a pixel, "
                            + "half a degree or half a percent, depending on the property.",
                    },
                    ["gridStepFrames"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = KeyframeCleanupAndQuantizeLibrary.MinGridStepFrames,
                        ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "quantize only: grid width in frames, required. 12 at 24 fps is half a second, 24 is "
                            + "a second, and a beat of 120 bpm at 24 fps is 12 frames.",
                    },
                    ["offsetFrames"] = new JsonObject
                    {
                        ["type"] = "integer", ["default"] = 0,
                        ["description"] = "quantize only: grid phase in frames. The grid lines sit on offsetFrames + n · "
                            + "gridStepFrames, so an offset moves the grid onto the downbeat instead of frame zero.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0,
                        ["description"] = "reverse only: first frame of the mirrored window, inclusive, required.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1,
                        ["description"] = "reverse only: last frame of the mirrored window, inclusive, required and strictly "
                            + "after startFrame. Both ends must be frames the layer's track can hold.",
                    },
                    ["timeScale"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = KeyframeCleanupAndQuantizeLibrary.MinTimeScale,
                        ["maximum"] = KeyframeCleanupAndQuantizeLibrary.MaxTimeScale,
                        ["description"] = "stretch only: multiplier for every key's distance from anchorFrame, required. "
                            + "Greater than 1 stretches the animation (slow motion), less than 1 squeezes it (fast motion), "
                            + "exactly 1 changes nothing.",
                    },
                    ["anchorFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "stretch only: the frame whose pose does not move. Defaults to the first frame of "
                            + "the timeline.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False computes and validates the cleaned-up keys but writes nothing, so a client "
                            + "can inspect the reply before committing.",
                    },
                },
                ["required"] = new JsonArray("projectPath", "layerId", "operation"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Runs the tool. The package is read, the requested batch runs on a forked document through
    /// <see cref="KeyframeCleanupAndQuantizeLibrary"/>, the resulting manifest is validated and —
    /// unless the call is a dry run — saved with the same digest guard every package tool uses, so a
    /// project another writer moved on disk is refused instead of overwritten.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing or malformed, or the batch was
    /// refused; nothing is written.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the resulting manifest
    /// is invalid.</exception>
    /// <exception cref="ProjectConflictException">The package changed on disk since it was read.</exception>
    /// <exception cref="IOException">The package cannot be written.</exception>
    public static async Task<JsonObject> CallKeyframeToolsAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadKeyframeString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to edit.");
        string operation = ReadKeyframeString(arguments, "operation")
            ?? throw new ArgumentException("Pass an operation: simplify, quantize, reverse or stretch.");
        string layerText = ReadKeyframeString(arguments, "layerId")
            ?? throw new ArgumentException("Pass layerId: the layer whose keyframes are batched.");
        if (!Guid.TryParse(layerText, out var layerId))
            throw new ArgumentException($"'{layerText}' is not a layer id.");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");

        bool save = ReadKeyframeFlag(arguments, "save", true);
        int startFrame = ReadKeyframeInteger(arguments, "startFrame", 0);
        int endFrame = ReadKeyframeInteger(arguments, "endFrame", 0);
        int gridStepFrames = ReadKeyframeInteger(arguments, "gridStepFrames", 0);
        int offsetFrames = ReadKeyframeInteger(arguments, "offsetFrames", 0);
        int anchorFrame = ReadKeyframeInteger(arguments, "anchorFrame", 0);
        double tolerance = ReadKeyframeNumber(arguments, "tolerance",
            KeyframeCleanupAndQuantizeLibrary.DefaultSimplifyTolerance);
        double timeScale = ReadKeyframeNumber(arguments, "timeScale", 1);

        // Capture the package before reading it: a writer racing this call makes the save refuse
        // rather than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var layer = snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId)
            ?? throw new ArgumentException($"No layer has id {layerText}; call get_project_state.");
        var document = new EditorDocument(snapshot);

        var result = operation switch
        {
            "simplify" => KeyframeCleanupAndQuantizeLibrary.SimplifyRedundantKeyframes(document, layerId, tolerance),
            "quantize" => KeyframeCleanupAndQuantizeLibrary.QuantizeKeyframesToGrid(document, layerId,
                gridStepFrames, offsetFrames),
            "reverse" => KeyframeCleanupAndQuantizeLibrary.ReverseKeyframeSegment(document, layerId, startFrame, endFrame),
            "stretch" => KeyframeCleanupAndQuantizeLibrary.StretchKeyframeTiming(document, layerId, timeScale, anchorFrame),
            _ => throw new ArgumentException($"'{operation}' is not a keyframe batch; use simplify, quantize, reverse or stretch."),
        } ?? throw new ArgumentException(KeyframeRefusal(operation, layer, document, parameters: new(
            startFrame, endFrame, gridStepFrames, timeScale, anchorFrame, tolerance)));

        var written = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(written.Manifest);
        if (save)
        {
            // Only frame numbers changed: every image and mask the package already holds is still on
            // disk with the bytes the manifest names, so the save only has to rewrite the manifest.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var existing in snapshot.Manifest.Layers)
            {
                if (existing.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (existing.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(written, projectPath, unchanged, cancellation: default,
                expectedDiskDigest: digest).ConfigureAwait(false);
        }

        var timeline = written.Manifest.Timeline;
        var track = timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        // A media track stores its keys in the source's own time; the reply speaks the caller's frame
        // space — timeline frames — so both ends of the window can be compared with the request.
        int keyOffset = track?.ContentOffsetFrames is { } contentOffset ? contentOffset - track.InFrame : 0;
        var properties = new JsonObject();
        if (track is not null)
        {
            foreach (var property in Enum.GetValues<AnimationProperty>())
            {
                var keys = track.Keys(property);
                if (keys.Count == 0) continue;
                var summary = new JsonObject
                {
                    ["keyframes"] = keys.Count,
                    ["firstFrame"] = keys[0].Frame - keyOffset,
                    ["lastFrame"] = keys[^1].Frame - keyOffset,
                };
                // Small lists are echoed frame by frame so a client can verify the arithmetic without
                // a second read; a 40,000-key track only gets its bounds and count.
                if (keys.Count <= KeyframeEchoLimit)
                    summary["frames"] = new JsonArray(keys
                        .Select(key => (JsonNode?)JsonValue.Create(key.Frame - keyOffset)).ToArray());
                properties[AnimationExpressionLibrary.Name(property)] = summary;
            }
        }

        var reply = new JsonObject
        {
            ["tool"] = KeyframeToolsName,
            ["operation"] = operation,
            ["projectPath"] = projectPath,
            ["layerId"] = ProjectValidator.Uuid(layerId),
            ["layerName"] = layer.Name,
            ["parameters"] = KeyframeParameters(operation, tolerance, gridStepFrames, offsetFrames, startFrame, endFrame,
                timeScale, anchorFrame),
            ["changed"] = result.Changed,
            ["keyframes"] = new JsonObject
            {
                ["before"] = result.KeyframesBefore,
                ["after"] = result.KeyframesAfter,
                ["removed"] = result.RemovedKeyframes,
                ["moved"] = result.MovedKeyframes,
            },
            ["properties"] = properties,
            ["timeline"] = new JsonObject
            {
                ["durationFrames"] = timeline?.DurationFrames ?? 0,
                ["framesPerSecond"] = timeline?.FramesPerSecond ?? 0,
                ["tracks"] = timeline?.Tracks.Count ?? 0,
            },
            ["saved"] = save,
            ["note"] = result.Changed
                ? save
                    ? "Saved atomically with the package digest guard. Only keyframe frame numbers moved; reopen the project in "
                        + "the editor if it is open with unsaved changes."
                    : "Dry run: the rewritten keyframes were computed and validated, but nothing was written."
                : "Nothing to write: the keys already satisfy the request, so no history step was needed.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply.ToJsonString() }),
        };
    }

    /// <summary>The values one refused call was judged on, so the message can be specific.</summary>
    private readonly record struct KeyframeRequest(int StartFrame, int EndFrame, int GridStepFrames, double TimeScale,
        int AnchorFrame, double Tolerance);

    /// <summary>The subset of the arguments the operation actually reads, echoed back for confirmation.</summary>
    private static JsonObject KeyframeParameters(string operation, double tolerance, int gridStepFrames, int offsetFrames,
        int startFrame, int endFrame, double timeScale, int anchorFrame) => operation switch
    {
        "simplify" => new JsonObject { ["tolerance"] = tolerance },
        "quantize" => new JsonObject { ["gridStepFrames"] = gridStepFrames, ["offsetFrames"] = offsetFrames },
        "reverse" => new JsonObject { ["startFrame"] = startFrame, ["endFrame"] = endFrame },
        "stretch" => new JsonObject { ["timeScale"] = timeScale, ["anchorFrame"] = anchorFrame },
        _ => new JsonObject(),
    };

    /// <summary>
    /// The exact limit a refused call broke, so the client can fix the arguments in one round instead
    /// of guessing which of the layer, track, lock and range checks refused it.
    /// </summary>
    private static string KeyframeRefusal(string operation, ProjectLayerRecord layer, EditorDocument document,
        KeyframeRequest parameters)
    {
        if (document.Snapshot.Manifest.Timeline is not { } timeline)
            return $"The {operation} was refused and nothing was written: this project has no timeline, so \"{layer.Name}\" "
                + "has no keyframes to batch. Create one with editor_timeline operation=settings first.";
        var track = timeline.Tracks.FirstOrDefault(candidate => candidate.LayerId == layer.Id);
        if (track is null)
            return $"The {operation} was refused and nothing was written: \"{layer.Name}\" has no animation track, so it has no "
                + "keyframes to batch. Add keys with editor_timeline operation=keyframe first.";
        if (!document.CanEditLayer(layer.Id, LayerLocks.None) || !document.CanEditLayer(layer.Id, LayerLocks.Position))
            return $"The {operation} was refused and nothing was written: \"{layer.Name}\" is locked for position edits, which "
                + "covers when its keys fire.";
        string range = track.ContentOffsetFrames is null
            ? $"the timeline's {timeline.DurationFrames} frames (0–{timeline.DurationFrames - 1})"
            : $"the format's {ProjectTimeline.MaxFrames} frame ceiling";
        return operation switch
        {
            "simplify" => $"The simplify was refused and nothing was written: tolerance {Invariant(parameters.Tolerance)} must "
                + "be a finite value of zero or more, and it is read in the property's own unit, not in frames.",
            "quantize" => $"The quantize was refused and nothing was written: gridStepFrames {parameters.GridStepFrames} must be "
                + $"{KeyframeCleanupAndQuantizeLibrary.MinGridStepFrames}–{ProjectTimeline.MaxFrames} frames, and offsetFrames "
                + "shifts the phase of that grid.",
            "reverse" => $"The reverse was refused and nothing was written: the window must start at frame "
                + $"{parameters.StartFrame} (zero or later), end after it ({parameters.EndFrame} was given), and both ends "
                + $"must stay inside {range}.",
            "stretch" => $"The {Invariant(parameters.TimeScale)}× stretch was refused and nothing was written: timeScale must be "
                + $"{Invariant(KeyframeCleanupAndQuantizeLibrary.MinTimeScale)}–"
                + $"{Invariant(KeyframeCleanupAndQuantizeLibrary.MaxTimeScale)}, "
                + $"anchorFrame {parameters.AnchorFrame} zero or later, and every authored key must still land inside {range} "
                + "at that factor — lengthen the timeline or use a smaller factor.",
            _ => $"The {operation} was refused and nothing was written: use simplify, quantize, reverse or stretch.",
        };
    }

    /// <summary>A number as it is written into prose, independent of the host's culture.</summary>
    private static string Invariant(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static string? ReadKeyframeString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadKeyframeInteger(JsonObject arguments, string name, int fallback)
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

    private static double ReadKeyframeNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number)) return number;
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide)) return wide;
        }
        throw new ArgumentException($"'{name}' must be a number.");
    }

    private static bool ReadKeyframeFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
