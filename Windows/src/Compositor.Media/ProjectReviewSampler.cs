using Compositor.Core;

namespace Compositor.Media;

public sealed record ProjectReviewSampling(
    IReadOnlyList<ProjectReviewFrame> Frames,
    ProjectReviewAudio? Audio,
    IReadOnlyList<string> Warnings);

/// <summary>Bounded, deterministic frame and audio sampling for offline project review.</summary>
public static class ProjectReviewSampler
{
    public static async Task<ProjectReviewSampling> SampleAsync(
        ProjectSnapshot snapshot,
        FfmpegTools tools,
        int maxSamples = 96,
        int maximumEdge = 720,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(tools);
        if (maxSamples is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(maxSamples));
        if (maximumEdge is < 16 or > 4096) throw new ArgumentOutOfRangeException(nameof(maximumEdge));
        if (snapshot.Manifest.Timeline is not { DurationFrames: > 0 } timeline)
            return new ProjectReviewSampling([], null, []);

        var warnings = new List<string>();
        var frames = new List<ProjectReviewFrame>();
        using var provider = new MediaFrameProvider(tools, 64L * 1024 * 1024);
        foreach (int frame in SampleFrames(timeline.DurationFrames, maxSamples))
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                var evaluated = await provider.EvaluateAsync(snapshot, frame, maximumEdge, cancellation);
                frames.Add(new ProjectReviewFrame(frame, evaluated));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                warnings.Add($"frame {frame}: {ex.Message}");
            }
        }

        float[]? peaks = null;
        try
        {
            peaks = await SampleAudioAsync(snapshot, tools, timeline, warnings, cancellation);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            warnings.Add("audio: " + ex.Message);
        }
        return new ProjectReviewSampling(frames, peaks is null ? null : new ProjectReviewAudio(peaks), warnings);
    }

    public static IReadOnlyList<int> SampleFrames(int durationFrames, int maxSamples)
    {
        if (durationFrames < 1) return [];
        if (maxSamples < 1) throw new ArgumentOutOfRangeException(nameof(maxSamples));
        if (durationFrames <= maxSamples) return Enumerable.Range(0, durationFrames).ToArray();
        if (maxSamples == 1) return [0];

        var frames = new SortedSet<int>();
        for (int i = 0; i < maxSamples; i++)
        {
            double position = i * (durationFrames - 1) / (double)(maxSamples - 1);
            frames.Add((int)Math.Round(position, MidpointRounding.AwayFromZero));
        }
        return frames.ToArray();
    }

    private static async Task<float[]?> SampleAudioAsync(
        ProjectSnapshot snapshot,
        FfmpegTools tools,
        ProjectTimeline timeline,
        List<string> warnings,
        CancellationToken cancellation)
    {
        var tracks = MediaExporter.AudioTracks(snapshot)
            .Where(track => track.OutFrame > 0 && track.InFrame < timeline.DurationFrames)
            .ToArray();
        if (tracks.Length == 0) return null;

        var result = new float[timeline.DurationFrames];
        var cache = new Dictionary<Guid, float[]>();
        bool any = false;
        foreach (var track in tracks)
        {
            var clip = track.Media!;
            var asset = snapshot.Manifest.Media?.FirstOrDefault(item => item.Id == clip.AssetId);
            if (asset is not { HasAudio: true }) continue;
            if (!snapshot.MediaFiles.TryGetValue(asset.Id, out string? path) || !File.Exists(path))
            {
                warnings.Add($"audio asset {asset.Id}: source file is unavailable");
                continue;
            }
            if (!cache.TryGetValue(asset.Id, out var sourcePeaks))
            {
                int count = Math.Clamp(
                    (int)Math.Ceiling(TimeSpan.FromTicks(asset.DurationTicks).TotalSeconds * 120),
                    16, 8192);
                sourcePeaks = await AudioWaveform.ReadAsync(
                    tools, path, TimeSpan.FromTicks(asset.DurationTicks), count, cancellation);
                cache[asset.Id] = sourcePeaks;
            }
            any = true;
            int first = Math.Max(0, track.InFrame);
            int last = Math.Min(timeline.DurationFrames, track.OutFrame);
            for (int frame = first; frame < last; frame++)
            {
                long sourceTicks = clip.SourceTicksAt(track, frame, timeline.FramesPerSecond);
                double fraction = Math.Clamp(sourceTicks / (double)asset.DurationTicks, 0, 0.999999);
                int index = Math.Min(sourcePeaks.Length - 1, (int)(fraction * sourcePeaks.Length));
                float gain = (float)(clip.Volume * FadeGain(clip, track, frame));
                float value = Math.Clamp(sourcePeaks[index] * gain, 0, 1);
                if (value > result[frame]) result[frame] = value;
            }
        }
        return any ? result : null;
    }

    private static double FadeGain(MediaClip clip, LayerAnimationTrack track, int frame)
    {
        double gain = 1;
        if (clip.FadeInFrames > 0)
            gain = Math.Min(gain, (frame - track.InFrame + 1) / (double)clip.FadeInFrames);
        if (clip.FadeOutFrames > 0)
            gain = Math.Min(gain, (track.OutFrame - frame) / (double)clip.FadeOutFrames);
        return Math.Clamp(gain, 0, 1);
    }
}
