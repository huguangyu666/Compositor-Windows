using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private sealed record RenderedTimelinePreview(EditorDocument Owner, Guid History, string Path,
        long Size, DateTime WriteTime, bool Temporary);

    private RenderedTimelinePreview? renderedTimelinePreview;
    private MediaPlayer? renderedTimelinePlayer;
    private MediaPlayerElement? renderedTimelineView;

    private void RememberRenderedTimelinePreview(EditorDocument owner, Guid history, string path, bool temporary)
    {
        ClearRenderedTimelinePreview();
        var file = new FileInfo(path);
        renderedTimelinePreview = new(owner, history, file.FullName, file.Length, file.LastWriteTimeUtc, temporary);
    }

    private void ClearRenderedTimelinePreview()
    {
        var preview = renderedTimelinePreview;
        renderedTimelinePreview = null;
        if (preview is not { Temporary: true }) return;
        try { File.Delete(preview.Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { App.Log("Rendered preview cleanup: " + ex.Message); }
    }

    private async Task PrepareRenderedTimelinePreviewAsync()
    {
        if (timelineExporting) { timelineExportCancellation?.Cancel(); return; }
        StopTimelinePlayback();
        if (!CanEditTimeline || Timeline is null) return;
        string path = Path.Combine(mediaStaging, "preview-" + Guid.NewGuid().ToString("N") + ".mp4");
        await ExportMediaAsync(path, forPreview: true);
    }

    private async Task<bool> TryPlayRenderedTimelinePreviewAsync(EditorDocument owner, ProjectTimeline timeline,
        int startFrame, CancellationToken cancellation)
    {
        if (!editingWorkspace || renderedTimelinePreview is not { } preview || !ReferenceEquals(preview.Owner, owner)
            || preview.History != owner.CurrentHistoryId) return false;
        MediaPlayer? player = null; MediaPlayerElement? view = null;
        try
        {
            var info = new FileInfo(preview.Path);
            if (!info.Exists || info.Length != preview.Size || info.LastWriteTimeUtc != preview.WriteTime)
            { ClearRenderedTimelinePreview(); return false; }
            var file = await StorageFile.GetFileFromPathAsync(preview.Path).AsTask(cancellation);
            player = new MediaPlayer { AutoPlay = false, IsLoopingEnabled = timeline.Loop };
            player.CommandManager.IsEnabled = false;
            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            player.MediaOpened += (_, _) => opened.TrySetResult();
            player.MediaFailed += (sender, args) =>
            {
                if (opened.TrySetException(new IOException(args.ErrorMessage))) return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!ReferenceEquals(renderedTimelinePlayer, sender)) return;
                    StopTimelinePlayback(); ClearRenderedTimelinePreview(); RefreshTimeline();
                    SetStatus(Loc.T("TL_RenderedPreviewUnavailable"));
                });
            };
            player.MediaEnded += (sender, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(renderedTimelinePlayer, sender) || timeline.Loop) return;
                SeekTimeline(timeline.DurationFrames - 1, stop: false); StopTimelinePlayback(); RefreshTimeline();
            });
            player.Source = MediaSource.CreateFromStorageFile(file);
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
            if (windowClosed || !ReferenceEquals(document, owner) || preview.History != owner.CurrentHistoryId) return false;
            cancellation.ThrowIfCancellationRequested();
            view = new MediaPlayerElement { AreTransportControlsEnabled = false, IsHitTestVisible = false, Stretch = Stretch.Fill };
            view.SetMediaPlayer(player);
            CanvasHost.Children.Insert(0, view);
            player.PlaybackSession.Position = TimeSpan.FromSeconds((double)startFrame / timeline.FramesPerSecond);
            player.Play();
            renderedTimelineView = view;
            renderedTimelinePlayer = player;
            player = null;
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Log("Rendered preview playback: " + ex.Message);
            ClearRenderedTimelinePreview();
            return false;
        }
        finally
        {
            if (player is not null)
            {
                if (view is not null) CanvasHost.Children.Remove(view);
                player.Dispose();
            }
        }
    }

    private void StopRenderedTimelinePreview()
    {
        if (renderedTimelineView is { } view) CanvasHost.Children.Remove(view);
        renderedTimelineView = null;
        var player = renderedTimelinePlayer;
        renderedTimelinePlayer = null;
        player?.Dispose();
    }
}
