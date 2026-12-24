using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The one-click blockbuster suites: the catalog's contract, the native stack each suite builds,
/// the strict frame closure and single undo step of an application, the letterbox switch, the
/// intensity dial, and the picture the five suites actually put on the canvas.
/// </summary>
public sealed class CinemaStyleBundleLibraryTests
{
    private static readonly CinemaStyleBundle[] EveryBundle = Enum.GetValues<CinemaStyleBundle>();

    private const int CanvasWidth = 320;
    private const int CanvasHeight = 180;

    public static TheoryData<CinemaStyleBundle> Bundles()
    {
        var data = new TheoryData<CinemaStyleBundle>();
        foreach (var bundle in EveryBundle) data.Add(bundle);
        return data;
    }

    // --- The catalog ---

    [Fact]
    public void AllListsTheFiveSuitesInMenuOrder()
    {
        Assert.Equal(5, CinemaStyleBundleLibrary.All.Count);
        Assert.Equal(
            new[]
            {
                CinemaStyleBundle.HomelanderGraphicNovel,
                CinemaStyleBundle.CyberpunkNeon,
                CinemaStyleBundle.NoirDetective,
                CinemaStyleBundle.AnimeOpeningPop,
                CinemaStyleBundle.RetroVhsTape,
            },
            CinemaStyleBundleLibrary.All.Select(info => info.Bundle).ToArray());
    }

    [Fact]
    public void EverySuiteCarriesCompleteAndStableMetadata()
    {
        foreach (var info in CinemaStyleBundleLibrary.All)
        {
            Assert.Matches("^[a-z][a-z0-9]*(_[a-z0-9]+)*$", info.Id);
            Assert.False(string.IsNullOrWhiteSpace(info.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(info.Description));
            Assert.True(info.Description.Length >= 20, $"{info.Id} has no real description.");
            Assert.EndsWith(".", info.Description);
            Assert.Equal(info, CinemaStyleBundleLibrary.Info(info.Bundle));
            Assert.Equal(info.DisplayName, CinemaStyleBundleLibrary.DisplayName(info.Bundle));
        }
        Assert.Equal(5, CinemaStyleBundleLibrary.All.Select(info => info.Id).Distinct().Count());
        Assert.Equal(5, CinemaStyleBundleLibrary.All.Select(info => info.DisplayName).Distinct().Count());
    }

    [Fact]
    public void AllIsReadOnly()
    {
        var list = Assert.IsAssignableFrom<IList<CinemaStyleBundleLibrary.CinemaStyleBundleInfo>>(CinemaStyleBundleLibrary.All);
        Assert.Throws<NotSupportedException>(() => list.Add(
            new CinemaStyleBundleLibrary.CinemaStyleBundleInfo(CinemaStyleBundle.NoirDetective, "extra", "Extra", "No.")));
        Assert.Throws<NotSupportedException>(() => list.Clear());
        Assert.Equal(5, CinemaStyleBundleLibrary.All.Count);
    }

    [Theory]
    [InlineData("CyberpunkNeon", CinemaStyleBundle.CyberpunkNeon)]
    [InlineData("cyberpunk_neon", CinemaStyleBundle.CyberpunkNeon)]
    [InlineData("Cyberpunk Neon", CinemaStyleBundle.CyberpunkNeon)]
    [InlineData("  neon  ", CinemaStyleBundle.CyberpunkNeon)]
    [InlineData("NOIR_DETECTIVE", CinemaStyleBundle.NoirDetective)]
    [InlineData("noir", CinemaStyleBundle.NoirDetective)]
    [InlineData("Homelander Graphic Novel", CinemaStyleBundle.HomelanderGraphicNovel)]
    [InlineData("homelander-graphic-novel", CinemaStyleBundle.HomelanderGraphicNovel)]
    [InlineData("comic", CinemaStyleBundle.HomelanderGraphicNovel)]
    [InlineData("anime_opening_pop", CinemaStyleBundle.AnimeOpeningPop)]
    [InlineData("Anime Opening Pop", CinemaStyleBundle.AnimeOpeningPop)]
    [InlineData("retro_vhs_tape", CinemaStyleBundle.RetroVhsTape)]
    [InlineData("VHS", CinemaStyleBundle.RetroVhsTape)]
    public void TryParseResolvesEverySpellingAskingForASuite(string text, CinemaStyleBundle expected)
    {
        Assert.True(CinemaStyleBundleLibrary.TryParse(text, out var bundle));
        Assert.Equal(expected, bundle);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("vintage_super8")]
    [InlineData("neon_night_city")]
    public void TryParseRefusesBlankAndUnknownRequests(string? text)
    {
        Assert.False(CinemaStyleBundleLibrary.TryParse(text, out _));
    }

    [Fact]
    public void InfoRefusesAValueThatNamesNoSuite() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CinemaStyleBundleLibrary.Info((CinemaStyleBundle)99));

