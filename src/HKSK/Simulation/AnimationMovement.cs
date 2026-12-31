using System.Numerics;
using HKSK.Cache;

namespace HKSK.Simulation;

/// <summary>One resolved playing entry. Null means no matching movement block.</summary>
public readonly record struct PlayingMotion(CacheSampler? Cache, float LocalTime, float Rate,
    float Weight, bool Mirrored = false);

public readonly record struct CollectedMotion(float PoseWeight, PlayingMotion Motion);
public readonly record struct MovementBinding(int CacheIndex, int DenseIndex, ClipMovement? Movement);

/// <summary>AE 32703 output in actor coordinates, before controller or collision response.</summary>
public readonly record struct MovementRequest(Vector3 Translation, Vector3 Angles, float TotalWeight)
{
    public bool Available => TotalWeight > 0;
}

public static class AnimationMovement
{
    /// <summary>AE 32585. Resolve the file's join key, independently of the character's animation list.</summary>
    public static MovementBinding Resolve(AnimationDataProject project, ClipGeneratorEntry entry)
    {
        int key = entry.CacheIndex;
        if (key is < short.MinValue or > short.MaxValue)
            throw new InvalidDataException($"Invalid movement key for {entry.Name}: {key}.");
        var blocks = project.Movements?.Movements;
        int index = key < 0 ? key : blocks?.FindIndex(m => m.CacheIndex == key) ?? -1;
        if (index > short.MaxValue) throw new InvalidDataException("Too many movement blocks.");
        return new(key, index, index < 0 ? null : blocks![index]);
    }

    /// <summary>One direct clip child, with its resolved generator weight (AE 65237).</summary>
    public static CollectedMotion? Collect(PlayingMotion child, float offset, float weight, float worldWeight,
        bool forceActive = false)
    {
        if (weight == 0 && !forceActive) return null;
        return new(weight, child with { LocalTime = child.LocalTime + offset, Weight = child.Weight * (weight * worldWeight) });
    }

    /// <summary>Evaluate the animation-driven agent after collection, in playing-entry order.</summary>
    public static MovementRequest Request(ReadOnlySpan<PlayingMotion> entries, float dt, float scale = 1)
    {
        if (!(dt > 0 && scale >= 0 && float.IsFinite(dt) && float.IsFinite(scale)))
            throw new ArgumentOutOfRangeException();
        Vector3 position = default, angles = default;
        float weight = 0;
        foreach (var e in entries)
        {
            if (!float.IsFinite(e.Weight) || !float.IsFinite(e.LocalTime) || !float.IsFinite(e.Rate))
                throw new ArgumentException("Nonfinite playing entry.");
            if (e.Cache == null || e.Weight <= 0) continue;
            // Both samples clamp independently. This is not a transported HKX loop delta.
            float t = e.LocalTime, before = t - dt * e.Rate;
            var d = (e.Cache.Translation(t) - e.Cache.Translation(before)) * e.Weight;
            var a = e.Cache.Rotation(before);
            a.W = -a.W;
            var b = e.Cache.Rotation(t);
            // 32727 multiplies in WXYZ order; retain its float evaluation order.
            var q = new Quaternion(
                a.X*b.W + b.X*a.W + a.Y*b.Z - a.Z*b.Y,
                a.Y*b.W + b.Y*a.W + a.Z*b.X - a.X*b.Z,
                b.Z*a.W + a.Z*b.W + a.X*b.Y - a.Y*b.X,
                a.W*b.W - b.X*a.X - b.Y*a.Y - a.Z*b.Z);
            var r = Euler(q);
            // 548B38..548BAF rounds each product before summing X, Y, Z.
            // TransformNormal can fuse multiply-adds and change the request.
            var m = Matrix4x4.CreateFromQuaternion(a);
            d = new(d.X * m.M11 + d.Y * m.M21 + d.Z * m.M31,
                d.X * m.M12 + d.Y * m.M22 + d.Z * m.M32,
                d.X * m.M13 + d.Y * m.M23 + d.Z * m.M33);
            if (e.Mirrored)
            {
                d.X = -d.X;
                r.Y = -r.Y;
                r.Z = -r.Z;
            }
            position += d;
            angles += r * e.Weight;
            weight += e.Weight;
        }
        if (weight == 0) return default;
        float factor = 1 / weight;
        return new(position * factor * scale, angles * factor, weight);
    }

    // AE 70232 reads a column-vector matrix. System.Numerics stores the transpose.
    private static Vector3 Euler(Quaternion q)
    {
        var m = Matrix4x4.CreateFromQuaternion(q);
        float pitch = MathF.Asin(Math.Clamp(m.M23, -1, 1));
        if (MathF.Abs(pitch) >= MathF.PI / 2)
            return new(-pitch, 0, (pitch > 0 ? 1 : -1) * Atan2(m.M31, m.M11));
        return new(-pitch, -Atan2(-m.M13, m.M33), -Atan2(-m.M21, m.M22));
    }

    // AE 70689 has a polynomial approximation visible even in small yaw steps.
    private static float Atan2(float y, float x)
    {
        if (y == 0) return x < 0 ? MathF.PI : 0;
        if (x == 0) return MathF.CopySign(MathF.PI / 2, y);
        bool steep = MathF.Abs(y) > MathF.Abs(x);
        float t = steep ? x / y : y / x;
        float s = t * t;
        float a = ((((.0208351f * s - .085133f) * s + .180141f) * s - .3302995f) * s + .999866f) * t;
        if (steep) a = MathF.CopySign(MathF.PI / 2, t) - a;
        return x < 0 ? a + MathF.CopySign(MathF.PI, y) : a;
    }
}
