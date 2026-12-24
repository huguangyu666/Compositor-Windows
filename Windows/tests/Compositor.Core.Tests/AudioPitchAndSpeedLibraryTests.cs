using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The native time-shaping engine: a playback-rate change whose length is exact at 2x and 0.5x, a
/// frame-accurate reverse that never swaps stereo channels, a seamless loop whose crossfaded seams
/// keep the level and whose length follows the documented formula, and a trim that removes only the
/// silent head and tail. Illegal layouts, ratios, counts and thresholds are refused before any work.
/// <para>
/// Every expected figure is computed here rather than copied from a run, so a regression in the
/// kernel, the seam weights or the frame math shows up as a number that moved rather than as a file
/// that still opens.
/// </para>
/// </summary>
public sealed class AudioPitchAndSpeedLibraryTests
{
    private const int Rate = 48_000;

    [Fact]
    public void ResampleSpeedAtTwiceAndHalfTheRateHitsTheExactLength()
    {
        int frames = 1_000;
        float[] ramp = Ramp(frames);

        float[] faster = AudioPitchAndSpeedLibrary.ResampleSpeed(ramp, channels: 1, speedRatio: 2);
        float[] slower = AudioPitchAndSpeedLibrary.ResampleSpeed(ramp, channels: 1, speedRatio: .5);

        Assert.Equal(500, faster.Length);
        Assert.Equal(2_000, slower.Length);

        // 2x reads frames 0, 2, 4, ... and the kernel returns an exact source frame unchanged.
        for (int frame = 0; frame < faster.Length; frame++)
            Assert.Equal(ramp[frame * 2], faster[frame], 6);

        // 0.5x lands on a whole source frame on every even output frame.
        for (int frame = 0; frame < slower.Length; frame += 2)
            Assert.Equal(ramp[frame / 2], slower[frame], 6);

        // The two ends of the supported range scale by the same rule.
        Assert.Equal(250, AudioPitchAndSpeedLibrary.ResampleSpeed(ramp, channels: 1, speedRatio: 4).Length);
        Assert.Equal(4_000, AudioPitchAndSpeedLibrary.ResampleSpeed(ramp, channels: 1, speedRatio: .25).Length);
    }

    [Fact]
    public void LinearResamplingLandsOnTheExactMidpointOfASlope()
    {
        float[] ramp = Ramp(1_000);
        float[] slower = AudioPitchAndSpeedLibrary.ResampleSpeed(ramp, channels: 1, speedRatio: .5,
            interpolation: AudioResampleInterpolation.Linear);

        Assert.Equal(2_000, slower.Length);

        // Frames 1, 3, ... sit halfway between two source frames; a ramp interpolates to its midpoint.
        for (int frame = 1; frame < 1_998; frame += 2)
        {
            int index = frame / 2;
            double expected = (ramp[index] + ramp[index + 1]) * .5;
            Assert.Equal(expected, slower[frame], 6);
        }

        // Past the last source frame the tail holds the last sample instead of reading off the end.
        Assert.Equal(ramp[^1], slower[^1], 6);
    }

    [Fact]
    public void ResamplingKeepsStereoChannelsAlignedAndInTheirOwnLanes()
    {
        int frames = 640;
        var stereo = new float[frames * 2];
        for (int frame = 0; frame < frames; frame++)
        {
            stereo[frame * 2] = .5f;
            stereo[frame * 2 + 1] = -.25f;
        }

        float[] faster = AudioPitchAndSpeedLibrary.ResampleSpeed(stereo, channels: 2, speedRatio: 2);
        Assert.Equal(320 * 2, faster.Length);
        for (int frame = 0; frame < 320; frame++)
        {
            Assert.Equal(.5, faster[frame * 2], 6);
            Assert.Equal(-.25, faster[frame * 2 + 1], 6);
        }

        float[] slower = AudioPitchAndSpeedLibrary.ResampleSpeed(stereo, channels: 2, speedRatio: .5,
            interpolation: AudioResampleInterpolation.Linear);
        Assert.Equal(1_280 * 2, slower.Length);
        for (int frame = 0; frame < 1_280; frame++)
        {
            Assert.Equal(.5, slower[frame * 2], 6);
            Assert.Equal(-.25, slower[frame * 2 + 1], 6);
        }
    }

