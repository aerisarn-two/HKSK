using HKSK.Behavior;
using HKSK.Cache;
using HKSK.Simulation;
using HKX2;

namespace HKSK.Engine;

/// <summary>A generator the graph is evaluating, and how it was reached.</summary>
/// <param name="Generator">The generator itself.</param>
/// <param name="Weight">Its weight within its parent blend, or 1 when nothing blends it.</param>
/// <param name="Depth">How far below the root it sits.</param>
/// <param name="Motion">
/// Its share of the character's <em>movement</em>, which is not its share of the
/// pose. A blend mixes root motion over <c>weight * worldFromModelWeight</c>, and
/// that second field is a plain flag in practice -- across the 49 projects it is 1
/// on 7584 children and 0 on 668, never anything else. A child at 0 contributes
/// how the character looks and nothing to where it goes.
/// </param>
public readonly record struct ActiveNode(
    hkbGenerator Generator, float Weight, int Depth, float Motion = 1f)
{
    /// <summary>The generator's own name.</summary>
    public string? Name => Generator.m_name;

    public override string ToString() =>
        $"{new string(' ', Depth * 2)}{Generator.GetType().Name} '{Name}' x{Weight:0.###}";
}

/// <summary>What a graph selected, and the variables it read to get there.</summary>
/// <param name="Active">The generators being evaluated, the root first.</param>
/// <param name="Variables">Each behaviour file's own table, keyed by file.</param>
/// <param name="Walk">
/// The visit the nodes came from. It is carried because a project read twice gives
/// two sets of objects: asking a <em>different</em> walk where one of these nodes
/// lives returns nothing, silently, and anything filtering on that finds none.
/// </param>
public readonly record struct Evaluation(
    IReadOnlyList<ActiveNode> Active,
    IReadOnlyDictionary<string, Variables> Variables,
    ProjectWalk? Walk = null);

/// <summary>
/// Which generators a graph is evaluating, given its variables.
/// </summary>
/// <remarks>
/// <para>
/// This is the selection half of the engine and deliberately not the pose half:
/// which state a machine sits in and which arm of a blend carries weight decide
/// which animation the game samples, and nothing downstream of that -- the pose,
/// the ragdoll, the IK -- feeds back into the choice. See
/// <c>docs/behavior-engine.md</c> §1.
/// </para>
/// <para>
/// The graph is read at rest: a state machine sits in the state its
/// <c>startStateId</c> names, since no event has been sent. That is the steady
/// state the speed tables describe, not a transition.
/// </para>
/// </remarks>
public static class ActiveGenerators
{
    // AD03A0 traverses the generator edge of each modifier wrapper.
    // Keep the path when the temporal player also needs its modifiers.
    internal static hkbGenerator? Unwrap(hkbGenerator? node, Stack<hkbModifierGenerator>? chain = null)
    {
        HashSet<hkbModifierGenerator>? seen = null;
        while (node is hkbModifierGenerator wrapper)
        {
            if (wrapper.m_generator is hkbModifierGenerator &&
                !(seen ??= new(ReferenceEqualityComparer.Instance)).Add(wrapper))
                throw new InvalidDataException($"Cyclic generator chain on {wrapper.m_name}.");
            chain?.Push(wrapper);
            node = wrapper.m_generator;
        }
        return node;
    }

    private static bool FixedPair(hkbBlenderGenerator pair) =>
        pair.GetType() == typeof(hkbBlenderGenerator) && pair.m_children.Count == 2 &&
        !pair.m_subtractLastChild && pair.m_variableBindingSet == null &&
        ((BlenderFlags)pair.m_flags, pair.m_indexOfSyncMasterChild) is
            (BlenderFlags.None, -1) or (BlenderFlags.Synchronize, -1 or 0 or 1) &&
        pair.m_children.All(c => c.m_weight == 1);

    internal static bool IndependentPair(hkbGenerator? node) =>
        node is hkbBlenderGenerator { m_flags: (short)BlenderFlags.None } pair && FixedPair(pair) &&
        pair.m_children.All(c => c.m_variableBindingSet is null or { m_bindings: [{ m_memberPath: "boneWeights" }] });

    internal static bool MixedMachinePair(hkbGenerator? node) =>
        node is hkbBlenderGenerator pair && IndependentPair(pair) &&
        pair.m_children.All(c => c.m_variableBindingSet == null) &&
        pair.m_children.Count(c => c.m_generator is hkbStateMachine) == 1 &&
        pair.m_children.Any(c => c.m_generator is hkbClipGenerator { m_variableBindingSet: null } clip &&
            (ClipMode)clip.m_mode is ClipMode.SinglePlay or ClipMode.Looping);

