using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Local unkeyed Havok segments. The current closest fraction
/// is an exclusive upper bound, not a rescaling of the segment.</summary>
public static class ProxyRay
{
    private static Vector3 Mix(Vector3 a, Vector3 b, float t) => a * (1-t) + b * t;

    /// <summary>B445A0. Test the original face, without radius or extrusion.</summary>
    public static FootRayHit? Triangle(FootRay ray, ProxyTriangle triangle, float limit = 1)
    {
        if (!(limit >= 0 && float.IsFinite(limit))) throw new InvalidDataException("Invalid triangle ray limit.");
        var n = triangle.Axis;
        float plane = Dot(n, triangle.A);
        float from = Dot(n, ray.From) - plane, to = Dot(n, ray.To) - plane;
        if (!(from * to < 0 || (from == 0 && to != 0))) return null;
        float t = from / (from - to);
        if (t >= limit) return null;
        var p = Mix(ray.From, ray.To, t);
        var a = triangle.A - p;
        var b = triangle.B - p;
        var c = triangle.C - p;
        float square = Dot(n, n), edge = -.0001f * square;
        if (Dot(Cross(a, b), n) < edge || Dot(Cross(b, c), n) < edge || Dot(Cross(c, a), n) < edge) return null;
        return new(t, (from > 0 ? n : -n) * ReciprocalRoot(square));
    }

    private static void Validate(FootRay ray, float radius, float limit)
    {
        if (!(radius > 0 && limit >= 0 && float.IsFinite(limit) &&
            float.IsFinite(radius*radius + ray.From.LengthSquared() + ray.To.LengthSquared())))
            throw new InvalidDataException("Invalid local ray, radius or fraction limit.");
    }

    /// <summary>B3A9F0 and B3AF00. Sphere centered at the local origin.</summary>
    public static FootRayHit? Sphere(FootRay ray, float radius, float limit = 1)
    {
        Validate(ray, radius, limit);
        var path = ray.To-ray.From;
        float b = Dot(ray.From, path);
        if (b >= 0) return null;
        float length2 = Dot(path,path), r2 = radius*radius;
        float offset = 0;
        var p = ray.From;
        // For distant starts, recenter the quadratic at closest approach
        // to avoid cancellation. Retain the original ends for the normal.
        if (b*b > length2*r2*100)
        {
            if (length2 < r2) return null;
            offset = -b;
            p = Mix(ray.From, ray.To, offset/length2);
            b = 0;
        }
        float discriminant = b*b - (Dot(p,p)-r2)*length2;
        if (discriminant <= 0) return null;
        float numerator = (-b - MathF.Sqrt(discriminant)) + offset;
        if (numerator < 0 || numerator >= length2*limit) return null;
        float t = numerator/length2;
        return new(t, Mix(ray.From, ray.To, t) * (1/radius));
    }

    /// <summary>B3B8F0. Feature 0 or 1 is an end cap, 2 the open shaft.</summary>
    public static FootRayHit? Capsule(FootRay ray, ProxyCapsule capsule, out int feature, float limit = 1)
    {
        var (a,b,radius) = capsule;
        Validate(ray, radius, limit);
        var axis = b-a;
        float length2 = Dot(axis,axis);
        if (!(length2 > 1.1920929e-7f && float.IsFinite(length2)))
            throw new InvalidDataException("Expected a non-degenerate capsule axis.");
        feature = -1;
        var offset = a-ray.From;
        float height = -Dot(offset,axis);
        var nearest = height <= 0 ? a : height >= length2 ? b : a + axis*(height/length2);
        var delta = ray.From-nearest;
        float r2 = radius*radius;
        if (Dot(delta,delta) < r2) return null;

        // B3BF40 -> C01B60 uses infinite lines, not SegmentPair.Closest.
        var path = ray.To-ray.From;
        float product = Dot(path,path)*length2, cross = Dot(path,axis);
        float det = product-cross*cross;
        float along = Dot(offset,axis);
        float t = MathF.Abs(det) > product*9.5367431640625e-7f
            ? (length2*Dot(offset,path) - along*cross)/det : 0;
        var separation = (ray.From + path*t) - (a + axis*((cross*t-along)/length2));
        float distance2 = Dot(separation,separation);
        if (distance2 > r2) return null;

        float inv = ReciprocalRoot(length2), length = length2*inv;
        var unit = axis*inv;
        var radial = path + unit*(0f-Dot(unit,path));
        float speed2 = Dot(radial,radial);
        float enter = speed2 == 0 ? -1 : t-MathF.Sqrt((r2-distance2)/speed2);
        if (enter >= limit) return null;
        var point = Mix(ray.From,ray.To,enter);
        float start = Dot(a,unit), projection = Dot(point,unit)-start;
        if (enter >= 0 && projection > 0 && projection < length)
        {
            feature = 2;
            var n = point-Mix(a,b,projection/length);
            float square = Dot(n,n);
            return new(enter, square > 0 ? n*ReciprocalRoot(square) : default);
        }
        if (enter < 0)
        {
            var fromAxis = ray.From-Mix(a,b,(Dot(ray.From,unit)-start)/length);
            if (Dot(fromAxis,fromAxis) > r2) return null;
        }
        var center = projection > 0 ? b : a;
        var hit = Sphere(new(ray.From-center,ray.To-center,ray.Filter), radius, limit);
        if (hit != null) feature = projection > 0 ? 1 : 0;
        return hit;
    }
}
