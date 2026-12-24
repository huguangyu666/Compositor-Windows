using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The chapter and table-of-contents engine, measured on the four documents it exists to produce. A
/// timeline's top-level visible layer cuts become non-overlapping chapters covering the whole duration,
/// with hidden, nested, adjustment and audio-only layers never opening one; the YouTube/Bilibili list
/// prints <c>MM:SS</c> and switches to <c>HH:MM:SS</c> at the hour; the FFmpeg document carries the
/// <c>;FFMETADATA1</c> header, a millisecond time base and escaped titles; and a pasted description reads
/// back to the chapters it was written from, tolerating the clocks people actually type.
/// </summary>
public sealed class ChapterMarkerAndTocLibraryTests
{
    // ---- automatic detection ----

    [Fact]
    public void DetectionListsEveryTopLevelCutAsAChapter()
    {
        var snapshot = Timeline(24, 240,
            Shot("Opening", 0, 96),
            Shot("Demo", 96, 192),
            Shot("Outro", 192, 240));

        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot);

        Assert.Equal(3, chapters.Count);
        Assert.Equal(new ChapterMarker(0, 96, "Opening"), chapters[0]);
        Assert.Equal(new ChapterMarker(96, 192, "Demo"), chapters[1]);
        Assert.Equal(new ChapterMarker(192, 240, "Outro"), chapters[2]);
    }

    [Fact]
    public void DetectedChaptersAreSortedCoverTheTimelineAndNeverOverlap()
    {
        // The tracks arrive out of order, so ordering has to come from the frames, not the list.
        var snapshot = Timeline(24, 200,
            Shot("Third", 150, 200),
            Shot("First", 0, 60),
            Shot("Second", 60, 150));

        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot);

        Assert.Equal(3, chapters.Count);
        Assert.Equal(0, chapters[0].StartFrame);
        Assert.Equal(200, chapters[^1].EndFrame);
        for (int index = 0; index < chapters.Count; index++)
        {
            Assert.True(chapters[index].IsTimed);
            Assert.True(chapters[index].DurationFrames > 0);
            if (index > 0) Assert.Equal(chapters[index - 1].EndFrame, chapters[index].StartFrame);
        }
    }

    [Fact]
    public void DetectionFoldsStartsCloserThanTheMinimumIntoOneChapter()
    {
        // The lower third starts ten frames after the demo does: one section, not two chapters.
        var snapshot = Timeline(24, 240,
            Shot("Opening", 0, 100),
            Shot("Demo", 100, 240),
            Shot("Lower third", 110, 240));

        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot);

        Assert.Equal(2, chapters.Count);
        Assert.Equal(new ChapterMarker(0, 100, "Opening"), chapters[0]);
        Assert.Equal(new ChapterMarker(100, 240, "Demo"), chapters[1]);
    }

    [Fact]
    public void DetectionKeepsEveryBoundaryWhenTheMinimumIsZero()
    {
        var snapshot = Timeline(24, 240,
            Shot("A", 0, 100),
            Shot("B", 100, 200),
            Shot("C", 105, 240));

        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot, minChapterFrames: 0);

        Assert.Equal(3, chapters.Count);
        Assert.Equal(new ChapterMarker(0, 100, "A"), chapters[0]);
        Assert.Equal(new ChapterMarker(100, 105, "B"), chapters[1]);
        Assert.Equal(new ChapterMarker(105, 240, "C"), chapters[2]);
    }

    [Fact]
    public void DetectionFoldsATrailingChapterShorterThanTheMinimum()
    {
        var snapshot = Timeline(24, 100,
            Shot("Opening", 0, 100),
            Shot("Stinger", 90, 100));

        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot);

        var chapter = Assert.Single(chapters);
        Assert.Equal(new ChapterMarker(0, 100, "Opening"), chapter);
    }

    [Fact]
    public void DetectionIgnoresAHiddenLayer()
    {
        var snapshot = Timeline(24, 200,
            Shot("Opening", 0, 100),
            Hidden("Secret", 50, 150),
            Shot("Ending", 150, 200));

        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot);

        Assert.Equal(2, chapters.Count);
        Assert.Equal(new ChapterMarker(0, 150, "Opening"), chapters[0]);
        Assert.Equal(new ChapterMarker(150, 200, "Ending"), chapters[1]);
    }

    [Fact]
    public void DetectionIgnoresALayerInsideAGroup()
    {
        var snapshot = Timeline(24, 200,
            Shot("Opening", 0, 200),
            Inner("Inside the folder", 100, 200));

        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot);

        var chapter = Assert.Single(chapters);
        Assert.Equal(new ChapterMarker(0, 200, "Opening"), chapter);
    }

    [Fact]
    public void DetectionIgnoresAnAdjustmentLayer()
    {
        var snapshot = Timeline(24, 200,
            Shot("Opening", 0, 200),
            Grade(100, 200));

        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot);

        var chapter = Assert.Single(chapters);
        Assert.Equal(new ChapterMarker(0, 200, "Opening"), chapter);
    }

    [Fact]
    public void DetectionIgnoresAnAudioOnlyTrack()
    {
        var snapshot = Timeline(24, 200,
            Shot("Opening", 0, 200),
            Music(100, 200));

        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot);

        var chapter = Assert.Single(chapters);
        Assert.Equal(new ChapterMarker(0, 200, "Opening"), chapter);
    }

    [Fact]
    public void DetectionIgnoresALayerWithNoTrack()
    {
        var snapshot = Timeline(24, 200,
            Shot("Opening", 0, 200),
            Still("A cover that is on the canvas but not on the timeline"));

        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot);

        var chapter = Assert.Single(chapters);
        Assert.Equal(new ChapterMarker(0, 200, "Opening"), chapter);
    }

    [Fact]
    public void DetectionNamesAChapterAfterTheTopmostLayerStartingThere()
    {
        // Layers draw bottom to top in manifest order, so the later one is the one on top.
        var snapshot = Timeline(24, 200,
            Shot("Bottom", 0, 200),
            Shot("Top", 0, 200));

        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot);

        var chapter = Assert.Single(chapters);
        Assert.Equal("Top", chapter.Title);
    }

    [Fact]
    public void DetectionWritesAChapterNumberWhenNoLayerNamesTheSection()
    {
        var snapshot = Timeline(24, 200, Shot("", 0, 200));

        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot);

        var chapter = Assert.Single(chapters);
        Assert.Equal("Chapter 1", chapter.Title);
    }

    [Fact]
    public void DetectionKeepsAChapterTitleOnOneLine()
    {
        var snapshot = Timeline(24, 200, Shot("Opening\nNight", 0, 200));

        var chapters = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot);

        var chapter = Assert.Single(chapters);
        Assert.Equal("Opening Night", chapter.Title);
    }

    [Fact]
    public void DetectionReturnsNothingWhenTheTimelineHasNoPictureToCut()
    {
        Assert.Empty(ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(Empty()));
        Assert.Empty(ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(Empty(
            new ProjectTimeline { DurationFrames = 0, FramesPerSecond = 24, Tracks = [] })));
        Assert.Empty(ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(Empty(
            new ProjectTimeline { DurationFrames = 100, FramesPerSecond = 24, Tracks = [] })));
        Assert.Empty(ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(
            Timeline(24, 100, Hidden("Secret", 0, 100))));
    }

    [Fact]
    public void DetectionRefusesAParameterItCannotUse()
    {
        var snapshot = Timeline(24, 200, Shot("Opening", 0, 200));

        Assert.Throws<ArgumentNullException>(() => ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(null!));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot, minChapterFrames: -1));
        Assert.Throws<InvalidOperationException>(
            () => ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(Timeline(0, 100, Shot("Opening", 0, 100))));
        Assert.Throws<InvalidOperationException>(() => ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(
            Timeline(ChapterMarkerAndTocLibrary.MaxFramesPerSecond + 1, 100, Shot("Opening", 0, 100))));
    }

    // ---- the YouTube and Bilibili list ----

    [Theory]
    [InlineData(24d, 0, "00:00")]
    [InlineData(24d, 24, "00:01")]
    [InlineData(24d, 1440, "01:00")]
    [InlineData(24d, 86376, "59:59")]
    [InlineData(24d, 86400, "01:00:00")]
    [InlineData(30d, 1800, "01:00")]
    [InlineData(60d, 3600, "01:00")]
    [InlineData(60d, 216000, "01:00:00")]
    [InlineData(23.976d, 24, "00:01")]
    [InlineData(1d, 59, "00:59")]
    [InlineData(1d, 60, "01:00")]
    public void TimestampPrintsTheClockEachPlatformAccepts(double fps, int frame, string expected) =>
        Assert.Equal(expected, ChapterMarkerAndTocLibrary.FormatTimestamp(frame, fps));

    [Fact]
    public void TimestampRoundsAChapterStartToTheNearestSecond()
    {
        // 0.458 s is closer to zero, 0.5 s and 0.542 s are closer to one.
        Assert.Equal("00:00", ChapterMarkerAndTocLibrary.FormatTimestamp(11, 24));
        Assert.Equal("00:01", ChapterMarkerAndTocLibrary.FormatTimestamp(12, 24));
        Assert.Equal("00:01", ChapterMarkerAndTocLibrary.FormatTimestamp(13, 24));
        Assert.Equal("00:01", ChapterMarkerAndTocLibrary.FormatTimestamp(35, 24));
        Assert.Equal("00:02", ChapterMarkerAndTocLibrary.FormatTimestamp(36, 24));
    }

    [Fact]
    public void YouTubeListWritesOneChapterPerLineWithCrlfEndings()
    {
        IReadOnlyList<ChapterMarker> chapters =
        [
            new(0, 48, "Opening"),
            new(48, 96, "The demo"),
            new(96, 120, "Outro"),
        ];

        string text = ChapterMarkerAndTocLibrary.FormatYouTubeChapters(chapters, 24);

        Assert.Equal("00:00 Opening\r\n00:02 The demo\r\n00:04 Outro\r\n", text);
    }

    [Fact]
    public void YouTubeListSwitchesToHoursPastTheFirstOne()
    {
        IReadOnlyList<ChapterMarker> chapters =
        [
            new(0, 3600 * 24, "Opening"),
            new(3600 * 24, 3660 * 24, "An hour in"),
        ];

        string text = ChapterMarkerAndTocLibrary.FormatYouTubeChapters(chapters, 24);

        Assert.Equal("00:00 Opening\r\n01:00:00 An hour in\r\n", text);
    }

    [Fact]
    public void YouTubeListWritesChapterNumbersForBlankTitles()
    {
        IReadOnlyList<ChapterMarker> chapters = [new(0, 48, "  "), new(48, 96, "Real")];

        string text = ChapterMarkerAndTocLibrary.FormatYouTubeChapters(chapters, 24);

        Assert.Equal("00:00 Chapter 1\r\n00:02 Real\r\n", text);
    }

    [Fact]
    public void YouTubeListIsEmptyForAnEmptyList() =>
        Assert.Equal(string.Empty, ChapterMarkerAndTocLibrary.FormatYouTubeChapters([], 24));

    [Fact]
    public void YouTubeListRefusesAListThatIsNotATableOfContents()
    {
        IReadOnlyList<ChapterMarker> outOfOrder = [new(10, 20, "Second"), new(0, 10, "First")];
        IReadOnlyList<ChapterMarker> overlapping = [new(0, 30, "First"), new(20, 40, "Second")];
        IReadOnlyList<ChapterMarker> emptySpan = [new(10, 10, "Nothing")];
        IReadOnlyList<ChapterMarker> negative = [new(-1, 10, "Before the start")];
        IReadOnlyList<ChapterMarker> repeated = [new(0, 10, "First"), new(0, 10, "Again")];
        IReadOnlyList<ChapterMarker> missing = [null!];

        Assert.Throws<ArgumentException>(() => ChapterMarkerAndTocLibrary.FormatYouTubeChapters(outOfOrder, 24));
        Assert.Throws<ArgumentException>(() => ChapterMarkerAndTocLibrary.FormatYouTubeChapters(overlapping, 24));
        Assert.Throws<ArgumentException>(() => ChapterMarkerAndTocLibrary.FormatYouTubeChapters(emptySpan, 24));
        Assert.Throws<ArgumentException>(() => ChapterMarkerAndTocLibrary.FormatYouTubeChapters(negative, 24));
        Assert.Throws<ArgumentException>(() => ChapterMarkerAndTocLibrary.FormatYouTubeChapters(repeated, 24));
        Assert.Throws<ArgumentException>(() => ChapterMarkerAndTocLibrary.FormatYouTubeChapters(missing, 24));
        Assert.Throws<ArgumentNullException>(() => ChapterMarkerAndTocLibrary.FormatYouTubeChapters(null!, 24));
    }

    // ---- the FFmpeg metadata document ----

    [Fact]
    public void FfmpegDocumentCarriesTheHeaderTheTitleAndOneBlockPerChapter()
    {
        IReadOnlyList<ChapterMarker> chapters = [new(0, 48, "Opening"), new(48, 96, "Demo")];

        string text = ChapterMarkerAndTocLibrary.FormatFfmpegMetadata(chapters, 24, "My Film");

        Assert.Equal(
            ";FFMETADATA1\r\n"
            + "title=My Film\r\n"
            + "\r\n"
            + "[CHAPTER]\r\n"
            + "TIMEBASE=1/1000\r\n"
            + "START=0\r\n"
            + "END=2000\r\n"
            + "title=Opening\r\n"
            + "\r\n"
            + "[CHAPTER]\r\n"
            + "TIMEBASE=1/1000\r\n"
            + "START=2000\r\n"
            + "END=4000\r\n"
            + "title=Demo\r\n",
            text);
    }

    [Fact]
    public void FfmpegDocumentNamesTheBlocksWithAMillisecondTimeBase()
    {
        IReadOnlyList<ChapterMarker> chapters = [new(0, 1, "One frame"), new(1, 23, "Almost a second"), new(23, 24, "Last")];

        string text = ChapterMarkerAndTocLibrary.FormatFfmpegMetadata(chapters, 24);

        // 1000 / 24 is 41.67 ms, 23 frames are 958.33 ms and a whole second is 1000 ms.
        Assert.Contains("TIMEBASE=1/1000\r\nSTART=0\r\nEND=42\r\n", text);
        Assert.Contains("START=42\r\nEND=958\r\n", text);
        Assert.Contains("START=958\r\nEND=1000\r\n", text);
        // No project title was given, so the header is followed straight by the first block.
        Assert.StartsWith(";FFMETADATA1\r\n\r\n[CHAPTER]\r\n", text);
    }

    [Fact]
    public void FfmpegDocumentEscapesTheCharactersItsOwnReaderTreatsSpecially()
    {
        IReadOnlyList<ChapterMarker> chapters = [new(0, 48, "A = B; C # D \\ E")];

        string text = ChapterMarkerAndTocLibrary.FormatFfmpegMetadata(chapters, 24);

        Assert.Contains("title=A \\= B\\; C \\# D \\\\ E\r\n", text);
    }

    [Fact]
    public void FfmpegDocumentWritesTheHeaderAloneForAnEmptyList()
    {
        Assert.Equal(";FFMETADATA1\r\n", ChapterMarkerAndTocLibrary.FormatFfmpegMetadata([], 24));
        Assert.Equal(";FFMETADATA1\r\n", ChapterMarkerAndTocLibrary.FormatFfmpegMetadata([], 24, "  "));
        Assert.Throws<ArgumentNullException>(() => ChapterMarkerAndTocLibrary.FormatFfmpegMetadata(null!, 24));
    }

    // ---- reading a pasted description back ----

    [Theory]
    [InlineData(24)]
    [InlineData(30)]
    [InlineData(60)]
    public void YouTubeListRoundTripsEveryChapterItWrote(int fps)
    {
        IReadOnlyList<ChapterMarker> chapters =
        [
            new(0, 2 * fps, "Opening"),
            new(2 * fps, 5 * fps, "First cut"),
            new(5 * fps, 10 * fps, "Second cut"),
            new(10 * fps, 12 * fps, "Ending"),
        ];

        string text = ChapterMarkerAndTocLibrary.FormatYouTubeChapters(chapters, fps);
        var parsed = ChapterMarkerAndTocLibrary.ParseYouTubeChapters(text, fps, 12 * fps);

        Assert.Equal(chapters, parsed);
    }

    [Fact]
    public void YouTubeListRoundTripsAVideoAnHourLong()
    {
        IReadOnlyList<ChapterMarker> chapters =
        [
            new(0, 3600 * 24, "Opening"),
            new(3600 * 24, 3660 * 24, "An hour in"),
            new(3660 * 24, 3700 * 24, "Ending"),
        ];

        string text = ChapterMarkerAndTocLibrary.FormatYouTubeChapters(chapters, 24);
        var parsed = ChapterMarkerAndTocLibrary.ParseYouTubeChapters(text, 24, 3700 * 24);

        Assert.Equal(chapters, parsed);
    }

    [Fact]
    public void YouTubeListParsesBackWithinHalfASecondOfWhereEachChapterStarted()
    {
        IReadOnlyList<ChapterMarker> chapters = [new(0, 9, "One"), new(47, 101, "Two"), new(143, 179, "Three"), new(179, 240, "Four")];

        var parsed = ChapterMarkerAndTocLibrary.ParseYouTubeChapters(
            ChapterMarkerAndTocLibrary.FormatYouTubeChapters(chapters, 24), 24, 240);

        Assert.Equal(chapters.Count, parsed.Count);
        for (int index = 0; index < chapters.Count; index++)
        {
            Assert.InRange(parsed[index].StartFrame, chapters[index].StartFrame - 12, chapters[index].StartFrame + 12);
            Assert.Equal(chapters[index].Title, parsed[index].Title);
        }
    }

    [Theory]
    [InlineData("00:00 Opening", 0, "Opening")]
    [InlineData("0:05 Intro", 120, "Intro")]
    [InlineData("1:05 Second part", 1560, "Second part")]
    [InlineData("01:02:03 Long one", 89352, "Long one")]
    [InlineData("- 00:00 Bulleted", 0, "Bulleted")]
    [InlineData("* 00:30 Starred", 720, "Starred")]
    [InlineData("00:10 - Dashed", 240, "Dashed")]
    [InlineData("00:10: Coloned", 240, "Coloned")]
    [InlineData("00:10| Piped", 240, "Piped")]
    [InlineData("00:10.5 Fractional", 252, "Fractional")]
    [InlineData("00:10,5 Comma", 252, "Comma")]
    [InlineData("  00:15   Spaced   out  ", 360, "Spaced out")]
    public void ParsedListReadsTheClocksPeoplePaste(string line, int frame, string title)
    {
        var chapters = ChapterMarkerAndTocLibrary.ParseYouTubeChapters(line, 24, 100_000);

        var chapter = Assert.Single(chapters);
        Assert.Equal(frame, chapter.StartFrame);
        Assert.Equal(100_000, chapter.EndFrame);
        Assert.Equal(title, chapter.Title);
    }

    [Fact]
    public void ParsedListSkipsLinesThatCarryNoClock()
    {
        const string text = "Chapters:\n"
            + "Here is a sentence, not a chapter.\n"
            + "00:60 Over a minute\n"
            + "https://example.com/00:00\n"
            + "00:00.1234 Too precise\n"
            + "00:00 Real chapter\n";

        var chapters = ChapterMarkerAndTocLibrary.ParseYouTubeChapters(text, 24, 1000);

        var chapter = Assert.Single(chapters);
        Assert.Equal(0, chapter.StartFrame);
        Assert.Equal("Real chapter", chapter.Title);
    }

    [Fact]
    public void ParsedListSortsClocksAndKeepsTheFirstWordsAtEachOne()
    {
        const string text = "01:00 Later\n00:00 Opening\n00:00 Second name for zero\n00:30 Middle\n";

        var chapters = ChapterMarkerAndTocLibrary.ParseYouTubeChapters(text, 24, 5000);

        Assert.Equal(3, chapters.Count);
        Assert.Equal(new[] { 0, 720, 1440 }, chapters.Select(chapter => chapter.StartFrame).ToArray());
        Assert.Equal("Opening", chapters[0].Title);
        Assert.Equal(720, chapters[0].EndFrame);
        Assert.Equal(1440, chapters[1].EndFrame);
        Assert.Equal(5000, chapters[2].EndFrame);
    }

    [Fact]
    public void ParsedListDropsAClockPastTheEndOfTheVideo()
    {
        // At 24 fps a hundred-frame video is 4.17 s long: 00:04 sits inside it, 00:05 does not.
        var chapters = ChapterMarkerAndTocLibrary.ParseYouTubeChapters("00:00 A\n00:04 B\n00:05 C", 24, 100);

        Assert.Equal(2, chapters.Count);
        Assert.Equal(new ChapterMarker(0, 96, "A"), chapters[0]);
        Assert.Equal(new ChapterMarker(96, 100, "B"), chapters[1]);
    }

    [Fact]
    public void ParsedListToleratesAByteOrderMarkAndCrlf()
    {
        var chapters = ChapterMarkerAndTocLibrary.ParseYouTubeChapters("\uFEFF00:00 Opening\r\n00:30 Second\r\n", 24, 1000);

        Assert.Equal(2, chapters.Count);
        Assert.Equal("Opening", chapters[0].Title);
        Assert.Equal(720, chapters[1].StartFrame);
    }

    [Fact]
    public void ParsedListIsEmptyForTextWithNoClockAtAll()
    {
        Assert.Empty(ChapterMarkerAndTocLibrary.ParseYouTubeChapters(string.Empty, 24, 1000));
        Assert.Empty(ChapterMarkerAndTocLibrary.ParseYouTubeChapters("   \r\n\r\n", 24, 1000));
        Assert.Empty(ChapterMarkerAndTocLibrary.ParseYouTubeChapters("Chapters:\r\nPart one\r\nPart two\r\n", 24, 1000));
    }

    [Fact]
    public void ParsedListRefusesAParameterItCannotUse()
    {
        Assert.Throws<ArgumentNullException>(() => ChapterMarkerAndTocLibrary.ParseYouTubeChapters(null!, 24, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChapterMarkerAndTocLibrary.ParseYouTubeChapters("00:00 A", 0, 100));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ChapterMarkerAndTocLibrary.ParseYouTubeChapters("00:00 A", 24, 0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ChapterMarkerAndTocLibrary.ParseYouTubeChapters("00:00 A", double.NaN, 100));
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(-1d)]
    [InlineData(121d)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void FormattingRefusesARateItCannotCountAt(double fps)
    {
        IReadOnlyList<ChapterMarker> chapters = [new(0, 48, "Opening")];

        Assert.Throws<ArgumentOutOfRangeException>(() => ChapterMarkerAndTocLibrary.FormatTimestamp(0, fps));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChapterMarkerAndTocLibrary.FormatYouTubeChapters(chapters, fps));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChapterMarkerAndTocLibrary.FormatFfmpegMetadata(chapters, fps));
    }

    [Fact]
    public void TimestampRefusesAFrameBeforeTheStart() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ChapterMarkerAndTocLibrary.FormatTimestamp(-1, 24));

    // ---- fixtures ----

    private sealed record Section(string Name, int InFrame, int OutFrame)
    {
        public bool Visible { get; init; } = true;
        public bool Adjustment { get; init; }
        public bool AudioOnly { get; init; }
        public bool Nested { get; init; }
        public bool Untracked { get; init; }
    }

    private static Section Shot(string name, int inFrame, int outFrame) => new(name, inFrame, outFrame);

    private static Section Hidden(string name, int inFrame, int outFrame) => Shot(name, inFrame, outFrame) with { Visible = false };

    private static Section Inner(string name, int inFrame, int outFrame) => Shot(name, inFrame, outFrame) with { Nested = true };

    private static Section Grade(int inFrame, int outFrame) => Shot("Grade", inFrame, outFrame) with { Adjustment = true };

    private static Section Music(int inFrame, int outFrame) => Shot("Score", inFrame, outFrame) with { AudioOnly = true };

    private static Section Still(string name) => Shot(name, 0, 0) with { Untracked = true };

    /// <summary>A project whose timeline is only what the test says it is.</summary>
    private static ProjectSnapshot Timeline(int fps, int durationFrames, params Section[] sections)
    {
        var layers = new List<ProjectLayerRecord>();
        var tracks = new List<LayerAnimationTrack>();
        var media = new List<ProjectMediaAsset>();
        Guid? folder = null;

        foreach (var section in sections)
        {
            var id = Guid.NewGuid();
            var layer = new ProjectLayerRecord
            {
                Id = id,
                Name = section.Name,
                IsVisible = section.Visible,
                Transform = new LayerTransform(),
                ImageFile = ProjectValidator.Uuid(id) + ".png",
            };
            if (section.Adjustment)
            {
                layer.ImageFile = null;
                layer.Adjustment = new LayerAdjustment { Kind = AdjustmentKind.HueSaturation };
            }
            if (section.Nested)
            {
                if (folder is null)
                {
                    folder = Guid.NewGuid();
                    layers.Add(new ProjectLayerRecord
                    {
                        Id = folder.Value,
                        Name = "Folder",
                        IsVisible = true,
                        IsGroup = true,
                        Transform = new LayerTransform(),
                    });
                }
                layer.ParentId = folder;
            }
            layers.Add(layer);
            if (section.Untracked) continue;

            var track = new LayerAnimationTrack { LayerId = id, InFrame = section.InFrame, OutFrame = section.OutFrame };
            if (section.AudioOnly)
            {
                var asset = new ProjectMediaAsset
                {
                    Id = Guid.NewGuid(),
                    Name = "score.mp3",
                    Extension = ".mp3",
                    DurationTicks = TimeSpan.TicksPerMinute,
                    HasAudio = true,
                };
                media.Add(asset);
                track.Media = new MediaClip { AssetId = asset.Id, AudioOnly = true };
            }
            tracks.Add(track);
        }

        return new ProjectSnapshot
        {
            Manifest = new ProjectManifest
            {
                DocumentId = Guid.NewGuid(),
                Width = 64,
                Height = 36,
                Layers = layers,
                Media = media.Count == 0 ? null : media,
                Timeline = new ProjectTimeline
                {
                    DurationFrames = durationFrames,
                    FramesPerSecond = fps,
                    Loop = false,
                    Tracks = tracks,
                },
            },
            Images = new Dictionary<Guid, Surface>(),
            Masks = new Dictionary<Guid, MaskSurface>(),
        };
    }

    /// <summary>A project with no layers at all, and the timeline the test asks for.</summary>
    private static ProjectSnapshot Empty(ProjectTimeline? timeline = null) => new()
    {
        Manifest = new ProjectManifest
        {
            DocumentId = Guid.NewGuid(),
            Width = 64,
            Height = 36,
            Layers = [],
            Timeline = timeline,
        },
        Images = new Dictionary<Guid, Surface>(),
        Masks = new Dictionary<Guid, MaskSurface>(),
    };
}
