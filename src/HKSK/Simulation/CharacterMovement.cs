using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Controller inputs in Havok units. VelocityMod is in the
/// controller's local convention; SurfaceVelocity is in world axes.</summary>
public readonly record struct CharacterMovement(Vector3 Forward, Vector3 VelocityMod,
    Vector3 SurfaceVelocity, bool ChaseBip = false, bool FollowRagdoll = false)
{
    // 11033F0: transform relative velocity to the contact frame, limit
    // the correction there, then restore surface motion through AA7180.
    internal Vector3 Solve(Vector3 velocity, Vector3 normal, Vector3 target, float gain, float limit)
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
}
