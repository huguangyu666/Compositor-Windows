namespace Compositor.Core;

/// <summary>Which interpolation kernel <c>ResampleSpeed</c> uses.</summary>
public enum AudioResampleInterpolation
{
    /// <summary>A straight line between the two neighboring frames: the cheapest and the most predictable.</summary>
    Linear,

    /// <summary>
    /// Catmull-Rom through four frames. Smoother on a sustained tone, and it can overshoot a transient,
    /// which the 16-bit writer clamps at full scale.
    /// </summary>
    Cubic,
}

/// <summary>Which of the four time moves produced a file.</summary>
public enum AudioSpeedOperation
{
    /// <summary>A playback-rate change: faster and shorter, or slower and longer.</summary>
    Speed,

    /// <summary>A frame-accurate reverse, for reverse cymbals, inhales and impacts.</summary>
    Reverse,

    /// <summary>One cue tiled with a short crossfade at every seam.</summary>
    Loop,

    /// <summary>Leading and trailing silence removed, frame-aligned.</summary>
    TrimSilence,
}

/// <summary>
/// The finished file: what was written, plus the frame counts and peak measured on the samples that
/// went into it. <see cref="Peak"/> describes the buffer before 16-bit quantization, which moves a
/// sample by at most half a least-significant bit; a cubic overshoot can push a sample past full
/// scale before the writer clamps it, so the reported peak may read above 1 on a transient.
/// </summary>
public sealed class AudioSpeedResult
{
    internal AudioSpeedResult(AudioSpeedOperation operation, string outputPath, int sampleRate, int channels,
        int sourceFrames, int frames, double speedRatio, int repeatCount, int crossfadeFrames,
        double peak, long fileSizeBytes)
    {
        Operation = operation;
        OutputPath = outputPath;
        SampleRate = sampleRate;
        Channels = channels;
        SourceFrames = sourceFrames;
        Frames = frames;
        SpeedRatio = speedRatio;
        RepeatCount = repeatCount;
        CrossfadeFrames = crossfadeFrames;
        Peak = peak;
        FileSizeBytes = fileSizeBytes;
    }

    /// <summary>Which of the four time moves produced the file.</summary>
    public AudioSpeedOperation Operation { get; }

    /// <summary>The absolute path that was written.</summary>
    public string OutputPath { get; }

    /// <summary>Samples per second per channel.</summary>
    public int SampleRate { get; }

    /// <summary>Channels per frame of the result: 1 for mono, 2 for stereo.</summary>
    public int Channels { get; }

    /// <summary>Frames in the source; for a speed pass this is the length before the rate change.</summary>
    public int SourceFrames { get; }

    /// <summary>Frames in the written file.</summary>
    public int Frames { get; }

    /// <summary>Playback rate applied by a speed pass; 1 for every other operation.</summary>
    public double SpeedRatio { get; }

    /// <summary>Copies tiled by a loop pass; 1 for every other operation.</summary>
    public int RepeatCount { get; }

    /// <summary>Frames each loop seam overlapped; 0 when there was no seam.</summary>
    public int CrossfadeFrames { get; }

    /// <summary>The largest absolute sample written, before quantization.</summary>
    public double Peak { get; }

    /// <summary>Length of the written file in seconds.</summary>
    public double DurationSeconds => SampleRate > 0 ? Frames / (double)SampleRate : 0;

    /// <summary>Length of the source in seconds.</summary>
    public double SourceDurationSeconds => SampleRate > 0 ? SourceFrames / (double)SampleRate : 0;

    /// <summary>The peak in dBFS, with silence floored at <see cref="AudioDuckingAndFadeLibrary.SilenceDbfs"/>.</summary>
    public double PeakDbfs => AudioDuckingAndFadeLibrary.ToDbfs(Peak);

    /// <summary>Length of the written WAV in bytes, header included.</summary>
    public long FileSizeBytes { get; }
}

