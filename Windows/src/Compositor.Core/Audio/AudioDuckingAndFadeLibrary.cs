using System.Buffers.Binary;

namespace Compositor.Core;

/// <summary>The four finishing moves <see cref="AudioDuckingAndFadeLibrary"/> can write to a file.</summary>
public enum AudioFinishOperation
{
    /// <summary>A raised-cosine fade at the head and at the tail of one cue, so a cut does not click.</summary>
    CosineFade,

    /// <summary>Background music stepped down under a voice by a sidechain, then brought back.</summary>
    AutoDucking,

    /// <summary>Two cues joined through a seamless equal-power overlap.</summary>
    Crossfade,

    /// <summary>One cue scaled so its loudest sample sits on a target dBFS.</summary>
    PeakNormalize,
}

/// <summary>
/// Decoded PCM audio with the channel count it was recorded at. Samples are interleaved frame by
/// frame — <c>[L, R, L, R, …]</c> for stereo, a plain run of samples for mono — in <c>[-1, 1]</c> for
/// integer PCM and whatever the file stores for 32-bit float.
/// <para>
/// The array is the one the wave owns, not a copy: a caller that edits it changes the wave, which is
/// what lets a processing pass work in place instead of holding two copies of a cue.
/// </para>
/// </summary>
public sealed class AudioWave
{
    /// <summary>Takes interleaved samples for the given layout. The array is used as-is, not copied.</summary>
    /// <param name="samples">Interleaved samples, any length that divides by <paramref name="channels"/>.</param>
    /// <param name="channels">1 for mono, 2 for stereo.</param>
    /// <param name="sampleRate">Samples per second per channel, 8,000 through 192,000.</param>
    public AudioWave(float[] samples, int channels, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (channels is < AudioDuckingAndFadeLibrary.MinChannels or > AudioDuckingAndFadeLibrary.MaxChannels)
            throw new ArgumentOutOfRangeException(nameof(channels), channels,
                $"A layout has {AudioDuckingAndFadeLibrary.MinChannels}–{AudioDuckingAndFadeLibrary.MaxChannels} "
                + "channels (mono or stereo).");
        if (sampleRate < AudioDuckingAndFadeLibrary.MinSampleRate
            || sampleRate > AudioDuckingAndFadeLibrary.MaxSampleRate)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate,
                $"A sample rate must be {AudioDuckingAndFadeLibrary.MinSampleRate}–"
                + $"{AudioDuckingAndFadeLibrary.MaxSampleRate} Hz.");
        if (samples.Length % channels != 0)
            throw new ArgumentException($"Interleaved audio needs a whole number of {channels}-channel frames; "
                + $"{samples.Length} samples does not divide by {channels}.", nameof(samples));

        Samples = samples;
        Channels = channels;
        SampleRate = sampleRate;
    }

    /// <summary>Interleaved samples.</summary>
    public float[] Samples { get; }

    /// <summary>Channels per frame: 1 for mono, 2 for stereo.</summary>
    public int Channels { get; }

    /// <summary>Samples per second per channel.</summary>
    public int SampleRate { get; }

    /// <summary>Frames, which is one sample per channel each.</summary>
    public int Frames => Samples.Length / Channels;

    /// <summary>Length of the cue in seconds.</summary>
    public double DurationSeconds => SampleRate > 0 ? Frames / (double)SampleRate : 0;

    /// <summary>Whether a frame carries a left and a right sample instead of one signal.</summary>
    public bool IsStereo => Channels == 2;
}

/// <summary>
/// What one ducking pass measured: how many frames the sidechain keyed, and the lowest gain the
/// envelope reached. The count is taken before smoothing, so it is the time the voice actually held
/// the music down, not the asymptote of the release curve.
/// </summary>
public readonly record struct AutoDuckReport(int SampleRate, int Frames, int DuckedFrames, double LowestGain)
{
    /// <summary>Seconds during which the voice was above the threshold.</summary>
    public double DuckedSeconds => SampleRate > 0 ? DuckedFrames / (double)SampleRate : 0;

    /// <summary>Whether the sidechain attenuated anything at all.</summary>
    public bool Ducked => DuckedFrames > 0;

    /// <summary>The lowest gain the smoothed envelope reached, in dB; 0 when nothing was ducked.</summary>
    public double LowestGainDb => AudioDuckingAndFadeLibrary.ToDbfs(LowestGain);
}

/// <summary>
/// The finished file: what was written, plus what was measured on the samples that went into it.
/// <see cref="Peak"/> and <see cref="PeakDbfs"/> describe the buffer before 16-bit quantization,
/// which moves a sample by at most half a least-significant bit.
/// </summary>
public sealed class AudioFinishResult
{
    internal AudioFinishResult(AudioFinishOperation operation, string outputPath, int sampleRate, int channels,
        int frames, double peak, double gainApplied, double duckedSeconds, long fileSizeBytes)
    {
        Operation = operation;
        OutputPath = outputPath;
        SampleRate = sampleRate;
        Channels = channels;
        Frames = frames;
        Peak = peak;
        GainApplied = gainApplied;
        DuckedSeconds = duckedSeconds;
        FileSizeBytes = fileSizeBytes;
    }

    /// <summary>Which of the four moves produced the file.</summary>
    public AudioFinishOperation Operation { get; }

    /// <summary>The absolute path that was written.</summary>
    public string OutputPath { get; }

    /// <summary>Samples per second per channel.</summary>
    public int SampleRate { get; }

    /// <summary>Channels per frame in the written file.</summary>
    public int Channels { get; }

    /// <summary>Frames written.</summary>
    public int Frames { get; }

    /// <summary>Largest absolute sample in the processed buffer.</summary>
    public double Peak { get; }

