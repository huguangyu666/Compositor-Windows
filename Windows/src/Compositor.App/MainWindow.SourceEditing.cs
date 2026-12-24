using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private Button timelineEditSource = null!, returnToTimeline = null!;
    private TimelineSourceReturn? sourceEditingReturn;
    private sealed record TimelineSourceReturn(Guid DocumentId, Guid Layer, int Frame, bool Preview,
        double PixelsPerFrame, double Scroll, bool Inspector, bool History);

    private bool CanEditTimelineSource => editingWorkspace && CanEditTimeline && SelectedLayer is not null
        && !SelectedMediaLayer;

    private void EditTimelineSource()
    {
        if (!CanEditTimelineSource || document is not { } owner || SelectedLayer is not { } layer) return;
        CommitTimelineFields(); StopTimelinePlayback();
        sourceEditingReturn = new(owner.Snapshot.Manifest.DocumentId, layer.Id, timelineFrame, TimelinePreviewActive,
            timelinePixelsPerFrame, timelineHorizontal.Value, clipInspectorVisible, historyVisible);
        timelinePreview.IsChecked = false; timelineAppliedMode = null;
        if (layer.IsGroupOrFalse) collapsedGroups.Remove(layer.Id);
        ShowEditingWorkspace(false); ShowHistoryPanel(false);
        ToolCombo.SelectedIndex = (int)(layer.Text is null ? CanvasTool.Move : CanvasTool.Text);
        UpdateEditingLayout();
    }

    private void ReturnFromTimelineSource()
    {
        if (sourceEditingReturn is not { } resume || document is not { } owner
            || resume.DocumentId != owner.Snapshot.Manifest.DocumentId) return;
        CommitInlineText();
        if (ProjectEditsInFlight)
        {
            imageWorkspaceButton.IsChecked = !editingWorkspace;
            editWorkspaceButton.IsChecked = EditingWorkspaceToggle.IsChecked = editingWorkspace;
            SetStatus(Loc.T("TL_FinishEdit")); return;
        }
        CommitTimelineFields();
        if (owner.Snapshot.Manifest.Layers.Any(layer => layer.Id == resume.Layer)) SelectEditorLayer(owner, resume.Layer);
        timelineFrame = Math.Clamp(resume.Frame, 0, (Timeline?.DurationFrames ?? 1) - 1);
        timelinePreview.IsChecked = resume.Preview; timelineAppliedMode = null;
        timelinePixelsPerFrame = resume.PixelsPerFrame; timelineNeedsFit = false;
        sourceEditingReturn = null; ShowEditingWorkspace(true);
        if (resume.Inspector) ShowClipInspector(); else ShowHistoryPanel(resume.History);
        timelineHorizontal.Value = Math.Clamp(resume.Scroll, timelineHorizontal.Minimum, timelineHorizontal.Maximum);
    }

    private void OnTimelineDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (document is not { } owner || Timeline is null || !CanEditTimeline) return;
        var point = e.GetPosition(timelineCanvas);
        int row = (int)(timelineVertical.Value + (point.Y - TimelineRulerHeight) / TimelineTrackHeight);
        var rows = TimelineRows;
        if (point.Y < TimelineRulerHeight || row < 0 || row >= rows.Count) return;
        CommitTimelineFields();
        SelectEditorLayer(owner, rows[rows.Count - row - 1].Id);
        if (point.X < TimelineNamesWidth && CanEditTimelineSource) EditTimelineSource();
        else SetTimelinePropertiesVisible(true);
        e.Handled = true;
    }
}
