using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_audio_ducking</c> tool: the four audio finishing moves an edit needs before a cue
/// sounds deliberate — a raised-cosine fade at both ends, a sidechain that steps the music bed down
/// while a voice speaks, a seamless crossfade that joins two cues, and peak normalization to a target
/// dBFS — applied to local <c>.wav</c> files and reported as one processing summary.
/// <para>
/// Like <c>editor_mix_audio_tracks</c> and <c>editor_synth_sfx</c> this runs inside the server: it
/// reads local <c>.wav</c> files, needs no running editor and no opened project, and writes exactly
/// one new file at <c>outputPath</c>. The work itself is <see cref="AudioDuckingAndFadeLibrary"/>'s:
/// 16-bit PCM RIFF/WAVE out (8/16/24/32-bit PCM and 32-bit float on the way in), mono or stereo kept
/// at the width it was recorded at, and the same samples for the same inputs every time.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the finishing surface is grouped under, the
/// same way <see cref="MixAudioTracksToolName"/> and <see cref="MaskRevealTools"/> do. Registering it takes
/// two edits in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.AudioDuckingTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsAudioDuckingTool(name)) return await EditorTools.CallAudioDuckingAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string AudioDuckingToolName = "editor_audio_ducking";

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallAudioDuckingAsync"/> so a server that
    /// keeps its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> AudioDuckingTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = AudioDuckingToolName,
            ["description"] = "Finish local WAV cues with no running editor and no upload: one deterministic pass per file. "
                + "operation duck (the default) is voice-driven auto ducking: bgmPath is stepped down while voicePath rises "
                + "above duckThresholdDb, through a one-pole duckAttackSec down and duckReleaseSec back up, so a music bed "
                + "moves under a line instead of masking it — the bed is never ducked for longer than the take, and "
                + "voiceOffsetSec places the first word on the bed. operation fade ramps the head and tail of inputPath with a "
                + "raised cosine: the first and last frames are exactly silent and the ramps are horizontal at both ends, so a "
                + "hard cut stops clicking. operation crossfade joins firstPath and secondPath over crossfadeSec with "
                + "cosine/sine gains whose squares sum to one, so two different cues keep their loudness through the join and "
                + "the result is first + second - overlap long; a mono file is widened and the second file resampled when the "
                + "pair does not match. operation normalize scales inputPath so its loudest sample sits on targetPeakDbfs without "
                + "clipping and reports the gain it applied. duck can fade and normalize in the same pass, in that order, so the "
                + "level it reports is the level the cue will play at. Every operation keeps the source's channel count (mono "
                + "stays mono), writes 16-bit PCM RIFF/WAVE in one move — a player never sees half a file — and replaces an "
                + "existing file at outputPath. The result reports what landed in the file rather than what was requested; a bad "
                + "path or an unreadable WAV fails without writing anything.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = new JsonArray("duck", "fade", "crossfade", "normalize"),
                        ["default"] = "duck",
                        ["description"] = "duck: step bgmPath down under voicePath (the default). fade: ramp the head and tail "
                            + "of inputPath. crossfade: join firstPath and secondPath over crossfadeSec. normalize: scale "
                            + "inputPath onto targetPeakDbfs.",
                    },
                    ["outputPath"] = Field("string", "Absolute or workspace .wav path to write. Its folder is created and an "
                        + "existing file there is replaced in one move, so a player never sees half a cue."),
                    ["bgmPath"] = Field("string", "duck: the music bed to step down. Mono or stereo, 8-192 kHz."),
                    ["voicePath"] = Field("string", "duck: the voice that drives the duck. Mono or stereo, any supported rate; "
                        + "resampled onto the bed's rate."),
                    ["inputPath"] = Field("string", "fade, normalize: the .wav to process."),
                    ["firstPath"] = Field("string", "crossfade: the cue that plays first; its rate and width set the result's."),
                    ["secondPath"] = Field("string", "crossfade: the cue that plays second."),
                    ["duckThresholdDb"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = -80, ["maximum"] = 0,
                        ["default"] = Math.Round(AudioDuckingAndFadeLibrary.ToDbfs(AudioDuckingAndFadeLibrary.DefaultThresholdLinear), 2),
                        ["description"] = "duck: how loud the voice has to be to count as present, in dBFS. The default of "
                            + "-26 dBFS is a linear 0.05, which ignores room tone and catches speech.",
                    },
                    ["duckGainDb"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = -60, ["maximum"] = 0,
                        ["default"] = Math.Round(AudioDuckingAndFadeLibrary.ToDbfs(AudioDuckingAndFadeLibrary.DefaultDuckGainLinear), 2),
                        ["description"] = "duck: how far the bed falls while the voice is present, in dB. The default of "
                            + "-12 dB is a linear 0.25; 0 disables ducking.",
                    },
                    ["duckAttackSec"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0,
                        ["maximum"] = AudioDuckingAndFadeLibrary.MaxTimeConstantSeconds,
                        ["default"] = AudioDuckingAndFadeLibrary.DefaultAttackSeconds,
                        ["description"] = "duck: time constant of the downward move. The gain covers 63% of the distance in "
                            + "this time, so 0.04 s reads as an instant step back without a click.",
                    },
                    ["duckReleaseSec"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0,
                        ["maximum"] = AudioDuckingAndFadeLibrary.MaxTimeConstantSeconds,
                        ["default"] = AudioDuckingAndFadeLibrary.DefaultReleaseSeconds,
                        ["description"] = "duck: time constant of the upward move. Shorter releases pump between lines; "
                            + "longer ones smear the next one.",
                    },
                    ["voiceOffsetSec"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0,
                        ["maximum"] = AudioDuckingAndFadeLibrary.MaxCrossfadeSeconds,
                        ["default"] = 0,
                        ["description"] = "duck: where the voice starts on the bed, in seconds. The default starts it on the "
                            + "first frame.",
                    },
                    ["fadeInSec"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = AudioDuckingAndFadeLibrary.MaxFadeSeconds,
                        ["default"] = 0,
                        ["description"] = "fade, duck: raised-cosine ramp at the head, clamped to the cue length. The first "
                            + "frame is silent. fade defaults to 0.5 s; duck only fades when this is set.",
                    },
                    ["fadeOutSec"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = AudioDuckingAndFadeLibrary.MaxFadeSeconds,
                        ["default"] = 0,
                        ["description"] = "fade, duck: raised-cosine ramp at the tail, clamped to the cue length. The last "
                            + "frame is silent. fade defaults to 1 s; duck only fades when this is set.",
                    },
                    ["crossfadeSec"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0,
                        ["maximum"] = AudioDuckingAndFadeLibrary.MaxCrossfadeSeconds, ["default"] = .25,
                        ["description"] = "crossfade: length of the overlap. 0 concatenates the two files.",
                    },
                    ["normalizePeak"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "duck: normalize the finished cue to targetPeakDbfs after ducking and fading. false "
                            + "keeps the level the bed was mixed at.",
                    },
                    ["targetPeakDbfs"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = AudioDuckingAndFadeLibrary.MinTargetPeakDbfs,
                        ["maximum"] = AudioDuckingAndFadeLibrary.MaxTargetPeakDbfs,
                        ["default"] = AudioDuckingAndFadeLibrary.DefaultTargetPeakDbfs,
                        ["description"] = "normalize, duck: peak to land on, in dBFS. -1 leaves a tenth of a dB of headroom "
                            + "below full scale.",
                    },
                },
                ["required"] = new JsonArray("outputPath"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = true, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>Whether a tool name belongs to this file, for a dispatcher that routes before the live-editor fallback.</summary>
    public static bool IsAudioDuckingTool(string name) => string.Equals(name, AudioDuckingToolName, StringComparison.Ordinal);

    /// <summary>The tool body: argument handling and dispatch, so the host keeps its normal call path.</summary>
    public static Task<JsonObject> CallAudioDuckingAsync(JsonObject arguments) => Task.FromResult(RunAudioDucking(arguments));

    private static JsonObject RunAudioDucking(JsonObject arguments)
    {
        string operation = (ReadDuckingString(arguments, "operation") ?? "duck").Trim().ToLowerInvariant();
        return operation switch
        {
            "duck" => DuckBackground(arguments),
            "fade" => FadeCue(arguments),
            "crossfade" => JoinCuesWithCrossfade(arguments),
            "normalize" => NormalizeCuePeak(arguments),
            _ => throw new ArgumentException($"'{operation}' is not an operation; use duck, fade, crossfade or normalize."),
        };
    }

    /// <summary>The whole point of the tool: a bed, a take, and the three moves a finished cue needs.</summary>
    private static JsonObject DuckBackground(JsonObject arguments)
    {
        string outputPath = RequiredDuckingPath(arguments, "outputPath");
        string bgmPath = RequiredDuckingPath(arguments, "bgmPath");
        string voicePath = RequiredDuckingPath(arguments, "voicePath");
        double thresholdLinear = ReadDuckingLinear(arguments, "duckThresholdDb",
            AudioDuckingAndFadeLibrary.DefaultThresholdLinear);
        double duckGainLinear = ReadDuckingLinear(arguments, "duckGainDb",
            AudioDuckingAndFadeLibrary.DefaultDuckGainLinear);
        double attackSeconds = ReadDuckingNumber(arguments, "duckAttackSec",
            AudioDuckingAndFadeLibrary.DefaultAttackSeconds)!.Value;
        double releaseSeconds = ReadDuckingNumber(arguments, "duckReleaseSec",
            AudioDuckingAndFadeLibrary.DefaultReleaseSeconds)!.Value;
        double fadeInSeconds = ReadDuckingNumber(arguments, "fadeInSec", 0)!.Value;
        double fadeOutSeconds = ReadDuckingNumber(arguments, "fadeOutSec", 0)!.Value;
        double voiceOffsetSeconds = ReadDuckingNumber(arguments, "voiceOffsetSec", 0)!.Value;
        bool normalizePeak = ReadDuckingFlag(arguments, "normalizePeak", true);
        double targetPeakDbfs = ReadDuckingNumber(arguments, "targetPeakDbfs",
            AudioDuckingAndFadeLibrary.DefaultTargetPeakDbfs)!.Value;

        AudioFinishResult result;
        try
        {
            result = AudioDuckingAndFadeLibrary.DuckWav(outputPath, bgmPath, voicePath,
                thresholdLinear, duckGainLinear, attackSeconds, releaseSeconds,
                fadeInSeconds, fadeOutSeconds, voiceOffsetSeconds,
                normalizePeak ? targetPeakDbfs : null);
        }
        catch (InvalidDataException error)
        {
            // A layout the reader refuses is the caller's file choice, so it reads as a parameter problem.
            throw new ArgumentException(error.Message, error);
        }

        var summary = DuckingSummary(result, "duck");
        summary["bgmPath"] = Path.GetFullPath(bgmPath);
        summary["voicePath"] = Path.GetFullPath(voicePath);
        summary["fadeInSeconds"] = Math.Round(fadeInSeconds, 4);
        summary["fadeOutSeconds"] = Math.Round(fadeOutSeconds, 4);
        summary["normalized"] = normalizePeak;
        summary["ducking"] = new JsonObject
        {
            ["thresholdDbfs"] = Math.Round(AudioDuckingAndFadeLibrary.ToDbfs(thresholdLinear), 2),
            ["gainDb"] = Math.Round(AudioDuckingAndFadeLibrary.ToDbfs(duckGainLinear), 2),
            ["attackSeconds"] = Math.Round(attackSeconds, 4),
            ["releaseSeconds"] = Math.Round(releaseSeconds, 4),
            ["voiceOffsetSeconds"] = Math.Round(voiceOffsetSeconds, 4),
            ["activeSeconds"] = Math.Round(result.DuckedSeconds, 4),
            ["active"] = result.Ducked,
        };
        summary["note"] = "The bed is stepped down only while the take is above the threshold and comes back through the "
            + "release afterwards, so the drop always ends with the line. 16-bit PCM RIFF/WAVE at the bed's rate and width, "
            + "written in one move.";
        return AudioDuckingReply(summary);
    }

    private static JsonObject FadeCue(JsonObject arguments)
    {
        string outputPath = RequiredDuckingPath(arguments, "outputPath");
        string inputPath = RequiredDuckingPath(arguments, "inputPath");
        double fadeInSeconds = ReadDuckingNumber(arguments, "fadeInSec",
            AudioDuckingAndFadeLibrary.DefaultFadeInSeconds)!.Value;
        double fadeOutSeconds = ReadDuckingNumber(arguments, "fadeOutSec",
            AudioDuckingAndFadeLibrary.DefaultFadeOutSeconds)!.Value;

        AudioFinishResult result;
        try
        {
            result = AudioDuckingAndFadeLibrary.FadeWav(outputPath, inputPath, fadeInSeconds, fadeOutSeconds);
        }
        catch (InvalidDataException error)
        {
            throw new ArgumentException(error.Message, error);
        }

        var summary = DuckingSummary(result, "fade");
        summary["inputPath"] = Path.GetFullPath(inputPath);
        summary["fadeInSeconds"] = Math.Round(fadeInSeconds, 4);
        summary["fadeOutSeconds"] = Math.Round(fadeOutSeconds, 4);
        summary["note"] = "The head and tail ramp on a raised cosine, so the first and last frames are exactly silent and the "
            + "ramps join the body without a corner. A fade longer than the cue is clamped to it.";
        return AudioDuckingReply(summary);
    }

    private static JsonObject JoinCuesWithCrossfade(JsonObject arguments)
    {
        string outputPath = RequiredDuckingPath(arguments, "outputPath");
        string firstPath = RequiredDuckingPath(arguments, "firstPath");
        string secondPath = RequiredDuckingPath(arguments, "secondPath");
        double crossfadeSeconds = ReadDuckingNumber(arguments, "crossfadeSec", .25)!.Value;

        AudioFinishResult result;
        try
        {
            result = AudioDuckingAndFadeLibrary.CrossfadeWavs(outputPath, firstPath, secondPath, crossfadeSeconds);
        }
        catch (InvalidDataException error)
        {
            throw new ArgumentException(error.Message, error);
        }

        var summary = DuckingSummary(result, "crossfade");
        summary["firstPath"] = Path.GetFullPath(firstPath);
        summary["secondPath"] = Path.GetFullPath(secondPath);
        summary["crossfadeSeconds"] = Math.Round(crossfadeSeconds, 4);
        summary["note"] = "The overlap replaces the tail of the first file and the head of the second, so the result is "
            + "first + second - overlap long. Cosine/sine gains keep the summed power at one, so the join does not dip.";
        return AudioDuckingReply(summary);
    }

    private static JsonObject NormalizeCuePeak(JsonObject arguments)
    {
        string outputPath = RequiredDuckingPath(arguments, "outputPath");
        string inputPath = RequiredDuckingPath(arguments, "inputPath");
        double targetPeakDbfs = ReadDuckingNumber(arguments, "targetPeakDbfs",
            AudioDuckingAndFadeLibrary.DefaultTargetPeakDbfs)!.Value;

        AudioFinishResult result;
        try
        {
            result = AudioDuckingAndFadeLibrary.NormalizeWavPeakDb(outputPath, inputPath, targetPeakDbfs);
        }
        catch (InvalidDataException error)
        {
            throw new ArgumentException(error.Message, error);
        }

        var summary = DuckingSummary(result, "normalize");
        summary["inputPath"] = Path.GetFullPath(inputPath);
        summary["targetPeakDbfs"] = Math.Round(targetPeakDbfs, 2);
        summary["note"] = "One gain is applied to the whole cue, so its shape is unchanged; an almost silent cue is not "
            + "lifted past +60 dB, and a silent one reports a gain of 1 instead of an infinite one.";
        return AudioDuckingReply(summary);
    }

    /// <summary>The fields every operation reports, measured on the samples that landed in the file.</summary>
    private static JsonObject DuckingSummary(AudioFinishResult result, string operation) => new()
    {
        ["tool"] = AudioDuckingToolName,
        ["operation"] = operation,
        ["outputPath"] = result.OutputPath,
        ["sampleRate"] = result.SampleRate,
        ["channels"] = result.Channels,
        ["bitsPerSample"] = 16,
        ["frames"] = result.Frames,
        ["durationSeconds"] = Math.Round(result.DurationSeconds, 4),
        ["peak"] = Math.Round(result.Peak, 4),
        ["peakDbfs"] = Math.Round(result.PeakDbfs, 2),
        ["gainApplied"] = Math.Round(result.GainApplied, 4),
        ["gainAppliedDb"] = Math.Round(AudioDuckingAndFadeLibrary.ToDbfs(result.GainApplied), 2),
        ["fileSizeBytes"] = result.FileSizeBytes,
    };

    /// <summary>A path this tool cannot run without.</summary>
    private static string RequiredDuckingPath(JsonObject arguments, string name)
    {
        string? path = ReadDuckingString(arguments, name);
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException($"Pass {name}: the .wav file the operation needs.");
        return path;
    }

    /// <summary>
    /// A dBFS argument as the linear level the engine works in. The library's own default is used when
    /// the caller leaves the field out, so the two never drift apart.
    /// </summary>
    private static double ReadDuckingLinear(JsonObject arguments, string name, double defaultLinear) =>
        arguments.ContainsKey(name)
            ? AudioDuckingAndFadeLibrary.FromDbfs(ReadDuckingNumber(arguments, name, null)!.Value)
            : defaultLinear;

    private static JsonObject AudioDuckingReply(JsonObject payload) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString() }),
    };

    private static string? ReadDuckingString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    /// <summary>
    /// Reads a JSON number in any of the shapes a client may send it: <c>2</c> arrives as an integer
    /// and <c>2.0</c> as a double, and both mean the same level.
    /// </summary>
    private static double? ReadDuckingNumber(JsonObject arguments, string name, double? fallback)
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

    private static bool ReadDuckingFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
