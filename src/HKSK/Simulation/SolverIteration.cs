using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Four floats at solver +64 + 28 * deactivationClass.</summary>
public readonly record struct SolverDamping(float Linear, float Angular, float Retain, float Stop);

/// <summary>C12E20 iteration parameters. Gravity is the velocity
/// increment per solver iteration, not the world acceleration.</summary>
public readonly record struct SolverIteration(int Steps, Vector3 Gravity, float Threshold,
    float Scale, float InverseScale)
{
    /// <summary>Initialize the reusable velocity and sum slots. The
    /// accumulator's third basis column becomes its core quaternion.</summary>
    public SolverVelocities Begin(VelocityAccumulator body, out Quaternion orientation)
    {
        if (Steps <= 0 || body.Type > 2) throw new ArgumentException("Expected a solver body and positive step count.");
        var m = body.WorldToCore;
        orientation = PoseMatcher.Frame(new(m.M11, m.M12, m.M13), new(m.M21, m.M22, m.M23),
            new(m.M31, m.M32, m.M33));
        return new(body.Linear + GravityDelta(body), body.Angular, default, default);
    }

    /// <summary>C16860 after each schema pass. Feed the returned values
    /// into the next pass. After the last one pass them to WriteBack.</summary>
    public SolverVelocities End(VelocityAccumulator body, SolverDamping damping, int index, SolverVelocities v)
    {
        if (index < 0 || index >= Steps) throw new ArgumentOutOfRangeException(nameof(index));
        var linear = v.Linear;
        var angular = v.Angular;
        if (body.Type != 1)
        {
            static bool Within(Vector3 a, float b) => a.X <= b && a.Y <= b && a.Z <= b;
            static bool Valid(Vector3 a) => a.X < 1000000 && a.Y < 1000000 && a.Z < 1000000;
            var l = Vector3.Abs(linear);
            var a = Vector3.Abs(angular);
            var test = l * damping.Linear + a * damping.Angular;
            if (!Valid(l) || !Valid(a)) linear = angular = Vector3.UnitX;
            if (Within(test, Threshold))
            {
                if (Within(test, damping.Stop)) linear = angular = Vector3.Zero;
                else
                {
                    linear *= damping.Retain;
                    angular *= damping.Retain;
                }
            }
        }
        // The working velocity includes the accumulated sum. Subtract
        // the old sum before adding the current weighted contribution.
        linear -= v.SumLinear;
        angular -= v.SumAngular;
        var sumLinear = v.SumLinear + linear * Scale;
        var sumAngular = v.SumAngular + angular * Scale;
        if (index == Steps-1)
        {
            float factor = (1f / Steps) * InverseScale;
            return new(linear, angular, sumLinear * factor, sumAngular * factor);
        }
        return new(linear + sumLinear + GravityDelta(body), angular + sumAngular, sumLinear, sumAngular);
    }

    private Vector3 GravityDelta(VelocityAccumulator body) =>
        body.Type == 0 ? Gravity * body.GravityFactor : Vector3.Zero;
}
