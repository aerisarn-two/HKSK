using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Axis-aligned limits in Havok world units.</summary>
public readonly record struct SweepBounds(Vector3 Min, Vector3 Max)
{
    /// <summary>B3A9C0, spherical phantom.</summary>
    public static SweepBounds Sphere(Vector3 center, float radius, float tolerance)
    {
        if (!(radius > 0 && tolerance >= 0)) throw new InvalidDataException("Invalid broadphase sphere.");
        var extent = new Vector3(radius + tolerance);
        SweepBounds result = new(center - extent, center + extent);
        result.Validate();
        return result;
    }

    /// <summary>B37190. The shape's tolerance is added to the convex
    /// radius in world space, outside the three projected half extents.</summary>
    public static SweepBounds Box(ProxyBox box, float tolerance)
    {
        var m = box.Frame;
        ProxyStep.CheckFrame(m);
        var half = box.HalfExtents;
        if (!(tolerance >= 0 && box.ConvexRadius >= 0 && half.X > 0 && half.Y > 0 && half.Z > 0))
            throw new InvalidDataException("Invalid broadphase box.");
        var x = Vector3.Abs(new Vector3(m.M11, m.M12, m.M13) * half.X);
        var y = Vector3.Abs(new Vector3(m.M21, m.M22, m.M23) * half.Y);
        var z = Vector3.Abs(new Vector3(m.M31, m.M32, m.M33) * half.Z);
        var extent = (y+x) + (z + new Vector3(tolerance + box.ConvexRadius));
        SweepBounds result = new(m.Translation-extent, m.Translation+extent);
        result.Validate();
        return result;
    }

    /// <summary>B3B840. Pass half the world tolerance for B65E30, or
    /// half the tolerance plus the proxy margin for B65EB0.</summary>
    public static SweepBounds Capsule(Matrix4x4 frame, Vector3 endA, Vector3 endB, float radius, float tolerance)
    {
        ProxyStep.CheckFrame(frame);
        if (!(radius > 0 && tolerance >= 0 && float.IsFinite(endA.LengthSquared()) && float.IsFinite(endB.LengthSquared())))
            throw new InvalidDataException("Invalid broadphase capsule.");
        var a = ProxyStep.Raised(frame, endA, 0);
        var b = ProxyStep.Raised(frame, endB, 0);
        var padding = new Vector3(tolerance + radius);
        SweepBounds result = new(Vector3.Min(a, b)-padding, Vector3.Max(a, b)+padding);
        result.Validate();
        return result;
    }

    internal void Validate()
    {
        for (int i = 0; i < 3; i++)
            if (!float.IsFinite(Min[i]) || !float.IsFinite(Max[i]) || Min[i] > Max[i])
                throw new InvalidDataException("Invalid broadphase bounds.");
    }
}

/// <summary>The three supplied vectors at hkp3AxisSweep +80, +90 and +A0.
/// These apply to insertion. Moving an existing handle uses a different grid.</summary>
public readonly record struct SweepGrid(Vector3 LowOffset, Vector3 HighOffset, Vector3 Scale)
{
    /// <summary>B6FDB0 stores these 31-bit keys separately from the
    /// 16-bit sweep endpoints. Destination is min XYZ then max XYZ.</summary>
    public void Encode(SweepBounds box, Span<int> destination)
    {
        box.Validate();
        var low = (box.Min + LowOffset) * Scale;
        var high = (box.Max + HighOffset) * Scale;
        for (int i = 0; i < 3; i++)
        {
            destination[i] = (int)Math.Clamp(low[i], 0, 2147352576f);
            destination[i+3] = (int)Math.Clamp(high[i], 0, 2147352576f);
        }
    }
}

/// <summary>One raw broadphase crossing, before pair cancellation or filtering.</summary>
public readonly record struct SweepPair<T>(T Moving, T Other) where T : class;

