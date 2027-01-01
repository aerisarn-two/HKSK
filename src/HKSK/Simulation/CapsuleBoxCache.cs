using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Initial support vertices for a cached hkpGskBaseAgent with
/// capsule A and box B. IDs address the capsule endpoints by byte offset
/// and the box corners by XYZ sign bits. This is not a contact.</summary>
public readonly record struct CapsuleBoxCache(int CapsuleId, int BoxId)
{
    /// <summary>AA4460: B in A's local space. Subtract the translations
    /// before rotating, rather than multiplying two affine matrices.</summary>
    public static Matrix4x4 Relative(Matrix4x4 a, Matrix4x4 b)
    {
        ProxyStep.CheckFrame(a);
        ProxyStep.CheckFrame(b);
        b.Translation -= a.Translation;
        a.Translation = default;
        return MovementArbiter.Append(Matrix4x4.Transpose(a), b);
    }

    internal static int BoxSupport(Vector3 direction) =>
        (float.IsNegative(direction.X) ? 1 : 0) |
        (float.IsNegative(direction.Y) ? 2 : 0) |
        (float.IsNegative(direction.Z) ? 4 : 0);

    internal static int CapsuleSupport(ProxyCapsule capsule, Vector3 direction) =>
        RagdollMapper.Dot(capsule.End - capsule.Start, direction) < 0 ? 0 : 16;

    public static CapsuleBoxCache Create(ProxyCapsule capsule, Matrix4x4 frame, ProxyBox box) =>
        Create(capsule, frame, box, out _, out _);

    /// <summary>CC2EF0 → C95760. Start with vertex zero on each shape,
    /// then support A towards B and B towards the selected vertex of A.</summary>
    public static CapsuleBoxCache Create(ProxyCapsule capsule, Matrix4x4 frame, ProxyBox box,
        out Vector3 directionA, out Vector3 directionB)
    {
        var relative = Relative(frame, box.Frame);
        Validate(capsule, box);
        var corner = ProxyStep.Raised(relative, box.HalfExtents, 0);
        directionA = corner - capsule.Start;
        int id = CapsuleSupport(capsule, directionA);
        var offset = corner - (id == 0 ? capsule.Start : capsule.End);
        // B37060 copies the sign bit, including negative zero.
        directionB = -MovementArbiter.Rotate(offset, Matrix4x4.Transpose(relative));
        return new(id, BoxSupport(directionB));
    }

    internal static void Validate(ProxyCapsule capsule, ProxyBox box)
    {
        var half = box.HalfExtents;
        if (!(half.X > 0 && half.Y > 0 && half.Z > 0 && box.ConvexRadius >= 0 && capsule.Radius > 0 &&
            capsule.Start != capsule.End && float.IsFinite(half.LengthSquared() + box.ConvexRadius +
                capsule.Radius + capsule.Start.LengthSquared() + capsule.End.LengthSquared())))
            throw new InvalidDataException("Invalid capsule-box geometry.");
    }
}