    [Fact]
    public void ReverseAudioReversesFramesAndKeepsEachChannelInPlace()
    {
        float[] stereo = [.1f, -.1f, .2f, -.2f, .3f, -.3f, .4f, -.4f];

        float[] reversed = AudioPitchAndSpeedLibrary.ReverseAudio(stereo, channels: 2);

        Assert.Equal(stereo.Length, reversed.Length);
        for (int frame = 0; frame < 4; frame++)
        {
            Assert.Equal(stereo[(3 - frame) * 2], reversed[frame * 2], 6);
            Assert.Equal(stereo[(3 - frame) * 2 + 1], reversed[frame * 2 + 1], 6);
        }

        // The last source frame is the first result frame, and its channels are not exchanged.
        Assert.Equal(.4, reversed[0], 6);
        Assert.Equal(-.4, reversed[1], 6);
    }

    [Fact]
    public void LoopSeamlessTilesWithCrossfadesAndKeepsTheLevelThroughEverySeam()
    {
        int frames = 1_000;
        var stereo = new float[frames * 2];
        for (int frame = 0; frame < frames; frame++)
        {
            stereo[frame * 2] = .25f;
            stereo[frame * 2 + 1] = -.125f;
        }

        // 0.0125 s at 8 kHz is a 100-frame seam: 3 copies - 2 overlaps = 2,800 frames.
        float[] looped = AudioPitchAndSpeedLibrary.LoopSeamless(stereo, channels: 2, sampleRate: 8_000,
            repeatCount: 3, crossfadeSeconds: .0125);

        Assert.Equal(2_800 * 2, looped.Length);
        for (int frame = 0; frame < 2_800; frame++)
        {
            Assert.Equal(.25, looped[frame * 2], 6);
            Assert.Equal(-.125, looped[frame * 2 + 1], 6);
        }
    }

    [Fact]
    public void LoopSeamlessWithOneRepeatCopiesAndZeroCrossfadeConcatenates()
    {
        float[] ramp = Ramp(100);

        Assert.True(ramp.AsSpan().SequenceEqual(AudioPitchAndSpeedLibrary.LoopSeamless(ramp, channels: 1,
            sampleRate: 8_000, repeatCount: 1)));

        float[] joined = AudioPitchAndSpeedLibrary.LoopSeamless(ramp, channels: 1, sampleRate: 8_000,
            repeatCount: 3, crossfadeSeconds: 0);

        Assert.Equal(300, joined.Length);
        Assert.True(ramp.AsSpan().SequenceEqual(joined.AsSpan(0, 100)));
        Assert.True(ramp.AsSpan().SequenceEqual(joined.AsSpan(100, 100)));
        Assert.True(ramp.AsSpan().SequenceEqual(joined.AsSpan(200)));

        // A crossfade longer than the cue is clamped to it, so two copies collapse to one cue.
        Assert.Equal(100, AudioPitchAndSpeedLibrary.LoopSeamless(ramp, channels: 1, sampleRate: 8_000,
            repeatCount: 2, crossfadeSeconds: 1).Length);
    }

    [Fact]
    public void TrimSilenceEdgesRemovesOnlyTheSilentHeadAndTail()
    {
        int frames = 100;
        var stereo = new float[frames * 2];
        for (int frame = 10; frame < 70; frame++)
        {
            stereo[frame * 2] = .5f;
            stereo[frame * 2 + 1] = .25f;
        }

        float[] trimmed = AudioPitchAndSpeedLibrary.TrimSilenceEdges(stereo, channels: 2, thresholdLinear: .005);

        Assert.Equal(60 * 2, trimmed.Length);
        Assert.Equal(.5, trimmed[0], 6);
        Assert.Equal(.25, trimmed[1], 6);
        Assert.Equal(.5, trimmed[^2], 6);
        Assert.Equal(.25, trimmed[^1], 6);

        // The head and tail are gone, but a pause inside the take is part of its timing and stays.
        var withPause = new float[6 * 2];
        withPause[0] = .5f;
        withPause[1] = .5f;
        withPause[10] = .5f;
        withPause[11] = .5f;
        float[] kept = AudioPitchAndSpeedLibrary.TrimSilenceEdges(withPause, channels: 2, thresholdLinear: .005);
        Assert.Equal(12, kept.Length);
        Assert.Equal(.5, kept[0], 6);
        Assert.Equal(.5, kept[10], 6);

        // A frame sitting exactly on the threshold counts as silence, not as signal.
        float[] atThreshold = [.25f, .25f, .5f, .5f, .25f, .25f];
        Assert.Equal(2, AudioPitchAndSpeedLibrary.TrimSilenceEdges(atThreshold, channels: 2,
            thresholdLinear: .25).Length);

        // A focused cue with one loud channel keeps the whole frame, and an all-silent cue trims to nothing.
        var oneSided = new float[6];
        oneSided[3] = .5f;
        float[] asymmetric = AudioPitchAndSpeedLibrary.TrimSilenceEdges(oneSided, channels: 2);
        Assert.Equal(2, asymmetric.Length);
        Assert.Equal(0, asymmetric[0], 6);
        Assert.Equal(.5, asymmetric[1], 6);
        Assert.Empty(AudioPitchAndSpeedLibrary.TrimSilenceEdges(new float[40], channels: 2));
    }

