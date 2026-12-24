using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Compositor.Core;

/// <summary>
/// Creative effects with a deterministic CPU reference and matching D3D11 passes.
/// Bloom's progressive, weighted blur pyramid follows three.js UnrealBloomPass and
/// LuminosityHighPassShader, mrdoob / three.js contributors, MIT.
/// https://github.com/mrdoob/three.js/blob/dev/examples/jsm/postprocessing/UnrealBloomPass.js
/// Adapted to three scales, linear premultiplied RGBA, pooled CPU planes and editable document pixels.
/// </summary>
public static class CreativeEffectRenderer
{
    internal static readonly float[] BlurWeights = [.22702703f, .19459459f, .12162162f, .05405405f, .01621622f];
    internal static readonly float[] BloomWeights = [.5f, .3f, .2f];
    private static readonly float[] linear = Enumerable.Range(0, 65536).Select(i =>
    {
        int alpha = i >> 8, color = i & 255; float c = alpha == 0 ? 0 : Math.Min(1, color / (float)alpha);
        return (c <= .04045f ? c / 12.92f : MathF.Pow((c + .055f) / 1.055f, 2.4f)) * (alpha / 255f);
    }).ToArray();

    public static void Apply(LayerAdjustment adjustment, Surface image, int x0, int y0, int x1, int y1)
    {
        if (adjustment.EffectAmount <= 0) return;
        if (adjustment.Kind == AdjustmentKind.Bloom) { Bloom(image, adjustment.BloomSettings ?? new(), x0, y0, x1, y1); return; }
        // Wave 3 effects own their pixels outright: no source copy, no sampling outside the region.
        if (adjustment.Kind == AdjustmentKind.InkOutline) { ApplyInkOutline(adjustment, image, x0, y0, x1, y1); return; }
        if (adjustment.Kind == AdjustmentKind.FilmBurn) { ApplyFilmBurn(adjustment, image, x0, y0, x1, y1); return; }
        if (adjustment.Kind == AdjustmentKind.PixelSort) { ApplyPixelSort(adjustment, image, x0, y0, x1, y1); return; }
        if (adjustment.Kind == AdjustmentKind.SplitScreen) { ApplySplitScreen(adjustment, image, x0, y0, x1, y1); return; }
        if (adjustment.Kind == AdjustmentKind.ParticleSystem) { ApplyParticleSystem(adjustment, image, x0, y0, x1, y1); return; }
        if (adjustment.Kind is AdjustmentKind.MangaShutter or AdjustmentKind.RadialErupt
            or AdjustmentKind.CrossFlash or AdjustmentKind.ComicFrame or AdjustmentKind.SpeedLines)
        {
            ApplyProcedural(adjustment, image, x0, y0, x1, y1);
            return;
        }
        var source = ArrayPool<byte>.Shared.Rent(image.Pixels.Length);
        image.Pixels.CopyTo(source, 0);
        try
        {
            if (adjustment.Kind is AdjustmentKind.ChromaticAberration or AdjustmentKind.CameraShake)
            {
                var chroma = adjustment.ChromaticAberrationSettings ?? new();
                float dx = (float)(Math.Cos(chroma.Angle * Math.PI / 180) * chroma.Amount), dy = (float)(Math.Sin(chroma.Angle * Math.PI / 180) * chroma.Amount);
                var pose = ShakePose(adjustment); float cos = (float)Math.Cos(pose.Radians), sin = (float)Math.Sin(pose.Radians), zoom = (float)pose.Zoom;
                Rows(y0, y1, x1 - x0, y =>
                {
                    for (int x = x0; x < x1; x++)
                    {
                        Vector4 result;
                        if (adjustment.Kind == AdjustmentKind.ChromaticAberration)
                        {
                            var red = Sample(source, image.Width, image.Height, x + dx, y + dy);
                            var green = Sample(source, image.Width, image.Height, x, y);
                            var blue = Sample(source, image.Width, image.Height, x - dx, y - dy);
                            result = new(red.X, green.Y, blue.Z, Math.Max(red.W, Math.Max(green.W, blue.W)));
                        }
                        else
                        {
                            float px = x + .5f - image.Width * .5f - (float)pose.X, py = y + .5f - image.Height * .5f - (float)pose.Y;
                            result = Sample(source, image.Width, image.Height, (px * cos + py * sin) / zoom + image.Width * .5f - .5f,
                                (-px * sin + py * cos) / zoom + image.Height * .5f - .5f);
                        }
                        Write(image.Pixels, y * image.Stride + x * 4, result);
                    }
                });
            }
            else if (adjustment.Kind == AdjustmentKind.GlitchSlash)
            {
                ApplyGlitchSlash(adjustment, source, image, x0, y0, x1, y1);
            }
            else if (adjustment.Kind == AdjustmentKind.ClothWave)
            {
                ApplyClothWave(adjustment, source, image, x0, y0, x1, y1);
            }
            else if (adjustment.Kind == AdjustmentKind.Halftone)
            {
                ApplyHalftone(adjustment, source, image, x0, y0, x1, y1);
            }
            else if (adjustment.Kind == AdjustmentKind.VhsCrt)
            {
                ApplyVhsCrt(adjustment, source, image, x0, y0, x1, y1);
            }
            else if (adjustment.Kind == AdjustmentKind.RadialZoomBlur)
            {
                ApplyRadialZoomBlur(adjustment, source, image, x0, y0, x1, y1);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(source); }
    }

    private static void ApplyGlitchSlash(LayerAdjustment adjustment, byte[] source, Surface image, int x0, int y0, int x1, int y1)
    {
        var s = adjustment.GlitchSlashSettings ?? new();
        int step = (int)MathF.Floor((float)(adjustment.EffectTime * s.Frequency) / Math.Max(1, s.FrameStep));
        float ampFactor = Math.Clamp((float)(s.Amount / 100.0), 0f, 1f);
        float splitAmt = (float)s.ChromaticSplit * ampFactor;
        float scanStrength = (float)s.ScanlineStrength * ampFactor;
        int slices = Math.Clamp(s.SliceCount, 2, 64);
        int w = image.Width, h = image.Height;
        Rows(y0, y1, x1 - x0, y =>
        {
            int slice = Math.Clamp((y * slices) / Math.Max(1, h), 0, slices - 1);
            uint h0 = HashU32(unchecked((uint)slice * 73856093u ^ (uint)step * 19349663u ^ s.Seed));
            uint h1 = HashU32(h0 ^ 0x9e3779b9u);
            float trigger = ((h0 & 0xFFFFu) / 65535f) < (0.35f + 0.55f * ampFactor) ? 1f : 0f;
            float shiftX = trigger * (((h1 & 0xFFFFu) / 32767.5f) - 1f) * (float)s.Amount;
            float splitX = trigger * splitAmt;
            float scan = (y & 2) != 0 ? (1f - 0.35f * scanStrength) : 1f;
            for (int x = x0; x < x1; x++)
            {
                float sx = x + shiftX;
                var red = Sample(source, w, h, sx + splitX, y);
                var green = Sample(source, w, h, sx, y);
                var blue = Sample(source, w, h, sx - splitX, y);
                float a = Math.Max(red.W, Math.Max(green.W, blue.W));
                Vector4 res = new(red.X * scan, green.Y * scan, blue.Z * scan, a);
                Write(image.Pixels, y * image.Stride + x * 4, res);
            }
        });
    }

    private static void ApplyClothWave(LayerAdjustment adjustment, byte[] source, Surface image, int x0, int y0, int x1, int y1)
    {
        var s = adjustment.ClothWaveSettings ?? new();
        int w = image.Width, h = image.Height;
        float amp = (float)s.Amplitude;
        float vRatio = (float)s.VerticalRatio;
        float fx = (float)(2.0 * Math.PI * s.FrequencyX);
        float fy = (float)(2.0 * Math.PI * s.FrequencyY);
        float phase = (float)(adjustment.EffectTime * s.Speed);
        float yStart = (float)s.MaskStartY;
        float ySpan = Math.Max(1e-4f, (float)(s.MaskEndY - s.MaskStartY));
        Rows(y0, y1, x1 - x0, y =>
        {
            float vn = (y + 0.5f) / Math.Max(1, h);
            float m = Math.Clamp((vn - yStart) / ySpan, 0f, 1f);
            float mask = m * m * (3f - 2f * m);
            for (int x = x0; x < x1; x++)
            {
                if (mask <= 1e-4f)
                {
                    int p = y * image.Stride + x * 4;
                    Array.Copy(source, p, image.Pixels, p, 4);
                    continue;
                }
                float un = (x + 0.5f) / Math.Max(1, w);
                float ang = vn * fy + un * fx - phase;
                float dx = MathF.Sin(ang) * amp * mask;
                float dy = MathF.Cos(ang * 1.15f) * amp * vRatio * mask;
                Write(image.Pixels, y * image.Stride + x * 4, Sample(source, w, h, x - dx, y - dy));
            }
        });
    }

    private static void ApplyProcedural(LayerAdjustment adjustment, Surface image, int x0, int y0, int x1, int y1)
    {
        int w = image.Width, h = image.Height;
        float invW = 1f / Math.Max(1, w), invH = 1f / Math.Max(1, h), maxDim = Math.Max(w, h);
        if (adjustment.Kind == AdjustmentKind.MangaShutter)
        {
            var s = adjustment.MangaShutterSettings ?? new();
            float p = Math.Clamp((float)(s.Progress / 100.0), 0f, 1f);
            if (p <= 0f || p >= 1f) return;
            double rad = s.AngleDeg * Math.PI / 180.0;
            float cosA = (float)Math.Cos(rad), sinA = (float)Math.Sin(rad);
            int bars = Math.Clamp(s.BarCount, 1, 12);
            float barW = 1.24f / bars;
            float bwNorm = (float)s.BorderWidth / maxDim;
            float bwAcross = (float)s.BorderWidth / Math.Max(w, 1);
            Vector3 barRgb = new((float)s.BarColor.Red * 255f, (float)s.BarColor.Green * 255f, (float)s.BarColor.Blue * 255f);
            Vector3 brdRgb = new((float)s.BorderColor.Red * 255f, (float)s.BorderColor.Green * 255f, (float)s.BorderColor.Blue * 255f);
            int timeStep = (int)MathF.Floor((float)(adjustment.EffectTime * 24.0));
            Rows(y0, y1, x1 - x0, y =>
            {
                float ry = (y + 0.5f) * invH - 0.5f;
                for (int x = x0; x < x1; x++)
                {
                    float rx = (x + 0.5f) * invW - 0.5f;
                    float u = rx * cosA + ry * sinA;
                    float v = -rx * sinA + ry * cosA;
                    float uShifted = u + 0.62f;
                    int idx = (int)MathF.Floor(uShifted / barW);
                    if (idx < 0 || idx >= bars) continue;
                    float uLocal = (uShifted - idx * barW) / barW;
                    float dirV = (idx & 1) == 1 ? -v : v;
                    float stagger = bars > 1 ? (idx / (float)(bars - 1)) * 0.25f : 0f;
                    float enter = Math.Clamp((p - stagger * 0.5f) / 0.35f, 0f, 1f);
                    float exit = Math.Clamp((p - (0.55f + stagger * 0.45f)) / 0.35f, 0f, 1f);
                    float v0 = -0.78f + exit * 1.56f;
                    float v1 = -0.78f + enter * 1.56f;
                    if (dirV < v0 || dirV > v1) continue;

                    float distSide = Math.Min(uLocal, 1f - uLocal) * barW;
                    float distEnd = Math.Min(dirV - v0, v1 - dirV);
                    bool isBorder = distSide < bwAcross || distEnd < bwNorm;
                    Vector3 rgb = isBorder ? brdRgb : barRgb;
                    if (!isBorder && s.ScratchStrength > 0.01)
                    {
                        int lane = (int)(uLocal * 24f);
                        uint sh = HashU32(unchecked((uint)(idx * 997 + lane * 37) ^ (uint)(timeStep * 131) ^ s.Seed));
                        if (((sh & 255u) / 255f) < (float)s.ScratchStrength * 0.28f)
                        {
                            float scratchV = (sh >> 8 & 255u) / 255f * 0.55f;
                            if (MathF.Abs(dirV) > scratchV)
                            {
                                float mix = Math.Clamp((float)s.ScratchStrength, 0f, 1f);
                                rgb = Vector3.Lerp(rgb, new Vector3(255f, 244f, 246f), mix * 0.85f);
                            }
                        }
                    }
                    Write(image.Pixels, y * image.Stride + x * 4, new Vector4(rgb.X, rgb.Y, rgb.Z, 255f));
                }
            });
            return;
        }
        if (adjustment.Kind == AdjustmentKind.RadialErupt)
        {
            var s = adjustment.RadialEruptSettings ?? new();
            float p = Math.Clamp((float)(s.Progress / 100.0), 0f, 1f);
            if (s.StepCount > 0) p = MathF.Floor(p * s.StepCount) / s.StepCount;
            float cx = (float)s.CenterX * w, cy = (float)s.CenterY * h;
            float mx = Math.Max(cx, w - cx), my = Math.Max(cy, h - cy);
            float maxR = MathF.Sqrt(mx * mx + my * my) * 1.06f;
            float feather = Math.Max(1f, (float)s.Feather);
            float jag = (float)s.Jaggedness;
            float spokes = s.Spokes;
            float seedOff = (s.Seed % 997u) * 0.13f;
            Vector3 tint = new((float)s.TintColor.Red * 255f, (float)s.TintColor.Green * 255f, (float)s.TintColor.Blue * 255f);
            Rows(y0, y1, x1 - x0, y =>
            {
                float dy = y + 0.5f - cy;
                for (int x = x0; x < x1; x++)
                {
                    float dx = x + 0.5f - cx;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    float theta = MathF.Atan2(dy, dx);
                    float tooth = 0.55f * MathF.Sin(theta * spokes + seedOff)
                                + 0.45f * MathF.Cos(theta * (spokes * 2f - 1f) - seedOff * 1.7f);
                    float rLim = p * maxR * (1f + jag * tooth);
                    float cov = Math.Clamp(0.5f + (rLim - dist) / feather, 0f, 1f);
                    if (s.Invert) cov = 1f - cov;
                    if (cov <= 1e-4f) continue;
                    int idx = y * image.Stride + x * 4;
                    float oa = image.Pixels[idx + 3];
                    float outA = Math.Clamp(oa + cov * (255f - oa), 0f, 255f);
                    float invCov = 1f - cov;
                    Vector4 res = new(
                        image.Pixels[idx] * invCov + tint.X * cov,
                        image.Pixels[idx + 1] * invCov + tint.Y * cov,
                        image.Pixels[idx + 2] * invCov + tint.Z * cov,
                        outA);
                    Write(image.Pixels, idx, res);
                }
            });
            return;
        }
        if (adjustment.Kind == AdjustmentKind.CrossFlash)
        {
            var s = adjustment.CrossFlashSettings ?? new();
            float power = Math.Clamp((float)(s.Strength / 100.0), 0f, 1f) * 1.65f;
            float cx = (float)s.CenterX * w, cy = (float)s.CenterY * h;
            float rad = Math.Max(8f, (float)s.Radius);
            float invRad2 = 1f / (rad * rad);
            float streakW = Math.Max(1.2f, rad * 0.022f);
            float streakLen2 = Math.Max(36f, rad * rad * 1.35f);
            int axes = Math.Clamp(s.Rays / 2, 0, 3);
            var cosA = new float[axes];
            var sinA = new float[axes];
            for (int k = 0; k < axes; k++)
            {
                double a = (s.AngleDeg + k * (180.0 / Math.Max(1, axes))) * Math.PI / 180.0;
                cosA[k] = (float)Math.Cos(a); sinA[k] = (float)Math.Sin(a);
            }
            Vector3 col = new((float)s.Color.Red, (float)s.Color.Green, (float)s.Color.Blue);
            float wash = Math.Clamp((float)(s.Wash * (s.Strength / 100.0)), 0f, 1f);
            Vector3 washRgb = Vector3.Lerp(Vector3.One, col, 0.32f) * wash;
            Rows(y0, y1, x1 - x0, y =>
            {
                float dy = y + 0.5f - cy;
                for (int x = x0; x < x1; x++)
                {
                    float dx = x + 0.5f - cx;
                    float r2 = dx * dx + dy * dy;
                    float rn2 = r2 * invRad2;
                    float halo = MathF.Exp(-rn2 * 4.5f) * power * 0.9f;
                    float core = MathF.Exp(-rn2 * 55f) * power * 1.6f;
                    float ray = 0f;
                    for (int k = 0; k < axes; k++)
                    {
                        float along = dx * cosA[k] + dy * sinA[k];
                        float perp = -dx * sinA[k] + dy * cosA[k];
                        float rK = MathF.Exp(-MathF.Abs(perp) / streakW) * MathF.Exp(-(along * along) / streakLen2);
                        if (rK > ray) ray = rK;
                    }
                    ray *= power * 1.15f;
                    Vector3 add = Vector3.Clamp(col * (halo + ray) + new Vector3(core) + washRgb, Vector3.Zero, Vector3.One);
                    int idx = y * image.Stride + x * 4;
                    float oa = image.Pixels[idx + 3] / 255f;
                    float addA = Math.Clamp(Math.Max(add.X, Math.Max(add.Y, add.Z)), 0f, 1f);
                    float outA = Math.Clamp(oa + addA * (1f - oa), 0f, 1f);
                    if (outA <= 1e-4f) continue;
                    Vector3 origStraight = oa > 1e-4f ? new Vector3(image.Pixels[idx], image.Pixels[idx + 1], image.Pixels[idx + 2]) / (oa * 255f) : Vector3.Zero;
                    Vector3 scr = Vector3.One - (Vector3.One - Vector3.Clamp(origStraight, Vector3.Zero, Vector3.One)) * (Vector3.One - add);
                    Vector3 finalStraight = oa > 1e-4f ? Vector3.Lerp(add, scr, oa / outA) : add;
                    Vector4 outBytes = new Vector4(finalStraight * outA * 255f, outA * 255f);
                    Write(image.Pixels, idx, outBytes);
                }
            });
            return;
        }
        if (adjustment.Kind == AdjustmentKind.ComicFrame)
        {
            var s = adjustment.ComicFrameSettings ?? new();
            float t = (float)s.Thickness;
            float at = (float)s.AccentThickness;
            Vector3 brd = new((float)s.BorderColor.Red * 255f, (float)s.BorderColor.Green * 255f, (float)s.BorderColor.Blue * 255f);
            Vector3 acc = new((float)s.AccentColor.Red * 255f, (float)s.AccentColor.Green * 255f, (float)s.AccentColor.Blue * 255f);
            bool hasSplit = Math.Abs(s.DiagonalSplit) > 0.1;
            double splitRad = s.DiagonalSplit * Math.PI / 180.0;
            float scos = (float)Math.Cos(splitRad), ssin = (float)Math.Sin(splitRad);
            float splitHalf = t * 0.35f;
            Rows(y0, y1, x1 - x0, y =>
            {
                float dy = y + 0.5f - h * 0.5f;
                float edgeY = Math.Min(y + 0.5f, h - 0.5f - y);
                for (int x = x0; x < x1; x++)
                {
                    float edgeX = Math.Min(x + 0.5f, w - 0.5f - x);
                    float edgeD = Math.Min(edgeX, edgeY);
                    float lineD = hasSplit ? MathF.Abs(dy * scos - (x + 0.5f - w * 0.5f) * ssin) : 1e6f;
                    bool inBorder = edgeD <= t || lineD <= splitHalf;
                    bool inAccent = !inBorder && at > 0f && (edgeD <= t + at || lineD <= splitHalf + at);
                    if (!inBorder && !inAccent) continue;
                    Vector3 col = inBorder ? brd : acc;
                    Write(image.Pixels, y * image.Stride + x * 4, new Vector4(col.X, col.Y, col.Z, 255f));
                }
            });
            return;
        }
        if (adjustment.Kind == AdjustmentKind.SpeedLines)
        {
            var s = adjustment.SpeedLinesSettings ?? new();
            float strength = Math.Clamp((float)(s.Strength / 100.0), 0f, 1f);
            if (strength <= 0f) return;
            float cx = (float)(s.CenterX * w), cy = (float)(s.CenterY * h);
            float maxR = MathF.Sqrt(w * w + h * h) * 0.55f;
            float density = (float)s.Density;
            float innerR = (float)s.InnerRadius;
            float sharp = Math.Clamp((float)s.Sharpness, 0.1f, 1f);
            double rad = s.AngleDeg * Math.PI / 180.0;
            float cosA = (float)Math.Cos(rad), sinA = (float)Math.Sin(rad);
            uint step = unchecked((uint)(int)MathF.Floor((float)(adjustment.EffectTime * 24.0) / Math.Max(1, s.FrameStep)) * 7919u + s.Seed);
            Vector3 lineCol = new((float)s.Color.Red * 255f, (float)s.Color.Green * 255f, (float)s.Color.Blue * 255f);
            float edgeSoft = MathF.Max(0.015f, (1f - sharp) * 0.35f);
            Rows(y0, y1, x1 - x0, y =>
            {
                float dy = y + 0.5f - cy;
                for (int x = x0; x < x1; x++)
                {
                    float dx = x + 0.5f - cx;
                    float cov = 0f;
                    if (s.Mode == 0)
                    {
                        float r = MathF.Sqrt(dx * dx + dy * dy);
                        float rn = r / MathF.Max(1f, maxR);
                        float theta = MathF.Atan2(dy, dx) + (float)rad;
                        float angNorm = ((theta / (2f * MathF.PI)) % 1f + 1f) % 1f;
                        float sectorF = angNorm * density;
                        int sec = (int)MathF.Floor(sectorF);
                        float localA = (sectorF - sec) - 0.5f; // -0.5..0.5
                        uint h1 = HashU32(unchecked((uint)sec * 2654435761u + step));
                        uint h2 = HashU32(unchecked(h1 ^ 0x9e3779b9u));
                        float r1 = (h1 & 0xFFFFu) / 65535f;
                        float r2 = (h2 & 0xFFFFu) / 65535f;
                        float startR = innerR + r1 * 0.32f;
                        if (rn > startR && r2 > 0.22f)
                        {
                            float radialT = Math.Clamp((rn - startR) / MathF.Max(0.08f, 1.05f - startR), 0f, 1f);
                            float halfWidth = (0.08f + r2 * 0.34f) * radialT;
                            float d = MathF.Abs(localA);
                            float lineMask = 1f - SmoothStep(halfWidth - edgeSoft, halfWidth + edgeSoft, d);
                            float tipMask = SmoothStep(startR, startR + 0.08f, rn);
                            cov = lineMask * tipMask;
                        }
                    }
                    else
                    {
                        float along = dx * cosA + dy * sinA;
                        float perp = -dx * sinA + dy * cosA;
                        float laneW = MathF.Max(2f, MathF.Min(w, h) / density);
                        float laneF = (perp + h) / laneW;
                        int lane = (int)MathF.Floor(laneF);
                        float localP = (laneF - lane) - 0.5f;
                        float normPerp = MathF.Abs(perp) / MathF.Max(1f, MathF.Min(w, h) * 0.5f);
                        uint h1 = HashU32(unchecked((uint)lane * 2246822519u + step));
                        uint h2 = HashU32(unchecked(h1 ^ 0x85ebca6bu));
                        float r1 = (h1 & 0xFFFFu) / 65535f;
                        float r2 = (h2 & 0xFFFFu) / 65535f;
                        float corridor = innerR * 0.85f + r1 * 0.22f;
                        if (normPerp > corridor && r2 > 0.28f)
                        {
                            float period = MathF.Max(80f, w * (0.45f + r1 * 0.7f));
                            float seg = (((along + r2 * period) / period) % 1f + 1f) % 1f;
                            float segEnv = MathF.Sin(seg * MathF.PI);
                            float halfW = (0.07f + r2 * 0.28f) * segEnv;
                            float lineMask = 1f - SmoothStep(halfW - edgeSoft, halfW + edgeSoft, MathF.Abs(localP));
                            float edgeMask = SmoothStep(corridor, corridor + 0.14f, normPerp);
                            cov = lineMask * edgeMask * SmoothStep(0.05f, 0.25f, segEnv);
                        }
                    }
                    float a = Math.Clamp(cov * strength, 0f, 1f);
                    if (a <= 1e-4f) continue;
                    int idx = y * image.Stride + x * 4;
                    float oa = image.Pixels[idx + 3] / 255f;
                    float inv = 1f - a;
                    float outR = lineCol.X * a + image.Pixels[idx] * inv;
                    float outG = lineCol.Y * a + image.Pixels[idx + 1] * inv;
                    float outB = lineCol.Z * a + image.Pixels[idx + 2] * inv;
                    float outA = (a + oa * inv) * 255f;
                    Write(image.Pixels, idx, new Vector4(outR, outG, outB, outA));
                }
            });
        }
    }

    private static void ApplyHalftone(LayerAdjustment adjustment, byte[] source, Surface image, int x0, int y0, int x1, int y1)
    {
        var s = adjustment.HalftoneSettings ?? new();
        float mix = Math.Clamp((float)(s.Strength / 100.0), 0f, 1f);
        if (mix <= 0f) return;
        float dotSize = MathF.Max(2f, (float)s.DotSize);
        float contrast = (float)s.Contrast;
        float baseAngle = (float)(s.AngleDeg * Math.PI / 180.0);
        Vector3 ink = new((float)s.InkColor.Red, (float)s.InkColor.Green, (float)s.InkColor.Blue);
        Vector3 paper = new((float)s.PaperColor.Red, (float)s.PaperColor.Green, (float)s.PaperColor.Blue);
        float aa = 1.15f / dotSize;

        static float ScreenDot(float px, float py, float angle, float cell, float coverage, float aaWidth)
        {
            float c = MathF.Cos(angle), sn = MathF.Sin(angle);
            float rx = (px * c - py * sn) / cell;
            float ry = (px * sn + py * c) / cell;
            float fx = rx - MathF.Floor(rx) - 0.5f;
            float fy = ry - MathF.Floor(ry) - 0.5f;
            float dist = MathF.Sqrt(fx * fx + fy * fy);
            float radius = MathF.Sqrt(Math.Clamp(coverage, 0f, 1f)) * 0.72f;
            return 1f - SmoothStep(radius - aaWidth, radius + aaWidth, dist);
        }

        Rows(y0, y1, x1 - x0, y =>
        {
            for (int x = x0; x < x1; x++)
            {
                int idx = y * image.Stride + x * 4;
                float a = source[idx + 3] / 255f;
                if (a <= 1e-4f) continue;
                float sr = Math.Clamp(source[idx] / (a * 255f), 0f, 1f);
                float sg = Math.Clamp(source[idx + 1] / (a * 255f), 0f, 1f);
                float sb = Math.Clamp(source[idx + 2] / (a * 255f), 0f, 1f);
                Vector3 ht;
                if (s.Mode == 0)
                {
                    float lum = 0.299f * sr + 0.587f * sg + 0.114f * sb;
                    lum = Math.Clamp((lum - 0.5f) * contrast + 0.5f, 0f, 1f);
                    float dot = ScreenDot(x + 0.5f, y + 0.5f, baseAngle, dotSize, 1f - lum, aa);
                    ht = Vector3.Lerp(paper, ink, dot);
                }
                else
                {
                    float rC = Math.Clamp((sr - 0.5f) * contrast + 0.5f, 0f, 1f);
                    float gC = Math.Clamp((sg - 0.5f) * contrast + 0.5f, 0f, 1f);
                    float bC = Math.Clamp((sb - 0.5f) * contrast + 0.5f, 0f, 1f);
                    float cVal = 1f - rC, mVal = 1f - gC, yVal = 1f - bC;
                    float kVal = MathF.Min(cVal, MathF.Min(mVal, yVal)) * 0.65f;
                    float cDot = ScreenDot(x + 0.5f, y + 0.5f, baseAngle + 0.2618f, dotSize, Math.Clamp(cVal - kVal * 0.5f, 0f, 1f), aa);
                    float mDot = ScreenDot(x + 0.5f, y + 0.5f, baseAngle + 1.3090f, dotSize, Math.Clamp(mVal - kVal * 0.5f, 0f, 1f), aa);
                    float yDot = ScreenDot(x + 0.5f, y + 0.5f, baseAngle, dotSize, Math.Clamp(yVal - kVal * 0.5f, 0f, 1f), aa);
                    float kDot = ScreenDot(x + 0.5f, y + 0.5f, baseAngle + 0.7854f, dotSize, kVal, aa);
                    Vector3 sub = new(1f - cDot * 0.92f, 1f - mDot * 0.92f, 1f - yDot * 0.92f);
                    ht = Vector3.Clamp(paper * sub * (1f - kDot * 0.88f), Vector3.Zero, Vector3.One);
                }
                Vector3 orig = new(sr, sg, sb);
                Vector3 finalCol = Vector3.Lerp(orig, ht, mix);
                Write(image.Pixels, idx, new Vector4(finalCol * a * 255f, a * 255f));
            }
        });
    }

    private static void ApplyVhsCrt(LayerAdjustment adjustment, byte[] source, Surface image, int x0, int y0, int x1, int y1)
    {
        var s = adjustment.VhsCrtSettings ?? new();
        float mix = Math.Clamp((float)(s.Strength / 100.0), 0f, 1f);
        if (mix <= 0f) return;
        int w = image.Width, h = image.Height;
        float scanStr = (float)s.ScanlineStrength * mix;
        float bleed = (float)s.ColorBleed * mix;
        float track = (float)s.TrackingNoise * mix;
        float curv = (float)s.Curvature * mix;
        float noiseStr = (float)s.NoiseStrength * mix;
        float time = (float)adjustment.EffectTime;
        uint frameHash = HashU32(unchecked((uint)(int)MathF.Floor(time * 24f) * 374761393u + s.Seed));
        float bandCenter = ((time * 0.37f + (s.Seed % 97u) * 0.0103f) % 1.25f + 1.25f) % 1.25f - 0.125f;

        Rows(y0, y1, x1 - x0, y =>
        {
            float v = (y + 0.5f) / h;
            float bandDist = MathF.Abs(v - bandCenter);
            float inBand = track > 0f ? MathF.Exp(-bandDist * bandDist * 380f) * track : 0f;
            uint rowHash = HashU32(unchecked((uint)y * 668265263u + frameHash));
            float rowJitter = ((rowHash & 0xFFFFu) / 32767.5f - 1f) * (1.2f * mix + 22f * inBand);
            float scanMask = 1f - scanStr * (0.5f - 0.5f * MathF.Cos(y * MathF.PI));
            for (int x = x0; x < x1; x++)
            {
                float u = (x + 0.5f) / w;
                float nx = u * 2f - 1f, ny = v * 2f - 1f;
                float r2 = nx * nx + ny * ny;
                float warp = 1f + curv * r2;
                float wu = (nx * warp) * 0.5f + 0.5f;
                float wv = (ny * warp) * 0.5f + 0.5f;
                int idx = y * image.Stride + x * 4;
                if (wu < 0f || wu > 1f || wv < 0f || wv > 1f)
                {
                    Write(image.Pixels, idx, new Vector4(0, 0, 0, 255f));
                    continue;
                }
                float sx = wu * w - 0.5f + rowJitter;
                float sy = wv * h - 0.5f;
                var cR = Sample(source, w, h, sx + bleed, sy);
                var cG = Sample(source, w, h, sx, sy);
                var cB = Sample(source, w, h, sx - bleed, sy);
                float alpha = MathF.Max(cG.W, MathF.Max(cR.W, cB.W));
                float vig = 1f - Math.Clamp(r2 * curv * 0.85f, 0f, 0.55f);
                uint pxHash = HashU32(unchecked((uint)x * 2246822519u ^ rowHash));
                float grain = (((pxHash & 0xFFFFu) / 32767.5f) - 1f) * 255f * noiseStr;
                float snow = (inBand > 0.12f && (pxHash & 255u) < (uint)(inBand * 95f)) ? 210f * inBand : 0f;
                float mult = scanMask * vig;
                float outR = Math.Clamp(cR.X * mult + grain + snow, 0f, 255f);
                float outG = Math.Clamp(cG.Y * mult + grain + snow, 0f, 255f);
                float outB = Math.Clamp(cB.Z * mult + grain + snow, 0f, 255f);
                Write(image.Pixels, idx, new Vector4(outR, outG, outB, Math.Clamp(alpha, 0f, 255f)));
            }
        });
    }

    private static void ApplyRadialZoomBlur(LayerAdjustment adjustment, byte[] source, Surface image, int x0, int y0, int x1, int y1)
    {
        var s = adjustment.RadialZoomBlurSettings ?? new();
        float str = Math.Clamp((float)(s.Strength / 100.0), 0f, 1f);
        if (str <= 0f) return;
        int w = image.Width, h = image.Height;
        float cx = (float)(s.CenterX * w), cy = (float)(s.CenterY * h);
        float maxR = MathF.Sqrt(w * w + h * h) * 0.5f;
        float innerR = (float)s.InnerRadius;
        float chroma = (float)s.ChromaticShift * 0.35f;
        int samples = Math.Clamp(s.Samples, 4, 24);
        float invSamples = 1f / samples;

        Rows(y0, y1, x1 - x0, y =>
        {
            float dy = y + 0.5f - cy;
            for (int x = x0; x < x1; x++)
            {
                float dx = x + 0.5f - cx;
                float rn = MathF.Sqrt(dx * dx + dy * dy) / MathF.Max(1f, maxR);
                float falloff = SmoothStep(innerR, MathF.Max(innerR + 0.05f, 1f), rn);
                float maxPull = str * 0.32f * falloff;
                int idx = y * image.Stride + x * 4;
                if (maxPull <= 1e-4f)
                {
                    Write(image.Pixels, idx, new Vector4(source[idx], source[idx + 1], source[idx + 2], source[idx + 3]));
                    continue;
                }
                float accR = 0f, accG = 0f, accB = 0f, accA = 0f;
                for (int i = 0; i < samples; i++)
                {
                    float t = i / (float)(samples - 1);
                    float pull = t * maxPull;
                    float pullR = pull * (1f + chroma);
                    float pullB = pull * (1f - chroma);
                    var sG = Sample(source, w, h, x - dx * pull, y - dy * pull);
                    if (chroma > 1e-3f)
                    {
                        var sR = Sample(source, w, h, x - dx * pullR, y - dy * pullR);
                        var sB = Sample(source, w, h, x - dx * pullB, y - dy * pullB);
                        accR += sR.X; accG += sG.Y; accB += sB.Z; accA += MathF.Max(sG.W, MathF.Max(sR.W, sB.W));
                    }
                    else
                    {
                        accR += sG.X; accG += sG.Y; accB += sG.Z; accA += sG.W;
                    }
                }
                Write(image.Pixels, idx, new Vector4(accR * invSamples, accG * invSamples, accB * invSamples, accA * invSamples));
            }
        });
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / MathF.Max(1e-6f, edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    // --- InkOutline: a comic sticker outline grown from the alpha silhouette ---

    /// <summary>
    /// Grows the coverage with a separable max filter and paints the band between the grown and the
    /// original silhouette. A layer with transparency gains a solid sticker outline outside its
    /// edges; a fully opaque frame would have no such band, so it inks an inset panel border instead.
    /// <see cref="InkOutlineSettings.OuterOnly"/> false adds the inner edge for transparent layers too.
    /// Everything stays premultiplied: ink is a solid color mixed over the existing pixel by coverage.
    /// </summary>
    private static void ApplyInkOutline(LayerAdjustment adjustment, Surface image, int x0, int y0, int x1, int y1)
    {
        var s = adjustment.InkOutlineSettings ?? new();
        int width = x1 - x0, height = y1 - y0;
        if (width <= 0 || height <= 0) return;
        float thickness = (float)Math.Clamp((double)s.Thickness, 0, 40);
        if (thickness < .5f) return;
        float softness = (float)Math.Clamp((double)s.Softness, 0, 1);
        int fullRadius = Math.Max(1, (int)MathF.Round(thickness));
        int blurRadius = Math.Min(fullRadius, (int)MathF.Ceiling(softness * thickness * .5f));
        int growRadius = Math.Max(0, fullRadius - blurRadius);
        int count = checked(width * height);
        byte[] silhouette = ArrayPool<byte>.Shared.Rent(count);
        byte[] spare = ArrayPool<byte>.Shared.Rent(count);
        byte[] outline = ArrayPool<byte>.Shared.Rent(count);
        byte[]? inner = null;
        try
        {
            var pixels = image.Pixels;
            Rows(0, height, width, y =>
            {
                int source = (y0 + y) * image.Stride + x0 * 4, local = y * width;
                for (int x = 0; x < width; x++) silhouette[local + x] = pixels[source + x * 4 + 3];
            });
            bool transparent = false;
            for (int i = 0; i < count; i++)
            {
                if (silhouette[i] < 255) { transparent = true; break; }
            }

            // D = coverage grown by growRadius, optionally feathered over the outer softness radius.
            MaxRows(silhouette, spare, width, height, growRadius, 0, 0);
            MaxColumns(spare, outline, width, height, growRadius, 0, 0);
            if (blurRadius > 0)
            {
                BoxRows(outline, spare, width, height, blurRadius);
                BoxColumns(spare, outline, width, height, blurRadius);
            }
            for (int i = 0; i < count; i++) outline[i] = (byte)Math.Max(0, outline[i] - silhouette[i]);

            // The inner edge needs the opposite transform: erode the coverage by growing its complement.
            // Missing pixels outside the drawn region count as opaque, so a partial render cannot print
            // a spurious border inside the canvas; the canvas edges themselves count as transparent.
            if (!s.OuterOnly || !transparent)
            {
                inner = ArrayPool<byte>.Shared.Rent(count);
                for (int i = 0; i < count; i++) spare[i] = (byte)(255 - silhouette[i]);
                byte outsideLeft = x0 == 0 ? (byte)255 : (byte)0;
                byte outsideRight = x1 == image.Width ? (byte)255 : (byte)0;
                byte outsideTop = y0 == 0 ? (byte)255 : (byte)0;
                byte outsideBottom = y1 == image.Height ? (byte)255 : (byte)0;
                MaxRows(spare, inner, width, height, fullRadius, outsideLeft, outsideRight);
                MaxColumns(inner, spare, width, height, fullRadius, outsideTop, outsideBottom);
                for (int i = 0; i < count; i++)
                    inner[i] = (byte)Math.Max(0, silhouette[i] - (255 - spare[i]));
            }

            Vector3 ink = new((float)s.Color.Red, (float)s.Color.Green, (float)s.Color.Blue);
            byte[]? shade = inner;
            Rows(0, height, width, y =>
            {
                int local = y * width, row = (y0 + y) * image.Stride + x0 * 4;
                for (int x = 0; x < width; x++)
                {
                    int band = outline[local + x];
                    if (shade is not null) band = Math.Min(255, band + shade[local + x]);
                    if (band == 0) continue;
                    int index = row + x * 4;
                    float coverage = band / 255f, keep = 1f - coverage;
                    Write(pixels, index, new Vector4(
                        ink.X * 255f * coverage + pixels[index] * keep,
                        ink.Y * 255f * coverage + pixels[index + 1] * keep,
                        ink.Z * 255f * coverage + pixels[index + 2] * keep,
                        coverage * 255f + pixels[index + 3] * keep));
                }
            });
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(silhouette);
            ArrayPool<byte>.Shared.Return(spare);
            ArrayPool<byte>.Shared.Return(outline);
            if (inner is not null) ArrayPool<byte>.Shared.Return(inner);
        }
    }

    /// <summary>Horizontal max filter with an explicit value beyond each end of the row.</summary>
    private static void MaxRows(byte[] source, byte[] target, int width, int height, int radius, byte left, byte right) =>
        Rows(0, height, width, y =>
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int from = Math.Max(0, x - radius), to = Math.Min(width - 1, x + radius);
                byte best = source[row + from];
                for (int i = from + 1; i <= to; i++)
                {
                    byte value = source[row + i];
                    if (value > best) best = value;
                }
                if (x - radius < 0 && left > best) best = left;
                if (x + radius > width - 1 && right > best) best = right;
                target[row + x] = best;
            }
        });

    /// <summary>Vertical max filter with an explicit value beyond each end of the column.</summary>
    private static void MaxColumns(byte[] source, byte[] target, int width, int height, int radius, byte top, byte bottom) =>
        Rows(0, height, width, y =>
        {
            int from = Math.Max(0, y - radius), to = Math.Min(height - 1, y + radius), row = y * width;
            for (int x = 0; x < width; x++)
            {
                byte best = source[from * width + x];
                for (int i = from + 1; i <= to; i++)
                {
                    byte value = source[i * width + x];
                    if (value > best) best = value;
                }
                if (y - radius < 0 && top > best) best = top;
                if (y + radius > height - 1 && bottom > best) best = bottom;
                target[row + x] = best;
            }
        });

    /// <summary>Horizontal box blur, treating the pixels beyond the row as zero ink.</summary>
    private static void BoxRows(byte[] source, byte[] target, int width, int height, int radius)
    {
        int span = radius * 2 + 1, half = span / 2;
        Rows(0, height, width, y =>
        {
            int row = y * width, sum = 0;
            for (int i = 0; i <= radius && i < width; i++) sum += source[row + i];
            for (int x = 0; x < width; x++)
            {
                target[row + x] = (byte)((sum + half) / span);
                int add = x + radius + 1, drop = x - radius;
                if (add < width) sum += source[row + add];
                if (drop >= 0) sum -= source[row + drop];
            }
        });
    }

    /// <summary>Vertical box blur with a running sum per column, one column per worker.</summary>
    private static void BoxColumns(byte[] source, byte[] target, int width, int height, int radius)
    {
        int span = radius * 2 + 1, half = span / 2;
        Rows(0, width, height, x =>
        {
            int sum = 0;
            for (int i = 0; i <= radius && i < height; i++) sum += source[i * width + x];
            for (int y = 0; y < height; y++)
            {
                target[y * width + x] = (byte)((sum + half) / span);
                int add = y + radius + 1, drop = y - radius;
                if (add < height) sum += source[add * width + x];
                if (drop >= 0) sum -= source[drop * width + x];
            }
        });
    }

    // --- FilmBurn: an organic cinema light leak screened over the frame ---

    /// <summary>
    /// Multi-frequency value noise warps a light source that drifts with <see cref="LayerAdjustment.EffectTime"/>
    /// while <see cref="FilmBurnSettings.Progress"/> drives its front across the frame. The broad wash
    /// takes <see cref="FilmBurnSettings.ColorA"/>, the hot front <see cref="FilmBurnSettings.ColorB"/>,
    /// and the result is screened over the existing pixels so highlights blow out like real film burn.
    /// </summary>
    private static void ApplyFilmBurn(LayerAdjustment adjustment, Surface image, int x0, int y0, int x1, int y1)
    {
        var s = adjustment.FilmBurnSettings ?? new();
        float energy = Math.Clamp((float)(s.Strength / 100.0), 0f, 1f);
        int w = image.Width, h = image.Height;
        if (energy <= 0f || w <= 0 || h <= 0) return;
        float invW = 1f / w, invH = 1f / h;
        float progress = Math.Clamp((float)(s.Progress / 100.0), 0f, 1f);
        float time = (float)adjustment.EffectTime;
        uint seed = s.Seed;
        float drift = (seed % 360u) * (MathF.PI / 180f);
        float orbit = .55f + .45f * progress;
        float cx = .5f + .46f * MathF.Cos(drift + time * .23f) * orbit;
        float cy = .5f + .46f * MathF.Sin(drift * 1.27f + time * .19f + 1.1f) * orbit;
        float front = .16f + .86f * progress;
        float flicker = .84f + .16f * MathF.Sin(time * 13.7f + drift) * MathF.Sin(time * 5.3f + 2.2f);
        Vector3 colorA = new((float)s.ColorA.Red, (float)s.ColorA.Green, (float)s.ColorA.Blue);
        Vector3 colorB = new((float)s.ColorB.Red, (float)s.ColorB.Green, (float)s.ColorB.Blue);

        Rows(y0, y1, x1 - x0, y =>
        {
            float ny = (y + .5f) * invH;
            int row = y * image.Stride;
            for (int x = x0; x < x1; x++)
            {
                float nx = (x + .5f) * invW;
                float warp = (Fbm2(nx * 3.4f + time * .11f, ny * 3.4f - time * .07f, seed) - .5f) * .46f
                    + (Fbm2(nx * 8.1f - time * .19f, ny * 7.7f + time * .13f, seed ^ 0x9e3779b9u) - .5f) * .2f;
                float dx = nx - cx, dy = ny - cy;
                float distance = MathF.Sqrt(dx * dx + dy * dy) + warp;
                float inside = 1f - SmoothStep(front - .32f, front, distance);
                float rimDelta = distance - front;
                float rim = MathF.Exp(-rimDelta * rimDelta / .0055f);
                float veil = MathF.Exp(-distance * distance * 2.1f) * (.45f + .55f * progress);
                float grain = .62f + .38f * Fbm2(nx * 17f + time * .31f, ny * 17f + time * .27f, seed ^ 0x517cc1b7u);
                float heat = Math.Clamp((.55f * veil + .5f * inside + 1.4f * rim) * grain * flicker, 0f, 1f) * energy;
                if (heat <= 1e-4f) continue;
                Vector3 tint = Vector3.Lerp(colorA, colorB, Math.Clamp(rim * 1.1f + inside * .35f, 0f, 1f));
                ScreenLight(image.Pixels, row + x * 4, Vector3.Clamp(tint * (heat * 1.1f), Vector3.Zero, Vector3.One));
            }
        });
    }

    /// <summary>Screens a straight light color over one premultiplied pixel, keeping colors within alpha.</summary>
    private static void ScreenLight(byte[] pixels, int index, Vector3 light)
    {
        float addAlpha = Math.Clamp(MathF.Max(light.X, MathF.Max(light.Y, light.Z)), 0f, 1f);
        if (addAlpha <= 1e-4f) return;
        float baseAlpha = pixels[index + 3] / 255f;
        float outAlpha = Math.Clamp(baseAlpha + addAlpha * (1f - baseAlpha), 0f, 1f);
        if (outAlpha <= 1e-4f) return;
        Vector3 straight = baseAlpha > 1e-4f
            ? new Vector3(pixels[index], pixels[index + 1], pixels[index + 2]) / (baseAlpha * 255f) : Vector3.Zero;
        Vector3 screened = Vector3.One - (Vector3.One - Vector3.Clamp(straight, Vector3.Zero, Vector3.One))
            * (Vector3.One - light);
        Vector3 result = baseAlpha > 1e-4f ? Vector3.Lerp(light, screened, baseAlpha / outAlpha) : light;
        Write(pixels, index, new Vector4(result * outAlpha * 255f, outAlpha * 255f));
    }

    // --- PixelSort: cyber glitch sorting of bright or dark spans ---

    /// <summary>
    /// Finds the spans of a scan line whose straight (unpremultiplied) luminance clears
    /// <see cref="PixelSortSettings.Threshold"/> and counting-sorts each span chunk of at most
    /// <see cref="PixelSortSettings.MaxLength"/> pixels. Counting sort over the 256 luminance steps is
    /// stable, linear and identical on every run; <see cref="PixelSortSettings.Strength"/> mixes the
    /// sorted line back over the original, and every pixel keeps its own premultiplied bytes.
    /// </summary>
    private static void ApplyPixelSort(LayerAdjustment adjustment, Surface image, int x0, int y0, int x1, int y1)
    {
        var s = adjustment.PixelSortSettings ?? new();
        float mix = Math.Clamp((float)(s.Strength / 100.0), 0f, 1f);
        int width = x1 - x0, height = y1 - y0;
        if (mix <= 0f || width <= 0 || height <= 0) return;
        int threshold = (int)Math.Round(Math.Clamp((double)s.Threshold, 0, 1) * 255);
        int maxLength = Math.Clamp(s.MaxLength, 4, 240);
        bool vertical = s.Vertical, reverse = s.Reverse;
        var pixels = image.Pixels;
        int lines = vertical ? width : height;
        long work = (long)lines * Math.Max(width, height);
        if (work >= 65_536) Parallel.For(0, lines, AdjustmentEngine.ParallelPointOptions, SortLine);
        else for (int line = 0; line < lines; line++) SortLine(line);

        void SortLine(int line)
        {
            int start = vertical ? y0 * image.Stride + (x0 + line) * 4 : (y0 + line) * image.Stride + x0 * 4;
            int step = vertical ? image.Stride : 4;
            int length = vertical ? height : width;
            byte[] scratch = ArrayPool<byte>.Shared.Rent(maxLength * 4);
            try
            {
                int run = -1;
                for (int i = 0; i <= length; i++)
                {
                    bool bright = i < length && Luminance(pixels, start + i * step) > threshold;
                    if (bright) { if (run < 0) run = i; continue; }
                    if (run < 0) continue;
                    for (int offset = run; offset < i; offset += maxLength)
                        SortChunk(start, step, offset, Math.Min(maxLength, i - offset), scratch);
                    run = -1;
                }
            }
            finally { ArrayPool<byte>.Shared.Return(scratch); }
        }

        void SortChunk(int lineBase, int stride, int offset, int count, byte[] buffer)
        {
            if (count < 2) return;
            Span<int> buckets = stackalloc int[256];
            buckets.Clear();
            for (int i = 0; i < count; i++) buckets[Luminance(pixels, lineBase + (offset + i) * stride)]++;
            int running = 0;
            for (int value = 0; value < 256; value++)
            {
                int bucketCount = buckets[value];
                buckets[value] = running;
                running += bucketCount;
            }
            for (int i = 0; i < count; i++)
            {
                int index = lineBase + (offset + i) * stride;
                int value = Luminance(pixels, index);
                int position = reverse ? count - 1 - buckets[value] : buckets[value];
                buckets[value]++;
                Array.Copy(pixels, index, buffer, position * 4, 4);
            }
            float keep = 1f - mix;
            for (int i = 0; i < count; i++)
            {
                int index = lineBase + (offset + i) * stride, sorted = i * 4;
                for (int channel = 0; channel < 4; channel++)
                {
                    pixels[index + channel] = (byte)Math.Clamp(
                        (int)MathF.Round(pixels[index + channel] * keep + buffer[sorted + channel] * mix), 0, 255);
                }
            }
        }
    }

    /// <summary>The pixel's own luminance on the 0–255 scale, unpremultiplied so coverage does not darken it.</summary>
    private static int Luminance(byte[] pixels, int index)
    {
        int alpha = pixels[index + 3];
        if (alpha == 0) return 0;
        int weighted = 2126 * pixels[index] + 7152 * pixels[index + 1] + 722 * pixels[index + 2];
        return Math.Min(255, weighted * 255 / (10_000 * alpha));
    }

    // --- SplitScreen: slanted manga panel dividers with accent hairlines ---

    /// <summary>
    /// Projects each pixel onto the divider normal, then paints razor-sharp bars at the panel seams
    /// (one for two panels, two at the thirds for three) with a crisp accent hairline on each side.
    /// The bars composite over the frame as an opaque layer, so the result stays premultiplied.
    /// </summary>
    private static void ApplySplitScreen(LayerAdjustment adjustment, Surface image, int x0, int y0, int x1, int y1)
    {
        var s = adjustment.SplitScreenSettings ?? new();
        float thickness = (float)Math.Clamp((double)s.Thickness, 0, 40);
        int w = image.Width, h = image.Height;
        if (thickness < .5f || w <= 0 || h <= 0) return;
        double radians = s.AngleDeg * Math.PI / 180.0;
        float cos = (float)Math.Cos(radians), sin = (float)Math.Sin(radians);
        float centerX = w * .5f, centerY = h * .5f;
        float halfExtent = (MathF.Abs(cos) * w + MathF.Abs(sin) * h) * .5f;
        float offset = (float)(Math.Clamp((double)s.Offset, -.4, .4) * halfExtent);
        float halfBar = thickness * .5f;
        float hair = MathF.Max(1f, MathF.Round(thickness * .12f));
        float[] dividers = s.Panels == 3
            ? new[] { offset - halfExtent / 3f, offset + halfExtent / 3f }
            : new[] { offset };
        Vector3 bar = new((float)s.DividerColor.Red, (float)s.DividerColor.Green, (float)s.DividerColor.Blue);
        Vector3 accent = new((float)s.AccentColor.Red, (float)s.AccentColor.Green, (float)s.AccentColor.Blue);
        var pixels = image.Pixels;

        Rows(y0, y1, x1 - x0, y =>
        {
            float dy = y + .5f - centerY;
            int row = y * image.Stride;
            for (int x = x0; x < x1; x++)
            {
                float u = (x + .5f - centerX) * cos + dy * sin;
                float coverage = 0f;
                Vector3 color = bar;
                for (int i = 0; i < dividers.Length; i++)
                {
                    float distance = MathF.Abs(u - dividers[i]);
                    float fill = Math.Clamp(halfBar + .5f - distance, 0f, 1f);
                    if (fill > 0f) { coverage = fill; color = bar; break; }
                    float line = Math.Clamp(hair + .5f - MathF.Max(0f, distance - halfBar), 0f, 1f);
                    if (line > coverage) { coverage = line; color = accent; }
                }
                if (coverage <= 0f) continue;
                int index = row + x * 4;
                float keep = 1f - coverage;
                Write(pixels, index, new Vector4(
                    color.X * 255f * coverage + pixels[index] * keep,
                    color.Y * 255f * coverage + pixels[index + 1] * keep,
                    color.Z * 255f * coverage + pixels[index + 2] * keep,
                    coverage * 255f + pixels[index + 3] * keep));
            }
        });
    }

    // --- ParticleSystem: an AE-grade emitter, splatted one particle at a time ---

    /// <summary>The silhouette a preset stamps for each particle.</summary>
    private enum ParticleShape
    {
        Orb,
        Flake,
        Star,
        Streak,
    }

    /// <summary>
    /// How a preset bends the shared sliders. The palette, count, strength, emitter and launch
    /// geometry stay the layer's own values; the preset only decides the silhouette and the
    /// motion character (relative size, speed, gravity, life, turbulence, glow, core sharpness,
    /// ring and flicker).
    /// </summary>
    private readonly record struct ParticleStyle(ParticleShape Shape, float Size, float Speed,
        float Gravity, float Life, float Turbulence, float Glow, float CorePower, float Ring,
        float Flicker);

    private static ParticleStyle PresetStyle(int preset) => preset switch
    {
        // Snow: crisp flakes drifting slowly, barely pulled down.
        1 => new(ParticleShape.Flake, 1.05f, .22f, .10f, 1.60f, 1.35f, .40f, 1.0f, 0f, 0f),
        // Energy orbs: big soft globes with a bright ring, floating upward.
        2 => new(ParticleShape.Orb, 1.65f, .50f, -.15f, 1.20f, .75f, 1.35f, 1.40f, .55f, .05f),
        // Comic stars: bold five-point stars that spin as they fly.
        3 => new(ParticleShape.Star, 1.35f, .75f, .35f, 1.00f, .90f, .20f, 1.0f, 0f, 0f),
        // Rain streaks: fast, thin, velocity-aligned capsules pulled down by gravity.
        4 => new(ParticleShape.Streak, .45f, 2.10f, 1.50f, .70f, .45f, 0f, 1.0f, 0f, 0f),
        // Embers: tiny hot cinders rising on a wide, flickering wisp.
        5 => new(ParticleShape.Orb, .60f, .45f, -.55f, 1.40f, 2.10f, 1.00f, 2.0f, .18f, .22f),
        // Sparks: small, sharp, fast shards thrown down the cone.
        _ => new(ParticleShape.Orb, .55f, 1.30f, .55f, .75f, 1.10f, .75f, 2.4f, 0f, 0f),
    };

    /// <summary>
    /// One particle's drawing parameters. Coverage is analytic and antialiased, so a particle
    /// only ever visits the pixels inside its own tight bounding box.
    /// </summary>
    private struct ParticleStamp
    {
        public float Radius;
        public float Glow;
        public float CorePower;
        public float Ring;
        public float Spin;
        public float AxisX;
        public float AxisY;
        public float Trail;
        public float HalfWidth;
    }

    /// <summary>
    /// One silhouette's analytic coverage. <see cref="Splat{TProfile}"/> is generic over the
    /// profile, so a splat compiles to the shape's own math instead of switching on the shape for
    /// every pixel of every particle.
    /// </summary>
    private interface IParticleProfile
    {
        static abstract float Coverage(in ParticleStamp stamp, float dx, float dy);
    }

    /// <summary>A parabolic core inside a cubic halo, with an optional bright ring.</summary>
    private readonly struct OrbProfile : IParticleProfile
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Coverage(in ParticleStamp stamp, float dx, float dy)
        {
            float squaredDistance = dx * dx + dy * dy;
            // The profile dies at 1.6 radii, so the corners of the square splat box can skip the
            // root; the margin keeps every boundary pixel on the exact path.
            float limit = stamp.Radius * 1.6f + .5f;
            if (squaredDistance > limit * limit) return 0f;
            float distance = MathF.Sqrt(squaredDistance);
            float q = distance / MathF.Max(1e-3f, stamp.Radius);
            if (q > 1.6f) return 0f;
            float squared = q * q;
            float core = squared < 1f ? 1f - squared : 0f;
            if (stamp.CorePower >= 2.2f) core = core * core * core;
            else if (stamp.CorePower >= 1.5f) core = core * core;
            float halo = 1f - squared * (.390625f);
            halo = halo * halo * halo * stamp.Glow * .62f;
            float cover = core + halo;
            if (stamp.Ring > 0f)
            {
                float dr = q - 1.05f;
                cover += stamp.Ring * stamp.Glow * MathF.Exp(-dr * dr * 18f) * .55f;
            }
            return cover > 1f ? 1f : cover;
        }
    }

