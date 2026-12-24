using System.Text.Json.Nodes;
using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

public sealed class LayerMotionEffectsTests
{
    [Fact]
    public void ShakeMovesOnlyItsLayerAndDoesNotBakeTheSourceOrKeyframes()
    {
        var doc = EditorDocument.Create(160, 100);
        var target = doc.ImportImage(Opaque(12, 12), "Star");
        var neighbor = doc.ImportImage(Opaque(8, 8), "Plane");
        doc.SetAnimationSettings(90, 30, false);
        doc.SetAnimationClip(target.Id, 0, 90);
        var json = JsonNode.Parse(ManifestJson.Serialize(doc.Snapshot.Manifest))!;
        json["version"] = 21;
        json["timeline"]!["tracks"]![0]!["motionEffects"] = JsonNode.Parse("""
            {"shake":{"amplitudeX":9,"amplitudeY":5,"frequency":8,"rotation":2,"seed":17}}
            """);
        var source = new ProjectSnapshot
        {
            Manifest = ManifestJson.Deserialize(json.ToJsonString()),
            Images = doc.Snapshot.Images, Masks = doc.Snapshot.Masks,
        };
        string before = ManifestJson.Serialize(source.Manifest);
        var evaluated = AnimationEvaluator.Evaluate(source, 17);
        var shown = evaluated.Manifest.Layers.Single(layer => layer.Id == target.Id);
        Assert.NotEqual(target.Transform, shown.Transform);
        Assert.Equal(neighbor.Transform, evaluated.Manifest.Layers.Single(layer => layer.Id == neighbor.Id).Transform);
        Assert.Same(source.Images[target.Id], evaluated.Images[target.Id]);
        Assert.Equal(before, ManifestJson.Serialize(source.Manifest));
        Assert.Equal(shown.Transform, AnimationEvaluator.Evaluate(source, 17).Manifest.Layers.Single(layer => layer.Id == target.Id).Transform);
    }

    private static Surface Opaque(int width, int height)
    {
        var image = new Surface(width, height);
        Array.Fill(image.Pixels, (byte)255);
        return image;
    }

    [Fact]
    public void TrailSamplesTheActualCurvedKeyframePathAndSharesTheTexture()
    {
        var doc = EditorDocument.Create(160, 100);
        var star = doc.ImportImage(Opaque(10, 10), "Meteor");
        doc.SetAnimationSettings(60, 30, false);
        foreach (var (frame, x, y) in new[] { (0, 20d, 20d), (10, 70d, 20d), (20, 70d, 70d) })
            doc.SetAnimationKeys(star.Id, frame, new Dictionary<AnimationProperty, double>
                { [AnimationProperty.PositionX] = x, [AnimationProperty.PositionY] = y });
        var json = JsonNode.Parse(ManifestJson.Serialize(doc.Snapshot.Manifest))!;
        json["version"] = 21;
        json["timeline"]!["tracks"]![0]!["motionEffects"] = JsonNode.Parse("""
            {"trail":{"durationFrames":16,"samples":4,"decay":0.7,"opacity":0.5}}
            """);
        var source = new ProjectSnapshot { Manifest = ManifestJson.Deserialize(json.ToJsonString()), Images = doc.Snapshot.Images, Masks = doc.Snapshot.Masks };
        string before = ManifestJson.Serialize(source.Manifest);
        var at20 = AnimationEvaluator.Evaluate(source, 20);
        var originalIds = source.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
        var echoes = at20.Manifest.Layers.Where(layer => !originalIds.Contains(layer.Id)).ToArray();
        Assert.Equal(4, echoes.Length);
        Assert.Equal(new[] { new PointD(40, 20), new PointD(60, 20), new PointD(70, 30), new PointD(70, 50) }, echoes.Select(layer => layer.Transform.Center));
        Assert.All(echoes, layer => Assert.Same(source.Images[star.Id], at20.Images[layer.Id]));
        Assert.True(echoes[0].Opacity < echoes[^1].Opacity);
        Assert.Equal(before, ManifestJson.Serialize(source.Manifest));
        Assert.Equal(at20.Manifest.Layers.Select(layer => layer.Id), AnimationEvaluator.Evaluate(source, 20).Manifest.Layers.Select(layer => layer.Id));
    }

