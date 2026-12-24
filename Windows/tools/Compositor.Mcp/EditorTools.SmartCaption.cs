using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_smart_caption</c> tool: the four safe-area caption layouts of
/// <see cref="SmartCaptionLayoutLibrary"/> behind one MCP surface, so an agent can typeset a film
/// lower third inside the safe area, float an annotation beside the subject without covering it, pin a
/// scrolling breaking-news bar to the top of the frame, or light a karaoke line up word by word —
/// without writing pixels.
/// <para>
/// Like <c>editor_kinetic_title_v2</c> and <c>editor_credits_endcard</c>, this is a local library call
/// rather than a live-editor command: it acts on the document the package tools already have open and
/// never needs the app running. The tool body is pure argument handling and dispatch — it never touches
/// the file system — which is what lets the host keep the same load, apply, validate,
/// digest-guarded-save sequence the other local tools use. Every call publishes exactly one undoable
/// step, and every layer it creates is clipped strictly inside the requested window, so no frame before
/// or after the caption changes and nothing bleeds into a neighboring shot.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the caption and finishing surfaces are
/// grouped under, the same way <see cref="KineticTitleV2Tools"/> and <see cref="CreditsEndCardTools"/>
/// do. Registering it takes two edits in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.SmartCaptionTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsSmartCaptionTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallSmartCaptionAsync(document, arguments);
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
    public const string SmartCaptionToolName = "editor_smart_caption";

    /// <summary>The four operations this tool answers for, in the order the schema lists them.</summary>
    private static readonly string[] SmartCaptionOperations =
    [
        "cinematicSubtitle",
        "subjectCallout",
        "topTicker",
        "wordHighlight",
    ];

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> SmartCaptionTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = SmartCaptionToolName,
            ["description"] = "Typeset one safe-area caption look on the open project in one atomic manifest write and one "
                + "Undo, from ordinary editable text layers plus a rectangle where a plate or bar belongs. "
                + "cinematicSubtitle is the film lower third: primaryText in white and an optional secondaryText in a quieter "
                + "type beneath it, shrunk to fit the horizontal safe area and stacked upward from the bottom safe line, with an "
                + "optional translucent backdrop plate (includeBackdropBar) behind both; safeMarginFrac is the inset of the "
                + "safe area as a fraction of each canvas side. subjectCallout measures subjectLayerId's animated silhouette "
                + "at startFrame and floats captionText in whichever side column is freer — a subject on the left pushes the "
                + "callout right and a subject on the right pushes it left — wrapped to the column so it never covers the "
                + "subject, over its own translucent plate, with paddingPx as the gap from the subject. topTicker is the "
                + "breaking-news bug: a full-width bar pinned to the top of the frame with tickerText scrolling right to left "
                + "on a constant-speed linear key from beyond the right edge to beyond the left one; barHeightPx and barColor "
                + "(with its alpha as the bar's opacity) style it. wordHighlight spreads 1-16 words across the window one slot "
                + "each, holds the resting sentence dimmed and lights each word as its slot arrives in highlightColor. Every "
                + "layer is clipped strictly inside [startFrame, endFrame): no frame before or after the window changes, and "
                + "every authored key lands inside its own clip. The document's frame rate and existing clip length are kept and "
                + "the timeline only grows when the window needs more frames. Refused with nothing written for blank or "
                + "over-long copy, a window that cannot hold a clip, a subject layer that does not exist or has no box, a "
                + "canvas with no free column beside the subject, or a document without room for the layers. Call "
                + "get_project_state afterwards: layers, tracks and keyframes change.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(SmartCaptionOperations.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "cinematicSubtitle: bottom safe-area bilingual subtitles. subjectCallout: a floating "
                            + "annotation in the free column beside a subject layer. topTicker: a scrolling breaking-news bar "
                            + "pinned to the top. wordHighlight: word-by-word karaoke captions.",
                    },
                    ["startFrame"] = Field("integer", "First frame the caption is visible on, inclusive; 0 or later."),
                    ["endFrame"] = Field("integer", "First frame the caption is not visible on, exclusive; at least "
                        + SmartCaptionLayoutLibrary.MinimumClipFrames + " frames after startFrame. wordHighlight needs at least "
                        + "one frame per word."),
                    ["primaryText"] = Field("string", "cinematicSubtitle: the line the viewer reads first, 1 to "
                        + SmartCaptionLayoutLibrary.MaxTextLength + " characters; runs of whitespace fold to single spaces."),
                    ["secondaryText"] = Field("string", "cinematicSubtitle: the translation or second line, typeset smaller "
                        + "beneath the primary one."),
                    ["safeMarginFrac"] = Field("number", "cinematicSubtitle: margin of the safe area as a fraction of each "
                        + "canvas side, 0 through " + SmartCaptionLayoutLibrary.MaxSafeMarginFraction + "; defaults to "
                        + SmartCaptionLayoutLibrary.DefaultSafeMarginFraction + "."),
                    ["includeBackdropBar"] = Field("boolean", "cinematicSubtitle: whether the translucent plate is drawn "
                        + "behind the text; defaults to true."),
                    ["subjectLayerId"] = Field("string", "subjectCallout: UUID of the layer the shot is about. The callout "
                        + "avoids that layer's box at startFrame."),
                    ["captionText"] = Field("string", "subjectCallout: the annotation to typeset, 1 to "
                        + SmartCaptionLayoutLibrary.MaxTextLength + " characters."),
                    ["paddingPx"] = Field("number", "subjectCallout: gap in document pixels between the subject's box and the "
                        + "annotation's plate, 0 through " + SmartCaptionLayoutLibrary.MaxCalloutPadding + "; defaults to "
                        + SmartCaptionLayoutLibrary.DefaultCalloutPadding + "."),
                    ["tickerText"] = Field("string", "topTicker: the copy to scroll, 1 to "
                        + SmartCaptionLayoutLibrary.MaxTickerLength + " characters."),
                    ["barHeightPx"] = Field("number", "topTicker: height of the bar in document pixels, "
                        + SmartCaptionLayoutLibrary.MinTickerBarHeight + " through " + SmartCaptionLayoutLibrary.MaxTickerBarHeight
                        + " and never more than 40% of the canvas; defaults to "
                        + SmartCaptionLayoutLibrary.DefaultTickerBarHeight + "."),
                    ["barColor"] = SmartCaptionInkField("topTicker: [red, green, blue(, alpha)] bar ink in 0-1. The alpha is the bar's "
                        + "opacity; omitted keeps the default near-black translucent bar."),
                    ["words"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["minItems"] = 1,
                        ["maxItems"] = SmartCaptionLayoutLibrary.MaxWords,
                        ["items"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 },
                        ["description"] = "wordHighlight: the words in reading order, 1 through "
                            + SmartCaptionLayoutLibrary.MaxWords + " non-blank words.",
                    },
                    ["highlightColor"] = SmartCaptionInkField("wordHighlight: [red, green, blue(, alpha)] ink of the lit word. Omitted keeps "
                        + "the default warm amber."),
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
    public static bool IsSmartCaptionTool(string name) => name == SmartCaptionToolName;

    /// <summary>
    /// Applies one caption look to <paramref name="document"/> and answers with the MCP result envelope. It
    /// edits the in-memory document only: the caller validates and saves the snapshot, which is what keeps
    /// this file free of file-system state. Throws <see cref="ArgumentException"/> — which the server reports
    /// as <c>-32602 Invalid params</c> — for a malformed argument or a request the library refuses, so a
    /// client learns what to fix.
    /// </summary>
    public static Task<JsonObject> CallSmartCaptionAsync(EditorDocument document, JsonObject arguments) =>
        Task.FromResult(SmartCaptionTextResult(ApplySmartCaption(document, arguments).ToJsonString()));

    /// <summary>
    /// The tool body: validates the arguments, dispatches to <see cref="SmartCaptionLayoutLibrary"/> and
    /// describes what was written. It edits only the in-memory document; the caller owns validating and
    /// saving the snapshot the same way the other local tools do.
    /// </summary>
    /// <exception cref="ArgumentException">The operation is unknown or the request cannot be authored.</exception>
    public static JsonObject ApplySmartCaption(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string operation = ReadSmartCaptionString(arguments, "operation")
            ?? throw new ArgumentException("Pass an operation: " + string.Join(", ", SmartCaptionOperations) + ".");
        if (!SmartCaptionOperations.Contains(operation, StringComparer.Ordinal))
            throw new ArgumentException($"'{operation}' is not a caption operation; use " + string.Join(", ", SmartCaptionOperations) + ".");
        int startFrame = ReadSmartCaptionInteger(arguments, "startFrame")
            ?? throw new ArgumentException("Pass startFrame: the first frame the caption is visible on.");
        int endFrame = ReadSmartCaptionInteger(arguments, "endFrame")
            ?? throw new ArgumentException("Pass endFrame: the first frame the caption is not visible on.");
        if (startFrame < 0)
            throw new ArgumentException($"startFrame must be 0 or later; got {startFrame}.");
        if (endFrame < startFrame + SmartCaptionLayoutLibrary.MinimumClipFrames)
            throw new ArgumentException($"endFrame must be at least {SmartCaptionLayoutLibrary.MinimumClipFrames} frames "
                + $"after startFrame; got startFrame {startFrame} and endFrame {endFrame}.");

        var result = operation switch
        {
            "cinematicSubtitle" => SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(document,
                ReadSmartCaptionString(arguments, "primaryText")
                    ?? throw new ArgumentException("cinematicSubtitle needs primaryText: the line the viewer reads first."),
                ReadSmartCaptionString(arguments, "secondaryText"), startFrame, endFrame,
                ReadSmartCaptionNumber(arguments, "safeMarginFrac", SmartCaptionLayoutLibrary.DefaultSafeMarginFraction),
                ReadSmartCaptionFlag(arguments, "includeBackdropBar", true)),
            "subjectCallout" => SmartCaptionLayoutLibrary.ApplySubjectAvoidingCallout(document,
                RequiredSubjectLayerId(document, arguments), ReadSmartCaptionString(arguments, "captionText")
                    ?? throw new ArgumentException("subjectCallout needs captionText: the annotation to typeset."),
                startFrame, endFrame,
                ReadSmartCaptionNumber(arguments, "paddingPx", SmartCaptionLayoutLibrary.DefaultCalloutPadding)),
            "topTicker" => SmartCaptionLayoutLibrary.ApplyTopTickerBanner(document,
                ReadSmartCaptionString(arguments, "tickerText")
                    ?? throw new ArgumentException("topTicker needs tickerText: the copy to scroll."),
                startFrame, endFrame,
                ReadSmartCaptionNumber(arguments, "barHeightPx", SmartCaptionLayoutLibrary.DefaultTickerBarHeight),
                ReadSmartCaptionColor(arguments, "barColor")),
            _ => SmartCaptionLayoutLibrary.ApplyWordHighlightCaptions(document,
                RequiredWords(arguments), startFrame, endFrame, ReadSmartCaptionColor(arguments, "highlightColor")),
        };
        if (result is null)
            throw new ArgumentException($"The {operation} caption was refused and nothing was written: copy must be non-blank "
                + $"and short enough ({SmartCaptionLayoutLibrary.MaxTextLength} characters for a subtitle or callout, "
                + $"{SmartCaptionLayoutLibrary.MaxTickerLength} for a ticker, {SmartCaptionLayoutLibrary.MaxWords} words for a "
                + $"karaoke line), a window must start at 0 or later and hold at least "
                + $"{SmartCaptionLayoutLibrary.MinimumClipFrames} frames inside {ProjectTimeline.MaxFrames} frames, subjectCallout "
                + "needs an existing subject layer with a free column beside it, and the canvas has to hold the layers inside "
                + "the document pixel and layer budgets.");

        var timeline = document.Snapshot.Manifest.Timeline;
        var summary = new JsonObject
        {
            ["tool"] = SmartCaptionToolName,
            ["effect"] = result.Effect,
            ["layerCount"] = result.LayerCount,
            ["keyframeCount"] = result.KeyframeCount,
            ["firstFrame"] = result.StartFrame,
            ["lastFrame"] = result.EndFrame - 1,
            ["window"] = new JsonObject
            {
                ["startFrame"] = result.StartFrame,
                ["endFrame"] = result.EndFrame,
                ["frames"] = result.FrameCount,
            },
            ["bounds"] = CaptionBounds(result.Bounds),
            ["timeline"] = new JsonObject
            {
                ["durationFrames"] = timeline?.DurationFrames ?? 0,
                ["framesPerSecond"] = timeline?.FramesPerSecond ?? 0,
                ["loop"] = timeline?.Loop ?? false,
            },
            ["layerIds"] = new JsonArray(result.LayerIds
                .Select(id => (JsonNode?)JsonValue.Create(ProjectValidator.Uuid(id))).ToArray()),
            ["note"] = "Clipped strictly inside the window and published as one Undo. Every layer stays editable text or a "
                + "shape. Save the project to keep it.",
        };
        if (result.Side is { } side) summary["side"] = side.ToString().ToLowerInvariant();
        if (result.SubjectBounds is { } subject)
        {
            summary["subjectBounds"] = CaptionBounds(subject);
            summary["note"] = "The annotation was placed in the free column beside the subject at the window's first frame; "
                + "it never covers the subject's own box. Clipped strictly inside the window and published as one Undo. "
                + "Save the project to keep it.";
        }
        return summary;
    }

    /// <summary>One box in the shape the tool reports: document pixels with a top-left origin.</summary>
    private static JsonObject CaptionBounds(CaptionBox box) => new()
    {
        ["x"] = Math.Round(box.X, 4),
        ["y"] = Math.Round(box.Y, 4),
        ["width"] = Math.Round(box.Width, 4),
        ["height"] = Math.Round(box.Height, 4),
    };

    /// <summary>Reads the subject layer a callout avoids, refusing a missing, malformed or unknown id by name.</summary>
    private static Guid RequiredSubjectLayerId(EditorDocument document, JsonObject arguments)
    {
        string text = ReadSmartCaptionString(arguments, "subjectLayerId")
            ?? throw new ArgumentException("subjectCallout needs subjectLayerId: the layer the callout avoids.");
        if (!Guid.TryParse(text, out var id))
            throw new ArgumentException($"'{text}' is not a layer UUID. Read it from get_project_state.");
        if (!document.Snapshot.Manifest.Layers.Any(layer => layer.Id == id))
            throw new ArgumentException($"No layer with id {text}. Read the layer list from get_project_state.");
        return id;
    }

    /// <summary>Reads the karaoke words, refusing a missing list, an empty entry or a word that is not a string.</summary>
    private static IReadOnlyList<string> RequiredWords(JsonObject arguments)
    {
        if (arguments["words"] is not JsonArray nodes || nodes.Count == 0)
            throw new ArgumentException("wordHighlight needs words: an array of the words in reading order.");
        if (nodes.Count > SmartCaptionLayoutLibrary.MaxWords)
            throw new ArgumentException($"wordHighlight accepts at most {SmartCaptionLayoutLibrary.MaxWords} words; got "
                + $"{nodes.Count}.");
        var words = new List<string>(nodes.Count);
        foreach (var node in nodes)
        {
            if (node is not JsonValue value || !value.TryGetValue(out string? word) || string.IsNullOrWhiteSpace(word))
                throw new ArgumentException("Every entry in words must be a non-blank string.");
            words.Add(word);
        }
        return words;
    }

    private static JsonObject SmartCaptionTextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    /// <summary>The schema every caption ink is described with: three or four channels in 0-1.</summary>
    private static JsonObject SmartCaptionInkField(string description) => new()
    {
        ["type"] = "array",
        ["minItems"] = 3,
        ["maxItems"] = 4,
        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
        ["description"] = description,
    };

    private static string? ReadSmartCaptionString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static int? ReadSmartCaptionInteger(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out int number)) return number;
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadSmartCaptionNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadSmartCaptionFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    /// <summary>Reads an optional [red, green, blue(, alpha)] ink; anything unreadable becomes null.</summary>
    private static ColorRgba? ReadSmartCaptionColor(JsonObject arguments, string name)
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
