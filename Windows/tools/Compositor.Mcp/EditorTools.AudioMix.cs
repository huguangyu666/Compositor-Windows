using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_mix_audio_tracks</c> tool: the whole audio post for one edit — a BGM bed, voice over
/// and effects summed into one 16-bit stereo WAV, with the bed automatically ducked under narration,
/// raised-cosine fades at both ends, peak normalization and, when two pieces only need joining, a
/// seamless crossfade.
/// <para>
/// Like <c>editor_synth_sfx</c>, <c>editor_export_video_hq</c> and <c>editor_apply_film_lut</c> this
/// runs inside the server: it reads local <c>.wav</c> files, needs no running editor and no opened
/// project, and writes exactly one new file at <c>outputPath</c>. The work itself is
/// <see cref="AudioMixLibrary"/>'s: 16-bit PCM WAV (plus 8/24/32-bit PCM and 32-bit float on the way in)
/// with no decoder package, mono sources copied to stereo, linear resampling onto the highest source
/// rate, sample-accurate offsets, and a sidechain that pulls the background down while a trigger track
/// is above the threshold. Nothing is uploaded and nothing is stochastic: the same inputs produce the
/// same samples.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the finishing surface is grouped under, the
/// same way <see cref="AudioVisualizerTools"/> and <see cref="MaskRevealTools"/> do. Registering it
/// takes two edits in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.AudioMixTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsAudioMixTool(name)) return await EditorTools.CallAudioMixAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string MixAudioTracksToolName = "editor_mix_audio_tracks";

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallAudioMixAsync"/> so a server that keeps its
    /// catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> AudioMixTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = MixAudioTracksToolName,
            ["description"] = "Mix local WAV tracks into one finished 16-bit stereo WAV, with no running editor and no upload. "
                + "operation mix sums any number of tracks at sample-accurate offsets: every source is decoded natively (8/16/24/32-bit "
                + "PCM and 32-bit float), mono is copied to both channels, a surround source is averaged down, and each is linearly "
                + "resampled onto the highest source rate (at most 192 kHz). gain scales one track alone; the same offset keeps a "
                + "music bed, a voice over and a hit on the frames they were written for. Sidechain ducking is automatic: a track "
                + "flagged isDuckingTrigger (voice, an impact, a riser) is measured through a 30 ms RMS window with 60 ms of look-ahead, "
                + "and while it is above -30 dBFS every other track is pulled down by -8 dB through an 80 ms attack and a 350 ms "
                + "release, so the bed steps back under a line instead of masking it and never ducks itself. duckGainDb, "
                + "duckThresholdDb, duckAttackSec and duckReleaseSec tune that. fadeInSec and fadeOutSec ramp the head and tail with a "
                + "raised cosine (first and last frames exactly silent, no click at a cut). normalizePeak scales the finished mix to "
                + "0.98 peak, so a loud stack of tracks never clips; pass false to keep the raw sum. operation crossfade joins two WAVs "
                + "over overlapSec with equalPower (constant energy, right for two different recordings) or linear (constant amplitude, "
                + "right for one recording cut in two) and writes the single joined file. The result reports what actually landed in "
                + "the file — frames, rate, peak, RMS and per-track levels — rather than what was requested. Writes only outputPath, "
                + "replacing an existing file in one move and creating its folder; a bad path or an unreadable WAV fails without "
                + "writing anything.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = new JsonArray("mix", "crossfade"), ["default"] = "mix",
                        ["description"] = "mix: sum tracks into a new file (the default). crossfade: join firstWavPath and "
                            + "secondWavPath over overlapSec into one file.",
                    },
                    ["outputPath"] = Field("string", "Absolute or workspace .wav path to write. Its folder is created and an "
                        + "existing file there is replaced in one move, so a player never sees half a mix."),
                    ["tracks"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 1,
                        ["maxItems"] = AudioMixLibrary.MaxTracks,
                        ["description"] = "mix: the cue list, in any order. Offsets may overlap; tracks are summed. A source "
                            + "that runs past the end of the longest one is cut at the mix end.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["wavPath"] = Field("string", "Source .wav file: 8/16/24/32-bit PCM or 32-bit float, 1-8 "
                                    + "channels, 8-384 kHz."),
                                ["startOffsetSec"] = new JsonObject
                                {
                                    ["type"] = "number", ["minimum"] = 0, ["default"] = 0,
                                    ["description"] = "Where this track starts in the mix, in seconds, rounded to the nearest "
                                        + "sample at the mix rate.",
                                },
                                ["gain"] = new JsonObject
                                {
                                    ["type"] = "number", ["minimum"] = 0, ["maximum"] = AudioMixLibrary.MaxTrackGain,
                                    ["default"] = 1,
                                    ["description"] = "Linear gain for this track alone, before ducking and normalization. "
                                        + "0.5 is -6 dB; the ceiling of 16 is +24 dB.",
                                },
                                ["isDuckingTrigger"] = new JsonObject
                                {
                                    ["type"] = "boolean", ["default"] = false,
                                    ["description"] = "true for a voice, impact or riser that should push the other tracks "
                                        + "down. A trigger is never ducked by itself or by another trigger.",
                                },
                            },
                            ["required"] = new JsonArray("wavPath"),
                            ["additionalProperties"] = false,
                        },
                    },
                    ["fadeInSec"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = AudioMixLibrary.MaxFadeSeconds,
                        ["default"] = AudioMixLibrary.DefaultFadeInSeconds,
                        ["description"] = "Raised-cosine fade at the head of the mix, clamped to the mix length. The first "
                            + "frame is silent.",
                    },
                    ["fadeOutSec"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = AudioMixLibrary.MaxFadeSeconds,
                        ["default"] = AudioMixLibrary.DefaultFadeOutSeconds,
                        ["description"] = "Raised-cosine fade at the tail of the mix, clamped to the mix length. The last "
                            + "frame is silent.",
                    },
                    ["normalizePeak"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "Scale the finished mix so its peak is 0.98: a quiet mix is brought up and a loud "
                            + "stack is brought down without clipping. false keeps the raw sum, which the 16-bit writer "
                            + "then clamps.",
                    },
                    ["duckGainDb"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = -60, ["maximum"] = 0,
                        ["default"] = AudioMixLibrary.DefaultDuckGainDb,
                        ["description"] = "How far the background falls while a trigger is present. -8 is the default; 0 "
                            + "disables ducking.",
                    },
                    ["duckThresholdDb"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = -80, ["maximum"] = 0,
                        ["default"] = AudioMixLibrary.DefaultDuckThresholdDb,
                        ["description"] = "Trigger level that counts as present, in dBFS, measured over the RMS window.",
                    },
                    ["duckAttackSec"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 5,
                        ["default"] = AudioMixLibrary.DefaultDuckAttackSeconds,
                        ["description"] = "Time constant of the downward move. The sidechain also looks 60 ms ahead, so "
                            + "the bed is already moving on the first syllable.",
                    },
                    ["duckReleaseSec"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 5,
                        ["default"] = AudioMixLibrary.DefaultDuckReleaseSeconds,
                        ["description"] = "Time constant of the upward move; shorter releases pump, longer ones smear the "
                            + "next line.",
                    },
                    ["firstWavPath"] = Field("string", "crossfade: the WAV that plays first."),
                    ["secondWavPath"] = Field("string", "crossfade: the WAV that plays second; resampled to the first one's rate."),
                    ["overlapSec"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = AudioMixLibrary.MaxMixSeconds,
                        ["default"] = .25,
                        ["description"] = "crossfade: length of the overlap. 0 concatenates the two files.",
                    },
                    ["curve"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = new JsonArray("equalPower", "linear"), ["default"] = "equalPower",
                        ["description"] = "crossfade: equalPower keeps the summed energy constant, which is right for two "
                            + "different recordings; linear keeps the summed amplitude constant, which is right for one "
                            + "recording cut in two.",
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
    public static bool IsAudioMixTool(string name) => string.Equals(name, MixAudioTracksToolName, StringComparison.Ordinal);

    /// <summary>The tool body: argument handling and dispatch, so the host keeps its normal call path.</summary>
    public static Task<JsonObject> CallAudioMixAsync(JsonObject arguments) => Task.FromResult(RunAudioMix(arguments));

    private static JsonObject RunAudioMix(JsonObject arguments)
    {
        string operation = (ReadAudioMixString(arguments, "operation") ?? "mix").Trim().ToLowerInvariant();
        return operation switch
        {
            "mix" => MixAudioTracks(arguments),
            "crossfade" => CrossfadeAudio(arguments),
            _ => throw new ArgumentException($"'{operation}' is not an operation; use mix or crossfade."),
        };
    }

    private static JsonObject MixAudioTracks(JsonObject arguments)
    {
        string outputPath = ReadAudioMixString(arguments, "outputPath")
            ?? throw new ArgumentException("Pass outputPath: the .wav file to write.");
        if (arguments["tracks"] is not JsonArray trackNodes || trackNodes.Count == 0)
            throw new ArgumentException("Pass tracks: at least one { wavPath, startOffsetSec, gain, isDuckingTrigger } cue.");
        if (trackNodes.Count > AudioMixLibrary.MaxTracks)
            throw new ArgumentException($"A mix holds at most {AudioMixLibrary.MaxTracks} tracks; {trackNodes.Count} were passed.");

        var tracks = new AudioTrackInput[trackNodes.Count];
        for (int i = 0; i < trackNodes.Count; i++) tracks[i] = ReadAudioMixTrack(trackNodes[i], i);

        double fadeInSec = ReadAudioMixNumber(arguments, "fadeInSec", AudioMixLibrary.DefaultFadeInSeconds)
            ?? AudioMixLibrary.DefaultFadeInSeconds;
        double fadeOutSec = ReadAudioMixNumber(arguments, "fadeOutSec", AudioMixLibrary.DefaultFadeOutSeconds)
            ?? AudioMixLibrary.DefaultFadeOutSeconds;
        bool normalizePeak = ReadAudioMixFlag(arguments, "normalizePeak", true);
        var ducking = ReadAudioMixDucking(arguments);

        AudioMixResult result;
        try
        {
            result = AudioMixLibrary.MixTracks(outputPath, tracks, fadeInSec, fadeOutSec, normalizePeak, ducking);
        }
        catch (InvalidDataException error)
        {
            // A layout the reader refuses is the caller's file choice, so it reads as a parameter problem.
            throw new ArgumentException(error.Message, error);
        }

        long fileSize = new FileInfo(Path.GetFullPath(outputPath)).Length;
        var trackReports = new JsonArray();
        foreach (var track in result.Tracks)
        {
            trackReports.Add(new JsonObject
            {
                ["source"] = track.Source,
                ["startOffsetSeconds"] = Math.Round(track.StartOffsetSec, 4),
                ["gain"] = Math.Round(track.Gain, 4),
                ["isDuckingTrigger"] = track.IsDuckingTrigger,
                ["sourceSampleRate"] = track.SourceSampleRate,
                ["sourceChannels"] = track.SourceChannels,
                ["frames"] = track.Frames,
                ["peak"] = Math.Round(track.Peak, 4),
                ["peakDbfs"] = Dbfs(track.Peak),
                ["resampled"] = track.Resampled,
            });
        }
        return AudioMixReply(new JsonObject
        {
            ["tool"] = MixAudioTracksToolName,
            ["operation"] = "mix",
            ["outputPath"] = Path.GetFullPath(outputPath),
            ["sampleRate"] = result.SampleRate,
            ["channels"] = 2,
            ["bitsPerSample"] = 16,
            ["frames"] = result.Frames,
            ["durationSeconds"] = Math.Round(result.DurationSeconds, 4),
            ["fadeInSeconds"] = Math.Round(fadeInSec, 4),
            ["fadeOutSeconds"] = Math.Round(fadeOutSec, 4),
            ["normalized"] = normalizePeak,
            ["normalizationGain"] = Math.Round(result.NormalizationGain, 4),
            ["peak"] = Math.Round(result.Peak, 4),
            ["peakDbfs"] = Dbfs(result.Peak),
            ["rmsDbfs"] = Dbfs(result.Rms),
            ["ducking"] = new JsonObject
            {
                ["gainDb"] = result.DuckGainDb,
                ["thresholdDb"] = Math.Round(ducking?.ThresholdDb ?? AudioMixLibrary.DefaultDuckThresholdDb, 2),
                ["attackSeconds"] = Math.Round(ducking?.AttackSeconds ?? AudioMixLibrary.DefaultDuckAttackSeconds, 4),
                ["releaseSeconds"] = Math.Round(ducking?.ReleaseSeconds ?? AudioMixLibrary.DefaultDuckReleaseSeconds, 4),
                ["activeSeconds"] = Math.Round(result.DuckingSeconds, 4),
                ["active"] = result.Ducked,
            },
            ["tracks"] = trackReports,
            ["fileSizeBytes"] = fileSize,
            ["note"] = "16-bit PCM RIFF/WAVE, interleaved stereo, written in one move. Offsets are sample accurate at "
                + "the reported rate; triggers are never ducked by their own energy.",
        });
    }

    private static JsonObject CrossfadeAudio(JsonObject arguments)
    {
        string outputPath = ReadAudioMixString(arguments, "outputPath")
            ?? throw new ArgumentException("Pass outputPath: the .wav file to write.");
        string firstPath = ReadAudioMixString(arguments, "firstWavPath")
            ?? throw new ArgumentException("Pass firstWavPath: the .wav that plays first.");
        string secondPath = ReadAudioMixString(arguments, "secondWavPath")
            ?? throw new ArgumentException("Pass secondWavPath: the .wav that plays second.");
        double overlapSec = ReadAudioMixNumber(arguments, "overlapSec", .25) ?? .25;
        string curveText = (ReadAudioMixString(arguments, "curve") ?? "equalPower").Trim().ToLowerInvariant();
        AudioCrossfadeCurve curve = curveText switch
        {
            "equalpower" or "equal-power" or "equal_power" => AudioCrossfadeCurve.EqualPower,
            "linear" => AudioCrossfadeCurve.Linear,
            _ => throw new ArgumentException($"'{curveText}' is not a crossfade curve; use equalPower or linear."),
        };

        AudioClipBuffer result;
        try
        {
            result = AudioMixLibrary.CrossfadeWavs(outputPath, firstPath, secondPath, overlapSec, curve);
        }
        catch (InvalidDataException error)
        {
            throw new ArgumentException(error.Message, error);
        }

        long fileSize = new FileInfo(Path.GetFullPath(outputPath)).Length;
        var (peak, rms) = MeasureAudio(result.StereoSamples);
        return AudioMixReply(new JsonObject
        {
            ["tool"] = MixAudioTracksToolName,
            ["operation"] = "crossfade",
            ["outputPath"] = Path.GetFullPath(outputPath),
            ["firstWavPath"] = Path.GetFullPath(firstPath),
            ["secondWavPath"] = Path.GetFullPath(secondPath),
            ["sampleRate"] = result.SampleRate,
            ["channels"] = 2,
            ["bitsPerSample"] = 16,
            ["frames"] = result.Frames,
            ["durationSeconds"] = Math.Round(result.DurationSeconds, 4),
            ["overlapSeconds"] = Math.Round(overlapSec, 4),
            ["curve"] = curve == AudioCrossfadeCurve.Linear ? "linear" : "equalPower",
            ["peak"] = Math.Round(peak, 4),
            ["peakDbfs"] = Dbfs(peak),
            ["rmsDbfs"] = Dbfs(rms),
            ["fileSizeBytes"] = fileSize,
            ["note"] = "The overlap replaces the tail of the first file and the head of the second, so the result is "
                + "first + second - overlap long. Written in one move.",
        });
    }

    /// <summary>One cue off the wire, with the field names the schema advertises.</summary>
    private static AudioTrackInput ReadAudioMixTrack(JsonNode? node, int index)
    {
        if (node is not JsonObject cue)
            throw new ArgumentException($"tracks[{index}] must be an object like "
                + "{\"wavPath\":\"bgm.wav\",\"gain\":0.7,\"isDuckingTrigger\":false}.");
        string wavPath = ReadAudioMixString(cue, "wavPath")
            ?? throw new ArgumentException($"tracks[{index}].wavPath is required.");
        double startOffsetSec = ReadAudioMixNumber(cue, "startOffsetSec", 0) ?? 0;
        double gain = ReadAudioMixNumber(cue, "gain", 1) ?? 1;
        bool isDuckingTrigger = ReadAudioMixFlag(cue, "isDuckingTrigger", false);
        return new AudioTrackInput(wavPath, startOffsetSec, gain, isDuckingTrigger);
    }

    /// <summary>Only the fields the caller actually set are overridden, so the defaults stay in one place.</summary>
    private static DuckingOptions? ReadAudioMixDucking(JsonObject arguments)
    {
        var defaults = DuckingOptions.Default;
        bool any = false;
        var options = defaults;
        if (arguments.ContainsKey("duckGainDb"))
        {
            options = options with { GainDb = ReadAudioMixNumber(arguments, "duckGainDb", defaults.GainDb) ?? defaults.GainDb };
            any = true;
        }
        if (arguments.ContainsKey("duckThresholdDb"))
        {
            options = options with
            {
                ThresholdDb = ReadAudioMixNumber(arguments, "duckThresholdDb", defaults.ThresholdDb) ?? defaults.ThresholdDb,
            };
            any = true;
        }
        if (arguments.ContainsKey("duckAttackSec"))
        {
            options = options with
            {
                AttackSeconds = ReadAudioMixNumber(arguments, "duckAttackSec", defaults.AttackSeconds) ?? defaults.AttackSeconds,
            };
            any = true;
        }
        if (arguments.ContainsKey("duckReleaseSec"))
        {
            options = options with
            {
                ReleaseSeconds = ReadAudioMixNumber(arguments, "duckReleaseSec", defaults.ReleaseSeconds) ?? defaults.ReleaseSeconds,
            };
            any = true;
        }
        return any ? options : null;
    }

    private static (double Peak, double Rms) MeasureAudio(ReadOnlySpan<float> stereoSamples)
    {
        double peak = 0, sumSquares = 0;
        foreach (float sample in stereoSamples)
        {
            if (!float.IsFinite(sample)) continue;
            double magnitude = Math.Abs(sample);
            if (magnitude > peak) peak = magnitude;
            sumSquares += magnitude * magnitude;
        }
        return (peak, stereoSamples.Length > 0 ? Math.Sqrt(sumSquares / stereoSamples.Length) : 0);
    }

    private static double Dbfs(double amplitude) =>
        amplitude > 0 ? Math.Round(20 * Math.Log10(Math.Min(amplitude, 1.0)), 2) : -120;

    private static JsonObject AudioMixReply(JsonObject payload) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString() }),
    };

    private static string? ReadAudioMixString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    /// <summary>
    /// Reads a JSON number in any of the shapes a client may send it: <c>2</c> arrives as an integer
    /// and <c>2.0</c> as a double, and both mean the same gain.
    /// </summary>
    private static double? ReadAudioMixNumber(JsonObject arguments, string name, double? fallback)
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

    private static bool ReadAudioMixFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
