using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The native waveform and silence analysis: an envelope whose columns together cover every frame, a
/// pause detector that finds the exact edges of each quiet span, and a loudness summary that reports
/// peaks, averages and full-scale history without inventing anything.
/// <para>
/// The signals here are built rather than recorded — a cosine that starts on its peak so a splice is
/// never a zero crossing, a run of digital silence of a known length — so every expected figure is
/// arithmetic done in the test. A regression shows up as an exact frame number that moved.
/// </para>
/// </summary>
public sealed class AudioWaveformEnvelopeLibraryTests
{
    private const int Rate = 48_000;

    /// <summary>Silence, tone, silence, tone, silence: 3.5 s with three pauses of half a second each.</summary>
    private static float[] SilenceAndSineConcatenation()
    {
        var samples = new float[24_000 + 48_000 + 24_000 + 48_000 + 24_000];
        WriteTone(samples, 24_000, 48_000);
        WriteTone(samples, 96_000, 48_000);
        return samples;
    }

    [Fact]
    public void DetectsEveryQuietSpanOfASilenceAndSineConcatenationExactly()
    {
        float[] samples = SilenceAndSineConcatenation();

        var intervals = AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(samples, channels: 1, Rate);

        // The tone's zero crossings dip a single frame under the threshold each cycle; those runs are
        // far shorter than 0.35 s, so they are not pauses and the three real gaps are the only result.
        Assert.Equal(3, intervals.Length);
        AssertSpan(intervals[0], Rate, startFrame: 0, endFrame: 24_000, startProjectFrame: 0, endProjectFrame: 30);
        AssertSpan(intervals[1], Rate, startFrame: 72_000, endFrame: 96_000, startProjectFrame: 90, endProjectFrame: 120);
        AssertSpan(intervals[2], Rate, startFrame: 144_000, endFrame: 168_000, startProjectFrame: 180,
            endProjectFrame: 210);
    }

    [Fact]
    public void KeepsOnlyRunsAtLeastTheRequestedLength()
    {
        // 0.35 s at 48 kHz is exactly 16,800 frames, so that run is a pause and one frame less is not.
        var kept = HeadAndTailTone(16_800);
        var intervals = AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(kept, channels: 1, Rate);
        var pause = Assert.Single(intervals);
        AssertSpan(pause, Rate, startFrame: 4_800, endFrame: 21_600, startProjectFrame: 6, endProjectFrame: 27);

        Assert.Empty(AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(HeadAndTailTone(16_799), channels: 1, Rate));

        // A zero minimum keeps a single frame. The material either side is a steady level rather than
        // a tone, so the one-frame gap is the only quiet frame in the cue — a cosine would dip a
        // single frame under the threshold at every zero crossing and each dip would be a result too.
        var singleFrame = new float[4_800 + 1 + 4_800];
        Array.Fill(singleFrame, .5f);
        singleFrame[4_800] = 0;
        Assert.Empty(AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(singleFrame, channels: 1, Rate));
        var shortest = Assert.Single(AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(singleFrame, channels: 1,
            Rate, minSilenceSeconds: 0));

        // A pause shorter than one project frame at 60 fps projects onto a frame range of no extent:
        // its seconds are exact, and cutting it would remove a frame of speech.
        Assert.Equal(6, shortest.StartFrame);
        Assert.Equal(6, shortest.EndFrame);
        Assert.Equal(0, shortest.DurationFrames);
        Assert.Equal(1 / (double)Rate, shortest.DurationSeconds, 9);
    }

    [Fact]
    public void ProjectsSilenceEdgesOntoTheNearestTimelineFrame()
    {
        // 400 sample frames of tone, then the pause, then a tone. At 48 kHz and 60 fps a frame is 800
        // samples, so the pause starts half a frame in and ends half a frame in: both edges land on
        // the nearest frame instead of being floored or stretched outward.
        var samples = new float[400 + 16_800 + 400];
        WriteTone(samples, 0, 400);
        WriteTone(samples, 17_200, 400);

        var intervals = AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(samples, channels: 1, Rate, fps: 60);

        var interval = Assert.Single(intervals);
        Assert.Equal(400 / (double)Rate, interval.StartSeconds, 9);
        Assert.Equal(17_200 / (double)Rate, interval.EndSeconds, 9);
        Assert.Equal(1, interval.StartFrame);
        Assert.Equal(22, interval.EndFrame);
    }

