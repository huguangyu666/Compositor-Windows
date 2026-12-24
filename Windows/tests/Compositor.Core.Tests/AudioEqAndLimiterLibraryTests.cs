using System.Buffers.Binary;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The native EQ and limiter engine: the five RBJ Audio EQ Cookbook biquads and the response they
/// promise, five named presets shaped from them, a soft-knee brick wall that cannot let a sample past
/// its ceiling, and the WAV entry points that write the result as 16-bit PCM.
/// <para>
/// Every expected figure is computed here from the cookbook's own identities rather than copied from a
/// run — a second-order section's gain at its corner is its Q, a shelf's gain at its flat end is the
/// full dB figure, a cut is the exact inverse of a boost — so a regression shows up as a response that
/// stopped matching its specification instead of as a file that still opens.
/// </para>
/// </summary>
public sealed class AudioEqAndLimiterLibraryTests
{
    private const int Rate = 48_000;

    // ---- Biquad design and the response it promises ----

    [Fact]
    public void PassShapesMeetTheirCornerAndTheirStopBandsExactly()
    {
        var highPass = BiquadCoefficients.Design(BiquadFilterKind.HighPass, Rate, 1_000);

        // A high-pass cancels DC exactly and passes Nyquist exactly: its two zeros sit on the unit
        // circle at z = 1 and its poles just inside it.
        Assert.Equal(0, highPass.MagnitudeAt(Rate, 0), 12);
        Assert.Equal(1, highPass.MagnitudeAt(Rate, Rate / 2.0), 9);

        // At the corner a second-order section's gain is its Q, so Butterworth sits 3 dB down there.
        Assert.Equal(AudioEqAndLimiterLibrary.ButterworthQ, highPass.MagnitudeAt(Rate, 1_000), 6);
        Assert.Equal(-3.0103, highPass.GainDbAt(Rate, 1_000), 3);

        // 12 dB per octave below the corner: two octaves down is another factor of four.
        double oneOctaveDown = highPass.MagnitudeAt(Rate, 200);
        double twoOctavesDown = highPass.MagnitudeAt(Rate, 100);
        Assert.InRange(oneOctaveDown / twoOctavesDown, 3.95, 4.05);

        var lowPass = BiquadCoefficients.Design(BiquadFilterKind.LowPass, Rate, 1_000);
        Assert.Equal(1, lowPass.MagnitudeAt(Rate, 0), 9);
        Assert.Equal(0, lowPass.MagnitudeAt(Rate, Rate / 2.0), 12);
        Assert.Equal(AudioEqAndLimiterLibrary.ButterworthQ, lowPass.MagnitudeAt(Rate, 1_000), 6);

        // The corner gain follows Q rather than a hardcoded table, which is what makes the design the
        // cookbook's instead of an approximation of it.
        var resonant = BiquadCoefficients.Design(BiquadFilterKind.HighPass, Rate, 1_000, q: 2);
        Assert.Equal(2, resonant.MagnitudeAt(Rate, 1_000), 6);
    }

    [Fact]
    public void PeakingSectionLiftsExactlyItsGainAndLeavesTheRestAlone()
    {
        const double boostDb = 6;
        var boost = BiquadCoefficients.Design(BiquadFilterKind.PeakingEq, Rate, 1_000, q: 1, gainDb: boostDb);

        // The poles and zeros sit at the square root of the height, so the center reads the full dB
        // figure and both edges of the band return to unity.
        Assert.Equal(Math.Pow(10, boostDb / 20), boost.MagnitudeAt(Rate, 1_000), 9);
        Assert.Equal(boostDb, boost.GainDbAt(Rate, 1_000), 6);
        Assert.Equal(1, boost.MagnitudeAt(Rate, 0), 12);
        Assert.Equal(1, boost.MagnitudeAt(Rate, Rate / 2.0), 12);

        // A cut of the same size is the exact inverse in linear terms.
        var cut = BiquadCoefficients.Design(BiquadFilterKind.PeakingEq, Rate, 1_000, q: 1, gainDb: -boostDb);
        Assert.Equal(1, boost.MagnitudeAt(Rate, 1_000) * cut.MagnitudeAt(Rate, 1_000), 9);

        // Zero gain is a pass-through at every frequency instead of merely close to one, which is what
        // lets a preset list a stage that is temporarily turned off.
        var flat = BiquadCoefficients.Design(BiquadFilterKind.PeakingEq, Rate, 1_000, q: .7, gainDb: 0);
        foreach (double frequencyHz in new double[] { 0, 100, 1_000, 5_000, 12_000, Rate / 2.0 })
            Assert.Equal(1, flat.MagnitudeAt(Rate, frequencyHz), 12);
    }

    [Fact]
    public void ShelvesLiftOneEndAndLeaveTheOtherEndAlone()
    {
        double expected = Math.Pow(10, 6 / 20.0);

        // A low shelf lifts DC by the full figure and passes Nyquist untouched; a high shelf is the
        // mirror of it, and the flat end is what keeps the move from thinning the rest of the cue.
        var lowShelf = BiquadCoefficients.Design(BiquadFilterKind.LowShelf, Rate, 200, q: 1, gainDb: 6);
        Assert.Equal(expected, lowShelf.MagnitudeAt(Rate, 0), 9);
        Assert.Equal(1, lowShelf.MagnitudeAt(Rate, Rate / 2.0), 9);

        var highShelf = BiquadCoefficients.Design(BiquadFilterKind.HighShelf, Rate, 8_000, q: 1, gainDb: 6);
        Assert.Equal(1, highShelf.MagnitudeAt(Rate, 0), 9);
        Assert.Equal(expected, highShelf.MagnitudeAt(Rate, Rate / 2.0), 9);

        var cutShelf = BiquadCoefficients.Design(BiquadFilterKind.LowShelf, Rate, 200, q: 1, gainDb: -6);
        Assert.Equal(1, lowShelf.MagnitudeAt(Rate, 0) * cutShelf.MagnitudeAt(Rate, 0), 9);

        var flatLow = BiquadCoefficients.Design(BiquadFilterKind.LowShelf, Rate, 200, q: 1, gainDb: 0);
        var flatHigh = BiquadCoefficients.Design(BiquadFilterKind.HighShelf, Rate, 8_000, q: 1, gainDb: 0);
        foreach (double frequencyHz in new double[] { 0, 200, 8_000, Rate / 2.0 })
        {
            Assert.Equal(1, flatLow.MagnitudeAt(Rate, frequencyHz), 12);
            Assert.Equal(1, flatHigh.MagnitudeAt(Rate, frequencyHz), 12);
        }
    }

