using System.Numerics;
using HKFBX.Model;
using HKX2;

namespace HKSK.Simulation;

/// <summary>One persistent character foot driver (AD2300). Supply the
/// temporary output's track 11, not a modifier's private control track.
/// Dense Z-up, unit world scale and independent legs.</summary>
public sealed class SceneFootDriver
{
    private readonly Skeleton rig;
    private readonly hkbFootIkModifier setup;
    private readonly float[] limits;
    private readonly float offset;
    private FootIk? solver;
    private readonly LegFeedback[] feedback;
    public ReadOnlyMemory<LegFeedback> Feedback => feedback;
    public float Error { get; private set; }

    public SceneFootDriver(Skeleton rig, hkbFootIkDriverInfo info)
    {
        this.rig = rig;
        offset = info.m_verticalOffset;
        limits = info.m_legs.Select(l => l.m_maxAnkleAngleDegrees).ToArray();
        feedback = new LegFeedback[limits.Length];
        setup = new()
        {
            m_useTrackData = true, m_lockFeetWhenPlanted = info.m_lockFeetWhenPlanted,
            m_useCharacterUpVector = info.m_useCharacterUpVector, m_originalGroundHeightMS = info.m_originalGroundHeightMS,
            m_raycastDistanceUp = info.m_raycastDistanceUp, m_raycastDistanceDown = info.m_raycastDistanceDown,
            m_collisionFilterInfo = info.m_collisionFilterInfo, m_legs = []
        };
        foreach (var l in info.m_legs)
            setup.m_legs.Add(new()
            {
                m_hipIndex = l.m_hipIndex, m_kneeIndex = l.m_kneeIndex, m_ankleIndex = l.m_ankleIndex,
                m_footEndLS = l.m_footEndLS, m_kneeAxisLS = l.m_kneeAxisLS,
                m_footPlantedAnkleHeightMS = l.m_footPlantedAnkleHeightMS,
                m_footRaisedAnkleHeightMS = l.m_footRaisedAnkleHeightMS,
                m_minAnkleHeightMS = l.m_minAnkleHeightMS, m_maxAnkleHeightMS = l.m_maxAnkleHeightMS,
                m_minKneeAngleDegrees = l.m_minKneeAngleDegrees, m_maxKneeAngleDegrees = l.m_maxKneeAngleDegrees
            });
    }

    public void Reset()
    {
        solver = null;
        Error = 0;
        Array.Clear(feedback);
    }

    /// <summary>Run once per publication on the private local prefix.
    /// Missing track 11 skips the solve; a present zero fraction resets it.
    /// The temporary world result does not replace the transform event.</summary>
    public FootFrame? Step(SceneFootPass pass, Span<BoneTransform> local, FootControlTrack? track,
        Func<FootRay, FootRayHit?> cast)
    {
        if (pass.Reset) { Reset(); return null; }
        if (track == null || local.IsEmpty || limits.Length == 0) return null;
        if (track.Fraction <= 0) { Reset(); return null; }
        if (track.Gains.Length != 12 || !float.IsFinite(track.Fraction) || track.Gains.Any(v => !float.IsFinite(v)) ||
            pass.TimedDelta is not float dt || !float.IsFinite(dt) || dt < 0)
            throw new ArgumentException("Expected a timed scene pass and twelve finite gains.");
        if (track.Gains[8] != 0)
            throw new NotSupportedException("Scene alignment gains are not verified.");
        solver ??= new(rig, setup, null, scene: true);
        var result = solver.Generate(local, pass.World!.Value, dt, offset, limits, cast, track);
        Error = result.Error;
        for (int i = 0; i < feedback.Length; i++)
        {
            var leg = result.Legs[i];
            feedback[i] = new(Vector4.Zero, leg.VerticalError, leg.Hit, leg.Planted);
        }
        return result;
    }
}
