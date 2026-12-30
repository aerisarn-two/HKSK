using System.Numerics;

namespace HKSK.Simulation;

public sealed partial class RagdollControls
{
    /// <summary>AE 59952 with distinct children. Pass the curved destination
    /// weight, and null for a child without control writers. Does not mutate
    /// either child. ReplacedSourcePose refers to this effect only.</summary>
    public static RagdollControls? Transition(RagdollControls? from, RagdollControls? to, float weight)
    {
        if (!(weight >= 0 && weight <= 1)) throw new ArgumentOutOfRangeException(nameof(weight));
        if (from == null && to == null) return null;
        int n = (from ?? to!).BoneCount;
        if (to != null && n != to.BoneCount) throw new ArgumentException("Different ragdoll capacities.");
        float left = 1 - weight;
        var a = from?.Fractions ?? default;
        var b = to?.Fractions ?? default;
        // B29C99–B29D07. Only track 6 is cleared, not its associated mode.
        bool replace = a.Powered > 0 && a.Rigid == 0 && b.Rigid > 0;
        if (replace) a = a with { Powered = 0 };
        // AEBBC0 scales the fraction. AEBBE3 accumulates the unscaled
        // child weight separately for normalization, even in a chain.
        float On(float x, float y) => x * left + y * weight;
        var f = new DriveFractions(On(a.Rigid, b.Rigid), On(a.BlendDuration, b.BlendDuration),
            On(a.Powered, b.Powered), On(a.WorldFromModel, b.WorldFromModel),
            On(a.Keyframed, b.Keyframed), On(a.Targets, b.Targets));
        float divisor = 1;
        float Mix(float? x, float? y) =>
            (x.GetValueOrDefault() * left + y.GetValueOrDefault() * weight) * divisor;
        float Scalar(float? x, float? y)
        {
            float sum = (x.HasValue ? left : 0) + (y.HasValue ? weight : 0);
            return (x.GetValueOrDefault() * left + y.GetValueOrDefault() * weight) * (1 / sum);
        }
        // AEDB80 expands differing maps into bone slots. At AEC8AA a
        // zero denominator skips the *data pointer increment* too. Thus
        // the nonzero weights divide consecutive slots, even across holes.
        T?[]? Palette<T>(T?[]? x, T?[]? y, Func<T?, T?, T> blend) where T : class
        {
            if (left == 0) x = null;
            if (weight == 0) y = null;
            if (x == null && y == null) return null;
            var result = new T?[n];
            Span<float> sums = stackalloc float[n];
            int written = 0;
            if (x != null && y != null)
                for (int i = 0; i < n; i++)
                {
                    float sum = (x[i] != null ? left : 0) + (y[i] != null ? weight : 0);
                    if (sum > 0) sums[written++] = sum;
                }
            for (int i = 0; i < n; i++)
            {
                divisor = x == null ? 1 / weight : y == null ? 1 / left : i < written ? 1 / sums[i] : 1;
                if (x?[i] != null || y?[i] != null) result[i] = blend(x?[i], y?[i]);
            }
            return result;
        }
        return new("", n)
        {
            fractions = f, ReplacedSourcePose = replace,
            Rigid = Palette(from?.Rigid, to?.Rigid, (x, y) => new(
                Mix(x?.HierarchyGain, y?.HierarchyGain), Mix(x?.VelocityDamping, y?.VelocityDamping),
                Mix(x?.AccelerationGain, y?.AccelerationGain), Mix(x?.VelocityGain, y?.VelocityGain),
                Mix(x?.PositionGain, y?.PositionGain), Mix(x?.PositionMaxLinearVelocity, y?.PositionMaxLinearVelocity),
                Mix(x?.PositionMaxAngularVelocity, y?.PositionMaxAngularVelocity), Mix(x?.SnapGain, y?.SnapGain),
                Mix(x?.SnapMaxLinearVelocity, y?.SnapMaxLinearVelocity), Mix(x?.SnapMaxAngularVelocity, y?.SnapMaxAngularVelocity),
                Mix(x?.SnapMaxLinearDistance, y?.SnapMaxLinearDistance), Mix(x?.SnapMaxAngularDistance, y?.SnapMaxAngularDistance),
                Mix(x?.DurationToBlend, y?.DurationToBlend))),
            BlendDuration = f.BlendDuration > 0 ? Scalar(from?.BlendDuration, to?.BlendDuration) : null,
            Powered = Palette(replace ? null : from?.Powered, to?.Powered, (x, y) => new(
                Mix(x?.MaxForce, y?.MaxForce), Mix(x?.Tau, y?.Tau), Mix(x?.Damping, y?.Damping),
                Mix(x?.ProportionalRecoveryVelocity, y?.ProportionalRecoveryVelocity),
                Mix(x?.ConstantRecoveryVelocity, y?.ConstantRecoveryVelocity))),
            // AEC0CF copies opaque data even for a zero-weight destination.
            WorldFromModel = f.WorldFromModel > 0 ? to?.WorldFromModel ?? from?.WorldFromModel : null,
            Keyframed = f.Keyframed > 0 ? Enumerable.Range(0, n)
                .Select(i => Scalar(from?.Keyframed?[i], to?.Keyframed?[i])).ToArray() : null,
            Targets = f.Targets > 0 ? Sparse(from?.Targets, to?.Targets, left, weight) : null
        };
    }

    private static KeyframeTarget[] Sparse(KeyframeTarget[]? a, KeyframeTarget[]? b, float left, float right)
    {
        bool first = left > 0 && a is { Length: > 0 };
        bool second = right > 0 && b is { Length: > 0 };
        if (first == second) return []; // AEE88C: no published count for two populated inputs.
        float w = first ? left : right;
        const float epsilon = 1.1920929e-7f;
        return (first ? a : b)!.Select(t =>
        {
            if (w < epsilon) return new KeyframeTarget(t.Bone, Vector4.Zero, Quaternion.Identity, Vector3.One);
            var q = t.Rotation * w;
            float square = (q.X*q.X + q.Z*q.Z) + (q.Y*q.Y + q.W*q.W);
            return new KeyframeTarget(t.Bone, t.Position * w * (1 / w),
                square < epsilon ? Quaternion.Identity : MotionClip.Unit(q), t.Scale * w * (1 / w));
        }).ToArray();
    }
}
