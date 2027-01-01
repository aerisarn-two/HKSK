namespace HKSK.Simulation;

/// <summary>hkpDefaultWorldMaintenanceMgr +10/+14. B80A60 also
/// initializes current and discrete time to Target for a fresh world.</summary>
public readonly record struct PhysicsEpoch(float Target, float Limit)
{
    public static PhysicsEpoch Default => new(33,63);
}

/// <summary>B80D60 runs after the listener and before the solver. Agent
/// timestamps compare against OldEnd; sweep bases are shifted by Offset.</summary>
public readonly record struct PhysicsRebase(float OldStart, float OldEnd, float NewStart)
{
    public float Offset => NewStart - OldStart;
    public float Duration => OldEnd - OldStart;
    public float NewEnd => NewStart + Duration;
}

/// <summary>One BC9810 dispatch. Delta is the listener argument. For a
/// positive step the solver receives the rounded interval [Start, End].</summary>
public readonly record struct PhysicsSubstep(float Fraction, float Delta, float Current, float Start, float End)
{
    public PhysicsRebase? Rebase { get; init; }
    public float ListenerStart => Rebase?.OldStart ?? Start;
    public float Duration => Rebase?.Duration ?? End - Start;
    public float InverseDuration => Duration == 0 ? 0 : 1 / Duration;
    /// <summary>B6CF54 recomputes the endpoint from the fixed delta,
    /// independently of the already rounded solver duration.</summary>
    public float CollisionEnd => Rebase == null ? End : Start + Delta;
}

/// <summary>104AF64 serial world scheduling with successful integration.
/// Retain one clock per world. Use AdvanceContinuous for TOI callbacks.</summary>
public sealed partial class PhysicsClock
{
    public float Current { get; private set; }
    public float Discrete { get; private set; }
    public float Marker { get; private set; }
    public float LastDelta { get; private set; }
    public float Tolerance { get; }
    public PhysicsEpoch? Epoch { get; }

    public PhysicsClock(float current, float discrete, float tolerance, PhysicsEpoch? epoch = null)
    {
        if (!(current >= 0 && current <= discrete && float.IsFinite(discrete)) ||
            !(tolerance >= 0 && float.IsFinite(tolerance)))
            throw new ArgumentException("Expected ordered world times and a nonnegative tolerance.");
        if (epoch is { } e && !(0 <= e.Target && e.Target < e.Limit && float.IsFinite(e.Limit)))
            throw new ArgumentException("Expected a finite maintenance limit above the new time origin.");
        (Current, Discrete, Tolerance) = (current, discrete, tolerance);
        Epoch = epoch;
        Marker = -1;
    }

    private float FrameEnd(float interval, float fixedStep)
    {
        if (!(interval > 0 && float.IsFinite(interval))) throw new ArgumentOutOfRangeException(nameof(interval));
        if (!(fixedStep > 0 && float.IsFinite(fixedStep))) throw new ArgumentOutOfRangeException(nameof(fixedStep));
        float end = Current + interval;
        if (!float.IsFinite(end)) throw new ArgumentOutOfRangeException(nameof(interval));
        return end;
    }

    private float Snap(float marker, float discrete) =>
        MathF.Abs(marker-discrete) < Tolerance ? discrete : marker;

    private static float Fraction(float start, float fixedStep, float origin, float end) =>
        Math.Clamp((start+fixedStep-origin)*(1/(end-origin)),0,1);

    private PhysicsSubstep Integration(float start, float fixedStep, float fraction, ref float marker)
    {
        float next = start+fixedStep;
        if (!(next > start && float.IsFinite(next)))
            throw new InvalidOperationException("The fixed step cannot advance this world clock.");
        var step = new PhysicsSubstep(fraction,fixedStep,start,start,next);
        if (Epoch is { } epoch && start >= epoch.Limit)
        {
            var change = new PhysicsRebase(start,next,epoch.Target);
            // XMM9 still holds the original frame origin for all
            // subsequent listener fractions, even after the shift.
            marker += change.Offset;
            step = step with { Start = epoch.Target, End = change.NewEnd, Rebase = change };
            if (marker+fixedStep == marker || !(step.CollisionEnd > step.Start))
                throw new InvalidOperationException("The fixed step cannot advance the rebased clock.");
        }
        return step;
    }

    /// <summary>Pass +20D1748 and +20D1750 respectively. A marker already
    /// reached still produces a single Before callback with zero delta.</summary>
    public PhysicsSubstep[] Advance(float interval, float fixedStep)
    {
        float origin = Current, end = FrameEnd(interval,fixedStep);
        float start = Discrete;
        float marker = end;
        List<PhysicsSubstep> steps = [];
        while (true)
        {
            // B6E8A0 can move the marker in either direction. The
            // fraction still uses the original, rounded frame endpoint.
            marker = Snap(marker,start);
            if (marker <= start) break;
            var step = Integration(start,fixedStep,Fraction(start,fixedStep,origin,end),ref marker);
            steps.Add(step);
            start = step.CollisionEnd;
        }
        Current = Marker = marker;
        Discrete = start;
        if (steps.Count == 0) return [new(1, 0, Current, start, start)];
        LastDelta = fixedStep;
        return steps.ToArray();
    }
}
