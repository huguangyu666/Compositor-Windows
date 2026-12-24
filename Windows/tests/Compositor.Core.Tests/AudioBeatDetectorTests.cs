using System.Buffers.Binary;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The WAV onset detector that drives beat-synced animation: real RIFF headers in every sample
/// layout the decoder accepts, drum hits located to the frame, a heavy drop separated from ordinary
/// hits, and malformed, silent or undersized audio answered with an empty list instead of a throw.
/// </summary>
public sealed class AudioBeatDetectorTests
{
    private const int SampleRate = 44100;
    private const int Fps = 30;

    /// <summary>
    /// A 3 s fixture with four ordinary hits and one much louder hit in the middle. The amplitudes
    /// are far enough apart that the loud one clears the 68% drop cutoff on its own.
    /// </summary>
    private static readonly (double At, double Amplitude)[] FiveHits =
    [
        (0.20, 0.55),
        (0.62, 0.55),
        (1.05, 0.90),
        (1.48, 0.55),
        (1.92, 0.55),
    ];

    [Fact]
    public void Mono16BitWavLocatesEveryDrumHit()
    {
        byte[] wav = RiffWav(DrumTrack(3.0, FiveHits), SampleRate, channels: 1, bitsPerSample: 16);

        var markers = AudioBeatDetector.DetectFromWavBytes(wav);

        Assert.Equal(FiveHits.Length, markers.Count);
        for (int i = 0; i < FiveHits.Length; i++)
        {
            // The detector reports the 10 ms window where the energy jumped, so a hit lands within
            // two frames of its onset at 30 fps rather than on the exact sample.
            AssertFrameNear(FiveHits[i].At, markers[i].Frame);
        }

        // One marker per hit, in time order, and the seconds/frame pair describes the same instant.
        int[] frames = markers.Select(marker => marker.Frame).ToArray();
        Assert.Equal(frames.OrderBy(frame => frame).ToArray(), frames);
        Assert.Equal(frames.Length, frames.Distinct().Count());
        foreach (var marker in markers)
        {
            Assert.Equal((int)Math.Round(marker.Seconds * Fps), marker.Frame);
            Assert.InRange(marker.Strength, double.Epsilon, 1.0);
        }
    }

    [Fact]
    public void OnlyTheHeavyHitIsADrop()
    {
        byte[] wav = RiffWav(DrumTrack(3.0, FiveHits), SampleRate, channels: 1, bitsPerSample: 16);

        var markers = AudioBeatDetector.DetectFromWavBytes(wav);

        var drop = Assert.Single(markers, marker => marker.IsDrop);
        AssertFrameNear(1.05, drop.Frame);
        // Strength is normalized against the strongest peak, so the drop is exactly 1.0.
        Assert.Equal(1.0, drop.Strength, 3);
        // Ordinary hits keep their measured weight and sit below the cut.
        foreach (var ordinary in markers.Where(marker => !marker.IsDrop))
        {
            Assert.InRange(ordinary.Strength, 0.4, 0.68);
        }
    }

    [Theory]
    [InlineData(16, 1)]
    [InlineData(24, 1)]
    [InlineData(8, 1)]
    [InlineData(32, 3)]
    public void EverySupportedSampleFormatFindsTheSameHits(int bitsPerSample, int audioFormat)
    {
        var hits = new (double At, double Amplitude)[] { (0.30, 0.60), (1.10, 0.60) };

        byte[] wav = RiffWav(DrumTrack(2.0, hits), SampleRate, channels: 1, bitsPerSample: bitsPerSample, audioFormat: audioFormat);

        var markers = AudioBeatDetector.DetectFromWavBytes(wav);
        Assert.Equal(2, markers.Count);
        AssertFrameNear(0.30, markers[0].Frame);
        AssertFrameNear(1.10, markers[1].Frame);
    }

