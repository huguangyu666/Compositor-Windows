namespace Compositor.Core;

/// <summary>
/// Four deterministic analog-damage presets for the retro shelf: the wear an old print, a CRT and a
/// worn tape leave on a shot, drawn as premultiplied overlay layers and clipped to an exact frame
/// range. Every preset is one undoable automation step and one call, so an AI director can dirty a
/// whole shot without hand-drawing anything:
/// <list type="number">
///   <item><see cref="ApplyFilmScratchesAndDust"/>: 16mm vertical emulsion scratches that wander as
///   they run down the frame, plus a field of dust, dirt and the odd hair, jittering and flickering
///   across the clip the way a print breathes through a projector.</item>
///   <item><see cref="ApplyCrtScanlines"/>: the television raster — horizontal scanlines at a chosen
///   pitch under a lens vignette, darkening the picture without tinting it.</item>
///   <item><see cref="ApplyVhsTrackingGlitch"/>: tape tracking failure — a clipped
///   <see cref="AdjustmentKind.VhsCrt"/> tears the picture sideways inside a band that rolls down the
///   frame while a sheet of snow, dropouts and chroma fringes slides across it.</item>
///   <item><see cref="ApplyFilmGateWeave"/>: gate weave — the target layer rocks a couple of pixels on
///   both axes, with a whisper of rotation and just enough cover zoom that the frame edges never open,
///   added on top of whatever position, scale and rotation animation the layer already carries.</item>
/// </list>
/// <para>
/// Every preset closes its clip strictly on <c>[startFrame, endFrame)</c>, so a frame before or after
/// the range renders byte-identically to the untouched document, and the whole preset is one history
/// step: a single undo removes the layers, their pixels and their tracks, or — for the weave — puts
/// every key the target layer did not already have back. Arguments are validated rather than repaired:
/// a NaN, an out-of-range count, a pitch or an offset, a span shorter than two frames, a target that is
/// not a pixel layer, or a canvas the pixel budget cannot afford is refused with
/// <see langword="false"/> and the document is left alone. Pixels and key values come from the
/// <c>seed</c> alone, so the same arguments always paint the same bytes on every machine and every run.
/// A document without a timeline gets one long enough to hold the clip, and a range that runs past an
/// existing timeline grows it.
/// </para>
/// </summary>
public static class AnalogFilmDamageLibrary
{
    // --- Published limits and defaults: the MCP schema and the tests read these ---

    /// <summary>Frames a clip must hold, so a preset always has a range to close.</summary>
    public const int MinimumClipFrames = 2;

    /// <summary>Smallest and largest accepted vertical scratch count.</summary>
    public const int MinScratchCount = 0, MaxScratchCount = 64;

    /// <summary>Smallest and largest accepted dust and dirt speck count.</summary>
    public const int MinDustCount = 0, MaxDustCount = 400;

    /// <summary>Smallest and largest accepted scanline pitch, in document pixels.</summary>
    public const int MinLineSpacingPx = 1, MaxLineSpacingPx = 64;

    /// <summary>Smallest and largest accepted tracking band count.</summary>
    public const int MinBandCount = 1, MaxBandCount = 12;

    /// <summary>Accepted tracking-failure strength; the low end is a mild head switch, the top a dead tape.</summary>
    public const double MinIntensity = 0.05, MaxIntensity = 1.0;

    /// <summary>Widest accepted gate offset, in document pixels: past this the frame reads as a shake.</summary>
    public const double MaxGateOffsetPx = 50;

    /// <summary>Scratches the film preset draws when none is asked for.</summary>
    public const int DefaultScratchCount = 8;

    /// <summary>Dust specks the film preset scatters when none is asked for.</summary>
    public const int DefaultDustCount = 45;

    /// <summary>Layer opacity the film preset applies when none is asked for.</summary>
    public const double DefaultScratchOpacity = 0.55;

    /// <summary>Scanline pitch the CRT preset uses when none is asked for.</summary>
    public const int DefaultLineSpacingPx = 4;

    /// <summary>Layer opacity the CRT preset uses when none is asked for.</summary>
    public const double DefaultScanlineOpacity = 0.32;

    /// <summary>Tracking bands the tape preset draws when none is asked for.</summary>
    public const int DefaultBandCount = 4;

    /// <summary>Tracking strength the tape preset uses when none is asked for.</summary>
    public const double DefaultIntensity = 0.75;

    /// <summary>Gate offset the weave preset uses when none is asked for.</summary>
    public const double DefaultGateOffsetPx = 2.5;

    /// <summary>Seed every preset uses when none is asked for; any integer is a legal seed.</summary>
    public const int DefaultSeed = 42;

    // --- Fixed tuning ---

    /// <summary>Frames per second a preset assumes when the document has no timeline yet.</summary>
    private const int DefaultFps = 24;

    /// <summary>Timeline length a preset creates when the document has no timeline yet.</summary>
    private const int DefaultDuration = 180;

    /// <summary>Most keys one animated property receives, so a long clip never floods the timeline.</summary>
    private const int MaxFlickerKeys = 48;

    /// <summary>Share of a clip the gate weave ramps its offset over at each end, so a cut never pops.</summary>
    private const double GateRampFraction = 0.25;

