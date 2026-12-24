using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The timeline time-base engine: the two operations checked on the numbers they exist to move —
/// a 30 → 60 fps conversion doubles every frame number exactly and leaves the animation reading the
/// same at every instant, 60 → 30 comes back to the file it started from, 0.5× and 2× change the
/// duration by the factor they name, colliding keys merge instead of failing validation, media clips
/// keep their source time, and every malformed request is refused without publishing a step.
/// </summary>
public sealed class TimelineRetimeLibraryTests : IDisposable
{
    private const int Fps = 30;

    // A scratch folder beside the test binary rather than under the user's temp directory: the
    // fixture only ever needs one four-byte stand-in file for the media importer to point at.
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "retime-media",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    // ---- frame rate ----

    [Fact]
    public void ThirtyToSixtyDoublesEveryFrameNumberExactly()
    {
        var scene = Scene(out _);
        var before = scene.Snapshot.Manifest.Timeline!;
        Assert.Equal(120, before.DurationFrames);
        Assert.Equal(Fps, before.FramesPerSecond);
        var beforeTrack = before.Tracks[0];

        Assert.True(TimelineRetimeLibrary.ConvertFrameRate(scene, 60));

        var after = scene.Snapshot.Manifest.Timeline!;
        Assert.Equal(240, after.DurationFrames);
        Assert.Equal(60, after.FramesPerSecond);
        var track = Assert.Single(after.Tracks);
        Assert.Equal(10, track.InFrame);
        Assert.Equal(200, track.OutFrame);
        Assert.Equal(new[] { 0, 30, 60 }, track.PositionX.Select(key => key.Frame));
        Assert.Equal(new[] { 0, 60 }, track.Opacity.Select(key => key.Frame));
        Assert.Equal(new[] { 100.0, 200.0, 300.0 }, track.PositionX.Select(key => key.Value));
        Assert.Equal(0.25, track.Opacity[0].Value, 9);
        Assert.Equal(1.0, track.Opacity[1].Value, 9);
        Assert.All(track.PositionX, key => Assert.Equal("linear", key.Interpolation));

        // Doubling the grid is not a change of motion: the pose on any instant has to be the pose it
        // showed before, which is what makes the conversion lossless rather than merely valid.
        for (int frame = 0; frame < after.DurationFrames; frame += 5)
        {
            Assert.Equal(AnimationEvaluator.Sample(beforeTrack.PositionX, frame / 2.0, -1),
                AnimationEvaluator.Sample(track.PositionX, frame, -1), 9);
            Assert.Equal(AnimationEvaluator.Sample(beforeTrack.Opacity, frame / 2.0, -1),
                AnimationEvaluator.Sample(track.Opacity, frame, -1), 9);
        }
        ProjectValidator.Validate(scene.Snapshot.Manifest);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(60)]
    [InlineData(120)]
    public void ConversionKeepsTheDurationInSecondsAtEveryRate(int targetFps)
    {
        var scene = Scene(out _);

        var result = TimelineRetimeLibrary.ConvertFrameRateDetailed(scene, targetFps);

        Assert.NotNull(result);
        // The fixture is 120 frames at 30 fps, so four seconds has to survive every rate.
        Assert.Equal(4.0, result!.SourceSeconds, 9);
        Assert.Equal(4.0, result.TargetSeconds, 3);
        Assert.True(result.Changed);
        var timeline = scene.Snapshot.Manifest.Timeline!;
        Assert.Equal(targetFps, timeline.FramesPerSecond);
        Assert.Equal((int)Math.Round(120.0 * targetFps / Fps), timeline.DurationFrames);
        ProjectValidator.Validate(scene.Snapshot.Manifest);
    }

    [Fact]
    public void SixtyToThirtyReturnsTheOriginalTimeline()
    {
        var scene = Scene(out _);
        // Normalized once through the manifest's own JSON, which is the form the automation fork
        // reads; a conversion that touched anything else would show up here as a changed byte.
        string original = ManifestJson.Serialize(ManifestJson.Deserialize(ManifestJson.Serialize(scene.Snapshot.Manifest)));

        Assert.True(TimelineRetimeLibrary.ConvertFrameRate(scene, 60));
        Assert.True(TimelineRetimeLibrary.ConvertFrameRate(scene, Fps));

        ProjectValidator.Validate(scene.Snapshot.Manifest);
        Assert.Equal(Fps, scene.Snapshot.Manifest.Timeline!.FramesPerSecond);
        Assert.Equal(120, scene.Snapshot.Manifest.Timeline!.DurationFrames);
        Assert.Equal(original, ManifestJson.Serialize(scene.Snapshot.Manifest));
    }

