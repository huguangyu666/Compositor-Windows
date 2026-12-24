using System.Globalization;
using System.Text;

namespace Compositor.Core;

/// <summary>
/// One shot of an edit list: the source it was cut from, the editorial name it carries and the frame
/// range it occupies on the record timeline.
/// <para>
/// Frames are zero-based and the range is half-open — <see cref="StartFrame"/> is the first frame the
/// shot shows and <see cref="EndFrame"/> is the first frame that belongs to the next shot — which is the
/// same convention <see cref="LayerAnimationTrack.InFrame"/> and
/// <see cref="LayerAnimationTrack.OutFrame"/> use, so a shot reads straight off the track it came from.
/// </para>
/// </summary>
public sealed record TimelineShot
{
    /// <summary>One-based edit number, the number an EDL prints in its first three columns.</summary>
    public required int Number { get; init; }

    /// <summary>The reel or tape name the exporter writes: upper-case letters and digits, at most eight.</summary>
    public required string Reel { get; init; }

    /// <summary>The shot's editorial name, which an EDL prints after <c>* FROM CLIP NAME:</c>.</summary>
    public required string ClipName { get; init; }

    /// <summary>The media asset the shot was cut from, when it is a media clip; otherwise null.</summary>
    public string? SourceFile { get; init; }

    /// <summary>First frame of the shot, zero-based and inclusive.</summary>
    public required int StartFrame { get; init; }

    /// <summary>First frame after the shot, exclusive.</summary>
    public required int EndFrame { get; init; }

    /// <summary>The rate the shot's frame numbers are counted at.</summary>
    public required int FramesPerSecond { get; init; }

    /// <summary>Frames the shot lasts: <see cref="EndFrame"/> minus <see cref="StartFrame"/>.</summary>
    public int DurationFrames => EndFrame - StartFrame;

    /// <summary>The non-drop timecode of <see cref="StartFrame"/>.</summary>
    public string RecordIn => TimelineEdlLibrary.FormatTimecode(StartFrame, FramesPerSecond);

    /// <summary>The non-drop timecode of <see cref="EndFrame"/>.</summary>
    public string RecordOut => TimelineEdlLibrary.FormatTimecode(EndFrame, FramesPerSecond);
}

/// <summary>
/// Exports a <c>.comp</c> timeline as an edit list and reads one back, in the two forms an editing
/// department exchanges: a CMX 3600 <c>.edl</c> that Premiere Pro, DaVinci Resolve and After Effects
/// import as a cut sequence, and a plain CSV cut sheet that spreadsheets, shot-tracking databases and
/// this library itself can read without an NLE.
/// <para>
/// A shot list is derived from the timeline rather than stored: every picture clip boundary is a cut
/// point, the segments between consecutive cuts are the shots, and a segment no picture clip covers is
/// black. Segments are emitted in record order and numbered from 001, so each event's record out point
/// is the next event's record in point and the list covers the whole timeline. The shot named by a
/// segment is the clip that most recently started there — the track with the highest in point, then a
/// top-level group over one of its elements, then the topmost layer — and its reel comes from the media
/// asset it was cut from, or from its own name for a still or group. Audio-only tracks never create a
/// cut, because an edit list is a picture document.
/// </para>
/// <para>
/// Timecode is non-drop, because the project's rate is an integer and CMX 3600 writes
/// <c>FCM: NON-DROP FRAME</c>. A frame number is formatted as <c>HH:MM:SS:FF</c> with a two-digit hour
/// field, so the representable span stops at 99:59:59:FF — far past the project format's own ceiling
/// at any rate it allows. Frame counts above 99 frames per second print three frame digits, which is
/// what an HFR timecode needs; CMX 3600 itself only covers rates up to 30.
/// </para>
/// </summary>
public static class TimelineEdlLibrary
{
    /// <summary>The title an EDL carries when the caller does not name the edit.</summary>
    public const string DefaultTitle = "COMPOSITOR_TIMELINE";

    /// <summary>The reel CMX 3600 gives a black event, and the one an event with no source would take.</summary>
    public const string BlackReel = "BL";

    /// <summary>The clip name a black event carries, so the gap is visible in the list.</summary>
    public const string BlackName = "BLACK";

