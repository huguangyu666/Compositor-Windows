namespace Compositor.Core;

/// <summary>
/// One column of a waveform envelope: the extremes and the energy of the frames that share it, taken
/// across every channel. A drawing pass uses <see cref="Min"/> and <see cref="Max"/> for the body of
/// the column and <see cref="Rms"/> for the weighted fill, so a dense passage reads heavier than a
/// sparse one that happens to reach the same peak.
/// </summary>
public readonly record struct WaveformBucket(float Min, float Max, float Rms)
{
    /// <summary>
    /// The largest magnitude the bucket reached, which is what a symmetric trace mirrors around zero.
    /// It is never negative, so a caller can size a column from one figure.
    /// </summary>
    public float Peak => Math.Max(Math.Abs(Min), Math.Abs(Max));
}

/// <summary>
/// One span of a cue that stays at or below the silence threshold for long enough to count as a
/// breath. The seconds are the authoritative figures; the frames are those same edges projected onto
/// a project at the requested frame rate, so a jump cut can act on the timeline directly.
/// <para>
/// <see cref="EndSeconds"/> and <see cref="EndFrame"/> are exclusive: they name the first moment that
/// is no longer silent, the same half-open convention clips use. A span that runs to the end of the
/// cue therefore ends on the cue's own length, and <see cref="DurationSeconds"/> is the exact length
/// of the silence. A pause shorter than one project frame can project onto a frame range of no
/// extent: <see cref="DurationFrames"/> is then 0 while the seconds stay exact, which is the signal to
/// leave it alone rather than cut a frame of speech to remove it.
/// </para>
/// </summary>
public readonly record struct SilenceInterval(double StartSeconds, double EndSeconds, int StartFrame, int EndFrame)
{
    /// <summary>Length of the silent span in seconds; never negative.</summary>
    public double DurationSeconds => EndSeconds - StartSeconds;

    /// <summary>Length of the silent span in timeline frames at the rate the detection used.</summary>
    public int DurationFrames => EndFrame - StartFrame;
}

/// <summary>
/// What one pass measured over a cue: the loudest sample, the average energy, and how far apart the
/// two sit. Levels are reported in dBFS with digital silence floored at
/// <see cref="AudioDuckingAndFadeLibrary.SilenceDbfs"/>, so a summary is always a number a caller can
/// print instead of a negative infinity.
/// <para>
/// <see cref="Peak"/> and <see cref="Rms"/> are the linear figures the dBFS values came from, kept so
/// a caller drawing a meter does not have to invert a logarithm and lose the exact peak. A sample
/// past full scale reads as a positive dBFS ("3.5 dB over"), which is what over-scale material should
/// look like rather than a value hidden by a clamp.
/// </para>
/// </summary>
public sealed class AudioLoudnessSummary
{
    internal AudioLoudnessSummary(int sampleRate, int channels, int frames, double peak, double rms,
        int clippedSampleCount)
    {
        SampleRate = sampleRate;
        Channels = channels;
        Frames = frames;
        Peak = peak;
        Rms = rms;
        ClippedSampleCount = clippedSampleCount;
    }

    /// <summary>Samples per second per channel the cue was measured at.</summary>
    public int SampleRate { get; }

    /// <summary>Channels per frame the cue was measured at.</summary>
    public int Channels { get; }

    /// <summary>Frames measured, which is one sample per channel each.</summary>
    public int Frames { get; }

    /// <summary>Length of the measured span in seconds.</summary>
    public double DurationSeconds => SampleRate > 0 ? Frames / (double)SampleRate : 0;

    /// <summary>Largest absolute sample in the cue; 0 when every frame was silent.</summary>
    public double Peak { get; }

    /// <summary>Root mean square of every sample in the cue, on the same scale as <see cref="Peak"/>.</summary>
    public double Rms { get; }

    /// <summary>The peak in dBFS, with silence floored at <see cref="AudioDuckingAndFadeLibrary.SilenceDbfs"/>.</summary>
    public double PeakDbfs => AudioDuckingAndFadeLibrary.ToDbfs(Peak);

    /// <summary>The average level in dBFS, on the same floor as <see cref="PeakDbfs"/>.</summary>
    public double RmsDbfs => AudioDuckingAndFadeLibrary.ToDbfs(Rms);

