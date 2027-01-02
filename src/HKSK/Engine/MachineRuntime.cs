using HKSK.Simulation;
using HKX2;
using Edge = HKX2.hkbStateMachineTransitionInfo;
using State = HKX2.hkbStateMachineStateInfo;
using Interval = HKX2.hkbStateMachineTimeInterval;
using static HKX2.TransitionFlags;

namespace HKSK.Engine;

/// <summary>
/// One activation of a flat machine. Dispatch one graph-local event at a time.
/// Update advances independent effects before the machine. The caller owns the
/// graph queue, variable writes between calls and child generator activation.
/// Keep the graph definitions immutable for the lifetime of the activation.
/// </summary>
public sealed class MachineRuntime
{
    private static bool Has(Edge edge, TransitionFlags flag) => (edge.m_flags & (short)flag) != 0;

    private sealed class Candidate(Edge edge, Expression? condition)
    {
        public readonly Edge Edge = edge;
        public bool Triggered, Ready;
        public bool Returning;

        public void Reset()
        {
            Triggered = !Has(Edge, FLAG_USE_TRIGGER_INTERVAL) || Edge.m_triggerInterval.m_enterEventId == -1;
            Ready = !Has(Edge, FLAG_USE_INITIATE_INTERVAL) || Edge.m_initiateInterval.m_enterEventId == -1;
        }

        public void Observe(int id)
        {
            // 59396: opening and closing on the same event leaves the gate shut.
            bool Open(Interval gate, bool was) =>
                (was || gate.m_enterEventId == id) && gate.m_exitEventId != id;
            if (Has(Edge, FLAG_USE_TRIGGER_INTERVAL)) Triggered = Open(Edge.m_triggerInterval, Triggered);
            if (Has(Edge, FLAG_USE_INITIATE_INTERVAL)) Ready = Open(Edge.m_initiateInterval, Ready);
        }

        public bool Holds(Variables variables) => condition == null || EvaluateGuard(condition, variables);
    }

    internal static bool EvaluateGuard(Expression condition, Variables variables)
    {
        if (!condition.TryEvaluate(variables, out float value))
            throw new NotSupportedException($"Unresolved condition: {condition}");
        return Expression.IsTrue(value);
    }

    internal static Expression CompileGuard(Edge edge)
    {
        // B01210: no game callback at +3260B50 on the stock path. Read
        // the true default, even when the string resembles an expression.
        if (edge.m_condition is hkbStringCondition text)
            return Expression.StringGuard(text.m_conditionString);
        if (edge.m_condition is hkbExpressionCondition expr &&
            Expression.ParseGuard(expr.m_expression) is { } condition)
            return condition;
        throw new NotSupportedException($"Unsupported condition on event {edge.m_eventId}.");
    }

    private sealed class Playing(Edge edge, bool returning, int source, Fade? fade, GeneratorEffect? generator = null)
    {
        public readonly Edge Edge = edge;
        public readonly Fade? Fade = fade;
        public readonly GeneratorEffect? Generator = generator;
        public readonly bool Returning = returning;
        public int Source = source;
        public float Age;
    }

    private readonly hkbStateMachine machine;
    private readonly Variables variables;
    private readonly List<(int Index, string Member)> outputs = [];
    private readonly List<MachineWrite>? writes;
    private readonly Action<hkbStateMachine,int,int>? onEntry;
    private readonly MachineDescriptors.Descriptor? descriptor;
    internal hkbStateMachine? Target(State state) => descriptor?.Target(state);
    private readonly Dictionary<int, State> states;
    private readonly Dictionary<int, Candidate[]> local;
    private readonly Candidate[] wild;
    private readonly List<Playing> active = [];
    private readonly List<Candidate> pending = [];
    private readonly GraphEvents notifications;
    private bool changed;
    private bool entered;
    internal MachineRuntime? Nested { get; set; }
    internal Func<hkbStateMachine, int>? InactiveNestedId { get; init; }
    internal Func<hkbStateMachine, MachineRuntime?>? ResolveArm { get; set; }

