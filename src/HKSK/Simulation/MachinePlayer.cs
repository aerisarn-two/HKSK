using HKSK.Cache;
using HKFBX.Model;
using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

/// <summary>Havok graph activation retains initial notifications. Skyrim's
/// BShkbAnimationGraph activation clears them before the first update.</summary>
public enum GraphActivation { Havok, Skyrim }

/// <summary>One FIFO delivery, including ignored and repeated events.</summary>
public readonly record struct DispatchResult(int EventId, int? TargetState, string? Effect)
{
    public string? Payload { get; init; }
    public GlobalDispatch? Global { get; init; }
    public bool? GlobalCondition { get; init; }
    public GlobalAttempt[]? GlobalAttempts { get; init; }
    public ChildDispatch? Child { get; init; }
    public bool SkippedRoot { get; init; }
}
public readonly record struct GlobalDispatch(string Owner, string Ancestor, int TargetState, string? Effect);
public readonly record struct GlobalAttempt(string Owner, bool? Condition, int? EntryState, GlobalDispatch? Transition);
public readonly record struct ChildDispatch(string Machine, int? TargetState, string? Effect)
{
    public int LocalEventId { get; init; }
    // Keep the single-child value type allocation-free. Only deeper
    // deliveries need indirection to represent the recursive trace.
    private sealed record Link(ChildDispatch Delivery);
    private readonly Link? next, sibling;
    public ChildDispatch? Child { get => next?.Delivery; init => next = value is { } child ? new(child) : null; }
    public ChildDispatch? Sibling { get => sibling?.Delivery; init => sibling = value is { } other ? new(other) : null; }
    internal bool Transitioned => TargetState.HasValue || Child?.Transitioned == true || Sibling?.Transitioned == true;
}
public readonly record struct ClipUpdate(string Clip, float Delta);
public readonly record struct ClipSeek(string Clip, float SyncSeconds);
public readonly record struct ClipEcho(string Clip, float Seconds);
public readonly record struct MachineWrite(string Machine, ModifierPass Pass, string Member, string Variable, int Value);

/// <summary>Movement entries are collected after the first pass, before advancing the clocks.</summary>
public sealed record MachineFrame(PoseFrame Pose, PlayingClip[] Entries, DispatchResult[] Before,
    int? InitiatedOnUpdate, DispatchResult[] After, int[] Queued, int PeakDepth)
{
    public GraphEvent[] PendingEvents { get; init; } = [];
    /// <summary>Nonempty post-update batches on the synchronous wrapper path.</summary>
    public DispatchResult[][] WrapperPasses { get; init; } = [];
    /// <summary>BCCF7A filters the aggregate notification FIFO again before
    /// project name lookup. This does not undo any machine delivery.</summary>
    public GraphEvent[] WrapperExports { get; init; } = [];
    public GraphEvent[] DiscardedEvents { get; init; } = [];
    /// <summary>Actual update order, including children retired before the final snapshot.</summary>
    public ClipUpdate[] ClipUpdates { get; init; } = [];
    public ClipSeek[] Seeks { get; init; } = [];
    public ClipEcho[] GeneratorEchoes { get; init; } = [];
    public TimerUpdate[] Timers { get; init; } = [];
    public ModifierWrite[] Writes { get; init; } = [];
    public MachineWrite[] MachineWrites { get; init; } = [];
    public ModifierEvent[] ModifierEvents { get; init; } = [];
    public ModifierSignal[] Signals { get; init; } = [];
    public ModifierEdge[] Edges { get; init; } = [];
    public SpeedWrite[] SpeedWrites { get; init; } = [];
    public DampingWrite[] DampingWrites { get; init; } = [];
    public VectorDampingWrite[] VectorDampingWrites { get; init; } = [];
    public TwistSample[] Twists { get; init; } = [];
    public TurnSample[] Turns { get; init; } = [];
    public LookSample[] Looks { get; init; } = [];
    public LimbSample[] Limbs { get; init; } = [];
    public FootSample[] Feet { get; init; } = [];
    public FootControlSample[] FootWriters { get; init; } = [];
    public FootControlTrack? FinalFootTrack { get; init; }
    public RagdollControls[] Drives { get; init; } = [];
    public RagdollControls? FinalDrives { get; init; }
    public GetUpSample[] GetUps { get; init; } = [];
    public ContactUpdate[] Contacts { get; init; } = [];
    public InterpolationWrite[] InterpolationWrites { get; init; } = [];
    public TimeStepWrite[] TimeStepWrites { get; init; } = [];
    public RangeUpdate[] RangeUpdates { get; init; } = [];
    public int DampingWritesBeforeGenerate { get; init; }
    public int VectorDampingWritesBeforeGenerate { get; init; }
    public ModifierEnable[] Enables { get; init; } = [];
    public ExpressionUpdate[] Expressions { get; init; } = [];
    public NestedUpdate[] NestedUpdates { get; init; } = [];
    public NestedLifetime[] NestedLifetimes { get; init; } = [];
    /// <summary>Effect deltas, oldest first, before retirement.</summary>
    public float[] EffectSteps { get; init; } = [];
    public string[] Activated { get; init; } = [];
    public string[] Deactivated { get; init; } = [];
    /// <summary>Only a direct destination has one elapsed clip clock.</summary>
    public float? DestinationElapsed { get; init; }
    public PoseEcho[] DestinationEchoes { get; init; } = [];
}

