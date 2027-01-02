using System.Numerics;

namespace HKSK.Simulation;

/// <summary>NiPosKey stream order, shared by points and transform translations.</summary>
public readonly record struct SequencePointKey(float Time, Vector3 Value, Vector3 Forward = default,
    Vector3 Backward = default, float Tension = 0, float Bias = 0, float Continuity = 0);

/// <summary>NiPoint3Interpolator and its persistent NiPosData interval.</summary>
public sealed class SequencePoint
{
    private readonly SequencePointKey[] keys;
    private readonly SequenceFloatMode mode;
    private readonly (Vector3 Quadratic, Vector3 Cubic)[] coefficients;
    public int Index { get; private set; }
    public float LastTime { get; private set; } = float.MinValue;
    public Vector3 Value { get; private set; }
    internal int Count => keys.Length;
    internal SequenceFloatMode Mode => mode;
    internal float Time(int index) => keys[index].Time;

    public SequencePoint(Vector3 pose, SequenceFloatMode mode, IReadOnlyList<SequencePointKey> keys)
    {
        if (!Enum.IsDefined(mode) || (mode == SequenceFloatMode.Pose) != (keys.Count == 0))
            throw new NotSupportedException($"Invalid position key layout: {mode}, {keys.Count} keys.");
        this.mode = mode;
        Value = pose;
        this.keys = [.. keys];
        coefficients = mode is SequenceFloatMode.Quadratic or SequenceFloatMode.Tbc
            ? new (Vector3, Vector3)[keys.Count] : [];
        if (mode == SequenceFloatMode.Tbc && keys.Count > 1) PrepareTangents();
        // F8F130 / F9578F leave the final coefficient pair at constructor zero.
        for (int i = 0; i + 1 < coefficients.Length; i++)
        {
            var a = this.keys[i];
            var b = this.keys[i + 1];
            var delta = b.Value - a.Value;
            coefficients[i] = (3 * delta - (a.Backward + a.Backward + b.Forward),
                a.Backward + b.Forward - (delta + delta));
        }
    }

    // F95630 / F958A0. Scale each complete tangent, not its individual terms.
    private void PrepareTangents()
    {
        for (int i = 0; i < keys.Length; i++)
        {
            var k = keys[i];
            bool endpoint = i == 0 || i == keys.Length - 1;
            var before = i == 0 ? k.Value + k.Value - keys[1].Value : keys[i-1].Value;
            var after = i == keys.Length - 1 ? k.Value + k.Value - before : keys[i+1].Value;
            float left = endpoint ? 1 : k.Time - keys[i-1].Time;
            float right = endpoint ? 1 : keys[i+1].Time - k.Time;
            float scale = 1 / (left + right);
            scale += scale;
            var a = k.Value - before;
            var b = after - k.Value;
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

    public Vector3? Sample(float time)
    {
        if (!float.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
        if (time != LastTime && keys.Length != 0) Value = Evaluate(time);
        // F84CF0 rejects the complete invalid triple, not individual components.
        if (Value == new Vector3(float.MinValue)) return null;
        LastTime = time;
        return Value;
    }

    internal Vector3 Evaluate(float time)
    {
        if (keys.Length == 0) return Value;
        if (keys.Length == 1 || time == float.MinValue) return keys[0].Value;
        if (time < keys[Index].Time) Index = 0;
        // F6FDB0 initializes the upper time register to zero. A scan past
        // the end leaves the last time there, a later visit starts at zero.
        float upper = 0;
        while (Index + 1 < keys.Length)
        {
            upper = keys[Index + 1].Time;
            if (time <= upper) break;
            Index++;
        }
        var a = keys[Index];
        var b = keys[Math.Min(Index + 1, keys.Length - 1)];
        float t = upper == a.Time ? 1 : (time - a.Time) / (upper - a.Time);
        if (mode == SequenceFloatMode.Linear) return (1 - t) * a.Value + t * b.Value;
        if (mode == SequenceFloatMode.Step) return t >= 1 ? b.Value : a.Value;
        return Cubic(Index, t);
    }

    internal Vector3 Cubic(int index, float t)
    {
        var (quadratic, cubic) = coefficients[index];
        return ((cubic * t + quadratic) * t + keys[index].Backward) * t + keys[index].Value;
    }

    // F8EFC0/F8F050: derivatives with respect to the interval fraction.
    internal Vector3 Tangent(int index, float t)
    {
        var (a, b) = coefficients[index];
        return (a + a + b * (3 * t)) * t + keys[index].Backward;
    }

    internal Vector3 Acceleration(int index, float t)
    {
        var (a, b) = coefficients[index];
        return a + a + b * (6 * t);
    }
}