    /// <summary>
    /// Distance between the peak and the average level, in dB — the crest factor. A compressed mix
    /// sits near 6 dB; speech caught at its peaks easily clears 14 dB. Silence measures 0.
    /// </summary>
    public double DynamicRangeDb => PeakDbfs - RmsDbfs;

    /// <summary>How many samples reached or passed full scale, which is where the 16-bit write runs out of headroom.</summary>
    public int ClippedSampleCount { get; }

    /// <summary>
    /// Whether any sample sits at or beyond full scale. That is the rail: a cue that touches it has no
    /// headroom left, and anything past it can only be clamped, so both are reported rather than only
    /// the over-scale case a mastered 0 dBFS cue would hide.
    /// </summary>
    public bool HasClipping => ClippedSampleCount > 0;
}

/// <summary>
/// Everything one decode of a cue yields: the envelope to draw, the silent spans to cut and the
/// loudness figures to report. Reading the file once and measuring all three is what keeps a timeline
/// thumbnail pass from decoding the same cue three times.
/// </summary>
public readonly record struct AudioWaveformAnalysis(WaveformBucket[] Envelope,
    SilenceInterval[] SilenceIntervals, AudioLoudnessSummary Loudness);

/// <summary>
/// Native, dependency-free audio analysis for the timeline: a fixed-width waveform envelope a drawing
/// pass can paint one column at a time, the silent spans a jump cut removes, and the loudness figures
/// that say whether a cue sits where it should.
/// <para>
/// The envelope partitions the frames exactly. Bucket <c>i</c> owns the frames from
/// <c>i·frames/buckets</c> up to but not including <c>(i+1)·frames/buckets</c>, so every frame lands in
/// one column, none is visited twice, and a column's peak is the peak of the sound it covers rather
/// than a sample of it — which is what stops a waveform from missing a transient that falls between
/// two probes. Both ends of the cue are inside the result, so a waveform drawn from it cannot appear
/// to start or stop late.
/// </para>
/// <para>
/// Silence detection measures each frame's peak across its channels, compares it against the linear
/// threshold the dBFS setting means, and joins consecutive quiet frames into one run: a run is
/// reported when it lasts at least the requested minimum, so a pause in the room, a breath, and the
/// gap on either side of a take are the same kind of object. Edges are exact to the frame, which is
/// what lets a jump cut remove the silence without clipping a word.
/// </para>
/// <para>
/// Nothing here is stochastic: the same samples always produce the same figures, so a test can assert
/// an exact frame number and a re-render of a drawing is identical. A sample that is not finite is
/// read as silence, because an envelope or a mean is defined over a fixed frame count and dropping
/// samples would silently change what the column means. Mono, stereo and surround sources are all
/// accepted by the in-memory entry points; the file overloads reuse
/// <see cref="AudioDuckingAndFadeLibrary.ReadWav"/>, the cue reader the rest of the audio engine
/// already uses, so there is one WAV parser in the codebase and not a fifth copy of it.
/// </para>
/// </summary>
public static class AudioWaveformEnvelopeLibrary
{
    /// <summary>Fewest channels a cue may carry.</summary>
    public const int MinChannels = 1;

    /// <summary>Most channels the in-memory entry points accept; a WAV is read through the cue reader instead.</summary>
    public const int MaxChannels = 8;

    /// <summary>Lowest sample rate the library measures.</summary>
    public const int MinSampleRate = 8_000;

    /// <summary>Highest sample rate the library measures.</summary>
    public const int MaxSampleRate = 384_000;

    /// <summary>Fewest columns one envelope may have.</summary>
    public const int MinBucketCount = 1;

    /// <summary>
    /// Most columns one envelope may have. A timeline is at most a few thousand pixels wide, so this
    /// is far past what a drawing pass needs and still keeps one call's allocation bounded.
    /// </summary>
    public const int MaxBucketCount = 20_000;

    /// <summary>Columns an envelope has when a caller does not say: a wide timeline thumbnail.</summary>
    public const int DefaultBucketCount = 400;

    /// <summary>Frame rate of the timeline the returned frames belong to, in frames per second.</summary>
    public const double DefaultFps = 60;

    /// <summary>Slowest frame rate accepted, in frames per second.</summary>
    public const double MinFps = 1;

    /// <summary>Fastest frame rate accepted, in frames per second.</summary>
    public const double MaxFps = 240;

    /// <summary>Level a frame must stay at or below to count as silent, in dBFS.</summary>
    public const double DefaultThresholdDbfs = -40;

