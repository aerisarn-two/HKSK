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
    private readonly FootAxes? axes;
    private FootIk? solver;
    private readonly LegFeedback[] feedback;
    private readonly Vector3[] normals;
    public ReadOnlyMemory<LegFeedback> Feedback => feedback;
    /// <summary>AD41C0 preserves +10 normals but invalidates the support history.</summary>
    public ReadOnlySpan<Vector3> Normals => normals;
    public float Error { get; private set; }

    public SceneFootDriver(Skeleton rig, hkbFootIkDriverInfo info, FootAxes? axes = null)
    {
        this.rig = rig;
        this.axes = axes;
        offset = info.m_verticalOffset;
        limits = info.m_legs.Select(l => l.m_maxAnkleAngleDegrees).ToArray();
        feedback = new LegFeedback[limits.Length];
        normals = new Vector3[limits.Length];
        setup = new()
        {
            m_useTrackData = true, m_lockFeetWhenPlanted = info.m_lockFeetWhenPlanted,
            m_useCharacterUpVector = info.m_useCharacterUpVector, m_originalGroundHeightMS = info.m_originalGroundHeightMS,
            m_raycastDistanceUp = info.m_raycastDistanceUp, m_raycastDistanceDown = info.m_raycastDistanceDown,
            m_alignMode = (sbyte)(info.m_isQuadrupedNarrow ? 1 : 0),
            m_sidewaysSampleWidth = info.m_sidewaysSampleWidth, m_forwardAlignFraction = info.m_forwardAlignFraction,
            m_sidewaysAlignFraction = info.m_sidewaysAlignFraction,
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
        Func<FootRay, FootRayHit?> cast, FootProbeScratch? scratch = null)
    {
        if (pass.Reset) { Reset(); return null; }
        if (track == null || local.IsEmpty || limits.Length == 0) return null;
        if (track.Fraction <= 0) { Reset(); return null; }
        if (track.Gains.Length != 12 || !float.IsFinite(track.Fraction) || track.Gains.Any(v => !float.IsFinite(v)) ||
            pass.TimedDelta is not float dt || !float.IsFinite(dt) || dt < 0)
            throw new ArgumentException("Expected a timed scene pass and twelve finite gains.");
        if (track.Gains[8] > 0 && limits.Length > 1 && axes == null && (setup.m_forwardAlignFraction < 1 ||
            setup.m_sidewaysAlignFraction < 1 || setup.m_alignMode != 0 && limits.Length > 2))
            throw new NotSupportedException("Expected character axes for partial or narrow alignment.");
        solver ??= new(rig, setup, axes, normals);
        var result = solver.Generate(local, pass.World!.Value, dt, offset, limits, cast, track, scratch);
        Error = result.Error;
        for (int i = 0; i < feedback.Length; i++)
        {
            var leg = result.Legs[i];
            // The fourth SIMD lane is padding; only XYZ is a ground point.
            Vector3 point = result.SupportHistory.Length == 0 ? default : result.SupportHistory[i];
            feedback[i] = new(new(point, 0), leg.VerticalError, leg.Hit, leg.Planted);
        }
        return result;
    }
}
