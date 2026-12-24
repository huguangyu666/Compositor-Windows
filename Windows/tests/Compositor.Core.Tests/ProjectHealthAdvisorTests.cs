using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The project health advisor: every issue kind it claims to find, the safe automatic repair, and
/// the undo step that puts a repaired document back exactly as it was.
/// </summary>
public sealed class ProjectHealthAdvisorTests
{
    private static Dictionary<AnimationProperty, double> Key(AnimationProperty property, double value) =>
        new() { [property] = value };

    /// <summary>A two-shot timeline: two top-level shot groups clipped to their own halves.</summary>
    private static EditorDocument MultiShot(int shotFrames)
    {
        var target = EditorDocument.Create(64, 48);
        Assert.True(target.SetAnimationSettings(shotFrames * 2, 24, false));
        for (int index = 0; index < 2; index++)
        {
            var source = EditorDocument.Create(64, 48);
            Assert.True(source.SetAnimationSettings(shotFrames, 24, false));
            var edit = target.PrepareShotInsert(source, "Shot " + (index + 1), index * shotFrames, null, out _);
            Assert.True(edit.Commit());
        }
        return target;
    }

    private static Guid FirstShot(EditorDocument scene)
    {
        var groups = scene.Snapshot.Manifest.Layers
            .Where(layer => layer.IsGroupOrFalse && layer.ParentId is null).Select(layer => layer.Id).ToHashSet();
        return scene.Snapshot.Manifest.Timeline!.Tracks
            .Where(track => groups.Contains(track.LayerId)).OrderBy(track => track.InFrame).First().LayerId;
    }

    [Fact]
    public void ACleanProjectScoresFullMarksAndReportsItsMeasurements()
    {
        var scene = EditorDocument.Create(128, 96);
        Assert.True(scene.SetAnimationSettings(48, 24, true));
        var layer = scene.Snapshot.Manifest.Layers[0].Id;
        Assert.True(scene.SetAnimationKeys(layer, 0, Key(AnimationProperty.PositionX, 10)));
        Assert.True(scene.SetAnimationKeys(layer, 24, Key(AnimationProperty.PositionX, 30)));

        var report = ProjectHealthAdvisor.Analyze(scene.Snapshot);

        Assert.Equal(ProjectHealthAdvisor.MaxScore, report.Score);
        Assert.True(report.IsHealthy);
        Assert.Equal("healthy", report.Grade);
        Assert.Equal(1, report.LayerCount);
        Assert.Equal(2, report.KeyframeCount);
        Assert.Equal(128L * 96 * 4, report.EstimatedMemoryBytes);
        Assert.Empty(report.Issues);
        Assert.Equal(0, report.AutoFixableCount);
    }

    [Fact]
    public void AnUnclippedAdjustmentInsideAShotIsClippedToThatShotInOneUndo()
    {
        var scene = MultiShot(24);
        var shot = FirstShot(scene);
        var child = Assert.Single(scene.Snapshot.Manifest.Layers, layer => layer.ParentId == shot);
        Assert.True(scene.SetActiveLayer(child.Id));
        var blur = scene.AddAdjustment(AdjustmentKind.GaussianBlur);
        Assert.Equal(shot, blur.ParentId);
        Assert.DoesNotContain(scene.Snapshot.Manifest.Timeline!.Tracks, track => track.LayerId == blur.Id);

        var report = ProjectHealthAdvisor.Analyze(scene.Snapshot);
        var issue = Assert.Single(report.Issues, candidate => candidate.Code == ProjectHealthCodes.UnclippedAdjustmentBleed);
        Assert.Equal(blur.Id, issue.LayerId);
        Assert.Equal(ProjectHealthSeverity.Warning, issue.Severity);
        Assert.True(issue.AutoFixable);
        Assert.Contains("every shot", issue.Message);

        Assert.Equal(1, ProjectHealthAdvisor.AutoFixSafeIssues(scene));
        var track = Assert.Single(scene.Snapshot.Manifest.Timeline!.Tracks, candidate => candidate.LayerId == blur.Id);
        Assert.Equal((0, 24), (track.InFrame, track.OutFrame));
        var after = ProjectHealthAdvisor.Analyze(scene.Snapshot);
        Assert.DoesNotContain(after.Issues, candidate => candidate.Code == ProjectHealthCodes.UnclippedAdjustmentBleed);
        Assert.True(after.Score > report.Score);

        Assert.True(scene.Undo());
        Assert.DoesNotContain(scene.Snapshot.Manifest.Timeline!.Tracks, candidate => candidate.LayerId == blur.Id);
        Assert.Equal(report.Score, ProjectHealthAdvisor.Analyze(scene.Snapshot).Score);
    }

