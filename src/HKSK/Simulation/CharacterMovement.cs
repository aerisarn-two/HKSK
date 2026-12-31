using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

public enum GroundTransition { Grounded, JumpPending, Jumping, Falling }

/// <summary>State entering OnGround. The recovery anchor comes from
/// JumpAirResult. Position, velocity and normals are in world axes.</summary>
public readonly record struct GroundInput(Vector3 Position, Vector3 Velocity, Vector3 SupportNormal,
    bool Supported, bool CanJump, float NormalThreshold, float FallStartZ = 0,
    Vector3 InitialVelocity = default, float VelocityTime = 0, Vector3? RecoveryPosition = null,
    bool AllowJumpNoContact = false);

/// <summary>Falling includes the first air update. Jumping only records
/// acceptance; the Jumping state reads the controller velocity separately.</summary>
public readonly record struct GroundResult(GroundTransition Transition, JumpAirState Motion,
    Vector3 InitialVelocity, Vector3? RecoveryPosition, bool AllowJumpNoContact);

/// <summary>Controller inputs in Havok units. VelocityMod is in the
/// controller's local convention; SurfaceVelocity is in world axes.</summary>
public readonly record struct CharacterMovement(Vector3 Forward, Vector3 VelocityMod,
    Vector3 SurfaceVelocity, bool ChaseBip = false, bool FollowRagdoll = false)
{
    // 11033F0: transform relative velocity to the contact frame, limit
    // the correction there, then restore surface motion through AA7180.
    private Vector3 Solve(Vector3 velocity, Vector3 normal, Vector3 target, float gain, float limit)
    {
        static Vector3 Normalize(Vector3 axis)
        {
            float square = Dot(axis, axis);
            return square == 0 ? default : axis * ReciprocalRoot(square);
        }
        var side = Cross(Forward, Vector3.UnitZ);
        if (Dot(side, side) < 1.1920929e-7f) return velocity;
        var first = Normalize(Cross(Normalize(side), normal));
        var second = Normalize(Cross(first, normal));
        var relative = velocity - SurfaceVelocity;
        var local = new Vector3(Dot(relative, first), Dot(relative, second), Dot(relative, normal));
        var difference = target - local;
        float distance2 = Dot(difference, difference);
        if (gain * distance2 * gain > limit * limit)
            gain = (1 / MathF.Sqrt(distance2)) * limit;
        local += difference * gain;
        return (second * local.Y + first * local.X) + normal * local.Z + SurfaceVelocity;
    }

    internal Vector3 SteerAir(Vector3 velocity, float acrobatics, float jumpMoveBase, float jumpMoveMult)
    {
        if (acrobatics <= 0) return velocity;
        float gain = ChaseBip || FollowRagdoll ? 1 : acrobatics * jumpMoveMult + jumpMoveBase;
        var adjusted = Solve(velocity, Vector3.UnitZ, new(VelocityMod.Y, VelocityMod.X, 0), gain, 2000);
        // 10C7E4A restores the original vertical component before gravity.
        return adjusted with { Z = velocity.Z };
    }

    /// <summary>10C82D0 with no request or a pending jump. Supply a cast
    /// returning the hit normal's Z or null for a miss. It is called only
    /// when the controller needs the unsupported-ground probe.</summary>
    public GroundResult StepGround(GroundInput input, Vector3 worldGravity, float delta,
        bool pendingJump = false, Func<Vector3, Vector3, float?>? cast = null,
        bool useUnsupportedCast = true, float castLength = 1, float unsupportedGravityMult = 4,
        float gravityFactor = 1, float acrobatics = 0)
    {
        if (!float.IsFinite(delta) || delta < 0) throw new ArgumentOutOfRangeException(nameof(delta));
        if (!float.IsFinite(input.Position.LengthSquared()) || !float.IsFinite(input.Velocity.LengthSquared()) ||
            !float.IsFinite(input.SupportNormal.LengthSquared()) || !float.IsFinite(input.NormalThreshold) ||
            !float.IsFinite(input.VelocityTime) || !float.IsFinite(input.InitialVelocity.LengthSquared()) ||
            !float.IsFinite(input.FallStartZ))
            throw new InvalidDataException("Invalid ground controller input.");
        var anchor = input.RecoveryPosition;
        bool allow = input.AllowJumpNoContact;
        if (!input.Supported && anchor == null && !pendingJump)
        {
            float? hit = null;
            if (useUnsupportedCast)
            {
                ArgumentNullException.ThrowIfNull(cast);
                if (!float.IsFinite(castLength) || castLength < 0) throw new ArgumentOutOfRangeException(nameof(castLength));
                hit = cast(input.Position, input.Position - Vector3.UnitZ * castLength);
            }
            if (hit == null)
            {
                // 10C8549: default OnGround clears Z on support loss and
                // dispatches InAir immediately at the current height.
                var drop = new JumpAirState(input.Velocity with { Z = 0 }, input.Position.Z * CharacterJump.ToGame, 0);
                var next = drop.Step(input.Position, worldGravity, gravityFactor, delta, false,
                    movement: this, acrobatics: acrobatics);
                return new(GroundTransition.Falling, next.State, input.InitialVelocity, null, allow);
            }
            if (!float.IsFinite(hit.Value)) throw new InvalidDataException("Invalid ground probe normal.");
            worldGravity *= unsupportedGravityMult;
            allow |= hit.Value < input.NormalThreshold;
        }
        if (anchor is Vector3 start)
        {
            var change = input.Position - start;
            if (!float.IsFinite(Dot(change, change))) throw new InvalidDataException("Invalid recovery anchor.");
            if (pendingJump || MathF.Sqrt(Dot(change, change)) > .9144f) anchor = null;
        }

        var normal = input.SupportNormal;
        var target = new Vector3(VelocityMod.Y, VelocityMod.X, ChaseBip ? VelocityMod.Z : 0);
        var velocity = Solve(input.Velocity, normal, target, 1, 500);
        if (!ChaseBip) velocity = (velocity with { Z = input.Velocity.Z }) + worldGravity * delta;
        var initial = input.VelocityTime > 0 ? input.InitialVelocity : Vector3.Zero;
        if (!ChaseBip && !FollowRagdoll) velocity += initial * input.VelocityTime;

        // 10C8652 removes platform velocity for the upward slope correction.
        var relative = velocity - SurfaceVelocity;
        if (relative.Z > .001f && MathF.Abs(normal.Z) > 1.1920929e-7f)
        {
            float square = Dot(relative, relative);
            float inverse = ReciprocalRoot(square);
            relative = Cross(Cross(normal, relative * inverse), Vector3.UnitZ) * (square * inverse / normal.Z);
        }
        velocity = relative + SurfaceVelocity;
        if (!float.IsFinite(velocity.LengthSquared())) throw new InvalidDataException("Invalid ground velocity.");
        var transition = !pendingJump ? GroundTransition.Grounded :
            input.CanJump ? GroundTransition.Jumping : GroundTransition.JumpPending;
        return new(transition, new(velocity, input.FallStartZ, 0), initial, anchor, allow);
    }
}