    /// <summary>Quietest threshold a caller may ask for, in dBFS; below this nothing but digital zero qualifies.</summary>
    public const double MinThresholdDbfs = -120;

    /// <summary>Loudest threshold a caller may ask for, in dBFS.</summary>
    public const double MaxThresholdDbfs = 0;

    /// <summary>Shortest pause reported as a silence, in seconds: a beat, and not a breath inside a word.</summary>
    public const double DefaultMinSilenceSeconds = .35;

    /// <summary>Longest minimum silence a caller may ask for, in seconds.</summary>
    public const double MaxMinSilenceSeconds = 600;

    /// <summary>Magnitude at or past full scale, which the 16-bit writer can only clamp.</summary>
    public const double FullScale = 1;

    // ---- The envelope ----

    /// <summary>
    /// Splits a cue into equal-width columns of peak and RMS for drawing. The frames are partitioned
    /// rather than sampled: column <c>i</c> covers <c>[i·frames/buckets, (i+1)·frames/buckets)</c>, so
    /// the columns together cover the whole cue with nothing read twice and nothing skipped.
    /// <para>
    /// A cue with fewer frames than the requested column count gets one column per frame instead,
    /// because a column with no sound in it would draw as silence the cue does not contain. The
    /// result therefore holds <c>min(bucketCount, frames)</c> buckets.
    /// </para>
    /// </summary>
    /// <param name="samples">Interleaved samples, any length that divides by <paramref name="channels"/>.</param>
    /// <param name="channels">1 for mono, 2 for stereo, up to <see cref="MaxChannels"/> for a surround source.</param>
    /// <param name="bucketCount">Columns to produce, <see cref="MinBucketCount"/> through <see cref="MaxBucketCount"/>.</param>
    /// <returns>One bucket per column, in time order; empty when the cue holds no frames.</returns>
    /// <exception cref="ArgumentException">The sample count is not a whole number of frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A layout or the column count is outside its range.</exception>
    public static WaveformBucket[] ExtractWaveformEnvelope(ReadOnlySpan<float> samples, int channels, int bucketCount)
    {
        ValidateChannels(channels, nameof(channels));
        ValidateFrameMultiple(samples.Length, channels, nameof(samples));
        ValidateBucketCount(bucketCount, nameof(bucketCount));

        int frames = samples.Length / channels;
        if (frames == 0) return [];
        int buckets = Math.Min(bucketCount, frames);
        var envelope = new WaveformBucket[buckets];
        for (int bucket = 0; bucket < buckets; bucket++)
        {
            int start = (int)((long)bucket * frames / buckets);
            int end = (int)((long)(bucket + 1) * frames / buckets);
            float min = float.PositiveInfinity;
            float max = float.NegativeInfinity;
            double sumSquares = 0;
            int counted = 0;
            for (int frame = start; frame < end; frame++)
            {
                int offset = frame * channels;
                for (int channel = 0; channel < channels; channel++)
                {
                    float sample = FiniteOrSilence(samples[offset + channel]);
                    if (sample < min) min = sample;
                    if (sample > max) max = sample;
                    sumSquares += sample * sample;
                    counted++;
                }
            }
            envelope[bucket] = counted == 0
                ? default
                : new WaveformBucket(min, max, (float)Math.Sqrt(sumSquares / counted));
        }
        return envelope;
    }

    /// <summary>
    /// Reads a WAV and splits it into equal-width columns for drawing, keeping the channel count the
    /// file was recorded at.
    /// </summary>
    /// <param name="wavPath">Source <c>.wav</c> file: PCM or IEEE-float, mono or stereo, 8–192 kHz.</param>
    /// <param name="bucketCount">Columns to produce, <see cref="MinBucketCount"/> through <see cref="MaxBucketCount"/>.</param>
    /// <exception cref="ArgumentException">The path is empty or not a path.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not a WAV layout the cue reader can read.</exception>
    public static WaveformBucket[] ExtractWaveformEnvelope(string wavPath, int bucketCount)
    {
        var wave = AudioDuckingAndFadeLibrary.ReadWav(wavPath);
        return ExtractWaveformEnvelope(wave.Samples, wave.Channels, bucketCount);
    }

    // ---- The silence ----

