using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_synth_sfx</c> tool: procedural movie and AMV sound design that needs no running
/// editor and no project. It writes a 16-bit stereo WAV at 48 kHz by default, either one effect
/// synthesized by <see cref="SfxSynthLibrary"/> or a whole cue sheet mixed from timed events.
/// <para>
/// Five effects cover the beats a cut actually needs: <c>subBassDrop</c> for a trailer boom,
/// <c>whipWhoosh</c> for a snap pan, <c>laserBlast</c> for a charge-and-fire weapon,
/// <c>glitchBurst</c> for digital corruption and <c>metallicImpact</c> for a struck blade or bar.
/// They are generated from oscillators, filters and seeded noise inside this server, so a finished
/// edit does not carry a sample-library license and nothing is uploaded or downloaded.
/// </para>
/// <para>
/// Events are placed to the sample nearest their time: one millisecond is 48 samples at 48 kHz, so a
/// cue written as <c>1250</c> ms lands exactly on a beat marker. The same seed always renders the
/// same samples, so a re-render of an unlocked shot is byte-identical. Overlapping events are summed
/// and soft limited with <c>tanh</c>, so a stack of impacts grows heavier instead of clipping. The
/// reply reports what really landed in the file — frames, peak, RMS and size — rather than what was
/// requested.
/// </para>
/// <para>
/// Like <c>editor_export_video_hq</c> this runs inside this server: it needs no live editor pipe and
/// no opened project. Registering it takes exactly two lines in <c>Program.cs</c>:
/// <c>foreach (var tool in SfxSynthTools()) ((JsonArray)result["tools"]!).Add(tool);</c> in
/// <c>ToolsList</c>, and <c>if (name == SfxSynthToolName) return await CallSfxSynthAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c> — the fallback expects a live editor pipe
/// and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class Program
{
    private const string SfxSynthToolName = "editor_synth_sfx";

    private static IEnumerable<JsonObject> SfxSynthTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = SfxSynthToolName,
            ["description"] = "Synthesize cinematic sound effects into a 16-bit stereo WAV, with no project, no running editor and no "
                + "sample library. clip writes one effect; timeline mixes timed events into a whole cue track at 48 kHz. Five kinds: "
                + "subBassDrop is a trailer boom whose pitch collapses from 64 Hz to 27 Hz under a saturated body and a foley click; "
                + "whipWhoosh is band-passed noise sweeping to about 2.7 kHz panned across the image with a turbulence flutter; "
                + "laserBlast is a rising whine that discharges into a downward chirp with a sub recoil; glitchBurst is 12-50 ms "
                + "segments of square buzz, held noise, ring modulation and gaps over mains hum; metallicImpact is seven inharmonic "
                + "partials of a struck bar with a bright strike transient. Events start on the sample nearest their time (1 ms is 48 "
                + "samples at 48 kHz) and overlapping events are summed and soft limited with tanh, so a stack of hits grows heavier "
                + "and can never clip. The same seed always renders the same bytes. list reports the kinds and their defaults. "
                + "Writes only outputPath, replacing an existing file in one move; creates its folder; no upload.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray("clip", "timeline", "list"),
                        ["description"] = "clip: one effect. timeline: a whole track from events. list: the kinds and their defaults, "
                            + "writing nothing.",
                    },
                    ["outputPath"] = Field("string", "clip/timeline: absolute or workspace .wav path. Its folder is created and an "
                        + "existing file there is replaced in one move, so a mixer never sees half a file."),
                    ["kind"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(Enum.GetValues<SfxKind>()
                            .Select(kind => (JsonNode?)JsonValue.Create(SfxSynthLibrary.Name(kind))).ToArray()),
                        ["description"] = "clip: the effect to render.",
                    },
                    ["durationSec"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = SfxSynthLibrary.MinClipSeconds, ["maximum"] = SfxSynthLibrary.MaxClipSeconds,
                        ["description"] = "clip: length in seconds. Omit for the kind's own default (1.4 for the boom, .75 for the "
                            + "whoosh, 1.0 for the laser, .65 for the glitch, 1.1 for the metal hit).",
                    },
                    ["gain"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["default"] = SfxSynthLibrary.DefaultGain,
                        ["description"] = "clip: peak the file is normalized to. .85 leaves console headroom; 1 is full scale.",
                    },
                    ["seed"] = new JsonObject
                    {
                        ["type"] = "integer", ["default"] = SfxSynthLibrary.DefaultSeed,
                        ["description"] = "clip: noise seed. The same seed and length always render the same samples; change it for "
                            + "another take of the same effect.",
                    },
                    ["sampleRate"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["enum"] = new JsonArray(SfxSynthLibrary.MinSampleRate, 22050, 32000, 44100, SfxSynthLibrary.DefaultSampleRate,
                            96000, SfxSynthLibrary.MaxSampleRate),
                        ["default"] = SfxSynthLibrary.DefaultSampleRate,
                        ["description"] = "Samples per second per channel. 48000 is the console reference; the timeline must keep one "
                            + "rate for every event.",
                    },
                    ["totalDurationSec"] = new JsonObject
                    {
                        ["type"] = "number", ["minimum"] = SfxSynthLibrary.MinClipSeconds,
                        ["maximum"] = SfxSynthLibrary.MaxTimelineSeconds,
                        ["description"] = "timeline: track length. An event that runs past the end is cut there instead of growing "
                            + "the file.",
                    },
                    ["events"] = new JsonObject
                    {
                        ["type"] = "array", ["minItems"] = 0, ["maxItems"] = SfxSynthLibrary.MaxTimelineEvents,
                        ["description"] = "timeline: the cue sheet. Events may overlap; their sums are soft limited with tanh.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["kind"] = new JsonObject
                                {
                                    ["type"] = "string",
                                    ["enum"] = new JsonArray(Enum.GetValues<SfxKind>()
                                        .Select(kind => (JsonNode?)JsonValue.Create(SfxSynthLibrary.Name(kind))).ToArray()),
                                },
                                ["atSeconds"] = new JsonObject
                                {
                                    ["type"] = "number", ["minimum"] = 0,
                                    ["description"] = "Start time in seconds; give this or atMilliseconds, not both.",
                                },
                                ["atMilliseconds"] = new JsonObject
                                {
                                    ["type"] = "number", ["minimum"] = 0,
                                    ["description"] = "Start time in milliseconds, which is the natural unit for a beat sheet. "
                                        + "48 samples per millisecond at 48 kHz.",
                                },
                                ["durationSec"] = new JsonObject
                                {
                                    ["type"] = "number", ["minimum"] = 0, ["maximum"] = SfxSynthLibrary.MaxClipSeconds,
                                    ["description"] = "Event length; omit or 0 for the kind's default.",
                                },
                                ["gain"] = new JsonObject
                                {
                                    ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["default"] = 1,
                                    ["description"] = "This event alone, before the mix is limited.",
                                },
                                ["seed"] = new JsonObject
                                {
                                    ["type"] = "integer", ["default"] = SfxSynthLibrary.DefaultSeed,
                                    ["description"] = "This event's noise seed.",
                                },
                            },
                            ["required"] = new JsonArray("kind"),
                            ["additionalProperties"] = false,
                        },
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

    private static Task<JsonObject> CallSfxSynthAsync(JsonObject arguments) => Task.FromResult(RunSfxSynth(arguments));

    /// <summary>The tool body. Synthesis is CPU-bound and synchronous, so only the dispatcher's signature is async.</summary>
    private static JsonObject RunSfxSynth(JsonObject arguments)
    {
        string operation = ReadSfxString(arguments, "operation")
            ?? throw new ArgumentException("Pass operation: clip, timeline or list.");
        switch (operation.Trim().ToLowerInvariant())
        {
            case "list":
                return TextResult(ListSfxKinds().ToJsonString());
            case "clip":
                return TextResult(SynthesizeSfxClip(arguments).ToJsonString());
            case "timeline":
                return TextResult(SynthesizeSfxTimeline(arguments).ToJsonString());
            default:
                throw new ArgumentException($"'{operation}' is not an operation; use clip, timeline or list.");
        }
    }

    /// <summary>What the tool can render, so an agent can pick a kind before it writes anything.</summary>
    private static JsonObject ListSfxKinds()
    {
        var kinds = new JsonArray();
        foreach (var kind in Enum.GetValues<SfxKind>())
        {
            kinds.Add(new JsonObject
            {
                ["kind"] = SfxSynthLibrary.Name(kind),
                ["defaultDurationSeconds"] = SfxSynthLibrary.DefaultDurationSeconds(kind),
            });
        }
        return new JsonObject
        {
            ["tool"] = SfxSynthToolName,
            ["operation"] = "list",
            ["kinds"] = kinds,
            ["sampleRate"] = SfxSynthLibrary.DefaultSampleRate,
            ["defaultGain"] = SfxSynthLibrary.DefaultGain,
            ["defaultSeed"] = SfxSynthLibrary.DefaultSeed,
            ["channels"] = 2,
            ["bitsPerSample"] = 16,
            ["maxClipSeconds"] = SfxSynthLibrary.MaxClipSeconds,
            ["maxTrackSeconds"] = SfxSynthLibrary.MaxTimelineSeconds,
            ["maxEvents"] = SfxSynthLibrary.MaxTimelineEvents,
            ["note"] = "Same seed and length always render the same samples; overlapping events are soft limited with tanh.",
        };
    }

    private static JsonObject SynthesizeSfxClip(JsonObject arguments)
    {
        string outputPath = ReadSfxString(arguments, "outputPath")
            ?? throw new ArgumentException("Pass outputPath: the .wav file to write.");
        string kindText = ReadSfxString(arguments, "kind")
            ?? throw new ArgumentException("Pass kind: " + string.Join(", ",
                Enum.GetValues<SfxKind>().Select(SfxSynthLibrary.Name)) + ".");
        if (!SfxSynthLibrary.TryParseName(kindText, out var kind))
            throw new ArgumentException($"'{kindText}' is not a sound effect; use "
                + string.Join(", ", Enum.GetValues<SfxKind>().Select(SfxSynthLibrary.Name)) + ".");

        int sampleRate = ReadSfxInteger(arguments, "sampleRate", SfxSynthLibrary.DefaultSampleRate);
        double gain = ReadSfxNumber(arguments, "gain", SfxSynthLibrary.DefaultGain) ?? SfxSynthLibrary.DefaultGain;
        int seed = ReadSfxInteger(arguments, "seed", SfxSynthLibrary.DefaultSeed);
        double durationSec = ReadSfxNumber(arguments, "durationSec", SfxSynthLibrary.DefaultDurationSeconds(kind))
            ?? SfxSynthLibrary.DefaultDurationSeconds(kind);

        var stereoSamples = SfxSynthLibrary.SynthesizeClip(kind, durationSec, sampleRate, gain, seed);
        SfxSynthLibrary.WriteWav16BitStereo(outputPath, stereoSamples, sampleRate);
        var written = new FileInfo(Path.GetFullPath(outputPath));
        var (peak, rms) = Measure(stereoSamples);
        return new JsonObject
        {
            ["tool"] = SfxSynthToolName,
            ["operation"] = "clip",
            ["kind"] = SfxSynthLibrary.Name(kind),
            ["outputPath"] = written.FullName,
            ["sampleRate"] = sampleRate,
            ["channels"] = 2,
            ["bitsPerSample"] = 16,
            ["frames"] = stereoSamples.Length / 2,
            ["durationSeconds"] = Math.Round(stereoSamples.Length / 2.0 / sampleRate, 4),
            ["gain"] = Math.Round(gain, 4),
            ["seed"] = seed,
            ["peak"] = Math.Round((double)peak, 4),
            ["peakDbfs"] = Dbfs(peak),
            ["rmsDbfs"] = Dbfs(rms),
            ["fileSizeBytes"] = written.Length,
            ["note"] = "16-bit PCM RIFF/WAVE, interleaved stereo. No upload; the file replaces any earlier one at this path.",
        };
    }

    private static JsonObject SynthesizeSfxTimeline(JsonObject arguments)
    {
        string outputPath = ReadSfxString(arguments, "outputPath")
            ?? throw new ArgumentException("Pass outputPath: the .wav file to write.");
        if (arguments["events"] is not JsonArray eventNodes || eventNodes.Count == 0)
            throw new ArgumentException("Pass events: at least one { kind, atSeconds } cue for the track.");
        if (eventNodes.Count > SfxSynthLibrary.MaxTimelineEvents)
            throw new ArgumentException($"A track holds at most {SfxSynthLibrary.MaxTimelineEvents} events; "
                + $"{eventNodes.Count} were passed.");
        // A missing length is inferred from the cue sheet, so a caller who already knows where every hit
        // lands does not have to add up the tail themselves.
        double totalDurationSec = ReadSfxNumber(arguments, "totalDurationSec", null) ?? LongestSfxCue(eventNodes);
        int sampleRate = ReadSfxInteger(arguments, "sampleRate", SfxSynthLibrary.DefaultSampleRate);

        var events = new SfxEvent[eventNodes.Count];
        for (int i = 0; i < eventNodes.Count; i++)
            events[i] = ReadSfxEvent(eventNodes[i], i);

        var summary = SfxSynthLibrary.SynthesizeTimelineSfxTrack(outputPath, totalDurationSec, events, sampleRate);
        var written = new FileInfo(Path.GetFullPath(outputPath));
        double firstSeconds = events.Min(item => item.StartSeconds);
        double lastSeconds = events.Max(item => item.StartSeconds + item.EffectiveDurationSeconds);
        return new JsonObject
        {
            ["tool"] = SfxSynthToolName,
            ["operation"] = "timeline",
            ["outputPath"] = written.FullName,
            ["sampleRate"] = summary.SampleRate,
            ["channels"] = 2,
            ["bitsPerSample"] = 16,
            ["frames"] = summary.Frames,
            ["durationSeconds"] = Math.Round(summary.DurationSeconds, 4),
            ["events"] = events.Length,
            ["firstEventSeconds"] = Math.Round(firstSeconds, 3),
            ["lastEventEndSeconds"] = Math.Round(lastSeconds, 3),
            ["peak"] = Math.Round(summary.Peak, 4),
            ["peakDbfs"] = Dbfs(summary.Peak),
            ["rmsDbfs"] = Dbfs(summary.Rms),
            ["fileSizeBytes"] = written.Length,
            ["limiter"] = "tanh",
            ["note"] = "Overlaps are summed and soft limited with tanh, so the mix stays below full scale. "
                + "An event past the end is cut at the end of the track. Same events and seeds re-render byte for byte.",
        };
    }

    /// <summary>The cue a caller forgot to bound: the furthest event end, so a short sheet still writes a whole track.</summary>
    private static double LongestSfxCue(JsonArray eventNodes)
    {
        double end = 0;
        foreach (var node in eventNodes)
        {
            if (node is not JsonObject cue) continue;
            if (!SfxSynthLibrary.TryParseName(ReadSfxString(cue, "kind"), out var kind)) continue;
            double start = CueStartSeconds(cue) ?? 0;
            double duration = ReadSfxNumber(cue, "durationSec", 0) ?? 0;
            if (!double.IsFinite(duration) || duration <= 0) duration = SfxSynthLibrary.DefaultDurationSeconds(kind);
            end = Math.Max(end, start + duration);
        }
        return Math.Min(Math.Max(end, SfxSynthLibrary.MinClipSeconds), SfxSynthLibrary.MaxTimelineSeconds);
    }

    private static SfxEvent ReadSfxEvent(JsonNode? node, int index)
    {
        if (node is not JsonObject cue)
            throw new ArgumentException($"events[{index}] must be an object like {{\"kind\":\"metallicImpact\",\"atSeconds\":1.5}}.");
        string kindText = ReadSfxString(cue, "kind")
            ?? throw new ArgumentException($"events[{index}].kind is required.");
        if (!SfxSynthLibrary.TryParseName(kindText, out var kind))
            throw new ArgumentException($"events[{index}].kind '{kindText}' is not a sound effect; use "
                + string.Join(", ", Enum.GetValues<SfxKind>().Select(SfxSynthLibrary.Name)) + ".");
        double startSeconds = CueStartSeconds(cue)
            ?? throw new ArgumentException($"events[{index}] needs atSeconds or atMilliseconds.");
        double durationSec = ReadSfxNumber(cue, "durationSec", 0) ?? 0;
        double gain = ReadSfxNumber(cue, "gain", 1) ?? 1;
        int seed = ReadSfxInteger(cue, "seed", SfxSynthLibrary.DefaultSeed);
        return new SfxEvent(startSeconds, kind, durationSec, gain, seed);
    }

    /// <summary>Exactly one of the two time spellings; both would be ambiguous and neither is missing.</summary>
    private static double? CueStartSeconds(JsonObject cue)
    {
        bool hasSeconds = cue.ContainsKey("atSeconds");
        bool hasMilliseconds = cue.ContainsKey("atMilliseconds");
        if (hasSeconds && hasMilliseconds)
            throw new ArgumentException("Give atSeconds or atMilliseconds, not both.");
        if (hasSeconds) return ReadSfxNumber(cue, "atSeconds", 0) ?? 0;
        if (hasMilliseconds) return (ReadSfxNumber(cue, "atMilliseconds", 0) ?? 0) / 1000.0;
        return null;
    }

    /// <summary>Peak and RMS of interleaved stereo, which is what the reply reports instead of the request.</summary>
    private static (float Peak, double Rms) Measure(ReadOnlySpan<float> stereoSamples)
    {
        double peak = 0, sumSquares = 0;
        foreach (var sample in stereoSamples)
        {
            if (!float.IsFinite(sample)) continue;
            double magnitude = Math.Abs(sample);
            peak = Math.Max(peak, magnitude);
            sumSquares += magnitude * magnitude;
        }
        return ((float)peak, stereoSamples.Length > 0 ? Math.Sqrt(sumSquares / stereoSamples.Length) : 0);
    }

    private static double Dbfs(double amplitude) =>
        amplitude > 0 ? Math.Round(20 * Math.Log10(Math.Min(amplitude, 1.0)), 2) : -120;

    private static string? ReadSfxString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static double? ReadSfxNumber(JsonObject arguments, string name, double? fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number)) return number;
        throw new ArgumentException($"'{name}' must be a number.");
    }

    private static int ReadSfxInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 48000.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && Math.Abs(number - Math.Round(number)) < 1e-9) return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }
}
