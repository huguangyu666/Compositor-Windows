using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit coverage for <see cref="TimelineStoryboardAssembler"/>: multi-shot storyboards lay their
/// clips end to end with no shared and no empty frame, every generated layer is clipped strictly
/// inside its own shot, motion never unscales a plate below canvas coverage, optional transitions,
/// overlays, beat accents and grain compose without leaking onto a neighbor, the result survives a
/// <c>.comp</c> save and reload, one Undo removes the whole assembly, and an unsupported spec is
/// refused without touching the document.
/// </summary>
public sealed class TimelineStoryboardAssemblerTests
{
    private static StoryboardShotSpec Shot(string name, string color, int frames, string motion = "static",
        string transition = "none", string overlay = "none", bool beatSync = false, double intensity = 1.0) => new()
    {
        Name = name,
        FallbackColor = color,
        DurationFrames = frames,
        MotionStyle = motion,
        MotionIntensity = intensity,
        TransitionIn = transition,
        OverlayVfx = overlay,
        BeatSync = beatSync,
    };

    private static Surface Render(EditorDocument doc, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render();

    private static Surface Render(ProjectSnapshot snapshot, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(snapshot, frame)).Render();

    private static ProjectTimeline Timeline(EditorDocument doc) =>
        Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);

    private static (byte R, byte G, byte B, byte A) PixelAt(Surface surface, int x, int y)
    {
        int index = y * surface.Stride + x * 4;
        return (surface.Pixels[index], surface.Pixels[index + 1], surface.Pixels[index + 2], surface.Pixels[index + 3]);
    }

    private static (byte R, byte G, byte B) Color(string hex) => hex.Length == 7
        ? (Convert.ToByte(hex[1..3], 16), Convert.ToByte(hex[3..5], 16), Convert.ToByte(hex[5..7], 16))
        : throw new ArgumentException("Use #RRGGBB.");

    /// <summary>The clip the assembler promises for the shot list: [in, in + duration) laid end to end.</summary>
    private static (int In, int Out)[] ExpectedRanges(IEnumerable<int> durations)
    {
        var ranges = new List<(int, int)>();
        int frame = 0;
        foreach (int duration in durations)
        {
            ranges.Add((frame, frame + duration));
            frame += duration;
        }
        return [.. ranges];
    }

    /// <summary>Every track the assembly published, clipped inside one shot, with every key inside its clip.</summary>
    private static void AssertTracksClosedInsideShots(EditorDocument doc, StoryboardAssemblyResult result)
    {
        var timeline = Timeline(doc);
        Assert.Equal(result.TotalFrames, timeline.DurationFrames);
        Assert.Equal(result.Fps, timeline.FramesPerSecond);
        Assert.True(timeline.IsValidFor(doc.Snapshot.Manifest.Layers), "The assembly published a timeline the validator refuses.");
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        var grainTracks = doc.Snapshot.Manifest.Layers
            .Where(layer => layer.Adjustment?.Kind == AdjustmentKind.Grain).Select(layer => layer.Id).ToHashSet();
        foreach (var track in timeline.Tracks)
        {
            if (grainTracks.Contains(track.LayerId))
            {
                // The finishing grain pass is the one layer that deliberately spans the whole storyboard.
                Assert.Equal(0, track.InFrame);
                Assert.Equal(result.TotalFrames, track.OutFrame);
                continue;
            }
            var owner = result.Shots.FirstOrDefault(range => track.InFrame >= range.InFrame && track.OutFrame <= range.OutFrame);
            Assert.True(owner is not null,
                $"Track {track.LayerId} clips [{track.InFrame}, {track.OutFrame}), outside every shot.");
            Assert.True(track.OutFrame > track.InFrame, "A clip must stay open for at least one frame.");
            foreach (var property in Enum.GetValues<AnimationProperty>())
                foreach (var key in track.Keys(property))
                    Assert.True(key.Frame >= track.InFrame && key.Frame < track.OutFrame,
                        $"{property} key at {key.Frame} escapes the clip [{track.InFrame}, {track.OutFrame}).");
        }
    }

