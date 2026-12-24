using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Whole-product regression matrix for the recent effect, graphic, audio and delivery libraries.
/// One table of 76 representative calls covers every library that landed in the latest waves; each
/// call is authored on the thumbnail, landscape and portrait canvases, validated, serialized through
/// the <c>.comp</c> manifest and then rolled back with a single <see cref="EditorDocument.Undo"/>.
/// A second table proves that extreme, malformed requests are refused without touching a single
/// byte, and a third table drives the earliest and latest legal windows of the timeline. Finally the
/// complete stack is saved to and reopened from a real <c>.comp</c> folder so the on-disk format, the
/// embedded assets and the rendered composite all have to survive the round trip.
/// </summary>
public sealed class AllLibrariesRegressionTests
{
    private const int Fps = 30;
    private const int TimelineFrames = 180;
    private const int Start = 20;
    private const int End = 50;
    private const int Cut = 35;
    private const int ReferenceFrame = 30;
    private const int SampleRate = 44_100;

    /// <summary>The three delivery canvases every library has to hold up on.</summary>
    private static readonly (int Width, int Height)[] Canvases =
        [(320, 180), (1280, 720), (1080, 1920)];

    private static readonly AdjustmentColor Cyan = new(.18, .88, 1.0);
    private static readonly AdjustmentColor Amber = new(1.0, .58, .18);
    private static readonly ColorRgba Neon = new(.32, 1.0, .46, .9);

    private static readonly (string Role, string Name)[] Credits =
        [("Director", "A. Vega"), ("Editor", "M. Chen"), ("Music", "K. Ito")];

    /// <summary>Three seconds of a loud 440 Hz tone, so the visualizer has paint to author.</summary>
    private static readonly float[] LoudTone = BuildTone(seconds: 3.0);

    // ---- the library matrix ----

