using System.Numerics;

namespace HKSK.Simulation;

/// <summary>11075D0 and B894B0. Offsets from the aligned allocation
/// base, including the supplied pointer's low four bits. The allocator
/// may return more bytes than requested; only the release uses that size.</summary>
public readonly record struct ToiWorkspace(int Accumulators, int Axes, int First, int Second,
    int Third, int Results, int End)
{
    public static ToiWorkspace Default(int requested, int offset = 0)
    {
        if (requested is < 48 or > int.MaxValue/40 || (uint)offset > 15)
            throw new ArgumentOutOfRangeException(nameof(requested));
        int size = requested & ~15;
        int start = (offset+15)&~15;
        int axes = (start+size*10/65)&~15;
        int first = (axes+size*5/65)&~15;
        int bytes = ((int)((size-48)*40*.3333f*(1f/65))+16)&~15;
        return new(start,axes,first,first+bytes,first+2*bytes,first+3*bytes,offset+size);
    }
}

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

/// <summary>10D70C0 for a pair without additional
/// narrowphase agents. Supply primitive refit and post-solve broadphase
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
    /// <summary>World solver +118. Its reciprocal at +11C scales
    /// the friction budget, independently of the four TOI passes.</summary>
    public int Microsteps { get; init; } = 1;
    /// <summary>10D8C84 for one moving endpoint against a fixed partner.
    /// Query the link with class 7 at the sampled pose after damping.
    /// Return true if a solver constraint was attached; ResolveFree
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

    /// <summary>Single class-3–6 capsule link to a fixed box. Pass the
    /// link's persistent patch and the collision input +80 → +70 threshold.
    /// ImpactQuery must update the manifold at the sampled pose.</summary>
    public bool ResolveSupport(ToiResolution hit, ToiWorkspace workspace, RagdollPatch patch, float threshold,
        Action<T,FreeMotion> refit, Func<IReadOnlyList<T>,bool> bounds, Action<IReadOnlyList<T>> recollide,
        out ToiImpact result, ToiCritical? critical = null)
    {
        if (ImpactQuery == null || patch is not { Body: 0, Partner: null, Priority: 3 or 4 or 5, Manager: not null } ||
            Microsteps < 1 || !(threshold >= 0 && float.IsFinite(threshold)))
            throw new NotSupportedException("Expected a fixed support with priority 3–5 and an impact query.");
        if ((patch.Priority == 5) != critical.HasValue || critical is { } c &&
            !(c.AllowedPenetration > 0 && float.IsFinite(c.AllowedPenetration) && c.Levels > 1 && float.IsFinite(c.Levels)))
            throw new ArgumentException("Supply critical penetration and levels only for priority 5.");
        return Resolve(hit,workspace,patch,threshold,refit,bounds,recollide,out result,critical);
    }

    private bool Resolve(ToiResolution hit, ToiWorkspace workspace, RagdollPatch? patch, float threshold,
        Action<T,FreeMotion> refit, Func<IReadOnlyList<T>,bool> bounds, Action<IReadOnlyList<T>> recollide,
        out ToiImpact result, ToiCritical? critical = null)
    {
        var e = hit.Contact;
        if (e.Pair.Simple || e.Pair.First.Handle is not T a || e.Pair.Second.Handle is not T b ||
            ReferenceEquals(a,b) || !(hit.Duration > 0 && hit.Delta > 0))
            throw new ArgumentException("Expected a full response with distinct endpoints and a positive interval.");
        var first = read(a);
        var second = read(b);
        if (ImpactQuery != null && (first.Body.Type != 3 || second.Body.Type != 5))
            throw new NotSupportedException("Impact queries require a type-3 body against a fixed partner.");
        int slots = first.Body.Type == 5 || second.Body.Type == 5 ? 2 : 3;
        if (workspace.Axes-workspace.Accumulators < 128*slots+16 || workspace.First-workspace.Axes < 48*slots)
            throw new NotSupportedException("Insufficient TOI accumulator storage.");
        // 10D7BBB/10D7C0A install the interpolated transforms *before*
        // B7DCF0 reads the inverse inertia bases.
        ToiMotion Sample(ToiEndpoint input)
        {
            var body = input.Body;
            if (input.Settings.Type != body.Type || body.Motion.Frame.Sweep is not { } sweep)
                throw new ArgumentException("Expected matching motion settings and physical sweep.");
            if (body.Type == 5) return body;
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
            if (left.Type != 5) write(a,left.Motion);
            if (right.Type != 5) write(b,right.Motion);
            Breached?.Invoke(e,impact);
        }

        PhysicsSubstep step = new(0,hit.Delta,e.Time,e.Time,hit.End);
        List<T> affected = new(2);
        void Finish(T handle, ToiMotion body, FreeMotionSettings settings, ToiSelection flag)
        {
            if (body.Type == 5) return;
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
                bool attached = ImpactQuery(handle,new(e.Time,e.Time));
                if (attached && patch == null)
                    throw new NotSupportedException("Impact query attached a constraint to the free body.");
                if (patch != null)
                {
                    if (attached != (patch.Manager!.Points.Count != 0))
                        throw new InvalidDataException("Inconsistent TOI support attachment.");
                    if (attached)
                        acc = SolveSupport(prepared,patch,threshold,workspace,new(new(e.Time,hit.End),hit.Delta,1f/Microsteps),critical);
                }
            }
            var cut = sweep.Shorten(e.Time);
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
        Finish(a,left,first.Settings,ToiSelection.First);
        Finish(b,right,second.Settings,ToiSelection.Second);
        foreach (var handle in affected) Invalidate?.Invoke(handle);
        // Unlike the simple path the handled event goes first. A single
        // reverse scan covers both endpoints, even if both were selected.
        e.Pair.Listeners.RemoveToi(e);
        if (affected.Count != 0) queue.Cancel(affected[0],affected.Count == 2 ? affected[1] : null);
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

    private VelocityAccumulator SolveSupport(SolverMotion prepared, RagdollPatch patch, float threshold,
        ToiWorkspace workspace, ToiStep timing, ToiCritical? critical)
    {
        var manager = patch.Manager!;
        var size = manager.MasterSize();
        int bytes = patch.Priority switch
        {
            3 => workspace.Second-workspace.First,
            4 => workspace.Third-workspace.Second,
            _ => workspace.Results-workspace.Third
        };
        if (size.Schema+4 > bytes || size.Scratch*4 > workspace.End-workspace.Results)
            throw new NotSupportedException("Insufficient TOI schema or result storage.");
        if (manager.Friction.Rolling.Coefficient != 0 ||
            manager.Points.Any(p => p.Geometry.Disabled || p.Geometry.ImpulseLimit != null))
            throw new NotSupportedException("Expected enabled, uncapped contacts without rolling friction.");
        // B8D310 uses fixed delta for restitution. C24634 instead
        // caps penetration recovery at the remaining duration.
        SolverMotion[] bodies = [prepared];
        patch.Prepare(bodies,timing.Delta,threshold,[],null,toi:true);
        var acc = bodies[0].Accumulator!.Value;
        var query = new AngularConstraint(acc,VelocityAccumulator.Fixed,prepared.Damped.Frame.Current,
            Matrix4x4.Identity,timing.InverseDelta,timing.ScaledDelta,timing.TauOverDamping,timing.Damping,
            timing.Remaining.Duration,timing.Delta,0);
        var rows = new JointRow[patch.Points.Length+1];
        var config = new JointSolver(1,Microsteps,0,0,timing.Damping,0,.5f,default,FrictionGain:.1785714328289032f);
        int count = patch.Compile(rows,query,config);
        // There is no C263A0 export. Persist the compiler's property
        // edits but leave the iteration impulses in local scratch.
        for (int i = 0; i < patch.History.Length; i++) manager.Points[i].History = patch.History[i];
        manager.Friction = patch.Friction;
        var solver = new SolverIsland(new(1,default,0,1,1),[VelocityAccumulator.Fixed,acc],[default,default]);
        var impulses = new AngularImpulse[count];
        // 10D807C solves the newly appended stream once. 10D8144
        // rewinds the stream three times without clearing old results.
        void Pass(int i)
        {
            solver.Microstep(rows.AsSpan(0,count),impulses,timing.Damping);
            AfterPass?.Invoke(i,acc.Center,rows.AsSpan(0,count),solver.States[1],impulses);
        }
        for (int i = 0; i < 4; i++) Pass(i);
        if (critical is { } limits)
        {
            // 10D81E1 retries just the third stream, retaining scratch.
            // For a fixed partner the expansion list at 10D9270 is empty.
            int slot = Check(limits,false);
            for (int i = 4; slot >= 0 && i < 8; i++)
            {
                Pass(i);
                slot = Check(limits,false);
            }
            if (slot >= 0)
            {
                slot = Check(limits,true);
                Unresolved?.Invoke(patch,slot);
            }
        }
        return acc with { Linear = solver.States[1].Linear, Angular = solver.States[1].Angular };

        int Check(ToiCritical limits, bool report)
        {
            Span<float> speeds = stackalloc float[patch.Points.Length];
            float worst = limits.Factor*limits.AllowedPenetration;
            int slot = -1;
            for (int i = 0; i < speeds.Length; i++)
            {
                speeds[i] = rows[i].Linear.ClosingSpeed(solver.States[1],solver.States[0]);
                float distance = Math.Abs(speeds[i])*timing.Remaining.Duration;
                if (distance > worst) (worst,slot) = (distance,i);
            }
            AfterCheck?.Invoke(timing.Remaining.Duration,limits,speeds,slot,report);
            return slot;
        }
    }
}
