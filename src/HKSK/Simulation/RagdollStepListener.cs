namespace HKSK.Simulation;

/// <summary>One GraphPhysicsStepListener shared by the worlds in a serial
/// simulation. Wrappers and worlds are stable object identities. Callbacks
/// must not mutate the registry.</summary>
public sealed class RagdollStepListener<T> where T : class
{
    private readonly HashSet<object> worlds = new(ReferenceEqualityComparer.Instance);
    private readonly T?[] first = new T[30];
    private readonly List<T> overflow = [];
    private int used;

    public bool Attached(object world) => worlds.Contains(world);
    public int OverflowCapacity => overflow.Capacity;
    public IEnumerable<T> Pending => first.Take(used).OfType<T>().Concat(overflow);

    /// <summary>BD9AD0 searches only the currently writable array. Once
    /// the first 30 slots fill, a repeated wrapper can be retained twice.
    /// 104FA60 attaches the listener once per world even for a duplicate.</summary>
    public void Register(T wrapper, object world)
    {
        ArgumentNullException.ThrowIfNull(wrapper);
        ArgumentNullException.ThrowIfNull(world);
        if (used < first.Length)
        {
            if (!Array.Exists(first, entry => ReferenceEquals(entry, wrapper))) first[used++] = wrapper;
        }
        else if (!overflow.Exists(entry => ReferenceEquals(entry, wrapper))) overflow.Add(wrapper);
        worlds.Add(world);
    }

    /// <summary>104B157 → BC9810. Each substep visits the whole shared list.</summary>
    public void Before(object world, float fraction, float delta, Action<T, float, float> visit)
    {
        if (!Attached(world)) return;
        for (int i = 0; i < used; i++) visit(first[i]!, fraction, delta);
        foreach (var wrapper in overflow) visit(wrapper, fraction, delta);
    }

    /// <summary>104B310 → BC9920 releases inline references after each
    /// visit and overflow references together at the end. 104B3F8 clears
    /// only the calling world's listener list.</summary>
    public void After(object world, Action<T> visit)
    {
        if (!Attached(world)) return;
        for (int i = 0; i < used; i++)
        {
            visit(first[i]!);
            first[i] = null;
        }
        foreach (var wrapper in overflow) visit(wrapper);
        used = 0;
        overflow.Clear();
        overflow.Capacity = 0;
        worlds.Remove(world);
    }
}
