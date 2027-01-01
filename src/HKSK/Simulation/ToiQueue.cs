using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Stable body identity and unsigned entity +13C. Distinct
/// bodies may have equal IDs. Preserve the agent's endpoint order.</summary>
public readonly record struct ToiBody(object Handle, uint EntityId);

/// <summary>Continuous agent +8/+18/+20 and quality-class +14.
/// Only the first modifier atom participates in B7DC9F.</summary>
public sealed record ToiPair(ToiBody First, ToiBody Second, ContactListeners Listeners, bool Simple,
    ImpactAtom? Head = null)
{
    /// <summary>Stable manager identity at record +20. For manual offers
    /// use the originating agent's ManagerIdentity, not its endpoints.</summary>
    public object? Manager { get; init; }
}

/// <summary>One 10D5BE0 record. The queue copies the 60 bytes starting
/// at collision output +3050, including flags and the seven key words.
/// Normal.W is the signed distance.</summary>
public sealed class ToiEvent
{
    public ToiPair Pair { get; }
    public float Time { get; internal set; }
    public float Speed { get; set; }
    public Vector4 Position { get; set; }
    public Vector4 Normal { get; set; }
    public Memory<byte> Properties { get; }
    public byte Flags
    {
        get => Properties.Span[19];
        set => Properties.Span[19] = value;
    }

    internal ToiEvent(ToiPair pair, float time, float speed, Vector4 position, Vector4 normal, ReadOnlySpan<byte> properties)
    {
        Pair = pair;
        Time = time;
        Speed = speed;
        Position = position;
        Normal = normal;
        Properties = properties.ToArray();
    }
}

/// <summary>Shared B7DBE0 callback. Source 2 is the world, then 0 and
/// 1 are the bodies. Rotation is initialized from world +15C per offer.</summary>
public sealed class ToiResponse(ToiEvent contact, float rotation)
{
    public ToiEvent Contact { get; } = contact;
    public float Rotation { get; set; } = rotation;
    public int Source { get; internal set; }
}

/// <summary>10D6251 publishes the remaining interval to both world and
/// collision input. The response routine also gets the original delta.</summary>
public readonly record struct ToiResolution(ToiEvent Contact, float Rotation, float End, float Delta)
{
    public float Duration => End - Contact.Time;
    public float InverseDuration => Duration == 0 ? 0 : 1 / Duration;
}

/// <summary>10D5600 collision input, also rebuilt by B6DCB0 on retry.</summary>
public readonly record struct ToiInterval(float Start, float End)
{
    public float Duration => End-Start;
    public float InverseDuration => Duration == 0 ? 0 : 1/Duration;

    /// <summary>Visit all active bounds before obtaining fresh active
    /// slots for 10D5280. Each island supplies type 2 (+98), then type 1
    /// (+78) in sector order. Return false on a failed agent query.</summary>
    public bool Visit<TIsland,TAgent>(Func<IReadOnlyList<TIsland>> active, Func<ToiInterval,TIsland,bool> bounds,
        Action finishBounds, Func<TIsland,int,IReadOnlyList<TAgent>> track, Func<ToiInterval,TIsland,TAgent,bool> query)
    {
        var islands = active();
        bool success = true;
        for (int i = 0; i < islands.Count && success; i++)
            success = bounds(this,islands[i]);
        finishBounds();
        if (!success) return false;
        islands = active();
        for (int i = 0; i < islands.Count; i++)
        {
            var island = islands[i];
            for (int type = 2; type >= 1; type--)
                foreach (var agent in track(island,type))
                    if (!query(this,island,agent)) return false;
        }
        return true;
    }
}

/// <summary>Simulation +38. Integration means the solver budget was refused.</summary>
public enum ToiStatus { Ready = 0, Integration = 1, Collision = 2, Response = 3 }

