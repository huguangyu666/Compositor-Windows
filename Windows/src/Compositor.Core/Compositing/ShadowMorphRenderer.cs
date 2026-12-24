using System.Numerics;

namespace Compositor.Core;

/// <summary>
/// Signed-Distance-Field (SDF) silhouette-to-silhouette morphing renderer.
/// Computes fast 2D chamfer SDFs inside the union document bounding box of source &amp; target layers
/// so silhouettes smoothly morph with razor-sharp feathered edges, zero double-exposure ghosting,
/// and optional solid ink/crimson tinting.
/// </summary>
internal static class ShadowMorphRenderer
{
    private const int MaxCachedPairs = 16;
    private static readonly object CacheLock = new();
    private static readonly Dictionary<CacheKey, MorphPair> Cache = [];
    private static readonly LinkedList<CacheKey> Lru = [];

    private readonly record struct CacheKey(Surface Src, Surface Tgt, double Sx, double Sy, double Sw, double Sh, double Tx, double Ty, double Tw, double Th, int MaxSide);

    private sealed record MorphPair(
        int Width,
        int Height,
        LayerTransform UnionPlacement,
        float[] SdfA,
        float[] SdfB,
        byte[] StraightRgbA,
        byte[] StraightRgbB);

    internal static (Surface Pixels, LayerTransform UnionPlacement) Render(
        Surface source,
        LayerTransform sourcePlacement,
        Surface target,
        LayerTransform targetPlacement,
        LayerShadowMorphSettings settings,
        int frame)
    {
        if (string.Equals(settings.Mode, "hard_cut", StringComparison.Ordinal))
        {
            bool useTarget = frame >= settings.StartFrame;
            var pickedSurf = useTarget ? target : source;
            var pickedPlace = TransformEdit.Copy(useTarget ? targetPlacement : sourcePlacement);
            if (!settings.SilhouetteOnly) return (pickedSurf, pickedPlace);
            return (TintSilhouette(pickedSurf, settings.Red, settings.Green, settings.Blue), pickedPlace);
        }

        double uRaw = settings.EndFrame <= settings.StartFrame ? 1.0 : Math.Clamp((frame - settings.StartFrame) / (double)(settings.EndFrame - settings.StartFrame), 0.0, 1.0);
        if (settings.HoldSteps > 1 && uRaw > 0.0 && uRaw < 1.0)
        {
            int span = Math.Max(1, settings.EndFrame - settings.StartFrame);
            int local = frame - settings.StartFrame;
            int stepped = (local / settings.HoldSteps) * settings.HoldSteps;
            uRaw = Math.Clamp(stepped / (double)span, 0.0, 1.0);
        }
        double u = settings.Interpolation switch
        {
            "smooth" => uRaw * uRaw * (3.0 - 2.0 * uRaw),
            "whip_in" => uRaw * uRaw,
            "whip_out" => 1.0 - (1.0 - uRaw) * (1.0 - uRaw),
            _ => uRaw,
        };

        var pair = GetOrBuildPair(source, sourcePlacement, target, targetPlacement);
        int w = pair.Width, h = pair.Height;
        var outSurf = new Surface(w, h);
        float feather = Math.Max(0.5f, (float)settings.Feather);
        float uf = (float)u;
        float invU = 1f - uf;

        if (settings.SilhouetteOnly)
        {
            byte r = (byte)Math.Clamp(Math.Round(settings.Red * 255.0), 0, 255);
            byte g = (byte)Math.Clamp(Math.Round(settings.Green * 255.0), 0, 255);
            byte b = (byte)Math.Clamp(Math.Round(settings.Blue * 255.0), 0, 255);
            for (int i = 0; i < w * h; i++)
            {
                float d = invU * pair.SdfA[i] + uf * pair.SdfB[i];
                float af = Math.Clamp(0.5f + d / feather, 0f, 1f);
                byte a = (byte)Math.Clamp((int)MathF.Floor(af * 255f + 0.5f), 0, 255);
                if (a == 0) continue;
                int p = i * 4;
                outSurf.Pixels[p] = (byte)Math.Min((int)a, (r * a + 127) / 255);
                outSurf.Pixels[p + 1] = (byte)Math.Min((int)a, (g * a + 127) / 255);
                outSurf.Pixels[p + 2] = (byte)Math.Min((int)a, (b * a + 127) / 255);
                outSurf.Pixels[p + 3] = a;
            }
        }
        else
        {
            for (int i = 0; i < w * h; i++)
            {
                float d = invU * pair.SdfA[i] + uf * pair.SdfB[i];
                float af = Math.Clamp(0.5f + d / feather, 0f, 1f);
                byte a = (byte)Math.Clamp((int)MathF.Floor(af * 255f + 0.5f), 0, 255);
                if (a == 0) continue;
                int p = i * 4;
                int q = i * 3;
                float r = pair.StraightRgbA[q] * invU + pair.StraightRgbB[q] * uf;
                float g = pair.StraightRgbA[q + 1] * invU + pair.StraightRgbB[q + 1] * uf;
                float b = pair.StraightRgbA[q + 2] * invU + pair.StraightRgbB[q + 2] * uf;
                outSurf.Pixels[p] = (byte)Math.Clamp((int)MathF.Floor(r * af + 0.5f), 0, a);
                outSurf.Pixels[p + 1] = (byte)Math.Clamp((int)MathF.Floor(g * af + 0.5f), 0, a);
                outSurf.Pixels[p + 2] = (byte)Math.Clamp((int)MathF.Floor(b * af + 0.5f), 0, a);
                outSurf.Pixels[p + 3] = a;
            }
        }
        return (outSurf, pair.UnionPlacement);
    }

