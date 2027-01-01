namespace HKSK.Simulation;

/// <summary>Serial simulation services. Before receives fraction and
/// listener delta, including repeated calls on retries. Integrate runs
/// once per new interval. Return false for the native failure flag in
/// Collide or Resolve; Refresh must restore the service before retry.</summary>
public sealed record ContinuousPass(ToiQueue Queue, float Rotation, Action<float,float> Before,
    Action<PhysicsSubstep> Integrate, Func<ToiInterval,bool> Collide, Func<ToiResolution,bool> Resolve,
    Action Refresh)
{
    /// <summary>Rebase active sweeps and agents before the queue shifts.</summary>
    public Action<PhysicsRebase>? Rebase { get; init; }
    /// <summary>World +228, visited backwards after advancing discrete time.</summary>
    public List<Action<ToiInterval>?> PostCollision { get; init; } = [];
    /// <summary>10D4310 deferred contacts, including interrupted drains.</summary>
    public Action? FinishDrain { get; init; }
}

public sealed partial class PhysicsClock
{
    /// <summary>Simulation +20. Cleared after integration and set again
    /// after all post-collision callbacks return.</summary>
    public bool CollisionComplete { get; private set; } = true;

    /// <summary>104AF64 with live 10D4310 drains. Call the outer scene
    /// listener's After once on return. Supply a cancellation token if
    /// a failed external service may remain unavailable indefinitely.</summary>
    public void AdvanceContinuous(float interval, float fixedStep, ContinuousPass pass,
        CancellationToken cancellation = default)
    {
        var queue = pass.Queue;
        if (queue.Current != Current || queue.Interrupted)
            throw new InvalidOperationException("Expected a synchronized queue at a frame boundary.");
        float origin = Current, end = FrameEnd(interval,fixedStep);
        Marker = end;
        // B5B1E0 drains the previous discrete interval before BC9810.
        // Its responses still receive the previous fixed delta.
        Drain();
        if (Marker == Current)
        {
            pass.Before(1,0);
            return;
        }
        while (Marker != Current)
        {
            cancellation.ThrowIfCancellationRequested();
            float fraction = Fraction(Discrete,fixedStep,origin,end);
            pass.Before(fraction,fixedStep);
            // B6CD40: after status 2 or 3 the listener repeats but the
            // successful solver interval must never run a second time.
            if (!queue.Interrupted)
            {
                float marker = Marker;
                var step = Integration(Discrete,fixedStep,fraction,ref marker);
                LastDelta = fixedStep;
                if (step.Rebase is { } change)
                {
                    Marker = marker;
                    Discrete = change.NewStart;
                    Current += change.Offset;
                    pass.Rebase?.Invoke(change);
                    queue.Rebase(change);
                }
                pass.Integrate(step);
                CollisionComplete = false;
            }
            if (queue.Status == ToiStatus.Response)
            {
                if (!queue.Retry(Discrete,pass.Refresh,pass.Collide)) continue;
            }
            else if (!queue.Collide(new(Discrete,Discrete+LastDelta),pass.Refresh,pass.Collide,Publish))
                continue;
            Drain();
        }

        void Publish(ToiInterval step)
        {
            Discrete = step.End;
            var listeners = pass.PostCollision;
            for (int i = listeners.Count-1; i >= 0; i--) listeners[i]?.Invoke(step);
            listeners.RemoveAll(listener => listener == null);
            CollisionComplete = true;
        }
        void Drain()
        {
            Marker = Snap(Marker,Discrete);
            float horizon = Math.Min(Discrete,Marker);
            if (LastDelta == 0 && queue.Pending.Count != 0)
                throw new InvalidOperationException("A fresh clock cannot drain pre-existing TOIs without a fixed delta.");
            queue.AdvanceUntil(horizon,Discrete,LastDelta == 0 ? fixedStep : LastDelta,pass.Rotation,hit =>
            {
                Current = queue.Current;
                return pass.Resolve(hit);
            });
            Current = queue.Current;
            pass.FinishDrain?.Invoke();
        }
    }
}
