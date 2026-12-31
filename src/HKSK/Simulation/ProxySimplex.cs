using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>Signed distance is normal dot position + offset. Velocities and
/// distances use Havok units. Dynamic friction 1 preserves tangential speed.</summary>
public readonly record struct ProxyPlane(Vector3 Normal, float Offset, Vector3 Velocity = default,
    float Static = 0, float ExtraUp = 0, float ExtraDown = 0, float Dynamic = 1, int Priority = 0);

public readonly record struct PlaneInteraction(bool Touched, float Time, float Penalty, int Status);

public readonly record struct SimplexResult(Vector3 Position, Vector3 Velocity, float Elapsed,
    PlaneInteraction[] Interactions);

/// <summary>AE 64909. Integrate against supplied moving planes until the first
/// advance beyond minimumTime. No geometry queries or contact discovery.</summary>
public static class ProxySimplex
{
    private const float Epsilon = 1.1920928955078125e-7f;

    public static SimplexResult Solve(Vector3 position, Vector3 velocity, float delta, float minimumTime,
        float maxSurfaceSpeed, IReadOnlyList<ProxyPlane> planes)
    {
        if (!float.IsFinite(position.LengthSquared()) || !float.IsFinite(velocity.LengthSquared()) ||
            !float.IsFinite(delta) || delta < 0 || !float.IsFinite(minimumTime) || minimumTime < 0 ||
            !float.IsFinite(maxSurfaceSpeed) || maxSurfaceSpeed < 0)
            throw new InvalidDataException("Invalid simplex step.");
        foreach (var p in planes)
            if (!(MathF.Abs(Dot(p.Normal, p.Normal) - 1) <= .001f) || !float.IsFinite(p.Offset) ||
                !float.IsFinite(p.Velocity.LengthSquared()) || !float.IsFinite(p.Static) ||
                !float.IsFinite(p.ExtraUp) || !float.IsFinite(p.ExtraDown) || !float.IsFinite(p.Dynamic))
                throw new InvalidDataException("Expected a finite surface with a unit normal.");

        var solver = new Contacts(planes, velocity, maxSurfaceSpeed);
        float elapsed = 0, remaining = delta;
        for (int iteration = 0; iteration < 4096; iteration++)
        {
            int hit = -1;
            float time = remaining;
            for (int i = 0; i < planes.Count; i++)
            {
                if (solver.Active(i) || solver.Hits[i].Status != 0) continue;
                var plane = planes[i];
                float closing = -Dot(velocity - plane.Velocity, plane.Normal);
                if (closing <= 0) continue;
                var d = (position - elapsed * plane.Velocity) * plane.Normal;
                float distance = (d.Z + plane.Offset) + (d.X + d.Y);
                distance = (distance > Epsilon ? distance : 0) + solver.Hits[i].Penalty;
                if (distance >= closing * time) continue;
                time = distance / closing;
                hit = i;
            }
            if (time > .0001f)
            {
                elapsed += time;
                remaining -= time;
                position += time * velocity;
                solver.Advance(time);
                if (elapsed > minimumTime) return new(position, velocity, elapsed, solver.Hits);
            }
            if (hit < 0) return new(position, velocity, delta, solver.Hits);
            velocity = solver.Add(hit);
            if (remaining < 0) return new(position, velocity, elapsed, solver.Hits);
        }
        throw new InvalidDataException("Proxy simplex did not converge.");
    }

    private sealed class Contacts(IReadOnlyList<ProxyPlane> planes, Vector3 incident, float limit)
    {
        public readonly PlaneInteraction[] Hits = new PlaneInteraction[planes.Count];
        private readonly int[] active = new int[4];
        private int count;

        public bool Active(int i) => active.AsSpan(0, count).Contains(i);

        public void Advance(float time)
        {
            for (int k = 0; k < count; k++)
            {
                ref var hit = ref Hits[active[k]];
                hit = hit with { Touched = true, Time = hit.Time + time };
            }
        }

        private bool Blocks(int i, Vector3 v) => Dot(v - planes[i].Velocity, planes[i].Normal) < -.001f;

        // C2D310 retries the smallest basis including the newest contact.
        // Every trial starts from the original velocity, not the last slide.
        public Vector3 Add(int i)
        {
            active[count++] = i;
            Hits[i] = Hits[i] with { Penalty = 2 * Hits[i].Penalty + 2 * Epsilon };
            if (count == 4) ReduceFour();
            int a = active[0], b = active[1], last = active[count-1];
            var one = Slide(planes[last], incident);
            if (count == 1 || !Blocks(a, one) && (count == 2 || !Blocks(b, one)))
            {
                active[0] = last;
                count = 1;
                return one;
            }
            if (count == 2) return Edge(a, b, incident);
            for (int k = 0; k < 2; k++)
            {
                int first = active[k];
                if (Blocks(active[1-k], Edge(first, last, incident))) continue;
                active[0] = first;
                active[1] = last;
                count = 2;
                return AddPair(first, last, one);
            }
            return Corner(a, b, last, incident, true);
        }

        private Vector3 AddPair(int a, int b, Vector3 one)
        {
            if (Blocks(a, one)) return Edge(a, b, incident);
            active[0] = b;
            count = 1;
            return one;
        }

