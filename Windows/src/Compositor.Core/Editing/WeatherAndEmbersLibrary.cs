namespace Compositor.Core;

/// <summary>
/// The five drop-in weather and ember looks <see cref="WeatherAndEmbersLibrary"/> can lay over a
/// shot. Each one is a complete recipe — silhouette, density, emitter, motion and palette — so a
/// caller picks a mood instead of typing twenty numbers.
/// </summary>
public enum WeatherParticlePreset
{
    /// <summary>Driving rain: thin wind-slanted streaks falling in a curtain across the top of the frame.</summary>
    RainStorm,

    /// <summary>Gently falling snow: soft flakes that sway and drift as they settle through the frame.</summary>
    SnowfallDrift,

    /// <summary>Rising fire embers: hot cinders lifting off a fire below the frame, wisping in the updraft.</summary>
    FireEmbers,

    /// <summary>Sakura petals: small rose blossoms spinning as they tumble down through the shot.</summary>
    SakuraPetals,

    /// <summary>High-frequency electric sparks: a tight white-hot jet that sprays out and arcs back down.</summary>
    ElectricSparks,
}

/// <summary>
/// Five blockbuster atmosphere presets built on the native v26 <see cref="AdjustmentKind.ParticleSystem"/>
/// adjustment layer, so weather arrives in one call and stays an ordinary, editable layer:
/// <list type="number">
///   <item><see cref="WeatherParticlePreset.RainStorm"/>: a wind-bent rain curtain, thin streaks
///   falling fast across the whole top edge and gaining steepness under gravity.</item>
///   <item><see cref="WeatherParticlePreset.SnowfallDrift"/>: slow soft flakes with a wide wind cone
///   and a strong sway, so the field drifts instead of dropping straight down.</item>
///   <item><see cref="WeatherParticlePreset.FireEmbers"/>: tiny hot cinders launched upward from below
///   the bottom edge, decelerating under negative gravity and flickering as they wisp.</item>
///   <item><see cref="WeatherParticlePreset.SakuraPetals"/>: spinning rose blossoms tumbling down on a
///   light breeze with a long life, the classic slow-motion petal drift.</item>
///   <item><see cref="WeatherParticlePreset.ElectricSparks"/>: a tight, high-frequency spark jet that
///   fires out of a point at the center of the frame, arcs over and rains back down.</item>
/// </list>
/// <para>
/// Every preset writes one adjustment layer, clips it with
/// <see cref="EditorDocument.SetAnimationClip"/> on exactly <c>[startFrame, endFrame)</c>, and
/// publishes a single history step, so one <c>Undo()</c> puts the document back — timeline
/// included. Outside that window the layer is not drawn at all: the frames on either side stay
/// byte identical to the untouched shot.
/// </para>
/// <para>
/// Motion lives in the layer's own time base — the compositor feeds the particle renderer
/// <c>(frame - inFrame) / fps</c> — so the emitter is already populated on the first frame of the
/// window and every later frame shows the field advanced. Nothing is random per call: the settings
/// are a pure function of the preset, the canvas height, <c>intensity</c> and <c>seed</c>, so the
/// same arguments always produce the same project, and the same seed always produces the same
/// particles.
/// </para>
/// <para>
/// Lengths, speeds and forces are authored in canvas heights, then clamped into the ranges the
/// <see cref="ParticleSystemSettings"/> record accepts: a small plate gets small flakes, a 4K plate
/// gets enough travel for the same look, and no canvas can push a preset into an invalid manifest.
/// Every preset alpha-blends (<see cref="ParticleSystemSettings.Additive"/> is false): an additive
/// burst is invisible on a plate that is already at 255, and these looks have to read on a white
/// sky as well as on a night scene. The glow comes from <see cref="ParticleSystemSettings.Glow"/>,
/// the hot start color and the preset's sharp core instead.
/// </para>
/// <para>
/// Refusals are silent and total: a null document throws, and a reversed or too-short window, an
/// undefined preset, a full layer stack or a document the validator would reject returns
/// <see langword="null"/> before anything is written. A <c>intensity</c> that is NaN or infinite
/// falls back to <see cref="DefaultIntensity"/> and a finite one outside its range is clamped, so
/// no caller can poison the pixels with an arithmetic accident.
/// </para>
/// </summary>
public static class WeatherAndEmbersLibrary
{
    // --- Public limits and defaults ---

