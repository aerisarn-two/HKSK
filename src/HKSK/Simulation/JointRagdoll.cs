using System.Numerics;
using System.Runtime.InteropServices;
using static HKX2.MotionType;

namespace HKSK.Simulation;

/// <summary>Serial solver parameters for a single deactivation class.</summary>
public readonly record struct JointSolver(int Steps, int Microsteps, float Threshold, float LimitGain,
    float Damping, float ExportScale, float Tau, SolverDamping Class, float Scale = 1, float InverseScale = 1,
    float FrictionScale = 1, float FrictionGain = 0)
{
    /// <summary>World collision input +80 → +70. Required for fresh
    /// points with restitution above .3.</summary>
    public float? ImpactThreshold { get; init; }
}

/// <summary>One joint owned by the child body. Parent is a zero-based
/// body index. For a hinge supply only Twist; for a ragdoll supply all
/// three limits. MotorConstraint holds the two local rotation bases.</summary>
public readonly record struct JointSettings(int Parent, int Priority, Vector3 ChildPivot, Vector3 ParentPivot,
    float Friction, float SocketFactor, HingeLimit Twist, HingeLimit? Cone = null, HingeLimit? Plane = null,
    bool Stabilize = true, float? ImpulseLimit = null)
{
    /// <summary>Constraint +68 and parent entity +13C break ties when
    /// an ordinary contact is inserted at the joint's priority.</summary>
    public uint ConstraintId { get; init; }
    public uint ParentEntityId { get; init; }
    /// <summary>Master entry +24 through +28. Supply for island splitting.</summary>
    public (ushort Schema,ushort Results,ushort Scratch)? MasterSize { get; init; }
}

/// <summary>B889C0 for type 3 bodies, one parent joint per non-root
/// body, position motors, method-1 sockets and optional contact
/// patches. Supplied patches follow the joint; automatically discovered
/// patches use the native insertion keys. Use RigidIslands.AdvanceJoints
/// for bodies with deactivation enabled.
/// Share the same motors with RagdollGraph.Drive: toggles clear the
/// first runtime slots but keep the saved targets and cone offset.</summary>
public sealed class JointRagdoll : RagdollIsland
{
    private readonly JointSolver solver;
    private readonly JointSettings[] joints;
    private readonly int[] children;
    private readonly int[] parentJoint;
    private readonly JointRagdoll[]? rigs;
    private readonly MotorConstraint[] constraints;
    private readonly float[] inverseMass;
    private int[] entries = [];
    private int[] deferred = [];
    private readonly SolverMotion[] prepared;
    private readonly VelocityAccumulator[] accumulators;
    private readonly SolverDamping[] damping;
    private JointRow[] rows = [];
    private AngularImpulse[] scratch = [];
    private (int Joint, int Slot)[] slots = [];
    private RagdollPatch[] patches = [];
    private (int Body, RagdollPatch? Contact)[] masters = [];
    /// <summary>Body lists before priority deferral. Null contact denotes
    /// the parent joint. Read again after attachment or removal.</summary>
    public ReadOnlySpan<(int Body, RagdollPatch? Contact)> Masters => masters;
    public ReadOnlySpan<RagdollPatch> Patches => patches;
    internal bool Owns(RagdollPatch patch) => Array.IndexOf(patches,patch) >= 0;
    internal int[] JointChildren(int body) => children.Where(child => joints[parentJoint[child]].Parent == body).ToArray();
    internal int RigCount => rigs?.Length ?? 1;
    internal bool Drives(JointRagdoll rig) => rigs == null ? this == rig : rigs.Contains(rig);

    // The animation driver addresses the original rigs even after
    // operation 13. A pending activity change precedes the next solve.
    private (JointRagdoll Rig,int Body) Source(int body) => rigs == null ? (this,body) :
        body < rigs[0].motions.Length ? (rigs[0],body) : (rigs[1],body-rigs[0].motions.Length);
    internal IslandMotion Activity(int body)
    {
        var (rig,index) = Source(body);
        return new(rig.motions[index],settings[body].Radius);
    }
    internal void ResetCounters(int body, PhysicsSelection selection) =>
        motions[body] = IslandMotion.ResetCounters(motions[body],selection);
    internal void StoreActivity(int body, IslandMotion record)
    {
        motions[body] = record.Motion;
        bodies[body] = record.Motion.Body;
        if (rigs != null)
        {
            var (rig,index) = Source(body);
            rig.StoreActivity(index,record);
        }
    }
    internal ContactBody ContactBody(int index)
    {
        var m = motions[index];
        return new(m.Frame.Sweep!.Value.End, m.Linear, m.Angular, inverseMass[index], default);
    }
    public JointReports? Reports { get; init; }
    private readonly List<(int Body, int Point, ContactImpact Response)> impacts = [];
    /// <summary>Pre-solver impacts during the last positive step, in callback order.</summary>
    public IReadOnlyList<(int Body, int Point, ContactImpact Response)> Impacts => impacts;

