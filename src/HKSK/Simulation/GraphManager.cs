using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>One persistent wrapper and the project's event names in ID order.</summary>
public sealed record GraphBinding(MachinePlayer Player, IReadOnlyList<string> EventNames)
{
    /// <summary>Observe immediate named deliveries, including ignored ones.
    /// Queued deliveries are reported separately in MachineFrame.After.</summary>
    public Action<DispatchResult>? NotificationSink { get; init; }
    /// <summary>Project +E8 table indexed by the live iState word.</summary>
    public IReadOnlyList<string?> MovementNames { get; init; } = [];
    /// <summary>Wrapper +190 distance levels, in native table order.</summary>
    public IReadOnlyList<BoneLod> BoneLevels { get; init; } = [];
    public SceneFootBinding? SceneFeet { get; init; }
}

/// <summary>Character overrides the absolute frame before update and publication.
/// A null value retains the previous publication (initially identity).</summary>
public readonly record struct GraphInput(GraphFrame Frame, BoneTransform? Character = null,
    bool Subscribed = true, bool SuppressEvents = false)
{
    /// <summary>Optional synchronous BDA400 subscriber. Runs after this
    /// character is written and before the next wrapper publishes, including
    /// on pose reuse. Independent of Subscribed (animation events only).</summary>
    public Action<WorldPublication>? TransformSink { get; init; }
    /// <summary>Capture and register on an unmuted attached pass.</summary>
    public GraphPhysicsInput? Physics { get; init; }
}

/// <summary>BCF360 uses the selected wrapper's strings but the recipient's
/// actor and event source. Absent string payloads become empty strings.</summary>
public readonly record struct AnimationDelivery(int Recipient, string Name, string Payload);

public sealed record ManagerFrame(MachineFrame?[] Updates, AnimationDelivery[] Deliveries,
    GraphPublication[] Publications)
{
    public MovementTypeVisit[] MovementVisits { get; init; } = [];
}

public sealed record ActorGraphFrame(ChannelFrame Channels, ManagerFrame Graphs)
{
    public NpcActionResult[] ActionResults { get; init; } = [];
}

/// <summary>2FDEB0 consumes the one-shot actor flag even on a skipped graph call.</summary>
public readonly record struct NpcGraphUpdate(ActorUpdate Prepared, ActorGraphFrame? Frame);

/// <summary>BC0680 with independent wrapper machines, dense local prefixes,
/// and synchronous completion of all generation work.</summary>
public sealed class GraphManager
{
    private readonly GraphBinding[] graphs;
    private readonly GraphCadence[] cadence;
    private readonly RagdollGraph[] ragdolls;
    public MovementTypeRuntime? MovementTypes { get; init; }

    public GraphManager(params GraphBinding[] graphs)
    {
        if (graphs.Length == 0 || graphs.Select(g => g.Player).Distinct().Count() != graphs.Length)
            throw new ArgumentException("Expected independent active graph players.");
        var drivers = graphs.Select(g => g.SceneFeet?.Driver).OfType<SceneFootDriver>().ToArray();
        if (drivers.Distinct().Count() != drivers.Length)
            throw new ArgumentException("Each character needs its own foot driver.");
        this.graphs = graphs.ToArray();
        cadence = graphs.Select(g => new GraphCadence(g.Player.Synchronized?.Character ?? BoneTransform.Identity,
            g.Player.BoneCount, [.. g.BoneLevels])).ToArray();
        ragdolls = cadence.Select((clock, i) => new RagdollGraph(i, clock)).ToArray();
    }

    /// <summary>Absolute character frame. During a transform callback this
    /// is the current publication for wrappers already visited and the
    /// incoming scene frame for wrappers still waiting to publish.</summary>
    public BoneTransform Character(int wrapper) => cadence[wrapper].Character;
    public RagdollGraph Ragdoll(int wrapper) => ragdolls[wrapper];

    /// <summary>BC0B20, fresh registry. Offer the twelve standard channels
    /// by default. The attached actor getter supplies initial samples.</summary>
    public ActorChannels BindActorChannels(ActorGraphWords? attached, float actorScale,
        IEnumerable<string>? offered = null) => ActorChannels.Bind(graphs, attached, actorScale, offered);