/// <summary>Serial hkpContinuousSimulation +40. Supply collision
/// outputs and the accepted-event handler.</summary>
public sealed class ToiQueue
{
    private readonly List<ToiEvent> pending;
    public IReadOnlyList<ToiEvent> Pending => pending;
    public int Processed { get; private set; }
    public float Current { get; private set; }
    /// <summary>10D6251 publishes the last accepted impact interval to
    /// the shared collision input, also used by deferred rechecks.</summary>
    public ToiInterval? ResponseInterval { get; private set; }
    public ToiStatus Status { get; private set; }
    public bool Interrupted => Status != ToiStatus.Ready;

    // B6CE81 publishes the result only after B6E1B0 returns.
    internal void Integrated(bool success) => Status = success ? ToiStatus.Ready : ToiStatus.Integration;

    public ToiQueue(int capacity, float current)
    {
        if (!float.IsFinite(current)) throw new ArgumentOutOfRangeException(nameof(current));
        pending = new(capacity);
        Current = current;
    }

    public void Add(ToiPair pair, float time, float speed, Vector4 position, Vector4 normal, ReadOnlySpan<byte> properties)
    {
        if (!TryAdd(pair,time,speed,position,normal,properties))
            throw new InvalidOperationException("The continuous event array is full.");
    }

    /// <summary>10D5BE0 returns without growing or replacing any entry
    /// on overflow. False corresponds to warning F0323454.</summary>
    public bool TryAdd(ToiPair pair, float time, float speed, Vector4 position, Vector4 normal, ReadOnlySpan<byte> properties)
    {
        if (pending.Count == pending.Capacity) return false;
        if (!float.IsFinite(time) || !float.IsFinite(speed) || properties.Length != 60)
            throw new ArgumentException("Expected a finite TOI and speed and 60 property bytes.");
        pending.Add(new(pair,time,speed,position,normal,properties));
        return true;
    }

    /// <summary>10D4610, after all active agent tracks have shifted.</summary>
    public void Rebase(PhysicsRebase change)
    {
        Current += change.Offset;
        foreach (var e in pending) e.Time += change.Offset;
    }

    // 10D60B0: equality is considered only after a strictly earlier
    // candidate. A full tie keeps the first *current* array slot.
    private int Next(float horizon)
    {
        int best = -1;
        for (int i = 0; i < pending.Count; i++)
        {
            var e = pending[i];
            if (e.Time > horizon) continue;
            if (e.Time == horizon)
            {
                if (best < 0) continue;
                var previous = pending[best].Pair;
                int first = e.Pair.First.EntityId.CompareTo(previous.First.EntityId);
                if (first > 0 || first == 0 && e.Pair.Second.EntityId >= previous.Second.EntityId) continue;
            }
            best = i;
            horizon = e.Time;
        }
        return best;
    }

    private void Remove(int slot)
    {
        pending[slot] = pending[^1];
        pending.RemoveAt(pending.Count-1);
    }

    // Simulation slot +70 (10D46D0) during B7EFF0. The manager is
    // about to be destroyed: no call to B7DB50, even for duplicate TOIs.
    internal void DiscardManager(object manager)
    {
        for (int i = pending.Count-1; i >= 0; i--)
            if (ReferenceEquals(pending[i].Pair.Manager,manager)) Remove(i);
    }

    // 10D6EA0 scans backwards. The swapped tail has already been tested.
    internal void Cancel(object handle, object? other = null) =>
        CancelWhere(h => ReferenceEquals(h,handle) || ReferenceEquals(h,other));

    // 10D5F40 (one moved body) visits forward and tests the replacement
    // immediately. Removal listeners still see the current record.
    internal void CancelMoved(object handle)
    {
        for (int i = 0; i < pending.Count;)
        {
            var e = pending[i];
            if (ReferenceEquals(e.Pair.First.Handle,handle) || ReferenceEquals(e.Pair.Second.Handle,handle))
            {
                e.Pair.Listeners.RemoveToi(e);
                Remove(i);
            }
            else i++;
        }
    }

    private void CancelWhere(Func<object,bool> selected)
    {
        for (int i = pending.Count-1; i >= 0; i--)
        {
            var e = pending[i];
            if (!selected(e.Pair.First.Handle) && !selected(e.Pair.Second.Handle)) continue;
            e.Pair.Listeners.RemoveToi(e);
            Remove(i);
        }
    }