    [Fact]
    public void EmptyCuesProduceEmptyBuffersInsteadOfFailing()
    {
        Assert.Empty(AudioPitchAndSpeedLibrary.ResampleSpeed(Array.Empty<float>(), channels: 2, speedRatio: 2));
        Assert.Empty(AudioPitchAndSpeedLibrary.ReverseAudio(Array.Empty<float>(), channels: 2));
        Assert.Empty(AudioPitchAndSpeedLibrary.LoopSeamless(Array.Empty<float>(), channels: 2,
            sampleRate: Rate, repeatCount: 3));
        Assert.Empty(AudioPitchAndSpeedLibrary.TrimSilenceEdges(Array.Empty<float>(), channels: 2));
    }

    [Fact]
    public void WavOverloadsPreserveTheWidthAndReportWhatTheyWrote()
    {
        using var folder = new ScratchFolder();
        string inputPath = folder.File("input.wav");
        var stereo = new float[8 * 2];
        for (int frame = 0; frame < 8; frame++)
        {
            stereo[frame * 2] = .5f;
            stereo[frame * 2 + 1] = -.25f;
        }
        AudioDuckingAndFadeLibrary.WriteWav(inputPath, stereo, channels: 2, sampleRate: 8_000);

        string fastPath = folder.File("fast.wav");
        AudioSpeedResult fast = AudioPitchAndSpeedLibrary.ResampleSpeedWav(fastPath, inputPath, speedRatio: 2,
            interpolation: AudioResampleInterpolation.Linear);
        Assert.Equal(AudioSpeedOperation.Speed, fast.Operation);
        Assert.Equal(8_000, fast.SampleRate);
        Assert.Equal(2, fast.Channels);
        Assert.Equal(8, fast.SourceFrames);
        Assert.Equal(4, fast.Frames);
        Assert.Equal(2.0, fast.SpeedRatio, 6);
        Assert.Equal(Path.GetFullPath(fastPath), fast.OutputPath);
        Assert.Equal(44L + 4 * 2 * 2, fast.FileSizeBytes);
        var fastWave = AudioDuckingAndFadeLibrary.ReadWav(fastPath);
        Assert.Equal(4, fastWave.Frames);
        Assert.Equal(.5, fastWave.Samples[0], 6);
        Assert.Equal(-.25, fastWave.Samples[1], 6);

        string reversePath = folder.File("reverse.wav");
        AudioSpeedResult reverse = AudioPitchAndSpeedLibrary.ReverseWav(reversePath, inputPath);
        Assert.Equal(AudioSpeedOperation.Reverse, reverse.Operation);
        Assert.Equal(8, reverse.Frames);
        var reversedWave = AudioDuckingAndFadeLibrary.ReadWav(reversePath);
        Assert.Equal(.5, reversedWave.Samples[0], 6);
        Assert.Equal(-.25, reversedWave.Samples[1], 6);

        string loopPath = folder.File("loop.wav");
        AudioSpeedResult loop = AudioPitchAndSpeedLibrary.LoopSeamlessWav(loopPath, inputPath, repeatCount: 2,
            crossfadeSeconds: .0005); // 4 frames at 8 kHz
        Assert.Equal(AudioSpeedOperation.Loop, loop.Operation);
        Assert.Equal(2, loop.RepeatCount);
        Assert.Equal(4, loop.CrossfadeFrames);
        Assert.Equal(12, loop.Frames);
        Assert.Equal(44L + 12 * 2 * 2, loop.FileSizeBytes);

        string paddedPath = folder.File("padded.wav");
        var padded = new float[30 * 2];
        for (int frame = 10; frame < 20; frame++)
        {
            padded[frame * 2] = .5f;
            padded[frame * 2 + 1] = .25f;
        }
        AudioDuckingAndFadeLibrary.WriteWav(paddedPath, padded, channels: 2, sampleRate: 8_000);
        string trimmedPath = folder.File("trimmed.wav");
        AudioSpeedResult trim = AudioPitchAndSpeedLibrary.TrimSilenceEdgesWav(trimmedPath, paddedPath);
        Assert.Equal(AudioSpeedOperation.TrimSilence, trim.Operation);
        Assert.Equal(30, trim.SourceFrames);
        Assert.Equal(10, trim.Frames);
        Assert.Equal(44L + 10 * 2 * 2, trim.FileSizeBytes);
        var trimmedWave = AudioDuckingAndFadeLibrary.ReadWav(trimmedPath);
        Assert.Equal(10, trimmedWave.Frames);
        Assert.Equal(.5, trimmedWave.Samples[0], 6);
        Assert.Equal(.25, trimmedWave.Samples[1], 6);
    }

