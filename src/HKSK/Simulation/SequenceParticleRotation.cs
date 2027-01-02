using System.Numerics;
using static HKSK.Simulation.SequenceParticleEmitter;

namespace HKSK.Simulation;

public readonly record struct SequenceParticleSpin(float Angle, float Speed)
{
    // FB8C80. Negative angles are left alone. Five turns is a separate
    // rounded constant; angles above it reset instead of wrapping.
    public SequenceParticleSpin Advance(float elapsed)
    {
        float angle = Speed * (elapsed > 0 ? elapsed : 0) + Angle;
        if (angle > 5 * MathF.Tau) angle = 0;
        else while (angle > MathF.Tau) angle -= MathF.Tau;
        return new(angle, Speed);
    }
}

public readonly record struct SequenceParticleRotation(float Speed, float SpeedVariation, float Angle,
    float AngleVariation, Vector3 Axis, bool RandomAxis, bool RandomSign)
{
    // F999C0 -> FB8D60 runs between successive emitter reservations.
    // Axis and angle storage are tested independently before drawing.
    public SequenceParticle Initialize(SequenceParticle particle, SequenceParticleChannels channels, Func<int> random)
    {
        int Draw() => CheckedDraw(random);
        float Signed() => Draw() * (2 * Unit) - 1;
        if (channels.HasFlag(SequenceParticleChannels.Axis))
        {
            var axis = Axis;
            if (RandomAxis)
            {
                float z = RandomDirection(Draw(), half: true).Cos;
                float r = MathF.Sqrt(1 - z * z);
                var azimuth = RandomDirection(Draw());
                axis = new(r * azimuth.Sin, azimuth.Cos * r, z);
            }
            particle = particle with { Axis = axis };
        }
        if (channels.HasFlag(SequenceParticleChannels.Spin))
        {
            float angle = Signed() * AngleVariation + Angle;
            float speed = Signed() * SpeedVariation + Speed;
            if (RandomSign && Draw() * Unit <= .5f) speed = -speed;
            particle = particle with { Spin = new(angle, speed) };
        }
        return particle;
    }
}
