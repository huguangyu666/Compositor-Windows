using System.Buffers.Binary;

namespace Compositor.Core;

/// <summary>
/// Native, dependency-free audio beat detection and one-click beat-synced punch authoring for
/// music videos, AMVs and promo edits.
/// <para>
/// The reader understands the RIFF/WAVE layouts a BGM track actually arrives in: 16-bit PCM,
/// 24-bit PCM, 32-bit PCM and 32-bit IEEE float (8-bit unsigned is accepted for completeness),
/// mono or multichannel, in any chunk order and with unknown chunks in between. Samples are
/// downmixed to mono, then, for every output frame at the requested frame rate, the full-band
/// and low-band energies are measured. A half-wave rectified first difference of those
/// envelopes is the onset strength. Peaks are accepted against an adaptive local mean and
/// thinned with a minimum-interval rule, so one drum hit produces exactly one
/// <see cref="BeatMarker"/> whose frame is the frame that contains the attack.
/// </para>
/// <para>
/// <see cref="ApplyBeatSyncedPunches"/> turns those markers into an After Effects-style impact:
/// an <c>EaseOut</c> scale punch on the target layer plus, for accented hits, a two-frame soft
/// red flash layer. Both are written in one undoable step and pass
/// <see cref="ProjectValidator.Validate"/> before they are committed.
/// </para>
/// </summary>
public static class AudioBeatSyncLibrary
{
    /// <summary>Frame rate used when a caller passes a non-positive or non-finite value.</summary>
    public const double DefaultFps = 30.0;

    /// <summary>Peak-to-local-mean ratio used when a caller passes a non-finite sensitivity.</summary>
    public const double DefaultSensitivity = 1.35;

    /// <summary>Minimum spacing between two accepted beats, in seconds, when the caller omits one.</summary>
    public const double DefaultMinIntervalSeconds = 0.25;

    /// <summary>The permissive end of the sensitivity range: every peak above the local mean is kept.</summary>
    public const double MinSensitivity = 1.0;

    /// <summary>The picky end of the sensitivity range: only peaks far above the local mean are kept.</summary>
    public const double MaxSensitivity = 8.0;

    /// <summary>Shortest accepted minimum beat spacing, in seconds.</summary>
    public const double MinMinIntervalSeconds = 0.02;

    /// <summary>Longest accepted minimum beat spacing, in seconds.</summary>
    public const double MaxMinIntervalSeconds = 4.0;

    /// <summary>Frames a scale punch takes to settle back to 1.0.</summary>
    public const int DefaultPunchDecayFrames = 4;

    /// <summary>Normalized onset strength at which a beat counts as an accent (full flash).</summary>
    public const double StrongBeatCutoff = 0.6;

    /// <summary>Corner frequency of the kick/808 band that feeds the low-frequency onset curve.</summary>
    public const double LowBandCutoffHz = 170.0;

    /// <summary>Peak opacity of the red flash on an accented beat.</summary>
    public const double FlashPeakOpacity = 0.55;

    /// <summary>Frames the red flash takes to fade out; the hit frame plus one visible frame.</summary>
    public const int FlashFrames = 2;

    /// <summary>The longest audio span analyzed from a file, in seconds, which bounds decoder memory.</summary>
    public const double MaxAnalysisSeconds = 600.0;

    /// <summary>How much the low-frequency novelty contributes relative to the full-band novelty.</summary>
    private const double LowBandWeight = 0.55;

    /// <summary>A peak must reach at least this fraction of the loudest onset to count at all.</summary>
    private const double MinPeakToGlobalMax = 0.02;

    /// <summary>
    /// A peak must also be a real jump relative to the loudest envelope. Without this floor the
    /// low-pass filter's own start-up ramp reads as an onset on a perfectly steady signal.
    /// </summary>
    private const double MinPeakToLoudness = 0.05;

    /// <summary>Envelope magnitudes below this are treated as digital silence.</summary>
    private const double SilenceFloor = 1e-6;

    /// <summary>Half-width of the adaptive-threshold window, in seconds.</summary>
    private const double ThresholdContextSeconds = 0.5;

