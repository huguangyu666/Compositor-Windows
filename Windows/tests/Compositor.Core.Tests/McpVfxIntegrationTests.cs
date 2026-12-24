using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// End-to-end coverage of the MV / AMV VFX surface the MCP server exposes through
/// <c>editor_cinema_flow</c>. Every action is driven through <see cref="EditorAutomation"/> exactly
/// as the MCP server drives it, then the timeline it produced is validated, saved, reloaded and
/// rendered: legality of the keyframes, one undo step per call, and non-empty pixels in the frame
/// the action is aimed at.
/// </summary>
public sealed class McpVfxIntegrationTests
{
    private const int CanvasWidth = 320;
    private const int CanvasHeight = 180;

    /// <summary>The live MCP tool name that owns all eleven actions.</summary>
    private const string CinemaFlowTool = "editor_cinema_flow";

    /// <summary>The live MCP tool name used to place the one plate a shot needs.</summary>
    private const string TimelineTool = "editor_timeline";

    /// <summary>
    /// A pixel delta this large cannot come from background noise: the smallest of the eleven
    /// effects still rewrites thousands of canvas pixels at its target frame.
    /// </summary>
    private const int MinimumChangedPixels = 512;

    /// <summary>
    /// Actions that report no layer id: they only stack layers whose ids the reply never names (a
    /// detonation and its meteors, two laser-eye adjustment layers), so their success is proven by
    /// the validated manifest and the changed pixels instead of a returned uuid.
    /// </summary>
    private static bool ReturnsNoLayer(string action) => action is "star_void_detonation" or "dual_laser_eyes";

    /// <summary>All eleven actions with a frame that sits inside the shot they build.</summary>
    public static TheoryData<string, int> MvVfxActions => new()
    {
        { "star_void_detonation", 30 },
        { "foreground_sweep_wipe", 44 },
        { "pop_cutout_impact", 93 },
        { "silhouette_color_flip", 165 },
        { "perspective_sunburst_floor", 20 },
        { "slanted_crimson_bars", 20 },
        { "crimson_stripe_backdrop", 15 },
        { "crimson_silhouette_flood", 45 },
        { "title_3d_perspective", 15 },
        { "jagged_lightning_split", 15 },
        { "dual_laser_eyes", 12 },
    };

    [Theory]
    [MemberData(nameof(MvVfxActions))]
    public void EveryMvVfxActionAppliesValidatesRendersAndUndoes(string action, int targetFrame)
    {
        var doc = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var hero = doc.ImportImage(CutoutHero(), "HeroCutout");
        // The laser glint only measures against a shadow plate; a white canvas would screen-blend to itself.
        if (action == "dual_laser_eyes") doc.ImportImage(NightBackdrop(), "NightBackdrop");

        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        byte[] baseline = RenderFrame(doc.Snapshot, targetFrame);

        Guid? created = EditorAutomation.Apply(doc, CinemaFlowTool, ActionArguments(action, hero.Id));

        Assert.Null(Record.Exception(() => ProjectValidator.Validate(doc.Snapshot.Manifest)));
        var timeline = doc.Snapshot.Manifest.Timeline;
        Assert.NotNull(timeline);
        Assert.True(timeline!.IsValidFor(doc.Snapshot.Manifest.Layers), $"{action} published a timeline the validator refuses.");
        Assert.NotEqual(before, ManifestJson.Serialize(doc.Snapshot.Manifest));

        if (ReturnsNoLayer(action))
        {
            Assert.Null(created);
        }
        else
        {
            Assert.NotNull(created);
            Assert.Contains(doc.Snapshot.Manifest.Layers, layer => layer.Id == created!.Value);
        }

        int changed = ChangedPixels(baseline, RenderFrame(doc.Snapshot, targetFrame));
        Assert.True(changed >= MinimumChangedPixels, $"{action} changed only {changed} pixels at frame {targetFrame}.");

        Assert.True(doc.CanUndo);
        Assert.True(doc.Undo());
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Equal(baseline, RenderFrame(doc.Snapshot, targetFrame));
    }

