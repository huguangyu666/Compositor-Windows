using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_credits_endcard</c> tool: the three finishing touches of
/// <see cref="CreditsAndEndCardLibrary"/> behind one MCP surface, so an agent can close a cut without
/// writing pixels itself — a scrolling movie end-credit roll, a semi-transparent corner watermark,
/// and the two-frame end card a video platform ends on.
/// <para>
/// Like <c>editor_motion_shape</c>, this is a local library call rather than a live-editor command:
/// it acts on the document the package tools already have open and never needs the app running. The
/// tool body is pure argument handling and dispatch — it never touches the file system — which is
/// what lets the host keep the same load, apply, validate, digest-guarded-save sequence the other
/// local tools use. Every call publishes exactly one undoable step, and every layer it creates is
/// clipped strictly inside <c>[startFrame, endFrame)</c>, so no frame before or after the window
/// changes and the effect cannot bleed into a neighboring shot.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the finishing surface is grouped under,
/// the same way <see cref="FilmLutTools"/> and <see cref="MotionShapeTools"/> do. Registering it
/// takes two edits in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.CreditsEndCardTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsCreditsEndCardTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallCreditsEndCardAsync(document, arguments);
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
    public const string CreditsEndCardToolName = "editor_credits_endcard";

    private const string CreditsOperation = "credits";
    private const string WatermarkOperation = "watermark";
    private const string EndCardOperation = "endcard";

    private static readonly string[] Operations = [CreditsOperation, WatermarkOperation, EndCardOperation];

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> CreditsEndCardTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = CreditsEndCardToolName,
            ["description"] = "Finish a cut in one atomic manifest write and one Undo: a scrolling movie end-credit "
                + "roll, a semi-transparent corner watermark, or a platform end card. "
                + "credits typesets the cast list as two welded columns — roles right-aligned, names left-aligned, one "
                + "shared line height — under an optional title, over a black plate whose top and bottom edges dissolve "
                + "into the shot, and scrolls the whole block from just below the frame to just above it on a single "
                + "linear ramp, so the roll is genuinely constant speed rather than sampled. "
                + "watermark pins a faint rounded chip with the copy on it to one of the four corners, faded in and out "
                + "inside its own window, for the mark a review copy or a dub carries. "
                + "endcard builds a scrim that keeps the last shot visible, two equally sized recommendation frames "
                + "side by side with a rounded accent border, the headline inside the left frame and the call to action "
                + "inside the right one; the frames grow into place, the headline pops in oversized and settles, and the "
                + "call to action follows a few frames behind. "
                + "Every layer is clipped strictly inside [startFrame, endFrame) with the editor's own clip operation: "
                + "no frame before or after the window changes, and every authored key lands inside the clip, so nothing "
                + "bleeds into a neighboring shot. The document's frame rate and existing clip length are kept and the "
                + "timeline only grows when the window needs more frames. Text stays ordinary editable text. Refused with "
                + "nothing written for a window that cannot hold a clip, blank or over-long copy, an unknown corner, or a "
                + "document without room for the layers. Call get_project_state afterwards: layers, tracks and keyframes "
                + "change.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(Operations.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "credits: a scrolling end-credit roll. watermark: a corner badge. endcard: the "
                            + "two-frame platform end card.",
                    },
                    ["startFrame"] = Field("integer", "First frame the finishing layer is visible on, inclusive; 0 or later."),
                    ["endFrame"] = Field("integer", "First frame it is not visible on, exclusive; at least "
                        + CreditsAndEndCardLibrary.MinimumClipFrames + " frames after startFrame."),
                    ["title"] = Field("string", "credits: optional headline typeset above the cast list and scrolling with "
                        + "it, at most " + CreditsAndEndCardLibrary.MaxTextLength + " characters."),
                    ["entries"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["minItems"] = 1,
                        ["maxItems"] = CreditsAndEndCardLibrary.MaxCreditsEntries,
                        ["description"] = "credits: cast pairs in roll order, at most "
                            + CreditsAndEndCardLibrary.MaxCreditsEntries + ". A pair with neither a role nor a name is "
                            + "skipped.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["role"] = Field("string", "The job, such as \"Directed by\"; typeset in the left column."),
                                ["name"] = Field("string", "The person, such as \"Ava Lin\"; typeset in the right column."),
                            },
                            ["required"] = new JsonArray(),
                            ["additionalProperties"] = false,
                        },
                    },
                    ["text"] = Field("string", "watermark: the mark itself, such as a handle, a timestamp or a project "
                        + "name, 1 to " + CreditsAndEndCardLibrary.MaxTextLength + " characters."),
                    ["corner"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(CreditsAndEndCardLibrary.CornerNames
                            .Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["default"] = "top-right",
                        ["description"] = "watermark: which corner the badge is pinned to. The separators do not matter, "
                            + "so topRight, top_right and top-right are the same corner.",
                    },
                    ["opacity"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = CreditsAndEndCardLibrary.MinWatermarkOpacity,
                        ["maximum"] = 1,
                        ["default"] = CreditsAndEndCardLibrary.DefaultWatermarkOpacity,
                        ["description"] = "watermark: opacity of the copy. The chip behind it stays dimmer by share. "
                            + "Defaults to 0.45, faint enough to read the picture through and strong enough to survive a "
                            + "re-encode.",
                    },
                    ["headline"] = Field("string", "endcard: the main title, typeset large in the left frame, 1 to "
                        + CreditsAndEndCardLibrary.MaxTextLength + " characters."),
                    ["callToAction"] = Field("string", "endcard: the subtitle, typeset smaller in the right frame, 1 to "
                        + CreditsAndEndCardLibrary.MaxTextLength + " characters."),
                    ["accentColor"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["minItems"] = 3,
                        ["maxItems"] = 4,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "endcard: optional sRGB accent as [red, green, blue] or [red, green, blue, "
                            + "alpha] in 0-1, the border of both frames. Defaults to a warm gold; an invalid color falls "
                            + "back to it.",
                    },
                },
                ["required"] = new JsonArray("operation", "startFrame", "endFrame"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsCreditsEndCardTool(string name) => name == CreditsEndCardToolName;

    /// <summary>
    /// Applies one finishing call to <paramref name="document"/> and answers with the MCP result
    /// envelope. It edits the in-memory document only: the caller validates and saves the snapshot,
    /// which is what keeps this file free of file-system state. Throws
    /// <see cref="ArgumentException"/> — which the server reports as <c>-32602 Invalid params</c> —
    /// for a malformed operation or a request the library refuses, so a client learns what to fix.
    /// </summary>
    public static Task<JsonObject> CallCreditsEndCardAsync(EditorDocument document, JsonObject arguments) =>
        Task.FromResult(CreditsTextResult(ApplyCreditsEndCard(document, arguments).ToJsonString()));

    /// <summary>
    /// The tool body: validates the arguments, dispatches to <see cref="CreditsAndEndCardLibrary"/>
    /// and describes what was written. It edits only the in-memory document; the caller owns
    /// validating and saving the snapshot the same way the other local tools do.
    /// </summary>
    /// <exception cref="ArgumentException">The operation is unknown or the request cannot be authored.</exception>
    public static JsonObject ApplyCreditsEndCard(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string operation = ReadCreditsString(arguments, "operation")
            ?? throw new ArgumentException("Pass an operation: " + string.Join(", ", Operations) + ".");
        if (!Operations.Contains(operation, StringComparer.Ordinal))
            throw new ArgumentException($"'{operation}' is not a finishing operation; use " + string.Join(", ", Operations) + ".");

        int startFrame = ReadCreditsInteger(arguments, "startFrame", 0);
        int endFrame = ReadCreditsInteger(arguments, "endFrame", 0);
        (CreditsEndCardResult? result, string tool) = operation switch
        {
            CreditsOperation => (Credits(document, arguments, startFrame, endFrame), "credits"),
            WatermarkOperation => (Watermark(document, arguments, startFrame, endFrame), "watermark"),
            _ => (EndCard(document, arguments, startFrame, endFrame), "endcard"),
        };
        if (result is null)
            throw new ArgumentException($"The {tool} was refused and nothing was written: the window must start at 0 or "
                + $"later, hold at least {CreditsAndEndCardLibrary.MinimumClipFrames} frames and end inside "
                + $"{ProjectTimeline.MaxFrames} frames; copy must be 1 to {CreditsAndEndCardLibrary.MaxTextLength} "
                + "characters; a watermark corner must be one of " + string.Join(", ", CreditsAndEndCardLibrary.CornerNames)
                + "; and the canvas has to hold the layers inside the document pixel and layer budgets.");

        var track = document.Snapshot.Manifest.Timeline;
        return new JsonObject
        {
            ["tool"] = CreditsEndCardToolName,
            ["operation"] = tool,
            ["layerCount"] = result.LayerCount,
            ["keyframeCount"] = result.KeyframeCount,
            ["firstFrame"] = result.StartFrame,
            ["lastFrame"] = result.EndFrame - 1,
            ["window"] = new JsonObject
            {
                ["startFrame"] = result.StartFrame,
                ["endFrame"] = result.EndFrame,
                ["frames"] = result.EndFrame - result.StartFrame,
            },
            ["timeline"] = new JsonObject
            {
                ["durationFrames"] = track?.DurationFrames ?? 0,
                ["framesPerSecond"] = track?.FramesPerSecond ?? 0,
                ["loop"] = track?.Loop ?? false,
            },
            ["layerIds"] = new JsonArray(result.LayerIds
                .Select(id => (JsonNode?)JsonValue.Create(ProjectValidator.Uuid(id))).ToArray()),
            ["note"] = "Clipped strictly inside the window and published as one Undo. Every layer stays editable text "
                + "or a shape. Save the project to keep it.",
        };
    }

    /// <summary>The <c>credits</c> operation: the cast list, its optional title and the window they roll in.</summary>
    private static CreditsEndCardResult? Credits(EditorDocument document, JsonObject arguments, int startFrame, int endFrame)
    {
        if (arguments["entries"] is not JsonArray pairs || pairs.Count == 0)
            throw new ArgumentException("Pass entries: an array of {role, name} cast pairs in roll order.");
        if (pairs.Count > CreditsAndEndCardLibrary.MaxCreditsEntries)
            throw new ArgumentException($"entries holds {pairs.Count} pairs; at most "
                + $"{CreditsAndEndCardLibrary.MaxCreditsEntries} fit one roll.");
        var entries = new List<(string Role, string Name)>(pairs.Count);
        foreach (var node in pairs)
        {
            if (node is not JsonObject pair)
                throw new ArgumentException("Every entry must be an object with role and name.");
            entries.Add((ReadCreditsString(pair, "role") ?? "", ReadCreditsString(pair, "name") ?? ""));
        }
        return CreditsAndEndCardLibrary.ApplyScrollingCredits(document, entries, startFrame, endFrame,
            ReadCreditsString(arguments, "title"));
    }

    /// <summary>The <c>watermark</c> operation: the mark, its corner and how faint it is.</summary>
    private static CreditsEndCardResult? Watermark(EditorDocument document, JsonObject arguments, int startFrame,
        int endFrame)
    {
        string text = ReadCreditsString(arguments, "text")
            ?? throw new ArgumentException("Pass text: the mark a watermark should carry.");
        string corner = ReadCreditsString(arguments, "corner") ?? "top-right";
        double opacity = ReadCreditsNumber(arguments, "opacity", CreditsAndEndCardLibrary.DefaultWatermarkOpacity);
        return CreditsAndEndCardLibrary.ApplyCornerWatermark(document, text, startFrame, endFrame, corner, opacity);
    }

    /// <summary>The <c>endcard</c> operation: the headline, the call to action and the accent of both frames.</summary>
    private static CreditsEndCardResult? EndCard(EditorDocument document, JsonObject arguments, int startFrame,
        int endFrame)
    {
        string headline = ReadCreditsString(arguments, "headline")
            ?? throw new ArgumentException("Pass headline: the main title of the end card.");
        string callToAction = ReadCreditsString(arguments, "callToAction")
            ?? throw new ArgumentException("Pass callToAction: the subtitle of the end card.");
        var accent = ReadCreditsColor(arguments, "accentColor");
        return CreditsAndEndCardLibrary.ApplyEndCardLayout(document, headline, callToAction, startFrame, endFrame, accent);
    }

    private static JsonObject CreditsTextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    private static string? ReadCreditsString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static int ReadCreditsInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out int number)) return number;
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadCreditsNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    /// <summary>Reads an optional [red, green, blue(, alpha)] accent; anything unreadable becomes null.</summary>
    private static ColorRgba? ReadCreditsColor(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is not JsonArray channels || channels.Count is < 3 or > 4)
            throw new ArgumentException($"'{name}' must be an array of three or four numbers in 0-1.");
        var values = new double[4];
        values[3] = 1;
        for (int index = 0; index < channels.Count; index++)
        {
            if (channels[index] is not JsonValue value || !value.TryGetValue(out double channel)
                || !double.IsFinite(channel) || channel is < 0 or > 1)
                throw new ArgumentException($"'{name}' channels must be finite numbers in 0-1.");
            values[index] = channel;
        }
        return new ColorRgba(values[0], values[1], values[2], values[3]);
    }
}
