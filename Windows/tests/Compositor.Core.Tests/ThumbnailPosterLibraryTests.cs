using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The four thumbnail and poster covers: the impact headline cover, the showdown VS cover, the minimal
/// magazine cover and the neon warning frame. Every test checks the same contract — the layers land where the
/// template promises, the copy keeps its text, every box stays inside the canvas whatever its ratio, no frame
/// before or after the window changes, the manifest passes the project validator, and the whole cover publishes
/// as exactly one undo step.
/// </summary>
public sealed class ThumbnailPosterLibraryTests
{
    private const int Width = 1280;
    private const int Height = 720;
    private const int Start = 12;
    private const int End = 84;

    // ---- impact bold cover ----

    [Fact]
    public void ImpactCoverStacksTheHeadlineOverAnAccentBar()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = ThumbnailPosterLibrary.ApplyImpactBoldCover(doc, "  THE LAST  NIGHT ", "Full episode", Start, End);

        Assert.NotNull(result);
        var poster = result!;
        Assert.Equal(ThumbnailPosterTemplate.ImpactBoldCover, poster.Template);
        Assert.Equal("impactBoldCover", poster.TemplateName);
        Assert.Equal(4, poster.LayerCount);
        Assert.Equal(layersBefore + 4, doc.Snapshot.Manifest.Layers.Count);
        AssertAuthored(doc, poster);

        // The loud line is the caller's copy folded onto one line, not a re-cased or truncated version of it.
        var headline = Part(doc, poster, "headline");
        Assert.Equal("THE LAST NIGHT", headline.Text!.Content);
        Assert.Equal("Impact", headline.Text!.FontName);
        var bar = Part(doc, poster, "accentBar");
        Assert.NotNull(bar.Shape);
        var outline = Part(doc, poster, "headlineOutline");
        Assert.Equal(AdjustmentKind.InkOutline, outline.Adjustment!.Kind);
        Assert.Equal(headline.Id, outline.MaskSourceId);
        Assert.True(outline.Adjustment!.InkOutlineSettings!.Thickness > 0);

        // The word is centered, the bar is a shorter rule under it, and the kicker sits above it.
        var kicker = Part(doc, poster, "kicker");
        Assert.Equal("Full episode", kicker.Text!.Content);
        Assert.InRange(Box(headline).CenterX, Width / 2.0 - 1, Width / 2.0 + 1);
        Assert.InRange(Box(bar).CenterX, Width / 2.0 - 1, Width / 2.0 + 1);
        Assert.True(Box(bar).Top >= Box(headline).Bottom - .5);
        Assert.True(Box(bar).Width <= Box(headline).Width + .5);
        Assert.True(Box(kicker).Bottom <= Box(headline).Top + .5);

        // The headline is the one layer left selected for the next edit.
        Assert.Equal(headline.Id, doc.Snapshot.Manifest.ActiveLayerId);

        AssertOneUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void ImpactCoverCanDropTheKickerAndTakesTheAccentColor()
    {
        var doc = Document();

        var result = ThumbnailPosterLibrary.ApplyImpactBoldCover(doc, "AURORA", null, Start, End,
            new ColorRgba(.10, .85, .40));

        Assert.NotNull(result);
        Assert.Equal(3, result!.LayerCount);
        Assert.DoesNotContain(result.Layers, layer => layer.Role == "kicker");
        var bar = Part(doc, result, "accentBar");
        var style = ShapeOf(bar);
        Assert.Equal(.10, style.Red, 6);
        Assert.Equal(.85, style.Green, 6);
        Assert.Equal(.40, style.Blue, 6);
        AssertAuthored(doc, result);
    }

    // ---- showdown VS cover ----

    [Fact]
    public void ShowdownCoverKeepsEachLabelOnItsOwnSideOfTheSeam()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = ThumbnailPosterLibrary.ApplyShowdownVsCover(doc, "HERO", "VILLAIN", Start, End);

