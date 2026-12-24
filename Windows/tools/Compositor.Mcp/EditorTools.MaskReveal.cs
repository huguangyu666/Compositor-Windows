using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_mask_reveal</c> tool: the five AE matte reveals of <see cref="MaskRevealLibrary"/>
/// behind one MCP surface, so an agent can open a shot through an iris, a slanted slash, seven
/// blinds, two parting curtains or a four-point star without painting a single pixel itself.
/// <para>
/// Like <c>editor_audio_visualizer</c>, this runs inside this server and needs no running editor: it
/// reads the package the caller names, authors the reveal through <see cref="MaskRevealLibrary"/>
/// and saves it with the same digest guard as the other package tools, so a reveal never writes over
/// a package that moved on disk since the call began. Only the plates the call painted are encoded —
/// every asset the package already held is still on disk — and the manifest that names them is
/// written last, keeping the asset-first, atomic-manifest-last save contract intact.
/// </para>
/// <para>
/// Each call publishes exactly one undoable step and one atomic manifest write: the plates, their
/// per-frame clips and the timeline arrive together. Every plate is clipped to exactly the one frame
/// it owns with <see cref="EditorDocument.SetAnimationClip"/>, so no frame before, after or between
/// the plates can change, and the aperture reaches fully open on the window's last frame, which is
/// why the frame after the window matches it. <c>reverseClose</c> mirrors the whole animation, so a
/// closing reveal covers the frame on its last frame and is meant to be cut away there.
/// </para>
/// <para>
/// This file declares <c>partial class EditorTools</c> the way <c>EditorTools.AudioVisualizer.cs</c>
/// and <c>EditorTools.MotionShape.cs</c> do. Registering it takes two edits in <c>Program.cs</c>:
/// <c>foreach (var tool in EditorTools.MaskRevealTools()) ((JsonArray)result["tools"]!).Add(tool);</c>
/// in <c>ToolsList</c>, and <c>if (EditorTools.IsMaskRevealTool(name)) return await
/// EditorTools.CallMaskRevealAsync(arguments);</c> ahead of the <c>editor_</c> fallback in
/// <c>CallToolAsync</c> — that fallback expects a live editor pipe and would otherwise report an
/// unknown live tool.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string MaskRevealToolName = "editor_mask_reveal";

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallMaskRevealAsync"/> so a server that keeps
    /// its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> MaskRevealTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = MaskRevealToolName,
            ["description"] = "Open or close a shot through an After Effects grade matte reveal, with no running editor and "
                + "no cloud request. Five kinds: irisCircle is a round iris opening out of frame center to the farthest "
                + "corner; diagonalSlash is a straight 33 degree seam tearing outward across the frame; venetianBlinds is "
                + "seven horizontal slats opening from their own centers; splitCurtain is two curtains parting from the "
                + "middle; crossStarZoom is a four-point star zooming out of center, its arms leaving the frame while the "
                + "last four corner wedges finish the reveal. The matte is opaque in matteColor everywhere the aperture has "
                + "not reached yet, so the shot underneath shows only through the opening; matteColor defaults to opaque "
                + "black. One matte plate is rasterized per frame at canvas size and clipped to exactly that frame with "
                + "the editor's own clip operation, [frame, frame + 1), which is what keeps every frame outside the window "
                + "— before it, after it, and in between — compositing exactly as it did. The aperture advances one equal "
                + "share per frame and is fully open on the window's last frame, so forward reveals hand over to the "
                + "untouched next frame with no pop; reverseClose mirrors it, opening at the window's first frame and closing "
                + "to a full cover on its last frame, which is where the cut belongs. The whole reveal is one undoable step "
                + "and one atomic manifest write, and the timeline only grows to cover it. Refused with nothing written when "
                + "the window starts before 0, is shorter than " + MaskRevealLibrary.MinDurationFrames + " or longer than "
                + MaskRevealLibrary.MaxDurationFrames + " frames, or ends past " + ProjectTimeline.MaxFrames + "; when a "
                + "matte channel is non-finite or outside 0-1; and when the canvas, the document layer ceiling or the "
                + "document pixel budget cannot hold one plate per frame. The same arguments always rasterize the same "
                + "bytes. Call get_project_state afterwards: a matte layer per frame was added.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to read and author into."),
                    ["kind"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(Enum.GetValues<MaskRevealKind>()
                            .Select(kind => (JsonNode?)JsonValue.Create(MaskRevealLibrary.Name(kind))).ToArray()),
                        ["description"] = "irisCircle, diagonalSlash, venetianBlinds, splitCurtain or crossStarZoom. The short "
                            + "spellings iris, slash, blinds, split and star are accepted too.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "First frame the reveal owns, inclusive. Defaults to 0.",
                    },
                    ["durationFrames"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = MaskRevealLibrary.MinDurationFrames,
                        ["maximum"] = MaskRevealLibrary.MaxDurationFrames,
                        ["default"] = MaskRevealLibrary.DefaultDurationFrames,
                        ["description"] = "Frames the reveal spans, so the window is [startFrame, startFrame + durationFrames). "
                            + "Latency and the document pixel budget both scale with it, because every frame costs one "
                            + "canvas-sized matte plate.",
                    },
                    ["reverseClose"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = false,
                        ["description"] = "False opens the shot (aperture grows from nothing); true closes it (aperture starts "
                            + "fully open and the matte covers the frame by the window's last frame).",
                    },
                    ["matteColor"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["red"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                            ["green"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                            ["blue"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                            ["alpha"] = new JsonObject
                            {
                                ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["default"] = 1,
                                ["description"] = "Matte opacity; 1 is a solid matte, below 1 lets the shot show through it.",
                            },
                        },
                        ["required"] = new JsonArray("red", "green", "blue"),
                        ["additionalProperties"] = false,
                        ["description"] = "Optional straight sRGB matte color, each channel 0-1. Omit for opaque black; a "
                            + "non-finite or out-of-range channel refuses the call.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False authors and validates the reveal but writes nothing, so a client can inspect "
                            + "the reply before committing.",
                    },
                },
                ["required"] = new JsonArray("projectPath", "kind"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsMaskRevealTool(string name) => name == MaskRevealToolName;

    /// <summary>
    /// What one reveal wrote: the reply envelope plus the asset file names the host still has to
    /// write, so a save can encode exactly the plates this call painted and nothing else.
    /// </summary>
    /// <param name="Reply">The MCP result envelope.</param>
    /// <param name="Assets">Image file names of the plates, relative to the package's images folder.</param>
    public sealed record MaskRevealAnswer(JsonObject Reply, IReadOnlyList<string> Assets);

    /// <summary>
    /// The tool's whole body: reads the package the caller named, authors the reveal, validates the
    /// manifest it produced and saves it under the digest guard the other package tools use. It
    /// throws <see cref="ArgumentException"/> — which the server reports as <c>-32602 Invalid
    /// params</c> — for an unknown kind, a window that cannot be animated, a matte color off its
    /// range, a package that is not a project, or a reveal the library refused, so a client learns
    /// what to fix and the document is left untouched.
    /// </summary>
    /// <param name="arguments">The tool arguments.</param>
    /// <returns>The MCP result envelope.</returns>
    public static async Task<JsonObject> CallMaskRevealAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadMaskRevealString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to author the reveal into.");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
        bool save = ReadMaskRevealFlag(arguments, "save", true);

        // Capture the package before reading it: a writer racing this call makes the save refuse
        // rather than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        var document = new EditorDocument(snapshot);
        var answer = ApplyMaskReveal(document, arguments);

        var written = document.Snapshot;
        // The library already validated the draft it committed; this is the same gate the save uses,
        // kept explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(written.Manifest);

        if (save)
        {
            // Everything the package already held is still on disk, so only the new plates are
            // encoded; the manifest that names them is written last.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(written, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        answer.Reply["projectPath"] = projectPath;
        answer.Reply["saved"] = save;
        answer.Reply["layerCount"] = written.Manifest.Layers.Count;
        answer.Reply["timeline"] = new JsonObject
        {
            ["durationFrames"] = written.Manifest.Timeline?.DurationFrames ?? 0,
            ["framesPerSecond"] = written.Manifest.Timeline?.FramesPerSecond ?? 0,
        };
        answer.Reply["note"] = save
            ? "Saved atomically with the package digest guard. Each plate is an ordinary editable layer clipped on its "
                + "own frame; call get_project_state to see them."
            : "Dry run: the reveal was authored and validated, but nothing was written.";
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = answer.Reply.ToJsonString() }),
        };
    }

    /// <summary>
    /// Applies one reveal to <paramref name="document"/> and describes what was written. It edits the
    /// in-memory document only — the caller validates and saves the snapshot — which is what keeps
    /// this file's document handling free of file-system state.
    /// </summary>
    /// <param name="document">The document to edit; the reveal lands on one undo step.</param>
    /// <param name="arguments">The tool arguments.</param>
    /// <returns>The reply envelope and the asset file names the new plates still need written.</returns>
    /// <exception cref="ArgumentException">The kind is unknown or the reveal was refused.</exception>
    public static MaskRevealAnswer ApplyMaskReveal(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string kindText = ReadMaskRevealString(arguments, "kind") ?? throw new ArgumentException("Pass a kind: "
            + Kinds() + ".");
        if (!MaskRevealLibrary.TryParseName(kindText, out var kind))
            throw new ArgumentException($"'{kindText}' is not a reveal kind; use " + Kinds() + ".");

        int startFrame = ReadMaskRevealInteger(arguments, "startFrame", 0);
        int durationFrames = ReadMaskRevealInteger(arguments, "durationFrames", MaskRevealLibrary.DefaultDurationFrames);
        bool reverseClose = ReadMaskRevealFlag(arguments, "reverseClose", false);
        var matte = ReadMaskRevealColor(arguments) ?? MaskRevealLibrary.DefaultMatteColor;

        long endFrame = (long)startFrame + durationFrames;
        if (startFrame < 0 || durationFrames is < MaskRevealLibrary.MinDurationFrames or > MaskRevealLibrary.MaxDurationFrames
            || endFrame > ProjectTimeline.MaxFrames)
        {
            throw new ArgumentException($"The window [{startFrame}, {endFrame}) cannot be revealed: it must start at 0 or "
                + $"later, run {MaskRevealLibrary.MinDurationFrames}-{MaskRevealLibrary.MaxDurationFrames} frames, and end "
                + $"inside {ProjectTimeline.MaxFrames} frames.");
        }

        var previous = document.Snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
        if (!MaskRevealLibrary.ApplyReveal(document, kind, startFrame, durationFrames, reverseClose, matte))
        {
            throw new ArgumentException($"The {MaskRevealLibrary.Name(kind)} reveal was refused and nothing was written: "
                + "the matte channels must be finite 0-1 values, and the canvas, the document layer ceiling and the "
                + "document pixel budget must be able to hold one canvas-sized plate per frame of the window.");
        }

        var snapshot = document.Snapshot;
        var created = snapshot.Manifest.Layers.Where(layer => !previous.Contains(layer.Id)).ToArray();
        var assets = new List<string>(created.Length);
        foreach (var layer in created)
            if (layer.ImageFile is { } imageFile) assets.Add(imageFile);

        var tracks = (snapshot.Manifest.Timeline?.Tracks ?? [])
            .Where(track => !previous.Contains(track.LayerId))
            .ToArray();
        var reply = new JsonObject
        {
            ["tool"] = MaskRevealToolName,
            ["kind"] = MaskRevealLibrary.Name(kind),
            ["reverseClose"] = reverseClose,
            ["window"] = new JsonObject
            {
                ["startFrame"] = startFrame,
                ["endFrame"] = (int)endFrame,
                ["frames"] = durationFrames,
            },
            ["matteColor"] = new JsonObject
            {
                ["red"] = matte.Red, ["green"] = matte.Green, ["blue"] = matte.Blue, ["alpha"] = matte.Alpha,
            },
            ["plates"] = created.Length,
            ["firstPlateFrame"] = tracks.Length == 0 ? startFrame : tracks.Min(track => track.InFrame),
            ["lastPlateFrame"] = tracks.Length == 0 ? startFrame : tracks.Max(track => track.InFrame),
            ["layerIds"] = new JsonArray(created
                .Select(layer => (JsonNode?)JsonValue.Create(ProjectValidator.Uuid(layer.Id))).ToArray()),
        };
        return new MaskRevealAnswer(reply, assets);
    }

    /// <summary>The advertised kind names, in the order a reply and an error list them.</summary>
    private static string Kinds() => string.Join(", ", Enum.GetValues<MaskRevealKind>().Select(MaskRevealLibrary.Name));

    private static string? ReadMaskRevealString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadMaskRevealInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide))
            {
                if (wide is >= int.MinValue and <= int.MaxValue) return (int)wide;
                throw new ArgumentException($"'{name}' must be a 32-bit integer.");
            }
            // Clients sometimes serialize a whole number as 3.0; accept it when it is integral and
            // still representable, rather than wrapping it into a negative frame.
            if (value.TryGetValue(out double number) && double.IsFinite(number)
                && Math.Abs(number - Math.Round(number)) < 1e-9
                && number is >= int.MinValue and <= int.MaxValue) return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static bool ReadMaskRevealFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    /// <summary>Reads the optional matte color; a missing object leaves the library's default in place.</summary>
    private static ColorRgba? ReadMaskRevealColor(JsonObject arguments)
    {
        if (arguments["matteColor"] is not { } node) return null;
        if (node is not JsonObject color)
            throw new ArgumentException("matteColor must be an object with red, green, blue and optional alpha, each 0-1.");
        var value = new ColorRgba(
            ReadMaskRevealChannel(color, "red"),
            ReadMaskRevealChannel(color, "green"),
            ReadMaskRevealChannel(color, "blue"),
            color["alpha"] is null ? 1 : ReadMaskRevealChannel(color, "alpha"));
        if (!value.IsValid) throw new ArgumentException("matteColor channels must be finite numbers from 0 to 1.");
        return value;
    }

    private static double ReadMaskRevealChannel(JsonObject color, string name)
    {
        if (color[name] is not { } node) throw new ArgumentException($"matteColor.{name} is required.");
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number) && double.IsFinite(number)) return number;
            // A client that serializes 0 rather than 0.0 still named a finite channel; 0 is the
            // commonest matte channel of all, so it must not be refused for its JSON token.
            if (value.TryGetValue(out int integer)) return integer;
        }
        throw new ArgumentException($"matteColor.{name} must be a finite number from 0 to 1.");
    }
}
