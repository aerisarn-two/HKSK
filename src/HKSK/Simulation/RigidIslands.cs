namespace HKSK.Simulation;

/// <summary>Island +10 through +1C and +28. The peak is per constraint.</summary>
public readonly record struct IslandUsage(int Peak, int Schema, int Results, int Scratch, int Constraints)
{
    internal IslandUsage Combine(IslandUsage other) => new(Math.Max(Peak,other.Peak),
        Schema+other.Schema,Results+other.Results,Scratch+other.Scratch,Constraints+other.Constraints);

    // B580B8: two more reserve records per complete group of 80.
    internal int Required(int bodies)
    {
        int reserve = 8+2*(Constraints/80);
        return Schema+16*(8*bodies+10+reserve)+((4*(Scratch+3*reserve)+23)&~15);
    }
}

/// <summary>Serial B58080 output. The allocator checks PeakBytes.</summary>
public readonly record struct IslandBudget<T>(int PeakBytes, int TotalBytes, RigidIsland<T>? Largest) where T : class;

/// <summary>One active entry at world +40. Body order and world slot
/// can change independently. A retired island has slot -1.</summary>
public sealed class RigidIsland<T> where T : class
{
    internal readonly List<T> Members;
    public IReadOnlyList<T> Bodies => Members;
    /// <summary>Current track key. Two skeletal keys become one combined solver.</summary>
    public object Key { get; internal set; }
    public int Slot { get; internal set; }
    public IslandUsage Usage { get; internal set; }
    public byte Flags31 { get; internal set; }
    public byte Flags32 { get; internal set; }
    internal readonly List<object?> ActionSlots = [];
    public IReadOnlyList<object?> Actions => ActionSlots;
    public int ActionCapacity => ActionSlots.Capacity;
    public int DirtySlot { get; internal set; } = -1;
    internal void MarkSplit() => Flags31 = (byte)((Flags31&~2)|1);

    internal RigidIsland(object key, int slot, List<T> members, IslandUsage usage, byte flags31, byte flags32)
    {
        Key = key;
        Slot = slot;
        Members = members;
        Usage = usage;
        Flags31 = flags31;
        Flags32 = flags32;
    }
}

/// <summary>Serial operation 13 for active, unsuspended islands with
/// type-2 agent tracks. Register complete body lists before dispatch.
/// For two JointRagdoll instances keep driving the original
/// rigs; advance the solver at the surviving Key after the merge.</summary>
public sealed class RigidIslands<T>(RigidAgents<T> agents) where T : class
{
    private readonly List<RigidIsland<T>> active = [];
    private readonly Dictionary<T,RigidIsland<T>> owners = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<T,int> references = new(ReferenceEqualityComparer.Instance);
    private readonly List<SweepPair<T>> pending = [];
    private readonly List<RigidIsland<T>?> dirty = [];
    public IReadOnlyList<RigidIsland<T>> Active => active;
    public IReadOnlyList<RigidIsland<T>?> Dirty => dirty;
    public RigidIsland<T> Owner(T body) => owners[body];
    public int Pending => pending.Count;
    public int Capacity => pending.Capacity;
    public int Retained(T body) => references.GetValueOrDefault(body);

    public RigidIsland<T> Add(object key, IEnumerable<T> bodies, IslandUsage usage, byte flags31 = 0, byte flags32 = 1,
        IEnumerable<object?>? actions = null)
    {
        var members = bodies.ToList();
        if ((flags32&3) == 0) throw new NotSupportedException("Expected an active island.");
        if (key is JointRagdoll solver && (solver.Motions.Length != members.Count ||
            members.Where((body,i) => agents.Collidable(body).Body != i).Any()))
            throw new ArgumentException("Supply every skeleton body in order.");
        if (members.Count == 0 || members.Count > ushort.MaxValue || active.Count >= ushort.MaxValue ||
            active.Any(i => ReferenceEquals(i.Key,key)) || members.Distinct(ReferenceEqualityComparer.Instance).Count() != members.Count)
            throw new ArgumentException("Expected a distinct island with a nonempty body list.");
        foreach (var body in members)
        {
            var registered = agents.Collidable(body);
            if (!ReferenceEquals(registered.Island,key) || owners.ContainsKey(body) || registered.Fixed)
                throw new ArgumentException("Expected a moving body registered on this island.");
        }
        var island = new RigidIsland<T>(key,active.Count,members,usage,flags31,flags32);
        if (actions != null)
        {
            island.ActionSlots.AddRange(actions);
            island.ActionSlots.Capacity = island.ActionSlots.Count;
            if (island.ActionSlots.Contains(null) && (flags31&48) == 0)
                throw new ArgumentException("Action holes require a pending compaction flag.");
        }
        agents.TrackUsage(island);
        active.Add(island);
        foreach (var body in members) owners.Add(body,island);
        return island;
    }

