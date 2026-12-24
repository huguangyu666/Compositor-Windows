using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_audio_speed</c> tool: the four time moves an edit needs on a local cue — a playback
/// rate change, a frame-accurate reverse, a seamless loop and a trim of leading and trailing silence —
/// applied to local <c>.wav</c> files and reported as one processing summary.
/// <para>
/// Like <c>editor_audio_ducking</c> and <c>editor_mix_audio_tracks</c> this runs inside the server: it
/// reads local <c>.wav</c> files, needs no running editor and no opened project, and writes exactly
/// one new file at <c>outputPath</c>. The work itself is <see cref="AudioPitchAndSpeedLibrary"/>'s:
/// 16-bit PCM RIFF/WAVE out (8/16/24/32-bit PCM and 32-bit float on the way in), mono or stereo kept
/// at the width it was recorded at, and the same samples for the same inputs every time.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the audio surface is grouped under, the
/// same way <see cref="AudioDuckingTools"/> and <see cref="AudioWaveformTools"/> do. Registering it
/// takes two edits in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.AudioSpeedTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsAudioSpeedTool(name)) return await EditorTools.CallAudioSpeedAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string AudioSpeedToolName = "editor_audio_speed";

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallAudioSpeedAsync"/> so a server that keeps
    /// its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> AudioSpeedTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = AudioSpeedToolName,
            ["description"] = "Change the time shape of a local WAV with no running editor and no upload: one deterministic "
                + "pass per file. operation speed resamples the cue to speedRatio (0.25-4): above 1 plays faster and gets "
                + "shorter, below 1 plays slower and gets longer, and every channel is read at the same source position, so "
                + "stereo never drifts or swaps. interpolation cubic (the default) is smoother on a sustained tone and can "
                + "overshoot a transient; linear preserves the original shape more literally. operation reverse plays the cue "
                + "backwards frame by frame without swapping left and right, which is how a reverse cymbal, an inhale or a "
                + "sucked-in impact is built from a forward take. operation loop tiles the cue repeatCount times, crossfading "
                + "each seam over crossfadeSec with equal-gain weights so a correlated loop keeps its level instead of pumping; "
                + "the result is frames x repeatCount - seam x (repeatCount - 1) long, and a crossfade of 0 concatenates. "
                + "operation trim_silence cuts only the silent frames at the head and tail below silenceThresholdDb, keeping "
                + "interior silence and the original channel width; a cue that is silent end to end is refused rather than "
                + "written as an empty file. Every operation keeps the source's channel count and rate, writes 16-bit PCM "
                + "RIFF/WAVE in one move — a player never sees half a file — and replaces an existing file at outputPath. The "
                + "result reports what landed in the file rather than what was requested; a bad path, a compressed or "
                + "malformed WAV, or a cue with nothing left after a trim fails without writing anything.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray("speed", "reverse", "loop", "trim_silence"),
                        ["default"] = "speed",
                        ["description"] = "speed: resample to speedRatio (the default). reverse: play the cue backwards. "
                            + "loop: tile the cue with a crossfaded seam. trim_silence: cut leading and trailing silence.",
                    },
                    ["outputPath"] = Field("string", "Absolute or workspace .wav path to write. Its folder is created and an "
                        + "existing file there is replaced in one move, so a player never sees half a cue."),
                    ["inputPath"] = Field("string", "The .wav to process. Mono or stereo, 8-192 kHz; 8/16/24/32-bit PCM "
                        + "or 32-bit float."),
                    ["speedRatio"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = AudioPitchAndSpeedLibrary.MinSpeedRatio,
                        ["maximum"] = AudioPitchAndSpeedLibrary.MaxSpeedRatio,
                        ["default"] = AudioPitchAndSpeedLibrary.DefaultSpeedRatio,
                        ["description"] = "speed: playback rate. 2 halves the length, 0.5 doubles it, 1 is unchanged. "
                            + "The length is round(frames / speedRatio).",
                    },
                    ["interpolation"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = new JsonArray("cubic", "linear"), ["default"] = "cubic",
                        ["description"] = "speed: kernel that reads between frames. cubic is a Catmull-Rom curve through four "
                            + "frames; linear joins the two neighbors with a straight line.",
                    },
                    ["repeatCount"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = AudioPitchAndSpeedLibrary.MinRepeatCount,
                        ["maximum"] = AudioPitchAndSpeedLibrary.MaxRepeatCount,
                        ["default"] = AudioPitchAndSpeedLibrary.DefaultRepeatCount,
                        ["description"] = "loop: how many copies to tile. 1 writes the cue unchanged; the result is "
                            + "frames x repeatCount - seam x (repeatCount - 1) frames.",
                    },
                    ["crossfadeSec"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = AudioPitchAndSpeedLibrary.MinCrossfadeSeconds,
                        ["maximum"] = AudioPitchAndSpeedLibrary.MaxCrossfadeSeconds,
                        ["default"] = AudioPitchAndSpeedLibrary.DefaultCrossfadeSeconds,
                        ["description"] = "loop: overlap at each seam in seconds. 0.02 is a short blend that hides the join "
                            + "without smearing the beat; 0 concatenates the copies.",
                    },
                    ["silenceThresholdDb"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = -120, ["maximum"] = 0,
                        ["default"] = Math.Round(AudioDuckingAndFadeLibrary.ToDbfs(
                            AudioPitchAndSpeedLibrary.DefaultSilenceThresholdLinear), 2),
                        ["description"] = "trim_silence: how quiet a frame has to be at its loudest channel to count as "
                            + "silence, in dBFS. The default of -46.02 dBFS is a linear 0.005, which ignores room tone "
                            + "without eating a quiet tail.",
                    },
                },
                ["required"] = new JsonArray("outputPath", "inputPath"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = true, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>Whether a tool name belongs to this file, for a dispatcher that routes before the live-editor fallback.</summary>
    public static bool IsAudioSpeedTool(string name) => string.Equals(name, AudioSpeedToolName, StringComparison.Ordinal);

    /// <summary>The tool body: argument handling and dispatch, so the host keeps its normal call path.</summary>
    public static Task<JsonObject> CallAudioSpeedAsync(JsonObject arguments) => Task.FromResult(RunAudioSpeed(arguments));

    private static JsonObject RunAudioSpeed(JsonObject arguments)
    {
        string operation = (ReadAudioSpeedString(arguments, "operation") ?? "speed").Trim().ToLowerInvariant();
        return operation switch
        {
            "speed" => SpeedCue(arguments),
            "reverse" => ReverseCue(arguments),
            "loop" => LoopCue(arguments),
            "trim_silence" => TrimCue(arguments),
            _ => throw new ArgumentException(
                $"'{operation}' is not an operation; use speed, reverse, loop or trim_silence."),
        };
    }

    /// <summary>A rate change: the move an edit uses to fit a cue to a cut or to make a riser longer.</summary>
    private static JsonObject SpeedCue(JsonObject arguments)
    {
        string outputPath = RequiredAudioSpeedPath(arguments, "outputPath");
        string inputPath = RequiredAudioSpeedPath(arguments, "inputPath");
        double speedRatio = ReadAudioSpeedNumber(arguments, "speedRatio",
            AudioPitchAndSpeedLibrary.DefaultSpeedRatio)!.Value;
        (AudioResampleInterpolation interpolation, string interpolationName) = ReadAudioSpeedInterpolation(arguments);

        AudioSpeedResult result;
        try
        {
            result = AudioPitchAndSpeedLibrary.ResampleSpeedWav(outputPath, inputPath, speedRatio, interpolation);
        }
        catch (InvalidDataException error)
        {
            // A layout the reader refuses is the caller's file choice, so it reads as a parameter problem.
            throw new ArgumentException(error.Message, error);
        }

        var summary = AudioSpeedSummary(result, "speed");
        summary["inputPath"] = Path.GetFullPath(inputPath);
        summary["speedRatio"] = Math.Round(speedRatio, 4);
        summary["interpolation"] = interpolationName;
        summary["note"] = "Every channel is read at the same source position, so a stereo take keeps its alignment"
            + (speedRatio > 1
                ? "; a shorter cue has fewer frames because the rate change drops the frames between them."
                : speedRatio < 1
                    ? "; a longer cue repeats the last frame if the slowed tail runs past the source instead of inventing silence."
                    : "; a rate of 1 rewrites the cue unchanged.");
        return AudioSpeedReply(summary);
    }

    /// <summary>A frame-accurate reverse, for a reverse cymbal, an inhale or an impact that ends on the cut.</summary>
    private static JsonObject ReverseCue(JsonObject arguments)
    {
        string outputPath = RequiredAudioSpeedPath(arguments, "outputPath");
        string inputPath = RequiredAudioSpeedPath(arguments, "inputPath");

        AudioSpeedResult result;
        try
        {
            result = AudioPitchAndSpeedLibrary.ReverseWav(outputPath, inputPath);
        }
        catch (InvalidDataException error)
        {
            throw new ArgumentException(error.Message, error);
        }

        var summary = AudioSpeedSummary(result, "reverse");
        summary["inputPath"] = Path.GetFullPath(inputPath);
        summary["note"] = "Frames are reversed whole, so the left channel is still the left channel: the cue plays"
            + " backwards without swapping sides. The length, channel count and rate are unchanged.";
        return AudioSpeedReply(summary);
    }

    /// <summary>A seamless tile of one cue, which is what turns a two-second hit into a bed.</summary>
    private static JsonObject LoopCue(JsonObject arguments)
    {
        string outputPath = RequiredAudioSpeedPath(arguments, "outputPath");
        string inputPath = RequiredAudioSpeedPath(arguments, "inputPath");
        int repeatCount = ReadAudioSpeedInteger(arguments, "repeatCount",
            AudioPitchAndSpeedLibrary.DefaultRepeatCount);
        double crossfadeSeconds = ReadAudioSpeedNumber(arguments, "crossfadeSec",
            AudioPitchAndSpeedLibrary.DefaultCrossfadeSeconds)!.Value;

        AudioSpeedResult result;
        try
        {
            result = AudioPitchAndSpeedLibrary.LoopSeamlessWav(outputPath, inputPath, repeatCount, crossfadeSeconds);
        }
        catch (InvalidDataException error)
        {
            throw new ArgumentException(error.Message, error);
        }

        var summary = AudioSpeedSummary(result, "loop");
        summary["inputPath"] = Path.GetFullPath(inputPath);
        summary["repeatCount"] = repeatCount;
        summary["crossfadeSeconds"] = Math.Round(crossfadeSeconds, 4);
        summary["seamFrames"] = result.CrossfadeFrames;
        summary["note"] = "Each seam overlaps the outgoing tail with the incoming head using gains that sum to one, so a"
            + " loop of the same recording keeps its level through the join instead of pumping. The result is"
            + " frames x repeatCount - seam x (repeatCount - 1) long; a crossfade of 0 just concatenates.";
        return AudioSpeedReply(summary);
    }

    /// <summary>The trim: only the silent head and tail go, and interior pauses stay part of the timing.</summary>
    private static JsonObject TrimCue(JsonObject arguments)
    {
        string outputPath = RequiredAudioSpeedPath(arguments, "outputPath");
        string inputPath = RequiredAudioSpeedPath(arguments, "inputPath");
        double thresholdLinear = arguments.ContainsKey("silenceThresholdDb")
            ? AudioDuckingAndFadeLibrary.FromDbfs(ReadAudioSpeedNumber(arguments, "silenceThresholdDb", null)!.Value)
            : AudioPitchAndSpeedLibrary.DefaultSilenceThresholdLinear;

        AudioSpeedResult result;
        try
        {
            result = AudioPitchAndSpeedLibrary.TrimSilenceEdgesWav(outputPath, inputPath, thresholdLinear);
        }
        catch (InvalidDataException error)
        {
            throw new ArgumentException(error.Message, error);
        }

        var summary = AudioSpeedSummary(result, "trim_silence");
        summary["inputPath"] = Path.GetFullPath(inputPath);
        summary["silenceThresholdDbfs"] = Math.Round(AudioDuckingAndFadeLibrary.ToDbfs(thresholdLinear), 2);
        summary["silenceThresholdLinear"] = Math.Round(thresholdLinear, 6);
        summary["trimmedFrames"] = result.SourceFrames - result.Frames;
        summary["trimmedSeconds"] = Math.Round(result.SourceDurationSeconds - result.DurationSeconds, 4);
        summary["note"] = "Only frames whose loudest channel is at or below the threshold are removed, and only at the"
            + " head and tail; silence inside the take is kept because it is part of the timing. A cue that is silent"
            + " end to end is refused instead of being written as a file with no audio.";
        return AudioSpeedReply(summary);
    }

    /// <summary>The fields every operation reports, measured on the samples that landed in the file.</summary>
    private static JsonObject AudioSpeedSummary(AudioSpeedResult result, string operation) => new()
    {
        ["tool"] = AudioSpeedToolName,
        ["operation"] = operation,
        ["outputPath"] = result.OutputPath,
        ["sampleRate"] = result.SampleRate,
        ["channels"] = result.Channels,
        ["bitsPerSample"] = 16,
        ["sourceFrames"] = result.SourceFrames,
        ["sourceDurationSeconds"] = Math.Round(result.SourceDurationSeconds, 4),
        ["frames"] = result.Frames,
        ["durationSeconds"] = Math.Round(result.DurationSeconds, 4),
        ["peak"] = Math.Round(result.Peak, 4),
        ["peakDbfs"] = Math.Round(result.PeakDbfs, 2),
        ["fileSizeBytes"] = result.FileSizeBytes,
    };

    /// <summary>A path this tool cannot run without.</summary>
    private static string RequiredAudioSpeedPath(JsonObject arguments, string name)
    {
        string? path = ReadAudioSpeedString(arguments, name);
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException($"Pass {name}: the .wav file the operation needs.");
        return path;
    }

    private static (AudioResampleInterpolation Mode, string Name) ReadAudioSpeedInterpolation(JsonObject arguments)
    {
        string name = (ReadAudioSpeedString(arguments, "interpolation") ?? "cubic").Trim().ToLowerInvariant();
        return name switch
        {
            "linear" => (AudioResampleInterpolation.Linear, "linear"),
            "cubic" => (AudioResampleInterpolation.Cubic, "cubic"),
            _ => throw new ArgumentException($"'{name}' is not an interpolation; use cubic or linear."),
        };
    }

    private static JsonObject AudioSpeedReply(JsonObject payload) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString() }),
    };

    private static string? ReadAudioSpeedString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    /// <summary>
    /// Reads a JSON number in any of the shapes a client may send it: <c>2</c> arrives as an integer
    /// and <c>2.0</c> as a double, and both mean the same value.
    /// </summary>
    private static double? ReadAudioSpeedNumber(JsonObject arguments, string name, double? fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number)) return number;
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide)) return wide;
            if (value.TryGetValue(out decimal exact)) return (double)exact;
        }
        throw new ArgumentException($"'{name}' must be a number.");
    }

    private static int ReadAudioSpeedInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is null) return fallback;
        double number = ReadAudioSpeedNumber(arguments, name, null)!.Value;
        if (!double.IsFinite(number) || number != Math.Truncate(number)
            || number < int.MinValue || number > int.MaxValue)
            throw new ArgumentException($"'{name}' must be a whole number.");
        return (int)number;
    }
}
