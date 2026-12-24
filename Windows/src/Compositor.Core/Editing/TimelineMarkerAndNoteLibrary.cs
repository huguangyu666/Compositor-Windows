using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Compositor.Core;

/// <summary>
/// One director's note on a timeline frame: a review comment, a VFX request, a sound cue or a to-do.
/// <para>
/// A note is a plain value. <see cref="Id"/> identifies it across saves, <see cref="Frame"/> is the
/// timeline frame it hangs on, <see cref="Category"/> is one of the four names
/// <see cref="TimelineMarkerAndNoteLibrary.Categories"/> lists, <see cref="Title"/> is the one-line
/// summary a review sheet prints, <see cref="Body"/> carries the longer direction,
/// <see cref="Owner"/> names the person the note is assigned to, and <see cref="Resolved"/> is its
/// status.
/// </para>
/// </summary>
public sealed record TimelineNoteItem
{
    /// <summary>Stable identity of the note; it survives a save and a status edit.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>The timeline frame the note hangs on, 0 through <see cref="ProjectTimeline.MaxFrames"/>.</summary>
    public int Frame { get; init; }

    /// <summary>One of <see cref="TimelineMarkerAndNoteLibrary.Categories"/>, spelled canonically.</summary>
    public string Category { get; init; } = TimelineMarkerAndNoteLibrary.ReviewCategory;

    /// <summary>The one-line summary a review sheet prints.</summary>
    public string Title { get; init; } = "";

    /// <summary>The longer direction, or an empty string when the title says it all.</summary>
    public string Body { get; init; } = "";

    /// <summary>The person the note is assigned to, or an empty string when it has no owner.</summary>
    public string Owner { get; init; } = "";

    /// <summary>Whether the note has been addressed.</summary>
    public bool Resolved { get; init; }
}

/// <summary>
/// Director review annotations for a timeline: structured notes on individual frames, filtered by
/// category and frame range, and exported as a CSV cut sheet or a Markdown review list.
/// <para>
/// <b>Where the notes live.</b> A note is not a format field of its own — the project format version is
/// deliberately left alone. A document that has notes gains one hidden, asset-free marker layer named
/// <see cref="MarkerLayerName"/> and holds the whole list in that layer's opaque <c>effects</c> record
/// under <see cref="StorageKey"/>. That record is legal for every format version Windows reads (a
/// blank layer needs no image, no mask and no folder parent), <see cref="ProjectValidator"/> accepts it
/// unchanged, and the opaque JSON round-trips through <see cref="ProjectStore"/> byte for byte. It also
/// renders nothing: the layer is invisible, carries no image, and the effects reader sees no effect
/// kind it understands in the payload and therefore no effects at all. Hidden marker layers are the
/// established way a project carries review metadata, and this one is the same shape.
/// </para>
/// <para>
/// <b>Editing.</b> <see cref="AddNote"/> and <see cref="ResolveNote"/> each run on the document's
/// detached automation fork, so one <see cref="EditorDocument.Undo"/> puts the notes — and the marker
/// layer itself when the first note created it — back exactly as they were, and a refused request
/// publishes no history step at all. Reading never touches the document:
/// <see cref="ListNotes(ProjectSnapshot, string?, int?, int?)"/> takes a snapshot and only parses it.
/// </para>
/// <para>
/// <b>Exports.</b> <see cref="ExportNotesCsv"/> writes one RFC 4180 row per note, quoting only the
/// fields that need it, so the sheet opens as a clean table and remains exactly readable.
/// <see cref="ExportNotesMarkdown"/> writes the same list as a review sheet a director can paste into a
/// ticket, with counts, a frame span and a table. Both take the frame rate because a note is stored as
/// a frame and a review sheet is read as a timecode.
/// </para>
/// </summary>
public static class TimelineMarkerAndNoteLibrary
{
    /// <summary>A general review comment: the default category.</summary>
    public const string ReviewCategory = "Review";

    /// <summary>A visual-effects request: cleanup, keying, a new element.</summary>
    public const string VfxCategory = "Vfx";

    /// <summary>A sound cue: a hit, a drop, a level or a mute.</summary>
    public const string AudioCategory = "Audio";