    // AF2950 retires unfinished effects through AF7730. Its write at
    // AF7A0B survives in-place reactivation until the next AF28E5.
    internal bool PendingChange => changed;
    internal void RestoreChange() => changed = true;

    public State Current { get; private set; }
    // FLAG_DELAY_STATE_CHANGE keeps Current and its local edges until
    // retirement. The newest effect already enumerates the target generator.
    internal State PlaybackState => active.Count == 0 ? Current : states[active[^1].Edge.m_toStateId];
    internal static hkbGenerator? Playback(State state) => NodeChildren.State(state);
    public int PreviousId { get; private set; }
    public float TimeInState { get; private set; }
    public int PendingCount => pending.Count;
    public IEnumerable<int> PendingTargets => pending.Select(c => c.Edge.m_toStateId);
    public int ActiveCount => active.Count;
    public IEnumerable<int> ActiveTargets => active.Select(p => p.Edge.m_toStateId);
    public IEnumerable<float> ActiveAges => active.Select(p => p.Generator?.Age ?? p.Age);
    public IEnumerable<float> ActiveDurations => active.Select(p => p.Generator?.Duration ?? p.Fade!.CurrentSeconds);
    public IEnumerable<float> ActiveStartFractions => active.Select(p => p.Fade?.CurrentFraction ?? 0);
    public IEnumerable<float> ActiveRemaining => active.Select(p => p.Generator?.Remaining ?? p.Fade!.Remaining(p.Age));
    internal Fade? StartedFade => active.LastOrDefault()?.Fade;
    internal GeneratorEffect? StartedGenerator => active.LastOrDefault()?.Generator;
    public GeneratorEffectStage? GeneratorStage => StartedGenerator?.Stage;
    public ToGeneratorState? GeneratorTarget => StartedGenerator?.Target;
    public (float In, float Out)? GeneratorDurations => StartedGenerator is { } generator
        ? (generator.BlendInTime, generator.BlendOutTime) : null;
    public bool TryDequeueEvent(out GraphEvent item) => notifications.Queue.TryDequeue(out item);
    public bool TryDequeue(out int eventId)
    {
        bool found = TryDequeueEvent(out var item);
        eventId = item.EventId;
        return found;
    }

    public MachineRuntime(hkbStateMachine machine, Variables variables) : this(machine, variables, false) { }

