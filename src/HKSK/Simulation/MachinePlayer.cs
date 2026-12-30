using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

/// <summary>One graph-local FIFO pass, including ignored and repeated events.</summary>
public readonly record struct DispatchResult(int EventId, int? TargetState, string? Effect);
public readonly record struct ClipUpdate(string Clip, float Delta);
public readonly record struct ClipSeek(string Clip, float SyncSeconds);

/// <summary>Movement entries are collected after the first pass, before advancing the clocks.</summary>
public sealed record MachineFrame(PoseFrame Pose, PlayingClip[] Entries, DispatchResult[] Before,
    int? InitiatedOnUpdate, DispatchResult[] After, int[] Queued, int PeakDepth)
{
    /// <summary>Actual update order, including children retired before the final snapshot.</summary>
    public ClipUpdate[] ClipUpdates { get; init; } = [];
    public ClipSeek[] Seeks { get; init; } = [];
    /// <summary>Effect deltas, oldest first, before retirement.</summary>
    public float[] EffectSteps { get; init; } = [];
    public string[] Activated { get; init; } = [];
    public string[] Deactivated { get; init; } = [];
    /// <summary>Only a direct destination has one elapsed clip clock.</summary>
    public float? DestinationElapsed { get; init; }
    public PoseEcho[] DestinationEchoes { get; init; } = [];
}

/// <summary>
/// Single machine with direct clips or blender trees. AE 58510 consumes two snapshots of
/// the same FIFO, one on each side of the child-first graph update. No event
/// remapping across files, world listeners or additional game-side pumps.
/// </summary>
public sealed class MachinePlayer
{
    private readonly Dictionary<int, hkbStateMachineStateInfo> states;
    private readonly Func<hkbClipGenerator, MotionClip> resolve;
    private readonly Func<hkbClipGenerator, MotionClip> resolveLeaf;
    private readonly Variables variables;
    private readonly Dictionary<hkbClipGenerator, MotionClip> clips = new(ReferenceEqualityComparer.Instance);
    private readonly Func<string, int> eventIndex;
    private readonly Queue<int> queue = [];
    private readonly MotionPlayer player;
    private readonly List<string> activated = [], deactivated = [];
    private readonly List<ClipSeek> seeks = [];
    private int peak;
    private GraphClock? sharedClock;
    public MachineRuntime Runtime { get; }
    public string InitialGenerator { get; }
    public PoseFrame Snapshot() => player.Snapshot();

    public MachinePlayer(hkbStateMachine machine, Variables variables,
        Func<hkbClipGenerator, MotionClip> resolve, Func<string, int> eventIndex,
        TransitionEvents defaultEvents = TransitionEvents.Default, Func<hkbClipGenerator, MotionClip>? resolveLeaf = null)
    {
        this.resolve = resolve;
        this.resolveLeaf = resolveLeaf ?? resolve;
        this.variables = variables;
        this.eventIndex = eventIndex;
        states = machine.m_states.ToDictionary(s => s.m_stateId);
        Runtime = new(machine, variables, graphClocks: true);
        var first = Runtime.Current.m_generator ?? throw new NotSupportedException("Missing initial generator.");
        InitialGenerator = first.m_name;
        player = first is hkbBlenderGenerator group ?
            new(Tree(group), machine.m_maxSimultaneousTransitions) { DefaultEvents = defaultEvents } :
            new(Clip(Runtime.Current), capacity: machine.m_maxSimultaneousTransitions, nativeClocks: true)
                { DefaultEvents = defaultEvents };
        player.ActivationChanged = (clip, entering) => (entering ? activated : deactivated).Add(clip.Name);
        player.Seeked = (clip, seconds) => seeks.Add(new(clip.Name, seconds));
        EnqueueNotifications();
    }

    /// <summary>Published leaf clocks in native active-record order, newest destination first.</summary>
    public IEnumerable<(string Clip, float Local)> ActiveClocks => player.ActiveClocks;

    /// <summary>Inspect the currently published entries outside the two event passes.</summary>
    public PlayingClip[] Collect(float offset) => player.Collect(c => c.Cache, offset);

    private MotionClip Clip(hkbStateMachineStateInfo state)
    {
        if (state.m_generator is not hkbClipGenerator clip)
            throw new NotSupportedException($"Expected a clip in state {state.m_name}.");
        if (clip.m_variableBindingSet?.m_bindings.Count > 0)
            throw new NotSupportedException($"Unsupported binding on direct state clip {clip.m_name}.");
        return Resolve(clip, resolve);
    }

