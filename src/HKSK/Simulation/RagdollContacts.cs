using HKX2;

namespace HKSK.Simulation;

/// <summary>One externally observed contact point. A and B are ragdoll bone
/// indices; -1 denotes a body outside this ragdoll. Distance is signed.</summary>
public readonly record struct RagdollContact(int A, int B, float Distance);

public readonly record struct ContactUpdate(string Modifier, IReadOnlyList<int> Bodies,
    bool Hit, int? Raised, bool Suppressed);

/// <summary>Live body registrations at the boundary before the first FIFO pass.
/// The caller supplies contact points, not already filtered animation events.</summary>
internal sealed class RagdollContacts
{
    private readonly int[]? map;
    private readonly List<Listener> active = [];
    public List<ContactUpdate> Updates { get; } = [];

    public RagdollContacts(IEnumerable<int>? bodyMap, int? count)
    {
        map = bodyMap?.ToArray();
        if (map != null && (map.Length != count || map.Any(i => i < -1)))
            throw new ArgumentException("Expected one body ID or -1 per ragdoll bone.");
    }

    private sealed class Listener(int[] bodies)
    {
        public IReadOnlyList<int> Bodies { get; } = Array.AsReadOnly(bodies);
        public bool Hit;
    }

    public ModifierAction Bind(BSRagdollContactListenerModifier node, GraphEvents events)
    {
        var signal = node.m_contactEvent;
        if (map == null || signal.m_id < -1 ||
            node.m_bones?.m_variableBindingSet?.m_bindings.Count > 0 ||
            node.m_bones?.m_boneIndices.Any(i => (uint)i >= map.Length) == true)
            throw new NotSupportedException($"Expected a body map, fixed listener bones and a valid event on {node.m_name}.");
        string? payload = GraphEvents.Payload(signal);
        // BB25D9 resolves the body map in list order, skipping missing bodies.
        var listener = new Listener((node.m_bones?.m_boneIndices ?? [])
            .Select(i => map[i]).Where(i => i >= 0).ToArray());
        return (pass, _, suppressed, _) =>
        {
            if (pass == ModifierPass.Activate)
            {
                listener.Hit = false; // fresh clone, including gate re-entry
                active.Add(listener);
            }
            else if (pass == ModifierPass.Deactivate) active.Remove(listener);
            else if (pass == ModifierPass.Update)
            {
                // BB2370 coalesces all callbacks since the previous update.
                int? raised = listener.Hit && signal.m_id != -1 ? signal.m_id : null;
                if (!suppressed && raised.HasValue) events.Enqueue(raised.Value, payload);
                Updates.Add(new(node.m_name, listener.Bodies, listener.Hit, raised, suppressed));
                listener.Hit = false;
            }
        };
    }

    public void Begin(IReadOnlyList<RagdollContact>? points)
    {
        Updates.Clear();
        if (points == null || points.Count == 0) return;
        int Body(int bone) => bone == -1 ? -1 :
            map != null && (uint)bone < map.Length && map[bone] >= 0 ? map[bone] :
            throw new InvalidDataException($"No rigid body for contact bone {bone}.");
        // Validate the batch before setting any persistent latch.
        foreach (var point in points)
        {
            if (!float.IsFinite(point.Distance) || point.A == -1 && point.B == -1)
                throw new InvalidDataException("Expected a finite contact distance and at least one ragdoll bone.");
            Body(point.A);
            Body(point.B);
        }
        foreach (var point in points)
        {
            if (point.Distance >= 0) continue;
            int a = Body(point.A), b = Body(point.B);
            // Only registered bodies dispatch callbacks. BB2470 then rejects
            // a pair if both pointers occur in this listener's own body list.
            foreach (var listener in active)
                listener.Hit |= listener.Bodies.Contains(a) != listener.Bodies.Contains(b);
        }
    }
}