    // Independent descriptor edges preserve their own step, mask and
    // world weight. A nested state lookup visits them in saved order.
    private static bool IndependentSlots(hkbBlenderGenerator b) =>
        b.GetType() == typeof(hkbBlenderGenerator) &&
        (BlenderFlags)b.m_flags is BlenderFlags.None or BlenderFlags.SmoothWeights or BlenderFlags.KeepActive &&
        b.m_indexOfSyncMasterChild == -1 && !b.m_subtractLastChild;

    private static bool FixedSlot(hkbBlenderGeneratorChild c) => c.m_weight > 0 &&
        c.m_variableBindingSet?.m_bindings.All(x => x.m_memberPath != "weight") != false;

    internal static bool FixedSlots(hkbBlenderGenerator b) => IndependentSlots(b) && b.m_children.All(FixedSlot);

    // Clip membership may change without retiring a machine on a different
    // edge. KeepActive preserves every slot, even a zero-weight nonmaster.
    // An explicit master supplies the parent clock without synchronizing
    // the other descriptors.
    internal static IEnumerable<hkbStateMachine> FixedMachines(hkbGenerator node, BehaviorLinks? links)
    {
        // A fixed edge can pass through more independent groups. Preserve
        // descriptor order for the last-machine lookup at AD03A0.
        Stack<hkbGenerator?> pending = new();
        HashSet<hkbBlenderGenerator> seen = new(ReferenceEqualityComparer.Instance);
        pending.Push(node);
        while (pending.TryPop(out var next))
        {
            var child = Unwrap(next);
            if (child is hkbBlenderGenerator b)
            {
                bool kept = b.GetType() == typeof(hkbBlenderGenerator) && !b.m_subtractLastChild &&
                    (BlenderFlags)b.m_flags == BlenderFlags.KeepActive;
                if (!kept && !IndependentSlots(b)) continue;
                if (!seen.Add(b)) continue;
                for (int i = b.m_children.Count - 1; i >= 0; i--)
                    if (kept || FixedSlot(b.m_children[i])) pending.Push(b.m_children[i].m_generator);
            }
            else if (child is hkbManualSelectorGenerator selector &&
                selector.m_generators.All(g => g is hkbClipGenerator or hkbStateMachine))
            {
                foreach (var arm in selector.m_generators.OfType<hkbStateMachine>()) yield return arm;
            }
            else if (BehaviorLinks.Machine(child, links) is { } machine) yield return machine;
        }
    }

    // The same attack contributes directly and as the first child of a
    // masked pair. The second child supplies independent locomotion.
    internal static hkbGenerator? SplitBasis(hkbGenerator? node) =>
        node is hkbBlenderGenerator { m_flags: (short)(BlenderFlags.Synchronize | BlenderFlags.Parametric),
            m_indexOfSyncMasterChild: -1, m_subtractLastChild: false,
            m_children: [{ m_generator: var attack, m_variableBindingSet: null },
                { m_generator: hkbBlenderGenerator pair, m_variableBindingSet: null }] } &&
        attack is hkbClipGenerator or hkbStateMachine &&
        IndependentPair(pair) && pair.m_children[0].m_generator == attack &&
        pair.m_children[1].m_generator is hkbClipGenerator or BSCyclicBlendTransitionGenerator &&
        pair.m_children[1].m_generator != attack ? attack : null;

    internal static bool ParallelMachines(hkbGenerator? node) =>
        node is BSBoneSwitchGenerator { m_pDefaultGenerator: var lower,
            m_ChildrenA: [{ m_pGenerator: var upper }] } &&
        Unwrap(lower) is hkbStateMachine basis && Unwrap(upper) is hkbStateMachine layer &&
        !ReferenceEquals(basis, layer) ||
        node is hkbBlenderGenerator pair && FixedPair(pair) &&
        pair.m_children.All(c => c.m_generator is hkbStateMachine && c.m_variableBindingSet == null);

    // Speed selects between a standing machine and a cyclic ladder of
    // directional machines. Their output bindings can alias the same word.
    internal static hkbStateMachine? DirectionalTarget(hkbGenerator? node)
    {
        const short ladder = (short)(BlenderFlags.Synchronize | BlenderFlags.Parametric);
        const short compass = ladder | (short)BlenderFlags.Cyclic;
        if (node is not hkbBlenderGenerator { m_flags: ladder, m_indexOfSyncMasterChild: -1,
                m_subtractLastChild: false, m_children: [
                    { m_generator: hkbStateMachine standing, m_variableBindingSet: null },
                    { m_generator: hkbBlenderGenerator { m_flags: compass, m_indexOfSyncMasterChild: -1,
                        m_subtractLastChild: false } directions, m_variableBindingSet: null }] } ||
            directions.m_children.Count < 2) return null;
        static bool Direct(hkbStateMachine m) => m.m_wildcardTransitions?.m_transitions.Count is null or 0 &&
            m.m_randomTransitionEventId == -1 && m.m_states.All(s => s.m_generator is hkbClipGenerator &&
                s.m_transitions?.m_transitions.Count is null or 0);
        return Direct(standing) && directions.m_children.All(c => c.m_variableBindingSet == null &&
            c.m_generator is hkbStateMachine { m_states.Count: 1 } arm && Direct(arm))
            ? (hkbStateMachine)directions.m_children[^1].m_generator! : null;
    }

