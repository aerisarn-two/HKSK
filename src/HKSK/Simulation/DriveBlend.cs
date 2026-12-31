using System.Numerics;

namespace HKSK.Simulation;

public sealed partial class RagdollControls
{
    private delegate float MixField<T>(Func<T, float> field);

    internal bool HasNegative => Fractions is { Rigid: < 0 } or { BlendDuration: < 0 } or
        { Powered: < 0 } or { WorldFromModel: < 0 } or { Keyframed: < 0 };

    internal RagdollControls Positive()
    {
        if (!HasNegative) return this;
        var result = CopyFor(Generator);
        var f = Fractions;
        if (f.Rigid < 0) result.Rigid = null;
        if (f.BlendDuration < 0) result.BlendDuration = null;
        if (f.Powered < 0) result.Powered = null;
        if (f.WorldFromModel < 0) result.WorldFromModel = null;
        if (f.Keyframed < 0) result.Keyframed = null;
        result.fractions = new(Math.Max(f.Rigid, 0), Math.Max(f.BlendDuration, 0), Math.Max(f.Powered, 0),
            Math.Max(f.WorldFromModel, 0), Math.Max(f.Keyframed, 0), f.Targets);
        return result;
    }

    /// <summary>AE 59952 with distinct children. Pass the curved destination
    /// weight, and null for a child without control writers. Does not mutate
    /// either child. ReplacedSourcePose refers to this effect only.</summary>
    public static RagdollControls? Transition(RagdollControls? from, RagdollControls? to, float weight)
    {
        if (!(weight >= 0 && weight <= 1)) throw new ArgumentOutOfRangeException(nameof(weight));
        if (from == null && to == null) return null;
        from = from?.Positive();
        to = to?.Positive();
        var a = from?.Fractions ?? default;
        var b = to?.Fractions ?? default;
        // B29C99–B29D07. Only track 6 is cleared, not its associated mode.
        bool replace = a.Powered > 0 && a.Rigid == 0 && b.Rigid > 0;
        if (replace)
        {
            from = from!.CopyFor("");
            from.Powered = null;
            from.fractions = a with { Powered = 0 };
        }
        return Combine([(new(from, null), 1 - weight), (new(to, null), weight)], 1, replace);
    }