    internal MachineRuntime(hkbStateMachine machine, Variables variables, bool graphClocks,
        int? entryId = null, bool allowNested = false, List<MachineWrite>? writes = null, BehaviorLinks? links = null,
        Action<hkbStateMachine,int,int>? onEntry = null, MachineDescriptors? descriptors = null)
    {
        this.machine = machine;
        notifications = new(new(), links?.Of(machine));
        this.variables = variables;
        this.writes = writes;
        this.onEntry = onEntry;
        descriptor = descriptors?[machine];
        // AF7C0F only consults selfTransitionMode after AF3790 marks a
        // machine for generator re-entry. Ordinary edges never set that byte.
        if ((StartStateMode)machine.m_startStateMode is not (StartStateMode.START_STATE_MODE_DEFAULT or
                StartStateMode.START_STATE_MODE_SYNC or StartStateMode.START_STATE_MODE_RANDOM) ||
            machine.m_selfTransitionMode is < 0 or > 2 ||
            machine.m_maxSimultaneousTransitions is < 1 or > 32 ||
            machine.m_randomTransitionEventId < -1 || machine.m_transitionToNextHigherStateEventId != -1 ||
            machine.m_transitionToNextLowerStateEventId != -1)
            throw new NotSupportedException($"Unsupported machine settings: {machine.m_name}");
        foreach (var b in machine.m_variableBindingSet?.m_bindings ?? [])
        {
            if (b.m_bitIndex != -1 ||
                b.m_bindingType != (sbyte)BindingType.BINDING_TYPE_VARIABLE ||
                b.m_variableIndex < 0 || b.m_variableIndex >= variables.Count)
                throw new NotSupportedException($"Unsupported machine binding: {b.m_memberPath}");
            if (b.m_memberPath == "startStateId") continue;
            var type = variables.TypeOf(b.m_variableIndex);
            if (!(b.m_memberPath == "isActive" && type == VariableType.VARIABLE_TYPE_BOOL ||
                  b.m_memberPath == "currentStateId" && type == VariableType.VARIABLE_TYPE_INT32))
                throw new NotSupportedException($"Unsupported machine output: {b.m_memberPath} ({type}).");
            outputs.Add((b.m_variableIndex, b.m_memberPath));
        }
        int sync = machine.m_syncVariableIndex;
        if (sync < -1 || sync >= variables.Count ||
            (sync >= 0 && variables.TypeOf(sync) != VariableType.VARIABLE_TYPE_INT32))
            throw new NotSupportedException($"Expected an integer state sync variable: {sync}");

        states = machine.m_states.ToDictionary(s => s.m_stateId);
        GraphEvents.Payload(machine.m_eventToSendWhenStateOrTransitionChanges);
        foreach (var state in states.Values)
        {
            if (Playback(state) == null || state.m_listeners.Count > 0 ||
                state.m_variableBindingSet?.m_bindings.Count > 0)
                throw new NotSupportedException($"Missing generator, listener or bound state: {state.m_name}");
            if (state.m_generator is BSiStateTaggingGenerator tag &&
                (tag.m_variableBindingSet?.m_bindings.Count > 0 || !variables.Space.Has("iState") ||
                 variables.Space.TypeOf("iState") != VariableType.VARIABLE_TYPE_INT32))
                throw new NotSupportedException($"Expected an unbound tag and integer iState: {state.m_name}");
            foreach (var e in (state.m_enterNotifyEvents?.m_events ?? []).Concat(state.m_exitNotifyEvents?.m_events ?? []))
                GraphEvents.Payload(e);
        }
        local = states.ToDictionary(p => p.Key, p => Compile(p.Value.m_transitions, graphClocks, allowNested));
        wild = Compile(machine.m_wildcardTransitions, graphClocks, allowNested);
        // AF8D6A consumes a forced nested entry before testing the start mode.
        Current = StartState(entryId);
        PreviousId = Current.m_stateId;
        Enter(Current, false);
        Sync(Current.m_stateId);
        Publish(ModifierPass.Activate);
    }

    private State StartState(int? entryId)
    {
        int? start = entryId ?? ((StartStateMode)machine.m_startStateMode == StartStateMode.START_STATE_MODE_RANDOM
            ? RandomStart() : ActiveGenerators.StateIdOf(machine, variables));
        return start is int id && states.TryGetValue(id, out var first) && first.m_enable ? first :
            throw new NotSupportedException("Missing or disabled initial state.");
    }

    // AF7C22 runs after the old generators advance, even in mode 0.
    // AF4600 searches by destination rather than dispatching another event.
    private Edge? Reenter(int? entryId)
    {
        int id = StartState(entryId).m_stateId;
        if (id == Current.m_stateId || machine.m_selfTransitionMode == 0) return null;
        var choices = local[Current.m_stateId].Where(c => c.Edge.m_toStateId == id).ToArray();
        if (choices.Length > 1 || choices.Any(c => c.Edge.m_flags is not (0 or 0x100) || c.Edge.m_condition != null) ||
            wild.Any(c => c.Edge.m_toStateId == id) || pending.Count != 0 ||
            active.Any(p => p.Edge.m_flags is not (0 or 0x100)))
            throw new NotSupportedException($"Unsupported re-entry routes on {machine.m_name}.");
        if (choices.Length == 1) return Start(new(choices[0].Edge, null));
        // AF473C: only mode 2 forces a cut if there is no route.
        return machine.m_selfTransitionMode == 2 ?
            Start(new(new Edge { m_toStateId = id, m_eventId = -1 }, null)) : null;
    }

    // AF133C, ACC04E and B2A240 copy outputs after the lifecycle call.
    // In particular, a second-pass event does not publish on dispatch.
    internal void Publish(ModifierPass pass)
    {
        foreach (var (index, member) in outputs)
        {
            int value = member == "currentStateId" ? Current.m_stateId : pass == ModifierPass.Deactivate ? 0 : 1;
            variables.Set(index, value);
            writes?.Add(new(machine.m_name, pass, member, variables.NameOf(index), value));
        }
    }

