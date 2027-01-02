using System.Numerics;
using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>Tracks 0, 1 and 2. Null validity denotes the native dense bit.
/// A sparse pass can set every bone bit without setting the dense bit.
/// A false validity bit makes the corresponding local value unspecified.</summary>
public sealed record GeneratorPose(BoneTransform World, BoneTransform Extracted, BoneTransform[] Local,
    bool Additive = false, bool[]? Valid = null)
{
    public bool Has(int index) => Valid == null || Valid[index];

    /// <summary>AECD20: complete a private normal pose without normalizing its
    /// rotations. The caller decides whether to publish a dense track.</summary>
    public static void FillMissing(Skeleton rig, Span<BoneTransform> local, ReadOnlySpan<bool> valid)
    {
        if (local.Length != rig.Count || valid.Length != rig.Count)
            throw new ArgumentException("Pose, validity and rig sizes differ.");
        for (int i = 0; i < local.Length; i++)
            if (!valid[i]) local[i] = rig.Bones[i].ReferencePose;
    }
}

public sealed record BlendChild(GeneratorPose Pose, float Weight, float WorldWeight = 1, float[]? Mask = null);

/// <summary>Resolved inputs to AE 59528. Children are in generator order, not sorted by weight.</summary>
public static class GeneratorBlend
{
    public static float Weight(float value, bool smooth)
    {
        float w = Math.Clamp(value, 0, 1);
        return smooth ? (3 - 2 * w) * (w * w) : w;
    }

    // 59535 sorts the child indices. Outside a cyclic range the lower
    // boundary wins on BOTH sides; this is not floating-point modulo.
    public static float[] Parametric(float[] keys, float at, float? minimum = null, float? maximum = null)
    {
        if (keys.Length == 0 || !float.IsFinite(at) || !keys.All(float.IsFinite) ||
            minimum.HasValue != maximum.HasValue)
            throw new ArgumentException("Expected finite blend keys, parameter and paired bounds.");
        int[] order = Enumerable.Range(0, keys.Length).OrderBy(i => keys[i]).ToArray();
        float first = keys[order[0]], last = keys[order[^1]];
        if (minimum is float low && maximum is float high)
        {
            if (!float.IsFinite(low) || !float.IsFinite(high) || low >= high || low > first || high < last)
                throw new ArgumentException("Invalid cyclic interval.");
            if (at <= low || at >= high) at = low;
        }
        else at = Math.Clamp(at, first, last);
        var result = new float[keys.Length];
        int upper = Array.FindIndex(order, i => keys[i] > at);
        if (upper < 0 && minimum == null) result[order[^1]] = 1;
        else
        {
            float t;
            if (upper <= 0)
            {
                float span = maximum!.Value - last + (first - minimum!.Value);
                t = upper == 0 ? 1 - (first - at) / span : (at - last) / span;
                upper = 0;
            }
            else
            {
                float left = keys[order[upper - 1]];
                t = (at - left) / (keys[order[upper]] - left);
            }
            result[order[upper == 0 ? order.Length - 1 : upper - 1]] = 1 - t;
            result[order[upper]] = t;
        }
        return result;
    }

    internal struct Sum
    {
        private Vector3 translation, scale;
        private Quaternion rotation;
        private float total;

        public void Add(BoneTransform value, float w)
        {
            translation += value.Translation * w;
            scale += value.Scale * w;
            var q = value.Rotation;
            float dot = (rotation.X * q.X + rotation.Z * q.Z) + (rotation.Y * q.Y + rotation.W * q.W);
            rotation += q * (dot < 0 ? -w : w);
            total += w;
        }

        public BoneTransform Finish(BoneTransform reference, float threshold, bool present = true)
        {
            // B22E99: an absent bone copies the reference verbatim. A present
            // but fully masked bone still accumulates and normalizes it.
            if (!present) return reference;
            if (total == 0 && threshold == 0) Add(reference, 1);
            else if (total < threshold) Add(reference, threshold - total);
            // B232CC -> AA8547 and B23333: multiply by the rounded reciprocal.
            float inverse = 1 / total;
            return new(translation * inverse, MotionClip.Unit(rotation), scale * inverse);
        }
    }

    internal static BoneTransform Compose(BoneTransform a, BoneTransform b) =>
        RagdollMapper.Compose(a, b);

