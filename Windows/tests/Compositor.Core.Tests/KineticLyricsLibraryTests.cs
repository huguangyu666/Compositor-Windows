using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The SRT/LRC lyric reader and the MV lyric typesetter: SubRip blocks with a byte-order mark, CRLF
/// endings, multi-line bilingual captions, markup and damaged clocks; LRC metadata, repeated
/// timestamps, translations and untimed continuation lines; then the overlay itself — exact clip
/// frames at the document's own rate, smooth fade and rise keys that never leave their window, a
/// clipped shadow per line, a manifest that passes the project validator, and exactly one Undo step
/// that restores the project the import found.
/// </summary>
public sealed class KineticLyricsLibraryTests
{
    private const int Width = 640;
    private const int Height = 360;
    private const int Fps = 30;

    /// <summary>A byte-order mark, CRLF endings, an index line, and a two-line bilingual caption plus a markup line.</summary>
    private const string BilingualSrt =
        "\uFEFF1\r\n" +
        "00:00:01,000 --> 00:00:03,500\r\n" +
        "我只在乎你\r\n" +
        "I only care about you\r\n" +
        "\r\n" +
        "2\r\n" +
        "00:00:04,000 --> 00:00:06,000\r\n" +
        "<i>今夜</i> &amp; forever\r\n";

    /// <summary>A missing clock, a backwards clock, then one healthy block.</summary>
    private const string DamagedSrt =
        "1\n" +
        "00:00:xx,000 --> 00:00:02,000\n" +
        "unreadable clock\n" +
        "\n" +
        "2\n" +
        "00:00:03,000 --> 00:00:02,000\n" +
        "end before start\n" +
        "\n" +
        "3\n" +
        "00:00:05,500 --> 00:00:07,250\n" +
        "kept\n";

    /// <summary>Metadata, a bilingual pair sharing one stamp, a repeated stamp, and an untimed translation line.</summary>
    private const string SampleLrc =
        "[ti:我只在乎你]\n" +
        "[ar:邓丽君]\n" +
        "[offset:+200]\n" +
        "[00:01.00]我只在乎你\n" +
        "[00:01.00]I only care about you\n" +
        "[00:04.50]任时光匆匆流去\n" +
        "[00:08.000][00:20.500]重复副歌\n" +
        "translation of the repeated line\n";

    // --- SubRip reading ---

    [Fact]
    public void SrtReadsBilingualBlocksThroughBomMarkupAndCrlf()
    {
        var cues = KineticLyricsLibrary.ParseSrt(BilingualSrt);

        Assert.Equal(2, cues.Count);
        Assert.Equal(1.0, cues[0].StartSeconds, 6);
        Assert.Equal(3.5, cues[0].EndSeconds, 6);
        Assert.Equal("我只在乎你", cues[0].PrimaryText);
        Assert.Equal("I only care about you", cues[0].SecondaryText);
        Assert.Equal(2.5, cues[0].DurationSeconds, 6);
        // Tags and entities are stripped from the caption itself.
        Assert.Equal("今夜 & forever", cues[1].PrimaryText);
        Assert.Null(cues[1].SecondaryText);
        Assert.Equal(4.0, cues[1].StartSeconds, 6);
        Assert.Equal(6.0, cues[1].EndSeconds, 6);
    }

    [Fact]
    public void SrtSkipsDamagedBlocksAndKeepsTheHealthyOne()
    {
        var cue = Assert.Single(KineticLyricsLibrary.ParseSrt(DamagedSrt));

        Assert.Equal("kept", cue.PrimaryText);
        Assert.Equal(5.5, cue.StartSeconds, 6);
        Assert.Equal(7.25, cue.EndSeconds, 6);
    }

    [Fact]
    public void SrtAcceptsMillisecondAndShortFormsAndIgnoresTrailingCoordinates()
    {
        const string srt =
            "1\n00:00:01.250 --> 00:00:02,750 X1:120 X2:520\nshort form\n\n" +
            "2\n00:01:00,000 --> 00:01:05,000\nlong form\n";

        var cues = KineticLyricsLibrary.ParseSrt(srt);

        Assert.Equal(2, cues.Count);
        Assert.Equal(1.25, cues[0].StartSeconds, 6);
        Assert.Equal(2.75, cues[0].EndSeconds, 6);
        Assert.Equal(60.0, cues[1].StartSeconds, 6);
        Assert.Equal(65.0, cues[1].EndSeconds, 6);
    }

