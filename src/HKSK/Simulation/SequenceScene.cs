namespace HKSK.Simulation;

/// <summary>Raw NiTextKeyExtraData entry, before graph symbol resolution.</summary>
public readonly record struct SequenceTextKey(float Time, string Text);

/// <summary>NiControllerSequence timing, independent of the generator's event interval.</summary>
public readonly record struct SequenceClock(float Time, float Accumulated, float Local, float Weight);
public readonly record struct SequenceManagerVisit(string Name, bool Active, SequenceClock Clock);

/// <summary>One persistent controller on a supplied scene. Multiple generators
/// can bind it, but the controller has only one active state and clock.</summary>
public sealed class SequenceController(string name, float start, float end, float frequency, bool loop,
    IReadOnlyList<SequenceTextKey> keys)
{
    public string Name { get; } = name;
    public bool Active { get; private set; }
    public float Offset { get; private set; }
    public SequenceClock Clock { get; private set; }
    public Action<SequenceClock>? Publish { get; init; }
    public IReadOnlyList<SequenceFloatBlock> FloatBlocks { get; init; } = [];
    public IReadOnlyList<SequenceBoolBlock> BoolBlocks { get; init; } = [];
    public IReadOnlyList<SequencePointBlock> PointBlocks { get; init; } = [];
    public IReadOnlyList<SequenceTransformBlock> TransformBlocks { get; init; } = [];
    private (ISequenceSlots Target, int Index)[] slots = [];

    internal SequenceBinding Bind(float delta, Func<SequenceTextKey, SequenceKey?> resolve)
    {
        if (!(end > start && frequency > 0 && float.IsFinite(frequency) && float.IsFinite(end - start) &&
            float.IsFinite((end - start) / frequency)))
            throw new InvalidDataException($"Invalid controller interval for {Name}.");
        List<SequenceKey> events = [];
        foreach (var key in keys)
            if (resolve(key) is { } entry) events.Add(entry);
        // F57D7B refuses a second activation. 54C99E still replaces the
        // offset and 54CAD0 creates a separate key list for that generator.
        if (!Active)
        {
            // F57D50 installs the slots just once, even when two generators
            // separately acquire and publish to the same controller.
            slots = new (ISequenceSlots, int)[FloatBlocks.Count + BoolBlocks.Count + PointBlocks.Count + TransformBlocks.Count];
            int i = 0;
            foreach (var block in FloatBlocks)
                slots[i++] = (block.Target, block.Target.Add(block.Source.Sample, block.Priority));
            foreach (var block in BoolBlocks)
                slots[i++] = (block.Target, block.Target.Add(block.Source.SampleNumber, block.Priority));
            foreach (var block in PointBlocks)
                slots[i++] = (block.Target, block.Target.Add(block.Source.Sample, block.Priority));
            foreach (var block in TransformBlocks)
                slots[i++] = (block.Target, block.Target.Add(block.Source.Sample, block.Priority));
            Active = true;
            Clock = new(float.MinValue, 0, 0, 1);
        }
        Offset = -delta;
        return new(start, end, frequency, loop, events, Sample, Stop);
    }

    internal void UpdateManager(float time) => Sample(time, Clock.Weight);

    private void Sample(float time, float weight)
    {
        // 54CA69 writes the weight even if another generator has stopped us.
        if (!Active)
        {
            Clock = Clock with { Weight = weight };
            return;
        }
        // F57648 -> F58A80 accumulates float32 differences, not time * frequency.
        float current = time + Offset;
        float accumulated = Clock.Time == float.MinValue ? current * frequency :
            Clock.Accumulated + (current - Clock.Time) * frequency;
        float local = accumulated;
        if (loop)
        {
            float length = end - start, relative = accumulated - start;
            // F58B04 keeps the very first upper endpoint, but wraps later ones.
            local = relative == length ? end : relative % length + start;
            if (local < start) local += length;
        }
        Clock = new(current, accumulated, Math.Clamp(local, start, end), weight);
        foreach (var (target, index) in slots) target.Publish(index, Clock);
        Publish?.Invoke(Clock);
    }

    private void Stop()
    {
        if (!Active) return;
        if (Clock.Time != float.MinValue) Offset += Clock.Accumulated / frequency - Clock.Time;
        Active = false;
        foreach (var (target, index) in slots) target.Remove(index);
        slots = [];
    }
}

/// <summary>The named controllers of a supplied NiControllerManager and
/// the wrapper's event table. Keep the scene alive across graph updates.</summary>
public sealed class SequenceScene
{
    private readonly Dictionary<string, SequenceController> controllers = [];
    private readonly Dictionary<string, string> events;
    private readonly List<SequenceController> active = [];

    public SequenceScene(IEnumerable<SequenceController> controllers, IEnumerable<string> eventNames)
    {
        // F501F0 skips a second link to the same object. F52F63 replaces
        // the name entry when a different object has the same fixed name.
        HashSet<SequenceController> linked = new(ReferenceEqualityComparer.Instance);
        foreach (var controller in controllers)
            if (linked.Add(controller)) this.controllers[Symbol(controller.Name)] = controller;
        events = eventNames.ToDictionary(Symbol);
    }

    // EB0FD0 folds ASCII letters; EB2C20 compares with _stricmp.
    // Preserve the graph's canonical event name and the original payload.
    private static string Symbol(string name) => string.Create(name.Length, name, (result, value) =>
    {
        for (int i = 0; i < value.Length; i++)
            result[i] = char.IsAsciiLetterLower(value[i]) ? char.ToUpperInvariant(value[i]) : value[i];
    });

    public SequenceController? Find(string name) => controllers.GetValueOrDefault(Symbol(name));

    public SequenceBinding? Open(string name, float delta)
    {
        if (Find(name) is not { } controller) return null;
        bool activating = !controller.Active;
        var binding = controller.Bind(delta, Resolve);
        // F5B6E0 appends on activation unless this controller is still
        // waiting for removal from the manager's array.
        if (activating && !active.Contains(controller)) active.Add(controller);
        return binding;
    }

    /// <summary>F4FE10: an active NiControllerManager republishes clocks
    /// using the scene context time, independent of graph sample calls.</summary>
    public SequenceManagerVisit[] UpdateManager(float time)
    {
        if (!float.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
        List<SequenceManagerVisit> visits = [];
        for (int i = 0; i < active.Count;)
        {
            var controller = active[i];
            controller.UpdateManager(time);
            visits.Add(new(controller.Name, controller.Active, controller.Clock));
            if (controller.Active) i++;
            else
            {
                // F4FE6E checks after Update and revisits a moved tail.
                active[i] = active[^1];
                active.RemoveAt(active.Count - 1);
            }
        }
        return [.. visits];
    }

    private SequenceKey? Resolve(SequenceTextKey key)
    {
        if (!float.IsFinite(key.Time) || key.Text == null) throw new InvalidDataException("Invalid controller text key.");
        if (events.TryGetValue(Symbol(key.Text), out var name)) return new(key.Time, name);
        int dot = key.Text.IndexOf('.');
        return dot >= 0 && events.TryGetValue(Symbol(key.Text[..dot]), out name)
            ? new(key.Time, name, key.Text[(dot + 1)..]) : null;
    }
}
