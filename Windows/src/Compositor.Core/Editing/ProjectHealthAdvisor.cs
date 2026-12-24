using System.Globalization;

namespace Compositor.Core;

/// <summary>
/// How much a health issue is likely to hurt: <see cref="Info"/> is clutter an editor may keep,
/// <see cref="Warning"/> changes what a render produces or how much memory it needs, and
/// <see cref="Error"/> means the manifest breaks a rule the file format depends on.
/// </summary>
public enum ProjectHealthSeverity { Info, Warning, Error }

/// <summary>The stable, machine-readable issue kinds a <see cref="ProjectHealthReport"/> can carry.</summary>
public static class ProjectHealthCodes
{
    /// <summary>A blur or adjustment layer with no clip range on a multi-shot timeline, so its
    /// effect reaches every shot instead of staying inside the one it belongs to.</summary>
    public const string UnclippedAdjustmentBleed = "UNCLIPPED_ADJUSTMENT_BLEED";

    /// <summary>A layer that is hidden or has an opacity of 0, so it draws nothing in any frame.</summary>
    public const string InvisibleOrZeroOpacityLayer = "INVISIBLE_OR_ZERO_OPACITY_LAYER";

    /// <summary>A keyframe outside <c>Timeline.DurationFrames</c> (or a source-relative clip's
    /// own ceiling), including negative frame numbers.</summary>
    public const string OutOfRangeKeyframes = "OUT_OF_RANGE_KEYFRAMES";

    /// <summary>A track whose clip window starts before frame 0, ends past the timeline, or is empty.</summary>
    public const string OutOfRangeClip = "OUT_OF_RANGE_CLIP";

    /// <summary>A layer whose surface is more than <see cref="ProjectHealthAdvisor.OversizedSurfaceFactor"/>
    /// times the canvas area, so one decode or render of it can exhaust memory.</summary>
    public const string OversizedSurfaceMemory = "OVERSIZED_SURFACE_MEMORY";

    /// <summary>A timeline track record that carries nothing: no keys, no clip, no media, no mesh.</summary>
    public const string EmptyAnimationTrack = "EMPTY_ANIMATION_TRACK";
}

/// <summary>One finding: what is wrong, where, how much it matters, and whether a safe fix exists.</summary>
public sealed record ProjectHealthIssue
{
    public required ProjectHealthSeverity Severity { get; init; }

    /// <summary>One of the <see cref="ProjectHealthCodes"/> constants.</summary>
    public required string Code { get; init; }

    /// <summary>The layer (or track owner) the finding is about; null for a document-wide finding.</summary>
    public required Guid? LayerId { get; init; }

    public required string Message { get; init; }

    /// <summary>Whether <see cref="ProjectHealthAdvisor.AutoFixSafeIssues"/> repairs this kind of finding.</summary>
    public required bool AutoFixable { get; init; }
}

/// <summary>
/// The result of a project health scan: a 0–100 grade plus the measurements it was drawn from and
/// the individual issues behind it.
/// </summary>
public sealed record ProjectHealthReport
{
    /// <summary>0 for a project that cannot be trusted, 100 for a clean one.</summary>
    public required int Score { get; init; }

    /// <summary>Decoded raster the open project holds: 4 bytes per image pixel, 1 per mask pixel.</summary>
    public required long EstimatedMemoryBytes { get; init; }

    public required int LayerCount { get; init; }

    public required int KeyframeCount { get; init; }

    /// <summary>Worst first: errors, then warnings, then notes.</summary>
    public required IReadOnlyList<ProjectHealthIssue> Issues { get; init; }

    public int ErrorCount => Issues.Count(issue => issue.Severity == ProjectHealthSeverity.Error);

    public int WarningCount => Issues.Count(issue => issue.Severity == ProjectHealthSeverity.Warning);

    public int AutoFixableCount => Issues.Count(issue => issue.AutoFixable);

    public bool IsHealthy => Issues.Count == 0;

    /// <summary>A one-word band for a UI or a tool reply.</summary>
    public string Grade => Score >= 90 ? "healthy" : Score >= 70 ? "fair" : "poor";
}

