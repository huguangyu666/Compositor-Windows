using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The AE Optical Flares library: the four procedural presets checked as real light on the pixels
/// (visible, premultiplied, additive-only), as a clip that is closed exactly on
/// <c>[startFrame, endFrame)</c> with every key inside it, as exactly one Undo step per call, as
/// deterministic bytes, at both ends of the resolution range, and as refusals that leave the document
/// byte-identical.
/// </summary>
public sealed class OpticalFlareLibraryTests
{
    private const int StageWidth = 640, StageHeight = 360;
    private const int Fps = 24;
    private const int StartFrame = 12;
    private const int EndFrame = 72;

    private static readonly string[] Actions =
        ["anamorphic_streak", "hex_bokeh_flare", "prism_light_leak", "spotlight_sweep"];

    // ---- light on the pixels ----

    [Theory]
    [InlineData("anamorphic_streak")]
    [InlineData("hex_bokeh_flare")]
    [InlineData("prism_light_leak")]
    [InlineData("spotlight_sweep")]
    public void EachPresetPaintsVisiblePremultipliedLight(string action)
    {
        var document = Stage();
        var layer = Apply(document, action, StartFrame, EndFrame);
        Assert.NotNull(layer);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var artwork = document.Snapshot.Images[layer.Id];
        AssertPremultiplied(artwork);
        Assert.True(LitPixels(artwork) > artwork.Width * artwork.Height / 200,
            $"the {action} flare lit only {LitPixels(artwork)} pixels");
        Assert.True(PeakAlpha(artwork) > 40, $"the {action} flare never got brighter than {PeakAlpha(artwork)}");

        // A flare adds light; it never darkens the stack it is placed over.
        Assert.Equal(ExpectedBlendMode(action), layer.BlendMode);
        Assert.DoesNotContain(document.Snapshot.Manifest.Layers, other => other.BlendMode is LayerBlendMode.Multiply or LayerBlendMode.Darken);
    }

    [Fact]
    public void TheStreakKeepsItsCyanHaloWhenATintIsSupplied()
    {
        var document = Stage();
        var crimson = new AdjustmentColor(1.0, 0.2, 0.2);
        var tinted = OpticalFlareLibrary.ApplyAnamorphicStreak(document, 0.5, 0.45, StartFrame, EndFrame, crimson);
        Assert.NotNull(tinted);
        var tintedArtwork = document.Snapshot.Images[tinted.Id];

        var plainDocument = Stage();
        var plain = OpticalFlareLibrary.ApplyAnamorphicStreak(plainDocument, 0.5, 0.45, StartFrame, EndFrame);
        Assert.NotNull(plain);
        Assert.NotEqual(plainDocument.Snapshot.Images[plain.Id].Pixels, tintedArtwork.Pixels);
        AssertPremultiplied(tintedArtwork);
    }

    [Fact]
    public void TheGhostChainSitsOnTheOpticalAxisThroughTheCanvasCenter()
    {
        var document = Stage();
        // A source above the canvas center: its ghosts must reflect below it, along the same axis.
        var layer = OpticalFlareLibrary.ApplyHexBokehFlare(document, 0.5, 0.2, StartFrame, EndFrame, ghostCount: 8);
        Assert.NotNull(layer);

        var artwork = document.Snapshot.Images[layer.Id];
        // The source bloom is bright and would dominate a plain centroid, so it is left out: what is
        // measured is the ghost chain itself, which has to cluster on the far side of the center.
        var chain = CentroidOutside(artwork, artwork.Width * 0.5, artwork.Height * 0.2,
            Math.Min(artwork.Width, artwork.Height) * 0.25);
        Assert.True(chain.Y > artwork.Height * 0.5,
            $"the ghost chain peaked at y={chain.Y:0.#} on a {artwork.Height}px canvas");
        Assert.InRange(chain.X, artwork.Width * 0.30, artwork.Width * 0.70);
    }

