using System.Numerics;
using HKFBX.Model;

namespace HKSK.Simulation;

/// <summary>AE 32578/32579. Key times in the live AnimationData arrays are binary16.</summary>
public sealed class CacheSampler
{
    private readonly TranslationKey[] translations;
    private readonly RotationKey[] rotations;

    /// <summary>AE 32614 drops single identity keys; 32584 sets the implicit-origin bit.</summary>
    public static CacheSampler FromBlock(HKSK.Cache.ClipMovement block)
    {
        var xyz = block.Translations;
        var rot = block.Rotations;
        return new(new RootMotion
        {
            Duration = block.Duration,
            Translations = xyz.Count == 1 && xyz[0].Value == Vector3.Zero ? [] :
                xyz.Select(k => new TranslationKey(k.Time, k.Value)).ToArray(),
            Rotations = rot.Count == 1 && rot[0].Value == Quaternion.Identity ? [] :
                rot.Select(k => new RotationKey(k.Time, k.Value)).ToArray()
        }, true, true);
    }

    public CacheSampler(RootMotion motion, bool implicitTranslation, bool implicitRotation)
    {
        static float Time(float t)
        {
            float value = (float)(Half)t;
            if (value < 0 || !float.IsFinite(value)) throw new InvalidDataException("Invalid movement key time.");
            return value;
        }
        translations = motion.Translations.Select(k => new TranslationKey(Time(k.Time), k.Value)).ToArray();
        rotations = motion.Rotations.Select(k => new RotationKey(Time(k.Time), k.Value)).ToArray();
        if (implicitTranslation) translations = [new(0, Vector3.Zero), .. translations];
        if (implicitRotation) rotations = [new(0, Quaternion.Identity), .. rotations];
        if (!translations.Select(k => k.Time).SequenceEqual(translations.Select(k => k.Time).Order()) ||
            !rotations.Select(k => k.Time).SequenceEqual(rotations.Select(k => k.Time).Order()))
            throw new InvalidDataException("Movement keys out of order.");
    }

    private static float Fraction(float a, float b, float t) =>
        b - a <= 1.1920929e-7f ? 1 : (t - a) / (b - a);

    public Vector3 Translation(float t)
    {
        if (translations.Length < 2) return Vector3.Zero;
        t = Math.Clamp(t, translations[0].Time, translations[^1].Time);
        if (t == translations[0].Time && translations[1].Time > t) return translations[0].Value;
        for (int i = 1; i < translations.Length; i++)
        {
            var a = translations[i - 1];
            var b = translations[i];
            if (t > b.Time) continue;
            float w = Fraction(a.Time, b.Time, t);
            return a.Value * (1 - w) + b.Value * w;
        }
        return translations[^1].Value;
    }

    public Quaternion Rotation(float t)
    {
        if (rotations.Length < 2) return Quaternion.Identity;
        t = Math.Clamp(t, rotations[0].Time, rotations[^1].Time);
        if (t == rotations[0].Time && rotations[1].Time > t) return rotations[0].Value;
        for (int i = 1; i < rotations.Length; i++)
        {
            if (t > rotations[i].Time) continue;
            var a = rotations[i - 1];
            var b = rotations[i];
            return Interpolate(a.Value, b.Value, Fraction(a.Time, b.Time, t));
        }
        return rotations[^1].Value;
    }

    // AE 70836 uses a symmetric polynomial, not the pose interpolator.
    internal static Quaternion Interpolate(Quaternion a, Quaternion b, float t)
    {
        float dot = a.X*b.X + a.W*b.W + a.Y*b.Y + a.Z*b.Z;
        float k = 1 - .8227968812f * dot;
        k = k * k * .5854921937f;
        float u = t > .5f ? 1 - t : t;
        float w = ((2 * u - 3) * (k * u) + 1 + k) * u;
        var q = a + (b - a) * (t > .5f ? 1 - w : w);
        float norm = MathF.Sqrt(q.W*q.W + q.X*q.X + q.Y*q.Y + q.Z*q.Z);
        if (!(norm > 0)) throw new InvalidDataException("Singular cache rotation.");
        return q * (1 / norm);
    }
}