    /// <summary>The reel an event takes when its name holds no letters or digits at all.</summary>
    public const string AuxiliaryReel = "AX";

    /// <summary>The slowest frame rate a timecode can count at.</summary>
    public const int MinFramesPerSecond = 1;

    /// <summary>The fastest frame rate a timecode can count at, the project format's own ceiling.</summary>
    public const int MaxFramesPerSecond = 120;

    /// <summary>Characters a CMX 3600 reel field holds.</summary>
    public const int MaxReelLength = 8;

    /// <summary>The header <see cref="ExportCutSheetCsv"/> writes and <see cref="ParseCutSheetCsv"/> reads.</summary>
    public const string CutSheetCsvHeader =
        "Shot,Reel,Clip,SourceFile,StartFrame,EndFrame,DurationFrames,FramesPerSecond,RecordIn,RecordOut";

    /// <summary>Two-digit hour field of a non-drop timecode.</summary>
    private const int MaxHours = 99;

    /// <summary>The line ending an edit list and a cut sheet are written with, the CRLF the format expects.</summary>
    private const string LineEnding = "\r\n";

    /// <summary>The track column every event is written with: picture.</summary>
    private const string TrackType = "V";

    /// <summary>The transition column every event is written with: a hard cut.</summary>
    private const string CutTransition = "C";

    /// <summary>Longest title taken from a caller; a longer one is cut, not refused.</summary>
    private const int MaxTitleLength = 200;

    /// <summary>Longest clip name a comment or a CSV cell carries; a longer one is cut, not refused.</summary>
    private const int MaxNameLength = 200;

    /// <summary>
    /// Formats a zero-based frame number as the non-drop timecode CMX 3600 writes, <c>HH:MM:SS:FF</c>.
    /// </summary>
    /// <param name="frame">Frame number counted from the head of the record timeline.</param>
    /// <param name="fps">Frames per second the number is counted at, 1 through 120.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fps"/> is outside 1–120, or
    /// <paramref name="frame"/> is negative or past the two-digit hour field.</exception>
    public static string FormatTimecode(int frame, int fps)
    {
        ValidateFramesPerSecond(fps, nameof(fps));
        if (frame < 0)
            throw new ArgumentOutOfRangeException(nameof(frame), frame, "A timecode cannot name a negative frame.");

        long framesPerSecond = fps;
        long totalSeconds = frame / framesPerSecond;
        int frames = (int)(frame % framesPerSecond);
        long seconds = totalSeconds % 60;
        long minutes = totalSeconds / 60 % 60;
        long hours = totalSeconds / 3600;
        if (hours > MaxHours)
            throw new ArgumentOutOfRangeException(nameof(frame), frame,
                $"Frame {frame} is {hours} hours in; a CMX 3600 timecode has a two-digit hour field and stops at "
                + $"{MaxHours}:59:59:{fps - 1:00}.");

        return string.Create(CultureInfo.InvariantCulture, $"{hours:00}:{minutes:00}:{seconds:00}:{frames:00}");
    }

    /// <summary>
    /// Reads an <c>HH:MM:SS:FF</c> non-drop timecode back into its zero-based frame number. Colons are
    /// the format's separators; semicolons, the drop-frame notation some tools write, are accepted for
    /// the same digits because this library's timecode is always non-drop.
    /// </summary>
    /// <param name="tc">The timecode text, for example <c>00:00:02:00</c>.</param>
    /// <param name="fps">Frames per second the timecode is counted at, 1 through 120.</param>
    /// <returns>The zero-based frame number.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tc"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fps"/> is outside 1–120.</exception>
    /// <exception cref="FormatException"><paramref name="tc"/> is not four numeric fields with hours
    /// 0–99, minutes and seconds 0–59 and frames inside the rate's own second.</exception>
    public static int ParseTimecode(string tc, int fps)
    {
        ArgumentNullException.ThrowIfNull(tc);
        ValidateFramesPerSecond(fps, nameof(fps));

        string text = tc.Trim();
        string[] fields = text.Split([':', ';']);
        if (fields.Length != 4)
            throw new FormatException($"'{tc}' is not a timecode; an edit list uses HH:MM:SS:FF.");

        int hours = ParseTimecodeField(fields[0], tc, "hour", 0, MaxHours);
        int minutes = ParseTimecodeField(fields[1], tc, "minute", 0, 59);
        int seconds = ParseTimecodeField(fields[2], tc, "second", 0, 59);
        int frames = ParseTimecodeField(fields[3], tc, "frame", 0, fps - 1);
        return checked((((hours * 60) + minutes) * 60 + seconds) * fps + frames);
    }

