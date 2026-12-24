using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_perspective_showcase</c> tool: authors one of three After Effects style 3D showcase
/// moves — a floating card tilt, a multi-layer orbit carousel, or a comic page flip — on a saved
/// project's timeline through <see cref="PerspectiveShowcaseLibrary"/>. Every move is written on the
/// native perspective tracks (<c>rotateX</c>, <c>rotateY</c>, <c>perspective</c>) plus the transform and
/// opacity tracks the move needs, so the result is an ordinary editable animation afterwards and the
/// whole call is one undo step in the editor.
/// <para>
/// Like <c>editor_audio_visualizer</c> and <c>editor_apply_film_lut</c> this tool runs inside the server
/// and needs no running editor: it reads the package on disk through <see cref="ProjectStore"/>,
/// authors the move on a forked document, validates the manifest with
/// <see cref="ProjectValidator.Validate"/> and saves it with the package digest it captured before
/// reading, so a package another writer moved on disk is refused instead of overwritten.
/// </para>
/// <para>
/// The track format accepts at most 85 degrees of pitch or yaw (the renderer clamps there too), so the
/// physical 90-degree edge-on pose of the page flip is authored as 85 degrees — already foreshortened
/// to about nine percent of the page's width — and that frame is exactly where the two faces swap.
/// </para>
/// <para>
/// Register it in <c>Program.cs</c> the way that file registers its siblings:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.PerspectiveShowcaseTools()) ((JsonArray)result["tools"]!).Add(tool);
/// // in CallToolAsync, before the editor_ fallback:
/// if (name == EditorTools.PerspectiveShowcaseToolName) return await EditorTools.CallPerspectiveShowcaseAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string PerspectiveShowcaseToolName = "editor_perspective_showcase";

    /// <summary>Frames one tilt or carousel call authors when <c>endFrame</c> is omitted.</summary>
    private const int DefaultShowcaseSpanFrames = 48;

    /// <summary>The three moves, in the words the schema advertises.</summary>
    private static readonly string[] PerspectiveShowcaseEffects = ["floatingCardTilt", "orbitCarousel", "comicPageFlip"];

    /// <summary>
    /// The tracks a showcase writes, in the order the reply reports them. A move only touches the ones
    /// it needs, so an absent name is a property the move deliberately left alone.
    /// </summary>
    private static readonly (AnimationProperty Property, string Name)[] PerspectiveShowcaseTracks =
    [
        (AnimationProperty.PositionX, "positionX"), (AnimationProperty.PositionY, "positionY"),
        (AnimationProperty.ScaleX, "scaleX"), (AnimationProperty.ScaleY, "scaleY"),
        (AnimationProperty.RotateX, "rotateX"), (AnimationProperty.RotateY, "rotateY"),
        (AnimationProperty.Perspective, "perspective"), (AnimationProperty.Opacity, "opacity"),
    ];

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallPerspectiveShowcaseAsync"/> so a server that
    /// keeps its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> PerspectiveShowcaseTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        static JsonObject Bounded(string type, double minimum, double maximum, double value, string description) => new()
        {
            ["type"] = type, ["minimum"] = minimum, ["maximum"] = maximum, ["default"] = value, ["description"] = description,
        };
        var effects = new JsonArray(PerspectiveShowcaseEffects
            .Select(effect => (JsonNode?)JsonValue.Create(effect)).ToArray());

        yield return new JsonObject
        {
            ["name"] = PerspectiveShowcaseToolName,
            ["description"] = "Author one After Effects grade 3D showcase move on a saved .comp timeline, with no running "
                + "editor. Everything is written on the native perspective tracks — rotateX (pitch), rotateY (yaw) and "
                + "perspective (focal distance) — so a plane foreshortens through the renderer's real pinhole camera instead "
                + "of a faked skew, and the whole call is one undoable step in the editor. effects: floatingCardTilt hangs one "
                + "card in space and floats it through a full tilt cycle — pitch on sin, yaw on cos, a quarter cycle apart — "
                + "while a gentle push grows it, shortens the lens, lifts it and sways it a few pixels, ending on the pose it "
                + "started from so the window loops. orbitCarousel lays 2-16 cards on one elliptical 3D ring and orbits the "
                + "whole ring once over the window: positionX sweeps the ellipse, scaleX/scaleY carry the pinhole "
                + "magnification, rotateY turns ±60 degrees in step, and opacity fogs the far half to 0.35; each card keeps the "
                + "row it was placed on. comicPageFlip is the classic comic page turn: the front page swings from square-on to "
                + "edge-on (rotateY 0 to 85, the track limit standing in for the physical 90), the lens shortens and the crease "
                + "slants at the midpoint, and on that exact frame the back page — made visible — takes over at the identical "
                + "edge-on pose and unfolds to square-on on the last frame. Refusals are explicit and write nothing: an unknown "
                + "layer, a group or adjustment layer, a locked position, a non-finite or out-of-range amplitude, radius or "
                + "focal distance, a window shorter than 2 frames, a turn with no room at the timeline's end, or a face flipped "
                + "onto itself. Reads the folder holding manifest.json, validates and saves one atomic manifest write with the "
                + "package digest guard; save=false authors and validates without writing. Call get_project_state afterwards to "
                + "see the clips.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["effect"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = effects,
                        ["description"] = "floatingCardTilt (one card), orbitCarousel (2-16 cards on one ring) or comicPageFlip "
                            + "(front page turning onto the back page). Each effect reads only its own fields; the others are ignored.",
                    },
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to read and author into."),
                    ["layerId"] = Field("string", "floatingCardTilt: the card UUID. comicPageFlip: the front page UUID."),
                    ["layerIds"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["minItems"] = PerspectiveShowcaseLibrary.MinCarouselLayers,
                        ["maxItems"] = PerspectiveShowcaseLibrary.MaxCarouselLayers,
                        ["uniqueItems"] = true,
                        ["items"] = new JsonObject { ["type"] = "string" },
                        ["description"] = "orbitCarousel: 2-16 distinct card UUIDs. The first id starts at the near point of "
                            + "the ring and the rest follow evenly spaced around it.",
                    },
                    ["backLayerId"] = Field("string", "comicPageFlip: the page revealed after the midpoint; made visible if it was hidden."),
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "floatingCardTilt/orbitCarousel: first authored frame, inclusive. Negative values clamp to 0.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = PerspectiveShowcaseLibrary.MinimumSpanFrames,
                        ["description"] = "floatingCardTilt/orbitCarousel: exclusive last frame. Omit for "
                            + DefaultShowcaseSpanFrames + " frames from startFrame. Must hold at least "
                            + PerspectiveShowcaseLibrary.MinimumSpanFrames + " frames.",
                    },
                    ["flipStartFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "comicPageFlip: first frame of the turn, inclusive. The midpoint is the exact seam. "
                            + "Omit to use startFrame, then 0.",
                    },
                    ["durationFrames"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = PerspectiveShowcaseLibrary.MinimumSpanFrames,
                        ["default"] = PerspectiveShowcaseLibrary.DefaultFlipFrames,
                        ["description"] = "comicPageFlip: length of the turn. The faces swap on frame flipStartFrame + "
                            + "durationFrames / 2 (integer division), and the back page lands square-on on the last frame.",
                    },
                    ["maxTiltX"] = Bounded("number", PerspectiveShowcaseLibrary.MinTiltDeg, PerspectiveShowcaseLibrary.MaxTiltDeg,
                        PerspectiveShowcaseLibrary.DefaultTiltXDeg,
                        "floatingCardTilt: pitch amplitude in degrees; the sign flips the phase of the cycle."),
                    ["maxTiltY"] = Bounded("number", PerspectiveShowcaseLibrary.MinTiltDeg, PerspectiveShowcaseLibrary.MaxTiltDeg,
                        PerspectiveShowcaseLibrary.DefaultTiltYDeg, "floatingCardTilt: yaw amplitude in degrees."),
                    ["perspective"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = PerspectiveShowcaseLibrary.MinPerspective,
                        ["maximum"] = PerspectiveShowcaseLibrary.MaxPerspective,
                        ["description"] = "Focal distance in pixels; lower is a stronger, wider-angle foreshortening. "
                            + "floatingCardTilt defaults to 900 and lets the push shorten it by 10 percent; orbitCarousel "
                            + "defaults to 950. comicPageFlip ignores it and turns the page at the renderer's own 900.",
                    },
                    ["radiusPx"] = Bounded("number", PerspectiveShowcaseLibrary.MinRadiusPx, 100_000,
                        PerspectiveShowcaseLibrary.DefaultOrbitRadiusPx,
                        "orbitCarousel: horizontal ring radius in document pixels, clamped to 42 percent of the canvas width so "
                            + "a generous ring never pushes a card off the stage."),
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False authors and validates the move but writes nothing, so a client can inspect the "
                            + "reply before committing.",
                    },
                },
                ["required"] = new JsonArray("effect", "projectPath"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Runs the tool. The package is read, the move is authored through
    /// <see cref="PerspectiveShowcaseLibrary"/>, the resulting manifest is validated and (unless
    /// <c>save</c> is false) written through the same atomic manifest-last save every package tool uses.
    /// Every refusal happens before the document is touched.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing or malformed, the folder is not a
    /// project, or the move was refused.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the resulting manifest is invalid.</exception>
    /// <exception cref="ProjectConflictException">The package changed on disk since it was read.</exception>
    /// <exception cref="IOException">The package cannot be written.</exception>
    public static async Task<JsonObject> CallPerspectiveShowcaseAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadPerspectiveShowcaseString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to author into.");
        string effectText = ReadPerspectiveShowcaseString(arguments, "effect")
            ?? throw new ArgumentException("Pass an effect: " + string.Join(", ", PerspectiveShowcaseEffects) + ".");
        string effect = PerspectiveShowcaseEffectName(effectText)
            ?? throw new ArgumentException($"'{effectText}' is not a perspective showcase effect; use "
                + string.Join(", ", PerspectiveShowcaseEffects) + ".");
        bool save = ReadPerspectiveShowcaseFlag(arguments, "save", true);
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");

        // Capture the package before reading it: a writer racing this call makes the save refuse rather
        // than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var document = new EditorDocument(snapshot);

        var affected = new List<Guid>();
        int startFrame, endFrame;
        int seamFrame = -1;
        bool applied;
        switch (effect)
        {
            case "floatingCardTilt":
            {
                var layerId = ReadPerspectiveShowcaseLayerId(arguments, "layerId", effect);
                startFrame = Math.Max(0, ReadPerspectiveShowcaseInteger(arguments, "startFrame", 0));
                endFrame = ReadPerspectiveShowcaseEndFrame(arguments, startFrame);
                applied = PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, layerId, startFrame, endFrame,
                    ReadPerspectiveShowcaseNumber(arguments, "maxTiltX", PerspectiveShowcaseLibrary.DefaultTiltXDeg),
                    ReadPerspectiveShowcaseNumber(arguments, "maxTiltY", PerspectiveShowcaseLibrary.DefaultTiltYDeg),
                    ReadPerspectiveShowcaseNumber(arguments, "perspective", PerspectiveShowcaseLibrary.DefaultPerspective));
                if (applied) affected.Add(layerId);
                break;
            }
            case "orbitCarousel":
            {
                var layerIds = ReadPerspectiveShowcaseLayerIds(arguments, effect);
                startFrame = Math.Max(0, ReadPerspectiveShowcaseInteger(arguments, "startFrame", 0));
                endFrame = ReadPerspectiveShowcaseEndFrame(arguments, startFrame);
                applied = PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, layerIds, startFrame, endFrame,
                    ReadPerspectiveShowcaseNumber(arguments, "radiusPx", PerspectiveShowcaseLibrary.DefaultOrbitRadiusPx),
                    ReadPerspectiveShowcaseNumber(arguments, "perspective", PerspectiveShowcaseLibrary.DefaultOrbitPerspective));
                if (applied) affected.AddRange(layerIds);
                break;
            }
            default:
            {
                var frontLayerId = ReadPerspectiveShowcaseLayerId(arguments, "layerId", effect);
                var backLayerId = ReadPerspectiveShowcaseLayerId(arguments, "backLayerId", effect);
                int durationFrames = ReadPerspectiveShowcaseInteger(arguments, "durationFrames", PerspectiveShowcaseLibrary.DefaultFlipFrames);
                startFrame = Math.Max(0, ReadPerspectiveShowcaseInteger(arguments, "flipStartFrame",
                    ReadPerspectiveShowcaseInteger(arguments, "startFrame", 0)));
                endFrame = startFrame + Math.Max(0, durationFrames);
                applied = PerspectiveShowcaseLibrary.ApplyComicPageFlip(document, frontLayerId, backLayerId, startFrame, durationFrames);
                if (applied)
                {
                    affected.Add(frontLayerId);
                    affected.Add(backLayerId);
                    seamFrame = startFrame + durationFrames / 2;
                }
                break;
            }
        }

        if (!applied)
            throw new ArgumentException($"The {effect} showcase was refused and nothing was written: {PerspectiveShowcaseRefusal(effect)}");

        var written = document.Snapshot;
        ProjectValidator.Validate(written.Manifest);

        if (save)
        {
            // Every asset the package already held is still on disk with these bytes: a showcase writes
            // motion only, never pixels.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(written, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        var reply = new JsonObject
        {
            ["tool"] = PerspectiveShowcaseToolName,
            ["projectPath"] = projectPath,
            ["effect"] = effect,
            ["startFrame"] = startFrame,
            ["endFrame"] = endFrame,
            ["frames"] = Math.Max(0, endFrame - startFrame),
            ["seamFrame"] = seamFrame < 0 ? null : seamFrame,
            ["layers"] = DescribePerspectiveShowcase(written.Manifest, affected),
            ["layerCount"] = written.Manifest.Layers.Count,
            ["timeline"] = new JsonObject
            {
                ["durationFrames"] = written.Manifest.Timeline?.DurationFrames ?? 0,
                ["framesPerSecond"] = written.Manifest.Timeline?.FramesPerSecond ?? 0,
            },
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. Every key is an ordinary editable track entry; one Undo in the "
                    + "editor removes the whole move. Reopen the project if it is open with unsaved changes."
                : "Dry run: the move was authored and validated, but nothing was written.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply.ToJsonString() }),
        };
    }

    /// <summary>The canonical effect name, or <see langword="null"/> when the text names no move.</summary>
    private static string? PerspectiveShowcaseEffectName(string effect) => effect.Trim().ToLowerInvariant() switch
    {
        "floatingcardtilt" or "floating-tilt" or "floatingtilt" or "cardtilt" or "tilt" or "float" => "floatingCardTilt",
        "orbitcarousel" or "orbit-carousel" or "carousel" or "orbit" or "ring" => "orbitCarousel",
        "comicpageflip" or "comic-page-flip" or "pageflip" or "page-flip" or "flip" or "pageturn" => "comicPageFlip",
        _ => null,
    };

    /// <summary>The exact limits a refused call broke, so the client can fix the arguments in one round.</summary>
    private static string PerspectiveShowcaseRefusal(string effect) => effect switch
    {
        "floatingCardTilt" =>
            "layerId must name a pixel layer that is not a group or an adjustment layer, its position must be unlocked, "
            + "the window must hold at least " + PerspectiveShowcaseLibrary.MinimumSpanFrames + " frames inside the timeline, "
            + $"maxTiltX and maxTiltY must be {PerspectiveShowcaseLibrary.MinTiltDeg}-{PerspectiveShowcaseLibrary.MaxTiltDeg} degrees, "
            + $"and perspective must be {PerspectiveShowcaseLibrary.MinPerspective}-{PerspectiveShowcaseLibrary.MaxPerspective} pixels.",
        "orbitCarousel" =>
            "layerIds must name " + PerspectiveShowcaseLibrary.MinCarouselLayers + "-"
            + PerspectiveShowcaseLibrary.MaxCarouselLayers + " distinct pixel layers that are not groups or adjustment layers, "
            + "with unlocked positions, the window must hold at least " + PerspectiveShowcaseLibrary.MinimumSpanFrames
            + " frames inside the timeline, "
            + $"radiusPx must be at least {PerspectiveShowcaseLibrary.MinRadiusPx} pixels, "
            + $"and perspective must be {PerspectiveShowcaseLibrary.MinPerspective}-{PerspectiveShowcaseLibrary.MaxPerspective} pixels.",
        _ =>
            "layerId and backLayerId must name two different pixel layers that are not groups or adjustment layers, with "
            + $"unlocked positions, durationFrames must be at least {PerspectiveShowcaseLibrary.MinimumSpanFrames} frames, "
            + "and the whole turn must fit inside the timeline.",
    };

    /// <summary>Reads the exclusive end of a tilt or carousel window.</summary>
    private static int ReadPerspectiveShowcaseEndFrame(JsonObject arguments, int startFrame) =>
        arguments["endFrame"] is null
            ? startFrame + DefaultShowcaseSpanFrames
            : ReadPerspectiveShowcaseInteger(arguments, "endFrame", startFrame + DefaultShowcaseSpanFrames);

    /// <summary>One layer reference an effect needs by name.</summary>
    private static Guid ReadPerspectiveShowcaseLayerId(JsonObject arguments, string name, string effect)
    {
        string text = ReadPerspectiveShowcaseString(arguments, name)
            ?? throw new ArgumentException($"Pass {name}: the {effect} effect needs this layer id.");
        return Guid.TryParse(text, out var id) && id != Guid.Empty
            ? id
            : throw new ArgumentException($"'{name}' must be a layer UUID, not '{text}'.");
    }

    /// <summary>The carousel's ring, in the caller's order.</summary>
    private static List<Guid> ReadPerspectiveShowcaseLayerIds(JsonObject arguments, string effect)
    {
        if (arguments["layerIds"] is not JsonArray nodes)
            throw new ArgumentException($"Pass layerIds: the {effect} effect needs an array of layer UUIDs.");
        var layerIds = new List<Guid>(nodes.Count);
        foreach (var node in nodes)
        {
            if (node is not JsonValue value || !value.TryGetValue<string>(out string? text) || !Guid.TryParse(text, out var id))
                throw new ArgumentException("Every layerIds entry must be a layer UUID.");
            layerIds.Add(id);
        }
        return layerIds;
    }

    /// <summary>Reports what a move actually keyed, so a client can verify it without reading the file.</summary>
    private static JsonArray DescribePerspectiveShowcase(ProjectManifest manifest, IReadOnlyList<Guid> layerIds)
    {
        var timeline = manifest.Timeline;
        var described = new JsonArray();
        foreach (var layerId in layerIds)
        {
            var layer = manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId);
            var track = timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
            var keys = new JsonObject();
            if (track is not null)
            {
                foreach (var (property, name) in PerspectiveShowcaseTracks)
                {
                    int count = track.Keys(property).Count;
                    if (count > 0) keys[name] = count;
                }
            }
            described.Add(new JsonObject
            {
                ["layerId"] = ProjectValidator.Uuid(layerId),
                ["name"] = layer?.Name ?? "",
                ["inFrame"] = track?.InFrame ?? 0,
                ["outFrame"] = track?.OutFrame ?? 0,
                ["keys"] = keys,
            });
        }
        return described;
    }

    private static string? ReadPerspectiveShowcaseString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static double ReadPerspectiveShowcaseNumber(JsonObject arguments, string name, double fallback)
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

    private static int ReadPerspectiveShowcaseInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 14.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && double.IsFinite(number) && Math.Abs(number - Math.Round(number)) < 1e-9)
                return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static bool ReadPerspectiveShowcaseFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