    [Fact]
    public void FourShotsAssembleIntoOneClosedTimelineAndUndoInOneStep()
    {
        var doc = EditorDocument.Create(160, 90);
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;
        int imagesBefore = doc.Snapshot.Images.Count;
        var spec = new StoryboardSpec
        {
            Width = 160,
            Height = 90,
            Fps = 60,
            Shots = [Shot("Opening", "#101820", 12), Shot("Push", "#203040", 7), Shot("Whip", "#304050", 20), Shot("Outro", "#405060", 5)],
        };

        var result = TimelineStoryboardAssembler.Assemble(doc, spec);

        Assert.NotNull(result);
        Assert.Equal(160, result.Width);
        Assert.Equal(90, result.Height);
        Assert.Equal(60, result.Fps);
        Assert.Equal(44, result.TotalFrames);
        Assert.Equal(4, result.Shots.Count);
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count - layersBefore, result.LayerCount);
        Assert.Equal(4, result.LayerCount);

        var expected = ExpectedRanges([12, 7, 20, 5]);
        for (int index = 0; index < expected.Length; index++)
        {
            Assert.Equal(index, result.Shots[index].Index);
            Assert.Equal(expected[index].In, result.Shots[index].InFrame);
            Assert.Equal(expected[index].Out, result.Shots[index].OutFrame);
            Assert.Equal(expected[index].Out - expected[index].In, result.Shots[index].Frames);
            Assert.Equal("static", result.Shots[index].MotionStyle);
            Assert.Equal("none", result.Shots[index].TransitionIn);
            Assert.Equal("none", result.Shots[index].OverlayVfx);
        }
        AssertTracksClosedInsideShots(doc, result);

        // Exactly one plate is visible on every single frame: no shared boundary and no hole.
        var plates = result.Shots.ToDictionary(range => range.PlateLayerId, range => Timeline(doc).Tracks.Single(track => track.LayerId == range.PlateLayerId));
        for (int frame = 0; frame < result.TotalFrames; frame++)
            Assert.Equal(1, plates.Values.Count(track => frame >= track.InFrame && frame < track.OutFrame));

        // Rendering every frame proves the same thing: a hole would show the white background instead
        // of one of the four plates, and a shared boundary would blend two of them.
        var colors = new[] { Color("#101820"), Color("#203040"), Color("#304050"), Color("#405060") };
        var palette = colors.ToHashSet();
        for (int frame = 0; frame < result.TotalFrames; frame++)
        {
            var pixel = PixelAt(Render(doc, frame), 80, 45);
            Assert.Equal((byte)255, pixel.A);
            Assert.Contains((pixel.R, pixel.G, pixel.B), palette);
        }

        // The picture on each frame is that shot's own plate, at the center of the canvas.
        for (int index = 0; index < result.Shots.Count; index++)
        {
            var range = result.Shots[index];
            var pixel = PixelAt(Render(doc, range.InFrame + range.Frames / 2), 80, 45);
            Assert.Equal(colors[index], (pixel.R, pixel.G, pixel.B));
            Assert.Equal((byte)255, pixel.A);
        }

        Assert.True(doc.Undo());
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(layersBefore, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(imagesBefore, doc.Snapshot.Images.Count);
    }

    [Fact]
    public void SingleFrameShotsStillChainExactly()
    {
        var doc = EditorDocument.Create(64, 48);
        var spec = new StoryboardSpec
        {
            Width = 64,
            Height = 48,
            Fps = 30,
            Shots =
            [
                Shot("A", "#102030", 1, transition: "flash"),
                Shot("B", "#203040", 2),
                Shot("C", "#304050", 1, transition: "sweep_wipe", overlay: "sunburst"),
                Shot("D", "#405060", 6),
            ],
        };

        var result = TimelineStoryboardAssembler.Assemble(doc, spec);

        Assert.NotNull(result);
        Assert.Equal(10, result.TotalFrames);
        var expected = ExpectedRanges([1, 2, 1, 6]);
        for (int index = 0; index < expected.Length; index++)
            Assert.Equal(expected[index], (result.Shots[index].InFrame, result.Shots[index].OutFrame));
        AssertTracksClosedInsideShots(doc, result);

        // A one-frame shot has no room for an entrance, so the plan reports the transition it really
        // applied and still closes every layer's clip.
        Assert.Equal("none", result.Shots[0].TransitionIn);
        Assert.Equal("none", result.Shots[2].TransitionIn);
    }

