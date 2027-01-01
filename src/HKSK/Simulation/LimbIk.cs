using System.Numerics;
using HKFBX.Model;
using HKX2;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>One actor/world lookup per generation. Bounds and ray endpoints
/// are in Havok units. Return null if the batch cannot be prepared.</summary>
public delegate LimbBatch? LimbScene(SweepBounds bounds);
public sealed record LimbBatch(uint ActorFilter, SkyrimCollisionFilter CollisionFilter,
    Func<FootRay, FootRayHit?> Cast);
public readonly record struct LimbSample(string Modifier, float Delta, float Angle, bool WrotePose);

/// <summary>BSLimbIKModifier on a dense local pose. One instance per live node.</summary>
public sealed class LimbIk(Skeleton rig, BSLimbIKModifier node)
{
    public float Angle { get; private set; }
    public float Delta { get; private set; }
    public void Activate() => Angle = 0;
    public void Update(float delta) => Delta = delta;
    public void Deactivate() => Delta = 0;

    private static Vector3 Unit(Vector3 v)
    {
        float square = Dot(v, v);
        return square == 0 ? default : v * ReciprocalRoot(square);
    }

    /// <summary>Returns true when the native routine writes back track 2.
    /// A missing service or refused batch freezes the previous angle;
    /// an accepted batch without a hit lets it decay.</summary>
    public bool Apply(Span<BoneTransform> local, BoneTransform world, Vector3 up, LimbScene? scene)
    {
        int first = node.m_startBoneIndex, last = node.m_endBoneIndex;
        if (scene == null || local.IsEmpty || first < 0 || last < 0 ||
            first >= local.Length && last >= local.Length) return false;
        if (local.Length != rig.Count || last >= local.Length || first > last)
            throw new NotSupportedException($"Expected an ordered limb range and complete pose on {node.m_name}.");

        var model = new BoneTransform[last+1];
        var rays = new (Vector3 From, Vector3 To)[last-first+1];
        float offset = CharacterJump.ToGame * node.m_castOffset;
        float length = CharacterJump.ToGame * node.m_boneRadius + offset;
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (int i = 0; i <= last; i++)
        {
            int parent = rig.Bones[i].ParentIndex;
            if (parent < -1 || parent >= i) throw new NotSupportedException("Expected parent-first limb skeleton.");
            model[i] = parent < 0 ? local[i] : Compose(model[parent], local[i]);
            if (i < first) continue;
            var from = Rotate(model[i].Translation * world.Scale, world.Rotation) + world.Translation;
            from.Z += offset;
            var to = from - up * length;
            rays[i-first] = (from, to);
            min = Vector3.Min(min, to);
            max = Vector3.Max(max, from);
        }
        var batch = scene(new(min * CharacterJump.ToHavok, max * CharacterJump.ToHavok));
        if (batch == null) return false;
        const int layer = (int)CollisionLayer.Ik;
        uint filter = (batch.ActorFilter & 0xffff0000) | layer;
        float best = float.MinValue;
        Vector3 bottom = default, impact = default;
        foreach (var (from, to) in rays)
        {
            batch.CollisionFilter.SetLayer(layer, SkyrimFootCaster.LayerMask);
            if (batch.Cast(new(from * CharacterJump.ToHavok, to * CharacterJump.ToHavok, filter)) is not { } hit)
                continue;
            float z = from.Z - hit.Fraction * length;
            float difference = z - to.Z;
            if (!(difference > best)) continue;
            best = difference;
            bottom = to;
            impact = new(from.X, from.Y, z);
        }

        float target = 0;
        if (best != float.MinValue)
        {
            var inverse = InverseScale(world.Scale);
            Vector3 Direction(Vector3 point) => Unit(
                Rotate(point - world.Translation, Quaternion.Conjugate(world.Rotation)) * inverse - model[first].Translation);
            float cosine = Dot(Direction(bottom), Direction(impact));
            target = MathF.Min(node.m_limitAngleDegrees * (MathF.PI / 180),
                (float)Math.Acos(Math.Clamp(cosine, -1, 1)));
        }
        if (target == 0 && Angle == 0) return false;
        Angle += Math.Clamp(node.m_gain * Delta * 30, 0, 1) * (target - Angle);
        if (target == 0 && MathF.Abs(Angle) < .01f) Angle = 0;

        // BB91E4 passes the start index twice to BF2560. The whole
        // interval contributes rays, but only the first joint rotates.
        int p = rig.Bones[first].ParentIndex;
        var axis = Unit(Rotate(-Vector3.UnitX, p < 0 ? Quaternion.Identity : Quaternion.Conjugate(model[p].Rotation)));
        var rotation = new Quaternion(axis * (float)Math.Sin(Angle * .5f), (float)Math.Cos(Angle * .5f));
        local[first] = local[first] with { Rotation = Multiply(rotation, local[first].Rotation) };
        return true;
    }
}
