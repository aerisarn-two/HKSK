using HKSK.Engine;
using HKSK.Havok;
using HKX2;

namespace HKSK.Simulation;

/// <summary>Event and variable scopes for one machine replay. The first file
/// keeps its event IDs; names first seen in other files append to the FIFO namespace.</summary>
public sealed class BehaviorLinks
{
    private readonly Dictionary<hkbGenerator, Scope> owners = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<hkbBehaviorReferenceGenerator, hkbBehaviorGraph> targets = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> ids = new(StringComparer.Ordinal);
    private readonly List<string> names = [];
    internal sealed record Scope(hkbBehaviorGraph File, Variables Words, int[] Global, Dictionary<int, int> Local);

    public BehaviorLinks(hkbBehaviorGraph root, Func<string, hkbBehaviorGraph?> resolve)
    {
        HashSet<hkbBehaviorGraph> seen = new(ReferenceEqualityComparer.Instance);
        Words = Variables.Of(root);
        Link(root);

        void Link(hkbBehaviorGraph file)
        {
            if (!seen.Add(file)) return;
            var words = ReferenceEquals(file, root) ? Words : Variables.Of(file, Words.Space);
            var events = file.m_data?.m_stringData?.m_eventNames ??
                throw new InvalidDataException("A linked behavior needs an event table.");
            var scope = new Scope(file, words, new int[events.Count], []);
            for (int i = 0; i < events.Count; i++)
            {
                string name = events[i];
                if (ids.TryAdd(name, names.Count)) names.Add(name);
                scope.Global[i] = ids[name];
                if (!scope.Local.TryAdd(ids[name], i))
                    throw new InvalidDataException($"Ambiguous event {name} in {file.m_name}.");
            }
            foreach (var step in HavokVisitor.Visit(file))
            {
                if (step.Node is BSRagdollContactListenerModifier) HasContactListeners = true;
                if (step.Node is not hkbGenerator node) continue;
                if (!owners.TryAdd(node, scope))
                    throw new InvalidDataException($"Multiple behavior owners for {node.m_name}.");
                if (node is hkbBehaviorReferenceGenerator reference && resolve(reference.m_behaviorName) is { } target)
                {
                    targets.Add(reference, target);
                    Link(target);
                }
            }
        }
    }

    public Variables Words { get; }
    public bool HasContactListeners { get; private set; }
    public int EventId(string name) => ids.GetValueOrDefault(name, -1);
    public string EventName(int id) => names[id];
    public IReadOnlyList<string> EventNames => names.AsReadOnly();
    public hkbBehaviorGraph Owner(hkbGenerator node) => Of(node).File;
    internal hkbStateMachine? ReferencedMachine(hkbBehaviorReferenceGenerator reference) =>
        targets.GetValueOrDefault(reference)?.m_rootGenerator as hkbStateMachine;
    // Descriptor lookup can visit dormant edges. Validate the reference's
    // bindings only when following it into a live generator.
    internal static hkbStateMachine? Machine(hkbGenerator? node, BehaviorLinks? links) =>
        ActiveGenerators.Unwrap(node) switch
        {
            hkbStateMachine machine => machine,
            hkbBehaviorReferenceGenerator reference => links?.ReferencedMachine(reference),
            _ => null
        };
    internal Scope Of(hkbGenerator node) => owners.TryGetValue(node, out var owner) ? owner :
        throw new InvalidDataException($"No behavior owner for {node.m_name}.");

    internal static hkbGenerator? Generator(hkbGenerator? node, BehaviorLinks? links)
    {
        var target = ActiveGenerators.Unwrap(node);
        if (target is not hkbBehaviorReferenceGenerator reference) return target;
        if (links == null || !links.targets.TryGetValue(reference, out var file))
            throw new NotSupportedException($"Unresolved behavior {reference.m_behaviorName}.");
        if (reference.m_variableBindingSet?.m_bindings.Count > 0 || file.m_rootGenerator is not hkbStateMachine machine)
            throw new NotSupportedException($"Expected an unbound reference to a state machine: {reference.m_name}.");
        return machine;
    }
}

/// <summary>One event in the replay namespace. Payload is the string data;
/// a missing string pointer and an absent object both have null text.</summary>
public readonly record struct GraphEvent(int EventId, string? Payload = null)
{
    // AF0470 compares the payload object, not its text. This metadata is
    // private to the pump; public event comparisons still use value semantics.
    internal object? PayloadSource { get; init; }
    public bool Equals(GraphEvent other) => EventId == other.EventId && Payload == other.Payload;
    public override int GetHashCode() => HashCode.Combine(EventId, Payload);
}

// ACFC70 translates separately for every active record; a missing name skips
// that record, not its descendants. Outgoing notifications use the reverse map.
internal readonly record struct GraphEvents(Queue<GraphEvent> Queue, BehaviorLinks.Scope? Scope)
{
    public int Local(int id) => Scope?.Local.GetValueOrDefault(id, -1) ?? id;
    public void Enqueue(int id, string? payload = null) =>
        Queue.Enqueue(new(Scope == null ? id : Scope.Global[id], payload));

    public static string? Payload(hkbEventBase e) => e.m_payload switch
    {
        null => null,
        hkbStringEventPayload p when p.GetType() == typeof(hkbStringEventPayload) => p.m_data,
        _ => throw new NotSupportedException($"Unsupported notification payload: {e.m_payload.GetType().Name}.")
    };

    public void Notify(hkbEventBase e)
    {
        if (e.m_id != -1)
            Queue.Enqueue(new(Scope == null ? e.m_id : Scope.Global[e.m_id], Payload(e)) { PayloadSource = e.m_payload });
    }
}
