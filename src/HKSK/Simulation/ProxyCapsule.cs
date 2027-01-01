using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>C01870. First is on the moving segment, Delta points from the
/// fixed segment to First. Bits 1/2 select the moving end/start, 4/8 the
/// fixed end/start. Zero means neither parameter was clamped.</summary>
public readonly record struct SegmentPair(Vector3 First, Vector3 Delta, float SquaredDistance, int Features)
{
    public static SegmentPair Closest(Vector3 a, Vector3 directionA, Vector3 b, Vector3 directionB)
    {
        var offset = b - a;
        float ab = Dot(directionA, directionB);
        float da = Dot(directionA, offset), db = Dot(directionB, offset);
        float aa = Dot(directionA, directionA), bb = Dot(directionB, directionB);
        float product = aa * bb, square = ab * ab;
        float denominator = MathF.Abs(product - square);
        float numerator = da * bb - db * ab;
        // The multiplied comparison also selects the end for parallel
        // segments (both products are zero), before projecting onto B.
        float s;
        int flags;
        if (numerator * denominator >= denominator * denominator) (s, flags) = (1, 1);
        else if (numerator <= 0) (s, flags) = (0, 2);
        else if (denominator <= (square + product) * 9.5367431640625e-7f) (s, flags) = (1, 1);
        else (s, flags) = (numerator / denominator, 0);

        float t = ab * s - db;
        if (t >= bb || t <= 0)
        {
            (t, flags) = t >= bb ? (1, 4) : (0, 8);
            s = ab * t + da;
            if (s <= 0) { s = 0; flags |= 2; }
            else if (s >= aa) { s = 1; flags |= 1; }
            else s /= aa;
        }
        else t /= bb;

        var point = directionA * s + a;
        var delta = point - (directionB * t + b);
        float distance = Dot(delta, delta);
        if (!float.IsFinite(distance)) throw new InvalidDataException("Invalid segment pair.");
        return new(point, delta, distance, flags);
    }
}