    // B889C0 uses the same rows and writeback for a lone body with
    // contact masters. The managers own the history across conversions.
    internal JointRagdoll(MotionSlot body, JointSolver solver, RagdollPatch[] ordered)
        : base([body.Settings],[body.Motion],MOTION_BOX_INERTIA)
    {
        this.solver = solver;
        inverseMass = [body.InverseMass];
        joints = [];
        constraints = [];
        children = [];
        parentJoint = [-1];
        SetPatches(ordered);
        prepared = new SolverMotion[1];
        accumulators = [VelocityAccumulator.Fixed,default];
        damping = [solver.Class,solver.Class];
    }

    public JointRagdoll(ReadOnlySpan<FreeMotionSettings> settings, ReadOnlySpan<FreeMotion> initial,
        ReadOnlySpan<float> inverseMass, JointSolver solver, ReadOnlySpan<JointSettings> joints,
        RagdollMotors motors, ReadOnlySpan<RagdollPatch> patches = default) : base(settings, initial, MOTION_BOX_INERTIA)
    {
        int n = initial.Length;
        if (n < 2 || inverseMass.Length != n || joints.Length != n-1 ||
            motors.Constraints.Length != n-1 || !motors.BoneToBody.SequenceEqual(Enumerable.Range(0,n)))
            throw new ArgumentException("Expected a complete skeleton-order island with one root.");
        if (solver.Steps <= 0 || solver.Microsteps <= 0 || !(solver.Tau > 0))
            throw new ArgumentException("Expected positive iteration counts and correction.");
        this.solver = solver;
        this.joints = joints.ToArray();
        children = Enumerable.Range(1,n-1).ToArray();
        parentJoint = Enumerable.Range(-1,n).ToArray();
        this.inverseMass = inverseMass.ToArray();
        constraints = new MotorConstraint[n-1];
        for (int j = 0; j < joints.Length; j++)
        {
            var c = motors.Constraints[j] ?? throw new ArgumentException("Missing joint.");
            bool hinge = c.Motors.Length == 1;
            if (joints[j].Parent < 0 || joints[j].Parent > j ||
                joints[j].Cone.HasValue == hinge || joints[j].Plane.HasValue == hinge ||
                c.Runtime == null || c.Runtime.Length < (hinge ? 80 : 128) ||
                c.Motors.Any(m => m is { Type: not 1 }))
                throw new NotSupportedException("Expected parent-first joints with position motors and full runtime.");
            if (!hinge) c.Target ??= Matrix4x4.Identity; // B64F2E, before the first graph write
            constraints[j] = c;
        }
        var initialPatches = patches.ToArray();
        if (initialPatches.Any(p => p.Body >= n || p.ObstacleId.HasValue ||
                p.Partner is { } b && (b < 0 || b >= n || b == p.Body)) ||
            initialPatches.Distinct().Count() != patches.Length)
            throw new ArgumentException("Expected distinct patches on bodies in this island.");
        SetPatches(initialPatches);
        prepared = new SolverMotion[n];
        accumulators = new VelocityAccumulator[n+1];
        accumulators[0] = VelocityAccumulator.Fixed;
        damping = Enumerable.Repeat(solver.Class, n+1).ToArray();
    }

    // B5F030 appends bodies, not another joint between the two roots.
    // The graph drivers still address each rig from zero. Keep the motor
    // objects and runtime arrays shared with those drivers.
    internal static JointRagdoll Join(JointRagdoll a, JointRagdoll b)
    {
        if (a.rigs != null || b.rigs != null || a.solver != b.solver ||
            a.Reports != b.Reports || a.patches.Concat(b.patches).Any(p => !p.ObstacleId.HasValue || !p.Partner.HasValue))
            throw new NotSupportedException("Expected two independent skeletons with common solver settings and automatic dynamic contacts.");
        return new(a,b);
    }

