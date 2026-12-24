namespace Compositor.Core;

/// <summary>A read-only projection of native layers and tracks on one document clock.</summary>
public static class MotionScene
{
    public sealed record Link(Guid Child, PointD Anchor, Guid Target, PointD TargetAnchor, double Tolerance = 2);
    public sealed record Probe(Guid LayerId, PointD Anchor);
    public sealed record Sample(int Frame, int Probe, PointD? Position);
    public sealed record Finding(string Code, int Frame, Guid LayerId, Guid? Other, double Value, int LastFrame);
    public sealed record Node(Guid LayerId, string Name, Guid? ParentId, int Order, string Backend,
        int InFrame, int OutFrame, LayerTransform Transform, Guid? MaskSourceId, bool HasMask,
        PuppetPinAttachment? Attachment, Guid? AssetId, string[] Channels, int FixedVertices, int Poses,
        int ContentOffset, double? CycleSeconds, bool Visible, double Opacity, MediaClip? Media,
        string? ImageFile, bool HasTimelineTrack, LayerConstraint? Constraint);
    public sealed record Report(int Width, int Height, int Fps, int DurationFrames, int Start, int End,
        Node[] Tracks, List<Finding> Findings, int Omitted, string[] Limitations, List<Sample>? Samples);

    public static Node[] Describe(ProjectSnapshot source)
    {
        var manifest = source.Manifest;
        var layers = manifest.Layers.ToDictionary(l => l.Id);
        var tracks = manifest.Timeline?.Tracks.ToDictionary(t => t.LayerId) ?? [];
        var order = DrawOrder.Resolve(manifest.Layers);
        return order.Order.Select((id, z) =>
        {
            var layer = layers[id];
            var t = tracks.GetValueOrDefault(id);
            var backend = t?.Mesh switch
            {
                { PinAnimation: not null } => "puppetPins",
                { Puppet: not null } => "puppet",
                not null => "mesh",
                _ when t?.Media is { } clip => clip.AudioOnly ||
                    manifest.Media?.FirstOrDefault(a => a.Id == clip.AssetId)?.HasVideo != true ? "audio" : "video",
                _ when source.Images.GetValueOrDefault(id)?.Python is not null => "python",
                _ when layer.IsGroupOrFalse => "group",
                _ when layer.Adjustment is not null => "adjustment",
                _ when layer.WebScene is not null => "web",
                _ when layer.Text is not null => "text",
                _ when layer.Shape is not null => "shape",
                _ => "raster"
            };
            var channels = Enum.GetValues<AnimationProperty>().Where(p => t?.Keys(p).Count > 0)
                .Select(p => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(p.ToString())).ToArray();
            return new Node(id, layer.Name, layer.ParentId, z, backend, t?.InFrame ?? 0,
                t?.OutFrame ?? manifest.Timeline?.DurationFrames ?? 1, TransformEdit.Copy(layer.Transform),
                layer.MaskSourceId, layer.MaskFile is not null && layer.MaskEnabled != false, t?.PinAttachment,
                t?.Media?.AssetId, channels, t?.Mesh?.PinnedVertices.Length ?? 0, t?.Mesh?.PoseCount ?? 0,
                t?.ContentOffsetFrames ?? t?.InFrame ?? 0, t?.Mesh?.CycleSeconds,
                order.Visible.Contains(id), EffectiveOpacity.Resolve(id, layers), t?.Media, layer.ImageFile, t != null, t?.Constraint);
        }).ToArray();
    }

    private static PointD World(LayerTransform t, PointD p) =>
        t.Point(new(t.FlipX ? 1-p.X : p.X, t.FlipY ? 1-p.Y : p.Y));

    private static double Distance(PointD a, PointD b) => double.Hypot(a.X-b.X, a.Y-b.Y);

