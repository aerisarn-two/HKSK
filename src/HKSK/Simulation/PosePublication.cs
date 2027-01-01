using System.Numerics;
using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>Two dense generator outputs at the BCC7E0 publication boundary.
/// Weights are the current and previous interpolation fractions (+230/+234).
/// Pose contains exactly the locals written to the character on this pass.</summary>
public sealed record PosePublication(GeneratorPose Pose, WorldPublication World,
    Vector2 Weights, bool Interpolated)
{
    /// <summary>Offsets are the two wrapper time offsets after scheduling.
    /// Older/newer are selected by buffer identity (+228/+220), not offset
    /// order. Enabled means a positive pose-track onFraction.</summary>
    public static PosePublication Publish(BoneTransform character, GeneratorPose older, GeneratorPose newer,
        Vector2 offsets, int requested, Vector2 weights = default, bool olderEnabled = true, bool newerEnabled = true)
    {
        bool blend = AdvanceWeights(offsets, requested, ref weights, olderEnabled && newerEnabled);
        Validate(newer);
        GeneratorPose pose;
        if (blend)
        {
            Validate(older);
            pose = Blend(older, newer, weights.X, requested);
        }
        else
        {
            // BCCCDE copies the full current track on a nonzero request.
            // BCCD00 skips the pose and both weight writes, but sends the event.
            pose = newer with { Local = requested == 0 ? [] : newer.Local.ToArray() };
        }
        return new(pose, WorldPublication.Publish(character, pose.World), weights, blend);
    }

    internal static GeneratorPose Blend(GeneratorPose older, GeneratorPose newer, float t, int requested)
    {
        int count = Math.Min(requested, Math.Min(older.Local.Length, newer.Local.Length));
        var local = new BoneTransform[count];
        for (int i = 0; i < count; i++)
            local[i] = MotionClip.Blend(older.Local[i], newer.Local[i], t);
        return new(GeneratorBlend.BlendRoot(older.World, newer.World, t),
            GeneratorBlend.BlendRoot(older.Extracted, newer.Extracted, t), local);
    }

    // Both positive-count paths update the weights before testing BCAE00's result.
    internal static bool AdvanceWeights(Vector2 offsets, int requested, ref Vector2 weights, bool enabled)
    {
        if (requested is < 0 or > short.MaxValue || !float.IsFinite(offsets.X) || !float.IsFinite(offsets.Y))
            throw new ArgumentException("Expected finite time offsets and a valid pose count.");
        if (requested == 0) return false;
        float low = Math.Min(offsets.X, offsets.Y), high = Math.Max(offsets.X, offsets.Y);
        bool blend = enabled && low < 0 && high >= 0;
        // BCC95C divides before subtracting. An exact zero weight can still blend.
        weights = blend ? new(1 - high / (high - low), weights.X) : new(1, 0);
        return blend;
    }

    private static void Validate(GeneratorPose pose)
    {
        if (pose.Additive || pose.Valid != null || pose.Local.Length > short.MaxValue ||
            !WorldPublication.Uniform(pose.World.Scale))
            throw new NotSupportedException("Expected dense normal outputs with a positive uniform world scale.");
    }
}
