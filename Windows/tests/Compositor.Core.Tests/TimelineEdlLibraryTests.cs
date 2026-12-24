using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The edit list engine, measured on the two documents it exists to produce. Timecode round trips
/// frame for frame at 24, 30 and 60 fps; a multi-shot timeline exports numbered CMX 3600 events whose
/// columns and record timecodes match what Premiere Pro, DaVinci Resolve and After Effects expect, and
/// reads back to the same shots; the CSV cut sheet survives names with commas and quotes; and a project
/// with no timeline, no tracks or no picture clips exports an empty document instead of failing.
/// </summary>
public sealed class TimelineEdlLibraryTests
{
    // ---- timecode ----

    [Theory]
    [InlineData(24, 0, "00:00:00:00")]
    [InlineData(24, 23, "00:00:00:23")]
    [InlineData(24, 24, "00:00:01:00")]
    [InlineData(24, 60 * 24, "00:01:00:00")]
    [InlineData(24, 3600 * 24, "01:00:00:00")]
    [InlineData(30, 29, "00:00:00:29")]
    [InlineData(30, 30, "00:00:01:00")]
    [InlineData(30, 60 * 30, "00:01:00:00")]
    [InlineData(60, 59, "00:00:00:59")]
    [InlineData(60, 60, "00:00:01:00")]
    [InlineData(60, 60 * 60, "00:01:00:00")]
    [InlineData(60, 3600 * 60, "01:00:00:00")]
    public void TimecodePrintsEachFieldAtItsOwnBoundary(int fps, int frame, string expected) =>
        Assert.Equal(expected, TimelineEdlLibrary.FormatTimecode(frame, fps));

    [Theory]
    [InlineData(24)]
    [InlineData(30)]
    [InlineData(60)]
    public void TimecodeRoundTripsExactlyAtEveryRate(int fps)
    {
        // Every frame of the first four seconds: a second boundary at every rate, and the frame field
        // that a wrong modulus would carry into the next second.
        for (int frame = 0; frame <= fps * 4; frame++)
            Assert.Equal(frame, TimelineEdlLibrary.ParseTimecode(TimelineEdlLibrary.FormatTimecode(frame, fps), fps));

        // A whole day of frames, sampled evenly: the hour, minute and second fields all have to come
        // back exactly, so a mis-multiplied field is caught far from zero.
        int day = fps * 3600 * 24;
        for (int frame = day - 1; frame > 0; frame -= fps + 1)
            Assert.Equal(frame, TimelineEdlLibrary.ParseTimecode(TimelineEdlLibrary.FormatTimecode(frame, fps), fps));
        Assert.Equal(day - 1, TimelineEdlLibrary.ParseTimecode(TimelineEdlLibrary.FormatTimecode(day - 1, fps), fps));

        // The widest hour field non-drop timecode can print, and its last frame.
        int lastHour = 99 * 3600 * fps + 59 * 60 * fps + 59 * fps + (fps - 1);
        Assert.Equal("99:59:59:" + (fps - 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture),
            TimelineEdlLibrary.FormatTimecode(lastHour, fps));
        Assert.Equal(lastHour, TimelineEdlLibrary.ParseTimecode(TimelineEdlLibrary.FormatTimecode(lastHour, fps), fps));
    }

    [Fact]
    public void TimecodeParsesTheDropFrameSeparatorForTheSameDigits()
    {
        Assert.Equal(30, TimelineEdlLibrary.ParseTimecode("00:00:01;00", 30));
        Assert.Equal(30, TimelineEdlLibrary.ParseTimecode(" 00:00:01:00 ", 30));
    }

