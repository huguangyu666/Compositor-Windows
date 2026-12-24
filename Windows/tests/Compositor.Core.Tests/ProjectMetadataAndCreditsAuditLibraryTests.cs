using System.Text.Json;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The production delivery sheet: a multi-layer, multi-asset project measured into a sheet — canvas,
/// timeline, layers by kind, faces, an asset ledger with a SHA-256 per asset — the deterministic digests
/// two sheets of the same project share, the readiness score an empty project and a half-covered
/// timeline earn, and the Markdown document a producer files with the delivery.
/// </summary>
public sealed class ProjectMetadataAndCreditsAuditLibraryTests
{
    private static readonly Guid DocumentId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid BackgroundId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid TitleId = Guid.Parse("33333333-3333-4333-8333-333333333333");
    private static readonly Guid ShapeId = Guid.Parse("44444444-4444-4444-8444-444444444444");
    private static readonly Guid FolderId = Guid.Parse("55555555-5555-4555-8555-555555555555");
    private static readonly Guid GradeId = Guid.Parse("66666666-6666-4666-8666-666666666666");
    private static readonly Guid SceneId = Guid.Parse("77777777-7777-4777-8777-777777777777");
    private static readonly Guid OverlayId = Guid.Parse("88888888-8888-4888-8888-888888888888");
    private static readonly Guid MediaAssetId = Guid.Parse("99999999-9999-4999-8999-999999999999");
    private static readonly Guid BrokenId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid OrphanId = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");

    // ---- fixtures ----

    /// <summary>A surface filled with one byte value, so two builds of the same fixture hash the same.</summary>
    private static Surface Filled(int width, int height, byte value = 0x40)
    {
        var surface = new Surface(width, height);
        Array.Fill(surface.Pixels, value);
        return surface;
    }

    private static MaskSurface FilledMask(int width, int height, byte value = 0x80)
    {
        var mask = new MaskSurface(width, height);
        Array.Fill(mask.Pixels, value);
        return mask;
    }

    private static ProjectLayerRecord Layer(Guid id, string name, bool visible = true, Guid? parent = null) => new()
    {
        Id = id,
        Name = name,
        IsVisible = visible,
        ParentId = parent,
        Transform = new LayerTransform(),
    };

    /// <summary>A seven-layer project of every kind: raster, type, shape, folder, adjustment, web scene, and one hidden overlay.</summary>
    private static ProjectManifest ProductionManifest()
    {
        var background = Layer(BackgroundId, "Background");
        background.ImageFile = ProjectValidator.Uuid(BackgroundId) + ".png";
        background.MaskFile = ProjectValidator.Uuid(BackgroundId) + ".mask.png";
        background.MaskEnabled = true;

        var title = Layer(TitleId, "Title");
        title.ImageFile = ProjectValidator.Uuid(TitleId) + ".png";
        title.Text = new LayerTextStyle
        {
            Content = "TITLE",
            FontName = "Inter",
            FontSize = 48,
            FontRuns =
            [
                new LayerTextFontRun { Location = 0, Length = 3, FontName = "Inter" },
                new LayerTextFontRun { Location = 3, Length = 2, FontName = "Georgia" },
            ],
        };

        var shape = Layer(ShapeId, "Badge");
        shape.ImageFile = ProjectValidator.Uuid(ShapeId) + ".png";
        shape.Shape = JsonSerializer.SerializeToElement(new { kind = "rectangle", cornerRadius = 12 });

        var folder = Layer(FolderId, "Folder");
        folder.IsGroup = true;

        var grade = Layer(GradeId, "Grade");
        grade.Adjustment = new LayerAdjustment { Kind = AdjustmentKind.HueSaturation };

        var scene = Layer(SceneId, "Lower third");
        scene.ImageFile = ProjectValidator.Uuid(SceneId) + ".png";
        scene.WebScene = new WebSceneSource { Html = "<html><body>LIVE</body></html>", Width = 320, Height = 180 };

        var overlay = Layer(OverlayId, "Overlay", visible: false);
        overlay.ImageFile = ProjectValidator.Uuid(OverlayId) + ".png";

        var titleKeys = new LayerAnimationTrack
        {
            LayerId = TitleId,
            InFrame = 12,
            OutFrame = 60,
            PositionX = [new AnimationKeyframe { Frame = 12, Value = 0 }, new AnimationKeyframe { Frame = 60, Value = 320 }],
        };
        var gradeKeys = new LayerAnimationTrack
        {
            LayerId = GradeId,
            InFrame = 0,
            OutFrame = 120,
            Opacity = [new AnimationKeyframe { Frame = 0, Value = 1 }],
        };
        var backgroundClip = new LayerAnimationTrack
        {
            LayerId = BackgroundId,
            InFrame = 0,
            OutFrame = 120,
            Media = new MediaClip { AssetId = MediaAssetId },
        };

        return new ProjectManifest
        {
            DocumentId = DocumentId,
            Version = ProjectManifest.CurrentVersion,
            ColorSpace = "sRGB",
            Resolution = 150,
            Width = 1920,
            Height = 1080,
            ActiveLayerId = TitleId,
            Layers = [background, title, shape, folder, grade, scene, overlay],
            Timeline = new ProjectTimeline
            {
                DurationFrames = 120,
                FramesPerSecond = 24,
                Loop = true,
                Tracks = [backgroundClip, titleKeys, gradeKeys],
            },
            Media =
            [
                new ProjectMediaAsset
                {
                    Id = MediaAssetId,
                    Name = "Establishing",
                    Extension = ".mp4",
                    DurationTicks = 5 * TimeSpan.TicksPerSecond,
                    Width = 1920,
                    Height = 1080,
                    HasVideo = true,
                    HasAudio = true,
                    FrameRateNumerator = 24,
                    FrameRateDenominator = 1,
                },
            ],
        };
    }

