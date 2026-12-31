using System.Numerics;

namespace HKSK.Simulation;

public enum ActorAirAction { Fall = 57, Land = 58 }

/// <summary>Request to the action service, not an animation event. When present,
/// VelocityZ is written to the graph in game units/s before requesting Land.</summary>
public readonly record struct ActorAirRequest(ActorAirAction Action, bool Player, float? VelocityZ)
{
    /// <summary>689C0E..689E0C. The two samples are controller +90, not the
    /// proxy's collision-adjusted velocity. Pending is the pre-frame +21C request.</summary>
    public static ActorAirRequest? Resolve(ControllerState before, bool pending, ControllerState after, bool player)
    {
        if (!Enum.IsDefined(before.Mode) || !Enum.IsDefined(after.Mode))
            throw new NotSupportedException("Expected ground, jump or air mode.");
        if (before.Mode == ControllerMode.Grounded && !pending) return null;
        if (after.Mode == ControllerMode.Grounded)
            return new(ActorAirAction.Land, player, before.Motion.Velocity.Z * CharacterJump.ToGame);
        return after.Motion.Velocity.Z * CharacterJump.ToGame > 0 ? null : new(ActorAirAction.Fall, player, null);
    }
}

public readonly record struct ActorFrameResult(ControllerFrame Input, ProxyFrameResult Proxy, ActorAirRequest? Request);

/// <summary>689971, ordinary simulated actor with a resolved displacement
/// in game units and yaw in radians. TiltDelta is the global +3275608
/// clock, independent of the movement interval. Refresh is the resolved
/// scene test; a missing scene node defaults to true.</summary>
public readonly record struct ActorFrame(float Delta, Vector3 Displacement, float Yaw, float TiltDelta,
    float MovementSpeed, bool Refresh = true, bool QuickSim = false, float PitchMultiplier = 10)
{
    public bool FollowRagdoll { get; init; }

    public ControllerFrame Input(bool tryStep, bool player) =>
        new(Delta, Displacement, Yaw, tryStep, QuickSim, ForceSupport: player || Refresh)
        {
            MovementSpeed = RagdollMapper.Dot(Displacement, Displacement) > 0 ? MovementSpeed : 0,
            FollowRagdoll = FollowRagdoll
        };

    public ActorFrameResult Step(QuadrupedProxy proxy, ProxyScene scene, MoveFinishActor actor,
        CharacterJump? request = null, float acrobatics = 0, Func<float, float>? adjustFallDamage = null)
    {
        float gain = PitchMultiplier * TiltDelta;
        if (!float.IsFinite(gain) || TiltDelta < 0 || !float.IsFinite(MovementSpeed))
            throw new InvalidDataException("Invalid actor frame.");
        var input = Input(proxy.TryStep, actor.Player);
        var prepared = proxy with { Tilt = proxy.Tilt with { Gain = gain } };
        var result = prepared.Step(input, scene, actor, request, acrobatics, adjustFallDamage);
        var action = ActorAirRequest.Resolve(proxy.Controller, request.HasValue || proxy.Pending.HasValue,
            result.State.Controller, actor.Player);
        return new(input, result, action);
    }
}
