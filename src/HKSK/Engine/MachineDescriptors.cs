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
        /// <summary>Current state array slot at update entry, before retiring effects.</summary>
        public event Action<int>? UpdatingState;
        internal void Updating(hkbStateMachineStateInfo state) => UpdatingState?.Invoke(slots[state]);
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
    /// <summary>Ordinary clip controls in descriptor descent order. Excludes
    /// private synchronized and offset inputs and transition-only subtrees.</summary>
    public IReadOnlyList<hkbClipGenerator> OrdinaryClips { get; }
    public Descriptor this[hkbStateMachine machine] => machines[machine];

    public MachineDescriptors(hkbGenerator root, BehaviorLinks? links = null)
    {
        List<Descriptor> order = [];
        var discovery = new Discovery(this, links, order);
        discovery.Visit(root, default);
        Ordered = order.AsReadOnly();
        OrdinaryClips = root is hkbClipGenerator clip ? [clip] : discovery.Clips.AsReadOnly();
    }

    private record struct Path(Descriptor? Parent, int Slot, Descriptor? Result = null);

    private sealed class Discovery(MachineDescriptors table, BehaviorLinks? links, List<Descriptor> order)
        : GraphVisitor<hkbGenerator, Path, Descriptor>
    {
        private readonly HashSet<hkbClipGenerator> ordinary = new(ReferenceEqualityComparer.Instance);
        public List<hkbClipGenerator> Clips { get; } = [];

        protected override Descriptor? Cycle(hkbGenerator node) => node is hkbStateMachine
            ? throw new NotSupportedException($"Recursive state machine {node.m_name}.")
            : throw new InvalidDataException($"Cyclic generator at {node.m_name}.");

        protected override void Repeat(Path path, Descriptor? result)
        {
            if (result != null) path.Parent?.Write(path.Slot, result); // AD04EE
        }

        protected override IEnumerable<ChildEdge> Enter(hkbGenerator node, ref Path path)
        {
            var linked = node is hkbBehaviorReferenceGenerator reference ? links?.ReferencedFile(reference) : null;
            var edges = NodeChildren.Enumerate(node, ChildFlags.GeneratorsOnly, new(Installed: true), linked);
            if (node is hkbStateMachine machine)
            {
                var descriptor = new Descriptor(machine, order.Count, path.Parent, path.Slot);
                path.Result = descriptor;
                order.Add(descriptor);
                table.machines.Add(machine, descriptor);
                path.Parent?.Write(path.Slot, descriptor); // AD079F
                // AF2AA0 appends effects. AD07B7 limits descriptor descent
                // to the state prefix, not to the total child count.
                return edges.Take(machine.m_states.Count);
            }
            return edges;
        }

        protected override hkbGenerator? Resolve(hkbGenerator node, Path path, ChildEdge edge, out Path incoming)
        {
            // Classify the incoming edge, not the first visit: a saved child
            // can also appear on a later ordinary path.
            if (edge.Generator is hkbClipGenerator clip && node is not BSSynchronizedClipGenerator &&
                !(node is BSOffsetAnimationGenerator && edge.Slot == 1) && ordinary.Add(clip))
                Clips.Add(clip);
            incoming = node is hkbStateMachine ? new(path.Result, edge.Slot) : new(path.Parent, path.Slot);
            return edge.Generator;
        }

        // AD0C90 retains the first success; later visits still write the parent slot.
        protected override void Connect(ref Path path, Descriptor? child) => path.Result ??= child;
        protected override Descriptor? Finish(hkbGenerator node, Path path) => path.Result;
    }
}