    /// <summary>Width of the attack search window used to refine a beat's time inside its frame.</summary>
    private const double AttackThresholdFraction = 0.12;

    /// <summary>Number of supported WAV channels; more is treated as an unusable file.</summary>
    private const int MaxChannels = 32;

    /// <summary>
    /// One detected beat. <see cref="Frame"/> is the frame at the requested rate whose window
    /// contains the attack, <see cref="TimeSeconds"/> is the refined attack time in seconds,
    /// <see cref="Strength"/> is the onset energy normalized to the strongest accepted beat, and
    /// <see cref="IsStrongBeat"/> marks accents that deserve a full flash.
    /// </summary>
    public sealed record BeatMarker(int Frame, double TimeSeconds, double Strength, bool IsStrongBeat);

    /// <summary>
    /// What <see cref="ApplyBeatSyncedPunchesDetailed"/> wrote, for an MCP caller that needs to
    /// report the result without diffing the timeline itself.
    /// </summary>
    public sealed record BeatSyncResult(int BeatCount, int StrongBeatCount, int KeyframeCount, Guid? FlashLayerId);

    /// <summary>
    /// Detects beats in a RIFF/WAVE file. A missing, unreadable or malformed file yields an empty
    /// list rather than an exception, so a background scan never breaks an edit.
    /// </summary>
    /// <param name="wavPath">Absolute or relative path to the .wav file.</param>
    /// <param name="fps">Frame rate the returned frame numbers refer to; 30 or 60 are typical.</param>
    /// <param name="sensitivity">Peak-to-local-mean ratio; higher values keep fewer, stronger beats.</param>
    /// <param name="minIntervalSec">Minimum spacing between accepted beats, in seconds.</param>
    public static IReadOnlyList<BeatMarker> DetectBeats(string wavPath, double fps = DefaultFps,
        double sensitivity = DefaultSensitivity, double minIntervalSec = DefaultMinIntervalSeconds)
    {
        if (string.IsNullOrWhiteSpace(wavPath)) return [];
        byte[] bytes;
        try
        {
            if (!File.Exists(wavPath)) return [];
            bytes = File.ReadAllBytes(wavPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return [];
        }
        return DetectBeatsFromWav(bytes, fps, sensitivity, minIntervalSec);
    }

    /// <summary>
    /// Detects beats from WAV bytes already in memory, which lets a caller analyze an upload or a
    /// test fixture without touching the file system.
    /// </summary>
    public static IReadOnlyList<BeatMarker> DetectBeatsFromWav(ReadOnlySpan<byte> wav, double fps = DefaultFps,
        double sensitivity = DefaultSensitivity, double minIntervalSec = DefaultMinIntervalSeconds)
    {
        if (!TryParseWav(wav, out var format) || !TryDecodeMono(wav, format, out var mono)) return [];
        return DetectBeatsFromPcm(mono, format.SampleRate, fps, sensitivity, minIntervalSec);
    }

    /// <summary>
    /// Detects beats from mono samples in the range −1 to 1. This is the analysis entry point the
    /// WAV reader feeds; it is public so an AI tool can sync against any decoded audio source.
    /// </summary>
    /// <param name="monoSamples">Downmixed samples, −1 through 1; only the leading
    /// <see cref="MaxAnalysisSeconds"/> of audio are analyzed.</param>
    /// <param name="sampleRate">Samples per second of <paramref name="monoSamples"/>.</param>
    public static IReadOnlyList<BeatMarker> DetectBeatsFromPcm(ReadOnlySpan<float> monoSamples, int sampleRate,
        double fps = DefaultFps, double sensitivity = DefaultSensitivity, double minIntervalSec = DefaultMinIntervalSeconds)
    {
        var options = NormalizeOptions(fps, sensitivity, minIntervalSec);
        if (monoSamples.Length < 256 || sampleRate < 8000) return [];

        int maxSamples = (int)Math.Min(monoSamples.Length, Math.Ceiling(sampleRate * MaxAnalysisSeconds));
        if (maxSamples < 256) return [];
        return Analyze(monoSamples[..maxSamples], sampleRate, options.Fps, options.Sensitivity, options.MinIntervalSeconds);
    }

    /// <summary>
    /// Writes an <c>EaseOut</c> scale punch on <paramref name="targetLayerId"/> at every beat, and
    /// overlays a short soft red flash over accented beats. The whole edit is one undoable step and
    /// is validated before it is committed, so an invalid result leaves the document untouched.
    /// </summary>
    /// <returns>True when at least one punch or flash was written.</returns>
    public static bool ApplyBeatSyncedPunches(EditorDocument doc, Guid targetLayerId, IReadOnlyList<BeatMarker> beats,
        double punchScale = 1.08, bool addFlashOnStrongBeats = true)
    {
        ArgumentNullException.ThrowIfNull(doc);
        return ApplyBeatSyncedPunchesDetailed(doc, targetLayerId, beats, punchScale, addFlashOnStrongBeats) is not null;
    }

    /// <summary>
    /// The reporting form of <see cref="ApplyBeatSyncedPunches"/>: returns the number of beats
    /// touched, the accent count, the keyframes written and the new flash layer's id, or null when
    /// the request was refused and the document was left untouched.
    /// </summary>
    public static BeatSyncResult? ApplyBeatSyncedPunchesDetailed(EditorDocument doc, Guid targetLayerId,
        IReadOnlyList<BeatMarker> beats, double punchScale = 1.08, bool addFlashOnStrongBeats = true)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (beats is null || beats.Count == 0) return null;

        var manifest = doc.Snapshot.Manifest;
        var target = manifest.Layers.FirstOrDefault(layer => layer.Id == targetLayerId);
        if (target is null || target.IsGroupOrFalse || target.Adjustment is not null) return null;
        if (!doc.CanEditLayer(targetLayerId, LayerLocks.Position)) return null;

        if (!double.IsFinite(punchScale)) punchScale = 1.08;
        punchScale = Math.Clamp(punchScale, 1.0, 4.0);
        if (punchScale <= 1.0 && !addFlashOnStrongBeats) return null;

        var ordered = beats
            .Where(beat => beat is not null && beat.Frame >= 0 && beat.Frame < ProjectTimeline.MaxFrames)
            .GroupBy(beat => beat.Frame)
            .Select(group => group.OrderByDescending(beat => beat.Strength).First())
            .OrderBy(beat => beat.Frame)
            .ToArray();
        if (ordered.Length == 0) return null;

        var existingTimeline = manifest.Timeline;
        if (existingTimeline?.Tracks.FirstOrDefault(track => track.LayerId == targetLayerId)?.Media?.AudioOnly == true)
            return null;

        int fps = existingTimeline?.FramesPerSecond ?? (int)DefaultFps;
        int currentDuration = existingTimeline?.DurationFrames ?? 0;
        int neededDuration = Math.Min(ProjectTimeline.MaxFrames,
            Math.Max(currentDuration, ordered[^1].Frame + DefaultPunchDecayFrames + 3));
        if (neededDuration < 1) return null;

        bool ok = true;
        Guid? flashLayerId = null;
        int appliedBeats = 0, strongBeats = 0, keyframeCount = 0;
        var edit = doc.PrepareAutomation(draft =>
        {
            var draftManifest = draft.Snapshot.Manifest;
            bool loop = draftManifest.Timeline?.Loop ?? true;
            if (draftManifest.Timeline is null)
            {
                if (!draft.SetAnimationSettings(neededDuration, fps, loop)) { ok = false; return; }
            }
            else if (draftManifest.Timeline.DurationFrames < neededDuration)
            {
                if (!draft.SetAnimationSettings(neededDuration, fps, loop)) { ok = false; return; }
            }

            var timeline = draftManifest.Timeline!;
            var track = EnsureTrack(timeline, targetLayerId);
            if (track.OutFrame <= track.InFrame) { ok = false; return; }

            var punches = new SortedDictionary<int, double>();
            var accentFrames = new List<int>();
            foreach (var beat in ordered)
            {
                if (beat.Frame < track.InFrame || beat.Frame >= track.OutFrame) continue;
                appliedBeats++;
                if (beat.IsStrongBeat) { strongBeats++; accentFrames.Add(beat.Frame); }
                // A key on the frame before the hit holds the layer at its resting scale, so the
                // punch snaps in on the beat instead of ramping up from the previous hit.
                if (beat.Frame - 1 >= track.InFrame && beat.Frame - 1 < track.OutFrame)
                    punches.TryAdd(beat.Frame - 1, 1.0);
                for (int step = 0; step <= DefaultPunchDecayFrames; step++)
                {
                    int frame = beat.Frame + step;
                    if (frame >= track.OutFrame) break;
                    // EaseOut impact: full scale on the hit, then a cubic settle to exactly 1.0.
                    double settle = 1.0 - step / (double)DefaultPunchDecayFrames;
                    double value = 1.0 + (punchScale - 1.0) * settle * settle * settle;
                    punches[frame] = Math.Max(punches.GetValueOrDefault(frame, 1.0), value);
                }
            }

            if (appliedBeats == 0) { ok = false; return; }

            if (punches.Count > 0)
            {
                keyframeCount += WriteKeys(track, AnimationProperty.ScaleX, punches);
                keyframeCount += WriteKeys(track, AnimationProperty.ScaleY, punches);
            }

            if (addFlashOnStrongBeats && accentFrames.Count > 0)
            {
                draftManifest.ActiveLayerId = targetLayerId;
                var flash = draft.ImportImage(RedFlashSurface(draftManifest.Width, draftManifest.Height), "BeatSyncRedFlash");
                // The flash exists for every frame but is transparent unless a flash key says otherwise.
                flash.Opacity = 0;
                flashLayerId = flash.Id;

                var flashTrack = EnsureTrack(timeline, flash.Id);
                var opacity = new SortedDictionary<int, double>();
                foreach (int accent in accentFrames)
                {
                    // Hold the flash dark until the accent so it pops in instead of fading up.
                    if (accent - 1 >= flashTrack.InFrame) opacity.TryAdd(accent - 1, 0.0);
                    for (int step = 0; step <= FlashFrames; step++)
                    {
                        int frame = accent + step;
                        if (frame >= timeline.DurationFrames) break;
                        double value = step switch { 0 => FlashPeakOpacity, 1 => FlashPeakOpacity * 0.5, _ => 0.0 };
                        // Overlapping accents keep the brightest flash instead of dipping between them.
                        opacity[frame] = Math.Max(opacity.GetValueOrDefault(frame), value);
                    }
                }
                keyframeCount += WriteKeys(flashTrack, AnimationProperty.Opacity, opacity);
            }

            draftManifest.ActiveLayerId = targetLayerId;
            draftManifest.Version = Math.Max(draftManifest.Version, 12);
        }, "BeatSyncPunches");

        if (!ok || !edit.Commit()) return null;
        return new BeatSyncResult(appliedBeats, strongBeats, keyframeCount, flashLayerId);
    }