    private JointRagdoll(JointRagdoll a, JointRagdoll b)
        : base([..a.settings,..b.settings],[..a.motions,..b.motions],MOTION_BOX_INERTIA)
    {
        rigs = [a,b];
        solver = a.solver;
        Reports = a.Reports;
        int offset = a.motions.Length;
        inverseMass = [..a.inverseMass,..b.inverseMass];
        constraints = [..a.constraints,..b.constraints];
        joints = [..a.joints,..b.joints.Select(j => j with { Parent = j.Parent+offset })];
        children = [..a.children,..b.children.Select(child => child+offset)];
        parentJoint = [..a.parentJoint,..b.parentJoint.Select(j => j < 0 ? -1 : j+a.joints.Length)];
        foreach (var patch in b.patches) patch.Rebase(offset);
        SetPatches([..a.patches,..b.patches]);
        a.SetPatches([]);
        b.SetPatches([]);
        prepared = new SolverMotion[motions.Length];
        accumulators = new VelocityAccumulator[motions.Length+1];
        accumulators[0] = VelocityAccumulator.Fixed;
        damping = Enumerable.Repeat(solver.Class,motions.Length+1).ToArray();
    }

    internal IReadOnlyList<IslandMaster<T>>[] SplitEntries<T>(T[] bodies) where T : class
    {
        var result = bodies.Select(_ => new List<IslandMaster<T>>()).ToArray();
        foreach (var (body,contact) in masters)
        {
            if (contact == null)
            {
                var joint = joints[parentJoint[body]];
                var size = joint.MasterSize ?? throw new InvalidOperationException("Supply master sizes before splitting.");
                result[body].Add(new(bodies[body],bodies[joint.Parent],size.Schema,size.Results,size.Scratch));
            }
            else if (contact is { Partner: int other, Manager: { } manager, ObstacleId: not null })
            {
                var size = manager.MasterSize();
                result[body].Add(new(bodies[body],bodies[other],size.Schema,size.Results,size.Scratch));
            }
            else throw new NotSupportedException("Expected automatic dynamic contacts during separation.");
        }
        return result;
    }

    // Drivers and joint runtimes still belong to the original rigs.
    // The new island slots follow component order, not creation order.
    internal JointRagdoll[] Separate(int[][] groups)
    {
        if (rigs == null || groups.Length != 2)
            throw new NotSupportedException("Expected two complete skeleton components.");
        int cut = rigs[0].motions.Length;
        foreach (var group in groups)
        {
            int start = group[0] == 0 ? 0 : cut;
            if (!group.SequenceEqual(Enumerable.Range(start,start == 0 ? cut : motions.Length-cut)))
                throw new NotSupportedException("Cannot separate individual skeleton bones.");
        }
        var second = patches.Where(p => p.Body >= cut).ToArray();
        rigs[0].SetPatches(patches.Where(p => p.Body < cut).ToArray());
        foreach (var patch in second) patch.Rebase(-cut);
        rigs[1].SetPatches(second);
        SetPatches([]);
        return groups[0][0] == 0 ? rigs : [rigs[1],rigs[0]];
    }

    private void SetPatches(RagdollPatch[] next)
    {
        patches = next;
        int n = joints.Length;
        int Body(int j) => j < n ? children[j] : patches[j-n].Body;
        int Rank(int j)
        {
            if (j < n) return 1;
            var p = patches[j-n];
            if (parentJoint[p.Body] < 0 || p.ObstacleId is not { } uid) return 2;
            var joint = joints[parentJoint[p.Body]];
            if (joint.Priority != p.Priority) return joint.Priority > p.Priority ? 0 : 2;
            return joint.ConstraintId == uint.MaxValue && uid < joint.ParentEntityId ? 0 : 2;
        }
        entries = Enumerable.Range(0,n+patches.Length).OrderBy(Body).ThenBy(Rank).ToArray();
        masters = entries.Select(j => (Body(j),j < n ? null : patches[j-n])).ToArray();
        deferred = entries.Where(j => Priority(j) >= 4).ToArray();
        EnsureStorage();
    }

    private void EnsureStorage()
    {
        int size = 12*joints.Length;
        foreach (var patch in patches) size += patch.PointCapacity+2;
        if (size <= rows.Length) return;
        rows = new JointRow[size];
        scratch = new AngularImpulse[size];
        slots = new (int, int)[size];
    }

    private int Priority(int j) => j < joints.Length ? joints[j].Priority : patches[j-joints.Length].Priority;