    private static ProjectSnapshot ProductionSnapshot(ProjectManifest? manifest = null) => new()
    {
        Manifest = manifest ?? ProductionManifest(),
        Images = new Dictionary<Guid, Surface>
        {
            [BackgroundId] = Filled(64, 36, 0x40),
            [TitleId] = Filled(32, 18, 0x80),
            [ShapeId] = Filled(16, 9, 0x20),
            [SceneId] = Filled(24, 12, 0x10),
            [OverlayId] = Filled(8, 8, 0x08),
        },
        Masks = new Dictionary<Guid, MaskSurface> { [BackgroundId] = FilledMask(64, 36) },
        MediaFiles = new Dictionary<Guid, string> { [MediaAssetId] = "/projects/sheet/media/establishing.mp4" },
    };

    private static ProjectSnapshot EmptySnapshot() => new()
    {
        Manifest = new ProjectManifest
        {
            DocumentId = Guid.NewGuid(),
            Version = ProjectManifest.CurrentVersion,
            ColorSpace = "sRGB",
            Width = 640,
            Height = 480,
            Layers = [],
        },
        Images = new Dictionary<Guid, Surface>(),
        Masks = new Dictionary<Guid, MaskSurface>(),
    };

    private static ProjectProductionSheet Sheet(ProjectSnapshot snapshot, string? name = null) =>
        ProjectMetadataAndCreditsAuditLibrary.BuildProductionSheet(snapshot, name);

    private static ProjectLayerKindCount Kind(ProjectProductionSheet sheet, ProjectLayerKind kind) =>
        sheet.LayerKinds.Single(row => row.Kind == kind);

    private static AssetManifestEntry Asset(ProjectProductionSheet sheet, string layer, ProjectAssetKind kind) =>
        sheet.Assets.Single(entry => entry.LayerName == layer && entry.Kind == kind);

    // ---- the sheet ----

    [Fact]
    public void TheSheetMeasuresTheCanvasAndTheTimeline()
    {
        var sheet = Sheet(ProductionSnapshot(), "Delivery Test");

        Assert.Equal("Delivery Test", sheet.ProjectName);
        Assert.Equal(DocumentId, sheet.DocumentId);
        Assert.Equal(ProjectManifest.CurrentVersion, sheet.FormatVersion);
        Assert.Equal("sRGB", sheet.ColorSpace);
        Assert.Equal(150.0, sheet.ResolutionDpi);
        Assert.Equal(1920, sheet.Width);
        Assert.Equal(1080, sheet.Height);
        Assert.Equal(1920L * 1080, sheet.CanvasPixels);
        Assert.Equal("16:9", sheet.AspectRatio);
        Assert.Equal(2.07, sheet.Megapixels);

        Assert.True(sheet.HasTimeline);
        Assert.Equal(24, sheet.FramesPerSecond);
        Assert.Equal(120, sheet.DurationFrames);
        Assert.Equal(5.0, sheet.DurationSeconds);
        Assert.True(sheet.Loop);
        Assert.Equal(3, sheet.TrackCount);
        Assert.Equal(3, sheet.KeyframeCount);
        Assert.Equal(120, sheet.CoveredFrames);
        Assert.Equal(1.0, sheet.TimelineCoverage);
        Assert.Equal(100, sheet.CoveragePercent);
        Assert.Equal(0, sheet.UncoveredFrames);
        Assert.False(sheet.IsEmpty);
    }

