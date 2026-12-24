using System.Numerics;

namespace Compositor.Core;

public static partial class AnimationEvaluator
{
    // Work in unpadded artwork coordinates, before rasterizing the posed mesh.
    internal static PointD? PoseAnchor(LayerAnimationTrack? track, PointD anchor, double frame, int fps, bool validateOnly = false)
    {
        if (track?.Mesh is not { } mesh) return anchor;
        var xy = mesh.Vertices;
        double x = anchor.X*(mesh.Width-1), y = anchor.Y*(mesh.Height-1);
        for (int i = 0; i < mesh.Triangles.Length; i += 3)
        {
            int a = mesh.Triangles[i]*2, b = mesh.Triangles[i+1]*2, c = mesh.Triangles[i+2]*2;
            double ax = xy[a], ay = xy[a+1], bx = xy[b]-ax, by = xy[b+1]-ay;
            double cx = xy[c]-ax, cy = xy[c+1]-ay, det = bx*cy-by*cx;
            if (Math.Abs(det) < 1e-12) continue;
            double v = ((x-ax)*cy-(y-ay)*cx)/det, w = (bx*(y-ay)-by*(x-ax))/det, u = 1-v-w;
            if (Math.Min(u, Math.Min(v, w)) < -1e-6) continue;
            if (validateOnly) return anchor;
            var pose = MeshAnimationRenderer.Pose(mesh, (frame-track.InFrame)/fps/mesh.CycleSeconds, out _);
            double At(int k) => u*pose[a+k]+v*pose[b+k]+w*pose[c+k]+.5;
            return new(At(0)/mesh.Width, At(1)/mesh.Height);
        }
        return null;
    }

    internal static void Constrain(ProjectLayerRecord child, LayerAnimationTrack track, double frame, int fps,
        IReadOnlyDictionary<Guid, ProjectLayerRecord> layers, IReadOnlyDictionary<Guid, LayerAnimationTrack> tracks,
        int width, int height, int depth = 0)
    {
        if (track.Constraint is not { } link) return;
        if (depth > 16) throw new ArgumentException("Constraint chain exceeds 16 layers.");
        LayerAnimationTrack? parentTrack = null;
        LayerTransform? parent = null;
        double time = frame;
        if (link.TargetLayerId is { } id)
        {
            var source = layers[id];
            parent = source.Transform;
            if (tracks.TryGetValue(id, out parentTrack))
            {
                time = Math.Clamp(frame, parentTrack.InFrame, parentTrack.OutFrame-1);
                double key = parentTrack.ContentOffsetFrames is int offset ? time-parentTrack.InFrame+offset : time;
                var placed = PlaceLayer(source, parentTrack, key, time, fps);
                Constrain(placed, parentTrack, time, fps, layers, tracks, width, height, depth+1);
                parent = placed.Transform;
            }
        }
        static Complex Vector(PointD p) => new(p.X, p.Y);
        static PointD Point(Complex p) => new(p.Real, p.Imaginary);
        Complex Location(LayerTransform transform, LayerAnimationTrack? t, PointD p, double at) =>
            Vector(ArtworkPoint(transform, PoseAnchor(t, p, at, fps)
                ?? throw new ArgumentException("Constraint anchor outside mesh. Choose a point inside the artwork.")));
        Complex Target(PointD p) => parent == null ? new(p.X*width, p.Y*height) : Location(parent, parentTrack, p, time);
        var transform = child.Transform;
        var from = Location(transform, track, link.Anchor, frame);
        var to = Target(link.TargetAnchor);
        var factor = Complex.One;
        if (link.SecondAnchor is { } b && link.SecondTargetAnchor is { } d)
        {
            var local = Location(transform, track, b, frame)-from;
            var desired = Target(d)-to;
            // Coincident posed points have no direction. Keep the first point attached.
            if (local.Magnitude > 1e-6 && desired.Magnitude > 1e-6)
                factor = desired/local;
        }
        double scale = Math.Clamp(factor.Magnitude,
            1/Math.Min(transform.Size.Width, transform.Size.Height),
            300000/Math.Max(transform.Size.Width, transform.Size.Height));
        factor = Complex.FromPolarCoordinates(scale, factor.Phase);
        void Apply(LayerTransform placement)
        {
            var center = Point(to+(Vector(placement.Center)-from)*factor);
            placement.Size = new(placement.Size.Width*scale, placement.Size.Height*scale);
            placement.Origin = new(center.X-placement.Size.Width/2, center.Y-placement.Size.Height/2);
            placement.Rotation += factor.Phase*180/Math.PI;
        }
        Apply(transform);
        if (child.MaskPlacement is { } mask && child.MaskLinked != false) Apply(mask);
    }
}