    [Fact]
    public void JudgesAFrameByItsLoudestChannel()
    {
        // A line carried by the right channel alone is speech, not a pause.
        var samples = new float[Rate * 2];
        for (int frame = 0; frame < Rate; frame++) samples[frame * 2 + 1] = .5f;
        Assert.Empty(AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(samples, channels: 2, Rate));

        // Both channels quiet is a pause that covers the whole file.
        var intervals = AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(new float[Rate * 2], channels: 2, Rate);
        var pause = Assert.Single(intervals);
        Assert.Equal(0, pause.StartFrame);
        Assert.Equal(60, pause.EndFrame);
        Assert.Equal(1, pause.DurationSeconds, 9);
    }

    [Fact]
    public void TreatsAFrameSittingExactlyOnTheThresholdAsSilence()
    {
        // -40 dBFS means a linear 0.01, and that is the loudest level the setting calls silence.
        float[] atThreshold = Constant(Rate, .01f);
        var intervals = AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(atThreshold, channels: 1, Rate);
        var pause = Assert.Single(intervals);
        Assert.Equal(0, pause.StartFrame);
        Assert.Equal(60, pause.EndFrame);

        // A hair above it is a sound, and the whole cue is speech.
        Assert.Empty(AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(Constant(Rate, .0101f), channels: 1, Rate));

        // The threshold is a level, not a fixed constant: at -60 dBFS a 0.005 cue is speech.
        Assert.Empty(AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(Constant(Rate, .005f), channels: 1, Rate,
            thresholdDbfs: -60));
        Assert.Single(AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(Constant(Rate, .005f), channels: 1, Rate,
            thresholdDbfs: -40));
    }

    [Fact]
    public void SplitsACosineIntoSingleCycleColumnsWithExactPeaks()
    {
        // 480 Hz at 48 kHz is exactly 100 frames a cycle, so 48 columns cover 48 whole cycles: the
        // extremes are the ones an exact full cycle has, and the RMS is one over the square root of two.
        var samples = new float[48_000];
        WriteTone(samples, 0, 48_000, amplitude: .7, frequency: 480);

        var envelope = AudioWaveformEnvelopeLibrary.ExtractWaveformEnvelope(samples, channels: 1, bucketCount: 48);

        Assert.Equal(48, envelope.Length);
        foreach (var bucket in envelope)
        {
            Assert.Equal(-.7, bucket.Min, 6);
            Assert.Equal(.7, bucket.Max, 6);
            Assert.Equal(.7, bucket.Peak, 6);
            Assert.Equal(.7 / Math.Sqrt(2), bucket.Rms, 4);
        }
    }

    [Fact]
    public void PartitionsEveryFrameInsteadOfSamplingThem()
    {
        // One full-scale frame between any two probe points: column 12 owns frames 12,000 through
        // 12,999, so it is the column that has to show it. Sampling the columns at their starts, or
        // reading only every Nth frame, would have dropped it and drawn a silent cue.
        var samples = new float[48_000];
        samples[12_345] = 1;

        var envelope = AudioWaveformEnvelopeLibrary.ExtractWaveformEnvelope(samples, channels: 1, bucketCount: 48);

        Assert.Equal(48, envelope.Length);
        for (int bucket = 0; bucket < envelope.Length; bucket++)
        {
            if (bucket == 12) Assert.Equal(1, envelope[bucket].Max, 6);
            else Assert.Equal(0, envelope[bucket].Peak, 6);
        }
    }

    [Fact]
    public void CoversEveryChannelOfAFrameAndNeverInventsEmptyColumns()
    {
        // A frame's columns span both channels: left up, right down.
        float[] stereo = [.5f, -.5f, .5f, -.5f];
        var framed = Assert.Single(AudioWaveformEnvelopeLibrary.ExtractWaveformEnvelope(stereo, channels: 2, bucketCount: 1));
        Assert.Equal(-.5, framed.Min, 6);
        Assert.Equal(.5, framed.Max, 6);
        Assert.Equal(.5, framed.Rms, 6);

        // Fewer frames than columns: one column per frame, and each column is that frame.
        float[] four = [.1f, .2f, .3f, .4f];
        var perFrame = AudioWaveformEnvelopeLibrary.ExtractWaveformEnvelope(four, channels: 1, bucketCount: 10);
        Assert.Equal(4, perFrame.Length);
        for (int bucket = 0; bucket < perFrame.Length; bucket++)
        {
            Assert.Equal(four[bucket], perFrame[bucket].Min, 6);
            Assert.Equal(four[bucket], perFrame[bucket].Max, 6);
            Assert.Equal(four[bucket], perFrame[bucket].Rms, 6);
        }

        // One column covers the whole cue.
        var whole = Assert.Single(AudioWaveformEnvelopeLibrary.ExtractWaveformEnvelope(four, channels: 1, bucketCount: 1));
        Assert.Equal(.1, whole.Min, 6);
        Assert.Equal(.4, whole.Max, 6);
        Assert.Equal(Math.Sqrt((.01 + .04 + .09 + .16) / 4), whole.Rms, 6);

        Assert.Empty(AudioWaveformEnvelopeLibrary.ExtractWaveformEnvelope([], channels: 2, bucketCount: 8));
    }