    // B82A45: the ordinary contact constraints on each body share
    // priority 1 and constraint UID ffffffff. Insert after equal entity
    // IDs. B82DEF shifts later entries down without reordering them.
    internal void AttachSupport(RagdollPatch patch)
    {
        if (patches.Any(p => p.Body == patch.Body && !p.ObstacleId.HasValue))
            throw new NotSupportedException("Cannot mix supplied and automatic supports on one body.");
        int i = 0;
        while (i < patches.Length && (patches[i].Body < patch.Body ||
               patches[i].Body == patch.Body && patches[i].ObstacleId <= patch.ObstacleId)) i++;
        SetPatches([..patches.AsSpan(0,i),patch,..patches.AsSpan(i)]);
    }

    internal void DetachSupport(RagdollPatch patch)
    {
        int i = Array.IndexOf(patches,patch);
        if (i < 0) throw new InvalidOperationException("Missing island support.");
        SetPatches([..patches.AsSpan(0,i),..patches.AsSpan(i+1)]);
    }

    private Span<AngularResult> Results(int j) => MemoryMarshal.Cast<byte, AngularResult>(
        constraints[j].Runtime.AsSpan(0, constraints[j].Motors.Length == 1 ? 64 : 96));

    private int Compile(int j, int start, float duration)
    {
        var c = constraints[j];
        var config = joints[j];
        if (!c.Attached || c.Friction == c.Enabled)
            throw new NotSupportedException("Expected attached joints with complementary motor and friction flags.");
        int a = children[j]+1, b = config.Parent+1;
        var parent = motions[b-1].Frame.Current;
        var joint = AngularConstraint.Create(accumulators[a], accumulators[b], motions[a-1].Frame.Current, parent,
            duration, solver.Steps, solver.Microsteps, solver.Tau, solver.Damping, solver.LimitGain)
            .LocalFrames(c.Frame with { Translation = config.ChildPivot },
                         c.SecondFrame with { Translation = config.ParentPivot });
        var runtime = c.Runtime!;
        var previous = Results(j);
        static AngularMotor? Position(RagdollMotor? m) => m == null ? null : AngularMotor.FromPosition(m);
        AngularJacobian?[] angular;
        if (c.Motors.Length == 1)
        {
            HingeState state = new(runtime[64] != 0, BitConverter.ToSingle(runtime, 68));
            angular = joint.LimitedHinge(c.Enabled, Position(c.Motors[0]), c.Hinge?.Angle ?? 0,
                config.Friction, config.Twist, previous, ref state);
            runtime[64] = state.Initialized ? (byte)1 : (byte)0;
            BitConverter.TryWriteBytes(runtime.AsSpan(68), state.LastTarget);
        }
        else
        {
            byte mask = (byte)(runtime[96] | runtime[97] << 1 | runtime[98] << 2);
            var saved = MemoryMarshal.Cast<byte, float>(runtime.AsSpan(100, 16));
            RagdollJointState state = new(mask, new Vector3(saved), saved[3]);
            angular = joint.RagdollJoint(parent, c.Target!.Value, c.Enabled,
                Array.ConvertAll(c.Motors, Position), config.Friction, config.Twist,
                config.Cone!.Value, config.Plane!.Value, config.Stabilize, previous, ref state);
            for (int k = 0; k < 3; k++) runtime[96+k] = (byte)((state.Initialized >> k) & 1);
            state.LastTargets.CopyTo(saved);
            saved[3] = state.ConeOffset;
        }
        for (int k = 0; k < angular.Length; k++)
            if (angular[k] is { } row)
            {
                rows[start] = new(a,b,row);
                slots[start++] = (j,k);
            }
        var linear = joint.BallSocket(config.SocketFactor, config.ImpulseLimit, out float square);
        if (Reports != null && square > Reports.MaximumErrorSquared) Reports.Queue(c);
        for (int k = 0; k < linear.Length; k++)
        {
            rows[start] = new(a,b,linear[k]);
            slots[start++] = (j,angular.Length+k);
        }
        return start;
    }

    public override void Advance(PhysicsSubstep step, Vector3 gravity)
    {
        if (step.Rebase != null || motions.Any(m => m.Phase != 255))
            throw new InvalidOperationException("Use AdvanceJoints with a persistent world selection.");
        Solve(step,gravity,default);
    }

