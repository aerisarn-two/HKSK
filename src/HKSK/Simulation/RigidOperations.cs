using HKX2;
using static HKX2.MotionType;

namespace HKSK.Simulation;

public enum RigidRequestKind : byte { Motion = 4, Filter = 19, Moved = 23 }

/// <summary>Body and argument bytes copied into one B7F4E0 record.
/// Moved requests the B4DCD0 update after a transform write.</summary>
public readonly record struct RigidRequest<T>(RigidRequestKind Kind, T Body, byte First = 0,
    byte Second = 0, byte Third = 0) where T : class
{
    public static RigidRequest<T> Motion(T body, MotionType type, EntityActivation activation = EntityActivation.Activate,
        FilterUpdate mode = FilterUpdate.FullCheck) =>
        new(RigidRequestKind.Motion,body,(byte)type,(byte)activation,(byte)mode);

    public static RigidRequest<T> Filter(T body, FilterUpdate mode = FilterUpdate.FullCheck,
        CollectionFilter children = CollectionFilter.Process) =>
        new(RigidRequestKind.Filter,body,(byte)mode,(byte)children);
}

/// <summary>Unlocked terminal services B4D3F0, B56FD0 and B4DCD0.
/// Only Filter checks membership before calling the service. Dispatch
/// may queue more body requests. Visit and Releasing are observers.</summary>
public sealed record RigidServices<T>(Func<T,bool> InWorld, Action<RigidRequest<T>> Dispatch) where T : class
{
    public Action<RigidRequest<T>>? Visit { get; init; }
    public Action<T>? Releasing { get; init; }
}

/// <summary>Operation 23 on a primitive. Supply the continuous
/// world's queue, or null in discrete simulation. Publish receives the
/// unexpanded bounds batch before the optional world flush.</summary>
public sealed record MovedServices<T>(float Tolerance, Func<T,FreeMotion> Motion, Action<T,BodyRefit> Publish)
    where T : class
{
    public ToiQueue? Continuous { get; init; }
    /// <summary>Optional body +10 check at B4DCDA, including late detachment.</summary>
    public Func<T,bool>? InWorld { get; init; }
    /// <summary>For a fixed body, supply its island's requested activity
    /// bits and the opposite handles' current broadphase keys.</summary>
    public IslandActivityFlags FixedActivity { get; init; }
    public Func<T,uint>? SortKey { get; init; }
    /// <summary>Share the publishing AxisSweep's Memory across placements.</summary>
    public CollisionMemory? Memory { get; init; }
    public Action<RigidAgent<T>>? Invalidated { get; init; }
    public Action<T>? BoundsInvalidated { get; init; }
    /// <summary>Set to the preceding solver selection if world +156 is enabled.</summary>
    public PhysicsSelection? AutoWake { get; init; }
    public Action<T>? ActivationRequested { get; init; }
    public Action? Flush { get; init; }
    /// <summary>B4DDC6. Supply the world's body handlers for automatic
    /// dispatch on unlock. Leave null to defer dispatch (world +100 set).</summary>
    public RigidServices<T>? AtUnlock { get; init; }
}

public sealed partial class RigidIslands<T>
{
    private List<RigidRequest<T>> requests = new(1);
    public int RequestCapacity => requests.Capacity;
    /// <summary>World +110 while B7F9C0 owns a detached array.</summary>
    public int OperationDepth { get; private set; }
    /// <summary>World +F0. A recursive drain bypasses B5C3E0 so this
    /// can remain positive even when Pending is zero.</summary>
    public int OperationCount { get; private set; }