/// <summary>
/// Scans any .comp project for the animation and compositing hazards that are expensive to find by
/// hand — an adjustment layer that bleeds across shot cuts, dead layers, keyframes outside the
/// timeline, surfaces large enough to exhaust memory, and track records that hold nothing — and
/// repairs the ones that can be repaired without changing a single visible pixel.
/// <para>
/// <see cref="Analyze"/> reads a <see cref="ProjectSnapshot"/>, so a saved package and an unsaved
/// editor document are audited the same way. <see cref="AutoFixSafeIssues"/> only works on a live
/// <see cref="EditorDocument"/>, because the repairs it makes are one undoable history step.
/// </para>
/// </summary>
public static class ProjectHealthAdvisor
{
    /// <summary>A layer surface over this many canvas areas is treated as a memory hazard.</summary>
    public const int OversizedSurfaceFactor = 6;

    /// <summary>The best score a clean project can reach.</summary>
    public const int MaxScore = 100;

    /// <summary>The history step name the automatic repair publishes.</summary>
    public const string AutoFixOperation = "ProjectHealthAutoFix";

    /// <summary>Audits a project. Never throws for a merely broken manifest: bad data is reported.</summary>
    public static ProjectHealthReport Analyze(ProjectSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var manifest = snapshot.Manifest;
        var layers = manifest.Layers;
        var byId = LayerIndex(layers);
        long canvasPixels = Math.Max(1L, (long)manifest.Width * manifest.Height);
        var removable = DeadLayerIds(snapshot).ToHashSet();
        var issues = new List<ProjectHealthIssue>();

        foreach (var layer in layers)
        {
            if (IsDead(layer, manifest.Timeline))
            {
                bool autoFixable = removable.Contains(layer.Id);
                issues.Add(new ProjectHealthIssue
                {
                    Severity = ProjectHealthSeverity.Warning,
                    Code = ProjectHealthCodes.InvisibleOrZeroOpacityLayer,
                    LayerId = layer.Id,
                    Message = DeadLayerMessage(layer, manifest.Timeline, autoFixable),
                    AutoFixable = autoFixable,
                });
            }
            if (snapshot.Images.TryGetValue(layer.Id, out var image) && image.PixelCount > canvasPixels * OversizedSurfaceFactor)
            {
                double times = (double)image.PixelCount / canvasPixels;
                issues.Add(new ProjectHealthIssue
                {
                    Severity = ProjectHealthSeverity.Warning,
                    Code = ProjectHealthCodes.OversizedSurfaceMemory,
                    LayerId = layer.Id,
                    Message = $"The layer \"{layer.Name}\" holds a {image.Width} × {image.Height} surface "
                        + $"({image.PixelCount} pixels, {times.ToString("0.0", CultureInfo.InvariantCulture)} times the "
                        + $"{manifest.Width} × {manifest.Height} canvas), so decoding or rendering it can run out of memory.",
                    // Resizing pixels is not a safe automatic change: it would resample a deliverable.
                    AutoFixable = false,
                });
            }
        }

        long memory = 0;
        foreach (var image in snapshot.Images.Values) memory += image.PixelCount * 4;
        foreach (var mask in snapshot.Masks.Values) memory += mask.PixelCount;

        int keyframeCount = 0;
        if (manifest.Timeline is { } timeline)
        {
            int duration = timeline.DurationFrames;
            foreach (var track in timeline.Tracks) keyframeCount += KeyCount(track);
            var shots = ShotRanges(layers, timeline);
            var layerIds = byId.Keys.ToHashSet();

            foreach (var track in timeline.Tracks)
            {
                if (!layerIds.Contains(track.LayerId))
                {
                    issues.Add(new ProjectHealthIssue
                    {
                        Severity = ProjectHealthSeverity.Info,
                        Code = ProjectHealthCodes.EmptyAnimationTrack,
                        LayerId = track.LayerId,
                        Message = "A timeline track names a layer that is no longer in the document, so the record is redundant.",
                        AutoFixable = true,
                    });
                    continue;
                }
                int limit = KeyLimit(track, timeline);
                int outside = CountKeysOutside(track, limit);
                if (outside > 0)
                {
                    issues.Add(new ProjectHealthIssue
                    {
                        Severity = ProjectHealthSeverity.Error,
                        Code = ProjectHealthCodes.OutOfRangeKeyframes,
                        LayerId = track.LayerId,
                        Message = $"The track for \"{NameOf(byId, track.LayerId)}\" has {outside} keyframe(s) outside "
                            + $"frames 0-{limit - 1}, so those keys are unreachable and the timeline cannot be trusted.",
                        AutoFixable = true,
                    });
                }
                if (ClipIsOutOfRange(track, timeline))
                {
                    issues.Add(new ProjectHealthIssue
                    {
                        Severity = ProjectHealthSeverity.Error,
                        Code = ProjectHealthCodes.OutOfRangeClip,
                        LayerId = track.LayerId,
                        Message = $"The clip for \"{NameOf(byId, track.LayerId)}\" covers frames {track.InFrame}-{track.OutFrame} "
                            + $"on a {duration}-frame timeline, so its window is impossible.",
                        AutoFixable = true,
                    });
                }
                else if (IsRedundantTrack(track, timeline, layerIds))
                {
                    issues.Add(new ProjectHealthIssue
                    {
                        Severity = ProjectHealthSeverity.Info,
                        Code = ProjectHealthCodes.EmptyAnimationTrack,
                        LayerId = track.LayerId,
                        Message = $"The track for \"{NameOf(byId, track.LayerId)}\" holds no keyframe, clip, media or mesh "
                            + "and spans the whole timeline, so the record only costs space.",
                        AutoFixable = true,
                    });
                }
            }

            if (shots.Count >= 2)
            {
                foreach (var layer in layers)
                {
                    if (layer.Adjustment is null) continue;
                    var track = FindTrack(timeline, layer.Id);
                    if (track is not null && !CoversWholeTimeline(track, timeline)) continue;
                    var shot = OwningShot(layer, shots, byId);
                    issues.Add(new ProjectHealthIssue
                    {
                        Severity = ProjectHealthSeverity.Warning,
                        Code = ProjectHealthCodes.UnclippedAdjustmentBleed,
                        LayerId = layer.Id,
                        Message = $"The {layer.Adjustment.Kind} adjustment \"{layer.Name}\" has no clip range on a "
                            + $"{shots.Count}-shot timeline, so it reaches every shot and bleeds across the cuts"
                            + (shot is { } range
                                ? $"; clipping it to its shot (frames {range.In}-{range.Out}) is safe."
                                : ", and no single shot owns it, so where it should stop is an editing decision."),
                        AutoFixable = shot is not null,
                    });
                }
            }
        }

        var ordered = issues
            .OrderByDescending(issue => issue.Severity)
            .ThenBy(issue => issue.Code, StringComparer.Ordinal)
            .ThenBy(issue => issue.LayerId)
            .ToList();
        int penalty = ordered.Sum(issue => PenaltyOf(issue.Code));
        return new ProjectHealthReport
        {
            Score = Math.Clamp(MaxScore - penalty, 0, MaxScore),
            EstimatedMemoryBytes = memory,
            LayerCount = layers.Count,
            KeyframeCount = keyframeCount,
            Issues = ordered,
        };
    }

