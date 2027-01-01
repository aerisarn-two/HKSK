using System.Numerics;
using static HKSK.Simulation.RagdollMapper;
using static HKSK.Simulation.CapsuleBoxCache;

namespace HKSK.Simulation;

/// <summary>One vertex of the difference polytope, in capsule space.</summary>
public readonly record struct CapsuleBoxVertex(int A, int B, Vector3 Delta);

/// <summary>Optional diagnostics for the C97D30 branch of a single query.</summary>
public sealed class CapsuleBoxTrace
{
    public CapsuleBoxVertex[] Seed { get; internal set; } = [];
    public List<(Vector3 Direction, Vector3 Translation, CapsuleBoxVertex Vertex)> Supports { get; } = [];
    public List<CapsuleBoxVertex[]> Hulls { get; } = [];
    public List<CapsuleBoxVertex[]> Walk { get; } = [];
}

public readonly partial record struct CapsuleBoxSearch
{
    // C97D30 constructs paired vertices, not the Cartesian product. In
    // particular an edge pair starts the expansion from a single point.
    private static CapsuleBoxSearch Penetrate(ProxyCapsule capsule, ProxyBox box, Matrix4x4 relative,
        ReadOnlySpan<Vertex> a, ReadOnlySpan<Vertex> b, CapsuleBoxTrace? trace)
    {
        int count = b.Length < 3 ? 1 : a.Length+b.Length-1;
        var points = new CapsuleBoxVertex[55];
        for (int i = 0; i < count; i++)
        {
            var x = i < b.Length ? a[0] : a[1];
            var y = b[i % b.Length];
            points[i] = new(x.Id, y.Id, x.Point-y.Point);
        }
        if (trace != null) trace.Seed = points[..count];
        var solver = new Expansion(capsule, box, relative, points, trace);
        var face = solver.Resolve(count);
        Span<Vertex> ends = stackalloc Vertex[3], corners = stackalloc Vertex[3];
        for (int i = 0; i < 3; i++)
        {
            var vertex = points[face[i]];
            ends[i] = Endpoint(capsule, vertex.A);
            corners[i] = BoxVertex(box, relative, vertex.B);
        }
        int na = Unique(ends), nb = Unique(corners);
        if (na == 2 && nb == 3)
        {
            // C979E0 prefers the first interior projection. Otherwise
            // keep the nearest edge, filling its opposite slot from the tail.
            for (int i = 0; i < 2; i++)
                if (Triangle(ends[i].Point, corners, out _, out _) == 7)
                {
                    ends[0] = ends[i];
                    na = 1;
                    break;
                }
            if (na == 2)
            {
                int best = 0;
                float minimum = float.MaxValue;
                for (int i = 0; i < 3; i++)
                {
                    var origin = corners[i].Point;
                    var pair = SegmentPair.Closest(ends[0].Point, ends[1].Point-ends[0].Point,
                        origin, corners[(i+1)%3].Point-origin);
                    if (pair.SquaredDistance < minimum) (best, minimum) = (i, pair.SquaredDistance);
                }
                corners[(best+2)%3] = corners[2];
                nb = 2;
            }
        }
        CapsuleBoxFeatures features = na == 1
            ? new(ends[0].Id, corners[0].Id, nb > 1 ? corners[1].Id : 0, nb > 2 ? corners[2].Id : 0, na, nb)
            : new(ends[0].Id, ends[1].Id, corners[0].Id, nb > 1 ? corners[1].Id : 0, na, nb);
        return new(features, true, -face.Normal);

        static int Unique(Span<Vertex> v)
        {
            int n = v[2].Id == v[1].Id || v[2].Id == v[0].Id ? 2 : 3;
            if (v[0].Id == v[1].Id) v[0] = v[--n];
            return n;
        }
    }

    private readonly record struct Face(int A, int B, int C, Vector3 Normal, float Distance)
    {
        public int this[int i] => i == 0 ? A : i == 1 ? B : C;
    }

    private sealed class Expansion(ProxyCapsule capsule, ProxyBox box, Matrix4x4 relative,
        CapsuleBoxVertex[] points, CapsuleBoxTrace? trace)
    {
        private const float Tolerance = .0001f;
        private readonly Face[] faces = new Face[100];
        private readonly Stack<int> free = new();
        private int size;
        private Matrix4x4 transform = relative;

        private CapsuleBoxVertex Support(Vector3 direction)
        {
            var a = Endpoint(capsule, CapsuleSupport(capsule, direction));
            int id = BoxSupport(MovementArbiter.Rotate(-direction, Matrix4x4.Transpose(transform)));
            CapsuleBoxVertex vertex = new(a.Id, id, a.Point - BoxVertex(box, transform, id).Point);
            trace?.Supports.Add((direction, transform.Translation, vertex));
            return vertex;
        }

        private Vector3 P(int i) => points[i].Delta;
        private static float Square(Vector3 v) => Dot(v, v);
        private static Vector3 Unit(Vector3 v) => v * ReciprocalRoot(Square(v));
        private Vector3 Normal(int a, int b, int c) => Cross(P(a)-P(b), P(b)-P(c));

        private (CapsuleBoxVertex Vertex, float Gain) Farthest(Vector3 direction)
        {
            var plus = Support(direction);
            var minus = Support(-direction);
            float first = Dot(plus.Delta-P(0), direction), second = Dot(minus.Delta-P(0), -direction);
            return float.IsNegative(first-second) ? (minus, second) : (plus, first);
        }

        // CC5600 grows the seed to a non-coplanar tetrahedron.
        private bool Initialize(int count)
        {
            const float square = Tolerance*Tolerance;
            if (count == 4 && Volume()) return true;
            if (count >= 3 && Square(Normal(0,1,2)) == 0) count = 2;
            if (count == 2 && Square(P(0)-P(1)) <= square) count = 1;
            if (count == 0 || count == 1 && Square(P(0)) <= square)
            {
                var offset = transform.Translation;
                points[0] = Support(Square(offset) > square ? -offset : Vector3.UnitY);
                if (Square(P(0)) <= square) throw new NotSupportedException("Degenerate GSK point.");
                count = 1;
            }
            if (count == 1)
            {
                var plus = Support(P(0));
                var minus = Support(-P(0));
                points[1] = Square(plus.Delta-P(0)) >= Square(minus.Delta-P(0)) ? plus : minus;
                count = 2;
            }
            if (count == 2)
            {
                var axis = P(0)-P(1);
                if (Square(axis) <= square) return false;
                var perpendicular = ProxyCapsule.Perpendicular(axis);
                var u = Farthest(Unit(perpendicular));
                var v = Farthest(Unit(Cross(axis, perpendicular)));
                points[2] = u.Gain > v.Gain ? u.Vertex : v.Vertex;
            }
            var normal = Normal(0,1,2);
            if (Square(normal) == 0) throw new NotSupportedException("Degenerate GSK triangle.");
            var top = Farthest(Unit(normal));
            if (top.Gain < Tolerance) throw new NotSupportedException("Flat GSK hull.");
            points[3] = top.Vertex;
            return Volume();

            bool Volume()
            {
                var n = Normal(0,1,2);
                float height = Dot(P(3)-P(0), n);
                return height*height > Square(n)*square;
            }
        }

        private Face Plane(int a, int b, int c)
        {
            var n = Normal(a,b,c);
            if (Square(n) == 0) return default;
            n = Unit(n);
            return new(a,b,c,n,Dot(P(a),n));
        }

        public Face Resolve(int count)
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                if (attempt == 1) count = 1;
                else if (attempt > 1)
                {
                    // CC65E0 uses the attempt number, not the graph RNG.
                    int bits = unchecked(12345-attempt*0x3e39b193) & int.MaxValue;
                    transform.Translation += new Vector3(bits*4.656612873077393e-10f*.0002f-1.999999810209374e-8f);
                    count = 0;
                }
                if (!Initialize(count)) continue;
                trace?.Hulls.Add(points[..4]);
                free.Clear();
                size = 4;
                bool flip = !float.IsNegative(Dot(P(0)-P(1), Plane(1,2,3).Normal));
                int x = flip ? 1 : 0, y = 1-x;
                faces[0] = Plane(x,2,y);
                faces[1] = Plane(x,y,3);
                faces[2] = Plane(x,3,2);
                faces[3] = Plane(y,2,3);
                for (int i = 4; i < points.Length; i++)
                {
                    int best = 0;
                    for (int j = 1; j < size; j++)
                        if (faces[j].Distance < faces[best].Distance) best = j;
                    var face = faces[best];
                    points[i] = Support(face.Normal);
                    if (Dot(P(i)-P(face.A), face.Normal) < Tolerance ||
                        Dot(P(i)-P(face.B), face.Normal) < Tolerance ||
                        Dot(P(i)-P(face.C), face.Normal) < Tolerance)
                        return Finish(best);
                    if (!Expand(best, i)) break;
                    if (i == points.Length-1) throw new NotSupportedException("GSK expansion limit.");
                }
            }
            throw new NotSupportedException("GSK restart limit.");
        }

        // Look up the opposite half-edge by vertex index (never by
        // coordinates: separate support requests can be coincident).
        private int Neighbor(int a, int b)
        {
            for (int i = 0; i < size; i++)
            {
                var f = faces[i];
                if (f.A == b && f.B == a || f.B == b && f.C == a || f.C == b && f.A == a) return i;
            }
            throw new InvalidDataException("Open GSK hull.");
        }

        // CC8BE0 visits visible faces depth first. CC8500 reuses them in
        // reverse completion order, starting at the last boundary edge.
        private bool Expand(int first, int point)
        {
            const float epsilon = 1e-7f;
            float low = epsilon, high = float.MaxValue;
            var state = new int[size];
            var boundary = new Dictionary<int, int>();
            int start = -1;
            state[first] = 1;
            if (!Visit(first) || boundary.Count == 0) return false;
            foreach (int i in free) faces[i] = new(-1,-1,-1,default,float.MaxValue);
            int end = start;
            for (int j = 0; j < boundary.Count; j++)
            {
                if (!boundary.TryGetValue(end, out int next)) return false;
                int slot = free.Count > 0 ? free.Pop() : size++;
                if (slot >= faces.Length) throw new NotSupportedException("GSK face limit.");
                faces[slot] = Plane(next,end,point);
                if (faces[slot].Normal == default) return false;
                end = next;
            }
            return end == start;

            bool Visit(int index)
            {
                var face = faces[index];
                for (int j = 0; j < 3; j++)
                {
                    int a = face[j], b = face[(j+1)%3];
                    int other = Neighbor(a,b);
                    if (state[other] == 0)
                    {
                        var f = faces[other];
                        float d = Dot(P(point)-P(f.A),f.Normal);
                        state[other] = d > low ? 1 : 2;
                        if (d > low) high = MathF.Min(d,high);
                        else low = MathF.Max(low,d+epsilon);
                        if (high <= low || state[other] == 1 && !Visit(other)) return false;
                    }
                    if (state[other] == 2)
                    {
                        if (!boundary.TryAdd(b,a)) return false;
                        start = b;
                    }
                }
                free.Push(index);
                return true;
            }
        }

        private Face Finish(int index)
        {
            for (int step = 0; step < 10; step++)
            {
                var f = faces[index];
                trace?.Walk.Add([points[f.A],points[f.B],points[f.C]]);
                // C93590 uses the middle vertex as origin.
                var p = P(f.B);
                var u = P(f.A)-p;
                var v = P(f.C)-p;
                float uv = Dot(u,v), det = Square(u)*Square(v)-uv*uv;
                if (det <= 0) throw new NotSupportedException("Degenerate GSK projection.");
                float x = Dot(p,v)*uv-Dot(p,u)*Square(v), z = Dot(p,u)*uv-Dot(p,v)*Square(u);
                if (x >= 0 && z >= 0 && det-x-z >= 0) return f;
                index = Walk(index);
            }
            return faces[index];
        }

        // CC8300 crosses the first eligible edge, skipping the way back.
        private int Walk(int index)
        {
            HashSet<int> seen = [];
            int previous = -1;
            float distance = faces[index].Distance;
            while (seen.Add(index))
            {
                var f = faces[index];
                int next = -1;
                for (int j = 0; j < 3; j++)
                {
                    int a = f[j], b = f[(j+1)%3];
                    var edge = P(b)-P(a);
                    float side = Dot(Cross(edge,f.Normal),P(a));
                    if (SignedSquare(side) >= Square(edge)*(-1e-5f*1e-5f)) continue;
                    int other = Neighbor(a,b);
                    if (other == previous || distance > 0 && distance*.9f > faces[other].Distance) continue;
                    next = other;
                    break;
                }
                if (next < 0) break;
                (previous,index) = (index,next);
            }
            return index;
        }
    }
}
