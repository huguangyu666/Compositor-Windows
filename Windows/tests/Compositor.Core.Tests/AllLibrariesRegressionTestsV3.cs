using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The whole-library integration regression for waves 18 through 20: one file stacks the eight engines
/// those waves landed — <see cref="ThumbnailPosterLibrary"/>, <see cref="MotionCurvePresetLibrary"/>,
/// <see cref="WatermarkAndBrandingLibrary"/>, <see cref="SrtSubtitleImportExportLibrary"/>,
/// <see cref="TimelineSnapshotDiffLibrary"/>, <see cref="AssetDeduplicationAndCleanupLibrary"/>,
/// <see cref="AudioDuckingAndFadeLibrary"/> and <see cref="BatchRenderQueueService"/> — on one project at
/// a time and proves that <see cref="ProjectValidator.Validate"/> still reports no error, that the
/// composed stack composites a real frame, that its structured diff names every field the stack moved,
/// that the asset audit folds and prunes without losing a pixel, that ducking and crossfading agree on
/// samples and on disk, that a batch dry run plans the whole thing without writing one byte, and that
/// Undo and Redo walk the entire stack back to the exact project it started from.
/// <para>
/// Every engine here already has its own unit suite; what is measured in this file is only what a single
/// library cannot show. The cover's text layers are what the physical springs animate; the branding marks
/// add clips beside them; the subtitle track lands as ordinary text layers on the same timeline; the diff
/// reads the result; the asset audit runs over a document the other engines authored into; the batch queue
/// is handed the saved package. That is the real contract of a release train: eight independent tools, one
/// legal manifest, one undo stack, one set of pixels.
/// </para>
/// </summary>
public sealed class AllLibrariesRegressionTestsV3
{
    private const int Width = 640;
    private const int Height = 360;
    private const int Fps = 30;
    private const int TimelineFrames = 240;

    /// <summary>
    /// Three SubRip cues whose times land exactly on frames at 30 fps, so an import and the export that
    /// follows it state the same instants rather than two roundings of the same second.
    /// </summary>
    private const string SampleSrt =
        "1\n00:00:00,500 --> 00:00:01,500\nFIRST LINE\n\n"
        + "2\n00:00:02,000 --> 00:00:03,000\nSECOND LINE\n\n"
        + "3\n00:00:03,500 --> 00:00:04,500\nTHIRD LINE\n";

    // ---- the whole stack: cover, springs, branding and subtitles ----

