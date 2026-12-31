using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>One collision candidate. The shape receives a local
/// Havok-space segment and returns a shape-local normal.</summary>
public sealed record FootRayShape(uint Filter, Matrix4x4 Transform, Func<FootRay, FootRayHit?> Cast)
{
    /// <summary>B37200: an unkeyed hkpBoxShape. Half extents exclude the
    /// convex radius. Frame and dimensions use Havok units.</summary>
    public static FootRayShape Box(uint filter, ProxyBox box)
    {
        ProxyStep.CheckFrame(box.Frame);
        var half = box.HalfExtents;
        if (half.X <= 0 || half.Y <= 0 || half.Z <= 0 || box.ConvexRadius < 0 ||
            !float.IsFinite(half.LengthSquared() + box.ConvexRadius))
            throw new InvalidDataException("Invalid foot ray box.");
        var expanded = half + new Vector3(box.ConvexRadius);
        return new(filter, box.Frame, ray => ProxyStep.CastBox(ray.From, ray.To, expanded));
    }
}

/// <summary>One collision agent's opposite collidable. Keep shapeless entries
/// in the input: Skyrim skips them only after ordering the contacts.</summary>
public readonly record struct FootRayContact(uint SortKey, FootRayShape? Shape);

/// <summary>Snapshot of a rigid controller's linked contacts in agent order.
/// SortKey is the unsigned word at the other collidable's +24.</summary>
public sealed class FootRigidContacts
{
    internal readonly FootRayContact[] Ordered;

    public FootRigidContacts(IEnumerable<FootRayContact> contacts, bool fixedBody)
    {
        Ordered = contacts.ToArray();
        if (fixedBody && Ordered.Length > 1) Sort(0, Ordered.Length-1);
    }

    // C03870 copies the array. Only motion type 5 calls C03A10. Its
    // equal-key swaps determine which equal-distance normal survives.
    private void Sort(int first, int last)
    {
        while (first < last)
        {
            int i = first, j = last;
            uint pivot = Ordered[first + (last-first)/2].SortKey;
            do
            {
                while (Ordered[i].SortKey < pivot) i++;
                while (Ordered[j].SortKey > pivot) j--;
                if (i > j) break;
                (Ordered[i], Ordered[j]) = (Ordered[j], Ordered[i]);
                i++;
                j--;
            } while (i <= j);
            if (first < j) Sort(first, j);
            first = i;
        }
    }
}

/// <summary>Collision object attached to a scene node. A missing body has
/// no world or filter. Its presence still ends the scene search.</summary>
public sealed record FootRayCollision(uint Filter, Func<FootRay, FootRayHit?>? World);

/// <summary>Reference scene tree in runtime child order, including empty slots.</summary>
public sealed record FootRayNode(FootRayCollision? Collision, IReadOnlyList<FootRayNode?> Children)
{
    internal FootRayCollision? FirstCollision()
    {
        if (Collision != null) return Collision;
        foreach (var child in Children)
            if (child?.FirstCollision() is { } found) return found;
        return null;
    }
}