    // ---- parameter handling ----

    private readonly record struct BeatOptions(double Fps, double Sensitivity, double MinIntervalSeconds);

    /// <summary>
    /// Normalizes caller input into the documented ranges: a bad frame rate falls back to 30, a
    /// non-finite sensitivity falls back to 1.35, and the rest is clamped. Deterministic, so a
    /// repeated call on the same audio is identical.
    /// </summary>
    private static BeatOptions NormalizeOptions(double fps, double sensitivity, double minIntervalSec)
    {
        double rate = double.IsFinite(fps) && fps >= 1.0 ? Math.Min(fps, ProjectTimeline.MaxFrames) : DefaultFps;
        double threshold = double.IsFinite(sensitivity)
            ? Math.Clamp(sensitivity, MinSensitivity, MaxSensitivity)
            : DefaultSensitivity;
        double interval = double.IsFinite(minIntervalSec)
            ? Math.Clamp(minIntervalSec, MinMinIntervalSeconds, MaxMinIntervalSeconds)
            : DefaultMinIntervalSeconds;
        return new BeatOptions(rate, threshold, interval);
    }

    // ---- WAV reading ----

    private readonly record struct WavFormat(int SampleRate, int Channels, int BitsPerSample, bool IsFloat,
        int DataOffset, int DataLength);

