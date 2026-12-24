namespace Compositor.Core;

public readonly record struct PuppetPinMotionIssue(int StartFrame, int EndFrame, int TriangleIndex, PointD SourceCenter, double AreaRatio);

/// <summary>
/// Linear blend skinning using libigl's precomputed bounded biharmonic weights.
/// Reference: Alec Jacobson et al., MPL-2.0, https://libigl.github.io/tutorial/#bounded-biharmonic-weights
/// The numerical binding stays in libigl; this evaluates saved 2D handle transforms natively.
/// </summary>
public static class PuppetPinDeformer
{
    public static PuppetPinKey Sample(PuppetPin pin, double frame)
    {
        var keys = pin.Keys;
        if (pin.Kind == "fixed" || keys.Count == 0) return new() { X = pin.X, Y = pin.Y };
        if (frame <= keys[0].Frame) return keys[0];
        if (frame >= keys[^1].Frame) return keys[^1];
        int low = 0, high = keys.Count - 1;
        while (high - low > 1) { int middle = (low + high) / 2; if (keys[middle].Frame <= frame) low = middle; else high = middle; }
        var a = keys[low]; var b = keys[high]; double t = (frame - a.Frame) / (b.Frame - a.Frame);
        t = a.Interpolation switch { "hold" => 0, "smooth" => t * t * (3 - 2 * t), _ => t };
        return new() { X = a.X + (b.X - a.X) * t, Y = a.Y + (b.Y - a.Y) * t,
            Rotation = a.Rotation + (b.Rotation - a.Rotation) * t, Scale = a.Scale + (b.Scale - a.Scale) * t };
    }

    public static PuppetPinKey[] SamplePose(PuppetPinAnimation animation,double frame)
    {
        var poses=animation.Pins.Select(pin=>Sample(pin,frame)).ToArray();
        PuppetSkeleton.Apply(animation,poses);return poses;
    }

    public static double[] Evaluate(MeshAnimationClip mesh, double seconds)
    {
        if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        var (first, next, mix) = FrameInterval(mesh, seconds);
        var vertices = AtFrame(mesh, first);
        if (mix > 1e-10)
        {
            var following = AtFrame(mesh, next);
            for (int c = 0; c < vertices.Length; c++) vertices[c] += (following[c] - vertices[c]) * mix;
        }
        return vertices;
    }

    // Use the same vertex and local-mesh interpolation as rasterization, including IK and loops.
    internal static PointD EvaluateVertex(MeshAnimationClip mesh, double seconds, int vertex)
    {
        var (first, next, mix) = FrameInterval(mesh, seconds);
        var start = DeformVertex(mesh, TransformsAt(mesh.PinAnimation!, first), vertex);
        if (mix <= 1e-10) return start;
        var end = DeformVertex(mesh, TransformsAt(mesh.PinAnimation!, next), vertex);
        return new(start.X + (end.X - start.X) * mix, start.Y + (end.Y - start.Y) * mix);
    }

    private static (int First, int Next, double Mix) FrameInterval(MeshAnimationClip mesh, double seconds)
    {
        var animation = mesh.PinAnimation ?? throw new ArgumentException("The mesh has no pin animation.");
        double frame = seconds * animation.FramesPerSecond;
        frame = animation.Loop ? (frame % animation.DurationFrames + animation.DurationFrames) % animation.DurationFrames : Math.Clamp(frame, 0, animation.DurationFrames - 1);
        int first = (int)frame;
        int next = animation.Loop ? (first + 1) % animation.DurationFrames : Math.Min(first + 1, animation.DurationFrames - 1);
        return (first, next, frame - first);
    }

    private readonly record struct PinTransform(double X, double Y, double Cos, double Sin);

    private static PinTransform[] TransformsAt(PuppetPinAnimation animation, int frame) =>
        SamplePose(animation, frame).Select(pose =>
        {
            double angle = pose.Rotation * Math.PI / 180;
            return new PinTransform(pose.X, pose.Y, Math.Cos(angle) * pose.Scale, Math.Sin(angle) * pose.Scale);
        }).ToArray();

