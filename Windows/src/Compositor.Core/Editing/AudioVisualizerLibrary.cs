using System.Buffers.Binary;
using System.Security;

namespace Compositor.Core;

/// <summary>The three After Effects style audio-reactive looks <see cref="AudioVisualizerLibrary"/> can bake.</summary>
public enum AudioVisualizerStyle
{
    /// <summary>
    /// Mirrored spectrum columns standing on a low baseline: the classic AE "Audio Spectrum" bottom
    /// bars, with a dimmer reflection hanging under the axis so the wave reads as symmetric.
    /// </summary>
    BottomBars,

    /// <summary>
    /// Radial spectrum spikes around a centered ring — the circular spectrum a modern club or TrapNation
    /// visualizer draws around its audio-reactive core.
    /// </summary>
    CircularRing,

    /// <summary>
    /// A glowing oscilloscope trace through the middle of frame: the mono waveform sampled across the
    /// width with a soft halo around a crisp core line.
    /// </summary>
    GlowWaveform,
}

/// <summary>
/// A straight sRGB color with straight alpha, 0–1 per channel. <see cref="Alpha"/> defaults to 1, so
/// <c>new ColorRgba(.2, .9, 1)</c> is an opaque cyan.
/// </summary>
public readonly record struct ColorRgba(double Red, double Green, double Blue, double Alpha = 1)
{
    /// <summary>Whether every channel is finite and inside 0–1.</summary>
    public bool IsValid => double.IsFinite(Red) && Red is >= 0 and <= 1
        && double.IsFinite(Green) && Green is >= 0 and <= 1
        && double.IsFinite(Blue) && Blue is >= 0 and <= 1
        && double.IsFinite(Alpha) && Alpha is >= 0 and <= 1;

    /// <summary>The same color with another alpha, so one look can set its own peak opacity.</summary>
    public ColorRgba WithAlpha(double alpha) => new(Red, Green, Blue, alpha);
}

/// <summary>
/// One analyzed animation frame. <see cref="Bands"/> holds one smoothed level per requested log band
/// (the caller's <c>bandCount</c>), from low to high frequency, 0–1 each;
/// <see cref="Waveform"/> holds the signed mono samples for an oscilloscope trace, −1 through 1;
/// <see cref="Level"/> is the whole-window loudness, 0 (silence) through 1 (full scale).
/// </summary>
public sealed record AudioVisualizerFrame(int Frame, IReadOnlyList<double> Bands, IReadOnlyList<double> Waveform, double Level);

/// <summary>
/// What <see cref="AudioVisualizerLibrary.ApplyVisualizer"/> wrote, for an MCP caller that has to
/// report the result without walking the timeline itself. <see cref="EndFrame"/> is exclusive.
/// </summary>
public sealed record AudioVisualizerResult(
    AudioVisualizerStyle Style, int BandCount, int StartFrame, int EndFrame, int LayerCount, double PeakLevel,
    IReadOnlyList<Guid> LayerIds);

/// <summary>
/// Native, dependency-free audio spectrum, ring and oscilloscope authoring for music videos, AMVs
/// and promo edits.
/// <para>
/// <see cref="TryReadMonoWav"/> understands the RIFF/WAVE layouts a BGM track actually arrives in:
/// 16-bit PCM, 24-bit PCM, 32-bit PCM and 32-bit IEEE float (8-bit unsigned is accepted for
/// completeness), mono or multichannel, in any chunk order and with unknown chunks in between, and
/// downmixes it to one mono track. <see cref="AnalyzeFromPcm"/> and <see cref="AnalyzeWav"/> turn
/// that track into one <see cref="AudioVisualizerFrame"/> per timeline frame: a Hann-windowed
/// radix-2 DFT of the audio around the frame's own instant feeds <c>bandCount</c> log-spaced bands
/// (40 Hz through 16 kHz), each band is mapped from dBFS to 0–1 over a 55 dB window, and a
/// peak-hold release smooths the bands across frames so a hit snaps up and eases down instead of
/// flickering. The result is deterministic: the same audio, rate and band count always produce the
/// same numbers.
/// </para>
/// <para>
/// <see cref="RenderFrame"/> paints one frame in one of the three <see cref="AudioVisualizerStyle"/>
/// looks as a premultiplied RGBA <see cref="Surface"/> the size of the canvas:
/// <list type="bullet">
///   <item><see cref="AudioVisualizerStyle.BottomBars"/>: mirrored spectrum columns with a gradient
///   body, a dark reflection and a hot cap, standing on a 90% baseline.</item>
///   <item><see cref="AudioVisualizerStyle.CircularRing"/>: radial spikes around a centered ring,
///   with a soft halo and a bright tip on every band.</item>
///   <item><see cref="AudioVisualizerStyle.GlowWaveform"/>: an anti-aliased oscilloscope trace with
///   three additive halo passes under a white-hot core.</item>
/// </list>
/// A frame with no signal renders fully transparent, so silence cannot leave a visible artifact.
/// </para>
/// <para>
/// <see cref="ApplyVisualizer"/> and its in-memory twin <see cref="ApplyVisualizerFromPcm"/> turn
/// those frames into one ordinary image layer per frame, each clipped exactly on
/// <c>[frame, frame + 1)</c> through <see cref="EditorDocument.SetAnimationClip"/>. The whole range
/// lands on one undo step, the timeline only grows to cover the range, and every new layer is a
/// normal editable raster layer. Because each clip is closed on its own frame, a frame before
/// <c>startFrame</c> or at/after <c>endFrame</c> composites exactly as it did before the call.
/// </para>
/// </summary>
public static class AudioVisualizerLibrary
{
    /// <summary>Frame rate assumed when a caller passes a non-positive or non-finite value.</summary>
    public const double DefaultFps = 30.0;

    /// <summary>Bands analyzed when a caller does not ask for another count.</summary>
    public const int DefaultBandCount = 32;

    /// <summary>Fewest bands a frame can be split into.</summary>
    public const int MinBandCount = 16;

    /// <summary>Most bands a frame can be split into.</summary>
    public const int MaxBandCount = 64;

    /// <summary>
    /// Longest span one <c>ApplyVisualizer</c> call will author. Each frame becomes its own canvas
    /// layer, so this bounds the work, the memory and the asset count a single call can spend.
    /// </summary>
    public const int MaxVisualizerFrames = 600;

    /// <summary>Lowest frequency a log band covers, in hertz.</summary>
    public const double MinFrequencyHz = 40.0;

    /// <summary>Highest frequency a log band covers, in hertz; a lower Nyquist shrinks it.</summary>
    public const double MaxFrequencyHz = 16_000.0;

