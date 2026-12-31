using System.Numerics;
using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>Embedded hkaDefaultAnimatedReferenceFrame, distinct from AnimationData.</summary>
public sealed class AnimatedReference
{
    private readonly Vector4[] samples;
    private readonly Vector3 up;
    public float Duration { get; }

    public AnimatedReference(float duration, Vector3 up, IEnumerable<Vector4> values)
    {
        samples = values.ToArray();
        if (!(duration > 0 && float.IsFinite(duration) && Math.Abs(up.LengthSquared() - 1) < .001f)
            || samples.Length < 2 || samples.Any(s => !float.IsFinite(s.LengthSquared())))
            throw new InvalidDataException("Invalid default animated reference frame.");
        Duration = duration;
        this.up = up;
    }

    public BoneTransform Sample(float time)
    {
        if (!float.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
        Vector4 v;
        if (time >= Duration) v = samples[^1];
        else if (time < 0) v = samples[0];
        else
        {
            float key = time / (Duration / (samples.Length - 1));
            int i = Math.Min((int)key, samples.Length - 2);
            float w = key - i;
            v = samples[i] * (1 - w) + samples[i + 1] * w;
        }
        // AA46D0 calls the two CRT imports with a rounded half angle.
        // Match the differential harness' double trig rounded to float:
        // a one-bit difference can shift a 2,048-unit pivot by 0.00012.
        var (s, c) = Math.SinCos(v.W * .5f);
        return new(new(v.X, v.Y, v.Z), new Quaternion(up * (float)s, (float)c), Vector3.One);
    }

    // AE 65606 uses q*v*conjugate(q) with the unit-quaternion simplification.
    private static Vector3 Rotate(Quaternion q, Vector3 v)
    {
        Vector3 u = new(q.X, q.Y, q.Z);
        float dot = u.X*v.X + u.Y*v.Y + u.Z*v.Z;
        return 2 * (Vector3.Cross(u, v) * q.W + ((q.W*q.W - .5f) * v + dot * u));
    }

    public BoneTransform Delta(float from, float to, int wraps, float scale = 1) =>
        Delta(from, to, wraps, scale, 0, 0);

    internal BoneTransform Delta(float from, float to, int wraps, float scale, float head, float tail)
    {
        if (wraps is < -10000 or > 10000 || !(scale > 0 && float.IsFinite(scale)))
            throw new ArgumentOutOfRangeException();
        var a = Sample(from);
        var b = Sample(to);
        if (wraps != 0)
        {
            var cycle = Sample(Duration - tail);
            // C5149C–C51665: express the tail in the cropped head's frame.
            if (head != 0)
            {
                var origin = Sample(head);
                var inverse = Quaternion.Conjugate(origin.Rotation);
                cycle = new(Rotate(inverse, cycle.Translation) - Rotate(inverse, origin.Translation),
                    inverse * cycle.Rotation, Vector3.One);
            }
            var diff = cycle.Rotation - b.Rotation;
            bool hold = MathF.Abs(diff.X) <= .001f && MathF.Abs(diff.Y) <= .001f &&
                MathF.Abs(diff.Z) <= .001f && MathF.Abs(diff.W) <= .001f;
            for (int i = 0; i < wraps; i++)
                b = new(cycle.Translation + Rotate(cycle.Rotation, b.Translation),
                    hold ? cycle.Rotation : cycle.Rotation * b.Rotation, Vector3.One);
            // C5171A–C518B6 applies the inverse cycle once per underflow.
            var reverse = Quaternion.Conjugate(cycle.Rotation);
            for (int i = 0; i > wraps; i--)
                b = new(Rotate(reverse, b.Translation) - Rotate(reverse, cycle.Translation),
                    reverse * b.Rotation, Vector3.One);
        }
        var inv = Quaternion.Conjugate(a.Rotation);
        return new((Rotate(inv, b.Translation) - Rotate(inv, a.Translation)) * scale, inv * b.Rotation, Vector3.One);
    }
}