    [Fact]
    public void TheCoverMotionAndBrandingStackComposesIntoOneValidUndoableProject()
    {
        var stage = BuildWaveThreeStack();
        var document = stage.Document;
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var manifest = document.Snapshot.Manifest;
        Assert.Equal(Width, manifest.Width);
        Assert.Equal(Height, manifest.Height);
        Assert.Equal(Fps, manifest.Timeline!.FramesPerSecond);
        Assert.Equal(TimelineFrames, manifest.Timeline.DurationFrames);
        // Two staged layers plus the cover's four, the bug's two, nine screener tiles, the bar's four,
        // the slate's four and the subtitle track's three.
        Assert.Equal(28, manifest.Layers.Count);

        // The cover's own stacking order: the accent bar under the word, the ink outline welded to it.
        var headline = LayerOf(document, stage.HeadlineId);
        Assert.Equal("Cover Headline", headline.Name);
        Assert.Equal("WAVE 18 TO 20", headline.Text!.Content);
        var bar = Assert.Single(manifest.Layers, layer => layer.Name == "Cover Accent Bar");
        Assert.True(bar.Transform.Origin.Y > headline.Transform.Origin.Y + headline.Transform.Size.Height,
            "The accent bar does not sit under the headline.");
        Assert.InRange(bar.Transform.Size.Width, 8, headline.Transform.Size.Width + .001);
        Assert.True(manifest.Layers.IndexOf(bar) < manifest.Layers.IndexOf(headline),
            "The accent bar does not draw under the headline.");
        var outline = Assert.Single(manifest.Layers, layer => layer.Name == "Headline Ink Outline");
        Assert.Equal(AdjustmentKind.InkOutline, outline.Adjustment!.Kind);
        Assert.Equal(stage.HeadlineId, outline.MaskSourceId);
        Assert.Equal("JOINT REGRESSION",
            Assert.Single(manifest.Layers, layer => layer.Name == "Cover Kicker").Text!.Content);

        // The three physical curves baked onto the same track, each landing exactly where it was asked to.
        var track = TrackOf(document, stage.HeadlineId);
        Assert.Equal((0, 180), (track.InFrame, track.OutFrame));
        Assert.InRange(track.PositionX.Count, 31, 32);
        Assert.Equal(36, track.PositionX[^1].Frame);
        Assert.Equal(36, track.PositionY[^1].Frame);
        Assert.Equal(headline.Transform.Center.X, AnimationEvaluator.Sample(track.PositionX, 36, 0), 6);
        Assert.Equal(headline.Transform.Center.Y, AnimationEvaluator.Sample(track.PositionY, 36, 0), 6);
        // The spring starts displaced by the requested offset and settles back onto the authored pose.
        Assert.Equal(headline.Transform.Center.Y - 120, AnimationEvaluator.Sample(track.PositionY, 6, 0), 6);
        Assert.Equal(24, track.ScaleX[^1].Frame);
        Assert.Equal(1, track.ScaleX[^1].Value, 9);
        // The settle leaves from the requested roll on its first frame and arrives at rest on its last;
        // the key before it is the hold that braces the window, so the curve starts one frame in.
        Assert.Equal(66, track.Rotation[^1].Frame);
        Assert.Equal(-3, track.Rotation.Single(key => key.Frame == 36).Value, 9);
        Assert.Equal(0, track.Rotation[^1].Value, 9);

        // Branding: a corner bug pinned top-right, a 3 by 3 screener lattice, a bottom-left bar and a slate.
        var bugPlate = Assert.Single(manifest.Layers, layer => layer.Name == "Channel Bug Plate");
        Assert.True(bugPlate.Transform.Center.X > Width / 2.0);
        Assert.True(bugPlate.Transform.Center.Y < Height / 2.0);
        var bugLabel = Assert.Single(manifest.Layers, layer => layer.Name == "Channel Bug Label");
        Assert.Equal("ORBIT ONE", bugLabel.Text!.Content);
        Assert.Equal((12, 150), (TrackOf(document, bugLabel.Id).InFrame, TrackOf(document, bugLabel.Id).OutFrame));

        var tiles = manifest.Layers
            .Where(layer => layer.Name.StartsWith("Draft Watermark ", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(9, tiles.Count);
        Assert.All(tiles, tile => Assert.Equal(-30, tile.Transform.Rotation, 9));
        Assert.All(tiles, tile => Assert.Equal(.22, tile.Opacity ?? 0, 9));
        Assert.All(tiles, tile => Assert.Equal((0, 180),
            (TrackOf(document, tile.Id).InFrame, TrackOf(document, tile.Id).OutFrame)));

        var socialBar = Assert.Single(manifest.Layers, layer => layer.Name == "Social Bar");
        Assert.True(socialBar.Transform.Center.Y > Height / 2.0);
        Assert.True(socialBar.Transform.Center.X < Width / 2.0);
        Assert.Equal("@orbit.one", Assert.Single(manifest.Layers, layer => layer.Name == "Social Handle").Text!.Content);
        Assert.Equal("@youtube",
            Assert.Single(manifest.Layers, layer => layer.Name == "Social Platform Tag").Text!.Content);

        var slate = Assert.Single(manifest.Layers, layer => layer.Name == "Review Slate Plate");
        Assert.True(slate.Transform.Center.X < Width / 2.0);
        Assert.True(slate.Transform.Center.Y < Height / 2.0);
        var version = Assert.Single(manifest.Layers, layer => layer.Name == "Review Version Line").Text!.Content;
        Assert.StartsWith("REVIEW COPY", version);
        Assert.Contains("v3.0", version);
        var readout = Assert.Single(manifest.Layers, layer => layer.Name == "Review Readout Line").Text!.Content;
        Assert.Contains("640 x 360", readout);
        Assert.Contains("30 fps", readout);
        Assert.Equal("CHECK THE BYTES",
            Assert.Single(manifest.Layers, layer => layer.Name == "Review Note Line").Text!.Content);

        // The three subtitle cues are ordinary text layers clipped to their own frames.
        Assert.Equal(3, stage.SubtitleLayerIds.Count);
        for (int index = 0; index < stage.SubtitleCues.Count; index++)
        {
            var cue = stage.SubtitleCues[index];
            var subtitle = LayerOf(document, stage.SubtitleLayerIds[index]);
            Assert.Equal(cue.Text, subtitle.Text!.Content);
            Assert.Equal((FrameOf(cue.Start), FrameOf(cue.End)),
                (TrackOf(document, subtitle.Id).InFrame, TrackOf(document, subtitle.Id).OutFrame));
        }

        // The composed stack draws a real frame at the document's own size.
        Assert.Equal(Width * Height * 4, Render(document, 40).Pixels.Length);

        // Every one of the nine library calls was exactly one undo step back to the staged project, and
        // redoing them all reproduces the same manifest byte for byte.
        string stackedManifest = ManifestOf(document);
        for (int index = 0; index < stage.Steps; index++)
            Assert.True(document.Undo(), "The stack did not roll back to the staged project.");
        Assert.Equal(stage.BaseManifest, ManifestOf(document));
        Assert.Equal(2, document.Snapshot.Manifest.Layers.Count);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        for (int index = 0; index < stage.Steps; index++)
            Assert.True(document.Redo(), "The stack did not roll forward again.");
        Assert.Equal(stackedManifest, ManifestOf(document));
    }

    // ---- subtitles: SRT in, layers on the timeline, SRT and VTT back out ----

    [Fact]
    public void SubtitlesRoundTripFromSrtThroughTheTimelineAndBackToBothFormats()
    {
        var stage = BuildWaveThreeStack();
        var document = stage.Document;
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var exported = SrtSubtitleImportExportLibrary.ExportTextLayersToCues(document.Snapshot);
        // Every visible text layer is on screen somewhere, so the export names them all.
        Assert.Equal(document.Snapshot.Manifest.Layers.Count(layer => layer.Text is not null), exported.Count);

        foreach (var cue in stage.SubtitleCues)
        {
            var roundTripped = Assert.Single(exported, candidate => candidate.Text == cue.Text);
            Assert.Equal(cue.Start, roundTripped.Start);
            Assert.Equal(cue.End, roundTripped.End);
        }

        // A canonical SubRip file reads back as exactly the cues it was written from, and so does WebVTT.
        // Both formats store milliseconds, so a cue is compared at the frame the project stores it on, and
        // both fold runs of whitespace, so the text is compared the way the parser will read it back.
        string srt = SrtSubtitleImportExportLibrary.FormatSrt(exported);
        Assert.Contains("00:00:00,500 --> 00:00:01,500", srt);
        var reparsed = SrtSubtitleImportExportLibrary.ParseSrt(srt);
        Assert.Equal(exported.Count, reparsed.Count);
        for (int index = 0; index < exported.Count; index++)
        {
            Assert.Equal(index + 1, reparsed[index].Index);
            Assert.Equal(FrameOf(exported[index].Start), FrameOf(reparsed[index].Start));
            Assert.Equal(FrameOf(exported[index].End), FrameOf(reparsed[index].End));
            Assert.Equal(FoldSpaces(exported[index].Text), FoldSpaces(reparsed[index].Text));
        }

        string vtt = SrtSubtitleImportExportLibrary.FormatVtt(exported);
        Assert.StartsWith(SrtSubtitleImportExportLibrary.WebVttHeader, vtt);
        var webCues = SrtSubtitleImportExportLibrary.ParseVtt(vtt);
        Assert.Equal(exported.Count, webCues.Count);
        for (int index = 0; index < exported.Count; index++)
        {
            Assert.Equal(FrameOf(exported[index].Start), FrameOf(webCues[index].Start));
            Assert.Equal(FrameOf(exported[index].End), FrameOf(webCues[index].End));
            Assert.Equal(FoldSpaces(exported[index].Text), FoldSpaces(webCues[index].Text));
        }

        // The import is its own undo step: one Undo takes the whole subtitle track away, one Redo returns it.
        int layersWithSubtitles = document.Snapshot.Manifest.Layers.Count;
        Assert.True(document.Undo());
        Assert.Equal(layersWithSubtitles - 3, document.Snapshot.Manifest.Layers.Count);
        Assert.DoesNotContain(document.Snapshot.Manifest.Layers,
            layer => stage.SubtitleLayerIds.Contains(layer.Id));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.True(document.Redo());
        Assert.Equal(layersWithSubtitles, document.Snapshot.Manifest.Layers.Count);
        Assert.All(stage.SubtitleLayerIds, id => Assert.NotNull(LayerOf(document, id)));
    }

    // ---- the structured diff names every added, removed and modified layer ----

    [Fact]
    public void TheStructuredSnapshotDiffNamesEveryAddedRemovedAndModifiedLayer()
    {
        var document = EditorDocument.Create(Width, Height);
        var background = document.Snapshot.Manifest.Layers[0];
        Assert.True(document.FillPixels(background.Id, 12, 14, 22));
        Assert.True(document.SetAnimationSettings(TimelineFrames, Fps, loop: true));
        Guid hero = AddPlate(document, "Hero Plate", 300, 180, 40, 88, 150, new PointD(Width * .5, Height * .55));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The baseline is the saved manifest itself, read back without decoding a package.
        var baseline = TimelineSnapshotDiffLibrary.StructureOnlySnapshot(
            ManifestJson.Deserialize(ManifestOf(document)));

        var cover = ThumbnailPosterLibrary.ApplyImpactBoldCover(document, "WAVE THREE", "JOINT REGRESSION", 0, 180);
        Assert.NotNull(cover);
        var bug = WatermarkAndBrandingLibrary.ApplyCornerChannelBug(document, "ORBIT ONE", 12, 150);
        Assert.NotNull(bug);
        Guid headline = cover!.Layers.Single(layer => layer.Role == "headline").Id;

        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(baseline, document.Snapshot);
        Assert.True(report.HasChanges);
        Assert.False(report.CanvasChanged);
        Assert.False(report.FrameRateChanged);
        Assert.False(report.DurationChanged);
        Assert.Equal(Width, report.WidthAfter);
        Assert.Equal(TimelineFrames, report.DurationFramesAfter);
        Assert.Empty(report.RemovedLayers);
        Assert.Empty(report.ModifiedLayers);
        Assert.Equal(cover.LayerCount + bug!.LayerCount, report.AddedLayers.Count);
        Assert.All(report.AddedLayers, entry => Assert.Equal(LayerDiffKind.Added, entry.Kind));
        Assert.Contains(report.AddedLayers, entry => entry.Name == "Cover Headline");
        Assert.Contains(report.AddedLayers, entry => entry.Name == "Channel Bug Label");
        // The document-level side of the same edit is the stack's new active layer and its six new tracks.
        Assert.Equal(2, report.DocumentChanges.Count);
        Assert.Contains(report.DocumentChanges, change => change.Field == "document.activeLayerId");
        Assert.Contains(report.DocumentChanges,
            change => change.Field == "timeline.tracks" && change.Before == "0" && change.After == "6");
        Assert.Equal(report.AddedLayers.Count + report.DocumentChanges.Count, report.TotalChanges);
        Assert.Equal(cover.KeyframeCount + bug.KeyframeCount, report.KeyframeChanges);
        Assert.Contains("## Added layers (6)", TimelineSnapshotDiffLibrary.FormatSummaryMarkdown(report));

        // Removing the picture layer is one whole-layer change, and nothing else moved at the document level.
        var withCover = TimelineSnapshotDiffLibrary.StructureOnlySnapshot(
            ManifestJson.Deserialize(ManifestOf(document)));
        Assert.True(document.DeleteLayer(hero));
        var removal = TimelineSnapshotDiffLibrary.CompareSnapshots(withCover, document.Snapshot);
        var removed = Assert.Single(removal.RemovedLayers);
        Assert.Equal(LayerDiffKind.Removed, removed.Kind);
        Assert.Equal(hero, removed.LayerId);
        Assert.Equal("Hero Plate", removed.Name);
        Assert.Empty(removed.Changes);
        Assert.Empty(removal.AddedLayers);
        Assert.Empty(removal.ModifiedLayers);
        Assert.Empty(removal.DocumentChanges);
        Assert.Equal(1, removal.TotalChanges);

        // A rename, an opacity and one added effect are three exact field changes on one layer.
        var beforeEdits = TimelineSnapshotDiffLibrary.StructureOnlySnapshot(
            ManifestJson.Deserialize(ManifestOf(document)));
        Assert.True(document.RenameLayer(headline, "Cover Headline Take Two"));
        Assert.True(document.SetOpacity(headline, .8));
        Assert.True(document.SetLayerEffects(headline, new LayerEffects
        {
            Stroke = new StrokeEffect { Size = 5, Red = .98, Green = .82, Blue = .1, Opacity = .9 },
        }));

        var edited = TimelineSnapshotDiffLibrary.CompareSnapshots(beforeEdits, document.Snapshot);
        var modified = Assert.Single(edited.ModifiedLayers);
        Assert.Equal(LayerDiffKind.Modified, modified.Kind);
        Assert.Equal(headline, modified.LayerId);
        Assert.Equal("Cover Headline Take Two", modified.Name);
        Assert.Equal(3, modified.ChangeCount);
        AssertChange(modified, "name", "Cover Headline", "Cover Headline Take Two");
        AssertChange(modified, "opacity", "1", "0.8");
        var stroke = Assert.Single(modified.Changes, change => change.Field == "effects.stroke");
        Assert.Equal("absent", stroke.Before);
        Assert.Contains("size", stroke.After, StringComparison.Ordinal);
        Assert.Equal(1, modified.EffectChanges);
        Assert.Equal(0, modified.KeyframeChanges);
        Assert.Equal(3, edited.TotalChanges);
        Assert.Empty(edited.AddedLayers);
        Assert.Empty(edited.RemovedLayers);
        Assert.Empty(edited.DocumentChanges);

        string markdown = TimelineSnapshotDiffLibrary.FormatSummaryMarkdown(edited);
        Assert.Contains("## Modified layers (1)", markdown);
        Assert.Contains("Cover Headline Take Two", markdown);
        Assert.Contains("`effects.stroke`", markdown);
        string text = TimelineSnapshotDiffLibrary.FormatSummaryText(edited);
        Assert.StartsWith("Snapshot diff: 3 changes.", text);
        Assert.Contains("effects.stroke:", text);
        Assert.Contains("Cover Headline Take Two", text);
    }

    // ---- the same diff, read against the undo stack ----

    [Fact]
    public void TheSnapshotDiffAgreesWithUndoRedoAtEveryStep()
    {
        // A document with no history has no baseline, and the diff says so instead of throwing.
        var fresh = EditorDocument.Create(320, 180);
        var freshReport = TimelineSnapshotDiffLibrary.CompareWithUndoBaseline(fresh);
        Assert.False(freshReport.HasChanges);
        Assert.Equal(0, freshReport.TotalChanges);
        Assert.Equal(320, freshReport.WidthBefore);
        Assert.StartsWith("Snapshot diff: no changes.", TimelineSnapshotDiffLibrary.FormatSummaryText(freshReport));

        var document = EditorDocument.Create(Width, Height);
        var background = document.Snapshot.Manifest.Layers[0];
        Assert.True(document.FillPixels(background.Id, 10, 12, 20));
        Assert.True(document.SetAnimationSettings(TimelineFrames, Fps, loop: true));
        var cover = ThumbnailPosterLibrary.ApplyImpactBoldCover(document, "SPRING COVER", null, 0, 120);
        Assert.NotNull(cover);
        Guid headline = cover!.Layers.Single(layer => layer.Role == "headline").Id;
        ProjectValidator.Validate(document.Snapshot.Manifest);

        string beforeCurve = ManifestOf(document);
        Assert.True(MotionCurvePresetLibrary.ApplySpringSlideIn(document, headline, 4, 34, 0, -120));

        var spring = TimelineSnapshotDiffLibrary.CompareWithUndoBaseline(document);
        Assert.True(spring.HasChanges);
        var curve = Assert.Single(spring.ModifiedLayers);
        Assert.Equal(headline, curve.LayerId);
        Assert.Equal(curve.ChangeCount, spring.TotalChanges);
        Assert.Equal(curve.KeyframeChanges, spring.KeyframeChanges);
        Assert.True(spring.KeyframeChanges >= 62,
            $"The spring baked {spring.KeyframeChanges} keys, not one per frame and axis.");
        Assert.Contains(curve.Changes, change => change.Field.StartsWith("keyframes.positionX@", StringComparison.Ordinal));
        Assert.Contains(curve.Changes, change => change.Field.StartsWith("keyframes.positionY@", StringComparison.Ordinal));
        Assert.Empty(spring.AddedLayers);
        Assert.Empty(spring.RemovedLayers);
        Assert.Empty(spring.DocumentChanges);

        // Undo restores the pose the diff named; the diff against that baseline is clean again.
        Assert.True(document.Undo());
        Assert.Equal(beforeCurve, ManifestOf(document));
        var undone = TimelineSnapshotDiffLibrary.CompareSnapshots(
            TimelineSnapshotDiffLibrary.StructureOnlySnapshot(ManifestJson.Deserialize(beforeCurve)),
            document.Snapshot);
        Assert.False(undone.HasChanges);
        Assert.Equal(0, undone.TotalChanges);
        Assert.StartsWith("Snapshot diff: no changes.", TimelineSnapshotDiffLibrary.FormatSummaryText(undone));

        Assert.True(document.Redo());
        var redone = TimelineSnapshotDiffLibrary.CompareWithUndoBaseline(document);
        Assert.Equal(spring.TotalChanges, redone.TotalChanges);
        Assert.Equal(spring.KeyframeChanges, redone.KeyframeChanges);
        var fromBaseline = TimelineSnapshotDiffLibrary.CompareSnapshots(
            TimelineSnapshotDiffLibrary.StructureOnlySnapshot(ManifestJson.Deserialize(beforeCurve)),
            document.Snapshot);
        Assert.Equal(spring.TotalChanges, fromBaseline.TotalChanges);
        Assert.Equal(spring.KeyframeChanges, fromBaseline.KeyframeChanges);
    }

    // ---- the asset audit folds and prunes, and undo puts every byte back ----

    [Fact]
    public void TheAssetAuditAndCleanupFoldDuplicatesAndPruneOrphansLosslessly()
    {
        var document = EditorDocument.Create(200, 140);
        var background = document.Snapshot.Manifest.Layers[0];
        Assert.True(document.FillPixels(background.Id, 30, 34, 48));

        // Two content-identical opaque plates, the second stacked directly on the first and placed the same way.
        var canonical = document.ImportImage(Plate(120, 80, 40, 96, 168), "Plate");
        var copy = document.ImportImage(Plate(120, 80, 40, 96, 168), "Plate Copy");
        canonical.Transform = new LayerTransform
        {
            Origin = new PointD(40, 30),
            Size = new SizeD(120, 80),
        };
        copy.Transform = new LayerTransform
        {
            Origin = new PointD(40, 30),
            Size = new SizeD(120, 80),
        };

        // A raster no layer names any more: the stale asset the prune is for.
        Guid orphanId = Guid.NewGuid();
        var images = new Dictionary<Guid, Surface>(document.Snapshot.Images)
        {
            [orphanId] = Plate(48, 32, 200, 70, 40),
        };
        document = new EditorDocument(new ProjectSnapshot
        {
            Manifest = document.Snapshot.Manifest,
            Images = images,
            Masks = new Dictionary<Guid, MaskSurface>(),
        });

        var audit = AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot);
        Assert.Equal(4, audit.TotalAssetCount);
        Assert.Equal(194_944, audit.EstimatedMemoryBytes);
        Assert.Equal(0, audit.MissingAssetCount);
        Assert.False(audit.IsClean);
        var orphan = Assert.Single(audit.OrphanAssets);
        Assert.Equal(orphanId, orphan.LayerId);
        Assert.Equal(RasterAssetKind.Image, orphan.Kind);
        Assert.True(orphan.IsOrphaned);
        Assert.Equal(6_144, orphan.ByteCount);
        Assert.Equal(6_144, audit.OrphanBytes);

        var group = Assert.Single(audit.DuplicateGroups);
        Assert.Equal(RasterAssetKind.Image, group.Kind);
        Assert.Equal(canonical.Id, group.Canonical.LayerId);
        Assert.Equal(2, group.AssetCount);
        Assert.Equal(copy.Id, Assert.Single(group.FoldableLayerIds));
        Assert.Equal(DuplicateFoldStatus.Foldable, group.Status);
        Assert.True(group.CanFold);
        Assert.Equal(38_400, group.FoldableBytes);
        Assert.Equal(38_400, group.RedundantBytes);
        Assert.Equal(38_400, audit.FoldableDuplicateBytes);
        Assert.Equal(6_144 + 38_400, audit.PotentialSavingsBytes);

        // Folding the copy is one step: the duplicate layer and its raster leave, the active layer is repointed.
        string beforeFold = ManifestOf(document);
        int imagesBefore = document.Snapshot.Images.Count;
        int depth = document.HistoryStates.Count;
        var fold = AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(document);
        Assert.True(fold.Applied, fold.Note);
        Assert.Equal(AssetDeduplicationAndCleanupLibrary.DeduplicateOperation, fold.Operation);
        Assert.Equal(1, fold.RemovedLayerCount);
        Assert.Equal(1, fold.RemovedAssetCount);
        Assert.Equal(1, fold.RedirectedReferenceCount);
        Assert.Equal(38_400, fold.FreedBytes);
        Assert.Equal(copy.Id, Assert.Single(fold.RemovedLayerIds));
        AssertOneStep(document, depth + 1);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        Assert.Equal(imagesBefore - 1, document.Snapshot.Images.Count);
        Assert.DoesNotContain(document.Snapshot.Manifest.Layers, layer => layer.Id == copy.Id);
        Assert.Equal(canonical.Id, document.Snapshot.Manifest.ActiveLayerId);
        var folded = AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot);
        Assert.Empty(folded.DuplicateGroups);
        Assert.Equal(1, folded.OrphanAssetCount);

        // Pruning the orphan is the second step, and what is left is clean.
        string beforePrune = ManifestOf(document);
        int pruneDepth = document.HistoryStates.Count;
        var prune = AssetDeduplicationAndCleanupLibrary.PruneOrphanAssets(document);
        Assert.True(prune.Applied, prune.Note);
        Assert.Equal(AssetDeduplicationAndCleanupLibrary.PruneOrphansOperation, prune.Operation);
        Assert.Equal(1, prune.RemovedAssetCount);
        Assert.Equal(0, prune.RemovedLayerCount);
        Assert.Equal(6_144, prune.FreedBytes);
        AssertOneStep(document, pruneDepth + 1);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var clean = AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot);
        Assert.True(clean.IsClean);
        Assert.Equal(2, clean.TotalAssetCount);

