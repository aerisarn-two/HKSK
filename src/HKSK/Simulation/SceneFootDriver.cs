using System.Numerics;
using HKFBX.Model;
using HKX2;

namespace HKSK.Simulation;

/// <summary>One character's twelve-track output and persistent scene query service.</summary>
public sealed record SceneFootBinding(SceneFootDriver Driver, Func<FootRay, FootRayHit?>? Cast,
    FootProbeScratch? Scratch = null);

/// <summary>One persistent character foot driver (AD2300). Supply the
/// temporary output's track 11, not a modifier's private control track.
/// Z-up, positive uniform world scale and independent legs.</summary>
public sealed class SceneFootDriver
{
    private readonly Skeleton rig;
    private readonly hkbFootIkModifier setup;
    private readonly float[] limits;
    private readonly float offset;
    private readonly FootAxes? axes;
    private readonly BoneTransform[] work;
    private FootIk? solver;
    private readonly LegFeedback[] feedback;
    private readonly Vector3[] normals;
    public ReadOnlyMemory<LegFeedback> Feedback => feedback;
    internal IReadOnlyList<LegFeedback> WriterFeedback => feedback;
    /// <summary>AD41C0 preserves +10 normals but invalidates the support history.</summary>
    public ReadOnlySpan<Vector3> Normals => normals;
    public float Error { get; private set; }
    /// <summary>Driver +20, retained when the feedback write is skipped.</summary>
    public Vector3 ErrorTranslation { get; private set; }
    public bool Disabled { get; private set; }

    /// <summary>AD2426 and AD7F70. A registered provider wins even if its rays miss.</summary>
    public static Func<FootRay, FootRayHit?>? ResolveCaster(SkyrimFootCaster? registered,
        Func<FootRay, FootRayHit?>? character, Func<FootRay, FootRayHit?>? world) =>
        registered != null ? registered.Cast : character ?? world;

    public void SetDisabled(bool disabled)
    {
        Disabled = disabled;
        if (disabled) Reset();
    }

    public SceneFootDriver(Skeleton rig, hkbFootIkDriverInfo info, FootAxes? axes = null)
    {
        this.rig = rig;
        this.axes = axes;
        work = new BoneTransform[rig.Count];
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
    /// The temporary world result does not replace the transform event.
    /// Supply characterScale from character +88 on each call; the solver
    /// captures it on initialization. A nonempty validity span represents
    /// a sparse input prefix and is promoted to dense on a successful solve.</summary>
    public FootFrame? Step(SceneFootPass pass, Span<BoneTransform> local, FootControlTrack? track,
        Func<FootRay, FootRayHit?>? cast, FootProbeScratch? scratch = null, float characterScale = 1,
        Span<bool> valid = default)
    {
        if (pass.Skipped) return null;
        if (pass.Reset) { Reset(); return null; }
        if (Disabled || track == null || local.IsEmpty || limits.Length == 0) return null;
        if (track.Fraction <= 0) { Reset(); return null; }
        if (cast == null) return null;
        if (track.Gains.Length != 12 || !float.IsFinite(track.Fraction) || track.Gains.Any(v => !float.IsFinite(v)) ||
            pass.TimedDelta is not float dt || !float.IsFinite(dt) || dt < 0)
            throw new ArgumentException("Expected a timed scene pass and twelve finite gains.");
        if (track.Gains[8] > 0 && limits.Length > 1 && axes == null && (setup.m_forwardAlignFraction < 1 ||
            setup.m_sidewaysAlignFraction < 1 || setup.m_alignMode != 0 && limits.Length > 2))
            throw new NotSupportedException("Expected character axes for partial or narrow alignment.");
        var world = pass.World!.Value;
        float scale = world.Scale.X;
        if (!(scale > 0 && float.IsFinite(scale) && characterScale > 0 && float.IsFinite(characterScale)) ||
            world.Scale != new Vector3(scale))
            throw new NotSupportedException("Expected positive uniform foot driver scales.");
        if (local.Length > rig.Count || !valid.IsEmpty && valid.Length != local.Length)
            throw new ArgumentException("Expected a skeleton prefix with matching validity.");

        solver ??= new(rig, setup, axes, normals, characterScale, ErrorTranslation);
        // BF06E0 scales the supplied prefix before AD8720 fills missing
        // locals and the rest of the skeleton from the raw reference pose.
        local.CopyTo(work);
        ScalePrefix(work.AsSpan(0, local.Length), scale);
        for (int i = 0; i < valid.Length; i++)
            if (!valid[i]) work[i] = rig.Bones[i].ReferencePose;
        for (int i = local.Length; i < work.Length; i++)
            work[i] = rig.Bones[i].ReferencePose;
        bool suppress = pass.HasTrack12Driver && pass.Track12Fraction > 0;
        var result = solver.Generate(work, world with { Scale = Vector3.One }, dt, offset, limits, cast, track, scratch,
            suppress);
        ErrorTranslation = result.ErrorTranslation;
        work.AsSpan(0, local.Length).CopyTo(local);
        valid.Fill(true);
        ScalePrefix(local, 1 / scale);
        Error = result.Error;
        for (int i = 0; i < feedback.Length; i++)
        {
            var leg = result.Legs[i];
            // The fourth SIMD lane is padding; only XYZ is a ground point.
            Vector3 point = result.SupportHistory.Length == 0 ? default : result.SupportHistory[i];
            feedback[i] = new(new(point, 0), leg.VerticalError, leg.Hit, leg.Planted);
        }
        return scale == 1 ? result : result with { World = result.World with { Scale = world.Scale } };
    }

    private static void ScalePrefix(Span<BoneTransform> local, float scale)
    {
        if (scale == 1) return;
        for (int i = 0; i < local.Length; i++)
            local[i] = local[i] with { Translation = local[i].Translation * scale };
        local[0] = local[0] with { Scale = local[0].Scale * scale };
    }
}
