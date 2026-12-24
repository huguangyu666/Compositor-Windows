using System.Diagnostics;
using System.Globalization;
using Xunit;
using Xunit.Abstractions;

namespace Compositor.Core.Tests;

/// <summary>
/// Reproducible render and serialization benchmarks for the Windows CPU engine. Every test times
/// the same scene the editor renders and writes the median frame time, its frames-per-second
/// equivalent and the bytes GC allocated for the operation to <see cref="ITestOutputHelper"/>, so
/// <c>Windows/docs/performance-benchmarks.md</c> can quote a single machine-readable run instead
/// of a hand-kept number.
/// <para>
/// Each scene uses fixed seeds and fixed placements; each measurement warms the JIT, the thread
/// pool and the pooled pixel buffers before <see cref="Stopwatch.StartNew"/>; and each reports
/// every sample in the output line. A collection disables parallelization because a timing test
/// sharing the box with another file measures the scheduler rather than the engine.
/// </para>
/// </summary>
[CollectionDefinition("Render performance benchmarks", DisableParallelization = true)]
public sealed class RenderPerformanceBenchmarkCollection { }

[Collection("Render performance benchmarks")]
public sealed class RenderPerformanceBenchmarksTests(ITestOutputHelper output) : IDisposable
{
    private const int HdWidth = 1280;
    private const int HdHeight = 720;
    private const int FullHdWidth = 1920;
    private const int FullHdHeight = 1080;
    private const int Warmups = 4;
    private const int Samples = 7;
    private const int RoundTripRuns = 3;

    /// <summary>Ceiling for a settled 1280x720 frame over ten sketched layers; see the report.</summary>
    private const double TenLayerBudgetMs = 500;

    /// <summary>Ceiling for one 1280x720 180-degree, five-sample shutter frame at 60 fps.</summary>
    private const double MotionBlurBudgetMs = 900;

    /// <summary>Ceiling for the isolated 300-particle 1280x720 emitter pass.</summary>
    private const double ParticleBudgetMs = 15;

    /// <summary>Ceiling for a settled 1920x1080 frame over five layers and a Levels adjustment.</summary>
    private const double FullHdBudgetMs = 1500;

    /// <summary>Ceiling for one complete .comp save plus reload of the complex project.</summary>
    private const double RoundTripBudgetMs = 2000;