    [Fact]
    public void ConvertingToTheRateAlreadyStoredPublishesNothing()
    {
        var scene = Scene(out _);
        Guid history = scene.CurrentHistoryId;
        string before = ManifestJson.Serialize(scene.Snapshot.Manifest);

        var result = TimelineRetimeLibrary.ConvertFrameRateDetailed(scene, Fps);

        Assert.NotNull(result);
        Assert.False(result!.Changed);
        Assert.Equal(history, scene.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(scene.Snapshot.Manifest));
        Assert.True(TimelineRetimeLibrary.ConvertFrameRate(scene, Fps));
    }

    // ---- global speed ----

    [Fact]
    public void HalfSpeedDoublesTheDurationAtTheSameRate()
    {
        var scene = Scene(out _);

        var result = TimelineRetimeLibrary.ScaleTimelineSpeedDetailed(scene, 0.5);

        Assert.NotNull(result);
        Assert.Equal(120, result!.SourceDurationFrames);
        Assert.Equal(240, result.TargetDurationFrames);
        Assert.Equal(4.0, result.SourceSeconds, 9);
        Assert.Equal(8.0, result.TargetSeconds, 9);
        var timeline = scene.Snapshot.Manifest.Timeline!;
        // Slow motion keeps the frame rate and gives the picture more frames to play over.
        Assert.Equal(Fps, timeline.FramesPerSecond);
        Assert.Equal(240, timeline.DurationFrames);
        var track = Assert.Single(timeline.Tracks);
        Assert.Equal(10, track.InFrame);
        Assert.Equal(200, track.OutFrame);
        Assert.Equal(new[] { 0, 30, 60 }, track.PositionX.Select(key => key.Frame));
        Assert.Equal(new[] { 100.0, 200.0, 300.0 }, track.PositionX.Select(key => key.Value));
        ProjectValidator.Validate(scene.Snapshot.Manifest);
    }

    [Fact]
    public void DoubleSpeedHalvesTheDurationAtTheSameRate()
    {
        var scene = Scene(out _);

        Assert.True(TimelineRetimeLibrary.ScaleTimelineSpeed(scene, 2.0));

        var timeline = scene.Snapshot.Manifest.Timeline!;
        Assert.Equal(Fps, timeline.FramesPerSecond);
        Assert.Equal(60, timeline.DurationFrames);
        var track = Assert.Single(timeline.Tracks);
        Assert.Equal(3, track.InFrame);
        Assert.Equal(50, track.OutFrame);
        Assert.Equal(new[] { 0, 8, 15 }, track.PositionX.Select(key => key.Frame));
        ProjectValidator.Validate(scene.Snapshot.Manifest);
    }

    [Fact]
    public void SpeedAndRateComposeIntoTheSameTimelineInEitherOrder()
    {
        var slowFirst = Scene(out _);
        Assert.True(TimelineRetimeLibrary.ScaleTimelineSpeed(slowFirst, 0.5));
        Assert.True(TimelineRetimeLibrary.ConvertFrameRate(slowFirst, 60));

        var rateFirst = Scene(out _);
        Assert.True(TimelineRetimeLibrary.ConvertFrameRate(rateFirst, 60));
        Assert.True(TimelineRetimeLibrary.ScaleTimelineSpeed(rateFirst, 0.5));

        // Both paths describe four seconds stretched to eight, sampled at 60 fps. The two documents
        // carry their own layer ids, so the numbers that matter are asserted on each of them.
        foreach (var scene in new[] { slowFirst, rateFirst })
        {
            var timeline = scene.Snapshot.Manifest.Timeline!;
            Assert.Equal(480, timeline.DurationFrames);
            Assert.Equal(60, timeline.FramesPerSecond);
            var track = Assert.Single(timeline.Tracks);
            Assert.Equal(20, track.InFrame);
            Assert.Equal(400, track.OutFrame);
            Assert.Equal(new[] { 0, 60, 120 }, track.PositionX.Select(key => key.Frame));
            Assert.Equal(new[] { 0, 120 }, track.Opacity.Select(key => key.Frame));
            ProjectValidator.Validate(scene.Snapshot.Manifest);
        }
    }

