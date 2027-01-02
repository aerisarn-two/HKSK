using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>Character binding lookup is independent of the provider's
/// acquisition decision. A null result means the slot is not populated.</summary>
public sealed record OffsetBinding(Func<MotionClip?> Lookup, Func<bool>? Acquire = null,
    Action? Release = null, Action? NonAdditive = null);

/// <summary>Active BSOffsetAnimationGenerator user data (BB48A0 / BB4B70).</summary>
public enum OffsetState { Inactive = 0, Waiting = 8, Acquired = 12 }

/// <summary>One BSOffsetAnimationGenerator instance. The offset asset
/// supplies private samples, not a playing control.</summary>
public sealed class OffsetAnimation
{
    private const float Epsilon = 1.1920929e-7f;
    private readonly OffsetBinding binding;
    private BoneTransform[] offsets = [];
    private int[] indices = [];
    private readonly float range;

    public OffsetState State { get; private set; }
    public float Percentage { get; private set; }
    public int Frame { get; private set; } = -1;
    public ReadOnlySpan<int> BoneIndices => Ready ? indices : [];
    public bool Ready { get; private set; }
    public bool Empty { get; private set; } = true;

    public OffsetAnimation(MotionClip clip, float start, float end)
        : this(new OffsetBinding(() => clip), start, end) { }

    public OffsetAnimation(OffsetBinding binding, float start, float end)
    {
        this.binding = binding;
        range = end - start;
        if (!float.IsFinite(range)) throw new ArgumentOutOfRangeException(nameof(end));
    }

    /// <summary>BB4940 clears both array sizes and the ready bit, but
    /// keeps the cached lower key on an in-place reactivation.</summary>
    public void Deactivate()
    {
        if (State == OffsetState.Acquired) binding.Release?.Invoke();
        State = OffsetState.Inactive;
        Ready = false;
    }

    /// <summary>BB4E00: update on activation and after each input copy.</summary>
    public void Update(float value)
    {
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (State != OffsetState.Acquired)
        {
            State = binding.Acquire?.Invoke() == false ? OffsetState.Waiting : OffsetState.Acquired;
            if (State == OffsetState.Waiting) return;
        }
        // BB4E4E divides the raw input by the width, without subtracting start.
        float percentage = range > Epsilon ? Math.Clamp(value / range, 0, 1) : 0;
        if (Ready && MathF.Abs(percentage - Percentage) <= Epsilon) return;
        Percentage = percentage;
        // BB4F8A / BB4F93: an unavailable slot and a normal binding both
        // leave the default output intact. Only the latter logs a warning.
        var clip = binding.Lookup();
        if (clip == null || !clip.Additive)
        {
            Empty = true;
            if (clip != null) binding.NonAdditive?.Invoke();
            return;
        }
        if (clip.FrameCount < 2 || clip.Mirrored)
            throw new NotSupportedException($"Expected an unmirrored offset with at least two keys: {clip.Name}.");
        if (clip.TrackCount > clip.Rig.Count)
            throw new NotSupportedException($"Wider source skeleton on private offset {clip.Name}.");
        int intervals = clip.FrameCount - 1;
        float duration = clip.AssetDuration;
        float first = duration * (1f / intervals);
        float time = (duration - first) * percentage + first;
        int frame = Math.Min((int)(time / duration * intervals), intervals - 1);
        // The entire sample, including its fractional part, is held until
        // the lower key changes. The final key shares the last interval.
        if (Frame == frame) return;
        if (!Ready)
        {
            if (offsets.Length != clip.Rig.Count) offsets = new BoneTransform[clip.Rig.Count];
            if (indices.Length != clip.TrackCount) indices = new int[clip.TrackCount];
        }
        else if (offsets.Length != clip.Rig.Count || indices.Length != clip.TrackCount)
            throw new NotSupportedException("Changing offset track layout while active.");
        clip.Sample(time, offsets, 1, resolved: true);
        Ready = true;
        Frame = frame;
        Empty = true;
        for (int i = 0; i < indices.Length; i++)
        {
            int bone = clip.BoundBone(i);
            indices[i] = bone >= offsets.Length || NearIdentity(offsets[bone]) ? -1 : bone;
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
        if (State == OffsetState.Inactive) throw new InvalidOperationException("Offset animation has not been activated.");
        var local = basis.Local.ToArray();
        if (Ready && !Empty)
            foreach (int bone in indices)
                if ((uint)bone < local.Length && basis.Has(bone))
                    local[bone] = RagdollMapper.Compose(offsets[bone], local[bone]);
        return basis with { Local = local, Valid = basis.Valid?.ToArray() };
    }
}