        Assert.NotNull(result);
        var poster = result!;
        Assert.Equal(ThumbnailPosterTemplate.ShowdownVsCover, poster.Template);
        Assert.Equal("showdownVsCover", poster.TemplateName);
        Assert.Equal(9, poster.LayerCount);
        Assert.Equal(layersBefore + 9, doc.Snapshot.Manifest.Layers.Count);
        AssertAuthored(doc, poster);

        var leftPlate = Part(doc, poster, "leftPlate");
        var rightPlate = Part(doc, poster, "rightPlate");
        var left = Part(doc, poster, "leftLabel");
        var right = Part(doc, poster, "rightLabel");
        var versus = Part(doc, poster, "vs");
        Assert.Equal("HERO", left.Text!.Content);
        Assert.Equal("VILLAIN", right.Text!.Content);
        Assert.Equal("VS", versus.Text!.Content);

        // Each wash fills its own half, and neither label crosses the seam nor overlaps the badge.
        Assert.InRange(Box(leftPlate).CenterX, 0, Width / 2.0);
        Assert.InRange(Box(rightPlate).CenterX, Width / 2.0, Width);
        Assert.True(Box(leftPlate).Right <= Width / 2.0);
        Assert.True(Box(rightPlate).Left >= Width / 2.0);
        Assert.True(Box(left).Right <= Width / 2.0);
        Assert.True(Box(right).Left >= Width / 2.0);
        Assert.True(Box(left).Left >= Box(leftPlate).Left);
        Assert.True(Box(right).Right <= Box(rightPlate).Right);

        // The badge is centered on the seam, over a disc of its own.
        var disc = Part(doc, poster, "vsDisc");
        Assert.Equal(ShapeKind.Ellipse, ShapeOf(disc).Kind);
        Assert.InRange(Box(versus).CenterX, Width / 2.0 - 1, Width / 2.0 + 1);
        Assert.InRange(Box(versus).CenterY, Height / 2.0 - 1, Height / 2.0 + 1);
        Assert.InRange(Box(disc).CenterX, Width / 2.0 - 1, Width / 2.0 + 1);

        // The washes are translucent, so each side's shot still reads through its color.
        Assert.InRange(leftPlate.Opacity ?? 1, .4, .8);
        Assert.InRange(rightPlate.Opacity ?? 1, .4, .8);

        AssertOneUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void ShowdownCoverPaintsEachWashInItsOwnColor()
    {
        var doc = Document();

        var result = ThumbnailPosterLibrary.ApplyShowdownVsCover(doc, "GOOD", "EVIL", Start, End,
            new ColorRgba(.20, .90, .30), new ColorRgba(.90, .10, .70));

        Assert.NotNull(result);
        var left = ShapeOf(Part(doc, result!, "leftPlate"));
        Assert.Equal(.20, left.Red, 6);
        Assert.Equal(.90, left.Green, 6);
        Assert.Equal(.30, left.Blue, 6);
        var right = ShapeOf(Part(doc, result!, "rightPlate"));
        Assert.Equal(.90, right.Red, 6);
        Assert.Equal(.10, right.Green, 6);
        Assert.Equal(.70, right.Blue, 6);
        AssertAuthored(doc, result!);
    }

    // ---- magazine editorial cover ----

    [Fact]
    public void MagazineCoverStacksTheMastheadRuleIssueTagAndCoverLine()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = ThumbnailPosterLibrary.ApplyMagazineEditorialCover(doc, "aurora", "Issue 07", "the last night",
            Start, End);

        Assert.NotNull(result);
        var poster = result!;
        Assert.Equal(ThumbnailPosterTemplate.MagazineEditorialCover, poster.Template);
        Assert.Equal("magazineEditorialCover", poster.TemplateName);
        Assert.Equal(6, poster.LayerCount);
        Assert.Equal(layersBefore + 6, doc.Snapshot.Manifest.Layers.Count);
        AssertAuthored(doc, poster);

