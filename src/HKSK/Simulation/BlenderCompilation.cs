using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

public sealed partial class BlenderPlayer
{
    // Slot and input bindings belong to the incoming descriptor. Result and
    // Next belong to this visit, including when a child returns by identity.
    private struct CompilePath(BlenderBindings? parent, int slot)
    {
        public readonly BlenderBindings? Parent = parent;
        public readonly int Slot = slot;
        public Node? Result;
        public int Next;
    }

    private sealed class SavedVisit(Func<hkbClipGenerator, MotionClip> resolve, Variables variables)
        : GraphVisitor<hkbGenerator, CompilePath, Node>
    {
        public RagdollInput? Ragdoll;
        public bool SuppliedCandidates;
        public GeneratorEffect? Effect;
        public Properties? Properties;
        public BehaviorLinks? Links;
        public NestedMachine.Factory? Create;
        public hkbStateMachine? Target;
        public int? Entry;
        public bool WithModifiers;
        public Func<hkbClipGenerator, OffsetBinding>? OffsetBinding;
        public SequenceService? Sequences;
        public ClipRates? Rates;
        public SynchronizedService? Synchronized;
        public Queue<GraphEvent>? Queue;
        public Dictionary<BSSynchronizedClipGenerator, SynchronizedProgress>? InPlaceProgress;
        public readonly List<MachineArm> Machines = [];
        private int group, leaf;

        public Branch Compile(hkbGenerator root) => (Branch)Visit(root, new(null, -1))!;

        protected override Node Cycle(hkbGenerator node) =>
            throw new NotSupportedException($"Cyclic generator: {node.m_name}.");

        protected override void Repeat(CompilePath path, Node? result) => result!.SharedPath = true;

        protected override IEnumerable<ChildEdge> Enter(hkbGenerator node, ref CompilePath path)
        {
            // A machine's states enter through its own player, on activation.
            // Neither dormant states nor private animation assets are controls.
            switch (node)
            {
                case hkbGeneratorTransitionEffect when Effect is { } effect && node == effect.Saved:
                    path.Result = new Branch(--group, node.m_name, BlenderFlags.None, -1, 0, 0,
                        new(0, 0, [], [1, 1, 1]), new(node, variables))
                        { Saved = node, Effect = effect, Children = new Node[3] };
                    return [new(0, effect.Source), new(1, effect.Transition), new(2, effect.Destination)];
                case hkbClipGenerator clip:
                    path.Result = new Leaf(leaf++, resolve(clip), path.Parent, path.Slot) { Rates = Rates };
                    return [];
                case hkbStateMachine machine when Create != null:
                    var arm = new MachineArm(--group, machine, Create, ReferenceEquals(machine, Target) ? Entry : null);
                    Machines.Add(arm);
                    path.Result = arm;
                    return [];
                case hkbBehaviorReferenceGenerator reference when Create != null:
                    // AE7110 -> ACC490. The referenced machine changes file
                    // scope on activation, not on the enclosing descriptor.
                    return [new(0, BehaviorLinks.Generator(reference, Links))];
            }

            var edges = NodeChildren.Enumerate(node, ChildFlags.GeneratorsOnly,
                new(PrivateClone: true)).ToArray();
            if (node is BSCyclicBlendTransitionGenerator)
            {
                if (edges is not [{ Generator: hkbBlenderGenerator }])
                    throw new NotSupportedException($"Expected a cyclic blender on {node.m_name}.");
                return edges; // BB3B60 builds its private clone after the live branch.
            }
            var branch = Group(node);
            branch.Children = new Node[edges.Length];
            path.Result = branch;
            return edges;
        }

        private Branch Offset(BSOffsetAnimationGenerator offset)
        {
            // BB5530 exposes the private animation for binding, not playback.
            if (offset.m_pOffsetClipGenerator is not hkbClipGenerator clip)
                throw new NotSupportedException($"Expected an offset clip on {offset.m_name}.");
            var bind = OffsetBinding;
            var load = resolve;
            return new(--group, offset.m_name, BlenderFlags.None, 0, 0, 0,
                new(0, offset.m_fOffsetVariable, [1], [1]), new(offset, variables))
            {
                Saved = offset,
                CreateOffset = () => bind == null
                    ? new(load(clip), offset.m_fOffsetRangeStart, offset.m_fOffsetRangeEnd)
                    : new(bind(clip), offset.m_fOffsetRangeStart, offset.m_fOffsetRangeEnd)
            };
        }

        private Branch Terminal(hkbGenerator node) =>
            new(--group, node.m_name, BlenderFlags.None, -1, 0, 0, new(0, 0, [], []), null) { Saved = node };

        private Branch Group(hkbGenerator node)
        {
            switch (node)
            {
                case hkbReferencePoseGenerator:
                    return Terminal(node);
                case BSOffsetAnimationGenerator offset:
                    return Offset(offset);
                case BSSynchronizedClipGenerator sync:
                    var pose = Terminal(sync);
                    pose.Service = Synchronized;
                    pose.Queue = Queue;
                    if (InPlaceProgress != null && !InPlaceProgress.TryGetValue(sync, out pose.Progress))
                        InPlaceProgress.Add(sync, pose.Progress = new());
                    return pose;
                case BGSGamebryoSequenceGenerator sequence:
                    var service = Sequences;
                    return new(--group, node.m_name, BlenderFlags.None, -1, 0, 0,
                        new(0, sequence.m_fPercent, [], []), new(sequence, variables))
                    {
                        Saved = sequence,
                        CreateSequence = () => new(sequence, service ??
                            throw new NotSupportedException($"Supply a sequence service for {sequence.m_pSequence}."))
                    };
                case hkbModifierGenerator when WithModifiers:
                    return new(--group, node.m_name, BlenderFlags.None, -1, 0, 0,
                        new(0, 0, [1], [1]), null) { Saved = node };
                case BSBoneSwitchGenerator bones:
                    var bindings = new BlenderBindings(bones, variables, Properties);
                    var world = new float[bindings.Masks.Length];
                    world[0] = 1;
                    return new(--group, bones.m_name, BlenderFlags.None, -1, 0, 0,
                        new(0, 0, Enumerable.Repeat(1f, world.Length).ToArray(), world), bindings)
                        { Saved = bones, Switch = true, SkipSwitchUpdate = (bones.m_userData & 1) != 0 };
                case hkbManualSelectorGenerator selector:
                    return new(--group, selector.m_name, BlenderFlags.None, -1, 0, 0,
                        new(0, 0, [], Enumerable.Repeat(1f, selector.m_generators.Count).ToArray()), new(selector, variables))
                        { Selector = selector, Saved = selector };
                case hkbPoseMatchingGenerator match:
                    if (!SuppliedCandidates && Ragdoll == null)
                        throw new NotSupportedException($"Supply ragdoll inputs for {match.m_name}.");
                    if (match.m_flags != 0 || match.m_indexOfSyncMasterChild != -1 || match.m_subtractLastChild ||
                        match.m_variableBindingSet?.m_bindings.Count > 0)
                        throw new NotSupportedException($"Expected an unbound independent matcher on {match.m_name}.");
                    return new(--group, match.m_name, BlenderFlags.None, -1, 0, 0, new(match.m_referencePoseWeightThreshold,
                        0, [], match.m_children.Select(c => c.m_worldFromModelWeight).ToArray()), null)
                    {
                        Matching = match, Saved = match, Bodies = Ragdoll,
                        Masks = match.m_children.Select(c => c.m_boneWeights?.m_boneWeights.ToArray()).ToArray()
                    };
                case hkbBlenderGenerator b:
                    return new(--group, b.m_name, (BlenderFlags)b.m_flags, b.m_indexOfSyncMasterChild,
                        b.m_minCyclicBlendParameter, b.m_maxCyclicBlendParameter,
                        new(b.m_referencePoseWeightThreshold, b.m_blendParameter,
                            b.m_children.Select(c => c.m_weight).ToArray(),
                            b.m_children.Select(c => c.m_worldFromModelWeight).ToArray()),
                        new(b, variables, Properties)) { Saved = b };
                default:
                    throw new NotSupportedException($"Unsupported live generator: {node.m_name} ({node.GetType().Name}).");
            }
        }

        protected override hkbGenerator Resolve(hkbGenerator node, CompilePath path, ChildEdge edge, out CompilePath incoming)
        {
            var child = edge.Generator ?? throw new NotSupportedException($"Missing generator on {node.m_name}.");
            if (node is hkbPoseMatchingGenerator match) ValidateCandidate(match, edge.Slot, child);
            var inputs = (path.Result as Branch)?.Bindings;
            if (node is hkbModifierGenerator or hkbGeneratorTransitionEffect && child is hkbClipGenerator direct)
            {
                inputs = new(direct, variables);
                if (node is hkbGeneratorTransitionEffect && child == Effect!.Destination && inputs.Indices.Any())
                    Effect.DestinationInputs = inputs;
            }
            incoming = new(inputs, node is hkbGeneratorTransitionEffect ? 0 : edge.Slot);
            return child;
        }

        protected override void Connect(ref CompilePath path, Node? child)
        {
            if (path.Result == null) path.Result = child; // reference or cyclic live child
            else ((Branch)path.Result).Children[path.Next++] = child!;
        }

        protected override Node Finish(hkbGenerator node, CompilePath path)
        {
            if (node is BSCyclicBlendTransitionGenerator cyclic)
            {
                var wrapped = CyclicBlend.Wrap(cyclic, variables, (Branch)path.Result!, --group);
                group--; // private compass clone
                return wrapped;
            }
            if (node is hkbPoseMatchingGenerator match)
                PrepareCandidates(match, (Branch)path.Result!);
            else if (node is hkbBlenderGenerator b && path.Parent != null &&
                (BlenderFlags)b.m_flags == (BlenderFlags.Synchronize | BlenderFlags.Parametric) &&
                b.m_indexOfSyncMasterChild == -1 && !b.m_subtractLastChild &&
                b.m_children.All(c => c.m_generator is hkbClipGenerator && c.m_variableBindingSet == null))
                foreach (Leaf child in ((Branch)path.Result!).Children) child.LadderControl = true;
            return path.Result!;
        }

        private void ValidateCandidate(hkbPoseMatchingGenerator match, int slot, hkbGenerator child)
        {
            var descriptor = match.m_children[slot];
            if (descriptor.m_variableBindingSet?.m_bindings.Count > 0 ||
                descriptor.m_boneWeights?.m_variableBindingSet?.m_bindings.Count > 0)
                throw new NotSupportedException($"Expected unbound matcher children on {match.m_name}.");
            void Clip(hkbGenerator? generator)
            {
                if (generator is not hkbClipGenerator clip || clip.m_variableBindingSet?.m_bindings.Count > 0 ||
                    clip.m_mode is not (0 or 1))
                    throw new NotSupportedException($"Expected unbound ordinary clips on {match.m_name}.");
            }
            if (child is not hkbBlenderGenerator b) { Clip(child); return; }
            if (b.GetType() != typeof(hkbBlenderGenerator) || b.m_flags != 0 || b.m_indexOfSyncMasterChild != -1 ||
                b.m_referencePoseWeightThreshold != 0 || b.m_subtractLastChild || b.m_variableBindingSet?.m_bindings.Count > 0 ||
                b.m_children.Any(c => c.m_boneWeights != null))
                throw new NotSupportedException($"Expected a fixed independent candidate blender on {match.m_name}.");
            foreach (var edge in NodeChildren.Enumerate(b, ChildFlags.GeneratorsOnly))
            {
                Clip(edge.Generator);
                var c = b.m_children[edge.Slot];
                if (c.m_variableBindingSet is not { m_bindings.Count: > 0 } set) continue;
                if (SuppliedCandidates || edge.Slot != 1 || b.m_children.Count != 2 || c.m_worldFromModelWeight != 0 ||
                    b.m_children[0].m_weight <= 0 || set.m_indexOfBindingToEnable != -1 ||
                    set.m_bindings is not [{ m_memberPath: "boneWeights", m_bitIndex: -1,
                        m_bindingType: (sbyte)BindingType.BINDING_TYPE_CHARACTER_PROPERTY }])
                    throw new NotSupportedException($"Unsupported candidate descriptor binding on {b.m_name}.");
            }
        }

        private void PrepareCandidates(hkbPoseMatchingGenerator match, Branch matching)
        {
            foreach (var child in matching.Children)
            {
                if (child is Branch group) group.CandidateGroup = true;
                IEnumerable<Leaf> clips = child is Branch b ? b.Children.Cast<Leaf>() : [(Leaf)child];
                foreach (var clip in clips)
                    if (clip.Clip.Reference != null)
                        throw new NotSupportedException($"Expected no embedded motion on {clip.Name}.");
            }
            if (Ragdoll == null) return; // caller supplies isolated match points
            // B04330 builds one temporary graph per descriptor. AFF491
            // skips property copies there; masks apply only to live output.
            matching.Candidates = matching.Children.Select(c =>
            {
                var pose = c is Branch blend
                    ? Ragdoll.Mapper.Candidate(blend.Children.Cast<Leaf>().Select((leaf, i) =>
                        (leaf.Clip, GeneratorBlend.Weight(blend.Inputs.Keys[i], false))).ToArray())
                    : Ragdoll.Mapper.Candidate(((Leaf)c).Clip);
                return MatchPoints.Read(match, pose.Select(t => t.Translation).ToArray());
            }).ToArray();
        }
    }
}
