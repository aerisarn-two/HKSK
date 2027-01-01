using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Source 2 is the world, 0 the body, 1 its partner.
/// Only new points carry a separating velocity.</summary>
public readonly record struct ContactNotice(RagdollPatch Patch, int Point, int Source, bool Full, float? Speed)
{
    public bool IsToi { get; init; }
    public bool First => Point == 0;
    public bool Last => Point == Patch.Points.Length-1;
}

/// <summary>Serial observers. Share World across islands and the body
/// lists across patches that reference the same collidable.</summary>
public sealed class ContactObservers
{
    public List<Action<ContactNotice>?> World { get; init; } = [];
    public List<Action<ContactNotice>?> Body { get; init; } = [];
    public List<Action<ContactNotice>?> Partner { get; init; } = [];
    public List<Action<ContactNotice>?> Fixed { get => Partner; init => Partner = value; }

    internal void Dispatch(ContactNotice notice)
    {
        JointReports.Notify(World, notice);
        JointReports.Notify(Body, notice with { Source = 0 });
        JointReports.Notify(Partner, notice with { Source = 1 });
    }
}

/// <summary>One persistent contact manifold. Body and Partner are
/// zero-based skeleton indices in one island. Refresh world-space
/// Points after drive/placement and before every positive Advance. Keep
/// point identities stable. Callback processing can clear a pairing.</summary>
public sealed class RagdollPatch
{
    public int Body { get; private set; }
    private int? partner;
    /// <summary>Null selects the fixed accumulator.</summary>
    public int? Partner { get => partner; init => partner = value; }
    // B5F064 appends the absorbed rig. Existing dynamic pairs stay
    // together, including agents currently between two contacts.
    internal void Rebase(int offset)
    {
        Body += offset;
        partner += offset;
    }
    internal int PartnerSlot => (Partner ?? -1)+1;
    public int Priority { get; }
    internal CollisionClass? AgentQuality { get; init; }
    /// <summary>Second entity +13C when inserted by the discrete dispatcher.</summary>
    public uint? ObstacleId { get; internal init; }
    public ContactNormal[] Points { get; private set; }
    public ContactHistory[] History { get; private set; }
    public ContactManifold? Manager { get; }
    internal int PointCapacity => Manager == null ? Points.Length : Manager.IdCapacity;
    public FrictionHistory Friction { get; private set; }
    public ContactObservers? Observers { get; init; }
    /// <summary>Address of properties slot zero, needed only on a
    /// leading schema-19 breach. Refresh after atom relocation.</summary>
    public ulong? PropertiesAddress { get; set; }
    public bool RequestFullManifold { get; set; }
    private bool[] paired;
    /// <summary>True on the second slot of a coupled pair.</summary>
    public ReadOnlySpan<bool> Paired => paired.AsSpan(0,Points.Length);
    private byte?[] fresh;
    private bool pending;

    /// <summary>Dynamic support. Change the manager between steps.
    /// Points and History reflect the most recent positive solve.</summary>
    public RagdollPatch(int body, int priority, ContactManifold manager)
    {
        if (body < 0) throw new ArgumentOutOfRangeException(nameof(body));
        Manager = manager ?? throw new ArgumentNullException(nameof(manager));
        Body = body;
        Priority = priority;
        Points = [];
        History = [];
        paired = new bool[PointCapacity];
        fresh = new byte?[PointCapacity];
        Friction = manager.Friction;
    }

    public RagdollPatch(int body, int priority, ReadOnlySpan<ContactNormal> points,
        ReadOnlySpan<ContactHistory> history, FrictionHistory friction, ReadOnlySpan<bool> paired = default)
    {
        if (body < 0 || points.Length == 0 || history.Length != points.Length ||
            (!paired.IsEmpty && paired.Length != points.Length))
            throw new ArgumentException("Expected a body and matching contact slots.");
        for (int i = 0; i < paired.Length; i++)
            if (paired[i] && (i == 0 || paired[i-1]))
                throw new ArgumentException("A coupled point requires an unpaired predecessor.");
        Body = body;
        Priority = priority;
        Points = points.ToArray();
        History = history.ToArray();
        Friction = friction;
        fresh = new byte?[points.Length];
        this.paired = paired.IsEmpty ? new bool[points.Length] : paired.ToArray();
    }

    /// <summary>Set the new-point bit for the next positive solve.
    /// Restitution is the raw properties byte at +11.</summary>
    public void MarkNew(int point, byte restitution)
    {
        if (Manager != null) throw new InvalidOperationException("Add points through the contact manager.");
        fresh[point] = restitution;
        pending = true;
    }

