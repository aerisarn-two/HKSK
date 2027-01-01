using System.Numerics;
using static HKSK.Simulation.RagdollMapper;
using static HKSK.Simulation.CapsuleBoxCache;
using static HKSK.Simulation.CapsuleBoxFeatures;

namespace HKSK.Simulation;

/// <summary>One persistent CC29A0 agent. Construct at overlap creation;
/// retain through successive casts and discard on pair removal.</summary>
public sealed class CapsuleBoxAgent
{
    private readonly ProxyCapsule capsule;
    private readonly ProxyBox box;
    public CapsuleBoxFeatures Cache { get; private set; }

    public CapsuleBoxAgent(ProxyCapsule capsule, Matrix4x4 initialFrame, ProxyBox box)
    {
        this.capsule = capsule;
        this.box = box;
        Cache = new(Create(capsule, initialFrame, box));
    }

    /// <summary>Pass directly to ProxyLinearCast.Iterate.</summary>
    public ProxyClosestPoint? Closest(Matrix4x4 frame, float tolerance) => Closest(frame, tolerance, out _);

    /// <summary>Also report the selected simplex before the agent reorders its cache.</summary>
    public ProxyClosestPoint? Closest(Matrix4x4 frame, float tolerance, out CapsuleBoxSearch search)
    {
        search = CapsuleBoxSearch.Select(capsule, frame, box, Cache);
        var features = search.Features;
        var solution = features.Publish(capsule, frame, box, tolerance, search.PenetrationAxis);
        if (search.Change) Cache = features.Store(Cache);
        return solution.Hit;
    }
}

/// <summary>One C95B84 pass. The transient support set may have five
/// vertices, but at most four survive reduction. A failed reduction
/// requests penetration resolution before any cache write.</summary>
public readonly record struct CapsuleBoxPass(int[] Capsule, int[] Box, CapsuleBoxFeatures? Reduced,
    Vector3 Axis, bool SkipCapsule, int? DroppedCorner = null, bool NearTie = false);

