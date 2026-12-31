using System.Numerics;
using HKFBX.Model;
using static HKSK.Simulation.FootPlacement;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Model-space pose at the three joints of a leg.</summary>
public readonly record struct FootLeg(BoneTransform Hip, BoneTransform Knee, BoneTransform Ankle)
{
    /// <summary>AE 57005 position solve followed by the AE 56977 ankle override.
    /// Use the saved local ankle translation, not a difference of model positions.</summary>
    public FootLeg Solve(FootTarget target, Vector3 ankleLocal, Vector3 kneeAxis,
        float minCosine, float maxCosine, float maxDegrees = 0)
    {
        if (!target.Position.HasValue) return this;
        if (Hip.Scale != Vector3.One || Knee.Scale != Vector3.One || Ankle.Scale != Vector3.One)
            throw new NotSupportedException("Expected a unit-scale leg.");
        var bent = Bend(target, kneeAxis, minCosine, maxCosine, maxDegrees);
        var end = Rotate(ankleLocal, bent) + Knee.Translation;
        var hip = AimHip(target, end);

        // 56989 makes the bent knee local before dirtying the descendants.
        // 56999 then rebuilds both model transforms through the new hip.
        var inverse = Quaternion.Conjugate(Hip.Rotation);
        var kneeLocal = Rotate(Knee.Translation, inverse) - Rotate(Hip.Translation, inverse);
        var knee = Multiply(hip, Multiply(inverse, bent));
        var center = Hip.Translation + Rotate(kneeLocal, hip);
        return new(Hip with { Rotation = hip }, Knee with { Translation = center, Rotation = knee },
            Ankle with { Translation = center + Rotate(ankleLocal, knee), Rotation = target.Rotation });
    }

    internal Quaternion AimHip(FootTarget target, Vector3 end)
    {
        var aim = Aim(Unit(end - Hip.Translation), Unit(target.Position!.Value - Hip.Translation), target.Weight);
        return MotionClip.Unit(Multiply(aim, Hip.Rotation));
    }

    internal Quaternion Bend(FootTarget target, Vector3 kneeAxis, float minCosine, float maxCosine, float maxDegrees)
    {
        if (!(minCosine >= -1 && minCosine <= maxCosine && maxCosine <= 1))
            throw new ArgumentOutOfRangeException(nameof(minCosine));
        if (!(Dot(kneeAxis, kneeAxis) > 0) || !float.IsFinite(Dot(kneeAxis, kneeAxis)))
            throw new ArgumentException("Expected a finite nonzero knee axis.", nameof(kneeAxis));

        var upper = Knee.Translation - Hip.Translation;
        var lower = Ankle.Translation - Knee.Translation;
        var reach = target.Position!.Value - Hip.Translation;
        var axis = Rotate(kneeAxis, MotionClip.Unit(Knee.Rotation));
        var a = axis * Dot(axis, upper);
        var b = axis * Dot(axis, lower);
        upper -= a;
        lower -= b;
        float u = Dot(upper, upper), l = Dot(lower, lower);
        float cosine = (Dot(reach, reach) - Dot(a-b, a-b) - u - l) /
            (-2 * MathF.Sqrt(u) * MathF.Sqrt(l));
        // MINSS takes the second operand for an unordered comparison.
        cosine = Math.Max(minCosine, cosine < maxCosine ? cosine : maxCosine);
        float angle = Acos(cosine) - Acos(Dot(-Unit(upper), Unit(lower)));
        const float radians = MathF.PI / 180;
        if (maxDegrees > 0 && Math.Abs(angle) > maxDegrees * radians)
            angle = MathF.CopySign(maxDegrees, angle) * radians;
        float half = angle * target.Weight * .5f;
        axis = Rotate(kneeAxis, Knee.Rotation);
        axis *= 1 / MathF.Sqrt(Dot(axis, axis));
        var bend = new Quaternion(axis * (float)Math.Sin(half), (float)Math.Cos(half));
        return MotionClip.Unit(Multiply(bend, Knee.Rotation));
    }

    private static float Acos(float value) => (float)Math.Acos(Math.Clamp(value, -1, 1));
    private static Vector3 Unit(Vector3 v)
    {
        float square = Dot(v, v);
        return square == 0 ? default : v * ReciprocalRoot(square);
    }

    // AA2540 weights the dot before taking the square root.
    private static Quaternion Aim(Vector3 from, Vector3 to, float weight)
    {
        float dot = Dot(from, to);
        float square = (dot * weight + (1 - weight) + 1) * .5f;
        if (square <= 0 || dot < -.999999f) return FootPlant.Perpendicular(from);
        if (dot > .999999f) return Quaternion.Identity;
        float w = MathF.Sqrt(square);
        return MotionClip.Unit(new(Cross(from, to) * (weight * .5f / w), w));
    }
}
