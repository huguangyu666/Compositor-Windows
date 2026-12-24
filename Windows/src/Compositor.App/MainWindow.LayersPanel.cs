using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Compositor.App;

public sealed partial class MainWindow
{
    // The layers pane shares its column height with the timeline, so the appearance block (blend,
    // opacity, locks) folds away when the dock is short: a full layer row matters more than the
    // controls. The user's explicit choice is remembered and restored when there is room again.
    private const string LayersOptionsPreference = "layers-options-collapsed";

    // Header + appearance block + one layer row + command strip; below this the row loses.
    private const double LayersComfortHeight = 300;
    private bool layersOptionsCollapsed;

    private void InitializeLayersOptions()
    {
        layersOptionsCollapsed = ReadFlag(LayersOptionsPreference, false);
        LayersPane.SizeChanged += (_, _) => ApplyLayersOptions();
        ApplyLayersOptions();
    }

    private void OnToggleLayerOptions(object sender, RoutedEventArgs e)
    {
        layersOptionsCollapsed = !layersOptionsCollapsed;
        WriteFlag(LayersOptionsPreference, layersOptionsCollapsed);
        ApplyLayersOptions();
    }

    private void ApplyLayersOptions()
    {
        if (LayerAppearance is null || LayersOptionsIcon is null || LayersPane is null) return;
        // The appearance block belongs to the layers mode only; the clip inspector and the history
        // panel own this column otherwise and already collapsed it.
        if (clipInspectorVisible || historyVisible)
        {
            LayerAppearance.Visibility = Visibility.Collapsed;
            LayersOptionsIcon.Glyph = "";
            return;
        }
        bool forced = LayersPane.ActualHeight > 0 && LayersPane.ActualHeight < LayersComfortHeight;
        bool collapsed = layersOptionsCollapsed || forced;
        LayerAppearance.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        LayersOptionsIcon.Glyph = collapsed ? "\uE70E" : "\uE70D";
        string hint = Loc.T("L_LayerOptions");
        ToolTipService.SetToolTip(LayersOptionsToggle, hint);
        AutomationProperties.SetName(LayersOptionsToggle, hint);
        AutomationProperties.SetHelpText(LayersOptionsToggle,
            collapsed ? Loc.T("L_LayerOptionsShow") : Loc.T("L_LayerOptionsHide"));
    }
}
