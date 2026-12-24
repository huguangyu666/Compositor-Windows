namespace Compositor.Core;

/// <summary>Evaluates frozen metadata. Raster assets and the editable source remain unchanged.</summary>
public static partial class AnimationEvaluator
{
    public static double Sample(IReadOnlyList<AnimationKeyframe> keys, int frame, double fallback) => Sample(keys, (double)frame, fallback);

    public static double Sample(IReadOnlyList<AnimationKeyframe> keys, double frame, double fallback)
    {
        if (keys.Count == 0) return fallback;
        if (frame <= keys[0].Frame) return keys[0].Value;
        if (frame >= keys[^1].Frame) return keys[^1].Value;
        int low = 0, high = keys.Count - 1;
        while (high - low > 1) { int middle = (low + high) / 2; if (keys[middle].Frame <= frame) low = middle; else high = middle; }
        var left = keys[low]; var right = keys[high];
        double amount = (double)(frame - left.Frame) / (right.Frame - left.Frame);
        amount = left.Interpolation switch { "hold" => 0, "smooth" => amount * amount * (3 - 2 * amount), _ => amount };
        return left.Value + (right.Value - left.Value) * amount;
    }

    public static ProjectSnapshot Evaluate(ProjectSnapshot source, int frame) => EvaluateCore(source, frame, frame);

    /// <summary>
    /// Evaluates at a fractional sub-frame timestamp (e.g. <c>24.35</c>) for true AE-style
    /// shutter-angle temporal motion blur. Visibility uses the integer host frame so clips never
    /// flicker on sub-frame edges.
    /// </summary>
    public static ProjectSnapshot EvaluateAt(ProjectSnapshot source, double frame)
    {
        if (source.Manifest.Timeline is not { } timeline) return source;
        double clamped = Math.Clamp(frame, 0, Math.Max(0, timeline.DurationFrames - 1));
        int hostFrame = Math.Clamp((int)Math.Floor(clamped + 1e-6), 0, timeline.DurationFrames - 1);
        return EvaluateCore(source, clamped, hostFrame);
    }

