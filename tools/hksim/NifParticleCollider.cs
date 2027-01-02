using System.Numerics;
using HKSK.Simulation;
using NIFSharp;
using static ParticleProbe;

/// <summary>One saved collider and its live object reference. A null
/// dimension pair distinguishes a sphere from a planar collider.</summary>
internal sealed record NifParticleCollider(int Origin, uint Flags, float Bounce, bool Die, float Radius,
    Vector2? Dimensions = null, Vector3 X = default, Vector3 Y = default)
{
    internal SequenceParticleSpawn? Spawn { get; init; }

    internal static SequenceParticleSpawn? Spawner(NifModel model, NifItem item, string flag)
    {
        if (model.GetUInt(item, flag) == 0 || model.GetRef(item, "Spawn Modifier") is not { } link) return null;
        if (link.Name != "NiPSysSpawnModifier") throw new NotSupportedException($"Spawn callback {link.Name}.");
        return new(checked((ushort)model.GetUInt(link, "Num Spawn Generations")),
            model.FindItem(link, "Percentage Spawned")?.Value.ToFloat()
                ?? throw new InvalidDataException("Missing spawn probability."));
    }

    internal static NifParticleCollider Read(NifModel model, NifItem item, int origin)
    {
        NifItem Field(string key) => model.FindItem(item, key) ?? throw new InvalidDataException($"Missing {item.Name}.{key}.");
        float F(string key) => Field(key).Value.ToFloat();
        Vector3 V(string key) => Field(key).Value.Get<NifVector3>().ToNumerics();
        uint flags = model.GetUInt(model.Blocks[origin], "Flags");
        bool die = model.GetUInt(item, "Die on Collide") != 0;
        NifParticleCollider result = item.Name switch
        {
            "NiPSysSphericalCollider" => new(origin, flags, F("Bounce"), die, F("Radius")),
            "NiPSysPlanarCollider" => new(origin, flags, F("Bounce"), die, 0,
                new(F("Width"), F("Height")), V("X Axis"), V("Y Axis")),
            _ => throw new NotSupportedException($"Unsupported collider {item.Name}.")
        };
        return result with { Spawn = Spawner(model, item, "Spawn on Collide") };
    }

    internal SequenceParticleCollider Resolve(SceneLocal system, SceneLocal world)
    {
        var relative = SequenceEmissionVolume.RelativeTo(system, world);
        SequenceParticleCollider collider = Dimensions is { } d ? new SequenceParticlePlane(relative, X, Y, d.X, d.Y, Bounce, Die)
            : new SequenceParticleSphere(relative.Rigid.Translation, Radius * relative.Scale, Bounce, Die);
        return collider with { Spawn = Spawn };
    }

    internal object Source(int[]? world = null) => new
    {
        Origin, Flags, world, Die, Spawn, bounce = BitConverter.SingleToInt32Bits(Bounce),
        values = Dimensions is { } d ? Words(d.X, d.Y, X.X, X.Y, X.Z, Y.X, Y.Y, Y.Z) : Words(Radius)
    };

    internal static object Impact(SequenceParticleImpact h) => new
    {
        h.Particle, h.Collider, h.Die, hit = Words(h.Position.X, h.Position.Y, h.Position.Z, h.Time),
        velocity = Words(h.Velocity.X, h.Velocity.Y, h.Velocity.Z)
    };
}