    /// <summary>
    /// One call per code path, grouped by library. <c>Primary</c> marks the representative call the
    /// on-disk round-trip uses to keep the portrait save affordable.
    /// </summary>
    private static readonly LibraryCase[] Cases =
    [
        new("HomelanderVfxLibrary.PerspectiveSunburstFloor", true,
            static (document, _) => HomelanderVfxLibrary.ApplyPerspectiveSunburstFloor(document, Start, End) is not null),
        new("HomelanderVfxLibrary.SlantedCrimsonBars", false,
            static (document, _) => HomelanderVfxLibrary.ApplySlantedCrimsonBars(document, Start, End) is not null),
        new("HomelanderVfxLibrary.CrimsonStripeBackdrop", false,
            static (document, _) => HomelanderVfxLibrary.ApplyCrimsonStripeBackdrop(document, Start, End) is not null),
        new("HomelanderVfxLibrary.CrimsonSilhouetteFlood", false,
            static (document, _) => HomelanderVfxLibrary.ApplyCrimsonSilhouetteFlood(document, Start, Start + 6, End) is not null),
        new("HomelanderVfxLibrary.PerspectiveTitleCard", false,
            static (document, _) => HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(document, "THE BOYS", Start, End) is not null),
        new("HomelanderVfxLibrary.JaggedLightningSplit", false,
            static (document, _) => HomelanderVfxLibrary.ApplyJaggedLightningSplit(document, Start, End) is not null),
        new("HomelanderVfxLibrary.DualLaserEyes", false,
            static (document, _) => HomelanderVfxLibrary.ApplyDualLaserEyes(document, .45, .38, .55, .38, Start, End)),

        new("TensionPresetLibrary.StarVoidDetonation", true,
            static (document, _) => TensionPresetLibrary.ApplyStarVoidDetonation(document, Start, Start + 6, End)),
        new("TensionPresetLibrary.ForegroundSweepWipe", false,
            static (document, _) => TensionPresetLibrary.ApplyForegroundSweepWipe(document, Cut) is not null),
        new("TensionPresetLibrary.DramaticVignette", false,
            static (document, _) => TensionPresetLibrary.ApplyDramaticVignette(document, Start, End) is not null),
        new("TensionPresetLibrary.PopCutoutImpact", false,
            static (document, cards) => TensionPresetLibrary.ApplyPopCutoutImpact(document, cards.Hero, Start, End)),
        new("TensionPresetLibrary.SilhouetteColorFlip", false,
            static (document, cards) => TensionPresetLibrary.ApplySilhouetteColorFlip(document, cards.Hero, Start, Start + 10, End)),

        new("GlitchTransitionLibrary.RgbChromaticSplit", true,
            static (document, _) => GlitchTransitionLibrary.ApplyRgbChromaticSplit(document, Cut)),
        new("GlitchTransitionLibrary.WhipZoomFlash", false,
            static (document, _) => GlitchTransitionLibrary.ApplyWhipZoomFlash(document, Cut)),
        new("GlitchTransitionLibrary.InkSplatterWipe", false,
            static (document, _) => GlitchTransitionLibrary.ApplyInkSplatterWipe(document, Cut)),
        new("GlitchTransitionLibrary.FilmBurnLeak", false,
            static (document, _) => GlitchTransitionLibrary.ApplyFilmBurnLeak(document, Cut)),
        new("GlitchTransitionLibrary.HalftoneDissolve", false,
            static (document, _) => GlitchTransitionLibrary.ApplyHalftoneDissolve(document, Cut)),

        new("CameraShakeLibrary.HandheldShake", true,
            static (document, cards) => CameraShakeLibrary.ApplyHandheldShake(document, cards.Hero, Start, End)),
        new("CameraShakeLibrary.ImpactTraumaShake", false,
            static (document, cards) => CameraShakeLibrary.ApplyImpactTraumaShake(document, cards.Hero, Start + 4, 12)),
        new("CameraShakeLibrary.BreathingDrift", false,
            static (document, cards) => CameraShakeLibrary.ApplySubtleBreathingDrift(document, cards.Hero, Start, End)),

        new("MangaOverlayLibrary.RadialSpeedLines", true,
            static (document, _) => MangaOverlayLibrary.ApplyRadialSpeedLines(document, Start, End) is not null),
        new("MangaOverlayLibrary.DirectionalActionLines", false,
            static (document, _) => MangaOverlayLibrary.ApplyDirectionalActionLines(document, Start, End) is not null),
        new("MangaOverlayLibrary.HalftoneDotScreen", false,
            static (document, _) => MangaOverlayLibrary.ApplyHalftoneDotScreen(document, Start, End) is not null),
        new("MangaOverlayLibrary.ComicPanelGrid", false,
            static (document, _) => MangaOverlayLibrary.ApplyComicPanelGrid(document, Start, End) is not null),

        new("MotionGraphicsTemplateLibrary.LowerThird", true,
            static (document, _) => MotionGraphicsTemplateLibrary.ApplyLowerThird(document, "AURORA", "A FILM BY DEEPSEEK", Start, End)),
        new("MotionGraphicsTemplateLibrary.CameraRecHud", false,
            static (document, _) => MotionGraphicsTemplateLibrary.ApplyCameraRecHud(document, Start, End)),
        new("MotionGraphicsTemplateLibrary.CalloutPointer", false,
            static (document, _) => MotionGraphicsTemplateLibrary.ApplyCalloutPointer(document, "LOOK HERE", .62, .40, Start, End)),
        new("MotionGraphicsTemplateLibrary.SplitRevealTitle", false,
            static (document, _) => MotionGraphicsTemplateLibrary.ApplySplitRevealTitle(document, "THE", "BOYS", Start, End)),

        new("FilmLutLibrary.Kodak2383", true,
            static (document, cards) => FilmLutLibrary.ApplyPresetLut(document, cards.Hero, FilmLutPreset.Kodak2383) is not null),
        new("FilmLutLibrary.TealOrangeBlockbuster", false,
            static (document, cards) => FilmLutLibrary.ApplyPresetLut(document, cards.Hero, FilmLutPreset.TealOrangeBlockbuster) is not null),
        new("FilmLutLibrary.BleachedNoir", false,
            static (document, cards) => FilmLutLibrary.ApplyPresetLut(document, cards.Hero, FilmLutPreset.BleachedNoir) is not null),
        new("FilmLutLibrary.BloodCrimsonComic", false,
            static (document, cards) => FilmLutLibrary.ApplyPresetLut(document, cards.Hero, FilmLutPreset.BloodCrimsonComic) is not null),
        new("FilmLutLibrary.CyberpunkNeon", false,
            static (document, cards) => FilmLutLibrary.ApplyPresetLut(document, cards.Hero, FilmLutPreset.CyberpunkNeon) is not null),
        new("FilmLutLibrary.WarmGoldenHour", false,
            static (document, cards) => FilmLutLibrary.ApplyPresetLut(document, cards.Hero, FilmLutPreset.WarmGoldenHour) is not null),

        new("OpticalFlareLibrary.AnamorphicStreak", true,
            static (document, _) => OpticalFlareLibrary.ApplyAnamorphicStreak(document, .5, .4, Start, End) is not null),
        new("OpticalFlareLibrary.HexBokehFlare", false,
            static (document, _) => OpticalFlareLibrary.ApplyHexBokehFlare(document, .5, .4, Start, End) is not null),
        new("OpticalFlareLibrary.PrismLightLeak", false,
            static (document, _) => OpticalFlareLibrary.ApplyPrismLightLeak(document, Start, End) is not null),
        new("OpticalFlareLibrary.SpotlightSweep", false,
            static (document, _) => OpticalFlareLibrary.ApplySpotlightSweep(document, Start, End) is not null),

        new("MotionShapeLibrary.ShockwaveRing", true,
            static (document, _) => MotionShapeLibrary.ApplyShockwaveRing(document, .5, .5, Start, 14) is not null),
        new("MotionShapeLibrary.TargetReticle", false,
            static (document, _) => MotionShapeLibrary.ApplyTargetReticle(document, .5, .5, Start, End) is not null),
        new("MotionShapeLibrary.AnimatedProgressBar", false,
            static (document, _) => MotionShapeLibrary.ApplyAnimatedProgressBar(document, Start, End) is not null),
        new("MotionShapeLibrary.StarBurstPop", false,
            static (document, _) => MotionShapeLibrary.ApplyStarBurstPop(document, .5, .5, Start, 12) is not null),

        new("AudioVisualizerLibrary.BottomBars", true,
            static (document, _) => AudioVisualizerLibrary.ApplyVisualizerFromPcm(document, LoudTone, SampleRate,
                AudioVisualizerStyle.BottomBars, Start, Start + 2) is not null),
        new("AudioVisualizerLibrary.CircularRing", false,
            static (document, _) => AudioVisualizerLibrary.ApplyVisualizerFromPcm(document, LoudTone, SampleRate,
                AudioVisualizerStyle.CircularRing, Start, Start + 2, bandCount: 16, color: Neon) is not null),
        new("AudioVisualizerLibrary.GlowWaveform", false,
            static (document, _) => AudioVisualizerLibrary.ApplyVisualizerFromPcm(document, LoudTone, SampleRate,
                AudioVisualizerStyle.GlowWaveform, Start, Start + 2) is not null),

        new("AtmosphereBackdropLibrary.CyberpunkGridHorizon", true,
            static (document, _) => AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(document, Start, End) is not null),
        new("AtmosphereBackdropLibrary.HyperspaceStarfield", false,
            static (document, _) => AtmosphereBackdropLibrary.ApplyHyperspaceStarfield(document, Start, End) is not null),
        new("AtmosphereBackdropLibrary.VolumetricSmokeLayer", false,
            static (document, _) => AtmosphereBackdropLibrary.ApplyVolumetricSmokeLayer(document, Start, End) is not null),
        new("AtmosphereBackdropLibrary.CinemaGradientSky", false,
            static (document, _) => AtmosphereBackdropLibrary.ApplyCinemaGradientSky(document, Start, End, Cyan, Amber) is not null),

        new("MaskRevealLibrary.IrisCircle", true,
            static (document, _) => MaskRevealLibrary.ApplyReveal(document, MaskRevealKind.IrisCircle, Start, 2)),
        new("MaskRevealLibrary.DiagonalSlash", false,
            static (document, _) => MaskRevealLibrary.ApplyReveal(document, MaskRevealKind.DiagonalSlash, Start, 2)),
        new("MaskRevealLibrary.VenetianBlinds", false,
            static (document, _) => MaskRevealLibrary.ApplyReveal(document, MaskRevealKind.VenetianBlinds, Start, 2)),
        new("MaskRevealLibrary.SplitCurtain", false,
            static (document, _) => MaskRevealLibrary.ApplyReveal(document, MaskRevealKind.SplitCurtain, Start, 2)),
        new("MaskRevealLibrary.CrossStarZoom", false,
            static (document, _) => MaskRevealLibrary.ApplyReveal(document, MaskRevealKind.CrossStarZoom, Start, 2)),

        new("CreditsAndEndCardLibrary.ScrollingCredits", true,
            static (document, _) => CreditsAndEndCardLibrary.ApplyScrollingCredits(document, Credits, Start, End) is not null),
        new("CreditsAndEndCardLibrary.CornerWatermark", false,
            static (document, _) => CreditsAndEndCardLibrary.ApplyCornerWatermark(document, "DEEPSEEK", Start, End) is not null),
        new("CreditsAndEndCardLibrary.EndCardLayout", false,
            static (document, _) => CreditsAndEndCardLibrary.ApplyEndCardLayout(document, "THE END", "WATCH AGAIN", Start, End) is not null),

        new("CinemaStyleBundleLibrary.HomelanderGraphicNovel", true,
            static (document, _) => CinemaStyleBundleLibrary.ApplyBundle(document, CinemaStyleBundle.HomelanderGraphicNovel, Start, End) is not null),
        new("CinemaStyleBundleLibrary.CyberpunkNeon", false,
            static (document, _) => CinemaStyleBundleLibrary.ApplyBundle(document, CinemaStyleBundle.CyberpunkNeon, Start, End) is not null),
        new("CinemaStyleBundleLibrary.NoirDetective", false,
            static (document, _) => CinemaStyleBundleLibrary.ApplyBundle(document, CinemaStyleBundle.NoirDetective, Start, End) is not null),
        new("CinemaStyleBundleLibrary.AnimeOpeningPop", false,
            static (document, _) => CinemaStyleBundleLibrary.ApplyBundle(document, CinemaStyleBundle.AnimeOpeningPop, Start, End) is not null),
        new("CinemaStyleBundleLibrary.RetroVhsTape", false,
            static (document, _) => CinemaStyleBundleLibrary.ApplyBundle(document, CinemaStyleBundle.RetroVhsTape, Start, End) is not null),

        new("PerspectiveShowcaseLibrary.FloatingCardTilt", true,
            static (document, cards) => PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, cards.Hero, Start, End)),
        new("PerspectiveShowcaseLibrary.OrbitCarousel", false,
            static (document, cards) => PerspectiveShowcaseLibrary.ApplyOrbitCarousel(document, [cards.Hero, cards.Card], Start, End)),
        new("PerspectiveShowcaseLibrary.ComicPageFlip", false,
            static (document, cards) => PerspectiveShowcaseLibrary.ApplyComicPageFlip(document, cards.Hero, cards.Card, Start, 18)),