    // The projected material trajectory is an extra diagnostic channel. It
    // follows the same weights as track 1 but never replaces that track.
    internal static BoneTransform Trajectory(BlendChild[] active, BoneTransform[] deltas, float threshold, bool subtract)
    {
        if (subtract) return BoneTransform.Identity;
        if (active.Length == 1 && threshold == 0)
            return active[0].WorldWeight == 0 ? BoneTransform.Identity : deltas[0];
        Sum sum = default;
        for (int i = 0; i < active.Length; i++)
        {
            var c = active[i];
            if (!c.Pose.Additive && c.Weight > 1.1920929e-7f)
                sum.Add(deltas[i], c.Weight * c.WorldWeight);
        }
        return sum.Finish(BoneTransform.Identity, threshold);
    }

    private static BoneTransform Subtract(BoneTransform value, BoneTransform other, float w)
    {
        var b = MotionClip.Blend(value, other, w);
        var inverse = Quaternion.Conjugate(b.Rotation);
        // B25FCB: refine RCPPS before composing the inverse on the right.
        return RagdollMapper.Compose(value, new(-RagdollMapper.Rotate(b.Translation, inverse),
            inverse, RagdollMapper.InverseScale(b.Scale)));
    }

    public static GeneratorPose Generate(BlendChild[] active, BoneTransform[] reference,
        float threshold = 0, bool subtractLast = false, BoneTransform? world = null)
    {
        int n = reference.Length;
        if (n == 0 || active.Length == 0 || !(threshold >= 0 && float.IsFinite(threshold)) ||
            active.Any(c => c.Pose.Local.Length != n || c.Pose.Valid is { } bits && bits.Length != n ||
                !(c.Weight >= 0 && c.Weight <= 1 && c.WorldWeight >= 0 && c.WorldWeight <= 1) ||
                c.Mask is { } mask && !ValidMask(mask, n)))
            throw new ArgumentException("Invalid active pose, weight or mask.");
        // B01DF0 only consumes the pose-width prefix. Some saved masks
        // still describe bones outside the character's current skeleton.
        static bool ValidMask(float[] mask, int count)
        {
            for (int i = 0; i < Math.Min(count, mask.Length); i++)
                if (!(mask[i] >= 0 && mask[i] <= 1)) return false;
            return true;
        }
        if (subtractLast && (active.Length < 2 || active[^1].Pose.Additive ||
            active.Count(c => !c.Pose.Additive) < 2))
            throw new ArgumentException("Subtraction needs an active normal base and final normal child.");
        static float Mask(BlendChild c, int i) => c.Mask is { } m && i < m.Length ? m[i] : 1;
        var origin = world ?? BoneTransform.Identity;
        if (active.Length == 1 && threshold == 0)
        {
            var c = active[0];
            var valid = Enumerable.Range(0, n).Select(i => c.Pose.Has(i) && Mask(c, i) > 0).ToArray();
            return c.Pose with { Valid = valid.Contains(false) ? valid : null, World = c.WorldWeight == 0 ? origin : c.Pose.World,
                Extracted = c.WorldWeight == 0 ? BoneTransform.Identity : c.Pose.Extracted };
        }
        const float epsilon = 1.1920929e-7f;
        bool additive = active.All(c => c.Pose.Additive);
        var contributors = active.AsSpan(0, active.Length - (subtractLast ? 1 : 0));
        // B23DC6 sets validity independently of the per-bone mask.
        // B22D9B resolves the dense bit before mixed additive overlays.
        bool dense = false;
        foreach (var c in contributors)
            if (c.Pose.Additive == additive && c.Weight > epsilon && c.Pose.Valid == null) dense = true;
        bool[]? present = dense ? null : new bool[n];
        var sums = new Sum[n];
        Sum worldSum = default, motion = default;
        foreach (var c in contributors)
        {
            if (c.Pose.Additive || c.Weight <= epsilon) continue;
            float w = c.Weight * c.WorldWeight;
            worldSum.Add(c.Pose.World, w);
            motion.Add(c.Pose.Extracted, w);
            for (int i = 0; i < n; i++)
            {
                if (!c.Pose.Has(i)) continue;
                if (present != null) present[i] = true;
                sums[i].Add(c.Pose.Local[i], c.Weight * Mask(c, i));
            }
        }
        if (present != null && !present.Contains(false)) present = null;
        var local = new BoneTransform[n];
        for (int i = 0; i < n; i++)
            local[i] = additive ? BoneTransform.Identity : sums[i].Finish(reference[i], threshold, present == null || present[i]);
        foreach (var c in active)
        {
            if (!c.Pose.Additive || c.Weight <= epsilon) continue;
            // B244C2 sets the pass flag for a dense overlay. Only the
            // sparse loop (B24CEA) adds individual bits to a normal base.
            bool extend = present != null && c.Pose.Valid != null;
            for (int i = 0; i < n; i++)
            {
                if (!c.Pose.Has(i)) continue;
                if (extend) present![i] = true;
                var target = RagdollMapper.Compose(c.Pose.Local[i], local[i]);
                local[i] = MotionClip.Blend(local[i], target, c.Weight * Mask(c, i));
            }
        }
        if (additive && present != null && !present.Contains(false)) present = null;
        if (subtractLast)
        {
            var c = active[^1];
            for (int i = 0; i < n; i++)
            {
                if (!c.Pose.Has(i)) continue;
                if (present != null && c.Pose.Valid != null) present[i] = true;
                local[i] = Subtract(local[i], c.Pose.Local[i], c.Weight * Mask(c, i));
            }
        }
        return new(subtractLast || additive ? BoneTransform.Identity : worldSum.Finish(origin, threshold),
            subtractLast ? BoneTransform.Identity : motion.Finish(BoneTransform.Identity, threshold),
            local, subtractLast || additive, present);
    }

