using System.Numerics;

namespace HKSK.Simulation;

public readonly record struct LegFeedback(Vector4 GroundPosition, float VerticalError, bool Hit, bool Planted);
public sealed record FootControlTrack(float[] Gains, float Fraction);
public sealed record FootControl(bool Enabled, float[] Gains, LegFeedback[] Legs);

/// <summary>AE 59309 / 60056: control generation and feedback, not scene IK.</summary>
public static class FootControls
{
    public static FootControlTrack Apply(FootControlTrack child, IEnumerable<FootControl> modifiers,
        ReadOnlySpan<LegFeedback> driver, float timeOffset = 0)
    {
        if (timeOffset != 0) return child;
        var result = child;
        foreach (var m in modifiers)
        {
            if (!m.Enabled) continue;
            if (m.Gains.Length != 12) throw new ArgumentException("Expected 12 foot IK gains.");
            result = new((float[])m.Gains.Clone(), 1);
            for (int i = 0; i < m.Legs.Length; i++)
                m.Legs[i] = i < driver.Length ? driver[i] : default;
        }
        return result;
    }
}
