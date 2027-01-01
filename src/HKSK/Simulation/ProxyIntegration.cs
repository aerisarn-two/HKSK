using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Phantom query against one plane. Only the predictive cast
/// collects start contacts. The second cast checks the solver proposal.</summary>
public readonly record struct ProxySweep(Vector3 Start, Vector3 End, bool CollectStart);
public readonly record struct ProxyHits(float? Separation, float? Fraction);

/// <summary>Analytical scene for a point proxy. Distance is the signed
/// clearance at Origin, including any shape radius. The surface velocity
/// affects constraint extraction; scene geometry stays fixed during a step.</summary>
public readonly record struct ProxyHalfSpace(Vector3 Origin, Vector3 Normal, float Distance)
{
    public ProxyHits Cast(ProxySweep query, float proximity) => Cast(query, proximity, out _, out _);

    /// <summary>Compute distinct closest and swept points. As for Cast,
    /// Distance already includes the sphere radius.</summary>
    public ProxyCastHit CastSphere(ProxySweep query, float proximity, float radius, int surfaceId, ProxyBody body,
        int layer = 1)
    {
        if (!(radius > 0) || !float.IsFinite(radius)) throw new InvalidDataException("Invalid sphere radius.");
        var hits = Cast(query, proximity, out double gap, out double fraction);
        var (a, b, n) = (query.Start, query.End, Normal);
        float Near(int i) => (float)(a[i] - (gap + radius) * n[i]);
        float Swept(int i) => (float)(a[i] + ((double)b[i] - a[i]) * fraction - (double)radius * n[i]);
        return new(surfaceId, new(Near(0), Near(1), Near(2)), n, body, hits, layer,
            hits.Fraction.HasValue ? new Vector3(Swept(0), Swept(1), Swept(2)) : null);
    }

    private ProxyHits Cast(ProxySweep query, float proximity, out double gap, out double fraction)
    {
        if (!(proximity >= 0) || !float.IsFinite(proximity) || !float.IsFinite(Distance) ||
            !float.IsFinite(Origin.LengthSquared()) || !(MathF.Abs(Dot(Normal, Normal)-1) <= .001f))
            throw new InvalidDataException("Invalid half-space query.");
        // Synthetic scene oracle, independent of the float32 Havok solver.
        var n = Normal;
        double Project(Vector3 a, Vector3 b) =>
            ((double)a.X-b.X)*n.X + ((double)a.Y-b.Y)*n.Y + ((double)a.Z-b.Z)*n.Z;
        gap = Distance + Project(query.Start, Origin);
        double closing = Project(query.Start, query.End);
        fraction = gap > 0 && gap <= closing ? gap / closing : -1;
        return new(query.CollectStart && gap <= proximity ? (float)gap : null,
            fraction >= 0 ? (float)fraction : null);
    }
}

public readonly record struct ProxyAdvance(float MinimumTime, ProxyPlane[] Constraints, SimplexResult Solve,
    Vector3 Position, float Remaining, float? ContactDistance)
{
    public ProxyContact[] Refreshed { get; init; } = [];
    public ProxyContact[] Manifold { get; init; } = [];
    public ProxyContact[] OrientationContacts { get; init; } = [];
    public Vector3[] OrientationAnchors { get; init; } = [];
    public Vector3 ControllerNormal { get; init; }
    public bool TryStep { get; init; }
    public bool CanJump { get; init; }
    public bool PotentialSupport { get; init; }
}

public readonly record struct ProxyResult(Vector3 Position, Vector3 Velocity, Vector3 PreviousDisplacement,
    float Remaining, bool Fast, ProxyAdvance[] Advances);

/// <summary>1098C90, ordinary simulated proxy with fixed or keyframed
/// rigid surfaces. All vectors are in Havok units.</summary>
public static class ProxyIntegration
{
    /// <summary>Single surface with an initially empty manifold.</summary>
    public static ProxyResult Step(ProxyManifold settings, Vector3 position, Vector3 velocity,
        Vector3 previousDisplacement, float delta, Vector3 normal, ProxyBody body,
        Func<ProxySweep, ProxyHits> cast, bool moving, bool quick = false, Func<ProxyPoint, bool>? canStep = null)
    {
        if (body.Angular != default) throw new NotSupportedException("Rotating bodies require contact positions.");
        return Step(settings, position, velocity, previousDisplacement, delta, 0,
            q => [new(0, q.Start, normal, body, cast(q))], moving, quick,
            canStep == null ? null : c => canStep(c.Point));
    }