/// <summary>
/// Native, dependency-free time shaping for movie cues: linear or cubic playback-rate resampling that
/// makes a cue faster and shorter or slower and longer, a frame-accurate reverse for a reverse cymbal
/// or an inhale, a seamless loop that tiles one cue with a short crossfade at every seam, and a trim
/// that removes leading and trailing silence — all on plain <c>float</c> samples, with WAV reading and
/// writing for the file-shaped entry points.
/// <para>
/// The resampler maps output frame <c>i</c> to source position <c>i × speedRatio</c> on the same
/// channel grid for every channel, so a stereo take never drifts between left and right and its width
/// is preserved. <see cref="AudioResampleInterpolation.Linear"/> reads the two frames around the
/// position; <see cref="AudioResampleInterpolation.Cubic"/> reads the two on each side through a
/// Catmull-Rom kernel, which is smoother on sustained material and can overshoot a transient (the
/// 16-bit writer clamps at full scale). A reverse swaps whole frames, never channels. A loop tiles
/// the cue <c>repeatCount</c> times and overlaps each join by a short equal-gain crossfade, so a
/// correlated loop keeps its level instead of pumping through the seam; the result is
/// <c>frames × repeatCount − seam × (repeatCount − 1)</c> frames long. A trim keeps every frame from
/// the first to the last whose peak is above the threshold, so interior silence is untouched.
/// </para>
/// <para>
/// Nothing here is stochastic and nothing is uploaded: the same inputs always produce the same
/// samples, so a re-render is byte-identical and a test can compare exact figures. WAV reading and
/// writing reuse <see cref="AudioDuckingAndFadeLibrary"/>'s RIFF/WAVE engine, so 8/16/24/32-bit PCM
/// and 32-bit float are read and 16-bit PCM is written at the cue's own channel count and rate, in
/// one move. Mono is a first-class layout: one channel in, one channel out, at every entry point.
/// </para>
/// </summary>
public static class AudioPitchAndSpeedLibrary
{
    /// <summary>Lowest sample rate the library processes, shared with the WAV reader.</summary>
    public const int MinSampleRate = AudioDuckingAndFadeLibrary.MinSampleRate;

    /// <summary>Highest sample rate the library processes, shared with the WAV reader.</summary>
    public const int MaxSampleRate = AudioDuckingAndFadeLibrary.MaxSampleRate;

    /// <summary>Fewest channels a cue may carry.</summary>
    public const int MinChannels = AudioDuckingAndFadeLibrary.MinChannels;

    /// <summary>Most channels a cue may carry; a surround source is expected to be mixed down first.</summary>
    public const int MaxChannels = AudioDuckingAndFadeLibrary.MaxChannels;

    /// <summary>Hard ceiling on one cue, in interleaved samples, so a mistake cannot exhaust memory.</summary>
    public const int MaxSamples = AudioDuckingAndFadeLibrary.MaxSamples;

    /// <summary>Slowest playback rate a caller may ask for: a quarter speed, four times the length.</summary>
    public const double MinSpeedRatio = .25;

    /// <summary>Fastest playback rate a caller may ask for: four times speed, a quarter of the length.</summary>
    public const double MaxSpeedRatio = 4;

    /// <summary>Playback rate that leaves the cue unchanged, the default for a speed pass.</summary>
    public const double DefaultSpeedRatio = 1;

    /// <summary>Kernel a speed pass uses when the caller does not name one: cubic.</summary>
    public const AudioResampleInterpolation DefaultInterpolation = AudioResampleInterpolation.Cubic;

    /// <summary>Fewest times a loop may tile its cue.</summary>
    public const int MinRepeatCount = 1;

    /// <summary>Most times a loop may tile its cue before the sample ceiling refuses it.</summary>
    public const int MaxRepeatCount = 1_000;

    /// <summary>Copies a loop tiles when the caller does not say: two, so one seam is crossfaded.</summary>
    public const int DefaultRepeatCount = 2;

    /// <summary>Shortest crossfade a loop seam can have: none, which concatenates the copies.</summary>
    public const double MinCrossfadeSeconds = 0;