    [Fact]
    public void TimecodeRefusesWhatItCannotRepresent()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TimelineEdlLibrary.FormatTimecode(-1, 24));
        Assert.Throws<ArgumentOutOfRangeException>(() => TimelineEdlLibrary.FormatTimecode(0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => TimelineEdlLibrary.FormatTimecode(0, TimelineEdlLibrary.MaxFramesPerSecond + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => TimelineEdlLibrary.FormatTimecode(100 * 3600 * 24, 24));

        Assert.Throws<ArgumentNullException>(() => TimelineEdlLibrary.ParseTimecode(null!, 24));
        Assert.Throws<ArgumentOutOfRangeException>(() => TimelineEdlLibrary.ParseTimecode("00:00:00:00", 0));
        Assert.Throws<FormatException>(() => TimelineEdlLibrary.ParseTimecode("00:00:00", 24));
        Assert.Throws<FormatException>(() => TimelineEdlLibrary.ParseTimecode("00:00:00:00:00", 24));
        Assert.Throws<FormatException>(() => TimelineEdlLibrary.ParseTimecode("00:60:00:00", 24));
        Assert.Throws<FormatException>(() => TimelineEdlLibrary.ParseTimecode("00:00:60:00", 24));
        // The frame field has to stay inside its own second: 24 is a minute's worth of frames, not a frame.
        Assert.Throws<FormatException>(() => TimelineEdlLibrary.ParseTimecode("00:00:00:24", 24));
        Assert.Throws<FormatException>(() => TimelineEdlLibrary.ParseTimecode("aa:00:00:00", 24));
        Assert.Throws<FormatException>(() => TimelineEdlLibrary.ParseTimecode("00:00:00:-1", 24));
    }

    // ---- CMX 3600 ----

    [Fact]
    public void CmxEdlNumbersEveryCutAndKeepsTheFixedColumns()
    {
        var snapshot = Timeline(24, 120,
            new Shot("Wide", 0, 48),
            new Shot("Close Up", 48, 89),
            new Shot("INSERT", 89, 120));

        string edl = TimelineEdlLibrary.ExportCmx3600Edl(snapshot);
        string[] lines = edl.Split("\r\n", StringSplitOptions.None);

        Assert.Equal("TITLE:   COMPOSITOR_TIMELINE", lines[0]);
        Assert.Equal("FCM: NON-DROP FRAME", lines[1]);
        Assert.Equal(string.Empty, lines[2]);

        // Number, reel, picture track, cut, source in, source out, record in, record out, then the clip
        // comment. The event columns are the ones the format fixes, not whitespace between words.
        Assert.Equal("001  WIDE     V     C        00:00:00:00 00:00:02:00 00:00:00:00 00:00:02:00", lines[3]);
        Assert.Equal("* FROM CLIP NAME: Wide", lines[4]);
        Assert.Equal("002  CLOSEUP  V     C        00:00:02:00 00:00:03:17 00:00:02:00 00:00:03:17", lines[5]);
        Assert.Equal("* FROM CLIP NAME: Close Up", lines[6]);
        Assert.Equal("003  INSERT   V     C        00:00:03:17 00:00:05:00 00:00:03:17 00:00:05:00", lines[7]);
        Assert.Equal("* FROM CLIP NAME: INSERT", lines[8]);
        Assert.Equal(10, lines.Length);

        foreach (string line in new[] { lines[3], lines[5], lines[7] })
        {
            Assert.Equal(76, line.Length);
            Assert.Equal('V', line[14]);
            Assert.Equal('C', line[20]);
            Assert.Equal("00:", line[29..32]);
        }
    }

    [Fact]
    public void CmxEdlTitleFallsBackAndStaysOnOneComment()
    {
        var snapshot = Timeline(30, 60, new Shot("Only", 0, 60));

        Assert.StartsWith("TITLE:   COMPOSITOR_TIMELINE\r\n", TimelineEdlLibrary.ExportCmx3600Edl(snapshot));
        Assert.StartsWith("TITLE:   COMPOSITOR_TIMELINE\r\n", TimelineEdlLibrary.ExportCmx3600Edl(snapshot, "   "));
        string titled = TimelineEdlLibrary.ExportCmx3600Edl(snapshot, "  Opening, Take 3\r\nRev 2  ");
        Assert.StartsWith("TITLE:   Opening, Take 3  Rev 2\r\n", titled);
    }

    [Fact]
    public void CmxEdlReadsBackToTheShotsItWrote()
    {
        var snapshot = Timeline(24, 144,
            new Shot("Opening", 0, 48),
            new Shot("Interview", 72, 120, MediaName: "A001_C003.mp4"));

        var shots = TimelineEdlLibrary.ExtractShots(snapshot);
        // The picture stops between the two clips, so the gap is an explicit black event, and the two
        // leading and trailing gaps keep the record contiguous from frame zero.
        Assert.Equal(4, shots.Count);
        Assert.Equal(new[] { "Opening", "BLACK", "Interview", "BLACK" }, shots.Select(shot => shot.ClipName).ToArray());
        Assert.Equal(new[] { "OPENING", "BL", "A001C003", "BL" }, shots.Select(shot => shot.Reel).ToArray());
        Assert.Equal(48, shots[0].DurationFrames);
        Assert.Equal(24, shots[1].DurationFrames);
        Assert.Equal("A001_C003.mp4", shots[2].SourceFile);
        Assert.Equal("00:00:03:00", shots[2].RecordIn);
        Assert.Equal("00:00:05:00", shots[2].RecordOut);

        string edl = TimelineEdlLibrary.ExportCmx3600Edl(snapshot);
        var parsed = TimelineEdlLibrary.ParseCmx3600Edl(edl, 24);
        Assert.Equal(shots, parsed);
    }

    [Fact]
    public void CmxEdlPlacesEachShotByItsRecordTimecodeAndSkipsAudioEvents()
    {
        // A hand-written list cuts from a source hour, so the source pair and the record pair differ:
        // only the record pair says where the shot sits on the destination timeline. The audio event
        // and its comment must not touch the picture event above it.
        const string edl = "TITLE:   HAND_WRITTEN\r\n"
            + "FCM: NON-DROP FRAME\r\n"
            + "\r\n"
            + "001  SHOT1    V     C        01:00:00:00 01:00:02:00 00:00:01:00 00:00:03:00\r\n"
            + "* FROM CLIP NAME: Wide\r\n"
            + "002  SHOT2    V     C        01:00:03:00 01:00:04:12 00:00:03:00 00:00:04:12\r\n"
            + "* FROM CLIP NAME: Close\r\n"
            + "003  SCORE    A     C        00:00:00:00 00:00:05:00 00:00:04:12 00:00:09:12\r\n"
            + "* FROM CLIP NAME: Score\r\n"
            + "004  SHOT3    V     C        01:00:04:12 01:00:05:00 00:00:04:12 00:00:05:00\r\n"
            + "* FROM CLIP NAME: Insert\r\n";

        var shots = TimelineEdlLibrary.ParseCmx3600Edl(edl, 24);

        Assert.Equal(3, shots.Count);
        Assert.Equal(("Wide", 24, 72), (shots[0].ClipName, shots[0].StartFrame, shots[0].EndFrame));
        Assert.Equal(("Close", 72, 108), (shots[1].ClipName, shots[1].StartFrame, shots[1].EndFrame));
        Assert.Equal(("Insert", 108, 120), (shots[2].ClipName, shots[2].StartFrame, shots[2].EndFrame));
    }

    // ---- CSV ----

    [Fact]
    public void CutSheetCsvRoundTripsExactlyIncludingQuotedNames()
    {
        var snapshot = Timeline(30, 180,
            new Shot("Wide, A", 0, 45),
            new Shot("Take \"2\"", 45, 120, MediaName: "A002_C010.mov"),
            new Shot("Insert", 150, 180));

        var shots = TimelineEdlLibrary.ExtractShots(snapshot);
        string csv = TimelineEdlLibrary.ExportCutSheetCsv(snapshot);

        Assert.StartsWith(TimelineEdlLibrary.CutSheetCsvHeader + "\r\n", csv);
        Assert.Contains("\"Wide, A\"", csv);
        Assert.Contains("\"Take \"\"2\"\"\"", csv);

        var parsed = TimelineEdlLibrary.ParseCutSheetCsv(csv);
        Assert.Equal(shots, parsed);
        Assert.Equal("Take \"2\"", parsed[1].ClipName);
        Assert.Equal("A002_C010.mov", parsed[1].SourceFile);
        Assert.Equal("00:00:01:15", parsed[1].RecordIn);
        Assert.Equal("00:00:04:00", parsed[1].RecordOut);
    }

    [Fact]
    public void CutSheetCsvAcceptsReorderedAndExtraColumns()
    {
        var snapshot = Timeline(24, 48, new Shot("Opening", 0, 24), new Shot("Closing", 24, 48));
        var expected = TimelineEdlLibrary.ExtractShots(snapshot);

        string csv = "Clip,Shot,EndFrame,Reel,StartFrame,FramesPerSecond,Note\r\n"
            + "Opening,1,24,OPENING,0,24,director's pick\r\n"
            + "Closing,2,48,CLOSING,24,24,\r\n";

        Assert.Equal(expected, TimelineEdlLibrary.ParseCutSheetCsv(csv));
    }

    [Fact]
    public void CutSheetParsingRefusesContradictoryRows()
    {
        Assert.Throws<ArgumentNullException>(() => TimelineEdlLibrary.ParseCutSheetCsv(null!));
        // No frame rate column at all.
        Assert.Throws<FormatException>(() => TimelineEdlLibrary.ParseCutSheetCsv("Shot,Reel,Clip\r\n1,AX,Only\r\n"));
        // An empty range.
        Assert.Throws<FormatException>(() => TimelineEdlLibrary.ParseCutSheetCsv(
            TimelineEdlLibrary.CutSheetCsvHeader + "\r\n1,BL,BLACK,,5,5,0,24,00:00:00:00,00:00:00:00\r\n"));
        // A record timecode that names a different frame than the numeric columns.
        Assert.Throws<FormatException>(() => TimelineEdlLibrary.ParseCutSheetCsv(
            TimelineEdlLibrary.CutSheetCsvHeader + "\r\n1,BL,BLACK,,0,48,48,24,00:00:00:01,00:00:02:00\r\n"));
        // A duration that disagrees with the range.
        Assert.Throws<FormatException>(() => TimelineEdlLibrary.ParseCutSheetCsv(
            TimelineEdlLibrary.CutSheetCsvHeader + "\r\n1,BL,BLACK,,0,48,47,24,00:00:00:00,00:00:02:00\r\n"));
        // A reel wider than the CMX 3600 field.
        Assert.Throws<FormatException>(() => TimelineEdlLibrary.ParseCutSheetCsv(
            TimelineEdlLibrary.CutSheetCsvHeader + "\r\n1,TOOLONGREEL,BLACK,,0,48,48,24,00:00:00:00,00:00:02:00\r\n"));
    }

    // ---- shot extraction ----

    [Fact]
    public void EachShotIsNamedAfterThePictureClipThatStartedLast()
    {
        var snapshot = Timeline(24, 120,
            new Shot("Backdrop", 0, 120),
            new Shot("Wide", 0, 48),
            new Shot("Close", 48, 120));

        var shots = TimelineEdlLibrary.ExtractShots(snapshot);

        Assert.Equal(new[] { "Wide", "Close" }, shots.Select(shot => shot.ClipName).ToArray());
        Assert.Equal(new[] { "1,0,48", "2,48,120" }, shots.Select(shot => $"{shot.Number},{shot.StartFrame},{shot.EndFrame}").ToArray());
    }

    [Fact]
    public void AudioOnlyClipsDoNotCreatePictureCuts()
    {
        var snapshot = Timeline(24, 120,
            new Shot("Score", 0, 120, MediaName: "score.mp3", AudioOnly: true));

        Assert.Empty(TimelineEdlLibrary.ExtractShots(snapshot));
        Assert.Equal("TITLE:   COMPOSITOR_TIMELINE\r\nFCM: NON-DROP FRAME\r\n\r\n",
            TimelineEdlLibrary.ExportCmx3600Edl(snapshot));
    }

    [Fact]
    public void EmptyTimelineExportsHeadersAndParsesBackEmpty()
    {
        var still = EditorDocument.Create(32, 24).Snapshot;
        var noTracks = Snapshot(24, 120);
        var noDuration = Snapshot(24, 0);

        foreach (var snapshot in new[] { still, noTracks, noDuration })
        {
            Assert.Empty(TimelineEdlLibrary.ExtractShots(snapshot));
            Assert.Equal("TITLE:   COMPOSITOR_TIMELINE\r\nFCM: NON-DROP FRAME\r\n\r\n",
                TimelineEdlLibrary.ExportCmx3600Edl(snapshot));
            Assert.Equal(TimelineEdlLibrary.CutSheetCsvHeader + "\r\n", TimelineEdlLibrary.ExportCutSheetCsv(snapshot));
            Assert.Empty(TimelineEdlLibrary.ParseCmx3600Edl(TimelineEdlLibrary.ExportCmx3600Edl(snapshot), 24));
            Assert.Empty(TimelineEdlLibrary.ParseCutSheetCsv(TimelineEdlLibrary.ExportCutSheetCsv(snapshot)));
        }

        Assert.Empty(TimelineEdlLibrary.ParseCutSheetCsv(string.Empty));
        Assert.Empty(TimelineEdlLibrary.ParseCutSheetCsv("  \r\n"));
        Assert.Throws<ArgumentNullException>(() => TimelineEdlLibrary.ExportCmx3600Edl(null!));
        Assert.Throws<ArgumentNullException>(() => TimelineEdlLibrary.ExportCutSheetCsv(null!));
        Assert.Throws<ArgumentNullException>(() => TimelineEdlLibrary.ExtractShots(null!));
    }

    // ---- fixtures ----

    private sealed record Shot(string Name, int InFrame, int OutFrame, string? MediaName = null, bool AudioOnly = false);

    /// <summary>
    /// A manifest-only project whose tracks are the shots given: each layer is named by its shot and a
    /// clip with a media name is cut from an asset, so the exporter sees the same shape a saved package
    /// would hold without encoding a single pixel.
    /// </summary>
    private static ProjectSnapshot Timeline(int fps, int durationFrames, params Shot[] shots)
    {
        var layers = new List<ProjectLayerRecord>();
        var tracks = new List<LayerAnimationTrack>();
        var media = new List<ProjectMediaAsset>();

        foreach (var shot in shots)
        {
            var id = Guid.NewGuid();
            layers.Add(new ProjectLayerRecord
            {
                Id = id,
                Name = shot.Name,
                IsVisible = true,
                Transform = new LayerTransform(),
                ImageFile = ProjectValidator.Uuid(id) + ".png",
            });
            var track = new LayerAnimationTrack { LayerId = id, InFrame = shot.InFrame, OutFrame = shot.OutFrame };
            if (shot.MediaName is { } mediaName)
            {
                var asset = new ProjectMediaAsset
                {
                    Id = Guid.NewGuid(),
                    Name = mediaName,
                    Extension = Path.GetExtension(mediaName),
                    DurationTicks = TimeSpan.TicksPerMinute,
                    HasVideo = !shot.AudioOnly,
                    HasAudio = true,
                    Width = shot.AudioOnly ? 0 : 1920,
                    Height = shot.AudioOnly ? 0 : 1080,
                };
                media.Add(asset);
                track.Media = new MediaClip { AssetId = asset.Id, AudioOnly = shot.AudioOnly };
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

    /// <summary>A project whose timeline holds its duration and rate but no clips at all.</summary>
    private static ProjectSnapshot Snapshot(int fps, int durationFrames) => new()
    {
        Manifest = new ProjectManifest
        {
            DocumentId = Guid.NewGuid(),
            Width = 64,
            Height = 36,
            Layers = [],
            Timeline = new ProjectTimeline { DurationFrames = durationFrames, FramesPerSecond = fps, Tracks = [] },
        },
        Images = new Dictionary<Guid, Surface>(),
        Masks = new Dictionary<Guid, MaskSurface>(),
    };
}
