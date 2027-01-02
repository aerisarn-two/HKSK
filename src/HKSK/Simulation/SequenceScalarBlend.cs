namespace HKSK.Simulation;

/// <summary>One resolved NiControllerSequence controlled block.
/// A priority byte of 255 inherits the sequence's activation priority (zero).</summary>
public readonly record struct SequenceFloatBlock(SequenceFloatBlend Target, SequenceFloat Source, byte Priority = 0);
public readonly record struct SequenceBoolBlock(SequenceBoolBlend Target, SequenceBool Source, byte Priority = 0);

public sealed class SequenceFloatBlend : SequenceScalarBlend
{
    public float? Sample() => WeightedValue();
}

public sealed class SequenceBoolBlend : SequenceScalarBlend
{
    // F72D93: divide by the surviving weight before thresholding. Ties are true.
    public bool? Sample() => WeightedValue() is { } value ? value >= .5f : null;
}

/// <summary>Manager-controlled scalar and boolean slots with zero weight
/// threshold and ordinary weighted output. Evaluate separately from publication.</summary>
public abstract class SequenceScalarBlend
{
    private protected SequenceScalarBlend() { }

    private sealed class Slot(Func<float, float?> source, sbyte priority)
    {
        internal readonly Func<float, float?> Source = source;
        internal readonly sbyte Priority = priority;
        internal float Time = float.MinValue;
        internal float Weight = 1;
    }

    private readonly List<Slot?> slots = [];
    private float singleTime = float.MinValue;
    private int single = -1;
    public int Count { get; private set; }

    // F5C410 fills the first hole. Adding a second interpolator drops the
    // single-time cache without propagating it into the old array slot.
    internal int Add(Func<float, float?> source, byte priority)
    {
        var entry = new Slot(source, priority == byte.MaxValue ? (sbyte)0 : unchecked((sbyte)priority));
        int index = slots.IndexOf(null);
        if (index < 0)
        {
            if (slots.Count == byte.MaxValue) throw new NotSupportedException("Exhausted sequence blend slots.");
            index = slots.Count;
            slots.Add(entry);
        }
        else slots[index] = entry;
        single = ++Count == 1 ? index : -1;
        singleTime = float.MinValue;
        return index;
    }

    // F5C550 restores the remaining slot's time, including an unpublished one.
    internal void Remove(int index)
    {
        slots[index] = null;
        single = --Count == 1 ? slots.FindIndex(s => s != null) : -1;
        singleTime = single == -1 ? float.MinValue : slots[single]!.Time;
    }

    internal void Publish(int index, SequenceClock clock)
    {
        // F57670: the single-source path writes neither weight nor array time.
        if (index == single) singleTime = clock.Local;
        else
        {
            var entry = slots[index]!;
            entry.Time = clock.Local;
            entry.Weight = clock.Weight;
        }
    }

    private protected float? WeightedValue()
    {
        if (Count == 0) return null;
        if (single != -1) return singleTime == float.MinValue ? null : slots[single]!.Source(singleTime);

        // F5C720/F5CF10. 54C992 starts without ease, so the top priority
        // gets the entire blend. The two-slot path treats two zero weights
        // separately and otherwise lets the higher priority win outright.
        sbyte high = sbyte.MinValue;
        float total = 0;
        bool anyWeight = false;
        int topCount = 0;
        foreach (var slot in slots)
        {
            if (slot == null) continue;
            anyWeight |= slot.Weight != 0;
            if (slot.Priority > high)
            {
                high = slot.Priority;
                total = 0;
                topCount = 0;
            }
            if (slot.Priority != high) continue;
            total += slot.Weight;
            topCount++;
        }
        bool winner = Count == 2 && topCount == 1 && anyWeight;
        float inverse = total > 0 ? 1 / total : 0;
        float sum = 0, remaining = 1;
        bool valid = false;
        foreach (var slot in slots)
        {
            if (slot == null || slot.Priority != high) continue;
            float weight = winner ? 1 : slot.Weight * inverse;
            if (!(weight > 0)) continue;
            // F68B4E subtracts the weight of an unavailable contribution
            // from one, rather than summing the surviving weights again.
            if (slot.Time == float.MinValue || slot.Source(slot.Time) is not { } value)
                remaining -= weight;
            else
            {
                sum += weight * value;
                valid = true;
            }
        }
        return valid ? sum / remaining : null;
    }
}
