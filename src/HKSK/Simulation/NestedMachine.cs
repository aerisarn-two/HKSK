using HKSK.Engine;
using HKX2;
using Edge = HKX2.hkbStateMachineTransitionInfo;
using State = HKX2.hkbStateMachineStateInfo;

namespace HKSK.Simulation;

public sealed record NestedState(string Machine, int Id, string State, int PreviousId, float TimeInState,
    int[] Active, float[] Ages)
{
    public NestedState? Child { get; init; }
}
public readonly record struct NestedUpdate(string Machine, float Delta, float[] EffectSteps);
public readonly record struct NestedLifetime(string Machine, bool Entering, int? EntryIndex);

/// <summary>One direct child machine. Dispatch changes state immediately; generator
/// membership is committed only if the child survives the parent's dispatch.</summary>
internal sealed class NestedMachine
{
    private readonly hkbStateMachine machine;
    private readonly Func<State, MotionClip> clip;
    internal delegate BlenderPlayer TreeFactory(hkbGenerator group, Func<hkbStateMachine, int?, NestedMachine> create, int? entry);
    private readonly TreeFactory tree;
    private readonly Queue<int> queue;
    private readonly List<NestedLifetime> lifetimes;
    private readonly List<NestedUpdate> updates;
    private readonly Func<hkbGenerator?, MotionPlayer, StateModifiers?> activate;
    private readonly Func<hkbStateMachine, int?, NestedMachine> create;
    private Edge? pending;
    internal bool PendingRebuild => pending != null || Player.Nested?.PendingRebuild == true;
    public MachineRuntime Runtime { get; }
    public MotionPlayer Player { get; }
    public NestedState State => new(machine.m_name, Runtime.Current.m_stateId, Runtime.Current.m_name,
        Runtime.PreviousId, Runtime.TimeInState, Runtime.ActiveTargets.ToArray(), Runtime.ActiveAges.ToArray())
        { Child = Player.Nested?.State };

    public NestedMachine(hkbStateMachine machine, int? entry, Variables words, Func<State, MotionClip> clip,
        TreeFactory tree, TransitionEvents mode, Queue<int> queue,
        List<NestedLifetime> lifetimes, List<NestedUpdate> updates,
        Action<MotionClip, bool> activation, Func<hkbGenerator?, MotionPlayer, StateModifiers?> activate,
        hkbStateMachine[] ancestors)
    {
        if (ancestors.Any(a => ReferenceEquals(a, machine)))
            throw new NotSupportedException($"Recursive state machine {machine.m_name}.");
        create = (child, start) => new(child, start, words, clip, tree, mode, queue, lifetimes, updates,
            activation, activate, [.. ancestors, machine]);
        this.machine = machine;
        this.clip = clip;
        this.tree = tree;
        this.queue = queue;
        this.lifetimes = lifetimes;
        this.updates = updates;
        this.activate = activate;
        Runtime = new(machine, words, graphClocks: true, entryId: entry, allowNested: true);
        // AF7339 stores the array index; AF8D6A consumes it once to recover the ID.
        lifetimes.Add(new(machine.m_name, true, entry == null ? null :
            machine.m_states.TakeWhile(s => s.m_stateId != entry).Count()));
        Drain(false);
        var generator = ActiveGenerators.Unwrap(Runtime.Current.m_generator);
        Player = generator is hkbStateMachine nested
            ? new(create(nested, null), machine.m_maxSimultaneousTransitions) { DefaultEvents = mode }
            : generator is hkbBlenderGenerator or hkbManualSelectorGenerator
            ? new(tree(generator, create, null), machine.m_maxSimultaneousTransitions) { DefaultEvents = mode }
            : new(clip(Runtime.Current), capacity: machine.m_maxSimultaneousTransitions, nativeClocks: true)
                { DefaultEvents = mode };
        Player.ActivationChanged = activation;
        Player.DestinationModifiers = activate(Runtime.Current.m_generator, Player);
        Runtime.Nested = Player.Nested?.Runtime;
    }

    private void Drain(bool suppressed)
    {
        while (Runtime.TryDequeue(out int id))
            if (!suppressed) queue.Enqueue(id);
    }

    public ChildDispatch Dispatch(int id)
    {
        pending = Runtime.Dispatch(id);
        if (pending != null) Runtime.Nested = null;
        Drain(false);
        return new(machine.m_name, pending?.m_toStateId, pending?.m_transition?.m_name);
    }

    public void Rebuild(MotionPlayer parent, MotionPlayer root)
    {
        if (!PendingRebuild) return;
        var previous = Player.Nested;
        Player.Seeked = parent.Seeked;
        if (pending != null) Apply(root);
        if (previous == Player.Nested) previous?.Rebuild(Player, root);
        Runtime.Nested = Player.DestinationMachine?.Runtime;
        parent.ChildRebuilt();
        pending = null;
    }

    private void Apply(MotionPlayer root)
    {
        var pending = this.pending!;
        var fade = pending.m_transition is hkbBlendingTransitionEffect fx ? Fade.FromEffect(fx) : null;
        if (Runtime.Current.m_stateId != pending.m_toStateId || fade is { StartFraction: not 0 })
            throw new NotSupportedException($"Unsupported nested transition to {machine.m_name}/{pending.m_toStateId}.");
        var generator = ActiveGenerators.Unwrap(Runtime.Current.m_generator);
        int? entry = (pending.m_flags & (short)TransitionFlags.FLAG_TO_NESTED_STATE_ID_IS_VALID) != 0 ?
            pending.m_toNestedStateId : null;
        if (generator is hkbStateMachine nested)
        {
            var child = create(nested, entry);
            if (child.Player.ActiveLeaves.Any(root.IsActive))
                throw new NotSupportedException($"Shared descendant clip in {machine.m_name}.");
            Player.Transition(child, fade, pending.m_toStateId, activate(Runtime.Current.m_generator, Player));
        }
        else if (generator is hkbBlenderGenerator or hkbManualSelectorGenerator)
        {
            var group = tree(generator, create, entry);
            if (group.Clips.Any(root.IsActive))
                throw new NotSupportedException($"Shared tree leaves in {machine.m_name}.");
            Player.Transition(group, fade, pending.m_toStateId, activate(Runtime.Current.m_generator, Player));
        }
        else
        {
            var target = clip(Runtime.Current);
            if (root.IsActive(target))
                throw new NotSupportedException($"Shared child clip in {machine.m_name}.");
            Player.Transition(target, fade, activate(Runtime.Current.m_generator, Player), pending.m_toStateId);
        }
    }

    public PoseFrame Advance(float dt, float frameTime, bool suppressed, bool retiringBranch, List<ClipUpdate>? clips,
        Action<Crossing>? cue)
    {
        // When both levels retire together the old active list determines
        // the order, including the child's destination before its source.
        Player.CueRaised = cue;
        float[] steps = new float[Runtime.ActiveCount];
        var pose = Player.Step(dt, true, steps, clips, suppressAll: suppressed,
            retiringBranch: retiringBranch, frameTime: frameTime, updateMachine: () =>
            {
                if (Runtime.Update(dt, steps) != null)
                    throw new NotSupportedException("Delayed nested initiation requires a joint graph rebuild.");
                updates.Add(new(machine.m_name, dt, steps));
                Drain(suppressed);
            });
        Runtime.Nested = Player.DestinationMachine?.Runtime;
        return pose;
    }

    public void Deactivate()
    {
        Player.DeactivateAll();
        Runtime.Exit(queue);
        lifetimes.Add(new(machine.m_name, false, null));
    }
}