    [Theory]
    [InlineData("flash", "none")]
    [InlineData("sweep_wipe", "none")]
    [InlineData("chromatic_split", "none")]
    [InlineData("none", "slanted_bars")]
    [InlineData("none", "sunburst")]
    [InlineData("none", "dual_laser")]
    [InlineData("flash", "slanted_bars")]
    [InlineData("sweep_wipe", "sunburst")]
    [InlineData("chromatic_split", "dual_laser")]
    public void TransitionsAndOverlaysStayInsideTheirOwnShot(string transition, string overlay)
    {
        var doc = EditorDocument.Create(96, 64);
        var spec = new StoryboardSpec
        {
            Width = 96,
            Height = 64,
            Fps = 30,
            Shots =
            [
                Shot("Hero", "#223344", 14, motion: "zoom_in", transition: transition, overlay: overlay),
                Shot("Tail", "#556677", 10, motion: "whip_left"),
            ],
        };

        var result = TimelineStoryboardAssembler.Assemble(doc, spec);

        Assert.NotNull(result);
        Assert.Equal(24, result.TotalFrames);
        Assert.Equal(transition, result.Shots[0].TransitionIn);
        Assert.Equal(overlay, result.Shots[0].OverlayVfx);
        AssertTracksClosedInsideShots(doc, result);
        Assert.True(Timeline(doc).Tracks.Count > result.Shots.Count, "The shot should have added effect layers.");

        // Effects exist over the first shot only; the second shot carries nothing but its own plate.
        var tail = result.Shots[1];
        var tailTracks = Timeline(doc).Tracks.Where(track => track.InFrame >= tail.InFrame).ToArray();
        Assert.Single(tailTracks);
        Assert.Equal(tail.PlateLayerId, tailTracks[0].LayerId);

        // The camera move never scales a plate below its canvas coverage.
        var plate = Timeline(doc).Tracks.Single(track => track.LayerId == result.Shots[0].PlateLayerId);
        foreach (var key in plate.ScaleX.Concat(plate.ScaleY))
            Assert.True(key.Value >= 1.0, $"A motion key scaled the plate to {key.Value}, which can expose the canvas edge.");
        Assert.True(plate.ScaleX[^1].Value > plate.ScaleX[0].Value, "zoom_in must magnify toward the tail.");
    }

