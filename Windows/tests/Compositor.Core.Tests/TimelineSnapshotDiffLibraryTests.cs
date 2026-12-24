using System.Text.Json;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The snapshot diff engine: two snapshots that hold the same state report nothing, a layer that is
/// added, removed or edited is identified by UUID with the exact fields that moved, keyframes and
/// effect kinds are counted as keys and kinds rather than as blobs, the Markdown and plain-text
/// summaries render those findings, and a live document is diffed against the state its newest undo
/// step would restore — with a document that has no history yielding a zero-change report.
/// </summary>
public sealed class TimelineSnapshotDiffLibraryTests
{
    private static readonly Guid DocumentId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid BackgroundId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid TitleId = Guid.Parse("33333333-3333-4333-8333-333333333333");
    private static readonly Guid CaptionId = Guid.Parse("44444444-4444-4444-8444-444444444444");

    // ---- equal states ----

    [Fact]
    public void IdenticalSnapshotsReportNoChanges()
    {
        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(Snapshot(Manifest()), Snapshot(Manifest()));

        Assert.False(report.HasChanges);
        Assert.False(report.CanvasChanged);
        Assert.False(report.FrameRateChanged);
        Assert.False(report.DurationChanged);
        Assert.Equal(0, report.TotalChanges);
        Assert.Equal(0, report.KeyframeChanges);
        Assert.Equal(0, report.EffectChanges);
        Assert.Empty(report.DocumentChanges);
        Assert.Empty(report.AddedLayers);
        Assert.Empty(report.RemovedLayers);
        Assert.Empty(report.ModifiedLayers);
        Assert.Equal(2, report.LayerCountBefore);
        Assert.Equal(2, report.LayerCountAfter);
    }

    [Fact]
    public void StructureOnlySnapshotCarriesNoDecodedPixels()
    {
        var manifest = Manifest();
        var snapshot = TimelineSnapshotDiffLibrary.StructureOnlySnapshot(manifest);

        Assert.Empty(snapshot.Images);
        Assert.Empty(snapshot.Masks);
        Assert.Same(manifest, snapshot.Manifest);
    }

    // ---- layers ----

    [Fact]
    public void AddedAndRemovedLayersAreIdentified()
    {
        var before = Manifest();
        var after = Manifest();
        after.Layers.RemoveAll(layer => layer.Id == TitleId);
        after.Timeline!.Tracks.RemoveAll(track => track.LayerId == TitleId);
        var caption = Layer(CaptionId, "Caption", opacity: .5);
        after.Layers.Add(caption);
        after.Timeline.Tracks.Add(OpacityTrack(caption));
        after.ActiveLayerId = caption.Id;

        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(Snapshot(before), Snapshot(after));

        Assert.True(report.HasChanges);
        var added = Assert.Single(report.AddedLayers);
        Assert.Equal(CaptionId, added.LayerId);
        Assert.Equal("Caption", added.Name);
        Assert.Equal(LayerDiffKind.Added, added.Kind);
        Assert.Equal(2, added.KeyframeChanges);
        Assert.Empty(added.Changes);

        var removed = Assert.Single(report.RemovedLayers);
        Assert.Equal(TitleId, removed.LayerId);
        Assert.Equal("Title", removed.Name);
        Assert.Equal(LayerDiffKind.Removed, removed.Kind);
        Assert.Equal(2, removed.KeyframeChanges);
        Assert.Empty(removed.Changes);

        Assert.Empty(report.ModifiedLayers);
        Assert.Contains(report.DocumentChanges, change => change.Field == "document.activeLayerId");
        // One added layer, one removed layer and the document's active layer.
        Assert.Equal(3, report.TotalChanges);
    }

    [Fact]
    public void ModifiedLayerFieldsAreReportedExactly()
    {
        var before = Manifest();
        var after = Manifest();
        var title = LayerOf(after, TitleId);
        title.Name = "Opening Title";
        title.IsVisible = false;
        title.Opacity = .4;
        title.ImageFile = "title.png";
        title.Transform.Origin = new PointD(100, 140);
        title.Transform.Size = new SizeD(800, 200);
        title.Transform.Rotation = 12.5;
        after.Timeline!.Tracks.Single(track => track.LayerId == TitleId).InFrame = 24;

        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(Snapshot(before), Snapshot(after));

        var entry = Assert.Single(report.ModifiedLayers);
        Assert.Equal(LayerDiffKind.Modified, entry.Kind);
        Assert.Equal(TitleId, entry.LayerId);
        Assert.Equal("Opening Title", entry.Name);
        AssertChange(entry, "name", "Title", "Opening Title");
        AssertChange(entry, "isVisible", "true", "false");
        AssertChange(entry, "opacity", "0.75", "0.4");
        AssertChange(entry, "image", "none", "title.png");
        AssertChange(entry, "transform.originX", "40", "100");
        AssertChange(entry, "transform.originY", "60", "140");
        AssertChange(entry, "transform.width", "400", "800");
        AssertChange(entry, "transform.height", "120", "200");
        AssertChange(entry, "transform.rotation", "0", "12.5");
        AssertChange(entry, "clip.inFrame", "0", "24");
        Assert.DoesNotContain(entry.Changes, change => change.Field == "isGroup");
        Assert.Equal(report.TotalChanges, entry.ChangeCount);
    }

