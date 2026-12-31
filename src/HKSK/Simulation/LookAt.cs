using System.Numerics;
using HKFBX.Model;
using HKX2;
using static HKSK.Simulation.FootPlacement;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>One BSLookAtModifier activation. Forward-axis histories are local
/// to the active record, in saved bone order followed by eye order.</summary>
public sealed class LookAt
{
    private const float Radians = MathF.PI / 180;
    private readonly BSLookAtModifier node;
    private readonly int[] parents;
    private readonly BSLookAtModifierBoneData[] bones;
    private readonly Vector3[] history;
    public ReadOnlySpan<Vector3> Axes => history;
    public bool Valid { get; }
    public bool Outside { get; private set; }

    public LookAt(Skeleton rig, BSLookAtModifier node)
    {
        this.node = node;
        parents = rig.Bones.Select(b => b.ParentIndex).ToArray();
        bones = [.. node.m_bones, .. node.m_eyeBones];
        if (parents.Where((p, i) => p < -1 || p >= i).Any() || bones.Any(b => b.m_index < 0))
            throw new NotSupportedException($"Invalid look-at skeleton or bone on {node.m_name}.");
        Valid = bones.All(b => b.m_index < parents.Length);
        history = bones.Select(b => Xyz(b.m_fwdAxisLS)).ToArray();
    }

    private static Vector3 Xyz(Vector4 v) => new(v.X, v.Y, v.Z);
    private static Vector3 Unit(Vector3 v)
    {
        float square = Dot(v, v);
        return square == 0 ? default : v * ReciprocalRoot(square);
    }
    private static float Angle(Vector3 a, Vector3 b) => (float)Math.Acos(Math.Clamp(Dot(a, b), -1, 1));
    private static Quaternion Rotation(Vector3 axis, float angle) =>
        new(axis * (float)Math.Sin(angle * .5f), (float)Math.Cos(angle * .5f));
    private static bool IsUnit(Vector3 axis) => MathF.Abs(MathF.Sqrt(Dot(axis, axis)) - 1) < .01f;

    /// <summary>Modify a dense local pose. Returns the event ID on entry
    /// outside the threshold, or null. Target and camera positions are world-space.</summary>
    public int? Apply(Span<BoneTransform> local, BoneTransform world, float delta, bool enabled,
        Vector3 target, Vector3? camera = null)
    {
        if (local.Length != parents.Length) throw new ArgumentException("Expected a complete local pose.");
        if (!Valid || node.m_bones.Count == 0) return null;
        if (world.Scale.X <= 0 || world.Scale.Y <= 0 || world.Scale.Z <= 0)
            throw new NotSupportedException("Expected positive world scale.");
        var model = new BoneTransform[local.Length];
        int built = -1;
        void Resolve(ReadOnlySpan<BoneTransform> pose, int end)
        {
            for (int i = built + 1; i <= end; i++)
                model[i] = parents[i] < 0 ? pose[i] : Compose(model[parents[i]], pose[i]);
            built = Math.Max(built, end);
        }
        var inverse = Vector3.One / world.Scale;
        var point = Rotate((camera ?? target) - world.Translation, Quaternion.Conjugate(world.Rotation))
            * (inverse + inverse - inverse * world.Scale * inverse);
        var aim = point;
        float remaining = 0;
        int? raised = null;
        if (!enabled) Outside = false;
        else
        {
            var head = node.m_bones[^1];
            Resolve(local, head.m_index);
            var origin = model[head.m_index];
            var forward = Unit(Rotate(Xyz(head.m_fwdAxisLS), origin.Rotation));
            var offset = point - origin.Translation;
            var direction = Unit(offset);
            remaining = Angle(forward, direction);
            float limit = node.m_limitAngleDegrees * Radians;
            if (remaining <= limit) Outside = false;
            else if (remaining > limit + node.m_limitAngleThresholdDegrees * Radians)
            {
                if (!Outside && node.m_targetOutOfLimitEvent.m_id >= 0) raised = node.m_targetOutOfLimitEvent.m_id;
                Outside = true;
            }
            if (Outside && node.m_continueLookOutsideOfLimit)
            {
                float sign = Dot(Unit(Cross(forward, Vector3.UnitZ)), direction) >= 0 ? -1 : 1;
                var heading = Unit(new(forward.X, forward.Y, 0));
                aim = origin.Translation + Unit(Rotate(heading, Rotation(Vector3.UnitZ, sign * limit)))
                    * MathF.Sqrt(Dot(offset, offset));
                remaining = limit;
            }
        }
        bool looking = enabled && (!Outside || node.m_continueLookOutsideOfLimit);
        int count = node.m_bones.Count(b => b.m_enabled);
        for (int i = 0; i < bones.Length; i++)
        {
            var b = bones[i];
            bool eye = i >= node.m_bones.Count;
            float limit = b.m_limitAngleDegrees * Radians;
            if (!eye && count > 1) limit = Math.Min(limit, remaining / count);
            int j = b.m_index;
            Resolve(local, j);
            var current = model[j];
            var forward = Unit(Rotate(Xyz(b.m_fwdAxisLS), current.Rotation));
            var previous = Unit(Rotate(history[i], current.Rotation));
            var desired = forward;
            if (looking && b.m_enabled)
            {
                var direction = Unit((eye ? point : aim) - current.Translation);
                var axis = Unit(Cross(forward, direction));
                if (IsUnit(axis))
                {
                    float angle = Math.Min(Angle(forward, direction), limit);
                    desired = Unit(Rotate(forward, Rotation(axis, angle)));
                    // BBF392 subtracts the requested turn before gain filtering.
                    if (!eye) remaining -= angle;
                }
            }
            if (!eye && b.m_enabled) count--;
            float gain = node.m_useBoneGains ? (looking ? b.m_onGain : b.m_offGain)
                : (looking ? node.m_onGain : node.m_offGain);
            float weight = Math.Clamp(gain * delta * 30, 0, 1);
            var filtered = Unit(previous * (1 - weight) + desired * weight);
            history[i] = Unit(Rotate(filtered, Quaternion.Conjugate(current.Rotation)));
            float turn = Angle(forward, filtered);
            var pivot = Unit(Cross(forward, filtered));
            if (turn >= .001f && IsUnit(pivot))
                model[j] = current with { Rotation = Multiply(Rotation(pivot, turn), current.Rotation) };
            int parent = parents[j];
            local[j] = parent < 0 ? model[j] : Relative(model[parent], model[j]);
            built = j;
        }
        return raised;
    }
}