    /// <summary>A production to-do that is not about the picture itself.</summary>
    public const string TodoCategory = "Todo";

    /// <summary>The four categories, in the order a review sheet lists them.</summary>
    public static IReadOnlyList<string> Categories { get; } = [ReviewCategory, VfxCategory, AudioCategory, TodoCategory];

    /// <summary>The name of the hidden layer that carries the notes.</summary>
    public const string MarkerLayerName = "Review Notes";

    /// <summary>The opaque <c>effects</c> property the note store is written under.</summary>
    public const string StorageKey = "compositorReviewNotes";

    /// <summary>The store's own version, so a later reader can tell a shape it knows from one it does not.</summary>
    public const int StorageVersion = 1;

    /// <summary>The most notes one project holds; the list lives inside the manifest and stays bounded.</summary>
    public const int MaxNotes = 256;

    /// <summary>Longest accepted title, in UTF-16 characters.</summary>
    public const int MaxTitleLength = 500;

    /// <summary>Longest accepted body, in UTF-16 characters.</summary>
    public const int MaxBodyLength = 8_000;

    /// <summary>Longest accepted owner name, in UTF-16 characters.</summary>
    public const int MaxOwnerLength = 200;

    private const string AddOperation = "Add review note";
    private const string ResolveOperation = "Resolve review note";
    private const string LineEnding = "\r\n";

    /// <summary>
    /// Adds one note at <paramref name="frame"/> and returns it. The category must be one of
    /// <see cref="Categories"/> (case does not matter and the canonical spelling is stored), the title
    /// must be nonempty, and a blank body or owner is stored as an empty string. The whole call is one
    /// undoable step: the marker layer is created when the first note arrives and left untouched
    /// otherwise.
    /// </summary>
    /// <param name="document">The open document; nothing is published when the request is refused.</param>
    /// <param name="frame">Timeline frame the note hangs on, 0 through <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="category">One of <see cref="Categories"/>.</param>
    /// <param name="title">One-line summary a review sheet prints.</param>
    /// <param name="body">Optional longer direction.</param>
    /// <param name="owner">Optional assignee.</param>
    /// <returns>The stored note, with the identity later calls resolve it by.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    /// <exception cref="ArgumentException">A category or text value is missing, unknown or too long.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frame"/> is outside the timeline's range.</exception>
    /// <exception cref="InvalidOperationException">The project already holds <see cref="MaxNotes"/> notes,
    /// the document has an open text draft, or the marker layer is locked.</exception>
    public static TimelineNoteItem AddNote(EditorDocument document, int frame, string category, string title,
        string? body = null, string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(document);

        string normalizedCategory = NormalizeCategory(category)
            ?? throw new ArgumentException($"'{category}' is not a review category; use "
                + string.Join(", ", Categories) + ".", nameof(category));
        string normalizedTitle = NormalizeText(title, nameof(title), MaxTitleLength, required: true);
        string normalizedBody = NormalizeText(body, nameof(body), MaxBodyLength, required: false);
        string normalizedOwner = NormalizeText(owner, nameof(owner), MaxOwnerLength, required: false);
        ValidateFrame(frame, nameof(frame));

        var notes = ReadNotes(document.Snapshot.Manifest);
        if (notes.Count >= MaxNotes)
            throw new InvalidOperationException($"The review list is full: {MaxNotes} notes is the most one project holds.");

        var note = new TimelineNoteItem
        {
            Id = Guid.NewGuid(),
            Frame = frame,
            Category = normalizedCategory,
            Title = normalizedTitle,
            Body = normalizedBody,
            Owner = normalizedOwner,
            Resolved = false,
        };
        notes.Add(note);
        document.ApplyAutomation(draft => WriteNotes(draft.Snapshot.Manifest, notes), AddOperation);
        return note;
    }