    [Fact]
    public void TheSheetCountsEveryLayerKindAndTheHiddenOnes()
    {
        var sheet = Sheet(ProductionSnapshot(), "Delivery Test");

        Assert.Equal(7, sheet.LayerCount);
        Assert.Equal(6, sheet.VisibleLayerCount);
        Assert.Equal(1, sheet.HiddenLayerCount);
        Assert.Equal(Enum.GetValues<ProjectLayerKind>().Length, sheet.LayerKinds.Count);

        Assert.Equal(2, Kind(sheet, ProjectLayerKind.Raster).Count);
        Assert.Equal(1, Kind(sheet, ProjectLayerKind.Raster).VisibleCount);
        Assert.Equal(1, Kind(sheet, ProjectLayerKind.Text).Count);
        Assert.Equal(1, Kind(sheet, ProjectLayerKind.Text).VisibleCount);
        Assert.Equal(1, Kind(sheet, ProjectLayerKind.Shape).Count);
        Assert.Equal(1, Kind(sheet, ProjectLayerKind.Group).Count);
        Assert.Equal(1, Kind(sheet, ProjectLayerKind.Adjustment).Count);
        Assert.Equal(1, Kind(sheet, ProjectLayerKind.WebScene).Count);
        Assert.Equal(1, Kind(sheet, ProjectLayerKind.Raster).HiddenCount);
        Assert.Equal("Web scene", Kind(sheet, ProjectLayerKind.WebScene).KindName);
    }

    [Fact]
    public void TheSheetListsEachFaceOnce()
    {
        var sheet = Sheet(ProductionSnapshot(), "Delivery Test");

        Assert.Equal(new[] { "Georgia", "Inter" }, sheet.Fonts.Select(font => font.FontName));
        Assert.All(sheet.Fonts, font => Assert.Equal(1, font.LayerCount));
    }

    [Fact]
    public void TheSheetListsEveryAssetWithItsDimensionsBytesAndDigest()
    {
        var sheet = Sheet(ProductionSnapshot(), "Delivery Test");

        Assert.Equal(6, sheet.Assets.Count);
        Assert.Equal(5, sheet.ImageAssetCount);
        Assert.Equal(1, sheet.MaskAssetCount);
        Assert.Equal(0, sheet.OrphanAssetCount);
        Assert.Equal(0, sheet.MissingAssetCount);
        Assert.Equal(64L * 36 * 4 + 64 * 36 + 32 * 18 * 4 + 16 * 9 * 4 + 24 * 12 * 4 + 8 * 8 * 4, sheet.AssetByteCount);

        var image = sheet.Assets[0];
        Assert.Equal(ProjectAssetKind.Image, image.Kind);
        Assert.Equal(BackgroundId, image.OwnerLayerId);
        Assert.Equal("Background", image.LayerName);
        Assert.Equal(64, image.Width);
        Assert.Equal(36, image.Height);
        Assert.Equal(64L * 36 * 4, image.ByteCount);
        Assert.True(image.IsReferenced);
        Assert.Equal("Image", image.KindName);

        var mask = sheet.Assets[1];
        Assert.Equal(ProjectAssetKind.Mask, mask.Kind);
        Assert.Equal(64L * 36, mask.ByteCount);
        Assert.Equal("Mask", mask.KindName);

        Assert.All(sheet.Assets, entry =>
        {
            Assert.Equal(64, entry.Sha256.Length);
            Assert.Equal(entry.Sha256[..16], entry.Sha256Prefix);
            Assert.All(entry.Sha256, character => Assert.True(char.IsAsciiHexDigitUpper(character)));
        });
        Assert.Equal(64, sheet.AssetLedgerDigest.Length);
        Assert.All(sheet.AssetLedgerDigest, character => Assert.True(char.IsAsciiHexDigitUpper(character)));
    }

