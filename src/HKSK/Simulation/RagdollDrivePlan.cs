using System.Numerics;
using HKFBX.Model;
using HKX2;
using static HKX2.MotionType;

namespace HKSK.Simulation;

public readonly record struct RagdollConstraint(int First, int Second, bool Enabled);

/// <summary>AC8590 reads the two bodies' motion types after requesting
/// dynamic motion. In a locked world those requests are still queued.</summary>
public sealed record RagdollLinks(MotionType[] MotionTypes, bool[] Protected, int[] BoneToBody,
    bool[] TranslationLocked, RagdollConstraint[] Constraints)
{
    public (int[] Dynamic, (int Constraint, bool Enable)[] Changes) LockedCommands()
    {
        if (Protected.Length != MotionTypes.Length || BoneToBody.Length != TranslationLocked.Length)
            throw new ArgumentException("Expected one protection flag per body and one lock per bone.");
        List<int> dynamicBodies = [];
        for (int i = 0; i < MotionTypes.Length; i++)
            if (MotionTypes[i] == MOTION_KEYFRAMED && !Protected[i]) dynamicBodies.Add(i);
        return (dynamicBodies.ToArray(), ConstraintChanges());
    }

    internal (int Constraint, bool Enable)[] ConstraintChanges()
    {
        List<(int, bool)> changes = [];
        for (int i = 0; i < Constraints.Length; i++)
        {
            var (first, second, enabled) = Constraints[i];
            if (MotionTypes[first] is MOTION_KEYFRAMED or MOTION_FIXED &&
                MotionTypes[second] is MOTION_KEYFRAMED or MOTION_FIXED)
            {
                if (enabled) changes.Add((i, false));
            }
            else if (!enabled)
            {
                // AC8A24 looks up only the first endpoint, in skeleton order.
                int bone = Array.IndexOf(BoneToBody, first);
                if (bone >= 0 && TranslationLocked[bone]) changes.Add((i, true));
            }
        }
        return changes.ToArray();
    }
}

public sealed record RagdollRelease(BoneTransform Character, BoneTransform[] Locals);

/// <summary>Driver update for an already initialized instance. Initialize
/// means ACA320 was called; ResetDriver and ResetRigid are +C4 and +C5.</summary>
public sealed record RagdollPreStep(RagdollDriveState State, ModelMode Mode, float Elapsed,
    bool Initialize, bool ResetDriver, bool ResetRigid, RagdollRelease? Release);

/// <summary>BCA840 chooses the route before interpolating tracks. A null
/// older output is distinct from an allocated output with cleared tracks.</summary>
public sealed record RagdollDrivePlan(bool Full, bool ScannedOlder, bool Interpolated, RagdollControls Controls)
{
    // BDA2C0 with the default global byte at 20C5C70. Missing powered
    // controls select the full path, even if all other tracks are empty.
    private static bool NeedsFull(RagdollControls? output)
    {
        if (output == null) return false;
        var f = output.Fractions;
        if (f.Rigid > 0 || f.Keyframed > 0 || f.Targets > 0 || !(f.Powered > 0)) return true;
        return output.Powered!.Any(p => p != null && p.MaxForce != 0 && !float.IsNaN(p.MaxForce));
    }

    public static RagdollDrivePlan Select(RagdollControls current, RagdollControls? older,
        Vector2 weights, float fraction, bool olderPoseActive = true)
    {
        bool scan = !NeedsFull(current);
        bool full = !scan || NeedsFull(older);
        if (!full || older == null || !olderPoseActive) return new(full, scan, false, current);
        float w = weights.Y + (weights.X-weights.Y)*fraction;
        if (!(w >= 0 && w <= 1)) throw new ArgumentOutOfRangeException(nameof(fraction));
        // BCCD60 calls AED200 directly, without a transition's pose replacement.
        var controls = RagdollControls.Combine([(new(older, null), 1-w), (new(current, null), w)], 1);
        return new(true, scan, true, controls!);
    }

    /// <summary>AC6FB0 / AC8590 with +C4 clear and no automatic instance
    /// removal. A release snapshots the full character, not the output prefix.</summary>
    public RagdollPreStep Advance(RagdollDriveState state, ModelMode mode, ModelMode fallback,
        float elapsed, float delta, bool enabled, BoneTransform character, ReadOnlySpan<BoneTransform> locals)
    {
        if (!enabled) return new(state, mode, elapsed, false, false, false, null);
        var f = Controls.Fractions;
        if (delta <= 0)
            return new(state with { Powered = f.Powered > 0, Rigid = Full && f.Rigid > 0 },
                mode, elapsed, true, false, false, null);
        mode = Controls.WorldFromModel ?? fallback;
        if (!Full)
            return new(state with { Powered = true, Rigid = false, PreviousRigid = 0 },
                mode, 0, true, false, true, null);
        if (state.Powered || state.Rigid || f.Powered > 0 || f.Rigid > 0)
            throw new NotSupportedException("Active full drive requires the motor and rigid-body solver.");
        if (locals.IsEmpty) throw new ArgumentException("Expected full character locals for release.");
        return new(state, mode, elapsed + delta, false, true, true, new(character, locals.ToArray()));
    }
}
