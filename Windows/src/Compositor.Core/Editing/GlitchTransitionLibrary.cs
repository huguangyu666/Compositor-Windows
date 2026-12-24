namespace Compositor.Core;

/// <summary>
/// Wave 2 of the high-energy AMV / MV transition shelf: five deterministic, AE-grade glitch cuts
/// that an AI director can drop on a beat in one call. Every transition is anchored on a cut frame
/// and straddles it, so the picture tears, flashes or wipes through the edit instead of before or
/// after it:
/// <list type="number">
///   <item><see cref="ApplyRgbChromaticSplit"/>: the red and cyan channels tear apart on the cut and
///   snap back the other way, with broken slices of colored fringe riding the break.</item>
///   <item><see cref="ApplyWhipZoomFlash"/>: a radial whip push plus one short accent-colored flash
///   frame, deliberately kept below a full-screen white wash.</item>
///   <item><see cref="ApplyInkSplatterWipe"/>: a crimson or black ink curtain with a ragged splatter
///   front sweeps across the cut, echoing the original MV's red-paint screen wipe (<c>S20</c>).</item>
///   <item><see cref="ApplyFilmBurnLeak"/>: warm orange and scarlet 35mm film burn with a light leak
///   and emulsion scratches burning through the cut.</item>
///   <item><see cref="ApplyHalftoneDissolve"/>: a comic halftone dot wave dissolves the old shot into
///   the new one.</item>
/// </list>
/// <para>
/// Every transition lands on exactly one undo step, clips every layer it adds strictly inside
/// <c>[cutFrame - durationFrames / 2, + durationFrames)</c>, keys the effect to nothing on the first
/// and last visible frame, and rebuilds every generated pixel from fixed seeds — the same arguments
/// always produce the same bytes. Nothing bleeds onto a neighboring frame. Arguments are rejected
/// with <see langword="false"/> instead of clamping when the cut or the span is outside the timeline,
/// when a numeric parameter is NaN, infinite or out of range, and when the canvas or the document
/// pixel budget cannot hold the generated layers; a rejected call leaves the document untouched.
/// </para>
/// </summary>
public static class GlitchTransitionLibrary
{
    private const int FallbackFramesPerSecond = 30;
    private const int FallbackDurationFrames = 120;

    /// <summary>Shortest span a transition can be keyed over and still read as a transition.</summary>
    private const int MinSpan = 3;

    /// <summary>Longest span, so a careless duration cannot flood the timeline with keys.</summary>
    private const int MaxSpan = 240;

    /// <summary>Slab width of the ink curtain, in canvas widths: wider than the frame so it can cover it fully.</summary>
    private const double CurtainSlabScale = 1.35;

    /// <summary>How much of the ink slab's width the ink body fills before its ragged splatter front.</summary>
    private const double CurtainInkExtent = .90;

    /// <summary>Deterministic seeds keep a preset's tear, streak, splatter and burn pattern stable across renders and saves.</summary>
    private const uint SplitSeed = 0x51BA_7C13u;
    private const uint ZoomSeed = 0x2F0C_D5A1u;
    private const uint InkSeed = 0x5A17_7E09u;
    private const uint BurnSeed = 0x0B41_9E27u;

