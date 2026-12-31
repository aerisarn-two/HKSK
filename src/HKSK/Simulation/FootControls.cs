using System.Numerics;
using HKSK.Engine;
using HKX2;

namespace HKSK.Simulation;

public readonly record struct LegFeedback(Vector4 GroundPosition, float VerticalError, bool Hit, bool Planted);
public sealed record FootControlTrack(float[] Gains, float Fraction);
public sealed record FootControl(bool Enabled, float[] Gains, LegFeedback[] Legs);
public sealed record FootControlSample(string Generator, string Modifier, FootControlTrack Track, LegFeedback[] Legs);

/// <summary>AE 59309 / 60056: control generation and feedback, not scene IK.</summary>
public static class FootControls
{
    /// <summary>Track 11 through a blending transition. Fraction is not a second gain weight.</summary>
    public static FootControlTrack? Transition(FootControlTrack? from, FootControlTrack? to, float weight)
    {
        if (!(weight >= 0 && weight <= 1)) throw new ArgumentOutOfRangeException(nameof(weight));
        if (from == null && to == null) return null;
        return Combine([(new(null, from), 1 - weight), (new(null, to), weight)], 1);
    }

    internal static FootControlTrack? Combine((ModifierTracks Tracks, float Weight)[] children, float scale,
        (ModifierTracks Tracks, float Weight)[]? normal = null, float gain = 1)
    {
        float fraction = 0;
        Span<ModifierTracks.Numeric> sums = stackalloc ModifierTracks.Numeric[12];
        sums.Clear();
        foreach (var (tracks, weight) in children)
            if (tracks.Foot is { Fraction: > 0 } foot) fraction += foot.Fraction * weight;
        if (fraction == 0) return null;
        foreach (var (tracks, weight) in normal ?? children)
        {
            if (tracks.Foot is not { Fraction: > 0 } foot) continue;
            if (foot.Gains.Length != 12) throw new ArgumentException("Expected 12 foot IK gains.");
            for (int i = 0; i < sums.Length; i++) sums[i].Add(foot.Gains[i], weight, false);
        }
        foreach (ref var sum in sums) sum.Normalize();
        if (normal != null)
            foreach (var (tracks, weight) in children.AsSpan(1))
            {
                if (tracks.Foot is not { Fraction: > 0 } foot) continue;
                if (foot.Gains.Length != 12) throw new ArgumentException("Expected 12 foot IK gains.");
                for (int i = 0; i < sums.Length; i++) sums[i].Add(foot.Gains[i], weight, weight > 0);
            }
        var gains = new float[12];
        for (int i = 0; i < sums.Length; i++) gains[i] = sums[i].Value * (fraction > 0 ? gain : 1);
        return new(gains, fraction * scale);
    }

    internal static void CopyFeedback(Span<LegFeedback> legs, ReadOnlySpan<LegFeedback> driver)
    {
        int count = Math.Min(legs.Length, driver.Length);
        driver[..count].CopyTo(legs);
        legs[count..].Clear();
    }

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
            CopyFeedback(m.Legs, driver);
        }
        return result;
    }
}

internal sealed class FootControlRuntime
{
    private readonly LegFeedback[] legs;
    private readonly int[] signals;
    private readonly float[] gains;
    private readonly int[] indices;
    internal const string Prefix = "controlData/gains/";
    private static readonly string[] Names = [
        "onOffGain", "groundAscendingGain", "groundDescendingGain", "footPlantedGain", "footRaisedGain",
        "footUnlockGain", "worldFromModelFeedbackGain", "errorUpDownBias", "alignWorldFromModelGain",
        "hipOrientationGain", "maxKneeAngleDifference", "ankleOrientationGain"];

    public FootControlRuntime(hkbFootIkControlsModifier node, bool cloned, Func<string, VariableType, int> bind,
        Dictionary<string, float> properties)
    {
        // B0A6B0 retains an unbound original. The bound clone constructor at
        // B0A580 copies the gains but iterates its own initially empty leg array.
        var rows = cloned && node.m_variableBindingSet != null ? [] : node.m_legs;
        if (rows.Any(l => l.m_ungroundedEvent is { m_payload: not null } or { m_id: < -1 }))
            throw new NotSupportedException($"Invalid foot control event on {node.m_name}.");
        legs = rows.Select(l => new LegFeedback(l.m_groundPosition, l.m_verticalError, l.m_hitSomething, l.m_isPlantedMS)).ToArray();
        signals = rows.Select(l => l.m_ungroundedEvent?.m_id ?? -1).ToArray();
        var g = node.m_controlData.m_gains;
        gains = [g.m_onOffGain, g.m_groundAscendingGain, g.m_groundDescendingGain, g.m_footPlantedGain,
            g.m_footRaisedGain, g.m_footUnlockGain, g.m_worldFromModelFeedbackGain, g.m_errorUpDownBias,
            g.m_alignWorldFromModelGain, g.m_hipOrientationGain, g.m_maxKneeAngleDifference, g.m_ankleOrientationGain];
        indices = new int[gains.Length];
        for (int i = 0; i < indices.Length; i++)
        {
            string path = Prefix + Names[i];
            indices[i] = bind(path, VariableType.VARIABLE_TYPE_REAL);
            if (!properties.Remove(path, out float value)) continue;
            if (indices[i] != -1) throw new NotSupportedException($"Duplicate gain input {path}.");
            gains[i] = value;
        }
    }

    public void ReadDriver(LegFeedback[]? driver, bool generate)
    {
        // B0A710 and B0A750 keep the previous fields if the driver is absent.
        // B0A8D0 still calls B27910 with zero rows during generation.
        if (driver != null || generate) FootControls.CopyFeedback(legs, driver);
    }

    public void Raise(GraphEvents events)
    {
        for (int i = 0; i < legs.Length; i++)
            if (signals[i] >= 0 && legs[i] is { Planted: true, Hit: false }) events.Enqueue(signals[i]);
    }

    public FootControlSample Generate(string wrapper, string name, Variables words)
    {
        var values = gains.ToArray();
        for (int i = 0; i < values.Length; i++)
            if (indices[i] >= 0) values[i] = words.Real(indices[i]);
        return new(wrapper, name, new(values, 1), legs.ToArray());
    }
}