    // Track artwork geometry independently of changes in the renderer's padded mesh bounds.
    private static PointD[] Landmarks(ProjectLayerRecord layer, LayerAnimationTrack? track,
        ProjectLayerRecord original, int frame, int fps, IReadOnlyDictionary<Guid, ProjectLayerRecord> originals,
        IReadOnlyDictionary<Guid, LayerAnimationTrack> tracks, int width, int height)
    {
        if (track?.Mesh is not { } mesh)
            return [layer.Transform.Center, World(layer.Transform, new(0, 0)), World(layer.Transform, new(1, 0))];
        var time = track.ContentOffsetFrames is int offset ? frame-track.InFrame+offset : frame;
        var placed = AnimationEvaluator.PlaceLayer(original, track, time, frame, fps);
        AnimationEvaluator.Constrain(placed, track, frame, fps, originals, tracks, width, height);
        var basis = placed.Transform;
        var pose = MeshAnimationRenderer.Pose(mesh, (frame-track.InFrame)/(double)fps/mesh.CycleSeconds, out _);
        var points = new PointD[pose.Length/2];
        for (int i = 0; i < points.Length; i++)
            points[i] = World(basis, new((pose[2*i]+.5)/mesh.Width, (pose[2*i+1]+.5)/mesh.Height));
        return points;
    }

    public static string InspectJson(ProjectSnapshot source, System.Text.Json.Nodes.JsonObject args,
        CancellationToken token = default, Func<int, ProjectSnapshot>? evaluate = null)
    {
        int start = args["start"]?.GetValue<int>() ?? 0;
        int end = args["end"]?.GetValue<int>() ?? Math.Min(start+1, source.Manifest.Timeline?.DurationFrames ?? 1);
        var links = args["links"] is { } list
            ? System.Text.Json.JsonSerializer.Deserialize<Link[]>(list.ToJsonString(), ManifestJson.CompactOptions) : null;
        if (args["links"] is System.Text.Json.Nodes.JsonArray pairs && pairs.Any(item =>
            item?["anchor"] is null || item?["targetAnchor"] is null))
            throw new ArgumentException("Both normalized anchors are required.");
        if (links is { Length: > 64 } || links?.Any(link => link is null) == true)
            throw new ArgumentException("Supply at most 64 anchor pairs.");
        var probes = args["probes"] is { } requested
            ? System.Text.Json.JsonSerializer.Deserialize<Probe[]>(requested.ToJsonString(), ManifestJson.CompactOptions) : null;
        if (args["probes"] is System.Text.Json.Nodes.JsonArray items && items.Any(item => item?["anchor"] == null))
            throw new ArgumentException("Each probe requires a normalized anchor.");
        var result = Inspect(source, start, end, args["jumpPixels"]?.GetValue<double>(), links, token, evaluate, probes);
        return System.Text.Json.JsonSerializer.Serialize(result, ManifestJson.CompactOptions);
    }