        new("AnimationExpressionLibrary.Wiggle", true,
            static (document, cards) => AnimationExpressionLibrary.ApplyWiggle(document, cards.Hero,
                AnimationProperty.PositionX, Start, End, 2, 8)),
        new("AnimationExpressionLibrary.LoopOut", false,
            static (document, cards) => AnimationExpressionLibrary.ApplyLoopOut(document, cards.Hero,
                AnimationProperty.PositionX, 120)),
        new("AnimationExpressionLibrary.BounceDrop", false,
            static (document, cards) => AnimationExpressionLibrary.ApplyBounceDrop(document, cards.Hero, Start, 24)),
        new("AnimationExpressionLibrary.PendulumSwing", false,
            static (document, cards) => AnimationExpressionLibrary.ApplyPendulumSwing(document, cards.Hero, Start, End)),
        new("AnimationExpressionLibrary.BpmPulse", false,
            static (document, cards) => AnimationExpressionLibrary.ApplyBpmPulse(document, cards.Hero, Start, End)),

        new("TimeRemapLibrary.EaseInOutExpo", true,
            static (document, cards) => TimeRemapLibrary.ApplyTimeRemap(document, cards.Hero, TimeRemapCurve.EaseInOutExpo)),
        new("TimeRemapLibrary.SpeedRampDip", false,
            static (document, cards) => TimeRemapLibrary.ApplyTimeRemap(document, cards.Hero, TimeRemapCurve.SpeedRampDip)),
        new("TimeRemapLibrary.SpeedRampPeak", false,
            static (document, cards) => TimeRemapLibrary.ApplyTimeRemap(document, cards.Hero, TimeRemapCurve.SpeedRampPeak)),
        new("TimeRemapLibrary.Reverse", false,
            static (document, cards) => TimeRemapLibrary.ApplyTimeRemap(document, cards.Hero, TimeRemapCurve.Reverse)),
        new("TimeRemapLibrary.StutterHold", false,
            static (document, cards) => TimeRemapLibrary.ApplyTimeRemap(document, cards.Hero, TimeRemapCurve.StutterHold, .5, 3)),
        new("TimeRemapLibrary.OvershootElastic", false,
            static (document, cards) => TimeRemapLibrary.ApplyTimeRemap(document, cards.Hero, TimeRemapCurve.OvershootElastic)),
    ];

    // ---- invalid requests: every library must refuse without touching the document ----

    private static readonly RefusalCase[] Refusals =
    [
        new("HomelanderVfxLibrary",
            static (document, _) => HomelanderVfxLibrary.ApplyPerspectiveSunburstFloor(document, End, Start) is not null),
        new("TensionPresetLibrary",
            static (document, _) => TensionPresetLibrary.ApplyForegroundSweepWipe(document, 1) is not null),
        new("GlitchTransitionLibrary",
            static (document, _) => GlitchTransitionLibrary.ApplyRgbChromaticSplit(document, Cut, durationFrames: 2)),
        new("CameraShakeLibrary",
            static (document, cards) => CameraShakeLibrary.ApplyHandheldShake(document, cards.Hero, Start, End,
                amplitudePx: double.NaN)),
        new("MangaOverlayLibrary",
            static (document, _) => MangaOverlayLibrary.ApplyHalftoneDotScreen(document, Start, End,
                dotSpacingPx: MangaOverlayLibrary.MinDotSpacingPx - 1) is not null),
        new("MotionGraphicsTemplateLibrary",
            static (document, _) => MotionGraphicsTemplateLibrary.ApplyLowerThird(document, " ", "", Start, End)),
        new("FilmLutLibrary",
            static (document, _) => FilmLutLibrary.ApplyPresetLut(document, Guid.Empty, FilmLutPreset.Kodak2383) is not null),
        new("OpticalFlareLibrary",
            static (document, _) => OpticalFlareLibrary.ApplyAnamorphicStreak(document, double.NaN, .4, Start, End) is not null),
        new("MotionShapeLibrary",
            static (document, _) => MotionShapeLibrary.ApplyShockwaveRing(document, .5, .5, Start,
                durationFrames: 1) is not null),
        new("AudioVisualizerLibrary",
            static (document, _) => AudioVisualizerLibrary.ApplyVisualizerFromPcm(document, new float[SampleRate],
                SampleRate, AudioVisualizerStyle.BottomBars, Start, Start + 2) is not null),
        new("AtmosphereBackdropLibrary",
            static (document, _) => AtmosphereBackdropLibrary.ApplyCinemaGradientSky(document, Start, End,
                null!, Cyan) is not null),
        new("MaskRevealLibrary",
            static (document, _) => MaskRevealLibrary.ApplyReveal(document, MaskRevealKind.IrisCircle, Start,
                durationFrames: 1)),
        new("CreditsAndEndCardLibrary",
            static (document, _) => CreditsAndEndCardLibrary.ApplyCornerWatermark(document, "", Start, End) is not null),
        new("CinemaStyleBundleLibrary",
            static (document, _) => CinemaStyleBundleLibrary.ApplyBundle(document, (CinemaStyleBundle)99,
                Start, End) is not null),
        new("PerspectiveShowcaseLibrary",
            static (document, _) => PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, Guid.Empty, Start, End)),
        new("AnimationExpressionLibrary",
            static (document, cards) => AnimationExpressionLibrary.ApplyWiggle(document, cards.Hero,
                AnimationProperty.PositionX, Start, End, frequencyHz: 0, amplitude: 8)),
        new("TimeRemapLibrary",
            static (document, cards) => TimeRemapLibrary.ApplyTimeRemap(document, cards.Hero,
                TimeRemapCurve.SpeedRampPeak, intensity: 1.5)),
    ];

    // ---- extreme legal windows: the first and last frames the timeline can hold ----

    private static readonly EdgeCase[] Edges =
    [
        new("HomelanderVfxLibrary",
            static (document, _) => HomelanderVfxLibrary.ApplyPerspectiveSunburstFloor(document, 0, 2,
                horizonY: 0.08, rays: 6) is not null,
            static (document, _) => HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(document, "END",
                ProjectTimeline.MaxFrames - 3, ProjectTimeline.MaxFrames, rotateX: 60, rotateY: 60,
                rotateZ: 360) is not null),
        new("TensionPresetLibrary",
            static (document, _) => TensionPresetLibrary.ApplyDramaticVignette(document, 0, 1, strength: 0.1) is not null,
            static (document, _) => TensionPresetLibrary.ApplyForegroundSweepWipe(document,
                ProjectTimeline.MaxFrames - 3, durationFrames: 6, leftToRight: false) is not null),
        new("GlitchTransitionLibrary",
            static (document, _) => GlitchTransitionLibrary.ApplyRgbChromaticSplit(document, 2, 3, maxShiftPx: 0),
            static (document, _) => GlitchTransitionLibrary.ApplyHalftoneDissolve(document,
                ProjectTimeline.MaxFrames - 2, 3)),
        new("CameraShakeLibrary",
            static (document, cards) => CameraShakeLibrary.ApplyHandheldShake(document, cards.Hero, 0, 2),
            static (document, cards) => CameraShakeLibrary.ApplyImpactTraumaShake(document, cards.Hero,
                ProjectTimeline.MaxFrames - 3, 2)),
        new("MangaOverlayLibrary",
            static (document, _) => MangaOverlayLibrary.ApplyRadialSpeedLines(document, 0, 2, centerXFrac: 0,
                centerYFrac: 0, lineCount: MangaOverlayLibrary.MinLineCount,
                innerClearRadiusFrac: MangaOverlayLibrary.MinInnerClearRadiusFrac) is not null,
            static (document, _) => MangaOverlayLibrary.ApplyComicPanelGrid(document,
                ProjectTimeline.MaxFrames - 2, ProjectTimeline.MaxFrames, slantDeg: MangaOverlayLibrary.MaxSlantDeg) is not null),
        new("MotionGraphicsTemplateLibrary",
            static (document, _) => MotionGraphicsTemplateLibrary.ApplyLowerThird(document, "A", "B", 0, 3),
            static (document, _) => MotionGraphicsTemplateLibrary.ApplyCameraRecHud(document,
                ProjectTimeline.MaxFrames - 3, ProjectTimeline.MaxFrames, "REC")),
        new("FilmLutLibrary",
            static (document, cards) => FilmLutLibrary.ApplyPresetLut(document, cards.Hero,
                FilmLutPreset.Kodak2383, strength: 0) is not null,
            static (document, cards) => FilmLutLibrary.ApplyPresetLut(document, cards.Hero,
                FilmLutPreset.BloodCrimsonComic, strength: 1) is not null),
        new("OpticalFlareLibrary",
            static (document, _) => OpticalFlareLibrary.ApplyAnamorphicStreak(document, 0, 0, 0, 2,
                intensity: 0, streakWidthFrac: 0) is not null,
            static (document, _) => OpticalFlareLibrary.ApplySpotlightSweep(document,
                ProjectTimeline.MaxFrames - 2, ProjectTimeline.MaxFrames, startXFrac: 0, endXFrac: 1) is not null),
        new("MotionShapeLibrary",
            static (document, _) => MotionShapeLibrary.ApplyShockwaveRing(document, 0, 0, 0, 2,
                maxRadiusFrac: MotionShapeLibrary.MinShockwaveRadiusFrac,
                strokePx: 2) is not null,
            static (document, _) => MotionShapeLibrary.ApplyStarBurstPop(document, 1, 1,
                ProjectTimeline.MaxFrames - 2, 2, points: MotionShapeLibrary.MaxStarBurstPoints) is not null),
        new("AudioVisualizerLibrary",
            static (document, _) => AudioVisualizerLibrary.ApplyVisualizerFromPcm(document, LoudTone, SampleRate,
                AudioVisualizerStyle.GlowWaveform, 0, 2, bandCount: AudioVisualizerLibrary.MinBandCount) is not null,
            null),
        new("AtmosphereBackdropLibrary",
            static (document, _) => AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(document, 0, 2,
                horizonFrac: AtmosphereBackdropLibrary.MinHorizonFrac, accentColor: new AdjustmentColor(0, 0, 0)) is not null,
            static (document, _) => AtmosphereBackdropLibrary.ApplyHyperspaceStarfield(document,
                ProjectTimeline.MaxFrames - 2, ProjectTimeline.MaxFrames, starCount: AtmosphereBackdropLibrary.MaxStarCount) is not null),
        new("MaskRevealLibrary",
            static (document, _) => MaskRevealLibrary.ApplyReveal(document, MaskRevealKind.CrossStarZoom, 0, 2),
            static (document, _) => MaskRevealLibrary.ApplyReveal(document, MaskRevealKind.IrisCircle,
                ProjectTimeline.MaxFrames - 2, 2, reverseClose: true)),
        new("CreditsAndEndCardLibrary",
            static (document, _) => CreditsAndEndCardLibrary.ApplyCornerWatermark(document, "X", 0, 2,
                "top-left", opacity: CreditsAndEndCardLibrary.MinWatermarkOpacity) is not null,
            static (document, _) => CreditsAndEndCardLibrary.ApplyEndCardLayout(document, "END", "GO",
                ProjectTimeline.MaxFrames - 2, ProjectTimeline.MaxFrames) is not null),
        new("CinemaStyleBundleLibrary",
            static (document, _) => CinemaStyleBundleLibrary.ApplyBundle(document, CinemaStyleBundle.NoirDetective,
                0, 3, addCinemaLetterbox: false, intensity: 1) is not null,
            static (document, _) => CinemaStyleBundleLibrary.ApplyBundle(document, CinemaStyleBundle.RetroVhsTape,
                ProjectTimeline.MaxFrames - 3, ProjectTimeline.MaxFrames) is not null),
        new("PerspectiveShowcaseLibrary",
            static (document, cards) => PerspectiveShowcaseLibrary.ApplyFloatingCardTilt(document, cards.Hero, 0, 2,
                maxTiltXDeg: 0.5, maxTiltYDeg: 0.5, perspective: 100),
            static (document, cards) => PerspectiveShowcaseLibrary.ApplyComicPageFlip(document, cards.Hero, cards.Card,
                ProjectTimeline.MaxFrames - 2, 2)),
        new("AnimationExpressionLibrary",
            static (document, cards) => AnimationExpressionLibrary.ApplyWiggle(document, cards.Hero,
                AnimationProperty.PositionX, 0, 2, AnimationExpressionLibrary.MinFrequencyHz, amplitude: 1),
            static (document, cards) => AnimationExpressionLibrary.ApplyBounceDrop(document, cards.Hero,
                ProjectTimeline.MaxFrames - 10, 2, AnimationExpressionLibrary.MaxDropHeightPx,
                AnimationExpressionLibrary.MaxElasticity)),
        new("TimeRemapLibrary",
            static (document, cards) => TimeRemapLibrary.ApplyTimeRemap(document, cards.Hero,
                TimeRemapCurve.StutterHold, intensity: 0, holdStep: TimeRemapLibrary.MaxHoldStep),
            static (document, cards) => TimeRemapLibrary.ApplyTimeRemap(document, cards.Hero,
                TimeRemapCurve.Reverse, intensity: 1)),
    ];

    // ---- member data ----

    public static TheoryData<string, int, int> LibraryMatrix()
    {
        var data = new TheoryData<string, int, int>();
        foreach (var (width, height) in Canvases)
        foreach (var libraryCase in Cases)
            data.Add(libraryCase.Name, width, height);
        return data;
    }

    public static TheoryData<string, int, int> RefusalMatrix()
    {
        var data = new TheoryData<string, int, int>();
        foreach (var (width, height) in Canvases)
        foreach (var refusal in Refusals)
            data.Add(refusal.Name, width, height);
        return data;
    }

    public static TheoryData<string, int, int, bool> EdgeMatrix()
    {
        var data = new TheoryData<string, int, int, bool>();
        foreach (var (width, height) in new[] { (320, 180), (1080, 1920) })
        foreach (var edge in Edges)
        {
            data.Add(edge.Name, width, height, false);
            if (edge.Tail is not null) data.Add(edge.Name, width, height, true);
        }
        return data;
    }

    // ---- every library, every canvas: apply, validate, serialize, undo ----

    [Theory]
    [MemberData(nameof(LibraryMatrix))]
    public void EveryLibraryCaseBuildsAValidUndoableProjectOnEveryCanvas(string name, int width, int height)
    {
        var libraryCase = Cases.Single(candidate => candidate.Name == name);
        var document = StageDocument(width, height, out var cards);
        var before = Capture(document);

        Assert.True(libraryCase.Apply(document, cards), $"{name} refused a {width}x{height} document.");
        string applied = ManifestJson.Serialize(document.Snapshot.Manifest);
        Assert.NotEqual(before.Manifest, applied);
        Assert.NotEqual(before.HistoryId, document.CurrentHistoryId);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // A validated manifest is not enough: the authored stack has to composite as well.
        var frame = new CanvasCompositor(AnimationEvaluator.Evaluate(document.Snapshot, Start)).Render();
        Assert.Equal(width * height * 4, frame.Pixels.Length);

        // The .comp manifest has to survive a save/load round trip with no loss.
        var reopened = ManifestJson.Deserialize(applied);
        ProjectValidator.Validate(reopened);
        Assert.Equal(applied, ManifestJson.Serialize(reopened));

        Assert.True(document.Undo(), $"{name} did not roll back on a {width}x{height} document.");
        Assert.Equal(before.HistoryId, document.CurrentHistoryId);
        AssertRestored(before, document);
    }

    // ---- extreme, malformed requests leave the document byte-identical ----

    [Theory]
    [MemberData(nameof(RefusalMatrix))]
    public void EveryLibraryRefusesAnExtremeInvalidRequestWithoutTouchingTheProject(string name, int width, int height)
    {
        var refusal = Refusals.Single(candidate => candidate.Name == name);
        var document = StageDocument(width, height, out var cards);
        var before = Capture(document);

        Assert.False(refusal.Apply(document, cards), $"{name} accepted an extreme invalid request on {width}x{height}.");
        Assert.Equal(before.HistoryId, document.CurrentHistoryId);
        AssertRestored(before, document);
    }

    // ---- the head and tail of the timeline ----

    [Theory]
    [MemberData(nameof(EdgeMatrix))]
    public void EveryLibraryHoldsAtTheEarliestAndLatestLegalWindows(string name, int width, int height, bool tail)
    {
        var edge = Edges.Single(candidate => candidate.Name == name);
        var apply = tail ? edge.Tail! : edge.Head;
        var document = StageDocument(width, height, out var cards);
        var before = Capture(document);

        Assert.True(apply(document, cards), $"{name} refused the {(tail ? "latest" : "earliest")} window on {width}x{height}.");
        Assert.NotEqual(before.Manifest, ManifestJson.Serialize(document.Snapshot.Manifest));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        Assert.True(document.Undo(), $"{name} did not roll back its {(tail ? "latest" : "earliest")} window.");
        Assert.Equal(before.HistoryId, document.CurrentHistoryId);
        AssertRestored(before, document);
    }

    // ---- the full stack through the real .comp format ----

    [Theory]
    [InlineData(320, 180, true)]
    [InlineData(1280, 720, false)]
    [InlineData(1080, 1920, false)]
    public async Task EveryLibraryStackSurvivesACompSaveAndReopen(int width, int height, bool everyCase)
    {
        var document = StageDocument(width, height, out var cards);
        foreach (var libraryCase in everyCase ? Cases : Cases.Where(candidate => candidate.Primary))
            Assert.True(libraryCase.Apply(document, cards), $"{libraryCase.Name} refused a {width}x{height} document.");

        ProjectValidator.Validate(document.Snapshot.Manifest);
        string expected = ManifestJson.Serialize(document.Snapshot.Manifest);
        byte[] reference = FrameBytes(document.Snapshot, ReferenceFrame);

        // The test host's temp directory is not always writable for the Windows runner, while the
        // build output folder the host was loaded from always is.
        string root = Path.Combine(AppContext.BaseDirectory, "all-libraries-" + Guid.NewGuid().ToString("N"));
        try
        {
            string project = Path.Combine(root, "AllLibraries.comp");
            await ProjectStore.SaveAsync(document.CaptureSave().Snapshot, project);
            var reopened = await ProjectStore.LoadAsync(project);

            ProjectValidator.Validate(reopened.Manifest);
            Assert.Equal(expected, ManifestJson.Serialize(reopened.Manifest));
            Assert.Equal(document.Snapshot.Images.Count, reopened.Images.Count);
            foreach (var pair in document.Snapshot.Images)
            {
                Assert.True(reopened.Images.TryGetValue(pair.Key, out var reopenedImage),
                    "A saved raster is missing after the .comp was reopened.");
                Assert.Equal(pair.Value.Pixels, reopenedImage!.Pixels);
            }
            Assert.Equal(document.Snapshot.Masks.Count, reopened.Masks.Count);
            foreach (var pair in document.Snapshot.Masks)
            {
                Assert.True(reopened.Masks.TryGetValue(pair.Key, out var reopenedMask),
                    "A saved mask is missing after the .comp was reopened.");
                Assert.Equal(pair.Value.Pixels, reopenedMask!.Pixels);
            }
            Assert.Equal(reference, FrameBytes(reopened, ReferenceFrame));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // ---- fixtures ----

    /// <summary>The layer ids a case may target: the hero cutout and a second card for the carousel.</summary>
    private sealed record CaseCards(Guid Hero, Guid Card);

    private sealed record LibraryCase(string Name, bool Primary, Func<EditorDocument, CaseCards, bool> Apply);

    private sealed record RefusalCase(string Name, Func<EditorDocument, CaseCards, bool> Apply);

    private sealed record EdgeCase(string Name, Func<EditorDocument, CaseCards, bool> Head,
        Func<EditorDocument, CaseCards, bool>? Tail);

    private sealed record DocumentState(string Manifest, Guid HistoryId, Dictionary<Guid, Surface> Images,
        Dictionary<Guid, MaskSurface> Masks);

    /// <summary>
    /// Builds a document with two placed cutouts and a short keyframed ramp. The ramp gives the
    /// expression and speed-remap libraries authored motion to work from, while the cutouts give the
    /// silhouette-driven presets real alpha to trace. Staging happens before the snapshot, so every
    /// case still has to land on exactly one undo step.
    /// </summary>
    private static EditorDocument StageDocument(int width, int height, out CaseCards cards)
    {
        var document = EditorDocument.Create(width, height);
        int shortSide = Math.Min(width, height);

        int heroSize = Math.Max(24, (int)Math.Round(shortSide * .42));
        var hero = document.ImportImage(Cutout(heroSize, 214, 36, 44), "Hero");
        hero.Transform = new LayerTransform
        {
            Origin = new(width * .50 - heroSize * .5, height * .48 - heroSize * .5),
            Size = new(heroSize, heroSize),
        };

        // A real soft mask proves that mask-carrying edits (the LUT copy, for one) and the mask
        // dictionary survive both the save format and Undo.
        var mask = new MaskSurface(heroSize, heroSize);
        double maskCenter = (heroSize - 1) / 2.0, maskRadius = Math.Max(.5, heroSize * .5);
        for (int y = 0; y < heroSize; y++)
        for (int x = 0; x < heroSize; x++)
        {
            double dx = x - maskCenter, dy = y - maskCenter;
            double coverage = 1 - Math.Sqrt(dx * dx + dy * dy) / maskRadius * .35;
            mask.Pixels[y * heroSize + x] = (byte)Math.Clamp(Math.Round(255 * coverage), 0, 255);
        }
        Assert.True(document.AddRasterMask(hero.Id, mask));

        int cardSize = Math.Max(24, (int)Math.Round(shortSide * .34));
        var card = document.ImportImage(Cutout(cardSize, 28, 118, 238), "Card");
        card.Transform = new LayerTransform
        {
            Origin = new(width * .64 - cardSize * .5, height * .58 - cardSize * .5),
            Size = new(cardSize, cardSize),
        };

        Assert.True(document.SetAnimationSettings(TimelineFrames, Fps, loop: true));
        Assert.True(document.SetAnimationKeys(hero.Id, 0, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = width * .30,
            [AnimationProperty.PositionY] = height * .48,
            [AnimationProperty.Opacity] = .6,
        }, "linear"));
        Assert.True(document.SetAnimationKeys(hero.Id, 60, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = width * .70,
            [AnimationProperty.PositionY] = height * .52,
            [AnimationProperty.Opacity] = 1,
        }, "linear"));

        cards = new CaseCards(hero.Id, card.Id);
        return document;
    }

    /// <summary>A premultiplied five-point cutout with a broad alpha silhouette and transparent corners.</summary>
    private static Surface Cutout(int size, byte red, byte green, byte blue)
    {
        var surface = new Surface(size, size);
        double center = (size - 1) / 2.0, radius = Math.Max(.5, size * .5);
        for (int y = 0; y < size; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < size; x++)
            {
                double dx = x - center, dy = y - center;
                double distance = Math.Sqrt(dx * dx + dy * dy) / radius;
                double edge = .62 + .30 * Math.Cos(5 * Math.Atan2(dy, dx));
                if (distance > edge) continue;
                double shade = .55 + .45 * (1 - Math.Min(1, distance / Math.Max(edge, .0001)));
                int index = row + x * 4;
                surface.Pixels[index] = (byte)Math.Clamp(Math.Round(red * shade), 0, 255);
                surface.Pixels[index + 1] = (byte)Math.Clamp(Math.Round(green * shade), 0, 255);
                surface.Pixels[index + 2] = (byte)Math.Clamp(Math.Round(blue * shade), 0, 255);
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }

    private static float[] BuildTone(double seconds)
    {
        var samples = new float[(int)Math.Round(seconds * SampleRate)];
        for (int index = 0; index < samples.Length; index++)
        {
            double time = index / (double)SampleRate;
            samples[index] = (float)(.6 * Math.Sin(2 * Math.PI * 440 * time));
        }
        return samples;
    }

    private static DocumentState Capture(EditorDocument document) => new(
        ManifestJson.Serialize(document.Snapshot.Manifest),
        document.CurrentHistoryId,
        new Dictionary<Guid, Surface>(document.Snapshot.Images),
        new Dictionary<Guid, MaskSurface>(document.Snapshot.Masks));

    /// <summary>Asserts the document is byte-identical to the captured state, assets included.</summary>
    private static void AssertRestored(DocumentState before, EditorDocument document)
    {
        Assert.Equal(before.Manifest, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(before.Images.Count, document.Snapshot.Images.Count);
        foreach (var pair in before.Images)
        {
            Assert.True(document.Snapshot.Images.TryGetValue(pair.Key, out var surface),
                "An image from the captured state is missing after the edit was rolled back.");
            Assert.Same(pair.Value, surface);
        }
        Assert.Equal(before.Masks.Count, document.Snapshot.Masks.Count);
        foreach (var pair in before.Masks)
        {
            Assert.True(document.Snapshot.Masks.TryGetValue(pair.Key, out var mask),
                "A mask from the captured state is missing after the edit was rolled back.");
            Assert.Same(pair.Value, mask);
        }
    }

    private static byte[] FrameBytes(ProjectSnapshot snapshot, int frame) =>
        [.. new CanvasCompositor(AnimationEvaluator.Evaluate(snapshot, frame)).Render().Pixels];
}
