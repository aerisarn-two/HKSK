using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Solver scratch for one active row. Keep this across all
/// passes and iterations of the same solve.</summary>
public readonly record struct AngularImpulse(float Total, float Fraction = 1, float Offset = 0)
{
    /// <summary>Additional totals for a friction block. Total holds the first tangent.</summary>
    public Vector2 TangentAndSpin { get; init; }
}

/// <summary>Decoded C12E20 single-axis rows. Use the actual stored first
/// axis: its low byte carries the schema opcode. Extra fields are in
/// memory order starting at +20.</summary>
public readonly record struct AngularJacobian(byte Opcode, Vector3 First, Vector3 Second,
    float Mass, float Rhs, float A = 0, float B = 0, float C = 0, float D = 0, float E = 0)
{
    /// <summary>Apply a row immediately. FirstPass is true on the first
    /// microstep of each outer solver iteration.</summary>
    public AngularImpulse Apply(ref SolverVelocities first, ref SolverVelocities second,
        Vector4 inverseFirst, Vector4 inverseSecond, AngularImpulse prior, bool firstPass,
        float damping, float inverseScale)
    {
        static float Sum(Vector3 v) => v.X + v.Y + v.Z;
        float impulse;
        var result = prior;
        if (Opcode is 12 or 14)
        {
            impulse = Mass * (Rhs - Sum(Project(first.Angular, second.Angular)));
            if (Opcode == 14)
            {
                // C15608 multiplies by a rounded ratio rather than
                // assigning the bound as the motor does at C15982.
                float fraction = Math.Abs(impulse) > A ? A / Math.Abs(impulse) : 1;
                impulse *= fraction;
                result = result with { Fraction = fraction };
            }
        }
        else if (Opcode is 13 or 15)
        {
            var velocity = Project(first.Angular - first.SumAngular, second.Angular - second.SumAngular);
            var sum = Project(first.SumAngular, second.SumAngular);
            if (Opcode == 13)
            {
                float error = Rhs * C - Sum(velocity * damping + sum * (C * inverseScale));
                impulse = (error - A) * Mass;
                if (impulse <= -prior.Total)
                {
                    impulse = (error - B) * Mass;
                    if (impulse >= -prior.Total) return prior;
                }
            }
            else
            {
                float offset = prior.Offset + (firstPass ? C : 0);
                float error = (Rhs + offset) * D - Sum(velocity * E + sum * (D * inverseScale));
                float request = error * Mass;
                impulse = Math.Clamp(request, B, A);
                result = result with { Fraction = impulse == request ? 1 : impulse / request, Offset = offset };
            }
        }
        else throw new NotSupportedException($"Unsupported angular schema {Opcode}.");

        static Vector3 Inertia(Vector4 v) => new(v.X, v.Y, v.Z);
        first = first with { Angular = first.Angular + (Inertia(inverseFirst) * impulse) * First };
        second = second with { Angular = second.Angular + (Inertia(inverseSecond) * impulse) * Second };
        return result with { Total = prior.Total + impulse };
    }

    private Vector3 Project(Vector3 x, Vector3 y) => First * x + Second * y;

    /// <summary>C263A0 exports the solved impulse and residual to joint
    /// runtime. Use the integration sums, not the final velocities.</summary>
    public AngularResult Export(AngularImpulse impulse, SolverVelocities first, SolverVelocities second,
        float duration, int steps)
    {
        if (Opcode is < 12 or > 15) throw new NotSupportedException($"Unsupported angular schema {Opcode}.");
        if (!(duration > 0) || steps <= 0) throw new ArgumentOutOfRangeException();
        float delta = duration * (1f / steps);
        var v = Project(first.SumAngular, second.SumAngular);
        float rhs = Opcode == 15 ? Rhs + impulse.Offset : Rhs;
        float error = rhs * delta - (v.X + v.Y + v.Z) * (steps * delta);
        return new(impulse.Total, Opcode >= 14 ? error * impulse.Fraction : error);
    }
}
