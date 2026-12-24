using System.Buffers.Binary;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The native multitrack mixer: tracks that sum exactly at their sample offsets, a sidechain that
/// really pulls the bed down by the configured amount while leaving the trigger alone, raised-cosine
/// fades that start and end at silence, peak normalization that lands on the target without ever
/// passing full scale, and linear resampling that lines two rates up on the same grid.
/// <para>
/// Every expected figure is computed here rather than copied from a run, so a regression in the
/// envelope, the fade curve or the writer shows up as a number that moved.
/// </para>
/// </summary>
public sealed class AudioMixLibraryTests
{
    private const int Rate = 48_000;

    [Fact]
    public void MixingTwoTracksSumsTheirSamplesAtTheSampleOffset()
    {
        var bed = AudioClipBuffer.FromMono(Constant(Rate / 10, .2f), Rate);
        var hit = AudioClipBuffer.FromMono(Constant(Rate / 10, .3f), Rate);

        var result = AudioMixLibrary.MixBuffers(
        [
            new AudioTrackBuffer(bed),
            new AudioTrackBuffer(hit, StartOffsetSec: .05, Gain: .5),
        ], fadeInSec: 0, fadeOutSec: 0, normalizePeak: false);

        Assert.Equal(7_200, result.Frames);
        Assert.Equal(Rate, result.SampleRate);
        Assert.Equal(.2, Sample(result, 0), 5);
        Assert.Equal(.2, Sample(result, 2_399), 5);
        // 0.05 s is exactly frame 2,400 at 48 kHz, so the first hit frame carries both signals.
        Assert.Equal(.35, Sample(result, 2_400), 5);
        Assert.Equal(.35, Sample(result, 4_799, channel: 1), 5);
        // Past the bed the hit keeps its own half gain on both channels.
        Assert.Equal(.15, Sample(result, 4_800), 5);
        Assert.Equal(.15, Sample(result, 7_199, channel: 1), 5);

        Assert.Equal(2, result.Tracks.Count);
        Assert.Equal(.2, result.Tracks[0].Peak, 5);
        Assert.Equal(.15, result.Tracks[1].Peak, 5);
        // Mixing never writes back into the caller's clips.
        Assert.Equal(.2f, bed.StereoSamples[0]);
        Assert.Equal(.3f, hit.StereoSamples[0]);
    }

    [Fact]
    public void SidechainDuckingPullsTheBedDownWithoutTouchingTheVoice()
    {
        int totalFrames = Rate * 4;
        var bed = AudioClipBuffer.FromMono(Constant(totalFrames, .25f), Rate);
        var voice = AudioClipBuffer.FromMono(Constant(Rate, .5f), Rate);
        AudioTrackBuffer[] tracks =
        [
            new(bed),
            new(voice, StartOffsetSec: .5, Gain: 1, IsDuckingTrigger: true),
        ];

        var ducked = AudioMixLibrary.MixBuffers(tracks, fadeInSec: 0, fadeOutSec: 0, normalizePeak: false);
        var unducked = AudioMixLibrary.MixBuffers(tracks, fadeInSec: 0, fadeOutSec: 0, normalizePeak: false,
            ducking: new DuckingOptions { GainDb = 0 });

        Assert.True(ducked.Ducked);
        Assert.False(unducked.Ducked);
        Assert.InRange(ducked.DuckingSeconds, 1.0, 1.2);

        // The difference between the two mixes is only the bed: the voice cancels exactly, which is
        // what proves the trigger track was not ducked. Measured over 1.0-1.5 s, well past the attack.
        double expectedReduction = 1 - Math.Pow(10, AudioMixLibrary.DefaultDuckGainDb / 20);
        double duckedBedSquares = 0;
        int measuredFrames = 0;
        for (int frame = Rate; frame < Rate * 3 / 2; frame++)
        {
            double reduction = (Sample(unducked, frame) - Sample(ducked, frame)) / .25;
            Assert.InRange(reduction, expectedReduction - .01, expectedReduction + .01);
            double removedBed = unducked.StereoSamples[frame * 2] - ducked.StereoSamples[frame * 2];
            double remainingBed = .25 - removedBed;
            duckedBedSquares += remainingBed * remainingBed;
            measuredFrames++;
        }
        // The bed's own energy over the line sits at the configured -8 dB, not merely below where it began.
        double bedRatio = Math.Sqrt(duckedBedSquares / measuredFrames) / .25;
        Assert.InRange(bedRatio, Math.Pow(10, AudioMixLibrary.DefaultDuckGainDb / 20) - .01,
            Math.Pow(10, AudioMixLibrary.DefaultDuckGainDb / 20) + .01);

        // Before the line the two mixes are the same signal, and long after it the release has
        // brought the bed back to unity.
        Assert.Equal(Sample(unducked, 1_000), Sample(ducked, 1_000), 6);
        Assert.InRange(Math.Abs(Sample(unducked, Rate * 39 / 10) - Sample(ducked, Rate * 39 / 10)), 0, .02);
        Assert.True(Sample(ducked, Rate * 2) < Sample(unducked, Rate * 2));
    }

