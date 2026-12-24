using System.Buffers.Binary;

namespace Compositor.Core;

/// <summary>
/// Builds the control mesh that puppet pin animation needs and ships the four one-step performance
/// presets the motion panel offers. Every preset is a single Undo step because it binds the mesh
/// through <see cref="EditorDocument.SetPuppetPinAnimation"/>, and every one is refused instead of
/// written when the layer cannot take pins or the authored offsets would fold a triangle.
/// </summary>
public static class PuppetPresetLibrary
{
    /// <summary>Inverse-distance falloff is regularized by this fraction of the shorter layer side, which
    /// keeps the weight gradient finite at a handle without flattening the whole field.</summary>
    private const double WeightRegularization = .01;

    private const int MaxPins = 32;
    private const int MaxKeys = 4096;
    private const int MaxGridLines = 64;
    private const double MaxOffset = 1_000_000;

    /// <summary>Preset amplitudes shrink through these steps until the motion no longer folds a triangle,
    /// so a small layer still animates instead of silently dropping the edit.</summary>
    private static readonly double[] SafetyScales = [1, .6, .36, .216];

    private const int FallbackFramesPerSecond = 24;

    /// <summary>
    /// Triangulates a regular <paramref name="cols"/> by <paramref name="rows"/> control grid over the layer and
    /// binds one pin per spec with smooth normalized inverse-distance (Shepard) weights. Each pin sits on a grid
    /// vertex and that vertex carries the exact Kronecker-delta row the format requires — weight 1 for its own pin
    /// and 0 for every other — which is what lets a handle drag its neighborhood rigidly instead of averaging it.
    /// Offsets are authored in layer pixels relative to the handle, and keys keep the smooth interpolation the
    /// deformer samples.
    /// The returned clip is structurally valid for any accepted specification; run
    /// <see cref="MeshAnimationClip.Validate"/> to confirm that the authored offsets do not fold a triangle at
    /// this layer size. Every preset below does exactly that before it binds anything.
    /// </summary>
    /// <param name="width">Layer width in pixels; the clip must match the bound image exactly.</param>
    /// <param name="height">Layer height in pixels.</param>
    /// <param name="durationFrames">Clip length in frames, 2 to 600.</param>
    /// <param name="fps">Clip frame rate, 1 to 120. <see cref="MeshAnimationClip.CycleSeconds"/> is derived from it.</param>
    /// <param name="pinSpecs">Unit coordinates per pin plus their frame-indexed pixel offsets. Keys must be ordered
    /// and inside the clip; a spec without keys is a fixed anchor.</param>
    /// <param name="cols">Grid columns; the default 14 gives roughly 18-pixel cells on a 256-pixel layer.</param>
    /// <param name="rows">Grid rows; the default 8 gives roughly 32-pixel cells on a 256-pixel layer.</param>
    public static MeshAnimationClip BuildGridMesh(int width, int height, int durationFrames, int fps,
        IReadOnlyList<(string Name, double Nx, double Ny, IReadOnlyList<(int Frame, double Dx, double Dy)> Keys)> pinSpecs,
        int cols = 14, int rows = 8)
    {
        ArgumentNullException.ThrowIfNull(pinSpecs);
        if (width is < 1 or > Limits.MaxSide) throw new ArgumentOutOfRangeException(nameof(width), width, "The layer width is outside the supported range.");
        if (height is < 1 or > Limits.MaxSide) throw new ArgumentOutOfRangeException(nameof(height), height, "The layer height is outside the supported range.");
        if ((long)width * height > Limits.MaxSurfacePixels) throw new ArgumentOutOfRangeException(nameof(width), "The layer is larger than the pixel budget.");
        if (durationFrames is < 2 or > 600) throw new ArgumentOutOfRangeException(nameof(durationFrames), durationFrames, "The clip must last 2 to 600 frames.");
        if (fps is < 1 or > 120) throw new ArgumentOutOfRangeException(nameof(fps), fps, "The clip frame rate must be 1 to 120.");
        if (cols is < 1 or > MaxGridLines) throw new ArgumentOutOfRangeException(nameof(cols), cols, "The grid needs 1 to 64 columns.");
        if (rows is < 1 or > MaxGridLines) throw new ArgumentOutOfRangeException(nameof(rows), rows, "The grid needs 1 to 64 rows.");
        if (pinSpecs.Count is < 1 or > MaxPins) throw new ArgumentException("Use between 1 and 32 pins.", nameof(pinSpecs));

        int columns = cols + 1, lineCount = rows + 1, vertexCount = columns * lineCount;
        var vertices = new float[vertexCount * 2];
        for (int row = 0; row < lineCount; row++)
            for (int column = 0; column < columns; column++)
            {
                int vertex = row * columns + column;
                vertices[vertex * 2] = (float)(width * (double)column / cols);
                vertices[vertex * 2 + 1] = (float)(height * (double)row / rows);
            }

        // Two triangles per cell, all wound the same way so the rest cross products share one sign.
        var triangles = new int[cols * rows * 6];
        int face = 0;
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < cols; column++)
            {
                int corner = row * columns + column, right = corner + 1;
                int below = corner + columns, diagonal = below + 1;
                triangles[face++] = corner; triangles[face++] = right; triangles[face++] = diagonal;
                triangles[face++] = corner; triangles[face++] = diagonal; triangles[face++] = below;
            }

