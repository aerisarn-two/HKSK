using HKX2;

namespace HKSK.Simulation;

public sealed record RigidDrive(float HierarchyGain, float VelocityDamping, float AccelerationGain,
    float VelocityGain, float PositionGain, float PositionMaxLinearVelocity, float PositionMaxAngularVelocity,
    float SnapGain, float SnapMaxLinearVelocity, float SnapMaxAngularVelocity, float SnapMaxLinearDistance,
    float SnapMaxAngularDistance, float DurationToBlend);

public sealed record PoweredDrive(float MaxForce, float Tau, float Damping,
    float ProportionalRecoveryVelocity, float ConstantRecoveryVelocity);

public sealed record ModelMode(short Bone0, short Bone1, short Bone2, sbyte Mode);

/// <summary>Expanded AE output tracks 4–8 of one modifier generator, before
/// transition blending. Null tracks have zero on-fraction. A null element
/// in a drive track denotes an unassigned palette index, not zero force.</summary>
public sealed class RagdollControls
{
    public string Generator { get; }
    public int BoneCount { get; }
    public RigidDrive?[]? Rigid { get; private set; }
    public float? BlendDuration { get; private set; }
    public PoweredDrive?[]? Powered { get; private set; }
    public ModelMode? WorldFromModel { get; private set; }
    public float[]? Keyframed { get; private set; }

    internal RagdollControls(string generator, int boneCount)
    {
        if (boneCount is < 0 or > 127)
            throw new NotSupportedException("Expected a ragdoll with signed-byte drive palette indices.");
        Generator = generator;
        BoneCount = boneCount;
    }

    /// <summary>Generate an ordered, fixed-enabled list on fresh tracks.</summary>
    public static RagdollControls Generate(int boneCount, IEnumerable<hkbModifier> modifiers, float timeOffset = 0)
    {
        var result = new RagdollControls("", boneCount);
        foreach (var node in modifiers)
        {
            if (node.m_variableBindingSet?.m_bindings.Count > 0)
                throw new NotSupportedException($"Resolve bindings before generating {node.m_name}.");
            Validate(node, boneCount);
            if (node.m_enable && timeOffset == 0) result.Apply(node);
        }
        return result;
    }

    internal static void Validate(hkbModifier node, int count)
    {
        var indices = node switch
        {
            hkbKeyframeBonesModifier k when k.m_keyframeInfo.Count == 0 => k.m_keyframedBonesList,
            hkbRigidBodyRagdollControlsModifier r => r.m_bones,
            hkbPoweredRagdollControlsModifier p when !(p.m_boneWeights?.m_variableBindingSet?.m_bindings.Count > 0)
                && !(p.m_boneWeights?.m_boneWeights.Count > count) => p.m_bones,
            _ => throw new NotSupportedException($"Unsupported ragdoll control or explicit keyframe targets: {node.m_name}.")
        };
        if (indices?.m_variableBindingSet?.m_bindings.Count > 0 ||
            node is not hkbKeyframeBonesModifier && indices?.m_boneIndices.Any(i => (uint)i >= count) == true)
            throw new NotSupportedException($"Expected fixed, valid drive indices on {node.m_name}.");
    }

    private void Assign<T>(T?[] track, hkbBoneIndexArray? bones, T value) where T : class
    {
        // 59287 -> 59306 replaces only slots covered by the new palette.
        if (bones?.m_boneIndices is { Count: > 0 } indices)
            foreach (int i in indices) track[i] = value;
        else Array.Fill(track, value);
    }

    internal void Apply(hkbModifier node)
    {
        switch (node)
        {
            case hkbKeyframeBonesModifier key:
                // B29087 clears the complete track even for an empty list.
                if (BoneCount == 0) break;
                Keyframed = new float[BoneCount];
                foreach (int i in key.m_keyframedBonesList?.m_boneIndices ?? [])
                    if ((uint)i < BoneCount) Keyframed[i] = 1;
                break;
            case hkbRigidBodyRagdollControlsModifier rigid:
                var r = rigid.m_controlData.m_keyFrameHierarchyControlData;
                BlendDuration = rigid.m_controlData.m_durationToBlend;
                if (BoneCount == 0 || rigid.m_bones?.m_boneIndices.Count > BoneCount) break;
                Assign(Rigid ??= new RigidDrive?[BoneCount], rigid.m_bones,
                    new RigidDrive(r.m_hierarchyGain, r.m_velocityDamping, r.m_accelerationGain, r.m_velocityGain,
                        r.m_positionGain, r.m_positionMaxLinearVelocity, r.m_positionMaxAngularVelocity,
                        r.m_snapGain, r.m_snapMaxLinearVelocity, r.m_snapMaxAngularVelocity,
                        r.m_snapMaxLinearDistance, r.m_snapMaxAngularDistance, BlendDuration.Value));
                break;
            case hkbPoweredRagdollControlsModifier powered:
                var mode = powered.m_worldFromModelModeData;
                if (mode.m_mode != 3)
                    WorldFromModel = new(mode.m_poseMatchingBone0, mode.m_poseMatchingBone1, mode.m_poseMatchingBone2, mode.m_mode);
                if (BoneCount == 0 || powered.m_bones?.m_boneIndices.Count > BoneCount) break;
                var p = powered.m_controlData;
                var value = new PoweredDrive(p.m_maxForce, p.m_tau, p.m_damping,
                    p.m_proportionalRecoveryVelocity, p.m_constantRecoveryVelocity);
                Powered ??= new PoweredDrive?[BoneCount];
                if (powered.m_boneWeights?.m_boneWeights is not { Count: > 0 } weights)
                    Assign(Powered, powered.m_bones, value);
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