    [Fact]
    public async Task FiveSecondMultiShotTimelineSurvivesSaveAndReloadWithEveryFrameIntact()
    {
        var doc = EditorDocument.Create(CanvasWidth, CanvasHeight);
        Assert.True(doc.SetAnimationSettings(150, 30, true));
        ScheduleFiveSecondMv(doc);

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        var timeline = doc.Snapshot.Manifest.Timeline;
        Assert.NotNull(timeline);
        Assert.True(timeline!.IsValidFor(doc.Snapshot.Manifest.Layers));

        int layers = doc.LayerCount;
        int keyframes = KeyframeCount(doc.Snapshot);
        Assert.True(layers > 3, $"The eleven shots produced only {layers} layers.");
        Assert.True(keyframes > 0);
        int[] shots = [7, 21, 35, 48, 63, 77, 91, 105, 118, 133, 140];
        var expected = shots.Select(frame => RenderFrame(doc.Snapshot, frame)).ToArray();
        foreach (var (frame, pixels) in shots.Zip(expected))
        {
            Assert.True(OpaquePixels(pixels) > 0, $"Frame {frame} rendered nothing opaque.");
            Assert.True(DistinctColors(pixels) > 1, $"Frame {frame} rendered a flat frame instead of a shot.");
        }

        string root = ScratchRoot();
        try
        {
            string path = Path.Combine(root, "FiveSecondMv.comp");
            await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path);
            var restored = await ProjectStore.LoadAsync(path);

            Assert.Equal(layers, restored.Manifest.Layers.Count);
            Assert.Equal(keyframes, KeyframeCount(restored));
            Assert.Equal(ManifestJson.Serialize(doc.Snapshot.Manifest), ManifestJson.Serialize(restored.Manifest));
            for (int i = 0; i < shots.Length; i++) Assert.Equal(expected[i], RenderFrame(restored, shots[i]));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>
    /// A five second, 30 fps AMV cut list: eleven shots, each one a single
    /// <c>editor_cinema_flow</c> call, plus the sweep wipe that carries shot 10 into shot 11.
    /// </summary>
    private static void ScheduleFiveSecondMv(EditorDocument doc)
    {
        var lead = doc.ImportImage(CutoutHero(), "MV_HeroLead").Id;
        var rival = doc.ImportImage(CutoutHero(), "MV_HeroRival").Id;
        EditorAutomation.Apply(doc, CinemaFlowTool, CinemaFlow("perspective_sunburst_floor", ("startFrame", 0), ("endFrame", 14)));
        EditorAutomation.Apply(doc, CinemaFlowTool, CinemaFlow("slanted_crimson_bars", ("startFrame", 14), ("endFrame", 28)));
        EditorAutomation.Apply(doc, CinemaFlowTool, CinemaFlow("crimson_stripe_backdrop", ("startFrame", 28), ("endFrame", 42)));
        EditorAutomation.Apply(doc, CinemaFlowTool, CinemaFlow("crimson_silhouette_flood", ("startFrame", 42), ("cutFrame", 48), ("endFrame", 56)));
        EditorAutomation.Apply(doc, CinemaFlowTool, CinemaFlow("title_3d_perspective", ("text", "THE BOYS"), ("startFrame", 56), ("endFrame", 70)));
        EditorAutomation.Apply(doc, CinemaFlowTool, CinemaFlow("jagged_lightning_split", ("startFrame", 70), ("endFrame", 84)));
        // Shot 7 is the only one that brings its own plate: a laser glint only reads against shadow,
        // and the plate is clipped to the shot so it never leaks into the other ten.
        var night = doc.ImportImage(NightBackdrop(), "MV_NightPlate").Id;
        EditorAutomation.Apply(doc, TimelineTool, new JsonObject
        {
            ["operation"] = "clip", ["layerId"] = night.ToString(), ["inFrame"] = 84, ["outFrame"] = 98,
        });
        EditorAutomation.Apply(doc, CinemaFlowTool, CinemaFlow("dual_laser_eyes", ("eyeX", 0.46), ("eyeY", 0.36), ("sweepPx", 0.54), ("depthRatio", 0.36), ("startFrame", 84), ("endFrame", 98)));
        EditorAutomation.Apply(doc, CinemaFlowTool, CinemaFlow("pop_cutout_impact", ("layerId", lead.ToString()), ("startFrame", 98), ("endFrame", 112)));
        EditorAutomation.Apply(doc, CinemaFlowTool, CinemaFlow("silhouette_color_flip", ("layerId", rival.ToString()), ("startFrame", 112), ("cutFrame", 119), ("endFrame", 126)));
        EditorAutomation.Apply(doc, CinemaFlowTool, CinemaFlow("star_void_detonation", ("startFrame", 126), ("cutFrame", 133), ("endFrame", 140)));
        EditorAutomation.Apply(doc, CinemaFlowTool, CinemaFlow("foreground_sweep_wipe", ("cutFrame", 140), ("halfFrames", 8), ("moveLeft", true)));
    }

    [Fact]
    public void UndoAndRedoRestoreTheOrchestratedTimelineAndItsFramesExactly()
    {
        var doc = EditorDocument.Create(CanvasWidth, CanvasHeight);
        Assert.True(doc.SetAnimationSettings(120, 30, true));
        doc.ImportImage(CutoutHero(), "MV_HeroLead");

        int[] shots = [15, 45, 75, 110];
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        var baseline = FrameSet(doc.Snapshot, shots);

        EditorAutomation.Apply(doc, CinemaFlowTool, CinemaFlow("perspective_sunburst_floor", ("startFrame", 0), ("endFrame", 30)));
        EditorAutomation.Apply(doc, CinemaFlowTool, CinemaFlow("slanted_crimson_bars", ("startFrame", 30), ("endFrame", 60)));
        EditorAutomation.Apply(doc, CinemaFlowTool, CinemaFlow("title_3d_perspective", ("text", "BOYS"), ("startFrame", 60), ("endFrame", 90)));
        EditorAutomation.Apply(doc, CinemaFlowTool, CinemaFlow("dual_laser_eyes", ("eyeX", 0.46), ("eyeY", 0.36), ("sweepPx", 0.54), ("depthRatio", 0.36), ("startFrame", 92), ("endFrame", 120)));
        int steps = 4;

        string orchestrated = ManifestJson.Serialize(doc.Snapshot.Manifest);
        var rendered = FrameSet(doc.Snapshot, shots);

        for (int step = 0; step < steps; step++)
        {
            Assert.True(doc.CanUndo);
            Assert.True(doc.Undo());
        }

        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        AssertFrameSet(baseline, doc.Snapshot, shots);

        for (int step = 0; step < steps; step++)
        {
            Assert.True(doc.CanRedo);
            Assert.True(doc.Redo());
        }

        Assert.Equal(orchestrated, ManifestJson.Serialize(doc.Snapshot.Manifest));
        AssertFrameSet(rendered, doc.Snapshot, shots);
        Assert.False(doc.CanRedo);
    }

    /// <summary>
    /// The JSON the MCP server sends for each action, keyed the way <c>editor_cinema_flow</c>
    /// reads it: <c>halfFrames</c> is the sweep length for the wipe, the ray count for the sunburst
    /// and the stripe count for the pillars; <c>cutFrame</c> is the detonation, the flood and the
    /// world flip. The shared-field aliases are documented in the replica cookbook (§9.1).
    /// </summary>
    private static JsonObject ActionArguments(string action, Guid hero) => action switch
    {
        "star_void_detonation" => CinemaFlow(action, ("startFrame", 0), ("cutFrame", 24), ("endFrame", 44)),
        "foreground_sweep_wipe" => CinemaFlow(action, ("cutFrame", 44), ("halfFrames", 10), ("moveLeft", true)),
        "pop_cutout_impact" => CinemaFlow(action, ("layerId", hero.ToString()), ("startFrame", 82), ("endFrame", 104)),
        "silhouette_color_flip" => CinemaFlow(action, ("layerId", hero.ToString()), ("startFrame", 104), ("cutFrame", 152), ("endFrame", 181)),
        "perspective_sunburst_floor" => CinemaFlow(action, ("startFrame", 0), ("endFrame", 45), ("eyeY", 0.24), ("halfFrames", 14)),
        "slanted_crimson_bars" => CinemaFlow(action, ("startFrame", 0), ("endFrame", 45), ("intensity", 0.13), ("tiltDeg", -4.5)),
        "crimson_stripe_backdrop" => CinemaFlow(action, ("startFrame", 0), ("endFrame", 30), ("halfFrames", 5), ("tiltDeg", -13.0)),
        "crimson_silhouette_flood" => CinemaFlow(action, ("startFrame", 0), ("cutFrame", 30), ("endFrame", 60)),
        "title_3d_perspective" => CinemaFlow(action, ("text", "THE BOYS"), ("startFrame", 0), ("endFrame", 30)),
        "jagged_lightning_split" => CinemaFlow(action, ("startFrame", 0), ("endFrame", 30), ("eyeX", 0.34)),
        "dual_laser_eyes" => CinemaFlow(action, ("eyeX", 0.46), ("eyeY", 0.36), ("sweepPx", 0.54), ("depthRatio", 0.36), ("radiusPx", 115), ("startFrame", 0), ("endFrame", 24)),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "This action is not part of the MV VFX surface."),
    };

