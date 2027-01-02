using System.Numerics;

namespace HKSK.Simulation;

[Flags]
public enum SequencePathFlags : ushort
{
    None = 0, LengthDirty = 1, Open = 2, AllowFlip = 4, Bank = 8, ConstantVelocity = 16, Follow = 32, Flip = 64
}

public enum SequencePathAxis : short { X, Y, Z }

/// <summary>NiPathInterpolator: one scalar percentage drives a position
/// curve, optionally by arc length. Follow provides rotation but never scale.</summary>
public sealed class SequencePath : ISequenceTransformSource
{
    private readonly SequencePoint path;
    private readonly SequenceFloat percent;
    private readonly SequencePathAxis axis;
    private readonly float[] lengths;
    public SequencePathFlags Flags { get; }
    public IReadOnlyList<float> Lengths => lengths;
    public float MaxCurvature { get; }
    public int PositionIndex { get; private set; }
    public int PercentIndex => percent.Index;
    public float LastTime { get; private set; } = float.MinValue;
    private SequenceTransformValue? value;

    public SequencePath(SequencePoint path, SequenceFloat percent, SequencePathFlags flags, SequencePathAxis axis)
    {
        const SequencePathFlags supported = SequencePathFlags.LengthDirty | SequencePathFlags.Open |
            SequencePathFlags.ConstantVelocity | SequencePathFlags.Follow | SequencePathFlags.Flip;
        if (path.Count < 2 || path.Mode != SequenceFloatMode.Quadratic ||
            (flags & ~supported) != 0 || !Enum.IsDefined(axis))
            throw new NotSupportedException($"Unsupported path: {path.Count} {path.Mode} keys, {flags}, axis {axis}.");
        this.path = path;
        this.percent = percent;
        this.axis = axis;
        Flags = flags | SequencePathFlags.LengthDirty;
        lengths = [];
        if ((flags & SequencePathFlags.ConstantVelocity) != 0)
        {
            lengths = new float[path.Count];
            for (int i = 1; i < path.Count; i++)
                lengths[i] = lengths[i - 1] + Length(i - 1, 1);
            Flags &= ~SequencePathFlags.LengthDirty;
        }
        // F64A95 -> F8ED20 samples both ends and 19 interior points.
        const int subdivisions = 20;
        for (int i = 0; i + 1 < path.Count; i++)
        {
            if (!(path.Time(i) < path.Time(i + 1))) throw new InvalidDataException("Unordered path keys.");
            for (int j = 0; j <= subdivisions; j++)
            {
                float t = j * (1f / subdivisions);
                var v = path.Tangent(i, t);
                var cross = Cross(v, path.Acceleration(i, t));
                float curvature = MathF.Sqrt(Square(cross)) * (1 / Square(v));
                if (curvature > MaxCurvature) MaxCurvature = curvature;
            }
        }
    }

    private static float Square(Vector3 v) => v.X*v.X + v.Y*v.Y + v.Z*v.Z;

    // Keep the two rounded products; Vector3.Cross may fuse a multiply-add.
    private static Vector3 Cross(Vector3 a, Vector3 b) =>
        new(a.Y*b.Z - a.Z*b.Y, a.Z*b.X - a.X*b.Z, a.X*b.Y - a.Y*b.X);

    // F66BF0 integrates the speed with five samples over [0,t].
    private float Length(int index, float t)
    {
        ReadOnlySpan<float> nodes = [.0469100773f, .2307653427f, .5f, .7692346573f, .9530898929f];
        ReadOnlySpan<float> weights = [.1184634417f, .2393143326f, .2844444513f, .2393143326f, .1184634417f];
        float sum = 0;
        for (int i = 0; i < nodes.Length; i++)
            sum += MathF.Sqrt(Square(path.Tangent(index, t * nodes[i]))) * weights[i];
        return sum * t;
    }

    private (int Index, float Fraction) AtDistance(float p)
    {
        // F66680 wraps outside [0,1], keeping exactly one and negative
        // integer laps at the upper endpoint. Newton steps are not clamped.
        if (p == 0) return (0, 0);
        if (p < 0) p = p % 1 + 1;
        if (p == 1) return (path.Count - 2, 1);
        if (p > 1) p %= 1;
        float distance = p * lengths[^1];
        int i = 0;
        while (i + 2 < lengths.Length && distance > lengths[i + 1]) i++;
        float goal = distance - lengths[i];
        float t = goal / (lengths[i + 1] - lengths[i]);
        for (int j = 0; j < 32; j++)
        {
            float error = Length(i, t) - goal;
            if (MathF.Abs(error) <= .0001f) break;
            t -= error / MathF.Sqrt(Square(path.Tangent(i, t)));
        }
        if (!float.IsFinite(t)) throw new InvalidDataException("Degenerate constant-velocity path.");
        return (i, t);
    }

    private (int Index, float Fraction) AtTime(float p)
    {
        // F65260/F65283 bypass the index write for clamped endpoints.
        if (p <= path.Time(0)) return (0, 0);
        if (p >= path.Time(path.Count - 1)) return (path.Count - 2, 1);
        int i = PositionIndex;
        if (p < path.Time(i)) i = 0;
        while (p >= path.Time(i + 1)) i++;
        PositionIndex = i;
        return (i, (p - path.Time(i)) / (path.Time(i + 1) - path.Time(i)));
    }

    private Quaternion Follow(int index, float t)
    {
        // F6FFB0 and F66098: normalize the derivative, then build a frame
        // around world Z. Only the side vector uses a small-length guard.
        var tangent = path.Tangent(index, t);
        var x = tangent * (1 / MathF.Sqrt(Square(tangent)));
        var y = Cross(Vector3.UnitZ, x);
        float length = MathF.Sqrt(Square(y));
        y = length > 1e-6f ? y * (1 / length) : Vector3.Zero;
        var z = Cross(x, y);
        if ((Flags & SequencePathFlags.Flip) != 0) (x, y) = (-x, -y);
        if (axis == SequencePathAxis.Y) (x, y) = (-y, x);
        if (axis == SequencePathAxis.Z) (x, z) = (-z, x);
        return SceneBones.Rotation(new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
    }

    public SequenceTransformValue? Sample(float time)
    {
        if (!float.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
        // F650F8 tests inherited +10, whereas F653F5 writes +74.
        if (time == float.MinValue) return value;
        float p = percent.Evaluate(time);
        bool constant = (Flags & SequencePathFlags.ConstantVelocity) != 0;
        var (index, t) = constant ? AtDistance(p) : AtTime(p);
        if (constant) PositionIndex = index;
        var rotation = (Flags & SequencePathFlags.Follow) != 0
            ? Follow(index, t) : new Quaternion(new Vector3(float.MinValue), float.MinValue);
        LastTime = time;
        return value = new(path.Cubic(index, t), rotation, float.MinValue);
    }
}
