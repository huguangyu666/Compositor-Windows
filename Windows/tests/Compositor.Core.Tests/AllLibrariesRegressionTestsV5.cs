using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The whole-library integration regression for waves 24 and 25: one file stacks the four engines those
/// waves landed — <see cref="LayerProxyAndDownscaleLibrary"/>,
/// <see cref="MaskFeatherAndMorphologyLibrary"/>, <see cref="SubtitleStylePresetLibrary"/> and
/// <see cref="ProjectMetadataAndCreditsAuditLibrary"/> — on one 1920 x 1080 delivery and proves that the
/// composed project still satisfies <see cref="ProjectValidator.Validate"/> after every step, that the proxy
/// pass halves the two oversized plates and leaves the composited picture where it was, that the alpha
/// refinement cuts the half-covered rim off the cut-out sitting on those proxies, that the subtitle batch
/// reskins every line of type in one step and that a second skin replaces the first, that the production
/// sheet measures the finished stack into one deterministic ledger, and that Undo and Redo walk the whole
/// train back to the first frame and forward again byte for byte.
/// <para>
/// Every engine here already has its own unit suite; what this file measures is only what a single library
/// cannot show. The two plates the proxy pass shrinks are the plates the cut-out composites over and the
/// plates the delivery sheet fingerprints at their proxy size; the type the skin rewrites is the type whose
/// face the sheet credits, once per line; and the adjustment above the plates holds no raster of its own, so
/// the ledger has to count its layer without inventing an asset for it. That is the contract of a release
/// train: four independent tools, one legal manifest, one undo stack, one set of pixels.
/// </para>
/// </summary>
public sealed class AllLibrariesRegressionTestsV5
{
    // ---- the delivery every fact composes on ----

    private const int Width = 1920;
    private const int Height = 1080;
    private const int Fps = 30;

    /// <summary>Sixteen seconds at 30 fps: a real delivery length with edges that are arithmetic.</summary>
    private const int TimelineFrames = 480;

    // ---- the two oversized plates the proxy pass has to catch ----

    private const int WideWidth = 2048;
    private const int WideHeight = 1152;
    private const int PortraitWidth = 1152;
    private const int PortraitHeight = 2048;

    /// <summary>Decoded pixels of one oversized plate, in either orientation.</summary>
    private const long PlatePixels = 2048L * 1152;

    /// <summary>Decoded pixels the same plate holds after a half-scale proxy.</summary>
    private const long ProxyPlatePixels = 1024L * 576;

    // ---- the cut-out the mask engine refines ----

    private const int CutOutWidth = 480;
    private const int CutOutHeight = 270;
    private const int CutOutInset = 6;

    /// <summary>Width of the half-covered rim around the subject, the white fringe a matte selector leaves.</summary>
    private const int CutOutFringe = 2;
    private const byte FringeCoverage = 120;
    private const int ErodeRadius = 3;

    // ---- the subtitle skin and the delivery document ----

    private const string PresetId = "tiktok-pop";
    private const string PresetFace = "Impact";
    private const string DeliveryName = "Waves 24 to 25";

    private static readonly (byte Red, byte Green, byte Blue) Backdrop = (16, 18, 24);
    private static readonly (byte Red, byte Green, byte Blue) WideColor = (30, 92, 118);
    private static readonly (byte Red, byte Green, byte Blue) PortraitColor = (152, 96, 58);
    private static readonly (byte Red, byte Green, byte Blue) SubjectColor = (226, 210, 190);

    // ---- the proxy pass ----