    /// <summary>
    /// Finds every span of the cue that stays at or below <paramref name="thresholdDbfs"/> for at
    /// least <paramref name="minSilenceSeconds"/>, in time order. A span that starts on the first frame
    /// or runs to the last one is reported like any other, so the pause before the first word and the
    /// one after the last are both available to a jump cut.
    /// <para>
    /// A frame is judged by its peak across the channels — the loudest thing in it, not the average —
    /// so a line carried only by the right channel is never mistaken for silence. The threshold is
    /// inclusive: a frame sitting exactly on the level counts as silent, because that is the loudest
    /// the setting says silence is. A run is kept when it is at least
    /// <c>ceil(minSilenceSeconds · sampleRate)</c> frames long, and the ends it reports are exact to
    /// the frame.
    /// </para>
    /// </summary>
    /// <param name="samples">Interleaved samples, any length that divides by <paramref name="channels"/>.</param>
    /// <param name="channels">1 for mono, 2 for stereo, up to <see cref="MaxChannels"/> for a surround source.</param>
    /// <param name="sampleRate">Samples per second per channel, <see cref="MinSampleRate"/> through <see cref="MaxSampleRate"/>.</param>
    /// <param name="fps">Timeline frame rate the reported frames belong to, <see cref="MinFps"/> through <see cref="MaxFps"/>.</param>
    /// <param name="thresholdDbfs">Level a frame must stay at or below, <see cref="MinThresholdDbfs"/> through <see cref="MaxThresholdDbfs"/>.</param>
    /// <param name="minSilenceSeconds">Shortest run kept, 0 through <see cref="MaxMinSilenceSeconds"/>; 0 keeps single frames.</param>
    /// <returns>One interval per silence, in time order; empty when the cue never goes quiet that long.</returns>
    /// <exception cref="ArgumentException">The sample count is not a whole number of frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A layout, a rate, a frame rate, a level or a duration is outside its range.</exception>
    public static SilenceInterval[] DetectSilenceIntervals(ReadOnlySpan<float> samples, int channels, int sampleRate,
        double fps = DefaultFps, double thresholdDbfs = DefaultThresholdDbfs,
        double minSilenceSeconds = DefaultMinSilenceSeconds)
    {
        ValidateChannels(channels, nameof(channels));
        ValidateFrameMultiple(samples.Length, channels, nameof(samples));
        ValidateSampleRate(sampleRate, nameof(sampleRate));
        ValidateFps(fps, nameof(fps));
        ValidateThreshold(thresholdDbfs, nameof(thresholdDbfs));
        ValidateMinSilence(minSilenceSeconds, nameof(minSilenceSeconds));

        int frames = samples.Length / channels;
        if (frames == 0) return [];

        double threshold = AudioDuckingAndFadeLibrary.FromDbfs(thresholdDbfs);
        // A zero minimum still means one frame: a silence of no frames is not a silence.
        int minimumFrames = minSilenceSeconds <= 0
            ? 1
            : (int)Math.Ceiling(minSilenceSeconds * sampleRate);

        var intervals = new List<SilenceInterval>();
        int start = -1;
        for (int frame = 0; frame < frames; frame++)
        {
            if (FrameIsSilent(samples, frame, channels, threshold))
            {
                if (start < 0) start = frame;
            }
            else if (start >= 0)
            {
                AppendIfLongEnough(intervals, start, frame, minimumFrames, sampleRate, fps);
                start = -1;
            }
        }
        if (start >= 0) AppendIfLongEnough(intervals, start, frames, minimumFrames, sampleRate, fps);
        return [.. intervals];
    }

    /// <summary>
    /// Reads a WAV and finds the silent spans in it, which is the pause list a jump cut consumes.
    /// </summary>
    /// <param name="wavPath">Source <c>.wav</c> file: PCM or IEEE-float, mono or stereo, 8–192 kHz.</param>
    /// <param name="fps">Timeline frame rate the reported frames belong to, <see cref="MinFps"/> through <see cref="MaxFps"/>.</param>
    /// <param name="thresholdDbfs">Level a frame must stay at or below, in dBFS.</param>
    /// <param name="minSilenceSeconds">Shortest run kept, in seconds.</param>
    /// <exception cref="ArgumentException">The path is empty or not a path.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not a WAV layout the cue reader can read.</exception>
    public static SilenceInterval[] DetectSilenceIntervals(string wavPath, double fps = DefaultFps,
        double thresholdDbfs = DefaultThresholdDbfs, double minSilenceSeconds = DefaultMinSilenceSeconds)
    {
        var wave = AudioDuckingAndFadeLibrary.ReadWav(wavPath);
        return DetectSilenceIntervals(wave.Samples, wave.Channels, wave.SampleRate, fps, thresholdDbfs,
            minSilenceSeconds);
    }

