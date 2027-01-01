using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Ball-socket or contact normal. The last scalar stores the
/// denominator (5/17), impulse cap (6/19) or coupled diagonal (21/23/24).</summary>
public readonly record struct LinearJacobian(byte Opcode, Vector3 Linear, float Rhs, Vector3 First,
    float Mass, Vector3 Second, float Limit)
{
    private float Project(Vector3 linear, Vector3 a, Vector3 b)
    {
        var v = First * a + Second * b + Linear * linear;
        return v.X + v.Y + v.Z;
    }

    internal float Residual(SolverVelocities a, SolverVelocities b) =>
        Rhs - Project(a.Linear - b.Linear, a.Angular, b.Angular);

    // 1106E90 ignores the RHS. Contact normals keep only closing
    // velocities; socket rows retain either sign.
    internal float ToiSpeed(SolverVelocities a, SolverVelocities b)
    {
        float speed = Project(a.Linear - b.Linear,a.Angular,b.Angular);
        return Opcode switch
        {
            5 or 6 => speed,
            17 or 19 or 21 => Math.Min(0,speed),
            _ => throw new NotSupportedException($"Unsupported TOI velocity schema {Opcode}.")
        };
    }

    public float Apply(ref SolverVelocities a, ref SolverVelocities b,
        Vector4 inverseA, Vector4 inverseB, float prior)
    {
        var impulse = Residual(a,b) * Mass;
        impulse = Opcode switch
        {
            5 => impulse,
            6 => Math.Clamp(impulse, -Limit - prior, Limit - prior),
            17 => Math.Max(-prior, impulse),
            19 => Math.Clamp(impulse, -prior, Limit - prior),
            _ => throw new NotSupportedException($"Unsupported linear schema {Opcode}.")
        };
        Add(ref a, ref b, inverseA, inverseB, impulse);
        return prior + impulse;
    }

    internal void Add(ref SolverVelocities a, ref SolverVelocities b, Vector4 inverseA, Vector4 inverseB, float impulse)
    {
        var ia = inverseA * impulse;
        var ib = inverseB * impulse;
        a = a with { Linear = a.Linear + Linear * ia.W, Angular = a.Angular + First * new Vector3(ia.X, ia.Y, ia.Z) };
        b = b with { Linear = b.Linear - Linear * ib.W, Angular = b.Angular + Second * new Vector3(ib.X, ib.Y, ib.Z) };
    }

    // C26681 emits a single record at the end of a run of capped rows.
    public bool Breached(float total) => Opcode == 6 && Math.Abs(total) > .99f * Limit ||
        Opcode == 19 && total > .99f * Limit;

    /// <summary>For a breached capped contact, identify whether this row
    /// immediately follows the first stream header. In that case provide
    /// the native address of its properties for exact residual replay.</summary>
    public AngularResult Export(float total, SolverVelocities a, SolverVelocities b, float duration,
        int steps, float exportScale, bool? firstInStream = null, ulong? properties = null)
    {
        var delta = duration * (1f / steps);
        var row = this;
        if (Opcode == 19 && Breached(total) && firstInStream != false)
        {
            if (firstInStream == null || properties is not { } address)
                throw new ArgumentException("Capped contact export needs stream position and the leading properties address.");
            // C26672 reuses schema storage for breach reports. The first
            // report's +10 aliases the first row's X/Y at stream +20.
            row = this with { Linear = new(BitConverter.UInt32BitsToSingle((uint)address),
                BitConverter.UInt32BitsToSingle((uint)(address >> 32)), Linear.Z) };
        }
        var projected = row.Project(a.SumLinear - b.SumLinear, a.SumAngular, b.SumAngular);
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
            rows[i] = LinearRow(a, b, Axis(Matrix4x4.Identity, i), error[i] * Correction, limit, contact: false);
        return rows;
    }

    private LinearJacobian LinearRow(Vector3 a, Vector3 b, Vector3 axis, float rhs, float? limit, bool contact)
    {
        var row = RawLinear(a,b,axis,rhs);
        byte op = (contact, limit.HasValue) switch
        {
            (false, false) => 5, (false, true) => 6,
            (true, false) => 17, (true, true) => 19
        };
        // C246D1 re-packs the previously encoded normal, including its epsilon.
        if (op == 19) axis = Packed(axis, 17);
        return row with { Opcode = op, Linear = Packed(axis, op), Limit = limit ?? row.Limit };
    }

    private LinearJacobian RawLinear(Vector3 a, Vector3 b, Vector3 axis, float rhs)
    {
        const float epsilon = 1.1920928955078125e-7f;
        var x = MovementArbiter.Rotate(Cross(a, axis), First.WorldToCore);
        var y = MovementArbiter.Rotate(Cross(axis, b), Second.WorldToCore);
        var w = Weighted(x, First.Inverse) + Weighted(y, Second.Inverse);
        float inverse = (w.X+w.Z) + (w.Y+(First.Inverse.W+Second.Inverse.W)) + epsilon;
        return new(0, axis, rhs, x, Damping / inverse, y, inverse);
    }
}
