using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_motion_graphics</c> tool: four broadcast-grade motion-graphics templates written by
/// <see cref="MotionGraphicsTemplateLibrary"/> in one call each. Like <c>editor_export_video_hq</c>,
/// <c>editor_time_remap</c> and <c>editor_glitch_transition</c> it runs inside this server and needs
/// no running editor — it reads the package opened with <c>open_project</c>, lets the template add
/// its clipped, fully keyed layers through the same single-step automation the app uses, and saves
/// the result with the same digest guard as the other package tools, so a template never writes over
/// a package that moved on disk since the client last read it.
/// <para>
/// This file extends the same <c>Program</c> partial class the other tool files extend
/// (<c>EditorTools.cs</c>, <c>EditorTools.VideoExport.cs</c>, <c>EditorTools.GlitchTransition.cs</c>);
/// registering it takes exactly two lines in <c>Program.cs</c>:
/// <c>foreach (var tool in MotionGraphicsTools()) ((JsonArray)result["tools"]!).Add(tool);</c> in
/// <c>ToolsList</c>, and <c>if (name == MotionGraphicsToolName) return await CallMotionGraphicsAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c> — the fallback expects a live editor pipe
/// and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class Program
{
    private const string MotionGraphicsToolName = "editor_motion_graphics";

    /// <summary>The labels every template was designed around, so an omitted text argument is still a complete piece of design.</summary>
    private const string MotionGraphicsDefaultLabel = "REC 60FPS";

    /// <summary>The templates the tool accepts, in the order the schema advertises them.</summary>
    private static readonly string[] MotionGraphicsActions =
        ["lower_third", "camera_rec_hud", "callout_pointer", "split_reveal_title"];

    private static IEnumerable<JsonObject> MotionGraphicsTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = MotionGraphicsToolName,
            ["description"] = "Add one programmatic broadcast motion-graphics template to the saved timeline in one call, covering the clip "
                + "[startFrame, endFrame). Every layer the template adds is closed inside that window and keyed frame by frame with opacity "
                + "exactly zero on the first and on the last visible frame, so nothing leaks onto a neighboring frame, and the whole "
                + "template lands on one atomic edit: one history step in the app, one manifest write here. Actions: lower_third draws a dark "
                + "scrim plate with an accent bar on its leading edge carrying a headline and a supporting line, eased in from the side and "
                + "eased out the same way (title, subtitle, accentColor, alignRight docks it to the right edge); camera_rec_hud frames the "
                + "picture with four viewfinder corner brackets plus a crimson record dot pulsing once a second beside a HUD chip (label, "
                + "default \"REC 60FPS\"); callout_pointer puts a target ring on one point of the frame, a two-elbow leader line and a dark "
                + "label box on the roomier side of it (text, targetX/targetY as 0-1 fractions, accentColor); split_reveal_title tears an "
                + "accent seam open across the center line while two headline rows slide apart from it (topLine, bottomLine, accentColor). "
                + "Captions stay editable text layers carrying their style in the manifest, and the same arguments always produce the same "
                + "bytes. Reads the package opened with open_project and writes it back with the digest guard; applying twice on one range "
                + "stacks a second, independently named set of layers.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["action"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(MotionGraphicsActions.Select(action => (JsonNode?)JsonValue.Create(action)).ToArray()),
                        ["description"] = "Template to apply. Each one is a single timeline edit clipped to its own window.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["maximum"] = ProjectTimeline.MaxFrames - 1,
                        ["description"] = "First visible frame of the template.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1, ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "First frame the template is gone on, so the clip is [startFrame, endFrame). The window must be "
                            + $"{MotionGraphicsTemplateLibrary.MinSpanFrames}-{MotionGraphicsTemplateLibrary.MaxSpanFrames} frames long; a window "
                            + "past the timeline's current duration grows the duration instead of being refused.",
                    },
                    ["title"] = Field("string", "lower_third: headline, 1-160 characters."),
                    ["subtitle"] = Field("string", "lower_third: supporting line under the headline, 1-160 characters."),
                    ["alignRight"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = false,
                        ["description"] = "lower_third: dock the block to the right edge with the accent bar outside it; it then slides in from the right.",
                    },
                    ["label"] = Field("string", "camera_rec_hud: HUD chip text, 1-160 characters. Omit for \"REC 60FPS\"."),
                    ["text"] = Field("string", "callout_pointer: label text inside the box, 1-160 characters."),
                    ["targetX"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1,
                        ["description"] = "callout_pointer: where the target ring sits across the canvas, 0 on the left edge and 1 on the right.",
                    },
                    ["targetY"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1,
                        ["description"] = "callout_pointer: where the target ring sits down the canvas, 0 at the top and 1 at the bottom.",
                    },
                    ["topLine"] = Field("string", "split_reveal_title: upper headline row, 1-160 characters."),
                    ["bottomLine"] = Field("string", "split_reveal_title: lower headline row, 1-160 characters."),
                    ["accentColor"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 3, ["maxItems"] = 3,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "sRGB [red, green, blue] accent of the bar and the plate lighting, the ring and the leader, or the "
                            + "tear seam. Omit for the library's crimson. Not used by camera_rec_hud, whose record lamp is always red.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False builds and validates the template layers but writes nothing, so a client can inspect the reply "
                            + "before committing.",
                    },
                },
                ["required"] = new JsonArray("action", "startFrame", "endFrame"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = true, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Validates one template request, applies it to a copy of the saved package, and saves that copy
    /// when asked. Every parameter is checked here so a bad call fails with a message about the argument
    /// rather than a refused edit deeper in.
    /// </summary>
    private static async Task<JsonObject> CallMotionGraphicsAsync(JsonObject arguments)
    {
        string action = ReadMotionGraphicsString(arguments, "action") ?? throw new ArgumentException("'action' is required.");
        if (!MotionGraphicsActions.Contains(action, StringComparer.Ordinal))
            throw new ArgumentException($"'action' must be one of {string.Join(", ", MotionGraphicsActions)}; '{action}' was requested.");

        int startFrame = ReadMotionGraphicsInteger(arguments, "startFrame", int.MinValue);
        if (startFrame is < 0 || startFrame >= ProjectTimeline.MaxFrames)
            throw new ArgumentException($"'startFrame' must be 0 through {ProjectTimeline.MaxFrames - 1}.");

        int endFrame = ReadMotionGraphicsInteger(arguments, "endFrame", int.MinValue);
        if (endFrame <= startFrame || endFrame > ProjectTimeline.MaxFrames)
            throw new ArgumentException($"'endFrame' must be after 'startFrame' and at most {ProjectTimeline.MaxFrames}; the clip is [startFrame, endFrame).");

        int span = endFrame - startFrame;
        if (span is < MotionGraphicsTemplateLibrary.MinSpanFrames or > MotionGraphicsTemplateLibrary.MaxSpanFrames)
            throw new ArgumentException($"The window must be {MotionGraphicsTemplateLibrary.MinSpanFrames} through "
                + $"{MotionGraphicsTemplateLibrary.MaxSpanFrames} frames; {span} were requested.");

        var accent = ReadMotionGraphicsAccent(arguments);
        bool save = ReadMotionGraphicsFlag(arguments, "save", true);

        var snapshot = await LoadOpenProjectAsync();
        var before = snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
        var document = new EditorDocument(snapshot);
        bool applied = action switch
        {
            "lower_third" => MotionGraphicsTemplateLibrary.ApplyLowerThird(document,
                ReadMotionGraphicsRequiredText(arguments, "title"), ReadMotionGraphicsRequiredText(arguments, "subtitle"),
                startFrame, endFrame, accent, ReadMotionGraphicsFlag(arguments, "alignRight", false)),
            "camera_rec_hud" => MotionGraphicsTemplateLibrary.ApplyCameraRecHud(document, startFrame, endFrame,
                ReadMotionGraphicsLabel(arguments)),
            "callout_pointer" => MotionGraphicsTemplateLibrary.ApplyCalloutPointer(document,
                ReadMotionGraphicsRequiredText(arguments, "text"),
                ReadMotionGraphicsFraction(arguments, "targetX"), ReadMotionGraphicsFraction(arguments, "targetY"),
                startFrame, endFrame, accent),
            _ => MotionGraphicsTemplateLibrary.ApplySplitRevealTitle(document,
                ReadMotionGraphicsRequiredText(arguments, "topLine"), ReadMotionGraphicsRequiredText(arguments, "bottomLine"),
                startFrame, endFrame, accent),
        };
        if (!applied)
            throw new ArgumentException($"The {action} template was refused and nothing was written: every caption must be 1-160 characters, "
                + "the accent channels and target fractions must be finite numbers in range, and the generated layers must fit this "
                + "document's canvas and pixel budget.");

        var updated = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(updated.Manifest);
        var added = updated.Manifest.Layers.Where(layer => !before.Contains(layer.Id)).ToArray();
        if (save)
        {
            // Generated layers are new files: naming them as rewritten keeps the rest of the package
            // untouched while still encoding the pixels this call just made.
            var written = added.Select(layer => layer.ImageFile).OfType<string>().ToHashSet(StringComparer.Ordinal);
            await SaveAsync(updated, written);
        }

        var addedIds = added.Select(layer => layer.Id).ToHashSet();
        var tracks = (updated.Manifest.Timeline?.Tracks ?? [])
            .Where(track => addedIds.Contains(track.LayerId))
            .ToArray();
        return TextResult(new JsonObject
        {
            ["tool"] = MotionGraphicsToolName,
            ["action"] = action,
            ["requestedWindow"] = new JsonObject
            {
                ["firstFrame"] = startFrame, ["lastFrame"] = endFrame - 1, ["frames"] = span,
            },
            ["window"] = new JsonObject
            {
                ["firstFrame"] = tracks.Length == 0 ? startFrame : tracks.Min(track => track.InFrame),
                ["lastFrame"] = tracks.Length == 0 ? endFrame - 1 : tracks.Max(track => track.OutFrame) - 1,
                ["frames"] = tracks.Length == 0 ? span : tracks.Max(track => track.OutFrame) - tracks.Min(track => track.InFrame),
            },
            ["layers"] = new JsonArray(added.Select(layer => (JsonNode?)new JsonObject
            {
                ["id"] = ProjectValidator.Uuid(layer.Id),
                ["name"] = layer.Name,
                ["kind"] = layer.Text is not null ? "text" : "raster",
            }).ToArray()),
            ["captionCount"] = added.Count(layer => layer.Text is not null),
            ["saved"] = save,
            ["projectPath"] = projectPath,
        }.ToJsonString());
    }

    private static string? ReadMotionGraphicsString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    /// <summary>The caption an action cannot work without: a missing argument says so by name.</summary>
    private static string ReadMotionGraphicsRequiredText(JsonObject arguments, string name) =>
        ReadMotionGraphicsString(arguments, name) ?? throw new ArgumentException($"'{name}' is required for this action.");

    /// <summary>The HUD chip label, which falls back to the template's own default when it is left out.</summary>
    private static string ReadMotionGraphicsLabel(JsonObject arguments)
    {
        string label = ReadMotionGraphicsString(arguments, "label") ?? MotionGraphicsDefaultLabel;
        return string.IsNullOrWhiteSpace(label) ? throw new ArgumentException("'label' must not be blank.") : label;
    }

    private static int ReadMotionGraphicsInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 12.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && Math.Abs(number - Math.Round(number)) < 1e-9) return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    /// <summary>A 0-1 location on the canvas; anything that is not a finite number is refused by name.</summary>
    private static double ReadMotionGraphicsFraction(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) throw new ArgumentException($"'{name}' is required for this action.");
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite fraction from 0 to 1.");
    }

    private static bool ReadMotionGraphicsFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    /// <summary>
    /// The optional sRGB accent, or null when the caller left it out. A supplied color must be three
    /// finite channels from 0 to 1 — the range the library and the adjustment record validate.
    /// </summary>
    private static AdjustmentColor? ReadMotionGraphicsAccent(JsonObject arguments)
    {
        if (!arguments.TryGetPropertyValue("accentColor", out JsonNode? node) || node is null) return null;
        if (node is not JsonArray channels || channels.Count != 3)
            throw new ArgumentException("'accentColor' must be three sRGB channels from 0 to 1.");
        var values = new double[3];
        for (int index = 0; index < channels.Count; index++)
        {
            if (channels[index] is not JsonValue value || !value.TryGetValue(out double channel) || !double.IsFinite(channel) || channel is < 0 or > 1)
                throw new ArgumentException("'accentColor' channels must be finite numbers from 0 to 1.");
            values[index] = channel;
        }
        return new AdjustmentColor(values[0], values[1], values[2]);
    }
}
