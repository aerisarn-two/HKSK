using System.Numerics;

namespace HKSK.Simulation;

/// <summary>B67210 primitive-body refit after sweep integration. The
/// current box already includes half the collision input tolerance.
/// Expanded is the full-precision sweep before delta compression.</summary>
public readonly record struct BodyRefit(SweepBounds Current, SweepBounds Expanded)
{
    public static BodyRefit Create(FreeMotion motion, SweepBounds current, float radius, float tolerance)
    {
        if (motion.Frame.Sweep is not { } sweep || !(radius >= 0 && tolerance >= 0 && motion.Delta.W >= 0))
            throw new ArgumentException("Expected a complete body sweep, radius and tolerance.");
        current.Validate();
        var angular = new Vector3(radius * motion.Delta.W);
        var extent = new Vector3(radius + tolerance*.5f);
        var min = Vector3.Max(current.Min-angular, sweep.End-extent);
        var max = Vector3.Min(current.Max+angular, sweep.End+extent);
        // A small sphere about the center of mass must never shrink
        // the original bounds. Expand toward the old center last.
        var travel = sweep.Start-sweep.End;
        min = Vector3.Min(current.Min,min) + Vector3.Min(Vector3.Zero,travel);
        max = Vector3.Max(current.Max,max) + Vector3.Max(Vector3.Zero,travel);
        return new(current,new(min,max));
    }

    /// <summary>Body +50: six exact grid keys and six truncated
    /// expansion bytes sharing one shift. The last padding byte is
    /// not part of the expansion. Use the collision input +30 grid.</summary>
    public void Encode(SweepGrid grid, Span<int> keys, Span<byte> expansion, out int shift)
    {
        if (keys.Length < 6 || expansion.Length < 6)
            throw new ArgumentException("Six keys and six expansion bytes are required.");
        Span<int> delta = stackalloc int[6];
        grid.Encode(Current, keys);
        grid.Encode(Expanded, delta);
        int mask = 0;
        for (int i = 0; i < 6; i++)
        {
            delta[i] = i < 3 ? keys[i]-delta[i] : delta[i]-keys[i];
            mask |= delta[i];
        }
        if (mask < 0) throw new InvalidDataException("Expected nested boxes on a positive grid.");
        shift = Math.Max(0, BitOperations.Log2((uint)mask)-7);
        for (int i = 0; i < 6; i++) expansion[i] = (byte)(delta[i] >> shift);
    }

    /// <summary>10D49D2: expand a copy of the six current integer
    /// keys in place for continuous broadphase. Truncation during
    /// compression makes this different from encoding Expanded.</summary>
    public static void ExpandKeys(Span<int> keys, ReadOnlySpan<byte> expansion, int shift)
    {
        if (keys.Length < 6 || expansion.Length < 6 || (uint)shift > 23)
            throw new ArgumentException("Expected six keys, six deltas and a 31-bit grid shift.");
        for (int i = 0; i < 3; i++)
        {
            keys[i] -= expansion[i] << shift;
            keys[i+3] += expansion[i+3] << shift;
        }
    }
}