    [Fact]
    public void MixTracksDucksTheBedFromATriggerFile()
    {
        using var folder = new ScratchFolder();
        string bedPath = folder.File("bed.wav");
        string voicePath = folder.File("voice.wav");
        string duckedPath = folder.File("ducked.wav");
        string plainPath = folder.File("plain.wav");
        WriteWav16(bedPath, Constant(Rate * 2, .25f), Rate, channels: 1);
        WriteWav16(voicePath, Constant(Rate, .5f), Rate, channels: 1);

        var ducked = AudioMixLibrary.MixTracks(duckedPath,
        [
            new AudioTrackInput(bedPath),
            new AudioTrackInput(voicePath, StartOffsetSec: .5, IsDuckingTrigger: true),
        ], fadeInSec: 0, fadeOutSec: 0, normalizePeak: false);
        var plain = AudioMixLibrary.MixTracks(plainPath,
        [
            new AudioTrackInput(bedPath),
            new AudioTrackInput(voicePath, StartOffsetSec: .5),
        ], fadeInSec: 0, fadeOutSec: 0, normalizePeak: false);

        Assert.True(ducked.Ducked);
        Assert.False(plain.Ducked);
        Assert.Equal(plain.Frames, ducked.Frames);
        Assert.Equal(Rate * 2, ducked.Frames);
        // 1.2 s is inside the line and past the attack, so the file trigger holds the bed at the
        // configured depth.
        double reduction = (Sample(plain, 57_600) - Sample(ducked, 57_600)) / .25;
        Assert.InRange(reduction, .59, .61);
        Assert.True(Sample(ducked, 57_600) < Sample(plain, 57_600));
        Assert.True(File.Exists(duckedPath) && File.Exists(plainPath));
    }

    [Fact]
    public void ATriggerTrackIsNeverDuckedByItsOwnEnergy()
    {
        var voice = AudioClipBuffer.FromMono(Constant(Rate / 2, .5f), Rate);

        var result = AudioMixLibrary.MixBuffers(
            [new AudioTrackBuffer(voice, IsDuckingTrigger: true)],
            fadeInSec: 0, fadeOutSec: 0, normalizePeak: false);

        Assert.False(result.Ducked);
        Assert.Equal(0, result.DuckingSeconds);
        Assert.All(result.StereoSamples, sample => Assert.Equal(.5, sample, 6));
    }

    [Fact]
    public void FadesRampTheHeadAndTailWithARaisedCosine()
    {
        var clip = AudioClipBuffer.FromMono(Constant(Rate, .5f), Rate);

        var result = AudioMixLibrary.MixBuffers([new AudioTrackBuffer(clip)],
            fadeInSec: .01, fadeOutSec: .02, normalizePeak: false);

        Assert.Equal(0, Sample(result, 0));
        Assert.Equal(0, Sample(result, Rate - 1));
        // A 10 ms fade at 48 kHz is 480 frames; the half-way frame is the half-way gain.
        Assert.Equal(.25, Sample(result, 240), 4);
        Assert.Equal(.5, Sample(result, 480), 4);
        Assert.Equal(.5, Sample(result, Rate / 2), 4);
        // A 20 ms fade-out is 960 frames, so 480 frames from the end is half gain.
        Assert.Equal(.25, Sample(result, Rate - 481), 4);

        double previous = -1;
        for (int frame = 0; frame <= 480; frame += 20)
        {
            double current = Sample(result, frame);
            Assert.True(current >= previous, $"fade-in dipped at frame {frame}: {current} after {previous}");
            previous = current;
        }
        previous = 0;
        for (int frame = 0; frame <= 960; frame += 20)
        {
            double current = Sample(result, Rate - 1 - frame);
            Assert.True(current >= previous, $"fade-out dipped at frame {frame}: {current} after {previous}");
            previous = current;
        }
    }

