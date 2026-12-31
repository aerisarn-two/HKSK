using System.Numerics;
using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>Local NiTransform. Rigid is a row-vector rotation and translation;
/// the scene's existing uniform scale is independent of the Havok pose.</summary>
public readonly record struct SceneLocal(Matrix4x4 Rigid, float Scale);

/// <summary>BDFA20 with resolved node slots. A target is a destination index
/// or -1 for a missing node. Aliased slots are written in skeleton order.</summary>
public static class SceneBones
{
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
            var local = locals[i];
            var q = local.Rotation;
            // BDFAF0 sums W, X, Y, Z and uses scalar sqrt/division.
            float square = ((q.X*q.X + q.W*q.W) + q.Y*q.Y) + q.Z*q.Z;
            if (!(square > 0 && float.IsFinite(square)) || !float.IsFinite(local.Translation.LengthSquared()))
                throw new InvalidDataException($"Invalid scene bone {i}.");
            var rigid = Matrix4x4.CreateFromQuaternion(q * (1 / MathF.Sqrt(square)));
            rigid.Translation = local.Translation;
            scene[slot] = new(rigid, scene[slot].Scale);
        }
    }

    /// <summary>Use the actual published prefix, which can differ from the
    /// originally requested count after interpolation or output reuse.</summary>
    public static void WriteScene(this GraphPublication publication, ReadOnlySpan<int> targets, Span<SceneLocal> scene)
    {
        var locals = publication.Output.Pose.Local;
        Write(locals, targets, scene, locals.Length);
    }
}
