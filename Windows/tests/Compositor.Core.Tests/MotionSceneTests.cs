using System.Text.Json.Nodes;
using Xunit;

namespace Compositor.Core.Tests;

public sealed class MotionSceneTests
{
    private static Surface Solid(int size = 8)
    {
        var image = new Surface(size, size);
        Array.Fill(image.Pixels, (byte)255);
        return image;
    }

    [Fact]
    public void DifferenceCoverageSharesErrorAcrossVisibleLayers()
    {
        var doc = EditorDocument.Create(8, 8);
        var lower = doc.ImportImage(Solid(), "lower");
        var upper = doc.ImportImage(Solid(), "upper");
        upper.Opacity = .25;
        double[] grid = [0, 4, 8, 0];
        var hits = MotionScene.DifferenceCoverage(doc.Snapshot, grid, 2);
        Assert.Equal(3, hits[upper.Id], 6);
        Assert.Equal(9, hits[lower.Id], 6);
        Assert.Equal(12, grid.Sum());
        Array.Clear(doc.Snapshot.Images[upper.Id].Pixels);
        Assert.Equal(12, MotionScene.DifferenceCoverage(doc.Snapshot, grid, 2)[lower.Id]);
        Assert.Throws<ArgumentException>(() => MotionScene.DifferenceCoverage(doc.Snapshot, grid, 3));
    }

    [Fact]
    public void AlphaAndLayerOrderControlOcclusion()
    {
        var doc = EditorDocument.Create(8, 8);
        var lower = doc.ImportImage(Solid(), "lower");
        var upper = doc.ImportImage(Solid(), "upper");
        var report = MotionScene.Inspect(doc.Snapshot, 0, 1);
        Assert.Contains(report.Findings, f => f.Code == "occluded" && f.LayerId == lower.Id && f.Other == upper.Id && f.Value == 1);
        Array.Clear(doc.Snapshot.Images[upper.Id].Pixels);
        Assert.DoesNotContain(MotionScene.Inspect(doc.Snapshot, 0, 1).Findings, f => f.Code == "occluded" && f.LayerId == lower.Id);
        Array.Fill(doc.Snapshot.Images[upper.Id].Pixels, (byte)255);
        upper.Opacity = .4;
        Assert.DoesNotContain(MotionScene.Inspect(doc.Snapshot, 0, 1).Findings, f => f.Code == "occluded" && f.LayerId == lower.Id);
    }

