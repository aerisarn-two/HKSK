using System.Numerics;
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
    private readonly int offset;
    private readonly List<Action> inputs = [], outputs = [];
    private Vector4 errorTranslation;
    private Quaternion alignment;
    private readonly int[] ankleLimits;
    private FootIk? operation;
    private readonly FootResult[] legs;
    private float delta, aggregate;

    public FootRuntime(hkbFootIkModifier node, Skeleton rig, Variables words, Func<string, VariableType, int> bind,
        FootAxes? axes)
    {
        // B0AAF0 owns the gains and leg array. Never mutate the saved
        // object: a second character can have a different setup and history.
        var g = node.m_gains;
        this.node = new()
        {
            m_name = node.m_name, m_useTrackData = node.m_useTrackData,
            m_useCharacterUpVector = node.m_useCharacterUpVector, m_lockFeetWhenPlanted = node.m_lockFeetWhenPlanted,
            m_raycastDistanceUp = node.m_raycastDistanceUp, m_raycastDistanceDown = node.m_raycastDistanceDown,
            m_originalGroundHeightMS = node.m_originalGroundHeightMS, m_collisionFilterInfo = node.m_collisionFilterInfo,
            m_forwardAlignFraction = node.m_forwardAlignFraction, m_sidewaysAlignFraction = node.m_sidewaysAlignFraction,
            m_sidewaysSampleWidth = node.m_sidewaysSampleWidth, m_alignMode = node.m_alignMode,
            m_errorOutTranslation = node.m_errorOutTranslation, m_alignWithGroundRotation = node.m_alignWithGroundRotation,
            m_gains = new()
            {
                m_onOffGain = g.m_onOffGain, m_groundAscendingGain = g.m_groundAscendingGain,
                m_groundDescendingGain = g.m_groundDescendingGain, m_footPlantedGain = g.m_footPlantedGain,
                m_footRaisedGain = g.m_footRaisedGain, m_footUnlockGain = g.m_footUnlockGain,
                m_worldFromModelFeedbackGain = g.m_worldFromModelFeedbackGain, m_errorUpDownBias = g.m_errorUpDownBias,
                m_alignWorldFromModelGain = g.m_alignWorldFromModelGain, m_hipOrientationGain = g.m_hipOrientationGain,
                m_maxKneeAngleDifference = g.m_maxKneeAngleDifference, m_ankleOrientationGain = g.m_ankleOrientationGain
            },
            m_legs = node.m_legs.Select(l => new hkbFootIkModifierLeg
            {
                m_hipIndex = l.m_hipIndex, m_kneeIndex = l.m_kneeIndex, m_ankleIndex = l.m_ankleIndex,
                m_kneeAxisLS = l.m_kneeAxisLS, m_footEndLS = l.m_footEndLS, m_ungroundedEvent = l.m_ungroundedEvent,
                m_isOriginalAnkleTransformMSSet = l.m_isOriginalAnkleTransformMSSet,
                m_footPlantedAnkleHeightMS = l.m_footPlantedAnkleHeightMS, m_footRaisedAnkleHeightMS = l.m_footRaisedAnkleHeightMS,
                m_maxAnkleHeightMS = l.m_maxAnkleHeightMS, m_minAnkleHeightMS = l.m_minAnkleHeightMS,
                m_maxKneeAngleDegrees = l.m_maxKneeAngleDegrees, m_minKneeAngleDegrees = l.m_minKneeAngleDegrees,
                m_maxAnkleAngleDegrees = l.m_maxAnkleAngleDegrees
            }).ToArray()
        };
        errorTranslation = node.m_errorOutTranslation;
        alignment = node.m_alignWithGroundRotation;
        this.rig = rig;
        this.words = words;
        this.axes = axes;
        legs = new FootResult[node.m_legs.Count];
        const VariableType real = VariableType.VARIABLE_TYPE_REAL, flag = VariableType.VARIABLE_TYPE_BOOL;
        offset = bind("verticalOffset", real);
        Dictionary<string,Action> publish = [];
        void Output(string path, VariableType type, Action<int> set)
        {
            int index = bind(path,type);
            if (index >= 0) publish.Add(path, () => set(index));
        }
        Output("errorOut", real, i => words.Set(i,aggregate));
        Output("errorOutTranslation", VariableType.VARIABLE_TYPE_VECTOR4, i => words.SetVector(i,errorTranslation));
        Output("alignWithGroundRotation", VariableType.VARIABLE_TYPE_QUATERNION, i => words.SetRotation(i,alignment));
        void Input(string name, Action<float> set)
        {
            int index = bind(name, real);
            if (index >= 0) inputs.Add(() => set(words.Real(index)));
        }
        Input("raycastDistanceUp", v => this.node.m_raycastDistanceUp = v);
        Input("raycastDistanceDown", v => this.node.m_raycastDistanceDown = v);
        var gains = this.node.m_gains;
        Input("gains/onOffGain", v => gains.m_onOffGain = v);
        Input("gains/groundAscendingGain", v => gains.m_groundAscendingGain = v);
        Input("gains/groundDescendingGain", v => gains.m_groundDescendingGain = v);
        Input("gains/footPlantedGain", v => gains.m_footPlantedGain = v);
        Input("gains/footRaisedGain", v => gains.m_footRaisedGain = v);
        Input("gains/footUnlockGain", v => gains.m_footUnlockGain = v);
        Input("gains/worldFromModelFeedbackGain", v => gains.m_worldFromModelFeedbackGain = v);
        Input("gains/errorUpDownBias", v => gains.m_errorUpDownBias = v);
        Input("gains/alignWorldFromModelGain", v => gains.m_alignWorldFromModelGain = v);
        Input("gains/hipOrientationGain", v => gains.m_hipOrientationGain = v);
        Input("gains/maxKneeAngleDifference", v => gains.m_maxKneeAngleDifference = v);
        Input("gains/ankleOrientationGain", v => gains.m_ankleOrientationGain = v);
        ankleLimits = new int[legs.Length];
        for (int i = 0; i < legs.Length; i++)
        {
            string path = $"legs:{i}/";
            var leg = this.node.m_legs[i];
            Input(path+"footPlantedAnkleHeightMS", v => leg.m_footPlantedAnkleHeightMS = v);
            Input(path+"footRaisedAnkleHeightMS", v => leg.m_footRaisedAnkleHeightMS = v);
            Input(path+"maxAnkleHeightMS", v => leg.m_maxAnkleHeightMS = v);
            Input(path+"minAnkleHeightMS", v => leg.m_minAnkleHeightMS = v);
            ankleLimits[i] = bind(path+"maxAnkleAngleDegrees", real);
            int slot = i;
            Output(path+"verticalError", real, j => words.Set(j,legs[slot].VerticalError));
            Output(path+"hitSomething", flag, j => words.Set(j,legs[slot].Hit ? 1 : 0));
            Output(path+"isPlantedMS", flag, j => words.Set(j,legs[slot].Planted ? 1 : 0));
        }
        // Different output variables can target the same root quad.
        foreach (var b in node.m_variableBindingSet?.m_bindings ?? [])
            if (publish.TryGetValue(b.m_memberPath, out var copy)) outputs.Add(copy);
    }

    public void Activate()
    {
        delta = aggregate = 0;
        Array.Clear(legs);
    }

    public void Deactivate() => operation = null;

    public void Update(float step, bool suppressed, GraphEvents events)
    {
        delta = step;
        if (suppressed || operation == null) return;
        foreach (var signal in operation.UngroundedSignals()) events.Enqueue(signal.EventId, signal.Payload);
    }

    public FootSample Generate(BoneTransform[] pose, BoneTransform world, Func<FootRay, FootRayHit?> cast,
        FootProbeScratch? scratch, FootControlTrack? track)
    {
        foreach (var copy in inputs) copy();
        // B0BA65 calls B0D360 once, after the first generation input copy.
        // Planted reporting and the gain filters still read live fields.
        operation ??= new(rig, node, axes);
        float shift = offset < 0 ? 0 : words.Real(offset);
        float[] limits = new float[legs.Length];
        for (int i = 0; i < legs.Length; i++)
            limits[i] = ankleLimits[i] < 0 ? node.m_legs[i].m_maxAnkleAngleDegrees : words.Real(ankleLimits[i]);
        List<FootQuery> queries = [];
        var result = operation.Generate(pose, world, delta, shift, limits, ray =>
        {
            var hit = cast(ray);
            queries.Add(new(ray, hit));
            return hit;
        }, track, scratch);
        aggregate = result.Error;
        if (result.WroteTranslation) errorTranslation = new(result.ErrorTranslation, 0);
        alignment = result.GroundRotation;
        result.Legs.CopyTo(legs, 0);
        return new(node.m_name, delta, shift, limits, queries.ToArray(), result) { InputTrack = track };
    }

    public void Publish()
    {
        foreach (var copy in outputs) copy();
    }
}
