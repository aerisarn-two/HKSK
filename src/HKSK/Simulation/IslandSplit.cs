namespace HKSK.Simulation;

/// <summary>One body +100 master entry in storage order. The three
/// counters come from the entry's +24, +26 and +28 words.</summary>
public readonly record struct IslandMaster<T>(T First, T Second, int Schema, int Results, int Scratch) where T : class;

public sealed partial class RigidIslands<T>
{
    /// <summary>Maintenance for articulated worlds with deactivation.
    /// Call after the drives, with the selection before AdvanceJoints.
    /// The motion histories come from the original rig of each body.</summary>
    public void SplitJoints(PhysicsSelection selection, Action<RigidIsland<T>>? visit = null,
        Action<IReadOnlyList<int>>? remap = null)
    {
        if (active.Any(i => i.Key is not JointRagdoll))
            throw new NotSupportedException("Expected articulated islands.");
        SplitActive(true,visit:visit,activity:JointActivity(0,selection,null),remap:remap);
    }

    /// <summary>B80A80 before Prepare. Supply world +148, current master
    /// lists and action entity queries. The original island keeps the
    /// largest component. With world +155 set, supply activity using the
    /// selection before Prepare. Remap observes C12900 before the largest
    /// group exchange. Reacquire keys and slots after maintenance.</summary>
    public void SplitActive(bool enabled, Func<T,IReadOnlyList<IslandMaster<T>>>? masters = null,
        Func<object,IReadOnlyList<T>>? entities = null, Action<RigidIsland<T>>? visit = null,
        Action<int,int>? edge = null, Action<bool>? moved = null, IslandActivity<T>? activity = null,
        Action<IReadOnlyList<int>>? remap = null)
    {
        if (!enabled) return;
        if (Pending != 0) throw new InvalidOperationException("Drain queued operations before maintenance.");
        for (int j = active.Count-1; j >= 0; j--)
        {
            var island = active[j];
            if ((island.Maintenance & IslandMaintenance.SplitMask) == 0) continue;
            RequireSplit(island,masters,activity);
            visit?.Invoke(island);
            CheckOrSplit(island,masters,entities,edge,moved,activity,remap,false);
        }
    }