    [Fact]
    public void NestedModeledFieldsAreReportedPerProperty()
    {
        var before = Manifest();
        var after = Manifest();
        LayerOf(after, TitleId).Text!.FontSize = 96;
        LayerOf(after, TitleId).Text!.Content = "Hello, world";

        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(Snapshot(before), Snapshot(after));

        var entry = Assert.Single(report.ModifiedLayers);
        AssertChange(entry, "text.content", "Hello", "Hello, world");
        AssertChange(entry, "text.fontSize", "72", "96");
        Assert.DoesNotContain(entry.Changes, change => change.Field == "text.fontName");
    }

    // ---- keyframes and effects ----

    [Fact]
    public void KeyframeAndEffectChangesAreCounted()
    {
        var before = Manifest();
        var after = Manifest();
        var track = after.Timeline!.Tracks.Single(candidate => candidate.LayerId == TitleId);
        track.Opacity =
        [
            new AnimationKeyframe { Frame = 0, Value = .5 },
            new AnimationKeyframe { Frame = 90, Value = 1, Interpolation = "hold" },
        ];
        LayerOf(after, TitleId).Effects = Effects("""
            {"stroke":{"size":4,"red":0,"green":0,"blue":0,"opacity":1},"shadow":{"angle":90,"distance":20}}
            """);

        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(Snapshot(before), Snapshot(after));

        var entry = Assert.Single(report.ModifiedLayers);
        // Frame 0 changed value, frame 60 disappeared and frame 90 arrived.
        Assert.Equal(3, entry.KeyframeChanges);
        Assert.Equal(1, entry.EffectChanges);
        Assert.Equal(3, report.KeyframeChanges);
        Assert.Equal(1, report.EffectChanges);
        AssertChange(entry, "keyframes.opacity@0", "0.25 (linear)", "0.5 (linear)");
        AssertChange(entry, "keyframes.opacity@90", "absent", "1 (hold)");
        AssertChange(entry, "keyframes.opacity@60", "1 (linear)", "absent");

        var addedShadow = entry.Changes.Single(change => change.Field == "effects.shadow");
        Assert.Equal("absent", addedShadow.Before);
        Assert.Contains("\"distance\":20", addedShadow.After);
    }

    [Fact]
    public void RemovingAnEffectIsCountedWithoutChangingOtherKinds()
    {
        var before = Manifest();
        var after = Manifest();
        LayerOf(after, TitleId).Effects = null;

        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(Snapshot(before), Snapshot(after));

        var entry = Assert.Single(report.ModifiedLayers);
        Assert.Equal(1, entry.EffectChanges);
        var stroke = Assert.Single(entry.Changes);
        Assert.Equal("effects.stroke", stroke.Field);
        Assert.Equal("absent", stroke.After);
    }

    // ---- canvas and timeline ----

    [Fact]
    public void CanvasAndTimelineChangesAreReported()
    {
        var before = Manifest();
        var after = Manifest();
        after.Width = 1920;
        after.Height = 1080;
        after.Timeline!.FramesPerSecond = 30;
        after.Timeline.DurationFrames = 180;
        after.Timeline.Loop = false;
        foreach (var track in after.Timeline.Tracks) track.OutFrame = 180;

        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(Snapshot(before), Snapshot(after));

        Assert.True(report.CanvasChanged);
        Assert.True(report.FrameRateChanged);
        Assert.True(report.DurationChanged);
        Assert.Equal(24, report.FramesPerSecondBefore);
        Assert.Equal(30, report.FramesPerSecondAfter);
        Assert.Equal(120, report.DurationFramesBefore);
        Assert.Equal(180, report.DurationFramesAfter);
        var fields = report.DocumentChanges.Select(change => change.Field).ToArray();
        Assert.Contains("canvas.width", fields);
        Assert.Contains("canvas.height", fields);
        Assert.Contains("timeline.framesPerSecond", fields);
        Assert.Contains("timeline.durationFrames", fields);
        Assert.Contains("timeline.loop", fields);
        AssertChange(report, "canvas.width", "1280", "1920");
        AssertChange(report, "timeline.durationFrames", "120", "180");
    }

