using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Raw upper float words at atom +18 through +1E. C26D10
/// truncates rather than rounding to nearest or storing IEEE half.</summary>
public readonly record struct RollingHistory(ushort Coefficient, ushort ImpulseSquared, ushort U, ushort V)
{
    public static float Decode(ushort value) => BitConverter.Int32BitsToSingle(value << 16);
    public static ushort Encode(float value) => (ushort)(BitConverter.SingleToUInt32Bits(value) >> 16);
}

/// <summary>C24ACF / C141A3: two angular rows with a joint impulse limit.</summary>
public sealed record RollingFriction(AngularJacobian U, AngularJacobian V, float Limit)
{
    internal AngularImpulse Apply(ref SolverVelocities a, ref SolverVelocities b,
        Vector4 ia, Vector4 ib, AngularImpulse prior)
    {
        float x = Residual(U, a.Angular, b.Angular) * U.Mass;
        float y = Residual(V, a.Angular, b.Angular) * V.Mass;
        float square = x*x + y*y;
        float fraction = square > Limit*Limit ? MathF.Sqrt((Limit*Limit) / square) : 1;
        x *= fraction;
        y *= fraction;
        var left = new Vector3(ia.X, ia.Y, ia.Z);
        var right = new Vector3(ib.X, ib.Y, ib.Z);
        a = a with { Angular = a.Angular + left*x*U.First + left*y*V.First };
        b = b with { Angular = b.Angular + right*x*U.Second + right*y*V.Second };
        return new(prior.Total+x, fraction) { TangentAndSpin = new(prior.TangentAndSpin.X+y, 0) };
    }

    private static float Residual(AngularJacobian row, Vector3 a, Vector3 b)
    {
        var w = row.First*a + row.Second*b;
        return row.Rhs - (w.X+w.Y+w.Z);
    }

    public RollingHistory Export(RollingHistory history, AngularImpulse impulse, SolverVelocities a,
        SolverVelocities b, float duration, int steps)
    {
        float delta = duration * (1f / steps);
        ushort Error(AngularJacobian row)
        {
            var w = row.First*a.SumAngular + row.Second*b.SumAngular;
            return RollingHistory.Encode((delta*row.Rhs - steps*delta*(w.X+w.Y+w.Z)) * impulse.Fraction);
        }
        float x = impulse.Total, y = impulse.TangentAndSpin.X;
        return new(history.Coefficient, RollingHistory.Encode(x*x+y*y), Error(U), Error(V));
    }
}