    // AECF00: unlike a blender, an effect copies single-sided bones even at
    // zero weight. Keep the union for the next effect, including across holes.
    // Both the accumulator and its optional validity array belong to the caller.
    internal static bool[]? TransitionLocals(BoneTransform[] local, bool[]? valid,
        BoneTransform[] destination, bool[]? other, float weight)
    {
        for (int i = 0; i < local.Length; i++)
        {
            if (other != null && !other[i]) continue;
            if (valid != null && !valid[i])
            {
                local[i] = destination[i];
                valid[i] = true;
            }
            else local[i] = MotionClip.Blend(local[i], destination[i], weight);
        }
        return other == null || valid == null || !valid.Contains(false) ? null : valid;
    }

    // AED200 selects the hemisphere against the already weighted first
    // quaternion. BF1D70 uses the unweighted dot product for local bones.
    internal static BoneTransform BlendRoot(BoneTransform a, BoneTransform b, float t)
    {
        var q = a.Rotation * (1 - t);
        var r = b.Rotation;
        float dot = (q.X*r.X + q.Z*r.Z) + (q.Y*r.Y + q.W*r.W);
        var scale = a.Scale * (1 - t) + b.Scale * t;
        return new(a.Translation * (1 - t) + b.Translation * t,
            MotionClip.Unit(q + r * (dot < 0 ? -t : t), effect: true),
            RagdollMapper.Dot(scale, scale) < 1.1920929e-7f ? Vector3.One : scale);
    }

    // 59952 receives destination first, source second. Flags 1/4 override track 0 only.
    internal static BoneTransform TransitionWorld(BoneTransform from, BoneTransform to, Fade fade, float weight) =>
        TransitionWorld(from, to, fade.Root, weight);

    private static BoneTransform TransitionWorld(BoneTransform from, BoneTransform to, RootSource root, float weight) =>
        root switch
        {
            RootSource.From => from, RootSource.To => to,
            _ => BlendRoot(from, to, weight)
        };

    public static GeneratorPose Transition(GeneratorPose from, GeneratorPose to, Fade fade,
        float age, float remaining, float offset = 0, bool sameGenerator = false)
    {
        if (sameGenerator) return to;
        return BlendOutputs(from, to, fade.PoseWeight(age, remaining, offset), fade.Root);
    }

    internal static GeneratorPose BlendOutputs(GeneratorPose from, GeneratorPose to, float t,
        RootSource root = RootSource.Blend)
    {
        if (from.Local.Length != to.Local.Length ||
            from.Valid is { } a && a.Length != from.Local.Length || to.Valid is { } b && b.Length != to.Local.Length)
            throw new ArgumentException("Transition requires two poses on one rig.");
        var local = from.Local.ToArray();
        var valid = TransitionLocals(local, from.Valid?.ToArray(), to.Local, to.Valid, t);
        return new(TransitionWorld(from.World, to.World, root, t),
            BlendRoot(from.Extracted, to.Extracted, t), local, from.Additive && to.Additive, valid);
    }
}