    /// <summary>
    /// Lists the shots of a timeline in record order: every picture clip boundary is a cut, the
    /// segments between consecutive cuts are the shots, and a segment with no picture clip under it is
    /// a black event. The list is empty when the project has no timeline, no frames, or no picture
    /// clips, so exporting still artwork is a safe empty document rather than an error.
    /// </summary>
    /// <param name="snapshot">The project to read; only its manifest is consulted.</param>
    /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The timeline exists but its frame rate is outside
    /// the format's 1–120 range, so no timecode could be written for it.</exception>
    public static IReadOnlyList<TimelineShot> ExtractShots(ProjectSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var timeline = snapshot.Manifest.Timeline;
        if (timeline is null || timeline.DurationFrames < 1 || timeline.Tracks is not { Count: > 0 })
            return [];

        int framesPerSecond = timeline.FramesPerSecond;
        if (framesPerSecond is < MinFramesPerSecond or > MaxFramesPerSecond)
            throw new InvalidOperationException(
                $"The timeline is {timeline.DurationFrames} frames at {framesPerSecond} fps; an edit list needs "
                + $"{MinFramesPerSecond}–{MaxFramesPerSecond} frames per second.");

        var layers = new Dictionary<Guid, ProjectLayerRecord>();
        var ranks = new Dictionary<Guid, int>();
        for (int index = 0; index < snapshot.Manifest.Layers.Count; index++)
        {
            var layer = snapshot.Manifest.Layers[index];
            layers.TryAdd(layer.Id, layer);
            ranks.TryAdd(layer.Id, index);
        }

        var assets = new Dictionary<Guid, ProjectMediaAsset>();
        if (snapshot.Manifest.Media is { } media)
            foreach (var asset in media) assets.TryAdd(asset.Id, asset);

        var pictures = new List<PictureTrack>();
        foreach (var track in timeline.Tracks)
        {
            layers.TryGetValue(track.LayerId, out var layer);
            // An adjustment layer grades what is below it; it is never a shot of its own.
            if (layer is { Adjustment: not null }) continue;
            if (!HasPicture(track, assets)) continue;

            ProjectMediaAsset? asset = track.Media is { } clip && assets.TryGetValue(clip.AssetId, out var found)
                ? found
                : null;
            string? layerName = layer?.Name;
            string clipName = SanitizeName(
                !string.IsNullOrWhiteSpace(layerName) ? layerName : asset?.Name, "SHOT");
            string sourceFile = SanitizeName(asset?.Name, "");
            string reel = ReelFrom(sourceFile.Length > 0 ? sourceFile : clipName);
            // A shot group is the editor's own name for the shot, so it outranks the layers inside it
            // when both start on the same frame.
            int priority = layer is { IsGroupOrFalse: true, ParentId: null } ? 2 : 1;
            pictures.Add(new PictureTrack(track, priority,
                ranks.TryGetValue(track.LayerId, out int rank) ? rank : -1,
                clipName, reel, sourceFile.Length > 0 ? sourceFile : null));
        }
        if (pictures.Count == 0) return [];

        int duration = timeline.DurationFrames;
        var boundaries = new SortedSet<int> { 0, duration };
        foreach (var picture in pictures)
        {
            boundaries.Add(Math.Clamp(picture.Track.InFrame, 0, duration));
            boundaries.Add(Math.Clamp(picture.Track.OutFrame, 0, duration));
        }

        int[] cuts = [.. boundaries];
        var shots = new List<TimelineShot>(cuts.Length - 1);
        int number = 1;
        for (int index = 0; index + 1 < cuts.Length; index++)
        {
            int start = cuts[index], end = cuts[index + 1];
            if (end <= start) continue;
            var primary = PrimaryAt(pictures, start);
            shots.Add(primary is null
                ? new TimelineShot
                {
                    Number = number, Reel = BlackReel, ClipName = BlackName,
                    StartFrame = start, EndFrame = end, FramesPerSecond = framesPerSecond,
                }
                : new TimelineShot
                {
                    Number = number, Reel = primary.Reel, ClipName = primary.ClipName, SourceFile = primary.SourceFile,
                    StartFrame = start, EndFrame = end, FramesPerSecond = framesPerSecond,
                });
            number++;
        }
        return shots;
    }