    // ---- one step, and nothing on a refusal ----

    [Fact]
    public void EachRetimeIsExactlyOneUndoStep()
    {
        var scene = Scene(out _);
        string original = ManifestJson.Serialize(scene.Snapshot.Manifest);
        Guid history = scene.CurrentHistoryId;

        Assert.True(TimelineRetimeLibrary.ConvertFrameRate(scene, 60));
        Assert.NotEqual(history, scene.CurrentHistoryId);
        Assert.NotEqual(original, ManifestJson.Serialize(scene.Snapshot.Manifest));

        Assert.True(scene.Undo());
        Assert.Equal(history, scene.CurrentHistoryId);
        Assert.Equal(original, ManifestJson.Serialize(scene.Snapshot.Manifest));

        Assert.True(TimelineRetimeLibrary.ScaleTimelineSpeed(scene, 2.0));
        Assert.NotEqual(history, scene.CurrentHistoryId);
        Assert.True(scene.Undo());
        Assert.Equal(history, scene.CurrentHistoryId);
        Assert.Equal(original, ManifestJson.Serialize(scene.Snapshot.Manifest));
    }

    [Fact]
    public void UndefinedFrameRatesAreRefusedWithoutTouchingTheDocument()
    {
        var scene = Scene(out _);
        string before = ManifestJson.Serialize(scene.Snapshot.Manifest);
        Guid history = scene.CurrentHistoryId;

        Assert.Throws<ArgumentNullException>(() => TimelineRetimeLibrary.ConvertFrameRate(null!, 60));
        Assert.Throws<ArgumentNullException>(() => TimelineRetimeLibrary.ScaleTimelineSpeed(null!, 0.5));
        foreach (int rate in new[] { 0, -1, 121, 240, int.MaxValue, int.MinValue })
        {
            Assert.False(TimelineRetimeLibrary.ConvertFrameRate(scene, rate));
            Assert.Null(TimelineRetimeLibrary.ConvertFrameRateDetailed(scene, rate));
        }
        // A static document has no frame rate to convert and no duration to scale.
        var still = EditorDocument.Create(32, 24);
        Assert.False(TimelineRetimeLibrary.ConvertFrameRate(still, 60));
        Assert.False(TimelineRetimeLibrary.ScaleTimelineSpeed(still, 0.5));

        Assert.Equal(history, scene.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(scene.Snapshot.Manifest));
        // The boundaries themselves are usable.
        Assert.True(TimelineRetimeLibrary.ConvertFrameRate(scene, TimelineRetimeLibrary.MinFramesPerSecond));
        Assert.True(scene.Undo());
        Assert.True(TimelineRetimeLibrary.ConvertFrameRate(scene, TimelineRetimeLibrary.MaxFramesPerSecond));
    }

    [Fact]
    public void UndefinedSpeedsAreRefusedWithoutTouchingTheDocument()
    {
        var scene = Scene(out _);
        string before = ManifestJson.Serialize(scene.Snapshot.Manifest);
        Guid history = scene.CurrentHistoryId;

        foreach (double speed in new[]
        {
            0, -1, 0.1, TimelineRetimeLibrary.MinSpeedMultiplier - 0.001, TimelineRetimeLibrary.MaxSpeedMultiplier + 0.001,
            double.NaN, double.PositiveInfinity, double.NegativeInfinity,
        })
        {
            Assert.False(TimelineRetimeLibrary.ScaleTimelineSpeed(scene, speed));
            Assert.Null(TimelineRetimeLibrary.ScaleTimelineSpeedDetailed(scene, speed));
        }

        Assert.Equal(history, scene.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(scene.Snapshot.Manifest));
        // Exactly 1 is the no-op that publishes nothing, and the ends of the range work.
        var unchanged = TimelineRetimeLibrary.ScaleTimelineSpeedDetailed(scene, 1.0);
        Assert.NotNull(unchanged);
        Assert.False(unchanged!.Changed);
        Assert.Equal(history, scene.CurrentHistoryId);
        Assert.True(TimelineRetimeLibrary.ScaleTimelineSpeed(scene, TimelineRetimeLibrary.MinSpeedMultiplier));
        Assert.True(scene.Undo());
        Assert.True(TimelineRetimeLibrary.ScaleTimelineSpeed(scene, TimelineRetimeLibrary.MaxSpeedMultiplier));
    }

