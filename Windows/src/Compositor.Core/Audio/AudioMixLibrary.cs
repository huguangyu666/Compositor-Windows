using System.Buffers.Binary;

namespace Compositor.Core;

/// <summary>
/// The shape of a <see cref="AudioMixLibrary.Crossfade"/> across its overlap. A linear curve keeps the
/// summed amplitude at unity, which is what one recording cut into two halves wants; an equal-power
/// curve keeps the summed energy at unity, which is what two unrelated recordings want.
/// </summary>
public enum AudioCrossfadeCurve
{
    /// <summary>Straight-line gains that add up to one, so a correlated pair sums to its own level.</summary>
    Linear,

    /// <summary>Cosine/sine gains that add up to one in power, so an unrelated pair does not dip in the middle.</summary>
    EqualPower,
}

/// <summary>
/// Decoded PCM audio as interleaved stereo, always two channels, in <c>[-1, 1]</c> for integer PCM
/// and whatever the file stores for 32-bit float.
/// <para>
/// The mixer works in stereo from end to end: a mono source is copied to both channels on the way in
/// (<see cref="FromMono"/>), so no later stage has to ask how many channels a track has. Samples are
/// exposed as the array the buffer owns; a caller that writes into it changes the buffer, which is
/// what lets a test build an exact figure to mix.
/// </para>
/// </summary>
public sealed class AudioClipBuffer
{
    /// <summary>Takes an interleaved stereo buffer. The array is used as-is, not copied.</summary>
    /// <param name="stereoSamples">Interleaved left/right pairs, any length in samples so long as it is even.</param>
    /// <param name="sampleRate">Samples per second per channel, 8,000 through 384,000.</param>
    public AudioClipBuffer(float[] stereoSamples, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(stereoSamples);
        ValidateSourceSampleRate(sampleRate);
        if (stereoSamples.Length % 2 != 0)
            throw new ArgumentException("Interleaved stereo needs a whole number of left/right pairs; "
                + $"{stereoSamples.Length} samples is odd.", nameof(stereoSamples));
        StereoSamples = stereoSamples;
        SampleRate = sampleRate;
    }

    /// <summary>Interleaved left/right samples.</summary>
    public float[] StereoSamples { get; }

    /// <summary>Samples per second per channel.</summary>
    public int SampleRate { get; }

    /// <summary>Frames, which is one left/right pair each.</summary>
    public int Frames => StereoSamples.Length / 2;

    /// <summary>Length of the clip in seconds.</summary>
    public double DurationSeconds => SampleRate > 0 ? Frames / (double)SampleRate : 0;

    /// <summary>A mono clip copied into both channels, so the rest of the engine only ever sees stereo.</summary>
    public static AudioClipBuffer FromMono(ReadOnlySpan<float> monoSamples, int sampleRate) =>
        FromChannels(monoSamples, 1, sampleRate);

    /// <summary>A stereo clip, copied away from the caller's memory.</summary>
    public static AudioClipBuffer FromStereo(ReadOnlySpan<float> stereoSamples, int sampleRate) =>
        FromChannels(stereoSamples, 2, sampleRate);

    /// <summary>
    /// Copies any supported channel layout to interleaved stereo: mono is duplicated, stereo is kept,
    /// and more than two channels are averaged to one signal and duplicated, which is the honest
    /// downmix without a channel map. Non-finite samples become silence.
    /// </summary>
    public static AudioClipBuffer FromChannels(ReadOnlySpan<float> interleavedSamples, int channels, int sampleRate)
    {
        if (channels < 1 || channels > AudioMixLibrary.MaxChannels)
            throw new ArgumentOutOfRangeException(nameof(channels), channels,
                $"A source has 1–{AudioMixLibrary.MaxChannels} channels.");
        if (interleavedSamples.Length == 0 || interleavedSamples.Length % channels != 0)
            throw new ArgumentException($"Interleaved audio needs a whole number of {channels}-channel frames; "
                + $"{interleavedSamples.Length} samples does not divide by {channels}.", nameof(interleavedSamples));

        int frames = interleavedSamples.Length / channels;
        var stereoSamples = new float[frames * 2];
        for (int frame = 0; frame < frames; frame++)
        {
            int offset = frame * channels;
            float left, right;
            if (channels == 1)
            {
                left = right = Finite(interleavedSamples[offset]);
            }
            else if (channels == 2)
            {
                left = Finite(interleavedSamples[offset]);
                right = Finite(interleavedSamples[offset + 1]);
            }
            else
            {
                double sum = 0;
                for (int channel = 0; channel < channels; channel++) sum += Finite(interleavedSamples[offset + channel]);
                left = right = (float)(sum / channels);
            }
            stereoSamples[frame * 2] = left;
            stereoSamples[frame * 2 + 1] = right;
        }
        return new AudioClipBuffer(stereoSamples, sampleRate);
    }

    private static float Finite(float value) => float.IsFinite(value) ? value : 0f;

    private static void ValidateSourceSampleRate(int sampleRate)
    {
        if (sampleRate < AudioMixLibrary.MinSampleRate || sampleRate > AudioMixLibrary.MaxSourceSampleRate)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate,
                $"A source sample rate must be {AudioMixLibrary.MinSampleRate}–{AudioMixLibrary.MaxSourceSampleRate} Hz.");
    }
}

/// <summary>
/// One WAV placed on the mix timeline. <paramref name="StartOffsetSec"/> is resolved to the nearest
/// sample at the mix rate, so a track written as <c>1.25</c> starts on sample 60,000 at 48 kHz.
/// <para>
/// <see cref="Gain"/> scales this track alone and <see cref="IsDuckingTrigger"/> marks it as a source
/// that pushes the background music down instead of being pushed down itself: a narration take, a
/// hard SFX hit, or both. A trigger at zero gain cannot duck anything, because there is no energy to
/// detect.
/// </para>
/// </summary>
public readonly record struct AudioTrackInput(
    string WavPath,
    double StartOffsetSec = 0,
    double Gain = 1,
    bool IsDuckingTrigger = false);

/// <summary>
/// One decoded clip placed on the mix timeline, for <see cref="AudioMixLibrary.MixBuffers"/>. It is
/// the in-memory twin of <see cref="AudioTrackInput"/>: the same placement, gain and sidechain role,
/// with the samples already in hand, so a test can state an exact expected sum.
/// </summary>
public readonly record struct AudioTrackBuffer(
    AudioClipBuffer Audio,
    double StartOffsetSec = 0,
    double Gain = 1,
    bool IsDuckingTrigger = false);

/// <summary>
/// The sidechain ducking settings: how far the background is pulled down, at what level the trigger
/// counts as present, and how fast the gain moves.
/// <para>
/// The defaults are the broadcast choice — 8 dB down, triggered above −30 dBFS measured over 30 ms,
/// attacking in 80 ms and releasing in 350 ms. Attack and release are one-pole time constants: the
/// gain covers 63% of the distance to its goal in that time, which is what keeps a duck inaudible as
/// a move instead of a step.
/// </para>
/// </summary>
public sealed record DuckingOptions
{
    /// <summary>The settings every entry point starts from.</summary>
    public static DuckingOptions Default { get; } = new();

