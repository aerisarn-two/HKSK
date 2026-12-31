using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Input to 1064D20 in game units and radians, after actor policy.
/// Ordinary simulated ground, jump and air modes. This is not a raw
/// AnimationData sample.</summary>
public readonly record struct ControllerFrame(float Delta, Vector3 Displacement, float Yaw,
    bool TryStep = false, bool QuickSim = false, bool ChaseBip = false,
    bool ForceSupport = false, bool FixedBodyStep = false)
{
    /// <summary>+1C, read from the actor's process for nonzero displacement.</summary>
    public float MovementSpeed { get; init; }
    public bool FollowRagdoll { get; init; }

    public ControllerPlan Plan()
    {
        ControllerYaw modifier = default;
        return Plan(ref modifier);
    }

    public ControllerPlan Plan(ref ControllerYaw modifier, Vector3 initialVelocity = default)
    {
        if (!float.IsFinite(Delta) || Delta < 0 || !float.IsFinite(Displacement.LengthSquared()) ||
            !float.IsFinite(Yaw) || !float.IsFinite(initialVelocity.LengthSquared()))
            throw new InvalidDataException("Invalid controller frame.");
        if (Delta <= .0001f) return new(0, Delta, Displacement, 0, default, default, false, false, false);

        static float MaxAbs(Vector3 v) => Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z)));
        // 10652CB can set moving without taking the command's yaw/push reset.
        bool commanded = MaxAbs(Displacement) > .05f;
        bool still = !commanded && MaxAbs(initialVelocity) <= .001f;
        if (commanded) modifier = default;
        // 10653B7 caps the count at two. TryStep bypasses the small-motion
        // shortcut, not the separate near-zero test at 10653DF.
        bool quick = QuickSim || !TryStep && RagdollMapper.Dot(Displacement, Displacement) < 10;
        bool split = !FixedBodyStep && !still && !quick && Delta * 20 >= 1;
        float delta = split ? Delta * .5f : Delta;
        var move = split ? Displacement * .5f : Displacement;
        float dt = FixedBodyStep ? .016f : delta;
        var mod = (ChaseBip ? move : move with { Z = 0 }) * (1 / dt) * CharacterJump.ToHavok;
        // AA46D0 rotates the controller's -Y forward vector by negative yaw.
        (float yaw, modifier) = modifier.Apply(Yaw, delta);
        var rotation = ControllerRotation.Yaw(yaw);
        var forward = RagdollMapper.Rotate(-Vector3.UnitY, rotation);
        return new(split ? 2 : 1, delta, move, dt, forward, mod, still, ForceSupport, FixedBodyStep)
            { AdjustedYaw = yaw, Rotation = rotation, Commanded = commanded };
    }
}

/// <summary>FrameDelta and Displacement are the updated input fields.
/// StepDelta is the controller clock, which can differ on the fixed path.</summary>
public readonly record struct ControllerPlan(int Count, float FrameDelta, Vector3 Displacement,
    float StepDelta, Vector3 Forward, Vector3 VelocityMod, bool Still, bool ForceSupport, bool FixedBodyStep)
{
    public float AdjustedYaw { get; init; }
    public Quaternion Rotation { get; init; }
    public bool Commanded { get; init; }

    public bool RefreshSupport(ControllerMode mode, Vector3 velocity, Vector3 previousNormal)
    {
        if (Count == 0) return false;
        if (ForceSupport || mode != ControllerMode.Grounded || Displacement != Vector3.Zero) return true;
        // 10657B0 reduces a masked vector; equal and opposite XY cancel.
        if (FixedBodyStep && velocity.X + velocity.Y != 0) return true;
        var a = Vector3.Abs(previousNormal);
        return Math.Max(a.X, Math.Max(a.Y, a.Z)) <= .001f;
    }

    public Vector3 InputVelocity(ControllerMode mode, Vector3 measured) =>
        Still && mode != ControllerMode.InAir ? measured with { Z = 0 } : measured;
}
