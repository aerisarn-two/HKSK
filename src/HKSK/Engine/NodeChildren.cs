using HKSK.Simulation;
using HKX2;

namespace HKSK.Engine;

[Flags]
public enum ChildFlags
{
    All = 0, Active = 1, GeneratorsOnly = 2, SkipReferences = 4
}

public enum GeneratorEffectStage : byte { BlendIn, Playing, BlendOut }

/// <summary>Runtime inputs to child enumeration. Slot is an array position,
/// not a state ID. Weights have already been resolved by the blender.</summary>
public readonly record struct ChildSelection(int Slot = 0, float[]? Weights = null,
    hkbTransitionEffect? Effect = null, hkbGenerator? Frozen = null,
    bool? Enabled = null, bool? GateOpen = null, bool PrivateClone = false, bool Installed = false,
    hkbGenerator? Source = null, hkbGenerator? Destination = null,
    TransitionEvents DefaultEvents = TransitionEvents.Default,
    GeneratorEffectStage Stage = GeneratorEffectStage.BlendIn, bool ResetDestination = false);

/// <summary>One incoming edge. Repeated children retain their individual
/// descriptor slots and synchronization bits.</summary>
public readonly record struct ChildEdge(int Slot, hkbNode? Node, bool Synchronized = false, bool Suppressed = false,
    bool Reset = false, bool ZeroDelta = false)
{
    public hkbGenerator? Generator => Node as hkbGenerator;
}

/// <summary>Havok node slot 9. Slot 8 supplies a capacity hint, not the
/// result length (AD2140 returns two even for terminal nodes).</summary>
public static class NodeChildren
{
    // C44D70 installs a listener and replaces a direct state tag. Never
    // modify the serialized state shared by multiple players.
    internal static hkbGenerator? State(hkbStateMachineStateInfo state) =>
        state.m_generator is BSiStateTaggingGenerator tag ? tag.m_pDefaultGenerator : state.m_generator;

    internal static (bool From, bool To) EventMask(TransitionEvents events, TransitionEvents project, bool same) =>
        (same ? TransitionEvents.Both : events == TransitionEvents.Default ? project : events) switch
        {
            TransitionEvents.IgnoreFrom => (false, true),
            TransitionEvents.IgnoreTo => (true, false),
            TransitionEvents.Default or TransitionEvents.Both => (true, true),
            _ => throw new ArgumentOutOfRangeException(nameof(project))
        };

    internal static IEnumerable<ChildEdge> Blend(hkbBlenderGenerator? blend, int count,
        BlenderFlags flags, int master, float[]? weights)
    {
        bool keep = (flags & BlenderFlags.KeepActive) != 0;
        bool sync = weights != null && (flags & BlenderFlags.Synchronize) != 0;
        if (weights != null && weights.Length != count)
            throw new ArgumentException("Expected one resolved weight per descriptor.");
        for (int i = 0; i < count; i++)
            if (weights == null || keep || i == master || weights[i] != 0)
                yield return new(i, blend?.m_children[i].m_generator, sync || i == master);
    }

