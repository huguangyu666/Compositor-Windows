using System.Text.Json;
using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The review-annotation engine, measured on the four documents it exists to produce: a note added to a
/// frame, the list filtered by category and frame range, the RFC 4180 cut sheet and the Markdown review
/// sheet. A note is stored in one hidden, asset-free marker layer whose opaque effects record survives a
/// save and a load, adding and resolving are each one undoable step on the document's automation fork, a
/// refused request publishes nothing at all, and the exports print the timecodes a review is read at.
/// </summary>
public sealed class TimelineMarkerAndNoteLibraryTests
{
    private const int CanvasWidth = 64;
    private const int CanvasHeight = 36;

    // ---- adding a note ----

    [Fact]
    public void AddNoteStoresTheWholeNoteAndReturnsItsIdentity()
    {
        var document = Document();

        var note = TimelineMarkerAndNoteLibrary.AddNote(document, 12, "vfx", "  Clean the wire  ", "  Paint it out  ", "  Miao  ");

        Assert.NotEqual(Guid.Empty, note.Id);
        Assert.Equal(12, note.Frame);
        Assert.Equal(TimelineMarkerAndNoteLibrary.VfxCategory, note.Category);
        Assert.Equal("Clean the wire", note.Title);
        Assert.Equal("Paint it out", note.Body);
        Assert.Equal("Miao", note.Owner);
        Assert.False(note.Resolved);

        var stored = Assert.Single(Notes(document));
        Assert.Equal(note, stored);
    }

    [Fact]
    public void AddNoteStoresABlankBodyAndOwnerAsEmptyStrings()
    {
        var document = Document();

        var note = TimelineMarkerAndNoteLibrary.AddNote(document, 0, "Review", "Trim the opening", "   ", null);

        Assert.Equal("", note.Body);
        Assert.Equal("", note.Owner);
        var stored = Assert.Single(Notes(document));
        Assert.Equal("", stored.Body);
        Assert.Equal("", stored.Owner);
    }

    [Fact]
    public void TheFirstNoteCreatesTheHiddenMarkerLayer()
    {
        var document = Document();
        Assert.Null(TimelineMarkerAndNoteLibrary.FindMarkerLayer(document.Snapshot.Manifest));

        TimelineMarkerAndNoteLibrary.AddNote(document, 0, "Review", "Trim the opening");

        var marker = TimelineMarkerAndNoteLibrary.FindMarkerLayer(document.Snapshot.Manifest);
        Assert.NotNull(marker);
        Assert.Equal(TimelineMarkerAndNoteLibrary.MarkerLayerName, marker!.Name);
        Assert.False(marker.IsVisible);
        Assert.False(marker.IsGroupOrFalse);
        Assert.Null(marker.ImageFile);
        Assert.Null(marker.Adjustment);
        Assert.Null(marker.Text);
        Assert.True(TimelineMarkerAndNoteLibrary.IsMarkerLayer(marker));
        Assert.True(marker.Effects.HasValue);
        Assert.Equal(JsonValueKind.Object, marker.Effects.GetValueOrDefault().ValueKind);

        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.Equal(2, document.Snapshot.Manifest.Layers.Count);
        Assert.Equal("Background", document.Snapshot.Manifest.Layers[0].Name);
        Assert.Equal(marker.Id, document.Snapshot.Manifest.Layers[1].Id);
    }

