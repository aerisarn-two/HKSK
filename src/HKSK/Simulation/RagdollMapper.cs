using System.Numerics;
using HKFBX.Model;
using HKX2;

namespace HKSK.Simulation;

/// <summary>AE 59575 local-to-model and simple/chain skeleton mapping, with the
/// destination reference pose and CURRENT_POSE constraints (mode 2).</summary>
public sealed class RagdollMapper
{
    private readonly short[] source, target, unmapped;
    private readonly bool[] locked;
    private readonly BoneTransform[] reference;
    private readonly (int From, int To, BoneTransform Offset)[] pairs;
    private readonly record struct Chain(int From, int End, short[] Path, BoneTransform StartOffset, Vector3 EndOffset);
    private readonly Chain[] chains;
    public int SourceCount => source.Length;
    public int TargetCount => target.Length;
    internal int[] TargetParents => Array.ConvertAll(target, p => (int)p);

    public RagdollMapper(hkaSkeletonMapperData data)
    {
        if (data.m_skeletonA is not { } a || data.m_skeletonB is not { } b)
            throw new InvalidDataException("Missing mapped skeleton.");
        source = Parents(a);
        target = Parents(b);
        reference = b.m_referencePose.Select(Unpack).ToArray();
        locked = b.m_bones.Select(bone => bone.m_lockTranslation).ToArray();
        if (reference.Length != TargetCount || locked.Length != TargetCount)
            throw new InvalidDataException("Incomplete mapped skeleton.");
        pairs = data.m_simpleMappings.Select(p =>
            ((int)p.m_boneA, (int)p.m_boneB, Unpack(p.m_aFromBTransform))).ToArray();
        chains = data.m_chainMappings.Select(p =>
        {
            if ((uint)p.m_startBoneA >= SourceCount || (uint)p.m_endBoneA >= SourceCount ||
                (uint)p.m_startBoneB >= TargetCount || (uint)p.m_endBoneB >= TargetCount)
                throw new InvalidDataException("Invalid skeleton chain index.");
            // BF2560 walks the destination parents, not a range of indices.
            var path = new List<short>();
            for (short i = p.m_endBoneB; i >= 0; i = target[i])
            {
                path.Add(i);
                if (i == p.m_startBoneB) break;
            }
            if (path.Count < 2 || path[^1] != p.m_startBoneB)
                throw new NotSupportedException("Expected a nonempty descendant chain on the destination rig.");
            path.Reverse();
            return new Chain(p.m_startBoneA, p.m_endBoneA, path.ToArray(),
                Unpack(p.m_startAFromBTransform), Unpack(p.m_endAFromBTransform).Translation);
        }).ToArray();
        unmapped = data.m_keepUnmappedLocal ? data.m_unmappedBones.ToArray() : [];
        if (pairs.Any(p => (uint)p.From >= SourceCount || (uint)p.To >= TargetCount) ||
            unmapped.Any(i => (uint)i >= TargetCount))
            throw new InvalidDataException("Invalid skeleton mapping index.");
    }

    private static short[] Parents(hkaSkeleton skeleton)
    {
        var parents = skeleton.m_parentIndices.ToArray();
        if (parents.Length == 0 || parents.Where((p, i) => p < -1 || p >= i).Any())
            throw new InvalidDataException($"Expected parents before children in {skeleton.m_name}.");
        return parents;
    }

    // HKX2 stores QsTransform fields as rows, not a geometric matrix.
    private static BoneTransform Unpack(Matrix4x4 m) => new(new(m.M11, m.M12, m.M13),
        new(m.M21, m.M22, m.M23, m.M24), new(m.M31, m.M32, m.M33));

    // Vector3.Cross can contract to FMA. The following order also matters
    // for the strict time gate on the downstream pose-matching error.
    internal static Vector3 Cross(Vector3 a, Vector3 b) =>
        new(a.Y*b.Z - a.Z*b.Y, a.Z*b.X - a.X*b.Z, a.X*b.Y - a.Y*b.X);

    internal static float Dot(Vector3 a, Vector3 b) => (a.X * b.X + a.Y * b.Y) + a.Z * b.Z;

    // 25781 with its near-opposition branch and 57105 perpendicular fallback.
    internal static Quaternion Align(Vector3 from, Vector3 to)
    {
        float dot = Dot(from, to);
        if (dot > .99999f) return Quaternion.Identity;
        if (dot < -.99999f) return Perpendicular(from);
        var cross = Cross(from, to);
        float half = .5f * dot + .5f;
        float inv = ReciprocalRoot(half);
        float scale = inv * .5f;
        if (dot < -.999f)
        {
            float square = Dot(cross, cross);
            float sine = half - dot;
            scale = square == 0 ? 0 : ReciprocalRoot(sine) * sine * ReciprocalRoot(square);
        }
        return new(cross * scale, inv * half);
    }

