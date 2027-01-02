using HKSK.Havok;
using HKSK.Simulation;
using HKX2;

internal static class SynchronizedProbe
{
    internal static IEnumerable<object> Events(string meshes)
    {
        string[] names = ["NPCStart", "NPC", "PairEnd", "Start", "NPCPairEnd", "npcStart", "pairEnd",
            "NPCmissing", "Start", "NPCNPCStart", "ActorStart", "A", "Actor", "ActorA", "PairEnd"];
        foreach (string? prefix in new string?[] { null, "", "NPC", "Actor", "npc", "Pair" })
            yield return Sample(null, names, prefix, 1);
        foreach (var path in Directory.EnumerateFiles(meshes, "*.hkx", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (File.ReadAllBytes(path).AsSpan().IndexOf("BSSynchronizedClipGenerator"u8) < 0) continue;
            var file = HavokFile.Load(path);
            var graph = file.First<hkbBehaviorGraph>() ?? throw new InvalidDataException(path);
            foreach (var group in file.All<BSSynchronizedClipGenerator>().GroupBy(g => g.m_SyncAnimPrefix))
                yield return Sample(Path.GetRelativePath(meshes, path), graph.m_data!.m_stringData!.m_eventNames.ToArray(),
                    group.Key, group.Count());
        }
    }

    private static object Sample(string? path, IReadOnlyList<string> names, string? prefix, int nodes)
    {
        var map = new SynchronizedEvents(names, prefix);
        int[] ids = Enumerable.Range(0, names.Count).ToArray();
        List<object> cases = [];
        foreach (int previous in new[] { 0, 3, names.Count })
        foreach (bool mapped in new[] { false, true })
        {
            var queue = new Queue<GraphEvent>(ids.Select(i => new GraphEvent(i, i.ToString())));
            map.Filter(queue, previous, mapped);
            cases.Add(new { previous, mapped, output = queue.Select(e => new[] { e.EventId, int.Parse(e.Payload!) }) });
        }
        return new { path, nodes, names, prefix, targets = ids.Select(map.Target), cases };
    }
}
