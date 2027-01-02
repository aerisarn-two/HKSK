using HKSK.Engine;
using HKSK.Havok;
using HKSK.Model;
using HKSK.Simulation;
using HKX2;

internal static class DescriptorProbe
{
    public static IEnumerable<object> Sample(string meshes)
    {
        // Reuse a composite across states and under a different parent.
        // The array index, authored ID, name and object identity disagree.
        for (int seed = 0; seed < 96; seed++)
        {
            var random = new Random(seed);
            hkbStateMachine Machine(params hkbGenerator[] children) => new()
            {
                m_name = "same", m_states = children.Select((child, i) => new hkbStateMachineStateInfo
                    { m_stateId = 100-i, m_generator = child }).ToList()
            };
            hkbGenerator clip = new hkbClipGenerator();
            hkbGenerator a = Machine(clip), b = Machine(clip), c = Machine(a, b);
            hkbGenerator group = new hkbManualSelectorGenerator { m_generators = [clip, a, b] };
            var shared = group;
            for (int i = 0; i < seed % 16; i++)
            {
                var other = new[] { a, b, c, clip, shared }[random.Next(5)];
                (var left, var right) = random.Next(2) == 1 ? (group, other) : (other, group);
                group = random.Next(4) switch
                {
                    0 => new hkbModifierGenerator { m_generator = group },
                    1 => new hkbManualSelectorGenerator { m_generators = [left, right, left] },
                    2 => new BSBoneSwitchGenerator { m_pDefaultGenerator = left, m_ChildrenA = [new() { m_pGenerator = right }] },
                    _ => new hkbBlenderGenerator { m_children = [new() { m_generator = left }, new() { m_generator = right }] }
                };
            }
            var root = Machine(group, Machine(shared, group), shared, c);
            // The effect is visible to slot 9. Its private machine must
            // not acquire a descriptor via AD03A0 (AD07B7).
            var effect = new hkbGeneratorTransitionEffect
            {
                m_transitionGenerator = Machine(clip), m_eventMode = (sbyte)(seed % 4)
            };
            root.m_states[0].m_transitions = new() { m_transitions = [new(), new() { m_transition = effect }] };
            root.m_wildcardTransitions = new() { m_transitions = [new() { m_transition = effect }] };
            yield return Row($"control-{seed}", root, null, _ => null);
        }

        var cache = SkyrimCache.Load(meshes);
        foreach (var entry in cache.AnimationData.Projects.Where(p => p.Block.HasAnimationCache))
        {
            var actor = cache.OpenActor(entry.Stem)!;
            var root = actor.Graph.RootFile!.File.First<hkbBehaviorGraph>()!;
            hkbBehaviorGraph? Resolve(string name) => actor.Graph.Resolve(name)?.File.First<hkbBehaviorGraph>();
            yield return Row(entry.Stem, root.m_rootGenerator!, new(root, Resolve), Resolve);
        }
    }

