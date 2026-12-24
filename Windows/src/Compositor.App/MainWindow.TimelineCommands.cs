using Compositor.Core;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private int[] timelineSnapTargets = [];
    private void PrepareTimelineSnapping(Guid layer)
    {
        if (Timeline is not { } timeline) { timelineSnapTargets = []; return; }
        timelineSnapTargets = timeline.Tracks.Where(track => track.LayerId != layer).SelectMany(track => new[] { track.InFrame, track.OutFrame })
            .Append(0).Append(timeline.DurationFrames).Append(timelineFrame).Distinct().Order().ToArray();
    }
    private int SnapTimelineFrame(int frame)
    {
        if (timelineSnap?.IsChecked != true || KeyHeld(Windows.System.VirtualKey.Menu) || timelineSnapTargets.Length == 0) return frame;
        int threshold = Math.Clamp((int)Math.Round(7 / timelinePixelsPerFrame), 1, 6);
        int best = frame, distance = threshold + 1;
        foreach (int target in timelineSnapTargets)
        { int delta = Math.Abs(target - frame); if (delta < distance) { distance = delta; best = target; } }
        return distance <= threshold ? best : frame;
    }
    private void OnTimelineContextRequested(object sender, RightTappedRoutedEventArgs e)
    {
        if (document is not { } owner || Timeline is null || timelineExporting) return;
        var point = e.GetPosition(timelineCanvas);
        int row = (int)(timelineVertical.Value + (point.Y - TimelineRulerHeight) / TimelineTrackHeight);
        var rows = TimelineRows;
        if (point.Y < TimelineRulerHeight || row < 0 || row >= rows.Count) return;
        StopTimelinePlayback(); CommitTimelineFields();
        var layer = rows[rows.Count - row - 1]; timelineLayer = layer.Id;
        if (selectedLayerId != layer.Id) SelectEditorLayer(owner, layer.Id); RefreshTimeline();
        var track = Timeline.Tracks.FirstOrDefault(track => track.LayerId == layer.Id); var popup = new MenuFlyout();
        void Add(string key, Action action, bool enabled = true)
        { var item = new MenuFlyoutItem { Text = Loc.T(key), IsEnabled = enabled }; item.Click += (_, _) => action(); popup.Items.Add(item); }
        if (track?.Media is { } media)
        {
            Add("MD_SplitAtPlayhead", SplitSelectedMedia, mediaSplit.IsEnabled);
            Add("MD_Detach", DetachSelectedAudio, mediaDetach.IsEnabled);
            Add(media.Muted ? "MD_Unmute" : "MD_Mute", () => TimelineChange(() => owner.SetMediaAudio(layer.Id, media.Volume, !media.Muted, media.FadeInFrames, media.FadeOutFrames)));
            popup.Items.Add(new MenuFlyoutSeparator());
            Add("TL_DuplicateClip", () => TimelineChange(() => owner.DuplicateLayers([layer.Id]).Count > 0));
            Add("MD_Delete", DeleteSelectedMedia, CanEditTimeline);
            popup.Items.Add(new MenuFlyoutSeparator());
        }
        if (layer.ImageFile != null && track?.PinAttachment == null && track?.Media?.AudioOnly != true)
            Add("LC_Edit", () => _ = ShowLayerConstraintAsync(owner, layer),
                CanEditTimeline && owner.CanEditLayer(layer.Id, LayerLocks.Position));
        if (track?.Constraint != null)
            Add("LC_Remove", () => TimelineChange(() => owner.SetLayerConstraint(layer.Id, null)),
                CanEditTimeline && owner.CanEditLayer(layer.Id, LayerLocks.Position));
        if (track?.Constraint == null && PuppetPinAttachment.Supports(layer, track)
            && Timeline.Tracks.Any(candidate => candidate.LayerId != layer.Id && candidate.Mesh?.PinAnimation is not null))
        {
            bool canBind = CanEditTimeline && owner.CanEditLayer(layer.Id, LayerLocks.Position);
            Add("PA_Edit", () => _ = ShowPuppetAttachmentAsync(owner, layer), canBind);
            if (track?.PinAttachment is not null)
                Add("PA_Remove", () => TimelineChange(() => owner.SetPuppetPinAttachment(layer.Id, null)), canBind);
            popup.Items.Add(new MenuFlyoutSeparator());
        }
        Add("MT_Title", () => OnTrackMotion(sender, e), CanEditTimeline && owner.CanEditLayer(layer.Id, LayerLocks.Position));
        if (CanEditTimelineSource) Add("WS_EditLayerSource", EditTimelineSource);
        Add("TL_Properties", () => SetTimelinePropertiesVisible(true));
        popup.ShowAt(timelineCanvas, point); e.Handled = true;
    }
}