/// <summary>Reference data resolved for each ray. Null Phantom means
/// no suitable type-2 phantom. An empty phantom is still a valid cast target.
/// The world query receives Havok coordinates and Skyrim's layer-43 filter.</summary>
public sealed record FootRayScene(uint RaceFlags, uint ControllerFilter, IReadOnlyList<FootRayShape>? Phantom,
    Func<FootRay, FootRayHit?>? World)
{
    public FootRigidContacts? Rigid { get; init; }
    /// <summary>Optional shared state. Every foot ray rewrites layer 43
    /// and its reciprocal bits, even when no target is available.</summary>
    public SkyrimCollisionFilter? CollisionFilter { get; init; }
    /// <summary>Observe each local query in Havok units before filtering,
    /// including queries which reach no shape.</summary>
    public Action<FootRay>? LocalQuery { get; init; }

    /// <summary>54B280: pass a controller only for a resolved Actor. Otherwise
    /// supply Get3D, or null for a missing handle. This lookup runs per ray.</summary>
    public static FootRayScene FromReference(FootRayScene? controller, Func<FootRayNode?>? get3D)
    {
        if (controller != null) return controller;
        // 1052030 returns the first collision object, even if its body or
        // world is missing. This route forces world queries regardless of race.
        var collision = get3D?.Invoke()?.FirstCollision();
        return new(1 << 17, collision?.Filter ?? 0, null, collision?.World);
    }

    /// <summary>10CA760 with controller bit 18. Both endpoints are in Havok
    /// units. Use the complete controller word and current filter table,
    /// without the foot-specific layer replacement or normal test.</summary>
    public float? LocalTiltFraction(Vector3 from, Vector3 to) =>
        CastLocal(new(from, to, ControllerFilter), CollisionFilter ??
            throw new InvalidDataException("Missing tilt collision filter."))?.Fraction;

    internal FootRayHit? CastLocal(FootRay ray, SkyrimCollisionFilter collision)
    {
        LocalQuery?.Invoke(ray);
        FootRayHit? best = null;
        if (Phantom != null)
        {
            // 1096BD0 iterates backwards, keeping the first tie.
            for (int i = Phantom.Count - 1; i >= 0; i--)
                Consider(Phantom[i]);
        }
        else if (Rigid != null)
        {
            // 1054410 visits the temporary agent list in forward order.
            foreach (var contact in Rigid.Ordered)
                if (contact.Shape != null) Consider(contact.Shape);
        }
        else throw new InvalidDataException("Missing local controller target.");
        return best;

        void Consider(FootRayShape shape)
        {
            if (!collision.Allows(ray.Filter!.Value, shape.Filter)) return;
            var frame = shape.Transform;
            ProxyStep.CheckFrame(frame);
            var inverse = Matrix4x4.Transpose(frame);
            Vector3 Local(Vector3 p) => MovementArbiter.Rotate(p - frame.Translation, inverse);
            if (shape.Cast(new(Local(ray.From), Local(ray.To), ray.Filter)) is not { } hit ||
                best is { } prior && hit.Fraction >= prior.Fraction) return;
            best = new(hit.Fraction, MovementArbiter.Rotate(hit.Normal, frame));
        }
    }
}

/// <summary>54AC90 / 54AF00: a registered CachedRaycastData for an NPC.
/// Pass Cast to SceneFootBinding. Supply sorted phantom candidates or rigid contacts.</summary>
public sealed class SkyrimFootCaster(Func<FootRayScene> resolve)
{
    public const ulong LayerMask = 0x10002200e;
    private SkyrimCollisionFilter? privateFilter;
    public bool AnyHit { get; internal set; }
    public FootRay? LastQuery { get; private set; }
    public bool UsedPhantom { get; private set; }
    public bool UsedRigid { get; private set; }
    public void ClearHits() => AnyHit = false;

    public FootRayHit? Cast(FootRay ray)
    {
        var scene = resolve();
        // 54B1E0 discards the modifier filter. 54B280 refreshes the
        // controller group and race on every call, even on a DB cache hit.
        uint filter = (scene.ControllerFilter & 0xffff0000) | 43;
        var collision = scene.CollisionFilter ?? (privateFilter ??= new());
        collision.SetLayer(43, LayerMask);
        var segment = new FootRay(ray.From * CharacterJump.ToHavok, ray.To * CharacterJump.ToHavok, filter);
        bool local = (scene.RaceFlags & (1 << 17)) == 0;
        UsedPhantom = local && scene.Phantom != null;
        UsedRigid = local && !UsedPhantom && scene.Rigid != null;
        LastQuery = UsedPhantom || UsedRigid || scene.World != null ? segment : null;
        var result = UsedPhantom || UsedRigid ? scene.CastLocal(segment, collision) : scene.World?.Invoke(segment);
        // 54B11E tests the closest hit, not each candidate. There is no
        // second pass for an upward-facing surface behind a rejected one.
        if (result is not { } hit || !(hit.Normal.Z > 0)) return null;
        AnyHit = true;
        float square = Dot(hit.Normal, hit.Normal);
        return new(hit.Fraction, square == 0 ? default : hit.Normal * ReciprocalRoot(square));
    }
}
