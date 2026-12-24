using System.Globalization;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_atmosphere_backdrop</c> tool: one AE grade procedural atmosphere plate per call,
/// rasterized by <see cref="AtmosphereBackdropLibrary"/> — a cyberpunk neon grid horizon, a
/// hyperspace starfield jump, a volumetric smoke stack, or a cinematic gradient sky. Nothing is
/// downloaded and no editor process is needed: the tool reads the <c>.comp</c> package named by
/// <c>projectPath</c>, applies the plate on a forked document, validates the manifest and saves it
/// with the same digest guard the other package tools use, so a package another writer moved on disk
/// since it was read is refused instead of overwritten.
/// <para>
/// The library closes every clip on <c>[startFrame, endFrame)</c>, so the new layers render on
/// exactly the requested frames and the pixels of a neighbouring shot are never touched. The whole
/// plate is one undoable step in the editor, and a refused request writes nothing at all.
/// </para>
/// <para>
/// This file declares the <c>EditorTools</c> partial class the way <c>EditorTools.FilmLut.cs</c> does,
/// so a server that keeps its catalog elsewhere can list and dispatch the tool without duplicating
/// the schema or the argument reading. Registering it takes two lines in <c>Program.cs</c>: the
/// <c>foreach (var tool in EditorTools.AtmosphereBackdropTools())</c> loop that appends to
/// <c>result["tools"]</c> in <c>ToolsList</c>, and
/// <c>if (name == EditorTools.AtmosphereBackdropToolName) return await EditorTools.CallAtmosphereBackdropAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c>, because that fallback expects a live
/// editor pipe and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string AtmosphereBackdropToolName = "editor_atmosphere_backdrop";

    /// <summary>The four plates, in the words the schema advertises.</summary>
    public static readonly string[] AtmosphereBackdrops =
        ["cyberpunkGridHorizon", "hyperspaceStarfield", "volumetricSmoke", "cinemaGradientSky"];

    /// <summary>
    /// The tool's schema, kept apart from <see cref="CallAtmosphereBackdropAsync"/> so a catalog in
    /// another file can list the tool without repeating the description.
    /// </summary>
    public static IEnumerable<JsonObject> AtmosphereBackdropTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        static JsonObject Bounded(string type, double minimum, double maximum, double value, string description) => new()
        {
            ["type"] = type, ["minimum"] = minimum, ["maximum"] = maximum, ["default"] = value, ["description"] = description,
        };
        static JsonObject Color(string description) => new()
        {
            ["type"] = "object",
            ["description"] = description,
            ["properties"] = new JsonObject
            {
                ["red"] = Bounded("number", 0, 1, .5, "Red channel."),
                ["green"] = Bounded("number", 0, 1, .5, "Green channel."),
                ["blue"] = Bounded("number", 0, 1, .5, "Blue channel."),
            },
            ["required"] = new JsonArray("red", "green", "blue"),
            ["additionalProperties"] = false,
        };

        yield return new JsonObject
        {
            ["name"] = AtmosphereBackdropToolName,
            ["description"] = "Lay one film grade procedural atmosphere plate over a shot of a saved .comp project, then save it. "
                + "The plate is generated from arithmetic — no stock footage, no download, no running editor — and the result is "
                + "ordinary layers afterwards: reorder them, retime them, grade them or delete them, and one Undo removes the whole "
                + "backdrop. backdrops: cyberpunkGridHorizon is a violet night sky under a sliced neon sun, with a three-dimensional "
                + "grid floor whose rows rush toward the camera across the clip (horizonFrac places the horizon, accentColor tints "
                + "the neon). hyperspaceStarfield is a nebula void whose seeded stars stream outward from the jump point on two "
                + "sheets moving at different speeds (starCount, seed). volumetricSmoke stacks three soft fractal smoke volumes that "
                + "drift past each other in parallax over the shot (color, opacity, seed). cinemaGradientSky paints a smooth two "
                + "color sky with a dithered film curve, and with animateShift a warmed palette crossfades in and back out through "
                + "the clip (topColor, bottomColor, animateShift). Every clip is closed on [startFrame, endFrame), so frames before "
                + "or after are byte identical to the untouched shot. Refusals are explicit and write nothing: a span shorter than "
                + "two frames, a star count outside its range, a color channel outside 0-1, or a canvas the document pixel budget "
                + "cannot afford. A NaN or infinite number falls back to its documented default instead of poisoning the pixels. "
                + "Reads and saves the package in this server, so get_project_state afterwards shows the new layers.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to add the plate to."),
                    ["backdrop"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(AtmosphereBackdrops.Select(backdrop => (JsonNode?)JsonValue.Create(backdrop)).ToArray()),
                        ["description"] = "cyberpunkGridHorizon, hyperspaceStarfield, volumetricSmoke or cinemaGradientSky. "
                            + "Each plate reads only its own fields; the others are ignored.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0,
                        ["maximum"] = ProjectTimeline.MaxFrames - AtmosphereBackdropLibrary.MinimumClipFrames,
                        ["description"] = "First frame the plate is visible on, inclusive.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = AtmosphereBackdropLibrary.MinimumClipFrames,
                        ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "Frame the plate ends before, exclusive. The clip is [startFrame, endFrame) and must hold "
                            + $"at least {AtmosphereBackdropLibrary.MinimumClipFrames} frames.",
                    },
                    ["horizonFrac"] = Bounded("number", AtmosphereBackdropLibrary.MinHorizonFrac,
                        AtmosphereBackdropLibrary.MaxHorizonFrac, AtmosphereBackdropLibrary.DefaultHorizonFrac,
                        "cyberpunkGridHorizon: horizon height as a fraction of the canvas height; lower puts the grid higher in frame."),
                    ["accentColor"] = Color("cyberpunkGridHorizon: neon accent for the grid, the horizon glow and the sun's rim; "
                        + "defaults to cyan, which reads as a cyberpunk night on any grade."),
                    ["starCount"] = Bounded("integer", AtmosphereBackdropLibrary.MinStarCount, AtmosphereBackdropLibrary.MaxStarCount,
                        AtmosphereBackdropLibrary.DefaultStarCount,
                        "hyperspaceStarfield: stars on the far sheet; the near sheet carries a sixth as many long streaks."),
                    ["seed"] = Field("integer", "hyperspaceStarfield and volumetricSmoke: deterministic seed. The same seed reproduces "
                        + "the same stars, volumes and drift."),
                    ["color"] = Color("volumetricSmoke: sRGB tint of the volumes; defaults to a dark crimson that sits over a lit shot."),
                    ["opacity"] = Bounded("number", AtmosphereBackdropLibrary.MinSmokeOpacity, AtmosphereBackdropLibrary.MaxSmokeOpacity,
                        AtmosphereBackdropLibrary.DefaultSmokeOpacity,
                        "volumetricSmoke: opacity of the densest volume; the other two are lighter shares of it."),
                    ["topColor"] = Color("cinemaGradientSky: sky color at the top of the frame. Required for that backdrop."),
                    ["bottomColor"] = Color("cinemaGradientSky: sky color at the bottom of the frame. Required for that backdrop."),
                    ["animateShift"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "cinemaGradientSky: false paints one static gradient instead of crossfading a warmed palette.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False builds and validates the plate but writes nothing, so a client can inspect the "
                            + "reply before committing.",
                    },
                },
                ["required"] = new JsonArray("projectPath", "backdrop", "startFrame", "endFrame"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Runs the tool. The package is read, the plate is applied to a fork of the document, the manifest
    /// is validated, and (unless <c>save</c> is false) the package is written atomically with the
    /// digest it carried before it was read. Every refusal happens before the document is touched, so
    /// a failed call leaves the project exactly as it was.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing, malformed, names an unknown backdrop,
    /// or the library refused the canvas, the range or a color.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the resulting manifest is invalid.</exception>
    /// <exception cref="IOException">The package cannot be read or written.</exception>
    public static async Task<JsonObject> CallAtmosphereBackdropAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadAtmosphereString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to add the plate to.");
        string requested = ReadAtmosphereString(arguments, "backdrop")
            ?? throw new ArgumentException("Pass a backdrop: " + string.Join(", ", AtmosphereBackdrops) + ".");
        string backdrop = AtmosphereBackdropName(requested)
            ?? throw new ArgumentException($"'{requested}' is not an atmosphere backdrop; use "
                + string.Join(", ", AtmosphereBackdrops) + ".");
        int startFrame = ReadAtmosphereInteger(arguments, "startFrame", 0);
        int endFrame = ReadAtmosphereInteger(arguments, "endFrame", startFrame + AtmosphereBackdropLibrary.MinimumClipFrames);
        bool save = ReadAtmosphereFlag(arguments, "save", true);

        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");

        // Capture the package before reading it: a writer racing this call makes the save refuse rather
        // than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var existing = snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
        var document = new EditorDocument(snapshot);

        ProjectLayerRecord? created = backdrop switch
        {
            "cyberpunkGridHorizon" => AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(document, startFrame, endFrame,
                ReadAtmosphereNumber(arguments, "horizonFrac", AtmosphereBackdropLibrary.DefaultHorizonFrac),
                ReadAtmosphereColor(arguments, "accentColor")),
            "hyperspaceStarfield" => AtmosphereBackdropLibrary.ApplyHyperspaceStarfield(document, startFrame, endFrame,
                ReadAtmosphereInteger(arguments, "starCount", AtmosphereBackdropLibrary.DefaultStarCount),
                ReadAtmosphereInteger(arguments, "seed", AtmosphereBackdropLibrary.DefaultSeed)),
            "volumetricSmoke" => AtmosphereBackdropLibrary.ApplyVolumetricSmokeLayer(document, startFrame, endFrame,
                ReadAtmosphereColor(arguments, "color"),
                ReadAtmosphereNumber(arguments, "opacity", AtmosphereBackdropLibrary.DefaultSmokeOpacity),
                ReadAtmosphereInteger(arguments, "seed", AtmosphereBackdropLibrary.DefaultSeed)),
            _ => AtmosphereBackdropLibrary.ApplyCinemaGradientSky(document, startFrame, endFrame,
                ReadAtmosphereColor(arguments, "topColor") ?? throw new ArgumentException("cinemaGradientSky needs topColor {red,green,blue}."),
                ReadAtmosphereColor(arguments, "bottomColor") ?? throw new ArgumentException("cinemaGradientSky needs bottomColor {red,green,blue}."),
                ReadAtmosphereFlag(arguments, "animateShift", true)),
        };
        if (created is null)
            throw new ArgumentException($"The {backdrop} plate was refused and nothing was written: {AtmosphereBackdropRefusal(backdrop)}");

        var applied = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(applied.Manifest);

        var added = applied.Manifest.Layers.Where(layer => !existing.Contains(layer.Id)).ToArray();
        var tracks = applied.Manifest.Timeline?.Tracks ?? [];
        if (save)
        {
            // Everything the package already held is still on disk with these bytes; only the plate's
            // new PNGs have to be encoded. Passing the new files here instead (as rewritten) would skip
            // exactly the assets the manifest is about to name.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(applied, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        var layerIds = new JsonArray(added.Select(layer => (JsonNode?)JsonValue.Create(ProjectValidator.Uuid(layer.Id))).ToArray());
        var layerNames = new JsonArray(added.Select(layer => (JsonNode?)JsonValue.Create(layer.Name)).ToArray());
        var clip = tracks.FirstOrDefault(track => track.LayerId == added[0].Id);
        var result = new JsonObject
        {
            ["tool"] = AtmosphereBackdropToolName,
            ["backdrop"] = backdrop,
            ["projectPath"] = projectPath,
            ["layerIds"] = layerIds,
            ["layerNames"] = layerNames,
            ["createdLayerId"] = ProjectValidator.Uuid(created.Id),
            ["createdLayerName"] = created.Name,
            ["inFrame"] = clip?.InFrame ?? startFrame,
            ["outFrame"] = clip?.OutFrame ?? endFrame,
            ["frames"] = (clip?.OutFrame ?? endFrame) - (clip?.InFrame ?? startFrame),
            ["layerCount"] = applied.Manifest.Layers.Count,
            ["canvas"] = new JsonObject { ["width"] = applied.Manifest.Width, ["height"] = applied.Manifest.Height },
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. The plate's layers are on top of the stack and their clips span exactly the requested range. Reopen the project in the editor if it is open with unsaved changes."
                : "Dry run: the plate was generated and the manifest validated, but nothing was written.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.ToJsonString() }),
        };
    }

    /// <summary>The canonical backdrop name, or <see langword="null"/> when the text names no plate.</summary>
    private static string? AtmosphereBackdropName(string? backdrop) => backdrop?.Trim().ToLowerInvariant() switch
    {
        "cyberpunkgridhorizon" or "cyberpunk" or "cyberpunk-grid" or "grid" or "neongrid" or "neon-grid" => "cyberpunkGridHorizon",
        "hyperspacestarfield" or "hyperspace" or "starfield" or "stars" or "warp" => "hyperspaceStarfield",
        "volumetricsmoke" or "volumetrics" or "smoke" or "fog" or "haze" => "volumetricSmoke",
        "cinemagradientsky" or "cinemagradient" or "gradient" or "gradientsky" or "sky" => "cinemaGradientSky",
        _ => null,
    };

    /// <summary>The exact limits a refused call broke, so the client can fix the arguments in one round.</summary>
    private static string AtmosphereBackdropRefusal(string backdrop) => backdrop switch
    {
        "cyberpunkGridHorizon" =>
            $"the span must hold {AtmosphereBackdropLibrary.MinimumClipFrames}–{ProjectTimeline.MaxFrames} frames inside the timeline, "
            + $"horizonFrac {FractionRange(AtmosphereBackdropLibrary.MinHorizonFrac, AtmosphereBackdropLibrary.MaxHorizonFrac)}, "
            + "every accent channel from 0 to 1, and the canvas must fit the document pixel budget.",
        "hyperspaceStarfield" =>
            $"the span must hold {AtmosphereBackdropLibrary.MinimumClipFrames}–{ProjectTimeline.MaxFrames} frames inside the timeline, "
            + $"starCount {AtmosphereBackdropLibrary.MinStarCount}–{AtmosphereBackdropLibrary.MaxStarCount}, "
            + "and the canvas must fit the document pixel budget.",
        "volumetricSmoke" =>
            $"the span must hold {AtmosphereBackdropLibrary.MinimumClipFrames}–{ProjectTimeline.MaxFrames} frames inside the timeline, "
            + "every smoke channel from 0 to 1, "
            + $"opacity {FractionRange(AtmosphereBackdropLibrary.MinSmokeOpacity, AtmosphereBackdropLibrary.MaxSmokeOpacity)}, "
            + "and the canvas must fit the document pixel budget.",
        _ =>
            $"the span must hold {AtmosphereBackdropLibrary.MinimumClipFrames}–{ProjectTimeline.MaxFrames} frames inside the timeline, "
            + "topColor and bottomColor must each carry red, green and blue from 0 to 1, "
            + "and the canvas must fit the document pixel budget.",
    };

    /// <summary>A culture-stable "min–max" pair for the reply text.</summary>
    private static string FractionRange(double minimum, double maximum) =>
        string.Create(CultureInfo.InvariantCulture, $"{minimum}–{maximum}");

    private static string? ReadAtmosphereString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadAtmosphereInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 48.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && double.IsFinite(number) && Math.Abs(number - Math.Round(number)) < 1e-9)
                return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadAtmosphereNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number) && double.IsFinite(number)) return number;
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide)) return wide;
        }
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadAtmosphereFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    /// <summary>The optional sRGB color: all three channels, or nothing at all.</summary>
    private static AdjustmentColor? ReadAtmosphereColor(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is not JsonObject color
            || !TryReadAtmosphereChannel(color["red"], out double red)
            || !TryReadAtmosphereChannel(color["green"], out double green)
            || !TryReadAtmosphereChannel(color["blue"], out double blue))
            throw new ArgumentException($"'{name}' must be an object with red, green and blue channels from 0 to 1.");
        return new AdjustmentColor(red, green, blue);
    }

    /// <summary>One 0–1 color channel, accepting the integer spelling a client may send for 0 or 1.</summary>
    private static bool TryReadAtmosphereChannel(JsonNode? node, out double channel)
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
