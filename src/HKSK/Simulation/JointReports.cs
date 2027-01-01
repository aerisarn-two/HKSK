namespace HKSK.Simulation;

/// <summary>One world's method-1 socket notifications. Register serial
/// observers in native list order; duplicate registrations are distinct.
/// Observers must not change the lists or the world while dispatching.</summary>
public sealed class JointReports(float maximumErrorSquared)
{
    private readonly List<MotorConstraint> pending = [];
    public float MaximumErrorSquared { get; } = maximumErrorSquared;
    public int Queued { get; private set; }
    public List<Action<MotorConstraint>?> Violations { get; } = [];
    public List<Action<IReadOnlyList<MotorConstraint>>?> Breaches { get; } = [];

    /// <summary>C23211 increments the count even after the 128 slots
    /// are full. Repeated constraints occupy separate slots.</summary>
    public void Queue(MotorConstraint constraint)
    {
        if (Queued++ < 128) pending.Add(constraint);
    }

    // B892A1: one batch per island after writeback and refit.
    internal void Breach(IReadOnlyList<MotorConstraint> constraints) => Notify(Breaches, constraints);

    /// <summary>B5C350: call once per positive world step after all
    /// islands and collision processing, before the next listener pass.</summary>
    public void Drain()
    {
        foreach (var constraint in pending) Notify(Violations, constraint);
        pending.Clear();
        Queued = 0;
    }

    internal static void Notify<T>(List<Action<T>?> observers, T value)
    {
        for (int i = observers.Count-1; i >= 0; i--) observers[i]?.Invoke(value);
        observers.RemoveAll(observer => observer == null);
    }
}
