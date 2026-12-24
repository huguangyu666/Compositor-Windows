using System.IO.Compression;

namespace Compositor.Core;

/// <summary>
/// One shot of a storyboard: where its picture comes from, how long it holds, and what happens on it.
/// <para>
/// A shot needs a picture — either <see cref="ImagePath"/>, a local 8-bit PNG decoded at assembly
/// time, or <see cref="FallbackColor"/> as a solid plate. A color passed alongside an image is the
/// backing fill under the image's transparent pixels, which is what keeps a cut-out plate opaque in
/// the finished export. <see cref="MotionStyle"/> and <see cref="TransitionIn"/> and
/// <see cref="OverlayVfx"/> use the lowercase tokens the MCP tool and the Mac storyboard presets
/// share; anything else is refused instead of silently ignored.
/// </para>
/// </summary>
public sealed record StoryboardShotSpec
{
    /// <summary>Shot name used for the plate layer, and as the prefix of everything the shot adds.</summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// Absolute or relative path to a local 8-bit PNG holding the shot's picture. It is decoded at
    /// assembly time and cover-fitted to the storyboard canvas; a PNG that is not 8-bit, is
    /// interlaced or exceeds 64 megapixels is refused rather than guessed at.
    /// </summary>
    public string? ImagePath { get; init; }

    /// <summary>Solid plate color, <c>#RGB</c> or <c>#RRGGBB</c>; the backing fill under an image.</summary>
    public string? FallbackColor { get; init; }

    /// <summary>Frames the shot holds, at least one. The clip is exactly <c>[in, in + duration)</c>.</summary>
    public int DurationFrames { get; init; }

    /// <summary><c>zoom_in</c>, <c>zoom_out</c>, <c>whip_left</c>, <c>whip_right</c>, <c>dolly_rise</c> or <c>static</c>.</summary>
    public string MotionStyle { get; init; } = "static";

    /// <summary>Travel and magnification scale, 0.2–2.0; it never changes the frame count.</summary>
    public double MotionIntensity { get; init; } = 1.0;

    /// <summary><c>none</c>, <c>flash</c>, <c>sweep_wipe</c> or <c>chromatic_split</c>, on the shot's head.</summary>
    public string TransitionIn { get; init; } = "none";

    /// <summary><c>none</c>, <c>slanted_bars</c>, <c>sunburst</c> or <c>dual_laser</c>, over the whole shot.</summary>
    public string OverlayVfx { get; init; } = "none";

    /// <summary>Accents this shot on the storyboard's beat grid (<see cref="StoryboardSpec.BeatsPerMinute"/>).</summary>
    public bool BeatSync { get; init; }
}

/// <summary>
/// A whole storyboard: the canvas, the frame rate, the ordered shots, and the optional finishing
/// pass. <see cref="TimelineStoryboardAssembler.Assemble"/> turns it into one complete, exportable
/// timeline in a single undoable step.
/// </summary>
public sealed record StoryboardSpec
{
    /// <summary>Canvas width the assembled project is given.</summary>
    public int Width { get; init; } = 1920;

    /// <summary>Canvas height the assembled project is given.</summary>
    public int Height { get; init; } = 1080;

    /// <summary>Timeline frame rate, 1–120. 60 is the native export rate.</summary>
    public int Fps { get; init; } = 60;

    /// <summary>Shots in playback order; their durations are laid end to end from frame zero.</summary>
    public IReadOnlyList<StoryboardShotSpec> Shots { get; init; } = [];

    /// <summary>Clips one deterministic film-grain adjustment over the whole storyboard.</summary>
    public bool AddFilmGrain { get; init; }

    /// <summary>Tempo of the beat grid beat-synced shots pulse on, 40–240 BPM.</summary>
    public double BeatsPerMinute { get; init; } = 120;

    /// <summary>Frame the first beat lands on; later beats follow the tempo grid.</summary>
    public int BeatOffsetFrames { get; init; }
}

/// <summary>Where one shot ended up: its exact clip, the layer holding it, and the tokens that were applied.</summary>
public sealed record StoryboardShotRange(
    int Index,
    string Name,
    Guid PlateLayerId,
    int InFrame,
    int OutFrame,
    string MotionStyle,
    string TransitionIn,
    string OverlayVfx)
{
    /// <summary>Frames the shot is visible on, always <c>OutFrame - InFrame</c>.</summary>
    public int Frames => OutFrame - InFrame;
}

/// <summary>What <see cref="TimelineStoryboardAssembler.Assemble"/> published, for a caller that reports the result.</summary>
public sealed record StoryboardAssemblyResult(
    int Width,
    int Height,
    int Fps,
    int TotalFrames,
    int LayerCount,
    IReadOnlyList<StoryboardShotRange> Shots);

/// <summary>
/// The storyboard assembly engine: one structured shot list in, one complete multi-shot project out.
/// <para>
/// Every shot becomes a full-canvas plate clipped to an exact half-open frame range
/// <c>[inFrame, outFrame)</c>. Ranges are laid end to end from frame zero, so two neighboring shots
/// never share a frame and no frame is left empty: the second shot starts on the very frame the first
/// one stops rendering on. The whole assembly is planned and validated before a pixel is generated,
/// then published as a single undo step through the same automation draft the app uses, so
/// <see cref="ProjectValidator.Validate"/> passes on the result and one Undo removes everything.
/// </para>
/// <para>
/// Each plate is composed at the storyboard canvas size with a small overscan
/// (<see cref="PlateOverscan"/>) and every motion is keyed at a scale of <see cref="BaseScale"/> or
/// larger, so a zoom, a whip pan or a rise can never expose a canvas edge. Motion is never allowed to
/// leave the clip either: keys land on the first and last visible frame only.
/// </para>
/// <para>
/// Refusal is silent and total — <see langword="null"/> with the document untouched — when the shot
/// list, a token, a duration, an image, the pixel budget or the layer ceiling is outside what the
/// engine supports. The engine is deterministic: the same spec always produces the same bytes.
/// </para>
/// </summary>
public static class TimelineStoryboardAssembler
{
    /// <summary>Most shots one storyboard may hold.</summary>
    public const int MaxShots = 128;

    /// <summary>Weakest accepted motion intensity.</summary>
    public const double MinMotionIntensity = 0.2;

    /// <summary>Strongest accepted motion intensity.</summary>
    public const double MaxMotionIntensity = 2.0;

    /// <summary>Slowest accepted beat grid.</summary>
    public const double MinBeatsPerMinute = 40;

    /// <summary>Fastest accepted beat grid.</summary>
    public const double MaxBeatsPerMinute = 240;

