namespace Compositor.Core;

/// <summary>
/// After Effects class echo and afterimage trails for one moving layer. Each move duplicates the
/// layer it is given into a stack of ghosts and writes only the ordinary layer fields and animation
/// tracks the renderer already plays, so every ghost stays editable frame by frame:
/// <list type="bullet">
/// <item><see cref="ApplyTimeEchoTrails"/>: the classic <c>Echo</c> stack. <c>echoCount</c> copies,
/// each one delayed by another <c>frameDelay</c> frames — keys and clip window both travel — and each
/// one dimmer than the one before by <c>decayFactor</c>. The result is the smooth motion smear an
/// animator builds with staggered, faded duplicates.</item>
/// <item><see cref="ApplyChromaticGhostTrails"/>: the cyber / AMV variant. A red ghost and a cyan
/// ghost sit behind the layer, one delay apart, their pixels separated into the red channel and the
/// green-plus-blue pair — a two color fringe that reads as a chromatic split on fast action.</item>
/// <item><see cref="ApplyZoomBurstAfterimages"/>: the impact wave. <c>copyCount</c> copies, each one
/// larger than the last by <c>scaleStep</c> and dimmer by a fixed decay, centered on the same point,
/// so a punch, a flash or a speed dash leaves a ring of expanding afterimages.</item>
/// </list>
/// <para>
/// Every move resolves and plans first, then opens one detached automation draft, does all of its
/// duplicating and writing there, and publishes a single history step: one <c>Undo()</c> puts the
/// document, its layer list and its timeline back exactly as they were. A request is refused with
/// <see langword="false"/> — before anything is written — when the source is a folder, an adjustment
/// layer, a web scene or a layer without pixels, when it is locked, when a parameter is outside its
/// documented range, when the layer, keyframe or pixel budget cannot hold the ghosts, or when the
/// delayed window of the last ghost would not fit the timeline. A refused call leaves the manifest,
/// the assets and the history untouched.
/// </para>
/// <para>
/// The ghosts are plain duplicates: they share the source's immutable raster and mask, so a time
/// echo or a zoom burst costs no pixels at all. Only the chromatic move rebuilds pixels, because a
/// color separation cannot be expressed by a layer field; each tinted ghost gets its own copy of the
/// surface and the source keeps its own. Name, opacity, resting placement and clip are written per
/// ghost, so a later edit of one ghost never reaches the others.
/// </para>
/// </summary>
public static class MotionEchoTrailLibrary
{
    /// <summary>Smallest trail the time echo move will build; one ghost is still a trail.</summary>
    public const int MinEchoCount = 1;

    /// <summary>Largest trail the time echo move will build; beyond this a trail reads as soup.</summary>
    public const int MaxEchoCount = 24;

    /// <summary>Smallest gap between two ghosts, in frames. Zero would stack them on one frame.</summary>
    public const int MinFrameDelay = 1;

    /// <summary>Largest gap between two ghosts, in frames.</summary>
    public const int MaxFrameDelay = 60;

    /// <summary>Faintest per-ghost opacity decay the time echo move accepts.</summary>
    public const double MinDecayFactor = .05;

    /// <summary>Brightest per-ghost opacity decay; 1 is a flat stack with no falloff.</summary>
    public const double MaxDecayFactor = 1;

    /// <summary>Smallest impact wave the zoom burst move will build.</summary>
    public const int MinCopyCount = 1;

    /// <summary>Largest impact wave the zoom burst move will build.</summary>
    public const int MaxCopyCount = 24;

    /// <summary>Smallest growth step between two impact rings, as a fraction of the layer size.</summary>
    public const double MinScaleStep = .01;

    /// <summary>Largest growth step between two impact rings, as a fraction of the layer size.</summary>
    public const double MaxScaleStep = 2;

    /// <summary>Faintest ghost opacity a move accepts; a fully transparent ghost is nothing to see.</summary>
    public const double MinOpacity = .01;

    /// <summary>Fully opaque ghost.</summary>
    public const double MaxOpacity = 1;

    /// <summary>Ghosts one chromatic call adds: one red, one cyan.</summary>
    public const int ChromaticGhostCount = 2;

    /// <summary>
    /// Opacity falloff of the zoom burst rings. The move has no decay argument of its own, so the
    /// wave always drains at this rate: each ring after the first keeps 82% of the one before it.
    /// </summary>
    public const double ZoomBurstDecay = .82;

    /// <summary>Ghosts a time echo adds when the caller does not say.</summary>
    public const int DefaultEchoCount = 4;

