using System.Numerics;

namespace HKSK.Simulation;

/// <summary>One B9A9C0 call, in physical bone order and Havok units.</summary>
public readonly record struct HardKeyframe(int Bone, Vector3 Origin, Quaternion Rotation,
    Vector3 Linear, Vector3 Angular);

/// <summary>Positive AC6FB0 hard-keyframe pass. Supply one sweep per
/// physical bone in body order. Motion types must already match the
/// assignments; this computes velocity writes, not body conversions.</summary>
public sealed record RagdollHardDrive(HardKeyframe[] Commands, RagdollDriveState State)
{
    public static RagdollHardDrive Apply(RagdollMapper forward, RagdollPose animation, float characterScale,
        float delta, ReadOnlySpan<SweptBody> bodies, ReadOnlySpan<bool> protectedBodies, RagdollDriveState state)
    {
        var controls = animation.Controls ?? throw new ArgumentException("Expected powered tracks.");
        if (!(delta > 0 && float.IsFinite(delta)) || forward.TargetCount != bodies.Length ||
            bodies.Length != controls.BoneCount || protectedBodies.Length != bodies.Length)
            throw new ArgumentException("Expected one body per ragdoll bone and a positive step.");
        var f = controls.Fractions;
        if (f.Powered != 1 || f.Rigid != 0 || f.Keyframed is not (0 or 1) || f.Targets is not (0 or 1))
            throw new NotSupportedException("Expected powered-only drive with optional unit keyframe tracks.");
        var locals = forward.DriveLocals(animation.Locals, characterScale);
        var root = animation.World with
        {
            Translation = animation.World.Translation * (1f / CharacterJump.ToGame), Scale = Vector3.One
        };
        var world = forward.TargetWorld(root, locals);
        // AC75AD requires track 8 strictly above one. Unit masks alone
        // do not override an assigned motor. Track 9 writes in slot order.
        var targets = new KeyframeTarget?[bodies.Length];
        foreach (var target in controls.Targets ?? []) targets[target.Bone] = target;
        List<HardKeyframe> commands = [];
        for (int i = 0; i < bodies.Length; i++)
        {
            if (protectedBodies[i] || controls.Powered![i] != null && targets[i] == null) continue;
            var origin = world[i].Translation;
            var rotation = world[i].Rotation;
            if (targets[i] is { } explicitTarget)
            {
                var p = explicitTarget.Position;
                origin = new(p.X, p.Y, p.Z);
                rotation = explicitTarget.Rotation;
            }
            var (linear, angular) = bodies[i].Keyframe(origin, rotation, 1 / delta);
            commands.Add(new(i, origin, rotation, linear, angular));
        }
        return new(commands.ToArray(), state with
        {
            Powered = true, Rigid = false, PreviousRigid = 0,
            AllKeyframed = state.AllKeyframed || commands.Count == bodies.Length
        });
    }
}