    [Fact]
    public void AFadeLongerThanTheMixIsClampedToIt()
    {
        var clip = AudioClipBuffer.FromMono(Constant(Rate / 10, .5f), Rate);

        var result = AudioMixLibrary.MixBuffers([new AudioTrackBuffer(clip)],
            fadeInSec: 1, fadeOutSec: 1, normalizePeak: false);

        Assert.Equal(Rate / 10, result.Frames);
        Assert.Equal(0, Sample(result, 0));
        Assert.Equal(0, Sample(result, result.Frames - 1));
        // Both ramps are clamped to the whole clip, so the middle takes the smaller of the two.
        Assert.Equal(.25, Sample(result, result.Frames / 2), 3);
    }

    [Fact]
    public void PeakNormalizationLandsOnTheTargetAndNeverExceedsFullScale()
    {
        var loud = new AudioTrackBuffer[8];
        for (int i = 0; i < loud.Length; i++)
            loud[i] = new AudioTrackBuffer(AudioClipBuffer.FromMono(Constant(1_000, .3f), Rate));

        var result = AudioMixLibrary.MixBuffers(loud, fadeInSec: 0, fadeOutSec: 0);

        Assert.Equal(2.4, result.Peak / result.NormalizationGain, 5);
        Assert.Equal(AudioMixLibrary.NormalizedPeak, result.Peak, 5);
        Assert.Equal(AudioMixLibrary.NormalizedPeak / 2.4, result.NormalizationGain, 5);
        Assert.All(result.StereoSamples, sample => Assert.InRange(Math.Abs(sample), 0, 1));

        var quiet = AudioMixLibrary.MixBuffers(
            [new AudioTrackBuffer(AudioClipBuffer.FromMono(Constant(1_000, .01f), Rate))],
            fadeInSec: 0, fadeOutSec: 0);
        Assert.Equal(AudioMixLibrary.NormalizedPeak, quiet.Peak, 5);
        Assert.Equal(AudioMixLibrary.NormalizedPeak / .01, quiet.NormalizationGain, 3);

        // Silence has no peak to normalize, so it stays silence instead of dividing by zero.
        var silent = AudioMixLibrary.MixBuffers(
            [new AudioTrackBuffer(AudioClipBuffer.FromMono(new float[1_000], Rate))],
            fadeInSec: 0, fadeOutSec: 0);
        Assert.Equal(0, silent.Peak);
        Assert.Equal(1, silent.NormalizationGain, 6);
    }

    [Fact]
    public void LinearResamplingInterpolatesOntoTheNeighbouringFrames()
    {
        var ramp = AudioClipBuffer.FromStereo([0, 0, .1f, .1f, .2f, .2f, .3f, .3f], 8_000);

        var doubled = AudioMixLibrary.Resample(ramp, 16_000);

        Assert.Equal(16_000, doubled.SampleRate);
        Assert.Equal(8, doubled.Frames);
        float[] expected = [0, .1f / 2, .1f, .1f * 1.5f, .2f, .2f * 1.25f, .3f, .3f];
        for (int frame = 0; frame < expected.Length; frame++)
        {
            Assert.Equal(expected[frame], doubled.StereoSamples[frame * 2], 5);
            Assert.Equal(expected[frame], doubled.StereoSamples[frame * 2 + 1], 5);
        }
        // A clip already on the grid is handed back, not copied.
        Assert.Same(ramp, AudioMixLibrary.Resample(ramp, 8_000));
    }