    private static Surface TintSilhouette(Surface src, double red, double green, double blue)
    {
        var outSurf = new Surface(src.Width, src.Height);
        byte r = (byte)Math.Clamp(Math.Round(red * 255.0), 0, 255);
        byte g = (byte)Math.Clamp(Math.Round(green * 255.0), 0, 255);
        byte b = (byte)Math.Clamp(Math.Round(blue * 255.0), 0, 255);
        for (int i = 0; i < src.Pixels.Length; i += 4)
        {
            byte a = src.Pixels[i + 3];
            if (a == 0) continue;
            outSurf.Pixels[i] = (byte)Math.Min((int)a, (r * a + 127) / 255);
            outSurf.Pixels[i + 1] = (byte)Math.Min((int)a, (g * a + 127) / 255);
            outSurf.Pixels[i + 2] = (byte)Math.Min((int)a, (b * a + 127) / 255);
            outSurf.Pixels[i + 3] = a;
        }
        return outSurf;
    }

    private static MorphPair GetOrBuildPair(Surface src, LayerTransform sp, Surface tgt, LayerTransform tp)
    {
        const int maxGridSide = 768;
        var key = new CacheKey(src, tgt, sp.Origin.X, sp.Origin.Y, sp.Size.Width, sp.Size.Height,
            tp.Origin.X, tp.Origin.Y, tp.Size.Width, tp.Size.Height, maxGridSide);
        lock (CacheLock)
        {
            if (Cache.TryGetValue(key, out var hit)) return hit;
        }

        const double pad = 16.0;
        double minX = Math.Min(sp.Origin.X, tp.Origin.X) - pad;
        double minY = Math.Min(sp.Origin.Y, tp.Origin.Y) - pad;
        double maxX = Math.Max(sp.Origin.X + sp.Size.Width, tp.Origin.X + tp.Size.Width) + pad;
        double maxY = Math.Max(sp.Origin.Y + sp.Size.Height, tp.Origin.Y + tp.Size.Height) + pad;
        double uw = Math.Max(2.0, maxX - minX), uh = Math.Max(2.0, maxY - minY);
        double scale = Math.Min(1.0, maxGridSide / Math.Max(uw, uh));
        int gw = Math.Max(8, (int)Math.Ceiling(uw * scale));
        int gh = Math.Max(8, (int)Math.Ceiling(uh * scale));

        var unionPlacement = new LayerTransform { Origin = new(minX, minY), Size = new(uw, uh) };
        var (alphaA, rgbA) = ResampleToUnion(src, sp, minX, minY, uw, uh, gw, gh);
        var (alphaB, rgbB) = ResampleToUnion(tgt, tp, minX, minY, uw, uh, gw, gh);
        var sdfA = ComputeSdf(alphaA, gw, gh);
        var sdfB = ComputeSdf(alphaB, gw, gh);
        var built = new MorphPair(gw, gh, unionPlacement, sdfA, sdfB, rgbA, rgbB);

        lock (CacheLock)
        {
            if (!Cache.ContainsKey(key))
            {
                Cache[key] = built;
                Lru.AddFirst(key);
                while (Lru.Count > MaxCachedPairs && Lru.Last is { } last)
                {
                    Cache.Remove(last.Value);
                    Lru.RemoveLast();
                }
            }
        }
        return built;
    }

