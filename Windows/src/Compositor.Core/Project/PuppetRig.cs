namespace Compositor.Core;

/// <summary>Editable COCO-17 source landmarks and the Puppet Lab motion recipe.</summary>
public sealed class PuppetRig
{
    public string Motion { get; set; } = "gesture";
    public string Arms { get; set; } = "both";
    public double Speed { get; set; } = 1;
    public float[] Joints { get; set; } = new float[51];

    public PuppetRig Clone() => new() { Motion = Motion, Arms = Arms, Speed = Speed, Joints = [.. Joints] };

    public bool IsValidFor(int width, int height)
    {
        if (Motion is not ("gesture" or "greeting" or "jump") || Arms is not ("left" or "right" or "both")
            || Motion == "jump" && Arms != "both" || !double.IsFinite(Speed) || Speed is < .5 or > 2
            || Joints is null || Joints.Length != 51 || Joints.Any(value => !float.IsFinite(value))) return false;
        for (int i = 0; i < 17; i++)
            if (Joints[i * 3 + 2] is < 0 or > 1 || Joints[i * 3 + 2] > 0 &&
                (Joints[i * 3] < 0 || Joints[i * 3] >= width || Joints[i * 3 + 1] < 0 || Joints[i * 3 + 1] >= height)) return false;
        int[] required = Motion == "jump" ? [5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16]
            : Arms == "left" ? [5, 7, 9] : Arms == "right" ? [6, 8, 10] : [5, 6, 7, 8, 9, 10];
        return required.All(index => Joints[index * 3 + 2] >= .65f);
    }
}
