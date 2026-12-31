using System.Numerics;
using HKFBX.Model;
using static HKSK.Simulation.RagdollMapper;

namespace HKSK.Simulation;

/// <summary>BCB640 updates the character frame and sends a BSTransformDeltaEvent
/// to the wrapper's subscribers. The event uses row-vector rotation and
/// world-space displacement, not the translation of a relative transform.</summary>
public readonly record struct WorldPublication(BoneTransform Character, Matrix4x4 Event)
{
    internal static bool Uniform(Vector3 scale) =>
        scale.X > 0 && float.IsFinite(scale.X) && scale.X == scale.Y && scale.X == scale.Z;

    /// <summary>Publish track 0 for a character with a positive uniform-scale
    /// frame. Pass Character as the previous frame on the next publication.</summary>
    public static WorldPublication Publish(BoneTransform previous, BoneTransform worldFromModel)
    {
        if (!Uniform(previous.Scale) || !Uniform(worldFromModel.Scale))
            throw new NotSupportedException("Expected positive uniform character scales.");
        if (!float.IsFinite(previous.Translation.LengthSquared()) ||
            !float.IsFinite(worldFromModel.Translation.LengthSquared()))
            throw new InvalidDataException("Invalid world translation.");
        var q = worldFromModel.Rotation;
        float square = (q.X*q.X + q.Z*q.Z) + (q.Y*q.Y + q.W*q.W);
        if (!(square > 0 && float.IsFinite(square)))
            throw new InvalidDataException("Invalid world rotation.");
        var character = worldFromModel with { Rotation = q * ReciprocalRoot(square) };
        var inverse = Inverse(Basis(previous.Rotation));
        var delta = MovementArbiter.Append(inverse, Basis(character.Rotation));
        delta.Translation = character.Translation - previous.Translation;
        return new(character, delta);
    }

    // Both 2FBDF0 and 551C60 receive quaternions normalized in WXYZ order.
    private static Matrix4x4 Basis(Quaternion q)
    {
        float length = MathF.Sqrt(((q.W*q.W + q.X*q.X) + q.Y*q.Y) + q.Z*q.Z);
        if (!(length > 0 && float.IsFinite(length)))
            throw new InvalidDataException("Invalid character rotation.");
        return Matrix4x4.CreateFromQuaternion(q * (1 / length));
    }

    // BCB8CF uses cofactors and a single reciprocal, even for rotations.
    private static Matrix4x4 Inverse(Matrix4x4 m)
    {
        Vector3 x = new(m.M11, m.M21, m.M31);
        Vector3 y = new(m.M12, m.M22, m.M32);
        Vector3 z = new(m.M13, m.M23, m.M33);
        var a = Cross(y, z);
        float factor = 1 / Dot(x, a);
        a *= factor;
        var b = Cross(z, x) * factor;
        var c = Cross(x, y) * factor;
        return new(a.X, a.Y, a.Z, 0, b.X, b.Y, b.Z, 0, c.X, c.Y, c.Z, 0, 0, 0, 0, 1);
    }
}