    private static JsonObject CinemaFlow(string action, params (string Key, object Value)[] settings)
    {
        var arguments = new JsonObject { ["action"] = action };
        foreach (var (key, value) in settings) arguments[key] = JsonSerializer.SerializeToNode(value, value.GetType());
        return arguments;
    }

    private static byte[] RenderFrame(ProjectSnapshot snapshot, int frame) =>
        [.. new CanvasCompositor(AnimationEvaluator.Evaluate(snapshot, frame)).Render().Pixels];

    /// <summary>
    /// A writable scratch folder for the save round trip: the temp directory, as in the rest of this
    /// suite. A sandboxed test host that is refused writes there falls back to the assembly's own
    /// folder, so the real save/load path is still exercised rather than skipped.
    /// </summary>
    private static string ScratchRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "compositor-mcp-vfx-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            return root;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "mcp-vfx-scratch-" + Guid.NewGuid().ToString("N"))).FullName;
        }
    }

    private static byte[][] FrameSet(ProjectSnapshot snapshot, IEnumerable<int> frames) =>
        [.. frames.Select(frame => RenderFrame(snapshot, frame))];

    private static void AssertFrameSet(byte[][] expected, ProjectSnapshot snapshot, IReadOnlyList<int> frames)
    {
        for (int i = 0; i < frames.Count; i++) Assert.Equal(expected[i], RenderFrame(snapshot, frames[i]));
    }

    private static int KeyframeCount(ProjectSnapshot snapshot) => snapshot.Manifest.Timeline is { } timeline
        ? timeline.Tracks.Sum(track => Enum.GetValues<AnimationProperty>().Sum(property => track.Keys(property).Count))
        : 0;

    private static int ChangedPixels(byte[] before, byte[] after)
    {
        Assert.Equal(before.Length, after.Length);
        int changed = 0;
        for (int i = 0; i < before.Length; i += 4)
            if (before[i] != after[i] || before[i + 1] != after[i + 1] || before[i + 2] != after[i + 2] || before[i + 3] != after[i + 3])
                changed++;
        return changed;
    }

    private static int OpaquePixels(byte[] rgba)
    {
        int opaque = 0;
        for (int i = 3; i < rgba.Length; i += 4) if (rgba[i] != 0) opaque++;
        return opaque;
    }

    private static int DistinctColors(byte[] rgba)
    {
        var seen = new HashSet<uint>();
        for (int i = 0; i < rgba.Length && seen.Count < 2; i += 4)
            seen.Add((uint)(rgba[i] << 24 | rgba[i + 1] << 16 | rgba[i + 2] << 8 | rgba[i + 3]));
        return seen.Count;
    }

    /// <summary>A 96 × 140 alpha cutout: the shape-agnostic hero the two cutout effects bake from.</summary>
    private static Surface CutoutHero()
    {
        var surface = new Surface(96, 140);
        for (int y = 18; y < 122; y++)
        for (int x = 22; x < 74; x++)
        {
            int index = y * surface.Stride + x * 4;
            surface.Pixels[index] = 186; surface.Pixels[index + 1] = 148; surface.Pixels[index + 2] = 126;
            surface.Pixels[index + 3] = 255;
        }
        return surface;
    }

    private static Surface NightBackdrop()
    {
        var surface = new Surface(CanvasWidth, CanvasHeight);
        for (int index = 0; index < surface.Pixels.Length; index += 4)
        {
            surface.Pixels[index] = 9; surface.Pixels[index + 1] = 7; surface.Pixels[index + 2] = 11;
            surface.Pixels[index + 3] = 255;
        }
        return surface;
    }
}