/// <summary>Four physical vertex slots followed by the two active counts.
/// The unused suffix is preserved across queries.</summary>
public readonly record struct CapsuleBoxFeatures(int V0, int V1, int V2, int V3, int CountA, int CountB)
{
    public CapsuleBoxFeatures(CapsuleBoxCache seed) : this(seed.CapsuleId, seed.BoxId, 0, 0, 1, 1) { }

    /// <summary>C980D0: rotate the highest ID to the front of each
    /// feature, preserving triangle winding. Keep the prior unused slots.</summary>
    public CapsuleBoxFeatures Store(CapsuleBoxFeatures previous)
    {
        Span<int> ids = [V0,V1,V2,V3];
        Check(ids);
        if (CountA == 2 && V1 > V0) (ids[0], ids[1]) = (V1, V0);
        var b = ids.Slice(CountA, CountB);
        if (CountB == 2 && b[1] > b[0]) (b[0], b[1]) = (b[1], b[0]);
        if (CountB == 3)
        {
            if (b[1] > b[0] && b[1] > b[2]) (b[0], b[1], b[2]) = (b[1], b[2], b[0]);
            else if (b[2] > b[0]) (b[0], b[1], b[2]) = (b[2], b[0], b[1]);
        }
        return new(ids[0], ids[1], CountA+CountB > 2 ? ids[2] : previous.V2,
            CountA+CountB > 3 ? ids[3] : previous.V3, CountA, CountB);
    }

    internal void Check(ReadOnlySpan<int> ids)
    {
        if (CountA is < 1 or > 2 || CountB is < 1 or > 3 || CountA + CountB > 4)
            throw new InvalidDataException("Invalid capsule-box feature counts.");
        for (int i = 0; i < CountA+CountB; i++)
        {
            int first = i < CountA ? 0 : CountA;
            if ((i < CountA ? ids[i] is not (0 or 16) : (uint)ids[i] > 7) || ids[first..i].Contains(ids[i]))
                throw new InvalidDataException("Invalid capsule-box vertex ID.");
        }
    }

    internal static Vector3 Corner(Vector3 half, int id) => new(
        (id & 1) == 0 ? half.X : -half.X, (id & 2) == 0 ? half.Y : -half.Y,
        (id & 4) == 0 ? half.Z : -half.Z);

    internal static Vector3 Separation(int countA, int countB, Vector3 a, Vector3 other,
        Vector3 b, Vector3 b1, Vector3 b2)
    {
        if (countB == 3) return Cross(b2-b1, b-b2);
        if (countA == 2 && countB == 2)
        {
            var axis = Cross(other-a, b1-b);
            return float.IsNegative(Dot(a-b, axis)) ? -axis : axis;
        }
        if (countA == 1 && countB == 1) return a-b;
        var delta = countA == 2 ? other-a : b1-b;
        // C960D0 and C961D3 use the raw reciprocal-root seed here.
        var unit = delta * (1 / MathF.Sqrt(Dot(delta, delta)));
        return countA == 2 ? Cross(Cross(other-b, a-b), unit) : Cross(unit, Cross(b1-a, b-a));
    }

    /// <summary>Finish C95A90 and C977D0 from the selected simplex in
    /// solver order, before Store. Supply the C97D30 axis only when the
    /// solver took the penetration route. This does not select features.</summary>
    public CapsuleBoxSolution Publish(ProxyCapsule capsule, Matrix4x4 frame, ProxyBox box,
        float tolerance, Vector3? penetrationAxis = null)
    {
        Span<int> ids = [V0,V1,V2,V3];
        Check(ids);
        CapsuleBoxCache.Validate(capsule, box);
        var relative = CapsuleBoxCache.Relative(frame, box.Frame);
        var a = V0 == 0 ? capsule.Start : capsule.End;
        var other = V0 == 0 ? capsule.End : capsule.Start;
        Span<Vector3> corners = stackalloc Vector3[3];
        for (int i = 0; i < CountB; i++)
            corners[i] = ProxyStep.Raised(relative, Corner(box.HalfExtents, ids[CountA+i]), 0);
        var b = corners[0];
        Vector3? edge = CountA == 2 && CountB == 2
            ? SegmentPair.Closest(a, other-a, b, corners[1]-b).First : null;
        var axis = penetrationAxis ?? Separation(CountA, CountB, a, other, b, corners[1], corners[2]);

        float square = Dot(axis, axis);
        if (!(square > 0 && float.IsFinite(square) && tolerance >= 0 && float.IsFinite(tolerance)))
            throw new InvalidDataException("Invalid capsule-box separation input.");
        var normal = axis * ReciprocalRoot(square);
        float distance = Dot(a-b, normal);
        float gap = distance - capsule.Radius - box.ConvexRadius;
        ProxyClosestPoint? hit = null;
        if (gap < tolerance)
        {
            var local = CountA == 1 ? a + normal * (box.ConvexRadius - distance) :
                CountB == 1 ? b + normal * box.ConvexRadius : edge!.Value + normal * (box.ConvexRadius - distance);
            hit = new(ProxyStep.Raised(frame, local, 0), MovementArbiter.Rotate(normal, frame), gap);
        }
        return new(axis, new(normal, distance), edge, hit);
    }
}

public readonly record struct CapsuleBoxSolution(Vector3 Axis, Vector4 LocalPlane, Vector3? Edge, ProxyClosestPoint? Hit);