    internal HKSK.Engine.VariableSpace? SelectedWords(int selected) =>
        (uint)selected < graphs.Length ? graphs[selected].Player.GraphWords.Space : null;

    /// <summary>BC0C90: send a resolved project name to every active
    /// wrapper immediately. Returns the number that consumed the event.
    /// A name match alone is insufficient. Does not advance or publish.</summary>
    public int Notify(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        int accepted = 0;
        foreach (var binding in graphs)
        {
            var (player, names) = binding;
            for (int id = 0; id < names.Count; id++)
                if (names[id] == name)
                {
                    var result = player.Notify(id);
                    binding.NotificationSink?.Invoke(result);
                    if (result.TargetState.HasValue || result.Child?.Transitioned == true || result.Global != null)
                        accepted++;
                    break;
                }
        }
        return accepted;
    }

    // 5554F0/555650 visit every wrapper, independently of the attached
    // graph used by actor getters. Missing project names are skipped.
    internal void Write(GraphChannel value)
    {
        foreach (var binding in graphs)
        {
            var words = binding.Player.GraphWords;
            if (words.IndexOf(value.Name) >= 0)
                words.Space.Set(value.Name, value.Word);
        }
    }

    /// <summary>553FC0 for the Actor graph holder. Force bypasses Actor
    /// +204 bit 8, not the middle-process +1A8 manager lookup. A skipped
    /// call returns null without sampling channels or advancing cadence.</summary>
    public ActorGraphFrame? StepActor(bool enabled, bool hasManager, ActorChannels channels,
        ActorChannelInput input, int selected, GraphInput[] inputs,
        IReadOnlySet<string>? suppressed = null, Action? afterChannels = null) =>
        StepActorCore(enabled, hasManager, channels, input, selected, inputs, suppressed, _ => afterChannels?.Invoke());

    /// <summary>2FDEB0, ordinary NPC without secondary equipment graphs.
    /// Read the selected graph before sampling channels. The actor supplies
    /// the limit, prediction, distance and force policy for every wrapper.</summary>
    public NpcGraphUpdate StepNpc(ActorUpdateInput policy, ActionActor actor, NpcActions actions,
        ActorChannels channels, ActorChannelInput input, int selected, GraphInput[] scenes,
        IReadOnlySet<string>? suppressed = null, Action<NpcActionResult>? delivered = null)
    {
        var update = ActorUpdate.Prepare(actor, selected, policy);
        var inputs = Array.ConvertAll(scenes, scene => scene with { Frame = update.Apply(scene.Frame) });
        return new(update, StepNpc(update.Enabled, actor, actions, channels, input, selected, inputs, suppressed, delivered));
    }

    /// <summary>Actor +E0 callback at BC07B1. Copy the channel words, then
    /// drain the live action queue before computing any clip deadlines.
    /// Skipped calls retain the queue and do not sample the channels.</summary>
    public ActorGraphFrame? StepNpc(bool enabled, ActionActor actor, NpcActions actions, ActorChannels channels,
        ActorChannelInput input, int selected, GraphInput[] inputs,
        IReadOnlySet<string>? suppressed = null, Action<NpcActionResult>? delivered = null)
    {
        if (actor.Manager != null && actor.Manager != this)
            throw new ArgumentException("Expected this actor's graph manager.", nameof(actor));
        NpcActionResult[] results = [];
        var frame = StepActorCore(enabled, actor.Manager != null, channels, input, selected, inputs, suppressed, sample =>
        {
            actions.Enqueue(sample.Actions);
            results = actions.Drain(actor, delivered);
        });
        return frame == null ? null : frame with { ActionResults = results };
    }

    private ActorGraphFrame? StepActorCore(bool enabled, bool hasManager, ActorChannels channels,
        ActorChannelInput input, int selected, GraphInput[] inputs,
        IReadOnlySet<string>? suppressed, Action<ChannelFrame> afterChannels)
    {
        if (inputs.Length != graphs.Length ||
            inputs.Any(i => i.Frame.Force != inputs[0].Frame.Force || i.Frame.Delta != inputs[0].Frame.Delta))
            throw new ArgumentException("Expected a common actor update delta and force flag.");
        if ((!enabled && !inputs[0].Frame.Force) || !hasManager) return null;
        var sample = channels.Sample(input, suppressed);
        return new(sample, StepWithChannels(selected, sample.Channels, () => afterChannels(sample), inputs));
    }

