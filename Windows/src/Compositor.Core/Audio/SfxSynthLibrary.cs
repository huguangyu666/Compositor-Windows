using System.Buffers.Binary;

namespace Compositor.Core;

/// <summary>The five cinematic and anime-grade sound effects <see cref="SfxSynthLibrary"/> can render.</summary>
public enum SfxKind
{
    /// <summary>
    /// A movie-trailer sub-bass boom: the pitch collapses from 64 Hz to 27 Hz in about 150 ms while a
    /// saturated fundamental, a 200 Hz thump and a short foley click stack on top of it. The hit you
    /// feel in the chest before the picture cuts.
    /// </summary>
    SubBassDrop,

    /// <summary>
    /// A high-speed whip pan: band-passed noise whose center sweeps up to roughly 2.7 kHz and falls
    /// back, panned across the stereo field while a slow noise flutter crowds the pass. The sound of
    /// a snap zoom or a fast camera whip.
    /// </summary>
    WhipWhoosh,

    /// <summary>
    /// A charge-and-fire energy weapon: a rising whine with a resonant tracking filter, then a hard
    /// downward chirp with a sub thump and a crackle tail. Charge, discharge and recoil in one clip.
    /// </summary>
    LaserBlast,

    /// <summary>
    /// Digital corruption: 12–50 ms segments of crushed saw buzz, sample-held noise, ring modulation,
    /// data chirps and short gaps, hard panned in turn, over a power-line hum. The sound of a signal
    /// fighting the cable.
    /// </summary>
    GlitchBurst,

    /// <summary>
    /// A struck metal hit: seven inharmonic partials of a bar or blade, each with its own decay and
    /// place in the image, a bright strike transient and a low body thump.
    /// </summary>
    MetallicImpact,
}

/// <summary>
/// One sound effect placed on a timeline. <paramref name="StartSeconds"/> is resolved to the nearest
/// sample at the track's own rate, so a start written as <c>0.25</c> lands on sample 12,000 at 48 kHz
/// — one millisecond of timeline is 48 samples.
/// <para>
/// A non-positive or non-finite <see cref="DurationSeconds"/> means the kind's own default length
/// (<see cref="SfxSynthLibrary.DefaultDurationSeconds"/>), so the common case is one line:
/// <c>new SfxEvent(1.25, SfxKind.SubBassDrop)</c>. <paramref name="Gain"/> scales this event alone and
/// <paramref name="Seed"/> picks its noise; the same seed always reproduces the same event.
/// </para>
/// </summary>
public readonly record struct SfxEvent(
    double StartSeconds,
    SfxKind Kind,
    double DurationSeconds = 0,
    double Gain = 1,
    int Seed = SfxSynthLibrary.DefaultSeed)
{
    /// <summary>The length this event actually renders, after the kind default fills in a missing one.</summary>
    public double EffectiveDurationSeconds => double.IsFinite(DurationSeconds) && DurationSeconds > 0
        ? DurationSeconds
        : SfxSynthLibrary.DefaultDurationSeconds(Kind);

    /// <summary>The same event written in milliseconds from the top of the track.</summary>
    public static SfxEvent AtMilliseconds(double startMilliseconds, SfxKind kind, double durationSeconds = 0,
        double gain = 1, int seed = SfxSynthLibrary.DefaultSeed) =>
        new(startMilliseconds / 1000.0, kind, durationSeconds, gain, seed);
}

/// <summary>What <see cref="SfxSynthLibrary.SynthesizeTimelineSfxTrack"/> wrote, measured on the samples that landed in the file.</summary>
public readonly record struct SfxTrackSummary(int SampleRate, int Frames, double Peak, double Rms, long FileSizeBytes)
{
    /// <summary>Length of the written track in seconds.</summary>
    public double DurationSeconds => SampleRate > 0 ? Frames / (double)SampleRate : 0;
}

/// <summary>
/// Native, dependency-free procedural sound design for movie and AMV edits: five high-energy effects
/// synthesized sample by sample, a 48 kHz 16-bit stereo RIFF/WAVE writer, and a whole-track mixer that
/// places events at millisecond-accurate times and soft limits the sum.
/// <para>
/// Every effect is built the way a sound designer would build it from a tone generator and a filter: a
/// pitched body with a shaped envelope, filtered noise for air and impact, saturation for weight on
/// small speakers, and a stereo image that either stays mono (the sub-bass drop, where stereo bass only
/// loses energy in a mono fold-down) or moves (the whip pan, the metal shimmer). Nothing samples a
/// commercial library, so an edit can be scored without a license question, and nothing touches the
/// network or a third-party package.
/// </para>
/// <para>
/// Sound is deterministic. Noise comes from a seeded SplitMix64 generator instead of
/// <see cref="System.Random"/>, so the same seed and the same call order reproduce exactly the same
/// samples on every machine and every run — a re-rendered edit does not drift, and a test can compare
/// bytes.
/// </para>
/// <para>
/// <see cref="SynthesizeClip"/> returns interleaved stereo floats in <c>[-1, 1]</c> with the requested
/// gain as the true peak: the raw synthesis is peak normalized, curved through <c>tanh</c> so the
/// loudest transients round off instead of arriving as a hard corner, and scaled to <c>gain</c>.
/// <see cref="WriteWav16BitStereo"/> stores that as 16-bit PCM with a canonical 44-byte header and
/// replaces the destination atomically. <see cref="SynthesizeTimelineSfxTrack"/> mixes any number of
/// events into one track and passes the sum through <c>Math.Tanh</c>, so overlapping hits grow louder
/// and thicken but can never reach full scale and never clip.
/// </para>
/// </summary>
public static class SfxSynthLibrary
{
    /// <summary>The rate the console-ready track is written at.</summary>
    public const int DefaultSampleRate = 48_000;

    /// <summary>The peak a clip is normalized to when a caller does not ask for another.</summary>
    public const double DefaultGain = .85;

    /// <summary>The seed every entry point starts from, so an effect is reproducible until told otherwise.</summary>
    public const int DefaultSeed = 42;

