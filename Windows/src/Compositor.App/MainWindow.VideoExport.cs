using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Compositor.App;

public sealed partial class MainWindow
{
    /// <summary>
    /// Motion-blurred video export. The image exports write a single frame through WIC; a movie
    /// needs the timeline rendered at a chosen rate, so this path asks for the render settings in
    /// VideoExportDialog, hands the snapshot to VideoExportService (sub-frame interpolation,
    /// shutter-angle blur, optional soundtrack mux), shows its progress in a modal sheet and
    /// reports the result in the status bar. Choosing the menu item again while it runs cancels.
    /// </summary>
    private bool videoExporting;
    private CancellationTokenSource? videoExportCancellation;

    // Remembered options, like lastJpegQuality: the session keeps the last answer. The soundtrack
    // is not remembered; it starts from this timeline's own audio on every run.
    private static VideoExportSettings lastMp4Settings = new();

    private async void OnExportMp4(object sender, RoutedEventArgs e) => await ExportMp4Async();

    private async Task ExportMp4Async()
    {
        if (videoExporting) { videoExportCancellation?.Cancel(); return; }
        if (document is not { } owner || ProjectEditsInFlight || IsFileImporting || timelineExporting) return;
        StopTimelinePlayback(); CommitTimelineFields();
        // The service needs a timeline to know how long the movie is; say so before a picker
        // opens so the answer is about this project, not about a file dialog.
        if (owner.Snapshot.Manifest.Timeline is not { } timeline) { SetStatus(Loc.T("S_Mp4NoTimeline")); return; }

        var sheet = new VideoExportDialog(owner.Snapshot.Manifest.Width, owner.Snapshot.Manifest.Height, timeline,
            lastMp4Settings with { AudioPath = FirstTimelineAudioPath(owner) }, InitializeWithWindow)
        {
            XamlRoot = Content.XamlRoot,
        };
        if (await ShowProjectDialogAsync(sheet) != ContentDialogResult.Primary) return;
        var settings = sheet.Settings;
        lastMp4Settings = settings with { AudioPath = null };
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        var picker = new FileSavePicker
        {
            SettingsIdentifier = "videoExport",
            SuggestedStartLocation = PickerLocationId.VideosLibrary,
            SuggestedFileName = "compositor-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"),
        };
        picker.FileTypeChoices.Add("MP4", [".mp4"]);
        InitializeWithWindow(picker);
        var file = await picker.PickSaveFileAsync();
        if (file is null || windowClosed || !ReferenceEquals(document, owner)) return;

        var snapshot = owner.CaptureSave().Snapshot;
        var options = new VideoExportOptions
        {
            OutputPath = file.Path,
            Fps = settings.Fps,
            ShutterAngleDeg = settings.ShutterAngleDeg,
            MotionBlurSamples = settings.MotionBlurSamples,
            Crf = settings.Crf,
            AudioPath = settings.AudioPath,
        };

        using var cancellation = new CancellationTokenSource();
        videoExportCancellation = cancellation; videoExporting = true;
        SetBusy(true);
        string target = System.IO.Path.GetFileName(file.Path);
        SetStatus(Loc.F("S_Mp4Exporting", settings.Fps, target));

        var progressSheet = new VideoExportProgressDialog(target, settings.Fps, cancellation.Cancel) { XamlRoot = Content.XamlRoot };
        // Render behind a sheet that is already on screen: a failure in the first batch has to
        // hide a dialog that was shown, not race one whose Opened event has not fired yet.
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        progressSheet.Opened += (_, _) => opened.TrySetResult();
        var showing = ShowExportProgressAsync(progressSheet);
        bool retired = false;
        var progress = new Progress<VideoExportProgress>(report =>
        {
            if (windowClosed || retired) return;
            progressSheet.Report(report);
            SetStatus(Loc.F("S_Mp4Progress", report.FramesRendered, report.TotalFrames, Math.Round(report.Fraction * 100)));
        });
        try
        {
            await Task.WhenAny(opened.Task, showing);
            // The encoder's startup (PATH scan, ffmpeg launch) runs off the UI thread so the sheet
            // paints its first frame and the cancel button answers while frames are on their way.
            var result = await Task.Run(() => VideoExportService.ExportMp4Async(snapshot, options, progress, cancellation.Token));
            if (!windowClosed)
                SetStatus(Loc.F("S_Mp4Exported", result.Frames, result.Fps, result.OutputPath,
                    result.Elapsed.TotalSeconds, result.FileSizeBytes / 1048576.0));
        }
        catch (OperationCanceledException)
        {
            if (!windowClosed) SetStatus(Loc.T("S_Mp4Cancelled"));
        }
        catch (Exception ex)
        {
            if (!windowClosed) Report(Loc.T("S_Mp4Failed"), ex);
        }
        finally
        {
            retired = true;
            videoExporting = false; videoExportCancellation = null;
            if (!windowClosed)
            {
                CloseExportProgress(progressSheet, opened);
                try { await showing; }
                catch (Exception ex) { App.Log($"export progress sheet failed: {ex.Message}"); }
                SetBusy(false);
            }
        }
    }

    /// <summary>
    /// Shows the progress sheet while the export runs. The task is not awaited up front: the
    /// export needs the sheet on screen first, and this task completes when the sheet closes.
    /// </summary>
    private async Task ShowExportProgressAsync(ContentDialog sheet)
    {
        projectDialogDepth++;
        try { await sheet.ShowAsync(); }
        finally { projectDialogDepth--; }
    }

    /// <summary>Hides the progress sheet, or schedules the hide for the moment it first opens.</summary>
    private static void CloseExportProgress(ContentDialog sheet, TaskCompletionSource opened)
    {
        if (opened.Task.IsCompleted) sheet.Hide();
        else sheet.Opened += (_, _) => sheet.Hide();
    }

    /// <summary>
    /// The soundtrack the mux pass should carry: the first imported asset that has audio and still
    /// resolves to a file on disk. A missing or moved media file simply leaves the movie silent.
    /// </summary>
    private static string? FirstTimelineAudioPath(EditorDocument owner)
    {
        foreach (var asset in owner.Snapshot.Manifest.Media?.Where(asset => asset.HasAudio)
            ?? Enumerable.Empty<ProjectMediaAsset>())
        {
            if (owner.MediaFiles.TryGetValue(asset.Id, out string? path) && File.Exists(path)) return path;
        }
        return null;
    }
}
