namespace HKSK.Simulation;

/// <summary>CachedRaycastData +2F..+31. The middle byte is also the ray hit latch.</summary>
public readonly record struct FootRayFlags(bool IsSynced, bool FootIkEnable, bool LegCastResults);

/// <summary>One database slot. A null handle denotes free storage, which retains its flags.</summary>
public readonly record struct FootRaySlot(uint? Handle, bool Dirty, FootRayFlags Flags);

/// <summary>Serial replay of BGSFootIkRaycastInterfaceDB. Use stable character
/// identities, not actor handles, as keys. Supply non-null manager characters
/// in native order. Resolve a fresh scene for each refresh and ray.</summary>
public sealed class SkyrimFootRegistry<T>(Func<T, uint, FootRayScene> resolve,
    IEqualityComparer<T>? comparer = null) where T : notnull
{
    public SkyrimFootRegistry(Func<uint, FootRayScene> resolve, IEqualityComparer<T>? comparer = null)
        : this((_, handle) => resolve(handle), comparer) { }

    private sealed class Slot
    {
        public uint? Handle;
        public bool Dirty = true;
        public SkyrimFootCaster? Caster;
        public FootRayFlags Saved;
        public FootRayFlags Flags => Caster == null ? Saved : Saved with { FootIkEnable = Caster.AnyHit };
    }

    private readonly Dictionary<T, (uint Handle, int Index)> entries = new(comparer);
    private readonly List<Slot> slots = Enumerable.Range(0, 50).Select(_ => new Slot()).ToList();
    public int Registered => entries.Count;
    public int Capacity => slots.Count;
    public FootRaySlot this[int index]
    {
        get
        {
            var slot = slots[index];
            return new(slot.Handle, slot.Dirty, slot.Flags);
        }
    }

    /// <summary>54A2A0: registration alone does not allocate a caster.
    /// Repeating a character leaves its original owner and slot intact.</summary>
    public void Register(uint handle, IEnumerable<T> characters)
    {
        foreach (var key in characters) entries.TryAdd(key, (handle, -1));
    }

    public int? SlotIndex(T character) =>
        entries.TryGetValue(character, out var entry) && entry.Index >= 0 ? entry.Index : null;

    /// <summary>54AC90: first use refreshes the lowest free slot. An existing
    /// slot returns immediately, even when marked dirty. Do not retain a
    /// caster after its character is removed.</summary>
    public SkyrimFootCaster? Lookup(T character)
    {
        if (!entries.TryGetValue(character, out var entry)) return null;
        if (entry.Index >= 0) return slots[entry.Index].Caster;
        int index = slots.FindIndex(s => s.Handle == null);
        if (index < 0)
        {
            index = slots.Count;
            for (int i = 0; i < 50; i++) slots.Add(new());
        }
        var slot = slots[index];
        SkyrimFootCaster? caster = null;
        FootRayScene Refresh()
        {
            if (slot.Caster != caster) throw new InvalidOperationException("Retired foot caster.");
            var scene = resolve(character, entry.Handle);
            slot.Dirty = false;
            return scene;
        }
        _ = Refresh();
        caster = new(Refresh) { AnyHit = slot.Saved.FootIkEnable };
        slot.Handle = entry.Handle;
        slot.Caster = caster;
        entries[character] = (entry.Handle, index);
        return caster;
    }

    public void Remove(IEnumerable<T> characters)
    {
        foreach (var key in characters)
        {
            if (!entries.Remove(key, out var entry) || entry.Index < 0) continue;
            var slot = slots[entry.Index];
            slot.Saved = slot.Flags;
            slot.Caster = null;
            slot.Handle = null;
            slot.Dirty = true;
        }
    }

    public void MarkDirty(IEnumerable<T> characters)
    {
        foreach (var key in characters)
            if (SlotIndex(key) is int index) slots[index].Dirty = true;
    }

    /// <summary>54A860: sample all three graph BOOLs for each allocated
    /// character. A missing variable supplies false.</summary>
    public void CopyGraphFlags(IEnumerable<T> characters, Func<string, bool?> read)
    {
        foreach (var key in characters)
        {
            if (SlotIndex(key) is not int index) continue;
            var slot = slots[index];
            slot.Saved = new(read("bIsSynced") ?? false, read("FootIKEnable") ?? false, read("bLegCastResults") ?? false);
            slot.Caster!.AnyHit = slot.Saved.FootIkEnable;
        }
    }

    /// <summary>54A9F0 writes the last allocated character's flags, or leaves the output untouched.</summary>
    public FootRayFlags? ReadFlags(IEnumerable<T> characters)
    {
        FootRayFlags? flags = null;
        foreach (var key in characters)
            if (SlotIndex(key) is int index) flags = slots[index].Flags;
        return flags;
    }

    /// <summary>54ABE0 uses the first allocated slot for this handle, in
    /// storage order. Supply this lookup to MoveFinishActor.FootHit.</summary>
    public bool? PreserveZ(uint handle)
    {
        foreach (var slot in slots)
            if (slot.Handle == handle) return slot.Caster!.AnyHit;
        return null;
    }

    /// <summary>6E528B → 54ABA0 clears the latch only on occupied slots.</summary>
    public void ClearHits()
    {
        foreach (var slot in slots) slot.Caster?.ClearHits();
    }
}
