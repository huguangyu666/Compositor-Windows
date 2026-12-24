using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_thumbnail_poster</c> tool: the four high-click thumbnail and poster templates of
/// <see cref="ThumbnailPosterLibrary"/> — an impact headline cover, a left-versus-right showdown, a minimal
/// magazine cover and a neon warning frame — behind one MCP surface, so an agent can typeset a cover for the
/// open project without drawing or placing a single layer by hand.
/// <para>
/// Like <c>editor_vector_badge</c> and <c>editor_motion_shape</c>, this is a local library call rather than a
/// live-editor command: it acts on the document the package tools already have open, and never needs the app
/// running. The tool body is pure argument handling and dispatch — it never touches the file system — which is
/// what lets the host keep the same load, validate, digest-guarded-save sequence the other local tools use.
/// Each call publishes exactly one undoable step: every layer, its clip and all of its keys arrive together,
/// each layer is clipped strictly inside <c>[startFrame, endFrame)</c>, and every size is a fraction of the
/// canvas, so the same arguments typeset the same cover on a thumbnail, a 1080p frame or a Story.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the poster surface is grouped under, the same way
/// <see cref="EditorTools"/>.VectorBadge does. Registering it takes two edits in <c>Program.cs</c>, and the
/// apply-then-save sequence below is the whole contract — the library validates its own arguments, so the host
/// only has to load, apply, validate and save through the digest guard the other package tools already use:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.ThumbnailPosterTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsThumbnailPosterTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallThumbnailPosterAsync(document, arguments);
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
    public const string ThumbnailPosterToolName = "editor_thumbnail_poster";

    private const string ImpactBoldCover = "impactBoldCover";
    private const string ShowdownVsCover = "showdownVsCover";
    private const string MagazineEditorialCover = "magazineEditorialCover";
    private const string NeonShockFrameCover = "neonShockFrameCover";

    /// <summary>The four templates, in the words the schema advertises.</summary>
    private static readonly string[] ThumbnailPosterTemplates =
        [ImpactBoldCover, ShowdownVsCover, MagazineEditorialCover, NeonShockFrameCover];

    /// <summary>Clip length the tool uses when the caller supplies no window: three seconds at 24 fps.</summary>
    private const int DefaultThumbnailPosterFrames = 72;

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> ThumbnailPosterTools()
    {
        yield return new JsonObject
        {
            ["name"] = ThumbnailPosterToolName,
            ["description"] = "Typeset one click-bait thumbnail or poster cover on the project opened with open_project, in one "
                + "atomic manifest write and one Undo. Four templates, each a group of ordinary editable text, shape and "
                + "adjustment layers: impactBoldCover is an enormous Impact headline over an accent bar with an optional kicker "
                + "above it and an ink outline that keeps the word readable on any picture; showdownVsCover is a red wash and a "
                + "blue wash flanking a centered VS badge, with one label typeset on each side, for reaction and comparison "
                + "videos; magazineEditorialCover is a paper band carrying a widely tracked serif masthead with a hairline rule "
                + "and an issue tag, plus the cover line on a paper panel at the foot of the frame; neonShockFrameCover boxes the "
                + "frame in four neon bars with a badge pill under the top one and the title outlined in the same neon. Every "
                + "margin, type size, rule and bar is a fraction of the shorter canvas side and every line of copy is measured "
                + "and wrapped or shrunk until it fits, so the same call reads the same on a 320x180 thumbnail, a 1280x720 "
                + "frame and a 1080x1920 Story. Colors are optional and per template: accentColor for the impact bar, "
                + "leftColor and rightColor for the showdown washes, frameColor for the neon frame and outline. The cover holds "
                + "its window [startFrame, endFrame) with a short fade at each end and an entrance pop on the primary line. A "
                + "blank or over-long line, an unknown template, a window shorter than " + ThumbnailPosterLibrary.MinimumClipFrames
                + " frames or past " + ProjectTimeline.MaxFrames + " frames, a canvas too small for the template, or a color "
                + "outside 0-1 is refused with nothing written. The same arguments always typeset the same layout, and no frame "
                + "before or after the window changes. No running editor and no cloud request are needed. Call get_project_state "
                + "afterwards: the layers, their clips and their keys were added.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["template"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(ThumbnailPosterTemplates
                            .Select(template => (JsonNode?)JsonValue.Create(template)).ToArray()),
                        ["description"] = "impactBoldCover, showdownVsCover, magazineEditorialCover or neonShockFrameCover. "
                            + "Each template reads its own copy fields and ignores the others.",
                    },
                    ["headline"] = new JsonObject
                    {
                        ["type"] = "string", ["maxLength"] = ThumbnailPosterLibrary.MaxTextLength,
                        ["description"] = "impactBoldCover: the loud line over the accent bar. Required for that template; "
                            + "wrapped onto up to three lines (four in portrait) and shrunk until it fits the margins.",
                    },
                    ["subHeadline"] = new JsonObject
                    {
                        ["type"] = "string", ["maxLength"] = ThumbnailPosterLibrary.MaxTextLength,
                        ["description"] = "impactBoldCover: optional quieter kicker above the headline. Omit or pass blanks "
                            + "to leave it out.",
                    },
                    ["leftLabel"] = new JsonObject
                    {
                        ["type"] = "string", ["maxLength"] = ThumbnailPosterLibrary.MaxTextLength,
                        ["description"] = "showdownVsCover: the contender on the left of the seam. Required for that template.",
                    },
                    ["rightLabel"] = new JsonObject
                    {
                        ["type"] = "string", ["maxLength"] = ThumbnailPosterLibrary.MaxTextLength,
                        ["description"] = "showdownVsCover: the contender on the right of the seam. Required for that template.",
                    },
                    ["masthead"] = new JsonObject
                    {
                        ["type"] = "string", ["maxLength"] = ThumbnailPosterLibrary.MaxTextLength,
                        ["description"] = "magazineEditorialCover: the magazine name across the top. Required for that template.",
                    },
                    ["issueTag"] = new JsonObject
                    {
                        ["type"] = "string", ["maxLength"] = ThumbnailPosterLibrary.MaxTextLength,
                        ["description"] = "magazineEditorialCover: the date, issue or price line under the hairline rule. "
                            + "Required for that template.",
                    },
                    ["featureTitle"] = new JsonObject
                    {
                        ["type"] = "string", ["maxLength"] = ThumbnailPosterLibrary.MaxTextLength,
                        ["description"] = "magazineEditorialCover: the cover line on the paper panel at the foot of the frame. "
                            + "Required for that template.",
                    },
                    ["badgeText"] = new JsonObject
                    {
                        ["type"] = "string", ["maxLength"] = ThumbnailPosterLibrary.MaxTextLength,
                        ["description"] = "neonShockFrameCover: the words inside the badge pill under the top bar, set in the "
                            + "frame color. Required for that template.",
                    },
                    ["titleText"] = new JsonObject
                    {
                        ["type"] = "string", ["maxLength"] = ThumbnailPosterLibrary.MaxTextLength,
                        ["description"] = "neonShockFrameCover: the title in the lower half, outlined in the frame color. "
                            + "Required for that template.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "First visible frame, inclusive. Defaults to 0.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = ThumbnailPosterLibrary.MinimumClipFrames,
                        ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "Frame the cover ends before, exclusive, so the clip is [startFrame, endFrame) and "
                            + "must hold at least " + ThumbnailPosterLibrary.MinimumClipFrames + " frames. Defaults to "
                            + "startFrame + durationFrames.",
                    },
                    ["durationFrames"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = ThumbnailPosterLibrary.MinimumClipFrames,
                        ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "Clip length used when endFrame is omitted. Defaults to "
                            + DefaultThumbnailPosterFrames + " frames.",
                    },
                    ["accentColor"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 3, ["maxItems"] = 3,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "impactBoldCover: the accent bar as [red, green, blue] in 0-1. Defaults to "
                            + "thumbnail yellow. A shape layer takes its transparency from layer opacity, so there is no alpha.",
                    },
                    ["leftColor"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 3, ["maxItems"] = 3,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "showdownVsCover: the left wash as [red, green, blue] in 0-1. Defaults to hot red. The "
                            + "wash is drawn at " + (int)Math.Round(VersusWashPercent) + " percent opacity so the shot reads through it.",
                    },
                    ["rightColor"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 3, ["maxItems"] = 3,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "showdownVsCover: the right wash as [red, green, blue] in 0-1. Defaults to cobalt blue.",
                    },
                    ["frameColor"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 3, ["maxItems"] = 3,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "neonShockFrameCover: the four bars, the badge's type and the title's outline as "
                            + "[red, green, blue] in 0-1. Defaults to electric cyan.",
                    },
                },
                ["required"] = new JsonArray("template"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsThumbnailPosterTool(string name) => name == ThumbnailPosterToolName;

    /// <summary>
    /// Applies one cover to <paramref name="document"/> and answers with the MCP result envelope. It edits the
    /// in-memory document only: the caller validates and saves the snapshot, which is what keeps this file free
    /// of file-system state. Throws <see cref="ArgumentException"/> — which the server reports as
    /// <c>-32602 Invalid params</c> — for an unknown template, missing copy or a window that cannot be animated,
    /// so a client learns what to fix.
    /// </summary>
    public static Task<JsonObject> CallThumbnailPosterAsync(EditorDocument document, JsonObject arguments) =>
        Task.FromResult(ThumbnailPosterTextResult(ApplyThumbnailPoster(document, arguments).ToJsonString()));

    /// <summary>
    /// The tool body: validates the arguments, dispatches to <see cref="ThumbnailPosterLibrary"/> and describes
    /// what was written. It edits only the in-memory document; the caller owns validating and saving the
    /// snapshot the same way the other local tools do.
    /// </summary>
    /// <exception cref="ArgumentException">The template is unknown, its copy is missing or the request cannot be typeset.</exception>
    public static JsonObject ApplyThumbnailPoster(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string templateText = ReadThumbnailPosterString(arguments, "template") ?? throw new ArgumentException(
            "Pass a template: " + string.Join(", ", ThumbnailPosterTemplates) + ".");
        if (!ThumbnailPosterTemplates.Contains(templateText, StringComparer.Ordinal))
            throw new ArgumentException($"'{templateText}' is not a thumbnail template; use "
                + string.Join(", ", ThumbnailPosterTemplates) + ".");
        if (!ThumbnailPosterLibrary.TryParseTemplate(templateText, out var template))
            throw new ArgumentException($"'{templateText}' is not a thumbnail template.");

        int startFrame = ReadThumbnailPosterInteger(arguments, "startFrame", 0);
        int duration = ReadThumbnailPosterInteger(arguments, "durationFrames", DefaultThumbnailPosterFrames);
        int? requestedEnd = arguments["endFrame"] is null ? null : ReadThumbnailPosterInteger(arguments, "endFrame", 0);
        if (requestedEnd is null && duration < ThumbnailPosterLibrary.MinimumClipFrames)
            throw new ArgumentException($"durationFrames must be at least {ThumbnailPosterLibrary.MinimumClipFrames}.");
        long stop = requestedEnd ?? (long)startFrame + duration;
        if (startFrame < 0 || stop > ProjectTimeline.MaxFrames
            || stop < startFrame + (long)ThumbnailPosterLibrary.MinimumClipFrames)
        {
            throw new ArgumentException($"The window [{startFrame}, {stop}) cannot be animated: it must start at 0 or "
                + $"later, hold at least {ThumbnailPosterLibrary.MinimumClipFrames} frames, and end inside "
                + $"{ProjectTimeline.MaxFrames} frames. Supply startFrame plus endFrame, or startFrame plus durationFrames.");
        }
        int endFrame = (int)stop;

        var result = template switch
        {
            ThumbnailPosterTemplate.ImpactBoldCover => ThumbnailPosterLibrary.ApplyImpactBoldCover(document,
                RequiredThumbnailPosterCopy(arguments, "headline", ImpactBoldCover),
                ReadThumbnailPosterString(arguments, "subHeadline"), startFrame, endFrame,
                ReadThumbnailPosterColor(arguments, "accentColor")),
            ThumbnailPosterTemplate.ShowdownVsCover => ThumbnailPosterLibrary.ApplyShowdownVsCover(document,
                RequiredThumbnailPosterCopy(arguments, "leftLabel", ShowdownVsCover),
                RequiredThumbnailPosterCopy(arguments, "rightLabel", ShowdownVsCover), startFrame, endFrame,
                ReadThumbnailPosterColor(arguments, "leftColor"), ReadThumbnailPosterColor(arguments, "rightColor")),
            ThumbnailPosterTemplate.MagazineEditorialCover => ThumbnailPosterLibrary.ApplyMagazineEditorialCover(document,
                RequiredThumbnailPosterCopy(arguments, "masthead", MagazineEditorialCover),
                RequiredThumbnailPosterCopy(arguments, "issueTag", MagazineEditorialCover),
                RequiredThumbnailPosterCopy(arguments, "featureTitle", MagazineEditorialCover), startFrame, endFrame),
            _ => ThumbnailPosterLibrary.ApplyNeonShockFrameCover(document,
                RequiredThumbnailPosterCopy(arguments, "badgeText", NeonShockFrameCover),
                RequiredThumbnailPosterCopy(arguments, "titleText", NeonShockFrameCover), startFrame, endFrame,
                ReadThumbnailPosterColor(arguments, "frameColor")),
        };
        if (result is null)
        {
            throw new ArgumentException($"The {templateText} was refused and nothing was written: its copy, colors and window "
                + "must be inside their advertised ranges, the canvas has to hold the template's smallest layout, and the "
                + "generated surfaces have to fit the document pixel and layer budgets.");
        }

        var layers = new JsonArray();
        foreach (var layer in result.Layers)
        {
            layers.Add(new JsonObject
            {
                ["role"] = layer.Role,
                ["id"] = ProjectValidator.Uuid(layer.Id),
                ["name"] = layer.Name,
                ["box"] = new JsonObject
                {
                    ["x"] = Round(layer.X),
                    ["y"] = Round(layer.Y),
                    ["width"] = Round(layer.Width),
                    ["height"] = Round(layer.Height),
                },
            });
        }

        return new JsonObject
        {
            ["tool"] = ThumbnailPosterToolName,
            ["template"] = result.TemplateName,
            ["window"] = new JsonObject
            {
                ["startFrame"] = result.StartFrame,
                ["endFrame"] = result.EndFrame,
                ["frames"] = result.FrameCount,
            },
            ["canvas"] = new JsonObject
            {
                ["width"] = Round(result.CanvasWidth),
                ["height"] = Round(result.CanvasHeight),
                ["aspect"] = Round(result.CanvasAspect),
            },
            ["layerCount"] = result.LayerCount,
            ["keyframeCount"] = result.KeyframeCount,
            ["layers"] = layers,
            ["activeLayerId"] = document.Snapshot.Manifest.ActiveLayerId is { } active
                ? ProjectValidator.Uuid(active)
                : null,
            ["note"] = "Editable text, shape and adjustment layers, clipped strictly inside the window and published as "
                + "one Undo. Save the project to keep it.",
        };
    }

    /// <summary>How much of each side's shot the showdown wash leaves showing, as a percentage of opacity.</summary>
    private const double VersusWashPercent = 58;

    private static double Round(double value) => Math.Round(value, 2);

    /// <summary>One required line of copy; a blank or over-long line is the caller's mistake to fix.</summary>
    private static string RequiredThumbnailPosterCopy(JsonObject arguments, string name, string template)
    {
        string? text = ReadThumbnailPosterString(arguments, name);
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException($"The {template} template needs a '{name}'.");
        if (text.Trim().Length > ThumbnailPosterLibrary.MaxTextLength)
            throw new ArgumentException($"'{name}' must be at most {ThumbnailPosterLibrary.MaxTextLength} characters.");
        return text;
    }

    private static JsonObject ThumbnailPosterTextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    private static string? ReadThumbnailPosterString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static int ReadThumbnailPosterInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 3.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && Math.Abs(number - Math.Round(number)) < 1e-9)
                return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    /// <summary>
    /// An optional straight sRGB color as <c>[red, green, blue]</c>. The library clamps a channel, but a caller
    /// that typed 255 for red asked for something the manifest cannot store, so every channel is checked here to
    /// tell the client which field to fix instead of reporting a refusal with no reason.
    /// </summary>
    private static ColorRgba? ReadThumbnailPosterColor(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is not JsonArray { Count: 3 or 4 } channels)
            throw new ArgumentException($"'{name}' must be an array of three or four numbers from 0 to 1.");
        var numbers = new double[channels.Count];
        for (int index = 0; index < channels.Count; index++)
        {
            if (channels[index] is not JsonValue value || !value.TryGetValue(out double channel) || !double.IsFinite(channel))
                throw new ArgumentException($"'{name}' channel {index} must be a finite number.");
            if (channel is < 0 or > 1)
                throw new ArgumentException($"'{name}' channel {index} must be from 0 to 1, got {channel}.");
            numbers[index] = channel;
        }
        return numbers.Length == 4
            ? new ColorRgba(numbers[0], numbers[1], numbers[2], numbers[3])
            : new ColorRgba(numbers[0], numbers[1], numbers[2]);
    }
}
