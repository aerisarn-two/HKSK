using System.Runtime.InteropServices;

namespace HKSK.Simulation;

/// <summary>Persistent hkpCachingShapePhantom overlaps, in storage order.
/// Use one FootRayShape instance per collidable. Both tilt and foot rays
/// sort this same list on demand; membership queries never sort it.</summary>
public sealed class FootPhantomContacts : IReadOnlyList<FootRayShape>
{
    private readonly List<FootRayContact> entries = [];
    public bool Dirty { get; private set; }
    public int Count => entries.Count;
    public FootRayShape this[int index] => entries[index].Shape!;

    /// <summary>B66850. Supply the final overlap listener decision.
    /// An accepted duplicate appends another entry for the same object.</summary>
    public void Add(FootRayContact contact, bool accepted = true)
    {
        if (!accepted || contact.Shape == null) return;
        entries.Add(contact);
        Dirty = true;
    }

    public bool Contains(FootRayShape? shape)
    {
        foreach (var entry in entries)
            if (ReferenceEquals(entry.Shape, shape)) return true;
        return false;
    }

    /// <summary>B66A50. Returns the listener's wasAdded flag, or null
    /// when a shapeless collidable bypasses the listener entirely.</summary>
    public bool? Remove(FootRayShape? shape)
    {
        if (shape == null) return null;
        for (int i = Count-1; i >= 0; i--)
        {
            if (!ReferenceEquals(entries[i].Shape, shape)) continue;
            entries[i] = entries[^1];
            entries.RemoveAt(Count-1);
            Dirty = true;
            return true;
        }
        return false;
    }

    /// <summary>B66660 clears the dirty flag even for zero or one entry.</summary>
    public void EnsureOrder()
    {
        if (!Dirty) return;
        FootRayContact.Sort(CollectionsMarshal.AsSpan(entries));
        Dirty = false;
    }

    public IEnumerator<FootRayShape> GetEnumerator()
    {
        foreach (var entry in entries) yield return entry.Shape!;
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
