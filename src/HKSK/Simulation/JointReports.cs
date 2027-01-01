namespace HKSK.Simulation;

/// <summary>One B6C6B0 record. A joint uses Point = -1; a contact
/// identifies the patch and its dense point slot at dispatch time.</summary>
public readonly record struct ImpulseBreach(MotorConstraint? Joint, RagdollPatch? Patch, int Point, bool Immediate);

/// <summary>One world's joint and contact notifications. Register serial
/// observers in native list order; duplicate registrations are distinct.
/// Observers must not change the lists or the world while dispatching.</summary>
public sealed class JointReports(float maximumErrorSquared)
{
    private readonly List<MotorConstraint> pending = [];
    public float MaximumErrorSquared { get; } = maximumErrorSquared;
    public int Queued { get; private set; }
    public List<Action<MotorConstraint>?> Violations { get; } = [];
    /// <summary>Joint-only view of the post-solver batches.</summary>
    public List<Action<IReadOnlyList<MotorConstraint>>?> Breaches { get; } = [];
    /// <summary>Singleton impact reports and mixed post-solver batches in native order.</summary>
    public List<Action<IReadOnlyList<ImpulseBreach>>?> Batches { get; } = [];

    /// <summary>C23211 increments the count even after the 128 slots
    /// are full. Repeated constraints occupy separate slots.</summary>
    public void Queue(MotorConstraint constraint)
    {
        if (Queued++ < 128) pending.Add(constraint);
    }

    internal void Impact(RagdollPatch patch, int point) =>
        Notify(Batches, new ImpulseBreach[] { new(null,patch,point,true) });

    // B892A1: one batch per island after writeback and refit.
    internal void Breach(IReadOnlyList<ImpulseBreach> batch)
    {
        Notify(Batches, batch);
        if (Breaches.Count == 0) return;
        var joints = batch.Select(b => b.Joint).OfType<MotorConstraint>().ToArray();
        if (joints.Length != 0) Notify(Breaches, joints);
    }

    /// <summary>B5C350: publish pending violations and reset the queue.
    /// For continuous simulation supply this world to ContinuousPass.</summary>
    public void Drain()
    {
        Dispatch();
        Reset();
    }

    // Skyrim's outer serial fallback (104B08F) dispatches any remaining
    // entries but leaves the count visible until 104B047.
    internal void Dispatch()
    {
        foreach (var constraint in pending) Notify(Violations, constraint);
    }

    internal void Reset()
    {
        pending.Clear();
        Queued = 0;
    }

    internal static void Notify<T>(List<Action<T>?> observers, T value)
    {
        for (int i = observers.Count-1; i >= 0; i--) observers[i]?.Invoke(value);
        observers.RemoveAll(observer => observer == null);
    }
}
