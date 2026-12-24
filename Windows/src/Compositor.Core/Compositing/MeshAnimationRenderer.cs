namespace Compositor.Core;

/// <summary>
/// Inverse affine texture sampling on one continuous mesh; uses the same premultiplied
/// bilinear convention as DistortWarp. ARAP/SLIM poses come from libigl, not this rasterizer.
/// </summary>
public static class MeshAnimationRenderer
{
    public readonly record struct PlacedFrame(Surface Pixels,int Left,int Top);

    public static Surface Render(Surface source, MeshAnimationClip clip, double phase, CancellationToken cancellation = default)
    {
        if (!double.IsFinite(phase)) throw new ArgumentOutOfRangeException(nameof(phase));
        var vertices=Pose(clip,phase,out bool rest);if(rest)return source;
        double sx = (double)source.Width / clip.Width, sy = (double)source.Height / clip.Height;
        for(int c=0;c<vertices.Length;c++)vertices[c]*=c%2==0?sx:sy;
        var output = new Surface(source.Width, source.Height);
        Rasterize(source, clip, vertices, output, sx, sy, cancellation);
        return output;
    }

    /// <summary>Retains overflowing posed pixels and returns their offset in the original source grid.</summary>
    public static PlacedFrame RenderPlaced(Surface source,MeshAnimationClip clip,double phase,CancellationToken cancellation=default)
    {
        if(!double.IsFinite(phase))throw new ArgumentOutOfRangeException(nameof(phase));
        cancellation.ThrowIfCancellationRequested();var vertices=Pose(clip,phase,out bool rest);
        if(rest)return new(source,0,0);
        double sx=(double)source.Width/clip.Width,sy=(double)source.Height/clip.Height;
        int left=0,top=0,right=source.Width,bottom=source.Height;
        for(int c=0;c<vertices.Length;c+=2)
        {
            double x=vertices[c]*=sx,y=vertices[c+1]*=sy;
            left=Math.Min(left,(int)Math.Floor(x));top=Math.Min(top,(int)Math.Floor(y));
            right=Math.Max(right,(int)Math.Ceiling(x)+1);bottom=Math.Max(bottom,(int)Math.Ceiling(y)+1);
        }
        var output=new Surface(right-left,bottom-top);
        if(left!=0||top!=0)for(int c=0;c<vertices.Length;c+=2){vertices[c]-=left;vertices[c+1]-=top;}
        Rasterize(source,clip,vertices,output,sx,sy,cancellation);return new(output,left,top);
    }

    /// <summary>Samples the original texture into a bounded preview. Origin and size place
    /// the whole clip rectangle in output pixels, independently of the source resolution.
    /// A null clip displays unbound source artwork with the same pixel centers.</summary>
    public static Surface RenderViewport(Surface source, MeshAnimationClip? clip, double phase,
        int width, int height, PointD origin, SizeD size, CancellationToken cancellation = default)
    {
        if (!double.IsFinite(phase)) throw new ArgumentOutOfRangeException(nameof(phase));
        if (!double.IsFinite(origin.X) || !double.IsFinite(origin.Y)) throw new ArgumentOutOfRangeException(nameof(origin));
        if (!double.IsFinite(size.Width) || !double.IsFinite(size.Height) || size.Width <= 0 || size.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(size));
        cancellation.ThrowIfCancellationRequested();
        var output = new Surface(width, height);
        if (clip is null) { DrawSourceViewport(source, output, origin, size, cancellation); return output; }
        var vertices=Pose(clip,phase,out bool rest);
        if (rest)
        {
            DrawSourceViewport(source, output, origin, size, cancellation);
            return output;
        }
        for (int c = 0; c < vertices.Length; c += 2)
        { vertices[c] = origin.X + vertices[c] * size.Width / clip.Width; vertices[c + 1] = origin.Y + vertices[c + 1] * size.Height / clip.Height; }
        Rasterize(source, clip, vertices, output, (double)source.Width / clip.Width, (double)source.Height / clip.Height, cancellation);
        return output;
    }

