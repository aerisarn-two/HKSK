namespace HKSK.Simulation;

/// <summary>Two cyclic children of one native synchronized blending effect.</summary>
internal sealed class SyncPair(IReadOnlyCollection<string>? markers = null)
{
    private GraphClock left, right;
    public GraphClock Parent { get; private set; }
    public IReadOnlyCollection<string>? Markers => markers;

    public float? Initialize(GraphClock source, GraphClock destination)
    {
        left = source;
        right = destination;
        Parent = GraphClock.Blend([left, right], [1, 0], null);
        if (Parent.Frequency == 0) return null; // B1BE90: no destination seek
        // 59960 -> 60047 -> 58357: seek on an age-zero rebuild.
        right = right with { Local = Parent.MapTo(right) };
        return right.Local;
    }

    public (float Source, float Destination) Steps(float dt) =>
        (Parent.ChildStep(left, dt), Parent.ChildStep(right, dt));

    public void PublishDestination(GraphClock clock) => right = clock;
    public void PublishSource(GraphClock clock) => left = clock;

    // ACDFE0 seeks the previous stack first, then the destination.
    public (GraphClock Source, GraphClock Destination) Seek(float seconds)
    {
        Parent = Parent with { Local = seconds };
        left = left with { Local = Parent.MapTo(left) };
        right = right with { Local = Parent.MapTo(right) };
        return (left, right);
    }

    public void Update(GraphClock source, GraphClock destination, float step, float age, float remaining)
    {
        left = source;
        right = destination;
        float total = age + remaining;
        float w = total == 0 ? 0 : Math.Min(age / total, 1);
        Parent = GraphClock.Blend([left, right], [1 - w, w], Parent.Advanced(step));
    }
}