    /// <summary>A selected index outside the array collects no animation
    /// events. Transform publication still runs for every wrapper.</summary>
    public ManagerFrame Step(int selected, params GraphInput[] inputs) =>
        StepWithChannels(selected, [], null, inputs);

    /// <summary>BCF570 copies matching raw words to each wrapper before
    /// BC07B1 invokes the optional non-reentrant post-channel functor.</summary>
    public ManagerFrame StepWithChannels(int selected, ReadOnlySpan<GraphChannel> channels,
        Action? afterChannels, params GraphInput[] inputs)
    {
        if (inputs.Length != graphs.Length || inputs.Any(i => i.Frame.Delta != inputs[0].Frame.Delta))
            throw new ArgumentException("Supply one input per wrapper with a common frame delta.");
        for (int i = 0; i < graphs.Length; i++)
            if (graphs[i].SceneFeet != null && inputs[i].Frame.SceneFootEnabled == null)
                throw new ArgumentException("Supply the global foot switch for each attached scene driver.");
        for (int i = 0; i < graphs.Length; i++)
            if (graphs[i].Player.Synchronized is { } service)
                service.Character = inputs[i].Character ?? cadence[i].Character;
        foreach (var binding in graphs)
        {
            var words = binding.Player.GraphWords;
            foreach (var channel in channels)
                if (words.IndexOf(channel.Name) >= 0)
                    words.Space.Set(channel.Name, channel.Word);
        }
        afterChannels?.Invoke();
        var plans = new GraphCadence.Plan[graphs.Length];
        var updates = new MachineFrame?[graphs.Length];
        for (int i = 0; i < graphs.Length; i++)
        {
            if (inputs[i].Character is { } input) cadence[i].Character = input;
            var player = graphs[i].Player;
            plans[i] = cadence[i].Schedule(inputs[i].Frame, player.Deadline(), inputs[i].SuppressEvents);
            if (plans[i].RegisterRagdoll && inputs[i].Physics is { } physics)
                ragdolls[i].Register(physics, inputs[i].TransformSink);
        }
        List<MovementTypeVisit> visits = [];
        for (int i = 0; i < graphs.Length; i++)
            if (plans[i].Update is float dt)
                updates[i] = graphs[i].Player.StepWrapper(dt, inputs[i].SuppressEvents, MovementTypes == null
                    ? null : () => visits.Add(MovementTypes.Visit(i, selected, graphs)),
                    graphs[i].SceneFeet?.Driver.WriterFeedback);

        List<AnimationDelivery> deliveries = [];
        if ((uint)selected < graphs.Length && updates[selected] is { } source)
        {
            var names = graphs[selected].EventNames;
            for (int i = 0; i < graphs.Length; i++)
                if (inputs[i].Subscribed)
                    foreach (var e in source.WrapperExports)
                        if ((uint)e.EventId < names.Count)
                            deliveries.Add(new(i, names[e.EventId], e.Payload ?? ""));
        }

        var publications = new GraphPublication[graphs.Length];
        for (int i = 0; i < graphs.Length; i++)
        {
            var character = cadence[i].Character;
            GeneratorPose? generated = null;
            if (updates[i] is { } update)
            {
                var (world, delta) = graphs[i].Player.WrapperRoot(character);
                // Only the requested dense prefix enters the prediction
                // buffer. Do not truncate the machine's diagnostic pose.
                generated = new(world, delta, update.Pose.Local[..plans[i].Count]);
            }
            publications[i] = cadence[i].Publish(plans[i], generated, character,
                updates[i]?.FinalFootTrack, graphs[i].SceneFeet, updates[i]?.FinalDrives);
            if (graphs[i].Player.Synchronized is { } service) service.Character = cadence[i].Character;
            if (publications[i].Output is { } output) inputs[i].TransformSink?.Invoke(output.World);
        }
        return new(updates, deliveries.ToArray(), publications) { MovementVisits = visits.ToArray() };
    }
}