    /// <summary>
    /// Repairs every finding that can be repaired without touching a visible pixel: keyframes outside
    /// the timeline, impossible clip windows, unclipped adjustments that belong to one shot, track
    /// records that hold nothing, and layers that render nothing and that no other layer depends on.
    /// The whole repair is a single undoable history step. A document whose manifest stays invalid
    /// after the repair — or whose layers are protected — is left exactly as it was.
    /// </summary>
    /// <returns>The number of concrete repairs applied: dropped keyframes, clamped clips, removed
    /// tracks and deleted layers together. 0 means nothing was safe to change.</returns>
    public static int AutoFixSafeIssues(EditorDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.ActiveTextDraft is not null) return 0;
        if (Analyze(document.Snapshot).AutoFixableCount == 0) return 0;

        int repaired = 0;
        EditorDocument.AutomationEdit? edit = null;
        try
        {
            edit = document.PrepareAutomation(draft => repaired = Repair(draft), AutoFixOperation);
        }
        catch (ProjectFormatException)
        {
            // The package cannot be described by the format even after the repair; change nothing.
            return 0;
        }
        catch (ArgumentException)
        {
            // A protected layer is in the way; a person has to decide about it.
            return 0;
        }
        if (edit is null || repaired == 0) return 0;
        try
        {
            return edit.Commit() ? repaired : 0;
        }
        catch (ProjectFormatException)
        {
            return 0;
        }
        catch (ArgumentException)
        {
            return 0;
        }
    }

    /// <summary>Applies the repairs to the detached draft the automation edit isolated.</summary>
    private static int Repair(EditorDocument draft)
    {
        var manifest = draft.Snapshot.Manifest;
        int repaired = 0;

        // The timeline goes first: deleting layers runs the format validator, which needs a timeline
        // whose clips and keys already fit the document.
        if (manifest.Timeline is { } timeline && timeline.DurationFrames >= 1)
        {
            var candidate = timeline.Clone();
            int timelineRepairs = TrimTimeline(candidate, manifest.Layers);
            if (timelineRepairs > 0 && TimelineStillValid(candidate, manifest.Layers))
            {
                manifest.Timeline = candidate;
                repaired += timelineRepairs;
            }
        }

        var dead = DeadLayerIds(draft.Snapshot);
        dead.RemoveAll(id => (draft.GetLayerLocks(id) & LayerLocks.All) != 0);
        if (dead.Count > 0)
        {
            // DeleteLayers validates before it mutates, so a refusal leaves the timeline repair intact.
            try
            {
                if (draft.DeleteLayers(dead)) repaired += dead.Count;
            }
            catch (ProjectFormatException)
            {
            }
        }
        return repaired;
    }

    /// <summary>Drops, clamps and prunes until a valid timeline is left. Returns the repair count.</summary>
    private static int TrimTimeline(ProjectTimeline timeline, IReadOnlyList<ProjectLayerRecord> layers)
    {
        int repaired = 0;
        foreach (var track in timeline.Tracks)
        {
            int limit = KeyLimit(track, timeline);
            foreach (var property in Enum.GetValues<AnimationProperty>())
                repaired += track.Keys(property).RemoveAll(key => IsOutOfRangeKey(key, limit));
        }
        foreach (var track in timeline.Tracks)
        {
            if (!ClipIsOutOfRange(track, timeline)) continue;
            int start = Math.Clamp(track.InFrame, 0, timeline.DurationFrames - 1);
            track.InFrame = start;
            track.OutFrame = Math.Clamp(track.OutFrame, start + 1, timeline.DurationFrames);
            repaired++;
        }

        var shots = ShotRanges(layers, timeline);
        if (shots.Count >= 2)
        {
            var byId = LayerIndex(layers);
            foreach (var layer in layers)
            {
                if (layer.Adjustment is null || OwningShot(layer, shots, byId) is not { } shot) continue;
                var track = FindTrack(timeline, layer.Id);
                if (track is not null && !CoversWholeTimeline(track, timeline)) continue;
                if (track is null) timeline.Tracks.Add(new() { LayerId = layer.Id, InFrame = shot.In, OutFrame = shot.Out });
                else { track.InFrame = shot.In; track.OutFrame = shot.Out; }
                repaired++;
            }
        }

        var layerIds = layers.Select(layer => layer.Id).ToHashSet();
        repaired += timeline.Tracks.RemoveAll(track => IsRedundantTrack(track, timeline, layerIds));
        return repaired;
    }

    /// <summary>Whether the trimmed timeline is one the format accepts for these layers.</summary>
    private static bool TimelineStillValid(ProjectTimeline timeline, IReadOnlyList<ProjectLayerRecord> layers)
    {
        try
        {
            return timeline.IsValidFor(layers);
        }
        catch (ArgumentException)
        {
            // A manifest with duplicate layer ids cannot be indexed; nothing about it is safe to fix.
            return false;
        }
    }

    /// <summary>
    /// The dead layers a repair may delete: they render nothing, they carry no authored timeline
    /// data, and no other layer, clip or media record depends on them. The bottom layer is always
    /// kept so a document never loses its last one.
    /// </summary>
    private static List<Guid> DeadLayerIds(ProjectSnapshot snapshot)
    {
        var layers = snapshot.Manifest.Layers;
        var keep = new HashSet<Guid>();
        foreach (var layer in layers)
        {
            if (layer.ParentId is { } parent) keep.Add(parent);
            if (layer.MaskSourceId is { } source) keep.Add(source);
        }
        foreach (var track in snapshot.Manifest.Timeline?.Tracks ?? [])
        {
            if (track.PinAttachment is { } pin) keep.Add(pin.TargetLayerId);
            if (track.MotionEffects?.Morph is { } morph) keep.Add(morph.TargetLayerId);
            // Authored timeline data or a media clip: parked work, not clutter, and the clip owns an
            // asset whose file a deletion would orphan.
            if (track.Media is not null || HasKeys(track) || track.Mesh is not null
                || track.MotionEffects is not null || track.PinAttachment is not null)
                keep.Add(track.LayerId);
        }
        var dead = layers
            .Where(layer => RendersNothing(layer) && !keep.Contains(layer.Id))
            .Select(layer => layer.Id)
            .ToList();
        if (dead.Count > 0 && dead.Count == layers.Count) dead.Remove(layers[0].Id);
        return dead;
    }

    /// <summary>A layer that draws nothing: hidden, or held at an opacity of 0 for the whole timeline.</summary>
    private static bool IsDead(ProjectLayerRecord layer, ProjectTimeline? timeline) =>
        RendersNothing(layer) || OpacityIsAnimatedToZero(layer, timeline);

    private static bool RendersNothing(ProjectLayerRecord layer) => !layer.IsVisible || layer.OpacityOrOne <= 0;

    /// <summary>An opacity track whose every key is 0, so the layer never shows in any frame.</summary>
    private static bool OpacityIsAnimatedToZero(ProjectLayerRecord layer, ProjectTimeline? timeline)
    {
        if (timeline is null) return false;
        var keys = FindTrack(timeline, layer.Id)?.Opacity;
        if (keys is not { Count: > 0 }) return false;
        foreach (var key in keys) if (key.Value > 0) return false;
        return true;
    }

    private static string DeadLayerMessage(ProjectLayerRecord layer, ProjectTimeline? timeline, bool autoFixable)
    {
        string state = !layer.IsVisible ? "is hidden"
            : layer.OpacityOrOne <= 0 ? "has an opacity of 0"
            : OpacityIsAnimatedToZero(layer, timeline) ? "is keyed to an opacity of 0 in every frame"
            : "renders nothing";
        string message = layer.IsGroupOrFalse
            ? $"The folder \"{layer.Name}\" {state}, so everything inside it renders nothing in any frame."
            : $"The layer \"{layer.Name}\" {state}, so it contributes nothing to any frame.";
        return autoFixable
            ? message + " Nothing depends on it, so it can be removed safely."
            : message + " It is kept because it carries authored animation, another layer depends on it, "
                + "or the document must keep one layer.";
    }

    /// <summary>The shot groups of a timeline: top-level folders whose own clip is shorter than the timeline.</summary>
    private static Dictionary<Guid, (int In, int Out)> ShotRanges(IReadOnlyList<ProjectLayerRecord> layers, ProjectTimeline timeline)
    {
        var groups = layers.Where(layer => layer.IsGroupOrFalse && layer.ParentId is null).Select(layer => layer.Id).ToHashSet();
        var ranges = new Dictionary<Guid, (int In, int Out)>();
        foreach (var track in timeline.Tracks)
        {
            if (!groups.Contains(track.LayerId) || CoversWholeTimeline(track, timeline) || track.OutFrame <= track.InFrame)
                continue;
            ranges.TryAdd(track.LayerId, (track.InFrame, track.OutFrame));
        }
        return ranges;
    }

    /// <summary>The shot one layer belongs to, following folder parents upward.</summary>
    private static (int In, int Out)? OwningShot(ProjectLayerRecord layer,
        IReadOnlyDictionary<Guid, (int In, int Out)> shots, IReadOnlyDictionary<Guid, ProjectLayerRecord> byId)
    {
        Guid? parent = layer.ParentId;
        for (int depth = 0; parent is { } id && depth < 64; depth++)
        {
            if (shots.TryGetValue(id, out var range)) return range;
            parent = byId.TryGetValue(id, out var owner) ? owner.ParentId : null;
        }
        return null;
    }

    /// <summary>A track that carries no key, clip, media, mesh or pin and spans the whole timeline.</summary>
    private static bool IsRedundantTrack(LayerAnimationTrack track, ProjectTimeline timeline, IReadOnlySet<Guid> layerIds)
    {
        if (!layerIds.Contains(track.LayerId)) return true;
        return !HasKeys(track) && track.Mesh is null && track.Media is null && track.MotionEffects is null
            && track.PinAttachment is null && track.ContentOffsetFrames is null && CoversWholeTimeline(track, timeline);
    }

    private static bool HasKeys(LayerAnimationTrack track)
    {
        foreach (var property in Enum.GetValues<AnimationProperty>())
            if (track.Keys(property).Count > 0) return true;
        return false;
    }

    private static int KeyCount(LayerAnimationTrack track)
    {
        int count = 0;
        foreach (var property in Enum.GetValues<AnimationProperty>()) count += track.Keys(property).Count;
        return count;
    }

    /// <summary>The exclusive frame ceiling the format holds this track's keys to.</summary>
    private static int KeyLimit(LayerAnimationTrack track, ProjectTimeline timeline) =>
        track.ContentOffsetFrames is null ? timeline.DurationFrames : ProjectTimeline.MaxFrames;

    private static bool IsOutOfRangeKey(AnimationKeyframe key, int limit) => key.Frame < 0 || key.Frame >= limit;

    private static int CountKeysOutside(LayerAnimationTrack track, int limit)
    {
        int outside = 0;
        foreach (var property in Enum.GetValues<AnimationProperty>())
            foreach (var key in track.Keys(property))
                if (IsOutOfRangeKey(key, limit)) outside++;
        return outside;
    }

    private static bool ClipIsOutOfRange(LayerAnimationTrack track, ProjectTimeline timeline) =>
        track.InFrame < 0 || track.OutFrame > timeline.DurationFrames || track.OutFrame <= track.InFrame;

    private static bool CoversWholeTimeline(LayerAnimationTrack track, ProjectTimeline timeline) =>
        track.InFrame <= 0 && track.OutFrame >= timeline.DurationFrames;

    private static LayerAnimationTrack? FindTrack(ProjectTimeline timeline, Guid layerId)
    {
        foreach (var track in timeline.Tracks)
            if (track.LayerId == layerId) return track;
        return null;
    }

    /// <summary>Layer lookup that tolerates a corrupt manifest with repeated ids instead of throwing.</summary>
    private static Dictionary<Guid, ProjectLayerRecord> LayerIndex(IReadOnlyList<ProjectLayerRecord> layers)
    {
        var byId = new Dictionary<Guid, ProjectLayerRecord>(layers.Count);
        foreach (var layer in layers) byId.TryAdd(layer.Id, layer);
        return byId;
    }

    private static string NameOf(IReadOnlyDictionary<Guid, ProjectLayerRecord> byId, Guid id) =>
        byId.TryGetValue(id, out var layer) ? layer.Name : ProjectValidator.Uuid(id);

    /// <summary>How many points one finding costs, by kind: structural errors outrank clutter.</summary>
    private static int PenaltyOf(string code) => code switch
    {
        ProjectHealthCodes.OutOfRangeKeyframes => 15,
        ProjectHealthCodes.OutOfRangeClip => 12,
        ProjectHealthCodes.OversizedSurfaceMemory => 10,
        ProjectHealthCodes.UnclippedAdjustmentBleed => 8,
        ProjectHealthCodes.InvisibleOrZeroOpacityLayer => 5,
        ProjectHealthCodes.EmptyAnimationTrack => 2,
        _ => 5,
    };
}
