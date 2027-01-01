using System.Numerics;

namespace HKSK.Simulation;

/// <summary>One persistent eight-byte joint runtime entry. The second
/// value feeds back into the next atom compilation.</summary>
public readonly record struct AngularResult(float Impulse, float Error);

/// <summary>Angular part of the B6E3DB query input and C1F070 atom compiler.
/// Joint frames are world-space, including any local-frame atom. The
/// accumulators still contain their world-to-core bases at this point.</summary>
public readonly partial record struct AngularConstraint(VelocityAccumulator First, VelocityAccumulator Second,
    Matrix4x4 FrameA, Matrix4x4 FrameB, float InverseStep, float MicroDuration, float Correction, float Damping,
    float Duration, float StepDuration, float LimitGain)
{
    /// <summary>Atom 2 composes each local joint frame with the body's
    /// current transform, independently of its accumulator axes.</summary>
    public AngularConstraint LocalFrames(Matrix4x4 localA, Matrix4x4 localB) => this with
    {
        FrameA = MovementArbiter.Append(FrameA, localA),
        FrameB = MovementArbiter.Append(FrameB, localB)
    };

    /// <summary>Atom 3, C1F640. Unlike atom 2 this adds the translation
    /// to the Z product before combining it with the other two axes.</summary>
    public AngularConstraint LocalPivots(Vector3 localA, Vector3 localB)
    {
        static Matrix4x4 Apply(Matrix4x4 m, Vector3 p)
        {
            var x = new Vector3(m.M11,m.M12,m.M13);
            var y = new Vector3(m.M21,m.M22,m.M23);
            var z = new Vector3(m.M31,m.M32,m.M33);
            m.Translation = (y*p.Y+x*p.X) + (z*p.Z+m.Translation);
            return m;
        }
        return this with { FrameA = Apply(FrameA,localA), FrameB = Apply(FrameB,localB) };
    }

    public static AngularConstraint Create(VelocityAccumulator first, VelocityAccumulator second,
        Matrix4x4 frameA, Matrix4x4 frameB, float duration, int steps, int microsteps,
        float tau, float damping, float limitGain)
    {
        if (!(duration > 0) || steps <= 0 || microsteps <= 0)
            throw new ArgumentException("Expected a positive interval and solver counts.");
        float inverse = steps * (1f / duration);
        float delta = duration * (1f / steps);
        return new(first, second, frameA, frameB, inverse, delta * (1f / microsteps),
            tau * inverse, damping, duration, delta, limitGain);
    }

    // Atoms 12 and 13. Two locked axes use the remaining hinge axis
    // and the same two-row construction as a direct hinge.
    public AngularJacobian[] Hinge(int freeAxis)
    {
        var a = Axis(FrameA, freeAxis);
        var b = Axis(FrameB, (freeAxis+1)%3);
        var c = Axis(FrameB, (freeAxis+2)%3);
        return [Equality(c, a, b), Equality(-b, a, c)];
    }

    public AngularJacobian[] Lock(int start, int count)
    {
        if ((uint)start > 2 || count is < 1 or > 3) throw new ArgumentOutOfRangeException();
        if (count == 2) return Hinge((start+2)%3);
        var rows = new AngularJacobian[count];
        for (int i = 0; i < count; i++)
        {
            int j = start+i;
            rows[i] = Equality(Axis(FrameA, j%3), Axis(FrameA, (j+1)%3), Axis(FrameB, (j+2)%3));
        }
        return rows;
    }

    // Atom 17. Disabled/zero-torque rows consume runtime entries but
    // no solver scratch. Leave their previous results intact.
    public AngularJacobian? Friction(int axis, bool enabled, float torque, AngularResult previous) =>
        !enabled || torque == 0 ? null : Build(14, Axis(FrameA, axis), 1,
            InverseStep * previous.Error) with { A = torque * MicroDuration };

    private AngularJacobian Equality(Vector3 axis, Vector3 x, Vector3 y) =>
        Build(12, axis, Damping, -RagdollMapper.Dot(x, y) * Correction);

    private AngularJacobian Build(byte opcode, Vector3 axis, float gain, float rhs)
    {
        const float epsilon = 1.1920928955078125e-7f;
        var a = MovementArbiter.Rotate(axis, First.WorldToCore);
        var b = MovementArbiter.Rotate(-axis, Second.WorldToCore);
        var w = Weighted(a, First.Inverse) + Weighted(b, Second.Inverse);
        float mass = gain / (w.X + w.Y + w.Z + epsilon);
        return new(opcode, opcode == 0 ? a : Packed(a, opcode), b, mass, rhs);
    }

    private static Vector3 Weighted(Vector3 v, Vector4 inverse) => (v * v) * new Vector3(inverse.X, inverse.Y, inverse.Z);

    private static Vector3 Packed(Vector3 a, byte opcode)
    {
        const float epsilon = 1.1920928955078125e-7f;
        // The opcode overwrites the low byte only after mass evaluation.
        a.X = BitConverter.Int32BitsToSingle((BitConverter.SingleToInt32Bits(a.X + epsilon) & ~255) | opcode);
        return a;
    }

    private static Vector3 Axis(Matrix4x4 m, int i) => i switch
    {
        0 => new(m.M11, m.M12, m.M13),
        1 => new(m.M21, m.M22, m.M23),
        2 => new(m.M31, m.M32, m.M33),
        _ => throw new ArgumentOutOfRangeException(nameof(i))
    };
}