    [Fact]
    public void TheSheetListsTheMediaSourcesAndWhetherThePackageHoldsThem()
    {
        var sheet = Sheet(ProductionSnapshot(), "Delivery Test");

        var media = Assert.Single(sheet.Media);
        Assert.Equal("Establishing", media.Name);
        Assert.Equal(".mp4", media.Extension);
        Assert.Equal("video + audio", media.StreamSummary);
        Assert.Equal(1920, media.Width);
        Assert.Equal(1080, media.Height);
        Assert.Equal(5.0, media.DurationSeconds);
        Assert.Equal(1, media.ClipCount);
        Assert.True(media.IsResolved);
        Assert.Equal(0, sheet.UnresolvedMediaCount);
    }

    [Fact]
    public void APackageWithNothingToFixScoresFullMarks()
    {
        var sheet = Sheet(ProductionSnapshot(), "Delivery Test");

        Assert.Equal(ProjectMetadataAndCreditsAuditLibrary.MaximumReadinessScore, sheet.ReadinessScore);
        Assert.Equal(ProjectDeliveryReadiness.Ready, sheet.Readiness);
        Assert.Equal("Ready", sheet.ReadinessName);
        var note = Assert.Single(sheet.Notes);
        Assert.Contains("No delivery blockers", note);
    }

    // ---- assets that are missing or held for nothing ----

    [Fact]
    public void ARasterNoLayerNamesIsReportedAsUnreferencedAndARasterNoPackageHoldsAsMissing()
    {
        var manifest = ProductionManifest();
        var broken = Layer(BrokenId, "Broken");
        broken.ImageFile = ProjectValidator.Uuid(BrokenId) + ".png";
        manifest.Layers.Add(broken);

        var snapshot = ProductionSnapshot(manifest);
        var images = new Dictionary<Guid, Surface>(snapshot.Images) { [OrphanId] = Filled(4, 4, 0x11) };
        snapshot = new ProjectSnapshot
        {
            Manifest = snapshot.Manifest,
            Images = images,
            Masks = snapshot.Masks,
            MediaFiles = snapshot.MediaFiles,
        };

        var sheet = Sheet(snapshot, "Delivery Test");

        Assert.Equal(7, sheet.Assets.Count);
        Assert.Equal(1, sheet.OrphanAssetCount);
        Assert.Equal(1, sheet.MissingAssetCount);
        Assert.Equal(8, sheet.LayerCount);
        Assert.Equal(7, sheet.VisibleLayerCount);

        var orphan = sheet.Assets.Single(entry => !entry.IsReferenced);
        Assert.Equal(OrphanId, orphan.OwnerLayerId);
        Assert.Equal("Image", orphan.KindName);
        Assert.Equal(4L * 4 * 4, orphan.ByteCount);

        var missing = Assert.Single(sheet.MissingAssets);
        Assert.Equal(BrokenId, missing.LayerId);
        Assert.Equal("Broken", missing.LayerName);
        Assert.Equal(ProjectAssetKind.Image, missing.Kind);
        Assert.Equal(ProjectValidator.Uuid(BrokenId) + ".png", missing.FileName);

        // One missing raster costs 20 and one unreferenced asset costs 2, which lands in the review band.
        Assert.Equal(78, sheet.ReadinessScore);
        Assert.Equal(ProjectDeliveryReadiness.NeedsReview, sheet.Readiness);
        Assert.Equal(2, sheet.Notes.Count);
        Assert.Contains("1 raster asset named by the manifest is absent from the package.", sheet.Notes[0]);
        Assert.Contains("1 raster asset held by the package is referenced by no layer.", sheet.Notes[1]);
    }

    // ---- digests ----

