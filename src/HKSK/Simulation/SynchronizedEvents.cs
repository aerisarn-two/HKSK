namespace HKSK.Simulation;

/// <summary>BB15E0 builds a private map in the character behavior's event
/// namespace. Supply event names in ID order, including unprefixed events.</summary>
public sealed class SynchronizedEvents
{
    private readonly Dictionary<int, int> remap = [];
    private readonly Dictionary<string, int> first = new(StringComparer.Ordinal);
    internal int Index(string name) => first.GetValueOrDefault(name, -1);
    public string Prefix { get; }
    public int Target(int id) => remap.GetValueOrDefault(id, -1);

    public SynchronizedEvents(IReadOnlyList<string> names, string? prefix)
    {
        Prefix = prefix ?? "NPC";
        for (int i = 0; i < names.Count; i++) first.TryAdd(names[i], i);
        for (int i = 0; i < names.Count; i++)
        {
            string name = names[i];
            if (name == "PairEnd") remap.Add(i, i);
            else if (name.Length > Prefix.Length && name.StartsWith(Prefix, StringComparison.Ordinal) &&
                first.TryGetValue(name[Prefix.Length..], out int id))
                remap.Add(i, id);
        }
    }

    /// <summary>BB1750 pops the growth count from the HEAD of the shared
    /// FIFO. A null symbol map discards those entries. With a one-to-one
    /// symbol map the round trips leave both IDs in the queue namespace.</summary>
    public void Filter(Queue<GraphEvent> events, int previousCount, bool hasSymbolMap)
    {
        if (previousCount < 0) throw new ArgumentOutOfRangeException(nameof(previousCount));
        int growth = events.Count - previousCount;
        for (int i = 0; i < growth; i++)
        {
            var item = events.Dequeue();
            if (hasSymbolMap && remap.TryGetValue(item.EventId, out int id))
                events.Enqueue(item with { EventId = id });
        }
    }
}