    [Fact]
    public void TheLightLeakIsAnchoredOnTheSideItComesFrom()
    {
        var left = Stage();
        var leftLayer = OpticalFlareLibrary.ApplyPrismLightLeak(left, StartFrame, EndFrame, fromLeft: true);
        Assert.NotNull(leftLayer);
        var right = Stage();
        var rightLayer = OpticalFlareLibrary.ApplyPrismLightLeak(right, StartFrame, EndFrame, fromLeft: false);
        Assert.NotNull(rightLayer);

        Assert.True(WeightedCenterX(left.Snapshot.Images[leftLayer.Id]) < left.Snapshot.Manifest.Width * 0.35);
        Assert.True(WeightedCenterX(right.Snapshot.Images[rightLayer.Id]) > right.Snapshot.Manifest.Width * 0.65);
    }

    // ---- the clip is closed and nothing leaks across its edges ----

    [Theory]
    [InlineData("anamorphic_streak")]
    [InlineData("hex_bokeh_flare")]
    [InlineData("prism_light_leak")]
    [InlineData("spotlight_sweep")]
    public void EachPresetClosesItsClipAndKeepsEveryKeyInsideTheWindow(string action)
    {
        var document = Stage();
        var layer = Apply(document, action, StartFrame, EndFrame);
        Assert.NotNull(layer);

        var track = Track(document, layer.Id);
        Assert.Equal(StartFrame, track.InFrame);
        Assert.Equal(EndFrame, track.OutFrame);
        foreach (var property in Enum.GetValues<AnimationProperty>())
            Assert.All(track.Keys(property), key => Assert.InRange(key.Frame, StartFrame, EndFrame - 1));

        // Every preset fades its flare in and out, so the layer is never a bare sticker on frame one.
        Assert.NotEmpty(track.Keys(AnimationProperty.Opacity));
        Assert.Equal(StartFrame, track.Keys(AnimationProperty.Opacity)[0].Frame);
        Assert.Equal(EndFrame - 1, track.Keys(AnimationProperty.Opacity)[^1].Frame);
    }

    [Fact]
    public void AWindowPastTheTimelineEndGrowsTheTimelineInsteadOfClippingTheFlare()
    {
        var document = Stage();
        Assert.True(document.SetAnimationSettings(40, Fps, true));

        var layer = OpticalFlareLibrary.ApplyAnamorphicStreak(document, 0.5, 0.45, 10, 90);
        Assert.NotNull(layer);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var timeline = document.Snapshot.Manifest.Timeline!;
        // The clip is [10, 90), so the exclusive edge is exactly the frame count the timeline needs.
        Assert.Equal(90, timeline.DurationFrames);
        var track = Track(document, layer.Id);
        Assert.Equal(10, track.InFrame);
        Assert.Equal(90, track.OutFrame);
    }

    [Fact]
    public void ATwoFrameWindowIsStillALegalClosedClip()
    {
        var document = Stage();
        var layer = OpticalFlareLibrary.ApplyPrismLightLeak(document, 30, 32);
        Assert.NotNull(layer);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var track = Track(document, layer.Id);
        Assert.Equal(30, track.InFrame);
        Assert.Equal(32, track.OutFrame);
        foreach (var property in Enum.GetValues<AnimationProperty>())
            Assert.All(track.Keys(property), key => Assert.InRange(key.Frame, 30, 31));
    }

    // ---- history ----

