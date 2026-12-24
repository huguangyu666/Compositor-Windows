using System.Globalization;
using System.Text;

namespace Compositor.Core;

/// <summary>The three MV lyric looks <see cref="KineticLyricsLibrary"/> can typeset.</summary>
public enum LyricStylePreset
{
    /// <summary>
    /// Bottom-of-frame bilingual subtitles: thin white type with a quieter translation line beneath it
    /// and a soft dark shadow behind both, the way a broadcast MV prints its lyrics.
    /// </summary>
    CinemaBilingual,

    /// <summary>Centered Impact captions that pop in oversized, settle, and leave — karaoke energy.</summary>
    ImpactKaraoke,

    /// <summary>Minimal centered type that only breathes in and out: no motion, no outline.</summary>
    MinimalFade,
}

/// <summary>
/// One timed lyric line. <see cref="PrimaryText"/> is the line the viewer reads first and
/// <see cref="SecondaryText"/> is its translation (or the remaining lines of a multi-line caption),
/// which the bilingual presets typeset smaller beneath the primary line. Times are seconds from the
/// start of the program audio; <see cref="EndSeconds"/> is exclusive.
/// </summary>
public sealed record LyricCue(double StartSeconds, double EndSeconds, string PrimaryText, string? SecondaryText = null)
{
    /// <summary>How long the line stays on screen, in seconds.</summary>
    public double DurationSeconds => EndSeconds - StartSeconds;

    /// <summary>Whether the cue carries at least one non-blank line.</summary>
    public bool HasText => !string.IsNullOrWhiteSpace(PrimaryText) || !string.IsNullOrWhiteSpace(SecondaryText);
}

/// <summary>
/// What <see cref="KineticLyricsLibrary.ApplyLyricsOverlay"/> wrote, for an MCP caller that has to
/// report the result without walking the timeline itself. <see cref="StartFrame"/> is the first
/// authored frame and <see cref="EndFrame"/> is exclusive.
/// </summary>
public sealed record LyricOverlayResult(
    int CueCount, int LayerCount, int KeyframeCount, int StartFrame, int EndFrame, IReadOnlyList<Guid> LayerIds);

/// <summary>
/// Native, dependency-free lyric timeline parsing and one-click MV lyric typesetting.
/// <para>
/// <see cref="ParseSrt"/> reads the SubRip files subtitling tools export: an optional index line, a
/// <c>00:00:01,000 --&gt; 00:00:04,000</c> clock, then the caption. A byte-order mark, CRLF or LF line
/// endings, blank lines between cues, tags such as <c>&lt;i&gt;</c> and HTML entities are all
/// tolerated, and a block whose clock cannot be read or whose end is not after its start is skipped
/// instead of poisoning the rest of the file. A multi-line caption keeps its first line as the
/// primary text and joins the remaining lines into the secondary one, which is exactly the shape a
/// bilingual subtitle has.
/// </para>
/// <para>
/// <see cref="ParseLrc"/> reads the <c>[mm:ss.xx]</c> timestamps of LRC files: several stamps on one
/// line each produce a cue, <c>[ar:…]</c>-style metadata and section tags are ignored, an untimed
/// line becomes the translation of the line above it, and two lines sharing one timestamp become the
/// primary and secondary text of a single cue. LRC carries no end time, so a cue ends where the next
/// one starts and the last one holds for <see cref="LrcTailSeconds"/>.
/// </para>
/// <para>
/// <see cref="ApplyLyricsOverlay"/> turns those cues into an editable MV subtitle stack in one undo
/// step: one text layer per line, a clipped <see cref="AdjustmentKind.InkOutline"/> shadow behind it,
/// a clip closed exactly on <c>[startFrame, endFrame)</c>, and <c>smooth</c> opacity and position
/// keys that hold inside that window and nowhere else. Every layer is ordinary editable text, so the
/// user can retype, restyle or move any line afterwards with the normal tools.
/// </para>
/// </summary>
public static class KineticLyricsLibrary
{
    /// <summary>Frame rate assumed when the document has no timeline yet.</summary>
    public const double DefaultFps = 30.0;

    /// <summary>
    /// Most cues one import typesets. A full song fits comfortably; a longer script is refused so a
    /// single click cannot spend minutes publishing hundreds of layers.
    /// </summary>
    public const int MaxCues = 90;

    /// <summary>Seconds a closing LRC cue holds after its own timestamp.</summary>
    public const double LrcTailSeconds = 4.0;