    [Fact]
    public void ATimelineThatAppearsIsADocumentChange()
    {
        var before = Manifest();
        before.Timeline = null;
        var after = Manifest();

        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(Snapshot(before), Snapshot(after));

        AssertChange(report, "timeline", "none", "present");
        Assert.True(report.FrameRateChanged);
        Assert.Equal(0, report.FramesPerSecondBefore);
        Assert.Equal(24, report.FramesPerSecondAfter);
    }

    // ---- summaries ----

    [Fact]
    public void MarkdownSummaryDescribesEverySection()
    {
        var before = Manifest();
        var after = Manifest();
        after.Layers.RemoveAll(layer => layer.Id == TitleId);
        after.Timeline!.Tracks.RemoveAll(track => track.LayerId == TitleId);
        var caption = Layer(CaptionId, "Caption", opacity: .5);
        after.Layers.Add(caption);
        LayerOf(after, BackgroundId).Opacity = .25;

        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(Snapshot(before), Snapshot(after));
        string markdown = TimelineSnapshotDiffLibrary.FormatSummaryMarkdown(report);

        Assert.StartsWith("# Snapshot diff", markdown);
        // One document change (the track list), one added layer, one removed layer, one edited layer.
        Assert.Contains("- **Changes:** 4", markdown);
        Assert.Contains("## Document", markdown);
        Assert.Contains("| Field | Before | After |", markdown);
        Assert.Contains("## Added layers (1)", markdown);
        Assert.Contains("**Caption**", markdown);
        Assert.Contains("## Removed layers (1)", markdown);
        Assert.Contains("**Title**", markdown);
        Assert.Contains("## Modified layers (1)", markdown);
        Assert.Contains("| `opacity` | 1 | 0.25 |", markdown);
        Assert.Contains("keyframes", markdown);
    }

    [Fact]
    public void MarkdownSummaryOfAnUnchangedReportSaysSo()
    {
        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(Snapshot(Manifest()), Snapshot(Manifest()));
        string markdown = TimelineSnapshotDiffLibrary.FormatSummaryMarkdown(report);

        Assert.StartsWith("# Snapshot diff", markdown);
        Assert.Contains("No changes:", markdown);
        Assert.Contains("2 layers", markdown);
        Assert.DoesNotContain("| Field | Before | After |", markdown);
        Assert.DoesNotContain("##", markdown);
    }

    [Fact]
    public void MarkdownEscapesPipesInLayerNames()
    {
        var before = Manifest();
        var after = Manifest();
        LayerOf(after, TitleId).Name = "Title | Subtitle";

        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(Snapshot(before), Snapshot(after));
        string markdown = TimelineSnapshotDiffLibrary.FormatSummaryMarkdown(report);

        Assert.Contains(@"Title \| Subtitle", markdown);
        // The escaped name must not spill an extra cell into the row.
        Assert.DoesNotContain("Title | Subtitle", markdown);
    }

    [Fact]
    public void TextSummaryNamesEachModifiedField()
    {
        var before = Manifest();
        var after = Manifest();
        LayerOf(after, BackgroundId).Opacity = .5;

        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(Snapshot(before), Snapshot(after));
        string text = TimelineSnapshotDiffLibrary.FormatSummaryText(report);

        Assert.StartsWith("Snapshot diff: 1 change.", text);
        Assert.Contains("  Layers: 2 -> 2 (0 added, 0 removed, 1 modified)", text);
        Assert.Contains("Modified layers (1):", text);
        Assert.Contains("    opacity: 1 -> 0.5", text);
    }

    [Fact]
    public void TextSummaryOfAnUnchangedReportSaysSo()
    {
        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(Snapshot(Manifest()), Snapshot(Manifest()));
        string text = TimelineSnapshotDiffLibrary.FormatSummaryText(report);

        Assert.StartsWith("Snapshot diff: no changes.", text);
        Assert.Contains("No changes:", text);
    }

    // ---- live document ----

    [Fact]
    public void ANewDocumentHasNoUndoBaselineAndReportsNoChanges()
    {
        var document = EditorDocument.Create(320, 180);

        var report = TimelineSnapshotDiffLibrary.CompareWithUndoBaseline(document);

        Assert.False(report.HasChanges);
        Assert.Equal(0, report.TotalChanges);
        Assert.Equal(1, report.LayerCountBefore);
        Assert.Equal(1, report.LayerCountAfter);
        Assert.Equal(320, report.WidthBefore);
        Assert.False(report.FrameRateChanged);
    }

    [Fact]
    public void TheUndoBaselineIsTheStateBeforeTheNewestChange()
    {
        var document = EditorDocument.Create(320, 180);
        var layer = Assert.Single(document.Snapshot.Manifest.Layers);
        Assert.True(document.RenameLayer(layer.Id, "Renamed"));
        Assert.True(document.SetOpacity(layer.Id, .25));

        var report = TimelineSnapshotDiffLibrary.CompareWithUndoBaseline(document);

        Assert.True(report.HasChanges);
        Assert.Equal(1, report.TotalChanges);
        var entry = Assert.Single(report.ModifiedLayers);
        Assert.Equal("Renamed", entry.Name);
        // Only the newest change is behind the baseline: the earlier rename is already in it.
        Assert.DoesNotContain(entry.Changes, change => change.Field == "name");
        AssertChange(entry, "opacity", "1", "0.25");
    }