    [Fact]
    public void MeasuresPeakRmsAndTheCrestFactorBetweenThem()
    {
        // Nine tenths of full scale is a clean cue: the peak is that level and the RMS of a cosine is
        // the peak over the square root of two, a little over three dB below it.
        var samples = new float[48_000];
        WriteTone(samples, 0, 48_000, amplitude: .9, frequency: 480);

        var summary = AudioWaveformEnvelopeLibrary.AnalyzeLoudness(samples, channels: 1, Rate);

        Assert.Equal(.9, summary.Peak, 6);
        // The float sample is a hair under nine tenths, so the level is compared at three decimals.
        Assert.Equal(20 * Math.Log10(.9), summary.PeakDbfs, 3);
        Assert.Equal(.9 / Math.Sqrt(2), summary.Rms, 6);
        // The peak sits at -0.92 dBFS and the average at -3.93, which is the three dB a cosine's crest
        // factor is worth.
        Assert.Equal(-3.9254, summary.RmsDbfs, 3);
        Assert.Equal(3.0103, summary.DynamicRangeDb, 3);
        Assert.Equal(1, summary.DurationSeconds, 9);
        Assert.Equal(48_000, summary.Frames);
        Assert.Equal(1, summary.Channels);
        Assert.Equal(Rate, summary.SampleRate);
        Assert.False(summary.HasClipping);
        Assert.Equal(0, summary.ClippedSampleCount);

        // A compressed mix sits near 6 dB; speech clears 14 dB; the crest factor is what separates them.
        Assert.True(summary.DynamicRangeDb is > 2.9 and < 3.2);
    }

    [Fact]
    public void ReportsFullScaleHistoryAndNonFiniteSamplesHonestly()
    {
        // Both a sample past full scale and one exactly on it are past the writer's headroom, so both
        // are counted; the peak is reported as it is rather than clamped to 0 dBFS.
        float[] hot = [1.5f, -1.2f, .5f];
        var clipped = AudioWaveformEnvelopeLibrary.AnalyzeLoudness(hot, channels: 1, Rate);
        Assert.True(clipped.HasClipping);
        Assert.Equal(2, clipped.ClippedSampleCount);
        Assert.Equal(1.5, clipped.Peak, 6);
        Assert.Equal(20 * Math.Log10(1.5), clipped.PeakDbfs, 4);
        Assert.Equal(clipped.PeakDbfs - clipped.RmsDbfs, clipped.DynamicRangeDb, 9);

        // A sample that is not finite carries no level. It is read as silence and still counted, so
        // the mean is over the cue the caller actually has: two silences and one sample at one half.
        float[] damaged = [float.NaN, .5f, float.PositiveInfinity, float.NegativeInfinity];
        var measured = AudioWaveformEnvelopeLibrary.AnalyzeLoudness(damaged, channels: 1, Rate);
        Assert.Equal(.5, measured.Peak, 6);
        Assert.Equal(.25, measured.Rms, 9);
        Assert.Equal(0, measured.ClippedSampleCount);

        // Silence is the floor, never a negative infinity, and an empty cue is silent rather than an error.
        var silent = AudioWaveformEnvelopeLibrary.AnalyzeLoudness(new float[4_800], channels: 1, Rate);
        Assert.Equal(.1, silent.DurationSeconds, 9);
        Assert.Equal(AudioDuckingAndFadeLibrary.SilenceDbfs, silent.PeakDbfs, 6);
        Assert.Equal(AudioDuckingAndFadeLibrary.SilenceDbfs, silent.RmsDbfs, 6);
        Assert.Equal(0, silent.DynamicRangeDb, 9);
        Assert.False(silent.HasClipping);

        var empty = AudioWaveformEnvelopeLibrary.AnalyzeLoudness([], channels: 1, Rate);
        Assert.Equal(0, empty.Frames);
        Assert.Equal(0, empty.DurationSeconds);
        Assert.Equal(AudioDuckingAndFadeLibrary.SilenceDbfs, empty.PeakDbfs, 6);
        Assert.False(empty.HasClipping);
    }

