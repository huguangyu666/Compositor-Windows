using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_scene_transition</c> tool: the four shot-to-shot transitions of
/// <see cref="TransitionPackLibrary"/> — dip to color, whip push, zoom punch and cross dissolve — in one
/// call on a saved package. Like <c>editor_choreograph_layers</c> and <c>editor_reframe_aspect_ratio</c>
/// it runs inside this server and needs no running editor: it reads the <c>.comp</c> folder named by
/// <c>projectPath</c>, lets the library write its clip and keyframe edit through the same single-step
/// automation the app uses, validates the manifest with <see cref="ProjectValidator.Validate"/> and
/// writes it back through <see cref="ProjectStore.SaveAsync"/> with the package digest it captured
/// before reading, so a package another writer moved on disk is refused instead of overwritten.
/// <para>
/// This file extends the <c>EditorTools</c> partial class <c>EditorTools.Choreography.cs</c> also
/// extends, not the <c>Program</c> partial class the live-editor tools extend: registering it takes
/// exactly two lines in <c>Program.cs</c> —
/// <c>foreach (var tool in EditorTools.SceneTransitionTools()) ((JsonArray)result["tools"]!).Add(tool);</c>
/// in <c>ToolsList</c>, and
/// <c>if (EditorTools.IsSceneTransitionTool(name)) return await EditorTools.CallSceneTransitionAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c>, because that fallback expects a live
/// editor pipe and would otherwise report an unknown live tool.
/// </para>
/// <para>
/// The edit itself belongs to <see cref="TransitionPackLibrary"/>: two adjacent shots are re-timed into
/// one window, keyed on every frame of it and handed over on the window's own curve, so the transition
/// plays natively in the app, stays editable afterwards and reverts in one Undo there. <c>save=false</c>
/// computes and validates the same edit without writing anything.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string SceneTransitionToolName = "editor_scene_transition";

    /// <summary>
    /// The library's own default span per action, so a client that omits <c>durationFrames</c> gets the
    /// same transition the C# API builds with no arguments.
    /// </summary>
    private static readonly Dictionary<string, int> SceneTransitionDurations = new(StringComparer.Ordinal)
    {
        ["dip_to_color"] = TransitionPackLibrary.DefaultDipToColorFrames,
        ["whip_push"] = TransitionPackLibrary.DefaultWhipPushFrames,
        ["zoom_punch"] = TransitionPackLibrary.DefaultZoomPunchFrames,
        ["cross_dissolve"] = TransitionPackLibrary.DefaultCrossDissolveFrames,
    };

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallSceneTransitionAsync"/> so a server that
    /// keeps its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> SceneTransitionTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        var actions = new JsonArray(SceneTransitionDurations.Keys.Select(key => (JsonNode?)JsonValue.Create(key)).ToArray());

        yield return new JsonObject
        {
            ["name"] = SceneTransitionToolName,
            ["description"] = "Cut between two adjacent shots with one of four cinema transitions, in one call, on the .comp folder named by "
                + "projectPath. Both shots are re-timed into one window — a clip is only ever widened to cover it, never shortened — and keyed "
                + "on every frame of it, so the transition plays natively, stays editable in the app and reverts in a single Undo. Each shot's "
                + "first key lands on the window's first frame and its last on the window's last frame, so nothing leaks onto a neighboring frame. "
                + "Actions: dip_to_color dips the outgoing shot through a flat color card inserted above the pair and brings the incoming shot in "
                + "as that color drains (dipColor, default black — this is the black flash, the white flash and the color-wipe flash); whip_push "
                + "pushes the outgoing plate out and rides the incoming one in on the same progress at the same distance, so no gap can open "
                + "between them, with a three-frame motion blur on the seam (direction left, right, up or down); zoom_punch accelerates the "
                + "outgoing plate into peakScale and starts the incoming plate at that same magnification before it settles, so the cut hides "
                + "inside one continuous zoom (peakScale 1.05-4, default 1.45); cross_dissolve crossfades the two shots on one curve while they "
                + "breathe outward, so a fast blend reads like an iris or fan opening instead of a ghost. Omit durationFrames for the action's own "
                + "default (dip_to_color 16, whip_push 14, zoom_punch 14, cross_dissolve 18). Folders, adjustment layers, unlocked-position "
                + "requirements, media offsets outside the timeline and a window that would leave the timeline are refused rather than clamped. "
                + "The manifest is validated and saved atomically with the package digest guard; save=false is a dry run. No upload, no network.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["action"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = actions,
                        ["description"] = "Transition to apply: dip_to_color, whip_push, zoom_punch or cross_dissolve.",
                    },
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to transition in."),
                    ["outgoingLayerId"] = Field("string", "UUID of the shot that leaves on the transition. A drawable, unlocked raster layer."),
                    ["incomingLayerId"] = Field("string", "UUID of the shot that arrives. Must differ from outgoingLayerId."),
                    ["transitionStartFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["maximum"] = ProjectTimeline.MaxFrames - 1,
                        ["description"] = "First frame the transition is visible on. The window is this frame plus durationFrames, and the "
                            + "hand-off sits on transitionStartFrame + durationFrames / 2.",
                    },
                    ["durationFrames"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = TransitionPackLibrary.MinDurationFrames,
                        ["maximum"] = TransitionPackLibrary.MaxDurationFrames,
                        ["description"] = "Length of the window in frames, " + TransitionPackLibrary.MinDurationFrames + "-"
                            + TransitionPackLibrary.MaxDurationFrames + ". Defaults per action: dip_to_color "
                            + $"{TransitionPackLibrary.DefaultDipToColorFrames}, whip_push {TransitionPackLibrary.DefaultWhipPushFrames}, "
                            + $"zoom_punch {TransitionPackLibrary.DefaultZoomPunchFrames}, cross_dissolve "
                            + $"{TransitionPackLibrary.DefaultCrossDissolveFrames}.",
                    },
                    ["dipColor"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 3, ["maxItems"] = 4,
                        ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        ["description"] = "dip_to_color: sRGB [red, green, blue] or [red, green, blue, alpha] to dip through. Omit for black; "
                            + "[1, 1, 1] is the white flash.",
                    },
                    ["direction"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(TransitionPackLibrary.Directions.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "whip_push: the way the picture travels. Matching is case-insensitive; default left.",
                    },
                    ["peakScale"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = TransitionPackLibrary.MinPeakScale,
                        ["maximum"] = TransitionPackLibrary.MaxPeakScale,
                        ["description"] = "zoom_punch: magnification on the hand-off frame, "
                            + $"{TransitionPackLibrary.MinPeakScale}-{TransitionPackLibrary.MaxPeakScale}. Default 1.45.",
                    },
                    ["save"] = Field("boolean", "False computes and validates the transition but writes nothing, so a client can inspect the reply first. Defaults to true."),
                },
                ["required"] = new JsonArray("action", "projectPath", "outgoingLayerId", "incomingLayerId", "transitionStartFrame"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = true, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>Whether the name belongs to this tool, so a server can dispatch it before its live-editor fallback.</summary>
    public static bool IsSceneTransitionTool(string name) => string.Equals(name, SceneTransitionToolName, StringComparison.Ordinal);

    /// <summary>
    /// Reads the package, applies one transition as a single automation step, validates the result and
    /// saves it with the digest guard. Every argument is checked before the package is read and the edit
    /// itself is all-or-nothing, so a refused call writes nothing at all.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing or malformed, the two shots cannot be
    /// transitioned, or the window leaves the timeline.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the transitioned manifest is invalid.</exception>
    /// <exception cref="IOException">The package cannot be read or written.</exception>
    public static async Task<JsonObject> CallSceneTransitionAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string action = ReadSceneTransitionString(arguments, "action")
            ?? throw new ArgumentException("Pass action: " + string.Join(", ", SceneTransitionDurations.Keys) + ".");
        if (!SceneTransitionDurations.TryGetValue(action, out int defaultDuration))
            throw new ArgumentException($"'{action}' is not a scene transition; use "
                + string.Join(", ", SceneTransitionDurations.Keys) + ".");

        string projectPath = ReadSceneTransitionString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to transition in.");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");

        Guid outgoingLayerId = ReadSceneTransitionLayerId(arguments, "outgoingLayerId");
        Guid incomingLayerId = ReadSceneTransitionLayerId(arguments, "incomingLayerId");
        if (outgoingLayerId == incomingLayerId)
            throw new ArgumentException("'outgoingLayerId' and 'incomingLayerId' must name two different shots.");

        int startFrame = ReadSceneTransitionInteger(arguments, "transitionStartFrame", -1);
        if (startFrame is < 0 || startFrame >= ProjectTimeline.MaxFrames)
            throw new ArgumentException($"'transitionStartFrame' must be 0 through {ProjectTimeline.MaxFrames - 1}.");

        int durationFrames = ReadSceneTransitionInteger(arguments, "durationFrames", defaultDuration);
        if (durationFrames is < TransitionPackLibrary.MinDurationFrames or > TransitionPackLibrary.MaxDurationFrames)
            throw new ArgumentException($"'durationFrames' must be {TransitionPackLibrary.MinDurationFrames} through "
                + $"{TransitionPackLibrary.MaxDurationFrames}, or omitted for this action's default of {defaultDuration}.");
        if ((long)startFrame + durationFrames > ProjectTimeline.MaxFrames)
            throw new ArgumentException($"A {durationFrames}-frame window starting at {startFrame} would run past the timeline's "
                + $"{ProjectTimeline.MaxFrames} frames.");

        string? direction = ReadSceneTransitionString(arguments, "direction");
        if (direction is not null && !TransitionPackLibrary.Directions.Contains(direction, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"'direction' must be one of {string.Join(", ", TransitionPackLibrary.Directions)}.");
        double peakScale = ReadSceneTransitionNumber(arguments, "peakScale", 1.45);
        if (!double.IsFinite(peakScale) || peakScale is < TransitionPackLibrary.MinPeakScale or > TransitionPackLibrary.MaxPeakScale)
            throw new ArgumentException($"'peakScale' must be a finite number from {TransitionPackLibrary.MinPeakScale} to "
                + $"{TransitionPackLibrary.MaxPeakScale}.");
        var dipColor = ReadSceneTransitionColor(arguments);
        bool save = ReadSceneTransitionFlag(arguments, "save", true);

        // Capture the package before reading it: a writer racing this call makes the save refuse rather
        // than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var document = new EditorDocument(snapshot);
        var before = snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();

        bool applied = action switch
        {
            "dip_to_color" => TransitionPackLibrary.ApplyDipToColorTransition(
                document, outgoingLayerId, incomingLayerId, startFrame, durationFrames, dipColor),
            "whip_push" => TransitionPackLibrary.ApplyWhipPushTransition(
                document, outgoingLayerId, incomingLayerId, startFrame, durationFrames, direction ?? "left"),
            "zoom_punch" => TransitionPackLibrary.ApplyZoomPunchTransition(
                document, outgoingLayerId, incomingLayerId, startFrame, durationFrames, peakScale),
            _ => TransitionPackLibrary.ApplyCrossDissolveTransition(
                document, outgoingLayerId, incomingLayerId, startFrame, durationFrames),
        };
        if (!applied) throw new ArgumentException(SceneTransitionRefusal(action));

        var transitioned = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(transitioned.Manifest);

        if (save)
        {
            // A transition moves clips and keys and, at most, adds one generated surface: the dip's color
            // card. Every asset the package already held is still on disk with these bytes, so only the
            // card's PNG has to be encoded.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(transitioned, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        var result = new JsonObject
        {
            ["tool"] = SceneTransitionToolName,
            ["action"] = action,
            ["projectPath"] = projectPath,
            ["window"] = new JsonObject
            {
                ["firstFrame"] = startFrame,
                ["peakFrame"] = startFrame + durationFrames / 2,
                ["lastFrame"] = startFrame + durationFrames - 1,
                ["frames"] = durationFrames,
            },
            ["layers"] = DescribeSceneTransition(transitioned.Manifest, outgoingLayerId, incomingLayerId, before),
            ["timeline"] = transitioned.Manifest.Timeline is { } timeline
                ? new JsonObject
                {
                    ["durationFrames"] = timeline.DurationFrames,
                    ["framesPerSecond"] = timeline.FramesPerSecond,
                    ["loop"] = timeline.Loop,
                    ["trackCount"] = timeline.Tracks.Count,
                }
                : new JsonObject { ["exists"] = false },
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. The transition is one automation step, so a single Undo in the editor reverts both shots, their clips and their keys."
                : "Dry run: the transition was written into a detached draft and validated, but nothing was saved.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.ToJsonString() }),
        };
    }

    /// <summary>
    /// The two shots and anything the transition added, with the clip and key count each one ended up
    /// with, so a client can confirm the window without re-reading the manifest.
    /// </summary>
    private static JsonArray DescribeSceneTransition(ProjectManifest manifest, Guid outgoingLayerId,
        Guid incomingLayerId, HashSet<Guid> before)
    {
        var described = new JsonArray();
        var tracks = manifest.Timeline?.Tracks.ToDictionary(track => track.LayerId) ?? [];
        foreach (var layer in manifest.Layers)
        {
            bool shot = layer.Id == outgoingLayerId || layer.Id == incomingLayerId;
            bool added = !before.Contains(layer.Id);
            if (!shot && !added) continue;
            tracks.TryGetValue(layer.Id, out var track);
            described.Add(new JsonObject
            {
                ["layerId"] = ProjectValidator.Uuid(layer.Id),
                ["layerName"] = layer.Name,
                ["role"] = shot ? layer.Id == outgoingLayerId ? "outgoing" : "incoming" : "supporting",
                ["kind"] = layer.Adjustment is { } adjustment
                    ? RawEnumText.Resolve<AdjustmentKind>(Enum.GetName(adjustment.Kind)!)
                    : "raster",
                ["inFrame"] = track?.InFrame,
                ["outFrame"] = track?.OutFrame,
                ["keyCount"] = track is null ? 0 : Enum.GetValues<AnimationProperty>().Sum(property => track.Keys(property).Count),
                ["properties"] = track is null
                    ? new JsonArray()
                    : new JsonArray(Enum.GetValues<AnimationProperty>()
                        .Where(property => track.Keys(property).Count > 0)
                        .Select(property => (JsonNode?)JsonValue.Create(property.ToString()))
                        .ToArray()),
            });
        }
        return described;
    }

    /// <summary>Says which argument combination the library refused, so the client can correct it.</summary>
    private static string SceneTransitionRefusal(string action) => action switch
    {
        "dip_to_color" => "The dip to color was refused: outgoingLayerId and incomingLayerId must be two different drawable, unlocked "
            + "raster layers with no folder, adjustment or broken transform; transitionStartFrame must leave room for durationFrames inside "
            + $"the timeline; durationFrames must be {TransitionPackLibrary.MinDurationFrames}-{TransitionPackLibrary.MaxDurationFrames}; "
            + $"dipColor must be four finite channels from 0 to 1; and the color card must fit the document pixel budget.",
        "whip_push" => "The whip push was refused: outgoingLayerId and incomingLayerId must be two different drawable, unlocked raster "
            + $"layers; transitionStartFrame must leave room for durationFrames ({TransitionPackLibrary.MinDurationFrames}-"
            + $"{TransitionPackLibrary.MaxDurationFrames}) inside the timeline; and direction must be one of "
            + string.Join(", ", TransitionPackLibrary.Directions) + ".",
        "zoom_punch" => "The zoom punch was refused: outgoingLayerId and incomingLayerId must be two different drawable, unlocked raster "
            + $"layers; transitionStartFrame must leave room for durationFrames ({TransitionPackLibrary.MinDurationFrames}-"
            + $"{TransitionPackLibrary.MaxDurationFrames}) inside the timeline; and peakScale must be {TransitionPackLibrary.MinPeakScale}-"
            + $"{TransitionPackLibrary.MaxPeakScale}.",
        _ => "The cross dissolve was refused: outgoingLayerId and incomingLayerId must be two different drawable, unlocked raster layers, "
            + $"and transitionStartFrame must leave room for durationFrames ({TransitionPackLibrary.MinDurationFrames}-"
            + $"{TransitionPackLibrary.MaxDurationFrames}) inside the timeline.",
    };

    private static string? ReadSceneTransitionString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static Guid ReadSceneTransitionLayerId(JsonObject arguments, string name)
    {
        string text = ReadSceneTransitionString(arguments, name)
            ?? throw new ArgumentException($"Pass {name}: the layer UUID of one of the two shots.");
        if (!Guid.TryParse(text, out var layerId) || layerId == Guid.Empty)
            throw new ArgumentException($"'{name}' must be a layer UUID from get_project_state.");
        return layerId;
    }

    private static int ReadSceneTransitionInteger(JsonObject arguments, string name, int fallback)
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

    private static double ReadSceneTransitionNumber(JsonObject arguments, string name, double fallback) =>
        arguments[name] is { } node ? ReadSceneTransitionValue(node, name) : fallback;

    /// <summary>
    /// One finite number out of a JSON node. A whole number arrives as an int when a client writes
    /// <c>1</c> and as a double when it writes <c>1.0</c>; both mean the same channel.
    /// </summary>
    private static double ReadSceneTransitionValue(JsonNode node, string name)
    {
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number) && double.IsFinite(number)) return number;
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide)) return wide;
        }
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadSceneTransitionFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    /// <summary>
    /// The optional dip color, or null when the caller left it out so the library's own default applies.
    /// Three channels are an opaque color; a fourth is its alpha.
    /// </summary>
    private static ColorRgba? ReadSceneTransitionColor(JsonObject arguments)
    {
        if (arguments["dipColor"] is not { } node) return null;
        if (node is not JsonArray channels || channels.Count is < 3 or > 4)
            throw new ArgumentException("'dipColor' must be [red, green, blue] or [red, green, blue, alpha], each channel from 0 to 1.");
        var values = new double[4] { 0, 0, 0, 1 };
        for (int index = 0; index < channels.Count; index++)
        {
            if (channels[index] is not { } channel) throw new ArgumentException("'dipColor' channels must be finite numbers from 0 to 1.");
            double read = ReadSceneTransitionValue(channel, "dipColor");
            if (read is < 0 or > 1) throw new ArgumentException("'dipColor' channels must be finite numbers from 0 to 1.");
            values[index] = read;
        }
        return new ColorRgba(values[0], values[1], values[2], values[3]);
    }
}