    /// <summary>Longest crossfade a loop seam may use, in seconds.</summary>
    public const double MaxCrossfadeSeconds = 10;

    /// <summary>Crossfade a loop seam uses when the caller does not say, in seconds.</summary>
    public const double DefaultCrossfadeSeconds = .02;

    /// <summary>Linear peak that still counts as silence when a trim does not name one: 0.005 is about −46 dBFS.</summary>
    public const double DefaultSilenceThresholdLinear = .005;

    // ---- The four moves, on samples already in memory ----

    /// <summary>
    /// Changes the playback rate of a cue and returns the new buffer. A ratio above 1 plays faster and
    /// shortens the cue; below 1 plays slower and lengthens it. Output frame <c>i</c> reads source
    /// position <c>i × speedRatio</c>, and every channel is read at that same position, so a stereo
    /// take keeps its alignment and its two channels never swap.
    /// <para>
    /// The length is <c>round(frames / speedRatio)</c>, at least one frame for a non-empty cue: 2x
    /// halves an even-length cue exactly and 0.5x doubles any cue exactly. A position past the last
    /// frame holds that frame instead of reading off the end, so a slowed cue's tail is the original
    /// tail rather than silence. <see cref="AudioResampleInterpolation.Cubic"/> is the default because
    /// it keeps a sustained tone smoother; ask for <see cref="AudioResampleInterpolation.Linear"/> when
    /// the original shape matters more than smoothness.
    /// </para>
    /// </summary>
    /// <param name="samples">Interleaved samples, read but not edited.</param>
    /// <param name="channels">1 for mono, 2 for stereo.</param>
    /// <param name="speedRatio">Playback rate, <see cref="MinSpeedRatio"/> through <see cref="MaxSpeedRatio"/>.</param>
    /// <returns>A new interleaved buffer at the target length; empty for an empty cue.</returns>
    /// <exception cref="ArgumentException">The sample count is not a whole number of frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The layout, the ratio or the result length is out of range.</exception>
    public static float[] ResampleSpeed(ReadOnlySpan<float> samples, int channels, double speedRatio) =>
        ResampleSpeed(samples, channels, speedRatio, DefaultInterpolation);