    private static ProjectSnapshot EvaluateCore(ProjectSnapshot source, double frame, int clipFrame)
    {
        var manifest = source.Manifest;
        if (manifest.Timeline is not { } timeline) return source;
        if (clipFrame < 0 || clipFrame >= timeline.DurationFrames) throw new ArgumentOutOfRangeException(nameof(frame));
        var tracks = timeline.Tracks.ToDictionary(track => track.LayerId);
        var attachmentTargets = tracks.Values.Any(track => track.PinAttachment is not null || track.Constraint is not null)
            ? manifest.Layers.ToDictionary(layer => layer.Id) : null;
        var layers = new List<ProjectLayerRecord>(manifest.Layers.Count);
        Dictionary<Guid, Surface>? images = null;
        Dictionary<Guid, MaskSurface>? masks = null;
        var visible = tracks.Values.Any(track => track.MotionEffects?.Trail is { Enabled: true, Opacity: > 0 })
            ? DrawOrder.Resolve(manifest.Layers).Visible : null;
        foreach (var original in manifest.Layers)
        {
            if (!tracks.TryGetValue(original.Id, out var track))
            {
                if (original.Adjustment is { IsCreativeEffect: true } effect)
                { var animated = original.CopyForAnimation(); animated.Adjustment = effect.AtEffectFrame(effect.EffectAmount, frame / (double)timeline.FramesPerSecond); layers.Add(animated); }
                else layers.Add(original);
                continue;
            }
            double keyFrame = track.ContentOffsetFrames is { } offset ? frame - track.InFrame + offset : frame;
            var layer = PlaceLayer(original, track, keyFrame, frame, timeline.FramesPerSecond);
            layer.IsVisible &= clipFrame >= track.InFrame && clipFrame < track.OutFrame;
            if (track.Media is { } media && (media.AudioOnly || manifest.Media?.FirstOrDefault(asset => asset.Id == media.AssetId)?.HasVideo != true)) layer.IsVisible = false;
            if (track.Constraint != null) Constrain(layer, track, frame, timeline.FramesPerSecond, attachmentTargets!, tracks, manifest.Width, manifest.Height);
            if (track.PinAttachment is { } attachment)
                AttachToPin(layer, attachment, clipFrame, timeline.FramesPerSecond, attachmentTargets!, tracks, source.Images);
            if (original.Adjustment is { IsCreativeEffect: true } creative)
                layer.Adjustment = creative.AtEffectFrame(Sample(track.EffectAmount, keyFrame, creative.EffectAmount), (frame - track.InFrame) / (double)timeline.FramesPerSecond);
            var unposed = TransformEdit.Copy(layer.Transform);
            double unposedRx = Sample(track.RotateX, keyFrame, 0), unposedRy = Sample(track.RotateY, keyFrame, 0);
            Surface? shown = source.Images.GetValueOrDefault(layer.Id);
            if (layer.IsVisible && shown?.Python is { } python)
            {
                images ??= new(source.Images);
                images[layer.Id] = shown = python.Sample(frame - track.InFrame, timeline.FramesPerSecond);
            }
            MeshAnimationRenderer.PlacedFrame? posed = null;
            if (layer.IsVisible && track.Mesh is { } mesh && shown is { } texture)
            {
                images ??= new(source.Images);
                double phase = (frame - track.InFrame) / (double)timeline.FramesPerSecond / mesh.CycleSeconds;
                var meshFrame=MeshAnimationRenderer.RenderPlaced(texture,mesh,phase);posed=meshFrame;images[layer.Id]=shown=meshFrame.Pixels;
                PlaceMesh(layer, meshFrame, texture, source.Masks.ContainsKey(layer.Id));
            }
            if (layer.IsVisible && shown is not null && track.MotionEffects?.Morph is { Enabled: true } morph
                && attachmentTargets is not null
                && attachmentTargets.TryGetValue(morph.TargetLayerId, out var morphTarget)
                && tracks.GetValueOrDefault(morph.TargetLayerId) is var targetTrack
                && source.Images.TryGetValue(morph.TargetLayerId, out var targetTexture))
            {
                var targetPlaced = targetTrack is not null
                    ? PlaceLayer(morphTarget, targetTrack, targetTrack.ContentOffsetFrames is { } tOff ? frame - targetTrack.InFrame + tOff : frame, frame, timeline.FramesPerSecond).Transform
                    : morphTarget.Transform;
                var morphed = ShadowMorphRenderer.Render(shown, layer.Transform, targetTexture, targetPlaced, morph, clipFrame);
                images ??= new(source.Images);
                images[layer.Id] = shown = morphed.Pixels;
                layer.Transform = morphed.UnionPlacement;
            }
            else if (layer.IsVisible && shown is not null && track.MotionEffects?.Morph is { Enabled: true } morphNoTrack
                && source.Images.TryGetValue(morphNoTrack.TargetLayerId, out var directTargetTexture)
                && manifest.Layers.FirstOrDefault(l => l.Id == morphNoTrack.TargetLayerId) is { } directTarget)
            {
                var morphed = ShadowMorphRenderer.Render(shown, layer.Transform, directTargetTexture, directTarget.Transform, morphNoTrack, clipFrame);
                images ??= new(source.Images);
                images[layer.Id] = shown = morphed.Pixels;
                layer.Transform = morphed.UnionPlacement;
            }
            Surface? baseShown = shown;
            if (layer.IsVisible && shown is not null)
                ApplyPerspective3D(layer, original.Id, track, keyFrame, ref shown, source, ref images, ref masks);
            if (layer.IsVisible && baseShown is not null && visible?.Contains(original.Id) == true
                && track.MotionEffects?.Trail is { Enabled: true, Opacity: > 0 } trail)
            {
                for (int i = trail.Samples; i > 0; i--)
                {
                    double past = frame - trail.DurationFrames * i / trail.Samples;
                    if (past < track.InFrame) continue;
                    double pastKey = track.ContentOffsetFrames is { } contentOffset ? past - track.InFrame + contentOffset : past;
                    var echo = PlaceLayer(original, track, pastKey, past, timeline.FramesPerSecond);
                    if (track.Constraint != null) Constrain(echo, track, past, timeline.FramesPerSecond, attachmentTargets!, tracks, manifest.Width, manifest.Height);
                    if (track.PinAttachment is { } echoAttachment)
                        AttachToPin(echo, echoAttachment, past, timeline.FramesPerSecond, attachmentTargets!, tracks, source.Images);
                    double echoRx = Sample(track.RotateX, pastKey, 0), echoRy = Sample(track.RotateY, pastKey, 0);
                    if (SamePose(echo.Transform, unposed) && Math.Abs(echoRx - unposedRx) < .0001 && Math.Abs(echoRy - unposedRy) < .0001) continue;
                    echo.Opacity = echo.OpacityOrOne * trail.Opacity * Math.Pow(trail.Decay, i);
                    if (echo.Opacity < .0001) continue;
                    double taper = Math.Max(.001, 1 - trail.Taper * i / trail.Samples);
                    var center = echo.Transform.Center; var oldSize = echo.Transform.Size;
                    echo.Transform.Size = new(oldSize.Width * taper, oldSize.Height * taper);
                    echo.Transform.Origin = new(center.X - echo.Transform.Size.Width / 2, center.Y - echo.Transform.Size.Height / 2);
                    if (echo.MaskPlacement is { } linked && echo.MaskLinked != false)
                    {
                        var mc = new PointD(center.X + (linked.Center.X - center.X) * taper, center.Y + (linked.Center.Y - center.Y) * taper);
                        linked.Size = new(linked.Size.Width * taper, linked.Size.Height * taper);
                        linked.Origin = new(mc.X - linked.Size.Width / 2, mc.Y - linked.Size.Height / 2);
                    }
                    if (posed is { } echoPose) PlaceMesh(echo, echoPose, source.Images[original.Id], source.Masks.ContainsKey(original.Id));
                    echo.Id = LayerMotionSampling.EchoId(original.Id, i); echo.AnimationSourceId = original.Id;
                    if (trail.Blend == "add") echo.BlendMode = LayerBlendMode.LinearDodge;
                    Surface? echoShown = baseShown;
                    images ??= new(source.Images); images[echo.Id] = echoShown;
                    if (source.Masks.TryGetValue(original.Id, out var sourceMask)) { masks ??= new(source.Masks); masks[echo.Id] = sourceMask; }
                    ApplyPerspective3D(echo, original.Id, track, pastKey, ref echoShown, source, ref images, ref masks);
                    layers.Add(echo);
                }
            }
            layers.Add(layer);
        }
        return new ProjectSnapshot
        {
            Manifest = new ProjectManifest { Format = manifest.Format, Version = manifest.Version, ColorSpace = manifest.ColorSpace,
                Resolution = manifest.Resolution, DocumentId = manifest.DocumentId, Width = manifest.Width, Height = manifest.Height,
                ActiveLayerId = manifest.ActiveLayerId, Guides = manifest.Guides, Timeline = timeline, Media = manifest.Media, Layers = layers },
            Images = images ?? source.Images, Masks = masks ?? source.Masks, MediaFiles = source.MediaFiles,
        };
    }

