namespace HKSK.Simulation;

/// <summary>Flags observed at NiAVObject +F4. Preserve all unrelated bits.</summary>
[Flags]
public enum SequenceObjectFlags : uint
{
    None = 0, AppCulled = 1, UpdateTransform = 2, LoadedMask = 0xe, ClearOnLoad = 0x10,
    TransformTarget = 0x80, CopyParentWorld = 1 << 9, StaticBound = 1 << 13,
    PropertyControllers = 1 << 18, BoundUnchanged = 1 << 22
}

[Flags]
public enum SequenceUpdateFlags : uint
{
    None = 0, Controllers = 1, DeferParticles = 2, ParticlesDeferred = 1 << 8, BecameVisible = 0x1000
}

/// <summary>One persistent NiAVObject visited by a manager-controlled NiVisController.</summary>
public sealed class SequenceVisibility(SequenceObjectFlags flags)
{
    public SequenceObjectFlags Flags { get; private set; } = flags;
    public bool Visible => (Flags & SequenceObjectFlags.AppCulled) == 0;

    // EE064F normalizes the serialized word before any controller visits.
    public static SequenceVisibility FromSaved(SequenceObjectFlags saved) =>
        new((saved & ~SequenceObjectFlags.ClearOnLoad) | SequenceObjectFlags.LoadedMask);

    internal void BoundChanged() => Flags &= ~SequenceObjectFlags.BoundUnchanged;
    public void MarkParticleBoundTransition() => Flags |= SequenceObjectFlags.BoundUnchanged;

    // F8A340 updates the caller's flag only on a hidden-to-visible edge.
    public void Apply(bool? value, ref SequenceUpdateFlags update)
    {
        if (!value.HasValue) return;
        if (value.Value)
        {
            if (!Visible) update |= SequenceUpdateFlags.BecameVisible;
            Flags &= ~SequenceObjectFlags.AppCulled;
        }
        else Flags |= SequenceObjectFlags.AppCulled;
    }
}

/// <summary>FC1790 → FB57D0 → F9D7B0 for drag and bomb modifiers.
/// Returns true only on an actual slot-40 call.</summary>
public sealed class SequenceModifierActive(bool active)
{
    public bool Active { get; private set; } = active;

    public bool Apply(bool? value)
    {
        if (!value.HasValue || value.Value == Active) return false;
        Active = value.Value;
        return true;
    }
}