    /// <summary>
    /// The same rate change with an explicit interpolation kernel. See the three-parameter overload for
    /// the length rule, the clamp at the tail and why cubic is the default.
    /// </summary>
    /// <param name="samples">Interleaved samples, read but not edited.</param>
    /// <param name="channels">1 for mono, 2 for stereo.</param>
    /// <param name="speedRatio">Playback rate, <see cref="MinSpeedRatio"/> through <see cref="MaxSpeedRatio"/>.</param>
    /// <param name="interpolation">Kernel that reads between frames.</param>
    /// <returns>A new interleaved buffer at the target length; empty for an empty cue.</returns>
    /// <exception cref="ArgumentException">The sample count is not a whole number of frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The layout, the ratio or the result length is out of range.</exception>
    public static float[] ResampleSpeed(ReadOnlySpan<float> samples, int channels, double speedRatio,
        AudioResampleInterpolation interpolation)
    {
        ValidateChannels(channels, nameof(channels));
        ValidateSpeedRatio(speedRatio);
        ValidateInterpolation(interpolation, nameof(interpolation));
        ValidateFrameMultiple(samples.Length, channels, nameof(samples));

        int frames = samples.Length / channels;
        if (frames == 0) return [];

        long targetFrames = Math.Max(1,
            (long)Math.Round(frames / speedRatio, MidpointRounding.AwayFromZero));
        if (targetFrames * channels > MaxSamples)
            throw new ArgumentOutOfRangeException(nameof(speedRatio), targetFrames,
                $"The rate change would produce {targetFrames} frames, past the {MaxSamples}-sample limit.");

        var output = new float[targetFrames * channels];
        int lastFrame = frames - 1;
        for (int frame = 0; frame < targetFrames; frame++)
        {
            // The source position this output frame reads, clamped so a slowed tail holds the last
            // sample instead of running past the cue.
            double position = Math.Min(frame * speedRatio, lastFrame);
            int index = (int)position;
            double fraction = position - index;
            int destination = frame * channels;
            int low = index * channels;
            if (fraction <= 0)
            {
                // An exact source frame is copied rather than evaluated, so a 2x pass is bit-exact
                // on the frames it lands on and a test can compare them without a tolerance.
                samples.Slice(low, channels).CopyTo(output.AsSpan(destination));
                continue;
            }
            if (interpolation == AudioResampleInterpolation.Linear)
            {
                int high = Math.Min(index + 1, lastFrame) * channels;
                for (int channel = 0; channel < channels; channel++)
                    output[destination + channel] = (float)(samples[low + channel]
                        + (samples[high + channel] - samples[low + channel]) * fraction);
                continue;
            }

            // Catmull-Rom reads one frame on each side; at an edge the same frame is repeated, the
            // standard clamp that keeps the kernel inside the cue instead of inventing samples.
            int before = Math.Max(index - 1, 0) * channels;
            int after = Math.Min(index + 1, lastFrame) * channels;
            int afterTwo = Math.Min(index + 2, lastFrame) * channels;
            for (int channel = 0; channel < channels; channel++)
            {
                double y0 = samples[before + channel];
                double y1 = samples[low + channel];
                double y2 = samples[after + channel];
                double y3 = samples[afterTwo + channel];
                double a0 = -.5 * y0 + 1.5 * y1 - 1.5 * y2 + .5 * y3;
                double a1 = y0 - 2.5 * y1 + 2 * y2 - .5 * y3;
                double a2 = -.5 * y0 + .5 * y2;
                double value = ((a0 * fraction + a1) * fraction + a2) * fraction + y1;
                output[destination + channel] = (float)value;
            }
        }
        return output;
    }

    /// <summary>
    /// Plays a cue backwards, frame by frame. Frame <c>i</c> of the result is frame
    /// <c>frames − 1 − i</c> of the source, with its channels in their original order, so a stereo
    /// take reverses both sides together: the left channel never becomes the right one.
    /// <para>
    /// This is the move an impact or a riser needs when the edit calls for a reverse cymbal, a
    /// sucked-in breath or a hit that ends on the picture cut. The input is not modified.
    /// </para>
    /// </summary>
    /// <param name="samples">Interleaved samples, read but not edited.</param>
    /// <param name="channels">1 for mono, 2 for stereo.</param>
    /// <returns>A new interleaved buffer of the same length, frames in reverse order.</returns>
    /// <exception cref="ArgumentException">The sample count is not a whole number of frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The layout is outside mono or stereo.</exception>
    public static float[] ReverseAudio(ReadOnlySpan<float> samples, int channels)
    {
        ValidateChannels(channels, nameof(channels));
        ValidateFrameMultiple(samples.Length, channels, nameof(samples));

        var output = new float[samples.Length];
        int frames = samples.Length / channels;
        for (int frame = 0; frame < frames; frame++)
        {
            int source = (frames - 1 - frame) * channels;
            int destination = frame * channels;
            for (int channel = 0; channel < channels; channel++)
                output[destination + channel] = samples[source + channel];
        }
        return output;
    }

