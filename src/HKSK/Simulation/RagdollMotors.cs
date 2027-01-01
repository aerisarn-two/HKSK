using System.Numerics;
using HKFBX.Model;
using static HKSK.Simulation.RagdollMapper;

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
    public Matrix4x4 SecondFrame { get; init; } = Matrix4x4.Identity;
    public HingeTarget? Hinge { get; internal set; }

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

/// <summary>BF0897 limited-hinge target. The constraint receives Angle
/// in radians after the relative rotation's swing is removed.</summary>
public readonly record struct HingeTarget(Quaternion Relative, Quaternion Swing, float Angle)
{
    public static HingeTarget Compute(Matrix4x4 first, Matrix4x4 second, Quaternion rotation)
    {
        static Quaternion Frame(Matrix4x4 m) => PoseMatcher.Frame(new(m.M11, m.M12, m.M13),
            new(m.M21, m.M22, m.M23), new(m.M31, m.M32, m.M33));
        var a = Multiply(rotation, Frame(first));
        var b = Frame(second);
        Vector3 u = new(a.X, a.Y, a.Z), v = new(b.X, b.Y, b.Z);
        // BF0982 uses a different reduction order from Multiply(conjugate(b), a).
        Quaternion relative = new(Cross(u, v) + u*b.W - v*a.W,
            (a.X*b.X + a.Z*b.Z) + (a.Y*b.Y + a.W*b.W));
        var direction = Rotate(Vector3.UnitX, relative);
        float dot = direction.X;
        Quaternion swing;
        if (dot - 1 > -.001f) swing = Quaternion.Identity;
        else if (dot + 1 < .001f)
        {
            var axis = Perpendicular(Vector3.UnitX);
            swing = ControllerRotation.Axis(new(axis.X, axis.Y, axis.Z), MathF.PI);
        }
        else
        {
            var axis = Cross(Vector3.UnitX, direction);
            swing = ControllerRotation.Axis(axis * ReciprocalRoot(Dot(axis, axis)), (float)Math.Acos(dot));
        }
        var twist = Multiply(Quaternion.Conjugate(swing), relative);
        float angle = 2 * (float)Math.Acos(Math.Min(Math.Abs(twist.W), 1));
        return new(relative, swing, twist.X * twist.W < 0 ? -angle : angle);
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
            if (c.Motors.Length == 1) c.Hinge = HingeTarget.Compute(c.Frame, c.SecondFrame, locals[i].Rotation);
            else c.Target = ControllerRotation.Compose(ControllerRotation.Basis(locals[i].Rotation), c.Frame);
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
