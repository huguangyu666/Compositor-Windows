using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_retime_timeline</c> tool: one call changes the time base of a whole <c>.comp</c>
/// project — either its frame rate (30 ↔ 60 ↔ 24 ↔ 120) or its global playback speed (0.5× slow
/// motion, 2× fast motion) — through <see cref="TimelineRetimeLibrary"/>.
/// <para>
/// Nothing is re-rendered and no pixel is re-encoded: the tool moves the timestamps. Every track's
/// clip, every keyframe, a media clip's content offset, fades and speed, and a shadow morph's window
/// are rescaled by the one ratio the request implies, so the project keeps its duration in seconds,
/// its animation curves land on the same instants, and an audio clip still ends on its picture. The
/// reply names the rate and duration on both sides of the change so a client can confirm the arithmetic
/// without re-reading the whole manifest.
/// </para>
/// <para>
/// This file declares the <c>EditorTools</c> partial class the way <c>EditorTools.FilmLut.cs</c> does,
/// so a server that keeps its catalog elsewhere can list and dispatch the tool without duplicating
/// the schema or the argument reading. Registering it takes two lines in <c>Program.cs</c>: the
/// <c>foreach (var tool in EditorTools.TimelineRetimeTools())</c> loop that appends to
/// <c>result["tools"]</c> in <c>ToolsList</c>, and
/// <c>if (name == EditorTools.TimelineRetimeToolName) return await EditorTools.CallTimelineRetimeAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c>, because that fallback expects a live
/// editor pipe and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string TimelineRetimeToolName = "editor_retime_timeline";

    /// <summary>
    /// The tool's schema, kept apart from <see cref="CallTimelineRetimeAsync"/> so a catalog in
    /// another file can list the tool without repeating the description.
    /// </summary>
    public static IEnumerable<JsonObject> TimelineRetimeTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        static JsonObject Bounded(string type, double minimum, double maximum, string description) => new()
        {
            ["type"] = type, ["minimum"] = minimum, ["maximum"] = maximum, ["description"] = description,
        };

        yield return new JsonObject
        {
            ["name"] = TimelineRetimeToolName,
            ["description"] = "Change the time base of a saved .comp project in one step, without touching a single pixel: "
                + "convertFrameRate rewrites the project and every track onto a new frame grid (24, 30, 60 or 120 fps — any "
                + "rate from 1 to 120), and scaleSpeed keeps the frame rate while stretching or squeezing the whole timeline "
                + "by a speed multiplier. Both are lossless in the only sense that matters to an edit: the duration in seconds "
                + "is preserved by a rate change and multiplied by 1 / speed by a speed change, while the animation curves "
                + "land on exactly the same instants, so a four-second shot is still the same four seconds of motion after "
                + "30 → 60 fps and becomes eight seconds of slow motion after 0.5×. Every track's in and out frame, every "
                + "position/scale/rotation/opacity/effect keyframe, a media clip's content offset, its fades and its playback "
                + "speed, and a shadow morph's window all move with the grid; transforms, sizes, masks, blend modes, effect "
                + "settings and encoded assets are untouched. Two authored keys that land on one destination frame when the "
                + "grid gets coarser are merged into one, keeping the later pose, so the result always validates. Refusals are "
                + "explicit and write nothing: a frame rate outside 1–120, a speed outside 0.125–8, a project with no timeline, "
                + "a converted duration past the format's 216000-frame ceiling, or a media clip whose speed would leave its own "
                + "0.125–8 range. Reads and saves the package in this server, so get_project_state afterwards shows the new "
                + "duration; no running editor is needed.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string",
                        "Absolute .comp project folder (the folder holding manifest.json) to retime."),
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(
                            (JsonNode?)JsonValue.Create("frameRate"), (JsonNode?)JsonValue.Create("speed")),
                        ["description"] = "frameRate converts the project to targetFps and scales every frame number by "
                            + "targetFps / currentFps, keeping the duration in seconds. speed keeps the frame rate and scales "
                            + "every frame number by 1 / speedMultiplier. Exactly one of the two matters per call.",
                    },
                    ["targetFps"] = Bounded("integer", TimelineRetimeLibrary.MinFramesPerSecond,
                        TimelineRetimeLibrary.MaxFramesPerSecond,
                        "frameRate: the new project frame rate. 30 → 60 fps doubles every frame number and every clip, "
                        + "24 → 120 fps multiplies them by five, and the total duration in seconds stays exactly the same."),
                    ["speedMultiplier"] = Bounded("number", TimelineRetimeLibrary.MinSpeedMultiplier,
                        TimelineRetimeLibrary.MaxSpeedMultiplier,
                        "speed: playback speed relative to real time, default 1 for no change. 0.5 is slow motion and makes "
                        + "the timeline twice as long at the same frame rate; 2 is fast motion and halves it."),
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False computes and validates the retimed timeline but writes nothing, so a client "
                            + "can inspect the reply before committing.",
                    },
                },
                ["required"] = new JsonArray("projectPath", "operation"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Reads the project, retimes it on a forked document, validates the result and — unless the call
    /// is a dry run — saves it with the same digest guard the other package tools use, so a project
    /// another writer moved on disk since it was read is refused instead of overwritten.
    /// </summary>
    public static async Task<JsonObject> CallTimelineRetimeAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadTimelineRetimeString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to retime.");
        string operation = ReadTimelineRetimeString(arguments, "operation")
            ?? throw new ArgumentException("Pass an operation: frameRate or speed.");
        bool save = ReadTimelineRetimeFlag(arguments, "save", true);
        int targetFps = ReadTimelineRetimeInteger(arguments, "targetFps", 0);
        double speedMultiplier = ReadTimelineRetimeNumber(arguments, "speedMultiplier", 1.0);

        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");

        // Capture the package before reading it: a writer racing this call makes the save refuse
        // rather than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var document = new EditorDocument(snapshot);

        var result = operation switch
        {
            "frameRate" => TimelineRetimeLibrary.ConvertFrameRateDetailed(document, targetFps)
                ?? throw new ArgumentException(TimelineRetimeRefusal("frameRate", targetFps, speedMultiplier, document)),
            "speed" => TimelineRetimeLibrary.ScaleTimelineSpeedDetailed(document, speedMultiplier)
                ?? throw new ArgumentException(TimelineRetimeRefusal("speed", targetFps, speedMultiplier, document)),
            _ => throw new ArgumentException($"'{operation}' is not a retime; use frameRate or speed."),
        };

        var retimed = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(retimed.Manifest);
        if (save)
        {
            // A retime changes no pixels: every image and mask the package already holds is still on
            // disk with the bytes the manifest names, so the save only has to rewrite the manifest.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(retimed, projectPath, unchanged, cancellation: default,
                expectedDiskDigest: digest).ConfigureAwait(false);
        }

        var timeline = retimed.Manifest.Timeline!;
        var reply = new JsonObject
        {
            ["tool"] = TimelineRetimeToolName,
            ["operation"] = operation,
            ["projectPath"] = projectPath,
            ["sourceFramesPerSecond"] = result.SourceFramesPerSecond,
            ["targetFramesPerSecond"] = result.TargetFramesPerSecond,
            ["sourceDurationFrames"] = result.SourceDurationFrames,
            ["targetDurationFrames"] = result.TargetDurationFrames,
            ["sourceSeconds"] = Math.Round(result.SourceSeconds, 6),
            ["targetSeconds"] = Math.Round(result.TargetSeconds, 6),
            ["trackCount"] = result.TrackCount,
            ["keyframeCount"] = result.KeyframeCount,
            ["changed"] = result.Changed,
            ["saved"] = save,
            ["note"] = result.Changed
                ? save
                    ? "Saved atomically with the package digest guard. Clip windows, keyframe times and media fades now sit on "
                        + "the new grid; reopen the project in the editor if it is open with unsaved changes."
                    : "Dry run: the retimed timeline was computed and validated, but nothing was written."
                : "Nothing to write: the project already had that frame rate and speed.",
        };
        // The rate a retime already holds is the one case where the request is a success with no edit,
        // so the reply says so instead of implying a write that did not happen.
        reply["timeline"] = new JsonObject
        {
            ["durationFrames"] = timeline.DurationFrames,
            ["framesPerSecond"] = timeline.FramesPerSecond,
            ["tracks"] = timeline.Tracks.Count,
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply.ToJsonString() }),
        };
    }

    /// <summary>
    /// The exact limit a refused call broke, so the client can fix the arguments in one round instead
    /// of guessing which of the ranges the project or the request was outside.
    /// </summary>
    private static string TimelineRetimeRefusal(string operation, int targetFps, double speedMultiplier,
        EditorDocument document)
    {
        if (document.Snapshot.Manifest.Timeline is not { } timeline)
            return "The retime was refused and nothing was written: this project has no timeline, so it has no frame rate "
                + "to convert and no duration to scale. Create one with editor_timeline operation=settings first.";
        return operation == "frameRate"
            ? $"The conversion to {targetFps} fps was refused and nothing was written: the new rate must be "
                + $"{TimelineRetimeLibrary.MinFramesPerSecond}–{TimelineRetimeLibrary.MaxFramesPerSecond}, and "
                + $"{timeline.DurationFrames} frames at {timeline.FramesPerSecond} fps must stay within the format's "
                + $"{ProjectTimeline.MaxFrames}-frame ceiling at that rate."
            : $"The {speedMultiplier}× speed change was refused and nothing was written: the multiplier must be "
                + $"{TimelineRetimeLibrary.MinSpeedMultiplier}–{TimelineRetimeLibrary.MaxSpeedMultiplier}, "
                + $"{timeline.DurationFrames} frames must stay within the format's {ProjectTimeline.MaxFrames}-frame ceiling, "
                + "and every media clip's playback speed has to stay inside its own 0.125–8 range.";
    }

    private static string? ReadTimelineRetimeString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadTimelineRetimeInteger(JsonObject arguments, string name, int fallback)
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

    private static double ReadTimelineRetimeNumber(JsonObject arguments, string name, double fallback)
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

    private static bool ReadTimelineRetimeFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