    [Theory]
    [InlineData(320, 180, 23)]
    [InlineData(400, 225, 29)]
    [InlineData(1920, 1080, 138)]
    public void LetterboxBarHeightCropsTallerFramesToScope(int width, int height, int expected)
    {
        int bar = CinemaStyleBundleLibrary.LetterboxBarHeight(width, height);
        Assert.Equal(expected, bar);
        // What survives between the bars is the 2.39:1 picture, give or take the rounding of one pixel.
        Assert.True(Math.Abs((width / (double)(height - bar * 2)) - 2.39) < 0.15,
            $"{width}x{height} leaves {width}x{height - bar * 2}, which is not scope.");
    }

    [Fact]
    public void LetterboxBarHeightLeavesAFrameThatIsAlreadyWideAlone()
    {
        // 2.39:1 and wider need no crop at all, and a zero-height canvas is not a ratio either.
        Assert.Equal(0, CinemaStyleBundleLibrary.LetterboxBarHeight(239, 100));
        Assert.Equal(0, CinemaStyleBundleLibrary.LetterboxBarHeight(400, 100));
        Assert.Equal(0, CinemaStyleBundleLibrary.LetterboxBarHeight(0, 180));
        Assert.Equal(0, CinemaStyleBundleLibrary.LetterboxBarHeight(320, 0));
    }

    // --- Applying a suite ---

    [Theory]
    [MemberData(nameof(Bundles))]
    public void EverySuiteAppliesAsOneUndoableGroup(CinemaStyleBundle bundle)
    {
        var doc = Document();
        var info = CinemaStyleBundleLibrary.Info(bundle);
        int before = doc.LayerCount;

        var suite = CinemaStyleBundleLibrary.ApplyBundle(doc, bundle, 0, 30);

        Assert.NotNull(suite);
        Assert.True(suite!.IsGroupOrFalse);
        Assert.Equal(info.DisplayName, suite.Name);
        Assert.Equal(suite.Id, doc.Snapshot.Manifest.ActiveLayerId);
        var children = Children(doc, suite);
        Assert.True(children.Count >= 4);
        Assert.All(children, child => Assert.Equal(suite.Id, child.ParentId));
        Assert.All(children, child => Assert.StartsWith(info.DisplayName + " - ", child.Name));
        Assert.Equal(before + children.Count + 1, doc.LayerCount);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        Assert.True(doc.Undo());
        Assert.Equal(before, doc.LayerCount);
        Assert.Null(doc.Snapshot.Manifest.Timeline);

        Assert.True(doc.Redo());
        Assert.Equal(before + children.Count + 1, doc.LayerCount);
    }