    // Independent generator projection. The native fixture constructs its
    // own child arrays, walks them through virtual slots 8/9 and compares
    // every descriptor, including all unselected state slots.
    private static object Row(string project, hkbGenerator root, BehaviorLinks? links, Func<string, hkbBehaviorGraph?> resolve)
    {
        Dictionary<hkbGenerator, int> ids = new(ReferenceEqualityComparer.Instance);
        List<object?> nodes = [];
        int Add(hkbGenerator node)
        {
            if (ids.TryGetValue(node, out int id)) return id;
            ids.Add(node, id = nodes.Count);
            nodes.Add(null);
            var linked = node is hkbBehaviorReferenceGenerator reference ? resolve(reference.m_behaviorName) : null;
            IEnumerable<hkbGenerator> edges = node switch
            {
                hkbStateMachine m => m.m_states.Select(s => s.m_generator is BSiStateTaggingGenerator t
                    ? t.m_pDefaultGenerator! : s.m_generator!),
                hkbBehaviorReferenceGenerator => [linked!],
                hkbBehaviorGraph g => [g.m_rootGenerator!],
                hkbModifierGenerator w => [w.m_generator!],
                hkbBlenderGenerator b => b.m_children.Select(c => c.m_generator!),
                hkbManualSelectorGenerator s => s.m_generators,
                BSBoneSwitchGenerator s => [s.m_pDefaultGenerator!, .. s.m_ChildrenA.Select(c => c.m_pGenerator!)],
                BSCyclicBlendTransitionGenerator c => [c.m_pBlenderGenerator!],
                BSOffsetAnimationGenerator o => [o.m_pDefaultGenerator!, o.m_pOffsetClipGenerator!],
                BSSynchronizedClipGenerator s => [s.m_pClipGenerator!],
                hkbGeneratorTransitionEffect e => [e.m_transitionGenerator!],
                hkbClipGenerator or hkbReferencePoseGenerator or hkbBlendingTransitionEffect or
                    BGSGamebryoSequenceGenerator => [],
                _ => throw new NotSupportedException($"{project}: {node.GetType().Name}")
            };
            var children = edges.Select(Add).ToArray();
            var effects = node is hkbStateMachine machine
                ? machine.m_states.Select(s => s.m_transitions).Append(machine.m_wildcardTransitions)
                    .Select(list => (list?.m_transitions ?? []).Select(e => e.m_transition == null ? -1 : Add(e.m_transition)).ToArray())
                    .ToArray() : null;
            int slot = children.Length == 0 ? 0 : id % children.Length;
            var blend = node as hkbBlenderGenerator;
            var weights = blend == null ? null : children.Select((_, i) => (i + id) % 3 == 0 ? 0f : 1f).ToArray();
            var activeEffect = node is hkbStateMachine current && id % 2 == 0
                ? current.m_states.SelectMany(s => s.m_transitions?.m_transitions ?? [])
                    .Select(e => e.m_transition).FirstOrDefault(e => e != null) : null;
            bool crossing = node is BSCyclicBlendTransitionGenerator && id % 2 == 0;
            var frozen = crossing ? new hkbBlenderGenerator() : null;
            var wrapper = node as hkbModifierGenerator;
            var transition = node as hkbTransitionEffect;
            var source = transition == null ? null : new hkbClipGenerator();
            var destination = transition == null ? null : id % 4 == 0 ? source : new hkbClipGenerator();
            var stage = (GeneratorEffectStage)(id % 3);
            var defaultEvents = (TransitionEvents)(1 + id % 3);
            bool reset = transition != null && id % 2 == 0;
            var selection = new ChildSelection(slot, weights, activeEffect, frozen, Installed: true,
                Source: source, Destination: destination, DefaultEvents: defaultEvents, Stage: stage,
                ResetDestination: reset && (node is hkbBlendingTransitionEffect || stage == GeneratorEffectStage.BlendOut));
            int[][] Children(ChildFlags flags, ChildSelection input) =>
                NodeChildren.Enumerate(node, flags, input, linked).Select(e => new[]
                {
                    e.Node is hkbModifier ? -2 : e.Node == null ? -1 : ReferenceEquals(e.Node, frozen) ? -3 :
                        ReferenceEquals(e.Node, source) ? -4 : ReferenceEquals(e.Node, destination) ? -5 : ids[e.Generator!],
                    e.Suppressed ? 1 : 0, e.Reset ? 1 : 0, e.Synchronized ? 1 : 0, e.ZeroDelta ? 1 : 0
                }).ToArray();
            nodes[id] = new
            {
                kind = node.GetType().Name, edges = children, effects, slot, weights,
                master = blend?.m_indexOfSyncMasterChild, flags = blend?.m_flags,
                effect = activeEffect == null ? -1 : ids[activeEffect], crossing, modifier = wrapper?.m_modifier != null,
                saved = Children(ChildFlags.GeneratorsOnly, new(Installed: true)),
                playback = transition == null ? null : new
                {
                    events = transition.m_eventMode, fallback = (int)defaultEvents, stage = (int)stage,
                    same = ReferenceEquals(source, destination), reset, flags = (node as hkbBlendingTransitionEffect)?.m_flags
                },
                live = Children(ChildFlags.Active, selection)
            };
            return id;
        }
        Add(root);
        var descriptors = new MachineDescriptors(root, links).Ordered.Select(d => new
        {
            node = ids[d.Machine], parent = d.Parent?.Index ?? -1, slot = d.ParentSlot,
            targets = Enumerable.Range(0, d.Machine.m_states.Count).Select(i => d[i]?.Index ?? -1).ToArray()
        }).ToArray();
        return new { project, nodes, descriptors };
    }
}
