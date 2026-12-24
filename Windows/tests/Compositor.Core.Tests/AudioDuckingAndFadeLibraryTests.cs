using System.Buffers.Binary;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The native ducking and fade engine: raised-cosine fades that start and end at exactly silence, a
/// sidechain that really steps the bed down by the configured amount under a voice and brings it back
/// after, a crossfade whose overlap keeps the energy and joins without a step, and peak normalization
/// that lands on its target without blowing a quiet cue up.
/// <para>
/// Every expected figure is computed here rather than copied from a run, so a regression in the ramp,
/// the envelope or the writer shows up as a number that moved rather than as a file that still opens.
/// </para>
/// </summary>
public sealed class AudioDuckingAndFadeLibraryTests
{
    private const int Rate = 48_000;

    [Fact]
    public void CosineFadesStartAndEndAtSilenceAndLeaveTheBodyAtUnity()
    {
        int frames = Rate;
        float[] samples = Constant(frames, 1, .5f);

        AudioDuckingAndFadeLibrary.ApplyCosineFades(samples, channels: 1, Rate, fadeInSeconds: .1, fadeOutSeconds: .2);

        // The first and last frames are exactly silent: that is the whole point of the ramp.
        Assert.Equal(0, samples[0], 6);
        Assert.Equal(0, samples[^1], 6);

        // Halfway up the 4,800-frame fade-in the raised cosine is exactly half, so a 0.5 cue sits on
        // 0.25; the body outside both ramps is untouched.
        Assert.Equal(.25, samples[2_400], 6);
        Assert.Equal(.5, samples[20_000], 6);

        // Halfway down the fade-out the same figure applies, measured from the end.
        Assert.Equal(.25, samples[frames - 1 - 4_800], 6);
        Assert.Equal(.5, samples[frames - 1 - 9_600 - 1], 6);
    }

    [Fact]
    public void FadesOnStereoScaleBothChannelsByTheSameFactor()
    {
        int frames = Rate / 2;
        var samples = new float[frames * 2];
        for (int frame = 0; frame < frames; frame++)
        {
            samples[frame * 2] = .5f;
            samples[frame * 2 + 1] = -.25f;
        }

        AudioDuckingAndFadeLibrary.ApplyCosineFades(samples, channels: 2, Rate, fadeInSeconds: .05, fadeOutSeconds: .05);

        Assert.Equal(0, Sample(samples, 0, 0, 2), 6);
        Assert.Equal(0, Sample(samples, 0, 1, 2), 6);
        Assert.Equal(0, Sample(samples, frames - 1, 0, 2), 6);
        Assert.Equal(.25, Sample(samples, 1_200, 0, 2), 6);
        Assert.Equal(-.125, Sample(samples, 1_200, 1, 2), 6);
        Assert.Equal(.5, Sample(samples, frames / 2, 0, 2), 6);
        Assert.Equal(-.25, Sample(samples, frames / 2, 1, 2), 6);
    }

    [Fact]
    public void AutoDuckingStepsTheBedDownUnderTheVoiceAndReleasesAfterIt()
    {
        float[] bed = Constant(Rate * 3, 1, .4f);
        float[] voice = Constant(Rate * 3, 1, 0f);
        Array.Fill(voice, .5f, Rate / 2, Rate);

        var report = AudioDuckingAndFadeLibrary.ApplyAutoDucking(bed, voice, channels: 1, Rate);

        Assert.True(report.Ducked);
        Assert.Equal(Rate, report.DuckedFrames);
        Assert.Equal(1.0, report.DuckedSeconds, 6);
        Assert.InRange(report.LowestGain, .2499, .2501);
        Assert.InRange(report.LowestGainDb, -12.05, -12.04);

        // Before the line the bed is untouched.
        Assert.Equal(.4, bed[Rate / 4], 6);
        // 0.7 s into the line the attack has long since arrived: the bed sits at the configured -12 dB.
        Assert.InRange(bed[Rate * 6 / 5] / .4, .2499, .2501);
        // After the release the bed is back, and the missed bed level is what proves it moved at all.
        Assert.True(bed[Rate * 29 / 10] > .39);
        Assert.True(bed[Rate * 29 / 10] < .4);
    }