    private BlenderPlayer Tree(hkbBlenderGenerator group) =>
        BlenderPlayer.FromGenerator(group, variables, c => Resolve(c, resolveLeaf));

    private MotionClip Resolve(hkbClipGenerator clip, Func<hkbClipGenerator, MotionClip> read)
    {
        if (clips.TryGetValue(clip, out var cached)) return cached;
        var resolved = read(clip);
        if (clips.ContainsValue(resolved))
            throw new NotSupportedException("Distinct generators need distinct clip instances.");
        clips.Add(clip, resolved);
        return resolved;
    }

    private void EnqueueNotifications()
    {
        while (Runtime.TryDequeue(out int id)) queue.Enqueue(id);
    }

    private void Apply(hkbStateMachineTransitionInfo? edge)
    {
        EnqueueNotifications();
        if (edge == null) return;
        var fade = edge.m_transition is hkbBlendingTransitionEffect fx ? Fade.FromEffect(fx) : null;
        if (sharedClock.HasValue)
            throw new NotSupportedException("Cannot interrupt a shared generator before its first update.");
        var state = states[edge.m_toStateId];
        if (state.m_generator is hkbBlenderGenerator group)
        {
            player.Transition(Tree(group), fade, edge.m_toStateId);
            peak = Math.Max(peak, Runtime.ActiveCount);
            return;
        }
        var target = Clip(state);
        bool same = player.Destination == target;
        if ((!same || player.ActiveTransitions > 0) && player.IsActive(target))
            throw new NotSupportedException("Cannot reuse a generator in a live transition chain.");
        // B1BB97 copies the child's sync record. Blend re-entry resets the
        // control after that child computed its sync time. Explicit reset
        // instead reactivates the child during enumeration (B1B81D).
        if (same && fade != null && fade.Reentry != Reentry.Reset)
            sharedClock = GraphClock.From(target, player.DestinationClock!.Local);
        // A cut between states that keep the very same generator active
        // does not activate a new clip or rewind the control.
        if (fade != null || !same)
            player.Transition(target, fade, targetState: edge.m_toStateId);
        if (same && fade?.Reentry == Reentry.Reset)
            sharedClock = GraphClock.From(target, player.DestinationClock!.Local);
        peak = Math.Max(peak, Runtime.ActiveCount);
    }

    private DispatchResult[] DispatchBatch()
    {
        var batch = new DispatchResult[queue.Count];
        for (int i = 0; i < batch.Length; i++)
        {
            int id = queue.Dequeue();
            var edge = Runtime.Dispatch(id);
            batch[i] = new(id, edge?.m_toStateId, edge?.m_transition?.m_name);
            Apply(edge);
        }
        return batch;
    }

    public MachineFrame Step(float dt, IEnumerable<int> external, float? predictionOffset = null)
    {
        if (!(dt > 0 && float.IsFinite(dt))) throw new ArgumentOutOfRangeException(nameof(dt));
        peak = Runtime.ActiveCount;
        activated.Clear();
        deactivated.Clear();
        seeks.Clear();
        foreach (int id in external)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(id);
            queue.Enqueue(id);
        }
        var before = DispatchBatch();
        var entries = predictionOffset is float offset ? Collect(offset) : [];
        var effectSteps = new float[Runtime.ActiveCount];
        List<ClipUpdate> updates = [];
        var pose = player.Step(dt, machine: true, effectSteps, updates, sharedClock);
        sharedClock = null;
        foreach (var cue in pose.Crossings)
        {
            if (cue.Suppressed) continue;
            int id = eventIndex(cue.Event);
            if (id < 0) throw new InvalidDataException($"Missing clip event: {cue.Event}");
            queue.Enqueue(id);
        }
        var initiated = Runtime.Update(dt, effectSteps);
        Apply(initiated);
        var after = DispatchBatch();
        if (Runtime.ActiveCount != player.ActiveTransitions + (sharedClock.HasValue ? 1 : 0))
            throw new NotSupportedException("Effect and clip stacks diverged.");
        if (initiated != null || after.Any(e => e.TargetState != null))
            pose = player.Snapshot(pose.Crossings);
        return new(pose, entries, before, initiated?.m_toStateId, after, queue.ToArray(), peak)
        {
            ClipUpdates = updates.ToArray(), EffectSteps = effectSteps, Seeks = seeks.ToArray(),
            Activated = activated.ToArray(), Deactivated = deactivated.ToArray(),
            DestinationElapsed = player.DestinationClock?.Elapsed,
            DestinationEchoes = player.DestinationClock?.Echoes.ToArray() ?? []
        };
    }
}
