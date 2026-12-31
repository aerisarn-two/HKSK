namespace HKSK.Simulation;

/// <summary>Control tracks on one generated output, independent of its skeletal pose.</summary>
public readonly record struct ModifierTracks(RagdollControls? Drives, FootControlTrack? Foot)
{
    // AEBD60 / AEC01B. The native unset word is not float.MaxValue.
    // An additive zero leaves an unset lane alone. The first actual value
    // then takes the accumulated weight, including earlier unset inputs.
    internal struct Numeric
    {
        private const float Unset = 3.40282e38f;
        private float value, total;
        private bool written;

        public void Add(float input, float weight, bool additive)
        {
            total += weight;
            if (input == Unset || additive && input == 0 && !written)
            {
                if (written) value *= 1 + weight;
                return;
            }
            value += input * (written ? weight : total);
            written = true;
        }

        public void Normalize()
        {
            if (total != 0 && written) value *= 1 / total;
        }

        public readonly float Value => written ? value : Unset;
    }

    /// <summary>AE 59528, children in active order with optional pose hints.
    /// Include children without writers, even at zero world or bone weights.</summary>
    public static ModifierTracks Blend((ModifierTracks Tracks, float Weight)[] children, float threshold = 0,
        bool[]? additive = null, bool subtractLast = false)
    {
        const float epsilon = 1.1920929e-7f;
        if (!(threshold >= 0 && float.IsFinite(threshold))) throw new ArgumentOutOfRangeException(nameof(threshold));
        foreach (var (_, weight) in children)
            if (!(weight >= 0 && weight <= 1)) throw new ArgumentOutOfRangeException(nameof(children));
        if (!children.Any(c => c.Weight > 0)) throw new ArgumentException("Expected a contributing child.");
        if (additive != null && additive.Length != children.Length)
            throw new ArgumentException("Expected a blend hint per child.");
        if (subtractLast && (children.Length < 2 || additive != null && (additive[^1] || additive.Count(a => !a) < 2)))
            throw new ArgumentException("Subtraction needs an active normal base and final normal child.");
        // B21E2D copies the entire output, bypassing normalization.
        if (children.Length == 1 && threshold == 0) return children[0].Tracks;
        // AEBBB1 ignores a nonpositive track on input, not on publication.
        if (children.Any(c => c.Tracks.Drives?.HasNegative == true))
            children = children.Select(c => (c.Tracks with { Drives = c.Tracks.Drives?.Positive() }, c.Weight)).ToArray();
        if (children.Count(c => c.Tracks.Drives?.Fractions.Targets > 0) > 1)
            throw new NotSupportedException("Multiple live sparse keyframe tracks in one blender are not verified.");
        if (subtractLast || additive?.Contains(true) == true)
        {
            // B233CF/B233DB finish the normal pass before B22AC9 adds
            // overlay tracks at raw weight. There is no second division.
            int end = children.Length - (subtractLast ? 1 : 0);
            var normal = children.Where((_, i) => i < end && additive?[i] != true).ToArray();
            if (children.Any(c => c.Tracks.Drives?.Fractions.Targets > 0))
                throw new NotSupportedException("Additive control tracks with live targets are not verified.");
            // The one-child shortcut applies to the whole blender only.
            var basis = Normal(normal);
            List<(ModifierTracks Tracks, float Weight)> pass = [(basis, 1)];
            for (int i = 0; i < end; i++)
                if (additive?[i] == true && children[i].Weight > epsilon) pass.Add(children[i]);
            // B228E5 subtracts at -1, then AEC370 scales only positive
            // numeric tracks. Neither fractions nor opaque modes are scaled.
            if (subtractLast) pass.Add((children[^1].Tracks, -1));
            float gain = subtractLast ? children[^1].Weight : 1;
            var inputs = pass.ToArray();
            return new(RagdollControls.Combine(inputs, 1, normal: normal, gain: gain),
                FootControls.Combine(inputs, 1, normal, gain));
        }
        return Normal(children);

        static ModifierTracks Normal((ModifierTracks Tracks, float Weight)[] inputs)
        {
            // B22B18 counts only pose contributors. B22D26 still accumulates
            // every track; AECA46 skips fraction scaling for a zero total.
            float total = 0;
            foreach (var (_, weight) in inputs)
                if (weight > epsilon) total += weight;
            float inverse = total > 0 ? 1 / total : 1;
            return new(RagdollControls.Combine(inputs, inverse), FootControls.Combine(inputs, inverse));
        }
    }
}