    [Fact]
    public void AutoDuckingWithZeroTimeConstantsGatesOnTheFirstVoiceFrame()
    {
        float[] bed = Constant(Rate / 5, 1, .4f);
        float[] voice = Constant(Rate / 5, 1, 0f);
        Array.Fill(voice, .5f, 4_800, 2_400);

        AudioDuckingAndFadeLibrary.ApplyAutoDucking(bed, voice, channels: 1, Rate,
            attackSeconds: 0, releaseSeconds: 0);

        Assert.Equal(.4, bed[4_799], 6);
        Assert.Equal(.1, bed[4_800], 6);
        Assert.Equal(.1, bed[7_199], 6);
        Assert.Equal(.4, bed[7_200], 6);
    }

    [Fact]
    public void AutoDuckingLeavesTheBedAloneWhenTheVoiceNeverCrossesTheThreshold()
    {
        float[] bed = Constant(Rate, 1, .4f);
        float[] voice = Constant(Rate, 1, .5f);

        var report = AudioDuckingAndFadeLibrary.ApplyAutoDucking(bed, voice, channels: 1, Rate, thresholdLinear: .6);

        Assert.False(report.Ducked);
        Assert.Equal(0, report.DuckedFrames);
        Assert.Equal(1, report.LowestGain, 6);
        foreach (float sample in bed) Assert.Equal(.4, sample, 6);
    }

    [Fact]
    public void AutoDuckingReadsAStereoVoiceAcrossBothChannels()
    {
        float[] bed = Constant(Rate, 1, .4f);
        var voice = new float[Rate * 2];
        for (int frame = 0; frame < Rate; frame++) voice[frame * 2 + 1] = .5f;

        var report = AudioDuckingAndFadeLibrary.ApplyAutoDucking(bed, voice, channels: 1, Rate,
            attackSeconds: 0, releaseSeconds: 0, sidechainChannels: 2);

        // The right channel alone carries the line, so reading only the left would have missed it.
        Assert.Equal(Rate, report.DuckedFrames);
        Assert.Equal(.1, bed[Rate / 2], 6);
    }

    [Fact]
    public void CrossfadeKeepsItsLengthAndJoinsWithoutAStep()
    {
        const int overlapFrames = 481;
        float[] first = Constant(Rate, 2, .5f);
        float[] second = Constant(Rate, 2, -.5f);

        var joined = AudioDuckingAndFadeLibrary.CrossfadeConcat(first, second, channels: 2, Rate,
            crossfadeSeconds: overlapFrames / (double)Rate);

        Assert.Equal(Rate * 2 - overlapFrames, joined.Length / 2);
        Assert.Equal(.5, Sample(joined, 0, 0, 2), 6);
        Assert.Equal(.5, Sample(joined, 0, 1, 2), 6);
        Assert.Equal(-.5, Sample(joined, Rate * 2 - overlapFrames - 1, 0, 2), 6);

        // The overlap starts still entirely on the first cue and ends entirely on the second, so the
        // joint is continuous at both ends; the frame in the middle carries equal power from each and
        // the two opposite signs cancel exactly.
        int split = Rate - overlapFrames;
        Assert.Equal(.5, Sample(joined, split, 0, 2), 6);
        Assert.Equal(-.5, Sample(joined, Rate - 1, 0, 2), 6);
        Assert.Equal(0, Sample(joined, split + 240, 0, 2), 6);

        // A seamless join means no sample-to-sample corner anywhere, including both seams.
        Assert.True(MaxStep(joined, 2) < .01, $"the join stepped by {MaxStep(joined, 2)}");
    }

    [Fact]
    public void CrossfadeOnMonoClipsKeepsTheMonoLayout()
    {
        const int sampleRate = 8_000;
        float[] first = Constant(sampleRate / 2, 1, .25f);
        float[] second = Constant(sampleRate / 2, 1, -.25f);

        var concatenated = AudioDuckingAndFadeLibrary.CrossfadeConcat(first, second, channels: 1, sampleRate,
            crossfadeSeconds: 0);
        Assert.Equal(sampleRate, concatenated.Length);
        Assert.Equal(.25, concatenated[sampleRate / 2 - 1], 6);
        Assert.Equal(-.25, concatenated[sampleRate / 2], 6);

        var overlapped = AudioDuckingAndFadeLibrary.CrossfadeConcat(first, second, channels: 1, sampleRate,
            crossfadeSeconds: .05);
        Assert.Equal(sampleRate - 400, overlapped.Length);
        Assert.Equal(.25, overlapped[0], 6);
        Assert.Equal(-.25, overlapped[^1], 6);
    }