    /// <summary>Rotation the weave adds per pixel of requested offset: 0.05 degrees per pixel.</summary>
    private const double GateDegreesPerPixel = 0.05;

    /// <summary>Largest y shift the band sheet travels, as a fraction of the canvas height.</summary>
    private const double BandTravelFraction = 0.09;

    /// <summary>Seed mixed into the film preset's own key stream, so its wobble is not the dust pattern.</summary>
    private const uint ScratchKeySalt = 0x51ED_2701u;

    /// <summary>Seed mixed into the tape preset's own key stream.</summary>
    private const uint TapeKeySalt = 0x7F4A_7C15u;

    /// <summary>Seed mixed into the gate weave's own key stream.</summary>
    private const uint GateKeySalt = 0x2545_F491u;

    // --- Presets ---

    /// <summary>
    /// 16mm wear: near-white emulsion scratches that wander a pixel or two as they run down the frame,
    /// a field of dark dust and bright dirt, and the occasional hair. The sheet is keyed across the clip
    /// with a sub-pixel jitter on both axes and a brightness flicker, which is what separates a moving
    /// print from a static texture card.
    /// </summary>
    /// <param name="doc">Document to edit; the whole overlay lands on one undo step and inserts above
    /// every existing layer.</param>
    /// <param name="startFrame">First frame the layer is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least <see cref="MinimumClipFrames"/> frames and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="scratchCount">Vertical scratches to draw, <see cref="MinScratchCount"/> through
    /// <see cref="MaxScratchCount"/>; a fraction of them are dark pressure marks instead of bright
    /// emulsion lines.</param>
    /// <param name="dustCount">Dust, dirt and hair specks to scatter,
    /// <see cref="MinDustCount"/> through <see cref="MaxDustCount"/>. A call with no scratches and no
    /// dust is refused rather than publishing an invisible layer.</param>
    /// <param name="opacity">Layer opacity, greater than 0 through 1; it also scales the flicker, so the
    /// brightest keyed frame never exceeds it. A non-finite or out-of-range value refuses the call.</param>
    /// <param name="seed">Any integer; it alone decides where every scratch and speck lands and how the
    /// sheet flickers, so the same arguments always paint the same bytes.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/> when
    /// the range, a count, the opacity, the canvas or the pixel budget refuses it, in which case the
    /// document is unchanged.</returns>
    public static bool ApplyFilmScratchesAndDust(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        int scratchCount = DefaultScratchCount,
        int dustCount = DefaultDustCount,
        double opacity = DefaultScratchOpacity,
        int seed = DefaultSeed)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame, MinimumClipFrames)
            || scratchCount is < MinScratchCount or > MaxScratchCount
            || dustCount is < MinDustCount or > MaxDustCount
            || (long)scratchCount + dustCount == 0
            || !IsOpacity(opacity))
            return false;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        if (!FitsBudget(doc, (long)width * height)) return false;

        uint surfaceSeed = MixSeed(seed), keySeed = MixSeed(unchecked((uint)seed) ^ ScratchKeySalt);
        var surface = FilmScratchSurface(width, height, scratchCount, dustCount, surfaceSeed);
        double centerX = width * 0.5, centerY = height * 0.5;
        // A 320-wide frame wanders about a pixel; a 4K frame a touch more, so the jitter stays sub-pixel.
        double reach = Math.Clamp(Math.Min(width, height) * 0.006, 0.35, 1.6);

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(DurationOf(draft, endFrame), FpsOf(draft), LoopOf(draft));
            draft.Snapshot.Manifest.ActiveLayerId = null;
            var layer = draft.ImportImage(surface, "Analog_FilmScratchesAndDust");
            layer.Opacity = opacity;
            ok &= draft.SetAnimationClip(layer.Id, startFrame, endFrame);

            foreach (int frame in KeyFrames(startFrame, endFrame, MaxFlickerKeys))
            {
                double flicker = 0.62 + 0.38 * Noise(frame * 0.71, keySeed);
                ok &= draft.SetAnimationKeys(layer.Id, frame, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = centerX + reach * (2 * Noise(frame * 0.93, keySeed) - 1),
                    [AnimationProperty.PositionY] = centerY + reach * 0.5 * (2 * Noise(frame * 0.57, keySeed ^ 0x2Fu) - 1),
                    [AnimationProperty.Opacity] = Math.Clamp(opacity * flicker, 0, 1),
                });
            }
        }, "AnalogFilmScratchesAndDust");
        return ok && edit.Commit();
    }

    /// <summary>
    /// CRT scanlines and vignette: a dark horizontal raster at <paramref name="lineSpacingPx"/> under a
    /// radial lens falloff. The pattern is painted at full strength and the requested strength rides on
    /// the layer's own opacity, so the screen stays adjustable in the editor afterwards. Pure black, so
    /// it darkens the picture instead of tinting it.
    /// </summary>
    /// <param name="doc">Document to edit; the whole overlay lands on one undo step and inserts above
    /// every existing layer.</param>
    /// <param name="startFrame">First frame the layer is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least <see cref="MinimumClipFrames"/> frames and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="lineSpacingPx">Distance between scanline centers in document pixels,
    /// <see cref="MinLineSpacingPx"/> through <see cref="MaxLineSpacingPx"/>; a smaller pitch is a finer
    /// raster drawn for a smaller screen.</param>
    /// <param name="opacity">Layer opacity, greater than 0 through 1; 0.32 textures the shot without
    /// hiding it. A non-finite or out-of-range value refuses the call.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/> when
    /// the range, the pitch, the opacity, the canvas or the pixel budget refuses it, in which case the
    /// document is unchanged.</returns>
    public static bool ApplyCrtScanlines(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        int lineSpacingPx = DefaultLineSpacingPx,
        double opacity = DefaultScanlineOpacity)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame, MinimumClipFrames)
            || lineSpacingPx is < MinLineSpacingPx or > MaxLineSpacingPx
            || !IsOpacity(opacity))
            return false;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        if (!FitsBudget(doc, (long)width * height)) return false;

        var surface = CrtScanlineSurface(width, height, lineSpacingPx);
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(DurationOf(draft, endFrame), FpsOf(draft), LoopOf(draft));
            draft.Snapshot.Manifest.ActiveLayerId = null;
            var layer = draft.ImportImage(surface, "Analog_CrtScanlines");
            layer.Opacity = opacity;
            ok &= draft.SetAnimationClip(layer.Id, startFrame, endFrame);
        }, "AnalogCrtScanlines");
        return ok && edit.Commit();
    }

    /// <summary>
    /// VHS tape tracking failure: a clipped <see cref="AdjustmentKind.VhsCrt"/> that displaces the
    /// picture sideways inside a band rolling down the frame, with scanlines, chroma bleed and dropout
    /// snow keyed to <paramref name="intensity"/>, plus a generated sheet of tracking bars, snow and
    /// fringes that drifts vertically and pulses under it. Both layers die with the clip, so a frame
    /// outside the range keeps none of it.
    /// </summary>
    /// <param name="doc">Document to edit; the whole glitch lands on one undo step and inserts above
    /// every existing layer.</param>
    /// <param name="startFrame">First frame the layers are visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least <see cref="MinimumClipFrames"/> frames and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="bandCount">Tracking bars on the generated sheet, <see cref="MinBandCount"/> through
    /// <see cref="MaxBandCount"/>.</param>
    /// <param name="intensity">Failure strength, <see cref="MinIntensity"/> through
    /// <see cref="MaxIntensity"/>: it scales the keyed effect amount, the tear width, the bleed and the
    /// snow together. A non-finite or out-of-range value refuses the call.</param>
    /// <param name="seed">Any integer; it alone decides the bar layout, the snow and the pulse pattern, so
    /// the same arguments always paint the same bytes.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/> when
    /// the range, the count, the intensity, the canvas or the pixel budget refuses it, in which case the
    /// document is unchanged.</returns>
    public static bool ApplyVhsTrackingGlitch(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        int bandCount = DefaultBandCount,
        double intensity = DefaultIntensity,
        int seed = DefaultSeed)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame, MinimumClipFrames)
            || bandCount is < MinBandCount or > MaxBandCount
            || !double.IsFinite(intensity) || intensity is < MinIntensity or > MaxIntensity)
            return false;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        if (!FitsBudget(doc, (long)width * height)) return false;

        uint surfaceSeed = MixSeed(seed), keySeed = MixSeed(unchecked((uint)seed) ^ TapeKeySalt);
        var surface = VhsTrackingBandSurface(width, height, bandCount, intensity, surfaceSeed);
        double centerY = height * 0.5;
        double travel = Math.Max(1, height * BandTravelFraction);

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(DurationOf(draft, endFrame), FpsOf(draft), LoopOf(draft));

            // The tear layer: VhsCrt is what actually moves the picture inside a band. Its strength is
            // keyed rather than baked, so the failure pulses instead of holding one frozen amount.
            var tear = AddAdjustmentLayer(draft, AdjustmentKind.VhsCrt, "Analog_VhsTrackingTear");
            var effect = Effect(tear);
            effect.VhsCrtSettings = new VhsCrtSettings
            {
                Strength = 0,
                ScanlineStrength = Math.Clamp(0.28 + 0.34 * intensity, 0, 1),
                ColorBleed = Math.Clamp(3 + 12 * intensity, 0, 40),
                TrackingNoise = Math.Clamp(0.40 + 0.55 * intensity, 0, 1),
                Curvature = 0.04,
                NoiseStrength = Math.Clamp(0.08 + 0.30 * intensity, 0, 1),
                Seed = unchecked((uint)seed),
            };
            effect.MarkModified();
            ok &= draft.SetAnimationClip(tear.Id, startFrame, endFrame);
            foreach (int frame in KeyFrames(startFrame, endFrame, MaxFlickerKeys))
            {
                double pulse = 0.55 + 0.45 * Noise(frame * 0.83, keySeed);
                ok &= draft.SetAnimationKeys(tear.Id, frame, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.EffectAmount] = Math.Clamp(100 * intensity * pulse, 0, 100),
                });
            }

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var bands = draft.ImportImage(surface, "Analog_VhsTrackingBands");
            ok &= draft.SetAnimationClip(bands.Id, startFrame, endFrame);
            foreach (int frame in KeyFrames(startFrame, endFrame, MaxFlickerKeys))
            {
                double pulse = 0.34 + 0.66 * Noise(frame * 0.47, keySeed ^ 0x31u);
                ok &= draft.SetAnimationKeys(bands.Id, frame, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionY] = centerY + travel * (2 * Noise(frame * 0.11, keySeed ^ 0x7Fu) - 1),
                    [AnimationProperty.Opacity] = Math.Clamp(intensity * pulse, 0, 1),
                });
            }
        }, "AnalogVhsTrackingGlitch");
        return ok && edit.Commit();
    }

    /// <summary>
    /// Gate weave: the layer rocks a couple of pixels on both axes with a whisper of rotation, so the
    /// picture sits in the projector gate the way a real print does. The offset is added to whatever
    /// position, scale and rotation animation the layer already carries, ramps in and out over the clip
    /// so a cut never pops, and — when the layer covers the whole canvas — a matching fraction of cover
    /// zoom rides along so the frame edges never open onto transparency.
    /// </summary>
    /// <param name="doc">Document to edit; the whole weave lands on one undo step.</param>
    /// <param name="targetLayerId">Layer whose own pixels should move. It must exist, must not be a
    /// folder, and must not be an adjustment layer, because neither of those moves a picture.</param>
    /// <param name="startFrame">First frame the weave moves the layer on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the weave stops before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least <see cref="MinimumClipFrames"/> frames and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="maxOffsetPx">Peak offset on either axis in document pixels, greater than 0 through
    /// <see cref="MaxGateOffsetPx"/>; 2.5 reads as a worn print rather than a camera shake. A non-finite
    /// or out-of-range value refuses the call.</param>
    /// <param name="seed">Any integer; it alone decides the path the gate takes, so the same arguments
    /// always key the same motion.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/> when
    /// the range, the offset, the target or the timeline refuses it, in which case the document is
    /// unchanged.</returns>
    public static bool ApplyFilmGateWeave(
        EditorDocument doc,
        Guid targetLayerId,
        int startFrame,
        int endFrame,
        double maxOffsetPx = DefaultGateOffsetPx,
        int seed = DefaultSeed)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame, MinimumClipFrames)
            || !double.IsFinite(maxOffsetPx) || maxOffsetPx is <= 0 or > MaxGateOffsetPx)
            return false;
        if (doc.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == targetLayerId) is not { } target
            || target.IsGroupOrFalse || target.Adjustment is not null)
            return false;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        double radiansPerDegree = Math.PI / 180;
        double wobbleDegrees = maxOffsetPx * GateDegreesPerPixel;
        // How far the corners travel once the offset and the rock are added together, which is exactly
        // the cover zoom a full-frame layer needs to keep its edges outside the canvas.
        double radius = 0.5 * Math.Sqrt((double)width * width + (double)height * height);
        double pad = maxOffsetPx + wobbleDegrees * radiansPerDegree * radius;
        bool covers = target.Transform.Size.Width >= width - 0.5 && target.Transform.Size.Height >= height - 0.5;
        double coverX = covers ? 1 + 2 * pad / Math.Max(1, target.Transform.Size.Width) : 1;
        double coverY = covers ? 1 + 2 * pad / Math.Max(1, target.Transform.Size.Height) : 1;
        uint keySeed = MixSeed(unchecked((uint)seed) ^ GateKeySalt);

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(DurationOf(draft, endFrame), FpsOf(draft), LoopOf(draft));
            var layer = draft.Snapshot.Manifest.Layers.First(candidate => candidate.Id == targetLayerId);
            var timeline = draft.Snapshot.Manifest.Timeline;

            // Every pose is sampled before a single key lands: a key written on one frame would show up
            // in the next sample, and the weave has to be added to the untouched animation, not to itself.
            var keys = KeyFrames(startFrame, endFrame, MaxFlickerKeys).ToList();
            var rest = new List<int>();
            if (startFrame > 0) rest.Add(startFrame - 1);
            if (endFrame < DurationOf(draft, endFrame)) rest.Add(endFrame);
            var restPoses = rest.ToDictionary(frame => frame, frame => SamplePose(timeline, layer, frame));
            var poses = keys.ToDictionary(frame => frame, frame => SamplePose(timeline, layer, frame));

            // The frames just outside the clip hold the layer exactly where it already sat, so nothing
            // before the range and nothing after it changes by so much as a pixel.
            foreach (var (frame, pose) in restPoses)
                ok &= draft.SetAnimationKeys(layer.Id, frame, PoseKeys(pose.PositionX, pose.PositionY, pose.Rotation,
                    pose.ScaleX, pose.ScaleY));

            int span = endFrame - startFrame;
            foreach (int frame in keys)
            {
                var pose = poses[frame];
                double envelope = GateEnvelope(frame - startFrame, span);
                double x = pose.PositionX + maxOffsetPx * (2 * Noise(frame * 0.42, keySeed) - 1) * envelope;
                double y = pose.PositionY + maxOffsetPx * (2 * Noise(frame * 0.37, keySeed ^ 0x5Au) - 1) * envelope;
                double rotation = pose.Rotation + wobbleDegrees * (2 * Noise(frame * 0.23, keySeed ^ 0x2Fu) - 1) * envelope;
                ok &= draft.SetAnimationKeys(layer.Id, frame, PoseKeys(x, y, rotation,
                    pose.ScaleX * (1 + (coverX - 1) * envelope), pose.ScaleY * (1 + (coverY - 1) * envelope)));
            }
        }, "AnalogFilmGateWeave");
        return ok && edit.Commit();
    }

    // --- Argument, timeline and budget guards ---

    /// <summary>
    /// True when <c>[startFrame, endFrame)</c> is a legal animation clip holding at least
    /// <paramref name="minimumSpan"/> frames inside the project's timeline limit.
    /// </summary>
    private static bool ValidClip(int startFrame, int endFrame, int minimumSpan) =>
        startFrame >= 0 && endFrame <= ProjectTimeline.MaxFrames && endFrame >= startFrame + (long)minimumSpan;

    /// <summary>True when the value is a finite opacity a layer can actually carry.</summary>
    private static bool IsOpacity(double value) => double.IsFinite(value) && value is > 0 and <= 1;

    /// <summary>Timeline length a preset publishes: the document's own, or enough to hold the new clip.</summary>
    private static int DurationOf(EditorDocument draft, int endFrame) =>
        Math.Max(draft.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);

    /// <summary>The rate the document already runs at, or the one a new timeline starts on.</summary>
    private static int FpsOf(EditorDocument draft) => draft.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;

    /// <summary>A document without a timeline starts looping, which is what the editor does.</summary>
    private static bool LoopOf(EditorDocument draft) => draft.Snapshot.Manifest.Timeline?.Loop ?? true;

    /// <summary>Pixels the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long Pixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>
    /// True when a surface of <paramref name="surfacePixels"/> still fits the per-surface limit and the
    /// document pixel budget. Generating pixels the draft would reject afterwards is the one failure
    /// path this library must never take.
    /// </summary>
    private static bool FitsBudget(EditorDocument doc, long surfacePixels) =>
        surfacePixels <= Limits.MaxSurfacePixels && surfacePixels <= Limits.DocumentPixelBudget - Pixels(doc.Snapshot);

    /// <summary>
    /// Frames a preset writes, spread over the clip and capped at <paramref name="maximum"/> keys: the
    /// first visible frame and the last visible frame are always included, so a very long span costs a
    /// flicker every many frames instead of one per frame.
    /// </summary>
    private static IEnumerable<int> KeyFrames(int startFrame, int endFrame, int maximum)
    {
        int span = endFrame - startFrame;
        int count = Math.Min(span, maximum);
        if (count <= 1)
        {
            yield return startFrame;
            yield break;
        }
        for (int index = 0; index < count; index++)
            yield return startFrame + (int)Math.Round(index * (span - 1) / (double)(count - 1), MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Gate weave amplitude at <paramref name="offset"/> frames into a clip: near zero at both ends and 1
    /// across the middle, so the motion eases out of the untouched frame before it and back into it after.
    /// </summary>
    private static double GateEnvelope(int offset, int span)
    {
        double position = (offset + 1) / (span + 1.0);
        double edge = Math.Min(position, 1 - position);
        return SmoothStep(Math.Clamp(edge / GateRampFraction, 0, 1));
    }

    /// <summary>The five transform properties a weave writes, in the shape the key API wants.</summary>
    private static Dictionary<AnimationProperty, double> PoseKeys(
        double x, double y, double rotation, double scaleX, double scaleY) => new()
    {
        [AnimationProperty.PositionX] = x,
        [AnimationProperty.PositionY] = y,
        [AnimationProperty.Rotation] = rotation,
        [AnimationProperty.ScaleX] = scaleX,
        [AnimationProperty.ScaleY] = scaleY,
    };

    /// <summary>
    /// Where the layer's own animation puts it on a frame. It reads the keyed values directly rather than
    /// the evaluated snapshot, so a camera-shake or trail motion effect is left to run instead of being
    /// baked into the weave's keys and then applied twice.
    /// </summary>
    private static Pose SamplePose(ProjectTimeline? timeline, ProjectLayerRecord layer, int frame)
    {
        var basis = layer.Transform;
        var track = timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layer.Id);
        if (track is null) return new(basis.Center.X, basis.Center.Y, basis.Rotation, 1, 1);
        double keyFrame = track.ContentOffsetFrames is { } offset ? frame - track.InFrame + offset : frame;
        return new(
            AnimationEvaluator.Sample(track.PositionX, keyFrame, basis.Center.X),
            AnimationEvaluator.Sample(track.PositionY, keyFrame, basis.Center.Y),
            AnimationEvaluator.Sample(track.Rotation, keyFrame, basis.Rotation),
            AnimationEvaluator.Sample(track.ScaleX, keyFrame, 1),
            AnimationEvaluator.Sample(track.ScaleY, keyFrame, 1));
    }

    /// <summary>One layer's placement on one frame, in the units its keys are written in.</summary>
    private readonly record struct Pose(double PositionX, double PositionY, double Rotation, double ScaleX, double ScaleY);

    /// <summary>Adds a creative adjustment above every layer, because a tape glitch reads the whole composite.</summary>
    private static ProjectLayerRecord AddAdjustmentLayer(EditorDocument draft, AdjustmentKind kind, string name)
    {
        draft.Snapshot.Manifest.ActiveLayerId = null;
        var layer = draft.AddAdjustment(kind);
        // AddAdjustment names the layer after its kind, so disambiguate like ImportImage does.
        layer.Name = FreeName(draft.Snapshot, name);
        return layer;
    }

    /// <summary>
    /// The adjustment a freshly added adjustment layer carries. AddAdjustment always creates one; the
    /// guard only keeps the compiler honest about the nullability the record declares.
    /// </summary>
    private static LayerAdjustment Effect(ProjectLayerRecord layer) =>
        layer.Adjustment ?? throw new InvalidOperationException("An adjustment layer was created without its settings.");

    /// <summary>
    /// The name, or the first free " 2", " 3", … variant, so applying a preset twice on one range cannot
    /// leave two layers sharing a name.
    /// </summary>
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

    // --- Deterministic noise and pixel helpers ---

    /// <summary>
    /// Mixes a public seed into the state a preset's pixel or key stream starts from. Zero is remapped
    /// because xorshift32 has zero as a fixed point, which would collapse a whole pattern onto one value.
    /// </summary>
    private static uint MixSeed(int seed) => MixSeed(unchecked((uint)seed));

    /// <summary>The same mix from an already salted state, for a preset that needs several streams.</summary>
    private static uint MixSeed(uint state)
    {
        uint mixed = unchecked(state * 2_654_435_761u + 0x9E37_79B9u);
        return mixed == 0 ? 0x9E37_79B9u : mixed;
    }

    /// <summary>xorshift32, so every layout is identical on every machine and every run.</summary>
    private static double Next01(ref uint state)
    {
        state ^= state << 13; state ^= state >> 17; state ^= state << 5;
        return (state & 0xFF_FFFF) / 16_777_216.0;
    }

    /// <summary>A deterministic value in [0, 1) hashed from a lattice index and a seed.</summary>
    private static double Hash01(int index, uint seed)
    {
        uint hash = unchecked((uint)index * 0x9E37_79B1u) ^ seed;
        hash ^= hash << 13; hash ^= hash >> 17; hash ^= hash << 5;
        return (hash & 0xFF_FFFF) / 16_777_216.0;
    }

    /// <summary>Smoothed one-dimensional value noise in [0, 1].</summary>
    private static double Noise(double position, uint seed)
    {
        double cell = Math.Floor(position);
        double first = Hash01((int)cell, seed), second = Hash01((int)cell + 1, seed);
        double t = position - cell;
        return first + (second - first) * t * t * (3 - 2 * t);
    }

    /// <summary>The classic three-stop smooth ramp, clamped on both ends.</summary>
    private static double SmoothStep(double value)
    {
        double t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>The smooth ramp from <paramref name="edge0"/> to <paramref name="edge1"/>.</summary>
    private static double SmoothStep(double edge0, double edge1, double value)
    {
        if (edge1 <= edge0) return value >= edge1 ? 1 : 0;
        return SmoothStep((value - edge0) / (edge1 - edge0));
    }

    /// <summary>Writes one premultiplied pixel from a straight color and a coverage, keeping color ≤ alpha.</summary>
    private static void WritePixel(Surface surface, int index, double red, double green, double blue, double alpha)
    {
        int alphaByte = (byte)Math.Clamp(Math.Round(Math.Clamp(alpha, 0, 1) * 255), 0, 255);
        if (alphaByte == 0) return;
        surface.Pixels[index] = (byte)Math.Clamp(Math.Round(Math.Clamp(red, 0, 1) * alphaByte), 0, alphaByte);
        surface.Pixels[index + 1] = (byte)Math.Clamp(Math.Round(Math.Clamp(green, 0, 1) * alphaByte), 0, alphaByte);
        surface.Pixels[index + 2] = (byte)Math.Clamp(Math.Round(Math.Clamp(blue, 0, 1) * alphaByte), 0, alphaByte);
        surface.Pixels[index + 3] = (byte)alphaByte;
    }

    /// <summary>Source-over one premultiplied pixel, used where a speck lands on a scratch.</summary>
    private static void BlendPixel(Surface surface, int index, double red, double green, double blue, double alpha)
    {
        int sourceAlpha = (byte)Math.Clamp(Math.Round(Math.Clamp(alpha, 0, 1) * 255), 0, 255);
        if (sourceAlpha == 0) return;
        int keep = 255 - sourceAlpha;
        surface.Pixels[index] = (byte)Math.Clamp(Math.Round(Math.Clamp(red, 0, 1) * sourceAlpha) + surface.Pixels[index] * keep / 255, 0, 255);
        surface.Pixels[index + 1] = (byte)Math.Clamp(Math.Round(Math.Clamp(green, 0, 1) * sourceAlpha) + surface.Pixels[index + 1] * keep / 255, 0, 255);
        surface.Pixels[index + 2] = (byte)Math.Clamp(Math.Round(Math.Clamp(blue, 0, 1) * sourceAlpha) + surface.Pixels[index + 2] * keep / 255, 0, 255);
        surface.Pixels[index + 3] = (byte)Math.Clamp(sourceAlpha + surface.Pixels[index + 3] * keep / 255, 0, 255);
    }

    // --- Procedural surfaces (deterministic, premultiplied RGBA8) ---

    /// <summary>
    /// The 16mm wear sheet: bright emulsion scratches that wander as they run top to bottom, a minority
    /// drawn as dark pressure marks, then dark dust, bright dirt and a few fine hairs. Damage covers only
    /// a small share of the frame, so a scratch reads as an event and not as a filter.
    /// </summary>
    private static Surface FilmScratchSurface(int width, int height, int scratchCount, int dustCount, uint seed)
    {
        var surface = new Surface(width, height);
        uint state = seed;
        for (int scratch = 0; scratch < scratchCount; scratch++)
        {
            double baseX = width * Next01(ref state);
            double strength = 0.42 + 0.58 * Next01(ref state);
            bool dark = Next01(ref state) < 0.22;
            double red = dark ? 0.05 : 0.94, green = dark ? 0.05 : 0.96, blue = dark ? 0.07 : 1.0;
            int thickness = 1 + (int)(Next01(ref state) * (width >= 1600 ? 3 : 2));
            double top = height * 0.55 * Next01(ref state), bottom = height - height * 0.45 * Next01(ref state);
            double wander = 0.6 + 1.4 * Next01(ref state);
            uint wobbleSeed = unchecked(state ^ (uint)scratch * 0x9E37_79B1u);
            double length = Math.Max(1, bottom - top);
            for (int y = (int)top; y < height && y < bottom; y++)
            {
                // The line fades in and out along its run, so a scratch starts and stops instead of
                // ruling the whole frame.
                double along = SmoothStep(0, 0.06, (y - top) / length) * (1 - SmoothStep(0.94, 1, (y - top) / length));
                if (along <= 0.004) continue;
                double drift = wander * (2 * Noise(y * 0.035, wobbleSeed) - 1);
                int start = (int)Math.Round(baseX + drift);
                int row = y * surface.Stride;
                for (int offset = 0; offset < thickness; offset++)
                {
                    int x = start + offset;
                    if (x < 0 || x >= width) continue;
                    double alpha = strength * along * (offset == 0 ? 1 : 0.45);
                    BlendPixel(surface, row + x * 4, red, green, blue, alpha);
                }
            }
        }

        for (int speck = 0; speck < dustCount; speck++)
        {
            double centerX = width * Next01(ref state), centerY = height * Next01(ref state);
            bool bright = Next01(ref state) < 0.18;
            double red = bright ? 0.95 : 0.04 + 0.14 * Next01(ref state);
            double green = bright ? 0.94 : red + 0.02, blue = bright ? 0.88 : red + 0.05;
            if (Next01(ref state) < 0.3)
            {
                // A hair: a short random walk, one pixel wide the whole way.
                int steps = 3 + (int)(Next01(ref state) * 7);
                double x = centerX, y = centerY, heading = Math.Tau * Next01(ref state);
                for (int step = 0; step < steps; step++)
                {
                    heading += (Next01(ref state) - 0.5) * 1.4;
                    x += Math.Cos(heading) * 1.35; y += Math.Sin(heading) * 1.35;
                    int px = (int)Math.Round(x), py = (int)Math.Round(y);
                    if (px < 0 || px >= width || py < 0 || py >= height) continue;
                    BlendPixel(surface, py * surface.Stride + px * 4, red, green, blue, 0.5 + 0.4 * Next01(ref state));
                }
                continue;
            }
            // A speck: a soft round blot, biased small so most of the field is dust rather than dirt.
            double radius = 0.55 + 1.9 * Next01(ref state) * Next01(ref state);
            double alpha = 0.45 + 0.5 * Next01(ref state);
            int x0 = Math.Max(0, (int)Math.Floor(centerX - radius - 1)), x1 = Math.Min(width - 1, (int)Math.Ceiling(centerX + radius + 1));
            int y0 = Math.Max(0, (int)Math.Floor(centerY - radius - 1)), y1 = Math.Min(height - 1, (int)Math.Ceiling(centerY + radius + 1));
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    double dx = x + 0.5 - centerX, dy = y + 0.5 - centerY;
                    double coverage = 1 - SmoothStep(radius - 0.7, radius + 0.7, Math.Sqrt(dx * dx + dy * dy));
                    if (coverage <= 0.004) continue;
                    BlendPixel(surface, y * surface.Stride + x * 4, red, green, blue, alpha * coverage);
                }
            }
        }
        return surface;
    }

    /// <summary>
    /// The CRT raster: one dark band per <paramref name="lineSpacingPx"/> rows, anti-aliased at the
    /// edges, rolled under a radial vignette that darkens the corners. Painted at full strength as pure
    /// black, so the layer's own opacity is the strength and the picture keeps its colors.
    /// </summary>
    private static Surface CrtScanlineSurface(int width, int height, int lineSpacingPx)
    {
        var surface = new Surface(width, height);
        double spacing = Math.Max(1, lineSpacingPx);
        double thickness = Math.Clamp(spacing * 0.42, 0.55, 2.4), feather = 0.55;
        var rowInk = new double[height];
        for (int y = 0; y < height; y++)
            rowInk[y] = 1 - SmoothStep(thickness - feather, thickness + feather, (y + 0.5) % spacing);

        double halfWidth = Math.Max(0.5, width * 0.5), halfHeight = Math.Max(0.5, height * 0.5);
        var columnX = new double[width];
        for (int x = 0; x < width; x++)
        {
            double offset = (x + 0.5) / halfWidth - 1;
            columnX[x] = offset * offset;
        }
        for (int y = 0; y < height; y++)
        {
            double row = rowInk[y], ny = (y + 0.5) / halfHeight - 1, ny2 = ny * ny;
            int offset = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                // The two darkenings multiply, which is what a raster under a lens does: the corners go
                // twice as dark as a scanline in the middle of the frame.
                double ramp = Math.Clamp((columnX[x] + ny2 - 0.18) / 1.14, 0, 1);
                double falloff = 0.62 * ramp * ramp * (3 - 2 * ramp);
                double alpha = 1 - (1 - row) * (1 - falloff);
                if (alpha <= 0.004) continue;
                surface.Pixels[offset + x * 4 + 3] = (byte)Math.Clamp(Math.Round(alpha * 255), 0, 255);
            }
        }
        return surface;
    }

    /// <summary>
    /// The tape sheet: <paramref name="bandCount"/> horizontal tracking bars, each a wash of violet with
    /// dropout snow, brighter streaked rows, a hard dark edge and a chroma fringe at the bottom, the way
    /// a worn tape loses a band of the picture. Bars sit at deterministic heights, so the layer can slide
    /// under them across the clip without the pattern repeating.
    /// </summary>
    private static Surface VhsTrackingBandSurface(int width, int height, int bandCount, double intensity, uint seed)
    {
        var surface = new Surface(width, height);
        uint state = seed;
        for (int band = 0; band < bandCount; band++)
        {
            double center = height * (0.08 + 0.84 * Next01(ref state));
            double bandHeight = Math.Max(3, height * (0.015 + 0.075 * Next01(ref state)));
            double strength = intensity * (0.55 + 0.45 * Next01(ref state));
            uint bandSeed = unchecked(state ^ (uint)band * 0x85EB_CA6Bu);
            int top = (int)Math.Round(center - bandHeight * 0.5), bottom = (int)Math.Round(center + bandHeight * 0.5);
            for (int y = Math.Max(0, top); y < Math.Min(height, bottom); y++)
            {
                double depth = (y + 0.5 - center) / (bandHeight * 0.5);
                if (Math.Abs(depth) > 1.15) continue;
                double taper = 1 - SmoothStep(0.82, 1.15, Math.Abs(depth));
                if (taper <= 0.004) continue;
                // A hard dark smear on the leading edge, a bright streak a third of the way in, and a
                // cyan-to-magenta fringe at the trailing edge: the three marks a tape dropout leaves.
                bool edgeRow = y - top <= Math.Max(1, bandHeight * 0.09);
                double streak = SmoothStep(0.72, 0.92, Noise(y * 0.85, bandSeed));
                double fringe = SmoothStep(0.62, 0.98, depth);
                bool brightRow = Hash01(y, bandSeed ^ 0x51u) < 0.22;
                // Everything that only depends on the row is resolved once, not per pixel.
                double wash = 0.11 * strength * taper;
                double streakInk = 0.16 * strength * taper * streak;
                double fringeInk = 0.30 * strength * taper * fringe;
                double brightInk = brightRow ? 0.30 * strength * taper : 0;
                double edgeInk = edgeRow ? 0.42 * strength : 0;
                double snowChance = 0.05 * strength;
                int row = y * surface.Stride;
                for (int x = 0; x < width; x++)
                {
                    double alpha = wash + streakInk;
                    double red = 0.42, green = 0.20, blue = 0.55;
                    if (fringeInk > 0)
                    {
                        alpha += fringeInk;
                        red += (0.35 - red) * fringe;
                        green += (0.78 - green) * fringe;
                        blue += (0.92 - blue) * fringe;
                    }
                    if (brightRow)
                    {
                        alpha += brightInk;
                        red += (0.94 - red) * 0.55; green += (0.94 - green) * 0.55; blue += (0.98 - blue) * 0.55;
                    }
                    if (edgeRow)
                    {
                        alpha = Math.Max(alpha, edgeInk);
                        red = 0.05; green = 0.04; blue = 0.08;
                    }
                    // Dropout snow: single bright pixels over the whole bar, which is what a head clog
                    // looks like at full frame.
                    if (Hash01(x * 31 + y * 977, bandSeed) < snowChance)
                    {
                        alpha = Math.Max(alpha, 0.65 * strength);
                        red = 0.96; green = 0.97; blue = 0.99;
                    }
                    if (alpha <= 0.004) continue;
                    BlendPixel(surface, row + x * 4, red, green, blue, alpha);
                }
            }
        }
        return surface;
    }
}