    // ---- null arguments ----

    [Fact]
    public void NullArgumentsAreRejected()
    {
        var snapshot = Snapshot(Manifest());

        Assert.Throws<ArgumentNullException>(() => TimelineSnapshotDiffLibrary.CompareSnapshots(null!, snapshot));
        Assert.Throws<ArgumentNullException>(() => TimelineSnapshotDiffLibrary.CompareSnapshots(snapshot, null!));
        Assert.Throws<ArgumentNullException>(() => TimelineSnapshotDiffLibrary.StructureOnlySnapshot(null!));
        Assert.Throws<ArgumentNullException>(() => TimelineSnapshotDiffLibrary.FormatSummaryMarkdown(null!));
        Assert.Throws<ArgumentNullException>(() => TimelineSnapshotDiffLibrary.FormatSummaryText(null!));
        Assert.Throws<ArgumentNullException>(() => TimelineSnapshotDiffLibrary.CompareWithUndoBaseline(null!));
    }

    // ---- fixtures ----

    /// <summary>Two layers — a full-canvas background and a 400 × 120 title with text and a stroke —
    /// over a 1280 × 720, 24 fps, 120-frame timeline with two opacity ramps.</summary>
    private static ProjectManifest Manifest()
    {
        var background = Layer(BackgroundId, "Background");
        var title = Layer(TitleId, "Title", opacity: .75);
        title.Transform.Origin = new PointD(40, 60);
        title.Transform.Size = new SizeD(400, 120);
        title.Text = new LayerTextStyle
        {
            Content = "Hello",
            FontName = "Helvetica",
            FontSize = 72,
            Red = 1,
            Green = 1,
            Blue = 1,
        };
        title.Effects = Effects("""{"stroke":{"size":4,"red":0,"green":0,"blue":0,"opacity":1}}""");

        var timeline = new ProjectTimeline
        {
            DurationFrames = 120,
            FramesPerSecond = 24,
            Loop = true,
            Tracks = [OpacityTrack(background), OpacityTrack(title)],
        };

        return new ProjectManifest
        {
            Format = ProjectManifest.FormatIdentifier,
            Version = ProjectManifest.CurrentVersion,
            ColorSpace = "sRGB",
            Resolution = 72,
            DocumentId = DocumentId,
            Width = 1280,
            Height = 720,
            ActiveLayerId = TitleId,
            Layers = [background, title],
            Timeline = timeline,
        };
    }

    private static ProjectLayerRecord Layer(Guid id, string name, double opacity = 1) => new()
    {
        Id = id,
        Name = name,
        IsVisible = true,
        Opacity = opacity,
        BlendMode = LayerBlendMode.Normal,
        IsGroup = false,
        Transform = new LayerTransform
        {
            Origin = new PointD(0, 0),
            Size = new SizeD(1280, 720),
            Rotation = 0,
            FlipX = false,
            FlipY = false,
            Sampling = LayerSampling.HighQuality,
        },
    };

    private static LayerAnimationTrack OpacityTrack(ProjectLayerRecord layer) => new()
    {
        LayerId = layer.Id,
        InFrame = 0,
        OutFrame = 120,
        Opacity =
        [
            new AnimationKeyframe { Frame = 0, Value = .25 },
            new AnimationKeyframe { Frame = 60, Value = 1 },
        ],
    };

    private static ProjectLayerRecord LayerOf(ProjectManifest manifest, Guid id) =>
        manifest.Layers.Single(layer => layer.Id == id);

    private static ProjectSnapshot Snapshot(ProjectManifest manifest) =>
        TimelineSnapshotDiffLibrary.StructureOnlySnapshot(manifest);

    /// <summary>An Effects fragment as the manifest holds it: untyped JSON the port preserves verbatim.</summary>
    private static JsonElement Effects(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static void AssertChange(LayerDiffEntry entry, string field, string before, string after)
    {
        var change = Assert.Single(entry.Changes,
            candidate => string.Equals(candidate.Field, field, StringComparison.Ordinal));
        Assert.Equal(before, change.Before);
        Assert.Equal(after, change.After);
    }

    private static void AssertChange(ProjectSnapshotDiffReport report, string field, string before, string after)
    {
        var change = Assert.Single(report.DocumentChanges,
            candidate => string.Equals(candidate.Field, field, StringComparison.Ordinal));
        Assert.Equal(before, change.Before);
        Assert.Equal(after, change.After);
    }
}
