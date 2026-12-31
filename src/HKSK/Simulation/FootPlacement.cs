using System.Numerics;

namespace HKSK.Simulation;

/// <summary>World-space ray segment. A null filter selects the unfiltered callback.</summary>
public readonly record struct FootRay(Vector3 From, Vector3 To, uint? Filter);
public readonly record struct FootRayHit(float Fraction, Vector3 Normal);
public readonly record struct FootSupport(Vector3 Position, Vector3 Normal);

/// <summary>AE 56978: resolve a foot's two world-space probes against a supplied scene.</summary>
public static class FootPlacement
{
    // A9EE32–A9EE44 adds X and Y before Z, ignoring the fourth lane.
    internal static float Dot(Vector3 a, Vector3 b) => (a.X * b.X + a.Y * b.Y) + a.Z * b.Z;

    public static FootSupport? Cast(Vector3 primary, Vector3 secondary, Vector3 up,
        float above, float below, uint? filter, Func<FootRay, FootRayHit?> cast)
    {
        ArgumentNullException.ThrowIfNull(cast);
        float length = above + below;
        if (above < 0 || below < 0 || !(length > 0 && float.IsFinite(length)))
            throw new ArgumentOutOfRangeException(nameof(above), "Expected a positive finite ray length.");

        FootRay Segment(Vector3 point) => new(point + up * above, point - up * below, filter);

        var ray = Segment(primary);
        var best = cast(ray);
        var delta = Vector3.Abs(secondary - primary);
        if (delta.X > .001f || delta.Y > .001f || delta.Z > .001f)
        {
            var other = Segment(secondary);
            if (cast(other) is { } hit)
            {
                float cosine = Dot(up, hit.Normal);
                if (cosine > 0)
                {
                    // A9EE61 projects the second hit's tangent plane onto
                    // the first ray. Its intersection can lie beyond either end.
                    var point = other.From + (other.To - other.From) * hit.Fraction;
                    float fraction = (Dot(ray.From, hit.Normal) - Dot(point, hit.Normal)) / (cosine * length);
                    if (best == null || best.Value.Fraction > fraction)
                        best = new FootRayHit(fraction, hit.Normal);
                }
            }
        }
        if (best is not { } selected) return null;
        return new(primary + up * (above - selected.Fraction * length), selected.Normal);
    }
}
