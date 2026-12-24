using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_assemble_storyboard</c> tool: a whole structured shot list in, one finished
/// multi-shot project out. Like <c>editor_export_video_hq</c>, <c>editor_time_remap</c> and
/// <c>editor_glitch_transition</c> it runs inside this server and needs no running editor — it reads
/// the package opened with <c>open_project</c>, lets <see cref="TimelineStoryboardAssembler"/> lay the
/// shots end to end through the same single-step automation the app uses, and saves the result with the
/// same digest guard as the other package tools, so an assembly never writes over a package that moved
/// on disk since the client last read it.
/// <para>
/// This file extends the same <c>Program</c> partial class the other tool files extend
/// (<c>EditorTools.cs</c>, <c>EditorTools.VideoExport.cs</c>, <c>EditorTools.TimeRemap.cs</c>,
/// <c>EditorTools.CameraShake.cs</c>, <c>EditorTools.GlitchTransition.cs</c>); registering it takes
/// exactly two lines in <c>Program.cs</c>:
/// <c>foreach (var tool in StoryboardTools()) ((JsonArray)result["tools"]!).Add(tool);</c> in
/// <c>ToolsList</c>, and <c>if (name == StoryboardToolName) return await CallStoryboardAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c> — the fallback expects a live editor pipe
/// and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class Program
{
    private const string StoryboardToolName = "editor_assemble_storyboard";

    /// <summary>Motion tokens the assembler accepts, in the order the tool advertises them.</summary>
    private static readonly string[] StoryboardMotionStyles = ["static", "zoom_in", "zoom_out", "whip_left", "whip_right", "dolly_rise"];

    /// <summary>Entrance transitions the assembler accepts.</summary>
    private static readonly string[] StoryboardTransitions = ["none", "flash", "sweep_wipe", "chromatic_split"];

    /// <summary>Overlay VFX the assembler accepts.</summary>
    private static readonly string[] StoryboardOverlays = ["none", "slanted_bars", "sunburst", "dual_laser"];

    private static IEnumerable<JsonObject> StoryboardTools()
    {
        static JsonObject Text(string description) => new() { ["type"] = "string", ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = StoryboardToolName,
            ["description"] = "Assemble a complete, export-ready multi-shot timeline from one structured storyboard, in one call. Each shot declares its "
                + "picture (a local 8-bit PNG imagePath, or a #RRGGBB fallbackColor plate), durationFrames, motionStyle (static, zoom_in, zoom_out, "
                + "whip_left, whip_right, dolly_rise), motionIntensity, transitionIn (none, flash, sweep_wipe, chromatic_split), overlayVfx (none, "
                + "slanted_bars, sunburst, dual_laser) and optional beatSync. Clips are computed automatically and laid end to end from frame zero: "
                + "the ranges are exact half-open [inFrame, outFrame) windows with no overlap and no gap, every generated layer is closed inside its "
                + "own shot, and plates are cover-fitted with overscan so a zoom or pan can never expose the canvas edge. Optional addFilmGrain finishes "
                + "the whole storyboard with one deterministic grain pass, and beatSync accents a shot on the beatsPerMinute grid. The whole assembly is "
                + "one Undo and is validated before it is published. Reads the package opened with open_project and writes it back with the digest guard. "
                + "Assembly is additive: existing layers are kept, and the storyboard's plates are laid from frame zero.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["width"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1, ["maximum"] = Limits.MaxSide,
                        ["description"] = "Storyboard canvas width in pixels. When it differs from the opened project the canvas is resized to it.",
                    },
                    ["height"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1, ["maximum"] = Limits.MaxSide,
                        ["description"] = "Storyboard canvas height in pixels.",
                    },
                    ["fps"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 120, ["default"] = 60,
                        ["description"] = "Timeline frame rate; 60 is the native export rate the shots are timed against.",
                    },
                    ["addFilmGrain"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = false,
                        ["description"] = "Clip one deterministic film-grain adjustment over the whole storyboard.",
                    },
                    ["beatsPerMinute"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = TimelineStoryboardAssembler.MinBeatsPerMinute,
                        ["maximum"] = TimelineStoryboardAssembler.MaxBeatsPerMinute, ["default"] = 120,
                        ["description"] = "Tempo of the beat grid beatSync shots accent on, 40-240 BPM.",
                    },
                    ["beatOffsetFrames"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["maximum"] = ProjectTimeline.MaxFrames - 1, ["default"] = 0,
                        ["description"] = "Frame the first beat lands on; later beats follow the tempo grid.",
                    },
                    ["shots"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 1, ["maxItems"] = TimelineStoryboardAssembler.MaxShots,
                        ["description"] = "Shots in playback order. Durations are laid end to end from frame zero.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["name"] = Text("Shot name, used for the plate layer and as the prefix of every effect the shot adds."),
                                ["imagePath"] = Text("Local 8-bit PNG holding the shot picture; cover-fitted to the canvas at assembly time."),
                                ["fallbackColor"] = Text("#RGB or #RRGGBB solid plate; the backing fill under an image with transparent pixels."),
                                ["durationFrames"] = new JsonObject
                                {
                                    ["type"] = "integer", ["minimum"] = 1, ["maximum"] = ProjectTimeline.MaxFrames,
                                    ["description"] = "Frames the shot holds. The clip is exactly [inFrame, inFrame + durationFrames).",
                                },
                                ["motionStyle"] = new JsonObject
                                {
                                    ["type"] = "string", ["enum"] = new JsonArray(StoryboardMotionStyles.Select(style => (JsonNode?)JsonValue.Create(style)).ToArray()),
                                    ["default"] = "static", ["description"] = "Camera move applied inside the shot's own clip.",
                                },
                                ["motionIntensity"] = new JsonObject
                                {
                                    ["type"] = "number", ["minimum"] = TimelineStoryboardAssembler.MinMotionIntensity,
                                    ["maximum"] = TimelineStoryboardAssembler.MaxMotionIntensity, ["default"] = 1,
                                    ["description"] = "Travel and magnification scale; it never changes the frame count.",
                                },
                                ["transitionIn"] = new JsonObject
                                {
                                    ["type"] = "string", ["enum"] = new JsonArray(StoryboardTransitions.Select(transition => (JsonNode?)JsonValue.Create(transition)).ToArray()),
                                    ["default"] = "none", ["description"] = "Entrance effect over the shot's head frames; nothing straddles the cut.",
                                },
                                ["overlayVfx"] = new JsonObject
                                {
                                    ["type"] = "string", ["enum"] = new JsonArray(StoryboardOverlays.Select(overlay => (JsonNode?)JsonValue.Create(overlay)).ToArray()),
                                    ["default"] = "none", ["description"] = "Graphic overlay laid across the shot's whole clip.",
                                },
                                ["beatSync"] = new JsonObject
                                {
                                    ["type"] = "boolean", ["default"] = false,
                                    ["description"] = "Accent this shot on the storyboard's beatsPerMinute grid; accents stay inside the shot.",
                                },
                            },
                            ["required"] = new JsonArray("durationFrames"),
                            ["additionalProperties"] = false,
                        },
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False assembles and validates the storyboard but writes nothing, so a client can inspect the reply first.",
                    },
                },
                ["required"] = new JsonArray("width", "height", "shots"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = true, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Validates one storyboard request, assembles it into a copy of the saved package, and saves that
    /// copy when asked. Every argument is checked here so a bad call fails with a message about the
    /// argument rather than a refused edit deeper in.
    /// </summary>
    private static async Task<JsonObject> CallStoryboardAsync(JsonObject arguments)
    {
        if (arguments["shots"] is not JsonArray shotNodes)
            throw new ArgumentException("'shots' is required and must be an array.");
        if (shotNodes.Count is 0 or > TimelineStoryboardAssembler.MaxShots)
            throw new ArgumentException($"'shots' must hold 1 through {TimelineStoryboardAssembler.MaxShots} shots.");

        int width = ReadStoryboardInteger(arguments, "width", int.MinValue);
        int height = ReadStoryboardInteger(arguments, "height", int.MinValue);
        if (width is < 1 or > Limits.MaxSide || height is < 1 or > Limits.MaxSide)
            throw new ArgumentException($"'width' and 'height' must be 1 through {Limits.MaxSide} pixels.");
        if ((long)width * height > Limits.MaxSurfacePixels)
            throw new ArgumentException("The storyboard canvas exceeds the supported per-surface pixel limit.");
        int fps = ReadStoryboardInteger(arguments, "fps", 60);
        if (fps is < 1 or > 120) throw new ArgumentException("'fps' must be 1 through 120.");
        double beatsPerMinute = ReadStoryboardNumber(arguments, "beatsPerMinute", 120);
        if (beatsPerMinute is < TimelineStoryboardAssembler.MinBeatsPerMinute or > TimelineStoryboardAssembler.MaxBeatsPerMinute)
            throw new ArgumentException($"'beatsPerMinute' must be {TimelineStoryboardAssembler.MinBeatsPerMinute} through {TimelineStoryboardAssembler.MaxBeatsPerMinute}.");
        int beatOffsetFrames = ReadStoryboardInteger(arguments, "beatOffsetFrames", 0);
        if (beatOffsetFrames is < 0 || beatOffsetFrames >= ProjectTimeline.MaxFrames)
            throw new ArgumentException($"'beatOffsetFrames' must be 0 through {ProjectTimeline.MaxFrames - 1}.");
        bool addFilmGrain = ReadStoryboardFlag(arguments, "addFilmGrain", false);
        bool save = ReadStoryboardFlag(arguments, "save", true);

        var shots = new List<StoryboardShotSpec>(shotNodes.Count);
        long total = 0;
        for (int index = 0; index < shotNodes.Count; index++)
        {
            if (shotNodes[index] is not JsonObject shotNode)
                throw new ArgumentException($"'shots[{index}]' must be an object.");
            var shot = new StoryboardShotSpec
            {
                Name = ReadStoryboardText(shotNode, "name") ?? "",
                ImagePath = ReadStoryboardText(shotNode, "imagePath"),
                FallbackColor = ReadStoryboardText(shotNode, "fallbackColor"),
                DurationFrames = ReadStoryboardInteger(shotNode, "durationFrames", int.MinValue),
                MotionStyle = ReadStoryboardText(shotNode, "motionStyle") ?? "static",
                MotionIntensity = ReadStoryboardNumber(shotNode, "motionIntensity", 1),
                TransitionIn = ReadStoryboardText(shotNode, "transitionIn") ?? "none",
                OverlayVfx = ReadStoryboardText(shotNode, "overlayVfx") ?? "none",
                BeatSync = ReadStoryboardFlag(shotNode, "beatSync", false),
            };
            if (shot.DurationFrames is < 1 or > ProjectTimeline.MaxFrames)
                throw new ArgumentException($"'shots[{index}].durationFrames' must be 1 through {ProjectTimeline.MaxFrames}.");
            total += shot.DurationFrames;
            if (total > ProjectTimeline.MaxFrames)
                throw new ArgumentException($"The storyboard is longer than the {ProjectTimeline.MaxFrames}-frame timeline limit.");
            if (!StoryboardMotionStyles.Contains(shot.MotionStyle, StringComparer.Ordinal))
                throw new ArgumentException($"'shots[{index}].motionStyle' must be one of {string.Join(", ", StoryboardMotionStyles)}.");
            if (!StoryboardTransitions.Contains(shot.TransitionIn, StringComparer.Ordinal))
                throw new ArgumentException($"'shots[{index}].transitionIn' must be one of {string.Join(", ", StoryboardTransitions)}.");
            if (!StoryboardOverlays.Contains(shot.OverlayVfx, StringComparer.Ordinal))
                throw new ArgumentException($"'shots[{index}].overlayVfx' must be one of {string.Join(", ", StoryboardOverlays)}.");
            if (!double.IsFinite(shot.MotionIntensity)
                || shot.MotionIntensity is < TimelineStoryboardAssembler.MinMotionIntensity or > TimelineStoryboardAssembler.MaxMotionIntensity)
                throw new ArgumentException($"'shots[{index}].motionIntensity' must be {TimelineStoryboardAssembler.MinMotionIntensity} through "
                    + $"{TimelineStoryboardAssembler.MaxMotionIntensity}.");
            if (string.IsNullOrWhiteSpace(shot.ImagePath) && string.IsNullOrWhiteSpace(shot.FallbackColor))
                throw new ArgumentException($"'shots[{index}]' needs an 'imagePath' or a 'fallbackColor'.");
            if (!string.IsNullOrWhiteSpace(shot.ImagePath) && !File.Exists(shot.ImagePath.Trim()))
                throw new ArgumentException($"'shots[{index}].imagePath' has no file at '{shot.ImagePath}'.");
            shots.Add(shot);
        }

        var snapshot = await LoadOpenProjectAsync();
        var before = snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
        var document = new EditorDocument(snapshot);
        var result = TimelineStoryboardAssembler.Assemble(document, new StoryboardSpec
        {
            Width = width,
            Height = height,
            Fps = fps,
            Shots = shots,
            AddFilmGrain = addFilmGrain,
            BeatsPerMinute = beatsPerMinute,
            BeatOffsetFrames = beatOffsetFrames,
        }) ?? throw new ArgumentException("The storyboard was refused and nothing was written: check that every shot has a decodable 8-bit PNG "
            + "or a valid #RRGGBB color, that the durations fit the timeline and the document's pixel budget, and that the tokens are supported.");

        var updated = document.Snapshot;
        // The engine already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(updated.Manifest);
        var added = updated.Manifest.Layers.Where(layer => !before.Contains(layer.Id)).ToArray();
        if (save)
        {
            // Generated plates are new files: naming them as rewritten keeps the rest of the package
            // untouched while still encoding the pixels this call just made.
            var written = added.Select(layer => layer.ImageFile).OfType<string>().ToHashSet(StringComparer.Ordinal);
            await SaveAsync(updated, written);
        }

        return TextResult(new JsonObject
        {
            ["tool"] = StoryboardToolName,
            ["width"] = result.Width,
            ["height"] = result.Height,
            ["fps"] = result.Fps,
            ["totalFrames"] = result.TotalFrames,
            ["layerCount"] = result.LayerCount,
            ["projectLayerCount"] = updated.Manifest.Layers.Count,
            ["shots"] = new JsonArray(result.Shots.Select(range => (JsonNode?)new JsonObject
            {
                ["index"] = range.Index,
                ["name"] = range.Name,
                ["inFrame"] = range.InFrame,
                ["outFrame"] = range.OutFrame,
                ["frames"] = range.Frames,
                ["plateLayerId"] = ProjectValidator.Uuid(range.PlateLayerId),
                ["motionStyle"] = range.MotionStyle,
                ["transitionIn"] = range.TransitionIn,
                ["overlayVfx"] = range.OverlayVfx,
            }).ToArray()),
            ["saved"] = save,
            ["projectPath"] = projectPath,
        }.ToJsonString());
    }

    private static string? ReadStoryboardText(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static int ReadStoryboardInteger(JsonObject arguments, string name, int fallback)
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

    private static double ReadStoryboardNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadStoryboardFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
