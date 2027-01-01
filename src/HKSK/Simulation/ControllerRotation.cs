using System.Numerics;

namespace HKSK.Simulation;

/// <summary>10660B0. Rate changes by a fixed amount per application;
/// the time counter can overshoot zero on its last active frame.</summary>
public readonly record struct ControllerYaw(float Rate, float Time)
{
    internal (float Yaw, ControllerYaw Next) Apply(float yaw, float delta)
    {
        if (!float.IsFinite(Rate) || !float.IsFinite(Time))
            throw new InvalidDataException("Invalid controller yaw modifier.");
        if (Time <= 0) return (yaw, new(0, Time));
        return (yaw + Math.Min(Time, delta) * Rate, new(Rate - .05f, Time - delta));
    }
}

[Flags]
public enum RotationFlags
{
    None = 0, Quadruped = 1, NoSim = 1 << 17, CanPitch = 1 << 25,
    CanRoll = 1 << 26, ShapeRequiresZRot = 1 << 30
}

/// <summary>1066290 through the proxy's B65E30 transform store. Use
/// the tilt available before integration, not the next measured tilt.</summary>
public static class ControllerRotation
{
    internal static Quaternion Yaw(float angle) => Axis(Vector3.UnitZ, -angle);

    internal static Quaternion Axis(Vector3 axis, float angle) =>
        new(axis * (float)Math.Sin(angle * .5f), (float)Math.Cos(angle * .5f));

    /// <summary>Returns false when Skyrim leaves the phantom untouched.</summary>
    public static bool Apply(ref Matrix4x4 phantom, Quaternion rotation, ControllerTilt tilt, RotationFlags flags)
    {
        const RotationFlags pitch = RotationFlags.CanPitch | RotationFlags.NoSim;
        const RotationFlags roll = RotationFlags.CanRoll | RotationFlags.NoSim;
        if ((flags & (pitch | roll | RotationFlags.Quadruped | RotationFlags.ShapeRequiresZRot)) == 0) return false;
        ProxyStep.CheckFrame(phantom);
        var q = rotation;
        float square = (q.Y*q.Y + q.W*q.W) + (q.X*q.X + q.Z*q.Z);
        if (!float.IsFinite(square) || !float.IsFinite(tilt.Pitch) || !float.IsFinite(tilt.Roll))
            throw new InvalidDataException("Invalid controller rotation.");
        var basis = Basis(square == 0 ? default : q * RagdollMapper.ReciprocalRoot(square));
        if ((flags & pitch) != 0 && tilt.Pitch != 0)
            basis = Compose(basis, Basis(Axis(-Vector3.UnitX, tilt.Pitch)));
        if ((flags & roll) != 0 && tilt.Roll != 0)
            basis = Compose(basis, Basis(Axis(-Vector3.UnitY, tilt.Roll)));
        basis.Translation = phantom.Translation;
        phantom = basis;
        return true;
    }

    // AA3F40 subtracts the two diagonal terms separately and in this order.
    internal static Matrix4x4 Basis(Quaternion q)
    {
        var (x, y, z, w) = (q.X, q.Y, q.Z, q.W);
        float xx = x*(x+x), yy = y*(y+y), zz = z*(z+z);
        float xy = x*(y+y), xz = x*(z+z), yz = y*(z+z);
        float wx = w*(x+x), wy = w*(y+y), wz = w*(z+z);
        return new(1-zz-yy, xy+wz, xz-wy, 0,
            xy-wz, 1-zz-xx, yz+wx, 0,
            xz+wy, yz-wx, 1-xx-yy, 0, 0, 0, 0, 1);
    }

    internal static Matrix4x4 Compose(Matrix4x4 basis, Matrix4x4 local)
    {
        var x = new Vector3(basis.M11, basis.M12, basis.M13);
        var y = new Vector3(basis.M21, basis.M22, basis.M23);
        var z = new Vector3(basis.M31, basis.M32, basis.M33);
        var a = (y * local.M12 + x * local.M11) + z * local.M13;
        var b = (y * local.M22 + x * local.M21) + z * local.M23;
        var c = (y * local.M32 + x * local.M31) + z * local.M33;
        return new(a.X, a.Y, a.Z, 0, b.X, b.Y, b.Z, 0, c.X, c.Y, c.Z, 0, 0, 0, 0, 1);
    }
}
