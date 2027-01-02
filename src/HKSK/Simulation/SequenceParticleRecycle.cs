using System.Numerics;

namespace HKSK.Simulation;

/// <summary>BSPSysRecycleBoundModifier (FBF350). The linked object's
/// world transform is read directly, even for local-space particles.</summary>
public readonly record struct SequenceParticleRecycle(Vector3 Offset, Vector3 Extent, SceneLocal? World)
    : ISequenceParticleField
{
    public SequenceParticleModifier Kind => SequenceParticleModifier.Recycle;

    public void Apply(Span<SequenceParticle> active, float time, Func<int>? draw)
    {
        if (World is not { } world || active.IsEmpty) return;
        var r = world.Rigid;
        // The offset is rotated without scale. The two inverse translations
        // round separately from the point products.
        var origin = SequenceWorld.Rotate(r, Offset) + r.Translation;
        var inverse = Matrix4x4.Transpose(r);
        float scale = 1 / world.Scale;
        var shift = SequenceWorld.Rotate(inverse, -origin) * scale;
        static float Wrap(float v, float extent) => (v % extent + extent) % extent;
        foreach (ref var p in active)
        {
            var local = SequenceWorld.Rotate(inverse, p.Position) * scale + shift;
            var wrapped = new Vector3(Wrap(local.X, Extent.X), Wrap(local.Y, Extent.Y), Wrap(local.Z, Extent.Z));
            p = p with { Position = SequenceWorld.Rotate(r, wrapped) * world.Scale + origin };
        }
    }
}