    /// <summary>Longest caption line accepted at all, in UTF-16 units; longer lines are skipped.</summary>
    public const int MaxLineLength = 1_000;

    /// <summary>Longest fade written at either end of a cue, in frames.</summary>
    private const int MaxFadeFrames = 12;

    /// <summary>How much of the entrance rise the exit drifts back through.</summary>
    private const double ExitDrift = 0.35;

    /// <summary>Scale an impact caption enters at before it settles to 100%.</summary>
    private const double ImpactScaleFrom = 1.16;

    /// <summary>The interpolation every authored key uses, so a line eases in and out.</summary>
    private const string SmoothInterpolation = "smooth";

    /// <summary>Two timestamps closer than this are the same instant (LRC resolution is milliseconds).</summary>
    private const double TimeEpsilon = 1e-6;

    // ---- parsing ----

    /// <summary>
    /// Parses SubRip content into cues in file order. Blank or unreadable input yields an empty list,
    /// and a malformed block is skipped rather than throwing, so an import of a damaged file still
    /// typesets every caption that could be read.
    /// </summary>
    public static IReadOnlyList<LyricCue> ParseSrt(string srtContent)
    {
        if (string.IsNullOrWhiteSpace(srtContent)) return Array.Empty<LyricCue>();
        string[] lines = SplitLines(srtContent);
        var cues = new List<LyricCue>();
        for (int index = 0; index < lines.Length; index++)
        {
            if (!TryParseSrtTiming(lines[index], out double start, out double end)) continue;
            var textLines = new List<string>(3);
            int cursor = index + 1;
            while (cursor < lines.Length)
            {
                string candidate = lines[cursor];
                // A blank line closes the block; an arrow without a blank separator starts the next one.
                if (string.IsNullOrWhiteSpace(candidate) || candidate.Contains("-->", StringComparison.Ordinal)) break;
                // A cue number glued to the next clock (a file without blank separators) is not caption text.
                if (IsIndexLine(candidate) && cursor + 1 < lines.Length
                    && TryParseSrtTiming(lines[cursor + 1], out _, out _)) break;
                string cleaned = CleanLine(candidate);
                if (cleaned.Length > 0) textLines.Add(cleaned);
                cursor++;
            }
            // Step back so the loop increment lands on whatever closed the block, never past it.
            index = cursor - 1;
            if (textLines.Count == 0 || !(end > start)) continue;
            string primary = textLines[0];
            string? secondary = textLines.Count > 1 ? string.Join(" ", textLines.Skip(1)) : null;
            if (!IsTypesettable(primary, secondary)) continue;
            cues.Add(new LyricCue(start, end, primary, secondary));
        }
        return cues.Count == 0 ? Array.Empty<LyricCue>() : cues;
    }

    /// <summary>
    /// Parses LRC content into cues ordered by their timestamps. Metadata and section tags are
    /// ignored, repeated stamps on one line each produce a cue, an untimed line becomes the
    /// translation of the previous cue, and a cue ends where the next one begins. Blank or unreadable
    /// input yields an empty list.
    /// </summary>
    public static IReadOnlyList<LyricCue> ParseLrc(string lrcContent)
    {
        if (string.IsNullOrWhiteSpace(lrcContent)) return Array.Empty<LyricCue>();
        string[] lines = SplitLines(lrcContent);
        var entries = new List<LrcEntry>();
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            var stamps = new List<double>(2);
            int position = 0;
            while (position < line.Length && line[position] == '[')
            {
                int close = line.IndexOf(']', position + 1);
                if (close < 0) break;
                string tag = line[(position + 1)..close];
                if (TryParseLrcStamp(tag, out double stamp)) stamps.Add(stamp);
                // Anything else in brackets is metadata ("ar:…", "offset:…"), not time.
                else if (!HasAsciiLetter(tag)) break;
                position = close + 1;
            }
            string text = CleanLine(line[position..]);
            if (text.Length > MaxLineLength) continue;
            if (stamps.Count == 0)
            {
                // Only a plain text line is a continuation: "[Chorus]" is a section marker, and a line
                // that starts a bracket but times nothing is damaged rather than a translation.
                if (line[0] == '[' || text.Length == 0 || entries.Count == 0) continue;
                entries[^1] = entries[^1].AppendSecondary(text);
                continue;
            }
            if (text.Length == 0) continue;
            foreach (double stamp in stamps) entries.Add(new LrcEntry(stamp, text, null));
        }

