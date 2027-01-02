using System.Numerics;

namespace HKSK.Simulation;

public enum SequenceWorldMode { Ordinary, Billboard, BillboardWorldZ, WorldSpaceParticle }

/// <summary>Persistent NiAVObject world and previous world. Supply the renderer's
/// unsigned frame counter independently of the controller timestamp.</summary>
public sealed class SequenceWorld
{
    private static readonly SceneLocal Identity = new(Matrix4x4.Identity, 1);
    public SceneLocal Current { get; private set; } = Identity;
    public SceneLocal Previous { get; private set; } = Identity;
    public uint Stamp { get; private set; }
    public bool ResetPrevious { get; set; }

    public SequenceWorld() { }
    public SequenceWorld(SceneLocal current, SceneLocal previous, uint stamp)
        => (Current, Previous, Stamp) = (current, previous, stamp);

    // 2B6540 / 6C2D40 normalize by a single rounded reciprocal.
    internal static Vector3 Normalize(Vector3 v, out float distance)
    {
        distance = MathF.Sqrt(v.X*v.X + v.Y*v.Y + v.Z*v.Z);
        if (distance > 1e-6f) return v * (1 / distance);
        distance = 0;
        return Vector3.Zero;
    }

    // 3059A0 uses three rounded products per component, then applies
    // uniform parent scale to the rotated translation only.
    internal static Vector3 Rotate(Matrix4x4 r, Vector3 v) =>
        new(v.X*r.M11 + v.Y*r.M21 + v.Z*r.M31,
            v.X*r.M12 + v.Y*r.M22 + v.Z*r.M32,
            v.X*r.M13 + v.Y*r.M23 + v.Z*r.M33);

    // 6BDFD0 computes the adjugate even for a near-singular basis.
    // Treating the basis as orthogonal loses the original rounding.
    public static SceneLocal Inverse(SceneLocal transform)
    {
        var m = transform.Rigid;
        var r = new Matrix4x4(
            m.M22*m.M33 - m.M23*m.M32, m.M13*m.M32 - m.M12*m.M33, m.M12*m.M23 - m.M13*m.M22, 0,
            m.M23*m.M31 - m.M21*m.M33, m.M11*m.M33 - m.M13*m.M31, m.M13*m.M21 - m.M11*m.M23, 0,
            m.M21*m.M32 - m.M22*m.M31, m.M12*m.M31 - m.M11*m.M32, m.M11*m.M22 - m.M12*m.M21, 0,
            0, 0, 0, 1);
        float determinant = r.M12*m.M21 + r.M11*m.M11 + r.M13*m.M31;
        if (MathF.Abs(determinant) > 1e-6f)
        {
            float factor = 1 / determinant;
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++) r[i, j] *= factor;
        }
        float scale = 1 / transform.Scale;
        r.Translation = Rotate(r, -m.Translation) * scale;
        return new(r, scale);
    }

    public static SceneLocal Compose(SceneLocal parent, SceneLocal local)
    {
        var r = parent.Rigid;
        var m = local.Rigid;
        var x = Rotate(r, new(m.M11, m.M12, m.M13));
        var y = Rotate(r, new(m.M21, m.M22, m.M23));
        var z = Rotate(r, new(m.M31, m.M32, m.M33));
        var t = Rotate(r, m.Translation) * parent.Scale + r.Translation;
        return new(new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0,
            t.X, t.Y, t.Z, 1), local.Scale * parent.Scale);
    }

    public void Update(SceneLocal local, SceneLocal? parent, SequenceObjectFlags flags,
        SequenceUpdateFlags context, uint frame, SequenceWorldMode mode = SequenceWorldMode.Ordinary)
    {
        switch (mode)
        {
            case SequenceWorldMode.Billboard:
                // F02F60 leaves the current view-dependent orientation intact.
                var billboard = Current.Rigid;
                billboard.Translation = parent is { } p
                    ? Rotate(p.Rigid, local.Rigid.Translation) * p.Scale + p.Rigid.Translation
                    : local.Rigid.Translation;
                Current = new(billboard, local.Scale * (parent?.Scale ?? 1));
                return;
            case SequenceWorldMode.WorldSpaceParticle:
                // F99F40 discards parent rotation and translation, not scale.
                Current = new(Matrix4x4.Identity, local.Scale * (parent?.Scale ?? 1));
                return;
            case SequenceWorldMode.Ordinary:
            case SequenceWorldMode.BillboardWorldZ:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }
        // EEBF40 snapshots the first visit per frame, or every visit at zero.
        if (Stamp < frame || frame == 0 || (context & SequenceUpdateFlags.DeferParticles) != 0)
        {
            Stamp = frame;
            Previous = Current;
        }
        Current = parent is not { } world ? local :
            (flags & SequenceObjectFlags.CopyParentWorld) != 0 ? world : Compose(world, local);
        // EF5C60 tests matrix and translation exactly but scale as a double.
        if (ResetPrevious || (Previous.Rigid.IsIdentity && MathF.Abs(Previous.Scale - 1) <= .0001))
            Previous = Current;
        ResetPrevious = false;
        if (mode == SequenceWorldMode.BillboardWorldZ)
        {
            // FD36EE follows the ordinary history update.
            var m = Matrix4x4.Identity;
            m.Translation = Current.Rigid.Translation;
            Current = new(m, Current.Scale);
        }
    }
}