        // Both cleanups are reversible byte for byte: the orphan raster and the folded copy both come back.
        Assert.True(document.Undo());
        Assert.Equal(beforePrune, ManifestOf(document));
        Assert.Equal(3, document.Snapshot.Images.Count);
        Assert.True(document.Undo());
        Assert.Equal(beforeFold, ManifestOf(document));
        Assert.Equal(imagesBefore, document.Snapshot.Images.Count);
        Assert.True(document.Snapshot.Images.ContainsKey(copy.Id));
        Assert.Contains(document.Snapshot.Manifest.Layers, layer => layer.Id == copy.Id);
        Assert.True(document.Redo());
        Assert.True(document.Redo());
        Assert.True(AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot).IsClean);
    }

    // ---- audio finishing: ducking, crossfade, fades and normalization ----

    [Fact]
    public void AudioDuckingFadesAndCrossfadesAgreeOnSamplesAndOnDisk()
    {
        const int sampleRate = 48_000;
        var music = new float[sampleRate];
        Array.Fill(music, .5f);
        var voice = new float[sampleRate];
        for (int frame = 9_600; frame < 28_800; frame++) voice[frame] = .8f;

        // 0.2 s of silence, 0.4 s of speech, then silence: the bed steps down only under the voice.
        var ducked = (float[])music.Clone();
        var duck = AudioDuckingAndFadeLibrary.ApplyAutoDucking(ducked, voice, 1, sampleRate,
            thresholdLinear: .05, duckGainLinear: .25, attackSeconds: .005, releaseSeconds: .02);
        Assert.Equal(sampleRate, duck.SampleRate);
        Assert.Equal(sampleRate, duck.Frames);
        Assert.Equal(19_200, duck.DuckedFrames);
        Assert.True(duck.Ducked);
        Assert.Equal(.4, duck.DuckedSeconds, 9);
        Assert.InRange(duck.LowestGain, .25, .2501);
        Assert.InRange(duck.LowestGainDb, -12.05, -12.0);
        Assert.Equal(.5, ducked[0], 6);
        Assert.InRange(ducked[24_000], .124, .126);
        Assert.Equal(.5, ducked[^1], 3);

        // An equal-power crossfade keeps the join continuous at both ends and the summed level at one.
        var head = new float[4_800];
        Array.Fill(head, .4f);
        var tail = new float[4_800];
        Array.Fill(tail, -.2f);
        var joined = AudioDuckingAndFadeLibrary.CrossfadeConcat(head, tail, 1, sampleRate, .1);
        Assert.Equal(4_800, joined.Length);
        Assert.Equal(.4, joined[0], 6);
        Assert.Equal(-.2, joined[^1], 6);
        Assert.InRange(joined[2_400], .140, .143);

        // A raised-cosine fade starts and ends at exactly silence and leaves the body alone.
        var faded = (float[])music.Clone();
        AudioDuckingAndFadeLibrary.ApplyCosineFades(faded, 1, sampleRate, .05, .05);
        Assert.Equal(0f, faded[0]);
        Assert.Equal(0f, faded[^1]);
        Assert.Equal(.25, faded[1_200], 5);
        Assert.Equal(.5f, faded[2_400]);

        // Peak normalization lands the loudest sample on the requested dBFS.
        var normalized = (float[])music.Clone();
        double gain = AudioDuckingAndFadeLibrary.NormalizePeakDb(normalized, -6);
        Assert.Equal(AudioDuckingAndFadeLibrary.FromDbfs(-6) / .5, gain, 9);
        Assert.Equal(AudioDuckingAndFadeLibrary.FromDbfs(-6),
            AudioDuckingAndFadeLibrary.MeasurePeak(normalized), 6);

        // The same moves over the real format: one canonical 44-byte header, 16-bit samples, one file.
        string root = TempFolder("audio");
        try
        {
            var stereo = new float[2_000];
            for (int frame = 0; frame < 1_000; frame++)
            {
                stereo[frame * 2] = (float)(.6 * Math.Sin(frame * .05));
                stereo[frame * 2 + 1] = (float)(-.4 * Math.Cos(frame * .03));
            }

            string source = Path.Combine(root, "cue.wav");
            AudioDuckingAndFadeLibrary.WriteWav(source, stereo, 2, sampleRate);
            Assert.Equal(AudioDuckingAndFadeLibrary.WavHeaderBytes + stereo.Length * sizeof(short),
                new FileInfo(source).Length);
            Assert.True(AudioDuckingAndFadeLibrary.TryReadWav(source, out var cue));
            Assert.NotNull(cue);
            Assert.Equal(2, cue!.Channels);
            Assert.Equal(sampleRate, cue.SampleRate);
            Assert.Equal(1_000, cue.Frames);
            Assert.True(cue.IsStereo);
            // 16-bit PCM quantization moves a sample by at most one least-significant bit.
            for (int index = 0; index < stereo.Length; index++)
                Assert.InRange(Math.Abs((double)stereo[index] - cue.Samples[index]), 0d, 1d / 16_000d);

            string fadedPath = Path.Combine(root, "faded.wav");
            var finish = AudioDuckingAndFadeLibrary.FadeWav(fadedPath, source, .01, .01);
            Assert.Equal(AudioFinishOperation.CosineFade, finish.Operation);
            Assert.Equal(2, finish.Channels);
            Assert.Equal(sampleRate, finish.SampleRate);
            Assert.Equal(1_000, finish.Frames);
            Assert.False(finish.Ducked);
            Assert.Equal(1, finish.GainApplied);
            Assert.Equal(Path.GetFullPath(fadedPath), finish.OutputPath);
            Assert.Equal(new FileInfo(fadedPath).Length, finish.FileSizeBytes);
            Assert.True(AudioDuckingAndFadeLibrary.TryReadWav(fadedPath, out var written));
            Assert.NotNull(written);
            Assert.Equal(0f, written!.Samples[0]);
            Assert.Equal(0f, written.Samples[^1]);

            string joinPath = Path.Combine(root, "joined.wav");
            var crossfade = AudioDuckingAndFadeLibrary.CrossfadeWavs(joinPath, source, source, .01);
            Assert.Equal(AudioFinishOperation.Crossfade, crossfade.Operation);
            Assert.Equal(2, crossfade.Channels);
            Assert.Equal(1_520, crossfade.Frames);
            Assert.Equal(new FileInfo(joinPath).Length, crossfade.FileSizeBytes);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // ---- the batch queue plans the saved stack and writes nothing ----

    [Fact]
    public async Task TheBatchRenderQueueDryRunPlansTheStackedProjectWithoutWritingAFile()
    {
        var stage = BuildWaveThreeStack();
        var document = stage.Document;
        ProjectValidator.Validate(document.Snapshot.Manifest);

        string root = TempFolder("batch");
        try
        {
            string project = Path.Combine(root, "Waves18To20.comp");
            await ProjectStore.SaveAsync(document.CaptureSave().Snapshot, project);
            Assert.True(ProjectStore.IsProjectDirectory(project));
            byte[] digest = ProjectStore.ComputeDigest(project);

            string frames = Path.Combine(root, "out", "frames");
            string sheet = Path.Combine(root, "out", "cover-sheet.png");
            var queue = new BatchRenderQueueService();
            queue.Enqueue(new BatchRenderJobSpec
            {
                Name = "frames",
                ProjectPath = project,
                OutputPath = frames,
                StartFrame = 0,
                EndFrame = 12,
            });
            queue.Enqueue(new BatchRenderJobSpec
            {
                Name = "sheet",
                ProjectPath = project,
                OutputPath = sheet,
                Format = BatchRenderOutputFormat.ContactSheet,
                StartFrame = 0,
                EndFrame = TimelineFrames,
                ContactSheet = new ContactSheetOptions
                {
                    Columns = 2,
                    Rows = 2,
                    CellWidth = 320,
                    CellHeight = 180,
                    SampleCount = 4,
                },
            });

            var plans = queue.ValidateQueue();
            Assert.True(plans.IsValid);
            Assert.Equal(2, plans.TotalJobs);
            Assert.Equal(0, plans.IssueCount);

            var summary = await queue.DryRunAsync();
            Assert.True(summary.DryRun);
            Assert.True(summary.Succeeded);
            Assert.False(summary.WasCanceled);
            Assert.Equal(2, summary.TotalJobs);
            Assert.Equal(2, summary.CompletedCount);
            Assert.Equal(0, summary.FailedCount);
            Assert.Equal(0L, summary.FileSizeBytes);
            Assert.Equal(13, summary.FramesRendered);

            var sequence = Assert.Single(summary.Results, result => result.Name == "frames");
            Assert.Equal(BatchRenderOutputFormat.PngSequence, sequence.Format);
            Assert.Equal(BatchRenderJobStatus.Completed, sequence.Status);
            Assert.True(sequence.DryRun);
            Assert.Equal(12, sequence.Frames);
            Assert.Equal(Path.GetFullPath(frames), sequence.OutputPath);

            var contactSheet = Assert.Single(summary.Results, result => result.Name == "sheet");
            Assert.Equal(BatchRenderOutputFormat.ContactSheet, contactSheet.Format);
            Assert.Equal(1, contactSheet.Frames);
            Assert.True(contactSheet.DryRun);
            Assert.Equal(Path.GetFullPath(sheet), contactSheet.OutputPath);

            Assert.All(queue.GetJobs(), job => Assert.Equal(BatchRenderJobStatus.Completed, job.Status));
            Assert.All(queue.GetJobs(), job => Assert.True(job.Result!.DryRun));
            // A dry run reads the package and nothing else: no frame, no folder, no byte of output.
            Assert.False(Directory.Exists(Path.Combine(root, "out")));
            Assert.Equal(digest, ProjectStore.ComputeDigest(project));

            // A range past the end of the timeline is reported by the plan instead of rendering a blank batch.
            var broken = new BatchRenderQueueService();
            broken.Enqueue(new BatchRenderJobSpec
            {
                Name = "past the end",
                ProjectPath = project,
                OutputPath = Path.Combine(root, "too-late"),
                StartFrame = TimelineFrames + 30,
                EndFrame = TimelineFrames + 60,
            });
            var invalid = Assert.Single(broken.ValidateQueue().Jobs);
            Assert.False(invalid.IsValid);
            Assert.Contains(invalid.Issues, issue => issue.Contains("past the end", StringComparison.Ordinal));

            var refused = Assert.Single((await broken.DryRunAsync()).Results);
            Assert.Equal(BatchRenderJobStatus.Failed, refused.Status);
            Assert.True(refused.DryRun);
            Assert.Contains("past the end", refused.Error!);
            Assert.Equal(BatchRenderJobStatus.Failed, broken.GetJobs()[0].Status);
            Assert.False(Directory.Exists(Path.Combine(root, "too-late")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // ---- the whole stack through the real .comp format, and a diff of the reopened package ----

    [Fact]
    public async Task TheWholeStackSavesReopensAndDiffsItselfAsUnchanged()
    {
        var stage = BuildWaveThreeStack();
        var document = stage.Document;
        ProjectValidator.Validate(document.Snapshot.Manifest);
        string expectedManifest = ManifestOf(document);
        byte[] expectedFrame = Render(document, 40).Pixels;

        string root = TempFolder("save-reopen");
        try
        {
            string project = Path.Combine(root, "Waves18To20.comp");
            await ProjectStore.SaveAsync(document.CaptureSave().Snapshot, project);
            var reopened = await ProjectStore.LoadAsync(project);

            // Nothing about the stack is lost: same manifest, same rasters, same masks, same frame.
            ProjectValidator.Validate(reopened.Manifest);
            Assert.Equal(expectedManifest, ManifestJson.Serialize(reopened.Manifest));
            Assert.Equal(document.Snapshot.Manifest.Layers.Count, reopened.Manifest.Layers.Count);
            Assert.Contains(reopened.Manifest.Layers, layer => layer.Id == stage.HeroId);
            Assert.Equal(document.Snapshot.Images.Count, reopened.Images.Count);
            foreach (var pair in document.Snapshot.Images)
            {
                Assert.True(reopened.Images.TryGetValue(pair.Key, out var reloaded),
                    "A saved raster is missing after the .comp was reopened.");
                Assert.Equal(pair.Value.Pixels, reloaded!.Pixels);
            }
            Assert.Equal(document.Snapshot.Masks.Count, reopened.Masks.Count);
            Assert.Equal(expectedFrame, Render(reopened, 40).Pixels);

            // The reopened package and the live document are structurally the same project.
            var diff = TimelineSnapshotDiffLibrary.CompareSnapshots(
                TimelineSnapshotDiffLibrary.StructureOnlySnapshot(reopened.Manifest), document.Snapshot);
            Assert.False(diff.HasChanges);
            Assert.Equal(0, diff.TotalChanges);
            Assert.Equal(28, diff.LayerCountBefore);
            Assert.Equal(28, diff.LayerCountAfter);
            Assert.False(diff.CanvasChanged);
            Assert.False(diff.FrameRateChanged);
            Assert.False(diff.DurationChanged);
            Assert.StartsWith("Snapshot diff: no changes.", TimelineSnapshotDiffLibrary.FormatSummaryText(diff));
            Assert.Contains("No changes:", TimelineSnapshotDiffLibrary.FormatSummaryMarkdown(diff));

            // The batch queue reads that saved package and plans a render of the same timeline.
            var queue = new BatchRenderQueueService();
            queue.Enqueue(new BatchRenderJobSpec
            {
                Name = "reopened",
                ProjectPath = project,
                OutputPath = Path.Combine(root, "reopened-frames"),
                StartFrame = 0,
                EndFrame = 6,
            });
            var planned = await queue.DryRunAsync();
            Assert.True(planned.Succeeded);
            Assert.Equal(6, planned.FramesRendered);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // ---- fixtures ----

    /// <summary>
    /// One project every wave-18-to-20 engine has authored into: a cover typeset by
    /// <see cref="ThumbnailPosterLibrary"/>, three physical curves baked on its headline by
    /// <see cref="MotionCurvePresetLibrary"/>, four branding marks by <see cref="WatermarkAndBrandingLibrary"/>
    /// and a three-cue subtitle track imported by <see cref="SrtSubtitleImportExportLibrary"/>. Every call is
    /// asserted to publish exactly one history step, so the returned step count is the number of undos that
    /// take the document back to <see cref="BaseManifest"/>.
    /// </summary>
    private static StackedProject BuildWaveThreeStack()
    {
        var document = EditorDocument.Create(Width, Height);
        var background = document.Snapshot.Manifest.Layers[0];
        Assert.True(document.FillPixels(background.Id, 14, 16, 24));
        Assert.True(document.SetAnimationSettings(TimelineFrames, Fps, loop: true));
        Guid hero = AddPlate(document, "Hero Plate", 300, 190, 46, 92, 168, new PointD(Width * .5, Height * .55));

        string baseline = ManifestOf(document);
        int staged = document.HistoryStates.Count;

        // Cover typesetting: headline, kicker, accent bar and the ink outline clipped to the word.
        var cover = ThumbnailPosterLibrary.ApplyImpactBoldCover(document, "WAVE 18 TO 20", "JOINT REGRESSION", 0, 180);
        Assert.NotNull(cover);
        AssertOneStep(document, staged + 1);
        Guid headline = cover!.Layers.Single(layer => layer.Role == "headline").Id;

        // The physical camera moves, baked onto the cover's own headline as one key per frame and axis.
        Assert.True(MotionCurvePresetLibrary.ApplySpringSlideIn(document, headline, 6, 36, 0, -120),
            "The spring refused the cover's headline.");
        AssertOneStep(document, staged + 2);
        Assert.True(MotionCurvePresetLibrary.ApplyElasticPopScale(document, headline, 0, 24, .55, 1));
        AssertOneStep(document, staged + 3);
        Assert.True(MotionCurvePresetLibrary.ApplySmoothSettleRotate(document, headline, 36, 66, -3, 0));
        AssertOneStep(document, staged + 4);

        // Branding: the corner bug, the screener lattice, the handle bar and the review slate.
        Assert.NotNull(WatermarkAndBrandingLibrary.ApplyCornerChannelBug(document, "ORBIT ONE", 12, 150));
        AssertOneStep(document, staged + 5);
        Assert.NotNull(WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(document, "SCREENER", 0, 180));
        AssertOneStep(document, staged + 6);
        Assert.NotNull(WatermarkAndBrandingLibrary.ApplySocialHandleBar(document, "@orbit.one", "@youtube", 20, 170));
        AssertOneStep(document, staged + 7);
        Assert.NotNull(WatermarkAndBrandingLibrary.ApplyReviewSlateOverlay(document, "v3.0", "CHECK THE BYTES", 30, 176));
        AssertOneStep(document, staged + 8);

        // Subtitles: a three-cue SubRip file becomes three editable text layers clipped to their own frames.
        var cues = SrtSubtitleImportExportLibrary.ParseSrt(SampleSrt);
        Assert.Equal(3, cues.Count);
        var imported = SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(document, cues);
        Assert.NotNull(imported);
        AssertOneStep(document, staged + 9);
        Assert.Equal(3, imported!.LayerCount);
        Assert.Equal(Fps, imported.FramesPerSecond);

        ProjectValidator.Validate(document.Snapshot.Manifest);
        return new StackedProject(document, hero, headline, cues, imported.LayerIds, baseline, 9);
    }

    /// <summary>An opaque graded plate, the picture the cover is set over.</summary>
    private static Guid AddPlate(EditorDocument document, string name, int width, int height,
        byte red, byte green, byte blue, PointD center)
    {
        var layer = document.ImportImage(Plate(width, height, red, green, blue), name);
        layer.Transform = new LayerTransform
        {
            Origin = new PointD(center.X - width / 2.0, center.Y - height / 2.0),
            Size = new SizeD(width, height),
        };
        return layer.Id;
    }

    /// <summary>A deterministic opaque plate: every pixel fully opaque, shaded by a soft diagonal falloff.</summary>
    private static Surface Plate(int width, int height, byte red, byte green, byte blue)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            double down = height > 1 ? y / (double)(height - 1) : 0;
            for (int x = 0; x < width; x++)
            {
                double across = width > 1 ? x / (double)(width - 1) : 0;
                double shade = .55 + .45 * (1 - Math.Abs(across - .5) * 2 * down);
                int index = y * surface.Stride + x * 4;
                surface.Pixels[index] = (byte)Math.Clamp(Math.Round(red * shade), 0, 255);
                surface.Pixels[index + 1] = (byte)Math.Clamp(Math.Round(green * shade), 0, 255);
                surface.Pixels[index + 2] = (byte)Math.Clamp(Math.Round(blue * shade), 0, 255);
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }

    /// <summary>Proves one library call published exactly one history step, and that the step is named.</summary>
    private static void AssertOneStep(EditorDocument document, int expectedDepth)
    {
        Assert.Equal(expectedDepth, document.HistoryStates.Count);
        Assert.False(string.IsNullOrWhiteSpace(document.HistoryStates[^1].Operation),
            "A library published an undo step with no operation name.");
    }

    private static void AssertChange(LayerDiffEntry entry, string field, string before, string after)
    {
        var change = Assert.Single(entry.Changes,
            candidate => string.Equals(candidate.Field, field, StringComparison.Ordinal));
        Assert.Equal(before, change.Before);
        Assert.Equal(after, change.After);
    }

    /// <summary>A fresh folder next to the test assembly, which is always writable for the runner.</summary>
    private static string TempFolder(string name) =>
        Path.Combine(AppContext.BaseDirectory, "all-libraries-v3", name + "-" + Guid.NewGuid().ToString("N"));

    /// <summary>The frame an instant lands on at the project's rate, which is the resolution a cue is stored at.</summary>
    private static int FrameOf(TimeSpan time) =>
        (int)Math.Round(time.TotalSeconds * Fps, MidpointRounding.AwayFromZero);

    /// <summary>Cue text as the SubRip and WebVTT parsers read it back: runs of whitespace become one space.</summary>
    private static string FoldSpaces(string text) => string.Join(' ',
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string ManifestOf(EditorDocument document) => ManifestJson.Serialize(document.Snapshot.Manifest);

    private static LayerAnimationTrack TrackOf(EditorDocument document, Guid layerId) =>
        (document.Snapshot.Manifest.Timeline
            ?? throw new InvalidOperationException("The document should carry a timeline by now."))
        .Tracks.Single(track => track.LayerId == layerId);

    private static ProjectLayerRecord LayerOf(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Layers.Single(layer => layer.Id == layerId);

    private static Surface Render(EditorDocument document, int frame) => Render(document.Snapshot, frame);

    private static Surface Render(ProjectSnapshot snapshot, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(snapshot, frame)).Render();

    /// <summary>The project every fact starts from, plus what an assertion needs to look its layers up again.</summary>
    private sealed record StackedProject(
        EditorDocument Document,
        Guid HeroId,
        Guid HeadlineId,
        IReadOnlyList<SubtitleCue> SubtitleCues,
        IReadOnlyList<Guid> SubtitleLayerIds,
        string BaseManifest,
        int Steps);
}
