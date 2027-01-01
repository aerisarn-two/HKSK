using System.Numerics;
using HKFBX.Model;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>AC96D0 positions the bodies before ACA320 checks the identity
/// of the controller's instance. Frames and velocities are in Havok units.</summary>
public sealed record RagdollStart(BoneTransform[] Mapped, BoneTransform[]? Previous,
    RagdollBodyFrame[] Frames, HierarchyBody[] Bodies, bool Created);

/// <summary>One initialized driver with a locked world, dynamic bodies
/// in skeleton order and an unchanged rig. Retain across releases.</summary>
public sealed class RagdollActivation
{
    public object? Instance { get; private set; }
    public RagdollHierarchy? Controller { get; private set; }

    /// <summary>Call when +C4 is set. The presence of a release snapshot
    /// selects current character locals even for a nonpositive delta.</summary>
    public RagdollStart Initialize(object instance, RagdollMapper forward, RagdollPose output,
        ReadOnlySpan<BoneTransform> reference, ReadOnlySpan<BoneTransform> characterLocals,
        float characterScale, float delta, ReadOnlySpan<SweptBody> sweeps, RagdollRelease? release = null)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (reference.Length != forward.SourceCount || output.Locals.Length > reference.Length ||
            characterLocals.Length != reference.Length)
            throw new ArgumentException("Expected full character and reference poses.");
        var animation = release == null ? reference.ToArray() : characterLocals.ToArray();
        if (release == null) output.Locals.CopyTo(animation, 0);
        bool create = !ReferenceEquals(instance, Instance);
        var start = Position(forward, output.World, animation, characterScale, delta, sweeps, release);
        if (create)
        {
            Controller = RagdollHierarchy.Create(forward.TargetParents, Enumerable.Range(0, sweeps.Length).ToArray(), start.Bodies);
            Instance = instance;
        }
        return start with { Created = create };
    }

    internal static RagdollStart Position(RagdollMapper forward, BoneTransform world, ReadOnlySpan<BoneTransform> animation,
        float characterScale, float delta, ReadOnlySpan<SweptBody> sweeps, RagdollRelease? release)
    {
        if (sweeps.Length != forward.TargetCount || animation.Length != forward.SourceCount ||
            release != null && release.Locals.Length != animation.Length)
            throw new ArgumentException("Expected full animation and physical body arrays.");
        var mapped = Physical(forward.Map(animation), characterScale);
        var previous = release != null && delta > 0 ? Physical(forward.Map(release.Locals), 1) : null;
        var frames = new RagdollBodyFrame[sweeps.Length];
        var bodies = new HierarchyBody[sweeps.Length];
        for (int i = 0; i < frames.Length; i++)
        {
            var pose = Place(world, mapped[i]);
            var m = ControllerRotation.Basis(pose.Rotation);
            m.Translation = pose.Translation;
            var offset = sweeps[i].LocalCenter;
            var center = MovementArbiter.Rotate(offset, m) + pose.Translation;
            // C03070 collapses the sweep, preserving the original base time.
            frames[i] = new(m, new SweptBody(center, sweeps[i].BaseTime, center, 0,
                pose.Rotation, pose.Rotation, offset));
            Vector3 linear = default, angular = default;
            if (previous != null)
            {
                var start = Place(release!.Character, previous[i]);
                // BF45A0 differences body origins, unlike a hard keyframe.
                linear = (pose.Translation - start.Translation) * (1 / delta);
                angular = SweptBody.Angular(start.Rotation, pose.Rotation, 1 / delta);
            }
            bodies[i] = new(pose.Translation, offset, new(center, pose.Rotation, linear, angular));
        }
        return new(mapped, previous, frames, bodies, false);
    }

    private static BoneTransform[] Physical(BoneTransform[] model, float scale)
    {
        float factor = (1f / CharacterJump.ToGame) * scale;
        for (int i = 0; i < model.Length; i++)
            model[i] = model[i] with { Translation = model[i].Translation * factor };
        return model;
    }

    private static BoneTransform Place(BoneTransform frame, BoneTransform model)
    {
        var pose = Compose(frame with { Translation = frame.Translation * (1f / CharacterJump.ToGame) }, model);
        return pose with { Rotation = MotionClip.Unit(pose.Rotation) };
    }
}
