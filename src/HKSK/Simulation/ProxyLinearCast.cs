using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Closest point on the fixed shape. Distance is signed surface
/// separation, in Havok units. Normal points toward the moving shape.</summary>
public readonly record struct ProxyClosestPoint(Vector3 Position, Vector3 Normal, float Distance)
{
    /// <summary>Separate geometric normal for the cast's closing tests.
    /// If omitted, the reported contact normal also serves this purpose.</summary>
    public Vector3? UnweldedNormal { get; init; }
    internal Vector3 Geometric => UnweldedNormal ?? Normal;

    /// <summary>CC2B00. Static dispatch seeds a fresh simplex at every
    /// sampled frame and transforms the contact through box space.</summary>
    public static ProxyClosestPoint? CapsuleBox(ProxyCapsule capsule, Matrix4x4 frame, ProxyBox box, float tolerance)
    {
        var seed = new CapsuleBoxFeatures(CapsuleBoxCache.Create(capsule, frame, box));
        var search = CapsuleBoxSearch.Select(capsule, frame, box, seed);
        var f = search.Features;
        var solution = f.Publish(capsule, frame, box, tolerance, search.PenetrationAxis);
        if (solution.Hit is not { } hit) return null;
        var relative = CapsuleBoxCache.Relative(frame, box.Frame);
        var plane = solution.LocalPlane;
        var axis = new Vector3(plane.X, plane.Y, plane.Z);
        // C968B0 reconstructs a point on A's core. CC2C88 moves it
        // to A's surface first, then across the signed gap to B.
        var core = f.CountA == 1 ? (f.V0 == 0 ? capsule.Start : capsule.End) :
            solution.Edge ?? (ProxyStep.Raised(relative, CapsuleBoxFeatures.Corner(box.HalfExtents, f.V2), 0)
                + axis * plane.W);
        var local = core - axis * capsule.Radius - axis * hit.Distance;
        var target = MovementArbiter.Rotate(local - relative.Translation, Matrix4x4.Transpose(relative));
        return hit with { Position = ProxyStep.Raised(box.Frame, target, 0) };
    }

    /// <summary>C86A90. Sphere center in world space against an oriented
    /// box with inner half extents and a separate convex radius.</summary>
    public static ProxyClosestPoint? SphereBox(Vector3 center, float radius, ProxyBox box, float tolerance)
    {
        var (frame, half, convex) = box;
        ProxyStep.CheckFrame(frame);
        if (!(radius > 0 && tolerance >= 0 && convex >= 0 && half.X > 0 && half.Y > 0 && half.Z > 0) ||
            !float.IsFinite(center.LengthSquared() + half.LengthSquared() + radius + convex + tolerance))
            throw new InvalidDataException("Invalid sphere or box geometry.");
        var local = MovementArbiter.Rotate(center - frame.Translation, Matrix4x4.Transpose(frame));
        var excess = Vector3.Abs(local) - half;
        Vector3 normal;
        float distance;
        if (excess.X > 0 || excess.Y > 0 || excess.Z > 0)
        {
            var delta = Vector3.Max(excess, Vector3.Zero);
            float square = Dot(delta, delta);
            if (square == 0) throw new InvalidDataException("Vanishing sphere-box separation vector.");
            float inverse = ReciprocalRoot(square);
            distance = square * inverse - (radius + convex);
            if (distance > tolerance) return null;
            normal = MovementArbiter.Rotate(Vector3.CopySign(delta * inverse, local), frame);
        }
        else
        {
            // Tied nearest faces prefer Z over Y over X. Signed zero
            // takes the positive face on this inside branch.
            int i = excess.X > excess.Y ? 0 : 1;
            if (excess[i] <= excess.Z) i = 2;
            normal = i switch
            {
                0 => new(frame.M11, frame.M12, frame.M13),
                1 => new(frame.M21, frame.M22, frame.M23),
                _ => new(frame.M31, frame.M32, frame.M33)
            };
            if (local[i] < 0) normal = -normal;
            distance = (excess[i] - convex) - radius;
        }
        return new(center + normal * (-distance - radius), normal, distance);
    }
}

