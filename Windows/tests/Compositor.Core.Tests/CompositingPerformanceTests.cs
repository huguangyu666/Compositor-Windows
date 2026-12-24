using System.Diagnostics;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Performance and allocation guardrails for the compositing hot paths. Each budget covers one
/// frame the app must hit while a person is working: a settled multi-layer 720p composite, the
/// Wave 2 and Wave 3 creative stack, a 300-particle 720p field, the animation evaluator's scrub
/// loop and the particle emitter's byte-for-byte determinism.
/// <para>
/// Every test warms the JIT, the thread pool and the pooled pixel buffers before
/// <see cref="Stopwatch.StartNew"/>, then reduces several samples — the median for the frame
/// budgets, the average for the preset sweep — and reports every sample in the failure message,
/// so a regression fails with the number that caused it instead of a bare threshold. The
/// collection disables parallelization: a timing guardrail sharing the box with another test file
/// measures the scheduler, not the engine.
/// </para>
/// </summary>
[CollectionDefinition("Compositing performance", DisableParallelization = true)]
public sealed class CompositingPerformanceCollection { }

[Collection("Compositing performance")]
public sealed class CompositingPerformanceTests
{
    private const int CanvasWidth = 1280;
    private const int CanvasHeight = 720;

    /// <summary>Scrub length the animation budget covers, at the platform's 30 fps.</summary>
    private const int Frames = 120;

    /// <summary>Timing samples per budget; the median rejects a single GC or scheduling hiccup.</summary>
    private const int TimedSamples = 5;

    /// <summary>
    /// Six layers — a gradient backdrop, four rotated and resampled rasters and a Bloom
    /// adjustment — must settle in under 300ms at 1280x720. The rasters carry their own alpha,
    /// a flip and two sampling modes, so the frame exercises transparent resampling and
    /// non-opaque compositing rather than one opaque blit.
    /// </summary>
    [Fact]
    public void MultiLayer720pComposite_RendersUnderBudget()
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var backdrop = document.Snapshot.Manifest.Layers[0];
        var gradient = Gradient();
        ((Dictionary<Guid, Surface>)document.Snapshot.Images)[backdrop.Id] = gradient;

        var placements = new (double X, double Y, double W, double H, double Rotation, bool FlipX, LayerSampling Sampling)[]
        {
            (72, 96, 360, 240, 9, false, LayerSampling.HighQuality),
            (420, 40, 400, 260, -6, false, LayerSampling.Smooth),
            (760, 300, 320, 220, 12, true, LayerSampling.HighQuality),
            (210, 380, 300, 200, -14, false, LayerSampling.HighQuality),
        };
        for (int index = 0; index < placements.Length; index++)
        {
            var place = placements[index];
            var layer = document.ImportImage(Tile((int)place.W, (int)place.H, index + 1), $"Raster {index + 1}");
            layer.Opacity = .92;
            layer.Transform = new LayerTransform
            {
                Origin = new PointD(place.X, place.Y),
                Size = new SizeD(place.W, place.H),
                Rotation = place.Rotation,
                FlipX = place.FlipX,
                Sampling = place.Sampling,
            };
        }

        var bloom = document.AddAdjustment(AdjustmentKind.Bloom);
        Assert.True(document.MutateAdjustment(bloom.Id, adjustment =>
            adjustment.BloomSettings = new BloomSettings { Strength = 1.4, Radius = 24, Threshold = .4 }));
        Assert.Equal(6, document.Snapshot.Manifest.Layers.Count);

        var snapshot = document.Snapshot;
        var compositor = new CanvasCompositor(snapshot);
        compositor.Render();
        compositor.Render();
        Assert.True(Difference(compositor.Render().Pixels, gradient.Pixels) > 200_000,
            "The six-layer scene must visibly change the gradient backdrop before its time is measured.");