    /// <summary>Supply collector-order hits and the proxy's +B0 contact angle
    /// sensitivity. Carry the last advance's Manifold into the next frame.
    /// onSupport observes material candidates across all iterations. Pass
    /// the same orientation to CheckBox when evaluating steep contacts.</summary>
    public static ProxyResult Step(ProxyManifold settings, Vector3 position, Vector3 velocity,
        Vector3 previousDisplacement, float delta, float sensitivity, Func<ProxySweep, IEnumerable<ProxyCastHit>> cast,
        bool moving, bool quick = false, Func<ProxyContact, bool>? canStep = null,
        IReadOnlyList<ProxyContact>? previous = null, Action<ProxyContact>? onSupport = null,
        QuadrupedTilt? orientation = null, ControllerMode mode = ControllerMode.Grounded,
        ControllerMode previousMode = ControllerMode.Grounded, ProxyCollectorHistory? history = null)
    {
        if (!(delta > 1.1920929e-7f) || !float.IsFinite(delta) || !float.IsFinite(position.LengthSquared()) ||
            !float.IsFinite(previousDisplacement.LengthSquared()) || !float.IsFinite(velocity.LengthSquared()) ||
            !float.IsFinite(sensitivity) || sensitivity < 0 || settings.KeepDistance < 0)
            throw new InvalidDataException("Invalid proxy integration input.");
        if (previous != null)
            foreach (var contact in previous) ProxyContacts.Validate(contact.Point);
        var manifold = new ProxyContacts(sensitivity, previous, history);
        float speed2 = Dot(velocity, velocity);
        bool fast = speed2 > 500;
        float minimum = speed2 == 0 ? 0 : ReciprocalRoot(speed2) * settings.KeepDistance * .5f;
        float remaining = delta;
        List<ProxyAdvance> advances = [];
        while (remaining > 1.1920929e-7f && advances.Count < (quick ? 1 : 10))
        {
            var refreshed = manifold.Refresh(cast(new(position, position + previousDisplacement, true)), previousDisplacement);
            List<ProxyContact> notifications = [];
            orientation?.ResetHeights();
            var contacts = settings.Prepare(refreshed.Select(c => c.Point).ToArray(), mode,
                previousMode, moving, false, canStep == null ? null : i => canStep(refreshed[i]),
                delta - remaining, fast, onSupport: (i, notify) =>
                {
                    if (notify)
                    {
                        notifications.Add(refreshed[i]);
                        orientation?.Observe(refreshed[i].Point.Position);
                    }
                    onSupport?.Invoke(refreshed[i]);
                });
            // B9EED2 reloads the original velocity even after a partial advance.
            var solve = ProxySimplex.Solve(default, velocity, remaining, minimum, settings.MaxSurfaceSpeed, contacts.Planes);
            var proposal = solve.Position;
            var end = position + proposal;
            var change = Vector3.Abs(previousDisplacement - proposal);
            var accepted = refreshed;
            if ((change.X > .001f || change.Y > .001f || change.Z > .001f) &&
                manifold.Recast(cast(new(position, end, false)), proposal) is { } hit)
            {
                // BA0AE0 retreats from a new hit by the keep distance.
                // Only the accepted portion consumes solver time.
                accepted = [.. refreshed, hit.Contact];
                float inverse = 1 / MathF.Sqrt(Dot(proposal, proposal));
                float retreat = -1 / (inverse * Dot(hit.Contact.Point.Normal, proposal)) * settings.KeepDistance * inverse;
                float portion = Math.Clamp(hit.Fraction - retreat, 0, 1);
                position = position * (1 - portion) + end * portion;
                remaining -= solve.Elapsed * portion;
            }
            else
            {
                position = end;
                remaining -= solve.Elapsed;
            }
            // +70 retains the full proposal, not the accepted displacement.
            previousDisplacement = proposal;
            advances.Add(new(minimum, contacts.Planes.ToArray(), solve, position, remaining,
                accepted.Length == 0 ? null : accepted[0].Point.Distance)
            {
                Refreshed = refreshed, Manifold = accepted, OrientationContacts = notifications.ToArray(),
                ControllerNormal = contacts.Normal, TryStep = contacts.TryStep, CanJump = contacts.CanJump,
                PotentialSupport = contacts.Count != 0,
                OrientationAnchors = orientation == null ? [] : orientation.Anchors.ToArray()
            });
        }
        history?.Finish();
        return new(position, advances[^1].Solve.Velocity, previousDisplacement, remaining, fast, advances.ToArray());
    }
}