/// <summary>
/// Machine with direct clips, blender trees or a chain of child machines. AE 58510 consumes two snapshots of
/// the same FIFO, one on each side of the child-first graph update. Supply
/// BehaviorLinks for state-owned references to other machine roots.
/// </summary>
public sealed class MachinePlayer
{
    private readonly Dictionary<int, hkbStateMachineStateInfo> states;
    private readonly Func<hkbClipGenerator, MotionClip> resolve;
    private readonly Func<hkbClipGenerator, MotionClip> resolveLeaf;
    private readonly Func<hkbClipGenerator, OffsetBinding>? offsetBinding;
    private readonly Skeleton? characterRig;
    private readonly SequenceService? sequences;
    public SynchronizedService? Synchronized { get; }
    public IEnumerable<SynchronizedClipPlayer> Participants => player.Participants;
    private readonly Variables variables;
    private readonly RagdollInput? ragdoll;
    public IEnumerable<MatchState> Matches => player.Matches;
    public IEnumerable<CyclicState> CyclicTransitions => player.CyclicTransitions;
    public IEnumerable<SequenceState> Sequences => player.Sequences;
    private readonly Dictionary<hkbClipGenerator, MotionClip> clips = new(ReferenceEqualityComparer.Instance);
    private readonly ClipRates? inPlaceRates;
    private readonly Dictionary<BSSynchronizedClipGenerator, SynchronizedProgress>? inPlaceProgress;
    private readonly HashSet<MotionClip> live = [];
    private readonly HashSet<MotionClip> updating = [];
    private readonly HashSet<hkbStateMachine>? pendingChanges;
    public MachineDescriptors Descriptors { get; }
    private readonly Queue<GraphEvent> queue = [];
    private readonly BehaviorLinks? links;
    private readonly GraphEvents events;
    private readonly MotionPlayer player;
    private readonly List<string> activated = [], deactivated = [];
    private readonly List<ClipEcho> generatorEchoes = [];
    private readonly List<ClipSeek> seeks = [];
    private readonly List<TimerUpdate> timers = [];
    private readonly List<ModifierWrite> writes = [];
    private readonly List<ModifierEvent> modifierEvents = [];
    private readonly List<ModifierEnable> enables = [];
    private readonly ModifierContext modifierContext;
    private readonly List<ExpressionUpdate> expressions = [];
    private readonly List<NestedLifetime> lifetimes = [];
    private readonly List<NestedUpdate> nestedUpdates = [];
    private readonly TransitionEvents defaultEvents;
    private readonly hkbStateMachine root;
    private sealed record GlobalEntry(MachineDescriptors.Descriptor Owner, hkbStateMachineTransitionInfo Edge)
    {
        private Expression? guard;

        // ACFFA1 checks the saved pointer even with FLAG_DISABLE_CONDITION.
        // Compile lazily: unreachable branches can contain unsupported guards.
        public bool? Test(Variables words) => Edge.m_condition == null ? null :
            MachineRuntime.EvaluateGuard(guard ??= MachineRuntime.CompileGuard(Edge), words);
    }
    private readonly Dictionary<int, List<GlobalEntry>> globalEntries = [];
    private readonly Dictionary<hkbStateMachine, int> deferredEntries = new(ReferenceEqualityComparer.Instance);
    public NestedState? Nested => player.NestedState;
    public IReadOnlyList<ModifierWrite> InitialWrites { get; }
    public IReadOnlyList<ExpressionUpdate> InitialExpressions { get; }
    public IReadOnlyList<MachineWrite> InitialMachineWrites { get; }
    public IReadOnlyList<ModifierEnable> InitialEnables { get; }
    public IReadOnlyList<ModifierSignal> InitialSignals { get; }
    public IReadOnlyList<SpeedWrite> InitialSpeedWrites { get; }
    public IReadOnlyList<DampingWrite> InitialDampingWrites { get; }
    public IReadOnlyList<VectorDampingWrite> InitialVectorDampingWrites { get; }
    public IReadOnlyList<InterpolationWrite> InitialInterpolationWrites { get; }
    public IReadOnlyList<TimeStepWrite> InitialTimeStepWrites { get; }
    private int peak;
    private GraphClock? sharedClock;
    public MachineRuntime Runtime { get; }
    public string InitialGenerator { get; }
    internal int BoneCount => player.Rig.Count;
    internal Variables GraphWords => variables;
    public PoseFrame Snapshot() => player.Snapshot().Publish(player.Rig);

    private static bool WrapperClip(hkbGenerator? node)
    {
        if (node is hkbModifierGenerator { m_variableBindingSet: null,
            m_modifier: hkbFootIkControlsModifier { m_enable: true } or
                hkbRigidBodyRagdollControlsModifier { m_enable: true, m_variableBindingSet: null, m_bones: null } or
                hkbPoweredRagdollControlsModifier { m_enable: true, m_variableBindingSet: null } } writer)
            node = writer.m_generator;
        return node is hkbClipGenerator { m_variableBindingSet: null };
    }

    /// <summary>BE03D0 input for a single unbound clip, optionally under a foot, rigid or powered writer.</summary>
    public ClipHorizon DirectHorizon => player.ActiveTransitions == 0 &&
        WrapperClip(MachineRuntime.Playback(Runtime.Current)) &&
        player.DestinationClock is { } clock ? clock.Horizon() :
        throw new NotSupportedException("Expected one direct unbound clip.");

