using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>One of the three C23041 ball-socket rows. The last scalar
/// stores the denominator (5) or an absolute accumulated impulse cap (6).</summary>
public readonly record struct LinearJacobian(byte Opcode, Vector3 Linear, float Rhs, Vector3 First,
    float Mass, Vector3 Second, float Limit)
{
    private float Project(Vector3 linear, Vector3 a, Vector3 b)
    {
        var v = First * a + Second * b + Linear * linear;
        return v.X + v.Y + v.Z;
    }

    public float Apply(ref SolverVelocities a, ref SolverVelocities b,
        Vector4 inverseA, Vector4 inverseB, float prior)
    {
        var impulse = (Rhs - Project(a.Linear - b.Linear, a.Angular, b.Angular)) * Mass;
        if (Opcode == 6) impulse = Math.Clamp(impulse, -Limit - prior, Limit - prior);
        else if (Opcode != 5) throw new NotSupportedException($"Unsupported linear schema {Opcode}.");
        var ia = inverseA * impulse;
        var ib = inverseB * impulse;
        a = a with { Linear = a.Linear + Linear * ia.W, Angular = a.Angular + First * new Vector3(ia.X, ia.Y, ia.Z) };
        b = b with { Linear = b.Linear - Linear * ib.W, Angular = b.Angular + Second * new Vector3(ib.X, ib.Y, ib.Z) };
        return prior + impulse;
    }

    // C26681 emits a single record at the end of a run of capped rows.
    public bool Breached(float total) => Opcode == 6 && Math.Abs(total) > .99f * Limit;

    public AngularResult Export(float total, SolverVelocities a, SolverVelocities b, float duration,
        int steps, float exportScale)
    {
        var delta = duration * (1f / steps);
        var projected = Project(a.SumLinear - b.SumLinear, a.SumAngular, b.SumAngular);
        return new(total, (delta * exportScale) * Rhs - (steps * delta) * projected);
    }
}

public readonly partial record struct AngularConstraint
{
    /// <summary>Atom 5, solving method 1. Factor is the decoded byte at
    /// +4. The default unbounded limit is represented by null.</summary>
    public LinearJacobian[] BallSocket(float factor, float? limit) => BallSocket(factor, limit, out _);

    /// <summary>C231D7 tests the squared pivot error including the
    /// angular correction, before multiplying the RHS by Correction.</summary>
    public LinearJacobian[] BallSocket(float factor, float? limit, out float errorSquared)
    {
        if (limit < 0 || !(Correction > 0)) throw new ArgumentOutOfRangeException();
        const float epsilon = 1.1920928955078125e-7f;
        var a = FrameA.Translation - First.Center;
        var b = FrameB.Translation - Second.Center;
        static Vector3 Spin(VelocityAccumulator body) =>
            MovementArbiter.Rotate(body.Angular, Matrix4x4.Transpose(body.WorldToCore));
        float weight = factor / Correction;
        var error = FrameB.Translation - FrameA.Translation +
            Cross(b, Spin(Second)) * weight - Cross(a, Spin(First)) * weight;
        errorSquared = Dot(error, error);
        var rows = new LinearJacobian[3];
        for (int i = 0; i < rows.Length; i++)
        {
            var axis = Axis(Matrix4x4.Identity, i);
            var x = MovementArbiter.Rotate(Cross(a, axis), First.WorldToCore);
            var y = MovementArbiter.Rotate(Cross(axis, b), Second.WorldToCore);
            var w = Weighted(x, First.Inverse) + Weighted(y, Second.Inverse);
            float inverse = (w.X+w.Z) + (w.Y+(First.Inverse.W+Second.Inverse.W)) + epsilon;
            byte op = limit.HasValue ? (byte)6 : (byte)5;
            rows[i] = new(op, Packed(axis, op), error[i] * Correction, x, Damping / inverse, y, limit ?? inverse);
        }
        return rows;
    }
}
