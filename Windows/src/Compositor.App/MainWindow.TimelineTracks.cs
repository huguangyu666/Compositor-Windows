using Compositor.Core;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Numerics;
using Windows.Foundation;
using Windows.System;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private int timelineNameHoverRow = -1;
    private string? timelineNameHoverText;
    private ToolTip? timelineNameTip;
    private int? pendingTimelineDragFrame;
    private bool timelineDragFrameQueued;

    // WordEllipsis keeps a "…" on names the track column cannot fit; a hard character cut reads as
    // a broken label rather than a shortened one.
    private readonly CanvasTextFormat timelineTrackFont = new() { FontSize = 12, WordWrapping = CanvasWordWrapping.NoWrap,
        TrimmingGranularity = CanvasTextTrimmingGranularity.Character, VerticalAlignment = CanvasVerticalAlignment.Center };
    private readonly CanvasTextFormat timelineSmallFont = new() { FontSize = 11, WordWrapping = CanvasWordWrapping.NoWrap,
        TrimmingGranularity = CanvasTextTrimmingGranularity.Character, VerticalAlignment = CanvasVerticalAlignment.Center };

    private void DrawTimeline(CanvasControl sender, CanvasDrawEventArgs e)
    {
        if (document is not { } owner || Timeline is not { } timeline) return;
        var draw = e.DrawingSession; double width = sender.ActualWidth, height = sender.ActualHeight;
        if (width <= TimelineNamesWidth || height <= TimelineRulerHeight) return;
#if DEBUG
        long drawStart = System.Diagnostics.Stopwatch.GetTimestamp(), drawBytes = GC.GetAllocatedBytesForCurrentThread();
#endif
        var tracks = timeline.Tracks.ToDictionary(track => track.LayerId);
        var assets = owner.Snapshot.Manifest.Media?.ToDictionary(asset => asset.Id);
        draw.FillRectangle(new Rect(0, 0, width, TimelineRulerHeight), Tokens.SurfaceChrome);
        draw.DrawText(Loc.T("TL_TrackHeading"), new Rect(14, 0, TimelineNamesWidth - 20, TimelineRulerHeight), Tokens.TextTertiary, timelineSmallFont);
        // Beats sit on the ruler behind its ticks and labels so the time labels stay readable.
        DrawTimelineBeatMarkers(sender, draw, width, timeline);
        int step = TimelineRulerStep(timeline.FramesPerSecond, timelinePixelsPerFrame);
        int start = (int)timelineHorizontal.Value / step * step;
        using (draw.CreateLayer(1, new Rect(TimelineNamesWidth, 0, width - TimelineNamesWidth, height)))
            for (int frame = start; frame <= timeline.DurationFrames && TimelineX(frame) <= width; frame += step)
            {
                float x = (float)TimelineX(frame);
                draw.DrawLine(x, (float)TimelineRulerHeight, x, (float)height, Tokens.BorderSubtle);
                draw.DrawLine(x, (float)TimelineRulerHeight - 9, x, (float)TimelineRulerHeight, Tokens.TextTertiary);
                if (step > 1)
                {
                    float minor = (float)TimelineX(frame + step / 2);
                    draw.DrawLine(minor, (float)TimelineRulerHeight - 4, minor, (float)TimelineRulerHeight, Tokens.BorderStrong);
                }
                string time = frame % timeline.FramesPerSecond == 0 ? $"{frame / timeline.FramesPerSecond / 60:00}:{frame / timeline.FramesPerSecond % 60:00}"
                    : $"{frame / timeline.FramesPerSecond / 60:00}:{frame / timeline.FramesPerSecond % 60:00}:{frame % timeline.FramesPerSecond:00}";
                draw.DrawText(time, new Rect(x + 7, 0, 82, TimelineRulerHeight - 4), Tokens.TextSecondary, timelineSmallFont);
            }
        var layers = TimelineRows;
        bool compact = TimelineTracksAreCompact; double trackHeight = TimelineTrackHeight;
        var activeRoot = TimelineClipRoot(timelineLayer);
        int first = (int)timelineVertical.Value; double fraction = timelineVertical.Value - first;
        int count = (int)Math.Ceiling((height - TimelineRulerHeight) / trackHeight + fraction);
        using (draw.CreateLayer(1, new Rect(0, TimelineRulerHeight, width, height - TimelineRulerHeight)))
            for (int row = first; row < Math.Min(layers.Count, first + count); row++)
            {
                var layer = layers[layers.Count - row - 1]; double y = TimelineRulerHeight + (row - first - fraction) * trackHeight;
                bool selected = activeRoot == layer.Id; var track = tracks.GetValueOrDefault(layer.Id); var media = track?.Media;
                var asset = media is null ? null : assets?.GetValueOrDefault(media.AssetId);
                bool audio = media is not null && (media.AudioOnly || asset?.HasVideo != true);
                bool web = layer.WebScene is not null;
                var accent = audio ? Tokens.ClipAudio : media is not null ? Tokens.ClipMedia : web ? Tokens.ClipWeb
                    : layer.Text is not null ? Tokens.ClipText : layer.Adjustment is not null ? Tokens.ClipAdjustment : Tokens.ClipOther;
                if (selected) draw.FillRectangle(new Rect(TimelineNamesWidth, y, width - TimelineNamesWidth, trackHeight), Tokens.SurfaceActive);
                draw.FillRectangle(new Rect(0, y, TimelineNamesWidth, trackHeight), selected ? Tokens.SurfaceChrome : Tokens.SurfacePanel);
                if (selected) draw.FillRectangle(new Rect(0, y + 1, 3, trackHeight - 2), accent);
                double posterSize = compact ? 28 : 40, posterY = y + (trackHeight - posterSize) / 2;
                draw.FillRoundedRectangle(new Rect(12, posterY, posterSize + 4, posterSize), 4, 4, Tokens.SurfaceChrome);
                string symbol = audio ? "A" : media is not null ? "V" : web ? "W" : layer.Text is not null ? "T" : layer.Adjustment is not null ? "fx" : layer.IsGroupOrFalse ? "G" : "P";
                double posterCenter = 14 + posterSize / 2, nameX = 28 + posterSize;
                var poster = !audio ? TimelineThumbnail(TimelinePosterKey(layer, owner.Snapshot.Images.GetValueOrDefault(layer.Id))) : null;
                if (poster is not null)
                {
                    double scale = Math.Min(posterSize / poster.Size.Width, (posterSize - 4) / poster.Size.Height);
                    draw.DrawImage(poster, new Rect(posterCenter - poster.Size.Width * scale / 2, y + trackHeight / 2 - poster.Size.Height * scale / 2,
                        poster.Size.Width * scale, poster.Size.Height * scale), new Rect(0, 0, poster.Size.Width, poster.Size.Height));
                }
                else draw.DrawText(symbol, new Rect(posterCenter - 6, posterY, 24, posterSize), accent, timelineTrackFont);
                draw.DrawText(LayerDisplayName(layer), new Rect(nameX, y + (compact ? 0 : 24), TimelineNamesWidth - nameX - 12, compact ? trackHeight : 22),
                    layer.IsVisible ? Tokens.TextPrimary : Tokens.TextDisabled, timelineTrackFont);
                if (!compact)
                {
                    string kind = audio ? Loc.T("TL_Audio") : media is not null ? Loc.T("TL_Video") : web ? Loc.T("WS_Name")
                        : layer.Text is not null ? Loc.T("TL_TextTrack") : Loc.T("TL_ImageTrack");
                    string subtitle = media?.Muted == true ? kind + " · " + Loc.T("MD_Mute") : kind;
                    draw.DrawText(subtitle, new Rect(nameX, y + 48, TimelineNamesWidth - nameX - 12, 20), Tokens.TextTertiary, timelineSmallFont);
                }
                draw.DrawLine(0, (float)(y + trackHeight), (float)width, (float)(y + trackHeight), Tokens.BorderSubtle);
                int clipIn = track?.InFrame ?? 0, clipOut = track?.OutFrame ?? timeline.DurationFrames;
                if (timelineDrag is { } drag && drag.Layer == layer.Id && drag.Kind is "in" or "out" or "clip") (clipIn, clipOut) = TimelineDragClip(drag);
                using (draw.CreateLayer(1, new Rect(TimelineNamesWidth, y, width - TimelineNamesWidth, trackHeight)))
                {
                    double x0 = TimelineX(clipIn), x1 = TimelineX(clipOut);
                    if (x1 < TimelineNamesWidth || x0 > width) continue;
                    var rect = new Rect(x0 + 1, y + 6, Math.Max(2, x1 - x0 - 2), trackHeight - 12);
                    draw.FillRoundedRectangle(rect, 4f, 4f, selected ? Tokens.SurfaceActive : Tokens.SurfacePanelAlt);
                    draw.DrawRoundedRectangle(rect, 4f, 4f, selected ? Tokens.Accent : Tokens.BorderSubtle, 1f);
                    draw.FillRectangle(new Rect(rect.X + 1, rect.Y + 3, 3, Math.Max(2, rect.Height - 6)), accent);
                    if (x1 - x0 > 42 && !(compact && audio))
                        draw.DrawText(LayerDisplayName(layer), new Rect(Math.Max(x0 + 10, TimelineNamesWidth + 5), y + (compact ? 0 : 7),
                            Math.Max(0, Math.Min(x1 - 10, width) - Math.Max(x0 + 10, TimelineNamesWidth + 5)), compact ? trackHeight : 20), Tokens.TextPrimary, timelineTrackFont);
                    if (!compact && !audio) DrawTimelineFilmstrip(draw, layer, track, asset, clipIn, clipOut, y, width);
                    if (asset?.HasAudio == true && media is not null && track is not null && timelineWaveforms.TryGetValue(asset.Id, out var peaks))
                    {
                        double center = audio ? y + (compact ? trackHeight / 2 : 58) : y + trackHeight - (compact ? 10 : 15), amplitude = audio ? (compact ? 12 : 23) : 4;
                        if (!audio) draw.FillRectangle(new Rect(Math.Max(x0 + 2, TimelineNamesWidth), center - 7,
                            Math.Max(0, Math.Min(x1 - 2, width) - Math.Max(x0 + 2, TimelineNamesWidth)), 14), Tokens.WithAlpha(Tokens.CanvasSurround, 190));
                        else draw.DrawLine((float)Math.Max(x0 + 7, TimelineNamesWidth), (float)center, (float)Math.Min(x1 - 7, width), (float)center, Tokens.WithAlpha(Tokens.ClipAudio, 150));
                        var ink = media.Muted ? Tokens.TextDisabled : audio ? Tokens.ClipAudio : Tokens.ClipMedia;
                        for (double x = Math.Max(x0 + 7, TimelineNamesWidth + 2); x < Math.Min(x1 - 6, width); x += 3)
                        {
                            double atFrame = timelineHorizontal.Value + (x - TimelineNamesWidth) / timelinePixelsPerFrame;
                            int waveformIn = timelineDrag is { Kind: "clip" } movingClip && movingClip.Layer == layer.Id ? clipIn : track.InFrame;
                            double sourceTicks = media.SourceInTicks + (atFrame - waveformIn) * TimeSpan.TicksPerSecond / timeline.FramesPerSecond * media.Speed;
                            int bin = Math.Clamp((int)(sourceTicks / asset.DurationTicks * (peaks.Length - 1)), 0, peaks.Length - 1);
                            float half = (float)Math.Max(.5, Math.Sqrt(peaks[bin]) * amplitude);
                            draw.DrawLine((float)x, (float)center - half, (float)x, (float)center + half, ink, 1);
                        }
                    }
                    float trimTop = (float)(y + (compact ? 13 : 34)), trimBottom = (float)(y + trackHeight - (compact ? 13 : 26));
                    draw.DrawLine((float)x0 + 4, trimTop, (float)x0 + 4, trimBottom, accent, 2);
                    draw.DrawLine((float)x1 - 4, trimTop, (float)x1 - 4, trimBottom, accent, 2);
                    if (selected) draw.DrawRoundedRectangle(rect, 4, 4, accent, 1.5f);
                    if (track is not null)
                        foreach (int frame in Enum.GetValues<AnimationProperty>().SelectMany(track.Keys).Select(key => TimelineKeyToFrame(track, key.Frame)).Where(frame => frame >= clipIn && frame < clipOut).Distinct())
                        {
                            double x = TimelineX(timelineDrag is { Kind: "key" } moving && moving.Layer == layer.Id && moving.Key == frame ? timelineFrame : frame);
                            if (x < TimelineNamesWidth - 8 || x > width + 8) continue;
                            var ink = selected && frame == timelineFrame ? Tokens.Accent : Tokens.TextSecondary;
                            float cx = (float)x, cy = (float)(y + trackHeight / 2);
                            draw.FillCircle(cx, cy, 6, Tokens.SurfaceWindow);
                            draw.DrawLine(cx, cy - 4, cx + 4, cy, ink, 2); draw.DrawLine(cx + 4, cy, cx, cy + 4, ink, 2);
                            draw.DrawLine(cx, cy + 4, cx - 4, cy, ink, 2); draw.DrawLine(cx - 4, cy, cx, cy - 4, ink, 2);
                        }
                }
            }
        draw.DrawLine((float)TimelineNamesWidth, 0, (float)TimelineNamesWidth, (float)height, Tokens.BorderStrong);
        DrawTimelineBeatTooltip(sender, draw, width, timeline);
#if DEBUG
        timelineDrawProbe?.Invoke(System.Diagnostics.Stopwatch.GetElapsedTime(drawStart).TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - drawBytes);
#endif
    }

    /// <summary>Pins detected beats onto the ruler: thin amber ticks, taller crimson diamonds for drops.</summary>
    private void DrawTimelineBeatMarkers(CanvasControl sender, CanvasDrawingSession draw, double width, ProjectTimeline timeline)
    {
        var markers = detectedBeatMarkers;
        if (markers.Count == 0) return;
        double ruler = TimelineRulerHeight, pointScale = Math.Max(1f, sender.Dpi) / 96;
        float hairline = (float)(1 / pointScale), heavy = (float)(2 / pointScale), tail = (float)(ruler - 1);
        Windows.UI.Color amber = Tokens.WithAlpha(Tokens.Accent, 212), crimson = Tokens.Danger, halo = Tokens.WithAlpha(Tokens.Danger, 44);
        using (draw.CreateLayer(1, new Rect(TimelineNamesWidth, 0, width - TimelineNamesWidth, ruler)))
        {
            float previous = float.NegativeInfinity;
            for (int index = 0; index < markers.Count; index++)
            {
                var marker = markers[index];
                if (marker.Frame < 0 || marker.Frame >= timeline.DurationFrames) continue;
                double x = TimelineX(marker.Frame);
                if (x < TimelineNamesWidth - 2 || x > width + 2) continue;
                // Snap to whole device pixels so the hairlines stay crisp at any display scale.
                float center = marker.IsDrop ? (float)(Math.Round(x * pointScale) / pointScale)
                    : (float)((Math.Floor(x * pointScale) + .5) / pointScale);
                // Overlapping beats would smear into a block; keep the first of each cluster.
                if (!marker.IsDrop && center - previous < 2.5f) continue;
                if (!marker.IsDrop) previous = center;
                var ink = marker.IsDrop ? crimson : amber;
                float headY = (float)(ruler - (marker.IsDrop ? 19 : 10.5)), extent = marker.IsDrop ? 4f : 2.5f;
                if (marker.IsDrop && index == timelineBeatHover) draw.FillCircle(center, headY, extent + 3.5f, halo);
                draw.DrawLine(center, headY + extent, center, tail, ink, marker.IsDrop ? heavy : hairline);
                // A 45-degree square reads as the diamond head without allocating geometry.
                float half = extent * .7071f;
                draw.Transform = Matrix3x2.CreateRotation((float)(Math.PI / 4)) * Matrix3x2.CreateTranslation(center, headY);
                draw.FillRectangle(new Rect(-half, -half, half * 2, half * 2), ink);
                draw.Transform = Matrix3x2.Identity;
            }
        }
    }

    /// <summary>Frame/time readout for the drop marker under the pointer.</summary>
    private void DrawTimelineBeatTooltip(CanvasControl sender, CanvasDrawingSession draw, double width, ProjectTimeline timeline)
    {
        if (timelineBeatHover < 0 || timelineBeatHover >= detectedBeatMarkers.Count) return;
        var marker = detectedBeatMarkers[timelineBeatHover];
        string text = $"{TimelineTimecode(marker.Frame, timeline.FramesPerSecond)}  ·  {Loc.T("PK_Frame")} {marker.Frame}";
        using var layout = new CanvasTextLayout(sender, text, timelineSmallFont, 0, 0);
        double textWidth = layout.LayoutBounds.Width, chipWidth = textWidth + 18, chipHeight = 20;
        double left = Math.Clamp(TimelineX(marker.Frame) - chipWidth / 2, TimelineNamesWidth + 4,
            Math.Max(TimelineNamesWidth + 4, width - chipWidth - 4));
        double top = TimelineRulerHeight + 4;
        draw.FillRoundedRectangle(new Rect(left, top, chipWidth, chipHeight), (float)Tokens.RadiusCard, (float)Tokens.RadiusCard, Tokens.WithAlpha(Tokens.SurfaceWindow, 242));
        draw.DrawRoundedRectangle(new Rect(left, top, chipWidth, chipHeight), (float)Tokens.RadiusCard, (float)Tokens.RadiusCard, Tokens.WithAlpha(Tokens.Danger, 150), 1);
        draw.DrawText(text, new Rect(left + 9, top, textWidth + 4, chipHeight), Tokens.TextPrimary, timelineSmallFont);
    }

    /// <summary>The track column truncates long layer names; hovering one shows the whole label.</summary>
    private void UpdateTimelineNameHover(Point position)
    {
        int row = -1; string? text = null;
        if (Timeline is not null && position.X < TimelineNamesWidth && position.Y > TimelineRulerHeight)
        {
            var layers = TimelineRows; double trackHeight = TimelineTrackHeight;
            if (trackHeight > 0 && layers.Count > 0)
            {
                int index = (int)Math.Floor((position.Y - TimelineRulerHeight) / trackHeight + timelineVertical.Value);
                if (index >= 0 && index < layers.Count)
                {
                    row = index;
                    text = LayerDisplayName(layers[layers.Count - index - 1]);
                }
            }
        }
        if (row == timelineNameHoverRow && string.Equals(text, timelineNameHoverText, StringComparison.Ordinal)) return;
        timelineNameHoverRow = row; timelineNameHoverText = text;
        if (timelineNameTip is null)
        {
            timelineNameTip = new ToolTip();
            ToolTipService.SetToolTip(timelineCanvas, timelineNameTip);
        }
        timelineNameTip.Content = text;
        ToolTipService.SetToolTip(timelineCanvas, row >= 0 ? timelineNameTip : null);
    }

    private void ClearTimelineNameHover()
    {
        if (timelineNameHoverRow < 0) return;
        timelineNameHoverRow = -1; timelineNameHoverText = null;
        ToolTipService.SetToolTip(timelineCanvas, null);
    }

    /// <summary>Tracks which drop marker the pointer rests on so its readout can be drawn.</summary>
    private void UpdateTimelineBeatHover(Point position)
    {
        int hovered = -1;
        if (detectedBeatMarkers.Count > 0 && position.Y <= TimelineRulerHeight && position.X >= TimelineNamesWidth)
        {
            double nearest = 7;
            for (int index = 0; index < detectedBeatMarkers.Count; index++)
            {
                var marker = detectedBeatMarkers[index];
                if (!marker.IsDrop) continue;
                double distance = Math.Abs(TimelineX(marker.Frame) - position.X);
                if (distance <= nearest) { nearest = distance; hovered = index; }
            }
        }
        if (hovered == timelineBeatHover) return;
        timelineBeatHover = hovered; timelineCanvas.Invalidate();
    }

    private void ClearTimelineBeatHover()
    {
        if (timelineBeatHover < 0) return;
        timelineBeatHover = -1; timelineCanvas.Invalidate();
    }

    private static int TimelineRulerStep(int fps, double pixelsPerFrame)
    {
        double minFrames = 84 / pixelsPerFrame;
        if (minFrames <= fps)
        {
            int frames = 1;
            while (frames < minFrames) frames *= 2;
            return Math.Min(fps, frames);
        }
        int decade = fps;
        while (minFrames > 5 * decade) decade *= 10;
        return minFrames <= decade ? decade : minFrames <= 2 * decade ? 2 * decade : 5 * decade;
    }

    private void OnTimelinePressed(object sender, PointerRoutedEventArgs e)
    {
        if (Timeline is not { } timeline || document is not { } owner || timelineExporting) return;
        var point = e.GetCurrentPoint(timelineCanvas); if (!point.Properties.IsLeftButtonPressed) return;
        CommitTimelineFields(); StopTimelinePlayback(); timelineCanvas.Focus(FocusState.Programmatic);
        ClearTimelineBeatHover();
        double x = point.Position.X, y = point.Position.Y;
        if (y < TimelineRulerHeight && x >= TimelineNamesWidth)
        {
            int frame = TimelineAt(x);
            timelineDrag = (Guid.Empty, "seek", 0, 0, 0, frame, x, e.Pointer.PointerId);
            SeekTimeline(frame);
        }
        else
        {
            if (y < TimelineRulerHeight) return;
            int row = (int)(timelineVertical.Value + (y - TimelineRulerHeight) / TimelineTrackHeight);
            var rows = TimelineRows;
            if (row < 0 || row >= rows.Count) return;
            var layer = rows[rows.Count - row - 1]; timelineLayer = layer.Id;
            if (selectedLayerId != layer.Id) SelectEditorLayer(owner, layer.Id);
            if (x < TimelineNamesWidth) { RefreshTimeline(); e.Handled = true; return; }
            var track = timeline.Tracks.FirstOrDefault(track => track.LayerId == layer.Id);
            int start = track?.InFrame ?? 0, end = track?.OutFrame ?? timeline.DurationFrames;
            int? key = track is null ? null : Enum.GetValues<AnimationProperty>().SelectMany(track.Keys).Select(key => TimelineKeyToFrame(track, key.Frame)).Distinct()
                .Where(frame => Math.Abs(TimelineX(frame) - x) <= 7).OrderBy(frame => Math.Abs(TimelineX(frame) - x)).Cast<int?>().FirstOrDefault();
            string kind = key is not null ? "key" : Math.Abs(x - TimelineX(start)) < 7 ? "in" : Math.Abs(x - TimelineX(end)) < 7 ? "out"
                : x >= TimelineX(start) && x < TimelineX(end) ? "clip" : "seek";
            timelineDrag = (layer.Id, kind, start, end, key ?? -1, TimelineAt(x), x, e.Pointer.PointerId);
            if (kind is "seek" or "key") SeekTimeline(key ?? TimelineAt(x));
            PrepareTimelineSnapping(layer.Id);
        }
        MoveTimelineDrag(x); timelineCanvas.CapturePointer(e.Pointer); RefreshTimeline(); e.Handled = true;
    }
    private void OnTimelineMoved(object sender, PointerRoutedEventArgs e)
    {
        if (timelineDrag is not { } drag)
        {
            var position = e.GetCurrentPoint(timelineCanvas).Position;
            UpdateTimelineBeatHover(position); UpdateTimelineNameHover(position); return;
        }
        if (drag.Pointer != e.Pointer.PointerId) return;
        MoveTimelineDrag(e.GetCurrentPoint(timelineCanvas).Position.X);
        e.Handled = true;
    }
    private void MoveTimelineDrag(double x)
    {
        if (timelineDrag is not { } drag) return;
        if (drag.Kind == "seek") MoveTimelinePlayhead(x);
        else if (drag.Kind == "key") MoveTimelinePlayhead(TimelineX(drag.Key) + x - drag.X);
        QueueTimelineDrag(TimelineDragAt(x));
    }
    private int TimelineDragAt(double x) => timelineDrag is { Kind: "key" } drag
        ? Math.Clamp(drag.Key + (int)Math.Round((x - drag.X) / timelinePixelsPerFrame), 0, (Timeline?.DurationFrames ?? 1) - 1)
        : TimelineAt(x);
    private void QueueTimelineDrag(int frame)
    {
        if (timelineDrag is not { } drag) return;
        pendingTimelineDragFrame = frame;
        if (timelineDragFrameQueued) return;
        if (frame == (drag.Kind is "seek" or "key" ? timelineFrame : drag.Anchor))
        { pendingTimelineDragFrame = null; return; }
        timelineDragFrameQueued = true; CompositionTarget.Rendering += OnTimelineDragFrame;
    }
    private void OnTimelineDragFrame(object? sender, object args) => FlushTimelineDrag();
    private void FlushTimelineDrag()
    {
        if (timelineDragFrameQueued) CompositionTarget.Rendering -= OnTimelineDragFrame;
        timelineDragFrameQueued = false;
        int? frame = pendingTimelineDragFrame; pendingTimelineDragFrame = null;
        if (windowClosed || frame is null || timelineDrag is not { } drag) return;
        if (drag.Kind is "seek" or "key") SeekTimeline(frame.Value, stop: false);
        else if (drag.Anchor != frame)
        { timelineDrag = drag with { Anchor = frame.Value }; timelineCanvas.Invalidate(); }
    }
    private void CancelTimelineDrag()
    {
        if (timelineDragFrameQueued) CompositionTarget.Rendering -= OnTimelineDragFrame;
        timelineDragFrameQueued = false; pendingTimelineDragFrame = null; timelineDrag = null; timelineSnapTargets = [];
        timelinePointerX = null; RefreshTimelinePlayhead();
    }
    private (int In, int Out) TimelineDragClip((Guid Layer, string Kind, int Start, int End, int Key, int Anchor, double X, uint Pointer) drag)
    {
        int duration = Timeline?.DurationFrames ?? 120;
        var track = Timeline?.Tracks.FirstOrDefault(track => track.LayerId == drag.Layer);
        int minimum = 0, maximum = duration;
        if (track?.Media is { } media && document?.Snapshot.Manifest.Media?.FirstOrDefault(asset => asset.Id == media.AssetId) is { } asset && Timeline is { } timeline)
        {
            double ticksPerFrame = TimeSpan.TicksPerSecond * media.Speed / timeline.FramesPerSecond;
            minimum = Math.Max(0, track.InFrame - (int)Math.Min(ProjectTimeline.MaxFrames, Math.Floor(media.SourceInTicks / ticksPerFrame)));
            maximum = Math.Min(duration, track.InFrame + (int)Math.Min(ProjectTimeline.MaxFrames, Math.Floor((asset.DurationTicks - media.SourceInTicks) / ticksPerFrame + 1e-6)));
        }
        int distance = drag.Anchor - TimelineAt(drag.X);
        if (distance == 0) return (drag.Start, drag.End);
        if (drag.Kind == "in") return (Math.Clamp(SnapTimelineFrame(drag.Start + distance), minimum, drag.End - 1), drag.End);
        if (drag.Kind == "out") return (drag.Start, Math.Clamp(SnapTimelineFrame(drag.End + distance), drag.Start + 1, Math.Max(drag.Start + 1, maximum)));
        var keys = track is null || track.ContentOffsetFrames is not null ? [] : Enum.GetValues<AnimationProperty>().SelectMany(track.Keys).Select(key => key.Frame).ToArray();
        int earliest = Math.Min(drag.Start, keys.Length == 0 ? drag.Start : keys.Min());
        int latest = Math.Max(drag.End, keys.Length == 0 ? drag.End : keys.Max() + 1);
        int delta = distance;
        int snapStart = SnapTimelineFrame(drag.Start + delta), snapEnd = SnapTimelineFrame(drag.End + delta);
        if (snapStart != drag.Start + delta) delta = snapStart - drag.Start;
        else if (snapEnd != drag.End + delta) delta = snapEnd - drag.End;
        delta = Math.Clamp(delta, -earliest, duration - latest);
        return (drag.Start + delta, drag.End + delta);
    }
    private void OnTimelineReleased(object sender, PointerRoutedEventArgs e)
    {
        if (timelineDrag is not { } drag || drag.Pointer != e.Pointer.PointerId) return;
        // Release can arrive before the scheduled display frame. Commit its exact position.
        MoveTimelineDrag(e.GetCurrentPoint(timelineCanvas).Position.X);
        CompleteTimelineDrag(); timelineCanvas.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }
    private void CompleteTimelineDrag()
    {
        FlushTimelineDrag();
        if (timelineDrag is not { } drag || document is not { } owner) return;
        var range = TimelineDragClip(drag);
        CancelTimelineDrag();
        if (drag.Kind is "seek" or "key") SettleTimelinePreview();
        if (drag.Kind == "key" && drag.Key != timelineFrame)
            TimelineChange(() => owner.MoveAnimationKeys(drag.Layer, drag.Key, timelineFrame, Enum.GetValues<AnimationProperty>()));
        else if (drag.Kind is "in" or "out" or "clip")
        {
            if (drag.Kind == "clip") TimelineChange(() => owner.ShiftAnimationTrack(drag.Layer, range.In - drag.Start));
            else TimelineChange(() => owner.SetAnimationClip(drag.Layer, range.In, range.Out));
        }
        RefreshTimeline();
    }
    private void OnTimelineCancelled(object sender, PointerRoutedEventArgs e)
    {
        if (timelineDrag is not { } drag || drag.Pointer != e.Pointer.PointerId) return;
        CancelTimelineDrag();
        if (drag.Kind is "seek" or "key") SettleTimelinePreview();
        RefreshTimeline();
    }
    private void OnTimelineKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Space) { ToggleTimelinePlayback(); e.Handled = true; }
        else if (e.Key == VirtualKey.Left) { SeekTimeline(timelineFrame - 1); e.Handled = true; }
        else if (e.Key == VirtualKey.Right) { SeekTimeline(timelineFrame + 1); e.Handled = true; }
        else if (e.Key == VirtualKey.Home) { SeekTimeline(0); e.Handled = true; }
        else if (e.Key == VirtualKey.End) { SeekTimeline((Timeline?.DurationFrames ?? 1) - 1); e.Handled = true; }
        else if (e.Key == VirtualKey.S && !KeyHeld(VirtualKey.Control) && !KeyHeld(VirtualKey.Menu) && editingWorkspace && CanEditTimeline)
        { SplitSelectedMedia(); e.Handled = true; }
        else if (e.Key == VirtualKey.M && !KeyHeld(VirtualKey.Control) && CanEditTimeline && timelineLayer is { } layerId && document is { } doc
            && Timeline?.Tracks.FirstOrDefault(track => track.LayerId == layerId)?.Media is { } media)
        { TimelineChange(() => doc.SetMediaAudio(layerId, media.Volume, !media.Muted, media.FadeInFrames, media.FadeOutFrames)); e.Handled = true; }
        else if (e.Key == VirtualKey.Delete && CanEditTimeline && document is { } owner && timelineLayer is { } id)
        { if (Timeline?.Tracks.Any(track => track.LayerId == id && track.Media is not null) == true) DeleteSelectedMedia();
            else TimelineChange(() => owner.RemoveAnimationKeys(id, timelineFrame, Enum.GetValues<AnimationProperty>())); e.Handled = true; }
    }
    private static int TimelineKeyToFrame(LayerAnimationTrack track, int frame) => track.ContentOffsetFrames is { } offset ? frame - offset + track.InFrame : frame;
}