    [Fact]
    public void StereoWavMixesBothChannelsIntoTheSameHits()
    {
        float[] mono = DrumTrack(2.0, (0.30, 0.60), (1.10, 0.60));

        var fromMono = AudioBeatDetector.DetectFromWavBytes(
            RiffWav(mono, SampleRate, channels: 1, bitsPerSample: 16));
        var fromStereo = AudioBeatDetector.DetectFromWavBytes(
            RiffWav(Interleave(mono, channels: 2), SampleRate, channels: 2, bitsPerSample: 16));

        // Averaging two identical channels reconstructs the mono signal exactly.
        Assert.Equal(fromMono.Select(marker => marker.Frame), fromStereo.Select(marker => marker.Frame));
        Assert.Equal(2, fromStereo.Count);
    }

    [Fact]
    public void StereoWavWithOneSilentChannelStillFindsTheHits()
    {
        float[] mono = DrumTrack(2.0, (0.30, 0.60), (1.10, 0.60));
        var leftOnly = new float[mono.Length * 2];
        for (int i = 0; i < mono.Length; i++) leftOnly[i * 2] = mono[i];

        var markers = AudioBeatDetector.DetectFromWavBytes(
            RiffWav(leftOnly, SampleRate, channels: 2, bitsPerSample: 16));

        // Halving the amplitude through the downmix must not lose the onsets.
        Assert.Equal(2, markers.Count);
        AssertFrameNear(0.30, markers[0].Frame);
        AssertFrameNear(1.10, markers[1].Frame);
    }

    [Fact]
    public void MinGapSecondsKeepsTheStrongerOfTwoNearHits()
    {
        // Two hits 100 ms apart: inside the 240 ms default gap, outside a 50 ms gap.
        byte[] wav = RiffWav(DrumTrack(2.0, (0.50, 0.35), (0.60, 0.85)), SampleRate, channels: 1, bitsPerSample: 16);

        var merged = AudioBeatDetector.DetectFromWavBytes(wav);
        var single = Assert.Single(merged);
        AssertFrameNear(0.60, single.Frame);
        Assert.True(single.IsDrop);

        var split = AudioBeatDetector.DetectFromWavBytes(wav, Fps, maxFrames: 3600, minGapSeconds: 0.05);
        Assert.Equal(2, split.Count);
        AssertFrameNear(0.50, split[0].Frame);
        AssertFrameNear(0.60, split[1].Frame);
        Assert.False(split[0].IsDrop);
    }

    [Fact]
    public void MaxFramesLimitsTheAudioThatIsAnalyzed()
    {
        // 4 s track with a hit in the first second and another past the two-second mark.
        byte[] wav = RiffWav(DrumTrack(4.0, (0.30, 0.70), (2.20, 0.70)), SampleRate, channels: 1, bitsPerSample: 16);

        var complete = AudioBeatDetector.DetectFromWavBytes(wav);
        Assert.Equal(2, complete.Count);

        // maxFrames 30 at 30 fps analyzes the first second only.
        var oneSecond = AudioBeatDetector.DetectFromWavBytes(wav, Fps, maxFrames: 30);
        var only = Assert.Single(oneSecond);
        AssertFrameNear(0.30, only.Frame);
        Assert.True(only.Frame < 30);

        // A zero-frame budget admits no marker at all.
        Assert.Empty(AudioBeatDetector.DetectFromWavBytes(wav, Fps, maxFrames: 0));
    }

    [Fact]
    public void MarkersAtOrBeyondMaxFramesAreDropped()
    {
        byte[] wav = RiffWav(DrumTrack(2.5, (1.60, 0.85)), SampleRate, channels: 1, bitsPerSample: 16);

        // The hit is at frame 48; a 45-frame limit crops it even though the audio is still analyzed.
        Assert.Empty(AudioBeatDetector.DetectFromWavBytes(wav, Fps, maxFrames: 45));

        var kept = Assert.Single(AudioBeatDetector.DetectFromWavBytes(wav, Fps, maxFrames: 90));
        AssertFrameNear(1.60, kept.Frame);
        Assert.True(kept.Frame >= 45);
    }

