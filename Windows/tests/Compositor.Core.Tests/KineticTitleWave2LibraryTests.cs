using System.Globalization;
using System.Text;
using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The four Wave 2 kinetic titles: a typewriter that types a line out behind a blinking caret, a
/// hacker scramble that decodes into the real copy, an RGB-split glitch headline that jitters on a
/// stepped cadence, and a sentence built word by word with an elastic pop. Every test checks the same
/// contract: layers actually render inside their window, every authored key lands inside its own
/// clip, no frame before or after the window changes, the manifest passes the project validator, and
/// the whole title publishes as exactly one undo step.
/// </summary>
public sealed class KineticTitleWave2LibraryTests
{
    private const int Width = 640;
    private const int Height = 360;

    private const string Headline = "AURORA";
    private const string Sentence = "WE   RIDE AT DAWN";

    // --- typewriter ---

    [Fact]
    public void TypewriterTypesOnePrefixLayerPerCharacterAndHoldsTheFinishedLine()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = KineticTitleWave2Library.ApplyTypewriterTitle(doc, "  AURORA  ", startFrame: 10, endFrame: 70);

        Assert.NotNull(result);
        var title = result!;
        Assert.Equal(KineticTitleWave2Library.TypewriterEffect, title.Effect);
        Assert.Equal(10, title.StartFrame);
        Assert.Equal(70, title.EndFrame);
        Assert.Equal(Headline.Length + 1, title.LayerCount);
        Assert.Equal(layersBefore + title.LayerCount, doc.Snapshot.Manifest.Layers.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        AssertKeysInsideClips(doc, title.LayerIds);

        var texts = doc.Snapshot.Manifest.Layers
            .Where(layer => layer.Text is not null)
            .Select(layer => layer.Text!.Content)
            .ToArray();
        Assert.Equal(["A", "AU", "AUR", "AURO", "AUROR", "AURORA"], texts);

        // The reveals are contiguous clips that start on the first frame and hold the finished line to the end.
        Assert.Equal(Headline.Length, texts.Length);
        var clips = texts.Select((_, index) => Track(doc, title.LayerIds[index]))
            .Select(track => (track.InFrame, track.OutFrame)).ToArray();
        Assert.Equal(10, clips[0].InFrame);
        Assert.Equal(70, clips[^1].OutFrame);
        for (int index = 1; index < clips.Length; index++)
            Assert.Equal(clips[index - 1].OutFrame, clips[index].InFrame);
        Assert.All(clips, clip => Assert.True(clip.InFrame < clip.OutFrame));

        // Every prefix shares one left edge, so the glyphs never shift as the line grows.
        var lefts = doc.Snapshot.Manifest.Layers
            .Where(layer => layer.Text is not null)
            .Select(layer => layer.Transform.Origin.X)
            .Distinct()
            .ToArray();
        Assert.Single(lefts);
        var finished = Assert.Single(doc.Snapshot.Manifest.Layers, layer => layer.Text?.Content == Headline);
        Assert.InRange(finished.Transform.Center.X, Width / 2 - 2, Width / 2 + 2);
        Assert.InRange(finished.Transform.Center.Y, Height * .5 - 2, Height * .5 + 2);

        // The caret is a shape layer whose position walks right with the typing and never runs backwards.
        var caret = Assert.Single(title.LayerIds.Select(id => Assert.Single(doc.Snapshot.Manifest.Layers,
            layer => layer.Id == id)), layer => layer.Text is null);
        Assert.Equal("Typewriter Caret", caret.Name);
        Assert.NotNull(caret.Shape);
        var caretTrack = Track(doc, caret.Id);
        Assert.Equal(10, caretTrack.InFrame);
        Assert.Equal(70, caretTrack.OutFrame);
        Assert.True(caretTrack.PositionX.Count >= Headline.Length);
        Assert.Equal(caretTrack.PositionX.Select(key => key.Value).OrderBy(value => value), caretTrack.PositionX.Select(key => key.Value));
        Assert.Contains(caretTrack.Opacity, key => key.Value == 0);
        Assert.Contains(caretTrack.Opacity, key => key.Value == 1);

        // Every authored layer really rasterizes ink, so nothing is an empty box.
        Assert.All(title.LayerIds, id => Assert.True(InkPixels(doc, id) > 0, $"layer {id} rendered no ink"));
        Assert.True(InkPixels(doc, finished.Id) > 40);
        AssertVisibleAt(doc, title.LayerIds, 10);
        AssertNoLeakage(doc, title.LayerIds, 10, 70);
        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void TypewriterWithoutCursorWritesOnlyTheTypedLayers()
    {
        var doc = Document();

        var result = KineticTitleWave2Library.ApplyTypewriterTitle(doc, Headline, startFrame: 4, endFrame: 40,
            yFrac: .25, showCursor: false, color: new ColorRgba(.2, .8, 1));

        Assert.NotNull(result);
        Assert.Equal(Headline.Length, result!.LayerCount);
        Assert.Equal(0, result.KeyframeCount);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.All(result.LayerIds, id =>
            Assert.NotNull(Assert.Single(doc.Snapshot.Manifest.Layers, layer => layer.Id == id).Text));
        var finished = Assert.Single(doc.Snapshot.Manifest.Layers, layer => layer.Text?.Content == Headline);
        Assert.InRange(finished.Transform.Center.Y, Height * .25 - 2, Height * .25 + 2);
        Assert.Equal(.2, finished.Text!.Red, 6);
        Assert.Equal(.8, finished.Text.Green, 6);
        Assert.Equal(1.0, finished.Text.Blue, 6);
    }

    [Fact]
    public void TypewriterRefusesBlankCopyAndWindowsThatCannotHoldAClip()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        Assert.Null(KineticTitleWave2Library.ApplyTypewriterTitle(doc, "", 0, 60));
        Assert.Null(KineticTitleWave2Library.ApplyTypewriterTitle(doc, "   \t\n ", 0, 60));
        Assert.Null(KineticTitleWave2Library.ApplyTypewriterTitle(doc, new string('A', 201), 0, 60));
        Assert.Null(KineticTitleWave2Library.ApplyTypewriterTitle(doc, "TITLE", -1, 60));
        Assert.Null(KineticTitleWave2Library.ApplyTypewriterTitle(doc, "TITLE", 10, 11));
        Assert.Null(KineticTitleWave2Library.ApplyTypewriterTitle(doc, "TITLE", 10, 10));
        Assert.Null(KineticTitleWave2Library.ApplyTypewriterTitle(doc, "TITLE", 10, ProjectTimeline.MaxFrames + 1));

        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(history, doc.CurrentHistoryId);
        Assert.Equal(layersBefore, doc.Snapshot.Manifest.Layers.Count);
        Assert.False(doc.CanUndo);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void TypewriterIsDeterministicForTheSameRequest()
    {
        var first = Document();
        var second = Document();

        var left = Authored(KineticTitleWave2Library.ApplyTypewriterTitle(first, Headline, 12, 60, yFrac: .3));
        var right = Authored(KineticTitleWave2Library.ApplyTypewriterTitle(second, Headline, 12, 60, yFrac: .3));

        Assert.Equal(Describe(first, left.LayerIds), Describe(second, right.LayerIds));
    }

    [Fact]
    public void TypewriterChunksRevealsBeyondTheStepCeilingAndStillEndsOnTheWholeLine()
    {
        var doc = Document();
        string line = string.Concat(Enumerable.Repeat("ABCDEFGHIJ", 4));

        var title = Authored(KineticTitleWave2Library.ApplyTypewriterTitle(doc, line, 0, 90, showCursor: false));

        Assert.Equal(KineticTitleWave2Library.MaxSteps, title.LayerCount);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        AssertKeysInsideClips(doc, title.LayerIds);
        var contents = title.LayerIds
            .Select(id => Assert.Single(doc.Snapshot.Manifest.Layers, layer => layer.Id == id).Text!.Content)
            .ToArray();
        Assert.Equal(line, contents[^1]);
        // Every step reveals more than the one before it, so the typing never runs backwards.
        for (int index = 1; index < contents.Length; index++)
            Assert.True(contents[index].Length > contents[index - 1].Length);
        AssertNoLeakage(doc, title.LayerIds, 0, 90);
    }

    [Fact]
    public void TitlesKeepTheDocumentsOwnRateLoopAndLength()
    {
        var doc = Document();
        Assert.True(doc.SetAnimationSettings(150, 24, loop: false));

        var glitch = Authored(KineticTitleWave2Library.ApplyGlitchJitterHeadline(doc, "FLASH", 10, 58,
            jitterPx: 6, seed: 5));

        var timeline = doc.Snapshot.Manifest.Timeline!;
        Assert.Equal(24, timeline.FramesPerSecond);
        Assert.False(timeline.Loop);
        Assert.Equal(150, timeline.DurationFrames);
        // A 24 fps document jitters on two-frame beats rather than the thirty-frame three.
        var track = Track(doc, glitch.LayerIds[^1]);
        Assert.Equal(2, track.PositionX[1].Frame - track.PositionX[0].Frame);

        var typewriter = Authored(KineticTitleWave2Library.ApplyTypewriterTitle(doc, "SHORT", 60, 120));
        Assert.Equal(24, doc.Snapshot.Manifest.Timeline!.FramesPerSecond);
        Assert.Equal(120, Track(doc, typewriter.LayerIds[^1]).OutFrame);
    }

    // --- scramble decode ---

    [Fact]
    public void ScrambleDecodeLocksOneMoreCharacterPerStepAndHoldsTheRealLine()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = KineticTitleWave2Library.ApplyScrambleDecodeTitle(doc, "SYSTEM BREACH", startFrame: 5,
            decodeFrames: 6, holdFrames: 20, seed: 7);

        Assert.NotNull(result);
        var title = result!;
        Assert.Equal(KineticTitleWave2Library.ScrambleEffect, title.Effect);
        Assert.Equal(5, title.StartFrame);
        Assert.Equal(31, title.EndFrame);
        Assert.Equal(6, title.LayerCount);
        Assert.Equal(layersBefore + 6, doc.Snapshot.Manifest.Layers.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        AssertKeysInsideClips(doc, title.LayerIds);

        var contents = title.LayerIds
            .Select(id => Assert.Single(doc.Snapshot.Manifest.Layers, layer => layer.Id == id).Text!.Content)
            .ToArray();
        Assert.Equal("SYSTEM BREACH", contents[^1]);
        Assert.Equal(1, contents.Count(content => content == "SYSTEM BREACH"));
        Assert.NotEqual(contents[0], contents[^1]);
        // The first step locks the first three characters; everything after them is garbage.
        Assert.StartsWith("SYS", contents[0]);
        // The width never jumps: garbage keeps the element count, the ink count and the word break.
        Assert.All(contents, content => Assert.Equal(ElementCount("SYSTEM BREACH"), ElementCount(content)));
        Assert.All(contents, content => Assert.Equal(12, content.Count(character => !char.IsWhiteSpace(character))));
        Assert.All(contents, content => Assert.Contains(' ', content));

        // One clip per decode frame, the last one holding the decoded line for the rest of the window.
        var clips = title.LayerIds.Select(id => Track(doc, id)).Select(track => (track.InFrame, track.OutFrame)).ToArray();
        Assert.Equal(5, clips[0].InFrame);
        for (int index = 1; index < clips.Length; index++) Assert.Equal(clips[index - 1].OutFrame, clips[index].InFrame);
        Assert.Equal(31, clips[^1].OutFrame);

        Assert.All(title.LayerIds, id => Assert.True(InkPixels(doc, id) > 0, $"layer {id} rendered no ink"));
        AssertVisibleAt(doc, title.LayerIds, 5);
        AssertNoLeakage(doc, title.LayerIds, 5, 31);
        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void ScrambleDecodeIsSeededAndRefusesRequestsItCannotAuthor()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;

        var first = Authored(KineticTitleWave2Library.ApplyScrambleDecodeTitle(doc, "BREACH", 0, decodeFrames: 8,
            holdFrames: 12, seed: 3));
        string authored = Describe(doc, first.LayerIds);

        var other = Document();
        var second = Authored(KineticTitleWave2Library.ApplyScrambleDecodeTitle(other, "BREACH", 0, decodeFrames: 8,
            holdFrames: 12, seed: 4));
        Assert.NotEqual(authored, Describe(other, second.LayerIds));

        var same = Document();
        var repeat = Authored(KineticTitleWave2Library.ApplyScrambleDecodeTitle(same, "BREACH", 0, decodeFrames: 8,
            holdFrames: 12, seed: 3));
        Assert.Equal(authored, Describe(same, repeat.LayerIds));

        var untouched = Document();
        string untouchedBefore = ManifestJson.Serialize(untouched.Snapshot.Manifest);
        Assert.Null(KineticTitleWave2Library.ApplyScrambleDecodeTitle(untouched, "  ", 0));
        Assert.Null(KineticTitleWave2Library.ApplyScrambleDecodeTitle(untouched, "BREACH", 0, decodeFrames: 1));
        Assert.Null(KineticTitleWave2Library.ApplyScrambleDecodeTitle(untouched, "BREACH", 0, holdFrames: 0));
        Assert.Null(KineticTitleWave2Library.ApplyScrambleDecodeTitle(untouched, "BREACH", -3));
        Assert.Null(KineticTitleWave2Library.ApplyScrambleDecodeTitle(untouched, "BREACH",
            ProjectTimeline.MaxFrames - 5));
        Assert.Equal(untouchedBefore, ManifestJson.Serialize(untouched.Snapshot.Manifest));
        Assert.False(untouched.CanUndo);

        Assert.NotEqual(history, doc.CurrentHistoryId);
        Assert.NotEqual(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
    }

    // --- glitch jitter headline ---

    [Fact]
    public void GlitchHeadlineSplitsIntoTwoGhostsAndAnRGBJitteringTitle()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = KineticTitleWave2Library.ApplyGlitchJitterHeadline(doc, "ERROR 404", startFrame: 12,
            endFrame: 48, jitterPx: 10, seed: 7);

        Assert.NotNull(result);
        var title = result!;
        Assert.Equal(KineticTitleWave2Library.GlitchEffect, title.Effect);
        Assert.Equal(3, title.LayerCount);
        Assert.True(title.KeyframeCount > 6);
        Assert.Equal(layersBefore + 3, doc.Snapshot.Manifest.Layers.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        AssertKeysInsideClips(doc, title.LayerIds);

        var byName = doc.Snapshot.Manifest.Layers.Where(layer => title.LayerIds.Contains(layer.Id))
            .ToDictionary(layer => layer.Name);
        Assert.Contains("Glitch Red Ghost", byName.Keys);
        Assert.Contains("Glitch Cyan Ghost", byName.Keys);
        Assert.All(byName.Values, layer => Assert.Equal("ERROR 404", layer.Text?.Content));
        Assert.All(title.LayerIds, id =>
        {
            var track = Track(doc, id);
            Assert.Equal(12, track.InFrame);
            Assert.Equal(48, track.OutFrame);
        });

        // The ghosts sit on opposite sides of the headline by the authored split, and both flicker.
        var red = byName["Glitch Red Ghost"];
        var cyan = byName["Glitch Cyan Ghost"];
        var redTrack = Track(doc, red.Id);
        var cyanTrack = Track(doc, cyan.Id);
        double redRest = AnimationEvaluator.Sample(redTrack.PositionX, 12, 0);
        double cyanRest = AnimationEvaluator.Sample(cyanTrack.PositionX, 12, 0);
        Assert.InRange(redRest - cyanRest, 14.9, 15.1);
        Assert.All(redTrack.Opacity, key => Assert.InRange(key.Value, .32, .82));
        Assert.All(cyanTrack.Opacity, key => Assert.InRange(key.Value, .32, .82));

        // Jitter stays inside the authored amplitude and snaps rather than glides.
        var headline = byName["ERROR 404"];
        var headlineTrack = Track(doc, headline.Id);
        Assert.True(headlineTrack.PositionX.Count > 2);
        Assert.All(headlineTrack.PositionX, key => Assert.InRange(key.Value, Width / 2 - 10, Width / 2 + 10));
        Assert.All(headlineTrack.PositionX, key => Assert.Equal("hold", key.Interpolation));
        Assert.All(headlineTrack.PositionY, key => Assert.InRange(key.Value, Height * .48 - 4.6, Height * .48 + 4.6));

        Assert.All(title.LayerIds, id => Assert.True(InkPixels(doc, id) > 0, $"layer {id} rendered no ink"));
        AssertVisibleAt(doc, title.LayerIds, 12);
        AssertNoLeakage(doc, title.LayerIds, 12, 48);
        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void GlitchHeadlineIsSeededAndRefusesBlankCopyOrATinyWindow()
    {
        var doc = Document();
        var first = Authored(KineticTitleWave2Library.ApplyGlitchJitterHeadline(doc, "BOOM", 0, 40, jitterPx: 6, seed: 21));
        string authored = Describe(doc, first.LayerIds);

        var other = Document();
        var second = Authored(KineticTitleWave2Library.ApplyGlitchJitterHeadline(other, "BOOM", 0, 40, jitterPx: 6, seed: 22));
        Assert.NotEqual(authored, Describe(other, second.LayerIds));

        var same = Document();
        var repeat = Authored(KineticTitleWave2Library.ApplyGlitchJitterHeadline(same, "BOOM", 0, 40, jitterPx: 6, seed: 21));
        Assert.Equal(authored, Describe(same, repeat.LayerIds));

        var untouched = Document();
        string before = ManifestJson.Serialize(untouched.Snapshot.Manifest);
        Assert.Null(KineticTitleWave2Library.ApplyGlitchJitterHeadline(untouched, "  ", 0, 40));
        Assert.Null(KineticTitleWave2Library.ApplyGlitchJitterHeadline(untouched, "BOOM", 0, 1));
        Assert.Equal(before, ManifestJson.Serialize(untouched.Snapshot.Manifest));
        Assert.False(untouched.CanUndo);

        // A non-finite amplitude is normalized to the default rather than refused.
        var normalized = Authored(KineticTitleWave2Library.ApplyGlitchJitterHeadline(Document(), "BOOM", 0, 40,
            jitterPx: double.NaN));
        Assert.Equal(3, normalized.LayerCount);
    }

    // --- word by word pop ---

    [Fact]
    public void WordByWordPopBuildsTheSentenceLeftToRightWithAnElasticSettle()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        Guid history = doc.CurrentHistoryId;
        int layersBefore = doc.Snapshot.Manifest.Layers.Count;

        var result = KineticTitleWave2Library.ApplyWordByWordPop(doc, "  " + Sentence + "  ", startFrame: 20,
            framesPerWord: 8);

        Assert.NotNull(result);
        var title = result!;
        Assert.Equal(KineticTitleWave2Library.WordPopEffect, title.Effect);
        Assert.Equal(4, title.LayerCount);
        Assert.Equal(20, title.StartFrame);
        Assert.Equal(20 + 4 * 8 + Math.Max(24, 30), title.EndFrame);
        Assert.Equal(layersBefore + 4, doc.Snapshot.Manifest.Layers.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        AssertKeysInsideClips(doc, title.LayerIds);

        var words = title.LayerIds
            .Select(id => Assert.Single(doc.Snapshot.Manifest.Layers, layer => layer.Id == id))
            .ToArray();
        Assert.Equal(["WE", "RIDE", "AT", "DAWN"], words.Select(layer => layer.Text!.Content));
        // Each word arrives one beat after the one before it and stays for the rest of the line.
        for (int index = 0; index < words.Length; index++)
        {
            var track = Track(doc, words[index].Id);
            Assert.Equal(20 + index * 8, track.InFrame);
            Assert.Equal(title.EndFrame, track.OutFrame);
            Assert.Equal(new[] { .62, 1.14, .96, 1.0 }, track.ScaleX.Select(key => key.Value).ToArray());
            Assert.Equal(new[] { 0.0, 1.0 }, track.Opacity.Select(key => key.Value).ToArray());
            Assert.All(track.ScaleX, key => Assert.Equal("smooth", key.Interpolation));
        }

        // The words read left to right on one baseline, and the whole line is centered on the canvas.
        var centers = words.Select(layer => layer.Transform.Center).ToArray();
        Assert.Equal(centers.Select(center => center.X).OrderBy(value => value), centers.Select(center => center.X));
        Assert.All(centers, center => Assert.InRange(center.Y, Height * .48 - 2, Height * .48 + 2));
        Assert.InRange((centers[0].X + centers[^1].X) / 2, Width / 2 - 24, Width / 2 + 24);

        // The last word carries the accent, its predecessors stay white.
        Assert.Equal(1.0, words[^1].Text!.Red, 6);
        Assert.InRange(words[^1].Text!.Green, .82, .84);
        Assert.Equal(.99, words[0].Text!.Red, 6);

        Assert.All(title.LayerIds, id => Assert.True(InkPixels(doc, id) > 0, $"layer {id} rendered no ink"));
        AssertVisibleAt(doc, title.LayerIds, 20);
        AssertNoLeakage(doc, title.LayerIds, 20, title.EndFrame);
        AssertSingleUndoRestores(doc, before, history, layersBefore);
    }

    [Fact]
    public void WordByWordPopAcceptsAnAccentAndRefusesSentencesItCannotBuild()
    {
        var doc = Document();
        var title = Authored(KineticTitleWave2Library.ApplyWordByWordPop(doc, "FINAL CUT", 10, framesPerWord: 6,
            accentColor: new ColorRgba(.9, .1, .3)));
        var last = Assert.Single(doc.Snapshot.Manifest.Layers, layer => layer.Id == title.LayerIds[^1]);
        Assert.Equal(.9, last.Text!.Red, 6);
        Assert.Equal(.1, last.Text.Green, 6);
        Assert.Equal(.3, last.Text.Blue, 6);

        var untouched = Document();
        string before = ManifestJson.Serialize(untouched.Snapshot.Manifest);
        Assert.Null(KineticTitleWave2Library.ApplyWordByWordPop(untouched, "   ", 0));
        Assert.Null(KineticTitleWave2Library.ApplyWordByWordPop(untouched, "ONE WORD", 0, framesPerWord: 0));
        Assert.Null(KineticTitleWave2Library.ApplyWordByWordPop(untouched, string.Join(' ', Enumerable.Repeat("W", 25)), 0));
        Assert.Null(KineticTitleWave2Library.ApplyWordByWordPop(untouched, "ONE WORD", -2));
        Assert.Null(KineticTitleWave2Library.ApplyWordByWordPop(untouched, "ONE WORD", ProjectTimeline.MaxFrames - 4));
        Assert.Equal(before, ManifestJson.Serialize(untouched.Snapshot.Manifest));
        Assert.False(untouched.CanUndo);
        Assert.Null(untouched.Snapshot.Manifest.Timeline);
    }

    // --- shared helpers ---

    private static EditorDocument Document() => EditorDocument.Create(Width, Height);

    /// <summary>Fails the calling test with a readable message when the library refuses the request.</summary>
    private static KineticTitleWave2Result Authored(KineticTitleWave2Result? result)
    {
        Assert.NotNull(result);
        return result!;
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

    private static int ElementCount(string value) => StringInfo.ParseCombiningCharacters(value).Length;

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

    /// <summary>A canonical description of what was authored, used to compare two runs of one request.</summary>
    private static string Describe(EditorDocument doc, IReadOnlyList<Guid> ids)
    {
        var timeline = doc.Snapshot.Manifest.Timeline!;
        var byId = doc.Snapshot.Manifest.Layers.ToDictionary(layer => layer.Id);
        var builder = new StringBuilder();
        foreach (var id in ids)
        {
            var layer = byId[id];
            var track = timeline.Tracks.Single(candidate => candidate.LayerId == id);
            builder.Append(layer.Name).Append('|')
                .Append(layer.Text?.Content ?? "-").Append('|')
                .Append(layer.Text?.FontSize.ToString("R", CultureInfo.InvariantCulture) ?? "-").Append('|')
                .Append(layer.Transform.Origin.X.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                .Append(layer.Transform.Origin.Y.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                .Append(layer.Transform.Size.Width.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                .Append(layer.Transform.Size.Height.ToString("R", CultureInfo.InvariantCulture)).Append('|')
                .Append(track.InFrame).Append('>').Append(track.OutFrame).Append('|');
            foreach (var property in Enum.GetValues<AnimationProperty>())
                foreach (var key in track.Keys(property))
                    builder.Append(property).Append(':').Append(key.Frame).Append('=')
                        .Append(key.Value.ToString("R", CultureInfo.InvariantCulture)).Append(':')
                        .Append(key.Interpolation).Append(';');
            builder.Append('\n');
        }
        return builder.ToString();
    }

    private static void AssertSingleUndoRestores(EditorDocument doc, string before, Guid history, int layersBefore)
    {
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.CanUndo);

        Assert.True(doc.Undo());

        Assert.Equal(history, doc.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(layersBefore, doc.Snapshot.Manifest.Layers.Count);
        Assert.False(doc.CanUndo);
    }
}
