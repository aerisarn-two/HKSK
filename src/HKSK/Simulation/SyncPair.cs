namespace HKSK.Simulation;

/// <summary>Two cyclic children of one native synchronized blending effect.</summary>
internal sealed class SyncPair
{
    private readonly MotionClip source, destination;
    private readonly IReadOnlyCollection<string>? markers;
    private GraphClock left, right, parent;
    public float Entry { get; }

    public SyncPair(MotionClip source, float time, MotionClip destination, IReadOnlyCollection<string>? markers)
    {
        this.source = source;
        this.destination = destination;
        this.markers = markers;
        left = GraphClock.From(source, time, markers);
        right = GraphClock.From(destination, 0, markers);
        parent = GraphClock.Blend(left, right, 0, null);
        // 59960 -> 60047 -> 58357: seek once, before the first graph step.
        right = right with { Local = parent.MapTo(right) };
        Entry = GraphClock.SeekSeconds(destination, right.Local);
    }

    public (float Source, float Destination, float Effect) Steps(float dt)
    {
        float effect = parent.ChildStep(parent, dt);
        return (parent.ChildStep(left, effect), parent.ChildStep(right, effect), effect);
    }

    public void Update(float a, float b, float step, float age, float remaining)
    {
        left = GraphClock.From(source, a, markers);
        right = GraphClock.From(destination, b, markers);
        float time = parent.Local + step;
        if (time > parent.Period) time -= (int)(time / parent.Period) * parent.Period;
        float total = age + remaining;
        parent = GraphClock.Blend(left, right, total == 0 ? 0 : Math.Min(age / total, 1),
            parent with { Local = time });
    }
}
