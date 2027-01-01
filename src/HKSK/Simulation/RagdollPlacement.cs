using System.Numerics;
using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>Pointer presence during one wrapper update. The instance's body
/// array must be readable even when its first element is null. BCAE00 tests
/// the first body's world for presence, not identity with the wrapper world.</summary>
public readonly record struct RagdollAttachment(bool WrapperWorld, bool Driver, bool Instance,
    bool FirstBody, bool BodyWorld)
{
    public bool HasRagdoll => Driver && Instance;
    public bool SuppressesPublication => WrapperWorld && HasRagdoll && FirstBody && BodyWorld;
}

/// <summary>One non-null manager slot at transform-event delivery. HasRagdoll
/// is BD3660 (ragdoll driver +88), independent of BCAE00's publication gate.</summary>
public readonly record struct RagdollWrapper(BoneTransform Character, bool HasRagdoll);

/// <summary>6B1AB0 on a loaded unmounted NPC. The process delta is stored
/// before the optional absolute placement. A null Source means no placement,
/// while a null selected wrapper within the array selects identity.</summary>
public readonly record struct RagdollPlacement(NpcJobState Next, Vector3 Position, QuadrupedProxy? Proxy,
    int? Source)
{
    /// <summary>Supply a stable manager snapshot (empty for no manager) and
    /// the subscribed event. Blocked is process +137. Keep the updated proxy
    /// and actor state for the next event, including within a single frame.</summary>
    public static RagdollPlacement Receive(NpcJobState job, Vector3 position, Matrix4x4 delta,
        ReadOnlySpan<RagdollWrapper?> graphs, int selected, NpcMovementState state,
        QuadrupedProxy? proxy, uint controllerFlags, bool blocked = false,
        bool actorFlag4 = false, bool actorFlag31 = false, ProxyScene? scene = null)
    {
        state.Validate(allowKnockSix: true);
        bool noSim = proxy != null && (controllerFlags & (1u << 17)) != 0;
        var motion = job.Motion.Receive(delta, job.Angles, state, noSim, blocked);
        var next = job with { Motion = motion };
        // 6B7C40 stops at the first positive predicate. 6B1E48 then
        // reads +B0 again, not necessarily the graph that passed.
        foreach (var graph in graphs)
        {
            if (graph is not { HasRagdoll: true }) continue;
            if (!state.Inhibited(actorFlag4, actorFlag31)) break;
            if ((uint)selected >= graphs.Length)
                throw new NotSupportedException("Ragdoll placement requires an in-range manager selection.");
            var world = SceneBones.Export(graphs[selected]?.Character ?? BoneTransform.Identity).Rigid;
            position = world.Translation;
            var rotation = AnimationMovement.Euler(world);
            if (proxy != null)
            {
                var frame = proxy.Phantom;
                ProxyScene.Place(ref frame, position, proxy.Body.Offset, scene, proxy.Body);
                // Direct slot +18, not Actor +548. Velocity and fall state survive.
                proxy = proxy with
                {
                    Phantom = frame, PreviousDisplacement = default, Manifold = [],
                    Tilt = proxy.Tilt with { Pitch = rotation.X, Roll = rotation.Y }
                };
                next = next with { Tilt = new(rotation.X, rotation.Y) };
            }
            // 2F0E20 bypasses the normal 6740B0 life/knock gate.
            float yaw = rotation.Z < 0 ? rotation.Z + MathF.Tau : rotation.Z;
            next = next with { Angles = next.Angles with { Z = yaw } };
            return new(next, position, proxy, selected);
        }
        return new(next, position, proxy, null);
    }
}