    // B88E08 runs in body order even for deferred-priority constraints.
    internal void Prepare(SolverMotion[] prepared, float iterationDuration, float? threshold,
        List<(int Body, int Point, ContactImpact Response)> impacts, JointReports? reports, bool toi = false)
    {
        if (Manager is { } manager)
        {
            int count = manager.Points.Count;
            if (count > paired.Length)
            {
                paired = new bool[PointCapacity];
                fresh = new byte?[PointCapacity];
            }
            if (Points.Length != count)
            {
                Points = new ContactNormal[count];
                History = new ContactHistory[count];
            }
            Friction = manager.Friction;
            pending = manager.CallbackPending;
            for (int j = 0; j < count; j++)
            {
                var p = manager.Points[j];
                Points[j] = p.Geometry;
                History[j] = p.History;
                paired[j] = p.Paired;
                fresh[j] = p.Fresh ? p.Restitution : null;
            }
        }
        // B89EE3 visits every TOI contact atom, including fast points
        // when process delay suppressed both master request bits.
        if (!toi && !pending && !RequestFullManifold) return;
        ref var motion = ref prepared[Body];
        var body = motion.Damped;
        var accumulator = motion.Accumulator!.Value;
        var other = Partner is { } index ? prepared[index] : default;
        var partner = other.Accumulator ?? VelocityAccumulator.Fixed;
        for (int j = 0; j < Points.Length; j++)
        {
            if (!fresh[j].HasValue && !RequestFullManifold) continue;
            var point = Points[j];
            float? speed = fresh[j].HasValue
                ? SeparatingSpeed(point,body.Linear,body.Angular,accumulator.Center,
                    other.Damped.Linear,other.Damped.Angular,partner.Center) : null;
            Observers?.Dispatch(new(this, j, 2, RequestFullManifold, speed) { IsToi = toi });
            if (Manager?.Listeners is { } listeners)
            {
                var properties = Manager.Points[j];
                var edit = new ContactResponse(properties,j,RequestFullManifold,Points.Length,speed) { IsToi = toi };
                listeners.Respond(edit);
                point = Points[j] = properties.Geometry;
                History[j] = properties.History;
                speed = edit.Speed;
                if (properties.Fresh) fresh[j] = properties.Restitution;
            }
            // B8D53D and B8D85A test the preceding cap only on notified slots.
            if (j > 0 && Points[j-1].ImpulseLimit != null)
            {
                paired[j] = false;
                if (Manager != null) Manager.Points[j].Paired = false;
            }
            if (fresh[j] is not { } code) continue;
            History[j] = InitializePoint(accumulator,point,History[j],speed!.Value,iterationDuration,code,threshold,
                out var impact,partner:partner);
            if (impact is { } response)
            {
                impacts.Add((Body,j,response));
                body = body with { Linear = response.Linear, Angular = response.Angular };
                accumulator = accumulator with { Linear = response.Linear, Angular = response.CoreAngular };
                motion = new(body,accumulator);
                if (Partner is { } slot)
                {
                    var right = response.Second;
                    partner = partner with { Linear = right.Linear, Angular = right.CoreAngular };
                    other = new(other.Damped with { Linear = right.Linear, Angular = right.Angular },partner);
                    prepared[slot] = other;
                }
                if (response.Breached) reports?.Impact(this,j);
            }
            if (Manager != null) Manager.Points[j].Fresh = false;
            fresh[j] = null;
        }
        if (Manager != null) Manager.CallbackPending = false;
        pending = RequestFullManifold = false;
    }

    /// <summary>B53110 reads world velocities from the bodies and centers
    /// from the accumulators, before any impact modifiers.</summary>
    public static float SeparatingSpeed(ContactNormal point, Vector3 linear, Vector3 angular, Vector3 center,
        Vector3 otherLinear = default, Vector3 otherAngular = default, Vector3 otherCenter = default)
    {
        var first = linear + Cross(angular,point.Position-center);
        var second = otherLinear + Cross(otherAngular,point.Position-otherCenter);
        return Dot(first-second,point.Normal);
    }

    /// <summary>B8D310 for one fresh point, after separating velocity
    /// observers and before schema compilation. Apply any returned impact
    /// to the body and accumulator before processing the next point.
    /// Breach observers run immediately, independently of solver export.</summary>
    public static ContactHistory InitializePoint(VelocityAccumulator accumulator, ContactNormal point,
        ContactHistory previous, float speed, float iterationDuration, byte restitution, float? threshold,
        out ContactImpact? impact, List<Action<ContactImpact>?>? breaches = null, ImpactModifiers? modifiers = null,
        VelocityAccumulator? partner = null)
    {
        impact = null;
        if (point.Disabled || modifiers is { Ignored: true }) return default;
        if (restitution > 38)
        {
            if (threshold is not (>= 0 and < float.PositiveInfinity))
                throw new NotSupportedException("High restitution requires an impact threshold.");
            if (speed < -threshold)
            {
                var response = ContactImpact.SolvePair(accumulator,partner ?? VelocityAccumulator.Fixed,
                    point,speed,restitution,modifiers);
                impact = response;
                if (response.Breached && breaches != null) JointReports.Notify(breaches,response);
                // B8D668 clears impulse and offset, preserving the old error.
                return new(new(0,previous.Result.Error),0);
            }
        }
        return OrdinaryResponse(point,speed,accumulator.Inverse.W + (partner?.Inverse.W ?? 0),iterationDuration,restitution);
    }