    internal static Quaternion Perpendicular(Vector3 from)
    {
        var a = Cross(from, Vector3.One);
        var b = Cross(from, Vector3.UnitX);
        var axis = Dot(a, a) < Dot(b, b) ? b : a;
        float square = Dot(axis, axis);
        return square == 0 ? default : new(axis * ReciprocalRoot(square), 0);
    }

    // Unicorn's RSQRT seed followed by Havok's single Newton refinement.
    internal static float ReciprocalRoot(float length)
    {
        float r = 1 / MathF.Sqrt(length);
        return (.5f * r) * (3 - length * r * r);
    }

    internal static Vector3 Rotate(Vector3 v, Quaternion q)
    {
        var u = new Vector3(q.X, q.Y, q.Z);
        float dot = Dot(u, v);
        var half = Cross(u, v) * q.W + ((q.W*q.W - .5f) * v + dot * u);
        return half + half;
    }

    internal static Quaternion Multiply(Quaternion a, Quaternion b)
    {
        var u = new Vector3(a.X, a.Y, a.Z);
        var v = new Vector3(b.X, b.Y, b.Z);
        return new(Cross(u, v) + v * a.W + u * b.W, a.W*b.W - Dot(u, v));
    }

    // BF17B0 and BECBB9 multiply scales but don't scale translations.
    internal static BoneTransform Compose(BoneTransform parent, BoneTransform child) =>
        new(parent.Translation + Rotate(child.Translation, parent.Rotation),
            Multiply(parent.Rotation, child.Rotation), parent.Scale * child.Scale);

    internal static Vector3 InverseScale(Vector3 scale)
    {
        var r = Vector3.One / scale;
        return r + r - r * scale * r;
    }

    internal static BoneTransform Relative(BoneTransform parent, BoneTransform child)
    {
        var q = Quaternion.Conjugate(parent.Rotation);
        return new(Rotate(child.Translation, q) - Rotate(parent.Translation, q),
            Multiply(q, child.Rotation), child.Scale * InverseScale(parent.Scale));
    }

    private static BoneTransform[] Model(short[] parents, ReadOnlySpan<BoneTransform> local)
    {
        if (local.Length != parents.Length) throw new ArgumentException("Expected a complete local pose.");
        var model = new BoneTransform[parents.Length];
        for (int i = 0; i < parents.Length; i++)
            model[i] = Compose(parents[i] < 0 ? BoneTransform.Identity : model[parents[i]], local[i]);
        return model;
    }

    public BoneTransform[] SourceModel(ReadOnlySpan<BoneTransform> local) => Model(source, local);

    private GeneratorPose ActivationPose(MotionClip clip)
    {
        if (clip.Reference != null || clip.Rig.Count != SourceCount ||
            !clip.Rig.Bones.Select(b => b.ParentIndex).SequenceEqual(source.Select(i => (int)i)))
            throw new NotSupportedException($"Expected a clip without embedded motion on the source rig: {clip.Name}.");
        var local = new BoneTransform[SourceCount];
        new ClipClock(clip).Sample(local, 1);
        return clip.Output(BoneTransform.Identity, BoneTransform.Identity, local);
    }

    /// <summary>Activation pose generated by the temporary graph at B045EC,
    /// in the destination's model space.</summary>
    public BoneTransform[] Candidate(MotionClip clip) => !clip.Additive ? Map(CandidateLocals((clip, 1)))
        : throw new NotSupportedException($"Additive candidate without a base: {clip.Name}.");

    /// <summary>One fixed independent blender child of a pose matcher. Blend
    /// the active local poses before mapping or calculating the search key.</summary>
    public BoneTransform[] Candidate(params (MotionClip Clip, float Weight)[] children) => Map(CandidateLocals(children));

    /// <summary>Published source locals at B046A2, before the ragdoll mapping.</summary>
    public BoneTransform[] CandidateLocals(params (MotionClip Clip, float Weight)[] children)
    {
        if (children.Length == 0 || !children.Any(c => c.Weight > 1.1920929e-7f && !c.Clip.Additive) ||
            children.Any(c => c.Clip.Rig != children[0].Clip.Rig || !(c.Weight >= 0 && c.Weight <= 1)))
            throw new ArgumentException("Expected a contributing group of clips on one rig.");
        var rig = children[0].Clip.Rig;
        var active = children.Where(c => c.Weight > 0)
            .Select(c => new BlendChild(ActivationPose(c.Clip), c.Weight)).ToArray();
        var result = active.Length == 1 ? active[0].Pose :
            GeneratorBlend.Generate(active, rig.Bones.Select(b => b.ReferencePose).ToArray());
        PoseFrame.PublishLocals(rig, result.Local, result.Valid);
        return result.Local;
    }

