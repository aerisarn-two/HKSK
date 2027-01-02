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
            yield return Row($"control-{seed}", Machine(group, Machine(shared, group), shared, c), null, _ => null);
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
            IEnumerable<hkbGenerator> edges = node switch
            {
                hkbStateMachine m => m.m_states.Select(s => s.m_generator is BSiStateTaggingGenerator t
                    ? t.m_pDefaultGenerator! : s.m_generator!),
                hkbBehaviorReferenceGenerator r => [resolve(r.m_behaviorName)!],
                hkbBehaviorGraph g => [g.m_rootGenerator!],
                hkbModifierGenerator w => [w.m_generator!],
                hkbBlenderGenerator b => b.m_children.Select(c => c.m_generator!),
                hkbManualSelectorGenerator s => s.m_generators,
                BSBoneSwitchGenerator s => [s.m_pDefaultGenerator!, .. s.m_ChildrenA.Select(c => c.m_pGenerator!)],
                BSCyclicBlendTransitionGenerator c => [c.m_pBlenderGenerator!],
                BSOffsetAnimationGenerator o => [o.m_pDefaultGenerator!, o.m_pOffsetClipGenerator!],
                hkbClipGenerator or hkbReferencePoseGenerator or BSSynchronizedClipGenerator or
                    BGSGamebryoSequenceGenerator => [],
                _ => throw new NotSupportedException($"{project}: {node.GetType().Name}")
            };
            nodes[id] = new { kind = node.GetType().Name, edges = edges.Select(Add).ToArray() };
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