    /// <summary>Use Skyrim's modifier clone semantics by default. Set <c>cloneModifiers</c>
    /// to false only to replay an in-place graph without clone maps. Supply the
    /// project's speed block for speed samplers, or an empty block for pass-through.</summary>
    public MachinePlayer(hkbStateMachine machine, Variables variables,
        Func<hkbClipGenerator, MotionClip> resolve, Func<string, int> eventIndex,
        TransitionEvents defaultEvents = TransitionEvents.Default, Func<hkbClipGenerator, MotionClip>? resolveLeaf = null,
        Properties? properties = null, bool cloneModifiers = true, SpeedProjectBlock? speeds = null,
        RagdollInput? ragdoll = null, int? ragdollBoneCount = null, IReadOnlyList<int>? ragdollBodyMap = null,
        Func<FootRay, FootRayHit?>? castFootRay = null, FootAxes? footAxes = null, FootProbeScratch? footScratch = null,
        BehaviorLinks? links = null, System.Numerics.Vector3? modelUp = null,
        GraphActivation activation = GraphActivation.Havok,
        Func<hkbFootIkControlsModifier, System.Numerics.Vector4>? footCloneScratch = null,
        LimbScene? limbScene = null, Func<hkbClipGenerator, OffsetBinding>? offsetBinding = null,
        Skeleton? characterRig = null, SequenceService? sequences = null,
        Func<hkbEventsFromRangeModifier, RangeInputs>? rangeCloneScratch = null,
        SynchronizedService? synchronized = null)
    {
        this.links = links;
        events = new(queue, links?.Of(machine));
        if (links != null && (links.Words != variables || events.Scope!.Words != variables))
            throw new ArgumentException("Use the root machine and word table of the linked replay.");
        this.resolve = resolve;
        root = machine;
        this.resolveLeaf = resolveLeaf ?? resolve;
        this.offsetBinding = offsetBinding;
        this.characterRig = characterRig;
        this.sequences = sequences;
        Synchronized = synchronized;
        this.variables = variables;
        // AF1C20 clears the change byte in a new clone.
        if (!cloneModifiers)
        {
            pendingChanges = new(ReferenceEqualityComparer.Instance);
            inPlaceRates = new();
            if (synchronized != null) inPlaceProgress = new(ReferenceEqualityComparer.Instance);
        }
        this.ragdoll = ragdoll;
        if (ragdollBoneCount.HasValue && ragdoll != null && ragdollBoneCount != ragdoll.Mapper.TargetCount)
            throw new ArgumentException("Control track capacity and ragdoll skeleton disagree.");
        modifierContext = new(properties ?? Properties.Empty, cloneModifiers, speeds,
            ragdoll?.Mapper.TargetCount ?? ragdollBoneCount ?? ragdollBodyMap?.Count, ragdoll, ragdollBodyMap)
            { CastFootRay = castFootRay, FootAxes = footAxes, FootScratch = footScratch, FootCloneScratch = footCloneScratch,
                ModelUp = modelUp ?? ragdoll?.Up ?? System.Numerics.Vector3.UnitZ, LimbScene = limbScene,
                RangeCloneScratch = rangeCloneScratch };
        this.defaultEvents = defaultEvents;
        states = machine.m_states.ToDictionary(s => s.m_stateId);
        Descriptors = new(machine, links);
        RegisterGlobals();
        Runtime = new(machine, variables, graphClocks: true, allowNested: true, writes: modifierContext.MachineWrites,
            links: links, onEntry: modifierContext.EnterState, descriptors: Descriptors)
            { InactiveNestedId = modifierContext.SavedState };
        EnqueueNotifications();
        var first = MachineRuntime.Playback(Runtime.Current) ?? throw new NotSupportedException("Missing initial generator.");
        InitialGenerator = first.m_name;
        var generator = BehaviorLinks.Generator(first, links);
        player = generator is hkbStateMachine nested ?
            new(CreateNested(nested, null), machine.m_maxSimultaneousTransitions) { DefaultEvents = defaultEvents } :
            BlenderPlayer.IsTree(generator) ?
            new(Tree(generator!, CreateNested, null, Runtime.Target(Runtime.Current)), machine.m_maxSimultaneousTransitions) { DefaultEvents = defaultEvents } :
            new(Clip(Runtime.Current), machine.m_maxSimultaneousTransitions)
                { DefaultEvents = defaultEvents };
        foreach (var clip in player.ActiveLeaves) Enter(clip);
        player.ActivationChanged = Activation;
        player.Seeked = (clip, seconds) => seeks.Add(new(clip.Name, seconds));
        player.CueRaised = cue =>
        {
            int id = links?.EventId(cue.Event) ?? eventIndex(cue.Event);
            if (id < 0) throw new InvalidDataException($"Missing clip event: {cue.Event}");
            queue.Enqueue(new(id, cue.Payload) { PayloadSource = cue.PayloadSource });
        };
        player.DestinationModifiers = Activate(first);
        InitialWrites = writes.ToArray();
        InitialExpressions = expressions.ToArray();
        InitialMachineWrites = modifierContext.MachineWrites.ToArray();
        InitialEnables = enables.ToArray();
        InitialSignals = modifierContext.Signals.ToArray();
        InitialSpeedWrites = modifierContext.SpeedWrites.ToArray();
        InitialDampingWrites = modifierContext.DampingWrites.ToArray();
        InitialVectorDampingWrites = modifierContext.VectorDampingWrites.ToArray();
        InitialInterpolationWrites = modifierContext.InterpolationWrites.ToArray();
        InitialTimeStepWrites = modifierContext.TimeStepWrites.ToArray();
        Runtime.ResolveArm = player.ResolveArm;
        Runtime.Nested = player.NestedRuntime(Runtime.Target(Runtime.PlaybackState));
        // BCED53 -> ACBB50 activates the entire hierarchy, then BCED71
        // resets the queue indices and count. Later child entries survive.
        if (activation == GraphActivation.Skyrim) queue.Clear();
        else if (activation != GraphActivation.Havok) throw new ArgumentOutOfRangeException(nameof(activation));
    }

