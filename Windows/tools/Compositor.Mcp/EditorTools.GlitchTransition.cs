using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_glitch_transition</c> tool: five high-energy AMV / MV transitions that land on a cut
/// in one call. Like <c>editor_export_video_hq</c> and <c>editor_time_remap</c> it runs inside this
/// server and needs no running editor — it reads the package opened with <c>open_project</c>, lets
/// <see cref="GlitchTransitionLibrary"/> add its clipped, deterministic layers through the same
/// single-step automation the app uses, and saves the result with the same digest guard as the other
/// package tools, so a transition never writes over a package that moved on disk since the client
/// last read it.
/// <para>
/// This file extends the same <c>Program</c> partial class the other tool files extend
/// (<c>EditorTools.cs</c>, <c>EditorTools.VideoExport.cs</c>, <c>EditorTools.TimeRemap.cs</c>);
/// registering it takes exactly two lines in <c>Program.cs</c>:
/// <c>foreach (var tool in GlitchTransitionTools()) ((JsonArray)result["tools"]!).Add(tool);</c>
/// in <c>ToolsList</c>, and <c>if (name == GlitchTransitionToolName) return await CallGlitchTransitionAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c> — the fallback expects a live editor pipe
/// and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class Program
{
    private const string GlitchTransitionToolName = "editor_glitch_transition";

    /// <summary>
    /// The library's own default span per action, so a client that omits durationFrames gets the same
    /// transition the C# API builds with no arguments.
    /// </summary>
    private static readonly Dictionary<string, int> GlitchTransitionDurations = new(StringComparer.Ordinal)
    {
        ["rgb_chromatic_split"] = 8,
        ["whip_zoom_flash"] = 10,
        ["ink_splatter_wipe"] = 12,
        ["film_burn_leak"] = 14,
        ["halftone_dissolve"] = 10,
    };

    private static IEnumerable<JsonObject> GlitchTransitionTools()
    {
        yield return new JsonObject
        {
            ["name"] = GlitchTransitionToolName,
            ["description"] = "Add one of five deterministic AE-grade AMV/MV transitions to the saved timeline in one call, anchored on a cut "
                + "frame. The clip straddles the cut — half leads in, half settles out — every layer it adds is closed inside that window, and the "
                + "effect is keyed to zero on both ends, so nothing leaks onto a neighboring frame. Actions: rgb_chromatic_split tears the red and "
                + "cyan channels apart on the cut and snaps them back the other way under broken slices of colored fringe (maxShiftPx 0-100, default "
                + "28); whip_zoom_flash pushes the frame outward with radial speed lines plus one short accent flash frame, deliberately kept short of "
                + "a full-screen white wash (accentColor); ink_splatter_wipe sweeps a crimson paint or comic black ink curtain with a ragged splatter "
                + "front across the cut, echoing the original MV's red-paint screen wipe (isCrimson); film_burn_leak burns warm orange and scarlet 35mm "
                + "film with a diagonal light leak and emulsion scratches through the cut; halftone_dissolve turns the shot into a comic halftone dot "
                + "screen while a crimson dot crest sweeps down it. Same arguments always render the same bytes, and the effect joins the timeline at "
                + "the same place a single manual edit would. Reads the package opened with open_project and writes it back with the digest guard; "
                + "applying twice on one range stacks a second, independently named set of layers.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["action"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray("rgb_chromatic_split", "whip_zoom_flash", "ink_splatter_wipe", "film_burn_leak", "halftone_dissolve"),
                        ["description"] = "Transition to apply. Each one is a single timeline edit and is clipped to its own window.",
                    },
                    ["cutFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["maximum"] = ProjectTimeline.MaxFrames - 1,
                        ["description"] = "Frame the edit happens on. Half of durationFrames leads into it and the rest settles out of it.",
                    },
                    ["durationFrames"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 3, ["maximum"] = 240,
                        ["description"] = "Total frames the transition is visible on, 3-240. Defaults per action: rgb_chromatic_split 8, "
                            + "whip_zoom_flash 10, ink_splatter_wipe 12, film_burn_leak 14, halftone_dissolve 10.",
                    },
                    ["maxShiftPx"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 100, ["default"] = 28,
                        ["description"] = "rgb_chromatic_split: peak red/cyan channel displacement in document pixels.",
                    },
                    ["accentColor"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 3, ["maxItems"] = 3,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "whip_zoom_flash: sRGB [red, green, blue] accent for the flash and the speed lines. Omit for a hot amber "
                            + "that still reads over a white frame.",
                    },
                    ["isCrimson"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "ink_splatter_wipe: true wipes with crimson paint as in the reference MV, false uses near-black comic ink.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False builds and validates the transition layers but writes nothing, so a client can inspect the reply "
                            + "before committing.",
                    },
                },
                ["required"] = new JsonArray("action", "cutFrame"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = true, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Validates one transition request, applies it to a copy of the saved package, and saves that copy
    /// when asked. Every parameter is checked here so a bad call fails with a message about the argument
    /// rather than a refused edit deeper in.
    /// </summary>
    private static async Task<JsonObject> CallGlitchTransitionAsync(JsonObject arguments)
    {
        string action = ReadGlitchTransitionString(arguments, "action") ?? throw new ArgumentException("'action' is required.");
        if (!GlitchTransitionDurations.TryGetValue(action, out int defaultDuration))
            throw new ArgumentException($"'action' must be one of {string.Join(", ", GlitchTransitionDurations.Keys)}; '{action}' was requested.");

        int cutFrame = ReadGlitchTransitionInteger(arguments, "cutFrame", int.MinValue);
        if (cutFrame is < 0 || cutFrame >= ProjectTimeline.MaxFrames)
            throw new ArgumentException($"'cutFrame' must be 0 through {ProjectTimeline.MaxFrames - 1}.");

        int durationFrames = ReadGlitchTransitionInteger(arguments, "durationFrames", defaultDuration);
        if (durationFrames is < 3 or > 240) throw new ArgumentException("'durationFrames' must be 3 through 240.");

        double maxShiftPx = ReadGlitchTransitionNumber(arguments, "maxShiftPx", 28);
        if (maxShiftPx is < 0 or > 100) throw new ArgumentException("'maxShiftPx' must be 0 through 100 document pixels.");
        var accent = ReadGlitchTransitionAccent(arguments);
        bool isCrimson = ReadGlitchTransitionFlag(arguments, "isCrimson", true);
        bool save = ReadGlitchTransitionFlag(arguments, "save", true);

        var snapshot = await LoadOpenProjectAsync();
        var before = snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
        var document = new EditorDocument(snapshot);
        bool applied = action switch
        {
            "rgb_chromatic_split" => GlitchTransitionLibrary.ApplyRgbChromaticSplit(document, cutFrame, durationFrames, maxShiftPx),
            "whip_zoom_flash" => GlitchTransitionLibrary.ApplyWhipZoomFlash(document, cutFrame, durationFrames, accent),
            "ink_splatter_wipe" => GlitchTransitionLibrary.ApplyInkSplatterWipe(document, cutFrame, durationFrames, isCrimson),
            "film_burn_leak" => GlitchTransitionLibrary.ApplyFilmBurnLeak(document, cutFrame, durationFrames),
            _ => GlitchTransitionLibrary.ApplyHalftoneDissolve(document, cutFrame, durationFrames),
        };
        if (!applied)
            throw new ArgumentException($"The {action} transition was refused and nothing was written: cutFrame must be 0–"
                + $"{ProjectTimeline.MaxFrames - 1}, durationFrames 3–240, and the generated layers must fit this document's pixel budget.");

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

        var tracks = updated.Manifest.Timeline?.Tracks ?? [];
        var addedIds = added.Select(layer => layer.Id).ToHashSet();
        var window = tracks.Where(track => addedIds.Contains(track.LayerId)).Select(track => (In: track.InFrame, Out: track.OutFrame)).ToArray();
        return TextResult(new JsonObject
        {
            ["tool"] = GlitchTransitionToolName,
            ["action"] = action,
            ["cutFrame"] = cutFrame,
            ["durationFrames"] = durationFrames,
            ["window"] = new JsonObject
            {
                ["firstFrame"] = window.Length == 0 ? cutFrame : window.Min(clip => clip.In),
                ["lastFrame"] = window.Length == 0 ? cutFrame : window.Max(clip => clip.Out) - 1,
                ["frames"] = window.Length == 0 ? 1 : window.Max(clip => clip.Out) - window.Min(clip => clip.In),
            },
            ["layers"] = new JsonArray(added.Select(layer => (JsonNode?)new JsonObject
            {
                ["id"] = ProjectValidator.Uuid(layer.Id),
                ["name"] = layer.Name,
                ["kind"] = layer.Adjustment is { } adjustment ? RawEnumText.Resolve<AdjustmentKind>(Enum.GetName(adjustment.Kind)!) : "raster",
            }).ToArray()),
            ["saved"] = save,
            ["projectPath"] = projectPath,
        }.ToJsonString());
    }

    private static string? ReadGlitchTransitionString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static int ReadGlitchTransitionInteger(JsonObject arguments, string name, int fallback)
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

    private static double ReadGlitchTransitionNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadGlitchTransitionFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    /// <summary>
    /// The optional sRGB accent, or null when the caller left it out. A supplied color must be three
    /// finite channels from 0 to 1 — the range the adjustment record validates.
    /// </summary>
    private static AdjustmentColor? ReadGlitchTransitionAccent(JsonObject arguments)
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
