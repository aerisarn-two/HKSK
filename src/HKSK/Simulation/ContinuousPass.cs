namespace HKSK.Simulation;

/// <summary>Serial solver preflight. Prepare runs dirty cleanup and returns
/// the largest active island's byte count, not the sum. Available tests the
/// allocator's solver pool (slot +38), independently of general memory.</summary>
public sealed record SolverMemory(Func<PhysicsSubstep,int> Prepare, Func<int,bool> Available)
{
    internal Action<PhysicsSubstep,Func<int,bool>,WorldWatchdog,CancellationToken>? RecoverIslands { get; init; }

    internal bool Admit(PhysicsSubstep step, WorldWatchdog? watchdog, CancellationToken cancellation)
    {
        if (Available(Prepare(step))) return true;
        if (watchdog == null) return false;
        if (RecoverIslands != null)
        {
            RecoverIslands(step,Available,watchdog,cancellation);
            return true;
        }
        // B7C320 rebuilds the budget under a nested lock. With splitting
        // disabled it probes both before and after each reduction attempt.
        int peak = Prepare(step);
        for (int attempt = 1; !Available(peak); attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (Available(peak)) continue;
            watchdog.Reduce(peak,attempt);
            peak = Prepare(step);
        }
        return true;
    }
}

/// <summary>Optional world +78. Use RigidIslands.CreateSolverMemory for
/// automatic splitting before reduction.
/// Reserve checks the watchdog's general memory request (allocator +40).
/// Recover services both that refusal and interrupted collisions. Reduce
/// receives the peak solver bytes and one-based attempt number.</summary>
public sealed record WorldWatchdog(Func<bool> Reserve, Action Recover, Action<int,int> Reduce);

/// <summary>Serial simulation services. Before receives fraction and
/// listener delta, including repeated calls on retries. Integrate runs
/// once per new interval. Return false for the native failure flag in
/// Collide or Resolve; Refresh must restore the service before retry.</summary>
public sealed record ContinuousPass(ToiQueue Queue, float Rotation, Action<float,float> Before,
    Action<PhysicsSubstep> Integrate, Func<ToiInterval,bool> Collide, Func<ToiResolution,bool> Resolve,
    Action Refresh)
{
    public SolverMemory? Memory { get; init; }
    public WorldWatchdog? Watchdog { get; init; }
    /// <summary>Rebase active sweeps and agents before the queue shifts.</summary>
    public Action<PhysicsRebase>? Rebase { get; init; }
    /// <summary>World +228, visited backwards after advancing discrete time.</summary>
    public List<Action<ToiInterval>?> PostCollision { get; init; } = [];
    /// <summary>World +208, after a successful drain reaches the marker.
    /// Appended listeners wait for the next traversal.</summary>
    public List<Action?> PostSimulation { get; init; } = [];
    /// <summary>Shared world +288. Queue violations during integration,
    /// collision and response. The clock handles dispatch and reset.</summary>
    public JointReports? Reports { get; init; }
    /// <summary>10D4310 deferred contacts, including interrupted drains.</summary>
    public Action? FinishDrain { get; init; }

    internal void ReachedMarker()
    {
        Reports?.Drain();
        // B6B501 corrects the reverse cursor only when the count
        // shrinks. Removing the current slot can skip its predecessor.
        int size = PostSimulation.Count;
        for (int i = size-1; i >= 0; i--)
        {
            if (PostSimulation.Count < size)
            {
                i -= size-PostSimulation.Count;
                size = PostSimulation.Count;
                if (i < 0) break;
            }
            PostSimulation[i]?.Invoke();
        }
        PostSimulation.RemoveAll(listener => listener == null);
    }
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
            pass.Reports?.Reset();
            var watchdog = pass.Watchdog;
            if (watchdog != null && !watchdog.Reserve()) watchdog.Recover();
            // B6CD40: after status 2 or 3 the listener repeats but the
            // successful solver interval must never run a second time.
            if (queue.Status is ToiStatus.Ready or ToiStatus.Integration)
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
                bool admitted = pass.Memory?.Admit(step,watchdog,cancellation) ?? true;
                if (admitted) pass.Integrate(step);
                queue.Integrated(admitted);
                if (admitted) CollisionComplete = false;
            }
            if (queue.Status != ToiStatus.Integration) CollideAndDrain();
            // B7C4A0 stays inside the same listener dispatch. The
            // ten-attempt limit applies to the whole collision/drain pair.
            if (watchdog != null)
                for (int i = 0; i < 10 && queue.Interrupted; i++)
                {
                    watchdog.Recover();
                    CollideAndDrain();
                }
            pass.Reports?.Dispatch();
        }

        void CollideAndDrain()
        {
            bool success = queue.Status == ToiStatus.Response
                ? queue.Retry(Discrete,pass.Refresh,pass.Collide)
                : queue.Collide(new(Discrete,Discrete+LastDelta),pass.Refresh,pass.Collide,Publish);
            if (success) Drain();
        }

        void Publish(ToiInterval step)
        {
            Discrete = step.End;
            // Only B6CFBA drains here. B6DD7B (successful status-2
            // retry) goes straight to the post-collision callbacks.
            if (queue.Status == ToiStatus.Ready) pass.Reports?.Drain();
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
            if (!queue.Interrupted && Marker <= Current) pass.ReachedMarker();
        }
    }
}