    // AD03A0 writes the lookup again for every saved occurrence, even if
    // ACE720 has already assigned the machine a descriptor. Walk backwards
    // so the first unique machine is the final write, including aliases.
    internal static IEnumerable<hkbStateMachine> SelectedMachines(hkbManualSelectorGenerator selector)
    {
        Stack<hkbGenerator> pending = new();
        HashSet<hkbGenerator> seen = new(ReferenceEqualityComparer.Instance);
        pending.Push(selector);
        while (pending.TryPop(out var node))
        {
            if (!seen.Add(node)) continue;
            if (node is hkbManualSelectorGenerator choices)
            {
                foreach (var child in choices.m_generators)
                    if (child != null) pending.Push(child);
            }
            else if (node is hkbStateMachine machine) yield return machine;
            else if (OverlayBasis(node) is { } basis) pending.Push(basis);
        }
    }

    // Clip-only selector graphs can reuse a selector both on its own
    // and as one side of a switch. FromState checks cycles on descent.
    internal static bool SelectsClips(hkbGenerator? node)
    {
        if (node is not hkbManualSelectorGenerator selector) return false;
        HashSet<hkbGenerator> seen = new(ReferenceEqualityComparer.Instance);
        Stack<hkbGenerator> pending = new();
        pending.Push(selector);
        while (pending.TryPop(out var next))
        {
            if (!seen.Add(next)) continue;
            if (next is hkbManualSelectorGenerator s)
            {
                foreach (var arm in s.m_generators) pending.Push(arm);
            }
            else if (next is BSBoneSwitchGenerator { m_pDefaultGenerator: hkbClipGenerator,
                         m_ChildrenA: [{ m_pGenerator: var arm }] } && arm is hkbClipGenerator or hkbManualSelectorGenerator)
                pending.Push(arm);
            else if (next is not hkbClipGenerator && !SwitchesSelectors(next)) return false;
        }
        return true;
    }

    internal static bool SwitchesSelectors(hkbGenerator? node) =>
        node is BSBoneSwitchGenerator { m_pDefaultGenerator: hkbManualSelectorGenerator basis,
            m_ChildrenA: [{ m_pGenerator: hkbManualSelectorGenerator layer }] } &&
        basis.m_generators.All(g => g is hkbClipGenerator) && layer.m_generators.All(g => g is hkbClipGenerator);

    internal static hkbStateMachine? OverlayBasis(hkbGenerator? node) =>
        node is BSBoneSwitchGenerator { m_pDefaultGenerator: hkbStateMachine basis,
            m_ChildrenA: [{ m_pGenerator: var arm }] } &&
        (arm is hkbClipGenerator || SelectsClips(arm)) ? basis : null;

    // A clip-only blender subtree contributes no state descriptor to
    // AD03A0, even when a sibling selector slot leads to a machine.
    private static bool BlendsClips(hkbBlenderGenerator root)
    {
        HashSet<hkbBlenderGenerator> seen = new(ReferenceEqualityComparer.Instance);
        Stack<hkbBlenderGenerator> pending = new();
        pending.Push(root);
        while (pending.TryPop(out var blend))
        {
            if (!seen.Add(blend)) continue;
            if (blend.GetType() != typeof(hkbBlenderGenerator)) return false;
            foreach (var descriptor in blend.m_children)
                if (descriptor.m_generator is hkbBlenderGenerator child) pending.Push(child);
                else if (descriptor.m_generator is not hkbClipGenerator) return false;
        }
        return true;
    }

    // A selector DAG may expose the same machine through several pose
    // paths. Follow the default edges as well as override descriptors,
    // but never descend into the machine's own states here.
    internal static hkbStateMachine? SingleMachine(hkbGenerator? root)
    {
        HashSet<hkbGenerator> seen = new(ReferenceEqualityComparer.Instance);
        Stack<hkbGenerator?> pending = new();
        pending.Push(root);
        hkbStateMachine? target = null;
        while (pending.TryPop(out var node))
        {
            if (node == null) return null;
            if (!seen.Add(node)) continue;
            switch (node)
            {
                case hkbStateMachine machine:
                    if (target != null && !ReferenceEquals(target, machine)) return null;
                    target = machine;
                    break;
                case hkbManualSelectorGenerator selector:
                    foreach (var child in selector.m_generators) pending.Push(child);
                    break;
                case BSBoneSwitchGenerator bones:
                    pending.Push(bones.m_pDefaultGenerator);
                    foreach (var child in bones.m_ChildrenA) pending.Push(child.m_pGenerator);
                    break;
                case BSOffsetAnimationGenerator offset:
                    pending.Push(offset.m_pDefaultGenerator);
                    break;
                case hkbBlenderGenerator blend when BlendsClips(blend): break;
                case hkbClipGenerator: break;
                default: return null;
            }
        }
        return target;
    }

