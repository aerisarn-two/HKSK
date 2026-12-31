using System.Numerics;
using HKX2;

namespace HKSK.Simulation;

public sealed record RigidDrive(float HierarchyGain, float VelocityDamping, float AccelerationGain,
    float VelocityGain, float PositionGain, float PositionMaxLinearVelocity, float PositionMaxAngularVelocity,
    float SnapGain, float SnapMaxLinearVelocity, float SnapMaxAngularVelocity, float SnapMaxLinearDistance,
    float SnapMaxAngularDistance, float DurationToBlend);

public sealed record PoweredDrive(float MaxForce, float Tau, float Damping,
    float ProportionalRecoveryVelocity, float ConstantRecoveryVelocity);

public sealed record ModelMode(short Bone0, short Bone1, short Bone2, sbyte Mode);
public readonly record struct KeyframeTarget(short Bone, Vector4 Position, Quaternion Rotation, Vector3 Scale);

/// <summary>On-fractions of AE tracks 4–9, independent of palette assignment.</summary>
public readonly record struct DriveFractions(float Rigid, float BlendDuration, float Powered,
    float WorldFromModel, float Keyframed, float Targets);

/// <summary>Expanded AE output tracks 4–9. Null tracks have zero on-fraction. A null element
/// in a drive track denotes an unassigned palette index, not zero force.</summary>
public sealed partial class RagdollControls
{
    public string Generator { get; }
    public int BoneCount { get; }
    public RigidDrive?[]? Rigid { get; private set; }
    public float? BlendDuration { get; private set; }
    public PoweredDrive?[]? Powered { get; private set; }
    public ModelMode? WorldFromModel { get; private set; }
    public float[]? Keyframed { get; private set; }
    public KeyframeTarget[]? Targets { get; private set; }
    private DriveFractions? fractions;
    // Equal occupied bones do not imply equal native palette maps: a
    // previous merge can have expanded one of them to bone-index slots.
    private bool rigidExpanded, poweredExpanded;
    public DriveFractions Fractions => fractions ?? new(Rigid == null ? 0 : 1, BlendDuration == null ? 0 : 1,
        Powered == null ? 0 : 1, WorldFromModel == null ? 0 : 1, Keyframed == null ? 0 : 1, Targets == null ? 0 : 1);
    public bool ReplacedSourcePose { get; private init; }

    internal RagdollControls(string generator, int boneCount)
    {
        if (boneCount is < 0 or > 127)
            throw new NotSupportedException("Expected a ragdoll with signed-byte drive palette indices.");
        Generator = generator;
        BoneCount = boneCount;
    }

    // Each wrapper inherits the child's tracks. Keep a private copy for
    // writers that replace only a subset of a drive palette.
    internal RagdollControls CopyFor(string generator) => new(generator, BoneCount)
    {
        Rigid = Rigid?.ToArray(), BlendDuration = BlendDuration, Powered = Powered?.ToArray(),
        WorldFromModel = WorldFromModel, Keyframed = Keyframed?.ToArray(), Targets = Targets?.ToArray(),
        fractions = this.fractions, rigidExpanded = this.rigidExpanded, poweredExpanded = this.poweredExpanded
    };

    /// <summary>Generate a list of resolved live members on fresh tracks.
    /// Set activate for saved inputs: 59850 clears every target's validity
    /// before generation, without changing its bone or transform.</summary>
    public static RagdollControls Generate(int boneCount, IEnumerable<hkbModifier> modifiers,
        float timeOffset = 0, bool activate = false)
    {
        var result = new RagdollControls("", boneCount);
        foreach (var node in modifiers)
        {
            if (node.m_variableBindingSet?.m_bindings.Count > 0)
                throw new NotSupportedException($"Resolve bindings before generating {node.m_name}.");
            Validate(node, boneCount);
            if (node.m_enable && timeOffset == 0) result.Apply(node, activate);
        }
        return result;
    }

    internal static void Validate(hkbModifier node, int count)
    {
        var indices = node switch
        {
            hkbKeyframeBonesModifier k => k.m_keyframedBonesList,
            hkbRigidBodyRagdollControlsModifier r => r.m_bones,
            hkbPoweredRagdollControlsModifier p when !(p.m_boneWeights?.m_variableBindingSet?.m_bindings.Count > 0)
                && !(p.m_boneWeights?.m_boneWeights.Count > count) => p.m_bones,
            _ => throw new NotSupportedException($"Unsupported ragdoll control: {node.m_name}.")
        };
        if (indices?.m_variableBindingSet?.m_bindings.Count > 0 ||
            node is not hkbKeyframeBonesModifier && indices?.m_boneIndices.Any(i => (uint)i >= count) == true)
            throw new NotSupportedException($"Expected fixed, valid drive indices on {node.m_name}.");
    }