    [Fact]
    public void TheProxyPassHalvesBothOversizedPlatesAndLeavesTheFrameAlone()
    {
        var staged = BuildDelivery();
        var document = staged.Document;
        int depth = staged.Steps;
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The measurement names both plates, in drawing order, without rewriting a byte: the audit is the
        // pass a proxy is allowed to make before anything is touched.
        var audit = LayerProxyAndDownscaleLibrary.AuditLayers(document.Snapshot);
        Assert.Equal(LayerProxyAndDownscaleLibrary.DefaultWidthThresholdPx, audit.WidthThresholdPx);
        Assert.Equal(LayerProxyAndDownscaleLibrary.DefaultScaleFactor, audit.ScaleFactor, 9);
        Assert.Equal(2, audit.Candidates.Count);
        Assert.Equal(2, audit.EligibleCount);
        Assert.False(audit.IsClean);
        Assert.Equal(2 * PlatePixels * LayerProxyAndDownscaleLibrary.BytesPerPixel, audit.SourceBytes);
        Assert.Equal(2 * ProxyPlatePixels * LayerProxyAndDownscaleLibrary.BytesPerPixel, audit.ProxyBytes);
        Assert.Equal(2 * (PlatePixels - ProxyPlatePixels) * LayerProxyAndDownscaleLibrary.BytesPerPixel,
            audit.PotentialSavingsBytes);
        Assert.Contains(audit.Candidates, candidate => candidate.LayerId == staged.WidePlate
            && candidate.IsEligible && candidate.ProxyWidth == WideWidth / 2
            && candidate.ProxyHeight == WideHeight / 2);
        Assert.Contains(audit.Candidates, candidate => candidate.LayerId == staged.PortraitPlate
            && candidate.IsEligible && candidate.ProxyWidth == PortraitWidth / 2
            && candidate.ProxyHeight == PortraitHeight / 2);
        Assert.DoesNotContain(audit.Candidates, candidate => candidate.LayerId == staged.CutOut);
        AssertOneStep(document, depth);

        var before = Render(document, TimelineFrames / 2);

        var pass = LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers(document);
        Assert.True(pass.Applied);
        Assert.Equal(LayerProxyAndDownscaleLibrary.GenerateProxiesOperation, pass.Operation);
        Assert.Equal(2, pass.LayerCount);
        Assert.Equal(LayerProxyAndDownscaleLibrary.DefaultWidthThresholdPx, pass.WidthThresholdPx);
        Assert.Equal(LayerProxyAndDownscaleLibrary.DefaultScaleFactor, pass.ScaleFactor, 9);
        Assert.Equal(2 * PlatePixels * LayerProxyAndDownscaleLibrary.BytesPerPixel, pass.SourceBytes);
        Assert.Equal(2 * ProxyPlatePixels * LayerProxyAndDownscaleLibrary.BytesPerPixel, pass.ProxyBytes);
        Assert.Equal(pass.SourceBytes - pass.ProxyBytes, pass.SavedBytes);
        AssertOneStep(document, depth + 1);

        // The stored rasters halved, and the box filter of a solid plate is that plate.
        Assert.Equal(WideWidth / 2, document.Snapshot.Images[staged.WidePlate].Width);
        Assert.Equal(WideHeight / 2, document.Snapshot.Images[staged.WidePlate].Height);
        Assert.Equal(PortraitWidth / 2, document.Snapshot.Images[staged.PortraitPlate].Width);
        Assert.Equal(PortraitHeight / 2, document.Snapshot.Images[staged.PortraitPlate].Height);
        Assert.Equal((WideColor.Red, WideColor.Green, WideColor.Blue, (byte)255),
            Pixel(document.Snapshot.Images[staged.WidePlate], 10, 10));
        Assert.Equal((PortraitColor.Red, PortraitColor.Green, PortraitColor.Blue, (byte)255),
            Pixel(document.Snapshot.Images[staged.PortraitPlate], 10, 10));

        // Nothing about either layer moved: the placement still covers the same canvas box, so the
        // document-pixels-per-raster-pixel ratio is what doubled instead of the picture shrinking.
        var wide = LayerOf(document, staged.WidePlate);
        Assert.Equal(new SizeD(WideWidth, WideHeight), wide.Transform.Size);
        Assert.Equal(new PointD(0, 0), wide.Transform.Origin);
        Assert.Equal(ProjectValidator.Uuid(staged.WidePlate) + ".png", wide.ImageFile);
        Assert.Equal("Wide Plate", wide.Name);
        var portrait = LayerOf(document, staged.PortraitPlate);
        Assert.Equal(new SizeD(PortraitWidth, PortraitHeight), portrait.Transform.Size);
        Assert.Equal(new PointD(1280, 200), portrait.Transform.Origin);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // Editable type is not a raster the pass may rewrite: a single-layer proxy call refuses a line even
        // though the document holds the surface the text rasterizer made.
        var refusedForType = LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, staged.FirstLine);
        Assert.False(refusedForType.Applied);
        Assert.Equal(LayerProxyReadiness.NotRaster, refusedForType.Layer.Readiness);
        Assert.Contains("editable text", refusedForType.Layer.Reason);
        AssertOneStep(document, depth + 1);

        // A second measurement of the same project has nothing left to take, and the cut-out was never a
        // candidate at all.
        var again = LayerProxyAndDownscaleLibrary.AuditLayers(document.Snapshot);
        Assert.True(again.IsClean);
        Assert.Empty(again.Candidates);
        Assert.Equal(0L, again.PotentialSavingsBytes);
        Assert.Equal(CutOutWidth, document.Snapshot.Images[staged.CutOut].Width);
        Assert.DoesNotContain(pass.Proxied, candidate => candidate.LayerId == staged.CutOut);

        // The frame the delivered stack composites is the frame it composited before the pass at every
        // point the shrunken plates cover: a proxy trades resolution for speed, never framing.
        var after = Render(document, TimelineFrames / 2);
        Assert.Equal(before.Width, after.Width);
        Assert.Equal(before.Height, after.Height);
        Assert.Equal(Pixel(before, 300, 300), Pixel(after, 300, 300));
        Assert.Equal(Pixel(before, 1000, 500), Pixel(after, 1000, 500));
        Assert.Equal(Pixel(before, 1700, 900), Pixel(after, 1700, 900));
        Assert.Equal((byte)255, Pixel(after, 300, 300).Alpha);
        Assert.Equal((byte)255, Pixel(after, 1700, 900).Alpha);

