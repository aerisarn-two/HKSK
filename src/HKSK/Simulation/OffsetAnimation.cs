using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>One live BSOffsetAnimationGenerator with a resident additive
/// binding. The offset asset supplies samples, not a playing control.</summary>
public sealed class OffsetAnimation
{
    private const float Epsilon = 1.1920929e-7f;
    private readonly MotionClip clip;
    private readonly BoneTransform[] offsets;
    private readonly int[] indices;
    private readonly float range;

    public float Percentage { get; private set; }
    public int Frame { get; private set; } = -1;
    public ReadOnlySpan<int> BoneIndices => indices;
    public bool Empty { get; private set; } = true;

    public OffsetAnimation(MotionClip clip, float start, float end)
    {
        if (!clip.Additive || clip.FrameCount < 2 || clip.Mirrored)
            throw new NotSupportedException($"Expected an additive offset binding with at least two keys: {clip.Name}.");
        range = end - start;
        if (!(range > 0 && float.IsFinite(range))) throw new ArgumentOutOfRangeException(nameof(end));
        this.clip = clip;
        offsets = new BoneTransform[clip.Rig.Count];
        indices = new int[clip.TrackCount];
    }

    /// <summary>BB4E00: update on activation and after each input copy.</summary>
    public void Update(float value)
    {
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        // BB4E4E divides the raw input by the width, without subtracting start.
        float percentage = range > Epsilon ? Math.Clamp(value / range, 0, 1) : 0;
        if (Frame >= 0 && MathF.Abs(percentage - Percentage) <= Epsilon) return;
        Percentage = percentage;
        int intervals = clip.FrameCount - 1;
        float duration = clip.AssetDuration;
        float first = duration * (1f / intervals);
        float time = (duration - first) * percentage + first;
        int frame = Math.Min((int)(time / duration * intervals), intervals - 1);
        // The entire sample, including its fractional part, is held until
        // the lower key changes. The final key shares the last interval.
        if (Frame == frame) return;
        clip.Sample(time, offsets, 1, resolved: true);
        Frame = frame;
        Empty = true;
        for (int i = 0; i < indices.Length; i++)
        {
            int bone = clip.BoundBone(i);
            indices[i] = NearIdentity(offsets[bone]) ? -1 : bone;
            if (indices[i] >= 0) Empty = false;
        }
    }

    // AA8470 compares the individual lanes after hemisphere selection.
    private static bool NearIdentity(BoneTransform t)
    {
        const float tolerance = .001f;
        static bool Small(float x) => MathF.Abs(x) <= tolerance;
        var q = t.Rotation;
        return Small(t.Translation.X) && Small(t.Translation.Y) && Small(t.Translation.Z) &&
            Small(t.Scale.X - 1) && Small(t.Scale.Y - 1) && Small(t.Scale.Z - 1) &&
            Small(q.X) && Small(q.Y) && Small(q.Z) && Small(MathF.Abs(q.W) - 1);
    }

    /// <summary>BB4C80 → BBD9D0: compose onto valid locals in a private
    /// copy of the default output. Neither root track is adjusted.</summary>
    public GeneratorPose Generate(GeneratorPose basis)
    {
        if (Frame < 0) throw new InvalidOperationException("Offset animation has not been activated.");
        var local = basis.Local.ToArray();
        if (!Empty)
            foreach (int bone in indices)
                if ((uint)bone < local.Length && basis.Has(bone))
                    local[bone] = RagdollMapper.Compose(offsets[bone], local[bone]);
        return basis with { Local = local, Valid = basis.Valid?.ToArray() };
    }
}
