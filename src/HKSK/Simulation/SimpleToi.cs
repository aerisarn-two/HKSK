using static HKX2.MotionType;

namespace HKSK.Simulation;

/// <summary>10D4310 simple continuous responses for quality-3 box
/// motions against fixed obstacles. Use one instance per world. Supply
/// the same body records and agent links as the collision pass.</summary>
public sealed class SimpleToi<T> where T : class
{
    private readonly RigidAgents<T> agents;
    private readonly Func<T,ToiMotion> read;
    private readonly Action<T,FreeMotion> write;
    private T?[] deferred;
    private int count;

    public ToiQueue Queue { get; }
    public int DeferredCapacity => deferred.Length;
    public Action<ToiEvent,ContactImpact>? Breached { get; init; }
    public Action<RigidAgent<T>>? Invalidated { get; init; }
    public Action<T,bool>? ReferenceChanged { get; init; }

    public SimpleToi(ToiQueue queue, RigidAgents<T> agents, Func<T,ToiMotion> read,
        Action<T,FreeMotion> write, int deferredCapacity = 8)
    {
        if (deferredCapacity < 8 || !int.IsPow2(deferredCapacity))
            throw new ArgumentOutOfRangeException(nameof(deferredCapacity));
        Queue = queue;
        this.agents = agents;
        this.read = read;
        this.write = write;
        deferred = new T?[deferredCapacity];
    }

    // AA6960 / AA6A60 use the unsigned UID as a pointer-sized key.
    // Rehashing scans the old slots forward without acquiring new references.
    private int Slot(uint uid)
    {
        int mask = deferred.Length-1;
        int i = unchecked((int)((uid >> 4)*0x9e3779b1u)) & mask;
        while (deferred[i] is { } body && agents.Collidable(body).EntityId != uid) i = (i+1)&mask;
        return i;
    }

    private void Retain(T body)
    {
        uint id = agents.Collidable(body).EntityId;
        int slot = Slot(id);
        if (deferred[slot] != null) return;
        ReferenceChanged?.Invoke(body,true);
        if (2*count >= deferred.Length)
        {
            var old = deferred;
            deferred = new T?[checked(old.Length*2)];
            foreach (var item in old)
                if (item != null) deferred[Slot(agents.Collidable(item).EntityId)] = item;
            slot = Slot(id);
        }
        deferred[slot] = body;
        count++;
    }

    /// <summary>Pass the times used by ToiQueue.Advance. The recheck
    /// callback supplies C05D80: true for immediate continuous agents
    /// (may enqueue new TOIs), false for the later discrete pass. Keep
    /// agent and listener lists stable throughout both passes.</summary>
    public void Advance(float horizon, float discrete, float delta, float rotation,
        Action<RigidAgent<T>,bool> recheck)
    {
        ArgumentNullException.ThrowIfNull(recheck);
        Queue.Advance(horizon,discrete,delta,rotation,hit => Resolve(hit,recheck));
        FinishDrain(recheck);
    }

    /// <summary>10D6810. Call from ContinuousPass.FinishDrain after
    /// resolving the horizon. Use Queue.ResponseInterval for C05D80.</summary>
    public void FinishDrain(Action<RigidAgent<T>,bool> recheck)
    {
        ArgumentNullException.ThrowIfNull(recheck);
        if (count == 0) return;

        // 10D6810 collects unique entries before processing any. Release
        // each body after reading its links, then clear the UID table.
        HashSet<RigidAgent<T>> seen = [];
        List<RigidAgent<T>> late = [];
        foreach (var body in deferred)
        {
            if (body == null) continue;
            bool frozen = read(body).Motion.Frame.Sweep!.Value.InverseDelta == 0;
            foreach (var link in agents.Links(body))
                if ((link.Route.Quality == CollisionClass.Discrete || link.Route.Quality == CollisionClass.SimpleToi && frozen) && seen.Add(link))
                    late.Add(link);
            ReferenceChanged?.Invoke(body,false);
        }
        Array.Clear(deferred);
        count = 0;
        foreach (var link in late) recheck(link,false);
    }

    /// <summary>10D6D90. Call from ContinuousPass.Resolve for a simple
    /// event. Immediate queries run here; deferred queries wait for FinishDrain.</summary>
    public void Resolve(ToiResolution hit, Action<RigidAgent<T>,bool> recheck)
    {
        ArgumentNullException.ThrowIfNull(recheck);
        var e = hit.Contact;
        if (!e.Pair.Simple || e.Pair.First.Handle is not T a || e.Pair.Second.Handle is not T b ||
            agents.Collidable(a).Quality != BodyQuality.DebrisSimpleToi || !agents.Collidable(b).Fixed ||
            agents.Collidable(b).Quality != BodyQuality.Fixed)
            throw new NotSupportedException("Expected a simple quality-3 impact against a fixed obstacle.");
        var left = read(a);
        var right = read(b);
        if (left.Type != MOTION_BOX_INERTIA || right.Type != MOTION_FIXED ||
            agents.Links(a).Any(l => l.Route.Slot is not (AgentSlot.Gsk or AgentSlot.BoxBox)))
            throw new NotSupportedException("Expected box motion, fixed motion and slot-10/12 links.");
        var impact = ContactImpact.SolveToi(e,hit.Rotation,left,right).Impact;
        var motion = left.Motion with { Linear = impact.Linear, Angular = impact.Angular };
        if (impact.Breached)
        {
            write(a,motion);
            Breached?.Invoke(e,impact);
        }

        // 10D6E53 tests body quality, not B6F414's selection.
        write(a,motion with { Frame = IslandMotion.Freeze(motion.Frame,e.Time) });
        foreach (var link in agents.Links(a))
        {
            if (link.Route.Command == AgentCommand.CallWithTime) link.SetSeparation(-1,default);
            Invalidated?.Invoke(link);
        }
        Queue.Cancel(a);
        e.Pair.Listeners.RemoveToi(e);
        foreach (var link in agents.Links(a))
        {
            if (link.Route.Quality >= CollisionClass.FullToi) recheck(link,true);
            else Retain(a);
        }
    }
}