    /// <summary>Lowest sample rate a clip is synthesized at.</summary>
    public const int MinSampleRate = 8_000;

    /// <summary>Highest sample rate a clip is synthesized at.</summary>
    public const int MaxSampleRate = 192_000;

    /// <summary>Shortest single effect, which keeps every envelope measurable.</summary>
    public const double MinClipSeconds = .01;

    /// <summary>Longest single effect; a single hit that outlasts this belongs on a timeline instead.</summary>
    public const double MaxClipSeconds = 30;

    /// <summary>Longest whole track, which is far past any AMV cue sheet this tool is for.</summary>
    public const double MaxTimelineSeconds = 300;

    /// <summary>Most events one timeline may hold.</summary>
    public const int MaxTimelineEvents = 512;

    /// <summary>Bytes of the canonical RIFF/WAVE header this writer always emits.</summary>
    public const int WavHeaderBytes = 44;

    /// <summary>The name the MCP tool and the reply use for a kind: camelCase, matching the sibling tool enums.</summary>
    public static string Name(SfxKind kind) => kind switch
    {
        SfxKind.SubBassDrop => "subBassDrop",
        SfxKind.WhipWhoosh => "whipWhoosh",
        SfxKind.LaserBlast => "laserBlast",
        SfxKind.GlitchBurst => "glitchBurst",
        SfxKind.MetallicImpact => "metallicImpact",
        _ => kind.ToString(),
    };

    /// <summary>
    /// Reads a kind back from its tool name or its enum spelling. Only an exact name is accepted:
    /// <see cref="Enum.TryParse(string?, out SfxKind)"/> would also take a comma-separated list or a
    /// bare number, which is a mistake worth reporting instead of quietly rendering something.
    /// </summary>
    public static bool TryParseName(string? name, out SfxKind kind)
    {
        string? trimmed = name?.Trim();
        foreach (var candidate in Enum.GetValues<SfxKind>())
        {
            if (string.Equals(Name(candidate), trimmed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.ToString(), trimmed, StringComparison.OrdinalIgnoreCase))
            {
                kind = candidate;
                return true;
            }
        }
        kind = default;
        return false;
    }

    /// <summary>The length a kind renders when the caller does not name one.</summary>
    public static double DefaultDurationSeconds(SfxKind kind) => kind switch
    {
        SfxKind.SubBassDrop => 1.4,
        SfxKind.WhipWhoosh => .75,
        SfxKind.LaserBlast => 1.0,
        SfxKind.GlitchBurst => .65,
        SfxKind.MetallicImpact => 1.1,
        _ => 1.0,
    };

    /// <summary>
    /// Synthesizes one effect as interleaved stereo samples: left, right, left, right. The array holds
    /// <c>round(durationSec * sampleRate) * 2</c> samples and its true peak is exactly <paramref name="gain"/>.
    /// </summary>
    /// <param name="kind">Which effect to render.</param>
    /// <param name="durationSec">Length in seconds, <see cref="MinClipSeconds"/> through <see cref="MaxClipSeconds"/>.</param>
    /// <param name="sampleRate">Samples per second per channel, 8,000 through 192,000.</param>
    /// <param name="gain">Peak the clip is normalized to; 0.85 leaves the console headroom.</param>
    /// <param name="seed">Noise seed. The same seed reproduces the same clip exactly.</param>
    public static float[] SynthesizeClip(SfxKind kind, double durationSec, int sampleRate = DefaultSampleRate,
        double gain = DefaultGain, int seed = DefaultSeed)
    {
        ValidateSampleRate(sampleRate);
        ValidateClipDuration(durationSec, nameof(durationSec));
        ValidateGain(gain);

        int frames = FrameCount(durationSec, sampleRate);
        var stereoSamples = new float[frames * 2];
        switch (kind)
        {
            case SfxKind.SubBassDrop:
                RenderSubBassDrop(stereoSamples, frames, sampleRate, seed);
                break;
            case SfxKind.WhipWhoosh:
                RenderWhipWhoosh(stereoSamples, frames, sampleRate, seed);
                break;
            case SfxKind.LaserBlast:
                RenderLaserBlast(stereoSamples, frames, sampleRate, seed);
                break;
            case SfxKind.GlitchBurst:
                RenderGlitchBurst(stereoSamples, frames, sampleRate, seed);
                break;
            case SfxKind.MetallicImpact:
                RenderMetallicImpact(stereoSamples, frames, sampleRate, seed);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown sound effect kind.");
        }
        FinishClip(stereoSamples, sampleRate, gain);
        return stereoSamples;
    }

