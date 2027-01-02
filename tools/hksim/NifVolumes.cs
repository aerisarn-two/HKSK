using System.Numerics;
using HKSK.Simulation;
using NIFSharp;
using static ParticleProbe;
using Field = HKSK.Simulation.SequenceScalarField;

/// <summary>One CRT stream shared by initializers and update modifiers in scene order.</summary>
internal sealed class NifParticleDraws(int[] values)
{
    internal int Cursor { get; private set; }
    internal int Draw() => Cursor < values.Length ? values[Cursor++] : throw new InvalidDataException("Exhausted volumeDraws.");
    internal int[] Since(int first) => values[first..Cursor];
}

/// <summary>Volume births and integrated volume or mesh particle systems.</summary>
internal sealed class NifVolumes
{
    private sealed record Slot(SequenceVolume? Shape, Vector3 Dimensions, int? Origin, SequenceBirthSettings Settings,
        SequenceParticleEmitter Emitter, SequenceParticleBatch Batch, NifEmissionMesh? Mesh);
    private readonly Dictionary<int, Slot> slots = [];
    private readonly NifWorld worlds;
    private readonly NifParticleLife? life;
    private readonly NifParticleDraws draws;
    internal List<object> Source { get; } = [];

    internal NifVolumes(NifScene scene, NifWorld world, NifParticleDraws volumeDraws, NifParticleLife? particleLife)
    {
        life = particleLife;
        worlds = world;
        draws = volumeDraws;
        var model = scene.TransformModel!;
        HashSet<int> systems = [];
        foreach (var target in scene.Emitters)
        {
            var emitter = model.Blocks[target.Selected];
            if (emitter.Name == "NiPSysMeshEmitter" && life == null) continue;
            if (!systems.Add(target.Object))
                throw new NotSupportedException("Volume probe needs one emitter controller per system.");
            var system = model.Blocks[target.Object];
            var data = model.GetRef(system, "Data") ?? throw new InvalidDataException("Missing particle data.");
            var node = model.GetRef(emitter, "Emitter Object");
            int? origin = node == null ? null : model.IndexOf(node);
            float F(string key) => model.FindItem(emitter, key)?.Value.ToFloat()
                ?? throw new InvalidDataException($"Missing {emitter.Name}.{key}.");
            SequenceVolume? shape = emitter.Name switch
            {
                "NiPSysMeshEmitter" => null,
                "NiPSysBoxEmitter" => SequenceVolume.Box,
                "NiPSysSphereEmitter" => SequenceVolume.Sphere,
                "NiPSysCylinderEmitter" => SequenceVolume.Cylinder,
                _ => throw new NotSupportedException($"Unsupported volume emitter {emitter.Name}.")
            };
            Vector3 dimensions = shape switch
            {
                null => default,
                SequenceVolume.Box => new(F("Width"), F("Height"), F("Depth")),
                SequenceVolume.Cylinder => new(F("Radius"), F("Height"), 0),
                _ => new(F("Radius"), 0, 0)
            };
            var color = model.FindItem(emitter, "Initial Color")!.Value.Get<NifColor4>();
            SequenceBirthSettings settings = new(F("Speed"), F("Speed Variation"), F("Declination"),
                F("Declination Variation"), F("Planar Angle"), F("Planar Angle Variation"),
                new(color.R, color.G, color.B, color.A), F("Initial Radius"), F("Radius Variation"),
                target.LifeSpan, F("Life Span Variation"));
            // F139FB and F13AF9 allocate these two arrays even when the
            // serialized flags are clear. Color and texture remain optional.
            var channels = SequenceParticleChannels.Radius | SequenceParticleChannels.Size;
            if (model.GetUInt(data, "Has Vertex Colors") != 0) channels |= SequenceParticleChannels.Color;
            if (model.GetUInt(data, "Has Texture Indices") != 0) channels |= SequenceParticleChannels.Image;
            ushort capacity = checked((ushort)model.GetUInt(data, "BS Max Vertices"));
            if (capacity == 0 || model.GetUInt(data, "Has Vertices") == 0)
                throw new NotSupportedException("Volume probe needs particle positions.");
            ushort active = checked((ushort)model.GetUInt(data, "Num Active"));
            uint imageCount = model.GetUInt(data, "Num Subtexture Offsets");
            var batch = new SequenceParticleBatch(capacity, active, channels, imageCount);
            var simulation = life?.Bind(model, target, data, batch);
            if (shape == null && simulation == null) continue;
            var mesh = shape == null ? new NifEmissionMesh(model, emitter) : null;
            slots.Add(target.Controller, new(shape, dimensions, origin, settings, new(), batch, mesh));
            Source.Add(new { target.Controller, shape = shape?.ToString() ?? "Mesh", capacity, active, imageCount,
                channels = (int)channels, simulation, mesh = mesh?.Source,
                origin, originFlags = node == null ? 0u : model.GetUInt(node, "Flags"),
                settings = Settings(settings), dimensions = Words(dimensions.X, dimensions.Y, dimensions.Z) });
        }
    }

    internal object? Visit(NifEmitter target, NifScalarWrites scalars, List<SequenceEmission> requests)
    {
        if (!slots.TryGetValue(target.Controller, out var slot)) return null;
        var relative = SequenceEmissionVolume.RelativeTo(worlds.Current(target.Object),
            slot.Origin is int origin ? worlds.Current(origin) : null);
        ISequenceEmissionSource volume = slot.Mesh is { } mesh ? mesh.Resolve(worlds, worlds.Current(target.Object))
            : new SequenceEmissionVolume(slot.Shape!.Value, slot.Dimensions, relative);
        var s = slot.Settings;
        float Read(Field field, float saved) => scalars.Current(target.Selected, field, saved);
        var settings = s with
        {
            Speed = Read(Field.Speed, s.Speed), Declination = Read(Field.Declination, s.Declination),
            PlanarAngle = Read(Field.PlanarAngle, s.PlanarAngle), Radius = Read(Field.InitialRadius, s.Radius),
            LifeSpan = Read(Field.LifeSpan, s.LifeSpan)
        };
        int first = draws.Cursor;
        List<object> particles = [];
        int count, start;
        if (life?.BeforeEmission(target.Object, scalars) is { } system)
        {
            int previous = system.Pending.Length;
            foreach (var request in requests)
                system.Emit(slot.Emitter, request, settings, volume, life.Budget, draws.Draw);
            foreach (var p in system.Pending[previous..]) particles.Add(Record(p));
            count = system.Pending.Length;
            start = system.First;
        }
        else
        {
            foreach (var request in requests)
                slot.Emitter.Emit(request, settings, volume, slot.Batch, 1, 1, draws.Draw, p => particles.Add(Record(p)));
            count = slot.Batch.Count;
            start = slot.Batch.First;
        }
        return new { count, first = start, slot.Emitter.Remainder, draws = draws.Since(first),
            relative = slot.Mesh == null ? NifTransformWrites.Raw(relative) : null, settings = Settings(settings), particles };
    }
}
