using HKX2;

namespace HKSK.Simulation;

/// <summary>Three resource-key words compared by BE8D76..BE8D9C.</summary>
public readonly record struct AnimationKey(uint First, uint Second, uint Third);

/// <summary>Decoded root, which may have no animation container or bindings.</summary>
public sealed record AnimationRoot(hkaAnimationBinding? FirstBinding);

/// <summary>One resident handle identity. A null result denotes a missing root.</summary>
public sealed class ResidentAnimation(Func<AnimationRoot?> load)
{
    internal AnimationRoot? Load() => load();
}

public readonly record struct AnimationEntry(AnimationKey Key, ResidentAnimation Resource);

// BE8E66 stores 12 only for a successful reference or an empty key.
public enum AnimationUse { None = 0, Unavailable = 4, Pending = 8, Referenced = 12 }

/// <summary>Serial BE8630/BE87D0/BE8940 calls for one character.
/// Ordinary indices precede appended synchronized indices. The provider
/// table may be shared; counts and character bindings are project-local.</summary>
public sealed class AnimationProvider
{
    private sealed class Entry(AnimationKey key)
    {
        public readonly AnimationKey Key = key;
        public ResidentAnimation? Owner;
        public AnimationRoot? Loaded;
        public hkaAnimationBinding? Published;
        public int Count;
        public bool Seen;
    }

    private readonly Entry[] entries;
    private readonly IReadOnlyList<AnimationEntry> resident;
    private readonly SynchronizedSlot[] slots;
    private readonly byte[] references;
    private readonly Func<string, int> lookup;
    private readonly AnimationRequests? requests;

    public AnimationProvider(IEnumerable<AnimationKey> keys, IReadOnlyList<AnimationEntry> resident,
        IEnumerable<SynchronizedSlot> synchronized, Func<string, int> lookup, AnimationRequests? requests = null)
    {
        entries = keys.Select(k => new Entry(k)).ToArray();
        this.resident = resident;
        slots = synchronized.ToArray();
        references = new byte[slots.Length];
        this.lookup = lookup;
        this.requests = requests;
        if (entries.Length + slots.Length > short.MaxValue + 1)
            throw new ArgumentException("Animation binding indices must fit a signed short.");
    }

    public int Count(int index) => entries[index].Count;
    public bool Seen(int index) => entries[index].Seen;
    public ResidentAnimation? Owner(int index) => entries[index].Owner;
    public hkaAnimationBinding? Binding(int index) => entries[index].Published;
    public byte PrivateCount(int index) => references[index - entries.Length];

    private ResidentAnimation? Find(AnimationKey key)
    {
        foreach (var candidate in resident)
            if (candidate.Key == key) return candidate.Resource;
        return requests?.Find(key);
    }

    public AnimationUse Acquire(int index, int synchronizedIndex = -1)
    {
        var entry = entries[index];
        if (entry.Key == default) return AnimationUse.Referenced;
        if (Find(entry.Key) is { } resource)
            return Change(entry, resource, synchronizedIndex) ? AnimationUse.Referenced : AnimationUse.Unavailable;
        return requests?.Enqueue(entry.Key) ??
            throw new NotSupportedException($"Animation {index} needs a nonresident resource lookup.");
    }

    public AnimationUse Retry(int index, int synchronizedIndex = -1)
    {
        if (requests == null) throw new InvalidOperationException("Missing provider request queue.");
        var entry = entries[index];
        requests.Pump();
        if (Find(entry.Key) is not { } resource) return AnimationUse.Pending;
        bool accepted = Change(entry, resource, synchronizedIndex);
        if (requests.Active?.Entry.Key == entry.Key) requests.Pump();
        requests.Consume(entry.Key);
        return accepted ? AnimationUse.Referenced : AnimationUse.Unavailable;
    }

    public void Release(int index, AnimationUse use, int synchronizedIndex = -1)
    {
        var entry = entries[index];
        if (entry.Key == default) return;
        if (use == AnimationUse.Pending && requests != null) requests.Cancel(entry.Key);
        else if (use == AnimationUse.Pending)
            throw new NotSupportedException("Pending animation release requires the provider request queue.");
        if (use == AnimationUse.Referenced) Change(entry, null, synchronizedIndex);
    }

    // BCA110: first acquisition takes ownership; an identical handle
    // increments the count without loading. A conflicting handle fails
    // but still reaches BDFF30 with a null root and the private counter.
    private bool Change(Entry entry, ResidentAnimation? resource, int synchronizedIndex)
    {
        bool accepted = true;
        if (resource != null)
        {
            if (entry.Owner == null)
            {
                entry.Loaded = resource.Load();
                entry.Owner = resource;
                entry.Count = 1;
            }
            else if (entry.Owner == resource) entry.Count++;
            else accepted = false;
        }
        else if (entry.Owner != null && --entry.Count == 0)
        {
            entry.Owner = null;
            entry.Loaded = null;
        }
        entry.Published = accepted ? entry.Loaded?.FirstBinding : null;
        entry.Seen |= accepted && entry.Loaded != null;

        int slot = synchronizedIndex - entries.Length;
        if ((uint)slot >= slots.Length) return accepted;
        ref byte count = ref references[slot];
        if (resource != null)
        {
            // BCA3E9 increments even when BBC660 finds no source.
            if (count == 0 && entry.Published != null) slots[slot].Attach(entry.Published, lookup);
            count = unchecked((byte)(count + 1));
        }
        else if (count != 0 && --count == 0) slots[slot].Detach();
        return accepted;
    }
}