    // Two descriptors apply different masks to the same machine. The
    // second one is permanently active, even when the first weight is zero.
    internal static hkbStateMachine? RepeatedOverlay(hkbGenerator? node) =>
        node is hkbBlenderGenerator { m_flags: 0, m_indexOfSyncMasterChild: -1, m_subtractLastChild: false,
            m_variableBindingSet: null, m_children: [
                { m_weight: 1, m_variableBindingSet: null, m_generator: var basis },
                { m_generator: hkbStateMachine machine, m_worldFromModelWeight: 0,
                  m_variableBindingSet.m_bindings: [{ m_memberPath: "weight" }] },
                { m_generator: var other, m_weight: 1, m_worldFromModelWeight: 0, m_variableBindingSet: null }] } b &&
        b.GetType() == typeof(hkbBlenderGenerator) && ReferenceEquals(machine, other) &&
        (basis is hkbClipGenerator || IndependentPair(basis) &&
            ((hkbBlenderGenerator)basis!).m_children.All(c => c.m_generator is hkbClipGenerator)) ? machine : null;

    // AD03A0 stores one machine index per state. A second descriptor
    // writes over the first even when the first is the sync master.
    internal static hkbStateMachine? NestedTarget(hkbGenerator? node, BehaviorLinks? links)
    {
        if (node is hkbManualSelectorGenerator or BSBoneSwitchGenerator or BSOffsetAnimationGenerator &&
            SingleMachine(node) is { } single) return single;
        if (node is BSBoneSwitchGenerator bones && ParallelMachines(bones))
            return (hkbStateMachine)Unwrap(bones.m_ChildrenA[0].m_pGenerator)!;
        if (OverlayBasis(node) is { } basis) return basis;
        if (SplitBasis(node) is hkbStateMachine attack) return attack;
        if (DirectionalTarget(node) is { } direction) return direction;
        if (node is hkbBlenderGenerator pair && ParallelMachines(pair))
            return (hkbStateMachine)pair.m_children[1].m_generator!;
        if (node is hkbBlenderGenerator && FixedMachines(node, links).LastOrDefault() is { } last) return last;
        // A clip has no descriptor to overwrite the first arm's entry.
        // BlenderBindings resolves a fixed mask before the first pose.
        if (node is hkbBlenderGenerator blend && FixedPair(blend) &&
            ((BlenderFlags)blend.m_flags == BlenderFlags.None || blend.m_indexOfSyncMasterChild == 0) &&
            blend.m_children is [{ m_generator: var armRoot }, { m_generator: hkbClipGenerator }] &&
            armRoot is hkbStateMachine or hkbModifierGenerator { m_generator: hkbStateMachine,
                m_modifier: BSIsActiveModifier { m_enable: true } } &&
            blend.m_children.All(c => c.m_variableBindingSet is null or { m_bindings: [{ m_memberPath: "boneWeights" }] }))
            return (hkbStateMachine)Unwrap(armRoot)!;
        if (node is hkbManualSelectorGenerator selector)
        {
            if (SelectedMachines(selector).FirstOrDefault() is { } selected) return selected;
            if (selector.m_generators.Distinct().Select(RepeatedOverlay).OfType<hkbStateMachine>().ToArray()
                is [var repeated]) return repeated;
            return null;
        }
        // A clip has no nested state descriptor, regardless of key order.
        // Membership follows the parameter at each active-list rebuild.
        if (node is hkbBlenderGenerator { m_indexOfSyncMasterChild: -1, m_subtractLastChild: false } weighted &&
            (BlenderFlags)weighted.m_flags is BlenderFlags.Parametric or (BlenderFlags.Parametric | BlenderFlags.Cyclic) &&
            weighted.m_children.All(c => c.m_generator is hkbClipGenerator or hkbStateMachine) &&
            weighted.m_children.Select(c => c.m_generator).OfType<hkbStateMachine>().ToArray() is [var armMachine])
            return armMachine;
        HashSet<hkbBlenderGenerator> seen = new(ReferenceEqualityComparer.Instance);
        while (Unwrap(node) is hkbBlenderGenerator
               { m_flags: (short)BlenderFlags.Parametric, m_indexOfSyncMasterChild: -1, m_children: [var first, ..] } group)
        {
            if (!seen.Add(group)) throw new InvalidDataException($"Cyclic blender on {group.m_name}.");
            node = first.m_generator;
        }
        return BehaviorLinks.Machine(node, links);
    }