    [Fact]
    public void AnAdjustmentNoShotOwnsIsReportedAndLeftForAPerson()
    {
        var scene = MultiShot(24);
        Assert.True(scene.SetActiveLayer(null));
        var blur = scene.AddAdjustment(AdjustmentKind.GaussianBlur);
        Assert.Null(blur.ParentId);

        var report = ProjectHealthAdvisor.Analyze(scene.Snapshot);
        var issue = Assert.Single(report.Issues, candidate => candidate.Code == ProjectHealthCodes.UnclippedAdjustmentBleed);
        Assert.Equal(blur.Id, issue.LayerId);
        Assert.False(issue.AutoFixable);
        Assert.Contains("editing decision", issue.Message);

        string before = ManifestJson.Serialize(scene.Snapshot.Manifest);
        Guid history = scene.CurrentHistoryId;
        Assert.Equal(0, ProjectHealthAdvisor.AutoFixSafeIssues(scene));
        Assert.Equal(before, ManifestJson.Serialize(scene.Snapshot.Manifest));
        Assert.Equal(history, scene.CurrentHistoryId);
    }

    [Fact]
    public void HiddenAndFullyTransparentLayersAreRemovedAndUndoBringsThemBack()
    {
        var scene = EditorDocument.Create(64, 48);
        var background = scene.Snapshot.Manifest.Layers[0].Id;
        var hidden = Assert.IsType<ProjectLayerRecord>(scene.AddBlankLayer()).Id;
        var transparent = Assert.IsType<ProjectLayerRecord>(scene.AddBlankLayer()).Id;
        Assert.True(scene.SetVisible(hidden, false));
        Assert.True(scene.SetOpacity(transparent, 0));

        var report = ProjectHealthAdvisor.Analyze(scene.Snapshot);
        var dead = report.Issues.Where(candidate => candidate.Code == ProjectHealthCodes.InvisibleOrZeroOpacityLayer).ToList();
        Assert.Equal(2, dead.Count);
        Assert.All(dead, issue => Assert.True(issue.AutoFixable));
        Assert.Contains(dead, issue => issue.LayerId == hidden && issue.Message.Contains("hidden"));
        Assert.Contains(dead, issue => issue.LayerId == transparent && issue.Message.Contains("opacity of 0"));

        Assert.Equal(2, ProjectHealthAdvisor.AutoFixSafeIssues(scene));
        Assert.Equal(background, Assert.Single(scene.Snapshot.Manifest.Layers).Id);
        Assert.Equal(ProjectHealthAdvisor.MaxScore, ProjectHealthAdvisor.Analyze(scene.Snapshot).Score);

        Assert.True(scene.Undo());
        Assert.Equal(3, scene.Snapshot.Manifest.Layers.Count);
        Assert.False(scene.Snapshot.Manifest.Layers.Single(layer => layer.Id == hidden).IsVisible);
        Assert.Equal(0, scene.Snapshot.Manifest.Layers.Single(layer => layer.Id == transparent).OpacityOrOne);
    }

    [Fact]
    public void ADeadLayerThatClipsAnotherLayerIsReportedButKept()
    {
        var scene = EditorDocument.Create(64, 48);
        var hidden = Assert.IsType<ProjectLayerRecord>(scene.AddBlankLayer()).Id;
        var clipped = Assert.IsType<ProjectLayerRecord>(scene.AddBlankLayer()).Id;
        Assert.True(scene.SetVisible(hidden, false));
        scene.Snapshot.Manifest.Layers.Single(layer => layer.Id == clipped).MaskSourceId = hidden;

        var report = ProjectHealthAdvisor.Analyze(scene.Snapshot);
        var issue = Assert.Single(report.Issues, candidate => candidate.Code == ProjectHealthCodes.InvisibleOrZeroOpacityLayer);
        Assert.Equal(hidden, issue.LayerId);
        Assert.False(issue.AutoFixable);
        Assert.Contains("depends on it", issue.Message);

        Guid history = scene.CurrentHistoryId;
        Assert.Equal(0, ProjectHealthAdvisor.AutoFixSafeIssues(scene));
        Assert.Equal(history, scene.CurrentHistoryId);
        Assert.Contains(scene.Snapshot.Manifest.Layers, layer => layer.Id == hidden);
    }