    // ---- The loudness ----

    /// <summary>
    /// Measures the peak, the RMS and the distance between them, and counts the samples that reached
    /// full scale. This is the cheap approximation of loudness the timeline can afford on every cue:
    /// no gating, no K-weighting, no license — just the two figures that answer "is this too hot" and
    /// "does this breathe".
    /// <para>
    /// Every sample is counted, with a sample that is not finite read as silence, so the RMS is the
    /// energy of the whole measured span and not of whatever happened to be finite.
    /// </para>
    /// </summary>
    /// <param name="samples">Interleaved samples, the cue to measure; may be empty.</param>
    /// <param name="channels">1 for mono, 2 for stereo, up to <see cref="MaxChannels"/> for a surround source.</param>
    /// <param name="sampleRate">Samples per second per channel, <see cref="MinSampleRate"/> through <see cref="MaxSampleRate"/>.</param>
    /// <returns>The measured summary; an empty cue reads as silent rather than as an error.</returns>
    /// <exception cref="ArgumentException">The sample count is not a whole number of frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A layout or a rate is outside its range.</exception>
    public static AudioLoudnessSummary AnalyzeLoudness(ReadOnlySpan<float> samples, int channels, int sampleRate)
    {
        ValidateChannels(channels, nameof(channels));
        ValidateFrameMultiple(samples.Length, channels, nameof(samples));
        ValidateSampleRate(sampleRate, nameof(sampleRate));

        int frames = samples.Length / channels;
        double peak = 0;
        double sumSquares = 0;
        int clipped = 0;
        foreach (float raw in samples)
        {
            double magnitude = Math.Abs(FiniteOrSilence(raw));
            if (magnitude > peak) peak = magnitude;
            if (magnitude >= FullScale) clipped++;
            sumSquares += magnitude * magnitude;
        }
        double rms = samples.Length > 0 ? Math.Sqrt(sumSquares / samples.Length) : 0;
        return new AudioLoudnessSummary(sampleRate, channels, frames, peak, rms, clipped);
    }

    /// <summary>Reads a WAV and measures its peak, RMS, crest factor and full-scale history.</summary>
    /// <param name="wavPath">Source <c>.wav</c> file: PCM or IEEE-float, mono or stereo, 8–192 kHz.</param>
    /// <exception cref="ArgumentException">The path is empty or not a path.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not a WAV layout the cue reader can read.</exception>
    public static AudioLoudnessSummary AnalyzeLoudness(string wavPath)
    {
        var wave = AudioDuckingAndFadeLibrary.ReadWav(wavPath);
        return AnalyzeLoudness(wave.Samples, wave.Channels, wave.SampleRate);
    }

    /// <summary>
    /// Reads a WAV once and returns all three measurements together, which is what a timeline pass
    /// that both draws a cue and offers to cut its pauses needs: the decode is the expensive part, and
    /// asking for the envelope, the silence and the loudness separately would pay for it three times.
    /// </summary>
    /// <param name="wavPath">Source <c>.wav</c> file: PCM or IEEE-float, mono or stereo, 8–192 kHz.</param>
    /// <param name="bucketCount">Columns to produce, <see cref="MinBucketCount"/> through <see cref="MaxBucketCount"/>.</param>
    /// <param name="fps">Timeline frame rate the reported frames belong to, <see cref="MinFps"/> through <see cref="MaxFps"/>.</param>
    /// <param name="thresholdDbfs">Level a frame must stay at or below, in dBFS.</param>
    /// <param name="minSilenceSeconds">Shortest run kept, in seconds.</param>
    /// <exception cref="ArgumentException">The path is empty or not a path.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not a WAV layout the cue reader can read.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A column count, a frame rate, a level or a duration is outside its range.</exception>
    public static AudioWaveformAnalysis AnalyzeWaveform(string wavPath, int bucketCount = DefaultBucketCount,
        double fps = DefaultFps, double thresholdDbfs = DefaultThresholdDbfs,
        double minSilenceSeconds = DefaultMinSilenceSeconds)
    {
        // The settings are checked before the file is read, so an obviously bad request is refused
        // without paying for a decode of a cue that may be hundreds of megabytes. The three passes
        // below validate again; that is what makes a file path and a span refuse the same arguments.
        ValidateBucketCount(bucketCount, nameof(bucketCount));
        ValidateFps(fps, nameof(fps));
        ValidateThreshold(thresholdDbfs, nameof(thresholdDbfs));
        ValidateMinSilence(minSilenceSeconds, nameof(minSilenceSeconds));

        var wave = AudioDuckingAndFadeLibrary.ReadWav(wavPath);
        return new AudioWaveformAnalysis(
            ExtractWaveformEnvelope(wave.Samples, wave.Channels, bucketCount),
            DetectSilenceIntervals(wave.Samples, wave.Channels, wave.SampleRate, fps, thresholdDbfs, minSilenceSeconds),
            AnalyzeLoudness(wave.Samples, wave.Channels, wave.SampleRate));
    }