/// <summary>C95A90 support search. Publish in solver order using the
/// optional penetration axis, then store only on Change.</summary>
public readonly partial record struct CapsuleBoxSearch(CapsuleBoxFeatures Features, bool Change,
    Vector3? PenetrationAxis = null)
{
    public static CapsuleBoxSearch Select(ProxyCapsule capsule, Matrix4x4 frame, ProxyBox box,
        CapsuleBoxFeatures cache, Action<CapsuleBoxPass>? trace = null, CapsuleBoxTrace? penetration = null)
    {
        Validate(capsule, box);
        Span<int> ids = [cache.V0, cache.V1, cache.V2, cache.V3];
        cache.Check(ids);
        var relative = Relative(frame, box.Frame);
        Span<Vertex> a = stackalloc Vertex[2], b = stackalloc Vertex[4];
        int na = cache.CountA, nb = cache.CountB;
        for (int i = 0; i < na; i++) a[i] = Endpoint(capsule, ids[i]);
        for (int i = 0; i < nb; i++) b[i] = BoxVertex(box, relative, ids[na+i]);

        bool changed = false;
        float epsilon = 1e-10f;
        Vector3 axis = default, weights = default;
        int previousB = 0;
        for (int pass = 1; pass <= 128; pass++)
        {
            epsilon *= 2;
            var beforeA = trace == null ? null : Ids(a[..na]);
            var beforeB = trace == null ? null : Ids(b[..nb]);
            int count = na + nb;
            bool skipA = false;
            int? dropped = null;
            bool nearTie = false;
            if (count == 5)
            {
                if (nb == 4)
                {
                    int drop = Tetrahedron(a[0].Point, b, out nearTie);
                    dropped = drop;
                    if (drop < 0)
                    {
                        trace?.Invoke(new(beforeA!, beforeB!, null, default, false, drop, nearTie));
                        return Penetrate(capsule, box, relative, a[..na], b[..nb], penetration);
                    }
                    b[drop] = b[--nb];
                }
                else if (!EdgeTriangle(a, b, ref na, ref nb, previousB, axis, weights, out skipA))
                {
                    trace?.Invoke(new(beforeA!, beforeB!, null, default, false));
                    return Penetrate(capsule, box, relative, a[..na], b[..nb], penetration);
                }
            }

            if (nb == 3 && !skipA)
            {
                int mask = Triangle(a[0].Point, b, out weights, out var normal);
                if (mask == 7)
                {
                    axis = normal;
                    if (float.IsNegative(Dot(a[0].Point-b[0].Point, normal)))
                    {
                        // C98358 flips all sign bits. Recomputing the cross
                        // after the swap loses negative zero on tied supports.
                        axis = -axis;
                        (b[0], b[1]) = (b[1], b[0]);
                        (weights.X, weights.Y) = (weights.Y, weights.X);
                        changed = true;
                    }
                }
                else ReduceTriangle(a[0].Point, b, ref nb, mask);
            }
            if (na == 2 && nb == 2)
            {
                int mask = SegmentPair.Closest(a[0].Point, a[1].Point-a[0].Point,
                    b[0].Point, b[1].Point-b[0].Point).Features;
                if ((mask & 3) != 0) { a[0] = a[mask & 1]; na = 1; }
                if ((mask & 12) != 0) { b[0] = b[(mask >> 2) & 1]; nb = 1; }
            }
            if (na == 2 && nb == 1) na = ReduceEdge(a, b[0].Point);
            else if (na == 1 && nb == 2) nb = ReduceEdge(b, a[0].Point);
            changed |= na + nb != count;
            previousB = nb;
            if (nb != 3)
                axis = Separation(na, nb, a[0].Point, a[1].Point, b[0].Point, b[1].Point, b[2].Point);
            CapsuleBoxFeatures reduced = na == 1
                ? new(a[0].Id, b[0].Id, nb >= 2 ? b[1].Id : 0, nb == 3 ? b[2].Id : 0, na, nb)
                : new(a[0].Id, a[1].Id, b[0].Id, nb == 2 ? b[1].Id : 0, na, nb);
            trace?.Invoke(new(beforeA!, beforeB!, reduced, axis, skipA, dropped, nearTie));

            float square = Dot(axis, axis), threshold = square * epsilon;
            if (SignedSquare(Dot(a[0].Point-b[0].Point, axis)) <= threshold || square < epsilon)
                return Penetrate(capsule, box, relative, a[..na], b[..nb], penetration);
            // Odd passes try A first. A failed support never erases an
            // active vertex. B's improvement is measured in B's local frame.
            bool odd = (pass & 1) != 0;
            if (odd && !skipA && na == 1 && ExtendA(capsule, a, -axis, threshold)) na++;
            else if (ExtendB(box, relative, b, nb, axis, threshold)) nb++;
            else if (!odd && !skipA && na == 1 && ExtendA(capsule, a, -axis, threshold)) na++;
            else return new(reduced, changed);
            changed = true;
        }
        throw new InvalidDataException("Capsule-box search did not converge.");
    }

    private readonly record struct Vertex(int Id, Vector3 Point);

    private static Vertex Endpoint(ProxyCapsule capsule, int id) => new(id, id == 0 ? capsule.Start : capsule.End);
    private static Vertex BoxVertex(ProxyBox box, Matrix4x4 relative, int id) =>
        new(id, ProxyStep.Raised(relative, Corner(box.HalfExtents, id), 0));
    private static float SignedSquare(float x) => MathF.Abs(x)*x;

    private static int[] Ids(ReadOnlySpan<Vertex> vertices)
    {
        var result = new int[vertices.Length];
        for (int i = 0; i < vertices.Length; i++) result[i] = vertices[i].Id;
        return result;
    }

    private static bool ExtendA(ProxyCapsule capsule, Span<Vertex> a, Vector3 direction, float threshold)
    {
        a[1] = Endpoint(capsule, CapsuleSupport(capsule, direction));
        return SignedSquare(Dot(a[1].Point-a[0].Point, direction)) > threshold;
    }

    private static bool ExtendB(ProxyBox box, Matrix4x4 relative, Span<Vertex> b, int count,
        Vector3 axis, float threshold)
    {
        var direction = MovementArbiter.Rotate(axis, Matrix4x4.Transpose(relative));
        int id = BoxSupport(direction);
        var point = Corner(box.HalfExtents, id);
        for (int i = 0; i < count; i++)
        {
            float improvement = SignedSquare(Dot(point-Corner(box.HalfExtents, b[i].Id), direction));
            if (i == 0 ? improvement <= threshold : improvement < threshold) return false;
        }
        b[count] = BoxVertex(box, relative, id);
        return true;
    }

    private static int ReduceEdge(Span<Vertex> edge, Vector3 point)
    {
        var delta = edge[1].Point-edge[0].Point;
        bool end = float.IsNegative(Dot(edge[1].Point-point, delta));
        if (end != float.IsNegative(Dot(edge[0].Point-point, delta))) return 2;
        if (end) edge[0] = edge[1];
        return 1;
    }

    // C981E0 tests the three open half-planes opposite the respective vertices.
    private static int Triangle(Vector3 p, ReadOnlySpan<Vertex> b, out Vector3 w, out Vector3 normal)
    {
        var x = b[0].Point;
        var y = b[1].Point;
        var z = b[2].Point;
        normal = Cross(z-y, x-z);
        w = new(Dot(Cross(p-y, z-y), normal), Dot(Cross(p-z, x-z), normal), Dot(Cross(p-x, y-x), normal));
        return (w.X < 0 ? 1 : 0) | (w.Y < 0 ? 2 : 0) | (w.Z < 0 ? 4 : 0);
    }

    private static void ReduceTriangle(Vector3 point, Span<Vertex> b, ref int count, int mask)
    {
        if (mask == 0) { count = 1; return; }
        count = 2;
        if (mask is 3 or 5 or 6)
        {
            b[mask == 3 ? 2 : mask == 5 ? 1 : 0] = b[2];
            return;
        }
        int i = mask >> 1, prev = (i+2)%3, next = (i+1)%3;
        var origin = b[i].Point;
        if (!float.IsNegative(Dot(point-origin, b[prev].Point-origin))) b[next] = b[2];
        else
        {
            b[prev] = b[2];
            if (float.IsNegative(Dot(point-origin, b[next].Point-origin)))
            {
                b[0] = b[i == 2 ? prev : i];
                count = 1;
            }
        }
    }

    // C983F0. A newly added box vertex and a newly added capsule endpoint
    // have different reduction paths. The latter reuses the prior face.
    private static bool EdgeTriangle(Span<Vertex> a, Span<Vertex> b, ref int na, ref int nb,
        int previousB, Vector3 axis, Vector3 weights, out bool skipA)
    {
        skipA = false;
        bool addedBox = previousB == 2;
        var u = b[0].Point-b[2].Point;
        var v = b[1].Point-b[2].Point;
        var normal = addedBox ? Cross(v, u) : axis;
        float start = Dot(a[0].Point-b[0].Point, normal), end = Dot(a[1].Point-b[0].Point, normal);
        bool crosses = addedBox ? float.IsNegative(start) != float.IsNegative(end) : float.IsNegative(start*end);
        if (crosses)
        {
            float t = start/(start-end);
            if (Triangle((1-t)*a[0].Point + t*a[1].Point, b, out _, out _) == 7) return false;
        }
        int drop;
        if (addedBox)
        {
            if (!crosses)
            {
                if (MathF.Abs(start) > MathF.Abs(end)) (a[0], a[1]) = (a[1], a[0]);
                if (Triangle(a[0].Point, b, out _, out _) == 7) { na = 1; return true; }
            }
            var delta = a[1].Point-a[0].Point;
            var first = SegmentPair.Closest(a[0].Point, delta, b[2].Point, v);
            var second = SegmentPair.Closest(a[0].Point, delta, b[2].Point, u);
            drop = first.SquaredDistance > second.SquaredDistance ? 1 : 0;
        }
        else
        {
            int mask = Triangle(a[1].Point, b, out var w, out _);
            if (mask == 7) { a[0] = a[1]; na = 1; skipA = true; return true; }
            var diff = w-weights;
            drop = mask switch
            {
                6 => 0, 5 => 1, 3 => 2,
                1 => diff.Y*weights.Z > diff.Z*weights.Y ? 2 : 1,
                2 => diff.Z*weights.X > diff.X*weights.Z ? 0 : 2,
                4 => diff.X*weights.Y > diff.Y*weights.X ? 1 : 0,
                _ => 0
            };
        }
        b[drop] = b[2];
        nb = 2;
        return true;
    }

    // C98D80. Rank the three faces incident on the newest point by
    // signed squared distance; C98FD0 resolves nearly equal distances.
    private static int Tetrahedron(Vector3 point, ReadOnlySpan<Vertex> b, out bool nearTie)
    {
        nearTie = false;
        Span<float> dots = stackalloc float[3];
        Span<float> ranks = stackalloc float[3];
        for (int i = 0; i < 3; i++)
        {
            var origin = b[(i+1)%3].Point;
            var normal = Cross(b[(i+2)%3].Point-origin, b[3].Point-origin);
            dots[i] = Dot(point-b[3].Point, normal);
            float square = Dot(normal, normal);
            ranks[i] = square == 0 ? BitConverter.Int32BitsToSingle(0x7f7fffee) : SignedSquare(dots[i])/square;
        }
        int best = ranks[0] > ranks[1] ? 0 : 1;
        if (ranks[2] >= ranks[best]) best = 2;
        if (ranks[best] < 1.0000001111620804e-6f) return -1;
        if (ranks[best] > 1.1f * MathF.Max(ranks[(best+1)%3], ranks[(best+2)%3])) return best;
        nearTie = true;
        for (int i = 0; i < 3; i++)
        {
            int next = (i+1)%3, prev = (i+2)%3;
            if (dots[next] < 0 || dots[prev] < 0) continue;
            var p = point-b[i].Point;
            var q = b[3].Point-b[i].Point;
            var u = b[next].Point-b[i].Point;
            var v = b[prev].Point-b[i].Point;
            dots[float.IsNegative(Dot(q,v)*Dot(p,u)-Dot(q,u)*Dot(p,v)) ? prev : next] = -1;
        }
        return dots[0] > 0 ? 0 : dots[1] > 0 ? 1 : dots[2] > 0 ? 2 : -1;
    }
}