    private static (byte[] Alpha, byte[] StraightRgb) ResampleToUnion(
        Surface surf, LayerTransform p, double minX, double minY, double uw, double uh, int gw, int gh)
    {
        var alpha = new byte[gw * gh];
        var straightRgb = new byte[gw * gh * 3];
        double invW = 1.0 / Math.Max(1e-6, p.Size.Width), invH = 1.0 / Math.Max(1e-6, p.Size.Height);
        for (int y = 0; y < gh; y++)
        {
            double docY = minY + (y + 0.5) / gh * uh;
            double v = (docY - p.Origin.Y) * invH;
            if (p.FlipY) v = 1.0 - v;
            float sy = (float)(v * surf.Height - 0.5);
            if (sy < -0.5f || sy > surf.Height - 0.5f) continue;
            for (int x = 0; x < gw; x++)
            {
                double docX = minX + (x + 0.5) / gw * uw;
                double u = (docX - p.Origin.X) * invW;
                if (p.FlipX) u = 1.0 - u;
                float sx = (float)(u * surf.Width - 0.5);
                if (sx < -0.5f || sx > surf.Width - 0.5f) continue;

                float fx = Math.Clamp(sx, 0f, surf.Width - 1f), fy = Math.Clamp(sy, 0f, surf.Height - 1f);
                int x0 = (int)fx, y0 = (int)fy;
                int x1 = Math.Min(x0 + 1, surf.Width - 1), y1 = Math.Min(y0 + 1, surf.Height - 1);
                float tx = fx - x0, ty = fy - y0;
                Vector4 c00 = ReadPixel(surf, x0, y0), c10 = ReadPixel(surf, x1, y0);
                Vector4 c01 = ReadPixel(surf, x0, y1), c11 = ReadPixel(surf, x1, y1);
                Vector4 c = Vector4.Lerp(Vector4.Lerp(c00, c10, tx), Vector4.Lerp(c01, c11, tx), ty);
                int idx = y * gw + x;
                alpha[idx] = (byte)Math.Clamp((int)MathF.Floor(c.W + 0.5f), 0, 255);
                if (c.W > 1f)
                {
                    float invA = 255f / c.W;
                    int q = idx * 3;
                    straightRgb[q] = (byte)Math.Clamp((int)MathF.Floor(c.X * invA + 0.5f), 0, 255);
                    straightRgb[q + 1] = (byte)Math.Clamp((int)MathF.Floor(c.Y * invA + 0.5f), 0, 255);
                    straightRgb[q + 2] = (byte)Math.Clamp((int)MathF.Floor(c.Z * invA + 0.5f), 0, 255);
                }
            }
        }
        return (alpha, straightRgb);

        static Vector4 ReadPixel(Surface s, int x, int y)
        {
            int p = y * s.Stride + x * 4;
            return new(s.Pixels[p], s.Pixels[p + 1], s.Pixels[p + 2], s.Pixels[p + 3]);
        }
    }

    private static float[] ComputeSdf(byte[] alpha, int w, int h)
    {
        const float Inf = 1e6f;
        const float Diag = 1.4142135f;
        int n = w * h;
        var distToOut = new float[n];
        var distToIn = new float[n];
        for (int i = 0; i < n; i++)
        {
            bool inside = alpha[i] >= 128;
            distToOut[i] = inside ? Inf : 0f;
            distToIn[i] = inside ? 0f : Inf;
        }
        ChamferPass(distToOut, w, h, Diag);
        ChamferPass(distToIn, w, h, Diag);
        var sdf = new float[n];
        for (int i = 0; i < n; i++) sdf[i] = distToOut[i] - distToIn[i];
        return sdf;

        static void ChamferPass(float[] d, int w, int h, float diag)
        {
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    float v = d[row + x];
                    if (x > 0) v = MathF.Min(v, d[row + x - 1] + 1f);
                    if (y > 0)
                    {
                        int prev = (y - 1) * w;
                        v = MathF.Min(v, d[prev + x] + 1f);
                        if (x > 0) v = MathF.Min(v, d[prev + x - 1] + diag);
                        if (x + 1 < w) v = MathF.Min(v, d[prev + x + 1] + diag);
                    }
                    d[row + x] = v;
                }
            }
            for (int y = h - 1; y >= 0; y--)
            {
                int row = y * w;
                for (int x = w - 1; x >= 0; x--)
                {
                    float v = d[row + x];
                    if (x + 1 < w) v = MathF.Min(v, d[row + x + 1] + 1f);
                    if (y + 1 < h)
                    {
                        int next = (y + 1) * w;
                        v = MathF.Min(v, d[next + x] + 1f);
                        if (x > 0) v = MathF.Min(v, d[next + x - 1] + diag);
                        if (x + 1 < w) v = MathF.Min(v, d[next + x + 1] + diag);
                    }
                    d[row + x] = v;
                }
            }
        }
    }
}