    [Fact]
    public void LaterNotesReuseTheSameMarkerLayer()
    {
        var document = Document();
        TimelineMarkerAndNoteLibrary.AddNote(document, 4, "Review", "First note");
        var marker = TimelineMarkerAndNoteLibrary.FindMarkerLayer(document.Snapshot.Manifest);

        TimelineMarkerAndNoteLibrary.AddNote(document, 8, "Vfx", "Second note");

        var again = TimelineMarkerAndNoteLibrary.FindMarkerLayer(document.Snapshot.Manifest);
        Assert.NotNull(again);
        Assert.Equal(marker!.Id, again!.Id);
        Assert.Equal(2, document.Snapshot.Manifest.Layers.Count);
        Assert.Equal(2, Notes(document).Count);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void AProjectWithATimelineStillAcceptsNotes()
    {
        var document = Document();
        Assert.True(document.SetAnimationSettings(96, 24, loop: true));

        var note = TimelineMarkerAndNoteLibrary.AddNote(document, 48, "Audio", "Drop the music");

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var timeline = document.Snapshot.Manifest.Timeline;
        Assert.NotNull(timeline);
        Assert.Equal(96, timeline!.DurationFrames);
        Assert.Equal(24, timeline.FramesPerSecond);
        Assert.Equal(48, note.Frame);
        Assert.Single(Notes(document));
        Assert.NotNull(TimelineMarkerAndNoteLibrary.FindMarkerLayer(document.Snapshot.Manifest));
    }

    [Theory]
    [InlineData("review", "Review")]
    [InlineData(" VFX ", "Vfx")]
    [InlineData("audio", "Audio")]
    [InlineData("TODO", "Todo")]
    [InlineData("Todo", "Todo")]
    public void CategoriesAreStoredWithTheirCanonicalSpelling(string requested, string expected)
    {
        var document = Document();

        var note = TimelineMarkerAndNoteLibrary.AddNote(document, 0, requested, "A note");

        Assert.Equal(expected, note.Category);
        Assert.Equal(expected, Assert.Single(Notes(document)).Category);
    }

    [Fact]
    public void AddNoteRefusesACategoryItDoesNotKnow()
    {
        var document = Document();

        Assert.Throws<ArgumentException>(() => TimelineMarkerAndNoteLibrary.AddNote(document, 0, "Color", "A note"));
        Assert.Throws<ArgumentException>(() => TimelineMarkerAndNoteLibrary.AddNote(document, 0, "   ", "A note"));
        Assert.Throws<ArgumentException>(() => TimelineMarkerAndNoteLibrary.AddNote(document, 0, null!, "A note"));

        Assert.Empty(Notes(document));
        Assert.Null(TimelineMarkerAndNoteLibrary.FindMarkerLayer(document.Snapshot.Manifest));
    }

    [Fact]
    public void AddNoteRefusesTextThatIsMissingOrTooLong()
    {
        var document = Document();

        Assert.Throws<ArgumentException>(() => TimelineMarkerAndNoteLibrary.AddNote(document, 0, "Review", ""));
        Assert.Throws<ArgumentException>(() => TimelineMarkerAndNoteLibrary.AddNote(document, 0, "Review", "   "));
        Assert.Throws<ArgumentException>(() => TimelineMarkerAndNoteLibrary.AddNote(
            document, 0, "Review", new string('x', TimelineMarkerAndNoteLibrary.MaxTitleLength + 1)));
        Assert.Throws<ArgumentException>(() => TimelineMarkerAndNoteLibrary.AddNote(
            document, 0, "Review", "A note", new string('x', TimelineMarkerAndNoteLibrary.MaxBodyLength + 1)));
        Assert.Throws<ArgumentException>(() => TimelineMarkerAndNoteLibrary.AddNote(
            document, 0, "Review", "A note", null, new string('x', TimelineMarkerAndNoteLibrary.MaxOwnerLength + 1)));

        Assert.Empty(Notes(document));
    }

    [Fact]
    public void AddNoteAcceptsTextAtItsExactLimit()
    {
        var document = Document();

        var note = TimelineMarkerAndNoteLibrary.AddNote(document, 0, "Review",
            new string('t', TimelineMarkerAndNoteLibrary.MaxTitleLength),
            new string('b', TimelineMarkerAndNoteLibrary.MaxBodyLength),
            new string('o', TimelineMarkerAndNoteLibrary.MaxOwnerLength));

        Assert.Equal(TimelineMarkerAndNoteLibrary.MaxTitleLength, note.Title.Length);
        Assert.Equal(TimelineMarkerAndNoteLibrary.MaxBodyLength, note.Body.Length);
        Assert.Equal(TimelineMarkerAndNoteLibrary.MaxOwnerLength, note.Owner.Length);
    }

    [Fact]
    public void AddNoteRefusesAFrameOutsideTheTimeline()
    {
        var document = Document();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => TimelineMarkerAndNoteLibrary.AddNote(document, -1, "Review", "A note"));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => TimelineMarkerAndNoteLibrary.AddNote(document, ProjectTimeline.MaxFrames + 1, "Review", "A note"));

