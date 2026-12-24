using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit and stress coverage for <see cref="WeatherAndEmbersLibrary"/>: every preset on a plate that
/// has to hold a real shot, the closed clip range, byte identical determinism, the single undo step,
/// the animation inside the window, degenerate and oversized canvases, and the refusal of every
/// illegal argument.
/// </summary>
public sealed class WeatherAndEmbersLibraryTests
{
    private const int Start = 20;
    private const int End = 50;
    private const int Mid = (Start + End) / 2;
    private const int LastFrameOfTimeline = 179;

    /// <summary>
    /// A changed-byte count this large cannot be noise: even the sparsest preset rewrites far more
    /// of the frame than a rounding step of the compositor ever could.
    /// </summary>
    private const int MinimumChangedBytes = 200;

    /// <summary>The five presets, in the order the enum declares them.</summary>
    public static TheoryData<WeatherParticlePreset> Presets()
    {
        var data = new TheoryData<WeatherParticlePreset>();
        foreach (var preset in Enum.GetValues<WeatherParticlePreset>()) data.Add(preset);
        return data;
    }

    /// <summary>One shape a real delivery has: landscape, a thumbnail and a portrait plate.</summary>
    public static TheoryData<WeatherParticlePreset, int, int> PresetCanvases()
    {
        var data = new TheoryData<WeatherParticlePreset, int, int>();
        foreach (var (width, height) in new[] { (320, 180), (64, 64), (1080, 1920) })
        foreach (var preset in Enum.GetValues<WeatherParticlePreset>())
            data.Add(preset, width, height);
        return data;
    }

    // --- staging helpers ---

    /// <summary>A dark, slightly graded plate: weather has to read over a shot, not over white paper.</summary>
    private static Surface NightPlate(int width, int height)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            double down = height > 1 ? y / (double)(height - 1) : 0;
            double red = .02 + .10 * down, green = .03 + .12 * down, blue = .07 + .20 * down;
            for (int x = 0; x < width; x++)
            {
                double across = width > 1 ? x / (double)(width - 1) : .5;
                double vignette = .86 + .14 * Math.Cos((across - .5) * Math.PI);
                int index = y * surface.Stride + x * 4;
                surface.Pixels[index] = (byte)Math.Clamp((int)Math.Round(red * vignette * 255), 0, 255);
                surface.Pixels[index + 1] = (byte)Math.Clamp((int)Math.Round(green * vignette * 255), 0, 255);
                surface.Pixels[index + 2] = (byte)Math.Clamp((int)Math.Round(blue * vignette * 255), 0, 255);
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }

    /// <summary>A document that already carries a shot, so the weather has light and shade to fall on.</summary>
    private static EditorDocument Staged(int width = 320, int height = 180)
    {
        var doc = EditorDocument.Create(width, height);
        doc.ImportImage(NightPlate(width, height), "Plate");
        return doc;
    }

    private static Surface Frame(EditorDocument doc, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render();

    private static byte[] FrameBytes(EditorDocument doc, int frame) => [.. Frame(doc, frame).Pixels];

    /// <summary>Bytes that differ between two frames — the raw measure of "the preset painted".</summary>
    private static int Difference(byte[] left, byte[] right)
    {
        int changed = 0;
        for (int index = 0; index < left.Length; index++) if (left[index] != right[index]) changed++;
        return changed;
    }

    /// <summary>Applies one preset over <c>[start, end)</c> and reports the layer it returned.</summary>
    private static ProjectLayerRecord? Apply(EditorDocument doc, WeatherParticlePreset preset,
        int start = Start, int end = End, double intensity = WeatherAndEmbersLibrary.DefaultIntensity,
        int seed = WeatherAndEmbersLibrary.DefaultSeed) =>
        WeatherAndEmbersLibrary.ApplyWeather(doc, preset, start, end, intensity, seed);

    /// <summary>The settings of the only adjustment layer a preset adds.</summary>
    private static ParticleSystemSettings SettingsOf(EditorDocument doc, Guid layerId) =>
        Assert.IsType<ParticleSystemSettings>(doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == layerId)
            .Adjustment!.ParticleSystemSettings);