    // ACE720 retains the first parent descriptor. AD09B6 keeps the first
    // priority tie per event in each machine.
    private void RegisterGlobals()
    {
        foreach (var owner in Descriptors.Ordered.Skip(1))
        {
            var child = owner.Machine;
            foreach (var candidates in (child.m_wildcardTransitions?.m_transitions ?? [])
                .Where(e => e.m_eventId >= 0 && (e.m_flags & (short)TransitionFlags.FLAG_IS_GLOBAL_WILDCARD) != 0)
                .GroupBy(e => e.m_eventId))
            {
                var scope = links?.Of(child);
                if (scope != null && candidates.Key >= scope.Global.Length)
                    throw new InvalidDataException($"Invalid global event {candidates.Key} on {child.m_name}.");
                int id = scope?.Global[candidates.Key] ?? candidates.Key;
                if (!globalEntries.TryGetValue(id, out var routes)) globalEntries.Add(id, routes = []);
                routes.Add(new(owner, candidates.MaxBy(e => e.m_priority)!));
            }
        }
    }

    // Sibling trees reconcile shared controls before notifying the graph.
    // Reject a second owner outside that effect stack.
    private void Enter(MotionClip clip)
    {
        if (updating.Contains(clip) || !live.Add(clip))
            throw new NotSupportedException($"Shared active clip in a live graph: {clip.Name}.");
    }

    private void Activation(MotionClip clip, bool entering)
    {
        if (entering) Enter(clip);
        else live.Remove(clip);
        (entering ? activated : deactivated).Add(clip.Name);
    }

    private void Resetting(MotionClip clip)
    {
        // The old record has already updated. Only an explicit reset edge
        // permits reactivation during this pass, not an ordinary handoff.
        updating.Remove(clip);
        Activation(clip, false);
    }

    private NestedMachine CreateNested(hkbStateMachine machine, int? entry, NestedMachine.Published? published = null,
        NestedMachine.ForcedEntry? below = null, NestedMachine.Lookup? reuse = null)
    {
        // AD022D writes the dormant machine itself. A later cut can remove
        // its layer before AF8D6A consumes it. AF7339 may overwrite it.
        if (deferredEntries.Remove(machine, out int saved)) entry ??= saved;
        return new(machine, entry, variables, Clip, Tree, defaultEvents, queue, lifetimes, nestedUpdates, Activation, Activate,
            [root], pendingChanges, links, modifierContext, Descriptors, published, below, reuse);
    }

    /// <summary>Published leaf clocks in native active-record order, newest destination first.</summary>
    public IEnumerable<(string Clip, float Local)> ActiveClocks => player.ActiveControls.Select(c => (c.Clip, c.Clock.Local));

    /// <summary>Generator edges inside each active top-level tree, destination
    /// first. Record indices are local to the tree, including its root.</summary>
    public IEnumerable<BlenderParents[]> ActiveTreeParents => player.ActiveTreeParents;

    /// <summary>BE03D0 scans the live generators, including fading sources and
    /// silent triggers. Read their last copied rates before the next update.</summary>
    public IEnumerable<(string Clip, ClipHorizon Horizon)> ActiveHorizons =>
        player.ActiveControls.Select(c => (c.Clip, c.Clock.Horizon(c.Rate)));

    public float Deadline() => ClipHorizon.Earliest(ActiveHorizons.Select(c => c.Horizon));

    internal (BoneTransform World, BoneTransform Extracted) WrapperRoot(BoneTransform character) =>
        player.WrapperRoot(character);

    /// <summary>One snapshot per live control. Pose echoes are not additional playing clips.</summary>
    public IEnumerable<ControlSample> ActiveControls => player.ActiveControls.Select(c =>
        new ControlSample(c.Clip, c.Clock.Local, c.Clock.Elapsed, c.Clock.Echoes.ToArray())
            { Finished = c.Clock.Finished, Returning = c.Clock.Returning, WrapParity = c.Clock.WrapParity });

    /// <summary>Inspect the currently published entries outside the two event passes.</summary>
    public PlayingClip[] Collect(float offset) => player.Collect(c => c.Cache, offset);

    /// <summary>Visit a machine subtree with the weights supplied by its parent.</summary>
    public PlayingClip[] Collect(float offset, float poseWeight, float motionWeight)
    {
        if (!float.IsFinite(poseWeight)) throw new ArgumentOutOfRangeException(nameof(poseWeight));
        if (!float.IsFinite(motionWeight)) throw new ArgumentOutOfRangeException(nameof(motionWeight));
        return player.Collect(c => c.Cache, offset, poseWeight, motionWeight);
    }

    private StateModifiers? Activate(hkbGenerator? node) => Activate(node, player);

    private StateModifiers? Activate(hkbGenerator? node, MotionPlayer owner)
    {
        if (node is not hkbModifierGenerator wrapper) return null;
        if (owner.FindWrapper(wrapper) is { } existing) return existing;
        if (owner.ShareAssignments(wrapper, links?.Of(wrapper).Words ?? variables) is { } shared)
        {
            shared.Run(ModifierPass.Activate);
            return shared;
        }
        var group = CreateModifiers(wrapper, owner.Rig);
        // The initial child can activate before the parent's player exists.
        if (owner.SharesModifiers(group) || (owner != player && player?.SharesModifiers(group) == true))
            throw new NotSupportedException($"Shared active modifiers on {wrapper.m_name}.");
        group.Run(ModifierPass.Activate);
        return group;
    }

    private StateModifiers CreateModifiers(hkbModifierGenerator wrapper, Skeleton rig)
    {
        var chain = new Stack<hkbModifierGenerator>();
        ActiveGenerators.Unwrap(wrapper, chain);
        StateModifiers? group = null;
        var scope = links?.Of(wrapper);
        do
            group = new(chain.Pop(), scope?.Words ?? variables, new(queue, scope), timers, writes, expressions,
                enables, modifierContext, rig, group);
        while (chain.Count != 0);
        return group;
    }

