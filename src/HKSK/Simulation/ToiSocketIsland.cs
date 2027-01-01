using System.Numerics;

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

    internal void Validate<T>(ToiPair pair, ToiWorkspace workspace, ToiResources resources) where T : class
    {
        if (Members.Count < 2 || !ReferenceEquals(Members[0].Handle,pair.First.Handle) ||
            !ReferenceEquals(Members[1].Handle,pair.Second.Handle) ||
            Members[0].EntityId != pair.First.EntityId || Members[1].EntityId != pair.Second.EntityId ||
            Members.Any(m => m.Handle is not T) ||
            Members.Select(m => m.Handle).Distinct(ReferenceEqualityComparer.Instance).Count() != Members.Count ||
            Members.Select(m => m.EntityId).Distinct().Count() != Members.Count)
            throw new ArgumentException("Expected distinct members starting with the ordered TOI endpoints.");
        int[] bytes = [4,4,4];
        foreach (var socket in sockets)
        {
            var c = socket.Edge;
            if ((uint)c.First >= Members.Count || (uint)c.Second >= Members.Count || c.First == c.Second ||
                c.Master != c.First && c.Master != c.Second || c.Priority is < 3 or > 5 ||
                !(c.AllowedPenetration > 0 && c.Factor >= 0 && socket.Factor >= 0) || socket.Limit < 0)
                throw new ArgumentException("Invalid TOI socket.");
            bytes[c.Priority-3] += 176;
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
            bytes[c.Priority-3] += contact.Count switch { 1 => 192, 2 => 304, _ => 352 };
        }
        // Require space for the entire supplied topology, not just the first wave.
        if (resources.MinimumPriority is < 3 or > 6 || resources.Sweeps < 1 || resources.Retries < 0 ||
            resources.Bodies < Members.Count || resources.Selected < Members.Count ||
            resources.Constraints < sockets.Count+(Contact == null ? 0 : 1) ||
            workspace.Axes-workspace.Accumulators < 128*(Members.Count+1)+16 ||
            workspace.First-workspace.Axes < 48*(Members.Count+1) ||
            workspace.Second-workspace.First < bytes[0] || workspace.Third-workspace.Second < bytes[1] ||
            workspace.Results-workspace.Third < bytes[2] ||
            workspace.End-workspace.Results < sockets.Count*12+4*(Contact?.Scratch ?? 0))
            throw new NotSupportedException("Socket islands require sufficient storage and positive sweep count.");
    }

    internal void Solve(ToiEndpoint[] endpoints, ToiSelection selected, PhysicsSubstep step, ToiStep timing,
        ToiResources resources, int microsteps, Action<int,SolverMotion,VelocityAccumulator> integrate, Action<int,FreeMotion> restore)
    {
        int count = endpoints.Length;
        if (endpoints.Any(e => e.Body.Type != 3 || e.Settings.Type != 3 || e.Body.Motion.Frame.Sweep == null))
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
        int[] batch = selected switch { ToiSelection.First => [0], ToiSelection.Second => [1], _ => [0,1] };
        for (int pass = 0; pass < resources.Sweeps; pass++)
        {
            while (true)
            {
                if (batch.Length == 0)
                {
                    if (frontier.Boundary == frontier.Order.Count) break;
                    batch = frontier.Expand(step.Duration,edges,k => blocks[k],
                        slots.Select(i => solver.States[i]).ToArray(),motions);
                    if (batch.Length == 0) break;
                }
                var wave = frontier.Gather(batch,[],edges,Sample,_ => { });
                Selected?.Invoke(batch);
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
        if (reports.Count != 0) Unresolved?.Invoke(reports);
        foreach (int j in affected)
            integrate(j,new(motions[j],accumulators[slots[j]]),Current(j));
        for (int j = 0; j < count; j++)
        {
            if (frontier.Flags[j] != 2) continue;
            var acc = Current(j);
            var sweep = motions[j].Frame.Sweep!.Value;
            restore(j,motions[j] with { Frame = new(sweep.EndFrame(),sweep), Linear = acc.Linear,
                Angular = MovementArbiter.Rotate(acc.Angular,Matrix4x4.Transpose(axes[j])) });
        }
    }
}
