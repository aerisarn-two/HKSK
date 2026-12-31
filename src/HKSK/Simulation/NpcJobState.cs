using System.Numerics;

namespace HKSK.Simulation;

/// <summary>One NPC in the Main prepare render job lists. Motion
/// includes pending controller tilt from the preceding publication.</summary>
public readonly record struct NpcJobState(Vector3 Angles, Vector2 Tilt, MovementCommand Process, SyncedMotion Motion)
{
    /// <summary>789320/789380 before 7898E0. Supply an enabled movement
    /// row with positive delta, an ordinary unmounted actor, and a stable
    /// manager (actor.Manager may be null for a detached frame). Movement
    /// ends at the physical controller input. The animation job samples
    /// the resulting process, replacing channelInput.Process.</summary>
    public NpcJobFrame Step(float delta, float scale, ActorGraphWords? getter, Func<float, MovementCommand> mover,
        GraphManager manager, ActionActor actor, ActorUpdateInput policy, NpcActions actions, ActorChannels channels,
        ActorChannelInput channelInput, int selected, GraphInput[] scenes, ReadOnlySpan<bool> transformSources,
        bool noSim = false, bool blocked = false, bool suppressTranslation = false,
        IReadOnlySet<string>? suppressed = null, Action<NpcActionResult>? delivered = null)
    {
        if (transformSources.Length != scenes.Length || actor.Manager != null && actor.Manager != manager)
            throw new ArgumentException("Expected one transform subscription per graph of this actor.");
        var (movement, moved) = Move(delta, scale, getter, mover, actor, blocked, suppressTranslation);
        var (animation, next) = moved.Animate(scale, manager, actor, policy, actions, channels, channelInput,
            selected, scenes, transformSources, noSim, blocked, suppressed, delivered);
        return new(movement, animation, next);
    }

    /// <summary>67C380. Invoke only for a non-null movement job delta.
    /// Retain the returned state even if the actor has no animation job.</summary>
    public (MovementSelection Movement, NpcJobState Next) Move(float delta, float scale, ActorGraphWords? getter,
        Func<float, MovementCommand> mover, ActionActor actor, bool blocked = false, bool suppressTranslation = false)
    {
        var movement = NpcMovement.Step(delta, Angles, Tilt, Process, Motion, getter, actor.Manager != null,
            scale, mover, actor.State, blocked, suppressTranslation, actor.ActorFlag4, actor.ActorFlag31);
        var output = movement.Output;
        return (movement, new(output.Angles, output.Tilt, output.Process, output.Next));
    }

    /// <summary>7898E0 animation stage. Supply the animation job's delta
    /// in each scene, independently of any preceding movement delta.</summary>
    public (NpcGraphUpdate Animation, NpcJobState Next) Animate(float scale, GraphManager manager,
        ActionActor actor, ActorUpdateInput policy, NpcActions actions, ActorChannels channels,
        ActorChannelInput channelInput, int selected, GraphInput[] scenes, ReadOnlySpan<bool> transformSources,
        bool noSim = false, bool blocked = false, IReadOnlySet<string>? suppressed = null,
        Action<NpcActionResult>? delivered = null)
    {
        if (transformSources.Length != scenes.Length || actor.Manager != null && actor.Manager != manager)
            throw new ArgumentException("Expected one transform subscription per graph of this actor.");
        if (manager.MovementTypes is { } types)
            types.Input = types.Input with { Scale = scale, Blocked = blocked };
        var animation = manager.StepNpc(policy, actor, actions, channels, channelInput with { Process = Process },
            selected, scenes, suppressed, delivered);
        var motion = animation.Frame == null ? Motion : Motion.Receive(animation.Frame.Graphs,
            transformSources, Angles, actor.State, noSim, blocked);
        return (animation, this with { Motion = motion });
    }
}

/// <summary>Actor +204 and controller +218 after the ordinary movement
/// worker. Supply controller flags before the movement call. Assumes a loaded
/// scene root, a controller, no mount and no flight correction.</summary>
public readonly record struct NpcJobFlags(uint Actor, uint Controller)
{
    /// <summary>Controller +218 at 67D148, before the worker writes scene
    /// flags. Omit simulation only for a command-only replay.</summary>
    public uint ControllerAfterCall(MovementSelection selected, ProxyFrameResult? simulation)
    {
        uint flags = Controller;
        if (selected.SetControllerBit12) flags |= 1u << 12;
        if (simulation is { Finish: { } finish } frame)
            flags = frame.State.IntegratedFlags(flags, frame.Plan.Still, finish.HitPending);
        return flags;
    }

    /// <summary>67BD2D, 6B1620, 67D370. No movement call means no writes.
    /// GlobalFlag is the nonzero test at 323042C.</summary>
    public NpcJobFlags AfterMovement(MovementSelection? movement, bool sceneFlag20, bool globalFlag,
        ProxyFrameResult? simulation = null)
    {
        if (movement is not { } selected) return this;
        if ((Actor & 2) != 0) throw new NotSupportedException("Mounted movement flags are not verified.");
        uint flags = ControllerAfterCall(selected, simulation) & ~((1u << 18) | (1u << 20));
        if (sceneFlag20) flags |= 1u << 18;
        if (globalFlag) flags |= 1u << 20;
        return new(Actor | 4, flags);
    }
}

/// <summary>Movement.Output is the earlier controller input. Next retains
/// the later transform deliveries, including those from reused poses.</summary>
public readonly record struct NpcJobFrame(MovementSelection Movement, NpcGraphUpdate Animation, NpcJobState Next);