        private void Sort()
        {
            for (int i = 0; i < count-1; i++)
                for (int j = i+1; j < count; j++)
                {
                    var a = planes[active[i]];
                    var b = planes[active[j]];
                    if (a.Priority < b.Priority || a.Priority == b.Priority &&
                        Dot(a.Velocity, a.Velocity) < Dot(b.Velocity, b.Velocity)) continue;
                    (active[i], active[j]) = (active[j], active[i]);
                }
        }

        private void ReduceFour()
        {
            Sort();
            for (int k = 0; k < 3; k++)
            {
                var v = Corner(active[(k+1)%3], active[(k+2)%3], active[3], incident, false);
                if (Blocks(active[k], v)) continue;
                active[k] = active[2];
                active[2] = active[3];
                count = 3;
                return;
            }
            // Degenerate trials write status even when their velocity is discarded.
            int a = active[0], b = active[1], c = active[2], d = active[3];
            var candidate = Corner(a, b, c, incident, false);
            candidate = Corner(a, b, d, candidate, false);
            candidate = Corner(a, c, d, candidate, false);
            Corner(b, c, d, candidate, false);
            int worst = 0;
            for (int k = 1; k < 4; k++)
                if (Hits[active[k]].Status > Hits[active[worst]].Status) worst = k;
            active[worst] = d;
            count = 3;
            for (int k = 0; k < count; k++) SetStatus(active[k], 0);
        }

        private void SetStatus(int i, int status) => Hits[i] = Hits[i] with { Status = status };

        private bool WithinLimit(Vector3 v) =>
            MathF.Abs(v.X) <= limit && MathF.Abs(v.Y) <= limit && MathF.Abs(v.Z) <= limit;

        private Vector3 Corner(int i, int j, int k, Vector3 v, bool sort)
        {
            var a = planes[i];
            var b = planes[j];
            var c = planes[k];
            var bc = Cross(b.Normal, c.Normal);
            float det = Dot(a.Normal, bc);
            if (MathF.Abs(det) >= Epsilon)
            {
                var result = (bc * Dot(a.Normal, a.Velocity) +
                    Cross(c.Normal, a.Normal) * Dot(b.Normal, b.Velocity) +
                    Cross(a.Normal, b.Normal) * Dot(c.Normal, c.Velocity)) * (1 / det);
                if (WithinLimit(result)) return result;
            }
            if (sort)
            {
                Sort();
                (i, j, k) = (active[0], active[1], active[2]);
            }
            SetStatus(i, 1);
            SetStatus(j, 1);
            SetStatus(k, 1);
            return Edge(j, k, Edge(i, k, Edge(i, j, v)));
        }

        private Vector3 Edge(int i, int j, Vector3 v)
        {
            var a = planes[i];
            var b = planes[j];
            var cross = Cross(a.Normal, b.Normal);
            float square = Dot(cross, cross);
            if (square > Epsilon)
            {
                float inv = 1 / MathF.Sqrt(square);
                var axis = cross * inv;
                var basis = (Cross(b.Normal, axis) * Dot(a.Normal, a.Velocity) +
                    cross * (Dot(a.Velocity + b.Velocity, axis) * .5f) +
                    Cross(axis, a.Normal) * Dot(b.Normal, b.Velocity)) * inv;
                if (WithinLimit(basis))
                {
                    var relative = v - basis;
                    float speed = Dot(relative, relative), along = Dot(relative, axis);
                    float extra = along * axis.Z > 0 ? a.ExtraUp + b.ExtraUp : a.ExtraDown + b.ExtraDown;
                    float friction = (a.Static + b.Static + extra * axis.Z) * .5f;
                    float dynamic = (a.Dynamic + b.Dynamic) * .5f;
                    if (friction * friction * (speed - along * along) >= along * along) return basis;
                    if (dynamic < 1 && along * along > .001f * speed)
                        along *= MathF.Abs(1 / along) * MathF.Sqrt(speed) * (1 - dynamic) + dynamic;
                    return basis + axis * along;
                }
            }
            SetStatus(i, 2);
            SetStatus(j, 2);
            return a.Priority > b.Priority ? Slide(a, Slide(b, v)) : Slide(b, Slide(a, v));
        }
    }

    private static Vector3 Slide(ProxyPlane p, Vector3 velocity)
    {
        var relative = velocity - p.Velocity;
        float vn = Dot(relative, p.Normal);
        float normal = vn * vn, speed = Dot(relative, relative);
        var tangent = relative - p.Normal * vn;
        float extra = tangent.Z > 0 ? p.ExtraUp : p.ExtraDown;
        if (extra > 0)
        {
            var axis = Cross(Vector3.UnitZ, p.Normal);
            float square = Dot(axis, axis), across = 0;
            if (square > Epsilon)
            {
                axis *= 1 / MathF.Sqrt(square);
                across = Dot(axis, tangent);
                if (p.Static * p.Static * normal >= across * across)
                {
                    tangent -= axis * across;
                    across = 0;
                }
            }
            float friction = extra + p.Static;
            if (friction * friction * normal >= (speed - across * across) - normal)
            {
                if (across == 0) return p.Velocity;
                tangent = axis * across;
            }
        }
        else if ((p.Static * p.Static + 1) * normal >= speed) return p.Velocity;

        float length = Dot(tangent, tangent);
        if (p.Dynamic < 1 && length >= Epsilon && length > .001f * speed)
        {
            tangent *= MathF.Sqrt(speed / length) * (1 - p.Dynamic) + p.Dynamic;
            tangent -= p.Normal * Dot(p.Normal, tangent);
        }
        return p.Velocity + tangent;
    }
}
