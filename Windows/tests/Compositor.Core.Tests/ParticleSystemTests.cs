using System.Diagnostics;
using Xunit;

namespace Compositor.Core.Tests;

[CollectionDefinition("Particle system performance", DisableParallelization = true)]
public sealed class ParticleSystemPerformanceCollection { }

[Collection("Particle system performance")]
public sealed class ParticleSystemTests
{
    private const int Presets = 6;

    /// <summary>
    /// A premultiplied backdrop whose alpha ramps left to right, so a splat is exercised both on
    /// transparent pixels and on nearly opaque ones in the same frame.
    /// </summary>
    private static Surface Backdrop(int width = 320, int height = 200)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                byte alpha = (byte)(40 + x * 180 / Math.Max(1, width - 1));
                int index = y * surface.Stride + x * 4;
                surface.Pixels[index] = (byte)(alpha / 4);
                surface.Pixels[index + 1] = (byte)(alpha / 5);
                surface.Pixels[index + 2] = (byte)(alpha / 3);
                surface.Pixels[index + 3] = alpha;
            }
        return surface;
    }

    private static LayerAdjustment Effect(ParticleSystemSettings settings) =>
        new() { Kind = AdjustmentKind.ParticleSystem, ParticleSystemSettings = settings };

    private static Surface Render(Surface surface, double strength, double time, ParticleSystemSettings settings) =>
        Apply(surface, Effect(settings), strength, time, 0, 0, surface.Width, surface.Height);

    private static Surface Apply(Surface surface, LayerAdjustment adjustment, double strength, double time,
        int x0, int y0, int x1, int y1)
    {
        AdjustmentEngine.Apply(adjustment.AtEffectFrame(strength, time), surface, x0, y0, x1, y1);
        return surface;
    }

    private static int Difference(byte[] left, byte[] right)
    {
        int changed = 0;
        for (int i = 0; i < left.Length; i++) if (left[i] != right[i]) changed++;
        return changed;
    }

    private static void AssertPremultiplied(Surface surface)
    {
        for (int index = 0; index < surface.Pixels.Length; index += 4)
            for (int channel = 0; channel < 3; channel++)
                Assert.True(surface.Pixels[index + channel] <= surface.Pixels[index + 3],
                    $"Pixel {index / 4} channel {channel} is not premultiplied.");
    }

    [Fact]
    public void ZeroStrengthIsAnExactIdentityAndTheDefaultPaintsParticles()
    {
        var baseline = Backdrop();
        var identity = Render(Backdrop(), 0, 1.3, new ParticleSystemSettings());
        Assert.Equal(baseline.Pixels, identity.Pixels);

        var painted = Render(Backdrop(), 85, 1.3, new ParticleSystemSettings());
        Assert.True(Difference(baseline.Pixels, painted.Pixels) > 200, "The default settings must paint a visible field.");
        AssertPremultiplied(painted);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void EveryPresetRendersDistinctPremultipliedParticles(int preset)
    {
        var baseline = Backdrop();
        var settings = new ParticleSystemSettings { Preset = preset, Seed = 31 };
        var rendered = Render(Backdrop(), 85, .9, settings);
        Assert.True(Difference(baseline.Pixels, rendered.Pixels) > 150, $"Preset {preset} painted too little.");
        AssertPremultiplied(rendered);
    }

    [Fact]
    public void AllSixPresetsDifferFromEachOther()
    {
        var results = new Dictionary<int, byte[]>();
        for (int preset = 0; preset < Presets; preset++)
            results[preset] = Render(Backdrop(), 85, .9, new ParticleSystemSettings { Preset = preset, Seed = 7 }).Pixels.ToArray();
        for (int left = 0; left < Presets; left++)
            for (int right = left + 1; right < Presets; right++)
                Assert.True(Difference(results[left], results[right]) > 40,
                    $"Presets {left} and {right} render the same field; each preset needs its own silhouette and motion.");
    }

    [Fact]
    public void TheSameEffectTimeIsBitIdenticalAndAnotherTimeMovesTheParticles()
    {
        var settings = new ParticleSystemSettings { Preset = 5, Count = 220, Seed = 12 };
        var first = Render(Backdrop(), 85, .7, settings);
        // A separate, freshly built settings instance proves nothing is cached or stateful.
        var second = Render(Backdrop(), 85, .7, new ParticleSystemSettings { Preset = 5, Count = 220, Seed = 12 });
        Assert.Equal(first.Pixels, second.Pixels);

        var later = Render(Backdrop(), 85, 1.4, settings);
        Assert.True(Difference(first.Pixels, later.Pixels) > 400, "Particles must travel as the effect time advances.");
    }

    [Fact]
    public void RenderingASubregionMatchesThatPartOfTheFullFrame()
    {
        var settings = new ParticleSystemSettings { Preset = 3, Count = 180, Seed = 4 };
        var baseline = Backdrop();
        var full = Render(baseline.Clone(), 85, .6, settings);
        var partial = Backdrop();
        Apply(partial, Effect(settings), 85, .6, 64, 40, 224, 168);

        for (int y = 0; y < full.Height; y++)
            for (int x = 0; x < full.Width; x++)
            {
                int index = y * full.Stride + x * 4;
                bool inside = x >= 64 && x < 224 && y >= 40 && y < 168;
                if (!inside)
                {
                    for (int channel = 0; channel < 4; channel++)
                        Assert.Equal(baseline.Pixels[index + channel], partial.Pixels[index + channel]);
                    continue;
                }
                for (int channel = 0; channel < 4; channel++)
                    Assert.Equal(full.Pixels[index + channel], partial.Pixels[index + channel]);
            }
    }

    [Fact]
    public void AdditiveAndNormalBlendingBothStayPremultipliedAndLookDifferent()
    {
        var settings = new ParticleSystemSettings { Preset = 2, Count = 200, Seed = 21 };
        var additive = Render(Backdrop(), 85, 1.1, settings);
        var normal = Render(Backdrop(), 85, 1.1, settings with { Additive = false });
        Assert.True(Difference(additive.Pixels, normal.Pixels) > 100, "The Additive switch must change the composite.");
        AssertPremultiplied(additive);
        AssertPremultiplied(normal);
    }

    [Fact]
    public void LifecycleColorAndGeometrySettingsAreReflectedInTheFrame()
    {
        var settings = new ParticleSystemSettings { Preset = 0, Count = 200, Seed = 3 };
        var shortLife = Render(Backdrop(), 85, .8, settings with { LifeSeconds = .4 });
        var longLife = Render(Backdrop(), 85, .8, settings with { LifeSeconds = 6 });
        Assert.True(Difference(shortLife.Pixels, longLife.Pixels) > 100, "Life must change the field.");

        var gold = new AdjustmentColor(1, .86, .42);
        var cold = new AdjustmentColor(.1, .3, 1);
        var tinted = Render(Backdrop(), 85, .8, settings with { ColorStart = cold, ColorEnd = cold });
        var warm = Render(Backdrop(), 85, .8, settings with { ColorStart = gold, ColorEnd = gold });
        Assert.True(Difference(tinted.Pixels, warm.Pixels) > 100, "The palette must reach the pixels.");

        var narrow = Render(Backdrop(), 85, .8, settings with { ConeDeg = 0, DirectionDeg = -90 });
        var wide = Render(Backdrop(), 85, .8, settings with { ConeDeg = 360 });
        Assert.True(Difference(narrow.Pixels, wide.Pixels) > 100, "The emission cone must change the field.");

        var still = Render(Backdrop(), 85, .8, settings with { Speed = 0, Turbulence = 0, Gravity = 0 });
        var flying = Render(Backdrop(), 85, .8, settings with { Speed = 900 });
        Assert.True(Difference(still.Pixels, flying.Pixels) > 100, "Launch speed must change the field.");
    }

    [Fact]
    public void AddingTheEffectUpgradesToVersion26AndVersion25RejectsIt()
    {
        var doc = EditorDocument.Create(96, 64);
        var layer = doc.AddAdjustment(AdjustmentKind.ParticleSystem);
        Assert.Equal(26, doc.Snapshot.Manifest.Version);
        Assert.True(doc.Snapshot.Manifest.Layers.Single(entry => entry.Id == layer.Id).Adjustment!.IsValid);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(ProjectManifest.CurrentVersion >= 26);

        doc.Snapshot.Manifest.Version = 25;
        Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(doc.Snapshot.Manifest));
        doc.Snapshot.Manifest.Version = 26;
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        // Only the settings block, without the kind, is gated too.
        var targetLayer = doc.Snapshot.Manifest.Layers.Single(entry => entry.Id == layer.Id);
        var originalAdjustment = targetLayer.Adjustment;
        targetLayer.Adjustment = new LayerAdjustment
        {
            Kind = AdjustmentKind.Bloom,
            ParticleSystemSettings = new ParticleSystemSettings(),
        };
        doc.Snapshot.Manifest.Version = 25;
        Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(doc.Snapshot.Manifest));
        doc.Snapshot.Manifest.Version = 26;
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        targetLayer.Adjustment = originalAdjustment;

        Assert.True(doc.Undo());
        Assert.Equal(11, doc.Snapshot.Manifest.Version);
        Assert.True(doc.Redo());
        Assert.Equal(26, doc.Snapshot.Manifest.Version);
        Assert.Equal(AdjustmentKind.ParticleSystem,
            doc.Snapshot.Manifest.Layers.Single(entry => entry.Id == layer.Id).Adjustment!.Kind);
    }

    [Fact]
    public async Task SaveReopenRoundTripPreservesTheSettingsAndThePixels()
    {
        string path = Path.Combine(Path.GetTempPath(), "particles-" + Guid.NewGuid().ToString("N") + ".comp");
        try
        {
            var doc = EditorDocument.Create(320, 200);
            doc.ImportImage(Backdrop(320, 200), "Hero");
            var layer = doc.AddAdjustment(AdjustmentKind.ParticleSystem);
            var authored = new ParticleSystemSettings
            {
                Strength = 72,
                Preset = 4,
                Count = 240,
                EmitterX = .35,
                EmitterY = .62,
                SpreadX = .3,
                SpreadY = .12,
                Speed = 780,
                DirectionDeg = 112,
                ConeDeg = 26,
                Gravity = 540,
                Turbulence = 96,
                Size = 7,
                LifeSeconds = 1.1,
                Glow = .35,
                Additive = false,
                ColorStart = new AdjustmentColor(.25, .8, 1),
                ColorEnd = new AdjustmentColor(.9, .2, .65),
                Seed = 4242,
            };
            Assert.True(doc.MutateAdjustment(layer.Id, adjustment => adjustment.ParticleSystemSettings = authored));
            Assert.True(doc.SetAnimationSettings(60, 30, false));
            Assert.True(doc.SetAnimationKeys(layer.Id, 0,
                new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 0 }));
            Assert.True(doc.SetAnimationKeys(layer.Id, 30,
                new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 90 }));

            var untouched = new CanvasCompositor(
                AnimationEvaluator.Evaluate(doc.CaptureSave().Snapshot, 0)).Render().Pixels;
            var animated = AnimationEvaluator.Evaluate(doc.CaptureSave().Snapshot, 20);
            Assert.Equal(60, animated.Manifest.Layers.Single(entry => entry.Id == layer.Id).Adjustment!.EffectAmount, 6);
            var expected = new CanvasCompositor(animated).Render().Pixels;
            Assert.NotEqual(untouched, expected);

            await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path);
            var loaded = await ProjectStore.LoadAsync(path);
            Assert.Equal(26, loaded.Manifest.Version);
            ProjectValidator.Validate(loaded.Manifest);

            var restored = loaded.Manifest.Layers.Single(entry => entry.Id == layer.Id).Adjustment!;
            Assert.Equal(AdjustmentKind.ParticleSystem, restored.Kind);
            var settings = restored.ParticleSystemSettings!;
            Assert.Equal(72, settings.Strength, 6);
            Assert.Equal(4, settings.Preset);
            Assert.Equal(240, settings.Count);
            Assert.Equal(.35, settings.EmitterX, 6);
            Assert.Equal(.62, settings.EmitterY, 6);
            Assert.Equal(.3, settings.SpreadX, 6);
            Assert.Equal(.12, settings.SpreadY, 6);
            Assert.Equal(780, settings.Speed, 6);
            Assert.Equal(112, settings.DirectionDeg, 6);
            Assert.Equal(26, settings.ConeDeg, 6);
            Assert.Equal(540, settings.Gravity, 6);
            Assert.Equal(96, settings.Turbulence, 6);
            Assert.Equal(7, settings.Size, 6);
            Assert.Equal(1.1, settings.LifeSeconds, 6);
            Assert.Equal(.35, settings.Glow, 6);
            Assert.False(settings.Additive);
            Assert.Equal(4242u, settings.Seed);
            Assert.True(settings.ColorStart.Equals(new AdjustmentColor(.25, .8, 1)));
            Assert.True(settings.ColorEnd.Equals(new AdjustmentColor(.9, .2, .65)));

            Assert.Equal(expected, new CanvasCompositor(AnimationEvaluator.Evaluate(loaded, 20)).Render().Pixels);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [Fact]
    public void OutOfRangeSettingsAreInvalid()
    {
        Assert.True(new ParticleSystemSettings().IsValid);
        Assert.False(new ParticleSystemSettings { Strength = double.NaN }.IsValid);
        Assert.False(new ParticleSystemSettings { Strength = 101 }.IsValid);
        Assert.False(new ParticleSystemSettings { Preset = 6 }.IsValid);
        Assert.False(new ParticleSystemSettings { Preset = -1 }.IsValid);
        Assert.False(new ParticleSystemSettings { Count = 9 }.IsValid);
        Assert.False(new ParticleSystemSettings { Count = 601 }.IsValid);
        Assert.False(new ParticleSystemSettings { EmitterX = 1.5 }.IsValid);
        Assert.False(new ParticleSystemSettings { SpreadY = -.1 }.IsValid);
        Assert.False(new ParticleSystemSettings { Speed = 1201 }.IsValid);
        Assert.False(new ParticleSystemSettings { DirectionDeg = 181 }.IsValid);
        Assert.False(new ParticleSystemSettings { ConeDeg = 361 }.IsValid);
        Assert.False(new ParticleSystemSettings { Gravity = -801 }.IsValid);
        Assert.False(new ParticleSystemSettings { Turbulence = 201 }.IsValid);
        Assert.False(new ParticleSystemSettings { Size = 1.5 }.IsValid);
        Assert.False(new ParticleSystemSettings { LifeSeconds = .1 }.IsValid);
        Assert.False(new ParticleSystemSettings { Glow = 1.1 }.IsValid);
        Assert.False(new ParticleSystemSettings { ColorStart = new AdjustmentColor(2, 0, 0) }.IsValid);

        Assert.False(Effect(new ParticleSystemSettings { Count = 4 }).IsValid);
        Assert.True(Effect(new ParticleSystemSettings()).IsValid);
    }

    [Fact]
    public void FiveHundredParticlesAt720pRenderWellUnderFiftyMilliseconds()
    {
        var surface = Backdrop(1280, 720);
        var adjustment = Effect(new ParticleSystemSettings
        {
            Preset = 0,
            Count = 500,
            Size = 12,
            Glow = .65,
            Seed = 42,
        });

        // Warm the JIT and the code paths, then take the median of five full frames.
        for (int i = 0; i < 2; i++) AdjustmentEngine.Apply(adjustment.AtEffectFrame(85, 1.7 + i), surface, 0, 0, 1280, 720);
        var timings = new double[5];
        for (int i = 0; i < timings.Length; i++)
        {
            var watch = Stopwatch.StartNew();
            AdjustmentEngine.Apply(adjustment.AtEffectFrame(85, 1.7 + i * .1), surface, 0, 0, 1280, 720);
            watch.Stop();
            timings[i] = watch.Elapsed.TotalMilliseconds;
        }
        Array.Sort(timings);
        double median = timings[timings.Length / 2];
        Assert.True(median < 50, $"500 particles at 1280x720 took {median:F2}ms; the tight-box splat must stay under 50ms.");
    }
}
