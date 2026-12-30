using System.Numerics;
using HKFBX.Model;
using HKX2;

namespace HKSK.Simulation;

public readonly record struct TwistSample(string Modifier, float Degrees);

/// <summary>Resolved hkbTwistModifier chain for a dense local pose. Apply with
/// the angle copied during generation, before blending the owning branch.</summary>
public sealed class Twist
{
    private readonly int[] chain, ancestors;
    private readonly int count;
    private readonly Vector3 axis;
    private readonly bool model, ramp, additive;
    public ReadOnlySpan<int> Chain => chain;
    public ReadOnlySpan<int> Ancestors => ancestors;

    public Twist(Skeleton rig, hkbTwistModifier node)
    {
        count = rig.Count;
        int start = node.m_startBoneIndex, end = node.m_endBoneIndex;
        var a = node.m_axisOfRotation;
        axis = new(a.X, a.Y, a.Z);
        if (node.m_setAngleMethod is not (0 or 1) || node.m_rotationAxisCoordinates is not (0 or 1) ||
            !float.IsFinite(axis.LengthSquared()) || axis.LengthSquared() == 0)
            throw new NotSupportedException($"Invalid twist settings on {node.m_name}.");
        model = node.m_rotationAxisCoordinates == (sbyte)RotationAxisCoordinates.ROTATION_AXIS_IN_MODEL_COORDINATES;
        ramp = node.m_setAngleMethod == (sbyte)SetAngleMethod.RAMPED;
        additive = node.m_isAdditive;
        chain = ancestors = [];
        if (start < 0 || end < 0) return;
        if (start >= count || end >= count)
            throw new InvalidDataException($"Twist bones outside {rig.Name}: {start}..{end}.");
        int Parent(int i)
        {
            int p = rig.Bones[i].ParentIndex;
            if (p < -1 || p >= i) throw new InvalidDataException($"Invalid parent of bone {i}.");
            return p;
        }
        // BF2613 stops at bone zero even if start is on a different branch.
        // BF26AA appends start, then BF2700 reverses the temporary array.
        List<int> bones = [];
        int bone = end;
        while (bone > 0 && bone != start)
        {
            bones.Add(bone);
            bone = Parent(bone);
        }
        if (bone < 0) return;
        bones.Add(start);
        bones.Reverse();
        chain = bones.ToArray();
        bones.Clear();
        for (int i = Parent(start); i >= 0; i = Parent(i)) bones.Add(i);
        ancestors = bones.ToArray();
    }

    public void Apply(Span<BoneTransform> pose, float degrees)
    {
        if (pose.Length != count || !float.IsFinite(degrees))
            throw new ArgumentException("Expected a complete pose and finite twist angle.");
        if (chain.Length == 0) return;
        var parent = Quaternion.Identity;
        if (model) foreach (int i in ancestors) parent = pose[i].Rotation * parent;
        float inverse = 1f / chain.Length;
        float angle = degrees * (MathF.PI / 180f) * inverse;
        if (ramp) angle *= inverse * 2;
        for (int j = 0; j < chain.Length; j++)
        {
            // B29992 divides the running value, not the original angle.
            if (ramp) angle /= j + .5f;
            var direction = model ? Vector3.Normalize(Vector3.Transform(axis, Quaternion.Conjugate(parent))) : axis;
            var q = Quaternion.CreateFromAxisAngle(direction, angle);
            ref var bone = ref pose[chain[j]];
            if (additive) q *= bone.Rotation;
            bone = bone with { Rotation = q };
            if (model) parent *= q;
        }
    }
}