    private static double[] AtFrame(MeshAnimationClip mesh, int frame)
    {
        var transforms = TransformsAt(mesh.PinAnimation!, frame);
        var vertices = new double[mesh.Vertices.Length];
        for (int vertex = 0; vertex < vertices.Length / 2; vertex++)
        {
            var point = DeformVertex(mesh, transforms, vertex);
            vertices[vertex * 2] = point.X;
            vertices[vertex * 2 + 1] = point.Y;
        }
        return vertices;
    }

    private static PointD DeformVertex(MeshAnimationClip mesh, PinTransform[] transforms, int vertex)
    {
        var animation = mesh.PinAnimation!;
        double x = mesh.Vertices[vertex * 2], y = mesh.Vertices[vertex * 2 + 1], dx = 0, dy = 0;
        for (int p = 0; p < animation.Pins.Count; p++)
        {
            double weight = animation.Weight(vertex, p);
            if (weight == 0) continue;
            var pin = animation.Pins[p]; var t = transforms[p];
            double rx = x - pin.X, ry = y - pin.Y;
            dx += weight * (t.X + rx * t.Cos - ry * t.Sin - x);
            dy += weight * (t.Y + rx * t.Sin + ry * t.Cos - y);
        }
        return new(x + dx, y + dy);
    }

    internal static PuppetPinMotionIssue? FirstMotionIssue(MeshAnimationClip mesh)
    {
        var animation = mesh.PinAnimation!;
        var first = AtFrame(mesh, 0);
        var issue = IntervalIssue(mesh, first, first, 0, 0);
        if (issue is not null) return issue;

        var previous = first;
        int lastKey = animation.Pins.Select(pin => pin.Keys.Count == 0 ? 0 : pin.Keys[^1].Frame).Max();
        for (int frame = 1; frame <= lastKey; frame++)
        {
            var current = AtFrame(mesh, frame);
            issue = IntervalIssue(mesh, previous, current, frame - 1, frame);
            if (issue is not null) return issue;
            previous = current;
        }
        return animation.Loop ? IntervalIssue(mesh, previous, first, animation.DurationFrames - 1, 0) : null;
    }

    private static PuppetPinMotionIssue? IntervalIssue(MeshAnimationClip mesh, double[] from, double[] to, int startFrame, int endFrame)
    {
        for (int face = 0; face < mesh.Triangles.Length; face += 3)
        {
            int i = mesh.Triangles[face] * 2, j = mesh.Triangles[face + 1] * 2, k = mesh.Triangles[face + 2] * 2;
            double rest = MeshAnimationClip.Cross(mesh.Vertices[j] - mesh.Vertices[i], mesh.Vertices[j + 1] - mesh.Vertices[i + 1], mesh.Vertices[k] - mesh.Vertices[i], mesh.Vertices[k + 1] - mesh.Vertices[i + 1]);
            double ex = from[j] - from[i], ey = from[j + 1] - from[i + 1], fx = from[k] - from[i], fy = from[k + 1] - from[i + 1];
            double dx = to[j] - to[i] - ex, dy = to[j + 1] - to[i + 1] - ey, ux = to[k] - to[i] - fx, uy = to[k + 1] - to[i + 1] - fy;
            double a = MeshAnimationClip.Cross(dx, dy, ux, uy) / rest, b = (MeshAnimationClip.Cross(dx, dy, fx, fy) + MeshAnimationClip.Cross(ex, ey, ux, uy)) / rest;
            double c = MeshAnimationClip.Cross(ex, ey, fx, fy) / rest, minimum = Math.Min(c, a + b + c), t = a > 0 ? -b / (2 * a) : -1;
            if (t is > 0 and < 1) minimum = Math.Min(minimum, (a * t + b) * t + c);
            if (!double.IsFinite(minimum) || minimum < .2)
            {
                var center = new PointD((mesh.Vertices[i] + (double)mesh.Vertices[j] + mesh.Vertices[k]) / 3,
                    (mesh.Vertices[i + 1] + (double)mesh.Vertices[j + 1] + mesh.Vertices[k + 1]) / 3);
                return new(startFrame, endFrame, face / 3, center, minimum);
            }
        }
        return null;
    }
}