    /// <summary>The gain peak normalization applied; 1 when it was not part of the pass.</summary>
    public double GainApplied { get; }

    /// <summary>Seconds the sidechain held the music down; 0 when ducking was not part of the pass.</summary>
    public double DuckedSeconds { get; }

    /// <summary>Size of the file on disk, in bytes.</summary>
    public long FileSizeBytes { get; }

    /// <summary>Length of the written file in seconds.</summary>
    public double DurationSeconds => SampleRate > 0 ? Frames / (double)SampleRate : 0;

    /// <summary>The peak in dBFS, with silence floored at <see cref="AudioDuckingAndFadeLibrary.SilenceDbfs"/>.</summary>
    public double PeakDbfs => AudioDuckingAndFadeLibrary.ToDbfs(Peak);

    /// <summary>Whether the sidechain attenuated anything.</summary>
    public bool Ducked => DuckedSeconds > 0;
}

/// <summary>
/// Native, dependency-free audio finishing for movie cues: raised-cosine fades that start and end at
/// exactly silence, a voice-driven sidechain that steps background music down while someone speaks,
/// a seamless crossfade that joins two cues, and peak normalization to a target dBFS — all on plain
/// <c>float</c> samples, with WAV reading and writing for the file-shaped entry points.
/// <para>
/// The three envelope moves are the ones a cut needs before it sounds finished. A fade is a
/// raised cosine (<c>.5 − .5·cos πp</c>), which is horizontal at both ends, so the head joins the body
/// without a corner and the first frame is silent instead of a click. Ducking measures the voice file
/// frame by frame, compares its peak against a linear threshold, and moves the music's gain toward
/// <c>duckGainLinear</c> and back with separate attack and release time constants — one-pole moves,
/// where the gain covers 63% of the distance in the stated time, so the bed steps back under a line
/// instead of snapping. A crossfade uses cosine/sine gains whose squares sum to one: equal power, so
/// two unrelated cues keep their loudness through the join.
/// </para>
/// <para>
/// Nothing here is stochastic and nothing is uploaded: the same inputs always produce the same
/// samples, so a re-render is byte-identical and a test can compare exact figures. A file is written
/// in one move — a partial file never appears under the destination name — and the folder is created
/// when it is missing. Mono is a first-class layout: one channel in, one channel out, at every entry
/// point.
/// </para>
/// </summary>
public static class AudioDuckingAndFadeLibrary
{
    /// <summary>Lowest sample rate the library processes.</summary>
    public const int MinSampleRate = 8_000;

    /// <summary>Highest sample rate the library processes and writes.</summary>
    public const int MaxSampleRate = 192_000;

    /// <summary>Fewest channels a cue may carry.</summary>
    public const int MinChannels = 1;

    /// <summary>Most channels a cue may carry; a surround source is expected to be mixed down first.</summary>
    public const int MaxChannels = 2;

    /// <summary>Bytes of the canonical RIFF/WAVE header this writer always emits.</summary>
    public const int WavHeaderBytes = 44;

    /// <summary>Largest WAV the reader accepts, in bytes.</summary>
    public const long MaxWavBytes = 512L * 1024 * 1024;

    /// <summary>Hard ceiling on one cue, in interleaved samples, so a mistake cannot exhaust memory.</summary>
    public const int MaxSamples = 60_000_000;

    /// <summary>Longest fade a caller may ask for, in seconds.</summary>
    public const double MaxFadeSeconds = 60;

    /// <summary>Longest crossfade or voice offset a caller may ask for, in seconds.</summary>
    public const double MaxCrossfadeSeconds = 600;

    /// <summary>Longest attack or release time constant a caller may ask for, in seconds.</summary>
    public const double MaxTimeConstantSeconds = 5;

    /// <summary>Fade-in this library applies to a music bed when the caller does not say, in seconds.</summary>
    public const double DefaultFadeInSeconds = .5;

    /// <summary>Fade-out this library applies to a music bed when the caller does not say, in seconds.</summary>
    public const double DefaultFadeOutSeconds = 1;

    /// <summary>Voice level that counts as present, as a linear peak: 0.05 is about −26 dBFS.</summary>
    public const double DefaultThresholdLinear = .05;

    /// <summary>How far the music falls under a voice, as a linear gain: 0.25 is about −12 dB.</summary>
    public const double DefaultDuckGainLinear = .25;

    /// <summary>Attack time constant of the ducking envelope, in seconds.</summary>
    public const double DefaultAttackSeconds = .04;

    /// <summary>Release time constant of the ducking envelope, in seconds.</summary>
    public const double DefaultReleaseSeconds = .25;

    /// <summary>Peak a normalized cue lands on by default, in dBFS.</summary>
    public const double DefaultTargetPeakDbfs = -1;

    /// <summary>Lowest normalization target a caller may ask for, in dBFS.</summary>
    public const double MinTargetPeakDbfs = -60;

    /// <summary>Highest normalization target a caller may ask for, in dBFS.</summary>
    public const double MaxTargetPeakDbfs = 0;

    /// <summary>Most gain normalization applies, so an almost silent cue is not blown up.</summary>
    public const double MaxNormalizationGain = 1000;

    /// <summary>dBFS a silent buffer is reported at, so a summary is always a number.</summary>
    public const double SilenceDbfs = -120;

    // ---- The four moves, on samples already in memory ----