    /// <summary>B7C320 solver admission with live island splitting. Prepare must
    /// return this world's current budget, including after a split or Reduce.
    /// Supply the same topology and activity sources as SplitActive. Observers
    /// must not mutate the world. The threshold is restored before integration.</summary>
    public SolverMemory CreateSolverMemory(Func<PhysicsSubstep,IslandBudget<T>> prepare, Func<int,bool> available,
        Func<T,IReadOnlyList<IslandMaster<T>>>? masters = null, Func<object,IReadOnlyList<T>>? entities = null,
        Func<PhysicsSubstep,IslandActivity<T>?>? activity = null, Action<RigidIsland<T>>? visit = null,
        Action<RigidIsland<T>,bool>? connected = null, Action<int,int>? edge = null,
        Action<bool>? moved = null, Action<IReadOnlyList<int>>? remap = null)
    {
        return new(step => prepare(step).PeakBytes,available) { RecoverIslands = Recover };

        void Recover(PhysicsSubstep step, Func<int,bool> probe, WorldWatchdog watchdog, CancellationToken cancellation)
        {
            int saved = MinimumIslandSize;
            try
            {
                var budget = prepare(step);
                for (int attempt = 1; !probe(budget.PeakBytes); attempt++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    // B7C393 follows the current maximum, which may now
                    // be a child. Halve only on identical owner AND peak.
                    while (MinimumIslandSize > 0 && Largest().Grouped)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var before = budget;
                        Inspect(false);
                        budget = prepare(step);
                        if (before.Largest == budget.Largest && before.PeakBytes == budget.PeakBytes)
                            minimumIslandSize >>= 1;
                    }
                    if (probe(budget.PeakBytes)) continue;
                    if (!Inspect(true) && MinimumIslandSize > 0)
                    {
                        Largest().SetGrouped(true);
                        continue;
                    }
                    watchdog.Reduce(budget.PeakBytes,attempt);
                    budget = prepare(step);
                }

                RigidIsland<T> Largest()
                {
                    var part = budget.Largest;
                    if (part == null || (uint)part.Slot >= active.Count || active[part.Slot] != part || Pending != 0)
                        throw new InvalidOperationException("Expected an active largest island and no pending pairs.");
                    return part;
                }
                bool Inspect(bool checkOnly)
                {
                    var part = Largest();
                    var state = activity?.Invoke(step);
                    RequireSplit(part,masters,state);
                    if (!checkOnly) visit?.Invoke(part);
                    bool result = CheckOrSplit(part,masters,entities,edge,moved,state,remap,checkOnly);
                    if (checkOnly) connected?.Invoke(part,result);
                    return result;
                }
            }
            finally { minimumIslandSize = saved; }
        }
    }

    private void RequireSplit(RigidIsland<T> island, Func<T,IReadOnlyList<IslandMaster<T>>>? masters,
        IslandActivity<T>? activity)
    {
        bool joint = island.Key is JointRagdoll;
        if (MinimumIslandSize < 0 ||
            (joint && (masters != null || island.Actions.Count != 0 ||
                activity == null && (MinimumIslandSize != 0 || island.Grouped))) ||
            agents.Track(island.Key).Any(e => e.PendingManager != null ||
                (joint ? e.Support?.Partner == null : e.Support != null)))
            throw new NotSupportedException("Expected supplied topology or intact rigs with automatic dynamic contacts and grouping histories.");
    }

    // Both B7B970 and B5F3D0 call B7BE60. The connectivity-only
    // path must not alter grouping flags, slots, actions or tracks.
    private bool CheckOrSplit(RigidIsland<T> island, Func<T,IReadOnlyList<IslandMaster<T>>>? masters,
        Func<object,IReadOnlyList<T>>? entities, Action<int,int>? edge, Action<bool>? moved,
        IslandActivity<T>? activity, Action<IReadOnlyList<int>>? remap, bool checkOnly)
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
        if (!checkOnly) island.Maintenance &= ~IslandMaintenance.SplitMask;
        bool connected = Connected();
        if (checkOnly) return connected;
        if (connected)
        {
            island.SetGrouped(false);
            return true;
        }

        // C126F0 numbers components by first encounter. C12AA0 swaps
        // the first largest group with zero rather than sorting them.
        var groups = Enumerable.Range(0,bodies.Length).GroupBy(Root).Select(g => g.ToArray()).ToArray();
        bool grouped = island.Grouped;
        var combined = new bool[groups.Length];
        if (grouped || MinimumIslandSize != 0)
        {
            var map = Regroup(groups,bodies,entries,grouped,activity,combined);
            if (map != null)
            {
                remap?.Invoke(map);
                // C12900 renumbers bodies in place, retaining original
                // body order even when components interleave.
                var ids = new int[bodies.Length];
                for (int j = 0; j < map.Length; j++)
                    foreach (int k in groups[j]) ids[k] = map[j];
                groups = Enumerable.Range(0,bodies.Length).GroupBy(k => ids[k])
                    .OrderBy(g => g.Key).Select(g => g.ToArray()).ToArray();
                if (groups.Length == 1) return false;
            }
        }
        int largest = 0;
        for (int j = 1; j < groups.Length; j++)
            if (groups[j].Length > groups[largest].Length) largest = j;
        (groups[0],groups[largest]) = (groups[largest],groups[0]);
        (combined[0],combined[largest]) = (combined[largest],combined[0]);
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
                var child = new RigidIsland<T>(rigs?[j] ?? new object(),active.Count,[],default,
                    IslandMaintenance.None,IslandActivityFlags.Awake | IslandActivityFlags.Consolidate)
                    { Phase = unchecked((byte)(island.Phase+j-1)) };
                active.Add(child);
                parts[j] = child;
                if (!island.ActiveRequested) RequestSleep(child);
            }
            var part = parts[j];
            part.SetGrouped(combined[j]);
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
        return false;
    }

    private int[]? Regroup(int[][] groups, T[] bodies, IReadOnlyList<IslandMaster<T>>[] entries,
        bool grouped, IslandActivity<T>? activity, bool[] combined)
    {
        // B5FC4C: when the selection matches, read the previous count.
        // A single body with both counts <= 5 keeps its component active.
        static int Count(ushort counter, byte select) =>
            ((counter >> 14) == select ? counter >> 7 : counter)&127;
        var eligible = new bool[groups.Length];
        if (activity is { } step)
        {
            var component = new int[bodies.Length];
            for (int j = 0; j < groups.Length; j++)
                foreach (int k in groups[j]) component[k] = j;
            for (int k = 0; k < bodies.Length; k++)
            {
                var m = step.Motion(bodies[k]).Motion;
                if (Math.Max(Count(m.Fast.Counter,step.Selection.Fast),Count(m.Slow.Counter,step.Selection.Slow)) <= 5)
                    eligible[component[k]] = true;
            }
        }
        else Array.Fill(eligible,true);

        var map = new int[groups.Length];
        int next = 0;
        if (grouped && activity != null)
        {
            // B5F630: reserve group zero even for one eligible component.
            if (!eligible.Contains(true)) return null;
            combined[0] = true;
            for (int j = 0; j < groups.Length; j++)
                if (!eligible[j]) map[j] = ++next;
            return map;
        }

        // B5F9C0 / B5FDE0: stop looking when there is no longer
        // ten units of headroom. The candidate itself must fit strictly.
        var cost = groups.Select(g => g.Sum(k => Math.Max(1,entries[k].Count))).ToArray();
        Array.Fill(map,-1);
        for (int j = 0; j < groups.Length; j++)
        {
            if (map[j] >= 0) continue;
            int id = map[j] = next++;
            if (!eligible[j]) continue;
            int size = cost[j];
            for (int k = j+1; k < groups.Length && size+10 < MinimumIslandSize; k++)
            {
                if (map[k] >= 0 || !eligible[k] || size+cost[k] >= MinimumIslandSize) continue;
                map[k] = id;
                combined[id] = true;
                size += cost[k];
            }
        }
        return map;
    }
}
