using System.Numerics;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>One sorted phantom candidate. The shape receives a local
/// Havok-space segment and returns a shape-local normal.</summary>
public sealed record FootRayShape(uint Filter, Matrix4x4 Transform, Func<FootRay, FootRayHit?> Cast);

/// <summary>Loaded NPC proxy data resolved for each ray. Null Phantom means
/// no suitable type-2 phantom. An empty phantom is still a valid cast target.
/// The world query receives Havok coordinates and Skyrim's layer-43 filter.</summary>
public sealed record FootRayScene(uint RaceFlags, uint ControllerFilter, IReadOnlyList<FootRayShape>? Phantom,
    Func<FootRay, FootRayHit?>? World);

/// <summary>54AC90 / 54AF00: a registered CachedRaycastData for an NPC proxy.
/// Pass Cast to SceneFootBinding. Supply already sorted broadphase candidates.</summary>
public sealed class SkyrimFootCaster(Func<FootRayScene> resolve)
{
    public const ulong LayerMask = 0x10002200e;
    public bool AnyHit { get; private set; }
    public FootRay? LastQuery { get; private set; }
    public bool UsedPhantom { get; private set; }
    public void ClearHits() => AnyHit = false;

    public FootRayHit? Cast(FootRay ray)
    {
        var scene = resolve();
        // 54B1E0 discards the modifier filter. 54B280 refreshes the
        // controller group and race on every call, even on a DB cache hit.
        uint filter = (scene.ControllerFilter & 0xffff0000) | 43;
        var segment = new FootRay(ray.From * CharacterJump.ToHavok, ray.To * CharacterJump.ToHavok, filter);
        UsedPhantom = (scene.RaceFlags & (1 << 17)) == 0 && scene.Phantom != null;
        LastQuery = UsedPhantom || scene.World != null ? segment : null;
        var result = UsedPhantom ? CastPhantom(segment, scene.Phantom!) : scene.World?.Invoke(segment);
        // 54B11E tests the closest hit, not each candidate. There is no
        // second pass for an upward-facing surface behind a rejected one.
        if (result is not { } hit || !(hit.Normal.Z > 0)) return null;
        AnyHit = true;
        float square = Dot(hit.Normal, hit.Normal);
        return new(hit.Fraction, square == 0 ? default : hit.Normal * ReciprocalRoot(square));
    }

    // 107C870 specialized to a layer-43 ray (no subpart or ragdoll bits).
    private static bool Accept(uint filter, uint other)
    {
        if ((other & 0x4000) != 0) return false;
        uint group = filter >> 16, target = other >> 16;
        if (group == 0 || target == 0) return true;
        return group != target && (LayerMask & (1UL << (int)(other & 63))) != 0;
    }

    private static FootRayHit? CastPhantom(FootRay ray, IReadOnlyList<FootRayShape> shapes)
    {
        FootRayHit? best = null;
        // 1096BD0 iterates backwards, keeping the first tie.
        for (int i = shapes.Count - 1; i >= 0; i--)
        {
            var shape = shapes[i];
            if (!Accept(ray.Filter!.Value, shape.Filter)) continue;
            var frame = shape.Transform;
            ProxyStep.CheckFrame(frame);
            var inverse = Matrix4x4.Transpose(frame);
            Vector3 Local(Vector3 p) => MovementArbiter.Rotate(p - frame.Translation, inverse);
            if (shape.Cast(new(Local(ray.From), Local(ray.To), ray.Filter)) is not { } hit ||
                best is { } prior && hit.Fraction >= prior.Fraction) continue;
            best = new(hit.Fraction, MovementArbiter.Rotate(hit.Normal, frame));
        }
        return best;
    }
}
