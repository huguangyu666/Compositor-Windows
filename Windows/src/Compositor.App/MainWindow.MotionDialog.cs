using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private async void OnTrackMotion(object sender, RoutedEventArgs e)
    {
        if (document is not { } owner) return;
        string temp = System.IO.Directory.CreateTempSubdirectory("vetra-track-").FullName;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(mediaLifetime.Token);
        var timer = new DispatcherTimer();
        try
        {
            StopTimelinePlayback();
            RequireEditorIdle(allowTimeline: true);
            var manifest = owner.Snapshot.Manifest;
            var layer = manifest.Layers.FirstOrDefault(l => l.Id == (selectedLayerId ?? manifest.ActiveLayerId));
            int frame = timelineFrame;
            if (layer is null || manifest.Timeline is not { } timeline || frame + 2 > timeline.DurationFrames)
                throw new ArgumentException(Loc.T("MT_Select"));
            var args = EditorState();
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            foreach (var ext in new[] { ".mp4", ".mov", ".avi", ".mkv", ".webm" }) picker.FileTypeFilter.Add(ext);
            InitializeWithWindow(picker);
            var file = await picker.PickSingleFileAsync();
            if (file is null || windowClosed) return;
            RequireEditorTarget(args);
            int fps = timeline.FramesPerSecond;
            var source = new NumberBox { Header = Loc.T("MT_Start"), Minimum = 0, Maximum = 216000, Value = 0, Width = 116 };
            int limit = Math.Min(300, timeline.DurationFrames - frame);
            var count = new NumberBox { Header = Loc.T("MT_Count"), Minimum = 2, Maximum = limit, Value = Math.Min(limit, fps * 2), Width = 100 };
            var load = new Button { Content = Loc.T("MT_Load") };
            var run = new Button { Content = Loc.T("MT_Run"), IsEnabled = false };
            var reset = new Button { Content = Loc.T("MT_Reset") };
            var next = new Button { Content = Loc.T("MT_Next") };
            var play = new Button { Content = new SymbolIcon(Symbol.Play) };
            var scrub = new Slider { Minimum = 0, Maximum = 1, StepFrequency = 1, Width = 408 };
            var replace = new CheckBox { Content = Loc.T("MT_Replace") };
            var offset = new CheckBox { Content = Loc.T("MT_Offset") };
            var status = new TextBlock { Text = Loc.T("MT_Roi"), TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
            var image = new Image { Stretch = Stretch.Fill };
            var overlay = new Canvas { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            var stage = new Grid { Children = { image, overlay } };
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { source, count, load, run, reset } };
            foreach (var item in new[] { load, run, reset }) item.VerticalAlignment = VerticalAlignment.Bottom;
            var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { play, scrub, next }, Visibility = Visibility.Collapsed };
            var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { offset, replace } };
            var body = new StackPanel { Width = 640, Spacing = 8, Children = { controls, stage, transport, status, options } };
            var dialog = new ContentDialog { XamlRoot = RootGrid.XamlRoot, Title = Loc.T("MT_Title") + "  ·  " + layer.Name,
                Content = body, PrimaryButtonText = Loc.T("WS_Apply"), CloseButtonText = Loc.T("WS_Cancel"), IsPrimaryButtonEnabled = false };
            dialog.Resources["ContentDialogMaxWidth"] = 720d;
            int generation = 0, loaded = 0;
            string folder = temp;
            RegionTrack? result = null;
            Point? origin = null;
            int[]? region = null;
            double scale = 1;
            var accent = new SolidColorBrush(Microsoft.UI.Colors.Aquamarine);
            void Stop() { timer.Stop(); play.Content = new SymbolIcon(Symbol.Play); }
            void Draw()
            {
                if (result is null) return;
                int index = (int)scrub.Value;
                image.Source = new BitmapImage(new Uri(System.IO.Path.Combine(folder, index + ".jpg")));
                overlay.Children.Clear();
                if (result.Points.Length == 0) return;
                var points = result.Points;
                int lost = points.Count(p => p is null);
                next.IsEnabled = lost > 0;
                dialog.IsPrimaryButtonEnabled = lost == 0;
                var line = new Polyline { Stroke = accent, StrokeThickness = 1.5 };
                foreach (var p in points)
                {
                    if (p is null) { line = new Polyline { Stroke = accent, StrokeThickness = 1.5 }; continue; }
                    if (line.Points.Count == 0) overlay.Children.Add(line);
                    line.Points.Add(new Point(p[0] * scale, p[1] * scale));
                }
                if (points[index] is { } current)
                {
                    var dot = new Ellipse { Width = 12, Height = 12, StrokeThickness = 2, Stroke = new SolidColorBrush(Microsoft.UI.Colors.Black), Fill = accent };
                    Canvas.SetLeft(dot, current[0] * scale - 6);
                    Canvas.SetTop(dot, current[1] * scale - 6);
                    overlay.Children.Add(dot);
                }
                int keys = lost == 0 ? EditorDocument.MotionKeyIndices(result.Map(manifest, 0, 0), 1).Length : 0;
                status.Text = string.Format(Loc.T("MT_Info"), frame + index, lost, keys);
            }
            bool reading = false;
            async Task ReadAsync(bool track)
            {
                if (reading) return;
                reading = true;
                Stop();
                controls.IsHitTestVisible = overlay.IsHitTestVisible = transport.IsHitTestVisible = dialog.IsPrimaryButtonEnabled = false;
                status.Text = Loc.T("MT_Busy");
                try
                {
                    int start = checked((int)source.Value);
                    string dir = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(temp, (++generation).ToString())).FullName;
                    var data = await AnalyzeRegionAsync(file.Path, start, track ? checked((int)count.Value) : 1, fps, region ?? [], dir, lifetime.Token);
                    lifetime.Token.ThrowIfCancellationRequested();
                    result = data;
                    loaded = start;
                    folder = dir;
                    scale = Math.Min(640d / data.Width, 340d / data.Height);
                    stage.Width = data.Width * scale;
                    stage.Height = data.Height * scale;
                    scrub.Value = 0;
                    scrub.Maximum = Math.Max(1, data.Points.Length - 1);
                    transport.Visibility = track ? Visibility.Visible : Visibility.Collapsed;
                    source.IsEnabled = count.IsEnabled = load.IsEnabled = !track;
                    run.IsEnabled = false;
                    region = null;
                    status.Text = Loc.T("MT_Roi");
                    Draw();
                }
                catch (Exception ex) { if (!lifetime.IsCancellationRequested) status.Text = ex.Message; }
                finally { reading = false; controls.IsHitTestVisible = overlay.IsHitTestVisible = transport.IsHitTestVisible = true; }
            }
            source.ValueChanged += (_, _) => run.IsEnabled = region != null && source.Value == loaded;
            load.Click += async (_, _) => await ReadAsync(false);
            reset.Click += async (_, _) => await ReadAsync(false);
            run.Click += async (_, _) => await ReadAsync(true);
            Point Clamp(Point p) => new(Math.Clamp(p.X, 0, stage.Width), Math.Clamp(p.Y, 0, stage.Height));
            void Box(Point a, Point b)
            {
                overlay.Children.Clear();
                var box = new Rectangle { Width = Math.Abs(a.X - b.X), Height = Math.Abs(a.Y - b.Y), Stroke = accent, StrokeThickness = 2 };
                Canvas.SetLeft(box, Math.Min(a.X, b.X));
                Canvas.SetTop(box, Math.Min(a.Y, b.Y));
                overlay.Children.Add(box);
            }
            overlay.PointerPressed += (_, ev) =>
            {
                if (result is null) return;
                Stop();
                var p = Clamp(ev.GetCurrentPoint(overlay).Position);
                if (result.Points.Length > 0)
                {
                    result.Points[(int)scrub.Value] = [p.X / scale, p.Y / scale, 1];
                    Draw();
                    return;
                }
                origin = p;
                overlay.CapturePointer(ev.Pointer);
            };
            overlay.PointerMoved += (_, ev) => { if (origin is { } a) Box(a, Clamp(ev.GetCurrentPoint(overlay).Position)); };
            overlay.PointerReleased += (_, ev) =>
            {
                if (origin is not { } a) return;
                origin = null;
                var b = Clamp(ev.GetCurrentPoint(overlay).Position);
                overlay.ReleasePointerCapture(ev.Pointer);
                Box(a, b);
                region = [(int)(Math.Min(a.X,b.X)/scale), (int)(Math.Min(a.Y,b.Y)/scale),
                    (int)(Math.Abs(a.X-b.X)/scale), (int)(Math.Abs(a.Y-b.Y)/scale)];
                run.IsEnabled = region[2] >= 8 && region[3] >= 8 && loaded == source.Value;
            };
            scrub.ValueChanged += (_, _) => Draw();
            timer.Interval = TimeSpan.FromSeconds(1d / fps);
            timer.Tick += (_, _) => { if (scrub.Value >= scrub.Maximum) Stop(); else scrub.Value++; };
            play.Click += (_, _) =>
            {
                if (timer.IsEnabled) { Stop(); return; }
                if (scrub.Value == scrub.Maximum) scrub.Value = 0;
                play.Content = new SymbolIcon(Symbol.Pause);
                timer.Start();
            };
            next.Click += (_, _) =>
            {
                Stop();
                if (result is null) return;
                int n = result.Points.Length;
                scrub.Value = Enumerable.Range(1, n).Select(i => (i + (int)scrub.Value) % n).First(i => result.Points[i] is null);
            };
            await ReadAsync(false);
            if (windowClosed || await dialog.ShowAsync() != ContentDialogResult.Primary || result is null) return;
            Stop();
            var path = result.Map(manifest, 0, 0);
            if (offset.IsChecked == true)
            {
                var track = timeline.Tracks.FirstOrDefault(t => t.LayerId == layer.Id);
                int local = track?.ContentOffsetFrames is { } delta ? frame - track.InFrame + delta : frame;
                var center = layer.Transform.Center;
                double x = AnimationEvaluator.Sample(track?.PositionX ?? [], local, center.X);
                double y = AnimationEvaluator.Sample(track?.PositionY ?? [], local, center.Y);
                path = result.Map(manifest, x - path[0].X, y - path[0].Y);
            }
            await CommitRegionAsync(owner, args, layer.Id, frame, path, 1, replace.IsChecked == true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!windowClosed) Report(Loc.T("MD_Error"), ex); }
        finally
        {
            timer.Stop();
            lifetime.Cancel();
            try { System.IO.Directory.Delete(temp, true); } catch (System.IO.IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
