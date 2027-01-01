using System.Numerics;
using HKX2;
using static HKX2.MotionType;

namespace HKSK.Simulation;

/// <summary>One moving body's current motion, including the inverse
/// inertia in Settings and the inverse mass in the fourth lane.</summary>
public readonly record struct MotionSlot(FreeMotion Motion, FreeMotionSettings Settings,
    float InverseMass, byte DeactivationClass)
{
    public ToiMotion Toi => new(Settings.Type,Motion,new(Settings.InverseInertia,InverseMass));
}

/// <summary>Retain across keyframing and subsequent drive writes. A body
/// created as keyframed can have no dynamic motion to restore.</summary>
public sealed class RigidMotionState(MotionSlot current)
{
    /// <summary>Stable identity for the island solver, including across conversions.</summary>
    public IslandMotion Body { get; } = new(current.Motion,current.Settings.Radius);
    public FreeMotionSettings Settings { get; private set; } = current.Settings;
    private float inverseMass = current.InverseMass;
    private byte deactivationClass = current.DeactivationClass;
    public MotionSlot Current
    {
        get => new(Body.Motion,Settings,inverseMass,deactivationClass);
        set
        {
            Body.Motion = value.Motion;
            Body.Radius = value.Settings.Radius;
            Settings = value.Settings;
            inverseMass = value.InverseMass;
            deactivationClass = value.DeactivationClass;
        }
    }
    public (MotionSlot Slot, BodyQuality Quality)? Saved { get; private set; }

    // B61450. Only the motion state, velocities and phase cross both
    // ways. Restoring a saved box reuses its two deactivation references.
    internal BodyQuality Convert(MotionType target, BodyQuality quality, PhysicsSelection selection)
    {
        var m = Body.Motion;
        var settings = Settings;
        if (target == MOTION_KEYFRAMED)
        {
            Saved = (Current,quality);
            settings = settings with { Type = MOTION_KEYFRAMED, GravityFactor = 1, InverseInertia = default };
            inverseMass = 0;
            m = m with { Fast = default, Slow = default };
            quality = BodyQuality.Keyframed;
        }
        else if (Saved is { } saved)
        {
            settings = settings with { Type = MOTION_BOX_INERTIA, GravityFactor = saved.Slot.Settings.GravityFactor,
                InverseInertia = saved.Slot.Settings.InverseInertia };
            inverseMass = saved.Slot.InverseMass;
            m = m with { Fast = saved.Slot.Motion.Fast with { Counter = 0 },
                         Slow = saved.Slot.Motion.Slow with { Counter = 0 } };
            quality = saved.Quality;
            Saved = null;
        }
        // A generic dynamic request on a box still runs B61891. Keep
        // both low 14-bit histories, replacing just the selection bits.
        var reset = IslandMotion.ResetCounters(m,selection);
        Settings = settings;
        Body.Motion = m with
        {
            Fast = m.Fast with { Counter = (ushort)((m.Fast.Counter & 0x3fff) | reset.Fast.Counter) },
            Slow = m.Slow with { Counter = (ushort)((m.Slow.Counter & 0x3fff) | reset.Slow.Counter) }
        };
        return quality;
    }
}

/// <summary>Published broadphase and read-only observers for B56FD0.
/// Offers are reported before the ordered addition filter.</summary>
public sealed record FixedRefresh<T>(AxisSweep<T> Sweep) where T : class
{
    public Action<RigidAgent<T>>? Retained { get; init; }
    public Action<T,IReadOnlyList<RigidAgent<T>>,IReadOnlyList<SweepPair<T>>>? Visit { get; init; }
    public Action<bool,SweepPair<T>>? Listener { get; init; }
    public Action<bool,RigidAgent<T>>? Lifetime { get; init; }
}

/// <summary>Services for B4D3F0 and B56FD0. Refresh observes the two
/// filter modes on entry. Supply Fixed for linked bodies or nonempty
/// overlaps. Notifications observe the completed operation.</summary>
public sealed record MotionServices<T>(Func<T,RigidMotionState> State, Action<T,FilterUpdate,CollectionFilter> Refresh) where T : class
{
    public FixedRefresh<T>? Fixed { get; init; }
    public Action<T>? WorldChanged { get; init; }
    public Action<T>? BodyChanged { get; init; }
}

public sealed partial class RigidIslands<T>
{
    private void RequireFixedSupports(Func<T,RigidMotionState> state)
    {
        if (Pending != 0 || inactive.Count != 0 || dirty.Count != 0)
            throw new NotSupportedException("Expected prepared awake islands with no pending operations.");
        foreach (var island in active)
        {
            if (island.Bodies.Count != 1 || island.Key is RagdollIsland || island.Actions.Count != 0 || !island.ActiveRequested)
                throw new NotSupportedException("Expected one awake standalone body per island.");
            var handle = island.Bodies[0];
            var slot = state(handle).Current;
            var masters = agents.FixedMasters(handle);
            agents.CheckMotionLinks(handle);
            if (slot.Motion.Phase != byte.MaxValue || slot.DeactivationClass != 0 ||
                slot.Settings.Type is not (MOTION_BOX_INERTIA or MOTION_KEYFRAMED) ||
                slot.Settings.Type == MOTION_KEYFRAMED && agents.Links(handle).Count != 0 ||
                masters.Count != island.Usage.Constraints ||
                agents.Links(handle).Any(e => e.Route.Quality is not (CollisionClass.Discrete or CollisionClass.SimpleToi) ||
                    e.Support?.Manager == null))
                throw new NotSupportedException("Expected always-active box motion with discrete or simple fixed contacts or an unlinked keyframe.");
        }
    }