        var handles = new bool[vertexCount];
        var pins = new List<PuppetPin>(pinSpecs.Count);
        var handlePin = new int[vertexCount];
        Array.Fill(handlePin, -1);
        int totalKeys = 0;
        foreach (var spec in pinSpecs)
        {
            string name = spec.Name?.Trim() ?? "";
            if (name.Length is < 1 or > 128) throw new ArgumentException("Every pin needs a name of 1 to 128 characters.", nameof(pinSpecs));
            if (!double.IsFinite(spec.Nx) || !double.IsFinite(spec.Ny) || spec.Nx is < 0 or > 1 || spec.Ny is < 0 or > 1)
                throw new ArgumentException($"Pin '{name}' needs finite unit coordinates between 0 and 1.", nameof(pinSpecs));

            // Positions are strictly inside the layer: the format rejects a handle on the right or bottom border,
            // so an edge request snaps to the last interior grid line.
            int column = Math.Clamp((int)Math.Round(spec.Nx * cols), 0, Math.Max(0, cols - 1));
            int row = Math.Clamp((int)Math.Round(spec.Ny * rows), 0, Math.Max(0, rows - 1));
            int handle = NearestFreeHandle(handles, column, row, cols, rows);
            if (handle < 0) throw new ArgumentException("The grid has fewer free vertices than pins.", nameof(pinSpecs));
            handles[handle] = true;
            handlePin[handle] = pins.Count;

            float handleX = vertices[handle * 2], handleY = vertices[handle * 2 + 1];
            var keys = new List<PuppetPinKey>();
            var keySpecs = spec.Keys ?? Array.Empty<(int Frame, double Dx, double Dy)>();
            int previous = -1;
            foreach (var key in keySpecs)
            {
                if (key.Frame <= previous)
                    throw new ArgumentException($"Pin '{name}' keys must be written in strictly increasing frame order.", nameof(pinSpecs));
                if (key.Frame < 0 || key.Frame >= durationFrames)
                    throw new ArgumentException($"Pin '{name}' key frame {key.Frame} is outside the {durationFrames}-frame clip.", nameof(pinSpecs));
                double x = handleX + key.Dx, y = handleY + key.Dy;
                if (!double.IsFinite(x) || !double.IsFinite(y) || Math.Abs(x) > MaxOffset || Math.Abs(y) > MaxOffset)
                    throw new ArgumentException($"Pin '{name}' offsets must be finite and bounded.", nameof(pinSpecs));
                keys.Add(new PuppetPinKey { Frame = key.Frame, X = x, Y = y });
                previous = key.Frame;
            }
            if ((totalKeys += keys.Count) > MaxKeys)
                throw new ArgumentException($"The clip stores at most {MaxKeys} keys.", nameof(pinSpecs));

            pins.Add(new PuppetPin
            {
                Name = name, Kind = "position", X = handleX, Y = handleY, Vertex = handle, Keys = keys,
            });
        }

