using System.Numerics;

namespace HKSK.Simulation;

/// <summary>BSPSysSimpleColorModifier on ordinary NiPSysData. RGB and
/// alpha have different interval boundaries and zero-width rules.</summary>
public readonly record struct SequenceParticleColor(Vector4 First, Vector4 Middle, Vector4 Last,
    float FadeIn, float FadeOut, float FirstEnd, float MiddleStart, float MiddleEnd, float LastStart)
{
    // 157D420. Even at LastStart the engine evaluates the polynomial;
    // the rounded result need not equal the last key.
    public Vector4 Sample(float ageFraction)
    {
        float left = MiddleStart - FirstEnd, right = LastStart - MiddleEnd;
        Vector4 value;
        if (left != 0 && ageFraction < MiddleStart)
            value = ageFraction < FirstEnd ? First : (Middle - First) * ((ageFraction - FirstEnd) / left) + First;
        else if (right != 0 && ageFraction > MiddleEnd)
            value = ageFraction > LastStart ? Last : (Last - Middle) * ((ageFraction - MiddleEnd) / right) + Middle;
        else value = Middle;

        value.W = FadeOut != 0 && ageFraction > FadeOut
            ? ((ageFraction - FadeOut) / (1 - FadeOut)) * (Last.W - Middle.W) + Middle.W
            : FadeIn != 0 && ageFraction < FadeIn
                ? (Middle.W - First.W) * (ageFraction / FadeIn) + First.W
                : Middle.W;
        return value;
    }
}

/// <summary>BSPSysScaleModifier replaces the size multiplier rather
/// than changing a particle's initial radius.</summary>
public sealed class SequenceParticleScale
{
    private readonly float[] samples;

    public SequenceParticleScale(ReadOnlySpan<float> values)
    {
        if (values.Length < 2) throw new NotSupportedException("Particle scale interpolation requires two samples.");
        samples = values.ToArray();
    }

    // 1003BD0 -> 1007700. MAXSS chooses zero for unordered fractions.
    public float Sample(float ageFraction)
    {
        if (ageFraction >= 1) return samples[^1];
        float position = (samples.Length - 1) * (ageFraction > 0 ? ageFraction : 0);
        int i = (int)position;
        return (samples[i + 1] - samples[i]) * (position - i) + samples[i];
    }
}