    /// <summary>B4DCD0 after the caller has written the transform. For a
    /// locked world queue Moved and call this at dispatch. Moving primitives
    /// or fixed boxes with moving partners. Only change link
    /// membership during publication, after both invalidation passes.</summary>
    public void ApplyMoved(T body, MovedServices<T> services)
    {
        if (services.InWorld?.Invoke(body) == false) return;
        var collidable = agents.Collidable(body);
        var links = agents.Links(body);
        var island = collidable.Fixed ? null : Owner(body);
        if (collidable.MotionRadius is not float radius ||
            links.Any(link => link.Route.Slot is not (AgentSlot.Gsk or AgentSlot.BoxBox) &&
                link.Route is not { Slot: AgentSlot.Delegate, Child: ChildAgent.CapsuleCapsule, Quality: CollisionClass.Discrete }))
            throw new NotSupportedException("Expected a primitive with motion radius and supported links.");
        if (collidable.Fixed)
        {
            if (collidable.Shape != RigidShape.Box || links.Any(e => agents.Collidable(e.Opposite(body)).Fixed))
                throw new NotSupportedException("Expected a fixed box with moving partners.");
            if (links.Count > 1)
            {
                // C03870 sorts only the temporary copy. Stored indices
                // must still point to the original link slots afterwards.
                var key = services.SortKey ?? throw new ArgumentException("Supply fixed partner sort keys.");
                var copy = links.ToList();
                Sort(copy,0,copy.Count-1,(a,b) => key(a.Opposite(body)).CompareTo(key(b.Opposite(body))));
                links = copy;
            }
        }
        else if (!island!.ActiveRequested && (island.Key is not JointRagdoll rig || !rig.Drives(rig) ||
            collidable.Body == null || collidable.Shape != RigidShape.Capsule))
            throw new NotSupportedException("Inactive placement requires a capsule on an intact joint rig.");
        // B6E8F0 calls C07070 itself, then its B6F2D0 callback repeats
        // the invalidation. Do not clear the simplex or contact history.
        foreach (var link in links)
        {
            for (int i = 0; i < 2; i++)
            {
                if (link.Route.Command == AgentCommand.CallWithTime) link.SetSeparation(-1,default);
                services.Invalidated?.Invoke(link);
            }
            // B6F0D6 tests after both calls. A prior failure still lets
            // the first link run, then returns to bounds invalidation.
            if (services.Memory?.Failed == true) break;
        }
        services.BoundsInvalidated?.Invoke(body);
        services.Continuous?.CancelMoved(body);
        var motion = services.Motion(body);
        var bounds = collidable.Geometry.Bounds(motion.Frame.Current,services.Tolerance*.5f);
        services.Publish(body,BodyRefit.Create(motion,bounds,radius,services.Tolerance));
        // B4B240 tests requested activity, not the physical list slot.
        // An automatic activation does not suppress this write's notices.
        if (((island?.Activity ?? services.FixedActivity) & IslandActivityFlags.RequestMask) == 0)
        {
            if (island != null && services.AutoWake is { } selection)
            {
                ((JointRagdoll)island.Key).ResetCounters(collidable.Body!.Value,selection);
                RequestActive(island);
                services.ActivationRequested?.Invoke(body);
            }
            WorldDispatch.Reverse(InactiveMoved,false,body,static (listener,b) => listener(b));
        }
        services.Flush?.Invoke();
        if (services.AtUnlock is { } handlers && OperationCount != 0)
        {
            if (pending.Count != 0) throw new NotSupportedException("Placement unlock cannot merge islands.");
            // Unlike B80139 this calls B5C3E0 while the parent still
            // owns its reference, resetting +F0 before the child runs.
            DrainRequests(handlers,static () => { },atUnlock:true);
        }
    }

    /// <summary>B6C550: slot +10 of the world's post-simulation listeners.
    /// Use null for removed slots during dispatch.</summary>
    public List<Action<T>?> InactiveMoved { get; } = [];

    private void ReserveRequest()
    {
        if (requests.Count == requests.Capacity) requests.Capacity = Math.Max(1,2*requests.Count);
        OperationCount++;
    }

    /// <summary>Queue AC7942 requests from a locked hard drive in order.
    /// Supply handles in body order. AC79CF sets quality immediately on
    /// the body. Apply the velocity writes before draining.</summary>
    public void QueueDrive(RagdollHardDrive drive, IReadOnlyList<T> bodies)
    {
        foreach (var op in drive.Operations)
        {
            var body = bodies[op.Body];
            if (op.MotionType is { } motion) QueueBody(RigidRequest<T>.Motion(body,motion));
            else
            {
                QueueKeyframeFilter(body);
            }
        }
    }

    /// <summary>AC7942 through AC81F5 for active, unconstrained bodies.
    /// Queue motion and filter operations, then apply velocity writes in
    /// bone order before any conversion. Untargeted slots keep their velocities.</summary>
    public void ApplyFreeDrive(RagdollHardDrive drive, IReadOnlyList<T> bodies, Func<T,RigidMotionState> state)
    {
        if (drive.Changes.Length != 0 || bodies.Any(b => Owner(b).Sleeping || !Owner(b).ActiveRequested ||
            Owner(b).Usage.Constraints != 0 || agents.Links(b).Count != 0 ||
            state(b).Settings.Type is not (MOTION_BOX_INERTIA or MOTION_KEYFRAMED)))
            throw new NotSupportedException("Expected awake, unlinked boxes or keyframed bodies without constraints.");
        QueueDrive(drive,bodies);
        foreach (var command in drive.Commands)
        {
            var record = state(bodies[command.Body]).Body;
            record.Motion = record.Motion with { Linear = command.Linear, Angular = command.Angular };
        }
    }