    private int RandomStart()
    {
        var enabled = machine.m_states.Where(s => s.m_enable).ToArray();
        return enabled[Draw(enabled)].m_stateId;
    }

    // AF9070 normalizes each probability with a rounded reciprocal. AF91C5
    // consumes one graph draw even for one candidate. COMISS/JBE chooses
    // the first cumulative boundary >= the draw (also unordered for 0/0).
    private int Draw(State[] choices)
    {
        if (choices.Length == 0) throw new NotSupportedException($"No enabled state on {machine.m_name}.");
        float total = 0;
        foreach (var state in choices)
        {
            if (!(state.m_probability >= 0 && float.IsFinite(state.m_probability)))
                throw new NotSupportedException($"Invalid state probability on {state.m_name}.");
            total += state.m_probability;
        }
        if (variables.Space.NextRandom() is not uint word)
            throw new NotSupportedException($"Set VariableSpace.RandomState for random selection on {machine.m_name}.");
        if (total == 0) return 0;
        float sample = word * (1f / 4294967296f);
        float inverse = 1 / total, cumulative = 0;
        for (int i = 0; i < choices.Length - 1; i++)
        {
            cumulative += choices[i].m_probability * inverse;
            if (sample <= cumulative) return i;
        }
        return choices.Length - 1;
    }

    private Candidate[] Compile(hkbStateMachineTransitionInfoArray? array, bool graphClocks, bool allowNested)
    {
        static bool Timed(Interval gate) => gate.m_enterEventId == -1 && gate.m_exitEventId == -1;
        return (array?.m_transitions ?? []).Select(edge =>
        {
            // AD0A70 registers these separately. The ADAE70 update never
            // calls AD0020; no polling of guards on active or dormant owners.
            bool eventless = graphClocks && allowNested && array == machine.m_wildcardTransitions &&
                edge.m_eventId == -1 && edge.m_flags is 0x400 or 0xc00 &&
                edge.m_condition is hkbExpressionCondition && machine.m_randomTransitionEventId == -1 &&
                machine.m_returnToPreviousStateEventId == -1;
            if (!states.ContainsKey(edge.m_toStateId) || edge.m_eventId < 0 && !eventless || edge.m_flags < 0 ||
                Has(edge, FLAG_ABUT_AT_END_OF_FROM_GENERATOR) ||
                // AF548A requires the local bit. ACFF43 skips global
                // delivery to an active machine, even on a fading branch.
                (Has(edge, FLAG_IS_GLOBAL_WILDCARD) &&
                    (array != machine.m_wildcardTransitions || !allowNested && !Has(edge, FLAG_IS_LOCAL_WILDCARD))) ||
                (!allowNested && Has(edge, FLAG_FROM_NESTED_STATE_ID_IS_VALID | FLAG_TO_NESTED_STATE_ID_IS_VALID)) ||
                (Has(edge, FLAG_TO_NESTED_STATE_ID_IS_VALID) && Target(states[edge.m_toStateId]) == null) ||
                (Has(edge, FLAG_USE_TRIGGER_INTERVAL) && Timed(edge.m_triggerInterval)) ||
                (Has(edge, FLAG_USE_INITIATE_INTERVAL) && Timed(edge.m_initiateInterval)))
                throw new NotSupportedException($"Unsupported transition to {edge.m_toStateId}, flags {edge.m_flags}.");
            ValidateEffect(edge.m_transition, graphClocks);
            Expression? condition = null;
            if (!Has(edge, FLAG_DISABLE_CONDITION) && edge.m_condition != null)
                condition = CompileGuard(edge);
            return new Candidate(edge, condition);
        }).ToArray();
    }