    // Full response tests all selected island slots in a single scan.
    internal void CancelSelected<T>(IReadOnlyList<T> selected) where T : class
    {
        if (selected.Count <= 2)
        {
            if (selected.Count != 0) Cancel(selected[0],selected.Count == 2 ? selected[1] : null);
            return;
        }
        var handles = new HashSet<object>(selected,ReferenceEqualityComparer.Instance);
        CancelWhere(handles.Contains);
    }

    /// <summary>10D59B0 after B6E8A0. Pass min(snapped marker, discrete)
    /// as horizon. Both rejected and accepted events leave by tail swap.
    /// The handler runs after removal, with Current at the event time.</summary>
    public void Advance(float horizon, float discrete, float delta, float rotation, Action<ToiResolution> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        AdvanceUntil(horizon,discrete,delta,rotation,hit => { resolve(hit); return true; });
    }

    /// <summary>Return false from resolve to signal +3271428 == 1.
    /// The interrupted response has already been counted and removed.
    /// Call Retry before resuming the horizon drain.</summary>
    public bool AdvanceUntil(float horizon, float discrete, float delta, float rotation, Func<ToiResolution,bool> resolve)
    {
        if (Interrupted) throw new InvalidOperationException("Retry the interrupted collision pass first.");
        if (!(Current <= horizon && horizon <= discrete && float.IsFinite(discrete) && delta > 0 && float.IsFinite(delta)))
            throw new ArgumentException("Expected ordered continuous times and a positive fixed delta.");
        ArgumentNullException.ThrowIfNull(resolve);
        ResponseInterval = null;
        int slot;
        while ((slot = Next(horizon)) >= 0)
        {
            var e = pending[slot];
            e.Flags |= 1;
            var response = new ToiResponse(e,rotation);
            e.Pair.Listeners.Confirm(response);
            Remove(slot);
            if (e.Pair.Head == ImpactAtom.Ignore || (e.Flags&8) != 0) continue;
            Current = e.Time;
            ResponseInterval = new(Current,discrete);
            bool success = resolve(new(e,response.Rotation,discrete,delta));
            Processed++;
            if (!success)
            {
                Status = ToiStatus.Response;
                return false;
            }
        }
        Current = horizon;
        return true;
    }

    /// <summary>B6DCB0 for status 3. Supply the world filter refresh
    /// and collision pass. Partial outputs from a failed retry remain
    /// pending until the next retry.</summary>
    public bool Retry(float discrete, Action refresh, Func<ToiInterval,bool> collide)
    {
        if (Status != ToiStatus.Response) throw new InvalidOperationException("No interrupted response.");
        if (!(Current <= discrete && float.IsFinite(discrete))) throw new ArgumentOutOfRangeException(nameof(discrete));
        ArgumentNullException.ThrowIfNull(collide);
        ResetCollision(refresh);
        if (!collide(new(Current,discrete))) return false;
        Status = ToiStatus.Ready;
        return true;
    }

    // B6CEE0 retries the collision interval after integration, not
    // [Current,Discrete]. Listeners still see status 2 on retry success.
    internal bool Collide(ToiInterval interval, Action refresh, Func<ToiInterval,bool> collide,
        Action<ToiInterval> publish)
    {
        if (Status == ToiStatus.Collision) ResetCollision(refresh);
        else if (Interrupted) throw new InvalidOperationException("Retry the interrupted response first.");
        if (!collide(interval))
        {
            Status = ToiStatus.Collision;
            return false;
        }
        publish(interval);
        Status = ToiStatus.Ready;
        return true;
    }

    private void ResetCollision(Action refresh)
    {
        refresh();
        // 10D5670 leaves the full count visible during every callback.
        for (int i = pending.Count-1; i >= 0; i--)
            pending[i].Pair.Listeners.RemoveToi(pending[i]);
        pending.Clear();
    }
}