    /// <summary>
    /// Applies a raised-cosine fade-in and fade-out in place. The first and last frames become exactly
    /// silent and the ramps leave the body untouched, which is what stops a hard cut from clicking.
    /// <para>
    /// Both ramps are horizontal at their ends, so a fade longer than the cue keeps joining the body
    /// without a corner: each is clamped to the cue length and the two are combined by taking the
    /// smaller factor, so a cue shorter than the two fades together still gets a triangular envelope
    /// instead of a broken one.
    /// </para>
    /// </summary>
    /// <param name="samples">Interleaved samples, edited in place.</param>
    /// <param name="channels">1 for mono, 2 for stereo.</param>
    /// <param name="sampleRate">Samples per second per channel.</param>
    /// <param name="fadeInSeconds">Ramp at the head, 0 through <see cref="MaxFadeSeconds"/>; 0 disables it.</param>
    /// <param name="fadeOutSeconds">Ramp at the tail, 0 through <see cref="MaxFadeSeconds"/>; 0 disables it.</param>
    /// <exception cref="ArgumentException">The sample count is not a whole number of frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A layout or a fade length is outside its range.</exception>
    public static void ApplyCosineFades(float[] samples, int channels, int sampleRate,
        double fadeInSeconds, double fadeOutSeconds)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ValidateChannels(channels, nameof(channels));
        ValidateSampleRate(sampleRate, nameof(sampleRate));
        ValidateFrameMultiple(samples.Length, channels, nameof(samples));
        ValidateSeconds(fadeInSeconds, MaxFadeSeconds, nameof(fadeInSeconds), "A fade length");
        ValidateSeconds(fadeOutSeconds, MaxFadeSeconds, nameof(fadeOutSeconds), "A fade length");

