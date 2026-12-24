using Compositor.Core;
using Compositor.Renderer;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;

namespace Compositor.App;

/// <summary>Free source handles and local-frame keys; binding runs once, pose previews stay native.</summary>
internal sealed partial class PuppetPinDialog : ContentDialog
{
    private readonly Surface source;
    private readonly Func<bool> current;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch clock = new();
    private readonly Grid canvas;
    private readonly Image picture;
    private readonly Canvas markers;
    private readonly ComboBox pinList, kind, interpolation, keyList;
    private readonly TextBox pinName;
    private readonly NumberBox x, y, rotation, scale, frame, duration, fps;
    private readonly Slider seek;
    private readonly CheckBox loop;
    private readonly TextBlock message;
    private readonly Button bind, play, keyAdd, keyDelete;
    private PuppetPinAnimation animation;
    private MeshAnimationClip? mesh;
    private WriteableBitmap? bitmap;
    private readonly Dictionary<Guid, Ellipse> pinMarkers = [];
    private readonly SolidColorBrush pinBrush = new(Tokens.Info), fixedBrush = new(Tokens.Accent), outlineBrush = new(Colors.White);
    private Guid keyListOwner;
    private int[] keyFrames = [];
    private Guid? dragging;
    private PointD grab;
    private bool syncing, ended, busy, rendering, dirty = true, playing;
    private int position, playbackStart;
    private long previewRevision;
    internal MeshAnimationClip? Prepared { get; private set; }
    internal bool PreviewReady { get; private set; }
    internal PuppetPinAnimation Recipe => animation.Clone();

