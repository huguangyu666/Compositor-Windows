using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_vector_badge</c> tool: the five resolution-independent anti-aliased vector badges of
/// <see cref="VectorBadgeLibrary"/> — a comic speech balloon, a lightning bolt, a neon pill label, a
/// directional arrow and a starburst seal — behind one MCP surface, so an agent can drop a sharp
/// callout onto the open document without writing pixels itself.
/// <para>
/// Like <c>editor_motion_shape</c>, this is a local library call rather than a live-editor command:
/// it acts on the document the package tools already have open, and never needs the app running. The
/// tool body is pure argument handling and dispatch — it never touches the file system — which is
/// what lets the host keep the same load, validate, digest-guarded-save sequence the other local
/// tools use. Each call publishes exactly one undoable step: pixels, the layer, its clip and every
/// key arrive together, the layer is clipped strictly inside <c>[startFrame, endFrame)</c>, and the
/// badge is rendered from its distance field at whatever resolution the canvas asks for, so the
/// same call is crisp on a thumbnail and on a 4K frame.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the vector-badge surface is grouped
/// under, the same way <see cref="EditorTools"/>.MotionShapeTools does. Registering it takes two
/// edits in <c>Program.cs</c>, and the apply-then-save sequence below is the whole contract — the
/// library validates its own arguments, so the host only has to load, apply, validate and save
/// through the digest guard the other package tools already use:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.VectorBadgeTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsVectorBadgeTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallVectorBadgeAsync(document, arguments);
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
    public const string VectorBadgeToolName = "editor_vector_badge";

    private const string ComicSpeechBubble = "comicSpeechBubble";
    private const string LightningBolt = "lightningBolt";
    private const string NeonPillBadge = "neonPillBadge";
    private const string DirectionalArrow = "directionalArrow";
    private const string StarburstStamp = "starburstStamp";

    /// <summary>The five badges, in the words the schema advertises.</summary>
    private static readonly string[] VectorBadgeKinds =
        [ComicSpeechBubble, LightningBolt, NeonPillBadge, DirectionalArrow, StarburstStamp];

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> VectorBadgeTools()
    {
        yield return new JsonObject
        {
            ["name"] = VectorBadgeToolName,
            ["description"] = "Stamp one anti-aliased vector badge on the project opened with open_project, in one atomic "
                + "manifest write and one Undo. The badge is rasterized from a signed distance field, so it stays sharp at any "
                + "resolution and its outline keeps its weight: comicSpeechBubble is a rounded comic balloon with an ink "
                + "outline and a tail at its lower left; lightningBolt is a jagged high-voltage flash with a hot halo; "
                + "neonPillBadge is a dark rounded label inside a glowing neon rim; directionalArrow is a solid arrow pointing "
                + "right, for callouts; starburstStamp is a twelve-point seal for promos and sales. Center and size are "
                + "fractions of the canvas, so the same call reads the same on a thumbnail and on a 4K frame; fillColor and "
                + "strokeColor recolor the body and the outline, and each defaults to the badge's own look. The layer pops in "
                + "(it opens small, overshoots once and settles) and has collapsed and faded to nothing by its last frame, on "
                + "the clip [startFrame, endFrame). A window shorter than " + VectorBadgeLibrary.MinimumClipFrames + " frames "
                + "or past " + ProjectTimeline.MaxFrames + " frames, a non-finite or out-of-range center, a size outside "
                + VectorBadgeLibrary.MinimumSizeFraction + "-" + VectorBadgeLibrary.MaximumSizeFraction + ", an unknown kind or "
                + "a color outside 0-1 is refused with nothing written. The same arguments always rasterize the same pixels, "
                + "and no frame before or after the window changes, which is what keeps a badge from bleeding into a "
                + "neighboring shot. No running editor and no cloud request are needed. Call get_project_state afterwards: a "
                + "layer, its pixels, its clip and its keys were added.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["kind"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(VectorBadgeKinds
                            .Select(kind => (JsonNode?)JsonValue.Create(kind)).ToArray()),
                        ["description"] = "comicSpeechBubble, lightningBolt, neonPillBadge, directionalArrow or "
                            + "starburstStamp. The five badges differ only in silhouette and default colors.",
                    },
                    ["centerX"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["default"] = 0.5,
                        ["description"] = "Badge center as a fraction of the canvas width. 0.5 is the middle.",
                    },
                    ["centerY"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["default"] = 0.5,
                        ["description"] = "Badge center as a fraction of the canvas height. 0.5 is the middle and 0.85 "
                            + "sits near the bottom of frame.",
                    },
                    ["size"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = VectorBadgeLibrary.MinimumSizeFraction,
                        ["maximum"] = VectorBadgeLibrary.MaximumSizeFraction,
                        ["default"] = VectorBadgeLibrary.DefaultSizeFraction,
                        ["description"] = "Badge diameter as a fraction of the shorter canvas side. "
                            + VectorBadgeLibrary.DefaultSizeFraction + " is a third of the frame height; the shape is "
                            + "re-rendered from its distance field at whatever resolution this works out to.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "First visible frame, inclusive. Defaults to 0.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = VectorBadgeLibrary.MinimumClipFrames,
                        ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "Frame the badge ends before, exclusive, so the clip is [startFrame, endFrame) "
                            + "and must hold at least " + VectorBadgeLibrary.MinimumClipFrames + " frames. Defaults to "
                            + "startFrame + 24, one second at 24 fps.",
                    },
                    ["durationFrames"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = VectorBadgeLibrary.MinimumClipFrames,
                        ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "Clip length used when endFrame is omitted. Defaults to 24 frames.",
                    },
                    ["fillColor"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 3, ["maxItems"] = 4,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "Optional straight sRGB body color as [red, green, blue] or "
                            + "[red, green, blue, alpha] in 0-1. Defaults per badge: balloon white, bolt yellow, neon "
                            + "slate, arrow crimson red, seal amber. Alpha under 1 keeps the body see-through.",
                    },
                    ["strokeColor"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 3, ["maxItems"] = 4,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "Optional straight sRGB outline color as [red, green, blue] or "
                            + "[red, green, blue, alpha] in 0-1. Defaults per badge: ink for the balloon and the arrow, "
                            + "deep violet for the bolt, neon cyan for the pill and crimson for the seal.",
                    },
                },
                ["required"] = new JsonArray("kind"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsVectorBadgeTool(string name) => name == VectorBadgeToolName;

    /// <summary>
    /// Applies one badge to <paramref name="document"/> and answers with the MCP result envelope. It
    /// edits the in-memory document only: the caller validates and saves the snapshot, which is what
    /// keeps this file free of file-system state. Throws <see cref="ArgumentException"/> — which the
    /// server reports as <c>-32602 Invalid params</c> — for an unknown kind or a window that cannot
    /// be animated, so a client learns what to fix.
    /// </summary>
    public static Task<JsonObject> CallVectorBadgeAsync(EditorDocument document, JsonObject arguments) =>
        Task.FromResult(VectorBadgeTextResult(ApplyVectorBadge(document, arguments).ToJsonString()));

    /// <summary>
    /// The tool body: validates the arguments, dispatches to <see cref="VectorBadgeLibrary"/> and
    /// describes what was written. It edits only the in-memory document; the caller owns validating
    /// and saving the snapshot the same way the other local tools do.
    /// </summary>
    /// <exception cref="ArgumentException">The kind is unknown or the request cannot be rendered.</exception>
    public static JsonObject ApplyVectorBadge(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string kindText = ReadVectorBadgeString(arguments, "kind") ?? throw new ArgumentException("Pass a kind: "
            + string.Join(", ", VectorBadgeKinds) + ".");
        if (!VectorBadgeKinds.Contains(kindText, StringComparer.Ordinal))
            throw new ArgumentException($"'{kindText}' is not a vector badge; use " + string.Join(", ", VectorBadgeKinds) + ".");
        var kind = VectorBadgeKindOf(kindText);

        int startFrame = ReadVectorBadgeInteger(arguments, "startFrame", 0);
        int duration = ReadVectorBadgeInteger(arguments, "durationFrames", DefaultVectorBadgeFrames);
        int? requestedEnd = arguments["endFrame"] is null ? null : ReadVectorBadgeInteger(arguments, "endFrame", 0);
        if (requestedEnd is null && duration < VectorBadgeLibrary.MinimumClipFrames)
            throw new ArgumentException($"durationFrames must be at least {VectorBadgeLibrary.MinimumClipFrames}.");
        long stop = requestedEnd ?? (long)startFrame + duration;
        if (startFrame < 0 || stop > ProjectTimeline.MaxFrames
            || stop < startFrame + (long)VectorBadgeLibrary.MinimumClipFrames)
        {
            throw new ArgumentException($"The window [{startFrame}, {stop}) cannot be animated: it must start at 0 or "
                + $"later, hold at least {VectorBadgeLibrary.MinimumClipFrames} frames, and end inside "
                + $"{ProjectTimeline.MaxFrames} frames. Supply startFrame plus endFrame, or startFrame plus durationFrames.");
        }
        int endFrame = (int)stop;

        double centerX = ReadVectorBadgeNumber(arguments, "centerX", 0.5);
        double centerY = ReadVectorBadgeNumber(arguments, "centerY", 0.5);
        double size = ReadVectorBadgeNumber(arguments, "size", VectorBadgeLibrary.DefaultSizeFraction);
        var fill = ReadVectorBadgeColor(arguments, "fillColor");
        var stroke = ReadVectorBadgeColor(arguments, "strokeColor");
        var layer = VectorBadgeLibrary.ApplyBadge(document, kind, centerX, centerY, size, startFrame, endFrame,
            fill, stroke);
        if (layer is null)
            throw new ArgumentException($"The {kindText} was refused and nothing was written: the center, the size and the "
                + $"window must be inside their advertised ranges, and the canvas has to hold the generated surface inside "
                + "the document pixel and layer budgets.");

        var properties = VectorBadgeAnimatedProperties(kind);
        var track = document.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layer.Id);
        var surface = document.Snapshot.Images.GetValueOrDefault(layer.Id);
        return new JsonObject
        {
            ["tool"] = VectorBadgeToolName,
            ["kind"] = kindText,
            ["layerId"] = ProjectValidator.Uuid(layer.Id),
            ["layerName"] = layer.Name,
            ["window"] = new JsonObject
            {
                ["startFrame"] = startFrame,
                ["endFrame"] = endFrame,
                ["frames"] = endFrame - startFrame,
            },
            ["surface"] = new JsonObject
            {
                ["width"] = surface?.Width ?? 0,
                ["height"] = surface?.Height ?? 0,
                ["pixels"] = surface?.PixelCount ?? 0,
            },
            ["properties"] = new JsonArray(properties
                .Select(property => (JsonNode?)JsonValue.Create(VectorBadgePropertyName(property))).ToArray()),
            ["keyframeCount"] = track is null ? 0 : properties.Sum(property => track.Keys(property).Count),
            ["note"] = "Anti-aliased from a distance field, clipped strictly inside the window and published as one "
                + "Undo. Save the project to keep it.",
        };
    }

    /// <summary>Clip length the tool uses when the caller supplies no window.</summary>
    private const int DefaultVectorBadgeFrames = 24;

    /// <summary>The properties each badge animates, in the reply's spelling.</summary>
    private static AnimationProperty[] VectorBadgeAnimatedProperties(VectorBadgeKind kind) => kind switch
    {
        // The arrow also travels, so its entrance reads as a fly-in rather than only as a swell.
        VectorBadgeKind.DirectionalArrow =>
            [AnimationProperty.ScaleX, AnimationProperty.ScaleY, AnimationProperty.PositionX, AnimationProperty.Opacity],
        VectorBadgeKind.LightningBolt or VectorBadgeKind.StarburstStamp =>
            [AnimationProperty.ScaleX, AnimationProperty.ScaleY, AnimationProperty.Rotation, AnimationProperty.Opacity],
        _ => [AnimationProperty.ScaleX, AnimationProperty.ScaleY, AnimationProperty.Opacity],
    };

    /// <summary>The tool's name for an animated property, matching editor_timeline's values object.</summary>
    private static string VectorBadgePropertyName(AnimationProperty property) => property switch
    {
        AnimationProperty.PositionX => "positionX",
        AnimationProperty.PositionY => "positionY",
        AnimationProperty.ScaleX => "scaleX",
        AnimationProperty.ScaleY => "scaleY",
        AnimationProperty.Rotation => "rotation",
        AnimationProperty.Opacity => "opacity",
        _ => property.ToString(),
    };

    /// <summary>The badge an advertised name asks for.</summary>
    private static VectorBadgeKind VectorBadgeKindOf(string text) => text switch
    {
        LightningBolt => VectorBadgeKind.LightningBolt,
        NeonPillBadge => VectorBadgeKind.NeonPillBadge,
        DirectionalArrow => VectorBadgeKind.DirectionalArrow,
        StarburstStamp => VectorBadgeKind.StarburstStamp,
        _ => VectorBadgeKind.ComicSpeechBubble,
    };

    private static JsonObject VectorBadgeTextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    private static string? ReadVectorBadgeString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static double ReadVectorBadgeNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static int ReadVectorBadgeInteger(JsonObject arguments, string name, int fallback)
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
    /// An optional straight sRGB color as <c>[red, green, blue]</c> or <c>[red, green, blue, alpha]</c>.
    /// The library refuses a color outside 0–1, so every channel is checked here to tell the client
    /// which field to fix instead of reporting a refusal with no reason.
    /// </summary>
    private static ColorRgba? ReadVectorBadgeColor(JsonObject arguments, string name)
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