    public static Report Inspect(ProjectSnapshot source, int start, int end, double? jumpPixels = null,
        IReadOnlyList<Link>? links = null, CancellationToken token = default, Func<int, ProjectSnapshot>? evaluate = null,
        IReadOnlyList<Probe>? probes = null)
    {
        var m = source.Manifest;
        int duration = m.Timeline?.DurationFrames ?? 1, fps = m.Timeline?.FramesPerSecond ?? 24;
        if (start < 0 || start >= end || end > duration || end-start > 120)
            throw new ArgumentException("Use a nonempty [start,end) range of at most 120 frames within the timeline.");
        double limit = jumpPixels ?? Math.Max(8, double.Hypot(m.Width, m.Height)*.08);
        if (!double.IsFinite(limit) || limit <= 0) throw new ArgumentException("jumpPixels must be positive.");
        var nodes = Describe(source);
        var original = m.Layers.ToDictionary(l => l.Id);
        var tracks = m.Timeline?.Tracks.ToDictionary(t => t.LayerId) ?? [];
        static bool Unit(PointD p) => p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1;
        foreach (var link in links ?? [])
            if (link.Child == link.Target || !original.ContainsKey(link.Child) || !original.ContainsKey(link.Target)
                || !Unit(link.Anchor) || !Unit(link.TargetAnchor) || !double.IsFinite(link.Tolerance) || link.Tolerance < 0)
                throw new ArgumentException("Invalid anchor pair, layer ID or tolerance.");
        if (probes is { Count: > 16 } || probes?.Any(p => p == null || !original.ContainsKey(p.LayerId) || !Unit(p.Anchor)) == true)
            throw new ArgumentException("Use up to 16 probes with valid layerID and normalized anchor.");
        List<Sample>? samples = probes == null ? null : [];
        var findings = new List<Finding>();
        var latest = new Dictionary<(string, Guid, Guid?), int>();
        int omitted = 0;
        var notes = new HashSet<string> { "Sampled alpha coverage, not blend or effect output." };
        if (nodes.Any(n => n.Backend == "web")) notes.Add("Web coverage uses the available poster.");
        if (evaluate == null && nodes.Any(n => n.Backend == "video")) notes.Add("Video coverage uses the available poster.");
        if (nodes.Any(n => n.MaskSourceId != null)) notes.Add("Clipping references may affect coverage estimates.");
        var previous = new Dictionary<Guid, PointD[]>();
        var prior = new Dictionary<Guid, PointD[]>();
        for (int frame = start; frame < end; frame++)
        {
            token.ThrowIfCancellationRequested();
            var state = evaluate?.Invoke(frame) ?? AnimationEvaluator.Evaluate(source, frame);
            var byId = state.Manifest.Layers.ToDictionary(l => l.Id);
            var order = DrawOrder.Resolve(state.Manifest.Layers);
            var now = new Dictionary<Guid, PointD[]>();
            void Flag(string code, Guid id, Guid? other = null, double value = 0)
            {
                var key = (code, id, other);
                if (latest.TryGetValue(key, out int index) && findings[index].LastFrame == frame-1)
                {
                    var old = findings[index];
                    findings[index] = old with { LastFrame = frame, Value = Math.Max(old.Value, Math.Round(value, 3)) };
                }
                else if (findings.Count < 512)
                {
                    latest[key] = findings.Count;
                    findings.Add(new(code, frame, id, other, Math.Round(value, 3), frame));
                }
                else omitted++;
            }
            bool Active(Guid id) => order.Visible.Contains(id) && EffectiveOpacity.Resolve(id, byId) > 0;
            PointD[] Geometry(Guid id)
            {
                if (!now.TryGetValue(id, out var points))
                    now[id] = points = Landmarks(byId[id], tracks.GetValueOrDefault(id), original[id], frame, fps, original, tracks, m.Width, m.Height);
                return points;
            }

            PointD? Anchor(Guid id, PointD unit)
            {
                if (tracks.GetValueOrDefault(id)?.Mesh is not { } mesh)
                    return World(byId[id].Transform, unit);
                var points = Geometry(id);
                var xy = mesh.Vertices;
                double x = unit.X*(mesh.Width-1), y = unit.Y*(mesh.Height-1);
                for (int i = 0; i < mesh.Triangles.Length; i += 3)
                {
                    int a = mesh.Triangles[i], b = mesh.Triangles[i+1], c = mesh.Triangles[i+2];
                    double ax = xy[2*a], ay = xy[2*a+1], bx = xy[2*b]-ax, by = xy[2*b+1]-ay;
                    double cx = xy[2*c]-ax, cy = xy[2*c+1]-ay, det = bx*cy-by*cx;
                    double v = ((x-ax)*cy-(y-ay)*cx)/det, w = (bx*(y-ay)-by*(x-ax))/det;
                    double u = 1-v-w;
                    if (Math.Min(u, Math.Min(v, w)) >= -1e-6)
                        return new PointD(u*points[a].X+v*points[b].X+w*points[c].X,
                            u*points[a].Y+v*points[b].Y+w*points[c].Y);
                }
                return null;
            }
            for (int i = 0; i < (probes?.Count ?? 0); i++)
            {
                var probe = probes![i];
                samples!.Add(new(frame, i, Active(probe.LayerId) ? Anchor(probe.LayerId, probe.Anchor) : null));
            }
            foreach (var track in tracks.Values)
            {
                if (track.Constraint is not { } constraint || !Active(track.LayerId)) continue;
                if (constraint.TargetLayerId is { } id && !Active(id))
                {
                    Flag("anchorTargetHidden", track.LayerId, id);
                    continue;
                }
                void Check(PointD a, PointD b)
                {
                    PointD? goal = constraint.TargetLayerId is { } target ? Anchor(target, b) : new PointD(b.X*m.Width, b.Y*m.Height);
                    if (Anchor(track.LayerId, a) is not { } point || goal is null)
                        Flag("anchorOutsideMesh", track.LayerId, constraint.TargetLayerId);
                    else if (Distance(point, goal.Value) > .1)
                        Flag("anchorDrift", track.LayerId, constraint.TargetLayerId, Distance(point, goal.Value));
                }
                Check(constraint.Anchor, constraint.TargetAnchor);
                if (constraint.SecondAnchor is { } second && constraint.SecondTargetAnchor is { } other) Check(second, other);
            }
            foreach (var link in links ?? [])
            {
                if (!Active(link.Child)) continue;
                if (!Active(link.Target)) { Flag("anchorTargetHidden", link.Child, link.Target); continue; }
                if (Anchor(link.Child, link.Anchor) is not { } child || Anchor(link.Target, link.TargetAnchor) is not { } target)
                {
                    Flag("anchorOutsideMesh", link.Child, link.Target);
                    continue;
                }
                var gap = Distance(child, target);
                if (gap > link.Tolerance) Flag("anchorDrift", link.Child, link.Target, gap);
            }
            int step = Math.Max(1, Math.Max(m.Width, m.Height)/160);
            int cols = (m.Width+step-1)/step, rows = (m.Height+step-1)/step;
            var cover = new double[cols*rows];
            var blocker = new Guid[cover.Length];
            foreach (var id in order.Drawn.Reverse())
            {
                var layer = byId[id];
                if (!original.ContainsKey(id) || layer.Adjustment is not null || !Active(id)) continue;
                var track = tracks.GetValueOrDefault(id);
                if (track?.PinAttachment is { } pin)
                {
                    if (!Active(pin.TargetLayerId) || !source.Images.ContainsKey(pin.TargetLayerId))
                        Flag("anchorTargetHidden", id, pin.TargetLayerId);
                    else if (tracks.GetValueOrDefault(pin.TargetLayerId)?.Mesh?.PinAnimation?.Pins
                             .FirstOrDefault(p => p.Id == pin.TargetPinId) is { } handle)
                    {
                        var gap = Distance(World(layer.Transform, pin.Anchor), Geometry(pin.TargetLayerId)[handle.Vertex]);
                        if (gap > .5) Flag("anchorDrift", id, pin.TargetLayerId, gap);
                    }
                    else Flag("anchorMissing", id, pin.TargetLayerId);
                    if (track.PositionX.Count + track.PositionY.Count > 0) Flag("positionOverridden", id, pin.TargetLayerId);
                }
                var points = Geometry(id);
                if (previous.TryGetValue(id, out var last))
                {
                    double speed = 0, acceleration = 0;
                    prior.TryGetValue(id, out var older);
                    for (int i = 0; i < points.Length; i++)
                    {
                        speed = Math.Max(speed, Distance(points[i], last[i]));
                        if (older != null) acceleration = Math.Max(acceleration,
                            Distance(points[i], new(2*last[i].X-older[i].X, 2*last[i].Y-older[i].Y)));
                    }
                    if (speed > limit) Flag("motionJump", id, value: speed);
                    if (acceleration > limit) Flag("velocityChange", id, value: acceleration);
                }
                if (!state.Images.TryGetValue(id, out var image)) continue;
                var opacity = EffectiveOpacity.Resolve(id, byId);
                var mask = layer.MaskEnabled == false ? null : state.Masks.GetValueOrDefault(id);
                var size = new SizeD(image.Width, image.Height);
                double total = 0, hidden = 0;
                var weights = new Dictionary<Guid, double>();
                for (int y = 0; y < rows; y++)
                for (int x = 0; x < cols; x++)
                {
                    var point = new PointD(Math.Min(x*step+step*.5, m.Width-.5), Math.Min(y*step+step*.5, m.Height-.5));
                    double alpha = SampleAlpha(layer, image, mask, opacity, size, point);
                    if (alpha <= 0) continue;
                    int index = y*cols+x;
                    total += alpha;
                    hidden += cover[index]*alpha;
                    var top = blocker[index];
                    if (top != Guid.Empty) weights[top] = weights.GetValueOrDefault(top)+cover[index]*alpha;
                    if (alpha > cover[index]) blocker[index] = id;
                    cover[index] += (1-cover[index])*alpha;
                }
                if (total == 0) Flag("noCoverage", id);
                else if (hidden >= .90*total) Flag("occluded", id, weights.MaxBy(w => w.Value).Key, hidden/total);
            }
            prior = previous;
            previous = now;
        }
        return new(m.Width, m.Height, fps, duration, start, end, nodes, findings, omitted, notes.ToArray(), samples);
    }