        double regularization = Math.Max(1e-6, WeightRegularization * Math.Min(width, height));
        double epsilon = regularization * regularization;
        var weights = new byte[vertexCount * pinSpecs.Count * 4];
        var falloff = new double[pinSpecs.Count];
        var share = new float[pinSpecs.Count];
        for (int vertex = 0; vertex < vertexCount; vertex++)
        {
            int offset = vertex * pinSpecs.Count * 4;
            if (handlePin[vertex] >= 0)
            {
                for (int pin = 0; pin < pinSpecs.Count; pin++)
                    BinaryPrimitives.WriteSingleLittleEndian(weights.AsSpan(offset + pin * 4), pin == handlePin[vertex] ? 1f : 0f);
                continue;
            }

            double x = vertices[vertex * 2], y = vertices[vertex * 2 + 1], total = 0;
            for (int pin = 0; pin < pinSpecs.Count; pin++)
            {
                double dx = x - pins[pin].X, dy = y - pins[pin].Y;
                falloff[pin] = 1 / (dx * dx + dy * dy + epsilon);
                total += falloff[pin];
            }

            double sum = 0;
            int largest = 0;
            for (int pin = 0; pin < pinSpecs.Count; pin++)
            {
                share[pin] = (float)(falloff[pin] / total);
                sum += share[pin];
                if (share[pin] > share[largest]) largest = pin;
            }
            share[largest] += (float)(1 - sum); // Store a float row that still sums to 1 after quantization.
            for (int pin = 0; pin < pinSpecs.Count; pin++)
                BinaryPrimitives.WriteSingleLittleEndian(weights.AsSpan(offset + pin * 4), Math.Clamp(share[pin], 0f, 1f));
        }

        // Baked poses mirror the rest pose. MeshAnimationRenderer always prefers the pin animation, so baking the
        // same motion twice would only double the manifest bytes and risk a stale pose winning after a fallback.
        var poses = new byte[2 * vertices.Length * 4];
        for (int coordinate = 0; coordinate < vertices.Length; coordinate++)
            BinaryPrimitives.WriteSingleLittleEndian(poses.AsSpan(coordinate * 4), vertices[coordinate]);
        Array.Copy(poses, 0, poses, vertices.Length * 4, vertices.Length * 4);