    internal static bool CanShare(hkbModifier node) =>
        node.m_enable && node.m_variableBindingSet == null && node switch
        {
            hkbKeyframeBonesModifier k => k.m_keyframedBonesList?.m_variableBindingSet == null &&
                k.m_keyframeInfo.Count == 0,
            hkbRigidBodyRagdollControlsModifier r => r.m_bones?.m_variableBindingSet == null,
            hkbPoweredRagdollControlsModifier p => p.m_bones?.m_variableBindingSet == null &&
                p.m_boneWeights?.m_variableBindingSet == null,
            _ => false
        };

    private void Assign<T>(T?[] track, hkbBoneIndexArray? bones, T value, ref bool expanded) where T : class
    {
        // 59287 -> 59306 replaces only slots covered by the new palette.
        if (bones?.m_boneIndices is { Count: > 0 } indices)
        {
            if (!expanded && Array.Exists(track, item => item != null))
                for (int i = 0; i < track.Length; i++)
                    expanded |= (track[i] != null) != indices.Contains((short)i);
            foreach (int i in indices) track[i] = value;
        }
        else Array.Fill(track, value);
    }

    private void WriteTargets(hkbKeyframeBonesModifier key)
    {
        if (key.m_keyframeInfo.Count == 0) return;
        // B28C4A limits the input prefix before checking validity.
        // The sort keeps duplicates, but the lookup uses the last row.
        var indices = new List<short>();
        var rows = new Dictionary<short, KeyframeTarget>();
        foreach (var t in key.m_keyframeInfo.Take(BoneCount))
        {
            if (!t.m_isValid) continue;
            if ((uint)t.m_boneIndex >= BoneCount) throw new InvalidDataException("Invalid keyframe target bone.");
            indices.Add(t.m_boneIndex);
            rows[t.m_boneIndex] = new(t.m_boneIndex, t.m_keyframedPosition, t.m_keyframedRotation, Vector3.One);
        }
        if (indices.Count == 0) return;
        // At unit weight AEE6B0 publishes the count on first copy.
        // With two populated inputs AEE88C clears it and the merge never
        // republishes it. B28F04 still sets the on-fraction to one.
        indices.Sort();
        Targets = Targets is { Length: > 0 } ? [] : indices.Select(i => rows[i]).ToArray();
    }

    internal void Apply(hkbModifier node, bool activate)
    {
        switch (node)
        {
            case hkbKeyframeBonesModifier key:
                // B29087 clears the complete track even for an empty list.
                if (BoneCount == 0) break;
                if (!activate) WriteTargets(key);
                Keyframed = new float[BoneCount];
                if (fractions is { } mask) fractions = mask with { Keyframed = 1 };
                foreach (int i in key.m_keyframedBonesList?.m_boneIndices ?? [])
                    if ((uint)i < BoneCount) Keyframed[i] = 1;
                break;
            case hkbRigidBodyRagdollControlsModifier rigid:
                var r = rigid.m_controlData.m_keyFrameHierarchyControlData;
                BlendDuration = rigid.m_controlData.m_durationToBlend;
                if (fractions is { } duration) fractions = duration with { BlendDuration = 1 };
                if (BoneCount == 0 || rigid.m_bones?.m_boneIndices.Count > BoneCount) break;
                if (fractions is { } rb) fractions = rb with { Rigid = 1 };
                Assign(Rigid ??= new RigidDrive?[BoneCount], rigid.m_bones,
                    new RigidDrive(r.m_hierarchyGain, r.m_velocityDamping, r.m_accelerationGain, r.m_velocityGain,
                        r.m_positionGain, r.m_positionMaxLinearVelocity, r.m_positionMaxAngularVelocity,
                        r.m_snapGain, r.m_snapMaxLinearVelocity, r.m_snapMaxAngularVelocity,
                        r.m_snapMaxLinearDistance, r.m_snapMaxAngularDistance, BlendDuration.Value), ref rigidExpanded);
                break;
            case hkbPoweredRagdollControlsModifier powered:
                var mode = powered.m_worldFromModelModeData;
                if (mode.m_mode != 3)
                {
                    WorldFromModel = new(mode.m_poseMatchingBone0, mode.m_poseMatchingBone1, mode.m_poseMatchingBone2, mode.m_mode);
                    if (fractions is { } world) fractions = world with { WorldFromModel = 1 };
                }
                if (BoneCount == 0 || powered.m_bones?.m_boneIndices.Count > BoneCount) break;
                if (fractions is { } motors) fractions = motors with { Powered = 1 };
                var p = powered.m_controlData;
                var value = new PoweredDrive(p.m_maxForce, p.m_tau, p.m_damping,
                    p.m_proportionalRecoveryVelocity, p.m_constantRecoveryVelocity);
                Powered ??= new PoweredDrive?[BoneCount];
                if (powered.m_boneWeights?.m_boneWeights is not { Count: > 0 } weights)
                    Assign(Powered, powered.m_bones, value, ref poweredExpanded);
                else
                {
                    // B28513 selects a different path: weights supersede the
                    // index list, affect only force and default to one.
                    for (int i = 0; i < BoneCount; i++)
                        Powered[i] = i < weights.Count ? value with { MaxForce = value.MaxForce * weights[i] } : value;
                }
                break;
        }
    }
}
