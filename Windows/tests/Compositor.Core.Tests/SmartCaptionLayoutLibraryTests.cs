using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The four safe-area caption looks: bottom-of-frame bilingual subtitles, a callout that keeps off the
/// subject, a scrolling breaking-news bar pinned to the top, and a karaoke line lit word by word. Every
/// test checks the same contract — the layers land where the look promises, the subject is never covered,
/// no frame before or after the window changes, the manifest passes the project validator, and the whole
/// caption publishes as exactly one undo step.
/// </summary>
public sealed class SmartCaptionLayoutLibraryTests
{
    private const int Width = 640;
    private const int Height = 360;
    private const int Start = 10;
    private const int End = 70;

    // --- cinematic safe subtitle ---

    [Fact]
    public void CinematicSubtitleHangsTheStackOnTheBottomSafeLine()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(doc, "  Aurora  ", "极光", Start, End);

        Assert.NotNull(result);
        var caption = result!;
        Assert.Equal(SmartCaptionLayoutLibrary.CinematicSafeSubtitleEffect, caption.Effect);
        Assert.Equal(3, caption.LayerCount);
        Assert.Equal(layersBefore + 3, doc.Snapshot.Manifest.Layers.Count);
        AssertAuthored(doc, caption);

        // The primary line sits above its translation, and the translation's bottom edge is the bottom safe line.
        var primary = Assert.Single(Layers(doc, caption), layer => layer.Text?.Content == "Aurora");
        var secondary = Assert.Single(Layers(doc, caption), layer => layer.Text?.Content == "极光");
        double marginY = Height * SmartCaptionLayoutLibrary.DefaultSafeMarginFraction;
        Assert.InRange(Box(primary).Bottom, 0, Box(secondary).Top);
        Assert.InRange(Box(secondary).Bottom, Height - marginY - 1, Height - marginY + 1);
        Assert.InRange(Box(primary).CenterX, Width / 2.0 - 1, Width / 2.0 + 1);
        Assert.InRange(Box(secondary).CenterX, Width / 2.0 - 1, Width / 2.0 + 1);
        Assert.True(primary.Text!.FontSize > secondary.Text!.FontSize);

        // The plate is the only shape, and it darkens a fraction of the canvas rather than hiding the picture.
        var plate = Assert.Single(Layers(doc, caption), layer => layer.Shape is not null);
        Assert.Equal("Subtitle Backdrop", plate.Name);
        Assert.InRange(plate.Opacity ?? 1, .3, .8);
        Assert.True(Box(plate).Top <= Box(primary).Top);
        Assert.True(Box(plate).Bottom >= Box(secondary).Bottom);

        AssertOneUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void CinematicSubtitleKeepsLongCopyInsideTheSafeArea()
    {
        var doc = Document();
        string longLine = string.Join(' ', Enumerable.Repeat("Aurora", 12));

        var result = SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(doc, longLine, null, Start, End);

        Assert.NotNull(result);
        var caption = result!;
        AssertAuthored(doc, caption);
        Assert.Equal(2, caption.LayerCount); // the line and its plate

        var line = Assert.Single(Layers(doc, caption), layer => layer.Text is not null);
        Assert.Equal(longLine, line.Text!.Content);
        double marginX = Width * SmartCaptionLayoutLibrary.DefaultSafeMarginFraction;
        // The type is shrunk to fit the horizontal safe area, and the box (rasterizer rounding included) stays inside it.
        Assert.True(Box(line).Width <= Width - 2 * marginX + 2, "the line is wider than the safe area");
        Assert.True(Box(line).Left >= marginX - 2, "the line starts left of the safe area");
        Assert.True(Box(line).Right <= Width - marginX + 2, "the line runs past the safe area");
        // The type was shrunk below the look's preferred size to earn that fit.
        Assert.InRange(line.Text!.FontSize, 8, Math.Clamp(Height * .042, 12, 96) - .01);
    }

    [Fact]
    public void CinematicSubtitleCanDropTheBackdropBar()
    {
        var doc = Document();

        var result = SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(doc, "Aurora", "极光", Start, End,
            includeBackdropBar: false);

        Assert.NotNull(result);
        var caption = result!;
        Assert.Equal(2, caption.LayerCount);
        Assert.DoesNotContain(Layers(doc, caption), layer => layer.Shape is not null);
        AssertAuthored(doc, caption);
    }