    public PuppetPinDialog(XamlRoot root, Surface source, MeshAnimationClip? existing, Func<bool> current)
    {
        XamlRoot = root; this.source = source; this.current = current;
        previewView = new(source.Width, source.Height, 12);
        mesh = existing?.Clone(); animation = mesh?.PinAnimation ?? new();
        Title = Loc.T("PK_Title"); PrimaryButtonText = Loc.T("PK_Apply"); CloseButtonText = Loc.T("CL_Cancel"); IsPrimaryButtonEnabled = mesh is not null;
        Resources["ContentDialogMaxWidth"] = 1060d;
        double width = Math.Clamp(root.Size.Width - 120, 600, 920), height = Math.Clamp(root.Size.Height - 550, 170, 340);
        var body = new StackPanel { Width = width, Spacing = 10 };
        body.Children.Add(new TextBlock { Text = Loc.T("PK_Instructions"), TextWrapping = TextWrapping.Wrap });
        var center = new Grid { ColumnSpacing = 16 };
        center.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); center.ColumnDefinitions.Add(new() { Width = new(230) });
        canvas = new Grid { Height = height, Background = Tokens.Brush(Tokens.CanvasSurround) };
        picture = new Image { Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        markers = new Canvas { IsHitTestVisible = false }; canvas.Children.Add(picture); canvas.Children.Add(markers); center.Children.Add(canvas);
        AutomationProperties.SetName(canvas, Loc.T("PK_Canvas"));
        var controls = new StackPanel { Spacing = 8 };
        pinList = new ComboBox { Header = Loc.T("PK_Pin"), HorizontalAlignment = HorizontalAlignment.Stretch };
        pinName = new TextBox { Header = Loc.T("PK_Name"), MaxLength = 128 };
        kind = new ComboBox { Header = Loc.T("PK_Kind"), ItemsSource = new[] { Loc.T("PK_Position"), Loc.T("PK_Advanced"), Loc.T("PK_Fixed") }, SelectedIndex = 0 };
        controls.Children.Add(pinList); controls.Children.Add(pinName); controls.Children.Add(kind);
        NumberBox Field(string key, double value, double minimum, double maximum, StackPanel target)
        {
            var box = new NumberBox { Header = Loc.T(key), Value = value, Minimum = minimum, Maximum = maximum,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            AutomationProperties.SetName(box, Loc.T(key)); target.Children.Add(box); return box;
        }
        x = Field("PK_X", 0, -1_000_000, 1_000_000, controls); y = Field("PK_Y", 0, -1_000_000, 1_000_000, controls);
        rotation = Field("PK_Rotation", 0, -3600, 3600, controls); scale = Field("PK_Scale", 100, 25, 400, controls);
        var viewport = new ScrollViewer { Content = controls, Height = height, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(viewport, 1); center.Children.Add(viewport); body.Children.Add(BuildPreviewNavigation()); body.Children.Add(center);
        var setup = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Button Action(string key, Action action, StackPanel row)
        { var button = new Button { Content = Loc.T(key) }; AutomationProperties.SetName(button, Loc.T(key)); button.Click += (_, _) => action(); row.Children.Add(button); return button; }
        Action("PK_Setup", () => { if (busy) return; Stop(); mesh = null; animation.Weights = []; Invalidate(); }, setup);
        Action("PK_RemovePin", RemovePin, setup);
        bind = Action("PK_Bind", async () => await BindAsync(), setup); body.Children.Add(setup);
        BuildSkeletonControls(body);
        var timing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        play = Action("PK_Play", TogglePlay, timing);
        frame = Field("PK_Frame", 0, 0, animation.DurationFrames - 1, timing); frame.Width = 100;
        duration = Field("PK_Duration", animation.DurationFrames, 2, 600, timing); duration.Width = 120;
        fps = Field("PK_Fps", animation.FramesPerSecond, 1, 120, timing); fps.Width = 100;
        loop = new CheckBox { Content = Loc.T("TL_Loop"), IsChecked = animation.Loop, VerticalAlignment = VerticalAlignment.Bottom }; timing.Children.Add(loop); body.Children.Add(timing);
        seek = new Slider { Minimum = 0, Maximum = animation.DurationFrames - 1, StepFrequency = 1, Value = 0 };
        AutomationProperties.SetName(seek, Loc.T("PK_Frame")); body.Children.Add(seek);
        var keys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        keyAdd = Action("PK_AddKey", () => SetPoseFromFields(), keys); keyDelete = Action("PK_DeleteKey", DeleteKey, keys);
        interpolation = new ComboBox { ItemsSource = new[] { Loc.T("TL_Linear"), Loc.T("TL_Smooth"), Loc.T("TL_Hold") }, SelectedIndex = 1, Width = 120 };
        keyList = new ComboBox { Width = 160, PlaceholderText = Loc.T("PK_Keys") };
        AutomationProperties.SetName(interpolation, Loc.T("PK_Interpolation")); AutomationProperties.SetName(keyList, Loc.T("PK_Keys"));
        keys.Children.Add(interpolation); keys.Children.Add(keyList); body.Children.Add(keys);
        message = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxHeight = 55 }; body.Children.Add(message); Content = body;
        pinList.SelectionChanged += (_, _) => { if (!syncing) { RefreshFields();RefreshControls(); DrawMarkers(); } };
        pinName.LostFocus += (_, _) => { if (!busy && Selected is { } pin && !string.IsNullOrWhiteSpace(pinName.Text)) { pin.Name = pinName.Text; RefreshPins(pin.Id); } };
        kind.SelectionChanged += (_, _) =>
        {
            if (syncing || busy || Selected is not { } pin) return;
            if(IsDrivenJoint(pin.Id)&&kind.SelectedIndex==2){RefreshFields();message.Text=Loc.T("PB_Follows");return;}
            pin.Kind = kind.SelectedIndex == 2 ? "fixed" : kind.SelectedIndex == 1 ? "advanced" : "position";
            if (pin.Kind == "fixed") pin.Keys.Clear();
            else if (pin.Kind == "position") pin.Keys = pin.Keys.Select(key => key with { Rotation = 0, Scale = 1 }).ToList();
            Invalidate(); RefreshFields();
        };
        foreach (var field in new[] { x, y, rotation, scale }) field.ValueChanged += (_, _) => { if (!syncing) SetPoseFromFields(); };
        interpolation.SelectionChanged += (_, _) => { if (!syncing && mesh is not null && Selected?.Keys.Any(key => key.Frame == position) == true) SetPoseFromFields(); };
        keyList.SelectionChanged += (_, _) => { if (!syncing && keyList.SelectedIndex >= 0 && Selected is { } pin) Seek(pin.Keys[keyList.SelectedIndex].Frame); };
        seek.ValueChanged += (_, _) => { if (!syncing) { Stop(); Seek((int)Math.Round(seek.Value)); } };
        frame.ValueChanged += (_, _) => { if (!syncing && double.IsFinite(frame.Value)) { Stop(); Seek((int)Math.Round(frame.Value)); } };
        duration.ValueChanged += (_, _) => ChangeTiming(); fps.ValueChanged += (_, _) => ChangeTiming(); loop.Click += (_, _) => ChangeTiming();
        InitializePreviewInput();
        timer.Tick += async (_, _) =>
        {
            if (playing)
            {
                int next = playbackStart + (int)(clock.Elapsed.TotalSeconds * animation.FramesPerSecond);
                if (!animation.Loop && next >= animation.DurationFrames) { next = animation.DurationFrames - 1; Stop(); }
                Seek(next % animation.DurationFrames);
            }
            await RenderAsync();
        };
        PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true; if (mesh is null || busy) return; Stop(); busy = true; RefreshControls(); var deferred = args.GetDeferral();
            string? error = null;
            try
            {
                var candidate = PuppetPinBackend.WithAnimation(mesh, animation);
                if (!await Task.Run(() => candidate.IsValid, lifetime.Token)) { error = Loc.T("PK_InvalidMotion"); return; }
                if (!ended && current()) { Prepared = candidate; args.Cancel = false; }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { error = ex.Message; }
            finally { busy = false; if (!ended) { RefreshControls(); if(error is not null)message.Text=error; } deferred.Complete(); }
        };
        Closed += (_, _) => { ended = true; timer.Stop(); lifetime.Cancel(); picture.Source = null; };
        RefreshPins(animation.Pins.FirstOrDefault()?.Id); timer.Start();
    }

    private PuppetPin? Selected => pinList.SelectedIndex >= 0 && pinList.SelectedIndex < animation.Pins.Count ? animation.Pins[pinList.SelectedIndex] : null;
    private static double Distance(PointD a, PointD b) => Math.Sqrt((a.X-b.X)*(a.X-b.X)+(a.Y-b.Y)*(a.Y-b.Y));
    private PuppetPinKey CurrentPose(PuppetPin pin)=>mesh is null?new(){X=pin.X,Y=pin.Y}:PuppetPinDeformer.SamplePose(animation,position)[animation.Pins.IndexOf(pin)];
    private PointD PinPoint(PuppetPin pin) { var pose = CurrentPose(pin); return new(pose.X, pose.Y); }
    internal void AddPin(PointD point, string pinKind = "position")
    {
        if (busy || mesh is not null || animation.Pins.Count >= 32 || point.X < 0 || point.Y < 0 || point.X >= source.Width || point.Y >= source.Height
            || source.Pixels[(int)point.Y * source.Stride + (int)point.X * 4 + 3] < 2) return;
        var pin = new PuppetPin { Name = Loc.F("PK_PinN", animation.Pins.Count + 1), Kind = pinKind, X = point.X, Y = point.Y };
        animation.Pins.Add(pin); RefreshPins(pin.Id); Invalidate();
    }
    private void RemovePin()
    { if (busy || Selected is not { } pin) return; Stop(); animation.BoneChains.RemoveAll(chain=>chain.RootId==pin.Id||chain.JointId==pin.Id||chain.TipId==pin.Id);animation.Pins.Remove(pin); mesh = null; animation.Weights = []; RefreshPins(animation.Pins.FirstOrDefault()?.Id); Invalidate(); }
    internal void MovePin(Guid id, PointD point)
    {
        if (busy || animation.Pins.FirstOrDefault(pin => pin.Id == id) is not { } pin) return;
        if (mesh is null) { pin.X = Math.Clamp(point.X,0,source.Width-1); pin.Y = Math.Clamp(point.Y,0,source.Height-1);UpdateRestBends(); }
        else if (pin.Kind != "fixed"&&!IsDrivenJoint(pin.Id))
        {
            var value = PuppetPinDeformer.Sample(pin, position); SetKey(pin, value with { Frame = position, X = point.X, Y = point.Y, Interpolation = Interpolation });
        }
        Invalidate(); RefreshFields();
    }
    private string Interpolation => interpolation.SelectedIndex == 2 ? "hold" : interpolation.SelectedIndex == 0 ? "linear" : "smooth";
    private static void SetKey(PuppetPin pin, PuppetPinKey key)
    {
        if (pin.Keys.Count == 0 && key.Frame > 0) pin.Keys.Add(new() { Frame = 0, X = pin.X, Y = pin.Y });
        pin.Keys.RemoveAll(value => value.Frame == key.Frame); pin.Keys.Add(key); pin.Keys.Sort((a,b)=>a.Frame.CompareTo(b.Frame));
    }
    private void SetPoseFromFields()
    {
        if (syncing || busy || Selected is not { } pin || !double.IsFinite(x.Value) || !double.IsFinite(y.Value)
            || !double.IsFinite(rotation.Value) || !double.IsFinite(scale.Value)) return;
        if (mesh is null)
        { pin.X = Math.Clamp(x.Value,0,source.Width-1); pin.Y = Math.Clamp(y.Value,0,source.Height-1);UpdateRestBends(); Invalidate(); return; }
        if (pin.Kind == "fixed"||IsDrivenJoint(pin.Id)) return;
        SetKey(pin, new() { Frame = position, X = x.Value, Y = y.Value, Rotation = pin.Kind == "advanced" ? rotation.Value : 0,
            Scale = pin.Kind == "advanced" ? scale.Value / 100 : 1, Interpolation = Interpolation }); Invalidate(); RefreshFields();
    }
    private void DeleteKey()
    { if (busy || Selected is not { } pin) return; pin.Keys.RemoveAll(key => key.Frame == position); Invalidate(); RefreshFields(); }
    private void ChangeTiming()
    {
        if (syncing || busy || !double.IsFinite(duration.Value) || !double.IsFinite(fps.Value)) return; Stop();
        animation.DurationFrames = Math.Max((int)Math.Round(duration.Value), animation.Pins.SelectMany(pin=>pin.Keys).Select(key=>key.Frame+1).DefaultIfEmpty(2).Max());
        animation.FramesPerSecond = (int)Math.Round(fps.Value); animation.Loop = loop.IsChecked == true;
        syncing = true; duration.Value = animation.DurationFrames; seek.Maximum = frame.Maximum = animation.DurationFrames-1; syncing = false;
        Seek(Math.Min(position,animation.DurationFrames-1)); Invalidate();
    }
    internal void Seek(int value)
    { if (ended) return; int next = Math.Clamp(value,0,animation.DurationFrames-1); if (next == position && PreviewReady) return; position = next; syncing = true; seek.Value = frame.Value = position; syncing = false; RefreshFields(); RequestPreview(); DrawMarkers(); }
    private void TogglePlay() { if (mesh is null || busy) return; if (playing) Stop(); else { playing = true; playbackStart = position; clock.Restart(); play.Content = Loc.T("TL_Pause"); } }
    private void Stop() { playing = false; clock.Stop(); if (play is not null) play.Content = Loc.T("PK_Play"); }
    private void Invalidate() { Prepared = null; RequestPreview(); RefreshControls(); DrawMarkers(); }
    private void RefreshControls()
    {
        bind.IsEnabled = !busy && mesh is null && animation.Pins.Count > 0; play.IsEnabled = !busy && mesh is not null;
        IsPrimaryButtonEnabled = !busy && mesh is not null; pinList.IsEnabled = kind.IsEnabled = pinName.IsEnabled = !busy;
        seek.IsEnabled = frame.IsEnabled = duration.IsEnabled = fps.IsEnabled = loop.IsEnabled = !busy;
        keyAdd.IsEnabled = keyDelete.IsEnabled = !busy && mesh is not null && Selected is { Kind: not "fixed" } selected&&!IsDrivenJoint(selected.Id);
        RefreshSkeletonControls();
        message.Text = Loc.T(busy ? "PK_Binding" : mesh is null ? "PK_SetupHint" : Selected is {} selectedPin&&IsDrivenJoint(selectedPin.Id)?"PB_Follows":"PK_AnimateHint");
    }
    private void RefreshPins(Guid? id)
    { syncing = true; pinList.ItemsSource = animation.Pins.Select(pin=>pin.Name).ToArray(); pinList.SelectedIndex = animation.Pins.FindIndex(pin=>pin.Id==id);RefreshSkeletonPins(); syncing = false; RefreshFields(); RefreshControls(); DrawMarkers(); }
    private void RefreshFields()
    {
        if (Selected is not { } pin) return; syncing = true;
        var pose = CurrentPose(pin);
        pinName.Text = pin.Name; kind.SelectedIndex = pin.Kind == "fixed" ? 2 : pin.Kind == "advanced" ? 1 : 0;
        x.Value = pose.X; y.Value = pose.Y; rotation.Value = pose.Rotation; scale.Value = pose.Scale*100;
        x.IsEnabled = y.IsEnabled = !busy && (mesh is null || pin.Kind != "fixed"&&!IsDrivenJoint(pin.Id));
        rotation.IsEnabled = scale.IsEnabled = !busy && mesh is not null && pin.Kind == "advanced"&&!IsDrivenJoint(pin.Id);
        var key = pin.Keys.FirstOrDefault(value=>value.Frame==position); if(key is not null) interpolation.SelectedIndex = key.Interpolation=="hold"?2:key.Interpolation=="linear"?0:1;
        bool changed = keyListOwner != pin.Id || keyFrames.Length != pin.Keys.Count;
        if (!changed) for (int i = 0; i < keyFrames.Length; i++) if (keyFrames[i] != pin.Keys[i].Frame) { changed = true; break; }
        if (changed)
        { keyListOwner = pin.Id; keyFrames = pin.Keys.Select(value=>value.Frame).ToArray(); keyList.ItemsSource = keyFrames.Select(value=>Loc.F("PK_KeyAt",value)).ToArray(); }
        keyList.SelectedIndex = pin.Keys.FindIndex(value=>value.Frame==position);
        syncing = false;
    }
    internal async Task BindAsync()
    {
        if (busy || animation.Pins.Count == 0 || ended) return; busy = true; Stop(); RefreshControls();
        string? error = null;
        try { var result = await PuppetPinBackend.BindAsync(source, animation.Clone(), lifetime.Token); if (!ended && current()) { mesh = result; animation = result.PinAnimation!; RefreshPins(animation.Pins[0].Id); Invalidate(); } }
        catch (OperationCanceledException) { }
        catch (Exception ex) { error = ex.Message; }
        finally { busy = false; if (!ended) { RefreshFields(); RefreshControls(); if(error is not null)message.Text=error; } }
    }
    private async Task RenderAsync()
    {
        if (!dirty || rendering || ended || !current() || previewView.Width <= 0 || previewView.Height <= 0) return; rendering = true; dirty = false;
        long revision = previewRevision; var candidate = mesh is null ? null : PuppetPinBackend.WithAnimation(mesh,animation); int at = position;
        var viewOrigin = previewView.Origin; double viewScale = previewView.PointsPerPixel, viewWidth = previewView.Width, viewHeight = previewView.Height;
        double density = Math.Min(previewView.BackingScale, 1024 / Math.Max(viewWidth, viewHeight));
        int width = Math.Max(1,(int)Math.Ceiling(viewWidth*density)), height = Math.Max(1,(int)Math.Ceiling(viewHeight*density));
        var origin = new PointD(viewOrigin.X*width/viewWidth,viewOrigin.Y*height/viewHeight);
        var size = new SizeD(source.Width*viewScale*width/viewWidth,source.Height*viewScale*height/viewHeight);
        var watch = Stopwatch.StartNew();
        try
        {
            var pixels = await Task.Run(()=>
            {
                double phase=candidate is null?0:at/(double)candidate.PinAnimation!.FramesPerSecond/candidate.CycleSeconds;
                var result=MeshAnimationRenderer.RenderViewport(source,candidate,phase,width,height,origin,size,lifetime.Token);
                for(int p=0;p<result.Pixels.Length;p+=4)(result.Pixels[p],result.Pixels[p+2])=(result.Pixels[p+2],result.Pixels[p]);
                return result;
            },lifetime.Token);
            bool compatible = candidate is null ? mesh is null : mesh is not null && ReferenceEquals(mesh.Vertices,candidate.Vertices)
                && ReferenceEquals(animation.Weights,candidate.PinAnimation!.Weights);
            if (ended || !compatible) return;
            if(bitmap is null||bitmap.PixelWidth!=width||bitmap.PixelHeight!=height)bitmap=new(width,height);
            using(var stream=bitmap.PixelBuffer.AsStream())stream.Write(pixels.Pixels);bitmap.Invalidate();picture.Source=bitmap;
            picture.Width=viewWidth;picture.Height=viewHeight;displayedOrigin=viewOrigin;displayedScale=viewScale;
            LastPreviewMilliseconds=watch.Elapsed.TotalMilliseconds;PreviewReady=revision==previewRevision;DrawMarkers();
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(!ended)message.Text=ex.Message;}
        finally{rendering=false;if(dirty&&!ended)_=RenderAsync();}
    }
    private void DrawMarkers()
    {
        if(ended||canvas.ActualWidth<=24)return;var origin=previewView.Origin;var fit=new Rect(origin.X,origin.Y,source.Width*previewView.PointsPerPixel,source.Height*previewView.PointsPerPixel);
        RemapPreview();focusPin.IsEnabled=Selected is not null;
        var poses=mesh is null?null:PuppetPinDeformer.SamplePose(animation,position);DrawSkeleton(fit,poses);
        if (pinMarkers.Count != animation.Pins.Count)
            foreach (var id in pinMarkers.Keys.Where(id=>animation.Pins.All(pin=>pin.Id!=id)).ToArray()) { markers.Children.Remove(pinMarkers[id]); pinMarkers.Remove(id); }
        for(int index=0;index<animation.Pins.Count;index++)
        {
            var pin=animation.Pins[index];var p=poses is null?new PointD(pin.X,pin.Y):new(poses[index].X,poses[index].Y);double radius=pin.Id==Selected?.Id?7:5;
            if (!pinMarkers.TryGetValue(pin.Id, out var marker)) { marker = new Ellipse { Stroke=outlineBrush, StrokeThickness=1 }; pinMarkers.Add(pin.Id,marker); markers.Children.Add(marker); }
            marker.Width=marker.Height=radius*2; marker.Fill=pin.Kind=="fixed"?fixedBrush:pinBrush;
            Canvas.SetLeft(marker,fit.X+p.X*fit.Width/source.Width-radius);Canvas.SetTop(marker,fit.Y+p.Y*fit.Height/source.Height-radius);
        }
    }
}