    /// <summary>How far the background falls while a trigger is present, in dB (0 or less).</summary>
    public double GainDb { get; init; } = AudioMixLibrary.DefaultDuckGainDb;

    /// <summary>Trigger level in dBFS: a trigger track louder than this ducks the others.</summary>
    public double ThresholdDb { get; init; } = AudioMixLibrary.DefaultDuckThresholdDb;

    /// <summary>Time constant of the downward move, in seconds; 0 drops instantly.</summary>
    public double AttackSeconds { get; init; } = AudioMixLibrary.DefaultDuckAttackSeconds;

    /// <summary>Time constant of the upward move, in seconds; 0 returns instantly.</summary>
    public double ReleaseSeconds { get; init; } = AudioMixLibrary.DefaultDuckReleaseSeconds;

    /// <summary>Length of the RMS window that decides whether a trigger is present, in seconds.</summary>
    public double WindowSeconds { get; init; } = AudioMixLibrary.DefaultDuckWindowSeconds;
}

/// <summary>What one track contributed to a mix, measured on the samples that landed in it.</summary>
public readonly record struct AudioTrackMixReport(
    string Source,
    double StartOffsetSec,
    double Gain,
    bool IsDuckingTrigger,
    int SourceSampleRate,
    int SourceChannels,
    int Frames,
    double Peak,
    bool Resampled);

/// <summary>
/// The finished mix: interleaved stereo samples plus what was measured on them.
/// <see cref="Peak"/> and <see cref="Rms"/> describe the samples exactly as returned, after ducking,
/// fades and normalization.
/// </summary>
public sealed class AudioMixResult
{
    internal AudioMixResult(float[] stereoSamples, int sampleRate, double peak, double rms,
        double normalizationGain, double duckingSeconds, double duckGainDb, IReadOnlyList<AudioTrackMixReport> tracks)
    {
        StereoSamples = stereoSamples;
        SampleRate = sampleRate;
        Peak = peak;
        Rms = rms;
        NormalizationGain = normalizationGain;
        DuckingSeconds = duckingSeconds;
        DuckGainDb = duckGainDb;
        Tracks = tracks;
    }

    /// <summary>The mix, interleaved stereo.</summary>
    public float[] StereoSamples { get; }

    /// <summary>Samples per second per channel.</summary>
    public int SampleRate { get; }

    /// <summary>Frames, one left/right pair each.</summary>
    public int Frames => StereoSamples.Length / 2;

    /// <summary>Length of the mix in seconds.</summary>
    public double DurationSeconds => SampleRate > 0 ? Frames / (double)SampleRate : 0;

    /// <summary>Largest absolute sample in the finished mix.</summary>
    public double Peak { get; }

    /// <summary>Root mean square of the finished mix, per channel sample.</summary>
    public double Rms { get; }

    /// <summary>Gain peak normalization applied; 1 when it was off or the mix was already at the target.</summary>
    public double NormalizationGain { get; }

    /// <summary>Seconds during which a trigger's own energy held the sidechain engaged, before smoothing.</summary>
    public double DuckingSeconds { get; }

    /// <summary>The attenuation the sidechain was configured to apply, in dB.</summary>
    public double DuckGainDb { get; }

    /// <summary>Whether the sidechain attenuated anything.</summary>
    public bool Ducked => DuckingSeconds > 0;

    /// <summary>One entry per input track, in input order.</summary>
    public IReadOnlyList<AudioTrackMixReport> Tracks { get; }
}

/// <summary>
/// A self-contained multitrack audio mixer for WAV cues: it reads 16-bit PCM (and the other common
/// PCM layouts) with no decoder package, aligns every source to one sample rate by linear
/// resampling, copies mono sources to stereo, sums the tracks at their offsets, sidechain ducks the
/// background under narration and SFX, fades the head and tail, and normalizes the peak — all before
/// writing one 16-bit stereo RIFF/WAVE.
/// <para>
/// This is the engine behind <c>editor_mix_audio_tracks</c>. A movie cue usually needs the same three
/// moves: music that steps back while someone speaks, a hit that lands on a frame rather than on a
/// block boundary, and a cut that fades instead of clicking. Ducking is the interesting one: every
/// track flagged <see cref="AudioTrackInput.IsDuckingTrigger"/> is measured through a short RMS
/// window, and while it is above the threshold every other track is pulled down by
/// <see cref="DefaultDuckGainDb"/> dB through an attack/release envelope. The trigger is never ducked
/// by itself, so a voice stays at the level it was mixed at while the bed moves under it.
/// </para>
/// <para>
/// Nothing here is stochastic and nothing is uploaded: the same inputs always produce the same
/// samples, so a re-render is byte-identical and a test can compare exact figures. The file path is
/// written in one move — a partial file never appears under the destination name — and the folder is
/// created when it is missing.
/// </para>
/// </summary>
public static class AudioMixLibrary
{
    /// <summary>Rate a mix runs at when every source is below it is not needed; the highest source rate wins.</summary>
    public const int DefaultSampleRate = 48_000;

    /// <summary>Lowest source and mix rate the engine accepts.</summary>
    public const int MinSampleRate = 8_000;

    /// <summary>Highest mix rate the engine writes.</summary>
    public const int MaxSampleRate = 192_000;

    /// <summary>Highest source rate that can be read, then resampled down to the mix rate.</summary>
    public const int MaxSourceSampleRate = 384_000;

    /// <summary>Most channels a source may carry; more than two are averaged down to stereo.</summary>
    public const int MaxChannels = 8;

    /// <summary>Most tracks one mix may hold.</summary>
    public const int MaxTracks = 64;

    /// <summary>Longest mix, in seconds, before the length guard refuses it.</summary>
    public const double MaxMixSeconds = 600;

    /// <summary>Hard ceiling on one mix, in interleaved samples, so a mistake cannot exhaust memory.</summary>
    public const int MaxMixSamples = 60_000_000;

    /// <summary>Largest WAV the reader accepts, in bytes.</summary>
    public const long MaxWavBytes = 512L * 1024 * 1024;

    /// <summary>Default fade-in at the head of a mix, in seconds.</summary>
    public const double DefaultFadeInSeconds = .05;

    /// <summary>Default fade-out at the tail of a mix, in seconds.</summary>
    public const double DefaultFadeOutSeconds = .35;

    /// <summary>Longest fade a caller may ask for, in seconds.</summary>
    public const double MaxFadeSeconds = 60;

    /// <summary>Highest gain one track may apply, which is +24 dB.</summary>
    public const double MaxTrackGain = 16;

    /// <summary>Peak a normalized mix lands on: full scale less a tenth of a dB of headroom.</summary>
    public const double NormalizedPeak = .98;

