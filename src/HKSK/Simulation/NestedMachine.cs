using HKSK.Engine;
using HKX2;
using Edge = HKX2.hkbStateMachineTransitionInfo;
using State = HKX2.hkbStateMachineStateInfo;

namespace HKSK.Simulation;

public sealed record NestedState(string Machine, int Id, string State, int PreviousId, float TimeInState,
    int[] Active, float[] Ages)
{
    public NestedState? Child { get; init; }
    public NestedState? Sibling { get; init; }
    public int[] Pending { get; init; } = [];
}
public readonly record struct NestedUpdate(string Machine, float Delta, float[] EffectSteps)
{
    /// <summary>Forced entry consumed on update without a new activation.</summary>
    public int? EntryIndex { get; init; }
}
public readonly record struct NestedLifetime(string Machine, bool Entering, int? EntryIndex);

/// <summary>One direct child machine. Dispatch changes state immediately; generator
/// membership is committed only if the child survives the parent's dispatch.</summary>
internal sealed class NestedMachine
{
    private readonly hkbStateMachine machine;
    private readonly Func<State, StateClip> clip;
    internal sealed record ForcedEntry(int State, ForcedEntry? Child = null);
    internal delegate MotionPlayer? Lookup(hkbStateMachine parent, hkbGenerator saved);
    internal delegate NestedMachine? Published(hkbStateMachine target);
    internal delegate NestedMachine Factory(hkbStateMachine machine, int? entry, Published? published = null,
        ForcedEntry? below = null, Lookup? reuse = null);
    internal delegate BlenderPlayer TreeFactory(hkbGenerator group, Factory create, int? entry,
        hkbStateMachine? target, MotionPlayer? owner = null, GeneratorEffect? effect = null);
    private readonly TreeFactory tree;
    private readonly BehaviorLinks? links;
    internal GraphEvents Events { get; }
    internal bool Referenced { get; }
    // The reference and the linked graph each publish the child clock
    // and map the step through it. Both float32 round trips are observable.
    internal float MapReferenceStep(float step, bool zeroGraphStep)
    {
        if (!Referenced || zeroGraphStep) return step;
        var clock = PublishedClock;
        return clock.ChildStep(clock, clock.ChildStep(clock, step));
    }
    private readonly List<NestedLifetime> lifetimes;
    private readonly List<NestedUpdate> updates;
    private readonly Func<hkbGenerator?, MotionPlayer, StateModifiers?> activate;
    private readonly Factory create;
    private readonly HashSet<hkbStateMachine>? pendingChanges;
    private readonly ModifierContext context;
    private MachineRuntime? NestedRuntime => Player.NestedRuntime(Runtime.Target(Runtime.PlaybackState));
    private Edge? pending;
    private ForcedEntry? pendingBelow;
    private NestedMachine? commonOwner, commonBorrower, pendingBorrow;
    private bool SharesDirectChild => commonOwner != null || commonBorrower != null;
    private bool reenter;
    private int? forcedState;
    private GraphClock? sharedClock;
    internal GraphClock PublishedClock => sharedClock ?? Player.PublishedClock;
    internal bool ReentryChange { get; private set; }
    internal bool PendingRebuild => pending != null || Player.PendingChildren;
    internal bool ChangingState => pending != null;

    internal void Reenter(Fade fade, int? entry)
    {
        if (reenter || Referenced || SharesDirectChild || Runtime.PendingTargets.Any())
            throw new NotSupportedException($"Unsupported live re-entry of {machine.m_name}.");
        if (entry.HasValue) forcedState = entry;
        if (fade.Reentry == Reentry.Continue) return;
        // AF3790 sets +101. AF8D6A does not read +FC until the update.
        reenter = true;
        Player.RestartDescendants(fade);
    }
    internal hkbStateMachine Saved => machine;
    public MachineRuntime Runtime { get; }
    public MotionPlayer Player { get; }
    public NestedState State(NestedState? sibling) => new(machine.m_name, Runtime.Current.m_stateId, Runtime.Current.m_name,
        Runtime.PreviousId, Runtime.TimeInState, Runtime.ActiveTargets.ToArray(), Runtime.ActiveAges.ToArray())
        { Child = Player.NestedState, Sibling = sibling, Pending = Runtime.PendingTargets.ToArray() };