    /// <summary>
    /// Writes a timeline as a CMX 3600 edit decision list: the <c>TITLE</c> and non-drop <c>FCM</c>
    /// header, then one numbered cut event per shot with the four timecode fields the format fixes,
    /// each followed by <c>* FROM CLIP NAME:</c> (and <c>* SOURCE FILE:</c> for a media clip). Record
    /// and source timecode both name the timeline, because a compositing timeline has no tape behind
    /// it; the events are contiguous from frame zero, so a black gap is an explicit <c>BL</c> event.
    /// A project with no timeline or no picture clips yields the header alone, which every editor
    /// imports as an empty sequence.
    /// </summary>
    /// <param name="snapshot">The project to export; only its manifest is consulted.</param>
    /// <param name="title">The edit name written after <c>TITLE:</c>; blank means
    /// <see cref="DefaultTitle"/>, and control characters are replaced by spaces.</param>
    /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The timeline's frame rate is outside 1–120.</exception>
    public static string ExportCmx3600Edl(ProjectSnapshot snapshot, string title = DefaultTitle)
    {
        var shots = ExtractShots(snapshot);
        var builder = new StringBuilder(shots.Count * 112 + 128);
        builder.Append("TITLE:   ").Append(SanitizeName(title, DefaultTitle, MaxTitleLength)).Append(LineEnding);
        builder.Append("FCM: NON-DROP FRAME").Append(LineEnding).Append(LineEnding);

        foreach (var shot in shots)
        {
            builder.Append(FormatEvent(shot)).Append(LineEnding);
            builder.Append("* FROM CLIP NAME: ").Append(shot.ClipName).Append(LineEnding);
            if (shot.SourceFile is { Length: > 0 } sourceFile)
                builder.Append("* SOURCE FILE: ").Append(sourceFile).Append(LineEnding);
        }
        return builder.ToString();
    }