    internal static ProjectLayerRecord PlaceLayer(ProjectLayerRecord original, LayerAnimationTrack track, double keyFrame, double frame, int fps)
    {
        var layer = original.CopyForAnimation(); var basis = original.Transform;
        layer.Opacity = Sample(track.Opacity, keyFrame, original.OpacityOrOne);
        var shake = LayerMotionSampling.Shake(track.MotionEffects?.Shake, frame - track.InFrame, fps);
        double width = Math.Clamp(basis.Size.Width * Sample(track.ScaleX, keyFrame, 1) * shake.Scale, 1, 300_000);
        double height = Math.Clamp(basis.Size.Height * Sample(track.ScaleY, keyFrame, 1) * shake.Scale, 1, 300_000);
        double x = Sample(track.PositionX, keyFrame, basis.Center.X) + shake.X, y = Sample(track.PositionY, keyFrame, basis.Center.Y) + shake.Y;
        if (track.Constraint?.SecondAnchor != null)
        {
            width = basis.Size.Width;
            height = basis.Size.Height;
        }
        layer.Transform.Size = new(width, height); layer.Transform.Origin = new(x - width / 2, y - height / 2);
        layer.Transform.Rotation = Sample(track.Rotation, keyFrame, basis.Rotation) + shake.Rotation;
        if (original.MaskPlacement is { } mask && original.MaskLinked != false)
        {
            double cosine = Math.Cos(-basis.Radians), sine = Math.Sin(-basis.Radians);
            double dx = mask.Center.X - basis.Center.X, dy = mask.Center.Y - basis.Center.Y;
            var unit = new PointD(.5 + (dx * cosine - dy * sine) / basis.Size.Width, .5 + (dx * sine + dy * cosine) / basis.Size.Height);
            var center = layer.Transform.Point(unit); var size = new SizeD(mask.Size.Width * width / basis.Size.Width, mask.Size.Height * height / basis.Size.Height);
            layer.MaskPlacement = TransformEdit.Copy(mask); layer.MaskPlacement.Size = size;
            layer.MaskPlacement.Origin = new(center.X - size.Width / 2, center.Y - size.Height / 2);
            layer.MaskPlacement.Rotation += layer.Transform.Rotation - basis.Rotation;
        }
        return layer;
    }

