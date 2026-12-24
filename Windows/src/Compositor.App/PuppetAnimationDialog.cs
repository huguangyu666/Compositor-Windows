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

/// <summary>Native source-landmark editing; preparation and preview sampling run on workers.</summary>
internal sealed class PuppetAnimationDialog : ContentDialog
{
    private static readonly (int A, int B)[] Bones = [(0, 1), (0, 2), (1, 3), (2, 4), (5, 6), (5, 7), (7, 9), (6, 8), (8, 10),
        (5, 11), (6, 12), (11, 12), (11, 13), (13, 15), (12, 14), (14, 16)];
    private readonly Surface source;
    private readonly MaskSurface? mask;
    private readonly Func<bool> current;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly Stopwatch clock = new();
    private readonly Grid canvas;
    private readonly Image previewImage, plateImage;
    private readonly Canvas jointsCanvas;
    private readonly ComboBox joint, motion, arms, person;
    private readonly NumberBox speed;
    private readonly Button detect, generate;
    private readonly CheckBox original;
    private readonly TextBlock message;
    private readonly bool[] touched = new bool[17];
    private PuppetRig rig;
    private PuppetRig[] people = [];
    private PreparedPuppetAnimation? materials;
    private Surface? previewTexture;
    private WriteableBitmap? sourceBitmap, plateBitmap, animatedBitmap;
    private byte[] frameBgra = [];
    private bool ended, generating, detecting, rendering, syncing;
    private int? dragging;
    private PointD grabOffset;
    public PreparedPuppetAnimation? Prepared { get; private set; }
    internal PuppetRig Recipe => rig.Clone();
    internal bool PreviewDisplayed { get; private set; }

