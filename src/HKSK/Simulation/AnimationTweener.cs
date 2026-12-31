using System.Numerics;

namespace HKSK.Simulation;

/// <summary>7AAE50 output in actor coordinates. Transform uses System.Numerics
/// row vectors; Request is the unpitched 32703 result.</summary>
public readonly record struct TweenedMotion(MovementRequest Request, Matrix4x4 Transform,
    bool RetainMotion, bool AnimationDrivenMotion);

/// <summary>One activation of MovementTweenerAgentAnimationDriven on a resolved
/// actor with a process. The process flag can clear before this agent retires.</summary>
public sealed class AnimationTweener
{
    private const float Epsilon = 1.1920928955078125e-7f;
    public bool AnimationDrivenMotion { get; private set; } = true;

    public TweenedMotion Step(ReadOnlySpan<PlayingClip> entries, float dt, float scale = 1,
        float? controllerPitch = null, bool applyPitch = true, bool animationDriven = true)
    {
        MovementRequest request = default;
        bool retain = false;
        if (animationDriven)
        {
            var motions = new PlayingMotion[entries.Length];
            for (int i = 0; i < entries.Length; i++)
            {
                var (_, pose, motion) = entries[i];
                motions[i] = motion;
                if (!float.IsFinite(pose)) throw new InvalidDataException("Invalid playing pose weight.");
                // 5488D5 checks both weights after lookup, before rejecting
                // nonpositive movement. A resolved silent clip can hold the flag.
                if (motion.Cache != null && (motion.Weight >= 1 - Epsilon && pose < 1 ||
                    motion.Weight < Epsilon && pose < Epsilon)) retain = true;
            }
            request = AnimationMovement.Request(motions, dt, scale);
        }
        var transform = Compose(request, applyPitch ? controllerPitch : null);
        AnimationDrivenMotion &= retain;
        return new(request, transform, retain, AnimationDrivenMotion);
    }

    /// <summary>7AAF54. Supply null for an absent controller or disabled pitch.
    /// This does not project the motion onto a collision plane.</summary>
    public static Matrix4x4 Compose(MovementRequest request, float? pitch = null)
    {
        if (!request.Available) return Matrix4x4.Identity;
        if (pitch.HasValue && !float.IsFinite(pitch.Value))
            throw new InvalidDataException("Invalid controller pitch.");
        var d = request.Translation;
        if (pitch is float p && Math.Abs(p) >= Epsilon)
        {
            var (sin, cos) = SinCos(p);
            d = new(d.X, d.Y * cos + sin * d.Z, cos * d.Z - d.Y * sin);
        }
        var transform = Rotation(request.Angles);
        transform.Translation = d;
        return transform;
    }

    internal static Matrix4x4 Rotation(Vector3 angles)
    {
        var (x, y, z) = (angles.X, angles.Y, angles.Z);
        var rotation = Matrix4x4.Identity;
        if (x != 0 || y != 0 || z != 0)
        {
            var (sz, cz) = SinCos(z);
            rotation = new(cz, -sz, 0, 0, sz, cz, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);
            if (x != 0 || y != 0)
            {
                // EDF900 builds Z * (X * Y) in the game's column convention.
                var (sx, cx) = SinCos(x);
                var (sy, cy) = SinCos(y);
                // 1D6580 rounds each product separately; Matrix4x4 can fuse them.
                float a = sx * sy, b = sx * cy;
                rotation = new(cz * cy + sz * a, -sz * cy + cz * a, cx * sy, 0,
                    sz * cx, cz * cx, -sx, 0,
                    -cz * sy + sz * b, sz * sy + cz * b, cx * cy, 0, 0, 0, 0, 1);
            }
        }
        return rotation;
    }

    // 15A8050 packs sine and cosine as two sine lanes. 15A8D00 squares
    // the reduced argument before subtracting the final low part of pi.
    internal static (float Sin, float Cos) SinCos(float angle)
    {
        float a = Math.Abs(angle);
        if (a < .0001220703125f) return (angle, 1 - a * a * .5f);
        float other = a + 1.5707963705062866f;
        if (!(other <= 10000)) throw new NotSupportedException("Large-angle tweener reduction is not verified.");
        static float Lane(float value)
        {
            float n = MathF.Round(value * .31830987334251404f);
            float r = ((value - n * 3.140625f) - n * .0009675025939941406f) - n * 1.5099067240953445e-7f;
            float s = r * r;
            r -= n * 5.126688136514179e-12f;
            float q = ((2.6079999315697933e-6f * s - .0001981069945031777f) * s +
                .008333074860274792f) * s - .16666658222675323f;
            float result = q * s * r + r;
            return ((int)n & 1) != 0 ? -result : result;
        }
        return (Lane(angle), Lane(other));
    }
}