    /// <summary>Every generator active below one, the root itself first.</summary>
    /// <remarks>
    /// <strong>Variable indices are per file.</strong> Each behaviour packfile
    /// carries its own <c>hkbBehaviorGraphData</c>, so a binding's
    /// <c>variableIndex</c> only means anything against the table of the file the
    /// bound node lives in. Resolving a referenced file's bindings against the
    /// root's table reads a different variable entirely -- on the humanoids it
    /// turned <c>startStateId</c> into <c>fSpeedMin</c>.
    /// </remarks>
    public static IReadOnlyList<ActiveNode> Under(hkbGenerator root, ProjectWalk walk) =>
        Evaluate(root, walk).Active;

    /// <summary>Evaluates a project from its packfile, character properties and all.</summary>
    public static Evaluation Of(
        string projectHkx, Action<IReadOnlyDictionary<string, Variables>>? drive = null,
        Events? events = null, SpeedProjectBlock? speeds = null)
    {
        ProjectWalk walk = ProjectWalk.Of(projectHkx);
        hkbBehaviorGraph graph = walk.Steps
            .Select(step => step.Node).OfType<hkbBehaviorGraph>().First();

        return Evaluate(graph, walk, drive, Properties.OfProject(projectHkx), events, speeds);
    }

    /// <summary>
    /// Evaluates a project's graph, optionally setting variables first, and returns
    /// both what it selected and the tables it read.
    /// </summary>
    /// <param name="drive">
    /// Called once with every file's variable table before evaluation, so a caller
    /// can put the character in a situation -- moving, blocking, swimming -- rather
    /// than only see it at rest.
    /// </param>
    public static Evaluation Evaluate(
        hkbGenerator root, ProjectWalk walk,
        Action<IReadOnlyDictionary<string, Variables>>? drive = null,
        Properties? characterProperties = null,
        Events? events = null, SpeedProjectBlock? speeds = null, bool finishClips = true)
    {
        Dictionary<string, Variables> tables = new(StringComparer.OrdinalIgnoreCase);
        VariableSpace space = new();

        foreach (ProjectStep step in walk.Steps)
            if (step.Node is hkbBehaviorGraph graph && !tables.ContainsKey(step.File))
                tables[step.File] = Variables.Of(graph, space);

        // A shared behaviour file is specialised by the character file, not by the
        // graph: the per-creature modifier lists are picked by character properties.
        Properties properties = characterProperties ?? Properties.Empty;

        Variables fallback = root is hkbBehaviorGraph top ? Variables.Of(top) : Variables.Empty;
        drive?.Invoke(tables);

        // The caller's own set is left alone: the run adds to its copy.
        Events raised = Events.Of([.. (events ?? Events.None).Names]);
        Tables reading = new(fallback, walk, tables, properties, raised, speeds);

        // Modifiers write variables and variables decide what the machines below
        // select, so one pass is not enough: run until the selection stops moving.
        // Four is well past what any shipped graph needs; the runtime reaches the
        // same place by running the modifier pass every frame.
        IReadOnlyList<ActiveNode> active = [];
        for (int pass = 0; pass < 4; pass++)
        {
            Trace trace = Run(root, reading);
            if (Same(active, trace.Active)) return new Evaluation(trace.Active, tables, walk);

            active = trace.Active;
            Settle(trace, reading);

            // A graph read at rest has played its clips to the end, and their end
            // triggers have fired. A caller reading a passing state -- an attack,
            // whose own clip raises attackStop -- asks for the moment before.
            if (finishClips) Finished(trace.Active, walk, tables, raised);
        }

        return new Evaluation(active, tables, walk);
    }