    [Fact]
    public void FileOverloadsMeasureTheSameCueAsTheSamples()
    {
        using var folder = new ScratchFolder();
        string path = folder.File("cue.wav");
        var samples = new float[Rate];
        WriteTone(samples, Rate / 2, Rate / 2, amplitude: .5);
        AudioDuckingAndFadeLibrary.WriteWav(path, samples, channels: 1, sampleRate: Rate);

        // The pause is the first half second of the file, and it is reported on the timeline frames
        // 60 fps puts it on.
        var intervals = AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(path);
        var pause = Assert.Single(intervals);
        Assert.Equal(0, pause.StartFrame);
        Assert.Equal(30, pause.EndFrame);

        // Half the file is silence, so the first four of eight columns draw a flat line and the last
        // four carry the tone, whose half-scale peak 16-bit PCM carries exactly.
        var envelope = AudioWaveformEnvelopeLibrary.ExtractWaveformEnvelope(path, bucketCount: 8);
        Assert.Equal(8, envelope.Length);
        for (int bucket = 0; bucket < 4; bucket++) Assert.Equal(0, envelope[bucket].Peak, 6);
        for (int bucket = 4; bucket < 8; bucket++) Assert.Equal(.5, envelope[bucket].Max, 3);

        var loudness = AudioWaveformEnvelopeLibrary.AnalyzeLoudness(path);
        Assert.Equal(Rate, loudness.SampleRate);
        Assert.Equal(1, loudness.Channels);
        Assert.Equal(Rate, loudness.Frames);
        Assert.Equal(1, loudness.DurationSeconds, 9);
        Assert.Equal(.5, loudness.Peak, 3);
        Assert.False(loudness.HasClipping);

        // The one-decode overload agrees with the three passes it stands in for.
        var all = AudioWaveformEnvelopeLibrary.AnalyzeWaveform(path, bucketCount: 8);
        Assert.Equal(envelope.Length, all.Envelope.Length);
        Assert.Equal(intervals.Length, all.SilenceIntervals.Length);
        Assert.Equal(loudness.Peak, all.Loudness.Peak);
        Assert.Equal(loudness.Rms, all.Loudness.Rms);
        Assert.Equal(envelope[7].Max, all.Envelope[7].Max);
    }

    [Fact]
    public void FileOverloadsRefuseWhatTheCueReaderCannotRead()
    {
        using var folder = new ScratchFolder();
        string notWave = folder.File("notes.wav");
        File.WriteAllBytes(notWave, "this is not a RIFF/WAVE file, just some text"u8.ToArray());

        Assert.Throws<InvalidDataException>(() => AudioWaveformEnvelopeLibrary.AnalyzeLoudness(notWave));
        Assert.Throws<InvalidDataException>(() => AudioWaveformEnvelopeLibrary.ExtractWaveformEnvelope(notWave, 8));
        Assert.Throws<InvalidDataException>(() => AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(notWave));
        Assert.Throws<InvalidDataException>(() => AudioWaveformEnvelopeLibrary.AnalyzeWaveform(notWave));
        Assert.Throws<FileNotFoundException>(() =>
            AudioWaveformEnvelopeLibrary.AnalyzeLoudness(folder.File("missing.wav")));
        Assert.Throws<ArgumentException>(() => AudioWaveformEnvelopeLibrary.AnalyzeLoudness("   "));
    }

