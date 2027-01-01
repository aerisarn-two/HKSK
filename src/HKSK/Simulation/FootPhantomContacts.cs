using System.Numerics;
using System.Runtime.InteropServices;

namespace HKSK.Simulation;

/// <summary>One caching phantom among rigid candidates. Controller is its
/// stable sweep identity. The active controller word comes from FootRayScene.
/// Listener and agent callbacks must not mutate the sweep or contact list.</summary>
public sealed record FootPhantomWorld(AxisSweep<FootRayShape> Sweep, FootRayShape Controller)
{
    public Action<SweepBounds>? InspectMove { get; init; }
    public Action<uint>? InspectRefresh { get; init; }
    public Action<FootRayShape>? InspectPair { get; init; }
    public Func<FootRayShape, bool>? Accept { get; init; }
    public Action<FootRayShape>? Removed { get; init; }
    public Action<FootRayShape>? UpdateAgent { get; init; }
    /// <summary>Optional B66850 factory for a capsule with box candidates.
    /// Receives the phantom transform at pair insertion, before any cast.</summary>
    public Func<FootRayShape, Matrix4x4, CapsuleBoxAgent>? CreateCapsuleBox { get; init; }
}

/// <summary>Raw and surviving pair counts for a single B6F9F0 move,
/// before filtering the entries through the controller word.</summary>
public readonly record struct PhantomCrossings(int RawAdded, int RawRemoved, int Added, int Removed);

/// <summary>Persistent hkpCachingShapePhantom overlaps, in storage order.
/// Use one FootRayShape instance per collidable. Both tilt and foot rays
/// sort this same list on demand; membership queries never sort it.</summary>
public sealed class FootPhantomContacts : IReadOnlyList<FootRayShape>
{
    private readonly List<FootRayContact> entries = [];
    private Matrix4x4? currentFrame;
    public FootPhantomWorld? World { get; init; }
    public bool Dirty { get; private set; }
    public int Count => entries.Count;
    public FootRayShape this[int index] => entries[index].Shape!;
    public CapsuleBoxAgent? CapsuleBoxAt(int index) => entries[index].CapsuleBox;

    /// <summary>B66850. Supply the final overlap listener decision.
    /// An accepted duplicate appends another entry for the same object.</summary>
    public void Add(FootRayContact contact, bool accepted = true)
    {
        if (!accepted || contact.Shape == null) return;
        if (World is { CreateCapsuleBox: { } create } world)
            contact = contact with { CapsuleBox = create(contact.Shape, currentFrame ?? world.Controller.Transform) };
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

    /// <summary>104FB60 → B57710 for an unlocked world. Only reconsider
    /// current overlaps; world entry/exit notifications are separate.</summary>
    internal void Refresh(uint word, SkyrimCollisionFilter filter)
    {
        if (World is not { } world) return;
        world.InspectRefresh?.Invoke(word);
        foreach (var other in world.Sweep.Query(world.Controller))
        {
            // B5D5A0 checks membership before the ordered pair filter.
            world.InspectPair?.Invoke(other);
            bool present = Contains(other);
            if (filter.Allows(word, other.Filter))
            {
                if (!present) Add(new(world.Sweep.SortKey(other), other), world.Accept?.Invoke(other) ?? true);
            }
            else if (present)
            {
                world.Removed?.Invoke(other);
                Remove(other);
            }
        }
        // B66C20 visits the remaining agents before any ray sorts the list.
        if (world.UpdateAgent is { } update)
            foreach (var entry in entries) update(entry.Shape!);
    }

    internal PhantomCrossings Move(SweepBounds bounds, uint word, SkyrimCollisionFilter filter, Matrix4x4? frame)
    {
        var world = World ?? throw new InvalidDataException("Missing phantom world.");
        if (world.CreateCapsuleBox != null)
            currentFrame = frame ?? throw new InvalidDataException("Capsule agent creation needs the stored phantom frame.");
        world.InspectMove?.Invoke(bounds);
        List<SweepPair<FootRayShape>> added = [], removed = [];
        world.Sweep.Move(world.Controller, bounds, added, removed);
        int rawAdded = added.Count, rawRemoved = removed.Count;
        AxisSweep<FootRayShape>.CancelPairs(added, removed);
        // C042B0 notifies even for previously denied pairs. C04200 tests
        // the current filter before calling the addition listener.
        foreach (var pair in removed)
        {
            world.Removed?.Invoke(pair.Other);
            Remove(pair.Other);
        }
        foreach (var pair in added)
        {
            var other = pair.Other;
            world.InspectPair?.Invoke(other);
            if (filter.Allows(word, other.Filter))
                Add(new(world.Sweep.SortKey(other), other), world.Accept?.Invoke(other) ?? true);
        }
        return new(rawAdded, rawRemoved, added.Count, removed.Count);
    }

    /// <summary>B66660 clears the dirty flag even for zero or one entry.</summary>
    public void EnsureOrder()
    {
        if (!Dirty) return;
        var contacts = CollectionsMarshal.AsSpan(entries);
        // C0965B can change a surviving handle's ID during tail compaction.
        if (World is { } world)
            foreach (ref var c in contacts)
                c = c with { SortKey = world.Sweep.SortKey(c.Shape!) };
        FootRayContact.Sort(contacts);
        Dirty = false;
    }

    public IEnumerator<FootRayShape> GetEnumerator()
    {
        foreach (var entry in entries) yield return entry.Shape!;
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
