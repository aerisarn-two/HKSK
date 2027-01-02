using System.Numerics;

namespace HKSK.Simulation;

public readonly record struct SequenceParticleDrag(Vector3 Axis, float Percentage, float Range, float Falloff)
{
    public SequenceDragField Resolve(SceneLocal system, SceneLocal world)
    {
        var relative = SequenceEmissionVolume.RelativeTo(system, world);
        var direction = SequenceWorld.Rotate(relative.Rigid, Axis);
        return new(this, relative.Rigid.Translation, SequenceWorld.Normalize(direction, out _));
    }
}

public readonly record struct SequenceDragField(SequenceParticleDrag Settings, Vector3 Origin, Vector3 Direction)
    : ISequenceParticleForce
{
    public SequenceParticleModifier Kind => SequenceParticleModifier.Drag;

    // FACBF0. Falloff is an outer radius, not an additional distance.
    // The projection divides by the *rounded* normalized axis length squared.
    public void Apply(Span<SequenceParticle> active, float time, Func<int>? draw)
    {
        if (Settings.Percentage <= 0 || active.IsEmpty) return;
        const float rate = 30.000028610229492f; // +1A62DF8
        var axis = Direction;
        float inverse = -1 / (axis.Y*axis.Y + axis.X*axis.X + axis.Z*axis.Z);
        foreach (ref var p in active)
        {
            var d = p.Position - Origin;
            float distance = MathF.Sqrt(d.Y*d.Y + d.X*d.X + d.Z*d.Z);
            float percent = Settings.Percentage;
            if (distance > Settings.Range)
            {
                if (distance >= Settings.Falloff) continue;
                percent *= 1 - (distance - Settings.Range) / (Settings.Falloff - Settings.Range);
            }
            float dt = time - p.Born;
            float weight = (dt > 0 ? dt : 0) * percent * rate;
            var v = p.Velocity;
            float projection = (axis.Y*v.Y + v.X*axis.X + axis.Z*v.Z) * inverse;
            if (!(weight > 1)) projection *= weight;
            p = p with { Velocity = axis * projection + v };
        }
    }
}
