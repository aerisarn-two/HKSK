using System.Numerics;

namespace HKSK.Simulation;

public enum SequenceRotationMode { Pose, Linear, Quadratic, Tbc, Xyz, Step }
public readonly record struct SequenceRotationKey(float Time, Quaternion Value,
    float Tension = 0, float Bias = 0, float Continuity = 0);

/// <summary>NiRotKey interpolation for a transform track. Euler keys have
/// three independent scalar cursors in place of quaternion intervals.</summary>
public sealed class SequenceRotation
{
    private readonly SequenceRotationKey[] keys;
    private readonly SequenceRotationMode mode;
    private readonly (Quaternion Outgoing, Quaternion Incoming)[] controls;
    private readonly SequenceFloat[] axes;
    public int Index { get; private set; }
    public IReadOnlyList<SequenceFloat> Axes => axes;

    public SequenceRotation(SequenceFloat x, SequenceFloat y, SequenceFloat z)
    {
        mode = SequenceRotationMode.Xyz;
        axes = [x, y, z];
        keys = [];
        controls = [];
    }

    public SequenceRotation(SequenceRotationMode mode, IReadOnlyList<SequenceRotationKey> keys)
    {
        if (mode is not (SequenceRotationMode.Linear or SequenceRotationMode.Quadratic or
            SequenceRotationMode.Tbc or SequenceRotationMode.Step) || keys.Count == 0)
            throw new NotSupportedException($"Invalid quaternion key layout: {mode}, {keys.Count} keys.");
        this.mode = mode;
        this.keys = [.. keys];
        axes = [];
        controls = [];
        bool cubic = mode is SequenceRotationMode.Quadratic or SequenceRotationMode.Tbc;
        if (cubic && keys.Count < 2) return;
        // F6F670 fixes signs in sequence before clamping W only.
        for (int i = 1; i < keys.Count; i++)
        {
            var a = this.keys[i-1].Value;
            var b = this.keys[i].Value;
            if (a.X*b.X + a.W*b.W + a.Y*b.Y + a.Z*b.Z < 0)
                this.keys[i] = this.keys[i] with { Value = -b };
        }
        for (int i = 0; i < keys.Count; i++)
        {
            var q = this.keys[i].Value;
            q.W = Math.Clamp(q.W, -1, 1);
            this.keys[i] = this.keys[i] with { Value = q };
        }
        if (!cubic) return;
        controls = new (Quaternion, Quaternion)[keys.Count];
        for (int i = 0; i < keys.Count; i++)
        {
            var a = this.keys[Math.Max(0, i-1)];
            var b = this.keys[i];
            var c = this.keys[Math.Min(i+1, keys.Count-1)];
            var inverse = Quaternion.Conjugate(b.Value);
            var right = Log(Product(inverse, c.Value));
            if (mode == SequenceRotationMode.Quadratic)
            {
                var previous = Log(Product(inverse, a.Value));
                var tangent = Product(b.Value, Exp((previous + right) * -.25f));
                controls[i] = (tangent, tangent);
                continue;
            }
            // F964C0 / F96930 repeat the endpoint, including its time.
            var left = Log(Product(Quaternion.Conjugate(a.Value), b.Value));
            float scale = 1 / (c.Time - a.Time);
            float l = (b.Time - a.Time) * scale * (1 - b.Tension);
            float r = (c.Time - b.Time) * scale * (1 - b.Tension);
            float low = 1 - b.Bias, high = 1 + b.Bias, plus = 1 + b.Continuity, minus = 1 - b.Continuity;
            var outgoing = left * (l * high * plus) + right * (l * low * minus);
            var incoming = left * (r * low * plus) + right * (r * high * minus);
            controls[i] = (Product(b.Value, Exp((outgoing - right) * .5f)),
                           Product(b.Value, Exp((left - incoming) * .5f)));
        }
    }

    // EF96E0 uses scalar additions in WXYZ order.
    private static Quaternion Product(Quaternion a, Quaternion b) => new(
        a.X*b.W + a.W*b.X + a.Y*b.Z - a.Z*b.Y,
        a.W*b.Y + a.Y*b.W + a.Z*b.X - a.X*b.Z,
        a.Z*b.W + a.W*b.Z + a.X*b.Y - a.Y*b.X,
        a.W*b.W - a.X*b.X - a.Y*b.Y - a.Z*b.Z);

    private static Vector3 Log(Quaternion q)
    {
        float angle = MathF.Acos(Math.Clamp(q.W, -1, 1));
        float s = MathF.Sin(angle);
        return new Vector3(q.X, q.Y, q.Z) * (MathF.Abs(s) < .001f ? 1 : angle / s);
    }

    private static Quaternion Exp(Vector3 v)
    {
        float length = MathF.Sqrt(v.X*v.X + v.Y*v.Y + v.Z*v.Z);
        var (s, c) = AnimationTweener.SinCos(length);
        return new(v * (MathF.Abs(s) < .001f ? 1 : s / length), c);
    }

    public Quaternion Sample(float time)
    {
        if (!float.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
        if (mode == SequenceRotationMode.Xyz)
        {
            // F6E150 multiplies Z and Y terms before X, without normalizing.
            var (sx, cx) = AnimationTweener.SinCos(axes[0].Evaluate(time) * .5f);
            var (sy, cy) = AnimationTweener.SinCos(axes[1].Evaluate(time) * .5f);
            var (sz, cz) = AnimationTweener.SinCos(axes[2].Evaluate(time) * .5f);
            return new(cz*cy*sx - sz*sy*cx, cz*sy*cx + sz*cy*sx,
                sz*cy*cx - cz*sy*sx, cz*cy*cx + sz*sy*sx);
        }
        if (keys.Length == 1 || time == float.MinValue) return keys[0].Value;
        if (time < keys[Index].Time) Index = 0;
        float upper = 0;
        while (Index + 1 < keys.Length && time > (upper = keys[Index+1].Time)) Index++;
        var a = keys[Index];
        int next = Math.Min(Index+1, keys.Length-1);
        var b = keys[next];
        float t = upper == a.Time ? 1 : (time - a.Time) / (upper - a.Time);
        if (mode == SequenceRotationMode.Step) return t >= 1 ? b.Value : a.Value;
        var q = CacheSampler.Interpolate(a.Value, b.Value, t);
        if (mode == SequenceRotationMode.Linear) return q;
        // EF8F90 uses the same symmetric interpolation for all three calls.
        var control = CacheSampler.Interpolate(controls[Index].Outgoing, controls[next].Incoming, t);
        return CacheSampler.Interpolate(q, control, (t + t) * (1 - t));
    }
}