    [Fact]
    public void TheOnlyLayerOfADocumentIsNeverDeleted()
    {
        var scene = EditorDocument.Create(32, 24);
        Assert.True(scene.SetOpacity(scene.Snapshot.Manifest.Layers[0].Id, 0));

        var report = ProjectHealthAdvisor.Analyze(scene.Snapshot);
        var issue = Assert.Single(report.Issues);
        Assert.Equal(ProjectHealthCodes.InvisibleOrZeroOpacityLayer, issue.Code);
        Assert.False(issue.AutoFixable);
        Assert.Equal(0, ProjectHealthAdvisor.AutoFixSafeIssues(scene));
        Assert.Single(scene.Snapshot.Manifest.Layers);
    }

    [Fact]
    public void ALayerKeyedToZeroOpacityEverywhereIsDeadButItsKeysAreKept()
    {
        var scene = EditorDocument.Create(32, 24);
        Assert.True(scene.SetAnimationSettings(24, 24, true));
        var layer = scene.Snapshot.Manifest.Layers[0].Id;
        Assert.True(scene.SetAnimationKeys(layer, 0, Key(AnimationProperty.Opacity, 0)));
        Assert.True(scene.SetAnimationKeys(layer, 12, Key(AnimationProperty.Opacity, 0)));

        var report = ProjectHealthAdvisor.Analyze(scene.Snapshot);
        var issue = Assert.Single(report.Issues, candidate => candidate.Code == ProjectHealthCodes.InvisibleOrZeroOpacityLayer);
        Assert.Equal(layer, issue.LayerId);
        Assert.False(issue.AutoFixable);
        Assert.Contains("keyed to an opacity of 0", issue.Message);

        // The keys are authored work, so the repair reports the layer and deletes nothing.
        Assert.Equal(0, ProjectHealthAdvisor.AutoFixSafeIssues(scene));
        Assert.Equal(2, scene.Snapshot.Manifest.Timeline!.Tracks.Single().Opacity.Count);
        Assert.Single(scene.Snapshot.Manifest.Layers);
    }