    /// <summary>Frames between two ghosts when the caller does not say.</summary>
    public const int DefaultFrameDelay = 2;

    /// <summary>Per-ghost opacity decay when the caller does not say.</summary>
    public const double DefaultDecayFactor = .65;

    /// <summary>Opacity of each chromatic ghost when the caller does not say.</summary>
    public const double DefaultChromaticOpacity = .45;

    /// <summary>Rings a zoom burst adds when the caller does not say.</summary>
    public const int DefaultCopyCount = 4;

    /// <summary>Growth between two zoom burst rings when the caller does not say.</summary>
    public const double DefaultScaleStep = .08;

    /// <summary>Opacity of the first zoom burst ring when the caller does not say.</summary>
    public const double DefaultStartOpacity = .5;

    /// <summary>Duration a timeline created by this library starts at, matching a new project.</summary>
    private const int DefaultDurationFrames = 120;

    /// <summary>Frame rate a timeline created by this library starts at, matching a new project.</summary>
    private const int DefaultFramesPerSecond = 24;

    /// <summary>Which channel a chromatic ghost keeps; everything else is dropped.</summary>
    private enum GhostTint
    {
        /// <summary>The ghost keeps the source's own pixels.</summary>
        None,

        /// <summary>Red separation: red survives, green and blue are cleared.</summary>
        Red,

        /// <summary>Cyan separation: green and blue survive, red is cleared.</summary>
        Cyan,
    }

    /// <summary>
    /// What one ghost in the stack is: the name suffix that identifies it, how many frames late it
    /// arrives, the opacity it renders at, the multiplier on the layer's resting size, and the channel
    /// separation its pixels get.
    /// </summary>
    private readonly record struct GhostPlan(
        string Suffix,
        int DelayFrames,
        double Opacity,
        double ScaleFactor,
        GhostTint Tint);

    // --- Pure arithmetic, so a caller can predict a ghost before writing it ---

    /// <summary>
    /// The opacity of ghost <paramref name="echoIndex"/> in a time echo trail: the source opacity
    /// multiplied by <paramref name="decayFactor"/> once per step, so ghost 1 is the brightest and
    /// every later ghost is dimmer. Non-finite input falls back to the move's own defaults and the
    /// result is always inside 0–1, which is what the timeline accepts.
    /// </summary>
    /// <param name="sourceOpacity">Opacity of the layer being echoed, 0–1.</param>
    /// <param name="decayFactor">Share of the previous ghost's opacity each step keeps, 0–1.</param>
    /// <param name="echoIndex">Ghost number, 1 for the first ghost behind the source.</param>
    /// <returns>The opacity in 0–1.</returns>
    public static double EchoOpacity(double sourceOpacity, double decayFactor, int echoIndex)
    {
        double basis = double.IsFinite(sourceOpacity) ? Math.Clamp(sourceOpacity, 0, MaxOpacity) : MaxOpacity;
        double decay = double.IsFinite(decayFactor) ? Math.Clamp(decayFactor, 0, MaxDecayFactor) : DefaultDecayFactor;
        int index = Math.Max(1, echoIndex);
        return Math.Clamp(basis * Math.Pow(decay, index), 0, MaxOpacity);
    }

    /// <summary>
    /// The size multiplier of ring <paramref name="copyIndex"/> in a zoom burst: 1 plus
    /// <paramref name="scaleStep"/> once per ring, so ring 1 is already one step larger than the
    /// layer and every later ring grows by the same step.
    /// </summary>
    /// <param name="scaleStep">Growth per ring, as a fraction of the layer size.</param>
    /// <param name="copyIndex">Ring number, 1 for the innermost ring.</param>
    /// <returns>The multiplier, at least 1.</returns>
    public static double ZoomBurstScale(double scaleStep, int copyIndex)
    {
        double step = double.IsFinite(scaleStep) ? Math.Clamp(scaleStep, 0, MaxScaleStep) : DefaultScaleStep;
        return 1 + step * Math.Max(1, copyIndex);
    }

    /// <summary>
    /// The opacity of ring <paramref name="copyIndex"/> in a zoom burst: <paramref name="startOpacity"/>
    /// drained by <see cref="ZoomBurstDecay"/> once per ring, so the innermost ring is the brightest.
    /// </summary>
    /// <param name="startOpacity">Opacity of the first ring, 0–1.</param>
    /// <param name="copyIndex">Ring number, 1 for the innermost ring.</param>
    /// <returns>The opacity in 0–1.</returns>
    public static double ZoomBurstOpacity(double startOpacity, int copyIndex)
    {
        double basis = double.IsFinite(startOpacity) ? Math.Clamp(startOpacity, 0, MaxOpacity) : DefaultStartOpacity;
        int index = Math.Max(1, copyIndex);
        return Math.Clamp(basis * Math.Pow(ZoomBurstDecay, index - 1), 0, MaxOpacity);
    }