    /// <summary>B8D671 before C243C0 updates the offset. The fixed
    /// partner contributes zero inverse mass and zero velocity. Use
    /// InitializePoint instead when the separate impact branch is possible.</summary>
    public static ContactHistory InitialResponse(ContactNormal point, float speed, float inverseMass,
        float iterationDuration, byte restitution, float? threshold = null)
    {
        if (point.Disabled) return default;
        if (restitution > 38 && !(threshold is >= 0 and < float.PositiveInfinity && speed >= -threshold))
            throw new NotSupportedException("Use InitializePoint with the impact threshold and accumulator.");
        return OrdinaryResponse(point,speed,inverseMass,iterationDuration,restitution);
    }

    private static ContactHistory OrdinaryResponse(ContactNormal point, float speed, float inverseMass,
        float iterationDuration, byte restitution)
    {
        if (point.Disabled) return default;
        float bounce = restitution * (1f/128);
        float impulse = (1f / (inverseMass + 1e-10f)) * -.2f * speed * (bounce + 1);
        float error = bounce * speed * iterationDuration * -1.3f;
        return new(new(impulse, error), bounce > 0 ? error + point.Distance : 0);
    }

    // B89EE3/B89F22. Restitution reads the fixed delta; recovery
    // reads the remaining interval. B8A530 does not export impulses.
    internal JointRow[] CompileToi(SolverMotion[] bodies, ToiStep timing, int microsteps, float threshold)
    {
        Prepare(bodies,timing.Delta,threshold,[],null,toi:true);
        var a = bodies[Body];
        var b = Partner is { } j ? bodies[j] : default;
        var query = new AngularConstraint(a.Accumulator!.Value,b.Accumulator ?? VelocityAccumulator.Fixed,
            a.Damped.Frame.Current,Partner == null ? Matrix4x4.Identity : b.Damped.Frame.Current,
            timing.InverseDelta,timing.ScaledDelta,timing.TauOverDamping,timing.Damping,
            timing.Remaining.Duration,timing.Delta,0);
        var config = new JointSolver(1,microsteps,0,0,timing.Damping,0,.5f,default,FrictionGain:.1785714328289032f);
        var rows = new JointRow[Points.Length+1];
        int count = Compile(rows,query,config);
        if (Manager != null)
        {
            for (int i = 0; i < History.Length; i++) Manager.Points[i].History = History[i];
            Manager.Friction = Friction;
        }
        if (count != rows.Length) Array.Resize(ref rows,count);
        return rows;
    }

    internal int Compile(Span<JointRow> rows, AngularConstraint query, JointSolver solver)
    {
        int a = Body+1, b = PartnerSlot;
        for (int j = 0; j < Points.Length; j++)
        {
            if (j+1 < Points.Length && paired[j+1])
            {
                var pair = query.Pair(Points[j], Points[j+1], ref History[j], ref History[j+1]);
                (rows[j], rows[j+1]) = pair.Rows(a,b);
                j++;
            }
            else rows[j] = new(a, b, query.Contact(Points[j], ref History[j]));
        }
        int count = Points.Length;
        var state = Friction;
        var block = query.Friction(Points, History, ref state, solver.FrictionGain, solver.Steps,
            solver.Microsteps, out var rolling);
        Friction = state;
        if (rolling != null) rows[count++] = new(a,b,rolling);
        if (block != null) rows[count++] = new(a,b,block);
        return count;
    }

    internal void Export(ReadOnlySpan<JointRow> rows, ReadOnlySpan<AngularImpulse> scratch,
        SolverVelocities[] states, float duration, JointSolver solver, bool firstInStream)
    {
        for (int j = 0; j < Points.Length; j++)
            History[j] = History[j] with
            {
                Result = rows[j].Export(scratch[j], states, duration, solver.Steps, solver.ExportScale,
                    firstInStream && j == 0, PropertiesAddress)
            };
        int next = Points.Length;
        if (next < rows.Length)
        {
            var a = states[Body+1];
            var b = states[PartnerSlot];
            if (rows[next].Rolling is { } rolling)
            {
                Friction = Friction with { Rolling = rolling.Export(Friction.Rolling, scratch[next], a,b,duration,solver.Steps) };
                next++;
            }
            Friction = rows[next].Friction!.Export(Friction, scratch[next], a,b,duration,solver.Steps,solver.FrictionScale);
        }
        if (Manager != null)
        {
            Manager.Friction = Friction;
            for (int j = 0; j < History.Length; j++) Manager.Points[j].History = History[j];
        }
    }
}