    private static void AttachToPin(ProjectLayerRecord layer, PuppetPinAttachment attachment, double frame, int fps,
        IReadOnlyDictionary<Guid, ProjectLayerRecord> layers, IReadOnlyDictionary<Guid, LayerAnimationTrack> tracks,
        IReadOnlyDictionary<Guid, Surface> images)
    {
        if (!tracks.TryGetValue(attachment.TargetLayerId, out var track) || track.Mesh is not { PinAnimation: { } rig } mesh
            || rig.Pins.FirstOrDefault(pin => pin.Id == attachment.TargetPinId) is not { } pin
            || !layers.TryGetValue(track.LayerId, out var target) || !images.TryGetValue(track.LayerId, out var image)) return;

        double targetFrame = Math.Clamp(frame, track.InFrame, track.OutFrame - 1);
        double phase = (targetFrame - track.InFrame) / fps / mesh.CycleSeconds;
        var posed = PuppetPinDeformer.EvaluateVertex(mesh, phase * mesh.CycleSeconds, pin.Vertex);
        var targetPlacement = PlaceLayer(target, track, targetFrame, targetFrame, fps).Transform;
        var targetPoint = ArtworkPoint(targetPlacement, new(posed.X / mesh.Width + .5 / image.Width, posed.Y / mesh.Height + .5 / image.Height));
        var anchor = ArtworkPoint(layer.Transform, attachment.Anchor);
        double dx = targetPoint.X - anchor.X, dy = targetPoint.Y - anchor.Y;
        layer.Transform.Origin = new(layer.Transform.Origin.X + dx, layer.Transform.Origin.Y + dy);
        if (layer.MaskPlacement is { } mask && layer.MaskLinked != false)
            mask.Origin = new(mask.Origin.X + dx, mask.Origin.Y + dy);
    }

    private static PointD ArtworkPoint(LayerTransform placement, PointD unit) =>
        placement.Point(new(placement.FlipX ? 1 - unit.X : unit.X, placement.FlipY ? 1 - unit.Y : unit.Y));

    private static bool SamePose(LayerTransform left, LayerTransform right) =>
        Math.Abs(left.Center.X - right.Center.X) < .0001 && Math.Abs(left.Center.Y - right.Center.Y) < .0001
        && Math.Abs(left.Size.Width - right.Size.Width) < .0001 && Math.Abs(left.Size.Height - right.Size.Height) < .0001
        && Math.Abs(left.Rotation - right.Rotation) < .0001;