    [Fact]
    public void FilmGrainCoversTheWholeStoryboardAndOnlyThat()
    {
        var doc = EditorDocument.Create(80, 45);
        var spec = new StoryboardSpec
        {
            Width = 80,
            Height = 45,
            Fps = 24,
            AddFilmGrain = true,
            Shots = [Shot("A", "#101010", 9), Shot("B", "#202020", 6)],
        };

        var result = TimelineStoryboardAssembler.Assemble(doc, spec);

        Assert.NotNull(result);
        var timeline = Timeline(doc);
        var grain = Assert.Single(timeline.Tracks, track => doc.Snapshot.Manifest.Layers
            .Single(layer => layer.Id == track.LayerId).Adjustment?.Kind == AdjustmentKind.Grain);
        Assert.Equal(0, grain.InFrame);
        Assert.Equal(15, grain.OutFrame);
        var effect = doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == grain.LayerId).Adjustment!;
        // AddAdjustment would seed Grain randomly; the assembly replaces that with one fixed seed,
        // so the same storyboard is always the same bytes (the determinism test renders the proof).
        Assert.NotEqual(0u, effect.GrainSettings!.Seed);
        Assert.Equal(18d, effect.GrainSettings.Amount);
        AssertTracksClosedInsideShots(doc, result);
    }

    [Fact]
    public void BeatSyncAccentsLandOnTheTempoGridAndOnlyInsideTheShot()
    {
        var doc = EditorDocument.Create(96, 54);
        var spec = new StoryboardSpec
        {
            Width = 96,
            Height = 54,
            Fps = 60,
            BeatsPerMinute = 120, // one beat every 30 frames
            Shots = [Shot("A", "#101820", 40, beatSync: true), Shot("B", "#203040", 40)],
        };

        var result = TimelineStoryboardAssembler.Assemble(doc, spec);

        Assert.NotNull(result);
        var timeline = Timeline(doc);
        var pulses = timeline.Tracks.Where(track =>
            doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == track.LayerId).Name.Contains("Beat Pulse")).ToArray();
        var pulse = Assert.Single(pulses);
        Assert.Equal(0, pulse.InFrame);
        Assert.Equal(40, pulse.OutFrame);
        // Beats at 0 and 30 in the first shot, with the frame before each held dark and the settle after each.
        Assert.Equal(new[] { 0, 1, 2, 29, 30, 31, 32 }, pulse.EffectAmount.Select(key => key.Frame));
        Assert.Equal(34d, pulse.EffectAmount.Max(key => key.Value));
        Assert.All(pulse.EffectAmount, key => Assert.InRange(key.Frame, 0, 39));
        AssertTracksClosedInsideShots(doc, result);

        // Second shot did not opt in, so it carries no accent layer at all.
        Assert.DoesNotContain(timeline.Tracks, track => doc.Snapshot.Manifest.Layers
            .Single(layer => layer.Id == track.LayerId).Name.Contains("B Beat"));
    }

    [Fact]
    public void TheStoryboardCanvasWinsOverTheDocumentCanvas()
    {
        var doc = EditorDocument.Create(64, 40);
        var spec = new StoryboardSpec
        {
            Width = 120,
            Height = 80,
            Fps = 30,
            Shots = [Shot("Wide", "#102030", 5)],
        };

        var result = TimelineStoryboardAssembler.Assemble(doc, spec);

        Assert.NotNull(result);
        Assert.Equal(120, result.Width);
        Assert.Equal(80, result.Height);
        Assert.Equal(120, doc.Snapshot.Manifest.Width);
        Assert.Equal(80, doc.Snapshot.Manifest.Height);
        var plate = doc.Snapshot.Images[result.Shots[0].PlateLayerId];
        Assert.Equal(120, plate.Width);
        Assert.Equal(80, plate.Height);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void ImageShotsAreCoverFittedToAnOpaqueCanvasPlate()
    {
        using var folder = new TempFolder();
        string path = folder.WritePng("hero.png", 64, 32);
        var doc = EditorDocument.Create(120, 80);
        var spec = new StoryboardSpec
        {
            Width = 120,
            Height = 80,
            Fps = 30,
            Shots = [new() { Name = "Hero", ImagePath = path, FallbackColor = "#050607", DurationFrames = 6 }],
        };

        var result = TimelineStoryboardAssembler.Assemble(doc, spec);

        Assert.NotNull(result);
        var plate = doc.Snapshot.Images[result.Shots[0].PlateLayerId];
        Assert.Equal(120, plate.Width);
        Assert.Equal(80, plate.Height);
        for (int index = 0; index < plate.Pixels.Length; index += 4)
        {
            int alpha = plate.Pixels[index + 3];
            Assert.Equal(255, alpha);
            Assert.True(plate.Pixels[index] <= alpha && plate.Pixels[index + 1] <= alpha && plate.Pixels[index + 2] <= alpha,
                "Generated plate pixels must stay premultiplied.");
        }

        // The cover fit fills the canvas: every corner and the center carry picture, not backing color.
        var rendered = Render(doc, 0);
        foreach (var (x, y) in new[] { (0, 0), (119, 0), (0, 79), (119, 79), (60, 40) })
        {
            var pixel = PixelAt(rendered, x, y);
            Assert.NotEqual(Color("#050607"), (pixel.R, pixel.G, pixel.B));
            Assert.Equal((byte)255, pixel.A);
        }
        AssertTracksClosedInsideShots(doc, result);
    }

    [Fact]
    public void TransparentImagePixelsShowTheFallbackColorThroughThem()
    {
        using var folder = new TempFolder();
        string path = folder.WriteCutoutPng("cutout.png", 32, 32);
        var doc = EditorDocument.Create(64, 64);
        var spec = new StoryboardSpec
        {
            Width = 64,
            Height = 64,
            Fps = 30,
            Shots = [new() { Name = "Cutout", ImagePath = path, FallbackColor = "#112233", DurationFrames = 4 }],
        };

        var result = TimelineStoryboardAssembler.Assemble(doc, spec);

        Assert.NotNull(result);
        var plate = doc.Snapshot.Images[result.Shots[0].PlateLayerId];
        // The transparent half keeps the backing color untouched...
        Assert.Equal(((byte)17, (byte)34, (byte)51, (byte)255), PixelAt(plate, 10, 32));
        // ...and the opaque half carries the picture (the bicubic cover fit may ring by a level or two).
        var picture = PixelAt(plate, 55, 32);
        Assert.Equal((byte)255, picture.A);
        Assert.InRange(picture.R, 196, 204);
        Assert.InRange(picture.G, 116, 124);
        Assert.InRange(picture.B, 56, 64);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void TheSameSpecAlwaysPublishesTheSameBytes()
    {
        using var folder = new TempFolder();
        string path = folder.WritePng("plate.png", 48, 27);
        StoryboardSpec Spec() => new()
        {
            Width = 96,
            Height = 54,
            Fps = 60,
            AddFilmGrain = true,
            BeatsPerMinute = 96,
            BeatOffsetFrames = 4,
            Shots =
            [
                new() { Name = "Image", ImagePath = path, DurationFrames = 17, MotionStyle = "zoom_out", TransitionIn = "flash", OverlayVfx = "sunburst" },
                Shot("Wipe", "#301020", 21, motion: "whip_right", transition: "sweep_wipe", overlay: "slanted_bars", beatSync: true),
                Shot("Laser", "#0A2A3A", 13, motion: "dolly_rise", transition: "chromatic_split", overlay: "dual_laser"),
            ],
        };

        var first = EditorDocument.Create(96, 54);
        var second = EditorDocument.Create(96, 54);
        var firstResult = TimelineStoryboardAssembler.Assemble(first, Spec());
        var secondResult = TimelineStoryboardAssembler.Assemble(second, Spec());

        Assert.NotNull(firstResult);
        Assert.NotNull(secondResult);
        Assert.Equal(firstResult.TotalFrames, secondResult.TotalFrames);
        Assert.Equal(firstResult.Shots.Select(range => (range.InFrame, range.OutFrame, range.Name)),
            secondResult.Shots.Select(range => (range.InFrame, range.OutFrame, range.Name)));
        foreach (int frame in new[] { 0, 3, 16, 17, 30, secondResult.TotalFrames - 1 })
            Assert.Equal(Render(first, frame).Pixels, Render(second, frame).Pixels);
    }

    [Fact]
    public async Task SavedProjectReloadsWithEveryRangeKeyAndFrame()
    {
        using var folder = new TempFolder();
        string path = folder.WritePng("middle.png", 40, 24);
        var doc = EditorDocument.Create(96, 54);
        var spec = new StoryboardSpec
        {
            Width = 96,
            Height = 54,
            Fps = 30,
            AddFilmGrain = true,
            BeatsPerMinute = 120,
            Shots =
            [
                Shot("Opening", "#101820", 10, motion: "zoom_in", transition: "flash", overlay: "slanted_bars"),
                new() { Name = "Middle", ImagePath = path, DurationFrames = 12, MotionStyle = "whip_left", TransitionIn = "chromatic_split", BeatSync = true },
                Shot("Close", "#405060", 8, motion: "dolly_rise", overlay: "dual_laser"),
            ],
        };
        var result = TimelineStoryboardAssembler.Assemble(doc, spec);
        Assert.NotNull(result);
        var savedTimeline = Timeline(doc);
        var savedTracks = savedTimeline.Tracks.Select(track => (track.LayerId, track.InFrame, track.OutFrame,
            Keys: string.Join(';', Enum.GetValues<AnimationProperty>().Select(property =>
                $"{property}=" + string.Join(',', track.Keys(property).Select(key => $"{key.Frame}:{key.Value:R}:{key.Interpolation}")))))).ToArray();
        var savedLayers = doc.Snapshot.Manifest.Layers.Select(layer => (layer.Id, layer.Name, layer.Adjustment?.Kind)).ToArray();
        var before = new[] { 0, 5, 10, 16, 29 }.Select(frame => (frame, bytes: Render(doc, frame).Pixels.ToArray())).ToArray();

        await ProjectStore.SaveAsync(doc.Snapshot, folder.Path);
        var reloaded = await ProjectStore.LoadAsync(folder.Path);

        ProjectValidator.Validate(reloaded.Manifest);
        Assert.Equal(96, reloaded.Manifest.Width);
        Assert.Equal(54, reloaded.Manifest.Height);
        var timeline = Assert.IsType<ProjectTimeline>(reloaded.Manifest.Timeline);
        Assert.Equal(30, timeline.DurationFrames);
        Assert.Equal(30, timeline.FramesPerSecond);
        Assert.True(timeline.IsValidFor(reloaded.Manifest.Layers));
        Assert.Equal(savedLayers, reloaded.Manifest.Layers.Select(layer => (layer.Id, layer.Name, layer.Adjustment?.Kind)).ToArray());
        Assert.Equal(savedTracks, timeline.Tracks.Select(track => (track.LayerId, track.InFrame, track.OutFrame,
            Keys: string.Join(';', Enum.GetValues<AnimationProperty>().Select(property =>
                $"{property}=" + string.Join(',', track.Keys(property).Select(key => $"{key.Frame}:{key.Value:R}:{key.Interpolation}")))))).ToArray());
        foreach (var range in result.Shots)
        {
            var reloadedTrack = Assert.Single(timeline.Tracks, track => track.LayerId == range.PlateLayerId);
            Assert.Equal((range.InFrame, range.OutFrame), (reloadedTrack.InFrame, reloadedTrack.OutFrame));
        }

        foreach (var (frame, bytes) in before)
            Assert.Equal(bytes, Render(reloaded, frame).Pixels);
    }

    [Theory]
    [InlineData("no-shots")]
    [InlineData("null-shots")]
    [InlineData("too-many-shots")]
    [InlineData("zero-width")]
    [InlineData("zero-height")]
    [InlineData("zero-fps")]
    [InlineData("too-fast-fps")]
    [InlineData("zero-duration")]
    [InlineData("negative-duration")]
    [InlineData("over-long-storyboard")]
    [InlineData("unknown-motion")]
    [InlineData("unknown-transition")]
    [InlineData("unknown-overlay")]
    [InlineData("weak-intensity")]
    [InlineData("strong-intensity")]
    [InlineData("non-finite-intensity")]
    [InlineData("missing-image")]
    [InlineData("bad-color")]
    [InlineData("no-picture")]
    [InlineData("slow-tempo")]
    [InlineData("negative-beat-offset")]
    public void InvalidSpecsAreRefusedAndLeaveTheDocumentUntouched(string kind)
    {
        var doc = EditorDocument.Create(80, 45);
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        int imagesBefore = doc.Snapshot.Images.Count;
        var spec = InvalidSpec(kind);

        Assert.Null(TimelineStoryboardAssembler.Assemble(doc, spec));

        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(imagesBefore, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.Undo());
    }

    private static StoryboardSpec InvalidSpec(string kind) => kind switch
    {
        "no-shots" => new() { Width = 80, Height = 45, Shots = [] },
        "null-shots" => new() { Width = 80, Height = 45, Shots = null! },
        "too-many-shots" => new() { Width = 80, Height = 45, Shots = [.. Enumerable.Repeat(Shot("A", "#101010", 1), TimelineStoryboardAssembler.MaxShots + 1)] },
        "zero-width" => new() { Width = 0, Height = 45, Shots = [Shot("A", "#101010", 3)] },
        "zero-height" => new() { Width = 80, Height = 0, Shots = [Shot("A", "#101010", 3)] },
        "zero-fps" => new() { Width = 80, Height = 45, Fps = 0, Shots = [Shot("A", "#101010", 3)] },
        "too-fast-fps" => new() { Width = 80, Height = 45, Fps = 121, Shots = [Shot("A", "#101010", 3)] },
        "zero-duration" => new() { Width = 80, Height = 45, Shots = [Shot("A", "#101010", 0)] },
        "negative-duration" => new() { Width = 80, Height = 45, Shots = [Shot("A", "#101010", -4)] },
        "over-long-storyboard" => new() { Width = 80, Height = 45, Shots = [Shot("A", "#101010", 120_000), Shot("B", "#202020", 120_000)] },
        "unknown-motion" => new() { Width = 80, Height = 45, Shots = [Shot("A", "#101010", 3, motion: "crane_up")] },
        "unknown-transition" => new() { Width = 80, Height = 45, Shots = [Shot("A", "#101010", 6, transition: "iris_out")] },
        "unknown-overlay" => new() { Width = 80, Height = 45, Shots = [Shot("A", "#101010", 6, overlay: "lens_flare")] },
        "weak-intensity" => new() { Width = 80, Height = 45, Shots = [Shot("A", "#101010", 6, motion: "zoom_in", intensity: 0.1)] },
        "strong-intensity" => new() { Width = 80, Height = 45, Shots = [Shot("A", "#101010", 6, motion: "zoom_in", intensity: 2.1)] },
        "non-finite-intensity" => new() { Width = 80, Height = 45, Shots = [Shot("A", "#101010", 6, motion: "zoom_in", intensity: double.NaN)] },
        "missing-image" => new() { Width = 80, Height = 45, Shots = [new() { Name = "Missing", ImagePath = "no-such-storyboard-plate.png", DurationFrames = 4 }] },
        "bad-color" => new() { Width = 80, Height = 45, Shots = [Shot("A", "#12345", 3)] },
        "no-picture" => new() { Width = 80, Height = 45, Shots = [new() { Name = "Empty", DurationFrames = 3 }] },
        "slow-tempo" => new() { Width = 80, Height = 45, BeatsPerMinute = 30, Shots = [Shot("A", "#101010", 6, beatSync: true)] },
        "negative-beat-offset" => new() { Width = 80, Height = 45, BeatOffsetFrames = -2, Shots = [Shot("A", "#101010", 6)] },
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown invalid-spec kind."),
    };

    [Fact]
    public void NullArgumentsAreRejectedBeforeAnyWork()
    {
        var doc = EditorDocument.Create(64, 40);
        Assert.Throws<ArgumentNullException>(() => TimelineStoryboardAssembler.Assemble(doc, null!));
        Assert.Throws<ArgumentNullException>(() => TimelineStoryboardAssembler.Assemble(null!, new StoryboardSpec()));
    }

    [Fact]
    public void AStoryboardAssemblesOverExistingArtworkWithoutDeletingIt()
    {
        var doc = EditorDocument.Create(80, 45);
        var existing = doc.Snapshot.Manifest.Layers[0].Id;
        Assert.True(doc.RenameLayer(existing, "Kept plate"));
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = TimelineStoryboardAssembler.Assemble(doc, new StoryboardSpec
        {
            Width = 80,
            Height = 45,
            Fps = 30,
            Shots = [Shot("A", "#101820", 6), Shot("B", "#203040", 6)],
        });

        Assert.NotNull(result);
        Assert.Equal("Kept plate", doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == existing).Name);
        Assert.Equal(layersBefore + 2, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(12, result.TotalFrames);

        // One Undo removes the whole storyboard but keeps the pre-existing artwork.
        Assert.True(doc.Undo());
        Assert.Equal(layersBefore, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal("Kept plate", doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == existing).Name);
    }

    [Theory]
    [InlineData("zoom_in", 1.0)]
    [InlineData("zoom_out", 1.0)]
    [InlineData("whip_left", 2.0)]
    [InlineData("whip_right", 0.2)]
    [InlineData("dolly_rise", 1.5)]
    public void EveryMotionStyleKeepsTheFullCanvasCovered(string motion, double intensity)
    {
        var doc = EditorDocument.Create(64, 36);
        var spec = new StoryboardSpec
        {
            Width = 64,
            Height = 36,
            Fps = 30,
            Shots = [Shot("Move", "#102030", 12, motion: motion, intensity: intensity)],
        };

        var result = TimelineStoryboardAssembler.Assemble(doc, spec);

        Assert.NotNull(result);
        var plate = Timeline(doc).Tracks.Single(track => track.LayerId == result.Shots[0].PlateLayerId);
        Assert.Equal(result.Shots[0].InFrame, plate.ScaleX[0].Frame);
        Assert.Equal(result.Shots[0].OutFrame - 1, plate.ScaleX[^1].Frame);
        Assert.All(plate.ScaleX.Concat(plate.ScaleY), key => Assert.True(key.Value >= 1.0));

        // A plate scaled at 1.0 or above, placed on the canvas, covers every corner on every frame.
        foreach (int frame in new[] { 0, 5, 11 })
        {
            var rendered = Render(doc, frame);
            foreach (var (x, y) in new[] { (0, 0), (63, 0), (0, 35), (63, 35) })
                Assert.Equal(255, PixelAt(rendered, x, y).A);
        }
    }

    /// <summary>A scratch folder next to the test assembly, deleted the way the save tests delete theirs.</summary>
    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(AppContext.BaseDirectory,
            "storyboard-scratch-" + Guid.NewGuid().ToString("N"));

        /// <summary>Writes a PNG whose left half is fully transparent and right half is opaque.</summary>
        public string WriteCutoutPng(string name, int width, int height)
        {
            Directory.CreateDirectory(Path);
            string file = System.IO.Path.Combine(Path, name);
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    if (x < width / 2) continue; // straight RGBA of all zeros: transparent
                    int index = (y * width + x) * 4;
                    pixels[index] = 200;
                    pixels[index + 1] = 120;
                    pixels[index + 2] = 60;
                    pixels[index + 3] = 255;
                }
            }
            File.WriteAllBytes(file, TinyPng.EncodeRgba(width, height, pixels));
            return file;
        }

        /// <summary>Writes an opaque gradient PNG the assembler can decode without WIC.</summary>
        public string WritePng(string name, int width, int height)
        {
            Directory.CreateDirectory(Path);
            string file = System.IO.Path.Combine(Path, name);
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int index = (y * width + x) * 4;
                    pixels[index] = (byte)(40 + 200 * x / Math.Max(1, width - 1));
                    pixels[index + 1] = (byte)(30 + 160 * y / Math.Max(1, height - 1));
                    pixels[index + 2] = (byte)(90 + 120 * (x + y) / Math.Max(1, width + height - 2));
                    pixels[index + 3] = 255;
                }
            }
            File.WriteAllBytes(file, TinyPng.EncodeRgba(width, height, pixels));
            return file;
        }

        public void Dispose()
        {
            string target = System.IO.Path.GetFullPath(Path);
            if (target.StartsWith(System.IO.Path.GetFullPath(AppContext.BaseDirectory) + "storyboard-scratch-", StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(target))
                Directory.Delete(target, true);
        }
    }
}
