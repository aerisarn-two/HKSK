using HKSK.Engine;
using HKX2;
using Edge = HKX2.hkbStateMachineTransitionInfo;
using State = HKX2.hkbStateMachineStateInfo;

namespace HKSK.Simulation;

public sealed record NestedState(string Machine, int Id, string State, int PreviousId, float TimeInState,
    int[] Active, float[] Ages);
public readonly record struct NestedUpdate(string Machine, float Delta, float[] EffectSteps);
public readonly record struct NestedLifetime(string Machine, bool Entering, int? EntryIndex);

/// <summary>One direct child machine. Dispatch changes state immediately; generator
/// membership is committed only if the child survives the parent's dispatch.</summary>
internal sealed class NestedMachine
{
    private readonly hkbStateMachine machine;
    private readonly Func<State, MotionClip> clip;
    private readonly Queue<int> queue;
    private readonly List<NestedLifetime> lifetimes;
    private readonly List<NestedUpdate> updates;
    private readonly Action<MotionClip, bool> activation;
    private Edge? pending;
    private MotionClip[]? retiring;
    public MachineRuntime Runtime { get; }
    public MotionPlayer Player { get; }
    public NestedState State => new(machine.m_name, Runtime.Current.m_stateId, Runtime.Current.m_name,
        Runtime.PreviousId, Runtime.TimeInState, Runtime.ActiveTargets.ToArray(), Runtime.ActiveAges.ToArray());

    public NestedMachine(hkbStateMachine machine, int? entry, Variables words, Func<State, MotionClip> clip,
        TransitionEvents mode, Queue<int> queue, List<NestedLifetime> lifetimes, List<NestedUpdate> updates,
        Action<MotionClip, bool> activation)
    {
        this.machine = machine;
        this.clip = clip;
        this.queue = queue;
        this.lifetimes = lifetimes;
        this.updates = updates;
        this.activation = activation;
        Runtime = new(machine, words, graphClocks: false, entryId: entry);
        Player = new(Direct(Runtime.Current), capacity: machine.m_maxSimultaneousTransitions, nativeClocks: true)
        {
            DefaultEvents = mode, ActivationChanged = activation
        };
        // AF7339 stores the array index; AF8D6A consumes it once to recover the ID.
        lifetimes.Add(new(machine.m_name, true, entry == null ? null :
            machine.m_states.TakeWhile(s => s.m_stateId != entry).Count()));
        Drain(false);
    }

    private MotionClip Direct(State state) => state.m_generator is hkbClipGenerator ? clip(state) :
        throw new NotSupportedException($"Expected a direct clip in {machine.m_name}/{state.m_name}.");

    private void Drain(bool suppressed)
    {
        while (Runtime.TryDequeue(out int id))
            if (!suppressed) queue.Enqueue(id);
    }

    public ChildDispatch Dispatch(int id)
    {
        pending = Runtime.Dispatch(id);
        Drain(false);
        return new(machine.m_name, pending?.m_toStateId, pending?.m_transition?.m_name);
    }

    public void Rebuild(MotionPlayer parent)
    {
        if (pending == null) return;
        var target = Direct(Runtime.Current);
        var fade = pending.m_transition is hkbBlendingTransitionEffect fx ? Fade.FromEffect(fx) : null;
        if (Runtime.Current.m_stateId != pending.m_toStateId || fade is { StartFraction: not 0 } ||
            parent.IsActive(target))
            throw new NotSupportedException($"Unsupported nested transition to {machine.m_name}/{pending.m_toStateId}.");
        Player.Transition(target, fade, null, pending.m_toStateId);
        pending = null;
    }

    public PoseFrame Advance(float dt, bool suppressed, bool retiringBranch, List<ClipUpdate>? clips,
        Action<Crossing>? cue)
    {
        // When both levels retire together the old active list determines
        // the order, including the child's destination before its source.
        if (retiringBranch)
        {
            retiring = Player.ActiveLeaves.ToArray();
            Player.ActivationChanged = null;
        }
        Player.CueRaised = suppressed ? null : cue;
        float[] steps = new float[Runtime.ActiveCount];
        var pose = Player.Step(dt, true, steps, clips);
        if (Runtime.Update(dt, steps) != null)
            throw new NotSupportedException("Delayed nested initiation requires a joint graph rebuild.");
        updates.Add(new(machine.m_name, dt, steps));
        Drain(suppressed);
        return pose;
    }

    public void Deactivate()
    {
        foreach (var leaf in retiring ?? Player.ActiveLeaves) activation(leaf, false);
        lifetimes.Add(new(machine.m_name, false, null));
    }
}