    [Fact]
    public void AConvertedDurationThatWouldNotFitTheTimelineIsRefused()
    {
        var scene = EditorDocument.Create(32, 24);
        Assert.True(scene.SetAnimationSettings(60_000, 24, true));
        string before = ManifestJson.Serialize(scene.Snapshot.Manifest);
        Guid history = scene.CurrentHistoryId;

        // Sixty thousand frames at 24 fps is three hundred thousand at 120 fps, past the ceiling.
        Assert.False(TimelineRetimeLibrary.ConvertFrameRate(scene, TimelineRetimeLibrary.MaxFramesPerSecond));
        Assert.Equal(history, scene.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(scene.Snapshot.Manifest));

        // The same document converts fine at a rate the grid can hold.
        Assert.True(TimelineRetimeLibrary.ConvertFrameRate(scene, 48));
        Assert.Equal(120_000, scene.Snapshot.Manifest.Timeline!.DurationFrames);
    }

    // ---- collisions, media and effects ----

    [Fact]
    public void CoarserRatesMergeCollidingKeysAndKeepTheLaterPose()
    {
        var scene = EditorDocument.Create(32, 24);
        Assert.True(scene.SetAnimationSettings(120, 60, true));
        Guid layerId = scene.Snapshot.Manifest.Layers[0].Id;
        for (int frame = 0; frame <= 5; frame++)
        {
            Assert.True(scene.SetAnimationKeys(layerId, frame,
                new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 10 * (frame + 1) }, "hold"));
        }

        // 60 → 24 is a 0.4 scale, so frames 0/1, 2/3 and 4/5 each land on one destination frame.
        Assert.True(TimelineRetimeLibrary.ConvertFrameRate(scene, 24));