        // One Undo puts both full-resolution plates back; one Redo cuts them again.
        Assert.True(document.Undo());
        Assert.Equal(WideWidth, document.Snapshot.Images[staged.WidePlate].Width);
        Assert.Equal(WideHeight, document.Snapshot.Images[staged.WidePlate].Height);
        Assert.Equal(PortraitHeight, document.Snapshot.Images[staged.PortraitPlate].Height);
        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.True(document.Redo());
        Assert.Equal(WideWidth / 2, document.Snapshot.Images[staged.WidePlate].Width);
        Assert.Equal(PortraitHeight / 2, document.Snapshot.Images[staged.PortraitPlate].Height);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- the cut-out on top of the proxies ----

    [Fact]
    public void TheAlphaRefinementCutsTheCutOutsRimOffTheProxiedProject()
    {
        var staged = BuildDelivery();
        var document = staged.Document;
        int depth = staged.Steps;

        Assert.True(LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers(document).Applied);
        AssertOneStep(document, ++depth);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var plate = document.Snapshot.Images[staged.CutOut];
        int middle = CutOutHeight / 2;
        Assert.Equal(CutOutWidth, plate.Width);
        Assert.Equal(CutOutHeight, plate.Height);
        Assert.Equal((int)FringeCoverage, AlphaOf(plate, CutOutInset - 1, middle));
        var lineBefore = document.Snapshot.Images[staged.FirstLine];

        var refined = MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(
            document, staged.CutOut, "erode", ErodeRadius);

        Assert.NotNull(refined);
        Assert.True(refined!.Changed);
        Assert.Equal(staged.CutOut, refined.LayerId);
        Assert.Equal(AlphaMorphologyOperation.Erode, refined.Operation);
        Assert.Equal("erode", MaskFeatherAndMorphologyLibrary.Name(refined.Operation));
        Assert.Equal(ErodeRadius, refined.RadiusPx);
        Assert.Equal(CutOutWidth, refined.Width);
        Assert.Equal(CutOutHeight, refined.Height);
        Assert.Equal(CutOutWidth * CutOutHeight, refined.Stats.TotalPixels);
        Assert.Equal(CutOutWidth * CutOutHeight - refined.Stats.OpaquePixels - refined.Stats.PartialPixels,
            refined.Stats.TransparentPixels);
        Assert.True(refined.Stats.PartialPixels > 0, "The band the erosion did not reach keeps a partial edge.");
        Assert.True(refined.Stats.ChangedPixels > 0);
        AssertOneStep(document, ++depth);

        // The erosion ate the rim exactly: the outermost covered band is cut to nothing, the band it could
        // not reach keeps the coverage it had, and the subject under the cut band is stored as all zeroes.
        int kept = CutOutInset + ErodeRadius;
        Assert.Equal((CutOutWidth - 2 * kept) * (CutOutHeight - 2 * kept), refined.Stats.OpaquePixels);
        var cutOut = document.Snapshot.Images[staged.CutOut];
        Assert.Equal(0, AlphaOf(cutOut, CutOutInset, middle));
        Assert.Equal((int)FringeCoverage, AlphaOf(cutOut, CutOutInset + 1, middle));
        Assert.Equal(255, AlphaOf(cutOut, kept, middle));
        int cutAt = middle * cutOut.Stride + CutOutInset * 4;
        Assert.Equal(0, cutOut.Pixels[cutAt]);
        Assert.Equal(0, cutOut.Pixels[cutAt + 1]);
        Assert.Equal(0, cutOut.Pixels[cutAt + 2]);
        Assert.Equal(0, cutOut.Pixels[cutAt + 3]);
        int keptAt = middle * cutOut.Stride + 120 * 4;
        Assert.Equal(SubjectColor.Red, cutOut.Pixels[keptAt]);
        Assert.Equal(SubjectColor.Green, cutOut.Pixels[keptAt + 1]);
        Assert.Equal(SubjectColor.Blue, cutOut.Pixels[keptAt + 2]);
        Assert.Equal((byte)255, cutOut.Pixels[keptAt + 3]);

        // Only this layer's coverage moved: the layer record, the proxies and the lines are as they were.
        var record = LayerOf(document, staged.CutOut);
        Assert.Equal(ProjectValidator.Uuid(staged.CutOut) + ".png", record.ImageFile);
        Assert.Equal("Cut-Out Subject", record.Name);
        Assert.Equal(new SizeD(CutOutWidth, CutOutHeight), record.Transform.Size);
        Assert.Equal(WideWidth / 2, document.Snapshot.Images[staged.WidePlate].Width);
        Assert.Same(lineBefore, document.Snapshot.Images[staged.FirstLine]);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // One Undo restores the rim byte for byte, and one Redo cuts it again.
        string refinedManifest = ManifestOf(document);
        Assert.True(document.Undo());
        Assert.Equal(255, AlphaOf(document.Snapshot.Images[staged.CutOut], CutOutInset, middle));
        Assert.True(document.Redo());
        Assert.Equal(refinedManifest, ManifestOf(document));
        Assert.Equal(0, AlphaOf(document.Snapshot.Images[staged.CutOut], CutOutInset, middle));
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- the subtitle skin ----

    [Fact]
    public void TheSubtitleBatchReskinsEveryLineOnTheProxiedAndRefinedStack()
    {
        var staged = BuildDelivery();
        var document = staged.Document;
        int depth = staged.Steps;

        Assert.True(LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers(document).Applied);
        AssertOneStep(document, ++depth);
        Assert.NotNull(MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(
            document, staged.CutOut, "erode", ErodeRadius));
        AssertOneStep(document, ++depth);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var preset = SubtitleStylePresetLibrary.Find(PresetId)
            ?? throw new InvalidOperationException("The skin catalogue no longer carries " + PresetId + ".");
        var skin = preset.Skin;
        Assert.Equal(PresetFace, skin.FontName);
        Assert.Null(skin.Shadow);
        Assert.NotNull(skin.Stroke);
        Assert.NotNull(skin.Glow);

        // The type size is the skin's fraction of the delivery's own height, so both long lines the
        // editor authored at 24 pixels come out of the batch at exactly the same size.
        double fontSize = Math.Clamp(Math.Round(Height * skin.SizeFraction, MidpointRounding.AwayFromZero),
            SubtitleStylePresetLibrary.MinFontSize, SubtitleStylePresetLibrary.MaxFontSize);
        Assert.Equal(76, fontSize, 9);
        var firstBefore = document.Snapshot.Images[staged.FirstLine];
        var secondBefore = document.Snapshot.Images[staged.SecondLine];
        var plateBefore = document.Snapshot.Images[staged.WidePlate];

        int restyled = SubtitleStylePresetLibrary.ApplyStyleToTextLayers(document, PresetId, null, out var ids);

        Assert.Equal(2, restyled);
        Assert.Equal(new[] { staged.FirstLine, staged.SecondLine }, ids.ToArray());
        AssertOneStep(document, ++depth);

        foreach (var id in ids)
        {
            var layer = LayerOf(document, id);
            var text = layer.Text
                ?? throw new InvalidOperationException("The batch left a line of type without its editable style.");
            Assert.Equal(PresetFace, text.FontName);
            Assert.Equal(fontSize, text.FontSize, 6);
            Assert.Equal(skin.Tracking, text.Tracking, 6);
            Assert.Equal(skin.Fill.Red, text.Red, 6);
            Assert.Equal(skin.Fill.Green, text.Green, 6);
            Assert.Equal(skin.Fill.Blue, text.Blue, 6);
            Assert.Equal(0, text.Leading, 6);
            Assert.Equal(TextAlignment.Center, text.Alignment);

            var effects = LayerEffects.Parse(layer.Effects)
                ?? throw new InvalidOperationException("The batch left a line of type without its effect record.");
            var stroke = effects.Stroke
                ?? throw new InvalidOperationException("The skin's outline was not written onto the layer.");
            var glow = effects.OuterGlow
                ?? throw new InvalidOperationException("The skin's halo was not written onto the layer.");
            Assert.Null(effects.Shadow);
            Assert.Equal(10.64, stroke.Size, 6);
            Assert.Equal(0.02, stroke.Red, 6);
            Assert.False(stroke.Inside);
            Assert.True(stroke.IsValid);
            Assert.Equal(41.8, glow.Size, 6);
            Assert.Equal(0.55, glow.Opacity, 6);
            Assert.True(glow.IsValid);
        }

        // The pixels were re-set, not merely re-described, and the plates under the type are untouched.
        Assert.NotSame(firstBefore, document.Snapshot.Images[staged.FirstLine]);
        Assert.NotSame(secondBefore, document.Snapshot.Images[staged.SecondLine]);
        Assert.Same(plateBefore, document.Snapshot.Images[staged.WidePlate]);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // Re-applying the same skin changes nothing and pushes no history: one batch, one step.
        string styled = ManifestOf(document);
        Assert.Equal(0, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(document, PresetId));
        Assert.Equal(styled, ManifestOf(document));
        AssertOneStep(document, depth);

        // A different skin replaces the first one on the same lines, and two Undos walk the batch back.
        Assert.Equal(2, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(document, "netflix-crisp"));
        AssertOneStep(document, ++depth);
        var switched = LayerEffects.Parse(LayerOf(document, staged.FirstLine).Effects);
        Assert.Null(switched?.Stroke);
        Assert.Null(switched?.OuterGlow);
        Assert.NotNull(switched?.Shadow);
        Assert.Equal("Segoe UI", LayerOf(document, staged.FirstLine).Text!.FontName);

        Assert.True(document.Undo());
        Assert.Equal(PresetFace, LayerOf(document, staged.FirstLine).Text!.FontName);
        Assert.True(document.Undo());
        Assert.Equal("Segoe UI", LayerOf(document, staged.FirstLine).Text!.FontName);
        Assert.Equal(24, LayerOf(document, staged.FirstLine).Text!.FontSize, 6);
        Assert.Null(LayerOf(document, staged.FirstLine).Effects);
        Assert.Equal(depth - 2, document.HistoryStates.Count);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- the production delivery sheet ----

    [Fact]
    public void TheProductionSheetMeasuresTheFinishedStackIntoOneDeterministicLedger()
    {
        var staged = BuildDelivery();
        var document = staged.Document;
        int depth = ApplyBothWaves(document, staged, staged.Steps);
        ProjectValidator.Validate(document.Snapshot.Manifest);
        string finishedManifest = ManifestOf(document);
        var finishedPixels = CapturePixels(document);
        var manifest = document.Snapshot.Manifest;

        var sheet = ProjectMetadataAndCreditsAuditLibrary.BuildProductionSheet(document.Snapshot, DeliveryName);

        Assert.Equal(DeliveryName, sheet.ProjectName);
        Assert.Equal(manifest.DocumentId, sheet.DocumentId);
        Assert.Equal(manifest.Version, sheet.FormatVersion);
        Assert.Equal("sRGB", sheet.ColorSpace);
        Assert.Equal(72, sheet.ResolutionDpi, 9);
        Assert.Equal(Width, sheet.Width);
        Assert.Equal(Height, sheet.Height);
        Assert.Equal(Width * (long)Height, sheet.CanvasPixels);
        Assert.Equal(2.07, sheet.Megapixels, 6);
        Assert.Equal("16:9", sheet.AspectRatio);
        Assert.True(sheet.HasTimeline);
        Assert.Equal(Fps, sheet.FramesPerSecond);
        Assert.Equal(TimelineFrames, sheet.DurationFrames);
        Assert.Equal(TimelineFrames / (double)Fps, sheet.DurationSeconds, 9);
        Assert.True(sheet.Loop);
        Assert.Equal(0, sheet.TrackCount);
        Assert.Equal(0, sheet.KeyframeCount);
        Assert.False(sheet.IsEmpty);

        // The stack is seven layers of three kinds: four plates, the two lines of type the skin rewrote,
        // and the grade that draws from what is under it and holds no pixels of its own.
        Assert.Equal(7, sheet.LayerCount);
        Assert.Equal(7, sheet.VisibleLayerCount);
        Assert.Equal(0, sheet.HiddenLayerCount);
        Assert.Equal(Enum.GetValues<ProjectLayerKind>().Length, sheet.LayerKinds.Count);
        var raster = Assert.Single(sheet.LayerKinds, row => row.Kind == ProjectLayerKind.Raster);
        Assert.Equal(4, raster.Count);
        Assert.Equal(4, raster.VisibleCount);
        Assert.Equal(0, raster.HiddenCount);
        Assert.Equal("Raster", raster.KindName);
        var text = Assert.Single(sheet.LayerKinds, row => row.Kind == ProjectLayerKind.Text);
        Assert.Equal(2, text.Count);
        Assert.Equal(2, text.VisibleCount);
        var adjustment = Assert.Single(sheet.LayerKinds, row => row.Kind == ProjectLayerKind.Adjustment);
        Assert.Equal(1, adjustment.Count);
        Assert.Equal(1, adjustment.VisibleCount);
        Assert.Equal(0, Assert.Single(sheet.LayerKinds, row => row.Kind == ProjectLayerKind.Group).Count);
        Assert.Equal(0, Assert.Single(sheet.LayerKinds, row => row.Kind == ProjectLayerKind.Shape).Count);
        Assert.Equal(0, Assert.Single(sheet.LayerKinds, row => row.Kind == ProjectLayerKind.WebScene).Count);

        // The face the batch wrote is the face the sheet credits, once per line.
        var face = Assert.Single(sheet.Fonts);
        Assert.Equal(PresetFace, face.FontName);
        Assert.Equal(2, face.LayerCount);

        // The ledger holds every raster a layer names — at the proxy's size — and nothing for the
        // adjustment, which a delivery sheet must count as a layer without inventing an asset for it.
        Assert.Equal(6, sheet.Assets.Count);
        Assert.Equal(6, sheet.ImageAssetCount);
        Assert.Equal(0, sheet.MaskAssetCount);
        Assert.Equal(0, sheet.OrphanAssetCount);
        Assert.Equal(0, sheet.MissingAssetCount);
        Assert.Empty(sheet.MissingAssets);
        Assert.True(sheet.HasAssets);
        Assert.Equal(sheet.Assets.Sum(asset => asset.ByteCount), sheet.AssetByteCount);
        Assert.All(sheet.Assets, asset =>
        {
            Assert.Equal(ProjectAssetKind.Image, asset.Kind);
            Assert.True(asset.IsReferenced);
            Assert.Equal(ProjectValidator.Uuid(asset.OwnerLayerId) + ".png", asset.FileName);
            Assert.Equal(asset.Width * (long)asset.Height * 4, asset.ByteCount);
            Assert.Equal(64, asset.Sha256.Length);
            Assert.Equal(16, asset.Sha256Prefix.Length);
            Assert.Matches("^[0-9A-F]{64}$", asset.Sha256);
        });
        var wideAsset = Assert.Single(sheet.Assets, asset => asset.OwnerLayerId == staged.WidePlate);
        Assert.Equal("Wide Plate", wideAsset.LayerName);
        Assert.Equal(WideWidth / 2, wideAsset.Width);
        Assert.Equal(WideHeight / 2, wideAsset.Height);
        var portraitAsset = Assert.Single(sheet.Assets, asset => asset.OwnerLayerId == staged.PortraitPlate);
        Assert.Equal(PortraitWidth / 2, portraitAsset.Width);
        Assert.Equal(PortraitHeight / 2, portraitAsset.Height);
        Assert.DoesNotContain(sheet.Assets, asset => asset.OwnerLayerId == staged.Adjustment);
        Assert.Equal(64, sheet.AssetLedgerDigest.Length);
        Assert.Matches("^[0-9A-F]{64}$", sheet.AssetLedgerDigest);

        // Nothing is unresolved and the timeline is covered from its first frame to its last.
        Assert.Empty(sheet.Media);
        Assert.Equal(0, sheet.UnresolvedMediaCount);
        Assert.Equal(TimelineFrames, sheet.CoveredFrames);
        Assert.Equal(0, sheet.UncoveredFrames);
        Assert.Equal(1, sheet.TimelineCoverage, 9);
        Assert.Equal(100, sheet.CoveragePercent);

        // Nothing blocks delivery, and the score says so in one sentence rather than one number.
        Assert.Equal(ProjectMetadataAndCreditsAuditLibrary.MaximumReadinessScore, sheet.ReadinessScore);
        Assert.Equal(ProjectDeliveryReadiness.Ready, sheet.Readiness);
        Assert.Equal("Ready", sheet.ReadinessName);
        Assert.Single(sheet.Notes);
        Assert.Contains("No delivery blockers", sheet.Notes[0]);

        // The sheet is a measurement: two reads of the same project are the same document, byte for byte.
        var second = ProjectMetadataAndCreditsAuditLibrary.BuildProductionSheet(document.Snapshot, DeliveryName);
        Assert.Equal(sheet.AssetLedgerDigest, second.AssetLedgerDigest);
        Assert.Equal(sheet.ReadinessScore, second.ReadinessScore);
        Assert.Equal(sheet.Assets.Select(asset => asset.Sha256), second.Assets.Select(asset => asset.Sha256));
        string markdown = ProjectMetadataAndCreditsAuditLibrary.FormatProductionSheetMarkdown(sheet);
        Assert.Equal(markdown, ProjectMetadataAndCreditsAuditLibrary.FormatProductionSheetMarkdown(second));
        Assert.StartsWith("# Production delivery sheet \u2014 Waves 24 to 25", markdown);
        foreach (string heading in new[]
        {
            "## Canvas and timeline", "## Layers", "## Fonts", "## Assets", "## Timeline coverage",
            "## Delivery readiness",
        })
            Assert.Contains(heading, markdown);
        Assert.Contains("1,920 \u00d7 1,080 px (2.07 MP)", markdown);
        Assert.Contains("| Impact | 2 |", markdown);
        Assert.Contains("**Readiness: 100 / 100 \u2014 Ready**", markdown);
        Assert.Equal(6, CountOccurrences(markdown, "| Image |"));
        Assert.DoesNotContain("## Media sources", markdown);
        Assert.DoesNotContain("### Missing assets", markdown);

        // Measuring wrote nothing: the manifest, every raster and the stack are exactly as they were.
        Assert.Equal(finishedManifest, ManifestOf(document));
        Assert.Equal(staged.Steps + 3, depth);
        Assert.Equal(depth, document.HistoryStates.Count);
        foreach (var pair in finishedPixels)
        {
            Assert.True(document.Snapshot.Images.TryGetValue(pair.Key, out var surface),
                "The sheet dropped a raster on the way through.");
            Assert.Equal(pair.Value, surface!.Pixels);
        }
        var operations = document.HistoryStates.Select(state => state.Operation).ToList();
        Assert.Single(operations, name => name == LayerProxyAndDownscaleLibrary.GenerateProxiesOperation);
        Assert.Single(operations, name => name == "MaskMorphology");
        Assert.Single(operations, name => name == SubtitleStylePresetLibrary.OperationName);
        Assert.All(document.HistoryStates, state => Assert.False(string.IsNullOrWhiteSpace(state.Operation)));
    }

    // ---- the whole train, backwards and forwards ----

    [Fact]
    public void TheWholeWave24And25StackUndoesToItsFirstFrameAndRedoesBack()
    {
        var staged = BuildDelivery();
        var document = staged.Document;
        int depth = ApplyBothWaves(document, staged, staged.Steps);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        string finalManifest = ManifestOf(document);
        var finalPixels = CapturePixels(document);
        int finalSteps = document.HistoryStates.Count;
        Assert.Equal(depth, finalSteps);
        Assert.Equal(staged.Steps + 3, finalSteps);

        // The three engines of waves 24 and 25 each left exactly one named step on the stack.
        var operations = document.HistoryStates.Select(state => state.Operation).ToList();
        Assert.Single(operations, name => name == LayerProxyAndDownscaleLibrary.GenerateProxiesOperation);
        Assert.Single(operations, name => name == "MaskMorphology");
        Assert.Single(operations, name => name == SubtitleStylePresetLibrary.OperationName);
        Assert.All(document.HistoryStates, state => Assert.False(string.IsNullOrWhiteSpace(state.Operation)));

        // Undo the entire release train: every library step, every import, the timeline and the fill.
        int undone = 0;
        while (document.CanUndo)
        {
            Assert.True(document.Undo(), "A published step refused to undo.");
            undone++;
        }
        Assert.Equal(finalSteps - 1, undone);
        Assert.False(document.CanUndo);
        Assert.True(document.CanRedo);
        var current = Assert.Single(document.HistoryStates, state => state.IsCurrent);
        Assert.Equal("Initial", current.Operation);
        Assert.True(current.IsBaseline);
        Assert.All(document.HistoryStates, state => Assert.Equal(!state.IsCurrent, state.IsFuture));
        Assert.Equal(staged.InitialManifest, ManifestOf(document));
        Assert.Single(document.Snapshot.Manifest.Layers);
        Assert.Equal(staged.InitialPixels.Count, document.Snapshot.Images.Count);
        foreach (var pair in staged.InitialPixels)
        {
            Assert.True(document.Snapshot.Images.TryGetValue(pair.Key, out var restored),
                "The first frame lost a raster on the way back.");
            Assert.Equal(pair.Value, restored!.Pixels);
        }
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // Redo the whole train: the manifest and every raster come back exactly.
        int redone = 0;
        while (document.CanRedo)
        {
            Assert.True(document.Redo(), "A published step refused to redo.");
            redone++;
        }
        Assert.Equal(undone, redone);
        Assert.False(document.CanRedo);
        Assert.Equal(finalSteps, document.HistoryStates.Count);
        Assert.Equal(finalManifest, ManifestOf(document));
        Assert.Equal(finalPixels.Count, document.Snapshot.Images.Count);
        foreach (var pair in finalPixels)
        {
            Assert.True(document.Snapshot.Images.TryGetValue(pair.Key, out var surface),
                "The last frame lost a raster on the way forward.");
            Assert.Equal(pair.Value, surface!.Pixels);
        }
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The stack is symmetric: the same walk back and forward again lands on the same bytes.
        while (document.CanUndo) Assert.True(document.Undo());
        Assert.Equal(staged.InitialManifest, ManifestOf(document));
        while (document.CanRedo) Assert.True(document.Redo());
        Assert.Equal(finalManifest, ManifestOf(document));
        Assert.Equal((byte)255, Pixel(Render(document, TimelineFrames / 2), 300, 300).Alpha);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- fixtures ----

    /// <summary>
    /// One 1920 x 1080, sixteen-second delivery with its rasters and ids: a dark fill, the two plates the
    /// proxy pass has to catch in either orientation, the cut-out it must leave alone, the grade above them
    /// and the two long lines of type the skin rewrites. Nothing here is a wave-24 or wave-25 call yet; the
    /// returned step count is the depth the first library edit is asserted against.
    /// </summary>
    private static StagedDelivery BuildDelivery()
    {
        var document = EditorDocument.Create(Width, Height);
        string initialManifest = ManifestOf(document);
        var initialPixels = CapturePixels(document);

        var background = document.Snapshot.Manifest.Layers[0];
        Assert.True(document.FillPixels(background.Id, Backdrop.Red, Backdrop.Green, Backdrop.Blue));
        Assert.True(document.SetAnimationSettings(TimelineFrames, Fps, loop: true));
        int depth = document.HistoryStates.Count;

        Guid wide = AddPlate(document, "Wide Plate", SolidSurface(WideWidth, WideHeight, WideColor));
        AssertOneStep(document, ++depth);
        Guid portrait = AddPlate(document, "Portrait Plate",
            SolidSurface(PortraitWidth, PortraitHeight, PortraitColor), 1280, 200);
        AssertOneStep(document, ++depth);
        Guid cutOut = AddPlate(document, "Cut-Out Subject",
            CutOutSurface(CutOutWidth, CutOutHeight, CutOutInset, CutOutFringe, FringeCoverage), 100, 700);
        AssertOneStep(document, ++depth);
        var grade = document.AddAdjustment(AdjustmentKind.HueSaturation);
        AssertOneStep(document, ++depth);
        Guid firstLine = AddLine(document, "WAVES TWENTY FOUR", 540, 850);
        AssertOneStep(document, ++depth);
        Guid secondLine = AddLine(document, "WAVES TWENTY FIVE", 540, 930);
        AssertOneStep(document, ++depth);

        return new StagedDelivery(document, wide, portrait, cutOut, grade.Id, firstLine, secondLine,
            initialManifest, initialPixels, depth);
    }

    /// <summary>
    /// The three writing calls of waves 24 and 25 in the order a finishing pass makes them: the proxy pass,
    /// the alpha refinement on the cut-out, and the batch restyle of every line of type. Each is proven to
    /// publish exactly one history step and to leave a manifest the validator accepts.
    /// </summary>
    private static int ApplyBothWaves(EditorDocument document, StagedDelivery staged, int depth)
    {
        var pass = LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers(document);
        Assert.True(pass.Applied);
        Assert.Equal(2, pass.LayerCount);
        AssertOneStep(document, ++depth);

        var refined = MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(
            document, staged.CutOut, "erode", ErodeRadius);
        Assert.NotNull(refined);
        Assert.True(refined!.Changed);
        AssertOneStep(document, ++depth);

        Assert.Equal(2, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(document, PresetId));
        AssertOneStep(document, ++depth);

        ProjectValidator.Validate(document.Snapshot.Manifest);
        return depth;
    }

    /// <summary>An opaque plate of one color, the way a layer's pixels are stored.</summary>
    private static Surface SolidSurface(int width, int height, (byte Red, byte Green, byte Blue) color)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                int at = row + x * 4;
                surface.Pixels[at] = color.Red;
                surface.Pixels[at + 1] = color.Green;
                surface.Pixels[at + 2] = color.Blue;
                surface.Pixels[at + 3] = 255;
            }
        }
        return surface;
    }

