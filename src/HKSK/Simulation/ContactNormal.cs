using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Atom 25 independent point. Use a null limit for byte code
/// zero. Supply the world-space point and normal in body order.</summary>
public readonly record struct ContactNormal(Vector3 Position, Vector3 Normal, float Distance,
    bool Disabled = false, float? ImpulseLimit = null);

/// <summary>Contact properties +0/+4 and the persistent offset at +18.</summary>
public readonly record struct ContactHistory(AngularResult Result, float Offset);

public readonly partial record struct AngularConstraint
{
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