    private static double SampleAlpha(ProjectLayerRecord layer, Surface image, MaskSurface? mask,
        double opacity, SizeD size, PointD point)
    {
        var p = layer.Transform.PixelOf(point, size);
        if (p.X < 0 || p.Y < 0 || p.X >= image.Width || p.Y >= image.Height) return 0;
        double alpha = opacity*image.Pixels[(int)p.Y*image.Stride+(int)p.X*4+3]/255;
        if (mask != null)
        {
            var q = (layer.MaskPlacement ?? layer.Transform).PixelOf(point, new(mask.Width, mask.Height));
            alpha *= q.X < 0 || q.Y < 0 || q.X >= mask.Width || q.Y >= mask.Height
                ? 0 : mask.Pixels[(int)q.Y*mask.Width+(int)q.X]/255d;
        }
        return alpha;
    }

    // Estimate which visible artwork covers the measured differences in an evaluated frame.
    public static Dictionary<Guid, double> DifferenceCoverage(ProjectSnapshot state, double[] weights, int columns)
    {
        if (columns <= 0 || weights.Length == 0 || weights.Length % columns != 0)
            throw new ArgumentException("Expected a rectangular difference grid.");
        int rows = weights.Length / columns;
        var remaining = weights.ToArray();
        var layers = state.Manifest.Layers.ToDictionary(l => l.Id);
        var order = DrawOrder.Resolve(state.Manifest.Layers);
        var result = new Dictionary<Guid, double>();
        foreach (var id in order.Drawn.Reverse())
        {
            var layer = layers[id];
            if (!order.Visible.Contains(id) || layer.Adjustment != null || !state.Images.TryGetValue(id, out var image)) continue;
            double opacity = EffectiveOpacity.Resolve(id, layers);
            var mask = layer.MaskEnabled == false ? null : state.Masks.GetValueOrDefault(id);
            var size = new SizeD(image.Width, image.Height);
            double sum = 0;
            for (int i = 0; i < remaining.Length; i++)
            {
                if (remaining[i] <= 0) continue;
                var point = new PointD((i % columns + .5)*state.Manifest.Width/columns,
                    (i / columns + .5)*state.Manifest.Height/rows);
                double amount = remaining[i]*SampleAlpha(layer, image, mask, opacity, size, point);
                sum += amount;
                remaining[i] -= amount;
            }
            if (sum > 0) result[id] = sum;
        }
        return result;
    }
}
