using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Full-manifold C99EB0 result. Discard = 4 leaves the four
/// old contacts intact. Output is in process order, not storage order.</summary>
public readonly record struct GskReduction(int Discard, bool UsedDepth, IReadOnlyList<GskContact> Output)
{
    /// <summary>Offer one new feature after verifying all four old points.
    /// Updates the supplied list in place. A manager rejection after
    /// removal leaves only three contacts.</summary>
    public static GskReduction Replace(List<GskContact> verified, CapsuleBoxFeatures features,
        ProxyClosestPoint incoming, Func<ProxyClosestPoint,int> add, Action<int> remove)
    {
        if (verified.Count != 4) throw new ArgumentException("Expected four verified points.");
        ArgumentNullException.ThrowIfNull(add);
        ArgumentNullException.ThrowIfNull(remove);
        Span<Vector3> positions = stackalloc Vector3[5];
        for (int i = 0; i < 4; i++) positions[i] = verified[i].Point.Position;
        positions[4] = incoming.Position;
        int slot = Select(positions,verified,incoming.Distance,out bool depth);
        var output = verified.ToArray();
        if (slot == 4) return new(slot,depth,output);
        remove(verified[slot].Id);
        verified[slot] = verified[slot == 0 ? 1 : 0];
        int id = add(incoming);
        if (id == ushort.MaxValue)
        {
            // C99F98 compacts storage and output independently.
            verified[0] = verified[3];
            verified.RemoveAt(3);
            output[slot] = output[3];
            return new(slot,depth,output[..3]);
        }
        verified[0] = output[slot] = new(checked((ushort)id),features,incoming);
        return new(slot,depth,output);
    }

    // C9A3A0: keep a diameter pair, a point spanning the most area,
    // then the most distant remaining point. Strict tests preserve
    // the native defaults for coincident and collinear input.
    private static int Select(ReadOnlySpan<Vector3> p, List<GskContact> old, float gap, out bool depth)
    {
        static float Square(Vector3 x) => Dot(x,x);
        Span<float> square = stackalloc float[4];
        int first = 0, nearest = 0;
        float max = 0, min = 3.40282e38f;
        for (int i = 0; i < 4; i++)
        {
            float d = square[i] = Square(p[4]-p[i]);
            if (d > max) (first,max) = (i,d);
            if (d < min) (nearest,min) = (i,d);
        }
        int keep = 1<<first, second = 4;
        max *= 1.05f;
        for (int i = 0; i < 5; i++)
        {
            float d = Square(p[first]-p[i]);
            if (d > max) (second,max) = (i,d);
        }
        keep |= 1<<second;
        var line = p[first]-p[second];
        int third = 0;
        max = 0;
        for (int i = 0; i < 5; i++)
        {
            if ((keep & (1<<i)) != 0) continue;
            float area = Square(Cross(p[i]-p[first],line));
            if (area > max) (third,max) = (i,area);
        }
        keep |= 1<<third;
        int fourth = 0;
        max = 0;
        for (int i = 0; i < 5; i++)
        {
            if ((keep & (1<<i)) != 0) continue;
            float d = Square(p[third]-p[i]);
            if (d > max) (fourth,max) = (i,d);
        }
        keep |= 1<<fourth;
        float difference = gap-old[nearest].Point.Distance;
        depth = (keep & 16) == 0 && difference < 0 && min < difference*526*difference;
        if (!depth) return BitOperations.TrailingZeroCount(~(uint)keep);

        int discard = 4;
        float ratio = .030461743f;
        for (int i = 0; i < 4; i++)
        {
            float delta = old[i].Point.Distance-gap;
            float weight = delta*delta+1e-9f;
            if (weight > square[i]*ratio)
            {
                discard = i;
                ratio = weight/(square[i]+1e-9f);
            }
        }
        return discard;
    }
}
