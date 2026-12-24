using System.Buffers.Binary;
using System.Text;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The native procedural sound design library: every one of the five film effects renders audible,
/// finite stereo at the requested peak, at every rate the tool advertises, and reproducibly from its
/// seed; the WAV writer emits a canonical 16-bit PCM RIFF header whose declared sizes match the bytes
/// on disk and clamps what a float track can still hold; and a timeline places events on the sample
/// nearest their millisecond, mixes overlapping hits without ever reaching full scale, cuts a tail at
/// the end of the track, and re-renders the same bytes for the same cue sheet.
/// </summary>
public sealed class SfxSynthLibraryTests
{
    private const int SampleRate = SfxSynthLibrary.DefaultSampleRate;

    /// <summary>Every kind, so a theory covers the whole palette instead of the one that happened to work.</summary>
    public static TheoryData<SfxKind> EveryKind => new()
    {
        SfxKind.SubBassDrop,
        SfxKind.WhipWhoosh,
        SfxKind.LaserBlast,
        SfxKind.GlitchBurst,
        SfxKind.MetallicImpact,
    };

    [Theory]
    [MemberData(nameof(EveryKind))]
    public void EveryKindRendersAudibleFiniteStereoAtTheRequestedPeak(SfxKind kind)
    {
        float[] clip = SfxSynthLibrary.SynthesizeClip(kind, 1.0, SampleRate);

        Assert.Equal(SampleRate * 2, clip.Length);
        AssertFiniteAndInRange(clip);
        var (peak, rms) = Measure(clip);
        // The default gain is the true peak by construction, so a file's loudest sample is known
        // before it is even written.
        Assert.InRange(peak, SfxSynthLibrary.DefaultGain - .001, SfxSynthLibrary.DefaultGain + .001);
        Assert.True(rms > .05,
            $"{kind} averages only {rms:0.####} of full scale; an effect that has to carry a cut cannot be that quiet.");
        Assert.True(ZeroCrossings(clip) > 8, $"{kind} barely alternates; it is a DC ramp, not a sound.");
    }

    [Theory]
    [InlineData(8_000)]
    [InlineData(22_050)]
    [InlineData(32_000)]
    [InlineData(44_100)]
    [InlineData(48_000)]
    [InlineData(96_000)]
    [InlineData(192_000)]
    public void EveryKindStaysFiniteAndInRangeAtEveryAdvertisedRate(int rate)
    {
        foreach (var kind in Enum.GetValues<SfxKind>())
        {
            float[] clip = SfxSynthLibrary.SynthesizeClip(kind, .35, rate, gain: .6, seed: 7);

            Assert.Equal(FrameCount(.35, rate) * 2, clip.Length);
            AssertFiniteAndInRange(clip);
            var (peak, _) = Measure(clip);
            Assert.InRange(peak, .599, .601);
        }
    }

    [Fact]
    public void TheFiveKindsDoNotShareAudio()
    {
        var kinds = Enum.GetValues<SfxKind>();
        var clips = kinds.Select(kind => SfxSynthLibrary.SynthesizeClip(kind, .5, SampleRate)).ToArray();

        for (int a = 0; a < clips.Length; a++)
        {
            for (int b = a + 1; b < clips.Length; b++)
            {
                int differing = 0;
                for (int i = 0; i < clips[a].Length; i++)
                    if (Math.Abs(clips[a][i] - clips[b][i]) > 1e-4) differing++;
                Assert.True(differing > clips[a].Length / 4,
                    $"{kinds[a]} and {kinds[b]} differ on only {differing} of {clips[a].Length} samples.");
            }
        }
    }

    [Fact]
    public void SameSeedReproducesTheSameClipAndAnotherSeedChangesIt()
    {
        float[] first = SfxSynthLibrary.SynthesizeClip(SfxKind.GlitchBurst, .5, SampleRate, seed: 42);
        float[] again = SfxSynthLibrary.SynthesizeClip(SfxKind.GlitchBurst, .5, SampleRate, seed: 42);
        float[] otherTake = SfxSynthLibrary.SynthesizeClip(SfxKind.GlitchBurst, .5, SampleRate, seed: 43);

        Assert.Equal(first, again);
        Assert.NotEqual(first, otherTake);
    }