        var band = Part(doc, poster, "mastheadBand");
        var masthead = Part(doc, poster, "masthead");
        var rule = Part(doc, poster, "rule");
        var issue = Part(doc, poster, "issueTag");
        var panel = Part(doc, poster, "featurePlate");
        var feature = Part(doc, poster, "featureTitle");
        Assert.Equal("aurora", masthead.Text!.Content);
        Assert.Equal("Issue 07", issue.Text!.Content);
        Assert.Equal("the last night", feature.Text!.Content);
        Assert.Equal("Georgia", masthead.Text!.FontName);

        // The band hangs off the top edge and holds the masthead; the rule and the tag follow it down.
        Assert.Equal(0, Box(band).Top, 6);
        Assert.Equal(0, Box(band).Left, 6);
        Assert.Equal(Width, Box(band).Width, 6);
        Assert.True(Box(masthead).Top >= Box(band).Top);
        Assert.True(Box(masthead).Bottom <= Box(band).Bottom + .5);
        Assert.True(Box(rule).Top >= Box(masthead).Bottom - .5);
        Assert.True(Box(issue).Top >= Box(rule).Bottom - .5);
        // The band carries the rule and the issue tag too, so they read on paper and not on the photograph.
        Assert.True(Box(rule).Bottom <= Box(band).Bottom + .5);
        Assert.True(Box(issue).Bottom <= Box(band).Bottom + .5);
        // The issue tag shares the masthead's left column instead of floating in the middle.
        Assert.InRange(Box(issue).Left, Box(rule).Left - 1, Box(rule).Left + 1);

        // The cover line sits on a paper panel that grows out of the foot of the frame.
        Assert.Equal(0, Box(panel).Left, 6);
        // The panel grows out of the foot of the frame; its rasterized height rounds to the pixel grid.
        Assert.InRange(Box(panel).Bottom, Height - 1, Height);
        Assert.True(Box(panel).Top <= Box(feature).Top);
        Assert.True(Box(panel).Right >= Box(feature).Right);
        Assert.True(Box(feature).Bottom <= Height);
        Assert.InRange(panel.Opacity ?? 1, .5, .98);

