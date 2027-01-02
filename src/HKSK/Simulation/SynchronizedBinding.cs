using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>Private transform binding for a BSSynchronizedClipGenerator.
/// The mark is sampled separately from the actor's skeletal tracks.</summary>
public sealed class SynchronizedBinding
{
    public int MarkTrack { get; }
    public int BoneCount { get; }
    public int TransformCount { get; }
    public IReadOnlyList<short> TrackToBone { get; }

    public SynchronizedBinding(IReadOnlyList<string> bones, IReadOnlyList<string?> annotations,
        int transformCount, int originalMapLength, string? prefix)
    {
        if (bones.Count > short.MaxValue - 1 || transformCount is < 0 or > short.MaxValue || originalMapLength < 0)
            throw new ArgumentOutOfRangeException();
        BoneCount = bones.Count;
        TransformCount = transformCount;
        Dictionary<string, int> first = new(StringComparer.Ordinal);
        for (int i = 0; i < annotations.Count; i++)
            if (annotations[i] is { } name) first.TryAdd(name, i);
        // BB1300 substitutes NPC; BBD390 builds its string directly
        // from the nullable pointer, so driver bones have no prefix.
        MarkTrack = first.GetValueOrDefault(prefix ?? "NPC", -1);
        short[]? map = null;
        for (int bone = 0; bone < bones.Count; bone++)
        {
            if (!first.TryGetValue(prefix + bones[bone], out int track)) continue;
            if (map == null)
            {
                // BBC840 retains the larger width and uses boneCount+1
                // for every unmatched track, including the other actor.
                map = new short[Math.Max(transformCount, originalMapLength)];
                Array.Fill(map, (short)(bones.Count + 1));
            }
            if (track < map.Length) map[track] = (short)bone;
        }
        TrackToBone = Array.AsReadOnly(map ?? []);
    }

    public BoneTransform StartMark(SplineSampler animation)
    {
        if (MarkTrack < 0) return BoneTransform.Identity;
        if (animation.TrackCount != TransformCount || MarkTrack >= TransformCount)
            throw new InvalidDataException("Invalid synchronized mark track.");
        var sample = new BoneTransform[TransformCount];
        animation.Sample(0, sample);
        return sample[MarkTrack];
    }
}