    [Fact]
    public void CinematicSubtitleRefusesBlankCopyAndReadsTheTranslationAsTheOnlyLine()
    {
        var doc = Document();
        Assert.Null(SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(doc, "   ", "  ", Start, End));

        var result = SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(doc, " ", "极光", Start, End);
        Assert.NotNull(result);
        var line = Assert.Single(Layers(doc, result!), layer => layer.Text is not null);
        Assert.Equal("极光", line.Text!.Content);
    }

    // --- subject avoiding callout ---

    [Fact]
    public void CalloutGoesRightWhenTheSubjectSitsOnTheLeft()
    {
        var doc = Document();
        var subject = AddSubject(doc, left: 40, top: 30, width: 160, height: 300);
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = SmartCaptionLayoutLibrary.ApplySubjectAvoidingCallout(doc, subject, "She never came back.",
            Start, End);

        Assert.NotNull(result);
        var callout = result!;
        Assert.Equal(SmartCaptionLayoutLibrary.SubjectAvoidingCalloutEffect, callout.Effect);
        Assert.Equal(CaptionCalloutSide.Right, callout.Side);
        Assert.Equal(2, callout.LayerCount);
        Assert.Equal(layersBefore + 2, doc.Snapshot.Manifest.Layers.Count);
        AssertAuthored(doc, callout);

        // The plate sits in the free column right of the subject, clear of it by the requested padding.
        var subjectBox = new CaptionBox(40, 30, 160, 300);
        Assert.NotNull(callout.SubjectBounds);
        AssertBoxesMatch(subjectBox, callout.SubjectBounds!.Value);
        Assert.True(callout.Bounds.Left >= subjectBox.Right + SmartCaptionLayoutLibrary.DefaultCalloutPadding - .5);
        Assert.False(callout.Bounds.Intersects(subjectBox), "the callout plate covers the subject");
        Assert.True(callout.Bounds.Right <= Width, "the callout plate runs off the right edge");
        Assert.InRange(callout.Bounds.CenterY, subjectBox.CenterY - 1, subjectBox.CenterY + 1);

        // The type and the plate both stay inside the plate's own box.
        var text = Assert.Single(Layers(doc, callout), layer => layer.Text is not null);
        Assert.Equal("She never came back.", text.Text!.Content);
        var plate = Assert.Single(Layers(doc, callout), layer => layer.Shape is not null);
        Assert.InRange(Box(text).Top, Box(plate).Top, Box(plate).Bottom);
        Assert.InRange(Box(text).Bottom, Box(plate).Top, Box(plate).Bottom);
        Assert.InRange(Box(text).Left, Box(plate).Left, Box(plate).Right);
        Assert.True(Box(text).Right <= Box(plate).Right + .5);
        Assert.InRange(plate.Opacity ?? 1, .4, .8);

        AssertOneUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void CalloutGoesLeftWhenTheSubjectSitsOnTheRight()
    {
        var doc = Document();
        var subject = AddSubject(doc, left: 440, top: 30, width: 160, height: 300);
        var subjectBox = new CaptionBox(440, 30, 160, 300);

        var result = SmartCaptionLayoutLibrary.ApplySubjectAvoidingCallout(doc, subject, "She never came back.",
            Start, End);

        Assert.NotNull(result);
        var callout = result!;
        Assert.Equal(CaptionCalloutSide.Left, callout.Side);
        Assert.True(callout.Bounds.Right <= subjectBox.Left - SmartCaptionLayoutLibrary.DefaultCalloutPadding + .5);
        Assert.False(callout.Bounds.Intersects(subjectBox));
        Assert.True(callout.Bounds.Left >= 0, "the callout plate runs off the left edge");
        AssertAuthored(doc, callout);
    }

    /// <summary>
    /// The column is chosen from the subject's own animation at the window's first frame, not from its
    /// static transform: a subject keyed to the right edge pushes the callout left even though it is
    /// homed on the left of the canvas.
    /// </summary>
    [Fact]
    public void CalloutAvoidsThePoseTheSubjectHoldsAtTheFirstFrame()
    {
        var doc = Document();
        var subject = AddSubject(doc, left: 40, top: 30, width: 160, height: 300);
        Assert.True(doc.SetAnimationSettings(120, 30, true));
        // Position keys are the layer's center, so a hold at 520 puts the box at 440 through 600.
        Assert.True(doc.SetAnimationKeys(subject, Start,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 520 }, "hold"));

        var result = SmartCaptionLayoutLibrary.ApplySubjectAvoidingCallout(doc, subject, "Not the same person.",
            Start, End);

        Assert.NotNull(result);
        var callout = result!;
        Assert.Equal(CaptionCalloutSide.Left, callout.Side);
        var posedBox = new CaptionBox(440, 30, 160, 300);
        Assert.NotNull(callout.SubjectBounds);
        AssertBoxesMatch(posedBox, callout.SubjectBounds!.Value);
        Assert.False(callout.Bounds.Intersects(posedBox));
        Assert.True(callout.Bounds.Right <= posedBox.Left - SmartCaptionLayoutLibrary.DefaultCalloutPadding + .5);
        AssertAuthored(doc, callout);
    }

