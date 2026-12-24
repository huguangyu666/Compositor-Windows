using Xunit;

namespace Compositor.Core.Tests;

public sealed class MediaTimelineTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "compositor-media-tests", Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private (EditorDocument Document, Guid Layer, ProjectMediaAsset Asset) Scene()
    {
        Directory.CreateDirectory(root);
        string source = Path.Combine(root, "source.mp4"); File.WriteAllBytes(source, [1, 2, 3, 4]);
        var asset = new ProjectMediaAsset { Id = Guid.NewGuid(), Name = "Camera", Extension = ".mp4",
            DurationTicks = TimeSpan.TicksPerSecond * 10, Width = 64, Height = 48, HasVideo = true, HasAudio = true };
        var document = EditorDocument.Create(64, 48);
        document.SetAnimationSettings(480, 24, false);
        var layer = document.ImportMedia(asset, source, new Surface(64, 48), 24);
        Assert.NotNull(layer);
        return (document, layer.Id, asset);
    }

    [Fact]
    public void RemovingAnUnusedSourcePreservesUndoAndRefusesUsedSources()
    {
        var (doc,id,asset)=Scene();var before=doc.CurrentHistoryId;
        Assert.False(doc.RemoveMediaAsset(asset.Id));Assert.Equal(before,doc.CurrentHistoryId);
        Assert.True(doc.DeleteLayer(id));var removedClip=doc.CurrentHistoryId;
        string source=doc.MediaFiles[asset.Id];Assert.True(doc.RemoveMediaAsset(asset.Id));
        Assert.DoesNotContain(doc.Snapshot.Manifest.Media??[],item=>item.Id==asset.Id);
        Assert.True(File.Exists(source));Assert.Equal(source,doc.MediaFiles[asset.Id]);
        Assert.True(doc.Undo());Assert.Equal(removedClip,doc.CurrentHistoryId);
        Assert.Contains(doc.Snapshot.Manifest.Media!,item=>item.Id==asset.Id);
        Assert.True(doc.Undo());Assert.Contains(doc.Snapshot.Manifest.Layers,item=>item.Id==id);
    }

    [Fact]
    public void ImportIsOneUndoAndKeepsMediaOutOfPixelHistory()
    {
        var (doc, id, asset) = Scene();
        Assert.Equal(14, doc.Snapshot.Manifest.Version);
        Assert.Equal(24, doc.Snapshot.Manifest.Timeline!.Tracks.Single(t => t.LayerId == id).InFrame);
        Assert.Single(doc.Snapshot.Manifest.Media!);
        Assert.True(doc.Snapshot.MediaFiles.ContainsKey(asset.Id));
        Assert.True(doc.Undo()); Assert.Single(doc.Snapshot.Manifest.Layers); Assert.Null(doc.Snapshot.Manifest.Media);
        Assert.True(doc.Redo()); Assert.Equal(asset.Id, doc.Snapshot.Manifest.Media!.Single().Id);
        Assert.Single(doc.CaptureSave().Snapshot.MediaFiles);
    }

    [Fact]
    public void LeftTrimMoveAndSplitKeepSourceAndLocalAnimationContinuous()
    {
        var (doc, id, _) = Scene();
        Assert.True(doc.SetAnimationKeys(id, 72, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 70 }));
        Assert.True(doc.SetAnimationClip(id, 48, 216));
        var track = doc.Snapshot.Manifest.Timeline!.Tracks.Single(t => t.LayerId == id);
        Assert.Equal(TimeSpan.TicksPerSecond, track.Media!.SourceInTicks);
        Assert.Equal(24, track.ContentOffsetFrames);
        Assert.True(doc.ShiftAnimationTrack(id, 24));
        Assert.Equal(48, doc.Snapshot.Manifest.Timeline.Tracks.Single(t => t.LayerId == id).PositionX.Single().Frame);
        var right = doc.SplitMediaClip(id, 120); Assert.NotNull(right);
        var leftTrack = doc.Snapshot.Manifest.Timeline.Tracks.Single(t => t.LayerId == id);
        var rightTrack = doc.Snapshot.Manifest.Timeline.Tracks.Single(t => t.LayerId == right.Id);
        Assert.Equal(120, leftTrack.OutFrame); Assert.Equal(120, rightTrack.InFrame);
        Assert.Equal(leftTrack.Media!.SourceTicksAt(leftTrack, 120, 24), rightTrack.Media!.SourceTicksAt(rightTrack, 120, 24));
        Assert.Equal(72, rightTrack.ContentOffsetFrames);
        Assert.Equal(70, AnimationEvaluator.Evaluate(doc.CaptureSave().Snapshot, 120).Manifest.Layers.Single(l => l.Id == right.Id).Transform.Center.X);
        Assert.True(doc.Undo()); Assert.DoesNotContain(doc.Snapshot.Manifest.Layers, l => l.Id == right.Id);
    }

    [Fact]
    public void InvalidTrimDoesNotCreateHistoryOrChangeTheClip()
    {
        var (doc, id, _) = Scene(); var before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Assert.False(doc.SetAnimationClip(id, 0, 480));
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.True(doc.Undo()); Assert.DoesNotContain(doc.Snapshot.Manifest.Layers, l => l.Id == id);
    }

    [Fact]
    public async Task SaveCopiesMediaBeforePublishingAndThePackageCanMove()
    {
        var (doc, _, asset) = Scene(); string path = Path.Combine(root, "Movie.comp");
        await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path);
        File.Delete(Path.Combine(root, "source.mp4"));
        string moved = Path.Combine(root, "Moved.comp"); Directory.Move(path, moved);
        var loaded = await ProjectStore.LoadAsync(moved);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(loaded.MediaFiles[asset.Id]));
        var reopened = new EditorDocument(loaded);
        Assert.Equal(loaded.MediaFiles[asset.Id], reopened.CaptureSave().Snapshot.MediaFiles[asset.Id]);
        File.Delete(loaded.MediaFiles[asset.Id]);
        await Assert.ThrowsAsync<ProjectFormatException>(() => ProjectStore.LoadAsync(moved));
    }

    [Fact]
    public void ValidatorRejectsMediaOnOldVersionsAndPathTraversal()
    {
        var (doc, _, _) = Scene(); var manifest = doc.CaptureSave().Snapshot.Manifest;
        manifest.Version = 13; Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(manifest));
        manifest.Version = 14; manifest.Media![0] = manifest.Media[0] with { Extension = "/../../outside.mp4" };
        Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(manifest));
    }

    [Fact]
    public async Task WatcherNoticesASameLengthExternalMediaReplacement()
    {
        var (doc, _, _) = Scene(); string path = Path.Combine(root, "Watch.comp");
        await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path);
        var loaded = await ProjectStore.LoadAsync(path);
        using var watcher = new ProjectWatcher(path) { Debounce = TimeSpan.FromMilliseconds(40) };
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.ProjectChanged += () => changed.TrySetResult();
        await File.WriteAllBytesAsync(loaded.MediaFiles.Values.Single(), [4, 3, 2, 1]);
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void FirstMediaFitsTheSequenceAndAppendKeepsTheFirstClipUnchanged()
    {
        var (source, _, asset) = Scene(); var doc = EditorDocument.Create(64, 48);
        var shorter = asset with { DurationTicks = TimeSpan.TicksPerSecond * 2 };
        var first = doc.ImportMedia(shorter, source.MediaFiles[asset.Id], new Surface(64, 48), 0)!;
        Assert.Equal(48, doc.Snapshot.Manifest.Timeline!.DurationFrames);
        Assert.NotNull(doc.AddMediaClip(asset.Id, new Surface(64, 48), 48));
        Assert.Equal(96, doc.Snapshot.Manifest.Timeline.DurationFrames);
        Assert.Equal(48, doc.Snapshot.Manifest.Timeline.Tracks.Single(track => track.LayerId == first.Id).OutFrame);
    }

    [Fact]
    public async Task OrdinaryImageEditsAndUndoKeepMediaLocationsForDirectSaves()
    {
        var (doc, _, asset) = Scene(); doc.ImportImage(new Surface(4, 4), "Overlay");
        Assert.True(doc.Snapshot.MediaFiles.ContainsKey(asset.Id));
        doc.Undo(); Assert.True(doc.Snapshot.MediaFiles.ContainsKey(asset.Id));
        doc.Redo(); await ProjectStore.SaveAsync(doc.Snapshot, Path.Combine(root, "Direct.comp"));
    }

    [Fact]
    public void LongerSequenceDoesNotStretchMediaPastTheSourceEnd()
    {
        var (doc, id, _) = Scene(); Assert.True(doc.SetAnimationSettings(240, 24, false));
        Assert.True(doc.SetAnimationSettings(480, 24, false));
        Assert.Equal(240, doc.Snapshot.Manifest.Timeline!.Tracks.Single(track => track.LayerId == id).OutFrame);
    }

    [Fact]
    public async Task DetachedAudioSharesTheSourceCanSplitAndUndoRestoresTheOriginalSound()
    {
        var (doc, id, asset) = Scene();
        doc.SetAnimationClip(id, 48, 216); doc.SetMediaAudio(id, .65, false, 12, 18);
        var sound = doc.DetachMediaAudio(id); Assert.NotNull(sound);
        var tracks = doc.Snapshot.Manifest.Timeline!.Tracks;
        var audio = tracks.Single(track => track.LayerId == sound.Id);
        var video = tracks.Single(track => track.LayerId == id);
        Assert.True(audio.Media!.AudioOnly); Assert.True(video.Media!.Muted);
        Assert.Equal(asset.Id, audio.Media.AssetId); Assert.Equal(TimeSpan.TicksPerSecond, audio.Media.SourceInTicks);
        Assert.Equal(.65, audio.Media.Volume); Assert.Single(doc.Snapshot.Manifest.Media!);
        Assert.False(AnimationEvaluator.Evaluate(doc.Snapshot, 60).Manifest.Layers.Single(layer => layer.Id == sound.Id).IsVisible);
        var path = Path.Combine(root, "Audio.comp"); await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path);
        Assert.Single(Directory.GetFiles(Path.Combine(path, "media")));
        Assert.True((await ProjectStore.LoadAsync(path)).Manifest.Timeline!.Tracks.Single(track => track.LayerId == sound.Id).Media!.AudioOnly);
        var right = doc.SplitMediaClip(sound.Id, 120); Assert.NotNull(right);
        Assert.True(doc.Snapshot.Manifest.Timeline.Tracks.Single(track => track.LayerId == right.Id).Media!.AudioOnly);
        Assert.True(doc.Undo()); Assert.True(doc.Undo());
        Assert.False(doc.Snapshot.Manifest.Timeline.Tracks.Single(track => track.LayerId == id).Media!.Muted);
        Assert.DoesNotContain(doc.Snapshot.Manifest.Layers, layer => layer.Id == sound.Id);
        Assert.True(doc.Redo()); Assert.True(doc.Snapshot.Manifest.Timeline.Tracks.Single(track => track.LayerId == id).Media!.Muted);
    }

    [Fact]
    public void PlainAudioSplitsAtThePlayheadAndRejectsClipBoundaryCuts()
    {
        var (doc, _, asset) = Scene();
        var audioAsset = asset with { Id = Guid.NewGuid(), HasVideo = false, Width = 0, Height = 0, Extension = ".wav" };
        var layer = doc.ImportMedia(audioAsset, doc.MediaFiles[asset.Id], new Surface(1, 1), 0)!;
        Assert.Null(doc.SplitMediaClip(layer.Id, 0)); Assert.Null(doc.SplitMediaClip(layer.Id, 240));
        Assert.NotNull(doc.SplitMediaClip(layer.Id, 72));
    }
}
