using System.Numerics;

namespace HKSK.Simulation;

public enum SequenceGravityType { Planar, Spherical }

/// <summary>One NiPSysGravityModifier. Its local axis and relative origin
/// are resolved at the particle system visit, not at the end of the frame.</summary>
public readonly record struct SequenceParticleGravity(Vector3 Axis, float Decay, float Strength,
    SequenceGravityType Type, float Turbulence, float TurbulenceScale, bool WorldAligned)
{
    public SequenceGravityField Resolve(SceneLocal system, SceneLocal world, SceneLocal local)
    {
        var relative = SequenceEmissionVolume.RelativeTo(system, world);
        var direction = SequenceWorld.Rotate(WorldAligned ? local.Rigid : relative.Rigid, Axis);
        return new(this, relative.Rigid.Translation, SequenceGravityField.Normalize(direction, out _));
    }
}

public readonly record struct SequenceGravityField(SequenceParticleGravity Settings, Vector3 Origin, Vector3 Direction)
{
    // 2B6540 / 6C2D40 normalize by a single rounded reciprocal.
    internal static Vector3 Normalize(Vector3 v, out float distance)
    {
        distance = MathF.Sqrt(v.X*v.X + v.Y*v.Y + v.Z*v.Z);
        if (distance > 1e-6f) return v * (1 / distance);
        distance = 0;
        return Vector3.Zero;
    }

    // F9C7E0. Turbulent branches draw even at zero elapsed time and
    // multiply by elapsed *after* adding turbulence to acceleration.
    public void Apply(Span<SequenceParticle> active, float time, Func<int>? draw)
    {
        if (active.IsEmpty) return;
        var g = Settings;
        float strength = g.Strength * 1.6f;
        float amplitude = g.Turbulence * g.TurbulenceScale * 500;
        float Noise() => (SequenceParticleEmitter.CheckedDraw(draw ??
            throw new InvalidOperationException("Gravity turbulence needs CRT draws.")) *
            (2 * SequenceParticleEmitter.Unit) - 1) * amplitude;
        foreach (ref var p in active)
        {
            float elapsed = time - p.Born;
            if (!(elapsed > 0)) elapsed = 0;
            var delta = Origin - p.Position;
            var axis = Direction;
            float acceleration = strength;
            switch (g.Type)
            {
                case SequenceGravityType.Planar:
                    if (g.Decay != 0)
                    {
                        float projection = delta.Y * axis.Y + delta.X * axis.X + delta.Z * axis.Z;
                        acceleration *= MathF.Exp(-MathF.Abs(projection) * g.Decay);
                    }
                    break;
                case SequenceGravityType.Spherical:
                    var radial = Normalize(delta, out float distance);
                    if (g.Decay != 0) acceleration *= MathF.Exp(-(distance * g.Decay));
                    // F9CFC2 uses the normalized modifier axis in the
                    // combined branch, despite computing radial distance.
                    if (g.Decay == 0 || g.Turbulence == 0) axis = radial;
                    break;
                default: throw new NotSupportedException($"Unsupported particle gravity {g.Type}.");
            }
            var impulse = g.Turbulence == 0 ? axis * (elapsed * acceleration) :
                (axis * acceleration + new Vector3(Noise(), Noise(), Noise())) * elapsed;
            p = p with { Velocity = impulse + p.Velocity };
        }
    }
}