    [Fact]
    public void MonoSourcesReachBothChannelsAtTheHighestRate()
    {
        using var folder = new ScratchFolder();
        string monoPath = folder.File("narration-mono.wav");
        string bedPath = folder.File("bed-stereo.wav");
        string output = folder.File("mix.wav");
        WriteWav16(monoPath, Constant(22_050, .2f), 22_050, channels: 1);
        WriteWav16(bedPath, new float[2], Rate, channels: 2);

        var result = AudioMixLibrary.MixTracks(output,
        [
            new AudioTrackInput(monoPath),
            new AudioTrackInput(bedPath),
        ], fadeInSec: 0, fadeOutSec: 0, normalizePeak: false);

        Assert.Equal(Rate, result.SampleRate);
        Assert.Equal(Rate, result.Frames);
        Assert.Equal(1, result.Tracks[0].SourceChannels);
        Assert.True(result.Tracks[0].Resampled);
        Assert.Equal(2, result.Tracks[1].SourceChannels);
        Assert.False(result.Tracks[1].Resampled);

        var written = AudioMixLibrary.ReadWav(output);
        Assert.Equal(Rate, written.Frames);
        for (int frame = 100; frame < Rate - 100; frame += 997)
        {
            // The mono source is copied to both channels and holds its level through the resample.
            Assert.Equal(.2, written.StereoSamples[frame * 2], 3);
            Assert.Equal(written.StereoSamples[frame * 2], written.StereoSamples[frame * 2 + 1], 6);
        }
    }

    [Fact]
    public void MixTracksWritesACanonicalStereoWavThatReadsBack()
    {
        using var folder = new ScratchFolder();
        string tonePath = folder.File("tone.wav");
        string output = folder.File("mixed.wav");
        WriteWav16(tonePath, Tone(Rate / 2, 440, .4), Rate, channels: 1);

        var result = AudioMixLibrary.MixTracks(output, [new AudioTrackInput(tonePath)],
            fadeInSec: .01, fadeOutSec: .02);

        var header = ParseWav16(output);
        Assert.Equal((byte)'R', header.Riff[0]);
        Assert.Equal((byte)'I', header.Riff[1]);
        Assert.Equal((byte)'F', header.Riff[2]);
        Assert.Equal((byte)'F', header.Riff[3]);
        Assert.Equal((byte)'f', header.Fmt[0]);
        Assert.Equal(16, header.FormatChunkBytes);
        Assert.Equal(1, header.PcmFormat);
        Assert.Equal(2, header.Channels);
        Assert.Equal(16, header.BitsPerSample);
        Assert.Equal(Rate, header.SampleRate);
        Assert.Equal(Rate * 4, header.ByteRate);
        Assert.Equal(4, header.BlockAlign);
        Assert.Equal(result.Frames, header.Frames);
        Assert.Equal(AudioMixLibrary.WavHeaderBytes + header.Frames * 4L, header.FileLength);
        Assert.True(header.FileLength > 1_000);

        var written = AudioMixLibrary.ReadWav(output);
        Assert.Equal(result.Frames, written.Frames);
        Assert.InRange(written.StereoSamples[Rate / 4], result.StereoSamples[Rate / 4] - .001f,
            result.StereoSamples[Rate / 4] + .001f);
        // The default 50 ms fade-in and 350 ms fade-out clamp the file at both ends.
        Assert.Equal(0, written.StereoSamples[0], 6);
        Assert.Equal(0, written.StereoSamples[^1], 6);
        Assert.InRange(result.Peak, 0, 1);
    }

    [Fact]
    public void CrossfadeJoinsTwoClipsWithoutADipOrAClick()
    {
        var first = AudioClipBuffer.FromMono(Constant(1_000, .5f), Rate);
        var same = AudioClipBuffer.FromMono(Constant(800, .5f), Rate);
        var inverted = AudioClipBuffer.FromMono(Constant(800, -.5f), Rate);
        double overlap = 100.0 / Rate;

        var linear = AudioMixLibrary.Crossfade(first, same, overlap, AudioCrossfadeCurve.Linear);

        Assert.Equal(1_700, linear.Frames);
        for (int frame = 890; frame < 1_010; frame++) Assert.Equal(.5, SampleOf(linear, frame), 4);
        Assert.Equal(.5, SampleOf(linear, 1_699, channel: 1), 4);

        var equalPower = AudioMixLibrary.Crossfade(first, same, overlap, AudioCrossfadeCurve.EqualPower);
        // Equal power keeps the summed power constant, so a correlated pair is +3 dB at dead center.
        Assert.Equal(.5 * Math.Sqrt(2), SampleOf(equalPower, 949), 3);
        Assert.Equal(.5, SampleOf(equalPower, 999), 4);
        Assert.Equal(.5, SampleOf(equalPower, 1_000), 4);

        var concatenated = AudioMixLibrary.Crossfade(first, inverted, 0, AudioCrossfadeCurve.Linear);
        Assert.Equal(1_800, concatenated.Frames);
        Assert.Equal(.5, SampleOf(concatenated, 999), 5);
        Assert.Equal(-.5, SampleOf(concatenated, 1_000), 5);
    }