    [Fact]
    public void PeakNormalizationLandsOnTheTargetAndReportsItsGain()
    {
        float[] samples = [.5f, -.5f, .25f];

        double gain = AudioDuckingAndFadeLibrary.NormalizePeakDb(samples);

        double target = AudioDuckingAndFadeLibrary.FromDbfs(-1);
        Assert.Equal(target / .5, gain, 6);
        Assert.InRange(AudioDuckingAndFadeLibrary.MeasurePeak(samples), target - 1e-5, target + 1e-5);
        // Every sample takes the same gain, so the shape of the cue is unchanged.
        Assert.Equal(.25 * gain, samples[2], 6);
        Assert.Equal(-1, AudioDuckingAndFadeLibrary.ToDbfs(AudioDuckingAndFadeLibrary.MeasurePeak(samples)), 4);

        // A cue above full scale is brought down rather than left to clip the 16-bit writer.
        float[] hot = [2f, -1f];
        double attenuation = AudioDuckingAndFadeLibrary.NormalizePeakDb(hot, targetPeakDbfs: 0);
        Assert.Equal(.5, attenuation, 6);
        Assert.Equal(1, hot[0], 6);
    }

    [Fact]
    public void PeakNormalizationDefendsItsBoundaries()
    {
        // Silence has no peak to scale, so it stays silent instead of reporting an infinite gain.
        float[] silent = new float[8];
        Assert.Equal(1, AudioDuckingAndFadeLibrary.NormalizePeakDb(silent, targetPeakDbfs: 0), 6);
        foreach (float sample in silent) Assert.Equal(0, sample, 6);

        Assert.Equal(1, AudioDuckingAndFadeLibrary.NormalizePeakDb([], targetPeakDbfs: -6), 6);

        // An almost silent cue is lifted by at most the +60 dB ceiling, so dither is not turned into noise.
        float[] whisper = [.000001f];
        double ceiling = AudioDuckingAndFadeLibrary.NormalizePeakDb(whisper, targetPeakDbfs: 0);
        Assert.Equal(AudioDuckingAndFadeLibrary.MaxNormalizationGain, ceiling, 6);
        Assert.Equal(.001, whisper[0], 6);

        // A sample that is not finite is left out of the measurement, so it cannot hide the real peak.
        float[] damaged = [.5f, float.NaN];
        Assert.Equal(AudioDuckingAndFadeLibrary.FromDbfs(-1) / .5, AudioDuckingAndFadeLibrary.NormalizePeakDb(damaged), 6);

        Assert.Throws<ArgumentNullException>(() => AudioDuckingAndFadeLibrary.NormalizePeakDb(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => AudioDuckingAndFadeLibrary.NormalizePeakDb([.5f], double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => AudioDuckingAndFadeLibrary.NormalizePeakDb([.5f], 6));
        Assert.Throws<ArgumentOutOfRangeException>(() => AudioDuckingAndFadeLibrary.NormalizePeakDb([.5f], -61));
    }

    [Fact]
    public void WavRoundTripKeepsTheChannelCountAndTheSamples()
    {
        using var folder = new ScratchFolder();
        string monoPath = folder.File("mono.wav");
        string stereoPath = folder.File("stereo.wav");

        float[] mono = Constant(4, 1, .25f);
        AudioDuckingAndFadeLibrary.WriteWav(monoPath, mono, channels: 1, sampleRate: 44_100);
        var readMono = AudioDuckingAndFadeLibrary.ReadWav(monoPath);
        Assert.Equal(1, readMono.Channels);
        Assert.Equal(44_100, readMono.SampleRate);
        Assert.Equal(4, readMono.Frames);
        foreach (float sample in readMono.Samples) Assert.Equal(.25, sample, 6);

        // The header is the canonical 44-byte PCM layout at the clip's own width.
        var header = ParseWavHeader(File.ReadAllBytes(monoPath));
        Assert.Equal(1, header.Channels);
        Assert.Equal(16, header.BitsPerSample);
        Assert.Equal(44_100, header.SampleRate);
        Assert.Equal(88_200, header.ByteRate);
        Assert.Equal(2, header.BlockAlign);
        Assert.Equal(8, header.DataBytes);
        Assert.Equal(44 + 8, header.FileLength);

        var stereo = new float[6];
        for (int frame = 0; frame < 3; frame++)
        {
            stereo[frame * 2] = .5f;
            stereo[frame * 2 + 1] = -.5f;
        }
        AudioDuckingAndFadeLibrary.WriteWav(stereoPath, stereo, channels: 2, sampleRate: Rate);
        var readStereo = AudioDuckingAndFadeLibrary.ReadWav(stereoPath);
        Assert.Equal(2, readStereo.Channels);
        Assert.True(readStereo.IsStereo);
        Assert.Equal(3, readStereo.Frames);
        Assert.Equal(.5, Sample(readStereo.Samples, 0, 0, 2), 6);
        Assert.Equal(-.5, Sample(readStereo.Samples, 0, 1, 2), 6);
        Assert.Equal(3 / (double)Rate, readStereo.DurationSeconds, 9);
    }

    [Fact]
    public void FadeWavWritesAFileThatStartsAndEndsInSilence()
    {
        using var folder = new ScratchFolder();
        string input = folder.File("flat.wav");
        string output = folder.File("faded.wav");
        AudioDuckingAndFadeLibrary.WriteWav(input, Constant(8_000, 1, .5f), channels: 1, sampleRate: 8_000);

        var result = AudioDuckingAndFadeLibrary.FadeWav(output, input, fadeInSeconds: .1, fadeOutSeconds: .1);

        Assert.Equal(AudioFinishOperation.CosineFade, result.Operation);
        Assert.Equal(8_000, result.SampleRate);
        Assert.Equal(1, result.Channels);
        Assert.Equal(8_000, result.Frames);
        Assert.Equal(1.0, result.DurationSeconds, 6);
        Assert.Equal(44 + 8_000 * 2, result.FileSizeBytes);
        Assert.Equal(Path.GetFullPath(output), result.OutputPath);

        var faded = AudioDuckingAndFadeLibrary.ReadWav(output);
        Assert.Equal(0, faded.Samples[0], 6);
        Assert.Equal(0, faded.Samples[^1], 6);
        Assert.Equal(.5, faded.Samples[4_000], 6);
        Assert.InRange(result.Peak, .49, .51);
        Assert.True(result.PeakDbfs is > -6.1 and < -6.0);
    }

    [Fact]
    public void DuckWavDucksTheBedUnderAFileAtAnotherRateAndPlacesTheVoice()
    {
        using var folder = new ScratchFolder();
        string bedPath = folder.File("bed.wav");
        string voicePath = folder.File("voice.wav");
        string outputPath = folder.File("ducked.wav");

        // The bed is stereo at 48 kHz and the take is mono at 44.1 kHz, which is the ordinary mismatch.
        var bed = new float[Rate * 2 * 2];
        for (int frame = 0; frame < Rate * 2; frame++)
        {
            bed[frame * 2] = .4f;
            bed[frame * 2 + 1] = .4f;
        }
        AudioDuckingAndFadeLibrary.WriteWav(bedPath, bed, channels: 2, sampleRate: Rate);
        AudioDuckingAndFadeLibrary.WriteWav(voicePath, Constant(44_100, 1, .5f), channels: 1, sampleRate: 44_100);

        var result = AudioDuckingAndFadeLibrary.DuckWav(outputPath, bedPath, voicePath,
            fadeInSeconds: .05, fadeOutSeconds: .05, voiceOffsetSeconds: .5, normalizePeakDbfs: -1);

        Assert.Equal(AudioFinishOperation.AutoDucking, result.Operation);
        Assert.Equal(2, result.Channels);
        Assert.Equal(Rate, result.SampleRate);
        Assert.Equal(Rate * 2, result.Frames);
        Assert.Equal(1.0, result.DuckedSeconds, 6);
        Assert.True(result.Ducked);
        Assert.True(result.GainApplied > 1.5);

        var ducked = AudioDuckingAndFadeLibrary.ReadWav(outputPath);
        double before = Sample(ducked.Samples, Rate / 4, 0, 2);
        double under = Sample(ducked.Samples, Rate * 6 / 5, 0, 2);
        Assert.True(before > .85);
        // 0.7 s into the take the bed sits at the -12 dB the default asks for, applied to the same bed.
        Assert.InRange(under / before, .248, .252);
        Assert.Equal(0, Sample(ducked.Samples, 0, 0, 2), 6);
        Assert.Equal(0, Sample(ducked.Samples, Rate * 2 - 1, 1, 2), 6);
    }

    [Fact]
    public void CrossfadeWavsJoinsTwoFilesOfDifferentWidthsAndRates()
    {
        using var folder = new ScratchFolder();
        string firstPath = folder.File("first.wav");
        string secondPath = folder.File("second.wav");
        string outputPath = folder.File("joined.wav");

        AudioDuckingAndFadeLibrary.WriteWav(firstPath, Constant(4_000, 1, .4f), channels: 1, sampleRate: 8_000);
        AudioDuckingAndFadeLibrary.WriteWav(secondPath, Constant(8_000, 2, -.4f), channels: 2, sampleRate: 16_000);

        var result = AudioDuckingAndFadeLibrary.CrossfadeWavs(outputPath, firstPath, secondPath, crossfadeSeconds: .05);

        // The first file sets the rate, the widest file sets the channel count, and the second file is
        // resampled onto that rate before the join: 4,000 + 4,000 - 400 frames.
        Assert.Equal(AudioFinishOperation.Crossfade, result.Operation);
        Assert.Equal(2, result.Channels);
        Assert.Equal(8_000, result.SampleRate);
        Assert.Equal(7_600, result.Frames);
        Assert.Equal(.95, result.DurationSeconds, 6);

        var joined = AudioDuckingAndFadeLibrary.ReadWav(outputPath);
        Assert.Equal(2, joined.Channels);
        Assert.Equal(.4, Sample(joined.Samples, 0, 0, 2), 3);
        Assert.Equal(.4, Sample(joined.Samples, 0, 1, 2), 3);
        Assert.Equal(-.4, Sample(joined.Samples, 7_599, 0, 2), 3);
        Assert.Equal(-.4, Sample(joined.Samples, 7_599, 1, 2), 3);
    }

    [Fact]
    public void ReadWavRefusesWhatItCannotProcess()
    {
        using var folder = new ScratchFolder();
        string notWave = folder.File("notes.wav");
        string goodWave = folder.File("good.wav");
        File.WriteAllBytes(notWave, "this is not a RIFF/WAVE file, just some text"u8.ToArray());
        AudioDuckingAndFadeLibrary.WriteWav(goodWave, Constant(4, 1, .25f), channels: 1, sampleRate: 8_000);

        Assert.Throws<InvalidDataException>(() => AudioDuckingAndFadeLibrary.ReadWav(notWave));
        Assert.Throws<FileNotFoundException>(() => AudioDuckingAndFadeLibrary.ReadWav(folder.File("missing.wav")));
        Assert.Throws<ArgumentException>(() => AudioDuckingAndFadeLibrary.ReadWav("  "));

        Assert.False(AudioDuckingAndFadeLibrary.TryReadWav(notWave, out var failed));
        Assert.Null(failed);
        Assert.False(AudioDuckingAndFadeLibrary.TryReadWav(folder.File("missing.wav"), out _));

        Assert.True(AudioDuckingAndFadeLibrary.TryReadWav(goodWave, out var read));
        Assert.NotNull(read);
        Assert.Equal(4, read!.Frames);
    }

    [Fact]
    public void ValidationRefusesLayoutsLevelsAndLengthsOutsideTheirRanges()
    {
        float[] mono = new float[8];
        float[] odd = new float[9];

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioDuckingAndFadeLibrary.ApplyCosineFades(mono, channels: 3, Rate, .1, .1));
        Assert.Throws<ArgumentException>(() =>
            AudioDuckingAndFadeLibrary.ApplyCosineFades(odd, channels: 2, Rate, .1, .1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioDuckingAndFadeLibrary.ApplyCosineFades(mono, channels: 1, Rate, -.1, .1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioDuckingAndFadeLibrary.ApplyCosineFades(mono, channels: 1, Rate, .1, double.NaN));
        Assert.Throws<ArgumentNullException>(() =>
            AudioDuckingAndFadeLibrary.ApplyCosineFades(null!, channels: 1, Rate, .1, .1));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioDuckingAndFadeLibrary.ApplyAutoDucking(mono, mono, channels: 1, Rate, thresholdLinear: 2));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioDuckingAndFadeLibrary.ApplyAutoDucking(mono, mono, channels: 1, Rate, duckGainLinear: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioDuckingAndFadeLibrary.ApplyAutoDucking(mono, mono, channels: 1, Rate, sidechainChannels: 3));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioDuckingAndFadeLibrary.ApplyAutoDucking(mono, mono, channels: 1, Rate, attackSeconds: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioDuckingAndFadeLibrary.ApplyAutoDucking(mono, mono, channels: 1, Rate, releaseSeconds: 6));
        Assert.Throws<ArgumentException>(() =>
            AudioDuckingAndFadeLibrary.ApplyAutoDucking(mono, odd, channels: 1, Rate, sidechainChannels: 2));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioDuckingAndFadeLibrary.CrossfadeConcat(mono, mono, channels: 0, Rate, .1));
        Assert.Throws<ArgumentException>(() =>
            AudioDuckingAndFadeLibrary.CrossfadeConcat(odd, mono, channels: 2, Rate, .1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioDuckingAndFadeLibrary.CrossfadeConcat(mono, mono, channels: 1, Rate, -.1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioDuckingAndFadeLibrary.CrossfadeConcat(mono, mono, channels: 1, sampleRate: 100, crossfadeSeconds: .1));

        using var folder = new ScratchFolder();
        Assert.Throws<ArgumentException>(() =>
            AudioDuckingAndFadeLibrary.WriteWav(folder.File("bad.wav"), odd, channels: 2, Rate));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioDuckingAndFadeLibrary.WriteWav(folder.File("bad.wav"), mono, channels: 1, sampleRate: 100));
        Assert.Throws<ArgumentException>(() =>
            AudioDuckingAndFadeLibrary.WriteWav("   ", mono, channels: 2, Rate));
        Assert.Throws<ArgumentException>(() => new AudioWave([1f], channels: 2, Rate));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AudioWave(mono, channels: 2, sampleRate: 100));
    }

    [Fact]
    public void LevelsRoundTripThroughDecibels()
    {
        Assert.Equal(0, AudioDuckingAndFadeLibrary.ToDbfs(1), 9);
        Assert.Equal(-6.02, AudioDuckingAndFadeLibrary.ToDbfs(.5), 2);
        Assert.Equal(.5, AudioDuckingAndFadeLibrary.FromDbfs(-6.0206), 6);
        Assert.Equal(AudioDuckingAndFadeLibrary.SilenceDbfs, AudioDuckingAndFadeLibrary.ToDbfs(0), 6);
        Assert.Equal(AudioDuckingAndFadeLibrary.SilenceDbfs, AudioDuckingAndFadeLibrary.ToDbfs(double.NaN), 6);
        Assert.Equal(.05, AudioDuckingAndFadeLibrary.FromDbfs(AudioDuckingAndFadeLibrary.ToDbfs(.05)), 9);
    }

    // ---- Helpers ----

    private static float[] Constant(int frames, int channels, float value)
    {
        var samples = new float[frames * channels];
        Array.Fill(samples, value);
        return samples;
    }

    private static double Sample(float[] interleaved, int frame, int channel, int channels) =>
        interleaved[frame * channels + channel];

    /// <summary>The largest jump between neighboring frames, which is what a click would show up as.</summary>
    private static double MaxStep(ReadOnlySpan<float> interleaved, int channels)
    {
        int frames = interleaved.Length / channels;
        double largest = 0;
        for (int frame = 1; frame < frames; frame++)
        {
            for (int channel = 0; channel < channels; channel++)
            {
                double step = Math.Abs(interleaved[frame * channels + channel]
                    - interleaved[(frame - 1) * channels + channel]);
                if (step > largest) largest = step;
            }
        }
        return largest;
    }

    /// <summary>The header fields a canonical 16-bit WAV has to declare, read back off the disk.</summary>
    private readonly record struct WavHeader(int Channels, int SampleRate, int ByteRate, int BlockAlign,
        int BitsPerSample, int DataBytes, long FileLength);

    private static WavHeader ParseWavHeader(byte[] bytes)
    {
        Assert.True(bytes.Length >= AudioDuckingAndFadeLibrary.WavHeaderBytes,
            "the file is shorter than a WAV header");
        var span = bytes.AsSpan();
        int formatChunkBytes = BinaryPrimitives.ReadInt32LittleEndian(span[16..]);
        int dataOffset = 20 + formatChunkBytes;
        return new WavHeader(
            BinaryPrimitives.ReadInt16LittleEndian(span[22..]),
            BinaryPrimitives.ReadInt32LittleEndian(span[24..]),
            BinaryPrimitives.ReadInt32LittleEndian(span[28..]),
            BinaryPrimitives.ReadInt16LittleEndian(span[32..]),
            BinaryPrimitives.ReadInt16LittleEndian(span[34..]),
            BinaryPrimitives.ReadInt32LittleEndian(span[(dataOffset + 4)..]),
            bytes.Length);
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
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "compositor-audio-ducking"),
                System.IO.Path.Combine(AppContext.BaseDirectory, "audio-ducking-scratch"),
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
