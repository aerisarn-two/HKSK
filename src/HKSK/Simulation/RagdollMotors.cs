using System.Numerics;
using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>One non-null hkpConstraintMotor. AC9310 writes only type 1
/// (position) motors, and leaves the lower force limit intact.</summary>
public sealed record RagdollMotor(byte Type, float MinForce, PoweredDrive Settings);

/// <summary>One limited hinge (one motor) or ragdoll constraint (three
/// motors in pointer order). Attached means the owner at +10 is present.</summary>
public sealed class MotorConstraint
{
    public bool Attached { get; set; }
    public bool Enabled { get; internal set; }
    public bool Friction { get; internal set; }
    public RagdollMotor?[] Motors { get; }
    public byte[]? Runtime { get; }
    /// <summary>Ragdoll joint frame at +30 and last commanded basis at +D0.</summary>
    public Matrix4x4 Frame { get; init; } = Matrix4x4.Identity;
    public Matrix4x4? Target { get; internal set; }

    public MotorConstraint(bool attached, bool enabled, bool friction, RagdollMotor?[] motors, byte[]? runtime)
    {
        if (motors.Length is not (1 or 3) || runtime != null && runtime.Length < motors.Length * 16)
            throw new ArgumentException("Expected a limited hinge or ragdoll constraint and its solver results.");
        (Attached, Enabled, Friction, Motors, Runtime) = (attached, enabled, friction, motors, runtime);
    }

    internal void Toggle(bool enabled)
    {
        Enabled = enabled;
        Friction = !enabled;
        // B64C60 / B65880 clear one pair of solver results per axis.
        Runtime?.AsSpan(0, Motors.Length * 16).Clear();
    }
}

public sealed record MotorUpdate(int Active, (int Constraint, bool Enable)[] Changes,
    (int Constraint, int Axis)[] Visits);

public sealed record MotorTargets(BoneTransform[] Animation, BoneTransform[] Physics, MotorUpdate Update);

/// <summary>AC90E0 consumes expanded powered controls and separate per-bone
/// gains. Body zero has no parent joint. Keep the constraints across steps.</summary>
public sealed record RagdollMotors(int[] BoneToBody, MotorConstraint?[] Constraints)
{
    // BF07E0 scans again after all motor writes. An inactive joint
    // retains its previous target, even on a transition to zero force.
    internal void Target(BoneTransform[] locals)
    {
        for (int i = 0; i < BoneToBody.Length; i++)
        {
            if (BoneToBody[i] <= 0 || Constraints[BoneToBody[i]-1] is not { Enabled: true } c) continue;
            c.Target = ControllerRotation.Compose(ControllerRotation.Basis(locals[i].Rotation), c.Frame);
        }
    }

    public MotorUpdate Apply(ReadOnlySpan<PoweredDrive?> powered, ReadOnlySpan<float> gains)
    {
        if (powered.Length != BoneToBody.Length || gains.Length != BoneToBody.Length)
            throw new ArgumentException("Expected one drive and gain per ragdoll bone.");
        List<(int, bool)> changes = [];
        List<(int, int)> visits = [];
        int active = 0;
        for (int i = 0; i < BoneToBody.Length; i++)
        {
            if (BoneToBody[i] <= 0) continue;
            int j = BoneToBody[i] - 1;
            if (Constraints[j] is not { Attached: true } joint) continue;
            var drive = powered[i];
            float gain = gains[i];
            bool enable = drive != null && drive.MaxForce != 0 && !float.IsNaN(drive.MaxForce) &&
                gain != 0 && !float.IsNaN(gain);
            if (enable != joint.Enabled)
            {
                joint.Toggle(enable);
                changes.Add((j, enable));
            }
            if (!enable) continue;
            active++;
            var settings = drive! with { MaxForce = gain * drive.MaxForce };
            // B65830, B65800, B657E0: the first pointer is visited last.
            if (joint.Motors.Length == 3)
            {
                Write(1);
                Write(2);
            }
            Write(0);

            void Write(int axis)
            {
                visits.Add((j, axis));
                if (joint.Motors[axis] is { Type: 1 } motor)
                    joint.Motors[axis] = motor with { Settings = settings };
            }
        }
        return new(active, changes.ToArray(), visits.ToArray());
    }
}
