using HKX2;

namespace HKSK.Simulation;

/// <summary>One resolved NiTextKeyExtraData entry, in controller storage order.</summary>
public readonly record struct SequenceKey(float Time, string Event, string? Payload = null);

/// <summary>External NiControllerSequence. Sample receives the accumulated
/// generator time and the controller weight, not a wrapped clip clock.</summary>
public sealed record SequenceBinding(float Start, float End, float Frequency, bool Loop,
    IReadOnlyList<SequenceKey> Keys, Action<float, float>? Sample = null, Action? Stop = null);

/// <summary>Resolve the named sequence on the first update, with that update's
/// delta. A null result is a failed lookup. Unavailable models a null service.</summary>
public sealed record SequenceService(Func<string, float, SequenceBinding?>? Open)
{
    public static SequenceService Unavailable { get; } = new(Open: null);
    /// <summary>Character graph availability at the BAF6BD lookup boundary.
    /// A missing graph delays lookup without suspending generator time.</summary>
    public Func<bool>? GraphAvailable { get; init; }
}

public readonly record struct SequenceState(string Name, float Time, bool Delayed, bool Bound);

/// <summary>BAF630 / BAF650 / BAF930. The scene controller owns animation;
/// the Havok node contributes no valid local bones or movement control.</summary>
internal sealed class GamebryoSequence(BGSGamebryoSequenceGenerator node, SequenceService service)
{
    private SequenceBinding? binding;
    private Cue[] keys = [];
    private float time;
    private bool delayed = true;
    public SequenceState State => new(node.m_pSequence, time, delayed, binding != null);

    public void Seek(float seconds) => time = seconds;

    public void Update(float delta, float percent, List<Crossing> events)
    {
        time += delta;
        if (delayed && service.GraphAvailable?.Invoke() != false)
        {
            binding = service.Open?.Invoke(node.m_pSequence, delta);
            delayed = false;
            if (binding != null)
                keys = binding.Keys.Select(k => new Cue(k.Event, k.Time)
                    { Payload = k.Payload, PayloadSource = k.Payload == null ? null : new object() }).ToArray();
        }
        if (binding == null) return;
        // 54CA40 -> BAFA60, before the external controller's update.
        float weight = (BlendModeFunction)node.m_eBlendModeFunction switch
        {
            BlendModeFunction.BMF_PERCENT => percent,
            BlendModeFunction.BMF_ONE_MINUS_PERCENT => 1 - percent,
            _ => 1
        };
        binding.Sample?.Invoke(time, Math.Clamp(weight, 0, 1));
        float before = time - delta, after = time;
        if (binding.Loop)
        {
            float period = (binding.End - binding.Start) / binding.Frequency;
            if (!(period > 0 && float.IsFinite(period)))
                throw new NotSupportedException($"Invalid controller period on {node.m_pSequence}.");
            before %= period;
            after %= period;
        }
        // BAF7C4 compares the reduced endpoints once, including for a
        // multi-period step. Equal endpoints select no keys.
        foreach (var key in keys)
            if (before < after ? before <= key.Time && key.Time < after :
                before > after && (before <= key.Time || key.Time < after))
                events.Add(key.Crossing(node.m_name));
    }

    public void Deactivate()
    {
        time = float.MinValue;
        delayed = false;
        keys = [];
        binding?.Stop?.Invoke();
        binding = null;
    }
}