    [Fact]
    public void TwoSheetsOfOneProjectShareEveryDigestAndAPixelChangeBreaksOnlyThatAsset()
    {
        var snapshot = ProductionSnapshot();
        var first = Sheet(snapshot, "Delivery Test");
        var second = Sheet(snapshot, "Delivery Test");

        Assert.Equal(first.Assets.Select(entry => entry.Sha256), second.Assets.Select(entry => entry.Sha256));
        Assert.Equal(first.AssetLedgerDigest, second.AssetLedgerDigest);

        snapshot.Images[TitleId].Pixels[0] = 0xFF;
        var changed = Sheet(snapshot, "Delivery Test");

        Assert.Equal(Asset(first, "Background", ProjectAssetKind.Image).Sha256,
            Asset(changed, "Background", ProjectAssetKind.Image).Sha256);
        Assert.NotEqual(Asset(first, "Title", ProjectAssetKind.Image).Sha256,
            Asset(changed, "Title", ProjectAssetKind.Image).Sha256);
        Assert.NotEqual(first.AssetLedgerDigest, changed.AssetLedgerDigest);
    }

    [Fact]
    public void TheDigestOfAMaskFollowsItsCoverage()
    {
        var snapshot = ProductionSnapshot();
        var first = Sheet(snapshot, "Delivery Test");

        snapshot.Masks[BackgroundId].Pixels[0] = 0x01;
        var changed = Sheet(snapshot, "Delivery Test");

        Assert.NotEqual(Asset(first, "Background", ProjectAssetKind.Mask).Sha256,
            Asset(changed, "Background", ProjectAssetKind.Mask).Sha256);
        Assert.Equal(Asset(first, "Background", ProjectAssetKind.Image).Sha256,
            Asset(changed, "Background", ProjectAssetKind.Image).Sha256);
    }

    // ---- empty, still and hidden projects ----

    [Fact]
    public void AnEmptyProjectScoresZeroAndSaysWhy()
    {
        var sheet = Sheet(EmptySnapshot(), "Empty");

        Assert.True(sheet.IsEmpty);
        Assert.Equal(0, sheet.LayerCount);
        Assert.Equal(0, sheet.VisibleLayerCount);
        Assert.Empty(sheet.Assets);
        Assert.Empty(sheet.MissingAssets);
        Assert.Empty(sheet.Fonts);
        Assert.Empty(sheet.Media);
        Assert.All(sheet.LayerKinds, row => Assert.Equal(0, row.Count));
        Assert.Equal(0L, sheet.AssetByteCount);
        Assert.Equal(64, sheet.AssetLedgerDigest.Length);
        Assert.False(sheet.HasTimeline);
        Assert.Equal(0, sheet.DurationFrames);
        Assert.Equal(0.0, sheet.DurationSeconds);
        Assert.Equal(0.0, sheet.TimelineCoverage);
        Assert.Equal(0, sheet.ReadinessScore);
        Assert.Equal(ProjectDeliveryReadiness.NotReady, sheet.Readiness);
        Assert.Equal("The project has no layers, so a delivery would contain nothing.", Assert.Single(sheet.Notes));
    }

    [Fact]
    public void AStillProjectNeedsNoTimelineAndIsFullyCovered()
    {
        var id = Guid.NewGuid();
        var layer = Layer(id, "Still");
        layer.ImageFile = ProjectValidator.Uuid(id) + ".png";
        var snapshot = new ProjectSnapshot
        {
            Manifest = new ProjectManifest
            {
                DocumentId = Guid.NewGuid(),
                Width = 800,
                Height = 600,
                Layers = [layer],
            },
            Images = new Dictionary<Guid, Surface> { [id] = Filled(20, 15) },
            Masks = new Dictionary<Guid, MaskSurface>(),
        };

        var sheet = Sheet(snapshot, "Still");

        Assert.False(sheet.HasTimeline);
        Assert.Equal(0, sheet.FramesPerSecond);
        Assert.Equal(0, sheet.TrackCount);
        Assert.Equal(0, sheet.KeyframeCount);
        Assert.Equal("4:3", sheet.AspectRatio);
        Assert.Equal(0, sheet.CoveredFrames);
        Assert.Equal(1.0, sheet.TimelineCoverage);
        Assert.Equal(ProjectMetadataAndCreditsAuditLibrary.MaximumReadinessScore, sheet.ReadinessScore);
    }