    private static void PlaceMesh(ProjectLayerRecord layer, MeshAnimationRenderer.PlacedFrame posed, Surface texture, bool hasMask)
    {
        if (posed.Left == 0 && posed.Top == 0 && posed.Pixels.Width == texture.Width && posed.Pixels.Height == texture.Height) return;
        var placement = layer.Transform; var size = placement.Size;
        if (layer.MaskPlacement is null && hasMask) layer.MaskPlacement = TransformEdit.Copy(placement);
        double u = (posed.Left + posed.Pixels.Width / 2d) / texture.Width, v = (posed.Top + posed.Pixels.Height / 2d) / texture.Height;
        var center = placement.Point(new(placement.FlipX ? 1 - u : u, placement.FlipY ? 1 - v : v));
        placement.Size = new(size.Width * posed.Pixels.Width / texture.Width, size.Height * posed.Pixels.Height / texture.Height);
        placement.Origin = new(center.X - placement.Size.Width / 2, center.Y - placement.Size.Height / 2);
    }

    /// <summary>Projects a 2D layer plane tilted by 3D pitch (RotateX) and yaw (RotateY) into 4 document-space corners (TL, TR, BR, BL).</summary>
    public static PointD[] Project3DCorners(LayerTransform placement, double rotateXDegrees, double rotateYDegrees, double perspective = 900)
    {
        double w = placement.Size.Width, h = placement.Size.Height;
        var center = placement.Center;
        double rz = placement.Radians, cosZ = Math.Cos(rz), sinZ = Math.Sin(rz);
        double rx = Math.Clamp(rotateXDegrees, -85, 85) * Math.PI / 180.0, cosX = Math.Cos(rx), sinX = Math.Sin(rx);
        double ry = Math.Clamp(rotateYDegrees, -85, 85) * Math.PI / 180.0, cosY = Math.Cos(ry), sinY = Math.Sin(ry);
        double focal = Math.Clamp(perspective, 100, 100_000);
        (double X, double Y)[] locals = [(-w / 2, -h / 2), (w / 2, -h / 2), (w / 2, h / 2), (-w / 2, h / 2)];
        var corners = new PointD[4];
        for (int i = 0; i < 4; i++)
        {
            double lx = locals[i].X, ly = locals[i].Y;
            double x1 = lx * cosZ - ly * sinZ, y1 = lx * sinZ + ly * cosZ;
            double x2 = x1 * cosY, y2 = y1, z2 = x1 * sinY;
            double x3 = x2, y3 = y2 * cosX - z2 * sinX, z3 = -y2 * sinX + z2 * cosX;
            double depth = Math.Max(focal * 0.12, focal + z3);
            double scale = focal / depth;
            corners[i] = new(center.X + x3 * scale, center.Y + y3 * scale);
        }
        return corners;
    }

    private static void ApplyPerspective3D(ProjectLayerRecord layer, Guid sourceLayerId, LayerAnimationTrack track, double keyFrame,
        ref Surface? shown, ProjectSnapshot source, ref Dictionary<Guid, Surface>? images, ref Dictionary<Guid, MaskSurface>? masks)
    {
        if (shown is null) return;
        double rx = Sample(track.RotateX, keyFrame, 0), ry = Sample(track.RotateY, keyFrame, 0);
        if (Math.Abs(rx) <= 1e-4 && Math.Abs(ry) <= 1e-4) return;
        double perspective = Sample(track.Perspective, keyFrame, 900);
        var corners = Project3DCorners(layer.Transform, rx, ry, perspective);
        if (!DistortWarp.IsUsable(corners)) return;
        var basis = new LayerTransform
        {
            Origin = layer.Transform.Origin,
            Size = layer.Transform.Size,
            FlipX = layer.Transform.FlipX,
            FlipY = layer.Transform.FlipY,
            Sampling = layer.Transform.Sampling,
        };
        var (warped, placed) = DistortWarp.Warp(shown, basis, corners);
        images ??= new(source.Images);
        images[layer.Id] = shown = warped;
        if (source.Masks.TryGetValue(sourceLayerId, out var mask))
        {
            masks ??= new(source.Masks);
            var (warpedMask, maskPlaced) = DistortWarp.WarpMask(mask, layer.MaskPlacement ?? basis, corners);
            masks[layer.Id] = warpedMask;
            layer.MaskPlacement = maskPlaced;
        }
        layer.Transform = placed;
    }
}