    [Fact]
    public void FpsChangesTheFrameNumberButNotTheHitTime()
    {
        byte[] wav = RiffWav(DrumTrack(2.0, (0.30, 0.60), (1.10, 0.60)), SampleRate, channels: 1, bitsPerSample: 16);

        var at30 = AudioBeatDetector.DetectFromWavBytes(wav, fps: 30);
        var at60 = AudioBeatDetector.DetectFromWavBytes(wav, fps: 60);

        Assert.Equal(2, at30.Count);
        Assert.Equal(2, at60.Count);
        for (int i = 0; i < at30.Count; i++)
        {
            // The detected instant is a property of the audio, not of the requested frame rate.
            Assert.Equal(at30[i].Seconds, at60[i].Seconds, 6);
            AssertFrameNear(at30[i].Seconds, at60[i].Frame, fps: 60);
        }
    }

    [Fact]
    public void SilentAndSteadyTracksHaveNoBeats()
    {
        Assert.Empty(AudioBeatDetector.DetectFromWavBytes(
            RiffWav(new float[SampleRate * 2], SampleRate, channels: 1, bitsPerSample: 16)));

        // A constant level has onset energy too: the novelty curve reads zero, not loudness.
        var steady = Enumerable.Repeat(0.35f, SampleRate * 2).ToArray();
        Assert.Empty(AudioBeatDetector.DetectFromWavBytes(
            RiffWav(steady, SampleRate, channels: 1, bitsPerSample: 16)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    [InlineData(43)]
    public void WavsShorterThanAHeaderAreRejected(int length) =>
        Assert.Empty(AudioBeatDetector.DetectFromWavBytes(new byte[length]));

    [Fact]
    public void NonRiffBytesAreRejected()
    {
        byte[] notAudio = System.Text.Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("NOT A WAV FILE ", 8)));
        Assert.Empty(AudioBeatDetector.DetectFromWavBytes(notAudio));
    }

    [Fact]
    public void RiffWithAnUnreadableChunkHeaderIsRejected()
    {
        // A RIFF wrapper whose first chunk is 0xFF bytes: the chunk size reads as -1 and is refused.
        var garbage = new byte[96];
        Array.Fill(garbage, (byte)0xFF);
        WriteAscii(garbage, 0, "RIFF");
        BinaryPrimitives.WriteInt32LittleEndian(garbage.AsSpan(4, 4), garbage.Length - 8);
        WriteAscii(garbage, 8, "WAVE");

        Assert.Empty(AudioBeatDetector.DetectFromWavBytes(garbage));
    }

    [Fact]
    public void WavWithoutADataChunkIsRejected()
    {
        byte[] wav = RiffWav(DrumTrack(1.0, (0.20, 0.60)), SampleRate, channels: 1, bitsPerSample: 16, extraChunkSize: 16);
        int data = DataChunkOffset(wav);
        Assert.True(data > 44);

        // Everything up to, but not including, the data chunk header.
        Assert.Empty(AudioBeatDetector.DetectFromWavBytes(wav[..data]));
    }

    [Fact]
    public void WavWithAnEmptyDataChunkIsRejected()
    {
        byte[] wav = RiffWav(Array.Empty<float>(), SampleRate, channels: 1, bitsPerSample: 16);
        Assert.Empty(AudioBeatDetector.DetectFromWavBytes(wav));
    }

    [Fact]
    public void TruncatedDataChunkIsRejected()
    {
        byte[] wav = RiffWav(DrumTrack(2.0, (0.30, 0.60)), SampleRate, channels: 1, bitsPerSample: 16);

        // The data header still promises the original length, so the payload overruns the file.
        Assert.Empty(AudioBeatDetector.DetectFromWavBytes(wav[..^1024]));
    }

    [Fact]
    public void NegativeDataChunkSizeIsRejected()
    {
        byte[] wav = RiffWav(DrumTrack(1.0, (0.20, 0.60)), SampleRate, channels: 1, bitsPerSample: 16);
        int data = DataChunkOffset(wav);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(data + 4, 4), -1);

        Assert.Empty(AudioBeatDetector.DetectFromWavBytes(wav));
    }

