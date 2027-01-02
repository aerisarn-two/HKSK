namespace HKSK.Engine;

/// <summary>Ordered node descent shared by descriptor discovery, active
/// records and weighted paths. Context belongs to the incoming edge. Only
/// the completed node result can be reused by another edge.</summary>
internal abstract class GraphVisitor<TNode, TPath, TResult>(bool reuse = true)
    : GraphVisitor<TNode, TPath, TResult, ChildEdge>(reuse)
    where TNode : class where TResult : class;

internal abstract class GraphVisitor<TNode, TPath, TResult, TEdge>(bool reuse = true)
    where TNode : class where TResult : class
{
    private readonly Dictionary<TNode, (bool Complete, TResult? Result)> records =
        new(ReferenceEqualityComparer.Instance);

    public bool Published(TNode node) => records.TryGetValue(node, out var record) && record.Complete;

    public TResult? Visit(TNode? node, TPath path)
    {
        if (node == null) return null;
        if (!records.TryAdd(node, default))
        {
            var record = records[node];
            if (!record.Complete) return Cycle(node);
            Repeat(path, record.Result);
            return record.Result;
        }

        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        var edges = Enter(node, ref path);
        foreach (var edge in edges)
        {
            var child = Resolve(node, path, edge, out var incoming);
            var result = Visit(child, incoming);
            // AF151C counts references on return, even after AF14B1 reuse.
            Connect(ref path, result);
        }
        var value = Finish(node, path);
        if (reuse) records[node] = (true, value);
        else records.Remove(node);
        // AF1671 publishes identity before parent selection and sync.
        Publish(node, path);
        return value;
    }

    protected abstract IEnumerable<TEdge> Enter(TNode node, ref TPath path);
    protected abstract TNode? Resolve(TNode node, TPath path, TEdge edge, out TPath incoming);
    protected abstract TResult? Finish(TNode node, TPath path);
    protected virtual void Publish(TNode node, TPath path) { }
    protected virtual void Connect(ref TPath path, TResult? child) { }
    protected virtual void Repeat(TPath path, TResult? result) { }
    protected virtual TResult? Cycle(TNode node) => throw new InvalidDataException("Cyclic behavior node.");
}