    [Fact]
    public void SrtParsesBlocksThatAreNotSeparatedByBlankLines()
    {
        // Some exporters glue the next cue number straight onto the previous caption.
        const string srt =
            "1\n00:00:01,000 --> 00:00:02,000\none\n" +
            "2\n00:00:03,000 --> 00:00:04,000\ntwo\n" +
            "3\n00:00:05,000 --> 00:00:06,000\nthree\n";

        var cues = KineticLyricsLibrary.ParseSrt(srt);

        Assert.Equal(3, cues.Count);
        Assert.Equal(["one", "two", "three"], cues.Select(cue => cue.PrimaryText));
        Assert.All(cues, cue => Assert.Null(cue.SecondaryText));
    }

    [Fact]
    public void BlankOrMarkupOnlyInputParsesToNothing()
    {
        Assert.Empty(KineticLyricsLibrary.ParseSrt(""));
        Assert.Empty(KineticLyricsLibrary.ParseSrt("  \r\n\r\n"));
        Assert.Empty(KineticLyricsLibrary.ParseSrt("\uFEFF\r\n\r\n"));
        Assert.Empty(KineticLyricsLibrary.ParseLrc("   "));
        Assert.Empty(KineticLyricsLibrary.ParseLrc("[ti:only metadata]\n[ar:nobody]\n"));
        Assert.Empty(KineticLyricsLibrary.Parse(""));
    }

    // --- LRC reading ---

    [Fact]
    public void LrcFoldsTranslationsMetadataAndRepeatedStampsIntoTimedCues()
    {
        var cues = KineticLyricsLibrary.ParseLrc(SampleLrc);

        Assert.Equal(4, cues.Count);
        // Two lines sharing a stamp are one bilingual cue.
        Assert.Equal(1.0, cues[0].StartSeconds, 6);
        Assert.Equal("我只在乎你", cues[0].PrimaryText);
        Assert.Equal("I only care about you", cues[0].SecondaryText);
        // LRC has no end time, so a cue ends where the next one starts.
        Assert.Equal(4.5, cues[0].EndSeconds, 6);
        Assert.Equal("任时光匆匆流去", cues[1].PrimaryText);
        Assert.Equal(8.0, cues[1].EndSeconds, 6);
        // One line with two stamps becomes two cues.
        Assert.Equal(8.0, cues[2].StartSeconds, 6);
        Assert.Equal(20.5, cues[2].EndSeconds, 6);
        Assert.Equal(20.5, cues[3].StartSeconds, 6);
        Assert.Equal("重复副歌", cues[3].PrimaryText);
        // The untimed line is the translation of the line above it, and the last cue holds a tail.
        Assert.Equal("translation of the repeated line", cues[3].SecondaryText);
        Assert.Equal(20.5 + KineticLyricsLibrary.LrcTailSeconds, cues[3].EndSeconds, 6);
        Assert.DoesNotContain(cues, cue => cue.PrimaryText.Contains("邓丽君", StringComparison.Ordinal));
    }

    [Fact]
    public void LrcSkipsInvalidStampsAndEmptyTextLines()
    {
        const string lrc =
            "[00:00.50]first\n" +
            "[00:99.00]impossible second\n" +
            "[00:02.00]\n" +
            "[ti:title]\n" +
            "[00:05.00]last\n";

        var cues = KineticLyricsLibrary.ParseLrc(lrc);

        Assert.Equal(2, cues.Count);
        Assert.Equal("first", cues[0].PrimaryText);
        Assert.Null(cues[0].SecondaryText);
        Assert.Equal(5.0, cues[0].EndSeconds, 6);
        Assert.Equal("last", cues[1].PrimaryText);
        Assert.Equal(9.0, cues[1].EndSeconds, 6);
    }