    public NestedMachine(hkbStateMachine machine, int? entry, Variables words, Func<State, StateClip> clip,
        TreeFactory tree, TransitionEvents mode, Queue<GraphEvent> queue,
        List<NestedLifetime> lifetimes, List<NestedUpdate> updates,
        Action<MotionClip, bool> activation, Func<hkbGenerator?, MotionPlayer, StateModifiers?> activate,
        hkbStateMachine[] ancestors, HashSet<hkbStateMachine>? pendingChanges, BehaviorLinks? links,
        ModifierContext context, MachineDescriptors descriptors, Published? published = null, ForcedEntry? below = null,
        Lookup? reuse = null)
    {
        if (ancestors.Any(a => ReferenceEquals(a, machine)))
            throw new NotSupportedException($"Recursive state machine {machine.m_name}.");
        this.links = links;
        this.context = context;
        var scope = links?.Of(machine);
        Events = new(queue, scope);
        Referenced = scope != null && !ReferenceEquals(scope, links!.Of(ancestors[^1]));
        create = (child, start, peer, path, lookup) => new(child, start, words, clip, tree, mode, queue, lifetimes, updates,
            activation, activate, [.. ancestors, machine], pendingChanges, links, context, descriptors, peer, path, lookup);
        this.pendingChanges = pendingChanges;
        this.machine = machine;
        this.clip = clip;
        this.tree = tree;
        this.lifetimes = lifetimes;
        this.updates = updates;
        this.activate = activate;
        Runtime = new(machine, scope?.Words ?? words, graphClocks: true, entryId: entry, allowNested: true,
            writes: context.MachineWrites, links: links, onEntry: context.EnterState, descriptors: descriptors)
            { InactiveNestedId = context.SavedState };
        if (pendingChanges?.Remove(machine) == true) Runtime.RestoreChange();
        // AF7339 stores the array index; AF8D6A consumes it once to recover the ID.
        lifetimes.Add(new(machine.m_name, true, entry == null ? null :
            machine.m_states.TakeWhile(s => s.m_stateId != entry).Count()));
        Drain(false);
        var saved = MachineRuntime.Playback(Runtime.Current);
        if (saved != null && below == null && reuse?.Invoke(machine, saved) is { } existing)
        {
            Player = existing;
            Player.ActivationChanged = activation;
            Runtime.ResolveArm = Player.ResolveArm;
            Runtime.Nested = NestedRuntime;
            return;
        }
        var generator = BehaviorLinks.Generator(saved, links);
        var sibling = generator is hkbStateMachine target ? published?.Invoke(target) : null;
        bool shared = sibling != null && ReferenceEquals(generator, sibling.Saved);
        if (shared && saved is not (hkbStateMachine or hkbModifierGenerator
                { m_modifier: hkbRotateCharacterModifier, m_generator: hkbStateMachine }))
            throw new NotSupportedException($"Expected a direct or turn-wrapped shared machine {generator!.m_name}.");
        // Two parents can alias a third machine directly. Only the
        // first path owns the child, including dispatch and retirement.
        NestedMachine? borrowed = shared ? sibling : null;
        if (saved is hkbStateMachine common && sibling?.Player.DestinationMachine is { } owner &&
            ReferenceEquals(common, owner.Saved) && ReferenceEquals(MachineRuntime.Playback(sibling.Runtime.Current), common))
        {
            if (sibling.SharesDirectChild)
                throw new NotSupportedException("Expected two parents of a common direct machine.");
            commonOwner = sibling;
            sibling.commonBorrower = this;
            borrowed = owner;
        }
        if (below != null && (borrowed != null || generator is not hkbStateMachine))
            throw new NotSupportedException("Global entry requires a direct, unshared machine chain.");
        Player = borrowed != null ? new(borrowed, machine.m_maxSimultaneousTransitions, borrowed: true) { DefaultEvents = mode }
            : generator is hkbStateMachine nested
            ? new(create(nested, below?.State, below: below?.Child,
                reuse: below == null && !Referenced && ActiveGenerators.Unwrap(saved!) == nested ? reuse : null),
                machine.m_maxSimultaneousTransitions) { DefaultEvents = mode }
            : BlenderPlayer.IsTree(generator)
            ? new(tree(generator!, create, null, Runtime.Target(Runtime.Current)), machine.m_maxSimultaneousTransitions) { DefaultEvents = mode }
            : new(clip(Runtime.Current), machine.m_maxSimultaneousTransitions)
                { DefaultEvents = mode };
        Player.ActivationChanged = activation;
        Player.DestinationModifiers = activate(saved, Player);
        Runtime.ResolveArm = Player.ResolveArm;
        Runtime.Nested = NestedRuntime;
    }

