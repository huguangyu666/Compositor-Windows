using System.Numerics;
using Compositor.Core;
using Vortice.DXGI;
using static Compositor.App.NativeGpu;

namespace Compositor.App;

internal sealed partial class GpuCanvasRenderer
{
    private GpuTexture? bloomBright;
    private readonly List<(GpuTexture Horizontal, GpuTexture Vertical)> bloomPlanes = [];
    private GpuEffect? bloomPass;
    private Surface? particleOverlaySurface;
    private GpuTexture? particleOverlayTexture;

    private Grade CreativeGrade(Guid id, LayerAdjustment adjustment)
    {
        if (grades.TryGetValue(id, out var cached) && cached.Source.Kind == adjustment.Kind)
        { cached.Source = adjustment; cached.LastUse = ++cacheClock; return cached; }
        if (cached is not null) Retire(cached);
        // Creative passes have no per-frame LUT: only uniforms change while seeking.
        return grades[id] = new() { Id = id, Source = adjustment, Table = white, Effect = NewEffect("CreativeEffect"), LastUse = ++cacheClock };
    }

    private GpuEffect PrepareCreativeGrade(Grade grade, GpuTexture backdrop)
    {
        var adjustment = grade.Source; var effect = grade.Effect;
        effect.Source1 = backdrop; effect.Properties["Strength"] = (float)adjustment.EffectAmount;
        if (adjustment.Kind == AdjustmentKind.Bloom)
        {
            var settings = adjustment.BloomSettings ?? new(); effect.Properties["Mode"] = 3;
            if (settings.Strength > 0)
            {
                EnsureBloom(grade.Id); var pass = bloomPass!;
                pass.Source1 = backdrop; pass.Properties["Mode"] = 0; pass.Properties["Threshold"] = (float)settings.Threshold;
                DrawPass(bloomBright!, pass); var input = bloomBright!;
                for (int i = 0; i < bloomPlanes.Count; i++)
                {
                    var plane = bloomPlanes[i];
                    if (i > 0) { pass.Source1 = input; pass.Properties["Mode"] = 1; DrawPass(plane.Vertical, pass); input = plane.Vertical; }
                    pass.Source1 = input; pass.Properties["Mode"] = 2; pass.Properties["Radius"] = (float)settings.Radius; pass.Properties["Axis"] = 0;
                    DrawPass(plane.Horizontal, pass);
                    pass.Source1 = plane.Horizontal; pass.Properties["Axis"] = 1; DrawPass(plane.Vertical, pass); input = plane.Vertical;
                }
                effect.Source4 = bloomPlanes[0].Vertical; effect.Source5 = bloomPlanes[1].Vertical; effect.Source6 = bloomPlanes[2].Vertical;
            }
        }
        else if (adjustment.Kind == AdjustmentKind.ChromaticAberration)
        {
            var settings = adjustment.ChromaticAberrationSettings ?? new(); effect.Properties["Mode"] = 4;
            effect.Properties["Pose"] = new Vector4((float)(Math.Cos(settings.Angle * Math.PI / 180) * settings.Amount), (float)(Math.Sin(settings.Angle * Math.PI / 180) * settings.Amount), 0, 0);
        }
        else if (adjustment.Kind == AdjustmentKind.CameraShake)
        {
            var pose = CreativeEffectRenderer.ShakePose(adjustment); effect.Properties["Mode"] = 5;
            effect.Properties["Pose"] = new Vector4((float)pose.X, (float)pose.Y, 0, 0);
            effect.Properties["RotationZoom"] = new Vector4((float)Math.Cos(pose.Radians), (float)Math.Sin(pose.Radians), (float)pose.Zoom, 0);
        }
        else if (adjustment.Kind == AdjustmentKind.GlitchSlash)
        {
            var s = adjustment.GlitchSlashSettings ?? new(); effect.Properties["Mode"] = 6;
            float ampFactor = Math.Clamp((float)(s.Amount / 100.0), 0f, 1f);
            effect.Properties["Int0"] = (int)MathF.Floor((float)(adjustment.EffectTime * s.Frequency) / Math.Max(1, s.FrameStep));
            effect.Properties["Int1"] = Math.Clamp(s.SliceCount, 2, 64);
            effect.Properties["Int2"] = unchecked((int)s.Seed);
            effect.Properties["Params0"] = new Vector4(ampFactor, (float)s.Amount, (float)s.ChromaticSplit * ampFactor, (float)s.ScanlineStrength * ampFactor);
        }
        else if (adjustment.Kind == AdjustmentKind.MangaShutter)
        {
            var s = adjustment.MangaShutterSettings ?? new(); effect.Properties["Mode"] = 7;
            float p = Math.Clamp((float)(s.Progress / 100.0), 0f, 1f);
            double rad = s.AngleDeg * Math.PI / 180.0;
            int bars = Math.Clamp(s.BarCount, 1, 12);
            effect.Properties["Params0"] = new Vector4(p, (float)Math.Cos(rad), (float)Math.Sin(rad), 1.24f / bars);
            effect.Properties["Params1"] = new Vector4((float)s.BorderWidth / Math.Max(width, height), (float)s.BorderWidth / Math.Max(1, width), (float)s.ScratchStrength, 0);
            effect.Properties["Params2"] = new Vector4((float)s.BarColor.Red, (float)s.BarColor.Green, (float)s.BarColor.Blue, 1);
            effect.Properties["Params3"] = new Vector4((float)s.BorderColor.Red, (float)s.BorderColor.Green, (float)s.BorderColor.Blue, 1);
            effect.Properties["Int0"] = bars;
            effect.Properties["Int1"] = (int)MathF.Floor((float)(adjustment.EffectTime * 24.0));
            effect.Properties["Int2"] = unchecked((int)s.Seed);
        }
        else if (adjustment.Kind == AdjustmentKind.RadialErupt)
        {
            var s = adjustment.RadialEruptSettings ?? new(); effect.Properties["Mode"] = 8;
            float p = Math.Clamp((float)(s.Progress / 100.0), 0f, 1f);
            if (s.StepCount > 0) p = MathF.Floor(p * s.StepCount) / s.StepCount;
            float cx = (float)s.CenterX * width, cy = (float)s.CenterY * height;
            float mx = Math.Max(cx, width - cx), my = Math.Max(cy, height - cy);
            float maxR = MathF.Sqrt(mx * mx + my * my) * 1.06f;
            effect.Properties["Params0"] = new Vector4(p, cx, cy, maxR);
            effect.Properties["Params1"] = new Vector4(Math.Max(1f, (float)s.Feather), (float)s.Jaggedness, s.Spokes, (s.Seed % 997u) * 0.13f);
            effect.Properties["Params2"] = new Vector4((float)s.TintColor.Red, (float)s.TintColor.Green, (float)s.TintColor.Blue, s.Invert ? 1f : 0f);
        }
        else if (adjustment.Kind == AdjustmentKind.CrossFlash)
        {
            var s = adjustment.CrossFlashSettings ?? new(); effect.Properties["Mode"] = 9;
            float power = Math.Clamp((float)(s.Strength / 100.0), 0f, 1f) * 1.65f;
            float rad = Math.Max(8f, (float)s.Radius);
            int axes = Math.Clamp(s.Rays / 2, 0, 3);
            Span<float> cosA = stackalloc float[3], sinA = stackalloc float[3];
            for (int k = 0; k < axes; k++)
            {
                double a = (s.AngleDeg + k * (180.0 / Math.Max(1, axes))) * Math.PI / 180.0;
                cosA[k] = (float)Math.Cos(a); sinA[k] = (float)Math.Sin(a);
            }
            var col = new Vector3((float)s.Color.Red, (float)s.Color.Green, (float)s.Color.Blue);
            float wash = Math.Clamp((float)(s.Wash * (s.Strength / 100.0)), 0f, 1f);
            var washRgb = Vector3.Lerp(Vector3.One, col, 0.32f) * wash;
            effect.Properties["Params0"] = new Vector4(power, (float)s.CenterX * width, (float)s.CenterY * height, 1f / (rad * rad));
            effect.Properties["Params1"] = new Vector4(Math.Max(1.2f, rad * 0.022f), Math.Max(36f, rad * rad * 1.35f), wash, axes);
            effect.Properties["Params2"] = new Vector4(col.X, col.Y, col.Z, 0);
            effect.Properties["Params3"] = new Vector4(cosA[0], sinA[0], cosA[1], sinA[1]);
            effect.Properties["Pose"] = new Vector4(cosA[2], sinA[2], washRgb.X, washRgb.Y);
            effect.Properties["RotationZoom"] = new Vector4(washRgb.Z, 0, 0, 0);
        }
        else if (adjustment.Kind == AdjustmentKind.ClothWave)
        {
            var s = adjustment.ClothWaveSettings ?? new(); effect.Properties["Mode"] = 10;
            effect.Properties["Params0"] = new Vector4((float)s.Amplitude, (float)s.VerticalRatio, (float)(2.0 * Math.PI * s.FrequencyX), (float)(2.0 * Math.PI * s.FrequencyY));
            effect.Properties["Params1"] = new Vector4((float)(adjustment.EffectTime * s.Speed), (float)s.MaskStartY, Math.Max(1e-4f, (float)(s.MaskEndY - s.MaskStartY)), 0);
        }
        else if (adjustment.Kind == AdjustmentKind.ComicFrame)
        {
            var s = adjustment.ComicFrameSettings ?? new(); effect.Properties["Mode"] = 11;
            bool hasSplit = Math.Abs(s.DiagonalSplit) > 0.1;
            double splitRad = s.DiagonalSplit * Math.PI / 180.0;
            effect.Properties["Params0"] = new Vector4((float)s.Thickness, (float)s.AccentThickness, hasSplit ? 1f : 0f, (float)s.Thickness * 0.35f);
            effect.Properties["Params1"] = new Vector4((float)Math.Cos(splitRad), (float)Math.Sin(splitRad), 0, 0);
            effect.Properties["Params2"] = new Vector4((float)s.BorderColor.Red, (float)s.BorderColor.Green, (float)s.BorderColor.Blue, 1);
            effect.Properties["Params3"] = new Vector4((float)s.AccentColor.Red, (float)s.AccentColor.Green, (float)s.AccentColor.Blue, 1);
        }
        else if (adjustment.Kind == AdjustmentKind.SpeedLines)
        {
            var s = adjustment.SpeedLinesSettings ?? new(); effect.Properties["Mode"] = 12;
            float maxR = MathF.Sqrt(width * width + height * height) * 0.55f;
            float edgeSoft = MathF.Max(0.015f, (1f - Math.Clamp((float)s.Sharpness, 0.1f, 1f)) * 0.35f);
            double rad = s.AngleDeg * Math.PI / 180.0;
            uint step = unchecked((uint)(int)MathF.Floor((float)(adjustment.EffectTime * 24.0) / Math.Max(1, s.FrameStep)) * 7919u + s.Seed);
            effect.Properties["Params0"] = new Vector4(Math.Clamp((float)(s.Strength / 100.0), 0f, 1f), (float)s.CenterX * width, (float)s.CenterY * height, maxR);
            effect.Properties["Params1"] = new Vector4((float)s.Density, (float)s.InnerRadius, edgeSoft, s.Mode);
            effect.Properties["Params2"] = new Vector4((float)Math.Cos(rad), (float)Math.Sin(rad), (float)rad, BitConverter.UInt32BitsToSingle(step));
            effect.Properties["Params3"] = new Vector4((float)s.Color.Red, (float)s.Color.Green, (float)s.Color.Blue, 1);
        }
        else if (adjustment.Kind == AdjustmentKind.Halftone)
        {
            var s = adjustment.HalftoneSettings ?? new(); effect.Properties["Mode"] = 13;
            float dotSize = MathF.Max(2f, (float)s.DotSize);
            effect.Properties["Params0"] = new Vector4(Math.Clamp((float)(s.Strength / 100.0), 0f, 1f), dotSize, (float)s.Contrast, (float)(s.AngleDeg * Math.PI / 180.0));
            effect.Properties["Params1"] = new Vector4(s.Mode, 1.15f / dotSize, 0, 0);
            effect.Properties["Params2"] = new Vector4((float)s.InkColor.Red, (float)s.InkColor.Green, (float)s.InkColor.Blue, 1);
            effect.Properties["Params3"] = new Vector4((float)s.PaperColor.Red, (float)s.PaperColor.Green, (float)s.PaperColor.Blue, 1);
        }
        else if (adjustment.Kind == AdjustmentKind.VhsCrt)
        {
            var s = adjustment.VhsCrtSettings ?? new(); effect.Properties["Mode"] = 14;
            float mix = Math.Clamp((float)(s.Strength / 100.0), 0f, 1f);
            float time = (float)adjustment.EffectTime;
            uint frameHash = CreativeEffectRenderer.HashU32(unchecked((uint)(int)MathF.Floor(time * 24f) * 374761393u + s.Seed));
            float bandCenter = ((time * 0.37f + (s.Seed % 97u) * 0.0103f) % 1.25f + 1.25f) % 1.25f - 0.125f;
            effect.Properties["Params0"] = new Vector4(mix, (float)s.ScanlineStrength * mix, (float)s.ColorBleed * mix, (float)s.TrackingNoise * mix);
            effect.Properties["Params1"] = new Vector4((float)s.Curvature * mix, (float)s.NoiseStrength * mix, bandCenter, BitConverter.UInt32BitsToSingle(frameHash));
        }
        else if (adjustment.Kind == AdjustmentKind.RadialZoomBlur)
        {
            var s = adjustment.RadialZoomBlurSettings ?? new(); effect.Properties["Mode"] = 15;
            float maxR = MathF.Sqrt(width * width + height * height) * 0.5f;
            effect.Properties["Params0"] = new Vector4(Math.Clamp((float)(s.Strength / 100.0), 0f, 1f), (float)s.CenterX * width, (float)s.CenterY * height, maxR);
            effect.Properties["Params1"] = new Vector4((float)s.InnerRadius, (float)s.ChromaticShift * 0.35f, Math.Clamp(s.Samples, 4, 24), 0);
        }
        else if (adjustment.Kind == AdjustmentKind.InkOutline)
        {
            var s = adjustment.InkOutlineSettings ?? new(); effect.Properties["Mode"] = 16;
            effect.Properties["Params0"] = new Vector4((float)s.Thickness, (float)s.Softness, s.OuterOnly ? 1f : 0f, 0);
            effect.Properties["Params2"] = new Vector4((float)s.Color.Red, (float)s.Color.Green, (float)s.Color.Blue, 1);
        }
        else if (adjustment.Kind == AdjustmentKind.FilmBurn)
        {
            var s = adjustment.FilmBurnSettings ?? new(); effect.Properties["Mode"] = 17;
            float progress = Math.Clamp((float)(s.Progress / 100.0), 0f, 1f);
            float time = (float)adjustment.EffectTime;
            float drift = (s.Seed % 360u) * (MathF.PI / 180f);
            float orbit = .55f + .45f * progress;
            float cx = .5f + .46f * MathF.Cos(drift + time * .23f) * orbit;
            float cy = .5f + .46f * MathF.Sin(drift * 1.27f + time * .19f + 1.1f) * orbit;
            float front = .16f + .86f * progress;
            float flicker = .84f + .16f * MathF.Sin(time * 13.7f + drift) * MathF.Sin(time * 5.3f + 2.2f);
            effect.Properties["Params0"] = new Vector4(Math.Clamp((float)(s.Strength / 100.0), 0f, 1f), progress, cx, cy);
            effect.Properties["Params1"] = new Vector4(front, flicker, time, 0);
            effect.Properties["Params2"] = new Vector4((float)s.ColorA.Red, (float)s.ColorA.Green, (float)s.ColorA.Blue, 1);
            effect.Properties["Params3"] = new Vector4((float)s.ColorB.Red, (float)s.ColorB.Green, (float)s.ColorB.Blue, 1);
        }
        else if (adjustment.Kind == AdjustmentKind.PixelSort)
        {
            var s = adjustment.PixelSortSettings ?? new(); effect.Properties["Mode"] = 18;
            effect.Properties["Params0"] = new Vector4(Math.Clamp((float)(s.Strength / 100.0), 0f, 1f), (float)s.Threshold, s.MaxLength, s.Vertical ? 1f : 0f);
            effect.Properties["Params1"] = new Vector4(s.Reverse ? 1f : 0f, 0, 0, 0);
        }
        else if (adjustment.Kind == AdjustmentKind.ParticleSystem)
        {
            var s = adjustment.ParticleSystemSettings ?? new();
            if (particleOverlaySurface is null || particleOverlaySurface.Width != width || particleOverlaySurface.Height != height)
                particleOverlaySurface = new Surface(width, height);
            else
                Array.Clear(particleOverlaySurface.Pixels);
            CreativeEffectRenderer.Apply(adjustment, particleOverlaySurface, 0, 0, width, height);
            particleOverlayTexture?.Dispose();
            particleOverlayTexture = gpu.Texture(particleOverlaySurface.Pixels, width, height, Format.R8G8B8A8_UNorm, particleOverlaySurface.Stride);
            effect.Source4 = particleOverlayTexture;
            effect.Properties["Mode"] = 21;
            effect.Properties["Int0"] = s.Additive ? 1 : 0;
        }
        else
        {
            var s = adjustment.SplitScreenSettings ?? new(); effect.Properties["Mode"] = 19;
            double rad = s.AngleDeg * Math.PI / 180.0;
            effect.Properties["Params0"] = new Vector4((float)s.Thickness, s.Panels, (float)(s.Offset * width), 0);
            effect.Properties["Params1"] = new Vector4((float)Math.Cos(rad), (float)Math.Sin(rad), 0, 0);
            effect.Properties["Params2"] = new Vector4((float)s.DividerColor.Red, (float)s.DividerColor.Green, (float)s.DividerColor.Blue, 1);
            effect.Properties["Params3"] = new Vector4((float)s.AccentColor.Red, (float)s.AccentColor.Green, (float)s.AccentColor.Blue, 1);
        }
        return effect;
    }