    /// <summary>
    /// Writes interleaved stereo floats as 16-bit PCM RIFF/WAVE — the layout an editor, a phone and
    /// ffmpeg all read without a decoder. Samples are clamped to full scale and rounded away from zero;
    /// a non-finite sample becomes silence. The folder is created, and the file appears at
    /// <paramref name="outputPath"/> in one move, so an interrupted write never leaves half a track
    /// where a mixer is already looking.
    /// </summary>
    public static void WriteWav16BitStereo(string outputPath, ReadOnlySpan<float> stereoSamples,
        int sampleRate = DefaultSampleRate)
    {
        ValidateOutputPath(outputPath);
        ValidateSampleRate(sampleRate);
        if (stereoSamples.Length % 2 != 0)
            throw new ArgumentException("Interleaved stereo needs a whole number of left/right pairs; "
                + $"{stereoSamples.Length} samples is odd.", nameof(stereoSamples));

        string destination = Path.GetFullPath(outputPath);
        string folder = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException($"'{outputPath}' has no folder.", nameof(outputPath));
        Directory.CreateDirectory(folder);
        string partial = PartialPath(destination);
        try
        {
            using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                WriteRiffHeader(stream, sampleRate, stereoSamples.Length / 2);
                Span<byte> buffer = stackalloc byte[2_048];
                WritePcm16(stream, stereoSamples, buffer);
                stream.Flush();
            }
            File.Move(partial, destination, overwrite: true);
        }
        catch
        {
            Discard(partial);
            throw;
        }
    }

    /// <summary>
    /// Mixes a list of events into one 16-bit stereo WAV and returns what the file contains. Each event
    /// starts on the sample nearest its millisecond time, keeps its own seed and gain, and overlaps are
    /// summed and then soft limited with <c>Math.Tanh</c>: two simultaneous booms are audibly heavier
    /// than one, but the sum stays below full scale and never clips into a square wave. An event that
    /// runs past the end of the track is cut at the end instead of growing the file, and the last 5 ms
    /// fade to silence so a cut cue does not click.
    /// </summary>
    /// <param name="outputWavPath">Destination .wav file; an existing file is replaced in one move.</param>
    /// <param name="totalDurationSec">Track length in seconds, at most <see cref="MaxTimelineSeconds"/>.</param>
    /// <param name="events">Events in any order; each may overlap any other.</param>
    /// <param name="sampleRate">Samples per second per channel, 8,000 through 192,000.</param>
    public static SfxTrackSummary SynthesizeTimelineSfxTrack(string outputWavPath, double totalDurationSec,
        IReadOnlyList<SfxEvent> events, int sampleRate = DefaultSampleRate)
    {
        ValidateOutputPath(outputWavPath);
        ValidateSampleRate(sampleRate);
        ArgumentNullException.ThrowIfNull(events);
        if (!double.IsFinite(totalDurationSec) || totalDurationSec < MinClipSeconds || totalDurationSec > MaxTimelineSeconds)
            throw new ArgumentOutOfRangeException(nameof(totalDurationSec), totalDurationSec,
                $"A track must last {MinClipSeconds:0.###}–{MaxTimelineSeconds:0.###} seconds.");
        if (events.Count > MaxTimelineEvents)
            throw new ArgumentOutOfRangeException(nameof(events), events.Count,
                $"A track holds at most {MaxTimelineEvents} events.");

        int totalFrames = FrameCount(totalDurationSec, sampleRate);
        var schedule = new ScheduledEvent[events.Count];
        for (int i = 0; i < events.Count; i++)
        {
            var item = events[i];
            if (!double.IsFinite(item.StartSeconds) || item.StartSeconds < 0)
                throw new ArgumentOutOfRangeException(nameof(events), item.StartSeconds,
                    $"Event {i} must start at or after zero.");
            if (item.StartSeconds >= totalDurationSec)
                throw new ArgumentOutOfRangeException(nameof(events), item.StartSeconds,
                    $"Event {i} starts at {item.StartSeconds:0.###} s, past the end of a {totalDurationSec:0.###} s track.");
            double duration = item.EffectiveDurationSeconds;
            ValidateClipDuration(duration, nameof(events));
            ValidateGain(item.Gain);
            // One millisecond is 48 samples at 48 kHz; rounding the start is what makes the placement
            // sample accurate instead of block accurate.
            schedule[i] = new ScheduledEvent(
                (int)Math.Round(item.StartSeconds * sampleRate, MidpointRounding.AwayFromZero),
                FrameCount(duration, sampleRate), item.Kind, duration, item.Gain, item.Seed);
        }

        string destination = Path.GetFullPath(outputWavPath);
        string folder = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException($"'{outputWavPath}' has no folder.", nameof(outputWavPath));
        Directory.CreateDirectory(folder);
        string partial = PartialPath(destination);

        // One second of the mix lives in memory at a time. An event that spans two blocks is
        // re-synthesized for the second one, which costs a few milliseconds and keeps peak memory at
        // one block plus one clip instead of the whole track.
        int blockFrames = Math.Min(totalFrames, sampleRate);
        int tailFrames = Math.Min(totalFrames, Math.Max(1, (int)Math.Round(.005 * sampleRate)));
        var mix = new float[blockFrames * 2];
        var pcm = new byte[blockFrames * 4];
        double peak = 0;
        double sumSquares = 0;
        long writtenSamples = 0;
        try
        {
            using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                WriteRiffHeader(stream, sampleRate, totalFrames);
                for (int blockStart = 0; blockStart < totalFrames; blockStart += blockFrames)
                {
                    int count = Math.Min(blockFrames, totalFrames - blockStart);
                    Array.Clear(mix, 0, count * 2);
                    foreach (var scheduled in schedule)
                    {
                        int overlapStart = Math.Max(blockStart, scheduled.StartFrame);
                        int overlapEnd = Math.Min(blockStart + count, scheduled.StartFrame + scheduled.FrameCount);
                        if (overlapEnd <= overlapStart) continue;
                        var clip = SynthesizeClip(scheduled.Kind, scheduled.DurationSeconds, sampleRate,
                            scheduled.Gain, scheduled.Seed);
                        for (int frame = overlapStart; frame < overlapEnd; frame++)
                        {
                            int source = (frame - scheduled.StartFrame) * 2;
                            int target = (frame - blockStart) * 2;
                            mix[target] += clip[source];
                            mix[target + 1] += clip[source + 1];
                        }
                    }

                    for (int frame = 0; frame < count; frame++)
                    {
                        int globalFrame = blockStart + frame;
                        // A track that is cut mid-sound still has to end on silence: the last 5 ms are
                        // faded so an imported cue does not click on its final frame.
                        double tail = globalFrame >= totalFrames - tailFrames
                            ? .5 + .5 * Math.Cos(Math.PI * (globalFrame - (totalFrames - tailFrames) + 1) / tailFrames)
                            : 1;
                        for (int channel = 0; channel < 2; channel++)
                        {
                            // The limiter is the safety net: it only bends what would have clipped.
                            double limited = Math.Tanh(mix[frame * 2 + channel]) * tail;
                            if (!double.IsFinite(limited)) limited = 0;
                            peak = Math.Max(peak, Math.Abs(limited));
                            sumSquares += limited * limited;
                            writtenSamples++;
                            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan((frame * 2 + channel) * 2, 2), ToPcm16(limited));
                        }
                    }
                    stream.Write(pcm.AsSpan(0, count * 4));
                }
                stream.Flush();
            }
            File.Move(partial, destination, overwrite: true);
        }
        catch
        {
            Discard(partial);
            throw;
        }

        double rms = writtenSamples > 0 ? Math.Sqrt(sumSquares / writtenSamples) : 0;
        return new SfxTrackSummary(sampleRate, totalFrames, peak, rms, WavHeaderBytes + (long)totalFrames * 4);
    }

    // ---- Envelopes and shared helpers ----

    private const double TwoPi = Math.PI * 2;

    /// <summary>Frames a duration resolves to, never fewer than two so every envelope is measurable.</summary>
    private static int FrameCount(double seconds, int sampleRate) =>
        Math.Max(2, (int)Math.Round(seconds * sampleRate, MidpointRounding.AwayFromZero));

    private static double SmoothStep(double value)
    {
        double t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>A raised-cosine fade from silence to unity, used at the head of every envelope.</summary>
    private static double AttackRamp(double seconds, double attackSeconds) =>
        attackSeconds <= 0 ? 1 : SmoothStep(seconds / attackSeconds);

    /// <summary>
    /// The shared tail: a DC blocker (a noise-only effect can carry an offset the WAV should not have),
    /// a 4 ms raised-cosine fade so the file never ends on a corner, then peak normalization to
    /// <paramref name="gain"/>. The <c>tanh</c> curve rounds the loudest transients instead of
    /// clipping them flat and leaves quiet material essentially untouched.
    /// </summary>
    private static void FinishClip(float[] stereoSamples, int sampleRate, double gain)
    {
        var left = new DcBlocker();
        var right = new DcBlocker();
        for (int i = 0; i < stereoSamples.Length; i += 2)
        {
            stereoSamples[i] = (float)left.Process(Finite(stereoSamples[i]));
            stereoSamples[i + 1] = (float)right.Process(Finite(stereoSamples[i + 1]));
        }

        int frames = stereoSamples.Length / 2;
        int fadeFrames = Math.Min(frames, Math.Max(1, (int)Math.Round(.004 * sampleRate)));
        for (int i = 0; i < fadeFrames; i++)
        {
            double fade = .5 + .5 * Math.Cos(Math.PI * (i + 1) / fadeFrames);
            int frame = frames - fadeFrames + i;
            stereoSamples[frame * 2] = (float)(stereoSamples[frame * 2] * fade);
            stereoSamples[frame * 2 + 1] = (float)(stereoSamples[frame * 2 + 1] * fade);
        }

        double peak = 0;
        foreach (var sample in stereoSamples) peak = Math.Max(peak, Math.Abs(Finite(sample)));
        if (peak <= 1e-12)
        {
            Array.Clear(stereoSamples);
            return;
        }

        double scale = 1 / peak;
        double curvature = Math.Tanh(SoftClipDrive);
        for (int i = 0; i < stereoSamples.Length; i++)
            stereoSamples[i] = (float)(Math.Tanh(SoftClipDrive * Finite(stereoSamples[i]) * scale) / curvature * gain);
    }

    /// <summary>How hard the clip curve bends before normalization; 1.35 is audible weight, not distortion.</summary>
    private const double SoftClipDrive = 1.35;

    private static double Finite(double value) => double.IsFinite(value) ? value : 0;

    /// <summary>Equal-power pan: a source in the center keeps its level, and the energy stays constant as it moves.</summary>
    private static (double Left, double Right) Pan(double position)
    {
        double angle = Math.Clamp(position, 0, 1) * Math.PI / 2;
        return (Math.Cos(angle) * Math.Sqrt(2), Math.Sin(angle) * Math.Sqrt(2));
    }

    private static void ValidateSampleRate(int sampleRate)
    {
        if (sampleRate is < MinSampleRate or > MaxSampleRate)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate,
                $"A sample rate must be {MinSampleRate}–{MaxSampleRate} Hz.");
    }

    private static void ValidateClipDuration(double durationSec, string parameterName)
    {
        if (!double.IsFinite(durationSec) || durationSec < MinClipSeconds || durationSec > MaxClipSeconds)
            throw new ArgumentOutOfRangeException(parameterName, durationSec,
                $"A clip must last {MinClipSeconds:0.###}–{MaxClipSeconds:0.###} seconds.");
    }

    private static void ValidateGain(double gain)
    {
        if (!double.IsFinite(gain) || gain < 0 || gain > 1)
            throw new ArgumentOutOfRangeException(nameof(gain), gain, "Gain must be 0–1: a WAV sample cannot pass full scale.");
    }

    private static void ValidateOutputPath(string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("An output path is required.", nameof(outputPath));
    }

    private static string PartialPath(string destination) =>
        Path.Combine(Path.GetDirectoryName(destination) ?? ".", $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.part");

    private static void Discard(string partial)
    {
        try
        {
            if (File.Exists(partial)) File.Delete(partial);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The real failure is already on its way out; a leftover partial file must not replace it.
        }
    }

    // ---- Deterministic noise ----

    /// <summary>
    /// SplitMix64 behind a seed. <see cref="System.Random"/> documents no stable sequence across
    /// runtime versions, and a re-render that quietly drifts would make every test and every saved
    /// cue unusable as a reference.
    /// </summary>
    private struct Noise
    {
        private ulong state;

        public Noise(int seed) => state = unchecked((ulong)seed * 0x9E3779B97F4A7C15UL) ^ 0xD1B54A32D192ED03UL;

        private ulong Next()
        {
            ulong z = state += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        /// <summary>Uniform in [0, 1).</summary>
        public double Unipolar() => (Next() >> 11) * (1.0 / 9007199254740992.0);

        /// <summary>Uniform in [-1, 1).</summary>
        public double Bipolar() => Unipolar() * 2 - 1;
    }

    // ---- Filters ----

    /// <summary>A one-pole low pass; its complement is the high pass every "air" layer is made of.</summary>
    private struct OnePole
    {
        private readonly double a;
        private double y;

        public OnePole(double sampleRate, double cutoffHz)
        {
            a = 1 - Math.Exp(-TwoPi * Math.Clamp(cutoffHz, 1, sampleRate * .45) / sampleRate);
            y = 0;
        }

        public double LowPass(double input)
        {
            y += a * (input - y);
            return y;
        }

        public double HighPass(double input) => input - LowPass(input);
    }

    /// <summary>
    /// Topology-preserving state variable filter (Zavalishin). The cheaper Chamberlin form breaks down
    /// when its cutoff is swept at audio rate, which is exactly what the whoosh and the laser do; this
    /// form stays stable and keeps its gain while a cutoff moves every sample.
    /// </summary>
    private struct StateVariableFilter
    {
        private double g, k, a1, a2, a3, ic1, ic2;

        public StateVariableFilter(double sampleRate, double cutoffHz, double q)
        {
            g = k = a1 = a2 = a3 = ic1 = ic2 = 0;
            SetCutoff(sampleRate, cutoffHz, q);
        }

        public void SetCutoff(double sampleRate, double cutoffHz, double q)
        {
            g = Math.Tan(Math.PI * Math.Clamp(cutoffHz, 20, sampleRate * .45) / sampleRate);
            k = 1 / Math.Clamp(q, .15, 20);
            a1 = 1 / (1 + g * (g + k));
            a2 = g * a1;
            a3 = g * a2;
        }

        public (double Low, double Band, double High) Process(double input)
        {
            double v3 = input - ic2;
            double v1 = a1 * ic1 + a2 * v3;
            double v2 = ic2 + a2 * ic1 + a3 * v3;
            ic1 = 2 * v1 - ic1;
            ic2 = 2 * v2 - ic2;
            return (v2, v1, input - k * v1 - v2);
        }
    }

    /// <summary>Removes DC with a ~4 Hz corner: low enough to leave a 27 Hz sub alone, high enough to clean a noise bed.</summary>
    private struct DcBlocker
    {
        private double previousInput, previousOutput;

        public double Process(double input)
        {
            double output = input - previousInput + .9995 * previousOutput;
            previousInput = input;
            previousOutput = output;
            return output;
        }
    }

    // ---- Sub-bass drop ----

    private static void RenderSubBassDrop(float[] stereoSamples, int frames, double sampleRate, int seed)
    {
        double dt = 1 / (double)sampleRate;
        var noiseLeft = new Noise(unchecked(seed * 73_421 + 1));
        var noiseRight = new Noise(unchecked(seed * 73_421 + 2));
        var thumpLeft = new OnePole(sampleRate, 210);
        var thumpRight = new OnePole(sampleRate, 210);
        var rumbleLeft = new OnePole(sampleRate, 85);
        var rumbleRight = new OnePole(sampleRate, 85);
        var clickLeft = new OnePole(sampleRate, 2_400);
        var clickRight = new OnePole(sampleRate, 2_400);
        double phase = 0;
        for (int i = 0; i < frames; i++)
        {
            double t = i * dt;
            // The drop itself: 64 Hz collapses to 27 Hz in about 150 ms and stays there. The integral
            // of the instantaneous frequency is what keeps the phase continuous through the glide.
            double frequency = 27 + 37 * Math.Exp(-t / .15);
            phase += TwoPi * frequency * dt;
            double body = AttackRamp(t, .005) * Math.Exp(-t / .45);
            double fundamental = (Math.Sin(phase) + .22 * Math.Sin(2 * phase) + .09 * Math.Sin(3 * phase)) * body;
            // Saturation lives inside the sound as well as in the limiter: the harmonics are what make a
            // 27 Hz boom audible on a laptop speaker that cannot reproduce 27 Hz at all.
            double saturated = Math.Tanh(1.8 * fundamental);

            double thumpEnvelope = Math.Exp(-t / .075);
            double rumbleEnvelope = Math.Exp(-t / .6);
            double clickEnvelope = Math.Exp(-t / .0045);
            double thumpLow = thumpLeft.LowPass(noiseLeft.Bipolar()) * thumpEnvelope;
            double thumpHigh = thumpRight.LowPass(noiseRight.Bipolar()) * thumpEnvelope;
            // The rumble stays mono: a stereo sub bass cancels in a fold-down and loses half its weight.
            double rumble = .5 * (rumbleLeft.LowPass(noiseLeft.Bipolar()) + rumbleRight.LowPass(noiseRight.Bipolar()))
                * rumbleEnvelope;
            // A short filtered click is the foley attack: without it the boom arrives as a hump instead of a hit.
            double clickLow = clickLeft.HighPass(noiseLeft.Bipolar()) * clickEnvelope * .55;
            double clickHigh = clickRight.HighPass(noiseRight.Bipolar()) * clickEnvelope * .55;

            stereoSamples[i * 2] = (float)(saturated + .5 * thumpLow + .28 * rumble + clickLow);
            stereoSamples[i * 2 + 1] = (float)(saturated + .5 * thumpHigh + .28 * rumble + clickHigh);
        }
    }

    // ---- Whip whoosh ----

    private static void RenderWhipWhoosh(float[] stereoSamples, int frames, double sampleRate, int seed)
    {
        double dt = 1 / (double)sampleRate;
        var noiseLeft = new Noise(unchecked(seed * 51_817 + 3));
        var noiseRight = new Noise(unchecked(seed * 51_817 + 4));
        var flutterNoise = new Noise(unchecked(seed * 51_817 + 5));
        var bandLeft = new StateVariableFilter(sampleRate, 300, 1.1);
        var bandRight = new StateVariableFilter(sampleRate, 300, 1.1);
        var airLeft = new OnePole(sampleRate, 3_200);
        var airRight = new OnePole(sampleRate, 3_200);
        var bodyLeft = new OnePole(sampleRate, 420);
        var bodyRight = new OnePole(sampleRate, 420);
        var flutter = new OnePole(sampleRate, 26);
        double last = Math.Max(1, frames - 1);
        for (int i = 0; i < frames; i++)
        {
            double u = i / last;
            // The pass happens at 55% of the clip: a slow crowd of air, a hard peak, then a quick fall.
            double rise = Math.Clamp(u / .55, 0, 1);
            double fall = Math.Clamp((1 - u) / .45, 0, 1);
            double hump = u < .55 ? Math.Pow(rise, 1.8) : Math.Pow(fall, 2.6);
            double envelope = Math.Pow(hump, 1.15);

            double cutoff = 250 + 2_450 * Math.Pow(hump, .8);
            double q = .9 + 1.4 * hump;
            bandLeft.SetCutoff(sampleRate, cutoff, q);
            bandRight.SetCutoff(sampleRate, cutoff, q);

            // Turbulence: a 26 Hz noise bed squashes the whole whoosh, which is what separates a whip
            // from a smooth sweep of the same bandwidth.
            double turbulence = Math.Clamp(flutter.LowPass(flutterNoise.Bipolar()) * 24, -.45, .45);
            double flutterGain = 1 + turbulence;

            double whiteLeft = noiseLeft.Bipolar();
            double whiteRight = noiseRight.Bipolar();
            // The air sits on top only while the whip is actually fast, and the body only where the
            // pass has not taken over yet; without that the constant hiss masks the sweep entirely.
            double airMix = .06 * hump * hump;
            double bodyMix = .38 * (1 - hump);
            double left = bandLeft.Process(whiteLeft).Band * .95
                + airLeft.HighPass(whiteLeft) * airMix
                + bodyLeft.LowPass(whiteLeft) * bodyMix;
            double right = bandRight.Process(whiteRight).Band * .95
                + airRight.HighPass(whiteRight) * airMix
                + bodyRight.LowPass(whiteRight) * bodyMix;

            // The whip travels the whole image: it approaches on the left, passes the center where the
            // envelope peaks and leaves on the right. Equal power keeps the level steady as it moves.
            var (leftGain, rightGain) = Pan(.18 + .64 * u);
            double amplitude = envelope * flutterGain;
            stereoSamples[i * 2] = (float)(left * amplitude * leftGain);
            stereoSamples[i * 2 + 1] = (float)(right * amplitude * rightGain);
        }
    }

    // ---- Laser blast ----

    private static void RenderLaserBlast(float[] stereoSamples, int frames, double sampleRate, int seed)
    {
        double dt = 1 / (double)sampleRate;
        double chargeEnd = Math.Max(.02, frames * dt * .38);
        var chargeNoiseLeft = new Noise(unchecked(seed * 91_193 + 6));
        var chargeNoiseRight = new Noise(unchecked(seed * 91_193 + 7));
        var crackleLeft = new Noise(unchecked(seed * 91_193 + 8));
        var crackleRight = new Noise(unchecked(seed * 91_193 + 9));
        var chargeBandLeft = new StateVariableFilter(sampleRate, 400, 5);
        var chargeBandRight = new StateVariableFilter(sampleRate, 400, 5);
        var crackleBandLeft = new StateVariableFilter(sampleRate, 5_200, 1.4);
        var crackleBandRight = new StateVariableFilter(sampleRate, 5_200, 1.4);
        double chargePhase = 0, blastPhaseLeft = 0, blastPhaseRight = 0;
        for (int i = 0; i < frames; i++)
        {
            double t = i * dt;
            double left = 0, right = 0;
            if (t < chargeEnd)
            {
                // Charge: a capacitor winding up. The pitch climbs and a resonant whine tracks it while
                // the level swells from silence, and the last 8 ms cross-fade into the discharge.
                double progress = t / chargeEnd;
                double frequency = 280 + 980 * Math.Pow(progress, 1.7);
                frequency *= 1 + .006 * Math.Sin(TwoPi * 6.5 * t);
                chargePhase += TwoPi * frequency * dt;
                double tone = Math.Sin(chargePhase) + .3 * Math.Sin(2 * chargePhase) + .12 * Math.Sin(3 * chargePhase);
                double envelope = .45 * Math.Pow(progress, 2.2) * AttackRamp(t, .01);
                envelope *= 1 - SmoothStep((t - (chargeEnd - .008)) / .008);
                chargeBandLeft.SetCutoff(sampleRate, frequency * 1.6, 5);
                chargeBandRight.SetCutoff(sampleRate, frequency * 1.6, 5);
                double whineLeft = chargeBandLeft.Process(chargeNoiseLeft.Bipolar()).Band * 1.6;
                double whineRight = chargeBandRight.Process(chargeNoiseRight.Bipolar()).Band * 1.6;
                left += (tone * .9 + whineLeft * .45) * envelope;
                right += (tone * .9 + whineRight * .45) * envelope;
            }

            double blastTime = t - chargeEnd;
            if (blastTime >= 0)
            {
                // The discharge: a chirp from 2.1 kHz down to 165 Hz in about 85 ms with a saturated
                // three-harmonic body, crackle that sweeps down with it and a sub thump for recoil.
                double frequency = 2_100 * Math.Exp(-blastTime / .085) + 165;
                blastPhaseLeft += TwoPi * frequency * 1.004 * dt;
                blastPhaseRight += TwoPi * frequency * .996 * dt;
                double envelope = AttackRamp(blastTime, .0018) * Math.Exp(-blastTime / .17);
                double bodyLeft = Math.Tanh(2.2 * (Math.Sin(blastPhaseLeft) + .5 * Math.Sin(2 * blastPhaseLeft)
                    + .28 * Math.Sin(3 * blastPhaseLeft)));
                double bodyRight = Math.Tanh(2.2 * (Math.Sin(blastPhaseRight) + .5 * Math.Sin(2 * blastPhaseRight)
                    + .28 * Math.Sin(3 * blastPhaseRight)));
                double crackleCutoff = 900 + 4_300 * Math.Exp(-blastTime / .06);
                crackleBandLeft.SetCutoff(sampleRate, crackleCutoff, 1.4);
                crackleBandRight.SetCutoff(sampleRate, crackleCutoff, 1.4);
                double crackleLeftValue = crackleBandLeft.Process(crackleLeft.Bipolar()).Band * 1.9
                    * Math.Exp(-blastTime / .09);
                double crackleRightValue = crackleBandRight.Process(crackleRight.Bipolar()).Band * 1.9
                    * Math.Exp(-blastTime / .09);
                double recoil = Math.Sin(TwoPi * 66 * blastTime) * Math.Exp(-blastTime / .22) * .35;
                left += (bodyLeft * .95 + crackleLeftValue * .5 + recoil) * envelope;
                right += (bodyRight * .95 + crackleRightValue * .5 + recoil) * envelope;
            }

            stereoSamples[i * 2] = (float)left;
            stereoSamples[i * 2 + 1] = (float)right;
        }
    }

    // ---- Glitch burst ----

    private static void RenderGlitchBurst(float[] stereoSamples, int frames, double sampleRate, int seed)
    {
        double dt = 1 / (double)sampleRate;
        double duration = frames * dt;
        var rng = new Noise(unchecked(seed * 19_937 + 10));
        var hissLeft = new Noise(unchecked(seed * 19_937 + 11));
        var hissRight = new Noise(unchecked(seed * 19_937 + 12));
        var hissFilterLeft = new OnePole(sampleRate, 4_200);
        var hissFilterRight = new OnePole(sampleRate, 4_200);
        int frame = 0;
        while (frame < frames)
        {
            int segmentFrames = Math.Max(2, (int)Math.Round((.012 + .038 * rng.Unipolar()) * sampleRate));
            int end = Math.Min(frames, frame + segmentFrames);
            int family = (int)(rng.Unipolar() * 6);
            double pan = .12 + .76 * rng.Unipolar();
            double frequency = 90 * Math.Pow(2, 4.4 * rng.Unipolar());
            int hold = 2 + (int)(rng.Unipolar() * 5);
            double gate = .55 + .45 * rng.Unipolar();
            var (leftGain, rightGain) = Pan(pan);
            var band = new StateVariableFilter(sampleRate, Math.Clamp(frequency * 2, 120, sampleRate * .4), 1.7);
            var segmentNoise = new Noise(unchecked(seed * 31 + frame * 7 + family));
            double phase = 0, modulator = 0, held = segmentNoise.Bipolar();
            int heldFor = 0;
            for (int i = frame; i < end; i++)
            {
                double local = (i - frame) * dt;
                double value = 0;
                switch (family)
                {
                    case 0:
                    {
                        // A square buzz crushed to three bits: the classic "current is on the line" sound.
                        phase += TwoPi * frequency * (1 + .02 * Math.Sin(4 * local)) * dt;
                        double saw = phase / TwoPi;
                        saw -= Math.Floor(saw);
                        value = .3 * Math.Round((saw * 2 - 1) * 4) / 4;
                        if (Math.Sin(TwoPi * 37 * local) < -.2) value *= .15;
                        break;
                    }
                    case 1:
                    {
                        // Sample-and-hold noise through a resonant band pass: a digital stutter with pitch.
                        if (heldFor++ >= hold)
                        {
                            held = segmentNoise.Bipolar();
                            heldFor = 0;
                        }
                        value = band.Process(held).Band * 2.2;
                        break;
                    }
                    case 2:
                    {
                        // Ring modulation with a slow amplitude crawl: metallic, unstable, not a note.
                        phase += TwoPi * frequency * dt;
                        modulator += TwoPi * frequency * 2.71 * dt;
                        value = .3 * Math.Sin(phase) * Math.Sin(modulator) * (.6 + .4 * Math.Sin(TwoPi * 9 * local));
                        break;
                    }
                    case 3:
                    {
                        // A data chirp: pitch climbs six-fold across the segment.
                        double progress = (i - frame) / (double)Math.Max(1, end - frame);
                        phase += TwoPi * frequency * (1 + 6 * progress) * dt;
                        value = Math.Tanh(2 * Math.Sin(phase)) * .28;
                        break;
                    }
                    case 4:
                    {
                        // A digital pop: 700 Hz falling to 90 Hz, the sound of a buffer dying.
                        double popFrequency = 700 * Math.Exp(-local / .02) + 90;
                        phase += TwoPi * popFrequency * dt;
                        value = Math.Sin(phase) * Math.Exp(-local / .035) * .55;
                        break;
                    }
                    default:
                        // A gap is part of the rhythm: half a glitch is what is missing.
                        break;
                }

                value *= gate;
                stereoSamples[i * 2] += (float)(value * leftGain);
                stereoSamples[i * 2 + 1] += (float)(value * rightGain);
            }

            // A random breath between artifacts keeps the burst stuttering instead of running together.
            frame = end + (int)Math.Round(rng.Unipolar() * .004 * sampleRate);
        }

        // The electric bed: mains hum and a thin hiss under everything, plus the global envelope.
        double humPhase = 0;
        for (int i = 0; i < frames; i++)
        {
            double t = i * dt;
            humPhase += TwoPi * 60 * dt;
            double hum = .05 * Math.Sin(humPhase) + .022 * Math.Sin(3 * humPhase);
            double hissLow = hissFilterLeft.HighPass(hissLeft.Bipolar()) * .05;
            double hissHigh = hissFilterRight.HighPass(hissRight.Bipolar()) * .05;
            double envelope = AttackRamp(t, .003) * Math.Min(1, (duration - t) / .05) * (1 - .3 * t / duration);
            stereoSamples[i * 2] = (float)((stereoSamples[i * 2] + hum + hissLow) * envelope);
            stereoSamples[i * 2 + 1] = (float)((stereoSamples[i * 2 + 1] + hum + hissHigh) * envelope);
        }
    }

    // ---- Metallic impact ----

    /// <summary>Inharmonic partials of a struck bar, in the ratios a metal bar actually rings at.</summary>
    private static readonly double[] MetallicPartials = [1, 2.32, 3.89, 5.43, 7.71, 11.2, 15.4];

    private static readonly double[] MetallicAmplitudes = [.9, .62, .5, .36, .26, .17, .12];

    private static readonly double[] MetallicDecays = [.55, .44, .36, .29, .22, .16, .12];

    private static void RenderMetallicImpact(float[] stereoSamples, int frames, double sampleRate, int seed)
    {
        double dt = 1 / (double)sampleRate;
        var rng = new Noise(unchecked(seed * 44_711 + 13));
        var noiseLeft = new Noise(unchecked(seed * 44_711 + 14));
        var noiseRight = new Noise(unchecked(seed * 44_711 + 15));
        var strikeLeft = new StateVariableFilter(sampleRate, 3_600, 1.1);
        var strikeRight = new StateVariableFilter(sampleRate, 3_600, 1.1);
        var shimmerLeft = new OnePole(sampleRate, 6_500);
        var shimmerRight = new OnePole(sampleRate, 6_500);
        int partials = MetallicPartials.Length;
        Span<double> frequency = stackalloc double[partials];
        Span<double> amplitude = stackalloc double[partials];
        Span<double> decay = stackalloc double[partials];
        Span<double> phase = stackalloc double[partials];
        Span<double> leftPan = stackalloc double[partials];
        Span<double> rightPan = stackalloc double[partials];
        // Every recording of the same object differs by a little: the seed detunes the bar and spreads
        // its partials across the image, so two hits are two hits and not one hit played twice.
        double baseFrequency = 300 * (.9 + .2 * rng.Unipolar());
        for (int p = 0; p < partials; p++)
        {
            frequency[p] = baseFrequency * MetallicPartials[p] * (1 + .004 * rng.Bipolar());
            // A partial above the Nyquist rate would fold back down as a wrong note, so at a low rate
            // the bar simply loses its top partials instead of aliasing.
            amplitude[p] = frequency[p] < sampleRate * .45 ? MetallicAmplitudes[p] : 0;
            decay[p] = MetallicDecays[p] * (.85 + .3 * rng.Unipolar());
            phase[p] = rng.Unipolar() * TwoPi;
            var (left, right) = Pan(.5 + .3 * rng.Bipolar());
            leftPan[p] = left;
            rightPan[p] = right;
        }

        for (int i = 0; i < frames; i++)
        {
            double t = i * dt;
            // A struck bar bends down a few cents as it settles; the bend is what makes it read as a
            // single struck object rather than seven steady tones.
            double bend = 1 + .015 * Math.Exp(-t / .02);
            double partialLeft = 0, partialRight = 0;
            for (int p = 0; p < partials; p++)
            {
                double value = Math.Sin(phase[p]) * Math.Exp(-t / decay[p]) * amplitude[p];
                partialLeft += value * leftPan[p];
                partialRight += value * rightPan[p];
                phase[p] += TwoPi * frequency[p] * bend * dt;
            }

            double strikeEnvelope = Math.Exp(-t / .011);
            double shimmerEnvelope = Math.Exp(-t / .025);
            double noiseLeftValue = noiseLeft.Bipolar();
            double noiseRightValue = noiseRight.Bipolar();
            double strikeLeftValue = strikeLeft.Process(noiseLeftValue).Band * 2.4 * strikeEnvelope;
            double strikeRightValue = strikeRight.Process(noiseRightValue).Band * 2.4 * strikeEnvelope;
            double shimmerLeftValue = shimmerLeft.HighPass(noiseLeftValue) * .3 * shimmerEnvelope;
            double shimmerRightValue = shimmerRight.HighPass(noiseRightValue) * .3 * shimmerEnvelope;
            double body = Math.Sin(TwoPi * 84 * t) * Math.Exp(-t / .09) * .3;

            // Saturating the partial stack adds the upper harmonics that make a clang bright without
            // raising the fundamental any further.
            stereoSamples[i * 2] = (float)(Math.Tanh(1.15 * partialLeft) + strikeLeftValue + shimmerLeftValue + body);
            stereoSamples[i * 2 + 1] = (float)(Math.Tanh(1.15 * partialRight) + strikeRightValue + shimmerRightValue + body);
        }
    }

    // ---- WAV writing ----

    /// <summary>One scheduled event, after its seconds became a sample position.</summary>
    private readonly record struct ScheduledEvent(int StartFrame, int FrameCount, SfxKind Kind,
        double DurationSeconds, double Gain, int Seed);

    /// <summary>
    /// The canonical 44-byte header: RIFF/WAVE, one 16-byte PCM <c>fmt</c> chunk at 2 channels and
    /// 16 bits, then a <c>data</c> chunk whose size is the exact byte count that follows. Sizes are
    /// written up front from the known frame count, so the file never needs to be patched afterwards.
    /// </summary>
    private static void WriteRiffHeader(Stream stream, int sampleRate, int frames)
    {
        int dataBytes = checked(frames * 4);
        Span<byte> header = stackalloc byte[WavHeaderBytes];
        WriteAscii(header, 0, "RIFF");
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], 36 + dataBytes);
        WriteAscii(header, 8, "WAVE");
        WriteAscii(header, 12, "fmt ");
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);           // PCM format chunk size
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1);            // WAVE_FORMAT_PCM
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], 2);            // stereo
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], sampleRate * 4); // byte rate
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], 4);            // block align
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], 16);           // bits per sample
        WriteAscii(header, 36, "data");
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], dataBytes);
        stream.Write(header);
    }

    private static void WriteAscii(Span<byte> destination, int offset, string text)
    {
        for (int i = 0; i < text.Length; i++) destination[offset + i] = (byte)text[i];
    }

    private static void WritePcm16(Stream stream, ReadOnlySpan<float> stereoSamples, Span<byte> buffer)
    {
        int index = 0;
        while (index < stereoSamples.Length)
        {
            int count = Math.Min(buffer.Length / 2, stereoSamples.Length - index);
            for (int i = 0; i < count; i++)
                BinaryPrimitives.WriteInt16LittleEndian(buffer.Slice(i * 2, 2), ToPcm16(stereoSamples[index + i]));
            stream.Write(buffer[..(count * 2)]);
            index += count;
        }
    }

    /// <summary>Full scale is 32,767: rounding away from zero keeps a normalized peak at the same level after a round trip.</summary>
    private static short ToPcm16(double sample) =>
        (short)Math.Round(Math.Clamp(Finite(sample), -1, 1) * 32_767, MidpointRounding.AwayFromZero);
}