    private void Drain(bool suppressed)
    {
        while (Runtime.TryDequeueEvent(out var item))
            if (!suppressed) Events.Queue.Enqueue(item);
    }

    public ChildDispatch Dispatch(int id)
    {
        pending = Runtime.Dispatch(id);
        // A second transition in the same dispatch can walk this chain
        // again before rebuild. Both descriptors still reach the live arm.
        if (pending != null && !(BehaviorLinks.Generator(MachineRuntime.Playback(Runtime.PlaybackState), links) is { } next &&
            (Player.DestinationTree is { } old && BlenderPlayer.TransfersMachine(old, next) ||
             Player.DestinationMachine?.Saved == next)))
            Runtime.Nested = null;
        Drain(false);
        return new(machine.m_name, pending?.m_toStateId, pending?.m_transition?.m_name) { LocalEventId = id };
    }

    internal Edge EnterGlobal(int target, ForcedEntry entry, Edge global)
    {
        if (pending != null || SharesDirectChild)
            throw new NotSupportedException("Global entry requires an idle, unshared ancestor.");
        pending = Runtime.EnterGlobal(target, entry.State, global);
        pendingBelow = entry.Child;
        Runtime.Nested = null;
        Drain(false);
        return pending;
    }

    public void Rebuild(MotionPlayer parent, MotionPlayer root)
    {
        Player.Seeked = parent.Seeked;
        if (pending != null) Apply(parent, root);
        Player.RebuildChildren(root);
        FinishRebuild();
    }

    // Resolve only the saved destination. A sibling may still need the old
    // control even if this machine is the first to leave it on this event.
    private bool Cutting => pending != null && Runtime.ActiveCount == 0 && !sharedClock.HasValue &&
        !SharesDirectChild && pendingBelow == null && Runtime.PlaybackState.m_stateId == pending.m_toStateId;

    internal hkbGenerator? MachineCut() => Cutting &&
        (pending!.m_flags & (short)TransitionFlags.FLAG_TO_NESTED_STATE_ID_IS_VALID) == 0
        ? MachineRuntime.Playback(Runtime.PlaybackState) : null;

    internal StateModifiers? ActivatePath(hkbGenerator saved) => activate(saved, Player);

    internal StateClip? DirectCut()
    {
        if (!Cutting || MachineRuntime.Playback(Runtime.PlaybackState) is not hkbClipGenerator) return null;
        var target = clip(Runtime.PlaybackState);
        return target.Inputs == null ? target : null;
    }

    internal void FinishRebuild()
    {
        Runtime.Nested = NestedRuntime;
        pending = null;
        pendingBelow = null;
        ReentryChange = false;
    }

