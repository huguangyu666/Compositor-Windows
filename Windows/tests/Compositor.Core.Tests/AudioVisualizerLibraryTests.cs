using System.Buffers.Binary;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The native audio visualizer: the WAV reader's PCM and IEEE-float layouts, the DFT band analysis
/// and its frame-rate-aware release, the three <see cref="AudioVisualizerStyle"/> renders (including
/// that silence paints nothing), the closed one-frame clips <c>ApplyVisualizer</c> writes, the exact
/// composite outside the applied range, one-undo restoration, and every refusal path.
/// </summary>
public sealed class AudioVisualizerLibraryTests
{
    private const int SampleRate = 44_100;

    // ---- analysis ----

    [Fact]
    public void EveryStyleRendersOpaquePremultipliedPixelsForALoudTone()
    {
        var frames = AudioVisualizerLibrary.AnalyzeFromPcm(LoudTrack(2.0), SampleRate, 0, 2);
        Assert.Equal(2, frames.Count);
        Assert.True(frames[0].Bands.Max() > .5, "a loud tone must fill at least one band");
        Assert.True(frames[0].Level > .5);

        foreach (var style in Enum.GetValues<AudioVisualizerStyle>())
        {
            var surface = AudioVisualizerLibrary.RenderFrame(frames[0], style, 160, 120, new ColorRgba(.2, .9, 1));
            int visible = CountVisible(surface);
            Assert.True(visible > 60, $"{style} drew only {visible} visible pixels");
            AssertPremultiplied(surface);
        }
    }

    [Fact]
    public void SilentAudioRendersNothingWhileALoudToneStandsFarAboveTheBaseline()
    {
        var silent = AudioVisualizerLibrary.AnalyzeFromPcm(new float[SampleRate], SampleRate, 0, 1)[0];
        var loud = AudioVisualizerLibrary.AnalyzeFromPcm(LoudTrack(1.0), SampleRate, 0, 1)[0];

        Assert.Equal(0, silent.Bands.Max());
        Assert.Equal(0, silent.Level);
        Assert.Equal(0, CountVisible(AudioVisualizerLibrary.RenderFrame(silent, AudioVisualizerStyle.BottomBars, 160, 120)));

        var loudSurface = AudioVisualizerLibrary.RenderFrame(loud, AudioVisualizerStyle.BottomBars, 160, 120);
        Assert.True(CountVisible(loudSurface) > 500, "a loud tone must paint a real spectrum");
        int top = TopmostVisibleRow(loudSurface);
        Assert.True(top < loudSurface.Height * .6,
            $"the loudest bar should reach above 60% of the canvas, its top is row {top}");
    }

    [Fact]
    public void AnalysisSamplesTheFramesOwnInstantSoALaterToneOnlyAppearsLater()
    {
        var pcm = new float[SampleRate * 2];
        WriteTone(pcm, 1.0, 2.0, 440, .8);

        var frames = AudioVisualizerLibrary.AnalyzeFromPcm(pcm, SampleRate, 0, 60);

        Assert.Equal(60, frames.Count);
        Assert.True(frames[10].Bands.Max() < .05);
        Assert.True(frames[45].Bands.Max() > .5);
        Assert.True(frames[45].Level > .5);
    }

    [Fact]
    public void BandsHoldTheirPeakThenReleaseInSteps()
    {
        var pcm = new float[SampleRate * 2];
        WriteTone(pcm, 0.0, 1.0, 1_000, .8);

        var frames = AudioVisualizerLibrary.AnalyzeFromPcm(pcm, SampleRate, 0, 60);
        double onTone = frames[29].Bands.Max();
        double justAfter = frames[33].Bands.Max();
        double later = frames[40].Bands.Max();

        Assert.True(onTone > .6);
        Assert.True(justAfter < onTone, "the band must start releasing after the tone stops");
        Assert.True(later < justAfter, "the release must keep falling frame by frame");
        Assert.InRange(later, 0, justAfter);
    }