    /// <summary>
    /// Raises the end-of-clip triggers of the clips a pass landed on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A graph is read at rest, and a clip that has been playing has reached its
    /// end -- so a trigger the author placed there has fired. Only those are
    /// raised: <c>m_relativeToEndOfClip</c> says the event belongs to the clip
    /// finishing rather than to a moment inside it, which is what a footstep or a
    /// hit frame is.
    /// </para>
    /// <para>
    /// It matters because an intro animation otherwise holds the graph forever.
    /// The player's <c>BleedOut_iStateGen</c> guards a machine that starts in
    /// <c>BleedOut_Transition_State</c>, and the only way out is event 128,
    /// <c>bleedOut_TransInEnd</c>, which <c>BleedOut_TransIn</c> raises at its own
    /// end. Without this the bleedout rests in its transition-in clip and never
    /// reaches the four-way blend that its speed table describes.
    /// </para>
    /// <para>
    /// Event ids are per file, like variable indices, so each clip's triggers are
    /// named against the table of the file the clip lives in.
    /// </para>
    /// </remarks>
    private static void Finished(
        IReadOnlyList<ActiveNode> active, ProjectWalk? walk,
        Dictionary<string, Variables>? tables, Events raised)
    {
        if (walk is null || tables is null) return;

        foreach (ActiveNode node in active)
        {
            if (node.Generator is not hkbClipGenerator clip) continue;
            if (clip.m_triggers?.m_triggers is not { Count: > 0 } triggers) continue;
            if (walk.StepOf(clip) is not { } step) continue;
            if (!tables.TryGetValue(step.File, out Variables? variables)) continue;

            foreach (hkbClipTrigger trigger in triggers)
            {
                // A trigger placed at the clip's end has fired because the clip has
                // been playing; one placed at its start has fired because the clip
                // was entered at all. Both are events the rest position is already
                // past. The ice wraith's Initialize raises InitializeStop this way
                // -- not relative to the end, at local time 0 -- and that event is
                // the only way out of its root machine's start state.
                bool past = trigger.m_relativeToEndOfClip || trigger.m_localTime <= 0f;
                if (!past) continue;
                if (trigger.m_event?.m_id is not { } id) continue;
                if (variables.EventNameOf(id) is { } name) raised.Raise(name);
            }
        }
    }

    /// <summary>What one pass saw.</summary>
    private sealed record Trace(
        List<ActiveNode> Active,
        Dictionary<IHavokObject, int> States,
        List<(hkbModifier Modifier, Variables Variables)> Managers)
    {
        /// <summary>
        /// The state the transition just taken names in the machine below: consumed
        /// by the next machine visited, which starts there instead of its own start.
        /// </summary>
        public int? NestedStart { get; set; }
    }

    private static Trace Run(hkbGenerator root, Tables reading)
    {
        Trace trace = new([], new Dictionary<IHavokObject, int>(ReferenceEqualityComparer.Instance), []);
        Visit(root, 1f, 0, reading, trace, new HashSet<hkbGenerator>(ReferenceEqualityComparer.Instance));

        return trace;
    }

    /// <summary>Applies the state managers, now that the pass knows where each machine is.</summary>
    private static void Settle(Trace trace, Tables reading)
    {
        foreach ((hkbModifier modifier, Variables variables) in trace.Managers)
            foreach ((int variable, int value) in Modifiers.StateWrites(
                         modifier, node => trace.States.TryGetValue(node, out int at) ? at : null))
                if (variable >= 0 && variable < variables.Count)
                    variables.Set(variable, value);
    }

    private static bool Same(IReadOnlyList<ActiveNode> a, IReadOnlyList<ActiveNode> b)
    {
        if (a.Count != b.Count) return false;

        for (int i = 0; i < a.Count; i++)
            if (!ReferenceEquals(a[i].Generator, b[i].Generator)) return false;

        return true;
    }

    /// <summary>Every generator active below one, against a single variable table.</summary>
    /// <remarks>For a graph held in one file, or for a test that supplies its own.</remarks>
    public static IReadOnlyList<ActiveNode> Under(
        hkbGenerator root, Variables variables, ProjectWalk? walk = null) =>
        Walk(root, variables, walk, null);

    private static IReadOnlyList<ActiveNode> Walk(
        hkbGenerator root, Variables fallback, ProjectWalk? walk,
        Dictionary<string, Variables>? tables) =>
        Run(root, new Tables(fallback, walk, tables)).Active;

    /// <summary>Which variable table a node's bindings are read against.</summary>
    private readonly record struct Tables(
        Variables Fallback, ProjectWalk? Walk, Dictionary<string, Variables>? ByFile,
        Properties? Properties = null, Events? Events = null, SpeedProjectBlock? Speeds = null)
    {
        public Variables For(IHavokObject node)
        {
            if (ByFile is null || Walk is null) return Fallback;

            ProjectStep? step = Walk.StepOf(node);
            return step is not null && ByFile.TryGetValue(step.Value.File, out Variables? table)
                ? table
                : Fallback;
        }
    }

