using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_watermark_branding</c> tool: the four marks of
/// <see cref="WatermarkAndBrandingLibrary"/> behind one MCP surface, so an agent can brand and stamp a
/// cut without writing pixels itself — a corner channel bug that fades in and out, a tiled screener
/// watermark across the whole frame, the social handle bar a creator signs off with, and the review
/// slate that burns a version and a timecode onto a cut.
/// <para>
/// Like <c>editor_credits_endcard</c>, this is a local library call rather than a live-editor command:
/// it acts on the document the package tools already have open and never needs the app running. The
/// tool body is pure argument handling and dispatch — it never
/// touches the file system — which is what lets the host keep the same load, apply, validate,
/// digest-guarded-save sequence the other local tools use. Every call publishes exactly one undoable
/// step, and every layer it creates is clipped strictly inside <c>[startFrame, endFrame)</c>, so no
/// frame before or after the window changes and the mark cannot bleed into a neighboring shot.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the branding surface is grouped under, the
/// same way <see cref="FilmLutTools"/> and <see cref="MotionShapeTools"/> do. Registering it takes two
/// edits in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.WatermarkBrandingTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe and
/// // would otherwise report an unknown live tool:
/// if (EditorTools.IsWatermarkBrandingTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallWatermarkBrandingAsync(document, arguments);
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
    public const string WatermarkBrandingToolName = "editor_watermark_branding";

    private const string ChannelBugOperation = "channel-bug";
    private const string DraftWatermarkOperation = "draft-watermark";
    private const string SocialBarOperation = "social-bar";
    private const string ReviewSlateOperation = "review-slate";

    private static readonly string[] BrandingOperations =
        [ChannelBugOperation, DraftWatermarkOperation, SocialBarOperation, ReviewSlateOperation];

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> WatermarkBrandingTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = WatermarkBrandingToolName,
            ["description"] = "Brand or stamp a cut in one atomic manifest write and one Undo. "
                + "channel-bug pins a rounded plate with the channel name to one of the four corners and fades it in "
                + "and out over fadeFrames at either end, the cue a channel ident gives rather than a flat stamp. "
                + "draft-watermark tiles the same faint mark over the whole frame on a rows by cols grid, every tile "
                + "rotated to one angle and sized to its cell's diagonal, so the marks form a diagonal lattice and a "
                + "crop of any single corner still carries one; the mark holds the requested opacity for the whole "
                + "window, which is what makes a screener watermark evidence. "
                + "social-bar builds the sign-off bar: a dark rounded bar hugging a bottom corner, an optional platform "
                + "chip in the accent, and the handle beside it, all fading in and out as one object. "
                + "review-slate typesets the reviewer's information bar in the top-left safe area: a translucent plate, "
                + "the version on a headline line, a monospaced readout of the resolution, the frame rate and the "
                + "burned-in timecode of both ends of the window, then the reviewer's note. "
                + "Every layer is clipped strictly inside [startFrame, endFrame) with the editor's own clip operation: "
                + "no frame before or after the window changes, and every authored key lands inside the clip. The "
                + "document's frame rate and existing clip length are kept and the timeline only grows when the window "
                + "needs more frames. Text stays ordinary editable text. Refused with nothing written for a window that "
                + "cannot hold a clip, blank or over-long copy, an unknown corner, a social bar outside the two bottom "
                + "corners, a tile grid outside 1-8 by 1-8, or a document without room for the layers. Call "
                + "get_project_state afterwards: layers, tracks and keyframes change.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(BrandingOperations.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "channel-bug: a fading corner logo. draft-watermark: the tiled screener "
                            + "watermark. social-bar: the handle bar. review-slate: the version and timecode slate.",
                    },
                    ["startFrame"] = Field("integer", "First frame the branding layer is visible on, inclusive; 0 or later."),
                    ["endFrame"] = Field("integer", "First frame it is not visible on, exclusive; at least "
                        + WatermarkAndBrandingLibrary.MinimumClipFrames + " frames after startFrame."),
                    ["labelText"] = Field("string", "channel-bug: what the bug says, such as a channel name or call sign, "
                        + "1 to " + WatermarkAndBrandingLibrary.MaxTextLength + " characters."),
                    ["watermarkText"] = Field("string", "draft-watermark: the mark itself, such as DRAFT, a person's "
                        + "name or an account, 1 to " + WatermarkAndBrandingLibrary.MaxTextLength + " characters."),
                    ["handleText"] = Field("string", "social-bar: the account, such as \"@avalin\", 1 to "
                        + WatermarkAndBrandingLibrary.MaxTextLength + " characters."),
                    ["platformTag"] = Field("string", "social-bar: optional platform chip beside the handle, such as "
                        + "\"@youtube\"; omit or leave blank for a bar with the handle alone."),
                    ["projectVersion"] = Field("string", "review-slate: the version stamp, such as \"v2.1\" or \"Cut 4\", "
                        + "1 to " + WatermarkAndBrandingLibrary.MaxTextLength + " characters."),
                    ["reviewerNote"] = Field("string", "review-slate: optional line of review copy under the readout; "
                        + "omit or leave blank for a slate without a note."),
                    ["corner"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(CreditsAndEndCardLibrary.CornerNames
                            .Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["default"] = "top-right",
                        ["description"] = "channel-bug: which corner the bug is pinned to. social-bar: only the two "
                            + "bottom corners are accepted. The separators do not matter, so topRight, top_right and "
                            + "top-right are the same corner.",
                    },
                    ["opacity"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = WatermarkAndBrandingLibrary.MinOpacity,
                        ["maximum"] = 1,
                        ["description"] = "channel-bug and draft-watermark: opacity of the mark. Defaults to "
                            + WatermarkAndBrandingLibrary.DefaultBugOpacity + " for a bug and "
                            + WatermarkAndBrandingLibrary.DefaultDraftOpacity + " for a screener tile; the plate behind "
                            + "a bug stays dimmer by share.",
                    },
                    ["fadeFrames"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["maximum"] = WatermarkAndBrandingLibrary.MaxFadeFrames,
                        ["default"] = WatermarkAndBrandingLibrary.DefaultFadeFrames,
                        ["description"] = "channel-bug: frames the ramp in and the ramp out take. Clamped to the window, "
                            + "so a short clip simply fades faster. A screener watermark does not fade: it holds its "
                            + "opacity for the whole window.",
                    },
                    ["angleDeg"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = -180,
                        ["maximum"] = 180,
                        ["default"] = WatermarkAndBrandingLibrary.DefaultAngleDegrees,
                        ["description"] = "draft-watermark: rotation of every tile in degrees, clockwise. Folded into "
                            + "-180 to 180, so 330 and -30 are the same tilt.",
                    },
                    ["rows"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["maximum"] = WatermarkAndBrandingLibrary.MaxRows,
                        ["default"] = WatermarkAndBrandingLibrary.DefaultRows,
                        ["description"] = "draft-watermark: rows of tiles. With cols this is the layer count the call "
                            + "writes.",
                    },
                    ["cols"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["maximum"] = WatermarkAndBrandingLibrary.MaxColumns,
                        ["default"] = WatermarkAndBrandingLibrary.DefaultColumns,
                        ["description"] = "draft-watermark: columns of tiles, 1-"
                            + WatermarkAndBrandingLibrary.MaxColumns + ".",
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
    public static bool IsWatermarkBrandingTool(string name) => name == WatermarkBrandingToolName;

    /// <summary>
    /// Applies one branding call to <paramref name="document"/> and answers with the MCP result envelope.
    /// It edits the in-memory document only: the caller validates and saves the snapshot, which is what
    /// keeps this file free of file-system state. Throws <see cref="ArgumentException"/> — which the
    /// server reports as <c>-32602 Invalid params</c> — for a malformed operation or a request the
    /// library refuses, so a client learns what to fix.
    /// </summary>
    public static Task<JsonObject> CallWatermarkBrandingAsync(EditorDocument document, JsonObject arguments) =>
        Task.FromResult(WatermarkBrandingTextResult(ApplyWatermarkBranding(document, arguments).ToJsonString()));

    /// <summary>
    /// The tool body: validates the arguments, dispatches to <see cref="WatermarkAndBrandingLibrary"/> and
    /// describes what was written. It edits only the in-memory document; the caller owns validating and
    /// saving the snapshot the same way the other local tools do.
    /// </summary>
    /// <exception cref="ArgumentException">The operation is unknown or the request cannot be authored.</exception>
    public static JsonObject ApplyWatermarkBranding(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string operation = ReadBrandingString(arguments, "operation")
            ?? throw new ArgumentException("Pass an operation: " + string.Join(", ", BrandingOperations) + ".");
        if (!BrandingOperations.Contains(operation, StringComparer.Ordinal))
            throw new ArgumentException($"'{operation}' is not a branding operation; use "
                + string.Join(", ", BrandingOperations) + ".");

        int startFrame = ReadBrandingInteger(arguments, "startFrame", 0);
        int endFrame = ReadBrandingInteger(arguments, "endFrame", 0);
        WatermarkBrandingResult? result = operation switch
        {
            ChannelBugOperation => ChannelBug(document, arguments, startFrame, endFrame),
            DraftWatermarkOperation => DraftWatermark(document, arguments, startFrame, endFrame),
            SocialBarOperation => SocialBar(document, arguments, startFrame, endFrame),
            _ => ReviewSlate(document, arguments, startFrame, endFrame),
        };
        if (result is null)
            throw new ArgumentException($"The {operation} was refused and nothing was written: the window must start "
                + $"at 0 or later, hold at least {WatermarkAndBrandingLibrary.MinimumClipFrames} frames and end inside "
                + $"{ProjectTimeline.MaxFrames} frames; copy must be 1 to {WatermarkAndBrandingLibrary.MaxTextLength} "
                + "characters; a corner must be one of " + string.Join(", ", CreditsAndEndCardLibrary.CornerNames)
                + " and a social bar only the two bottom ones; a tile grid must be 1-"
                + $"{WatermarkAndBrandingLibrary.MaxRows} by 1-{WatermarkAndBrandingLibrary.MaxColumns}; and the canvas "
                + "has to hold the layers inside the document pixel and layer budgets.");

        var track = document.Snapshot.Manifest.Timeline;
        return new JsonObject
        {
            ["tool"] = WatermarkBrandingToolName,
            ["operation"] = result.Operation,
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
            ["tileGrid"] = new JsonObject
            {
                ["rows"] = result.Rows,
                ["columns"] = result.Columns,
                ["tiles"] = result.Rows * result.Columns,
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

    /// <summary>The <c>channel-bug</c> operation: the label, its corner, how faint it is and how long it ramps.</summary>
    private static WatermarkBrandingResult? ChannelBug(EditorDocument document, JsonObject arguments, int startFrame,
        int endFrame)
    {
        string label = ReadBrandingString(arguments, "labelText")
            ?? throw new ArgumentException("Pass labelText: the channel name the bug should carry.");
        string corner = ReadBrandingString(arguments, "corner") ?? "top-right";
        double opacity = ReadBrandingNumber(arguments, "opacity", WatermarkAndBrandingLibrary.DefaultBugOpacity);
        int fadeFrames = ReadBrandingInteger(arguments, "fadeFrames", WatermarkAndBrandingLibrary.DefaultFadeFrames);
        return WatermarkAndBrandingLibrary.ApplyCornerChannelBug(document, label, startFrame, endFrame, corner,
            opacity, fadeFrames);
    }

    /// <summary>The <c>draft-watermark</c> operation: the mark, its faintness, its tilt and the grid it tiles on.</summary>
    private static WatermarkBrandingResult? DraftWatermark(EditorDocument document, JsonObject arguments, int startFrame,
        int endFrame)
    {
        string mark = ReadBrandingString(arguments, "watermarkText")
            ?? throw new ArgumentException("Pass watermarkText: the mark a screener watermark should carry.");
        double opacity = ReadBrandingNumber(arguments, "opacity", WatermarkAndBrandingLibrary.DefaultDraftOpacity);
        double angle = ReadBrandingNumber(arguments, "angleDeg", WatermarkAndBrandingLibrary.DefaultAngleDegrees);
        int rows = ReadBrandingInteger(arguments, "rows", WatermarkAndBrandingLibrary.DefaultRows);
        int cols = ReadBrandingInteger(arguments, "cols", WatermarkAndBrandingLibrary.DefaultColumns);
        return WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(document, mark, startFrame, endFrame, opacity,
            angle, rows, cols);
    }

    /// <summary>The <c>social-bar</c> operation: the handle, the optional platform chip and the corner it hugs.</summary>
    private static WatermarkBrandingResult? SocialBar(EditorDocument document, JsonObject arguments, int startFrame,
        int endFrame)
    {
        string handle = ReadBrandingString(arguments, "handleText")
            ?? throw new ArgumentException("Pass handleText: the account the bar should carry.");
        string? tag = ReadBrandingString(arguments, "platformTag");
        string corner = ReadBrandingString(arguments, "corner") ?? "bottom-left";
        return WatermarkAndBrandingLibrary.ApplySocialHandleBar(document, handle, tag, startFrame, endFrame, corner);
    }

    /// <summary>The <c>review-slate</c> operation: the version stamp and the reviewer's optional note.</summary>
    private static WatermarkBrandingResult? ReviewSlate(EditorDocument document, JsonObject arguments, int startFrame,
        int endFrame)
    {
        string version = ReadBrandingString(arguments, "projectVersion")
            ?? throw new ArgumentException("Pass projectVersion: the version stamp the slate should carry.");
        string? note = ReadBrandingString(arguments, "reviewerNote");
        return WatermarkAndBrandingLibrary.ApplyReviewSlateOverlay(document, version, note, startFrame, endFrame);
    }

    private static JsonObject WatermarkBrandingTextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    private static string? ReadBrandingString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static int ReadBrandingInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int number)) return number;
            // A JSON client is free to send 3.0 for a count; the pattern the other tools use accepts it
            // so long as it is a whole number.
            if (value.TryGetValue(out double whole) && double.IsFinite(whole) && Math.Abs(whole - Math.Round(whole)) < 1e-9
                && whole is >= int.MinValue and <= int.MaxValue)
                return (int)Math.Round(whole);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadBrandingNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number) && double.IsFinite(number)) return number;
            // A number written as an integer in process is still a number; JSON traffic arrives as one
            // numeric element either way.
            if (value.TryGetValue(out int whole)) return whole;
        }
        throw new ArgumentException($"'{name}' must be a finite number.");
    }
}