    // ---- Internals ----

    /// <summary>Whether every channel of one frame stays at or below the level that counts as silence.</summary>
    private static bool FrameIsSilent(ReadOnlySpan<float> samples, int frame, int channels, double threshold)
    {
        int offset = frame * channels;
        for (int channel = 0; channel < channels; channel++)
        {
            if (Math.Abs(FiniteOrSilence(samples[offset + channel])) > threshold) return false;
        }
        return true;
    }

    /// <summary>
    /// Adds a run of quiet frames, projected onto seconds and onto timeline frames. The run is kept
    /// only when it lasts the requested minimum; the projection rounds to the nearest frame so a cut
    /// lands on the frame closest to the real edge instead of drifting outward by up to a frame.
    /// </summary>
    private static void AppendIfLongEnough(List<SilenceInterval> intervals, int startFrame, int endFrame,
        int minimumFrames, int sampleRate, double fps)
    {
        if (endFrame - startFrame < minimumFrames) return;
        double startSeconds = startFrame / (double)sampleRate;
        double endSeconds = endFrame / (double)sampleRate;
        intervals.Add(new SilenceInterval(startSeconds, endSeconds, TimelineFrame(startSeconds, fps),
            TimelineFrame(endSeconds, fps)));
    }

    private static int TimelineFrame(double seconds, double fps) =>
        (int)Math.Round(seconds * fps, MidpointRounding.AwayFromZero);

    /// <summary>
    /// A sample the meter can use. A value that is not finite carries no level, and dropping it would
    /// change the divisor an envelope or a mean is defined over, so it is read as the silence it
    /// effectively is.
    /// </summary>
    private static float FiniteOrSilence(float sample) => float.IsFinite(sample) ? sample : 0;

    // ---- Validation ----

    private static void ValidateChannels(int channels, string parameterName)
    {
        if (channels is < MinChannels or > MaxChannels)
            throw new ArgumentOutOfRangeException(parameterName, channels,
                $"A layout has {MinChannels}–{MaxChannels} channels.");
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

    private static void ValidateBucketCount(int bucketCount, string parameterName)
    {
        if (bucketCount is < MinBucketCount or > MaxBucketCount)
            throw new ArgumentOutOfRangeException(parameterName, bucketCount,
                $"An envelope has {MinBucketCount}–{MaxBucketCount} columns.");
    }

    private static void ValidateFps(double fps, string parameterName)
    {
        if (!double.IsFinite(fps) || fps < MinFps || fps > MaxFps)
            throw new ArgumentOutOfRangeException(parameterName, fps,
                $"A frame rate must be {MinFps:0}–{MaxFps:0} frames per second.");
    }

    private static void ValidateThreshold(double thresholdDbfs, string parameterName)
    {
        if (!double.IsFinite(thresholdDbfs) || thresholdDbfs < MinThresholdDbfs || thresholdDbfs > MaxThresholdDbfs)
            throw new ArgumentOutOfRangeException(parameterName, thresholdDbfs,
                $"A silence threshold must be {MinThresholdDbfs:0}–{MaxThresholdDbfs:0} dBFS.");
    }

    private static void ValidateMinSilence(double minSilenceSeconds, string parameterName)
    {
        if (!double.IsFinite(minSilenceSeconds) || minSilenceSeconds < 0
            || minSilenceSeconds > MaxMinSilenceSeconds)
            throw new ArgumentOutOfRangeException(parameterName, minSilenceSeconds,
                $"A minimum silence must be 0–{MaxMinSilenceSeconds:0} seconds.");
    }
}
