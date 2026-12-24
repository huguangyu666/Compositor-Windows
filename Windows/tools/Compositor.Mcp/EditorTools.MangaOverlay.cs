using System.Globalization;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_manga_overlay</c> tool: one deterministic comic-book overlay per call, painted by
/// <see cref="MangaOverlayLibrary"/> — a Japanese concentration burst, American action streaks, a
/// halftone print screen, or a comic panel grid. The library closes the clip on
/// <c>[startFrame, endFrame)</c>, so the new layer renders on exactly the requested frames and the
/// pixels of a neighbouring shot are never touched.
/// <para>
/// Like <c>editor_time_remap</c> and <c>editor_export_video_hq</c> the tool runs inside this server and
/// needs no running editor: it reads the project opened with <c>open_project</c>, applies the preset on
/// a forked document, validates the manifest and saves with the same digest guard as the other package
/// tools, so an overlay never writes over a package that moved on disk since the client last read it.
/// </para>
/// <para>
/// This file extends the same <c>Program</c> partial class the other tool files extend
/// (<c>EditorTools.cs</c>, <c>EditorTools.VideoExport.cs</c>, <c>EditorTools.TimeRemap.cs</c>), so its
/// type is declared once and the tool just adds a definition and a dispatcher. Registering it takes
/// exactly two lines in <c>Program.cs</c>: <c>foreach (var tool in MangaOverlayTools())
/// ((JsonArray)result["tools"]!).Add(tool);</c> in <c>ToolsList</c>, and <c>if (name ==
/// MangaOverlayToolName) return await CallMangaOverlayAsync(arguments);</c> before the <c>editor_</c>
/// fallback in <c>CallToolAsync</c> — the fallback expects a live editor pipe and would otherwise
/// report an unknown live tool.
/// </para>
/// </summary>
public static partial class Program
{
    private const string MangaOverlayToolName = "editor_manga_overlay";

    /// <summary>The four presets, in the words the schema advertises.</summary>
    private static readonly string[] MangaOverlayEffects =
        ["radialSpeedLines", "directionalActionLines", "halftoneDotScreen", "comicPanelGrid"];

    /// <summary>The comic pages <see cref="MangaOverlayLibrary.ApplyComicPanelGrid"/> can draw.</summary>
    private static readonly string[] MangaPanelLayouts = ["2x2", "3-strip", "diagonal-split"];

    private static IEnumerable<JsonObject> MangaOverlayTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        static JsonObject Bounded(string type, double minimum, double maximum, double value, string description) => new()
        {
            ["type"] = type, ["minimum"] = minimum, ["maximum"] = maximum, ["default"] = value, ["description"] = description,
        };

