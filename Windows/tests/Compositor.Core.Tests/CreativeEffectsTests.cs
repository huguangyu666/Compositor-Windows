using System.Text.Json.Nodes;
using Xunit;

namespace Compositor.Core.Tests;

public sealed class CreativeEffectsTests
{
    [Theory]
    [InlineData(AdjustmentKind.Bloom)]
    [InlineData(AdjustmentKind.ChromaticAberration)]
    [InlineData(AdjustmentKind.CameraShake)]
    public void AddingAnEffectUpgradesInOneUndoAndOldVersionsRejectIt(AdjustmentKind kind)
    {
        var doc = EditorDocument.Create(32, 24); var layer = doc.AddAdjustment(kind);
        Assert.Equal(17, doc.Snapshot.Manifest.Version); ProjectValidator.Validate(doc.Snapshot.Manifest);
        doc.Snapshot.Manifest.Version = 16;
        Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(doc.Snapshot.Manifest));
        doc.Snapshot.Manifest.Version = 17;
        Assert.True(doc.Undo()); Assert.Equal(11, doc.Snapshot.Manifest.Version); Assert.Single(doc.Snapshot.Manifest.Layers);
        Assert.True(doc.Redo()); Assert.Equal(kind, doc.Snapshot.Manifest.Layers.Single(l => l.Id == layer.Id).Adjustment!.Kind);
    }

    [Fact]
    public void BloomExtractsHighlightsAndSpreadsColorWithoutChangingDarkUniformPixels()
    {
        var dark = new Surface(128, 96); for (int i = 0; i < dark.Pixels.Length; i += 4) { dark.Pixels[i] = dark.Pixels[i + 1] = dark.Pixels[i + 2] = 24; dark.Pixels[i + 3] = 255; }
        var adjustment = new LayerAdjustment { Kind = AdjustmentKind.Bloom, BloomSettings = new() { Strength = 2, Radius = 12, Threshold = .4 } };
        var unchanged = dark.Clone(); AdjustmentEngine.Apply(adjustment, dark, 0, 0, 128, 96); Assert.Equal(unchanged.Pixels, dark.Pixels);
        for (int y = 44; y < 52; y++) for (int x = 60; x < 68; x++) { int p = y * dark.Stride + x * 4; dark.Pixels[p] = 255; dark.Pixels[p + 1] = 230; dark.Pixels[p + 2] = 150; }
        AdjustmentEngine.Apply(adjustment, dark, 0, 0, 128, 96);
        Assert.True(dark.Pixels[48 * dark.Stride + 73 * 4] > 24, "Highlights must produce a continuous halo outside their source.");
        Assert.True(dark.Pixels[48 * dark.Stride + 73 * 4] > dark.Pixels[48 * dark.Stride + 73 * 4 + 2]);
    }

    [Theory]
    [InlineData(AdjustmentKind.Bloom)]
    [InlineData(AdjustmentKind.ChromaticAberration)]
    [InlineData(AdjustmentKind.CameraShake)]
    public void ZeroStrengthIsAnExactIdentityAndTransparentEdgesStayPremultiplied(AdjustmentKind kind)
    {
        var image = new Surface(80, 60); for (int y = 20; y < 40; y++) for (int x = 30; x < 50; x++) { int p = y * image.Stride + x * 4; image.Pixels[p] = 128; image.Pixels[p + 1] = 70; image.Pixels[p + 3] = 128; }
        var source = image.Clone(); var adjustment = new LayerAdjustment { Kind = kind };
        AdjustmentEngine.Apply(adjustment.AtEffectFrame(0, 1), image, 0, 0, 80, 60); Assert.Equal(source.Pixels, image.Pixels);
        AdjustmentEngine.Apply(adjustment, image, 0, 0, 80, 60); Assert.NotEqual(source.Pixels, image.Pixels);
        for (int i = 0; i < image.Pixels.Length; i += 4) for (int c = 0; c < 3; c++) Assert.True(image.Pixels[i + c] <= image.Pixels[i + 3]);
    }

    [Fact]
    public void EffectStrengthAndShakeTimeEvaluateWithoutMutatingSavedParameters()
    {
        var doc = EditorDocument.Create(32, 24); var layer = doc.AddAdjustment(AdjustmentKind.CameraShake);
        doc.SetAnimationSettings(60, 30, true);
        Assert.True(doc.SetAnimationKeys(layer.Id, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 0 }));
        Assert.True(doc.SetAnimationKeys(layer.Id, 30, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 20 }));
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        var at15 = AnimationEvaluator.Evaluate(doc.CaptureSave().Snapshot, 15).Manifest.Layers.Single(l => l.Id == layer.Id).Adjustment!;
        Assert.Equal(10, at15.EffectAmount); Assert.Equal(.5, at15.EffectTime);
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.False(doc.SetAnimationKeys(doc.Snapshot.Manifest.Layers[0].Id, 1, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 2 }));
        var pose = CreativeEffectRenderer.ShakePose(at15);
        Assert.Equal(pose, CreativeEffectRenderer.ShakePose(at15));
        Assert.NotEqual(pose, CreativeEffectRenderer.ShakePose(at15.AtEffectFrame(10, .6)));
    }

    [Theory]
    [InlineData(AdjustmentKind.Bloom)]
    [InlineData(AdjustmentKind.ChromaticAberration)]
    [InlineData(AdjustmentKind.CameraShake)]
    public async Task SaveReopenPreservesEffectsAndTheirAnimatedPixels(AdjustmentKind kind)
    {
        string path = Path.Combine(Path.GetTempPath(), "creative-" + Guid.NewGuid().ToString("N") + ".comp");
        try
        {
            var doc = EditorDocument.Create(80, 60); var id = doc.Snapshot.Manifest.Layers[0].Id;
            doc.FillPixels(id, 12, 18, 24); var source = new Surface(20, 20); Array.Fill(source.Pixels, (byte)255); doc.ImportImage(source, "Highlight");
            var layer = doc.AddAdjustment(kind); doc.SetAnimationSettings(60, 30, false);
            Assert.True(doc.SetAnimationKeys(layer.Id, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 0 }));
            Assert.True(doc.SetAnimationKeys(layer.Id, 59, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = kind == AdjustmentKind.Bloom ? 2 : 20 }));
            var expected = new CanvasCompositor(AnimationEvaluator.Evaluate(doc.CaptureSave().Snapshot, 23)).Render().Pixels;
            await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path); var loaded = await ProjectStore.LoadAsync(path);
            Assert.Equal(expected, new CanvasCompositor(AnimationEvaluator.Evaluate(loaded, 23)).Render().Pixels);
            Assert.Equal(17, loaded.Manifest.Version);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [Fact]
    public void InvalidParametersAndBloomKeysAreRefusedWithoutHistory()
    {
        Assert.False(new LayerAdjustment { Kind = AdjustmentKind.Bloom, BloomSettings = new() { Strength = double.NaN } }.IsValid);
        Assert.False(new LayerAdjustment { Kind = AdjustmentKind.CameraShake, CameraShakeSettings = new() { Frequency = 0 } }.IsValid);
        Assert.False(new LayerAdjustment { Kind = AdjustmentKind.ChromaticAberration, ChromaticAberrationSettings = new() { Amount = -1 } }.IsValid);
        var doc = EditorDocument.Create(32, 24); var layer = doc.AddAdjustment(AdjustmentKind.Bloom); doc.SetAnimationSettings(60, 30, false);
        var history = doc.CurrentHistoryId;
        Assert.False(doc.SetAnimationKeys(layer.Id, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 6 }));
        Assert.Equal(history, doc.CurrentHistoryId);
    }

    [Fact]
    public void ShakeZoomApproachesIdentityAsAnimatedAmountApproachesZero()
    {
        var adjustment = new LayerAdjustment { Kind = AdjustmentKind.CameraShake, CameraShakeSettings = new() { Amount = .001, Zoom = 1.1 } };
        Assert.True(Math.Abs(CreativeEffectRenderer.ShakePose(adjustment).Zoom - 1) < .0001,
            "Animating shake from zero must not suddenly jump to the full edge zoom.");
    }

    [Fact]
    public void BloomManifestRoundTripPreservesItsEditableParameters()
    {
        var doc = EditorDocument.Create(32, 24); doc.AddAdjustment(AdjustmentKind.Exposure);
        var node = JsonNode.Parse(ManifestJson.Serialize(doc.Snapshot.Manifest))!; node["version"] = 17;
        var adjustment = node["layers"]![1]!["adjustment"]!;
        adjustment["kind"] = "Bloom"; adjustment["bloomSettings"] = new JsonObject { ["strength"] = 1.5, ["radius"] = 24, ["threshold"] = .4 };
        var loaded = ManifestJson.Deserialize(node.ToJsonString());
        var roundTrip = JsonNode.Parse(ManifestJson.Serialize(loaded))!;
        Assert.Equal(1.5, roundTrip["layers"]![1]!["adjustment"]!["bloomSettings"]!["strength"]!.GetValue<double>());
        ProjectValidator.Validate(loaded);
    }

    [Theory]
    [InlineData(AdjustmentKind.GlitchSlash)]
    [InlineData(AdjustmentKind.MangaShutter)]
    [InlineData(AdjustmentKind.RadialErupt)]
    [InlineData(AdjustmentKind.CrossFlash)]
    [InlineData(AdjustmentKind.ClothWave)]
    [InlineData(AdjustmentKind.ComicFrame)]
    public async Task ExtendedCreativeEffectsUpgradeToV23ObeyIdentityAndRoundTripPixels(AdjustmentKind kind)
    {
        var image = new Surface(128, 96);
        for (int y = 16; y < 80; y++)
            for (int x = 20; x < 108; x++)
            {
                int p = y * image.Stride + x * 4;
                image.Pixels[p] = 160; image.Pixels[p + 1] = 110; image.Pixels[p + 2] = 75; image.Pixels[p + 3] = 220;
            }
        var baseline = image.Clone();
        var identityAdj = new LayerAdjustment { Kind = kind };
        AdjustmentEngine.Apply(identityAdj.AtEffectFrame(0, 0.5), image, 0, 0, 128, 96);
        Assert.Equal(baseline.Pixels, image.Pixels);

        AdjustmentEngine.Apply(identityAdj.AtEffectFrame(55, 0.7), image, 0, 0, 128, 96);
        Assert.NotEqual(baseline.Pixels, image.Pixels);
        for (int i = 0; i < image.Pixels.Length; i += 4)
            for (int c = 0; c < 3; c++)
                Assert.True(image.Pixels[i + c] <= image.Pixels[i + 3]);

        string path = Path.Combine(Path.GetTempPath(), "creative-v23-" + Guid.NewGuid().ToString("N") + ".comp");
        try
        {
            var doc = EditorDocument.Create(128, 96);
            doc.ImportImage(baseline, "Hero");
            var fx = doc.AddAdjustment(kind);
            Assert.Equal(23, doc.Snapshot.Manifest.Version);
            doc.Snapshot.Manifest.Version = 22;
            Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(doc.Snapshot.Manifest));
            doc.Snapshot.Manifest.Version = 23;
            doc.SetAnimationSettings(60, 30, false);
            Assert.True(doc.SetAnimationKeys(fx.Id, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 0 }));
            Assert.True(doc.SetAnimationKeys(fx.Id, 30, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 60 }));

            var expected = new CanvasCompositor(AnimationEvaluator.Evaluate(doc.CaptureSave().Snapshot, 20)).Render().Pixels;
            await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path);
            var loaded = await ProjectStore.LoadAsync(path);
            Assert.Equal(23, loaded.Manifest.Version);
            Assert.Equal(expected, new CanvasCompositor(AnimationEvaluator.Evaluate(loaded, 20)).Render().Pixels);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [Theory]
    [InlineData(AdjustmentKind.SpeedLines)]
    [InlineData(AdjustmentKind.Halftone)]
    [InlineData(AdjustmentKind.VhsCrt)]
    [InlineData(AdjustmentKind.RadialZoomBlur)]
    public async Task Wave2CreativeEffectsUpgradeToV24ObeyIdentityAndRoundTripPixels(AdjustmentKind kind)
    {
        var image = new Surface(128, 96);
        for (int y = 12; y < 84; y++)
            for (int x = 16; x < 112; x++)
            {
                int p = y * image.Stride + x * 4;
                byte r = (byte)(60 + (x * 160 / 128));
                byte g = (byte)(40 + (y * 140 / 96));
                byte b = (byte)(180 - (x * 100 / 128));
                image.Pixels[p] = r; image.Pixels[p + 1] = g; image.Pixels[p + 2] = b; image.Pixels[p + 3] = 230;
            }
        var baseline = image.Clone();
        var identityAdj = new LayerAdjustment { Kind = kind };
        AdjustmentEngine.Apply(identityAdj.AtEffectFrame(0, 0.5), image, 0, 0, 128, 96);
        Assert.Equal(baseline.Pixels, image.Pixels);

        AdjustmentEngine.Apply(identityAdj.AtEffectFrame(70, 0.7), image, 0, 0, 128, 96);
        Assert.NotEqual(baseline.Pixels, image.Pixels);
        for (int i = 0; i < image.Pixels.Length; i += 4)
            for (int c = 0; c < 3; c++)
                Assert.True(image.Pixels[i + c] <= image.Pixels[i + 3]);

        // Also test alternate mode for dual-mode effects (Parallel SpeedLines & CMYK Halftone)
        if (kind == AdjustmentKind.SpeedLines)
        {
            var alt = baseline.Clone();
            var altAdj = new LayerAdjustment { Kind = kind, SpeedLinesSettings = new SpeedLinesSettings { Mode = 1, Strength = 80 } };
            AdjustmentEngine.Apply(altAdj.AtEffectFrame(80, 0.4), alt, 0, 0, 128, 96);
            Assert.NotEqual(baseline.Pixels, alt.Pixels);
        }
        else if (kind == AdjustmentKind.Halftone)
        {
            var alt = baseline.Clone();
            var altAdj = new LayerAdjustment { Kind = kind, HalftoneSettings = new HalftoneSettings { Mode = 1, Strength = 85 } };
            AdjustmentEngine.Apply(altAdj.AtEffectFrame(85, 0.4), alt, 0, 0, 128, 96);
            Assert.NotEqual(baseline.Pixels, alt.Pixels);
        }

        string path = Path.Combine(Path.GetTempPath(), "creative-v24-" + Guid.NewGuid().ToString("N") + ".comp");
        try
        {
            var doc = EditorDocument.Create(128, 96);
            doc.ImportImage(baseline, "Hero");
            var fx = doc.AddAdjustment(kind);
            Assert.Equal(24, doc.Snapshot.Manifest.Version);
            doc.Snapshot.Manifest.Version = 23;
            Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(doc.Snapshot.Manifest));
            doc.Snapshot.Manifest.Version = 24;
            doc.SetAnimationSettings(60, 30, false);
            Assert.True(doc.SetAnimationKeys(fx.Id, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 0 }));
            Assert.True(doc.SetAnimationKeys(fx.Id, 30, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 75 }));

            var expected = new CanvasCompositor(AnimationEvaluator.Evaluate(doc.CaptureSave().Snapshot, 20)).Render().Pixels;
            await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path);
            var loaded = await ProjectStore.LoadAsync(path);
            Assert.Equal(24, loaded.Manifest.Version);
            Assert.Equal(expected, new CanvasCompositor(AnimationEvaluator.Evaluate(loaded, 20)).Render().Pixels);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [Theory]
    [InlineData(AdjustmentKind.InkOutline)]
    [InlineData(AdjustmentKind.FilmBurn)]
    [InlineData(AdjustmentKind.PixelSort)]
    [InlineData(AdjustmentKind.SplitScreen)]
    public async Task Wave3CreativeEffectsUpgradeToV25ObeyIdentityAndRoundTripPixels(AdjustmentKind kind)
    {
        // InkOutline needs a transparent border to grow a sticker outline into, and PixelSort
        // needs bright runs that are not already in luminance order. The other effects use the
        // same cutout so one image covers every Wave 3 behaviour.
        var baseline = kind == AdjustmentKind.PixelSort ? BlockRamp(vertical: false) : Cutout();
        var image = baseline.Clone();
        var identity = new LayerAdjustment { Kind = kind };
        AdjustmentEngine.Apply(identity.AtEffectFrame(0, .5), image, 0, 0, 128, 96);
        Assert.Equal(baseline.Pixels, image.Pixels);

        double activeAmount = kind switch
        {
            AdjustmentKind.InkOutline => 12,
            AdjustmentKind.FilmBurn => 80,
            AdjustmentKind.PixelSort => 70,
            _ => 10,
        };
        AdjustmentEngine.Apply(identity.AtEffectFrame(activeAmount, .7), image, 0, 0, 128, 96);
        Assert.NotEqual(baseline.Pixels, image.Pixels);
        AssertPremultiplied(image);

        if (kind == AdjustmentKind.InkOutline)
        {
            // (64, 8) sits four pixels above the cutout's opaque interior, so only a grown
            // outline can paint it.
            int outside = 8 * image.Stride + 64 * 4;
            Assert.Equal((byte)0, baseline.Pixels[outside + 3]);
            Assert.True(image.Pixels[outside + 3] > 0, "The outline must grow into the transparent border.");
        }
        else if (kind == AdjustmentKind.PixelSort)
        {
            var columns = BlockRamp(vertical: true);
            var portrait = columns.Clone();
            AdjustmentEngine.Apply(new LayerAdjustment { Kind = kind, PixelSortSettings = new PixelSortSettings { Strength = 70, Vertical = true } },
                portrait, 0, 0, 128, 96);
            Assert.NotEqual(columns.Pixels, portrait.Pixels);
            AssertPremultiplied(portrait);
        }
        else if (kind == AdjustmentKind.SplitScreen)
        {
            var flat = Flat();
            foreach (int panels in new[] { 2, 3 })
            {
                var divided = flat.Clone();
                AdjustmentEngine.Apply(new LayerAdjustment { Kind = kind, SplitScreenSettings = new SplitScreenSettings { Thickness = 12, Panels = panels } },
                    divided, 0, 0, 128, 96);
                Assert.NotEqual(flat.Pixels, divided.Pixels);
                AssertPremultiplied(divided);
            }
        }

        string path = Path.Combine(Path.GetTempPath(), "creative-v25-" + Guid.NewGuid().ToString("N") + ".comp");
        try
        {
            var doc = EditorDocument.Create(128, 96);
            doc.ImportImage(baseline, "Hero");
            var untouched = new CanvasCompositor(doc.CaptureSave().Snapshot).Render().Pixels;
            var fx = doc.AddAdjustment(kind);
            Assert.Equal(25, doc.Snapshot.Manifest.Version);
            doc.Snapshot.Manifest.Version = 24;
            Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(doc.Snapshot.Manifest));
            doc.Snapshot.Manifest.Version = 25;

            double peak = kind switch
            {
                AdjustmentKind.InkOutline => 30,
                AdjustmentKind.FilmBurn => 90,
                AdjustmentKind.PixelSort => 75,
                _ => 30,
            };
            Assert.True(doc.MutateAdjustment(fx.Id, adjustment => ConfigureWave3(adjustment, kind, peak)));
            Assert.True(doc.SetAnimationSettings(60, 30, false));
            Assert.True(doc.SetAnimationKeys(fx.Id, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 0 }));
            Assert.True(doc.SetAnimationKeys(fx.Id, 30, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = peak }));

            // Zero keys still render the untouched composite through the effect layer, and the
            // interpolated frame uses the same amount the timeline reports.
            var zero = new CanvasCompositor(AnimationEvaluator.Evaluate(doc.CaptureSave().Snapshot, 0)).Render().Pixels;
            Assert.Equal(untouched, zero);
            var evaluated = AnimationEvaluator.Evaluate(doc.CaptureSave().Snapshot, 20);
            var animated = evaluated.Manifest.Layers.Single(layer => layer.Id == fx.Id).Adjustment!;
            Assert.Equal(peak * 2.0 / 3.0, animated.EffectAmount, 6);
            var expected = new CanvasCompositor(evaluated).Render().Pixels;
            Assert.NotEqual(untouched, expected);

            await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path);
            var loaded = await ProjectStore.LoadAsync(path);
            Assert.Equal(25, loaded.Manifest.Version);
            var restored = loaded.Manifest.Layers.Single(layer => layer.Id == fx.Id).Adjustment!;
            Assert.Equal(kind, restored.Kind);
            Assert.Equal(peak, restored.EffectAmount, 6);
            Assert.Equal(expected, new CanvasCompositor(AnimationEvaluator.Evaluate(loaded, 20)).Render().Pixels);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    /// <summary>A transparent-bordered cutout whose opaque interior has bright, unsorted runs.</summary>
    private static Surface Cutout()
    {
        var image = new Surface(128, 96);
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
            {
                if (x < 16 || x >= image.Width - 16 || y < 12 || y >= image.Height - 12) continue;
                int noise = (x * 73 + y * 151 + x * y % 61) & 0xFF;
                int index = y * image.Stride + x * 4;
                image.Pixels[index] = (byte)(20 + (noise * 3 + 40) % 230);
                image.Pixels[index + 1] = (byte)(20 + (noise * 5 + 70) % 230);
                image.Pixels[index + 2] = (byte)(20 + (noise * 7 + 100) % 230);
                image.Pixels[index + 3] = 255;
            }
        return image;
    }

    /// <summary>A bright ramp that descends inside 16-pixel blocks, so sorting must reorder it.</summary>
    private static Surface BlockRamp(bool vertical)
    {
        var image = new Surface(128, 96);
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
            {
                int block = (vertical ? y : x) % 16;
                byte value = (byte)(235 - block * 6);
                int index = y * image.Stride + x * 4;
                image.Pixels[index] = image.Pixels[index + 1] = image.Pixels[index + 2] = value;
                image.Pixels[index + 3] = 255;
            }
        return image;
    }

    private static Surface Flat()
    {
        var image = new Surface(128, 96);
        for (int index = 0; index < image.Pixels.Length; index += 4)
        {
            image.Pixels[index] = image.Pixels[index + 1] = image.Pixels[index + 2] = 120;
            image.Pixels[index + 3] = 255;
        }
        return image;
    }

    private static void AssertPremultiplied(Surface surface)
    {
        for (int index = 0; index < surface.Pixels.Length; index += 4)
            for (int channel = 0; channel < 3; channel++)
                Assert.True(surface.Pixels[index + channel] <= surface.Pixels[index + 3]);
    }

    private static void ConfigureWave3(LayerAdjustment adjustment, AdjustmentKind kind, double peak)
    {
        switch (kind)
        {
            case AdjustmentKind.InkOutline:
                adjustment.InkOutlineSettings = new InkOutlineSettings
                {
                    Thickness = peak, Softness = .25, OuterOnly = false,
                    Color = new AdjustmentColor(.12, .55, .88),
                };
                break;
            case AdjustmentKind.FilmBurn:
                adjustment.FilmBurnSettings = new FilmBurnSettings
                {
                    Strength = peak, Progress = 60, Seed = 7,
                    ColorA = new AdjustmentColor(.95, .2, .1), ColorB = new AdjustmentColor(1, .7, .2),
                };
                break;
            case AdjustmentKind.PixelSort:
                adjustment.PixelSortSettings = new PixelSortSettings
                {
                    Strength = peak, Threshold = .5, MaxLength = 48, Reverse = true,
                };
                break;
            default:
                adjustment.SplitScreenSettings = new SplitScreenSettings
                {
                    Thickness = peak, Panels = 3, AngleDeg = 20, Offset = .1,
                    DividerColor = new AdjustmentColor(.05, .05, .08), AccentColor = new AdjustmentColor(.9, .1, .15),
                };
                break;
        }
    }
}
