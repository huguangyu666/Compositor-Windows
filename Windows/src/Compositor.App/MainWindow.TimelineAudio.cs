using Compositor.Core;
using Compositor.Media;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<Guid, float[]> timelineWaveforms = [];
    private CancellationTokenSource? timelineWaveCancellation;
    private EditorDocument? timelineWaveOwner;

    private void ScheduleTimelineWaveforms(EditorDocument owner)
    {
        timelineWaveCancellation?.Cancel();
        if (!ReferenceEquals(timelineWaveOwner, owner)) { timelineWaveforms.Clear(); timelineWaveOwner = owner; }
        var sources = owner.Snapshot.Manifest.Media?.Where(asset => asset.HasAudio && !timelineWaveforms.ContainsKey(asset.Id)).Take(128 - timelineWaveforms.Count).ToArray() ?? [];
        if (sources.Length == 0) return;
        var files = new Dictionary<Guid, string>(owner.MediaFiles);
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(mediaLifetime.Token); timelineWaveCancellation = cancellation;
        _ = Task.Run(async () =>
        {
            try
            {
                var tools = MediaTools;
                foreach (var asset in sources)
                {
                    cancellation.Token.ThrowIfCancellationRequested(); if (!files.TryGetValue(asset.Id, out string? path)) continue;
                    try
                    {
                        float[] peaks = await AudioWaveform.ReadAsync(tools, path, TimeSpan.FromTicks(asset.DurationTicks), 2048, cancellation.Token);
                        float peak = peaks.Max();
                        if (peak > 0) for (int i = 0; i < peaks.Length; i++) peaks[i] /= peak;
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (windowClosed || !ReferenceEquals(document, owner) || !ReferenceEquals(timelineWaveCancellation, cancellation) || cancellation.IsCancellationRequested) return;
                            timelineWaveforms[asset.Id] = peaks; timelineCanvas.Invalidate();
                        });
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { App.Log("Audio waveform: " + ex.Message); }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { App.Log("Audio waveform: " + ex.Message); }
        });
    }
}
