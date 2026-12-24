using System.Buffers.Binary;

namespace Compositor.Core;

/// <summary>
/// Lightweight, deterministic PCM/WAV onset and beat-frame detector for syncing animation keyframes
/// and timeline markers to musical drums and drops without external native libraries.
/// </summary>
public static class AudioBeatDetector
{
    public sealed record BeatMarker(int Frame, double Seconds, double Strength, bool IsDrop);

    /// <summary>Detects musical beat and drop frames from a standard RIFF PCM/IEEE-float WAV file.</summary>
    public static IReadOnlyList<BeatMarker> DetectFromWav(string wavPath, int fps = 30, int maxFrames = 3600, double minGapSeconds = 0.24)
    {
        if (!File.Exists(wavPath)) return [];
        byte[] bytes = File.ReadAllBytes(wavPath);
        return DetectFromWavBytes(bytes, fps, maxFrames, minGapSeconds);
    }

    public static IReadOnlyList<BeatMarker> DetectFromWavBytes(ReadOnlySpan<byte> wav, int fps = 30, int maxFrames = 3600, double minGapSeconds = 0.24)
    {
        if (wav.Length < 44 || wav[0] != 'R' || wav[1] != 'I' || wav[2] != 'F' || wav[3] != 'F') return [];
        int audioFormat = 1, channels = 1, sampleRate = 44100, bitsPerSample = 16;
        int dataOffset = -1, dataLength = 0;

        int pos = 12;
        while (pos + 8 <= wav.Length)
        {
            uint chunkId = BinaryPrimitives.ReadUInt32LittleEndian(wav.Slice(pos, 4));
            int chunkSize = BinaryPrimitives.ReadInt32LittleEndian(wav.Slice(pos + 4, 4));
            int payload = pos + 8;
            if (chunkSize < 0 || payload + chunkSize > wav.Length) break;
            if (chunkId == 0x20746D66u && chunkSize >= 16) // "fmt "
            {
                audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(payload, 2));
                channels = Math.Max(1, (int)BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(payload + 2, 2)));
                sampleRate = Math.Max(8000, BinaryPrimitives.ReadInt32LittleEndian(wav.Slice(payload + 4, 4)));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(payload + 14, 2));
            }
            else if (chunkId == 0x61746164u) // "data"
            {
                dataOffset = payload;
                dataLength = chunkSize;
                break;
            }
            pos = payload + chunkSize + (chunkSize & 1);
        }
        if (dataOffset < 0 || dataLength <= 0) return [];

        int bytesPerSample = Math.Max(1, bitsPerSample / 8);
        int frameStride = bytesPerSample * channels;
        int totalSamples = dataLength / frameStride;
        int capSamples = Math.Min(totalSamples, (int)Math.Ceiling((maxFrames / (double)Math.Max(1, fps) + 0.5) * sampleRate));
        if (capSamples < sampleRate / 10) return [];

        float[] mono = new float[capSamples];
        var data = wav.Slice(dataOffset, capSamples * frameStride);
        for (int i = 0; i < capSamples; i++)
        {
            float sum = 0f;
            int baseOff = i * frameStride;
            for (int c = 0; c < channels; c++)
            {
                int off = baseOff + c * bytesPerSample;
                if (audioFormat == 3 && bitsPerSample == 32)
                    sum += BinaryPrimitives.ReadSingleLittleEndian(data.Slice(off, 4));
                else if (bitsPerSample == 16)
                    sum += BinaryPrimitives.ReadInt16LittleEndian(data.Slice(off, 2)) / 32768f;
                else if (bitsPerSample == 24)
                {
                    int v = data[off] | (data[off + 1] << 8) | ((sbyte)data[off + 2] << 16);
                    sum += v / 8388608f;
                }
                else if (bitsPerSample == 8)
                    sum += (data[off] - 128) / 128f;
            }
            mono[i] = sum / channels;
        }
        return DetectFromMonoSamples(mono, sampleRate, fps, maxFrames, minGapSeconds);
    }

    public static IReadOnlyList<BeatMarker> DetectFromMonoSamples(ReadOnlySpan<float> mono, int sampleRate,
        int fps = 30, int maxFrames = 3600, double minGapSeconds = 0.24)
    {
        if (mono.Length < 512 || sampleRate < 8000 || fps <= 0) return [];
        int hop = Math.Max(128, sampleRate / 100); // 10ms energy windows
        int win = hop * 2;
        int nWin = (mono.Length - win) / hop;
        if (nWin < 8) return [];

        double[] energy = new double[nWin];
        for (int i = 0; i < nWin; i++)
        {
            double s = 0;
            int start = i * hop;
            for (int j = 0; j < win; j++)
            {
                double v = mono[start + j];
                s += v * v;
            }
            energy[i] = Math.Sqrt(s / win);
        }

        // Half-wave rectified onset novelty curve (positive energy jump)
        double[] novelty = new double[nWin];
        double maxNov = 1e-9;
        for (int i = 1; i < nWin; i++)
        {
            double d = Math.Max(0, energy[i] - energy[i - 1]);
            novelty[i] = d;
            if (d > maxNov) maxNov = d;
        }

        // Adaptive local threshold (moving mean + 1.15 * local std over +/- 250ms)
        int halfCtx = 25;
        int minGapWin = Math.Max(1, (int)Math.Round(minGapSeconds * sampleRate / hop));
        var rawPeaks = new List<(int Win, double Strength)>();
        for (int i = 2; i < nWin - 2; i++)
        {
            double v = novelty[i];
            if (v <= novelty[i - 1] || v < novelty[i + 1]) continue;
            int lo = Math.Max(0, i - halfCtx), hi = Math.Min(nWin - 1, i + halfCtx);
            double mean = 0;
            for (int k = lo; k <= hi; k++) mean += novelty[k];
            mean /= (hi - lo + 1);
            double varSum = 0;
            for (int k = lo; k <= hi; k++) { double diff = novelty[k] - mean; varSum += diff * diff; }
            double std = Math.Sqrt(varSum / (hi - lo + 1));
            double threshold = mean + Math.Max(0.015 * maxNov, 1.15 * std);
            if (v >= threshold)
            {
                if (rawPeaks.Count > 0 && i - rawPeaks[^1].Win < minGapWin)
                {
                    if (v > rawPeaks[^1].Strength) rawPeaks[^1] = (i, v);
                }
                else
                {
                    rawPeaks.Add((i, v));
                }
            }
        }

        if (rawPeaks.Count == 0) return [];
        double topStrength = rawPeaks.Max(p => p.Strength);
        double dropCutoff = topStrength * 0.68;
        var result = new List<BeatMarker>(rawPeaks.Count);
        foreach (var (wIdx, str) in rawPeaks)
        {
            double sec = (wIdx * hop) / (double)sampleRate;
            int frame = (int)Math.Round(sec * fps);
            if (frame < 0 || frame >= maxFrames) continue;
            double norm = Math.Clamp(str / Math.Max(1e-9, topStrength), 0, 1);
            result.Add(new BeatMarker(frame, sec, norm, str >= dropCutoff));
        }
        return result;
    }
}
