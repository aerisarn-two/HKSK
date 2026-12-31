using System.Numerics;

namespace HKSK.Simulation;

/// <summary>1063B00 controller geometry. Length is the full +294 dimension.</summary>
public readonly record struct ControllerGeometry(float Radius, float Length, float Rise)
{
    internal const float AngleLimit = 47 * .01745329238474369f;
    public float NormalThreshold => (float)Math.Cos(AngleLimit);
    // At 1063BB8 XMM0 still holds the result of cosf, not the angle.
    public float Reach => Rise / (float)Math.Sin(NormalThreshold) * NormalThreshold;
}

public readonly record struct ControllerTilt(float Pitch, float Roll, float Gain);

/// <summary>One quadruped orientation pass. The four anchors are controller
/// samples, not skeleton bones. Contact notifications are order sensitive.</summary>
public sealed class QuadrupedTilt
{
    private const float Missing = 1.1754943508222875e-38f;
    private readonly float span;
    private readonly Vector3[] anchors = new Vector3[4];
    private readonly float[] heights = [Missing, Missing, Missing, Missing];

    public ReadOnlySpan<Vector3> Anchors => anchors;
    public float? Height(int index) => heights[index] == Missing ? null : heights[index];

    /// <summary>10CA590 resets heights, leaving any step anchors in place.</summary>
    public void ResetHeights() => Array.Fill(heights, Missing);

    // 10CA084 writes into the orientation object, not temporary storage.
    internal void SetCapsuleEnds(Vector3 a, Vector3 b) => (anchors[0], anchors[1]) = (a, b);

    internal QuadrupedTilt NextPass() => new(span, anchors);

    private QuadrupedTilt(float span, Vector3[] previous)
    {
        this.span = span;
        previous.CopyTo(anchors, 0);
    }

    public QuadrupedTilt(ControllerGeometry geometry, Matrix4x4 actor, bool shapeTypeNine = false)
    {
        ProxyStep.CheckFrame(actor);
        var (radius, length, rise) = geometry;
        if (!float.IsFinite(radius + length + rise) || radius <= 0 || length < 0 || rise < 0)
            throw new InvalidDataException("Invalid quadruped controller geometry.");
        span = length - (radius + radius);
        float h = length * .5f - radius;
        float z = shapeTypeNine ? radius : radius * -.5f;
        anchors[0] = ProxyStep.Raised(actor, new(0, h, z), rise);
        anchors[1] = ProxyStep.Raised(actor, new(0, -h, z), rise);
        anchors[2] = ProxyStep.Raised(actor, new(-h, 0, z), rise);
        anchors[3] = ProxyStep.Raised(actor, new(h, 0, z), rise);
    }

    public void Observe(Vector3 point)
    {
        if (!float.IsFinite(point.LengthSquared())) throw new InvalidDataException("Invalid orientation contact.");
        float Distance(int i)
        {
            var d = point - anchors[i];
            return d.X * d.X + d.Y * d.Y;
        }
        for (int i = 0; i < 4; i += 2)
        {
            int j = Distance(i+1) <= Distance(i) ? i+1 : i;
            heights[j] = heights[j] == Missing ? point.Z : (heights[j] + point.Z) * .5f;
        }
    }

    /// <summary>10CA760: cast down 2.5 Havok units. On a miss use the
    /// segment end; reconstruct a hit from that end in native order.</summary>
    public static float SampleHeight(Vector3 start, Func<Vector3, Vector3, float?> cast)
    {
        var end = start - Vector3.UnitZ * 2.5f;
        float? fraction = cast(start, end);
        if (fraction == null) return end.Z;
        if (!(fraction is >= 0 and <= 1)) throw new InvalidDataException("Invalid tilt hit fraction.");
        return end.Z + (1 - fraction.Value) * 2.5f;
    }

    /// <summary>1065947 through 1065999. The near-world query returns
    /// a hit fraction or null for a miss. An absent height is sampled
    /// only for an active axis and is not written back as a contact.</summary>
    public ControllerTilt Update(ControllerTilt previous, bool canPitch, bool canRoll, bool noSim,
        float time, bool enabled, Func<Vector3, Vector3, float?>? cast = null)
    {
        if (!float.IsFinite(time) || !float.IsFinite(previous.Pitch) || !float.IsFinite(previous.Roll) ||
            !float.IsFinite(previous.Gain)) throw new InvalidDataException("Invalid tilt state.");
        if (time <= 0 || !enabled || !canPitch && !canRoll && previous.Pitch == 0 && previous.Roll == 0)
            return previous;
        float gain = Math.Min(1, previous.Gain);
        float Sample(int i)
        {
            if (Height(i) is float h) return h;
            if (cast == null) throw new InvalidDataException("Missing quadruped ground query.");
            return SampleHeight(anchors[i], cast);
        }
        float Axis(int i, bool active, float value)
        {
            if (!active) return noSim ? value : value - value * gain;
            float first = Sample(i);
            float difference = Sample(i+1) - first;
            float target = difference == 0 || span == 0 ? 0 : (float)Math.Atan(difference / span);
            target = Math.Clamp(target, -ControllerGeometry.AngleLimit, ControllerGeometry.AngleLimit);
            return value + (target - value) * gain;
        }
        return new(Axis(0, canPitch, previous.Pitch), Axis(2, canRoll, previous.Roll), gain);
    }
}