    [Fact]
    public void ZeroGainIsSilence()
    {
        float[] clip = SfxSynthLibrary.SynthesizeClip(SfxKind.SubBassDrop, .5, SampleRate, gain: 0);

        Assert.All(clip, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void TheSubBassSitsLowerThanTheBrightEffects()
    {
        // Zero crossings are a cheap spectral proxy: the low end barely alternates, the glitch and the
        // metal hit alternate thousands of times. A voice that swapped their sources would fail here.
        int bass = ZeroCrossings(SfxSynthLibrary.SynthesizeClip(SfxKind.SubBassDrop, 1.0, SampleRate));
        int glitch = ZeroCrossings(SfxSynthLibrary.SynthesizeClip(SfxKind.GlitchBurst, .5, SampleRate));
        int metal = ZeroCrossings(SfxSynthLibrary.SynthesizeClip(SfxKind.MetallicImpact, .5, SampleRate));

        Assert.True(bass * 3 < glitch, $"the boom alternates {bass} times against the glitch's {glitch}.");
        Assert.True(bass * 3 < metal, $"the boom alternates {bass} times against the metal hit's {metal}.");
    }

    [Fact]
    public void TheWhipMovesAcrossTheImageAndTheBoomStaysCentered()
    {
        float[] whoosh = SfxSynthLibrary.SynthesizeClip(SfxKind.WhipWhoosh, .75, SampleRate);
        int frames = whoosh.Length / 2;
        double opening = Balance(whoosh, 0, frames / 3);
        double closing = Balance(whoosh, frames * 2 / 3, frames);
        // The whip pans left to right; the sub-bass boom is mono on purpose so it survives a fold-down.
        Assert.True(opening < -.1, $"the whoosh should open on the left, balance was {opening:0.###}.");
        Assert.True(closing > .1, $"the whoosh should close on the right, balance was {closing:0.###}.");

        double boom = Balance(SfxSynthLibrary.SynthesizeClip(SfxKind.SubBassDrop, 1.0, SampleRate), 0, SampleRate);
        Assert.InRange(boom, -.25, .25);
    }

    [Fact]
    public void TheWhooshBrightensAsItPassesThenDarkens()
    {
        // The sweep is the effect: the band-pass center has to climb into the thousands of hertz at the
        // pass and fall back afterwards. The share of energy above 2 kHz reads that directly, and unlike
        // a zero-crossing count it cannot be fooled by the band's level.
        float[] whoosh = SfxSynthLibrary.SynthesizeClip(SfxKind.WhipWhoosh, .75, SampleRate);
        int frames = whoosh.Length / 2;
        double opening = Brightness(whoosh, 0, frames / 5);
        double passing = Brightness(whoosh, frames * 2 / 5, frames * 3 / 5);
        double leaving = Brightness(whoosh, frames * 4 / 5, frames);

        Assert.True(passing > opening * 1.5, $"the pass must be brighter than the approach: {passing:0.###} against {opening:0.###}.");
        Assert.True(passing > leaving * 1.5, $"the pass must be brighter than the leaving tail: {passing:0.###} against {leaving:0.###}.");
    }

    // ---- WAV writing ----

    [Fact]
    public void TheWavWriterEmitsACanonicalSixteenBitStereoHeader()
    {
        using var folder = new ScratchFolder();
        string path = folder.File("smoke.wav");
        float[] samples = [0, .5f, -.5f, 1, -1, float.NaN, 2, -2, .25f, -.25f];

        SfxSynthLibrary.WriteWav16BitStereo(path, samples, 44_100);

        var wav = ReadWav(path);
        Assert.Equal(44_100, wav.SampleRate);
        Assert.Equal(2, wav.Channels);
        Assert.Equal(16, wav.BitsPerSample);
        // Ten interleaved samples is five stereo frames.
        Assert.Equal(10, wav.Samples.Length);
        // Half a step rounds away from zero, NaN becomes silence rather than a bad sample, and a
        // sample past full scale is clamped instead of wrapping around to the opposite sign.
        Assert.Equal(new short[] { 0, 16_384, -16_384, 32_767, -32_767, 0, 32_767, -32_767, 8_192, -8_192 }, wav.Samples);
        Assert.Equal(SfxSynthLibrary.WavHeaderBytes + wav.Samples.Length * 2, new FileInfo(path).Length);
    }

    [Fact]
    public void TheWavWriterCreatesTheFolderAndLeavesNoPartialFile()
    {
        using var folder = new ScratchFolder();
        string nested = Path.Combine(folder.Path, "cues", "shot-04", "boom.wav");
        SfxSynthLibrary.WriteWav16BitStereo(nested, [0, 0], SampleRate);
        long first = new FileInfo(nested).Length;

        SfxSynthLibrary.WriteWav16BitStereo(nested, new float[SampleRate * 2], SampleRate);

        Assert.True(new FileInfo(nested).Length > first);
        Assert.Equal(SfxSynthLibrary.WavHeaderBytes + SampleRate * 4, new FileInfo(nested).Length);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(nested)!, "*.part"));
    }

