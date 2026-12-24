using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private async Task ShowLayerConstraintAsync(EditorDocument owner, ProjectLayerRecord layer)
    {
        if (!CanEditTimeline || Timeline is not { } timeline || !ReferenceEquals(document, owner)
            || !owner.Snapshot.Images.TryGetValue(layer.Id, out var source)) return;
        var history = owner.CurrentHistoryId;
        var prior = timeline.Tracks.FirstOrDefault(t => t.LayerId == layer.Id)?.Constraint;
        var targets = owner.Snapshot.Manifest.Layers.Where(l => l.Id != layer.Id && l.Adjustment == null
            && owner.Snapshot.Images.ContainsKey(l.Id)).ToArray();
        var target = new ComboBox { Header = Loc.T("PA_Target"), HorizontalAlignment = HorizontalAlignment.Stretch };
        target.Items.Add(Loc.T("LC_Canvas"));
        foreach (var item in targets) target.Items.Add(item.Name);
        target.SelectedIndex = Array.FindIndex(targets, t => t.Id == prior?.TargetLayerId)+1;
        var which = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        which.Items.Add(Loc.T("LC_First"));
        which.Items.Add(Loc.T("LC_Second"));
        which.SelectedIndex = 0;
        var pair = new CheckBox { Content = Loc.T("LC_Pair"), IsChecked = prior?.SecondAnchor != null };
        var points = new[] { prior?.Anchor ?? new PointD(.5,.5), prior?.TargetAnchor ?? new PointD(.5,.5),
            prior?.SecondAnchor ?? new PointD(.75,.5), prior?.SecondTargetAnchor ?? new PointD(.75,.5) };
        var layout = new StackPanel { Spacing = 8 };
        layout.Children.Add(target);
        layout.Children.Add(pair);
        layout.Children.Add(which);
        layout.Children.Add(new TextBlock { Text = Loc.T("LC_Pick"), TextWrapping = TextWrapping.Wrap });
        var previews = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        layout.Children.Add(previews);
        var dialog = new ContentDialog { XamlRoot = RootGrid.XamlRoot, Title = Loc.T("LC_Edit"),
            Content = new ScrollViewer { Content = layout, MaxHeight = 480 },
            PrimaryButtonText = Loc.T("Dlg_OK"), CloseButtonText = Loc.T("T_Dlg_Cancel") };
        void Refresh()
        {
            bool two = pair.IsChecked == true;
            which.Visibility = two ? Visibility.Visible : Visibility.Collapsed;
            dialog.IsPrimaryButtonEnabled = !two || (points[0] != points[2] && points[1] != points[3]);
            previews.Children.Clear();
            void AddPreview(int side, Surface? pixels, string title)
            {
                double w = pixels?.Width ?? owner.Snapshot.Manifest.Width;
                double h = pixels?.Height ?? owner.Snapshot.Manifest.Height;
                double fit = Math.Min(192/w, 210/h);
                var column = new StackPanel { Width = 196, Spacing = 6 };
                column.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis });
                var canvas = new Canvas { Width = w*fit, Height = h*fit, Background = Tokens.Brush(Tokens.SurfaceWindow) };
                AutomationProperties.SetName(canvas, title);
                if (pixels != null) canvas.Children.Add(new Image { Source = MediaBitmap(pixels),
                    Width = canvas.Width, Height = canvas.Height, Stretch = Stretch.Fill });
                for (int i = 0; i < (two ? 2 : 1); i++)
                {
                    var p = points[side+i*2];
                    var marker = new Grid { Width = 18, Height = 18, IsHitTestVisible = false };
                    marker.Children.Add(new Ellipse { Fill = Tokens.Brush(Tokens.SurfaceWindow),
                        Stroke = Tokens.Brush(i == which.SelectedIndex || !two ? Tokens.Accent : Tokens.TextPrimary), StrokeThickness = 2 });
                    marker.Children.Add(new TextBlock { Text = (i+1).ToString(), FontSize = 10,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                    Canvas.SetLeft(marker, canvas.Width*p.X-9);
                    Canvas.SetTop(marker, canvas.Height*p.Y-9);
                    canvas.Children.Add(marker);
                }
                canvas.Tapped += (_, e) =>
                {
                    var p = e.GetPosition(canvas);
                    points[side+(two && which.SelectedIndex == 1 ? 2 : 0)] =
                        new(Math.Clamp(p.X/canvas.Width, 0, 1), Math.Clamp(p.Y/canvas.Height, 0, 1));
                    Refresh();
                };
                column.Children.Add(canvas);
                previews.Children.Add(column);
            }
            AddPreview(0, source, layer.Name);
            var chosen = target.SelectedIndex > 0 ? targets[target.SelectedIndex-1] : null;
            AddPreview(1, chosen == null ? null : owner.Snapshot.Images[chosen.Id], chosen?.Name ?? Loc.T("LC_Canvas"));
        }
        pair.Click += (_, _) => Refresh();
        target.SelectionChanged += (_, _) => Refresh();
        which.SelectionChanged += (_, _) => Refresh();
        Refresh();
        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary || !ReferenceEquals(document, owner)
            || owner.CurrentHistoryId != history || target.SelectedIndex < 0) return;
        var link = new LayerConstraint { TargetLayerId = target.SelectedIndex == 0 ? null : targets[target.SelectedIndex-1].Id,
            Anchor = points[0], TargetAnchor = points[1], SecondAnchor = pair.IsChecked == true ? points[2] : null,
            SecondTargetAnchor = pair.IsChecked == true ? points[3] : null };
        bool applied = false;
        TimelineChange(() => applied = owner.SetLayerConstraint(layer.Id, link));
        if (applied) { timelinePreview.IsChecked = true; RenderCanvas(); }
        else SetStatus(Loc.T("LC_Invalid"));
    }
}
