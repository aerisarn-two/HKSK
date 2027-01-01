namespace HKSK.Simulation;

/// <summary>One persistent, uncapped contact manifold against the fixed
/// accumulator. Body is a zero-based skeleton index. Refresh world-space
/// Points after drive/placement and before every positive Advance. Keep
/// point identities and the paired layout stable over the patch lifetime.</summary>
public sealed class RagdollPatch
{
    public int Body { get; }
    public int Priority { get; }
    public ContactNormal[] Points { get; }
    public ContactHistory[] History { get; }
    public FrictionHistory Friction { get; private set; }
    private readonly bool[] paired;

    public RagdollPatch(int body, int priority, ReadOnlySpan<ContactNormal> points,
        ReadOnlySpan<ContactHistory> history, FrictionHistory friction, ReadOnlySpan<bool> paired = default)
    {
        if (body < 0 || points.Length == 0 || history.Length != points.Length ||
            (!paired.IsEmpty && paired.Length != points.Length))
            throw new ArgumentException("Expected a body and matching contact slots.");
        for (int i = 0; i < paired.Length; i++)
            if (paired[i] && (i == 0 || paired[i-1]))
                throw new ArgumentException("A coupled point requires an unpaired predecessor.");
        Body = body;
        Priority = priority;
        Points = points.ToArray();
        History = history.ToArray();
        Friction = friction;
        this.paired = paired.IsEmpty ? new bool[points.Length] : paired.ToArray();
    }

    internal int Compile(Span<JointRow> rows, AngularConstraint query, JointSolver solver)
    {
        foreach (var point in Points)
            if (point.ImpulseLimit != null)
                throw new NotSupportedException("Live patches require uncapped point impulses.");
        int a = Body+1;
        for (int j = 0; j < Points.Length; j++)
        {
            if (j+1 < Points.Length && paired[j+1])
            {
                var pair = query.Pair(Points[j], Points[j+1], ref History[j], ref History[j+1]);
                (rows[j], rows[j+1]) = pair.Rows(a,0);
                j++;
            }
            else rows[j] = new(a, 0, query.Contact(Points[j], ref History[j]));
        }
        int count = Points.Length;
        var state = Friction;
        var block = query.Friction(Points, History, ref state, solver.FrictionGain, solver.Steps,
            solver.Microsteps, out var rolling);
        Friction = state;
        if (rolling != null) rows[count++] = new(a,0,rolling);
        if (block != null) rows[count++] = new(a,0,block);
        return count;
    }

    internal void Export(ReadOnlySpan<JointRow> rows, ReadOnlySpan<AngularImpulse> scratch,
        SolverVelocities[] states, float duration, JointSolver solver)
    {
        for (int j = 0; j < Points.Length; j++)
            History[j] = History[j] with
            {
                Result = rows[j].Export(scratch[j], states, duration, solver.Steps, solver.ExportScale)
            };
        int next = Points.Length;
        if (next == rows.Length) return;
        var a = states[Body+1];
        var b = states[0];
        if (rows[next].Rolling is { } rolling)
        {
            Friction = Friction with { Rolling = rolling.Export(Friction.Rolling, scratch[next], a,b,duration,solver.Steps) };
            next++;
        }
        Friction = rows[next].Friction!.Export(Friction, scratch[next], a,b,duration,solver.Steps,solver.FrictionScale);
    }
}
