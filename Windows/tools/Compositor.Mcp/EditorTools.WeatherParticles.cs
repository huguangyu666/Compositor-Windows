using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_weather_particles</c> tool: one blockbuster weather or ember look per call, authored
/// by <see cref="WeatherAndEmbersLibrary"/> as a native v26 particle adjustment layer — a wind-slanted
/// rain storm, drifting snow, rising fire embers, falling sakura petals, or a high-frequency electric
/// spark jet. Nothing is downloaded and no editor process is needed: the tool reads the <c>.comp</c>
/// package named by <c>projectPath</c>, applies the preset on a forked document, validates the
/// manifest and saves it with the same digest guard the other package tools use, so a package another
/// writer moved on disk since it was read is refused instead of overwritten.
/// <para>
/// The library closes the clip on <c>[startFrame, endFrame)</c>, so the particles render on exactly
/// the requested frames and the pixels of a neighboring shot are never touched. The whole preset is
/// one undoable step in the editor, and a refused request writes nothing at all.
/// </para>
/// <para>
/// This file declares the <c>EditorTools</c> partial class the way <c>EditorTools.Atmosphere.cs</c>
/// does, so a server that keeps its catalog elsewhere can list and dispatch the tool without
/// duplicating the schema or the argument reading. Registering it takes two lines in
/// <c>Program.cs</c>: the <c>foreach (var tool in EditorTools.WeatherParticlesTools())</c> loop that
/// appends to <c>result["tools"]</c> in <c>ToolsList</c>, and
/// <c>if (name == EditorTools.WeatherParticlesToolName) return await EditorTools.CallWeatherParticlesAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c>, because that fallback expects a live
/// editor pipe and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string WeatherParticlesToolName = "editor_weather_particles";

    /// <summary>The five presets, in the words the schema advertises.</summary>
    public static readonly string[] WeatherParticlePresets =
        [.. Enum.GetValues<WeatherParticlePreset>().Select(WeatherPresetText)];

    /// <summary>
    /// The tool's schema, kept apart from <see cref="CallWeatherParticlesAsync"/> so a catalog in
    /// another file can list the tool without repeating the description.
    /// </summary>
    public static IEnumerable<JsonObject> WeatherParticlesTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        static JsonObject Bounded(string type, double minimum, double maximum, double value, string description) => new()
        {
            ["type"] = type, ["minimum"] = minimum, ["maximum"] = maximum, ["default"] = value, ["description"] = description,
        };

        yield return new JsonObject
        {
            ["name"] = WeatherParticlesToolName,
            ["description"] = "Lay one blockbuster weather or ember preset over a shot of a saved .comp project, then save it. "
                + "The look arrives as one native particle adjustment layer — no download, no running editor — and the result is "
                + "an ordinary layer afterwards: lower its opacity, retime it, delete it, and one Undo removes the whole preset. "
                + "The layer's particles move from the clip's own time base, so the field is already populated on the first frame "
                + "of the window and every later frame shows it advanced. presets: rainStorm is a wind-bent curtain of thin, fast rain "
                + "streaks entering from the top edge and steepening under gravity; snowfallDrift is slow soft flakes with a wide wind "
                + "cone and a strong sway, so the snow drifts instead of dropping straight down; fireEmbers launches tiny hot cinders "
                + "upward from below the bottom edge, decelerating in the updraft and flickering as they wisp; sakuraPetals tumbles "
                + "spinning rose blossoms down on a light breeze with a long life; electricSparks fires a tight, high-frequency spark jet "
                + "out of the frame center that arcs over and rains back down. Every preset alpha-blends rather than screens, so it still "
                + "reads on a blown-out sky, and its palette is baked in rather than guessed from the plate. The clip is closed on "
                + "[startFrame, endFrame), so frames before or after are byte identical to the untouched shot, and the same arguments "
                + "always author the same settings. Refusals are explicit and write nothing: a span shorter than two frames, a canvas "
                + "outside the layer limits, an intensity outside 0-1, or a document that would not validate. Reads and saves the "
                + "package in this server, so get_project_state afterwards shows the new layer.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to add the weather to."),
                    ["preset"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(WeatherParticlePresets.Select(preset => (JsonNode?)JsonValue.Create(preset)).ToArray()),
                        ["description"] = "rainStorm, snowfallDrift, fireEmbers, sakuraPetals or electricSparks.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0,
                        ["maximum"] = ProjectTimeline.MaxFrames - WeatherAndEmbersLibrary.MinimumClipFrames,
                        ["description"] = "First frame the weather is visible on, inclusive.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = WeatherAndEmbersLibrary.MinimumClipFrames,
                        ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "Frame the weather ends before, exclusive. The clip is [startFrame, endFrame) and must hold "
                            + $"at least {WeatherAndEmbersLibrary.MinimumClipFrames} frames.",
                    },
                    ["intensity"] = Bounded("number", WeatherAndEmbersLibrary.MinIntensity, WeatherAndEmbersLibrary.MaxIntensity,
                        WeatherAndEmbersLibrary.DefaultIntensity,
                        "Emission strength: 0 holds the clip open but emits nothing, 1 is a full-strength storm."),
                    ["seed"] = Field("integer", "Deterministic particle seed. The same seed reproduces the same particles; the "
                        + $"default is {WeatherAndEmbersLibrary.DefaultSeed}."),
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False builds and validates the preset but writes nothing, so a client can inspect the "
                            + "reply before committing.",
                    },
                },
                ["required"] = new JsonArray("projectPath", "preset", "startFrame", "endFrame"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Runs the tool. The package is read, the preset is applied to a fork of the document, the
    /// manifest is validated, and (unless <c>save</c> is false) the package is written atomically with
    /// the digest it carried before it was read. Every refusal happens before the document is touched,
    /// so a failed call leaves the project exactly as it was.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing, malformed, names an unknown preset,
    /// or the library refused the window.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the resulting manifest is invalid.</exception>
    /// <exception cref="IOException">The package cannot be read or written.</exception>
    public static async Task<JsonObject> CallWeatherParticlesAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadWeatherString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to add the weather to.");
        string requested = ReadWeatherString(arguments, "preset")
            ?? throw new ArgumentException("Pass a preset: " + string.Join(", ", WeatherParticlePresets) + ".");
        if (!TryWeatherPreset(requested, out var preset))
            throw new ArgumentException($"'{requested}' is not a weather preset; use " + string.Join(", ", WeatherParticlePresets) + ".");

        int startFrame = ReadWeatherInteger(arguments, "startFrame", 0);
        int endFrame = ReadWeatherInteger(arguments, "endFrame", startFrame + WeatherAndEmbersLibrary.MinimumClipFrames);
        double intensity = ReadWeatherNumber(arguments, "intensity", WeatherAndEmbersLibrary.DefaultIntensity);
        if (!double.IsFinite(intensity) || intensity is < WeatherAndEmbersLibrary.MinIntensity or > WeatherAndEmbersLibrary.MaxIntensity)
            throw new ArgumentException("'intensity' must be a finite number from 0 to 1.");
        int seed = ReadWeatherInteger(arguments, "seed", WeatherAndEmbersLibrary.DefaultSeed);
        bool save = ReadWeatherFlag(arguments, "save", true);

        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");

        // Capture the package before reading it: a writer racing this call makes the save refuse rather
        // than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var existing = snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
        var document = new EditorDocument(snapshot);

        var created = WeatherAndEmbersLibrary.ApplyWeather(document, preset, startFrame, endFrame, intensity, seed)
            ?? throw new ArgumentException($"The {WeatherPresetText(preset)} preset was refused and nothing was written: "
                + WeatherParticleRefusal());

        var applied = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(applied.Manifest);

        var added = applied.Manifest.Layers.Where(layer => !existing.Contains(layer.Id)).ToArray();
        var clip = applied.Manifest.Timeline?.Tracks.FirstOrDefault(track => track.LayerId == created.Id);
        var settings = created.Adjustment?.ParticleSystemSettings ?? new ParticleSystemSettings();

        if (save)
        {
            // Everything the package already held is still on disk with these bytes; a weather preset
            // adds no files of its own, so nothing has to be re-encoded.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(applied, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        var result = new JsonObject
        {
            ["tool"] = WeatherParticlesToolName,
            ["preset"] = WeatherPresetText(preset),
            ["projectPath"] = projectPath,
            ["layerId"] = ProjectValidator.Uuid(created.Id),
            ["layerName"] = created.Name,
            ["kind"] = "ParticleSystem",
            ["inFrame"] = clip?.InFrame ?? startFrame,
            ["outFrame"] = clip?.OutFrame ?? endFrame,
            ["frames"] = (clip?.OutFrame ?? endFrame) - (clip?.InFrame ?? startFrame),
            ["intensity"] = intensity,
            ["addedLayerCount"] = added.Length,
            ["layerCount"] = applied.Manifest.Layers.Count,
            ["canvas"] = new JsonObject { ["width"] = applied.Manifest.Width, ["height"] = applied.Manifest.Height },
            ["settings"] = new JsonObject
            {
                ["strength"] = settings.Strength,
                ["presetIndex"] = settings.Preset,
                ["count"] = settings.Count,
                ["emitterX"] = settings.EmitterX,
                ["emitterY"] = settings.EmitterY,
                ["spreadX"] = settings.SpreadX,
                ["spreadY"] = settings.SpreadY,
                ["speed"] = settings.Speed,
                ["directionDeg"] = settings.DirectionDeg,
                ["coneDeg"] = settings.ConeDeg,
                ["gravity"] = settings.Gravity,
                ["turbulence"] = settings.Turbulence,
                ["size"] = settings.Size,
                ["lifeSeconds"] = settings.LifeSeconds,
                ["glow"] = settings.Glow,
                ["additive"] = settings.Additive,
                ["colorStart"] = WeatherColor(settings.ColorStart),
                ["colorEnd"] = WeatherColor(settings.ColorEnd),
                ["seed"] = settings.Seed,
            },
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. The particle layer is on top of the stack and its clip spans "
                    + "exactly the requested range. Reopen the project in the editor if it is open with unsaved changes."
                : "Dry run: the preset was authored and the manifest validated, but nothing was written.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.ToJsonString() }),
        };
    }

    /// <summary>The schema name of a preset, matching <see cref="WeatherParticlePresets"/>.</summary>
    private static string WeatherPresetText(WeatherParticlePreset preset) => preset switch
    {
        WeatherParticlePreset.RainStorm => "rainStorm",
        WeatherParticlePreset.SnowfallDrift => "snowfallDrift",
        WeatherParticlePreset.FireEmbers => "fireEmbers",
        WeatherParticlePreset.SakuraPetals => "sakuraPetals",
        _ => "electricSparks",
    };

    /// <summary>
    /// The preset a client's text names, accepting the schema spelling, the bare words and the
    /// snake_case variant, or <see langword="false"/> when the text names no preset. A preset has to
    /// be requested explicitly: guessing a default would silently change a shot.
    /// </summary>
    private static bool TryWeatherPreset(string text, out WeatherParticlePreset preset)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "rainstorm" or "rain_storm" or "rain" or "storm" or "downpour":
                preset = WeatherParticlePreset.RainStorm;
                return true;
            case "snowfalldrift" or "snowfall_drift" or "snowfall" or "snow":
                preset = WeatherParticlePreset.SnowfallDrift;
                return true;
            case "fireembers" or "fire_embers" or "embers" or "cinders":
                preset = WeatherParticlePreset.FireEmbers;
                return true;
            case "sakurapetals" or "sakura_petals" or "sakura" or "petals":
                preset = WeatherParticlePreset.SakuraPetals;
                return true;
            case "electricsparks" or "electric_sparks" or "sparks" or "electric":
                preset = WeatherParticlePreset.ElectricSparks;
                return true;
            default:
                preset = default;
                return false;
        }
    }

    /// <summary>The exact limits a refused call broke, so the client can fix the arguments in one round.</summary>
    private static string WeatherParticleRefusal() =>
        $"the span must hold {WeatherAndEmbersLibrary.MinimumClipFrames}–{ProjectTimeline.MaxFrames} frames inside the timeline, "
            + $"intensity {WeatherAndEmbersLibrary.MinIntensity}–{WeatherAndEmbersLibrary.MaxIntensity}, "
            + $"and the document must stay under {Limits.MaxLayers} layers.";

    /// <summary>An sRGB triple as the flat array a client can read back.</summary>
    private static JsonArray WeatherColor(AdjustmentColor color) =>
        new(JsonValue.Create(color.Red), JsonValue.Create(color.Green), JsonValue.Create(color.Blue));

    private static string? ReadWeatherString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadWeatherInteger(JsonObject arguments, string name, int fallback)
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

    private static double ReadWeatherNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number)) return number;
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide)) return wide;
        }
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadWeatherFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
