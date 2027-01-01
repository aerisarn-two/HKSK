using System.Numerics;
using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>ACA440 intermediates. AnimationWeight is null for a straight
/// replacement, including an increasing partial drive.</summary>
public sealed record RagdollInsertion(RagdollPose Pose, BoneTransform[] Source,
    BoneTransform[] Mapped, float? AnimationWeight)
{
    /// <summary>ACA66E animation mapped into the physical skeleton for mode 2.</summary>
    public BoneTransform[]? Matched { get; init; }
}

/// <summary>AC8B80 post-step driver with a ragdoll-to-animation mapper.
/// Keep one per driver. Supply physical body snapshots after integration.</summary>
public sealed class RagdollRecovery(RagdollMapper mapper, RagdollMapper? animationToRagdoll = null)
{
    public RagdollCapture? Cache { get; set; }
    public Vector2 Fractions { get; set; }
    public BoneTransform[]? Snapshot { get; private set; }
    /// <summary>Driver +10 in seconds, compared strictly against +C0.</summary>
    public float ReleaseDuration { get; init; }

    internal RagdollMapper Forward(RagdollMotors motors)
    {
        if (animationToRagdoll == null || animationToRagdoll.SourceCount != mapper.TargetCount ||
            animationToRagdoll.TargetCount != mapper.SourceCount || motors.BoneToBody.Length != mapper.SourceCount)
            throw new ArgumentException("Expected paired mappers and one body slot per ragdoll bone.");
        return animationToRagdoll;
    }

    internal BoneTransform[] CompleteDrive(RagdollPose pose)
    {
        var animation = mapper.Complete(pose.Locals);
        Snapshot = null;
        return animation;
    }

    internal MotorTargets Drive(RagdollPose pose, float scale, RagdollMotors motors)
    {
        var forward = Forward(motors);
        var animation = CompleteDrive(pose);
        var physics = forward.DriveLocals(animation, scale);
        // AC78FE: powered-only coverage gives each assigned bone unit
        // gain, independently of the already blended palette values.
        var update = motors.Apply(pose.Controls!.Powered, Enumerable.Repeat(1f, physics.Length).ToArray());
        if (update.Active != 0) motors.Target(physics);
        return new(animation, physics, update);
    }

    private static BoneTransform[] Model(RagdollCapture capture, BoneTransform root) =>
        capture.World.Select(b => RagdollMapper.Relative(root, b)).ToArray();

    /// <summary>Enabled drive. Supply the forward mapper for powered mode 2.
    /// Fractions are ordered rigid, powered (tracks 4 and 6).</summary>
    public RagdollInsertion Insert(ref RagdollDriveState state, RagdollBodies bodies,
        BoneTransform character, RagdollPose animation, Vector2 fractions, ModelMode mode)
    {
        if (!state.Rigid && !state.Powered)
            throw new InvalidOperationException("Use Release for an inactive drive.");
        if (mode.Mode != bodies.ModelMode)
            throw new ArgumentException("Body sampling and insertion modes disagree.");
        BoneTransform[]? matched = null;
        if (mode is { Mode: 2, Bone0: not -1, Bone1: not -1, Bone2: not -1 } &&
            state.Powered && !state.PoseUsed && !state.AllKeyframed)
        {
            if (animationToRagdoll == null || animationToRagdoll.TargetCount != mapper.SourceCount ||
                animationToRagdoll.SourceCount != mapper.TargetCount)
                throw new ArgumentException("Expected the animation-to-ragdoll mapper for powered mode 2.");
            int a = mode.Bone0, b = mode.Bone1, c = mode.Bone2;
            if ((uint)a >= mapper.SourceCount || (uint)b >= mapper.SourceCount || (uint)c >= mapper.SourceCount ||
                a == b || a == c || b == c) throw new InvalidDataException("Invalid matching bones.");
            matched = animationToRagdoll.Map(mapper.Complete(animation.Locals));
        }
        Snapshot = null;
        Cache = bodies.Capture(character);
        var previous = Fractions;
        Fractions = Vector2.Max(fractions, Vector2.Zero);
        if (state.PoseUsed || state.AllKeyframed) return new(animation, [], [], null);

        var world = animation.World;
        if (matched != null)
        {
            MatchPoints Points(BoneTransform[] p) => new(p[mode.Bone0].Translation, p[mode.Bone1].Translation,
                p[mode.Bone2].Translation);
            world = GetUp.Align(Points(matched), Points(Cache.World));
        }
        if (mode.Mode == 4) world = Cache.Basis with { Scale = new Vector3(world.Scale.X) };
        var source = Model(Cache, world);
        var (mapped, local) = mapper.FromBodies(source, animation.Locals, false);
        // ACA98D: a declining track only fades if the other is off
        // or also declining. A handoff can fully replace the animation.
        bool rigidDown = Fractions.X < previous.X, poweredDown = Fractions.Y < previous.Y;
        float? weight = rigidDown && Fractions.Y == 0 || poweredDown && Fractions.X == 0 || rigidDown && poweredDown
            ? 1 - Math.Max(Fractions.X, Fractions.Y) : null;
        for (int i = 0; i < local.Length; i++)
        {
            var value = weight is float t ? MotionClip.Blend(local[i], animation.Locals[i], t) : local[i];
            local[i] = value with { Scale = animation.Locals[i].Scale };
        }
        state = state with { PoseUsed = true };
        return new(animation with { World = world, Locals = local }, source, mapped, weight) { Matched = matched };
    }

    /// <summary>AC9DD0 snapshots once, before the duration test. The first
    /// active fade releases the world cache but keeps the local snapshot.</summary>
    public RagdollPose Release(RagdollPose animation, float elapsed, float duration)
    {
        Fractions = Vector2.Zero;
        if (Snapshot == null && Cache != null)
            Snapshot = mapper.FromBodies(Model(Cache, animation.World), animation.Locals, true).Local;
        if (!(duration > elapsed)) return animation;
        Cache = null;
        if (Snapshot == null) return animation;
        if (animation.Locals.Length > Snapshot.Length)
            throw new NotSupportedException("Release prefix exceeds the initialized snapshot.");
        var local = new BoneTransform[animation.Locals.Length];
        for (int i = 0; i < local.Length; i++)
            local[i] = MotionClip.Blend(Snapshot[i], animation.Locals[i], elapsed / duration);
        return animation with { Locals = local };
    }
}
