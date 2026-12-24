using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The 3D camera presets: real pinhole parallax (near planes magnify and sweep strictly more than
/// far planes), depth-of-field layers on the defocused planes, one clean undo step per preset, and
/// refusals that never touch the document or the history.
/// </summary>
public sealed class Camera3DPresetLibraryTests
{
    // A 640 x 360 stage keeps the parallax math comfortably inside the canvas.
    private const int StageWidth = 640, StageHeight = 360;
    private const double FocalX = StageWidth * 0.5, FocalY = StageHeight * 0.5;

    [Fact]
    public void DollyPushFollowsPinholeMagnificationAndAddsDepthOfField()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var nearCenter = new PointD(180, 130);
        var focusCenter = new PointD(180, 130);
        var farCenter = new PointD(460, 230);
        var near = AddPlane(document, nearCenter);
        var focus = AddPlane(document, focusCenter);
        var far = AddPlane(document, farCenter);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        var planes = new (Guid LayerId, double DepthZ)[] { (near, 0.35), (focus, 1.0), (far, 2.4) };
        Assert.True(Camera3DPresetLibrary.Apply3DDollyPush(document, planes, 4, 48, 0.35, enableDepthOfField: true));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var timeline = Timeline(document);
        int endFrame = 4 + 48;

        var nearTrack = Track(timeline, near);
        var focusTrack = Track(timeline, focus);
        var farTrack = Track(timeline, far);

        // A real pinhole: depth / (depth - dz) is strictly larger for the nearer card.
        double nearScale = End(nearTrack, AnimationProperty.ScaleX);
        double focusScale = End(focusTrack, AnimationProperty.ScaleX);
        double farScale = End(farTrack, AnimationProperty.ScaleX);
        Assert.True(nearScale > focusScale, $"near {nearScale} should outgrow focus {focusScale}");
        Assert.True(focusScale > farScale, $"focus {focusScale} should outgrow far {farScale}");
        Assert.InRange(nearScale, 2.0, 2.4);
        Assert.InRange(farScale, 1.0, 1.2);

        // The center is projected radially away from the canvas center by exactly that magnification.
        Assert.Equal(nearScale, (End(nearTrack, AnimationProperty.PositionX) - FocalX) / (nearCenter.X - FocalX), 6);
        Assert.Equal(farScale, (End(farTrack, AnimationProperty.PositionX) - FocalX) / (farCenter.X - FocalX), 6);

        // Foreground travel is strictly greater than background travel.
        Assert.True(Travel(nearTrack, nearCenter) > Travel(focusTrack, focusCenter));
        Assert.True(Travel(focusTrack, focusCenter) > Travel(farTrack, farCenter));

        // Every key sits inside the requested push.
        Assert.Equal(endFrame, nearTrack.ScaleX[^1].Frame);

        // Depth of field: the two off-focus planes get a masked Gaussian blur, graded by |depth - 1|.
        var blurLayers = document.Snapshot.Manifest.Layers
            .Where(layer => layer.Adjustment?.Kind == AdjustmentKind.GaussianBlur).ToArray();
        Assert.Equal(2, blurLayers.Length);
        Assert.Contains(blurLayers, layer => layer.MaskSourceId == near);
        Assert.Contains(blurLayers, layer => layer.MaskSourceId == far);
        Assert.DoesNotContain(blurLayers, layer => layer.MaskSourceId == focus);
        Assert.True(BlurRadius(document.Snapshot.Manifest, far) > BlurRadius(document.Snapshot.Manifest, near));
        Assert.All(blurLayers, layer => Assert.InRange(layer.Adjustment!.BlurRadius ?? 0, 1.0, 30.0));

        // One undo step puts every frame and the depth-of-field layers back.
        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void DollyPushWithoutDepthOfFieldAddsNoBlurLayers()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var near = AddPlane(document, new PointD(210, 140));
        var far = AddPlane(document, new PointD(500, 230));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        var planes = new (Guid LayerId, double DepthZ)[] { (near, 0.4), (far, 2.5) };
        Assert.True(Camera3DPresetLibrary.Apply3DDollyPush(document, planes, 0, 36, 0.5, enableDepthOfField: false));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.DoesNotContain(document.Snapshot.Manifest.Layers,
            layer => layer.Adjustment?.Kind == AdjustmentKind.GaussianBlur);

        var timeline = Timeline(document);
        Assert.True(End(Track(timeline, near), AnimationProperty.ScaleX)
            > End(Track(timeline, far), AnimationProperty.ScaleX));

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void CameraOrbitSweepsForegroundOppositeToBackgroundAroundTheFocalPlane()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var nearCenter = new PointD(250, 170);
        var focusCenter = new PointD(FocalX, FocalY);
        var farCenter = new PointD(400, 200);
        var near = AddPlane(document, nearCenter);
        var focus = AddPlane(document, focusCenter);
        var far = AddPlane(document, farCenter);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        var planes = new (Guid LayerId, double DepthZ)[] { (near, 0.35), (focus, 1.0), (far, 2.4) };
        Assert.True(Camera3DPresetLibrary.Apply3DCameraOrbit(document, planes, 6, 60, 18.0, 110.0));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var timeline = Timeline(document);
        int endFrame = 6 + 60, middleFrame = 6 + 30;

        var nearTrack = Track(timeline, near);
        var focusTrack = Track(timeline, focus);
        var farTrack = Track(timeline, far);

        // The focal plane is pinned at the middle of the arc, and every plane returns to its base pose there.
        Assert.Equal(focusCenter.X, At(focusTrack, AnimationProperty.PositionX, middleFrame), 6);
        Assert.Equal(nearCenter.X, At(nearTrack, AnimationProperty.PositionX, middleFrame), 6);
        Assert.Equal(farCenter.X, At(farTrack, AnimationProperty.PositionX, middleFrame), 6);
        Assert.Equal(1.0, At(nearTrack, AnimationProperty.ScaleX, middleFrame), 6);

        // At the end of the arc the foreground and background have swept in opposite directions.
        double nearSweep = At(nearTrack, AnimationProperty.PositionX, endFrame) - nearCenter.X;
        double focusSweep = At(focusTrack, AnimationProperty.PositionX, endFrame) - focusCenter.X;
        double farSweep = At(farTrack, AnimationProperty.PositionX, endFrame) - farCenter.X;
        Assert.True(nearSweep > 0, $"foreground should sweep positive, got {nearSweep}");
        Assert.True(farSweep < 0, $"background should sweep negative, got {farSweep}");
        Assert.Equal(0.0, focusSweep, 6);
        Assert.True(Math.Abs(nearSweep) > Math.Abs(farSweep));

        // Perspective breathing is depth stratified too: near grows and yaws, far shrinks and yaws the other way.
        Assert.True(At(nearTrack, AnimationProperty.ScaleX, endFrame) > 1.0);
        Assert.True(At(farTrack, AnimationProperty.ScaleX, endFrame) < 1.0);
        Assert.True(At(nearTrack, AnimationProperty.RotateY, endFrame) > 0);
        Assert.True(At(farTrack, AnimationProperty.RotateY, endFrame) < 0);
        Assert.Equal(0.0, At(focusTrack, AnimationProperty.RotateY, endFrame), 6);
        Assert.NotEqual(0.0, At(nearTrack, AnimationProperty.Rotation, endFrame));

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void WhipTiltPunchesDepthStrataAndSettlesIntoDutchAngle()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var nearCenter = new PointD(230, 150);
        var farCenter = new PointD(430, 230);
        var near = AddPlane(document, nearCenter);
        var focus = AddPlane(document, new PointD(FocalX, FocalY));
        var far = AddPlane(document, farCenter);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        var planes = new (Guid LayerId, double DepthZ)[] { (near, 0.35), (focus, 1.0), (far, 2.4) };
        Assert.True(Camera3DPresetLibrary.Apply3DWhipTilt(document, planes, 30, 24, 12.0, 0.25));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var timeline = Timeline(document);

        var nearTrack = Track(timeline, near);
        var focusTrack = Track(timeline, focus);
        var farTrack = Track(timeline, far);
        int settleFrame = 30 + 12;

        // The punch magnifies the near plane far more than the far plane, exactly at the impact.
        double nearPunch = At(nearTrack, AnimationProperty.ScaleX, 30);
        double farPunch = At(farTrack, AnimationProperty.ScaleX, 30);
        Assert.True(nearPunch > 1.5, $"near punch {nearPunch} should be dramatic");
        Assert.True(nearPunch > farPunch, $"near {nearPunch} should out-punch far {farPunch}");

        // The two-frame hold keeps the impact pose before the ease-out begins.
        Assert.Equal(nearPunch, At(nearTrack, AnimationProperty.ScaleX, 31), 6);
        Assert.Equal(nearPunch, At(nearTrack, AnimationProperty.ScaleX, 32), 6);

        // The Dutch angle peaks on the impact for every plane (camera roll), then settles into a residual tilt.
        Assert.Equal(12.0, At(nearTrack, AnimationProperty.Rotation, 30), 6);
        Assert.Equal(12.0, At(focusTrack, AnimationProperty.Rotation, 30), 6);
        Assert.Equal(12.0, At(farTrack, AnimationProperty.Rotation, 30), 6);
        Assert.InRange(At(nearTrack, AnimationProperty.Rotation, settleFrame), 4.0, 4.4);

        // The pitch and the forward travel both back off during the settle.
        Assert.InRange(At(nearTrack, AnimationProperty.RotateX, 30), 4.1, 4.3);
        Assert.True(At(nearTrack, AnimationProperty.ScaleX, settleFrame) < nearPunch);
        Assert.True(At(nearTrack, AnimationProperty.ScaleX, settleFrame) > 1.0);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void CardFlipSquashesSwapsAndOvershootsOnTheChosenAxis()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var front = AddPlane(document, new PointD(FocalX, FocalY));
        var back = AddPlane(document, new PointD(FocalX, FocalY));
        Assert.True(document.SetVisible(back, false));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(Camera3DPresetLibrary.Apply3DCardFlip(document, front, back, 10, 24, horizontal: true));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var timeline = Timeline(document);
        const int middle = 10 + 12, end = 10 + 24;

        var frontTrack = Track(timeline, front);
        var backTrack = Track(timeline, back);

        // The front face starts square, dims as it turns away from the light, then cuts away on the seam.
        Assert.Equal(1.0, frontTrack.ScaleX[0].Value, 6);
        Assert.Equal(0.02, At(frontTrack, AnimationProperty.ScaleX, middle), 6);
        Assert.Equal(1.0, At(frontTrack, AnimationProperty.Opacity, 10), 6);
        Assert.Equal(0.0, At(frontTrack, AnimationProperty.Opacity, middle), 6);
        Assert.True(At(frontTrack, AnimationProperty.Opacity, middle - 1) < 1.0);
        Assert.InRange(At(frontTrack, AnimationProperty.RotateY, middle), 75.0, 77.0);

        // The back face is hidden until the seam, then appears edge-on and unfolds past 1.0 before settling.
        Assert.Equal(0.0, At(backTrack, AnimationProperty.Opacity, 10), 6);
        Assert.Equal(1.0, At(backTrack, AnimationProperty.Opacity, middle), 6);
        Assert.Equal(0.02, At(backTrack, AnimationProperty.ScaleX, middle), 6);
        Assert.Contains(backTrack.ScaleX, key => key.Value > 1.0);
        Assert.Equal(1.0, At(backTrack, AnimationProperty.ScaleX, end), 6);
        Assert.Equal(0.0, At(backTrack, AnimationProperty.RotateY, end), 6);

        // The revealed face is made visible; the vertical axis is untouched by a horizontal flip.
        Assert.True(document.Snapshot.Manifest.Layers.Single(layer => layer.Id == back).IsVisible);
        Assert.Empty(frontTrack.ScaleY);
        Assert.Empty(frontTrack.RotateX);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.False(document.Snapshot.Manifest.Layers.Single(layer => layer.Id == back).IsVisible);

        // The vertical variant squashes Y and tilts around X instead.
        var verticalFront = AddPlane(document, new PointD(FocalX, FocalY));
        var verticalBack = AddPlane(document, new PointD(FocalX, FocalY));
        string beforeVertical = ManifestJson.Serialize(document.Snapshot.Manifest);
        Assert.True(Camera3DPresetLibrary.Apply3DCardFlip(document, verticalFront, verticalBack, 4, 20, horizontal: false));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var verticalTimeline = Timeline(document);
        var verticalTrack = Track(verticalTimeline, verticalFront);
        Assert.Equal(0.02, At(verticalTrack, AnimationProperty.ScaleY, 4 + 10), 6);
        Assert.InRange(At(verticalTrack, AnimationProperty.RotateX, 4 + 10), 75.0, 77.0);
        Assert.Empty(verticalTrack.ScaleX);

        Assert.True(document.Undo());
        Assert.Equal(beforeVertical, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void InvalidInputReturnsFalseWithoutTouchingTheDocumentOrHistory()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var plane = document.ImportImage(Opaque(90, 70), "Plane").Id;
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        int layerCount = document.LayerCount;

        var empty = Array.Empty<(Guid LayerId, double DepthZ)>();
        var missing = new (Guid LayerId, double DepthZ)[] { (Guid.NewGuid(), 1.0) };
        var duplicate = new (Guid LayerId, double DepthZ)[] { (plane, 1.0), (plane, 2.0) };
        var tooShallow = new (Guid LayerId, double DepthZ)[] { (plane, 0.0) };
        var notFinite = new (Guid LayerId, double DepthZ)[] { (plane, double.NaN) };

        Assert.False(Camera3DPresetLibrary.Apply3DDollyPush(document, empty, 0));
        Assert.False(Camera3DPresetLibrary.Apply3DCameraOrbit(document, empty, 0));
        Assert.False(Camera3DPresetLibrary.Apply3DWhipTilt(document, empty, 12));
        Assert.False(Camera3DPresetLibrary.Apply3DDollyPush(document, missing, 0));
        Assert.False(Camera3DPresetLibrary.Apply3DCameraOrbit(document, missing, 0));
        Assert.False(Camera3DPresetLibrary.Apply3DWhipTilt(document, notFinite, 12));
        Assert.False(Camera3DPresetLibrary.Apply3DDollyPush(document, duplicate, 0));
        Assert.False(Camera3DPresetLibrary.Apply3DCameraOrbit(document, tooShallow, 0));
        Assert.False(Camera3DPresetLibrary.Apply3DDollyPush(document, [(plane, 1.0)], 0, durationFrames: 1));
        Assert.False(Camera3DPresetLibrary.Apply3DWhipTilt(document, [(plane, 1.0)], 12, durationFrames: 0));
        Assert.False(Camera3DPresetLibrary.Apply3DCameraOrbit(document, [(plane, 1.0)], 0, orbitDegrees: 0));
        Assert.False(Camera3DPresetLibrary.Apply3DCardFlip(document, Guid.NewGuid(), null, 0));
        Assert.False(Camera3DPresetLibrary.Apply3DCardFlip(document, plane, plane, 0));
        Assert.False(Camera3DPresetLibrary.Apply3DCardFlip(document, plane, Guid.NewGuid(), 0));
        Assert.False(Camera3DPresetLibrary.Apply3DCardFlip(document, plane, null, 0, durationFrames: 1));

        // Nothing was written, and no extra undo step was pushed: one Undo still removes the import.
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(layerCount, document.LayerCount);
        Assert.True(document.Undo());
        Assert.Single(document.Snapshot.Manifest.Layers);
        Assert.True(document.CanRedo);
    }

    // --- Fixtures ---

    private static Surface Opaque(int width, int height)
    {
        var image = new Surface(width, height);
        Array.Fill(image.Pixels, (byte)255);
        return image;
    }

    private static Guid AddPlane(EditorDocument document, PointD center, int width = 90, int height = 70)
    {
        var layer = document.ImportImage(Opaque(width, height), "Plane");
        Assert.True(document.MoveLayerBy(layer.Id,
            center.X - layer.Transform.Center.X, center.Y - layer.Transform.Center.Y));
        return layer.Id;
    }

    private static ProjectTimeline Timeline(EditorDocument document) =>
        document.Snapshot.Manifest.Timeline
        ?? throw new InvalidOperationException("The 3D camera preset should have created a timeline.");

    private static LayerAnimationTrack Track(ProjectTimeline timeline, Guid layerId) =>
        timeline.Tracks.Single(track => track.LayerId == layerId);

    private static double End(LayerAnimationTrack track, AnimationProperty property) =>
        track.Keys(property)[^1].Value;

    private static double At(LayerAnimationTrack track, AnimationProperty property, int frame) =>
        AnimationEvaluator.Sample(track.Keys(property), frame, 0);

    private static double Travel(LayerAnimationTrack track, PointD origin)
    {
        double x = track.PositionX[^1].Value - origin.X;
        double y = track.PositionY[^1].Value - origin.Y;
        return Math.Sqrt(x * x + y * y);
    }

    private static double BlurRadius(ProjectManifest manifest, Guid layerId) =>
        manifest.Layers.Single(layer => layer.Adjustment is { Kind: AdjustmentKind.GaussianBlur }
            && layer.MaskSourceId == layerId).Adjustment!.BlurRadius ?? 0;
}