    /// <summary>Shortest window a preset accepts: the clip has to stay open for at least one frame.</summary>
    public const int MinimumClipFrames = 2;

    /// <summary>Timeline length a preset creates when the document has no timeline yet, in frames.</summary>
    public const int DefaultTimelineFrames = 180;

    /// <summary>Frame rate used when the document has no timeline yet, matching the project default.</summary>
    public const int DefaultFramesPerSecond = 24;

    /// <summary>Intensity every preset uses when none is passed: the renderer's own default strength.</summary>
    public const double DefaultIntensity = .85;

    /// <summary>Lowest intensity a request can ask for; zero renders no particles but is a valid clip.</summary>
    public const double MinIntensity = 0;

    /// <summary>Highest intensity a request can ask for.</summary>
    public const double MaxIntensity = 1;

    /// <summary>Seed every preset uses when none is passed, so a look reproduces until told otherwise.</summary>
    public const int DefaultSeed = 42;

    // --- Renderer ranges each preset is clamped into ---

    /// <summary>Fewest particles the renderer draws for any preset.</summary>
    private const int MinCount = 10;

    /// <summary>Most particles the renderer draws, so one preset cannot stall the editor.</summary>
    private const int MaxCount = 600;

    /// <summary>Fastest launch speed the settings record accepts, in document pixels per second.</summary>
    private const double MaxSpeed = 1_200;

    /// <summary>Largest downward or upward acceleration the settings record accepts.</summary>
    private const double MaxGravity = 800;

    // --- Preset colors, shared by the settings table and its documentation ---

    /// <summary>Rain: pale sky blue at birth, cooling to a slate blue as the streak ages.</summary>
    private static readonly AdjustmentColor RainStart = new(.74, .84, .97);
    private static readonly AdjustmentColor RainEnd = new(.42, .56, .74);

    /// <summary>Snow: near white at birth, shading to ice blue over the flake's life.</summary>
    private static readonly AdjustmentColor SnowStart = new(.98, .99, 1.0);
    private static readonly AdjustmentColor SnowEnd = new(.82, .90, 1.0);

    /// <summary>Embers: a hot golden core cooling through orange into an ashen red.</summary>
    private static readonly AdjustmentColor EmberStart = new(1.0, .74, .26);
    private static readonly AdjustmentColor EmberEnd = new(.85, .14, .04);

    /// <summary>Petals: a pale blossom pink deepening into a rose as the petal tumbles.</summary>
    private static readonly AdjustmentColor PetalStart = new(1.0, .80, .88);
    private static readonly AdjustmentColor PetalEnd = new(.90, .42, .60);

    /// <summary>Sparks: a white-hot wire tip cooling into an electric blue shard.</summary>
    private static readonly AdjustmentColor SparkStart = new(1.0, .98, .84);
    private static readonly AdjustmentColor SparkEnd = new(.46, .74, 1.0);