    private StateClip Clip(hkbStateMachineStateInfo state)
    {
        if (ActiveGenerators.Unwrap(MachineRuntime.Playback(state)) is not hkbClipGenerator clip)
            throw new NotSupportedException($"Expected a clip in state {state.m_name}.");
        BlenderBindings? inputs = clip.m_mode == 2 || clip.m_variableBindingSet?.m_bindings.Count > 0 ?
            new(clip, links?.Of(clip).Words ?? variables) : null;
        return new(Resolve(clip, inputs == null ? resolve : resolveLeaf), inputs, inPlaceRates);
    }

    private BlenderPlayer Tree(hkbGenerator group, NestedMachine.Factory create, int? entry, hkbStateMachine? target,
        MotionPlayer? owner = null, GeneratorEffect? effect = null)
    {
        // AF10B0 visits the retained first arm before the second clip.
        // Commit simultaneous child transitions in that same order.
        if (owner is { PendingChildren: true, ActiveTransitions: 0, DestinationTree: { } old } &&
            BlenderPlayer.TransfersMachine(old, group))
            owner.RebuildChildren(player);
        if (effect != null) effect.Echoed = generatorEchoes.Add;
        return BlenderPlayer.FromState(group, links?.Of(group).Words ?? variables, c => Resolve(c,
            effect?.Destination == c && c.m_variableBindingSet?.m_bindings.Count is not > 0 ? resolve : resolveLeaf), ragdoll, create, entry,
            (wrapper, rig) =>
            {
                // The tree visits nested wrappers individually, child first.
                var scope = links?.Of(wrapper);
                var modifiers = new StateModifiers(wrapper, scope?.Words ?? variables, new(queue, scope),
                    timers, writes, expressions, enables, modifierContext, rig);
                if (player?.SharesModifiers(modifiers) == true)
                    throw new NotSupportedException($"Shared active modifiers on {wrapper.m_name}.");
                return modifiers;
            }, owner, modifierContext.Cloned ? modifierContext.Properties : null, links, offsetBinding,
            characterRig ?? player?.Rig, sequences, inPlaceRates, Synchronized, queue, inPlaceProgress, target, effect, Resetting);
    }

    private MotionClip Resolve(hkbClipGenerator clip, Func<hkbClipGenerator, MotionClip> read)
    {
        if (clips.TryGetValue(clip, out var cached)) return cached;
        var resolved = read(clip);
        if (clips.ContainsValue(resolved))
            throw new NotSupportedException("Distinct generators need distinct clip instances.");
        clips.Add(clip, resolved);
        return resolved;
    }

    private void EnqueueNotifications()
    {
        while (Runtime.TryDequeueEvent(out var item)) queue.Enqueue(item);
    }

    private void Apply(hkbStateMachineTransitionInfo? edge, NestedMachine.ForcedEntry? below = null)
    {
        EnqueueNotifications();
        if (edge == null) return;
        var fade = Runtime.StartedFade;
        if (sharedClock.HasValue)
            throw new NotSupportedException("Cannot interrupt a shared generator before its first update.");
        if (Runtime.StartedGenerator is { } effect)
        {
            player.BeginEffect(effect, Tree, CreateNested);
            peak = Math.Max(peak, Runtime.ActiveCount);
            return;
        }
        var state = states[edge.m_toStateId];
        var saved = MachineRuntime.Playback(state);
        var generator = BehaviorLinks.Generator(saved, links);
        if (generator is hkbStateMachine nested)
        {
            int? entry = (edge.m_flags & (short)TransitionFlags.FLAG_TO_NESTED_STATE_ID_IS_VALID) != 0 ?
                edge.m_toNestedStateId : null;
            bool direct = saved == nested && below == null;
            if (entry == null && below == null &&
                (player.RewrapMachine(saved, fade, edge.m_toStateId, player, () => Activate(saved)) ||
                 player.TakeMachine(nested, fade, edge.m_toStateId, () => Activate(saved), saved, player)))
            {
                peak = Math.Max(peak, Runtime.ActiveCount);
                return;
            }
            if (direct && player.ReenterMachine(nested, fade, entry, player, CreateNested) is { } clock)
                sharedClock = clock;
            else if (!direct || state == Runtime.Current || !player.RepeatMachine(nested, fade, edge.m_toStateId, entry))
                player.Transition(player.EnterMachine(CreateNested, nested, entry, below, fade, Activate, player),
                    fade, edge.m_toStateId, Activate(saved));
            peak = Math.Max(peak, Runtime.ActiveCount);
            return;
        }
        if (generator is { } group && BlenderPlayer.IsTree(group))
        {
            int? entry = (edge.m_flags & (short)TransitionFlags.FLAG_TO_NESTED_STATE_ID_IS_VALID) != 0 ?
                edge.m_toNestedStateId : null;
            if (!player.RetainTree(saved!, group, fade, edge.m_toStateId, entry, Activate))
                player.Transition(Tree(group, CreateNested, entry, Runtime.Target(state), player), fade, edge.m_toStateId, Activate(saved));
            peak = Math.Max(peak, Runtime.ActiveCount);
            return;
        }
        var (target, inputs, rates) = Clip(state);
        if (player.Destination == target)
            sharedClock = player.ReenterClip(fade, saved is hkbModifierGenerator, inputs);
        else
        {
            if (player.IsActive(target) && !player.ReturningClip(target) &&
                !(saved is hkbClipGenerator && inputs == null && player.CanTakeControl(target, fade)))
                throw new NotSupportedException("Cannot reuse a generator in a live transition chain.");
            // AF133C publishes new outputs before B2A240 clears retiring branches.
            player.Transition(target, fade, Activate(saved), edge.m_toStateId, inputs: inputs, rates: rates);
        }
        peak = Math.Max(peak, Runtime.ActiveCount);
    }

