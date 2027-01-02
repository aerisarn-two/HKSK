namespace HKSK.Simulation;

/// <summary>NiAnimation scalar key types. Constant poses have no keys.</summary>
public enum SequenceFloatMode { Pose = 0, Linear = 1, Quadratic = 2, Tbc = 3, Step = 5 }

/// <summary>NIF stream order. Forward is the incoming tangent at this key;
/// Backward is the outgoing tangent used for the following interval.</summary>
public readonly record struct SequenceFloatKey(float Time, float Value, float Forward = 0, float Backward = 0,
    float Tension = 0, float Bias = 0, float Continuity = 0);

/// <summary>State of one NiFloatInterpolator, shared across repeated samples
/// and sequence activations. Supply controller-local time before target blending.</summary>
public sealed class SequenceFloat
{
    private readonly SequenceFloatKey[] keys;
    private readonly SequenceFloatMode mode;
    internal ReadOnlySpan<SequenceFloatKey> Keys => keys;
    public int Index { get; private set; }
    public float LastTime { get; private set; } = float.MinValue;
    public float Value { get; private set; }

    public SequenceFloat(float pose, SequenceFloatMode mode, IReadOnlyList<SequenceFloatKey> keys)
    {
        if (!Enum.IsDefined(mode) || (mode == SequenceFloatMode.Pose) != (keys.Count == 0))
            throw new NotSupportedException($"Invalid scalar key layout: {mode}, {keys.Count} keys.");
        this.mode = mode;
        Value = pose;
        this.keys = [.. keys];
        if (mode == SequenceFloatMode.Tbc && keys.Count > 1) PrepareTangents();
    }

    // F70705 prepares the tangents before F70741 sanitizes scale values.
    // Other scalar curves, including the XYZ angles, skip this pass.
    public static SequenceFloat TransformScale(SequenceFloatMode mode, IReadOnlyList<SequenceFloatKey> keys)
    {
        var result = new SequenceFloat(0, mode, keys);
        for (int i = 0; i < result.keys.Length; i++)
        {
            var key = result.keys[i];
            if (key.Value == float.MaxValue || !float.IsFinite(key.Value))
                result.keys[i] = key with { Value = 0 };
        }
        return result;
    }

    // F94600 reflects the endpoint values and uses unit intervals there.
    // F94710 weights the interior tangents by the adjacent time spans.
    private void PrepareTangents()
    {
        for (int i = 0; i < keys.Length; i++)
        {
            var k = keys[i];
            bool endpoint = i == 0 || i == keys.Length - 1;
            float before = i == 0 ? k.Value + k.Value - keys[1].Value : keys[i-1].Value;
            float after = i == keys.Length - 1 ? k.Value + k.Value - before : keys[i+1].Value;
            float left = endpoint ? 1 : k.Time - keys[i-1].Time;
            float right = endpoint ? 1 : keys[i+1].Time - k.Time;
            float scale = 1 / (left + right);
            scale += scale;
            float a = k.Value - before, b = after - k.Value;
            float half = (1 - k.Tension) * .5f;
            float low = (1 - k.Bias) * half, high = (1 + k.Bias) * half;
            float plus = 1 + k.Continuity, minus = 1 - k.Continuity;
            keys[i] = k with
            {
                Forward = (high * minus * b + low * plus * a) * (scale * left),
                Backward = (low * minus * b + high * plus * a) * (scale * right)
            };
        }
    }

    public float? Sample(float time)
    {
        if (!float.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
        // F616A0 caches successful samples only. An unset pose has the
        // same sentinel as the initial time, not zero.
        if (time != LastTime && keys.Length != 0) Value = Evaluate(time);
        if (Value == float.MinValue || float.IsNaN(Value)) return null;
        LastTime = time;
        return Value;
    }

    internal float Evaluate(float time)
    {
        if (keys.Length == 0) return Value;
        // F6ECB0 advances only *past* a key. At an exact interior time
        // the cached interval can therefore depend on the direction of travel.
        if (keys.Length == 1 || time == float.MinValue) return keys[0].Value;
        if (time < keys[Index].Time) Index = 0;
        while (Index + 1 < keys.Length && time > keys[Index+1].Time) Index++;
        var a = keys[Index];
        if (Index + 1 == keys.Length) return a.Value;
        var b = keys[Index+1];
        float t = (time - a.Time) / (b.Time - a.Time);
        if (mode == SequenceFloatMode.Linear) return (1 - t) * a.Value + t * b.Value;
        if (mode == SequenceFloatMode.Step) return t >= 1 ? b.Value : a.Value;
        // F98A40 / F98AB0: do not replace with a clamped Hermite helper.
        float delta = b.Value - a.Value;
        float cubic = a.Backward + b.Forward - (delta + delta);
        float quadratic = 3 * delta - (a.Backward + a.Backward + b.Forward);
        return ((cubic * t + quadratic) * t + a.Backward) * t + a.Value;
    }
}