    /// <summary>Frames a flash transition covers at the head of its shot.</summary>
    public const int FlashTransitionFrames = 5;

    /// <summary>Frames a sweep-wipe transition covers at the head of its shot.</summary>
    public const int SweepTransitionFrames = 9;

    /// <summary>Frames a chromatic-split transition covers at the head of its shot.</summary>
    public const int ChromaticTransitionFrames = 7;

    /// <summary>Shortest head window that can read as a transition; shorter shots simply cut.</summary>
    private const int MinTransitionFrames = 2;

    /// <summary>
    /// Headroom every plate carries, so the cover fit's fractional placement cannot leave a hairline
    /// of canvas showing at scale 1.0.
    /// </summary>
    private const double PlateOverscan = 1.06;

    /// <summary>The resting scale a moving plate starts from, so a pan always has room to travel.</summary>
    private const double BaseScale = 1.04;

    /// <summary>Extra magnification a zoom accumulates at full intensity.</summary>
    private const double ZoomTravel = 0.16;

    /// <summary>Magnification a whip adds so its lateral travel stays covered at full intensity.</summary>
    private const double WhipOverscan = 0.12;

    /// <summary>Fraction of the canvas width a whip covers each side at full intensity.</summary>
    private const double WhipTravel = 0.055;

    /// <summary>Magnification a rise adds so its vertical travel stays covered at full intensity.</summary>
    private const double RiseOverscan = 0.10;

    /// <summary>Fraction of the canvas height a rise covers each side at full intensity.</summary>
    private const double RiseTravel = 0.05;

    /// <summary>Peak red/cyan displacement of the chromatic-split transition, in document pixels.</summary>
    private const double ChromaticPeak = 26;

    /// <summary>Peak flash strength the flash transition reaches on its first frame.</summary>
    private const double FlashPeak = 100;

    /// <summary>Peak wash strength one beat accent reaches.</summary>
    private const double BeatPulsePeak = 34;

    /// <summary>Fixed grain seed: every assembly of the same storyboard is byte-identical.</summary>
    private const uint GrainSeed = 0x5749_3B01u;

    /// <summary>Largest plate a storyboard shot may decode, in pixels (an 8192×8192 frame).</summary>
    private const long MaxDecodedPlatePixels = 67_108_864;

    /// <summary>Layer names are capped so a long shot title cannot bloat the manifest.</summary>
    private const int MaxLayerNameLength = 64;

    /// <summary>The plate color under an image that supplies none of its own.</summary>
    private static readonly (byte R, byte G, byte B) DefaultPlateColor = (10, 10, 12);

    /// <summary>
    /// Assembles <paramref name="spec"/> into <paramref name="document"/> as one undoable step and
    /// reports the exact ranges it published.
    /// </summary>
    /// <param name="doc">The document to build in. Its canvas is resized to the storyboard's when
    /// they differ; nothing else already in it is removed.</param>
    /// <param name="spec">The storyboard: canvas, frame rate, ordered shots and finishing options.</param>
    /// <returns>The published canvas, frame count, added layer count and per-shot ranges, or
    /// <see langword="null"/> when the spec is outside what the engine supports; a refused call leaves
    /// the document byte-for-byte untouched.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> or <paramref name="spec"/> is null.</exception>
    public static StoryboardAssemblyResult? Assemble(EditorDocument doc, StoryboardSpec spec)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(spec);
        if (!TryPlan(doc, spec, out var plan)) return null;

        int layersBefore = doc.Snapshot.Manifest.Layers.Count;
        var ranges = new List<StoryboardShotRange>(plan.Shots.Count);
        bool ok = true;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                var manifest = draft.Snapshot.Manifest;
                if (manifest.Width != plan.Width || manifest.Height != plan.Height)
                {
                    // The storyboard owns its canvas, so assembling into a differently sized project
                    // moves the window on the existing artwork instead of refusing the job.
                    if (!draft.SetCanvasSize(plan.Width, plan.Height, anchor: 4)) { ok = false; return; }
                }
                if (!draft.SetAnimationSettings(plan.TotalFrames, plan.Fps, loop: false)) { ok = false; return; }

                Guid? firstPlate = null;
                foreach (var shot in plan.Shots)
                {
                    manifest = draft.Snapshot.Manifest;
                    manifest.ActiveLayerId = null;
                    var plate = draft.ImportImage(shot.Plate, shot.LayerName);
                    firstPlate ??= plate.Id;
                    if (!draft.SetAnimationClip(plate.Id, shot.InFrame, shot.OutFrame)
                        || !ApplyMotion(draft, shot, plate.Id)
                        || !ApplyTransition(draft, shot)
                        || !ApplyOverlay(draft, shot)
                        || !ApplyBeatAccents(draft, shot, plan.Beats))
                    {
                        ok = false;
                        return;
                    }
                    ranges.Add(new StoryboardShotRange(shot.Index, plate.Name, plate.Id, shot.InFrame, shot.OutFrame,
                        shot.MotionToken, shot.TransitionToken, shot.OverlayToken));
                }

                if (plan.AddFilmGrain && !AddFilmGrain(draft, plan.TotalFrames)) { ok = false; return; }

