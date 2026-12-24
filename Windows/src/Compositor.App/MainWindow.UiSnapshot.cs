#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Compositor.App;

public sealed partial class MainWindow
{
    /// <summary>
    /// Debug-only design snapshot: renders the shell to PNGs so a UI change can be reviewed
    /// without a desktop session (screen capture fails on a locked workstation). Driven by the
    /// COMPOSITOR_UI_SNAPSHOT environment variable; see App.OnLaunched.
    ///
    /// RenderTargetBitmap captures XAML only, so Win2D surfaces (canvas) come out blank here —
    /// the timeline canvas is captured because it paints through a XAML-composited surface.
    /// </summary>
    internal async Task RunUiSnapshotAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        await Task.Delay(800);
        await CaptureSnapshotAsync(Path.Combine(directory, "01-image-workspace.png"));

        // Image workspace with the design library docked on the left.
        imageLibraryVisible = true;
        UpdateEditingLayout();
        await Task.Delay(800);
        await CaptureSnapshotAsync(Path.Combine(directory, "02-image-library.png"));
        imageLibraryVisible = false;
        UpdateEditingLayout();
        await Task.Delay(400);

        // AnimatedIcon-based controls (the check inside a CheckBox) render their non-animated
        // fallback in offscreen snapshots. Record the real visual state so a snapshot that shows a
        // dash can be told apart from a control that is genuinely unset.
        try
        {
            var states = new List<string>();
            void Record(string label, Microsoft.UI.Xaml.DependencyObject? box)
            {
                if (box is null) { states.Add(label + "=missing"); return; }
                var icon = Descendants(box).OfType<Microsoft.UI.Xaml.Controls.AnimatedIcon>().FirstOrDefault();
                states.Add(label + "=" + (icon is null ? "no-icon" : Microsoft.UI.Xaml.Controls.AnimatedIcon.GetState(icon)));
            }
            Record("auto-select", transformAutoCheck);
            Record("show-controls", transformShowCheck);
            Record("timeline-snap", timelineSnap);
            File.WriteAllLines(Path.Combine(directory, "06-checkbox-states.txt"), states);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(directory, "06-checkbox-states-error.txt"), error.ToString());
        }

        // A floating panel shares the window, so its chrome is captured here too.
        try
        {
            if (document?.Snapshot.Manifest.Layers.FirstOrDefault() is { } panelLayer)
            {
                SelectLayerRow(panelLayer.Id);
                OnLayerEffects(this, new RoutedEventArgs());
                await Task.Delay(800);
                if (FloatingPanelHosts.Children.Count > 0)
                    await CaptureSnapshotAsync(Path.Combine(directory, "05-floating-panel.png"));
                foreach (var key in floatingPanels.Keys.ToList()) CloseFloatingPanel(key, commit: false);
                await Task.Delay(300);
            }
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(directory, "05-floating-panel-error.txt"), error.ToString());
        }

        // Motion workspace: transport, media bin, clip inspector, timeline.
        ShowEditingWorkspace(true);
        await Task.Delay(900);
        await CaptureSnapshotAsync(Path.Combine(directory, "03-motion-workspace.png"));

        // Motion workspace with a visual clip selected so the transform/keyframe inspector shows.
        if (document?.Snapshot.Manifest.Layers is { } layers)
        {
            var timeline = Timeline;
            var visual = layers.FirstOrDefault(layer => timeline?.Tracks.Any(track => track.LayerId == layer.Id) == true);
            if (visual is not null)
            {
                SelectLayerRow(visual.Id);
                ShowClipInspector();
                await Task.Delay(700);
                await CaptureSnapshotAsync(Path.Combine(directory, "04-motion-clip.png"));
            }
        }

        // Motion workspace with an empty timeline: the "create timeline" empty state.
        ShowEditingWorkspace(false);
        await Task.Delay(400);
        forceClose = true;
        Close();
    }

    private async Task CaptureSnapshotAsync(string path)
    {
        RootGrid.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(RootGrid);
        var pixels = (await bitmap.GetPixelsAsync()).ToArray();
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();
        using var output = File.Create(path);
        stream.Seek(0);
        await stream.AsStreamForRead().CopyToAsync(output);
    }
}
#endif
