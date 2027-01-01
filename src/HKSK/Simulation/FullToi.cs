using System.Numerics;
using static HKX2.MotionType;

namespace HKSK.Simulation;

/// <summary>11075D0 and B894B0. Offsets from the aligned allocation
/// base, including the supplied pointer's low four bits. The allocator
/// may return more bytes than requested; only the release uses that size.</summary>
public readonly record struct ToiWorkspace(int Accumulators, int Axes, int First, int Second,
    int Third, int Results, int End)
{
    public static ToiWorkspace Default(int requested, int offset = 0) =>
        Partition(requested,new(.3333f),offset);

    /// <summary>B894B0: each of the three resource +30 weights is
    /// applied independently, then rounded up with room for termination.</summary>
    public static ToiWorkspace Partition(int requested, Vector3 weights, int offset = 0)
    {
        if (requested is < 48 or > int.MaxValue/40 || (uint)offset > 15)
            throw new ArgumentOutOfRangeException(nameof(requested));
        int size = requested & ~15;
        int start = (offset+15)&~15;
        int axes = (start+size*10/65)&~15;
        int first = (axes+size*5/65)&~15;
        int Bytes(float weight)
        {
            if (!(weight >= 0 && weight <= 1)) throw new ArgumentOutOfRangeException(nameof(weights));
            return ((int)((size-48)*40*weight*(1f/65))+16)&~15;
        }
        int second = first+Bytes(weights.X);
        int third = second+Bytes(weights.Y);
        return new(start,axes,first,second,third,third+Bytes(weights.Z),offset+size);
    }

    internal bool Fits(int priority, int schema, int scratch) =>
        Results-Third >= (priority == 5 ? schema : 0)+4 &&
        Third-Second >= (priority == 4 ? schema : 0)+4 &&
        Second-First >= (priority == 3 ? schema : 0)+4 && End-Results >= scratch*4;
}

/// <summary>First six words of the TOI resource record at 110766D.
/// Sweeps excludes the incremental pass over newly added schemas.</summary>
public sealed record ToiResources(int MinimumPriority = 3, int Bodies = 1000, int Selected = 1000,
    int Constraints = 1000, int Sweeps = 3, int Retries = 4);

public enum ToiFailure { Storage, Constraints, Bodies, Selected, Critical }

/// <summary>10D7192. The remaining interval drives integration. The
/// solver coefficients still use the fixed delta and world solver +11C.</summary>
public readonly record struct ToiStep(ToiInterval Remaining, float Delta, float TimeScale)
{
    public float ScaledDelta => TimeScale*Delta;
    public float InverseDelta => 1/Delta;
    public float TauOverDamping => InverseDelta*.3571428656578064f;
    public float Damping => 1.4f;
    public float HalfTauOverDamping => InverseDelta*.1785714328289032f;
}

/// <summary>Motion and limits for a TOI endpoint.</summary>
public readonly record struct ToiEndpoint(ToiMotion Body, FreeMotionSettings Settings);

/// <summary>Optional synchronous diagnostic after one C1AB60 pass.</summary>
public delegate void ToiSolverPass(int pass, Vector3 center, ReadOnlySpan<JointRow> rows,
    SolverVelocities velocities, ReadOnlySpan<AngularImpulse> impulses);

/// <summary>Priority 5 uses the smaller collidable +88 and the
/// dispatcher level count at configuration +1C (classes 5 and 6).</summary>
public readonly record struct ToiCritical(float AllowedPenetration, float Levels)
{
    public float Factor => .6f/(Levels-1);
}

/// <summary>10D9310: -1 means no violation. The final reporting
/// visit follows the last unsuccessful check without another solve.</summary>
public delegate void ToiVelocityCheck(float duration, ToiCritical critical, ReadOnlySpan<float> speeds,
    int slot, bool reporting);