    /// <summary>How far a sidechain trigger pulls the background down, in dB.</summary>
    public const double DefaultDuckGainDb = -8;

    /// <summary>Trigger level that starts a duck, in dBFS.</summary>
    public const double DefaultDuckThresholdDb = -30;

    /// <summary>Attack time constant of the ducking envelope, in seconds.</summary>
    public const double DefaultDuckAttackSeconds = .08;

    /// <summary>Release time constant of the ducking envelope, in seconds.</summary>
    public const double DefaultDuckReleaseSeconds = .35;

    /// <summary>RMS window that decides whether a trigger is present, in seconds.</summary>
    public const double DefaultDuckWindowSeconds = .03;

    /// <summary>Bytes of the canonical RIFF/WAVE header this writer always emits.</summary>
    public const int WavHeaderBytes = 44;

    /// <summary>Furthest the sidechain looks ahead of a trigger, in seconds, so its first onset is covered.</summary>
    private const double MaxLookAheadSeconds = .06;

    /// <summary>
    /// Mixes WAV files into one 16-bit stereo WAV and returns what the file contains. The mix runs at
    /// the highest source rate (capped at <see cref="MaxSampleRate"/>), each source is linearly
    /// resampled to it, mono sources are copied to both channels, and each track starts on the sample
    /// nearest its offset.
    /// </summary>
    /// <param name="outputWavPath">Destination .wav file; its folder is created and an existing file is replaced in one move.</param>
    /// <param name="tracks">Tracks in any order; offsets may overlap.</param>
    /// <param name="fadeInSec">Raised-cosine fade at the head of the mix, clamped to the mix length.</param>
    /// <param name="fadeOutSec">Raised-cosine fade at the tail of the mix, clamped to the mix length.</param>
    /// <param name="normalizePeak">Scale the finished mix so its peak is <see cref="NormalizedPeak"/>.</param>
    /// <param name="ducking">Sidechain settings; omit for <see cref="DuckingOptions.Default"/>.</param>
    public static AudioMixResult MixTracks(string outputWavPath, IReadOnlyList<AudioTrackInput> tracks,
        double fadeInSec = DefaultFadeInSeconds, double fadeOutSec = DefaultFadeOutSeconds,
        bool normalizePeak = true, DuckingOptions? ducking = null)
    {
        ValidateOutputPath(outputWavPath);
        ValidateTrackCount(tracks, nameof(tracks));
        ValidateFade(fadeInSec, nameof(fadeInSec));
        ValidateFade(fadeOutSec, nameof(fadeOutSec));
        var options = ValidateDucking(ducking);

        var paths = new string[tracks.Count];
        var headers = new WavInfo[tracks.Count];
        int mixRate = 0;
        for (int i = 0; i < tracks.Count; i++)
        {
            ValidatePlacement(tracks[i].StartOffsetSec, tracks[i].Gain, i, nameof(tracks));
            paths[i] = ResolveWavPath(tracks[i].WavPath, nameof(tracks));
            headers[i] = ReadWavHeader(paths[i], tracks[i].WavPath);
            mixRate = Math.Max(mixRate, headers[i].SampleRate);
        }
        mixRate = Math.Min(mixRate, MaxSampleRate);

        var prepared = new MixTrack[tracks.Count];
        for (int i = 0; i < tracks.Count; i++)
        {
            var input = tracks[i];
            var header = headers[i];
            string path = paths[i];
            prepared[i] = new MixTrack(
                source: path,
                startOffsetSeconds: input.StartOffsetSec,
                startFrame: StartFrame(input.StartOffsetSec, mixRate),
                gain: input.Gain,
                isDuckingTrigger: input.IsDuckingTrigger,
                sourceSampleRate: header.SampleRate,
                sourceChannels: header.Channels,
                targetFrames: TargetFrames(header.Frames, header.SampleRate, mixRate, i),
                load: () => ReadWav(path));
        }

        var result = MixCore(prepared, fadeInSec, fadeOutSec, normalizePeak, mixRate, options);
        WriteWav16BitStereo(outputWavPath, result.StereoSamples, result.SampleRate);
        return result;
    }

    /// <summary>
    /// Mixes clips that are already decoded, with no file system involved, and returns the samples
    /// themselves. This is the same engine <see cref="MixTracks"/> runs, which is what makes a test
    /// able to assert the exact sum, the exact fade factor and the exact ducking depth.
    /// </summary>
    /// <param name="tracks">Clips in any order; offsets may overlap.</param>
    /// <param name="fadeInSec">Raised-cosine fade at the head of the mix, clamped to the mix length.</param>
    /// <param name="fadeOutSec">Raised-cosine fade at the tail of the mix, clamped to the mix length.</param>
    /// <param name="normalizePeak">Scale the finished mix so its peak is <see cref="NormalizedPeak"/>.</param>
    /// <param name="sampleRate">Mix rate; 0 takes the highest clip rate, capped at <see cref="MaxSampleRate"/>.</param>
    /// <param name="ducking">Sidechain settings; omit for <see cref="DuckingOptions.Default"/>.</param>
    public static AudioMixResult MixBuffers(IReadOnlyList<AudioTrackBuffer> tracks,
        double fadeInSec = DefaultFadeInSeconds, double fadeOutSec = DefaultFadeOutSeconds,
        bool normalizePeak = true, int sampleRate = 0, DuckingOptions? ducking = null)
    {
        ValidateTrackCount(tracks, nameof(tracks));
        ValidateFade(fadeInSec, nameof(fadeInSec));
        ValidateFade(fadeOutSec, nameof(fadeOutSec));
        var options = ValidateDucking(ducking);
        if (sampleRate != 0) ValidateMixRate(sampleRate, nameof(sampleRate));

        int mixRate = sampleRate;
        if (mixRate == 0)
        {
            foreach (var track in tracks)
            {
                if (track.Audio is null)
                    throw new ArgumentNullException(nameof(tracks), "Every AudioTrackBuffer needs an AudioClipBuffer.");
                mixRate = Math.Max(mixRate, track.Audio.SampleRate);
            }
            mixRate = Math.Min(mixRate, MaxSampleRate);
        }

        var prepared = new MixTrack[tracks.Count];
        for (int i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            if (track.Audio is null)
                throw new ArgumentNullException(nameof(tracks), $"Track {i} has no AudioClipBuffer.");
            ValidatePlacement(track.StartOffsetSec, track.Gain, i, nameof(tracks));
            prepared[i] = new MixTrack(
                source: $"buffer {i}",
                startOffsetSeconds: track.StartOffsetSec,
                startFrame: StartFrame(track.StartOffsetSec, mixRate),
                gain: track.Gain,
                isDuckingTrigger: track.IsDuckingTrigger,
                sourceSampleRate: track.Audio.SampleRate,
                sourceChannels: 2,
                targetFrames: TargetFrames(track.Audio.Frames, track.Audio.SampleRate, mixRate, i),
                load: () => track.Audio);
        }
        return MixCore(prepared, fadeInSec, fadeOutSec, normalizePeak, mixRate, options);
    }