    /// <summary>Asserts every track the preset added closes exactly on the requested range.</summary>
    private static void AssertClipsInside(EditorDocument doc, int startFrame = Start, int endFrame = End)
    {
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.NotEmpty(timeline.Tracks);
        foreach (var track in timeline.Tracks)
        {
            Assert.Equal(startFrame, track.InFrame);
            Assert.Equal(endFrame, track.OutFrame);
            foreach (var property in Enum.GetValues<AnimationProperty>())
                foreach (var key in track.Keys(property))
                    Assert.InRange(key.Frame, startFrame, endFrame - 1);
        }
    }

    /// <summary>A document whose manifest is legal on paper but whose layer stack is already full.</summary>
    private static EditorDocument FullDocument(int width = 64, int height = 64)
    {
        var layers = new List<ProjectLayerRecord>(Limits.MaxLayers);
        for (int index = 0; index < Limits.MaxLayers; index++)
            layers.Add(new ProjectLayerRecord
            {
                Id = Guid.NewGuid(),
                Name = $"Layer {index}",
                IsVisible = true,
                Transform = new LayerTransform { Origin = new PointD(0, 0), Size = new SizeD(width, height) },
            });
        return new EditorDocument(new ProjectSnapshot
        {
            Manifest = new ProjectManifest { DocumentId = Guid.NewGuid(), Width = width, Height = height, Layers = layers },
            Images = new Dictionary<Guid, Surface>(),
            Masks = new Dictionary<Guid, MaskSurface>(),
        });
    }

    // --- the presets themselves ---

    [Theory]
    [MemberData(nameof(PresetCanvases))]
    public void EveryPreset_BuildsAValidClippedLayerThatPaintsItsFrames(WeatherParticlePreset preset, int width, int height)
    {
        var doc = Staged(width, height);
        int layers = doc.Snapshot.Manifest.Layers.Count;
        byte[] untouched = FrameBytes(doc, Mid);

        var created = Apply(doc, preset);
        Assert.NotNull(created);
        var layer = created!;

        // The manifest the preset wrote is one the validator, the saver and the app all accept.
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.Snapshot.Manifest.Layers.Count > layers);
        AssertClipsInside(doc);
        Assert.True(doc.CanUndo);

        // A weather preset is one native v26 particle adjustment, not a pile of raster plates.
        Assert.Equal(AdjustmentKind.ParticleSystem, layer.Adjustment!.Kind);
        Assert.Equal(26, doc.Snapshot.Manifest.Version);
        Assert.Null(layer.ImageFile);
        // The layer itself stays a plain pass-through adjustment: the blend character is inside the
        // particle settings, and a Screen layer would wash the whole plate instead of adding weather.
        Assert.Equal(LayerBlendMode.Normal, layer.BlendMode);
        Assert.Equal(layer.Id, doc.Snapshot.Manifest.ActiveLayerId);
        Assert.Equal(layer.Id, doc.Snapshot.Manifest.Layers[^1].Id);

        var settings = SettingsOf(doc, layer.Id);
        Assert.True(settings.IsValid);
        Assert.Equal(WeatherAndEmbersLibrary.DefaultIntensity * 100, settings.Strength, 6);
        // Every preset alpha-blends, so the look still reads on a plate that is already blown out.
        Assert.False(settings.Additive);

