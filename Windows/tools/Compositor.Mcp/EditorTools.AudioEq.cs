using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_audio_eq</c> tool: the two mastering moves a cue needs before it is finished — a named
/// equalizer preset built from the five RBJ Audio EQ Cookbook biquads, and a soft-knee brick-wall limiter
/// that cannot let a sample past its ceiling — applied to local <c>.wav</c> files and reported as one
/// processing summary.
/// <para>
/// Like <c>editor_audio_ducking</c> and <c>editor_mix_audio_tracks</c> this runs inside the server: it
/// reads local <c>.wav</c> files, needs no running editor and no opened project, and writes exactly one
/// new file at <c>outputPath</c> for the three file operations. The work itself is
/// <see cref="AudioEqAndLimiterLibrary"/>'s: 16-bit PCM RIFF/WAVE out (8/16/24/32-bit PCM and 32-bit float
/// on the way in), mono or stereo kept at the width it was recorded at, every stage designed at the
/// file's own sample rate, and the same samples for the same arguments every time.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the finishing surface is grouped under, the
/// same way <see cref="AudioDuckingToolName"/> and <see cref="AudioMixTools"/> do. Registering it takes
/// two edits in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.AudioEqTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsAudioEqTool(name)) return await EditorTools.CallAudioEqAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string AudioEqToolName = "editor_audio_eq";

    /// <summary>The rate the presets are written against, used when a caller does not name one.</summary>
    private const int AudioEqReferenceSampleRate = 48_000;

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallAudioEqAsync"/> so a server that keeps its
    /// catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> AudioEqTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = AudioEqToolName,
            ["description"] = "Mastering EQ and limiting for a local WAV, with no running editor and no upload. operation preset (the "
                + "default) applies one of the five named shapes to inputPath in a single pass and writes outputPath: voice-clarity "
                + "high-passes at 85 Hz, then trades 400 Hz mud for a 2.8 kHz presence lift and a 9.5 kHz air shelf so a phone or camera "
                + "recording sits forward without getting louder; bass-punch adds a 110 Hz shelf with a 55 Hz peak and clears 250 Hz out "
                + "of the way, so the low end reads as impact; radio-telephone is the 420 Hz-to-3 kHz band a handset passes with a 7 dB "
                + "peak in the middle; air-sparkle lifts an 8 kHz shelf and a 12 kHz peak over an untouched midrange; de-rumble is a 24 dB "
                + "per octave high-pass at 38 Hz for HVAC rumble, mic handling and table thumps. Stages are designed at the file's own "
                + "rate, and a stage that sits above 98% of Nyquist is moved to the limit instead of being dropped, so the 12 kHz sparkle "
                + "peak still means the top end on an 8 kHz phone recording. An EQ pass is linear, so a boost can and will push a hot mix "
                + "past full scale; set limitCeilingDbfs to chain the limiter after the EQ in the same pass, which is the only order that "
                + "lets the limiter see the boosted band before it enforces the ceiling. operation limiter runs the soft-knee brick wall "
                + "alone: driveGain scales the material first, a 6 dB knee under ceilingDbfs bends anything above it along tanh so "
                + "distortion grows gradually instead of arriving as a clip, and no sample leaves the file above the ceiling or "
                + "non-finite — a NaN or an infinity in the source becomes silence rather than an amplified spike. operation filter runs "
                + "one cookbook biquad designed at the file's rate over the whole file: kind picks high-pass, low-pass, peaking, low shelf "
                + "or high shelf, frequencyHz the corner or center, q the resonance (or the shelf slope, where 1 is standard) and gainDb "
                + "the band or shelf gain, which the two pass shapes ignore and 0 makes an exact pass-through for the other three. "
                + "operation response writes nothing: it reads the predicted response of a preset in dB at frequenciesHz, which is how a "
                + "caller picks a preset from the numbers rather than from its name. Every writing operation produces 16-bit PCM "
                + "RIFF/WAVE at the source's channel count and rate (a mono source stays mono), reads 8/16/24/32-bit PCM and 32-bit float, "
                + "creates the destination folder, replaces an existing file in one move so a player never sees half a cue, and is "
                + "deterministic — the same samples and arguments always produce the same bytes. The result reports what landed in the "
                + "file, measured on the samples that went into it, rather than what was requested; a bad path, an unreadable WAV or a "
                + "preset name that is not one of the five fails without writing anything.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = new JsonArray("preset", "limiter", "filter", "response"),
                        ["default"] = "preset",
                        ["description"] = "preset: apply one named EQ shape to inputPath (the default). limiter: enforce a ceiling "
                            + "on inputPath. filter: run one biquad section over inputPath. response: read a preset's predicted "
                            + "gain at frequenciesHz and write nothing.",
                    },
                    ["outputPath"] = Field("string", "preset, limiter, filter: the .wav file to write. Its folder is created and "
                        + "an existing file there is replaced in one move, so a player never sees half a cue. Not used by response."),
                    ["inputPath"] = Field("string", "preset, limiter, filter: the source .wav. 8/16/24/32-bit PCM or 32-bit float, "
                        + "mono or stereo, 8-192 kHz; the source's rate and width are kept."),
                    ["preset"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(AudioEqAndLimiterLibrary.PresetNames
                            .Select(name => (JsonNode?)JsonValue.Create(name)).ToArray()),
                        ["default"] = AudioEqAndLimiterLibrary.VoiceClarityPreset,
                        ["description"] = "preset, response: which named shape to use. Matching ignores case and surrounding "
                            + "space. voice-clarity is speech forward; bass-punch is weight with the 250 Hz mud cleared; "
                            + "radio-telephone is the handset band; air-sparkle is the top end; de-rumble is the 38 Hz high-pass.",
                    },
                    ["kind"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray("highPass", "lowPass", "peakingEq", "lowShelf", "highShelf"),
                        ["default"] = "peakingEq",
                        ["description"] = "filter: which cookbook shape to design. highPass and lowPass roll off 12 dB per octave "
                            + "outside the corner; peakingEq lifts or cuts one band and leaves the rest alone; the two shelves lift "
                            + "or cut everything on one side of the corner.",
                    },
                    ["frequencyHz"] = new JsonObject
                    {
                        ["type"] = "number", ["exclusiveMinimum"] = 0, ["default"] = 1_000,
                        ["description"] = "filter: corner, center or shelf midpoint, above 0 Hz and at most 98% of the source's "
                            + "Nyquist — 23,520 Hz at 48 kHz.",
                    },
                    ["q"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = AudioEqAndLimiterLibrary.MinQ,
                        ["maximum"] = AudioEqAndLimiterLibrary.MaxQ,
                        ["default"] = AudioEqAndLimiterLibrary.ButterworthQ,
                        ["description"] = "filter: resonance, or the shelf slope for the two shelves where 1 is the standard shelf. "
                            + "0.7071 is Butterworth: the flattest passband with no peak at the corner.",
                    },
                    ["gainDb"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = AudioEqAndLimiterLibrary.MinGainDb,
                        ["maximum"] = AudioEqAndLimiterLibrary.MaxGainDb,
                        ["default"] = 0,
                        ["description"] = "filter: band or shelf gain. Ignored by highPass and lowPass; 0 makes the peaking and "
                            + "shelf shapes an exact pass-through.",
                    },
                    ["limitCeilingDbfs"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = AudioEqAndLimiterLibrary.MinCeilingDbfs,
                        ["maximum"] = AudioEqAndLimiterLibrary.MaxCeilingDbfs,
                        ["description"] = "preset: also run the limiter after the EQ, at this ceiling. Omit to leave the EQ pass "
                            + "unlimited, which for a boosting preset can push peaks past full scale.",
                    },
                    ["ceilingDbfs"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = AudioEqAndLimiterLibrary.MinCeilingDbfs,
                        ["maximum"] = AudioEqAndLimiterLibrary.MaxCeilingDbfs,
                        ["default"] = AudioEqAndLimiterLibrary.DefaultCeilingDbfs,
                        ["description"] = "limiter: ceiling to enforce, -24 through 0 dBFS. -0.5 leaves the tenth of a dB that a "
                            + "lossy codec's inter-sample peak needs.",
                    },
                    ["driveGain"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = AudioEqAndLimiterLibrary.MinDriveGain,
                        ["maximum"] = AudioEqAndLimiterLibrary.MaxDriveGain,
                        ["default"] = AudioEqAndLimiterLibrary.DefaultDriveGain,
                        ["description"] = "limiter: linear gain applied before the ceiling. 1 leaves the level alone, 4 pushes a "
                            + "quiet mix 12 dB into the knee, and 0.5 trims 6 dB.",
                    },
                    ["sampleRate"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = AudioEqAndLimiterLibrary.MinSampleRate,
                        ["maximum"] = AudioEqAndLimiterLibrary.MaxSampleRate,
                        ["default"] = AudioEqReferenceSampleRate,
                        ["description"] = "response: rate to evaluate the preset at. The presets are written against 48 kHz, and a "
                            + "stage above the limit is moved to the limit at whatever rate is named.",
                    },
                    ["frequenciesHz"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 32,
                        ["items"] = new JsonObject { ["type"] = "number" },
                        ["description"] = "response: frequencies to read, 0 Hz through Nyquist at sampleRate. Omit for ten points "
                            + "from 40 Hz to 98% of Nyquist.",
                    },
                },
                ["required"] = new JsonArray("operation"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = true, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>Whether a tool name belongs to this file, for a dispatcher that routes before the live-editor fallback.</summary>
    public static bool IsAudioEqTool(string name) => string.Equals(name, AudioEqToolName, StringComparison.Ordinal);

    /// <summary>The tool body: argument handling and dispatch, so the host keeps its normal call path.</summary>
    public static Task<JsonObject> CallAudioEqAsync(JsonObject arguments) => Task.FromResult(RunAudioEq(arguments));

    private static JsonObject RunAudioEq(JsonObject arguments)
    {
        string operation = (ReadAudioEqString(arguments, "operation") ?? "preset").Trim().ToLowerInvariant();
        return operation switch
        {
            "preset" => ApplyPresetToWav(arguments),
            "limiter" => LimitWav(arguments),
            "filter" => FilterWav(arguments),
            "response" => ReadPresetResponse(arguments),
            _ => throw new ArgumentException(
                $"'{operation}' is not an operation; use preset, limiter, filter or response."),
        };
    }

    /// <summary>A preset pass, optionally chained into the limiter in the one order that makes sense.</summary>
    private static JsonObject ApplyPresetToWav(JsonObject arguments)
    {
        string outputPath = RequiredAudioEqPath(arguments, "outputPath");
        string inputPath = RequiredAudioEqPath(arguments, "inputPath");
        string preset = AudioEqAndLimiterLibrary.NormalizePreset(
            ReadAudioEqString(arguments, "preset") ?? AudioEqAndLimiterLibrary.VoiceClarityPreset);
        double? limitCeilingDbfs = ReadAudioEqNumber(arguments, "limitCeilingDbfs", null);

        AudioEqFileResult result;
        try
        {
            result = AudioEqAndLimiterLibrary.ApplyEqPresetWav(outputPath, inputPath, preset, limitCeilingDbfs);
        }
        catch (InvalidDataException error)
        {
            // A layout the reader refuses is the caller's file choice, so it reads as a parameter problem.
            throw new ArgumentException(error.Message, error);
        }

        var summary = AudioEqFileSummary(result, "preset");
        summary["inputPath"] = Path.GetFullPath(inputPath);
        summary["stages"] = AudioEqStageReport(AudioEqAndLimiterLibrary.Stages(preset));
        summary["limiter"] = result.Limiter is { } limiter ? AudioEqLimiterReport(limiter) : null;
        summary["note"] = "16-bit PCM RIFF/WAVE at the source's rate and width, written in one move. The stages array is the "
            + "shape the file was given at its own rate; limiter is null when no ceiling was chained, and a boosting preset "
            + "without one is a linear move that can leave the file above full scale.";
        return AudioEqReply(summary);
    }

    /// <summary>The brick wall on its own, for material that is already shaped and only needs a ceiling.</summary>
    private static JsonObject LimitWav(JsonObject arguments)
    {
        string outputPath = RequiredAudioEqPath(arguments, "outputPath");
        string inputPath = RequiredAudioEqPath(arguments, "inputPath");
        double ceilingDbfs = ReadAudioEqNumber(arguments, "ceilingDbfs", AudioEqAndLimiterLibrary.DefaultCeilingDbfs)!.Value;
        double driveGain = ReadAudioEqNumber(arguments, "driveGain", AudioEqAndLimiterLibrary.DefaultDriveGain)!.Value;

        AudioEqFileResult result;
        try
        {
            result = AudioEqAndLimiterLibrary.ApplySoftLimiterWav(outputPath, inputPath, ceilingDbfs, driveGain);
        }
        catch (InvalidDataException error)
        {
            throw new ArgumentException(error.Message, error);
        }

        var summary = AudioEqFileSummary(result, "limiter");
        summary["inputPath"] = Path.GetFullPath(inputPath);
        summary["limiter"] = result.Limiter is { } limiter ? AudioEqLimiterReport(limiter) : null;
        summary["note"] = "A zero-latency sample-peak limiter: nothing above the knee leaves except through tanh, and the final "
            + "clamp makes the ceiling hold at every sample, so the file decodes at unity gain without inter-sample overshoot. "
            + "16-bit PCM written in one move.";
        return AudioEqReply(summary);
    }

    /// <summary>One cookbook section designed at the file's rate, so a manual band move is one call.</summary>
    private static JsonObject FilterWav(JsonObject arguments)
    {
        string outputPath = RequiredAudioEqPath(arguments, "outputPath");
        string inputPath = RequiredAudioEqPath(arguments, "inputPath");
        BiquadFilterKind kind = ParseAudioEqKind(ReadAudioEqString(arguments, "kind") ?? "peakingEq");
        double frequencyHz = ReadAudioEqNumber(arguments, "frequencyHz", 1_000)!.Value;
        double q = ReadAudioEqNumber(arguments, "q", AudioEqAndLimiterLibrary.ButterworthQ)!.Value;
        double gainDb = ReadAudioEqNumber(arguments, "gainDb", 0)!.Value;

        AudioWave wave;
        try
        {
            wave = AudioDuckingAndFadeLibrary.ReadWav(inputPath);
        }
        catch (InvalidDataException error)
        {
            throw new ArgumentException(error.Message, error);
        }

        // One design, used both for the pass and for the response the result reports, so the number a
        // caller reads back is the section the file was actually given.
        var coefficients = BiquadCoefficients.Design(kind, wave.SampleRate, frequencyHz, q, gainDb);
        AudioEqAndLimiterLibrary.ApplyBiquad(wave.Samples, wave.Channels, coefficients);
        AudioDuckingAndFadeLibrary.WriteWav(outputPath, wave.Samples, wave.Channels, wave.SampleRate);

        string fullPath = Path.GetFullPath(outputPath);
        double peak = AudioEqAndLimiterLibrary.MeasurePeak(wave.Samples);
        var summary = new JsonObject
        {
            ["tool"] = AudioEqToolName,
            ["operation"] = "filter",
            ["outputPath"] = fullPath,
            ["inputPath"] = Path.GetFullPath(inputPath),
            ["kind"] = AudioEqKindName(kind),
            ["frequencyHz"] = Math.Round(frequencyHz, 2),
            ["q"] = Math.Round(q, 4),
            ["gainDb"] = Math.Round(gainDb, 2),
            ["responseDbAtCenter"] = Math.Round(coefficients.GainDbAt(wave.SampleRate, frequencyHz), 2),
            ["sampleRate"] = wave.SampleRate,
            ["channels"] = wave.Channels,
            ["bitsPerSample"] = 16,
            ["frames"] = wave.Frames,
            ["durationSeconds"] = Math.Round(wave.DurationSeconds, 4),
            ["peak"] = Math.Round(peak, 6),
            ["peakDbfs"] = Math.Round(AudioDuckingAndFadeLibrary.ToDbfs(peak), 2),
            ["fileSizeBytes"] = new FileInfo(fullPath).Length,
            ["note"] = "One biquad designed at the file's own rate and run in place over every channel, each with its own state, "
                + "so a stereo file keeps its channels independent. 16-bit PCM written in one move; a non-finite sample reads "
                + "as silence.",
        };
        return AudioEqReply(summary);
    }

    /// <summary>The preset's specification as numbers: what it would do at the requested frequencies.</summary>
    private static JsonObject ReadPresetResponse(JsonObject arguments)
    {
        string preset = AudioEqAndLimiterLibrary.NormalizePreset(
            ReadAudioEqString(arguments, "preset") ?? AudioEqAndLimiterLibrary.VoiceClarityPreset);
        double sampleRateNumber = ReadAudioEqNumber(arguments, "sampleRate", AudioEqReferenceSampleRate)!.Value;
        if (!double.IsFinite(sampleRateNumber) || sampleRateNumber != Math.Round(sampleRateNumber))
            throw new ArgumentException(
                "'sampleRate' must be a whole number of samples per second, 8,000 through 192,000.");
        int sampleRate = (int)sampleRateNumber;
        if (sampleRate < AudioEqAndLimiterLibrary.MinSampleRate || sampleRate > AudioEqAndLimiterLibrary.MaxSampleRate)
            throw new ArgumentOutOfRangeException("sampleRate", sampleRateNumber,
                $"A sample rate must be {AudioEqAndLimiterLibrary.MinSampleRate}–"
                + $"{AudioEqAndLimiterLibrary.MaxSampleRate} Hz.");

        var frequencies = ReadAudioEqFrequencies(arguments, sampleRate);
        var points = new JsonArray();
        foreach (double frequencyHz in frequencies)
        {
            double gainDb = AudioEqAndLimiterLibrary.PredictedGainDb(preset, sampleRate, frequencyHz);
            points.Add(new JsonObject
            {
                ["frequencyHz"] = Math.Round(frequencyHz, 2),
                ["gainDb"] = Math.Round(gainDb, 2),
                ["gainLinear"] = Math.Round(AudioDuckingAndFadeLibrary.FromDbfs(gainDb), 6),
            });
        }

        return AudioEqReply(new JsonObject
        {
            ["tool"] = AudioEqToolName,
            ["operation"] = "response",
            ["preset"] = preset,
            ["sampleRate"] = sampleRate,
            ["stages"] = AudioEqStageReport(AudioEqAndLimiterLibrary.Stages(preset)),
            ["response"] = points,
            ["note"] = "Read from the sections' own transfer functions at the requested rate, so this is the preset's "
                + "specification as a number: a negative figure is a cut and a positive one a boost. Nothing is read from "
                + "disk and nothing is written.",
        });
    }

    /// <summary>The fields every writing operation reports, measured on the samples that landed in the file.</summary>
    private static JsonObject AudioEqFileSummary(AudioEqFileResult result, string operation)
    {
        var summary = new JsonObject
        {
            ["tool"] = AudioEqToolName,
            ["operation"] = operation,
            ["outputPath"] = result.OutputPath,
            ["sampleRate"] = result.SampleRate,
            ["channels"] = result.Channels,
            ["bitsPerSample"] = 16,
            ["frames"] = result.Frames,
            ["durationSeconds"] = Math.Round(result.DurationSeconds, 4),
            ["peak"] = Math.Round(result.Peak, 6),
            ["peakDbfs"] = Math.Round(result.PeakDbfs, 2),
            ["fileSizeBytes"] = result.FileSizeBytes,
        };
        // A limiter-only pass has no preset, so the field is left out rather than reported as null.
        if (result.Preset is { } preset) summary["preset"] = preset;
        return summary;
    }

    /// <summary>What a limiter pass measured on either side of the knee.</summary>
    private static JsonObject AudioEqLimiterReport(SoftLimiterReport report) => new()
    {
        ["samples"] = report.Samples,
        ["limitedSamples"] = report.LimitedSamples,
        ["limited"] = report.Limited,
        ["peakBefore"] = Math.Round(report.PeakBefore, 6),
        ["peakBeforeDbfs"] = Math.Round(AudioDuckingAndFadeLibrary.ToDbfs(report.PeakBefore), 2),
        ["drivenPeak"] = Math.Round(report.DrivenPeak, 6),
        ["drivenPeakDbfs"] = Math.Round(AudioDuckingAndFadeLibrary.ToDbfs(report.DrivenPeak), 2),
        ["peakAfter"] = Math.Round(report.PeakAfter, 6),
        ["peakAfterDbfs"] = Math.Round(AudioDuckingAndFadeLibrary.ToDbfs(report.PeakAfter), 2),
        ["peakReductionDb"] = Math.Round(report.PeakReductionDb, 2),
        ["ceilingDbfs"] = Math.Round(report.CeilingDbfs, 2),
        ["ceilingLinear"] = Math.Round(report.CeilingLinear, 6),
        ["driveGain"] = Math.Round(report.DriveGain, 4),
        ["driveDbfs"] = Math.Round(AudioDuckingAndFadeLibrary.ToDbfs(report.DriveGain), 2),
    };

    /// <summary>The preset stages as the shape a caller can read: which kind, where, how wide, how far.</summary>
    private static JsonArray AudioEqStageReport(IReadOnlyList<AudioEqStage> stages)
    {
        var report = new JsonArray();
        foreach (var stage in stages)
        {
            report.Add(new JsonObject
            {
                ["kind"] = AudioEqKindName(stage.Kind),
                ["frequencyHz"] = Math.Round(stage.FrequencyHz, 1),
                ["q"] = Math.Round(stage.Q, 4),
                ["gainDb"] = Math.Round(stage.GainDb, 2),
            });
        }
        return report;
    }

    /// <summary>The tool spelling of a filter kind, which is what the schema advertises.</summary>
    private static string AudioEqKindName(BiquadFilterKind kind) => kind switch
    {
        BiquadFilterKind.HighPass => "highPass",
        BiquadFilterKind.LowPass => "lowPass",
        BiquadFilterKind.PeakingEq => "peakingEq",
        BiquadFilterKind.LowShelf => "lowShelf",
        BiquadFilterKind.HighShelf => "highShelf",
        _ => kind.ToString(),
    };

    /// <summary>Reads a filter kind the way a client may spell it, refusing a name it does not know.</summary>
    private static BiquadFilterKind ParseAudioEqKind(string text)
    {
        string normalized = text.Trim().ToLowerInvariant().Replace("-", "").Replace("_", "").Replace(" ", "");
        return normalized switch
        {
            "highpass" or "hp" => BiquadFilterKind.HighPass,
            "lowpass" or "lp" => BiquadFilterKind.LowPass,
            "peakingeq" or "peaking" or "peak" => BiquadFilterKind.PeakingEq,
            "lowshelf" => BiquadFilterKind.LowShelf,
            "highshelf" => BiquadFilterKind.HighShelf,
            _ => throw new ArgumentException(
                $"'{text}' is not a filter kind; use highPass, lowPass, peakingEq, lowShelf or highShelf."),
        };
    }

    /// <summary>
    /// The frequencies a response is read at when the caller names none: ten points from 40 Hz to 98% of
    /// Nyquist, so the same request works on an 8 kHz phone recording and a 192 kHz master.
    /// </summary>
    private static List<double> DefaultAudioEqFrequencies(int sampleRate)
    {
        const double lowest = 40;
        double highest = AudioEqAndLimiterLibrary.NyquistLimit(sampleRate);
        var frequencies = new List<double>(10);
        for (int i = 0; i < 10; i++)
            frequencies.Add(Math.Round(lowest * Math.Pow(highest / lowest, i / 9.0), 1));
        return frequencies;
    }

    /// <summary>The frequencies a response is read at, from the request or from the default set.</summary>
    private static List<double> ReadAudioEqFrequencies(JsonObject arguments, int sampleRate)
    {
        if (arguments["frequenciesHz"] is not { } node) return DefaultAudioEqFrequencies(sampleRate);
        if (node is not JsonArray array || array.Count == 0)
            throw new ArgumentException("frequenciesHz must be a non-empty array of frequencies in hertz.");
        if (array.Count > 32) throw new ArgumentException("frequenciesHz holds at most 32 frequencies.");

        var frequencies = new List<double>(array.Count);
        foreach (var item in array)
        {
            frequencies.Add(ReadAudioEqNumber(item, "frequenciesHz", null)
                ?? throw new ArgumentException("frequenciesHz must hold numbers, not null entries."));
        }
        return frequencies;
    }

    /// <summary>A path this tool cannot run the operation without.</summary>
    private static string RequiredAudioEqPath(JsonObject arguments, string name)
    {
        string? path = ReadAudioEqString(arguments, name);
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException($"Pass {name}: the .wav file the operation needs.");
        return path;
    }

    private static JsonObject AudioEqReply(JsonObject payload) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString() }),
    };

    private static string? ReadAudioEqString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static double? ReadAudioEqNumber(JsonObject arguments, string name, double? fallback) =>
        ReadAudioEqNumber(arguments[name], name, fallback);

    /// <summary>
    /// Reads a JSON number in any of the shapes a client may send it: <c>2</c> arrives as an integer and
    /// <c>2.0</c> as a double, and both mean the same level. The same reader serves an array element, so a
    /// frequency list and a scalar field refuse a value that is not a number the same way.
    /// </summary>
    private static double? ReadAudioEqNumber(JsonNode? node, string name, double? fallback)
    {
        if (node is null) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number)) return number;
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide)) return wide;
            if (value.TryGetValue(out decimal exact)) return (double)exact;
        }
        throw new ArgumentException($"'{name}' must be a number.");
    }
}
