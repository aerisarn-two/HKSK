namespace HKSK.Simulation;

/// <summary>Default-form IDs emitted by the actor movement channels.
/// These are independent of project event IDs and BGSAction indices.</summary>
public enum ChannelAction
{
    MoveStart = 97, MoveStop = 98, TurnRight = 99, TurnLeft = 100, TurnStop = 101,
    MoveForward = 102, MoveBackward = 103, StrafeLeft = 104, StrafeRight = 105
}

/// <summary>Ordinary IDLE, with children already in runtime order. Identity
/// matters for actor exclusions, even for two nodes with the same event.</summary>
public sealed class ActionIdle(string? name, ushort delay = 0, params ActionIdle?[] children)
{
    public string? Name { get; } = name;
    public ushort Delay { get; } = delay;
    public IReadOnlyList<ActionIdle?> Children { get; } = children;
    public bool Disabled { get; init; }
}

public readonly record struct IdleDelay(ActionIdle Idle, float Remaining);

/// <summary>Actor +40 base NPC with race +238/+240 interned behavior keys,
/// Actor +C8 state, +CC bit 4 and +E8 bit 31. Null manager means no +1A8.</summary>
public readonly record struct ActionActor(GraphManager? Manager, string? Male, string? Female, bool IsFemale,
    NpcMovementState State = default, bool ActorFlag4 = false, bool ActorFlag31 = false);

/// <summary>Each completion runs 6E2250, including the early policy rejection.
/// Sync is written once per completion, even when no wrapper consumes the event.</summary>
public readonly record struct NpcActionResult(int Id, ActionIdle? Idle, int Accepted, int Completions, GraphChannel? Sync)
{
    public bool Success => Accepted != 0;
}

/// <summary>One NPC's high-process action queue and IDLE exclusions.
/// Supply resolved BGSAction +28 indices, project tables and condition results.
/// Ordinary priority-2 actions only, without attacks, paired actions or sequences.</summary>
public sealed class NpcActions(IReadOnlyDictionary<string, IReadOnlyList<ActionIdle?>> projects,
    Func<int, int?> actionIndex, Func<ActionIdle, bool>? conditions = null)
{
    private readonly List<int> pending = [];
    public IReadOnlyList<int> Pending => pending;
    public List<IdleDelay> Delays { get; } = [];

    public void Enqueue(IEnumerable<int> actions)
    {
        foreach (int action in actions)
        {
            if (!Enum.IsDefined((ChannelAction)action)) throw new NotSupportedException($"Unsupported channel action {action}.");
            pending.Add(action);
        }
    }

    /// <summary>6B62E0 → 6F31A0. The live count includes entries appended
    /// during delivery. An absent default form does not invoke the service.</summary>
    public NpcActionResult[] Drain(ActionActor actor, Action<NpcActionResult>? delivered = null)
    {
        List<NpcActionResult> results = [];
        for (int i = 0; i < pending.Count; i++)
        {
            int id = pending[i];
            if (actionIndex(id) is not int index) continue;
            var result = Perform(actor, id, index);
            results.Add(result);
            delivered?.Invoke(result);
        }
        pending.Clear();
        return results.ToArray();
    }

    /// <summary>689CC6..689DE0. VelocityZ precedes the Land request.
    /// The controller caller bypasses the high-process queue.</summary>
    public NpcActionResult Request(ActionActor actor, ActorAirRequest request)
    {
        if (request.Player || !Enum.IsDefined(request.Action) ||
            (request.Action == ActorAirAction.Land) != request.VelocityZ.HasValue)
            throw new NotSupportedException("Expected an NPC Fall or Land request.");
        int id = (int)request.Action;
        int index = actionIndex(id) ?? throw new NotSupportedException("Missing air action form.");
        if (request.VelocityZ is float z)
            actor.Manager?.Write(new("VelocityZ", BitConverter.SingleToInt32Bits(z)));
        return Perform(actor, id, index);
    }

    private NpcActionResult Perform(ActionActor actor, int id, int index)
    {
        if (actor.Manager is not { } manager) return new(id, null, 0, 0, null);
        actor.State.Validate(allowKnockSix: true);
        GraphChannel? sync = (ChannelAction)id switch
        {
            ChannelAction.MoveStart => new("iSyncIdleLocomotion", 1),
            ChannelAction.MoveStop => new("iSyncIdleLocomotion", 0),
            ChannelAction.TurnRight => new("iSyncTurnState", 0),
            ChannelAction.TurnLeft => new("iSyncTurnState", 2),
            ChannelAction.TurnStop => new("iSyncTurnState", 1),
            ChannelAction.MoveForward => new("iSyncForwardState", 0),
            ChannelAction.MoveBackward => new("iSyncForwardState", 1),
            ChannelAction.StrafeLeft => new("iSyncStrafeState", 1),
            ChannelAction.StrafeRight => new("iSyncStrafeState", 0),
            _ => null
        };
        // 6E1D52 completes early, but 6DFC33 still resolves the IDLE and
        // 6DFDAE completes again. Only the dispatch itself is vetoed.
        bool inhibited = actor.State.Inhibited(actor.ActorFlag4, actor.ActorFlag31);
        if (inhibited && sync.HasValue) manager.Write(sync.Value);
        string? key = actor.IsFemale ? actor.Female : actor.Male;
        ActionIdle? idle = !string.IsNullOrEmpty(key) && projects.TryGetValue(key, out var roots) &&
            (uint)index < roots.Count ? Select(roots[index], []) : null;
        int accepted = !inhibited && idle != null ? manager.Notify(idle.Name!) : 0;
        if (accepted != 0 && idle is { Delay: > 0 }) Delays.Add(new(idle, idle.Delay));
        if (sync.HasValue) manager.Write(sync.Value);
        return new(id, idle, accepted, inhibited ? 2 : 1, sync);
    }

    // 3B78D0: condition failure prunes the subtree. A delayed node
    // loses only its own fallback; its children are still eligible.
    private ActionIdle? Select(ActionIdle? node, HashSet<ActionIdle> path)
    {
        if (node == null || node.Disabled || conditions?.Invoke(node) == false) return null;
        if (!path.Add(node)) throw new InvalidDataException("Cyclic IDLE tree.");
        bool eligible = !string.IsNullOrEmpty(node.Name) && !Delays.Any(d => d.Idle == node);
        foreach (var child in node.Children)
            if (Select(child, path) is { } selected) return selected;
        path.Remove(node);
        return eligible ? node : null;
    }
}
