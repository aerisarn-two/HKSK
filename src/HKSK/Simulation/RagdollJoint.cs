using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>State beyond the twelve result slots of a B64E80 joint.
/// The cone offset at +70 survives motor switches.</summary>
public readonly record struct RagdollJointState(byte Initialized, Vector3 LastTargets, float ConeOffset);

public readonly partial record struct AngularConstraint
{
    // Atoms 15 and 19. The two axes adjacent to the twist axis
    // both use X as the reference; twist itself uses Y.
    private static float JointAngle(Matrix4x4 a, Matrix4x4 b, int i,
        out Vector3 axis, out float scale)
    {
        var other = Axis(b, i);
        var sum = Axis(a, i) + other;
        float length = MathF.Sqrt(Dot(sum, sum));
        axis = length > 1e-16f ? sum * (1f / length) : other;
        scale = length > 1e-16f ? length * .5f : 0;
        int side = i == 0 ? 1 : 0;
        var normal = Cross(axis, Axis(b, side));
        var reference = Axis(a, side);
        return Angle(Dot(reference, normal), Dot(reference, Cross(normal, axis)));
    }

    /// <summary>Compile slots 0–8 in runtime order. Pass the second
    /// body's current transform before the local joint frame, and the
    /// stored BF07E0 motor target. Append BallSocket for slots 9–11.</summary>
    public AngularJacobian?[] RagdollJoint(Matrix4x4 bodyB, Matrix4x4 target,
        bool enabled, ReadOnlySpan<AngularMotor?> motors, float friction, HingeLimit twist,
        HingeLimit cone, HingeLimit plane, bool stabilize, ReadOnlySpan<AngularResult> previous,
        ref RagdollJointState state)
    {
        if (motors.Length != 3 || previous.Length < 9)
            throw new ArgumentException("Expected three motor slots and nine angular results.");
        var rows = new AngularJacobian?[9];
        var goal = MovementArbiter.Append(bodyB, target);
        var last = state.LastTargets;
        byte mask = state.Initialized;
        for (int i = 0; i < 3; i++)
        {
            rows[3+i] = Friction(i, !enabled, friction, previous[3+i]);
            if (!enabled || motors[i] is not { } motor) continue;
            float current = JointAngle(FrameA, FrameB, i, out _, out _);
            float desired = JointAngle(goal, FrameB, i, out var axis, out _);
            float prior = (mask & (1 << i)) != 0 ? last[i] : current;
            rows[i] = MotorRow(Build(15, axis, 1, 0), motor, previous[i].Error,
                desired-prior, prior-current);
            last[i] = desired;
            mask |= (byte)(1 << i);
        }
        float angle = JointAngle(FrameA, FrameB, 0, out var twistAxis, out float scale);
        rows[6] = LimitRow(twistAxis, angle, twist, LimitGain * twist.Tau * scale * scale);
        float offset = state.ConeOffset;
        rows[7] = ConeRow(cone, false, stabilize, previous[7].Error, ref offset);
        rows[8] = ConeRow(plane, true, false, previous[8].Error, ref offset);
        state = new(mask, last, offset);
        return rows;
    }

    private AngularJacobian? ConeRow(HingeLimit limit, bool plane, bool stabilize, float error, ref float offset)
    {
        const float epsilon = 1.1920928955078125e-7f;
        var x = Axis(FrameA, 0);
        var y = Axis(FrameB, plane ? 1 : 0);
        var cross = Cross(x, y);
        float square = Dot(cross, cross);
        if (square < epsilon) return null;
        float length = MathF.Sqrt(square);
        var axis = cross * (1f / length);
        float angle = Angle(length, Dot(x, y));
        if (plane) angle = MathF.PI/2 - angle;
        else axis = -axis;
        if (stabilize)
        {
            float half = Duration * .5f;
            angle -= offset;
            float reduction = Math.Max(offset * .05f, half);
            float difference = -error - angle;
            offset -= reduction;
            angle += reduction;
            if (-difference > (2*reduction + half) * .5f && error != 0)
            {
                offset -= difference;
                angle += difference;
            }
            offset = Math.Max(offset, epsilon);
        }
        return LimitRow(axis, angle, limit, LimitGain * limit.Tau);
    }
}