    public PuppetAnimationDialog(XamlRoot root, Surface source, MaskSurface? mask, PuppetRig? recipe, Func<bool> current)
    {
        XamlRoot = root; this.source = source; this.mask = mask; this.current = current; rig = recipe?.Clone() ?? new();
        Title = Loc.T("PP_Title"); PrimaryButtonText = Loc.T(recipe is null ? "CL_Add" : "PP_Update"); CloseButtonText = Loc.T("CL_Cancel"); IsPrimaryButtonEnabled = false;
        Resources["ContentDialogMaxWidth"] = 920d;
        double width = Math.Clamp(root.Size.Width - 140, 480, 800), height = Math.Clamp(root.Size.Height - 470, 160, 330);
        var body = new StackPanel { Spacing = 10, Width = width };
        body.Children.Add(new TextBlock { Text = Loc.T("PP_Instructions"), TextWrapping = TextWrapping.Wrap });
        canvas = new Grid { Width = width, Height = height, Background = Tokens.Brush(Tokens.CanvasSurround) };
        plateImage = new Image { Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        previewImage = new Image { Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        jointsCanvas = new Canvas { IsHitTestVisible = false };
        canvas.Children.Add(plateImage); canvas.Children.Add(previewImage); canvas.Children.Add(jointsCanvas);
        AutomationProperties.SetName(canvas, Loc.T("PP_JointsCanvas")); body.Children.Add(canvas);
        var fields = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        ComboBox Choice(string label, string[] labels, int selected, double fieldWidth)
        {
            var box = new ComboBox { Header = Loc.T(label), ItemsSource = labels, SelectedIndex = selected, Width = fieldWidth };
            AutomationProperties.SetName(box, Loc.T(label)); fields.Children.Add(box); return box;
        }
        joint = Choice("PP_Joint", Enumerable.Range(0, 17).Select(i => Loc.T("PP_Joint" + i)).ToArray(), 5, 140);
        motion = Choice("PP_Motion", [Loc.T("PP_Gesture"), Loc.T("PP_Greeting"), Loc.T("PP_Jump")], rig.Motion == "jump" ? 2 : rig.Motion == "greeting" ? 1 : 0, 140);
        arms = Choice("PP_Arms", [Loc.T("PP_Left"), Loc.T("PP_Right"), Loc.T("PP_Both")], rig.Arms == "left" ? 0 : rig.Arms == "right" ? 1 : 2, 110);
        person = Choice("PP_Person", [], -1, 90); person.IsEnabled = false;
        speed = new NumberBox { Header = Loc.T("PP_Speed"), Value = rig.Speed, Minimum = .5, Maximum = 2, Width = 90,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact }; fields.Children.Add(speed);
        body.Children.Add(new ScrollViewer { Content = fields, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        detect = new Button { Content = Loc.T("PP_Detect") }; detect.Click += async (_, _) => await DetectAsync(); actions.Children.Add(detect);
        generate = new Button { Content = Loc.T("PP_Generate"), IsEnabled = rig.IsValidFor(source.Width, source.Height) };
        generate.Click += async (_, _) => await GenerateAsync(); actions.Children.Add(generate);
        original = new CheckBox { Content = Loc.T("CL_Original") }; original.Click += (_, _) => Draw(); actions.Children.Add(original);
        var clear = new Button { Content = Loc.T("PP_ClearJoint") };
        clear.Click += (_, _) => { if (generating) return; rig.Joints[joint.SelectedIndex * 3 + 2] = 0; touched[joint.SelectedIndex] = true; InvalidatePreparation(); };
        actions.Children.Add(clear); body.Children.Add(actions);
        message = new TextBlock { Text = Loc.T("PP_NeedJoints"), TextWrapping = TextWrapping.Wrap, MaxHeight = 70 }; body.Children.Add(message); Content = body;
        joint.SelectionChanged += (_, _) => Draw();
        motion.SelectionChanged += (_, _) => { if (syncing) return; if (motion.SelectedIndex == 2) arms.SelectedIndex = 2; arms.IsEnabled = motion.SelectedIndex != 2 && !generating; UpdateRecipe(); };
        arms.SelectionChanged += (_, _) => { if (!syncing) UpdateRecipe(); }; speed.ValueChanged += (_, _) => { if (!syncing && double.IsFinite(speed.Value)) UpdateRecipe(); };
        person.SelectionChanged += (_, _) =>
        {
            if (syncing || person.SelectedIndex < 0 || person.SelectedIndex >= people.Length) return;
            for (int i = 0; i < 17; i++) if (!touched[i]) Array.Copy(people[person.SelectedIndex].Joints, i * 3, rig.Joints, i * 3, 3);
            InvalidatePreparation();
        };
        canvas.SizeChanged += (_, _) => Draw();
        canvas.PointerPressed += (_, e) =>
        {
            if (generating) return;
            var point = SourcePoint(e.GetCurrentPoint(canvas).Position); var fit = Fit();
            int selected = joint.SelectedIndex; double nearest = Math.Pow(13 * source.Width / fit.Width, 2); bool found = false;
            for (int i = 0; i < 17; i++) if (rig.Joints[i * 3 + 2] > 0)
            {
                double distance = Math.Pow(point.X - rig.Joints[i * 3], 2) + Math.Pow(point.Y - rig.Joints[i * 3 + 1], 2);
                if (distance < nearest) { nearest = distance; selected = i; found = true; }
            }
            joint.SelectedIndex = selected; dragging = selected;
            grabOffset = found ? new(rig.Joints[selected * 3] - point.X, rig.Joints[selected * 3 + 1] - point.Y) : new(0, 0);
            canvas.CapturePointer(e.Pointer); SetJoint(selected, new(point.X + grabOffset.X, point.Y + grabOffset.Y)); e.Handled = true;
        };
        canvas.PointerMoved += (_, e) => { if (dragging is { } index) { var p = SourcePoint(e.GetCurrentPoint(canvas).Position); SetJoint(index, new(p.X + grabOffset.X, p.Y + grabOffset.Y)); e.Handled = true; } };
        canvas.PointerReleased += (_, e) => { dragging = null; canvas.ReleasePointerCapture(e.Pointer); };
        canvas.PointerCanceled += (_, _) => dragging = null; canvas.PointerCaptureLost += (_, _) => dragging = null;
        timer.Tick += async (_, _) => await RenderPreviewAsync();
        Closed += (_, _) =>
        {
            ended = true; timer.Stop(); lifetime.Cancel(); previewImage.Source = plateImage.Source = null;
        };
        arms.IsEnabled = motion.SelectedIndex != 2;
    }

    private void UpdateRecipe()
    {
        rig.Motion = motion.SelectedIndex == 2 ? "jump" : motion.SelectedIndex == 1 ? "greeting" : "gesture";
        rig.Arms = arms.SelectedIndex == 0 ? "left" : arms.SelectedIndex == 1 ? "right" : "both"; rig.Speed = speed.Value; InvalidatePreparation();
    }

    internal void SetJoint(int index, PointD point)
    {
        if (ended || generating || index is < 0 or > 16) return;
        rig.Joints[index * 3] = (float)Math.Clamp(point.X, 0, source.Width - 1); rig.Joints[index * 3 + 1] = (float)Math.Clamp(point.Y, 0, source.Height - 1);
        rig.Joints[index * 3 + 2] = 1; touched[index] = true; InvalidatePreparation();
    }

    private void InvalidatePreparation()
    {
        if (generating) return;
        timer.Stop(); Prepared = null; PreviewDisplayed = false; IsPrimaryButtonEnabled = false; original.IsChecked = true;
        generate.IsEnabled = !detecting && rig.IsValidFor(source.Width, source.Height); message.Text = Loc.T(rig.IsValidFor(source.Width, source.Height) ? "PP_Changed" : "PP_NeedJoints"); Draw();
    }

    internal async Task DetectAsync()
    {
        if (detecting || generating || ended) return;
        detecting = true; detect.IsEnabled = false; generate.IsEnabled = false; message.Text = Loc.T("PP_Detecting");
        try
        {
            var result = await PuppetAnimationBackend.DetectAsync(source, lifetime.Token); if (ended || !current()) return;
            people = result; syncing = true;
            try { person.ItemsSource = Enumerable.Range(1, people.Length).Select(i => Loc.F("PP_PersonN", i)).ToArray(); person.SelectedIndex = people.Length > 0 ? 0 : -1; }
            finally { syncing = false; }
            person.IsEnabled = people.Length > 1;
            if (people.Length == 0) { message.Text = Loc.T("PP_NoPerson"); return; }
            for (int i = 0; i < 17; i++) if (!touched[i]) Array.Copy(people[0].Joints, i * 3, rig.Joints, i * 3, 3);
            InvalidatePreparation();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!ended) message.Text = ex.Message; }
        finally { detecting = false; if (!ended) { detect.IsEnabled = true; generate.IsEnabled = rig.IsValidFor(source.Width, source.Height); } }
    }

    internal async Task GenerateAsync()
    {
        if (generating || detecting || ended || !rig.IsValidFor(source.Width, source.Height)) return;
        generating = true; generate.IsEnabled = detect.IsEnabled = motion.IsEnabled = arms.IsEnabled = person.IsEnabled = speed.IsEnabled = false;
        IsPrimaryButtonEnabled = false; timer.Stop(); message.Text = Loc.T("PP_Generating");
        try
        {
            var result = await PuppetAnimationBackend.PrepareAsync(materials?.Foreground ?? source, materials is null ? mask : null, rig.Clone(), lifetime.Token);
            if (ended || !current()) return;
            result = new(materials?.Background ?? result.Background, result.Foreground, result.Mesh, result.MotionRange); materials = Prepared = result;
            previewTexture = await Task.Run(() => Thumbnail(result.Foreground), lifetime.Token);
            plateBitmap = animatedBitmap = null; PreviewDisplayed = false;
            original.IsChecked = false;
            message.Text = result.MotionRange < 1 ? Loc.F("PP_ReducedRange", Math.Round(result.MotionRange * 100)) : Loc.T("PP_Ready");
            clock.Restart(); timer.Start(); Draw();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!ended) message.Text = ex.Message; }
        finally
        {
            generating = false;
            if (!ended) { generate.IsEnabled = detect.IsEnabled = motion.IsEnabled = speed.IsEnabled = true; arms.IsEnabled = motion.SelectedIndex != 2; person.IsEnabled = people.Length > 1; }
        }
    }

    private async Task RenderPreviewAsync()
    {
        if (ended || rendering || original.IsChecked == true || Prepared is not { } prepared || previewTexture is not { } texture || !current()) return;
        rendering = true;
        try
        {
            double phase = clock.Elapsed.TotalSeconds / prepared.Mesh.CycleSeconds;
            var frame = await Task.Run(() => MeshAnimationRenderer.Render(texture, prepared.Mesh, phase, lifetime.Token), lifetime.Token);
            if (!ended && ReferenceEquals(Prepared, prepared) && current())
            {
                animatedBitmap ??= new WriteableBitmap(frame.Width, frame.Height);
                Upload(animatedBitmap, frame); Draw();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!ended) { timer.Stop(); IsPrimaryButtonEnabled = false; message.Text = ex.Message; } }
        finally { rendering = false; }
    }

    private static Surface Thumbnail(Surface pixels)
    {
        var size = CanvasThumbnail.FittedSize(pixels.Width, pixels.Height, 480); var output = new Surface(size.Width, size.Height);
        Resampler.Draw(pixels, new LayerTransform { Size = new(size.Width, size.Height) }, output, 0, 0, output.Width, output.Height);
        return output;
    }
    private void Upload(WriteableBitmap bitmap, Surface pixels)
    {
        if (frameBgra.Length != pixels.Width * pixels.Height * 4) frameBgra = new byte[pixels.Width * pixels.Height * 4];
        for (int y = 0; y < pixels.Height; y++) for (int x = 0; x < pixels.Width; x++)
        {
            int p = y * pixels.Stride + x * 4, target = (y * pixels.Width + x) * 4;
            frameBgra[target] = pixels.Pixels[p + 2]; frameBgra[target + 1] = pixels.Pixels[p + 1];
            frameBgra[target + 2] = pixels.Pixels[p]; frameBgra[target + 3] = pixels.Pixels[p + 3];
        }
        using var stream = bitmap.PixelBuffer.AsStream(); stream.Write(frameBgra); bitmap.Invalidate();
    }
    private WriteableBitmap Bitmap(Surface pixels)
    { var bitmap = new WriteableBitmap(pixels.Width, pixels.Height); Upload(bitmap, pixels); return bitmap; }
    private Rect Fit()
    {
        double scale = Math.Min((canvas.ActualWidth - 24) / source.Width, (canvas.ActualHeight - 24) / source.Height);
        return new((canvas.ActualWidth - source.Width * scale) / 2, (canvas.ActualHeight - source.Height * scale) / 2, source.Width * scale, source.Height * scale);
    }
    private PointD SourcePoint(Point point) { var fit = Fit(); return new((point.X - fit.X) * source.Width / fit.Width, (point.Y - fit.Y) * source.Height / fit.Height); }
    private void Draw()
    {
        if (ended || canvas.ActualWidth <= 24 || canvas.ActualHeight <= 24) return;
        sourceBitmap ??= Bitmap(Thumbnail(source)); var fit = Fit();
        foreach (var image in new[] { previewImage, plateImage })
        { image.Margin = new(fit.X, fit.Y, 0, 0); image.Width = fit.Width; image.Height = fit.Height; }
        if (Prepared is { } prepared && original.IsChecked != true)
        {
            plateBitmap ??= Bitmap(Thumbnail(prepared.Background)); plateImage.Source = plateBitmap;
            jointsCanvas.Visibility = Visibility.Collapsed; previewImage.Source = animatedBitmap;
            if (animatedBitmap is not null)
            {
                PreviewDisplayed = true; IsPrimaryButtonEnabled = true;
            }
            return;
        }
        plateImage.Source = null; previewImage.Source = sourceBitmap; jointsCanvas.Visibility = Visibility.Visible; jointsCanvas.Children.Clear();
        Point Position(int i) => new(fit.X + rig.Joints[i * 3] * fit.Width / source.Width, fit.Y + rig.Joints[i * 3 + 1] * fit.Height / source.Height);
        foreach (var (a, b) in Bones) if (rig.Joints[a * 3 + 2] > 0 && rig.Joints[b * 3 + 2] > 0)
        {
            var start = Position(a); var end = Position(b);
            jointsCanvas.Children.Add(new Line { X1 = start.X, Y1 = start.Y, X2 = end.X, Y2 = end.Y, Stroke = new SolidColorBrush(Colors.Cyan), StrokeThickness = 2 });
        }
        for (int i = 0; i < 17; i++) if (rig.Joints[i * 3 + 2] > 0)
        {
            var p = Position(i); var color = rig.Joints[i * 3 + 2] < .65 ? Tokens.Accent : Tokens.Info;
            double radius = i == joint.SelectedIndex ? 8 : 5;
            var marker = new Ellipse { Width = radius * 2, Height = radius * 2, Fill = new SolidColorBrush(color), Stroke = new SolidColorBrush(Colors.White), StrokeThickness = 1 };
            Canvas.SetLeft(marker, p.X - radius); Canvas.SetTop(marker, p.Y - radius); jointsCanvas.Children.Add(marker);
        }
    }
}
