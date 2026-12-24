using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_audio_visualizer</c> tool: reads a local <c>.wav</c> file and authors an After
/// Effects style audio-reactive spectrum, ring or oscilloscope onto a saved project's timeline —
/// one editable image layer per frame, each clipped exactly on its own frame, finished in one undo
/// step's worth of manifest.
/// <para>
/// Like <c>editor_apply_film_lut</c>, <c>editor_import_lyrics</c> and <c>editor_time_remap</c> this
/// one runs inside the server and needs no running editor: it reads the package on disk through
/// <see cref="ProjectStore"/>, analyzes the WAV with <see cref="AudioVisualizerLibrary"/>, validates
/// the manifest with <see cref="ProjectValidator.Validate"/> and saves it with the package digest it
/// captured before reading, so a package another writer moved on disk is refused instead of
/// overwritten.
/// </para>
/// <para>
/// The three looks are <c>BottomBars</c> (mirrored spectrum columns standing on a low baseline),
/// <c>CircularRing</c> (radial spikes around a centered ring — the TrapNation style) and
/// <c>GlowWaveform</c> (a glowing oscilloscope trace through the middle). <c>bandCount</c> is
/// clamped to 16–64 and <c>color</c> tints the look. The range defaults to the first 90 frames and
/// is clamped to the existing timeline's end when one already reaches past it; the timeline only
/// grows when the range needs more frames. Audio that is silent across the whole range, a range
/// longer than <see cref="AudioVisualizerLibrary.MaxVisualizerFrames"/> frames, and a document that
/// could not hold the new layers are all refused with nothing written.
/// </para>
/// <para>
/// Register it in <c>Program.cs</c> the way that file registers its siblings:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.AudioVisualizerTools()) ((JsonArray)result["tools"]!).Add(tool);
/// // in CallToolAsync, before the editor_ fallback:
/// if (name == EditorTools.AudioVisualizerToolName) return await EditorTools.CallAudioVisualizerAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string AudioVisualizerToolName = "editor_audio_visualizer";

    /// <summary>Frames one call authors when <c>endFrame</c> is omitted: three seconds at 30 fps.</summary>
    private const int DefaultSpanFrames = 90;

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallAudioVisualizerAsync"/> so a server that
    /// keeps its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> AudioVisualizerTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        var styles = new JsonArray(Enum.GetValues<AudioVisualizerStyle>()
            .Select(style => (JsonNode?)JsonValue.Create(style.ToString())).ToArray());

        yield return new JsonObject
        {
            ["name"] = AudioVisualizerToolName,
            ["description"] = "Author an After Effects style audio visualizer on a saved .comp timeline from a local .wav "
                + "file, with no running editor. The WAV is decoded natively (8/16/24/32-bit PCM and 32-bit float, mono "
                + "or multichannel, any RIFF chunk order) and downmixed to mono; each frame is a Hann-windowed DFT split "
                + "into bandCount log-spaced bands from 40 Hz to 16 kHz, mapped from dBFS to 0-1 over a 55 dB window, and "
                + "smoothed with a frame-rate-aware peak-hold release so hits snap in and ease out. The result is authored "
                + "as one ordinary image layer per frame, each clipped exactly on [frame, frame + 1), so a frame before "
                + "startFrame or at/after endFrame composites exactly as it did before. Styles: BottomBars (mirrored "
                + "spectrum columns on a low baseline with a dimmer reflection and a hot cap), CircularRing (radial spikes "
                + "around a centered ring with a soft halo, the TrapNation look) and GlowWaveform (an anti-aliased "
                + "oscilloscope trace with additive halos under a white-hot core). The whole range is one undoable edit "
                + "inside the saved package and the timeline only grows to cover it. Silence across the whole range, a "
                + "range longer than " + AudioVisualizerLibrary.MaxVisualizerFrames + " frames, an unknown style, an "
                + "out-of-range color, a missing WAV, audio with nothing to paint for the chosen look, or a document that "
                + "cannot hold the layers is refused with nothing written; save=false analyzes and validates without "
                + "writing. No upload and no network.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string", "Absolute .comp project folder (the folder holding manifest.json) to read and author into."),
                    ["wavPath"] = Field("string", "Absolute path to a local .wav file, at most 512 MiB; 8/16/24/32-bit PCM and 32-bit float are read."),
                    ["style"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = styles,
                        ["default"] = nameof(AudioVisualizerStyle.BottomBars),
                        ["description"] = "BottomBars: mirrored spectrum columns on a low baseline. CircularRing: radial "
                            + "spikes around a centered ring. GlowWaveform: a glowing oscilloscope trace through the middle. "
                            + "Snake case and display spacing are also accepted.",
                    },
                    ["startFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "First authored timeline frame, inclusive. Audio time for a frame is frame / fps.",
                    },
                    ["endFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1,
                        ["description"] = "Exclusive last authored frame. Omit for 90 frames from startFrame, clamped to an "
                            + "existing timeline's end when one reaches past it. At most "
                            + AudioVisualizerLibrary.MaxVisualizerFrames + " frames per call.",
                    },
                    ["bandCount"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = AudioVisualizerLibrary.MinBandCount,
                        ["maximum"] = AudioVisualizerLibrary.MaxBandCount,
                        ["default"] = AudioVisualizerLibrary.DefaultBandCount,
                        ["description"] = "Log-spaced spectrum bands per frame, 16-64; 32 fills a frame without crowding the "
                            + "bottom of a 16:9 canvas. Clamped rather than refused.",
                    },
                    ["color"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["description"] = "Tint of the look. Omit for the default bright cyan. Channels are straight sRGB, 0-1.",
                        ["properties"] = new JsonObject
                        {
                            ["red"] = Field("number", "Red channel, 0-1."),
                            ["green"] = Field("number", "Green channel, 0-1."),
                            ["blue"] = Field("number", "Blue channel, 0-1."),
                            ["alpha"] = Field("number", "Optional alpha, defaults to 1."),
                        },
                        ["required"] = new JsonArray("red", "green", "blue"),
                        ["additionalProperties"] = false,
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False analyzes, authors and validates the layers but writes nothing, so a client "
                            + "can inspect the reply before committing.",
                    },
                },
                ["required"] = new JsonArray("projectPath", "wavPath"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Runs the tool. The WAV is decoded, the package is read, the range is authored through
    /// <see cref="AudioVisualizerLibrary.ApplyVisualizer"/>, the resulting manifest is validated and
    /// (unless <c>save</c> is false) written through the same atomic manifest-last save every package
    /// tool uses. Every refusal happens before the document is touched.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing or malformed, the WAV is missing,
    /// the range or color cannot be used, or the visualizer was refused.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the resulting manifest is invalid.</exception>
    /// <exception cref="ProjectConflictException">The package changed on disk since it was read.</exception>
    /// <exception cref="IOException">The package cannot be written.</exception>
    public static async Task<JsonObject> CallAudioVisualizerAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadAudioVisualizerString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to author into.");
        string wavPath = ReadAudioVisualizerString(arguments, "wavPath")
            ?? throw new ArgumentException("Pass wavPath: the absolute .wav file to visualize.");

        string styleText = ReadAudioVisualizerString(arguments, "style") ?? nameof(AudioVisualizerStyle.BottomBars);
        if (!TryParseAudioVisualizerStyle(styleText, out var style))
            throw new ArgumentException($"'{styleText}' is not an audio visualizer style; use BottomBars, CircularRing or GlowWaveform.");

        int startFrame = ReadAudioVisualizerInteger(arguments, "startFrame", 0);
        if (startFrame < 0) throw new ArgumentException("startFrame must be zero or later.");
        int bandCount = ReadAudioVisualizerInteger(arguments, "bandCount", AudioVisualizerLibrary.DefaultBandCount);
        var color = ReadAudioVisualizerColor(arguments);
        bool save = ReadAudioVisualizerFlag(arguments, "save", true);

        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
        string wavFullPath = ResolveAudioVisualizerWav(wavPath);

        // Capture the package before reading it: a writer racing this call makes the save refuse
        // rather than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        int endFrame = ResolveAudioVisualizerEndFrame(arguments, snapshot.Manifest.Timeline, startFrame);
        var document = new EditorDocument(snapshot);

        var result = AudioVisualizerLibrary.ApplyVisualizer(document, wavFullPath, style, startFrame, endFrame, bandCount, color)
            ?? throw new ArgumentException($"The visualizer was refused and nothing was written. The range must be 1-"
                + $"{AudioVisualizerLibrary.MaxVisualizerFrames} frames, the color channels must be 0-1, the range must carry "
                + "signal for the chosen look, and the new layers must fit the document layer and pixel budget.");

        var written = document.Snapshot;
        ProjectValidator.Validate(written.Manifest);

        if (save)
        {
            // Everything the package already held is still on disk; only the new frames' PNGs are encoded.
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
            ["tool"] = AudioVisualizerToolName,
            ["projectPath"] = projectPath,
            ["wavPath"] = wavFullPath,
            ["style"] = result.Style.ToString(),
            ["bandCount"] = result.BandCount,
            ["startFrame"] = result.StartFrame,
            ["endFrame"] = result.EndFrame,
            ["frameCount"] = result.LayerCount,
            ["peakLevel"] = Math.Round(result.PeakLevel, 4),
            ["layerCount"] = written.Manifest.Layers.Count,
            ["layerIds"] = new JsonArray(result.LayerIds
                .Select(id => (JsonNode?)JsonValue.Create(ProjectValidator.Uuid(id))).ToArray()),
            ["timeline"] = new JsonObject
            {
                ["durationFrames"] = written.Manifest.Timeline?.DurationFrames ?? 0,
                ["framesPerSecond"] = written.Manifest.Timeline?.FramesPerSecond ?? 0,
            },
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. Each authored frame is an ordinary editable layer clipped on its own frame; call get_project_state to see them."
                : "Dry run: the frames were analyzed, authored and validated, but nothing was written.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply.ToJsonString() }),
        };
    }

    /// <summary>Refuses a folder, a missing file and an oversized file by name before decoding anything.</summary>
    private static string ResolveAudioVisualizerWav(string wavPath)
    {
        string full = Path.GetFullPath(wavPath);
        if (Directory.Exists(full)) throw new ArgumentException($"'{wavPath}' is a folder, not a .wav file.");
        if (!File.Exists(full)) throw new ArgumentException($"No WAV file at {wavPath}.");
        var info = new FileInfo(full);
        if (info.Length is <= 0 or > 512L * 1024 * 1024)
            throw new ArgumentException($"'{wavPath}' must be a non-empty WAV file of at most 512 MiB.");
        return full;
    }

    /// <summary>
    /// The exclusive end of the range: the caller's value, or 90 frames from the start clamped to an
    /// existing timeline's end when that end is ahead of the start.
    /// </summary>
    private static int ResolveAudioVisualizerEndFrame(JsonObject arguments, ProjectTimeline? timeline, int startFrame)
    {
        if (arguments["endFrame"] is not null) return ReadAudioVisualizerInteger(arguments, "endFrame", 0);
        int span = startFrame + DefaultSpanFrames;
        return timeline is { DurationFrames: > 0 } && startFrame < timeline.DurationFrames
            ? Math.Min(span, timeline.DurationFrames)
            : span;
    }

    /// <summary>Reads a style from its enum spelling, accepting snake case and display spacing too.</summary>
    private static bool TryParseAudioVisualizerStyle(string text, out AudioVisualizerStyle style)
    {
        string normalized = NormalizeAudioVisualizerWords(text);
        foreach (var candidate in Enum.GetValues<AudioVisualizerStyle>())
        {
            if (!string.Equals(NormalizeAudioVisualizerWords(candidate.ToString()), normalized, StringComparison.OrdinalIgnoreCase))
                continue;
            style = candidate;
            return true;
        }
        style = AudioVisualizerStyle.BottomBars;
        return false;
    }

    private static string NormalizeAudioVisualizerWords(string text) =>
        text.Replace("_", "", StringComparison.Ordinal)
            .Replace("-", "", StringComparison.Ordinal)
            .Replace(" ", "", StringComparison.Ordinal)
            .Trim();

    /// <summary>Reads the optional tint; a missing object leaves the library's default color in place.</summary>
    private static ColorRgba? ReadAudioVisualizerColor(JsonObject arguments)
    {
        if (arguments["color"] is not { } node) return null;
        if (node is not JsonObject color)
            throw new ArgumentException("color must be an object with red, green, blue and optional alpha, each 0-1.");
        var value = new ColorRgba(
            ReadAudioVisualizerChannel(color, "red"),
            ReadAudioVisualizerChannel(color, "green"),
            ReadAudioVisualizerChannel(color, "blue"),
            color["alpha"] is null ? 1 : ReadAudioVisualizerChannel(color, "alpha"));
        if (!value.IsValid)
            throw new ArgumentException("color channels must be finite numbers from 0 to 1.");
        return value;
    }

    private static double ReadAudioVisualizerChannel(JsonObject color, string name)
    {
        if (color[name] is not { } node) throw new ArgumentException($"color.{name} is required.");
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"color.{name} must be a finite number from 0 to 1.");
    }

    private static string? ReadAudioVisualizerString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadAudioVisualizerInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out int number)) return number;
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static bool ReadAudioVisualizerFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