    [Fact]
    public void OutOfRangeKeyframesAndEmptyTracksAreRepairedInOneUndo()
    {
        var scene = EditorDocument.Create(64, 48);
        var animated = scene.Snapshot.Manifest.Layers[0].Id;
        Assert.True(scene.SetAnimationSettings(24, 24, true));
        var redundant = Assert.IsType<ProjectLayerRecord>(scene.AddBlankLayer()).Id;
        Assert.True(scene.SetAnimationKeys(redundant, 3, Key(AnimationProperty.Opacity, .5)));
        Assert.True(scene.RemoveAnimationKeys(redundant, 3, [AnimationProperty.Opacity]));
        Assert.True(scene.SetAnimationKeys(animated, 6, Key(AnimationProperty.PositionX, 40)));
        var timeline = scene.Snapshot.Manifest.Timeline!;
        timeline.Tracks.Single(track => track.LayerId == animated).PositionX.Add(new AnimationKeyframe { Frame = 90, Value = 10 });
        var dead = Assert.IsType<ProjectLayerRecord>(scene.AddBlankLayer()).Id;
        Assert.True(scene.SetVisible(dead, false));

        var report = ProjectHealthAdvisor.Analyze(scene.Snapshot);
        var keys = Assert.Single(report.Issues, candidate => candidate.Code == ProjectHealthCodes.OutOfRangeKeyframes);
        Assert.Equal(animated, keys.LayerId);
        Assert.Equal(ProjectHealthSeverity.Error, keys.Severity);
        Assert.True(keys.AutoFixable);
        Assert.Contains("1 keyframe(s)", keys.Message);
        var track = Assert.Single(report.Issues, candidate => candidate.Code == ProjectHealthCodes.EmptyAnimationTrack);
        Assert.Equal(redundant, track.LayerId);
        Assert.True(track.AutoFixable);
        Assert.Equal(2, report.KeyframeCount);
        Assert.Equal(78, report.Score);
        Assert.Equal(3, report.AutoFixableCount);

        string before = ManifestJson.Serialize(scene.Snapshot.Manifest);
        Assert.Equal(3, ProjectHealthAdvisor.AutoFixSafeIssues(scene));
        var after = ProjectHealthAdvisor.Analyze(scene.Snapshot);
        Assert.Equal(ProjectHealthAdvisor.MaxScore, after.Score);
        Assert.Empty(after.Issues);
        Assert.Equal(1, after.KeyframeCount);
        var repaired = scene.Snapshot.Manifest.Timeline!;
        Assert.Equal(new[] { 6 }, Assert.Single(repaired.Tracks, candidate => candidate.LayerId == animated).PositionX.Select(key => key.Frame));
        Assert.DoesNotContain(repaired.Tracks, candidate => candidate.LayerId == redundant);
        Assert.DoesNotContain(scene.Snapshot.Manifest.Layers, layer => layer.Id == dead);

        Assert.True(scene.Undo());
        Assert.Equal(before, ManifestJson.Serialize(scene.Snapshot.Manifest));
        Assert.Equal(78, ProjectHealthAdvisor.Analyze(scene.Snapshot).Score);
    }

    [Fact]
    public void AnImpossibleClipWindowIsClampedIntoTheTimeline()
    {
        var scene = EditorDocument.Create(64, 48);
        var layer = scene.Snapshot.Manifest.Layers[0].Id;
        Assert.True(scene.SetAnimationSettings(24, 24, true));
        Assert.True(scene.SetAnimationClip(layer, 4, 12));
        Assert.True(scene.SetAnimationKeys(layer, 6, Key(AnimationProperty.PositionX, 20)));
        var track = scene.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == layer);
        track.InFrame = -5;
        track.OutFrame = 200;

        var report = ProjectHealthAdvisor.Analyze(scene.Snapshot);
        var issue = Assert.Single(report.Issues, candidate => candidate.Code == ProjectHealthCodes.OutOfRangeClip);
        Assert.Equal(ProjectHealthSeverity.Error, issue.Severity);
        Assert.True(issue.AutoFixable);

