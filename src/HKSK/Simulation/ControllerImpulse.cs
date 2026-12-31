using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Controller +A0 and +220. OnGround adds Rate times the remaining
/// time to velocity. The timer advances once per executed frame.</summary>
public readonly record struct ControllerImpulse
{
    public Vector3 Rate { get; }
    public float Time { get; }

    private ControllerImpulse(Vector3 rate, float time) => (Rate, Time) = (rate, time);

    /// <summary>1065F50. Compare rates, not input speeds or remaining effects.
    /// A tie does not refresh the existing timer.</summary>
    public ControllerImpulse Offer(Vector3 gameVelocity, float duration)
    {
        if (!(duration > 0) || !float.IsFinite(duration))
            throw new ArgumentOutOfRangeException(nameof(duration));
        var rate = gameVelocity * CharacterJump.ToHavok * (1 / duration);
        float square = RagdollMapper.Dot(rate, rate);
        if (!float.IsFinite(square)) throw new InvalidDataException("Invalid controller impulse.");
        return square > RagdollMapper.Dot(Rate, Rate) ? new(rate, duration) : this;
    }

    internal ControllerImpulse Advance(float delta) => Time > delta ? new(Rate, Time - delta) : default;
}
