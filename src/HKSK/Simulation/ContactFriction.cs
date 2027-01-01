using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Persistent atom 25 manifold data at +10. Flag 4 requests
/// radius calculation. Errors are stored in spin, U, V order.</summary>
public readonly record struct FrictionHistory(ushort Flags, ushort Axis, float Radius,
    float ImpulseSquared, float Spin, float U, float V)
{
    public RollingHistory Rolling { get; init; }
}

/// <summary>One coupled friction block (23 or 24). Insert after all
/// normal rows for this atom and export separately to manifold history.</summary>
public sealed record ContactFriction(LinearJacobian U, LinearJacobian V, float Coupling,
    float Limit, AngularJacobian? Spin, float Radius)
{
    public byte Opcode => U.Opcode;

    internal AngularImpulse Apply(ref SolverVelocities a, ref SolverVelocities b,
        Vector4 ia, Vector4 ib, AngularImpulse prior)
    {
        float u = U.Residual(a,b), v = V.Residual(a,b);
        float x = u * U.Limit + v * Coupling;
        float y = v * V.Limit + u * Coupling;
        float z = 0;
        float square = x*x + y*y;
        if (Spin is { } s)
        {
            var angular = s.First * a.Angular + s.Second * b.Angular;
            z = (s.Rhs - (angular.X+angular.Y+angular.Z)) * s.Mass;
            square += z*z;
        }
        float fraction = 1;
        if (square > Limit*Limit)
        {
            // C14494 and C14642 do not round the ratio the same way.
            fraction = Spin.HasValue ? (1f / MathF.Sqrt(square)) * Limit : MathF.Sqrt((Limit*Limit) / square);
            x *= fraction;
            y *= fraction;
            z *= fraction;
        }
        U.Add(ref a, ref b, ia, ib, x);
        V.Add(ref a, ref b, ia, ib, y);
        if (Spin is { } spin)
        {
            z *= Radius;
            a = a with { Angular = a.Angular + new Vector3(ia.X, ia.Y, ia.Z) * z * spin.First };
            b = b with { Angular = b.Angular + new Vector3(ib.X, ib.Y, ib.Z) * z * spin.Second };
        }
        return new(prior.Total + x, fraction) { TangentAndSpin = prior.TangentAndSpin + new Vector2(y,z) };
    }

    public FrictionHistory Export(FrictionHistory history, AngularImpulse impulse, SolverVelocities a,
        SolverVelocities b, float duration, int steps, float frictionScale)
    {
        float y = impulse.TangentAndSpin.X, z = impulse.TangentAndSpin.Y;
        float spin = history.Spin;
        if (Spin is { } s)
        {
            float delta = duration * (1f / steps);
            var angular = s.First * a.SumAngular + s.Second * b.SumAngular;
            spin = ((delta * frictionScale) * s.Rhs - (steps * delta) *
                (angular.X+angular.Y+angular.Z)) * impulse.Fraction;
        }
        return history with
        {
            ImpulseSquared = impulse.Total*impulse.Total + y*y + z*z,
            Spin = spin,
            U = U.Export(0, a, b, duration, steps, frictionScale).Error * impulse.Fraction,
            V = V.Export(0, a, b, duration, steps, frictionScale).Error * impulse.Fraction
        };
    }
}

