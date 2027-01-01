using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>One layer-1/2 surface in phantom collector order. A start
/// separation and a swept fraction can both be present on the same body.
/// SweptPosition and SweptNormal default to the start contact values.</summary>
public readonly record struct ProxyCastHit(int SurfaceId, Vector3 Position, Vector3 Normal, ProxyBody Body,
    ProxyHits Hits, int Layer = 1, Vector3? SweptPosition = null)
{
    public Vector3? SweptNormal { get; init; }
    /// <summary>Enables the type-3 point filter before manifold refresh.</summary>
    public CapsuleTriangleAgent? TriangleAgent { get; init; }
}

/// <summary>Persistent contact, in world space. Identity is retained for
/// callbacks; the proxy matches contacts by geometry and velocity.</summary>
public readonly record struct ProxyContact(int SurfaceId, ProxyPoint Point);

internal sealed class ProxyContacts(float sensitivity, IReadOnlyList<ProxyContact>? previous,
    ProxyCollectorHistory? history)
{
    private readonly List<ProxyContact> manifold = previous == null ? [] : [.. previous];
    private readonly List<ProxyContact> near = [];
    private readonly List<(float Fraction, ProxyContact Contact)> swept = [];
    private readonly List<(ProxyBody Body, int Layer)> offers = [];
    private readonly ProxyPointCollector starts = new(history: history);
    private ProxyPointCollector? sweeps;

    // BA18F0 and BA06A0. Use the original body velocity, not penetration recovery.
    private float Score(ProxyPoint a, ProxyPoint b)
    {
        var dv = a.SurfaceVelocity - b.SurfaceVelocity;
        float d = a.Distance - b.Distance;
        return Dot(dv, dv) * .1f + (sensitivity * sensitivity) * (1 - Dot(a.Normal, b.Normal)) * 10 + d*d;
    }

    private int Match(List<ProxyContact> candidates, ProxyContact contact, float limit)
    {
        int winner = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            float score = Score(contact.Point, candidates[i].Point);
            if (score >= limit) continue;
            limit = score;
            winner = i;
        }
        return winner;
    }

    private static void Remove(List<ProxyContact> list, int index)
    {
        list[index] = list[^1];
        list.RemoveAt(list.Count - 1);
    }

    // 7E9810 partitions around the middle element. A stable sort would
    // choose the wrong first hit for simultaneous wall and floor impacts.
    private void Sort(int left, int right)
    {
        if (left >= right) return;
        int i = left, j = right;
        float pivot = swept[(left + right) / 2].Fraction;
        while (i <= j)
        {
            while (swept[i].Fraction < pivot) i++;
            while (swept[j].Fraction > pivot) j--;
            if (i > j) break;
            (swept[i], swept[j]) = (swept[j], swept[i]);
            i++;
            j--;
        }
        Sort(left, j);
        Sort(i, right);
    }

    private void Collect(IEnumerable<ProxyCastHit> hits, Vector3 displacement, bool start)
    {
        near.Clear();
        swept.Clear();
        offers.Clear();
        // B9F0D1 resets only the sweep. Recasts still test the linked
        // start planes collected by the prediction in this advance.
        if (start) starts.Reset();
        sweeps ??= new(starts);
        sweeps.Reset();
        foreach (var hit in hits)
        {
            var point = new ProxyPoint(hit.Position, hit.Normal, 0, hit.Body, hit.Layer);
            Validate(point);
            int offer = offers.Count;
            offers.Add((hit.Body, hit.Layer));
            var agent = hit.TriangleAgent;
            if (hit.Hits.Separation is float gap)
            {
                if (!start || !float.IsFinite(gap)) throw new InvalidDataException("Invalid start separation.");
                starts.Add(new(hit.SurfaceId, hit.Position, hit.Normal, gap), 1, (uint)hit.Layer,
                    agent?.Triangle, agent?.Target, offer);
            }
            if (hit.Hits.Fraction is float f)
            {
                var normal = hit.SweptNormal ?? hit.Normal;
                float closing = -Dot(normal, displacement);
                // B9EB60 / B9F220 multiply the signed fraction, including
                // negative residuals after a zero-threshold refinement.
                // Only BA0AE0 clamps the accepted portion of a recast.
                if (!float.IsFinite(f) || f > 1 || !(closing > 0))
                    throw new InvalidDataException("Expected a forward hit on the supplied surface.");
                var impact = point with { Position = hit.SweptPosition ?? point.Position, Normal = normal, Distance = closing * f };
                Validate(impact);
                sweeps.Add(new(hit.SurfaceId, impact.Position, impact.Normal, f), 1, (uint)hit.Layer,
                    agent?.Triangle, agent?.Target, offer);
            }
        }
        history?.InspectCast?.Invoke(starts.Points, sweeps.Points);
        if (start)
            foreach (var entry in starts.Points)
                near.Add(Contact(entry, entry.Point.Distance));
        foreach (var entry in sweeps.Points)
        {
            float f = entry.Point.Distance;
            swept.Add((f, Contact(entry, -Dot(entry.Point.Normal, displacement) * f)));
        }
        if (near.Count > 4 || swept.Count > 4)
            throw new NotSupportedException("At most four points per phantom collector are verified.");
        Sort(0, swept.Count - 1);

        ProxyContact Contact(ProxyCollectedPoint entry, float distance)
        {
            var (body, layer) = offers[entry.Offer];
            var p = entry.Point;
            return new(p.BodyId, new(p.Position, p.Normal, distance, body, layer));
        }
    }

    public static void Validate(ProxyPoint point)
    {
        if (point.Body.MotionType is not (4 or 5) || point.Layer is not (1 or 2))
            throw new NotSupportedException("Expected a fixed or keyframed layer-1/2 proxy surface.");
        if (!float.IsFinite(point.Position.LengthSquared()) || !float.IsFinite(point.SurfaceVelocity.LengthSquared()) ||
            !(MathF.Abs(Dot(point.Normal, point.Normal)-1) <= .001f) || !float.IsFinite(point.Distance))
            throw new InvalidDataException("Invalid proxy contact.");
    }

    public ProxyContact[] Refresh(IEnumerable<ProxyCastHit> hits, Vector3 displacement)
    {
        Collect(hits, displacement, true);
        // B9F720 takes the minimum before consuming matches in reverse
        // manifold order. Removing a candidate moves the last into its slot.
        float minimum = near.Count == 0 ? float.MaxValue : near.Min(p => p.Point.Distance);
        for (int i = manifold.Count - 1; i >= 0; i--)
        {
            int j = Match(near, manifold[i], 1.1f);
            if (j < 0) Remove(manifold, i);
            else
            {
                manifold[i] = near[j];
                Remove(near, j);
            }
        }
        foreach (var contact in near)
        {
            if (contact.Point.Distance != minimum) continue;
            int j = Match(manifold, contact, .1f);
            if (j < 0) manifold.Add(contact);
            else manifold[j] = contact;
        }
        if (swept.Count != 0 && Match(manifold, swept[0].Contact, .1f) < 0)
            manifold.Add(swept[0].Contact);
        for (int i = manifold.Count - 1; i > 0; i--)
        {
            for (int j = i-1; j >= 0; j--)
            {
                if (Score(manifold[i].Point, manifold[j].Point) < .1f)
                {
                    Remove(manifold, i);
                    break;
                }
            }
        }
        return [.. manifold];
    }

    public (float Fraction, ProxyContact Contact)? Recast(IEnumerable<ProxyCastHit> hits, Vector3 displacement)
    {
        Collect(hits, displacement, false);
        // B9F240 drops already represented hits, preserving swept order.
        foreach (var hit in swept)
        {
            if (Match(manifold, hit.Contact, .1f) >= 0) continue;
            manifold.Add(hit.Contact);
            return hit;
        }
        return null;
    }
}