    [Fact]
    public void CalloutWrapsLongCopyIntoTheFreeColumn()
    {
        var doc = Document();
        // Centered enough that both columns are the same width, so the tie-break picks the right one.
        var subject = AddSubject(doc, left: 250, top: 30, width: 140, height: 300);
        string copy = string.Join(' ', Enumerable.Repeat("narrative", 12));

        var result = SmartCaptionLayoutLibrary.ApplySubjectAvoidingCallout(doc, subject, copy, Start, End);

        Assert.NotNull(result);
        var callout = result!;
        Assert.Equal(CaptionCalloutSide.Right, callout.Side);
        var text = Assert.Single(Layers(doc, callout), layer => layer.Text is not null);
        Assert.NotNull(text.Text!.BoxSize);
        // The column is 218 pixels wide; the paragraph is a fixed box inside it that wraps onto several lines.
        Assert.InRange(text.Text.BoxSize!.Width, 16, 218);
        Assert.InRange(text.Text.BoxSize.Height, 2 * text.Text.LineHeight + 1, 300);
        Assert.Equal(copy, text.Text.Content);
        Assert.False(callout.Bounds.Intersects(new CaptionBox(250, 30, 140, 300)));
        AssertAuthored(doc, callout);
    }

    [Fact]
    public void CalloutRefusesASubjectThatLeavesNoFreeColumn()
    {
        var doc = Document();
        // The background covers the whole canvas, so neither side has room for type.
        Guid subject = doc.Snapshot.Manifest.Layers[0].Id;
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);

        var result = SmartCaptionLayoutLibrary.ApplySubjectAvoidingCallout(doc, subject, "No room here.", Start, End);

