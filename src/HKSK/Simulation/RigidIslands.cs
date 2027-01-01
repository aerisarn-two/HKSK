using System.Numerics;
using static HKX2.MotionType;

namespace HKSK.Simulation;

/// <summary>Island +10 through +1C and +28. The peak is per constraint.</summary>
public readonly record struct IslandUsage(int Peak, int Schema, int Results, int Scratch, int Constraints)
{
    internal IslandUsage Combine(IslandUsage other) => new(Math.Max(Peak,other.Peak),
        Schema+other.Schema,Results+other.Results,Scratch+other.Scratch,Constraints+other.Constraints);

    /// <summary>B580B8 solver bytes, including two extra reserve
    /// records per complete group of 80 constraints.</summary>
    public int Required(int bodies)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bodies);
        int reserve = 8+2*(Constraints/80);
        return Schema+16*(8*bodies+10+reserve)+((4*(Scratch+3*reserve)+23)&~15);
    }
}

/// <summary>Serial B58080 output. The allocator checks PeakBytes.</summary>
public readonly record struct IslandBudget<T>(int PeakBytes, int TotalBytes, RigidIsland<T>? Largest) where T : class;

/// <summary>Island +31. Havok tests both bits of each field but writes
/// the low bit when setting it. Preserve unrelated bits on every edit.</summary>
[Flags]
public enum IslandMaintenance : byte
{
    None = 0,
    Split = 1, SplitMask = 3,
    Grouped = 4, GroupMask = 12,
    CompactActions = 16, ActionMask = 48
}

/// <summary>Island +32. List membership and requested activity can differ
/// until the dirty list drains. Consolidation survives a change of list.</summary>
[Flags]
public enum IslandActivityFlags : byte
{
    None = 0,
    Active = 1, ActiveMask = 3,
    Requested = 4, RequestMask = 12,
    Consolidate = 16, ConsolidateMask = 48,
    Awake = Active | Requested,
    StateMask = ActiveMask | RequestMask
}

/// <summary>One active (+40) or sleeping (+50) entry. Body order and world slot
/// can change independently. A retired island has slot -1.</summary>
public sealed class RigidIsland<T> where T : class
{
    internal readonly List<T> Members;
    public IReadOnlyList<T> Bodies => Members;
    /// <summary>Current track key. Two skeletal keys become one combined solver.</summary>
    public object Key { get; internal set; }
    public int Slot { get; internal set; }
    public IslandUsage Usage { get; internal set; }
    public IslandMaintenance Maintenance { get; internal set; }
    public IslandActivityFlags Activity { get; internal set; }
    public byte Flags31 => (byte)Maintenance;
    public byte Flags32 => (byte)Activity;
    public byte Phase { get; internal set; }
    internal readonly List<object?> ActionSlots = [];
    public IReadOnlyList<object?> Actions => ActionSlots;
    public int ActionCapacity => ActionSlots.Capacity;
    public int DirtySlot { get; internal set; } = -1;
    public bool Sleeping => Slot >= 0 && (Activity & IslandActivityFlags.ActiveMask) == 0;
    public bool ActiveRequested => (Activity & IslandActivityFlags.RequestMask) != 0;
    public bool Grouped => (Maintenance & IslandMaintenance.GroupMask) != 0;
    public float SleepTime { get; internal set; }
    internal void MarkSplit() => Maintenance = (Maintenance & ~IslandMaintenance.SplitMask) | IslandMaintenance.Split;
    internal void SetGrouped(bool grouped) => Maintenance = (Maintenance & ~IslandMaintenance.GroupMask) |
        (grouped ? IslandMaintenance.Grouped : IslandMaintenance.None);

    internal RigidIsland(object key, int slot, List<T> members, IslandUsage usage,
        IslandMaintenance maintenance, IslandActivityFlags activity)
    {
        Key = key;
        Slot = slot;
        Members = members;
        Usage = usage;
        Maintenance = maintenance;
        Activity = activity;
    }
}