    /// <summary>B61EA0 for an already active island with no pending
    /// sleep. Repeated requests keep the original dirty slot.</summary>
    public void RequestActive(RigidIsland<T> island)
    {
        if (island.Slot < 0 || island.Slot >= active.Count || active[island.Slot] != island ||
            (island.Flags32&15) != 5)
            throw new NotSupportedException("Expected a continuing active island in this world.");
        Mark(island);
    }

    private void Mark(RigidIsland<T> island)
    {
        if (island.DirtySlot >= 0) return;
        if (dirty.Count >= ushort.MaxValue) throw new NotSupportedException("Dirty slot exceeds the native field.");
        island.DirtySlot = dirty.Count;
        dirty.Add(island);
    }

    /// <summary>B61B50 then B58080. Use current solver accounting.
    /// Cleanup observes the reverse pop order, including vacant slots.
    /// No pending sleep, wake or small-island consolidation.</summary>
    public IslandBudget<T> Prepare(Action<RigidIsland<T>?>? cleanup = null)
    {
        if (dirty.Any(i => i != null && (i.Flags32&63) != 5))
            throw new NotSupportedException("Dirty islands must stay active during preparation.");
        uint? Id(RigidIsland<T>? i) => i == null ? null : agents.Collidable(i.Bodies[0]).EntityId;
        Sort(dirty,0,dirty.Count-1,(a,b) => Nullable.Compare(Id(a),Id(b)));
        for (int j = 0; j < dirty.Count; j++)
            if (dirty[j] is { } item) item.DirtySlot = j;
        while (dirty.Count != 0)
        {
            var item = dirty[^1];
            dirty.RemoveAt(dirty.Count-1);
            cleanup?.Invoke(item);
            if (item == null) continue;
            item.DirtySlot = -1;
            if ((item.Flags31&48) == 0) continue;
            item.ActionSlots.RemoveAll(a => a == null);
            item.Flags31 &= 0xcf;
        }
        IslandBudget<T> result = default;
        for (int j = active.Count-1; j >= 0; j--)
        {
            var item = active[j];
            int bytes = item.Usage.Required(item.Bodies.Count);
            result = bytes > result.PeakBytes ? new(bytes,result.TotalBytes+bytes,item)
                : result with { TotalBytes = result.TotalBytes+bytes };
        }
        return result;
    }

    /// <summary>B6E800 after successful preparation. The caller supplies
    /// action behavior; dispatch must not mutate the lists.</summary>
    public void DispatchActions(PhysicsSubstep step, Action<RigidIsland<T>,object,PhysicsSubstep> apply)
    {
        if (dirty.Count != 0 || active.Any(i => i.ActionSlots.Contains(null)))
            throw new InvalidOperationException("Prepare active action lists before dispatch.");
        foreach (var island in active)
            foreach (var action in island.ActionSlots) apply(island,action!,step);
    }

    /// <summary>Pass as RigidAgents.Dispatch's merge callback while the
    /// world is locked. Duplicate offers retain both bodies again.</summary>
    public void Queue(SweepPair<T> pair)
    {
        if (!owners.ContainsKey(pair.Moving) || !owners.ContainsKey(pair.Other))
            throw new ArgumentException("Both bodies must belong to this world.");
        if (pending.Count == pending.Capacity) pending.Capacity = Math.Max(1,2*pending.Count);
        pending.Add(pair);
        references[pair.Moving] = Retained(pair.Moving)+1;
        references[pair.Other] = Retained(pair.Other)+1;
    }