    [Fact]
    public void TheWavWriterRefusesAStrayHalfSample()
    {
        using var folder = new ScratchFolder();
        Assert.Throws<ArgumentException>(() => SfxSynthLibrary.WriteWav16BitStereo(folder.File("odd.wav"), [0f, 0f, 0f]));
    }

    [Fact]
    public void ClipRequestsOutsideTheDocumentedRangeAreRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SfxSynthLibrary.SynthesizeClip(SfxKind.LaserBlast, 0, SampleRate));
        Assert.Throws<ArgumentOutOfRangeException>(() => SfxSynthLibrary.SynthesizeClip(SfxKind.LaserBlast, double.NaN, SampleRate));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SfxSynthLibrary.SynthesizeClip(SfxKind.LaserBlast, SfxSynthLibrary.MaxClipSeconds + 1, SampleRate));
        Assert.Throws<ArgumentOutOfRangeException>(() => SfxSynthLibrary.SynthesizeClip(SfxKind.LaserBlast, .5, 1_000));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SfxSynthLibrary.SynthesizeClip(SfxKind.LaserBlast, .5, SfxSynthLibrary.MaxSampleRate + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SfxSynthLibrary.SynthesizeClip(SfxKind.LaserBlast, .5, SampleRate, gain: 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => SfxSynthLibrary.SynthesizeClip(SfxKind.LaserBlast, .5, SampleRate, gain: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => SfxSynthLibrary.SynthesizeClip((SfxKind)99, .5, SampleRate));
    }

    // ---- Timeline mixing ----

    [Fact]
    public void ATimelinePlacesAnEventOnTheSampleNearestItsMillisecond()
    {
        using var folder = new ScratchFolder();
        string path = folder.File("cue.wav");

        SfxSynthLibrary.SynthesizeTimelineSfxTrack(path, 1.0,
            [new SfxEvent(.25, SfxKind.MetallicImpact, .5)], SampleRate);

        var wav = ReadWav(path);
        Assert.Equal(SampleRate * 2, wav.Samples.Length);
        Assert.Equal(SfxSynthLibrary.WavHeaderBytes + SampleRate * 4, new FileInfo(path).Length);
        // A quarter of a second is sample 12,000 at 48 kHz, and nothing before it may make a sound.
        for (int i = 0; i < 12_000 * 2; i++) Assert.Equal(0, wav.Samples[i]);
        Assert.True(Energy(wav.Samples, 12_000 * 2, 24_000 * 2) > 0);

        // One millisecond is 48 samples: a cue at 1 ms lands on sample 48, not on a block boundary.
        string precise = folder.File("precise.wav");
        SfxSynthLibrary.SynthesizeTimelineSfxTrack(precise, .5,
            [SfxEvent.AtMilliseconds(1, SfxKind.GlitchBurst, .1)], SampleRate);
        var tight = ReadWav(precise);
        for (int i = 0; i < 48 * 2; i++) Assert.Equal(0, tight.Samples[i]);
        Assert.True(Energy(tight.Samples, 48 * 2, 20_000) > 0);
    }

    [Fact]
    public void StackedHitsGrowLouderAndNeverReachFullScale()
    {
        using var folder = new ScratchFolder();
        string singlePath = folder.File("single.wav");
        string stackedPath = folder.File("stacked.wav");
        var hit = new SfxEvent(.2, SfxKind.SubBassDrop, .8, Gain: 1);
        var events = new[]
        {
            hit,
            new SfxEvent(.2, SfxKind.MetallicImpact, .8, Gain: 1),
            new SfxEvent(.2, SfxKind.LaserBlast, .8, Gain: 1),
        };

        SfxSynthLibrary.SynthesizeTimelineSfxTrack(singlePath, 1.2, [hit], SampleRate);
        SfxSynthLibrary.SynthesizeTimelineSfxTrack(stackedPath, 1.2, events, SampleRate);

        var single = ReadWav(singlePath);
        var stacked = ReadWav(stackedPath);
        int singlePeak = single.Samples.Max(sample => Math.Abs((int)sample));
        int stackedPeak = stacked.Samples.Max(sample => Math.Abs((int)sample));

        // tanh bends the sum: three full-scale events are louder than one, but the file never reaches
        // the 32,767 full-scale code that a clip would sit on.
        Assert.True(singlePeak < 32_767, $"a single event must stay below full scale, it reached {singlePeak}.");
        Assert.True(stackedPeak > singlePeak, $"stacking must be heavier: {stackedPeak} against {singlePeak}.");
        Assert.True(stackedPeak > 20_000, $"three stacked hits should be loud, they peaked at {stackedPeak}.");
        Assert.True(stackedPeak < 32_767, $"the limiter let the mix reach {stackedPeak}; it must stay below full scale.");
    }

    [Fact]
    public void ATimelineIsByteIdenticalForTheSameSeedsAndChangesWithThem()
    {
        using var folder = new ScratchFolder();
        var events = new[]
        {
            new SfxEvent(0, SfxKind.SubBassDrop, .9, Gain: .9, Seed: 5),
            new SfxEvent(.4, SfxKind.GlitchBurst, .4, Gain: .5, Seed: 6),
            new SfxEvent(0, SfxKind.MetallicImpact, .7, Gain: .7, Seed: 7),
        };
        string first = folder.File("first.wav");
        string again = folder.File("again.wav");
        string retuned = folder.File("retuned.wav");

        SfxSynthLibrary.SynthesizeTimelineSfxTrack(first, 1.0, events, SampleRate);
        SfxSynthLibrary.SynthesizeTimelineSfxTrack(again, 1.0, events, SampleRate);
        var changed = events.Select((cue, index) => index == 1 ? cue with { Seed = 99 } : cue).ToArray();
        SfxSynthLibrary.SynthesizeTimelineSfxTrack(retuned, 1.0, changed, SampleRate);

        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(again));
        Assert.NotEqual(File.ReadAllBytes(first), File.ReadAllBytes(retuned));
    }

    [Fact]
    public void ATimelineCutsATailAtTheEndOfTheTrackAndFadesOut()
    {
        using var folder = new ScratchFolder();
        string path = folder.File("cut.wav");

        var summary = SfxSynthLibrary.SynthesizeTimelineSfxTrack(path, .5,
            [new SfxEvent(.4, SfxKind.SubBassDrop, SfxSynthLibrary.DefaultDurationSeconds(SfxKind.SubBassDrop))],
            SampleRate);

        Assert.Equal(24_000, summary.Frames);
        Assert.Equal(SfxSynthLibrary.WavHeaderBytes + 24_000 * 4, new FileInfo(path).Length);
        var wav = ReadWav(path);
        // The boom still runs when the track ends, so it is cut and the last 5 ms carry the fade.
        Assert.True(Energy(wav.Samples, 20_000 * 2, 23_500 * 2) > 0);
        Assert.Equal(0, wav.Samples[^1]);
        Assert.InRange(Math.Abs((int)wav.Samples[^2]), 0, 2);
    }

    [Fact]
    public void TheTimelineSummaryDescribesWhatLandedInTheFile()
    {
        using var folder = new ScratchFolder();
        string path = folder.File("summary.wav");
        var events = new[]
        {
            new SfxEvent(.1, SfxKind.WhipWhoosh, .6),
            new SfxEvent(.3, SfxKind.MetallicImpact, .6),
        };

        var summary = SfxSynthLibrary.SynthesizeTimelineSfxTrack(path, .9, events, SampleRate);
        var wav = ReadWav(path);
        int decodedPeak = wav.Samples.Max(sample => Math.Abs((int)sample));

        Assert.Equal(wav.Samples.Length / 2, summary.Frames);
        Assert.Equal(SampleRate, summary.SampleRate);
        Assert.Equal(.9, summary.DurationSeconds, 6);
        Assert.Equal(new FileInfo(path).Length, summary.FileSizeBytes);
        Assert.InRange(decodedPeak / 32_767.0, summary.Peak - .001, summary.Peak + .001);
        Assert.True(summary.Rms > 0 && summary.Rms < summary.Peak, "Rms must sit under the peak.");
    }

    [Fact]
    public void TimelineRequestsOutsideTheDocumentedRangeAreRefused()
    {
        using var folder = new ScratchFolder();
        string path = folder.File("refused.wav");
        SfxEvent cue = new(.5, SfxKind.MetallicImpact, .5);

        Assert.Throws<ArgumentOutOfRangeException>(() => SfxSynthLibrary.SynthesizeTimelineSfxTrack(path, 0, [cue]));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SfxSynthLibrary.SynthesizeTimelineSfxTrack(path, SfxSynthLibrary.MaxTimelineSeconds + 1, [cue]));
        Assert.Throws<ArgumentOutOfRangeException>(() => SfxSynthLibrary.SynthesizeTimelineSfxTrack(path, 1, [cue with { StartSeconds = 1 }]));
        Assert.Throws<ArgumentOutOfRangeException>(() => SfxSynthLibrary.SynthesizeTimelineSfxTrack(path, 1, [cue with { StartSeconds = -.1 }]));
        Assert.Throws<ArgumentOutOfRangeException>(() => SfxSynthLibrary.SynthesizeTimelineSfxTrack(path, 1, [cue with { StartSeconds = double.NaN }]));
        Assert.Throws<ArgumentOutOfRangeException>(() => SfxSynthLibrary.SynthesizeTimelineSfxTrack(path, 1, [cue with { Gain = 2 }]));
        Assert.Throws<ArgumentOutOfRangeException>(() => SfxSynthLibrary.SynthesizeTimelineSfxTrack(path, 1,
            new SfxEvent[SfxSynthLibrary.MaxTimelineEvents + 1]));
        Assert.Throws<ArgumentNullException>(() => SfxSynthLibrary.SynthesizeTimelineSfxTrack(path, 1, null!));
        Assert.Throws<ArgumentException>(() => SfxSynthLibrary.SynthesizeTimelineSfxTrack(" ", 1, []));
        Assert.False(File.Exists(path), "a refused request must not leave a file behind.");
    }

    [Fact]
    public void AnEmptyCueSheetWritesAWholeTrackOfSilence()
    {
        using var folder = new ScratchFolder();
        string path = folder.File("room-tone.wav");

        var summary = SfxSynthLibrary.SynthesizeTimelineSfxTrack(path, .25, [], SampleRate);

        Assert.Equal(SampleRate / 4, summary.Frames);
        Assert.Equal(0, summary.Peak);
        Assert.All(ReadWav(path).Samples, sample => Assert.Equal(0, sample));
    }

    // ---- Tool spelling ----

    [Fact]
    public void EveryKindRoundTripsThroughItsToolSpelling()
    {
        foreach (var kind in Enum.GetValues<SfxKind>())
        {
            string name = SfxSynthLibrary.Name(kind);
            Assert.True(SfxSynthLibrary.TryParseName(name, out var parsed));
            Assert.Equal(kind, parsed);
            // The enum spelling is the fallback, so a caller that reads the type can still name a kind.
            Assert.True(SfxSynthLibrary.TryParseName(kind.ToString(), out var spelled));
            Assert.Equal(kind, spelled);
            Assert.InRange(SfxSynthLibrary.DefaultDurationSeconds(kind),
                SfxSynthLibrary.MinClipSeconds, SfxSynthLibrary.MaxClipSeconds);
        }

        Assert.False(SfxSynthLibrary.TryParseName("explosion", out _));
        Assert.False(SfxSynthLibrary.TryParseName(null, out _));
        Assert.False(SfxSynthLibrary.TryParseName("99", out _));
    }

    // ---- helpers ----

    private static int FrameCount(double seconds, int sampleRate) =>
        Math.Max(2, (int)Math.Round(seconds * sampleRate, MidpointRounding.AwayFromZero));

    private static void AssertFiniteAndInRange(ReadOnlySpan<float> stereoSamples)
    {
        Assert.Equal(0, stereoSamples.Length % 2);
        for (int i = 0; i < stereoSamples.Length; i++)
        {
            float sample = stereoSamples[i];
            Assert.True(float.IsFinite(sample), $"sample {i} is {sample}, which no WAV can hold.");
            Assert.InRange(sample, -1f, 1f);
        }
    }

    private static (double Peak, double Rms) Measure(ReadOnlySpan<float> stereoSamples)
    {
        double peak = 0, sumSquares = 0;
        foreach (float sample in stereoSamples)
        {
            double magnitude = Math.Abs((double)sample);
            peak = Math.Max(peak, magnitude);
            sumSquares += magnitude * magnitude;
        }
        return (peak, stereoSamples.Length > 0 ? Math.Sqrt(sumSquares / stereoSamples.Length) : 0);
    }

    /// <summary>Sign changes on the left channel, the cheapest available proxy for how bright a sound is.</summary>
    private static int ZeroCrossings(ReadOnlySpan<float> stereoSamples)
    {
        int crossings = 0;
        double previous = 0;
        for (int i = 0; i < stereoSamples.Length; i += 2)
        {
            double value = stereoSamples[i];
            if (previous != 0 && value != 0 && Math.Sign(value) != Math.Sign(previous)) crossings++;
            if (value != 0) previous = value;
        }
        return crossings;
    }

    /// <summary>
    /// The share of a window's energy above 2 kHz: far above the whoosh's approach band and far below
    /// its pass band, so the reading follows the sweep rather than the level.
    /// </summary>
    private static double Brightness(ReadOnlySpan<float> stereoSamples, int fromFrame, int toFrame)
    {
        double alpha = 1 - Math.Exp(-2 * Math.PI * 2_000 / SampleRate);
        double state = 0, highEnergy = 0, total = 0;
        for (int frame = fromFrame; frame < toFrame; frame++)
        {
            double value = stereoSamples[frame * 2];
            state += alpha * (value - state);
            double high = value - state;
            highEnergy += high * high;
            total += value * value;
        }
        return total > 0 ? highEnergy / total : 0;
    }

    /// <summary>Positive means the window leans right, negative means it leans left.</summary>
    private static double Balance(ReadOnlySpan<float> stereoSamples, int fromFrame, int toFrame)
    {
        double left = 0, right = 0;
        for (int frame = fromFrame; frame < toFrame; frame++)
        {
            left += (double)stereoSamples[frame * 2] * stereoSamples[frame * 2];
            right += (double)stereoSamples[frame * 2 + 1] * stereoSamples[frame * 2 + 1];
        }
        return (right - left) / (right + left + 1e-12);
    }

    private static double Energy(ReadOnlySpan<short> samples, int from, int to)
    {
        double energy = 0;
        for (int i = from; i < to && i < samples.Length; i++) energy += (double)samples[i] * samples[i];
        return energy;
    }

    /// <summary>The bytes of a WAV the writer produced, decoded without trusting a single field.</summary>
    private sealed record WavFile(int SampleRate, int Channels, int BitsPerSample, short[] Samples);

    private static WavFile ReadWav(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length >= SfxSynthLibrary.WavHeaderBytes, $"a WAV is at least a 44-byte header, this is {bytes.Length}.");
        Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(bytes, 8, 4));
        Assert.Equal("fmt ", Encoding.ASCII.GetString(bytes, 12, 4));
        Assert.Equal(16, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(16, 4)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(20, 2)));   // WAVE_FORMAT_PCM
        Assert.Equal("data", Encoding.ASCII.GetString(bytes, 36, 4));
        int channels = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(22, 2));
        int sampleRate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(24, 4));
        Assert.Equal(sampleRate * channels * 2, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(28, 4))); // byte rate
        Assert.Equal(channels * 2, BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(32, 2)));              // block align
        int bitsPerSample = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(34, 2));
        int dataBytes = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(40, 4));
        Assert.Equal(bytes.Length - SfxSynthLibrary.WavHeaderBytes, dataBytes);
        Assert.Equal(36 + dataBytes, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4, 4)));
        Assert.Equal(0, dataBytes % (channels * bitsPerSample / 8));

        var samples = new short[dataBytes / 2];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(SfxSynthLibrary.WavHeaderBytes + i * 2, 2));
        return new WavFile(sampleRate, channels, bitsPerSample, samples);
    }

    /// <summary>
    /// A unique scratch folder that removes itself, so a failed assert never leaves litter. The process
    /// temp root is preferred; a hardened agent sandbox can deny it to child processes, and the test
    /// assembly's own folder is always writable, so the folder falls back there instead of failing a
    /// test for a reason that has nothing to do with the writer.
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
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "compositor-sfx-synth"),
                System.IO.Path.Combine(AppContext.BaseDirectory, "sfx-synth-scratch"),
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
