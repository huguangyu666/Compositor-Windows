using System.Text.Json.Nodes;
using Xunit;

namespace Compositor.Core.Tests;

public class LayerConstraintTests
{
    private static (EditorDocument doc, Guid child, Guid parent) Scene()
    {
        var doc = EditorDocument.Create(100, 80);
        var pixels = new Surface(8, 8);
        Array.Fill(pixels.Pixels, (byte)255);
        var child = doc.ImportImage(pixels, "child").Id;
        var parent = doc.ImportImage(pixels, "parent").Id;
        Assert.True(doc.SetAnimationSettings(25, 24, false));
        return (doc, child, parent);
    }

    private static LayerConstraint Pair(Guid parent) => new()
    {
        TargetLayerId = parent, Anchor = new(.25, .5), TargetAnchor = new(0, .5),
        SecondAnchor = new(.75, .5), SecondTargetAnchor = new(1, .5)
    };

    [Fact]
    public void TwoPointsFollowLaterEditsAtSubframesAndLeaveKeysIntact()
    {
        var (doc, child, parent) = Scene();
        Assert.True(doc.SetAnimationKeys(child, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 12 }));
        Assert.True(doc.SetLayerConstraint(child, Pair(parent)));
        Assert.Equal(27, doc.Snapshot.Manifest.Version);
        Assert.True(doc.SetAnimationKeys(parent, 0, new Dictionary<AnimationProperty, double>
            { [AnimationProperty.PositionX] = 20, [AnimationProperty.Rotation] = 0, [AnimationProperty.ScaleX] = 1 }));
        Assert.True(doc.SetAnimationKeys(parent, 20, new Dictionary<AnimationProperty, double>
            { [AnimationProperty.PositionX] = 60, [AnimationProperty.Rotation] = 120, [AnimationProperty.ScaleX] = 2 }));
        var m = ManifestJson.Deserialize(ManifestJson.Serialize(doc.Snapshot.Manifest));
        ProjectValidator.Validate(m);
        m.Version = 26;
        Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(m));
        foreach (double frame in new[] { 0, 6.5, 20, 2.25 })
        {
            var layers = AnimationEvaluator.EvaluateAt(doc.Snapshot, frame).Manifest.Layers.ToDictionary(l => l.Id);
            foreach (var x in new[] { 0d, 1d })
            {
                var a = layers[child].Transform.Point(new(.25+.5*x, .5));
                var b = layers[parent].Transform.Point(new(x, .5));
                Assert.Equal(b.X, a.X, 8);
                Assert.Equal(b.Y, a.Y, 8);
            }
        }
        Assert.True(doc.SetLayerConstraint(child, null));
        Assert.Equal(12, AnimationEvaluator.Evaluate(doc.Snapshot, 0).Manifest.Layers.Single(l => l.Id == child).Transform.Center.X);
        Assert.True(doc.Undo());
        Assert.NotNull(doc.Snapshot.Manifest.Timeline!.Tracks.Single(t => t.LayerId == child).Constraint);
    }

    [Fact]
    public void CanvasChainsRejectCyclesAndPruneDeletedTargets()
    {
        var (doc, child, parent) = Scene();
        Assert.True(doc.SetLayerConstraint(parent, new() { Anchor = new(.5,.5), TargetAnchor = new(.4,.6) }));
        Assert.True(doc.SetLayerConstraint(child, Pair(parent)));
        Assert.False(doc.SetLayerConstraint(parent, Pair(child)));
        Assert.False(doc.SetLayerConstraint(child, Pair(parent) with { SecondAnchor = null }));
        Assert.False(doc.SetLayerConstraint(child, Pair(parent) with { Anchor = new(2, 0) }));
        Assert.False(doc.SetLayerConstraint(child, Pair(parent) with { SecondAnchor = new(.25, .5) }));
        Assert.Equal(new PointD(40,48), AnimationEvaluator.Evaluate(doc.Snapshot, 1).Manifest.Layers.Single(l => l.Id == child).Transform.Center);
        Assert.True(doc.DeleteLayers([parent]));
        Assert.Null(doc.Snapshot.Manifest.Timeline!.Tracks.Single(t => t.LayerId == child).Constraint);
        Assert.True(doc.Undo());
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void AutomationBindsClothToPosedPuppetAndReportsNoDrift()
    {
        var (doc, child, parent) = Scene();
        var cloth = PuppetPinTests.Mesh();
        cloth.PinAnimation = null; cloth.PinnedVertices = [0, 1];
        Assert.True(doc.SetClothMesh(child, cloth));
        Assert.True(doc.SetPuppetPinAnimation(parent, PuppetPinTests.Mesh()));
        var args = JsonNode.Parse($$"""
        {"operation":"constrain","layerId":"{{child}}","targetLayerId":"{{parent}}","anchor":[0,0],"targetAnchor":[0,0],"secondAnchor":[1,0],"secondTargetAnchor":[1,0]}
        """)!.AsObject();
        EditorAutomation.Apply(doc, "editor_timeline", args);
        var report = MotionScene.Inspect(doc.Snapshot, 0, 25, probes: [new(child, new(0,0)), new(parent, new(0,0))]);
        Assert.Equal(50, report.Samples!.Count);
        for (int i = 0; i < 50; i += 2)
        {
            Assert.Equal(report.Samples[i].Position!.Value.X, report.Samples[i+1].Position!.Value.X, 6);
            Assert.Equal(report.Samples[i].Position!.Value.Y, report.Samples[i+1].Position!.Value.Y, 6);
        }
        Assert.NotNull(report.Tracks.Single(t => t.LayerId == child).Constraint);
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("anchor"));
        var a = AnimationEvaluator.Evaluate(doc.Snapshot, 0).Manifest.Layers.Single(l => l.Id == child).Transform.Center;
        var b = AnimationEvaluator.Evaluate(doc.Snapshot, 24).Manifest.Layers.Single(l => l.Id == child).Transform.Center;
        Assert.Equal(1, b.X-a.X, 5);
    }
}