    [Fact]
    public void CrossfadeWavsWritesTheJoinedFile()
    {
        using var folder = new ScratchFolder();
        string firstPath = folder.File("a.wav");
        string secondPath = folder.File("b.wav");
        string output = folder.File("joined.wav");
        WriteWav16(firstPath, Constant(Rate, .3f), Rate, channels: 1);
        WriteWav16(secondPath, Constant(Rate * 2, .3f), Rate, channels: 2);

        var joined = AudioMixLibrary.CrossfadeWavs(output, firstPath, secondPath, .01, AudioCrossfadeCurve.Linear);

        Assert.Equal(2 * Rate - 480, joined.Frames);
        var header = ParseWav16(output);
        Assert.Equal(joined.Frames, header.Frames);
        Assert.Equal(Rate, header.SampleRate);
        Assert.Equal(2, header.Channels);
        var written = AudioMixLibrary.ReadWav(output);
        Assert.Equal(.3, written.StereoSamples[Rate], 3);
        Assert.Equal(.3, written.StereoSamples[(2 * Rate - 500) * 2], 3);
    }

    [Fact]
    public void BadInputIsRefusedWithoutWritingAnything()
    {
        using var folder = new ScratchFolder();
        string good = folder.File("good.wav");
        string garbage = folder.File("garbage.wav");
        string output = folder.File("out.wav");
        WriteWav16(good, Constant(Rate / 10, .1f), Rate, channels: 1);
        File.WriteAllText(garbage, "this is not a RIFF file");

        Assert.Throws<ArgumentException>(() => AudioMixLibrary.MixTracks("", [new AudioTrackInput(good)]));
        Assert.Throws<ArgumentNullException>(() => AudioMixLibrary.MixTracks(output, null!));
        Assert.Throws<ArgumentException>(() => AudioMixLibrary.MixTracks(output, []));
        Assert.Throws<FileNotFoundException>(() =>
            AudioMixLibrary.MixTracks(output, [new AudioTrackInput(folder.File("missing.wav"))]));
        Assert.Throws<InvalidDataException>(() =>
            AudioMixLibrary.MixTracks(output, [new AudioTrackInput(garbage)]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioMixLibrary.MixTracks(output, [new AudioTrackInput(good, StartOffsetSec: -1)]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioMixLibrary.MixTracks(output, [new AudioTrackInput(good, Gain: -1)]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioMixLibrary.MixTracks(output, [new AudioTrackInput(good, StartOffsetSec: AudioMixLibrary.MaxMixSeconds + 1)]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioMixLibrary.MixTracks(output, [new AudioTrackInput(good)], fadeInSec: -1));
        Assert.Throws<ArgumentException>(() =>
            AudioMixLibrary.WriteWav16BitStereo(output, new float[3], Rate));
        Assert.Throws<ArgumentException>(() => AudioMixLibrary.ReadWav(""));
        Assert.Throws<FileNotFoundException>(() => AudioMixLibrary.ReadWav(folder.File("missing.wav")));
        Assert.Throws<InvalidDataException>(() => AudioMixLibrary.ReadWav(garbage));
        Assert.Throws<ArgumentException>(() => AudioMixLibrary.MixBuffers([]).StereoSamples.Length.ToString());
        Assert.Throws<ArgumentNullException>(() => AudioMixLibrary.MixBuffers([default]).StereoSamples.Length.ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioMixLibrary.Crossfade(AudioClipBuffer.FromMono(Constant(100, .1f), Rate),
                AudioClipBuffer.FromMono(Constant(100, .1f), Rate), -.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => AudioMixLibrary.MixBuffers(
            [new AudioTrackBuffer(AudioClipBuffer.FromMono(Constant(100, .1f), Rate))],
            ducking: new DuckingOptions { GainDb = 3 }));

        Assert.False(File.Exists(output), "a refused mix must not leave a file at the output path");
        Assert.False(AudioMixLibrary.TryReadWav(garbage, out var unreadable));
        Assert.Null(unreadable);
        Assert.True(AudioMixLibrary.TryReadWav(good, out var readable));
        Assert.Equal(Rate / 10, readable!.Frames);
    }

    // ---- Fixtures ----

    private static float[] Constant(int frames, float value)
    {
        var samples = new float[frames];
        Array.Fill(samples, value);
        return samples;
    }

    private static float[] Tone(int frames, double frequency, double amplitude)
    {
        var samples = new float[frames];
        for (int frame = 0; frame < frames; frame++)
            samples[frame] = (float)(Math.Sin(2 * Math.PI * frequency * frame / Rate) * amplitude);
        return samples;
    }

    private static double Sample(AudioMixResult mix, int frame, int channel = 0) =>
        mix.StereoSamples[frame * 2 + channel];

    private static double SampleOf(AudioClipBuffer clip, int frame, int channel = 0) =>
        clip.StereoSamples[frame * 2 + channel];

    /// <summary>A canonical little-endian 16-bit PCM RIFF/WAVE file from interleaved floats.</summary>
    private static void WriteWav16(string path, ReadOnlySpan<float> interleavedSamples, int sampleRate, int channels)
    {
        int dataBytes = interleavedSamples.Length * 2;
        var bytes = new byte[AudioMixLibrary.WavHeaderBytes + dataBytes];
        var span = bytes.AsSpan();
        WriteAscii(span, 0, "RIFF");
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + dataBytes);
        WriteAscii(span, 8, "WAVE");
        WriteAscii(span, 12, "fmt ");
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], sampleRate * channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], (short)(channels * 2));
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        WriteAscii(span, 36, "data");
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], dataBytes);
        for (int i = 0; i < interleavedSamples.Length; i++)
        {
            short value = (short)Math.Round(Math.Clamp(interleavedSamples[i], -1, 1) * 32_767,
                MidpointRounding.AwayFromZero);
            BinaryPrimitives.WriteInt16LittleEndian(span[(AudioMixLibrary.WavHeaderBytes + i * 2)..], value);
        }
        File.WriteAllBytes(path, bytes);
    }

    private static void WriteAscii(Span<byte> destination, int offset, string text)
    {
        for (int i = 0; i < text.Length; i++) destination[offset + i] = (byte)text[i];
    }

    /// <summary>The header fields a canonical 16-bit stereo WAV has to declare, read back off the disk.</summary>
    private readonly record struct WavHeader(
        byte[] Riff, byte[] Fmt, int FormatChunkBytes, int PcmFormat, int Channels, int SampleRate,
        int ByteRate, int BlockAlign, int BitsPerSample, int Frames, long FileLength);

    private static WavHeader ParseWav16(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        var span = bytes.AsSpan();
        Assert.True(bytes.Length >= AudioMixLibrary.WavHeaderBytes, $"'{path}' is shorter than a WAV header");
        int formatChunkBytes = BinaryPrimitives.ReadInt32LittleEndian(span[16..]);
        int dataOffset = 20 + formatChunkBytes;
        int dataBytes = BinaryPrimitives.ReadInt32LittleEndian(span[(dataOffset + 4)..]);
        int channels = BinaryPrimitives.ReadInt16LittleEndian(span[22..]);
        int bitsPerSample = BinaryPrimitives.ReadInt16LittleEndian(span[34..]);
        int blockAlign = channels * (bitsPerSample / 8);
        return new WavHeader(
            bytes[..4],
            bytes[12..16],
            formatChunkBytes,
            BinaryPrimitives.ReadInt16LittleEndian(span[20..]),
            channels,
            BinaryPrimitives.ReadInt32LittleEndian(span[24..]),
            BinaryPrimitives.ReadInt32LittleEndian(span[28..]),
            BinaryPrimitives.ReadInt16LittleEndian(span[32..]),
            bitsPerSample,
            dataBytes / Math.Max(1, blockAlign),
            bytes.Length);
    }

    /// <summary>
    /// A unique scratch folder that removes itself, so a failed assert never leaves litter. The process
    /// temp root is preferred; a hardened agent sandbox can deny it to child processes, and the test
    /// assembly's own folder is always writable, so the folder falls back there instead of failing a
    /// test for a reason that has nothing to do with the mixer.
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
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "compositor-audio-mix"),
                System.IO.Path.Combine(AppContext.BaseDirectory, "audio-mix-scratch"),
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
