using System.Numerics;
using static HKX2.MotionType;

namespace HKSK.Simulation;

/// <summary>Atoms 3, 23 (disabled) and 5, method 1. Pivots are local to
/// each body. Factor is decoded; null denotes an uncapped impulse.</summary>
public readonly record struct ToiSocket(ToiConstraint Edge, Vector3 FirstPivot, Vector3 SecondPivot,
    float Factor, float? Limit);

/// <summary>Attached endpoint manifold in the last master slot.
/// Threshold is collision input +80 → +70 for fresh restitution.</summary>
public sealed record ToiMovingContact(ToiConstraint Edge, RagdollPatch Patch, float Threshold)
{
    internal int Count => Patch.Manager?.Points.Count ?? Patch.Points.Length;
    internal int Scratch => Count+(Count > 1 ? 4 : 3);
    internal int Schema => Count switch { 1 => 192, 2 => 304, 3 => 352, _ => throw new NotSupportedException() };
}

/// <summary>One island without additional agents. Supply dynamic members
/// in slot order and sockets in master storage order. The first two slots
/// are the ordered endpoints. Expansion can revisit candidates after a
/// full sweep, even if an earlier incremental pass did not select them.</summary>
public sealed class ToiSocketIsland(IReadOnlyList<ToiBody> members, IReadOnlyList<ToiSocket> sockets)
{
    public IReadOnlyList<ToiBody> Members { get; } = members;
    public ToiMovingContact? Contact { get; init; }
    public ToiStreamPass? AfterStream { get; init; }
    public Action<int,IReadOnlyList<LinearJacobian>>? Compiled { get; init; }
    public Action<IReadOnlyList<int>>? Selected { get; init; }
    public Action<IReadOnlyList<ToiViolation>>? Unresolved { get; init; }

    internal void Validate<T>(ToiPair pair, ToiResources resources) where T : class
    {
        if (Members.Count < 2 || !ReferenceEquals(Members[0].Handle,pair.First.Handle) ||
            !ReferenceEquals(Members[1].Handle,pair.Second.Handle) ||
            Members[0].EntityId != pair.First.EntityId || Members[1].EntityId != pair.Second.EntityId ||
            Members.Any(m => m.Handle is not T) ||
            Members.Select(m => m.Handle).Distinct(ReferenceEqualityComparer.Instance).Count() != Members.Count ||
            Members.Select(m => m.EntityId).Distinct().Count() != Members.Count)
            throw new ArgumentException("Expected distinct members starting with the ordered TOI endpoints.");
        foreach (var socket in sockets)
        {
            var c = socket.Edge;
            if ((uint)c.First >= Members.Count || (uint)c.Second >= Members.Count || c.First == c.Second ||
                c.Master != c.First && c.Master != c.Second || c.Priority is < 3 or > 5 ||
                !(c.AllowedPenetration > 0 && c.Factor >= 0 && socket.Factor >= 0) || socket.Limit < 0)
                throw new ArgumentException("Invalid TOI socket.");
        }
        if (Contact is { } contact)
        {
            var c = contact.Edge;
            var patch = contact.Patch;
            if (c.First != 0 || c.Second != 1 || c.Master is not (0 or 1) || c.Priority is < 3 or > 5 ||
                !(c.AllowedPenetration > 0 && c.Factor >= 0 && contact.Threshold >= 0 && float.IsFinite(contact.Threshold)) ||
                patch.Body != 0 || patch.Partner != 1 || patch.Priority != c.Priority || contact.Count is < 1 or > 3 ||
                (patch.Manager?.Friction ?? patch.Friction).Rolling.Coefficient != 0 ||
                (patch.Manager?.Points.Select(p => p.Geometry) ?? patch.Points).Any(p => p.Disabled || p.ImpulseLimit != null))
                throw new NotSupportedException("Expected 1–3 enabled, uncapped endpoint contacts without rolling friction.");
        }
        if (resources.MinimumPriority is < 3 or > 6 || resources.Sweeps < 0 || resources.Retries < 0 ||
            resources.Bodies < 0 || resources.Selected < 0 || resources.Constraints < 0)
            throw new NotSupportedException("Expected nonnegative TOI limits and a minimum priority of 3–6.");
    }

