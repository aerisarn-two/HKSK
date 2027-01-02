using System.Numerics;
using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>Local NiTransform. Rigid is a row-vector rotation and translation;
/// the scene's existing uniform scale is independent of the Havok pose.</summary>
public readonly record struct SceneLocal(Matrix4x4 Rigid, float Scale);

/// <summary>Resolved scene slots. Each skeleton index maps to a scene index
/// or -1 for a missing node. Aliased slots are written in skeleton order.</summary>
public static class SceneBones
{
    /// <summary>BD02F0: import node locals and the optional root's world
    /// transform. Preserve Havok scales, missing locals and the unmapped tail.</summary>
    public static BoneTransform Import(Span<BoneTransform> locals, ReadOnlySpan<int> targets,
        ReadOnlySpan<SceneLocal> scene, BoneTransform character, SceneLocal? rootWorld)
    {
        if (locals.Length < targets.Length) throw new ArgumentException("Missing local bone transforms.");
        for (int i = 0; i < targets.Length; i++)
        {
            int slot = targets[i];
            if (slot == -1) continue;
            if ((uint)slot >= scene.Length) throw new ArgumentOutOfRangeException(nameof(targets));
            var m = scene[slot].Rigid;
            var q = Rotation(m);
            float square = (q.X*q.X + q.Z*q.Z) + (q.Y*q.Y + q.W*q.W);
            locals[i] = new(m.Translation, q * RagdollMapper.ReciprocalRoot(square), locals[i].Scale);
        }
        return rootWorld is { } root
            ? new(root.Rigid.Translation, Rotation(root.Rigid), character.Scale) : character;
    }

    // EF9250: NiMatrix is transposed relative to our row-vector basis.
    // A zero trace takes the dominant diagonal path, first on ties.
    internal static Quaternion Rotation(Matrix4x4 m)
    {
        float trace = m.M11 + m.M22 + m.M33;
        if (trace > 0)
        {
            float s = MathF.Sqrt(trace + 1), f = .5f / s;
            return new((m.M23-m.M32)*f, (m.M31-m.M13)*f, (m.M12-m.M21)*f, .5f*s);
        }
        int i = m.M22 > m.M11 ? 1 : 0;
        if (m.M33 > m[i,i]) i = 2;
        int j = (i+1)%3, k = (j+1)%3;
        float length = MathF.Sqrt(m[i,i] - m[j,j] - m[k,k] + 1), factor = .5f / length;
        Vector3 axis = default;
        axis[i] = .5f*length;
        axis[j] = (m[j,i]+m[i,j])*factor;
        axis[k] = (m[k,i]+m[i,k])*factor;
        return new(axis, (m[j,k]-m[k,j])*factor);
    }

    /// <summary>BD3000 → 551C60: read a character as a world NiTransform.
    /// Unlike a local node write, this takes uniform scale from Havok X.</summary>
    public static SceneLocal Export(BoneTransform character) => new(Rigid(character), character.Scale.X);

    private static Matrix4x4 Rigid(BoneTransform local)
    {
        var q = local.Rotation;
        // BDFAF0 and 551C60 use scalar square root and division.
        float square = ((q.X*q.X + q.W*q.W) + q.Y*q.Y) + q.Z*q.Z;
        if (!(square > 0 && float.IsFinite(square)) || !float.IsFinite(local.Translation.LengthSquared()))
            throw new InvalidDataException("Invalid scene transform.");
        var rigid = Matrix4x4.CreateFromQuaternion(q * (1 / MathF.Sqrt(square)));
        rigid.Translation = local.Translation;
        return rigid;
    }

    public static void Write(ReadOnlySpan<BoneTransform> locals, ReadOnlySpan<int> targets,
        Span<SceneLocal> scene, int requested = -1)
    {
        int count = requested < 0 ? targets.Length : Math.Min(requested, targets.Length);
        if (locals.Length < count) throw new ArgumentException("Missing local bone transforms.");
        for (int i = 0; i < count; i++)
        {
            int slot = targets[i];
            if (slot == -1) continue;
            if ((uint)slot >= scene.Length) throw new ArgumentOutOfRangeException(nameof(targets));
            scene[slot] = new(Rigid(locals[i]), scene[slot].Scale);
        }
    }

    /// <summary>Use the actual published prefix, which can differ from the
    /// originally requested count after interpolation or output reuse.</summary>
    public static void WriteScene(this GraphPublication publication, ReadOnlySpan<int> targets, Span<SceneLocal> scene)
    {
        if (publication.Output is not { } output) return;
        var locals = output.Pose.Local;
        Write(locals, targets, scene, locals.Length);
    }
}