        var track = scene.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == layerId);
        Assert.Equal(new[] { 0, 1, 2 }, track.PositionX.Select(key => key.Frame));
        // The later pose of each pair wins: it is what that instant showed once the grid was coarser.
        Assert.Equal(new[] { 20.0, 40.0, 60.0 }, track.PositionX.Select(key => key.Value));
        Assert.All(track.PositionX, key => Assert.Equal("hold", key.Interpolation));
        Assert.Equal(48, scene.Snapshot.Manifest.Timeline!.DurationFrames);
        ProjectValidator.Validate(scene.Snapshot.Manifest);
    }

    [Fact]
    public void MediaClipsKeepTheirSourceTimeThroughBothOperations()
    {
        var (scene, layerId) = MediaScene();
        var clip = scene.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == layerId);
        long sourceIn = clip.Media!.SourceInTicks;
        long endTicks = clip.Media.SourceTicksAt(clip, clip.OutFrame, Fps);
        Assert.True(endTicks < scene.Snapshot.Manifest.Media![0].DurationTicks);

        Assert.True(TimelineRetimeLibrary.ConvertFrameRate(scene, 60));

        var converted = scene.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == layerId);
        // A finer grid plays the same media: twice the frames at twice the rate is the same source
        // time, so the picture and its audio still begin and end together.
        Assert.Equal(8, converted.InFrame);
        Assert.Equal(200, converted.OutFrame);
        Assert.Equal(1.0, converted.Media!.Speed, 9);
        Assert.Equal(sourceIn, converted.Media.SourceInTicks);
        Assert.Equal(endTicks, converted.Media.SourceTicksAt(converted, converted.OutFrame, 60));

        Assert.True(scene.Undo());
        Assert.True(TimelineRetimeLibrary.ScaleTimelineSpeed(scene, 2.0));

        var faster = scene.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == layerId);
        // Twice the speed is half the clip played at twice the rate, which consumes the same source.
        Assert.Equal(2, faster.InFrame);
        Assert.Equal(50, faster.OutFrame);
        Assert.Equal(2.0, faster.Media!.Speed, 9);
        Assert.Equal(endTicks, faster.Media.SourceTicksAt(faster, faster.OutFrame, Fps));
        ProjectValidator.Validate(scene.Snapshot.Manifest);
    }

    [Fact]
    public void MediaClipSpeedsOutsideTheModelAreRefused()
    {
        var (scene, layerId) = MediaScene();
        var track = scene.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == layerId);
        // Eight times real time is the model's ceiling, so a global 2× cannot be expressed for it.
        track.Media = track.Media! with { Speed = 8.0 };
        string before = ManifestJson.Serialize(scene.Snapshot.Manifest);
        Guid history = scene.CurrentHistoryId;

        Assert.False(TimelineRetimeLibrary.ScaleTimelineSpeed(scene, 2.0));
        Assert.Equal(history, scene.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(scene.Snapshot.Manifest));
        // A rate conversion does not touch a clip speed, so the same document converts normally.
        Assert.True(TimelineRetimeLibrary.ConvertFrameRate(scene, 60));
        Assert.Equal(8.0, scene.Snapshot.Manifest.Timeline!.Tracks
            .Single(candidate => candidate.LayerId == layerId).Media!.Speed, 9);
    }

    [Fact]
    public void MotionEffectWindowsScaleWithTheGrid()
    {
        var scene = EditorDocument.Create(64, 48);
        Assert.True(scene.SetAnimationSettings(120, Fps, true));
        Guid layerId = scene.Snapshot.Manifest.Layers[0].Id;
        var target = scene.ImportImage(new Surface(8, 8), "MorphTarget");
        Assert.True(scene.SetLayerMotionEffects(layerId, new LayerMotionEffects
        {
            Shake = new LayerShakeSettings { Frequency = 8, FrameStep = 2 },
            Trail = new LayerTrailSettings { DurationFrames = 6, Samples = 6 },
            Morph = new LayerShadowMorphSettings { TargetLayerId = target.Id, StartFrame = 10, EndFrame = 20 },
        }));

        Assert.True(TimelineRetimeLibrary.ConvertFrameRate(scene, 60));

        var effects = scene.Snapshot.Manifest.Timeline!.Tracks
            .Single(candidate => candidate.LayerId == layerId).MotionEffects!;
        // A pose held for two frames at 30 fps is held for four at 60, and a six-frame trail is
        // twelve: the look survives the finer grid because every frame quantity moved with it.
        Assert.Equal(4, effects.Shake!.FrameStep);
        Assert.Equal(12, effects.Trail!.DurationFrames, 9);
        Assert.Equal(20, effects.Morph!.StartFrame);
        Assert.Equal(40, effects.Morph.EndFrame);
        ProjectValidator.Validate(scene.Snapshot.Manifest);
    }

    // ---- fixtures ----

    /// <summary>
    /// A 120-frame 30 fps document whose background layer is clipped to frames 5–100 and carries a
    /// position ramp over frames 0–30 with an opacity fade across the same window.
    /// </summary>
    private static EditorDocument Scene(out Guid layerId)
    {
        var scene = EditorDocument.Create(64, 48);
        Assert.True(scene.SetAnimationSettings(120, Fps, true));
        layerId = scene.Snapshot.Manifest.Layers[0].Id;
        Assert.True(scene.SetAnimationKeys(layerId, 0, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = 100,
            [AnimationProperty.Opacity] = 0.25,
        }, "linear"));
        Assert.True(scene.SetAnimationKeys(layerId, 15,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 200 }, "linear"));
        Assert.True(scene.SetAnimationKeys(layerId, 30, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = 300,
            [AnimationProperty.Opacity] = 1.0,
        }, "linear"));
        Assert.True(scene.SetAnimationClip(layerId, 5, 100));
        return scene;
    }

    /// <summary>
    /// A 30 fps document with one media clip on frames 4–100 backed by a one-minute source, so the
    /// clip is nowhere near the asset's own end and a rounding drift could never be excused by it.
    /// </summary>
    private (EditorDocument Document, Guid LayerId) MediaScene()
    {
        Directory.CreateDirectory(root);
        string source = Path.Combine(root, "source.mp4");
        File.WriteAllBytes(source, [1, 2, 3, 4]);
        var asset = new ProjectMediaAsset
        {
            Id = Guid.NewGuid(), Name = "Camera", Extension = ".mp4",
            DurationTicks = TimeSpan.TicksPerMinute, Width = 64, Height = 48, HasVideo = true, HasAudio = true,
        };
        var document = EditorDocument.Create(64, 48);
        Assert.True(document.SetAnimationSettings(120, Fps, false));
        var layer = document.ImportMedia(asset, source, new Surface(64, 48), 0);
        Assert.NotNull(layer);
        Assert.True(document.SetAnimationClip(layer.Id, 4, 100));
        return (document, layer.Id);
    }
}
