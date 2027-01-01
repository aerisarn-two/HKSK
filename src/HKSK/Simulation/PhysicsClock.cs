namespace HKSK.Simulation;

/// <summary>One BC9810 dispatch. Delta is the listener argument. For a
/// positive step the solver receives the rounded interval [Start, End].</summary>
public readonly record struct PhysicsSubstep(float Fraction, float Delta, float Current, float Start, float End)
{
    public float Duration => End - Start;
    public float InverseDuration => End == Start ? 0 : 1 / Duration;
}

/// <summary>104AF64 serial world scheduling with successful integration
/// and no time-of-impact interruptions. Retain one clock per world.</summary>
public sealed class PhysicsClock
{
    public float Current { get; private set; }
    public float Discrete { get; private set; }
    public float Marker { get; private set; }
    public float LastDelta { get; private set; }
    public float Tolerance { get; }

    public PhysicsClock(float current, float discrete, float tolerance)
    {
        if (!(current >= 0 && current <= discrete && float.IsFinite(discrete)) ||
            !(tolerance >= 0 && float.IsFinite(tolerance)))
            throw new ArgumentException("Expected ordered world times and a nonnegative tolerance.");
        (Current, Discrete, Tolerance) = (current, discrete, tolerance);
        Marker = -1;
    }

    /// <summary>Pass +20D1748 and +20D1750 respectively. A marker already
    /// reached still produces a single Before callback with zero delta.</summary>
    public PhysicsSubstep[] Advance(float interval, float fixedStep)
    {
        if (!(interval > 0 && float.IsFinite(interval))) throw new ArgumentOutOfRangeException(nameof(interval));
        if (!(fixedStep > 0 && float.IsFinite(fixedStep))) throw new ArgumentOutOfRangeException(nameof(fixedStep));
        float origin = Current, end = origin + interval;
        if (!float.IsFinite(end)) throw new ArgumentOutOfRangeException(nameof(interval));
        float start = Discrete;
        float marker = end;
        List<PhysicsSubstep> steps = [];
        while (true)
        {
            // B6E8A0 can move the marker in either direction. The
            // fraction still uses the original, rounded frame endpoint.
            if (MathF.Abs(marker - start) < Tolerance) marker = start;
            if (marker <= start) break;
            float next = start + fixedStep;
            if (!(next > start && float.IsFinite(next)))
                throw new InvalidOperationException("The fixed step cannot advance this world clock.");
            float fraction = (next - origin) * (1 / (end - origin));
            steps.Add(new(Math.Clamp(fraction, 0, 1), fixedStep, start, start, next));
            start = next;
        }
        Current = Marker = marker;
        Discrete = start;
        if (steps.Count == 0) return [new(1, 0, Current, start, start)];
        LastDelta = fixedStep;
        return steps.ToArray();
    }
}
