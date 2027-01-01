using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Triangle vertex IDs passed to the optional welding callback.</summary>
public readonly record struct TriangleFeature(int Count, int A, int B = 0, int C = 0);

public enum CapsuleTriangleRoute { Rejected, Crossing, Endpoints, SharedEdges }

public readonly record struct CapsuleTriangleResult(Vector4 Start, Vector4 End, CapsuleTriangleRoute Route,
    ProxyClosestPoint? First, ProxyClosestPoint? Second, TriangleFeature FeatureA, TriangleFeature FeatureB)
{
    // C850D4 and C853C4 prefer the second distance on ties.
    public int Selected => First is { } a && (Second == null || a.Distance < Second.Value.Distance) ? 0 : 1;
    public ProxyClosestPoint? Hit(float tolerance) =>
        (Selected == 0 ? First : Second) is { } p && p.Distance < tolerance ? p : null;
}

/// <summary>C859A0 / C84F40. Local length cache and absolute planes for a
/// fixed triangle. Closest is the unwelded callback for ProxyLinearCast.</summary>
public sealed class CapsuleTriangleAgent
{
    private readonly ProxyCapsule capsule;
    public ProxyTriangle Triangle { get; }
    public Matrix4x4 Target { get; }
    private readonly float radius;
    private readonly Vector3[] vertices;
    private readonly Vector3[] sides;
    private readonly Vector3 normal;
    private readonly float offset;
    public Vector4 InverseLengths { get; }
    public float DoubleArea { get; }

    public CapsuleTriangleAgent(ProxyCapsule capsule, ProxyTriangle triangle, Matrix4x4 frame)
    {
        ProxyStep.CheckFrame(frame);
        this.capsule = capsule;
        Triangle = triangle;
        Target = frame;
        radius = triangle.Radius;
        var x = triangle.C - triangle.B;
        var y = triangle.A - triangle.C;
        var z = triangle.B - triangle.A;
        var axis = Cross(x, y);
        float square = Dot(axis, axis);
        if (!(square > 0 && radius >= 0 && float.IsFinite(square + radius)) || triangle.Extrusion != default)
            throw new NotSupportedException("Expected an ordinary, non-degenerate triangle without extrusion.");
        // C93F60 uses local vertices even for rotated collidables.
        InverseLengths = new(ReciprocalRoot(Dot(x, x)), ReciprocalRoot(Dot(y, y)),
            ReciprocalRoot(Dot(z, z)), ReciprocalRoot(square));
        DoubleArea = square * InverseLengths.W;
        offset = -InverseLengths.X * DoubleArea;
        vertices = [ProxyStep.Raised(frame, triangle.A, 0), ProxyStep.Raised(frame, triangle.B, 0),
            ProxyStep.Raised(frame, triangle.C, 0)];
        x = vertices[2] - vertices[1];
        y = vertices[0] - vertices[2];
        z = vertices[1] - vertices[0];
        normal = Cross(x, y) * InverseLengths.W;
        sides = [Cross(x * InverseLengths.X, normal), Cross(y * InverseLengths.Y, normal),
            Cross(z * InverseLengths.Z, normal)];
    }

    private Vector4 Planes(Vector3 point)
    {
        var v = point - vertices[0];
        return new((v.Y * sides[0].Y + v.X * sides[0].X) + (v.Z * sides[0].Z + offset),
            Dot(v, sides[1]), Dot(v, sides[2]), Dot(v, normal));
    }

    private static int Inside(Vector4 p) =>
        (p.X < 0 ? 1 : 0) | (p.Y < 0 ? 2 : 0) | (p.Z < 0 ? 4 : 0);

    public ProxyClosestPoint? Closest(Matrix4x4 frame, float tolerance) => Query(frame, tolerance).Hit(tolerance);

    /// <summary>Cached phantom cast. Retain the target for the separate
    /// character point filter, including rejected back faces.</summary>
    public ProxyCastHit? Cast(ProxyLinearCast input, int surfaceId, ProxyBody body, float threshold,
        int iterations, TriangleWelding? welding = null, int layer = 1,
        Action<TriangleWeldResult>? inspectWeld = null)
    {
        ProxyClosestPoint? Sample(Matrix4x4 frame, float range)
        {
            if (welding is not { } settings) return Closest(frame, range);
            var value = WeldedClosest(frame, range, settings, true, out var result);
            if (result is { } output) inspectWeld?.Invoke(output);
            return value;
        }
        var cast = input with { WeldNormal = welding != null };
        var hit = cast.Iterate(surfaceId, body, Sample, threshold, iterations,
            BitConverter.Int32BitsToSingle(0x7f7fffee), layer);
        return hit is { } h ? h with { TriangleAgent = this } : null;
    }

    /// <summary>C85161 / C85452. Iterative casts force contact acceptance;
    /// direct closest queries may drop a rejected feature.</summary>
    public ProxyClosestPoint? WeldedClosest(Matrix4x4 frame, float tolerance, TriangleWelding welding,
        bool force, out TriangleWeldResult? result)
    {
        result = null;
        var query = Query(frame, tolerance);
        var feature = query.Selected == 0 ? query.FeatureA : query.FeatureB;
        var hit = query.Hit(tolerance);
        if (hit is not { } point || feature.Count == 0) return hit;
        var center = ProxyStep.Raised(frame, (capsule.Start + capsule.End) * .5f, 0);
        var weld = welding.Apply(Triangle, Target, feature, point, center);
        result = weld;
        return weld.Status switch
        {
            TriangleWeldStatus.Rejected when !force => null,
            TriangleWeldStatus.Modified => point with { Normal = weld.Normal },
            _ => point
        };
    }

