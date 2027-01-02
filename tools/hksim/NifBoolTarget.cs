using HKSK.Simulation;
using NIFSharp;

/// <summary>Resolved controller, target object and optional particle modifier.</summary>
internal sealed record NifBoolTarget(int Controller, int Blend, ushort Flags, int Object, uint ObjectFlags,
    string? ModifierName, NifBoolTarget.Modifier[] Modifiers, int? Selected)
{
    internal sealed record Modifier(int Block, string Name, string Type, bool Active);
    internal static IEnumerable<NifBoolTarget> Read(NifModel model, IEnumerable<NifBool> inputs)
    {
        foreach (var input in inputs.DistinctBy(b => b.Controller))
        {
            var controller = input.Controller < 0 ? null : model.Blocks[input.Controller];
            if (controller?.Name is not ("NiVisController" or "NiPSysModifierActiveCtlr")) continue;
            ushort flags = checked((ushort)model.GetUInt(controller, "Flags"));
            if (((NifControllerFlags)flags & NifControllerFlags.ManagerControlled) == 0 || input.Blend == null)
                throw new NotSupportedException($"Expected manager-controlled {controller.Name}.");
            var target = model.GetRef(controller, "Target")
                ?? throw new InvalidDataException($"Missing target for controller {input.Controller}.");
            string? name = null;
            Modifier[] modifiers = [];
            int? selected = null;
            if (controller.Name == "NiPSysModifierActiveCtlr")
            {
                name = model.GetString(controller, "Modifier Name");
                modifiers = model.GetRefArray(target, "Modifiers").Select(m => new Modifier(model.IndexOf(m),
                    model.GetString(m, "Name"), m.Name, model.GetUInt(m, "Active") != 0)).ToArray();
                // FA0E70 compares interned names in linked-list order.
                var match = modifiers.FirstOrDefault(m => StringComparer.OrdinalIgnoreCase.Equals(m.Name, name));
                if (match?.Type is not ("NiPSysDragModifier" or "NiPSysBombModifier"))
                    throw new NotSupportedException($"Unsupported particle modifier {name} on block {input.Controller}.");
                selected = match.Block;
            }
            yield return new(input.Controller, input.Blend.Value, flags, model.IndexOf(target),
                model.GetUInt(target, "Flags"), name, modifiers, selected);
        }
    }
}

/// <summary>Persistent state by target identity; caller supplies controller visit order.</summary>
internal sealed class NifBoolWrites
{
    private readonly Dictionary<int, SequenceVisibility> objects = [];
    private readonly Dictionary<int, SequenceModifierActive> modifiers = [];
    private readonly Dictionary<int, NifBoolTarget> byController;
    private readonly List<object> writes = [];

    internal NifBoolWrites(NifBoolTarget[] targets)
    {
        byController = targets.ToDictionary(t => t.Controller);
        foreach (var t in targets)
        {
            objects.TryAdd(t.Object, SequenceVisibility.FromSaved((SequenceObjectFlags)t.ObjectFlags));
            if (t.Selected is int id)
                modifiers.TryAdd(id, new(t.Modifiers.First(m => m.Block == id).Active));
        }
    }

    internal bool Active(int block, bool saved) => modifiers.TryGetValue(block, out var modifier) ? modifier.Active : saved;

    internal void Apply(SequenceObject? owner, int controller, IReadOnlyDictionary<int, bool?> values,
        ref SequenceUpdateFlags update)
    {
        if (!byController.TryGetValue(controller, out var t)) return;
        if (owner != null && owner.Id != t.Object)
            throw new NotSupportedException($"Controller {controller} targets another scene object.");
        var value = values.GetValueOrDefault(t.Blend);
        var target = owner?.Visibility ?? objects[t.Object];
        bool? active = null;
        bool setter = false;
        if (t.Selected is int id)
        {
            var modifier = modifiers[id];
            setter = modifier.Apply(value);
            active = modifier.Active;
        }
        else target.Apply(value, ref update);
        writes.Add(new { t.Controller, flags = (uint)target.Flags, active, setter, update = (uint)update });
    }

    internal object Finish(int frame)
    {
        var row = new { frame, writes = writes.ToArray() };
        writes.Clear();
        return row;
    }
}