        AssertOneUndoRestores(doc, before, history, layersBefore);
    }

    // ---- neon warning frame cover ----

    [Fact]
    public void NeonCoverBoxesTheFrameAndPinsTheBadgeUnderTheTopBar()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = ThumbnailPosterLibrary.ApplyNeonShockFrameCover(doc, " Limited ", "Watch now", Start, End,
            new ColorRgba(.95, .20, .75));

        Assert.NotNull(result);
        var poster = result!;
        Assert.Equal(ThumbnailPosterTemplate.NeonShockFrameCover, poster.Template);
        Assert.Equal("neonShockFrameCover", poster.TemplateName);
        Assert.Equal(8, poster.LayerCount);
        Assert.Equal(layersBefore + 8, doc.Snapshot.Manifest.Layers.Count);
        AssertAuthored(doc, poster);

        var top = Part(doc, poster, "frameTop");
        var bottom = Part(doc, poster, "frameBottom");
        var left = Part(doc, poster, "frameLeft");
        var right = Part(doc, poster, "frameRight");
        // The four bars are the frame's own edges, meeting at the corners.
        Assert.Equal(0, Box(top).Top, 6);
        Assert.Equal(0, Box(top).Left, 6);
        Assert.Equal(Width, Box(top).Width, 6);
        Assert.Equal(Height, Box(bottom).Bottom, 6);
        Assert.Equal(0, Box(left).Left, 6);
        Assert.Equal(Width, Box(right).Right, 6);
        Assert.Equal(Box(top).Height, Box(left).Width, 6);

        // Every bar wears the caller's warning color.
        Assert.Equal(.95, ShapeOf(top).Red, 6);
        Assert.Equal(.20, ShapeOf(top).Green, 6);
        Assert.Equal(.75, ShapeOf(left).Blue, 6);

        // The badge is a pill under the top bar, and the title runs inside the frame below the badge.
        var pill = Part(doc, poster, "badgePlate");
        var badge = Part(doc, poster, "badgeText");
        var title = Part(doc, poster, "title");
        Assert.Equal("Limited", badge.Text!.Content);
        Assert.Equal("Watch now", title.Text!.Content);
        Assert.True(Box(pill).Top >= Box(top).Bottom - .5);
        Assert.True(Box(badge).Top >= Box(pill).Top - .5);
        Assert.True(Box(badge).Bottom <= Box(pill).Bottom + .5);
        Assert.True(Box(title).Top >= Box(pill).Bottom - .5);
        Assert.True(Box(title).Left >= Box(left).Right - .5);
        Assert.True(Box(title).Right <= Box(right).Left + .5);
        Assert.True(Box(title).Bottom <= Height);

        // The title's outline is the neon itself, clipped to the word.
        var outline = Part(doc, poster, "titleOutline");
        Assert.Equal(title.Id, outline.MaskSourceId);
        Assert.Equal(.95, outline.Adjustment!.InkOutlineSettings!.Color.Red, 6);

        AssertOneUndoRestores(doc, before, history, layersBefore);
    }

    // ---- canvas ratios ----

    [Theory]
    [InlineData(320, 180)]
    [InlineData(1280, 720)]
    [InlineData(720, 1280)]
    [InlineData(1080, 1080)]
    [InlineData(640, 480)]
    [InlineData(1600, 900)]
    public void EveryTemplateFitsTheCanvasItIsSolvedAgainst(int width, int height)
    {
        foreach (var template in Enum.GetValues<ThumbnailPosterTemplate>())
        {
            var doc = EditorDocument.Create(width, height);
            string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
            Guid history = doc.CurrentHistoryId;
            int layersBefore = doc.Snapshot.Manifest.Layers.Count;

            var result = Render(template, doc);

            Assert.True(result is not null, $"{template} was refused on {width}x{height}");
            AssertAuthored(doc, result!);
            AssertInside(doc, result!, width, height);
            Assert.Equal((double)width / height, result!.CanvasAspect, 6);
            Assert.Equal(width, result.CanvasWidth, 6);
            Assert.Equal(height, result.CanvasHeight, 6);
            AssertOneUndoRestores(doc, before, history, layersBefore);
        }
    }

    [Fact]
    public void TheSameCoverSetsLargerTypeOnALargerCanvas()
    {
        var thumbnail = EditorDocument.Create(320, 180);
        var frame = EditorDocument.Create(1280, 720);

        var small = ThumbnailPosterLibrary.ApplyImpactBoldCover(thumbnail, "THE LAST NIGHT", null, Start, End);
        var large = ThumbnailPosterLibrary.ApplyImpactBoldCover(frame, "THE LAST NIGHT", null, Start, End);

        Assert.NotNull(small);
        Assert.NotNull(large);
        double smallSize = Part(thumbnail, small!, "headline").Text!.FontSize;
        double largeSize = Part(frame, large!, "headline").Text!.FontSize;
        Assert.True(largeSize > smallSize * 2, $"the headline did not scale with the canvas: {smallSize} then {largeSize}");

        // Neither rendition spills out of its frame.
        AssertInside(thumbnail, small!, 320, 180);
        AssertInside(frame, large!, 1280, 720);
    }

    [Fact]
    public void PortraitCanvasesGrowTheShowdownPlatesVertically()
    {
        var portrait = EditorDocument.Create(720, 1280);
        var landscape = EditorDocument.Create(1280, 720);

        var tall = ThumbnailPosterLibrary.ApplyShowdownVsCover(portrait, "HERO", "VILLAIN", Start, End);
        var wide = ThumbnailPosterLibrary.ApplyShowdownVsCover(landscape, "HERO", "VILLAIN", Start, End);

        Assert.NotNull(tall);
        Assert.NotNull(wide);
        // The same template solves to a narrow half on a Story and to a broad one on a 16:9 frame.
        var tallPlate = Box(Part(portrait, tall!, "leftPlate"));
        var widePlate = Box(Part(landscape, wide!, "leftPlate"));
        double tallRatio = tallPlate.Width / tallPlate.Height;
        double wideRatio = widePlate.Width / widePlate.Height;
        Assert.True(tallRatio < .5, $"the portrait plate is not tall enough: {tallRatio}");
        Assert.True(wideRatio > .7, $"the landscape plate is not broad enough: {wideRatio}");
        Assert.True(tallRatio < wideRatio, "the plates did not follow the canvas ratio");
        // The labels stay on their own side of the seam either way.
        Assert.True(Box(Part(portrait, tall!, "leftLabel")).Right <= 720 / 2.0);
        Assert.True(Box(Part(portrait, tall!, "rightLabel")).Left >= 720 / 2.0);
        AssertInside(portrait, tall!, 720, 1280);
        AssertInside(landscape, wide!, 1280, 720);
    }

    // ---- refusals ----

    [Fact]
    public void TemplatesRefuseBlankOverlongCopyAndUnusableWindows()
    {
        string tooLong = new('x', ThumbnailPosterLibrary.MaxTextLength + 1);
        var cases = new (string Name, Func<EditorDocument, object?> Call)[]
        {
            ("impact with blank copy",
                doc => ThumbnailPosterLibrary.ApplyImpactBoldCover(doc, "   ", null, Start, End)),
            ("impact with over-long copy",
                doc => ThumbnailPosterLibrary.ApplyImpactBoldCover(doc, tooLong, null, Start, End)),
            ("impact with an over-long kicker",
                doc => ThumbnailPosterLibrary.ApplyImpactBoldCover(doc, "Fine", tooLong, Start, End)),
            ("impact with a reversed window",
                doc => ThumbnailPosterLibrary.ApplyImpactBoldCover(doc, "Fine", null, End, Start)),
            ("impact with a zero-length window",
                doc => ThumbnailPosterLibrary.ApplyImpactBoldCover(doc, "Fine", null, Start, Start)),
            ("impact with a negative window",
                doc => ThumbnailPosterLibrary.ApplyImpactBoldCover(doc, "Fine", null, -1, End)),
            ("impact past the end of the timeline",
                doc => ThumbnailPosterLibrary.ApplyImpactBoldCover(doc, "Fine", null, 0,
                    ProjectTimeline.MaxFrames + 1)),
            ("showdown with a blank left label",
                doc => ThumbnailPosterLibrary.ApplyShowdownVsCover(doc, " ", "Rival", Start, End)),
            ("showdown with an over-long right label",
                doc => ThumbnailPosterLibrary.ApplyShowdownVsCover(doc, "Hero", tooLong, Start, End)),
            ("showdown with a reversed window",
                doc => ThumbnailPosterLibrary.ApplyShowdownVsCover(doc, "Hero", "Rival", End, Start)),
            ("magazine with a blank issue tag",
                doc => ThumbnailPosterLibrary.ApplyMagazineEditorialCover(doc, "AURORA", "  ", "Feature", Start, End)),
            ("magazine with an over-long masthead",
                doc => ThumbnailPosterLibrary.ApplyMagazineEditorialCover(doc, tooLong, "Issue 07", "Feature", Start,
                    End)),
            ("magazine with a zero-length window",
                doc => ThumbnailPosterLibrary.ApplyMagazineEditorialCover(doc, "AURORA", "Issue 07", "Feature", Start,
                    Start)),
            ("neon with a blank badge",
                doc => ThumbnailPosterLibrary.ApplyNeonShockFrameCover(doc, "", "Watch now", Start, End)),
            ("neon with an over-long title",
                doc => ThumbnailPosterLibrary.ApplyNeonShockFrameCover(doc, "New", tooLong, Start, End)),
            ("neon with a reversed window",
                doc => ThumbnailPosterLibrary.ApplyNeonShockFrameCover(doc, "New", "Watch now", End, Start)),
            ("neon past the end of the timeline",
                doc => ThumbnailPosterLibrary.ApplyNeonShockFrameCover(doc, "New", "Watch now",
                    ProjectTimeline.MaxFrames - 1, ProjectTimeline.MaxFrames + 1)),
        };

        foreach (var (name, call) in cases)
        {
            var doc = Document();
            string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
            Guid history = doc.CurrentHistoryId;
            int layersBefore = doc.Snapshot.Manifest.Layers.Count;

            var result = call(doc);

            Assert.True(result is null, $"{name} was not refused");
            Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
            Assert.Equal(history, doc.CurrentHistoryId);
            Assert.Equal(layersBefore, doc.Snapshot.Manifest.Layers.Count);
            Assert.False(doc.CanUndo, $"{name} left a history entry");
        }
    }

    [Fact]
    public void TemplatesRequireADocument()
    {
        Assert.Throws<ArgumentNullException>(() =>
            ThumbnailPosterLibrary.ApplyImpactBoldCover(null!, "THE LAST NIGHT", null, Start, End));
        Assert.Throws<ArgumentNullException>(() =>
            ThumbnailPosterLibrary.ApplyShowdownVsCover(null!, "HERO", "VILLAIN", Start, End));
        Assert.Throws<ArgumentNullException>(() =>
            ThumbnailPosterLibrary.ApplyMagazineEditorialCover(null!, "AURORA", "Issue 07", "Feature", Start, End));
        Assert.Throws<ArgumentNullException>(() =>
            ThumbnailPosterLibrary.ApplyNeonShockFrameCover(null!, "New", "Watch now", Start, End));
    }

    [Fact]
    public void TemplatesRefuseACanvasTooSmallForTheirLayout()
    {
        var tiny = EditorDocument.Create(40, 40);
        string before = ManifestJson.Serialize(tiny.Snapshot.Manifest);
        Guid history = tiny.CurrentHistoryId;

        Assert.Null(ThumbnailPosterLibrary.ApplyImpactBoldCover(tiny, "IMPACT", null, Start, End));
        Assert.Null(ThumbnailPosterLibrary.ApplyShowdownVsCover(tiny, "HERO", "VILLAIN", Start, End));
        Assert.Null(ThumbnailPosterLibrary.ApplyMagazineEditorialCover(tiny, "AURORA", "Issue 07", "Feature", Start,
            End));
        Assert.Null(ThumbnailPosterLibrary.ApplyNeonShockFrameCover(tiny, "NEW", "Watch now", Start, End));

        Assert.Equal(before, ManifestJson.Serialize(tiny.Snapshot.Manifest));
        Assert.Equal(history, tiny.CurrentHistoryId);
        Assert.False(tiny.CanUndo);
    }

    // ---- template names ----

    [Theory]
    [InlineData("impactBoldCover", ThumbnailPosterTemplate.ImpactBoldCover)]
    [InlineData("showdownVsCover", ThumbnailPosterTemplate.ShowdownVsCover)]
    [InlineData("magazineEditorialCover", ThumbnailPosterTemplate.MagazineEditorialCover)]
    [InlineData("neonShockFrameCover", ThumbnailPosterTemplate.NeonShockFrameCover)]
    public void AdvertisedTemplateNamesRoundTrip(string name, ThumbnailPosterTemplate template)
    {
        Assert.True(ThumbnailPosterLibrary.TryParseTemplate(name, out var parsed));
        Assert.Equal(template, parsed);
        Assert.Equal(name, ThumbnailPosterLibrary.TemplateName(parsed));
        Assert.True(ThumbnailPosterLibrary.TryParseTemplate(name.ToUpperInvariant(), out var shouted));
        Assert.Equal(template, shouted);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("thumbnailPoster")]
    public void UnknownTemplateNamesAreRefused(string? name) =>
        Assert.False(ThumbnailPosterLibrary.TryParseTemplate(name, out _));

    // ---- helpers ----

    private static EditorDocument Document(int width = Width, int height = Height) =>
        EditorDocument.Create(width, height);

    /// <summary>Applies a template with copy short enough for the smallest canvas the tests use.</summary>
    private static ThumbnailPosterResult? Render(ThumbnailPosterTemplate template, EditorDocument doc) => template switch
    {
        ThumbnailPosterTemplate.ImpactBoldCover =>
            ThumbnailPosterLibrary.ApplyImpactBoldCover(doc, "THE LAST NIGHT", "Full episode", Start, End),
        ThumbnailPosterTemplate.ShowdownVsCover =>
            ThumbnailPosterLibrary.ApplyShowdownVsCover(doc, "HERO", "VILLAIN", Start, End),
        ThumbnailPosterTemplate.MagazineEditorialCover =>
            ThumbnailPosterLibrary.ApplyMagazineEditorialCover(doc, "AURORA", "Issue 07", "The last night", Start, End),
        _ => ThumbnailPosterLibrary.ApplyNeonShockFrameCover(doc, "LIMITED", "Watch now", Start, End),
    };

    /// <summary>The layer a result reported under a role.</summary>
    private static ProjectLayerRecord Part(EditorDocument doc, ThumbnailPosterResult result, string role) =>
        Layer(doc, Assert.Single(result.Layers, layer => layer.Role == role).Id);

    private static ProjectLayerRecord Layer(EditorDocument doc, Guid id) =>
        doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == id);

    private static LayerBox Box(ProjectLayerRecord layer) =>
        new(layer.Transform.Origin.X, layer.Transform.Origin.Y, layer.Transform.Size.Width,
            layer.Transform.Size.Height);

    private static ShapeStyle ShapeOf(ProjectLayerRecord layer)
    {
        var style = ShapeStyle.FromElement(layer.Shape);
        Assert.NotNull(style);
        return style!;
    }

    private static LayerAnimationTrack Track(EditorDocument doc, Guid layerId) =>
        doc.Snapshot.Manifest.Timeline!.Tracks.Single(track => track.LayerId == layerId);

    /// <summary>How many pixels of a layer's stored raster carry any ink at all.</summary>
    private static int InkPixels(EditorDocument doc, Guid layerId)
    {
        var surface = doc.Snapshot.Images[layerId];
        int ink = 0;
        for (int y = 0; y < surface.Height; y++)
            for (int x = 0; x < surface.Width; x++)
                if (surface.Pixels[y * surface.Stride + x * 4 + 3] != 0) ink++;
        return ink;
    }

    /// <summary>The shared contract every cover has to satisfy: valid manifest, closed clips, no leakage, real ink.</summary>
    private static void AssertAuthored(EditorDocument doc, ThumbnailPosterResult result)
    {
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(result.Layers.Count, result.LayerCount);
        Assert.Equal(result.LayerIds, result.Layers.Select(layer => layer.Id));
        Assert.All(result.LayerIds, id => Assert.Contains(doc.Snapshot.Manifest.Layers, layer => layer.Id == id));
        Assert.All(result.LayerIds.Where(id => Layer(doc, id).Text is not null),
            id => Assert.True(InkPixels(doc, id) > 0, $"layer {id} rendered no ink"));
        AssertKeysInsideClips(doc, result.LayerIds);
        AssertVisibleAt(doc, result.LayerIds, result.StartFrame);
        AssertNoLeakage(doc, result.LayerIds, result.StartFrame, result.EndFrame);
        Assert.Equal(result.EndFrame - result.StartFrame, result.FrameCount);
        Assert.True(result.KeyframeCount > 0);
    }

    /// <summary>Asserts every authored box really sits inside the frame it was solved against.</summary>
    private static void AssertInside(EditorDocument doc, ThumbnailPosterResult result, int width, int height)
    {
        foreach (var layer in result.Layers)
        {
            var box = Box(Layer(doc, layer.Id));
            Assert.True(box.Width >= 1 && box.Height >= 1, $"{layer.Role} has an empty box");
            Assert.InRange(box.Left, -.6, width + .6);
            Assert.InRange(box.Right, -.6, width + .6);
            Assert.InRange(box.Top, -.6, height + .6);
            Assert.InRange(box.Bottom, -.6, height + .6);
        }
    }

    /// <summary>Asserts at least one authored layer really shows on the window's first frame.</summary>
    private static void AssertVisibleAt(EditorDocument doc, IReadOnlyList<Guid> ids, int frame)
    {
        var evaluated = AnimationEvaluator.Evaluate(doc.Snapshot, frame);
        Assert.Contains(ids, id => evaluated.Manifest.Layers.Single(layer => layer.Id == id).IsVisible);
    }

    /// <summary>Asserts no authored layer survives anywhere outside <c>[start, end)</c>.</summary>
    private static void AssertNoLeakage(EditorDocument doc, IReadOnlyList<Guid> ids, int start, int end)
    {
        int duration = doc.Snapshot.Manifest.Timeline!.DurationFrames;
        if (start > 0) AssertNoneVisible(doc, ids, start - 1);
        if (end < duration) AssertNoneVisible(doc, ids, end);
        if (start > 1) AssertNoneVisible(doc, ids, start - 2);
        if (end + 1 < duration) AssertNoneVisible(doc, ids, end + 1);
    }

    private static void AssertNoneVisible(EditorDocument doc, IReadOnlyList<Guid> ids, int frame)
    {
        var evaluated = AnimationEvaluator.Evaluate(doc.Snapshot, frame);
        foreach (var id in ids)
            Assert.False(evaluated.Manifest.Layers.Single(layer => layer.Id == id).IsVisible,
                $"layer {id} is visible on frame {frame}, outside its window");
    }

    /// <summary>Every key of every authored layer has to sit inside that layer's own clip.</summary>
    private static void AssertKeysInsideClips(EditorDocument doc, IReadOnlyList<Guid> ids)
    {
        foreach (var id in ids)
        {
            var track = Track(doc, id);
            Assert.True(track.InFrame < track.OutFrame);
            foreach (var property in Enum.GetValues<AnimationProperty>())
            {
                var keys = track.Keys(property);
                for (int index = 0; index < keys.Count; index++)
                {
                    Assert.InRange(keys[index].Frame, track.InFrame, track.OutFrame - 1);
                    if (index > 0) Assert.True(keys[index].Frame > keys[index - 1].Frame);
                }
            }
            // An adjustment layer may only be keyed on what the timeline supports for it.
            Assert.False(Layer(doc, id).Adjustment is not null
                && Enum.GetValues<AnimationProperty>().Any(property =>
                    property is not (AnimationProperty.Opacity or AnimationProperty.EffectAmount)
                    && track.Keys(property).Count > 0),
                $"adjustment layer {id} has keys the timeline cannot evaluate");
        }
    }

    /// <summary>
    /// One Undo restores exactly the manifest the cover started from and steps back exactly one history entry,
    /// which is what proves the whole poster published as a single step.
    /// </summary>
    private static void AssertOneUndoRestores(EditorDocument doc, string before, Guid history, int layersBefore)
    {
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.CanUndo);

        Assert.True(doc.Undo());

        Assert.Equal(history, doc.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(layersBefore, doc.Snapshot.Manifest.Layers.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    /// <summary>An axis-aligned box in document pixels, read off a layer's placement.</summary>
    private readonly record struct LayerBox(double X, double Y, double Width, double Height)
    {
        public double Left => X;

        public double Top => Y;

        public double Right => X + Width;

        public double Bottom => Y + Height;

        public double CenterX => X + Width / 2;

        public double CenterY => Y + Height / 2;
    }
}