    private static void Visit(
        hkbGenerator? node, float weight, int depth, Tables tables,
        Trace trace, HashSet<hkbGenerator> seen, float motion = 1f)
    {
        if (node is null || weight <= 0f || depth > 64 || !seen.Add(node)) return;

        List<ActiveNode> found = trace.Active;
        found.Add(new ActiveNode(node, weight, depth, motion));
        Variables variables = tables.For(node);
        Properties? properties = tables.Properties;
        ProjectWalk? walk = tables.Walk;

        switch (node)
        {
            case hkbBehaviorGraph graph:
                Visit(graph.m_rootGenerator, weight, depth + 1, tables, trace, seen, motion);
                break;

            case hkbStateMachine machine:
            {
                int? from = trace.NestedStart is { } named && Find(machine, named) is not null ? named : null;
                trace.NestedStart = null;

                int? at = StateIdOf(machine, variables, tables.Events, properties, from, out int? nested);
                if (at is not null) trace.States[machine] = at.Value;

                trace.NestedStart = nested;
                Visit(Find(machine, at ?? int.MinValue), weight, depth + 1, tables, trace, seen, motion);
                trace.NestedStart = null;
                break;
            }

            case hkbBlenderGenerator blend:
            {
                IList<hkbBlenderGeneratorChild> children = blend.m_children ?? [];
                float[] shares = Shares(blend, children, variables, properties);
                float[] moving = Moving(children, shares, variables, properties);

                for (int i = 0; i < children.Count; i++)
                    Visit(children[i].m_generator, weight * shares[i], depth + 1, tables, trace, seen,
                        motion * moving[i]);

                break;
            }

            case hkbModifierGenerator wrapper:
                // Steady-state variable resolution only. Native pose generation
                // copies the child output BEFORE applying the modifier (B03D40).
                Modifiers.Apply(
                    wrapper.m_modifier, variables, properties, tables.Events, tables.Speeds);
                if (wrapper.m_modifier is { } modifier) trace.Managers.Add((modifier, variables));

                Visit(wrapper.m_generator, weight, depth + 1, tables, trace, seen, motion);
                break;

            case hkbManualSelectorGenerator selector:
            {
                if (selector.m_generators is not { Count: > 0 } arms) break;
                int pick = ManualSelection.Read(selector, variables, properties).Current;
                Visit(arms[pick], weight, depth + 1, tables, trace, seen, motion);

                break;
            }

            case BSiStateTaggingGenerator tagging:
                // It tags the subtree it guards: iState holds its value from here down.
                // Which variable is not stored anywhere, so it is the one named iState.
                variables.Set("iState", tagging.m_iStateToSetAs);
                Visit(tagging.m_pDefaultGenerator, weight, depth + 1, tables, trace, seen, motion);
                break;

            case BSCyclicBlendTransitionGenerator cyclic:
                Visit(cyclic.m_pBlenderGenerator, weight, depth + 1, tables, trace, seen, motion);
                break;

            case BSBoneSwitchGenerator bones:
                Visit(bones.m_pDefaultGenerator, weight, depth + 1, tables, trace, seen, motion);
                // 65237 keeps the pose weight but only the default drives movement.
                foreach (BSBoneSwitchGeneratorBoneData data in bones.m_ChildrenA ?? [])
                    Visit(data.m_pGenerator, weight, depth + 1, tables, trace, seen, 0);

                break;

            case hkbBehaviorReferenceGenerator reference when walk is not null:
                Visit(Referenced(reference, walk), weight, depth + 1, tables, trace, seen, motion);
                break;

            // The offset generator plays its default generator and adds a bone offset
            // clip on top. The player's whole third-person tree hangs below one, so
            // treating it as a leaf left that tree unvisited.
            case BSOffsetAnimationGenerator offset:
                Visit(offset.m_pDefaultGenerator, weight, depth + 1, tables, trace, seen, motion);
                break;

            // hkbClipGenerator, BSSynchronizedClipGenerator and hkbReferencePoseGenerator
            // are leaves: they sample, they do not select.
        }

        seen.Remove(node);
    }

    /// <summary>
    /// How much of each child a blend takes, which is what decides which animation
    /// is sampled and therefore how fast the creature travels.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A <strong>parametric</strong> blend -- <c>FLAG_PARAMETRIC_BLEND</c> -- does
    /// not mix all its children. Each child's weight is a position on an axis, and
    /// <c>blendParameter</c> picks the two it falls between, so only those two are
    /// live. That is the shape the speed tables record: a ladder of clips indexed
    /// by speed.
    /// </para>
    /// <para>
    /// An ordinary blend mixes every child, normalised so the weights sum to one.
    /// </para>
    /// </remarks>
    private static float[] Shares(
        hkbBlenderGenerator blend, IList<hkbBlenderGeneratorChild> children,
        Variables variables, Properties? properties)
    {
        float[] shares = new float[children.Count];
        if (children.Count == 0) return shares;

        float[] weights = new float[children.Count];
        for (int i = 0; i < children.Count; i++)
            weights[i] = Bindings.RealOf(
                children[i], "weight", children[i].m_weight, variables, properties);

        var flags = (BlenderFlags)blend.m_flags;
        if ((flags & BlenderFlags.Parametric) == 0)
        {
            for (int i = 0; i < weights.Length; i++)
                weights[i] = GeneratorBlend.Weight(weights[i], (flags & BlenderFlags.SmoothWeights) != 0);
            float total = weights.Sum();
            for (int i = 0; i < shares.Length; i++)
                shares[i] = total > 0f ? weights[i] / total : 0f;

            return shares;
        }

        float at = Bindings.RealOf(blend, "blendParameter", blend.m_blendParameter, variables, properties);
        return (flags & BlenderFlags.Cyclic) == 0
            ? GeneratorBlend.Parametric(weights, at)
            : GeneratorBlend.Parametric(weights, at, blend.m_minCyclicBlendParameter, blend.m_maxCyclicBlendParameter);
    }

