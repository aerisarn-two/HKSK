using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Axis-aligned limits in Havok world units.</summary>
public readonly record struct SweepBounds(Vector3 Min, Vector3 Max)
{
    internal void Validate()
    {
        for (int i = 0; i < 3; i++)
            if (!float.IsFinite(Min[i]) || !float.IsFinite(Max[i]) || Min[i] > Max[i])
                throw new InvalidDataException("Invalid broadphase bounds.");
    }
}

/// <summary>The three supplied vectors at hkp3AxisSweep +80, +90 and +A0.
/// These apply to insertion. Moving an existing handle uses a different grid.</summary>
public readonly record struct SweepGrid(Vector3 LowOffset, Vector3 HighOffset, Vector3 Scale);

/// <summary>One raw broadphase crossing, before pair cancellation or filtering.</summary>
public readonly record struct SweepPair<T>(T Moving, T Other) where T : class;

/// <summary>1.7.104 hkp3AxisSweep without interior markers. Keys are stable
/// object identities; a removal changes the last live handle's slot.</summary>
public sealed class AxisSweep<T> where T : class
{
    private readonly SweepGrid insertion, update;
    private readonly List<T> slots = [];
    private readonly Dictionary<T, int> indices = new(ReferenceEqualityComparer.Instance);
    private readonly List<ushort[]> bounds = [];
    private readonly List<Edge>[] axes = [[], [], []];
    private readonly record struct Edge(ushort Key, int Slot) : IComparable<Edge>
    {
        public int CompareTo(Edge other) => Key == other.Key ? Slot.CompareTo(other.Slot) : Key.CompareTo(other.Key);
    }

    public int Count => slots.Count;
    public T this[int index] => slots[index];

    /// <summary>Current collidable +24, including the reserved slot zero.</summary>
    public uint SortKey(T handle) => (uint)indices[handle]+1;

    public AxisSweep(SweepBounds world, SweepGrid grid)
    {
        world.Validate();
        var size = world.Max - world.Min;
        // C10200 uses a rounded reciprocal before multiplying by 65532.
        insertion = grid;
        update = new(grid.LowOffset, grid.LowOffset + size * (1f / 65532), (Vector3.One / size) * 65532);
        for (int i = 0; i < 3; i++)
            if (!float.IsFinite(grid.LowOffset[i]) || !float.IsFinite(grid.HighOffset[i]) ||
                grid.LowOffset[i] > grid.HighOffset[i] || !(grid.Scale[i] > 0) || !(update.Scale[i] > 0) ||
                !float.IsFinite(grid.Scale[i]) || !float.IsFinite(update.Scale[i]))
                throw new InvalidDataException("Invalid broadphase grid.");
    }

    /// <summary>Current raw endpoint keys: min XYZ followed by max XYZ.</summary>
    public ReadOnlySpan<ushort> Endpoints(T handle) => bounds[indices[handle]];

    private void Quantize(SweepBounds box, Span<ushort> keys, bool moving)
    {
        box.Validate();
        var grid = moving ? update : insertion;
        var low = (box.Min + grid.LowOffset) * grid.Scale;
        var high = (box.Max + grid.HighOffset) * grid.Scale;
        for (int i = 0; i < 3; i++)
        {
            // C0A372 extracts bits 7..22 after a float32 bias. C08250
            // instead truncates to a 31-bit coordinate before C07E90.
            int Key(float x) => moving
                ? (BitConverter.SingleToInt32Bits(Math.Clamp(x, 0, 65532) + 65536) >> 7) & 65535
                : (int)Math.Clamp(x, 0, 2147352576f) >> 15;
            keys[i] = (ushort)(Key(low[i]) & ~1);
            keys[i+3] = (ushort)((Key(high[i]) + (moving ? 0 : 1)) | 1);
        }
    }

    /// <summary>C08250 returns overlaps in ascending slot order.</summary>
    public IReadOnlyList<T> Add(T handle, SweepBounds box)
    {
        if (Count >= 16382) throw new NotSupportedException("Sweep endpoint index exceeds the signed range.");
        var keys = new ushort[6];
        Quantize(box, keys, false);
        int slot = Count;
        indices.Add(handle, slot);
        bounds.Add(keys);
        slots.Add(handle);
        InsertEdges(slot);
        return Query(handle);
    }

    private void InsertEdges(int slot)
    {
        for (int i = 0; i < 6; i++)
        {
            var axis = axes[i%3];
            Edge edge = new(bounds[slot][i], slot);
            axis.Insert(~axis.BinarySearch(edge), edge);
        }
    }

    private void RemoveEdges(int slot)
    {
        for (int i = 0; i < 6; i++)
        {
            var axis = axes[i%3];
            axis.RemoveAt(axis.BinarySearch(new(bounds[slot][i], slot)));
        }
    }

    /// <summary>C09300 emits pairs before swapping the tail into the hole.</summary>
    public IReadOnlyList<T> Remove(T handle)
    {
        var pairs = Query(handle);
        int slot = indices[handle], last = Count-1;
        RemoveEdges(slot);
        if (slot != last)
        {
            RemoveEdges(last);
            bounds[slot] = bounds[last];
            slots[slot] = slots[last];
            indices[slots[slot]] = slot;
            InsertEdges(slot);
        }
        slots.RemoveAt(last);
        bounds.RemoveAt(last);
        indices.Remove(handle);
        return pairs;
    }

    /// <summary>C0CE00. Includes all overlapping handles before filtering.</summary>
    public IReadOnlyList<T> Query(T handle)
    {
        int slot = indices[handle];
        List<T> pairs = [];
        for (int i = 0; i < Count; i++)
            if (i != slot && Overlap(bounds[slot], bounds[i], -1)) pairs.Add(slots[i]);
        return pairs;
    }

    private static bool Overlap(ushort[] a, ushort[] b, int except)
    {
        for (int i = 0; i < 3; i++)
            if (i != except && (a[i+3] < b[i] || b[i+3] < a[i])) return false;
        return true;
    }

    /// <summary>C0A2F0. Append to the same two lists in batch order. A
    /// transient pair can occur in both lists, even for one moving body.</summary>
    public void Move(T handle, SweepBounds box, List<SweepPair<T>> added, List<SweepPair<T>> removed)
    {
        int slot = indices[handle];
        var keys = bounds[slot];
        Span<ushort> next = stackalloc ushort[6];
        Quantize(box, next, true);
        for (int axis = 0; axis < 3; axis++)
        {
            // Expand before contracting; the other two axes use their
            // current values, including earlier changes in this call.
            if (next[axis] < keys[axis]) Slide(axis, next[axis], added);
            if (next[axis+3] > keys[axis+3]) Slide(axis+3, next[axis+3], added);
            if (next[axis+3] < keys[axis+3]) Slide(axis+3, next[axis+3], removed);
            if (next[axis] > keys[axis]) Slide(axis, next[axis], removed);
        }

        void Slide(int i, ushort key, List<SweepPair<T>> output)
        {
            int axis = i%3;
            var edges = axes[axis];
            int at = edges.BinarySearch(new(keys[i], slot));
            int direction = key > keys[i] ? 1 : -1;
            Edge target = new(key, slot);
            while ((uint)(at+direction) < edges.Count)
            {
                var other = edges[at+direction];
                if (target.CompareTo(other) * direction <= 0) break;
                if (((key ^ other.Key) & 1) != 0 && Overlap(keys, bounds[other.Slot], axis))
                    output.Add(new(handle, slots[other.Slot]));
                edges[at] = other;
                at += direction;
            }
            edges[at] = target;
            keys[i] = key;
        }
    }
}
