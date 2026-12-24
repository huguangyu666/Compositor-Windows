namespace Compositor.Core;

public sealed partial class EditorDocument
{
    // Reduce both axes together. Bound the deviation at each sampled timeline frame.
    public static int[] MotionKeyIndices(IReadOnlyList<(double X, double Y)> points, double tolerance)
    {
        if (points.Count is < 2 or > 300 || !double.IsFinite(tolerance) || tolerance is < 0 or > 20
            || points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) throw new ArgumentException("Invalid motion samples.");
        var keep = new SortedSet<int> { 0, points.Count - 1 };
        void Split(int start, int end)
        {
            double worst = tolerance * tolerance;
            int split = -1;
            for (int i = start + 1; i < end; i++)
            {
                double t = (double)(i - start) / (end - start);
                double dx = points[i].X - (points[start].X + (points[end].X - points[start].X) * t);
                double dy = points[i].Y - (points[start].Y + (points[end].Y - points[start].Y) * t);
                if (dx * dx + dy * dy > worst) { worst = dx * dx + dy * dy; split = i; }
            }
            if (split < 0) return;
            keep.Add(split);
            Split(start, split);
            Split(split, end);
        }
        Split(0, points.Count - 1);
        return [.. keep];
    }

    public bool ApplyMotionPath(Guid id, int start, IReadOnlyList<(double X, double Y)> points,
        double tolerance, bool replace)
    {
        if (Snapshot.Manifest.Timeline is not { } original || !CanEditLayer(id, LayerLocks.Position)
            || points.Count is < 2 or > 300 || points.Any(p => !ProjectTimeline.ValidValue(AnimationProperty.PositionX, p.X)
                || !ProjectTimeline.ValidValue(AnimationProperty.PositionY, p.Y))) return false;
        var timeline = original.Clone();
        var track = AnimationTrack(timeline, id);
        if (start < track.InFrame || start > track.OutFrame - points.Count) return false;
        int first = track.ContentOffsetFrames is { } offset ? start - track.InFrame + offset : start;
        if (first < 0 || first > ProjectTimeline.MaxFrames - points.Count) return false;
        var indices = MotionKeyIndices(points, tolerance);
        foreach (var keys in new[] { track.PositionX, track.PositionY })
        {
            if (keys.RemoveAll(k => k.Frame >= first && k.Frame < first + points.Count) > 0 && !replace) return false;
            foreach (int i in indices)
                keys.Add(new() { Frame = first + i, Value = keys == track.PositionX ? points[i].X : points[i].Y, Interpolation = "linear" });
            keys.Sort((a, b) => a.Frame.CompareTo(b.Frame));
        }
        return CommitTimeline(timeline, "AnimationKeyframe");
    }
}