    [Fact]
    public void ALayerInsideAHiddenFolderDoesNotShow()
    {
        var folder = Layer(FolderId, "Folder", visible: false);
        folder.IsGroup = true;
        var childId = Guid.NewGuid();
        var child = Layer(childId, "Child", parent: FolderId);
        child.ImageFile = ProjectValidator.Uuid(childId) + ".png";
        var snapshot = new ProjectSnapshot
        {
            Manifest = new ProjectManifest
            {
                DocumentId = Guid.NewGuid(),
                Width = 320,
                Height = 240,
                Layers = [folder, child],
            },
            Images = new Dictionary<Guid, Surface> { [childId] = Filled(10, 10) },
            Masks = new Dictionary<Guid, MaskSurface>(),
        };

        var sheet = Sheet(snapshot, "Hidden folder");

        Assert.Equal(2, sheet.LayerCount);
        Assert.Equal(0, sheet.VisibleLayerCount);
        Assert.Equal(2, sheet.HiddenLayerCount);
        Assert.Equal(1, Kind(sheet, ProjectLayerKind.Raster).HiddenCount);
        Assert.Equal(0.0, sheet.TimelineCoverage);
        Assert.Equal(50, sheet.ReadinessScore);
        Assert.Equal(ProjectDeliveryReadiness.NotReady, sheet.Readiness);
        Assert.Contains("Every layer is hidden, so a delivery would render the empty canvas.", sheet.Notes);
    }

    [Fact]
    public void ATimelineCoveredForAQuarterOfItsFramesLosesCoveragePoints()
    {
        var id = Guid.NewGuid();
        var layer = Layer(id, "Clip");
        layer.ImageFile = ProjectValidator.Uuid(id) + ".png";
        var snapshot = new ProjectSnapshot
        {
            Manifest = new ProjectManifest
            {
                DocumentId = Guid.NewGuid(),
                Width = 640,
                Height = 360,
                Layers = [layer],
                Timeline = new ProjectTimeline
                {
                    DurationFrames = 120,
                    FramesPerSecond = 24,
                    Tracks = [new LayerAnimationTrack { LayerId = id, InFrame = 0, OutFrame = 30 }],
                },
            },
            Images = new Dictionary<Guid, Surface> { [id] = Filled(8, 8) },
            Masks = new Dictionary<Guid, MaskSurface>(),
        };

        var sheet = Sheet(snapshot, "Coverage");

        Assert.Equal(30, sheet.CoveredFrames);
        Assert.Equal(0.25, sheet.TimelineCoverage);
        Assert.Equal(25, sheet.CoveragePercent);
        Assert.Equal(90, sheet.UncoveredFrames);
        Assert.Equal(85, sheet.ReadinessScore);
        Assert.Equal(ProjectDeliveryReadiness.NeedsReview, sheet.Readiness);
        Assert.Contains("The timeline is covered for 25% of its 120 frames; 90 frames show nothing.", sheet.Notes);
    }

    // ---- markdown ----

