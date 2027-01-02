using System.Numerics;

namespace HKSK.Simulation;

/// <summary>One resolved NiControllerSequence controlled block.
/// A priority byte of 255 inherits the sequence's activation priority (zero).</summary>
public readonly record struct SequenceFloatBlock(SequenceFloatBlend Target, SequenceFloat Source, byte Priority = 0);
public readonly record struct SequenceBoolBlock(SequenceBoolBlend Target, SequenceBool Source, byte Priority = 0);
public readonly record struct SequencePointBlock(SequencePointBlend Target, SequencePoint Source, byte Priority = 0);
public readonly record struct SequenceTransformBlock(SequenceTransformBlend Target, ISequenceTransformSource Source, byte Priority = 0);

public sealed class SequenceFloatBlend : SequenceScalarBlend
{
    public float? Sample() => WeightedValue();
    public (SequenceFloat Source, float Time)? Dominant() => Dominant<SequenceFloat>();
}

public sealed class SequenceBoolBlend : SequenceScalarBlend
{
    public (SequenceBool Source, float Time)? Dominant() => Dominant<SequenceBool>();
    // F72D93: divide by the surviving weight before thresholding. Ties are true.
    public bool? Sample() => WeightedValue() is { } value ? value >= .5f : null;
}

public abstract class SequenceScalarBlend : SequenceWeightedBlend<float>
{
    private protected SequenceScalarBlend() { }
    private protected override float Accumulate(float sum, float weight, float value) => sum + weight * value;
    private protected override float Normalize(float sum, float remaining) => sum / remaining;
}

public sealed class SequencePointBlend : SequenceWeightedBlend<Vector3>
{
    public Vector3? Sample() => WeightedValue();
    private protected override Vector3 Accumulate(Vector3 sum, float weight, Vector3 value) => sum + weight * value;
    // F7400C rounds the reciprocal before multiplying all three components.
    private protected override Vector3 Normalize(Vector3 sum, float remaining) => sum * (1 / remaining);
}

internal interface ISequenceSlots
{
    void Publish(int index, SequenceClock clock);
    void Remove(int index);
}

/// <summary>Manager-controlled slots with zero weight threshold and ordinary
/// weighted output. Evaluate separately from publication.</summary>
public abstract class SequenceBlend<T> : ISequenceSlots where T : struct
{
    private protected SequenceBlend() { }
    private protected sealed class Slot(Func<float, T?> source, sbyte priority)
    {
        internal readonly Func<float, T?> Source = source;
        internal readonly sbyte Priority = priority;
        internal float Time = float.MinValue;
        internal float Weight = 1;
    }

    private protected readonly List<Slot?> slots = [];
    private float singleTime = float.MinValue;
    private int single = -1;
    public int Count { get; private set; }

    // F5C410 fills the first hole. Adding a second interpolator drops the
    // single-time cache without propagating it into the old array slot.
    internal int Add(Func<float, T?> source, byte priority)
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
    void ISequenceSlots.Remove(int index)
    {
        slots[index] = null;
        single = --Count == 1 ? slots.FindIndex(s => s != null) : -1;
        singleTime = single == -1 ? float.MinValue : slots[single]!.Time;
    }

    void ISequenceSlots.Publish(int index, SequenceClock clock)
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

    private protected T? SingleValue() =>
        singleTime == float.MinValue ? null : slots[single]!.Source(singleTime);

    // F5C9A0 returns the cached single source regardless of its weight.
    // For multiple sources a strict comparison keeps the first maximum.
    private protected (TCurve Source, float Time)? Dominant<TCurve>() where TCurve : class
    {
        int index = single;
        if (Count > 1)
        {
            var weights = NormalizedWeights();
            float highest = 0;
            for (int i = 0; i < slots.Count; i++)
            {
                if (slots[i] is not { } slot) continue;
                float weight = weights.For(slot);
                if (weight > highest) (index, highest) = (i, weight);
            }
        }
        if (index < 0) return null;
        var selected = slots[index]!;
        // SequenceController installs bound instance methods on the curves.
        return ((TCurve)selected.Source.Target!, index == single ? singleTime : selected.Time);
    }

    private protected readonly record struct Weights(sbyte High, float Inverse, bool Winner)
    {
        internal float For(Slot slot) => slot.Priority != High ? 0 : Winner ? 1 : slot.Weight * Inverse;
    }

    private protected Weights NormalizedWeights()
    {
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
        return new(high, inverse, winner);
    }
}

public abstract class SequenceWeightedBlend<T> : SequenceBlend<T> where T : struct
{
    private protected SequenceWeightedBlend() { }
    private protected abstract T Accumulate(T sum, float weight, T value);
    private protected abstract T Normalize(T sum, float remaining);

    private protected T? WeightedValue()
    {
        if (Count < 2) return SingleValue();
        var weights = NormalizedWeights();
        T sum = default;
        float remaining = 1;
        bool valid = false;
        foreach (var slot in slots)
        {
            if (slot == null) continue;
            float weight = weights.For(slot);
            if (!(weight > 0)) continue;
            // F68B4E subtracts the weight of an unavailable contribution
            // from one, rather than summing the surviving weights again.
            if (slot.Time == float.MinValue || slot.Source(slot.Time) is not { } value)
                remaining -= weight;
            else
            {
                sum = Accumulate(sum, weight, value);
                valid = true;
            }
        }
        return valid ? Normalize(sum, remaining) : null;
    }
}

/// <summary>F67D10/F68010: sparse transform channels are normalized separately.</summary>
public sealed class SequenceTransformBlend : SequenceBlend<SequenceTransformValue>
{
    private static Quaternion Unit(Quaternion q)
    {
        float norm = MathF.Sqrt(q.W*q.W + q.X*q.X + q.Y*q.Y + q.Z*q.Z);
        if (!(norm > 0)) throw new InvalidDataException("Singular sequence rotation blend.");
        return q * (1 / norm);
    }

    public SequenceTransformValue? Sample()
    {
        if (Count < 2)
        {
            if (SingleValue() is not { } only) return null;
            return only.HasRotation ? only with { Rotation = Unit(only.Rotation) } : only;
        }
        var weights = NormalizedWeights();
        float positionWeight = 1, scaleWeight = 1, scale = 0;
        Vector3 position = default;
        Quaternion rotation = default;
        bool moved = false, rotated = false, scaled = false;
        foreach (var slot in slots)
        {
            if (slot == null) continue;
            float weight = weights.For(slot);
            if (!(weight > 0)) continue;
            var input = slot.Time == float.MinValue ? null : slot.Source(slot.Time);
            if (input is { HasTranslation: true } p)
            {
                moved = true;
                position += p.Translation * weight;
            }
            else positionWeight -= weight;
            if (input is { HasRotation: true } r)
            {
                // F68273 compares against the running sum, not the first key.
                var q = r.Rotation;
                if (rotated && rotation.W*q.W + rotation.X*q.X + rotation.Y*q.Y + rotation.Z*q.Z < 0)
                    q = -q;
                rotated = true;
                rotation += q * weight;
            }
            if (input is { HasScale: true } s)
            {
                scaled = true;
                scale += s.Scale * weight;
            }
            else scaleWeight -= weight;
        }
        // F683FA compares scale in double precision; F68414 uses float.
        var result = new SequenceTransformValue(
            moved && MathF.Abs(positionWeight) > .0001f ? position * (1 / positionWeight) : new(float.MinValue),
            rotated ? Unit(rotation) : new(new Vector3(float.MinValue), float.MinValue),
            scaled && scaleWeight >= .0001 ? scale / scaleWeight : float.MinValue);
        return result.Valid ? result : null;
    }
}