    internal void Solve(ToiEndpoint[] endpoints, ToiSelection selected, PhysicsSubstep step, ToiStep timing,
        ToiResources resources, int microsteps, ToiWorkspace workspace, Func<ToiFailure,bool> freeze,
        Action<int,SolverMotion,VelocityAccumulator> integrate, Action<int,FreeMotion> restore)
    {
        int count = endpoints.Length;
        if (endpoints.Any(e => e.Body.Type != MOTION_BOX_INERTIA ||
            e.Settings.Type != MOTION_BOX_INERTIA || e.Body.Motion.Frame.Sweep == null))
            throw new NotSupportedException("Expected dynamic socket members with physical sweeps.");
        var edges = sockets.Select(s => s.Edge).ToList();
        if (Contact != null) edges.Add(Contact.Edge);
        var frontier = new ToiFrontier(endpoints.Select(e => e.Body.Type).ToArray(),
            Members.Select(m => m.EntityId).ToArray(),[0,1],resources.MinimumPriority);
        var blocks = new LinearJacobian[edges.Count][];
        var motions = endpoints.Select(e => e.Body.Motion).ToArray();
        var axes = new Matrix4x4[count];
        var slots = new int[count];
        var accumulators = Enumerable.Repeat(VelocityAccumulator.Fixed,count+1).ToArray();
        var solver = new SolverIsland(new(1,default,0,1,1),accumulators,new SolverDamping[count+1]);
        var streams = new ToiStreams(solver) { AfterStream = AfterStream };
        List<int> affected = [];
        int last = 0;
        void Sample(int j)
        {
            var sweep = motions[j].Frame.Sweep!.Value;
            motions[j] = motions[j] with { Frame = new(sweep.SampleCollision(step.Start),sweep) };
        }
        void Prepare(int j)
        {
            var p = SolverMotion.Prepare(motions[j],endpoints[j].Settings,step,endpoints[j].Body.Inverse.W,0);
            var acc = p.Accumulator!.Value;
            slots[j] = ++last;
            motions[j] = p.Damped;
            axes[j] = acc.WorldToCore;
            accumulators[last] = acc;
            solver.States[last] = new(acc.Linear,acc.Angular,default,default);
        }
        VelocityAccumulator Current(int j)
        {
            var v = solver.States[slots[j]];
            return accumulators[slots[j]] with { Linear = v.Linear, Angular = v.Angular };
        }
        AngularConstraint Query(int a, int b) => new(Current(a),Current(b),motions[a].Frame.Current,motions[b].Frame.Current,
            timing.InverseDelta,timing.ScaledDelta,timing.TauOverDamping,timing.Damping,
            timing.Remaining.Duration,timing.Delta,0);
        void CompileContact(int k, ToiMovingContact contact)
        {
            var patch = contact.Patch;
            SolverMotion[] prepared = [new(motions[0],Current(0)),new(motions[1],Current(1))];
            var rows = patch.CompileToi(prepared,timing,microsteps,contact.Threshold);
            for (int j = 0; j < 2; j++)
            {
                motions[j] = prepared[j].Damped;
                var acc = prepared[j].Accumulator!.Value;
                solver.States[slots[j]] = new(acc.Linear,acc.Angular,default,default);
            }
            blocks[k] = rows.Take(patch.Points.Length).Select(r => r.Linear).ToArray();
            Compiled?.Invoke(k,blocks[k]);
            streams.Append(patch.Priority,rows,contact.Scratch);
        }
        void Compile(int k)
        {
            if (k == sockets.Count)
            {
                CompileContact(k,Contact!);
                return;
            }
            var socket = sockets[k];
            int a = socket.Edge.First, b = socket.Edge.Second;
            var rows = Query(a,b).LocalPivots(socket.FirstPivot,socket.SecondPivot).BallSocket(socket.Factor,socket.Limit);
            blocks[k] = rows;
            Compiled?.Invoke(k,rows);
            streams.Append(socket.Edge.Priority,rows.Select(r => new JointRow(slots[a],slots[b],r)).ToArray());
        }
        Prepare(0);
        Prepare(1);
        int[] initial = selected switch { ToiSelection.First => [0], ToiSelection.Second => [1], _ => [0,1] };
        var batch = initial;
        ToiFailure? failure = null;
        bool Accept(ToiWave wave)
        {
            Span<int> bytes = stackalloc int[3];
            bytes.Clear();
            int scratch = 0;
            foreach (int k in wave.Constraints)
            {
                bytes[edges[k].Priority-3] += k == sockets.Count ? Contact!.Schema : 176;
                scratch += k == sockets.Count ? Contact!.Scratch : 3;
            }
            failure = workspace.Axes-workspace.Accumulators < 128*(1+last+wave.Added.Length)+16 ||
                !streams.Fits(workspace,bytes,scratch) ? ToiFailure.Storage :
                frontier.Order.Count+wave.Constraints.Length > resources.Constraints ? ToiFailure.Constraints :
                last+wave.Added.Length > resources.Bodies ? ToiFailure.Bodies :
                affected.Count+batch.Length > resources.Selected ? ToiFailure.Selected : null;
            return !failure.HasValue;
        }
        void Hold()
        {
            // 10D94D0 appends all other entities in island order.
            for (int j = 0; j < count; j++)
                if (frontier.Flags[j] != ToiBodyState.Processed) affected.Add(j);
            foreach (int j in affected) integrate(j,new(motions[j],null),default);
        }
        for (int pass = 0; pass < resources.Sweeps; pass++)
        {
            while (true)
            {
                int boundary = frontier.Boundary;
                if (batch.Length == 0)
                {
                    if (frontier.Boundary == frontier.Order.Count) break;
                    batch = frontier.Expand(step.Duration,edges,k => blocks[k],
                        slots.Select(i => solver.States[i]).ToArray(),motions);
                    if (batch.Length == 0) break;
                }
                var wave = frontier.Gather(batch,[],edges,Sample,_ => { },Accept,boundary);
                Selected?.Invoke(batch);
                if (failure is { } reason)
                {
                    if (freeze(reason)) { Hold(); return; }
                    batch = [];
                    break;
                }
                affected.AddRange(batch);
                batch = [];
                foreach (int j in wave.Added) Prepare(j);
                foreach (int k in wave.Constraints) Compile(k);
                streams.Solve(true);
                if (wave.Constraints.Length == 0) break;
            }
            streams.Solve(false);
        }
        var reports = streams.FinishCritical(frontier,step.Duration,edges,k => blocks[k],slots,motions,axes,resources.Retries);
        if (reports.Count != 0)
        {
            Unresolved?.Invoke(reports);
            if (freeze(ToiFailure.Critical)) { Hold(); return; }
        }
        // 10D83AD falls back to the original manager selection if no
        // wave fit. Later rejections retain only earlier successful waves.
        if (affected.Count == 0) affected.AddRange(initial);
        foreach (int j in affected)
            integrate(j,new(motions[j],accumulators[slots[j]]),Current(j));
        for (int j = 0; j < count; j++)
        {
            var state = frontier.Flags[j];
            if (state is not (ToiBodyState.Sampled or ToiBodyState.Prepared or ToiBodyState.Selected) || affected.Contains(j)) continue;
            var sweep = motions[j].Frame.Sweep!.Value;
            var motion = motions[j];
            if (state != ToiBodyState.Selected) motion = motion with { Frame = new(sweep.EndFrame(),sweep) };
            if (state != ToiBodyState.Sampled)
            {
                var acc = Current(j);
                motion = motion with { Linear = acc.Linear,
                    Angular = MovementArbiter.Rotate(acc.Angular,Matrix4x4.Transpose(axes[j])) };
            }
            restore(j,motion);
        }
    }
}