    [Fact]
    public void FmtChunkThatRunsPastTheEndIsRejected()
    {
        byte[] wav = RiffWav(DrumTrack(1.0, (0.20, 0.60)), SampleRate, channels: 1, bitsPerSample: 16);
        // The fmt chunk starts at 12; its size field is at 16.
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 4096);

        Assert.Empty(AudioBeatDetector.DetectFromWavBytes(wav));
    }

    [Fact]
    public void LessThanADecisecondOfAudioIsRejected()
    {
        // 45 ms of audio is under the detector's 100 ms floor.
        byte[] wav = RiffWav(DrumTrack(0.045, (0.005, 0.80)), SampleRate, channels: 1, bitsPerSample: 16);
        Assert.Empty(AudioBeatDetector.DetectFromWavBytes(wav));
    }

    [Fact]
    public void UnknownOddSizedChunkIsSkippedWithItsPadByte()
    {
        // A 3-byte JUNK chunk is padded to 4 bytes; the data chunk after it must still be found.
        byte[] wav = RiffWav(DrumTrack(2.0, (0.30, 0.60), (1.10, 0.60)), SampleRate, channels: 1, bitsPerSample: 16, extraChunkSize: 3);

        var markers = AudioBeatDetector.DetectFromWavBytes(wav);
        Assert.Equal(2, markers.Count);
        AssertFrameNear(0.30, markers[0].Frame);
        AssertFrameNear(1.10, markers[1].Frame);
    }

    [Fact]
    public void RepeatedAnalysisIsIdentical()
    {
        byte[] wav = RiffWav(DrumTrack(3.0, FiveHits), SampleRate, channels: 1, bitsPerSample: 16);

        var first = AudioBeatDetector.DetectFromWavBytes(wav);
        var second = AudioBeatDetector.DetectFromWavBytes(wav);

        Assert.Equal(first.Select(marker => marker.Frame), second.Select(marker => marker.Frame));
        Assert.Equal(first.Select(marker => marker.Strength), second.Select(marker => marker.Strength));
        Assert.Equal(first.Select(marker => marker.IsDrop), second.Select(marker => marker.IsDrop));
    }

    [Fact]
    public void EmptyInputReturnsEmpty() =>
        Assert.Empty(AudioBeatDetector.DetectFromWavBytes(ReadOnlySpan<byte>.Empty));

    [Fact]
    public void DetectFromWavReadsAFileAndAMissingPathReturnsEmpty()
    {
        string directory = Path.Combine(Path.GetTempPath(), "compositor-beats-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "amv-track.wav");
            File.WriteAllBytes(path, RiffWav(DrumTrack(2.0, (0.30, 0.60), (1.10, 0.60)), SampleRate, channels: 1, bitsPerSample: 16));

            var markers = AudioBeatDetector.DetectFromWav(path);
            Assert.Equal(2, markers.Count);
            AssertFrameNear(0.30, markers[0].Frame);

            // A path that does not exist is an ordinary empty answer for a background scan.
            string missing = Path.Combine(directory, "missing-track.wav");
            Assert.False(File.Exists(missing));
            Assert.Empty(AudioBeatDetector.DetectFromWav(missing));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    // ---- synthetic audio ----

    /// <summary>
    /// A drum track: silence with short decaying 180 Hz bursts at the requested times, so every hit
    /// is a sharp positive energy step and the spaces between hits stay flat.
    /// </summary>
    private static float[] DrumTrack(double seconds, params (double At, double Amplitude)[] hits)
    {
        var track = new float[(int)Math.Round(seconds * SampleRate)];
        int burst = (int)(0.06 * SampleRate);
        foreach (var (at, amplitude) in hits)
        {
            int start = (int)(at * SampleRate);
            for (int i = 0; i < burst && start + i < track.Length; i++)
            {
                double time = i / (double)SampleRate;
                double envelope = Math.Exp(-time / 0.02);
                track[start + i] += (float)(amplitude * envelope * Math.Sin(2 * Math.PI * 180 * time));
            }
        }
        return track;
    }

    private static float[] Interleave(ReadOnlySpan<float> mono, int channels)
    {
        var interleaved = new float[mono.Length * channels];
        for (int i = 0; i < mono.Length; i++)
        {
            for (int channel = 0; channel < channels; channel++) interleaved[i * channels + channel] = mono[i];
        }
        return interleaved;
    }

    // ---- RIFF writer ----

    /// <summary>
    /// A canonical little-endian RIFF/WAVE file: "fmt " with the PCM or IEEE-float tag, an optional
    /// unknown chunk (to exercise chunk walking), then the "data" payload.
    /// </summary>
    private static byte[] RiffWav(ReadOnlySpan<float> samples, int sampleRate, int channels, int bitsPerSample,
        int audioFormat = 1, int extraChunkSize = 0)
    {
        byte[] data = EncodePcm(samples, bitsPerSample, audioFormat);
        int extra = extraChunkSize > 0 ? 8 + extraChunkSize + (extraChunkSize & 1) : 0;
        var wav = new byte[12 + 24 + extra + 8 + data.Length];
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

        int pos = 36;
        if (extraChunkSize > 0)
        {
            WriteAscii(wav, pos, "JUNK");
            BinaryPrimitives.WriteInt32LittleEndian(span[(pos + 4)..], extraChunkSize);
            for (int i = 0; i < extraChunkSize; i++) wav[pos + 8 + i] = (byte)(i + 1);
            pos += 8 + extraChunkSize + (extraChunkSize & 1);
        }

        WriteAscii(wav, pos, "data");
        BinaryPrimitives.WriteInt32LittleEndian(span[(pos + 4)..], data.Length);
        data.CopyTo(span[(pos + 8)..]);
        return wav;
    }

    /// <summary>Encodes interleaved samples the way the matching WAV sample format stores them.</summary>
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
            else if (bitsPerSample == 8)
            {
                // 8-bit WAV is unsigned, centered on 128.
                payload[offset] = (byte)Math.Clamp((int)Math.Round(value * 127) + 128, 0, 255);
            }
            else
            {
                throw new ArgumentOutOfRangeException(nameof(bitsPerSample), bitsPerSample, "The fixture writer supports 8, 16, 24 and 32-bit float.");
            }
        }
        return payload;
    }

    /// <summary>The offset of the "data" chunk header, found by walking the chunk list.</summary>
    private static int DataChunkOffset(byte[] wav)
    {
        int pos = 12;
        while (pos + 8 <= wav.Length)
        {
            if (wav[pos] == (byte)'d' && wav[pos + 1] == (byte)'a' && wav[pos + 2] == (byte)'t' && wav[pos + 3] == (byte)'a')
            {
                return pos;
            }
            int size = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(pos + 4, 4));
            if (size < 0) break;
            pos += 8 + size + (size & 1);
        }
        throw new InvalidOperationException("The fixture has no data chunk.");
    }

    private static void WriteAscii(byte[] target, int offset, string text)
    {
        for (int i = 0; i < text.Length; i++) target[offset + i] = (byte)text[i];
    }

    private static void AssertFrameNear(double seconds, int frame, int fps = Fps, int tolerance = 2)
    {
        int expected = (int)Math.Round(seconds * fps);
        Assert.True(Math.Abs(frame - expected) <= tolerance,
            $"expected the hit at {seconds:0.###}s within {tolerance} frame(s) of frame {expected} at {fps} fps, got frame {frame}");
    }
}