        // Two lines sharing one timestamp are a lyric and its translation, not two captions.
        var merged = new List<LrcEntry>(entries.Count);
        foreach (var entry in entries)
        {
            if (merged.Count > 0 && Math.Abs(merged[^1].Start - entry.Start) <= TimeEpsilon)
            {
                var combined = merged[^1].AppendSecondary(entry.Primary);
                if (entry.Secondary is { Length: > 0 } translation) combined = combined.AppendSecondary(translation);
                merged[^1] = combined;
            }
            else merged.Add(entry);
        }
        if (merged.Count == 0) return Array.Empty<LyricCue>();

        merged.Sort((left, right) => left.Start.CompareTo(right.Start));
        var cues = new List<LyricCue>(merged.Count);
        for (int index = 0; index < merged.Count; index++)
        {
            double start = merged[index].Start;
            double end = index + 1 < merged.Count ? merged[index + 1].Start : start + LrcTailSeconds;
            if (!(end > start)) end = start + LrcTailSeconds;
            if (!IsTypesettable(merged[index].Primary, merged[index].Secondary)) continue;
            cues.Add(new LyricCue(start, end, merged[index].Primary, merged[index].Secondary));
        }
        return cues.Count == 0 ? Array.Empty<LyricCue>() : cues;
    }

    /// <summary>Parses whichever of the two formats the content is written in, detected by its arrows.</summary>
    public static IReadOnlyList<LyricCue> Parse(string lyricContent)
    {
        if (string.IsNullOrWhiteSpace(lyricContent)) return Array.Empty<LyricCue>();
        // A SubRip cue always names an arrow; an LRC file times its lines in brackets.
        return lyricContent.Contains("-->", StringComparison.Ordinal)
            ? ParseSrt(lyricContent)
            : ParseLrc(lyricContent);
    }

    /// <summary>
    /// Reads a lyric file from disk and parses it: an <c>.lrc</c> extension selects LRC, and anything
    /// else is detected from its content. A missing or unreadable file yields an empty list.
    /// </summary>
    public static IReadOnlyList<LyricCue> Load(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return Array.Empty<LyricCue>();
        string content;
        try
        {
            if (!File.Exists(filePath)) return Array.Empty<LyricCue>();
            content = File.ReadAllText(filePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Array.Empty<LyricCue>();
        }
        return Path.GetExtension(filePath).Equals(".lrc", StringComparison.OrdinalIgnoreCase)
            ? ParseLrc(content)
            : Parse(content);
    }

    // ---- overlay authoring ----

    /// <summary>
    /// Typesets every cue onto the document's timeline in one undoable step: one editable text layer
    /// per line with a clipped dark outline behind it, a clip closed exactly on the cue's own frames,
    /// and smooth opacity and vertical position keys that fade the line in, hold it, and fade it out
    /// inside that window. The document's frame rate and existing clip length are kept; the timeline
    /// only grows when the lyrics need more frames.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="cues">Cues from <see cref="ParseSrt"/>, <see cref="ParseLrc"/> or the caller's own source.</param>
    /// <param name="style">Which of the three looks to apply.</param>
    /// <param name="offsetSeconds">Shifts every cue, which is how lyrics are aligned to a picture start.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static LyricOverlayResult? ApplyLyricsOverlay(EditorDocument doc, IReadOnlyList<LyricCue> cues,
        LyricStylePreset style = LyricStylePreset.CinemaBilingual, double offsetSeconds = 0)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(cues);
        if (cues.Count == 0 || !Enum.IsDefined(style)) return null;
        if (!double.IsFinite(offsetSeconds)) offsetSeconds = 0;

        var existing = doc.Snapshot.Manifest.Timeline;
        int fps = existing is { FramesPerSecond: >= 1 and <= 120 } ? existing.FramesPerSecond : (int)DefaultFps;
        var plans = PlanCues(cues, fps, offsetSeconds);
        if (plans.Count == 0 || plans.Count > MaxCues) return null;

        int layersPerCue = style == LyricStylePreset.MinimalFade ? 2 : 4;
        if (doc.Snapshot.Manifest.Layers.Count + (long)plans.Count * layersPerCue > Limits.MaxLayers) return null;

        int lastFrame = plans.Max(plan => plan.EndFrame);
        int duration = Math.Min(ProjectTimeline.MaxFrames, Math.Max(existing?.DurationFrames ?? 0, lastFrame));
        if (duration < 1) return null;

        double width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        bool loop = existing?.Loop ?? true;
        var layerIds = new List<Guid>(plans.Count * layersPerCue);
        int keyframes = 0;
        bool ok = true;

        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(duration, fps, loop))
            {
                ok = false;
                return;
            }

            foreach (var plan in plans)
            {
                if (!AddCue(draft, plan, style, width, height, layerIds, ref keyframes))
                {
                    ok = false;
                    return;
                }
            }

            // Keep the first lyric selected rather than the last shadow layer added above it.
            if (layerIds.Count > 0) draft.Snapshot.Manifest.ActiveLayerId = layerIds[0];
        }, "ImportLyrics");

        if (!ok || !edit.Commit()) return null;
        return new LyricOverlayResult(plans.Count, layerIds.Count, keyframes, plans[0].StartFrame, lastFrame, layerIds);
    }

    // ---- cue planning ----

    /// <summary>One cue measured in frames, with its text already cleaned.</summary>
    private readonly record struct PlannedCue(int StartFrame, int EndFrame, string Primary, string Secondary);

    /// <summary>
    /// Turns cue times into frame ranges: unusable cues are dropped, a negative offset is clipped
    /// at frame zero instead of dragging a cue before the start of the program, and a range is never
    /// allowed to leave the timeline.
    /// </summary>
    private static List<PlannedCue> PlanCues(IReadOnlyList<LyricCue> cues, int fps, double offsetSeconds)
    {
        var plans = new List<PlannedCue>(cues.Count);
        foreach (var cue in cues)
        {
            if (cue is null) continue;
            double start = cue.StartSeconds + offsetSeconds;
            double end = cue.EndSeconds + offsetSeconds;
            if (!double.IsFinite(start) || !double.IsFinite(end)) continue;
            if (start < 0)
            {
                end -= start;
                start = 0;
            }
            if (!(end > start)) continue;

            string primary = CleanLine(cue.PrimaryText ?? "");
            string secondary = CleanLine(cue.SecondaryText ?? "");
            if (primary.Length == 0)
            {
                primary = secondary;
                secondary = "";
            }
            if (primary.Length == 0 || primary.Length > MaxLineLength || secondary.Length > MaxLineLength) continue;

            int startFrame = FrameAt(start, fps);
            if (startFrame >= ProjectTimeline.MaxFrames - 1) continue;
            int endFrame = Math.Min(ProjectTimeline.MaxFrames, FrameAt(end, fps));
            if (endFrame <= startFrame) endFrame = startFrame + 1;
            if (endFrame > ProjectTimeline.MaxFrames) endFrame = ProjectTimeline.MaxFrames;
            if (endFrame <= startFrame) continue;
            plans.Add(new PlannedCue(startFrame, endFrame, primary, secondary));
        }
        plans.Sort((left, right) => left.StartFrame != right.StartFrame
            ? left.StartFrame.CompareTo(right.StartFrame)
            : left.EndFrame.CompareTo(right.EndFrame));
        return plans;
    }

    /// <summary>The timeline frame that contains an instant, rounded to the nearest frame and clamped.</summary>
    private static int FrameAt(double seconds, int fps)
    {
        double frame = Math.Round(seconds * fps, MidpointRounding.AwayFromZero);
        if (frame >= ProjectTimeline.MaxFrames) return ProjectTimeline.MaxFrames;
        if (frame <= 0) return 0;
        return (int)frame;
    }

    // ---- layer authoring ----

    /// <summary>Adds one cue: the primary line, its shadow, and — when a translation came with it — the secondary line and its shadow.</summary>
    private static bool AddCue(EditorDocument draft, in PlannedCue cue, LyricStylePreset style, double width,
        double height, List<Guid> ids, ref int keyframes)
    {
        var (primarySpec, secondarySpec, anchorY, gap) = StyleLines(style, height);

        var primary = AddText(draft, cue.Primary, primarySpec, width, anchorY);
        if (primary is null || !draft.SetAnimationClip(primary.Id, cue.StartFrame, cue.EndFrame)) return false;
        ids.Add(primary.Id);
        keyframes += KeyLine(draft, primary.Id, cue, primarySpec, anchorY);
        if (!AddShadow(draft, primary.Id, primarySpec, cue, ids, ref keyframes)) return false;

        if (cue.Secondary.Length == 0) return true;

        var secondary = AddText(draft, cue.Secondary, secondarySpec, width, anchorY);
        if (secondary is null || !draft.SetAnimationClip(secondary.Id, cue.StartFrame, cue.EndFrame)) return false;
        double secondaryHeight = secondary.Transform.Size.Height;
        double secondaryY = anchorY + primary.Transform.Size.Height / 2 + gap + secondaryHeight / 2;
        // Keep the whole stack on the canvas when the frame is short or the type is large.
        double bottomLimit = height - Math.Max(2, height * 0.01);
        if (secondaryY + secondaryHeight / 2 > bottomLimit) secondaryY = bottomLimit - secondaryHeight / 2;
        Place(secondary, width, secondaryY);
        ids.Add(secondary.Id);
        keyframes += KeyLine(draft, secondary.Id, cue, secondarySpec, secondaryY);
        return AddShadow(draft, secondary.Id, secondarySpec, cue, ids, ref keyframes);
    }

    /// <summary>Rasterizes one editable text layer and centers it on the canvas width at the requested height.</summary>
    private static ProjectLayerRecord? AddText(EditorDocument draft, string content, in LineSpec spec, double width,
        double centerY)
    {
        var style = new LayerTextStyle
        {
            Content = content,
            FontName = spec.FontName,
            FontSize = spec.FontSize,
            Tracking = spec.Tracking,
            Alignment = TextAlignment.Center,
            Red = spec.Color.Red,
            Green = spec.Color.Green,
            Blue = spec.Color.Blue,
        };
        var layer = draft.AddTextLayer(style, new PointD(0, 0));
        if (layer is null) return null;
        Place(layer, width, centerY);
        return layer;
    }

    /// <summary>
    /// Adds the shadow behind one text line: an <see cref="AdjustmentKind.InkOutline"/> clipped to the
    /// line's own alpha and carrying the line's fade keys, so the outline leaves when the text does
    /// instead of hanging over an already faded caption.
    /// </summary>
    private static bool AddShadow(EditorDocument draft, Guid sourceId, in LineSpec spec, in PlannedCue cue,
        List<Guid> ids, ref int keyframes)
    {
        if (spec.OutlineThickness <= 0) return true;

        // Clip the adjustment to the line it belongs to and stack it directly above that line.
        draft.Snapshot.Manifest.ActiveLayerId = sourceId;
        var shadow = draft.AddAdjustment(AdjustmentKind.InkOutline);
        shadow.Name = "Lyric Shadow";
        shadow.MaskSourceId = sourceId;
        var adjustment = shadow.Adjustment!;
        adjustment.InkOutlineSettings = new InkOutlineSettings
        {
            Thickness = spec.OutlineThickness,
            Softness = 0.18,
            Color = spec.OutlineColor,
            OuterOnly = true,
        };
        adjustment.MarkModified();
        if (!draft.SetAnimationClip(shadow.Id, cue.StartFrame, cue.EndFrame)) return false;
        ids.Add(shadow.Id);
        keyframes += KeyOpacity(draft, shadow.Id, cue);
        return true;
    }

    /// <summary>Centers a layer's unrotated bounds on the requested document point.</summary>
    private static void Place(ProjectLayerRecord layer, double centerX, double centerY) =>
        layer.Transform.Origin = new PointD(centerX - layer.Transform.Size.Width / 2,
            centerY - layer.Transform.Size.Height / 2);

    // ---- keyframes ----

    /// <summary>Where a cue's fade sits inside its own frames; a cue too short to breathe simply appears.</summary>
    private readonly record struct OpacitySchedule(int Start, int Enter, int Exit, int Last, bool Simple)
    {
        public static OpacitySchedule For(int start, int last)
        {
            if (last - start < 2) return new OpacitySchedule(start, start, start, last, true);
            int span = last - start + 1;
            int fade = Math.Clamp(span / 8, 1, MaxFadeFrames);
            int enter = Math.Min(last - 1, start + fade);
            int exit = Math.Max(enter, last - fade);
            return new OpacitySchedule(start, enter, exit, last, false);
        }
    }

    /// <summary>
    /// Writes one line's fade, entrance rise and optional impact pop. Every key lands on a frame
    /// inside `[StartFrame, EndFrame)`, and the first and last key hold the resting values, so a frame
    /// before or after the clip evaluates to the untouched document.
    /// </summary>
    private static int KeyLine(EditorDocument draft, Guid layerId, in PlannedCue cue, in LineSpec spec,
        double centerY)
    {
        int start = cue.StartFrame;
        int last = cue.EndFrame - 1;
        if (last < start) return 0;
        var schedule = OpacitySchedule.For(start, last);
        int written = KeyValues(draft, layerId, start, StartValues(spec, centerY, schedule.Simple));
        if (schedule.Enter > start) written += KeyValues(draft, layerId, schedule.Enter, SettleValues(spec, centerY));
        if (!schedule.Simple && schedule.Exit > schedule.Enter)
            written += KeyOpacity(draft, layerId, schedule.Exit, 1.0);
        if (last > start) written += KeyValues(draft, layerId, last, EndValues(spec, centerY, schedule.Simple));
        return written;
    }

    /// <summary>Writes only the fade, which is what a clipped shadow layer needs.</summary>
    private static int KeyOpacity(EditorDocument draft, Guid layerId, in PlannedCue cue)
    {
        int start = cue.StartFrame;
        int last = cue.EndFrame - 1;
        if (last < start) return 0;
        var schedule = OpacitySchedule.For(start, last);
        int written = KeyOpacity(draft, layerId, start, schedule.Simple ? 1.0 : 0.0);
        if (schedule.Enter > start) written += KeyOpacity(draft, layerId, schedule.Enter, 1.0);
        if (!schedule.Simple && schedule.Exit > schedule.Enter)
            written += KeyOpacity(draft, layerId, schedule.Exit, 1.0);
        if (last > start) written += KeyOpacity(draft, layerId, last, 0.0);
        return written;
    }

    private static int KeyOpacity(EditorDocument draft, Guid layerId, int frame, double value) =>
        KeyValues(draft, layerId, frame, new Dictionary<AnimationProperty, double>(1)
        {
            [AnimationProperty.Opacity] = value,
        });

    private static int KeyValues(EditorDocument draft, Guid layerId, int frame,
        Dictionary<AnimationProperty, double> values) =>
        draft.SetAnimationKeys(layerId, frame, values, SmoothInterpolation) ? 1 : 0;

    /// <summary>The first frame of a cue: invisible, already at the entrance offset, and popped in if the preset asks for it.</summary>
    private static Dictionary<AnimationProperty, double> StartValues(in LineSpec spec, double centerY, bool simple)
    {
        var values = new Dictionary<AnimationProperty, double>(4)
        {
            [AnimationProperty.PositionY] = centerY + spec.Rise,
            [AnimationProperty.Opacity] = simple ? 1.0 : 0.0,
        };
        if (spec.ScaleFrom != 1.0)
        {
            values[AnimationProperty.ScaleX] = spec.ScaleFrom;
            values[AnimationProperty.ScaleY] = spec.ScaleFrom;
        }
        return values;
    }

    /// <summary>The frame the line is readable on: fully opaque, on its mark, and at its authored size.</summary>
    private static Dictionary<AnimationProperty, double> SettleValues(in LineSpec spec, double centerY)
    {
        var values = new Dictionary<AnimationProperty, double>(4)
        {
            [AnimationProperty.PositionY] = centerY,
            [AnimationProperty.Opacity] = 1.0,
        };
        if (spec.ScaleFrom != 1.0)
        {
            values[AnimationProperty.ScaleX] = 1.0;
            values[AnimationProperty.ScaleY] = 1.0;
        }
        return values;
    }

    /// <summary>The last frame of a cue: faded out, drifting through the tail of its entrance rise.</summary>
    private static Dictionary<AnimationProperty, double> EndValues(in LineSpec spec, double centerY, bool simple)
    {
        var values = new Dictionary<AnimationProperty, double>(4)
        {
            [AnimationProperty.PositionY] = centerY - spec.Rise * ExitDrift,
            [AnimationProperty.Opacity] = 0.0,
        };
        // A cue too short to settle still lands on its authored size by its last frame.
        if (simple && spec.ScaleFrom != 1.0)
        {
            values[AnimationProperty.ScaleX] = 1.0;
            values[AnimationProperty.ScaleY] = 1.0;
        }
        return values;
    }

    // ---- style presets ----

    /// <summary>Everything one preset needs to rasterize and animate one line.</summary>
    private readonly record struct LineSpec(string FontName, double FontSize, AdjustmentColor Color, double Tracking,
        double Rise, double ScaleFrom, double OutlineThickness, AdjustmentColor OutlineColor);

    /// <summary>
    /// The measurement of a preset for this canvas: the primary line, the secondary line, the primary
    /// line's center height, and the gap between the two boxes.
    /// </summary>
    private static (LineSpec Primary, LineSpec Secondary, double AnchorY, double Gap) StyleLines(
        LyricStylePreset style, double height)
    {
        double gap = Math.Clamp(height * 0.006, 2, 14);
        double rise = Math.Clamp(height * 0.012, 2, 14);
        var shadow = new AdjustmentColor(0.02, 0.02, 0.04);
        switch (style)
        {
            case LyricStylePreset.ImpactKaraoke:
            {
                double primarySize = Math.Clamp(height * 0.115, 22, 190);
                double secondarySize = Math.Clamp(height * 0.048, 12, 76);
                return (
                    new LineSpec("Impact", primarySize, new AdjustmentColor(1.0, 0.96, 0.87), 1,
                        Math.Clamp(height * 0.03, 6, 30), ImpactScaleFrom,
                        Math.Clamp(primarySize * 0.10, 2, 12), shadow),
                    new LineSpec("Segoe UI", secondarySize, new AdjustmentColor(1.0, 0.82, 0.26), 2,
                        Math.Clamp(height * 0.018, 4, 20), 1.0,
                        Math.Clamp(secondarySize * 0.12, 2, 8), shadow),
                    height * 0.44, gap);
            }
            case LyricStylePreset.MinimalFade:
            {
                double primarySize = Math.Clamp(height * 0.036, 12, 72);
                double secondarySize = Math.Clamp(height * 0.024, 9, 48);
                var none = new AdjustmentColor();
                return (
                    new LineSpec("Segoe UI", primarySize, new AdjustmentColor(0.94, 0.95, 0.97), 6, 0, 1.0, 0, none),
                    new LineSpec("Segoe UI", secondarySize, new AdjustmentColor(0.78, 0.80, 0.86), 6, 0, 1.0, 0, none),
                    height * 0.82, gap);
            }
            default:
            {
                double primarySize = Math.Clamp(height * 0.042, 12, 96);
                double secondarySize = Math.Clamp(height * 0.026, 9, 54);
                return (
                    new LineSpec("Segoe UI", primarySize, new AdjustmentColor(1.0, 1.0, 1.0), 2, rise, 1.0,
                        Math.Clamp(primarySize * 0.16, 1.5, 6), shadow),
                    new LineSpec("Segoe UI", secondarySize, new AdjustmentColor(0.86, 0.89, 0.95), 3,
                        Math.Clamp(rise * 0.7, 1, 10), 1.0,
                        Math.Clamp(secondarySize * 0.20, 1.5, 5), shadow),
                    height * 0.845, gap);
            }
        }
    }

    // ---- text normalization ----

    /// <summary>Splits content into lines, dropping a byte-order mark and accepting any line ending.</summary>
    private static string[] SplitLines(string content)
    {
        string text = content.Length > 0 && content[0] == '\uFEFF' ? content[1..] : content;
        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
    }

    /// <summary>Trims a caption line, drops SubRip markup, folds whitespace and decodes the usual entities.</summary>
    private static string CleanLine(string value)
    {
        if (value.Length == 0) return "";
        string stripped = RemoveMarkup(value);
        string[] words = stripped.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? "" : DecodeEntities(string.Join(" ", words));
    }

    /// <summary>Removes `<i>`, `</b>`, `<font color="…">` and friends, leaving a literal `<` alone.</summary>
    private static string RemoveMarkup(string value)
    {
        if (!value.Contains('<', StringComparison.Ordinal)) return value;
        var builder = new StringBuilder(value.Length);
        int index = 0;
        while (index < value.Length)
        {
            char character = value[index];
            if (character != '<')
            {
                builder.Append(character);
                index++;
                continue;
            }
            int close = value.IndexOf('>', index + 1);
            // A tag is short and never nests; anything else is a stray angle bracket worth keeping.
            if (close < 0 || close - index > 32)
            {
                builder.Append(character);
                index++;
                continue;
            }
            index = close + 1;
        }
        return builder.ToString();
    }

    private static string DecodeEntities(string value) => value
        .Replace("&amp;", "&", StringComparison.Ordinal)
        .Replace("&lt;", "<", StringComparison.Ordinal)
        .Replace("&gt;", ">", StringComparison.Ordinal)
        .Replace("&quot;", "\"", StringComparison.Ordinal)
        .Replace("&apos;", "'", StringComparison.Ordinal)
        .Replace("&#39;", "'", StringComparison.Ordinal)
        .Replace("&nbsp;", " ", StringComparison.Ordinal);

    /// <summary>Whether a parsed cue is short enough to lay out and carries at least one line.</summary>
    private static bool IsTypesettable(string primary, string? secondary) =>
        primary.Length is > 0 and <= MaxLineLength && (secondary is null || secondary.Length <= MaxLineLength);

    // ---- clock parsing ----

    /// <summary>Whether a line is a SubRip cue number ("12"), which is never a caption.</summary>
    private static bool IsIndexLine(string line)
    {
        if (line.Length is < 1 or > 9) return false;
        foreach (char character in line)
            if (!char.IsAsciiDigit(character)) return false;
        return true;
    }

    /// <summary>Reads a SubRip arrow line; coordinates after the end clock are ignored.</summary>
    private static bool TryParseSrtTiming(string line, out double start, out double end)
    {
        start = 0;
        end = 0;
        int arrow = line.IndexOf("-->", StringComparison.Ordinal);
        if (arrow <= 0) return false;
        string left = line[..arrow].Trim();
        string right = line[(arrow + 3)..].Trim();
        int space = right.IndexOfAny([' ', '\t']);
        if (space > 0) right = right[..space];
        return TryParseClock(left, out start) && TryParseClock(right, out end);
    }

    /// <summary>Reads `HH:MM:SS[,.]mmm` or the shorter `MM:SS[,.]mmm` form.</summary>
    private static bool TryParseClock(string text, out double seconds)
    {
        seconds = 0;
        string[] parts = text.Split(':');
        if (parts.Length is < 2 or > 3) return false;
        int hours = 0;
        int index = 0;
        if (parts.Length == 3)
        {
            if (!TryParseDigits(parts[0], 3, out hours)) return false;
            index = 1;
        }
        if (!TryParseDigits(parts[index], 2, out int minutes)) return false;
        if (!TryParseSeconds(parts[index + 1], out int whole, out double fraction)) return false;
        if (minutes > 59 || whole > 59) return false;
        seconds = hours * 3600d + minutes * 60d + whole + fraction;
        return true;
    }

    /// <summary>Reads an LRC `[mm:ss.xx]` or `[hh:mm:ss.xxx]` stamp.</summary>
    private static bool TryParseLrcStamp(string tag, out double seconds)
    {
        seconds = 0;
        string text = tag.Trim();
        int colon = text.IndexOf(':');
        if (colon <= 0 || colon == text.Length - 1) return false;
        if (!TryParseDigits(text[..colon], 3, out int first)) return false;
        string rest = text[(colon + 1)..];
        int secondColon = rest.IndexOf(':');
        if (secondColon >= 0)
        {
            if (!TryParseDigits(rest[..secondColon], 2, out int minutes)) return false;
            if (!TryParseSeconds(rest[(secondColon + 1)..], out int whole, out double fraction)) return false;
            if (minutes > 59 || whole > 59) return false;
            seconds = first * 3600d + minutes * 60d + whole + fraction;
            return true;
        }
        if (!TryParseSeconds(rest, out int value, out double part)) return false;
        if (first > 999 || value > 59) return false;
        seconds = first * 60d + value + part;
        return true;
    }

    /// <summary>Reads whole seconds with an optional `[.,]` fraction of up to three digits.</summary>
    private static bool TryParseSeconds(string text, out int whole, out double fraction)
    {
        whole = 0;
        fraction = 0;
        if (text.Length == 0) return false;
        int dot = text.IndexOfAny(['.', ',']);
        string digits = dot < 0 ? text : text[..dot];
        string tail = dot < 0 ? "" : text[(dot + 1)..];
        if (!TryParseDigits(digits, 2, out whole)) return false;
        if (tail.Length == 0) return true;
        if (!TryParseDigits(tail, 3, out int scaled)) return false;
        fraction = scaled / Math.Pow(10, tail.Length);
        return true;
    }

    /// <summary>Reads 1 through <paramref name="maxLength"/> ASCII digits, refusing signs, spaces and separators.</summary>
    private static bool TryParseDigits(string text, int maxLength, out int value)
    {
        value = 0;
        if (text.Length is < 1 || text.Length > maxLength) return false;
        foreach (char character in text)
            if (!char.IsAsciiDigit(character)) return false;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool HasAsciiLetter(string text)
    {
        foreach (char character in text)
            if (char.IsAsciiLetter(character)) return true;
        return false;
    }

    /// <summary>An LRC stamp and the line it times, before repeated stamps are folded into cues.</summary>
    private readonly record struct LrcEntry(double Start, string Primary, string? Secondary)
    {
        public LrcEntry AppendSecondary(string text) => this with
        {
            Secondary = string.IsNullOrWhiteSpace(Secondary) ? text : Secondary + " " + text,
        };
    }
}