    /// <summary>
    /// The notes a project holds, in ascending frame order. Both frame bounds are inclusive, so
    /// <c>startFrame: 10, endFrame: 20</c> keeps the notes on frames 10 through 20; either bound may be
    /// omitted. A category filter keeps only that category, accepting any casing of
    /// <see cref="Categories"/>.
    /// </summary>
    /// <param name="snapshot">The project to read; its manifest is only parsed, never changed.</param>
    /// <param name="categoryFilter">One of <see cref="Categories"/>, or null for every category.</param>
    /// <param name="startFrame">First frame to keep, inclusive; null starts at frame zero.</param>
    /// <param name="endFrame">Last frame to keep, inclusive; null runs to the end.</param>
    /// <returns>The matching notes, sorted by frame and then by title.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> is null.</exception>
    /// <exception cref="ArgumentException">The category is unknown or <paramref name="startFrame"/> is
    /// greater than <paramref name="endFrame"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A frame bound is outside the timeline's range.</exception>
    public static IReadOnlyList<TimelineNoteItem> ListNotes(ProjectSnapshot snapshot, string? categoryFilter = null,
        int? startFrame = null, int? endFrame = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        string? category = null;
        if (categoryFilter is not null)
            category = NormalizeCategory(categoryFilter)
                ?? throw new ArgumentException($"'{categoryFilter}' is not a review category; use "
                    + string.Join(", ", Categories) + ".", nameof(categoryFilter));
        if (startFrame is { } first) ValidateFrame(first, nameof(startFrame));
        if (endFrame is { } last) ValidateFrame(last, nameof(endFrame));
        if (startFrame is { } from && endFrame is { } to && from > to)
            throw new ArgumentException("startFrame must not be greater than endFrame.", nameof(startFrame));

        IEnumerable<TimelineNoteItem> matching = ReadNotes(snapshot.Manifest);
        if (category is not null)
            matching = matching.Where(note => string.Equals(note.Category, category, StringComparison.Ordinal));
        if (startFrame is { } lower) matching = matching.Where(note => note.Frame >= lower);
        if (endFrame is { } upper) matching = matching.Where(note => note.Frame <= upper);

        return [.. matching
            .OrderBy(note => note.Frame)
            .ThenBy(note => note.Title, StringComparer.Ordinal)
            .ThenBy(note => note.Id)];
    }

    /// <summary>
    /// Marks one note resolved or open again as a single undoable step. Asking for the status the note
    /// already has succeeds without publishing a step, so a client can retry safely.
    /// </summary>
    /// <param name="document">The open document.</param>
    /// <param name="noteId">Identity of the note to change.</param>
    /// <param name="resolved">The new status; <see langword="true"/> resolves the note.</param>
    /// <returns><see langword="true"/> when the note exists and now has that status — including the
    /// no-op where it already had it — and <see langword="false"/> when no note has that identity.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The document has an open text draft, or the marker layer
    /// is locked.</exception>
    public static bool ResolveNote(EditorDocument document, Guid noteId, bool resolved = true)
    {
        ArgumentNullException.ThrowIfNull(document);

        var notes = ReadNotes(document.Snapshot.Manifest);
        int index = notes.FindIndex(note => note.Id == noteId);
        if (index < 0) return false;
        if (notes[index].Resolved == resolved) return true;

        notes[index] = notes[index] with { Resolved = resolved };
        document.ApplyAutomation(draft => WriteNotes(draft.Snapshot.Manifest, notes), ResolveOperation);
        return true;
    }