    /// <summary>
    /// Walks the RIFF chunk list. Unknown chunks are skipped with their pad byte, a cycle-proof
    /// size check rejects a truncated file, and WAVE_FORMAT_EXTENSIBLE resolves to its sub-format.
    /// </summary>
    private static bool TryParseWav(ReadOnlySpan<byte> wav, out WavFormat format)
    {
        format = default;
        if (wav.Length < 44 || !ChunkIs(wav, 0, "RIFF") || !ChunkIs(wav, 8, "WAVE")) return false;

        int formatTag = 0, channels = 1, sampleRate = 44100, bitsPerSample = 16;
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
                    // WAVE_FORMAT_EXTENSIBLE: the first two bytes of the sub-format GUID hold the tag.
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
        if (formatTag is not (1 or 3) || channels is < 1 or > MaxChannels || sampleRate is < 8000 or > 384_000) return false;
        if (bitsPerSample is not (8 or 16 or 24 or 32) || formatTag == 3 && bitsPerSample != 32) return false;
        int frameStride = channels * (bitsPerSample / 8);
        if (frameStride <= 0 || dataLength / frameStride < 64) return false;

        format = new WavFormat(sampleRate, channels, bitsPerSample, formatTag == 3, dataOffset, dataLength);
        return true;
    }