/// <summary>B661D0 input to a single cached agent. Frame has the cast's
/// start position, not the last accepted substep position.</summary>
public readonly record struct ProxyLinearCast(Matrix4x4 Frame, ProxySweep Query, float Tolerance,
    float MaxExtraPenetration, Vector3 Path, float Length)
{
    /// <summary>The current pair's persistent agent, when installed by
    /// FootPhantomWorld.CreateCapsuleBox. Use its Closest callback in Iterate.</summary>
    public CapsuleBoxAgent? CapsuleBox { get; internal init; }

    /// <summary>Collision input +8 selects the reported normal after refinement.</summary>
    public bool WeldNormal { get; init; }
    /// <summary>Contents of the intermediate collector's untouched normal
    /// slot. Required only for welded, zero-budget refinement.</summary>
    public Vector3? ScratchNormal { get; init; }

    /// <summary>CC1D30, instance path. The closest-point callback receives
    /// the moving transform and expanded tolerance. Supply the world's
    /// iteration threshold and budget and the collector's fraction limit.</summary>
    public ProxyCastHit? Iterate(int surfaceId, ProxyBody body, Func<Matrix4x4, float, ProxyClosestPoint?> closest,
        float threshold, int iterations, float fractionLimit = 1, int layer = 1)
        => Cast(surfaceId, body, closest, threshold, iterations, fractionLimit, layer, false);

    /// <summary>CC2120. Supply a stateless closest-point callback.
    /// The swept fraction belongs to the sampled frame, before refinement.</summary>
    public ProxyCastHit? IterateStatic(int surfaceId, ProxyBody body, Func<Matrix4x4, float, ProxyClosestPoint?> closest,
        float threshold, int iterations, float fractionLimit = 1, int layer = 1)
        => Cast(surfaceId, body, closest, threshold, iterations, fractionLimit, layer, true);

    private ProxyCastHit? Cast(int surfaceId, ProxyBody body, Func<Matrix4x4, float, ProxyClosestPoint?> closest,
        float threshold, int iterations, float fractionLimit, int layer, bool dispatcher)
    {
        if (iterations < 0 || !(threshold >= 0 && fractionLimit >= 0 && Tolerance >= 0 &&
            Length >= 0 && MaxExtraPenetration >= 0) || !float.IsFinite(threshold + Length + Tolerance + MaxExtraPenetration)
            || !float.IsFinite(Path.LengthSquared()) || !float.IsFinite(fractionLimit))
            throw new InvalidDataException("Invalid iterative cast.");
        float range = Tolerance + Length;
        if (closest(Frame, range) is not { } first) return null;
        float gap = first.Distance;
        var normal = dispatcher ? first.Normal : first.Geometric;
        ProxyCastHit? start = Query.CollectStart && gap < Tolerance
            ? new(surfaceId, first.Position, normal, body, new(gap, null), layer) : null;
        float projection = Dot(Path, first.Geometric);
        float end = gap + projection;
        if (end > 0 || projection + MaxExtraPenetration >= 0) return start;
        var point = first;
        float fraction = gap <= 0 ? 0 : gap / (gap - end);
        if (gap <= threshold)
        {
            if (dispatcher)
            {
                if (gap > 0 && gap > (gap - end) * fractionLimit) return start;
                fraction = 0;
            }
            else if (fraction > fractionLimit) return start;
        }
        else if (iterations == 0)
        {
            // CC238B skips the write of the sampled fraction. CC1F5C
            // already stored it. Both can read an unwritten normal slot.
            if (dispatcher) fraction = gap;
            if (WeldNormal) normal = ScratchNormal ??
                throw new NotSupportedException("Zero-budget welded cast needs the collector scratch normal.");
        }
        else
        {
            var frame = Frame;
            for (int i = 0; i < iterations; i++)
            {
                frame.Translation = Frame.Translation + Path * fraction;
                // CC23DE tests the collector directly. CC2036 rejects
                // the initialized maximum distance on an empty result.
                if (closest(frame, range) is not { } sample) return start;
                point = sample;
                normal = WeldNormal ? point.Normal : point.Geometric;
                float closing = -Dot(Path, point.Geometric);
                if (closing <= 0 || fraction * closing + point.Distance > closing) return start;
                if (dispatcher && point.Distance <= threshold) break;
                // CC2056 refines even the last sample, including negative
                // residual distances. The point belongs to the sampled frame.
                float refined = fraction + point.Distance / closing;
                if (refined > fractionLimit) return start;
                if (dispatcher && i == iterations-1) break;
                fraction = refined;
                if (point.Distance <= threshold) break;
            }
        }
        var contact = start ?? new ProxyCastHit(surfaceId, point.Position, normal, body, default, layer);
        return contact with { Hits = new(contact.Hits.Separation, fraction), SweptPosition = point.Position,
            SweptNormal = normal };
    }
}
