using HKFBX.Model;
using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

public readonly record struct FootQuery(FootRay Ray, FootRayHit? Hit);
public sealed record FootSample(string Modifier, float Delta, float Offset, float[] Limits,
    FootQuery[] Queries, FootFrame Result)
{
    public FootControlTrack? InputTrack { get; init; }
}

/// <summary>One graph record. Update reads the last completed generation, even if a job was skipped.</summary>
internal sealed class FootRuntime
{
    private readonly hkbFootIkModifier node;
    private readonly Skeleton rig;
    private readonly FootAxes? axes;
    private readonly Variables words;
    private readonly int offset, error;
    private readonly (int Limit, int Error, int Hit, int Planted)[] bindings;
    private FootIk operation;
    private readonly FootResult[] legs;
    private float delta, aggregate;

    public FootRuntime(hkbFootIkModifier node, Skeleton rig, Variables words, Func<string, VariableType, int> bind,
        FootAxes? axes)
    {
        this.node = node;
        this.rig = rig;
        this.words = words;
        this.axes = axes;
        operation = new(rig, node, axes);
        legs = new FootResult[node.m_legs.Count];
        const VariableType real = VariableType.VARIABLE_TYPE_REAL, flag = VariableType.VARIABLE_TYPE_BOOL;
        offset = bind("verticalOffset", real);
        error = bind("errorOut", real);
        bindings = new (int, int, int, int)[legs.Length];
        for (int i = 0; i < legs.Length; i++)
        {
            if (node.m_legs[i].m_ungroundedEvent is { m_payload: not null } or { m_id: < -1 })
                throw new NotSupportedException($"Invalid ungrounded event on {node.m_name}.");
            string path = $"legs:{i}/";
            bindings[i] = (bind(path+"maxAnkleAngleDegrees", real), bind(path+"verticalError", real),
                bind(path+"hitSomething", flag), bind(path+"isPlantedMS", flag));
        }
    }

    public void Activate()
    {
        delta = aggregate = 0;
        Array.Clear(legs);
    }

    public void Deactivate() => operation = new(rig, node, axes);

    public void Update(float step, bool suppressed, GraphEvents events)
    {
        delta = step;
        if (suppressed) return;
        foreach (int id in operation.UngroundedEvents()) events.Enqueue(id);
    }

    public FootSample Generate(BoneTransform[] pose, BoneTransform world, Func<FootRay, FootRayHit?> cast,
        FootProbeScratch? scratch, FootControlTrack? track)
    {
        float shift = offset < 0 ? 0 : words.Real(offset);
        float[] limits = new float[legs.Length];
        for (int i = 0; i < legs.Length; i++)
            limits[i] = bindings[i].Limit < 0 ? node.m_legs[i].m_maxAnkleAngleDegrees : words.Real(bindings[i].Limit);
        List<FootQuery> queries = [];
        var result = operation.Generate(pose, world, delta, shift, limits, ray =>
        {
            var hit = cast(ray);
            queries.Add(new(ray, hit));
            return hit;
        }, track, scratch);
        aggregate = result.Error;
        result.Legs.CopyTo(legs, 0);
        return new(node.m_name, delta, shift, limits, queries.ToArray(), result) { InputTrack = track };
    }

    public void Publish()
    {
        if (error >= 0) words.Set(error, aggregate);
        for (int i = 0; i < legs.Length; i++)
        {
            var b = bindings[i];
            var leg = legs[i];
            if (b.Error >= 0) words.Set(b.Error, leg.VerticalError);
            if (b.Hit >= 0) words.Set(b.Hit, leg.Hit ? 1 : 0);
            if (b.Planted >= 0) words.Set(b.Planted, leg.Planted ? 1 : 0);
        }
    }
}
