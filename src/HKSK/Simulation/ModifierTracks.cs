namespace HKSK.Simulation;

/// <summary>Control tracks on one generated output, independent of its skeletal pose.</summary>
public readonly record struct ModifierTracks(RagdollControls? Drives, FootControlTrack? Foot)
{
    /// <summary>AE 59528, normal children in active order. Include children
    /// without writers, even when their world or bone weights are zero.</summary>
    public static ModifierTracks Blend((ModifierTracks Tracks, float Weight)[] children, float threshold = 0)
    {
        float total = 0;
        if (!(threshold >= 0 && float.IsFinite(threshold))) throw new ArgumentOutOfRangeException(nameof(threshold));
        foreach (var (_, weight) in children)
        {
            if (!(weight >= 0 && weight <= 1)) throw new ArgumentOutOfRangeException(nameof(children));
            total += weight;
        }
        if (total == 0) throw new ArgumentException("Expected a contributing child.");
        // B21E2D copies the entire output, bypassing normalization.
        if (children.Length == 1 && threshold == 0) return children[0].Tracks;
        if (children.Count(c => c.Tracks.Drives?.Fractions.Targets > 0) > 1)
            throw new NotSupportedException("Multiple live sparse keyframe tracks in one blender are not verified.");
        // B233CF normalizes the data per track; B233DB then scales all
        // on-fractions by the reciprocal of the total child weight.
        float inverse = 1 / total;
        return new(RagdollControls.Combine(children, inverse), FootControls.Combine(children, inverse));
    }
}
