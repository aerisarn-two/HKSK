namespace HKSK.Simulation;

/// <summary>Two cyclic children of one native synchronized blending effect.</summary>
internal sealed class SyncPair
{
    private readonly MotionClip destination;
    private readonly IReadOnlyCollection<string>? markers;
    private GraphClock left, right;
    public GraphClock Parent { get; private set; }
    public float? Entry { get; }

    public SyncPair(GraphClock source, MotionClip destination, IReadOnlyCollection<string>? markers)
    {
        this.destination = destination;
        this.markers = markers;
        left = source;
        right = GraphClock.From(destination, 0, markers);
        Parent = GraphClock.Blend(left, right, 0, null);
        if (Parent.Frequency == 0) return; // B1BE90: no destination seek
        // 59960 -> 60047 -> 58357: seek once, before the first graph step.
        right = right with { Local = Parent.MapTo(right) };
        Entry = GraphClock.SeekSeconds(destination, right.Local);
    }

    public (float Source, float Destination) Steps(float dt) =>
        (Parent.ChildStep(left, dt), Parent.ChildStep(right, dt));

    public void Update(GraphClock? source, MotionClip clip, float a, float b, float step, float age, float remaining)
    {
        left = source ?? GraphClock.From(clip, a, markers);
        right = GraphClock.From(destination, b, markers);
        float time = Parent.Local + step;
        if (Parent.Frequency != 0 && time > Parent.Period) time -= (int)(time / Parent.Period) * Parent.Period;
        float total = age + remaining;
        Parent = GraphClock.Blend(left, right, total == 0 ? 0 : Math.Min(age / total, 1),
            Parent with { Local = time });
    }
}
