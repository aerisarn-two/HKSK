using System.Numerics;
using HKFBX.Model;

namespace HKSK.Simulation;

public sealed record RigidDriveStep(RagdollDriveState State, BoneTransform Basis, BoneTransform[] Physics,
    float[] PoweredGains, float[] RigidGains, MotorUpdate Motors, HierarchyStep? Hierarchy, bool Reset, bool Blended);

/// <summary>AC6FB0 for an initialized, attached controller. Keep this
/// object across steps. Body order must match the physical skeleton.</summary>
public sealed class RagdollRigidDrive
{
    private readonly RagdollMapper forward;
    private readonly RagdollMotors motors;
    private readonly RagdollHierarchy hierarchy;
    public float Elapsed { get; private set; }
    public bool ResetPending { get; private set; } = true;
    private bool previous;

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
    /// in game units. Body origins, centers and velocities are in Havok units.</summary>
    public RigidDriveStep Step(RagdollPose pose, float characterScale, float delta,
        ReadOnlySpan<HierarchyBody> bodies, ReadOnlySpan<BoneTransform> cache = default)
    {
        int n = forward.TargetCount;
        var controls = pose.Controls ?? throw new ArgumentException("Missing drive controls.");
        if (!(delta > 0 && float.IsFinite(delta)) || bodies.Length != n || controls.BoneCount != n ||
            pose.Locals.Length != forward.SourceCount || !cache.IsEmpty && cache.Length != n)
            throw new ArgumentException("Expected a positive step, full animation and matching bodies.");
        var f = controls.Fractions;
        if (f.Rigid != 1 || f.Powered is not (0 or 1) || f.Keyframed != 0 || f.Targets != 0 ||
            motors.Constraints.Any(c => c is not { Attached: true }))
            throw new NotSupportedException("Expected unit rigid and optional powered tracks with attached joints.");
        var rigid = controls.Rigid!.ToArray();
        var powered = controls.Powered ?? new PoweredDrive?[n];
        var power = new float[n];
        var gains = new float[n];
        bool active = false;
        for (int i = 0; i < n; i++)
        {
            if (rigid[i] == null && powered[i] == null)
                throw new NotSupportedException("Uncovered bones require hard keyframing.");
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
        return new(new(f.Powered > 0, active, (byte)(active ? 1 : 0), false, false), basis, physics,
            power, gains, update, step, reset, blend);
    }
}