    [Fact]
    public void ValidationRefusesLayoutsLevelsAndLengthsOutsideTheirRanges()
    {
        float[] mono = new float[8];
        float[] odd = new float[9];

        // Layout: a channel count and a frame boundary.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioWaveformEnvelopeLibrary.ExtractWaveformEnvelope(mono, channels: 0, bucketCount: 4));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioWaveformEnvelopeLibrary.ExtractWaveformEnvelope(mono, channels: 9, bucketCount: 4));
        Assert.Throws<ArgumentException>(() =>
            AudioWaveformEnvelopeLibrary.ExtractWaveformEnvelope(odd, channels: 2, bucketCount: 4));
        Assert.Throws<ArgumentException>(() =>
            AudioWaveformEnvelopeLibrary.AnalyzeLoudness(odd, channels: 2, sampleRate: Rate));
        Assert.Throws<ArgumentException>(() =>
            AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(odd, channels: 2, Rate));

        // Column count.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioWaveformEnvelopeLibrary.ExtractWaveformEnvelope(mono, channels: 1, bucketCount: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioWaveformEnvelopeLibrary.ExtractWaveformEnvelope(mono, channels: 1,
                bucketCount: AudioWaveformEnvelopeLibrary.MaxBucketCount + 1));

        // Sample rate.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioWaveformEnvelopeLibrary.AnalyzeLoudness(mono, channels: 1, sampleRate: 100));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(mono, channels: 1,
                sampleRate: AudioWaveformEnvelopeLibrary.MaxSampleRate + 1));

        // Frame rate.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(mono, channels: 1, Rate, fps: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(mono, channels: 1, Rate,
                fps: AudioWaveformEnvelopeLibrary.MaxFps + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(mono, channels: 1, Rate, fps: double.NaN));

        // Silence threshold, in dBFS.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(mono, channels: 1, Rate, thresholdDbfs: -121));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(mono, channels: 1, Rate, thresholdDbfs: .5));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(mono, channels: 1, Rate, thresholdDbfs: double.NaN));

        // Minimum silence length.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(mono, channels: 1, Rate, minSilenceSeconds: -.1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(mono, channels: 1, Rate,
                minSilenceSeconds: AudioWaveformEnvelopeLibrary.MaxMinSilenceSeconds + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioWaveformEnvelopeLibrary.DetectSilenceIntervals(mono, channels: 1, Rate, minSilenceSeconds: double.NaN));
    }

    // ---- Helpers ----

    /// <summary>
    /// A tone that starts on its peak. A cosine at the head of a segment means a splice is never a zero
    /// crossing, so the silence before it ends exactly where the test says it does.
    /// </summary>
    private static void WriteTone(float[] destination, int startFrame, int frames, double amplitude = .5,
        double frequency = 440)
    {
        for (int frame = 0; frame < frames; frame++)
        {
            double seconds = frame / (double)Rate;
            destination[startFrame + frame] = (float)(amplitude * Math.Cos(2 * Math.PI * frequency * seconds));
        }
    }

    /// <summary>A tone, a run of digital silence of exactly the requested length, and a tone again.</summary>
    private static float[] HeadAndTailTone(int silenceFrames)
    {
        var samples = new float[4_800 + silenceFrames + 4_800];
        WriteTone(samples, 0, 4_800);
        WriteTone(samples, 4_800 + silenceFrames, 4_800);
        return samples;
    }

    private static float[] Constant(int frames, float value)
    {
        var samples = new float[frames];
        Array.Fill(samples, value);
        return samples;
    }

    /// <summary>One span, read in every unit it exposes: seconds, sample frames and project frames.</summary>
    private static void AssertSpan(in SilenceInterval interval, int sampleRate, int startFrame, int endFrame,
        int startProjectFrame, int endProjectFrame)
    {
        Assert.Equal(startFrame / (double)sampleRate, interval.StartSeconds, 9);
        Assert.Equal(endFrame / (double)sampleRate, interval.EndSeconds, 9);
        Assert.Equal(startProjectFrame, interval.StartFrame);
        Assert.Equal(endProjectFrame, interval.EndFrame);
        Assert.Equal((endFrame - startFrame) / (double)sampleRate, interval.DurationSeconds, 9);
        Assert.Equal(endProjectFrame - startProjectFrame, interval.DurationFrames);
    }

    /// <summary>
    /// A unique scratch folder that removes itself, so a failed assert never leaves litter. The process
    /// temp root is preferred; a hardened agent sandbox can deny it to child processes, and the test
    /// assembly's own folder is always writable, so the folder falls back there instead of failing a
    /// test for a reason that has nothing to do with the engine.
    /// </summary>
    private sealed class ScratchFolder : IDisposable
    {
        public ScratchFolder()
        {
            Path = System.IO.Path.Combine(Root(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string File(string name) => System.IO.Path.Combine(Path, name);

        private static string Root()
        {
            string[] candidates =
            [
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "compositor-audio-waveform"),
                System.IO.Path.Combine(AppContext.BaseDirectory, "audio-waveform-scratch"),
            ];
            foreach (string candidate in candidates)
            {
                try
                {
                    Directory.CreateDirectory(candidate);
                    return candidate;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Try the next candidate; the last one throwing is what should fail the test.
                }
            }
            return candidates[^1];
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A locked file is the test host's problem, not the assertion's.
            }
        }
    }
}