    private void ValidateEffect(hkbTransitionEffect? effect, bool graphClocks)
    {
        if (effect == null) return;
        if (effect is hkbGeneratorTransitionEffect generator)
        {
            if (!graphClocks || generator.m_transitionGenerator == null ||
                generator.m_variableBindingSet?.m_bindings.Count > 0 ||
                !float.IsFinite(generator.m_blendInDuration) || generator.m_blendInDuration < 0 ||
                !float.IsFinite(generator.m_blendOutDuration) || generator.m_blendOutDuration < 0 ||
                !Enum.IsDefined((Reentry)generator.m_selfTransitionMode) ||
                !Enum.IsDefined((TransitionEvents)generator.m_eventMode))
                throw new NotSupportedException($"Expected an unbound generator effect with graph clocks: {effect.m_name}.");
            return;
        }
        if (effect is not hkbBlendingTransitionEffect blend ||
            !float.IsFinite(blend.m_duration) || blend.m_duration < 0)
            throw new NotSupportedException($"Expected a blending effect: {effect.m_name}");
        if (effect.m_variableBindingSet is { m_bindings.Count: > 0 } set)
        {
            HashSet<string> fields = [];
            foreach (var b in set.m_bindings)
            {
                if (set.m_indexOfBindingToEnable != -1 || !fields.Add(b.m_memberPath) ||
                    !(b.m_memberPath == "duration" || graphClocks && b.m_memberPath == "toGeneratorStartTimeFraction") ||
                    b.m_bitIndex != -1 || b.m_bindingType != (sbyte)BindingType.BINDING_TYPE_VARIABLE ||
                    (uint)b.m_variableIndex >= variables.Count ||
                    variables.TypeOf(b.m_variableIndex) != VariableType.VARIABLE_TYPE_REAL)
                    throw new NotSupportedException($"Unsupported effect binding: {b.m_memberPath}");
            }
        }
        if (Fade.FromMachine(blend, graphClocks).Timing != Timing.Independent && !graphClocks)
            throw new NotSupportedException("A synchronized effect requires MachinePlayer clock propagation.");
    }

    private void Sync(int id)
    {
        if (machine.m_syncVariableIndex >= 0) variables.Set(machine.m_syncVariableIndex, id);
    }

    private void Tag(bool entering)
    {
        if (Current.m_generator is BSiStateTaggingGenerator tag &&
            variables.Space.StateTag(this, tag, entering) is int value)
            writes?.Add(new(machine.m_name, entering ? ModifierPass.Activate : ModifierPass.Deactivate,
                "iStateToSetAs", "iState", value));
    }

    // AF9570 clears the low bit of +102. The child may keep updating and
    // entering states during the fade, but cannot exit the same state twice.
    private void Exit(Queue<GraphEvent> output, bool cascade = false)
    {
        if (!entered) return;
        // AF41C9 translates through the exiting machine's graph. Cascading
        // exits share FIFO order, not the initiating machine's symbol table.
        var events = new GraphEvents(output, notifications.Scope);
        foreach (var e in Current.m_exitNotifyEvents?.m_events ?? [])
            events.Notify(e);
        Tag(false);
        entered = false;
        if (cascade) Nested?.Exit(output, cascade: true);
    }

    internal void Deactivate(Queue<GraphEvent> output)
    {
        // AF2974 retires through the last effect. AF7839 can still enter
        // its deferred target, before AF2989 exits that newly entered state.
        Retire(active.Count);
        pending.Clear();
        while (TryDequeueEvent(out var item)) output.Enqueue(item);
        Exit(output);
    }

    private void Enter(State target, bool returning, bool cascade = false)
    {
        Exit(notifications.Queue, cascade);
        PreviousId = returning ? target.m_stateId : Current.m_stateId;
        Current = target;
        TimeInState = 0;
        foreach (var c in local[target.m_stateId]) c.Reset();
        foreach (var c in wild) c.Reset();
        NotifyEntry(notifications.Queue);
        // AF8107 looks up the new state's descriptor after AF7FEA has
        // exited the old chain. AF8154 re-enters a still-active child
        // without resetting its state, intervals, time or playing effects.
        if (cascade && Nested != null && Target(target) is { } saved)
        {
            // The previous descriptor can point to a different machine
            // than the one still live under the new state's saved path.
            var live = ReferenceEquals(saved, Nested.machine) ? Nested : ResolveArm?.Invoke(saved);
            for (var child = live; child != null; child = child.Nested)
                child.NotifyEntry(notifications.Queue);
        }
    }

