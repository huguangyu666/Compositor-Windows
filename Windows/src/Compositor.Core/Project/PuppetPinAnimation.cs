using System.Buffers.Binary;

namespace Compositor.Core;

public sealed record PuppetPinKey
{
    public int Frame { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double Rotation { get; init; }
    public double Scale { get; init; } = 1;
    public string Interpolation { get; init; } = "smooth";
}

public sealed class PuppetPin
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Pin";
    public string Kind { get; set; } = "position";
    public double X { get; set; }
    public double Y { get; set; }
    public int Vertex { get; set; } = -1;
    public List<PuppetPinKey> Keys { get; set; } = [];
    public PuppetPin Clone() => new() { Id = Id, Name = Name, Kind = Kind, X = X, Y = Y, Vertex = Vertex, Keys = [.. Keys] };
}

/// <summary>Independent two-bone IK constraint referencing source pins.</summary>
public sealed class PuppetBoneChain
{
    public string Name { get; set; } = "Bone chain";
    public Guid RootId { get; set; }
    public Guid JointId { get; set; }
    public Guid TipId { get; set; }
    public int BendSide { get; set; } = 1;
    public PuppetBoneChain Clone() => new(){Name=Name,RootId=RootId,JointId=JointId,TipId=TipId,BendSide=BendSide};
}

/// <summary>Source handles, bounded biharmonic binding and independently editable local-frame keys.</summary>
public sealed class PuppetPinAnimation
{
    public int FramesPerSecond { get; set; } = 24;
    public int DurationFrames { get; set; } = 120;
    public bool Loop { get; set; }
    public List<PuppetPin> Pins { get; set; } = [];
    public List<PuppetBoneChain> BoneChains { get; set; } = [];
    /// <summary>Vertex-major little-endian float32. Uncontrolled disconnected regions have zero rows.</summary>
    public byte[] Weights { get; set; } = [];
    public PuppetPinAnimation Clone() => new() { FramesPerSecond = FramesPerSecond, DurationFrames = DurationFrames, Loop = Loop,
        Pins = Pins.Select(pin => pin.Clone()).ToList(), BoneChains=BoneChains.Select(chain=>chain.Clone()).ToList(), Weights = [.. Weights] };
    internal float Weight(int vertex, int pin) => BinaryPrimitives.ReadSingleLittleEndian(Weights.AsSpan((vertex * Pins.Count + pin) * 4, 4));

    internal bool IsValidFor(MeshAnimationClip mesh)
    {
        int count = mesh.Vertices.Length / 2;
        if (FramesPerSecond is < 1 or > 120 || DurationFrames is < 2 or > 600 || Pins is null || Pins.Count is < 1 or > 32
            || Weights is null || Weights.Length != (long)count * Pins.Count * 4
            || Math.Abs(mesh.CycleSeconds - (double)DurationFrames / FramesPerSecond) > .00001) return false;
        var ids = new HashSet<Guid>(); var handles = new HashSet<int>(); int keys = 0;
        for (int p = 0; p < Pins.Count; p++)
        {
            var pin = Pins[p];
            if (pin is null || pin.Id == Guid.Empty || !ids.Add(pin.Id) || string.IsNullOrWhiteSpace(pin.Name) || pin.Name.Length > 128
                || pin.Kind is not ("position" or "advanced" or "fixed") || pin.Vertex < 0 || pin.Vertex >= count || !handles.Add(pin.Vertex)
                || !double.IsFinite(pin.X) || !double.IsFinite(pin.Y) || pin.X < 0 || pin.Y < 0 || pin.X >= mesh.Width || pin.Y >= mesh.Height
                || Math.Abs(mesh.Vertices[pin.Vertex * 2] - pin.X) > .01 || Math.Abs(mesh.Vertices[pin.Vertex * 2 + 1] - pin.Y) > .01
                || pin.Keys is null || (keys += pin.Keys.Count) > 4096 || pin.Kind == "fixed" && pin.Keys.Count != 0) return false;
            int previous = -1;
            foreach (var key in pin.Keys)
            {
                if (key is null || key.Frame <= previous || key.Frame >= DurationFrames || !double.IsFinite(key.X) || !double.IsFinite(key.Y)
                    || Math.Abs(key.X) > 1_000_000 || Math.Abs(key.Y) > 1_000_000 || !double.IsFinite(key.Rotation) || Math.Abs(key.Rotation) > 3600
                    || !double.IsFinite(key.Scale) || key.Scale is < .25 or > 4 || key.Interpolation is not ("linear" or "smooth" or "hold")
                    || pin.Kind == "position" && (key.Rotation != 0 || key.Scale != 1)) return false;
                previous = key.Frame;
            }
            for (int other = 0; other < Pins.Count; other++) if (Math.Abs(Weight(pin.Vertex, other) - (p == other ? 1 : 0)) > .0001) return false;
        }
        for (int v = 0; v < count; v++)
        {
            double sum = 0;
            for (int p = 0; p < Pins.Count; p++) { float w = Weight(v, p); if (!float.IsFinite(w) || w < 0 || w > 1.00001) return false; sum += w; }
            if (sum != 0 && Math.Abs(sum - 1) > .0001) return false;
        }
        return PuppetSkeleton.IsValid(this);
    }
}
