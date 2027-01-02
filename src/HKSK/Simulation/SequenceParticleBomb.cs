using System.Numerics;

namespace HKSK.Simulation;

public enum SequenceBombDecay { None, Linear, Exponential }
public enum SequenceBombSymmetry { Spherical, Cylindrical, Planar }

public readonly record struct SequenceParticleBomb(Vector3 Axis, float Decay, float DeltaV,
    SequenceBombDecay DecayType, SequenceBombSymmetry Symmetry)
{
    public SequenceBombField Resolve(SceneLocal system, SceneLocal? world)
    {
        if (world == null) return new(this, Vector3.Zero, Axis);
        var relative = SequenceEmissionVolume.RelativeTo(system, world);
        var direction = SequenceWorld.Rotate(relative.Rigid, Axis);
        return new(this, relative.Rigid.Translation, SequenceWorld.Normalize(direction, out _));
    }
}

public readonly record struct SequenceBombField(SequenceParticleBomb Settings, Vector3 Origin, Vector3 Direction)
    : ISequenceParticleForce
{
    public SequenceParticleModifier Kind => SequenceParticleModifier.Bomb;

    // FA71B0 checks full distance before selecting the symmetry-specific
    // direction and distance. Exponential decay also has a hard cutoff.
    public void Apply(Span<SequenceParticle> active, float time, Func<int>? draw)
    {
        static float Length(Vector3 v) => MathF.Sqrt(v.Y*v.Y + v.X*v.X + v.Z*v.Z);
        foreach (ref var p in active)
        {
            if (!(time > p.Born)) continue;
            var offset = p.Position - Origin;
            float distance = Length(offset);
            if (Settings.DecayType != SequenceBombDecay.None && distance > Settings.Decay) continue;
            var axis = Direction;
            float projection = offset.X*axis.X + axis.Y*offset.Y + axis.Z*offset.Z;
            switch (Settings.Symmetry)
            {
                case SequenceBombSymmetry.Spherical:
                    // FA76D7 has no coincident-point guard.
                    axis = offset * (1 / distance);
                    break;
                case SequenceBombSymmetry.Cylindrical:
                    axis = axis * -projection + offset;
                    distance = Length(axis);
                    if (distance > 0) axis *= 1 / distance;
                    break;
                case SequenceBombSymmetry.Planar:
                    distance = MathF.Abs(projection);
                    if (projection < 0) axis = -axis;
                    break;
                default: throw new NotSupportedException($"Unsupported bomb symmetry {Settings.Symmetry}.");
            }
            float factor = Settings.DecayType switch
            {
                SequenceBombDecay.None => 1,
                SequenceBombDecay.Linear => (Settings.Decay - distance) / Settings.Decay,
                SequenceBombDecay.Exponential => MathF.Exp((-1 / Settings.Decay) * distance),
                _ => throw new NotSupportedException($"Unsupported bomb decay {Settings.DecayType}.")
            };
            p = p with { Velocity = axis * (factor * Settings.DeltaV * (time - p.Born)) + p.Velocity };
        }
    }
}