    [Fact]
    public void SteppedShakeIsRepeatableAndOneUndoRestoresTheEditableRecipe()
    {
        var doc = EditorDocument.Create(80, 60); var star = doc.ImportImage(Opaque(8, 8), "Star");
        var recipe = new LayerMotionEffects { Shake = new() { FrameStep = 2, Seed = 79, Rotation = 3 } };
        Assert.True(doc.SetLayerMotionEffects(star.Id, recipe));
        Assert.Equal(21, doc.Snapshot.Manifest.Version);
        var at10 = AnimationEvaluator.Evaluate(doc.Snapshot, 10).Manifest.Layers.Single(layer => layer.Id == star.Id).Transform;
        Assert.Equal(at10, AnimationEvaluator.Evaluate(doc.Snapshot, 11).Manifest.Layers.Single(layer => layer.Id == star.Id).Transform);
        _ = AnimationEvaluator.Evaluate(doc.Snapshot, 40);
        Assert.Equal(at10, AnimationEvaluator.Evaluate(doc.Snapshot, 10).Manifest.Layers.Single(layer => layer.Id == star.Id).Transform);
        Assert.True(doc.SetLayerMotionEffects(star.Id, recipe with { Shake = recipe.Shake! with { Seed = 80 } }));
        Assert.NotEqual(at10, AnimationEvaluator.Evaluate(doc.Snapshot, 10).Manifest.Layers.Single(layer => layer.Id == star.Id).Transform);
        doc.Undo();
        Assert.Equal(recipe, doc.Snapshot.Manifest.Timeline!.Tracks.Single().MotionEffects);
    }