    /// <summary>
    /// Writes the notes as a CSV review sheet: a header row and one row per note, with its identity,
    /// frame, timecode, category, status, owner, title and body. Fields are quoted only when they hold a
    /// comma, a quote or a line break, and an embedded quote is doubled — the RFC 4180 rules a
    /// spreadsheet reads and a parser can read back. Notes keep the order they are given in.
    /// </summary>
    /// <param name="notes">The notes to write; may be empty, which yields the header row alone.</param>
    /// <param name="fps">Frame rate the timecodes are counted at, greater than zero.</param>
    /// <returns>The CSV document, using CRLF line endings.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="notes"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="fps"/> is not a finite rate greater than zero.</exception>
    public static string ExportNotesCsv(IReadOnlyList<TimelineNoteItem> notes, double fps)
    {
        ArgumentNullException.ThrowIfNull(notes);
        ValidateFps(fps);

        var text = new StringBuilder(notes.Count * 96 + 128);
        text.Append("Id,Frame,Timecode,Category,Status,Owner,Title,Body").Append(LineEnding);
        foreach (var note in notes)
        {
            text.Append(CsvField(note.Id.ToString("D").ToUpperInvariant())).Append(',')
                .Append(note.Frame.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(FormatTimecode(note.Frame, fps)).Append(',')
                .Append(CsvField(note.Category)).Append(',')
                .Append(note.Resolved ? "Resolved" : "Open").Append(',')
                .Append(CsvField(note.Owner)).Append(',')
                .Append(CsvField(note.Title)).Append(',')
                .Append(CsvField(note.Body)).Append(LineEnding);
        }
        return text.ToString();
    }

    /// <summary>
    /// Writes the notes as a Markdown review sheet: a heading, the frame rate, the note and status
    /// counts, the categories in use, the frame span, and a table with one row per note. Pipes and line
    /// breaks inside a title or body are escaped so the table keeps its columns. An empty list still
    /// produces a readable sheet that says so. Notes keep the order they are given in.
    /// </summary>
    /// <param name="notes">The notes to write; may be empty.</param>
    /// <param name="fps">Frame rate the timecodes are counted at, greater than zero.</param>
    /// <returns>The Markdown document.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="notes"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="fps"/> is not a finite rate greater than zero.</exception>
    public static string ExportNotesMarkdown(IReadOnlyList<TimelineNoteItem> notes, double fps)
    {
        ArgumentNullException.ThrowIfNull(notes);
        ValidateFps(fps);

        int resolved = notes.Count(note => note.Resolved);
        var text = new StringBuilder(notes.Count * 112 + 384);
        text.AppendLine("# Review notes");
        text.AppendLine();
        text.AppendLine($"- **Frame rate:** {FormatRate(fps)} fps");
        text.AppendLine($"- **Notes:** {notes.Count}");
        text.AppendLine($"- **Open:** {notes.Count - resolved}");
        text.AppendLine($"- **Resolved:** {resolved}");
        text.AppendLine($"- **Categories:** {CategorySummary(notes)}");
        if (notes.Count > 0)
        {
            int first = notes.Min(note => note.Frame), last = notes.Max(note => note.Frame);
            text.AppendLine($"- **Span:** frames {first}-{last} "
                + $"({FormatTimecode(first, fps)} to {FormatTimecode(last, fps)})");
        }
        text.AppendLine();

        if (notes.Count == 0)
        {
            text.AppendLine("_No review notes._");
            return text.ToString();
        }

        text.AppendLine("| Frame | Timecode | Category | Status | Owner | Title | Note |");
        text.AppendLine("| ---: | --- | --- | --- | --- | --- | --- |");
        foreach (var note in notes)
        {
            text.Append("| ").Append(note.Frame.ToString(CultureInfo.InvariantCulture))
                .Append(" | ").Append(FormatTimecode(note.Frame, fps))
                .Append(" | ").Append(MarkdownCell(note.Category))
                .Append(" | ").Append(note.Resolved ? "Resolved" : "Open")
                .Append(" | ").Append(MarkdownCell(note.Owner))
                .Append(" | ").Append(MarkdownCell(note.Title))
                .Append(" | ").Append(MarkdownCell(note.Body))
                .Append(" |").AppendLine();
        }
        return text.ToString();
    }

    /// <summary>
    /// One frame as a non-drop-frame <c>HH:MM:SS:FF</c> timecode at <paramref name="fps"/>. A fractional
    /// rate counts its frame field against the nearest whole number of frames per second, which is what a
    /// review sheet expects for 23.976 or 29.97 material.
    /// </summary>
    /// <param name="frame">The frame to convert; it must not be negative.</param>
    /// <param name="fps">Frame rate, greater than zero.</param>
    /// <returns>The timecode, zero-padded.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frame"/> is negative.</exception>
    /// <exception cref="ArgumentException"><paramref name="fps"/> is not a finite rate greater than zero.</exception>
    public static string FormatTimecode(int frame, double fps)
    {
        if (frame < 0) throw new ArgumentOutOfRangeException(nameof(frame), frame, "A frame must not be negative.");
        ValidateFps(fps);

        int rate = Math.Max(1, (int)Math.Round(fps, MidpointRounding.AwayFromZero));
        long frames = frame % rate;
        long seconds = frame / rate;
        long minutes = seconds / 60 % 60;
        long hours = seconds / 3600;
        return FormattableString.Invariant($"{hours:00}:{minutes:00}:{seconds % 60:00}:{frames:00}");
    }

    /// <summary>
    /// The canonical spelling of a category, or null when the value is blank or not one of
    /// <see cref="Categories"/>. Matching ignores case and surrounding whitespace, so <c>vfx</c>
    /// arrives as <see cref="VfxCategory"/>.
    /// </summary>
    /// <param name="category">The value to normalize.</param>
    /// <returns>The canonical category name, or null.</returns>
    public static string? NormalizeCategory(string? category)
    {
        if (string.IsNullOrWhiteSpace(category)) return null;
        string trimmed = category.Trim();
        foreach (string known in Categories)
            if (string.Equals(known, trimmed, StringComparison.OrdinalIgnoreCase)) return known;
        return null;
    }

    /// <summary>Whether a layer is the hidden marker layer that carries the note store.</summary>
    /// <param name="layer">The layer to test.</param>
    /// <returns><see langword="true"/> when its opaque <c>effects</c> record holds a note store.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="layer"/> is null.</exception>
    public static bool IsMarkerLayer(ProjectLayerRecord layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (layer.Effects is not { } effects) return false;
        return effects.ValueKind == JsonValueKind.Object
            && effects.TryGetProperty(StorageKey, out var store)
            && store.ValueKind == JsonValueKind.Object;
    }

    /// <summary>The marker layer a project carries, or null when it has no notes.</summary>
    /// <param name="manifest">The manifest to search.</param>
    /// <exception cref="ArgumentNullException"><paramref name="manifest"/> is null.</exception>
    public static ProjectLayerRecord? FindMarkerLayer(ProjectManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        foreach (var layer in manifest.Layers)
        {
            if (IsMarkerLayer(layer)) return layer;
        }
        return null;
    }

    /// <summary>Reads the stored notes from the first marker layer, deduplicated by identity.</summary>
    private static List<TimelineNoteItem> ReadNotes(ProjectManifest manifest)
    {
        var notes = new List<TimelineNoteItem>();
        foreach (var layer in manifest.Layers)
        {
            if (!IsMarkerLayer(layer) || layer.Effects is not { } effects) continue;
            AppendStoredNotes(effects, notes);
            break;
        }
        if (notes.Count > 1)
        {
            // A damaged or hand-edited store can repeat an identity; a review sheet lists a note once.
            var seen = new HashSet<Guid>();
            notes = [.. notes.Where(note => seen.Add(note.Id))];
        }
        return notes;
    }

    /// <summary>Parses the note array out of one marker layer's effects record, skipping malformed rows.</summary>
    private static void AppendStoredNotes(JsonElement effects, List<TimelineNoteItem> notes)
    {
        if (!effects.TryGetProperty(StorageKey, out var store) || store.ValueKind != JsonValueKind.Object) return;
        if (!store.TryGetProperty("notes", out var array) || array.ValueKind != JsonValueKind.Array) return;

        foreach (var entry in array.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            if (ReadGuid(entry, "id") is not { } id) continue;
            if (ReadInteger(entry, "frame") is not { } frame) continue;
            if (frame is < 0 or > ProjectTimeline.MaxFrames) continue;
            if (NormalizeCategory(ReadString(entry, "category")) is not { } category) continue;
            string? title = ReadString(entry, "title");
            if (string.IsNullOrWhiteSpace(title)) continue;

            notes.Add(new TimelineNoteItem
            {
                Id = id,
                Frame = frame,
                Category = category,
                Title = title,
                Body = ReadString(entry, "body") ?? "",
                Owner = ReadString(entry, "owner") ?? "",
                Resolved = ReadBoolean(entry, "resolved"),
            });
        }
    }

    /// <summary>
    /// Writes the whole list into the marker layer, creating the hidden layer when the first note
    /// arrives and removing it again when the list becomes empty. Every marker layer a duplicated or
    /// hand-edited project carries is kept in sync, so a later read cannot disagree with what was just
    /// written.
    /// </summary>
    private static void WriteNotes(ProjectManifest manifest, IReadOnlyList<TimelineNoteItem> notes)
    {
        var markers = new List<ProjectLayerRecord>();
        foreach (var layer in manifest.Layers)
        {
            if (IsMarkerLayer(layer)) markers.Add(layer);
        }

        if (notes.Count == 0)
        {
            foreach (var marker in markers) manifest.Layers.Remove(marker);
            if (markers.Count > 0 && manifest.ActiveLayerId is { } active && markers.Exists(marker => marker.Id == active))
                manifest.ActiveLayerId = null;
            return;
        }

        JsonElement store = BuildStore(notes);
        if (markers.Count == 0)
        {
            var marker = new ProjectLayerRecord
            {
                Id = Guid.NewGuid(),
                Name = MarkerLayerName,
                IsVisible = false,
                IsGroup = false,
                Opacity = 1,
                BlendMode = LayerBlendMode.Normal,
                Transform = new LayerTransform
                {
                    Origin = PointD.Zero,
                    Size = new SizeD(manifest.Width, manifest.Height),
                },
            };
            manifest.Layers.Add(marker);
            markers.Add(marker);
        }

        foreach (var marker in markers)
        {
            marker.IsVisible = false;
            marker.Effects = store;
        }
    }

    /// <summary>Serializes the note list into the opaque effects record, in the manifest's camelCase shape.</summary>
    private static JsonElement BuildStore(IReadOnlyList<TimelineNoteItem> notes)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject(StorageKey);
            writer.WriteNumber("version", StorageVersion);
            writer.WriteStartArray("notes");
            foreach (var note in notes)
            {
                writer.WriteStartObject();
                writer.WriteString("id", note.Id.ToString("D").ToUpperInvariant());
                writer.WriteNumber("frame", note.Frame);
                writer.WriteString("category", note.Category);
                writer.WriteString("title", note.Title);
                writer.WriteString("body", note.Body);
                if (note.Owner.Length > 0) writer.WriteString("owner", note.Owner);
                writer.WriteBoolean("resolved", note.Resolved);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? ReadInteger(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number)
            ? number : null;

    private static bool ReadBoolean(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True;

    private static Guid? ReadGuid(JsonElement element, string name) =>
        Guid.TryParse(ReadString(element, name), out var id) ? id : null;

    /// <summary>Trims a caller's text and holds it to its length; a missing optional value becomes empty.</summary>
    private static string NormalizeText(string? value, string parameterName, int maximumLength, bool required)
    {
        string text = value?.Trim() ?? "";
        if (required && text.Length == 0)
            throw new ArgumentException("A review note needs a title.", parameterName);
        if (text.Length > maximumLength)
            throw new ArgumentException($"A review note value may hold at most {maximumLength} characters.", parameterName);
        return text;
    }

    private static void ValidateFrame(int frame, string parameterName)
    {
        if (frame is < 0 or > ProjectTimeline.MaxFrames)
            throw new ArgumentOutOfRangeException(parameterName, frame,
                $"A frame must be from 0 to {ProjectTimeline.MaxFrames}.");
    }

    private static void ValidateFps(double fps)
    {
        if (!double.IsFinite(fps) || fps <= 0 || fps > 1_000)
            throw new ArgumentException("A frame rate must be greater than zero and at most 1000.", nameof(fps));
    }

    private static string FormatRate(double fps) => fps.ToString("0.###", CultureInfo.InvariantCulture);

    private static string CategorySummary(IReadOnlyList<TimelineNoteItem> notes)
    {
        var parts = new List<string>(Categories.Count);
        foreach (string category in Categories)
        {
            int count = notes.Count(note => string.Equals(note.Category, category, StringComparison.Ordinal));
            if (count > 0) parts.Add($"{category} {count}");
        }
        return parts.Count == 0 ? "none" : string.Join(", ", parts);
    }

    private static string CsvField(string value)
    {
        if (!value.Contains(',') && !value.Contains('"') && !value.Contains('\r') && !value.Contains('\n')) return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string MarkdownCell(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("|", "\\|", StringComparison.Ordinal)
        .Replace("\r\n", "<br>", StringComparison.Ordinal)
        .Replace("\n", "<br>", StringComparison.Ordinal)
        .Replace("\r", "<br>", StringComparison.Ordinal);
}