    /// <summary>
    /// Writes the timeline's cuts as a CSV cut sheet: one header row and one row per shot with its edit
    /// number, reel, clip name, media source, half-open frame range, duration, frame rate and both
    /// record timecodes. Fields are quoted only when they need to be, so the sheet opens as a clean
    /// table in a spreadsheet while remaining exactly re-readable by <see cref="ParseCutSheetCsv"/>.
    /// A project with no timeline or no picture clips yields the header row alone.
    /// </summary>
    /// <param name="snapshot">The project to export; only its manifest is consulted.</param>
    /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The timeline's frame rate is outside 1–120.</exception>
    public static string ExportCutSheetCsv(ProjectSnapshot snapshot)
    {
        var shots = ExtractShots(snapshot);
        var builder = new StringBuilder(shots.Count * 96 + CutSheetCsvHeader.Length + LineEnding.Length);
        builder.Append(CutSheetCsvHeader).Append(LineEnding);
        foreach (var shot in shots)
        {
            builder
                .Append(shot.Number.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(EscapeCsvField(shot.Reel)).Append(',')
                .Append(EscapeCsvField(shot.ClipName)).Append(',')
                .Append(EscapeCsvField(shot.SourceFile ?? string.Empty)).Append(',')
                .Append(shot.StartFrame.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(shot.EndFrame.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(shot.DurationFrames.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(shot.FramesPerSecond.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(shot.RecordIn).Append(',')
                .Append(shot.RecordOut).Append(LineEnding);
        }
        return builder.ToString();
    }

    /// <summary>
    /// Reads a cut sheet written by <see cref="ExportCutSheetCsv"/> back into shots. The header names
    /// the columns, so blank lines, extra columns and reordered columns are accepted; the six columns
    /// a shot cannot be rebuilt without — shot, reel, clip, start frame, end frame and frame rate — are
    /// required. Everything the row also states in another form is cross-checked: a duration that
    /// disagrees with the frame range, or a record timecode that does not name the frame range, is a
    /// refusal rather than a silently different shot. An empty document is an empty list, which is what
    /// an empty timeline exports.
    /// </summary>
    /// <param name="csv">The cut sheet text, with a comma header row.</param>
    /// <returns>The shots in the order the sheet lists them.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="csv"/> is null.</exception>
    /// <exception cref="FormatException">The header lacks a required column, or a row holds a value
    /// that is not a number, a reel longer than <see cref="MaxReelLength"/>, a frame range that is
    /// empty or reversed, a rate outside 1–120, or a duration or timecode that contradicts the frame
    /// range.</exception>
    public static IReadOnlyList<TimelineShot> ParseCutSheetCsv(string csv)
    {
        ArgumentNullException.ThrowIfNull(csv);

        var records = SplitCsv(csv);
        if (records.Count == 0) return [];

        string[] header = [.. records[0].Select(NormalizeHeader)];
        if (header.All(name => name.Length == 0)) return [];

        int shotColumn = RequireColumn(header, "shot number", "shot", "event", "number");
        int reelColumn = RequireColumn(header, "reel", "reel", "tape");
        int clipColumn = RequireColumn(header, "clip name", "clip", "clipname", "name");
        int startColumn = RequireColumn(header, "start frame", "startframe", "start", "inpoint");
        int endColumn = RequireColumn(header, "end frame", "endframe", "end", "outpoint");
        int fpsColumn = RequireColumn(header, "frame rate", "framespersecond", "fps", "rate");
        int durationColumn = FindColumn(header, "durationframes", "duration");
        int sourceColumn = FindColumn(header, "sourcefile", "source", "file", "media");
        int recordInColumn = FindColumn(header, "recordin", "recordstart", "timecodein");
        int recordOutColumn = FindColumn(header, "recordout", "recordend", "timecodeout");

        var shots = new List<TimelineShot>(records.Count - 1);
        for (int row = 1; row < records.Count; row++)
        {
            string[] fields = records[row];
            if (fields.All(string.IsNullOrWhiteSpace)) continue;
            int recordNumber = row + 1;

            int number = ParseInteger(fields, shotColumn, "shot number", recordNumber);
            if (number < 1)
                throw new FormatException($"Record {recordNumber}: the shot number must be one or greater; {number} was read.");

            string reel = Field(fields, reelColumn);
            if (reel.Length is 0 or > MaxReelLength)
                throw new FormatException(
                    $"Record {recordNumber}: a reel name needs 1–{MaxReelLength} characters; '{reel}' was read.");

            string clip = Field(fields, clipColumn);
            if (clip.Length == 0)
                throw new FormatException($"Record {recordNumber}: the clip name is empty.");

            int fps = ParseInteger(fields, fpsColumn, "frame rate", recordNumber);
            if (fps is < MinFramesPerSecond or > MaxFramesPerSecond)
                throw new FormatException(
                    $"Record {recordNumber}: the frame rate must be {MinFramesPerSecond}–{MaxFramesPerSecond}; {fps} was read.");

            int start = ParseInteger(fields, startColumn, "start frame", recordNumber);
            int end = ParseInteger(fields, endColumn, "end frame", recordNumber);
            if (start < 0 || end <= start)
                throw new FormatException(
                    $"Record {recordNumber}: a shot needs a start frame of zero or more and a later end frame; {start}..{end} was read.");

            if (durationColumn >= 0)
            {
                int duration = ParseInteger(fields, durationColumn, "duration", recordNumber);
                if (duration != end - start)
                    throw new FormatException(
                        $"Record {recordNumber}: the duration {duration} does not match the frame range {start}..{end}.");
            }

            CheckRecordTimecode(fields, recordInColumn, "RecordIn", start, fps, recordNumber);
            CheckRecordTimecode(fields, recordOutColumn, "RecordOut", end, fps, recordNumber);

            string sourceFile = Field(fields, sourceColumn);
            shots.Add(new TimelineShot
            {
                Number = number,
                Reel = reel,
                ClipName = clip,
                SourceFile = sourceFile.Length == 0 ? null : sourceFile,
                StartFrame = start,
                EndFrame = end,
                FramesPerSecond = fps,
            });
        }
        return shots;
    }

    /// <summary>
    /// Reads a CMX 3600 edit decision list back into shots. Only numbered picture events are taken;
    /// their record timecodes place each shot on the timeline, <c>* FROM CLIP NAME:</c> supplies the
    /// name, and a <c>* SOURCE FILE:</c> supplies the media source. Titles and audio-only events are
    /// skipped, and a comment is read only while it follows an event that was taken, so an audio
    /// event's own comment never renames the picture event above it. A list this library wrote reads
    /// back exactly, and a list another tool wrote reads back as far as it is well formed.
    /// </summary>
    /// <param name="edl">The edit decision list text.</param>
    /// <param name="framesPerSecond">The rate the record timecodes count at, 1 through 120. An EDL
    /// states whether timecode is drop frame, not its rate, so the caller supplies it.</param>
    /// <returns>The shots in file order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="edl"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="framesPerSecond"/> is outside 1–120.</exception>
    public static IReadOnlyList<TimelineShot> ParseCmx3600Edl(string edl, int framesPerSecond)
    {
        ArgumentNullException.ThrowIfNull(edl);
        ValidateFramesPerSecond(framesPerSecond, nameof(framesPerSecond));

        var pending = new List<PendingEvent>();
        // A comment describes the event line just above it. An event this parser skips — audio, a
        // malformed record range — must not hand its own comment to the picture event before it.
        bool attachComments = false;
        foreach (string raw in edl.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;

            if (line[0] == '*')
            {
                if (!attachComments || pending.Count == 0) continue;
                if (TryComment(line, "* FROM CLIP NAME:", out string clipName)) pending[^1].ClipName = clipName;
                else if (TryComment(line, "* SOURCE FILE:", out string sourceFile)) pending[^1].SourceFile = sourceFile;
                continue;
            }
            attachComments = false;
            if (line.StartsWith("TITLE:", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("FCM:", StringComparison.OrdinalIgnoreCase)) continue;

            string[] tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            // A cut event is number, reel, track, C and four timecodes; a dissolve carries one more
            // field (its duration) ahead of them, so the last four tokens are the timecodes either way
            // and the last two are the record pair, which is what places the shot on the timeline.
            if (tokens.Length < 8) continue;
            if (!int.TryParse(tokens[0], NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                || number < 1) continue;
            string track = tokens[2];
            if (!track.Contains('V') && !string.Equals(track, "B", StringComparison.OrdinalIgnoreCase)) continue;
            int lastToken = tokens.Length - 1;
            if (!TryParseTimecode(tokens[lastToken - 1], framesPerSecond, out int recordIn)
                || !TryParseTimecode(tokens[lastToken], framesPerSecond, out int recordOut)
                || recordOut <= recordIn) continue;

            pending.Add(new PendingEvent
            {
                Number = number,
                Reel = tokens[1],
                StartFrame = recordIn,
                EndFrame = recordOut,
            });
            attachComments = true;
        }

        var shots = new List<TimelineShot>(pending.Count);
        foreach (var item in pending)
        {
            shots.Add(new TimelineShot
            {
                Number = item.Number,
                Reel = item.Reel,
                ClipName = SanitizeName(item.ClipName, item.Reel),
                SourceFile = SanitizeName(item.SourceFile, "") is { Length: > 0 } sourceFile ? sourceFile : null,
                StartFrame = item.StartFrame,
                EndFrame = item.EndFrame,
                FramesPerSecond = framesPerSecond,
            });
        }
        return shots;
    }

    /// <summary>One event line of a parsed EDL, completed by the comment lines that follow it.</summary>
    private sealed class PendingEvent
    {
        public required int Number { get; init; }
        public required string Reel { get; init; }
        public required int StartFrame { get; init; }
        public required int EndFrame { get; init; }
        public string? ClipName { get; set; }
        public string? SourceFile { get; set; }
    }

    /// <summary>A picture track with the shot identity and ranking keys already worked out.</summary>
    private sealed record PictureTrack(
        LayerAnimationTrack Track,
        int Priority,
        int LayerIndex,
        string ClipName,
        string Reel,
        string? SourceFile);

    private static void ValidateFramesPerSecond(int fps, string parameterName)
    {
        if (fps is < MinFramesPerSecond or > MaxFramesPerSecond)
            throw new ArgumentOutOfRangeException(parameterName, fps,
                $"A timecode needs {MinFramesPerSecond}–{MaxFramesPerSecond} frames per second; {fps} was requested.");
    }

    private static int ParseTimecodeField(string field, string tc, string name, int minimum, int maximum)
    {
        if (field.Length is < 1 or > 3
            || !int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
            throw new FormatException($"'{tc}' is not a timecode; its {name} field '{field}' is not a number.");
        if (value < minimum || value > maximum)
            throw new FormatException(
                $"'{tc}' is not a timecode; its {name} field must be {minimum}–{maximum}, but was {value}.");
        return value;
    }

    /// <summary>
    /// One track's contribution to the picture: a clip of a media asset with picture in it, or a still,
    /// shape, text or group layer. An audio-only clip never contributes, and neither does a layer that
    /// only grades the picture.
    /// </summary>
    private static bool HasPicture(LayerAnimationTrack track, IReadOnlyDictionary<Guid, ProjectMediaAsset> assets)
    {
        if (track.Media is not { } media) return true;
        if (media.AudioOnly) return false;
        return !assets.TryGetValue(media.AssetId, out var asset) || asset.HasVideo;
    }

    /// <summary>
    /// The track a segment is named after: the one that started last, a shot group over its elements,
    /// then the topmost layer, then the later track. A tie at every key keeps the later track.
    /// </summary>
    private static PictureTrack? PrimaryAt(List<PictureTrack> pictures, int frame)
    {
        PictureTrack? best = null;
        foreach (var picture in pictures)
        {
            if (picture.Track.InFrame > frame || picture.Track.OutFrame <= frame) continue;
            if (best is null || Compare(picture, best) >= 0) best = picture;
        }
        return best;
    }

    private static int Compare(PictureTrack candidate, PictureTrack best)
    {
        int order = candidate.Track.InFrame.CompareTo(best.Track.InFrame);
        if (order != 0) return order;
        order = candidate.Priority.CompareTo(best.Priority);
        return order != 0 ? order : candidate.LayerIndex.CompareTo(best.LayerIndex);
    }

    /// <summary>
    /// A text kept to one comment line: control characters become spaces, the ends are trimmed, and a
    /// blank or over-long value falls back or is cut instead of refusing the export.
    /// </summary>
    private static string SanitizeName(string? value, string fallback) => SanitizeName(value, fallback, MaxNameLength);

    private static string SanitizeName(string? value, string fallback, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var builder = new StringBuilder(value.Length);
        foreach (char character in value)
            builder.Append(char.IsControl(character) ? ' ' : character);
        string text = builder.ToString().Trim();
        if (text.Length == 0) return fallback;
        return text.Length <= maximum ? text : text[..maximum].TrimEnd();
    }

    /// <summary>
    /// The eight-character reel field: upper-case letters and digits, the first
    /// <see cref="MaxReelLength"/> of them, or <see cref="AuxiliaryReel"/> when the name has none.
    /// </summary>
    private static string ReelFrom(string source)
    {
        Span<char> reel = stackalloc char[MaxReelLength];
        int length = 0;
        foreach (char character in source)
        {
            char upper = char.ToUpperInvariant(character);
            if (!(upper is >= 'A' and <= 'Z' || upper is >= '0' and <= '9')) continue;
            reel[length++] = upper;
            if (length == MaxReelLength) break;
        }
        return length == 0 ? AuxiliaryReel : new string(reel[..length]);
    }

    /// <summary>One fixed-width CMX 3600 cut event, with source and record timecode both naming the timeline.</summary>
    private static string FormatEvent(TimelineShot shot)
    {
        string recordIn = FormatTimecode(shot.StartFrame, shot.FramesPerSecond);
        string recordOut = FormatTimecode(shot.EndFrame, shot.FramesPerSecond);
        return string.Create(CultureInfo.InvariantCulture,
            $"{shot.Number:D3}  {shot.Reel,-8} {TrackType,-5} {CutTransition,-8} {recordIn} {recordOut} {recordIn} {recordOut}");
    }

    private static bool TryComment(string line, string prefix, out string value)
    {
        if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = line[prefix.Length..].Trim();
            return true;
        }
        value = string.Empty;
        return false;
    }

    private static bool TryParseTimecode(string text, int framesPerSecond, out int frame)
    {
        try
        {
            frame = ParseTimecode(text, framesPerSecond);
            return true;
        }
        catch (FormatException)
        {
            frame = 0;
            return false;
        }
    }

    private static string EscapeCsvField(string value)
    {
        if (value.Length == 0) return string.Empty;
        bool needsQuotes = value.IndexOfAny([',', '"', '\r', '\n']) >= 0;
        return needsQuotes ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    /// <summary>
    /// Splits a CSV document into records, honoring quoted cells (doubled quotes inside, separators and
    /// line breaks preserved), CRLF and LF line endings, and an optional byte-order mark. A record with
    /// no characters at all is not produced, so a trailing newline does not add a phantom row.
    /// </summary>
    private static List<string[]> SplitCsv(string text)
    {
        var records = new List<string[]>();
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        bool rowStarted = false;

        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (index == 0 && character == '\uFEFF') continue;
            rowStarted = true;

            if (quoted)
            {
                if (character == '"')
                {
                    if (index + 1 < text.Length && text[index + 1] == '"')
                    {
                        field.Append('"');
                        index++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    field.Append(character);
                }
                continue;
            }

            if (character == '"' && field.Length == 0)
            {
                quoted = true;
            }
            else if (character == ',')
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else if (character is '\r' or '\n')
            {
                if (character == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
                fields.Add(field.ToString());
                field.Clear();
                records.Add([.. fields]);
                fields.Clear();
                rowStarted = false;
            }
            else
            {
                field.Append(character);
            }
        }

        if (rowStarted)
        {
            fields.Add(field.ToString());
            records.Add([.. fields]);
        }
        return records;
    }

    /// <summary>A column name reduced to the form aliases are matched in: lower-case letters and digits only.</summary>
    private static string NormalizeHeader(string header)
    {
        var builder = new StringBuilder(header.Length);
        foreach (char character in header)
            if (char.IsLetterOrDigit(character)) builder.Append(char.ToLowerInvariant(character));
        return builder.ToString();
    }

    private static int FindColumn(string[] header, params string[] aliases)
    {
        foreach (var alias in aliases)
            for (int index = 0; index < header.Length; index++)
                if (header[index] == alias) return index;
        return -1;
    }

    private static int RequireColumn(string[] header, string label, params string[] aliases)
    {
        int column = FindColumn(header, aliases);
        if (column < 0)
            throw new FormatException(
                $"The cut sheet has no {label} column; expected one of: {string.Join(", ", aliases)}.");
        return column;
    }

    private static string Field(string[] fields, int column) =>
        column >= 0 && column < fields.Length ? fields[column].Trim() : string.Empty;

    private static int ParseInteger(string[] fields, int column, string label, int recordNumber)
    {
        string text = Field(fields, column);
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
            throw new FormatException($"Record {recordNumber}: the {label} field '{text}' is not an integer.");
        return value;
    }

    private static void CheckRecordTimecode(string[] fields, int column, string label, int expectedFrame, int fps,
        int recordNumber)
    {
        if (column < 0) return;
        string text = Field(fields, column);
        if (text.Length == 0) return;
        int frame;
        try
        {
            frame = ParseTimecode(text, fps);
        }
        catch (FormatException exception)
        {
            throw new FormatException($"Record {recordNumber}: {exception.Message}", exception);
        }
        if (frame != expectedFrame)
            throw new FormatException(
                $"Record {recordNumber}: {label} {text} is frame {frame}, but the shot's frame range implies {expectedFrame}.");
    }
}