    [Fact]
    public void BandCountIsClampedAndAnalysisIsDeterministic()
    {
        var pcm = LoudTrack(1.0);

        var few = AudioVisualizerLibrary.AnalyzeFromPcm(pcm, SampleRate, 0, 1, bandCount: 1);
        var many = AudioVisualizerLibrary.AnalyzeFromPcm(pcm, SampleRate, 0, 1, bandCount: 200);

        Assert.Equal(AudioVisualizerLibrary.MinBandCount, Assert.Single(few).Bands.Count);
        Assert.Equal(AudioVisualizerLibrary.MaxBandCount, Assert.Single(many).Bands.Count);

        var again = AudioVisualizerLibrary.AnalyzeFromPcm(pcm, SampleRate, 0, 1, bandCount: 1);
        Assert.Equal(few[0].Frame, again[0].Frame);
        Assert.Equal(few[0].Bands, again[0].Bands);
        Assert.Equal(few[0].Waveform, again[0].Waveform);

        var first = AudioVisualizerLibrary.RenderFrame(few[0], AudioVisualizerStyle.BottomBars, 64, 48);
        var second = AudioVisualizerLibrary.RenderFrame(few[0], AudioVisualizerStyle.BottomBars, 64, 48);
        Assert.True(first.Pixels.SequenceEqual(second.Pixels), "the same frame must render byte-identically");
    }

    [Fact]
    public void UnusableAudioAndRatesReturnNoFrames()
    {
        Assert.Empty(AudioVisualizerLibrary.AnalyzeFromPcm([], SampleRate, 0, 1));
        Assert.Empty(AudioVisualizerLibrary.AnalyzeFromPcm(new float[32], SampleRate, 0, 1));
        Assert.Empty(AudioVisualizerLibrary.AnalyzeFromPcm(Pcm(), 1_000, 0, 1));
        Assert.Empty(AudioVisualizerLibrary.AnalyzeFromPcm(Pcm(), SampleRate, -1, 1));
        Assert.Empty(AudioVisualizerLibrary.AnalyzeFromPcm(Pcm(), SampleRate, 0, 0));
        Assert.Empty(AudioVisualizerLibrary.AnalyzeFromPcm(Pcm(), SampleRate, 0,
            AudioVisualizerLibrary.MaxVisualizerFrames + 1));
        // A non-positive or non-finite rate falls back to 30 fps rather than producing nothing.
        Assert.Single(AudioVisualizerLibrary.AnalyzeFromPcm(Pcm(), SampleRate, 0, 1, fps: 0));
        Assert.Single(AudioVisualizerLibrary.AnalyzeFromPcm(Pcm(), SampleRate, 0, 1, fps: double.NaN));
    }

    // ---- rendering guards ----

