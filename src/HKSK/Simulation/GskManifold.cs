using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>C99170 and C99320: feature matching and old-point verification
/// for a capsule against a box. The two orders differ even for two points.</summary>
internal static class GskManifold
{
    private static bool Same(CapsuleBoxFeatures a, CapsuleBoxFeatures b) =>
        a.CountA == b.CountA && a.CountB == b.CountB && a.V0 == b.V0 && a.V1 == b.V1 &&
        (a.CountA+a.CountB < 3 || a.V2 == b.V2) && (a.CountA+a.CountB < 4 || a.V3 == b.V3);

    private static bool SharedVertex(CapsuleBoxFeatures a, CapsuleBoxFeatures b) =>
        a.CountA == 1 && b.CountA == 1 && a.V0 == b.V0 ||
        a.CountB == 1 && b.CountB == 1 && (a.CountA == 1 ? a.V1 : a.V2) == (b.CountA == 1 ? b.V1 : b.V2);

    internal static List<GskContact> Retain(List<GskContact> stored, RigidPrimitive left, Matrix4x4 first,
        RigidPrimitive right, Matrix4x4 second, Vector3 normal, float tolerance, Action<int> remove,
        int start, int invalidate, out bool force)
    {
        List<GskContact> output = [];
        force = invalidate >= 0;
        for (int i = start; i < stored.Count;)
        {
            var old = stored[i];
            if (i != invalidate && Verify(old.Features,left,first,right,second,normal,tolerance,ref force) is { } p)
            {
                stored[i] = old with { Point = p };
                output.Add(stored[i++]);
                continue;
            }
            remove(old.Id);
            if (invalidate == i) invalidate = -1;
            else if (invalidate == stored.Count-1) invalidate = i;
            stored[i] = stored[^1];
            stored.RemoveAt(stored.Count-1);
        }
        return output;
    }

    internal static IReadOnlyList<GskContact> Update(List<GskContact> stored, CapsuleBoxFeatures cache,
        ProxyClosestPoint point, RigidPrimitive left, Matrix4x4 first, RigidPrimitive right, Matrix4x4 second,
        float tolerance, float create, Func<ProxyClosestPoint,int> add, Action<int> remove, bool retry)
    {
        int match = stored.FindIndex(c => Same(c.Features,cache));
        if (match >= 0) (stored[0],stored[match]) = (stored[match],stored[0]);
        int invalidate = match >= 0 ? -1 : stored.FindIndex(c => SharedVertex(c.Features,cache));
        var output = Retain(stored,left,first,right,second,point.Normal,tolerance,remove,
            match >= 0 ? 1 : 0,invalidate,out bool force);
        if (match >= 0)
        {
            stored[0] = stored[0] with { Point = point };
            output.Add(stored[0]);
        }
        else if (retry || force || point.Distance < create)
        {
            if (stored.Count == 4) throw new NotSupportedException("Full GSK manifold replacement.");
            int id = add(point);
            if (id != ushort.MaxValue)
            {
                var contact = new GskContact(checked((ushort)id),cache,point);
                // C9A113 moves the old front to the end, not the entire list.
                stored.Add(stored.Count == 0 ? contact : stored[0]);
                stored[0] = contact;
                output.Add(contact);
            }
        }
        return output;
    }

    private static ProxyClosestPoint? Verify(CapsuleBoxFeatures f, RigidPrimitive left, Matrix4x4 first,
        RigidPrimitive right, Matrix4x4 second, Vector3 normal, float tolerance, ref bool force)
    {
        Vector3 A(int id) => ProxyStep.Raised(first,left.Vertex(id),0);
        Vector3 B(int id) => ProxyStep.Raised(second,right.Vertex(id),0);
        var a = A(f.V0);
        var b = B(f.CountA == 1 ? f.V1 : f.V2);
        float limit = left.Radius+tolerance+right.Radius;
        var delta = a-b;
        if (f.CountA == 1 && f.CountB == 1)
        {
            if (Dot(delta,delta) > limit*limit) return null;
        }
        else if (f.CountB == 3)
        {
            var c = B(f.V2);
            var d = B(f.V3);
            var n = Cross(d-c,b-d);
            var axis = n*ReciprocalRoot(Dot(n,n));
            if (Dot(n,normal) < 0) axis = -axis;
            if (Dot(Cross(a-c,d-c),n) >= 0 || Dot(Cross(a-d,b-d),n) >= 0 ||
                Dot(Cross(a-b,c-b),n) >= 0)
            {
                if (Dot(delta,axis)-(left.Radius+right.Radius) < tolerance) force = true;
                return null;
            }
            normal = axis;
        }
        else if (f.CountA == 2 && f.CountB == 2)
        {
            var c = A(f.V1);
            var d = B(f.V3);
            var n = Cross(c-a,d-b);
            var x = Cross(d-b,n);
            var y = Cross(c-a,n);
            float x0 = Dot(x,delta), x1 = Dot(x,c-d), y0 = Dot(y,delta), y1 = Dot(y,c-d);
            int mask = (x0 < 0 ? 1 : 0) | (y0 < 0 ? 2 : 0) | (x1 < 0 ? 4 : 0) | (y1 < 0 ? 8 : 0);
            if (mask is not (3 or 12))
            {
                force = true;
                return null;
            }
            float s = x0/(x0-x1), t = y0/(y0-y1);
            a = a*(1-s)+c*s;
            delta = a-(b*(1-t)+d*t);
        }
        else
        {
            bool edgeA = f.CountA == 2;
            var start = edgeA ? a : b;
            var end = edgeA ? A(f.V1) : B(f.V2);
            var vertex = edgeA ? b : a;
            var edge = end-start;
            var cross = Cross(edge,end-vertex);
            if (Dot(cross,cross) > Dot(edge,edge)*(limit*limit)) return null;
            float u = Dot(end-vertex,edge), v = Dot(vertex-start,edge);
            if (u < 0 || v < 0)
            {
                force = true;
                return null;
            }
            float t = u/(u+v);
            if (edgeA) a = start*t+end*(1-t);
            else b = start*(1-t)+end*t;
            delta = a-b;
        }
        float distance = Dot(delta,normal);
        float gap = distance-(left.Radius+right.Radius);
        return gap >= tolerance ? null : new(a+normal*(right.Radius-distance),normal,gap);
    }
}