    /// <summary>
    /// Tiles a cue <paramref name="repeatCount"/> times and makes every join seamless with a short
    /// crossfade. Each copy after the first overlaps the previous copy by the requested crossfade,
    /// clamped to the cue length, so the result is
    /// <c>frames × repeatCount − seam × (repeatCount − 1)</c> frames long; a crossfade of 0
    /// concatenates the copies instead.
    /// <para>
    /// The seam uses equal-gain weights that sum to one rather than an equal-power pair, because the
    /// two sides of a loop seam are the same recording and therefore correlated: an equal-power pair
    /// would lift a steady tone by up to 3 dB at the middle of every seam, which reads as a pump. A
    /// seam of one frame is an even blend of the two; otherwise the first overlapping frame is still
    /// entirely the outgoing copy and the last is entirely the incoming one, so the join is continuous
    /// at both ends. A cue already looped at its own boundaries tiles without a level change.
    /// </para>
    /// </summary>
    /// <param name="samples">Interleaved samples, read but not edited.</param>
    /// <param name="channels">1 for mono, 2 for stereo.</param>
    /// <param name="sampleRate">Samples per second per channel, used to size the crossfade.</param>
    /// <param name="repeatCount">Copies to tile, <see cref="MinRepeatCount"/> through <see cref="MaxRepeatCount"/>.</param>
    /// <param name="crossfadeSeconds">Overlap at each seam, 0 through <see cref="MaxCrossfadeSeconds"/>.</param>
    /// <returns>A new interleaved buffer holding the tiled cue; empty for an empty cue.</returns>
    /// <exception cref="ArgumentException">The sample count is not a whole number of frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A layout, a count, a crossfade or the result length is out of range.</exception>
    public static float[] LoopSeamless(ReadOnlySpan<float> samples, int channels, int sampleRate,
        int repeatCount, double crossfadeSeconds = DefaultCrossfadeSeconds)
    {
        ValidateChannels(channels, nameof(channels));
        ValidateSampleRate(sampleRate, nameof(sampleRate));
        ValidateRepeatCount(repeatCount, nameof(repeatCount));
        ValidateCrossfade(crossfadeSeconds, nameof(crossfadeSeconds));
        ValidateFrameMultiple(samples.Length, channels, nameof(samples));

        int frames = samples.Length / channels;
        if (frames == 0) return [];

        int seamFrames = LoopSeamFrames(frames, sampleRate, crossfadeSeconds);
        long outputFrames = (long)frames * repeatCount - (long)seamFrames * (repeatCount - 1);
        if (outputFrames * channels > MaxSamples)
            throw new ArgumentOutOfRangeException(nameof(repeatCount), outputFrames,
                $"The loop would run {outputFrames} frames, past the {MaxSamples}-sample limit.");

        var output = new float[outputFrames * channels];
        samples[..(frames * channels)].CopyTo(output);
        int length = frames;
        for (int repeat = 1; repeat < repeatCount; repeat++)
        {
            int seamStart = length - seamFrames;
            for (int i = 0; i < seamFrames; i++)
            {
                // Equal-gain weights: the outgoing tail and the incoming head are the same recording
                // around a loop, so gains that sum to one keep the level where it was.
                double progress = seamFrames <= 1 ? .5 : i / (double)(seamFrames - 1);
                float opening = (float)(1 - progress);
                float closing = (float)progress;
                int destination = (seamStart + i) * channels;
                int source = i * channels;
                for (int channel = 0; channel < channels; channel++)
                    output[destination + channel] = output[destination + channel] * opening
                        + samples[source + channel] * closing;
            }
            int appendFrames = frames - seamFrames;
            if (appendFrames > 0)
                samples[(seamFrames * channels)..].CopyTo(
                    output.AsSpan((seamStart + seamFrames) * channels));
            length += appendFrames;
        }
        return output;
    }