public readonly partial record struct AngularConstraint
{
    /// <summary>C247DC. The friction budget comes from the previous
    /// normal impulses. Call before replacing those results. Supply
    /// solver +5C and the same step counts as Create.</summary>
    public ContactFriction? Friction(ReadOnlySpan<ContactNormal> points, ReadOnlySpan<ContactHistory> previous,
        ref FrictionHistory history, float gain, int steps, int microsteps) =>
        history.Rolling.Coefficient != 0 ? throw new ArgumentException("Supply an output for rolling friction.") :
        Friction(points, previous, ref history, gain, steps, microsteps, out _);

    /// <summary>Append a non-null rolling block before the tangent block.</summary>
    public ContactFriction? Friction(ReadOnlySpan<ContactNormal> points, ReadOnlySpan<ContactHistory> previous,
        ref FrictionHistory history, float gain, int steps, int microsteps, out RollingFriction? rolling)
    {
        rolling = null;
        if (points.Length == 0 || points.Length != previous.Length || history.Axis > 3 || steps < 1 || microsteps < 1)
            throw new ArgumentException("Expected points, matching history, a basis axis and positive step counts.");
        float coefficients = 0, impulses = 0;
        Vector3 n = default, center = default;
        for (int i = 0; i < points.Length; i++)
        {
            coefficients += points[i].Coefficient;
            impulses += previous[i].Result.Impulse;
            n += points[i].Normal;
            center += points[i].Position;
        }
        float inverse = 1f / points.Length;
        float limit = coefficients * impulses * inverse;
        if (!(limit > 0)) return null;
        float square = Dot(n,n);
        if (inverse * inverse * square > .9999f) n = points[0].Normal;
        else if (square > .1f) n *= ReciprocalRoot(square);
        else
        {
            n = points[0].Normal;
            if (Dot(n,n) < .9f)
            {
                n = Vector3.UnitY;
                limit = 0;
            }
        }
        // B8CB00 seeds index 3, the zero XYZ vector at +325A8B0.
        var v = history.Axis == 3 ? default : Cross(Axis(Matrix4x4.Identity, history.Axis), n);
        if (Dot(v,v) <= .1f)
        {
            var abs = Vector3.Abs(n);
            ushort axis = (ushort)(abs.X < abs.Y ? (abs.Z > abs.X ? 0 : 2) : (abs.Z > abs.Y ? 1 : 2));
            history = history with { Axis = axis, U = 0, V = 0, Rolling = history.Rolling with { U = 0, V = 0 } };
            v = Cross(Axis(Matrix4x4.Identity, axis), n);
        }
        v *= ReciprocalRoot(Dot(v,v));
        var u = Cross(n,v);
        center *= inverse;
        bool twist = points.Length > 1;
        if (twist && (history.Flags & 4) != 0)
        {
            float radius = 0;
            foreach (var point in points)
            {
                var d = point.Position - center;
                radius += MathF.Sqrt(Dot(d,d));
            }
            history = history with { Radius = radius * inverse };
            twist = history.Radius >= 1e-6f;
            if (twist) history = history with { Flags = (ushort)(history.Flags & ~4) };
        }
        var a = center - First.Center;
        var b = center - Second.Center;
        float correction = gain * InverseStep;
        var saved = history.Rolling;
        float roll = RollingHistory.Decode(saved.Coefficient) * limit;
        float portion = (1f / steps) * (1f / microsteps);
        if (roll > 0)
        {
            var x = Build(25, u, Damping, RollingHistory.Decode(saved.U) * correction);
            var y = Build(0, v, Damping, RollingHistory.Decode(saved.V) * correction);
            rolling = new(x, y with { Opcode = 25 }, roll * portion);
        }
        var first = RawLinear(a,b,u,history.U*correction);
        var second = RawLinear(a,b,v,history.V*correction);
        var pair = Couple(first, second, twist ? (byte)24 : (byte)23);
        AngularJacobian? spin = null;
        if (twist)
        {
            if (!(history.Radius > 0)) throw new ArgumentException("Expected a positive cached friction radius.");
            var x = MovementArbiter.Rotate(n, First.WorldToCore);
            var y = MovementArbiter.Rotate(-n, Second.WorldToCore);
            var w = Weighted(x, First.Inverse) + Weighted(y, Second.Inverse);
            float mass = Damping / (w.X+w.Y+w.Z + 1.1920928955078125e-7f);
            spin = new(24, x, y, (1f / history.Radius) * mass, history.Spin * correction);
        }
        limit *= portion;
        return new(pair.First, pair.Second, pair.Coupling, limit, spin, twist ? history.Radius : 0);
    }
}
