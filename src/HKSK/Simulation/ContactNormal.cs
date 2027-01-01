using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Atom 25 point. Use a null limit for byte code
/// zero. Supply the world-space point and normal in body order.</summary>
public readonly record struct ContactNormal(Vector3 Position, Vector3 Normal, float Distance,
    bool Disabled = false, float? ImpulseLimit = null, float Coefficient = 0);

/// <summary>Contact properties +0/+4 and the persistent offset at +18.</summary>
public readonly record struct ContactHistory(AngularResult Result, float Offset);

/// <summary>One schema 21, retaining two adjacent impulse and result slots.</summary>
public readonly record struct ContactPair(LinearJacobian First, LinearJacobian Second, float Coupling)
{
    public (JointRow First, JointRow Second) Rows(int a, int b) =>
        (new JointRow(a,b,First) { Coupling = Coupling }, new(a,b,Second));

    // C139A4 and the unrolled C13DA2. Both residuals see the incoming
    // velocities. A fallback leaves the unused row's impulse untouched.
    internal void Apply(ref SolverVelocities a, ref SolverVelocities b, Vector4 ia, Vector4 ib,
        ref AngularImpulse one, ref AngularImpulse two)
    {
        float u = First.Residual(a,b), v = Second.Residual(a,b);
        float x = u * First.Limit + v * Coupling;
        float y = v * Second.Limit + u * Coupling;
        if (x > -one.Total && y > -two.Total)
        {
            First.Add(ref a, ref b, ia, ib, x);
            Second.Add(ref a, ref b, ia, ib, y);
            one = new(one.Total + x);
            two = new(two.Total + y);
        }
        else if (x <= -one.Total && v * Second.Mass > -two.Total)
        {
            y = v * Second.Mass;
            Second.Add(ref a, ref b, ia, ib, y);
            two = new(two.Total + y);
        }
        else
        {
            x = Math.Max(-one.Total, u * First.Mass);
            First.Add(ref a, ref b, ia, ib, x);
            one = new(one.Total + x);
        }
    }
}

public readonly partial record struct AngularConstraint
{
    /// <summary>C246F1. Pass the previous point and the point with
    /// property flag 2 in that order. The first point's cap replaces
    /// its denominator before coupling. The second cap is not read.</summary>
    public ContactPair Pair(ContactNormal first, ContactNormal second,
        ref ContactHistory firstHistory, ref ContactHistory secondHistory)
    {
        // C246A7 skips C246B1 on the second point. C2475A reads the
        // first row's last word even when C246E9 wrote a cap there.
        var a = Contact(first, ref firstHistory);
        var b = Contact(second with { ImpulseLimit = null }, ref secondHistory) with { Linear = second.Normal };
        return Couple(a, b, 21);
    }

    private ContactPair Couple(LinearJacobian a, LinearJacobian b, byte op)
    {
        var n = a.Linear * b.Linear;
        var u = a.First * b.First * new Vector3(First.Inverse.X, First.Inverse.Y, First.Inverse.Z);
        var v = a.Second * b.Second * new Vector3(Second.Inverse.X, Second.Inverse.Y, Second.Inverse.Z);
        var w = (u+v) + (n*First.Inverse.W + n*Second.Inverse.W);
        float cross = w.X+w.Y+w.Z;
        if (op == 21) cross *= .99f;
        float factor = Damping / (a.Limit*b.Limit - cross*cross);
        // C24F87 writes schema 23 before C25142 promotes it to 24.
        var axis = op == 24 ? Packed(a.Linear, 23) : a.Linear;
        return new(a with { Opcode = op, Linear = Packed(axis, op), Limit = factor*b.Limit },
            b with { Opcode = op, Limit = factor*a.Limit }, -(factor*cross));
    }

    /// <summary>C243C0 with default recovery constants, without paired
    /// points or friction. Replace Result with the row export after solving.</summary>
    public LinearJacobian Contact(ContactNormal contact, ref ContactHistory history)
    {
        if (contact.ImpulseLimit < 0) throw new ArgumentOutOfRangeException(nameof(contact));
        float offset = history.Offset;
        float distance = (contact.Disabled ? 1.8446726481523507e19f : contact.Distance) - offset;
        float recovery = Math.Min(-(offset * .05f), Duration);
        float difference = -history.Result.Error - distance;
        offset += recovery;
        distance -= recovery;
        if (difference > 2 * recovery + Duration)
        {
            offset -= difference;
            distance += difference;
        }
        history = history with { Offset = Math.Min(offset, -1.1920928955078125e-7f) };
        return LinearRow(contact.Position - First.Center, contact.Position - Second.Center,
            contact.Normal, -distance * Correction, contact.ImpulseLimit, contact: true);
    }
}