    /// <summary>
    /// Removes leading and trailing silence and returns the remaining frames, aligned to whole frames.
    /// A frame counts as silent when every one of its channels is at or below
    /// <paramref name="thresholdLinear"/>; interior silence is kept, because the pauses inside a take
    /// are part of its timing.
    /// <para>
    /// A cue that is silent from end to end trims to an empty buffer rather than a buffer of
    /// threshold-level noise. A non-finite sample counts as audible, so a corrupt frame is not
    /// silently thrown away; the WAV entry point refuses to write a file with no frames at all.
    /// </para>
    /// </summary>
    /// <param name="samples">Interleaved samples, read but not edited.</param>
    /// <param name="channels">1 for mono, 2 for stereo.</param>
    /// <param name="thresholdLinear">Linear peak at or below which a frame is silence, 0–1; default 0.005.</param>
    /// <returns>A new interleaved buffer of the surviving frames; empty when the cue is all silence.</returns>
    /// <exception cref="ArgumentException">The sample count is not a whole number of frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The layout or the threshold is outside its range.</exception>
    public static float[] TrimSilenceEdges(ReadOnlySpan<float> samples, int channels,
        double thresholdLinear = DefaultSilenceThresholdLinear)
    {
        ValidateChannels(channels, nameof(channels));
        ValidateSilenceThreshold(thresholdLinear, nameof(thresholdLinear));
        ValidateFrameMultiple(samples.Length, channels, nameof(samples));

        int frames = samples.Length / channels;
        int first = 0;
        while (first < frames && IsSilentFrame(samples, first, channels, thresholdLinear)) first++;
        if (first == frames) return [];

        int last = frames - 1;
        while (last > first && IsSilentFrame(samples, last, channels, thresholdLinear)) last--;
        int keptFrames = last - first + 1;
        var output = new float[keptFrames * channels];
        samples.Slice(first * channels, keptFrames * channels).CopyTo(output);
        return output;
    }

    // ---- The same four moves over WAV files ----

    /// <summary>
    /// Resamples one WAV to a new playback rate and writes the result at the source's channel count
    /// and rate. The source may be 8/16/24/32-bit PCM or 32-bit float; the destination is 16-bit PCM
    /// RIFF/WAVE.
    /// </summary>
    /// <param name="outputWavPath">Destination .wav file; its folder is created and an existing file is replaced in one move.</param>
    /// <param name="inputWavPath">Source .wav file.</param>
    /// <param name="speedRatio">Playback rate, <see cref="MinSpeedRatio"/> through <see cref="MaxSpeedRatio"/>.</param>
    /// <param name="interpolation">Kernel that reads between frames; cubic when omitted.</param>
    /// <exception cref="ArgumentException">A path is unusable or the sample count is not whole frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The layout, the ratio or the result length is out of range.</exception>
    /// <exception cref="FileNotFoundException">The source does not exist.</exception>
    /// <exception cref="InvalidDataException">The source is not a PCM or IEEE-float WAV this engine can read.</exception>
    public static AudioSpeedResult ResampleSpeedWav(string outputWavPath, string inputWavPath,
        double speedRatio, AudioResampleInterpolation interpolation = DefaultInterpolation)
    {
        ValidateOutputPath(outputWavPath, nameof(outputWavPath));
        ValidateSpeedRatio(speedRatio);
        ValidateInterpolation(interpolation, nameof(interpolation));
        var wave = AudioDuckingAndFadeLibrary.ReadWav(inputWavPath);
        float[] processed = ResampleSpeed(wave.Samples, wave.Channels, speedRatio, interpolation);
        return Finish(AudioSpeedOperation.Speed, outputWavPath, wave, processed, speedRatio, 1, 0);
    }

    /// <summary>
    /// Plays one WAV backwards frame by frame and writes the result, keeping its channel count and
    /// rate. Channels stay in their own lanes, so a stereo take is reversed without swapping sides.
    /// </summary>
    /// <param name="outputWavPath">Destination .wav file; its folder is created and an existing file is replaced in one move.</param>
    /// <param name="inputWavPath">Source .wav file.</param>
    /// <exception cref="ArgumentException">A path is unusable or the sample count is not whole frames.</exception>
    /// <exception cref="FileNotFoundException">The source does not exist.</exception>
    /// <exception cref="InvalidDataException">The source is not a PCM or IEEE-float WAV this engine can read.</exception>
    public static AudioSpeedResult ReverseWav(string outputWavPath, string inputWavPath)
    {
        ValidateOutputPath(outputWavPath, nameof(outputWavPath));
        var wave = AudioDuckingAndFadeLibrary.ReadWav(inputWavPath);
        float[] processed = ReverseAudio(wave.Samples, wave.Channels);
        return Finish(AudioSpeedOperation.Reverse, outputWavPath, wave, processed, 1, 1, 0);
    }

