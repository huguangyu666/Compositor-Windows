using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_neon_stroke</c> tool: one non-clipping outer finish per call, authored by
/// <see cref="NeonStrokeLibrary"/> — a sharp sticker contour, a smooth neon outer glow, or a hard
/// comic offset shadow. The library grows its own surface past the cutout instead of drawing the band
/// inside the layer's bounds, so the outer half of a stroke is never clipped away, and it inserts the
/// result directly below the layer it decorates, so the cutout's own boundary survives byte for byte.
/// <para>
/// Like <c>editor_atmosphere_backdrop</c> the tool runs inside this server and needs no running editor:
/// it reads the <c>.comp</c> package named by <c>projectPath</c>, applies the finish on a forked
/// document, validates the manifest and saves with the same digest guard the other package tools use,
/// so a package another writer moved on disk since it was read is refused instead of overwritten.
/// </para>
/// <para>
/// This file declares the <c>EditorTools</c> partial class the way <c>EditorTools.Atmosphere.cs</c>
/// does, so a server that keeps its catalog elsewhere can list and dispatch the tool without
/// duplicating the schema or the argument reading. Registering it takes two lines in <c>Program.cs</c>:
/// the <c>foreach (var tool in EditorTools.NeonStrokeTools())</c> loop that appends to
/// <c>result["tools"]</c> in <c>ToolsList</c>, and
/// <c>if (name == EditorTools.NeonStrokeToolName) return await EditorTools.CallNeonStrokeAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c>, because that fallback expects a live
/// editor pipe and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string NeonStrokeToolName = "editor_neon_stroke";

    /// <summary>
    /// The tool's schema, kept apart from <see cref="CallNeonStrokeAsync"/> so a catalog in another
    /// file can list the tool without repeating the description.
    /// </summary>
    public static IEnumerable<JsonObject> NeonStrokeTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        static JsonObject Bounded(string type, double minimum, double maximum, double value, string description) => new()
        {
            ["type"] = type, ["minimum"] = minimum, ["maximum"] = maximum, ["default"] = value, ["description"] = description,
        };

        yield return new JsonObject
        {
            ["name"] = NeonStrokeToolName,
            ["description"] = "Grow a non-clipping outer finish around a transparent foreground cutout in a saved .comp project, "
                + "then save it. Nothing is downloaded and no editor process is needed. The usual way to draw a stroke is to paint "
                + "it inside the layer and clip it to the layer's bounds, which silently cuts the outer half of the band off; this "
                + "tool instead reads the layer's alpha channel, builds an exact Euclidean distance field from that silhouette and "
                + "paints a new sibling layer whose surface is grown by the effect's reach on every side, so the band that falls "
                + "outside the original pixels has real pixels to live in and the cutout keeps its own boundary byte for byte. The "
                + "sibling is inserted directly below the target, already placed over it, and inherits the target's clip and keys, "
                + "so it lives exactly as long and moves exactly as much as the layer it decorates. The whole finish is one Undo. "
                + "effects: stickerOutline is the sharp sticker contour — a crisp band of solid ink strokeWidth pixels past the "
                + "silhouette with rounded corners, the cobalt-blue comic look; neonOuterGlow is a smooth radial halo whose "
                + "brightness falls from intensity at the cutout edge to zero at radius pixels, the neon rim of a light tube; "
                + "comicDropShadow stamps the silhouette offsetX, offsetY away in one flat color at opacity, with no blur — call it "
                + "twice with two colors and two offsets for a chromatic glitch split. color is straight sRGB {red,green,blue,alpha} "
                + "from 0 to 1 and defaults per effect. Refusals are explicit and write nothing: a missing layer, a folder or "
                + "adjustment layer (neither carries pixels), a fully opaque layer for a contour or a glow (there is no transparent "
                + "region to grow into), a blank layer, an argument outside its range, or a grown surface the document pixel budget "
                + "cannot afford. Read the targetLayerId from get_project_state; the reply names the new layer and its row.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string",
                        "Absolute .comp project folder (the folder holding manifest.json) to add the finish to."),
                    ["effect"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(NeonStrokeLibrary.EffectNames
                            .Select(effect => (JsonNode?)JsonValue.Create(effect)).ToArray()),
                        ["description"] = "stickerOutline, neonOuterGlow or comicDropShadow. Each effect reads only its own "
                            + "fields; the others are ignored.",
                    },
                    ["targetLayerId"] = Field("string",
                        "UUID of the transparent cutout layer to grow the finish from, from get_project_state. It must not be a "
                        + "folder or an adjustment layer, and it must already have pixels."),
                    ["strokeWidth"] = Bounded("integer", NeonStrokeLibrary.MinStrokeWidthPx, NeonStrokeLibrary.MaxStrokeWidthPx,
                        NeonStrokeLibrary.DefaultStrokeWidthPx,
                        "stickerOutline: reach of the ink band past the silhouette, in layer pixels; a layer at its native size "
                        + "gets exactly that many document pixels."),
                    ["radius"] = Bounded("integer", NeonStrokeLibrary.MinGlowRadiusPx, NeonStrokeLibrary.MaxGlowRadiusPx,
                        NeonStrokeLibrary.DefaultGlowRadiusPx,
                        "neonOuterGlow: reach of the halo in layer pixels; the brightness reaches zero exactly there."),
                    ["intensity"] = Bounded("number", NeonStrokeLibrary.MinGlowIntensity, NeonStrokeLibrary.MaxGlowIntensity,
                        NeonStrokeLibrary.DefaultGlowIntensity,
                        "neonOuterGlow: peak halo alpha at the cutout edge; 0.85 is a hot rim that still shows the plate."),
                    ["offsetX"] = Bounded("integer", -NeonStrokeLibrary.MaxShadowOffsetPx, NeonStrokeLibrary.MaxShadowOffsetPx,
                        NeonStrokeLibrary.DefaultShadowOffsetX,
                        "comicDropShadow: horizontal displacement along the layer's own x axis, positive to the right."),
                    ["offsetY"] = Bounded("integer", -NeonStrokeLibrary.MaxShadowOffsetPx, NeonStrokeLibrary.MaxShadowOffsetPx,
                        NeonStrokeLibrary.DefaultShadowOffsetY,
                        "comicDropShadow: vertical displacement along the layer's own y axis, positive downward."),
                    ["opacity"] = Bounded("number", NeonStrokeLibrary.MinShadowOpacity, NeonStrokeLibrary.MaxShadowOpacity,
                        NeonStrokeLibrary.DefaultShadowOpacity,
                        "comicDropShadow: opacity of the flat stamp; 0.85 keeps the plate faintly visible through it."),
                    ["color"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["description"] = "Optional straight sRGB ink. Defaults to cobalt blue for stickerOutline, neon cyan for "
                            + "neonOuterGlow and near black for comicDropShadow.",
                        ["properties"] = new JsonObject
                        {
                            ["red"] = Bounded("number", 0, 1, .5, "Red channel."),
                            ["green"] = Bounded("number", 0, 1, .5, "Green channel."),
                            ["blue"] = Bounded("number", 0, 1, .5, "Blue channel."),
                            ["alpha"] = Bounded("number", 0, 1, 1, "The color's own alpha; it multiplies the finish."),
                        },
                        ["required"] = new JsonArray("red", "green", "blue"),
                        ["additionalProperties"] = false,
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False builds and validates the finish but writes nothing, so a client can inspect "
                            + "the reply before committing.",
                    },
                },
                ["required"] = new JsonArray("projectPath", "effect", "targetLayerId"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Runs the tool. The package is read, the finish is applied to a fork of the document, the manifest
    /// is validated, and (unless <c>save</c> is false) the package is written atomically against the
    /// digest it carried before it was read. Every refusal happens before the document is touched, so a
    /// failed call leaves the project exactly as it was.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing, malformed, names an unknown effect or
    /// an unknown layer, or the library refused the canvas, the color or the color's reach.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the resulting manifest is invalid.</exception>
    /// <exception cref="IOException">The package cannot be read or written.</exception>
    public static async Task<JsonObject> CallNeonStrokeAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadNeonStrokeString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to add the finish to.");
        string requested = ReadNeonStrokeString(arguments, "effect")
            ?? throw new ArgumentException("Pass an effect: " + string.Join(", ", NeonStrokeLibrary.EffectNames) + ".");
        string effect = NeonStrokeEffectName(requested)
            ?? throw new ArgumentException($"'{requested}' is not a neon stroke effect; use "
                + string.Join(", ", NeonStrokeLibrary.EffectNames) + ".");
        string targetText = ReadNeonStrokeString(arguments, "targetLayerId")
            ?? throw new ArgumentException("Pass targetLayerId: the UUID of the cutout layer to grow the finish from.");
        if (!Guid.TryParse(targetText, out var targetLayerId))
            throw new ArgumentException($"'{targetText}' is not a layer UUID; read one from get_project_state.");
        bool save = ReadNeonStrokeFlag(arguments, "save", true);
        var color = ReadNeonStrokeColor(arguments, "color");

        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");

        // Capture the package before reading it: a writer racing this call makes the save refuse rather
        // than overwrite their manifest.
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        var snapshot = await ProjectStore.LoadAsync(projectPath).ConfigureAwait(false);
        if (snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == targetLayerId) is not { } target)
            throw new ArgumentException($"No layer {ProjectValidator.Uuid(targetLayerId)} is in {projectPath}. "
                + "Read an existing layer UUID from get_project_state.");
        var document = new EditorDocument(snapshot);

        int strokeWidth = NeonStrokeLibrary.DefaultStrokeWidthPx, radius = NeonStrokeLibrary.DefaultGlowRadiusPx;
        double intensity = NeonStrokeLibrary.DefaultGlowIntensity;
        int offsetX = NeonStrokeLibrary.DefaultShadowOffsetX, offsetY = NeonStrokeLibrary.DefaultShadowOffsetY;
        double opacity = NeonStrokeLibrary.DefaultShadowOpacity;
        ProjectLayerRecord? created;
        if (effect == "stickerOutline")
        {
            strokeWidth = ReadNeonStrokeInteger(arguments, "strokeWidth", NeonStrokeLibrary.DefaultStrokeWidthPx);
            created = NeonStrokeLibrary.ApplyStickerOutline(document, targetLayerId, strokeWidth, color);
        }
        else if (effect == "neonOuterGlow")
        {
            radius = ReadNeonStrokeInteger(arguments, "radius", NeonStrokeLibrary.DefaultGlowRadiusPx);
            intensity = ReadNeonStrokeNumber(arguments, "intensity", NeonStrokeLibrary.DefaultGlowIntensity);
            created = NeonStrokeLibrary.ApplyNeonOuterGlow(document, targetLayerId, radius, color, intensity);
        }
        else
        {
            offsetX = ReadNeonStrokeInteger(arguments, "offsetX", NeonStrokeLibrary.DefaultShadowOffsetX);
            offsetY = ReadNeonStrokeInteger(arguments, "offsetY", NeonStrokeLibrary.DefaultShadowOffsetY);
            opacity = ReadNeonStrokeNumber(arguments, "opacity", NeonStrokeLibrary.DefaultShadowOpacity);
            created = NeonStrokeLibrary.ApplyComicDropShadow(document, targetLayerId, offsetX, offsetY, color, opacity);
        }
        if (created is null)
            throw new ArgumentException($"The {effect} finish was refused and nothing was written: {NeonStrokeRefusal(effect)}");

        var applied = document.Snapshot;
        // The library already validated the fork it wrote; this is the same gate the save uses, kept
        // explicit because a package on disk must never describe an invalid manifest.
        ProjectValidator.Validate(applied.Manifest);

        var stack = applied.Manifest.Layers;
        int createdIndex = stack.IndexOf(stack.First(layer => layer.Id == created.Id));
        int targetIndex = stack.IndexOf(stack.First(layer => layer.Id == targetLayerId));
        var surface = applied.Images.TryGetValue(created.Id, out var pixels) ? pixels : null;
        if (save)
        {
            // Everything the package already held is still on disk with these bytes; only the finish's
            // own new PNG has to be encoded. Passing the new file here instead (as rewritten) would skip
            // exactly the asset the manifest is about to name.
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }
            await ProjectStore.SaveAsync(applied, projectPath, unchanged, cancellation: default, expectedDiskDigest: digest)
                .ConfigureAwait(false);
        }

        var result = new JsonObject
        {
            ["tool"] = NeonStrokeToolName,
            ["effect"] = effect,
            ["projectPath"] = projectPath,
            ["targetLayerId"] = ProjectValidator.Uuid(target.Id),
            ["targetLayerName"] = target.Name,
            ["createdLayerId"] = ProjectValidator.Uuid(created.Id),
            ["createdLayerName"] = created.Name,
            ["stackIndex"] = createdIndex,
            ["targetIndex"] = targetIndex,
            ["belowTarget"] = createdIndex == targetIndex - 1,
            ["surface"] = new JsonObject
            {
                ["width"] = surface?.Width ?? 0,
                ["height"] = surface?.Height ?? 0,
                ["originX"] = Math.Round(created.Transform.Origin.X, 3),
                ["originY"] = Math.Round(created.Transform.Origin.Y, 3),
                ["rotation"] = Math.Round(created.Transform.Rotation, 3),
            },
            ["settings"] = new JsonObject
            {
                ["strokeWidth"] = effect == "stickerOutline" ? strokeWidth : 0,
                ["radius"] = effect == "neonOuterGlow" ? radius : 0,
                ["intensity"] = effect == "neonOuterGlow" ? Math.Round(intensity, 4) : 0,
                ["offsetX"] = effect == "comicDropShadow" ? offsetX : 0,
                ["offsetY"] = effect == "comicDropShadow" ? offsetY : 0,
                ["opacity"] = effect == "comicDropShadow" ? Math.Round(opacity, 4) : 0,
                ["color"] = new JsonObject
                {
                    ["red"] = Math.Round((color ?? DefaultInk(effect)).Red, 4),
                    ["green"] = Math.Round((color ?? DefaultInk(effect)).Green, 4),
                    ["blue"] = Math.Round((color ?? DefaultInk(effect)).Blue, 4),
                    ["alpha"] = Math.Round((color ?? DefaultInk(effect)).Alpha, 4),
                },
            },
            ["layerCount"] = stack.Count,
            ["canvas"] = new JsonObject { ["width"] = applied.Manifest.Width, ["height"] = applied.Manifest.Height },
            ["saved"] = save,
            ["note"] = save
                ? "Saved atomically with the package digest guard. The new layer sits directly below the target and carries the "
                    + "target's clip and keys. Reopen the project in the editor if it is open with unsaved changes."
                : "Dry run: the finish was generated and the manifest validated, but nothing was written.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.ToJsonString() }),
        };
    }

    /// <summary>The ink a finish uses when the caller sends no color.</summary>
    private static ColorRgba DefaultInk(string effect) => effect switch
    {
        "stickerOutline" => NeonStrokeLibrary.DefaultStickerColor,
        "neonOuterGlow" => NeonStrokeLibrary.DefaultGlowColor,
        _ => NeonStrokeLibrary.DefaultShadowColor,
    };

    /// <summary>The canonical effect name, or <see langword="null"/> when the text names no finish.</summary>
    private static string? NeonStrokeEffectName(string? effect) => effect?.Trim().ToLowerInvariant() switch
    {
        "stickeroutline" or "sticker" or "outline" or "contour" or "sticker-contour" => "stickerOutline",
        "neonouterglow" or "neonglow" or "glow" or "outerglow" or "halo" or "neon" => "neonOuterGlow",
        "comicdropshadow" or "dropshadow" or "shadow" or "comicshadow" or "drop-shadow" => "comicDropShadow",
        _ => null,
    };

    /// <summary>The exact limits a refused call broke, so the client can fix the arguments in one round.</summary>
    private static string NeonStrokeRefusal(string effect) => effect switch
    {
        "stickerOutline" =>
            $"the layer must exist, must not be a folder or an adjustment layer, and must have both a silhouette and a "
            + $"transparent region; strokeWidth {NeonStrokeLibrary.MinStrokeWidthPx}–{NeonStrokeLibrary.MaxStrokeWidthPx} layer "
            + "pixels, every color channel from 0 to 1, and the grown surface must fit the document pixel budget.",
        "neonOuterGlow" =>
            $"the layer must exist, must not be a folder or an adjustment layer, and must have both a silhouette and a "
            + $"transparent region; radius {NeonStrokeLibrary.MinGlowRadiusPx}–{NeonStrokeLibrary.MaxGlowRadiusPx} layer pixels, "
            + $"intensity {NeonStrokeLibrary.MinGlowIntensity}–{NeonStrokeLibrary.MaxGlowIntensity}, every color channel from 0 to "
            + "1, and the grown surface must fit the document pixel budget.",
        _ =>
            $"the layer must exist, must not be a folder or an adjustment layer, and must have a silhouette; offsetX and offsetY "
            + $"-{NeonStrokeLibrary.MaxShadowOffsetPx} through {NeonStrokeLibrary.MaxShadowOffsetPx} layer pixels, opacity "
            + $"{NeonStrokeLibrary.MinShadowOpacity}–{NeonStrokeLibrary.MaxShadowOpacity}, every color channel from 0 to 1, and "
            + "the grown surface must fit the document pixel budget.",
    };

    private static string? ReadNeonStrokeString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text;
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadNeonStrokeInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 12.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && double.IsFinite(number) && Math.Abs(number - Math.Round(number)) < 1e-9)
                return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadNeonStrokeNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number) && double.IsFinite(number)) return number;
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide)) return wide;
        }
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadNeonStrokeFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    /// <summary>The optional sRGB ink: all three channels, and an alpha when the client sends one.</summary>
    private static ColorRgba? ReadNeonStrokeColor(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is not JsonObject color
            || !TryReadNeonStrokeChannel(color["red"], out double red)
            || !TryReadNeonStrokeChannel(color["green"], out double green)
            || !TryReadNeonStrokeChannel(color["blue"], out double blue))
            throw new ArgumentException($"'{name}' must be an object with red, green and blue channels from 0 to 1.");
        double alpha = 1;
        if (color["alpha"] is { } alphaNode && !TryReadNeonStrokeChannel(alphaNode, out alpha))
            throw new ArgumentException($"'{name}.alpha' must be a channel from 0 to 1.");
        return new ColorRgba(red, green, blue, alpha);
    }

    /// <summary>One 0–1 color channel, accepting the integer spelling a client may send for 0 or 1.</summary>
    private static bool TryReadNeonStrokeChannel(JsonNode? node, out double channel)
    {
        channel = 0;
        if (node is not JsonValue value) return false;
        if (value.TryGetValue(out double number)) channel = number;
        else if (value.TryGetValue(out int integer)) channel = integer;
        else if (value.TryGetValue(out long wide)) channel = wide;
        else return false;
        return double.IsFinite(channel) && channel is >= 0 and <= 1;
    }
}