    /// <summary>
    /// The cut-out plate as a layer stores it: an opaque subject inset by a few pixels, a half-covered rim
    /// around it — the white fringe a matte selector leaves behind — and nothing outside, all premultiplied.
    /// </summary>
    private static Surface CutOutSurface(int width, int height, int inset, int fringe, byte coverage)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool inside = x >= inset && x < width - inset && y >= inset && y < height - inset;
                bool rim = x >= inset - fringe && x < width - inset + fringe
                    && y >= inset - fringe && y < height - inset + fringe;
                byte alpha = inside ? (byte)255 : rim ? coverage : (byte)0;
                if (alpha == 0) continue;
                int at = y * surface.Stride + x * 4;
                surface.Pixels[at] = Premultiplied(SubjectColor.Red, alpha);
                surface.Pixels[at + 1] = Premultiplied(SubjectColor.Green, alpha);
                surface.Pixels[at + 2] = Premultiplied(SubjectColor.Blue, alpha);
                surface.Pixels[at + 3] = alpha;
            }
        }
        return surface;
    }

    /// <summary>One straight channel stored the way a premultiplied surface holds it, held at or under its alpha.</summary>
    private static byte Premultiplied(byte channel, byte alpha) =>
        (byte)Math.Min(alpha, (int)(channel * alpha / 255.0 + 0.5));

    /// <summary>Imports one plate and places its top-left corner, then hands back its id.</summary>
    private static Guid AddPlate(EditorDocument document, string name, Surface image, double x = 0, double y = 0)
    {
        var layer = document.ImportImage(image, name);
        layer.Transform = new LayerTransform
        {
            Origin = new PointD(x, y),
            Size = new SizeD(image.Width, image.Height),
        };
        return layer.Id;
    }

    /// <summary>One gray line of type at 24 pixels, the un-skinned state the batch restyle starts from.</summary>
    private static Guid AddLine(EditorDocument document, string content, double x, double y)
    {
        var layer = document.AddTextLayer(new LayerTextStyle
        {
            Content = content,
            FontName = "Segoe UI",
            FontSize = 24,
            Red = 0.5,
            Green = 0.5,
            Blue = 0.5,
            Alignment = TextAlignment.Center,
            Tracking = 0,
        }, new PointD(x, y));
        Assert.NotNull(layer);
        return layer!.Id;
    }

    /// <summary>Proves one library call published exactly one history step, and that the step is named.</summary>
    private static void AssertOneStep(EditorDocument document, int expectedDepth)
    {
        Assert.Equal(expectedDepth, document.HistoryStates.Count);
        Assert.False(string.IsNullOrWhiteSpace(document.HistoryStates[^1].Operation),
            "A library published an undo step with no operation name.");
    }

    /// <summary>One composited frame of a project, at the project's own size.</summary>
    private static Surface Render(EditorDocument document, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(document.Snapshot, frame)).Render();

    private static (byte Red, byte Green, byte Blue, byte Alpha) Pixel(Surface surface, int x, int y)
    {
        int at = y * surface.Stride + x * 4;
        return (surface.Pixels[at], surface.Pixels[at + 1], surface.Pixels[at + 2], surface.Pixels[at + 3]);
    }

    /// <summary>One pixel's coverage in a layer's stored grid.</summary>
    private static int AlphaOf(Surface surface, int x, int y) => surface.Pixels[y * surface.Stride + x * 4 + 3];

    private static ProjectLayerRecord LayerOf(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Layers.Single(layer => layer.Id == layerId);

    private static Dictionary<Guid, byte[]> CapturePixels(EditorDocument document) =>
        document.Snapshot.Images.ToDictionary(pair => pair.Key, pair => (byte[])pair.Value.Pixels.Clone());

    private static string ManifestOf(EditorDocument document) => ManifestJson.Serialize(document.Snapshot.Manifest);

    private static int CountOccurrences(string text, string token)
    {
        int total = 0;
        for (int index = text.IndexOf(token, StringComparison.Ordinal);
             index >= 0;
             index = text.IndexOf(token, index + token.Length, StringComparison.Ordinal))
            total++;
        return total;
    }

    /// <summary>The staged delivery, plus the baseline and depth an assertion needs to walk it back.</summary>
    private sealed record StagedDelivery(
        EditorDocument Document,
        Guid WidePlate,
        Guid PortraitPlate,
        Guid CutOut,
        Guid Adjustment,
        Guid FirstLine,
        Guid SecondLine,
        string InitialManifest,
        IReadOnlyDictionary<Guid, byte[]> InitialPixels,
        int Steps);
}
