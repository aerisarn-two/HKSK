using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>Optional live inputs at BCF187. Use one listener across all
/// managers and a stable identity for each wrapper's bhkWorld.</summary>
public sealed record GraphPhysicsInput(RagdollStepListener<RagdollGraph> Listener, object World,
    RagdollBodies Bodies, bool HasCache);

/// <summary>Temporary tracks 0 and 2 at the ragdoll driver boundary.</summary>
public sealed record RagdollPose(BoneTransform World, BoneTransform[] Locals, bool Interpolated)
{
    public RagdollControls? Controls { get; init; }
}

public sealed record RagdollDriveFrame(RagdollDrivePlan Plan, RagdollPreStep Step, RagdollPose Pose)
{
    public MotorTargets? Targets { get; init; }
    public RigidDriveStep? Rigid { get; init; }
}

/// <summary>BCAB40 publishes after the physics step, independently of the
/// suppressed animation pass. Pose.Locals is the actual scene prefix.</summary>
public sealed record RagdollPublication(WorldPublication World, RagdollPose Pose);

/// <summary>Persistent wrapper identity and ragdoll driver state.</summary>
public sealed class RagdollGraph
{
    private readonly GraphCadence cadence;
    private Action<WorldPublication>? sink;
    private ModelMode? activeMode;
    public int Index { get; }
    public RagdollDriveState State { get; set; }
    public RagdollCapture? LastCapture { get; private set; }
    public RagdollRigidDrive? RigidController { get; private set; }

    internal RagdollGraph(int index, GraphCadence cadence) => (Index, this.cadence) = (index, cadence);

    internal void Register(GraphPhysicsInput input, Action<WorldPublication>? transformSink)
    {
        var (next, capture) = State.Prepare(input.Bodies, cadence.Character, input.HasCache);
        State = next;
        activeMode = null;
        if (capture != null) LastCapture = capture;
        sink = transformSink;
        input.Listener.Register(this, input.World);
    }

    /// <summary>BCA840 → AC6FB0, full-track route. The substep fraction
    /// interpolates the last two publication weights, not the clip times.</summary>
    public RagdollPose BeforePhysics(float fraction) => cadence.RagdollPose(fraction);

    /// <summary>BCA840 with initialized dynamic bodies. Supply motors and
    /// paired mappers for positive full steps with powered ragdoll joints.
    /// For rigid writers also supply body motions in skeleton order on
    /// every positive full step. Apply Rigid.ApplyVelocities before solving.
    /// Supply the driver mode before the first substep. Subsequent substeps
    /// use the mode selected by the preceding one.</summary>
    public RagdollDriveFrame Drive(float fraction, float delta, ModelMode mode, ModelMode fallback,
        RagdollMotors? motors = null, RagdollRecovery? recovery = null,
        ReadOnlySpan<HierarchyBody> bodies = default)
    {
        var plan = cadence.DrivePlan(fraction);
        var pose = cadence.RagdollPose(fraction, plan);
        MotorTargets? targets = null;
        RigidDriveStep? rigid = null;
        RagdollPreStep step;
        if (plan.Full && delta > 0 && (!bodies.IsEmpty || RigidController != null))
        {
            if (motors == null || recovery == null || bodies.IsEmpty)
                throw new ArgumentException("Expected rigid drive bodies, motors and paired mappers.");
            if (activeMode != null)
                throw new NotSupportedException("Multiple rigid substeps per registration are not verified.");
            var forward = recovery.Forward(motors);
            var controller = RigidController ?? new RagdollRigidDrive(forward, motors);
            if (!controller.Matches(forward, motors))
                throw new NotSupportedException("Live replacement of rigid driver bindings is not verified.");
            var animation = recovery.CompleteDrive(pose);
            rigid = controller.Step(pose with { Locals = animation }, cadence.Character.Scale.X, delta,
                bodies, LastCapture?.World);
            RigidController = controller;
            targets = new(animation, rigid.Physics, rigid.Motors);
            step = new(rigid.State, plan.Controls.WorldFromModel ?? fallback, 0, true, false,
                controller.ResetPending, null);
        }
        else if (plan.Full && delta > 0 && motors != null && recovery != null)
        {
            var f = plan.Controls.Fractions;
            if (f.Powered != 1 || f.Rigid != 0 || f.Keyframed != 0 || f.Targets != 0 ||
                plan.Controls.Powered!.Any(p => p == null) ||
                motors.Constraints.Any(c => c is not { Attached: true }))
                throw new NotSupportedException("Expected fully assigned powered controls and attached joints.");
            targets = recovery.Drive(pose, cadence.Character.Scale.X, motors);
            step = new(State with { Powered = true, Rigid = false, PreviousRigid = 0 },
                plan.Controls.WorldFromModel ?? fallback, 0, true, false, true, null);
        }
        else
        {
            step = plan.Advance(State, activeMode ?? mode, fallback, 0, delta, true, cadence.Character, []);
            if (step.ResetRigid) RigidController?.Suspend();
        }
        State = step.State;
        activeMode = step.Mode;
        return new(plan, step, pose) { Targets = targets, Rigid = rigid };
    }

    /// <summary>AC8B80 with enabled drive. Supply fresh body snapshots and
    /// one persistent recovery object per wrapper. The output is inserted
    /// into a private pose, never into either prediction buffer.</summary>
    public RagdollPublication PublishDriven(RagdollBodies bodies, RagdollRecovery recovery,
        out RagdollPose animation)
    {
        var mode = activeMode ?? throw new InvalidOperationException("Expected a pre-physics drive.");
        animation = cadence.RagdollPose(null);
        var f = animation.Controls?.Fractions ?? default;
        var state = State;
        var result = recovery.Insert(ref state, bodies with { ModelMode = mode.Mode }, cadence.Character,
            animation, new(f.Rigid, f.Powered), mode);
        LastCapture = recovery.Cache;
        State = state;
        return Publish(result.Pose);
    }

    /// <summary>BCAB40 with the driver disabled (+C6 clear) and the same
    /// world still attached. Call from the listener's After callback.
    /// Sends the transform even if the scene prefix is empty.</summary>
    public RagdollPublication PublishUndriven() => Publish(cadence.RagdollPose(null));

    private RagdollPublication Publish(RagdollPose pose)
    {
        var result = cadence.PublishPhysics(pose);
        sink?.Invoke(result.World);
        return result;
    }
}
