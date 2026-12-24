using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_motion_echo</c> tool: one call that turns a moving layer into an After Effects class
/// echo / afterimage trail — a delayed fading echo stack, a red/cyan chromatic ghost pair, or an
/// expanding zoom burst — instead of duplicating and keying layers by hand.
/// <para>
/// Like <c>editor_choreograph_layers</c> and <c>editor_apply_film_lut</c>, this one runs inside the
/// server: it reads the <c>.comp</c> folder named by <c>projectPath</c>, lets
/// <see cref="MotionEchoTrailLibrary"/> duplicate and write the layers through the same single-step
/// automation the app uses, validates the manifest with <see cref="ProjectValidator.Validate"/>, and
/// writes it back through <see cref="ProjectStore.SaveAsync"/> with the package digest it captured
/// before reading, so a package another writer moved on disk is refused instead of overwritten. No
/// running editor, no open project and no network are needed, and the same arguments always produce
/// the same bytes.
/// </para>
/// <para>
/// This file extends the <c>partial class EditorTools</c> the finishing surface is grouped under, the
/// same way <see cref="EditorTools.ChoreographyTools"/> and <see cref="EditorTools.FilmLutTools"/> are.
/// Registering it takes two lines in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.MotionEchoTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsMotionEchoTool(name)) return await EditorTools.CallMotionEchoAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string MotionEchoToolName = "editor_motion_echo";

    /// <summary>The three trails the tool exposes, in the order the schema advertises them.</summary>
    public static IReadOnlyList<string> MotionEchoActions { get; } = ["timeEcho", "chromaticGhost", "zoomBurst"];

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallMotionEchoAsync"/> so a server that keeps
    /// its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> MotionEchoTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = MotionEchoToolName,
            ["description"] = "Build an After Effects class echo or afterimage trail on one moving layer of a saved .comp "
                + "project in one call, without a running editor. Every action duplicates the layer into a stack of ghosts "
                + "and writes only the ordinary layer fields and animation tracks the timeline already plays, so each ghost "
                + "stays editable frame by frame, and each call is one atomic edit of the saved package — a single Undo in "
                + "the editor reverts the whole stack. action=timeEcho is the classic Echo: echoCount copies (1-"
                + MotionEchoTrailLibrary.MaxEchoCount + "), ghost i delayed by i * frameDelay frames (1-"
                + MotionEchoTrailLibrary.MaxFrameDelay + ") with both its clip window and every animation key travelling "
                + "with the delay, and each ghost rendered at sourceOpacity * decayFactor^i (decayFactor "
                + MotionEchoTrailLibrary.MinDecayFactor + "-" + MotionEchoTrailLibrary.MaxDecayFactor
                + "), so the stack replays the motion a little later at a falling opacity: the smooth motion smear an "
                + "animator builds with staggered faded duplicates. action=chromaticGhost is the cyber / AMV variant: a red "
                + "ghost one frameDelay late and a cyan ghost two delays late, each at opacity, with the red ghost's pixels "
                + "separated to the red channel and the cyan ghost's to green plus blue, so the pair fringes away from the "
                + "picture where the layer moved; the tinted surfaces are new assets and the source image is never modified. "
                + "action=zoomBurst is the impact wave: copyCount rings (1-" + MotionEchoTrailLibrary.MaxCopyCount + "), ring i "
                + "larger than the layer by i * scaleStep (" + MotionEchoTrailLibrary.MinScaleStep + "-"
                + MotionEchoTrailLibrary.MaxScaleStep + ") about the same center and dimmer by a fixed "
                + MotionEchoTrailLibrary.ZoomBurstDecay + " per ring from startOpacity, sharing the source's clip, so a "
                + "punch, a flash or a speed dash leaves a ring of expanding afterimages. The source layer keeps its own "
                + "clip, keys, placement and pixels; the timeline's duration is never rewritten, and a delayed window that "
                + "would run past the end of the shot is clamped there (keys pushed past the end are dropped). Folders, "
                + "adjustment layers, web scenes, layers without pixels, locked layers and layers whose placement cannot "
                + "grow are refused rather than half-applied, the manifest is validated, and save=false computes and "
                + "validates everything without writing. No upload and no editor process is required.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["action"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(MotionEchoActions.Select(action => (JsonNode?)JsonValue.Create(action)).ToArray()),
                        ["description"] = "timeEcho: delayed fading echo stack. chromaticGhost: red/cyan delayed ghost pair. "
                            + "zoomBurst: expanding fading impact rings.",
                    },
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to trail."),
                    ["layerId"] = Field("string", "Layer UUID from get_project_state, the moving layer to duplicate. Folders, "
                        + "adjustment layers, web scenes, imageless layers and locked layers are refused."),
                    ["echoCount"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = MotionEchoTrailLibrary.MinEchoCount,
                        ["maximum"] = MotionEchoTrailLibrary.MaxEchoCount,
                        ["default"] = MotionEchoTrailLibrary.DefaultEchoCount,
                        ["description"] = "timeEcho: how many ghosts to add behind the layer.",
                    },
                    ["frameDelay"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = MotionEchoTrailLibrary.MinFrameDelay,
                        ["maximum"] = MotionEchoTrailLibrary.MaxFrameDelay,
                        ["default"] = MotionEchoTrailLibrary.DefaultFrameDelay,
                        ["description"] = "timeEcho: frames between two ghosts, so ghost i arrives i * frameDelay late. "
                            + "chromaticGhost: frames between the source and the red ghost, and again between the red and "
                            + "the cyan ghost.",
                    },
                    ["decayFactor"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = MotionEchoTrailLibrary.MinDecayFactor,
                        ["maximum"] = MotionEchoTrailLibrary.MaxDecayFactor,
                        ["default"] = MotionEchoTrailLibrary.DefaultDecayFactor,
                        ["description"] = "timeEcho: share of the previous ghost's opacity each ghost keeps. Lower is a "
                            + "shorter, faster dying trail; 1 is a flat stack.",
                    },
                    ["opacity"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = MotionEchoTrailLibrary.MinOpacity,
                        ["maximum"] = MotionEchoTrailLibrary.MaxOpacity,
                        ["default"] = MotionEchoTrailLibrary.DefaultChromaticOpacity,
                        ["description"] = "chromaticGhost: opacity of each tinted ghost.",
                    },
                    ["copyCount"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = MotionEchoTrailLibrary.MinCopyCount,
                        ["maximum"] = MotionEchoTrailLibrary.MaxCopyCount,
                        ["default"] = MotionEchoTrailLibrary.DefaultCopyCount,
                        ["description"] = "zoomBurst: how many impact rings to add.",
                    },
                    ["scaleStep"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = MotionEchoTrailLibrary.MinScaleStep,
                        ["maximum"] = MotionEchoTrailLibrary.MaxScaleStep,
                        ["default"] = MotionEchoTrailLibrary.DefaultScaleStep,
                        ["description"] = "zoomBurst: growth of each ring as a fraction of the layer size; ring i is "
                            + "1 + i * scaleStep times the layer.",
                    },
                    ["startOpacity"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = MotionEchoTrailLibrary.MinOpacity,
                        ["maximum"] = MotionEchoTrailLibrary.MaxOpacity,
                        ["default"] = MotionEchoTrailLibrary.DefaultStartOpacity,
                        ["description"] = "zoomBurst: opacity of the innermost ring; every later ring keeps "
                            + MotionEchoTrailLibrary.ZoomBurstDecay + " of the one before it.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False computes and validates the trail but writes nothing, so a client can "
                            + "inspect the reply before committing.",
                    },
                },
                ["required"] = new JsonArray("action", "projectPath", "layerId"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>Whether the name belongs to this tool, so a server can dispatch it before its live-editor fallback.</summary>
    public static bool IsMotionEchoTool(string name) => string.Equals(name, MotionEchoToolName, StringComparison.Ordinal);

    /// <summary>
    /// Reads the package, builds one trail in a single automation step, validates the result and saves
    /// it with the digest guard. Nothing is written when the trail is refused, so a failed call leaves
    /// the project exactly as it was.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing, malformed, or names a layer the move cannot echo.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the trailed manifest is invalid.</exception>
    /// <exception cref="IOException">The package cannot be read or written.</exception>
    public static async Task<JsonObject> CallMotionEchoAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string action = ReadMotionEchoString(arguments, "action")
            ?? throw new ArgumentException("Pass action: " + string.Join(", ", MotionEchoActions) + ".");
        if (!MotionEchoActions.Contains(action, StringComparer.Ordinal))
            throw new ArgumentException($"'{action}' is not a motion echo action; use " + string.Join(", ", MotionEchoActions) + ".");
        string projectPath = ReadMotionEchoString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to trail.");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
        string layerText = ReadMotionEchoString(arguments, "layerId")
            ?? throw new ArgumentException("Pass layerId from get_project_state.");
        if (!Guid.TryParse(layerText, out var layerId)) throw new ArgumentException($"'{layerText}' is not a layer id.");
        bool save = ReadMotionEchoFlag(arguments, "save", true);

        // Capture the package before reading it: a writer racing this call makes the save refuse rather
        // than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var source = snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == layerId)
            ?? throw new ArgumentException($"No layer has id {layerText}; call get_project_state.");

        var document = new EditorDocument(snapshot);
        bool applied = action switch
        {
            "timeEcho" => MotionEchoTrailLibrary.ApplyTimeEchoTrails(
                document,
                layerId,
                ReadMotionEchoInteger(arguments, "echoCount", MotionEchoTrailLibrary.DefaultEchoCount),
                ReadMotionEchoInteger(arguments, "frameDelay", MotionEchoTrailLibrary.DefaultFrameDelay),
                ReadMotionEchoNumber(arguments, "decayFactor", MotionEchoTrailLibrary.DefaultDecayFactor)),
            "chromaticGhost" => MotionEchoTrailLibrary.ApplyChromaticGhostTrails(
                document,
                layerId,
                ReadMotionEchoInteger(arguments, "frameDelay", MotionEchoTrailLibrary.DefaultFrameDelay),
                ReadMotionEchoNumber(arguments, "opacity", MotionEchoTrailLibrary.DefaultChromaticOpacity)),
            _ => MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(
                document,
                layerId,
                ReadMotionEchoInteger(arguments, "copyCount", MotionEchoTrailLibrary.DefaultCopyCount),
                ReadMotionEchoNumber(arguments, "scaleStep", MotionEchoTrailLibrary.DefaultScaleStep),
                ReadMotionEchoNumber(arguments, "startOpacity", MotionEchoTrailLibrary.DefaultStartOpacity)),
        };
        if (!applied) throw new ArgumentException(MotionEchoRefusal(action, source.Name));

        var trailed = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(trailed.Manifest);

        var known = snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
        var ghosts = trailed.Manifest.Layers.Where(layer => !known.Contains(layer.Id)).ToArray();

        if (save)
        {
            // Every asset the package already held is still current on disk; only the chromatic ghosts'
            // separated surfaces are new and need writing.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(trailed, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        var sourceTrack = trailed.Manifest.Timeline?.Tracks.FirstOrDefault(track => track.LayerId == layerId);
        int sourceIn = sourceTrack?.InFrame ?? 0;
        var described = new JsonArray();
        foreach (var ghost in ghosts)
        {
            var track = trailed.Manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == ghost.Id);
            described.Add(new JsonObject
            {
                ["layerId"] = ProjectValidator.Uuid(ghost.Id),
                ["name"] = ghost.Name,
                ["opacity"] = ghost.OpacityOrOne,
                ["inFrame"] = track?.InFrame ?? 0,
                ["outFrame"] = track?.OutFrame ?? trailed.Manifest.Timeline?.DurationFrames ?? 0,
                ["offsetFrames"] = (track?.InFrame ?? 0) - sourceIn,
                ["width"] = ghost.Transform.Size.Width,
                ["height"] = ghost.Transform.Size.Height,
            });
        }

        var result = new JsonObject
        {
            ["tool"] = MotionEchoToolName,
            ["action"] = action,
            ["projectPath"] = projectPath,
            ["sourceLayerId"] = ProjectValidator.Uuid(layerId),
            ["sourceLayerName"] = source.Name,
            ["sourceWindow"] = new JsonObject
            {
                ["inFrame"] = sourceIn,
                ["outFrame"] = sourceTrack?.OutFrame ?? trailed.Manifest.Timeline?.DurationFrames ?? 0,
            },
            ["ghostCount"] = ghosts.Length,
            ["ghosts"] = described,
            ["layerCount"] = trailed.Manifest.Layers.Count,
            ["timeline"] = MotionEchoTimeline(trailed.Manifest.Timeline),
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. The trail is one automation step, so a single Undo "
                    + "in the editor reverts every ghost it added."
                : "Dry run: the trail was built into a detached draft and validated, but nothing was saved.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.ToJsonString() }),
        };
    }

    /// <summary>Says which argument combination the library refused, so the client can correct it.</summary>
    private static string MotionEchoRefusal(string action, string layerName) => action switch
    {
        "timeEcho" => $"The time echo of \"{layerName}\" was refused and nothing was written: the layer must be a drawable, "
            + $"unlocked layer with pixels and a valid placement; echoCount must be "
            + $"{MotionEchoTrailLibrary.MinEchoCount}-{MotionEchoTrailLibrary.MaxEchoCount}; frameDelay "
            + $"{MotionEchoTrailLibrary.MinFrameDelay}-{MotionEchoTrailLibrary.MaxFrameDelay}; decayFactor "
            + $"{MotionEchoTrailLibrary.MinDecayFactor}-{MotionEchoTrailLibrary.MaxDecayFactor}; and the last ghost must "
            + "still start inside the timeline. The layer, keyframe and pixel budgets are checked first.",
        "chromaticGhost" => $"The chromatic ghost pair of \"{layerName}\" was refused and nothing was written: the layer "
            + "must be a drawable, unlocked layer with pixels of its own; frameDelay must be "
            + $"{MotionEchoTrailLibrary.MinFrameDelay}-{MotionEchoTrailLibrary.MaxFrameDelay}; opacity "
            + $"{MotionEchoTrailLibrary.MinOpacity}-{MotionEchoTrailLibrary.MaxOpacity}; the document must hold the two "
            + "separated surfaces inside its pixel budget; and both ghosts must still start inside the timeline.",
        _ => $"The zoom burst of \"{layerName}\" was refused and nothing was written: the layer must be a drawable, "
            + $"unlocked layer with pixels and a valid placement; copyCount must be "
            + $"{MotionEchoTrailLibrary.MinCopyCount}-{MotionEchoTrailLibrary.MaxCopyCount}; scaleStep "
            + $"{MotionEchoTrailLibrary.MinScaleStep}-{MotionEchoTrailLibrary.MaxScaleStep}; startOpacity "
            + $"{MotionEchoTrailLibrary.MinOpacity}-{MotionEchoTrailLibrary.MaxOpacity}; and every scaled ring must still "
            + "fit a layer placement. The layer, keyframe and pixel budgets are checked first.",
    };

    /// <summary>The timeline a trail produced, in the shape the app's own state reporting uses.</summary>
    private static JsonObject MotionEchoTimeline(ProjectTimeline? timeline) => timeline is null
        ? new JsonObject { ["exists"] = false }
        : new JsonObject
        {
            ["exists"] = true,
            ["durationFrames"] = timeline.DurationFrames,
            ["framesPerSecond"] = timeline.FramesPerSecond,
            ["loop"] = timeline.Loop,
            ["trackCount"] = timeline.Tracks.Count,
        };

    private static string? ReadMotionEchoString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadMotionEchoInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int number)) return number;
            // A client that wrote 4.0 for a whole number meant the same count.
            if (value.TryGetValue(out double whole) && whole is >= int.MinValue and <= int.MaxValue && whole == Math.Floor(whole))
                return (int)whole;
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadMotionEchoNumber(JsonObject arguments, string name, double fallback)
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

    private static bool ReadMotionEchoFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