/// <summary>10D70C0. Supply primitive refit and post-solve broadphase
/// services. Both moving endpoints must belong to the same island.</summary>
public sealed class FullToi<T>(ToiQueue queue, Func<T,ToiEndpoint> read, Action<T,FreeMotion> write)
    where T : class
{
    public Action<ToiEvent,ContactImpact>? Breached { get; init; }
    public ToiSolverPass? AfterPass { get; init; }
    public ToiVelocityCheck? AfterCheck { get; init; }
    /// <summary>1107690 with the default continue decision. The slot
    /// identifies both the manifold point and its properties.</summary>
    public Action<RagdollPatch,int>? Unresolved { get; init; }
    public ToiResources Resources { get; init; } = new();
    /// <summary>Return true for resource decision 2 (10D94D0).
    /// Defaults to continuing with the available accumulator velocities.</summary>
    public Func<ToiFailure,bool>? FreezeOnFailure { get; init; }
    /// <summary>World solver +118. Its reciprocal at +11C scales
    /// the friction budget, independently of the four TOI passes.</summary>
    public int Microsteps { get; init; } = 1;
    /// <summary>10D8C84 for one moving endpoint against a fixed partner.
    /// Query the eligible links with class 7 at the sampled pose after damping.
    /// Return true if any solver constraint is attached; ResolveFree
    /// cannot continue in that case.</summary>
    public Func<T,ToiInterval,bool>? ImpactQuery { get; init; }
    public Action<T>? Invalidate { get; init; }
    /// <summary>Selected body retain (true) and release (false) around
    /// workspace release, membership filtering and recollision.</summary>
    public Action<T,bool>? ReferenceChanged { get; init; }
    public Action? Release { get; init; }
    /// <summary>10D7694 checks for a non-null world after Release.
    /// With no predicate, all selected bodies remain attached.</summary>
    public Func<T,bool>? InWorld { get; init; }

    /// <summary>Use inside AdvanceUntil. A failed bounds batch interrupts
    /// the drain after notifications, before immediate recollision.</summary>
    public bool ResolveFree(ToiResolution hit, ToiWorkspace workspace, Action<T,FreeMotion> refit,
        Func<IReadOnlyList<T>,bool> bounds, Action<IReadOnlyList<T>> recollide, out ToiImpact result) =>
        Resolve(hit,workspace,null,0,refit,bounds,recollide,out result);

    /// <summary>Dynamic island with method-1 ball sockets. Members
    /// start with the two ordered impact endpoints.</summary>
    public bool ResolveSockets(ToiResolution hit, ToiWorkspace workspace, ToiSocketIsland island,
        Action<T,FreeMotion> refit, Func<IReadOnlyList<T>,bool> bounds, Action<IReadOnlyList<T>> recollide,
        out ToiImpact result)
    {
        ArgumentNullException.ThrowIfNull(island);
        if (ImpactQuery != null || Microsteps < 1)
            throw new NotSupportedException("Socket islands require no impact agents and positive microsteps.");
        island.Validate<T>(hit.Contact.Pair,Resources);
        return Resolve(hit,workspace,null,0,refit,bounds,recollide,out result,sockets:island);
    }

    /// <summary>Class-3–6 capsule against fixed boxes. Pass the hit link's
    /// patch and the collision input +80 → +70 threshold. For several
    /// links supply the registry and query every link in ImpactQuery.
    /// Use the same priority and critical limits across all supports.</summary>
    public bool ResolveSupport(ToiResolution hit, ToiWorkspace workspace, RagdollPatch patch, float threshold,
        Action<T,FreeMotion> refit, Func<IReadOnlyList<T>,bool> bounds, Action<IReadOnlyList<T>> recollide,
        out ToiImpact result, ToiCritical? critical = null, RigidAgents<T>? supports = null)
    {
        if (ImpactQuery == null || patch is not { Body: 0, Partner: null, Priority: 3 or 4 or 5, Manager: not null } ||
            Microsteps < 1 || !(threshold >= 0 && float.IsFinite(threshold)))
            throw new NotSupportedException("Expected a fixed support with priority 3–5 and an impact query.");
        if (Resources.MinimumPriority is < 3 or > 6 || Resources.Bodies < 0 || Resources.Selected < 0 ||
            Resources.Constraints < 0 || Resources.Sweeps < 1 || Resources.Retries < 0 ||
            Resources.MinimumPriority > 3 && patch.AgentQuality == null)
            throw new NotSupportedException("Expected valid TOI resources and a dispatcher link for priority filtering.");
        if ((patch.Priority == 5) != critical.HasValue || critical is { } c &&
            !(c.AllowedPenetration > 0 && float.IsFinite(c.AllowedPenetration) && c.Levels > 1 && float.IsFinite(c.Levels)))
            throw new ArgumentException("Supply critical penetration and levels only for priority 5.");
        if (supports != null)
        {
            var pair = hit.Contact.Pair;
            if (pair.First.Handle is not T handle || supports.Continuous != queue || !supports.SupportsFixedSolve(handle) ||
                !supports.Links(handle).Any(e => e.Support == patch && ReferenceEquals(e.Second,pair.Second.Handle) &&
                    e.ManagerIdentity == pair.Manager) || supports.Links(handle).Any(e => e.Support!.Priority != patch.Priority ||
                    e.Route.Quality < CollisionClass.FullToi))
                throw new NotSupportedException("Expected live full-response supports sharing one priority.");
        }
        return Resolve(hit,workspace,patch,threshold,refit,bounds,recollide,out result,critical,supports:supports);
    }

    private bool Resolve(ToiResolution hit, ToiWorkspace workspace, RagdollPatch? patch, float threshold,
        Action<T,FreeMotion> refit, Func<IReadOnlyList<T>,bool> bounds, Action<IReadOnlyList<T>> recollide,
        out ToiImpact result, ToiCritical? critical = null, ToiSocketIsland? sockets = null,
        RigidAgents<T>? supports = null)
    {
        var e = hit.Contact;
        if (e.Pair.Simple || e.Pair.First.Handle is not T a || e.Pair.Second.Handle is not T b ||
            ReferenceEquals(a,b) || !(hit.Duration > 0 && hit.Delta > 0))
            throw new ArgumentException("Expected a full response with distinct endpoints and a positive interval.");
        var first = read(a);
        var second = read(b);
        if (sockets != null && (first.Body.Type != MOTION_BOX_INERTIA || second.Body.Type != MOTION_BOX_INERTIA))
            throw new NotSupportedException("Expected two dynamic socket endpoints.");
        if (ImpactQuery != null && (first.Body.Type != MOTION_BOX_INERTIA || second.Body.Type != MOTION_FIXED))
            throw new NotSupportedException("Impact queries require a type-3 body against a fixed partner.");
        int slots = first.Body.Type == MOTION_FIXED || second.Body.Type == MOTION_FIXED ? 2 : 3;
        if (workspace.Axes-workspace.Accumulators < 128*slots+16 || workspace.First-workspace.Axes < 48*slots)
            throw new NotSupportedException("Insufficient TOI accumulator storage.");
        // 10D7BBB/10D7C0A install the interpolated transforms *before*
        // B7DCF0 reads the inverse inertia bases.
        ToiMotion Sample(ToiEndpoint input)
        {
            var body = input.Body;
            if (input.Settings.Type != body.Type || body.Motion.Frame.Sweep is not { } sweep)
                throw new ArgumentException("Expected matching motion settings and physical sweep.");
            if (body.Type == MOTION_FIXED) return body;
            return body with { Motion = body.Motion with { Frame = new(sweep.SampleCollision(e.Time),sweep) } };
        }
        var left = Sample(first);
        var right = Sample(second);
        result = ContactImpact.SolveToi(e,hit.Rotation,left,right);
        var impact = result.Impact;
        var selected = result.Selected;
        left = left with { Motion = left.Motion with { Linear = impact.Linear, Angular = impact.Angular } };
        right = right with { Motion = right.Motion with { Linear = impact.Second.Linear, Angular = impact.Second.Angular } };
        if (impact.Breached)
        {
            if (left.Type != MOTION_FIXED) write(a,left.Motion);
            if (right.Type != MOTION_FIXED) write(b,right.Motion);
            Breached?.Invoke(e,impact);
        }

        PhysicsSubstep step = new(0,hit.Delta,e.Time,e.Time,hit.End);
        List<T> affected = new(2);
        bool freeze = false;
        void Finish(T handle, ToiMotion body, FreeMotionSettings settings, ToiSelection flag)
        {
            if (body.Type == MOTION_FIXED) return;
            var motion = body.Motion;
            var sweep = motion.Frame.Sweep!.Value;
            if (selected == ToiSelection.None)
            {
                write(handle,motion with { Frame = new(sweep.EndFrame(),sweep) });
                return;
            }
            // B89660 prepares both moving endpoints, including those
            // restored by 10D9820. Retain the saved core axes.
            var prepared = SolverMotion.Prepare(motion,settings,step,body.Inverse.W,0);
            var acc = prepared.Accumulator!.Value;
            if ((selected & flag) == 0)
            {
                write(handle,motion with { Frame = new(sweep.EndFrame(),sweep), Linear = acc.Linear,
                    Angular = MovementArbiter.Rotate(acc.Angular,Matrix4x4.Transpose(acc.WorldToCore)) });
                return;
            }
            if (ImpactQuery != null)
            {
                write(handle,prepared.Damped);
                // 10D966D compares the agent class, 10D8D9F the
                // constraint priority. A class-6 link can pass only the first.
                bool skip = (int?)patch?.AgentQuality < Resources.MinimumPriority;
                bool attached = !skip && ImpactQuery(handle,new(e.Time,e.Time));
                if (attached && patch == null)
                    throw new NotSupportedException("Impact query attached a constraint to the free body.");
                if (patch != null)
                {
                    // The impact query can replace the entire master list.
                    // Read it after discovery, independently of link order.
                    RagdollPatch[] masters = supports != null
                        ? supports.FixedMasters(handle).Select(link => link.Support!).ToArray()
                        : patch.Manager!.Points.Count != 0 ? [patch] : [];
                    if (!skip && attached != (masters.Length != 0))
                        throw new InvalidDataException("Inconsistent TOI support attachment.");
                    if (patch.Priority < Resources.MinimumPriority) masters = [];
                    int schema = 0, scratch = 0;
                    foreach (var master in masters)
                    {
                        var size = master.Manager!.MasterSize();
                        schema += size.Schema;
                        scratch += size.Scratch;
                    }
                    ToiFailure? failure = !workspace.Fits(patch.Priority,schema,scratch) ? ToiFailure.Storage :
                        masters.Length > Resources.Constraints ? ToiFailure.Constraints :
                        Resources.Bodies == 0 ? ToiFailure.Bodies :
                        Resources.Selected == 0 ? ToiFailure.Selected : null;
                    if (failure.HasValue)
                        freeze = FreezeOnFailure?.Invoke(failure.Value) == true;
                    else if (masters.Length != 0)
                        acc = SolveSupports(prepared,masters,threshold,new(new(e.Time,hit.End),hit.Delta,1f/Microsteps),critical,out freeze);
                }
            }
            Integrate(handle,prepared,settings,acc);
        }
        void Integrate(T handle, SolverMotion prepared, FreeMotionSettings settings, VelocityAccumulator acc)
        {
            var motion = prepared.Damped;
            var sweep = motion.Frame.Sweep!.Value;
            var cut = sweep.Shorten(e.Time,out float fraction);
            if (freeze)
            {
                // 10D94D0 retains the damped velocities, even when the
                // failed solver has newer velocities in its accumulators.
                var held = cut with { Start = cut.End, From = cut.To, BaseTime = e.Time, InverseDelta = hit.InverseDuration };
                write(handle,prepared.Damped with { Frame = new(cut.EndFrame(),held), Delta = motion.Delta*fraction });
                affected.Add(handle);
                return;
            }
            var input = prepared.Damped with { Frame = new(cut.EndFrame(),cut), Phase = 255 };
            // B8A530 clones final velocities into the sum lanes and
            // temporarily disables deactivation during B860F0.
            var solved = new SolverVelocities(acc.Linear,acc.Angular,acc.Linear,acc.Angular);
            var next = new SolverMotion(input,acc).WriteBack(settings,step,default,solved).Next;
            next = next with { Phase = motion.Phase };
            write(handle,next);
            refit(handle,next);
            affected.Add(handle);
        }
        if (sockets != null && selected != ToiSelection.None)
        {
            var endpoints = new ToiEndpoint[sockets.Members.Count];
            endpoints[0] = first with { Body = left };
            endpoints[1] = second with { Body = right };
            for (int j = 2; j < endpoints.Length; j++) endpoints[j] = read((T)sockets.Members[j].Handle);
            sockets.Solve(endpoints,selected,step,new(new(e.Time,hit.End),hit.Delta,1f/Microsteps),Resources,Microsteps,
                workspace,reason => freeze = FreezeOnFailure?.Invoke(reason) == true,
                (j,m,acc) => Integrate((T)sockets.Members[j].Handle,m,endpoints[j].Settings,acc),
                (j,m) => write((T)sockets.Members[j].Handle,m));
        }
        else
        {
            Finish(a,left,first.Settings,ToiSelection.First);
            Finish(b,right,second.Settings,ToiSelection.Second);
        }
        foreach (var handle in affected) Invalidate?.Invoke(handle);
        // Unlike the simple path the handled event goes first. A single
        // reverse scan covers the entire affected set.
        e.Pair.Listeners.RemoveToi(e);
        queue.CancelSelected(affected);
        // 10D8271/10D8337 clear the refit list, not the selection flags.
        if (freeze) affected.Clear();
        foreach (var handle in affected) ReferenceChanged?.Invoke(handle,true);
        try
        {
            Release?.Invoke();
            // 10D7690: remove by tail swap while scanning backwards.
            if (InWorld != null)
                for (int i = affected.Count-1; i >= 0; i--)
                {
                    var handle = affected[i];
                    if (InWorld(handle)) continue;
                    affected[i] = affected[^1];
                    affected.RemoveAt(affected.Count-1);
                    ReferenceChanged?.Invoke(handle,false);
                }
            if (affected.Count == 0) return true;
            if (!bounds(affected)) return false;
            recollide(affected);
            return true;
        }
        finally
        {
            foreach (var handle in affected) ReferenceChanged?.Invoke(handle,false);
        }
    }

    private VelocityAccumulator SolveSupports(SolverMotion prepared, RagdollPatch[] masters, float threshold,
        ToiStep timing, ToiCritical? critical, out bool freeze)
    {
        freeze = false;
        foreach (var patch in masters)
        {
            var manager = patch.Manager!;
            if (manager.Friction.Rolling.Coefficient != 0 ||
                manager.Points.Any(p => p.Geometry.Disabled || p.Geometry.ImpulseLimit != null))
                throw new NotSupportedException("Expected enabled, uncapped contacts without rolling friction.");
        }
        SolverMotion[] bodies = [prepared];
        var starts = new int[masters.Length];
        var stream = new List<JointRow>();
        for (int i = 0; i < masters.Length; i++)
        {
            starts[i] = stream.Count;
            stream.AddRange(masters[i].CompileToi(bodies,timing,Microsteps,threshold));
        }
        var rows = stream.ToArray();
        var acc = bodies[0].Accumulator!.Value;
        var solver = new SolverIsland(new(1,default,0,1,1),[VelocityAccumulator.Fixed,acc],[default,default]);
        var impulses = new AngularImpulse[rows.Length];
        // 10D807C solves the newly appended stream once. 10D8144
        // rewinds the stream without clearing old results.
        void Pass(int i)
        {
            solver.Microstep(rows,impulses,timing.Damping);
            AfterPass?.Invoke(i,acc.Center,rows,solver.States[1],impulses);
        }
        Pass(0);
        for (int i = 0; i < Resources.Sweeps; i++) Pass(i+1);
        if (critical is { } limits)
        {
            // 10D81E1 retries just the third stream, retaining scratch.
            // For a fixed partner the expansion list at 10D9270 is empty.
            bool failed = Check(limits,false);
            for (int i = 0; failed && i < Resources.Retries; i++)
            {
                Pass(Resources.Sweeps+1+i);
                failed = Check(limits,false);
            }
            if (failed)
            {
                Check(limits,true);
                freeze = FreezeOnFailure?.Invoke(ToiFailure.Critical) == true;
            }
        }
        return acc with { Linear = solver.States[1].Linear, Angular = solver.States[1].Angular };

        bool Check(ToiCritical limits, bool report)
        {
            Span<float> values = stackalloc float[256];
            List<(RagdollPatch Patch,int Slot)>? reports = report ? [] : null;
            for (int k = 0; k < masters.Length; k++)
            {
                var speeds = values[..masters[k].Points.Length];
                for (int i = 0; i < speeds.Length; i++)
                    speeds[i] = rows[starts[k]+i].Linear.ToiSpeed(solver.States[1],solver.States[0]);
                int slot = ToiFrontier.Violation(speeds,timing.Remaining.Duration,limits.Factor*limits.AllowedPenetration);
                AfterCheck?.Invoke(timing.Remaining.Duration,limits,speeds,slot,report);
                if (slot < 0) continue;
                if (reports == null) return true;
                reports.Add((masters[k],slot));
            }
            if (reports == null) return false;
            foreach (var failure in reports) Unresolved?.Invoke(failure.Patch,failure.Slot);
            return reports.Count != 0;
        }
    }
}