                manifest = draft.Snapshot.Manifest;
                manifest.Version = Math.Max(manifest.Version, 12);
                if (firstPlate is { } active) manifest.ActiveLayerId = active;
            }, "AssembleStoryboard");
            if (!ok || !edit.Commit()) return null;
        }
        catch (Exception exception) when (exception is ArgumentException or ProjectFormatException or InvalidOperationException)
        {
            // The automation draft is discarded on a throw, so the document is still untouched.
            return null;
        }

        int added = doc.Snapshot.Manifest.Layers.Count - layersBefore;
        return new StoryboardAssemblyResult(plan.Width, plan.Height, plan.Fps, plan.TotalFrames, added, ranges);
    }

    // ------------------------------------------------------------------ planning

    private enum ShotMotion { Static, ZoomIn, ZoomOut, WhipLeft, WhipRight, DollyRise }

    private enum ShotTransition { None, Flash, SweepWipe, ChromaticSplit }

    private enum ShotOverlay { None, SlantedBars, Sunburst, DualLaser }

    private sealed record ShotDraft(
        int Index,
        string LayerName,
        string MotionToken,
        string TransitionToken,
        string OverlayToken,
        int DurationFrames,
        string? ImagePath,
        bool HasColor,
        (byte R, byte G, byte B) Color,
        ShotMotion Motion,
        double Intensity,
        ShotTransition Transition,
        ShotOverlay Overlay,
        bool BeatSync);

    private sealed record PlannedShot(
        int Index,
        string LayerName,
        string MotionToken,
        string TransitionToken,
        string OverlayToken,
        int InFrame,
        int OutFrame,
        ShotMotion Motion,
        double Intensity,
        ShotTransition Transition,
        int TransitionEnd,
        ShotOverlay Overlay,
        bool BeatSync,
        Surface Plate,
        Surface? Sweep,
        Surface? Bars,
        Surface? Burst);

    private sealed record Plan(
        int Width,
        int Height,
        int Fps,
        int TotalFrames,
        bool AddFilmGrain,
        IReadOnlyList<int> Beats,
        IReadOnlyList<PlannedShot> Shots);

    /// <summary>
    /// Validates the whole storyboard and builds every generated surface before the document is
    /// touched, so a refused call cannot leave half an assembly behind.
    /// </summary>
    private static bool TryPlan(EditorDocument document, StoryboardSpec spec, out Plan plan)
    {
        plan = null!;
        if (spec.Shots is not { Count: > 0 } shots || shots.Count > MaxShots) return false;
        if (spec.Width is < 1 or > Limits.MaxSide || spec.Height is < 1 or > Limits.MaxSide) return false;
        if ((long)spec.Width * spec.Height > Limits.MaxSurfacePixels) return false;
        if (spec.Fps is < 1 or > 120) return false;
        if (!double.IsFinite(spec.BeatsPerMinute) || spec.BeatsPerMinute is < MinBeatsPerMinute or > MaxBeatsPerMinute) return false;
        if (spec.BeatOffsetFrames < 0 || spec.BeatOffsetFrames >= ProjectTimeline.MaxFrames) return false;

        var drafts = new List<ShotDraft>(shots.Count);
        long total = 0;
        for (int index = 0; index < shots.Count; index++)
        {
            if (shots[index] is not { } shot) return false;
            int duration = shot.DurationFrames;
            if (duration is < 1 or > ProjectTimeline.MaxFrames) return false;
            total += duration;
            if (total > ProjectTimeline.MaxFrames) return false;
            if (!TryMotionStyle(shot.MotionStyle, out var motion)) return false;
            if (!double.IsFinite(shot.MotionIntensity) || shot.MotionIntensity is < MinMotionIntensity or > MaxMotionIntensity) return false;
            if (!TryTransition(shot.TransitionIn, out var transition)) return false;
            if (!TryOverlay(shot.OverlayVfx, out var overlay)) return false;

            string? imagePath = string.IsNullOrWhiteSpace(shot.ImagePath) ? null : shot.ImagePath.Trim();
            bool hasColor = TryParseColor(shot.FallbackColor, out var color);
            if (!string.IsNullOrWhiteSpace(shot.FallbackColor) && !hasColor) return false;
            if (imagePath is null && !hasColor) return false;
            if (imagePath is not null && !File.Exists(imagePath)) return false;

            string name = ShotName(shot.Name, index);
            drafts.Add(new ShotDraft(index, LayerName(name), CanonicalMotion(motion), CanonicalTransition(transition),
                CanonicalOverlay(overlay), duration, imagePath, hasColor, hasColor ? color : DefaultPlateColor,
                motion, shot.MotionIntensity, transition, overlay, shot.BeatSync));
        }

        if (!FitsBudget(document, spec.Width, spec.Height, drafts, spec.AddFilmGrain, out int addedLayers)) return false;
        if (document.Snapshot.Manifest.Layers.Count + addedLayers > Limits.MaxLayers) return false;

        var beats = BeatFrames(spec.Fps, spec.BeatsPerMinute, spec.BeatOffsetFrames, (int)total);
        var planned = new List<PlannedShot>(drafts.Count);
        int inFrame = 0;
        foreach (var draft in drafts)
        {
            int outFrame = inFrame + draft.DurationFrames;
            Surface? image = draft.ImagePath is null ? null : DecodePng(draft.ImagePath);
            if (draft.ImagePath is not null && image is null) return false;
            var plate = ComposePlate(spec.Width, spec.Height, image, draft.Color);
            int span = outFrame - inFrame;
            var transition = draft.Transition;
            int transitionEnd = transition switch
            {
                ShotTransition.Flash => inFrame + Math.Min(FlashTransitionFrames, span),
                ShotTransition.SweepWipe => inFrame + Math.Min(SweepTransitionFrames, span),
                ShotTransition.ChromaticSplit => inFrame + Math.Min(ChromaticTransitionFrames, span),
                _ => inFrame,
            };
            if (transitionEnd - inFrame < MinTransitionFrames) transition = ShotTransition.None;
            planned.Add(new PlannedShot(draft.Index, draft.LayerName, draft.MotionToken, CanonicalTransition(transition),
                draft.OverlayToken, inFrame, outFrame, draft.Motion, draft.Intensity, transition, transitionEnd, draft.Overlay,
                draft.BeatSync, plate,
                transition == ShotTransition.SweepWipe ? SweepWipeSurface(spec.Width, spec.Height) : null,
                draft.Overlay == ShotOverlay.SlantedBars ? SlantedBarsSurface(spec.Width, spec.Height) : null,
                draft.Overlay == ShotOverlay.Sunburst ? SunburstSurface(spec.Width, spec.Height) : null));
            inFrame = outFrame;
        }

        plan = new Plan(spec.Width, spec.Height, spec.Fps, (int)total, spec.AddFilmGrain, beats, planned);
        return true;
    }

    /// <summary>
    /// Counts the layers and canvas-sized pixels this storyboard will add and refuses before any of
    /// them is generated when the document could not hold them.
    /// </summary>
    private static bool FitsBudget(EditorDocument document, int width, int height, IReadOnlyList<ShotDraft> shots,
        bool addFilmGrain, out int addedLayers)
    {
        long canvas = (long)width * height;
        if (canvas <= 0 || canvas > Limits.MaxSurfacePixels) { addedLayers = 0; return false; }
        int surfaces = shots.Count, layers = shots.Count;
        foreach (var shot in shots)
        {
            switch (shot.Transition)
            {
                case ShotTransition.SweepWipe: surfaces++; layers++; break;
                case ShotTransition.ChromaticSplit: layers += 2; break;
                case ShotTransition.Flash: layers++; break;
            }
            switch (shot.Overlay)
            {
                case ShotOverlay.SlantedBars: surfaces++; layers++; break;
                case ShotOverlay.Sunburst: surfaces++; layers++; break;
                case ShotOverlay.DualLaser: layers += 2; break;
            }
            if (shot.BeatSync) layers++;
        }
        if (addFilmGrain) layers++;
        addedLayers = layers;
        long used = Pixels(document.Snapshot);
        return canvas * surfaces <= Limits.DocumentPixelBudget - used;
    }

    /// <summary>The beat grid a beat-synced shot pulses on, in timeline frames.</summary>
    private static int[] BeatFrames(int fps, double beatsPerMinute, int offsetFrames, int totalFrames)
    {
        double interval = fps * 60.0 / beatsPerMinute;
        if (!(interval >= 1) || totalFrames <= 0) return [];
        var frames = new List<int>(Math.Min(totalFrames, 4096));
        for (int beat = 0; beat < totalFrames; beat++)
        {
            int frame = (int)Math.Round(offsetFrames + beat * interval, MidpointRounding.AwayFromZero);
            if (frame >= totalFrames) break;
            if (frames.Count == 0 || frame > frames[^1]) frames.Add(frame);
        }
        return [.. frames];
    }

    private static bool TryMotionStyle(string? value, out ShotMotion motion)
    {
        switch (value)
        {
            case "zoom_in": motion = ShotMotion.ZoomIn; return true;
            case "zoom_out": motion = ShotMotion.ZoomOut; return true;
            case "whip_left": motion = ShotMotion.WhipLeft; return true;
            case "whip_right": motion = ShotMotion.WhipRight; return true;
            case "dolly_rise": motion = ShotMotion.DollyRise; return true;
            case "static": motion = ShotMotion.Static; return true;
            default: motion = ShotMotion.Static; return false;
        }
    }

    private static bool TryTransition(string? value, out ShotTransition transition)
    {
        switch (value)
        {
            case "none": transition = ShotTransition.None; return true;
            case "flash": transition = ShotTransition.Flash; return true;
            case "sweep_wipe": transition = ShotTransition.SweepWipe; return true;
            case "chromatic_split": transition = ShotTransition.ChromaticSplit; return true;
            default: transition = ShotTransition.None; return false;
        }
    }

    private static bool TryOverlay(string? value, out ShotOverlay overlay)
    {
        switch (value)
        {
            case "none": overlay = ShotOverlay.None; return true;
            case "slanted_bars": overlay = ShotOverlay.SlantedBars; return true;
            case "sunburst": overlay = ShotOverlay.Sunburst; return true;
            case "dual_laser": overlay = ShotOverlay.DualLaser; return true;
            default: overlay = ShotOverlay.None; return false;
        }
    }

    private static string CanonicalMotion(ShotMotion motion) => motion switch
    {
        ShotMotion.ZoomIn => "zoom_in",
        ShotMotion.ZoomOut => "zoom_out",
        ShotMotion.WhipLeft => "whip_left",
        ShotMotion.WhipRight => "whip_right",
        ShotMotion.DollyRise => "dolly_rise",
        _ => "static",
    };

    private static string CanonicalTransition(ShotTransition transition) => transition switch
    {
        ShotTransition.Flash => "flash",
        ShotTransition.SweepWipe => "sweep_wipe",
        ShotTransition.ChromaticSplit => "chromatic_split",
        _ => "none",
    };

    private static string CanonicalOverlay(ShotOverlay overlay) => overlay switch
    {
        ShotOverlay.SlantedBars => "slanted_bars",
        ShotOverlay.Sunburst => "sunburst",
        ShotOverlay.DualLaser => "dual_laser",
        _ => "none",
    };

    /// <summary>A usable one-line shot name, defaulting to its position in the list.</summary>
    private static string ShotName(string? name, int index)
    {
        string flat = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (flat.Length == 0) return $"Shot {index + 1}";
        return flat.Length <= MaxLayerNameLength ? flat : flat[..MaxLayerNameLength];
    }

    /// <summary>The plate layer keeps the shot name; every other layer of the shot prefixes it.</summary>
    private static string LayerName(string shotName) => shotName;

    private static string ChildName(string shotName, string suffix)
    {
        string name = $"{shotName} {suffix}";
        return name.Length <= MaxLayerNameLength ? name : name[..MaxLayerNameLength];
    }

    // ------------------------------------------------------------------ motion and effects

    /// <summary>
    /// Keys the shot's camera move on its first and last visible frame. Scale never drops below
    /// <see cref="BaseScale"/> and a whip or rise carries enough extra magnification for its travel,
    /// so no amount of motion can reveal a canvas corner.
    /// </summary>
    private static bool ApplyMotion(EditorDocument draft, PlannedShot shot, Guid layerId)
    {
        if (shot.Motion == ShotMotion.Static || shot.OutFrame - shot.InFrame < 2) return true;
        double width = draft.Snapshot.Manifest.Width, height = draft.Snapshot.Manifest.Height;
        double centerX = width / 2, centerY = height / 2, intensity = shot.Intensity;
        double startX = centerX, endX = centerX, startY = centerY, endY = centerY;
        double startScale = BaseScale, endScale = BaseScale;
        switch (shot.Motion)
        {
            case ShotMotion.ZoomIn:
                endScale = BaseScale + ZoomTravel * intensity;
                break;
            case ShotMotion.ZoomOut:
                startScale = BaseScale + ZoomTravel * intensity;
                break;
            case ShotMotion.WhipLeft:
                startScale = endScale = BaseScale + WhipOverscan * intensity;
                startX = centerX + width * WhipTravel * intensity / 2;
                endX = centerX - width * WhipTravel * intensity / 2;
                break;
            case ShotMotion.WhipRight:
                startScale = endScale = BaseScale + WhipOverscan * intensity;
                startX = centerX - width * WhipTravel * intensity / 2;
                endX = centerX + width * WhipTravel * intensity / 2;
                break;
            case ShotMotion.DollyRise:
                startScale = endScale = BaseScale + RiseOverscan * intensity;
                startY = centerY + height * RiseTravel * intensity / 2;
                endY = centerY - height * RiseTravel * intensity / 2;
                break;
        }

        int first = shot.InFrame, last = shot.OutFrame - 1;
        return draft.SetAnimationKeys(layerId, first, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.ScaleX] = startScale,
            [AnimationProperty.ScaleY] = startScale,
            [AnimationProperty.PositionX] = startX,
            [AnimationProperty.PositionY] = startY,
        }, "smooth") && draft.SetAnimationKeys(layerId, last, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.ScaleX] = endScale,
            [AnimationProperty.ScaleY] = endScale,
            [AnimationProperty.PositionX] = endX,
            [AnimationProperty.PositionY] = endY,
        }, "linear");
    }

    /// <summary>
    /// Draws the shot's entrance over its own head frames. Nothing straddles the cut: the previous
    /// shot stops on the frame before, so a transition can never bleed onto a neighbor.
    /// </summary>
    private static bool ApplyTransition(EditorDocument draft, PlannedShot shot)
    {
        if (shot.Transition == ShotTransition.None || shot.TransitionEnd - shot.InFrame < MinTransitionFrames) return true;
        int first = shot.InFrame, end = shot.TransitionEnd, span = end - first;
        switch (shot.Transition)
        {
            case ShotTransition.Flash:
            {
                var flash = AddAdjustment(draft, AdjustmentKind.CrossFlash, ChildName(shot.LayerName, "Flash"));
                var effect = Effect(flash);
                double radius = Math.Clamp(Math.Min(draft.Snapshot.Manifest.Width, draft.Snapshot.Manifest.Height) * .65, 8, 2000);
                effect.CrossFlashSettings = new CrossFlashSettings
                {
                    Strength = FlashPeak,
                    CenterX = .5,
                    CenterY = .48,
                    Radius = radius,
                    AngleDeg = 0,
                    Rays = 4,
                    Wash = .22,
                    Color = new AdjustmentColor(1, 1, 1),
                };
                effect.MarkModified();
                if (!draft.SetAnimationClip(flash.Id, first, end)) return false;
                for (int frame = first; frame < end; frame++)
                {
                    // Full strength on the cut frame, ease-out to nothing on the last visible frame.
                    double settle = span <= 1 ? 0 : (frame - first) / (double)(span - 1);
                    double amount = FlashPeak * Math.Pow(1 - settle, 1.7);
                    if (!draft.SetAnimationKeys(flash.Id, frame, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.EffectAmount] = Math.Clamp(amount, 0, 100),
                    }, "linear")) return false;
                }
                return true;
            }
            case ShotTransition.SweepWipe:
            {
                if (shot.Sweep is null) return false;
                double width = draft.Snapshot.Manifest.Width;
                draft.Snapshot.Manifest.ActiveLayerId = null;
                var sweep = draft.ImportImage(shot.Sweep, ChildName(shot.LayerName, "Sweep Wipe"));
                if (!draft.SetAnimationClip(sweep.Id, first, end)) return false;
                double centerX = sweep.Transform.Center.X, centerY = sweep.Transform.Center.Y;
                return draft.SetAnimationKeys(sweep.Id, first, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = centerX + width * .62,
                    [AnimationProperty.PositionY] = centerY,
                }, "smooth") && draft.SetAnimationKeys(sweep.Id, end - 1, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = centerX - width * .62,
                    [AnimationProperty.PositionY] = centerY,
                }, "linear");
            }
            case ShotTransition.ChromaticSplit:
            {
                return ApplyChromaticTear(draft, shot, first, end, angle: 0, peak: ChromaticPeak, exponent: 1.0, suffix: "Chroma Tear")
                    && ApplyChromaticTear(draft, shot, first, end, angle: 180, peak: ChromaticPeak * .62, exponent: 1.7, suffix: "Chroma Rebound");
            }
        }
        return true;
    }

    private static bool ApplyChromaticTear(EditorDocument draft, PlannedShot shot, int first, int end,
        double angle, double peak, double exponent, string suffix)
    {
        var tear = AddAdjustment(draft, AdjustmentKind.ChromaticAberration, ChildName(shot.LayerName, suffix));
        var effect = Effect(tear);
        effect.ChromaticAberrationSettings = new ChromaticAberrationSettings { Amount = 0, Angle = angle };
        effect.MarkModified();
        if (!draft.SetAnimationClip(tear.Id, first, end)) return false;
        int span = end - first;
        for (int frame = first; frame < end; frame++)
        {
            double settle = span <= 1 ? 0 : (frame - first) / (double)(span - 1);
            double amount = peak * Math.Pow(1 - settle, exponent);
            if (!draft.SetAnimationKeys(tear.Id, frame, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.EffectAmount] = Math.Clamp(amount, 0, 100),
            }, "linear")) return false;
        }
        return true;
    }

    /// <summary>Lays the shot's overlay across its whole clip, above the plate and below the next shot.</summary>
    private static bool ApplyOverlay(EditorDocument draft, PlannedShot shot)
    {
        switch (shot.Overlay)
        {
            case ShotOverlay.None:
                return true;
            case ShotOverlay.SlantedBars:
            {
                if (shot.Bars is null) return false;
                draft.Snapshot.Manifest.ActiveLayerId = null;
                var bars = draft.ImportImage(shot.Bars, ChildName(shot.LayerName, "Slanted Bars"));
                if (!draft.SetAnimationClip(bars.Id, shot.InFrame, shot.OutFrame)) return false;
                // The slam: the framing bars drive in over the first frames and hold for the rest.
                int slamEnd = Math.Min(shot.OutFrame - 1, shot.InFrame + 5);
                if (slamEnd - shot.InFrame < 1) return true;
                for (int frame = shot.InFrame; frame <= slamEnd; frame++)
                {
                    double progress = (frame - shot.InFrame) / (double)(slamEnd - shot.InFrame);
                    double eased = 1 - Math.Pow(2, -9 * Math.Clamp(progress, 0, 1));
                    double scaleY = 1.38 - .38 * eased;
                    if (!draft.SetAnimationKeys(bars.Id, frame, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.ScaleX] = 1.04,
                        [AnimationProperty.ScaleY] = scaleY,
                    }, "linear")) return false;
                }
                return true;
            }
            case ShotOverlay.Sunburst:
            {
                if (shot.Burst is null) return false;
                draft.Snapshot.Manifest.ActiveLayerId = null;
                var burst = draft.ImportImage(shot.Burst, ChildName(shot.LayerName, "Sunburst"));
                burst.BlendMode = LayerBlendMode.Screen;
                if (!draft.SetAnimationClip(burst.Id, shot.InFrame, shot.OutFrame)) return false;
                if (shot.OutFrame - shot.InFrame < 3) return true;
                // Only ever scaled up: the burst stays full-bleed and no corner can open.
                return draft.SetAnimationKeys(burst.Id, shot.InFrame, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = 1.0,
                    [AnimationProperty.ScaleY] = 1.0,
                }, "smooth") && draft.SetAnimationKeys(burst.Id, shot.OutFrame - 1, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = 1.06,
                    [AnimationProperty.ScaleY] = 1.06,
                }, "linear");
            }
            case ShotOverlay.DualLaser:
                return ApplyDualLasers(draft, shot);
        }
        return true;
    }

    /// <summary>Two tight anamorphic flares igniting on the shot, never a full-screen wash.</summary>
    private static bool ApplyDualLasers(EditorDocument draft, PlannedShot shot)
    {
        int first = shot.InFrame, end = shot.OutFrame, ignite = Math.Min(end - 1, first + Math.Max(2, (end - first) / 2));
        double radius = Math.Clamp(Math.Min(draft.Snapshot.Manifest.Width, draft.Snapshot.Manifest.Height) * .11, 28, 320);
        return AddLaser(draft, shot, .34, .44, first, end, ignite, radius, "Laser Left")
            && AddLaser(draft, shot, .66, .44, first, end, ignite, radius, "Laser Right");
    }

    private static bool AddLaser(EditorDocument draft, PlannedShot shot, double centerX, double centerY,
        int first, int end, int ignite, double radius, string suffix)
    {
        var laser = AddAdjustment(draft, AdjustmentKind.CrossFlash, ChildName(shot.LayerName, suffix));
        var effect = Effect(laser);
        effect.CrossFlashSettings = new CrossFlashSettings
        {
            Strength = 92,
            CenterX = Math.Clamp(centerX, 0, 1),
            CenterY = Math.Clamp(centerY, 0, 1),
            Radius = radius,
            AngleDeg = -6,
            Rays = 2,
            Wash = .06,
            Color = new AdjustmentColor(1, .06, .12),
        };
        effect.MarkModified();
        if (!draft.SetAnimationClip(laser.Id, first, end)) return false;
        if (!draft.SetAnimationKeys(laser.Id, first, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.EffectAmount] = 0,
        }, "linear")) return false;
        if (ignite > first && !draft.SetAnimationKeys(laser.Id, ignite, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.EffectAmount] = 94,
        }, "smooth")) return false;
        return draft.SetAnimationKeys(laser.Id, end - 1, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.EffectAmount] = 72,
        }, "linear");
    }

    /// <summary>
    /// One clipped accent layer per beat-synced shot. The accent snaps in on the beat and settles
    /// before the next one, and it never leaves the shot's own clip.
    /// </summary>
    private static bool ApplyBeatAccents(EditorDocument draft, PlannedShot shot, IReadOnlyList<int> beats)
    {
        if (!shot.BeatSync) return true;
        var amounts = new SortedDictionary<int, double>();
        foreach (int beat in beats)
        {
            if (beat < shot.InFrame || beat >= shot.OutFrame) continue;
            if (beat - 1 >= shot.InFrame) amounts.TryAdd(beat - 1, 0);
            amounts[beat] = Math.Max(amounts.GetValueOrDefault(beat), BeatPulsePeak);
            if (beat + 1 < shot.OutFrame) amounts[beat + 1] = Math.Max(amounts.GetValueOrDefault(beat + 1), BeatPulsePeak * .4);
            if (beat + 2 < shot.OutFrame) amounts.TryAdd(beat + 2, 0);
        }
        if (amounts.Count == 0) return true;

        var pulse = AddAdjustment(draft, AdjustmentKind.CrossFlash, ChildName(shot.LayerName, "Beat Pulse"));
        var effect = Effect(pulse);
        effect.CrossFlashSettings = new CrossFlashSettings
        {
            Strength = BeatPulsePeak,
            CenterX = .5,
            CenterY = .5,
            Radius = Math.Clamp(Math.Min(draft.Snapshot.Manifest.Width, draft.Snapshot.Manifest.Height) * .7, 8, 2000),
            AngleDeg = 0,
            Rays = 0,
            Wash = .05,
            Color = new AdjustmentColor(1, .96, .92),
        };
        effect.MarkModified();
        if (!draft.SetAnimationClip(pulse.Id, shot.InFrame, shot.OutFrame)) return false;
        foreach (var (frame, amount) in amounts)
            if (!draft.SetAnimationKeys(pulse.Id, frame, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.EffectAmount] = Math.Clamp(amount, 0, 100),
            }, "linear")) return false;
        return true;
    }

    /// <summary>One deterministic grain pass over the whole storyboard.</summary>
    private static bool AddFilmGrain(EditorDocument draft, int totalFrames)
    {
        var grain = AddAdjustment(draft, AdjustmentKind.Grain, "Storyboard Film Grain");
        var effect = Effect(grain);
        effect.GrainSettings = new GrainSettings { Amount = 18, Size = 1.4, Roughness = 55, Seed = GrainSeed };
        effect.MarkModified();
        return draft.SetAnimationClip(grain.Id, 0, totalFrames);
    }

    // ------------------------------------------------------------------ document helpers

    /// <summary>Adds a creative adjustment above every layer, because these presets read the whole composite.</summary>
    private static ProjectLayerRecord AddAdjustment(EditorDocument draft, AdjustmentKind kind, string name)
    {
        draft.Snapshot.Manifest.ActiveLayerId = null;
        var layer = draft.AddAdjustment(kind);
        // AddAdjustment names the layer after its kind, so disambiguate the way ImportImage does.
        layer.Name = FreeName(draft.Snapshot, name);
        return layer;
    }

    private static LayerAdjustment Effect(ProjectLayerRecord layer) =>
        layer.Adjustment ?? throw new InvalidOperationException("An adjustment layer was created without its settings.");

    /// <summary>The name, or the first free " 2", " 3", … variant, so two shots cannot share one.</summary>
    private static string FreeName(ProjectSnapshot snapshot, string baseName)
    {
        var taken = snapshot.Manifest.Layers.Select(layer => layer.Name).ToHashSet(StringComparer.Ordinal);
        if (!taken.Contains(baseName)) return baseName;
        for (int number = 2; number <= Limits.MaxLayers; number++)
        {
            string candidate = $"{baseName} {number}";
            if (!taken.Contains(candidate)) return candidate;
        }
        return baseName;
    }

    /// <summary>Pixels the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long Pixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    // ------------------------------------------------------------------ plate composition

    /// <summary>
    /// Builds the shot's full-canvas plate: the backing color, then the image cover-fitted through
    /// <see cref="PlateOverscan"/> so the picture is always full-bleed at scale 1.0.
    /// </summary>
    private static Surface ComposePlate(int width, int height, Surface? image, (byte R, byte G, byte B) color)
    {
        var plate = SolidSurface(width, height, color.R, color.G, color.B);
        if (image is null) return plate;
        double scale = Math.Max(width / (double)image.Width, height / (double)image.Height) * PlateOverscan;
        double drawWidth = Math.Max(1, image.Width * scale), drawHeight = Math.Max(1, image.Height * scale);
        var placement = new LayerTransform
        {
            Origin = new PointD((width - drawWidth) / 2, (height - drawHeight) / 2),
            Size = new SizeD(drawWidth, drawHeight),
            Sampling = LayerSampling.HighQuality,
        };
        var drawn = new Surface(width, height);
        Resampler.Draw(image, placement, drawn, 0, 0, width, height);
        Over(plate, drawn);
        return plate;
    }

    /// <summary>Source-over of one premultiplied surface onto another, in place.</summary>
    private static void Over(Surface backdrop, Surface source)
    {
        for (int index = 0; index < source.Pixels.Length && index + 3 < backdrop.Pixels.Length; index += 4)
        {
            int alpha = source.Pixels[index + 3];
            if (alpha == 0) continue;
            if (alpha == 255)
            {
                backdrop.Pixels[index] = source.Pixels[index];
                backdrop.Pixels[index + 1] = source.Pixels[index + 1];
                backdrop.Pixels[index + 2] = source.Pixels[index + 2];
                backdrop.Pixels[index + 3] = 255;
                continue;
            }
            int keep = 255 - alpha;
            backdrop.Pixels[index] = (byte)Math.Clamp(source.Pixels[index] + backdrop.Pixels[index] * keep / 255, 0, 255);
            backdrop.Pixels[index + 1] = (byte)Math.Clamp(source.Pixels[index + 1] + backdrop.Pixels[index + 1] * keep / 255, 0, 255);
            backdrop.Pixels[index + 2] = (byte)Math.Clamp(source.Pixels[index + 2] + backdrop.Pixels[index + 2] * keep / 255, 0, 255);
            backdrop.Pixels[index + 3] = (byte)Math.Clamp(alpha + backdrop.Pixels[index + 3] * keep / 255, 0, 255);
        }
    }

    private static bool TryParseColor(string? text, out (byte R, byte G, byte B) color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string value = text.Trim();
        if (value.StartsWith('#')) value = value[1..];
        if (value.Length is not (3 or 6) || !value.All(Uri.IsHexDigit)) return false;
        if (value.Length == 3) value = string.Concat(value.Select(c => new string(c, 2)));
        color = (Convert.ToByte(value[..2], 16), Convert.ToByte(value[2..4], 16), Convert.ToByte(value[4..6], 16));
        return true;
    }

    // ------------------------------------------------------------------ procedural surfaces

    private static Surface SolidSurface(int width, int height, byte red, byte green, byte blue)
    {
        var surface = new Surface(Math.Max(1, width), Math.Max(1, height));
        for (int index = 0; index < surface.Pixels.Length; index += 4)
        {
            surface.Pixels[index] = red;
            surface.Pixels[index + 1] = green;
            surface.Pixels[index + 2] = blue;
            surface.Pixels[index + 3] = 255;
        }
        return surface;
    }

    /// <summary>Writes one premultiplied pixel from a straight color and a coverage; color never exceeds alpha.</summary>
    private static void WritePixel(Surface surface, int index, double red, double green, double blue, double alpha)
    {
        int alphaByte = (byte)Math.Clamp(Math.Round(Math.Clamp(alpha, 0, 1) * 255), 0, 255);
        if (alphaByte == 0) return;
        surface.Pixels[index] = (byte)Math.Clamp(Math.Round(Math.Clamp(red, 0, 1) * alphaByte), 0, alphaByte);
        surface.Pixels[index + 1] = (byte)Math.Clamp(Math.Round(Math.Clamp(green, 0, 1) * alphaByte), 0, alphaByte);
        surface.Pixels[index + 2] = (byte)Math.Clamp(Math.Round(Math.Clamp(blue, 0, 1) * alphaByte), 0, alphaByte);
        surface.Pixels[index + 3] = (byte)alphaByte;
    }

    /// <summary>
    /// A soft diagonal light sweep: a hot white core with a pale cyan shoulder, fading to nothing
    /// well before the surface border so translating it across the frame shows no slab edge.
    /// </summary>
    private static Surface SweepWipeSurface(int width, int height)
    {
        var surface = new Surface(Math.Max(1, width), Math.Max(1, height));
        double band = Math.Max(10, surface.Width * .17);
        for (int y = 0; y < surface.Height; y++)
        {
            int row = y * surface.Stride;
            double normalY = (y + .5 - surface.Height * .5) / surface.Height;
            for (int x = 0; x < surface.Width; x++)
            {
                double normalX = (x + .5 - surface.Width * .5) / surface.Width;
                // A 20-degree tilt keeps the wipe from reading as a plain vertical slide.
                double along = normalX * .94 + normalY * .34;
                double distance = Math.Abs(along) * surface.Width;
                double core = Math.Exp(-Square(distance / (band * .30)));
                double shoulder = Math.Exp(-Square(distance / band)) * .45;
                double alpha = Math.Clamp(core + shoulder, 0, 1) * .92;
                if (alpha <= .004) continue;
                // The trailing shoulder carries a faint cyan fringe; the core stays white.
                double tint = Math.Clamp(along * 3, -1, 1);
                double red = 1.0 - .22 * Math.Max(0, tint);
                double green = .97 + .02 * Math.Abs(tint);
                double blue = .99;
                WritePixel(surface, row + x * 4, red, green, blue, alpha);
            }
        }
        return surface;
    }

    /// <summary>Slanted crimson framing bars at the top and bottom edge, anti-aliased.</summary>
    private static Surface SlantedBarsSurface(int width, int height)
    {
        var surface = new Surface(Math.Max(1, width), Math.Max(1, height));
        double barHeight = surface.Height * .13;
        double tan = Math.Tan(-4.5 * Math.PI / 180);
        for (int y = 0; y < surface.Height; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < surface.Width; x++)
            {
                double fromCenter = x + .5 - surface.Width * .5;
                double topEdge = barHeight + fromCenter * tan;
                double bottomEdge = surface.Height - barHeight - fromCenter * tan;
                double topCoverage = Math.Clamp(topEdge - (y + .5) + .5, 0, 1);
                double bottomCoverage = Math.Clamp((y + .5) - bottomEdge + .5, 0, 1);
                double coverage = Math.Max(topCoverage, bottomCoverage);
                if (coverage <= .002) continue;
                WritePixel(surface, row + x * 4, .88, .04, .08, coverage * .96);
            }
        }
        return surface;
    }

    /// <summary>
    /// Alternating paper-white and crimson rays radiating from a point just above center and fading
    /// out before the frame border, so a Screen composite adds light without washing the picture.
    /// </summary>
    private static Surface SunburstSurface(int width, int height)
    {
        var surface = new Surface(Math.Max(1, width), Math.Max(1, height));
        double centerX = surface.Width * .5, centerY = surface.Height * .46;
        double radius = Math.Sqrt((double)surface.Width * surface.Width + (double)surface.Height * surface.Height) * .5;
        const int rays = 18;
        double coreSpread = Math.Min(surface.Width, surface.Height) * .22;
        for (int y = 0; y < surface.Height; y++)
        {
            int row = y * surface.Stride;
            double dy = y + .5 - centerY;
            for (int x = 0; x < surface.Width; x++)
            {
                double dx = x + .5 - centerX;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                double radial = 1 - Math.Clamp(distance / radius, 0, 1);
                if (radial <= .002) continue;
                double wave = .5 + .5 * Math.Cos(Math.Atan2(dy, dx) * rays);
                double core = Math.Exp(-Square(distance / coreSpread)) * .5;
                double alpha = ((.16 + .5 * wave) * Math.Pow(radial, 1.4) + core) * .5;
                if (alpha <= .004) continue;
                WritePixel(surface, row + x * 4, 1.0, .12 + .82 * wave, .20 + .78 * wave, alpha);
            }
        }
        return surface;
    }

    private static double Square(double value) => value * value;

    // ------------------------------------------------------------------ PNG decoding

    /// <summary>
    /// Reads and decodes a local 8-bit PNG. The project's own decoder is the async WIC one; assembly
    /// runs synchronously, so it decodes the one format a storyboard plate ships in, and refuses
    /// anything it cannot decode exactly rather than guessing at the pixels.
    /// </summary>
    private static Surface? DecodePng(string path)
    {
        byte[] encoded;
        try
        {
            encoded = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException or System.Security.SecurityException)
        {
            return null;
        }
        return DecodePng(encoded);
    }

    private static Surface? DecodePng(ReadOnlySpan<byte> encoded)
    {
        if (!PngHeader.TryRead(encoded, out var header) || header.BitDepth != 8 || header.Interlace != 0) return null;
        if (header.ColorType is not (PngHeader.ColorTypeGray or PngHeader.ColorTypeRgb
            or PngHeader.ColorTypeGrayAlpha or PngHeader.ColorTypeRgba)) return null;
        long pixels = (long)header.Width * header.Height;
        if (pixels > MaxDecodedPlatePixels || pixels > Limits.MaxSurfacePixels) return null;
        int channels = header.ColorType switch
        {
            PngHeader.ColorTypeGray => 1,
            PngHeader.ColorTypeRgb => 3,
            PngHeader.ColorTypeGrayAlpha => 2,
            _ => 4,
        };
        int rowBytes = checked(header.Width * channels);
        long filteredBytes = ((long)rowBytes + 1) * header.Height;

        using var compressed = new MemoryStream();
        int offset = PngHeader.SignatureLength;
        bool sawData = false;
        while (offset + 12 <= encoded.Length)
        {
            uint declared = ((uint)encoded[offset] << 24) | ((uint)encoded[offset + 1] << 16)
                | ((uint)encoded[offset + 2] << 8) | encoded[offset + 3];
            if (declared > int.MaxValue) return null;
            int length = (int)declared;
            if (offset + 12 + (long)length > encoded.Length) return null;
            var type = encoded.Slice(offset + 4, 4);
            if (type.SequenceEqual("IDAT"u8))
            {
                compressed.Write(encoded.Slice(offset + 8, length));
                sawData = true;
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                break;
            }
            offset += 12 + length;
        }
        if (!sawData || compressed.Length == 0 || filteredBytes > int.MaxValue) return null;

        var filtered = new byte[filteredBytes];
        compressed.Position = 0;
        try
        {
            using var inflater = new ZLibStream(compressed, CompressionMode.Decompress);
            inflater.ReadExactly(filtered);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or EndOfStreamException)
        {
            return null;
        }

        var straight = new byte[checked(header.Width * header.Height * 4)];
        var previous = new byte[rowBytes];
        var current = new byte[rowBytes];
        for (int y = 0; y < header.Height; y++)
        {
            int start = y * (rowBytes + 1);
            filtered.AsSpan(start + 1, rowBytes).CopyTo(current);
            if (!Unfilter(current, previous, filtered[start], channels)) return null;
            int target = y * header.Width * 4;
            for (int x = 0, source = 0; x < header.Width; x++, source += channels)
            {
                int index = target + x * 4;
                switch (header.ColorType)
                {
                    case PngHeader.ColorTypeGray:
                        straight[index] = straight[index + 1] = straight[index + 2] = current[source];
                        straight[index + 3] = 255;
                        break;
                    case PngHeader.ColorTypeRgb:
                        straight[index] = current[source];
                        straight[index + 1] = current[source + 1];
                        straight[index + 2] = current[source + 2];
                        straight[index + 3] = 255;
                        break;
                    case PngHeader.ColorTypeGrayAlpha:
                        straight[index] = straight[index + 1] = straight[index + 2] = current[source];
                        straight[index + 3] = current[source + 1];
                        break;
                    default:
                        straight[index] = current[source];
                        straight[index + 1] = current[source + 1];
                        straight[index + 2] = current[source + 2];
                        straight[index + 3] = current[source + 3];
                        break;
                }
            }
            (previous, current) = (current, previous);
        }

        // Surfaces are premultiplied; the same integer rounding WIC's decode uses keeps soft plate
        // edges stable across a save and reload.
        for (int index = 0; index < straight.Length; index += 4)
        {
            int alpha = straight[index + 3];
            if (alpha == 255) continue;
            for (int channel = 0; channel < 3; channel++)
                straight[index + channel] = (byte)((straight[index + channel] * alpha + 127) / 255);
        }
        return new Surface(header.Width, header.Height, straight, header.Width * 4);
    }

    /// <summary>Reverses one PNG scanline filter in place.</summary>
    private static bool Unfilter(Span<byte> row, ReadOnlySpan<byte> previous, byte filter, int channels)
    {
        for (int x = 0; x < row.Length; x++)
        {
            int left = x >= channels ? row[x - channels] : 0;
            int up = previous[x];
            int upLeft = x >= channels ? previous[x - channels] : 0;
            switch (filter)
            {
                case 0: break;
                case 1: row[x] = (byte)(row[x] + left); break;
                case 2: row[x] = (byte)(row[x] + up); break;
                case 3: row[x] = (byte)(row[x] + ((left + up) >> 1)); break;
                case 4: row[x] = (byte)(row[x] + Paeth(left, up, upLeft)); break;
                default: return false;
            }
        }
        return true;
    }

    /// <summary>The PNG Paeth predictor: the neighbor closest to the linear estimate.</summary>
    private static int Paeth(int left, int up, int upLeft)
    {
        int estimate = left + up - upLeft;
        int leftDistance = Math.Abs(estimate - left), upDistance = Math.Abs(estimate - up), upLeftDistance = Math.Abs(estimate - upLeft);
        if (leftDistance <= upDistance && leftDistance <= upLeftDistance) return left;
        return upDistance <= upLeftDistance ? up : upLeft;
    }
}
