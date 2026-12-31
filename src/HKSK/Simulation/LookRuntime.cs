using System.Numerics;
using HKFBX.Model;
using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

public readonly record struct LookSample(string Modifier, float Delta, Vector4 Target, Vector3? Camera,
    bool Tracking, bool Valid, bool Outside, int? Raised);

/// <summary>Private binding destination and filter history of one look-at record.</summary>
internal sealed class LookRuntime
{
    private readonly BSLookAtModifier copy;
    private readonly Skeleton rig;
    private readonly List<Action> inputs = [];
    private LookAt? solver;
    private float delta;
    public int Output { get; }
    public string? Payload { get; }
    public bool Outside => solver?.Outside == true;

    public LookRuntime(BSLookAtModifier saved, Skeleton rig, Variables words,
        Func<string, VariableType, int> bind)
    {
        this.rig = rig;
        if (saved.m_targetOutOfLimitEvent.m_id < -1)
            throw new NotSupportedException($"Unsupported look-at event on {saved.m_name}.");
        Payload = GraphEvents.Payload(saved.m_targetOutOfLimitEvent);
        copy = new()
        {
            m_name = saved.m_name, m_targetOutOfLimitEvent = saved.m_targetOutOfLimitEvent,
            m_bones = Bones("bones", saved.m_bones), m_eyeBones = Bones("eyeBones", saved.m_eyeBones),
            m_lookAtTarget = saved.m_lookAtTarget, m_targetLocation = saved.m_targetLocation,
            m_limitAngleDegrees = saved.m_limitAngleDegrees,
            m_limitAngleThresholdDegrees = saved.m_limitAngleThresholdDegrees,
            m_continueLookOutsideOfLimit = saved.m_continueLookOutsideOfLimit,
            m_useBoneGains = saved.m_useBoneGains, m_onGain = saved.m_onGain, m_offGain = saved.m_offGain,
            m_lookAtCamera = saved.m_lookAtCamera, m_lookAtCameraX = saved.m_lookAtCameraX,
            m_lookAtCameraY = saved.m_lookAtCameraY, m_lookAtCameraZ = saved.m_lookAtCameraZ
        };
        int target = bind("targetLocation", VariableType.VARIABLE_TYPE_VECTOR4);
        if (target >= 0) inputs.Add(() => copy.m_targetLocation = words.Vector(target));
        Output = bind("targetOutsideLimits", VariableType.VARIABLE_TYPE_BOOL);
        Flag("lookAtTarget", v => copy.m_lookAtTarget = v);
        Flag("continueLookOutsideOfLimit", v => copy.m_continueLookOutsideOfLimit = v);
        Flag("useBoneGains", v => copy.m_useBoneGains = v);
        Flag("lookAtCamera", v => copy.m_lookAtCamera = v);
        Real("limitAngleDegrees", v => copy.m_limitAngleDegrees = v);
        Real("limitAngleThresholdDegrees", v => copy.m_limitAngleThresholdDegrees = v);
        Real("onGain", v => copy.m_onGain = v);
        Real("offGain", v => copy.m_offGain = v);
        Real("lookAtCameraX", v => copy.m_lookAtCameraX = v);
        Real("lookAtCameraY", v => copy.m_lookAtCameraY = v);
        Real("lookAtCameraZ", v => copy.m_lookAtCameraZ = v);

        void Flag(string path, Action<bool> set)
        {
            int index = bind(path, VariableType.VARIABLE_TYPE_BOOL);
            if (index >= 0) inputs.Add(() => set(words.Bool(index)));
        }
        void Real(string path, Action<float> set)
        {
            int index = bind(path, VariableType.VARIABLE_TYPE_REAL);
            if (index >= 0) inputs.Add(() => set(words.Real(index)));
        }
        BSLookAtModifierBoneData[] Bones(string path, IList<BSLookAtModifierBoneData> bones) =>
            bones.Select((b, i) =>
            {
                var bone = new BSLookAtModifierBoneData
                {
                    m_index = b.m_index, m_enabled = b.m_enabled, m_fwdAxisLS = b.m_fwdAxisLS,
                    m_onGain = b.m_onGain, m_offGain = b.m_offGain, m_limitAngleDegrees = b.m_limitAngleDegrees
                };
                Flag($"{path}:{i}/enabled", v => bone.m_enabled = v);
                Real($"{path}:{i}/onGain", v => bone.m_onGain = v);
                Real($"{path}:{i}/offGain", v => bone.m_offGain = v);
                return bone;
            }).ToArray();
    }

    public void Activate()
    {
        solver = new(rig, copy);
        delta = 0;
    }

    public void Deactivate() => solver = null;
    public void Update(float step) => delta = step;

    public LookSample Generate(Span<BoneTransform> pose, BoneTransform world)
    {
        foreach (var read in inputs) read();
        var target = copy.m_targetLocation;
        Vector3? camera = copy.m_lookAtCamera ? new(copy.m_lookAtCameraX, copy.m_lookAtCameraY, copy.m_lookAtCameraZ) : null;
        var raised = solver!.Apply(pose, world, delta, copy.m_lookAtTarget, new(target.X, target.Y, target.Z), camera);
        return new(copy.m_name, delta, target, camera, copy.m_lookAtTarget, solver.Valid, Outside, raised);
    }
}