    /// <summary>
    /// How a blend divides the character's movement, as against its pose.
    /// </summary>
    /// <remarks>
    /// Root motion is mixed over <c>weight * worldFromModelWeight</c> and
    /// renormalised, so a child flagged out of the world-from-model blend does not
    /// dilute the others -- while one flagged in, carrying an animation that stands
    /// still, does. That is why the daedra travels at half the speed its ladder
    /// delivers: its locomotion is mixed half and half with an idle that is in the
    /// blend and goes nowhere.
    /// </remarks>
    private static float[] Moving(IList<hkbBlenderGeneratorChild> children, float[] shares,
        Variables variables, Properties? properties)
    {
        float[] moving = new float[shares.Length];
        float total = 0f;

        for (int i = 0; i < shares.Length; i++)
        {
            moving[i] = shares[i] * Bindings.RealOf(children[i], "worldFromModelWeight",
                children[i].m_worldFromModelWeight, variables, properties);
            total += moving[i];
        }

        if (total <= 0f) return moving;

        for (int i = 0; i < moving.Length; i++) moving[i] /= total;

        return moving;
    }

    /// <summary>The generator of the state a machine rests in.</summary>
    /// <remarks>
    /// Three things can name the state, and they are checked in the order the
    /// runtime resolves them: a variable bound to <c>startStateId</c>, the
    /// <c>syncVariableIndex</c> field -- which is an index, not a binding -- and
    /// otherwise the stored <c>startStateId</c>.
    /// </remarks>
    public static hkbGenerator? StateOf(hkbStateMachine machine, Variables variables) =>
        Find(machine, StateIdOf(machine, variables) ?? int.MinValue);

    /// <summary>The id of the state a machine rests in, or null when none matches.</summary>
    public static int? StateIdOf(
        hkbStateMachine machine, Variables variables, Events? events = null,
        Properties? properties = null) =>
        StateIdOf(machine, variables, events, properties, null, out _);

    /// <summary>
    /// As above, starting from <paramref name="named"/> when a transition above
    /// named a nested state, and reporting the nested state the settling transition
    /// names in turn.
    /// </summary>
    public static int? StateIdOf(
        hkbStateMachine machine, Variables variables, Events? events,
        Properties? properties, int? named, out int? nested)
    {
        nested = null;
        int wanted = named ?? Bindings.IntOf(machine, "startStateId", machine.m_startStateId, variables);

        // The sync variable is consulted only in that mode; otherwise the field is
        // set but unused, and reading it picks an arbitrary state. When it names no
        // state -- which is what the initial values give on the vampire brute -- the
        // machine falls back to its own startStateId rather than to nothing.
        int sync = machine.m_syncVariableIndex;
        if (named is null &&
            (StartStateMode)machine.m_startStateMode == StartStateMode.START_STATE_MODE_SYNC &&
            sync >= 0 && sync < variables.Count)
        {
            int synced = variables.AsInt(sync);
            if (Find(machine, synced) is not null) wanted = synced;
        }

        if (Find(machine, wanted) is null) return null;

        // Whatever the machine starts in, a raised event may carry it elsewhere.
        return events is null
            ? wanted
            : Transitions.Settle(machine, wanted, events, variables, properties, out nested);
    }

    private static hkbGenerator? Find(hkbStateMachine machine, int stateId)
    {
        foreach (hkbStateMachineStateInfo state in machine.m_states ?? [])
            if (state.m_stateId == stateId) return state.m_generator;

        return null;
    }

    /// <summary>The graph a reference generator names, resolved through the visit.</summary>
    /// <remarks>
    /// A reference stores a path and leaves the pointer ignored, so the target is
    /// whatever <see cref="ProjectVisitor"/> opened for it: the file's root
    /// container, whose behaviour graph is the entry point.
    /// </remarks>
    private static hkbGenerator? Referenced(hkbBehaviorReferenceGenerator reference, ProjectWalk walk)
    {
        foreach (ProjectStep step in walk.Steps)
            if (ReferenceEquals(step.Parent, reference) && step.Node is hkRootLevelContainer container)
                foreach (hkRootLevelContainerNamedVariant variant in container.m_namedVariants ?? [])
                    if (variant.m_variant is hkbBehaviorGraph graph)
                        return graph;

        return null;
    }
}
