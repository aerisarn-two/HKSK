using HKSK.Simulation;
using NIFSharp;
using static ParticleProbe;
using Kind = HKSK.Simulation.SequenceParticleModifier;

/// <summary>Bind only complete modifier lists. Each unbound system keeps
/// its previous probe boundary and reports the missing operation.</summary>
internal sealed class NifParticleLife(NifHierarchy hierarchy, NifBounds bounds, NifWorld world,
    NifParticleDraws draws, NifBoolWrites? targets, SceneRandom? random, SequenceWind[]? wind, bool lighting)
{
    private sealed record FieldSlot(int Index, object Source,
        Func<NifScalarWrites, ISequenceParticleField> Resolve);
    private sealed record Slot(SequenceParticleSystem System, Kind[] Modifiers, (int Block, bool Active)[] Gates,
        int? RotationBlock, FieldSlot[] Fields,
        int? InheritObject, NifParticleCollider[]? Colliders, SequenceParticleShaderFlags? Shader);
    private readonly Dictionary<int, Slot> slots = [];
    internal SequenceParticleBudget Budget { get; } = new();
    internal List<object> Excluded { get; } = [];
    internal List<object> WindTrace { get; } = [];
    internal List<object> BudgetTrace { get; } = [];
    internal List<object> LightingTrace { get; } = [];
    private readonly SequenceParticleLighting<int> queue = new();
    private int firstLight;
    private SequenceReplay.ParticleContext? context;
    private uint before;
    private System.Numerics.Vector3 currentWind;

    internal void BeginFrame(int frame, SequenceReplay.ParticleContext? inputContext)
    {
        context = inputContext;
        if (context != null && slots.Count != 0)
        {
            Budget.Add(context.External);
            before = Budget.Total;
            if (context.Limit is uint limit) Budget.Reset(limit);
        }
        if (wind == null || !HasWind) return;
        var input = wind[frame];
        currentWind = input.Resolve();
        WindTrace.Add(WindSettings(input, currentWind));
    }

    internal void EndFrame()
    {
        if (context != null && slots.Count != 0)
            BudgetTrace.Add(new { context.Limit, context.External, before, Budget.Factor, after = Budget.Total });
        if (lighting && slots.Count != 0)
        {
            LightingTrace.Add(new { queued = queue.Pending.Skip(firstLight).ToArray(), queue.Capacity });
            firstLight = queue.Pending.Count;
        }
    }

    private bool HasWind { get; set; }
    internal SequenceParticleSystem? Find(int id) => slots.GetValueOrDefault(id)?.System;

    internal SequenceParticleSystem? BeforeEmission(int id, NifScalarWrites scalars)
    {
        if (!slots.TryGetValue(id, out var slot)) return null;
        if (slot.RotationBlock is int block && slot.System.Rotation is { } rotation)
            slot.System.Rotation = rotation with
            {
                Speed = scalars.Current(block, SequenceScalarField.InitialRotationSpeed, rotation.Speed)
            };
        return slot.System;
    }

    internal object? Bind(NifModel model, NifEmitter target, NifItem data, SequenceParticleBatch batch)
    {
        object? Exclude(string reason)
        {
            Excluded.Add(new { target.Object, reason });
            return null;
        }
        if (data.Name is not ("NiPSysData" or "BSStripPSysData") || batch.Active != 0)
            return Exclude(data.Name + " or initial occupancy");
        Dictionary<Kind, NifItem> byKind = [];
        List<Kind> order = [];
        List<(int Block, bool Active)> gates = [];
        List<FieldSlot> fields = [];
        foreach (var m in target.Items)
        {
            Kind? kind = m.Type switch
            {
                "NiPSysAgeDeathModifier" => Kind.AgeDeath,
                "BSPSysLODModifier" => Kind.Lod,
                "NiPSysBoxEmitter" or "NiPSysSphereEmitter" or "NiPSysCylinderEmitter" or "NiPSysMeshEmitter" => Kind.Emitter,
                "NiPSysSpawnModifier" => Kind.Spawn,
                "BSPSysSimpleColorModifier" => Kind.SimpleColor,
                "BSPSysScaleModifier" => Kind.Scale,
                "NiPSysRotationModifier" => Kind.Rotation,
                "BSPSysSubTexModifier" => Kind.SubTexture,
                "NiPSysGravityModifier" => Kind.Gravity,
                "NiPSysDragModifier" => Kind.Drag,
                "NiPSysBombModifier" => Kind.Bomb,
                "BSPSysInheritVelocityModifier" => Kind.InheritVelocity,
                "BSPSysRecycleBoundModifier" => Kind.Recycle,
                "BSWindModifier" => Kind.Wind,
                "NiPSysColliderManager" => Kind.ColliderManager,
                "NiPSysPositionModifier" => Kind.Position,
                "NiPSysBoundUpdateModifier" => Kind.BoundUpdate,
                "BSPSysStripUpdateModifier" => Kind.StripUpdate,
                _ => null
            };
            if (kind == null) return Exclude(m.Type);
            var item = model.Blocks[m.Block];
            bool active = model.GetUInt(item, "Active") != 0;
            gates.Add((m.Block, active));
            if (kind == Kind.Wind)
            {
                if (wind == null) return Exclude("Missing wind");
                if (targets == null) return Exclude("Wind requires writeBools");
                float strength = model.FindItem(item, "Strength")?.Value.ToFloat()
                    ?? throw new InvalidDataException("Missing wind strength.");
                fields.Add(new(order.Count,
                    new { m.Block, origin = -1, active, settings = Words(strength) },
                    _ => new SequenceParticleWind(strength, currentWind)));
            }
            else if (kind is Kind.Gravity or Kind.Drag or Kind.Bomb or Kind.Recycle)
            {
                if (kind != Kind.Gravity && targets == null) return Exclude($"{kind} requires writeBools");
                var node = model.GetRef(item, kind == Kind.Recycle ? "Bound Object" : $"{kind} Object");
                int origin = node == null ? -1 : model.IndexOf(node);
                if (node == null ? kind is not (Kind.Bomb or Kind.Recycle) : !hierarchy.AvObjects.Contains(origin))
                    return Exclude($"Missing {kind} object");
                uint flags = node == null ? 0 : model.GetUInt(node, "Flags");
                NifItem Field(string key) => model.FindItem(item, key) ?? throw new InvalidDataException($"Missing {kind} {key}.");
                float Value(string key) => Field(key).Value.ToFloat();
                System.Numerics.Vector3 Vector(string key) => Field(key).Value.Get<NifVector3>().ToNumerics();
                object Source(object settings) => new { m.Block, origin, flags, settings, active };
                if (kind == Kind.Recycle)
                {
                    SequenceParticleRecycle recycle = new(Vector("Bound Offset"), Vector("Bound Extent"), null);
                    fields.Add(new(order.Count, Source(RecycleSettings(recycle)), _ =>
                        recycle with { World = origin < 0 ? null : world.Current(origin) }));
                }
                else if (kind == Kind.Gravity)
                {
                    var type = (SequenceGravityType)model.GetUInt(item, "Force Type");
                    if (!Enum.IsDefined(type)) return Exclude($"Gravity force {type}");
                    SequenceParticleGravity saved = new(Vector("Gravity Axis"), Value("Decay"), Value("Strength"), type,
                        Value("Turbulence"), Value("Turbulence Scale"), model.GetUInt(item, "World Aligned") != 0);
                    fields.Add(new(order.Count, Source(GravitySettings(saved)), scalars =>
                    {
                        var g = saved with { Strength = scalars.Current(m.Block, SequenceScalarField.GravityStrength, saved.Strength) };
                        return g.Resolve(world.Current(target.Object), world.Current(origin), world.Local(origin));
                    }));
                }
                else if (kind == Kind.Drag)
                {
                    SequenceParticleDrag drag = new(Vector("Drag Axis"), Value("Percentage"), Value("Range"), Value("Range Falloff"));
                    fields.Add(new(order.Count, Source(DragSettings(drag)), _ =>
                        drag.Resolve(world.Current(target.Object), world.Current(origin))));
                }
                else
                {
                    var decay = (SequenceBombDecay)model.GetUInt(item, "Decay Type");
                    var symmetry = (SequenceBombSymmetry)model.GetUInt(item, "Symmetry Type");
                    if (!Enum.IsDefined(decay) || !Enum.IsDefined(symmetry)) return Exclude($"Bomb {decay}/{symmetry}");
                    SequenceParticleBomb bomb = new(Vector("Bomb Axis"), Value("Decay"), Value("Delta V"), decay, symmetry);
                    fields.Add(new(order.Count, Source(BombSettings(bomb)), _ =>
                        bomb.Resolve(world.Current(target.Object), origin < 0 ? null : world.Current(origin))));
                }
            }
            else if (!byKind.TryAdd(kind.Value, item)) return Exclude($"Repeated {m.Type}");
            order.Add(kind.Value);
        }
        if (!byKind.TryGetValue(Kind.Lod, out var lod)) return Exclude("Missing LOD modifier");
        float F(string key) => model.FindItem(lod, key)?.Value.ToFloat()
            ?? throw new InvalidDataException($"Missing LOD parameter {key}.");
        SequenceParticleLod settings = new(F("LOD Begin Distance"), F("LOD End Distance"), F("End Emit Scale"), F("End Size"));
        short skip = byKind.TryGetValue(Kind.BoundUpdate, out var bound)
            ? unchecked((short)model.GetUInt(bound, "Update Skip")) : (short)0;
        var scales = byKind.TryGetValue(Kind.Scale, out var scale) ? NifParticleAppearance.Scales(model, scale) : null;
        SequenceParticleColor? curve = byKind.TryGetValue(Kind.SimpleColor, out var colors)
            ? NifParticleAppearance.Color(model, colors) : null;
        var channels = batch.Channels;
        NifParticleCollider[]? colliders = null;
        if (byKind.TryGetValue(Kind.ColliderManager, out var manager))
        {
            List<NifParticleCollider> chain = [];
            HashSet<int> seen = [];
            for (var c = model.GetRef(manager, "Collider"); c != null; c = model.GetRef(c, "Next Collider"))
            {
                if (!seen.Add(model.IndexOf(c))) return Exclude("Cyclic particle collider chain");
                if (model.GetRef(c, "Parent") != manager) return Exclude("Unlinked collider manager");
                if (model.GetRef(c, "Collider Object") is not { } node || !hierarchy.AvObjects.Contains(model.IndexOf(node)))
                    return Exclude("Missing collider object");
                chain.Add(NifParticleCollider.Read(model, c, model.IndexOf(node)));
            }
            colliders = [.. chain];
        }
        SequenceInheritedVelocity? inheritance = null;
        int? inheritObject = null;
        uint inheritFlags = 0;
        if (byKind.TryGetValue(Kind.InheritVelocity, out var inherit))
        {
            if (random == null) return Exclude("Missing sceneSeed");
            if (model.GetRef(inherit, "Inherit Object") is { } source)
            {
                inheritObject = model.IndexOf(source);
                if (!hierarchy.AvObjects.Contains(inheritObject.Value)) return Exclude("Detached inheritance source");
                inheritFlags = model.GetUInt(source, "Flags");
            }
            float Value(string key) => model.FindItem(inherit, key)?.Value.ToFloat()
                ?? throw new InvalidDataException($"Missing inheritance {key}.");
            inheritance = new(Value("Chance To Inherit"), Value("Velocity Multiplier"), Value("Velocity Variation"));
        }
        SequenceParticleAtlas? atlas = null;
        if (byKind.TryGetValue(Kind.SubTexture, out var texture))
        {
            if (random == null && channels.HasFlag(SequenceParticleChannels.Image)) return Exclude("Missing sceneSeed");
            float Value(string key) => model.FindItem(texture, key)?.Value.ToFloat()
                ?? throw new InvalidDataException($"Missing atlas {key}.");
            atlas = new(Value("Start Frame"), Value("Start Frame Fudge"), Value("End Frame"),
                Value("Loop Start Frame"), Value("Loop Start Frame Fudge"), Value("Frame Count"), Value("Frame Count Fudge"));
        }
        SequenceParticleRotation? rotation = null;
        int? rotationBlock = null;
        if (byKind.TryGetValue(Kind.Rotation, out var rot))
        {
            if (model.GetUInt(data, "Has Rotations") != 0) return Exclude("Quaternion particle rotations");
            if (model.GetUInt(data, "Has Rotation Angles") != 0)
            {
                if (model.GetUInt(data, "Has Rotation Speeds") == 0) return Exclude("Missing rotation speeds");
                channels |= SequenceParticleChannels.Spin;
            }
            if (model.GetUInt(data, "Has Rotation Axes") != 0) channels |= SequenceParticleChannels.Axis;
            NifItem Field(string key) => model.FindItem(rot, key) ?? throw new InvalidDataException($"Missing rotation {key}.");
            float Value(string key) => Field(key).Value.ToFloat();
            rotation = new(Value("Rotation Speed"), Value("Rotation Speed Variation"),
                Value("Rotation Angle"), Value("Rotation Angle Variation"), Field("Axis").Value.Get<NifVector3>().ToNumerics(),
                model.GetUInt(rot, "Random Axis") != 0, model.GetUInt(rot, "Random Rot Speed Sign") != 0);
            rotationBlock = model.IndexOf(rot);
        }
        SequenceStripSettings? strip = null;
        if (byKind.TryGetValue(Kind.StripUpdate, out var stripUpdate))
        {
            if (data.Name != "BSStripPSysData") return Exclude("Strip modifier without strip data");
            strip = new(checked((ushort)model.GetUInt(data, "Max Point Count")),
                model.FindItem(stripUpdate, "Update Delta Time")?.Value.ToFloat()
                    ?? throw new InvalidDataException("Missing strip update delta."));
        }
        else if (data.Name == "BSStripPSysData") return Exclude("Missing strip update modifier");
        var system = new SequenceParticleSystem(batch.Capacity, channels, batch.ImageCount, skip, bounds.Model(target.Object), strip)
        {
            Lod = settings, ColorCurve = curve, SizeCurve = scales == null ? null : new(scales), Rotation = rotation,
            Atlas = atlas, Random = random, Inheritance = inheritance,
            DeathSpawn = byKind.TryGetValue(Kind.AgeDeath, out var age)
                ? NifParticleCollider.Spawner(model, age, "Spawn on Death") : null
        };
        ulong? shader = null;
        if (lighting && model.GetRef(model.Blocks[target.Object], "Shader Property") is { } property)
            shader = model.GetUInt(property, "Shader Flags 1") | ((ulong)model.GetUInt(property, "Shader Flags 2") << 32);
        slots.Add(target.Object, new(system, [.. order], [.. gates], rotationBlock, [.. fields], inheritObject, colliders,
            (SequenceParticleShaderFlags?)shader));
        HasWind |= order.Contains(Kind.Wind);
        return new { skip, order, lod = Words(settings.Begin, settings.End, settings.Emission, settings.Radius),
            active = gates.Select(g => g.Active), forces = fields.Select(f => f.Source),
            inheritance = InheritSettings(inheritance), inheritObject, inheritFlags,
            colliders = colliders?.Select(c => c.Source()), strip, system.DeathSpawn, shader,
            rotation = RotationSettings(rotation, channels), atlas = AtlasSettings(atlas),
            colors = curve is { } color ? NifParticleAppearance.Raw(color) : null, scales = scales == null ? null : Words(scales) };
    }

    internal object? Update(int id, float time, bool published, NifScalarWrites scalars)
    {
        if (!slots.TryGetValue(id, out var slot)) return null;
        var system = slot.System;
        SequenceParticleView? view = !hierarchy.HasShader(id) ? null :
            context?.Overrides?.TryGetValue(id, out var custom) == true ? custom :
            context?.View ?? new SequenceParticleView(0, true);
        int visited = 0, first = draws.Cursor;
        List<int> skipped = [];
        List<object>? impacts = slot.Colliders == null ? null : [];
        List<object>? spawns = system.DeathSpawn.HasValue || slot.Colliders?.Any(c => c.Spawn.HasValue) == true ? [] : null;
        if (published)
        {
            List<ISequenceParticleField> forces = [];
            // F996C3 gates slot 37, independently of slot 38 at birth.
            for (int i = 0; i < slot.Gates.Length; i++)
            {
                var (block, active) = slot.Gates[i];
                if (!(targets?.Active(block, active) ?? active)) skipped.Add(i);
            }
            foreach (var f in slot.Fields)
                if (!skipped.Contains(f.Index)) forces.Add(f.Resolve(scalars));
            var order = skipped.Count == 0 ? slot.Modifiers : slot.Modifiers.Where((_, i) => !skipped.Contains(i)).ToArray();
            visited = system.Update(time, order, Budget, view, forces: [.. forces], draw: draws.Draw,
                inheritPosition: slot.InheritObject is int origin ? world.Current(origin).Rigid.Translation : null,
                colliders: slot.Colliders is { } chain ?
                    [Array.ConvertAll(chain, c => c.Resolve(world.Current(id), world.Current(c.Origin)))] : null,
                impact: impacts == null ? null : h => impacts.Add(NifParticleCollider.Impact(h)),
                spawn: spawns == null ? null : s => spawns.Add(SpawnState(s)));
            bounds.SetParticleModel(id, system.Bound);
            if (system.BoundPresenceChanged) hierarchy.MarkParticleBoundTransition(id);
            if (lighting) queue.Publish(id, slot.Shader);
        }
        return new { visited, view, scales = Words(system.Scale, system.PreviousScale, system.RadiusScale),
            system.First, pending = system.Pending.Length, bound = NifBounds.Raw(system.Bound),
            draws = draws.Since(first), skipped, impacts, spawns, strips = StripState(system),
            sceneDraws = system.Atlas == null && system.Inheritance == null ? null : random?.Draws,
            inheritance = InheritState(system.Inheritance),
            dataBound = NifBounds.Raw(system.DataBound), system.UpdateSkip, system.Cursor,
            history = system.History.ToArray().Select(NifBounds.Raw).ToArray(),
            active = system.Active.ToArray().Select(Record).ToArray() };
    }
}
