using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_audio_waveform</c> tool: measures a local <c>.wav</c> file and reports what a timeline
/// needs both to draw it and to cut it — an N-column peak/RMS envelope for the waveform thumbnail, the
/// silent spans a jump cut removes, and the peak, RMS and crest factor that say whether the cue sits
/// where it should.
/// <para>
/// Like <c>editor_mix_audio_tracks</c> and <c>editor_audio_ducking</c> this runs inside the server: it
/// reads one local <c>.wav</c> file and needs no running editor and no opened project. Unlike them it
/// writes nothing at all — it is a read-only measurement, so a deterministic analysis of the same cue
/// always returns the same figures and can be repeated without leaving a file behind. The work itself
/// is <see cref="AudioWaveformEnvelopeLibrary"/>'s: an exact frame partition for the columns, a
/// frame-peak comparison against the dBFS threshold for the silence, and one decode shared by all
/// three operations.
/// </para>
/// <para>
/// The three operations are <c>envelope</c> (the drawing columns), <c>detect_silence</c> (the pauses,
/// with exact seconds and the project frames they land on) and <c>loudness</c> (the levels). A silence
/// is reported when every channel of a frame stays at or below the threshold, which is what keeps a
/// line carried by one channel of a stereo take from being mistaken for a pause.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the audio surface is grouped under, the
/// same way <see cref="MixAudioTracksToolName"/> and <see cref="AudioDuckingToolName"/> do. Registering
/// it takes two edits in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.AudioWaveformTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe
/// // and would otherwise report an unknown live tool:
/// if (EditorTools.IsAudioWaveformTool(name)) return await EditorTools.CallAudioWaveformAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string AudioWaveformToolName = "editor_audio_waveform";

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallAudioWaveformAsync"/> so a server that
    /// keeps its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> AudioWaveformTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = AudioWaveformToolName,
            ["description"] = "Analyze one local WAV with no running editor and no upload, and report what a timeline needs to "
                + "draw it and to cut it. operation envelope (the default) splits the cue into bucketCount columns and returns "
                + "each column's min, max and RMS: the frames are partitioned, not sampled, so every frame lands in exactly one "
                + "column and a column's peak is the peak of the sound it covers, which is what stops a transient between two "
                + "probes from vanishing from the drawing. operation detect_silence returns every span where all channels of a "
                + "frame stay at or below thresholdDbfs for at least minSilenceSeconds — a jump-cut pause list — each with exact "
                + "start and end seconds and the fps frames those edges land on, with the end exclusive like a clip. A span at "
                + "the head or the tail of the file is reported too, so the pause before the first word and after the last are "
                + "both available. operation loudness returns the peak, RMS and crest factor (dynamicRangeDb, the peak-to-average "
                + "distance) plus whether any sample reached full scale. Every operation also reports sampleRate, channels, "
                + "frames and durationSeconds, so one call answers both how the cue looks and how hot it is. Nothing is uploaded "
                + "and nothing is written: the same file always produces the same figures.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = new JsonArray("envelope", "detect_silence", "loudness"),
                        ["default"] = "envelope",
                        ["description"] = "envelope: peak/RMS columns for a waveform drawing (the default). detect_silence: the "
                            + "silent spans a jump cut removes. loudness: peak, RMS, crest factor and clipping.",
                    },
                    ["wavPath"] = Field("string", "Source .wav file: PCM or IEEE-float, mono or stereo, 8-192 kHz. Read only; "
                        + "the file is never modified."),
                    ["bucketCount"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = AudioWaveformEnvelopeLibrary.MinBucketCount,
                        ["maximum"] = AudioWaveformEnvelopeLibrary.MaxBucketCount,
                        ["default"] = AudioWaveformEnvelopeLibrary.DefaultBucketCount,
                        ["description"] = "envelope: how many columns to return. A cue with fewer frames than columns gets one "
                            + "column per frame instead, and bucketCount in the reply is the count actually returned.",
                    },
                    ["fps"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = AudioWaveformEnvelopeLibrary.MinFps,
                        ["maximum"] = AudioWaveformEnvelopeLibrary.MaxFps,
                        ["default"] = AudioWaveformEnvelopeLibrary.DefaultFps,
                        ["description"] = "detect_silence: frame rate of the timeline the startFrame and endFrame belong to. "
                            + "Each edge is projected onto the nearest frame, so a cut lands on the frame closest to the real "
                            + "edge instead of drifting outward. The seconds stay authoritative.",
                    },
                    ["thresholdDbfs"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = AudioWaveformEnvelopeLibrary.MinThresholdDbfs,
                        ["maximum"] = AudioWaveformEnvelopeLibrary.MaxThresholdDbfs,
                        ["default"] = AudioWaveformEnvelopeLibrary.DefaultThresholdDbfs,
                        ["description"] = "detect_silence: level a frame must stay at or below to count as silent, in dBFS. "
                            + "The comparison is inclusive, and a frame is judged by its loudest channel.",
                    },
                    ["minSilenceSeconds"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0,
                        ["maximum"] = AudioWaveformEnvelopeLibrary.MaxMinSilenceSeconds,
                        ["default"] = AudioWaveformEnvelopeLibrary.DefaultMinSilenceSeconds,
                        ["description"] = "detect_silence: shortest pause reported, in seconds. 0.35 is a beat; lower it to "
                            + "catch breaths, raise it to keep only the gaps between takes.",
                    },
                },
                ["required"] = new JsonArray("wavPath"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = true, ["destructiveHint"] = false, ["idempotentHint"] = true, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>Whether a tool name belongs to this file, for a dispatcher that routes before the live-editor fallback.</summary>
    public static bool IsAudioWaveformTool(string name) =>
        string.Equals(name, AudioWaveformToolName, StringComparison.Ordinal);

    /// <summary>The tool body: argument handling and dispatch, so the host keeps its normal call path.</summary>
    public static Task<JsonObject> CallAudioWaveformAsync(JsonObject arguments) =>
        Task.FromResult(RunAudioWaveform(arguments));

    private static JsonObject RunAudioWaveform(JsonObject arguments)
    {
        string operation = (ReadAudioWaveformString(arguments, "operation") ?? "envelope").Trim().ToLowerInvariant();
        return operation switch
        {
            "envelope" => DescribeWaveformEnvelope(arguments),
            "detect_silence" => DescribeSilenceIntervals(arguments),
            "loudness" => DescribeAudioLoudness(arguments),
            _ => throw new ArgumentException($"'{operation}' is not an operation; use envelope, detect_silence or loudness."),
        };
    }

    /// <summary>The drawing columns: what a waveform thumbnail paints, column by column.</summary>
    private static JsonObject DescribeWaveformEnvelope(JsonObject arguments)
    {
        var request = ReadAudioWaveformRequest(arguments);
        var analysis = AnalyzeAudioWaveform(request);
        var columns = new JsonArray();
        foreach (var bucket in analysis.Envelope)
        {
            columns.Add(new JsonObject
            {
                ["min"] = RoundBucket(bucket.Min),
                ["max"] = RoundBucket(bucket.Max),
                ["rms"] = RoundBucket(bucket.Rms),
            });
        }

        var loudness = analysis.Loudness;
        return AudioWaveformReply(new JsonObject
        {
            ["tool"] = AudioWaveformToolName,
            ["operation"] = "envelope",
            ["wavPath"] = Path.GetFullPath(request.WavPath),
            ["sampleRate"] = loudness.SampleRate,
            ["channels"] = loudness.Channels,
            ["frames"] = loudness.Frames,
            ["durationSeconds"] = Math.Round(loudness.DurationSeconds, 4),
            ["bucketCount"] = analysis.Envelope.Length,
            ["bucketsPerSecond"] = RoundFigure(loudness.DurationSeconds > 0
                ? analysis.Envelope.Length / loudness.DurationSeconds
                : 0),
            ["peakDbfs"] = RoundFigure(loudness.PeakDbfs, 2),
            ["rmsDbfs"] = RoundFigure(loudness.RmsDbfs, 2),
            ["dynamicRangeDb"] = RoundFigure(loudness.DynamicRangeDb, 2),
            ["hasClipping"] = loudness.HasClipping,
            ["buckets"] = columns,
            ["note"] = "The frames are partitioned into the columns, not sampled: the columns together cover the whole cue, "
                + "the first column starts on the first frame and the last ends on the last. min and max are the extremes of "
                + "the sound each column covers, rms its energy. A cue shorter than the requested column count returns one "
                + "column per frame.",
        });
    }

    /// <summary>The pause list: every span a jump cut can remove, on both sides of the file's edges.</summary>
    private static JsonObject DescribeSilenceIntervals(JsonObject arguments)
    {
        var request = ReadAudioWaveformRequest(arguments);
        var analysis = AnalyzeAudioWaveform(request);
        var spans = new JsonArray();
        double silentSeconds = 0;
        int silentFrames = 0;
        foreach (var interval in analysis.SilenceIntervals)
        {
            spans.Add(new JsonObject
            {
                ["startSeconds"] = Math.Round(interval.StartSeconds, 6),
                ["endSeconds"] = Math.Round(interval.EndSeconds, 6),
                ["startFrame"] = interval.StartFrame,
                ["endFrame"] = interval.EndFrame,
                ["durationSeconds"] = Math.Round(interval.DurationSeconds, 6),
                ["durationFrames"] = interval.DurationFrames,
            });
            silentSeconds += interval.DurationSeconds;
            silentFrames += interval.DurationFrames;
        }

        var loudness = analysis.Loudness;
        return AudioWaveformReply(new JsonObject
        {
            ["tool"] = AudioWaveformToolName,
            ["operation"] = "detect_silence",
            ["wavPath"] = Path.GetFullPath(request.WavPath),
            ["sampleRate"] = loudness.SampleRate,
            ["channels"] = loudness.Channels,
            ["frames"] = loudness.Frames,
            ["durationSeconds"] = Math.Round(loudness.DurationSeconds, 4),
            ["thresholdDbfs"] = RoundFigure(request.ThresholdDbfs, 2),
            ["fps"] = RoundFigure(request.Fps, 3),
            ["minSilenceSeconds"] = RoundFigure(request.MinSilenceSeconds, 4),
            ["silenceCount"] = analysis.SilenceIntervals.Length,
            ["silenceSeconds"] = Math.Round(silentSeconds, 4),
            ["silenceFrames"] = silentFrames,
            ["activeRatio"] = RoundFigure(loudness.DurationSeconds > 0
                ? 1 - Math.Min(1, silentSeconds / loudness.DurationSeconds)
                : 0),
            ["peakDbfs"] = RoundFigure(loudness.PeakDbfs, 2),
            ["rmsDbfs"] = RoundFigure(loudness.RmsDbfs, 2),
            ["hasClipping"] = loudness.HasClipping,
            ["intervals"] = spans,
            ["note"] = "endSeconds and endFrame are exclusive: they name the first moment that is no longer silent, so a span "
                + "is removed by cutting [startFrame, endFrame) — the same half-open convention a clip uses. A frame counts "
                + "as silent when its loudest channel stays at or below thresholdDbfs.",
        });
    }

    /// <summary>The levels: peak, RMS and the crest factor between them.</summary>
    private static JsonObject DescribeAudioLoudness(JsonObject arguments)
    {
        var request = ReadAudioWaveformRequest(arguments);
        var loudness = AnalyzeAudioWaveform(request).Loudness;
        return AudioWaveformReply(new JsonObject
        {
            ["tool"] = AudioWaveformToolName,
            ["operation"] = "loudness",
            ["wavPath"] = Path.GetFullPath(request.WavPath),
            ["sampleRate"] = loudness.SampleRate,
            ["channels"] = loudness.Channels,
            ["frames"] = loudness.Frames,
            ["durationSeconds"] = Math.Round(loudness.DurationSeconds, 4),
            ["peak"] = RoundFigure(loudness.Peak, 6),
            ["peakDbfs"] = RoundFigure(loudness.PeakDbfs, 2),
            ["rms"] = RoundFigure(loudness.Rms, 6),
            ["rmsDbfs"] = RoundFigure(loudness.RmsDbfs, 2),
            ["dynamicRangeDb"] = RoundFigure(loudness.DynamicRangeDb, 2),
            ["hasClipping"] = loudness.HasClipping,
            ["clippedSampleCount"] = loudness.ClippedSampleCount,
            ["note"] = "peak and rms are linear figures; the dBFS values come from them with silence floored at -120 dBFS. "
                + "dynamicRangeDb is the peak-to-average distance (the crest factor): near 6 dB is a compressed mix, 14 dB or "
                + "more is speech caught at its peaks. hasClipping means a sample reached or passed full scale — the rail, "
                + "where there is no headroom left — and clippedSampleCount says how many did.",
        });
    }

    /// <summary>One call's settings, resolved once so a reply reports exactly what the analysis used.</summary>
    private readonly record struct AudioWaveformRequest(string WavPath, int BucketCount, double Fps,
        double ThresholdDbfs, double MinSilenceSeconds);

    /// <summary>Reads the settings every operation shares, filling in the schema's defaults.</summary>
    private static AudioWaveformRequest ReadAudioWaveformRequest(JsonObject arguments) => new(
        ReadAudioWaveformString(arguments, "wavPath")
            ?? throw new ArgumentException("Pass wavPath: the .wav file to analyze."),
        ReadAudioWaveformInteger(arguments, "bucketCount", AudioWaveformEnvelopeLibrary.DefaultBucketCount),
        ReadAudioWaveformNumber(arguments, "fps", AudioWaveformEnvelopeLibrary.DefaultFps)
            ?? AudioWaveformEnvelopeLibrary.DefaultFps,
        ReadAudioWaveformNumber(arguments, "thresholdDbfs", AudioWaveformEnvelopeLibrary.DefaultThresholdDbfs)
            ?? AudioWaveformEnvelopeLibrary.DefaultThresholdDbfs,
        ReadAudioWaveformNumber(arguments, "minSilenceSeconds", AudioWaveformEnvelopeLibrary.DefaultMinSilenceSeconds)
            ?? AudioWaveformEnvelopeLibrary.DefaultMinSilenceSeconds);

    /// <summary>
    /// One decode of the cue, measuring all three things. Reading the file once keeps a caller that
    /// asks for the envelope and then the pauses from paying for the same decode twice.
    /// </summary>
    private static AudioWaveformAnalysis AnalyzeAudioWaveform(AudioWaveformRequest request)
    {
        try
        {
            return AudioWaveformEnvelopeLibrary.AnalyzeWaveform(request.WavPath, request.BucketCount, request.Fps,
                request.ThresholdDbfs, request.MinSilenceSeconds);
        }
        catch (InvalidDataException error)
        {
            // A layout the reader refuses is the caller's file choice, so it reads as a parameter problem.
            throw new ArgumentException(error.Message, error);
        }
    }

    private static double RoundBucket(float value) => Math.Round((double)value, 5);

    private static double RoundFigure(double value, int digits = 4) => double.IsFinite(value)
        ? Math.Round(value, digits)
        : 0;

    private static JsonObject AudioWaveformReply(JsonObject payload) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString() }),
    };

    private static string? ReadAudioWaveformString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    /// <summary>
    /// Reads a JSON number in any of the shapes a client may send it: <c>60</c> arrives as an integer
    /// and <c>60.0</c> as a double, and both mean the same frame rate.
    /// </summary>
    private static double? ReadAudioWaveformNumber(JsonObject arguments, string name, double? fallback)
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

    private static int ReadAudioWaveformInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide) && wide is >= int.MinValue and <= int.MaxValue) return (int)wide;
            if (value.TryGetValue(out double number))
            {
                if (!double.IsFinite(number) || number < int.MinValue || number > int.MaxValue)
                    throw new ArgumentException($"'{name}' must be an integer.");
                return (int)Math.Round(number, MidpointRounding.AwayFromZero);
            }
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }
}