/// <summary>C1ECA0, the process-wide collision allocation flag at +3271428.
/// Share across sweeps in the same simulated process. A successful offer
/// never clears a previous failure. Reset only at external recovery.</summary>
public sealed class CollisionMemory
{
    public bool Failed { get; private set; }
    public void Fail() => Failed = true;
    public void Recover() => Failed = false;
}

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
    public CollisionMemory Memory { get; init; } = new();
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
        if (!moving)
        {
            Span<int> raw = stackalloc int[6];
            insertion.Encode(box, raw);
            IntegerKeys(raw, keys);
            return;
        }
        box.Validate();
        var low = (box.Min + update.LowOffset) * update.Scale;
        var high = (box.Max + update.HighOffset) * update.Scale;
        for (int i = 0; i < 3; i++)
        {
            // C0A372 extracts bits 7..22 after a float32 bias. C08250
            // instead truncates to a 31-bit coordinate before C07E90.
            static int Key(float x) => (BitConverter.SingleToInt32Bits(Math.Clamp(x, 0, 65532) + 65536) >> 7) & 65535;
            keys[i] = (ushort)(Key(low[i]) & ~1);
            keys[i+3] = (ushort)(Key(high[i]) | 1);
        }
    }

    private static void IntegerKeys(ReadOnlySpan<int> raw, Span<ushort> keys)
    {
        for (int i = 0; i < 3; i++)
        {
            if (raw[i] < 0 || raw[i] > raw[i+3]) throw new ArgumentException("Invalid body grid interval.");
            keys[i] = (ushort)((raw[i] >> 15) & ~1);
            keys[i+3] = (ushort)(Math.Min(65535,(raw[i+3] >> 15)+1) | 1);
        }
    }

    /// <summary>C03D90. The linear path removes one unordered match at
    /// a time. From 32 entries in both lists, only the first addition
    /// survives for each pair with positive net multiplicity.</summary>
    public static void CancelPairs(List<SweepPair<T>> added, List<SweepPair<T>> removed)
    {
        if (Math.Min(added.Count, removed.Count) >= 32)
        {
            CancelGroups(added, removed);
            return;
        }
        int kept = 0;
        for (int i = 0; i < removed.Count; i++)
        {
            var pair = removed[i];
            int match = added.FindIndex(p => (ReferenceEquals(p.Moving, pair.Moving) && ReferenceEquals(p.Other, pair.Other)) ||
                (ReferenceEquals(p.Other, pair.Moving) && ReferenceEquals(p.Moving, pair.Other)));
            if (match < 0) removed[kept++] = pair;
            else added.RemoveAt(match);
        }
        removed.RemoveRange(kept, removed.Count-kept);
    }

    private static void CancelGroups(List<SweepPair<T>> added, List<SweepPair<T>> removed)
    {
        // Native sorts two live handles by pointer and combines their
        // unique IDs. Local reference IDs give the same unordered key.
        Dictionary<T, int> ids = new(ReferenceEqualityComparer.Instance);
        int Id(T item)
        {
            if (!ids.TryGetValue(item, out int id)) ids.Add(item, id = ids.Count);
            return id;
        }
        (int, int) Key(SweepPair<T> pair)
        {
            int a = Id(pair.Moving), b = Id(pair.Other);
            return a < b ? (a, b) : (b, a);
        }
        Dictionary<(int, int), (int First, int Count)> groups = [];
        for (int i = 0; i < added.Count; i++)
        {
            var key = Key(added[i]);
            if (!groups.TryGetValue(key, out var group)) groups.Add(key, (i, 1));
            else if (group.Count == byte.MaxValue)
                throw new NotSupportedException("Pair multiplicity exceeds the native byte counter.");
            else groups[key] = (group.First, group.Count+1);
        }
        removed.RemoveAll(pair =>
        {
            var key = Key(pair);
            if (!groups.TryGetValue(key, out var group)) return false;
            if (group.Count == 1) groups.Remove(key);
            else groups[key] = (group.First, group.Count-1);
            return true;
        });
        int index = 0;
        added.RemoveAll(pair =>
        {
            int i = index++;
            return !groups.TryGetValue(Key(pair), out var group) || group.First != i;
        });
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
        Span<ushort> next = stackalloc ushort[6];
        Quantize(box, next, true);
        MoveKeys(handle,next,added,removed);
    }

    /// <summary>C0B130. Supply six 31-bit keys in body order. Use
    /// current keys for B6D390 or BodyRefit.ExpandKeys for 10D4790.
    /// Cancel matching pairs after the entire island before dispatch.</summary>
    public void MoveBody(T handle, ReadOnlySpan<int> current, List<SweepPair<T>> added, List<SweepPair<T>> removed)
    {
        Span<ushort> next = stackalloc ushort[6];
        IntegerKeys(current,next);
        MoveKeys(handle,next,added,removed);
    }

    /// <summary>10D4790. Supply the six expanded integer keys per
    /// handle, in batch order. Dispatch removals before asking the
    /// memory system for 1024 bytes per surviving addition. A refusal
    /// skips additions without rolling back endpoints or removals.
    /// The continuous allocator supplies any Memory.Fail side effect.
    /// Check Memory.Failed after each island, even with no crossings.</summary>
    public void UpdateContinuous(IReadOnlyList<T> batch, Func<T,ReadOnlyMemory<int>> expanded,
        Action<IReadOnlyList<SweepPair<T>>> remove, Func<int,bool> reserve,
        Action<IReadOnlyList<SweepPair<T>>> add) =>
        UpdateBatch(batch,expanded,remove,reserve,add,true);

    /// <summary>B6D390. Use current keys, even for an external transform
    /// write in a continuous world. Any raw crossings enter dispatch,
    /// including transient pairs that cancel before the 640-byte check.
    /// On refusal B6D801 sets Memory.Failed, but does not stop the next
    /// placement or undo the already dispatched removals.</summary>
    public void UpdateDiscrete(IReadOnlyList<T> batch, Func<T,ReadOnlyMemory<int>> current,
        Action<IReadOnlyList<SweepPair<T>>> remove, Func<int,bool> reserve,
        Action<IReadOnlyList<SweepPair<T>>> add) =>
        UpdateBatch(batch,current,remove,reserve,add,false);

    private void UpdateBatch(IReadOnlyList<T> batch, Func<T,ReadOnlyMemory<int>> keys,
        Action<IReadOnlyList<SweepPair<T>>> remove, Func<int,bool> reserve,
        Action<IReadOnlyList<SweepPair<T>>> add, bool continuous)
    {
        List<SweepPair<T>> added = [], removed = [];
        foreach (var handle in batch) MoveBody(handle,keys(handle).Span,added,removed);
        if (removed.Count == 0 && added.Count == 0) return;
        CancelPairs(added,removed);
        if (continuous && removed.Count == 0 && added.Count == 0) return;
        remove(removed);
        if (reserve(checked(added.Count*(continuous ? 1024 : 640)))) add(added);
        else if (!continuous) Memory.Fail();
    }

    private void MoveKeys(T handle, ReadOnlySpan<ushort> next, List<SweepPair<T>> added, List<SweepPair<T>> removed)
    {
        int slot = indices[handle];
        var keys = bounds[slot];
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