    [Fact]
    public void AutoDetectionReadsBothFormatsAndAMissingFileIsEmpty()
    {
        Assert.Equal(2, KineticLyricsLibrary.Parse(BilingualSrt).Count);
        Assert.Equal(4, KineticLyricsLibrary.Parse(SampleLrc).Count);
        Assert.Empty(KineticLyricsLibrary.Load("no-such-lyrics-file.srt"));
        Assert.Empty(KineticLyricsLibrary.Load(""));
    }

    // --- overlay authoring ---

    [Fact]
    public void CinemaBilingualTypesetsBothLinesWithAShadowInsideTheirExactFrames()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = KineticLyricsLibrary.ApplyLyricsOverlay(doc, KineticLyricsLibrary.ParseSrt(BilingualSrt));

        Assert.NotNull(result);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(2, result!.CueCount);
        // Two lines with a clipped shadow each on the bilingual cue, one line and one shadow on the single-line cue.
        Assert.Equal(6, result.LayerCount);
        Assert.Equal(layersBefore + 6, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(30, result.StartFrame);
        Assert.Equal(180, result.EndFrame);

        var timeline = doc.Snapshot.Manifest.Timeline!;
        Assert.Equal(180, timeline.DurationFrames);
        Assert.Equal(Fps, timeline.FramesPerSecond);

        var primary = doc.Snapshot.Manifest.Layers.Single(layer => layer.Text?.Content == "我只在乎你");
        var translation = doc.Snapshot.Manifest.Layers.Single(layer => layer.Text?.Content == "I only care about you");
        var primaryTrack = Track(doc, primary.Id);
        Assert.Equal(30, primaryTrack.InFrame);
        Assert.Equal(105, primaryTrack.OutFrame);
        Assert.Equal(30, Track(doc, translation.Id).InFrame);
        Assert.Equal(105, Track(doc, translation.Id).OutFrame);
        // The translation sits below the line it translates.
        Assert.True(translation.Transform.Origin.Y > primary.Transform.Origin.Y);
        // Every authored key lands on a frame this cue actually covers.
        Assert.Equal(4, primaryTrack.Opacity.Count);
        Assert.InRange(primaryTrack.Opacity[0].Frame, 30, 104);
        Assert.Equal(0.0, primaryTrack.Opacity[0].Value, 6);
        Assert.Equal(1.0, primaryTrack.Opacity[1].Value, 6);
        Assert.Equal(1.0, primaryTrack.Opacity[^2].Value, 6);
        Assert.Equal(104, primaryTrack.Opacity[^1].Frame);
        Assert.Equal(0.0, primaryTrack.Opacity[^1].Value, 6);
        // The entrance rises from below its mark to it.
        Assert.True(AnimationEvaluator.Sample(primaryTrack.PositionY, 30, 0) >
            AnimationEvaluator.Sample(primaryTrack.PositionY, 104, 0));

        var shadow = doc.Snapshot.Manifest.Layers.Single(layer =>
            layer.Adjustment?.Kind == AdjustmentKind.InkOutline && layer.MaskSourceId == primary.Id);
        var shadowTrack = Track(doc, shadow.Id);
        Assert.Equal(30, shadowTrack.InFrame);
        Assert.Equal(105, shadowTrack.OutFrame);
        Assert.Empty(shadowTrack.PositionY);
        Assert.Equal(0.0, AnimationEvaluator.Sample(shadowTrack.Opacity, 30, 1), 6);
        Assert.Equal(0.0, AnimationEvaluator.Sample(shadowTrack.Opacity, 104, 1), 6);

        // The first lyric line is what stays selected.
        Assert.Equal(result.LayerIds[0], doc.Snapshot.Manifest.ActiveLayerId);
        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void ImpactKaraokePopsItsScaleWhileMinimalFadeHoldsStillWithNoShadow()
    {
        LyricCue[] cues = [new LyricCue(0.5, 2.0, "POW", "爆")];

        var impact = Document();
        Assert.NotNull(KineticLyricsLibrary.ApplyLyricsOverlay(impact, cues, LyricStylePreset.ImpactKaraoke));
        ProjectValidator.Validate(impact.Snapshot.Manifest);
        var impactLine = impact.Snapshot.Manifest.Layers.Single(layer => layer.Text?.Content == "POW");
        var impactTrack = Track(impact, impactLine.Id);
        Assert.Equal("Impact", impactLine.Text!.FontName);
        Assert.True(impactTrack.ScaleX.Count >= 2);
        Assert.True(impactTrack.ScaleX[0].Value > 1.0);
        Assert.Equal(1.0, impactTrack.ScaleX[^1].Value, 6);
        // Karaoke sits high in the frame, not on the broadcast subtitle line.
        Assert.True(impactTrack.PositionY[^1].Value < Height * 0.6);

        var minimal = Document();
        // A second, later cue keeps the timeline longer than the first cue's window so the
        // between-cues frames can be inspected.
        LyricCue[] spaced = [new LyricCue(0.5, 2.0, "POW", "爆"), new LyricCue(3.0, 4.0, "later", null)];
        Assert.NotNull(KineticLyricsLibrary.ApplyLyricsOverlay(minimal, spaced, LyricStylePreset.MinimalFade));
        ProjectValidator.Validate(minimal.Snapshot.Manifest);
        // The minimal look carries no outline layer at all.
        Assert.DoesNotContain(minimal.Snapshot.Manifest.Layers, layer => layer.Adjustment is not null);
        var minimalLine = minimal.Snapshot.Manifest.Layers.Single(layer => layer.Text?.Content == "POW");
        var minimalTrack = Track(minimal, minimalLine.Id);
        Assert.Empty(minimalTrack.ScaleX);
        Assert.NotEmpty(minimalTrack.PositionY);
        Assert.All(minimalTrack.PositionY, key => Assert.Equal(minimalTrack.PositionY[0].Value, key.Value, 6));
        Assert.Equal(0.0, AnimationEvaluator.Sample(minimalTrack.Opacity, minimalTrack.InFrame, 1), 6);
        Assert.Equal(0.0, AnimationEvaluator.Sample(minimalTrack.Opacity, minimalTrack.OutFrame - 1, 1), 6);
        Assert.Equal(1.0, AnimationEvaluator.Sample(minimalTrack.Opacity,
            (minimalTrack.InFrame + minimalTrack.OutFrame) / 2, 0), 6);
        // Nothing is visible outside the cue's own window: neither before it nor between the two cues.
        var beforeCue = AnimationEvaluator.Evaluate(minimal.Snapshot, 0);
        Assert.False(beforeCue.Manifest.Layers.Single(layer => layer.Id == minimalLine.Id).IsVisible);
        var betweenCues = AnimationEvaluator.Evaluate(minimal.Snapshot, 75);
        Assert.False(betweenCues.Manifest.Layers.Single(layer => layer.Id == minimalLine.Id).IsVisible);
    }

    [Fact]
    public void EveryAuthoredKeyStaysInsideItsOwnClipWindow()
    {
        var doc = Document();
        LyricCue[] cues =
        [
            new LyricCue(0.10, 0.20, "short", null),
            new LyricCue(0.50, 1.00, "a", "b"),
            new LyricCue(2.00, 3.40, "c", null),
        ];

        var result = KineticLyricsLibrary.ApplyLyricsOverlay(doc, cues);

        Assert.NotNull(result);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        var timeline = doc.Snapshot.Manifest.Timeline!;
        Assert.All(timeline.Tracks, track => Assert.True(track.OutFrame <= timeline.DurationFrames));
        foreach (var track in timeline.Tracks)
        {
            Assert.True(track.InFrame >= 3, $"track of {track.LayerId} starts too early at {track.InFrame}");
            foreach (var property in Enum.GetValues<AnimationProperty>())
                foreach (var key in track.Keys(property))
                    Assert.InRange(key.Frame, track.InFrame, track.OutFrame - 1);
        }
        // Every created layer still points at the track that carries it.
        var ids = result!.LayerIds.ToHashSet();
        Assert.All(timeline.Tracks, track => Assert.Contains(track.LayerId, ids));
    }

    [Fact]
    public void AnExistingTimelineKeepsItsRateAndOnlyGrowsForLaterLyrics()
    {
        var doc = Document();
        Assert.True(doc.SetAnimationSettings(120, 24, true));

        var result = KineticLyricsLibrary.ApplyLyricsOverlay(doc, [new LyricCue(5.0, 7.0, "late", null)],
            LyricStylePreset.MinimalFade);

        Assert.NotNull(result);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        var timeline = doc.Snapshot.Manifest.Timeline!;
        Assert.Equal(24, timeline.FramesPerSecond);
        Assert.Equal(168, timeline.DurationFrames);
        // One line, no translation, and no shadow in the minimal look.
        Assert.Equal(1, result!.CueCount);
        Assert.Single(result.LayerIds);
        var line = doc.Snapshot.Manifest.Layers.Single(layer => layer.Text?.Content == "late");
        Assert.Equal(120, Track(doc, line.Id).InFrame);
        Assert.Equal(168, Track(doc, line.Id).OutFrame);
    }

    [Fact]
    public void OffsetShiftsEveryCueForwardAndClipsANegativeShiftAtTheFirstFrame()
    {
        var late = Document();
        Assert.NotNull(KineticLyricsLibrary.ApplyLyricsOverlay(late, [new LyricCue(1.0, 2.0, "x", null)],
            LyricStylePreset.MinimalFade, offsetSeconds: 0.5));
        var lateLine = late.Snapshot.Manifest.Layers.Single(layer => layer.Text is not null);
        Assert.Equal(45, Track(late, lateLine.Id).InFrame);
        Assert.Equal(75, Track(late, lateLine.Id).OutFrame);

        var early = Document();
        Assert.NotNull(KineticLyricsLibrary.ApplyLyricsOverlay(early, [new LyricCue(1.0, 2.0, "x", null)],
            LyricStylePreset.MinimalFade, offsetSeconds: -1.5));
        var earlyLine = early.Snapshot.Manifest.Layers.Single(layer => layer.Text is not null);
        var earlyTrack = Track(early, earlyLine.Id);
        Assert.Equal(0, earlyTrack.InFrame);
        // The one-second cue keeps its length instead of being dropped before frame zero.
        Assert.Equal(Fps, earlyTrack.OutFrame);
    }

    [Fact]
    public void UnusableRequestsAreRefusedWithoutTouchingTheDocument()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;

        Assert.Null(KineticLyricsLibrary.ApplyLyricsOverlay(doc, []));
        Assert.Null(KineticLyricsLibrary.ApplyLyricsOverlay(doc, [new LyricCue(double.NaN, 1, "nan", null)]));
        Assert.Null(KineticLyricsLibrary.ApplyLyricsOverlay(doc, [new LyricCue(2, 1, "backwards", null)]));
        Assert.Null(KineticLyricsLibrary.ApplyLyricsOverlay(doc, [new LyricCue(1, 2, "   ", null)]));
        Assert.Null(KineticLyricsLibrary.ApplyLyricsOverlay(doc, [new LyricCue(1, 2, "fine", null)],
            (LyricStylePreset)42));
        Assert.Null(KineticLyricsLibrary.ApplyLyricsOverlay(doc, ManyCues(KineticLyricsLibrary.MaxCues + 1)));

        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(history, doc.CurrentHistoryId);
        Assert.Single(doc.Snapshot.Manifest.Layers);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
        Assert.False(doc.CanRedo);
    }

    // --- Shared helpers ---

    private static EditorDocument Document() => EditorDocument.Create(Width, Height);

    private static LayerAnimationTrack Track(EditorDocument doc, Guid layerId) =>
        doc.Snapshot.Manifest.Timeline!.Tracks.Single(track => track.LayerId == layerId);

    /// <summary>Cues half a second apart, which is enough of them to hit the one-import ceiling.</summary>
    private static LyricCue[] ManyCues(int count)
    {
        var cues = new LyricCue[count];
        for (int index = 0; index < count; index++)
            cues[index] = new LyricCue(index * 0.5, index * 0.5 + 0.4, "line " + index, null);
        return cues;
    }

    private static void AssertSingleUndoRestores(EditorDocument doc, string before, Guid history, int layersBefore)
    {
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.CanUndo);

        Assert.True(doc.Undo());

        Assert.Equal(history, doc.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(layersBefore, doc.Snapshot.Manifest.Layers.Count);
        // The lyric tracks arrived with the replaced manifest, so undo takes them with it.
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
    }
}