        Assert.Equal(1, ProjectHealthAdvisor.AutoFixSafeIssues(scene));
        var fixedTrack = Assert.Single(scene.Snapshot.Manifest.Timeline!.Tracks, candidate => candidate.LayerId == layer);
        Assert.Equal((0, 24), (fixedTrack.InFrame, fixedTrack.OutFrame));
        Assert.Equal(ProjectHealthAdvisor.MaxScore, ProjectHealthAdvisor.Analyze(scene.Snapshot).Score);
        Assert.True(scene.Undo());
        Assert.Equal((-5, 200), (scene.Snapshot.Manifest.Timeline!.Tracks[0].InFrame, scene.Snapshot.Manifest.Timeline.Tracks[0].OutFrame));
    }

    [Fact]
    public void ALayerSurfaceManyTimesTheCanvasIsAMemoryHazard()
    {
        var id = Guid.NewGuid();
        var manifest = new ProjectManifest
        {
            DocumentId = Guid.NewGuid(),
            Width = 64,
            Height = 48,
            ActiveLayerId = id,
            Layers =
            [
                new ProjectLayerRecord
                {
                    Id = id,
                    Name = "Panorama",
                    IsVisible = true,
                    Opacity = 1,
                    ImageFile = ProjectValidator.Uuid(id) + ".png",
                    Transform = new LayerTransform { Origin = new PointD(0, 0), Size = new SizeD(64, 48) },
                },
            ],
        };
        var snapshot = new ProjectSnapshot
        {
            Manifest = manifest,
            Images = new Dictionary<Guid, Surface> { [id] = new(400, 300) },
            Masks = new Dictionary<Guid, MaskSurface>(),
        };

        var report = ProjectHealthAdvisor.Analyze(snapshot);
        var issue = Assert.Single(report.Issues, candidate => candidate.Code == ProjectHealthCodes.OversizedSurfaceMemory);
        Assert.Equal(id, issue.LayerId);
        Assert.Equal(ProjectHealthSeverity.Warning, issue.Severity);
        Assert.False(issue.AutoFixable);
        Assert.Contains("times the 64 × 48 canvas", issue.Message);
        Assert.Equal(400L * 300 * 4, report.EstimatedMemoryBytes);

        // The hazard costs points but a clean-looking document is otherwise complete.
        Assert.True(report.Score is > 0 and < ProjectHealthAdvisor.MaxScore);
        Assert.Equal(0, report.AutoFixableCount);
    }

    [Fact]
    public void AnalyzeCountsMasksTowardTheMemoryEstimate()
    {
        var scene = EditorDocument.Create(32, 24);
        var layer = scene.Snapshot.Manifest.Layers[0].Id;
        var snapshot = new ProjectSnapshot
        {
            Manifest = scene.Snapshot.Manifest,
            Images = scene.Snapshot.Images,
            Masks = new Dictionary<Guid, MaskSurface> { [layer] = new(32, 24) },
        };

        var report = ProjectHealthAdvisor.Analyze(snapshot);

        Assert.Equal(32L * 24 * 4 + (32L * 24), report.EstimatedMemoryBytes);
        Assert.True(report.IsHealthy);
    }

    [Fact]
    public async Task TheRepairSurvivesASaveAndAReopen()
    {
        var scene = EditorDocument.Create(32, 24);
        Assert.True(scene.SetAnimationSettings(12, 24, true));
        var keyed = scene.Snapshot.Manifest.Layers[0].Id;
        Assert.True(scene.SetAnimationKeys(keyed, 4, Key(AnimationProperty.PositionX, 12)));
        Assert.True(scene.RemoveAnimationKeys(keyed, 4, [AnimationProperty.PositionX]));
        var dead = Assert.IsType<ProjectLayerRecord>(scene.AddBlankLayer()).Id;
        Assert.True(scene.ReplaceLayerImage(dead, new Surface(8, 8), null));
        Assert.True(scene.SetVisible(dead, false));

        string root = ScratchRoot();
        try
        {
            string package = Path.Combine(root, "Audit.comp");
            await ProjectStore.SaveAsync(scene.CaptureSave().Snapshot, package);
            string asset = Path.Combine(package, ProjectStore.ImagesFolderName, ProjectValidator.Uuid(dead) + ".png");
            Assert.True(File.Exists(asset));

            // The tool's own flow: load the package, audit it, repair a detached document, save.
            var loaded = await ProjectStore.LoadAsync(package);
            var before = ProjectHealthAdvisor.Analyze(loaded);
            Assert.Equal(2, before.AutoFixableCount);
            Assert.True(before.Score < ProjectHealthAdvisor.MaxScore);

            var document = new EditorDocument(loaded);
            Assert.Equal(2, ProjectHealthAdvisor.AutoFixSafeIssues(document));
            ProjectValidator.Validate(document.Snapshot.Manifest);
            await ProjectStore.SaveAsync(document.CaptureSave().Snapshot, package);

            var reopened = await ProjectStore.LoadAsync(package);
            Assert.Equal(ProjectHealthAdvisor.MaxScore, ProjectHealthAdvisor.Analyze(reopened).Score);
            Assert.DoesNotContain(reopened.Manifest.Layers, layer => layer.Id == dead);
            Assert.Empty(reopened.Manifest.Timeline!.Tracks);
            // The save removed the asset of the layer the repair deleted.
            Assert.False(File.Exists(asset));
            Assert.True(Directory.Exists(Path.Combine(package, ProjectStore.ImagesFolderName)));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>A scratch folder this process may write: the test output folder, or the temp folder
    /// when the host is sandboxed away from it.</summary>
    private static string ScratchRoot()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "project-health-scratch", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            return root;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Path.Combine(Path.GetTempPath(), "compositor-health-" + Guid.NewGuid().ToString("N"));
        }
    }
}

