using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_choreograph_layers</c> tool: one call that choreographs a whole layer stack instead of
/// an animation step at a time — a staggered entrance, an auto-arranged animated grid, a horizontal
/// motion mirror, or a back-to-back shot sequence.
/// <para>
/// Like <c>editor_apply_film_lut</c> and <c>editor_mix_audio_tracks</c>, this one runs inside the
/// server: it reads the <c>.comp</c> folder named by <c>projectPath</c>, lets
/// <see cref="LayerChoreographyLibrary"/> write the transform tracks through the same single-step
/// automation the app uses, validates the manifest with <see cref="ProjectValidator.Validate"/>, and
/// writes it back through <see cref="ProjectStore.SaveAsync"/> with the package digest it captured
/// before reading, so a package that another writer moved on disk is refused instead of overwritten.
/// No running editor, no open project and no network are needed, and the same arguments always produce
/// the same bytes.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the finishing surface is grouped under, the
/// same way <see cref="EditorTools.FilmLutTools"/> and <see cref="EditorTools.StoryboardTools"/> are.
/// Registering it takes two lines in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.ChoreographyTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsChoreographyTool(name)) return await EditorTools.CallChoreographLayersAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string ChoreographLayersToolName = "editor_choreograph_layers";

    /// <summary>The four moves the tool exposes, in the order the schema advertises them.</summary>
    public static IReadOnlyList<string> ChoreographyActions { get; } = ["stagger", "grid", "mirror", "sequence"];

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallChoreographLayersAsync"/> so a server that
    /// keeps its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> ChoreographyTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = ChoreographLayersToolName,
            ["description"] = "Choreograph a whole layer stack of a saved .comp project in one call, without a running editor: "
                + "staggered entrances, an auto-arranged animated grid, a horizontal motion mirror or a back-to-back shot "
                + "sequence. All four write the ordinary transform tracks the timeline already plays, so every result stays "
                + "editable frame by frame, and each call is one atomic edit of the saved package. action=stagger slides the "
                + "listed layers in from the same side as a staircase: layer i becomes visible on startFrame + i * stepFrames, "
                + "enters slideOffsetPx away from its resting center (positive from the right, negative from the left) and "
                + "settles onto that center on the last frame of its slide through a smooth ease, then holds for the rest of "
                + "the timeline. action=grid measures every layer, "
                + "uses the largest layer as the cell so nothing is cropped, centers the columns x rows grid on the canvas and "
                + "animates each layer from where it currently stands into its own cell (paddingPx between cells); the resting "
                + "placement becomes the cell too, so the arrangement survives without the animation. action=mirror reflects "
                + "one layer's motion about the canvas's vertical center line: every PositionX key becomes 2 * canvasCenterX - "
                + "x, every Rotation and RotateY key is negated, the resting placement mirrors and the artwork's own flip "
                + "toggles; frame times never move, so a layer carrying a native media clip keeps its content in sync. "
                + "action=sequence retiles the listed layers into consecutive shots of framesPerLayer frames each, so the clips "
                + "tile [startFrame, startFrame + count * framesPerLayer) with no overlap and no gap and exactly one layer is on "
                + "screen at every frame; each layer's own keys travel with its shot, keeping the offset from the clip's in point "
                + "they had before. Folders, adjustment layers, layers without pixels, locked positions and media clips are "
                + "refused rather than half-applied, the manifest is validated, and save=false computes and validates everything "
                + "without writing. No upload and no editor process is required.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["action"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(ChoreographyActions.Select(action => (JsonNode?)JsonValue.Create(action)).ToArray()),
                        ["description"] = "stagger: staircase entrances. grid: animated auto-grid. mirror: reflect one layer's "
                            + "motion across the canvas center. sequence: consecutive shots tiling one window.",
                    },
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to choreograph."),
                    ["layerIds"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 1, ["maxItems"] = LayerChoreographyLibrary.MaxLayers,
                        ["uniqueItems"] = true,
                        ["items"] = new JsonObject { ["type"] = "string" },
                        ["description"] = "stagger/grid/sequence: the layer UUIDs to arrange, in staircase, row-major grid or "
                            + "playback order. mirror accepts this or layerId.",
                    },
                    ["layerId"] = Field("string", "mirror: the layer UUID whose motion is reflected; it needs at least one PositionX, Rotation or RotateY key."),
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["maximum"] = ProjectTimeline.MaxFrames - 1,
                        ["description"] = "stagger/grid/sequence: the frame the move starts on. A timeline shorter than the "
                            + "requested range grows to hold it.",
                    },
                    ["stepFrames"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = LayerChoreographyLibrary.MinStepFrames,
                        ["maximum"] = LayerChoreographyLibrary.MaxStepFrames, ["default"] = 4,
                        ["description"] = "stagger: frames between two entrances.",
                    },
                    ["slideDurationFrames"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = LayerChoreographyLibrary.MinSlideDurationFrames,
                        ["maximum"] = LayerChoreographyLibrary.MaxSlideDurationFrames, ["default"] = 12,
                        ["description"] = "stagger: frames one slide occupies, ending on its own last frame.",
                    },
                    ["slideOffsetPx"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = -LayerChoreographyLibrary.MaxSlideOffsetPx,
                        ["maximum"] = LayerChoreographyLibrary.MaxSlideOffsetPx, ["default"] = 120,
                        ["description"] = "stagger: horizontal travel in document pixels, at least 1 either way; "
                            + "positive enters from the right, negative from the left.",
                    },
                    ["columns"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1, ["maximum"] = LayerChoreographyLibrary.MaxLayers,
                        ["description"] = "grid: columns, one through the layer count. Rows follow from that.",
                    },
                    ["durationFrames"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = LayerChoreographyLibrary.MinDurationFrames,
                        ["maximum"] = LayerChoreographyLibrary.MaxDurationFrames, ["default"] = 16,
                        ["description"] = "grid: frames the settle takes; the layer reaches its cell on the last one.",
                    },
                    ["paddingPx"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = LayerChoreographyLibrary.MinPaddingPx,
                        ["maximum"] = LayerChoreographyLibrary.MaxPaddingPx, ["default"] = 24,
                        ["description"] = "grid: gap between cells in document pixels; zero packs them.",
                    },
                    ["framesPerLayer"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1, ["maximum"] = LayerChoreographyLibrary.MaxFramesPerLayer,
                        ["description"] = "sequence: frames each shot holds, so the sequence is exactly count * framesPerLayer long.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False computes and validates the choreography but writes nothing, so a client can inspect the reply first.",
                    },
                },
                ["required"] = new JsonArray("action", "projectPath"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>Whether the name belongs to this tool, so a server can dispatch it before its live-editor fallback.</summary>
    public static bool IsChoreographyTool(string name) => string.Equals(name, ChoreographLayersToolName, StringComparison.Ordinal);

    /// <summary>
    /// Reads the package, applies one choreography move in a single automation step, validates the
    /// result and saves it with the digest guard. Nothing is written when the move is refused, so a
    /// failed call leaves the project exactly as it was.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing, malformed, or names a layer the move cannot animate.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the choreographed manifest is invalid.</exception>
    /// <exception cref="IOException">The package cannot be read or written.</exception>
    public static async Task<JsonObject> CallChoreographLayersAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string action = ReadChoreographyString(arguments, "action")
            ?? throw new ArgumentException("Pass action: " + string.Join(", ", ChoreographyActions) + ".");
        if (!ChoreographyActions.Contains(action, StringComparer.Ordinal))
            throw new ArgumentException($"'{action}' is not a choreography action; use " + string.Join(", ", ChoreographyActions) + ".");
        string projectPath = ReadChoreographyString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to choreograph.");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
        bool save = ReadChoreographyFlag(arguments, "save", true);

        // Capture the package before reading it: a writer racing this call makes the save refuse rather
        // than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var document = new EditorDocument(snapshot);

        bool applied = action switch
        {
            "stagger" => ApplyStagger(document, arguments),
            "grid" => ApplyGrid(document, arguments),
            "mirror" => LayerChoreographyLibrary.MirrorHorizontalMotion(document, ReadChoreographyMirrorTarget(arguments)),
            _ => ApplySequence(document, arguments),
        };
        if (!applied) throw new ArgumentException(RefusalMessage(action));

        var choreographed = document.Snapshot;
        ProjectValidator.Validate(choreographed.Manifest);

        if (save)
        {
            // Every asset the package already held is still on disk with these bytes; a choreography
            // moves clips and keys, never pixels, so none of them is re-encoded.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(choreographed, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        var result = new JsonObject
        {
            ["tool"] = ChoreographLayersToolName,
            ["action"] = action,
            ["projectPath"] = projectPath,
            ["layerCount"] = choreographed.Manifest.Layers.Count,
            ["timeline"] = DescribeTimeline(choreographed.Manifest.Timeline),
            ["layers"] = DescribeTracks(choreographed.Manifest, arguments),
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. The move is one automation step, so a single Undo in the editor reverts all of it."
                : "Dry run: the choreography was written into a detached draft and validated, but nothing was saved.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.ToJsonString() }),
        };
    }

    /// <summary>The <c>stagger</c> move, so its argument combination reads in one place.</summary>
    private static bool ApplyStagger(EditorDocument document, JsonObject arguments) =>
        LayerChoreographyLibrary.StaggerEntrances(
            document,
            ReadChoreographyLayerIds(arguments),
            ReadChoreographyStartFrame(arguments),
            ReadChoreographyInteger(arguments, "stepFrames", 4),
            ReadChoreographyInteger(arguments, "slideDurationFrames", 12),
            ReadChoreographyNumber(arguments, "slideOffsetPx", 120));

    /// <summary>The <c>grid</c> move, so its argument combination reads in one place.</summary>
    private static bool ApplyGrid(EditorDocument document, JsonObject arguments)
    {
        int columns = ReadChoreographyInteger(arguments, "columns", 0);
        if (columns < 1) throw new ArgumentException("Pass columns: how many cells wide the grid is, one through the layer count.");
        return LayerChoreographyLibrary.ArrangeAnimatedGrid(
            document,
            ReadChoreographyLayerIds(arguments),
            columns,
            ReadChoreographyStartFrame(arguments),
            ReadChoreographyInteger(arguments, "durationFrames", 16),
            ReadChoreographyNumber(arguments, "paddingPx", 24));
    }

    /// <summary>The <c>sequence</c> move, so its argument combination reads in one place.</summary>
    private static bool ApplySequence(EditorDocument document, JsonObject arguments)
    {
        int framesPerLayer = ReadChoreographyInteger(arguments, "framesPerLayer", 0);
        if (framesPerLayer < 1) throw new ArgumentException("Pass framesPerLayer: how many frames each shot holds.");
        return LayerChoreographyLibrary.SequenceBackToBack(
            document,
            ReadChoreographyLayerIds(arguments),
            ReadChoreographyStartFrame(arguments),
            framesPerLayer);
    }

    /// <summary>Says which argument combination the library refused, so the client can correct it.</summary>
    private static string RefusalMessage(string action) => action switch
    {
        "stagger" => "The staggered entrance was refused: layerIds must hold 1 through "
            + $"{LayerChoreographyLibrary.MaxLayers} distinct drawable, unlocked layers; startFrame must be at least 0; "
            + $"stepFrames {LayerChoreographyLibrary.MinStepFrames}-{LayerChoreographyLibrary.MaxStepFrames}; "
            + $"slideDurationFrames {LayerChoreographyLibrary.MinSlideDurationFrames}-{LayerChoreographyLibrary.MaxSlideDurationFrames}; "
            + $"slideOffsetPx -{LayerChoreographyLibrary.MaxSlideOffsetPx} through {LayerChoreographyLibrary.MaxSlideOffsetPx}, "
            + $"at least {LayerChoreographyLibrary.MinSlideOffsetPx} either way; and the whole staircase must fit the timeline. "
            + "Folders, adjustment layers, locked positions and media clips are refused.",
        "grid" => "The animated grid was refused: layerIds must hold 1 through "
            + $"{LayerChoreographyLibrary.MaxLayers} distinct drawable, unlocked layers; columns must be 1 through the layer "
            + $"count; startFrame must be at least 0; durationFrames {LayerChoreographyLibrary.MinDurationFrames}-"
            + $"{LayerChoreographyLibrary.MaxDurationFrames}; and paddingPx {LayerChoreographyLibrary.MinPaddingPx}-"
            + $"{LayerChoreographyLibrary.MaxPaddingPx}. Folders, adjustment layers, locked positions and media clips are refused.",
        "mirror" => "The mirror was refused: pass layerId for a drawable, unlocked layer that already has at least one "
            + "PositionX, Rotation or RotateY key. Folders and adjustment layers cannot carry those keys.",
        _ => "The sequence was refused: layerIds must hold 1 through "
            + $"{LayerChoreographyLibrary.MaxLayers} distinct drawable, unlocked layers; startFrame must be at least 0; "
            + $"framesPerLayer 1-{LayerChoreographyLibrary.MaxFramesPerLayer}; and the whole sequence must fit the timeline "
            + $"({ProjectTimeline.MaxFrames} frames). Folders, adjustment layers, locked positions and media clips are refused.",
    };

    /// <summary>The timeline a move produced, in the shape the app's own state reporting uses.</summary>
    private static JsonObject DescribeTimeline(ProjectTimeline? timeline) => timeline is null
        ? new JsonObject { ["exists"] = false }
        : new JsonObject
        {
            ["exists"] = true,
            ["durationFrames"] = timeline.DurationFrames,
            ["framesPerSecond"] = timeline.FramesPerSecond,
            ["loop"] = timeline.Loop,
            ["trackCount"] = timeline.Tracks.Count,
        };

    /// <summary>
    /// What each requested layer ended up with: its clip and how many keys each move wrote, so a client
    /// can confirm the staircase, the wall-to-wall sequence or the reflection without re-reading.
    /// </summary>
    private static JsonArray DescribeTracks(ProjectManifest manifest, JsonObject arguments)
    {
        var described = new JsonArray();
        if (manifest.Timeline is not { } timeline) return described;
        foreach (var text in RequestedLayerTexts(arguments))
        {
            if (!Guid.TryParse(text, out var layerId)) continue;
            var track = timeline.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
            if (track is null) continue;
            described.Add(new JsonObject
            {
                ["layerId"] = ProjectValidator.Uuid(track.LayerId),
                ["layerName"] = manifest.Layers.FirstOrDefault(layer => layer.Id == layerId)?.Name,
                ["inFrame"] = track.InFrame,
                ["outFrame"] = track.OutFrame,
                ["positionXKeys"] = track.PositionX.Count,
                ["positionYKeys"] = track.PositionY.Count,
                ["rotationKeys"] = track.Rotation.Count,
                ["rotateYKeys"] = track.RotateY.Count,
            });
        }
        return described;
    }

    /// <summary>The ids the caller named, however this action spelled them, for the reply only.</summary>
    private static IEnumerable<string> RequestedLayerTexts(JsonObject arguments)
    {
        if (arguments["layerIds"] is JsonArray array)
        {
            foreach (var node in array)
                if (node is JsonValue value && value.TryGetValue(out string? text) && text is not null) yield return text;
        }
        if (arguments["layerId"] is JsonValue single && single.TryGetValue(out string? one) && one is not null) yield return one;
    }

    private static List<Guid> ReadChoreographyLayerIds(JsonObject arguments)
    {
        if (arguments["layerIds"] is not JsonArray array || array.Count == 0)
            throw new ArgumentException("Pass layerIds: the 1 through " + LayerChoreographyLibrary.MaxLayers + " layer UUIDs to choreograph.");
        var layerIds = new List<Guid>(array.Count);
        foreach (var node in array)
        {
            if (node is not JsonValue value || !value.TryGetValue(out string? text) || text is null || !Guid.TryParse(text, out var layerId))
                throw new ArgumentException("Every layerIds entry must be a layer UUID.");
            layerIds.Add(layerId);
        }
        return layerIds;
    }

    private static int ReadChoreographyStartFrame(JsonObject arguments)
    {
        int startFrame = ReadChoreographyInteger(arguments, "startFrame", -1);
        if (startFrame < 0) throw new ArgumentException("Pass startFrame: the frame the move starts on, at least 0.");
        return startFrame;
    }

    private static Guid ReadChoreographyMirrorTarget(JsonObject arguments)
    {
        string? text = ReadChoreographyString(arguments, "layerId");
        if (text is null && arguments["layerIds"] is JsonArray single)
        {
            if (single.Count != 1) throw new ArgumentException("mirror reflects one layer: pass layerId, or layerIds with exactly one UUID.");
            if (single[0] is JsonValue value && value.TryGetValue(out string? only)) text = only;
        }
        if (text is null || !Guid.TryParse(text, out var layerId))
            throw new ArgumentException("Pass layerId: the layer UUID whose motion is reflected.");
        return layerId;
    }

    private static string? ReadChoreographyString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadChoreographyInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int number)) return number;
            // A client that wrote 16.0 for a whole number meant the same frame.
            if (value.TryGetValue(out double whole) && whole is >= int.MinValue and <= int.MaxValue && whole == Math.Floor(whole))
                return (int)whole;
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadChoreographyNumber(JsonObject arguments, string name, double fallback)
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

    private static bool ReadChoreographyFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
