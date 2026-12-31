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
    public ProxyHits Cast(ProxySweep query, float proximity)
    {
        if (!(proximity >= 0) || !float.IsFinite(proximity) || !float.IsFinite(Distance) ||
            !float.IsFinite(Origin.LengthSquared()) || !(MathF.Abs(Dot(Normal, Normal)-1) <= .001f))
            throw new InvalidDataException("Invalid half-space query.");
        // Synthetic scene oracle, independent of the float32 Havok solver.
        var n = Normal;
        double Project(Vector3 a, Vector3 b) =>
            ((double)a.X-b.X)*n.X + ((double)a.Y-b.Y)*n.Y + ((double)a.Z-b.Z)*n.Z;
        double gap = Distance + Project(query.Start, Origin);
        double closing = Project(query.Start, query.End);
        return new(query.CollectStart && gap <= proximity ? (float)gap : null,
            gap > 0 && gap <= closing ? (float)(gap / closing) : null);
    }
}

public readonly record struct ProxyAdvance(float MinimumTime, ProxyPlane[] Constraints, SimplexResult Solve,
    Vector3 Position, float Remaining, float? ContactDistance);

public readonly record struct ProxyResult(Vector3 Position, Vector3 Velocity, Vector3 PreviousDisplacement,
    float Remaining, bool Fast, ProxyAdvance[] Advances);

/// <summary>1098C90, ordinary grounded proxy with an initially empty
/// manifold, one fixed or translating rigid surface, cached material and
/// no angular motion. All vectors are in Havok units.</summary>
public static class ProxyIntegration
{
    public static ProxyResult Step(ProxyManifold settings, Vector3 position, Vector3 velocity,
        Vector3 previousDisplacement, float delta, Vector3 normal, ProxyBody body,
        Func<ProxySweep, ProxyHits> cast, bool moving, bool quick = false, Func<ProxyPoint, bool>? canStep = null)
    {
        if (body.MotionType is not (4 or 5) || body.Angular != default)
            throw new NotSupportedException("Expected a fixed or translating proxy surface.");
        if (!(delta > 1.1920929e-7f) || !float.IsFinite(delta) || !float.IsFinite(position.LengthSquared()) ||
            !float.IsFinite(previousDisplacement.LengthSquared()) || !float.IsFinite(velocity.LengthSquared()) ||
            !float.IsFinite(body.Linear.LengthSquared()) || !(MathF.Abs(Dot(normal, normal)-1) <= .001f) ||
            settings.KeepDistance < 0)
            throw new InvalidDataException("Invalid proxy integration input.");
        float speed2 = Dot(velocity, velocity);
        bool fast = speed2 > 500;
        float minimum = speed2 == 0 ? 0 : ReciprocalRoot(speed2) * settings.KeepDistance * .5f;
        float remaining = delta;
        List<ProxyAdvance> advances = [];
        while (remaining > 1.1920929e-7f && advances.Count < (quick ? 1 : 10))
        {
            var predicted = cast(new(position, position + previousDisplacement, true));
            float? distance = predicted.Separation ?? Travel(predicted.Fraction, normal, previousDisplacement);
            if (predicted.Separation.HasValue && predicted.Fraction.HasValue)
                RequireMatch(distance!.Value, Travel(predicted.Fraction, normal, previousDisplacement)!.Value);
            var point = new ProxyPoint(position, normal, distance ?? 0, body);
            var contacts = settings.Prepare(distance.HasValue ? [point] : [], ControllerMode.Grounded,
                ControllerMode.Grounded, moving, false, canStep == null ? null : _ => canStep(point),
                delta - remaining, fast);
            // B9EED2 reloads the original velocity even after a partial advance.
            var solve = ProxySimplex.Solve(default, velocity, remaining, minimum, settings.MaxSurfaceSpeed, contacts.Planes);
            var proposal = solve.Position;
            var end = position + proposal;
            var change = Vector3.Abs(previousDisplacement - proposal);
            bool clipped = false;
            if (change.X > .001f || change.Y > .001f || change.Z > .001f)
            {
                var hits = cast(new(position, end, false));
                if (hits.Separation.HasValue) throw new InvalidDataException("A recast cannot collect start points.");
                if (Travel(hits.Fraction, normal, proposal) is float hit)
                {
                    if (distance.HasValue) RequireMatch(distance.Value, hit);
                    else
                    {
                        // BA0AE0 retreats from a new hit by the keep distance.
                        // Only the accepted portion consumes solver time.
                        distance = hit;
                        float inverse = 1 / MathF.Sqrt(Dot(proposal, proposal));
                        float retreat = -1 / (inverse * Dot(normal, proposal)) * settings.KeepDistance * inverse;
                        float portion = Math.Clamp(hits.Fraction!.Value - retreat, 0, 1);
                        position = position * (1 - portion) + end * portion;
                        remaining -= solve.Elapsed * portion;
                        clipped = true;
                    }
                }
            }
            if (!clipped)
            {
                position = end;
                remaining -= solve.Elapsed;
            }
            // +70 retains the full proposal, not the accepted displacement.
            previousDisplacement = proposal;
            advances.Add(new(minimum, contacts.Planes.ToArray(), solve, position, remaining, distance));
        }
        return new(position, advances[^1].Solve.Velocity, previousDisplacement, remaining, fast, advances.ToArray());
    }

    private static float? Travel(float? fraction, Vector3 normal, Vector3 displacement)
    {
        if (fraction == null) return null;
        float closing = -Dot(normal, displacement);
        if (!(fraction is >= 0 and <= 1) || !(closing > 0))
            throw new InvalidDataException("Expected a forward hit on the supplied surface.");
        return closing * fraction.Value;
    }

    private static void RequireMatch(float distance, float hit)
    {
        // BA06A0 for equal normals and identical surface velocities.
        if (!((distance-hit)*(distance-hit) < .1f))
            throw new NotSupportedException("Sweep requires more than one proxy contact.");
    }
}
