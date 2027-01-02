using System.Numerics;

namespace HKSK.Simulation;

/// <summary>BSPSysInheritVelocityModifier. New particles use the velocity
/// cached by the preceding slot-37 pass, including across held updates.</summary>
public sealed class SequenceInheritedVelocity(float chance, float multiplier, float variation)
{
    public float Chance { get; } = chance;
    public float Multiplier { get; } = multiplier;
    public float Variation { get; } = variation;
    public float Time { get; private set; } = float.MaxValue;
    public Vector3 Position { get; private set; }
    public Vector3 Velocity { get; private set; }

    // FC0100 leaves +38 untouched. The next distinct timestamp seeds
    // position before it can contribute to another velocity.
    public void Reset()
    {
        Time = float.MaxValue;
        Velocity = Vector3.Zero;
    }

    // FBFFA0 reads world translation even when the particle system is
    // in local space. Equal timestamps preserve both cached vectors.
    public void Update(float time, Vector3? source)
    {
        if (source is not Vector3 position || Time == time) return;
        if (Time != float.MaxValue) Velocity = (position - Position) * (1 / (time - Time));
        Position = position;
        Time = time;
    }

    // FC0050 uses the global scene stream, not the emitter's CRT stream.
    public SequenceParticle Initialize(SequenceParticle p, SceneRandom random)
    {
        if (random.Unit() * 100 >= Chance) return p;
        float spread = Multiplier * Variation;
        float lower = Math.Clamp(Multiplier - spread, 0, float.MaxValue);
        float upper = Multiplier + spread;
        float factor = random.Unit() * (upper - lower) + lower;
        return p with { Velocity = Velocity * factor + p.Velocity };
    }
}