    /// <summary>
    /// RGB chromatic split: two clipped <see cref="AdjustmentKind.ChromaticAberration"/> passes tear
    /// the red/cyan channels in opposite directions across <paramref name="cutFrame"/>, the second
    /// one firing after the cut so the frame settles with a rebound instead of a fade. A clipped
    /// layer of broken colored slices rides the same envelope and jitters sideways, so the break
    /// stays readable even over a flat or blown-out shot.
    /// </summary>
    /// <param name="doc">Document to edit; the whole transition lands on one undo step.</param>
    /// <param name="cutFrame">Frame the edit happens on. The clip straddles it, so it must be 0 or
    /// later and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="durationFrames">Total frames the transition is visible on; must be 3–240, and
    /// the call is refused otherwise. Half the span leads into the cut and the rest settles out of it.</param>
    /// <param name="maxShiftPx">Peak red/cyan channel displacement in document pixels; must be a
    /// finite value from 0 to 100, the range the chromatic pass itself accepts.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/>
    /// when the cut, the span, <paramref name="maxShiftPx"/> or the pixel budget rejects it, in which
    /// case the document is unchanged.</returns>
    public static bool ApplyRgbChromaticSplit(EditorDocument doc, int cutFrame, int durationFrames = 8, double maxShiftPx = 28)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!double.IsFinite(maxShiftPx) || maxShiftPx is < 0 or > 100) return false;
        if (!Plan(doc, cutFrame, durationFrames, out var window) || !FitsBudget(doc, 1)) return false;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        double shift = maxShiftPx;

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(window.Duration, window.Fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

            var tear = AddAdjustmentLayer(draft, AdjustmentKind.ChromaticAberration, "AMV_RgbSplitTear");
            var tearEffect = Effect(tear);
            tearEffect.ChromaticAberrationSettings = new ChromaticAberrationSettings { Amount = 0, Angle = 0 };
            tearEffect.MarkModified();
            ok &= KeyAmount(draft, tear.Id, window, frame => frame <= window.Peak
                ? shift * Rise(window, frame)
                : shift * .85 * Square(Fall(window, frame)));

            // Firing the opposite angle only after the cut is what makes the split read as a rebound.
            var rebound = AddAdjustmentLayer(draft, AdjustmentKind.ChromaticAberration, "AMV_RgbSplitRebound");
            var reboundEffect = Effect(rebound);
            reboundEffect.ChromaticAberrationSettings = new ChromaticAberrationSettings { Amount = 0, Angle = 180 };
            reboundEffect.MarkModified();
            ok &= KeyAmount(draft, rebound.Id, window, frame => frame <= window.Peak
                ? 0
                : shift * .62 * Math.Pow(Fall(window, frame), 1.7));

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var fringe = draft.ImportImage(RgbSplitTearSurface(width, height, shift), "AMV_RgbSplitFringe");
            ok &= draft.SetAnimationClip(fringe.Id, window.First, window.End);
            double centerX = fringe.Transform.Center.X;
            for (int frame = window.First; frame < window.End && ok; frame++)
            {
                double envelope = Envelope(window, frame);
                ok &= draft.SetAnimationKeys(fringe.Id, frame, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = centerX + shift * .55 * envelope * Math.Cos((frame - window.Peak) * 1.7),
                    [AnimationProperty.Opacity] = .95 * envelope,
                });
            }
        }, "GlitchRgbChromaticSplit");
        return ok && edit.Commit();
    }

    /// <summary>
    /// Whip zoom flash: a clipped <see cref="AdjustmentKind.RadialZoomBlur"/> pushes the frame
    /// outward through <paramref name="cutFrame"/>, one clipped <see cref="AdjustmentKind.CrossFlash"/>
    /// throws a single accent-colored flash frame over the seam, and a clipped layer of radial speed
    /// streaks expands with them. The flash is a tight glint with a low wash, never a dead-white
    /// screen that hides the incoming shot.
    /// </summary>
    /// <param name="doc">Document to edit; the whole transition lands on one undo step.</param>
    /// <param name="cutFrame">Frame the edit happens on; the clip straddles it, so it must be 0 or
    /// later and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="durationFrames">Total frames the transition is visible on; must be 3–240, and the
    /// call is refused otherwise.</param>
    /// <param name="accentColor">sRGB accent for the flash and the streaks, each channel from 0 to 1.
    /// <see langword="null"/> uses a hot amber that still shows over a white frame; a non-finite or
    /// out-of-range channel rejects the call.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/>
    /// when the cut, the span, <paramref name="accentColor"/> or the pixel budget rejects it, in which
    /// case the document is unchanged.</returns>
    public static bool ApplyWhipZoomFlash(EditorDocument doc, int cutFrame, int durationFrames = 10,
        AdjustmentColor? accentColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (accentColor is { IsValid: false }) return false;
        if (!Plan(doc, cutFrame, durationFrames, out var window) || !FitsBudget(doc, 1)) return false;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        var accent = accentColor ?? new AdjustmentColor(1, .76, .32);

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(window.Duration, window.Fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

            var zoom = AddAdjustmentLayer(draft, AdjustmentKind.RadialZoomBlur, "AMV_WhipZoomBlur");
            var zoomEffect = Effect(zoom);
            zoomEffect.RadialZoomBlurSettings = new RadialZoomBlurSettings
            {
                Strength = 0, CenterX = .5, CenterY = .5, InnerRadius = .18, ChromaticShift = .28, Samples = 14,
            };
            zoomEffect.MarkModified();
            ok &= KeyAmount(draft, zoom.Id, window, frame => 94 * Envelope(window, frame));

            // Cubed so the flash lives on the cut and its shoulders, not across the whole clip.
            var flash = AddAdjustmentLayer(draft, AdjustmentKind.CrossFlash, "AMV_WhipZoomFlash");
            var flashEffect = Effect(flash);
            flashEffect.CrossFlashSettings = new CrossFlashSettings
            {
                Strength = 0,
                CenterX = .5,
                CenterY = .5,
                Radius = Math.Clamp(Math.Max(width, height) * .34, 160, 1600),
                AngleDeg = -14,
                Rays = 4,
                Wash = .10,
                Color = accent,
            };
            flashEffect.MarkModified();
            ok &= KeyAmount(draft, flash.Id, window, frame => 50 * Math.Pow(Envelope(window, frame), 3));

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var streaks = draft.ImportImage(WhipZoomStreakSurface(width, height, accent), "AMV_WhipZoomStreaks");
            ok &= draft.SetAnimationClip(streaks.Id, window.First, window.End);
            for (int frame = window.First; frame < window.End && ok; frame++)
            {
                double scale = .86 + .48 * Progress(window, frame);
                ok &= draft.SetAnimationKeys(streaks.Id, frame, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = scale,
                    [AnimationProperty.ScaleY] = scale,
                    [AnimationProperty.Opacity] = .92 * Envelope(window, frame),
                });
            }
        }, "GlitchWhipZoomFlash");
        return ok && edit.Commit();
    }

    /// <summary>
    /// Ink splatter wipe: a clipped ink curtain — crimson paint or comic black ink — sweeps across the
    /// frame with a ragged splatter front and thrown droplets, fully covering the canvas on
    /// <paramref name="cutFrame"/> before it exits the other side, while a clipped
    /// <see cref="AdjustmentKind.RadialErupt"/> splashes the same color out of frame center. This is
    /// the library's echo of the original MV's red-paint screen wipe (<c>S20</c>).
    /// </summary>
    /// <param name="doc">Document to edit; the whole transition lands on one undo step.</param>
    /// <param name="cutFrame">Frame the edit happens on; the clip straddles it, so it must be 0 or
    /// later and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="durationFrames">Total frames the transition is visible on; must be 3–240, and the
    /// call is refused otherwise.</param>
    /// <param name="isCrimson">True wipes with crimson paint, matching the reference MV; false uses
    /// near-black comic ink.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/>
    /// when the cut, the span, the canvas or the pixel budget rejects it, in which case the document
    /// is unchanged.</returns>
    public static bool ApplyInkSplatterWipe(EditorDocument doc, int cutFrame, int durationFrames = 12, bool isCrimson = true)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!Plan(doc, cutFrame, durationFrames, out var window)) return false;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        // The slab is wider than the canvas, which is what lets the wipe hold full coverage across a
        // few frames instead of touching it on a single instant.
        int slabWidth = (int)Math.Min(Limits.MaxSide, Math.Max(width, Math.Round(width * CurtainSlabScale)));
        if ((long)slabWidth * height > Limits.MaxSurfacePixels) return false;
        if (!FitsBudget(doc, 1, (long)slabWidth * height - (long)width * height)) return false;

        // Center positions of the slab: clear of the frame, covering it, and past its far edge.
        double coverCenter = Math.Min(slabWidth * .5, width - CurtainInkExtent * slabWidth + slabWidth * .5);
        double enterCenter = coverCenter - CurtainInkExtent * slabWidth;
        double exitCenter = width + slabWidth * .5;

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(window.Duration, window.Fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

            var burst = AddAdjustmentLayer(draft, AdjustmentKind.RadialErupt, "AMV_InkSplatterBurst");
            var burstEffect = Effect(burst);
            burstEffect.RadialEruptSettings = new RadialEruptSettings
            {
                Progress = 0,
                CenterX = .5,
                CenterY = .52,
                Jaggedness = .17,
                Spokes = 11,
                Feather = 9,
                StepCount = 3,
                TintColor = isCrimson ? new AdjustmentColor(.92, .04, .09) : new AdjustmentColor(.05, .04, .07),
                Seed = InkSeed,
            };
            burstEffect.MarkModified();
            ok &= KeyAmount(draft, burst.Id, window, frame => 82 * Envelope(window, frame));

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var curtain = draft.ImportImage(InkSplatterSurface(slabWidth, height, isCrimson), "AMV_InkSplatterCurtain");
            ok &= draft.SetAnimationClip(curtain.Id, window.First, window.End);
            for (int frame = window.First; frame < window.End && ok; frame++)
            {
                double travel = frame <= window.Peak
                    ? enterCenter + (coverCenter - enterCenter) * Rise(window, frame)
                    : coverCenter + (exitCenter - coverCenter) * Settle(window, frame);
                ok &= draft.SetAnimationKeys(curtain.Id, frame,
                    new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = travel });
            }
        }, "GlitchInkSplatterWipe");
        return ok && edit.Commit();
    }

    /// <summary>
    /// Film burn leak: a clipped <see cref="AdjustmentKind.FilmBurn"/> burns warm orange and scarlet
    /// through the frame around <paramref name="cutFrame"/> while a clipped layer of diagonal light
    /// leaks, a hot corner core and emulsion scratches drifts and swells underneath it. The burn
    /// holds its spatial front while the strength rides the cut, so the cut is hidden by heat rather
    /// than by a flat color card.
    /// </summary>
    /// <param name="doc">Document to edit; the whole transition lands on one undo step.</param>
    /// <param name="cutFrame">Frame the edit happens on; the clip straddles it, so it must be 0 or
    /// later and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="durationFrames">Total frames the transition is visible on; must be 3–240, and the
    /// call is refused otherwise.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/>
    /// when the cut, the span, the canvas or the pixel budget rejects it, in which case the document
    /// is unchanged.</returns>
    public static bool ApplyFilmBurnLeak(EditorDocument doc, int cutFrame, int durationFrames = 14)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!Plan(doc, cutFrame, durationFrames, out var window) || !FitsBudget(doc, 1)) return false;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(window.Duration, window.Fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

            var burn = AddAdjustmentLayer(draft, AdjustmentKind.FilmBurn, "AMV_FilmBurn");
            var burnEffect = Effect(burn);
            burnEffect.FilmBurnSettings = new FilmBurnSettings
            {
                Strength = 0,
                Progress = 58,
                ColorA = new AdjustmentColor(.98, .09, .08),
                ColorB = new AdjustmentColor(1, .70, .22),
                Seed = BurnSeed,
            };
            burnEffect.MarkModified();
            ok &= KeyAmount(draft, burn.Id, window, frame => 92 * Envelope(window, frame));

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var leak = draft.ImportImage(FilmBurnLeakSurface(width, height), "AMV_FilmBurnLeak");
            ok &= draft.SetAnimationClip(leak.Id, window.First, window.End);
            double centerX = leak.Transform.Center.X, centerY = leak.Transform.Center.Y;
            for (int frame = window.First; frame < window.End && ok; frame++)
            {
                double envelope = Envelope(window, frame);
                double scale = 1 + .16 * envelope;
                ok &= draft.SetAnimationKeys(leak.Id, frame, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = centerX - width * .05 * envelope,
                    [AnimationProperty.PositionY] = centerY + height * .04 * envelope,
                    [AnimationProperty.ScaleX] = scale,
                    [AnimationProperty.ScaleY] = scale,
                    [AnimationProperty.Opacity] = .94 * envelope,
                });
            }
        }, "GlitchFilmBurnLeak");
        return ok && edit.Commit();
    }

    /// <summary>
    /// Halftone dissolve: a clipped <see cref="AdjustmentKind.Halftone"/> turns the frame into a comic
    /// dot screen that peaks on <paramref name="cutFrame"/> and lifts again, while a clipped layer of
    /// oversized dots with a crimson crest sweeps down the frame as the dissolve wave. The dot size
    /// follows the canvas so the screen reads the same at 64x64 and at 1080x1920.
    /// </summary>
    /// <param name="doc">Document to edit; the whole transition lands on one undo step.</param>
    /// <param name="cutFrame">Frame the edit happens on; the clip straddles it, so it must be 0 or
    /// later and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="durationFrames">Total frames the transition is visible on; must be 3–240, and the
    /// call is refused otherwise.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/>
    /// when the cut, the span, the canvas or the pixel budget rejects it, in which case the document
    /// is unchanged.</returns>
    public static bool ApplyHalftoneDissolve(EditorDocument doc, int cutFrame, int durationFrames = 10)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!Plan(doc, cutFrame, durationFrames, out var window) || !FitsBudget(doc, 1)) return false;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(window.Duration, window.Fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

            var screen = AddAdjustmentLayer(draft, AdjustmentKind.Halftone, "AMV_HalftoneDissolve");
            var screenEffect = Effect(screen);
            screenEffect.HalftoneSettings = new HalftoneSettings
            {
                Strength = 0,
                Mode = 0,
                DotSize = Math.Clamp(Math.Min(width, height) * .055, 3, 26),
                AngleDeg = 42,
                Contrast = 1.35,
                InkColor = new AdjustmentColor(.07, .06, .10),
                PaperColor = new AdjustmentColor(.97, .95, .91),
            };
            screenEffect.MarkModified();
            ok &= KeyAmount(draft, screen.Id, window, frame => 100 * Envelope(window, frame));

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var wave = draft.ImportImage(HalftoneWaveSurface(width, height), "AMV_HalftoneWave");
            ok &= draft.SetAnimationClip(wave.Id, window.First, window.End);
            double centerY = wave.Transform.Center.Y;
            for (int frame = window.First; frame < window.End && ok; frame++)
            {
                double envelope = Envelope(window, frame);
                double travel = centerY + height * .55 * (Progress(window, frame) * 2 - 1);
                double scale = 1 + .12 * envelope;
                ok &= draft.SetAnimationKeys(wave.Id, frame, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionY] = travel,
                    [AnimationProperty.ScaleX] = scale,
                    [AnimationProperty.ScaleY] = scale,
                    [AnimationProperty.Opacity] = .92 * envelope,
                });
            }
        }, "GlitchHalftoneDissolve");
        return ok && edit.Commit();
    }

    // --- Argument, window and budget guards ---

    /// <summary>
    /// The clip a transition covers: <see cref="Window.First"/>–<see cref="Window.Peak"/> leads into the
    /// cut and <see cref="Window.Peak"/>–<see cref="Window.End"/> settles out of it.
    /// </summary>
    private readonly record struct Window(int Fps, int Duration, int First, int Peak, int End)
    {
        /// <summary>Frames the clip is visible on; the plan refuses anything shorter than 3.</summary>
        public int Span => End - First;

        /// <summary>Index of the last visible frame, floored at 1 so no envelope denominator divides by zero.</summary>
        public int Last => Math.Max(1, Span - 1);

        /// <summary>Where the cut sits inside the clip: 0 on the first frame, 1 on the last.</summary>
        public double Cut => Math.Clamp((Peak - First) / (double)Last, 0, 1);
    }

    /// <summary>
    /// Works out a legal clip around a cut, or refuses the call. The span always straddles the cut,
    /// stays inside the timeline, and keeps at least <see cref="MinSpan"/> frames even when the cut
    /// sits near the end of the timeline. The returned duration only ever grows the timeline.
    /// </summary>
    private static bool Plan(EditorDocument doc, int cutFrame, int durationFrames, out Window window)
    {
        window = default;
        if (cutFrame < 0 || cutFrame >= ProjectTimeline.MaxFrames) return false;
        if (durationFrames is < MinSpan or > MaxSpan) return false;
        int first = Math.Max(0, cutFrame - durationFrames / 2);
        int end = Math.Min(ProjectTimeline.MaxFrames, first + durationFrames);
        if (end - first < MinSpan) return false;
        int peak = Math.Clamp(cutFrame, first, end - 1);
        var timeline = doc.Snapshot.Manifest.Timeline;
        int fps = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        int duration = Math.Max(timeline?.DurationFrames ?? FallbackDurationFrames, end);
        window = new Window(fps, duration, first, peak, end);
        return true;
    }

    /// <summary>Linear position of a frame inside the clip: 0 on the first visible frame, 1 on the last.</summary>
    private static double Progress(Window window, int frame) =>
        Math.Clamp((frame - window.First) / (double)window.Last, 0, 1);

    /// <summary>0 on both ends of the clip and 1 exactly on the cut — the shape every transition rides.</summary>
    private static double Envelope(Window window, int frame) => CutEnvelope(window.Cut, Progress(window, frame));

    private static double CutEnvelope(double cut, double position) => position <= cut
        ? (cut <= 0 ? 1 : position / cut)
        : (cut >= 1 ? 1 : (1 - position) / (1 - cut));

    /// <summary>Ease toward the cut: what has to be at full strength exactly on the edit.</summary>
    private static double Rise(Window window, int frame) =>
        EaseOutCubic(window.Peak <= window.First ? 1 : (frame - window.First) / (double)(window.Peak - window.First));

    /// <summary>Ease out of the cut: 1 on the cut frame and 0 on the last visible frame.</summary>
    private static double Fall(Window window, int frame) => window.End - 1 <= window.Peak
        ? 0
        : 1 - Math.Clamp((frame - window.Peak) / (double)(window.End - 1 - window.Peak), 0, 1);

    /// <summary>Progress of the settle half of the clip: 0 on the cut frame and 1 on the last visible frame.</summary>
    private static double Settle(Window window, int frame) => 1 - Fall(window, frame);

    private static double EaseOutCubic(double t)
    {
        double clamped = Math.Clamp(t, 0, 1), inverse = 1 - clamped;
        return 1 - inverse * inverse * inverse;
    }

    private static double Square(double value) => value * value;

    /// <summary>Adds a creative adjustment above every layer, because a transition reads the whole composite.</summary>
    private static ProjectLayerRecord AddAdjustmentLayer(EditorDocument draft, AdjustmentKind kind, string name)
    {
        draft.Snapshot.Manifest.ActiveLayerId = null;
        var layer = draft.AddAdjustment(kind);
        // AddAdjustment names the layer after its kind, so disambiguate like ImportImage does.
        layer.Name = FreeName(draft.Snapshot, name);
        return layer;
    }

    /// <summary>
    /// The adjustment a freshly added adjustment layer carries. AddAdjustment always creates one;
    /// the guard only keeps the compiler honest about the nullability the record declares.
    /// </summary>
    private static LayerAdjustment Effect(ProjectLayerRecord layer) =>
        layer.Adjustment ?? throw new InvalidOperationException("An adjustment layer was created without its settings.");

    /// <summary>
    /// Clips one layer to the transition window and keys the effect amount on every visible frame.
    /// Keying the whole window, with zero on both ends, is what keeps a transition from leaving any
    /// residue on a neighboring frame.
    /// </summary>
    private static bool KeyAmount(EditorDocument draft, Guid layerId, Window window, Func<int, double> amountAt)
    {
        bool ok = draft.SetAnimationClip(layerId, window.First, window.End);
        for (int frame = window.First; frame < window.End && ok; frame++)
            ok &= draft.SetAnimationKeys(layerId, frame,
                new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = Math.Clamp(amountAt(frame), 0, 100) });
        return ok;
    }

    /// <summary>Pixels the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long Pixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>
    /// True when <paramref name="canvasSurfaces"/> canvas-sized layers plus <paramref name="extraPixels"/>
    /// still fit the per-surface limit and the document pixel budget. Generating pixels the draft
    /// would reject afterwards is the one failure path this library must never take.
    /// </summary>
    private static bool FitsBudget(EditorDocument doc, int canvasSurfaces, long extraPixels = 0)
    {
        long canvas = (long)Math.Max(1, doc.Snapshot.Manifest.Width) * Math.Max(1, doc.Snapshot.Manifest.Height);
        if (canvas > Limits.MaxSurfacePixels) return false;
        return canvas * canvasSurfaces + extraPixels <= Limits.DocumentPixelBudget - Pixels(doc.Snapshot);
    }

    /// <summary>
    /// The name, or the first free " 2", " 3", … variant, so applying a transition twice on one range
    /// cannot leave two layers sharing a name.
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

    // --- Procedural surface generators (deterministic, premultiplied RGBA8) ---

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

    /// <summary>Source-over one premultiplied pixel, used where a splatter droplet lands on the ink body.</summary>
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

    /// <summary>xorshift32, so every jitter sequence is identical on every machine and every run.</summary>
    private static uint Next(ref uint state)
    {
        state ^= state << 13; state ^= state >> 17; state ^= state << 5;
        return state;
    }

    /// <summary>A deterministic value in [0, 1) hashed from an index and a seed.</summary>
    private static double Hash01(int index, uint seed)
    {
        uint hash = unchecked((uint)index * 0x9E37_79B1u) ^ seed;
        hash ^= hash << 13; hash ^= hash >> 17; hash ^= hash << 5;
        return (hash & 0xFF_FFFF) / 16_777_216.0;
    }

    private static double SmoothStep(double edge0, double edge1, double value)
    {
        if (edge1 <= edge0) return value >= edge1 ? 1 : 0;
        double t = Math.Clamp((value - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Smoothed one-dimensional value noise in [0, 1].</summary>
    private static double Noise(double position, uint seed)
    {
        double cell = Math.Floor(position);
        double first = Hash01((int)cell, seed), second = Hash01((int)cell + 1, seed);
        double t = position - cell;
        return first + (second - first) * t * t * (3 - 2 * t);
    }

    /// <summary>
    /// Broken horizontal slices of red/cyan fringe: each slice owns one seam, glows along it and
    /// smears sideways up to the channel shift. Three eighths of the slices stay clear so the tear
    /// reads as a broken signal rather than a wash.
    /// </summary>
    private static Surface RgbSplitTearSurface(int width, int height, double maxShiftPx)
    {
        var surface = new Surface(width, height);
        int sliceHeight = Math.Clamp(height / 26, 3, 14);
        double seamSpread = Math.Max(2, width * .032);
        // The smear follows the shift but never spans a small canvas, which would read as a wash.
        double reach = Math.Clamp(maxShiftPx * 1.15, 3, Math.Max(3, width * .28));
        for (int y = 0; y < height; y++)
        {
            int slice = y / sliceHeight;
            if (Hash01(slice, SplitSeed) < .375) continue;
            double band = 1 - Math.Abs(y - slice * sliceHeight - (sliceHeight - 1) * .5) / Math.Max(1, (sliceHeight - 1) * .5);
            double seam = width * (.12 + .76 * Hash01(slice * 31 + 7, SplitSeed));
            bool redLeads = Hash01(slice * 17 + 3, SplitSeed ^ 0x51u) < .5;
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                double distance = x + .5 - seam;
                double glow = Math.Exp(-Math.Abs(distance) / seamSpread);
                double smear = Square(Math.Clamp(1 - Math.Abs(distance) / reach, 0, 1));
                double alpha = .50 * band * Math.Max(glow, smear * .5);
                if (alpha <= .004) continue;
                bool red = distance < 0 == redLeads;
                WritePixel(surface, row + x * 4, red ? 1 : .10, red ? .10 : .86, red ? .20 : .96, alpha);
            }
        }
        return surface;
    }

    /// <summary>
    /// Radial speed streaks: thin lanes that bloom out of frame center and fade before the edge, so
    /// the picture stays readable between them and the layer can scale up across the cut without
    /// showing a hard border.
    /// </summary>
    private static Surface WhipZoomStreakSurface(int width, int height, AdjustmentColor accent)
    {
        var surface = new Surface(width, height);
        double centerX = width * .5, centerY = height * .5;
        double maxRadius = Math.Sqrt(centerX * centerX + centerY * centerY);
        // Lane count follows the frame so a 64x64 shot still gets lines instead of angular noise.
        int lanes = Math.Clamp(Math.Max(width, height) / 5, 24, 80);
        var laneAlpha = new double[lanes];
        var laneTint = new double[lanes];
        for (int lane = 0; lane < lanes; lane++)
        {
            double seed = Hash01(lane * 13 + 1, ZoomSeed);
            laneAlpha[lane] = seed < .55 ? 0 : .22 + .78 * seed;
            laneTint[lane] = Hash01(lane * 29 + 5, ZoomSeed ^ 0x2Fu);
        }

        for (int y = 0; y < height; y++)
        {
            double deltaY = y + .5 - centerY;
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                double deltaX = x + .5 - centerX;
                double radius = Math.Sqrt(deltaX * deltaX + deltaY * deltaY) / maxRadius;
                // A lane is a wedge; only its middle fifth renders, which keeps each streak a line
                // instead of letting neighboring wedges fuse into a fan.
                double lanePosition = (Math.Atan2(deltaY, deltaX) + Math.PI) / (2 * Math.PI) * lanes;
                int lane = Math.Clamp((int)lanePosition, 0, lanes - 1);
                if (laneAlpha[lane] <= 0) continue;
                double within = lanePosition - Math.Floor(lanePosition);
                double line = Math.Exp(-Square((within - .5) / .16));
                if (line <= .02) continue;
                double outward = SmoothStep(.02, .40, radius) * (1 - SmoothStep(.74, 1.02, radius));
                if (outward <= .004) continue;
                double core = Math.Exp(-radius * radius * 5.5) * .45;
                double alpha = Math.Min(1, .62 * laneAlpha[lane] * outward * line + core * laneAlpha[lane] * .22);
                // Partly white-hot near the center of each lane, mostly the requested accent further out.
                double mix = Math.Min(1, .40 + laneTint[lane] * .55);
                WritePixel(surface, row + x * 4,
                    accent.Red * (1 - mix) + mix, accent.Green * (1 - mix) + mix, accent.Blue * (1 - mix) + mix, alpha);
            }
        }
        return surface;
    }

    /// <summary>
    /// The ink curtain: an opaque body whose right edge is a ragged splatter front built from two
    /// noise octaves, with thrown droplets landing ahead of it. The slab is deliberately wider than
    /// the canvas so the sweep can hold full coverage while it crosses the cut.
    /// </summary>
    private static Surface InkSplatterSurface(int width, int height, bool isCrimson)
    {
        var surface = new Surface(width, height);
        double bodyRed = isCrimson ? .70 : .05, bodyGreen = isCrimson ? .03 : .04, bodyBlue = isCrimson ? .08 : .09;
        double rimRed = isCrimson ? 1 : .30, rimGreen = isCrimson ? .28 : .30, rimBlue = isCrimson ? .34 : .38;
        double feather = Math.Max(1.5, width * .012);

        var front = new double[height];
        for (int y = 0; y < height; y++)
        {
            double position = y / (double)Math.Max(1, height);
            double wobble = (Noise(position * 7.5, InkSeed) - .5) * width * .13
                          + (Noise(position * 21, InkSeed ^ 0x9E37u) - .5) * width * .045;
            front[y] = width * CurtainInkExtent + wobble;
        }

        for (int y = 0; y < height; y++)
        {
            double edge = front[y];
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                double coverage = Math.Clamp((edge - (x + .5)) / feather + .5, 0, 1);
                if (coverage <= .004) continue;
                // A brighter rim catches the front so the wipe reads as wet paint, not a flat card,
                // and a slow blotch pass keeps a fully covered frame from going perfectly uniform.
                double rim = Math.Exp(-Math.Abs(x + .5 - edge) / (feather * 3.4));
                double blotch = Math.Clamp((.84 + .30 * Noise((x + y * .35) * .035, InkSeed ^ 0x51u))
                    * (.94 + .12 * Hash01(x * 31 + y * 131, InkSeed)), .55, 1.12);
                WritePixel(surface, row + x * 4,
                    (bodyRed + (rimRed - bodyRed) * rim) * blotch,
                    (bodyGreen + (rimGreen - bodyGreen) * rim) * blotch,
                    (bodyBlue + (rimBlue - bodyBlue) * rim) * blotch, coverage);
            }
        }

        uint state = InkSeed;
        int droplets = Math.Clamp(width * height / 9000, 18, 180);
        for (int droplet = 0; droplet < droplets; droplet++)
        {
            int y = (int)(Next(ref state) % (uint)height);
            double lead = width * (.015 + .10 * (Next(ref state) % 1000) / 1000.0);
            double centerX = Math.Min(width - 1, front[y] + lead);
            double centerY = y;
            double radius = Math.Max(1.5, Math.Min(width, height) * (.004 + .020 * (Next(ref state) % 1000) / 1000.0));
            int x0 = Math.Max(0, (int)Math.Floor(centerX - radius)), x1 = Math.Min(width - 1, (int)Math.Ceiling(centerX + radius));
            int y0 = Math.Max(0, (int)Math.Floor(centerY - radius)), y1 = Math.Min(height - 1, (int)Math.Ceiling(centerY + radius));
            for (int py = y0; py <= y1; py++)
            {
                for (int px = x0; px <= x1; px++)
                {
                    double deltaX = px + .5 - centerX, deltaY = py + .5 - centerY;
                    double coverage = 1 - SmoothStep(radius - .85, radius + .85, Math.Sqrt(deltaX * deltaX + deltaY * deltaY));
                    if (coverage <= .004) continue;
                    BlendPixel(surface, py * surface.Stride + px * 4, rimRed, rimGreen, rimBlue, coverage * .92);
                }
            }
        }
        return surface;
    }

    /// <summary>
    /// A 35mm light leak: two soft diagonal bands and a hot core in the top-right corner, rolled off
    /// with film grain plus a handful of emulsion scratches that only catch light where the leak is
    /// burning.
    /// </summary>
    private static Surface FilmBurnLeakSurface(int width, int height)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            double positionY = (y + .5) / height;
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                double positionX = (x + .5) / width;
                double band = Math.Exp(-Square((positionX * .72 + positionY * .58 - .86) / .15));
                double cross = Math.Exp(-Square((positionX * .48 - positionY * .86 + .26) / .20));
                double core = Math.Exp(-(Square(positionX - .83) + Square(positionY - .17)) / .018);
                double grain = .72 + .28 * Noise(positionX * 26 + positionY * 9, BurnSeed);
                double alpha = Math.Clamp(.16 * band + .13 * cross + .62 * core, 0, 1) * grain;
                if (alpha <= .004) continue;
                double heat = Math.Clamp(core * 1.4 + band * .5, 0, 1);
                WritePixel(surface, row + x * 4, .98, .22 + .62 * heat, .14 + .30 * heat, alpha);
            }
        }

        uint state = BurnSeed;
        int scratches = Math.Clamp(width / 90, 3, 22);
        for (int scratch = 0; scratch < scratches; scratch++)
        {
            double baseX = width * ((Next(ref state) % 10000) / 10000.0);
            double strength = .18 + .42 * ((Next(ref state) % 1000) / 1000.0);
            int thickness = 1 + (int)(Next(ref state) % 2u);
            for (int y = 0; y < height; y++)
            {
                double positionY = (y + .5) / height;
                double drift = (Noise(y * .05, BurnSeed) - .5) * width * .004;
                double heat = .35 + .65 * Math.Exp(-Square((positionY - .3) / .5));
                for (int offset = 0; offset < thickness; offset++)
                {
                    int x = Math.Clamp((int)Math.Round(baseX + drift) + offset, 0, width - 1);
                    BlendPixel(surface, y * surface.Stride + x * 4, 1, .86, .66, strength * heat * .6);
                }
            }
        }
        return surface;
    }

    /// <summary>
    /// Oversized comic dots on a 42-degree screen whose coverage follows a tilted sine wave: the crest
    /// is solid ink with a crimson edge and the troughs break up into scattered dots. Sliding the layer
    /// down the frame turns the static screen into the dissolve wave.
    /// </summary>
    private static Surface HalftoneWaveSurface(int width, int height)
    {
        var surface = new Surface(width, height);
        double cell = Math.Clamp(Math.Min(width, height) * .058, 4, 26);
        double angle = 42 * Math.PI / 180, cosine = Math.Cos(angle), sine = Math.Sin(angle);
        double antiAlias = 1.1 / cell;
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                // A tilted, three-and-a-half cycle wave: the crest crosses the frame diagonally, so
                // sliding the layer down reads as a dissolve front instead of a stripe.
                double wave = .5 + .5 * Math.Sin((y + x * .35) / height * Math.PI * 3.4);
                double coverage = Math.Clamp(wave * 1.25 - .22, 0, 1);
                if (coverage <= .01) continue;
                double u = ((x + .5) * cosine - (y + .5) * sine) / cell;
                double v = ((x + .5) * sine + (y + .5) * cosine) / cell;
                double localX = u - Math.Floor(u) - .5, localY = v - Math.Floor(v) - .5;
                double radius = Math.Sqrt(coverage) * .70;
                double dot = 1 - SmoothStep(radius - antiAlias, radius + antiAlias, Math.Sqrt(localX * localX + localY * localY));
                if (dot <= .004) continue;
                double crest = SmoothStep(.82, 1, coverage);
                WritePixel(surface, row + x * 4,
                    .07 + (.88 - .07) * crest, .06 + (.08 - .06) * crest, .11 + (.14 - .11) * crest,
                    dot * (.55 + .45 * coverage));
            }
        }
        return surface;
    }
}
