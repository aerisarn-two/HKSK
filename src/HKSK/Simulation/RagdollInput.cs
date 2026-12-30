using System.Numerics;
using HKX2;

namespace HKSK.Simulation;

/// <summary>One externally sampled set of rigid bodies shared by all
/// active branches. Dictionaries are indexed by ragdoll bone, not body.</summary>
public sealed record RagdollSample(IReadOnlyDictionary<int, Vector3> Positions,
    IReadOnlyDictionary<int, Vector3> Velocities);

public sealed record MatchState(string Generator, string Clip, int Current, int Best, float Error,
    float TimeSinceBetter, bool Playing, bool ResetPending, float[] Weights);

/// <summary>Character setup and live world-space inputs for pose matching.
/// Publish a sample before activation and before each graph step.</summary>
public sealed class RagdollInput(RagdollMapper mapper, Vector3 up, RagdollSample initial)
{
    public RagdollSample Sample { get; set; } = initial;
    public RagdollMapper Mapper { get; } = mapper;
    public Vector3 Up { get; } = up;

    internal MatchPoints Points(hkbPoseMatchingGenerator node) =>
        Points(node.m_rootBoneIndex, node.m_otherBoneIndex, node.m_anotherBoneIndex, node.m_name);

    internal MatchPoints Points(int root, int other, int another, string name)
    {
        Vector3 Position(int i) => (uint)i < Mapper.TargetCount && Sample.Positions.TryGetValue(i, out var p)
            && float.IsFinite(p.LengthSquared()) ? p :
            throw new InvalidDataException($"Missing or invalid world position for ragdoll bone {i} on {name}.");
        return new(Position(root), Position(other), Position(another));
    }

    internal Vector3 Velocity(hkbPoseMatchingGenerator node)
    {
        int i = node.m_pelvisIndex;
        if ((uint)i >= Mapper.TargetCount) return default;
        return Sample.Velocities.TryGetValue(i, out var v) && float.IsFinite(v.LengthSquared()) ? v :
            throw new InvalidDataException($"Missing or invalid pelvis velocity for ragdoll bone {i} on {node.m_name}.");
    }
}
