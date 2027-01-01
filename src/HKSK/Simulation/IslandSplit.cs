namespace HKSK.Simulation;

/// <summary>One body +100 master entry in storage order. The three
/// counters come from the entry's +24, +26 and +28 words.</summary>
public readonly record struct IslandMaster<T>(T First, T Second, int Schema, int Results, int Scratch) where T : class;

public sealed partial class RigidIslands<T>
{
    /// <summary>B80A80 before Prepare. Supply world +148, current master
    /// lists and action entity queries. The original island keeps the
    /// largest component. Reacquire keys and slots after maintenance.</summary>
    public void SplitActive(bool enabled, Func<T,IReadOnlyList<IslandMaster<T>>>? masters = null,
        Func<object,IReadOnlyList<T>>? entities = null, Action<RigidIsland<T>>? visit = null,
        Action<int,int>? edge = null, Action<bool>? moved = null)
    {
        if (!enabled) return;
        if (pending.Count != 0) throw new InvalidOperationException("Drain queued pairs before maintenance.");
        for (int j = active.Count-1; j >= 0; j--)
        {
            var island = active[j];
            if ((island.Flags31&3) == 0) continue;
            bool joint = island.Key is JointRagdoll;
            if (MinimumIslandSize != 0 || (island.Flags31&12) != 0 ||
                (joint && (masters != null || island.Actions.Count != 0)) ||
                agents.Track(island.Key).Any(e => e.PendingManager != null ||
                    (joint ? e.Support?.Partner == null : e.Support != null)))
                throw new NotSupportedException("Expected ungrouped topology or intact rigs with automatic dynamic contacts.");
            visit?.Invoke(island);
            Split(island,masters,entities,edge,moved);
        }
    }

    private void Split(RigidIsland<T> island, Func<T,IReadOnlyList<IslandMaster<T>>>? masters,
        Func<object,IReadOnlyList<T>>? entities, Action<int,int>? edge, Action<bool>? moved)
    {
        var bodies = island.Members.ToArray();
        var index = new Dictionary<T,int>(ReferenceEqualityComparer.Instance);
        var solver = island.Key as JointRagdoll;
        var entries = solver?.SplitEntries(bodies) ?? new IReadOnlyList<IslandMaster<T>>[bodies.Length];
        for (int j = 0; j < bodies.Length; j++)
        {
            index.Add(bodies[j],j);
            if (solver == null) entries[j] = masters?.Invoke(bodies[j]) ?? [];
        }
        if (entries.Sum(e => e.Count) != island.Usage.Constraints)
            throw new ArgumentException("Expected current master entries for all constraints.");
        bool Fixed(T b) => agents.Collidable(b).Fixed;
        IReadOnlyList<T> Query(object a) => entities?.Invoke(a) ??
            throw new ArgumentException("Expected an entity query for each action.");

        // C125B0 always retains the smaller root index. B7BE60 stops
        // querying immediately when the first root spans the island.
        var parent = Enumerable.Repeat(-1,bodies.Length).ToArray();
        int Root(int a)
        {
            int r = a;
            while (parent[r] >= 0) r = parent[r];
            while (a != r) (a,parent[a]) = (parent[a],r);
            return r;
        }
        bool Join(int a,int b)
        {
            edge?.Invoke(a,b);
            a = Root(a);
            b = Root(b);
            if (a > b) (a,b) = (b,a);
            if (a != b)
            {
                parent[a] += parent[b];
                parent[b] = a;
            }
            return parent[0] == -bodies.Length;
        }
        bool Connected()
        {
            for (int j = 0; j < bodies.Length; j++)
                foreach (var agent in agents.Links(bodies[j]))
                {
                    var other = agent.Opposite(bodies[j]);
                    if (!Fixed(other) && Join(j,index[other])) return true;
                }
            foreach (var list in entries)
                foreach (var e in list)
                    if (!Fixed(e.First) && !Fixed(e.Second) && Join(index[e.First],index[e.Second])) return true;
            foreach (var a in island.ActionSlots)
            {
                if (a == null) continue;
                int first = -1;
                foreach (var b in Query(a))
                    if (!Fixed(b))
                    {
                        if (first < 0) first = index[b];
                        else if (Join(first,index[b])) return true;
                    }
            }
            return parent[0] == -bodies.Length;
        }
        bool connected = Connected();
        island.Flags31 &= 0xfc;
        if (connected) return;

        // C126F0 numbers components by first encounter. C12AA0 swaps
        // the first largest group with zero rather than sorting them.
        var groups = Enumerable.Range(0,bodies.Length).GroupBy(Root).Select(g => g.ToArray()).ToArray();
        int largest = 0;
        for (int j = 1; j < groups.Length; j++)
            if (groups[j].Length > groups[largest].Length) largest = j;
        (groups[0],groups[largest]) = (groups[largest],groups[0]);
        if (active.Count+inactive.Count+groups.Length-1 > ushort.MaxValue)
            throw new NotSupportedException("Split exceeds native island slots.");
        var parts = new RigidIsland<T>[groups.Length];
        var rigs = solver?.Separate(groups);
        parts[0] = island;
        if (rigs != null) island.Key = rigs[0];
        island.Members.Clear();
        for (int j = 0; j < groups.Length; j++)
        {
            if (j != 0)
            {
                var child = new RigidIsland<T>(rigs?[j] ?? new object(),active.Count,[],default,0,21)
                    { Phase = unchecked((byte)(island.Phase+j-1)) };
                active.Add(child);
                parts[j] = child;
                if ((island.Flags32&12) == 0) RequestSleep(child);
            }
            var part = parts[j];
            foreach (int k in groups[j])
            {
                part.Members.Add(bodies[k]);
                owners[bodies[k]] = part;
                if (j == 0) continue;
                foreach (var e in entries[k])
                {
                    // B6014C copies the old high-water mark to every
                    // component receiving a live constraint.
                    part.Usage = part.Usage.Combine(new(Math.Max(island.Usage.Peak,e.Schema),
                        e.Schema,e.Results,e.Scratch,1));
                    island.Usage = island.Usage.Combine(new(0,-e.Schema,-e.Results,-e.Scratch,-1));
                }
            }
        }
        var actions = island.ActionSlots.ToArray();
        island.ActionSlots.Clear();
        foreach (var a in actions)
        {
            if (a == null) continue;
            var first = Query(a).First(b => !Fixed(b));
            var slots = owners[first].ActionSlots;
            if (slots.Count == slots.Capacity) slots.Capacity = Math.Max(1,2*slots.Count);
            slots.Add(a);
        }
        agents.Partition(parts,solver,moved);
    }
}
