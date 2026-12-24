using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The SRT/WebVTT subtitle engine, measured on both directions it exists for: the two formats read and written
/// as files, and the timeline they become. The readers are checked on the damage real files carry — a
/// byte-order mark, CRLF endings, missing blank separators, single-digit hours, both millisecond markers,
/// multi-line captions, markup, ASS overrides, WebVTT comments and cue settings — and the writers are checked
/// against the exact bytes a player expects, plus a round trip that has to come back cue for cue. The import is
/// checked for exact frames at the project's own rate, the bottom margin it hangs on, the shrink a long line
/// gets, clips that leak into no other frame, a manifest the validator accepts, and exactly one Undo that
/// restores the project the import found. The export is checked for start order, renumbering, hidden layers and
/// the whole-document span an untracked line gets.
/// </summary>
public sealed class SrtSubtitleImportExportLibraryTests
{
    private const int Width = 640;
    private const int Height = 360;

    /// <summary>A byte-order mark, CRLF endings, one multi-line cue and one cue timed with a dot in an SRT file.</summary>
    private const string BilingualSrt =
        "\uFEFF1\r\n" +
        "00:00:01,000 --> 00:00:03,500\r\n" +
        "first line\r\n" +
        "second line\r\n" +
        "\r\n" +
        "2\r\n" +
        "00:00:04.250 --> 00:00:06.000\r\n" +
        "single\r\n";

    /// <summary>No blank line between the blocks, one-digit hours, and a clock glued to its arrow.</summary>
    private const string CompactSrt =
        "1\n" +
        "0:00:01,000-->0:00:02,000\n" +
        "alpha\n" +
        "2\n" +
        "0:00:02,500 --> 0:00:03,000\n" +
        "beta\n";

    /// <summary>An unreadable clock, a backwards clock, then one healthy block.</summary>
    private const string DamagedSrt =
        "1\n" +
        "00:00:xx,000 --> 00:00:02,000\n" +
        "unreadable clock\n" +
        "\n" +
        "2\n" +
        "00:00:03,000 --> 00:00:02,000\n" +
        "backwards\n" +
        "\n" +
        "3\n" +
        "00:00:05,500 --> 00:00:07,250\n" +
        "kept\n";

    /// <summary>A WebVTT file with file metadata, an arrow inside a comment, an identifier and cue settings.</summary>
    private const string SampleVtt =
        "WEBVTT\r\n" +
        "Kind: captions\r\n" +
        "\r\n" +
        "NOTE this comment holds --> an arrow\r\n" +
        "\r\n" +
        "intro\r\n" +
        "00:00:01.000 --> 00:00:03.000 align:start line:90%\r\n" +
        "Hello <i>world</i>\r\n" +
        "\r\n" +
        "00:00:04.500 --> 00:00:06.000\r\n" +
        "first row\r\n" +
        "second row\r\n";

    // --- reading SubRip ---

    [Fact]
    public void SrtReadsBomCrlfMultiLineAndBothMillisecondMarkers()
    {
        var cues = SrtSubtitleImportExportLibrary.ParseSrt(BilingualSrt);

        Assert.Equal(2, cues.Count);
        Assert.Equal(1, cues[0].Index);
        Assert.Equal(TimeSpan.FromMilliseconds(1_000), cues[0].Start);
        Assert.Equal(TimeSpan.FromMilliseconds(3_500), cues[0].End);
        Assert.Equal("first line\nsecond line", cues[0].Text);
        Assert.Equal(2, cues[1].Index);
        Assert.Equal(TimeSpan.FromMilliseconds(4_250), cues[1].Start);
        Assert.Equal(TimeSpan.FromMilliseconds(6_000), cues[1].End);
        Assert.Equal("single", cues[1].Text);
        Assert.Equal(TimeSpan.FromMilliseconds(1_750), cues[1].Duration);
    }

    [Fact]
    public void SrtReadsBlocksWithoutBlankSeparatorsAndSingleDigitHours()
    {
        var cues = SrtSubtitleImportExportLibrary.ParseSrt(CompactSrt);

        Assert.Equal(2, cues.Count);
        Assert.Equal(TimeSpan.FromSeconds(1), cues[0].Start);
        Assert.Equal("alpha", cues[0].Text);
        Assert.Equal(2, cues[1].Index);
        Assert.Equal(TimeSpan.FromMilliseconds(2_500), cues[1].Start);
        Assert.Equal(TimeSpan.FromSeconds(3), cues[1].End);
        Assert.Equal("beta", cues[1].Text);
    }