    /// <summary>Below this, a rendered amplitude is treated as silence and not drawn at all.</summary>
    public const double RenderSilenceLevel = .004;

    /// <summary>Signal below which a whole range is refused as having nothing to paint.</summary>
    public const double ApplySilenceLevel = .02;

    /// <summary>Points in a frame's oscilloscope trace; the renderer stretches them across the width.</summary>
    public const int WaveformPoints = 192;

    /// <summary>Color a look uses when the caller does not name one: a bright cyan.</summary>
    public static readonly ColorRgba DefaultColor = new(.26, .86, 1.0);

    /// <summary>Samples long a per-frame analysis window is; a power of two for the radix-2 DFT.</summary>
    private const int FftSize = 2_048;

    /// <summary>Dynamic range mapped onto 0–1: a band 55 dB under full scale reads as zero height.</summary>
    private const double DynamicRangeDb = 55.0;

    /// <summary>Per-30-fps multiplier of the band peak-hold release.</summary>
    private const double BandRelease = .78;

    /// <summary>Longest file or decoded sample range the reader will materialize.</summary>
    private const int MaxDecodedSamples = 48_000_000;

    /// <summary>Largest WAV file the reader will open, matching the package's per-asset ceiling.</summary>
    private const long MaxWavBytes = 512L * 1024 * 1024;

    /// <summary>Most channels a supported WAV may carry; more is treated as an unusable file.</summary>
    private const int MaxChannels = 32;

    /// <summary>Amplitudes under this are digital silence, not a −200 dB tone.</summary>
    private const double AmplitudeFloor = 1e-7;

    // ---- WAV reading ----

    /// <summary>
    /// Reads a RIFF/WAVE file and downmixes it to one mono track. A missing, unreadable, oversized or
    /// malformed file returns <see langword="false"/> and empty output rather than throwing, so a
    /// background pass over a folder of tracks never breaks an edit.
    /// </summary>
    /// <param name="wavPath">Absolute or relative path to the .wav file.</param>
    /// <param name="monoSamples">Downmixed samples, −1 through 1; at most the leading 48 million samples are read.</param>
    /// <param name="sampleRate">Samples per second of <paramref name="monoSamples"/>.</param>
    public static bool TryReadMonoWav(string wavPath, out float[] monoSamples, out int sampleRate)
    {
        monoSamples = [];
        sampleRate = 0;
        if (string.IsNullOrWhiteSpace(wavPath)) return false;
        byte[] bytes;
        try
        {
            var info = new FileInfo(wavPath);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxWavBytes) return false;
            bytes = File.ReadAllBytes(wavPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or SecurityException)
        {
            return false;
        }
        return TryDecodeMonoWav(bytes, out monoSamples, out sampleRate);
    }

    /// <summary>
    /// Decodes WAV bytes already in memory, which lets a caller analyze an upload or a test fixture
    /// without touching the file system. Returns <see langword="false"/> for anything that is not a
    /// readable RIFF/WAVE file.
    /// </summary>
    public static bool TryDecodeMonoWav(ReadOnlySpan<byte> wav, out float[] monoSamples, out int sampleRate) =>
        TryDecodeMono(wav, int.MaxValue, skipSamples: 0, out monoSamples, out sampleRate, out _);

    /// <summary>
    /// Analyzes a WAV file into one frame per timeline frame. A missing, unreadable or malformed file
    /// yields an empty list; <c>firstFrame</c> is the timeline frame whose audio instant the first
    /// entry describes.
    /// </summary>
    public static IReadOnlyList<AudioVisualizerFrame> AnalyzeWav(string wavPath, int firstFrame, int frameCount,
        double fps = DefaultFps, int bandCount = DefaultBandCount)
    {
        if (!TryReadMonoWav(wavPath, out var mono, out int sampleRate)) return [];
        return AnalyzeFromPcm(mono, sampleRate, firstFrame, frameCount, fps, bandCount);
    }

    /// <summary>
    /// Analyzes mono samples in the range −1 through 1 into one frame per timeline frame. Invalid
    /// settings (a non-positive rate, a negative first frame, more than
    /// <see cref="MaxVisualizerFrames"/> frames) yield an empty list; an out-of-range band count is
    /// clamped to <see cref="MinBandCount"/>–<see cref="MaxBandCount"/>.
    /// </summary>
    /// <param name="monoSamples">Downmixed samples, −1 through 1.</param>
    /// <param name="sampleRate">Samples per second of <paramref name="monoSamples"/>.</param>
    /// <param name="firstFrame">Timeline frame the first returned entry describes; audio time is
    /// <c>frame / fps</c>.</param>
    /// <param name="frameCount">How many consecutive frames to analyze.</param>
    /// <param name="fps">Timeline frame rate the frame numbers are expressed in.</param>
    /// <param name="bandCount">Log bands per frame, clamped to 16–64.</param>
    public static IReadOnlyList<AudioVisualizerFrame> AnalyzeFromPcm(ReadOnlySpan<float> monoSamples, int sampleRate,
        int firstFrame, int frameCount, double fps = DefaultFps, int bandCount = DefaultBandCount) =>
        AnalyzeCore(monoSamples, sampleRate, firstFrame, frameCount, NormalizeFps(fps), bandCount, sampleOffset: 0);

    // ---- rendering ----

    /// <summary>
    /// Paints one analyzed frame as a premultiplied RGBA surface of the requested size. The surface is
    /// fully transparent when the frame carries no signal, so silence renders nothing rather than a
    /// dark bar or a resting ring.
    /// </summary>
    /// <param name="frame">A frame from <see cref="AnalyzeFromPcm"/> or <see cref="AnalyzeWav"/>.</param>
    /// <param name="style">Which of the three looks to paint.</param>
    /// <param name="width">Canvas width in pixels; 1 through <see cref="Limits.MaxSide"/>.</param>
    /// <param name="height">Canvas height in pixels; 1 through <see cref="Limits.MaxSide"/>.</param>
    /// <param name="color">Tint of the look; <see langword="null"/> uses <see cref="DefaultColor"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="style"/> is not defined, the color
    /// is out of range, or the surface size is unusable.</exception>
    public static Surface RenderFrame(AudioVisualizerFrame frame, AudioVisualizerStyle style, int width, int height,
        ColorRgba? color = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!Enum.IsDefined(style))
            throw new ArgumentOutOfRangeException(nameof(style), style, "Unknown audio visualizer style.");
        var tint = color ?? DefaultColor;
        if (!tint.IsValid)
            throw new ArgumentOutOfRangeException(nameof(color), color, "Color channels must be finite numbers from 0 to 1.");