        int frames = samples.Length / channels;
        if (frames == 0) return;
        int fadeInFrames = Math.Min(frames, FramesFor(fadeInSeconds, sampleRate));
        int fadeOutFrames = Math.Min(frames, FramesFor(fadeOutSeconds, sampleRate));
        for (int frame = 0; frame < frames; frame++)
        {
            double factor = 1;
            if (frame < fadeInFrames) factor = Math.Min(factor, CosineRamp(frame / (double)fadeInFrames));
            int fromEnd = frames - 1 - frame;
            if (fromEnd < fadeOutFrames) factor = Math.Min(factor, CosineRamp(fromEnd / (double)fadeOutFrames));
            if (factor >= 1) continue;

            float scale = (float)factor;
            int offset = frame * channels;
            for (int channel = 0; channel < channels; channel++) samples[offset + channel] *= scale;
        }
    }

    /// <summary>
    /// Steps background music down under a voice, in place. Every frame whose sidechain peak is above
    /// <paramref name="thresholdLinear"/> pulls the music toward <paramref name="duckGainLinear"/>;
    /// every frame below it lets the music come back. The move itself is one-pole smoothing with
    /// separate attack and release coefficients, which is what turns a hard on/off into a duck an ear
    /// reads as intentional.
    /// <para>
    /// The sidechain is read from its first frame, so a voice that starts later needs that silence in
    /// front of it — <see cref="DuckWav"/> does that from a voice offset. When the sidechain is shorter
    /// than the music, the frames past its end count as silence and the release takes the bed back up.
    /// </para>
    /// </summary>
    /// <param name="bgmSamples">Interleaved music, edited in place.</param>
    /// <param name="sidechainVoice">The voice that drives the duck, interleaved at <paramref name="sidechainChannels"/>.</param>
    /// <param name="channels">Channels per frame of the music: 1 for mono, 2 for stereo.</param>
    /// <param name="sampleRate">Samples per second per channel, shared by both signals.</param>
    /// <param name="thresholdLinear">Linear peak a voice frame must exceed to start a duck, 0–1.</param>
    /// <param name="duckGainLinear">Linear gain the music falls to while the voice is present, 0–1.</param>
    /// <param name="attackSeconds">One-pole time constant of the downward move; 0 drops instantly.</param>
    /// <param name="releaseSeconds">One-pole time constant of the upward move; 0 returns instantly.</param>
    /// <param name="sidechainChannels">Channels per frame of the voice: 1 for mono (the default), 2 for stereo.</param>
    /// <returns>What the pass measured: keyed frames, their seconds, and the lowest gain reached.</returns>
    /// <exception cref="ArgumentException">The sample count is not a whole number of frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A layout, a level or a time constant is outside its range.</exception>
    public static AutoDuckReport ApplyAutoDucking(float[] bgmSamples, ReadOnlySpan<float> sidechainVoice,
        int channels, int sampleRate, double thresholdLinear = DefaultThresholdLinear,
        double duckGainLinear = DefaultDuckGainLinear, double attackSeconds = DefaultAttackSeconds,
        double releaseSeconds = DefaultReleaseSeconds, int sidechainChannels = 1)
    {
        ArgumentNullException.ThrowIfNull(bgmSamples);
        ValidateChannels(channels, nameof(channels));
        ValidateSampleRate(sampleRate, nameof(sampleRate));
        ValidateFrameMultiple(bgmSamples.Length, channels, nameof(bgmSamples));
        ValidateChannels(sidechainChannels, nameof(sidechainChannels));
        ValidateFrameMultiple(sidechainVoice.Length, sidechainChannels, nameof(sidechainVoice));
        ValidateGain(thresholdLinear, nameof(thresholdLinear), "A ducking threshold");
        ValidateGain(duckGainLinear, nameof(duckGainLinear), "A ducking gain");
        ValidateSeconds(attackSeconds, MaxTimeConstantSeconds, nameof(attackSeconds), "A ducking attack");
        ValidateSeconds(releaseSeconds, MaxTimeConstantSeconds, nameof(releaseSeconds), "A ducking release");

        int frames = bgmSamples.Length / channels;
        if (frames == 0) return new AutoDuckReport(sampleRate, 0, 0, 1);

        double attack = TimeCoefficient(attackSeconds, sampleRate);
        double release = TimeCoefficient(releaseSeconds, sampleRate);
        double current = 1;
        double lowest = 1;
        int duckedFrames = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            double target = VoicePeak(sidechainVoice, frame, sidechainChannels) > thresholdLinear ? duckGainLinear : 1;
            if (target < 1) duckedFrames++;
            double coefficient = target < current ? attack : release;
            current += (target - current) * coefficient;
            if (current < lowest) lowest = current;

            float gain = (float)current;
            int offset = frame * channels;
            for (int channel = 0; channel < channels; channel++) bgmSamples[offset + channel] *= gain;
        }
        return new AutoDuckReport(sampleRate, frames, duckedFrames, lowest);
    }

    /// <summary>
    /// Joins two cues through a seamless overlap and returns the new buffer. The tail of the first and
    /// the head of the second are gained across the overlap with cosine/sine pairs whose squares sum to
    /// one, so the join keeps its energy instead of dipping in the middle, and the first overlapping
    /// frame is still entirely the first cue while the last is entirely the second — the joint is
    /// continuous at both ends.
    /// <para>
    /// The result is <c>first + second − overlap</c> frames long. An overlap of zero concatenates the
    /// two cues, and an overlap longer than either cue is clamped to the shorter one. Both spans share
    /// the same channel count and rate; <see cref="CrossfadeWavs"/> is the entry point that lines a
    /// mismatched pair up first.
    /// </para>
    /// </summary>
    /// <param name="clipA">Interleaved samples of the cue that plays first.</param>
    /// <param name="clipB">Interleaved samples of the cue that plays second.</param>
    /// <param name="channels">Channels per frame of both cues: 1 for mono, 2 for stereo.</param>
    /// <param name="sampleRate">Samples per second per channel.</param>
    /// <param name="crossfadeSeconds">Length of the overlap, 0 through <see cref="MaxCrossfadeSeconds"/>.</param>
    /// <exception cref="ArgumentException">A cue is not a whole number of frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The layout, the overlap or the result length is out of range.</exception>
    public static float[] CrossfadeConcat(ReadOnlySpan<float> clipA, ReadOnlySpan<float> clipB,
        int channels, int sampleRate, double crossfadeSeconds)
    {
        ValidateChannels(channels, nameof(channels));
        ValidateSampleRate(sampleRate, nameof(sampleRate));
        ValidateFrameMultiple(clipA.Length, channels, nameof(clipA));
        ValidateFrameMultiple(clipB.Length, channels, nameof(clipB));
        ValidateSeconds(crossfadeSeconds, MaxCrossfadeSeconds, nameof(crossfadeSeconds), "A crossfade length");

        int framesA = clipA.Length / channels;
        int framesB = clipB.Length / channels;
        int overlapFrames = Math.Min(FramesFor(crossfadeSeconds, sampleRate), Math.Min(framesA, framesB));
        long outputFrames = (long)framesA + framesB - overlapFrames;
        if (outputFrames * channels > MaxSamples)
            throw new ArgumentOutOfRangeException(nameof(clipB), outputFrames,
                $"The joined cue would run {outputFrames} frames, past the {MaxSamples}-sample limit.");

        var output = new float[outputFrames * channels];
        int split = framesA - overlapFrames;
        clipA[..(split * channels)].CopyTo(output);
        clipB[(overlapFrames * channels)..].CopyTo(output.AsSpan(framesA * channels));
        for (int frame = 0; frame < overlapFrames; frame++)
        {
            // The first overlapping frame is still the first cue and the last is already the second,
            // which is what makes the joint continuous at both ends; the cosine/sine pair keeps the
            // summed power at one, so an unrelated pair does not dip through the middle.
            double progress = overlapFrames <= 1 ? 1 : frame / (double)(overlapFrames - 1);
            double opening = Math.Cos(progress * Math.PI / 2);
            double closing = Math.Sin(progress * Math.PI / 2);
            int destination = (split + frame) * channels;
            int sourceA = destination;
            int sourceB = frame * channels;
            for (int channel = 0; channel < channels; channel++)
            {
                output[destination + channel] = (float)(clipA[sourceA + channel] * opening
                    + clipB[sourceB + channel] * closing);
            }
        }
        return output;
    }

    /// <summary>
    /// Scales a buffer in place so its loudest sample sits on <paramref name="targetPeakDbfs"/>, and
    /// returns the gain it applied. One gain reaches every sample, so the cue keeps its shape and the
    /// caller can read the new peak back with <see cref="MeasurePeak"/>.
    /// <para>
    /// A buffer that is already silent stays silent and reports a gain of 1 rather than an infinite
    /// one, and an almost silent buffer is not blown up past <see cref="MaxNormalizationGain"/>
    /// (+60 dB), which would turn dither into noise. A non-finite sample is not measured, so it cannot
    /// make the peak unreadable; the 16-bit writer turns it into silence.
    /// </para>
    /// </summary>
    /// <param name="samples">Interleaved samples, edited in place.</param>
    /// <param name="targetPeakDbfs">Peak to land on, <see cref="MinTargetPeakDbfs"/> through <see cref="MaxTargetPeakDbfs"/>.</param>
    /// <returns>The linear gain that was applied; 1 when the buffer is silent or already on target.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The target is not a finite dBFS value in range.</exception>
    public static double NormalizePeakDb(float[] samples, double targetPeakDbfs = DefaultTargetPeakDbfs)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (!double.IsFinite(targetPeakDbfs)
            || targetPeakDbfs < MinTargetPeakDbfs || targetPeakDbfs > MaxTargetPeakDbfs)
            throw new ArgumentOutOfRangeException(nameof(targetPeakDbfs), targetPeakDbfs,
                $"A normalization target must be {MinTargetPeakDbfs}–{MaxTargetPeakDbfs} dBFS.");

        double peak = MeasurePeak(samples);
        if (peak <= 0) return 1;
        double gain = Math.Min(FromDbfs(targetPeakDbfs) / peak, MaxNormalizationGain);
        float scale = (float)gain;
        for (int i = 0; i < samples.Length; i++) samples[i] *= scale;
        return gain;
    }

    // ---- The same four moves over WAV files ----

    /// <summary>
    /// Reads a PCM or IEEE-float WAV and keeps the channel count it was recorded at, so a mono cue
    /// stays mono instead of being widened into a stereo file nobody asked for.
    /// </summary>
    /// <exception cref="ArgumentException">The path is empty or not a path.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not a WAV layout this library can read.</exception>
    public static AudioWave ReadWav(string wavPath)
    {
        string fullPath = ResolveWavPath(wavPath, nameof(wavPath));
        using var stream = OpenWav(fullPath);
        if (!TryReadWavLayout(stream, out var layout, out string problem))
            throw new InvalidDataException($"'{wavPath}' is not a PCM WAV this library can read: {problem}.");
        return DecodeWav(stream, layout);
    }

    /// <summary>Reads a WAV, reporting a bad path or a bad layout as <c>false</c> instead of a throw.</summary>
    public static bool TryReadWav(string wavPath, out AudioWave? wave)
    {
        try
        {
            wave = ReadWav(wavPath);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException
            or UnauthorizedAccessException or NotSupportedException)
        {
            wave = null;
            return false;
        }
    }

    /// <summary>
    /// Writes interleaved samples as 16-bit PCM RIFF/WAVE at their own channel count: a canonical
    /// 44-byte header and a sample rate every editor, phone and ffmpeg reads without a decoder.
    /// Samples are clamped to full scale, rounded away from zero, and a non-finite sample becomes
    /// silence. The folder is created, and the file appears at <paramref name="outputWavPath"/> in one
    /// move.
    /// </summary>
    /// <exception cref="ArgumentException">The path or the frame count is not usable.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A layout or a sample rate is outside its range.</exception>
    public static void WriteWav(string outputWavPath, ReadOnlySpan<float> samples, int channels, int sampleRate)
    {
        ValidateOutputPath(outputWavPath);
        ValidateChannels(channels, nameof(channels));
        ValidateSampleRate(sampleRate, nameof(sampleRate));
        ValidateFrameMultiple(samples.Length, channels, nameof(samples));

        string destination = Path.GetFullPath(outputWavPath);
        string folder = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException($"'{outputWavPath}' has no folder.", nameof(outputWavPath));
        Directory.CreateDirectory(folder);
        string partial = PartialPath(destination);
        try
        {
            using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                WriteRiffHeader(stream, sampleRate, channels, samples.Length / channels);
                Span<byte> buffer = stackalloc byte[2_048];
                WritePcm16(stream, samples, buffer);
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
    /// Fades one WAV at both ends and writes the result, keeping its channel count and rate.
    /// </summary>
    /// <param name="outputWavPath">Destination .wav file; its folder is created and an existing file is replaced in one move.</param>
    /// <param name="inputWavPath">Source .wav file.</param>
    /// <param name="fadeInSeconds">Ramp at the head; 0 disables it.</param>
    /// <param name="fadeOutSeconds">Ramp at the tail; 0 disables it.</param>
    public static AudioFinishResult FadeWav(string outputWavPath, string inputWavPath,
        double fadeInSeconds = DefaultFadeInSeconds, double fadeOutSeconds = DefaultFadeOutSeconds)
    {
        ValidateOutputPath(outputWavPath);
        var wave = ReadWav(inputWavPath);
        ApplyCosineFades(wave.Samples, wave.Channels, wave.SampleRate, fadeInSeconds, fadeOutSeconds);
        return Finish(AudioFinishOperation.CosineFade, outputWavPath, wave, 1, 0);
    }

    /// <summary>
    /// Ducks one music bed under one voice file and writes the finished cue: the bed is pulled down
    /// while the voice is above the threshold, the head and tail are faded, and the peak is optionally
    /// normalized — the three moves a music cue needs in the order an ear expects them, so the
    /// normalization measures the bed at the level it will sit at, not the level it started at.
    /// <para>
    /// The voice may be mono or stereo and may run at another rate: it is resampled onto the bed's
    /// rate linearly. <paramref name="voiceOffsetSeconds"/> places the first word on the bed, so a
    /// narration take that starts at 1.2 s ducks the bed from 1.2 s and not from the top of the file.
    /// </para>
    /// </summary>
    /// <param name="outputWavPath">Destination .wav file; its folder is created and an existing file is replaced in one move.</param>
    /// <param name="bgmWavPath">The music bed.</param>
    /// <param name="voiceWavPath">The voice that drives the duck; mono or stereo, any supported rate.</param>
    /// <param name="thresholdLinear">Linear peak a voice frame must exceed to start a duck, 0–1.</param>
    /// <param name="duckGainLinear">Linear gain the bed falls to while the voice is present, 0–1.</param>
    /// <param name="attackSeconds">One-pole time constant of the downward move; 0 drops instantly.</param>
    /// <param name="releaseSeconds">One-pole time constant of the upward move; 0 returns instantly.</param>
    /// <param name="fadeInSeconds">Ramp at the head of the bed, applied after ducking; 0 disables it.</param>
    /// <param name="fadeOutSeconds">Ramp at the tail of the bed, applied after ducking; 0 disables it.</param>
    /// <param name="voiceOffsetSeconds">Where the voice starts on the bed; 0 starts it on the first frame.</param>
    /// <param name="normalizePeakDbfs">Peak to normalize to, or <c>null</c> to leave the level alone.</param>
    public static AudioFinishResult DuckWav(string outputWavPath, string bgmWavPath, string voiceWavPath,
        double thresholdLinear = DefaultThresholdLinear, double duckGainLinear = DefaultDuckGainLinear,
        double attackSeconds = DefaultAttackSeconds, double releaseSeconds = DefaultReleaseSeconds,
        double fadeInSeconds = 0, double fadeOutSeconds = 0, double voiceOffsetSeconds = 0,
        double? normalizePeakDbfs = null)
    {
        ValidateOutputPath(outputWavPath);
        ValidateSeconds(voiceOffsetSeconds, MaxCrossfadeSeconds, nameof(voiceOffsetSeconds), "A voice offset");
        var bed = ReadWav(bgmWavPath);
        var voice = ReadWav(voiceWavPath);

        float[] sidechain = Resample(voice.Samples, voice.Channels, voice.SampleRate, bed.SampleRate);
        int shiftFrames = FramesFor(voiceOffsetSeconds, bed.SampleRate);
        if (shiftFrames >= bed.Frames)
        {
            // The whole take starts past the end of the bed, so it cannot key anything.
            sidechain = [];
        }
        else if (shiftFrames > 0)
        {
            var shifted = new float[sidechain.Length + shiftFrames * voice.Channels];
            Array.Copy(sidechain, 0, shifted, shiftFrames * voice.Channels, sidechain.Length);
            sidechain = shifted;
        }

        var ducking = ApplyAutoDucking(bed.Samples, sidechain, bed.Channels, bed.SampleRate,
            thresholdLinear, duckGainLinear, attackSeconds, releaseSeconds, voice.Channels);
        ApplyCosineFades(bed.Samples, bed.Channels, bed.SampleRate, fadeInSeconds, fadeOutSeconds);
        double gain = normalizePeakDbfs is { } target ? NormalizePeakDb(bed.Samples, target) : 1;
        return Finish(AudioFinishOperation.AutoDucking, outputWavPath, bed, gain, ducking.DuckedSeconds);
    }

    /// <summary>
    /// Joins two WAVs through a seamless overlap and writes the result. The two may differ in channel
    /// count and rate: mono is widened to stereo when the other file is stereo, and the second file is
    /// linearly resampled onto the first one's rate, so the join never drifts.
    /// </summary>
    /// <param name="outputWavPath">Destination .wav file; its folder is created and an existing file is replaced in one move.</param>
    /// <param name="firstWavPath">The cue that plays first; its rate and width set the result's.</param>
    /// <param name="secondWavPath">The cue that plays second.</param>
    /// <param name="crossfadeSeconds">Length of the overlap; 0 concatenates the two files.</param>
    public static AudioFinishResult CrossfadeWavs(string outputWavPath, string firstWavPath, string secondWavPath,
        double crossfadeSeconds = .25)
    {
        ValidateOutputPath(outputWavPath);
        var first = ReadWav(firstWavPath);
        var second = ReadWav(secondWavPath);
        int channels = Math.Max(first.Channels, second.Channels);
        int sampleRate = first.SampleRate;
        var joined = CrossfadeConcat(
            Conform(first, channels, sampleRate),
            Conform(second, channels, sampleRate),
            channels, sampleRate, crossfadeSeconds);
        var wave = new AudioWave(joined, channels, sampleRate);
        return Finish(AudioFinishOperation.Crossfade, outputWavPath, wave, 1, 0);
    }

    /// <summary>
    /// Normalizes one WAV to a target peak and writes the result, keeping its channel count and rate.
    /// </summary>
    /// <param name="outputWavPath">Destination .wav file; its folder is created and an existing file is replaced in one move.</param>
    /// <param name="inputWavPath">Source .wav file.</param>
    /// <param name="targetPeakDbfs">Peak to land on, <see cref="MinTargetPeakDbfs"/> through <see cref="MaxTargetPeakDbfs"/>.</param>
    public static AudioFinishResult NormalizeWavPeakDb(string outputWavPath, string inputWavPath,
        double targetPeakDbfs = DefaultTargetPeakDbfs)
    {
        ValidateOutputPath(outputWavPath);
        var wave = ReadWav(inputWavPath);
        double gain = NormalizePeakDb(wave.Samples, targetPeakDbfs);
        return Finish(AudioFinishOperation.PeakNormalize, outputWavPath, wave, gain, 0);
    }

    // ---- Levels ----

    /// <summary>An amplitude as dBFS, with silence floored at <see cref="SilenceDbfs"/> so a summary stays a number.</summary>
    public static double ToDbfs(double amplitude) =>
        double.IsFinite(amplitude) && amplitude > 0 ? Math.Max(SilenceDbfs, 20 * Math.Log10(amplitude)) : SilenceDbfs;

    /// <summary>A dBFS figure as a linear amplitude.</summary>
    public static double FromDbfs(double dbfs) => Math.Pow(10, dbfs / 20);

    /// <summary>The largest absolute sample in an interleaved buffer, ignoring samples that are not finite.</summary>
    public static double MeasurePeak(ReadOnlySpan<float> samples)
    {
        double peak = 0;
        foreach (float sample in samples)
        {
            if (!float.IsFinite(sample)) continue;
            double magnitude = Math.Abs(sample);
            if (magnitude > peak) peak = magnitude;
        }
        return peak;
    }

    // ---- The shared engine ----

    /// <summary>Writes the buffer, measures it, and packages what a caller can report about the file.</summary>
    private static AudioFinishResult Finish(AudioFinishOperation operation, string outputWavPath, AudioWave wave,
        double gainApplied, double duckedSeconds)
    {
        WriteWav(outputWavPath, wave.Samples, wave.Channels, wave.SampleRate);
        string fullPath = Path.GetFullPath(outputWavPath);
        return new AudioFinishResult(operation, fullPath, wave.SampleRate, wave.Channels, wave.Frames,
            MeasurePeak(wave.Samples), gainApplied, duckedSeconds, new FileInfo(fullPath).Length);
    }

    /// <summary>The peak one voice frame carries, taken across its channels; silence past the take's end.</summary>
    private static double VoicePeak(ReadOnlySpan<float> voice, int frame, int channels)
    {
        int offset = frame * channels;
        if (offset >= voice.Length) return 0;
        double peak = 0;
        int available = Math.Min(channels, voice.Length - offset);
        for (int channel = 0; channel < available; channel++)
        {
            float sample = voice[offset + channel];
            if (!float.IsFinite(sample)) continue;
            double magnitude = Math.Abs(sample);
            if (magnitude > peak) peak = magnitude;
        }
        return peak;
    }

    /// <summary>
    /// One cue at the channel count and rate a join runs at: mono is widened, stereo is kept or
    /// averaged down, and a clip recorded at another rate is resampled linearly.
    /// </summary>
    private static float[] Conform(AudioWave wave, int channels, int sampleRate)
    {
        if (wave.Channels == channels && wave.SampleRate == sampleRate) return wave.Samples;
        return Resample(ToChannels(wave.Samples, wave.Channels, channels), channels, wave.SampleRate, sampleRate);
    }

    /// <summary>Mono to stereo duplicates each sample; stereo to mono averages the pair.</summary>
    private static float[] ToChannels(ReadOnlySpan<float> samples, int sourceChannels, int targetChannels)
    {
        if (sourceChannels == targetChannels) return samples.ToArray();
        int frames = samples.Length / sourceChannels;
        var output = new float[frames * targetChannels];
        if (sourceChannels == 1)
        {
            for (int frame = 0; frame < frames; frame++) output[frame * 2] = output[frame * 2 + 1] = samples[frame];
            return output;
        }
        for (int frame = 0; frame < frames; frame++)
            output[frame] = (float)((samples[frame * 2] + samples[frame * 2 + 1]) * .5);
        return output;
    }

    /// <summary>
    /// Copies a clip at another rate with linear interpolation, which is the whole resampler: a bed at
    /// 48 kHz and a take at 44.1 kHz line up on one grid without a filter package. A clip already at
    /// the target rate is returned as a copy rather than resampled.
    /// </summary>
    private static float[] Resample(ReadOnlySpan<float> samples, int channels, int sourceRate, int targetRate)
    {
        if (sourceRate == targetRate) return samples.ToArray();
        int frames = samples.Length / channels;
        if (frames == 0) return [];
        long targetFrames = Math.Max(1, (long)Math.Round(frames * (double)targetRate / sourceRate,
            MidpointRounding.AwayFromZero));
        if (targetFrames * channels > MaxSamples)
            throw new ArgumentOutOfRangeException(nameof(targetRate), targetFrames,
                $"Resampling would produce {targetFrames} frames, past the {MaxSamples}-sample limit.");

        var output = new float[targetFrames * channels];
        double step = sourceRate / (double)targetRate;
        int lastFrame = (frames - 1) * channels;
        for (int frame = 0; frame < targetFrames; frame++)
        {
            double position = frame * step;
            int destination = frame * channels;
            if (position >= frames - 1)
            {
                // The tail holds the last frame instead of reading past the clip; at 44.1 to 48 kHz
                // that is at most one frame of length, far below anything audible.
                samples.Slice(lastFrame, channels).CopyTo(output.AsSpan(destination));
                continue;
            }
            int index = (int)position;
            double fraction = position - index;
            int low = index * channels;
            int high = low + channels;
            for (int channel = 0; channel < channels; channel++)
                output[destination + channel] = (float)(samples[low + channel]
                    + (samples[high + channel] - samples[low + channel]) * fraction);
        }
        return output;
    }

    /// <summary>The per-frame share of a one-pole move that covers 63% of the distance in the given time.</summary>
    private static double TimeCoefficient(double seconds, int sampleRate) =>
        seconds <= 0 ? 1 : 1 - Math.Exp(-1.0 / (seconds * sampleRate));

    /// <summary>A raised-cosine ramp: 0 at silence, 1 at unity, horizontal at both ends.</summary>
    private static double CosineRamp(double progress) => .5 - .5 * Math.Cos(Math.PI * Math.Clamp(progress, 0, 1));

    /// <summary>The frame a length in seconds lands on, rounded to the nearest sample.</summary>
    private static int FramesFor(double seconds, int sampleRate) =>
        seconds <= 0 ? 0 : (int)Math.Round(seconds * sampleRate, MidpointRounding.AwayFromZero);

    // ---- WAV reading ----

    /// <summary>One parsed WAV header: what the data chunk holds, and where it starts.</summary>
    private readonly record struct WavLayout(int SampleRate, int Channels, int BitsPerSample, bool IsFloat,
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
    private static bool TryReadWavLayout(Stream stream, out WavLayout layout, out string problem)
    {
        layout = default;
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
        if (channels is < MinChannels or > MaxChannels)
        {
            problem = $"{channels} channels is outside {MinChannels}–{MaxChannels}; mono or stereo only";
            return false;
        }
        if (sampleRate is < MinSampleRate or > MaxSampleRate)
        {
            problem = $"{sampleRate} Hz is outside {MinSampleRate}–{MaxSampleRate} Hz";
            return false;
        }
        int frameStride = channels * (bitsPerSample / 8);
        if (dataLength < frameStride)
        {
            problem = "the data chunk holds no complete frame";
            return false;
        }

        layout = new WavLayout(sampleRate, channels, bitsPerSample, formatTag == 3, dataOffset, dataLength);
        int frames = layout.Frames;
        if ((long)frames * layout.Channels > MaxSamples)
        {
            problem = $"the file holds {frames} frames, past the {MaxSamples}-sample limit";
            return false;
        }
        return true;
    }

    /// <summary>
    /// Decodes the data chunk of an already parsed WAV in 64 KiB blocks, writing the clip's own
    /// interleaved layout straight away so one cue costs its buffer and no intermediate image of the
    /// file.
    /// </summary>
    private static AudioWave DecodeWav(Stream stream, in WavLayout layout)
    {
        int frames = layout.Frames;
        int channels = layout.Channels;
        var samples = new float[frames * channels];
        int frameStride = layout.FrameStride;
        int framesPerBlock = Math.Max(1, Math.Min(frames, (1 << 16) / frameStride));
        var block = new byte[framesPerBlock * frameStride];
        int decoded = 0;
        while (decoded < frames)
        {
            int count = Math.Min(framesPerBlock, frames - decoded);
            int bytes = count * frameStride;
            stream.Position = layout.DataOffset + (long)decoded * frameStride;
            stream.ReadExactly(block.AsSpan(0, bytes));
            for (int frame = 0; frame < count; frame++)
            {
                int offset = frame * frameStride;
                int destination = (decoded + frame) * channels;
                for (int channel = 0; channel < channels; channel++)
                {
                    samples[destination + channel] = ReadSample(block.AsSpan(offset + channel * layout.BytesPerSample),
                        layout);
                }
            }
            decoded += count;
        }
        return new AudioWave(samples, channels, layout.SampleRate);
    }

    /// <summary>One sample of any supported layout, normalized to the engine's float convention.</summary>
    private static float ReadSample(ReadOnlySpan<byte> raw, in WavLayout layout)
    {
        if (layout.IsFloat)
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(raw);
            return float.IsFinite(value) ? value : 0f;
        }
        return layout.BitsPerSample switch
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

    // ---- WAV writing ----

    /// <summary>
    /// The canonical 44-byte header: RIFF/WAVE, one 16-byte PCM <c>fmt</c> chunk at the clip's channel
    /// count and 16 bits, then a <c>data</c> chunk whose size is the exact byte count that follows.
    /// Sizes are written up front from the known frame count, so the file never needs to be patched.
    /// </summary>
    private static void WriteRiffHeader(Stream stream, int sampleRate, int channels, int frames)
    {
        int blockAlign = channels * 2;
        int dataBytes = checked(frames * blockAlign);
        Span<byte> header = stackalloc byte[WavHeaderBytes];
        WriteAscii(header, 0, "RIFF");
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], 36 + dataBytes);
        WriteAscii(header, 8, "WAVE");
        WriteAscii(header, 12, "fmt ");
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);                       // PCM format chunk size
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1);                        // WAVE_FORMAT_PCM
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], sampleRate * blockAlign);  // byte rate
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], (short)blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], 16);                       // bits per sample
        WriteAscii(header, 36, "data");
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], dataBytes);
        stream.Write(header);
    }

    private static void WriteAscii(Span<byte> destination, int offset, string text)
    {
        for (int i = 0; i < text.Length; i++) destination[offset + i] = (byte)text[i];
    }

    private static void WritePcm16(Stream stream, ReadOnlySpan<float> samples, Span<byte> buffer)
    {
        int index = 0;
        while (index < samples.Length)
        {
            int count = Math.Min(buffer.Length / 2, samples.Length - index);
            for (int i = 0; i < count; i++)
                BinaryPrimitives.WriteInt16LittleEndian(buffer.Slice(i * 2, 2), ToPcm16(samples[index + i]));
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

    private static FileStream OpenWav(string fullPath) =>
        new(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);

    private static void ValidateChannels(int channels, string parameterName)
    {
        if (channels is < MinChannels or > MaxChannels)
            throw new ArgumentOutOfRangeException(parameterName, channels,
                $"A layout has {MinChannels}–{MaxChannels} channels (mono or stereo).");
    }

    private static void ValidateSampleRate(int sampleRate, string parameterName)
    {
        if (sampleRate < MinSampleRate || sampleRate > MaxSampleRate)
            throw new ArgumentOutOfRangeException(parameterName, sampleRate,
                $"A sample rate must be {MinSampleRate}–{MaxSampleRate} Hz.");
    }

    private static void ValidateFrameMultiple(int sampleCount, int channels, string parameterName)
    {
        if (sampleCount % channels != 0)
            throw new ArgumentException($"Interleaved audio needs a whole number of {channels}-channel frames; "
                + $"{sampleCount} samples does not divide by {channels}.", parameterName);
    }

    private static void ValidateGain(double gain, string parameterName, string what)
    {
        if (!double.IsFinite(gain) || gain < 0 || gain > 1)
            throw new ArgumentOutOfRangeException(parameterName, gain, $"{what} must be a linear gain 0–1.");
    }

    private static void ValidateSeconds(double seconds, double maximum, string parameterName, string what)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || seconds > maximum)
            throw new ArgumentOutOfRangeException(parameterName, seconds,
                $"{what} must be 0–{maximum:0.###} seconds.");
    }

    private static string PartialPath(string destination) =>
        Path.Combine(Path.GetDirectoryName(destination) ?? ".",
            $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.part");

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