    [Fact]
    public void ASteepShelfSlopeStaysFiniteInsteadOfProducingNaNCoefficients()
    {
        // The shelf alpha's radicand goes negative for a tall, steep shelf; the design clamps it at
        // zero, so the steepest slope the second-order form can express comes out instead of a NaN
        // that would ride the feedback path for the rest of the cue.
        var shelf = BiquadCoefficients.Design(BiquadFilterKind.LowShelf, Rate, 1_000, q: 16, gainDb: 24);

        foreach (double value in new double[] { shelf.B0, shelf.B1, shelf.B2, shelf.A1, shelf.A2 })
            Assert.True(double.IsFinite(value));
        foreach (double frequencyHz in new double[] { 0, 100, 1_000, 10_000, Rate / 2.0 })
            Assert.True(double.IsFinite(shelf.MagnitudeAt(Rate, frequencyHz)));

        // It still does what a low shelf is for: it lifts the bottom and leaves the top where it was.
        Assert.True(shelf.MagnitudeAt(Rate, 0) > 3);
        Assert.InRange(shelf.MagnitudeAt(Rate, Rate / 2.0), .99, 1.01);
    }

    [Fact]
    public void DesignRefusesAFrequencyAQOrAGainOutsideItsRange()
    {
        const double limit = 23_520; // 98% of Nyquist at 48 kHz.
        Assert.Equal(limit, AudioEqAndLimiterLibrary.NyquistLimit(Rate), 9);

        // Both ends of the corner range are usable and one step past either is not.
        BiquadCoefficients.Design(BiquadFilterKind.LowPass, Rate, limit);
        BiquadCoefficients.Design(BiquadFilterKind.LowPass, Rate, .5);
        Assert.Throws<ArgumentOutOfRangeException>(() => BiquadCoefficients.Design(BiquadFilterKind.LowPass, Rate, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BiquadCoefficients.Design(BiquadFilterKind.LowPass, Rate, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => BiquadCoefficients.Design(BiquadFilterKind.LowPass, Rate, limit + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => BiquadCoefficients.Design(BiquadFilterKind.LowPass, Rate, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BiquadCoefficients.Design(BiquadFilterKind.LowPass, Rate, double.PositiveInfinity));

        // Q runs from 0.1 to 16 and the gain from -24 to +24 dB, both inclusive.
        BiquadCoefficients.Design(BiquadFilterKind.PeakingEq, Rate, 1_000,
            AudioEqAndLimiterLibrary.MinQ, AudioEqAndLimiterLibrary.MinGainDb);
        BiquadCoefficients.Design(BiquadFilterKind.PeakingEq, Rate, 1_000,
            AudioEqAndLimiterLibrary.MaxQ, AudioEqAndLimiterLibrary.MaxGainDb);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BiquadCoefficients.Design(BiquadFilterKind.PeakingEq, Rate, 1_000, q: .09));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BiquadCoefficients.Design(BiquadFilterKind.PeakingEq, Rate, 1_000, q: 16.1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BiquadCoefficients.Design(BiquadFilterKind.PeakingEq, Rate, 1_000, q: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BiquadCoefficients.Design(BiquadFilterKind.PeakingEq, Rate, 1_000, gainDb: -24.5));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BiquadCoefficients.Design(BiquadFilterKind.PeakingEq, Rate, 1_000, gainDb: 24.5));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BiquadCoefficients.Design(BiquadFilterKind.PeakingEq, Rate, 1_000, gainDb: double.NaN));

        // An unsupported rate or a shape the cookbook does not define is refused rather than guessed.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BiquadCoefficients.Design(BiquadFilterKind.HighPass, 7_999, 1_000));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BiquadCoefficients.Design(BiquadFilterKind.HighPass, 192_001, 1_000));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BiquadCoefficients.Design((BiquadFilterKind)9, Rate, 1_000));
    }

    [Fact]
    public void ResponseReadbackRefusesFrequenciesOutsideNyquist()
    {
        var section = BiquadCoefficients.Design(BiquadFilterKind.HighPass, Rate, 85);

        // 0 Hz and Nyquist are both readable: they are the two ends a filter is specified on, and a
        // notch reports the silence floor rather than an infinity.
        Assert.Equal(0, section.MagnitudeAt(Rate, 0), 12);
        Assert.Equal(1, section.MagnitudeAt(Rate, Rate / 2.0), 9);
        Assert.Equal(AudioDuckingAndFadeLibrary.SilenceDbfs, section.GainDbAt(Rate, 0), 9);

        Assert.Throws<ArgumentOutOfRangeException>(() => section.MagnitudeAt(Rate, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => section.MagnitudeAt(Rate, Rate / 2.0 + .5));
        Assert.Throws<ArgumentOutOfRangeException>(() => section.MagnitudeAt(Rate, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => section.MagnitudeAt(100, 10));
    }

    // ---- The engine, on samples already in memory ----

    [Fact]
    public void AHighPassDrainsDcAndStaysStableOverALongBuffer()
    {
        // Ten seconds of a constant offset through a 30 Hz corner: the section has to settle to silence
        // instead of drifting, which is the numerical claim the double-precision coefficients make.
        int frames = Rate * 10;
        float[] samples = Constant(frames, 1, .5f);

        AudioEqAndLimiterLibrary.ApplyFilter(samples, channels: 1, Rate, BiquadFilterKind.HighPass, 30);

        // The step arrives at nearly full level on its first frame, then decays away to nothing.
        Assert.Equal(.5, samples[0], 2);
        double tail = 0;
        for (int frame = frames - Rate; frame < frames; frame++) tail = Math.Max(tail, Math.Abs(samples[frame]));
        Assert.True(tail < 1e-6, $"the last second still carried {tail}");
        Assert.True(Array.TrueForAll(samples, float.IsFinite), "a non-finite sample left the section");
    }

    [Fact]
    public void ApplyBiquadKeepsPerChannelStateSoAChannelCannotLeakIntoItsNeighbor()
    {
        const int frames = 200;

        // An impulse in the left channel only. The right channel has to stay exactly silent: a filter
        // that shared state would bleed the left channel's ringing into it as a delayed ghost.
        var impulse = new float[frames * 2];
        impulse[0] = 1;
        var section = BiquadCoefficients.Design(BiquadFilterKind.PeakingEq, Rate, 1_000, q: 4, gainDb: 12);
        AudioEqAndLimiterLibrary.ApplyBiquad(impulse, channels: 2, section);

        for (int frame = 0; frame < frames; frame++)
            Assert.Equal(0, Sample(impulse, frame, 1, 2), 12);
        Assert.NotEqual(0, Sample(impulse, 0, 0, 2));

        // The same signal in both channels takes the same path, sample for sample.
        float[] left = Sine(frames, 1, 440, .5);
        var both = new float[frames * 2];
        for (int frame = 0; frame < frames; frame++)
        {
            both[frame * 2] = left[frame];
            both[frame * 2 + 1] = left[frame];
        }
        AudioEqAndLimiterLibrary.ApplyBiquad(both, channels: 2, section);
        for (int frame = 0; frame < frames; frame++)
            Assert.Equal(Sample(both, frame, 0, 2), Sample(both, frame, 1, 2));
    }

    [Fact]
    public void NonFiniteSamplesAreReadAsSilenceInsteadOfPoisoningTheFilter()
    {
        float[] damaged = [float.NaN, float.PositiveInfinity, -.5f, float.NegativeInfinity, .25f];
        AudioEqAndLimiterLibrary.ApplyFilter(damaged, channels: 1, Rate, BiquadFilterKind.LowPass, 1_000);
        foreach (float sample in damaged) Assert.True(float.IsFinite(sample));

        // A buffer that is nothing but NaN comes out as silence rather than as a NaN that would follow
        // the feedback path for the rest of the cue.
        float[] poison = [float.NaN, float.NaN, float.NaN, float.NaN];
        AudioEqAndLimiterLibrary.ApplyFilter(poison, channels: 1, Rate, BiquadFilterKind.HighPass, 100);
        foreach (float sample in poison) Assert.Equal(0f, sample);
    }

    [Fact]
    public void FilteringRefusesLayoutsFrequenciesAndGainsOutsideTheirRanges()
    {
        float[] mono = new float[8];
        float[] odd = new float[9];

        Assert.Throws<ArgumentNullException>(() =>
            AudioEqAndLimiterLibrary.ApplyFilter(null!, channels: 1, Rate, BiquadFilterKind.LowPass, 1_000));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.ApplyFilter(mono, channels: 0, Rate, BiquadFilterKind.LowPass, 1_000));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.ApplyFilter(mono, channels: 3, Rate, BiquadFilterKind.LowPass, 1_000));
        Assert.Throws<ArgumentException>(() =>
            AudioEqAndLimiterLibrary.ApplyFilter(odd, channels: 2, Rate, BiquadFilterKind.LowPass, 1_000));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.ApplyFilter(mono, channels: 1, 100, BiquadFilterKind.LowPass, 1_000));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.ApplyFilter(mono, channels: 1, Rate, BiquadFilterKind.LowPass, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.ApplyFilter(mono, channels: 1, Rate, BiquadFilterKind.PeakingEq, 1_000, q: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.ApplyFilter(mono, channels: 1, Rate, BiquadFilterKind.PeakingEq, 1_000, gainDb: 99));

        // A refused design leaves the buffer exactly as it arrived: nothing is sanitized or processed
        // before the section the caller asked for actually exists.
        float[] guarded = Constant(8, 1, .5f);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.ApplyFilter(guarded, channels: 1, Rate, BiquadFilterKind.PeakingEq, 1_000, gainDb: 99));
        foreach (float sample in guarded) Assert.Equal(.5f, sample);

        // The coefficient pass protects its layout too.
        Assert.Throws<ArgumentException>(() => AudioEqAndLimiterLibrary.ApplyBiquad(odd, channels: 2,
            BiquadCoefficients.Design(BiquadFilterKind.LowPass, Rate, 1_000)));
        Assert.Throws<ArgumentNullException>(() => AudioEqAndLimiterLibrary.ApplyBiquad(null!, channels: 1,
            BiquadCoefficients.Design(BiquadFilterKind.LowPass, Rate, 1_000)));

        // An empty buffer is a no-op rather than an error, because a player may hand one over.
        AudioEqAndLimiterLibrary.ApplyFilter([], channels: 1, Rate, BiquadFilterKind.LowPass, 1_000);
    }

    // ---- The five presets ----

    [Fact]
    public void PresetsNameTheMovesTheyMakeAndParseWithoutGuessing()
    {
        Assert.Equal(5, AudioEqAndLimiterLibrary.PresetNames.Count);
        string[] expectedNames =
        [
            AudioEqAndLimiterLibrary.VoiceClarityPreset,
            AudioEqAndLimiterLibrary.BassPunchPreset,
            AudioEqAndLimiterLibrary.RadioTelephonePreset,
            AudioEqAndLimiterLibrary.AirSparklePreset,
            AudioEqAndLimiterLibrary.DeRumblePreset,
        ];
        Assert.True(expectedNames.SequenceEqual(AudioEqAndLimiterLibrary.PresetNames),
            "the preset list changed: " + string.Join(", ", AudioEqAndLimiterLibrary.PresetNames));

        // The voice preset runs its high-pass first, so the presence lift cannot amplify the rumble
        // that is about to go.
        var voice = AudioEqAndLimiterLibrary.Stages("voice-clarity");
        Assert.Equal(4, voice.Count);
        Assert.Equal(BiquadFilterKind.HighPass, voice[0].Kind);
        Assert.Equal(85, voice[0].FrequencyHz, 6);
        Assert.Equal(BiquadFilterKind.HighShelf, voice[voice.Count - 1].Kind);
        Assert.Equal(9_500, voice[voice.Count - 1].FrequencyHz, 6);

        // De-rumble is two cascaded high-passes at the same corner: a fourth-order, 24 dB per octave
        // shape whose two Q values multiply to Butterworth's 1/sqrt(2) at the corner.
        var rumble = AudioEqAndLimiterLibrary.Stages("DE-RUMBLE");
        Assert.Equal(2, rumble.Count);
        Assert.All(rumble, stage =>
        {
            Assert.Equal(BiquadFilterKind.HighPass, stage.Kind);
            Assert.Equal(38, stage.FrequencyHz, 6);
        });
        Assert.Equal(.5412, rumble[0].Q, 4);
        Assert.Equal(1.3066, rumble[1].Q, 4);

        // Matching ignores case and surrounding space, and an unknown name reports a miss instead of
        // guessing at the nearest preset.
        Assert.True(AudioEqAndLimiterLibrary.TryParsePreset("  Bass-Punch ", out string canonical));
        Assert.Equal(AudioEqAndLimiterLibrary.BassPunchPreset, canonical);
        Assert.False(AudioEqAndLimiterLibrary.TryParsePreset("loudness", out string missing));
        Assert.Equal("", missing);
        Assert.False(AudioEqAndLimiterLibrary.TryParsePreset("", out _));
        Assert.False(AudioEqAndLimiterLibrary.TryParsePreset(null, out _));

        Assert.Equal("air-sparkle", AudioEqAndLimiterLibrary.NormalizePreset("Air-Sparkle"));
        var error = Assert.Throws<ArgumentException>(() => AudioEqAndLimiterLibrary.NormalizePreset("loudness"));
        Assert.Contains("voice-clarity", error.Message);
        Assert.Contains("de-rumble", error.Message);
        Assert.Throws<ArgumentException>(() => AudioEqAndLimiterLibrary.Stages("loudness"));
    }

    [Fact]
    public void PredictedGainDbIsThePresetsSpecificationAsNumbers()
    {
        // Two cascaded 38 Hz sections at the fourth-order Butterworth Q pair meet exactly 3 dB down at
        // their corner and 24 dB down an octave below it.
        Assert.Equal(-3.0103, AudioEqAndLimiterLibrary.PredictedGainDb("de-rumble", Rate, 38), 2);
        Assert.InRange(AudioEqAndLimiterLibrary.PredictedGainDb("de-rumble", Rate, 19), -24.3, -23.9);

        // The presence lift is the figure the preset promises, and the mud cut stays a cut.
        Assert.InRange(AudioEqAndLimiterLibrary.PredictedGainDb("voice-clarity", Rate, 2_800), 4.2, 4.8);
        Assert.InRange(AudioEqAndLimiterLibrary.PredictedGainDb("voice-clarity", Rate, 400), -3.0, -2.0);

        // The telephone preset keeps its band and throws away both ends.
        Assert.InRange(AudioEqAndLimiterLibrary.PredictedGainDb("radio-telephone", Rate, 1_700), 6.3, 7.0);
        Assert.InRange(AudioEqAndLimiterLibrary.PredictedGainDb("radio-telephone", Rate, 100), -26, -24);
        Assert.InRange(AudioEqAndLimiterLibrary.PredictedGainDb("radio-telephone", Rate, 6_000), -13.6, -12.4);

        // The air shelf leaves the midrange alone and lifts the top.
        Assert.InRange(AudioEqAndLimiterLibrary.PredictedGainDb("air-sparkle", Rate, 1_000), -.1, .1);
        Assert.InRange(AudioEqAndLimiterLibrary.PredictedGainDb("air-sparkle", Rate, 12_000), 6.5, 8.0);

        Assert.Throws<ArgumentException>(() => AudioEqAndLimiterLibrary.PredictedGainDb("loudness", Rate, 1_000));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.PredictedGainDb("voice-clarity", 100, 1_000));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.PredictedGainDb("voice-clarity", Rate, Rate / 2.0 + 1));
    }

    [Theory]
    [InlineData(AudioEqAndLimiterLibrary.VoiceClarityPreset, 400d)]
    [InlineData(AudioEqAndLimiterLibrary.VoiceClarityPreset, 2_800d)]
    [InlineData(AudioEqAndLimiterLibrary.BassPunchPreset, 250d)]
    [InlineData(AudioEqAndLimiterLibrary.RadioTelephonePreset, 1_700d)]
    [InlineData(AudioEqAndLimiterLibrary.AirSparklePreset, 4_000d)]
    [InlineData(AudioEqAndLimiterLibrary.DeRumblePreset, 500d)]
    public void PresetProcessingMatchesTheResponseTheDesignPredicts(string preset, double frequencyHz)
    {
        // Half a second of steady state, measured over a whole number of cycles, so the RMS ratio is
        // the section's magnitude and nothing else.
        int frames = Rate;
        float[] tone = Sine(frames, 1, frequencyHz, .25);
        float[] processed = (float[])tone.Clone();

        AudioEqAndLimiterLibrary.ApplyEqPreset(processed, channels: 1, Rate, preset);

        int skip = frames / 2;
        double measuredDb = AudioDuckingAndFadeLibrary.ToDbfs(
            Rms(processed.AsSpan(skip)) / Rms(tone.AsSpan(skip)));
        Assert.Equal(AudioEqAndLimiterLibrary.PredictedGainDb(preset, Rate, frequencyHz), measuredDb, 2);
    }

    [Fact]
    public void PresetProcessingKeepsAChannelSilentAndAnEmptyBufferEmpty()
    {
        // A stereo buffer whose right channel is silent stays exactly silent: each channel carries its
        // own filter state, so the left channel's ringing cannot become a delayed ghost on the right.
        int frames = 4_800;
        var stereo = new float[frames * 2];
        float[] left = Sine(frames, 1, 220, .4);
        for (int frame = 0; frame < frames; frame++) stereo[frame * 2] = left[frame];

        AudioEqAndLimiterLibrary.ApplyEqPreset(stereo, channels: 2, Rate, "bass-punch");

        for (int frame = 0; frame < frames; frame++)
            Assert.Equal(0, Sample(stereo, frame, 1, 2), 12);
        double leftPeak = 0;
        for (int frame = 0; frame < frames; frame++)
            leftPeak = Math.Max(leftPeak, Math.Abs(Sample(stereo, frame, 0, 2)));
        Assert.True(leftPeak > .1, $"the shaped channel only reached {leftPeak}");

        // An empty buffer is a no-op, not an error.
        AudioEqAndLimiterLibrary.ApplyEqPreset([], channels: 1, Rate, "voice-clarity");
    }

    [Fact]
    public void PresetProcessingRefusesWhatItCannotShape()
    {
        float[] mono = Constant(16, 1, .25f);
        float[] odd = new float[9];

        Assert.Throws<ArgumentNullException>(() =>
            AudioEqAndLimiterLibrary.ApplyEqPreset(null!, channels: 1, Rate, "voice-clarity"));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.ApplyEqPreset(mono, channels: 3, Rate, "voice-clarity"));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.ApplyEqPreset(mono, channels: 1, 100, "voice-clarity"));
        Assert.Throws<ArgumentException>(() =>
            AudioEqAndLimiterLibrary.ApplyEqPreset(odd, channels: 2, Rate, "voice-clarity"));
        Assert.Throws<ArgumentException>(() =>
            AudioEqAndLimiterLibrary.ApplyEqPreset(mono, channels: 1, Rate, "loudness"));

        // The name is resolved before the buffer is touched, so a typo costs nothing.
        float[] guarded = Constant(16, 1, .25f);
        Assert.Throws<ArgumentException>(() =>
            AudioEqAndLimiterLibrary.ApplyEqPreset(guarded, channels: 1, Rate, "loudness"));
        foreach (float sample in guarded) Assert.Equal(.25f, sample);
    }

    // ---- The soft-knee limiter ----

    [Fact]
    public void SoftLimiterNeverLetsASamplePastItsCeiling()
    {
        double ceiling = AudioDuckingAndFadeLibrary.FromDbfs(-.5);
        float[] samples = [1.5f, -1.5f, .2f, float.NaN, float.PositiveInfinity, float.MaxValue];

        var report = AudioEqAndLimiterLibrary.ApplySoftLimiter(samples, ceilingDbfs: -.5, driveGain: 8);

        Assert.Equal(samples.Length, report.Samples);
        foreach (float sample in samples)
        {
            Assert.True(float.IsFinite(sample), "a non-finite sample left the limiter");
            Assert.True(Math.Abs(sample) <= ceiling, $"{sample} is past the {ceiling} ceiling");
        }

        Assert.True(report.Limited);
        Assert.True(report.LimitedSamples >= 3);
        Assert.Equal(ceiling, report.CeilingLinear, 12);
        Assert.Equal(8, report.DriveGain, 12);
        Assert.True(report.PeakAfter <= ceiling);
        Assert.Equal(-.5, report.CeilingDbfs, 9);

        // A sample that arrived as NaN or infinity is silence, not a value the drive amplifies.
        Assert.Equal(0f, samples[3]);
        Assert.Equal(0f, samples[4]);

        // A silent pass has nothing to report and nothing to change.
        var empty = AudioEqAndLimiterLibrary.ApplySoftLimiter([]);
        Assert.Equal(0, empty.Samples);
        Assert.Equal(0, empty.LimitedSamples);
        Assert.False(empty.Limited);
        Assert.Equal(0, empty.PeakAfter, 9);
        Assert.Equal(0, empty.PeakReductionDb, 9);
        Assert.Throws<ArgumentNullException>(() => AudioEqAndLimiterLibrary.ApplySoftLimiter(null!));
    }

    [Fact]
    public void SoftLimiterLeavesQuietMaterialUntouchedAndShapesWhatCrossesTheKnee()
    {
        const double ceilingDbfs = -1;
        double ceiling = AudioDuckingAndFadeLibrary.FromDbfs(ceilingDbfs);
        double knee = ceiling * AudioDuckingAndFadeLibrary.FromDbfs(-AudioEqAndLimiterLibrary.KneeRangeDb);

        // Below the knee the limiter is the identity, so quiet material is not touched at all.
        float[] quiet = Constant(16, 1, .1f);
        var quietReport = AudioEqAndLimiterLibrary.ApplySoftLimiter(quiet, ceilingDbfs);
        Assert.False(quietReport.Limited);
        Assert.Equal(0, quietReport.LimitedSamples);
        Assert.Equal(0, quietReport.PeakReductionDb, 6);
        foreach (float sample in quiet) Assert.Equal(.1f, sample);

        // The knee is where shaping starts, not before: a sample just under it passes bit for bit.
        float justUnder = (float)(knee * .999);
        float[] under = [justUnder];
        var underReport = AudioEqAndLimiterLibrary.ApplySoftLimiter(under, ceilingDbfs);
        Assert.False(underReport.Limited);
        Assert.Equal(justUnder, under[0]);

        // A sample above the knee is bent along tanh and lands between the knee and the ceiling.
        double expected = knee + (ceiling - knee) * Math.Tanh((.9 - knee) / (ceiling - knee));
        float[] above = [.9f];
        var aboveReport = AudioEqAndLimiterLibrary.ApplySoftLimiter(above, ceilingDbfs);

        Assert.True(aboveReport.Limited);
        Assert.Equal(1, aboveReport.LimitedSamples);
        Assert.Equal(expected, above[0], 5);
        Assert.Equal(expected, aboveReport.PeakAfter, 5);
        Assert.InRange(above[0], knee, ceiling);
        // The driven peak is the input and the written peak is the bent value, so the reduction is the
        // distance the knee actually moved the loudest sample.
        Assert.InRange(aboveReport.PeakReductionDb, -1.2, -1.0);
        Assert.Equal(.9, aboveReport.DrivenPeak, 5);
        Assert.Equal(.9, aboveReport.PeakBefore, 5);
    }

    [Fact]
    public void SoftLimiterRefusesACeilingOrDriveOutsideItsRange()
    {
        float[] samples = Constant(8, 1, .25f);

        Assert.Throws<ArgumentOutOfRangeException>(() => AudioEqAndLimiterLibrary.ApplySoftLimiter(samples, ceilingDbfs: 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => AudioEqAndLimiterLibrary.ApplySoftLimiter(samples, ceilingDbfs: -25));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.ApplySoftLimiter(samples, ceilingDbfs: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => AudioEqAndLimiterLibrary.ApplySoftLimiter(samples, driveGain: .01));
        Assert.Throws<ArgumentOutOfRangeException>(() => AudioEqAndLimiterLibrary.ApplySoftLimiter(samples, driveGain: 128));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.ApplySoftLimiter(samples, driveGain: double.NaN));

        // The boundaries themselves are legal.
        AudioEqAndLimiterLibrary.ApplySoftLimiter(Constant(8, 1, .1f), AudioEqAndLimiterLibrary.MaxCeilingDbfs);
        AudioEqAndLimiterLibrary.ApplySoftLimiter(Constant(8, 1, .1f), AudioEqAndLimiterLibrary.MinCeilingDbfs,
            AudioEqAndLimiterLibrary.MaxDriveGain);
    }

    [Fact]
    public void SoftLimiterIsDeterministic()
    {
        // Nothing here is stochastic: the same samples and arguments produce the same bytes, so a
        // re-render of the same cue is identical.
        float[] first = Sine(1_024, 2, 330, .9);
        float[] second = (float[])first.Clone();

        var firstReport = AudioEqAndLimiterLibrary.ApplySoftLimiter(first, ceilingDbfs: -2, driveGain: 3);
        var secondReport = AudioEqAndLimiterLibrary.ApplySoftLimiter(second, ceilingDbfs: -2, driveGain: 3);

        Assert.True(first.SequenceEqual(second), "the two limiter passes wrote different samples");
        Assert.Equal(firstReport, secondReport);
    }

    // ---- The same passes over WAV files ----

    [Fact]
    public void EqWavWritesThePresetAndChainsTheLimiterInTheSamePass()
    {
        using var folder = new ScratchFolder();
        string input = folder.File("voice.wav");
        string output = folder.File(System.IO.Path.Combine("mastered", "voice.wav"));

        int frames = 8_000;
        AudioDuckingAndFadeLibrary.WriteWav(input, Sine(frames, 1, 1_000, .9, sampleRate: 8_000),
            channels: 1, sampleRate: 8_000);

        var result = AudioEqAndLimiterLibrary.ApplyEqPresetWav(output, input, "Voice-Clarity", limitCeilingDbfs: -1);

        Assert.Equal("eq", result.Operation);
        Assert.Equal("voice-clarity", result.Preset);
        Assert.Equal(System.IO.Path.GetFullPath(output), result.OutputPath);
        Assert.Equal(8_000, result.SampleRate);
        Assert.Equal(1, result.Channels);
        Assert.Equal(frames, result.Frames);
        Assert.Equal(1.0, result.DurationSeconds, 9);
        Assert.Equal(44L + frames * 2, result.FileSizeBytes);

        // The limiter ran after the EQ, and the float buffer it left is the one the report describes.
        Assert.True(result.Limiter.HasValue);
        SoftLimiterReport limiter = result.Limiter.Value;
        Assert.True(limiter.Limited);
        Assert.Equal(-1, limiter.CeilingDbfs, 2);
        Assert.Equal(result.Peak, limiter.PeakAfter, 9);
        Assert.True(result.Peak <= AudioDuckingAndFadeLibrary.FromDbfs(-1));

        // The header is the canonical 16-bit layout at the source's own width and rate.
        var header = ParseWavHeader(File.ReadAllBytes(output));
        Assert.Equal(1, header.Channels);
        Assert.Equal(8_000, header.SampleRate);
        Assert.Equal(16, header.BitsPerSample);
        Assert.Equal(2, header.BlockAlign);
        Assert.Equal(frames * 2, header.DataBytes);
        Assert.Equal(44L + frames * 2, header.FileLength);

        // Reading it back finds the same ceiling, inside the quantization step of the 16-bit writer.
        var mastered = AudioDuckingAndFadeLibrary.ReadWav(output);
        Assert.Equal(frames, mastered.Frames);
        Assert.Equal(8_000, mastered.SampleRate);
        double ceiling = AudioDuckingAndFadeLibrary.FromDbfs(-1);
        foreach (float sample in mastered.Samples)
            Assert.True(Math.Abs(sample) <= ceiling + 1e-4, $"{sample} is past the ceiling");
    }

    [Fact]
    public void APresetAloneIsLinearAndCanPushPeaksPastFullScale()
    {
        using var folder = new ScratchFolder();
        string input = folder.File("kick.wav");
        string output = folder.File("kick-bass.wav");

        int frames = Rate;
        AudioDuckingAndFadeLibrary.WriteWav(input, Sine(frames, 1, 55, .95), channels: 1, sampleRate: Rate);

        var result = AudioEqAndLimiterLibrary.ApplyEqPresetWav(output, input, "bass-punch");

        // No limiter was chained, so the report describes a buffer above full scale: an EQ pass is
        // linear, and a 9 dB low-end lift on a hot mix is exactly what the limiter exists for.
        Assert.False(result.Limiter.HasValue);
        Assert.True(result.Peak > 1.5, $"the boosted peak was {result.Peak}");
        Assert.True(result.PeakDbfs > 3);

        // The 16-bit writer clamps what it cannot represent, which is why the peak above is measured on
        // the float buffer rather than read back off the file.
        var written = AudioDuckingAndFadeLibrary.ReadWav(output);
        double writtenPeak = AudioEqAndLimiterLibrary.MeasurePeak(written.Samples);
        Assert.True(writtenPeak <= 1.0);
        Assert.True(writtenPeak > .99);
    }

    [Fact]
    public void LimiterWavWritesACueUnderTheCeiling()
    {
        using var folder = new ScratchFolder();
        string input = folder.File("hot.wav");
        string output = folder.File("limited.wav");

        int frames = Rate;
        AudioDuckingAndFadeLibrary.WriteWav(input, Sine(frames, 1, 1_000, 1), channels: 1, sampleRate: Rate);

        var result = AudioEqAndLimiterLibrary.ApplySoftLimiterWav(output, input, ceilingDbfs: -3, driveGain: 4);

        Assert.Equal("limiter", result.Operation);
        Assert.Null(result.Preset);
        Assert.Equal(Rate, result.SampleRate);
        Assert.Equal(1, result.Channels);
        Assert.Equal(frames, result.Frames);
        Assert.Equal(44L + frames * 2, result.FileSizeBytes);

        Assert.True(result.Limiter.HasValue);
        SoftLimiterReport limiter = result.Limiter.Value;
        Assert.True(limiter.Limited);
        Assert.Equal(-3, limiter.CeilingDbfs, 2);
        Assert.Equal(4, limiter.DriveGain, 9);
        Assert.Equal(frames, limiter.Samples);
        Assert.InRange(limiter.DrivenPeak, 3.99, 4.01);
        Assert.True(limiter.PeakAfter <= AudioDuckingAndFadeLibrary.FromDbfs(-3));
        Assert.True(limiter.PeakReductionDb < -8);

        var written = AudioDuckingAndFadeLibrary.ReadWav(output);
        Assert.Equal(frames, written.Frames);
        Assert.True(AudioEqAndLimiterLibrary.MeasurePeak(written.Samples)
            <= AudioDuckingAndFadeLibrary.FromDbfs(-3) + 1e-4);
    }

    [Fact]
    public void AStageAboveNyquistIsMovedToTheLimitInsteadOfDropped()
    {
        using var folder = new ScratchFolder();
        string input = folder.File("phone.wav");
        string output = folder.File("phone-air.wav");

        // 8 kHz mono, so the preset's 12 kHz peak and 9.5 kHz shelf both sit above this file's usable
        // band. The stages are moved to 98% of Nyquist rather than dropped, so the preset still means
        // "the top end" on a phone recording: both clamped stages sit at 3,920 Hz, and a tone just under
        // that corner is lifted by the pair instead of passing through untouched.
        const int frames = 8_000;
        float[] tone = Sine(frames, 1, 3_900, .2, sampleRate: 8_000);
        AudioDuckingAndFadeLibrary.WriteWav(input, tone, channels: 1, sampleRate: 8_000);

        var result = AudioEqAndLimiterLibrary.ApplyEqPresetWav(output, input, "air-sparkle");

        Assert.Equal(8_000, result.SampleRate);
        Assert.Equal(1, result.Channels);
        Assert.Equal(frames, result.Frames);
        Assert.True(double.IsFinite(result.Peak));

        var processed = AudioDuckingAndFadeLibrary.ReadWav(output);
        int skip = frames / 2;
        double measuredDb = AudioDuckingAndFadeLibrary.ToDbfs(
            Rms(processed.Samples.AsSpan(skip)) / Rms(tone.AsSpan(skip)));
        Assert.True(measuredDb > 1, $"the top end moved by {measuredDb:0.##} dB");
        Assert.Equal(AudioEqAndLimiterLibrary.PredictedGainDb("air-sparkle", 8_000, 3_900), measuredDb, 1);
    }

    [Fact]
    public void WavEntryPointsRefuseABadNameUnreadableInputOrBadLevelWithoutWriting()
    {
        using var folder = new ScratchFolder();
        string input = folder.File("input.wav");
        string output = folder.File("out.wav");
        string garbage = folder.File("garbage.wav");
        AudioDuckingAndFadeLibrary.WriteWav(input, Constant(64, 1, .25f), channels: 1, sampleRate: 8_000);
        File.WriteAllBytes(garbage, "this is not a RIFF/WAVE file, just some text"u8.ToArray());

        // A name that is not a preset and a ceiling outside its range are refused before the file is
        // read, so nothing is written.
        Assert.Throws<ArgumentException>(() => AudioEqAndLimiterLibrary.ApplyEqPresetWav(output, input, "loudness"));
        Assert.False(File.Exists(output));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.ApplyEqPresetWav(output, input, "voice-clarity", limitCeilingDbfs: 3));
        Assert.False(File.Exists(output));

        // The source's state is the caller's to fix, and it comes back as the exception that names it.
        Assert.Throws<FileNotFoundException>(() =>
            AudioEqAndLimiterLibrary.ApplyEqPresetWav(output, folder.File("missing.wav"), "voice-clarity"));
        Assert.Throws<InvalidDataException>(() =>
            AudioEqAndLimiterLibrary.ApplyEqPresetWav(output, garbage, "voice-clarity"));
        Assert.Throws<ArgumentException>(() => AudioEqAndLimiterLibrary.ApplyEqPresetWav("   ", input, "voice-clarity"));
        Assert.False(File.Exists(output));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.ApplySoftLimiterWav(output, input, ceilingDbfs: 6));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioEqAndLimiterLibrary.ApplySoftLimiterWav(output, input, driveGain: 1_000));
        Assert.Throws<FileNotFoundException>(() =>
            AudioEqAndLimiterLibrary.ApplySoftLimiterWav(output, folder.File("missing.wav")));
        Assert.Throws<InvalidDataException>(() =>
            AudioEqAndLimiterLibrary.ApplySoftLimiterWav(output, garbage));
        Assert.False(File.Exists(output));
    }

    // ---- Levels and the report records ----

    [Fact]
    public void MeasurePeakIgnoresWhatIsNotANumberAndNyquistIsNinetyEightPercent()
    {
        float[] mixed = [.25f, -.5f];
        Assert.Equal(.5, AudioEqAndLimiterLibrary.MeasurePeak(mixed), 9);
        Assert.Equal(0, AudioEqAndLimiterLibrary.MeasurePeak([]), 9);

        // A sample that is not finite cannot hide the real peak, and cannot be one either.
        float[] damaged = [float.NaN, .75f, float.PositiveInfinity, float.NegativeInfinity];
        Assert.Equal(.75, AudioEqAndLimiterLibrary.MeasurePeak(damaged), 9);

        // 98% of Nyquist is the highest corner the bilinear design accepts at a rate.
        Assert.Equal(23_520, AudioEqAndLimiterLibrary.NyquistLimit(48_000), 9);
        Assert.Equal(3_920, AudioEqAndLimiterLibrary.NyquistLimit(8_000), 9);
        Assert.Equal(94_080, AudioEqAndLimiterLibrary.NyquistLimit(192_000), 9);
    }

    [Fact]
    public void ResultRecordsReportThePeakInDecibelsAndTheLength()
    {
        var eq = new AudioEqFileResult("eq", @"C:\out.wav", "de-rumble", 48_000, 2, 96_000, .5, 384_044);
        Assert.Equal(-6.0206, eq.PeakDbfs, 3);
        Assert.Equal(2.0, eq.DurationSeconds, 9);
        Assert.False(eq.Limiter.HasValue);

        var limiter = new SoftLimiterReport(4_000, 12, .5, .5, .25, .9440608, 1);
        var limited = new AudioEqFileResult("limiter", @"C:\out.wav", null, 8_000, 1, 4_000, .25, 8_044, limiter);
        Assert.Equal(-12.0412, limited.PeakDbfs, 3);
        Assert.Equal(.5, limited.DurationSeconds, 9);
        Assert.True(limited.Limiter.HasValue);

        SoftLimiterReport report = limited.Limiter.Value;
        Assert.True(report.Limited);
        Assert.Equal(-.5, report.CeilingDbfs, 2);
        // Half the driven peak in linear terms is 6 dB down, which is what the record reports.
        Assert.Equal(-6.0206, report.PeakReductionDb, 3);
    }

    // ---- Helpers ----

    private static float[] Constant(int frames, int channels, float value)
    {
        var samples = new float[frames * channels];
        Array.Fill(samples, value);
        return samples;
    }

    private static float[] Sine(int frames, int channels, double frequencyHz, double amplitude,
        int sampleRate = Rate)
    {
        var samples = new float[frames * channels];
        for (int frame = 0; frame < frames; frame++)
        {
            float value = (float)(amplitude * Math.Sin(2 * Math.PI * frequencyHz * frame / sampleRate));
            for (int channel = 0; channel < channels; channel++) samples[frame * channels + channel] = value;
        }
        return samples;
    }

    private static double Sample(float[] interleaved, int frame, int channel, int channels) =>
        interleaved[frame * channels + channel];

    private static double Rms(ReadOnlySpan<float> samples)
    {
        double sumSquares = 0;
        foreach (float sample in samples) sumSquares += (double)sample * sample;
        return samples.Length > 0 ? Math.Sqrt(sumSquares / samples.Length) : 0;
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
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "compositor-audio-eq"),
                System.IO.Path.Combine(AppContext.BaseDirectory, "audio-eq-scratch"),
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