    private void Apply(MotionPlayer parent, MotionPlayer root)
    {
        var pending = this.pending!;
        var fade = Runtime.StartedFade;
        if (sharedClock.HasValue)
            throw new NotSupportedException("Cannot interrupt a shared generator before its first update.");
        if (Runtime.StartedGenerator is { } effect)
        {
            if (SharesDirectChild) throw new NotSupportedException("Shared machine generator transition.");
            Player.BeginEffect(effect, tree, create);
            return;
        }
        if (Player.Borrowed && fade != null && !SharesDirectChild)
            throw new NotSupportedException("A shared machine wrapper may only cut to a distinct generator.");
        var state = Runtime.PlaybackState;
        if (state.m_stateId != pending.m_toStateId)
            throw new NotSupportedException($"Unsupported nested transition to {machine.m_name}/{pending.m_toStateId}.");
        var saved = MachineRuntime.Playback(state);
        var generator = BehaviorLinks.Generator(saved, links);
        int? entry = (pending.m_flags & (short)TransitionFlags.FLAG_TO_NESTED_STATE_ID_IS_VALID) != 0 ?
            pending.m_toNestedStateId : null;
        if (SharesDirectChild)
        {
            // Both parents have dispatched before AF10B0 visits the first
            // destination. The second occurrence consumes that same record.
            if (pendingBorrow is { } borrowed && borrowed.Saved == saved)
            {
                pendingBorrow = null;
                Player.Transition(borrowed, fade, pending.m_toStateId, null, borrowed: true);
                return;
            }
            if (commonBorrower is { pending: { } other } peer && saved is hkbStateMachine target &&
                parent.DestinationTree is { IndependentMachinePair: true, Machines: [var first, var second] } &&
                first == this && second == peer &&
                MachineRuntime.Playback(peer.Runtime.Current) == target && peer.Player.Borrowed &&
                Player.DestinationMachine == peer.Player.DestinationMachine && !Player.PendingChildren &&
                Player.ActiveTransitions == 0 && peer.Player.ActiveTransitions == 0 &&
                entry == null && (other.m_flags & (short)TransitionFlags.FLAG_TO_NESTED_STATE_ID_IS_VALID) == 0 &&
                CanShare(fade) && CanShare(peer.Runtime.StartedFade) &&
                fade?.EventMask(Player.DefaultEvents) == peer.Runtime.StartedFade?.EventMask(peer.Player.DefaultEvents) &&
                root.FindActive(target) == null)
            {
                var next = create(target, null);
                if (next.Player.ActiveLeaves.Any(root.IsActive))
                    throw new NotSupportedException($"Overlapping leaves on shared destination {target.m_name}.");
                Player.Transition(next, fade, pending.m_toStateId, null);
                peer.pendingBorrow = next;
                if (fade != null) Player.ShareOutgoingMachine(peer.Player);
                return;
            }
            if (!Player.Borrowed || saved is not hkbClipGenerator || !CanShare(fade) ||
                fade?.EventMask(Player.DefaultEvents).From == false)
                throw new NotSupportedException("Changing ownership of a common child machine is not verified.");
        }
        if (generator is hkbStateMachine nested)
        {
            if (entry == null && pendingBelow == null &&
                (Player.RewrapMachine(saved, fade, pending.m_toStateId, root, () => activate(saved, Player)) ||
                 Player.TakeMachine(nested, fade, pending.m_toStateId, () => activate(saved, Player), saved, root))) return;
            if (saved == nested && pendingBelow == null && state != Runtime.Current &&
                Player.RepeatMachine(nested, fade, pending.m_toStateId, entry)) return;
            if (saved == nested && pendingBelow == null && Player.ReenterMachine(nested, fade, entry, root, create) is { } clock)
            {
                sharedClock = clock;
                return;
            }
            var child = Player.EnterMachine(create, nested, entry, pendingBelow, fade, activate, root);
            if (child.Player.ActiveLeaves.Any(c => root.IsActive(c) && !Player.IsActive(c)))
                throw new NotSupportedException($"Shared descendant clip in {machine.m_name}.");
            Player.Transition(child, fade, pending.m_toStateId, activate(saved, Player));
        }
        else if (BlenderPlayer.IsTree(generator))
        {
            if (Player.RetainTree(saved!, generator!, fade, pending.m_toStateId, entry, activate)) return;
            var group = tree(generator!, create, entry, Runtime.Target(state), Player);
            MotionPlayer? carried = null;
            if (saved == generator && entry == null && parent.DestinationTree is
                { IndependentMachinePair: true, Machines: [var owner, var sibling] } && owner == this &&
                !sibling.PendingRebuild)
                carried = Player.ShareSelectorControl(group, sibling.Player, fade);
            if (group.ActiveClips.Any(c => c != carried?.Destination && root.IsActive(c) && !Player.OwnsArm(c)))
                throw new NotSupportedException($"Shared tree leaves in {machine.m_name}.");
            Player.Transition(group, fade, pending.m_toStateId, activate(saved, Player), carried);
        }
        else
        {
            var (target, inputs, rates) = clip(state);
            if (Player.Destination == target)
            {
                sharedClock = Player.ReenterClip(fade, saved is hkbModifierGenerator, inputs);
                return;
            }
            if (root.IsActive(target) && !Player.ReturningClip(target) &&
                !(saved is hkbClipGenerator && inputs == null && Player.CanTakeControl(target, fade)))
                throw new NotSupportedException($"Shared child clip in {machine.m_name}.");
            Player.Transition(target, fade, activate(saved, Player), pending.m_toStateId, inputs: inputs, rates: rates);
        }

        bool CanShare(Fade? effect) => effect == null ||
            effect is { Timing: Timing.Independent, StartFraction: 0 } && effect.EventMask(Player.DefaultEvents).To;
    }

