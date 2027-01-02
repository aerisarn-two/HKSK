namespace HKSK.Simulation;

/// <summary>NiParticleInfo +1C (signed progress) and +1E (unsigned count).</summary>
public readonly record struct SequenceAtlasCursor(short Step, ushort Count);

/// <summary>BSPSysSubTexModifier. The current image is independent of
/// the progress counter; skipping several steps advances just one image.</summary>
public readonly record struct SequenceParticleAtlas(float Start, float StartVariation, float End,
    float LoopStart, float LoopVariation, float Count, float CountVariation)
{
    // 1003440. Both random calls happen even with zero variation.
    public SequenceParticle Update(SequenceParticle p, SceneRandom random)
    {
        if (p.Image is not byte image) return p;
        short previous = p.Atlas?.Step ?? -1;
        ushort count = previous == -1
            ? unchecked((ushort)(int)(random.Unit() * CountVariation + Count))
            : p.Atlas!.Value.Count;
        int step = unchecked((int)(long)((p.Age / p.LifeSpan) * count));
        if (step > previous)
        {
            if (previous == -1)
                image = unchecked((byte)(int)((random.Unit() * StartVariation + 0f) + Start));
            else if (image + 1 > End)
                image = unchecked((byte)(int)((random.Unit() * LoopVariation + 0f) + LoopStart));
            else image = unchecked((byte)(image + 1));
            previous = unchecked((short)step);
        }
        return p with { Image = image, Atlas = new(previous, count) };
    }
}