        // The requested frames have to render particles, not the untouched shot.
        Assert.True(Difference(untouched, FrameBytes(doc, Mid)) > MinimumChangedBytes,
            $"{preset} painted nothing on a {width}x{height} canvas.");
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void EveryPreset_UsesTheSilhouetteItAdvertises(WeatherParticlePreset preset)
    {
        var doc = Staged();
        var created = Assert.IsType<ProjectLayerRecord>(Apply(doc, preset));
        var settings = SettingsOf(doc, created.Id);

        // The renderer's six silhouettes: 4 rain streaks, 1 snow flakes, 5 embers, 3 spinning stars,
        // 0 sharp sparks. A preset that picked the wrong one would look nothing like its name.
        int expected = preset switch
        {
            WeatherParticlePreset.RainStorm => 4,
            WeatherParticlePreset.SnowfallDrift => 1,
            WeatherParticlePreset.FireEmbers => 5,
            WeatherParticlePreset.SakuraPetals => 3,
            _ => 0,
        };
        Assert.Equal(expected, settings.Preset);

        Assert.Equal((uint)WeatherAndEmbersLibrary.DefaultSeed, settings.Seed);
        Assert.InRange(settings.Count, 10, 600);
        Assert.InRange(settings.Speed, 0, 1200);
        Assert.InRange(settings.Gravity, -800, 800);
        Assert.InRange(settings.Turbulence, 0, 200);
        Assert.InRange(settings.Size, 2, 64);
        Assert.InRange(settings.LifeSeconds, .2, 8);
        Assert.InRange(settings.Glow, 0, 1);
        Assert.InRange(settings.EmitterX, 0, 1);
        Assert.InRange(settings.EmitterY, 0, 1);
        Assert.InRange(settings.SpreadX, 0, 1);
        Assert.InRange(settings.SpreadY, 0, 1);
        Assert.InRange(settings.DirectionDeg, -180, 180);
        Assert.InRange(settings.ConeDeg, 0, 360);
        Assert.True(settings.ColorStart.IsValid);
        Assert.True(settings.ColorEnd.IsValid);
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void TheFieldMovesInsideItsWindow(WeatherParticlePreset preset)
    {
        var doc = Staged();
        Assert.NotNull(Apply(doc, preset));

        byte[] first = FrameBytes(doc, Start);
        byte[] middle = FrameBytes(doc, Mid);
        byte[] last = FrameBytes(doc, End - 1);

        // The particles are placed by the clip's own time base, so the window is an animation.
        Assert.NotEqual(first, middle);
        Assert.NotEqual(middle, last);
        Assert.NotEqual(first, last);
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void NothingRendersOutsideTheRequestedRange(WeatherParticlePreset preset)
    {
        var doc = Staged();
        byte[] beforeStart = FrameBytes(doc, Start - 1);
        byte[] atEnd = FrameBytes(doc, End);
        byte[] atZero = FrameBytes(doc, 0);
        byte[] atLast = FrameBytes(doc, LastFrameOfTimeline);

        Assert.NotNull(Apply(doc, preset));
        AssertClipsInside(doc);

        // Frames on either side of the clip stay byte identical to the untouched shot.
        Assert.Equal(beforeStart, FrameBytes(doc, Start - 1));
        Assert.Equal(atEnd, FrameBytes(doc, End));
        Assert.Equal(atZero, FrameBytes(doc, 0));
        Assert.Equal(atLast, FrameBytes(doc, LastFrameOfTimeline));
        // ...while the middle of the clip is unmistakably changed.
        Assert.NotEqual(beforeStart, FrameBytes(doc, Mid));
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void SameArgumentsAlwaysRenderTheSameBytes(WeatherParticlePreset preset)
    {
        var first = Staged();
        var second = Staged();

        Assert.NotNull(Apply(first, preset));
        Assert.NotNull(Apply(second, preset));

        foreach (int frame in new[] { Start, Mid, End - 1 })
            Assert.Equal(FrameBytes(first, frame), FrameBytes(second, frame));

        // The settings, not just the pixels, are a pure function of the arguments.
        var firstSettings = SettingsOf(first, first.Snapshot.Manifest.Layers[^1].Id);
        var secondSettings = SettingsOf(second, second.Snapshot.Manifest.Layers[^1].Id);
        Assert.Equal(firstSettings.Count, secondSettings.Count);
        Assert.Equal(firstSettings.Speed, secondSettings.Speed, 6);
        Assert.Equal(firstSettings.Gravity, secondSettings.Gravity, 6);
        Assert.Equal(firstSettings.Turbulence, secondSettings.Turbulence, 6);
        Assert.Equal(firstSettings.Size, secondSettings.Size, 6);
        Assert.Equal(firstSettings.Seed, secondSettings.Seed);
    }

    [Fact]
    public void SeedsAndIntensitiesChangeTheField()
    {
        foreach (var preset in Enum.GetValues<WeatherParticlePreset>())
        {
            var seeded = Staged();
            var reseeded = Staged();
            Assert.NotNull(Apply(seeded, preset, seed: 42));
            Assert.NotNull(Apply(reseeded, preset, seed: 43));
            Assert.NotEqual(FrameBytes(seeded, Mid), FrameBytes(reseeded, Mid));

            var dim = Staged();
            var bright = Staged();
            Assert.NotNull(Apply(dim, preset, intensity: .25));
            Assert.NotNull(Apply(bright, preset, intensity: 1));
            Assert.NotEqual(FrameBytes(dim, Mid), FrameBytes(bright, Mid));
        }
    }

    [Fact]
    public void EveryPresetDrawsADistinctField()
    {
        var presets = Enum.GetValues<WeatherParticlePreset>();
        var frames = new Dictionary<WeatherParticlePreset, byte[]>();
        foreach (var preset in presets)
        {
            var doc = Staged();
            Assert.NotNull(Apply(doc, preset));
            frames[preset] = FrameBytes(doc, Mid);
        }

        for (int left = 0; left < presets.Length; left++)
            for (int right = left + 1; right < presets.Length; right++)
                Assert.True(Difference(frames[presets[left]], frames[presets[right]]) > 40,
                    $"Presets {presets[left]} and {presets[right]} render the same field; each needs its own look.");
    }

    // --- history and document state ---

    [Theory]
    [MemberData(nameof(Presets))]
    public void OneUndoRestoresLayersTimelineAndPixels(WeatherParticlePreset preset)
    {
        var doc = Staged();
        int layers = doc.Snapshot.Manifest.Layers.Count;
        int images = doc.Snapshot.Images.Count;
        byte[] before = FrameBytes(doc, Mid);

        var created = Assert.IsType<ProjectLayerRecord>(Apply(doc, preset));
        Assert.NotEqual(before, FrameBytes(doc, Mid));
        Assert.False(doc.Snapshot.Images.ContainsKey(created.Id));

        Assert.True(doc.Undo());
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(before, FrameBytes(doc, Mid));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void RepeatedCallsStackWithoutConflictingNamesOrIds(WeatherParticlePreset preset)
    {
        var doc = Staged();
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.NotNull(Apply(doc, preset));
        Assert.NotNull(Apply(doc, preset));
        Assert.Equal(before + 2, doc.Snapshot.Manifest.Layers.Count);

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Id).Distinct().Count());
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Name).Distinct().Count());
        AssertClipsInside(doc);

        Assert.True(doc.Undo());
        Assert.Equal(before + 1, doc.Snapshot.Manifest.Layers.Count);
        Assert.True(doc.Undo());
        Assert.Equal(before, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void ExistingTimelineIsExtendedWithoutMovingTheClip()
    {
        var doc = Staged();
        Assert.True(doc.SetAnimationSettings(24, 15, true));

        Assert.NotNull(Apply(doc, WeatherParticlePreset.RainStorm));
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(End, timeline.DurationFrames);
        // The document's own frame rate and loop flag survive the preset.
        Assert.Equal(15, timeline.FramesPerSecond);
        Assert.True(timeline.Loop);
        AssertClipsInside(doc);

        Assert.True(doc.Undo());
        Assert.Equal(24, doc.Snapshot.Manifest.Timeline!.DurationFrames);
    }

    [Fact]
    public void TheWindowIsClosedByTheClipAndTheFieldAnimateFromItsTimeBase()
    {
        var doc = Staged();
        var created = Assert.IsType<ProjectLayerRecord>(Apply(doc, WeatherParticlePreset.ElectricSparks));

        // No EffectAmount keys: the preset carries its strength for the whole window, and the motion
        // comes from the clip's own time base, so there is nothing to leak past either edge.
        var track = Assert.Single(doc.Snapshot.Manifest.Timeline!.Tracks, candidate => candidate.LayerId == created.Id);
        Assert.Empty(track.EffectAmount);
        Assert.Empty(track.Opacity);
        Assert.NotEqual(FrameBytes(doc, Start), FrameBytes(doc, Start + 1));
    }

    [Fact]
    public async Task SaveReopenRoundTripPreservesTheSettingsAndTheFrames()
    {
        // Beside the test assembly rather than in the system temp folder: a packaged test host can be
        // sandboxed to the workspace, and a refused write would fail the save rather than the preset.
        string path = Path.Combine(AppContext.BaseDirectory, "weather-" + Guid.NewGuid().ToString("N") + ".comp");
        try
        {
            var doc = Staged();
            var created = Assert.IsType<ProjectLayerRecord>(Apply(doc, WeatherParticlePreset.SakuraPetals, seed: 7));
            var authored = SettingsOf(doc, created.Id);
            byte[] expected = FrameBytes(doc, Mid);

            await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path);
            var loaded = await ProjectStore.LoadAsync(path);
            Assert.Equal(26, loaded.Manifest.Version);
            ProjectValidator.Validate(loaded.Manifest);

            var restored = loaded.Manifest.Layers.Single(layer => layer.Id == created.Id).Adjustment!;
            Assert.Equal(AdjustmentKind.ParticleSystem, restored.Kind);
            var settings = Assert.IsType<ParticleSystemSettings>(restored.ParticleSystemSettings);
            Assert.Equal(authored.Preset, settings.Preset);
            Assert.Equal(authored.Count, settings.Count);
            Assert.Equal(authored.Strength, settings.Strength, 6);
            Assert.Equal(authored.EmitterX, settings.EmitterX, 6);
            Assert.Equal(authored.EmitterY, settings.EmitterY, 6);
            Assert.Equal(authored.SpreadX, settings.SpreadX, 6);
            Assert.Equal(authored.SpreadY, settings.SpreadY, 6);
            Assert.Equal(authored.Speed, settings.Speed, 6);
            Assert.Equal(authored.DirectionDeg, settings.DirectionDeg, 6);
            Assert.Equal(authored.ConeDeg, settings.ConeDeg, 6);
            Assert.Equal(authored.Gravity, settings.Gravity, 6);
            Assert.Equal(authored.Turbulence, settings.Turbulence, 6);
            Assert.Equal(authored.Size, settings.Size, 6);
            Assert.Equal(authored.LifeSeconds, settings.LifeSeconds, 6);
            Assert.Equal(authored.Glow, settings.Glow, 6);
            Assert.Equal(authored.Additive, settings.Additive);
            Assert.Equal(authored.Seed, settings.Seed);
            Assert.True(settings.ColorStart.Equals(authored.ColorStart));
            Assert.True(settings.ColorEnd.Equals(authored.ColorEnd));

            // The clip, the settings and the pixels survive the package exactly as the MCP save path writes them.
            AssertClipsInside(new EditorDocument(loaded));
            Assert.Equal(expected, new CanvasCompositor(AnimationEvaluator.Evaluate(loaded, Mid)).Render().Pixels);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    // --- arguments ---

    [Fact]
    public void IllegalRangesAndUndefinedPresetsAreRefusedWithoutTouchingTheDocument()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count, images = doc.Snapshot.Images.Count;
        int version = doc.Snapshot.Manifest.Version;

        Assert.Null(Add(doc, End, Start));                       // reversed
        Assert.Null(Add(doc, Start, Start));                     // empty
        Assert.Null(Add(doc, Start, Start + 1));                 // one frame
        Assert.Null(Add(doc, -1, End));                          // negative start
        Assert.Null(Add(doc, 0, ProjectTimeline.MaxFrames + 1)); // past the timeline ceiling
        Assert.Null(Add(doc, ProjectTimeline.MaxFrames, ProjectTimeline.MaxFrames + 1));
        Assert.Null(WeatherAndEmbersLibrary.ApplyWeather(doc, (WeatherParticlePreset)99, Start, End));
        Assert.Null(WeatherAndEmbersLibrary.ApplyWeather(doc, (WeatherParticlePreset)(-1), Start, End));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(version, doc.Snapshot.Manifest.Version);
        Assert.False(doc.CanUndo);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        static ProjectLayerRecord? Add(EditorDocument document, int start, int end) =>
            WeatherAndEmbersLibrary.ApplyWeather(document, WeatherParticlePreset.SnowfallDrift, start, end);
    }

    [Fact]
    public void EveryPresetThrowsOnAMissingDocument()
    {
        foreach (var preset in Enum.GetValues<WeatherParticlePreset>())
            Assert.Throws<ArgumentNullException>(() => WeatherAndEmbersLibrary.ApplyWeather(null!, preset, Start, End));
    }

    [Fact]
    public void NonFiniteIntensityFallsBackToItsDefaultAndFiniteIntensityIsClamped()
    {
        var reference = Staged();
        Assert.NotNull(Apply(reference, WeatherParticlePreset.FireEmbers));

        var nan = Staged();
        Assert.NotNull(Apply(nan, WeatherParticlePreset.FireEmbers, intensity: double.NaN));
        var infinite = Staged();
        Assert.NotNull(Apply(infinite, WeatherParticlePreset.FireEmbers, intensity: double.PositiveInfinity));
        var negativeInfinite = Staged();
        Assert.NotNull(Apply(negativeInfinite, WeatherParticlePreset.FireEmbers, intensity: double.NegativeInfinity));

        Assert.Equal(FrameBytes(reference, Mid), FrameBytes(nan, Mid));
        Assert.Equal(FrameBytes(reference, Mid), FrameBytes(infinite, Mid));
        Assert.Equal(FrameBytes(reference, Mid), FrameBytes(negativeInfinite, Mid));

        var floor = Staged();
        var zero = Staged();
        Assert.NotNull(Apply(floor, WeatherParticlePreset.FireEmbers, intensity: -5));
        Assert.NotNull(Apply(zero, WeatherParticlePreset.FireEmbers, intensity: 0));
        Assert.Equal(FrameBytes(zero, Mid), FrameBytes(floor, Mid));
        // Zero intensity is a legal, silent clip: it keeps the window but emits nothing.
        Assert.Equal(0, SettingsOf(floor, floor.Snapshot.Manifest.Layers[^1].Id).Strength, 6);

        var ceiling = Staged();
        var beyond = Staged();
        Assert.NotNull(Apply(ceiling, WeatherParticlePreset.FireEmbers, intensity: 1));
        Assert.NotNull(Apply(beyond, WeatherParticlePreset.FireEmbers, intensity: 5));
        Assert.Equal(FrameBytes(ceiling, Mid), FrameBytes(beyond, Mid));
        Assert.Equal(100, SettingsOf(beyond, beyond.Snapshot.Manifest.Layers[^1].Id).Strength, 6);
    }

    [Fact]
    public void AFullLayerStackIsRefusedBeforeAnythingIsWritten()
    {
        var doc = FullDocument();
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.Null(Apply(doc, WeatherParticlePreset.RainStorm));
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
    }

    // --- degenerate canvases ---

    [Theory]
    [InlineData(1024, 1)]
    [InlineData(1, 800)]
    [InlineData(1, 1)]
    [InlineData(30_000, 1)]
    public void DegenerateCanvasesStillProduceAValidManifest(int width, int height)
    {
        var doc = EditorDocument.Create(width, height);
        foreach (var preset in Enum.GetValues<WeatherParticlePreset>())
        {
            var created = Apply(doc, preset);
            Assert.NotNull(created);
            var settings = SettingsOf(doc, created!.Id);
            Assert.True(settings.IsValid, $"{preset} produced invalid settings on a {width}x{height} canvas.");
            // A one-pixel-tall plate keeps the tuning inside the renderer's ranges instead of clamping
            // at the top of a range it never should have reached.
            Assert.InRange(settings.Size, 2, 64);
            Assert.InRange(settings.Speed, 0, 1200);
        }
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        AssertClipsInside(doc);
    }

    [Fact]
    public void TheWholeShelfStacksOnOneDocument()
    {
        var doc = Staged();
        int before = doc.Snapshot.Manifest.Layers.Count;
        foreach (var preset in Enum.GetValues<WeatherParticlePreset>())
            Assert.NotNull(Apply(doc, preset));

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(before + 5, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Name).Distinct().Count());
        AssertClipsInside(doc);
        Assert.True(Difference(FrameBytes(doc, Mid), FrameBytes(doc, End)) > MinimumChangedBytes);
    }
}