    [Fact]
    public void SrtSkipsDamagedBlocksAndKeepsTheReadableOnes()
    {
        var cue = Assert.Single(SrtSubtitleImportExportLibrary.ParseSrt(DamagedSrt));

        Assert.Equal(3, cue.Index);
        Assert.Equal(TimeSpan.FromMilliseconds(5_500), cue.Start);
        Assert.Equal(TimeSpan.FromMilliseconds(7_250), cue.End);
        Assert.Equal("kept", cue.Text);
    }

    [Fact]
    public void SrtRemovesTagsAndOverridesAndDecodesEntities()
    {
        const string srt =
            "1\n" +
            "00:00:01,000 --> 00:00:02,000\n" +
            "<i>Hello</i> &amp; <b>goodbye</b> {\\an8}now\n";

        var cue = Assert.Single(SrtSubtitleImportExportLibrary.ParseSrt(srt));

        Assert.Equal("Hello & goodbye now", cue.Text);
    }

    [Fact]
    public void SrtKeepsAnArrowThatIsCaptionTextInsideItsOwnCue()
    {
        const string srt =
            "1\n" +
            "00:00:01,000 --> 00:00:02,000\n" +
            "he stopped --> then went on\n" +
            "\n" +
            "2\n" +
            "00:00:03,000 --> 00:00:04,000\n" +
            "kept\n";

        var cues = SrtSubtitleImportExportLibrary.ParseSrt(srt);

        Assert.Equal(2, cues.Count);
        Assert.Equal("he stopped --> then went on", cues[0].Text);
        Assert.Equal("kept", cues[1].Text);
    }

    // --- reading WebVTT ---

    [Fact]
    public void VttSkipsCommentsAndMetadataAndReadsSettingsAndIdentifiers()
    {
        var cues = SrtSubtitleImportExportLibrary.ParseVtt(SampleVtt);

        Assert.Equal(2, cues.Count);
        Assert.Equal(1, cues[0].Index);
        Assert.Equal(TimeSpan.FromMilliseconds(1_000), cues[0].Start);
        Assert.Equal(TimeSpan.FromMilliseconds(3_000), cues[0].End);
        Assert.Equal("Hello world", cues[0].Text);
        Assert.Equal(2, cues[1].Index);
        Assert.Equal(TimeSpan.FromMilliseconds(4_500), cues[1].Start);
        Assert.Equal("first row\nsecond row", cues[1].Text);
    }

    [Fact]
    public void VttSkipsStyleAndRegionBlocks()
    {
        const string vtt =
            "WEBVTT\n" +
            "\n" +
            "STYLE\n" +
            "::cue { color: yellow; }\n" +
            "\n" +
            "REGION\n" +
            "id:speaker width:40%\n" +
            "\n" +
            "00:00:02.000 --> 00:00:03.000 region:speaker\n" +
            "spoken\n";

        var cue = Assert.Single(SrtSubtitleImportExportLibrary.ParseVtt(vtt));

        Assert.Equal(TimeSpan.FromSeconds(2), cue.Start);
        Assert.Equal("spoken", cue.Text);
    }

    // --- writing ---

    [Fact]
    public void SrtFormatsCanonicalBlocksAndRoundTrips()
    {
        SubtitleCue[] cues =
        [
            new(42, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3.5), "first\nsecond"),
            new(42, TimeSpan.FromSeconds(4.25), TimeSpan.FromSeconds(6), "single"),
        ];

        string srt = SrtSubtitleImportExportLibrary.FormatSrt(cues);

        Assert.Equal(
            "1\r\n00:00:01,000 --> 00:00:03,500\r\nfirst\r\nsecond\r\n\r\n"
            + "2\r\n00:00:04,250 --> 00:00:06,000\r\nsingle\r\n\r\n",
            srt);