    [Fact]
    public void TheMarkdownDocumentDescribesEverySection()
    {
        var sheet = Sheet(ProductionSnapshot(), "Delivery Test");
        string markdown = ProjectMetadataAndCreditsAuditLibrary.FormatProductionSheetMarkdown(sheet);

        Assert.StartsWith("# Production delivery sheet — Delivery Test", markdown);
        Assert.Contains($"**Document** `{ProjectValidator.Uuid(DocumentId)}` · **Format** v"
            + $"{ProjectManifest.CurrentVersion} · **Color space** sRGB · **Resolution** 150 DPI", markdown);

        Assert.Contains("## Canvas and timeline", markdown);
        Assert.Contains("| Canvas | 1,920 × 1,080 px (2.07 MP) |", markdown);
        Assert.Contains("| Aspect ratio | 16:9 |", markdown);
        Assert.Contains("| Frame rate | 24 fps |", markdown);
        Assert.Contains("| Duration | 120 frames (5 s) |", markdown);
        Assert.Contains("| Playback | loops |", markdown);
        Assert.Contains("| Animation | 3 tracks, 3 keyframes |", markdown);

        Assert.Contains("## Layers", markdown);
        Assert.Contains("- 7 layers: 6 visible, 1 hidden", markdown);
        Assert.Contains("| Raster | 2 | 1 | 1 |", markdown);
        Assert.Contains("| Text | 1 | 1 | 0 |", markdown);
        Assert.Contains("| **Total** | **7** | **6** | **1** |", markdown);

        Assert.Contains("## Fonts", markdown);
        Assert.Contains("| Georgia | 1 |", markdown);
        Assert.Contains("| Inter | 1 |", markdown);

        Assert.Contains("## Assets", markdown);
        Assert.Contains("- 6 assets (5 images, 1 mask), 15,808 bytes decoded (15.4 KB)", markdown);
        Assert.Contains("- 0 unreferenced, 0 missing", markdown);
        Assert.Contains($"- Ledger SHA-256 `{sheet.AssetLedgerDigest}`", markdown);
        Assert.Contains("| # | Kind | Layer | File | Dimensions | Bytes | SHA-256 |", markdown);
        Assert.Contains($"| 1 | Image | Background | {ProjectValidator.Uuid(BackgroundId)}.png | 64 × 36 | 9,216 | "
            + $"`{sheet.Assets[0].Sha256Prefix}` |", markdown);

        Assert.Contains("## Media sources", markdown);
        Assert.Contains("| Establishing.mp4 | video + audio | 5 s | 1,920 × 1,080 | 1 | resolved |", markdown);

        Assert.Contains("## Timeline coverage", markdown);
        Assert.Contains("- 120 of 120 frames covered (100%)", markdown);
        Assert.Contains("- 0 frames show nothing", markdown);

        Assert.Contains("## Delivery readiness", markdown);
        Assert.Contains("**Readiness: 100 / 100 — Ready**", markdown);
        Assert.Contains("The project is ready to deliver.", markdown);
        Assert.Contains("- No delivery blockers", markdown);
        Assert.EndsWith(Environment.NewLine, markdown);
    }

    [Fact]
    public void TheMarkdownDocumentOfAnEmptyProjectSaysWhatIsMissing()
    {
        var sheet = Sheet(EmptySnapshot(), "Empty");
        string markdown = ProjectMetadataAndCreditsAuditLibrary.FormatProductionSheetMarkdown(sheet);

        Assert.StartsWith("# Production delivery sheet — Empty", markdown);
        Assert.Contains("| Timeline | None; the project is a single still frame |", markdown);
        Assert.Contains("_No type layers, so the project uses no fonts._", markdown);
        Assert.Contains("_The package holds no raster assets._", markdown);
        Assert.Contains("- No timeline: the document is a single still image, so it has no uncovered frames.", markdown);
        Assert.Contains("**Readiness: 0 / 100 — Not ready**", markdown);
        Assert.Contains("The project is not deliverable as it stands.", markdown);
        Assert.Contains("- The project has no layers, so a delivery would contain nothing.", markdown);
        Assert.DoesNotContain("| # | Kind | Layer | File |", markdown);
        Assert.DoesNotContain("## Media sources", markdown);
    }

    [Fact]
    public void TheMarkdownDocumentReportsMissingAndUnreferencedAssets()
    {
        var manifest = ProductionManifest();
        var broken = Layer(BrokenId, "Broken | plate");
        broken.ImageFile = ProjectValidator.Uuid(BrokenId) + ".png";
        manifest.Layers.Add(broken);

        var snapshot = ProductionSnapshot(manifest);
        var images = new Dictionary<Guid, Surface>(snapshot.Images) { [OrphanId] = Filled(4, 4, 0x11) };
        snapshot = new ProjectSnapshot
        {
            Manifest = snapshot.Manifest,
            Images = images,
            Masks = snapshot.Masks,
            MediaFiles = snapshot.MediaFiles,
        };

        string markdown = ProjectMetadataAndCreditsAuditLibrary.FormatProductionSheetMarkdown(Sheet(snapshot, "Ledger"));

        Assert.Contains("### Missing assets", markdown);
        Assert.Contains($"| Image | Broken \\| plate | {ProjectValidator.Uuid(BrokenId)}.png |", markdown);
        Assert.Contains("| 7 | Image | (no layer) | (unreferenced) | 4 × 4 | 64 |", markdown);
        Assert.Contains("- 1 raster asset named by the manifest is absent from the package.", markdown);
        Assert.Contains("- 1 raster asset held by the package is referenced by no layer.", markdown);
        Assert.Contains("**Readiness: 78 / 100 — Needs review**", markdown);
    }
}
