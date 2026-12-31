using System.Numerics;

namespace HKSK.Simulation;

public enum ControllerMode { Grounded, Jumping, InAir }
public enum SurfaceSupport { Unsupported, Sliding, Supported }

public readonly record struct SupportDecision(bool Supported, bool Jumping);

/// <summary>Results supplied by the orientation and contact queries at
/// 106581B and 1065824. Veto is the controller byte at +31C.</summary>
public readonly record struct ControllerContact(SurfaceSupport Surface, bool Potential, bool Veto,
    Vector3 Normal, float NormalThreshold, bool CanJump)
{
    public SupportDecision Resolve(bool jumping, Vector3 velocity)
    {
        if (!Enum.IsDefined(Surface) || !float.IsFinite(NormalThreshold) ||
            !float.IsFinite(Normal.LengthSquared()) || !float.IsFinite(velocity.LengthSquared()))
            throw new InvalidDataException("Invalid controller contact.");
        bool surface = Surface == SurfaceSupport.Supported && !Veto;
        if (!jumping) return new(surface || Potential, false);

        // 106587F always clears support on the jump-flag path, even
        // when this very check clears the jump flag too.
        if (velocity.Z <= 0 || !(surface || Potential)) return new(false, false);
        float speed = MathF.Sqrt(RagdollMapper.Dot(velocity, velocity));
        if (speed > 0 && surface && Potential && Normal.Z >= NormalThreshold &&
            RagdollMapper.Dot(Normal, velocity * (1 / speed)) <= .05f)
            return new(false, false);
        return new(false, true);
    }
}

public readonly record struct ControllerResult(ControllerState State, SupportDecision BeforeDispatch,
    bool Supported, bool Hit, bool JumpPendingAtIntegration, bool AllowJumpNoContact, Vector3 InitialVelocity);

/// <summary>One substep of 1064D20. Supply measured velocity on every
/// call. Pass cachedSupport only when ControllerPlan skips the query.</summary>
public readonly record struct ControllerState(ControllerMode Mode, JumpAirState Motion,
    bool Jumping = false, CharacterJump? Launch = null, Vector3? RecoveryPosition = null)
{
    public ControllerResult Step(ControllerContact contact, CharacterMovement movement, Vector3 position,
        Vector3 velocity, Vector3 worldGravity, float delta, CharacterJump? request = null,
        Func<Vector3, Vector3, float?>? cast = null, float gravityFactor = 1, float acrobatics = 0,
        Vector3 initialVelocity = default, float velocityTime = 0, bool? cachedSupport = null)
    {
        if (cachedSupport.HasValue && Mode != ControllerMode.Grounded)
            throw new NotSupportedException("Only a grounded controller can reuse support.");
        var decision = cachedSupport is bool cached ? new SupportDecision(cached, Jumping) :
            contact.Resolve(Jumping, velocity);
        if (Mode == ControllerMode.Grounded)
        {
            if (Launch.HasValue || Motion.FallTime != 0)
                throw new NotSupportedException("Expected an idle ground-state request and fall clock.");
            var input = new GroundInput(position, velocity, contact.Normal, decision.Supported, contact.CanJump,
                contact.NormalThreshold, Motion.FallStartZ, initialVelocity, velocityTime, RecoveryPosition);
            var ground = movement.StepGround(input, worldGravity, delta, request.HasValue, cast,
                gravityFactor: gravityFactor, acrobatics: acrobatics);
            var mode = ground.Transition switch
            {
                GroundTransition.Jumping => ControllerMode.Jumping,
                GroundTransition.Falling => ControllerMode.InAir,
                _ => ControllerMode.Grounded
            };
            // 106592E clears even a blocked request after the integration
            // callback. Only an accepted jump carries its height forward.
            var next = new ControllerState(mode, ground.Motion, decision.Jumping,
                mode == ControllerMode.Jumping ? request : null, ground.RecoveryPosition);
            return new(next, decision, decision.Supported, false, ground.Transition == GroundTransition.JumpPending,
                ground.AllowJumpNoContact, ground.InitialVelocity);
        }

        bool launch = Mode == ControllerMode.Jumping;
        if (Mode != ControllerMode.InAir && !launch || launch != Launch.HasValue ||
            launch && request.HasValue || RecoveryPosition.HasValue)
            throw new NotSupportedException("Unexpected launch, competing request or recovery anchor in air.");
        // 10C81AB clears support; Jumping immediately calls InAir.
        var air = launch ? Launch!.Value.LaunchFromGround(true, position.Z, velocity, worldGravity,
            gravityFactor, Motion.FallTime)!.Value : Motion with { Velocity = velocity };
        bool supported = !launch && decision.Supported;
        var result = air.Step(position, worldGravity, gravityFactor, delta, supported, request.HasValue,
            movement, acrobatics);
        var state = new ControllerState(result.Transition == JumpAirTransition.Airborne
            ? ControllerMode.InAir : ControllerMode.Grounded, result.State, launch || decision.Jumping,
            RecoveryPosition: result.RecoveryPosition);
        return new(state, decision, supported, result.Transition == JumpAirTransition.Supported,
            false, false, initialVelocity);
    }
}
