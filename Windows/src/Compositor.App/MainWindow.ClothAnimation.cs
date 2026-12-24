using Compositor.Core;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using Windows.Foundation;
using Windows.Graphics.DirectX;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private bool clothEditorOpen;
#if DEBUG
    private Func<ContentDialog, Action<PointD>, Button, Task>? clothDialogProbe;
#endif

    private async void OnClothAnimation(object sender, RoutedEventArgs e)
    {
        if (document is not { } owner || ProjectEditsInFlight || TimelinePreviewActive) return;
        var snapshot = owner.CaptureSave().Snapshot;
        var selected = owner.ActiveSelection;
        Selection? range = selected;
        if (range is null && snapshot.Manifest.ActiveLayerId is { } id)
        {
            var layer = snapshot.Manifest.Layers.First(layer => layer.Id == id);
            if (layer.MaskEnabled != false && snapshot.Masks.TryGetValue(id, out var mask))
            {
                // RasterSelection.FromMask traces dark values; stored layer masks reveal white.
                var inverse = new MaskSurface(mask.Width, mask.Height, mask.Pixels.Select(value => (byte)(255 - value)).ToArray());
                range = RasterSelection.FromMask(snapshot.Manifest.Width, snapshot.Manifest.Height, inverse, layer.MaskPlacement ?? layer.Transform);
                // In this frozen capture the mask defines motion, not a cutout of the static scene.
                layer.MaskEnabled = false;
            }
            else if (snapshot.Images.TryGetValue(id, out var image) && image.Pixels.Where((_, i) => i % 4 == 3).Any(alpha => alpha < 255))
                range = RasterSelection.FromImage(snapshot.Manifest.Width, snapshot.Manifest.Height, image, layer.Transform);
        }
        if (range is not { IsEmpty: false }) { SetStatus(Loc.T("CL_NeedSelection")); return; }
        var coverage = new MaskSurface(snapshot.Manifest.Width, snapshot.Manifest.Height);
        for (int y = 0; y < coverage.Height; y++) for (int x = 0; x < coverage.Width; x++)
            coverage.Pixels[y * coverage.Width + x] = range.CoverageAt(x, y);
        Guid history = owner.CurrentHistoryId;
        bool Current() => !windowClosed && ReferenceEquals(document, owner) && history == owner.CurrentHistoryId && ReferenceEquals(owner.ActiveSelection, selected);
        clothEditorOpen = true;
        using var cancellation = new CancellationTokenSource();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        var clock = new Stopwatch();
        CanvasBitmap? sourceBitmap = null, selectionBitmap = null, plateBitmap = null, clothBitmap = null;
        CanvasControl? canvas = null;
        PreparedClothAnimation? prepared = null;
        bool rendering = false, generating = false, dragging = false, ended = false;
        PointD? pin = null;
        try
        {
            var source = await Task.Run(() => new CanvasCompositor(snapshot).Render(), cancellation.Token);
            if (!Current()) return;
            var body = new StackPanel { Spacing = 10, Width = 650 };
            body.Children.Add(new TextBlock { Text = Loc.T("CL_Instructions"), TextWrapping = TextWrapping.Wrap });
            canvas = new CanvasControl { Width = 650, Height = 260, ClearColor = Tokens.CanvasSurround };
            body.Children.Add(canvas);
            var fields = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            NumberBox Number(string key, double value, double min, double max) => new()
            { Header = Loc.T(key), Value = value, Minimum = min, Maximum = max, Width = 120, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            var radius = Number("CL_Radius", 12, 2, 100);
            var strength = Number("CL_Strength", 1, .3, 2);
            var period = Number("CL_Period", 5, 1, 12);
            var original = new CheckBox { Content = Loc.T("CL_Original"), VerticalAlignment = VerticalAlignment.Center };
            foreach (var element in new UIElement[] { radius, strength, period, original }) fields.Children.Add(element);
            body.Children.Add(fields);
            var message = new TextBlock { Text = Loc.T("CL_PinNeeded"), TextWrapping = TextWrapping.Wrap, MaxHeight = 90 };
            var generate = new Button { Content = Loc.T("CL_Generate"), IsEnabled = false };
            body.Children.Add(generate); body.Children.Add(message);
            var dialog = new ContentDialog { XamlRoot = RootGrid.XamlRoot, Title = Loc.T("CL_Title"), Content = body,
                PrimaryButtonText = Loc.T("CL_Add"), CloseButtonText = Loc.T("CL_Cancel"), IsPrimaryButtonEnabled = false };
            dialog.Resources["ContentDialogMaxWidth"] = 740d;
            CanvasBitmap Bitmap(Surface image) => CanvasBitmap.CreateFromBytes(canvas, image.Pixels, image.Width, image.Height,
                DirectXPixelFormat.R8G8B8A8UIntNormalized, 96);
            Rect Fit()
            {
                double scale = Math.Min((canvas.ActualWidth - 24) / source.Width, (canvas.ActualHeight - 24) / source.Height);
                return new((canvas.ActualWidth - source.Width * scale) / 2, (canvas.ActualHeight - source.Height * scale) / 2, source.Width * scale, source.Height * scale);
            }
            void InvalidatePreparation()
            {
                if (generating) return;
                timer.Stop(); prepared = null; plateBitmap?.Dispose(); plateBitmap = null; clothBitmap?.Dispose(); clothBitmap = null;
                dialog.IsPrimaryButtonEnabled = false; generate.IsEnabled = pin is not null;
                message.Text = Loc.T(pin is null ? "CL_PinNeeded" : "CL_Changed"); canvas.Invalidate();
            }
            foreach (var field in new[] { radius, strength, period }) field.ValueChanged += (_, _) => InvalidatePreparation();
            original.Click += (_, _) => canvas.Invalidate();
            void SetPin(PointD location)
            {
                if (generating) return;
                double x = location.X, y = location.Y;
                int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
                if (ix < 0 || iy < 0 || ix >= coverage.Width || iy >= coverage.Height || coverage.Pixels[iy * coverage.Width + ix] < 128) return;
                pin = location; InvalidatePreparation();
            }
            void MovePin(Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args)
            {
                var point = args.GetCurrentPoint(canvas).Position; var fit = Fit();
                SetPin(new((point.X - fit.X) * source.Width / fit.Width, (point.Y - fit.Y) * source.Height / fit.Height));
                args.Handled = true;
            }
            canvas.PointerPressed += (_, args) => { dragging = true; canvas.CapturePointer(args.Pointer); MovePin(args); };
            canvas.PointerMoved += (_, args) => { if (dragging) MovePin(args); };
            canvas.PointerReleased += (_, args) => { dragging = false; canvas.ReleasePointerCapture(args.Pointer); };
            canvas.PointerCanceled += (_, _) => dragging = false;
            canvas.Draw += (_, args) =>
            {
                sourceBitmap ??= Bitmap(source);
                var fit = Fit(); var bounds = new Rect(0, 0, source.Width, source.Height);
                if (prepared is not null && original.IsChecked != true)
                {
                    plateBitmap ??= Bitmap(prepared.Background); clothBitmap ??= Bitmap(prepared.Foreground);
                    args.DrawingSession.DrawImage(plateBitmap, fit, bounds); args.DrawingSession.DrawImage(clothBitmap, fit, bounds);
                }
                else
                {
                    args.DrawingSession.DrawImage(sourceBitmap, fit, bounds);
                    if (selectionBitmap is null)
                    {
                        var overlay = new Surface(source.Width, source.Height);
                        for (int i = 0; i < coverage.Pixels.Length; i++)
                        { byte a = (byte)(coverage.Pixels[i] * .3); overlay.Pixels[i * 4 + 1] = a; overlay.Pixels[i * 4 + 2] = (byte)(a * .7); overlay.Pixels[i * 4 + 3] = a; }
                        selectionBitmap = Bitmap(overlay);
                    }
                    args.DrawingSession.DrawImage(selectionBitmap, fit, bounds);
                }
                if (pin is { } anchor)
                {
                    float x = (float)(fit.X + anchor.X * fit.Width / source.Width), y = (float)(fit.Y + anchor.Y * fit.Height / source.Height);
                    args.DrawingSession.DrawCircle(x, y, (float)(radius.Value * fit.Width / source.Width), Tokens.Accent, 2);
                    args.DrawingSession.FillCircle(x, y, 4, Tokens.Accent);
                }
            };
            timer.Tick += async (_, _) =>
            {
                if (ended || rendering || prepared is not { } animation || !Current()) return;
                rendering = true;
                try
                {
                    double phase = clock.Elapsed.TotalSeconds / animation.Mesh.CycleSeconds;
                    var frame = await Task.Run(() => MeshAnimationRenderer.Render(animation.Foreground, animation.Mesh, phase, cancellation.Token), cancellation.Token);
                    if (!ended && ReferenceEquals(prepared, animation) && Current())
                    { clothBitmap?.Dispose(); clothBitmap = Bitmap(frame); canvas.Invalidate(); }
                }
                catch (OperationCanceledException) { }
                finally { rendering = false; }
            };
            generate.Click += async (_, _) =>
            {
                if (generating || pin is not { } anchor || !double.IsFinite(radius.Value) || !double.IsFinite(strength.Value) || !double.IsFinite(period.Value)) return;
                generating = true; generate.IsEnabled = dialog.IsPrimaryButtonEnabled = false;
                radius.IsEnabled = strength.IsEnabled = period.IsEnabled = false;
                message.Text = Loc.T("CL_Generating");
                try
                {
                    var result = await ClothAnimationBackend.PrepareAsync(source, coverage, anchor, radius.Value, strength.Value, period.Value, cancellation.Token);
                    if (ended || !Current()) return;
                    prepared = result; plateBitmap?.Dispose(); plateBitmap = null; clothBitmap?.Dispose(); clothBitmap = null;
                    message.Text = Loc.T("CL_Ready"); dialog.IsPrimaryButtonEnabled = true;
                    clock.Restart(); timer.Start(); canvas.Invalidate();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { if (!ended) message.Text = ex.Message; }
                finally
                {
                    generating = false;
                    if (!ended) { generate.IsEnabled = true; radius.IsEnabled = strength.IsEnabled = period.IsEnabled = true; }
                }
            };
            dialog.Closed += (_, _) => { ended = true; timer.Stop(); cancellation.Cancel(); };
#if DEBUG
            dialog.Opened += async (_, _) => { if (clothDialogProbe is { } inspect) await inspect(dialog, SetPin, generate); };
#endif
            var choice = await dialog.ShowAsync();
            if (choice == ContentDialogResult.Primary && prepared is { } accepted && Current())
            {
                clothEditorOpen = false;
                owner.ImportClothAnimation(accepted.Background, accepted.Foreground, accepted.Mesh, Loc.T("CL_Title"));
                RefreshAll(); ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(0); ToggleTimelinePlayback();
            }
        }
        catch (Exception ex) { if (!windowClosed) Report(Loc.T("CL_Failed"), ex); }
        finally
        {
            ended = true; timer.Stop(); cancellation.Cancel(); clothEditorOpen = false;
            sourceBitmap?.Dispose(); selectionBitmap?.Dispose(); plateBitmap?.Dispose(); clothBitmap?.Dispose();
            canvas?.RemoveFromVisualTree();
        }
    }
}