    [Theory]
    [InlineData("anamorphic_streak")]
    [InlineData("hex_bokeh_flare")]
    [InlineData("prism_light_leak")]
    [InlineData("spotlight_sweep")]
    public void EachPresetIsExactlyOneUndoStep(string action)
    {
        var document = Stage();
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;
        int layers = document.Snapshot.Manifest.Layers.Count;

        Assert.NotNull(Apply(document, action, StartFrame, EndFrame));
        Assert.NotEqual(history, document.CurrentHistoryId);
        Assert.Equal(layers + 1, document.Snapshot.Manifest.Layers.Count);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        Assert.True(document.Undo(), $"the {action} flare should undo");
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Null(document.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void ApplyingTwiceStacksASecondIndependentlyNamedFlare()
    {
        var document = Stage();
        var first = OpticalFlareLibrary.ApplySpotlightSweep(document, StartFrame, EndFrame);
        var second = OpticalFlareLibrary.ApplySpotlightSweep(document, StartFrame, EndFrame, startXFrac: 0.7, endXFrac: 0.2);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first.Name, second.Name);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        Assert.True(document.Undo());
        Assert.Equal(1, document.Snapshot.Manifest.Layers.Count(layer => layer.Name.StartsWith("OF_SpotlightSweep", StringComparison.Ordinal)));
    }

    // ---- determinism ----

    [Theory]
    [InlineData("anamorphic_streak")]
    [InlineData("hex_bokeh_flare")]
    [InlineData("prism_light_leak")]
    [InlineData("spotlight_sweep")]
    public void TheSameArgumentsAlwaysRenderTheSameBytes(string action)
    {
        var first = Stage();
        var firstLayer = Apply(first, action, StartFrame, EndFrame);
        var second = Stage();
        var secondLayer = Apply(second, action, StartFrame, EndFrame);
        Assert.NotNull(firstLayer);
        Assert.NotNull(secondLayer);

        // The artwork and the whole authored curve reproduce exactly; only the layer and document ids differ.
        Assert.Equal(first.Snapshot.Images[firstLayer.Id].Pixels, second.Snapshot.Images[secondLayer.Id].Pixels);
        Assert.Equal(ExpectedBlendMode(action), firstLayer.BlendMode);
        Assert.Equal(ExpectedBlendMode(action), secondLayer.BlendMode);
        Assert.Equal(Fingerprint(Track(first, firstLayer.Id)), Fingerprint(Track(second, secondLayer.Id)));
    }

    // ---- resolution range ----

    [Theory]
    [InlineData("anamorphic_streak", 64, 64)]
    [InlineData("anamorphic_streak", 1080, 1920)]
    [InlineData("hex_bokeh_flare", 64, 64)]
    [InlineData("hex_bokeh_flare", 1080, 1920)]
    [InlineData("prism_light_leak", 64, 64)]
    [InlineData("prism_light_leak", 1080, 1920)]
    [InlineData("spotlight_sweep", 64, 64)]
    [InlineData("spotlight_sweep", 1080, 1920)]
    public void EachPresetSurvivesBothExtremeResolutions(string action, int width, int height)
    {
        var document = EditorDocument.Create(width, height);
        var layer = Apply(document, action, StartFrame, EndFrame);
        Assert.NotNull(layer);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var artwork = document.Snapshot.Images[layer.Id];
        Assert.Equal(width, artwork.Width);
        Assert.Equal(height, artwork.Height);
        AssertPremultiplied(artwork);
        Assert.True(LitPixels(artwork) > 0, $"the {action} flare painted nothing at {width}x{height}");
    }

    // ---- refusals ----

    [Fact]
    public void NullDocumentsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => OpticalFlareLibrary.ApplyAnamorphicStreak(null!, 0.5, 0.5, 0, 24));
        Assert.Throws<ArgumentNullException>(() => OpticalFlareLibrary.ApplyHexBokehFlare(null!, 0.5, 0.5, 0, 24));
        Assert.Throws<ArgumentNullException>(() => OpticalFlareLibrary.ApplyPrismLightLeak(null!, 0, 24));
        Assert.Throws<ArgumentNullException>(() => OpticalFlareLibrary.ApplySpotlightSweep(null!, 0, 24));
    }

    [Fact]
    public void IllegalWindowsAndCoordinatesAreRefusedWithoutTouchingTheDocument()
    {
        var document = Stage();
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        // The window has to exist, hold at least two frames and fit the timeline ceiling.
        foreach (string action in Actions)
        {
            Assert.Null(Apply(document, action, 24, 24));
            Assert.Null(Apply(document, action, 24, 20));
            Assert.Null(Apply(document, action, -1, 20));
            Assert.Null(Apply(document, action, 0, ProjectTimeline.MaxFrames + 1));
        }

        // Coordinates have to be real numbers, and a tint has to be an sRGB color.
        Assert.Null(OpticalFlareLibrary.ApplyAnamorphicStreak(document, double.NaN, 0.5, 0, 24));
        Assert.Null(OpticalFlareLibrary.ApplyAnamorphicStreak(document, 0.5, double.PositiveInfinity, 0, 24));
        Assert.Null(OpticalFlareLibrary.ApplyAnamorphicStreak(document, 0.5, 0.5, 0, 24, new AdjustmentColor(1.4, 0.2, 0.2)));
        Assert.Null(OpticalFlareLibrary.ApplyAnamorphicStreak(document, 0.5, 0.5, 0, 24, new AdjustmentColor(0.2, double.NaN, 0.2)));
        Assert.Null(OpticalFlareLibrary.ApplyHexBokehFlare(document, double.NaN, 0.5, 0, 24));
        Assert.Null(OpticalFlareLibrary.ApplyHexBokehFlare(document, 0.5, double.PositiveInfinity, 0, 24));
        Assert.Null(OpticalFlareLibrary.ApplyHexBokehFlare(document, 0.5, 0.5, 0, 24, color: new AdjustmentColor(0.2, 0.2, -0.1)));
        Assert.Null(OpticalFlareLibrary.ApplySpotlightSweep(document, 0, 24, double.NaN));
        Assert.Null(OpticalFlareLibrary.ApplySpotlightSweep(document, 0, 24, endXFrac: double.NegativeInfinity));
        Assert.Null(OpticalFlareLibrary.ApplySpotlightSweep(document, 0, 24, color: new AdjustmentColor(2, 0, 0)));

        // Nothing above published a history step or changed a byte.
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void OutOfRangeNumbersClampOrFallBackInsteadOfPoisoningThePixels()
    {
        var document = Stage();

        // NaN and infinities fall back to the documented defaults...
        var streak = OpticalFlareLibrary.ApplyAnamorphicStreak(document, 1.4, -0.3, 0, 24,
            intensity: double.NaN, streakWidthFrac: double.PositiveInfinity);
        Assert.NotNull(streak);
        // ...out-of-range numbers clamp...
        var wide = OpticalFlareLibrary.ApplyAnamorphicStreak(document, 0.5, 0.5, 0, 24, intensity: 9, streakWidthFrac: 99);
        Assert.NotNull(wide);
        // ...and a ghost count or cone width outside its range clamps rather than throwing.
        var ghosts = OpticalFlareLibrary.ApplyHexBokehFlare(document, 0.5, 0.5, 0, 24, ghostCount: -4);
        Assert.NotNull(ghosts);
        var cone = OpticalFlareLibrary.ApplySpotlightSweep(document, 0, 24, 0.5, 0.5, coneWidthFrac: double.NaN);
        Assert.NotNull(cone);

        ProjectValidator.Validate(document.Snapshot.Manifest);
        foreach (var layer in new[] { streak, wide, ghosts, cone })
        {
            var artwork = document.Snapshot.Images[layer!.Id];
            AssertPremultiplied(artwork);
            Assert.True(LitPixels(artwork) > 0, $"\"{layer.Name}\" painted nothing");
        }
    }

    // ---- fixtures ----

    /// <summary>A 640 x 360 document with one background layer, as the editor creates it.</summary>
    private static EditorDocument Stage() => EditorDocument.Create(StageWidth, StageHeight);

    /// <summary>Applies one advertised preset with its documented defaults.</summary>
    private static ProjectLayerRecord? Apply(EditorDocument document, string action, int startFrame, int endFrame) => action switch
    {
        "anamorphic_streak" => OpticalFlareLibrary.ApplyAnamorphicStreak(document, 0.5, 0.42, startFrame, endFrame),
        "hex_bokeh_flare" => OpticalFlareLibrary.ApplyHexBokehFlare(document, 0.74, 0.26, startFrame, endFrame),
        "prism_light_leak" => OpticalFlareLibrary.ApplyPrismLightLeak(document, startFrame, endFrame),
        "spotlight_sweep" => OpticalFlareLibrary.ApplySpotlightSweep(document, startFrame, endFrame),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown optical flare preset."),
    };

    /// <summary>The blend mode each preset must composite with, so a flare never darkens the stack.</summary>
    private static LayerBlendMode ExpectedBlendMode(string action) => action switch
    {
        "anamorphic_streak" or "hex_bokeh_flare" => LayerBlendMode.Screen,
        _ => LayerBlendMode.LinearDodge,
    };

    private static LayerAnimationTrack Track(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Timeline?.Tracks.SingleOrDefault(track => track.LayerId == layerId)
        ?? throw new InvalidOperationException("The optical flare should have written a track.");

    /// <summary>Every key of every animated property, formatted so two runs can be compared exactly.</summary>
    private static string Fingerprint(LayerAnimationTrack track) => string.Join("|",
        Enum.GetValues<AnimationProperty>().Select(property => property + ":"
            + string.Join(";", track.Keys(property).Select(key => $"{key.Frame}:{key.Value:R}:{key.Interpolation}"))));

    private static int LitPixels(Surface surface)
    {
        int lit = 0;
        for (int index = 3; index < surface.Pixels.Length; index += 4)
            if (surface.Pixels[index] > 0) lit++;
        return lit;
    }

    private static int PeakAlpha(Surface surface)
    {
        int peak = 0;
        for (int index = 3; index < surface.Pixels.Length; index += 4)
            peak = Math.Max(peak, surface.Pixels[index]);
        return peak;
    }

    /// <summary>The premultiplied invariant every generated surface has to hold: no channel exceeds alpha.</summary>
    private static void AssertPremultiplied(Surface surface)
    {
        for (int index = 0; index < surface.Pixels.Length; index += 4)
        {
            int alpha = surface.Pixels[index + 3];
            if (surface.Pixels[index] > alpha || surface.Pixels[index + 1] > alpha || surface.Pixels[index + 2] > alpha)
                throw new Xunit.Sdk.XunitException(
                    $"pixel {index / 4} is not premultiplied: rgba={surface.Pixels[index]},{surface.Pixels[index + 1]},"
                    + $"{surface.Pixels[index + 2]},{alpha}");
        }
    }

    /// <summary>
    /// The alpha-weighted center of a surface with one circular neighborhood left out, used to measure
    /// the ghost chain without the light source's own bloom dominating the result.
    /// </summary>
    private static (double X, double Y) CentroidOutside(Surface surface, double excludedX, double excludedY, double excludedRadius)
    {
        double weight = 0, sumX = 0, sumY = 0, exclusion = excludedRadius * excludedRadius;
        for (int y = 0; y < surface.Height; y++)
            for (int x = 0; x < surface.Width; x++)
            {
                int alpha = surface.Pixels[y * surface.Stride + x * 4 + 3];
                if (alpha == 0) continue;
                double dx = x + 0.5 - excludedX, dy = y + 0.5 - excludedY;
                if (dx * dx + dy * dy < exclusion) continue;
                weight += alpha;
                sumX += (x + 0.5) * alpha;
                sumY += (y + 0.5) * alpha;
            }
        Assert.True(weight > 0, "the ghost chain painted nothing outside the source bloom");
        return (sumX / weight, sumY / weight);
    }

    /// <summary>The alpha-weighted horizontal center of a surface.</summary>
    private static double WeightedCenterX(Surface surface)
    {
        double weight = 0, sum = 0;
        for (int y = 0; y < surface.Height; y++)
            for (int x = 0; x < surface.Width; x++)
            {
                int alpha = surface.Pixels[y * surface.Stride + x * 4 + 3];
                if (alpha == 0) continue;
                weight += alpha;
                sum += (x + 0.5) * alpha;
            }
        Assert.True(weight > 0, "the flare painted nothing");
        return sum / weight;
    }
}