    /// <summary>104B173 after the last callback, including frames without
    /// integration. Supply the layer word resolved through body +18, not
    /// the moving collidable's own filter. The observer sees linear (false)
    /// and angular (true) setters in order, before their respective writes.</summary>
    public void FinishFreeFrame(Func<T,RigidMotionState> state, Func<T,uint?> filter,
        Action<T,bool>? clearing = null)
    {
        RequireFree();
        FinishKeyframes(state,filter,clearing);
    }

    private void FinishKeyframes(Func<T,RigidMotionState> state, Func<T,uint?> filter, Action<T,bool>? clearing)
    {
        foreach (var island in active)
        {
            if (!island.ActiveRequested)
                throw new NotSupportedException("Free keyframe clearing requires always-active islands.");
            foreach (var handle in island.Bodies)
            {
                var slot = state(handle);
                if (slot.Settings.Type != MOTION_KEYFRAMED) continue;
                var body = slot.Body;
                var final = body.Motion.FinishFrame(slot.Settings.Type,filter(handle),out bool linear,out bool angular);
                if (linear)
                {
                    clearing?.Invoke(handle,false);
                    body.Motion = body.Motion with { Linear = final.Linear };
                }
                if (angular)
                {
                    clearing?.Invoke(handle,true);
                    body.Motion = final;
                }
            }
        }
    }

    /// <summary>AC79CF writes the quality before B56FD0 queues operation 19.</summary>
    public void QueueKeyframeFilter(T body)
    {
        if (!owners.ContainsKey(body)) throw new ArgumentException("Expected a registered body.");
        agents.SetQuality(body,BodyQuality.KeyframedReporting);
        QueueBody(RigidRequest<T>.Filter(body));
    }

    /// <summary>Enqueue on the locked world. Repeated offers hold separate
    /// references and remain distinct through the drain.</summary>
    public void QueueBody(RigidRequest<T> request)
    {
        if (!owners.ContainsKey(request.Body) && (request.Kind != RigidRequestKind.Moved || !agents.IsFixed(request.Body)))
            throw new ArgumentException("Expected a registered body.");
        if (request.Kind is not (RigidRequestKind.Motion or RigidRequestKind.Filter or RigidRequestKind.Moved))
            throw new NotSupportedException("Expected operation 4, 19 or 23.");
        ReserveRequest();
        requests.Add(request);
        references[request.Body] = Retained(request.Body)+1;
    }

    private void Release(T body)
    {
        if (--references[body] == 0) references.Remove(body);
    }

    // B809D0 swaps the ordinary queue out before the separate operation-13
    // sort. New requests produced by a handler run after its release and
    // before the next sibling. Model B80139 with an explicit stack.
    private void DrainRequests(RigidServices<T>? services, Action merge, bool atUnlock = false)
    {
        int outerDepth = OperationDepth;
        if (outerDepth != 0 && !atUnlock) throw new InvalidOperationException("Queue requests from a handler instead of draining.");
        if (requests.Count != 0 && services == null)
            throw new InvalidOperationException("Supply handlers for pending body requests.");
        OperationCount = 0;
        if (Pending == 0) return;
        var saved = requests;
        requests = [];
        OperationDepth = outerDepth+1;
        try
        {
            merge();
            if (saved.Count == 0) return;
            Stack<(List<RigidRequest<T>> Batch,int Next)> parents = [];
            var batch = saved;
            int i = 0;
            while (true)
            {
                if (i == batch.Count)
                {
                    if (!parents.TryPop(out var parent)) break;
                    (batch,i) = parent;
                    OperationDepth--;
                    continue;
                }
                var request = batch[i++];
                services!.Visit?.Invoke(request);
                if (request.Kind != RigidRequestKind.Filter || services.InWorld(request.Body))
                    services.Dispatch(request);
                services.Releasing?.Invoke(request.Body);
                Release(request.Body);
                if (requests.Count == 0) continue;
                parents.Push((batch,i));
                batch = requests;
                requests = [];
                OperationDepth++;
                i = 0;
            }
        }
        finally
        {
            OperationDepth = outerDepth;
            if (outerDepth == 0 && pending.Count == 0) references.Clear();
            saved.Clear();
            requests = saved;
        }
    }
}