    /// <summary>
    /// Reads a PCM or IEEE-float WAV into interleaved stereo, so the mixer never has to ask how many
    /// channels a file has. Mono is duplicated; more than two channels are averaged and duplicated.
    /// </summary>
    /// <exception cref="ArgumentException">The path is empty or not a path.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not a WAV layout this engine can read.</exception>
    public static AudioClipBuffer ReadWav(string wavPath)
    {
        string fullPath = ResolveWavPath(wavPath, nameof(wavPath));
        using var stream = OpenWavFile(fullPath);
        if (!TryReadWavHeader(stream, out var info, out string problem))
            throw new InvalidDataException($"'{wavPath}' is not a PCM WAV this mixer can read: {problem}.");
        return DecodeWavData(stream, info);
    }

    /// <summary>Reads a WAV, reporting a bad path or a bad layout as <c>false</c> instead of a throw.</summary>
    public static bool TryReadWav(string wavPath, out AudioClipBuffer? clip)
    {
        try
        {
            clip = ReadWav(wavPath);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException
            or UnauthorizedAccessException or NotSupportedException)
        {
            clip = null;
            return false;
        }
    }

    /// <summary>
    /// Copies a clip at another rate with linear interpolation, which is the whole resampler: the
    /// engine can mix sources recorded at 44.1 kHz, 48 kHz and 96 kHz on one timeline, and the cost of
    /// the extra quality is not worth a filter package for music beds. A clip already at the target
    /// rate is returned unchanged rather than copied.
    /// </summary>
    public static AudioClipBuffer Resample(AudioClipBuffer source, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(source);
        ValidateMixRate(sampleRate, nameof(sampleRate));
        if (source.SampleRate == sampleRate) return source;

        int sourceFrames = source.Frames;
        int targetFrames = TargetFrames(sourceFrames, source.SampleRate, sampleRate, 0);
        var output = new float[targetFrames * 2];
        double step = source.SampleRate / (double)sampleRate;
        int lastFrame = Math.Max(0, sourceFrames - 1) * 2;
        float[] input = source.StereoSamples;
        for (int frame = 0; frame < targetFrames; frame++)
        {
            double position = frame * step;
            if (position >= sourceFrames - 1)
            {
                // The tail holds the last frame instead of reading past the clip; at 44.1 to 48 kHz
                // that is at most one frame of length, far below anything audible.
                output[frame * 2] = input[lastFrame];
                output[frame * 2 + 1] = input[lastFrame + 1];
                continue;
            }
            int index = (int)position;
            double fraction = position - index;
            int low = index * 2;
            int high = low + 2;
            output[frame * 2] = (float)(input[low] + (input[high] - input[low]) * fraction);
            output[frame * 2 + 1] = (float)(input[low + 1] + (input[high + 1] - input[low + 1]) * fraction);
        }
        return new AudioClipBuffer(output, sampleRate);
    }

    /// <summary>
    /// Joins two clips with a seamless overlap: the tail of the first and the head of the second are
    /// gained across <paramref name="overlapSec"/>, so the result is one continuous clip of
    /// <c>first + second − overlap</c> frames. Both clips are stereo; the second is resampled to the
    /// first's rate when they differ. An overlap of zero concatenates them.
    /// </summary>
    public static AudioClipBuffer Crossfade(AudioClipBuffer first, AudioClipBuffer second, double overlapSec,
        AudioCrossfadeCurve curve = AudioCrossfadeCurve.EqualPower)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        if (!double.IsFinite(overlapSec) || overlapSec < 0 || overlapSec > MaxMixSeconds)
            throw new ArgumentOutOfRangeException(nameof(overlapSec), overlapSec,
                $"An overlap must be 0–{MaxMixSeconds:0.###} seconds.");
        if (!Enum.IsDefined(curve)) throw new ArgumentOutOfRangeException(nameof(curve), curve, "Unknown crossfade curve.");

        var tail = second.SampleRate == first.SampleRate ? second : Resample(second, first.SampleRate);
        int overlapFrames = Math.Min((int)Math.Round(overlapSec * first.SampleRate, MidpointRounding.AwayFromZero),
            Math.Min(first.Frames, tail.Frames));
        int outputFrames = first.Frames + tail.Frames - overlapFrames;
        if ((long)outputFrames * 2 > MaxMixSamples)
            throw new ArgumentOutOfRangeException(nameof(second), outputFrames,
                $"The crossfaded clip must stay under {MaxMixSamples} interleaved samples.");