        var parsed = SrtSubtitleImportExportLibrary.ParseSrt(srt);
        Assert.Equal(cues.Length, parsed.Count);
        for (int index = 0; index < cues.Length; index++)
        {
            Assert.Equal(index + 1, parsed[index].Index);
            Assert.Equal(cues[index].Start, parsed[index].Start);
            Assert.Equal(cues[index].End, parsed[index].End);
            Assert.Equal(cues[index].Text, parsed[index].Text);
        }
    }

    [Fact]
    public void VttFormatsAHeaderSequentialCueNumbersAndDotsAndRoundTrips()
    {
        SubtitleCue[] cues =
        [
            new(7, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3.5), "first\nsecond"),
            new(8, TimeSpan.FromSeconds(4.25), TimeSpan.FromSeconds(6), "single"),
        ];

        string vtt = SrtSubtitleImportExportLibrary.FormatVtt(cues);

        Assert.Equal(
            "WEBVTT\r\n\r\n"
            + "1\r\n00:00:01.000 --> 00:00:03.500\r\nfirst\r\nsecond\r\n\r\n"
            + "2\r\n00:00:04.250 --> 00:00:06.000\r\nsingle\r\n\r\n",
            vtt);

        var parsed = SrtSubtitleImportExportLibrary.ParseVtt(vtt);
        Assert.Equal(cues.Length, parsed.Count);
        for (int index = 0; index < cues.Length; index++)
        {
            Assert.Equal(index + 1, parsed[index].Index);
            Assert.Equal(cues[index].Start, parsed[index].Start);
            Assert.Equal(cues[index].End, parsed[index].End);
            Assert.Equal(cues[index].Text, parsed[index].Text);
        }
    }

    [Fact]
    public void BlankCuesAreNotWritten()
    {
        SubtitleCue[] cues =
        [
            new(1, TimeSpan.Zero, TimeSpan.FromSeconds(1), "   "),
            new(2, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), "kept"),
        ];

        string srt = SrtSubtitleImportExportLibrary.FormatSrt(cues);
        string vtt = SrtSubtitleImportExportLibrary.FormatVtt(cues);

        Assert.Equal("1\r\n00:00:02,000 --> 00:00:03,000\r\nkept\r\n\r\n", srt);
        Assert.EndsWith("1\r\n00:00:02.000 --> 00:00:03.000\r\nkept\r\n\r\n", vtt, StringComparison.Ordinal);
    }

    [Fact]
    public void ParsersAndFormattersHandleEmptyInputAndRefuseNull()
    {
        Assert.Empty(SrtSubtitleImportExportLibrary.ParseSrt(""));
        Assert.Empty(SrtSubtitleImportExportLibrary.ParseSrt("  \r\n\r\n"));
        Assert.Empty(SrtSubtitleImportExportLibrary.ParseSrt("\uFEFF"));
        Assert.Empty(SrtSubtitleImportExportLibrary.ParseVtt("WEBVTT\r\n\r\n"));
        Assert.Empty(SrtSubtitleImportExportLibrary.ParseSrt("not a subtitle at all"));

        Assert.Equal("", SrtSubtitleImportExportLibrary.FormatSrt([]));
        Assert.Equal("WEBVTT\r\n\r\n", SrtSubtitleImportExportLibrary.FormatVtt([]));

        Assert.Throws<ArgumentNullException>(() => SrtSubtitleImportExportLibrary.ParseSrt(null!));
        Assert.Throws<ArgumentNullException>(() => SrtSubtitleImportExportLibrary.ParseVtt(null!));
        Assert.Throws<ArgumentNullException>(() => SrtSubtitleImportExportLibrary.FormatSrt(null!));
        Assert.Throws<ArgumentNullException>(() => SrtSubtitleImportExportLibrary.FormatVtt(null!));
        Assert.Throws<ArgumentNullException>(() => SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(null!, []));
        Assert.Throws<ArgumentNullException>(() =>
            SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(Document(), null!));
        Assert.Throws<ArgumentNullException>(() => SrtSubtitleImportExportLibrary.ExportTextLayersToCues(null!));
    }

    // --- importing onto the timeline ---

    [Fact]
    public void ImportLandsEveryCueOnItsExactFramesAndHangsItOnTheBottomMargin()
    {
        var doc = TimedDocument(framesPerSecond: 30, durationFrames: 900);
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(doc,
        [
            new(1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3.5), "Hello"),
            new(2, TimeSpan.FromSeconds(4.25), TimeSpan.FromSeconds(6), "second line\nsecond row"),
        ]);

        Assert.NotNull(result);
        var imported = result!;
        Assert.Equal(2, imported.CueCount);
        Assert.Equal(2, imported.LayerCount);
        Assert.Equal(30, imported.StartFrame);
        Assert.Equal(180, imported.EndFrame);
        Assert.Equal(150, imported.FrameCount);
        Assert.Equal(30, imported.FramesPerSecond);
        Assert.Equal(layersBefore + 2, doc.Snapshot.Manifest.Layers.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        // 1.000 s is frame 30 at 30 fps and 3.500 s is frame 105; 4.250 s rounds to frame 128 and 6.000 s is 180.
        var first = Layer(doc, imported.LayerIds[0]);
        Assert.Equal("Hello", first.Text!.Content);
        Assert.Equal(42d, first.Text.FontSize);
        Assert.Equal((30, 105), (Track(doc, first.Id).InFrame, Track(doc, first.Id).OutFrame));

        // A multi-line cue stays one layer with one line break in its text.
        var second = Layer(doc, imported.LayerIds[1]);
        Assert.Equal("second line\nsecond row", second.Text!.Content);
        Assert.Equal((128, 180), (Track(doc, second.Id).InFrame, Track(doc, second.Id).OutFrame));

        // Centered horizontally, with the line's bottom edge on the bottom safe line.
        double bottom = Height - Height * SrtSubtitleImportExportLibrary.DefaultBottomMarginFraction;
        foreach (var layer in new[] { first, second })
        {
            Assert.Equal((Width - layer.Transform.Size.Width) / 2, layer.Transform.Origin.X, 6);
            Assert.Equal(bottom, layer.Transform.Origin.Y + layer.Transform.Size.Height, 6);
        }

        AssertOneUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void ImportKeepsTheProjectRateAndOnlyGrowsTheTimeline()
    {
        var doc = TimedDocument(framesPerSecond: 24, durationFrames: 30);

        var result = SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(doc,
            [new(1, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), "later")]);

        Assert.NotNull(result);
        Assert.Equal(24, result!.FramesPerSecond);
        Assert.Equal(48, result.StartFrame);
        Assert.Equal(72, result.EndFrame);
        var timeline = doc.Snapshot.Manifest.Timeline!;
        Assert.Equal(24, timeline.FramesPerSecond);
        Assert.Equal(72, timeline.DurationFrames);
        Assert.Equal((48, 72), (Track(doc, result.LayerIds[0]).InFrame, Track(doc, result.LayerIds[0]).OutFrame));
    }

    [Fact]
    public void ImportStartsATwentyFourFrameTimelineWhenTheDocumentHasNone()
    {
        var doc = Document();
        Assert.Null(doc.Snapshot.Manifest.Timeline);

        var result = SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(doc,
            [new(1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "still")]);

        Assert.NotNull(result);
        Assert.Equal(SrtSubtitleImportExportLibrary.DefaultFramesPerSecond, result!.FramesPerSecond);
        Assert.Equal(24, result.StartFrame);
        Assert.Equal(48, result.EndFrame);
        var timeline = doc.Snapshot.Manifest.Timeline!;
        Assert.Equal(24, timeline.FramesPerSecond);
        Assert.Equal(48, timeline.DurationFrames);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void ImportShrinksLongCopyIntoTheHorizontalSafeArea()
    {
        var doc = TimedDocument();
        string longLine = string.Join(' ', Enumerable.Repeat("Aurora", 8));

        var result = SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(doc,
            [new(1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), longLine)]);

        Assert.NotNull(result);
        var layer = Layer(doc, result!.LayerIds[0]);
        Assert.Equal(longLine, layer.Text!.Content);
        Assert.True(layer.Text.FontSize < SrtSubtitleImportExportLibrary.DefaultFontSizePx,
            "the long line was not shrunk");
        Assert.True(layer.Text.FontSize >= SrtSubtitleImportExportLibrary.MinFontSizePx);
        Assert.InRange(layer.Transform.Size.Width, 1, Width);
        Assert.InRange(layer.Transform.Origin.X, 0, Width);
    }

    [Fact]
    public void ImportedLayersAreClippedToTheirOwnWindowAndLeakIntoNoOtherFrame()
    {
        var doc = TimedDocument(framesPerSecond: 30, durationFrames: 600);

        var result = SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(doc,
            [new(1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), "Leak")]);

        Assert.NotNull(result);
        var id = result!.LayerIds[0];
        AssertVisibleAt(doc, id, 30);
        AssertVisibleAt(doc, id, 89);
        AssertHiddenAt(doc, id, 29);
        AssertHiddenAt(doc, id, 90);
    }

    [Fact]
    public void ImportRefusesUnusableCueListsWithoutTouchingTheDocument()
    {
        (string Case, Func<EditorDocument, SubtitleImportResult?> Call)[] cases =
        [
            ("no cues", document => SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(document, [])),
            ("blank text", document => SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(document,
                [new(1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "   ")])),
            ("an end before its start", document => SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(document,
                [new(1, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), "backwards")])),
            ("a zero-length cue", document => SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(document,
                [new(1, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), "instant")])),
            ("over-long text", document => SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(document,
                [new(1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2),
                    new string('x', SrtSubtitleImportExportLibrary.MaxTextLength + 1))])),
        ];

        foreach (var (name, call) in cases)
        {
            var doc = Document();
            string before = ManifestJson.Serialize(doc.Snapshot.Manifest);

            var result = call(doc);

            Assert.True(result is null, $"{name} was not refused");
            Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
            Assert.False(doc.CanUndo, $"{name} left a history entry");
            Assert.Null(doc.Snapshot.Manifest.Timeline);
        }
    }

    [Fact]
    public void ImportClampsUnusablePlacementParametersInsteadOfRefusing()
    {
        // A margin past the ceiling is clamped to it rather than refusing the whole file.
        var doc = Document();
        var clamped = Import(doc, [new(1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "Clamp")],
            bottomMarginFrac: 5);
        Assert.NotNull(clamped);
        var layer = Layer(doc, clamped!.LayerIds[0]);
        Assert.Equal(Height - Height * SrtSubtitleImportExportLibrary.MaxBottomMarginFraction,
            layer.Transform.Origin.Y + layer.Transform.Size.Height, 6);

        // A type size past the ceiling is clamped too, and then shrunk to the safe area.
        var typeDoc = Document();
        var type = Import(typeDoc, [new(1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "Clamp")],
            fontSizePx: 10_000);
        Assert.NotNull(type);
        Assert.InRange(Layer(typeDoc, type!.LayerIds[0]).Text!.FontSize, SrtSubtitleImportExportLibrary.MinFontSizePx,
            SrtSubtitleImportExportLibrary.MaxFontSizePx);

        // A parameter that is not a number falls back to the library's own default.
        var fallbackDoc = Document();
        var fallback = Import(fallbackDoc, [new(1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "Clamp")],
            bottomMarginFrac: double.NaN, fontSizePx: double.NaN);
        Assert.NotNull(fallback);
        Assert.Equal(SrtSubtitleImportExportLibrary.DefaultFontSizePx,
            Layer(fallbackDoc, fallback!.LayerIds[0]).Text!.FontSize, 6);
    }

    // --- exporting from the timeline ---

    [Fact]
    public void ExportReadsTextLayersInStartOrderAndRoundTripsThroughTheFormats()
    {
        var doc = TimedDocument(framesPerSecond: 30, durationFrames: 600);
        var imported = SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(doc,
        [
            new(1, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(5), "later"),
            new(2, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "first"),
        ]);
        Assert.NotNull(imported);

        var cues = SrtSubtitleImportExportLibrary.ExportTextLayersToCues(doc.Snapshot);

        Assert.Equal(2, cues.Count);
        // The cues come back in start order and renumbered, whatever order they were authored in.
        Assert.Equal(1, cues[0].Index);
        Assert.Equal("first", cues[0].Text);
        Assert.Equal(TimeSpan.FromSeconds(1), cues[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(2), cues[0].End);
        Assert.Equal(2, cues[1].Index);
        Assert.Equal("later", cues[1].Text);
        Assert.Equal(TimeSpan.FromSeconds(4), cues[1].Start);
        Assert.Equal(TimeSpan.FromSeconds(5), cues[1].End);

        foreach (var (format, parsed) in new (string Format, IReadOnlyList<SubtitleCue> Parsed)[]
                 {
                     ("srt", SrtSubtitleImportExportLibrary.ParseSrt(SrtSubtitleImportExportLibrary.FormatSrt(cues))),
                     ("vtt", SrtSubtitleImportExportLibrary.ParseVtt(SrtSubtitleImportExportLibrary.FormatVtt(cues))),
                 })
        {
            Assert.Equal(cues.Count, parsed.Count);
            for (int index = 0; index < cues.Count; index++)
            {
                Assert.True(cues[index].Start == parsed[index].Start, $"{format} start {index} did not round trip");
                Assert.True(cues[index].End == parsed[index].End, $"{format} end {index} did not round trip");
                Assert.Equal(cues[index].Text, parsed[index].Text);
            }
        }
    }

    [Fact]
    public void ExportSkipsHiddenLayersAndPlacesAnUntrackedLineOnTheWholeDocument()
    {
        var doc = TimedDocument(framesPerSecond: 24, durationFrames: 240);
        var clipped = doc.AddTextLayer(Style("clipped"), new PointD(0, 0))!;
        var hidden = doc.AddTextLayer(Style("hidden"), new PointD(0, 0))!;
        hidden.IsVisible = false;
        doc.AddTextLayer(Style("untracked"), new PointD(0, 0));
        Assert.True(doc.SetAnimationClip(clipped.Id, 48, 96));

        var cues = SrtSubtitleImportExportLibrary.ExportTextLayersToCues(doc.Snapshot);

        Assert.Equal(2, cues.Count);
        // The untracked line covers the whole 240-frame document, so it starts first.
        Assert.Equal("untracked", cues[0].Text);
        Assert.Equal(TimeSpan.Zero, cues[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(10), cues[0].End);
        // The clipped line sits exactly on its own 48..96 frames at 24 fps.
        Assert.Equal("clipped", cues[1].Text);
        Assert.Equal(TimeSpan.FromSeconds(2), cues[1].Start);
        Assert.Equal(TimeSpan.FromSeconds(4), cues[1].End);
        Assert.Equal("hidden", hidden.Text!.Content);
    }

    [Fact]
    public void ExportFindsNoCuesInADocumentWithoutTextLayers()
    {
        var doc = Document();
        Assert.Empty(SrtSubtitleImportExportLibrary.ExportTextLayersToCues(doc.Snapshot));

        doc.AddTextLayer(Style("still title"), new PointD(0, 0));
        var cue = Assert.Single(SrtSubtitleImportExportLibrary.ExportTextLayersToCues(doc.Snapshot));
        // An untimed document has no timeline, so its text is placed at the library's own default span.
        Assert.Equal(TimeSpan.Zero, cue.Start);
        Assert.Equal(
            TimeSpan.FromSeconds((double)SrtSubtitleImportExportLibrary.DefaultTimelineFrames
                / SrtSubtitleImportExportLibrary.DefaultFramesPerSecond),
            cue.End);
    }

    // ---- helpers ----

    private static EditorDocument Document() => EditorDocument.Create(Width, Height);

    private static EditorDocument TimedDocument(int framesPerSecond = 30, int durationFrames = 180)
    {
        var doc = EditorDocument.Create(Width, Height);
        Assert.True(doc.SetAnimationSettings(durationFrames, framesPerSecond, loop: true));
        return doc;
    }

    private static LayerTextStyle Style(string content) => new()
    {
        Content = content,
        FontName = SrtSubtitleImportExportLibrary.DefaultFontName,
        FontSize = 36,
        Alignment = TextAlignment.Center,
        Tracking = 0,
        Red = 1,
        Green = 1,
        Blue = 1,
    };

    /// <summary>An import at the library's own defaults unless a test asks for another margin or type size.</summary>
    private static SubtitleImportResult? Import(EditorDocument doc, IReadOnlyList<SubtitleCue> cues,
        double bottomMarginFrac = SrtSubtitleImportExportLibrary.DefaultBottomMarginFraction,
        double fontSizePx = SrtSubtitleImportExportLibrary.DefaultFontSizePx) =>
        SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(doc, cues, bottomMarginFrac, fontSizePx);

    private static ProjectLayerRecord Layer(EditorDocument doc, Guid id) =>
        doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == id);

    private static LayerAnimationTrack Track(EditorDocument doc, Guid layerId) =>
        doc.Snapshot.Manifest.Timeline!.Tracks.Single(track => track.LayerId == layerId);

    private static void AssertVisibleAt(EditorDocument doc, Guid layerId, int frame) =>
        Assert.True(AnimationEvaluator.Evaluate(doc.Snapshot, frame).Manifest.Layers.Single(layer => layer.Id == layerId)
            .IsVisible, $"layer {layerId} is not visible on frame {frame}");

    private static void AssertHiddenAt(EditorDocument doc, Guid layerId, int frame) =>
        Assert.False(AnimationEvaluator.Evaluate(doc.Snapshot, frame).Manifest.Layers.Single(layer => layer.Id == layerId)
            .IsVisible, $"layer {layerId} leaks onto frame {frame}");

    /// <summary>
    /// One Undo restores exactly the manifest the import started from and steps back exactly one history entry,
    /// which is what proves the whole batch published as a single step.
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