    /// <summary>
    /// Tiles one WAV and writes the seamless loop at the source's channel count and rate. The result
    /// is <c>frames × repeatCount − seam × (repeatCount − 1)</c> frames long.
    /// </summary>
    /// <param name="outputWavPath">Destination .wav file; its folder is created and an existing file is replaced in one move.</param>
    /// <param name="inputWavPath">Source .wav file.</param>
    /// <param name="repeatCount">Copies to tile, <see cref="MinRepeatCount"/> through <see cref="MaxRepeatCount"/>.</param>
    /// <param name="crossfadeSeconds">Overlap at each seam, 0 through <see cref="MaxCrossfadeSeconds"/>.</param>
    /// <exception cref="ArgumentException">A path is unusable or the sample count is not whole frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A layout, a count, a crossfade or the result length is out of range.</exception>
    /// <exception cref="FileNotFoundException">The source does not exist.</exception>
    /// <exception cref="InvalidDataException">The source is not a PCM or IEEE-float WAV this engine can read.</exception>
    public static AudioSpeedResult LoopSeamlessWav(string outputWavPath, string inputWavPath, int repeatCount,
        double crossfadeSeconds = DefaultCrossfadeSeconds)
    {
        ValidateOutputPath(outputWavPath, nameof(outputWavPath));
        ValidateRepeatCount(repeatCount, nameof(repeatCount));
        ValidateCrossfade(crossfadeSeconds, nameof(crossfadeSeconds));
        var wave = AudioDuckingAndFadeLibrary.ReadWav(inputWavPath);
        float[] processed = LoopSeamless(wave.Samples, wave.Channels, wave.SampleRate, repeatCount,
            crossfadeSeconds);
        int seamFrames = repeatCount > 1
            ? LoopSeamFrames(wave.Frames, wave.SampleRate, crossfadeSeconds)
            : 0;
        return Finish(AudioSpeedOperation.Loop, outputWavPath, wave, processed, 1, repeatCount, seamFrames);
    }

    /// <summary>
    /// Trims leading and trailing silence from one WAV and writes the remaining frames at the source's
    /// channel count and rate.
    /// <para>
    /// A cue that is silent from end to end is refused: the shared WAV reader treats a data chunk with
    /// no frames as "no audio data", so writing that file would produce something this engine could
    /// not read back. The in-memory overload still returns an empty buffer for that input.
    /// </para>
    /// </summary>
    /// <param name="outputWavPath">Destination .wav file; its folder is created and an existing file is replaced in one move.</param>
    /// <param name="inputWavPath">Source .wav file.</param>
    /// <param name="thresholdLinear">Linear peak at or below which a frame is silence, 0–1; default 0.005.</param>
    /// <exception cref="ArgumentException">A path is unusable, the cue is silent end to end, or the sample count is not whole frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A layout or the threshold is outside its range.</exception>
    /// <exception cref="FileNotFoundException">The source does not exist.</exception>
    /// <exception cref="InvalidDataException">The source is not a PCM or IEEE-float WAV this engine can read.</exception>
    public static AudioSpeedResult TrimSilenceEdgesWav(string outputWavPath, string inputWavPath,
        double thresholdLinear = DefaultSilenceThresholdLinear)
    {
        ValidateOutputPath(outputWavPath, nameof(outputWavPath));
        ValidateSilenceThreshold(thresholdLinear, nameof(thresholdLinear));
        var wave = AudioDuckingAndFadeLibrary.ReadWav(inputWavPath);
        float[] processed = TrimSilenceEdges(wave.Samples, wave.Channels, thresholdLinear);
        if (processed.Length == 0)
            throw new ArgumentException($"'{inputWavPath}' is silent from end to end at a linear threshold of "
                + $"{thresholdLinear:0.#####}; there is no audio left to write.", nameof(inputWavPath));
        return Finish(AudioSpeedOperation.TrimSilence, outputWavPath, wave, processed, 1, 1, 0);
    }

    // ---- The shared engine ----