    private GlobalAttempt[] DispatchSiblings(List<GlobalEntry> routes)
    {
        bool DirectOwner(GlobalEntry route)
        {
            var saved = MachineRuntime.Playback(states[route.Owner.ParentState]);
            if (saved is hkbModifierGenerator { m_modifier: BSIsActiveModifier { m_enable: true } latch } wrapper &&
                latch.m_variableBindingSet?.m_bindings.Any(b => b.m_memberPath == "enable") != true)
                saved = wrapper.m_generator;
            return ReferenceEquals(saved, route.Owner.Machine);
        }
        if (routes.Count != 2 || Runtime.ActiveCount != 0 || player.PendingChildren ||
            player.HasMachines && player.DestinationTree != null ||
            routes.Any(r => r.Owner.Parent?.Machine != root ||
                (r.Edge.m_flags & (short)TransitionFlags.FLAG_TO_NESTED_STATE_ID_IS_VALID) != 0 ||
                !DirectOwner(r)))
            throw new NotSupportedException("Competing globals require two dormant direct siblings of an idle root.");
        var attempts = new GlobalAttempt[routes.Count];
        var layers = new List<(GlobalEntry Route, Fade? Fade)>();
        for (int i = 0; i < routes.Count; i++)
        {
            var route = routes[i];
            var owner = route.Owner.Machine;
            var words = links?.Of(owner).Words ?? variables;
            bool? condition = route.Test(words);
            if (condition == false)
            {
                attempts[i] = new(owner.m_name, false, null, null);
                continue;
            }
            int entry = route.Edge.m_toStateId;
            deferredEntries[owner] = entry;
            var started = Runtime.EnterGlobal(route.Owner.ParentState, entry, route.Edge);
            if (Runtime.StartedGenerator != null)
                throw new NotSupportedException("Competing global generator transitions.");
            // The outgoing machine belongs to the previous state. A second
            // transition must not cascade through it after a first cut.
            Runtime.Nested = null;
            var fade = Runtime.StartedFade;
            if (fade == null) layers.Clear();
            else if (fade.StartFraction != 0 || fade.Live is { UsesClock: true } ||
                started.m_transition?.m_variableBindingSet?.m_bindings.Any(b => b.m_memberPath != "duration") == true ||
                layers.Count(l => l.Fade != null) >= root.m_maxSimultaneousTransitions)
                throw new NotSupportedException("Expected duration-only competing effects within the root stack capacity.");
            layers.Add((route, fade));
            attempts[i] = new(owner.m_name, condition, entry,
                new(owner.m_name, root.m_name, started.m_toStateId, started.m_transition?.m_name));
        }
        EnqueueNotifications();
        if (layers.Count == 0) return attempts;
        var children = new NestedMachine[layers.Count];
        var modifiers = new StateModifiers?[layers.Count];
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            children[i] = CreateNested(layers[i].Route.Owner.Machine, null);
            modifiers[i] = Activate(MachineRuntime.Playback(states[layers[i].Route.Owner.ParentState]));
        }
        for (int i = 0; i < layers.Count; i++)
            player.Transition(children[i], layers[i].Fade, layers[i].Route.Owner.ParentState, modifiers[i], deferRebuild: true);
        player.FinishNestedBatch(layers.Count);
        peak = Math.Max(peak, Runtime.ActiveCount);
        return attempts;
    }

    // AF0470 retains the first occurrence of each (ID, payload pointer)
    // in this pass only. Null is a key distinct from an empty string object.
    private static void FilterWrapperBatch(Queue<GraphEvent> queue)
    {
        if (queue.Count < 2) return;
        Dictionary<int, HashSet<object?>> seen = [];
        for (int i = queue.Count; i > 0; i--)
        {
            var item = queue.Dequeue();
            if (!seen.TryGetValue(item.EventId, out var sources))
                seen.Add(item.EventId, sources = new(ReferenceEqualityComparer.Instance));
            if (sources.Add(item.PayloadSource)) queue.Enqueue(item);
        }
    }

    // ACC300 delivers one event directly to the same active records as
    // a FIFO entry, without consuming or filtering the pending queue.
    private DispatchResult[] DispatchBatch(GraphEvent? immediate = null)
    {
        var batch = new DispatchResult[immediate.HasValue ? 1 : queue.Count];
        for (int i = 0; i < batch.Length; i++)
        {
            var (id, payload) = immediate ?? queue.Dequeue();
            int local = events.Local(id);
            bool rebuild = player.DispatchModifiers(id, local, modifierEvents, out var received);
            var edge = local < 0 ? null : Runtime.Dispatch(local);
            GlobalDispatch? global = null;
            bool? globalCondition = null;
            GlobalAttempt[]? attempts = null;
            NestedMachine.ForcedEntry? below = null;
            // ACFE04: a transition taken by a live record consumes the event
            // before the graph considers inactive owners.
            if (edge == null && received?.Transitioned != true && globalEntries.TryGetValue(id, out var routes))
            {
                GlobalEntry? selected = null;
                foreach (var route in routes)
                {
                    if (player.FindActive(route.Owner.Machine) != null) continue;
                    if (selected != null)
                    {
                        attempts = DispatchSiblings(routes);
                        global = attempts.LastOrDefault(a => a.Transition != null).Transition;
                        selected = null;
                        break;
                    }
                    selected = route;
                }
                if (selected != null)
                    globalCondition = selected.Test(links?.Of(selected.Owner.Machine).Words ?? variables);
                if (selected != null && globalCondition != false)
                {
                    // AD022D seeds the owner, AD0277 pushes an entry for
                    // each dormant parent. Only the first live ancestor blends.
                    var node = selected.Owner;
                    // AF7258 uses the owner's original edge, even if the
                    // live ancestor substitutes a higher-priority effect.
                    NestedMachine.ForcedEntry? target = (selected.Edge.m_flags &
                        (short)TransitionFlags.FLAG_TO_NESTED_STATE_ID_IS_VALID) != 0
                        ? new(selected.Edge.m_toNestedStateId) : null;
                    var entry = new NestedMachine.ForcedEntry(selected.Edge.m_toStateId, target);
                    NestedMachine? live = null;
                    while (node.Parent is { Parent: not null } parent &&
                           (live = player.FindActive(parent.Machine)) == null)
                    {
                        entry = new(node.ParentState, entry);
                        node = parent;
                    }
                    var started = live != null ? live.EnterGlobal(node.ParentState, entry, selected.Edge) :
                        Runtime.EnterGlobal(node.ParentState, entry.State, selected.Edge);
                    global = new(selected.Owner.Machine.m_name, node.Parent!.Machine.m_name,
                        started.m_toStateId, started.m_transition?.m_name);
                    if (live == null) (edge, below) = (started, entry.Child);
                }
            }
            batch[i] = new(id, attempts != null ? global?.TargetState : edge?.m_toStateId,
                attempts != null ? global?.Effect : edge?.m_transition?.m_name)
                { Child = received, SkippedRoot = local < 0, Payload = payload, Global = global,
                    GlobalCondition = globalCondition, GlobalAttempts = attempts };
            Apply(edge, below);
            CommitChildren();
            if (rebuild) player.RebuildModifiers(global != null || edge != null || received?.Transitioned == true);
        }
        return batch;
    }

    private void CommitChildren()
    {
        player.RebuildChildren(player);
        // A fading child can still receive events, but is no longer the
        // machine looked up by the current parent state's source guard.
        Runtime.Nested = player.NestedRuntime(Runtime.Target(Runtime.PlaybackState));
    }

    /// <summary>Advance both event passes. By default run one current-pose modifier pass.
    /// Set generateModifiers to false for an update without current-pose generation.
    /// predictionOffset only controls the movement visitor. Contact points
    /// reach the previous membership before external events are drained.
    /// Supply the current character-local pose for powered-to-rigid transitions.
    /// An empty span models a reference-initialized character without writeback.
    /// A null footDriver represents no scene driver; an empty list is a driver with zero legs.</summary>
    public MachineFrame Step(float dt, IEnumerable<int> external, float? predictionOffset = null,
        bool generateModifiers = true, IReadOnlyList<RagdollContact>? contacts = null,
        ReadOnlySpan<BoneTransform> characterPose = default, IReadOnlyList<LegFeedback>? footDriver = null)
        => StepCore(dt, external, predictionOffset, generateModifiers, contacts, characterPose, footDriver, false);

    /// <summary>Current FIFO, including notifications raised by immediate
    /// external dispatch since the last wrapper update.</summary>
    public GraphEvent[] PendingEvents => queue.ToArray();

    /// <summary>Immediate ACC300 delivery in the graph event namespace.
    /// Child deliveries carry their own local IDs. The FIFO stays pending.</summary>
    public DispatchResult Notify(int id)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(id);
        return DispatchBatch(new(id))[0];
    }

    /// <summary>BCEDB0 synchronous graph update followed by BCCEA0 and
    /// current-pose generation. Byte
    /// +243 clears the queue instead of running the wrapper pump.</summary>
    public MachineFrame StepWrapper(float dt, bool suppressEvents = false) => StepWrapper(dt, suppressEvents, null);

    /// <summary>Observe active states and clocks at the return from
    /// ACBC60, before BCCEA0 drains events. Do not mutate or reenter the
    /// player from the observer. Generation may see a different tree.</summary>
    public MachineFrame StepWrapper(float dt, Action beforePump) =>
        StepWrapper(dt, false, beforePump ?? throw new ArgumentNullException(nameof(beforePump)));

    internal MachineFrame StepWrapper(float dt, bool suppressEvents, Action? beforePump,
        IReadOnlyList<LegFeedback>? footDriver = null)
    {
        return StepCore(dt, [], null, true, null, default, footDriver, true, suppressEvents, beforePump);
    }

    private MachineFrame StepCore(float dt, IEnumerable<int> external, float? predictionOffset,
        bool generateModifiers, IReadOnlyList<RagdollContact>? contacts,
        ReadOnlySpan<BoneTransform> characterPose, IReadOnlyList<LegFeedback>? footDriver, bool wrapper,
        bool suppressEvents = false, Action? beforePump = null)
    {
        if (!float.IsFinite(dt) || dt < 0) throw new ArgumentOutOfRangeException(nameof(dt));
        if (!characterPose.IsEmpty && characterPose.Length != player.Rig.Count)
            throw new ArgumentException("Expected a complete local animation pose.", nameof(characterPose));
        peak = Runtime.ActiveCount;
        activated.Clear();
        deactivated.Clear();
        seeks.Clear();
        generatorEchoes.Clear();
        timers.Clear();
        writes.Clear();
        modifierContext.MachineWrites.Clear();
        modifierEvents.Clear();
        modifierContext.Signals.Clear();
        modifierContext.Edges.Clear();
        modifierContext.SpeedWrites.Clear();
        modifierContext.DampingWrites.Clear();
        modifierContext.VectorDampingWrites.Clear();
        modifierContext.Twists.Clear();
        modifierContext.Turns.Clear();
        modifierContext.Looks.Clear();
        modifierContext.Limbs.Clear();
        modifierContext.Feet.Clear();
        modifierContext.FootWriters.Clear();
        modifierContext.FootDriver = footDriver?.ToArray();
        modifierContext.Drives.Clear();
        modifierContext.GetUps.Clear();
        modifierContext.Contacts.Begin(contacts);
        modifierContext.InterpolationWrites.Clear();
        modifierContext.TimeStepWrites.Clear();
        modifierContext.RangeUpdates.Clear();
        modifierContext.BeginUpdate();
        enables.Clear();
        expressions.Clear();
        lifetimes.Clear();
        nestedUpdates.Clear();
        foreach (int id in external)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(id);
            queue.Enqueue(new(id));
        }
        var before = wrapper ? [] : DispatchBatch();
        player.CaptureSourcePoses(characterPose);
        var entries = predictionOffset is float offset ? Collect(offset) : [];
        var effectSteps = new float[Runtime.ActiveCount];
        List<ClipUpdate> updates = [];
        hkbStateMachineTransitionInfo? initiated = null;
        updating.UnionWith(live);
        var pose = player.Step(dt, machine: true, effectSteps, updates, sharedClock, updateMachine: () =>
        {
            initiated = Runtime.Update(dt, effectSteps);
            EnqueueNotifications();
        });
        updating.Clear();
        sharedClock = null;
        bool childInitiated = player.PendingChildren;
        if (childInitiated && (initiated != null || effectSteps.Length != 0 && player.DestinationMachine?.ReentryChange != true ||
            player.DestinationMachine?.Player.PendingChildren != false))
            throw new NotSupportedException("Delayed child initiation requires a stable parent.");
        Apply(initiated);
        CommitChildren();
        DispatchResult[] after;
        DispatchResult[][] passes = [];
        GraphEvent[] exports = [];
        GraphEvent[] discarded = [];
        if (wrapper)
        {
            if (!suppressEvents) beforePump?.Invoke();
            // BCCF26 tests the limit before each drain. Notifications
            // appended during pass five are cleared at BCCF69.
            List<DispatchResult[]> batches = [];
            Queue<GraphEvent> aggregate = new();
            while (!suppressEvents && queue.Count != 0 && batches.Count < 5)
            {
                FilterWrapperBatch(queue);
                foreach (var item in queue) aggregate.Enqueue(item);
                batches.Add(DispatchBatch());
            }
            if (batches.Count > 1) FilterWrapperBatch(aggregate);
            exports = aggregate.ToArray();
            passes = batches.ToArray();
            after = batches.SelectMany(batch => batch).ToArray();
            discarded = queue.ToArray();
            queue.Clear();
        }
        else after = DispatchBatch();
        if (Runtime.ActiveCount != player.ActiveTransitions + (sharedClock.HasValue ? 1 : 0))
            throw new NotSupportedException("Effect and clip stacks diverged.");
        int beforeGenerate = modifierContext.DampingWrites.Count;
        int vectorsBeforeGenerate = modifierContext.VectorDampingWrites.Count;
        var tracks = generateModifiers ? player.GenerateModifiers(characterPose) : default;
        if (modifierContext.Twists.Count != 0 || modifierContext.Turns.Count != 0 || modifierContext.GetUps.Count != 0 ||
            modifierContext.Feet.Count != 0 || modifierContext.Looks.Count != 0 || modifierContext.Limbs.Any(l => l.WrotePose) ||
            initiated != null || childInitiated || generateModifiers && Synchronized != null && Participants.Any() ||
            after.Any(e => e.Global != null || e.TargetState != null || e.Child?.Transitioned == true) ||
            modifierEvents.Any(e => e.WasActive != e.Active) || player.HasSourcePose)
            pose = player.Snapshot(pose.Crossings);
        var pending = queue.ToArray();
        return new(pose.Publish(player.Rig), entries, before, initiated?.m_toStateId, after,
            Array.ConvertAll(pending, e => e.EventId), peak)
        {
            PendingEvents = pending,
            WrapperPasses = passes, WrapperExports = exports, DiscardedEvents = discarded,
            ClipUpdates = updates.ToArray(), EffectSteps = effectSteps, Seeks = seeks.ToArray(),
            GeneratorEchoes = generatorEchoes.ToArray(),
            Timers = timers.ToArray(), Writes = writes.ToArray(), ModifierEvents = modifierEvents.ToArray(),
            MachineWrites = modifierContext.MachineWrites.ToArray(),
            Expressions = expressions.ToArray(), Signals = modifierContext.Signals.ToArray(),
            Edges = modifierContext.Edges.ToArray(),
            SpeedWrites = modifierContext.SpeedWrites.ToArray(),
            DampingWrites = modifierContext.DampingWrites.ToArray(), DampingWritesBeforeGenerate = beforeGenerate,
            VectorDampingWrites = modifierContext.VectorDampingWrites.ToArray(),
            VectorDampingWritesBeforeGenerate = vectorsBeforeGenerate,
            Twists = modifierContext.Twists.ToArray(),
            Turns = modifierContext.Turns.ToArray(),
            Looks = modifierContext.Looks.ToArray(),
            Limbs = modifierContext.Limbs.ToArray(),
            Feet = modifierContext.Feet.ToArray(),
            FootWriters = modifierContext.FootWriters.ToArray(), FinalFootTrack = tracks.Foot,
            Drives = modifierContext.Drives.ToArray(), FinalDrives = tracks.Drives,
            GetUps = modifierContext.GetUps.ToArray(),
            Contacts = modifierContext.Contacts.Updates.ToArray(),
            InterpolationWrites = modifierContext.InterpolationWrites.ToArray(),
            TimeStepWrites = modifierContext.TimeStepWrites.ToArray(),
            RangeUpdates = modifierContext.RangeUpdates.ToArray(),
            Enables = enables.ToArray(),
            NestedUpdates = nestedUpdates.ToArray(), NestedLifetimes = lifetimes.ToArray(),
            Activated = activated.ToArray(), Deactivated = deactivated.ToArray(),
            DestinationElapsed = player.DestinationClock?.Elapsed,
            DestinationEchoes = player.DestinationClock?.Echoes.ToArray() ?? []
        };
    }
}
