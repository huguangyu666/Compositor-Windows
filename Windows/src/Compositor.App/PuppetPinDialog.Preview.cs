using Compositor.Core;
using Compositor.Renderer;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace Compositor.App;

internal sealed partial class PuppetPinDialog
{
    private readonly CanvasViewport previewView;
    private readonly MatrixTransform previewTransform = new();
    private TextBlock zoomLabel = null!;
    private Button focusPin = null!;
    private PointD displayedOrigin, panAt;
    private double displayedScale;
    private bool panning;
    internal double LastPreviewMilliseconds { get; private set; }
    internal double PreviewZoom => previewView.Zoom;
    internal (int Width,int Height) PreviewPixels => (bitmap?.PixelWidth??0,bitmap?.PixelHeight??0);
    internal PointD PreviewPoint(PointD point) => previewView.ToView(point);
    internal PointD PreviewSourcePoint(PointD point) => previewView.ToDocument(point);
    internal void SelectPin(Guid id) => RefreshPins(id);

    private FrameworkElement BuildPreviewNavigation()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Button Action(string key, Action action)
        {
            var button = new Button { Content = Loc.T(key) };
            AutomationProperties.SetName(button,Loc.T(key)); button.Click += (_,_) => action(); row.Children.Add(button); return button;
        }
        Action("PK_ZoomOut",()=>ZoomPreview(previewView.Zoom/1.5,previewView.Center));
        zoomLabel = new TextBlock { MinWidth = 52, VerticalAlignment = VerticalAlignment.Center, TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center };
        row.Children.Add(zoomLabel);
        Action("PK_ZoomIn",()=>ZoomPreview(previewView.Zoom*1.5,previewView.Center));
        Action("PK_Fit",FitPreview); focusPin = Action("PK_Focus",FocusSelectedPin);
        ToolTipService.SetToolTip(row,Loc.T("PK_NavigationHint"));
        return row;
    }

    private void InitializePreviewInput()
    {
        picture.RenderTransform = previewTransform;
        canvas.SizeChanged += (_,_) =>
        {
            previewView.Resize(canvas.ActualWidth,canvas.ActualHeight,XamlRoot.RasterizationScale);
            canvas.Clip = new RectangleGeometry { Rect = new(0,0,canvas.ActualWidth,canvas.ActualHeight) };
            ViewChanged();
        };
        canvas.PointerWheelChanged += (_,e) =>
        {
            if(dragging is not null||panning)return;
            var point=e.GetCurrentPoint(canvas);
            ZoomPreview(previewView.Zoom*Math.Exp(point.Properties.MouseWheelDelta*.0015),new(point.Position.X,point.Position.Y));
            e.Handled=true;
        };
        canvas.PointerPressed += (_,e) =>
        {
            var pointer=e.GetCurrentPoint(canvas);var viewPoint=new PointD(pointer.Position.X,pointer.Position.Y);
            bool space=InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Space).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if(pointer.Properties.IsMiddleButtonPressed||space&&pointer.Properties.IsLeftButtonPressed)
            { panning=true;panAt=viewPoint;canvas.CapturePointer(e.Pointer);e.Handled=true;return; }
            if(busy||!pointer.Properties.IsLeftButtonPressed)return;
            Stop();var point=previewView.ToDocument(viewPoint);
            var poses=mesh is null?null:PuppetPinDeformer.SamplePose(animation,position);
            PuppetPin? hit=null;PointD location=default;double nearest=14;
            for(int index=0;index<animation.Pins.Count;index++)
            {
                var pin=animation.Pins[index];var at=poses is null?new PointD(pin.X,pin.Y):new(poses[index].X,poses[index].Y);
                double distance=Distance(viewPoint,previewView.ToView(at));
                if(distance<nearest){nearest=distance;hit=pin;location=at;}
            }
            if(hit is null){if(mesh is null)AddPin(point);return;}
            RefreshPins(hit.Id);e.Handled=true;
            if(mesh is not null&&(hit.Kind=="fixed"||IsDrivenJoint(hit.Id)))return;
            dragging=hit.Id;grab=new(location.X-point.X,location.Y-point.Y);canvas.CapturePointer(e.Pointer);
        };
        canvas.PointerMoved += (_,e) =>
        {
            var point=e.GetCurrentPoint(canvas).Position;
            if(panning){PanPreview(new(point.X-panAt.X,point.Y-panAt.Y));panAt=new(point.X,point.Y);e.Handled=true;return;}
            if(dragging is not {} id)return;
            var sourcePoint=previewView.ToDocument(new(point.X,point.Y));MovePin(id,new(sourcePoint.X+grab.X,sourcePoint.Y+grab.Y));e.Handled=true;
        };
        canvas.PointerReleased += (_,e) => {dragging=null;panning=false;canvas.ReleasePointerCapture(e.Pointer);};
        canvas.PointerCanceled += (_,_) => {dragging=null;panning=false;};
        canvas.PointerCaptureLost += (_,_) => {dragging=null;panning=false;};
    }

    internal void ZoomPreview(double zoom,PointD anchor)
    { previewView.SetZoom(zoom,anchor);ViewChanged(); }
    internal void PanPreview(PointD delta)
    { previewView.Pan(delta);ViewChanged(); }
    internal void FitPreview()
    { previewView.Fit();ViewChanged(); }
    internal void FocusSelectedPin()
    {
        if(Selected is not {} pin)return;
        var point=PinPoint(pin);
        double fit=Math.Min(Math.Max(1,previewView.Width-24)/source.Width,Math.Max(1,previewView.Height-24)/source.Height)*previewView.BackingScale;
        previewView.SetZoom(Math.Max(previewView.Zoom,Math.Min(previewView.BackingScale,fit*4)),previewView.ToView(point));
        var at=previewView.ToView(point);previewView.Pan(new(previewView.Center.X-at.X,previewView.Center.Y-at.Y));ViewChanged();
    }
    private void ViewChanged()
    {
        zoomLabel.Text=$"{previewView.Zoom*100:0}%";
        DrawMarkers();RequestPreview();
    }
    private void RequestPreview()
    { PreviewReady=false;dirty=true;previewRevision++;_ = RenderAsync(); }
    private void RemapPreview()
    {
        if(displayedScale<=0)return;
        double ratio=previewView.PointsPerPixel/displayedScale;var origin=previewView.Origin;
        // Move the last completed frame immediately; the single worker supplies new detail.
        previewTransform.Matrix=new(ratio,0,0,ratio,origin.X-displayedOrigin.X*ratio,origin.Y-displayedOrigin.Y*ratio);
    }
}