    /// <summary>Writes the buffer, measures it, and packages what a caller can report about the file.</summary>
    private static AudioSpeedResult Finish(AudioSpeedOperation operation, string outputWavPath, AudioWave source,
        float[] processed, double speedRatio, int repeatCount, int crossfadeFrames)
    {
        AudioDuckingAndFadeLibrary.WriteWav(outputWavPath, processed, source.Channels, source.SampleRate);
        string fullPath = Path.GetFullPath(outputWavPath);
        return new AudioSpeedResult(operation, fullPath, source.SampleRate, source.Channels, source.Frames,
            processed.Length / source.Channels, speedRatio, repeatCount, crossfadeFrames,
            AudioDuckingAndFadeLibrary.MeasurePeak(processed), new FileInfo(fullPath).Length);
    }

    /// <summary>The overlap one loop seam uses: the requested crossfade, clamped to the cue length.</summary>
    private static int LoopSeamFrames(int frames, int sampleRate, double crossfadeSeconds) =>
        Math.Min(FramesFor(crossfadeSeconds, sampleRate), frames);

    /// <summary>Whether one frame's peak is at or below the silence threshold.</summary>
    private static bool IsSilentFrame(ReadOnlySpan<float> samples, int frame, int channels,
        double thresholdLinear)
    {
        int offset = frame * channels;
        for (int channel = 0; channel < channels; channel++)
        {
            float sample = samples[offset + channel];
            // A non-finite sample is not silence: dropping it would hide a corrupt frame.
            if (!float.IsFinite(sample) || Math.Abs(sample) > thresholdLinear) return false;
        }
        return true;
    }

    /// <summary>The frame a length in seconds lands on, rounded to the nearest sample.</summary>
    private static int FramesFor(double seconds, int sampleRate) =>
        seconds <= 0 ? 0 : (int)Math.Round(seconds * sampleRate, MidpointRounding.AwayFromZero);

    // ---- Validation ----

    private static void ValidateOutputPath(string outputPath, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("An output path is required.", parameterName);
    }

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

    private static void ValidateSpeedRatio(double speedRatio)
    {
        if (!double.IsFinite(speedRatio) || speedRatio < MinSpeedRatio || speedRatio > MaxSpeedRatio)
            throw new ArgumentOutOfRangeException(nameof(speedRatio), speedRatio,
                $"A speed ratio must be {MinSpeedRatio}–{MaxSpeedRatio}: above 1 plays faster and shorter, "
                + "below 1 plays slower and longer.");
    }

    private static void ValidateInterpolation(AudioResampleInterpolation interpolation, string parameterName)
    {
        if (interpolation is not (AudioResampleInterpolation.Linear or AudioResampleInterpolation.Cubic))
            throw new ArgumentOutOfRangeException(parameterName, interpolation,
                $"'{interpolation}' is not an interpolation kernel; use linear or cubic.");
    }

    private static void ValidateRepeatCount(int repeatCount, string parameterName)
    {
        if (repeatCount is < MinRepeatCount or > MaxRepeatCount)
            throw new ArgumentOutOfRangeException(parameterName, repeatCount,
                $"A loop repeat count must be {MinRepeatCount}–{MaxRepeatCount}.");
    }

    private static void ValidateCrossfade(double crossfadeSeconds, string parameterName)
    {
        if (!double.IsFinite(crossfadeSeconds)
            || crossfadeSeconds < MinCrossfadeSeconds || crossfadeSeconds > MaxCrossfadeSeconds)
            throw new ArgumentOutOfRangeException(parameterName, crossfadeSeconds,
                $"A loop crossfade must be {MinCrossfadeSeconds}–{MaxCrossfadeSeconds:0.###} seconds.");
    }

    private static void ValidateSilenceThreshold(double thresholdLinear, string parameterName)
    {
        if (!double.IsFinite(thresholdLinear) || thresholdLinear < 0 || thresholdLinear > 1)
            throw new ArgumentOutOfRangeException(parameterName, thresholdLinear,
                "A silence threshold must be a linear level 0–1.");
    }
}