    internal static RagdollControls? Combine((ModifierTracks Tracks, float Weight)[] children, float scale,
        bool replace = false, (ModifierTracks Tracks, float Weight)[]? normal = null, float gain = 1)
    {
        int n = -1;
        ModelMode? mode = null;
        KeyframeTarget[]? targets = null;
        float targetWeight = 0;
        DriveFractions sum = default;
        // AEBBC0 scales the fraction. AEBBE3 accumulates the unscaled
        // child weight separately for normalization, even in a chain.
        foreach (var (tracks, w) in children)
        {
            if (tracks.Drives is not { } d) continue;
            if (n >= 0 && n != d.BoneCount) throw new ArgumentException("Different ragdoll capacities.");
            n = d.BoneCount;
            var f = d.Fractions;
            sum = new(sum.Rigid + f.Rigid * w, sum.BlendDuration + f.BlendDuration * w,
                sum.Powered + f.Powered * w, sum.WorldFromModel + f.WorldFromModel * w,
                sum.Keyframed + f.Keyframed * w, sum.Targets + f.Targets * w);
            // AEC0CF copies opaque data even for a zero-weight child.
            mode = d.WorldFromModel ?? mode;
            if (w > 0 && d.Targets is { Length: > 0 })
            {
                // AEE88C clears the count for a merge. The next populated
                // input then follows the first-copy path again.
                targets = targets == null ? d.Targets : null;
                targetWeight = w;
            }
        }
        if (n < 0) return null;
        float Scalar(Func<RagdollControls, float?> field)
        {
            ModifierTracks.Numeric lane = default;
            foreach (var (tracks, w) in normal ?? children)
                if (tracks.Drives is { } d && field(d) is float x)
                    lane.Add(x, w, false);
            lane.Normalize();
            if (normal != null)
                foreach (var (tracks, w) in children.AsSpan(1))
                    if (tracks.Drives is { } d && field(d) is float x)
                        lane.Add(x, w, w > 0);
            return lane.Value;
        }

        // AEDB80 expands differing maps into bone slots. At AEC8AA a
        // zero denominator skips the *data pointer increment* too. Thus
        // the nonzero weights divide consecutive slots, even across holes.
        T?[]? Palette<T>(Func<RagdollControls, T?[]?> select, Func<RagdollControls, bool> isExpanded,
            float fraction, out bool expanded, Func<MixField<T>, T> create)
            where T : class
        {
            Span<float> sums = stackalloc float[n];
            sums.Clear();
            Span<bool> assigned = stackalloc bool[n];
            assigned.Clear();
            bool any = false;
            expanded = false;
            if (fraction == 0) return null;
            foreach (var (tracks, w) in children)
            {
                if (w == 0 || tracks.Drives is not { } d || select(d) is not { } palette) continue;
                // AEDC4C compares the index bytes before expanding. AEE102
                // adds a weight to every palette slot on an identical map.
                bool same = expanded == isExpanded(d);
                for (int i = 0; same && i < n; i++) same = assigned[i] == (palette[i] != null);
                expanded = any ? expanded || !same : isExpanded(d);
                for (int i = 0; i < n; i++)
                {
                    if (!assigned[i] && !same) sums[i] = 0;
                    if (!any || same || palette[i] != null) sums[i] += w;
                    assigned[i] |= palette[i] != null;
                }
                any = true;
            }
            if (!any) return null;
            var result = new T?[n];
            int cursor = 0;
            for (int i = 0; i < n; i++)
            {
                while (cursor < n && sums[cursor] == 0) cursor++;
                float inverse = normal == null && cursor < n ? 1 / sums[cursor++] : fraction > 0 ? gain : 1;
                if (!assigned[i]) continue;
                result[i] = create(field =>
                {
                    float value = 0;
                    foreach (var (tracks, w) in children)
                        if (tracks.Drives is { } d && select(d)?[i] is { } item) value += field(item) * w;
                    return value * inverse;
                });
            }
            return result;
        }
        return new("", n)
        {
            fractions = new(sum.Rigid * scale, sum.BlendDuration * scale, sum.Powered * scale,
                sum.WorldFromModel * scale, sum.Keyframed * scale, sum.Targets * scale),
            ReplacedSourcePose = replace,
            Rigid = Palette<RigidDrive>(d => d.Rigid, d => d.rigidExpanded, sum.Rigid, out bool rigidMap, mix => new(
                mix(x => x.HierarchyGain), mix(x => x.VelocityDamping), mix(x => x.AccelerationGain),
                mix(x => x.VelocityGain), mix(x => x.PositionGain), mix(x => x.PositionMaxLinearVelocity),
                mix(x => x.PositionMaxAngularVelocity), mix(x => x.SnapGain), mix(x => x.SnapMaxLinearVelocity),
                mix(x => x.SnapMaxAngularVelocity), mix(x => x.SnapMaxLinearDistance),
                mix(x => x.SnapMaxAngularDistance), mix(x => x.DurationToBlend))),
            rigidExpanded = rigidMap,
            BlendDuration = sum.BlendDuration != 0 ? Scalar(d => d.BlendDuration) * (sum.BlendDuration > 0 ? gain : 1) : null,
            Powered = Palette<PoweredDrive>(d => d.Powered, d => d.poweredExpanded, sum.Powered, out bool poweredMap, mix => new(
                mix(x => x.MaxForce), mix(x => x.Tau), mix(x => x.Damping),
                mix(x => x.ProportionalRecoveryVelocity), mix(x => x.ConstantRecoveryVelocity))),
            poweredExpanded = poweredMap,
            WorldFromModel = sum.WorldFromModel != 0 ? mode : null,
            Keyframed = sum.Keyframed != 0 ? Enumerable.Range(0, n)
                .Select(i => Scalar(d => d.Keyframed?[i]) * (sum.Keyframed > 0 ? gain : 1)).ToArray() : null,
            Targets = sum.Targets > 0 ? Sparse(targets, targetWeight) : null
        };
    }

    private static KeyframeTarget[] Sparse(KeyframeTarget[]? targets, float w)
    {
        if (targets == null) return [];
        const float epsilon = 1.1920929e-7f;
        return targets.Select(t =>
        {
            if (w < epsilon) return new KeyframeTarget(t.Bone, Vector4.Zero, Quaternion.Identity, Vector3.One);
            var q = t.Rotation * w;
            float square = (q.X*q.X + q.Z*q.Z) + (q.Y*q.Y + q.W*q.W);
            return new KeyframeTarget(t.Bone, t.Position * w * (1 / w),
                square < epsilon ? Quaternion.Identity : MotionClip.Unit(q), t.Scale * w * (1 / w));
        }).ToArray();
    }
}
