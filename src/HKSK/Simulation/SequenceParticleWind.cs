using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Inputs to the scene-wide wind publication at FD8DD0.</summary>
public readonly record struct SequenceWind(float Speed, float Angle)
{
    public Vector3 Resolve()
    {
        var (sin, cos) = AnimationTweener.SinCos(Angle);
        float magnitude = Speed * 100;
        return new(-sin * magnitude, cos * magnitude, 0);
    }
}

public readonly record struct SequenceParticleWind(float Strength, Vector3 Wind) : ISequenceParticleForce
{
    public SequenceParticleModifier Kind => SequenceParticleModifier.Wind;

    // FD8E40 uses the published vector directly regardless of system orientation.
    public void Apply(Span<SequenceParticle> active, float time, Func<int>? draw)
    {
        foreach (ref var p in active)
        {
            float dt = time - p.Born;
            float factor = (dt > 0 ? dt : 0) * Strength;
            p = p with { Velocity = Wind * factor + p.Velocity };
        }
    }
}
