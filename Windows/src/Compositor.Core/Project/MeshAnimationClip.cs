using System.Buffers.Binary;
using System.Text.Json.Serialization;

namespace Compositor.Core;

/// <summary>Source-pixel triangle mesh and periodic float32 poses produced by an authoring backend.</summary>
public sealed class MeshAnimationClip
{
    public int Width { get; set; }
    public int Height { get; set; }
    public double CycleSeconds { get; set; } = 5;
    public float[] Vertices { get; set; } = [];
    public int[] Triangles { get; set; } = [];
    public int[] PinnedVertices { get; set; } = [];
    public int PoseCount { get; set; }
    /// <summary>Little-endian xy float32, pose-major. JSON stores this bounded asset as base64.</summary>
    public byte[] Poses { get; set; } = [];
    public PuppetRig? Puppet { get; set; }
    public PuppetPinAnimation? PinAnimation { get; set; }

    internal float Coordinate(int pose, int coordinate) =>
        BinaryPrimitives.ReadSingleLittleEndian(Poses.AsSpan((pose * Vertices.Length + coordinate) * 4, 4));

    public MeshAnimationClip Clone() => new() { Width = Width, Height = Height, CycleSeconds = CycleSeconds,
        Vertices = [.. Vertices], Triangles = [.. Triangles], PinnedVertices = [.. PinnedVertices], PoseCount = PoseCount, Poses = [.. Poses], Puppet = Puppet?.Clone(), PinAnimation = PinAnimation?.Clone() };

    [JsonIgnore]
    public bool IsValid => Validate(out _);

    public bool Validate(out PuppetPinMotionIssue? motionIssue)
    {
        motionIssue = null;
        if (Width is < 1 or > Limits.MaxSide || Height is < 1 or > Limits.MaxSide || (long)Width * Height > Limits.MaxSurfacePixels
            || !double.IsFinite(CycleSeconds) || (PinAnimation is null ? CycleSeconds is < .25 or > 60 : CycleSeconds is < (1d / 120) or > 600)
            || Vertices is null || Vertices.Length is < 6 or > 16_384 || Vertices.Length % 2 != 0
            || Triangles is null || Triangles.Length is < 3 or > 100_000 || Triangles.Length % 3 != 0
            || PoseCount is < 2 or > 32 || Poses is null || Poses.Length != (long)PoseCount * Vertices.Length * 4
            || PinnedVertices is null || PinnedVertices.Length > 8192 || PinnedVertices.Length == 0 && Puppet is null && PinAnimation is null
            || Puppet is not null && !Puppet.IsValidFor(Width, Height)) return false;
        int count = Vertices.Length / 2;
        if (Triangles.Any(index => index < 0 || index >= count) || PinnedVertices.Any(index => index < 0 || index >= count)
            || Vertices.Any(value => !float.IsFinite(value) || Math.Abs(value) > 1_000_000)) return false;
        for (int pose = 0; pose < PoseCount; pose++)
        {
            for (int c = 0; c < Vertices.Length; c++)
            {
                float value = Coordinate(pose, c);
                if (!float.IsFinite(value) || Math.Abs(value) > 1_000_000 || pose == 0 && Math.Abs(value - Vertices[c]) > .001) return false;
            }
            foreach (int pin in PinnedVertices)
                if (Math.Abs(Coordinate(pose, pin * 2) - Vertices[pin * 2]) > .05
                    || Math.Abs(Coordinate(pose, pin * 2 + 1) - Vertices[pin * 2 + 1]) > .05) return false;
            int next = (pose + 1) % PoseCount;
            for (int face = 0; face < Triangles.Length; face += 3)
            {
                int i = Triangles[face] * 2, j = Triangles[face + 1] * 2, k = Triangles[face + 2] * 2;
                double rest = Cross(Vertices[j] - Vertices[i], Vertices[j + 1] - Vertices[i + 1],
                    Vertices[k] - Vertices[i], Vertices[k + 1] - Vertices[i + 1]);
                if (Math.Abs(rest) < 1e-5) return false;
                double ex = Coordinate(pose, j) - Coordinate(pose, i), ey = Coordinate(pose, j + 1) - Coordinate(pose, i + 1);
                double fx = Coordinate(pose, k) - Coordinate(pose, i), fy = Coordinate(pose, k + 1) - Coordinate(pose, i + 1);
                double dx = Coordinate(next, j) - Coordinate(next, i) - ex, dy = Coordinate(next, j + 1) - Coordinate(next, i + 1) - ey;
                double ux = Coordinate(next, k) - Coordinate(next, i) - fx, uy = Coordinate(next, k + 1) - Coordinate(next, i + 1) - fy;
                double a = Cross(dx, dy, ux, uy) / rest, b = (Cross(dx, dy, fx, fy) + Cross(ex, ey, ux, uy)) / rest;
                double c = Cross(ex, ey, fx, fy) / rest;
                double minimum = Math.Min(c, a + b + c), t = a > 0 ? -b / (2 * a) : -1;
                if (t is > 0 and < 1) minimum = Math.Min(minimum, (a * t + b) * t + c);
                if (minimum < .2) return false;
            }
        }
        if (PinAnimation is null) return true;
        if (Puppet is not null || !PinAnimation.IsValidFor(this)) return false;
        motionIssue = PuppetPinDeformer.FirstMotionIssue(this);
        return motionIssue is null;
    }

    internal static double Cross(double ax, double ay, double bx, double by) => ax * by - ay * bx;
}
