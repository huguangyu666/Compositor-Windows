using Compositor.Core;
using Microsoft.UI.Xaml.Controls;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private StackPanel CreativeEffectRows(EditorDocument owner, Guid id, LayerAdjustment adjustment)
    {
        var panel = new StackPanel { Spacing = 8 }; Action mark = () => MarkLayerBandDirty(id);
        void Add(string label, double min, double max, double value, Action<LayerAdjustment, double> change)
            => panel.Children.Add(SliderRow(Loc.T(label), min, max, value, v => owner.MutateAdjustment(id, a => change(a, v), adjustmentDragKey), markBand: mark));
        void AddCheck(string label, bool value, Action<LayerAdjustment, bool> change)
            => panel.Children.Add(CheckRow(Loc.T(label), value, v => owner.MutateAdjustment(id, a => change(a, v))));
        void AddColor(string prefix, AdjustmentColor col, Action<LayerAdjustment, AdjustmentColor> change)
        {
            Add(prefix + "_R", 0, 100, col.Red * 100, (a, v) => change(a, new AdjustmentColor(v / 100, col.Green, col.Blue)));
            Add(prefix + "_G", 0, 100, col.Green * 100, (a, v) => change(a, new AdjustmentColor(col.Red, v / 100, col.Blue)));
            Add(prefix + "_B", 0, 100, col.Blue * 100, (a, v) => change(a, new AdjustmentColor(col.Red, col.Green, v / 100)));
        }

        switch (adjustment.Kind)
        {
            case AdjustmentKind.Bloom:
            {
                var settings = adjustment.BloomSettings ?? new();
                Add("FX_Strength", 0, 5, settings.Strength, (a, v) => a.BloomSettings = (a.BloomSettings ?? new()) with { Strength = v });
                Add("FX_Radius", 1, 128, settings.Radius, (a, v) => a.BloomSettings = (a.BloomSettings ?? new()) with { Radius = v });
                Add("FX_Threshold", 0, 1, settings.Threshold, (a, v) => a.BloomSettings = (a.BloomSettings ?? new()) with { Threshold = v });
                break;
            }
            case AdjustmentKind.ChromaticAberration:
            {
                var settings = adjustment.ChromaticAberrationSettings ?? new();
                Add("FX_Distance", 0, 100, settings.Amount, (a, v) => a.ChromaticAberrationSettings = (a.ChromaticAberrationSettings ?? new()) with { Amount = v });
                Add("L_Angle", -180, 180, settings.Angle, (a, v) => a.ChromaticAberrationSettings = (a.ChromaticAberrationSettings ?? new()) with { Angle = v });
                break;
            }
            case AdjustmentKind.CameraShake:
            {
                var settings = adjustment.CameraShakeSettings ?? new();
                Add("FX_Distance", 0, 100, settings.Amount, (a, v) => a.CameraShakeSettings = (a.CameraShakeSettings ?? new()) with { Amount = v });
                Add("FX_Frequency", .1, 30, settings.Frequency, (a, v) => a.CameraShakeSettings = (a.CameraShakeSettings ?? new()) with { Frequency = v });
                Add("FX_Rotation", 0, 10, settings.Rotation, (a, v) => a.CameraShakeSettings = (a.CameraShakeSettings ?? new()) with { Rotation = v });
                Add("FX_Zoom", 100, 150, settings.Zoom * 100, (a, v) => a.CameraShakeSettings = (a.CameraShakeSettings ?? new()) with { Zoom = v / 100 });
                var pattern = new Button { Content = Loc.T("FX_NewPattern") };
                pattern.Click += (_, _) => owner.MutateAdjustment(id, a => a.CameraShakeSettings = (a.CameraShakeSettings ?? new()) with { Seed = (uint)Random.Shared.NextInt64(uint.MaxValue) });
                panel.Children.Add(pattern);
                break;
            }
            case AdjustmentKind.GlitchSlash:
            {
                var s = adjustment.GlitchSlashSettings ?? new();
                Add("FX_Distance", 0, 100, s.Amount, (a, v) => a.GlitchSlashSettings = (a.GlitchSlashSettings ?? new()) with { Amount = v });
                Add("FX_Slices", 2, 64, s.SliceCount, (a, v) => a.GlitchSlashSettings = (a.GlitchSlashSettings ?? new()) with { SliceCount = Math.Clamp((int)Math.Round(v), 2, 64) });
                Add("FX_ChromaSplit", 0, 100, s.ChromaticSplit, (a, v) => a.GlitchSlashSettings = (a.GlitchSlashSettings ?? new()) with { ChromaticSplit = v });
                Add("FX_Scanline", 0, 100, s.ScanlineStrength * 100, (a, v) => a.GlitchSlashSettings = (a.GlitchSlashSettings ?? new()) with { ScanlineStrength = v / 100 });
                Add("FX_Frequency", .1, 60, s.Frequency, (a, v) => a.GlitchSlashSettings = (a.GlitchSlashSettings ?? new()) with { Frequency = v });
                Add("ME_FrameStep", 1, 12, s.FrameStep, (a, v) => a.GlitchSlashSettings = (a.GlitchSlashSettings ?? new()) with { FrameStep = Math.Clamp((int)Math.Round(v), 1, 12) });
                break;
            }
            case AdjustmentKind.MangaShutter:
            {
                var s = adjustment.MangaShutterSettings ?? new();
                Add("FX_Progress", 0, 100, s.Progress, (a, v) => a.MangaShutterSettings = (a.MangaShutterSettings ?? new()) with { Progress = v });
                Add("L_Angle", -89, 89, s.AngleDeg, (a, v) => a.MangaShutterSettings = (a.MangaShutterSettings ?? new()) with { AngleDeg = v });
                Add("FX_BarCount", 1, 12, s.BarCount, (a, v) => a.MangaShutterSettings = (a.MangaShutterSettings ?? new()) with { BarCount = Math.Clamp((int)Math.Round(v), 1, 12) });
                Add("FX_BorderWidth", 0, 32, s.BorderWidth, (a, v) => a.MangaShutterSettings = (a.MangaShutterSettings ?? new()) with { BorderWidth = v });
                Add("FX_Scratch", 0, 100, s.ScratchStrength * 100, (a, v) => a.MangaShutterSettings = (a.MangaShutterSettings ?? new()) with { ScratchStrength = v / 100 });
                AddColor("FX_Tint", s.BarColor, (a, c) => a.MangaShutterSettings = (a.MangaShutterSettings ?? new()) with { BarColor = c });
                break;
            }
            case AdjustmentKind.RadialErupt:
            {
                var s = adjustment.RadialEruptSettings ?? new();
                Add("FX_Progress", 0, 100, s.Progress, (a, v) => a.RadialEruptSettings = (a.RadialEruptSettings ?? new()) with { Progress = v });
                Add("FX_CenterX", 0, 100, s.CenterX * 100, (a, v) => a.RadialEruptSettings = (a.RadialEruptSettings ?? new()) with { CenterX = v / 100 });
                Add("FX_CenterY", 0, 100, s.CenterY * 100, (a, v) => a.RadialEruptSettings = (a.RadialEruptSettings ?? new()) with { CenterY = v / 100 });
                Add("FX_Jaggedness", 0, 50, s.Jaggedness * 100, (a, v) => a.RadialEruptSettings = (a.RadialEruptSettings ?? new()) with { Jaggedness = v / 100 });
                Add("FX_Spokes", 4, 48, s.Spokes, (a, v) => a.RadialEruptSettings = (a.RadialEruptSettings ?? new()) with { Spokes = Math.Clamp((int)Math.Round(v), 4, 48) });
                Add("FX_Steps", 0, 16, s.StepCount, (a, v) => a.RadialEruptSettings = (a.RadialEruptSettings ?? new()) with { StepCount = Math.Clamp((int)Math.Round(v), 0, 16) });
                AddCheck("FX_Invert", s.Invert, (a, b) => a.RadialEruptSettings = (a.RadialEruptSettings ?? new()) with { Invert = b });
                AddColor("FX_Tint", s.TintColor, (a, c) => a.RadialEruptSettings = (a.RadialEruptSettings ?? new()) with { TintColor = c });
                break;
            }
            case AdjustmentKind.CrossFlash:
            {
                var s = adjustment.CrossFlashSettings ?? new();
                Add("FX_Strength", 0, 100, s.Strength, (a, v) => a.CrossFlashSettings = (a.CrossFlashSettings ?? new()) with { Strength = v });
                Add("FX_CenterX", 0, 100, s.CenterX * 100, (a, v) => a.CrossFlashSettings = (a.CrossFlashSettings ?? new()) with { CenterX = v / 100 });
                Add("FX_CenterY", 0, 100, s.CenterY * 100, (a, v) => a.CrossFlashSettings = (a.CrossFlashSettings ?? new()) with { CenterY = v / 100 });
                Add("FX_Radius", 8, 1200, s.Radius, (a, v) => a.CrossFlashSettings = (a.CrossFlashSettings ?? new()) with { Radius = v });
                Add("L_Angle", -180, 180, s.AngleDeg, (a, v) => a.CrossFlashSettings = (a.CrossFlashSettings ?? new()) with { AngleDeg = v });
                Add("FX_Wash", 0, 100, s.Wash * 100, (a, v) => a.CrossFlashSettings = (a.CrossFlashSettings ?? new()) with { Wash = v / 100 });
                var rays = new ComboBox { Header = Loc.T("FX_Rays"), ItemsSource = new[] { 0, 2, 4, 6 }, SelectedItem = s.Rays };
                rays.SelectionChanged += (_, _) => { if (rays.SelectedItem is int rc) owner.MutateAdjustment(id, a => a.CrossFlashSettings = (a.CrossFlashSettings ?? new()) with { Rays = rc }); };
                panel.Children.Add(rays);
                AddColor("FX_Tint", s.Color, (a, c) => a.CrossFlashSettings = (a.CrossFlashSettings ?? new()) with { Color = c });
                break;
            }
            case AdjustmentKind.ClothWave:
            {
                var s = adjustment.ClothWaveSettings ?? new();
                Add("FX_Distance", 0, 100, s.Amplitude, (a, v) => a.ClothWaveSettings = (a.ClothWaveSettings ?? new()) with { Amplitude = v });
                Add("FX_FreqX", .2, 12, s.FrequencyX, (a, v) => a.ClothWaveSettings = (a.ClothWaveSettings ?? new()) with { FrequencyX = v });
                Add("FX_FreqY", .2, 12, s.FrequencyY, (a, v) => a.ClothWaveSettings = (a.ClothWaveSettings ?? new()) with { FrequencyY = v });
                Add("FX_Speed", .1, 20, s.Speed, (a, v) => a.ClothWaveSettings = (a.ClothWaveSettings ?? new()) with { Speed = v });
                Add("FX_MaskStart", 0, 95, s.MaskStartY * 100, (a, v) => a.ClothWaveSettings = (a.ClothWaveSettings ?? new()) with { MaskStartY = Math.Min(v / 100, (a.ClothWaveSettings ?? new()).MaskEndY - 0.02) });
                Add("FX_MaskEnd", 5, 100, s.MaskEndY * 100, (a, v) => a.ClothWaveSettings = (a.ClothWaveSettings ?? new()) with { MaskEndY = Math.Max(v / 100, (a.ClothWaveSettings ?? new()).MaskStartY + 0.02) });
                break;
            }
            case AdjustmentKind.ComicFrame:
            {
                var s = adjustment.ComicFrameSettings ?? new();
                Add("FX_BorderWidth", 0, 100, s.Thickness, (a, v) => a.ComicFrameSettings = (a.ComicFrameSettings ?? new()) with { Thickness = v });
                Add("FX_AccentWidth", 0, 24, s.AccentThickness, (a, v) => a.ComicFrameSettings = (a.ComicFrameSettings ?? new()) with { AccentThickness = v });
                Add("FX_DiagonalSplit", -45, 45, s.DiagonalSplit, (a, v) => a.ComicFrameSettings = (a.ComicFrameSettings ?? new()) with { DiagonalSplit = v });
                AddColor("FX_Tint", s.AccentColor, (a, c) => a.ComicFrameSettings = (a.ComicFrameSettings ?? new()) with { AccentColor = c });
                break;
            }
            case AdjustmentKind.SpeedLines:
            {
                var s = adjustment.SpeedLinesSettings ?? new();
                Add("FX_Strength", 0, 100, s.Strength, (a, v) => a.SpeedLinesSettings = (a.SpeedLinesSettings ?? new()) with { Strength = v });
                var mode = new ComboBox { Header = Loc.T("FX_Mode"), ItemsSource = new[] { Loc.T("FX_SpeedRadial"), Loc.T("FX_SpeedParallel") }, SelectedIndex = Math.Clamp(s.Mode, 0, 1) };
                mode.SelectionChanged += (_, _) => { if (mode.SelectedIndex is 0 or 1) owner.MutateAdjustment(id, a => a.SpeedLinesSettings = (a.SpeedLinesSettings ?? new()) with { Mode = mode.SelectedIndex }); };
                panel.Children.Add(mode);
                Add("FX_Density", 8, 180, s.Density, (a, v) => a.SpeedLinesSettings = (a.SpeedLinesSettings ?? new()) with { Density = v });
                Add("FX_InnerRadius", 0, 95, s.InnerRadius * 100, (a, v) => a.SpeedLinesSettings = (a.SpeedLinesSettings ?? new()) with { InnerRadius = v / 100 });
                Add("FX_Sharpness", 10, 100, s.Sharpness * 100, (a, v) => a.SpeedLinesSettings = (a.SpeedLinesSettings ?? new()) with { Sharpness = v / 100 });
                Add("L_Angle", -180, 180, s.AngleDeg, (a, v) => a.SpeedLinesSettings = (a.SpeedLinesSettings ?? new()) with { AngleDeg = v });
                Add("FX_CenterX", 0, 100, s.CenterX * 100, (a, v) => a.SpeedLinesSettings = (a.SpeedLinesSettings ?? new()) with { CenterX = v / 100 });
                Add("FX_CenterY", 0, 100, s.CenterY * 100, (a, v) => a.SpeedLinesSettings = (a.SpeedLinesSettings ?? new()) with { CenterY = v / 100 });
                Add("FX_FrameStep", 1, 12, s.FrameStep, (a, v) => a.SpeedLinesSettings = (a.SpeedLinesSettings ?? new()) with { FrameStep = Math.Clamp((int)Math.Round(v), 1, 12) });
                AddColor("FX_Tint", s.Color, (a, c) => a.SpeedLinesSettings = (a.SpeedLinesSettings ?? new()) with { Color = c });
                break;
            }
            case AdjustmentKind.Halftone:
            {
                var s = adjustment.HalftoneSettings ?? new();
                Add("FX_Strength", 0, 100, s.Strength, (a, v) => a.HalftoneSettings = (a.HalftoneSettings ?? new()) with { Strength = v });
                var mode = new ComboBox { Header = Loc.T("FX_Mode"), ItemsSource = new[] { Loc.T("FX_HalftoneMono"), Loc.T("FX_HalftoneCmyk") }, SelectedIndex = Math.Clamp(s.Mode, 0, 1) };
                mode.SelectionChanged += (_, _) => { if (mode.SelectedIndex is 0 or 1) owner.MutateAdjustment(id, a => a.HalftoneSettings = (a.HalftoneSettings ?? new()) with { Mode = mode.SelectedIndex }); };
                panel.Children.Add(mode);
                Add("FX_DotSize", 2, 32, s.DotSize, (a, v) => a.HalftoneSettings = (a.HalftoneSettings ?? new()) with { DotSize = v });
                Add("L_Angle", -180, 180, s.AngleDeg, (a, v) => a.HalftoneSettings = (a.HalftoneSettings ?? new()) with { AngleDeg = v });
                Add("FX_Contrast", 20, 300, s.Contrast * 100, (a, v) => a.HalftoneSettings = (a.HalftoneSettings ?? new()) with { Contrast = v / 100 });
                AddColor("FX_Tint", s.InkColor, (a, c) => a.HalftoneSettings = (a.HalftoneSettings ?? new()) with { InkColor = c });
                AddColor("FX_PaperColor", s.PaperColor, (a, c) => a.HalftoneSettings = (a.HalftoneSettings ?? new()) with { PaperColor = c });
                break;
            }
            case AdjustmentKind.VhsCrt:
            {
                var s = adjustment.VhsCrtSettings ?? new();
                Add("FX_Strength", 0, 100, s.Strength, (a, v) => a.VhsCrtSettings = (a.VhsCrtSettings ?? new()) with { Strength = v });
                Add("FX_Scanlines", 0, 100, s.ScanlineStrength * 100, (a, v) => a.VhsCrtSettings = (a.VhsCrtSettings ?? new()) with { ScanlineStrength = v / 100 });
                Add("FX_ColorBleed", 0, 40, s.ColorBleed, (a, v) => a.VhsCrtSettings = (a.VhsCrtSettings ?? new()) with { ColorBleed = v });
                Add("FX_TrackingNoise", 0, 100, s.TrackingNoise * 100, (a, v) => a.VhsCrtSettings = (a.VhsCrtSettings ?? new()) with { TrackingNoise = v / 100 });
                Add("FX_Curvature", 0, 40, s.Curvature * 100, (a, v) => a.VhsCrtSettings = (a.VhsCrtSettings ?? new()) with { Curvature = v / 100 });
                Add("FX_Noise", 0, 100, s.NoiseStrength * 100, (a, v) => a.VhsCrtSettings = (a.VhsCrtSettings ?? new()) with { NoiseStrength = v / 100 });
                break;
            }
            case AdjustmentKind.RadialZoomBlur:
            {
                var s = adjustment.RadialZoomBlurSettings ?? new();
                Add("FX_Strength", 0, 100, s.Strength, (a, v) => a.RadialZoomBlurSettings = (a.RadialZoomBlurSettings ?? new()) with { Strength = v });
                Add("FX_CenterX", 0, 100, s.CenterX * 100, (a, v) => a.RadialZoomBlurSettings = (a.RadialZoomBlurSettings ?? new()) with { CenterX = v / 100 });
                Add("FX_CenterY", 0, 100, s.CenterY * 100, (a, v) => a.RadialZoomBlurSettings = (a.RadialZoomBlurSettings ?? new()) with { CenterY = v / 100 });
                Add("FX_InnerRadius", 0, 80, s.InnerRadius * 100, (a, v) => a.RadialZoomBlurSettings = (a.RadialZoomBlurSettings ?? new()) with { InnerRadius = v / 100 });
                Add("FX_ChromaSplit", 0, 100, s.ChromaticShift * 100, (a, v) => a.RadialZoomBlurSettings = (a.RadialZoomBlurSettings ?? new()) with { ChromaticShift = v / 100 });
                Add("FX_Samples", 4, 24, s.Samples, (a, v) => a.RadialZoomBlurSettings = (a.RadialZoomBlurSettings ?? new()) with { Samples = Math.Clamp((int)Math.Round(v), 4, 24) });
                break;
            }
            case AdjustmentKind.InkOutline:
            {
                var s = adjustment.InkOutlineSettings ?? new();
                Add("FX_BorderWidth", 0, 40, s.Thickness, (a, v) => a.InkOutlineSettings = (a.InkOutlineSettings ?? new()) with { Thickness = v });
                Add("FX_Feather", 0, 100, s.Softness * 100, (a, v) => a.InkOutlineSettings = (a.InkOutlineSettings ?? new()) with { Softness = v / 100 });
                var outer = new CheckBox { Content = Loc.T("FX_OuterOnly"), IsChecked = s.OuterOnly };
                outer.Checked += (_, _) => owner.MutateAdjustment(id, a => a.InkOutlineSettings = (a.InkOutlineSettings ?? new()) with { OuterOnly = true });
                outer.Unchecked += (_, _) => owner.MutateAdjustment(id, a => a.InkOutlineSettings = (a.InkOutlineSettings ?? new()) with { OuterOnly = false });
                panel.Children.Add(outer);
                AddColor("FX_Tint", s.Color, (a, c) => a.InkOutlineSettings = (a.InkOutlineSettings ?? new()) with { Color = c });
                break;
            }
            case AdjustmentKind.FilmBurn:
            {
                var s = adjustment.FilmBurnSettings ?? new();
                Add("FX_Strength", 0, 100, s.Strength, (a, v) => a.FilmBurnSettings = (a.FilmBurnSettings ?? new()) with { Strength = v });
                Add("FX_Progress", 0, 100, s.Progress, (a, v) => a.FilmBurnSettings = (a.FilmBurnSettings ?? new()) with { Progress = v });
                AddColor("FX_Tint", s.ColorA, (a, c) => a.FilmBurnSettings = (a.FilmBurnSettings ?? new()) with { ColorA = c });
                AddColor("FX_PaperColor", s.ColorB, (a, c) => a.FilmBurnSettings = (a.FilmBurnSettings ?? new()) with { ColorB = c });
                break;
            }
            case AdjustmentKind.PixelSort:
            {
                var s = adjustment.PixelSortSettings ?? new();
                Add("FX_Strength", 0, 100, s.Strength, (a, v) => a.PixelSortSettings = (a.PixelSortSettings ?? new()) with { Strength = v });
                Add("FX_Threshold", 0, 100, s.Threshold * 100, (a, v) => a.PixelSortSettings = (a.PixelSortSettings ?? new()) with { Threshold = v / 100 });
                Add("FX_Distance", 4, 240, s.MaxLength, (a, v) => a.PixelSortSettings = (a.PixelSortSettings ?? new()) with { MaxLength = Math.Clamp((int)Math.Round(v), 4, 240) });
                var vert = new CheckBox { Content = Loc.T("FX_Vertical"), IsChecked = s.Vertical };
                vert.Checked += (_, _) => owner.MutateAdjustment(id, a => a.PixelSortSettings = (a.PixelSortSettings ?? new()) with { Vertical = true });
                vert.Unchecked += (_, _) => owner.MutateAdjustment(id, a => a.PixelSortSettings = (a.PixelSortSettings ?? new()) with { Vertical = false });
                panel.Children.Add(vert);
                var rev = new CheckBox { Content = Loc.T("FX_Invert"), IsChecked = s.Reverse };
                rev.Checked += (_, _) => owner.MutateAdjustment(id, a => a.PixelSortSettings = (a.PixelSortSettings ?? new()) with { Reverse = true });
                rev.Unchecked += (_, _) => owner.MutateAdjustment(id, a => a.PixelSortSettings = (a.PixelSortSettings ?? new()) with { Reverse = false });
                panel.Children.Add(rev);
                break;
            }
            case AdjustmentKind.SplitScreen:
            {
                var s = adjustment.SplitScreenSettings ?? new();
                Add("FX_BorderWidth", 0, 40, s.Thickness, (a, v) => a.SplitScreenSettings = (a.SplitScreenSettings ?? new()) with { Thickness = v });
                var panels = new ComboBox { Header = Loc.T("FX_BarCount"), ItemsSource = new[] { 2, 3 }, SelectedItem = s.Panels };
                panels.SelectionChanged += (_, _) => { if (panels.SelectedItem is int pc) owner.MutateAdjustment(id, a => a.SplitScreenSettings = (a.SplitScreenSettings ?? new()) with { Panels = pc }); };
                panel.Children.Add(panels);
                Add("L_Angle", -45, 45, s.AngleDeg, (a, v) => a.SplitScreenSettings = (a.SplitScreenSettings ?? new()) with { AngleDeg = v });
                Add("FX_CenterX", -40, 40, s.Offset * 100, (a, v) => a.SplitScreenSettings = (a.SplitScreenSettings ?? new()) with { Offset = v / 100 });
                AddColor("FX_Tint", s.AccentColor, (a, c) => a.SplitScreenSettings = (a.SplitScreenSettings ?? new()) with { AccentColor = c });
                break;
            }
            case AdjustmentKind.ParticleSystem:
            {
                var s = adjustment.ParticleSystemSettings ?? new();
                string[] presetLabels = ["Sparks", "Snow", "Energy Orbs", "Comic Stars", "Rain Streaks", "Embers"];
                var presetBox = new ComboBox { Header = Loc.T("FX_ParticlePreset"), ItemsSource = presetLabels, SelectedIndex = Math.Clamp(s.Preset, 0, 5) };
                presetBox.SelectionChanged += (_, _) =>
                {
                    if (presetBox.SelectedIndex is >= 0 and <= 5)
                        owner.MutateAdjustment(id, a => a.ParticleSystemSettings = (a.ParticleSystemSettings ?? new()) with { Preset = presetBox.SelectedIndex });
                };
                panel.Children.Add(presetBox);
                Add("FX_Strength", 0, 100, s.Strength, (a, v) => a.ParticleSystemSettings = (a.ParticleSystemSettings ?? new()) with { Strength = v });
                Add("FX_ParticleCount", 10, 600, s.Count, (a, v) => a.ParticleSystemSettings = (a.ParticleSystemSettings ?? new()) with { Count = Math.Clamp((int)Math.Round(v), 10, 600) });
                Add("FX_ParticleSize", 2, 64, s.Size, (a, v) => a.ParticleSystemSettings = (a.ParticleSystemSettings ?? new()) with { Size = v });
                Add("FX_Speed", 0, 1200, s.Speed, (a, v) => a.ParticleSystemSettings = (a.ParticleSystemSettings ?? new()) with { Speed = v });
                Add("L_Angle", -180, 180, s.DirectionDeg, (a, v) => a.ParticleSystemSettings = (a.ParticleSystemSettings ?? new()) with { DirectionDeg = v });
                Add("FX_Gravity", -800, 800, s.Gravity, (a, v) => a.ParticleSystemSettings = (a.ParticleSystemSettings ?? new()) with { Gravity = v });
                Add("FX_Turbulence", 0, 200, s.Turbulence, (a, v) => a.ParticleSystemSettings = (a.ParticleSystemSettings ?? new()) with { Turbulence = v });
                Add("FX_CenterX", 0, 100, s.EmitterX * 100, (a, v) => a.ParticleSystemSettings = (a.ParticleSystemSettings ?? new()) with { EmitterX = v / 100 });
                Add("FX_CenterY", 0, 100, s.EmitterY * 100, (a, v) => a.ParticleSystemSettings = (a.ParticleSystemSettings ?? new()) with { EmitterY = v / 100 });
                Add("FX_Glow", 0, 100, s.Glow * 100, (a, v) => a.ParticleSystemSettings = (a.ParticleSystemSettings ?? new()) with { Glow = v / 100 });
                var additiveBox = new CheckBox { Content = Loc.T("ME_Additive"), IsChecked = s.Additive };
                additiveBox.Checked += (_, _) => owner.MutateAdjustment(id, a => a.ParticleSystemSettings = (a.ParticleSystemSettings ?? new()) with { Additive = true });
                additiveBox.Unchecked += (_, _) => owner.MutateAdjustment(id, a => a.ParticleSystemSettings = (a.ParticleSystemSettings ?? new()) with { Additive = false });
                panel.Children.Add(additiveBox);
                AddColor("FX_Tint", s.ColorStart, (a, c) => a.ParticleSystemSettings = (a.ParticleSystemSettings ?? new()) with { ColorStart = c });
                AddColor("FX_SecondaryTint", s.ColorEnd, (a, c) => a.ParticleSystemSettings = (a.ParticleSystemSettings ?? new()) with { ColorEnd = c });
                break;
            }
        }
        panel.Children.Add(new TextBlock { Text = Loc.T("FX_TimelineHint"), FontSize = 11, Opacity = .65, TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap });
        return panel;
    }
}