    /// <summary>B7F9C0. Sort once, then recheck world membership, motion
    /// type and current ownership at each pop. Observers must not mutate
    /// the world or queue during the drain.</summary>
    public void Drain(Func<T,bool>? stillDynamicHere = null, Action<SweepPair<T>>? visit = null,
        Action<RigidIsland<T>,RigidIsland<T>>? merging = null)
    {
        (int,int) Key(SweepPair<T> pair) => (owners[pair.Moving].Slot,owners[pair.Other].Slot);
        Sort(pending,0,pending.Count-1,(a,b) => Key(a).CompareTo(Key(b)));
        while (pending.Count != 0)
        {
            var pair = pending[^1];
            pending.RemoveAt(pending.Count-1);
            visit?.Invoke(pair);
            var (first,second) = pair;
            var a = owners[first];
            var b = owners[second];
            if ((stillDynamicHere == null || stillDynamicHere(first) && stillDynamicHere(second)) && a != b)
            {
                if (a.Members.Count < b.Members.Count ||
                    a.Members.Count == b.Members.Count && a.Slot > b.Slot) (a,b) = (b,a);
                merging?.Invoke(a,b);
                Absorb(a,b);
            }
            references[first]--;
            references[second]--;
        }
        references.Clear();
    }

    // B80560 and B61FA0 both swap equal keys around a copied pivot.
    private static void Sort<TItem>(List<TItem> list, int left, int right, Comparison<TItem> compare)
    {
        while (left < right)
        {
            int i = left, j = right;
            var pivot = list[(left+right)/2];
            while (i <= j)
            {
                while (compare(list[i],pivot) < 0) i++;
                while (compare(list[j],pivot) > 0) j--;
                if (i > j) break;
                (list[i],list[j]) = (list[j],list[i]);
                i++;
                j--;
            }
            Sort(list,left,j,compare);
            left = i;
        }
    }

    private void Absorb(RigidIsland<T> a, RigidIsland<T> b)
    {
        if (a.Members.Count+b.Members.Count > ushort.MaxValue)
            throw new NotSupportedException("Island body index exceeds the verified range.");
        agents.Absorb(a,b);
        foreach (var body in b.Members) owners[body] = a;
        a.Members.AddRange(b.Members);
        b.Members.Clear();
        // B5F074 reserves even the retired list's vacant slots. Only
        // its non-null entries transfer; survivor holes remain until B61B50.
        int needed = a.ActionSlots.Count+b.ActionSlots.Count;
        if (needed > a.ActionCapacity) a.ActionSlots.Capacity = Math.Max(needed,2*a.ActionCapacity);
        foreach (var action in b.ActionSlots)
            if (action != null) a.ActionSlots.Add(action);
        b.ActionSlots.Clear();
        a.Usage = a.Usage.Combine(b.Usage);
        int flags = a.Flags31 | b.Flags31;
        a.Flags31 = (byte)((a.Flags31&0xc0) | (flags&12) | ((flags&3) != 0 ? 1 : 0) | ((flags&48) != 0 ? 16 : 0));
        a.Flags32 = (byte)((a.Flags32&~12) | (((a.Flags32|b.Flags32)&12) != 0 ? 4 : 0));
        if (b.DirtySlot >= 0)
        {
            Mark(a);
            dirty[b.DirtySlot] = null;
            b.DirtySlot = -1;
        }
        // B5F1B4 swaps the last island into the vacancy before B5F2A9
        // promotes a strictly larger result to the front.
        active[b.Slot] = active[^1];
        active[b.Slot].Slot = b.Slot;
        active.RemoveAt(active.Count-1);
        b.Slot = -1;
        if (a.Slot != 0 && a.Members.Count > active[0].Members.Count)
        {
            var old = active[0];
            old.Slot = a.Slot;
            a.Slot = 0;
            active[old.Slot] = old;
            active[0] = a;
        }
    }
}