    /// <summary>Six arms sixty degrees apart, a round hub, and a faint halo.</summary>
    private readonly struct FlakeProfile : IParticleProfile
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Coverage(in ParticleStamp stamp, float dx, float dy)
        {
            float squaredDistance = dx * dx + dy * dy;
            float limit = stamp.Radius * 1.55f + .5f;
            if (squaredDistance > limit * limit) return 0f;
            float distance = MathF.Sqrt(squaredDistance);
            if (distance > stamp.Radius * 1.55f) return 0f;
            const float aa = .85f;
            float angle = MathF.Atan2(dy, dx);
            const float sector = MathF.PI / 3f;
            float local = angle - sector * MathF.Floor(angle / sector + .5f);
            float perpendicular = MathF.Abs(MathF.Sin(local)) * distance;
            float armHalf = MathF.Max(.8f, stamp.Radius * .13f);
            float arm = (1f - SmoothStep(armHalf - aa, armHalf + aa, perpendicular))
                * (1f - SmoothStep(stamp.Radius * .8f, stamp.Radius + aa, distance));
            float hub = 1f - SmoothStep(stamp.Radius * .22f, stamp.Radius * .22f + aa, distance);
            float halo = stamp.Glow * .35f * (1f - SmoothStep(stamp.Radius * .4f, stamp.Radius * 1.55f, distance));
            return Math.Clamp(MathF.Max(MathF.Max(arm, hub), halo), 0f, 1f);
        }
    }

    /// <summary>Five points: the boundary runs out to the tip and back to an inner vertex.</summary>
    private readonly struct StarProfile : IParticleProfile
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Coverage(in ParticleStamp stamp, float dx, float dy)
        {
            float squaredDistance = dx * dx + dy * dy;
            // A star ends at its own radius plus the antialias band, so the corners of its box are
            // empty: skip them before paying for the angle.
            float limit = stamp.Radius + 1.5f;
            if (squaredDistance > limit * limit) return 0f;
            float distance = MathF.Sqrt(squaredDistance);
            if (distance > stamp.Radius + 1f) return 0f;
            const float aa = .9f;
            float angle = MathF.Atan2(dy, dx) + stamp.Spin;
            const float sector = 6.2831853f / 5f;
            float local = angle / sector;
            local -= MathF.Floor(local);
            float boundary = stamp.Radius * (.42f + .58f * MathF.Abs(2f * local - 1f));
            float edge = 1f - SmoothStep(boundary - aa, boundary + aa, distance);
            float body = edge * (.72f + .28f * Math.Clamp(1f - distance / MathF.Max(1f, boundary), 0f, 1f));
            float halo = stamp.Glow * .4f * (1f - SmoothStep(stamp.Radius * .7f, stamp.Radius + aa * 2f, distance));
            return MathF.Min(1f, MathF.Max(body, halo));
        }
    }

    /// <summary>A capsule from the head back along the travel; it fades toward the tail.</summary>
    private readonly struct StreakProfile : IParticleProfile
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Coverage(in ParticleStamp stamp, float dx, float dy)
        {
            float along = dx * stamp.AxisX + dy * stamp.AxisY;
            if (along > 1f || along < -stamp.Trail - 1f) return 0f;
            float perpendicular = MathF.Abs(-dx * stamp.AxisY + dy * stamp.AxisX);
            float t = Math.Clamp((along + stamp.Trail) / MathF.Max(1e-3f, stamp.Trail), 0f, 1f);
            float width = stamp.HalfWidth * (.35f + .65f * t);
            const float aa = .8f;
            float body = 1f - SmoothStep(width - aa, width + aa, perpendicular);
            return body * (.22f + .78f * t * t);
        }
    }

    /// <summary>
    /// Splats <see cref="ParticleSystemSettings.Count"/> particles at the adjustment's effect time.
    /// Every particle's birth phase, launch velocity, gravity and sinusoidal turbulence are read
    /// from a per-particle hash and evaluated in closed form, so no frame-to-frame simulation
    /// state exists: scrubbing back to a time is bit-identical, and two nearby times show the
    /// particles moved. Each particle then touches only the pixels inside its own tight bounding
    /// box (clipped to the requested region), which keeps the cost at O(count · r²) instead of a
    /// full-frame pass. Colors run from <see cref="ParticleSystemSettings.ColorStart"/> to
    /// <see cref="ParticleSystemSettings.ColorEnd"/> over each life with a smooth fade in and out,
    /// and every write stays premultiplied (R, G, B ≤ A) for both the additive and the alpha blend.
    /// </summary>
    private static void ApplyParticleSystem(LayerAdjustment adjustment, Surface image, int x0, int y0, int x1, int y1)
    {
        var s = adjustment.ParticleSystemSettings ?? new ParticleSystemSettings();
        int w = image.Width, h = image.Height;
        if (w <= 0 || h <= 0 || x0 >= x1 || y0 >= y1) return;
        float strength = Math.Clamp((float)(s.Strength / 100.0), 0f, 1f);
        if (strength <= 0f) return;

        var style = PresetStyle(s.Preset);
        float time = (float)adjustment.EffectTime;
        float emitterX = (float)s.EmitterX * w, emitterY = (float)s.EmitterY * h;
        float spreadX = (float)s.SpreadX * w, spreadY = (float)s.SpreadY * h;
        float diameter = MathF.Max(1f, (float)s.Size) * style.Size;
        float speed = (float)s.Speed * style.Speed;
        float gravity = (float)s.Gravity * style.Gravity;
        float turbulence = (float)s.Turbulence * style.Turbulence;
        float life = MathF.Max(.05f, (float)s.LifeSeconds * style.Life);
        float glow = Math.Clamp((float)s.Glow * style.Glow, 0f, 1f);
        float cone = (float)s.ConeDeg;
        int count = Math.Clamp(s.Count, 10, 600);
        bool additive = s.Additive;
        var startColor = new Vector3((float)s.ColorStart.Red, (float)s.ColorStart.Green, (float)s.ColorStart.Blue);
        var endColor = new Vector3((float)s.ColorEnd.Red, (float)s.ColorEnd.Green, (float)s.ColorEnd.Blue);
        var pixels = image.Pixels;
        int stride = image.Stride;

        for (int index = 0; index < count; index++)
        {
            uint hash = HashU32(unchecked((uint)index * 0x9e3779b1u + s.Seed * 0x85ebca77u + 0x632be5abu));
            uint h1 = HashU32(hash ^ 0x9e3779b9u);
            uint h2 = HashU32(unchecked(h1 + 0x7feb352du));
            uint h3 = HashU32(h2 ^ 0x846ca68bu);
            float r0 = ParticleUnit(hash), r1 = ParticleUnit(h1), r2 = ParticleUnit(h2), r3 = ParticleUnit(h3);

            // Each particle keeps its own life and a birth phase spread across it, so the field is
            // already populated at any time and every particle wraps on its own schedule.
            float particleLife = life * (.75f + .5f * r0);
            float age = time - r1 * particleLife;
            age -= MathF.Floor(age / particleLife) * particleLife;
            if (age < 0f || age >= particleLife) age = 0f;
            float lifeT = age / particleLife;

            float fade = MathF.Min(1f, lifeT / .1f) * MathF.Min(1f, (1f - lifeT) / .25f);
            fade = fade * fade * (3f - 2f * fade);
            float alpha = strength * fade;
            if (style.Flicker > 0f)
                alpha *= 1f - style.Flicker + style.Flicker * (.5f + .5f * MathF.Sin(time * 17.3f + r3 * 6.2831853f));
            if (alpha <= 1f / 512f) continue;

            float angle = ((float)s.DirectionDeg + (r2 - .5f) * cone) * (MathF.PI / 180f);
            float launchSpeed = speed * (.45f + .75f * r3);
            float vx = MathF.Cos(angle) * launchSpeed;
            float vy = MathF.Sin(angle) * launchSpeed;
            float ex = emitterX + (r0 - .5f) * spreadX;
            float ey = emitterY + (r1 - .5f) * spreadY;

            // Closed-form motion: ballistic launch plus a two-axis sinusoidal wisp.
            float phase = r3 * 6.2831853f;
            float drift = turbulence * age * .5f;
            float cx = ex + vx * age + MathF.Sin(age * 2.1f + phase) * drift;
            float cy = ey + vy * age + .5f * gravity * age * age + MathF.Cos(age * 2.7f + phase * 1.31f) * drift;

            float size = diameter * (.55f + .8f * r2);
            var color = Vector3.Lerp(startColor, endColor, lifeT * lifeT * (3f - 2f * lifeT));

            var stamp = new ParticleStamp
            {
                Radius = size * .5f,
                Glow = glow,
                CorePower = style.CorePower,
                Ring = style.Ring,
            };
            float minX, maxX, minY, maxY;
            if (style.Shape == ParticleShape.Streak)
            {
                float travel = MathF.Sqrt(vx * vx + vy * vy);
                float ux = 0f, uy = -1f;
                if (travel > 1e-3f) { ux = vx / travel; uy = vy / travel; }
                float trail = Math.Clamp(travel * .07f, size * .9f, 72f);
                float halfWidth = MathF.Max(.8f, size * .16f);
                stamp.AxisX = ux;
                stamp.AxisY = uy;
                stamp.Trail = trail;
                stamp.HalfWidth = halfWidth;
                stamp.Radius = halfWidth;
                float tailX = cx - ux * trail, tailY = cy - uy * trail;
                minX = MathF.Min(cx, tailX) - halfWidth - 1f;
                maxX = MathF.Max(cx, tailX) + halfWidth + 1f;
                minY = MathF.Min(cy, tailY) - halfWidth - 1f;
                maxY = MathF.Max(cy, tailY) + halfWidth + 1f;
            }
            else
            {
                if (style.Shape == ParticleShape.Star) stamp.Spin = r0 * 6.2831853f + time * (.5f + 1.2f * r2);
                // The radial profiles reach at most 1.6 radii; a star ends at its own radius, so it
                // gets the tighter box and never visits the empty corners.
                float half = style.Shape switch
                {
                    ParticleShape.Star => stamp.Radius + 2f,
                    ParticleShape.Flake => stamp.Radius * 1.6f + 1f,
                    _ => stamp.Radius * 1.7f + 1f,
                };
                minX = cx - half;
                maxX = cx + half;
                minY = cy - half;
                maxY = cy + half;
            }

            int firstX = Math.Max(x0, (int)MathF.Floor(minX)), lastX = Math.Min(x1 - 1, (int)MathF.Ceiling(maxX));
            int firstY = Math.Max(y0, (int)MathF.Floor(minY)), lastY = Math.Min(y1 - 1, (int)MathF.Ceiling(maxY));
            if (firstX > lastX || firstY > lastY) continue;

            switch (style.Shape)
            {
                case ParticleShape.Flake:
                    Splat<FlakeProfile>(pixels, stride, in stamp, firstX, lastX, firstY, lastY, cx, cy, color, alpha, additive);
                    break;
                case ParticleShape.Star:
                    Splat<StarProfile>(pixels, stride, in stamp, firstX, lastX, firstY, lastY, cx, cy, color, alpha, additive);
                    break;
                case ParticleShape.Streak:
                    Splat<StreakProfile>(pixels, stride, in stamp, firstX, lastX, firstY, lastY, cx, cy, color, alpha, additive);
                    break;
                default:
                    Splat<OrbProfile>(pixels, stride, in stamp, firstX, lastX, firstY, lastY, cx, cy, color, alpha, additive);
                    break;
            }
        }
    }

    /// <summary>
    /// Blends one particle over the pixels inside its box. The additive and the alpha ramp are
    /// separate loops, so the inner loop carries no per-pixel blend branch, and each channel is
    /// written straight into the surface (alpha first, colors clamped to it) with no temporary.
    /// </summary>
    private static void Splat<TProfile>(byte[] pixels, int stride, in ParticleStamp stamp,
        int firstX, int lastX, int firstY, int lastY, float cx, float cy, Vector3 color, float alpha, bool additive)
        where TProfile : struct, IParticleProfile
    {
        for (int y = firstY; y <= lastY; y++)
        {
            int row = y * stride;
            float dy = y + .5f - cy;
            if (additive)
            {
                for (int x = firstX; x <= lastX; x++)
                {
                    float cover = TProfile.Coverage(in stamp, x + .5f - cx, dy) * alpha;
                    if (cover <= 1f / 512f) continue;
                    int p = row + x * 4;
                    float sourceAlpha = cover * 255f;
                    byte alphaByte = Byte(pixels[p + 3] + sourceAlpha);
                    pixels[p + 3] = alphaByte;
                    pixels[p] = Math.Min(Byte(pixels[p] + color.X * sourceAlpha), alphaByte);
                    pixels[p + 1] = Math.Min(Byte(pixels[p + 1] + color.Y * sourceAlpha), alphaByte);
                    pixels[p + 2] = Math.Min(Byte(pixels[p + 2] + color.Z * sourceAlpha), alphaByte);
                }
            }
            else
            {
                for (int x = firstX; x <= lastX; x++)
                {
                    float cover = TProfile.Coverage(in stamp, x + .5f - cx, dy) * alpha;
                    if (cover <= 1f / 512f) continue;
                    int p = row + x * 4;
                    float sourceAlpha = cover * 255f;
                    float keep = 1f - cover;
                    byte alphaByte = Byte(sourceAlpha + pixels[p + 3] * keep);
                    pixels[p + 3] = alphaByte;
                    pixels[p] = Math.Min(Byte(color.X * sourceAlpha + pixels[p] * keep), alphaByte);
                    pixels[p + 1] = Math.Min(Byte(color.Y * sourceAlpha + pixels[p + 1] * keep), alphaByte);
                    pixels[p + 2] = Math.Min(Byte(color.Z * sourceAlpha + pixels[p + 2] * keep), alphaByte);
                }
            }
        }
    }

    /// <summary>A value in 0–1 fixed by the hash, used for every per-particle random choice.</summary>
    private static float ParticleUnit(uint hash) => (hash >> 8) * (1f / 16777216f);

    // --- deterministic value noise for the organic effects ---

    /// <summary>A value in 0–1 for an integer lattice point, fixed by the point and the seed.</summary>
    private static float Lattice01(int ix, int iy, uint seed) =>
        (HashU32(unchecked((uint)ix * 0x9e3779b1u ^ HashU32(unchecked((uint)iy * 0x85ebca77u ^ seed)))) >> 8) * (1f / 16777216f);

    /// <summary>Smooth 2D value noise: bilinear blend of seeded lattice values with a smoothstep ramp.</summary>
    private static float Noise2(float x, float y, uint seed)
    {
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        float fx = x - ix, fy = y - iy;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        float top = Lattice01(ix, iy, seed) + (Lattice01(ix + 1, iy, seed) - Lattice01(ix, iy, seed)) * fx;
        float bottom = Lattice01(ix, iy + 1, seed) + (Lattice01(ix + 1, iy + 1, seed) - Lattice01(ix, iy + 1, seed)) * fx;
        return top + (bottom - top) * fy;
    }

    /// <summary>Three octaves of <see cref="Noise2"/>, the multi-frequency organic field.</summary>
    private static float Fbm2(float x, float y, uint seed)
    {
        float sum = 0f, amplitude = .5f, total = 0f;
        for (int octave = 0; octave < 3; octave++)
        {
            sum += Noise2(x, y, seed + (uint)octave * 0x9e3779b9u) * amplitude;
            total += amplitude;
            amplitude *= .5f;
            x *= 2.03f;
            y *= 1.97f;
        }
        return sum / total;
    }

    internal static uint HashU32(uint x)
    {
        x ^= x >> 16; x = unchecked(x * 0x7feb352du); x ^= x >> 15; x = unchecked(x * 0x846ca68bu); x ^= x >> 16;
        return x;
    }

    public static (double X, double Y, double Radians, double Zoom) ShakePose(LayerAdjustment adjustment)
    {
        var settings = adjustment.CameraShakeSettings ?? new(); double t = adjustment.EffectTime * settings.Frequency;
        return (Noise(t, settings.Seed) * settings.Amount, Noise(t + 17.3, settings.Seed ^ 0x51ed270b) * settings.Amount,
            Noise(t * .7 + 43.1, settings.Seed ^ 0x9e3779b9) * settings.Rotation * Math.PI / 180 * Math.Min(1, settings.Amount / 12),
            1 + (settings.Zoom - 1) * Math.Min(1, settings.Amount / 12));
    }

    internal static double Noise(double time, uint seed)
    {
        int n = (int)Math.Floor(time); double t = time - n; t = t * t * t * (t * (t * 6 - 15) + 10);
        return Hash(n) + (Hash(n + 1) - Hash(n)) * t;
        double Hash(int value)
        {
            uint x = HashU32(unchecked((uint)value + seed + 0x9e3779b9));
            return x / (double)uint.MaxValue * 2 - 1;
        }
    }

    private static void Bloom(Surface image, BloomSettings settings, int x0, int y0, int x1, int y1)
    {
        var planes = new (Vector4[] Pixels, int Width, int Height)[3];
        try
        {
            int w = image.Width, h = image.Height;
            for (int level = 0; level < planes.Length; level++)
            {
                int sw = w, sh = h; w = Math.Max(1, (w + 1) / 2); h = Math.Max(1, (h + 1) / 2);
                var down = ArrayPool<Vector4>.Shared.Rent(w * h); var horizontal = ArrayPool<Vector4>.Shared.Rent(w * h);
                var output = ArrayPool<Vector4>.Shared.Rent(w * h); planes[level] = (output, w, h);
                try
                {
                    int index = level;
                    Rows(0, h, w, y =>
                    {
                        for (int x = 0; x < w; x++)
                        {
                            Vector4 sum = Vector4.Zero;
                            for (int v = 0; v < 2; v++) for (int u = 0; u < 2; u++)
                            {
                                int xx = Math.Min(x * 2 + u, sw - 1), yy = Math.Min(y * 2 + v, sh - 1);
                                if (index == 0)
                                {
                                    int p = yy * image.Stride + xx * 4, a = image.Pixels[p + 3];
                                    var color = new Vector4(linear[(a << 8) | image.Pixels[p]], linear[(a << 8) | image.Pixels[p + 1]], linear[(a << 8) | image.Pixels[p + 2]], a / 255f);
                                    float luminance = color.W == 0 ? 0 : (color.X * .2126f + color.Y * .7152f + color.Z * .0722f) / color.W;
                                    float gate = Math.Clamp((luminance - (float)settings.Threshold) / .1f, 0, 1); gate *= gate * (3 - 2 * gate);
                                    sum += color * gate;
                                }
                                else sum += planes[index - 1].Pixels[yy * sw + xx];
                            }
                            down[y * w + x] = sum * .25f;
                        }
                    });
                    Blur(down, horizontal, w, h, (float)settings.Radius / 8, false);
                    Blur(horizontal, output, w, h, (float)settings.Radius / 8, true);
                }
                finally { ArrayPool<Vector4>.Shared.Return(down); ArrayPool<Vector4>.Shared.Return(horizontal); }
            }
            Rows(y0, y1, x1 - x0, y =>
            {
                for (int x = x0; x < x1; x++)
                {
                    var glow = Vector4.Zero;
                    for (int level = 0; level < planes.Length; level++)
                    {
                        var plane = planes[level]; float scale = 1 << (level + 1);
                        glow += Sample(plane.Pixels, plane.Width, plane.Height, (x + .5f) / scale - .5f, (y + .5f) / scale - .5f) * BloomWeights[level];
                    }
                    glow *= (float)settings.Strength;
                    int p = y * image.Stride + x * 4, a = image.Pixels[p + 3]; float alpha = a / 255f;
                    float outputAlpha = Math.Clamp(alpha + glow.W * (1 - alpha), 0, 1);
                    var result = new Vector4(Encode(linear[(a << 8) | image.Pixels[p]] + glow.X, outputAlpha),
                        Encode(linear[(a << 8) | image.Pixels[p + 1]] + glow.Y, outputAlpha), Encode(linear[(a << 8) | image.Pixels[p + 2]] + glow.Z, outputAlpha), outputAlpha);
                    Write(image.Pixels, p, result * 255);
                }
            });
        }
        finally { foreach (var plane in planes) if (plane.Pixels is not null) ArrayPool<Vector4>.Shared.Return(plane.Pixels); }
    }

    private static float Encode(float color, float alpha)
    {
        float c = alpha == 0 ? 0 : Math.Clamp(color / alpha, 0, 1);
        return (c <= .0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - .055f) * alpha;
    }

    private static void Blur(Vector4[] input, Vector4[] output, int width, int height, float step, bool vertical) => Rows(0, height, width, y =>
    {
        for (int x = 0; x < width; x++)
        {
            Vector4 sum = input[y * width + x] * BlurWeights[0];
            for (int i = 1; i < BlurWeights.Length; i++)
            {
                float dx = vertical ? 0 : step * i, dy = vertical ? step * i : 0;
                sum += (Sample(input, width, height, x + dx, y + dy) + Sample(input, width, height, x - dx, y - dy)) * BlurWeights[i];
            }
            output[y * width + x] = sum;
        }
    });

    private static Vector4 Sample(Vector4[] pixels, int width, int height, float x, float y)
    {
        x = Math.Clamp(x, 0, width - 1); y = Math.Clamp(y, 0, height - 1); int x0 = (int)x, y0 = (int)y;
        int x1 = Math.Min(x0 + 1, width - 1), y1 = Math.Min(y0 + 1, height - 1);
        return Vector4.Lerp(Vector4.Lerp(pixels[y0 * width + x0], pixels[y0 * width + x1], x - x0),
            Vector4.Lerp(pixels[y1 * width + x0], pixels[y1 * width + x1], x - x0), y - y0);
    }

    private static Vector4 Sample(byte[] pixels, int width, int height, float x, float y)
    {
        x = Math.Clamp(x, 0, width - 1); y = Math.Clamp(y, 0, height - 1); int x0 = (int)x, y0 = (int)y;
        int x1 = Math.Min(x0 + 1, width - 1), y1 = Math.Min(y0 + 1, height - 1);
        return Vector4.Lerp(Vector4.Lerp(Pixel(x0, y0), Pixel(x1, y0), x - x0), Vector4.Lerp(Pixel(x0, y1), Pixel(x1, y1), x - x0), y - y0);
        Vector4 Pixel(int xx, int yy) { int p = (yy * width + xx) * 4; return new(pixels[p], pixels[p + 1], pixels[p + 2], pixels[p + 3]); }
    }

    private static void Write(byte[] pixels, int p, Vector4 value)
    {
        pixels[p + 3] = Byte(value.W); pixels[p] = Math.Min(Byte(value.X), pixels[p + 3]); pixels[p + 1] = Math.Min(Byte(value.Y), pixels[p + 3]); pixels[p + 2] = Math.Min(Byte(value.Z), pixels[p + 3]);
    }
    private static byte Byte(float value) => (byte)Math.Clamp((int)MathF.Floor(value + .5f), 0, 255);
    private static void Rows(int y0, int y1, int width, Action<int> row)
    { if ((long)(y1 - y0) * width >= 65_536) Parallel.For(y0, y1, AdjustmentEngine.ParallelPointOptions, row); else for (int y = y0; y < y1; y++) row(y); }
}