    public CapsuleTriangleResult Query(Matrix4x4 frame, float tolerance)
    {
        var (a, b, direction) = capsule.Axis(frame);
        float radii = capsule.Radius + radius, limit = radii + tolerance;
        if (!(tolerance >= 0 && float.IsFinite(limit))) throw new InvalidDataException("Invalid capsule tolerance.");
        var p = Planes(a);
        var q = Planes(b);
        if (p.X > limit && q.X > limit || p.Y > limit && q.Y > limit || p.Z > limit && q.Z > limit ||
            p.W > limit && q.W > limit || p.W < -limit && q.W < -limit)
            return new(p, q, CapsuleTriangleRoute.Rejected, null, null, default, default);

        int first = Inside(p), second = Inside(q);
        TriangleFeature face = new(3, 0, 1, 2);
        if ((p.W < 0) != (q.W < 0))
        {
            float t = p.W / (p.W - q.W);
            if (Inside(p * (1 - t) + q * t) == 7)
                return new(p, q, CapsuleTriangleRoute.Crossing, null, Crossing(a, b, p, q, radii), face, face);
        }

        // If both ends are outside the same half-plane there is a
        // single edge search. The slot stays fixed even when the mask changes.
        if ((first | second) != 7)
        {
            var shared = Edges(a, direction, first & second, 1, true, radii, out var f, out var g);
            return new(p, q, CapsuleTriangleRoute.SharedEdges, shared, null, f, g);
        }

        TriangleFeature fa = face, fb = face;
        var left = first == 7 ? Face(a, p.W, radii) : Edges(a, direction, first, 1, false, radii, out fa, out _);
        var right = second == 7 ? Face(b, q.W, radii) : Edges(a, direction, second, 2, false, radii, out fb, out _);
        return new(p, q, CapsuleTriangleRoute.Endpoints, left, right, fa, fb);
    }

    private ProxyClosestPoint Face(Vector3 point, float height, float radii) =>
        new(point + normal * ((height < 0 ? -radius : radius) - height),
            height < 0 ? -normal : normal, MathF.Abs(height) - radii);

    // C94EF7: choose the shallowest escape, first through either end,
    // then through each edge in its side/height coordinate plane.
    private ProxyClosestPoint Crossing(Vector3 a, Vector3 b, Vector4 p, Vector4 q, float radii)
    {
        ProxyClosestPoint? best = null;
        for (int i = 0; i < 2; i++)
        {
            var v = i == 0 ? p : q;
            float d = -MathF.Abs(v.W) - radii;
            if (Inside(v) != 7 || best is { } old && d <= old.Distance) continue;
            best = new((i == 0 ? a : b) + normal * ((v.W < 0 ? radius : -radius) - v.W),
                v.W < 0 ? normal : -normal, d);
        }
        var delta = q - p;
        for (int i = 0; i < 3; i++)
        {
            float x = delta[i], h = delta.W;
            float inv = 1 / (x*x + h*h);
            float det = p.W*x - p[i]*h;
            float square = det * det * inv;
            float previous = radii + (best?.Distance ?? -float.MaxValue);
            if (square >= previous * previous) continue;
            float t = -((p[i]*x + h*p.W) * inv);
            if (t <= -.0001f || t >= 1.0001f) continue;
            if (h < 0) (h, x) = (-h, -x);
            var n = Unit(sides[i] * h - normal * x);
            float depth = -MathF.Sqrt(square);
            best = new((a * (1-t) + b * t) + n * (radius - depth), n, depth - radii);
        }
        return best ?? throw new InvalidDataException("No capsule-triangle crossing feature.");
    }

    internal static Vector3 Unit(Vector3 v)
    {
        float square = Dot(v, v);
        return square == 0 ? default : v * ReciprocalRoot(square);
    }

    private ProxyClosestPoint? Edges(Vector3 start, Vector3 direction, int inside, int exclude,
        bool shared, float radii, out TriangleFeature feature, out TriangleFeature other)
    {
        ProxyClosestPoint? best = null;
        feature = other = default;
        for (int i = 0; i < 3; i++)
        {
            if ((inside & (1 << i)) != 0) continue;
            int j = (i+1)%3, k = (i+2)%3;
            var edge = vertices[k] - vertices[j];
            var pair = SegmentPair.Closest(start, direction, vertices[j], edge);
            // C95507 writes the feature even for a losing edge.
            TriangleFeature current = (pair.Features & 12) == 0 ? new(2, j, k) : new(1, j);
            if (shared && exclude == 2) other = current;
            else feature = current;
            float bound = radii + (best?.Distance ?? 1.8446726481523507e19f);
            if (pair.SquaredDistance >= bound * bound) continue;
            if ((exclude & pair.Features) != 0)
            {
                if (!shared) continue;
                exclude = 2;
            }
            var delta = pair.Delta;
            var axis = delta;
            const float tiny = 1.4210854715202004e-14f;
            if (pair.Features == 0 || pair.SquaredDistance <= tiny)
            {
                axis = Cross(direction, edge);
                if (pair.Features != 0)
                {
                    delta = sides[i];
                    if (Dot(axis, axis) <= tiny) axis = delta;
                }
            }
            var n = Unit(axis);
            float length = Dot(delta, n);
            if (length < 0) (n, length) = (-n, -length);
            best = new(pair.First + n * (radius - length), n, length - radii);
        }
        return best;
    }
}