        var surface = new Surface(width, height);
        if (!HasSignal(frame)) return surface;
        switch (style)
        {
            case AudioVisualizerStyle.BottomBars:
                DrawBottomBars(surface, frame, tint);
                break;
            case AudioVisualizerStyle.CircularRing:
                DrawCircularRing(surface, frame, tint);
                break;
            default:
                DrawGlowWaveform(surface, frame, tint);
                break;
        }
        return surface;
    }

    // ---- authoring ----

    /// <summary>
    /// Reads a WAV file and authors one ordinary image layer per timeline frame in
    /// <c>[startFrame, endFrame)</c>, clipped exactly on its own frame and finished in the requested
    /// look. The whole edit is one undoable step; the timeline only grows to cover the range, the
    /// document's frame rate and clip lengths are otherwise kept, and nothing is written when the
    /// request is refused.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="wavPath">Absolute or relative path to the .wav file.</param>
    /// <param name="style">Which of the three looks to author.</param>
    /// <param name="startFrame">First authored frame, inclusive.</param>
    /// <param name="endFrame">Last authored frame plus one, exclusive.</param>
    /// <param name="bandCount">Log bands per frame, clamped to <see cref="MinBandCount"/>–<see cref="MaxBandCount"/>.</param>
    /// <param name="color">Tint of the look; <see langword="null"/> uses <see cref="DefaultColor"/>.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the
    /// document was left untouched.</returns>
    public static AudioVisualizerResult? ApplyVisualizer(EditorDocument doc, string wavPath, AudioVisualizerStyle style,
        int startFrame, int endFrame, int bandCount = DefaultBandCount, ColorRgba? color = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!TryPlan(doc, style, startFrame, endFrame, bandCount, color, out _, out var plan)) return null;
        if (!TryReadMonoWavForFrames(wavPath, plan.Fps, startFrame, endFrame, out var mono, out int sampleRate,
                out long sampleOffset)) return null;
        return ApplyCore(doc, mono, sampleRate, sampleOffset, plan, color);
    }

    /// <summary>
    /// The in-memory twin of <see cref="ApplyVisualizer"/>: authors the same layers from decoded mono
    /// samples, so a caller — or a test — can drive the visualizer without a file on disk.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="monoSamples">Downmixed samples, −1 through 1.</param>
    /// <param name="sampleRate">Samples per second of <paramref name="monoSamples"/>.</param>
    public static AudioVisualizerResult? ApplyVisualizerFromPcm(EditorDocument doc, ReadOnlySpan<float> monoSamples,
        int sampleRate, AudioVisualizerStyle style, int startFrame, int endFrame,
        int bandCount = DefaultBandCount, ColorRgba? color = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!TryPlan(doc, style, startFrame, endFrame, bandCount, color, out _, out var plan)) return null;
        return ApplyCore(doc, monoSamples, sampleRate, sampleOffset: 0, plan, color);
    }

    // ---- planning ----

    /// <summary>The resolved, validated request after the document was inspected.</summary>
    private readonly record struct VisualizerPlan(AudioVisualizerStyle Style, int Width, int Height, int Fps, int Bands,
        int StartFrame, int EndFrame, int FrameCount, int DurationFrames, bool Loop);

    /// <summary>
    /// Validates everything that can be checked before audio or pixels are touched: the style, the
    /// range, the band count, the tint, the canvas, the layer budget and the document pixel budget.
    /// A refusal here cannot have written anything.
    /// </summary>
    private static bool TryPlan(EditorDocument doc, AudioVisualizerStyle style, int startFrame, int endFrame,
        int bandCount, ColorRgba? color, out int effectiveBands, out VisualizerPlan plan)
    {
        effectiveBands = 0;
        plan = default;
        if (!Enum.IsDefined(style)) return false;
        if (startFrame < 0 || endFrame <= startFrame || endFrame > ProjectTimeline.MaxFrames) return false;
        int frameCount = endFrame - startFrame;
        if (frameCount > MaxVisualizerFrames) return false;
        effectiveBands = Math.Clamp(bandCount, MinBandCount, MaxBandCount);
        if (color is { IsValid: false }) return false;

        var manifest = doc.Snapshot.Manifest;
        if (manifest.Width is < 1 or > Limits.MaxSide || manifest.Height is < 1 or > Limits.MaxSide) return false;
        long canvasPixels = (long)manifest.Width * manifest.Height;
        if (canvasPixels > Limits.MaxSurfacePixels) return false;
        if (manifest.Layers.Count + (long)frameCount > Limits.MaxLayers) return false;
        if (!FitsBudget(doc.Snapshot, canvasPixels * frameCount)) return false;

        int fps = manifest.Timeline is { FramesPerSecond: >= 1 and <= 120 } timeline ? timeline.FramesPerSecond
            : (int)DefaultFps;
        int duration = Math.Min(ProjectTimeline.MaxFrames, Math.Max(manifest.Timeline?.DurationFrames ?? 0, endFrame));
        if (duration < endFrame) return false;
        plan = new VisualizerPlan(style, manifest.Width, manifest.Height, fps, effectiveBands, startFrame, endFrame,
            frameCount, duration, manifest.Timeline?.Loop ?? true);
        return true;
    }

    /// <summary>True while everything a call would add still fits the document's imported-raster budget.</summary>
    private static bool FitsBudget(ProjectSnapshot snapshot, long extraPixels) =>
        extraPixels <= Limits.DocumentPixelBudget - UsedPixels(snapshot);

    private static long UsedPixels(ProjectSnapshot snapshot) =>
        snapshot.Images.Values.Sum(surface => surface.PixelCount)
        + snapshot.Masks.Values.Sum(mask => mask.PixelCount);

    // ---- authoring engine ----

    /// <summary>
    /// Analyzes the range and authors one closed clip per frame in a single automation edit. Audio
    /// that is silence across the whole range is refused, because a stack of transparent layers would
    /// spend the document's budget without painting anything.
    /// </summary>
    private static AudioVisualizerResult? ApplyCore(EditorDocument doc, ReadOnlySpan<float> monoSamples, int sampleRate,
        long sampleOffset, VisualizerPlan plan, ColorRgba? color)
    {
        if (sampleRate is < 8_000 or > 384_000) return null;
        var frames = AnalyzeCore(monoSamples, sampleRate, plan.StartFrame, plan.FrameCount, plan.Fps, plan.Bands,
            sampleOffset);
        if (frames.Count == 0) return null;
        // Gate on the signal the chosen look actually paints, so sub-bass-only audio cannot author a
        // stack of invisible bars and a noisy waveform cannot author an empty trace.
        bool waveformLook = plan.Style == AudioVisualizerStyle.GlowWaveform;
        double paint = frames.Max(frame => waveformLook
            ? frame.Waveform.Max(sample => Math.Abs(sample))
            : frame.Bands.Max());
        if (!(paint > ApplySilenceLevel)) return null;
        double peak = frames.Max(frame => frame.Level);

        var tint = color ?? DefaultColor;
        var layerIds = new List<Guid>(frames.Count);
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(plan.DurationFrames, plan.Fps, plan.Loop)) { ok = false; return; }
            foreach (var frame in frames)
            {
                var surface = RenderFrame(frame, plan.Style, plan.Width, plan.Height, tint);
                var layer = draft.ImportImage(surface, LayerName(plan.Style, frame.Frame));
                // Exactly one visible frame per layer: nothing of this look can survive a frame
                // before `startFrame` or at/after `endFrame`.
                if (!draft.SetAnimationClip(layer.Id, frame.Frame, frame.Frame + 1)) { ok = false; return; }
                layerIds.Add(layer.Id);
            }
            if (layerIds.Count > 0) draft.Snapshot.Manifest.ActiveLayerId = layerIds[0];
        }, "AudioVisualizer");

        if (!ok || !edit.Commit()) return null;
        return new AudioVisualizerResult(plan.Style, plan.Bands, plan.StartFrame, plan.EndFrame, layerIds.Count, peak,
            layerIds);
    }

    /// <summary>
    /// A readable per-frame layer name: the look plus the frame number, so the timeline stack reads as
    /// "Spectrum 0042" in the layer list. <see cref="EditorDocument.ImportImage"/> appends a free
    /// number if the name is somehow taken.
    /// </summary>
    private static string LayerName(AudioVisualizerStyle style, int frame) => style switch
    {
        AudioVisualizerStyle.BottomBars => $"Spectrum {frame:0000}",
        AudioVisualizerStyle.CircularRing => $"Ring {frame:0000}",
        _ => $"Waveform {frame:0000}",
    };

    // ---- analysis ----

    /// <summary>Maps an amplitude in dBFS onto the 0–1 display level, with a 55 dB floor.</summary>
    private static double ToLevel(double amplitude)
    {
        if (!double.IsFinite(amplitude) || amplitude <= AmplitudeFloor) return 0;
        double decibels = 20.0 * Math.Log10(amplitude);
        return Math.Clamp((decibels + DynamicRangeDb) / DynamicRangeDb, 0, 1);
    }

    /// <summary>Clamps a caller's frame rate into the range the timeline itself accepts.</summary>
    private static double NormalizeFps(double fps) =>
        double.IsFinite(fps) && fps >= 1 ? Math.Min(fps, ProjectTimeline.MaxFrames) : DefaultFps;

    /// <summary>
    /// The per-frame engine: a Hann-windowed radix-2 DFT centered on the frame's own audio instant,
    /// power summed into log bands, then a per-frame peak-hold release that adapts to the frame rate
    /// so the decay feels the same at 24, 30 or 60 fps.
    /// </summary>
    private static List<AudioVisualizerFrame> AnalyzeCore(ReadOnlySpan<float> monoSamples, int sampleRate,
        int firstFrame, int frameCount, double fps, int bandCount, long sampleOffset)
    {
        var frames = new List<AudioVisualizerFrame>();
        if (monoSamples.Length < 64 || sampleRate is < 8_000 or > 384_000) return frames;
        if (firstFrame < 0 || frameCount is < 1 or > MaxVisualizerFrames || !double.IsFinite(fps) || fps < 1) return frames;

        bandCount = Math.Clamp(bandCount, MinBandCount, MaxBandCount);
        var window = new double[FftSize];
        double windowSum = 0;
        for (int i = 0; i < FftSize; i++)
        {
            window[i] = .5 - .5 * Math.Cos(2.0 * Math.PI * i / (FftSize - 1));
            windowSum += window[i];
        }

        var bandRanges = BandBinRanges(sampleRate, bandCount, FftSize);
        var plan = new FftPlan(FftSize);
        var real = new double[FftSize];
        var imaginary = new double[FftSize];
        var raw = new double[FftSize];
        var smoothed = new double[bandCount];
        double release = Math.Pow(BandRelease, DefaultFps / fps);
        // A frame's window is shortened at the edges of the file by zero padding rather than by
        // shrinking it, so every frame is measured with the same frequency resolution.
        int half = FftSize / 2;
        int waveformSegment = Math.Max(1, FftSize / WaveformPoints);

        for (int index = 0; index < frameCount; index++)
        {
            int frame = firstFrame + index;
            long start = (long)Math.Round(frame * (double)sampleRate / fps - half, MidpointRounding.AwayFromZero);
            double sumSquares = 0;
            for (int i = 0; i < FftSize; i++)
            {
                long source = start + i - sampleOffset;
                double sample = source >= 0 && source < monoSamples.Length ? monoSamples[(int)source] : 0;
                raw[i] = sample;
                sumSquares += sample * sample;
                real[i] = sample * window[i];
                imaginary[i] = 0;
            }

            plan.Forward(real, imaginary);
            var bands = new double[bandCount];
            for (int band = 0; band < bandCount; band++)
            {
                var (from, to) = bandRanges[band];
                double power = 0;
                for (int bin = from; bin <= to; bin++) power += real[bin] * real[bin] + imaginary[bin] * imaginary[bin];
                double amplitude = windowSum > 0 ? 2.0 * Math.Sqrt(power) / windowSum : 0;
                // Peak hold with an exponential release: an attack holds its value for the frame it
                // lands on, then eases down at the same per-second rate at any frame rate.
                smoothed[band] = Math.Max(ToLevel(amplitude), smoothed[band] * release);
                bands[band] = smoothed[band];
            }

            var waveform = new double[WaveformPoints];
            for (int point = 0; point < WaveformPoints; point++)
            {
                int from = point * waveformSegment;
                int to = point == WaveformPoints - 1 ? FftSize : Math.Min(FftSize, from + waveformSegment);
                if (from >= FftSize) break;
                double magnitude = 0, value = 0;
                for (int sampleIndex = from; sampleIndex < to; sampleIndex++)
                {
                    double sample = raw[sampleIndex];
                    double candidate = Math.Abs(sample);
                    if (candidate <= magnitude) continue;
                    magnitude = candidate;
                    value = sample;
                }
                waveform[point] = value;
            }

            double rms = Math.Sqrt(sumSquares / FftSize);
            frames.Add(new AudioVisualizerFrame(frame, bands, waveform, ToLevel(rms)));
        }
        return frames;
    }

    /// <summary>
    /// Splits the spectrum into equal log-spaced bands between 40 Hz and min(16 kHz, 0.45 Nyquist).
    /// Each band names the inclusive DFT bin range whose power it sums; a band narrower than one bin
    /// falls back to the single bin nearest its center, so no band is ever empty.
    /// </summary>
    private static (int From, int To)[] BandBinRanges(int sampleRate, int bandCount, int fftSize)
    {
        var ranges = new (int From, int To)[bandCount];
        double binWidth = sampleRate / (double)fftSize;
        double low = MinFrequencyHz;
        double high = Math.Min(MaxFrequencyHz, sampleRate * .45);
        if (!(high > low)) high = low * 2;
        double ratio = Math.Pow(high / low, 1.0 / bandCount);
        int maxBin = fftSize / 2;
        double edge = low;
        for (int band = 0; band < bandCount; band++)
        {
            double next = edge * ratio;
            int from = Math.Clamp((int)Math.Ceiling(edge / binWidth), 1, maxBin);
            int to = Math.Clamp((int)Math.Floor(next / binWidth), 1, maxBin);
            if (to < from)
            {
                int middle = Math.Clamp((int)Math.Round((edge + next) * .5 / binWidth), 1, maxBin);
                from = middle;
                to = middle;
            }
            ranges[band] = (from, to);
            edge = next;
        }
        return ranges;
    }

    // ---- pixels ----

    /// <summary>Whether a frame carries anything bright enough to paint.</summary>
    private static bool HasSignal(AudioVisualizerFrame frame)
    {
        if (frame.Level > RenderSilenceLevel) return true;
        foreach (double band in frame.Bands)
            if (band > RenderSilenceLevel) return true;
        foreach (double sample in frame.Waveform)
            if (Math.Abs(sample) > RenderSilenceLevel) return true;
        return false;
    }

    /// <summary>
    /// Bottom-bars look: a mirrored column per band standing on a 90% baseline. The body is a vertical
    /// gradient, the reflection under the axis is dimmer and shorter, and a hot cap marks the peak.
    /// </summary>
    private static void DrawBottomBars(Surface surface, AudioVisualizerFrame frame, in ColorRgba tint)
    {
        int width = surface.Width, height = surface.Height, count = frame.Bands.Count;
        if (count == 0) return;
        double axis = Math.Clamp(Math.Round(height * .90), 1, Math.Max(1, height - 1));
        double maxLength = Math.Max(1.0, height * .56);
        double slot = width / (double)count;
        double barWidth = Math.Max(1.0, slot * .66);
        double inset = (slot - barWidth) * .5;
        double glow = Math.Max(1.0, slot * .14);
        double capHeight = Math.Max(1.0, height * .006);
        var capColor = Brighten(tint, .62);
        for (int band = 0; band < count; band++)
        {
            double level = Clamp01(frame.Bands[band]);
            if (level <= RenderSilenceLevel) continue;
            double length = Math.Max(1.0, level * maxLength);
            double x0 = band * slot + inset, x1 = x0 + barWidth;
            double top = axis - length;
            double reflection = axis + length * .55;
            // Additive halo first: it bleeds past the bar so a hit glows instead of just growing.
            FillRect(surface, x0 - glow, top - glow, x1 + glow, axis, tint, .15 * level, additive: true);
            FillRect(surface, x0 - glow * .5, axis, x1 + glow * .5, reflection, tint, .06 * level, additive: true);
            // Solid body: dense at the baseline, hottest at the cap.
            FillVerticalBar(surface, x0, x1, top, axis, tint, .92, .55, additive: false);
            // Reflection: the mirrored half, deliberately quieter than the real bar.
            FillVerticalBar(surface, x0, x1, axis, reflection, tint, .38, .10, additive: false);
            FillRect(surface, x0, top, x1, top + capHeight, capColor, .85 * level, additive: false);
        }
    }

    /// <summary>
    /// Circular-ring look: a soft ring with a bright hairline, then one radial spike per band with an
    /// additive halo and a lit tip — the centered spectrum the TrapNation style is built on.
    /// </summary>
    private static void DrawCircularRing(Surface surface, AudioVisualizerFrame frame, in ColorRgba tint)
    {
        int width = surface.Width, height = surface.Height, count = frame.Bands.Count;
        if (count == 0) return;
        double centerX = width * .5, centerY = height * .5;
        double inner = Math.Max(2.0, Math.Min(width, height) * .17);
        double maxLength = Math.Max(2.0, Math.Min(width, height) * .30);
        double thickness = Math.Max(1.2, Math.Min(width, height) * .006);
        double sweep = 2.0 * Math.PI / count;
        var ringColor = Brighten(tint, .35);
        var glowColor = Brighten(tint, .12);

        // The core: a soft radial well behind the ring whose brightness follows the frame's loudness,
        // so the middle of the look reacts too instead of staying a hole.
        double coreRadius = inner * (.55 + .45 * Clamp01(frame.Level));
        StampDisc(surface, centerX, centerY, coreRadius, glowColor, .05 + .05 * Clamp01(frame.Level), soft: true,
            additive: true);

        int arcs = Math.Max(48, (int)Math.Ceiling(2.0 * Math.PI * inner / 1.5));
        for (int arc = 0; arc < arcs; arc++)
        {
            double angle = 2.0 * Math.PI * arc / arcs;
            double x = centerX + Math.Cos(angle) * inner, y = centerY + Math.Sin(angle) * inner;
            StampDisc(surface, x, y, thickness * 4.4, glowColor, .10, soft: true, additive: true);
            StampDisc(surface, x, y, thickness * .85, ringColor, .82, soft: false, additive: false);
        }

        var coreColor = tint;
        var hotColor = Brighten(tint, .55);
        for (int band = 0; band < count; band++)
        {
            double level = Clamp01(frame.Bands[band]);
            if (level <= RenderSilenceLevel) continue;
            double angle = -Math.PI * .5 + sweep * (band + .5);
            double cosine = Math.Cos(angle), sine = Math.Sin(angle);
            double outer = inner + Math.Max(thickness, level * maxLength);
            for (double radius = inner; radius < outer; radius += Math.Max(.8, thickness * 1.2))
                StampDisc(surface, centerX + cosine * radius, centerY + sine * radius, thickness * 3.6, glowColor,
                    .07 * level, soft: true, additive: true);
            for (double radius = inner; radius < outer; radius += Math.Max(.6, thickness * .55))
                StampDisc(surface, centerX + cosine * radius, centerY + sine * radius, thickness * .8, coreColor, .92,
                    soft: false, additive: false);
            StampDisc(surface, centerX + cosine * outer, centerY + sine * outer, thickness * 2.4, hotColor, .6 * level,
                soft: true, additive: true);
        }
    }

    /// <summary>
    /// Glow-waveform look: the mono trace stretched across the frame, three additive halo passes under a
    /// white-hot anti-aliased core. The amplitude follows the samples, so quiet passages flatten
    /// instead of disappearing into a straight line.
    /// </summary>
    private static void DrawGlowWaveform(Surface surface, AudioVisualizerFrame frame, in ColorRgba tint)
    {
        int width = surface.Width, height = surface.Height, points = frame.Waveform.Count;
        if (width < 2 || points < 2) return;
        double amplitude = height * .32;
        double centerY = height * .5;
        var xs = new double[width];
        var ys = new double[width];
        for (int x = 0; x < width; x++)
        {
            double position = x / (double)(width - 1) * (points - 1);
            int low = (int)position;
            int high = Math.Min(points - 1, low + 1);
            double fraction = position - low;
            double sample = frame.Waveform[low] + (frame.Waveform[high] - frame.Waveform[low]) * fraction;
            xs[x] = x + .5;
            ys[x] = centerY + Math.Clamp(sample, -1, 1) * amplitude;
        }

        double energy = Math.Max(frame.Level, .2);
        var glowColor = Brighten(tint, .1);
        // Three additive halos of decreasing size, then the anti-aliased core: a wide ambient bloom,
        // a tight neon falloff and a white-hot trace a viewer reads as the waveform itself.
        FillRect(surface, 0, centerY - height * .06, width, centerY + height * .06, glowColor, .02 + .02 * energy,
            additive: true);
        StrokePolyline(surface, xs, ys, Math.Max(3.0, height * .09), glowColor, .018 + .02 * energy,
            soft: true, additive: true);
        StrokePolyline(surface, xs, ys, Math.Max(2.0, height * .035), glowColor, .05 + .04 * energy,
            soft: true, additive: true);
        StrokePolyline(surface, xs, ys, Math.Max(1.4, height * .011), glowColor, .10 + .06 * energy,
            soft: true, additive: true);
        StrokePolyline(surface, xs, ys, Math.Max(.9, height * .0035), Brighten(tint, .6), .95,
            soft: false, additive: false);
    }

    /// <summary>A pixel that is part of a solid shape: source-over on premultiplied RGBA.</summary>
    private static void BlendOver(Surface surface, int x, int y, in ColorRgba color, double alpha)
    {
        if ((uint)x >= (uint)surface.Width || (uint)y >= (uint)surface.Height) return;
        if (!(alpha > .001)) return;
        if (alpha > 1) alpha = 1;
        int sourceAlpha = (int)Math.Round(alpha * 255, MidpointRounding.AwayFromZero);
        if (sourceAlpha <= 0) return;
        int inverse = 255 - sourceAlpha;
        int offset = y * surface.Stride + x * 4;
        var pixels = surface.Pixels;
        pixels[offset] = (byte)Math.Min(255,
            (int)Math.Round(color.Red * sourceAlpha) + pixels[offset] * inverse / 255);
        pixels[offset + 1] = (byte)Math.Min(255,
            (int)Math.Round(color.Green * sourceAlpha) + pixels[offset + 1] * inverse / 255);
        pixels[offset + 2] = (byte)Math.Min(255,
            (int)Math.Round(color.Blue * sourceAlpha) + pixels[offset + 2] * inverse / 255);
        pixels[offset + 3] = (byte)Math.Min(255, sourceAlpha + pixels[offset + 3] * inverse / 255);
    }

    /// <summary>A pixel that is part of a glow: energy is added instead of covered.</summary>
    private static void AddGlow(Surface surface, int x, int y, in ColorRgba color, double alpha)
    {
        if ((uint)x >= (uint)surface.Width || (uint)y >= (uint)surface.Height) return;
        if (!(alpha > .001)) return;
        if (alpha > 1) alpha = 1;
        int sourceAlpha = (int)Math.Round(alpha * 255, MidpointRounding.AwayFromZero);
        if (sourceAlpha <= 0) return;
        int offset = y * surface.Stride + x * 4;
        var pixels = surface.Pixels;
        pixels[offset] = (byte)Math.Min(255,
            pixels[offset] + (int)Math.Round(color.Red * sourceAlpha));
        pixels[offset + 1] = (byte)Math.Min(255,
            pixels[offset + 1] + (int)Math.Round(color.Green * sourceAlpha));
        pixels[offset + 2] = (byte)Math.Min(255,
            pixels[offset + 2] + (int)Math.Round(color.Blue * sourceAlpha));
        pixels[offset + 3] = (byte)Math.Min(255, pixels[offset + 3] + sourceAlpha);
    }

    /// <summary>An anti-aliased axis-aligned rectangle, filled with one coverage.</summary>
    private static void FillRect(Surface surface, double x0, double y0, double x1, double y1, in ColorRgba color,
        double alpha, bool additive)
    {
        if (!(x1 > x0) || !(y1 > y0) || !(alpha > 0)) return;
        if (x1 <= 0 || y1 <= 0 || x0 >= surface.Width || y0 >= surface.Height) return;
        int left = Math.Max(0, (int)Math.Floor(x0));
        int right = Math.Min(surface.Width - 1, (int)Math.Ceiling(x1) - 1);
        int top = Math.Max(0, (int)Math.Floor(y0));
        int bottom = Math.Min(surface.Height - 1, (int)Math.Ceiling(y1) - 1);
        for (int y = top; y <= bottom; y++)
        {
            double vertical = Math.Max(0, Math.Min(y + 1.0, y1) - Math.Max(y, y0));
            if (vertical <= 0) continue;
            for (int x = left; x <= right; x++)
            {
                double horizontal = Math.Max(0, Math.Min(x + 1.0, x1) - Math.Max(x, x0));
                if (horizontal <= 0) continue;
                double coverage = alpha * horizontal * vertical;
                if (additive) AddGlow(surface, x, y, color, coverage);
                else BlendOver(surface, x, y, color, coverage);
            }
        }
    }

    /// <summary>An anti-aliased vertical column whose alpha runs from <paramref name="alphaTop"/> to <paramref name="alphaBottom"/>.</summary>
    private static void FillVerticalBar(Surface surface, double x0, double x1, double top, double bottom,
        in ColorRgba color, double alphaTop, double alphaBottom, bool additive)
    {
        if (!(x1 > x0) || !(bottom > top)) return;
        if (x1 <= 0 || x0 >= surface.Width || bottom <= 0 || top >= surface.Height) return;
        int left = Math.Max(0, (int)Math.Floor(x0));
        int right = Math.Min(surface.Width - 1, (int)Math.Ceiling(x1) - 1);
        int firstRow = Math.Max(0, (int)Math.Floor(top));
        int lastRow = Math.Min(surface.Height - 1, (int)Math.Ceiling(bottom) - 1);
        double height = bottom - top;
        for (int y = firstRow; y <= lastRow; y++)
        {
            double vertical = Math.Max(0, Math.Min(y + 1.0, bottom) - Math.Max(y, top));
            if (vertical <= 0) continue;
            double position = Math.Clamp((y + .5 - top) / height, 0, 1);
            double alpha = alphaTop + (alphaBottom - alphaTop) * position;
            if (!(alpha > 0)) continue;
            for (int x = left; x <= right; x++)
            {
                double horizontal = Math.Max(0, Math.Min(x + 1.0, x1) - Math.Max(x, x0));
                if (horizontal <= 0) continue;
                double coverage = alpha * horizontal * vertical;
                if (additive) AddGlow(surface, x, y, color, coverage);
                else BlendOver(surface, x, y, color, coverage);
            }
        }
    }

    /// <summary>
    /// An anti-aliased round stamp. A hard stamp is used to draw a continuous bar or trace; a soft
    /// stamp falls off with the square of the normalized radius and is what every halo is made of.
    /// </summary>
    private static void StampDisc(Surface surface, double centerX, double centerY, double radius,
        in ColorRgba color, double alpha, bool soft, bool additive)
    {
        if (!(radius > 0) || !(alpha > 0)) return;
        int left = Math.Max(0, (int)Math.Floor(centerX - radius - 1));
        int right = Math.Min(surface.Width - 1, (int)Math.Ceiling(centerX + radius + 1));
        int top = Math.Max(0, (int)Math.Floor(centerY - radius - 1));
        int bottom = Math.Min(surface.Height - 1, (int)Math.Ceiling(centerY + radius + 1));
        for (int y = top; y <= bottom; y++)
        {
            double deltaY = y + .5 - centerY;
            for (int x = left; x <= right; x++)
            {
                double deltaX = x + .5 - centerX;
                double distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
                double coverage;
                if (soft)
                {
                    double falloff = 1.0 - distance / radius;
                    if (falloff <= 0) continue;
                    coverage = falloff * falloff;
                }
                else
                {
                    coverage = Math.Clamp(radius + .5 - distance, 0, 1);
                    if (coverage <= 0) continue;
                }
                if (additive) AddGlow(surface, x, y, color, alpha * coverage);
                else BlendOver(surface, x, y, color, alpha * coverage);
            }
        }
    }

    /// <summary>Stamps a round brush along a polyline, stepping by the brush size so the stroke is continuous.</summary>
    private static void StrokePolyline(Surface surface, ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, double radius,
        in ColorRgba color, double alpha, bool soft, bool additive)
    {
        if (xs.Length < 2 || ys.Length < 2) return;
        double step = Math.Max(.75, radius * (soft ? 1.1 : .6));
        for (int index = 0; index < xs.Length - 1; index++)
        {
            double deltaX = xs[index + 1] - xs[index], deltaY = ys[index + 1] - ys[index];
            double distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
            int steps = Math.Max(1, (int)Math.Ceiling(distance / step));
            for (int stepIndex = 0; stepIndex < steps; stepIndex++)
            {
                double amount = stepIndex / (double)steps;
                StampDisc(surface, xs[index] + deltaX * amount, ys[index] + deltaY * amount, radius, color, alpha,
                    soft, additive);
            }
        }
        StampDisc(surface, xs[^1], ys[^1], radius, color, alpha, soft, additive);
    }

    /// <summary>Moves a color toward white by <paramref name="amount"/>; the alpha is kept.</summary>
    private static ColorRgba Brighten(in ColorRgba color, double amount) => new(
        color.Red + (1.0 - color.Red) * amount,
        color.Green + (1.0 - color.Green) * amount,
        color.Blue + (1.0 - color.Blue) * amount,
        color.Alpha);

    private static double Clamp01(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    // ---- RIFF reading ----

    private readonly record struct WavFormat(int SampleRate, int Channels, int BitsPerSample, bool IsFloat,
        int DataOffset, int DataLength);

    /// <summary>
    /// Walks the RIFF chunk list. Unknown chunks are skipped with their pad byte, a size that runs
    /// past the file is rejected instead of trusted, and WAVE_FORMAT_EXTENSIBLE resolves to its
    /// sub-format GUID.
    /// </summary>
    private static bool TryParseWav(ReadOnlySpan<byte> wav, out WavFormat format)
    {
        format = default;
        if (wav.Length < 44 || !ChunkIs(wav, 0, "RIFF") || !ChunkIs(wav, 8, "WAVE")) return false;

        int formatTag = 0, channels = 1, sampleRate = 44_100, bitsPerSample = 16;
        int dataOffset = -1, dataLength = 0;
        bool haveFormat = false;

        int position = 12;
        while (position + 8 <= wav.Length)
        {
            int size = BinaryPrimitives.ReadInt32LittleEndian(wav.Slice(position + 4, 4));
            if (size < 0) break;
            int payload = position + 8;
            if (size > wav.Length - payload) break;

            if (ChunkIs(wav, position, "fmt "))
            {
                if (size < 16) return false;
                formatTag = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(payload, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(payload + 2, 2));
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(wav.Slice(payload + 4, 4));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(payload + 14, 2));
                if (formatTag == 0xFFFE)
                {
                    // WAVE_FORMAT_EXTENSIBLE: the sub-format GUID starts with the classic tag.
                    if (size < 40) return false;
                    formatTag = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(payload + 24, 2));
                }
                haveFormat = true;
            }
            else if (ChunkIs(wav, position, "data"))
            {
                dataOffset = payload;
                dataLength = size;
            }

            position = payload + size + (size & 1);
        }

        if (!haveFormat || dataOffset < 0 || dataLength <= 0) return false;
        if (formatTag is not (1 or 3) || channels is < 1 or > MaxChannels) return false;
        if (sampleRate is < 8_000 or > 384_000) return false;
        if (bitsPerSample is not (8 or 16 or 24 or 32) || formatTag == 3 && bitsPerSample != 32) return false;
        int frameStride = channels * (bitsPerSample / 8);
        if (frameStride <= 0 || dataLength / frameStride < 64) return false;

        format = new WavFormat(sampleRate, channels, bitsPerSample, formatTag == 3, dataOffset, dataLength);
        return true;
    }

    /// <summary>
    /// Parses and downmixes a WAV to mono. Decoding starts at <paramref name="skipSamples"/> and reads
    /// at most <paramref name="maxSamples"/> frames, so a caller that needs one range of a long file
    /// does not pay for the rest of it; the reported offset says where the returned slice begins.
    /// </summary>
    private static bool TryDecodeMono(ReadOnlySpan<byte> wav, int maxSamples, long skipSamples,
        out float[] monoSamples, out int sampleRate, out long sampleOffset)
    {
        monoSamples = [];
        sampleRate = 0;
        sampleOffset = 0;
        if (!TryParseWav(wav, out var format)) return false;
        sampleRate = format.SampleRate;
        int bytesPerSample = format.BitsPerSample / 8;
        int frameStride = bytesPerSample * format.Channels;
        long available = format.DataLength / frameStride;
        if (skipSamples < 0 || skipSamples > available) return false;
        long requested = Math.Min(available - skipSamples,
            maxSamples == int.MaxValue ? available - skipSamples : Math.Max(64, maxSamples));
        requested = Math.Min(requested, MaxDecodedSamples);
        if (requested < 64) return false;
        int sampleCount = (int)requested;
        long firstByte = format.DataOffset + skipSamples * frameStride;
        if (firstByte > (long)wav.Length - (long)sampleCount * frameStride) return false;

        var samples = new float[sampleCount];
        var data = wav[(int)firstByte..];
        sampleOffset = skipSamples;
        for (int i = 0; i < sampleCount; i++)
        {
            double sum = 0;
            int baseOffset = i * frameStride;
            for (int channel = 0; channel < format.Channels; channel++)
            {
                int offset = baseOffset + channel * bytesPerSample;
                if (format.IsFloat)
                {
                    float value = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(offset, 4));
                    sum += float.IsFinite(value) ? value : 0;
                }
                else if (format.BitsPerSample == 8)
                {
                    sum += (data[offset] - 128) / 128.0;
                }
                else if (format.BitsPerSample == 16)
                {
                    sum += BinaryPrimitives.ReadInt16LittleEndian(data.Slice(offset, 2)) / 32768.0;
                }
                else if (format.BitsPerSample == 24)
                {
                    int value = data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16;
                    if ((value & 0x800000) != 0) value -= 0x1000000;
                    sum += value / 8388608.0;
                }
                else
                {
                    sum += BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4)) / 2147483648.0;
                }
            }
            samples[i] = (float)Math.Clamp(sum / format.Channels, -1.0, 1.0);
        }
        monoSamples = samples;
        return true;
    }

    /// <summary>
    /// Reads only the part of a WAV file a frame range needs: the slice starts a window before the range's
    /// first instant instead of at sample zero, so a range deep inside a long track costs one range, not
    /// the whole file.
    /// </summary>
    private static bool TryReadMonoWavForFrames(string wavPath, double fps, int startFrame, int endFrame,
        out float[] monoSamples, out int sampleRate, out long sampleOffset)
    {
        monoSamples = [];
        sampleRate = 0;
        sampleOffset = 0;
        if (string.IsNullOrWhiteSpace(wavPath) || !double.IsFinite(fps) || fps < 1) return false;
        byte[] bytes;
        try
        {
            var info = new FileInfo(wavPath);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxWavBytes) return false;
            bytes = File.ReadAllBytes(wavPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or SecurityException)
        {
            return false;
        }

        if (!TryParseWav(bytes, out var format)) return false;
        long first = (long)Math.Floor(startFrame / fps * format.SampleRate) - FftSize;
        long skip = Math.Max(0, first);
        long needed = (long)Math.Ceiling(endFrame / fps * format.SampleRate) + FftSize - skip;
        int maxSamples = (int)Math.Clamp(needed, 64, MaxDecodedSamples);
        return TryDecodeMono(bytes, maxSamples, skip, out monoSamples, out sampleRate, out sampleOffset);
    }

    private static bool ChunkIs(ReadOnlySpan<byte> wav, int offset, string id) =>
        offset + 4 <= wav.Length && wav[offset] == (byte)id[0] && wav[offset + 1] == (byte)id[1]
        && wav[offset + 2] == (byte)id[2] && wav[offset + 3] == (byte)id[3];

    // ---- DFT ----

    /// <summary>
    /// An in-place iterative radix-2 DFT. The bit-reversal table and the twiddles are built once per
    /// analysis, so a 600-frame pass pays for them once and then only ~22 thousand butterflies a frame.
    /// </summary>
    private sealed class FftPlan
    {
        private readonly int size;
        private readonly int[] reversed;
        private readonly double[] cosines;
        private readonly double[] sines;

        public FftPlan(int size)
        {
            this.size = size;
            reversed = new int[size];
            int bits = 0;
            while (1 << bits < size) bits++;
            for (int value = 0; value < size; value++)
            {
                int mirrored = 0;
                for (int bit = 0; bit < bits; bit++)
                    if ((value & 1 << bit) != 0) mirrored |= 1 << (bits - 1 - bit);
                reversed[value] = mirrored;
            }
            int half = size / 2;
            cosines = new double[half];
            sines = new double[half];
            for (int index = 0; index < half; index++)
            {
                double angle = 2.0 * Math.PI * index / size;
                cosines[index] = Math.Cos(angle);
                sines[index] = Math.Sin(angle);
            }
        }

        public void Forward(Span<double> real, Span<double> imaginary)
        {
            for (int index = 0; index < size; index++)
            {
                int mirrored = reversed[index];
                if (mirrored <= index) continue;
                (real[index], real[mirrored]) = (real[mirrored], real[index]);
                (imaginary[index], imaginary[mirrored]) = (imaginary[mirrored], imaginary[index]);
            }

            for (int length = 2; length <= size; length <<= 1)
            {
                int half = length >> 1, stride = size / length;
                for (int start = 0; start < size; start += length)
                {
                    for (int offset = 0; offset < half; offset++)
                    {
                        int twiddle = offset * stride;
                        double cosine = cosines[twiddle], sine = sines[twiddle];
                        int even = start + offset, odd = even + half;
                        double oddReal = real[odd] * cosine + imaginary[odd] * sine;
                        double oddImaginary = imaginary[odd] * cosine - real[odd] * sine;
                        real[odd] = real[even] - oddReal;
                        imaginary[odd] = imaginary[even] - oddImaginary;
                        real[even] += oddReal;
                        imaginary[even] += oddImaginary;
                    }
                }
            }
        }
    }
}