    /// <summary>Downmixes every channel to one mono track, capped so a long file cannot exhaust memory.</summary>
    private static bool TryDecodeMono(ReadOnlySpan<byte> wav, in WavFormat format, out float[] monoSamples)
    {
        monoSamples = [];
        int bytesPerSample = format.BitsPerSample / 8;
        int frameStride = bytesPerSample * format.Channels;
        long available = format.DataLength / frameStride;
        int sampleCount = (int)Math.Min(available, Math.Ceiling(format.SampleRate * MaxAnalysisSeconds));
        if (sampleCount < 64 || format.DataOffset > wav.Length - sampleCount * frameStride) return false;

        var samples = new float[sampleCount];
        var data = wav[format.DataOffset..];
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

    private static bool ChunkIs(ReadOnlySpan<byte> wav, int offset, string id) =>
        offset + 4 <= wav.Length && wav[offset] == (byte)id[0] && wav[offset + 1] == (byte)id[1]
        && wav[offset + 2] == (byte)id[2] && wav[offset + 3] == (byte)id[3];

    // ---- analysis ----

    private readonly record struct LowPass(double B0, double B1, double B2, double A1, double A2)
    {
        public double Step(double input, ref double z1, ref double z2)
        {
            double output = B0 * input + z1;
            z1 = B1 * input - A1 * output + z2;
            z2 = B2 * input - A2 * output;
            return output;
        }
    }

    /// <summary>A two-pole low pass that isolates kicks and 808s for the low-frequency onset curve.</summary>
    private static LowPass LowBandFilter(int sampleRate)
    {
        double cutoff = Math.Min(LowBandCutoffHz, sampleRate * 0.45);
        double omega = 2.0 * Math.PI * cutoff / sampleRate;
        double cosine = Math.Cos(omega), sine = Math.Sin(omega);
        const double q = 0.7071067811865476;
        double alpha = sine / (2.0 * q);
        double a0 = 1.0 + alpha;
        return new LowPass((1.0 - cosine) / 2.0 / a0, (1.0 - cosine) / a0, (1.0 - cosine) / 2.0 / a0,
            -2.0 * cosine / a0, (1.0 - alpha) / a0);
    }

    /// <summary>Sample index that starts an output frame; rounded once so frames stay contiguous.</summary>
    private static int FrameBoundary(int frame, int sampleRate, double fps) =>
        (int)Math.Round(frame * sampleRate / fps, MidpointRounding.AwayFromZero);

    private static IReadOnlyList<BeatMarker> Analyze(ReadOnlySpan<float> mono, int sampleRate, double fps,
        double sensitivity, double minIntervalSec)
    {
        int frameCount = (int)Math.Floor(mono.Length / (double)sampleRate * fps);
        if (frameCount < 3) return [];

        var fullEnergy = new double[frameCount];
        var lowEnergy = new double[frameCount];
        var filter = LowBandFilter(sampleRate);
        double z1 = 0, z2 = 0;
        for (int frame = 0; frame < frameCount; frame++)
        {
            int start = Math.Clamp(FrameBoundary(frame, sampleRate, fps), 0, mono.Length);
            int end = Math.Clamp(FrameBoundary(frame + 1, sampleRate, fps), 0, mono.Length);
            double fullSum = 0, lowSum = 0;
            for (int i = start; i < end; i++)
            {
                double sample = mono[i];
                fullSum += sample * sample;
                double low = filter.Step(sample, ref z1, ref z2);
                lowSum += low * low;
            }
            int length = Math.Max(1, end - start);
            fullEnergy[frame] = Math.Sqrt(fullSum / length);
            lowEnergy[frame] = Math.Sqrt(lowSum / length);
        }

        // Onset strength: positive first difference of each envelope, with the kick band weighted in.
        var novelty = new double[frameCount];
        double maxNovelty = 0, loudestEnergy = 0;
        for (int frame = 0; frame < frameCount; frame++)
        {
            loudestEnergy = Math.Max(loudestEnergy, fullEnergy[frame]);
            if (frame == 0) continue;
            double fullJump = Math.Max(0, fullEnergy[frame] - fullEnergy[frame - 1]);
            double lowJump = Math.Max(0, lowEnergy[frame] - lowEnergy[frame - 1]);
            double value = fullJump + LowBandWeight * lowJump;
            novelty[frame] = value;
            if (value > maxNovelty) maxNovelty = value;
        }
        if (maxNovelty < SilenceFloor) return [];

        var prefix = new double[frameCount + 1];
        for (int frame = 0; frame < frameCount; frame++) prefix[frame + 1] = prefix[frame] + novelty[frame];

        int context = Math.Max(2, (int)Math.Round(ThresholdContextSeconds * fps));
        double globalFloor = Math.Max(maxNovelty * MinPeakToGlobalMax, loudestEnergy * MinPeakToLoudness);
        var candidates = new List<(int Frame, double Strength)>();
        for (int frame = 0; frame < frameCount; frame++)
        {
            double value = novelty[frame];
            if (value < globalFloor) continue;
            if (frame > 0 && value <= novelty[frame - 1]) continue;
            if (frame < frameCount - 1 && value < novelty[frame + 1]) continue;

            int low = Math.Max(0, frame - context), high = Math.Min(frameCount - 1, frame + context);
            double mean = (prefix[high + 1] - prefix[low]) / (high - low + 1);
            if (value < Math.Max(mean * sensitivity, globalFloor)) continue;
            candidates.Add((frame, value));
        }
        if (candidates.Count == 0) return [];

        // Strongest-first thinning guarantees the minimum spacing while keeping the loudest hit.
        int minGap = Math.Max(1, (int)Math.Round(minIntervalSec * fps));
        var taken = new bool[frameCount];
        var accepted = new List<(int Frame, double Strength)>(candidates.Count);
        foreach (var candidate in candidates.OrderByDescending(item => item.Strength).ThenBy(item => item.Frame))
        {
            int low = Math.Max(0, candidate.Frame - minGap + 1);
            int high = Math.Min(frameCount - 1, candidate.Frame + minGap - 1);
            bool blocked = false;
            for (int k = low; k <= high; k++)
            {
                if (!taken[k]) continue;
                blocked = true;
                break;
            }
            if (blocked) continue;
            taken[candidate.Frame] = true;
            accepted.Add(candidate);
        }
        if (accepted.Count == 0) return [];

        accepted.Sort((left, right) => left.Frame.CompareTo(right.Frame));
        double loudest = accepted.Max(item => item.Strength);
        var markers = new List<BeatMarker>(accepted.Count);
        foreach (var (frame, strength) in accepted)
        {
            double normalized = loudest > 0 ? Math.Clamp(strength / loudest, 0, 1) : 0;
            markers.Add(new BeatMarker(frame, RefineAttackTime(mono, sampleRate, fps, frame),
                normalized, normalized >= StrongBeatCutoff));
        }
        return markers;
    }

    /// <summary>
    /// Finds the first sample in the detected frame that reaches a small fraction of the frame's
    /// peak, which turns the frame-grid answer into a sub-frame attack time without moving the
    /// marker to a different frame.
    /// </summary>
    private static double RefineAttackTime(ReadOnlySpan<float> mono, int sampleRate, double fps, int frame)
    {
        int start = Math.Clamp(FrameBoundary(frame, sampleRate, fps), 0, mono.Length - 1);
        int end = Math.Clamp(FrameBoundary(frame + 1, sampleRate, fps), start + 1, mono.Length);
        double peak = 0;
        for (int i = start; i < end; i++)
        {
            double magnitude = Math.Abs(mono[i]);
            if (magnitude > peak) peak = magnitude;
        }
        if (peak < SilenceFloor) return frame / fps;
        double threshold = peak * AttackThresholdFraction;
        for (int i = start; i < end; i++)
        {
            if (Math.Abs(mono[i]) < threshold) continue;
            return i / (double)sampleRate;
        }
        return frame / fps;
    }

    // ---- punch authoring ----

    /// <summary>
    /// Writes (or replaces) keys at the requested timeline frames. The document's own frame
    /// conversion is honored: a clip with a content offset stores keys in content-local time.
    /// </summary>
    private static int WriteKeys(LayerAnimationTrack track, AnimationProperty property,
        SortedDictionary<int, double> frames)
    {
        var keys = track.Keys(property);
        var byFrame = keys.ToDictionary(key => key.Frame);
        int written = 0;
        foreach (var (timelineFrame, value) in frames)
        {
            int keyFrame = track.ContentOffsetFrames is { } offset ? timelineFrame - track.InFrame + offset : timelineFrame;
            if (keyFrame < 0 || keyFrame >= ProjectTimeline.MaxFrames) continue;
            double clamped = property is AnimationProperty.Opacity ? Math.Clamp(value, 0, 1) : Math.Clamp(value, 0.001, 1000);
            if (!ProjectTimeline.ValidValue(property, clamped)) continue;
            byFrame[keyFrame] = new AnimationKeyframe { Frame = keyFrame, Value = clamped, Interpolation = "linear" };
            written++;
        }
        if (written == 0) return 0;
        keys.Clear();
        keys.AddRange(byFrame.Values.OrderBy(key => key.Frame));
        return written;
    }

    private static LayerAnimationTrack EnsureTrack(ProjectTimeline timeline, Guid layerId)
    {
        if (timeline.Tracks.FirstOrDefault(track => track.LayerId == layerId) is { } existing) return existing;
        var created = new LayerAnimationTrack { LayerId = layerId, InFrame = 0, OutFrame = timeline.DurationFrames };
        timeline.Tracks.Add(created);
        return created;
    }

    /// <summary>
    /// A canvas-sized, premultiplied radial flash: a warm core falling off into a crimson rim, so
    /// the default blend reads as a soft red bloom instead of a flat white card.
    /// </summary>
    private static Surface RedFlashSurface(int width, int height)
    {
        var surface = new Surface(width, height);
        double halfWidth = Math.Max(1, width / 2.0), halfHeight = Math.Max(1, height / 2.0);
        for (int y = 0; y < height; y++)
        {
            double vertical = (y + 0.5 - halfHeight) / halfHeight;
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                double horizontal = (x + 0.5 - halfWidth) / halfWidth;
                double radius = Math.Min(1.0, Math.Sqrt(horizontal * horizontal * 0.82 + vertical * vertical * 1.18));
                double glow = Math.Pow(1.0 - radius, 1.6);
                double alpha = 0.16 + 0.84 * glow;
                int red = 255;
                int green = (int)Math.Round(38 + 190 * glow);
                int blue = (int)Math.Round(46 + 160 * glow);
                int alphaByte = (int)Math.Round(235 * alpha);
                int offset = row + x * 4;
                // Surface pixels are premultiplied RGBA, so the color carries the alpha.
                surface.Pixels[offset] = (byte)(red * alphaByte / 255);
                surface.Pixels[offset + 1] = (byte)(green * alphaByte / 255);
                surface.Pixels[offset + 2] = (byte)(blue * alphaByte / 255);
                surface.Pixels[offset + 3] = (byte)alphaByte;
            }
        }
        return surface;
    }
}