    [Theory]
    [MemberData(nameof(Bundles))]
    public void EverySuiteBuildsTheNativeRowsItsRecipeNames(CinemaStyleBundle bundle)
    {
        var doc = Document();
        var suite = CinemaStyleBundleLibrary.ApplyBundle(doc, bundle, 0, 30)!;
        var rows = AdjustmentRows(doc, suite);

        Assert.Equal(ExpectedKinds(bundle), rows.Select(row => row.Adjustment!.Kind).ToArray());
        Assert.All(rows, row => Assert.True(row.Adjustment!.IsValid, $"{row.Name} carries invalid settings."));
        Assert.All(rows, row => Assert.Equal(doc.Snapshot.Manifest.Width, row.Transform.Size.Width));
        Assert.All(rows, row => Assert.Equal(doc.Snapshot.Manifest.Height, row.Transform.Size.Height));
        Assert.All(rows, row => Assert.True(row.IsVisible));

        // The authored rasters finish the stack: the vignette first, then the dead-black bars.
        var children = Children(doc, suite);
        Assert.NotNull(doc.Snapshot.Images[children[^2].Id]);
        Assert.EndsWith("Vignette", children[^2].Name);
        Assert.EndsWith("2.39 Letterbox", children[^1].Name);

        // A suite that saves and reloads is still a valid document: one JSON round trip, no errors.
        var restored = ManifestJson.Deserialize(ManifestJson.Serialize(doc.Snapshot.Manifest));
        ProjectValidator.Validate(restored);
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, restored.Layers.Count);
    }

    [Theory]
    [MemberData(nameof(Bundles))]
    public void EverySuiteClosesItsClipStrictlyAndLeaksNoFrame(CinemaStyleBundle bundle)
    {
        const int start = 12, end = 40;
        var doc = Document();
        var baseline = Render(doc, 0);

        var suite = CinemaStyleBundleLibrary.ApplyBundle(doc, bundle, start, end)!;

        var timeline = doc.Snapshot.Manifest.Timeline!;
        var created = Children(doc, suite).Append(suite).ToArray();
        Assert.All(created, layer =>
        {
            var track = timeline.Tracks.Single(candidate => candidate.LayerId == layer.Id);
            Assert.Equal(start, track.InFrame);
            Assert.Equal(end, track.OutFrame);
            Assert.All(Enum.GetValues<AnimationProperty>(), property => Assert.Empty(track.Keys(property)));
        });

        // Every frame of the window carries the suite, and no frame outside it carries anything at all.
        Assert.True(baseline.AsSpan().SequenceEqual(Render(doc, start - 1)), "the suite bled onto the frame before its window.");
        Assert.True(baseline.AsSpan().SequenceEqual(Render(doc, end)), "the suite bled onto the frame after its window.");
        Assert.False(baseline.AsSpan().SequenceEqual(Render(doc, start)), $"{bundle} changed nothing inside its window.");
        Assert.False(baseline.AsSpan().SequenceEqual(Render(doc, end - 1)), $"{bundle} changed nothing on its last frame.");
    }

    [Theory]
    [MemberData(nameof(Bundles))]
    public void EverySuitePaintsTheFinishItPromises(CinemaStyleBundle bundle)
    {
        var doc = Document();
        var suite = CinemaStyleBundleLibrary.ApplyBundle(doc, bundle, 0, 30)!;
        var children = Children(doc, suite);
        int bar = CinemaStyleBundleLibrary.LetterboxBarHeight(CanvasWidth, CanvasHeight);

        var bars = doc.Snapshot.Images[children[^1].Id];
        Assert.Equal(255, Alpha(bars, CanvasWidth / 2, 0));
        Assert.Equal(255, Alpha(bars, CanvasWidth / 2, bar - 1));
        Assert.Equal(0, Alpha(bars, CanvasWidth / 2, bar));
        Assert.Equal(0, Alpha(bars, CanvasWidth / 2, CanvasHeight / 2));

        var vignette = doc.Snapshot.Images[children[^2].Id];
        Assert.Equal(0, Alpha(vignette, CanvasWidth / 2, CanvasHeight / 2));
        Assert.True(Alpha(vignette, 0, 0) > 60, "the vignette never reaches its full weight in the corner.");
        Assert.True(Alpha(vignette, 0, 0) > Alpha(vignette, CanvasWidth / 2, 0), "the vignette is not heaviest in the corners.");
        Assert.Equal(Alpha(vignette, 0, 0), Alpha(vignette, CanvasWidth - 1, 0));
        Assert.Equal(Alpha(vignette, 0, 0), Alpha(vignette, 0, CanvasHeight - 1));

        // The composite is an opaque blockbuster frame with dead-black bars over it.
        var frame = Render(doc, 0);
        for (int pixel = 3; pixel < frame.Length; pixel += 4) Assert.Equal(255, frame[pixel]);
        for (int x = 0; x < CanvasWidth; x++)
        {
            int top = x * 4;
            Assert.Equal(0, frame[top]);
            Assert.Equal(0, frame[top + 1]);
            Assert.Equal(0, frame[top + 2]);
        }
        var center = Pixel(frame, CanvasWidth / 2, CanvasHeight / 2);
        Assert.True(center.R + center.G + center.B > 0, "the picture between the bars went black.");
    }

    [Theory]
    [MemberData(nameof(Bundles))]
    public void EverySuiteRendersDifferentlyFromEveryOtherSuite(CinemaStyleBundle bundle)
    {
        var doc = Document();
        var baseline = Render(doc, 0);
        CinemaStyleBundleLibrary.ApplyBundle(doc, bundle, 0, 30);
        var frame = Render(doc, 0);

        Assert.False(baseline.AsSpan().SequenceEqual(frame), $"{bundle} left the picture untouched.");
        foreach (var other in EveryBundle.Where(candidate => candidate != bundle))
        {
            var otherDoc = Document();
            CinemaStyleBundleLibrary.ApplyBundle(otherDoc, other, 0, 30);
            Assert.False(frame.AsSpan().SequenceEqual(Render(otherDoc, 0)),
                $"{bundle} and {other} render the same frame.");
        }
    }

    [Fact]
    public void LetterboxSwitchAddsAndOmitsTheBars()
    {
        var withBars = Document();
        var withSuite = CinemaStyleBundleLibrary.ApplyBundle(withBars, CinemaStyleBundle.NoirDetective, 0, 30)!;
        var withoutBars = Document();
        var withoutSuite = CinemaStyleBundleLibrary.ApplyBundle(withoutBars, CinemaStyleBundle.NoirDetective, 0, 30, addCinemaLetterbox: false)!;

        Assert.Equal(Children(withBars, withSuite).Count, Children(withoutBars, withoutSuite).Count + 1);
        Assert.Contains(Children(withBars, withSuite), layer => layer.Name.EndsWith("2.39 Letterbox"));
        Assert.DoesNotContain(Children(withoutBars, withoutSuite), layer => layer.Name.Contains("Letterbox"));
        Assert.Equal(Children(withoutBars, withoutSuite).Count, AdjustmentRows(withoutBars, withoutSuite).Count + 1);

        var open = Render(withoutBars, 0);
        var lettered = Render(withBars, 0);
        var openTop = Pixel(open, CanvasWidth / 2, 4);
        var letteredTop = Pixel(lettered, CanvasWidth / 2, 4);
        Assert.NotEqual((0, 0, 0), openTop);
        Assert.Equal((0, 0, 0), letteredTop);
        Assert.Equal(Pixel(open, CanvasWidth / 2, CanvasHeight / 2), Pixel(lettered, CanvasWidth / 2, CanvasHeight / 2));
    }

    [Fact]
    public void IntensityDialsTheOpticalLayersAndKeepsTheBarsCrisp()
    {
        var doc = Document();
        var suite = CinemaStyleBundleLibrary.ApplyBundle(doc, CinemaStyleBundle.CyberpunkNeon, 0, 30, intensity: 0.4)!;
        var children = Children(doc, suite);

        Assert.All(AdjustmentRows(doc, suite), row => Assert.Equal(0.4, row.OpacityOrOne, 6));
        Assert.Equal(0.4, children[^2].OpacityOrOne, 6);
        Assert.Equal(1.0, children[^1].OpacityOrOne, 6);
        Assert.Equal(1.0, suite.OpacityOrOne);
    }

    [Fact]
    public void IntensityIsClampedAndMustBeFinite()
    {
        var over = Document();
        var loud = CinemaStyleBundleLibrary.ApplyBundle(over, CinemaStyleBundle.AnimeOpeningPop, 0, 30, intensity: 4)!;
        Assert.All(AdjustmentRows(over, loud), row => Assert.Equal(1.0, row.OpacityOrOne));

        var under = Document();
        var silent = CinemaStyleBundleLibrary.ApplyBundle(under, CinemaStyleBundle.AnimeOpeningPop, 0, 30, intensity: -3)!;
        Assert.All(AdjustmentRows(under, silent), row => Assert.Equal(0.0, row.OpacityOrOne));
        Assert.Equal(0.0, Children(under, silent)[^2].OpacityOrOne);
        ProjectValidator.Validate(under.Snapshot.Manifest);

        var refused = Document();
        string before = ManifestJson.Serialize(refused.Snapshot.Manifest);
        Assert.Null(CinemaStyleBundleLibrary.ApplyBundle(refused, CinemaStyleBundle.AnimeOpeningPop, 0, 30, intensity: double.NaN));
        Assert.Null(CinemaStyleBundleLibrary.ApplyBundle(refused, CinemaStyleBundle.AnimeOpeningPop, 0, 30, intensity: double.PositiveInfinity));
        Assert.Null(CinemaStyleBundleLibrary.ApplyBundle(refused, CinemaStyleBundle.AnimeOpeningPop, 0, 30, intensity: double.NegativeInfinity));
        Assert.Equal(before, ManifestJson.Serialize(refused.Snapshot.Manifest));
        Assert.Null(refused.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void TheSuiteLandsAboveEveryLayerWhateverIsSelected()
    {
        var doc = Document();
        var plate = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Plate");
        doc.SetActiveLayer(plate.Id);

        var suite = CinemaStyleBundleLibrary.ApplyBundle(doc, CinemaStyleBundle.NoirDetective, 0, 30)!;

        int suiteIndex = doc.Snapshot.Manifest.Layers.FindIndex(layer => layer.Id == suite.Id);
        int plateIndex = doc.Snapshot.Manifest.Layers.FindIndex(layer => layer.Id == plate.Id);
        Assert.True(suiteIndex > plateIndex, "a delivery look has to cover the whole frame, not sit inside the selection.");
        Assert.Equal(suite.Id, doc.Snapshot.Manifest.ActiveLayerId);
    }

    [Fact]
    public void ExistingLayersAndTheirPixelsAreLeftAlone()
    {
        var doc = Document();
        var plate = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Plate");
        var pixels = doc.Snapshot.Images[plate.Id];
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);

        CinemaStyleBundleLibrary.ApplyBundle(doc, CinemaStyleBundle.RetroVhsTape, 0, 30);

        var after = doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == plate.Id);
        Assert.Same(pixels, doc.Snapshot.Images[plate.Id]);
        Assert.Equal(plate.Name, after.Name);
        Assert.Equal(plate.ImageFile, after.ImageFile);
        Assert.Equal(plate.Transform.Origin.X, after.Transform.Origin.X);
        Assert.Equal(plate.Transform.Size.Width, after.Transform.Size.Width);
        Assert.Equal(plate.Opacity, after.Opacity);
        Assert.Null(after.ParentId);
        Assert.NotEqual(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
    }

    [Fact]
    public void ASuiteBesideAnExistingTimelineExtendsItAndKeepsTheOlderTracks()
    {
        var doc = Document();
        Assert.True(doc.SetAnimationSettings(20, 24, true));
        var baseline = Render(doc, 0);

        var suite = CinemaStyleBundleLibrary.ApplyBundle(doc, CinemaStyleBundle.AnimeOpeningPop, 0, 40)!;

        var timeline = doc.Snapshot.Manifest.Timeline!;
        Assert.Equal(40, timeline.DurationFrames);
        Assert.Equal(24, timeline.FramesPerSecond);
        Assert.All(Children(doc, suite), layer =>
        {
            var track = timeline.Tracks.Single(candidate => candidate.LayerId == layer.Id);
            Assert.Equal(0, track.InFrame);
            Assert.Equal(40, track.OutFrame);
        });
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.False(baseline.AsSpan().SequenceEqual(Render(doc, 39)), "the suite never reached the extended tail of the timeline.");
    }

    [Fact]
    public void ANegativeStartClampsToTheFirstFrame()
    {
        var doc = Document();
        var suite = CinemaStyleBundleLibrary.ApplyBundle(doc, CinemaStyleBundle.NoirDetective, -9, 20)!;
        var timeline = doc.Snapshot.Manifest.Timeline!;
        Assert.Equal(0, timeline.Tracks.Single(track => track.LayerId == suite.Id).InFrame);
        Assert.Equal(20, timeline.Tracks.Single(track => track.LayerId == suite.Id).OutFrame);
    }

    [Fact]
    public void ApplyingASecondSuiteLeavesTheFirstWindowAlone()
    {
        var doc = Document();
        var first = CinemaStyleBundleLibrary.ApplyBundle(doc, CinemaStyleBundle.NoirDetective, 0, 30)!;
        var firstWindow = Render(doc, 10);
        var firstRows = AdjustmentRows(doc, first).Select(row => row.Id).ToArray();

        var second = CinemaStyleBundleLibrary.ApplyBundle(doc, CinemaStyleBundle.CyberpunkNeon, 40, 70)!;

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(firstRows, AdjustmentRows(doc, first).Select(row => row.Id).ToArray());
        Assert.True(firstWindow.AsSpan().SequenceEqual(Render(doc, 10)), "the second suite bled into the first window.");
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        Assert.True(doc.Undo());
        Assert.DoesNotContain(doc.Snapshot.Manifest.Layers, layer => layer.Id == second.Id);
        Assert.Contains(doc.Snapshot.Manifest.Layers, layer => layer.Id == first.Id);
    }

    [Fact]
    public void TheSameSuiteTwiceProducesTheSameStack()
    {
        var firstDoc = Document();
        var secondDoc = Document();
        var first = CinemaStyleBundleLibrary.ApplyBundle(firstDoc, CinemaStyleBundle.RetroVhsTape, 0, 30)!;
        var second = CinemaStyleBundleLibrary.ApplyBundle(secondDoc, CinemaStyleBundle.RetroVhsTape, 0, 30)!;

        var firstRows = AdjustmentRows(firstDoc, first);
        var secondRows = AdjustmentRows(secondDoc, second);
        Assert.Equal(firstRows.Count, secondRows.Count);
        Assert.Equal(firstRows.Select(row => row.Name), secondRows.Select(row => row.Name));
        Assert.Equal(firstRows.Select(row => row.Adjustment), secondRows.Select(row => row.Adjustment));
    }

    [Fact]
    public void InvalidArgumentsAreRefusedWithoutTouchingTheDocument()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        int layers = doc.LayerCount;

        Assert.Null(CinemaStyleBundleLibrary.ApplyBundle(doc, CinemaStyleBundle.CyberpunkNeon, 30, 30));
        Assert.Null(CinemaStyleBundleLibrary.ApplyBundle(doc, CinemaStyleBundle.CyberpunkNeon, 40, 10));
        Assert.Null(CinemaStyleBundleLibrary.ApplyBundle(doc, CinemaStyleBundle.CyberpunkNeon, 0, 1));
        Assert.Null(CinemaStyleBundleLibrary.ApplyBundle(doc, CinemaStyleBundle.CyberpunkNeon, 0, ProjectTimeline.MaxFrames + 1));
        Assert.Null(CinemaStyleBundleLibrary.ApplyBundle(doc, (CinemaStyleBundle)77, 0, 30));

        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(layers, doc.LayerCount);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void ApplyBundleRejectsANullDocument() =>
        Assert.Throws<ArgumentNullException>(() =>
            CinemaStyleBundleLibrary.ApplyBundle(null!, CinemaStyleBundle.NoirDetective, 0, 30));

    // --- The suites themselves ---

    [Fact]
    public void HomelanderIsACrimsonComicPage()
    {
        var doc = Document();
        CinemaStyleBundleLibrary.ApplyBundle(doc, CinemaStyleBundle.HomelanderGraphicNovel, 0, 30);

        var mean = Mean(Render(doc, 0), bar: CinemaStyleBundleLibrary.LetterboxBarHeight(CanvasWidth, CanvasHeight));

        // The plate starts blue-grey; the crimson ink screen has to flip that order.
        Assert.True(mean.R > mean.B, $"the crimson suite came out {mean}.");
        Assert.True(mean.R > mean.G, $"the crimson suite came out {mean}.");
        Assert.True(mean.R - mean.B > 8, $"the crimson ink is too weak: {mean}.");
    }

    [Fact]
    public void NoirIsMonochromeAndCyberpunkIsNot()
    {
        var noir = Document();
        CinemaStyleBundleLibrary.ApplyBundle(noir, CinemaStyleBundle.NoirDetective, 0, 30);
        var neon = Document();
        CinemaStyleBundleLibrary.ApplyBundle(neon, CinemaStyleBundle.CyberpunkNeon, 0, 30);
        int bar = CinemaStyleBundleLibrary.LetterboxBarHeight(CanvasWidth, CanvasHeight);

        var noirMean = Mean(Render(noir, 0), bar);
        var neonMean = Mean(Render(neon, 0), bar);
        double noirSpread = Spread(noirMean), neonSpread = Spread(neonMean);

        // A silver print runs one tone through all three channels; a neon night does not.
        Assert.True(noirSpread < 26, $"the silver print picked up color: {noirMean}.");
        Assert.True(neonSpread > noirSpread + 10, $"the neon suite is not the colored one: {neonMean} vs {noirMean}.");
    }

    [Fact]
    public void AnimePopsBrighterThanNoir()
    {
        var anime = Document();
        CinemaStyleBundleLibrary.ApplyBundle(anime, CinemaStyleBundle.AnimeOpeningPop, 0, 30);
        var noir = Document();
        CinemaStyleBundleLibrary.ApplyBundle(noir, CinemaStyleBundle.NoirDetective, 0, 30);
        int bar = CinemaStyleBundleLibrary.LetterboxBarHeight(CanvasWidth, CanvasHeight);

        var animeMean = Mean(Render(anime, 0), bar);
        var noirMean = Mean(Render(noir, 0), bar);
        Assert.True(animeMean.R + animeMean.G + animeMean.B > noirMean.R + noirMean.G + noirMean.B,
            $"the anime suite is not the brighter one: {animeMean} vs {noirMean}.");
    }

    [Fact]
    public void AWideCanvasGetsNoBarsEvenWhenTheSwitchIsOn()
    {
        var doc = EditorDocument.Create(400, 100);
        doc.ImportImage(Checker(400, 100), "Plate");

        var suite = CinemaStyleBundleLibrary.ApplyBundle(doc, CinemaStyleBundle.CyberpunkNeon, 0, 30)!;

        // A frame that is already wider than 2.39:1 needs no crop, so the switch asks for bars and the
        // suite still declines to invent them.
        Assert.Equal(0, CinemaStyleBundleLibrary.LetterboxBarHeight(400, 100));
        Assert.DoesNotContain(Children(doc, suite), layer => layer.Name.Contains("Letterbox"));
        Assert.Equal(Children(doc, suite).Count, AdjustmentRows(doc, suite).Count + 1);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void VhsTapeCarriesAScanlineRowAndTheOthersDoNot()
    {
        var tape = Document();
        var suite = CinemaStyleBundleLibrary.ApplyBundle(tape, CinemaStyleBundle.RetroVhsTape, 0, 30)!;
        Assert.Contains(AdjustmentRows(tape, suite), row => row.Adjustment!.Kind == AdjustmentKind.VhsCrt);
        Assert.Contains(AdjustmentRows(tape, suite), row => row.Adjustment!.Kind == AdjustmentKind.ChromaticAberration);
        Assert.DoesNotContain(AdjustmentRows(tape, suite), row => row.Adjustment!.Kind == AdjustmentKind.Halftone);

        var noir = Document();
        var noirSuite = CinemaStyleBundleLibrary.ApplyBundle(noir, CinemaStyleBundle.NoirDetective, 0, 30)!;
        Assert.DoesNotContain(AdjustmentRows(noir, noirSuite), row => row.Adjustment!.Kind == AdjustmentKind.VhsCrt);
    }

    // --- Helpers ---

    private static EditorDocument Document()
    {
        var doc = EditorDocument.Create(CanvasWidth, CanvasHeight);
        doc.ImportImage(Checker(CanvasWidth, CanvasHeight), "Plate");
        return doc;
    }

    private static Surface Checker(int width, int height)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = y * surface.Stride + x * 4;
                bool bright = ((x / 16) + (y / 16)) % 2 == 0;
                surface.Pixels[index] = bright ? (byte)190 : (byte)64;
                surface.Pixels[index + 1] = bright ? (byte)150 : (byte)52;
                surface.Pixels[index + 2] = bright ? (byte)96 : (byte)40;
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }

    private static byte[] Render(EditorDocument doc, int frame)
    {
        var evaluated = AnimationEvaluator.Evaluate(doc.Snapshot, frame);
        return [.. new CanvasCompositor(evaluated).Render().Pixels];
    }

    private static List<ProjectLayerRecord> Children(EditorDocument doc, ProjectLayerRecord suite) =>
        doc.Snapshot.Manifest.Layers.Where(layer => layer.ParentId == suite.Id).ToList();

    private static List<ProjectLayerRecord> AdjustmentRows(EditorDocument doc, ProjectLayerRecord suite) =>
        Children(doc, suite).Where(layer => layer.Adjustment is not null).ToList();

    private static int Alpha(Surface surface, int x, int y) => surface.Pixels[y * surface.Stride + x * 4 + 3];

    private static (byte R, byte G, byte B) Pixel(byte[] frame, int x, int y)
    {
        int index = (y * CanvasWidth + x) * 4;
        return (frame[index], frame[index + 1], frame[index + 2]);
    }

    /// <summary>The mean color of the picture between the bars, so the letterbox does not skew a look's statistics.</summary>
    private static (double R, double G, double B) Mean(byte[] frame, int bar)
    {
        double red = 0, green = 0, blue = 0;
        int count = 0;
        for (int y = bar; y < CanvasHeight - bar; y++)
        {
            for (int x = 0; x < CanvasWidth; x++)
            {
                int index = (y * CanvasWidth + x) * 4;
                red += frame[index];
                green += frame[index + 1];
                blue += frame[index + 2];
                count++;
            }
        }
        return (red / count, green / count, blue / count);
    }

    /// <summary>How far a mean color is from neutral: the quickest read on "is this frame monochrome".</summary>
    private static double Spread((double R, double G, double B) mean) =>
        Math.Max(mean.R, Math.Max(mean.G, mean.B)) - Math.Min(mean.R, Math.Min(mean.G, mean.B));

    private static AdjustmentKind[] ExpectedKinds(CinemaStyleBundle bundle) => bundle switch
    {
        CinemaStyleBundle.HomelanderGraphicNovel =>
        [
            AdjustmentKind.BlackWhite, AdjustmentKind.Curves, AdjustmentKind.ColorBalance,
            AdjustmentKind.Halftone, AdjustmentKind.Grain, AdjustmentKind.Bloom,
        ],
        CinemaStyleBundle.CyberpunkNeon =>
        [
            AdjustmentKind.ColorBalance, AdjustmentKind.HueSaturation, AdjustmentKind.Curves,
            AdjustmentKind.Bloom, AdjustmentKind.ChromaticAberration, AdjustmentKind.Grain,
        ],
        CinemaStyleBundle.NoirDetective =>
        [
            AdjustmentKind.BlackWhite, AdjustmentKind.Curves, AdjustmentKind.ColorBalance,
            AdjustmentKind.Grain, AdjustmentKind.Bloom,
        ],
        CinemaStyleBundle.AnimeOpeningPop =>
        [
            AdjustmentKind.HueSaturation, AdjustmentKind.Curves, AdjustmentKind.ColorBalance,
            AdjustmentKind.Bloom, AdjustmentKind.Grain,
        ],
        CinemaStyleBundle.RetroVhsTape =>
        [
            AdjustmentKind.VhsCrt, AdjustmentKind.Curves, AdjustmentKind.HueSaturation,
            AdjustmentKind.ColorBalance, AdjustmentKind.ChromaticAberration, AdjustmentKind.Grain,
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(bundle), bundle, "Unknown suite."),
    };
}