    [Fact]
    public void DriftAndDiscontinuityUseEvaluatedCoordinatesAndResetAtCuts()
    {
        var doc = EditorDocument.Create(80, 80);
        var target = doc.ImportImage(Solid(), "target");
        var child = doc.ImportImage(Solid(), "child");
        doc.SetAnimationSettings(5, 24, false);
        Assert.True(doc.SetAnimationKeys(target.Id, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 40 }));
        Assert.True(doc.SetAnimationKeys(child.Id, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 40 }, "hold"));
        Assert.True(doc.SetAnimationKeys(child.Id, 2, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 60 }));
        Guid before = doc.CurrentHistoryId;
        var args = JsonNode.Parse($$"""
        {"start":0,"end":5,"jumpPixels":10,"links":[{"child":"{{child.Id}}","target":"{{target.Id}}","anchor":[0.5,0.5],"targetAnchor":[0.5,0.5]}]}
        """)!.AsObject();
        var rows = JsonNode.Parse(MotionScene.InspectJson(doc.Snapshot, args))!["findings"]!.AsArray();
        Assert.Contains(rows, f => (string?)f!["code"] == "anchorDrift" && (int)f["frame"]! == 2 && (double)f["value"]! == 20 && (int)f["lastFrame"]! == 4);
        Assert.Contains(rows, f => (string?)f!["code"] == "motionJump" && (int)f["frame"]! == 2);
        Assert.Contains(rows, f => (string?)f!["code"] == "velocityChange" && (int)f["frame"]! == 2 && (int)f["lastFrame"]! == 3);
        Assert.Equal(before, doc.CurrentHistoryId);
        Assert.True(doc.SetAnimationClip(child.Id, 2, 5));
        Assert.DoesNotContain(MotionScene.Inspect(doc.Snapshot, 0, 5, 10).Findings, f => f.Code == "motionJump");
        Assert.Throws<ArgumentException>(() => MotionScene.Inspect(doc.Snapshot, 0, 6));
    }

    [Fact]
    public void MeshPuppetVideoAndKeysShareOneClock()
    {
        var doc = EditorDocument.Create(80, 80);
        doc.SetAnimationSettings(60, 30, false);
        var body = doc.ImportImage(Solid(), "puppet");
        var cape = doc.ImportImage(Solid(), "cloth");
        var proc = doc.ImportImage(Solid(), "custom");
        var pins = PuppetPinTests.Mesh();
        Assert.True(doc.SetPuppetPinAnimation(body.Id, pins));
        foreach (var id in new[] { cape.Id, proc.Id })
        {
            var mesh = PuppetPinTests.Mesh();
            mesh.PinAnimation = null;
            mesh.PinnedVertices = [0, 1];
            mesh.CycleSeconds = .4;
            BitConverter.GetBytes(11f).CopyTo(mesh.Poses, 48);
            Assert.True(doc.SetClothMesh(id, mesh));
        }
        var asset = new ProjectMediaAsset { Id = Guid.NewGuid(), Name = "generated", Extension = ".mp4",
            Width = 8, Height = 8, DurationTicks = TimeSpan.TicksPerSecond, HasVideo = true };
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid()+".mp4");
        try
        {
            File.WriteAllBytes(path, [1, 2, 3]);
            var video = doc.ImportMedia(asset, path, Solid(), 1)!;
            foreach (var id in new[] { video.Id, cape.Id, body.Id, proc.Id })
                Assert.True(doc.SetAnimationKeys(id, 3, new Dictionary<AnimationProperty, double> { [AnimationProperty.Rotation] = 5 }));
            var state = doc.CaptureSave().Snapshot;
            ProjectValidator.Validate(state.Manifest);
            var scene = MotionScene.Inspect(state, 0, 5, .4);
            Assert.Equal(30, scene.Fps);
            Assert.Contains(scene.Tracks, t => t.Backend == "video" && t.AssetId == asset.Id && t.InFrame == 1);
            Assert.Contains(scene.Tracks, t => t.Backend == "puppetPins" && t.LayerId == body.Id);
            Assert.Equal(2, scene.Tracks.Count(t => t.Backend == "mesh"));
            Assert.Equal(4, scene.Tracks.Count(t => t.Channels.Contains("rotation")));
            Assert.Contains(scene.Findings, f => f.LayerId == proc.Id && f.Code == "motionJump");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ARealPinFollowsAndHiddenTargetIsReported()
    {
        var doc = EditorDocument.Create(80, 80);
        var body = doc.ImportImage(Solid(), "body");
        var child = doc.ImportImage(Solid(), "pin follower");
        var mesh = PuppetPinTests.Mesh();
        Assert.True(doc.SetAnimationSettings(30, 24, false));
        Assert.True(doc.SetPuppetPinAnimation(body.Id, mesh));
        Assert.True(doc.SetPuppetPinAttachment(child.Id, new PuppetPinAttachment {
            TargetLayerId = body.Id, TargetPinId = mesh.PinAnimation!.Pins[2].Id, Anchor = new(.1, .9) }));
        Assert.True(doc.SetAnimationClip(body.Id, 0, 10));
        var report = MotionScene.Inspect(doc.Snapshot, 0, 15);
        Assert.DoesNotContain(report.Findings, f => f.Code == "anchorDrift");
        Assert.Contains(report.Findings, f => f.Code == "anchorTargetHidden" && f.Frame == 10 && f.LastFrame == 14);
    }

    [Fact]
    public void MeshAnchorFollowsInteriorGeometryInsteadOfPaddedBounds()
    {
        var doc = EditorDocument.Create(80, 80);
        var cloth = doc.ImportImage(Solid(), "cloth");
        var child = doc.ImportImage(Solid(), "child");
        var mesh = PuppetPinTests.Mesh();
        mesh.PinAnimation = null;
        mesh.PinnedVertices = [0, 1];
        mesh.CycleSeconds = .5;
        BitConverter.GetBytes(11f).CopyTo(mesh.Poses, 48);
        Assert.True(doc.SetClothMesh(cloth.Id, mesh));
        var report = MotionScene.Inspect(doc.Snapshot, 0, 7, links:
            [new(child.Id, new(.9375, .9375), cloth.Id, new(1, 1), 1)]);
        Assert.Contains(report.Findings, f => f.Code == "anchorDrift" && f.LayerId == child.Id && f.Value == 4);
    }
}