    public IReadOnlyList<Crossing> Advance(float dt, float frameTime, bool suppressed, bool retiringBranch, List<ClipUpdate>? clips,
        Action<Crossing>? cue, bool deferRetirement, (MotionClip Clip, bool Muted)? overlaySuppressed = null,
        MotionPlayer.RetainedPath? retained = null)
    {
        // When both levels retire together the old active list determines
        // the order, including the child's destination before its source.
        Player.CueRaised = cue;
        float[] steps = new float[Runtime.ActiveCount];
        void UpdateMachine()
        {
            // AF7CE0 starts the waiting edge during the machine update.
            // The old leaf already advanced. Leave activation to the
            // common rebuild before the second queue pass.
            if (Runtime.Update(dt, steps, reenter, forcedState) is { } started)
            {
                if (SharesDirectChild)
                    throw new NotSupportedException("An update-time edge cannot change common child ownership.");
                if (deferRetirement || retiringBranch || Player.Destination == null || !reenter && steps.Length != 0 ||
                    Player.DestinationModifiers != null || MachineRuntime.Playback(Runtime.PlaybackState) is not hkbClipGenerator)
                    throw new NotSupportedException("An update-time child transition requires two direct clips.");
                pending = started;
                ReentryChange = reenter;
            }
            updates.Add(new(machine.m_name, dt, steps) { EntryIndex = !reenter || forcedState == null ? null :
                machine.m_states.TakeWhile(s => s.m_stateId != forcedState).Count() });
            if (reenter) forcedState = null;
            reenter = false;
            Drain(suppressed);
        }
        // A shared group already ran in the parent's ordered active list.
        // Generation reads that record later, after all machines update.
        IReadOnlyList<Crossing> crossings = [];
        if (Player.SharedGroup != null) UpdateMachine();
        else crossings = Player.Step(dt, true, steps, clips, sharedClock, suppressAll: suppressed,
            retiringBranch: retiringBranch, frameTime: frameTime, deferRetirement: deferRetirement,
            overlaySuppressed: overlaySuppressed, updateMachine: UpdateMachine, retained: retained).Crossings;
        sharedClock = null;
        Runtime.Nested = NestedRuntime;
        return crossings;
    }

    // Reset calls AF2950 directly. There is no B2A240 output copy
    // between this exit and the new activation of the same record.
    internal NestedMachine Reset(Factory create, int? entry)
    {
        entry ??= forcedState;
        Runtime.Deactivate(Events.Queue);
        lifetimes.Add(new(machine.m_name, false, null));
        var replacement = create(machine, entry);
        if (Runtime.PendingChange) replacement.Runtime.RestoreChange();
        return replacement;
    }

    public void Deactivate()
    {
        if (forcedState.HasValue)
            throw new NotSupportedException("Retiring a continuing machine with an unconsumed entry.");
        Player.DeactivateAll();
        Runtime.Deactivate(Events.Queue);
        context.RetireState(machine, Runtime.Current.m_stateId);
        if (Runtime.PendingChange) pendingChanges?.Add(machine);
        Runtime.Publish(ModifierPass.Deactivate);
        lifetimes.Add(new(machine.m_name, false, null));
    }
}
