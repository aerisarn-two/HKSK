using System.Numerics;

namespace HKSK.Simulation;

/// <summary>One NPC present in both Main prepare render job groups. Motion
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
        var movement = NpcMovement.Step(delta, Angles, Tilt, Process, Motion, getter, actor.Manager != null,
            scale, mover, actor.State, blocked, suppressTranslation, actor.ActorFlag4, actor.ActorFlag31);
        var output = movement.Output;
        if (manager.MovementTypes is { } types)
            types.Input = types.Input with { Scale = scale, Blocked = blocked };
        var animation = manager.StepNpc(policy, actor, actions, channels, channelInput with { Process = output.Process },
            selected, scenes, suppressed, delivered);
        var motion = animation.Frame == null ? output.Next : output.Next.Receive(animation.Frame.Graphs,
            transformSources, output.Angles, actor.State, noSim, blocked);
        return new(movement, animation, new(output.Angles, output.Tilt, output.Process, motion));
    }
}

/// <summary>Movement.Output is the earlier controller input. Next retains
/// the later transform deliveries, including those from reused poses.</summary>
public readonly record struct NpcJobFrame(MovementSelection Movement, NpcGraphUpdate Animation, NpcJobState Next);
