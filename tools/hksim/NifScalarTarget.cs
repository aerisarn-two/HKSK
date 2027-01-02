using HKSK.Simulation;
using NIFSharp;
using Field = HKSK.Simulation.SequenceScalarField;

internal sealed record NifScalarTarget(int Controller, string Type, int Blend, ushort Flags, int Object,
    uint ObjectFlags, string Name, NifScalarTarget.Item[] Items, int? Selected, Field Field, int? Initial)
{
    internal sealed record Item(int Block, string Name, string Type);

    private static readonly Dictionary<string, (Field Field, string Class, string Member)> Types = new()
    {
        ["NiPSysEmitterSpeedCtlr"] = (Field.Speed, "NiPSysEmitter", "Speed"),
        ["NiPSysEmitterDeclinationCtlr"] = (Field.Declination, "NiPSysEmitter", "Declination"),
        ["NiPSysEmitterPlanarAngleCtlr"] = (Field.PlanarAngle, "NiPSysEmitter", "Planar Angle"),
        ["NiPSysEmitterInitialRadiusCtlr"] = (Field.InitialRadius, "NiPSysEmitter", "Initial Radius"),
        ["NiPSysEmitterLifeSpanCtlr"] = (Field.LifeSpan, "NiPSysEmitter", "Life Span"),
        ["NiPSysGravityStrengthCtlr"] = (Field.GravityStrength, "NiPSysGravityModifier", "Strength"),
        ["NiPSysInitialRotSpeedCtlr"] = (Field.InitialRotationSpeed, "NiPSysRotationModifier", "Rotation Speed"),
        ["NiFloatExtraDataController"] = (Field.FloatData, "NiFloatExtraData", "Float Data")
    };

    internal static IEnumerable<NifScalarTarget> Read(NifModel model, IEnumerable<NifFloat> inputs)
    {
        foreach (var input in inputs.DistinctBy(b => b.Controller))
        {
            if (input.Controller < 0) continue;
            var c = model.Blocks[input.Controller];
            if (!Types.TryGetValue(c.Name, out var type)) continue;
            ushort flags = checked((ushort)model.GetUInt(c, "Flags"));
            if (((NifControllerFlags)flags & NifControllerFlags.ManagerControlled) == 0 || input.Blend == null)
                throw new NotSupportedException($"Expected manager-controlled {c.Name}.");
            var target = model.GetRef(c, "Target") ?? throw new InvalidDataException($"Missing target on {c.Name}.");
            bool extra = type.Field == Field.FloatData;
            string name = model.GetString(c, extra ? "Extra Data Name" : "Modifier Name");
            var items = model.GetRefArray(target, extra ? "Extra Data List" : "Modifiers")
                .Select(m => new Item(model.IndexOf(m), model.GetString(m, "Name"), m.Name)).ToArray();
            var matches = items.Where(m => StringComparer.OrdinalIgnoreCase.Equals(m.Name, name));
            // FA0E70 walks a list. EEAE90 instead searches a symbol-sorted
            // array and returns null for an absent symbol.
            var selected = extra ? (name.Length == 0 ? null : matches.SingleOrDefault()) : matches.FirstOrDefault();
            int? saved = null;
            if (selected != null)
            {
                var obj = model.Blocks[selected.Block];
                if (!model.BlockInherits(obj, type.Class))
                    throw new NotSupportedException($"{c.Name} resolved to {obj.Name}.");
                var value = model.FindItem(obj, type.Member) ?? throw new InvalidDataException($"Missing {type.Member}.");
                saved = BitConverter.SingleToInt32Bits(value.Value.ToFloat());
            }
            else if (!extra) throw new InvalidDataException($"Unresolved particle modifier '{name}'.");
            yield return new(input.Controller, c.Name, input.Blend.Value, flags, model.IndexOf(target),
                model.GetUInt(target, "Flags"), name, items, selected?.Block, type.Field, saved);
        }
    }
}

internal sealed class NifScalarWrites(NifScalarTarget[] targets)
{
    private readonly Dictionary<int, NifScalarTarget> byController = targets.ToDictionary(t => t.Controller);
    private readonly Dictionary<(int, Field), SequenceScalarTarget> fields = [];
    private readonly List<object> visits = [];

    internal float Current(int block, Field field, float saved) =>
        fields.TryGetValue((block, field), out var target) ? target.Value : saved;

    internal void Apply(int controller, IReadOnlyDictionary<int, float?> values)
    {
        if (!byController.TryGetValue(controller, out var t)) return;
        int? value = null;
        bool written = false;
        if (t.Selected is int id)
        {
            if (!fields.TryGetValue((id, t.Field), out var target))
                fields.Add((id, t.Field), target = new(t.Field, BitConverter.Int32BitsToSingle(t.Initial!.Value)));
            written = target.Apply(values.GetValueOrDefault(t.Blend));
            value = BitConverter.SingleToInt32Bits(target.Value);
        }
        visits.Add(new { controller, written, value });
    }

    internal object Finish(int frame)
    {
        var row = new { frame, visits = visits.ToArray() };
        visits.Clear();
        return row;
    }
}
