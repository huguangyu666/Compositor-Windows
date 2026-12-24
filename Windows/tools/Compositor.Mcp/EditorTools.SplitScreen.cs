using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_split_screen</c> tool: one call that builds a multi-picture layout — a two-way split
/// with both panels sliding in, the 2 x 2 reaction wall, a rounded and shadowed picture-in-picture
/// inset, or the accent bar that turns a split into a showdown — instead of placing layers one
/// transform at a time.
/// <para>
/// Like <c>editor_choreograph_layers</c> and <c>editor_reframe_aspect_ratio</c>, this one runs inside
/// the server: it reads the <c>.comp</c> folder named by <c>projectPath</c>, lets
/// <see cref="SplitScreenLayoutLibrary"/> write the placements and transform tracks through the same
/// single-step automation the app uses, validates the manifest with
/// <see cref="ProjectValidator.Validate"/>, and writes it back through
/// <see cref="ProjectStore.SaveAsync"/> with the package digest it captured before reading, so a
/// package another writer moved on disk is refused instead of overwritten. No running editor, no open
/// project and no network are needed, and the same arguments always produce the same bytes.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the finishing surface is grouped under, the
/// same way <see cref="EditorTools.ChoreographyTools"/> and <see cref="EditorTools.AspectReframeTools"/>
/// are. Registering it takes two lines in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.SplitScreenTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsSplitScreenTool(name)) return await EditorTools.CallSplitScreenAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string SplitScreenToolName = "editor_split_screen";

    /// <summary>The four layouts the tool exposes, in the order the schema advertises them.</summary>
    public static IReadOnlyList<string> SplitScreenActions { get; } =
        ["twoWay", "quadrant", "pictureInPicture", "divider"];

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallSplitScreenAsync"/> so a server that keeps
    /// its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> SplitScreenTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = SplitScreenToolName,
            ["description"] = "Build a multi-picture layout in a saved .comp project in one call, without a running editor: "
                + "a two-way split whose panels slide in, the 2x2 reaction wall, a rounded and shadowed picture-in-picture inset, "
                + "or the accent bar that fills the gutter between two panels. Every layout writes ordinary placements, clips and "
                + "transform keys, so the result stays editable frame by frame, and each call is one atomic edit of the saved "
                + "package — a single Undo in the editor reverts all of it. action=twoWay cuts the frame along a vertical divider "
                + "(left and right panels) or, with vertical=false, a horizontal one (top and bottom): each panel is separated "
                + "from the other by gutterPx, both are visible from startFrame through endFrame (exclusive), and with "
                + "animateSlideIn the pictures start fully outside the frame and settle onto their panels through a smooth ease "
                + "on the halfway frame. action=quadrant lays four pictures out row-major (top left, top right, bottom left, "
                + "bottom right) with gutterPx between the cells. action=pictureInPicture insets one picture in corner, keeps its "
                + "own aspect ratio at widthFrac of the canvas width shrunk to fit inside marginPx, rounds its corners with a "
                + "mask on the layer's own pixels, and gives it a stroke and a soft shadow sized to the inset — a stroke or "
                + "shadow the layer already carries, and an existing mask, are kept. action=divider lays a full-height (or "
                + "full-width) color bar through the middle of the frame as an ordinary layer at the top of the stack, which is "
                + "what turns a transparent gutter into a visible versus mark. Panels become their layers' frames: the artwork "
                + "is fitted to the panel exactly, like a free transform. Folders, adjustment layers, layers without pixels, "
                + "locked positions, native media clips and duplicate ids are refused rather than half-applied, the manifest is "
                + "validated, and save=false computes and validates everything without writing. No upload and no editor "
                + "process is required.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["action"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(SplitScreenActions.Select(action => (JsonNode?)JsonValue.Create(action)).ToArray()),
                        ["description"] = "twoWay: left/right or top/bottom split with a slide-in. quadrant: the 2x2 reaction wall. "
                            + "pictureInPicture: a rounded, stroked, shadowed inset. divider: the accent bar between two panels.",
                    },
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to lay out."),
                    ["leftOrTopLayerId"] = Field("string", "twoWay: the layer taking the left panel, or the top one when vertical is false. "
                        + "Pass rightOrBottomLayerId with it, or two ids in layerIds."),
                    ["rightOrBottomLayerId"] = Field("string", "twoWay: the layer taking the right panel, or the bottom one when vertical is false."),
                    ["pipLayerId"] = Field("string", "pictureInPicture: the layer that becomes the inset. layerId and a one-entry layerIds are accepted too."),
                    ["layerIds"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 1, ["maxItems"] = SplitScreenLayoutLibrary.QuadrantLayerCount,
                        ["uniqueItems"] = true,
                        ["items"] = new JsonObject { ["type"] = "string" },
                        ["description"] = "quadrant: exactly four layer UUIDs in row-major order. twoWay: exactly two, left/top first. "
                            + "pictureInPicture: exactly one.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["maximum"] = ProjectTimeline.MaxFrames - SplitScreenLayoutLibrary.MinSpanFrames,
                        ["description"] = "First frame the layout is on screen. A timeline shorter than the requested range grows to hold it.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = SplitScreenLayoutLibrary.MinSpanFrames, ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "Exclusive end frame; it must sit at least two frames after startFrame.",
                    },
                    ["vertical"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "twoWay/divider: true cuts down the middle (left and right panels, a full-height bar); "
                            + "false cuts across it (top and bottom panels, a full-width bar).",
                    },
                    ["gutterPx"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = SplitScreenLayoutLibrary.MinGutterPx,
                        ["maximum"] = SplitScreenLayoutLibrary.MaxGutterPx, ["default"] = 8,
                        ["description"] = "twoWay/quadrant: gap between the panels in document pixels, narrow enough to leave "
                            + "every panel at least one pixel wide. The gap is transparent until a divider bar covers it.",
                    },
                    ["animateSlideIn"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "twoWay: true slides each panel in from its own outer edge; false places both panels and "
                            + "writes nothing but their clips.",
                    },
                    ["corner"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(SplitScreenLayoutLibrary.CornerNames.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray()),
                        ["default"] = "bottom-right",
                        ["description"] = "pictureInPicture: the corner to sit in. bottom-right, bottom-left, top-right and top-left "
                            + "are also accepted as BottomRight/bottomRight, left-top and the tl/tr/bl/br abbreviations.",
                    },
                    ["widthFrac"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = SplitScreenLayoutLibrary.MinPipWidthFraction,
                        ["maximum"] = SplitScreenLayoutLibrary.MaxPipWidthFraction, ["default"] = .28,
                        ["description"] = "pictureInPicture: width of the inset as a fraction of the canvas width; the height "
                            + "follows from the picture's own aspect ratio.",
                    },
                    ["marginPx"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = SplitScreenLayoutLibrary.MinPipMarginPx,
                        ["maximum"] = SplitScreenLayoutLibrary.MaxPipMarginPx, ["default"] = 28,
                        ["description"] = "pictureInPicture: distance in document pixels from the two canvas edges the corner touches.",
                    },
                    ["thicknessPx"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = SplitScreenLayoutLibrary.MinBarThicknessPx,
                        ["maximum"] = SplitScreenLayoutLibrary.MaxBarThicknessPx, ["default"] = 8,
                        ["description"] = "divider: thickness of the bar in document pixels, no thicker than the dimension it crosses.",
                    },
                    ["color"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 3, ["maxItems"] = 4,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "divider: [red, green, blue] or [red, green, blue, alpha] from 0 to 1; the default is "
                            + "an opaque white. The alpha is baked into the bar's pixels.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False computes and validates the layout but writes nothing, so a client can inspect the reply first.",
                    },
                },
                ["required"] = new JsonArray("action", "projectPath", "startFrame", "endFrame"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>Whether the name belongs to this tool, so a server can dispatch it before its live-editor fallback.</summary>
    public static bool IsSplitScreenTool(string name) => string.Equals(name, SplitScreenToolName, StringComparison.Ordinal);

    /// <summary>
    /// Reads the package, applies one layout as a single automation step, validates the result and saves
    /// it with the digest guard. Nothing is written when the layout is refused, so a failed call leaves
    /// the project exactly as it was.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing, malformed, or names a layer the layout cannot place.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the laid-out manifest is invalid.</exception>
    /// <exception cref="IOException">The package cannot be read or written.</exception>
    public static async Task<JsonObject> CallSplitScreenAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string action = ReadSplitScreenString(arguments, "action")
            ?? throw new ArgumentException("Pass action: " + string.Join(", ", SplitScreenActions) + ".");
        if (!SplitScreenActions.Contains(action, StringComparer.Ordinal))
            throw new ArgumentException($"'{action}' is not a split screen action; use " + string.Join(", ", SplitScreenActions) + ".");
        string projectPath = ReadSplitScreenString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to lay out.");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
        int startFrame = ReadSplitScreenRequiredInteger(arguments, "startFrame");
        int endFrame = ReadSplitScreenRequiredInteger(arguments, "endFrame");
        bool vertical = ReadSplitScreenFlag(arguments, "vertical", true);
        bool save = ReadSplitScreenFlag(arguments, "save", true);

        // Capture the package before reading it: a writer racing this call makes the save refuse rather
        // than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var document = new EditorDocument(snapshot);
        var known = snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();

        bool applied = action switch
        {
            "twoWay" => ApplyTwoWay(document, arguments, startFrame, endFrame, vertical),
            "quadrant" => ApplyQuadrant(document, arguments, startFrame, endFrame),
            "pictureInPicture" => ApplyInset(document, arguments, startFrame, endFrame),
            _ => SplitScreenLayoutLibrary.ApplySplitDividerBars(document, startFrame, endFrame, vertical,
                ReadSplitScreenNumber(arguments, "thicknessPx", 8), ReadSplitScreenColor(arguments)),
        };
        if (!applied) throw new ArgumentException(SplitScreenRefusal(action));

        var split = document.Snapshot;
        ProjectValidator.Validate(split.Manifest);

        if (save)
        {
            // Every asset the package already held is still on disk with these bytes; a layout moves
            // placements, clips and keys, so none of them is re-encoded. The divider bar's PNG and an
            // inset's rounded-corner mask are new and are written.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(split, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        var added = split.Manifest.Layers.Where(layer => !known.Contains(layer.Id)).Select(layer => ProjectValidator.Uuid(layer.Id)).ToArray();
        var result = new JsonObject
        {
            ["tool"] = SplitScreenToolName,
            ["action"] = action,
            ["projectPath"] = projectPath,
            ["canvas"] = new JsonObject
            {
                ["width"] = split.Manifest.Width,
                ["height"] = split.Manifest.Height,
            },
            ["vertical"] = vertical,
            ["startFrame"] = startFrame,
            ["endFrame"] = endFrame,
            ["timeline"] = SplitScreenTimeline(split.Manifest.Timeline),
            ["layers"] = SplitScreenLayers(split.Manifest, arguments),
            ["createdLayerIds"] = new JsonArray(added.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. The layout is one automation step, so a single Undo in the editor reverts all of it."
                : "Dry run: the layout was written into a detached draft and validated, but nothing was saved.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.ToJsonString() }),
        };
    }

    /// <summary>The <c>twoWay</c> layout, so its argument combination reads in one place.</summary>
    private static bool ApplyTwoWay(EditorDocument document, JsonObject arguments, int startFrame, int endFrame, bool vertical)
    {
        var (first, second) = ReadSplitScreenPair(arguments);
        return SplitScreenLayoutLibrary.ApplyTwoWaySplit(document, first, second, startFrame, endFrame,
            vertical, ReadSplitScreenNumber(arguments, "gutterPx", 8), ReadSplitScreenFlag(arguments, "animateSlideIn", true));
    }

    /// <summary>The <c>quadrant</c> layout, so its argument combination reads in one place.</summary>
    private static bool ApplyQuadrant(EditorDocument document, JsonObject arguments, int startFrame, int endFrame)
    {
        var layerIds = ReadSplitScreenLayerIds(arguments);
        if (layerIds.Count != SplitScreenLayoutLibrary.QuadrantLayerCount)
            throw new ArgumentException("Pass layerIds with exactly " + SplitScreenLayoutLibrary.QuadrantLayerCount
                + " layer UUIDs, in row-major order: top left, top right, bottom left, bottom right.");
        return SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(document, layerIds, startFrame, endFrame,
            ReadSplitScreenNumber(arguments, "gutterPx", 8));
    }

    /// <summary>The <c>pictureInPicture</c> layout, so its argument combination reads in one place.</summary>
    private static bool ApplyInset(EditorDocument document, JsonObject arguments, int startFrame, int endFrame)
    {
        Guid layerId = ReadSplitScreenSingleLayer(arguments);
        string corner = ReadSplitScreenString(arguments, "corner") ?? SplitScreenLayoutLibrary.Name(SplitScreenCorner.BottomRight);
        return SplitScreenLayoutLibrary.ApplyPictureInPicture(document, layerId, startFrame, endFrame, corner,
            ReadSplitScreenNumber(arguments, "widthFrac", .28), ReadSplitScreenNumber(arguments, "marginPx", 28));
    }

    /// <summary>Says which argument combination the library refused, so the client can correct it.</summary>
    private static string SplitScreenRefusal(string action) => action switch
    {
        "twoWay" => "The two-way split was refused: pass two distinct drawable, unlocked layer UUIDs (leftOrTopLayerId with "
            + "rightOrBottomLayerId, or two layerIds); startFrame at least 0; endFrame at least "
            + $"{SplitScreenLayoutLibrary.MinSpanFrames} frames after startFrame and within {ProjectTimeline.MaxFrames}; "
            + $"gutterPx {SplitScreenLayoutLibrary.MinGutterPx}-{SplitScreenLayoutLibrary.MaxGutterPx} and narrow enough to leave "
            + "each panel at least one pixel wide. Folders, adjustment layers, layers without pixels, locked positions and media "
            + "clips are refused.",
        "quadrant" => "The reaction wall was refused: pass exactly four distinct drawable, unlocked layer UUIDs; startFrame at "
            + $"least 0; endFrame at least {SplitScreenLayoutLibrary.MinSpanFrames} frames after startFrame and within "
            + $"{ProjectTimeline.MaxFrames}; gutterPx {SplitScreenLayoutLibrary.MinGutterPx}-{SplitScreenLayoutLibrary.MaxGutterPx} "
            + "and narrow enough to leave every cell at least one pixel wide. Folders, adjustment layers, layers without pixels, "
            + "locked positions and media clips are refused.",
        "pictureInPicture" => "The picture-in-picture inset was refused: pass one drawable, unlocked layer UUID; startFrame at "
            + $"least 0; endFrame at least {SplitScreenLayoutLibrary.MinSpanFrames} frames after startFrame and within "
            + $"{ProjectTimeline.MaxFrames}; corner one of {string.Join(", ", SplitScreenLayoutLibrary.CornerNames)}; widthFrac "
            + $"{SplitScreenLayoutLibrary.MinPipWidthFraction}-{SplitScreenLayoutLibrary.MaxPipWidthFraction}; marginPx "
            + $"{SplitScreenLayoutLibrary.MinPipMarginPx}-{SplitScreenLayoutLibrary.MaxPipMarginPx} and less than half the canvas. "
            + "Folders, adjustment layers, layers without pixels, locked positions and media clips are refused.",
        _ => "The divider bar was refused: startFrame at least 0; endFrame at least "
            + $"{SplitScreenLayoutLibrary.MinSpanFrames} frames after startFrame and within {ProjectTimeline.MaxFrames}; "
            + $"thicknessPx {SplitScreenLayoutLibrary.MinBarThicknessPx}-{SplitScreenLayoutLibrary.MaxBarThicknessPx} and no thicker "
            + "than the dimension it crosses; and color three or four finite channels from 0 to 1.",
    };

    /// <summary>The timeline a layout produced, in the shape the app's own state reporting uses.</summary>
    private static JsonObject SplitScreenTimeline(ProjectTimeline? timeline) => timeline is null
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
    /// What each requested layer ended up with: its placement, its clip and how many keys the layout
    /// wrote, so a client can confirm the split without re-reading the manifest.
    /// </summary>
    private static JsonArray SplitScreenLayers(ProjectManifest manifest, JsonObject arguments)
    {
        var described = new JsonArray();
        foreach (var text in SplitScreenLayerTexts(arguments))
        {
            if (!Guid.TryParse(text, out var layerId)) continue;
            var layer = manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId);
            if (layer is null) continue;
            var track = manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
            described.Add(new JsonObject
            {
                ["layerId"] = ProjectValidator.Uuid(layerId),
                ["layerName"] = layer.Name,
                ["visible"] = layer.IsVisible,
                ["x"] = Math.Round(layer.Transform.Origin.X, 6),
                ["y"] = Math.Round(layer.Transform.Origin.Y, 6),
                ["width"] = Math.Round(layer.Transform.Size.Width, 6),
                ["height"] = Math.Round(layer.Transform.Size.Height, 6),
                ["hasMask"] = layer.MaskFile is not null,
                ["inFrame"] = track?.InFrame,
                ["outFrame"] = track?.OutFrame,
                ["positionXKeys"] = track?.PositionX.Count ?? 0,
                ["positionYKeys"] = track?.PositionY.Count ?? 0,
            });
        }
        return described;
    }

    /// <summary>The ids the caller named, however this action spelled them, for the reply only.</summary>
    private static IEnumerable<string> SplitScreenLayerTexts(JsonObject arguments)
    {
        foreach (string name in new[] { "leftOrTopLayerId", "rightOrBottomLayerId", "pipLayerId", "layerId" })
        {
            if (arguments[name] is JsonValue single && single.TryGetValue(out string? one) && one is not null) yield return one;
        }
        if (arguments["layerIds"] is not JsonArray array) yield break;
        foreach (var node in array)
            if (node is JsonValue value && value.TryGetValue(out string? text) && text is not null) yield return text;
    }

    /// <summary>The two ids of a two-way split: the named pair, or the two ids in <c>layerIds</c>.</summary>
    private static (Guid First, Guid Second) ReadSplitScreenPair(JsonObject arguments)
    {
        string? first = ReadSplitScreenString(arguments, "leftOrTopLayerId");
        string? second = ReadSplitScreenString(arguments, "rightOrBottomLayerId");
        if (first is null && second is null)
        {
            var pair = ReadSplitScreenLayerIds(arguments);
            if (pair.Count != 2) throw new ArgumentException("Pass leftOrTopLayerId and rightOrBottomLayerId, or exactly two layerIds.");
            return (pair[0], pair[1]);
        }
        if (first is null || second is null)
            throw new ArgumentException("Pass both leftOrTopLayerId and rightOrBottomLayerId; one panel cannot split alone.");
        if (!Guid.TryParse(first, out var leftOrTop) || !Guid.TryParse(second, out var rightOrBottom))
            throw new ArgumentException("leftOrTopLayerId and rightOrBottomLayerId must be layer UUIDs.");
        return (leftOrTop, rightOrBottom);
    }

    /// <summary>The one layer a picture-in-picture inset moves: <c>pipLayerId</c>, <c>layerId</c> or a one-entry list.</summary>
    private static Guid ReadSplitScreenSingleLayer(JsonObject arguments)
    {
        string? text = ReadSplitScreenString(arguments, "pipLayerId") ?? ReadSplitScreenString(arguments, "layerId");
        if (text is null && arguments["layerIds"] is JsonArray single)
        {
            if (single.Count != 1) throw new ArgumentException("pictureInPicture insets one layer: pass pipLayerId, layerId, or layerIds with exactly one UUID.");
            if (single[0] is JsonValue value && value.TryGetValue(out string? only)) text = only;
        }
        if (text is null || !Guid.TryParse(text, out var layerId))
            throw new ArgumentException("Pass pipLayerId: the layer UUID that becomes the inset.");
        return layerId;
    }

    private static List<Guid> ReadSplitScreenLayerIds(JsonObject arguments)
    {
        if (arguments["layerIds"] is not JsonArray array || array.Count == 0)
            throw new ArgumentException("Pass layerIds: the layer UUIDs this layout arranges.");
        var layerIds = new List<Guid>(array.Count);
        foreach (var node in array)
        {
            if (node is not JsonValue value || !value.TryGetValue(out string? text) || text is null || !Guid.TryParse(text, out var layerId))
                throw new ArgumentException("Every layerIds entry must be a layer UUID.");
            layerIds.Add(layerId);
        }
        return layerIds;
    }

    /// <summary>The bar color as straight sRGB: three channels, or four with alpha, each 0–1.</summary>
    private static ColorRgba? ReadSplitScreenColor(JsonObject arguments)
    {
        if (arguments["color"] is not { } node) return null;
        if (node is not JsonArray channels || channels.Count is < 3 or > 4)
            throw new ArgumentException("color must be [red, green, blue] or [red, green, blue, alpha].");
        double Channel(int index)
        {
            if (channels[index] is JsonValue value)
            {
                if (value.TryGetValue(out double number) && double.IsFinite(number) && number is >= 0 and <= 1) return number;
                if (value.TryGetValue(out int whole) && whole is >= 0 and <= 1) return whole;
            }
            throw new ArgumentException($"color channel {index + 1} must be a finite number from 0 to 1.");
        }
        double alpha = channels.Count == 4 ? Channel(3) : 1;
        return new ColorRgba(Channel(0), Channel(1), Channel(2), alpha);
    }

    private static string? ReadSplitScreenString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadSplitScreenRequiredInteger(JsonObject arguments, string name)
    {
        int value = ReadSplitScreenInteger(arguments, name, -1);
        if (value < 0) throw new ArgumentException($"Pass {name}: a frame number, at least 0.");
        return value;
    }

    private static int ReadSplitScreenInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int number)) return number;
            // A client that wrote 24.0 for a whole number meant the same frame.
            if (value.TryGetValue(out double whole) && whole is >= int.MinValue and <= int.MaxValue && whole == Math.Floor(whole))
                return (int)whole;
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadSplitScreenNumber(JsonObject arguments, string name, double fallback)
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

    private static bool ReadSplitScreenFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