    private void EnsureBloom(Guid pinned)
    {
        if (bloomBright is not null) return;
        int w = Math.Max(1, (width + 1) / 2), h = Math.Max(1, (height + 1) / 2); long bytes = (long)w * h * 16;
        int ww = w, hh = h;
        for (int i = 0; i < 3; i++) { bytes += (long)ww * hh * 32; ww = Math.Max(1, (ww + 1) / 2); hh = Math.Max(1, (hh + 1) / 2); }
        Reserve(bytes, pinned);
        try
        {
            bloomPass = NewEffect("CreativeEffect"); bloomBright = gpu.Target(w, h, Format.R32G32B32A32_Float);
            for (int i = 0; i < 3; i++)
            {
                GpuTexture? horizontal = null;
                try { horizontal = gpu.Target(w, h, Format.R32G32B32A32_Float); bloomPlanes.Add((horizontal, gpu.Target(w, h, Format.R32G32B32A32_Float))); horizontal = null; }
                finally { horizontal?.Dispose(); }
                w = Math.Max(1, (w + 1) / 2); h = Math.Max(1, (h + 1) / 2);
            }
        }
        catch { DisposeBloom(); retainedBytes -= bytes; throw; }
    }

    private void DisposeBloom()
    {
        bloomPass?.Dispose(); bloomPass = null; bloomBright?.Dispose(); bloomBright = null;
        foreach (var plane in bloomPlanes) { plane.Horizontal.Dispose(); plane.Vertical.Dispose(); } bloomPlanes.Clear();
        particleOverlayTexture?.Dispose(); particleOverlayTexture = null;
    }
}