    private void NotifyEntry(Queue<GraphEvent> output)
    {
        if (entered) return;
        var events = new GraphEvents(output, notifications.Scope);
        foreach (var e in Current.m_enterNotifyEvents?.m_events ?? [])
            events.Notify(e);
        onEntry?.Invoke(machine, Current.m_stateId, active.Count == 0 ? Current.m_stateId : active[^1].Edge.m_toStateId);
        Tag(true);
        entered = true;
    }

    private bool Returning(Edge e, int id) => id == machine.m_returnToPreviousStateEventId &&
        e.m_toStateId == PreviousId && PreviousId != Current.m_stateId &&
        !Has(e, FLAG_DISALLOW_RETURN_TO_PREVIOUS_STATE);

    // 59380. Within each list priority comes first. Keep equal-priority
    // delayed candidates in file order until a ready one supersedes them.
    private List<Candidate> Select(Candidate[] list, int id, bool wildcard, bool random)
    {
        List<Candidate> best = [];
        foreach (var c in list)
        {
            var e = c.Edge;
            if (!states[e.m_toStateId].m_enable || !c.Triggered || Has(e, FLAG_DISABLED)) continue;
            // AF5AD4 -> ACE3B0 falls back to the saved object on a clone
            // miss. AF58AC reads +80 without checking the active byte.
            if (Has(e, FLAG_FROM_NESTED_STATE_ID_IS_VALID))
            {
                int? idInChild = Nested?.Current.m_stateId;
                if (idInChild == null && Target(Current) is { } saved)
                    idInChild = InactiveNestedId?.Invoke(saved);
                if (idInChild != e.m_fromNestedStateId) continue;
            }
            if (wildcard && (!Has(e, FLAG_IS_LOCAL_WILDCARD) || (Current.m_stateId == e.m_toStateId &&
                !Has(e, FLAG_ALLOW_SELF_TRANSITION_BY_TRANSITION_FROM_ANY_STATE)))) continue;
            if (e.m_eventId != id && !Returning(e, id) && (!random || Has(e, FLAG_DISALLOW_RANDOM_TRANSITION)))
                continue;
            if (!c.Holds(variables)) continue;
            if (!random && best.Count > 0)
            {
                int order = e.m_priority.CompareTo(best[0].Edge.m_priority);
                if (order < 0 || (order == 0 && best[0].Ready)) continue;
                if (order > 0 || c.Ready) best.Clear();
            }
            best.Add(c);
        }
        return best;
    }

    /// <summary>Returns the initiated edge, not a merely queued candidate.</summary>
    public Edge? Dispatch(int id)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(id);
        var here = local[Current.m_stateId];
        foreach (var c in here) c.Observe(id);
        foreach (var c in wild) c.Observe(id);
        if ((active.Count > 0 && Has(active[^1].Edge, FLAG_UNINTERRUPTIBLE_WHILE_PLAYING)) ||
            pending.Any(c => Has(c.Edge, FLAG_UNINTERRUPTIBLE_WHILE_DELAYED))) return null;

