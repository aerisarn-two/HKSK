using System.Numerics;
using HKFBX.Model;
using HKX2;
using static HKX2.MotionType;

namespace HKSK.Simulation;

/// <summary>One B9A9C0 call, in physical bone order and Havok units.</summary>
public readonly record struct HardKeyframe(int Bone, Vector3 Origin, Quaternion Rotation,
    Vector3 Linear, Vector3 Angular)
{
    public int Body { get; init; } = Bone;
}

/// <summary>Locked world: motion type 1 or 4 queues operation 4.
/// A null motion type queues operation 19 after an immediate quality-9 write.</summary>
public readonly record struct BodyOperation(int Body, MotionType? MotionType);

/// <summary>Positive AC6FB0 hard-keyframe pass. Supply one sweep per
/// physical bone in body order. Motion types must already match the
/// assignments; this computes velocity writes, not body conversions.</summary>
public sealed record RagdollHardDrive(HardKeyframe[] Commands, RagdollDriveState State)
{
    public BodyOperation[] Operations { get; private init; } = [];
    public (int Constraint, bool Enable)[] Changes { get; private init; } = [];

    public static RagdollHardDrive Apply(RagdollMapper forward, RagdollPose animation, float characterScale,
        float delta, ReadOnlySpan<SweptBody> bodies, ReadOnlySpan<bool> protectedBodies, RagdollDriveState state) =>
        Run(forward, animation, characterScale, delta, bodies, protectedBodies, state, null, []);

    /// <summary>AC7942 tests keyframe flags by body slot. AC8140 instead
    /// uses the bone-to-body map, skipping missing and protected entries.
    /// A body can receive multiple velocity writes before the queue drains.</summary>
    public static RagdollHardDrive Locked(RagdollMapper forward, RagdollPose animation, float characterScale,
        float delta, ReadOnlySpan<SweptBody> bodies, RagdollLinks links, ReadOnlySpan<bool> qualityMask,
        RagdollDriveState state)
    {
        if (links.MotionTypes.Length != bodies.Length || qualityMask.Length != bodies.Length ||
            links.BoneToBody.Length != forward.TargetCount || links.TranslationLocked.Length != forward.TargetCount ||
            links.BoneToBody.Any(i => i >= links.MotionTypes.Length))
            throw new ArgumentException("Expected valid body slots, motion types, locks and quality mask.");
        return Run(forward, animation, characterScale, delta, bodies, links.Protected, state, links, qualityMask);
    }

    private static RagdollHardDrive Run(RagdollMapper forward, RagdollPose animation, float characterScale,
        float delta, ReadOnlySpan<SweptBody> bodies, ReadOnlySpan<bool> protectedBodies, RagdollDriveState state,
        RagdollLinks? links, ReadOnlySpan<bool> qualityMask)
    {
        var controls = animation.Controls ?? throw new ArgumentException("Expected powered tracks.");
        int count = forward.TargetCount;
        if (!(delta > 0 && float.IsFinite(delta)) || bodies.Length > count || links == null && bodies.Length != count ||
            count != controls.BoneCount || protectedBodies.Length != bodies.Length)
            throw new ArgumentException("Expected compatible body and bone counts and a positive step.");
        var f = controls.Fractions;
        if (f.Powered != 1 || f.Rigid != 0 || f.Keyframed is not (0 or 1) || f.Targets is not (0 or 1))
            throw new NotSupportedException("Expected powered-only drive with optional unit keyframe tracks.");
        var locals = forward.DriveLocals(animation.Locals, characterScale);
        var root = animation.World with
        {
            Translation = animation.World.Translation * (1f / CharacterJump.ToGame), Scale = Vector3.One
        };
        return Resolve(forward, controls, root, locals, delta, bodies, protectedBodies,
            state with { Powered = true, Rigid = false, PreviousRigid = 0 }, links, qualityMask);
    }

    // AC81B9 reconstructs from the same physical locals the controller
    // and motors consumed, including any AC7F90 blend from the world cache.
    internal static RagdollHardDrive Resolve(RagdollMapper forward, RagdollControls controls,
        BoneTransform root, BoneTransform[] locals, float delta, ReadOnlySpan<SweptBody> bodies,
        ReadOnlySpan<bool> protectedBodies, RagdollDriveState state, RagdollLinks? links, ReadOnlySpan<bool> qualityMask)
    {
        int count = forward.TargetCount;
        BoneTransform[]? world = null;
        // AC75AD requires track 8 strictly above one. Unit masks alone
        // do not override an assigned motor. Track 9 writes in slot order.
        var targets = new KeyframeTarget?[count];
        foreach (var target in controls.Targets ?? []) targets[target.Bone] = target;
        bool Keyed(int i) => controls.Powered?[i] == null && controls.Rigid?[i] == null || targets[i] != null;
        List<BodyOperation> operations = [];
        if (links != null)
            for (int i = 0; i < bodies.Length; i++)
            {
                if (protectedBodies[i] || Keyed(i) == (links.MotionTypes[i] == MOTION_KEYFRAMED)) continue;
                operations.Add(new(i, Keyed(i) ? MOTION_KEYFRAMED : MOTION_DYNAMIC));
                if (Keyed(i) && qualityMask[i]) operations.Add(new(i, null));
            }
        List<HardKeyframe> commands = [];
        for (int i = 0; i < count; i++)
        {
            int body = links?.BoneToBody[i] ?? i;
            if (body < 0 || protectedBodies[body] || !Keyed(i)) continue;
            Vector3 origin;
            Quaternion rotation;
            if (targets[i] is { } explicitTarget)
            {
                var p = explicitTarget.Position;
                origin = new(p.X, p.Y, p.Z);
                rotation = explicitTarget.Rotation;
            }
            else
            {
                world ??= forward.TargetWorld(root, locals);
                origin = world[i].Translation;
                rotation = world[i].Rotation;
            }
            var (linear, angular) = bodies[body].Keyframe(origin, rotation, 1 / delta);
            commands.Add(new(i, origin, rotation, linear, angular) { Body = body });
        }
        return new(commands.ToArray(), state with
        {
            AllKeyframed = state.AllKeyframed || commands.Count == count
        }) { Operations = operations.ToArray(), Changes = links?.ConstraintChanges() ?? [] };
    }
}