        return new MeshAnimationClip
        {
            Width = width,
            Height = height,
            CycleSeconds = durationFrames / (double)fps,
            Vertices = vertices,
            Triangles = triangles,
            PinnedVertices = [],
            PoseCount = 2,
            Poses = poses,
            PinAnimation = new PuppetPinAnimation
            {
                FramesPerSecond = fps,
                DurationFrames = durationFrames,
                Loop = false,
                Pins = pins,
                Weights = weights,
            },
        };
    }

    /// <summary>
    /// Chest and shoulders rise and fall over the clip while the waist and hips hold, with a gentle head bob on
    /// the same crest. Subtle by design: the default 16 pixels reads as breath, not as a lunge.
    /// </summary>
    public static bool ApplyHeroBreathing(EditorDocument doc, Guid layerId, int startFrame = 0, int durationFrames = 120, double amplitude = 16)
    {
        if (!double.IsFinite(amplitude) || amplitude is < 1 or > 400) return false;
        return Apply(doc, layerId, startFrame, durationFrames, (first, last) =>
        {
            int crest = first + (last - first) / 2;

            // A breath is one swell: rest, crest, rest. Positive Y is down, so a rise is a negative offset.
            (int Frame, double Dx, double Dy)[] breath(double dx, double dy) =>
                Keys((first, 0, 0), (crest, dx, dy), (last, 0, 0));

            return
            [
                new("Chest", .50, .42, breath(0, -amplitude)),
                new("Left shoulder", .34, .36, breath(-amplitude * .15, -amplitude * .60)),
                new("Right shoulder", .66, .36, breath(amplitude * .15, -amplitude * .60)),
                new("Head", .50, .16, breath(0, -amplitude * .35)),
                new("Waist", .50, .74, []),
                new("Left hip", .40, .96, []),
                new("Right hip", .60, .96, []),
            ];
        });
    }

    /// <summary>
    /// Anchors the torso and hips and raises both hands steeply upward, elbows following halfway so the arms bend
    /// instead of stretching. Reaches the crest at <paramref name="peakFrame"/> and settles back to rest.
    /// </summary>
    public static bool ApplyArmRaise(EditorDocument doc, Guid layerId, int startFrame = 0, int peakFrame = 24, int durationFrames = 120, double liftPx = 72)
    {
        if (!double.IsFinite(liftPx) || liftPx is < 1 or > 400) return false;
        return Apply(doc, layerId, startFrame, durationFrames, (first, last) =>
        {
            int peak = Math.Clamp(peakFrame, first, last);
            (int Frame, double Dx, double Dy)[] reach(double dx, double dy) =>
                Keys((first, 0, 0), (peak, dx, dy), (last, 0, 0));

            return
            [
                new("Left hand", .14, .56, reach(-liftPx * .10, -liftPx)),
                new("Right hand", .86, .56, reach(liftPx * .10, -liftPx)),
                new("Left elbow", .26, .44, reach(-liftPx * .05, -liftPx * .50)),
                new("Right elbow", .74, .44, reach(liftPx * .05, -liftPx * .50)),
                new("Head", .50, .30, reach(0, -liftPx * .08)),
                new("Torso", .50, .58, []),
                new("Hips", .50, .80, []),
            ];
        });
    }

    /// <summary>
    /// Squints the brows and cheeks down onto the eyes, then snaps them wide open <paramref name="snapFrame"/>
    /// frames later and eases back to rest. The nose and chin anchor the face so the snap reads on the eyes only.
    /// </summary>
    public static bool ApplyEyeWidenSnap(EditorDocument doc, Guid layerId, int squintFrame = 0, int snapFrame = 8, int durationFrames = 60, double intensity = 24)
    {
        if (!double.IsFinite(intensity) || intensity is < 1 or > 200) return false;
        return Apply(doc, layerId, squintFrame, durationFrames, (first, last) =>
        {
            int snap = Math.Clamp(snapFrame, first, last);
            (int Frame, double Dx, double Dy)[] snapKeys(double squintX, double squintY, double wideX, double wideY) =>
                Keys((first, squintX, squintY), (snap, wideX, wideY), (last, 0, 0));

            // Squint pulls the brows down and the cheeks up; the widen throws the brows up and outward and drops
            // the cheeks back off the eyes.
            return
            [
                new("Left brow", .40, .30, snapKeys(intensity * .10, intensity * .35, -intensity * .10, -intensity * .50)),
                new("Right brow", .60, .30, snapKeys(-intensity * .10, intensity * .35, intensity * .10, -intensity * .50)),
                new("Left cheek", .38, .42, snapKeys(0, -intensity * .25, 0, intensity * .20)),
                new("Right cheek", .62, .42, snapKeys(0, -intensity * .25, 0, intensity * .20)),
                new("Nose", .50, .54, []),
                new("Chin", .50, .70, []),
            ];
        });
    }

    /// <summary>
    /// Anchors the collar and chest and whips the lower cape in two alternating beats: the corners swing out and up
    /// on the first third and back across on the second, with the cape edges following. <paramref name="amplitude"/>
    /// is the corner travel in pixels.
    /// </summary>
    public static bool ApplyCapeWhip(EditorDocument doc, Guid layerId, int startFrame = 0, int durationFrames = 120, double amplitude = 48)
    {
        if (!double.IsFinite(amplitude) || amplitude is < 1 or > 400) return false;
        return Apply(doc, layerId, startFrame, durationFrames, (first, last) =>
        {
            int span = last - first, out1 = first + span / 3, back = first + 2 * span / 3;

            // Rest, whip out, whip across, settle.
            (int Frame, double Dx, double Dy)[] whip(double outX, double outY, double backX, double backY) =>
                Keys((first, 0, 0), (out1, outX, outY), (back, backX, backY), (last, 0, 0));

            return
            [
                new("Left cape corner", .16, .88, whip(-amplitude, amplitude * .25, amplitude * .45, -amplitude * .55)),
                new("Right cape corner", .84, .88, whip(-amplitude * .45, -amplitude * .55, amplitude, amplitude * .25)),
                new("Left cape edge", .30, .66, whip(-amplitude * .50, amplitude * .10, amplitude * .20, -amplitude * .25)),
                new("Right cape edge", .70, .66, whip(-amplitude * .20, -amplitude * .25, amplitude * .50, amplitude * .10)),
                new("Collar", .50, .24, []),
                new("Chest", .50, .44, []),
            ];
        });
    }

    /// <summary>One pin in a preset: where it sits on the layer in unit coordinates and what it does per frame.</summary>
    private readonly record struct PinPlan(string Name, double Nx, double Ny, (int Frame, double Dx, double Dy)[] Keys);

    /// <summary>
    /// Builds the plan, confirms the result cannot fold, then binds it in a single Undo step. When the requested
    /// amplitude is too large for the layer, the motion is scaled down through <see cref="SafetyScales"/> rather
    /// than written as a folded mesh; the edit is only refused when even the gentlest scale fails.
    /// </summary>
    private static bool Apply(EditorDocument doc, Guid layerId, int startFrame, int durationFrames, Func<int, int, PinPlan[]> layout)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (durationFrames is < 2 or > 600) return false;
        var layer = doc.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId);
        if (layer is null || layer.IsGroupOrFalse || layer.Adjustment is not null || layer.Text is not null
            || layer.Shape is not null || layer.WebScene is not null || layer.ImageFile is null) return false;
        if (!doc.Snapshot.Images.TryGetValue(layerId, out var image)) return false;

        int last = durationFrames - 1;
        int first = Math.Clamp(startFrame, 0, last);
        var plans = layout(first, last);
        int fps = Math.Clamp(doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? FallbackFramesPerSecond, 1, 120);

        foreach (double scale in SafetyScales)
        {
            var specs = new (string Name, double Nx, double Ny, IReadOnlyList<(int Frame, double Dx, double Dy)> Keys)[plans.Length];
            for (int index = 0; index < plans.Length; index++)
            {
                var plan = plans[index];
                var keys = new (int Frame, double Dx, double Dy)[plan.Keys.Length];
                for (int key = 0; key < keys.Length; key++)
                    keys[key] = (plan.Keys[key].Frame, plan.Keys[key].Dx * scale, plan.Keys[key].Dy * scale);
                specs[index] = (plan.Name, plan.Nx, plan.Ny, keys);
            }

            var clip = BuildGridMesh(image.Width, image.Height, durationFrames, fps, specs);
            if (clip.Validate(out _)) return doc.SetPuppetPinAnimation(layerId, clip);
        }
        return false;
    }

    /// <summary>Drops keys that collapse onto the same frame once a clamped window has shortened the clip.</summary>
    private static (int Frame, double Dx, double Dy)[] Keys(params (int Frame, double Dx, double Dy)[] keys)
    {
        var ordered = new List<(int Frame, double Dx, double Dy)>(keys.Length);
        foreach (var key in keys)
            if (key.Frame >= 0 && (ordered.Count == 0 || key.Frame > ordered[^1].Frame)) ordered.Add(key);
        return [.. ordered];
    }

    /// <summary>The nearest grid vertex still free, so two authored pins never share one handle.</summary>
    private static int NearestFreeHandle(bool[] handles, int column, int row, int cols, int rows)
    {
        int columns = cols + 1, best = -1;
        long bestDistance = long.MaxValue;
        for (int candidateRow = 0; candidateRow <= rows; candidateRow++)
            for (int candidateColumn = 0; candidateColumn <= cols; candidateColumn++)
            {
                int vertex = candidateRow * columns + candidateColumn;
                if (handles[vertex]) continue;
                long dx = candidateColumn - column, dy = candidateRow - row, distance = dx * dx + dy * dy;
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                best = vertex;
            }
        return best;
    }
}
