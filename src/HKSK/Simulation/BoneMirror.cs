using System.Numerics;
using HKFBX.Model;
using HKX2;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Character-local reflection frames for hkbClipGenerator flag 4.</summary>
public sealed class BoneMirror
{
    private readonly int[] pairs;
    private readonly Quaternion[] frames;
    public Skeleton Rig { get; }
    public int Partner(int bone) => pairs[bone];
    public Quaternion Frame(int bone) => frames[bone + 1];

    // BFCFAC: order matters. BFCF6F accepts the first absolute dot
    // of at least .9, not the closest orientation.
    private const float H = .70710677f;
    private static readonly Quaternion[] canonical =
    [
        new(1,0,0,0), new(0,1,0,0), new(0,0,1,0), Quaternion.Identity,
        new(H,H,0,0), new(H,-H,0,0), new(0,H,H,0), new(0,H,-H,0),
        new(0,0,H,H), new(0,0,H,-H), new(H,0,H,0), new(H,0,-H,0),
        new(0,H,0,H), new(0,H,0,-H), new(H,0,0,H), new(H,0,0,-H),
        new(.5f,.5f,.5f,.5f), new(.5f,.5f,.5f,-.5f), new(.5f,.5f,-.5f,.5f), new(.5f,.5f,-.5f,-.5f),
        new(.5f,-.5f,.5f,.5f), new(.5f,-.5f,.5f,-.5f), new(.5f,-.5f,-.5f,.5f), new(.5f,-.5f,-.5f,-.5f)
    ];

    private static float Dot4(Quaternion a, Quaternion b) =>
        (a.X*b.X + a.Z*b.Z) + (a.Y*b.Y + a.W*b.W);

    public BoneMirror(Skeleton rig, hkbMirroredSkeletonInfo info)
    {
        Rig = rig;
        var axis = info.m_mirrorAxis;
        if (axis.X != 1 || axis.Y != 0 || axis.Z != 0 || axis.W != 0)
            throw new NotSupportedException($"Expected the Skyrim X mirror axis on {rig.Name}.");
        // BFBE78 initializes self pairs before AFFF3D copies the saved map.
        pairs = info.m_bonePairMap.Count == 0 ? Enumerable.Range(0, rig.Count).ToArray() :
            info.m_bonePairMap.Select(i => (int)i).ToArray();
        if (pairs.Length != rig.Count || pairs.Where((p, i) => (uint)p >= rig.Count || pairs[p] != i).Any())
            throw new InvalidDataException($"Invalid mirror pairs on {rig.Name}.");
        frames = new Quaternion[rig.Count+1];
        frames[0] = new(axis.X, axis.Y, axis.Z, axis.W);
        var model = new Quaternion[rig.Count];
        for (int i = 0; i < rig.Count; i++)
        {
            var bone = rig.Bones[i];
            if (bone.ParentIndex < -1 || bone.ParentIndex >= i)
                throw new InvalidDataException($"Invalid mirror parent on {rig.Name}.");
            var local = bone.ReferencePose.Rotation;
            model[i] = bone.ParentIndex < 0 ? local : Multiply(model[bone.ParentIndex], local);
        }
        for (int i = 0; i < rig.Count; i++)
        {
            // BFC490: inverse(model[i]) * mirrorAxis * model[partner].
            var rotation = Quaternion.Conjugate(model[i]);
            var side = MotionClip.Unit(Multiply(Multiply(rotation, frames[0]), model[pairs[i]]));
            foreach (var candidate in canonical)
                if (MathF.Abs(Dot4(candidate, side)) >= .9f)
                {
                    side = candidate;
                    break;
                }
            frames[i+1] = side;
        }
    }

    // B1D7FF has already exchanged the bone indices. BFBF80 reflects
    // in the destination parent's frame, preserving scale and quaternion length.
    public BoneTransform Reflect(int destination, BoneTransform value, bool additive = false)
    {
        var parent = Frame(Rig.Bones[destination].ParentIndex);
        // AEB2E7 -> B1D818: deltas use the parent frame on both sides.
        var side = additive ? parent : Frame(destination);
        var q = value.Rotation;
        var u = new Vector3(side.X, side.Y, side.Z);
        var v = new Vector3(q.X, q.Y, q.Z);
        var relative = new Quaternion(Cross(u, v) - u * q.W + v * side.W, Dot4(side, q));
        return new(-Rotate(value.Translation, parent), Multiply(parent, relative), value.Scale);
    }

    // BFBF60 uses the root's parent for both frames, i.e. the character X axis.
    internal static BoneTransform Motion(BoneTransform value) =>
        new(new(-value.Translation.X, value.Translation.Y, value.Translation.Z),
            new(value.Rotation.X, -value.Rotation.Y, -value.Rotation.Z, value.Rotation.W), value.Scale);
}
