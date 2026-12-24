using Xunit;

namespace Compositor.Core.Tests;

public sealed class ShotEditingTests
{
    [Fact]
    public void InsertAndReplaceKeepKeysCutBoundariesAndSingleUndo()
    {
        var source = EditorDocument.Create(64, 48);
        var original = source.Snapshot.Manifest.Layers[0].Id;
        source.FillPixels(original, 200, 20, 40);
        Assert.True(source.SetAnimationSettings(12, 30, false));
        Assert.True(source.SetAnimationKeys(original, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 24 }));
        Assert.True(source.SetAnimationKeys(original, 11, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 40 }));
        var target = EditorDocument.Create(64, 48);
        var shot = target.PrepareShotInsert(source, "Opening", 12, null, out var id);
        Assert.True(shot.Commit());

        var timeline = target.Snapshot.Manifest.Timeline!;
        Assert.Equal(30, timeline.FramesPerSecond);
        Assert.Equal(24, timeline.DurationFrames);
        var copy = Assert.Single(target.Snapshot.Manifest.Layers, layer => layer.ParentId == id);
        Assert.NotEqual(original, copy.Id);
        Assert.Equal(new[] { 12, 23 }, timeline.Tracks.Single(track => track.LayerId == copy.Id).PositionX.Select(key => key.Frame));
        for (int frame = 0; frame < 12; frame++)
        {
            var expected = AnimationEvaluator.Evaluate(source.Snapshot, frame).Manifest.Layers.Single().Transform.Origin;
            var actual = AnimationEvaluator.Evaluate(target.Snapshot, frame + 12).Manifest.Layers.Single(layer => layer.Id == copy.Id).Transform.Origin;
            Assert.Equal(expected, actual);
        }

        string placed = ManifestJson.Serialize(target.Snapshot.Manifest);
        source.FillPixels(original, 20, 200, 40);
        Assert.Throws<ArgumentException>(() => target.PrepareShotInsert(source, "Wrong interval", 13, id, out _));
        Assert.Equal(placed, ManifestJson.Serialize(target.Snapshot.Manifest));
        Assert.True(target.PrepareShotInsert(source, "New opening", 12, id, out var replacement).Commit());
        Assert.NotEqual(id, replacement);
        Assert.DoesNotContain(target.Snapshot.Manifest.Layers, layer => layer.Id == id);
        Assert.True(target.Undo());
        Assert.Equal(placed, ManifestJson.Serialize(target.Snapshot.Manifest));
        Assert.True(target.Undo());
        Assert.Null(target.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void ShotMediaSourceStaysResolvableAcrossUndoAndRedo()
    {
        var source = EditorDocument.Create(64, 48);
        Assert.True(source.SetAnimationSettings(30, 30, false));
        var asset = new ProjectMediaAsset { Id = Guid.NewGuid(), Name = "Audio", Extension = ".wav",
            HasAudio = true, DurationTicks = TimeSpan.TicksPerSecond };
        string path = Path.GetFullPath("shot-audio.wav");
        var layer = source.ImportMedia(asset, path, new Surface(1, 1), 0);
        Assert.NotNull(layer);
        var target = EditorDocument.Create(64, 48);
        var edit = target.PrepareShotInsert(source, "Sample", 0, null, out _);
        Assert.True(edit.Commit());
        var copied = Assert.Single(target.Snapshot.Manifest.Media!);
        Assert.NotEqual(asset.Id, copied.Id);
        Assert.Equal(path, target.Snapshot.MediaFiles[copied.Id]);
        Assert.True(target.Undo());
        Assert.Null(target.Snapshot.Manifest.Media);
        Assert.True(target.Redo());
        Assert.Equal(path, target.CaptureSave().Snapshot.MediaFiles[copied.Id]);
    }

    [Fact]
    public void MovingAShotGroupMovesItsChildTracksAndAbsoluteKeys()
    {
        var source = EditorDocument.Create(64, 48);
        var layer = source.Snapshot.Manifest.Layers[0].Id;
        Assert.True(source.SetAnimationSettings(12, 30, false));
        Assert.True(source.SetAnimationKeys(layer, 6, new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = .5 }));
        var target = EditorDocument.Create(64, 48);
        Assert.True(target.SetAnimationSettings(30, 30, false));
        Assert.True(target.PrepareShotInsert(source, "Shot", 0, null, out var group).Commit());
        var child = Assert.Single(target.Snapshot.Manifest.Layers, layer => layer.ParentId == group);
        Assert.True(target.ShiftAnimationTrack(group, 10));
        var track = target.Snapshot.Manifest.Timeline!.Tracks.Single(track => track.LayerId == child.Id);
        Assert.Equal(10, track.InFrame);
        Assert.Equal(22, track.OutFrame);
        Assert.Equal(16, Assert.Single(track.Opacity).Frame);
        Assert.True(target.Undo());
        Assert.Equal(0, target.Snapshot.Manifest.Timeline!.Tracks.Single(track => track.LayerId == child.Id).InFrame);
    }
}
