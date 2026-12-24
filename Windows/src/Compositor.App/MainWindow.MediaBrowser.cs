using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using TextAlignment = Microsoft.UI.Xaml.TextAlignment;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private Grid mediaEmptyHost = null!;
    private TextBlock mediaEmptyTitle = null!;
    private Button mediaEmptyImport = null!;

    private void InitializeMediaEmptyState(Grid host)
    {
        mediaEmptyHost = new Grid { Margin = new(12), MaxWidth = 300, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch };
        mediaEmptyHost.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { RadiusX = 8, RadiusY = 8, StrokeThickness = 1,
            Stroke = Tokens.Brush(Tokens.BorderStrong), StrokeDashArray = new DoubleCollection { 4, 4 }, Fill = Tokens.Brush(Tokens.SurfacePanelAlt) });
        var content = new StackPanel { Spacing = 12, Margin = new(16, 20, 16, 20), HorizontalAlignment = HorizontalAlignment.Stretch };
        content.Children.Add(new FontIcon { Glyph = "\uE898", FontSize = Tokens.IconHero, Opacity = .7 });
        mediaEmptyTitle = new TextBlock { FontSize = Tokens.TypeBody, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        content.Children.Add(mediaEmptyTitle);
        mediaEmpty = new TextBlock { FontSize = 12, Opacity = .6, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        content.Children.Add(mediaEmpty);
        mediaEmptyImport = TimelineButton("MD_ChooseFiles", "MediaEmptyImport", () => _ = PickMediaAsync());
        AutomationProperties.SetAutomationId(mediaEmptyImport, mediaEmptyImport.Name);
        mediaEmptyImport.HorizontalAlignment = HorizontalAlignment.Center; mediaEmptyImport.Padding = new(14, 6, 14, 6);
        content.Children.Add(mediaEmptyImport); mediaEmptyHost.Children.Add(content); host.Children.Add(mediaEmptyHost);
    }

    private void RefreshMediaEmptyState()
    {
        bool empty = mediaList.Items.Count == 0, filtering = !string.IsNullOrWhiteSpace(librarySearch?.Text);
        mediaEmptyHost.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        mediaList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        mediaEmptyTitle.Text = Loc.T(filtering ? "LB_NoMatches" : showCompositionLibrary ? "LB_Designs" : "MD_ImportTitle");
        mediaEmpty.Text = Loc.T(filtering ? "LB_SearchHint" : showCompositionLibrary ? "LB_Empty" : "MD_DropHint");
        mediaEmptyImport.Visibility = showCompositionLibrary || filtering ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateLibraryBrowserLayout(bool editing)
    {
        if (libraryNavigation is null) return;
        // The bin has one column: category tabs sit in a compact row above the search box, so the
        // preview keeps its width instead of losing 100 px to a vertical tab rail.
        libraryNavigationColumn.Width = new(0);
        libraryCategories.Orientation = Orientation.Horizontal;
        libraryNavigation.Background = null;
        libraryNavigation.BorderThickness = new(0);
        Grid.SetRow(libraryControls, 1); Grid.SetRowSpan(libraryControls, 1);
    }

    private void RefreshMediaTileLayout()
    {
        if (mediaList.ItemsPanelRoot is not ItemsWrapGrid panel || mediaList.ActualWidth <= 24) return;
        double width = Math.Max(120, mediaList.ActualWidth - 16);
        int columns = Math.Max(1, (int)(width / 150));
        panel.ItemWidth = Math.Floor(width / columns);
        // A poster card is preview + two text rows + gap + margins + container padding. The text
        // allowance is deliberately a little generous: a tile that cuts its own name reads as a bug.
        panel.ItemHeight = Math.Clamp((panel.ItemWidth - 12) * 9 / 16, 56, 112) + MediaCardTextHeight;
    }

    // 12 px name + 3 px gap + 11 px details + 6 px row gap + 6 px card margins + 12 px container
    // padding, rounded up so the second line keeps its descenders.
    private const double MediaCardTextHeight = 66;

    private static Grid LibraryPreviewCard(UIElement image, string name, string details)
    {
        var card = new Grid { RowSpacing = 6, Margin = new(0, 2, 0, 4) };
        card.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        card.RowDefinitions.Add(new() { Height = GridLength.Auto });
        // The preview takes whatever height the tile has left after the text rows, so the name wins
        // over the poster when the dock is short.
        var preview = new Border { CornerRadius = new(Tokens.RadiusCard), Background = Tokens.Brush(Tokens.SurfaceWindow),
            Child = image, VerticalAlignment = VerticalAlignment.Stretch };
        card.Children.Add(preview);
        var text = new StackPanel { Spacing = 3 };
        text.Children.Add(new TextBlock { Text = name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = details, FontSize = Tokens.TypeCaption, Opacity = .55, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetRow(text, 1); card.Children.Add(text); return card;
    }

    private void InitializeMediaBinDrop()
    {
        MediaBinHost.AllowDrop = true;
        MediaBinHost.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.Handled = true; e.AcceptedOperation = !mediaImporting && CanEditTimeline ? DataPackageOperation.Copy : DataPackageOperation.None;
        };
        MediaBinHost.Drop += async (_, e) =>
        {
            if (document is not { } owner || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var retired = documentRetired.Task;
            e.Handled = true; var deferral = e.GetDeferral(); string[] paths = [];
            try { paths = (await e.DataView.GetStorageItemsAsync()).OfType<StorageFile>().Select(file => file.Path).ToArray(); }
            catch (Exception ex) { if (!windowClosed) Report(Loc.T("MD_Error"), ex); }
            finally { deferral.Complete(); }
            try { if (!retired.IsCompleted && ReferenceEquals(document, owner)) await ImportDroppedMediaAsync(paths); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!windowClosed) Report(Loc.T("MD_Error"), ex); }
        };
    }

    private async Task<int> ImportDroppedMediaAsync(IReadOnlyList<string> paths)
    {
        if (document is not { } owner || mediaImporting || !CanEditTimeline) return 0;
        StopTimelinePlayback(); int imported = 0;
        foreach (string path in paths)
        {
            if (!ReferenceEquals(document, owner) || windowClosed) break;
            if (!ProjectMediaAsset.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) continue;
            ShowCompositionLibrary(false); await ImportMediaFileAsync(owner, path); imported++;
        }
        return imported;
    }
}