    private void MapChain(Chain chain, BoneTransform[] input, BoneTransform[] result)
    {
        static Vector3 Direction(Vector3 v)
        {
            float square = Dot(v, v);
            if (!(square > 0 && float.IsFinite(square)))
                throw new NotSupportedException("Degenerate skeleton chain direction.");
            return v * ReciprocalRoot(square);
        }
        var path = chain.Path;
        var start = Compose(input[chain.From], chain.StartOffset);
        var end = input[chain.End];
        // BECF70 folds the endpoint back through scaled reference transforms.
        // BED0D5 adds the start before subtracting it, even at large coordinates.
        var point = reference[path[^1]].Translation;
        for (int i = path.Length - 2; i > 0; i--)
        {
            var link = reference[path[i]];
            point = Rotate(link.Scale * point, link.Rotation) + link.Translation;
        }
        var current = Rotate(start.Scale * point, start.Rotation) + start.Translation;
        var desired = Rotate(chain.EndOffset, end.Rotation) + end.Translation;
        var turn = Align(Direction(current - start.Translation), Direction(desired - start.Translation));
        result[path[0]] = start with { Rotation = Multiply(turn, start.Rotation) };
        // BED1AE rebuilds only interior links. The end retains its previous mapping.
        for (int i = 1; i < path.Length - 1; i++)
            result[path[i]] = Compose(result[path[i-1]], reference[path[i]]);
    }

    public BoneTransform[] Map(ReadOnlySpan<BoneTransform> local) => MapModel(SourceModel(local), reference);

    internal BoneTransform[] Complete(ReadOnlySpan<BoneTransform> prefix)
    {
        var current = reference.ToArray();
        prefix.CopyTo(current);
        return current;
    }

    // AD8860 supplies the current animation locals for unmapped and
    // translation-locked bones, completing a short prefix with reference.
    internal (BoneTransform[] Model, BoneTransform[] Local) FromBodies(BoneTransform[] input,
        ReadOnlySpan<BoneTransform> prefix, bool release)
    {
        if (input.Length != SourceCount || prefix.Length > TargetCount)
            throw new ArgumentException("Pose and ragdoll mapper disagree.");
        if (chains.Length != 0)
            throw new NotSupportedException("Body insertion through chain mappings is not verified.");
        // AC9DD0, unlike ACA440, does not initialize the destination model.
        if (release)
        {
            var ready = new bool[TargetCount];
            foreach (var pair in pairs) ready[pair.To] = true;
            foreach (int i in unmapped) ready[i] = target[i] < 0 || ready[target[i]];
            if (ready.Contains(false))
                throw new NotSupportedException("Release requires complete destination coverage.");
        }
        var result = MapModel(input, Complete(prefix));
        return (result, ToLocal(result, prefix.Length));
    }

    internal BoneTransform[] DriveLocals(BoneTransform[] animation, float scale,
        ReadOnlySpan<BoneTransform> cache = default, BoneTransform root = default, float blend = 0)
    {
        var local = ToLocal(Map(animation), TargetCount);
        if (!cache.IsEmpty)
        {
            if (cache.Length != TargetCount) throw new ArgumentException("Expected a complete physical cache.");
            for (int i = 0; i < local.Length; i++)
            {
                var previous = Relative(target[i] < 0 ? root : cache[target[i]], cache[i]);
                local[i] = MotionClip.Blend(previous, local[i], blend);
            }
        }
        // AC8FE0 stores the reciprocal of the rounded game-unit scale
        // at +325BB84, one ULP above the controller conversion constant.
        float factor = (1f / CharacterJump.ToGame) * scale;
        for (int i = 0; i < local.Length; i++)
            local[i] = local[i] with { Translation = local[i].Translation * factor };
        return local;
    }

    internal BoneTransform[] TargetWorld(BoneTransform root, BoneTransform[] locals)
    {
        var result = new BoneTransform[TargetCount];
        for (int i = 0; i < result.Length; i++)
            result[i] = Compose(target[i] < 0 ? root : result[target[i]], locals[i]);
        return result;
    }

    private BoneTransform[] ToLocal(BoneTransform[] result, int count)
    {
        var local = new BoneTransform[count];
        for (int i = 0; i < local.Length; i++)
            local[i] = Relative(target[i] < 0 ? BoneTransform.Identity : result[target[i]], result[i]);
        return local;
    }

    private BoneTransform[] MapModel(BoneTransform[] input, BoneTransform[] current)
    {
        var result = Model(target, current);
        // File order: repeated destinations occur in shipped mappers.
        foreach (var (from, to, offset) in pairs) result[to] = Compose(input[from], offset);
        foreach (var chain in chains) MapChain(chain, input, result);
        foreach (int i in unmapped)
            result[i] = target[i] < 0 ? current[i] : Compose(result[target[i]], current[i]);
        // BF2340 replaces locked translations only, parent first.
        for (int i = 0; i < result.Length; i++)
            if (locked[i])
            {
                var t = current[i].Translation;
                if (target[i] >= 0)
                {
                    var parent = result[target[i]];
                    t = parent.Translation + Rotate(t, parent.Rotation);
                }
                result[i] = result[i] with { Translation = t };
            }
        return result;
    }
}