    // --- The three moves ---

    /// <summary>
    /// Builds the classic time echo: <paramref name="echoCount"/> duplicates of
    /// <paramref name="sourceLayerId"/>, ghost <c>i</c> delayed by <c>i * frameDelay</c> frames and
    /// rendered at <c>sourceOpacity * decayFactor^i</c>. Both the clip window and every animation key
    /// travel with the delay, so each ghost replays exactly the motion its layer had a little earlier
    /// and the stack reads as one smooth smear of movement. The source layer itself is never touched:
    /// its clip, its keys, its placement and its pixels stay exactly as they were.
    /// </summary>
    /// <param name="doc">The open document; the call publishes one undo step on it.</param>
    /// <param name="sourceLayerId">The moving layer to echo: a drawable, unlocked layer with pixels.</param>
    /// <param name="echoCount">How many ghosts to add, 1–24.</param>
    /// <param name="frameDelay">Frames between two ghosts, 1–60; ghost <c>i</c> arrives
    /// <c>i * frameDelay</c> frames after its predecessor position.</param>
    /// <param name="decayFactor">Share of opacity each ghost keeps, .05–1; lower is a shorter, faster
    /// dying trail.</param>
    /// <returns>
    /// <see langword="true"/> when the stack was committed as one history step;
    /// <see langword="false"/> when the layer, a parameter, a budget or the timeline refuses it, in
    /// which case the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyTimeEchoTrails(
        EditorDocument doc,
        Guid sourceLayerId,
        int echoCount = DefaultEchoCount,
        int frameDelay = DefaultFrameDelay,
        double decayFactor = DefaultDecayFactor)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (echoCount is < MinEchoCount or > MaxEchoCount) return false;
        if (frameDelay is < MinFrameDelay or > MaxFrameDelay) return false;
        if (!double.IsFinite(decayFactor) || decayFactor is < MinDecayFactor or > MaxDecayFactor) return false;
        if (!TryResolveSource(doc, sourceLayerId, out var source)) return false;

        var plans = new GhostPlan[echoCount];
        for (int index = 1; index <= echoCount; index++)
        {
            plans[index - 1] = new GhostPlan(
                $"echo {index}",
                frameDelay * index,
                EchoOpacity(source.OpacityOrOne, decayFactor, index),
                1,
                GhostTint.None);
        }
        return ApplyPlans(doc, source, plans, "MotionEchoTimeTrails");
    }

    /// <summary>
    /// Builds the chromatic ghost pair: a red separation one <paramref name="frameDelay"/> late and a
    /// cyan separation two delays late, each rendered at <paramref name="opacity"/>. A red ghost keeps
    /// only the red channel and a cyan ghost keeps green plus blue, so the two copies fringe away from
    /// the picture exactly where the layer moved — the cyber / AMV look for a fast action cut. The
    /// tinted pixels are new surfaces: the source layer's own image is never modified.
    /// </summary>
    /// <param name="doc">The open document; the call publishes one undo step on it.</param>
    /// <param name="sourceLayerId">The moving layer to fringe: a drawable, unlocked layer with pixels.</param>
    /// <param name="frameDelay">Frames between the source and the red ghost, and again between the red
    /// and the cyan ghost; 1–60.</param>
    /// <param name="opacity">Opacity of each tinted ghost, .01–1.</param>
    /// <returns>
    /// <see langword="true"/> when both ghosts were committed as one history step;
    /// <see langword="false"/> when the layer, a parameter, a budget or the timeline refuses it, in
    /// which case the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyChromaticGhostTrails(
        EditorDocument doc,
        Guid sourceLayerId,
        int frameDelay = DefaultFrameDelay,
        double opacity = DefaultChromaticOpacity)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (frameDelay is < MinFrameDelay or > MaxFrameDelay) return false;
        if (!double.IsFinite(opacity) || opacity is < MinOpacity or > MaxOpacity) return false;
        if (!TryResolveSource(doc, sourceLayerId, out var source)) return false;
        // A color separation is a pixel operation, so the source must own an image to separate.
        if (!doc.Snapshot.Images.ContainsKey(sourceLayerId)) return false;

        var plans = new GhostPlan[]
        {
            new("chroma red", frameDelay, opacity, 1, GhostTint.Red),
            new("chroma cyan", frameDelay * ChromaticGhostCount, opacity, 1, GhostTint.Cyan),
        };
        return ApplyPlans(doc, source, plans, "MotionEchoChromaticGhosts");
    }

    /// <summary>
    /// Builds the zoom burst: <paramref name="copyCount"/> duplicates of
    /// <paramref name="sourceLayerId"/>, ring <c>i</c> larger than the layer by
    /// <c>i * scaleStep</c> and dimmer by <see cref="ZoomBurstDecay"/> once per ring, all centered on
    /// the same point and all sharing the source's clip, so the stack reads as an impact wave
    /// expanding out of the subject. The rings carry no time offset; the growth and the falloff do
    /// the work.
    /// </summary>
    /// <param name="doc">The open document; the call publishes one undo step on it.</param>
    /// <param name="sourceLayerId">The layer to burst: a drawable, unlocked layer with pixels.</param>
    /// <param name="copyCount">How many rings to add, 1–24.</param>
    /// <param name="scaleStep">Growth per ring as a fraction of the layer size, .01–2.</param>
    /// <param name="startOpacity">Opacity of the innermost ring, .01–1.</param>
    /// <returns>
    /// <see langword="true"/> when the rings were committed as one history step;
    /// <see langword="false"/> when the layer, a parameter, a budget or the placement refuses it, in
    /// which case the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyZoomBurstAfterimages(
        EditorDocument doc,
        Guid sourceLayerId,
        int copyCount = DefaultCopyCount,
        double scaleStep = DefaultScaleStep,
        double startOpacity = DefaultStartOpacity)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (copyCount is < MinCopyCount or > MaxCopyCount) return false;
        if (!double.IsFinite(scaleStep) || scaleStep is < MinScaleStep or > MaxScaleStep) return false;
        if (!double.IsFinite(startOpacity) || startOpacity is < MinOpacity or > MaxOpacity) return false;
        if (!TryResolveSource(doc, sourceLayerId, out var source)) return false;

        var plans = new GhostPlan[copyCount];
        for (int index = 1; index <= copyCount; index++)
        {
            plans[index - 1] = new GhostPlan(
                $"burst {index}",
                0,
                ZoomBurstOpacity(startOpacity, index),
                ZoomBurstScale(scaleStep, index),
                GhostTint.None);
        }
        return ApplyPlans(doc, source, plans, "MotionEchoZoomBurst");
    }

    // --- Planning and the single history step ---

    /// <summary>
    /// Resolves a layer the three moves can duplicate: it exists, is not a folder, an adjustment
    /// layer or a web scene (none of them carries a placement and pixels of its own), has an image
    /// asset and a valid placement, and is unlocked for both structural and positional edits.
    /// </summary>
    private static bool TryResolveSource(EditorDocument doc, Guid sourceLayerId, out ProjectLayerRecord source)
    {
        source = null!;
        if (sourceLayerId == Guid.Empty) return false;
        var layer = doc.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == sourceLayerId);
        if (layer is null || layer.IsGroupOrFalse || layer.Adjustment is not null || layer.WebScene is not null) return false;
        if (layer.ImageFile is null || !layer.Transform.IsValid) return false;
        if (!doc.CanEditLayer(sourceLayerId, LayerLocks.None) || !doc.CanEditLayer(sourceLayerId, LayerLocks.Position)) return false;
        source = layer;
        return true;
    }

    /// <summary>
    /// Checks everything the ghosts will cost and whether they fit, then writes them inside one
    /// automation draft and publishes it as a single history step. Planning first is what lets a
    /// refused request leave the document untouched: no draft is opened until every ghost is known to
    /// be legal.
    /// </summary>
    private static bool ApplyPlans(
        EditorDocument doc,
        ProjectLayerRecord source,
        IReadOnlyList<GhostPlan> plans,
        string operation)
    {
        if (plans.Count == 0) return false;
        var snapshot = doc.Snapshot;
        var manifest = snapshot.Manifest;
        if (manifest.Layers.Count + plans.Count > Limits.MaxLayers) return false;

        var timeline = manifest.Timeline;
        int duration = timeline?.DurationFrames ?? DefaultDurationFrames;
        if (duration is < 1 or > ProjectTimeline.MaxFrames) return false;

        // A ghost that would start after the shot ends has nothing to show, so the delay is refused
        // rather than silently clipped away.
        int longestDelay = 0;
        foreach (var plan in plans) longestDelay = Math.Max(longestDelay, plan.DelayFrames);
        int windowIn = SourceWindow(timeline, source.Id, duration).InFrame;
        if ((long)windowIn + longestDelay >= duration) return false;

        // Every ghost clones the source track's keys and adds one image and mask entry of its own;
        // both ceilings are checked against the document as it stands, before anything is written.
        var sourceTrack = timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == source.Id);
        long sourceKeys = 0;
        if (sourceTrack is not null)
        {
            foreach (var property in Enum.GetValues<AnimationProperty>())
                sourceKeys += sourceTrack.Keys(property).Count;
        }
        if (TotalKeyframes(snapshot) + sourceKeys * plans.Count > ProjectTimeline.MaxKeyframes) return false;

        long ghostPixels = (snapshot.Images.TryGetValue(source.Id, out var image) ? image.PixelCount : 0)
            + (snapshot.Masks.TryGetValue(source.Id, out var mask) ? (long)mask.Width * mask.Height : 0);
        if (TotalPixels(snapshot) + ghostPixels * plans.Count > Limits.DocumentPixelBudget) return false;

        foreach (var plan in plans)
            if (ScaledPlacement(source.Transform, plan.ScaleFactor) is null) return false;

        try
        {
            var edit = doc.PrepareAutomation(draft => Build(draft, source, plans), operation);
            return edit.Commit();
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// The window a layer occupies on the timeline: its own clip when it has one, otherwise the whole
    /// duration, which is what a layer without a track renders for.
    /// </summary>
    private static (int InFrame, int OutFrame) SourceWindow(ProjectTimeline? timeline, Guid layerId, int durationFrames)
    {
        var track = timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        return track is null ? (0, durationFrames) : (track.InFrame, track.OutFrame);
    }

    /// <summary>Every animation key the manifest already holds, counted the way the validator counts them.</summary>
    private static long TotalKeyframes(ProjectSnapshot snapshot)
    {
        long total = 0;
        foreach (var track in snapshot.Manifest.Timeline?.Tracks ?? [])
            foreach (var property in Enum.GetValues<AnimationProperty>())
                total += track.Keys(property).Count;
        return total;
    }

    /// <summary>Every raster pixel the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long TotalPixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>
    /// The placement a ghost scaled by <paramref name="factor"/> would get — grown about its own
    /// center, which is what makes a zoom burst ring radiate from the subject — or null when the
    /// result would be outside what a layer placement may hold.
    /// </summary>
    private static LayerTransform? ScaledPlacement(LayerTransform transform, double factor)
    {
        if (factor == 1) return transform.IsValid ? transform : null;
        var center = transform.Center;
        var size = new SizeD(transform.Size.Width * factor, transform.Size.Height * factor);
        var placement = new LayerTransform
        {
            Origin = new PointD(center.X - size.Width / 2, center.Y - size.Height / 2),
            Size = size,
            Rotation = transform.Rotation,
            FlipX = transform.FlipX,
            FlipY = transform.FlipY,
            Sampling = transform.Sampling,
        };
        return placement.IsValid ? placement : null;
    }

    /// <summary>
    /// Builds the stack inside the draft: duplicate, rename, dim, grow, tint and delay one ghost at a
    /// time. Anything the draft refuses throws, which aborts the whole step instead of publishing a
    /// half-built trail.
    /// </summary>
    private static void Build(EditorDocument draft, ProjectLayerRecord source, IReadOnlyList<GhostPlan> plans)
    {
        // An echo needs a timeline to be late on. A project that never animated anything gets the
        // default one, so the delayed clips have a duration to sit inside.
        if (draft.Snapshot.Manifest.Timeline is null
            && !draft.SetAnimationSettings(DefaultDurationFrames, DefaultFramesPerSecond, loop: true))
            throw new InvalidOperationException("The echo trail could not create a timeline.");
        int duration = draft.Snapshot.Manifest.Timeline!.DurationFrames;

        foreach (var plan in plans)
        {
            if (draft.DuplicateLayers([source.Id], out var mapping).Count == 0
                || !mapping.TryGetValue(source.Id, out var ghostId))
                throw new InvalidOperationException("The echo trail could not duplicate the layer.");
            var ghost = draft.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == ghostId)
                ?? throw new InvalidOperationException("The echo copy is missing from the manifest.");

            ghost.Name = GhostName(draft.Snapshot.Manifest, source.Name, plan.Suffix);
            ghost.Opacity = Math.Clamp(plan.Opacity, 0, MaxOpacity);
            if (plan.ScaleFactor != 1)
                ghost.Transform = ScaledPlacement(ghost.Transform, plan.ScaleFactor)
                    ?? throw new InvalidOperationException("The zoom burst ring does not fit a layer placement.");
            if (plan.Tint is not GhostTint.None) TintGhost(draft, ghostId, plan.Tint);
            DelayGhost(draft, ghostId, plan.DelayFrames, duration);
        }
    }

    /// <summary>
    /// Delays one ghost: its clip window slides later, and its keys slide with it so the ghost replays
    /// the motion the source had a little earlier. Keys a delay would push past the end of the
    /// timeline are dropped — they sat outside the shot and never rendered — and the timeline's own
    /// duration is never changed. A native media clip keeps its content offset: it is not retimed,
    /// because the clip window alone already replays the same source fragment a little later.
    /// </summary>
    private static void DelayGhost(EditorDocument draft, Guid ghostId, int delayFrames, int durationFrames)
    {
        var timeline = draft.Snapshot.Manifest.Timeline
            ?? throw new InvalidOperationException("The echo trail needs a timeline.");
        var track = timeline.Tracks.FirstOrDefault(candidate => candidate.LayerId == ghostId);
        if (track is null)
        {
            track = new LayerAnimationTrack { LayerId = ghostId, InFrame = 0, OutFrame = durationFrames };
            timeline.Tracks.Add(track);
        }
        int inFrame = track.InFrame + delayFrames;
        int outFrame = (int)Math.Min((long)track.OutFrame + delayFrames, durationFrames);
        if (inFrame < 0 || outFrame > durationFrames || outFrame <= inFrame)
            throw new InvalidOperationException("The delayed echo does not fit the timeline.");

        if (track.ContentOffsetFrames is null)
        {
            foreach (var property in Enum.GetValues<AnimationProperty>())
            {
                var keys = track.Keys(property);
                if (keys.Count == 0) continue;
                var shifted = keys
                    .Where(key => (long)key.Frame + delayFrames < durationFrames)
                    .Select(key => key with { Frame = key.Frame + delayFrames })
                    .ToList();
                keys.Clear();
                keys.AddRange(shifted);
            }
        }
        track.InFrame = inFrame;
        track.OutFrame = outFrame;
        if (track.Media is { } media)
        {
            int span = outFrame - inFrame;
            track.Media = media with
            {
                FadeInFrames = Math.Min(media.FadeInFrames, span),
                FadeOutFrames = Math.Min(media.FadeOutFrames, span),
            };
        }
    }

    /// <summary>
    /// Rebuilds one ghost's pixels as a channel separation. The surface is cloned first — surfaces are
    /// shared between the source and its duplicates, so tinting in place would recolor the layer the
    /// caller asked to keep — and only the channels the separation keeps survive. Premultiplied alpha
    /// stays consistent because clearing a channel can only lower it toward zero.
    /// </summary>
    private static void TintGhost(EditorDocument draft, Guid ghostId, GhostTint tint)
    {
        if (!draft.Snapshot.Images.TryGetValue(ghostId, out var original))
            throw new InvalidOperationException("The tinted echo has no pixels to separate.");
        var separated = original.Clone();
        for (int index = 0; index < separated.Pixels.Length; index += 4)
        {
            if (tint == GhostTint.Red)
            {
                separated.Pixels[index + 1] = 0;
                separated.Pixels[index + 2] = 0;
            }
            else
            {
                separated.Pixels[index] = 0;
            }
        }
        separated.MarkModified();
        if (!draft.ReplaceLayerImage(ghostId, separated))
            throw new InvalidOperationException("The tinted echo could not take its separated pixels.");
    }

    /// <summary>
    /// The ghost's name: the source name plus which ghost it is, numbered only when the plain name is
    /// already taken, so a trail applied twice never leaves two layers sharing one name.
    /// </summary>
    private static string GhostName(ProjectManifest manifest, string sourceName, string suffix)
    {
        string baseName = $"{sourceName} {suffix}";
        var taken = manifest.Layers.Select(layer => layer.Name).ToHashSet(StringComparer.Ordinal);
        if (!taken.Contains(baseName)) return baseName;
        for (int number = 2; number <= Limits.MaxLayers; number++)
        {
            string candidate = $"{baseName} {number}";
            if (!taken.Contains(candidate)) return candidate;
        }
        return baseName;
    }
}
