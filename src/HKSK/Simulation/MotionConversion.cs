namespace HKSK.Simulation;

/// <summary>One moving body's current motion, including the inverse
/// inertia in Settings and the inverse mass in the fourth lane.</summary>
public readonly record struct MotionSlot(FreeMotion Motion, FreeMotionSettings Settings,
    float InverseMass, byte DeactivationClass);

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
    public (MotionSlot Slot, byte Quality)? Saved { get; private set; }

    // B61450. Only the motion state, velocities and phase cross both
    // ways. Restoring a saved box reuses its two deactivation references.
    internal byte Convert(byte target, byte quality, PhysicsSelection selection)
    {
        var m = Body.Motion;
        var settings = Settings;
        if (target == 4)
        {
            Saved = (Current,quality);
            settings = settings with { Type = 4, GravityFactor = 1, InverseInertia = default };
            inverseMass = 0;
            m = m with { Fast = default, Slow = default };
            quality = 1;
        }
        else if (Saved is { } saved)
        {
            settings = settings with { Type = 3, GravityFactor = saved.Slot.Settings.GravityFactor,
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

/// <summary>Services for B4D3F0 and B56FD0 on active bodies without
/// links. Refresh receives the two filter modes. A full query (mode 0)
/// must have no overlaps. Notifications observe the completed operation.</summary>
public sealed record MotionServices<T>(Func<T,RigidMotionState> State, Action<T,byte,byte> Refresh) where T : class
{
    public Action<T>? WorldChanged { get; init; }
    public Action<T>? BodyChanged { get; init; }
}

public sealed partial class RigidIslands<T>
{
    /// <summary>Unlocked execution, also usable as RigidServices.Dispatch.
    /// Requests 1 and 3 select dynamic box motion; 4 selects keyframing.</summary>
    public void ApplyMotion(RigidRequest<T> request, PhysicsSelection selection, MotionServices<T> services)
    {
        T body = request.Body;
        if (Owner(body).Sleeping || agents.Links(body).Count != 0)
            throw new NotSupportedException("Expected an active body without collision agents.");
        if (request.Kind == RigidRequestKind.Filter)
        {
            services.Refresh(body,request.First,request.Second);
            return;
        }
        var state = services.State(body);
        byte old = state.Settings.Type, target = request.First;
        if (request.Kind != RigidRequestKind.Motion || old is not (3 or 4) || target is not (1 or 3 or 4) ||
            request.Second != 1 || request.Third > 1 || old == 3 && state.Saved != null)
            throw new NotSupportedException("Expected a box/keyframe drive request.");
        if (target != old && (old != 4 || state.Saved != null))
        {
            references[body] = Retained(body)+1;
            try
            {
                agents.SetQuality(body,state.Convert(target,agents.Quality(body),selection));
                services.Refresh(body,request.Third,1);
            }
            finally { Release(body); }
        }
        // B4D43B follows even a no-op or a missing saved motion.
        services.WorldChanged?.Invoke(body);
        services.BodyChanged?.Invoke(body);
    }
}
