using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Limited-hinge runtime +40 and +44, separate from the
/// impulse/error slots cleared by a motor toggle.</summary>
public readonly record struct HingeState(bool Initialized, float LastTarget);
public readonly record struct HingeLimit(float Minimum, float Maximum, float Tau);

/// <summary>C25BC0 motor data. Position motors reuse the live graph settings.</summary>
public abstract record AngularMotor(float MinForce, float MaxForce)
{
    public sealed record Position(PoweredDrive Drive) : AngularMotor(-Drive.MaxForce, Drive.MaxForce);
    public sealed record Velocity(float Lower, float Upper, float Tau, float Speed, bool UseTarget)
        : AngularMotor(Lower, Upper);
    public sealed record Spring(float Lower, float Upper, float Stiffness, float Damping)
        : AngularMotor(Lower, Upper);

    public static AngularMotor FromPosition(RagdollMotor motor) => motor.Type == 1
        ? new Position(motor.Settings) : throw new ArgumentException("Expected a position motor.");
}

public readonly partial record struct AngularConstraint
{
    // AABB90. The approximation and quadrant tests are visible in
    // the next step's unwrapped angle and in the very first motor target.
    private static float Angle(float y, float x)
    {
        float a = MathF.Abs(y), b = MathF.Abs(x);
        float t = Math.Min(a, b) / (Math.Max(a, b) + 1.1920928955078125e-7f);
        float angle = t - t * .12107899785f * t - t * .0935228169f * t * t;
        if (a > b) angle = MathF.PI/2 - angle;
        if (x < 0) angle = MathF.PI - angle;
        return y < 0 ? -angle : angle;
    }

    /// <summary>Angular prefix of B64410 in runtime order: motor,
    /// friction, limit and two equality rows. Keep skipped slots intact.
    /// The ball socket following these atoms is a separate constraint.</summary>
    public AngularJacobian?[] LimitedHinge(bool enabled, AngularMotor? motor, float target, float friction,
        HingeLimit? limit, ReadOnlySpan<AngularResult> previous, ref HingeState state)
    {
        if (previous.Length < 5 || !(Duration > 0)) throw new ArgumentException("Expected five joint results and a positive interval.");
        var locks = Hinge(0);
        AngularJacobian?[] rows = [null, Friction(0, !enabled, friction, previous[1]), null, locks[0], locks[1]];
        if (!enabled && limit == null) return rows;
        var axis = Axis(FrameA, 0);
        var y = Axis(FrameA, 1);
        var z = Axis(FrameB, 2);
        float angle = Angle(Dot(z, y), Dot(Cross(z, Axis(FrameB, 0)), y));
        float reference = -previous[2].Error;
        if (!float.IsFinite(reference) || Math.Abs(reference) > 1e6f)
            throw new NotSupportedException("Invalid or excessive hinge winding.");
        while (reference - angle > MathF.PI) angle += 2*MathF.PI;
        while (angle - reference > MathF.PI) angle -= 2*MathF.PI;
        if (limit is { } l)
        {
            float gain = LimitGain * l.Tau;
            rows[2] = LimitRow(axis, angle, l, gain);
        }
        if (enabled && motor != null)
        {
            float last = state.Initialized ? state.LastTarget : angle;
            var row = Build(15, axis, 1, 0);
            rows[0] = MotorRow(row, motor, previous[0].Error, target-last, last-angle);
            state = new(true, target);
        }
        return rows;
    }

    private AngularJacobian LimitRow(Vector3 axis, float angle, HingeLimit limit, float gain) =>
        Build(13, axis, gain, -InverseStep * angle) with
        {
            A = limit.Minimum * -InverseStep * gain, B = limit.Maximum * -InverseStep * gain, C = gain
        };

    private AngularJacobian MotorRow(AngularJacobian row, AngularMotor motor, float error,
        float change, float distance)
    {
        float inverse = 1f / Duration;
        float speed, tau, damping;
        switch (motor)
        {
            case AngularMotor.Position(var drive):
                float proportional = distance * drive.ProportionalRecoveryVelocity * Duration;
                float constant = Duration * drive.ConstantRecoveryVelocity;
                float remaining = distance - proportional;
                float recovery = Math.Abs(remaining) > constant
                    ? proportional + (remaining > 0 ? constant : -constant) : distance;
                recovery = Math.Clamp(recovery, -Math.Abs(distance)-error, Math.Abs(distance)-error);
                speed = (recovery + change) * inverse;
                tau = drive.Tau;
                damping = drive.Damping;
                break;
            case AngularMotor.Velocity v:
                speed = v.UseTarget ? (distance + change) * inverse : v.Speed;
                tau = damping = v.Tau;
                break;
            case AngularMotor.Spring s:
                float delta = StepDuration;
                float mass = 1f / row.Mass;
                tau = Math.Clamp(delta * s.Stiffness * delta * mass, 0, 1);
                damping = Math.Clamp(delta * s.Damping * mass, 0, 1);
                speed = 0;
                error = distance + change;
                break;
            default: throw new NotSupportedException("Unknown angular motor.");
        }
        return row with { Rhs = InverseStep * error, A = MicroDuration * motor.MaxForce,
            B = MicroDuration * motor.MinForce, C = speed, D = tau, E = damping };
    }
}
