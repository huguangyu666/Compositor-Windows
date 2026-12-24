using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_film_frame</c> tool: the four high-frequency cinema framing and viewfinder overlays of
/// <see cref="VignetteAndFilmFrameLibrary"/> behind one MCP surface — the 2.39:1 scope letterbox, the
/// perforated 35 mm border, the instant-photo paper matte with its caption, and the camera REC finder HUD
/// — authored on the open document in one call each.
/// <para>
/// Like <c>editor_thumbnail_poster</c> and <c>editor_smart_crop</c>, this is a local library call rather
/// than a live-editor command: it edits the document the package tools already have open and never needs
/// the app running. Every successful call publishes exactly one undoable step, and the host keeps its
/// usual validate-and-save sequence.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the local library surfaces are grouped under.
/// Registering it takes two edits in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.FilmFrameTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe:
/// if (EditorTools.IsFilmFrameTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallFilmFrameAsync(document, arguments);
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
    public const string FilmFrameToolName = "editor_film_frame";

    /// <summary>The four looks this tool answers for, in the order the schema lists them.</summary>
    private static readonly string[] FilmFrameActions =
        ["cinema_letterbox", "film_strip_35mm", "polaroid_photo", "camera_viewfinder"];

    private const string LetterboxAction = "cinema_letterbox";
    private const string FilmStripAction = "film_strip_35mm";
    private const string PolaroidAction = "polaroid_photo";
    private const string ViewfinderAction = "camera_viewfinder";

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> FilmFrameTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = FilmFrameToolName,
            ["description"] = "Frame an open document with one of four high-frequency cinema looks, authored as ordinary editable "
                + "layers and published as exactly one Undo. Every layer is clipped strictly inside [startFrame, endFrame), so a frame "
                + "before or after the window renders exactly as it did. cinema_letterbox lays the 2.39:1 scope matte as two fully "
                + "opaque black bands that start closed over the whole frame and open onto the wide screen over openFrames frames "
                + "(targetAspect 1-4, animateOpen, openFrames 1-240), so a shot reveals its scope window instead of cutting into it, and "
                + "a canvas already at that ratio or wider is left alone with nothing written. film_strip_35mm rings the picture with a "
                + "film-base border whose inner edge carries a lighter rule and whose two columns of evenly pitched sprocket holes are "
                + "punched through to the shot (sprocketCount 2-24, frameColor as [red, green, blue] in 0-1). polaroid_photo sets the "
                + "picture on warm-white instant-print paper with the deeper bottom lip, and typesets an optional caption inside that lip "
                + "as an editable text layer (captionText, borderFrac 0.01-0.25). camera_viewfinder_hud draws four corner brackets, a "
                + "center cross, an optional red REC dot and a label beside it as editable text (labelText, showRecDot). Geometry is "
                + "solved against the canvas — band height from the scope ratio, borders as fractions of the shorter side, perforation "
                + "pitch from the hole count — so the same call reads the same on a proxy and on a delivery master. Refused with nothing "
                + "written for an impossible window, a ratio, count, border fraction or opening outside its range, blank or over-long "
                + "copy, a canvas too small for the look, a layer or pixel budget that cannot hold it, or a locked document. Call "
                + "get_project_state afterwards: the layers are added above everything else. Save the project to keep the frame.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["action"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(FilmFrameActions.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "cinema_letterbox: the 2.39:1 scope matte with its opening. film_strip_35mm: the perforated "
                            + "film border. polaroid_photo: the instant-print paper matte and its caption. camera_viewfinder: the REC "
                            + "finder HUD.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["maximum"] = ProjectTimeline.MaxFrames - 1,
                        ["description"] = "First frame the look is visible on. The clip is closed on [startFrame, endFrame), so this "
                            + "frame is inside the range.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 2, ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "Frame the look stops before, so the range holds endFrame - startFrame frames and must hold "
                            + $"at least two. Frame endFrame itself is untouched.",
                    },
                    ["targetAspect"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = VignetteAndFilmFrameLibrary.MinTargetAspect,
                        ["maximum"] = VignetteAndFilmFrameLibrary.MaxTargetAspect,
                        ["default"] = VignetteAndFilmFrameLibrary.DefaultTargetAspect,
                        ["description"] = "cinema_letterbox: the scope ratio to mask to. Defaults to 2.39, SMPTE scope; 2.35 and 1.85 "
                            + "are accepted, and a canvas already that wide or wider needs no band.",
                    },
                    ["animateOpen"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "cinema_letterbox: open the bands from a closed frame at the head of the clip and hold the "
                            + "window to the end. False writes static bands with no keys.",
                    },
                    ["openFrames"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = VignetteAndFilmFrameLibrary.MinOpenFrames,
                        ["maximum"] = VignetteAndFilmFrameLibrary.MaxOpenFrames,
                        ["default"] = VignetteAndFilmFrameLibrary.DefaultOpenFrames,
                        ["description"] = "cinema_letterbox: frames the opening takes, clamped to the clip, so a very short clip simply "
                            + "opens at once.",
                    },
                    ["sprocketCount"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = VignetteAndFilmFrameLibrary.MinSprocketCount,
                        ["maximum"] = VignetteAndFilmFrameLibrary.MaxSprocketCount,
                        ["default"] = VignetteAndFilmFrameLibrary.DefaultSprocketCount,
                        ["description"] = "film_strip_35mm: perforations down each side, evenly pitched over the canvas height.",
                    },
                    ["frameColor"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 3, ["maxItems"] = 3,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "film_strip_35mm: the film base as [red, green, blue] in 0-1. Defaults to a warm near-black. A "
                            + "layer takes its transparency from its own opacity, so there is no alpha here.",
                    },
                    ["captionText"] = Field("string", "polaroid_photo: the line written on the lip. Omit or leave blank to print the paper "
                        + $"alone. At most {VignetteAndFilmFrameLibrary.MaxCaptionLength} characters, and copy that cannot fit the lip even "
                        + "at the smallest type refuses the call."),
                    ["borderFrac"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = VignetteAndFilmFrameLibrary.MinBorderFraction,
                        ["maximum"] = VignetteAndFilmFrameLibrary.MaxBorderFraction,
                        ["default"] = VignetteAndFilmFrameLibrary.DefaultBorderFraction,
                        ["description"] = "polaroid_photo: the paper border as a fraction of the shorter side; the bottom lip follows at "
                            + "3.6 times that.",
                    },
                    ["labelText"] = Field("string", "camera_viewfinder only, and required there: the label the finder announces, one "
                        + $"through {VignetteAndFilmFrameLibrary.MaxLabelLength} characters, such as REC or STBY."),
                    ["showRecDot"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "camera_viewfinder: draw the red recording dot. The label follows it when it is drawn and moves "
                            + "back to the bracket's inset when it is not.",
                    },
                },
                ["required"] = new JsonArray("action", "startFrame", "endFrame"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsFilmFrameTool(string name) => string.Equals(name, FilmFrameToolName, StringComparison.Ordinal);

    /// <summary>
    /// Applies one look to <paramref name="document"/> and answers with the MCP result envelope. It edits the
    /// in-memory document only: the caller validates and saves the snapshot, which is what keeps this file free
    /// of file-system state. Throws <see cref="ArgumentException"/> — reported by the server as
    /// <c>-32602 Invalid params</c> — for a malformed argument or a request the library refuses, so a client
    /// learns what to fix instead of getting an empty reply.
    /// </summary>
    public static Task<JsonObject> CallFilmFrameAsync(EditorDocument document, JsonObject arguments) =>
        Task.FromResult(FilmFrameTextResult(ApplyFilmFrame(document, arguments).ToJsonString()));

    /// <summary>
    /// The tool body: validates the arguments, dispatches to <see cref="VignetteAndFilmFrameLibrary"/> and
    /// describes what was written.
    /// </summary>
    /// <exception cref="ArgumentException">The action is unknown, an argument is outside its advertised range,
    /// the action's required copy is missing, or the look is refused for this document.</exception>
    public static JsonObject ApplyFilmFrame(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string action = ReadFilmFrameString(arguments, "action")
            ?? throw new ArgumentException("Pass an action: " + string.Join(", ", FilmFrameActions) + ".");
        if (!FilmFrameActions.Contains(action, StringComparer.Ordinal))
            throw new ArgumentException($"'{action}' is not a film frame action; use "
                + string.Join(", ", FilmFrameActions) + ".");

        int startFrame = ReadFilmFrameInteger(arguments, "startFrame", int.MinValue);
        if (startFrame is < 0 || startFrame >= ProjectTimeline.MaxFrames)
            throw new ArgumentException($"'startFrame' must be 0 through {ProjectTimeline.MaxFrames - 1}.");
        int endFrame = ReadFilmFrameInteger(arguments, "endFrame", int.MinValue);
        if (endFrame > ProjectTimeline.MaxFrames || endFrame - startFrame < VignetteAndFilmFrameLibrary.MinimumClipFrames)
            throw new ArgumentException($"'endFrame' must be startFrame + {VignetteAndFilmFrameLibrary.MinimumClipFrames} through "
                + $"{ProjectTimeline.MaxFrames}, so the clip holds at least {VignetteAndFilmFrameLibrary.MinimumClipFrames} frames.");

        double targetAspect = ReadFilmFrameNumber(arguments, "targetAspect", VignetteAndFilmFrameLibrary.DefaultTargetAspect);
        int openFrames = ReadFilmFrameInteger(arguments, "openFrames", VignetteAndFilmFrameLibrary.DefaultOpenFrames);
        int sprocketCount = ReadFilmFrameInteger(arguments, "sprocketCount", VignetteAndFilmFrameLibrary.DefaultSprocketCount);
        double borderFrac = ReadFilmFrameNumber(arguments, "borderFrac", VignetteAndFilmFrameLibrary.DefaultBorderFraction);
        bool animateOpen = ReadFilmFrameFlag(arguments, "animateOpen", true);
        bool showRecDot = ReadFilmFrameFlag(arguments, "showRecDot", true);
        string? captionText = ReadFilmFrameString(arguments, "captionText");
        string labelText = ReadFilmFrameString(arguments, "labelText") ?? "";

        // Every parameter is checked here, so a bad call fails with a message about the argument it named
        // rather than a bare refusal from deeper in the library.
        if (targetAspect is < VignetteAndFilmFrameLibrary.MinTargetAspect or > VignetteAndFilmFrameLibrary.MaxTargetAspect)
            throw new ArgumentException($"'targetAspect' must be {VignetteAndFilmFrameLibrary.MinTargetAspect} through "
                + $"{VignetteAndFilmFrameLibrary.MaxTargetAspect}.");
        if (openFrames is < VignetteAndFilmFrameLibrary.MinOpenFrames or > VignetteAndFilmFrameLibrary.MaxOpenFrames)
            throw new ArgumentException($"'openFrames' must be {VignetteAndFilmFrameLibrary.MinOpenFrames} through "
                + $"{VignetteAndFilmFrameLibrary.MaxOpenFrames}.");
        if (sprocketCount is < VignetteAndFilmFrameLibrary.MinSprocketCount or > VignetteAndFilmFrameLibrary.MaxSprocketCount)
            throw new ArgumentException($"'sprocketCount' must be {VignetteAndFilmFrameLibrary.MinSprocketCount} through "
                + $"{VignetteAndFilmFrameLibrary.MaxSprocketCount}.");
        if (borderFrac is < VignetteAndFilmFrameLibrary.MinBorderFraction or > VignetteAndFilmFrameLibrary.MaxBorderFraction)
            throw new ArgumentException($"'borderFrac' must be {VignetteAndFilmFrameLibrary.MinBorderFraction} through "
                + $"{VignetteAndFilmFrameLibrary.MaxBorderFraction}.");
        if (action == ViewfinderAction && string.IsNullOrWhiteSpace(labelText))
            throw new ArgumentException("camera_viewfinder needs 'labelText': the label the finder announces, such as REC.");

        var result = action switch
        {
            FilmStripAction => VignetteAndFilmFrameLibrary.ApplyFilmStrip35mmFrame(
                document, startFrame, endFrame, sprocketCount, ReadFilmFrameColor(arguments, "frameColor")),
            PolaroidAction => VignetteAndFilmFrameLibrary.ApplyPolaroidPhotoFrame(
                document, captionText, startFrame, endFrame, borderFrac),
            ViewfinderAction => VignetteAndFilmFrameLibrary.ApplyCameraViewfinderHud(
                document, labelText, startFrame, endFrame, showRecDot),
            LetterboxAction => VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(
                document, startFrame, endFrame, targetAspect, animateOpen, openFrames),
            // Unreachable: the action was checked against the advertised list above.
            _ => null,
        };
        if (result is null)
            throw new ArgumentException($"The {action} look was refused and nothing was written: the window must hold at least "
                + $"{VignetteAndFilmFrameLibrary.MinimumClipFrames} frames inside the timeline, every ratio, count, border fraction, "
                + "opening and label must be inside its advertised range, the copy has to fit the paper or the finder, and the "
                + "generated surfaces have to fit this document's pixel and layer budgets.");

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
                    ["x"] = RoundFilmFrame(layer.X),
                    ["y"] = RoundFilmFrame(layer.Y),
                    ["width"] = RoundFilmFrame(layer.Width),
                    ["height"] = RoundFilmFrame(layer.Height),
                },
            });
        }

        var detail = new JsonObject
        {
            ["tool"] = FilmFrameToolName,
            ["action"] = action,
            ["style"] = result.StyleName,
            ["window"] = new JsonObject
            {
                ["startFrame"] = result.StartFrame,
                ["endFrame"] = result.EndFrame,
                ["frames"] = result.FrameCount,
                ["lastFrame"] = result.LastFrame,
            },
            ["canvas"] = new JsonObject
            {
                ["width"] = result.CanvasWidth,
                ["height"] = result.CanvasHeight,
                ["aspect"] = RoundFilmFrame(result.CanvasAspect),
            },
            ["layerCount"] = result.LayerCount,
            ["keyframeCount"] = result.KeyframeCount,
            ["layers"] = layers,
            ["activeLayerId"] = document.Snapshot.Manifest.ActiveLayerId is { } active
                ? ProjectValidator.Uuid(active)
                : null,
            ["note"] = result.LayerCount == 0
                ? "This canvas is already at the requested ratio or wider and needs no band: nothing was written and no "
                    + "history step was pushed."
                : "Clipped strictly inside the window and published as one Undo. Save the project to keep the frame.",
        };

        if (result.Style == FilmFrameStyle.CinemaLetterbox)
        {
            detail["letterbox"] = new JsonObject
            {
                ["barHeight"] = result.BarHeight,
                ["targetAspect"] = RoundFilmFrame(result.TargetAspect),
                ["activeHeight"] = result.CanvasHeight - result.BarHeight * 2,
                ["animated"] = result.KeyframeCount > 0,
            };
        }
        else if (result.Style == FilmFrameStyle.FilmStrip35mm)
        {
            var geometry = VignetteAndFilmFrameLibrary.FilmStripGeometry(result.CanvasWidth, result.CanvasHeight,
                sprocketCount);
            detail["filmStrip"] = new JsonObject
            {
                ["borderWidth"] = result.BorderWidth,
                ["window"] = new JsonObject
                {
                    ["x"] = geometry.WindowX,
                    ["y"] = geometry.WindowY,
                    ["width"] = geometry.WindowWidth,
                    ["height"] = geometry.WindowHeight,
                },
                ["sprocketCount"] = geometry.SprocketCount,
                ["sprocketPitch"] = RoundFilmFrame(geometry.SprocketPitch),
            };
        }
        else if (result.Style == FilmFrameStyle.PolaroidPhoto)
        {
            var geometry = VignetteAndFilmFrameLibrary.PolaroidGeometry(result.CanvasWidth, result.CanvasHeight, borderFrac);
            detail["polaroid"] = new JsonObject
            {
                ["borderWidth"] = result.BorderWidth,
                ["bottomBorder"] = result.BottomBorder,
                ["window"] = new JsonObject
                {
                    ["x"] = geometry.WindowX,
                    ["y"] = geometry.WindowY,
                    ["width"] = geometry.WindowWidth,
                    ["height"] = geometry.WindowHeight,
                },
                ["captioned"] = captionText is { Length: > 0 } && result.LayerCount > 1,
            };
        }
        else
        {
            var geometry = VignetteAndFilmFrameLibrary.ViewfinderGeometry(result.CanvasWidth, result.CanvasHeight, showRecDot);
            detail["viewfinder"] = new JsonObject
            {
                ["margin"] = geometry.Margin,
                ["stroke"] = geometry.Stroke,
                ["armLength"] = geometry.ArmLength,
                ["recDot"] = new JsonObject
                {
                    ["shown"] = showRecDot,
                    ["x"] = RoundFilmFrame(geometry.RecDotX),
                    ["y"] = RoundFilmFrame(geometry.RecDotY),
                    ["radius"] = RoundFilmFrame(geometry.RecDotRadius),
                },
            };
        }
        return detail;
    }

    // ---- argument handling ----

    /// <summary>Two decimals, the precision every geometry figure in the reply is reported at.</summary>
    private static double RoundFilmFrame(double value) => Math.Round(value, 2);

    private static JsonObject FilmFrameTextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    private static string? ReadFilmFrameString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static int ReadFilmFrameInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 18.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && double.IsFinite(number) && Math.Abs(number - Math.Round(number)) < 1e-9)
                return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadFilmFrameNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadFilmFrameFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    /// <summary>
    /// An optional straight sRGB color as <c>[red, green, blue]</c>. The library clamps a channel, but a caller
    /// that typed 255 for red asked for something the manifest cannot store, so every channel is checked here to
    /// tell the client which field to fix instead of reporting a refusal with no reason.
    /// </summary>
    private static ColorRgba? ReadFilmFrameColor(JsonObject arguments, string name)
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
