using Xunit;

namespace Compositor.Core.Tests;

public sealed class PuppetPresetLibraryTests
{
    private static Surface TestCharacter(int w = 160, int h = 160)
    {
        var s = new Surface(w, h);
        for (int y = 20; y < h - 20; y++)
            for (int x = 28; x < w - 28; x++)
            {
                int p = y * s.Stride + x * 4;
                s.Pixels[p] = (byte)((x * 220) / w);
                s.Pixels[p + 1] = (byte)((y * 190) / h);
                s.Pixels[p + 2] = 180;
                s.Pixels[p + 3] = 255;
            }
        return s;
    }

    [Fact]
    public async Task AllFourPuppetPresetsApplyValidateDeformAndUndoCleanly()
    {
        var doc = EditorDocument.Create(160, 160);
        var hero = doc.ImportImage(TestCharacter(), "Hero");

        Assert.True(PuppetPresetLibrary.ApplyHeroBreathing(doc, hero.Id, 0, 60, 14));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.Undo());
        Assert.Null(doc.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(t => t.LayerId == hero.Id)?.Mesh);

        Assert.True(PuppetPresetLibrary.ApplyArmRaise(doc, hero.Id, 0, 20, 60, 48));
        var f0 = new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, 0)).Render().Pixels;
        var fPeak = new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, 20)).Render().Pixels;
        Assert.NotEqual(f0, fPeak);

        Assert.True(PuppetPresetLibrary.ApplyEyeWidenSnap(doc, hero.Id, 0, 8, 40, 18));
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        Assert.True(PuppetPresetLibrary.ApplyCapeWhip(doc, hero.Id, 0, 60, 32));
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        string path = Path.Combine(Path.GetTempPath(), "puppet-presets-" + Guid.NewGuid().ToString("N") + ".comp");
        try
        {
            var expected = new CanvasCompositor(AnimationEvaluator.Evaluate(doc.CaptureSave().Snapshot, 15)).Render().Pixels;
            await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path);
            var loaded = await ProjectStore.LoadAsync(path);
            Assert.Equal(expected, new CanvasCompositor(AnimationEvaluator.Evaluate(loaded, 15)).Render().Pixels);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