        bool random = id == machine.m_randomTransitionEventId;
        var best = Select(here, id, false, random);
        var other = Select(wild, id, true, random);
        if (random)
        {
            // AF5610 appends local then wildcard edges, without ranking or
            // deduplicating targets. AF5C77 selects before interruption.
            best.AddRange(other);
            if (best.Count == 0) return null;
            best = [best[Draw(best.Select(c => states[c.Edge.m_toStateId]).ToArray())]];
        }
        // 59381 compares readiness before priority *between* lists.
        else if (other.Count > 0 && (best.Count == 0 || (other[0].Ready != best[0].Ready
            ? other[0].Ready : other[0].Edge.m_priority > best[0].Edge.m_priority))) best = other;
        if (best.Count == 0) return null;
        var incumbent = pending.Count > 0 ? pending[0].Edge : active.LastOrDefault()?.Edge;
        if (incumbent != null && incumbent.m_priority > best[0].Edge.m_priority) return null;
        // AF6AAA–AF6BC6: remove already pending transition records by
        // identity, swapping in the last element. A repeat is not an update.
        for (int i = 0; i < best.Count;)
        {
            if (!pending.Contains(best[i])) { i++; continue; }
            best[i] = best[^1];
            best.RemoveAt(best.Count - 1);
        }
        if (best.Count == 0) return null;
        foreach (var c in best) c.Returning = Returning(c.Edge, id);
        pending.Clear();
        if (best[0].Ready) return Start(best[0]);
        pending.AddRange(best);
        return null;
    }

    // AD01B0 enters a dormant child by transitioning its live parent.
    // AF4A70 looks for an effect by destination, not by triggering event.
    internal Edge EnterGlobal(int target, int entry, Edge global)
    {
        // AD0362 calls AF4A70 directly. Neither the priority nor the
        // uninterruptible bit of the incumbent blocks this route.
        // The dormant owner's disabled bit and initiate interval are
        // local dispatch filters, not gates on this entry path.
        if (active.Count > 1 || active.Count == 1 && Has(active[0].Edge, FLAG_DELAY_STATE_CHANGE) ||
            pending.Count != 0 || !states[target].m_enable ||
            global.m_flags is not (0x400 or 0x500 or 0x504 or 0x700 or 0xc00 or 0xc04 or 0xc20 or
                0xd00 or 0xd02 or 0xd04 or 0xd06 or 0xf00 or 0xf06 or 0x2500 or 0x2c00 or 0x2d00 or 0x2d04 or 0x2f00))
            throw new NotSupportedException($"Unsupported global entry into {machine.m_name}/{target}.");
        Candidate? Best(Candidate[] list, bool wildcard)
        {
            Candidate? winner = null;
            foreach (var c in list)
            {
                var e = c.Edge;
                if (e.m_toStateId != target || wildcard && !Has(e, FLAG_IS_LOCAL_WILDCARD) ||
                    Has(e, FLAG_DISABLED)) continue;
                // AF4AB7/AF4B09 pass a null nested source to AF56F0.
                // The event check is bypassed, but the live trigger bit and
                // parent condition (including its disable flag) still apply.
                if (!c.Triggered || Has(e, FLAG_FROM_NESTED_STATE_ID_IS_VALID) || !c.Holds(variables)) continue;
                if (Has(e, FLAG_USE_INITIATE_INTERVAL))
                    throw new NotSupportedException("Delayed parent effect selection on global entry.");
                if (winner == null || e.m_priority > winner.Edge.m_priority) winner = c;
            }
            return winner;
        }
        var localEdge = Best(local[Current.m_stateId], false)?.Edge;
        var any = Best(wild, true)?.Edge;
        var best = any != null && (localEdge == null || any.m_priority > localEdge.m_priority) ? any : localEdge;
        var source = best != null && best.m_priority > global.m_priority ? best : global;
        var effect = source.m_transition;
        // AF15BA assigns the effect record to this live ancestor's graph,
        // even for a template from a dormant reference. Binding indices
        // therefore use this machine's word table, unlike the owner guard.
        ValidateEffect(effect, graphClocks: true);
        return Start(new(new Edge
        {
            m_toStateId = target, m_toNestedStateId = entry,
            // Later local attempts test the owner's priority and protection,
            // even if the ancestor supplied the actual blend template.
            m_flags = (short)(FLAG_TO_NESTED_STATE_ID_IS_VALID |
                ((TransitionFlags)global.m_flags & FLAG_UNINTERRUPTIBLE_WHILE_PLAYING)),
            m_priority = global.m_priority, m_transition = effect, m_eventId = global.m_eventId
        }, null));
    }

    private Edge Start(Candidate candidate)
    {
        var e = candidate.Edge;
        if (StartedGenerator != null || e.m_transition is hkbGeneratorTransitionEffect && active.Count != 0)
            throw new NotSupportedException("Interrupting a live generator transition.");
        Sync(e.m_toStateId);
        if (e.m_transition == null) Retire(active.Count);
        else if (e.m_transition is hkbGeneratorTransitionEffect generator)
        {
            var source = Playback(Current) ?? throw new InvalidDataException("Missing generator transition source.");
            var target = Playback(states[e.m_toStateId]) ?? throw new InvalidDataException("Missing generator transition target.");
            active.Add(new(e, candidate.Returning, Current.m_stateId, null, new(generator, source, target)));
        }
        else
        {
            if (active.Count == machine.m_maxSimultaneousTransitions)
            {
                int count = 1;
                while (count < active.Count && active[count].Edge.m_toStateId == active[0].Edge.m_toStateId) count++;
                Retire(count);
            }
            var effect = (hkbBlendingTransitionEffect)e.m_transition;
            var fade = Fade.FromMachine(effect, true);
            if (effect.m_variableBindingSet is { m_bindings.Count: > 0 } || effect.m_endMode != 0)
            {
                int Index(string field) => effect.m_variableBindingSet?.m_bindings
                    .FirstOrDefault(b => b.m_memberPath == field)?.m_variableIndex ?? -1;
                var input = new EffectTiming(variables, Index("duration"), Index("toGeneratorStartTimeFraction"),
                    effect.m_duration, effect.m_toGeneratorStartTimeFraction, effect.m_endMode);
                input.Copy();
                fade = fade with { Seconds = input.Value, StartFraction = input.Fraction, Live = input };
            }
            active.Add(new(e, candidate.Returning, Current.m_stateId, fade));
        }
        if (e.m_transition == null || !Has(e, FLAG_DELAY_STATE_CHANGE))
            Enter(states[e.m_toStateId], candidate.Returning, cascade: e.m_transition != null);
        changed = true;
        return e;
    }

    private void Retire(int count)
    {
        if (count == 0) return;
        var last = active[count - 1];
        if (count < active.Count) active[count].Source = last.Edge.m_toStateId;
        else if (Has(last.Edge, FLAG_DELAY_STATE_CHANGE)) Enter(states[last.Edge.m_toStateId], last.Returning);
        for (int i = 0; i < count; i++) active[i].Generator?.Retire();
        active.RemoveRange(0, count);
        changed = true;
    }

    /// <summary>Advance by one step. A newly initiated delayed edge starts at age zero.</summary>
    public Edge? Update(float dt)
    {
        if (active.Any(p => p.Generator != null || p.Fade?.Timing == Timing.Markers))
            throw new NotSupportedException("A synchronized effect requires MachinePlayer clock propagation.");
        return Update(dt, []);
    }

    internal Edge? Update(float dt, ReadOnlySpan<float> effectSteps, bool reenter = false, int? entryId = null)
    {
        if (!float.IsFinite(dt) || dt < 0) throw new ArgumentOutOfRangeException(nameof(dt));
        TimeInState += dt;
        Span<ActiveEffect> effects = stackalloc ActiveEffect[active.Count];
        for (int i = 0; i < active.Count; i++)
        {
            var p = active[i];
            int target = p.Edge.m_toStateId;
            if (p.Generator is { } generator)
            {
                // AF88C0 asks slot +E0 after B1C9B0 updated the live record.
                effects[i] = new(target, generator.Done);
                continue;
            }
            float effectStep = effectSteps.IsEmpty ? dt : effectSteps[i];
            // B1C0DA decrements the previous publication. B1BA56 tests it
            // before B1C1E9 installs the newly copied duration minus age.
            float remaining = p.Fade!.Remaining(p.Age) - effectStep;
            p.Fade.Live?.Copy();
            p.Age += effectStep;
            bool shared = i == 0 && ReferenceEquals(Playback(states[p.Source]), Playback(states[target]));
            effects[i] = new(target, shared || remaining <= 0);
        }
        Retire(MotionPlayer.RetiredPrefix(effects));
        Edge? started = reenter ? Reenter(entryId) : null;
        if (started == null && pending.FirstOrDefault(c => c.Ready) is { } next)
        {
            pending.Clear();
            started = Start(next);
        }
        if (changed) notifications.Notify(machine.m_eventToSendWhenStateOrTransitionChanges);
        changed = false;
        Publish(ModifierPass.Update);
        return started;
    }
}
