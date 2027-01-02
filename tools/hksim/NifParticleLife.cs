using HKSK.Simulation;
using NIFSharp;
using static ParticleProbe;
using Kind = HKSK.Simulation.SequenceParticleModifier;

/// <summary>Bind only complete modifier lists. Each unbound system keeps
/// its previous probe boundary and reports the missing operation.</summary>
internal sealed class NifParticleLife(NifHierarchy hierarchy, NifBounds bounds)
{
    private sealed record Slot(SequenceParticleSystem System, Kind[] Modifiers);
    private readonly Dictionary<int, Slot> slots = [];
    internal SequenceParticleBudget Budget { get; } = new();
    internal List<object> Excluded { get; } = [];
    internal SequenceParticleSystem? Find(int id) => slots.GetValueOrDefault(id)?.System;

    internal object? Bind(NifModel model, NifEmitter target, NifItem data, SequenceParticleBatch batch)
    {
        object? Exclude(string reason)
        {
            Excluded.Add(new { target.Object, reason });
            return null;
        }
        if (data.Name != "NiPSysData" || batch.Active != 0) return Exclude(data.Name + " or initial occupancy");
        Dictionary<Kind, NifItem> byKind = [];
        List<Kind> order = [];
        foreach (var m in target.Items)
        {
            Kind? kind = m.Type switch
            {
                "NiPSysAgeDeathModifier" => Kind.AgeDeath,
                "BSPSysLODModifier" => Kind.Lod,
                "NiPSysBoxEmitter" or "NiPSysSphereEmitter" or "NiPSysCylinderEmitter" => Kind.Emitter,
                "NiPSysSpawnModifier" => Kind.Spawn,
                "BSPSysSimpleColorModifier" => Kind.SimpleColor,
                "BSPSysScaleModifier" => Kind.Scale,
                "NiPSysPositionModifier" => Kind.Position,
                "NiPSysBoundUpdateModifier" => Kind.BoundUpdate,
                _ => null
            };
            if (kind == null) return Exclude(m.Type);
            var item = model.Blocks[m.Block];
            if (model.GetUInt(item, "Active") == 0 || !byKind.TryAdd(kind.Value, item))
                return Exclude($"Inactive or repeated {m.Type}");
            if (kind == Kind.AgeDeath && model.GetUInt(item, "Spawn on Death") != 0)
                return Exclude("Spawn on Death");
            order.Add(kind.Value);
        }
        if (!byKind.TryGetValue(Kind.BoundUpdate, out var bound) || !byKind.TryGetValue(Kind.Lod, out var lod))
            return Exclude("Missing bound or LOD modifier");
        float F(string key) => model.FindItem(lod, key)?.Value.ToFloat()
            ?? throw new InvalidDataException($"Missing LOD parameter {key}.");
        SequenceParticleLod settings = new(F("LOD Begin Distance"), F("LOD End Distance"), F("End Emit Scale"), F("End Size"));
        short skip = unchecked((short)model.GetUInt(bound, "Update Skip"));
        var scales = byKind.TryGetValue(Kind.Scale, out var scale) ? NifParticleAppearance.Scales(model, scale) : null;
        SequenceParticleColor? curve = byKind.TryGetValue(Kind.SimpleColor, out var colors)
            ? NifParticleAppearance.Color(model, colors) : null;
        var system = new SequenceParticleSystem(batch.Capacity, batch.Channels, batch.ImageCount, skip, bounds.Model(target.Object))
        {
            Lod = settings, ColorCurve = curve, SizeCurve = scales == null ? null : new(scales)
        };
        slots.Add(target.Object, new(system, [.. order]));
        return new { skip, order, lod = Words(settings.Begin, settings.End, settings.Emission, settings.Radius),
            colors = curve is { } c ? NifParticleAppearance.Raw(c) : null, scales = scales == null ? null : Words(scales) };
    }

    internal object? Update(int id, float time, bool published)
    {
        if (!slots.TryGetValue(id, out var slot)) return null;
        var system = slot.System;
        int visited = 0;
        if (published)
        {
            visited = system.Update(time, slot.Modifiers, Budget, new(0, true));
            bounds.SetParticleModel(id, system.Bound);
            if (system.BoundPresenceChanged) hierarchy.MarkParticleBoundTransition(id);
        }
        return new { visited, system.First, pending = system.Pending.Length, bound = NifBounds.Raw(system.Bound),
            dataBound = NifBounds.Raw(system.DataBound), system.UpdateSkip, system.Cursor,
            history = system.History.ToArray().Select(NifBounds.Raw).ToArray(),
            active = system.Active.ToArray().Select(Record).ToArray() };
    }
}