/// <summary>Local endpoints and convex radius of an hkpCapsuleShape.</summary>
public readonly record struct ProxyCapsule(Vector3 Start, Vector3 End, float Radius)
{
    internal (Vector3 Start, Vector3 End, Vector3 Direction) Axis(Matrix4x4 frame)
    {
        ProxyStep.CheckFrame(frame);
        var start = ProxyStep.Raised(frame, Start, 0);
        var end = ProxyStep.Raised(frame, End, 0);
        var axis = end - start;
        if (!(Radius > 0 && float.IsFinite(Radius) && Dot(axis, axis) > 0 && float.IsFinite(Dot(axis, axis))))
            throw new InvalidDataException("Expected a non-degenerate capsule.");
        return (start, end, axis);
    }

    internal static Vector3 Perpendicular(Vector3 axis)
    {
        var diagonal = Cross(axis, Vector3.One);
        var x = Cross(axis, Vector3.UnitX);
        return Dot(diagonal, diagonal) < Dot(x, x) ? x : diagonal;
    }

    private static ProxyClosestPoint Contact(Vector3 point, Vector3 normal, float square, float radius, float radii)
    {
        normal *= ReciprocalRoot(Dot(normal, normal));
        float length = MathF.Sqrt(square);
        return new(point + normal * (radius - length), normal, length - radii);
    }

    /// <summary>C81C70. Moving sphere against this fixed capsule.</summary>
    public ProxyClosestPoint? Sphere(Vector3 center, float radius, Matrix4x4 frame, float tolerance) =>
        Sphere(center, radius, frame, tolerance, out _, out _);

    public ProxyClosestPoint? Sphere(Vector3 center, float radius, Matrix4x4 frame, float tolerance,
        out Vector3 axisPoint, out int feature)
    {
        var (start, end, axis) = Axis(frame);
        float radii = Radius + radius, limit = radii + tolerance;
        if (!(radius > 0 && tolerance >= 0 && float.IsFinite(limit) && float.IsFinite(center.LengthSquared())))
            throw new InvalidDataException("Invalid sphere-capsule input.");

        // C01AC0 returns the original endpoint rather than reconstructing
        // it from the rounded segment direction.
        float projection = Dot(center - start, axis), length2 = Dot(axis, axis);
        if (projection <= 0) (axisPoint, feature) = (start, 8);
        else if (projection >= length2) (axisPoint, feature) = (end, 4);
        else (axisPoint, feature) = (start + axis * (projection / length2), 0);
        var delta = center - axisPoint;
        float square = Dot(delta, delta);
        if (square >= limit * limit) return null;
        return Contact(center, square > 0 ? delta : Perpendicular(axis), square, Radius, radii);
    }

    /// <summary>C94190 with C84B20's strict distance test. The three
    /// slots correspond to the closest pair and the two aligned ends.
    /// Empty slots must not be compacted before updating agent IDs.</summary>
    public void Contacts(Matrix4x4 frame, ProxyCapsule other, Matrix4x4 otherFrame,
        float tolerance, Span<ProxyClosestPoint?> points)
    {
        if (points.Length != 3 || tolerance < 0 || !float.IsFinite(tolerance))
            throw new ArgumentException("Expected three feature slots and a finite nonnegative tolerance.");
        points.Clear();
        var (a, endA, u) = Axis(frame);
        var (b, endB, v) = other.Axis(otherFrame);
        float ab = Dot(u,v);
        if (ab < 0)
        {
            (a,endA) = (endA,a);
            u = -u;
            ab = -ab;
        }
        var pair = SegmentPair.Closest(a,u,b,v);
        const float epsilon = 1.1920929e-7f;
        float length = MathF.Sqrt(pair.SquaredDistance);
        float radii = Radius + other.Radius, distance = length - radii;
        if (distance >= MathF.Max(epsilon,tolerance)) return;
        Vector3 normal;
        if (length < epsilon)
        {
            normal = Perpendicular(u);
            normal *= ReciprocalRoot(Dot(normal,normal));
            length = 0;
        }
        else normal = pair.Delta * (1f/length);
        if (distance < tolerance)
            points[0] = new(pair.First + normal*(other.Radius-length),normal,distance);

        float aa = Dot(u,u), bb = Dot(v,v), product = aa*bb;
        if (MathF.Abs(product-ab*ab) > aa*.2f*bb) return;
        float inverse = 1f/product, invA = bb*inverse, invB = aa*inverse;
        float da = Dot(b-a,u), db = -Dot(b-a,v);
        for (int k = 1; k <= 2; k++)
        {
            if (k == 2)
            {
                a = endA;
                b = endB;
                u = -u;
                v = -v;
                da = (aa-da)-ab;
                db = (bb-db)-ab;
            }
            if ((pair.Features & (k == 1 ? 10 : 5)) != 0 || da > aa || db > bb) continue;
            if (db > 0 && (da <= 0 || db*db*invB <= da*da*invA))
                b += v*(db*invB);
            else if (da > 0)
                a += u*(da*invA);
            var delta = a-b;
            float square = Dot(delta,delta), limit = radii+tolerance;
            if (square >= limit*limit) continue;
            var axis = square > epsilon ? delta*ReciprocalRoot(square) : normal;
            float d = MathF.Sqrt(square);
            if (d-radii < tolerance) points[k] = new(a + axis*(other.Radius-d),axis,d-radii);
        }
    }

    /// <summary>C84390 and C948D0. Both frames are absolute. The contact
    /// is on the other capsule and the normal points towards this one.</summary>
    public ProxyClosestPoint? Closest(Matrix4x4 frame, ProxyCapsule other, Matrix4x4 otherFrame, float tolerance) =>
        Closest(frame, other, otherFrame, tolerance, out _);

    public ProxyClosestPoint? Closest(Matrix4x4 frame, ProxyCapsule other, Matrix4x4 otherFrame,
        float tolerance, out SegmentPair pair)
    {
        var (a, _, u) = Axis(frame);
        var (b, _, v) = other.Axis(otherFrame);
        pair = SegmentPair.Closest(a, u, b, v);
        float radii = Radius + other.Radius, limit = radii + tolerance;
        if (!(tolerance >= 0 && float.IsFinite(limit))) throw new InvalidDataException("Invalid capsule tolerance.");
        if (pair.SquaredDistance > limit * limit) return null;

        Vector3 normal;
        if (pair.Features != 0 && pair.SquaredDistance > 0) normal = pair.Delta;
        else
        {
            var cross = Cross(u, v);
            if (pair.Features == 0 && Dot(cross, cross) > 1.1920929e-7f)
                normal = Dot(cross, pair.Delta) < 0 ? -cross : cross;
            else normal = Perpendicular(u);
        }
        return Contact(pair.First, normal, pair.SquaredDistance, other.Radius, radii);
    }
}
