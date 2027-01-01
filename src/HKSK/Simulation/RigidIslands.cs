namespace HKSK.Simulation;

/// <summary>Island +10 through +1C and +28. The peak is per constraint.</summary>
public readonly record struct IslandUsage(int Peak, int Schema, int Results, int Scratch, int Constraints)
{
    internal IslandUsage Combine(IslandUsage other) => new(Math.Max(Peak,other.Peak),
        Schema+other.Schema,Results+other.Results,Scratch+other.Scratch,Constraints+other.Constraints);
}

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
/// For two contact-free JointRagdoll instances keep driving the original
/// rigs; advance the solver at the surviving Key after the merge.</summary>
public sealed class RigidIslands<T>(RigidAgents<T> agents) where T : class
{
    private readonly List<RigidIsland<T>> active = [];
    private readonly Dictionary<T,RigidIsland<T>> owners = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<T,int> references = new(ReferenceEqualityComparer.Instance);
    private readonly List<SweepPair<T>> pending = [];
    public IReadOnlyList<RigidIsland<T>> Active => active;
    public RigidIsland<T> Owner(T body) => owners[body];
    public int Pending => pending.Count;
    public int Capacity => pending.Capacity;
    public int Retained(T body) => references.GetValueOrDefault(body);

    public RigidIsland<T> Add(object key, IEnumerable<T> bodies, IslandUsage usage, byte flags31 = 0, byte flags32 = 1)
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
        active.Add(island);
        foreach (var body in members) owners.Add(body,island);
        return island;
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
        Sort(0,pending.Count-1);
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

    // B80500/B80560: the keys are ordered, not canonicalized. Equal
    // island pairs still swap and may refer to different bodies.
    private void Sort(int left, int right)
    {
        (int,int) Key(SweepPair<T> pair) => (owners[pair.Moving].Slot,owners[pair.Other].Slot);
        while (left < right)
        {
            int i = left, j = right;
            var pivot = Key(pending[(left+right)/2]);
            while (i <= j)
            {
                while (Key(pending[i]).CompareTo(pivot) < 0) i++;
                while (Key(pending[j]).CompareTo(pivot) > 0) j--;
                if (i > j) break;
                (pending[i],pending[j]) = (pending[j],pending[i]);
                i++;
                j--;
            }
            Sort(left,j);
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
        a.Usage = a.Usage.Combine(b.Usage);
        int flags = a.Flags31 | b.Flags31;
        a.Flags31 = (byte)((a.Flags31&0xc0) | (flags&12) | ((flags&3) != 0 ? 1 : 0) | ((flags&48) != 0 ? 16 : 0));
        a.Flags32 = (byte)((a.Flags32&~12) | (((a.Flags32|b.Flags32)&12) != 0 ? 4 : 0));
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