    private readonly string root = BenchmarkRoot();

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); }
        catch (DirectoryNotFoundException) { }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Ten layers at 1280x720 — an opaque gradient backdrop and nine transformed, masked and
    /// blended rasters — timed two ways. The settled frame bumps every source revision first, so
    /// the compositor re-resamples and re-blends the whole stack, which is the frame a scrub or a
    /// tool commit pays for. The cached frame follows immediately with no revision change, which
    /// is the steady preview frame after the caches are warm.
    /// </summary>
    [Fact]
    public void TenLayer720pComposite_ReportsSettledAndCachedFrameThroughput()
    {
        var (document, backdrop) = TenLayerScene();
        var snapshot = document.Snapshot;
        Assert.Equal(10, snapshot.Manifest.Layers.Count);

        var sources = RasterSurfaces(snapshot);
        var masks = snapshot.Masks.Values.ToArray();
        Assert.Equal(10, sources.Count);
        Assert.Equal(2, masks.Length);

        var compositor = new CanvasCompositor(snapshot);
        void Invalidate()
        {
            foreach (var source in sources) source.MarkModified();
            foreach (var mask in masks) mask.MarkModified();
        }

        for (int warmup = 0; warmup < Warmups; warmup++) { Invalidate(); compositor.Render(); }
        Assert.True(Difference(compositor.Render().Pixels, backdrop.Pixels) > 200_000,
            "The ten-layer scene must visibly cover the gradient backdrop before its frame time means anything.");

        var settled = new double[Samples];
        for (int sample = 0; sample < settled.Length; sample++)
        {
            Invalidate();
            settled[sample] = Time(() => compositor.Render());
        }

        var cached = new double[Samples];
        for (int sample = 0; sample < cached.Length; sample++) cached[sample] = Time(() => compositor.Render());

        Invalidate();
        long allocated = Allocation(() => compositor.Render());

        double settledMedian = Median(settled), cachedMedian = Median(cached);
        output.WriteLine($"[720p 10-layer composite] settled {Num(settledMedian)} ms/frame -> {Num(1000 / settledMedian)} FPS; " +
            $"cached {Num(cachedMedian)} ms/frame -> {Num(1000 / cachedMedian)} FPS; settled allocation {Bytes(allocated)} B/frame " +
            $"({Num(allocated / (double)(HdWidth * HdHeight))} B/pixel)");
        output.WriteLine($"    settled samples [{Describe(settled)}] ms; cached samples [{Describe(cached)}] ms");

        Assert.True(settledMedian < TenLayerBudgetMs,
            $"The ten-layer 1280x720 settled frame took {Num(settledMedian)} ms (samples [{Describe(settled)}] ms); " +
            $"the budget is {Num(TenLayerBudgetMs)} ms.");
        Assert.True(cachedMedian < settledMedian,
            $"The cached frame took {Num(cachedMedian)} ms against {Num(settledMedian)} ms settled; " +
            "a warm layer cache must skip the resampling pass.");
    }

    /// <summary>
    /// The 180-degree shutter renderer at 1280x720 and 60 fps. Three samples and five samples run
    /// over the same moving two-layer scene, so the difference is exactly the extra sub-frame
    /// composites. The test also times a single 60 fps sub-frame composite — the unit every
    /// sample pays for — and the metadata evaluation alone, which is what a scrub does before any
    /// pixels move.
    /// </summary>
    [Fact]
    public void ShutterMotionBlur720p_ReportsThreeVersusFiveSampleCost()
    {
        var document = MotionBlurScene();
        var snapshot = document.Snapshot;
        Assert.Equal(2, snapshot.Manifest.Timeline!.Tracks.Count);

        // Content first: the shutter average must differ from the plain frame and from a later
        // sub-frame time, or the scene has nothing for the blur to average.
        var blurred = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 30.4, 180, 5);
        var plain = new CanvasCompositor(AnimationEvaluator.EvaluateAt(snapshot, 30.4)).Render();
        var later = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 30.9, 180, 5);
        Assert.True(Difference(blurred.Pixels, plain.Pixels) > 10_000,
            "The five-sample 180-degree average must move pixels away from the plain sub-frame.");
        Assert.True(Difference(blurred.Pixels, later.Pixels) > 10_000,
            "Two sub-frame times must show the layers moving.");

        var three = new double[Samples];
        for (int sample = 0; sample < three.Length; sample++)
        {
            double frame = 30.4 + sample * .37;
            three[sample] = Time(() => ShutterMotionBlurRenderer.RenderFrameAt(snapshot, frame, 180, 3));
        }

        var five = new double[Samples];
        for (int sample = 0; sample < five.Length; sample++)
        {
            double frame = 30.4 + sample * .37;
            five[sample] = Time(() => ShutterMotionBlurRenderer.RenderFrameAt(snapshot, frame, 180, 5));
        }

        var subFrame = new double[Samples];
        for (int sample = 0; sample < subFrame.Length; sample++)
        {
            double frame = 30.4 + sample * .37;
            subFrame[sample] = Time(() => new CanvasCompositor(AnimationEvaluator.EvaluateAt(snapshot, frame)).Render());
        }

        var evaluation = new double[Samples];
        for (int sample = 0; sample < evaluation.Length; sample++)
        {
            double frame = 30.4 + sample * .37;
            evaluation[sample] = Time(() => AnimationEvaluator.EvaluateAt(snapshot, frame));
        }

        long allocated = Allocation(() => ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 31.4, 180, 5));

        double threeMedian = Median(three), fiveMedian = Median(five);
        double subFrameMedian = Median(subFrame), evaluationMedian = Median(evaluation);
        output.WriteLine($"[720p 180-degree shutter, 60 fps] 3 samples {Num(threeMedian)} ms/frame -> {Num(1000 / threeMedian)} FPS " +
            $"({Num(threeMedian / 3)} ms/sample); 5 samples {Num(fiveMedian)} ms/frame -> {Num(1000 / fiveMedian)} FPS " +
            $"({Num(fiveMedian / 5)} ms/sample); 5-sample allocation {Bytes(allocated)} B/frame");
        output.WriteLine($"    3 samples [{Describe(three)}] ms; 5 samples [{Describe(five)}] ms");
        output.WriteLine($"[60 fps sub-frame] evaluate + composite {Num(subFrameMedian)} ms/frame -> {Num(1000 / subFrameMedian)} FPS; " +
            $"metadata evaluation {Num(evaluationMedian * 1000, 3)} us/frame ([{Describe(evaluation)}] ms)");

        Assert.True(fiveMedian < MotionBlurBudgetMs,
            $"A five-sample 1280x720 shutter frame took {Num(fiveMedian)} ms (samples [{Describe(five)}] ms); " +
            $"the budget is {Num(MotionBlurBudgetMs)} ms.");
        Assert.True(threeMedian < fiveMedian,
            $"Three samples took {Num(threeMedian)} ms against {Num(fiveMedian)} ms for five; " +
            "the shutter average cost must scale with the sample count.");
        Assert.True(subFrameMedian < fiveMedian,
            $"One sub-frame composite took {Num(subFrameMedian)} ms, no less than the five-sample frame at {Num(fiveMedian)} ms.");
        Assert.True(evaluationMedian < 2,
            $"Evaluating the scene metadata took {Num(evaluationMedian)} ms; a 60 fps scrub budget is 16.7 ms a frame.");
    }

    /// <summary>
    /// The 300-particle ember field at 1280x720. The isolated emitter pass is timed over a pristine
    /// gradient so the number is the particle work alone, and the composited frame times the same
    /// effect through the document path — evaluate the 60 fps sub-frame, then composite the stack —
    /// so the report can separate emitter cost from the rest of a playback frame.
    /// </summary>
    [Fact]
    public void ParticleSystem720p_ReportsEmitterAndCompositedFrameThroughput()
    {
        const int particles = 300;
        var backdrop = Gradient(HdWidth, HdHeight);
        var settings = new ParticleSystemSettings { Preset = 5, Count = particles, Size = 12, Glow = .65, Seed = 4501 };
        var effect = new LayerAdjustment { Kind = AdjustmentKind.ParticleSystem, ParticleSystemSettings = settings };

        // Warm the splat paths, the preset styles and the float profiles.
        for (int warmup = 0; warmup < Warmups; warmup++)
        {
            var warm = backdrop.Clone();
            ApplyFrame(effect, warm, settings.Strength, 1.3 + warmup * .1);
        }

        var isolated = new double[Samples];
        for (int sample = 0; sample < isolated.Length; sample++)
        {
            var surface = backdrop.Clone();
            double time = 1.3 + sample * .1;
            isolated[sample] = Time(() => ApplyFrame(effect, surface, settings.Strength, time));
            if (sample == 0)
                Assert.True(Difference(surface.Pixels, backdrop.Pixels) > 5_000,
                    "The ember preset must paint before its pass is timed.");
        }

        var probe = backdrop.Clone();
        long allocated = Allocation(() => ApplyFrame(effect, probe, settings.Strength, 2.1));

        // The document path: gradient backdrop and the particle adjustment layer, evaluated at the
        // same 60 fps sub-frame times as a playback frame.
        var document = ParticleScene(settings);
        var snapshot = document.Snapshot;
        for (int warmup = 0; warmup < Warmups; warmup++)
        {
            double frame = 78 + warmup * 6;
            _ = new CanvasCompositor(AnimationEvaluator.EvaluateAt(snapshot, frame)).Render();
        }

        var composited = new double[Samples];
        for (int sample = 0; sample < composited.Length; sample++)
        {
            double frame = 78 + sample * 6;
            composited[sample] = Time(() => new CanvasCompositor(AnimationEvaluator.EvaluateAt(snapshot, frame)).Render());
        }

        var first = new CanvasCompositor(AnimationEvaluator.EvaluateAt(snapshot, 78)).Render();
        var second = new CanvasCompositor(AnimationEvaluator.EvaluateAt(snapshot, 90)).Render();
        Assert.True(Difference(first.Pixels, backdrop.Pixels) > 5_000,
            "The composited particle frame must paint over the backdrop.");
        Assert.True(Difference(first.Pixels, second.Pixels) > 1_000,
            "Two effect times must show the closed-form emitter moving.");

        double isolatedMedian = Median(isolated), compositedMedian = Median(composited);
        output.WriteLine($"[720p {particles}-particle ember field] isolated emitter {Num(isolatedMedian)} ms/frame -> " +
            $"{Num(1000 / isolatedMedian)} FPS; allocation {Bytes(allocated)} B/frame");
        output.WriteLine($"    isolated samples [{Describe(isolated)}] ms");
        output.WriteLine($"[720p composited playback frame] evaluate + composite {Num(compositedMedian)} ms/frame -> " +
            $"{Num(1000 / compositedMedian)} FPS (emitter share {Num(isolatedMedian / compositedMedian * 100)}%)");
        output.WriteLine($"    composited samples [{Describe(composited)}] ms");

        Assert.True(isolatedMedian < ParticleBudgetMs,
            $"The isolated 300-particle 1280x720 pass took {Num(isolatedMedian)} ms (samples [{Describe(isolated)}] ms); " +
            $"the budget is {Num(ParticleBudgetMs)} ms.");
    }

    /// <summary>
    /// 1920x1080 with five raster layers and a Levels adjustment layer. The Levels layer forces the
    /// whole settled canvas through the adjustment pass before the cached frame reuses it, so the
    /// pair of medians separates sampling and adjustment work from the blend pass.
    /// </summary>
    [Fact]
    public void FiveLayer1080pComposite_WithAdjustment_ReportsFrameThroughput()
    {
        var (document, backdrop, levels) = FullHdScene();
        var snapshot = document.Snapshot;
        Assert.Equal(6, snapshot.Manifest.Layers.Count);
        Assert.NotNull(levels.Adjustment);

        var sources = RasterSurfaces(snapshot);
        Assert.Equal(5, sources.Count);

        // Prove the adjustment does work. The compositor resolves its draw order when it is
        // constructed, so the comparison hides the layer and builds a second compositor rather
        // than reusing one that already knows the layer is drawn.
        var adjusted = new CanvasCompositor(snapshot).Render().Pixels.ToArray();
        levels.IsVisible = false;
        var unadjusted = new CanvasCompositor(snapshot).Render().Pixels.ToArray();
        levels.IsVisible = true;
        Assert.True(Difference(adjusted, unadjusted) > 100_000,
            "The Levels layer must change the settled frame; an identity adjustment would benchmark a no-op.");

        var compositor = new CanvasCompositor(snapshot);
        void Invalidate()
        {
            foreach (var source in sources) source.MarkModified();
        }

        for (int warmup = 0; warmup < Warmups; warmup++) { Invalidate(); compositor.Render(); }
        Assert.True(Difference(compositor.Render().Pixels, backdrop.Pixels) > 500_000,
            "The five raster layers must cover the gradient backdrop before the frame time means anything.");

        var settled = new double[Samples];
        for (int sample = 0; sample < settled.Length; sample++)
        {
            Invalidate();
            settled[sample] = Time(() => compositor.Render());
        }

        var cached = new double[Samples];
        for (int sample = 0; sample < cached.Length; sample++) cached[sample] = Time(() => compositor.Render());

        Invalidate();
        long allocated = Allocation(() => compositor.Render());

        double settledMedian = Median(settled), cachedMedian = Median(cached);
        double megapixels = FullHdWidth * FullHdHeight / 1_000_000.0;
        output.WriteLine($"[1080p 5 layers + Levels adjustment] settled {Num(settledMedian)} ms/frame -> " +
            $"{Num(1000 / settledMedian)} FPS ({Num(megapixels / (settledMedian / 1000))} MP/s); " +
            $"cached {Num(cachedMedian)} ms/frame -> {Num(1000 / cachedMedian)} FPS; " +
            $"settled allocation {Bytes(allocated)} B/frame");
        output.WriteLine($"    settled samples [{Describe(settled)}] ms; cached samples [{Describe(cached)}] ms");

        Assert.True(settledMedian < FullHdBudgetMs,
            $"The six-entry 1920x1080 settled frame took {Num(settledMedian)} ms (samples [{Describe(settled)}] ms); " +
            $"the budget is {Num(FullHdBudgetMs)} ms.");
        Assert.True(cachedMedian < settledMedian,
            $"The cached 1080p frame took {Num(cachedMedian)} ms against {Num(settledMedian)} ms settled; " +
            "a warm cache must skip resampling and the adjustment pass.");
    }

    /// <summary>
    /// One complex .comp round trip: seven layers, two masks, fifty-odd keyframes across four
    /// plates and the emitter, saved to a temporary package and reloaded. The medians
    /// cover PNG encoding and the atomic asset-then-manifest write for the save, and the read plus
    /// WIC decode for the load; the test then compares the reloaded manifest so the timed work
    /// also proves the package is complete.
    /// </summary>
    [Fact]
    public async Task ComplexProjectSaveAndReload_ReportsRoundTripThroughput()
    {
        var (document, particleId, particles) = ComplexProject();
        string path = Path.Combine(root, "benchmark.comp");

        // Warm the WIC encoders, the decoders and the package layout with one complete round trip.
        await ProjectStore.SaveAsync(document.Snapshot, path);
        _ = await ProjectStore.LoadAsync(path);

        var save = new double[RoundTripRuns];
        long saveAllocated = 0;
        for (int run = 0; run < save.Length; run++)
        {
            long before = GC.GetTotalAllocatedBytes(precise: false);
            var watch = Stopwatch.StartNew();
            await ProjectStore.SaveAsync(document.Snapshot, path);
            watch.Stop();
            save[run] = watch.Elapsed.TotalMilliseconds;
            if (run == 0) saveAllocated = GC.GetTotalAllocatedBytes(precise: false) - before;
        }

        var load = new double[RoundTripRuns];
        long loadAllocated = 0;
        for (int run = 0; run < load.Length; run++)
        {
            long before = GC.GetTotalAllocatedBytes(precise: false);
            var watch = Stopwatch.StartNew();
            _ = await ProjectStore.LoadAsync(path);
            watch.Stop();
            load[run] = watch.Elapsed.TotalMilliseconds;
            if (run == 0) loadAllocated = GC.GetTotalAllocatedBytes(precise: false) - before;
        }

        var loaded = await ProjectStore.LoadAsync(path);
        var manifest = document.Snapshot.Manifest;
        var reloaded = loaded.Manifest;
        Assert.Equal(manifest.Layers.Count, reloaded.Layers.Count);
        Assert.Equal(document.Snapshot.Masks.Count, loaded.Masks.Count);
        Assert.Equal(document.Snapshot.Images.Count, loaded.Images.Count);
        Assert.Equal(ProjectManifest.CurrentVersion, reloaded.Version);
        Assert.Equal(KeyCount(manifest), KeyCount(reloaded));
        Assert.True(KeyCount(reloaded) >= 40, $"The project carries only {KeyCount(reloaded)} keyframes; the benchmark needs a complex timeline.");
        Assert.Equal(particles, reloaded.Layers.Single(layer => layer.Id == particleId).Adjustment!.ParticleSystemSettings);
        foreach (var layer in reloaded.Layers)
        {
            if (layer.ImageFile is null) continue;
            Assert.Equal(document.Snapshot.Images[layer.Id].Width, loaded.Images[layer.Id].Width);
            Assert.Equal(document.Snapshot.Images[layer.Id].Height, loaded.Images[layer.Id].Height);
        }

        long manifestBytes = new FileInfo(Path.Combine(path, ProjectStore.ManifestFileName)).Length;
        long assetBytes = Directory.EnumerateFiles(Path.Combine(path, ProjectStore.ImagesFolderName), "*.png")
            .Sum(file => new FileInfo(file).Length);
        double saveMedian = Median(save), loadMedian = Median(load);
        double megaBytes = (manifestBytes + assetBytes) / (1024.0 * 1024.0);
        output.WriteLine($"[.comp round trip] {reloaded.Layers.Count} layers, {KeyCount(reloaded)} keyframes, {loaded.Masks.Count} masks; " +
            $"save {Num(saveMedian)} ms ([{Describe(save)}] ms), reload {Num(loadMedian)} ms ([{Describe(load)}] ms), " +
            $"round trip {Num(saveMedian + loadMedian)} ms");
        output.WriteLine($"    package {Num(megaBytes)} MiB across {loaded.Images.Count + loaded.Masks.Count} assets " +
            $"(manifest {Num(manifestBytes / 1024.0)} KiB, PNG {Num(assetBytes / (1024.0 * 1024.0))} MiB); " +
            $"save {Num(megaBytes / (saveMedian / 1000))} MiB/s ({Bytes(saveAllocated)} B), " +
            $"load {Num(megaBytes / (loadMedian / 1000))} MiB/s ({Bytes(loadAllocated)} B)");

        Assert.True(saveMedian + loadMedian < RoundTripBudgetMs,
            $"The .comp round trip took {Num(saveMedian + loadMedian)} ms (save {Num(saveMedian)} ms, load {Num(loadMedian)} ms); " +
            $"the budget is {Num(RoundTripBudgetMs)} ms.");
    }

    /// <summary>Ten layers: the gradient backdrop plus nine rasters, two of them masked.</summary>
    private static (EditorDocument Document, Surface Backdrop) TenLayerScene()
    {
        var document = EditorDocument.Create(HdWidth, HdHeight);
        Assert.True(document.DeleteLayer(document.Snapshot.Manifest.Layers[0].Id));
        var backdrop = Gradient(HdWidth, HdHeight);
        document.ImportImage(backdrop, "Backdrop");

        var placements = new (int Width, int Height, double X, double Y, double Rotation, bool FlipX, bool FlipY,
            LayerSampling Sampling, LayerBlendMode Blend, double Opacity, int Seed)[]
        {
            (420, 300, 60, 80, 8, false, false, LayerSampling.HighQuality, LayerBlendMode.Normal, .95, 1),
            (380, 260, 430, 40, -5, false, false, LayerSampling.Smooth, LayerBlendMode.Normal, .9, 2),
            (300, 240, 760, 300, 12, true, false, LayerSampling.HighQuality, LayerBlendMode.Multiply, .85, 3),
            (320, 200, 180, 380, -14, false, false, LayerSampling.HighQuality, LayerBlendMode.Screen, .8, 4),
            (640, 360, 600, 140, 3, false, false, LayerSampling.HighQuality, LayerBlendMode.Normal, .55, 5),
            (300, 300, 30, 260, 0, false, false, LayerSampling.HighQuality, LayerBlendMode.Overlay, .8, 6),
            (260, 340, 950, 120, 5, false, false, LayerSampling.HighQuality, LayerBlendMode.SoftLight, .75, 7),
            (500, 280, 300, 430, -3, false, false, LayerSampling.Smooth, LayerBlendMode.Normal, .7, 8),
            (280, 220, 830, 450, 18, false, true, LayerSampling.HighQuality, LayerBlendMode.Darken, .9, 9),
        };

        var rasters = new List<ProjectLayerRecord>(placements.Length);
        foreach (var place in placements)
        {
            var layer = document.ImportImage(Tile(place.Width, place.Height, place.Seed), "Raster " + place.Seed);
            layer.Transform = new LayerTransform
            {
                Origin = new PointD(place.X, place.Y),
                Size = new SizeD(place.Width, place.Height),
                Rotation = place.Rotation,
                FlipX = place.FlipX,
                FlipY = place.FlipY,
                Sampling = place.Sampling,
            };
            layer.BlendMode = place.Blend;
            layer.Opacity = place.Opacity;
            rasters.Add(layer);
        }

        AttachMask(document, rasters[2], SoftMask(160, 120));
        AttachMask(document, rasters[6], SoftMask(180, 140));
        return (document, backdrop);
    }

    /// <summary>Two animated textured layers on a 60 fps, 120-frame timeline.</summary>
    private static EditorDocument MotionBlurScene()
    {
        var document = EditorDocument.Create(HdWidth, HdHeight);
        Assert.True(document.DeleteLayer(document.Snapshot.Manifest.Layers[0].Id));
        var rotor = document.ImportImage(Tile(560, 360, 11), "Rotor");
        rotor.Transform = new LayerTransform { Origin = new PointD(80, 120), Size = new SizeD(560, 360), Rotation = -8 };
        var ribbon = document.ImportImage(Tile(460, 280, 12), "Ribbon");
        ribbon.Transform = new LayerTransform { Origin = new PointD(590, 280), Size = new SizeD(460, 280), Rotation = 8 };

        Assert.True(document.SetAnimationSettings(120, 60, false));
        Assert.True(document.SetAnimationKeys(rotor.Id, 0, new Dictionary<AnimationProperty, double>
            { [AnimationProperty.PositionX] = 300, [AnimationProperty.PositionY] = 260, [AnimationProperty.Rotation] = -10,
              [AnimationProperty.ScaleX] = .9, [AnimationProperty.ScaleY] = .9 }, "smooth"));
        Assert.True(document.SetAnimationKeys(rotor.Id, 40, new Dictionary<AnimationProperty, double>
            { [AnimationProperty.PositionX] = 380, [AnimationProperty.PositionY] = 300, [AnimationProperty.Rotation] = 0,
              [AnimationProperty.ScaleX] = .95, [AnimationProperty.ScaleY] = .95 }, "smooth"));
        Assert.True(document.SetAnimationKeys(rotor.Id, 80, new Dictionary<AnimationProperty, double>
            { [AnimationProperty.PositionX] = 460, [AnimationProperty.PositionY] = 340, [AnimationProperty.Rotation] = 12,
              [AnimationProperty.ScaleX] = 1.02, [AnimationProperty.ScaleY] = 1.02 }, "smooth"));
        Assert.True(document.SetAnimationKeys(rotor.Id, 119, new Dictionary<AnimationProperty, double>
            { [AnimationProperty.PositionX] = 520, [AnimationProperty.PositionY] = 380, [AnimationProperty.Rotation] = 20,
              [AnimationProperty.ScaleX] = 1.06, [AnimationProperty.ScaleY] = 1.06 }, "smooth"));

        Assert.True(document.SetAnimationKeys(ribbon.Id, 0, new Dictionary<AnimationProperty, double>
            { [AnimationProperty.PositionX] = 700, [AnimationProperty.PositionY] = 430, [AnimationProperty.Rotation] = 8,
              [AnimationProperty.Opacity] = .85 }));
        Assert.True(document.SetAnimationKeys(ribbon.Id, 60, new Dictionary<AnimationProperty, double>
            { [AnimationProperty.PositionX] = 860, [AnimationProperty.PositionY] = 350, [AnimationProperty.Rotation] = -6,
              [AnimationProperty.Opacity] = .7 }));
        Assert.True(document.SetAnimationKeys(ribbon.Id, 119, new Dictionary<AnimationProperty, double>
            { [AnimationProperty.PositionX] = 980, [AnimationProperty.PositionY] = 300, [AnimationProperty.Rotation] = -18,
              [AnimationProperty.Opacity] = .95 }));
        return document;
    }

    /// <summary>A gradient backdrop with the authored particle effect as its top layer.</summary>
    private static EditorDocument ParticleScene(ParticleSystemSettings settings)
    {
        var document = EditorDocument.Create(HdWidth, HdHeight);
        Assert.True(document.DeleteLayer(document.Snapshot.Manifest.Layers[0].Id));
        document.ImportImage(Gradient(HdWidth, HdHeight), "Backdrop");
        var particles = document.AddAdjustment(AdjustmentKind.ParticleSystem);
        Assert.True(document.MutateAdjustment(particles.Id, adjustment =>
            adjustment.ParticleSystemSettings = settings));
        Assert.True(document.SetAnimationSettings(120, 60, false));
        return document;
    }

    /// <summary>Five raster layers at 1920x1080 plus a Levels adjustment above them.</summary>
    private static (EditorDocument Document, Surface Backdrop, ProjectLayerRecord Levels) FullHdScene()
    {
        var document = EditorDocument.Create(FullHdWidth, FullHdHeight);
        Assert.True(document.DeleteLayer(document.Snapshot.Manifest.Layers[0].Id));
        var backdrop = Gradient(FullHdWidth, FullHdHeight);
        document.ImportImage(backdrop, "Backdrop");

        var placements = new (int Width, int Height, double X, double Y, double Rotation, LayerSampling Sampling,
            LayerBlendMode Blend, double Opacity, int Seed)[]
        {
            (900, 620, 120, 90, 6, LayerSampling.HighQuality, LayerBlendMode.Normal, .95, 31),
            (760, 540, 820, 220, -4, LayerSampling.HighQuality, LayerBlendMode.Multiply, .9, 32),
            (680, 460, 320, 520, 10, LayerSampling.Smooth, LayerBlendMode.Screen, .85, 33),
            (1100, 680, 700, 320, 2, LayerSampling.HighQuality, LayerBlendMode.Overlay, .5, 34),
        };
        foreach (var place in placements)
        {
            var layer = document.ImportImage(Tile(place.Width, place.Height, place.Seed), "Plate " + place.Seed);
            layer.Transform = new LayerTransform
            {
                Origin = new PointD(place.X, place.Y),
                Size = new SizeD(place.Width, place.Height),
                Rotation = place.Rotation,
                Sampling = place.Sampling,
            };
            layer.BlendMode = place.Blend;
            layer.Opacity = place.Opacity;
        }

        var levels = document.AddAdjustment(AdjustmentKind.Levels);
        Assert.True(document.MutateAdjustment(levels.Id, adjustment => adjustment.Levels = new LevelsSettings
        {
            Channel = LevelsChannel.Rgb,
            Ranges = [new LevelRange { Black = 12, Gamma = 1.05, White = 244 }, new(), new(), new()],
        }));
        return (document, backdrop, levels);
    }

    /// <summary>Seven layers, two masks, a multi-key timeline and a 300-particle emitter.</summary>
    private static (EditorDocument Document, Guid ParticleId, ParticleSystemSettings Particles) ComplexProject()
    {
        var document = EditorDocument.Create(HdWidth, HdHeight);
        Assert.True(document.DeleteLayer(document.Snapshot.Manifest.Layers[0].Id));
        document.ImportImage(Gradient(HdWidth, HdHeight), "Backdrop");

        var plates = new (int Width, int Height, double X, double Y, double Rotation, LayerSampling Sampling,
            LayerBlendMode Blend, double Opacity, int Seed)[]
        {
            (520, 360, 90, 110, 6, LayerSampling.HighQuality, LayerBlendMode.Normal, .95, 21),
            (420, 300, 780, 150, -4, LayerSampling.Smooth, LayerBlendMode.Multiply, .9, 22),
            (380, 260, 260, 480, 10, LayerSampling.HighQuality, LayerBlendMode.Screen, .85, 23),
            (460, 320, 980, 520, 3, LayerSampling.HighQuality, LayerBlendMode.Overlay, .7, 24),
        };
        var layers = new List<ProjectLayerRecord>(plates.Length);
        foreach (var plate in plates)
        {
            var layer = document.ImportImage(Tile(plate.Width, plate.Height, plate.Seed), "Plate " + plate.Seed);
            layer.Transform = new LayerTransform
            {
                Origin = new PointD(plate.X, plate.Y),
                Size = new SizeD(plate.Width, plate.Height),
                Rotation = plate.Rotation,
                Sampling = plate.Sampling,
            };
            layer.BlendMode = plate.Blend;
            layer.Opacity = plate.Opacity;
            layers.Add(layer);
        }

        var particles = new ParticleSystemSettings { Preset = 5, Count = 300, Size = 12, Glow = .65, Seed = 4501 };
        var particleLayer = document.AddAdjustment(AdjustmentKind.ParticleSystem);
        Assert.True(document.MutateAdjustment(particleLayer.Id, adjustment =>
            adjustment.ParticleSystemSettings = particles));
        document.AddAdjustment(AdjustmentKind.Levels);

        Assert.True(document.SetAnimationSettings(120, 60, false));
        AddKeys(document, layers[0], 0, (AnimationProperty.PositionX, 350), (AnimationProperty.PositionY, 290),
            (AnimationProperty.Rotation, 6), (AnimationProperty.Opacity, .95));
        AddKeys(document, layers[0], 30, (AnimationProperty.PositionX, 420), (AnimationProperty.PositionY, 250),
            (AnimationProperty.Rotation, -3));
        AddKeys(document, layers[0], 60, (AnimationProperty.PositionX, 500), (AnimationProperty.PositionY, 310),
            (AnimationProperty.Rotation, 9), (AnimationProperty.Opacity, .8));
        AddKeys(document, layers[0], 90, (AnimationProperty.PositionX, 560), (AnimationProperty.PositionY, 360),
            (AnimationProperty.Rotation, 2));
        AddKeys(document, layers[0], 119, (AnimationProperty.PositionX, 610), (AnimationProperty.PositionY, 300),
            (AnimationProperty.Rotation, -6), (AnimationProperty.Opacity, .95));

        AddKeys(document, layers[1], 0, (AnimationProperty.PositionX, 990), (AnimationProperty.PositionY, 300),
            (AnimationProperty.ScaleX, 1), (AnimationProperty.ScaleY, 1));
        AddKeys(document, layers[1], 40, (AnimationProperty.PositionX, 900), (AnimationProperty.PositionY, 260),
            (AnimationProperty.ScaleX, .92), (AnimationProperty.ScaleY, .92));
        AddKeys(document, layers[1], 80, (AnimationProperty.PositionX, 840), (AnimationProperty.PositionY, 340),
            (AnimationProperty.ScaleX, 1.04), (AnimationProperty.ScaleY, 1.04));
        AddKeys(document, layers[1], 119, (AnimationProperty.PositionX, 960), (AnimationProperty.PositionY, 300),
            (AnimationProperty.ScaleX, .98), (AnimationProperty.ScaleY, .98));

        AddKeys(document, layers[2], 0, (AnimationProperty.PositionX, 450), (AnimationProperty.PositionY, 610),
            (AnimationProperty.Opacity, .85));
        AddKeys(document, layers[2], 60, (AnimationProperty.PositionX, 520), (AnimationProperty.PositionY, 560),
            (AnimationProperty.Opacity, 1));
        AddKeys(document, layers[2], 119, (AnimationProperty.PositionX, 600), (AnimationProperty.PositionY, 500),
            (AnimationProperty.Opacity, .7));

        AddKeys(document, layers[3], 0, (AnimationProperty.PositionX, 1210), (AnimationProperty.PositionY, 680),
            (AnimationProperty.Rotation, 3));
        AddKeys(document, layers[3], 60, (AnimationProperty.PositionX, 1120), (AnimationProperty.PositionY, 620),
            (AnimationProperty.Rotation, -7));
        AddKeys(document, layers[3], 119, (AnimationProperty.PositionX, 1040), (AnimationProperty.PositionY, 680),
            (AnimationProperty.Rotation, 12));

        AddKeys(document, particleLayer, 0, (AnimationProperty.EffectAmount, 20));
        AddKeys(document, particleLayer, 40, (AnimationProperty.EffectAmount, 85));
        AddKeys(document, particleLayer, 80, (AnimationProperty.EffectAmount, 55));
        AddKeys(document, particleLayer, 119, (AnimationProperty.EffectAmount, 95));

        AttachMask(document, layers[0], SoftMask(160, 120));
        AttachMask(document, layers[2], SoftMask(140, 100));
        return (document, particleLayer.Id, particles);
    }

    /// <summary>A fresh package directory, preferring the temp path and falling back to the test
    /// output directory when a restricted token cannot write the machine temp folder.</summary>
    private static string BenchmarkRoot()
    {
        string temp = Path.Combine(Path.GetTempPath(), "compositor-render-benchmarks", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            return temp;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            string local = Path.Combine(AppContext.BaseDirectory, "render-benchmarks", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(local);
            return local;
        }
    }

    private static void AddKeys(EditorDocument document, ProjectLayerRecord layer, int frame,
        params (AnimationProperty Property, double Value)[] values)
    {
        var keys = values.ToDictionary(value => value.Property, value => value.Value);
        Assert.True(document.SetAnimationKeys(layer.Id, frame, keys, "smooth"),
            $"Keys at frame {frame} for layer '{layer.Name}' were refused.");
    }

    private static void AttachMask(EditorDocument document, ProjectLayerRecord layer, MaskSurface mask)
    {
        layer.MaskFile = ProjectValidator.Uuid(layer.Id) + ".mask.png";
        layer.MaskEnabled = true;
        ((Dictionary<Guid, MaskSurface>)document.Snapshot.Masks)[layer.Id] = mask;
    }

    /// <summary>Renders one authored effect frame the way the compositor hands it to the engine.</summary>
    private static void ApplyFrame(LayerAdjustment adjustment, Surface surface, double amount, double time) =>
        AdjustmentEngine.Apply(adjustment.AtEffectFrame(amount, time), surface, 0, 0, surface.Width, surface.Height);

    private static int KeyCount(ProjectManifest manifest) =>
        manifest.Timeline?.Tracks.Sum(track => Enum.GetValues<AnimationProperty>().Sum(property => track.Keys(property).Count)) ?? 0;

    private static IReadOnlyList<Surface> RasterSurfaces(ProjectSnapshot snapshot) =>
        snapshot.Manifest.Layers.Where(layer => layer.Adjustment is null)
            .Select(layer => snapshot.Images.GetValueOrDefault(layer.Id))
            .OfType<Surface>()
            .ToArray();

    /// <summary>An opaque diagonal gradient, the backdrop every measured frame composites over.</summary>
    private static Surface Gradient(int width, int height)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            double v = (y + .5) / height;
            for (int x = 0; x < width; x++)
            {
                double u = (x + .5) / width;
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
    /// A premultiplied raster with a soft radial falloff, banded color and a diagonal texture so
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

    /// <summary>A soft elliptical coverage map, the mask a painted layer would carry.</summary>
    private static MaskSurface SoftMask(int width, int height)
    {
        var mask = new MaskSurface(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                double u = (x + .5) / width - .5, v = (y + .5) / height - .5;
                double radius = Math.Sqrt(u * u + v * v) * 2;
                mask.Pixels[y * width + x] = (byte)Math.Clamp(255 * (1 - radius), 0, 255);
            }
        }
        return mask;
    }

    private static int Difference(byte[] left, byte[] right)
    {
        int changed = 0;
        int length = Math.Min(left.Length, right.Length);
        for (int index = 0; index < length; index++) if (left[index] != right[index]) changed++;
        return changed;
    }

    private static double Time(Action action)
    {
        var watch = Stopwatch.StartNew();
        action();
        watch.Stop();
        return watch.Elapsed.TotalMilliseconds;
    }

    private static long Allocation(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static double Median(double[] samples)
    {
        var sorted = (double[])samples.Clone();
        Array.Sort(sorted);
        return sorted[sorted.Length / 2];
    }

    private static string Describe(double[] samples) =>
        string.Join(", ", samples.Select(value => Num(value)));

    private static string Num(double value, int decimals = 2) =>
        value.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static string Bytes(long value) => value.ToString("N0", CultureInfo.InvariantCulture);
}
