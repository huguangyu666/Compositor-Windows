using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The frame-and-viewfinder engine: the four canvas geometries it solves (scope bands, the 35 mm
/// border and its perforation pitch, the instant print's deeper lip, the finder's inset and REC dot),
/// the opening the two scope bands are keyed with, the surfaces each look actually paints, the single
/// undo step every call publishes, and every illegal argument refused without a byte changing.
/// </summary>
public sealed class VignetteAndFilmFrameLibraryTests
{
    // A 320 x 180 stage keeps every expected number exact: 320 / 2.39 is 133.89, so the scope band is 23
    // pixels and the visible picture is exactly 134 rows tall.
    private const int CanvasWidth = 320, CanvasHeight = 180;

    private const int Start = 0, End = 30;

    /// <summary>The plate the tests frame: one flat, unmistakable color.</summary>
    private static readonly (byte R, byte G, byte B) PlateColor = (200, 120, 60);

    private static readonly (byte R, byte G, byte B) Black = (0, 0, 0);

    public static TheoryData<FilmFrameStyle> Styles => new()
    {
        FilmFrameStyle.CinemaLetterbox,
        FilmFrameStyle.FilmStrip35mm,
        FilmFrameStyle.PolaroidPhoto,
        FilmFrameStyle.CameraViewfinderHud,
    };

    // ---- names ----

    [Theory]
    [InlineData(FilmFrameStyle.CinemaLetterbox, "cinema_letterbox")]
    [InlineData(FilmFrameStyle.FilmStrip35mm, "film_strip_35mm")]
    [InlineData(FilmFrameStyle.PolaroidPhoto, "polaroid_photo")]
    [InlineData(FilmFrameStyle.CameraViewfinderHud, "camera_viewfinder")]
    public void EveryStyleAdvertisesAToolSafeName(FilmFrameStyle style, string name)
    {
        Assert.Equal(name, VignetteAndFilmFrameLibrary.Name(style));
        Assert.True(VignetteAndFilmFrameLibrary.TryParseStyle(name, out var byName));
        Assert.Equal(style, byName);
        Assert.True(VignetteAndFilmFrameLibrary.TryParseStyle(style.ToString(), out var byMember));
        Assert.Equal(style, byMember);
        Assert.True(VignetteAndFilmFrameLibrary.TryParseStyle(name.ToUpperInvariant(), out var byUpper));
        Assert.Equal(style, byUpper);
    }

    [Theory]
    [InlineData("2.39", FilmFrameStyle.CinemaLetterbox)]
    [InlineData("2.39 letterbox", FilmFrameStyle.CinemaLetterbox)]
    [InlineData("scope", FilmFrameStyle.CinemaLetterbox)]
    [InlineData("35mm", FilmFrameStyle.FilmStrip35mm)]
    [InlineData("film strip", FilmFrameStyle.FilmStrip35mm)]
    [InlineData("sprockets", FilmFrameStyle.FilmStrip35mm)]
    [InlineData("polaroid", FilmFrameStyle.PolaroidPhoto)]
    [InlineData("instant photo", FilmFrameStyle.PolaroidPhoto)]
    [InlineData("viewfinder", FilmFrameStyle.CameraViewfinderHud)]
    [InlineData("rec", FilmFrameStyle.CameraViewfinderHud)]
    public void HandTypedNamesResolveToTheirStyle(string text, FilmFrameStyle expected)
    {
        Assert.True(VignetteAndFilmFrameLibrary.TryParseStyle(text, out var style));
        Assert.Equal(expected, style);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("vistavision")]
    public void UnknownStyleNamesAreRefused(string? text) =>
        Assert.False(VignetteAndFilmFrameLibrary.TryParseStyle(text, out _));

    [Fact]
    public void AllStylesListsTheFourLooksInEnumOrder() =>
        Assert.Equal(Enum.GetValues<FilmFrameStyle>(), VignetteAndFilmFrameLibrary.AllStyles.ToArray());

    // ---- scope geometry ----

    [Theory]
    [InlineData(320, 180, 23)]
    [InlineData(400, 225, 29)]
    [InlineData(1920, 1080, 138)]
    [InlineData(1000, 1000, 291)]
    public void LetterboxBarHeightCropsATallerFrameToScope(int width, int height, int expected)
    {
        int bar = VignetteAndFilmFrameLibrary.LetterboxBarHeight(width, height);
        Assert.Equal(expected, bar);
        // What survives between the bands is the 2.39:1 picture, give or take the rounding of one pixel.
        Assert.True(Math.Abs(width / (double)(height - bar * 2) - 2.39) < .05,
            $"{width}x{height} leaves {width}x{height - bar * 2}, which is not scope.");
    }

    [Fact]
    public void LetterboxBarHeightLeavesAWideFrameAndABadRatioAlone()
    {
        // 2.39:1 and wider need no band at all, and a canvas or a ratio that is not one has no answer.
        Assert.Equal(0, VignetteAndFilmFrameLibrary.LetterboxBarHeight(1000, 400));
        Assert.Equal(0, VignetteAndFilmFrameLibrary.LetterboxBarHeight(239, 100));
        Assert.Equal(0, VignetteAndFilmFrameLibrary.LetterboxBarHeight(0, 180));
        Assert.Equal(0, VignetteAndFilmFrameLibrary.LetterboxBarHeight(320, 0));
        Assert.Equal(0, VignetteAndFilmFrameLibrary.LetterboxBarHeight(320, 180, double.NaN));
        Assert.Equal(0, VignetteAndFilmFrameLibrary.LetterboxBarHeight(320, 180, .5));
        Assert.Equal(0, VignetteAndFilmFrameLibrary.LetterboxBarHeight(320, 180, 5));
    }

    [Fact]
    public void ALetterboxOnAnAlreadyWideCanvasWritesNothingAndPushesNoStep()
    {
        var doc = Document(1000, 400);
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        int layers = doc.LayerCount;

        var result = VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(doc, Start, End)!;

        Assert.Equal(0, result.BarHeight);
        Assert.Equal(0, result.LayerCount);
        Assert.False(result.Changed);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(layers, doc.LayerCount);
    }

    // ---- the scope bands ----

    [Fact]
    public void TheLetterboxPutsOneBandOnEachEdgeAndOpensThem()
    {
        var doc = Document();

        var result = VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(doc, Start, End, animateOpen: true, openFrames: 10)!;

        Assert.Equal(FilmFrameStyle.CinemaLetterbox, result.Style);
        Assert.Equal(23, result.BarHeight);
        Assert.Equal(30, result.FrameCount);
        Assert.Equal(2.39, result.TargetAspect, 12);
        Assert.Equal(2, result.LayerCount);
        Assert.Equal(8, result.KeyframeCount); // two bands, two frames, two properties each.

        var top = result.Layers.Single(layer => layer.Role == VignetteAndFilmFrameLibrary.TopBarRole);
        var bottom = result.Layers.Single(layer => layer.Role == VignetteAndFilmFrameLibrary.BottomBarRole);
        Assert.Equal((0d, 0d, (double)CanvasWidth, 23d), (top.X, top.Y, top.Width, top.Height));
        Assert.Equal((0d, (double)(CanvasHeight - 23), (double)CanvasWidth, 23d),
            (bottom.X, bottom.Y, bottom.Width, bottom.Height));

        // Closed, a band covers half the frame: scale 180 / (2 * 23) with its outer edge still on the edge.
        double closed = CanvasHeight / (2.0 * 23);
        var topTrack = Track(doc, top.Id);
        AssertKeys(topTrack.PositionY, (Start, 23 * closed / 2), (10, 23 / 2.0));
        AssertKeys(topTrack.ScaleY, (Start, closed), (10, 1));
        var bottomTrack = Track(doc, bottom.Id);
        AssertKeys(bottomTrack.PositionY, (Start, CanvasHeight - 23 * closed / 2), (10, CanvasHeight - 23 / 2.0));
        AssertKeys(bottomTrack.ScaleY, (Start, closed), (10, 1));

        // Both bands are clipped on exactly the requested window.
        Assert.Equal(Start, topTrack.InFrame);
        Assert.Equal(End, topTrack.OutFrame);
        Assert.Equal(Start, bottomTrack.InFrame);
        Assert.Equal(End, bottomTrack.OutFrame);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void TheClosedBandsCoverTheFrameAndTheOpenOnesDoNot()
    {
        var doc = Document();

        VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(doc, Start, End, animateOpen: true, openFrames: 10);

        // Frame 0 is closed: the bands meet in the middle and nothing of the picture shows.
        var closed = Render(doc, 0);
        for (int y = 0; y < CanvasHeight; y += 10)
            Assert.True(Pixel(closed, 160, y) == Black, $"row {y} still shows the picture at frame 0.");

        // Once open, the middle of the frame is the picture and the edges are the bands.
        var opened = Render(doc, 20);
        Assert.Equal(PlateColor, Pixel(opened, 160, 90));
        Assert.Equal(Black, Pixel(opened, 160, 0));
        Assert.Equal(Black, Pixel(opened, 160, CanvasHeight - 1));

        // Outside the window not a single frame is touched.
        Assert.Equal(PlateColor, Pixel(Render(doc, End), 160, 0));
    }

    [Fact]
    public void ALetterboxWithoutTheOpeningIsStatic()
    {
        var doc = Document();

        var result = VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(doc, Start, End, animateOpen: false)!;

        Assert.Equal(2, result.LayerCount);
        Assert.Equal(0, result.KeyframeCount);
        Assert.Equal(PlateColor, Pixel(Render(doc, Start), 160, 90));
        Assert.Equal(Black, Pixel(Render(doc, Start), 160, 0));
    }

    [Fact]
    public void AnOpeningLongerThanTheClipSettlesOnTheLastVisibleFrame()
    {
        var doc = Document();

        var result = VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(doc, 5, 10, animateOpen: true, openFrames: 240)!;

        var top = result.Layers.Single(layer => layer.Role == VignetteAndFilmFrameLibrary.TopBarRole);
        var track = Track(doc, top.Id);
        // The opening cannot outlive the clip: it settles on the last visible frame, 9, never on the end.
        Assert.Equal(new[] { 5, 9 }, track.ScaleY.Select(key => key.Frame).ToArray());
        Assert.Equal(1, track.ScaleY[^1].Value, 12);
    }

    // ---- 35 mm geometry and surface ----

    [Fact]
    public void TheFilmStripLeavesAnEvenBorderAndAnEvenPerforationPitch()
    {
        var geometry = VignetteAndFilmFrameLibrary.FilmStripGeometry(CanvasWidth, CanvasHeight, 8);

        Assert.True(geometry.IsUsable);
        Assert.Equal(15, geometry.BorderWidth); // 8.5% of the shorter side, rounded.
        Assert.Equal((15, 15, 290, 150), (geometry.WindowX, geometry.WindowY, geometry.WindowWidth, geometry.WindowHeight));
        Assert.Equal(8, geometry.SprocketCount);
        Assert.Equal(22.5, geometry.SprocketPitch, 12);
        Assert.Equal(6.6, geometry.SprocketWidth, 12); // 44% of the border.
        Assert.Equal(12.6, geometry.SprocketHeight, 12); // 56% of the pitch.
        Assert.Equal(7.5, geometry.LeftSprocketCenterX, 12);
        Assert.Equal(312.5, geometry.RightSprocketCenterX, 12);
        Assert.Equal(11.25, geometry.SprocketCenterY(0), 12);
        Assert.Equal(168.75, geometry.SprocketCenterY(7), 12);
    }

    [Theory]
    [InlineData(8, 8, 8)]
    [InlineData(320, 180, 1)]
    [InlineData(320, 180, 25)]
    public void UnusableFilmStripGeometryIsReportedRatherThanDrawn(int width, int height, int sprockets) =>
        Assert.False(VignetteAndFilmFrameLibrary.FilmStripGeometry(width, height, sprockets).IsUsable);

    [Fact]
    public void TheFilmStripPaintsABorderAndPunchesItsWindowAndItsHoles()
    {
        var doc = Document();

        var result = VignetteAndFilmFrameLibrary.ApplyFilmStrip35mmFrame(doc, Start, End, 8)!;

        Assert.Equal(1, result.LayerCount);
        Assert.Equal(15, result.BorderWidth);
        Assert.Equal(0, result.KeyframeCount);
        var layer = result.Layers.Single();
        Assert.Equal(VignetteAndFilmFrameLibrary.FilmFrameRole, layer.Role);
        Assert.Equal((0d, 0d, (double)CanvasWidth, (double)CanvasHeight), (layer.X, layer.Y, layer.Width, layer.Height));

        var surface = doc.Snapshot.Images[layer.Id];
        // The picture window is punched through, so the shot shows.
        Assert.Equal(0, Alpha(surface, 160, 90));
        // The border is the film base, opaque, out at the frame's own edge.
        Assert.Equal(255, Alpha(surface, 2, 2));
        // Every perforation is punched through as well, on both columns.
        var geometry = VignetteAndFilmFrameLibrary.FilmStripGeometry(CanvasWidth, CanvasHeight, 8);
        Assert.Equal(0, Alpha(surface, (int)geometry.LeftSprocketCenterX, (int)geometry.SprocketCenterY(3)));
        Assert.Equal(0, Alpha(surface, (int)geometry.RightSprocketCenterX, (int)geometry.SprocketCenterY(5)));
        // And the inner rule is lighter than the base, which is what makes the border read as film.
        Assert.True(Red(surface, 13, 90) > Red(surface, 2, 2),
            "the inner rule beside the window has to be lighter than the film base.");
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void AFilmBaseColorIsHonoredAndTheBorderStaysOpaque()
    {
        var doc = Document();

        var result = VignetteAndFilmFrameLibrary.ApplyFilmStrip35mmFrame(doc, Start, End, 8,
            new ColorRgba(.10, .40, .80))!;

        var surface = doc.Snapshot.Images[result.Layers[0].Id];
        Assert.InRange((int)Red(surface, 2, 2), 0, 26);
        Assert.InRange((int)Green(surface, 2, 2), 102, 103);
        // Blue is the film base's own channel at full alpha, so the border reads as a colored stock.
        Assert.InRange((int)Blue(surface, 2, 2), 203, 204);
        Assert.Equal(255, Alpha(surface, 2, 2));
    }

    // ---- instant print geometry and surface ----

    [Fact]
    public void ThePrintGivesItselfADeeperLipThanItsSideBorder()
    {
        var geometry = VignetteAndFilmFrameLibrary.PolaroidGeometry(CanvasWidth, CanvasHeight, .06);

        Assert.True(geometry.IsUsable);
        Assert.Equal(11, geometry.BorderWidth); // 6% of the shorter side, rounded.
        Assert.Equal(40, geometry.BottomBorder); // 3.6 times the border, so the caption has a lip.
        Assert.True(geometry.BottomBorder > geometry.BorderWidth);
        Assert.Equal((11, 11, 298, 129), (geometry.WindowX, geometry.WindowY, geometry.WindowWidth, geometry.WindowHeight));
        Assert.Equal(140, geometry.LipTop);
        Assert.Equal(40, geometry.LipHeight);
        Assert.Equal(CanvasHeight, geometry.LipTop + geometry.LipHeight);
    }

    [Theory]
    [InlineData(320, 180, 0.0)]
    [InlineData(320, 180, 0.5)]
    [InlineData(320, 180, double.NaN)]
    [InlineData(320, 180, double.PositiveInfinity)]
    [InlineData(8, 8, 0.06)]
    public void UnusablePrintGeometryIsReportedRatherThanDrawn(int width, int height, double fraction) =>
        Assert.False(VignetteAndFilmFrameLibrary.PolaroidGeometry(width, height, fraction).IsUsable);

    [Fact]
    public void ThePrintPaintsPaperAroundACleanWindow()
    {
        var doc = Document();

        var result = VignetteAndFilmFrameLibrary.ApplyPolaroidPhotoFrame(doc, null, Start, End)!;

        Assert.Equal(1, result.LayerCount);
        Assert.Equal(11, result.BorderWidth);
        Assert.Equal(40, result.BottomBorder);
        var surface = doc.Snapshot.Images[result.Layers[0].Id];
        // The picture window is punched through and the paper is opaque everywhere around it.
        Assert.Equal(0, Alpha(surface, 160, 90));
        Assert.Equal(255, Alpha(surface, 2, 2));
        Assert.Equal(255, Alpha(surface, 2, CanvasHeight - 2));
        // Paper is warm white, not a flat gray: the red channel is the brightest one.
        Assert.True(Red(surface, 2, 2) >= Green(surface, 2, 2) && Green(surface, 2, 2) >= Blue(surface, 2, 2));
        // The print edge is darker than the paper it sits on.
        Assert.True(Red(surface, 10, 90) < Red(surface, 2, CanvasHeight - 2));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void TheCaptionIsTypesetInsideTheLip()
    {
        var doc = Document();

        var result = VignetteAndFilmFrameLibrary.ApplyPolaroidPhotoFrame(doc, "  Summer   1998 ", Start, End)!;

        Assert.Equal(2, result.LayerCount);
        var caption = result.Layers.Single(layer => layer.Role == VignetteAndFilmFrameLibrary.CaptionRole);
        Assert.Equal("Polaroid Caption", caption.Name);
        var geometry = VignetteAndFilmFrameLibrary.PolaroidGeometry(CanvasWidth, CanvasHeight, .06);
        Assert.True(caption.Y >= geometry.LipTop, "the caption has to sit on the lip, not on the picture.");
        Assert.True(caption.Y + caption.Height <= CanvasHeight, "the caption has to stay on the print.");
        // Centered on the print, to within the rounding a rasterized text box takes.
        Assert.InRange(caption.X + caption.Width / 2, CanvasWidth / 2.0 - 1, CanvasWidth / 2.0 + 1);

        var layer = doc.Snapshot.Manifest.Layers.Single(candidate => candidate.Id == caption.Id);
        Assert.NotNull(layer.Text);
        Assert.Equal("Summer 1998", layer.Text!.Content);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void APrintWithNoCaptionIsPaperAlone()
    {
        var doc = Document();

        var blank = VignetteAndFilmFrameLibrary.ApplyPolaroidPhotoFrame(doc, "   ", Start, End)!;

        Assert.Equal(1, blank.LayerCount);
        Assert.DoesNotContain(doc.Snapshot.Manifest.Layers, layer => layer.Text is not null);
    }

    // ---- finder geometry and surface ----

    [Fact]
    public void TheFinderInsetsItsBracketsAndFollowsItsRecDot()
    {
        var withDot = VignetteAndFilmFrameLibrary.ViewfinderGeometry(CanvasWidth, CanvasHeight, true);

        Assert.True(withDot.IsUsable);
        Assert.Equal(8, withDot.Margin); // 4.5% of the shorter side.
        Assert.Equal(1, withDot.Stroke);
        Assert.Equal(18, withDot.ArmLength); // 10% of the shorter side.
        Assert.Equal(3, withDot.RecDotRadius, 12);
        Assert.Equal(33.5, withDot.RecDotX, 12);
        Assert.Equal(13, withDot.RecDotY, 12);
        Assert.True(withDot.LabelLeft > withDot.RecDotX + withDot.RecDotRadius,
            "the label sits beyond the dot it follows.");

        var withoutDot = VignetteAndFilmFrameLibrary.ViewfinderGeometry(CanvasWidth, CanvasHeight, false);
        Assert.Equal(withDot.Margin + withDot.Stroke * 2.0, withoutDot.LabelLeft, 12);
        Assert.True(withoutDot.LabelLeft < withDot.LabelLeft,
            "with no dot the label moves back to the bracket's own inset.");
    }

    [Theory]
    [InlineData(8, 8)]
    [InlineData(15, 180)]
    public void UnusableFinderGeometryIsReportedRatherThanDrawn(int width, int height) =>
        Assert.False(VignetteAndFilmFrameLibrary.ViewfinderGeometry(width, height).IsUsable);

    [Fact]
    public void TheFinderDrawsFourBracketsACrossARecDotAndALabel()
    {
        var doc = Document();

        var result = VignetteAndFilmFrameLibrary.ApplyCameraViewfinderHud(doc, "REC", Start, End)!;

        Assert.Equal(2, result.LayerCount);
        var hud = result.Layers.Single(layer => layer.Role == VignetteAndFilmFrameLibrary.HudRole);
        var label = result.Layers.Single(layer => layer.Role == VignetteAndFilmFrameLibrary.LabelRole);
        var geometry = VignetteAndFilmFrameLibrary.ViewfinderGeometry(CanvasWidth, CanvasHeight, true);

        var surface = doc.Snapshot.Images[hud.Id];
        // The brackets are white, the middle of the frame is untouched and the REC dot is the only red mark.
        Assert.True(Alpha(surface, geometry.Margin, geometry.Margin) > 200);
        Assert.Equal(0, Alpha(surface, 160, 60));
        int dotX = (int)geometry.RecDotX, dotY = (int)geometry.RecDotY;
        Assert.True(Red(surface, dotX, dotY) > Green(surface, dotX, dotY) * 2,
            "the REC dot has to be the red mark of the design.");

        var layer = doc.Snapshot.Manifest.Layers.Single(candidate => candidate.Id == label.Id);
        Assert.Equal("REC", layer.Text!.Content);
        Assert.Equal("Camera Label", label.Name);
        Assert.True(label.X >= geometry.RecDotX + geometry.RecDotRadius, "the label starts past the dot.");
        Assert.True(label.Y + label.Height <= CanvasHeight);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void AFinderWithoutARecDotStillLabelsItself()
    {
        var doc = Document();

        var result = VignetteAndFilmFrameLibrary.ApplyCameraViewfinderHud(doc, "STBY", Start, End, showRecDot: false)!;

        Assert.Equal(2, result.LayerCount);
        var geometry = VignetteAndFilmFrameLibrary.ViewfinderGeometry(CanvasWidth, CanvasHeight, false);
        var hud = result.Layers.Single(layer => layer.Role == VignetteAndFilmFrameLibrary.HudRole);
        var surface = doc.Snapshot.Images[hud.Id];
        // No dot means no red mark anywhere on the overlay: every pixel is neutral white or empty.
        for (int index = 0; index < surface.Pixels.Length; index += 4)
            Assert.True(surface.Pixels[index] <= surface.Pixels[index + 1],
                "a finder without its REC dot must not paint a red mark.");
        var label = result.Layers.Single(layer => layer.Role == VignetteAndFilmFrameLibrary.LabelRole);
        Assert.Equal(geometry.LabelLeft, label.X, 12);
    }

    // ---- the contract every look shares ----

    [Theory]
    [MemberData(nameof(Styles))]
    public void EveryLookIsOneUndoStepAndTheEmptyCanvasIsRestored(FilmFrameStyle style)
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        int layers = doc.LayerCount;

        var result = Apply(doc, style)!;

        Assert.Equal(style, result.Style);
        Assert.True(result.Changed);
        Assert.Equal(Start, result.StartFrame);
        Assert.Equal(End, result.EndFrame);
        Assert.Equal(End - Start, result.FrameCount);
        Assert.Equal(End - 1, result.LastFrame);
        Assert.Equal(CanvasWidth, result.CanvasWidth);
        Assert.Equal(CanvasHeight, result.CanvasHeight);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.LayerCount > layers);
        Assert.NotNull(doc.Snapshot.Manifest.Timeline);

        Assert.True(doc.Undo());
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(layers, doc.LayerCount);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void EveryLayerIsClippedInsideTheRequestedWindow(FilmFrameStyle style)
    {
        var doc = Document();
        var result = Apply(doc, style)!;
        var timeline = doc.Snapshot.Manifest.Timeline!;

        foreach (var layer in result.Layers)
        {
            var track = timeline.Tracks.Single(candidate => candidate.LayerId == layer.Id);
            Assert.Equal(Start, track.InFrame);
            Assert.Equal(End, track.OutFrame);
            // A key outside the clip would animate a frame the layer is not on.
            foreach (var property in Enum.GetValues<AnimationProperty>())
                Assert.All(track.Keys(property), key => Assert.InRange(key.Frame, Start, End - 1));
        }
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void EveryLookLandsAboveWhateverIsSelected(FilmFrameStyle style)
    {
        var doc = Document();
        var plate = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Plate");
        var platePixels = doc.Snapshot.Images[plate.Id];
        doc.SetActiveLayer(plate.Id);

        var result = Apply(doc, style)!;

        int plateIndex = doc.Snapshot.Manifest.Layers.FindIndex(layer => layer.Id == plate.Id);
        foreach (var layer in result.Layers)
            Assert.True(doc.Snapshot.Manifest.Layers.FindIndex(candidate => candidate.Id == layer.Id) > plateIndex,
                "a frame has to cover the whole frame, not sit inside the selection.");
        // The generated surfaces are the look's; the plate keeps its own pixels.
        Assert.Same(platePixels, doc.Snapshot.Images[plate.Id]);
    }

    // ---- refusals ----

    [Fact]
    public void EveryLookRefusesAnImpossibleWindowWithoutTouchingTheDocument()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);

        foreach (var style in Enum.GetValues<FilmFrameStyle>())
        {
            Assert.Null(Apply(doc, style, Start, Start));
            Assert.Null(Apply(doc, style, End, Start));
            Assert.Null(Apply(doc, style, -1, End));
            Assert.Null(Apply(doc, style, 0, Start + 1));
            Assert.Null(Apply(doc, style, 0, ProjectTimeline.MaxFrames + 1));
        }
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void TheLetterboxRefusesARatioOrAnOpeningOutOfRange()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);

        Assert.Null(VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(doc, Start, End, double.NaN));
        Assert.Null(VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(doc, Start, End, double.PositiveInfinity));
        Assert.Null(VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(doc, Start, End, .5));
        Assert.Null(VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(doc, Start, End, 5));
        Assert.Null(VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(doc, Start, End, openFrames: 0));
        Assert.Null(VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(doc, Start, End, openFrames: 241));

        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
    }

    [Fact]
    public void TheFilmStripRefusesAPerforationCountOutOfRange()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);

        Assert.Null(VignetteAndFilmFrameLibrary.ApplyFilmStrip35mmFrame(doc, Start, End, 1));
        Assert.Null(VignetteAndFilmFrameLibrary.ApplyFilmStrip35mmFrame(doc, Start, End, 25));
        Assert.Null(VignetteAndFilmFrameLibrary.ApplyFilmStrip35mmFrame(doc, Start, End, -8));

        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
    }

    [Fact]
    public void ThePrintRefusesABorderFractionOrACaptionOutOfRange()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);

        Assert.Null(VignetteAndFilmFrameLibrary.ApplyPolaroidPhotoFrame(doc, null, Start, End, .0));
        Assert.Null(VignetteAndFilmFrameLibrary.ApplyPolaroidPhotoFrame(doc, null, Start, End, .5));
        Assert.Null(VignetteAndFilmFrameLibrary.ApplyPolaroidPhotoFrame(doc, null, Start, End, double.NaN));
        Assert.Null(VignetteAndFilmFrameLibrary.ApplyPolaroidPhotoFrame(doc, new string('x', 201), Start, End));

        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
    }

    [Fact]
    public void TheFinderRefusesABlankOrAnOverLongLabel()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);

        Assert.Null(VignetteAndFilmFrameLibrary.ApplyCameraViewfinderHud(doc, "", Start, End));
        Assert.Null(VignetteAndFilmFrameLibrary.ApplyCameraViewfinderHud(doc, "   ", Start, End));
        Assert.Null(VignetteAndFilmFrameLibrary.ApplyCameraViewfinderHud(doc, new string('R', 25), Start, End));

        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
    }

    [Fact]
    public void EveryLookRefusesANullDocument()
    {
        Assert.Throws<ArgumentNullException>(() =>
            VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(null!, Start, End));
        Assert.Throws<ArgumentNullException>(() =>
            VignetteAndFilmFrameLibrary.ApplyFilmStrip35mmFrame(null!, Start, End));
        Assert.Throws<ArgumentNullException>(() =>
            VignetteAndFilmFrameLibrary.ApplyPolaroidPhotoFrame(null!, "Captioned", Start, End));
        Assert.Throws<ArgumentNullException>(() =>
            VignetteAndFilmFrameLibrary.ApplyCameraViewfinderHud(null!, "REC", Start, End));
    }

    [Fact]
    public void ALookOnACanvasTooSmallForItIsRefusedWithoutAWrite()
    {
        var doc = Document(12, 12);
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);

        Assert.Null(VignetteAndFilmFrameLibrary.ApplyFilmStrip35mmFrame(doc, Start, End));
        Assert.Null(VignetteAndFilmFrameLibrary.ApplyPolaroidPhotoFrame(doc, "Caption", Start, End));
        Assert.Null(VignetteAndFilmFrameLibrary.ApplyCameraViewfinderHud(doc, "REC", Start, End));

        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
    }

    [Fact]
    public void ATimelineTooShortForTheWindowIsExtendedNotShrunk()
    {
        var doc = Document();
        Assert.True(doc.SetAnimationSettings(20, 24, true));

        var result = VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(doc, 0, 60)!;

        var timeline = doc.Snapshot.Manifest.Timeline!;
        Assert.Equal(60, timeline.DurationFrames);
        Assert.Equal(24, timeline.FramesPerSecond);
        Assert.All(result.Layers, layer =>
            Assert.Equal(60, timeline.Tracks.Single(track => track.LayerId == layer.Id).OutFrame));
    }

    // ---- fixtures ----

    private static FilmFrameResult? Apply(EditorDocument doc, FilmFrameStyle style, int start = Start, int end = End) =>
        style switch
        {
            FilmFrameStyle.FilmStrip35mm => VignetteAndFilmFrameLibrary.ApplyFilmStrip35mmFrame(doc, start, end),
            FilmFrameStyle.PolaroidPhoto => VignetteAndFilmFrameLibrary.ApplyPolaroidPhotoFrame(doc, "Summer 1998", start, end),
            FilmFrameStyle.CameraViewfinderHud => VignetteAndFilmFrameLibrary.ApplyCameraViewfinderHud(doc, "REC", start, end),
            _ => VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(doc, start, end),
        };

    private static EditorDocument Document(int width = CanvasWidth, int height = CanvasHeight)
    {
        var doc = EditorDocument.Create(width, height);
        doc.ImportImage(Plate(width, height), "Plate");
        return doc;
    }

    /// <summary>One flat, unmistakable color, so "is the picture showing" is a single comparison.</summary>
    private static Surface Plate(int width, int height)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = y * surface.Stride + x * 4;
                surface.Pixels[index] = PlateColor.R;
                surface.Pixels[index + 1] = PlateColor.G;
                surface.Pixels[index + 2] = PlateColor.B;
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }

    private static LayerAnimationTrack Track(EditorDocument doc, Guid layerId) =>
        doc.Snapshot.Manifest.Timeline!.Tracks.Single(track => track.LayerId == layerId);

    private static void AssertKeys(List<AnimationKeyframe> keys, params (int Frame, double Value)[] expected)
    {
        Assert.Equal(expected.Length, keys.Count);
        for (int index = 0; index < expected.Length; index++)
        {
            Assert.Equal(expected[index].Frame, keys[index].Frame);
            Assert.Equal(expected[index].Value, keys[index].Value, 9);
        }
    }

    private static byte[] Render(EditorDocument doc, int frame) =>
        [.. new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render().Pixels];

    private static (byte R, byte G, byte B) Pixel(byte[] frame, int x, int y)
    {
        int index = (y * CanvasWidth + x) * 4;
        return (frame[index], frame[index + 1], frame[index + 2]);
    }

    private static int Alpha(Surface surface, int x, int y) => surface.Pixels[y * surface.Stride + x * 4 + 3];

    private static byte Red(Surface surface, int x, int y) => surface.Pixels[y * surface.Stride + x * 4];

    private static byte Green(Surface surface, int x, int y) => surface.Pixels[y * surface.Stride + x * 4 + 1];

    private static byte Blue(Surface surface, int x, int y) => surface.Pixels[y * surface.Stride + x * 4 + 2];
}