        var last = TimelineMarkerAndNoteLibrary.AddNote(document, ProjectTimeline.MaxFrames, "Review", "At the very end");
        Assert.Equal(ProjectTimeline.MaxFrames, last.Frame);
    }

    [Fact]
    public void AddNoteRefusesANullDocument() =>
        Assert.Throws<ArgumentNullException>(() => TimelineMarkerAndNoteLibrary.AddNote(null!, 0, "Review", "A note"));

    [Fact]
    public void TheFirstNoteIsOneUndoStepThatTakesTheMarkerLayerWithIt()
    {
        var document = Document();
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;
        Assert.False(document.IsDirty);

        TimelineMarkerAndNoteLibrary.AddNote(document, 4, "Review", "Trim the opening");

        Assert.True(document.CanUndo);
        Assert.NotEqual(history, document.CurrentHistoryId);
        Assert.True(document.IsDirty);

        Assert.True(document.Undo());

        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Null(TimelineMarkerAndNoteLibrary.FindMarkerLayer(document.Snapshot.Manifest));
        Assert.Empty(Notes(document));
        Assert.False(document.IsDirty);
    }

    [Fact]
    public void AddingASecondNoteUndoesBackToTheFirstList()
    {
        var document = Document();
        var first = TimelineMarkerAndNoteLibrary.AddNote(document, 4, "Review", "Trim the opening");
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        var second = TimelineMarkerAndNoteLibrary.AddNote(document, 8, "Vfx", "Remove the boom");

        Assert.Equal(2, Notes(document).Count);
        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        var remaining = Assert.Single(Notes(document));
        Assert.Equal(first.Id, remaining.Id);
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public void TheReviewListHoldsAtMostMaxNotes()
    {
        var document = Document();
        for (int index = 0; index < TimelineMarkerAndNoteLibrary.MaxNotes; index++)
            TimelineMarkerAndNoteLibrary.AddNote(document, index % 100, "Review", $"Note {index}");

        Assert.Equal(TimelineMarkerAndNoteLibrary.MaxNotes, Notes(document).Count);
        Assert.Throws<InvalidOperationException>(
            () => TimelineMarkerAndNoteLibrary.AddNote(document, 0, "Review", "One too many"));
        Assert.Equal(TimelineMarkerAndNoteLibrary.MaxNotes, Notes(document).Count);
    }

    [Fact]
    public void AddNoteRefusesAnOpenTextDraftWithoutChangingAnything()
    {
        var document = Document();
        Assert.True(document.BeginTextDraft(null, new PointD(2, 2), null, Style()));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        Assert.Throws<InvalidOperationException>(
            () => TimelineMarkerAndNoteLibrary.AddNote(document, 0, "Review", "A note"));

        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Null(TimelineMarkerAndNoteLibrary.FindMarkerLayer(document.Snapshot.Manifest));
    }

    [Fact]
    public void AddNoteRefusesALockedMarkerLayerWithoutChangingAnything()
    {
        var document = Document();
        TimelineMarkerAndNoteLibrary.AddNote(document, 4, "Review", "First note");
        var marker = TimelineMarkerAndNoteLibrary.FindMarkerLayer(document.Snapshot.Manifest)!;
        Assert.True(document.SetLayerLocks(marker.Id, LayerLocks.All));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        Assert.Throws<ArgumentException>(
            () => TimelineMarkerAndNoteLibrary.AddNote(document, 8, "Vfx", "Second note"));

        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Single(Notes(document));
    }

    // ---- resolving a note ----

    [Fact]
    public void ResolveNoteMarksTheNoteInOneUndoableStep()
    {
        var document = Document();
        var note = TimelineMarkerAndNoteLibrary.AddNote(document, 4, "Review", "Trim the opening");
        Guid history = document.CurrentHistoryId;

        Assert.True(TimelineMarkerAndNoteLibrary.ResolveNote(document, note.Id));

        var resolved = Assert.Single(Notes(document));
        Assert.True(resolved.Resolved);
        Assert.Equal(note.Id, resolved.Id);
        Assert.Equal(note.Frame, resolved.Frame);
        Assert.Equal(note.Category, resolved.Category);
        Assert.Equal(note.Title, resolved.Title);
        Assert.NotEqual(history, document.CurrentHistoryId);

        Assert.True(document.Undo());

        Assert.False(Assert.Single(Notes(document)).Resolved);
        Assert.Equal(history, document.CurrentHistoryId);
    }

    [Fact]
    public void ResolveNoteOpensANoteAgain()
    {
        var document = Document();
        var note = TimelineMarkerAndNoteLibrary.AddNote(document, 4, "Review", "Trim the opening");
        Assert.True(TimelineMarkerAndNoteLibrary.ResolveNote(document, note.Id));

        Assert.True(TimelineMarkerAndNoteLibrary.ResolveNote(document, note.Id, resolved: false));

        Assert.False(Assert.Single(Notes(document)).Resolved);
    }

    [Fact]
    public void ResolvingToTheStatusTheNoteAlreadyHasPublishesNoStep()
    {
        var document = Document();
        var note = TimelineMarkerAndNoteLibrary.AddNote(document, 4, "Review", "Trim the opening");
        Assert.True(TimelineMarkerAndNoteLibrary.ResolveNote(document, note.Id));
        Guid history = document.CurrentHistoryId;

        Assert.True(TimelineMarkerAndNoteLibrary.ResolveNote(document, note.Id));

        Assert.Equal(history, document.CurrentHistoryId);
        // One Undo still walks back over the resolve itself, so no second resolve step was published.
        Assert.True(document.Undo());
        Assert.False(Assert.Single(Notes(document)).Resolved);
    }

    [Fact]
    public void ResolvingAnUnknownIdentityWritesNothing()
    {
        var document = Document();
        TimelineMarkerAndNoteLibrary.AddNote(document, 4, "Review", "Trim the opening");
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        Assert.False(TimelineMarkerAndNoteLibrary.ResolveNote(document, Guid.NewGuid()));

        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Single(Notes(document));
    }

    [Fact]
    public void ResolvingOnAProjectWithoutNotesReportsNoSuchNote()
    {
        var document = Document();
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        Assert.False(TimelineMarkerAndNoteLibrary.ResolveNote(document, Guid.NewGuid()));

        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Null(TimelineMarkerAndNoteLibrary.FindMarkerLayer(document.Snapshot.Manifest));
    }

    [Fact]
    public void ResolveNoteRefusesANullDocument() =>
        Assert.Throws<ArgumentNullException>(() => TimelineMarkerAndNoteLibrary.ResolveNote(null!, Guid.NewGuid()));

    // ---- listing and filtering ----

    [Fact]
    public void NotesAreListedByFrameThenTitle()
    {
        var document = Document();
        var later = TimelineMarkerAndNoteLibrary.AddNote(document, 10, "Review", "B second");
        var sameFrame = TimelineMarkerAndNoteLibrary.AddNote(document, 10, "Review", "A first");
        var earliest = TimelineMarkerAndNoteLibrary.AddNote(document, 5, "Vfx", "C earliest");

        var notes = Notes(document);

        Assert.Equal(new[] { earliest.Id, sameFrame.Id, later.Id }, notes.Select(note => note.Id).ToArray());
    }

    [Fact]
    public void BothFrameBoundsAreInclusive()
    {
        var document = Document();
        var ten = TimelineMarkerAndNoteLibrary.AddNote(document, 10, "Review", "At ten");
        var twenty = TimelineMarkerAndNoteLibrary.AddNote(document, 20, "Review", "At twenty");
        var thirty = TimelineMarkerAndNoteLibrary.AddNote(document, 30, "Review", "At thirty");

        var kept = TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot, startFrame: 10, endFrame: 20);

        Assert.Equal(new[] { ten.Id, twenty.Id }, kept.Select(note => note.Id).ToArray());
        Assert.Equal(3, Notes(document).Count);
        Assert.Equal(new[] { ten.Id, twenty.Id, thirty.Id }, Notes(document).Select(note => note.Id).ToArray());
    }

    [Fact]
    public void AFrameRangeThatOmitsABoundRunsToThatEnd()
    {
        var document = Document();
        var ten = TimelineMarkerAndNoteLibrary.AddNote(document, 10, "Review", "At ten");
        var twenty = TimelineMarkerAndNoteLibrary.AddNote(document, 20, "Review", "At twenty");

        var fromTen = TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot, startFrame: 10);
        var toTen = TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot, endFrame: 10);

        Assert.Equal(new[] { ten.Id, twenty.Id }, fromTen.Select(note => note.Id).ToArray());
        Assert.Equal(new[] { ten.Id }, toTen.Select(note => note.Id).ToArray());
    }

    [Fact]
    public void TheCategoryFilterIgnoresCase()
    {
        var document = Document();
        TimelineMarkerAndNoteLibrary.AddNote(document, 0, "Review", "A review note");
        TimelineMarkerAndNoteLibrary.AddNote(document, 1, "Vfx", "First cleanup");
        TimelineMarkerAndNoteLibrary.AddNote(document, 2, "vfx", "Second cleanup");

        var kept = TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot, categoryFilter: "vfx");

        Assert.Equal(2, kept.Count);
        Assert.All(kept, note => Assert.Equal(TimelineMarkerAndNoteLibrary.VfxCategory, note.Category));
    }

    [Fact]
    public void ListingAnEmptyProjectReturnsNothing() =>
        Assert.Empty(TimelineMarkerAndNoteLibrary.ListNotes(Document().Snapshot));

    [Fact]
    public void ListingRefusesAParameterItCannotUse()
    {
        var document = Document();
        TimelineMarkerAndNoteLibrary.AddNote(document, 10, "Review", "A note");

        Assert.Throws<ArgumentNullException>(() => TimelineMarkerAndNoteLibrary.ListNotes(null!));
        Assert.Throws<ArgumentException>(() => TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot, "Color"));
        Assert.Throws<ArgumentException>(() => TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot, "   "));
        Assert.Throws<ArgumentException>(() => TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot, null, 20, 10));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot, null, -1));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot, null, null, ProjectTimeline.MaxFrames + 1));
    }

    [Fact]
    public void ListingReadsAHandEditedStoreAndSkipsWhatItCannotUse()
    {
        var kept = Guid.NewGuid();
        var repeated = Guid.NewGuid();
        string store = Store(
            StoredRow(kept, 12, "Vfx", "Clean the wire"),
            StoredRow(repeated, 4, "review", "Trim the opening"),
            StoredRow(repeated, 4, "review", "Trim the opening"),
            "{\"frame\":8,\"category\":\"Review\",\"title\":\"No identity\"}",
            "{\"id\":\"" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "\",\"category\":\"Review\",\"title\":\"No frame\"}",
            StoredRow(Guid.NewGuid(), ProjectTimeline.MaxFrames + 1, "Review", "Past the end"),
            StoredRow(Guid.NewGuid(), 3, "Color", "Unknown category"),
            StoredRow(Guid.NewGuid(), 3, "Review", "   "),
            "\"not an object\"");

        var notes = TimelineMarkerAndNoteLibrary.ListNotes(Snapshot(MarkerLayer(store)));

        Assert.Equal(new[] { repeated, kept }, notes.Select(note => note.Id).ToArray());
        Assert.Equal(4, notes[0].Frame);
        Assert.Equal(TimelineMarkerAndNoteLibrary.ReviewCategory, notes[0].Category);
        Assert.Equal("", notes[0].Body);
        Assert.Equal("", notes[0].Owner);
        Assert.False(notes[0].Resolved);
    }

    [Fact]
    public void OnlyTheFirstMarkerLayerIsRead()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var snapshot = Snapshot(
            MarkerLayer(Store(StoredRow(first, 1, "Review", "First layer"))),
            MarkerLayer(Store(StoredRow(second, 2, "Review", "Second layer"))));

        var note = Assert.Single(TimelineMarkerAndNoteLibrary.ListNotes(snapshot));

        Assert.Equal(first, note.Id);
        Assert.Equal("First layer", note.Title);
    }

    [Fact]
    public void TheNoteStoreSurvivesASaveAndLoadRoundTrip()
    {
        var document = Document();
        var note = TimelineMarkerAndNoteLibrary.AddNote(document, 7, "Audio", "Drop the music", "Fade under the VO", "Miao");

        string json = ManifestJson.Serialize(document.Snapshot.Manifest);
        Assert.Contains(TimelineMarkerAndNoteLibrary.StorageKey, json);

        var reloaded = ManifestJson.Deserialize(json);
        var snapshot = new ProjectSnapshot
        {
            Manifest = reloaded,
            Images = new Dictionary<Guid, Surface>(),
            Masks = new Dictionary<Guid, MaskSurface>(),
        };

        Assert.NotNull(TimelineMarkerAndNoteLibrary.FindMarkerLayer(reloaded));
        var stored = Assert.Single(TimelineMarkerAndNoteLibrary.ListNotes(snapshot));
        Assert.Equal(note, stored);
    }

    // ---- the CSV cut sheet ----

    [Fact]
    public void CsvWritesAHeaderAndOneRowPerNote()
    {
        var first = new TimelineNoteItem
        {
            Id = Guid.NewGuid(), Frame = 24, Category = TimelineMarkerAndNoteLibrary.VfxCategory,
            Title = "Wire cleanup", Body = "Paint", Owner = "Miao",
        };
        var second = new TimelineNoteItem
        {
            Id = Guid.NewGuid(), Frame = 0, Category = TimelineMarkerAndNoteLibrary.ReviewCategory,
            Title = "Say \"hi\", now", Resolved = true,
        };

        string text = TimelineMarkerAndNoteLibrary.ExportNotesCsv([first, second], 24);

        Assert.Equal(
            "Id,Frame,Timecode,Category,Status,Owner,Title,Body\r\n"
            + StoredId(first.Id) + ",24,00:00:01:00,Vfx,Open,Miao,Wire cleanup,Paint\r\n"
            + StoredId(second.Id) + ",0,00:00:00:00,Review,Resolved,,\"Say \"\"hi\"\", now\",\r\n",
            text);
    }

    [Fact]
    public void CsvQuotesOnlyTheFieldsThatNeedItAndDoublesEmbeddedQuotes()
    {
        var note = new TimelineNoteItem
        {
            Frame = 0, Category = TimelineMarkerAndNoteLibrary.ReviewCategory,
            Title = "A, B", Body = "line1\nline2", Owner = "Doe, Jane",
        };

        string text = TimelineMarkerAndNoteLibrary.ExportNotesCsv([note], 24);

        Assert.EndsWith(",\"Doe, Jane\",\"A, B\",\"line1\nline2\"\r\n", text);
    }

    [Fact]
    public void CsvWritesTheHeaderAloneForNoNotes() =>
        Assert.Equal("Id,Frame,Timecode,Category,Status,Owner,Title,Body\r\n",
            TimelineMarkerAndNoteLibrary.ExportNotesCsv([], 24));

    [Fact]
    public void CsvKeepsTheOrderItWasGiven()
    {
        var later = new TimelineNoteItem { Frame = 20, Category = TimelineMarkerAndNoteLibrary.ReviewCategory, Title = "Later" };
        var earlier = new TimelineNoteItem { Frame = 10, Category = TimelineMarkerAndNoteLibrary.ReviewCategory, Title = "Earlier" };

        string[] rows = TimelineMarkerAndNoteLibrary.ExportNotesCsv([later, earlier], 24)
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(3, rows.Length);
        Assert.StartsWith(StoredId(later.Id) + ",20,", rows[1]);
        Assert.StartsWith(StoredId(earlier.Id) + ",10,", rows[2]);
    }

    [Fact]
    public void TheCsvSheetRefusesAParameterItCannotUse()
    {
        IReadOnlyList<TimelineNoteItem> notes = [new TimelineNoteItem { Frame = 0 }];

        Assert.Throws<ArgumentNullException>(() => TimelineMarkerAndNoteLibrary.ExportNotesCsv(null!, 24));
        foreach (double fps in new[] { 0d, -1d, double.NaN, double.PositiveInfinity, 1_001d })
            Assert.Throws<ArgumentException>(() => TimelineMarkerAndNoteLibrary.ExportNotesCsv(notes, fps));
    }

    // ---- the Markdown review sheet ----

    [Fact]
    public void MarkdownWritesTheReviewSheet()
    {
        var wire = new TimelineNoteItem
        {
            Frame = 24, Category = TimelineMarkerAndNoteLibrary.VfxCategory,
            Title = "Wire cleanup", Body = "Paint", Owner = "Miao",
        };
        var review = new TimelineNoteItem
        {
            Frame = 0, Category = TimelineMarkerAndNoteLibrary.ReviewCategory,
            Title = "Trim the opening", Resolved = true,
        };

        string[] lines = Lines(TimelineMarkerAndNoteLibrary.ExportNotesMarkdown([wire, review], 23.976));

        Assert.Equal("# Review notes", lines[0]);
        Assert.Equal("- **Frame rate:** 23.976 fps", lines[2]);
        Assert.Equal("- **Notes:** 2", lines[3]);
        Assert.Equal("- **Open:** 1", lines[4]);
        Assert.Equal("- **Resolved:** 1", lines[5]);
        Assert.Equal("- **Categories:** Review 1, Vfx 1", lines[6]);
        Assert.Equal("- **Span:** frames 0-24 (00:00:00:00 to 00:00:01:00)", lines[7]);
        Assert.Equal("| Frame | Timecode | Category | Status | Owner | Title | Note |", lines[9]);
        Assert.Equal("| ---: | --- | --- | --- | --- | --- | --- |", lines[10]);
        Assert.Equal("| 24 | 00:00:01:00 | Vfx | Open | Miao | Wire cleanup | Paint |", lines[11]);
        Assert.Equal("| 0 | 00:00:00:00 | Review | Resolved |  | Trim the opening |  |", lines[12]);
    }

    [Fact]
    public void MarkdownEscapesTheCharactersThatWouldBreakTheTable()
    {
        var note = new TimelineNoteItem
        {
            Frame = 0, Category = TimelineMarkerAndNoteLibrary.ReviewCategory,
            Title = "A | B \\ C", Body = "line1\nline2",
        };

        string text = TimelineMarkerAndNoteLibrary.ExportNotesMarkdown([note], 24);

        Assert.Contains("| A \\| B \\\\ C | line1<br>line2 |", text);
    }

    [Fact]
    public void MarkdownSaysWhenThereAreNoNotes()
    {
        string text = TimelineMarkerAndNoteLibrary.ExportNotesMarkdown([], 24);

        Assert.Contains("_No review notes._", text);
        Assert.Contains("- **Notes:** 0", text);
        Assert.Contains("- **Open:** 0", text);
        Assert.Contains("- **Resolved:** 0", text);
        Assert.Contains("- **Categories:** none", text);
        Assert.DoesNotContain("- **Span:**", text);
        Assert.DoesNotContain("| Frame |", text);
    }

    [Theory]
    [InlineData(24d, "24 fps")]
    [InlineData(23.976d, "23.976 fps")]
    [InlineData(29.97d, "29.97 fps")]
    [InlineData(60d, "60 fps")]
    public void MarkdownPrintsTheFrameRateWithoutTrailingZeroes(double fps, string expected)
    {
        Assert.Contains("- **Frame rate:** " + expected, TimelineMarkerAndNoteLibrary.ExportNotesMarkdown([], fps));
    }

    [Fact]
    public void TheMarkdownSheetRefusesAParameterItCannotUse()
    {
        IReadOnlyList<TimelineNoteItem> notes = [new TimelineNoteItem { Frame = 0 }];

        Assert.Throws<ArgumentNullException>(() => TimelineMarkerAndNoteLibrary.ExportNotesMarkdown(null!, 24));
        foreach (double fps in new[] { 0d, -1d, double.NaN, double.PositiveInfinity, 1_001d })
            Assert.Throws<ArgumentException>(() => TimelineMarkerAndNoteLibrary.ExportNotesMarkdown(notes, fps));
    }

    // ---- the public vocabulary ----

    [Theory]
    [InlineData(24d, 0, "00:00:00:00")]
    [InlineData(24d, 23, "00:00:00:23")]
    [InlineData(24d, 24, "00:00:01:00")]
    [InlineData(24d, 1440, "00:01:00:00")]
    [InlineData(24d, 86400, "01:00:00:00")]
    [InlineData(24d, 216000, "02:30:00:00")]
    [InlineData(30d, 1800, "00:01:00:00")]
    [InlineData(25d, 25, "00:00:01:00")]
    [InlineData(1d, 59, "00:00:59:00")]
    [InlineData(1d, 60, "00:01:00:00")]
    [InlineData(1000d, 999, "00:00:00:999")]
    [InlineData(23.976d, 24, "00:00:01:00")]
    [InlineData(29.97d, 30, "00:00:01:00")]
    public void TimecodeCountsHoursMinutesSecondsAndFramesAtTheNearestWholeRate(double fps, int frame, string expected) =>
        Assert.Equal(expected, TimelineMarkerAndNoteLibrary.FormatTimecode(frame, fps));

    [Fact]
    public void TimecodeRefusesAFrameBeforeTheStart() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => TimelineMarkerAndNoteLibrary.FormatTimecode(-1, 24));

    [Theory]
    [InlineData(0d)]
    [InlineData(-24d)]
    [InlineData(1_001d)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void TimecodeRefusesARateItCannotCountAt(double fps) =>
        Assert.Throws<ArgumentException>(() => TimelineMarkerAndNoteLibrary.FormatTimecode(0, fps));

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("review", "Review")]
    [InlineData(" VFX ", "Vfx")]
    [InlineData("Audio", "Audio")]
    [InlineData("todo", "Todo")]
    [InlineData("Color", null)]
    [InlineData("reviewing", null)]
    public void CategoryNormalizationKeepsOnlyTheFourKnownCategories(string? requested, string? expected) =>
        Assert.Equal(expected, TimelineMarkerAndNoteLibrary.NormalizeCategory(requested));

    [Fact]
    public void TheFourCategoriesAreListedInReviewOrder()
    {
        Assert.Equal(
            new[]
            {
                TimelineMarkerAndNoteLibrary.ReviewCategory, TimelineMarkerAndNoteLibrary.VfxCategory,
                TimelineMarkerAndNoteLibrary.AudioCategory, TimelineMarkerAndNoteLibrary.TodoCategory,
            },
            TimelineMarkerAndNoteLibrary.Categories.ToArray());
        Assert.Equal(4, TimelineMarkerAndNoteLibrary.Categories.Count);
    }

    [Fact]
    public void AMarkerLayerIsOneWhoseEffectsRecordHoldsANoteStore()
    {
        string key = TimelineMarkerAndNoteLibrary.StorageKey;

        Assert.False(TimelineMarkerAndNoteLibrary.IsMarkerLayer(Layer(null)));
        Assert.False(TimelineMarkerAndNoteLibrary.IsMarkerLayer(Layer("\"not an object\"")));
        Assert.False(TimelineMarkerAndNoteLibrary.IsMarkerLayer(Layer("{}")));
        Assert.False(TimelineMarkerAndNoteLibrary.IsMarkerLayer(Layer("{\"" + key + "\":[]}")));
        Assert.False(TimelineMarkerAndNoteLibrary.IsMarkerLayer(Layer("{\"" + key + "\":\"text\"}")));
        Assert.True(TimelineMarkerAndNoteLibrary.IsMarkerLayer(Layer("{\"" + key + "\":{}}")));
        Assert.True(TimelineMarkerAndNoteLibrary.IsMarkerLayer(MarkerLayer(Store())));
    }

    [Fact]
    public void AMarkerLayerRefusesANullLayer() =>
        Assert.Throws<ArgumentNullException>(() => TimelineMarkerAndNoteLibrary.IsMarkerLayer(null!));

    [Fact]
    public void TheMarkerLayerIsFoundAmongOrdinaryLayers()
    {
        var ordinary = Layer(null);
        ordinary.Name = "Foreground";
        ordinary.ImageFile = ProjectValidator.Uuid(ordinary.Id) + ".png";
        var marker = MarkerLayer(Store(StoredRow(Guid.NewGuid(), 3, "Review", "A note")));

        var found = TimelineMarkerAndNoteLibrary.FindMarkerLayer(Snapshot(ordinary, marker).Manifest);

        Assert.NotNull(found);
        Assert.Equal(marker.Id, found!.Id);
        Assert.Null(TimelineMarkerAndNoteLibrary.FindMarkerLayer(Snapshot(ordinary).Manifest));
    }

    [Fact]
    public void FindingTheMarkerLayerRefusesANullManifest() =>
        Assert.Throws<ArgumentNullException>(() => TimelineMarkerAndNoteLibrary.FindMarkerLayer(null!));

    // ---- fixtures ----

    private static EditorDocument Document() => EditorDocument.Create(CanvasWidth, CanvasHeight);

    private static IReadOnlyList<TimelineNoteItem> Notes(EditorDocument document) =>
        TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot);

    private static LayerTextStyle Style() => new()
    {
        Content = "draft",
        FontName = "Segoe UI",
        FontSize = 24,
        Red = 1,
        Green = 1,
        Blue = 1,
        Alignment = TextAlignment.Left,
        Tracking = 0,
        Leading = 0,
    };

    private static string StoredId(Guid id) => id.ToString("D").ToUpperInvariant();

    private static string[] Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    /// <summary>The marker layer's own effects record, in the manifest's camelCase shape.</summary>
    private static string Store(params string[] entries) =>
        "{\"" + TimelineMarkerAndNoteLibrary.StorageKey + "\":{\"version\":"
        + TimelineMarkerAndNoteLibrary.StorageVersion + ",\"notes\":[" + string.Join(",", entries) + "]}}";

    private static string StoredRow(Guid id, int frame, string category, string title) =>
        "{\"id\":\"" + StoredId(id) + "\",\"frame\":" + frame
        + ",\"category\":\"" + category + "\",\"title\":\"" + title + "\"}";

    private static JsonElement Effects(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static ProjectLayerRecord MarkerLayer(string store)
    {
        var layer = Layer(null);
        layer.Name = TimelineMarkerAndNoteLibrary.MarkerLayerName;
        layer.IsVisible = false;
        layer.Effects = Effects(store);
        return layer;
    }

    private static ProjectLayerRecord Layer(string? effectsJson)
    {
        var layer = new ProjectLayerRecord
        {
            Id = Guid.NewGuid(),
            Name = "A layer",
            IsVisible = true,
            Transform = new LayerTransform(),
        };
        if (effectsJson is not null) layer.Effects = Effects(effectsJson);
        return layer;
    }

    private static ProjectSnapshot Snapshot(params ProjectLayerRecord[] layers) => new()
    {
        Manifest = new ProjectManifest
        {
            DocumentId = Guid.NewGuid(),
            Width = CanvasWidth,
            Height = CanvasHeight,
            Layers = [.. layers],
        },
        Images = new Dictionary<Guid, Surface>(),
        Masks = new Dictionary<Guid, MaskSurface>(),
    };
}
