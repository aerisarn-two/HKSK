using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Velocity in Havok units/second and the running peak Z in game units.</summary>
public readonly record struct JumpAirState(Vector3 Velocity, float FallStartZ, float FallTime)
{
    /// <summary>Airborne, zero-acrobatics branch of 10C7CC0. Supply the actual
    /// controller position in Havok units, including on the launch step.</summary>
    public JumpAirState StepWithoutSupport(float positionZ, Vector3 worldGravity, float gravityFactor,
        float delta, float fallingGravityMult = 1.35f)
    {
        if (!(FallTime is >= 0 and <= 1))
            throw new NotSupportedException("Long falls require the controller's recovery query.");
        if (!float.IsFinite(delta) || delta < 0) throw new ArgumentOutOfRangeException(nameof(delta));
        float z = positionZ * CharacterJump.ToGame;
        // 10C7D7B drops a second jump request. 10C7EE3 compares position
        // against the old peak, not vertical velocity or the previous sample.
        float factor = z > FallStartZ ? gravityFactor : fallingGravityMult * gravityFactor;
        var velocity = Velocity + worldGravity * factor * delta;
        if (!float.IsFinite(velocity.LengthSquared()) || !float.IsFinite(z) || !float.IsFinite(FallStartZ))
            throw new InvalidDataException("Nonfinite in-air state.");
        return new(velocity, MathF.Max(z, FallStartZ), FallTime + delta);
    }
}

/// <summary>One accepted controller request, with a world and controller available.
/// The caller supplies the handler inputs; a clip cue by itself is not a request.</summary>
public readonly record struct CharacterJump
{
    internal const float ToGame = 69.99124908447266f;
    public float HavokHeight { get; }

    private CharacterJump(float gameHeight)
    {
        if (!float.IsFinite(gameHeight)) throw new ArgumentOutOfRangeException(nameof(gameHeight));
        HavokHeight = gameHeight * .014287499710917473f; // 10645E0
    }

    // 7CF1E0 -> 285A30. Actor +204 bit 1 bypasses the ExtraInteraction
    // test, but also bypasses the swimming multiplier.
    public static CharacterJump? FromAnimation(float actorScale, bool swimming, bool isMount,
        bool hasInteraction, float jumpHeightMin = 64, float jumpSwimmingMult = 2)
    {
        if (!isMount && hasInteraction) return null;
        float height = actorScale * jumpHeightMin;
        if (swimming && !isMount) height *= jumpSwimmingMult;
        return new CharacterJump(height);
    }

    // 6A9681: the movement message already carries its own game-unit height.
    public static CharacterJump? FromMovementMessage(float height, bool actionAccepted, bool isMount) =>
        actionAccepted && !isMount ? new CharacterJump(height) : null;

    /// <summary>bhkCharacterStateJumping with the request consumed. Position Z,
    /// incident velocity and world gravity are all in Havok units. Returns null
    /// while the ground gate is closed; the caller retains the pending request.</summary>
    public JumpAirState? LaunchFromGround(bool canJump, float positionZ, Vector3 velocity,
        Vector3 worldGravity, float gravityFactor, float fallTime = 0)
    {
        // 10C8646: the request stays pending if controller flag 10 is clear.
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
