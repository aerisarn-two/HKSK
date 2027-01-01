using System.Numerics;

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
        var half = box.HalfExtents;
        if (!(half.X > 0 && half.Y > 0 && half.Z > 0 && box.ConvexRadius >= 0 && capsule.Radius > 0 &&
            capsule.Start != capsule.End && float.IsFinite(half.LengthSquared() + box.ConvexRadius +
                capsule.Radius + capsule.Start.LengthSquared() + capsule.End.LengthSquared())))
            throw new InvalidDataException("Invalid capsule-box geometry.");
        var corner = ProxyStep.Raised(relative, half, 0);
        directionA = corner - capsule.Start;
        int id = CapsuleSupport(capsule, directionA);
        var offset = corner - (id == 0 ? capsule.Start : capsule.End);
        // B37060 copies the sign bit, including negative zero.
        directionB = -MovementArbiter.Rotate(offset, Matrix4x4.Transpose(relative));
        return new(id, BoxSupport(directionB));
    }
}