    internal int Solve(PhysicsSubstep step, Vector3 gravity, PhysicsSelection selection)
    {
        if (rigs != null)
        {
            rigs[0].motions.CopyTo(motions,0);
            rigs[1].motions.CopyTo(motions,rigs[0].motions.Length);
        }
        // A persistent manager can grow without another attachment.
        EnsureStorage();
        for (int i = 0; i < motions.Length; i++)
        {
            prepared[i] = SolverMotion.Prepare(motions[i], settings[i], step, inverseMass[i], 0);
            accumulators[i+1] = prepared[i].Accumulator!.Value;
        }
        impacts.Clear();
        // B88E08 precedes the priority test for each entry, not for
        // the whole island. C23041 samples angular velocities at compile
        // time, so later impacts must not change earlier socket rows.
        int count = 0;
        foreach (int j in entries)
        {
            if (j >= joints.Length)
            {
                var patch = patches[j-joints.Length];
                patch.Prepare(prepared, step.Duration * (1f / solver.Steps),solver.ImpactThreshold,impacts,Reports);
                accumulators[patch.Body+1] = prepared[patch.Body].Accumulator!.Value;
                if (patch.Partner is { } partner)
                    accumulators[partner+1] = prepared[partner].Accumulator!.Value;
            }
            if (Priority(j) < 4) Emit(j);
        }
        foreach (int j in deferred) Emit(j);
        void Emit(int j)
        {
            if (j < joints.Length)
            {
                count = Compile(j, count, step.Duration);
                return;
            }
            var patch = patches[j-joints.Length];
            if (patch.Points.Length == 0) return;
            var secondFrame = patch.Partner is { } partner ? motions[partner].Frame.Current : Matrix4x4.Identity;
            var query = AngularConstraint.Create(accumulators[patch.Body+1], accumulators[patch.PartnerSlot],
                motions[patch.Body].Frame.Current, secondFrame, step.Duration,
                solver.Steps, solver.Microsteps, solver.Tau, solver.Damping, solver.LimitGain);
            int length = patch.Compile(rows.AsSpan(count), query, solver);
            slots[count] = (j,length);
            count += length;
        }
        var loop = new SolverIteration(solver.Steps, gravity * (step.Duration * (1f / solver.Steps)),
            solver.Threshold, solver.Scale, solver.InverseScale);
        var island = new SolverIsland(loop, accumulators, damping);
        var impulses = scratch.AsSpan(0,count);
        impulses.Clear();
        for (int i = 0; i < solver.Steps; i++)
        {
            for (int k = 0; k < solver.Microsteps; k++)
                island.Microstep(rows.AsSpan(0,count), impulses, solver.Damping);
            island.EndIteration();
        }
        List<ImpulseBreach>? breaches = null;
        for (int k = 0; k < count; k++)
        {
            var (j, slot) = slots[k];
            if (j >= joints.Length)
            {
                var patch = patches[j-joints.Length];
                patch.Export(rows.AsSpan(k,slot), impulses.Slice(k,slot),
                    island.States, step.Duration, solver, k == 0);
                if (Reports != null)
                    for (int p = 0; p < patch.Points.Length; p++)
                        if (rows[k+p].Linear.Breached(impulses[k+p].Total))
                            (breaches ??= []).Add(new(null,patch,p,false));
                k += slot-1;
                continue;
            }
            Results(j)[slot] = rows[k].Export(impulses[k], island.States, step.Duration, solver.Steps, solver.ExportScale);
            if (Reports != null && rows[k].Linear.Breached(impulses[k].Total))
            {
                breaches ??= [];
                if (breaches.Count == 0 || breaches[^1].Joint != constraints[j])
                    breaches.Add(new(constraints[j],null,-1,false));
            }
        }
        int minimum = int.MaxValue;
        for (int i = 0; i < motions.Length; i++)
        {
            var result = prepared[i].WriteBack(settings[i],step,selection,island.States[i+1]);
            motions[i] = result.Next;
            minimum = Math.Min(minimum,result.Inactive);
            bodies[i] = motions[i].Body;
        }
        if (rigs != null)
        {
            int offset = 0;
            foreach (var rig in rigs)
            {
                Array.Copy(motions,offset,rig.motions,0,rig.motions.Length);
                Array.Copy(bodies,offset,rig.bodies,0,rig.bodies.Length);
                offset += rig.motions.Length;
            }
        }
        if (breaches != null) Reports!.Breach(breaches);
        return minimum;
    }
}