    [Fact]
    public void RenderingRejectsUnusableFramesStylesColorsAndSizes()
    {
        var frame = AudioVisualizerLibrary.AnalyzeFromPcm(LoudTrack(1.0), SampleRate, 0, 1)[0];

        Assert.Throws<ArgumentNullException>(() =>
            AudioVisualizerLibrary.RenderFrame(null!, AudioVisualizerStyle.BottomBars, 16, 16));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioVisualizerLibrary.RenderFrame(frame, (AudioVisualizerStyle)99, 16, 16));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioVisualizerLibrary.RenderFrame(frame, AudioVisualizerStyle.BottomBars, 0, 16));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioVisualizerLibrary.RenderFrame(frame, AudioVisualizerStyle.BottomBars, 16, 16, new ColorRgba(-.1, 0, 0)));
    }

    // ---- authoring ----

    [Fact]
    public void ApplyWritesOneClosedClipPerFrameAndOneUndoRestoresTheProject()
    {
        var scene = VisualizerScene(out _);
        string before = ManifestJson.Serialize(scene.Snapshot.Manifest);
        Guid history = scene.CurrentHistoryId;
        int layersBefore = scene.Snapshot.Manifest.Layers.Count;

        var result = AudioVisualizerLibrary.ApplyVisualizerFromPcm(scene, LoudTrack(2.0), SampleRate,
            AudioVisualizerStyle.CircularRing, 10, 14, bandCount: 24);

        Assert.NotNull(result);
        Assert.Equal(AudioVisualizerStyle.CircularRing, result.Style);
        Assert.Equal(10, result.StartFrame);
        Assert.Equal(14, result.EndFrame);
        Assert.Equal(24, result.BandCount);
        Assert.Equal(4, result.LayerCount);
        Assert.Equal(4, result.LayerIds.Count);
        Assert.True(result.PeakLevel > 0);
        Assert.Equal(layersBefore + 4, scene.Snapshot.Manifest.Layers.Count);

        var timeline = scene.Snapshot.Manifest.Timeline!;
        for (int index = 0; index < result.LayerIds.Count; index++)
        {
            var track = timeline.Tracks.Single(candidate => candidate.LayerId == result.LayerIds[index]);
            Assert.Equal(10 + index, track.InFrame);
            Assert.Equal(11 + index, track.OutFrame);
            // The clip is the only visibility gate; no key may leak outside it.
            foreach (var property in Enum.GetValues<AnimationProperty>())
                Assert.Empty(track.Keys(property));
            Assert.Contains(scene.Snapshot.Images[result.LayerIds[index]].Pixels, value => value != 0);
        }

        ProjectValidator.Validate(scene.Snapshot.Manifest);
        Assert.Equal(result.LayerIds[0], scene.Snapshot.Manifest.ActiveLayerId!.Value);

        Assert.NotEqual(history, scene.CurrentHistoryId);
        Assert.True(scene.Undo());
        Assert.Equal(history, scene.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(scene.Snapshot.Manifest));
    }

    [Fact]
    public void FramesOutsideTheAppliedRangeCompositeExactlyAsBefore()
    {
        var scene = VisualizerScene(out _);
        var baseline = scene.Snapshot;
        byte[] beforeFirst = RenderFramePixels(baseline, 9);
        byte[] beforeLast = RenderFramePixels(baseline, 14);
        byte[] beforeInside = RenderFramePixels(baseline, 10);

        Assert.NotNull(AudioVisualizerLibrary.ApplyVisualizerFromPcm(scene, LoudTrack(2.0), SampleRate,
            AudioVisualizerStyle.GlowWaveform, 10, 14));

        Assert.True(beforeFirst.SequenceEqual(RenderFramePixels(scene.Snapshot, 9)),
            "the frame before startFrame must not change");
        Assert.True(beforeLast.SequenceEqual(RenderFramePixels(scene.Snapshot, 14)),
            "the frame at endFrame must not change");
        Assert.False(beforeInside.SequenceEqual(RenderFramePixels(scene.Snapshot, 10)),
            "the first authored frame must paint the waveform");
    }

    [Fact]
    public void ApplyCreatesTheTimelineWhenTheDocumentHasNone()
    {
        var scene = EditorDocument.Create(80, 48);
        Assert.Null(scene.Snapshot.Manifest.Timeline);

        var result = AudioVisualizerLibrary.ApplyVisualizerFromPcm(scene, LoudTrack(1.0), SampleRate,
            AudioVisualizerStyle.BottomBars, 0, 5);

        Assert.NotNull(result);
        Assert.Equal(5, result.LayerCount);
        var timeline = scene.Snapshot.Manifest.Timeline!;
        Assert.Equal(5, timeline.DurationFrames);
        Assert.Equal(30, timeline.FramesPerSecond);
        ProjectValidator.Validate(scene.Snapshot.Manifest);
    }

    [Fact]
    public void InvalidArgumentsAreRefusedWithoutTouchingTheDocument()
    {
        var scene = VisualizerScene(out _);
        string before = ManifestJson.Serialize(scene.Snapshot.Manifest);
        float[] pcm = LoudTrack(2.0);

        Assert.Null(AudioVisualizerLibrary.ApplyVisualizerFromPcm(scene, pcm, SampleRate,
            AudioVisualizerStyle.BottomBars, 10, 10));
        Assert.Null(AudioVisualizerLibrary.ApplyVisualizerFromPcm(scene, pcm, SampleRate,
            AudioVisualizerStyle.BottomBars, -1, 10));
        Assert.Null(AudioVisualizerLibrary.ApplyVisualizerFromPcm(scene, pcm, SampleRate,
            AudioVisualizerStyle.BottomBars, 0, AudioVisualizerLibrary.MaxVisualizerFrames + 1));
        Assert.Null(AudioVisualizerLibrary.ApplyVisualizerFromPcm(scene, pcm, SampleRate,
            (AudioVisualizerStyle)99, 0, 10));
        Assert.Null(AudioVisualizerLibrary.ApplyVisualizerFromPcm(scene, pcm, SampleRate,
            AudioVisualizerStyle.BottomBars, 0, 10, color: new ColorRgba(double.NaN, 0, 0)));
        Assert.Null(AudioVisualizerLibrary.ApplyVisualizerFromPcm(scene, pcm, SampleRate,
            AudioVisualizerStyle.BottomBars, 0, 10, color: new ColorRgba(2, 0, 0)));
        // A silent range would only cost the pixel budget, so it is refused instead.
        Assert.Null(AudioVisualizerLibrary.ApplyVisualizerFromPcm(scene, new float[SampleRate], SampleRate,
            AudioVisualizerStyle.BottomBars, 0, 10));
        Assert.Null(AudioVisualizerLibrary.ApplyVisualizer(scene, Path.Combine(AppContext.BaseDirectory, "missing.wav"),
            AudioVisualizerStyle.BottomBars, 0, 10));
        Assert.Null(AudioVisualizerLibrary.ApplyVisualizer(scene, "", AudioVisualizerStyle.BottomBars, 0, 10));
        Assert.Throws<ArgumentNullException>(() => AudioVisualizerLibrary.ApplyVisualizerFromPcm(null!, pcm, SampleRate,
            AudioVisualizerStyle.BottomBars, 0, 10));
        Assert.Throws<ArgumentNullException>(() => AudioVisualizerLibrary.ApplyVisualizer(null!, "bgm.wav",
            AudioVisualizerStyle.BottomBars, 0, 10));

        Assert.Equal(before, ManifestJson.Serialize(scene.Snapshot.Manifest));
        Assert.Single(scene.Snapshot.Manifest.Layers);
        Assert.Empty(scene.Snapshot.Manifest.Timeline!.Tracks);
    }

    // ---- WAV reading ----

    [Fact]
    public void WavReaderDecodesSixteenBitPcmFloatAndStereoFiles()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "audio-visualizer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            float[] source = LoudTrack(2.0);
            float[] mono = Scratch(0.5);
            for (int i = 0; i < mono.Length; i++) mono[i] = (float)(.6 * Math.Sin(2 * Math.PI * 330 * i / SampleRate));

            string pcmPath = Path.Combine(directory, "pcm16.wav");
            File.WriteAllBytes(pcmPath, RiffWav(mono, SampleRate, channels: 1, bitsPerSample: 16, audioFormat: 1));
            Assert.True(AudioVisualizerLibrary.TryReadMonoWav(pcmPath, out var decodedPcm, out int pcmRate));
            Assert.Equal(SampleRate, pcmRate);
            Assert.Equal(mono.Length, decodedPcm.Length);
            for (int i = 0; i < 1_024; i++)
                Assert.InRange(Math.Abs(decodedPcm[i] - mono[i]), 0, 1.0 / 16_000);

            string floatPath = Path.Combine(directory, "float32.wav");
            File.WriteAllBytes(floatPath, RiffWav(mono, SampleRate, channels: 1, bitsPerSample: 32, audioFormat: 3));
            Assert.True(AudioVisualizerLibrary.TryReadMonoWav(floatPath, out var decodedFloat, out _));
            for (int i = 0; i < 1_024; i++) Assert.Equal(mono[i], decodedFloat[i], 6);

            string stereoPath = Path.Combine(directory, "stereo16.wav");
            File.WriteAllBytes(stereoPath, RiffWav(Interleave(mono, 2), SampleRate, channels: 2, bitsPerSample: 16, audioFormat: 1));
            Assert.True(AudioVisualizerLibrary.TryReadMonoWav(stereoPath, out var decodedStereo, out _));
            Assert.Equal(mono.Length, decodedStereo.Length);
            for (int i = 0; i < 1_024; i++)
                Assert.InRange(Math.Abs(decodedStereo[i] - mono[i]), 0, 1.0 / 16_000);

            var scene = VisualizerScene(out _);
            var result = AudioVisualizerLibrary.ApplyVisualizer(scene, pcmPath, AudioVisualizerStyle.BottomBars, 0, 6);
            Assert.NotNull(result);
            Assert.Equal(6, result.LayerCount);
            ProjectValidator.Validate(scene.Snapshot.Manifest);

            // Malformed bytes and a missing path are ordinary negative answers, not exceptions.
            Assert.False(AudioVisualizerLibrary.TryDecodeMonoWav(new byte[43], out _, out _));
            Assert.False(AudioVisualizerLibrary.TryDecodeMonoWav(System.Text.Encoding.ASCII.GetBytes("NOT A WAV FILE"), out _, out _));
            Assert.False(AudioVisualizerLibrary.TryReadMonoWav(Path.Combine(directory, "missing.wav"), out _, out _));
            Assert.False(AudioVisualizerLibrary.TryReadMonoWav(directory, out _, out _));
            Assert.Null(AudioVisualizerLibrary.ApplyVisualizer(scene, Path.Combine(directory, "missing.wav"),
                AudioVisualizerStyle.BottomBars, 0, 6));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WavReaderAuthorsARangeDeepInsideALongTrack()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "audio-visualizer-late-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            const int rate = 8_000, fps = 8;
            // 310 seconds of silence with one tone across the authored range at 300 s: a reader that
            // decoded from sample zero would need 2.4 million samples to reach it and would still be
            // right, so the point of the test is that the slice is bounded to the range's own instant.
            var pcm = new float[310 * rate];
            WriteTone(pcm, 299.9, 301.0, 440, .8, rate);
            string path = Path.Combine(directory, "late.wav");
            File.WriteAllBytes(path, RiffWav(pcm, rate, channels: 1, bitsPerSample: 16, audioFormat: 1));

            var scene = EditorDocument.Create(32, 24);
            Assert.True(scene.SetAnimationSettings(3_000, fps, true));

            var result = AudioVisualizerLibrary.ApplyVisualizer(scene, path, AudioVisualizerStyle.BottomBars, 2_400, 2_405);

            Assert.NotNull(result);
            Assert.Equal(5, result.LayerCount);
            ProjectValidator.Validate(scene.Snapshot.Manifest);
            Assert.All(result.LayerIds, id => Assert.Contains(scene.Snapshot.Images[id].Pixels, value => value != 0));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    // ---- document fixtures ----

    private static EditorDocument VisualizerScene(out Guid backgroundId)
    {
        var scene = EditorDocument.Create(96, 64);
        Assert.True(scene.SetAnimationSettings(120, 30, true));
        backgroundId = scene.Snapshot.Manifest.Layers[0].Id;
        return scene;
    }

    private static byte[] RenderFramePixels(ProjectSnapshot snapshot, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(snapshot, frame)).Render().Pixels;

    // ---- synthetic audio ----

    /// <summary>A loud two-partial tone: a 220 Hz body under a 1.32 kHz overtone, full scale.</summary>
    private static float[] LoudTrack(double seconds)
    {
        var track = new float[(int)Math.Round(seconds * SampleRate)];
        for (int i = 0; i < track.Length; i++)
        {
            double time = i / (double)SampleRate;
            track[i] = (float)(.78 * Math.Sin(2 * Math.PI * 220 * time) + .22 * Math.Sin(2 * Math.PI * 1_320 * time));
        }
        return track;
    }

    /// <summary>A sine that starts and stops at the requested times, so a frame range can be aimed at it.</summary>
    private static void WriteTone(float[] track, double fromSeconds, double toSeconds, double frequency, double amplitude,
        int sampleRate = SampleRate)
    {
        int from = Math.Clamp((int)Math.Round(fromSeconds * sampleRate), 0, track.Length);
        int to = Math.Clamp((int)Math.Round(toSeconds * sampleRate), from, track.Length);
        for (int i = from; i < to; i++)
            track[i] = (float)(amplitude * Math.Sin(2 * Math.PI * frequency * i / sampleRate));
    }

    private static float[] Pcm() => LoudTrack(1.0);

    private static float[] Scratch(double seconds) => new float[(int)Math.Round(seconds * SampleRate)];

    private static float[] Interleave(ReadOnlySpan<float> mono, int channels)
    {
        var interleaved = new float[mono.Length * channels];
        for (int i = 0; i < mono.Length; i++)
            for (int channel = 0; channel < channels; channel++)
                interleaved[i * channels + channel] = mono[i];
        return interleaved;
    }

    // ---- pixel assertions ----

    private static int CountVisible(Surface surface)
    {
        int visible = 0;
        for (int offset = 3; offset < surface.Pixels.Length; offset += 4)
            if (surface.Pixels[offset] != 0) visible++;
        return visible;
    }

    private static int TopmostVisibleRow(Surface surface)
    {
        for (int y = 0; y < surface.Height; y++)
            for (int x = 0; x < surface.Width; x++)
                if (surface.Pixels[y * surface.Stride + x * 4 + 3] != 0) return y;
        return surface.Height;
    }

    /// <summary>Every pixel must stay premultiplied, which is the invariant the compositor relies on.</summary>
    private static void AssertPremultiplied(Surface surface)
    {
        for (int offset = 0; offset < surface.Pixels.Length; offset += 4)
        {
            int alpha = surface.Pixels[offset + 3];
            bool premultiplied = surface.Pixels[offset] <= alpha
                && surface.Pixels[offset + 1] <= alpha && surface.Pixels[offset + 2] <= alpha;
            Assert.True(premultiplied, $"pixel at byte {offset} is not premultiplied");
        }
    }

    // ---- RIFF writer ----

    /// <summary>A canonical little-endian RIFF/WAVE file with the PCM or IEEE-float tag.</summary>
    private static byte[] RiffWav(ReadOnlySpan<float> samples, int sampleRate, int channels, int bitsPerSample,
        int audioFormat)
    {
        byte[] data = EncodePcm(samples, bitsPerSample, audioFormat);
        var wav = new byte[44 + data.Length];
        var span = wav.AsSpan();

        WriteAscii(wav, 0, "RIFF");
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], wav.Length - 8);
        WriteAscii(wav, 8, "WAVE");
        WriteAscii(wav, 12, "fmt ");
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        int blockAlign = channels * (bitsPerSample / 8);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], (short)audioFormat);
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], sampleRate * blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], (short)blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], (short)bitsPerSample);
        WriteAscii(wav, 36, "data");
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], data.Length);
        data.CopyTo(span[44..]);
        return wav;
    }

    private static byte[] EncodePcm(ReadOnlySpan<float> samples, int bitsPerSample, int audioFormat)
    {
        int bytesPerSample = bitsPerSample / 8;
        var payload = new byte[samples.Length * bytesPerSample];
        for (int i = 0; i < samples.Length; i++)
        {
            int offset = i * bytesPerSample;
            float value = samples[i];
            if (audioFormat == 3 && bitsPerSample == 32)
            {
                BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(offset, 4), BitConverter.SingleToInt32Bits(value));
            }
            else if (bitsPerSample == 16)
            {
                BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(offset, 2),
                    (short)Math.Clamp((int)Math.Round(value * 32767), short.MinValue, short.MaxValue));
            }
            else if (bitsPerSample == 24)
            {
                int sample = Math.Clamp((int)Math.Round(value * 8388607), -8388608, 8388607);
                payload[offset] = (byte)sample;
                payload[offset + 1] = (byte)(sample >> 8);
                payload[offset + 2] = (byte)(sample >> 16);
            }
            else if (bitsPerSample == 32)
            {
                BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(offset, 4),
                    (int)Math.Clamp((long)Math.Round(value * 2147483647.0), int.MinValue, int.MaxValue));
            }
            else
            {
                throw new ArgumentOutOfRangeException(nameof(bitsPerSample), bitsPerSample,
                    "The fixture writer supports 16, 24 and 32-bit samples.");
            }
        }
        return payload;
    }

    private static void WriteAscii(byte[] target, int offset, string text)
    {
        for (int i = 0; i < text.Length; i++) target[offset + i] = (byte)text[i];
    }
}
