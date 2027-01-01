using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Ordinary hkpTriangleShape. Vertices are local; B444D0 adds
/// the extrusion directly to the transformed bounds.</summary>
public readonly record struct ProxyTriangle(Vector3 A, Vector3 B, Vector3 C, float Radius = 0,
    Vector3 Extrusion = default)
{
    internal Vector3 Axis => Cross(B - A, C - A);

    public SweepBounds Bounds(Matrix4x4 frame, float tolerance)
    {
        ProxyStep.CheckFrame(frame);
        if (!(Radius >= 0 && tolerance >= 0)) throw new InvalidDataException("Invalid triangle padding.");
        var a = ProxyStep.Raised(frame, A, 0);
        var b = ProxyStep.Raised(frame, B, 0);
        var c = ProxyStep.Raised(frame, C, 0);
        var min = Vector3.Min(Vector3.Min(a, b), c);
        var max = Vector3.Max(Vector3.Max(a, b), c);
        var pad = new Vector3(Radius + tolerance);
        SweepBounds bounds = new(Vector3.Min(min, min + Extrusion) - pad, Vector3.Max(max, max + Extrusion) + pad);
        bounds.Validate();
        return bounds;
    }

    /// <summary>10941A0: signed agreement with the world-space contact
    /// normal. Uses vertex winding, independently of the ray direction.</summary>
    public float Agreement(Matrix4x4 frame, Vector3 normal)
    {
        ProxyStep.CheckFrame(frame);
        var axis = Axis;
        float square = Dot(axis, axis);
        return square == 0 ? 0 : Dot(MovementArbiter.Rotate(axis * ReciprocalRoot(square), frame), normal);
    }
}

public enum ProxyPointKind { Other, Face, Oblique }
public readonly record struct ProxyCollectedPoint(ProxyCollectorPoint Point, ProxyPointKind Kind)
{
    // Keep velocity and layer associated with the offer through tail swaps.
    internal int Offer { get; init; }
}

/// <summary>10DD570 point array for one cast. Pass the start collector
/// when constructing the sweep collector. Reset clears only this array.</summary>
public sealed class ProxyPointCollector(ProxyPointCollector? start = null, ProxyCollectorHistory? history = null)
{
    // 10DD3D0 starts with eight inline entries. AA3780 doubles capacity
    // when the allocator returns exactly the requested number of bytes.
    private readonly List<ProxyCollectedPoint> points = new(8);
    public IReadOnlyList<ProxyCollectedPoint> Points => points;
    public int Capacity => points.Capacity;
    public void Reset() => points.Clear();

    // B3A110 / 7E9810. Partition on the middle fraction, including
    // equal-fraction swaps. The second partition is a tail loop.
    internal void SortSweeps() => Sort(0, points.Count-1);

    private void Sort(int left, int right)
    {
        while (left < right)
        {
            int i = left, j = right;
            float pivot = points[(left+right)/2].Point.Distance;
            while (i <= j)
            {
                while (points[i].Point.Distance < pivot) i++;
                while (points[j].Point.Distance > pivot) j--;
                if (i > j) break;
                (points[i], points[j]) = (points[j], points[i]);
                i++;
                j--;
            }
            Sort(left, j);
            left = i;
        }
    }

    public void Add(ProxyCollectorPoint point, int bodyType, uint filter, ProxyTriangle? triangle = null,
        Matrix4x4? frame = null) => Add(point, bodyType, filter, triangle, frame, 0);

    internal void Add(ProxyCollectorPoint point, int bodyType, uint filter, ProxyTriangle? triangle,
        Matrix4x4? frame, int offer)
    {
        if (!(history?.Add(point, bodyType, filter) ?? ProxyCollectorHistory.Accepts(bodyType, filter))) return;
        if (triangle is not { } face)
        {
            points.Add(new(point, ProxyPointKind.Other) { Offer = offer });
            return;
        }
        float score = face.Agreement(frame ?? Matrix4x4.Identity, point.Normal);
        if (score >= 0)
            points.Add(new(point, score > .9999619126319885f ? ProxyPointKind.Face : ProxyPointKind.Oblique)
                { Offer = offer });

        // 10DDAD0 runs even for back faces. Its first loop skips the
        // immediately preceding point, unlike the linked-array loop.
        for (int i = points.Count-1; i > 0; i--)
            for (int j = i-2; j >= 0; j--)
                if (Cull(i, points[j])) break;
        if (start != null)
            for (int j = start.points.Count-1; j >= 0; j--)
                for (int i = points.Count-1; i >= 0; i--)
                    Cull(i, start.points[j]);
    }

    private bool Cull(int index, ProxyCollectedPoint plane)
    {
        var candidate = points[index];
        if (plane.Kind != ProxyPointKind.Face || candidate.Kind == ProxyPointKind.Face ||
            Dot(plane.Point.Position - candidate.Point.Position, plane.Point.Normal) <= 0) return false;
        points[index] = points[^1];
        points.RemoveAt(points.Count-1);
        return true;
    }
}
