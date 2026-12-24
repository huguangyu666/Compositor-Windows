using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_apply_expression</c> tool: bakes one After Effects classic expression — wiggle,
/// loopOut, a bounce drop, a damped pendulum swing or a BPM pulse — into native <c>.comp</c>
/// keyframes on a saved project, through <see cref="AnimationExpressionLibrary"/>.
/// <para>
/// Like <c>editor_time_remap</c> and <c>editor_apply_film_lut</c> this runs inside the MCP server and
/// needs no running editor: it reads the package from disk through <see cref="ProjectStore"/>, opens
/// it as an <see cref="EditorDocument"/>, validates the baked manifest with
/// <see cref="ProjectValidator.Validate"/> and saves it with the digest it captured before reading,
/// so a package another writer moved on disk is refused instead of overwritten. Unlike the live
/// <c>editor_</c> tools, the result is a saved edit rather than an in-memory Undo step: reopening the
/// document in the editor shows the baked keys.
/// </para>
/// <para>
/// One expression per call, on one layer. <c>wiggle</c> and <c>loopOut</c> need
/// <c>property</c>; the bounce bakes <c>positionY</c>, the pendulum bakes <c>rotation</c> and the
/// pulse bakes both <c>scaleX</c> and <c>scaleY</c>. Windows are inclusive and clamped to the
/// library's ceilings; a refused request writes nothing. <c>save=false</c> computes and validates the
/// bake without touching the package.
/// </para>
/// <para>
/// Register it in <c>Program.cs</c> the way that file registers its siblings:
/// <code>
/// // in ToolsList, next to the other package tools:
/// foreach (var tool in ExpressionTools()) ((JsonArray)result["tools"]!).Add(tool);
/// // in CallToolAsync, before the editor_ fallback:
/// if (name == ExpressionToolName) return await CallApplyExpressionAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string ExpressionToolName = "editor_apply_expression";

    /// <summary>Frames a bake spanning expression covers when <c>endFrame</c> is omitted: two seconds at 24 fps.</summary>
    private const int DefaultExpressionSpanFrames = 48;

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallApplyExpressionAsync"/> so a server that
    /// keeps its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> ExpressionTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        static JsonObject Number(string description, double minimum, double? maximum = null, double? fallback = null)
        {
            var field = new JsonObject { ["type"] = "number", ["minimum"] = minimum, ["description"] = description };
            if (maximum is { } top) field["maximum"] = top;
            if (fallback is { } value) field["default"] = value;
            return field;
        }

        var expressions = new JsonArray("wiggle", "loopOut", "bounce", "pendulum", "pulseToBpm");
        var properties = new JsonArray(Enum.GetValues<AnimationProperty>()
            .Select(property => (JsonNode?)JsonValue.Create(AnimationExpressionLibrary.Name(property))).ToArray());

        yield return new JsonObject
        {
            ["name"] = ExpressionToolName,
            ["description"] = "Bake one After Effects classic expression into native .comp keyframes on a saved project, "
                + "with no running editor. Five expressions, one layer per call:\n"
                + "• wiggle — seeded smooth wobble around the authored pose, one key per frame; amplitude is in the "
                + "property's own unit (pixels for position/perspective, degrees for rotation, a fraction of 100% for "
                + "scale, 0–1 for opacity, effect strength for effectAmount). Same seed, same wobble.\n"
                + "• loopOut — repeats the keys the property already has after its last key, to endFrame; pingPong=true "
                + "mirrors each pass instead of restarting it, so the loop never jumps.\n"
                + "• bounce — a gravity drop on positionY with damped rebounds; the window ends exactly dropHeightPx "
                + "below the starting pose, on its last frame.\n"
                + "• pendulum — a damped trigonometric swing on rotation that starts at initialAngleDeg and comes to rest "
                + "on the authored rotation on the last frame.\n"
                + "• pulseToBpm — a scale punch on scaleX and scaleY on every beat of bpm, decaying until the next beat.\n"
                + "Every bake composes with motion the layer already has, writes ordinary linear keys that need no "
                + "expression engine, grows the timeline when the window reaches past it and keeps clip points, masks, "
                + "pixels and every other property untouched. A locked layer, a property the layer cannot animate, a "
                + "window that does not fit " + AnimationExpressionLibrary.MaxExpressionFrames + " frames or the timeline "
                + "and keyframe ceilings, and any non-finite or out-of-range parameter are refused with nothing written. "
                + "save=false validates the bake without writing it. No upload and no network.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to read and bake into."),
                    ["layerId"] = Field("string", "Layer UUID from get_project_state whose expression is baked."),
                    ["expression"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = expressions,
                        ["description"] = "wiggle, loopOut, bounce, pendulum or pulseToBpm.",
                    },
                    ["property"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = properties,
                        ["description"] = "wiggle and loopOut only: the animated property to bake. Animatable per layer: "
                            + "positionX/positionY/scaleX/scaleY/rotation/rotateX/rotateY/perspective on a drawable or text layer, "
                            + "opacity on any layer, effectAmount on a creative adjustment layer.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "First baked frame, inclusive. bounce releases the drop here; pendulum and pulse "
                            + "count their first beat here. loopOut ignores it: a loop always extends from the property's last key.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1,
                        ["description"] = "Last baked frame, inclusive. Required for wiggle. loopOut defaults to the last "
                            + "frame of the existing timeline. pendulum and pulseToBpm default to 48 frames from startFrame. "
                            + "bounce reads it as the drop's end when durationFrames is omitted. At most "
                            + AnimationExpressionLibrary.MaxExpressionFrames + " frames per bake.",
                    },
                    ["durationFrames"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 2, ["maximum"] = AnimationExpressionLibrary.MaxBounceDurationFrames,
                        ["default"] = AnimationExpressionLibrary.DefaultBounceDurationFrames,
                        ["description"] = "bounce only: frames of fall and rebounds after startFrame; the drop ends on "
                            + "startFrame + durationFrames. An explicit endFrame overrides it.",
                    },
                    ["frequencyHz"] = Number("wiggle and pendulum: cycles per second, " + AnimationExpressionLibrary.MinFrequencyHz
                        + "–" + AnimationExpressionLibrary.MaxFrequencyHz + ". Defaults to "
                        + AnimationExpressionLibrary.DefaultWiggleFrequencyHz + " Hz for wiggle and "
                        + AnimationExpressionLibrary.DefaultPendulumFrequencyHz + " Hz for pendulum.",
                        AnimationExpressionLibrary.MinFrequencyHz, AnimationExpressionLibrary.MaxFrequencyHz),
                    ["amplitude"] = Number("wiggle only: peak wobble in the property's own unit, as described for the "
                        + "property field; greater than 0.", 0),
                    ["seed"] = new JsonObject
                    {
                        ["type"] = "integer", ["default"] = AnimationExpressionLibrary.DefaultSeed,
                        ["description"] = "wiggle only: deterministic seed. The same seed reproduces the same wobble.",
                    },
                    ["pingPong"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = false,
                        ["description"] = "loopOut only: true mirrors each pass (pingpong), false restarts it (cycle).",
                    },
                    ["dropHeightPx"] = Number("bounce only: distance to the final resting pose, in document pixels.",
                        0, AnimationExpressionLibrary.MaxDropHeightPx, AnimationExpressionLibrary.DefaultDropHeightPx),
                    ["elasticity"] = Number("bounce only: share of the impact speed each rebound returns; 0 is a straight drop.",
                        0, AnimationExpressionLibrary.MaxElasticity, AnimationExpressionLibrary.DefaultElasticity),
                    ["initialAngleDeg"] = Number("pendulum only: rotation on the first frame, in clockwise degrees; non-zero, "
                        + "at most " + AnimationExpressionLibrary.MaxInitialAngleDeg + " either way.",
                        -AnimationExpressionLibrary.MaxInitialAngleDeg, AnimationExpressionLibrary.MaxInitialAngleDeg,
                        AnimationExpressionLibrary.DefaultInitialAngleDeg),
                    ["damping"] = Number("pendulum only: exponential damping per second; 0 is an undamped swing.",
                        0, AnimationExpressionLibrary.MaxDamping, AnimationExpressionLibrary.DefaultDamping),
                    ["bpm"] = Number("pulseToBpm only: tempo in beats per minute, " + AnimationExpressionLibrary.MinBpm
                        + "–" + AnimationExpressionLibrary.MaxBpm + ".", AnimationExpressionLibrary.MinBpm,
                        AnimationExpressionLibrary.MaxBpm, AnimationExpressionLibrary.DefaultBpm),
                    ["pulseScale"] = Number("pulseToBpm only: peak punch as a fraction of the authored scale; greater than 0.",
                        0, AnimationExpressionLibrary.MaxPulseScale, AnimationExpressionLibrary.DefaultPulseScale),
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False bakes and validates the keys but writes nothing, so a client can inspect "
                            + "the reply before committing.",
                    },
                },
                ["required"] = new JsonArray("projectPath", "layerId", "expression"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Runs the tool. The package is read, the requested expression is baked through
    /// <see cref="AnimationExpressionLibrary"/>, the resulting manifest is validated and (unless
    /// <c>save</c> is false) written through the same digest-guarded atomic save every package tool
    /// uses. Every refusal happens before the document is touched.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing or malformed, or the bake was
    /// refused; nothing is written.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the resulting manifest
    /// is invalid.</exception>
    /// <exception cref="ProjectConflictException">The package changed on disk since it was read.</exception>
    /// <exception cref="IOException">The package cannot be written.</exception>
    public static async Task<JsonObject> CallApplyExpressionAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string project = Path.GetFullPath(ReadExpressionString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to bake into."));
        if (!ProjectStore.IsProjectDirectory(project))
            throw new ArgumentException($"{project} is not a Compositor project folder (no manifest.json).");
        string layerText = ReadExpressionString(arguments, "layerId")
            ?? throw new ArgumentException("Pass layerId: the layer whose expression is baked.");
        if (!Guid.TryParse(layerText, out var layerId))
            throw new ArgumentException($"'{layerText}' is not a layer id.");
        string expressionText = ReadExpressionString(arguments, "expression")
            ?? throw new ArgumentException("Pass expression: wiggle, loopOut, bounce, pendulum or pulseToBpm.");
        if (!TryParseExpression(expressionText, out string expression, out bool loopPingPong))
            throw new ArgumentException($"'{expressionText}' is not an expression; use wiggle, loopOut, bounce, pendulum or pulseToBpm.");

        // Capture the package before reading it: a writer racing this call makes the save refuse
        // rather than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(project);
        var snapshot = await ProjectStore.LoadAsync(project).ConfigureAwait(false);
        var layer = snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId)
            ?? throw new ArgumentException($"No layer has id {layerText}; call get_project_state.");
        var timeline = snapshot.Manifest.Timeline;
        int startFrame = ReadExpressionInteger(arguments, "startFrame", 0);
        int? requestedEnd = ReadExpressionOptionalInteger(arguments, "endFrame");
        bool save = ReadExpressionFlag(arguments, "save", true);
        var document = new EditorDocument(snapshot);

        var properties = new List<AnimationProperty>();
        int firstFrame = startFrame, lastFrame;
        bool applied;
        string refusal;
        switch (expression)
        {
            case "wiggle":
            {
                var property = RequiredProperty(arguments, expression);
                lastFrame = requestedEnd ?? throw new ArgumentException("wiggle needs endFrame: the last baked frame.");
                double frequency = ReadExpressionNumber(arguments, "frequencyHz", AnimationExpressionLibrary.DefaultWiggleFrequencyHz);
                double amplitude = ReadExpressionNumber(arguments, "amplitude", 0);
                if (amplitude <= 0) throw new ArgumentException("wiggle needs amplitude: the peak wobble in the property's own unit.");
                int seed = ReadExpressionInteger(arguments, "seed", AnimationExpressionLibrary.DefaultSeed);
                applied = AnimationExpressionLibrary.ApplyWiggle(document, layerId, property, startFrame, lastFrame,
                    frequency, amplitude, seed);
                properties.Add(property);
                refusal = $"the window must be 1–{AnimationExpressionLibrary.MaxExpressionFrames} frames of the timeline, "
                    + $"frequencyHz {AnimationExpressionLibrary.MinFrequencyHz}–{AnimationExpressionLibrary.MaxFrequencyHz}, "
                    + "amplitude must be positive and within the property's range, and the property must be one this layer "
                    + "can animate";
                break;
            }
            case "loopOut":
            {
                var property = RequiredProperty(arguments, expression);
                // The loop starts after the property's last authored key, not at startFrame, so the
                // reply's window names the frames this call actually authored.
                if (timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId) is { } authoredTrack
                    && authoredTrack.Keys(property) is { Count: > 0 } authoredKeys)
                    firstFrame = authoredKeys[^1].Frame - ExpressionKeyOffset(authoredTrack) + 1;
                lastFrame = requestedEnd ?? ((timeline?.DurationFrames ?? 0) - 1);
                if (requestedEnd is null && lastFrame < 1)
                    throw new ArgumentException("This project has no timeline to loop to yet; pass endFrame.");
                bool pingPong = loopPingPong || ReadExpressionFlag(arguments, "pingPong", false);
                applied = AnimationExpressionLibrary.ApplyLoopOut(document, layerId, property, lastFrame, pingPong);
                properties.Add(property);
                refusal = "the property needs at least two keys on this layer's track, endFrame must be after its last key, "
                    + $"and the extension may be at most {AnimationExpressionLibrary.MaxExpressionFrames} frames";
                break;
            }
            case "bounce":
            {
                int durationFrames = requestedEnd is { } requested
                    ? requested - startFrame
                    : ReadExpressionInteger(arguments, "durationFrames", AnimationExpressionLibrary.DefaultBounceDurationFrames);
                lastFrame = startFrame + durationFrames;
                double dropHeight = ReadExpressionNumber(arguments, "dropHeightPx", AnimationExpressionLibrary.DefaultDropHeightPx);
                double elasticity = ReadExpressionNumber(arguments, "elasticity", AnimationExpressionLibrary.DefaultElasticity);
                applied = AnimationExpressionLibrary.ApplyBounceDrop(document, layerId, startFrame, durationFrames, dropHeight, elasticity);
                properties.Add(AnimationProperty.PositionY);
                refusal = $"durationFrames must be 2–{AnimationExpressionLibrary.MaxBounceDurationFrames}, dropHeightPx positive "
                    + $"and at most {AnimationExpressionLibrary.MaxDropHeightPx}, elasticity 0–{AnimationExpressionLibrary.MaxElasticity}, "
                    + "and the landing pose must stay inside the document's position range";
                break;
            }
            case "pendulum":
            {
                lastFrame = requestedEnd ?? startFrame + DefaultExpressionSpanFrames - 1;
                double angle = ReadExpressionNumber(arguments, "initialAngleDeg", AnimationExpressionLibrary.DefaultInitialAngleDeg);
                double frequency = ReadExpressionNumber(arguments, "frequencyHz", AnimationExpressionLibrary.DefaultPendulumFrequencyHz);
                double damping = ReadExpressionNumber(arguments, "damping", AnimationExpressionLibrary.DefaultDamping);
                applied = AnimationExpressionLibrary.ApplyPendulumSwing(document, layerId, startFrame, lastFrame, angle, frequency, damping);
                properties.Add(AnimationProperty.Rotation);
                refusal = $"the window must be 1–{AnimationExpressionLibrary.MaxExpressionFrames} frames of the timeline, "
                    + $"initialAngleDeg non-zero and at most {AnimationExpressionLibrary.MaxInitialAngleDeg}, frequencyHz "
                    + $"{AnimationExpressionLibrary.MinFrequencyHz}–{AnimationExpressionLibrary.MaxFrequencyHz}, and damping "
                    + $"0–{AnimationExpressionLibrary.MaxDamping}";
                break;
            }
            default:
            {
                lastFrame = requestedEnd ?? startFrame + DefaultExpressionSpanFrames - 1;
                double bpm = ReadExpressionNumber(arguments, "bpm", AnimationExpressionLibrary.DefaultBpm);
                double pulseScale = ReadExpressionNumber(arguments, "pulseScale", AnimationExpressionLibrary.DefaultPulseScale);
                applied = AnimationExpressionLibrary.ApplyBpmPulse(document, layerId, startFrame, lastFrame, bpm, pulseScale);
                properties.Add(AnimationProperty.ScaleX);
                properties.Add(AnimationProperty.ScaleY);
                refusal = $"the window must be 1–{AnimationExpressionLibrary.MaxExpressionFrames} frames of the timeline, bpm "
                    + $"{AnimationExpressionLibrary.MinBpm}–{AnimationExpressionLibrary.MaxBpm}, pulseScale positive and at most "
                    + $"{AnimationExpressionLibrary.MaxPulseScale}, and the authored scale must leave room for the punch";
                break;
            }
        }

        if (!applied)
            throw new ArgumentException($"The {expression} bake of \"{layer.Name}\" was refused and nothing was written: {refusal}.");

        var written = document.Snapshot;
        ProjectValidator.Validate(written.Manifest);

        if (save)
        {
            // Only the manifest changed; every asset already on disk is byte-identical, so reuse it
            // instead of re-encoding the package.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var existing in snapshot.Manifest.Layers)
            {
                if (existing.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (existing.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(written, project, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        var writtenTrack = written.Manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        var reply = new JsonObject
        {
            ["tool"] = ExpressionToolName,
            ["projectPath"] = project,
            ["layerId"] = ProjectValidator.Uuid(layerId),
            ["layerName"] = layer.Name,
            ["expression"] = expression,
            ["properties"] = new JsonArray(properties
                .Select(property => (JsonNode?)JsonValue.Create(AnimationExpressionLibrary.Name(property))).ToArray()),
            ["window"] = new JsonObject
            {
                ["firstFrame"] = firstFrame,
                ["lastFrame"] = lastFrame,
                ["frames"] = lastFrame - firstFrame + 1,
            },
            ["keyframeCount"] = writtenTrack is null ? 0 : properties.Sum(property => writtenTrack.Keys(property).Count),
            ["timeline"] = new JsonObject
            {
                ["durationFrames"] = written.Manifest.Timeline?.DurationFrames ?? 0,
                ["framesPerSecond"] = written.Manifest.Timeline?.FramesPerSecond ?? 0,
            },
            ["saved"] = save,
            ["note"] = save
                ? "Baked as ordinary linear keys and saved with the package tools' digest guard. Reopen the project in the "
                    + "editor if it is open with unsaved changes."
                : "Dry run: the keys were baked and validated but nothing was written.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply.ToJsonString() }),
        };
    }

    /// <summary>Reads the property <c>wiggle</c> and <c>loopOut</c> need, or explains how to pass it.</summary>
    private static AnimationProperty RequiredProperty(JsonObject arguments, string expression)
    {
        string text = ReadExpressionString(arguments, "property")
            ?? throw new ArgumentException($"{expression} needs property: " + string.Join(", ",
                Enum.GetValues<AnimationProperty>().Select(AnimationExpressionLibrary.Name)) + ".");
        if (AnimationExpressionLibrary.TryParseProperty(text, out var property)) return property;
        throw new ArgumentException($"'{text}' is not an animated property; use " + string.Join(", ",
            Enum.GetValues<AnimationProperty>().Select(AnimationExpressionLibrary.Name)) + ".");
    }

    /// <summary>Reads an expression name, accepting the display spellings a client is likely to type.</summary>
    private static bool TryParseExpression(string text, out string expression, out bool pingPong)
    {
        pingPong = false;
        expression = "";
        string normalized = text.Replace("_", "", StringComparison.Ordinal)
            .Replace("-", "", StringComparison.Ordinal)
            .Replace(" ", "", StringComparison.Ordinal)
            .Trim()
            .ToLowerInvariant();
        switch (normalized)
        {
            case "wiggle" or "wigglerandom": expression = "wiggle"; return true;
            case "loopout" or "loop" or "cycle": expression = "loopOut"; return true;
            case "loopoutpingpong" or "pingpong":
                expression = "loopOut"; pingPong = true; return true;
            case "bounce" or "bouncedrop" or "drop" or "gravitydrop": expression = "bounce"; return true;
            case "pendulum" or "pendulumswing" or "swing" or "dampedswing": expression = "pendulum"; return true;
            case "pulsetobpm" or "pulse" or "bpmpulse" or "beatpulse" or "beatsync": expression = "pulseToBpm"; return true;
            default: return false;
        }
    }

    /// <summary>Where a media clip keeps its keys: the source frame behind the clip's in point.</summary>
    private static int ExpressionKeyOffset(LayerAnimationTrack track) =>
        track.ContentOffsetFrames is { } contentOffset ? contentOffset - track.InFrame : 0;

    private static string? ReadExpressionString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static double ReadExpressionNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (TryReadExpressionNumber(node, out double number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    /// <summary>
    /// Reads a JSON number whether it arrived as parsed JSON (a <see cref="JsonElement"/>) or was
    /// built in memory with an integer CLR type, which <see cref="JsonValue.TryGetValue{T}"/> cannot
    /// widen on its own.
    /// </summary>
    private static bool TryReadExpressionNumber(JsonNode node, out double number)
    {
        number = 0;
        if (node is not JsonValue value || node.GetValueKind() != System.Text.Json.JsonValueKind.Number) return false;
        if (value.TryGetValue(out double real)) { number = real; return double.IsFinite(real); }
        if (value.TryGetValue(out int integer)) { number = integer; return true; }
        if (value.TryGetValue(out long wide)) { number = wide; return true; }
        if (value.TryGetValue(out float single)) { number = single; return double.IsFinite(single); }
        if (value.TryGetValue(out decimal exact)) { number = (double)exact; return double.IsFinite(number); }
        return false;
    }

    private static int ReadExpressionInteger(JsonObject arguments, string name, int fallback) =>
        ReadExpressionOptionalInteger(arguments, name) ?? fallback;

    private static int? ReadExpressionOptionalInteger(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 3.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && double.IsFinite(number) && Math.Abs(number - Math.Round(number)) < 1e-9)
                return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static bool ReadExpressionFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