        var output = new float[outputFrames * 2];
        int split = first.Frames - overlapFrames;
        Array.Copy(first.StereoSamples, 0, output, 0, split * 2);
        Array.Copy(first.StereoSamples, split * 2, output, split * 2, overlapFrames * 2);
        Array.Copy(tail.StereoSamples, overlapFrames * 2, output, first.Frames * 2, (tail.Frames - overlapFrames) * 2);
        for (int frame = 0; frame < overlapFrames; frame++)
        {
            // The first overlapping frame is still the first clip and the last is already the second,
            // which is what makes the joint continuous at both ends; equal power keeps cosine/sine
            // gains whose squares sum to one, linear keeps gains that sum to one.
            double progress = overlapFrames <= 1 ? 1 : frame / (double)(overlapFrames - 1);
            (double open, double close) = curve == AudioCrossfadeCurve.Linear
                ? (1 - progress, progress)
                : (Math.Cos(progress * Math.PI / 2), Math.Sin(progress * Math.PI / 2));
            int destination = (split + frame) * 2;
            int tailIndex = frame * 2;
            output[destination] = (float)(first.StereoSamples[destination] * open + tail.StereoSamples[tailIndex] * close);
            output[destination + 1] = (float)(first.StereoSamples[destination + 1] * open
                + tail.StereoSamples[tailIndex + 1] * close);
        }
        return new AudioClipBuffer(output, first.SampleRate);
    }

    /// <summary>Reads two WAVs, crossfades them with <see cref="Crossfade"/>, and writes the result.</summary>
    public static AudioClipBuffer CrossfadeWavs(string outputWavPath, string firstWavPath, string secondWavPath,
        double overlapSec, AudioCrossfadeCurve curve = AudioCrossfadeCurve.EqualPower)
    {
        ValidateOutputPath(outputWavPath);
        var first = ReadWav(firstWavPath);
        var second = ReadWav(secondWavPath);
        var result = Crossfade(first, second, overlapSec, curve);
        WriteWav16BitStereo(outputWavPath, result.StereoSamples, result.SampleRate);
        return result;
    }

    /// <summary>
    /// Writes interleaved stereo floats as 16-bit PCM RIFF/WAVE: a canonical 44-byte header and a
    /// sample rate every editor, phone and ffmpeg reads without a decoder. Samples are clamped to full
    /// scale, rounded away from zero, and a non-finite sample becomes silence. The folder is created,
    /// and the file appears at <paramref name="outputWavPath"/> in one move.
    /// </summary>
    public static void WriteWav16BitStereo(string outputWavPath, ReadOnlySpan<float> stereoSamples, int sampleRate)
    {
        ValidateOutputPath(outputWavPath);
        ValidateMixRate(sampleRate, nameof(sampleRate));
        if (stereoSamples.Length % 2 != 0)
            throw new ArgumentException("Interleaved stereo needs a whole number of left/right pairs; "
                + $"{stereoSamples.Length} samples is odd.", nameof(stereoSamples));

        string destination = Path.GetFullPath(outputWavPath);
        string folder = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException($"'{outputWavPath}' has no folder.", nameof(outputWavPath));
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

    // ---- Mixing ----

    /// <summary>One prepared track: where it starts, what it is worth, and how to get its samples.</summary>
    private sealed class MixTrack
    {
        public MixTrack(string source, double startOffsetSeconds, int startFrame, double gain, bool isDuckingTrigger,
            int sourceSampleRate, int sourceChannels, int targetFrames, Func<AudioClipBuffer> load)
        {
            Source = source;
            StartOffsetSeconds = startOffsetSeconds;
            StartFrame = startFrame;
            Gain = gain;
            IsDuckingTrigger = isDuckingTrigger;
            SourceSampleRate = sourceSampleRate;
            SourceChannels = sourceChannels;
            TargetFrames = targetFrames;
            Load = load;
        }

        public string Source { get; }

        public double StartOffsetSeconds { get; }

        public int StartFrame { get; }

        public double Gain { get; }

        public bool IsDuckingTrigger { get; }

        public int SourceSampleRate { get; }

        public int SourceChannels { get; }

        public int TargetFrames { get; }

        public Func<AudioClipBuffer> Load { get; }

        /// <summary>Peak this track contributed after gain and ducking; filled in by the mix pass.</summary>
        public double Peak { get; set; }
    }

    /// <summary>
    /// The shared engine: sizes the output, builds the sidechain envelope from the trigger tracks,
    /// sums every track at its offset, then fades and normalizes the sum.
    /// </summary>
    private static AudioMixResult MixCore(IReadOnlyList<MixTrack> tracks, double fadeInSec, double fadeOutSec,
        bool normalizePeak, int sampleRate, DuckingOptions ducking)
    {
        int frames = 0;
        foreach (var track in tracks) frames = Math.Max(frames, track.StartFrame + track.TargetFrames);
        if (frames < 1)
            throw new ArgumentException("The tracks start past the end of the mix and produced no audio.", nameof(tracks));
        if (frames > MaxMixSeconds * sampleRate || (long)frames * 2 > MaxMixSamples)
            throw new ArgumentOutOfRangeException(nameof(tracks), frames,
                $"A mix is limited to {MaxMixSeconds:0.###} seconds and {MaxMixSamples} interleaved samples; "
                + $"these tracks run {frames / (double)sampleRate:0.###} seconds at {sampleRate} Hz.");

        var stereoSamples = new float[frames * 2];
        bool hasTrigger = false;
        bool hasBackground = false;
        foreach (var track in tracks)
        {
            if (track.IsDuckingTrigger)
            {
                if (track.Gain > 0) hasTrigger = true;
            }
            else
            {
                hasBackground = true;
            }
        }
        // A sidechain is only worth building when something can move it and something can be moved;
        // with triggers alone the envelope would report seconds of ducking that never happened.
        int triggeredFrames = 0;
        float[]? envelope = hasTrigger && hasBackground && ducking.GainDb < 0
            ? BuildDuckingEnvelope(tracks, frames, sampleRate, ducking, out triggeredFrames)
            : null;

        foreach (var track in tracks)
        {
            var clip = AlignToRate(track.Load(), sampleRate);
            int count = Math.Min(clip.Frames, frames - track.StartFrame);
            bool ducked = envelope is not null && !track.IsDuckingTrigger;
            double peak = 0;
            for (int i = 0; i < count; i++)
            {
                int destination = (track.StartFrame + i) * 2;
                double gain = ducked ? track.Gain * envelope![i + track.StartFrame] : track.Gain;
                double left = clip.StereoSamples[i * 2] * gain;
                double right = clip.StereoSamples[i * 2 + 1] * gain;
                stereoSamples[destination] += (float)left;
                stereoSamples[destination + 1] += (float)right;
                peak = Math.Max(peak, Math.Max(Math.Abs(left), Math.Abs(right)));
            }
            track.Peak = peak;
        }

        ApplyFades(stereoSamples, frames, sampleRate, fadeInSec, fadeOutSec);
        var (peakValue, rmsValue) = Measure(stereoSamples);
        double normalizationGain = 1;
        if (normalizePeak && peakValue > 0 && Math.Abs(peakValue - NormalizedPeak) > 1e-9)
        {
            normalizationGain = NormalizedPeak / peakValue;
            float scale = (float)normalizationGain;
            for (int i = 0; i < stereoSamples.Length; i++) stereoSamples[i] *= scale;
            peakValue = MeasurePeak(stereoSamples);
            rmsValue *= normalizationGain;
        }

        double duckingSeconds = triggeredFrames / (double)sampleRate;

        var reports = new AudioTrackMixReport[tracks.Count];
        for (int i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            reports[i] = new AudioTrackMixReport(track.Source, track.StartOffsetSeconds, track.Gain,
                track.IsDuckingTrigger, track.SourceSampleRate, track.SourceChannels, track.TargetFrames,
                track.Peak, track.SourceSampleRate != sampleRate);
        }
        return new AudioMixResult(stereoSamples, sampleRate, peakValue, rmsValue, normalizationGain,
            duckingSeconds, ducking.GainDb, reports);
    }

    /// <summary>Resamples a clip to the mix rate when the source recorded it faster or slower.</summary>
    private static AudioClipBuffer AlignToRate(AudioClipBuffer clip, int sampleRate) =>
        clip.SampleRate == sampleRate ? clip : Resample(clip, sampleRate);

    /// <summary>
    /// Builds the per-frame gain the background tracks are multiplied by. Each trigger marks the frames
    /// where its local RMS is above the threshold; the marks are combined by taking the deepest duck,
    /// then one pass of attack/release smoothing turns the hard marks into a move.
    /// </summary>
    private static float[] BuildDuckingEnvelope(IReadOnlyList<MixTrack> tracks, int frames, int sampleRate,
        DuckingOptions ducking, out int triggeredFrames)
    {
        var envelope = new float[frames];
        Array.Fill(envelope, 1f);
        double duckGain = Math.Pow(10, ducking.GainDb / 20.0);
        double threshold = Math.Pow(10, ducking.ThresholdDb / 20.0);
        int windowFrames = Math.Max(1, (int)Math.Round(ducking.WindowSeconds * sampleRate, MidpointRounding.AwayFromZero));
        // Looking ahead by the attack time means the bed is already moving when the first syllable
        // arrives; without it the onset of every line would sit over full-level music.
        int lookAheadFrames = Math.Min((int)Math.Round(ducking.AttackSeconds * sampleRate, MidpointRounding.AwayFromZero),
            (int)Math.Round(MaxLookAheadSeconds * sampleRate, MidpointRounding.AwayFromZero));
        foreach (var track in tracks)
        {
            if (!track.IsDuckingTrigger || track.Gain <= 0) continue;
            var clip = AlignToRate(track.Load(), sampleRate);
            MarkDuckingTargets(envelope, clip, track, frames, windowFrames, lookAheadFrames, threshold, duckGain);
        }
        // Reported before smoothing, so the figure is the time the trigger keyed the duck rather than
        // the asymptote of the release curve.
        triggeredFrames = 0;
        foreach (float value in envelope)
        {
            if (value < 1f) triggeredFrames++;
        }
        SmoothAttackRelease(envelope, sampleRate, ducking);
        return envelope;
    }

    /// <summary>Writes the trigger's ducked target gain into every frame its RMS window covers.</summary>
    private static void MarkDuckingTargets(float[] envelope, AudioClipBuffer clip, MixTrack track, int frames,
        int windowFrames, int lookAheadFrames, double threshold, double duckGain)
    {
        int clipStart = track.StartFrame;
        int clipEnd = Math.Min(frames, clipStart + clip.Frames);
        if (clipEnd <= clipStart) return;

        double gainSquared = track.Gain * track.Gain;
        float[] samples = clip.StereoSamples;
        double EnergyAt(int frame)
        {
            if (frame < clipStart || frame >= clipEnd) return 0;
            int local = (frame - clipStart) * 2;
            double left = samples[local];
            double right = samples[local + 1];
            return (left * left + right * right) * .5 * gainSquared;
        }

        // The first output frame whose look-ahead window reaches the clip, and the trigger's own last
        // frame: the duck has to hold to the end of the sound, not release into the silence after it.
        int first = Math.Max(0, clipStart - lookAheadFrames);
        int last = Math.Min(frames - 1, clipEnd - 1);
        if (last < first) return;

        int fastLast = Math.Min(last, clipEnd - 1 - lookAheadFrames);
        int windowStart = first + lookAheadFrames - windowFrames + 1;
        double sum = 0;
        for (int i = 0; i < windowFrames; i++) sum += EnergyAt(windowStart + i);
        for (int frame = first; frame <= fastLast; frame++)
        {
            if (frame > first)
            {
                sum -= EnergyAt(windowStart);
                windowStart++;
                sum += EnergyAt(frame + lookAheadFrames);
            }
            if (Math.Sqrt(Math.Max(0, sum) / windowFrames) > threshold && duckGain < envelope[frame])
                envelope[frame] = (float)duckGain;
        }
        if (fastLast >= last) return;

        // Past the look-ahead the window is pinned to the trigger's final window, so a line that runs
        // to its last sample keeps the bed down until that sample is over.
        double tailSum = 0;
        for (int i = 0; i < windowFrames; i++) tailSum += EnergyAt(clipEnd - windowFrames + i);
        if (Math.Sqrt(Math.Max(0, tailSum) / windowFrames) <= threshold) return;
        for (int frame = Math.Max(first, fastLast + 1); frame <= last; frame++)
        {
            if (duckGain < envelope[frame]) envelope[frame] = (float)duckGain;
        }
    }

    /// <summary>
    /// One pass of one-pole smoothing with separate attack and release coefficients. Working in place
    /// means a ten-minute mix needs one float per frame, not a second envelope.
    /// </summary>
    private static void SmoothAttackRelease(float[] envelope, int sampleRate, DuckingOptions ducking)
    {
        double attack = TimeCoefficient(ducking.AttackSeconds, sampleRate);
        double release = TimeCoefficient(ducking.ReleaseSeconds, sampleRate);
        double current = 1;
        for (int frame = 0; frame < envelope.Length; frame++)
        {
            double target = envelope[frame];
            double coefficient = target < current ? attack : release;
            current += (target - current) * coefficient;
            envelope[frame] = (float)current;
        }
    }

    /// <summary>The per-frame share of a one-pole move that covers 63% of the distance in the given time.</summary>
    private static double TimeCoefficient(double seconds, int sampleRate) =>
        seconds <= 0 ? 1 : 1 - Math.Exp(-1.0 / (seconds * sampleRate));

    /// <summary>
    /// Applies a raised-cosine fade to the head and tail of the mix. The first and last frames are
    /// exactly silent and the ramps join the body without a corner, which is what stops a cut from
    /// clicking. A fade longer than the mix is clamped to it, so a short cue gets a triangular envelope
    /// instead of a broken one.
    /// </summary>
    private static void ApplyFades(float[] stereoSamples, int frames, int sampleRate, double fadeInSec, double fadeOutSec)
    {
        int fadeInFrames = Math.Min(frames, (int)Math.Round(fadeInSec * sampleRate, MidpointRounding.AwayFromZero));
        int fadeOutFrames = Math.Min(frames, (int)Math.Round(fadeOutSec * sampleRate, MidpointRounding.AwayFromZero));
        for (int frame = 0; frame < frames; frame++)
        {
            double factor = 1;
            if (frame < fadeInFrames) factor = Math.Min(factor, CosineRamp(frame / (double)fadeInFrames));
            int fromEnd = frames - 1 - frame;
            if (fromEnd < fadeOutFrames) factor = Math.Min(factor, CosineRamp(fromEnd / (double)fadeOutFrames));
            if (factor >= 1) continue;
            stereoSamples[frame * 2] *= (float)factor;
            stereoSamples[frame * 2 + 1] *= (float)factor;
        }
    }

    /// <summary>A raised-cosine ramp: 0 at silence, 1 at unity, horizontal at both ends.</summary>
    private static double CosineRamp(double progress) => .5 - .5 * Math.Cos(Math.PI * Math.Clamp(progress, 0, 1));

    private static (double Peak, double Rms) Measure(ReadOnlySpan<float> stereoSamples)
    {
        double peak = 0, sumSquares = 0;
        foreach (float sample in stereoSamples)
        {
            if (!float.IsFinite(sample)) continue;
            double magnitude = Math.Abs(sample);
            if (magnitude > peak) peak = magnitude;
            sumSquares += magnitude * magnitude;
        }
        double rms = stereoSamples.Length > 0 ? Math.Sqrt(sumSquares / stereoSamples.Length) : 0;
        return (peak, rms);
    }

    private static double MeasurePeak(ReadOnlySpan<float> stereoSamples)
    {
        double peak = 0;
        foreach (float sample in stereoSamples)
        {
            if (!float.IsFinite(sample)) continue;
            double magnitude = Math.Abs(sample);
            if (magnitude > peak) peak = magnitude;
        }
        return peak;
    }

    /// <summary>The sample a start offset lands on, rounded to the nearest frame at the mix rate.</summary>
    private static int StartFrame(double startOffsetSec, int sampleRate) =>
        (int)Math.Round(startOffsetSec * sampleRate, MidpointRounding.AwayFromZero);

    /// <summary>How many frames a clip becomes at the mix rate, guarded before an array is allocated.</summary>
    private static int TargetFrames(int sourceFrames, int sourceSampleRate, int targetRate, int index)
    {
        long scaled = (long)Math.Round(sourceFrames * (double)targetRate / sourceSampleRate,
            MidpointRounding.AwayFromZero);
        if (scaled < 1)
            throw new ArgumentException($"Track {index} holds no complete audio frame.", nameof(index));
        if (scaled > MaxMixSamples / 2 || scaled > (long)MaxMixSeconds * targetRate)
            throw new ArgumentOutOfRangeException(nameof(sourceFrames), scaled,
                $"Track {index} would run {scaled / (double)targetRate:0.###} seconds at {targetRate} Hz, past the "
                + $"{MaxMixSeconds:0.###}-second and {MaxMixSamples}-sample mix limits.");
        return (int)scaled;
    }

    // ---- WAV reading ----

    /// <summary>One parsed WAV header: what the data chunk holds, and where it starts.</summary>
    private readonly record struct WavInfo(int SampleRate, int Channels, int BitsPerSample, bool IsFloat,
        long DataOffset, int DataLength)
    {
        public int BytesPerSample => BitsPerSample / 8;

        public int FrameStride => Channels * BytesPerSample;

        /// <summary>Complete frames the data chunk holds; a trailing partial frame is ignored.</summary>
        public int Frames => DataLength / FrameStride;
    }

    /// <summary>
    /// Walks the RIFF chunk list of a WAV stream without reading the audio. Unknown chunks are skipped
    /// with their pad byte, a size that runs past the file is rejected instead of trusted, and
    /// WAVE_FORMAT_EXTENSIBLE resolves to its sub-format tag.
    /// </summary>
    private static bool TryReadWavHeader(Stream stream, out WavInfo info, out string problem)
    {
        info = default;
        problem = "";
        long length = stream.Length;
        if (length < WavHeaderBytes)
        {
            problem = "the file is shorter than a RIFF header";
            return false;
        }
        if (length > MaxWavBytes)
        {
            problem = $"the file is larger than {MaxWavBytes / (1024 * 1024)} MiB";
            return false;
        }

        Span<byte> riff = stackalloc byte[12];
        stream.Position = 0;
        stream.ReadExactly(riff);
        if (!ChunkIs(riff, 0, "RIFF") || !ChunkIs(riff, 8, "WAVE"))
        {
            problem = "the file is not a RIFF/WAVE file";
            return false;
        }

        int formatTag = 0, channels = 0, sampleRate = 0, bitsPerSample = 0;
        bool haveFormat = false;
        long dataOffset = -1;
        int dataLength = 0;
        Span<byte> chunk = stackalloc byte[8];
        Span<byte> format = stackalloc byte[40];
        long position = 12;
        while (position + 8 <= length)
        {
            stream.Position = position;
            stream.ReadExactly(chunk);
            int size = BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]);
            if (size < 0)
            {
                problem = $"a chunk at byte {position} declares a negative size";
                return false;
            }
            long payload = position + 8;
            if (size > length - payload)
            {
                problem = "a chunk runs past the end of the file";
                return false;
            }
            if (ChunkIs(chunk, 0, "fmt "))
            {
                if (size < 16)
                {
                    problem = "the fmt chunk is shorter than 16 bytes";
                    return false;
                }
                int take = Math.Min(size, format.Length);
                stream.Position = payload;
                stream.ReadExactly(format[..take]);
                formatTag = BinaryPrimitives.ReadUInt16LittleEndian(format);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(format[4..]);
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);
                if (formatTag == 0xFFFE)
                {
                    if (take < 40)
                    {
                        problem = "the extensible fmt chunk is shorter than 40 bytes";
                        return false;
                    }
                    // WAVE_FORMAT_EXTENSIBLE: the real tag is the first two bytes of the sub-format GUID.
                    formatTag = BinaryPrimitives.ReadUInt16LittleEndian(format[24..]);
                }
                haveFormat = true;
            }
            else if (ChunkIs(chunk, 0, "data"))
            {
                dataOffset = payload;
                dataLength = size;
                break;
            }
            position = payload + size + (size & 1);
        }

        if (!haveFormat)
        {
            problem = "the file has no fmt chunk";
            return false;
        }
        if (dataOffset < 0 || dataLength <= 0)
        {
            problem = "the file has no audio data";
            return false;
        }
        if (formatTag is not (1 or 3))
        {
            problem = $"audio format {formatTag} is compressed; only PCM and IEEE float are read";
            return false;
        }
        if (formatTag == 3 ? bitsPerSample != 32 : bitsPerSample is not (8 or 16 or 24 or 32))
        {
            problem = formatTag == 3
                ? "IEEE float audio must be 32 bits per sample"
                : $"{bitsPerSample}-bit PCM is not supported; use 8, 16, 24 or 32 bits";
            return false;
        }
        if (channels is < 1 or > MaxChannels)
        {
            problem = $"{channels} channels is outside 1–{MaxChannels}";
            return false;
        }
        if (sampleRate is < MinSampleRate or > MaxSourceSampleRate)
        {
            problem = $"{sampleRate} Hz is outside {MinSampleRate}–{MaxSourceSampleRate} Hz";
            return false;
        }
        int frameStride = channels * (bitsPerSample / 8);
        if (dataLength < frameStride)
        {
            problem = "the data chunk holds no complete frame";
            return false;
        }

        info = new WavInfo(sampleRate, channels, bitsPerSample, formatTag == 3, dataOffset, dataLength);
        return true;
    }

    /// <summary>
    /// Decodes the data chunk of an already parsed WAV in 64 KiB blocks, writing interleaved stereo
    /// straight away so one track costs its stereo buffer and no intermediate image of the file.
    /// </summary>
    private static AudioClipBuffer DecodeWavData(Stream stream, in WavInfo info)
    {
        int frames = info.Frames;
        var stereoSamples = new float[frames * 2];
        int frameStride = info.FrameStride;
        int framesPerBlock = Math.Max(1, Math.Min(frames, (1 << 16) / frameStride));
        var block = new byte[framesPerBlock * frameStride];
        Span<float> values = stackalloc float[MaxChannels];
        int decoded = 0;
        while (decoded < frames)
        {
            int count = Math.Min(framesPerBlock, frames - decoded);
            int bytes = count * frameStride;
            stream.Position = info.DataOffset + (long)decoded * frameStride;
            stream.ReadExactly(block.AsSpan(0, bytes));
            for (int frame = 0; frame < count; frame++)
            {
                int offset = frame * frameStride;
                for (int channel = 0; channel < info.Channels; channel++)
                    values[channel] = ReadSample(block.AsSpan(offset + channel * info.BytesPerSample), info);
                WriteStereo(stereoSamples, (decoded + frame) * 2, values[..info.Channels], info.Channels);
            }
            decoded += count;
        }
        return new AudioClipBuffer(stereoSamples, info.SampleRate);
    }

    /// <summary>One sample of any supported layout, normalized to the engine's float convention.</summary>
    private static float ReadSample(ReadOnlySpan<byte> raw, in WavInfo info)
    {
        if (info.IsFloat)
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(raw);
            return float.IsFinite(value) ? value : 0f;
        }
        return info.BitsPerSample switch
        {
            8 => (raw[0] - 128) / 128f,
            16 => BinaryPrimitives.ReadInt16LittleEndian(raw) / 32768f,
            24 => Signed24(raw) / 8388608f,
            32 => BinaryPrimitives.ReadInt32LittleEndian(raw) / 2147483648f,
            _ => 0f,
        };
    }

    private static int Signed24(ReadOnlySpan<byte> raw)
    {
        int value = raw[0] | raw[1] << 8 | raw[2] << 16;
        return (value & 0x800000) != 0 ? value - 0x1000000 : value;
    }

    /// <summary>Mono is duplicated, stereo is kept, and a surround source is averaged to one signal.</summary>
    private static void WriteStereo(float[] destination, int offset, ReadOnlySpan<float> values, int channels)
    {
        if (channels == 1)
        {
            destination[offset] = destination[offset + 1] = values[0];
            return;
        }
        if (channels == 2)
        {
            destination[offset] = values[0];
            destination[offset + 1] = values[1];
            return;
        }
        double sum = 0;
        foreach (float value in values) sum += value;
        destination[offset] = destination[offset + 1] = (float)(sum / channels);
    }

    // ---- WAV writing ----

    /// <summary>
    /// The canonical 44-byte header: RIFF/WAVE, one 16-byte PCM <c>fmt</c> chunk at 2 channels and
    /// 16 bits, then a <c>data</c> chunk whose size is the exact byte count that follows.
    /// </summary>
    private static void WriteRiffHeader(Stream stream, int sampleRate, int frames)
    {
        int dataBytes = checked(frames * 4);
        Span<byte> header = stackalloc byte[WavHeaderBytes];
        WriteAscii(header, 0, "RIFF");
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], 36 + dataBytes);
        WriteAscii(header, 8, "WAVE");
        WriteAscii(header, 12, "fmt ");
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);            // PCM format chunk size
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1);             // WAVE_FORMAT_PCM
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], 2);             // stereo
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], sampleRate * 4); // byte rate
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], 4);             // block align
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], 16);            // bits per sample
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
        (short)Math.Round(Math.Clamp(double.IsFinite(sample) ? sample : 0, -1, 1) * 32_767, MidpointRounding.AwayFromZero);

    // ---- Paths and validation ----

    private static bool ChunkIs(ReadOnlySpan<byte> data, int offset, string tag)
    {
        for (int i = 0; i < tag.Length; i++)
        {
            if (data[offset + i] != tag[i]) return false;
        }
        return true;
    }

    private static void ValidateOutputPath(string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("An output path is required.", nameof(outputPath));
    }

    private static string ResolveWavPath(string wavPath, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(wavPath))
            throw new ArgumentException("A .wav path is required.", parameterName);
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(wavPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException($"'{wavPath}' is not a valid file path.", parameterName, ex);
        }
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"'{wavPath}' does not exist.", wavPath);
        return fullPath;
    }

    private static FileStream OpenWavFile(string fullPath) =>
        new(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);

    private static WavInfo ReadWavHeader(string fullPath, string displayPath)
    {
        using var stream = OpenWavFile(fullPath);
        if (!TryReadWavHeader(stream, out var info, out string problem))
            throw new InvalidDataException($"'{displayPath}' is not a PCM WAV this mixer can read: {problem}.");
        return info;
    }

    private static void ValidateTrackCount<T>(IReadOnlyList<T>? tracks, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(tracks, parameterName);
        if (tracks.Count == 0)
            throw new ArgumentException("At least one track is required.", parameterName);
        if (tracks.Count > MaxTracks)
            throw new ArgumentOutOfRangeException(parameterName, tracks.Count, $"A mix holds at most {MaxTracks} tracks.");
    }

    private static void ValidatePlacement(double startOffsetSec, double gain, int index, string parameterName)
    {
        if (!double.IsFinite(startOffsetSec) || startOffsetSec < 0 || startOffsetSec > MaxMixSeconds)
            throw new ArgumentOutOfRangeException(parameterName, startOffsetSec,
                $"Track {index} must start between 0 and {MaxMixSeconds:0.###} seconds.");
        if (!double.IsFinite(gain) || gain < 0 || gain > MaxTrackGain)
            throw new ArgumentOutOfRangeException(parameterName, gain,
                $"Track {index} gain must be 0–{MaxTrackGain}.");
    }

    private static void ValidateFade(double seconds, string parameterName)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || seconds > MaxFadeSeconds)
            throw new ArgumentOutOfRangeException(parameterName, seconds,
                $"A fade must be 0–{MaxFadeSeconds:0.###} seconds.");
    }

    private static void ValidateMixRate(int sampleRate, string parameterName)
    {
        if (sampleRate < MinSampleRate || sampleRate > MaxSampleRate)
            throw new ArgumentOutOfRangeException(parameterName, sampleRate,
                $"A mix sample rate must be {MinSampleRate}–{MaxSampleRate} Hz.");
    }

    private static DuckingOptions ValidateDucking(DuckingOptions? ducking)
    {
        var options = ducking ?? DuckingOptions.Default;
        if (!double.IsFinite(options.GainDb) || options.GainDb < -60 || options.GainDb > 0)
            throw new ArgumentOutOfRangeException(nameof(ducking), options.GainDb, "Ducking gain must be −60–0 dB.");
        if (!double.IsFinite(options.ThresholdDb) || options.ThresholdDb < -80 || options.ThresholdDb > 0)
            throw new ArgumentOutOfRangeException(nameof(ducking), options.ThresholdDb,
                "The ducking threshold must be −80–0 dBFS.");
        if (!double.IsFinite(options.AttackSeconds) || options.AttackSeconds < 0 || options.AttackSeconds > 5)
            throw new ArgumentOutOfRangeException(nameof(ducking), options.AttackSeconds,
                "A ducking attack must be 0–5 seconds.");
        if (!double.IsFinite(options.ReleaseSeconds) || options.ReleaseSeconds < 0 || options.ReleaseSeconds > 5)
            throw new ArgumentOutOfRangeException(nameof(ducking), options.ReleaseSeconds,
                "A ducking release must be 0–5 seconds.");
        if (!double.IsFinite(options.WindowSeconds) || options.WindowSeconds < .005 || options.WindowSeconds > .5)
            throw new ArgumentOutOfRangeException(nameof(ducking), options.WindowSeconds,
                "The ducking RMS window must be .005–.5 seconds.");
        return options;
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
}