    internal static double[] Pose(MeshAnimationClip clip,double phase,out bool rest)
    {
        double[] vertices;
        if (clip.PinAnimation is not null)
        {
            vertices = PuppetPinDeformer.Evaluate(clip, phase * clip.CycleSeconds); rest = true;
            for (int c = 0; c < vertices.Length; c++) rest &= Math.Abs(vertices[c] - clip.Vertices[c]) < 1e-10;
        }
        else
        {
            phase -= Math.Floor(phase); rest = phase < 1e-12;
            double cursor = phase * clip.PoseCount; int first = (int)cursor, second = (first + 1) % clip.PoseCount; double mix = cursor - first;
            vertices = new double[clip.Vertices.Length];
            for (int c = 0; c < vertices.Length; c++) vertices[c] = clip.Coordinate(first, c) * (1 - mix) + clip.Coordinate(second, c) * mix;
        }
        return vertices;
    }

    private static void DrawSourceViewport(Surface source, Surface output, PointD origin, SizeD size, CancellationToken cancellation)
    {
        double stepX = source.Width / size.Width, stepY = source.Height / size.Height;
        for (int y = 0; y < output.Height; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            double py = (y - origin.Y) * stepY;
            if (py < -.001 || py > source.Height - 1 + .001) continue;
            for (int x = 0; x < output.Width; x++) Sample(source, output, x, y, (x - origin.X) * stepX, py);
        }
    }

    private static void Rasterize(Surface source, MeshAnimationClip clip, double[] vertices, Surface output,
        double sx, double sy, CancellationToken cancellation)
    {
        for (int face = 0; face < clip.Triangles.Length; face += 3)
        {
            cancellation.ThrowIfCancellationRequested();
            int i = clip.Triangles[face] * 2, j = clip.Triangles[face + 1] * 2, k = clip.Triangles[face + 2] * 2;
            double ax = vertices[i], ay = vertices[i + 1], bx = vertices[j], by = vertices[j + 1], cx = vertices[k], cy = vertices[k + 1];
            double determinant = MeshAnimationClip.Cross(bx - ax, by - ay, cx - ax, cy - ay);
            if (Math.Abs(determinant) < 1e-10) continue;
            int left = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx))));
            int top = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy))));
            int right = Math.Min(output.Width - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
            int bottom = Math.Min(output.Height - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
            for (int y = top; y <= bottom; y++) for (int x = left; x <= right; x++)
            {
                double u = MeshAnimationClip.Cross(x - ax, y - ay, cx - ax, cy - ay) / determinant;
                double v = MeshAnimationClip.Cross(bx - ax, by - ay, x - ax, y - ay) / determinant;
                if (u < -1e-8 || v < -1e-8 || u + v > 1 + 1e-8) continue;
                double px = (clip.Vertices[i] + u * (clip.Vertices[j] - clip.Vertices[i]) + v * (clip.Vertices[k] - clip.Vertices[i])) * sx;
                double py = (clip.Vertices[i + 1] + u * (clip.Vertices[j + 1] - clip.Vertices[i + 1]) + v * (clip.Vertices[k + 1] - clip.Vertices[i + 1])) * sy;
                Sample(source, output, x, y, px, py);
            }
        }
    }

    private static void Sample(Surface source, Surface target, int x, int y, double px, double py)
    {
        if (px < -.001 || py < -.001 || px > source.Width - 1 + .001 || py > source.Height - 1 + .001) return;
        px = Math.Clamp(px, 0, source.Width - 1); py = Math.Clamp(py, 0, source.Height - 1);
        int x0 = (int)px, y0 = (int)py, x1 = Math.Min(x0 + 1, source.Width - 1), y1 = Math.Min(y0 + 1, source.Height - 1);
        double fx = px - x0, fy = py - y0;
        int a = y0 * source.Stride + x0 * 4, b = y0 * source.Stride + x1 * 4;
        int c = y1 * source.Stride + x0 * 4, d = y1 * source.Stride + x1 * 4, p = y * target.Stride + x * 4;
        for (int channel = 0; channel < 4; channel++)
        {
            double upper = source.Pixels[a + channel] * (1 - fx) + source.Pixels[b + channel] * fx;
            double lower = source.Pixels[c + channel] * (1 - fx) + source.Pixels[d + channel] * fx;
            target.Pixels[p + channel] = (byte)Math.Clamp(Math.Round(upper * (1 - fy) + lower * fy), 0, 255);
        }
    }
}
