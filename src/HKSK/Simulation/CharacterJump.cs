using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Actor resolved at 6D3890 relative to the requesting controller.</summary>
public enum JumpActionTarget { SelfNpc, SelfPlayer, OtherMount }

public enum JumpAirTransition { Airborne, Supported, Recovered }

/// <summary>At either ground transition FallTime is reset. RecoveryPosition
/// is the controller's saved anchor, not an integrated displacement.</summary>
public readonly record struct JumpAirResult(JumpAirState State, JumpAirTransition Transition,
    Vector3? RecoveryPosition = null);

/// <summary>Velocity in Havok units/second and the running peak Z in game units.</summary>
public readonly record struct JumpAirState(Vector3 Velocity, float FallStartZ, float FallTime)
{
    /// <summary>1064A70 in game units. Zero peak is a sentinel.</summary>
    public float FallDistance(float positionZ) =>
        FallStartZ == 0 ? 0 : MathF.Max(0, FallStartZ - positionZ * CharacterJump.ToGame);

    /// <summary>Zero-acrobatics continuation, including on the launch step.
    /// Use Step to handle a transition back to ground.</summary>
    public JumpAirState StepWithoutSupport(float positionZ, Vector3 worldGravity, float gravityFactor,
        float delta, float fallingGravityMult = 1.35f)
    {
        var result = Step(new(0, 0, positionZ), worldGravity, gravityFactor, delta, false,
            fallingGravityMult: fallingGravityMult);
        return result.Transition == JumpAirTransition.Airborne ? result.State :
            throw new InvalidOperationException("Controller recovered to ground. Use Step to retain the anchor.");
    }

    /// <summary>10C7CC0 with measured controller position and support flag.
    /// The only optional pending request here is a second jump.</summary>
    public JumpAirResult Step(Vector3 position, Vector3 worldGravity, float gravityFactor, float delta,
        bool supported, bool pendingJump = false, CharacterMovement movement = default,
        float acrobatics = 0, float jumpMoveBase = 0, float jumpMoveMult = .3f, float fallingGravityMult = 1.35f)
    {
        if (!float.IsFinite(FallTime) || FallTime < 0 || !float.IsFinite(FallStartZ) ||
            !float.IsFinite(Velocity.LengthSquared()) || !float.IsFinite(position.LengthSquared()))
            throw new InvalidDataException("Invalid in-air state.");
        if (!float.IsFinite(delta) || delta < 0) throw new ArgumentOutOfRangeException(nameof(delta));
        if (!float.IsFinite(acrobatics)) throw new ArgumentOutOfRangeException(nameof(acrobatics));
        if (supported) return new(this with { FallTime = 0 }, JumpAirTransition.Supported);
        if (!pendingJump && FallTime > 1 && FallDistance(position.Z) < .1f)
            return new(this with { FallTime = 0 }, JumpAirTransition.Recovered, position);
        float z = position.Z * CharacterJump.ToGame;
        // 10C7D7B drops a second jump request. 10C7EE3 compares position
        // against the old peak, not vertical velocity or the previous sample.
        float factor = z > FallStartZ ? gravityFactor : fallingGravityMult * gravityFactor;
        var velocity = movement.SteerAir(Velocity, acrobatics, jumpMoveBase, jumpMoveMult) + worldGravity * factor * delta;
        if (!float.IsFinite(velocity.LengthSquared()) || !float.IsFinite(z) || !float.IsFinite(FallTime + delta))
            throw new InvalidDataException("Nonfinite in-air state.");
        return new(new(velocity, MathF.Max(z, FallStartZ), FallTime + delta), JumpAirTransition.Airborne);
    }
}

/// <summary>One accepted controller request, with a world and controller available.
/// The caller supplies the handler inputs; a clip cue by itself is not a request.</summary>
public readonly record struct CharacterJump
{
    internal const float ToGame = 69.99124908447266f;
    internal const float ToHavok = .014287499710917473f;
    public float HavokHeight { get; }

    private CharacterJump(float gameHeight)
    {
        if (!float.IsFinite(gameHeight)) throw new ArgumentOutOfRangeException(nameof(gameHeight));
        HavokHeight = gameHeight * ToHavok; // 10645E0
    }

    // 7CF1E0 -> 285A30. Actor +204 bit 1 bypasses the ExtraInteraction
    // test, but also bypasses the swimming multiplier.
    public static CharacterJump? FromAnimation(float actorScale, bool swimming, bool isMount,
        bool hasInteraction, float jumpHeightMin = 64, float jumpSwimmingMult = 2)
    {
        if (!isMount && hasInteraction) return null;
        return Scaled(actorScale, swimming && !isMount, jumpHeightMin, jumpSwimmingMult);
    }

    /// <summary>Direct controller request from 675110, given the resolved
    /// action target and dispatch result. A null result does not preclude
    /// a subsequent JumpBegin from the animation graph.</summary>
    public static CharacterJump? FromAction(JumpActionTarget target, float actorScale, bool swimming,
        bool actionAccepted, bool forceJumpFromGraph = false, bool gettingOnOffMount = false,
        float jumpHeightMin = 64, float jumpSwimmingMult = 2)
    {
        if (!Enum.IsDefined(target)) throw new ArgumentOutOfRangeException(nameof(target));
        if (gettingOnOffMount || forceJumpFromGraph || target == JumpActionTarget.OtherMount) return null;
        // 6751C8 retries the player decision using the controller's state.
        if (!actionAccepted && !(target == JumpActionTarget.SelfPlayer && swimming)) return null;
        return Scaled(actorScale, swimming, jumpHeightMin, jumpSwimmingMult);
    }

    private static CharacterJump Scaled(float actorScale, bool swimming, float jumpHeightMin, float jumpSwimmingMult)
    {
        float height = actorScale * jumpHeightMin;
        if (swimming) height *= jumpSwimmingMult;
        return new CharacterJump(height);
    }

    // 6A9681: the movement message already carries its own game-unit height.
    public static CharacterJump? FromMovementMessage(float height, bool actionAccepted, bool isMount) =>
        actionAccepted && !isMount ? new CharacterJump(height) : null;

    /// <summary>bhkCharacterStateJumping with the request consumed. Position Z,
    /// incident velocity and world gravity are all in Havok units. Returns null
    /// while the ground gate is closed. The outer controller clears any
    /// remaining request after its integration callback.</summary>
    public JumpAirState? LaunchFromGround(bool canJump, float positionZ, Vector3 velocity,
        Vector3 worldGravity, float gravityFactor, float fallTime = 0)
    {
        // 10C8646 leaves the request pending until 106592E.
        if (!canJump) return null;
        if (!float.IsFinite(fallTime) || fallTime < 0) throw new ArgumentOutOfRangeException(nameof(fallTime));
        // 10C80C8–10C8179 clears world Z even for a tilted gravity vector.
        var g = worldGravity * gravityFactor;
        float square = (g.Y*g.Y + g.X*g.X) + g.Z*g.Z;
        float inverse = square == 0 ? 0 : RagdollMapper.ReciprocalRoot(square);
        float speed = MathF.Sqrt(MathF.Abs(HavokHeight) * (square * inverse * 2));
        velocity.Z = 0;
        var outgoing = velocity + (g * inverse) * -speed;
        float fallStart = positionZ * ToGame;
        if (!float.IsFinite(outgoing.LengthSquared()) || !float.IsFinite(fallStart))
            throw new InvalidDataException("Nonfinite controller launch.");
        return new(outgoing, fallStart, fallTime);
    }
}