    [Fact]
    public void WavOverloadsRefuseWhatTheyCannotProcess()
    {
        using var folder = new ScratchFolder();
        string notWave = folder.File("notes.wav");
        File.WriteAllBytes(notWave, "this is not a RIFF/WAVE file, just some text"u8.ToArray());
        Assert.Throws<InvalidDataException>(() =>
            AudioPitchAndSpeedLibrary.ReverseWav(folder.File("reversed.wav"), notWave));

        string silentPath = folder.File("silent.wav");
        AudioDuckingAndFadeLibrary.WriteWav(silentPath, new float[20], channels: 1, sampleRate: 8_000);
        Assert.Throws<ArgumentException>(() =>
            AudioPitchAndSpeedLibrary.TrimSilenceEdgesWav(folder.File("trimmed.wav"), silentPath));
    }

    [Fact]
    public void ValidationRefusesLayoutsRatiosLengthsAndThresholdsOutsideTheirRanges()
    {
        float[] mono = new float[8];
        float[] odd = new float[9];

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.ResampleSpeed(mono, channels: 0, speedRatio: 2));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.ResampleSpeed(mono, channels: 3, speedRatio: 2));
        Assert.Throws<ArgumentException>(() =>
            AudioPitchAndSpeedLibrary.ResampleSpeed(odd, channels: 2, speedRatio: 2));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.ResampleSpeed(mono, channels: 1, speedRatio: .249));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.ResampleSpeed(mono, channels: 1, speedRatio: 4.001));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.ResampleSpeed(mono, channels: 1, speedRatio: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.ResampleSpeed(mono, channels: 1, speedRatio: double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.ResampleSpeed(mono, channels: 1, speedRatio: 2,
                interpolation: (AudioResampleInterpolation)9));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.ReverseAudio(mono, channels: 3));
        Assert.Throws<ArgumentException>(() =>
            AudioPitchAndSpeedLibrary.ReverseAudio(odd, channels: 2));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.LoopSeamless(mono, channels: 1, sampleRate: 100, repeatCount: 2));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.LoopSeamless(mono, channels: 1, Rate, repeatCount: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.LoopSeamless(mono, channels: 1, Rate, repeatCount: 1_001));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.LoopSeamless(mono, channels: 1, Rate, repeatCount: 2,
                crossfadeSeconds: -.01));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.LoopSeamless(mono, channels: 1, Rate, repeatCount: 2,
                crossfadeSeconds: 10.1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.LoopSeamless(mono, channels: 1, Rate, repeatCount: 2,
                crossfadeSeconds: double.NaN));
        Assert.Throws<ArgumentException>(() =>
            AudioPitchAndSpeedLibrary.LoopSeamless(odd, channels: 2, Rate, repeatCount: 2));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.TrimSilenceEdges(mono, channels: 3));
        Assert.Throws<ArgumentException>(() =>
            AudioPitchAndSpeedLibrary.TrimSilenceEdges(odd, channels: 2));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.TrimSilenceEdges(mono, channels: 1, thresholdLinear: -.01));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.TrimSilenceEdges(mono, channels: 1, thresholdLinear: 1.01));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioPitchAndSpeedLibrary.TrimSilenceEdges(mono, channels: 1, thresholdLinear: double.NaN));

        using var folder = new ScratchFolder();
        Assert.Throws<ArgumentException>(() =>
            AudioPitchAndSpeedLibrary.ResampleSpeedWav("   ", folder.File("input.wav"), speedRatio: 2));
        Assert.Throws<ArgumentException>(() =>
            AudioPitchAndSpeedLibrary.TrimSilenceEdgesWav(folder.File("output.wav"), "   "));
    }

    // ---- Helpers ----

    /// <summary>A straight slope through zero, so linear interpolation has an exact midpoint to prove.</summary>
    private static float[] Ramp(int frames)
    {
        var samples = new float[frames];
        for (int frame = 0; frame < frames; frame++) samples[frame] = (frame - frames / 2) * .001f;
        return samples;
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
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "compositor-audio-speed"),
                System.IO.Path.Combine(AppContext.BaseDirectory, "audio-speed-scratch"),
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
