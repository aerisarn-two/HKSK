using HKSK.Simulation;
using HKX2;

namespace HKSK.Engine;

/// <summary>Static machine lookup built before activation (ACE720). Indices
/// and parent slots refer to discovery order and state array positions,
/// respectively, not to names, selected branches or authored state IDs.</summary>
public sealed class MachineDescriptors
{
    public sealed class Descriptor
    {
        private readonly Descriptor?[] targets;
        private readonly Dictionary<hkbStateMachineStateInfo, int> slots = new(ReferenceEqualityComparer.Instance);
        public hkbStateMachine Machine { get; }
        public int Index { get; }
        public Descriptor? Parent { get; }
        public int ParentSlot { get; }
        public int ParentState => Parent?.Machine.m_states[ParentSlot].m_stateId ?? -1;
        public Descriptor? this[int slot] => targets[slot];
        internal hkbStateMachine? Target(hkbStateMachineStateInfo state) =>
            targets[slots[state]]?.Machine;

        internal Descriptor(hkbStateMachine machine, int index, Descriptor? parent, int slot)
        {
            (Machine, Index, Parent, ParentSlot) = (machine, index, parent, slot);
            targets = new Descriptor?[machine.m_states.Count];
            for (int i = 0; i < targets.Length; i++) slots.TryAdd(machine.m_states[i], i);
        }

        internal void Write(int slot, Descriptor target) => targets[slot] = target;
    }

    private readonly Dictionary<hkbStateMachine, Descriptor> machines = new(ReferenceEqualityComparer.Instance);
    public IReadOnlyList<Descriptor> Ordered { get; }
    public Descriptor this[hkbStateMachine machine] => machines[machine];

    public MachineDescriptors(hkbGenerator root, BehaviorLinks? links = null)
    {
        List<Descriptor> order = [];
        Dictionary<hkbGenerator, Descriptor?> cache = new(ReferenceEqualityComparer.Instance);
        HashSet<hkbGenerator> visiting = new(ReferenceEqualityComparer.Instance);

        Descriptor? Visit(hkbGenerator? node, Descriptor? parent, int slot)
        {
            if (node == null) return null;
            if (cache.TryGetValue(node, out var cached))
            {
                if (cached != null) parent?.Write(slot, cached); // AD04EE
                return cached;
            }
            if (!visiting.Add(node))
            {
                if (node is hkbStateMachine) throw new NotSupportedException($"Recursive state machine {node.m_name}.");
                throw new InvalidDataException($"Cyclic generator at {node.m_name}.");
            }
            System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
            Descriptor? result = null;
            if (node is hkbStateMachine machine)
            {
                result = new(machine, order.Count, parent, slot);
                order.Add(result);
                machines.Add(machine, result);
                parent?.Write(slot, result); // AD079F
                for (int i = 0; i < machine.m_states.Count; i++)
                    Visit(MachineRuntime.Playback(machine.m_states[i]), result, i);
            }
            else
            {
                foreach (var child in Children(node, links))
                {
                    // AD0C90 caches the first success. Keep visiting: every
                    // later success still overwrites the enclosing state.
                    var target = Visit(child, parent, slot);
                    result ??= target;
                }
            }
            visiting.Remove(node);
            cache.Add(node, result);
            return result;
        }

        Visit(root, null, 0);
        Ordered = order.AsReadOnly();
    }

    // Generator edges for descriptor discovery, independent of activation,
    // weights, clocks and modifier enablement. Private clip controls and
    // modifiers cannot introduce a state machine.
    private static IEnumerable<hkbGenerator?> Children(hkbGenerator node, BehaviorLinks? links) => node switch
    {
        hkbModifierGenerator wrapper => [wrapper.m_generator],
        hkbManualSelectorGenerator selector => selector.m_generators,
        hkbBlenderGenerator blend => blend.m_children.Select(c => c.m_generator),
        BSBoneSwitchGenerator bones => bones.m_ChildrenA.Select(c => c.m_pGenerator).Prepend(bones.m_pDefaultGenerator),
        BSOffsetAnimationGenerator offset => [offset.m_pDefaultGenerator],
        BSCyclicBlendTransitionGenerator cyclic => [cyclic.m_pBlenderGenerator],
        BSiStateTaggingGenerator tag => [tag.m_pDefaultGenerator],
        hkbBehaviorReferenceGenerator reference => [links?.ReferencedRoot(reference)],
        hkbBehaviorGraph graph => [graph.m_rootGenerator],
        _ => []
    };
}