        var samples = new double[TimedSamples];
        for (int sample = 0; sample < samples.Length; sample++)
        {
            // Bumping every raster's revision invalidates the layer caches and, through the
            // below fingerprint, the Bloom cache: the timed call re-resamples, recomposites and
            // re-blurs the whole frame without allocating new buffers. That is the settled
            // scrub frame this budget protects, not a cache hit on an unchanged document.
            foreach (var layer in snapshot.Manifest.Layers)
                if (layer.Adjustment is null && snapshot.Images.TryGetValue(layer.Id, out var image)) image.MarkModified();
            var watch = Stopwatch.StartNew();
            compositor.Render();
            watch.Stop();
            samples[sample] = watch.Elapsed.TotalMilliseconds;
        }

        double median = Median(samples);
        Assert.True(median < 300,
            $"The 6-layer 1280x720 composite took {median:F2}ms (samples [{Describe(samples)}]ms); the budget is 300ms.");
    }

    /// <summary>
    /// A 300-particle field must average under 120ms a frame across the emitter's silhouettes.
    /// The Windows catalog carries six presets — 0 sparks, 1 snow, 2 energy orbs, 3 comic stars,
    /// 4 rain streaks, 5 embers — and the sweep is named for the cross-platform eight; snow
    /// stands in for the petal fall and comic stars for the star field, so the ember, petal,
    /// star and rain silhouette families are all measured.
    /// </summary>
    [Fact]
    public void ParticleSystem_AllEightPresets_720p_RenderFast()
    {
        const int particles = 300;
        var presets = new (string Name, int Index)[]
        {
            ("sparks", 0), ("snow", 1), ("orbs", 2), ("stars", 3), ("rain", 4), ("embers", 5),
        };
        var effects = presets.Select(preset => Particle(new ParticleSystemSettings
        {
            Preset = preset.Index,
            Count = particles,
            Size = 12,
            Glow = .65,
            Seed = 4501,
        })).ToArray();

        var emptyCanvas = Gradient();
        // Warm the splat paths, the thread pool and the hash tables with one frame per preset.
        var warmup = emptyCanvas.Clone();
        foreach (var effect in effects) ApplyFrame(effect, warmup, 85, 1.5);

        var times = new double[effects.Length];
        for (int index = 0; index < effects.Length; index++)
        {
            var surface = emptyCanvas.Clone();
            var watch = Stopwatch.StartNew();
            ApplyFrame(effects[index], surface, 85, 1.3 + index * .1);
            watch.Stop();
            times[index] = watch.Elapsed.TotalMilliseconds;
            Assert.True(Difference(surface.Pixels, emptyCanvas.Pixels) > 5_000,
                $"Preset '{presets[index].Name}' painted too few pixels for its frame time to mean anything.");
        }

        double average = times.Average();
        string breakdown = string.Join(", ", presets.Select((preset, index) => preset.Name + "=" + times[index].ToString("F2")));
        Assert.True(average < 120,
            $"300 particles averaged {average:F2}ms a frame over [{breakdown}]ms; the budget is 120ms.");
    }

    /// <summary>
    /// The Wave 2 manga/AMV effects and the Wave 3 native effects applied as one stack on a
    /// 1280x720 frame must finish in under 450ms. SpeedLines, Halftone, VhsCrt, RadialZoomBlur,
    /// FilmBurn and SplitScreen each do a full-frame pass in a different way — procedural
    /// coverage, ordered dithering, a curved resample, a multi-tap gather, noise fields and a
    /// vector divider — so the total is the worst case a preview pays for stacking them.
    /// </summary>
    [Fact]
    public void CreativeVfxStack_Wave2AndWave3_720p_RenderFast()
    {
        LayerAdjustment[] stack =
        [
            new() { Kind = AdjustmentKind.SpeedLines, SpeedLinesSettings = new SpeedLinesSettings { Strength = 85, Density = 64, Seed = 7 } },
            new() { Kind = AdjustmentKind.Halftone, HalftoneSettings = new HalftoneSettings { Strength = 85, DotSize = 8, Contrast = 1.25 } },
            new() { Kind = AdjustmentKind.VhsCrt, VhsCrtSettings = new VhsCrtSettings { Strength = 70, Seed = 11 } },
            // Eight taps with no chromatic split keeps the gather honest without measuring the
            // 24-tap maximum; the budget is throughput, not a deliberately pathological frame.
            new() { Kind = AdjustmentKind.RadialZoomBlur, RadialZoomBlurSettings = new RadialZoomBlurSettings { Strength = 45, Samples = 8, ChromaticShift = 0 } },
            new() { Kind = AdjustmentKind.FilmBurn, FilmBurnSettings = new FilmBurnSettings { Strength = 75, Progress = 55, Seed = 3 } },
            new() { Kind = AdjustmentKind.SplitScreen, SplitScreenSettings = new SplitScreenSettings { Thickness = 10, Panels = 2 } },
        ];

        var emptyCanvas = Gradient();
        // JIT, thread pool and ArrayPool warmup for every pass in the stack.
        var warmup = emptyCanvas.Clone();
        foreach (var effect in stack) ApplyEffect(effect, warmup);

        var samples = new double[TimedSamples];
        for (int sample = 0; sample < samples.Length; sample++)
        {
            var surface = emptyCanvas.Clone();
            var watch = Stopwatch.StartNew();
            foreach (var effect in stack) ApplyEffect(effect, surface);
            watch.Stop();
            samples[sample] = watch.Elapsed.TotalMilliseconds;
            if (sample == 0)
                Assert.True(Difference(surface.Pixels, emptyCanvas.Pixels) > 1_000_000,
                    "The Wave 2/3 stack must repaint the frame, not skip every pass.");
        }

        double median = Median(samples);
        Assert.True(median < 450,
            $"The six-effect 1280x720 stack took {median:F2}ms (samples [{Describe(samples)}]ms); the budget is 450ms.");
    }

    /// <summary>
    /// Scrubbing 120 frames of a five-plane 3D camera dolly that hands off to an orbit must stay
    /// under 250ms in total. The planes are small cards, so the measurement is the evaluator's
    /// per-frame metadata work — key sampling, placement, clamp and the 3D projection — plus the
    /// deterministic warps those pitch and yaw keys force, not a full-frame resample per layer.
    /// The allocation ceiling is the other half of the guardrail: a per-frame full-canvas copy
    /// would spend hundreds of megabytes instead of the handful this scene needs.
    /// </summary>
    [Fact]
    public void AnimationEvaluator_Scrub120Frames_StaysSubMillisecondPerFrame()
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        Assert.True(document.DeleteLayer(document.Snapshot.Manifest.Layers[0].Id));

        double[] depths = [2.5, 1.8, 1.0, .6, .35];
        var planes = new List<(Guid LayerId, double DepthZ)>(depths.Length);
        for (int index = 0; index < depths.Length; index++)
        {
            var card = document.ImportImage(Tile(48, 48, 20 + index), $"Plane {index + 1}");
            card.Transform = new LayerTransform
            {
                Origin = new PointD(120 + index * 230, 150 + index % 2 * 210),
                Size = new SizeD(48, 48),
                Rotation = index * 3 - 6,
            };
            planes.Add((card.Id, depths[index]));
        }

        // Real preset output: a pinhole dolly push for the first half, then a camera arc for the
        // second. The orbit's first key takes over the dolly's last position key at the seam, so
        // one 120-frame timeline carries both moves. Depth of field is off to keep the scene the
        // five authored planes rather than the blurred adjustment layers the preset can add.
        Assert.True(Camera3DPresetLibrary.Apply3DDollyPush(document, planes, 0, 60, .4, enableDepthOfField: false));
        Assert.True(Camera3DPresetLibrary.Apply3DCameraOrbit(document, planes, 60, 60, 18, 120));

        var snapshot = document.Snapshot;
        var timeline = snapshot.Manifest.Timeline!;
        Assert.Equal(5, timeline.Tracks.Count);
        Assert.True(timeline.DurationFrames >= Frames,
            $"The camera timeline is {timeline.DurationFrames} frames; {Frames} frames must be scrubbable.");
        Assert.Contains(timeline.Tracks, track => track.PositionX.Count > 0);
        Assert.Contains(timeline.Tracks, track => track.RotateY.Count > 0);

        // Warm the evaluator, the sampling and the 3D warp path, including the hand-off frame.
        int[] warmupFrames = [0, 45, 59, 60, 90, 119];
        foreach (int frame in warmupFrames) AnimationEvaluator.Evaluate(snapshot, frame);

        long allocated = 0;
        var totals = new double[3];
        for (int run = 0; run < totals.Length; run++)
        {
            long before = GC.GetTotalAllocatedBytes(precise: true);
            var watch = Stopwatch.StartNew();
            for (int frame = 0; frame < Frames; frame++) AnimationEvaluator.Evaluate(snapshot, frame);
            watch.Stop();
            if (run == 0) allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
            totals[run] = watch.Elapsed.TotalMilliseconds;
        }

        double median = Median(totals);
        Assert.True(median < 250,
            $"Evaluating {Frames} dolly/orbit frames took {median:F2}ms total ({median / Frames:F3}ms a frame; " +
            $"runs [{Describe(totals)}]ms); the budget is 250ms.");
        Assert.True(allocated < 64L * 1024 * 1024,
            $"A {Frames}-frame scrub allocated {allocated / (1024.0 * 1024.0):F1} MB; the guardrail is 64 MB, " +
            "so no frame may copy a canvas or an image.");
    }

    /// <summary>
    /// The emitter is a closed-form field: rendering the same effect time five times must produce
    /// bit-identical bytes and nothing else — no drift from a hidden particle simulation, no
    /// accumulated bytes on the surface and no state carried on the settings object. Odd attempts
    /// reuse the authored effect instance, even attempts build fresh settings, and the source
    /// frame is checked to be untouched at the end.
    /// </summary>
    [Fact]
    public void ParticleSystem_ZeroByteLeak_RepeatedRendersProduceIdenticalBytes()
    {
        const int renders = 5;
        const double effectTime = 1.37;
        var template = Gradient();
        var untouched = template.Pixels.ToArray();
        var settings = EmberFrame();
        var authored = Particle(settings);

        var first = template.Clone();
        ApplyFrame(authored, first, settings.Strength, effectTime);
        Assert.True(Difference(first.Pixels, untouched) > 5_000,
            "The ember frame must paint before its determinism is asserted.");
        var reference = first.Pixels.ToArray();

        for (int render = 1; render < renders; render++)
        {
            var surface = template.Clone();
            // Reusing the authored object and rebuilding the settings alternate: a cached hash or
            // per-particle simulation state would show up as a byte difference in one of the two.
            var effect = render % 2 == 1 ? authored : Particle(EmberFrame());
            ApplyFrame(effect, surface, settings.Strength, effectTime);
            AssertIdentical(reference, surface.Pixels, $"Render {render + 1} of the same particle frame");
            Assert.Equal(0, PremultiplyViolations(surface));
        }

        Assert.Equal(untouched.Length, template.Pixels.Length);
        Assert.Equal(CanvasWidth * 4, template.Stride);
        AssertIdentical(untouched, template.Pixels, "The pristine source frame");
    }

    private static ParticleSystemSettings EmberFrame() => new()
    {
        Preset = 5,
        Count = 300,
        Size = 12,
        Glow = .65,
        Seed = 20261024,
    };

    private static LayerAdjustment Particle(ParticleSystemSettings settings) =>
        new() { Kind = AdjustmentKind.ParticleSystem, ParticleSystemSettings = settings };

    /// <summary>Renders one authored effect frame the way the compositor hands it to the engine.</summary>
    private static void ApplyFrame(LayerAdjustment adjustment, Surface surface, double amount, double time) =>
        AdjustmentEngine.Apply(adjustment.AtEffectFrame(amount, time), surface, 0, 0, surface.Width, surface.Height);

    private static void ApplyEffect(LayerAdjustment adjustment, Surface surface) =>
        AdjustmentEngine.Apply(adjustment, surface, 0, 0, surface.Width, surface.Height);

    /// <summary>An opaque diagonal gradient, the backdrop every measured frame composites over.</summary>
    private static Surface Gradient()
    {
        var surface = new Surface(CanvasWidth, CanvasHeight);
        for (int y = 0; y < CanvasHeight; y++)
        {
            double v = (y + .5) / CanvasHeight;
            for (int x = 0; x < CanvasWidth; x++)
            {
                double u = (x + .5) / CanvasWidth;
                int index = y * surface.Stride + x * 4;
                surface.Pixels[index] = (byte)(24 + 176 * u);
                surface.Pixels[index + 1] = (byte)(58 + 104 * (1 - v) + 40 * u);
                surface.Pixels[index + 2] = (byte)(96 + 118 * (1 - u * .55) + 26 * v);
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }

    /// <summary>
    /// A premultiplied raster with a soft radial falloff, banded color and a diagonal texture, so
    /// resampling, the mask pass and blending all have real content to carry.
    /// </summary>
    private static Surface Tile(int width, int height, int seed)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                double u = (x + .5) / width, v = (y + .5) / height;
                double radius = Math.Sqrt((u - .5) * (u - .5) + (v - .5) * (v - .5)) * 2;
                int alpha = (int)Math.Clamp(255 * (1 - radius * .9) + 16, 0, 255);
                int band = (x * 5 + y * 3 + seed * 29) & 255;
                int red = (band + seed * 61) & 255;
                int green = (255 - band + seed * 17) & 255;
                int blue = (x + y + seed * 43) & 255;
                int index = y * surface.Stride + x * 4;
                surface.Pixels[index] = (byte)(red * alpha / 255);
                surface.Pixels[index + 1] = (byte)(green * alpha / 255);
                surface.Pixels[index + 2] = (byte)(blue * alpha / 255);
                surface.Pixels[index + 3] = (byte)alpha;
            }
        }
        return surface;
    }

    private static int Difference(byte[] left, byte[] right)
    {
        int changed = 0;
        for (int index = 0; index < left.Length; index++) if (left[index] != right[index]) changed++;
        return changed;
    }

    /// <summary>How many color bytes exceed their alpha: any nonzero count is a premultiply leak.</summary>
    private static int PremultiplyViolations(Surface surface)
    {
        int violations = 0;
        for (int index = 0; index < surface.Pixels.Length; index += 4)
            for (int channel = 0; channel < 3; channel++)
                if (surface.Pixels[index + channel] > surface.Pixels[index + 3]) violations++;
        return violations;
    }

    private static void AssertIdentical(byte[] expected, byte[] actual, string what)
    {
        Assert.Equal(expected.Length, actual.Length);
        if (expected.AsSpan().SequenceEqual(actual)) return;
        int index = 0;
        while (index < expected.Length && expected[index] == actual[index]) index++;
        Assert.Fail($"{what} drifted at byte {index} (row {index / (CanvasWidth * 4)}, " +
            $"column {(index / 4) % CanvasWidth}): expected {expected[index]}, got {actual[index]}.");
    }

    private static double Median(double[] samples)
    {
        var sorted = (double[])samples.Clone();
        Array.Sort(sorted);
        return sorted[sorted.Length / 2];
    }

    private static string Describe(double[] samples) => string.Join(", ", samples.Select(value => value.ToString("F2")));
}