        yield return new JsonObject
        {
            ["name"] = MangaOverlayToolName,
            ["description"] = "Drop one deterministic comic-book overlay over a shot and save it. The library paints premultiplied "
                + "pixels, so the result is an ordinary layer afterwards: reorder it, scale it, key it or delete it, and the whole "
                + "overlay is one undoable step. effects: radialSpeedLines is the Japanese concentration burst — a clear center at "
                + "centerX/centerY with lineCount ink needles racing outward and a fast rotation and brightness flicker keyed across the clip; "
                + "innerClearRadius sets how much of the frame the subject keeps. directionalActionLines is American action speed: "
                + "density streaks parallel to a pan at angleDeg (0 runs right, 90 down) that slide along that axis across the clip. "
                + "halftoneDotScreen lays a 15-degree print screen of ink dots at dotSpacing, swelling toward the frame edges, over "
                + "the shot at opacity. comicPanelGrid cuts the frame with black comic gutters per layout — 2x2, 3-strip or "
                + "diagonal-split — where only the internal dividers take the hand-drawn slantDeg and the outer frame stays square, "
                + "so no corner is ever uncovered. color {red,green,blue} 0–1 recolors the two line effects and defaults to paper "
                + "white, which reads over dark, crimson-lit frames; the print screen and the panel frame use comic ink. "
                + "Every call clips strictly to [startFrame, endFrame), so frames before or after are byte-identical to the "
                + "untouched shot. Refusals are explicit and write nothing: a span shorter than two frames, an argument outside its "
                + "advertised range, an unknown layout, or a canvas the document pixel budget cannot afford. Reads the project opened "
                + "with open_project and saves one atomic manifest write; no running editor is needed. Call get_project_state "
                + "afterwards: the new layer is on top and its track spans exactly the requested range.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["effect"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(MangaOverlayEffects
                            .Select(effect => (JsonNode?)JsonValue.Create(effect)).ToArray()),
                        ["description"] = "radialSpeedLines, directionalActionLines, halftoneDotScreen or comicPanelGrid. "
                            + "Each effect reads only its own fields; the others are ignored.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0,
                        ["maximum"] = ProjectTimeline.MaxFrames - MangaOverlayLibrary.MinimumClipFrames,
                        ["description"] = "First frame the overlay is visible on, inclusive.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = MangaOverlayLibrary.MinimumClipFrames,
                        ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "Frame the overlay ends before, exclusive. The clip is [startFrame, endFrame) and must "
                            + $"hold at least {MangaOverlayLibrary.MinimumClipFrames} frames.",
                    },
                    ["centerX"] = Bounded("number", 0, 1, MangaOverlayLibrary.DefaultCenterFrac,
                        "radialSpeedLines: vanishing point as a fraction of the canvas width."),
                    ["centerY"] = Bounded("number", 0, 1, MangaOverlayLibrary.DefaultCenterFrac,
                        "radialSpeedLines: vanishing point as a fraction of the canvas height."),
                    ["lineCount"] = Bounded("integer", MangaOverlayLibrary.MinLineCount, MangaOverlayLibrary.MaxLineCount,
                        MangaOverlayLibrary.DefaultLineCount, "radialSpeedLines: number of rays around the burst."),
                    ["innerClearRadius"] = Bounded("number", MangaOverlayLibrary.MinInnerClearRadiusFrac,
                        MangaOverlayLibrary.MaxInnerClearRadiusFrac, MangaOverlayLibrary.DefaultInnerClearRadiusFrac,
                        "radialSpeedLines: radius of the clear center as a fraction of the short canvas side."),
                    ["angleDeg"] = Field("number",
                        "directionalActionLines: travel direction in degrees, clockwise and 0 pointing right; 45 is a down-right whip."),
                    ["density"] = Bounded("integer", MangaOverlayLibrary.MinDensity, MangaOverlayLibrary.MaxDensity,
                        MangaOverlayLibrary.DefaultDensity, "directionalActionLines: number of streaks across the frame."),
                    ["dotSpacing"] = Bounded("integer", MangaOverlayLibrary.MinDotSpacingPx, MangaOverlayLibrary.MaxDotSpacingPx,
                        MangaOverlayLibrary.DefaultDotSpacingPx,
                        "halftoneDotScreen: screen pitch in document pixels; smaller is a finer screen."),
                    ["opacity"] = Bounded("number", 0, 1, MangaOverlayLibrary.DefaultOpacity,
                        "halftoneDotScreen: layer opacity, greater than 0 through 1. 0.35 textures the shot without hiding it."),
                    ["layout"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(MangaPanelLayouts
                            .Select(layout => (JsonNode?)JsonValue.Create(layout)).ToArray()),
                        ["default"] = MangaOverlayLibrary.DefaultLayout,
                        ["description"] = "comicPanelGrid: 2x2 quarters the page, 3-strip stacks three strips, diagonal-split cuts "
                            + "two panels along the frame diagonal.",
                    },
                    ["gutter"] = Bounded("integer", MangaOverlayLibrary.MinGutterPx, MangaOverlayLibrary.MaxGutterPx,
                        MangaOverlayLibrary.DefaultGutterPx,
                        "comicPanelGrid: gutter and outer-frame width in document pixels, at most a third of the short canvas side."),
                    ["slantDeg"] = Bounded("number", -MangaOverlayLibrary.MaxSlantDeg, MangaOverlayLibrary.MaxSlantDeg,
                        MangaOverlayLibrary.DefaultSlantDeg,
                        "comicPanelGrid: hand-drawn slant of the internal dividers; the outer frame ignores it."),
                    ["color"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["description"] = "Optional sRGB ink for radialSpeedLines and directionalActionLines; defaults to paper white.",
                        ["properties"] = new JsonObject
                        {
                            ["red"] = Bounded("number", 0, 1, 0.97, "Red channel."),
                            ["green"] = Bounded("number", 0, 1, 0.97, "Green channel."),
                            ["blue"] = Bounded("number", 0, 1, 1.0, "Blue channel."),
                        },
                        ["required"] = new JsonArray("red", "green", "blue"),
                        ["additionalProperties"] = false,
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False builds and validates the overlay layer but writes nothing, so a client can inspect "
                            + "the reply before committing.",
                    },
                },
                ["required"] = new JsonArray("effect", "startFrame", "endFrame"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    private static async Task<JsonObject> CallMangaOverlayAsync(JsonObject arguments)
    {
        string effectText = ReadMangaOverlayString(arguments, "effect")
            ?? throw new ArgumentException("Pass an effect: " + string.Join(", ", MangaOverlayEffects) + ".");
        string effect = MangaOverlayEffectName(effectText)
            ?? throw new ArgumentException($"'{effectText}' is not a manga overlay effect; use "
                + string.Join(", ", MangaOverlayEffects) + ".");
        int startFrame = ReadMangaOverlayInteger(arguments, "startFrame", 0);
        int endFrame = ReadMangaOverlayInteger(arguments, "endFrame", startFrame + MangaOverlayLibrary.MinimumClipFrames);
        bool save = ReadMangaOverlayFlag(arguments, "save", true);
        var color = ReadMangaOverlayColor(arguments, "color");

        var snapshot = await LoadOpenProjectAsync();
        string project = projectPath ?? throw new ArgumentException("No project is open. Call open_project first.");

        // The library refuses rather than repairs, so a refused call leaves this fork untouched and
        // nothing is ever written back to the package.
        var document = new EditorDocument(snapshot);
        ProjectLayerRecord? layer = effect switch
        {
            "radialSpeedLines" => MangaOverlayLibrary.ApplyRadialSpeedLines(document, startFrame, endFrame,
                ReadMangaOverlayNumber(arguments, "centerX", MangaOverlayLibrary.DefaultCenterFrac),
                ReadMangaOverlayNumber(arguments, "centerY", MangaOverlayLibrary.DefaultCenterFrac),
                ReadMangaOverlayInteger(arguments, "lineCount", MangaOverlayLibrary.DefaultLineCount),
                ReadMangaOverlayNumber(arguments, "innerClearRadius", MangaOverlayLibrary.DefaultInnerClearRadiusFrac),
                color),
            "directionalActionLines" => MangaOverlayLibrary.ApplyDirectionalActionLines(document, startFrame, endFrame,
                ReadMangaOverlayNumber(arguments, "angleDeg", MangaOverlayLibrary.DefaultAngleDeg),
                ReadMangaOverlayInteger(arguments, "density", MangaOverlayLibrary.DefaultDensity),
                color),
            "halftoneDotScreen" => MangaOverlayLibrary.ApplyHalftoneDotScreen(document, startFrame, endFrame,
                ReadMangaOverlayInteger(arguments, "dotSpacing", MangaOverlayLibrary.DefaultDotSpacingPx),
                ReadMangaOverlayNumber(arguments, "opacity", MangaOverlayLibrary.DefaultOpacity)),
            _ => MangaOverlayLibrary.ApplyComicPanelGrid(document, startFrame, endFrame,
                ReadMangaOverlayString(arguments, "layout") ?? MangaOverlayLibrary.DefaultLayout,
                ReadMangaOverlayInteger(arguments, "gutter", MangaOverlayLibrary.DefaultGutterPx),
                ReadMangaOverlayNumber(arguments, "slantDeg", MangaOverlayLibrary.DefaultSlantDeg)),
        };
        if (layer is null)
            throw new ArgumentException($"The {effect} overlay was refused and nothing was written: {MangaOverlayRefusal(effect)}");

        var applied = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(applied.Manifest);
        var track = applied.Manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layer.Id);
        // The overlay's own PNG is new on disk, so it must be encoded even though every other asset in
        // the package is already there with these bytes.
        if (save) await SaveAsync(applied, layer.ImageFile is { } written ? new HashSet<string> { written } : null);

        return TextResult(new JsonObject
        {
            ["tool"] = MangaOverlayToolName,
            ["effect"] = effect,
            ["layerId"] = ProjectValidator.Uuid(layer.Id),
            ["layerName"] = layer.Name,
            ["inFrame"] = track?.InFrame ?? startFrame,
            ["outFrame"] = track?.OutFrame ?? endFrame,
            ["frames"] = (track?.OutFrame ?? endFrame) - (track?.InFrame ?? startFrame),
            ["layerCount"] = applied.Manifest.Layers.Count,
            ["canvas"] = new JsonObject { ["width"] = applied.Manifest.Width, ["height"] = applied.Manifest.Height },
            ["saved"] = save,
            ["projectPath"] = project,
            ["note"] = save
                ? "Saved with the package tools' digest guard. Reopen the project in the editor if it is open with unsaved changes."
                : "Dry run: the overlay layer was generated and validated but nothing was written.",
        }.ToJsonString());
    }

    /// <summary>The canonical effect name, or <see langword="null"/> when the text names no preset.</summary>
    private static string? MangaOverlayEffectName(string? effect) => effect?.Trim().ToLowerInvariant() switch
    {
        "radialspeedlines" or "radial" or "radial-speed-lines" or "speedlines" or "speed-lines" => "radialSpeedLines",
        "directionalactionlines" or "directionalspeedlines" or "directional" or "actionlines" or "action-lines" => "directionalActionLines",
        "halftonedotscreen" or "halftone" or "dotscreen" or "dot-screen" or "dots" => "halftoneDotScreen",
        "comicpanelgrid" or "comicpanel" or "comic-panel" or "panelgrid" or "panels" or "panel" => "comicPanelGrid",
        _ => null,
    };

    /// <summary>The exact limits a refused call broke, so the client can fix the arguments in one round.</summary>
    private static string MangaOverlayRefusal(string effect) => effect switch
    {
        "radialSpeedLines" =>
            $"the span must hold {MangaOverlayLibrary.MinimumClipFrames}–{ProjectTimeline.MaxFrames} frames inside the timeline, "
            + "centerX and centerY must be fractions from 0 to 1, "
            + $"lineCount {MangaOverlayLibrary.MinLineCount}–{MangaOverlayLibrary.MaxLineCount}, "
            + $"innerClearRadius {FractionRange(MangaOverlayLibrary.MinInnerClearRadiusFrac, MangaOverlayLibrary.MaxInnerClearRadiusFrac)}, "
            + "every color channel from 0 to 1, and the canvas must fit the document pixel budget.",
        "directionalActionLines" =>
            $"the span must hold {MangaOverlayLibrary.MinimumClipFrames}–{ProjectTimeline.MaxFrames} frames inside the timeline, "
            + "angleDeg must be finite, "
            + $"density {MangaOverlayLibrary.MinDensity}–{MangaOverlayLibrary.MaxDensity}, "
            + "every color channel from 0 to 1, and the canvas must fit the document pixel budget.",
        "halftoneDotScreen" =>
            $"the span must hold {MangaOverlayLibrary.MinimumClipFrames}–{ProjectTimeline.MaxFrames} frames inside the timeline, "
            + $"dotSpacing {MangaOverlayLibrary.MinDotSpacingPx}–{MangaOverlayLibrary.MaxDotSpacingPx} pixels, "
            + "opacity greater than 0 through 1, and the canvas must fit the document pixel budget.",
        _ =>
            $"the span must hold {MangaOverlayLibrary.MinimumClipFrames}–{ProjectTimeline.MaxFrames} frames inside the timeline, layout "
            + "must be one of " + string.Join(", ", MangaPanelLayouts) + ", "
            + $"gutter {MangaOverlayLibrary.MinGutterPx}–{MangaOverlayLibrary.MaxGutterPx} pixels and at most a third of the short "
            + $"canvas side, slantDeg -{FractionRange(MangaOverlayLibrary.MaxSlantDeg, MangaOverlayLibrary.MaxSlantDeg)} degrees, "
            + "and the canvas must fit the document pixel budget.",
    };

    /// <summary>A culture-stable "min–max" pair for the reply text.</summary>
    private static string FractionRange(double minimum, double maximum) =>
        string.Create(CultureInfo.InvariantCulture, $"{minimum}–{maximum}");

    private static string? ReadMangaOverlayString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static int ReadMangaOverlayInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 14.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && Math.Abs(number - Math.Round(number)) < 1e-9) return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadMangaOverlayNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number) && double.IsFinite(number)) return number;
            // Clients routinely serialize a whole number as 22 rather than 22.0; both mean the same angle.
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide)) return wide;
        }
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadMangaOverlayFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    /// <summary>The optional ink color: all three channels, or nothing at all.</summary>
    private static AdjustmentColor? ReadMangaOverlayColor(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is not JsonObject color
            || !TryReadChannel(color["red"], out double red)
            || !TryReadChannel(color["green"], out double green)
            || !TryReadChannel(color["blue"], out double blue))
            throw new ArgumentException($"'{name}' must be an object with red, green and blue channels from 0 to 1.");
        return new AdjustmentColor(red, green, blue);
    }

    /// <summary>One 0–1 color channel, accepting the integer spelling a client may send for 0 or 1.</summary>
    private static bool TryReadChannel(JsonNode? node, out double channel)
    {
        channel = 0;
        if (node is not JsonValue value) return false;
        if (value.TryGetValue(out double number)) channel = number;
        else if (value.TryGetValue(out int integer)) channel = integer;
        else if (value.TryGetValue(out long wide)) channel = wide;
        else return false;
        return double.IsFinite(channel) && channel is >= 0 and <= 1;
    }
}
