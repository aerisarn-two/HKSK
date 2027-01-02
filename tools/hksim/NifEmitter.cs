using HKSK.Simulation;
using NIFSharp;

internal sealed record NifEmitter(int Controller, ushort Flags, int Object, uint ObjectFlags, string Name,
    NifScalarTarget.Item[] Items, int Selected, int Rate, int Gate, float LifeSpan,
    float Start, float Stop, float Frequency, float Phase)
{
    internal SequenceEmitter Create() => new(Start, Stop, Frequency, Phase,
        ((NifControllerFlags)Flags & NifControllerFlags.CycleMask) == NifControllerFlags.Loop);

    internal static IEnumerable<NifEmitter> Read(NifModel model, IEnumerable<NifScene.Entry> controllers, HashSet<int> attached)
    {
        var gates = controllers.SelectMany(c => c.Bools).ToLookup(b => b.Controller);
        foreach (var input in controllers.SelectMany(c => c.Floats).DistinctBy(b => b.Controller))
        {
            if (!attached.Contains(input.Controller)) continue;
            var c = model.Blocks[input.Controller];
            if (c.Name != "NiPSysEmitterCtlr") continue;
            float Number(NifItem block, string key) => model.FindItem(block, key)?.Value.ToFloat()
                ?? throw new InvalidDataException($"Missing {block.Name}.{key}.");
            var flags = (NifControllerFlags)checked((ushort)model.GetUInt(c, "Flags"));
            var cycle = flags & NifControllerFlags.CycleMask;
            if (cycle is not (NifControllerFlags.Clamp or NifControllerFlags.Loop) ||
                (flags & ~(NifControllerFlags.Active | NifControllerFlags.CycleMask)) !=
                (NifControllerFlags.ManagerControlled | NifControllerFlags.ComputeTime))
                throw new NotSupportedException($"Unsupported emitter flags {flags}.");
            float phase = Number(c, "Phase");
            if (cycle == NifControllerFlags.Loop && phase == 0)
                throw new NotSupportedException("Looping emitter needs a random phase from F9A80C.");
            var owner = model.GetRef(c, "Target") ?? throw new InvalidDataException("Missing emitter target.");
            var name = model.GetString(c, "Modifier Name");
            var items = model.GetRefArray(owner, "Modifiers").Select(m =>
                new NifScalarTarget.Item(model.IndexOf(m), model.GetString(m, "Name"), m.Name)).ToArray();
            var item = items.FirstOrDefault(m => StringComparer.OrdinalIgnoreCase.Equals(m.Name, name))
                ?? throw new InvalidDataException($"Missing emitter '{name}'.");
            var emitter = model.Blocks[item.Block];
            var controls = gates[input.Controller];
            if (!model.BlockInherits(emitter, "NiPSysEmitter") || input.Blend is not int rate ||
                controls.Any(b => b.Mode != SequenceBoolMode.Step) ||
                controls.Select(b => b.Blend).Distinct().SingleOrDefault() is not int gate)
                throw new NotSupportedException($"Unsupported emitter inputs for '{name}'.");
            yield return new(input.Controller, (ushort)flags, model.IndexOf(owner), model.GetUInt(owner, "Flags"),
                name, items, item.Block, rate, gate, Number(emitter, "Life Span"), Number(c, "Start Time"),
                Number(c, "Stop Time"), Number(c, "Frequency"), phase);
        }
    }
}

internal sealed class NifEmitterVisits(NifEmitter[] targets, Dictionary<int, SequenceFloat> sources,
    Dictionary<int, SequenceBool> gateSources, NifVolumes? volumes)
{
    private readonly Dictionary<int, (NifEmitter Target, SequenceEmitter State)> byController =
        targets.ToDictionary(t => t.Controller, t => (t, t.Create()));
    private readonly Dictionary<SequenceFloat, int> blocks = sources.ToDictionary(p => p.Value, p => p.Key);
    private readonly Dictionary<SequenceBool, int> controls = gateSources.ToDictionary(p => p.Value, p => p.Key);
    private readonly HashSet<int> inputs = targets.SelectMany(t => new[] { t.Rate, t.Gate }).ToHashSet();
    private readonly List<object> visits = [];

    internal bool Select(int block, SequenceScalarBlend blend, List<object> values)
    {
        if (!inputs.Contains(block)) return false;
        (int? source, float? time) = blend switch
        {
            SequenceFloatBlend f when f.Dominant() is { } r => (blocks[r.Source], r.Time),
            SequenceBoolBlend b when b.Dominant() is { } g => (controls[g.Source], g.Time),
            _ => ((int?)null, (float?)null)
        };
        values.Add(new { block, inputs = blend.Count, dominant = source, time });
        return true;
    }

    internal void Apply(int controller, float time, SequenceParticleFrame system, NifScalarWrites scalars,
        Dictionary<int, SequenceFloatBlend> rates, Dictionary<int, SequenceBoolBlend> gates)
    {
        if (!byController.TryGetValue(controller, out var slot)) return;
        var (t, state) = slot;
        float lifeSpan = scalars.Current(t.Selected, SequenceScalarField.LifeSpan, t.LifeSpan);
        List<SequenceEmission> requests = [];
        state.Update(time, ((NifControllerFlags)t.Flags & NifControllerFlags.Active) != 0, lifeSpan,
            system, rates[t.Rate], gates[t.Gate], requests.Add);
        var births = volumes?.Visit(t, scalars, requests);
        visits.Add(new { controller, lifeSpan, births, state.LastTime, state.Accumulated, state.ScaledTime,
            source = state.Source == null ? (int?)null : blocks[state.Source], state.Previous,
            fraction = BitConverter.SingleToInt32Bits(state.Fraction), state.Active, state.UsedScratch,
            requests = requests.Select(r => new { time = BitConverter.SingleToInt32Bits(r.Time),
                ages = r.Ages.Select(BitConverter.SingleToInt32Bits).ToArray() }).ToArray() });
    }

    internal object Finish(int frame, SequenceParticleFrame system)
    {
        var row = new { frame, system, visits = visits.ToArray() };
        visits.Clear();
        return row;
    }
}