/// <summary>Serial operation 13 for active islands with type-2 agent
/// tracks or isolated free islands. Register bodies before dispatch.
/// For two JointRagdoll instances keep driving the original
/// rigs; advance the solver at the surviving Key after the merge.</summary>
public sealed partial class RigidIslands<T> where T : class
{
    private readonly RigidAgents<T> agents;
    public RigidIslands(RigidAgents<T> agents) => this.agents = agents;
    private readonly List<RigidIsland<T>> active = [];
    private readonly List<RigidIsland<T>> inactive = [];
    private readonly Dictionary<T,RigidIsland<T>> owners = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<T,int> references = new(ReferenceEqualityComparer.Instance);
    private readonly List<SweepPair<T>> pending = [];
    private readonly List<RigidIsland<T>?> dirty = [];
    public IReadOnlyList<RigidIsland<T>> Active => active;
    public IReadOnlyList<RigidIsland<T>> Inactive => inactive;
    public IReadOnlyList<RigidIsland<T>?> Dirty => dirty;
    private int minimumIslandSize;
    /// <summary>World +124 when +148 enables consolidation, otherwise zero.
    /// Split grouping uses master counts. Preparation can consolidate
    /// supplied topology, including fixed and internal agent links.</summary>
    public int MinimumIslandSize { get => minimumIslandSize; init => minimumIslandSize = value; }
    /// <summary>B62160 observer: current island, requested size, wake path.</summary>
    public Action<RigidIsland<T>,int,bool>? Searching { get; init; }
    /// <summary>Survivor and source before an automatic merge.</summary>
    public Action<RigidIsland<T>,RigidIsland<T>>? Consolidating { get; init; }
    /// <summary>After the active sweep and agent time changes, before
    /// preparing dirty islands. The observer must not change topology.</summary>
    public Action<PhysicsRebase>? Rebased { get; init; }
    public RigidIsland<T> Owner(T body) => owners[body];
    public int Pending => pending.Count+requests.Count;
    public int Capacity => pending.Capacity;
    public int Retained(T body) => references.GetValueOrDefault(body);

    public RigidIsland<T> Add(object key, IEnumerable<T> bodies, IslandUsage usage,
        IslandMaintenance maintenance = IslandMaintenance.None, IslandActivityFlags activity = IslandActivityFlags.Active,
        IEnumerable<object?>? actions = null, byte phase = 0)
    {
        var members = bodies.ToList();
        if ((activity & IslandActivityFlags.ActiveMask) == 0) throw new NotSupportedException("Expected an active island.");
        if (key is JointRagdoll solver && (solver.Motions.Length != members.Count ||
            members.Where((body,i) => agents.Collidable(body).Body != i).Any()))
            throw new ArgumentException("Supply every skeleton body in order.");
        if (members.Count == 0 || members.Count > ushort.MaxValue || active.Count+inactive.Count >= ushort.MaxValue ||
            active.Concat(inactive).Any(i => ReferenceEquals(i.Key,key)) ||
            members.Distinct(ReferenceEqualityComparer.Instance).Count() != members.Count)
            throw new ArgumentException("Expected a distinct island with a nonempty body list.");
        foreach (var body in members)
        {
            var registered = agents.Collidable(body);
            if (!ReferenceEquals(registered.Island,key) || owners.ContainsKey(body) || registered.Fixed)
                throw new ArgumentException("Expected a moving body registered on this island.");
        }
        var island = new RigidIsland<T>(key,active.Count,members,usage,maintenance,activity) { Phase = phase };
        if (actions != null)
        {
            island.ActionSlots.AddRange(actions);
            island.ActionSlots.Capacity = island.ActionSlots.Count;
            if (island.ActionSlots.Contains(null) && (maintenance & IslandMaintenance.ActionMask) == 0)
                throw new ArgumentException("Action holes require a pending compaction flag.");
        }
        agents.TrackUsage(island);
        active.Add(island);
        foreach (var body in members) owners.Add(body,island);
        return island;
    }

