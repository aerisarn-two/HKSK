using System.Numerics;

namespace HKSK.Simulation;

public readonly record struct SequenceStripSettings(ushort MaxPoints, float UpdateDelta);
public readonly record struct SequenceStripSection(Vector3 Left, Vector3 Right, Vector3 Top, Vector3 Bottom)
{
    internal SequenceStripSection Towards(SequenceStripSection b, float t) =>
        new(Left + (b.Left - Left) * t, Right + (b.Right - Right) * t,
            Top + (b.Top - Top) * t, Bottom + (b.Bottom - Bottom) * t);
}

public readonly record struct SequenceStripPoint(Vector3 Position, float Time, float Size, float Radius, Vector4? Color)
{
    public Vector3 Tangent { get; init; }
    public Vector3 Up { get; init; }
    public Vector3 Side { get; init; }
    public SequenceStripSection? Section { get; init; }
    public SequenceStripSection? Original { get; init; }

    private static Vector3 Cross(Vector3 a, Vector3 b) =>
        new(a.Y*b.Z - a.Z*b.Y, a.Z*b.X - a.X*b.Z, a.X*b.Y - a.Y*b.X);

    // FBED60 takes the cross product in new, old order and constructs
    // the inverse rotation. Do not combine the two axis products with t.
    private static Matrix4x4 Transport(Vector3 direction, Vector3 previous)
    {
        var axis = SequenceWorld.Normalize(Cross(direction, previous), out _);
        float dot = direction.X*previous.X + direction.Y*previous.Y + direction.Z*previous.Z;
        var (s, c) = AnimationTweener.SinCos(dot <= -1 ? MathF.PI : dot >= 1 ? 0 : MathF.Acos(dot));
        float t = 1 - c, x = axis.X, y = axis.Y, z = axis.Z;
        float xy = x*y*t, yz = y*z*t, xz = x*z*t;
        return new(x*x*t + c, xy - s*z, xz + s*y, 0,
            xy + s*z, y*y*t + c, yz - s*x, 0,
            xz - s*y, yz + s*x, z*z*t + c, 0,
            0, 0, 0, 1);
    }

    // FBE3D0 computes the four edges at the last two samples each time
    // the tip moves. A lone point has no oriented section yet.
    internal SequenceStripPoint Orient(SequenceStripPoint? previous, Vector3? next)
    {
        Vector3 tangent, side, up;
        if (previous is { } p)
        {
            tangent = next is { } n
                ? SequenceWorld.Normalize(SequenceWorld.Normalize(n - Position, out _) + p.Tangent, out _)
                : p.Tangent;
            var rotation = Transport(tangent, p.Tangent);
            side = SequenceWorld.Rotate(rotation, p.Side);
            up = SequenceWorld.Rotate(rotation, p.Up);
        }
        else
        {
            if (next == null) return this;
            tangent = next.Value - Position;
            float x = tangent.X, y = tangent.Y, z = tangent.Z;
            float sx = z*.09950371831655502f - y*.9950371980667114f;
            // FBE6C6 squares x before applying the squared coefficients.
            float length = MathF.Sqrt(x*x*.9900990128517151f + sx*sx + x*x*.009900989942252636f);
            side = length > 1e-6f
                ? new Vector3(sx, x*.9950371980667114f, x*-.09950371831655502f) * (1 / length)
                : Vector3.Zero;
            up = SequenceWorld.Normalize(Cross(side, tangent), out _);
        }
        float half = Radius * Size * .5f;
        var a = side * half;
        var b = up * half;
        var section = new SequenceStripSection(Position + a, Position - a, Position + b, Position - b);
        return this with { Tangent = SequenceWorld.Normalize(tangent, out _), Side = side, Up = up,
            Section = section, Original = next == null ? null : section };
    }
}

/// <summary>One BSStripPSysData circular buffer, in oldest-to-newest order.
/// A retired particle keeps its history until at most one sample remains.</summary>
public sealed class SequenceParticleStrip
{
    private const float Interval = 1 / 60f;
    private readonly SequenceStripPoint[] points;
    private readonly float duration;
    public int Count { get; private set; }
    public int Peak { get; private set; }
    public int First { get; private set; }
    public int Next { get; private set; }
    public int Capacity => points.Length;
    public float LastAppend { get; private set; }
    public float LastUpdate { get; private set; }
    public SequenceStripPoint this[int offset] => (uint)offset < Count
        ? points[(First + offset) % Capacity] : throw new ArgumentOutOfRangeException(nameof(offset));

    internal SequenceParticleStrip(ushort maxPoints)
    {
        if (maxPoints is 0 or > ushort.MaxValue - 3) throw new ArgumentOutOfRangeException(nameof(maxPoints));
        points = new SequenceStripPoint[maxPoints + 3];
        duration = maxPoints * Interval;
        Reset();
    }

    // FBDAA0 initializes each reserved slot. FBE130 reads +1C; FBDB20
    // stores append time at +20 instead, so the two clocks are distinct.
    internal void Reset()
    {
        Count = Peak = Next = 0;
        First = -1;
        LastAppend = 0;
        LastUpdate = float.MinValue;
    }

    private int Previous(int index) => index == 0 ? Capacity - 1 : index - 1;

    internal void Update(SequenceParticle particle, float time, float delta)
    {
        if (!(time - LastUpdate > delta)) return;
        if (particle.Age <= particle.LifeSpan)
        {
            if ((Count < 2 || time - LastAppend > Interval) && Count < Capacity - 1)
                LastAppend = time;
            else
            {
                Next = Previous(Next);
                Count--;
            }
            int prior = Previous(Next);
            if (Count > 0)
                points[prior] = points[prior].Orient(Count > 1 ? points[Previous(prior)] : null, particle.Position);
            else First = 0;
            var point = new SequenceStripPoint(particle.Position, time, particle.Size!.Value,
                particle.Radius!.Value, particle.Color);
            points[Next] = point.Orient(Count > 0 ? points[prior] : null, null);
            Next = (Next + 1) % Capacity;
            Peak = Math.Max(Peak, ++Count);
        }
        // FBDE70 removes complete segments. For a partially expired segment
        // the head moves from the original edges, not last frame's result.
        while (Count > 0)
        {
            ref var head = ref points[First];
            if (!(time - head.Time > duration)) break;
            int next = (First + 1) % Capacity;
            if (Count >= 2 && time - points[next].Time <= duration)
            {
                float t = (time - duration - head.Time) / (points[next].Time - head.Time);
                head = head with { Section = head.Original!.Value.Towards(points[next].Section!.Value, t) };
                break;
            }
            Count--;
            First = next;
        }
    }
}
