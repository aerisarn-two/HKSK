using System.Numerics;
using HKFBX.Model;

namespace HKSK.Simulation;

public sealed record RigidDriveStep(RagdollDriveState State, BoneTransform Basis, BoneTransform[] Physics,
    float[] PoweredGains, float[] RigidGains, MotorUpdate Motors, HierarchyStep? Hierarchy, bool Reset, bool Blended)
{
    public RagdollHardDrive? Hard { get; init; }

    /// <summary>Apply the two sets of velocity writes in driver order.
    /// Controller history is independent of the final hard overrides.</summary>
    public void ApplyVelocities(Span<HierarchyBody> bodies)
    {
        if (bodies.Length != Physics.Length) throw new ArgumentException("Expected one body per bone.");
        if (Hierarchy != null)
            foreach (var w in Hierarchy.Writes) Write(ref bodies[w.Body], w.Linear, w.Angular);
        if (Hard != null)
            foreach (var w in Hard.Commands) Write(ref bodies[w.Body], w.Linear, w.Angular);

        static void Write(ref HierarchyBody body, Vector3 linear, Vector3 angular) =>
            body = body with { Motion = body.Motion with { Linear = linear, Angular = angular } };
    }
}

/// <summary>AC6FB0 for an initialized, attached controller. Keep this
/// object across steps. Body order must match the physical skeleton.</summary>
public sealed class RagdollRigidDrive
{
    private readonly RagdollMapper forward;
    private readonly RagdollMotors motors;
    private readonly RagdollHierarchy hierarchy;
    public float Elapsed { get; private set; }
    public bool ResetPending { get; private set; } = true;
    public ReadOnlySpan<RigidMotion> History => hierarchy.History;
    private bool previous;

    internal bool Matches(RagdollMapper mapper, RagdollMotors joints) =>
        ReferenceEquals(forward, mapper) && ReferenceEquals(motors, joints);

    // AC7830 sets C5 without clearing C9. A passive AC8590 step
    // clears C9 too, so only that route restarts the blend clock.
    internal void Suspend(bool release)
    {
        ResetPending = true;
        if (!release) previous = false;
    }

    public RagdollRigidDrive(RagdollMapper forward, RagdollMotors motors)
    {
        int n = forward.TargetCount;
        if (!motors.BoneToBody.SequenceEqual(Enumerable.Range(0, n)) || motors.Constraints.Length != n-1)
            throw new ArgumentException("Expected one body per bone and a joint for each non-root body.");
        this.forward = forward;
        this.motors = motors;
        hierarchy = new(forward.TargetParents, motors.BoneToBody);
    }

    /// <summary>Positive steps after AC6F60. The optional world cache is
    /// in game units. Body origins, centers and velocities are in Havok units.
    /// Supply links and the quality mask for a locked world with keyframes.</summary>
    public RigidDriveStep Step(RagdollPose pose, float characterScale, float delta,
        ReadOnlySpan<HierarchyBody> bodies, ReadOnlySpan<BoneTransform> cache = default,
        RagdollLinks? links = null, ReadOnlySpan<bool> qualityMask = default)
    {
        int n = forward.TargetCount;
        var controls = pose.Controls ?? throw new ArgumentException("Missing drive controls.");
        if (!(delta > 0 && float.IsFinite(delta)) || bodies.Length != n || controls.BoneCount != n ||
            pose.Locals.Length != forward.SourceCount || !cache.IsEmpty && cache.Length != n)
            throw new ArgumentException("Expected a positive step, full animation and matching bodies.");
        var f = controls.Fractions;
        if (f.Rigid is < 0 or > 1 || f.Powered is < 0 or > 1 || !(f.Powered > 0 || f.Rigid > 0) ||
            f.Keyframed is < 0 or > 1 || f.Targets is < 0 or > 1 ||
            motors.Constraints.Any(c => c is not { Attached: true }))
            throw new NotSupportedException("Expected active normalized drive tracks and attached joints.");
        if (links != null && (!links.BoneToBody.SequenceEqual(motors.BoneToBody) ||
            links.MotionTypes.Length != n || links.Protected.Length != n || links.TranslationLocked.Length != n ||
            qualityMask.Length != n || links.MotionTypes.Any(t => t != HKX2.MotionType.MOTION_DYNAMIC) ||
            links.Constraints.Any(c => !c.Enabled || (uint)c.First >= n || (uint)c.Second >= n)))
            throw new NotSupportedException("Expected dynamic bodies in skeleton order and enabled constraints.");
        if (links == null && (controls.Targets is { Length: > 0 } || !qualityMask.IsEmpty))
            throw new ArgumentException("Expected locked world links for hard targets or quality flags.");
        var rigid = controls.Rigid?.ToArray() ?? new RigidDrive?[n];
        var powered = controls.Powered ?? new PoweredDrive?[n];
        var power = new float[n];
        var gains = new float[n];
        bool active = false;
        for (int i = 0; i < n; i++)
        {
            if (rigid[i] == null && powered[i] == null)
            {
                if (links == null) throw new NotSupportedException("Uncovered bones require hard keyframing.");
                continue;
            }
            // AC790B removes a shared rigid index but leaves BOTH gains zero.
            if (powered[i] != null)
            {
                if (rigid[i] == null) power[i] = 1;
                rigid[i] = null;
            }
            else
            {
                gains[i] = 1;
                active = true;
            }
        }
        float duration = controls.BlendDuration ?? 0;
        float elapsed = !previous ? 0 : Elapsed;
        if (cache.IsEmpty) elapsed = duration;
        bool blend = active && elapsed < duration;
        var physics = forward.DriveLocals(pose.Locals, characterScale, blend ? cache : default,
            pose.World, blend ? elapsed/duration : 0);
        var basis = pose.World with
        {
            Translation = pose.World.Translation * (1f / CharacterJump.ToGame), Scale = Vector3.One
        };
        bool reset = active && ResetPending;
        var step = active ? hierarchy.Step(delta, basis, physics, bodies, rigid, gains, reset) : null;
        if (active) Elapsed = elapsed + delta;
        ResetPending = !active;
        previous = active;
        var update = motors.Apply(powered, power);
        if (update.Active != 0) motors.Target(physics);
        var state = new RagdollDriveState(f.Powered > 0, active, (byte)(active ? 1 : 0), false, false);
        RagdollHardDrive? hard = null;
        if (links != null)
        {
            var sweeps = new SweptBody[n];
            for (int i = 0; i < n; i++)
            {
                var b = bodies[i];
                sweeps[i] = new(default, 0, b.Motion.Center, 0, default, b.Motion.Rotation, b.LocalCenter);
            }
            hard = RagdollHardDrive.Resolve(forward, controls, basis, physics, delta, sweeps,
                links.Protected, state, links, qualityMask);
        }
        return new(hard?.State ?? state, basis, physics, power, gains, update, step, reset, blend) { Hard = hard };
    }
}