    /// <summary>Enumerate in native order, after the caller has applied
    /// input bindings and activation. Supply the linked file for a reference.
    /// An active machine exposes its newest effect instead of the state.</summary>
    public static IEnumerable<ChildEdge> Enumerate(hkbNode node, ChildFlags flags,
        ChildSelection selection = default, hkbBehaviorGraph? linked = null)
    {
        bool active = (flags & ChildFlags.Active) != 0;
        bool modifiers = (flags & ChildFlags.GeneratorsOnly) == 0;
        switch (node)
        {
            case hkbStateMachine machine: // AF2AA0 -> AF8C70
                hkbGenerator? Child(hkbStateMachineStateInfo state) => selection.Installed ? State(state) : state.m_generator;
                if (active)
                {
                    yield return new(selection.Slot, selection.Effect ?? Child(machine.m_states[selection.Slot]), true);
                    break;
                }
                int slot = 0;
                foreach (var state in machine.m_states) yield return new(slot++, Child(state));
                foreach (var state in machine.m_states)
                    foreach (var edge in state.m_transitions?.m_transitions ?? [])
                        if (edge.m_transition != null) yield return new(slot++, edge.m_transition);
                foreach (var edge in machine.m_wildcardTransitions?.m_transitions ?? [])
                    if (edge.m_transition != null) yield return new(slot++, edge.m_transition);
                break;
            case hkbGeneratorTransitionEffect effect: // B1CAE0
                if (!active)
                {
                    yield return new(0, effect.m_transitionGenerator);
                    break;
                }
                var mask = EventMask((TransitionEvents)effect.m_eventMode, selection.DefaultEvents, false);
                var destination = selection.Destination ?? throw new ArgumentException("Supply the live destination.");
                if (selection.Stage == GeneratorEffectStage.BlendOut)
                {
                    yield return new(0, destination, Suppressed: !mask.To, Reset: selection.ResetDestination);
                    yield return new(1, effect.m_transitionGenerator, Suppressed: !mask.From);
                    break;
                }
                int index = 0;
                if (selection.Stage == GeneratorEffectStage.BlendIn)
                    yield return new(index++, selection.Source ?? throw new ArgumentException("Supply the live source."),
                        Suppressed: !mask.From);
                else if (selection.Stage != GeneratorEffectStage.Playing)
                    throw new ArgumentOutOfRangeException(nameof(selection));
                yield return new(index++, effect.m_transitionGenerator);
                yield return new(index, destination, ZeroDelta: true); // B1CCF5 -> AF154A -> AD0F92
                break;
            case hkbBlendingTransitionEffect transition when active: // B1B7F0
                if (selection.Source == null || selection.Destination == null)
                    throw new ArgumentException("Supply both live effect endpoints.");
                bool same = ReferenceEquals(selection.Source, selection.Destination);
                bool synchronized = !same && ((FlagBits)transition.m_flags & FlagBits.FLAG_SYNC) != 0;
                var (from, to) = EventMask((TransitionEvents)transition.m_eventMode, selection.DefaultEvents, same);
                yield return new(0, selection.Destination, synchronized, !to, selection.ResetDestination);
                if (!same) yield return new(1, selection.Source, synchronized, !from);
                break;
            case hkbTransitionEffect when active:
                throw new NotSupportedException($"Unsupported active effect: {node.GetType().Name}.");
            case hkbManualSelectorGenerator selector: // B03600
                if (active) yield return new(selection.Slot, selector.m_generators[selection.Slot]);
                else for (int i = 0; i < selector.m_generators.Count; i++)
                    yield return new(i, selector.m_generators[i]);
                break;
            case hkbBlenderGenerator blend: // B01BB0, including pose matchers
                if (active && selection.Weights == null)
                    throw new ArgumentException("Supply resolved blender weights for active enumeration.");
                foreach (var child in Blend(blend, blend.m_children.Count, (BlenderFlags)blend.m_flags,
                    blend.m_indexOfSyncMasterChild, active ? selection.Weights : null)) yield return child;
                break;
            case hkbModifierGenerator wrapper: // B03BB0
                yield return new(0, wrapper.m_generator, active);
                if (modifiers && wrapper.m_modifier != null) yield return new(1, wrapper.m_modifier);
                break;
            case hkbModifierList list when modifiers && (!active || (selection.Enabled ?? list.m_enable)):
                for (int i = 0; i < list.m_modifiers.Count; i++) yield return new(i, list.m_modifiers[i]);
                break;
            case hkbEventDrivenModifier gate when modifiers:
                if (!active || (selection.Enabled ?? gate.m_enable) && (selection.GateOpen ?? gate.m_activeByDefault))
                    yield return new(0, gate.m_modifier);
                break;
            case BSBoneSwitchGenerator bones:
                int first = 0;
                if (bones.m_pDefaultGenerator != null) yield return new(first++, bones.m_pDefaultGenerator);
                foreach (var arm in bones.m_ChildrenA) yield return new(first++, arm.m_pGenerator);
                break;
            case BSOffsetAnimationGenerator offset: // BB5530
                yield return new(0, offset.m_pDefaultGenerator, true);
                if (!active && !selection.PrivateClone) yield return new(1, offset.m_pOffsetClipGenerator);
                break;
            case BSSynchronizedClipGenerator sync when !active && !selection.PrivateClone: // BB1130
                yield return new(0, sync.m_pClipGenerator);
                break;
            case BSCyclicBlendTransitionGenerator cyclic:
                if (cyclic.m_pBlenderGenerator != null) yield return new(0, cyclic.m_pBlenderGenerator, active);
                if (selection.Frozen != null) yield return new(1, selection.Frozen, active);
                break;
            case BSiStateTaggingGenerator tag when tag.m_pDefaultGenerator != null:
                yield return new(0, tag.m_pDefaultGenerator, true);
                break;
            case hkbBehaviorReferenceGenerator when linked != null && (flags & ChildFlags.SkipReferences) == 0:
                yield return new(0, linked, active);
                break;
            case hkbBehaviorGraph graph:
                yield return new(0, graph.m_rootGenerator, active);
                break;
        }
    }
}
