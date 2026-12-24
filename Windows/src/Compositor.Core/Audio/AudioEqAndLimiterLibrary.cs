namespace Compositor.Core;

/// <summary>
/// The five biquad shapes the RBJ Audio EQ Cookbook defines, as this library implements them. Each one
/// is a second-order section with two poles and two zeros, which is the smallest filter that can shape
/// a band without ringing for the length of its impulse response the way a brick-wall design does.
/// </summary>
public enum BiquadFilterKind
{
    /// <summary>Passes what sits above the corner and rolls off 12 dB per octave below it: rumble, boom and plosives.</summary>
    HighPass,

    /// <summary>Passes what sits below the corner and rolls off 12 dB per octave above it: hiss, fizz and digital grit.</summary>
    LowPass,

    /// <summary>Lifts or cuts one band and leaves the rest alone: presence, mud, honk, sibilance.</summary>
    PeakingEq,

    /// <summary>Lifts or cuts everything below the corner: weight and chest on a kick or a bass line.</summary>
    LowShelf,

    /// <summary>Lifts or cuts everything above the corner: air, sheen and sparkle on a vocal or a cymbal.</summary>
    HighShelf,
}

/// <summary>
/// One biquad section, already normalized by <c>a0</c>, so processing is three multiplies and a pair
/// of state updates per sample:
/// <c>y[n] = b0·x[n] + b1·x[n−1] + b2·x[n−2] − a1·y[n−1] − a2·y[n−2]</c>.
/// <para>
/// The coefficients are plain <c>double</c> numbers because the cookbook's trigonometry loses
/// precision at low corners long before <c>float</c> would: a 30 Hz high-pass at 48 kHz puts both
/// poles within a thousandth of the unit circle, where a single-precision coefficient error turns into
/// an audible level error. The samples stay <c>float</c>; only the math is wider.
/// </para>
/// <para>
/// <see cref="Design"/> is the only supported way to build a section from a frequency, and it is what
/// keeps the numbers inside the region where the bilinear transform stays well conditioned. The primary
/// constructor is public so a caller can hand in a section measured elsewhere (a response fitted from
/// a reference, an all-pass for a phase experiment), in which case that caller owns the stability of
/// the numbers it passes.
/// </para>
/// </summary>
/// <param name="B0">Feed-forward coefficient for the current sample.</param>
/// <param name="B1">Feed-forward coefficient for the sample before it.</param>
/// <param name="B2">Feed-forward coefficient for the sample two back.</param>
/// <param name="A1">Feedback coefficient for the output one sample back, signed as in the cookbook (the denominator is <c>1 + a1·z⁻¹ + a2·z⁻²</c>).</param>
/// <param name="A2">Feedback coefficient for the output two samples back.</param>
public readonly record struct BiquadCoefficients(double B0, double B1, double B2, double A1, double A2)
{
    /// <summary>
    /// Designs one section from the cookbook's analog prototype and the bilinear transform. The corner
    /// is pre-warped by the tangent of its own angle, which is what makes the digital corner land on the
    /// requested frequency instead of drifting toward Nyquist.
    /// <para>
    /// <paramref name="q"/> is the resonance for the pass and peaking shapes (0.7071 is Butterworth: the
    /// flattest passband with no peak at the corner) and the shelf slope <c>S</c> for the two shelves,
    /// where 1 is the standard shelf: as steep as it can be without overshooting into a ripple. A
    /// <paramref name="gainDb"/> of zero makes <see cref="PeakingEq"/>, <see cref="LowShelf"/> and
    /// <see cref="HighShelf"/> an exact pass-through, and is ignored by the two pass shapes.
    /// </para>
    /// </summary>
    /// <param name="kind">Which of the five cookbook shapes to design.</param>
    /// <param name="sampleRate">Samples per second per channel, 8,000 through 192,000.</param>
    /// <param name="frequencyHz">Corner, center or shelf midpoint, above 0 Hz and at most <see cref="AudioEqAndLimiterLibrary.NyquistLimit"/>.</param>
    /// <param name="q">Resonance or shelf slope, <see cref="AudioEqAndLimiterLibrary.MinQ"/> through <see cref="AudioEqAndLimiterLibrary.MaxQ"/>.</param>
    /// <param name="gainDb">Band or shelf gain for the three shaping kinds, <see cref="AudioEqAndLimiterLibrary.MinGainDb"/> through <see cref="AudioEqAndLimiterLibrary.MaxGainDb"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">A frequency, a Q or a gain is outside its range, or the rate is not a supported one.</exception>
    public static BiquadCoefficients Design(BiquadFilterKind kind, int sampleRate, double frequencyHz,
        double q = AudioEqAndLimiterLibrary.ButterworthQ, double gainDb = 0)
    {
        AudioEqAndLimiterLibrary.ValidateSampleRate(sampleRate, nameof(sampleRate));
        double limit = AudioEqAndLimiterLibrary.NyquistLimit(sampleRate);
        if (!double.IsFinite(frequencyHz) || frequencyHz <= 0 || frequencyHz > limit)
            throw new ArgumentOutOfRangeException(nameof(frequencyHz), frequencyHz,
                $"A filter frequency must be above 0 Hz and at most {limit:0.#} Hz at {sampleRate} Hz — 98% of "
                + "Nyquist, where the bilinear design is still well conditioned.");
        if (!double.IsFinite(q) || q < AudioEqAndLimiterLibrary.MinQ || q > AudioEqAndLimiterLibrary.MaxQ)
            throw new ArgumentOutOfRangeException(nameof(q), q,
                $"A Q must be {AudioEqAndLimiterLibrary.MinQ}–{AudioEqAndLimiterLibrary.MaxQ}; the shelf shapes "
                + "read it as their slope, where 1 is the standard shelf.");
        if (!double.IsFinite(gainDb)
            || gainDb < AudioEqAndLimiterLibrary.MinGainDb || gainDb > AudioEqAndLimiterLibrary.MaxGainDb)
            throw new ArgumentOutOfRangeException(nameof(gainDb), gainDb,
                $"A filter gain must be {AudioEqAndLimiterLibrary.MinGainDb}–"
                + $"{AudioEqAndLimiterLibrary.MaxGainDb} dB.");

        // The cookbook's A: half the gain in the exponent, because a peaking section's poles and zeros
        // are each placed at the square root of the shelf height.
        double a = Math.Pow(10, gainDb / 40);
        double omega = 2 * Math.PI * frequencyHz / sampleRate;
        double cosw = Math.Cos(omega);
        double sinw = Math.Sin(omega);
        double alpha, b0, b1, b2, a0, a1, a2;
        switch (kind)
        {
            case BiquadFilterKind.HighPass:
            {
                alpha = sinw / (2 * q);
                double half = (1 + cosw) / 2;
                b0 = half;
                b1 = -(1 + cosw);
                b2 = half;
                a0 = 1 + alpha;
                a1 = -2 * cosw;
                a2 = 1 - alpha;
                break;
            }
            case BiquadFilterKind.LowPass:
            {
                alpha = sinw / (2 * q);
                double half = (1 - cosw) / 2;
                b0 = half;
                b1 = 1 - cosw;
                b2 = half;
                a0 = 1 + alpha;
                a1 = -2 * cosw;
                a2 = 1 - alpha;
                break;
            }
            case BiquadFilterKind.PeakingEq:
            {
                alpha = sinw / (2 * q);
                b0 = 1 + alpha * a;
                b1 = -2 * cosw;
                b2 = 1 - alpha * a;
                a0 = 1 + alpha / a;
                a1 = -2 * cosw;
                a2 = 1 - alpha / a;
                break;
            }
            case BiquadFilterKind.LowShelf:
            {
                double halfGainAlpha = 2 * Math.Sqrt(a) * ShelfAlpha(sinw, a, q);
                b0 = a * ((a + 1) - (a - 1) * cosw + halfGainAlpha);
                b1 = 2 * a * ((a - 1) - (a + 1) * cosw);
                b2 = a * ((a + 1) - (a - 1) * cosw - halfGainAlpha);
                a0 = (a + 1) + (a - 1) * cosw + halfGainAlpha;
                a1 = -2 * ((a - 1) + (a + 1) * cosw);
                a2 = (a + 1) + (a - 1) * cosw - halfGainAlpha;
                break;
            }
            case BiquadFilterKind.HighShelf:
            {
                double halfGainAlpha = 2 * Math.Sqrt(a) * ShelfAlpha(sinw, a, q);
                b0 = a * ((a + 1) + (a - 1) * cosw + halfGainAlpha);
                b1 = -2 * a * ((a - 1) + (a + 1) * cosw);
                b2 = a * ((a + 1) + (a - 1) * cosw - halfGainAlpha);
                a0 = (a + 1) - (a - 1) * cosw + halfGainAlpha;
                a1 = 2 * ((a - 1) - (a + 1) * cosw);
                a2 = (a + 1) - (a - 1) * cosw - halfGainAlpha;
                break;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown biquad shape.");
        }

        // Normalizing here means the processing loop never divides, and a caller reading B0 back gets
        // the coefficient it will actually be multiplied by.
        double inverse = 1 / a0;
        return new BiquadCoefficients(b0 * inverse, b1 * inverse, b2 * inverse, a1 * inverse, a2 * inverse);
    }

    /// <summary>
    /// The magnitude of this section's response at one frequency, from the discrete transfer function
    /// <c>H(z) = (b0 + b1·z⁻¹ + b2·z⁻²) / (1 + a1·z⁻¹ + a2·z⁻²)</c> evaluated on the unit circle.
    /// <para>
    /// This is the number a spectrum analyzer would show, so it is what the library's own presets are
    /// documented against, and what a test compares a measured level change to: a filter that is wired
    /// backwards still produces a signal, and only the response proves it is the right signal.
    /// </para>
    /// </summary>
    /// <param name="sampleRate">Samples per second per channel, 8,000 through 192,000.</param>
    /// <param name="frequencyHz">Frequency to read, 0 Hz through Nyquist.</param>
    /// <returns>Linear magnitude; 0 when the section cancels at that frequency, 1 for a pass-through.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The rate or the frequency is outside its range.</exception>
    public double MagnitudeAt(int sampleRate, double frequencyHz)
    {
        AudioEqAndLimiterLibrary.ValidateSampleRate(sampleRate, nameof(sampleRate));
        if (!double.IsFinite(frequencyHz) || frequencyHz < 0 || frequencyHz > sampleRate / 2.0)
            throw new ArgumentOutOfRangeException(nameof(frequencyHz), frequencyHz,
                $"A response can be read from 0 Hz through Nyquist, {(sampleRate / 2.0):0.#} Hz at {sampleRate} Hz.");

        double omega = 2 * Math.PI * frequencyHz / sampleRate;
        double cos1 = Math.Cos(omega), sin1 = Math.Sin(omega);
        double cos2 = Math.Cos(2 * omega), sin2 = Math.Sin(2 * omega);
        double numeratorReal = B0 + B1 * cos1 + B2 * cos2;
        double numeratorImaginary = -(B1 * sin1 + B2 * sin2);
        double denominatorReal = 1 + A1 * cos1 + A2 * cos2;
        double denominatorImaginary = -(A1 * sin1 + A2 * sin2);
        double denominator = Math.Sqrt(denominatorReal * denominatorReal + denominatorImaginary * denominatorImaginary);
        if (denominator <= 0) return 0;
        return Math.Sqrt(numeratorReal * numeratorReal + numeratorImaginary * numeratorImaginary) / denominator;
    }

    /// <summary>
    /// The same response in dB, floored at <see cref="AudioDuckingAndFadeLibrary.SilenceDbfs"/> so a
    /// notch reports a number instead of an infinity.
    /// </summary>
    /// <param name="sampleRate">Samples per second per channel.</param>
    /// <param name="frequencyHz">Frequency to read, 0 Hz through Nyquist.</param>
    public double GainDbAt(int sampleRate, double frequencyHz) =>
        AudioDuckingAndFadeLibrary.ToDbfs(MagnitudeAt(sampleRate, frequencyHz));

    /// <summary>
    /// The cookbook's <c>alpha</c> for a shelf: it widens as the shelf gets taller and as the slope gets
    /// gentler. The radicand is clamped at zero because a shelf steep enough to drive it negative has a
    /// slope the second-order form cannot express; clamping turns that into the steepest shelf the form
    /// allows instead of letting a NaN reach the coefficients.
    /// </summary>
    private static double ShelfAlpha(double sinw, double a, double slope)
    {
        double radicand = (a + 1 / a) * (1 / slope - 1) + 2;
        return sinw / 2 * Math.Sqrt(Math.Max(radicand, 0));
    }
}

/// <summary>
/// One section of an EQ preset: which shape, where it sits, how wide it is and how far it moves. A
/// preset is a short ordered list of these, and order matters — the high-pass runs first so a bass
/// boost downstream cannot amplify the rumble that was about to be removed.
/// </summary>
/// <param name="Kind">The shape to design.</param>
/// <param name="FrequencyHz">Corner, center or shelf midpoint, at the 48 kHz reference the presets are written against.</param>
/// <param name="Q">Resonance, or the shelf slope for a shelf; 1 is the standard shelf.</param>
/// <param name="GainDb">Band or shelf gain; 0 for the two pass shapes.</param>
public readonly record struct AudioEqStage(BiquadFilterKind Kind, double FrequencyHz, double Q, double GainDb);

/// <summary>
/// What one pass of the soft-knee limiter did, measured on the samples that went into the buffer and
/// on the ones that came out of it.
/// <para>
/// <see cref="PeakBefore"/> is the peak of the material as it arrived, <see cref="DrivenPeak"/> the peak
/// after <see cref="DriveGain"/> was applied and before the ceiling caught it, and <see cref="PeakAfter"/>
/// the peak of the buffer that was left behind. <see cref="LimitedSamples"/> counts the samples that
/// landed above the knee, so a pass over quiet material reports zero rather than a rounding artifact.
/// </para>
/// </summary>
/// <param name="Samples">Samples the pass measured, across every channel.</param>
/// <param name="LimitedSamples">Samples whose driven level landed above the knee and were therefore shaped.</param>
/// <param name="PeakBefore">Largest absolute sample of the input, before drive; non-finite samples are not counted.</param>
/// <param name="DrivenPeak">Largest absolute sample after drive and before the knee.</param>
/// <param name="PeakAfter">Largest absolute sample of the buffer that was written, which never exceeds the ceiling.</param>
/// <param name="CeilingLinear">The ceiling the pass enforced, as a linear amplitude.</param>
/// <param name="DriveGain">The linear gain the pass applied before the ceiling.</param>
public readonly record struct SoftLimiterReport(int Samples, int LimitedSamples, double PeakBefore,
    double DrivenPeak, double PeakAfter, double CeilingLinear, double DriveGain)
{
    /// <summary>Whether any sample needed shaping.</summary>
    public bool Limited => LimitedSamples > 0;

    /// <summary>The ceiling in dBFS, which is the figure the caller asked for.</summary>
    public double CeilingDbfs => AudioDuckingAndFadeLibrary.ToDbfs(CeilingLinear);

    /// <summary>
    /// How far the limiter pulled the loudest sample down, in dB: the difference between the driven peak
    /// and the peak that was written. 0 when nothing was above the knee.
    /// </summary>
    public double PeakReductionDb =>
        AudioDuckingAndFadeLibrary.ToDbfs(PeakAfter) - AudioDuckingAndFadeLibrary.ToDbfs(DrivenPeak);
}

/// <summary>
/// The finished file: what was written, plus what was measured on the float buffer that went into it.
/// <see cref="Peak"/> describes the samples before 16-bit quantization, which moves a sample by at most
/// half a least-significant bit, so a reading taken back off the file lands within about 0.0001 of it.
/// </summary>
/// <param name="Operation">Which pass produced the file: <c>eq</c> or <c>limiter</c>.</param>
/// <param name="OutputPath">The absolute path that was written.</param>
/// <param name="Preset">The canonical preset name for an EQ pass; <c>null</c> for a limiter-only pass.</param>
/// <param name="SampleRate">Samples per second per channel.</param>
/// <param name="Channels">Channels per frame in the written file, kept from the source.</param>
/// <param name="Frames">Frames written.</param>
/// <param name="Peak">Largest absolute sample in the processed buffer.</param>
/// <param name="FileSizeBytes">Size of the file on disk, in bytes.</param>
/// <param name="Limiter">What the limiter measured when one ran as part of the pass; <c>null</c> when none did.</param>
public readonly record struct AudioEqFileResult(string Operation, string OutputPath, string? Preset,
    int SampleRate, int Channels, int Frames, double Peak, long FileSizeBytes, SoftLimiterReport? Limiter = null)
{
    /// <summary>The peak in dBFS, with silence floored at <see cref="AudioDuckingAndFadeLibrary.SilenceDbfs"/>.</summary>
    public double PeakDbfs => AudioDuckingAndFadeLibrary.ToDbfs(Peak);

    /// <summary>Length of the written file in seconds.</summary>
    public double DurationSeconds => SampleRate > 0 ? Frames / (double)SampleRate : 0;
}

/// <summary>
/// Native, dependency-free mastering EQ and brick-wall limiting for movie cues: the five RBJ Audio EQ
/// Cookbook biquads, five named presets shaped from them, and a soft-knee peak limiter that cannot let
/// a sample past its ceiling — on plain <c>float</c> samples, with WAV reading and writing through the
/// canonical RIFF/WAVE path the sibling audio libraries already use.
/// <para>
/// The presets are the five moves an edit reaches for by name. <c>de-rumble</c> is a 24 dB per octave
/// high-pass at 38 Hz, which is below a voice and below the fundamental of everything except a
/// subwoofer, so it removes HVAC rumble, mic handling and table thumps without thinning a kick.
/// <c>voice-clarity</c> high-passes at 85 Hz and then trades a little 400 Hz mud for a presence lift at
/// 2.8 kHz and a 9.5 kHz shelf, which is what makes a phone or camera recording sit forward without
/// getting louder. <c>bass-punch</c> adds weight under 110 Hz and clears 250 Hz out of the way, so the
/// low end reads as impact instead of as a blanket. <c>radio-telephone</c> is the opposite of clarity:
/// a 420 Hz high-pass and a 3 kHz low-pass with a 7 dB peak between them, which is exactly the band a
/// telephone passes. <c>air-sparkle</c> lifts an 8 kHz shelf and a 12 kHz peak, and leaves the midrange
/// alone so a face does not turn sibilant.
/// </para>
/// <para>
/// The limiter is a zero-latency sample-peak design: nothing above the knee is allowed to leave except
/// through <c>tanh</c>, whose output approaches the ceiling asymptotically but never reaches it, and a
/// final clamp catches the one case arithmetic cannot promise — a sample that arrived as infinity. The
/// knee is 6 dB wide and tangent to the identity at its bottom, so material below it passes bit for bit
/// and material above it enters with no corner at all. That is what makes a mastered cue safe to hand
/// to a player: the ceiling is a guarantee at every sample, not an average, which is why a finished
/// track can carry 16-bit dither right up to −0.5 dBFS without inter-sample overshoot after decoding.
/// </para>
/// <para>
/// Nothing here is stochastic: the same samples and the same arguments always produce the same output,
/// so a re-render is byte-identical and a test can compare exact figures. Mono and stereo are both
/// first-class, each channel carries its own filter state (a filter that shared state across channels
/// would leak the left channel into the right as a delayed ghost), and a non-finite sample is treated
/// as silence instead of being allowed to poison a filter's state for the rest of the cue.
/// </para>
/// </summary>
public static class AudioEqAndLimiterLibrary
{
    /// <summary>Lowest sample rate the library processes.</summary>
    public const int MinSampleRate = 8_000;

    /// <summary>Highest sample rate the library processes and writes.</summary>
    public const int MaxSampleRate = 192_000;

    /// <summary>Fewest channels a cue may carry.</summary>
    public const int MinChannels = 1;

    /// <summary>Most channels a cue may carry; a surround source is expected to be mixed down first.</summary>
    public const int MaxChannels = 2;

    /// <summary>Lowest resonance a section may be designed with; below this the section is slower than the cue.</summary>
    public const double MinQ = .1;

    /// <summary>Highest resonance or shelf slope a section may be designed with.</summary>
    public const double MaxQ = 16;

    /// <summary>Q of a Butterworth section: the flattest passband with no peak at the corner.</summary>
    public const double ButterworthQ = .7071067811865476;

    /// <summary>Largest cut a stage may be designed with, in dB.</summary>
    public const double MinGainDb = -24;

    /// <summary>Largest boost a stage may be designed with, in dB.</summary>
    public const double MaxGainDb = 24;

    /// <summary>
    /// How far below the ceiling the soft knee starts, in dB. Six dB is wide enough that a mix which
    /// only occasionally touches the ceiling is shaped rather than squashed, and narrow enough that the
    /// finished level still reads as the master level.
    /// </summary>
    public const double KneeRangeDb = 6;

    /// <summary>Ceiling a limiter pass enforces when the caller does not ask for another, in dBFS.</summary>
    public const double DefaultCeilingDbfs = -.5;

    /// <summary>Lowest ceiling a caller may ask for, in dBFS.</summary>
    public const double MinCeilingDbfs = -24;

    /// <summary>Highest ceiling a caller may ask for, in dBFS: full scale.</summary>
    public const double MaxCeilingDbfs = 0;

    /// <summary>Gain a limiter pass applies before the ceiling when the caller does not ask for another.</summary>
    public const double DefaultDriveGain = 1;

    /// <summary>Least drive a caller may ask for: −24 dB, for trimming a hot mix before the ceiling.</summary>
    public const double MinDriveGain = .0625;

    /// <summary>Most drive a caller may ask for: +36 dB, which is a mix pushed hard into the ceiling.</summary>
    public const double MaxDriveGain = 64;

    /// <summary>The high-pass and presence preset: forward speech without the room underneath it.</summary>
    public const string VoiceClarityPreset = "voice-clarity";

    /// <summary>The low-end preset: weight under 110 Hz with the 250 Hz blanket cleared out.</summary>
    public const string BassPunchPreset = "bass-punch";

    /// <summary>The band-pass preset: the narrow band a telephone or a walkie-talkie passes.</summary>
    public const string RadioTelephonePreset = "radio-telephone";

    /// <summary>The top-end preset: an 8 kHz shelf and a 12 kHz peak over an untouched midrange.</summary>
    public const string AirSparklePreset = "air-sparkle";

    /// <summary>The cleanup preset: a 24 dB per octave high-pass below 38 Hz.</summary>
    public const string DeRumblePreset = "de-rumble";

    /// <summary>
    /// The five preset names, in the order the tool lists them. They are the strings a caller passes to
    /// <see cref="ApplyEqPreset"/>, and each one is a promise about the shape of the response rather
    /// than a gain: <see cref="PredictedGainDb"/> reads that promise back as a number.
    /// </summary>
    public static IReadOnlyList<string> PresetNames { get; } = Array.AsReadOnly(new[]
    {
        VoiceClarityPreset,
        BassPunchPreset,
        RadioTelephonePreset,
        AirSparklePreset,
        DeRumblePreset,
    });

    // ---- Preset shapes ----
    //
    // One entry per preset, in processing order. The numbers are written against the 48 kHz reference
    // the library is used at; a file at another rate designs the same shapes at its own rate, which is
    // the whole point of keeping stages in hertz instead of bakes coefficients.

    private static readonly AudioEqStage[] VoiceClarityStages =
    [
        // Rumble and plosive thump first, so the presence lift cannot amplify what is about to go.
        new(BiquadFilterKind.HighPass, 85, ButterworthQ, 0),
        // A little mud out of the way: 400 Hz is where a phone recording, a car cabin or a small room
        // builds up, and it is what makes a voice sound boxy rather than close.
        new(BiquadFilterKind.PeakingEq, 400, 1, -2.5),
        // Presence: the band that carries consonant definition and the sense of a face near the mic.
        new(BiquadFilterKind.PeakingEq, 2_800, 1, 4.5),
        // Air: a gentle shelf rather than a peak, because a peak up here turns into sibilance on one
        // syllable and disappears on the next.
        new(BiquadFilterKind.HighShelf, 9_500, 1, 3),
    ];

    private static readonly AudioEqStage[] BassPunchStages =
    [
        // The shelf carries the weight; the peaking section puts the punch on top of it, an octave below
        // where a kick's body sits, so the two do not fight for the same band.
        new(BiquadFilterKind.LowShelf, 110, 1, 5.5),
        new(BiquadFilterKind.PeakingEq, 55, 1.2, 4),
        // A small cut at 250 Hz, which is where "muddy" lives once the sub-bass is lifted.
        new(BiquadFilterKind.PeakingEq, 250, 1.1, -2),
    ];

    private static readonly AudioEqStage[] RadioTelephoneStages =
    [
        // The band a telephone passes is roughly 300 Hz to 3.4 kHz; these two corners sit just inside it
        // and the peak replaces the bass and treble a real handset would have left out.
        new(BiquadFilterKind.HighPass, 420, ButterworthQ, 0),
        new(BiquadFilterKind.PeakingEq, 1_700, 1.2, 7),
        new(BiquadFilterKind.LowPass, 3_000, ButterworthQ, 0),
    ];

    private static readonly AudioEqStage[] AirSparkleStages =
    [
        // A 30 Hz high-pass costs nothing audible and keeps DC and turntable rumble out of the shelf's
        // way; then the shelf and the peak stack into about 7 dB of air without touching a vowel.
        new(BiquadFilterKind.HighPass, 30, ButterworthQ, 0),
        new(BiquadFilterKind.HighShelf, 8_000, 1, 5),
        new(BiquadFilterKind.PeakingEq, 12_000, .9, 3),
    ];

    private static readonly AudioEqStage[] DeRumbleStages =
    [
        // Two cascaded Butterworth sections are a fourth-order high-pass: 24 dB per octave, which is
        // steep enough to be gone by 38 Hz and gentle enough that it does not ring on a transient.
        new(BiquadFilterKind.HighPass, 38, .5412, 0),
        new(BiquadFilterKind.HighPass, 38, 1.3066, 0),
    ];

    private static readonly Dictionary<string, IReadOnlyList<AudioEqStage>> StagesByPreset =
        new(StringComparer.Ordinal)
        {
            [VoiceClarityPreset] = Array.AsReadOnly(VoiceClarityStages),
            [BassPunchPreset] = Array.AsReadOnly(BassPunchStages),
            [RadioTelephonePreset] = Array.AsReadOnly(RadioTelephoneStages),
            [AirSparklePreset] = Array.AsReadOnly(AirSparkleStages),
            [DeRumblePreset] = Array.AsReadOnly(DeRumbleStages),
        };

    // ---- Preset lookup ----

    /// <summary>
    /// Reads a preset name back from its tool spelling. Matching is case-insensitive and ignores
    /// surrounding space, because a client that upper-cases an enum still means the same preset; a
    /// name that is not one of the five returns <c>false</c> instead of guessing.
    /// </summary>
    /// <param name="name">The name as the caller wrote it.</param>
    /// <param name="preset">The canonical name, or an empty string when the name is not a preset.</param>
    public static bool TryParsePreset(string? name, out string preset)
    {
        preset = "";
        if (string.IsNullOrWhiteSpace(name)) return false;
        string trimmed = name.Trim();
        foreach (string candidate in PresetNames)
        {
            if (!string.Equals(candidate, trimmed, StringComparison.OrdinalIgnoreCase)) continue;
            preset = candidate;
            return true;
        }
        return false;
    }

    /// <summary>The canonical spelling of a preset name, throwing a message that lists what is available.</summary>
    /// <param name="presetName">The name as the caller wrote it.</param>
    /// <exception cref="ArgumentException">The name is empty or is not one of the five presets.</exception>
    public static string NormalizePreset(string presetName)
    {
        if (TryParsePreset(presetName, out string preset)) return preset;
        throw new ArgumentException($"'{presetName}' is not an EQ preset; use {string.Join(", ", PresetNames)}.",
            nameof(presetName));
    }

    /// <summary>The sections a preset is built from, in the order they are applied.</summary>
    /// <param name="presetName">One of <see cref="PresetNames"/>.</param>
    /// <exception cref="ArgumentException">The name is not a preset.</exception>
    public static IReadOnlyList<AudioEqStage> Stages(string presetName) => StagesByPreset[NormalizePreset(presetName)];

    // ---- The engine, on samples already in memory ----

    /// <summary>
    /// Runs one already-designed section over interleaved samples in place, keeping a separate pair of
    /// state variables per channel. That separation is not an optimization: a shared state would make
    /// the second channel a delayed image of the first, which on a stereo cue is audible as a filter
    /// that leans to one side.
    /// <para>
    /// The state is a transposed direct form II pair, which keeps two doubles per channel instead of
    /// four and has the better numerical behavior of the two direct forms when the coefficients are
    /// close to the unit circle, as a low corner at a high rate always is. A non-finite input sample is
    /// read as silence, so one bad sample cannot leave a NaN circulating in the feedback path forever.
    /// </para>
    /// </summary>
    /// <param name="samples">Interleaved samples, edited in place.</param>
    /// <param name="channels">1 for mono, 2 for stereo.</param>
    /// <param name="coefficients">The section to run.</param>
    /// <exception cref="ArgumentException">The sample count is not a whole number of frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The channel count is not mono or stereo.</exception>
    public static void ApplyBiquad(float[] samples, int channels, in BiquadCoefficients coefficients)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ValidateChannels(channels, nameof(channels));
        ValidateFrameMultiple(samples.Length, channels, nameof(samples));
        if (samples.Length == 0) return;
        Sanitize(samples);
        RunBiquad(samples, channels, coefficients);
    }

    /// <summary>
    /// Designs one section and runs it over the whole buffer — the single-move form for a caller that
    /// wants a high-pass, a low-pass, a peaking band or a shelf without building coefficients by hand.
    /// </summary>
    /// <param name="samples">Interleaved samples, edited in place.</param>
    /// <param name="channels">1 for mono, 2 for stereo.</param>
    /// <param name="sampleRate">Samples per second per channel.</param>
    /// <param name="kind">Which of the five cookbook shapes to design.</param>
    /// <param name="frequencyHz">Corner, center or shelf midpoint.</param>
    /// <param name="q">Resonance, or the shelf slope for a shelf.</param>
    /// <param name="gainDb">Band or shelf gain; ignored by the two pass shapes.</param>
    /// <exception cref="ArgumentException">The sample count is not a whole number of frames.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A layout, a frequency, a Q or a gain is outside its range.</exception>
    public static void ApplyFilter(float[] samples, int channels, int sampleRate, BiquadFilterKind kind,
        double frequencyHz, double q = ButterworthQ, double gainDb = 0)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ValidateChannels(channels, nameof(channels));
        ValidateSampleRate(sampleRate, nameof(sampleRate));
        ValidateFrameMultiple(samples.Length, channels, nameof(samples));
        var coefficients = BiquadCoefficients.Design(kind, sampleRate, frequencyHz, q, gainDb);
        if (samples.Length == 0) return;
        Sanitize(samples);
        RunBiquad(samples, channels, coefficients);
    }

    /// <summary>
    /// Applies a named preset in one pass, in place: every section of the preset, in its listed order,
    /// over every channel. The buffer is a linear signal throughout — a preset that lifts the low end
    /// can and will push a hot mix past full scale, which is what <see cref="ApplySoftLimiter"/> is for,
    /// and why the WAV overload can chain the two.
    /// </summary>
    /// <param name="samples">Interleaved samples, edited in place.</param>
    /// <param name="channels">1 for mono, 2 for stereo.</param>
    /// <param name="sampleRate">Samples per second per channel, 8,000 through 192,000.</param>
    /// <param name="presetName">One of <see cref="PresetNames"/>; matching ignores case and surrounding space.</param>
    /// <exception cref="ArgumentException">
    /// The name is not a preset, or the sample count is not a whole number of frames.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">The channel count or the rate is outside its range.</exception>
    public static void ApplyEqPreset(float[] samples, int channels, int sampleRate, string presetName) =>
        ApplyPresetCore(samples, channels, sampleRate, NormalizePreset(presetName));

    /// <summary>
    /// The response a preset will produce at one frequency, in dB, read from the sections' own transfer
    /// functions at the given rate. A negative figure is a cut and a positive one a boost.
    /// <para>
    /// This is the preset's specification made readable: it lets a caller pick a preset from the numbers
    /// rather than from its name, and it lets a test hold the processor to the response the design
    /// promises.
    /// </para>
    /// </summary>
    /// <param name="presetName">One of <see cref="PresetNames"/>.</param>
    /// <param name="sampleRate">Rate the preset would run at, 8,000 through 192,000.</param>
    /// <param name="frequencyHz">Frequency to read, 0 Hz through Nyquist.</param>
    /// <exception cref="ArgumentException">The name is not a preset.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The rate or the frequency is outside its range.</exception>
    public static double PredictedGainDb(string presetName, int sampleRate, double frequencyHz)
    {
        ValidateSampleRate(sampleRate, nameof(sampleRate));
        double magnitude = 1;
        foreach (var stage in StagesByPreset[NormalizePreset(presetName)])
            magnitude *= DesignStage(stage, sampleRate).MagnitudeAt(sampleRate, frequencyHz);
        return AudioDuckingAndFadeLibrary.ToDbfs(magnitude);
    }

    /// <summary>
    /// The soft-knee brick-wall limiter, in place. Every sample is scaled by
    /// <paramref name="driveGain"/>; below the knee (6 dB under the ceiling) that is the whole story;
    /// above it, the sample is bent along a <c>tanh</c> curve that is tangent to the identity where it
    /// starts and asymptotic to the ceiling where it ends, so distortion grows gradually instead of
    /// arriving as a clip. The written buffer is then clamped, so the guarantee does not depend on the
    /// asymptotic curve: <b>no sample leaves this method with an absolute value above the ceiling</b>,
    /// and no sample leaves it non-finite.
    /// <para>
    /// The design has no lookahead, so it cannot overshoot: the ceiling holds at every sample rather
    /// than on average, which is what a 16-bit master needs after decoding overshoots a naive peak
    /// normalize. The trade is that a transient is turned down as it arrives instead of being caught
    /// early, so a hard limit sounds slightly stronger than a lookahead limiter at the same ceiling; the
    /// soft knee is what keeps that from reading as a click.
    /// </para>
    /// <para>
    /// A sample that arrives as NaN or infinity — the residue of an upstream divide, or a file written
    /// by a broken encoder — becomes silence rather than being amplified into the mix, and a driven
    /// value that overflows to infinity lands exactly on the ceiling instead of on a NaN.
    /// </para>
    /// </summary>
    /// <param name="samples">Interleaved samples, edited in place.</param>
    /// <param name="ceilingDbfs">
    /// Ceiling to enforce, <see cref="MinCeilingDbfs"/> through <see cref="MaxCeilingDbfs"/>; −0.5 dBFS by
    /// default, which leaves the tenth of a dB that a lossy codec's intersample peak needs.
    /// </param>
    /// <param name="driveGain">
    /// Linear gain applied before the ceiling, <see cref="MinDriveGain"/> through
    /// <see cref="MaxDriveGain"/>; 1 leaves the level alone and 4 pushes a quiet mix 12 dB into the knee.
    /// </param>
    /// <returns>What the pass measured: the peaks on either side of the knee and how many samples it touched.</returns>
    /// <exception cref="ArgumentNullException">The buffer is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The ceiling or the drive is outside its range.</exception>
    public static SoftLimiterReport ApplySoftLimiter(float[] samples,
        double ceilingDbfs = DefaultCeilingDbfs, double driveGain = DefaultDriveGain)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ValidateCeiling(ceilingDbfs, nameof(ceilingDbfs));
        ValidateDrive(driveGain, nameof(driveGain));

        double ceiling = AudioDuckingAndFadeLibrary.FromDbfs(ceilingDbfs);
        // The float that the ceiling rounds to must not round *up* past it: the contract is about the
        // floats that are written, so the ceiling itself is snapped down to the float grid first.
        float ceilingFloat = (float)ceiling;
        if (ceilingFloat > ceiling) ceilingFloat = NextFloatBelow(ceilingFloat);
        double knee = ceiling * AudioDuckingAndFadeLibrary.FromDbfs(-KneeRangeDb);
        double span = ceiling - knee;

        int limitedSamples = 0;
        double peakBefore = 0, drivenPeak = 0, peakAfter = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            float raw = samples[i];
            bool finite = float.IsFinite(raw);
            if (finite)
            {
                double magnitude = Math.Abs((double)raw);
                if (magnitude > peakBefore) peakBefore = magnitude;
            }

            double driven = finite ? raw * driveGain : 0;
            double level = Math.Abs(driven);
            if (level > drivenPeak) drivenPeak = level;

            double shaped;
            if (level <= knee)
            {
                // Below the knee the limiter is the identity, so quiet material is not touched at all.
                shaped = driven;
            }
            else
            {
                limitedSamples++;
                double over = (level - knee) / span;
                double bent = knee + span * Math.Tanh(over);
                shaped = driven < 0 ? -bent : bent;
            }

            float value = (float)Math.Clamp(shaped, -ceiling, ceiling);
            // Rounding to float can land one ulp above the ceiling; the snapped ceiling catches it.
            if (value > ceiling) value = ceilingFloat;
            else if (value < -ceiling) value = -ceilingFloat;
            samples[i] = value;

            double written = Math.Abs((double)value);
            if (written > peakAfter) peakAfter = written;
        }

        return new SoftLimiterReport(samples.Length, limitedSamples, peakBefore, drivenPeak, peakAfter,
            ceiling, driveGain);
    }

    // ---- The same two passes over WAV files ----

    /// <summary>
    /// Applies a preset to one WAV and writes the result, keeping the source's channel count and rate.
    /// The file is read and written through <see cref="AudioDuckingAndFadeLibrary"/>'s canonical
    /// RIFF/WAVE path, so 8/16/24/32-bit PCM and 32-bit float are read, 16-bit PCM is written, a mono
    /// source stays mono, and the destination appears in one move — a player never sees half a file.
    /// <para>
    /// A preset can raise peaks above full scale, so an EQ pass alone is a mastering move that expects a
    /// limiter after it. Passing <paramref name="limitCeilingDbfs"/> chains the two here, in that order,
    /// which is the only order that makes sense: the limiter has to see the boosted band before it
    /// decides where the ceiling sits.
    /// </para>
    /// </summary>
    /// <param name="outputWavPath">Destination .wav file; its folder is created and an existing file is replaced in one move.</param>
    /// <param name="inputWavPath">Source .wav file.</param>
    /// <param name="presetName">One of <see cref="PresetNames"/>.</param>
    /// <param name="limitCeilingDbfs">Ceiling for a limiter run after the EQ, or <c>null</c> to skip it.</param>
    /// <returns>The finished file and, when a limiter ran, what it measured.</returns>
    /// <exception cref="ArgumentException">The preset name or an output path is not usable.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The ceiling is outside its range.</exception>
    /// <exception cref="FileNotFoundException">The input file does not exist.</exception>
    /// <exception cref="InvalidDataException">The input is not a WAV layout the reader accepts.</exception>
    public static AudioEqFileResult ApplyEqPresetWav(string outputWavPath, string inputWavPath,
        string presetName, double? limitCeilingDbfs = null)
    {
        // The name and the ceiling are validated before the file is read, so a typo costs nothing.
        string preset = NormalizePreset(presetName);
        if (limitCeilingDbfs is { } ceilingDbfs) ValidateCeiling(ceilingDbfs, nameof(limitCeilingDbfs));

        var wave = AudioDuckingAndFadeLibrary.ReadWav(inputWavPath);
        ApplyPresetCore(wave.Samples, wave.Channels, wave.SampleRate, preset);
        SoftLimiterReport? limiter = limitCeilingDbfs is { } target
            ? ApplySoftLimiter(wave.Samples, target)
            : null;
        return Finish("eq", outputWavPath, preset, wave, limiter);
    }

    /// <summary>
    /// Limits one WAV and writes the result, keeping the source's channel count and rate. The ceiling is
    /// enforced in the written samples, so a file that leaves this method can be played at unity gain
    /// without a decoder's overshoot turning −0.5 dBFS into a clipped sample.
    /// </summary>
    /// <param name="outputWavPath">Destination .wav file; its folder is created and an existing file is replaced in one move.</param>
    /// <param name="inputWavPath">Source .wav file.</param>
    /// <param name="ceilingDbfs">Ceiling to enforce, in dBFS.</param>
    /// <param name="driveGain">Linear gain applied before the ceiling.</param>
    /// <returns>The finished file and what the limiter measured on the way through.</returns>
    /// <exception cref="ArgumentException">The output path is not usable.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The ceiling or the drive is outside its range.</exception>
    /// <exception cref="FileNotFoundException">The input file does not exist.</exception>
    /// <exception cref="InvalidDataException">The input is not a WAV layout the reader accepts.</exception>
    public static AudioEqFileResult ApplySoftLimiterWav(string outputWavPath, string inputWavPath,
        double ceilingDbfs = DefaultCeilingDbfs, double driveGain = DefaultDriveGain)
    {
        ValidateCeiling(ceilingDbfs, nameof(ceilingDbfs));
        ValidateDrive(driveGain, nameof(driveGain));

        var wave = AudioDuckingAndFadeLibrary.ReadWav(inputWavPath);
        var limiter = ApplySoftLimiter(wave.Samples, ceilingDbfs, driveGain);
        return Finish("limiter", outputWavPath, null, wave, limiter);
    }

    // ---- Levels ----

    /// <summary>
    /// The largest absolute sample in an interleaved buffer, ignoring samples that are not finite. This
    /// is the peak a limiter is held to and the figure a report quotes for an EQ pass.
    /// </summary>
    /// <param name="samples">Interleaved samples.</param>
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

    /// <summary>
    /// The highest corner the bilinear design accepts at a rate: 98% of Nyquist. A section designed
    /// exactly at Nyquist has no sine term left, and one past it folds back down the spectrum, so the
    /// library stops short of both.
    /// </summary>
    /// <param name="sampleRate">Samples per second per channel.</param>
    public static double NyquistLimit(int sampleRate) => sampleRate * .49;

    // ---- The shared engine ----

    /// <summary>The preset pass, with the name already resolved so nothing is looked up twice.</summary>
    private static void ApplyPresetCore(float[] samples, int channels, int sampleRate, string preset)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ValidateChannels(channels, nameof(channels));
        ValidateSampleRate(sampleRate, nameof(sampleRate));
        ValidateFrameMultiple(samples.Length, channels, nameof(samples));
        if (samples.Length == 0) return;

        Sanitize(samples);
        foreach (var stage in StagesByPreset[preset]) RunBiquad(samples, channels, DesignStage(stage, sampleRate));
    }

    /// <summary>
    /// A preset stage at a file's own rate. A stage written for 48 kHz can sit above a lower rate's
    /// Nyquist — the 12 kHz sparkle peak on a 16 kHz source, for instance — so it is moved to the limit
    /// rather than dropped: the shape survives, the design stays stable, and the preset still means
    /// "the top end" on a phone recording.
    /// </summary>
    private static BiquadCoefficients DesignStage(in AudioEqStage stage, int sampleRate) =>
        BiquadCoefficients.Design(stage.Kind, sampleRate,
            Math.Min(stage.FrequencyHz, NyquistLimit(sampleRate)), stage.Q, stage.GainDb);

    /// <summary>
    /// The processing loop: transposed direct form II, one state pair per channel, all in double. A
    /// sample that leaves the accumulator non-finite (only reachable when a caller hands in coefficients
    /// that are themselves unstable) resets its channel's state and writes silence, so a broken section
    /// cannot fill a cue with NaN.
    /// </summary>
    private static void RunBiquad(float[] samples, int channels, in BiquadCoefficients coefficients)
    {
        int frames = samples.Length / channels;
        for (int channel = 0; channel < channels; channel++)
        {
            double z1 = 0, z2 = 0;
            for (int frame = 0; frame < frames; frame++)
            {
                int index = frame * channels + channel;
                double input = samples[index];
                double output = coefficients.B0 * input + z1;
                if (!double.IsFinite(output))
                {
                    z1 = z2 = 0;
                    samples[index] = 0;
                    continue;
                }
                z1 = coefficients.B1 * input - coefficients.A1 * output + z2;
                z2 = coefficients.B2 * input - coefficients.A2 * output;
                samples[index] = (float)output;
            }
        }
    }

    /// <summary>
    /// Reads every sample that is not a number as silence before a filter sees it. A single NaN that
    /// enters the feedback path stays there for the rest of the cue, growing or shrinking by the pole
    /// radius every sample, so the conversion happens once at the entry point instead of being hoped
    /// away inside the loop.
    /// </summary>
    private static void Sanitize(Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            if (!float.IsFinite(samples[i])) samples[i] = 0;
        }
    }

    /// <summary>Writes the buffer through the shared WAV writer and packages what a caller can report.</summary>
    private static AudioEqFileResult Finish(string operation, string outputWavPath, string? preset,
        AudioWave wave, SoftLimiterReport? limiter)
    {
        AudioDuckingAndFadeLibrary.WriteWav(outputWavPath, wave.Samples, wave.Channels, wave.SampleRate);
        string fullPath = Path.GetFullPath(outputWavPath);
        return new AudioEqFileResult(operation, fullPath, preset, wave.SampleRate, wave.Channels, wave.Frames,
            MeasurePeak(wave.Samples), new FileInfo(fullPath).Length, limiter);
    }

    /// <summary>
    /// The next float toward zero, by stepping the bit pattern. Used to snap a ceiling down to the float
    /// grid: converting a double ceiling to float rounds to nearest, and "nearest" can be above the
    /// number the contract promises.
    /// </summary>
    private static float NextFloatBelow(float value)
    {
        int bits = BitConverter.SingleToInt32Bits(value);
        return BitConverter.Int32BitsToSingle(value > 0 ? bits - 1 : bits + 1);
    }

    // ---- Validation ----

    internal static void ValidateSampleRate(int sampleRate, string parameterName)
    {
        if (sampleRate < MinSampleRate || sampleRate > MaxSampleRate)
            throw new ArgumentOutOfRangeException(parameterName, sampleRate,
                $"A sample rate must be {MinSampleRate}–{MaxSampleRate} Hz.");
    }

    private static void ValidateChannels(int channels, string parameterName)
    {
        if (channels is < MinChannels or > MaxChannels)
            throw new ArgumentOutOfRangeException(parameterName, channels,
                $"A layout has {MinChannels}–{MaxChannels} channels (mono or stereo).");
    }

    private static void ValidateFrameMultiple(int sampleCount, int channels, string parameterName)
    {
        if (channels <= 0 || sampleCount % channels == 0) return;
        throw new ArgumentException($"Interleaved audio needs a whole number of {channels}-channel frames; "
            + $"{sampleCount} samples does not divide by {channels}.", parameterName);
    }

    private static void ValidateCeiling(double ceilingDbfs, string parameterName)
    {
        if (!double.IsFinite(ceilingDbfs) || ceilingDbfs < MinCeilingDbfs || ceilingDbfs > MaxCeilingDbfs)
            throw new ArgumentOutOfRangeException(parameterName, ceilingDbfs,
                $"A limiter ceiling must be {MinCeilingDbfs}–{MaxCeilingDbfs} dBFS.");
    }

    private static void ValidateDrive(double driveGain, string parameterName)
    {
        if (!double.IsFinite(driveGain) || driveGain < MinDriveGain || driveGain > MaxDriveGain)
            throw new ArgumentOutOfRangeException(parameterName, driveGain,
                $"A limiter drive must be a linear gain {MinDriveGain}–{MaxDriveGain} "
                + $"({AudioDuckingAndFadeLibrary.ToDbfs(MinDriveGain):0.#} to "
                + $"+{AudioDuckingAndFadeLibrary.ToDbfs(MaxDriveGain):0.#} dB).");
    }
}
