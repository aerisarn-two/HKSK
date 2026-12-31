using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

public readonly record struct StepRay(Vector3 Start, Vector3 End, float Fraction);
public readonly record struct StepDecision(int CapsuleEnd, StepRay? LocalRay)
{
    public bool StairMaterial { get; init; }
    public bool Allowed => StairMaterial || LocalRay is { Fraction: >= 1 };
}

/// <summary>1067E90 with a phantom capsule and an unkeyed rigid box.
/// The actor transform is local to world, in Havok units. Position is
/// the controller's +10 query result used for the biped orientation.</summary>
public readonly record struct ProxyStep(Matrix4x4 Actor, Vector3 Position, Vector3 EndA, Vector3 EndB,
    float Radius, float Rise, float Reach, bool Quadruped)
{
    internal static void CheckFrame(Matrix4x4 m)
    {
        var x = new Vector3(m.M11, m.M12, m.M13);
        var y = new Vector3(m.M21, m.M22, m.M23);
        var z = new Vector3(m.M31, m.M32, m.M33);
        if (!(MathF.Abs(Dot(x, x)-1) < .001f && MathF.Abs(Dot(y, y)-1) < .001f &&
            MathF.Abs(Dot(z, z)-1) < .001f && MathF.Abs(Dot(x, y)) < .001f &&
            Vector3.DistanceSquared(Cross(x, y), z) < 1e-6f && float.IsFinite(m.Translation.LengthSquared())) ||
            m.M14 != 0 || m.M24 != 0 || m.M34 != 0 || m.M44 != 1)
            throw new InvalidDataException("A rigid transform is required.");
    }

    internal static Vector3 Raised(Matrix4x4 actor, Vector3 p, float rise)
    {
        var x = new Vector3(actor.M11, actor.M12, actor.M13);
        var y = new Vector3(actor.M21, actor.M22, actor.M23);
        var z = new Vector3(actor.M31, actor.M32, actor.M33);
        var v = (y * p.Y + x * p.X) + (z * p.Z + actor.Translation);
        v.Z += rise;
        return v;
    }

    /// <summary>1051D10 and 1067F4A: unkeyed recognized shapes can pass
    /// before the capsule test. Other outcomes require their shape's cast.</summary>
    public static StepDecision CheckStairShape(int shapeType, uint materialId, Func<uint, bool> isStairs)
    {
        if (shapeType is not (16 or 24 or 31 or 32) || !isStairs(materialId))
            throw new NotSupportedException("Expected an unkeyed shape with a verified stairs shortcut.");
        return new(-1, null) { StairMaterial = true };
    }

    /// <summary>Test an existing steep contact against the same box. The
    /// ray is in box space. A missing ray denotes rejection before casting.
    /// Supply the box's material lookup for a box with a material wrapper.</summary>
    public StepDecision CheckBox(Vector3 point, Vector3 normal, Matrix4x4 box, Vector3 halfExtents, float convexRadius,
        Func<bool>? isStairs = null, QuadrupedTilt? orientation = null)
    {
        CheckFrame(Actor);
        CheckFrame(box);
        if (!float.IsFinite(point.LengthSquared()) || !float.IsFinite(Position.LengthSquared()) ||
            !float.IsFinite(EndA.LengthSquared()) || !float.IsFinite(EndB.LengthSquared()) ||
            !(MathF.Abs(Dot(normal, normal)-1) <= .001f) || !float.IsFinite(halfExtents.LengthSquared()) ||
            halfExtents.X <= 0 || halfExtents.Y <= 0 || halfExtents.Z <= 0 ||
            !float.IsFinite(Radius + Rise + Reach + convexRadius) || Radius <= 0 || Rise < 0 ||
            Reach < 0 || convexRadius < 0)
            throw new InvalidDataException("Invalid capsule or box step input.");
        int index = -1;
        var start = Position;
        if (Quadruped)
        {
            var a = Raised(Actor, EndA, Rise);
            var b = Raised(Actor, EndB, Rise);
            orientation?.SetCapsuleEnds(a, b);
            index = Dot(point-b, point-b) <= Dot(point-a, point-a) ? 1 : 0;
            start = index == 1 ? b : a;
        }
        else start.Z += Rise;
        var axis = (start - point) with { Z = 0 };
        float square = Dot(axis, axis);
        if (square > 0) axis *= ReciprocalRoot(square);
        if (Dot(normal, axis) < 0) return new(index, null);
        float excess = point.Z - start.Z;
        float third = Rise * (1f/3);
        if (excess > third && (!Quadruped || excess + Rise > third)) return new(index, null);
        var end = start - axis * (Radius + Reach);
        Vector3 Local(Vector3 v)
        {
            v -= box.Translation;
            return new(Dot(v, new(box.M11, box.M12, box.M13)), Dot(v, new(box.M21, box.M22, box.M23)),
                Dot(v, new(box.M31, box.M32, box.M33)));
        }
        var from = Local(start);
        var to = Local(end);
        float fraction = CastBox(from, to, halfExtents + new Vector3(convexRadius))?.Fraction ?? 1;
        return new(index, new(from, to, fraction)) { StairMaterial = fraction < 1 && isStairs?.Invoke() == true };
    }

    // B37200 excludes rays starting inside, and treats both endpoints
    // on the same boundary as outside. Test positive faces first, Z to X;
    // B37370 replaces the entry normal on an equal fraction.
    internal static FootRayHit? CastBox(Vector3 start, Vector3 end, Vector3 half)
    {
        float enter = 0, leave = 1;
        Vector3 normal = default;
        for (int sign = 1; sign >= -1; sign -= 2)
            for (int i = 2; i >= 0; i--)
            {
                float a = start[i] * sign - half[i];
                float b = end[i] * sign - half[i];
                if (a >= 0 && b >= 0) return null;
                if (a < 0 && b < 0) continue;
                float fraction = a / (a - b);
                if (a >= 0)
                {
                    if (fraction >= enter)
                    {
                        enter = fraction;
                        normal = default;
                        normal[i] = sign;
                    }
                }
                else leave = Math.Min(leave, fraction);
                if (leave < enter) return null;
            }
        return normal == default ? null : new(enter, normal);
    }
}
