using System.Numerics;

namespace HKSK.Simulation;

/// <summary>Movement job output before 7898E0. AirAction has already been
/// delivered, even when the subsequent animation job will be skipped.</summary>
public readonly record struct NpcPhysicalFrame(NpcJobState Next, NpcBody Body, NpcJobFlags Flags,
    MovementSelection? Movement, ActorFrameResult? Simulation, NpcActionResult? AirAction)
{
    /// <summary>Optional post-action query. A target replaces the scene root
    /// translation and actor position, not the preceding move-finish event.</summary>
    public TerrainSample? Terrain { get; init; }
    /// <summary>Updated collidable word when ProxyScene.LocalRays is supplied.
    /// Carry Word into animation and the next movement query.</summary>
    public ControllerFilterChange? Filter { get; init; }
}

/// <summary>Ordinary 689370 route for a loaded standing quadruped in one
/// cell. Use NpcControllerScene.Route first. No mounted actor, flight
/// correction, broadphase relocation or special yaw storage.</summary>
public readonly record struct NpcBody(QuadrupedProxy Proxy, MoveFinishActor Actor)
{
    /// <summary>Execute the resolved movement job. Null delta retains newly
    /// issued jump requests. Pass Next to Animate, and retain Body and the
    /// controller flags across jobs. Refresh is the scene test for this frame;
    /// the previous frame's flags select the tilt cast and quick simulation.</summary>
    public NpcPhysicalFrame Move(NpcJobState state, float? delta, float scale, ActorGraphWords? getter,
        Func<float, MovementCommand> mover, ActionActor actor, NpcActions actions, ProxyScene scene,
        NpcJobFlags flags, float globalDelta, bool refresh, bool sceneFlag20, bool globalFlag,
        bool suppressTranslation = false, CharacterJump? request = null, float acrobatics = 0,
        Func<float, float>? adjustFallDamage = null, ExteriorTerrain? terrain = null)
    {
        var proxy = request is { } jump ? Proxy.RequestJump(jump) : Proxy;
        ControllerFilterChange? filter = scene.LocalRays is { } rays ? new(rays.ControllerFilter, false) : null;
        if (delta is not { } dt)
            return new(state, this with { Proxy = proxy }, flags, null, null, null) { Filter = filter };
        if (actor.State.SitSleep != 0 || actor.State.FullRotation || Actor.Player || !Actor.HasController ||
            !Actor.HasCell || !Actor.Has3D || (flags.Actor & 2) != 0 ||
            (flags.Controller & ((1u << 17) | (1u << 11) | 32)) != 0)
            throw new NotSupportedException("Expected a loaded standing NPC on the simulated proxy route.");
        var (movement, next) = state.Move(dt, scale, getter, mover, actor, suppressTranslation: suppressTranslation);
        if (scene.LocalRays is { } local)
        {
            if (local.Phantom == null) throw new InvalidDataException("Expected an attached phantom.");
            filter = ControllerFilterChange.Dispatch(local.ControllerFilter, NpcControllerRoute.Simulate, flags.Controller);
            local = local with { ControllerFilter = filter.Value.Word };
            scene = scene with { PhantomTiltFraction = local.LocalTiltFraction };
        }
        if ((flags.Controller & (1u << 18)) != 0)
            scene = scene with { TiltFraction = scene.PhantomTiltFraction ??
                throw new InvalidDataException("Missing phantom tilt query.") };
        proxy = proxy with { Tilt = proxy.Tilt with { Pitch = next.Tilt.X, Roll = next.Tilt.Y } };
        var input = movement.Output.Frame(globalDelta, refresh, (flags.Controller & (1u << 20)) != 0) with
        {
            FollowRagdoll = movement.SetControllerBit12 || (flags.Controller & 4096) != 0
        };
        var simulation = input.Step(proxy, scene, Actor, acrobatics: acrobatics, adjustFallDamage: adjustFallDamage);
        var frame = simulation.Proxy;
        var updated = frame.State;
        NpcActionResult? action = simulation.Request is { } air ? actions.Request(actor, air) : null;
        // 689FEF reads the frame yaw modified in place at 106547B.
        float yaw = frame.Plan.Count == 0 ? next.Angles.Z : actor.State.SetYaw(next.Angles.Z, frame.Plan.AdjustedYaw);
        next = next with { Angles = next.Angles with { Z = yaw }, Tilt = new(updated.Tilt.Pitch, updated.Tilt.Roll) };
        var body = new NpcBody(updated, Actor with { Position = frame.Finish?.ActorPosition ?? Actor.Position });
        var post = flags.AfterMovement(movement, sceneFlag20, globalFlag, frame);
        // 68A00C precedes the exterior and support gates, after air actions.
        bool preserve = Actor.KeepHeight();
        TerrainSample? sample = null;
        if (terrain != null)
        {
            var point = frame.Finish?.EventPosition ??
                ProxyMoveFinish.Position(updated.Phantom, updated.Body.Offset) * CharacterJump.ToGame;
            sample = terrain.Query(point, (post.Controller & 256) != 0, preserve);
            if (sample?.Target is { } target) (body, post) = body.Relocate(target, post);
        }
        return new(next, body, post, movement, simulation, action) { Terrain = sample, Filter = filter };
    }

    /// <summary>6770A0 with R8B set and an attached non-broadphase proxy.
    /// Clears the measured velocity, contact history, fall peak and impact
    /// bit. Controller output +90 and elapsed fall time remain live.</summary>
    public (NpcBody Body, NpcJobFlags Flags) Relocate(Vector3 target, NpcJobFlags flags)
    {
        if (!Actor.HasController || !Actor.HasCell || !Actor.Has3D || !float.IsFinite(target.LengthSquared()))
            throw new InvalidDataException("Expected a loaded actor and finite relocation target.");
        var phantom = Proxy.Phantom;
        phantom.Translation = target * CharacterJump.ToHavok + MovementArbiter.Rotate(Proxy.Body.Offset, phantom);
        var controller = Proxy.Controller;
        var moved = Proxy with
        {
            Phantom = phantom, Velocity = default, PreviousDisplacement = default, Manifold = [],
            Controller = controller with { Motion = controller.Motion with { FallStartZ = 0 } }
        };
        return (new(moved, Actor with { Position = target }), flags with { Controller = flags.Controller & ~128u });
    }
}
