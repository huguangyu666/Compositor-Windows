using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_kinetic_title_v2</c> tool: the four Wave 2 high-burn titles of
/// <see cref="KineticTitleWave2Library"/> behind one MCP surface, so an agent can lay a
/// character-by-character typewriter, a hacker scramble that decodes into the real line, an RGB-split
/// glitch headline, or an elastic word-by-word build onto a saved project without writing pixels.
/// <para>
/// Like <c>editor_credits_endcard</c> and <c>editor_motion_shape</c>, this is a local library call
/// rather than a live-editor command: it acts on the document the package tools already have open and
/// never needs the app running. The tool body is pure argument handling and dispatch — it never
/// touches the file system — which is what lets the host keep the same load, apply, validate,
/// digest-guarded-save sequence the other local tools use. Every call publishes exactly one undoable
/// step, and every layer it creates is clipped strictly inside the requested window, so no frame
/// before or after the title changes and nothing bleeds into a neighboring shot.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the finishing surface is grouped under,
/// the same way <see cref="CreditsEndCardTools"/> and <see cref="MotionShapeTools"/> do. Registering
/// it takes two edits in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.KineticTitleV2Tools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsKineticTitleV2Tool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallKineticTitleV2Async(document, arguments);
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
    public const string KineticTitleV2ToolName = "editor_kinetic_title_v2";

    /// <summary>Every effect this tool answers for, in the order the schema lists them.</summary>
    private static readonly string[] Effects =
    [
        KineticTitleWave2Library.TypewriterEffect,
        KineticTitleWave2Library.ScrambleEffect,
        KineticTitleWave2Library.GlitchEffect,
        KineticTitleWave2Library.WordPopEffect,
    ];

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> KineticTitleV2Tools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = KineticTitleV2ToolName,
            ["description"] = "Author one high-burn kinetic title on the open project in one atomic manifest write and "
                + "one Undo, from ordinary editable text layers. typewriter types the line out one character at a time "
                + "and, unless showCursor is false, walks a block caret along the typing and keeps it blinking to the end "
                + "of the window. scramble decodes the line like a damaged signal: decodeFrames frames of seeded garbage "
                + "that locks one more real character each frame, then holdFrames of the readable copy; its garbage is drawn "
                + "from the line's own characters, so the width never jumps. glitch splits the headline into a red and a "
                + "cyan ghost either side of the solid title, all three snapping to a seeded jitter cadence with the ghosts "
                + "flickering. wordPop builds a sentence one word at a time, each word popping in from a shrunken, "
                + "transparent pose through an overshoot and a rebound, with the last word in the accent color. "
                + "Every layer is clipped strictly inside [startFrame, endFrame) with the editor's own clip operation: no "
                + "frame before or after the window changes, and every authored key lands inside its own clip, so nothing "
                + "bleeds into a neighboring shot. The document's frame rate and existing clip length are kept and the "
                + "timeline only grows when the window needs more frames. Refused with nothing written for blank or "
                + "over-long copy, a window that cannot hold a clip, a non-positive frame spacing, or a document without "
                + "room for the layers. Call get_project_state afterwards: layers, tracks and keyframes change.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["effect"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(Effects.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "typewriter: typed characters behind a blinking caret. scramble: garbage that "
                            + "decodes into the line. glitch: an RGB-split jittering headline. wordPop: an elastic "
                            + "word-by-word sentence build.",
                    },
                    ["text"] = Field("string", "The copy to typeset, 1 to " + KineticTitleWave2Library.MaxTextLength
                        + " characters; runs of whitespace fold to single spaces. wordPop also accepts at most "
                        + KineticTitleWave2Library.MaxWords + " words."),
                    ["startFrame"] = Field("integer", "First frame the title is visible on, inclusive; 0 or later."),
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["description"] = "typewriter and glitch: first frame the title is not visible on, exclusive; at "
                            + "least " + KineticTitleWave2Library.MinimumClipFrames + " frames after startFrame. Ignored by "
                            + "scramble and wordPop, which derive their window from their own frame counts.",
                    },
                    ["yFrac"] = Field("number", "typewriter: vertical center of the line as a fraction of the canvas "
                        + "height, 0.02 through 0.98; defaults to 0.5."),
                    ["showCursor"] = Field("boolean", "typewriter: whether a blinking block caret follows the typing; "
                        + "defaults to true."),
                    ["decodeFrames"] = Field("integer", "scramble: how many frames the decoding takes, 2 through 240; "
                        + "defaults to 18."),
                    ["holdFrames"] = Field("integer", "scramble: how long the decoded line then holds, 1 through 6000; "
                        + "defaults to 30."),
                    ["jitterPx"] = Field("number", "glitch: largest horizontal offset of the headline, 0.5 through "
                        + KineticTitleWave2Library.MaxJitterPixels + " document pixels; defaults to 8."),
                    ["framesPerWord"] = Field("integer", "wordPop: frames between one word's arrival and the next, 1 "
                        + "through 240; defaults to 8."),
                    ["seed"] = Field("integer", "scramble and glitch: seed of the garbage and the jitter cadence, 0 or "
                        + "later; the same seed always re-authors the same frames. Defaults to 42."),
                    ["color"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["minItems"] = 3,
                        ["maxItems"] = 4,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "typewriter and scramble: [red, green, blue(, alpha)] ink in 0-1. Omitted keeps "
                            + "the preset's own ink (warm white for typewriter, phosphor green for scramble).",
                    },
                    ["accentColor"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["minItems"] = 3,
                        ["maxItems"] = 4,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "wordPop: [red, green, blue(, alpha)] ink of the final word. Omitted keeps the "
                            + "default warm amber.",
                    },
                },
                ["required"] = new JsonArray("effect", "text"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsKineticTitleV2Tool(string name) => name == KineticTitleV2ToolName;

    /// <summary>
    /// Applies one title to <paramref name="document"/> and answers with the MCP result envelope. It
    /// edits the in-memory document only: the caller validates and saves the snapshot, which is what
    /// keeps this file free of file-system state. Throws <see cref="ArgumentException"/> — which the
    /// server reports as <c>-32602 Invalid params</c> — for a malformed effect or a request the library
    /// refuses, so a client learns what to fix.
    /// </summary>
    public static Task<JsonObject> CallKineticTitleV2Async(EditorDocument document, JsonObject arguments) =>
        Task.FromResult(KineticTitleV2TextResult(ApplyKineticTitleV2(document, arguments).ToJsonString()));

    /// <summary>
    /// The tool body: validates the arguments, dispatches to <see cref="KineticTitleWave2Library"/> and
    /// describes what was written. It edits only the in-memory document; the caller owns validating and
    /// saving the snapshot the same way the other local tools do.
    /// </summary>
    /// <exception cref="ArgumentException">The effect is unknown or the request cannot be authored.</exception>
    public static JsonObject ApplyKineticTitleV2(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string effect = ReadKineticTitleString(arguments, "effect")
            ?? throw new ArgumentException("Pass an effect: " + string.Join(", ", Effects) + ".");
        if (!Effects.Contains(effect, StringComparer.Ordinal))
            throw new ArgumentException($"'{effect}' is not a title effect; use " + string.Join(", ", Effects) + ".");
        string text = ReadKineticTitleString(arguments, "text")
            ?? throw new ArgumentException("Pass text: the copy the title typesets.");

        int startFrame = ReadKineticTitleInteger(arguments, "startFrame", 0);
        if (startFrame < 0)
            throw new ArgumentException($"startFrame must be 0 or later; got {startFrame}.");
        int seed = ReadKineticTitleInteger(arguments, "seed", 42);

        var result = effect switch
        {
            KineticTitleWave2Library.TypewriterEffect => KineticTitleWave2Library.ApplyTypewriterTitle(document, text,
                startFrame, RequiredEndFrame(arguments, startFrame, effect),
                ReadKineticTitleNumber(arguments, "yFrac", .5), ReadKineticTitleFlag(arguments, "showCursor", true),
                ReadKineticTitleColor(arguments, "color")),
            KineticTitleWave2Library.ScrambleEffect => KineticTitleWave2Library.ApplyScrambleDecodeTitle(document, text,
                startFrame, ReadKineticTitleInteger(arguments, "decodeFrames", 18),
                ReadKineticTitleInteger(arguments, "holdFrames", 30), seed, ReadKineticTitleColor(arguments, "color")),
            KineticTitleWave2Library.GlitchEffect => KineticTitleWave2Library.ApplyGlitchJitterHeadline(document, text,
                startFrame, RequiredEndFrame(arguments, startFrame, effect),
                ReadKineticTitleNumber(arguments, "jitterPx", 8), seed),
            _ => KineticTitleWave2Library.ApplyWordByWordPop(document, text, startFrame,
                ReadKineticTitleInteger(arguments, "framesPerWord", 8), ReadKineticTitleColor(arguments, "accentColor")),
        };
        if (result is null)
            throw new ArgumentException($"The {effect} title was refused and nothing was written: copy must be 1 to "
                + $"{KineticTitleWave2Library.MaxTextLength} characters, a typewriter or glitch window must start at 0 or "
                + $"later and hold at least {KineticTitleWave2Library.MinimumClipFrames} frames inside "
                + $"{ProjectTimeline.MaxFrames} frames, scramble needs decodeFrames of at least 2 and holdFrames of at "
                + "least 1, wordPop needs at least 1 frame per word and at most "
                + $"{KineticTitleWave2Library.MaxWords} words, and the canvas has to hold the layers inside the document "
                + "pixel and layer budgets.");

        var timeline = document.Snapshot.Manifest.Timeline;
        return new JsonObject
        {
            ["tool"] = KineticTitleV2ToolName,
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
            ["timeline"] = new JsonObject
            {
                ["durationFrames"] = timeline?.DurationFrames ?? 0,
                ["framesPerSecond"] = timeline?.FramesPerSecond ?? 0,
                ["loop"] = timeline?.Loop ?? false,
            },
            ["layerIds"] = new JsonArray(result.LayerIds
                .Select(id => (JsonNode?)JsonValue.Create(ProjectValidator.Uuid(id))).ToArray()),
            ["note"] = "Clipped strictly inside the window and published as one Undo. Every layer stays editable text "
                + "or a caret shape. Save the project to keep it.",
        };
    }

    /// <summary>Reads the exclusive end of the window both windowed effects need, refusing a missing one by name.</summary>
    private static int RequiredEndFrame(JsonObject arguments, int startFrame, string effect)
    {
        if (arguments["endFrame"] is null)
            throw new ArgumentException($"{effect} needs endFrame: the first frame the title is not visible on.");
        int endFrame = ReadKineticTitleInteger(arguments, "endFrame", 0);
        if (endFrame < startFrame + KineticTitleWave2Library.MinimumClipFrames)
            throw new ArgumentException($"endFrame must be at least {KineticTitleWave2Library.MinimumClipFrames} frames "
                + $"after startFrame; got startFrame {startFrame} and endFrame {endFrame}.");
        return endFrame;
    }

    private static JsonObject KineticTitleV2TextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    private static string? ReadKineticTitleString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static int ReadKineticTitleInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out int number)) return number;
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadKineticTitleNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadKineticTitleFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    /// <summary>Reads an optional [red, green, blue(, alpha)] ink; anything unreadable becomes null.</summary>
    private static ColorRgba? ReadKineticTitleColor(JsonObject arguments, string name)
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