    /// <summary>B6E640 after integration. The island minimum queues a
    /// request; the speed veto runs later, during preparation.</summary>
    public void AfterSolve(RigidIsland<T> island, int minimum, bool deactivationEnabled)
    {
        if (island.Slot < 0 || island.Slot >= active.Count || active[island.Slot] != island)
            throw new ArgumentException("Expected an active island in this world.");
        if (minimum > 5 && island.ActiveRequested && deactivationEnabled) RequestSleep(island);
    }

    /// <summary>B61DA0. Defer the speed check until preparation.</summary>
    public void RequestSleep(RigidIsland<T> island)
    {
        if (island.Slot < 0 || island.Slot >= active.Count || active[island.Slot] != island)
            throw new ArgumentException("Expected an active island in this world.");
        Mark(island);
        island.Activity &= ~IslandActivityFlags.RequestMask;
    }

    /// <summary>B61EA0. Repeated requests keep the original dirty slot.</summary>
    public void RequestActive(RigidIsland<T> island)
    {
        var list = island.Sleeping ? inactive : active;
        if (island.Slot < 0 || island.Slot >= list.Count || list[island.Slot] != island)
            throw new ArgumentException("Expected a live island in this world.");
        Mark(island);
        if (!island.ActiveRequested && !island.Sleeping)
            island.Activity = (island.Activity & ~IslandActivityFlags.ConsolidateMask) | IslandActivityFlags.Consolidate;
        island.Activity = (island.Activity & ~IslandActivityFlags.RequestMask) | IslandActivityFlags.Requested;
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
    /// Supply activity for sleeping and waking type-3 bodies with fixed
    /// or same-island partners. Use AdvanceJoints for skeletal solvers.
    /// Consolidation can change the owner of the island being processed.</summary>
    public IslandBudget<T> Prepare(Action<RigidIsland<T>?>? cleanup = null, IslandActivity<T>? activity = null)
        => PrepareCore(cleanup,activity,false);

    private IslandBudget<T> PrepareCore(Action<RigidIsland<T>?>? cleanup, IslandActivity<T>? activity, bool joints)
    {
        if (!joints && MinimumIslandSize > 0 && dirty.Count > 0 && (Pending != 0 ||
            active.Concat(inactive).Any(i => i.Key is RagdollIsland ||
                agents.Track(i.Key).Any(e => e.Support != null || e.PendingManager != null ||
                    !Internal(i,e.First) || !Internal(i,e.Second)))))
            throw new NotSupportedException("Consolidation requires supplied topology and fixed or internal partners.");
        bool Internal(RigidIsland<T> island,T body) =>
            agents.Collidable(body).Fixed || owners.GetValueOrDefault(body) == island;
        foreach (var i in dirty)
        {
            if (i == null) continue;
            var state = i.Activity & IslandActivityFlags.StateMask;
            var consolidation = i.Activity & IslandActivityFlags.ConsolidateMask;
            bool valid = consolidation is IslandActivityFlags.None or IslandActivityFlags.Consolidate;
            if (valid && state == IslandActivityFlags.Awake) continue;
            // B6095B leaves bit 4 set on a newly split child. Sleep,
            // veto and wake preserve it until a matching active request.
            if (!valid || state is not (IslandActivityFlags.Active or IslandActivityFlags.Requested) ||
                activity == null || Pending != 0 ||
                !joints && (i.Key is RagdollIsland ||
                    i.Members.Any(b => agents.Links(b).Any(e =>
                        agents.Collidable(e.Opposite(b)) is { Fixed: false } other && !ReferenceEquals(other.Island,i.Key)))))
                throw new NotSupportedException("Expected motion records with fixed or internal partners or a registered joint step.");
        }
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
            if ((item.Maintenance & IslandMaintenance.ActionMask) != 0)
            {
                item.ActionSlots.RemoveAll(a => a == null);
                item.Maintenance &= ~IslandMaintenance.ActionMask;
            }
            if ((item.Activity & IslandActivityFlags.StateMask) != IslandActivityFlags.Awake) ChangeActivity(item,activity!.Value);
            else if ((item.Activity & IslandActivityFlags.ConsolidateMask) != 0)
            {
                item.Activity &= ~IslandActivityFlags.ConsolidateMask;
                Consolidate(item,false);
            }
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

    private void ChangeActivity(RigidIsland<T> island, IslandActivity<T> step, bool allowConsolidation = true)
    {
        bool wake = island.Sleeping;
        var records = new IslandMotion[island.Members.Count];
        for (int j = 0; j < records.Length; j++)
        {
            var body = records[j] = step.Motion(island.Members[j]);
            if (body.Motion.Frame.Sweep == null)
                throw new InvalidOperationException("Expected a physical sweep.");
            if (!wake && !body.CanSleep())
            {
                island.Activity |= IslandActivityFlags.Requested;
                return;
            }
        }
        var source = wake ? inactive : active;
        var target = wake ? active : inactive;
        source[island.Slot] = source[^1];
        source[island.Slot].Slot = island.Slot;
        source.RemoveAt(source.Count-1);
        island.Slot = target.Count;
        target.Add(island);
        island.Activity = (island.Activity & ~IslandActivityFlags.ActiveMask) |
            (wake ? IslandActivityFlags.Active : IslandActivityFlags.None);
        if (!wake) island.SleepTime = step.Time;
        foreach (var body in records)
            if (wake) body.Wake(step.Selection);
            else body.Sleep(step.Time);
        if (island.Key is JointRagdoll rig)
            for (int j = 0; j < records.Length; j++) rig.StoreActivity(j,records[j]);
        if (wake) agents.Warp(island.Key,island.SleepTime,step.Time);
        step.Changed?.Invoke(island);
        if (wake && (!allowConsolidation || !Consolidate(island,true))) Promote(island);
    }

    // B5EC62 reserves one body and three constraints on wake. B61CF5
    // uses the current counts on cancellation. Restart at the last
    // active slot after every merge, even if the candidate survived.
    private bool Consolidate(RigidIsland<T> island, bool wake)
    {
        bool merged = false;
        while (true)
        {
            int size = Math.Max(island.Members.Count+(wake ? 1 : 0),island.Usage.Constraints+(wake ? 3 : 0));
            Searching?.Invoke(island,size,wake);
            if (size >= MinimumIslandSize) break;
            var other = active.FindLast(i => i != island && i.ActiveRequested &&
                Math.Max(i.Members.Count,i.Usage.Constraints)+size < MinimumIslandSize);
            if (other == null) break;
            other.SetGrouped(true);
            island = Merge(island,other,Consolidating);
            merged = true;
        }
        return merged;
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

    /// <summary>B4AFF0 before each linear and angular setter. Call for
    /// each drive, including zero-step placements, before AdvanceJoints.
    /// The observer receives body index and whether activation was requested.</summary>
    public void ApplyDrive(RigidIsland<T> island, RagdollDriveFrame drive, PhysicsSelection selection,
        Action<int,bool>? offer = null, Action<int>? moved = null)
    {
        if (island.Key is not JointRagdoll rig)
            throw new ArgumentException("Expected a joint island.");
        ApplyDrive(island,rig,drive,selection,offer,moved);
    }

    /// <summary>Graph drive under an outer world lock, on an intact rig.
    /// Transform and velocity setters run now. Drain Moved requests with
    /// ApplyMoved after all listeners, before preparing the solver, even
    /// on a zero callback. Requests retain handles, not transform copies.</summary>
    public void ApplyLockedDrive(RigidIsland<T> island, RagdollDriveFrame drive, PhysicsSelection selection,
        Action<int,bool>? offer = null)
    {
        if (island.Key is not JointRagdoll rig || !rig.Drives(rig))
            throw new NotSupportedException("Expected an intact joint island.");
        ApplyDrive(island,rig,drive,selection,offer,
            index => QueueBody(new(RigidRequestKind.Moved,island.Bodies[index])));
    }

    /// <summary>After a merge, supply the current owner and the original
    /// driver rig. Setter indices are relative to that rig. The moved
    /// callback runs before each placement's two activation checks.</summary>
    public void ApplyDrive(RigidIsland<T> island, JointRagdoll rig, RagdollDriveFrame drive,
        PhysicsSelection selection, Action<int,bool>? offer = null, Action<int>? moved = null)
    {
        if (island.Key is not JointRagdoll solver || !solver.Drives(rig) || island.Slot < 0 ||
            owners[island.Bodies[0]] != island)
            throw new ArgumentException("Expected a driver rig belonging to this island.");
        void Write(int index)
        {
            for (int j = 0; j < 2; j++)
            {
                bool request = !island.ActiveRequested;
                if (request)
                {
                    rig.ResetCounters(index,selection);
                    RequestActive(island);
                }
                offer?.Invoke(index,request);
            }
        }
        rig.Apply(drive,index =>
        {
            moved?.Invoke(index);
            Write(index);
        });
        if (drive.Rigid?.Hierarchy is { } hierarchy)
            foreach (var write in hierarchy.Writes) Write(write.Body);
    }

    /// <summary>Serial type-3 joint islands with one or two skeletons.
    /// Drives run first. Visit active slots in reverse after sleep/wake,
    /// even when the previous step had all islands asleep. Refit and
    /// process contacts in the resulting Active order only.</summary>
    public IslandBudget<T> AdvanceJoints(PhysicsSubstep step, ref PhysicsSelection selection, Vector3 gravity,
        bool deactivationEnabled, Action<RigidIsland<T>>? changed = null, Action<RigidIsland<T>,int>? solved = null)
    {
        RequireJoints(step,deactivationEnabled);
        if (step.Rebase is { } shift) RebaseJoints(shift);
        var budget = PrepareCore(null,JointActivity(step.Start,selection,changed),true);
        SolveJoints(step,ref selection,gravity,deactivationEnabled,solved);
        return budget;
    }

    private void RequireJoints(PhysicsSubstep step, bool deactivationEnabled)
    {
        if (!(step.Duration > 0)) throw new ArgumentOutOfRangeException(nameof(step));
        if (Pending != 0 || MinimumIslandSize < 0 ||
            MinimumIslandSize > 0 && (!deactivationEnabled ||
                active.Concat(inactive).Sum(i => i.Key is JointRagdoll r ? r.RigCount : 0) > 2) ||
            active.Concat(inactive).Any(i => i.Key is not JointRagdoll ||
                i.Actions.Count != 0 || agents.Track(i.Key).Any(e => e.Support == null ||
                    MinimumIslandSize > 0 && e.Support.Partner == null ||
                    !ReferenceEquals(agents.Collidable(e.First).Island,i.Key) ||
                    !agents.Collidable(e.Second).Fixed && !ReferenceEquals(agents.Collidable(e.Second).Island,i.Key))))
            throw new NotSupportedException("Expected joint islands with fixed or internal contacts, no actions or pending merges.");
    }

    /// <summary>ContinuousPass.Rebase after split maintenance. Apply the
    /// shift once, including when the first budget request is refused.</summary>
    public void RebaseJoints(PhysicsRebase shift)
    {
        if (active.Any(i => i.Key is not JointRagdoll))
            throw new NotSupportedException("Expected articulated islands.");
        Rebase(shift,JointMotion);
    }

    /// <summary>SolverMemory.Prepare phase of AdvanceJoints. May change
    /// island ownership and activity even if admission is refused.</summary>
    public IslandBudget<T> PrepareJoints(PhysicsSubstep step, PhysicsSelection selection,
        bool deactivationEnabled, Action<RigidIsland<T>>? changed = null)
    {
        RequireJoints(step,deactivationEnabled);
        return PrepareCore(null,JointActivity(step.Start,selection,changed),true);
    }

    /// <summary>ContinuousPass.Integrate after an admitted PrepareJoints.
    /// The selection advances once even when all islands sleep.</summary>
    public void IntegrateJoints(PhysicsSubstep step, ref PhysicsSelection selection, Vector3 gravity,
        bool deactivationEnabled, Action<RigidIsland<T>,int>? solved = null)
    {
        RequireJoints(step,deactivationEnabled);
        SolveJoints(step,ref selection,gravity,deactivationEnabled,solved);
    }

    private void SolveJoints(PhysicsSubstep step, ref PhysicsSelection selection, Vector3 gravity,
        bool deactivationEnabled, Action<RigidIsland<T>,int>? solved)
    {
        selection = selection.Next();
        for (int j = active.Count-1; j >= 0; j--)
        {
            var island = active[j];
            int minimum = ((JointRagdoll)island.Key).Solve(step,gravity,selection);
            solved?.Invoke(island,minimum);
            AfterSolve(island,minimum,deactivationEnabled);
        }
    }

    // B80D60 visits the active array forward after split maintenance.
    // A pending wake still belongs to the old epoch until B5EAE0.
    private void Rebase(PhysicsRebase shift, Func<T,IslandMotion> motion)
    {
        foreach (var island in active)
        {
            for (int j = 0; j < island.Members.Count; j++)
            {
                var body = motion(island.Members[j]);
                body.Motion = body.Motion.Rebase(shift);
                if (island.Key is JointRagdoll rig) rig.StoreActivity(j,body);
            }
            agents.Warp(island.Key,shift.OldEnd,shift.NewEnd);
        }
        Rebased?.Invoke(shift);
    }

    private IslandMotion JointMotion(T handle)
    {
        var rig = (JointRagdoll)owners[handle].Key;
        return rig.Activity(agents.Collidable(handle).Body!.Value);
    }

    /// <summary>Activity source for CreateSolverMemory on joint islands.
    /// Pass the pre-solve selection. Motion queries follow current owners
    /// through repeated splits in the same watchdog invocation.</summary>
    public IslandActivity<T> JointActivity(float time, PhysicsSelection selection, Action<RigidIsland<T>>? changed = null)
        => new(time,selection,JointMotion,changed);

    /// <summary>B6E1B0 for isolated free type-3 bodies. Pass each positive
    /// substep and retain selection across calls, even if all islands sleep.
    /// The budget assumes successful serial allocation.</summary>
    public IslandBudget<T> AdvanceFree(PhysicsSubstep step, ref PhysicsSelection selection,
        Func<T,IslandMotion> motion, Func<T,FreeMotionSettings> settings, Vector3 gravity,
        bool deactivationEnabled, Action<RigidIsland<T>>? changed = null,
        Action<RigidIsland<T>,int>? solved = null)
    {
        if (!(step.Duration > 0)) throw new ArgumentOutOfRangeException(nameof(step));
        RequireFree();
        if (step.Rebase is { } shift) Rebase(shift,motion);
        var budget = Prepare(activity:new(step.Start,selection,motion,changed));
        SolveFree(step,ref selection,motion,settings,gravity,deactivationEnabled,solved);
        return budget;
    }

    /// <summary>ContinuousPass.Rebase for isolated free islands. Run once
    /// before the first budget scan, even if admission later fails.</summary>
    public void RebaseFree(PhysicsRebase shift, Func<T,IslandMotion> motion)
    {
        RequireFree();
        Rebase(shift,motion);
    }

    /// <summary>ContinuousPass.Integrate after Prepare has returned an
    /// admitted budget. Use the same selection and motion lookup for
    /// Prepare and IntegrateFree. Only admission advances selection.
    /// Type 4 is supported with island deactivation disabled.</summary>
    public void IntegrateFree(PhysicsSubstep step, ref PhysicsSelection selection,
        Func<T,IslandMotion> motion, Func<T,FreeMotionSettings> settings, Vector3 gravity,
        bool deactivationEnabled, Action<RigidIsland<T>,int>? solved = null)
    {
        if (!(step.Duration > 0)) throw new ArgumentOutOfRangeException(nameof(step));
        RequireFree();
        SolveFree(step,ref selection,motion,settings,gravity,deactivationEnabled,solved);
    }

    private void SolveFree(PhysicsSubstep step, ref PhysicsSelection selection,
        Func<T,IslandMotion> motion, Func<T,FreeMotionSettings> settings, Vector3 gravity,
        bool deactivationEnabled, Action<RigidIsland<T>,int>? solved)
    {
        selection = selection.Next();
        for (int j = active.Count-1; j >= 0; j--)
        {
            var island = active[j];
            int minimum = int.MaxValue;
            foreach (var handle in island.Members)
            {
                var body = motion(handle);
                var config = settings(handle);
                if ((config.Type != MOTION_BOX_INERTIA && (config.Type != MOTION_KEYFRAMED || deactivationEnabled)) ||
                    config.Radius != body.Radius)
                    throw new ArgumentException("Expected matching box settings or an always-active keyframed body.");
                var result = body.Motion.Step(config,step,gravity,selection,out _);
                body.Motion = result.Next;
                minimum = Math.Min(minimum,result.Inactive);
            }
            solved?.Invoke(island,minimum);
            AfterSolve(island,minimum,deactivationEnabled);
        }
    }

    private void RequireFree(bool draining = false)
    {
        if ((!draining && Pending != 0) || active.Concat(inactive).Any(i => i.Key is RagdollIsland ||
            i.Usage.Schema != 0 || i.Usage.Constraints != 0 || i.Actions.Count != 0 ||
            i.Bodies.Any(b => agents.Links(b).Count != 0)))
            throw new NotSupportedException("Expected isolated free islands without actions or constraints.");
    }

    /// <summary>Pass as RigidAgents.Dispatch's merge callback while the
    /// world is locked. Duplicate offers retain both bodies again.</summary>
    public void Queue(SweepPair<T> pair)
    {
        if (!owners.ContainsKey(pair.Moving) || !owners.ContainsKey(pair.Other))
            throw new ArgumentException("Both bodies must belong to this world.");
        if (OperationDepth != 0) throw new NotSupportedException("Nested merge requests are not supported.");
        // B7F720 removes this slot after copying it to the pair array.
        ReserveRequest();
        if (pending.Count == pending.Capacity) pending.Capacity = Math.Max(1,2*pending.Count);
        pending.Add(pair);
        references[pair.Moving] = Retained(pair.Moving)+1;
        references[pair.Other] = Retained(pair.Other)+1;
    }

    /// <summary>B7F9C0. Sort once, then recheck world membership, motion
    /// type and current ownership at each pop. Supply activity when an
    /// endpoint sleeps. Observers must not mutate the world or queue.</summary>
    public void Drain(Func<T,bool>? stillDynamicHere = null, Action<SweepPair<T>>? visit = null,
        Action<RigidIsland<T>,RigidIsland<T>>? merging = null, IslandActivity<T>? activity = null,
        RigidServices<T>? services = null)
    {
        if (pending.Any(p => owners[p.Moving].Sleeping || owners[p.Other].Sleeping))
        {
            if (activity == null || dirty.Count != 0)
                throw new NotSupportedException("Sleeping merges require motion records and a clean dirty list.");
            RequireFree(draining:true);
        }
        DrainRequests(services,() => DrainCore(stillDynamicHere,visit,merging,activity));
    }

    /// <summary>B57A30(world,0,1) for ContinuousPass.Refresh. Supply an
    /// unlocked world of moving capsules with fixed capsule supports,
    /// no phantoms and no pending operations. Optional routes supply
    /// changed filter words and qualities (pair quality 0 or 1). They
    /// take effect together before the first overlap query. Visit sees
    /// retained links and unfiltered candidates before dispatch.
    /// Observers must not change the world or retain the live lists.</summary>
    public void RefreshFixed(AxisSweep<T> sweep,
        Action<T,IReadOnlyList<RigidAgent<T>>,IReadOnlyList<SweepPair<T>>>? visit = null,
        Action<bool,SweepPair<T>>? listener = null, Action<bool,RigidAgent<T>>? lifetime = null,
        Func<T,(uint Filter,BodyQuality Quality)>? routes = null)
    {
        if (Pending != 0) throw new InvalidOperationException("Drain pending operations before refresh.");
        if (routes != null)
            foreach (var island in active.Concat(inactive))
                foreach (var body in island.Members)
                    agents.SetCapsuleRoute(body,routes(body));
        foreach (var island in active.Concat(inactive))
            foreach (var body in island.Members)
                agents.RefreshFixed(body,sweep,visit,listener,lifetime);
    }

    /// <summary>B6DF68 or 10D578B after body dispatch. Use the same step
    /// and the selection already advanced by AdvanceJoints. A mixed pair
    /// wakes the sleeping rig before transferring its agents.</summary>
    public void DrainJoints(PhysicsSubstep step, PhysicsSelection selection,
        Action<RigidIsland<T>>? changed = null, Action<SweepPair<T>>? visit = null,
        Action<RigidIsland<T>,RigidIsland<T>>? merging = null, RigidServices<T>? services = null)
    {
        if (OperationCount == 0) return;
        if (pending.Count != 0 && (!(step.Duration > 0) || MinimumIslandSize < 0 || active.Count+inactive.Count != 2 || active.Count == 0 ||
            active.Concat(inactive).Any(i => i.Key is not JointRagdoll || i.Actions.Count != 0) ||
            pending.Any(p => owners[p.Moving].Sleeping)))
            throw new NotSupportedException("Expected crossings from an active rig to one other rig.");
        DrainRequests(services,() => DrainCore(null,visit,merging,JointActivity(step.Start,selection,changed)));
    }

    private void DrainCore(Func<T,bool>? stillDynamicHere, Action<SweepPair<T>>? visit,
        Action<RigidIsland<T>,RigidIsland<T>>? merging, IslandActivity<T>? activity)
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
                Merge(a,b,merging,activity);
            Release(first);
            Release(second);
        }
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

    private RigidIsland<T> Merge(RigidIsland<T> a, RigidIsland<T> b,
        Action<RigidIsland<T>,RigidIsland<T>>? merging = null, IslandActivity<T>? activity = null)
    {
        if (a.Members.Count < b.Members.Count ||
            a.Members.Count == b.Members.Count && a.Slot > b.Slot) (a,b) = (b,a);
        merging?.Invoke(a,b);
        if (a.Members.Count+b.Members.Count > ushort.MaxValue)
            throw new NotSupportedException("Island body index exceeds the verified range.");
        bool requested = a.ActiveRequested || b.ActiveRequested;
        // B5EF92 wakes only a mismatched endpoint. Its promotion can
        // change both list slots, but the survivor was already selected.
        if (a.Sleeping != b.Sleeping)
        {
            var sleeping = a.Sleeping ? a : b;
            sleeping.Activity |= IslandActivityFlags.Requested;
            ChangeActivity(sleeping,activity!.Value,allowConsolidation:false);
        }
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
        var flags = a.Maintenance | b.Maintenance;
        a.Maintenance &= ~(IslandMaintenance.SplitMask | IslandMaintenance.ActionMask);
        a.Maintenance |= flags & IslandMaintenance.GroupMask;
        if ((flags & IslandMaintenance.SplitMask) != 0) a.Maintenance |= IslandMaintenance.Split;
        if ((flags & IslandMaintenance.ActionMask) != 0) a.Maintenance |= IslandMaintenance.CompactActions;
        a.Activity = (a.Activity & ~IslandActivityFlags.RequestMask) |
            (requested ? IslandActivityFlags.Requested : IslandActivityFlags.None);
        if (b.DirtySlot >= 0)
        {
            Mark(a);
            dirty[b.DirtySlot] = null;
            b.DirtySlot = -1;
        }
        // B5F1B4 swaps the last island into the vacancy before B5F2A9
        // promotes a strictly larger result to the front.
        var list = b.Sleeping ? inactive : active;
        list[b.Slot] = list[^1];
        list[b.Slot].Slot = b.Slot;
        list.RemoveAt(list.Count-1);
        b.Slot = -1;
        if (!a.Sleeping) Promote(a);
        return a;
    }

    private void Promote(RigidIsland<T> a)
    {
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