    /// <summary>104B173 after the last callback on a fixed-support world.
    /// Call even on zero-only frames. Supply the layer resolved through +18.</summary>
    public void FinishFixedFrame(Func<T,RigidMotionState> state, Func<T,uint?> filter,
        Action<T,bool>? clearing = null)
    {
        RequireFixedSupports(state);
        FinishKeyframes(state,filter,clearing);
    }

    /// <summary>B6E1B0 after admission for single-body islands with fixed
    /// box partners. The same selection drives free and constrained paths.
    /// Publish bounds and process the agent tracks after this call.</summary>
    public void IntegrateFixedSupports(PhysicsSubstep step, ref PhysicsSelection selection,
        Func<T,RigidMotionState> state, JointSolver solver, Vector3 gravity)
    {
        if (!(step.Duration > 0) || solver.Steps <= 0 || solver.Microsteps <= 0 || !(solver.Tau > 0))
            throw new ArgumentException("Expected a positive solver interval and iteration settings.");
        if (step.Rebase != null) throw new NotSupportedException("Fixed support integration requires an unshifted interval.");
        RequireFixedSupports(state);
        selection = selection.Next();
        for (int j = active.Count-1; j >= 0; j--)
        {
            var handle = active[j].Bodies[0];
            var body = state(handle);
            var masters = agents.FixedMasters(handle);
            if (masters.Count == 0)
            {
                body.Body.Motion = body.Body.Motion.Step(body.Settings,step,gravity,selection,out _).Next;
                continue;
            }
            var contacts = new JointRagdoll(body.Current,solver,masters.Select(e => e.Support!).ToArray());
            contacts.Solve(step,gravity,selection);
            body.Body.Motion = contacts.Motions[0];
        }
    }

    /// <summary>Refresh one moving capsule against fixed boxes and capsules.
    /// Mode 1 only visits existing links. Child mode 1 calls C05C10 on
    /// retained links. Supply the new filter and quality if changed.</summary>
    public void RefreshBody(T body, FixedRefresh<T> services, FilterUpdate mode = FilterUpdate.FullCheck,
        CollectionFilter children = CollectionFilter.Process, (uint Filter,BodyQuality Quality)? route = null)
    {
        if (mode > FilterUpdate.ExistingOnly || children > CollectionFilter.Process ||
            !owners.ContainsKey(body) || agents.Collidable(body).Shape != RigidShape.Capsule)
            throw new NotSupportedException("Expected a registered moving capsule and filter modes 0 or 1.");
        if (route is { } changed) agents.SetCapsuleRoute(body,changed);
        agents.RefreshFixed(body,services.Sweep,services.Visit,services.Listener,services.Lifetime,
            mode == FilterUpdate.FullCheck,children == CollectionFilter.Process ? services.Retained : null);
    }

    /// <summary>Unlocked execution, also usable as RigidServices.Dispatch.
    /// Requests 1 and 3 select dynamic box motion; 4 selects keyframing.</summary>
    public void ApplyMotion(RigidRequest<T> request, PhysicsSelection selection, MotionServices<T> services)
    {
        T body = request.Body;
        if (Owner(body).Sleeping || services.Fixed == null && agents.Links(body).Count != 0)
            throw new NotSupportedException("Expected an active body and a sweep for linked conversions.");
        if (services.Fixed != null)
        {
            if (agents.Collidable(body).Shape != RigidShape.Capsule || Owner(body).Key is JointRagdoll ||
                Owner(body).Usage.Constraints != agents.FixedMasters(body).Count)
                throw new NotSupportedException("Expected a capsule with only fixed contact constraints.");
            agents.CheckMotionLinks(body);
        }
        void Refresh(FilterUpdate mode, CollectionFilter children)
        {
            services.Refresh(body,mode,children);
            if (services.Fixed != null) RefreshBody(body,services.Fixed,mode,children);
        }
        if (request.Kind == RigidRequestKind.Filter)
        {
            Refresh((FilterUpdate)request.First,(CollectionFilter)request.Second);
            return;
        }
        var state = services.State(body);
        var old = state.Settings.Type;
        var target = (MotionType)request.First;
        var mode = (FilterUpdate)request.Third;
        if (request.Kind != RigidRequestKind.Motion || old is not (MOTION_BOX_INERTIA or MOTION_KEYFRAMED) ||
            target is not (MOTION_DYNAMIC or MOTION_BOX_INERTIA or MOTION_KEYFRAMED) ||
            (EntityActivation)request.Second != EntityActivation.Activate || mode > FilterUpdate.ExistingOnly ||
            old == MOTION_BOX_INERTIA && state.Saved != null)
            throw new NotSupportedException("Expected a box/keyframe drive request.");
        if (target != old && (old != MOTION_KEYFRAMED || state.Saved != null))
        {
            references[body] = Retained(body)+1;
            try
            {
                agents.SetQuality(body,state.Convert(target,agents.Quality(body),selection));
                Refresh(mode,CollectionFilter.Process);
            }
            finally { Release(body); }
        }
        // B4D43B follows even a no-op or a missing saved motion.
        services.WorldChanged?.Invoke(body);
        services.BodyChanged?.Invoke(body);
    }
}
