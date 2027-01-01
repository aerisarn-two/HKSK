using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Stable body identity and unsigned entity +13C. Distinct
/// bodies may have equal IDs. Preserve the agent's endpoint order.</summary>
public readonly record struct ToiBody(object Handle, uint EntityId);

/// <summary>Continuous agent +8/+18/+20 and quality-class +14.
/// Only the first modifier atom participates in B7DC9F.</summary>
public sealed record ToiPair(ToiBody First, ToiBody Second, ContactListeners Listeners, bool Simple,
    ImpactAtom? Head = null);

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

/// <summary>Serial hkpContinuousSimulation +40. Supply actual collision
/// outputs and the accepted-event handler; no allocation or failure path.</summary>
public sealed class ToiQueue
{
    private readonly List<ToiEvent> pending;
    public IReadOnlyList<ToiEvent> Pending => pending;
    public int Processed { get; private set; }
    public float Current { get; private set; }

    public ToiQueue(int capacity, float current)
    {
        if (!float.IsFinite(current)) throw new ArgumentOutOfRangeException(nameof(current));
        pending = new(capacity);
        Current = current;
    }

    public void Add(ToiPair pair, float time, float speed, Vector4 position, Vector4 normal, ReadOnlySpan<byte> properties)
    {
        if (pending.Count == pending.Capacity)
            throw new NotSupportedException("The continuous event array is full.");
        if (!float.IsFinite(time) || !float.IsFinite(speed) || properties.Length != 60)
            throw new ArgumentException("Expected a finite TOI and speed and 60 property bytes.");
        pending.Add(new(pair,time,speed,position,normal,properties));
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

    // 10D6EA0 scans backwards. The swapped tail has already been tested.
    internal void Cancel(object handle)
    {
        for (int i = pending.Count-1; i >= 0; i--)
        {
            var e = pending[i];
            if (!ReferenceEquals(handle,e.Pair.First.Handle) && !ReferenceEquals(handle,e.Pair.Second.Handle)) continue;
            e.Pair.Listeners.RemoveToi(e);
            Remove(i);
        }
    }

    /// <summary>10D59B0 after B6E8A0. Pass min(snapped marker, discrete)
    /// as horizon. Both rejected and accepted events leave by tail swap.
    /// The handler runs after removal, with Current at the event time.</summary>
    public void Advance(float horizon, float discrete, float delta, float rotation, Action<ToiResolution> resolve)
    {
        if (!(Current <= horizon && horizon <= discrete && float.IsFinite(discrete) && delta > 0 && float.IsFinite(delta)))
            throw new ArgumentException("Expected ordered continuous times and a positive fixed delta.");
        ArgumentNullException.ThrowIfNull(resolve);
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
            resolve(new(e,response.Rotation,discrete,delta));
            Processed++;
        }
        Current = horizon;
    }
}
