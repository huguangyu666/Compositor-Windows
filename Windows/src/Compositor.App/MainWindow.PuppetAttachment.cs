using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private async Task ShowPuppetAttachmentAsync(EditorDocument owner, ProjectLayerRecord layer)
    {
        if (!CanEditTimeline || !ReferenceEquals(document, owner) || Timeline is not { } timeline
            || !owner.Snapshot.Images.TryGetValue(layer.Id, out var source)) return;
        var layers = owner.Snapshot.Manifest.Layers;
        var targets = timeline.Tracks.Where(track => track.LayerId != layer.Id && track.Mesh?.PinAnimation is not null)
            .Select(track => (Track: track, Layer: layers.First(item => item.Id == track.LayerId))).ToArray();
        if (targets.Length == 0) return;

        Guid history = owner.CurrentHistoryId;
        var prior = timeline.Tracks.FirstOrDefault(track => track.LayerId == layer.Id)?.PinAttachment;
        var layout = new StackPanel { Spacing = 8 };
        var target = new ComboBox { Name = "PuppetAttachmentLayer", Header = Loc.T("PA_Target"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var pin = new ComboBox { Name = "PuppetAttachmentPin", Header = Loc.T("PA_Pin"), HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var item in targets) target.Items.Add(item.Layer.Name);
        target.SelectionChanged += (_, _) =>
        {
            pin.Items.Clear();
            if (target.SelectedIndex < 0) return;
            var track = targets[target.SelectedIndex].Track;
            var pins = track.Mesh!.PinAnimation!.Pins;
            foreach (var option in pins) pin.Items.Add(option.Name);
            int selected = prior?.TargetLayerId == track.LayerId ? pins.FindIndex(option => option.Id == prior.TargetPinId) : -1;
            pin.SelectedIndex = Math.Max(0, selected);
        };
        target.SelectedIndex = Math.Max(0, Array.FindIndex(targets, item => item.Track.LayerId == prior?.TargetLayerId));
        layout.Children.Add(target);
        layout.Children.Add(pin);
        layout.Children.Add(new TextBlock { Text = Loc.T("PA_Pick"), TextWrapping = TextWrapping.Wrap });

        var bitmap = MediaBitmap(source);
        var preview = new Canvas { Name = "PuppetAttachmentArtwork", Width = bitmap.PixelWidth / 2d, Height = bitmap.PixelHeight / 2d };
        var artwork = new Image { Source = bitmap, Width = preview.Width, Height = preview.Height, Stretch = Stretch.Fill };
        preview.Children.Add(artwork);
        var marker = new Grid { Width = 14, Height = 14, IsHitTestVisible = false };
        marker.Children.Add(new Ellipse { Stroke = Tokens.Brush(Tokens.SurfaceWindow), StrokeThickness = 4 });
        marker.Children.Add(new Ellipse { Stroke = Tokens.Brush(Tokens.Accent), StrokeThickness = 2 });
        preview.Children.Add(marker);
        layout.Children.Add(preview);

        var x = TimelineNumber("PA_X", "PuppetAttachmentX", (prior?.Anchor.X ?? .5) * 100, 0, 100, 136);
        var y = TimelineNumber("PA_Y", "PuppetAttachmentY", (prior?.Anchor.Y ?? 1) * 100, 0, 100, 136);
        x.Header = Loc.T("PA_X"); y.Header = Loc.T("PA_Y");
        var coordinates = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        coordinates.Children.Add(x); coordinates.Children.Add(y);
        layout.Children.Add(coordinates);
        void UpdateMarker()
        {
            if (!double.IsFinite(x.Value) || !double.IsFinite(y.Value)) return;
            Canvas.SetLeft(marker, preview.Width * x.Value / 100 - marker.Width / 2);
            Canvas.SetTop(marker, preview.Height * y.Value / 100 - marker.Height / 2);
        }
        UpdateMarker();
        x.ValueChanged += (_, _) => UpdateMarker();
        y.ValueChanged += (_, _) => UpdateMarker();
        preview.Tapped += (_, e) =>
        {
            var point = e.GetPosition(preview);
            x.Value = 100 * Math.Clamp(point.X / preview.Width, 0, 1);
            y.Value = 100 * Math.Clamp(point.Y / preview.Height, 0, 1);
        };
        AutomationProperties.SetName(preview, Loc.T("PA_Pick"));

        var dialog = new ContentDialog { XamlRoot = RootGrid.XamlRoot, Title = Loc.T("PA_Edit"),
            Content = layout, PrimaryButtonText = Loc.T("Dlg_OK"), CloseButtonText = Loc.T("T_Dlg_Cancel") };
        void UpdatePrimary() => dialog.IsPrimaryButtonEnabled = pin.SelectedIndex >= 0 && double.IsFinite(x.Value) && double.IsFinite(y.Value);
        x.ValueChanged += (_, _) => UpdatePrimary();
        y.ValueChanged += (_, _) => UpdatePrimary();
        pin.SelectionChanged += (_, _) => UpdatePrimary();
        UpdatePrimary();

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary || !ReferenceEquals(document, owner)
            || owner.CurrentHistoryId != history || target.SelectedIndex < 0 || pin.SelectedIndex < 0) return;
        var chosen = targets[target.SelectedIndex].Track;
        var attachment = new PuppetPinAttachment { TargetLayerId = chosen.LayerId,
            TargetPinId = chosen.Mesh!.PinAnimation!.Pins[pin.SelectedIndex].Id, Anchor = new(x.Value / 100, y.Value / 100) };
        bool applied = false;
        TimelineChange(() => applied = owner.SetPuppetPinAttachment(layer.Id, attachment));
        if (applied)
        {
            timelinePreview.IsChecked = true;
            RenderCanvas();
        }
    }
}