    [Fact]
    public void AStationaryOrHiddenElementDoesNotGenerateEchoes()
    {
        var doc = EditorDocument.Create(80, 60); var star = doc.ImportImage(Opaque(8, 8), "Star");
        Assert.True(doc.SetLayerMotionEffects(star.Id, new() { Trail = new() }));
        var evaluated = AnimationEvaluator.Evaluate(doc.Snapshot, 40);
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, evaluated.Manifest.Layers.Count);
        Assert.Equal(new CanvasCompositor(doc.Snapshot).Render().Pixels, new CanvasCompositor(evaluated).Render().Pixels);
        doc.SetAnimationKeys(star.Id, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 10 });
        doc.SetAnimationKeys(star.Id, 60, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 70 });
        star.IsVisible = false;
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, AnimationEvaluator.Evaluate(doc.Snapshot, 40).Manifest.Layers.Count);
    }

    [Fact]
    public void InvalidParametersAndAnOlderDeclaredVersionAreRejected()
    {
        var doc = EditorDocument.Create(80, 60); var star = doc.ImportImage(Opaque(8, 8), "Star");
        var before = doc.CurrentHistoryId;
        Assert.False(doc.SetLayerMotionEffects(star.Id, new() { Shake = new() { Frequency = double.NaN } }));
        Assert.False(doc.SetLayerMotionEffects(star.Id, new() { Trail = new() { Samples = 33 } }));
        Assert.Equal(before, doc.CurrentHistoryId);
        Assert.True(doc.SetLayerMotionEffects(star.Id, new() { Shake = new(), Trail = new() }));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        doc.Snapshot.Manifest.Version = 20;
        Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(doc.Snapshot.Manifest));
    }

    [Fact]
    public async Task SaveReopenKeepsTheStackAndTheRenderedFrame()
    {
        string path = Path.Combine(Path.GetTempPath(), "motion-fx-" + Guid.NewGuid().ToString("N") + ".comp");
        try
        {
            var doc = EditorDocument.Create(80, 60); var star = doc.ImportImage(Opaque(8, 8), "Star");
            var recipe = new LayerMotionEffects { Shake = new() { Seed = 47 }, Trail = new() { Samples = 5, Taper = .5, Blend = "add" } };
            Assert.True(doc.SetLayerMotionEffects(star.Id, recipe));
            doc.SetAnimationKeys(star.Id, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 10 });
            doc.SetAnimationKeys(star.Id, 80, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 70 });
            var expected = new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, 40)).Render().Pixels;
            await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path);
            var reopened = await ProjectStore.LoadAsync(path);
            Assert.Equal(recipe, reopened.Manifest.Timeline!.Tracks.Single().MotionEffects);
            Assert.Equal(expected, new CanvasCompositor(AnimationEvaluator.Evaluate(reopened, 40)).Render().Pixels);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [Fact]
    public async Task ShadowMorphSdfInterpolatesSilhouettesUpgradesToV23AndSurvivesSaveReopen()
    {
        var doc = EditorDocument.Create(160, 100);
        // Circle-ish small block on left -> wider tall block on right
        var srcImg = new Surface(40, 40);
        for (int y = 6; y < 34; y++)
            for (int x = 6; x < 34; x++)
            {
                int p = y * srcImg.Stride + x * 4;
                srcImg.Pixels[p + 3] = 255;
            }
        var tgtImg = new Surface(70, 60);
        for (int y = 4; y < 56; y++)
            for (int x = 10; x < 60; x++)
            {
                int p = y * tgtImg.Stride + x * 4;
                tgtImg.Pixels[p] = 10; tgtImg.Pixels[p + 3] = 255;
            }
        var a = doc.ImportImage(srcImg, "JesusShadow");
        var b = doc.ImportImage(tgtImg, "HomelanderShadow");
        doc.SetVisible(b.Id, false);
        doc.SetAnimationSettings(60, 30, false);

        var recipe = new LayerMotionEffects
        {
            Morph = new LayerShadowMorphSettings
            {
                TargetLayerId = b.Id,
                StartFrame = 10,
                EndFrame = 22,
                Feather = 3,
                SilhouetteOnly = true,
                Interpolation = "smooth",
            },
        };
        Assert.True(doc.SetLayerMotionEffects(a.Id, recipe));
        Assert.Equal(23, doc.Snapshot.Manifest.Version);

        var fStart = new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, 10)).Render().Pixels;
        var fMid = new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, 16)).Render().Pixels;
        var fEnd = new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, 22)).Render().Pixels;
        Assert.NotEqual(fStart, fMid);
        Assert.NotEqual(fMid, fEnd);

        // Hard-cut mode snaps cleanly at StartFrame without intermediate SDF blending
        var hardCut = new LayerMotionEffects
        {
            Morph = recipe.Morph! with { Mode = "hard_cut", StartFrame = 15, EndFrame = 16 },
        };
        Assert.True(doc.SetLayerMotionEffects(a.Id, hardCut));
        var beforeCut = new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, 14)).Render().Pixels;
        var atCut = new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, 15)).Render().Pixels;
        var afterCut = new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, 22)).Render().Pixels;
        Assert.NotEqual(beforeCut, atCut);
        Assert.Equal(atCut, afterCut);

        // Version < 23 must reject morph
        doc.Snapshot.Manifest.Version = 22;
        Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(doc.Snapshot.Manifest));
        doc.Snapshot.Manifest.Version = 23;

        string path = Path.Combine(Path.GetTempPath(), "morph-v23-" + Guid.NewGuid().ToString("N") + ".comp");
        try
        {
            await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path);
            var reopened = await ProjectStore.LoadAsync(path);
            Assert.Equal("hard_cut", reopened.Manifest.Timeline!.Tracks.First(t => t.LayerId == a.Id).MotionEffects!.Morph!.Mode);
            Assert.Equal(beforeCut, new CanvasCompositor(AnimationEvaluator.Evaluate(reopened, 14)).Render().Pixels);
            Assert.Equal(atCut, new CanvasCompositor(AnimationEvaluator.Evaluate(reopened, 15)).Render().Pixels);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [Fact]
    public void VfxPresetsApplyCleanSingleUndoRecipesForAllCompoundEffects()
    {
        var doc = EditorDocument.Create(320, 180);
        var hero = doc.ImportImage(Opaque(40, 60), "Hero");
        var title = doc.AddTextLayer(new LayerTextStyle { Content = "PROPHET", FontSize = 48 }, new PointD(80, 70))!;

        Assert.True(VfxPresetLibrary.ApplyKineticTitleSlam(doc, title.Id, 6));
        Assert.NotNull(doc.Snapshot.Manifest.Timeline!.Tracks.First(t => t.LayerId == title.Id).MotionEffects?.Shake);
        Assert.True(doc.Undo());
        Assert.Null(doc.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(t => t.LayerId == title.Id)?.MotionEffects);

        var waveLayer = VfxPresetLibrary.ApplyHeroFloatBillow(doc, hero.Id, 18);
        Assert.NotNull(waveLayer);
        Assert.Equal(AdjustmentKind.ClothWave, waveLayer!.Adjustment?.Kind);
        Assert.Equal(hero.Id, waveLayer.MaskSourceId);

        var flash = VfxPresetLibrary.ApplyImpactFlashCut(doc, 12);
        Assert.NotNull(flash);
        Assert.Equal(AdjustmentKind.CrossFlash, flash!.Adjustment?.Kind);

        var laser = VfxPresetLibrary.ApplyLaserEyeBurst(doc, 0.35, 0.4, 2, 20, 12);
        Assert.NotNull(laser);
        Assert.Equal(AdjustmentKind.CrossFlash, laser!.Adjustment?.Kind);
        Assert.Equal(2, laser.Adjustment!.CrossFlashSettings!.Rays);

        var starGroup = VfxPresetLibrary.ApplyStarMeteorTrail(doc, "Star Meteor Trail", 4, 36);
        Assert.NotNull(starGroup);
        Assert.True(starGroup!.IsGroupOrFalse);
        var children = doc.Snapshot.Manifest.Layers.Where(l => l.ParentId == starGroup.Id).ToArray();
        Assert.Equal(8, children.Length);
        var midEval = AnimationEvaluator.Evaluate(doc.Snapshot, 12);
        var rendered = new CanvasCompositor(midEval).Render().Pixels;
        Assert.Contains(rendered, b => b > 200);

        // Sprint 1A MV presets: BeatZoomPump, ComicTitleCard, CrimsonNoirGrade
        Assert.True(VfxPresetLibrary.ApplyBeatZoomPump(doc, hero.Id, new[] { 10, 25, 40 }, peakScale: 1.18, settleFrames: 5));
        var track = doc.Snapshot.Manifest.Timeline!.Tracks.First(t => t.LayerId == hero.Id);
        Assert.Contains(track.ScaleX, k => k.Frame == 25 && Math.Abs(k.Value - 1.18) < 1e-4);

        var cardId = VfxPresetLibrary.ApplyComicTitleCard(doc, "FALSE GOD", "VOUGHT", 5, 35, "noir");
        Assert.NotNull(cardId);
        var cardEval = AnimationEvaluator.Evaluate(doc.Snapshot, 15);
        Assert.Contains(new CanvasCompositor(cardEval).Render().Pixels, b => b > 200);

        var grade = VfxPresetLibrary.ApplyCrimsonNoirGrade(doc, 0, 30, crimsonHighlights: true);
        Assert.NotNull(grade);
        Assert.Equal(AdjustmentKind.GradientMap, grade!.Adjustment?.Kind);
    }

    [Fact]
    public void AudioBeatDetectorFindsDrumImpulsesAndDropsDeterministically()
    {
        int sr = 22050;
        float[] mono = new float[sr * 3]; // 3 seconds
        // Synthesize 4 crisp drum hits at 0.5s, 1.0s, 1.5s, 2.0s (2.0s is a louder drop)
        double[] hitTimes = [0.5, 1.0, 1.5, 2.0];
        for (int h = 0; h < hitTimes.Length; h++)
        {
            int start = (int)(hitTimes[h] * sr);
            float amp = h == 3 ? 0.95f : 0.45f;
            for (int i = 0; i < 1200 && start + i < mono.Length; i++)
                mono[start + i] = amp * MathF.Exp(-i / 250f) * MathF.Sin(i * 0.15f);
        }
        var beats = AudioBeatDetector.DetectFromMonoSamples(mono, sr, fps: 30, maxFrames: 90);
        Assert.True(beats.Count >= 3);
        Assert.Contains(beats, b => Math.Abs(b.Frame - 60) <= 2 && b.IsDrop);
    }
}