    /// <summary>
    /// Applies one weather preset to <paramref name="doc"/> as a single clipped
    /// <see cref="AdjustmentKind.ParticleSystem"/> adjustment layer, published as one undo step.
    /// </summary>
    /// <param name="doc">Document to edit; the whole preset lands on one history step.</param>
    /// <param name="preset">The look to apply. An undefined enum value refuses the call.</param>
    /// <param name="startFrame">First frame the weather is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the
    /// span must be at least <see cref="MinimumClipFrames"/> frames and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="intensity">Emission strength, clamped to <see cref="MinIntensity"/>–<see cref="MaxIntensity"/>
    /// and multiplied by 100 into <see cref="ParticleSystemSettings.Strength"/>; a NaN or infinite value
    /// falls back to <see cref="DefaultIntensity"/>.</param>
    /// <param name="seed">Deterministic particle seed: the same seed reproduces the same particles. A
    /// negative value wraps into the renderer's unsigned seed exactly the same way on every call.</param>
    /// <returns>The adjustment layer the preset created, or <see langword="null"/> when the window, the
    /// preset, the layer stack or the resulting manifest is refused, in which case nothing was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? ApplyWeather(
        EditorDocument doc,
        WeatherParticlePreset preset,
        int startFrame,
        int endFrame,
        double intensity = DefaultIntensity,
        int seed = DefaultSeed)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!Enum.IsDefined(preset) || !ValidClip(startFrame, endFrame)) return null;
        // An adjustment layer costs no pixels, but the manifest still has a hard layer ceiling.
        if (doc.Snapshot.Manifest.Layers.Count >= Limits.MaxLayers) return null;

        int height = doc.Snapshot.Manifest.Height;
        // Rounded so .85 does not store as 85.00000000000001 and the manifest stays clean.
        double strength = Math.Round(100 * Finite(intensity, DefaultIntensity, MinIntensity, MaxIntensity), 6);
        var look = LookOf(preset, Math.Max(1, height), strength, unchecked((uint)seed));
        // A preset that fell outside the settings' own ranges would be rejected by the validator after
        // the automation had already run; refuse it before the draft is opened instead.
        if (!look.Settings.IsValid) return null;

        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFramesPerSecond;
        int duration = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultTimelineFrames, endFrame);
        bool loop = doc.Snapshot.Manifest.Timeline?.Loop ?? true;

        ProjectLayerRecord? layer = null;
        bool ok = true;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                ok &= draft.SetAnimationSettings(duration, fps, loop);

                // No active layer, so the adjustment is appended to the top of the stack and the whole
                // composite underneath is what receives the weather.
                draft.Snapshot.Manifest.ActiveLayerId = null;
                layer = draft.AddAdjustment(AdjustmentKind.ParticleSystem);
                layer.Name = FreeName(draft.Snapshot, look.Name);
                var effect = layer.Adjustment
                    ?? throw new InvalidOperationException("An adjustment layer was created without its settings.");
                effect.ParticleSystemSettings = look.Settings;
                effect.MarkModified();

                ok &= draft.SetAnimationClip(layer.Id, startFrame, endFrame);
                draft.Snapshot.Manifest.ActiveLayerId = layer.Id;
            }, "Weather" + preset);
            return ok && edit.Commit() ? layer : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return null;
        }
    }

    // --- Preset tuning table ---

    /// <summary>One preset's finished recipe: the layer name and the settings the renderer receives.</summary>
    private readonly record struct Look(string Name, ParticleSystemSettings Settings);

    /// <summary>
    /// The tuning table. Every length is a multiple of the canvas height, so the look keeps its
    /// proportions on any plate, and each preset clamps its own values into the ranges that make its
    /// character: rain stays fast and straight, snow stays slow and wandering, embers keep an upward
    /// pull, petals keep a long life, sparks keep a sharp short life.
    /// </summary>
    private static Look LookOf(WeatherParticlePreset preset, double height, double strength, uint seed) => preset switch
    {
        WeatherParticlePreset.RainStorm => new("Weather_RainStorm", new ParticleSystemSettings
        {
            Strength = strength,
            // Preset 4 is the renderer's velocity-aligned streak: a capsule whose length follows travel.
            Preset = 4,
            Count = Count(260),
            EmitterX = .5,
            // Spawn just above the top edge, so the curtain enters the frame already falling.
            EmitterY = .02,
            SpreadX = .68,
            SpreadY = .04,
            Speed = Clamp(height * 1.55, 120, MaxSpeed),
            // 74 degrees reads as wind-blown rain: down and to the right, steepening under gravity.
            DirectionDeg = 74,
            // A narrow cone keeps the streaks parallel instead of fanning them into a shower.
            ConeDeg = 13,
            Gravity = Clamp(height * 2.0, 60, MaxGravity),
            Turbulence = Clamp(height * .10, 0, 60),
            Size = Clamp(2 + height * .024, 2.5, 14),
            LifeSeconds = 1.1,
            // The streak profile ignores glow; a restrained value keeps the layer honest in the UI.
            Glow = .18,
            Additive = false,
            ColorStart = RainStart,
            ColorEnd = RainEnd,
            Seed = seed,
        }),

        WeatherParticlePreset.SnowfallDrift => new("Weather_SnowfallDrift", new ParticleSystemSettings
        {
            Strength = strength,
            // Preset 1 is the crystalline flake: a six-armed silhouette that reads as snow, not as dust.
            Preset = 1,
            Count = Count(220),
            EmitterX = .5,
            EmitterY = .03,
            SpreadX = .72,
            SpreadY = .05,
            Speed = Clamp(height * .40, 20, 360),
            DirectionDeg = 90,
            // A wide cone is the wind: flakes leave the top edge at every angle the gust can give them.
            ConeDeg = 64,
            Gravity = Clamp(height * .55, 12, 420),
            // The sway is what makes snow drift rather than fall in ruled lines.
            Turbulence = Clamp(height * .36, 18, 110),
            Size = Clamp(height * .042, 3, 22),
            LifeSeconds = 4.5,
            Glow = .35,
            Additive = false,
            ColorStart = SnowStart,
            ColorEnd = SnowEnd,
            Seed = seed,
        }),

        WeatherParticlePreset.FireEmbers => new("Weather_FireEmbers", new ParticleSystemSettings
        {
            Strength = strength,
            // Preset 5 is the flickering cinder: tiny, hot and wisping.
            Preset = 5,
            Count = Count(240),
            EmitterX = .5,
            // Below the bottom edge, so embers rise into frame the way they leave a real fire.
            EmitterY = .96,
            SpreadX = .30,
            SpreadY = .05,
            Speed = Clamp(height * .50, 30, 640),
            // Almost straight up, with a slight lean that keeps the column alive.
            DirectionDeg = -84,
            ConeDeg = 52,
            // Negative gravity is the updraft: embers accelerate upward as they climb.
            Gravity = -Clamp(height * .28, 20, MaxGravity),
            Turbulence = Clamp(height * .20, 20, 90),
            Size = Clamp(2.2 + height * .016, 2.2, 10),
            LifeSeconds = 1.6,
            Glow = .85,
            Additive = false,
            ColorStart = EmberStart,
            ColorEnd = EmberEnd,
            Seed = seed,
        }),

        WeatherParticlePreset.SakuraPetals => new("Weather_SakuraPetals", new ParticleSystemSettings
        {
            Strength = strength,
            // Preset 3 is the spinning star silhouette: at petal size the spin reads as a tumbling blossom.
            Preset = 3,
            Count = Count(140),
            EmitterX = .5,
            EmitterY = .02,
            SpreadX = .58,
            SpreadY = .06,
            Speed = Clamp(height * .26, 16, 240),
            // 96 degrees falls down and a little to the left, the direction a gentle breeze carries.
            DirectionDeg = 96,
            ConeDeg = 46,
            Gravity = Clamp(height * .20, 8, 300),
            Turbulence = Clamp(height * .34, 24, 120),
            Size = Clamp(height * .036, 3, 18),
            // A long life is the whole point: petals hang in the air while the shot plays under them.
            LifeSeconds = 5.4,
            Glow = .22,
            Additive = false,
            ColorStart = PetalStart,
            ColorEnd = PetalEnd,
            Seed = seed,
        }),

        _ => new("Weather_ElectricSparks", new ParticleSystemSettings
        {
            Strength = strength,
            // Preset 0 is the sharp spark shard: hardest core, quickest fade.
            Preset = 0,
            // High frequency means many short-lived shards, not a handful of long ones.
            Count = Count(320),
            EmitterX = .5,
            EmitterY = .52,
            // A point source: the jet has to read as one electrode, not as a cloud.
            SpreadX = .012,
            SpreadY = .012,
            Speed = Clamp(height * 2.1, 160, MaxSpeed),
            // Up and to the right out of the electrode, then gravity bends the arcs back down.
            DirectionDeg = -84,
            ConeDeg = 58,
            Gravity = Clamp(height * .9, 40, 700),
            Turbulence = Clamp(height * .22, 16, 80),
            Size = Clamp(2 + height * .011, 2.2, 9),
            // A fraction of a second per shard is what makes the jet crackle.
            LifeSeconds = .85,
            Glow = .9,
            Additive = false,
            ColorStart = SparkStart,
            ColorEnd = SparkEnd,
            Seed = seed,
        }),
    };

    // --- Argument guards and helpers ---

    /// <summary>True when <c>[startFrame, endFrame)</c> is a legal clip of at least two frames.</summary>
    private static bool ValidClip(int startFrame, int endFrame) =>
        startFrame >= 0 && endFrame <= ProjectTimeline.MaxFrames && endFrame >= startFrame + (long)MinimumClipFrames;

    /// <summary>Reads a number, falling back when it is not finite and clamping it into its range.</summary>
    private static double Finite(double value, double fallback, double minimum, double maximum) =>
        double.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;

    /// <summary>Clamps a preset's particle count into the range the renderer draws.</summary>
    private static int Count(int value) => Math.Clamp(value, MinCount, MaxCount);

    /// <summary>Clamps a tuned length or force into the range its preset allows.</summary>
    private static double Clamp(double value, double minimum, double maximum) =>
        double.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : minimum;

    /// <summary>The name, or the first free " 2", " 3", … variant, so applying a preset twice on one
    /// range cannot leave two layers sharing a name.</summary>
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
}
