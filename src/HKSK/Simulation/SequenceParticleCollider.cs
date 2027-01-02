using System.Numerics;

namespace HKSK.Simulation;

public readonly record struct SequenceParticleImpact(int Particle, int Collider, float Time,
    Vector3 Position, Vector3 Velocity, bool Die);

/// <summary>One resolved entry in the NiPSysColliderManager chain. The
/// collision horizon is shared by the entries, in linked-list order.</summary>
public abstract record SequenceParticleCollider(float Bounce, bool Die)
{
    public SequenceParticleSpawn? Spawn { get; init; }
    protected const float Tolerance = .001f;
    protected static float Dot(Vector3 a, Vector3 b) => a.X*b.X + a.Y*b.Y + a.Z*b.Z;
    internal abstract bool Hit(SequenceParticle p, float start, ref float end, out Vector3 point, out bool terminal);
    internal abstract Vector3 Respond(Vector3 point, Vector3 velocity, bool atEnd);

    protected Vector3 Reflect(Vector3 v, Vector3 normal, bool slide)
    {
        float speed = Dot(v, normal);
        var projected = normal * speed;
        if (slide && speed < Tolerance) return v - projected;
        // FB684E and FBA8F6 round the two subtractions independently.
        return (v - projected - projected) * Bounce;
    }

    public static SequenceParticleImpact? Query(ReadOnlySpan<SequenceParticleCollider> chain,
        SequenceParticle particle, float start, float time)
    {
        int selected = -1;
        Vector3 position = default;
        float end = time;
        for (int i = 0; i < chain.Length; i++)
        {
            if (!chain[i].Hit(particle, start, ref end, out var point, out bool terminal)) continue;
            selected = i;
            position = point;
            if (terminal) break;
        }
        if (selected < 0) return null;
        var collider = chain[selected];
        return new(particle.Index, selected, end, position,
            collider.Respond(position, particle.Velocity, end == time), collider.Die);
    }
}

public sealed record SequenceParticleSphere(Vector3 Center, float Radius, float Bounce, bool Die)
    : SequenceParticleCollider(Bounce, Die)
{
    // FBA5F0 uses a tolerance on squared distance, then solves for the
    // entry root outside the sphere and the exit root inside it.
    internal override bool Hit(SequenceParticle p, float start, ref float end, out Vector3 point, out bool terminal)
    {
        point = default;
        terminal = false;
        float square = Radius * Radius;
        var relative = p.Position - Center;
        float side = Dot(relative, relative) - square;
        // COMISS / SETB includes unordered. Zero velocity inside a sphere
        // reaches the native reciprocal and can produce a NaN hit.
        bool inside = !(side >= -Tolerance);
        if (!inside && side <= Tolerance) return false;
        var v = p.Velocity;
        float along = -Dot(v, relative);
        if (!inside && !(along > 0)) return false;
        float inverse = 1 / Dot(v, v);
        along *= inverse;
        var closest = v * along + p.Position - Center;
        float distance = Dot(closest, closest);
        if (!inside && distance >= square) return false;
        float root = MathF.Sqrt((square - distance) * inverse);
        float dt = inside ? along + root : along - root;
        if (dt >= end - start) return false;
        end = dt + start;
        point = new Vector3(v.X * dt, dt * v.Y, dt * v.Z) + p.Position;
        return true;
    }

    internal override Vector3 Respond(Vector3 point, Vector3 velocity, bool atEnd) =>
        Reflect(velocity, (point - Center) * (1 / Radius), false);
}

public sealed record SequenceParticlePlane : SequenceParticleCollider
{
    public Vector3 Center { get; }
    public Vector3 Normal { get; }
    public float Constant { get; }
    public Vector3 X { get; }
    public Vector3 Y { get; }
    public float WidthSquared { get; }
    public float HeightSquared { get; }

    // FB68D0 normalizes the cross product both before and after rotation.
    // The two in-plane axes themselves are not normalized.
    public SequenceParticlePlane(SceneLocal relative, Vector3 x, Vector3 y, float width, float height,
        float bounce, bool die) : base(bounce, die)
    {
        var cross = new Vector3(x.Y*y.Z - x.Z*y.Y, x.Z*y.X - x.X*y.Z, x.X*y.Y - x.Y*y.X);
        var n = SequenceWorld.Normalize(cross, out _);
        Normal = SequenceWorld.Normalize(SequenceWorld.Rotate(relative.Rigid, n), out _);
        Center = relative.Rigid.Translation;
        Constant = Dot(Normal, Center);
        X = SequenceWorld.Rotate(relative.Rigid, x);
        Y = SequenceWorld.Rotate(relative.Rigid, y);
        width *= relative.Scale;
        height *= relative.Scale;
        WidthSquared = width * width * .25f;
        HeightSquared = height * height * .25f;
    }

    private bool InBounds(Vector3 point)
    {
        var delta = point - Center;
        var x = X * Dot(delta, X);
        var y = Y * Dot(delta, Y);
        return !(Dot(x, x) >= WidthSquared || Dot(y, y) >= HeightSquared);
    }

    // FB5FF0. A starting point within the slab immediately wins. A
    // crossing that rounds through the plane is nudged back to its side.
    internal override bool Hit(SequenceParticle p, float start, ref float end, out Vector3 point, out bool terminal)
    {
        point = p.Position;
        float side = Dot(Normal, point) - Constant;
        terminal = MathF.Abs(side) < Tolerance;
        if (terminal)
        {
            if (!InBounds(point)) return false;
            end = start;
            return true;
        }
        float duration = end - start;
        float change = Dot(p.Velocity * duration, Normal);
        float next = change + side;
        if (MathF.Abs(next) < Tolerance) next = 0;
        if (next * side >= 0) return false;
        float dt = -(duration * side / change);
        point += p.Velocity * dt;
        if (!((Dot(Normal, point) - Constant) * side >= 0))
        {
            var size = Vector3.Abs(point);
            float largest = MathF.Max(MathF.Max(size.X, size.Y), size.Z);
            var correction = Normal * (largest * 4.76837158203125e-7f);
            point = side < 0 ? point - correction : point + correction;
        }
        if (!InBounds(point)) return false;
        end = dt + start;
        return true;
    }

    internal override Vector3 Respond(Vector3 point, Vector3 velocity, bool atEnd) =>
        Reflect(velocity, Normal, atEnd);
}