        Assert.Null(result);
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
    }

    [Fact]
    public void CalloutRefusesAnUnknownSubjectLayer()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);

        var result = SmartCaptionLayoutLibrary.ApplySubjectAvoidingCallout(doc, Guid.NewGuid(), "Nothing to avoid.",
            Start, End);

        Assert.Null(result);
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
    }

    // --- top ticker banner ---

    [Fact]
    public void TickerBannerScrollsTheCopyFromRightToLeft()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = SmartCaptionLayoutLibrary.ApplyTopTickerBanner(doc, "Breaking: the bridge is closed.",
            Start, End);

        Assert.NotNull(result);
        var ticker = result!;
        Assert.Equal(SmartCaptionLayoutLibrary.TopTickerBannerEffect, ticker.Effect);
        Assert.Equal(2, ticker.LayerCount);
        Assert.Equal(layersBefore + 2, doc.Snapshot.Manifest.Layers.Count);
        AssertAuthored(doc, ticker);

        // The bar is pinned to the top edge at full canvas width and exactly the requested height.
        var bar = Assert.Single(Layers(doc, ticker), layer => layer.Shape is not null);
        Assert.Equal("Ticker Bar", bar.Name);
        AssertBoxesMatch(new CaptionBox(0, 0, Width, SmartCaptionLayoutLibrary.DefaultTickerBarHeight), ticker.Bounds);
        AssertBoxesMatch(new CaptionBox(0, 0, Width, SmartCaptionLayoutLibrary.DefaultTickerBarHeight), Box(bar));
        var style = ShapeStyle.FromElement(bar.Shape);
        Assert.NotNull(style);
        Assert.Equal(ShapeKind.Rectangle, style!.Kind);

        // The copy crosses the whole frame on a constant-speed linear key: in past the right edge, out past the left.
        var text = Assert.Single(Layers(doc, ticker), layer => layer.Text is not null);
        Assert.Equal("Breaking: the bridge is closed.", text.Text!.Content);
        var track = Track(doc, text.Id);
        Assert.Equal(Start, track.InFrame);
        Assert.Equal(End, track.OutFrame);
        Assert.Equal(2, track.PositionX.Count);
        Assert.Equal(Start, track.PositionX[0].Frame);
        Assert.Equal(End - 1, track.PositionX[1].Frame);
        Assert.Equal("linear", track.PositionX[0].Interpolation);
        Assert.True(track.PositionX[0].Value - Box(text).Width / 2 > Width - 1, "the ticker starts on screen");
        Assert.True(track.PositionX[1].Value + Box(text).Width / 2 < 1, "the ticker ends on screen");
        Assert.InRange(Box(text).Top, 0, SmartCaptionLayoutLibrary.DefaultTickerBarHeight);
        Assert.InRange(Box(text).Bottom, 0, SmartCaptionLayoutLibrary.DefaultTickerBarHeight);

        AssertOneUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void TickerBannerClampsTheBarAndHonorsTheRequestedColor()
    {
        var doc = Document();

        var result = SmartCaptionLayoutLibrary.ApplyTopTickerBanner(doc, "Markets up", Start, End,
            barHeightPx: 5_000, barColor: new ColorRgba(.8, .1, .1, .5));

        Assert.NotNull(result);
        var ticker = result!;
        // 40% of a 360-pixel canvas is the ceiling, so the bar cannot swallow the frame.
        Assert.Equal(Height * .4, ticker.Bounds.Height, 1);
        var bar = Assert.Single(Layers(doc, ticker), layer => layer.Shape is not null);
        var style = ShapeStyle.FromElement(bar.Shape);
        Assert.NotNull(style);
        Assert.InRange(style!.Red, .79, .81);
        Assert.InRange(style.Green, .09, .11);
        Assert.InRange(bar.Opacity ?? 1, .49, .51);
        AssertAuthored(doc, ticker);
    }

    // --- word highlight captions ---

    [Fact]
    public void WordHighlightLightsEachWordInItsOwnSlot()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;
        string[] words = ["Ride", "at", "dawn"];

        var result = SmartCaptionLayoutLibrary.ApplyWordHighlightCaptions(doc, words, Start, Start + 12);

        Assert.NotNull(result);
        var karaoke = result!;
        Assert.Equal(SmartCaptionLayoutLibrary.WordHighlightEffect, karaoke.Effect);
        Assert.Equal(words.Length * 2, karaoke.LayerCount);
        Assert.Equal(layersBefore + words.Length * 2, doc.Snapshot.Manifest.Layers.Count);
        AssertAuthored(doc, karaoke);

        // Three words over twelve frames is four frames each, and every lit copy is clipped to its own share.
        var resting = karaoke.LayerIds.Take(words.Length).ToArray();
        var lit = karaoke.LayerIds.Skip(words.Length).ToArray();
        Assert.All(resting, id => Assert.Equal((Start, Start + 12), (Track(doc, id).InFrame, Track(doc, id).OutFrame)));
        for (int index = 0; index < lit.Length; index++)
        {
            var track = Track(doc, lit[index]);
            Assert.Equal(Start + index * 4, track.InFrame);
            Assert.Equal(Start + 4 + index * 4, track.OutFrame);
            // The word pops in oversized on the frame it is lit on and settles on the next one.
            Assert.Equal(.25, track.Opacity[0].Value);
            Assert.Equal(1, track.Opacity[^1].Value);
            Assert.Equal(SmartCaptionLayoutLibrary.WordHighlightPopScale, track.ScaleX[0].Value);
            Assert.Equal(1, track.ScaleX[^1].Value);
            Assert.True(track.PositionY[0].Value > track.PositionY[^1].Value, "the lit word does not lift into place");
        }

        // The resting line is dimmed and the lit copies carry the accent, so the light reads as moving.
        Assert.All(resting, id => Assert.InRange(Layer(doc, id).Opacity ?? 1, .5, .6));
        Assert.All(lit, id => Assert.Equal(1, Layer(doc, id).Opacity ?? 1));
        var accent = Layer(doc, lit[0]).Text!;
        Assert.InRange(accent.Red, .99, 1.0);
        Assert.InRange(accent.Green, .81, .83);

        AssertOneUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void WordHighlightKeepsTheWordsOnOneLine()
    {
        var doc = Document();
        string[] words = ["We", "ride", "at", "dawn"];

        var result = SmartCaptionLayoutLibrary.ApplyWordHighlightCaptions(doc, words, Start, End,
            highlightColor: new ColorRgba(.2, .9, 1.0));

        Assert.NotNull(result);
        var karaoke = result!;
        AssertAuthored(doc, karaoke);

        var resting = Layers(doc, karaoke).Take(words.Length).ToArray();
        Assert.Equal(words, resting.Select(layer => layer.Text!.Content).ToArray());
        // Reading order runs left to right on one shared mid line, with the words' ink clear of each other.
        Assert.All(resting, layer => Assert.InRange(Box(layer).CenterY, Box(resting[0]).CenterY - 1,
            Box(resting[0]).CenterY + 1));
        double previousInkRight = double.NegativeInfinity, lastInkRight = 0, firstInkLeft = 0;
        for (int index = 0; index < resting.Length; index++)
        {
            var style = resting[index].Text!;
            // The rasterizer insets the glyphs by one padding and reserves a caret's width past the last one.
            double inkWidth = TextRasterizer.TextBoxSize(style).Width - 2 * LayerTextStyle.Padding - style.FontSize * .1;
            double inkLeft = Box(resting[index]).Left + LayerTextStyle.Padding;
            Assert.True(inkLeft >= previousInkRight, "the words overlap on the line");
            previousInkRight = inkLeft + inkWidth;
            lastInkRight = previousInkRight;
            if (index == 0) firstInkLeft = inkLeft;
        }
        // The ink span, not the padded boxes, is what the look centers.
        Assert.InRange((firstInkLeft + lastInkRight) / 2, Width / 2.0 - 2, Width / 2.0 + 2);
        Assert.Equal(words[0], Layer(doc, karaoke.LayerIds[0]).Text!.Content);
        Assert.InRange(Layer(doc, karaoke.LayerIds[^1]).Text!.Red, .19, .21);
    }

    // --- the entrance and the canvases the looks have to hold on ---

    [Fact]
    public void CalloutEntranceStartsTowardTheSubject()
    {
        var doc = Document();
        var subject = AddSubject(doc, left: 40, top: 30, width: 160, height: 300);

        var result = SmartCaptionLayoutLibrary.ApplySubjectAvoidingCallout(doc, subject, "She never came back.",
            Start, End);

        Assert.NotNull(result);
        var callout = result!;
        var text = Assert.Single(Layers(doc, callout), layer => layer.Text is not null);
        var track = Track(doc, text.Id);
        // The first key holds the annotation a few pixels toward the subject, the second puts it on its mark.
        Assert.Equal(2, track.PositionX.Count);
        Assert.True(track.PositionX[0].Value < track.PositionX[1].Value,
            "the callout does not ease away from the subject");
        Assert.Equal(Box(text).CenterX, track.PositionX[1].Value, 3);
        Assert.InRange(track.PositionX[1].Value - track.PositionX[0].Value, 4, 28);
        AssertAuthored(doc, callout);
    }

    [Theory]
    [InlineData(320, 180)]
    [InlineData(1280, 720)]
    [InlineData(1080, 1920)]
    public void EveryLookHoldsOnThumbnailLandscapeAndPortraitCanvases(int width, int height)
    {
        var subtitleDoc = EditorDocument.Create(width, height);
        var subtitle = SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(subtitleDoc, "Aurora", "极光", Start, End);
        Assert.NotNull(subtitle);
        AssertAuthored(subtitleDoc, subtitle!);
        // The whole stack stays on the canvas, and the type never runs off the sides.
        Assert.InRange(subtitle!.Bounds.Top, 0, height);
        Assert.InRange(subtitle.Bounds.Bottom, 0, height + .5);

        var calloutDoc = EditorDocument.Create(width, height);
        var subject = AddSubject(calloutDoc, left: width * .08, top: height * .3,
            width: (int)(width * .28), height: (int)(height * .4));
        var callout = SmartCaptionLayoutLibrary.ApplySubjectAvoidingCallout(calloutDoc, subject,
            "She never came back.", Start, End);
        Assert.NotNull(callout);
        AssertAuthored(calloutDoc, callout!);
        Assert.Equal(CaptionCalloutSide.Right, callout!.Side);
        Assert.False(callout.Bounds.Intersects(callout.SubjectBounds!.Value));
        Assert.InRange(callout.Bounds.Right, 0, width + .5);

        var tickerDoc = EditorDocument.Create(width, height);
        var ticker = SmartCaptionLayoutLibrary.ApplyTopTickerBanner(tickerDoc, "Breaking: the bridge is closed.",
            Start, End);
        Assert.NotNull(ticker);
        AssertAuthored(tickerDoc, ticker!);
        Assert.Equal(0, ticker!.Bounds.Top, 1);
        Assert.Equal(width, ticker.Bounds.Width, 1);
        Assert.InRange(ticker.Bounds.Height, SmartCaptionLayoutLibrary.MinTickerBarHeight, height * .4 + 1);

        var karaokeDoc = EditorDocument.Create(width, height);
        var karaoke = SmartCaptionLayoutLibrary.ApplyWordHighlightCaptions(karaokeDoc, ["Ride", "at", "dawn"],
            Start, End);
        Assert.NotNull(karaoke);
        AssertAuthored(karaokeDoc, karaoke!);
        Assert.InRange(karaoke!.Bounds.Left, 0, width);
        Assert.InRange(karaoke.Bounds.Right, 0, width + .5);
    }

    [Fact]
    public void UnusableFractionsFallBackInsteadOfBeingRefused()
    {
        // A margin, a padding or a bar height that is not a number is clamped back to the look's own default.
        var doc = Document();
        var caption = SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(doc, "Aurora", null, Start, End,
            safeMarginFrac: double.NaN);
        Assert.NotNull(caption);
        AssertAuthored(doc, caption!);
        var line = Assert.Single(Layers(doc, caption!), layer => layer.Text is not null);
        double safeBottom = Height - Height * SmartCaptionLayoutLibrary.DefaultSafeMarginFraction;
        Assert.InRange(Box(line).Bottom, safeBottom - 1, safeBottom + 1);

        var calloutDoc = Document();
        var subject = AddSubject(calloutDoc, left: 40, top: 30, width: 160, height: 300);
        var callout = SmartCaptionLayoutLibrary.ApplySubjectAvoidingCallout(calloutDoc, subject,
            "She never came back.", Start, End, paddingPx: double.PositiveInfinity);
        Assert.NotNull(callout);
        Assert.Equal(CaptionCalloutSide.Right, callout!.Side);
        Assert.True(callout.Bounds.Left >= 40 + 160 + SmartCaptionLayoutLibrary.DefaultCalloutPadding - .5);
        AssertAuthored(calloutDoc, callout);

        var tickerDoc = Document();
        var ticker = SmartCaptionLayoutLibrary.ApplyTopTickerBanner(tickerDoc, "Markets up", Start, End,
            barHeightPx: double.NaN);
        Assert.NotNull(ticker);
        Assert.Equal(SmartCaptionLayoutLibrary.DefaultTickerBarHeight, ticker!.Bounds.Height, 1);
        AssertAuthored(tickerDoc, ticker);
    }

    // --- refusal ---

    [Fact]
    public void IllegalRequestsAreRefusedWithoutTouchingTheDocument()
    {
        (string Case, Func<EditorDocument, SmartCaptionLayoutResult?> Call)[] cases =
        [
            ("cinematic with a window shorter than a clip",
                document => SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(document, "Aurora", null, Start, Start + 1)),
            ("cinematic before frame zero",
                document => SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(document, "Aurora", null, -4, End)),
            ("cinematic past the timeline ceiling",
                document => SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(document, "Aurora", null, Start,
                    ProjectTimeline.MaxFrames + 1)),
            ("cinematic with over-long copy",
                document => SmartCaptionLayoutLibrary.ApplyCinematicSafeSubtitle(document,
                    string.Join(' ', Enumerable.Repeat("Aurora", 100)), null, Start, End)),
            ("callout with blank copy",
                document => SmartCaptionLayoutLibrary.ApplySubjectAvoidingCallout(document,
                    document.Snapshot.Manifest.Layers[0].Id, "  ", Start, End)),
            ("callout with a reversed window",
                document => SmartCaptionLayoutLibrary.ApplySubjectAvoidingCallout(document,
                    document.Snapshot.Manifest.Layers[0].Id, "Nothing", End, Start)),
            ("ticker with blank copy",
                document => SmartCaptionLayoutLibrary.ApplyTopTickerBanner(document, "   ", Start, End)),
            ("ticker with over-long copy",
                document => SmartCaptionLayoutLibrary.ApplyTopTickerBanner(document,
                    new string('x', SmartCaptionLayoutLibrary.MaxTickerLength + 1), Start, End)),
            ("karaoke with no words",
                document => SmartCaptionLayoutLibrary.ApplyWordHighlightCaptions(document, [], Start, End)),
            ("karaoke with a blank word",
                document => SmartCaptionLayoutLibrary.ApplyWordHighlightCaptions(document, ["ride", " "], Start, End)),
            ("karaoke with too many words",
                document => SmartCaptionLayoutLibrary.ApplyWordHighlightCaptions(document,
                    Enumerable.Repeat("word", SmartCaptionLayoutLibrary.MaxWords + 1).ToArray(), Start, End)),
            ("karaoke with fewer frames than words",
                document => SmartCaptionLayoutLibrary.ApplyWordHighlightCaptions(document, ["a", "b", "c", "d"],
                    Start, Start + 3)),
        ];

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

    // ---- helpers ----

    private static EditorDocument Document() => EditorDocument.Create(Width, Height);

    /// <summary>Adds a subject layer with a known box, so a callout has something to avoid.</summary>
    private static Guid AddSubject(EditorDocument doc, double left, double top, int width, int height) =>
        doc.AddShapeLayer(new ShapeStyle
        {
            Kind = ShapeKind.Rectangle,
            Red = .35,
            Green = .38,
            Blue = .44,
        }, width, height, new PointD(left, top)).Id;

    /// <summary>A layer's placement read as a caption box.</summary>
    private static CaptionBox Box(ProjectLayerRecord layer) =>
        new(layer.Transform.Origin.X, layer.Transform.Origin.Y, layer.Transform.Size.Width, layer.Transform.Size.Height);

    private static ProjectLayerRecord Layer(EditorDocument doc, Guid id) =>
        doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == id);

    /// <summary>The layers a result authored, bottom to top in draw order.</summary>
    private static IEnumerable<ProjectLayerRecord> Layers(EditorDocument doc, SmartCaptionLayoutResult result) =>
        result.LayerIds.Select(id => Layer(doc, id));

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

    private static void AssertBoxesMatch(CaptionBox expected, CaptionBox actual)
    {
        Assert.Equal(expected.Left, actual.Left, 1);
        Assert.Equal(expected.Top, actual.Top, 1);
        Assert.Equal(expected.Width, actual.Width, 1);
        Assert.Equal(expected.Height, actual.Height, 1);
    }

    /// <summary>The shared contract every look has to satisfy: valid manifest, closed clips, no leakage, real ink.</summary>
    private static void AssertAuthored(EditorDocument doc, SmartCaptionLayoutResult result)
    {
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(result.LayerIds.Count, result.LayerCount);
        Assert.All(result.LayerIds, id => Assert.Contains(doc.Snapshot.Manifest.Layers, layer => layer.Id == id));
        Assert.All(result.LayerIds.Where(id => Layer(doc, id).Text is not null),
            id => Assert.True(InkPixels(doc, id) > 0, $"layer {id} rendered no ink"));
        AssertKeysInsideClips(doc, result.LayerIds);
        AssertVisibleAt(doc, result.LayerIds, result.StartFrame);
        AssertNoLeakage(doc, result.LayerIds, result.StartFrame, result.EndFrame);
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
        }
    }

    /// <summary>
    /// One Undo restores exactly the manifest the look started from and steps back exactly one history
    /// entry, which is what proves the whole caption published as a single step.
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
}
