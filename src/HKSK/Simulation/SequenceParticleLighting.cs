namespace HKSK.Simulation;

[Flags]
public enum SequenceParticleShaderFlags : ulong
{
    None = 0,
    EffectLighting = 1UL << 62
}

/// <summary>Ordered strong references appended by the SE post-update
/// callback. Consumption and release belong to the renderer.</summary>
public sealed class SequenceParticleLighting<T> where T : notnull
{
    private readonly List<T> pending = [];
    public IReadOnlyList<T> Pending => pending;
    public int Capacity => pending.Capacity;

    // 14EC060 always selects +1C8, including for zero active rows.
    // CE0A20 can refuse growth; 222820 retains only successful appends.
    public bool Publish(T system, SequenceParticleShaderFlags? shader, Func<int, bool>? allocate = null)
    {
        if (shader is not { } flags || (flags & SequenceParticleShaderFlags.EffectLighting) == 0) return false;
        if (pending.Count == Capacity)
        {
            int next = Capacity == 0 ? 4 : checked(Capacity * 2);
            if (allocate != null && !allocate(next)) return false;
            pending.Capacity = next;
        }
        pending.Add(system);
        return true;
    }
}
