namespace HKSK.Simulation;

/// <summary>Time in clip-local seconds, before playback speed is applied.</summary>
public readonly record struct SyncPoint(string Name, double Time);

/// <summary>
/// Piecewise-linear correspondence of two cyclic clocks. See native_check.py
/// for differential checks against AE 60047.
/// The returned time is unwrapped: crossing zero never reverses root motion.
/// </summary>
public sealed class PhaseMap
{
    private readonly double[] source, target;
    private readonly double period, otherPeriod;
    public IReadOnlyList<string> Shared { get; }

    /// <summary>All nonempty common subsets with the same cyclic order, in source order.</summary>
    public static IEnumerable<string[]> CompatibleSubsets(MotionClip a, MotionClip b)
    {
        var other = b.Points.Select(p => p.Name).ToArray();
        var shared = a.Points.Select(p => p.Name).Intersect(other).ToArray();
        for (int mask = 1; mask < 1 << shared.Length; mask++)
        {
            var names = shared.Where((_, i) => (mask & (1 << i)) != 0).ToArray();
            int first = Array.IndexOf(other, names[0]);
            var rotated = other.Skip(first).Concat(other.Take(first)).Where(names.Contains);
            if (names.SequenceEqual(rotated)) yield return names;
        }
    }

    public PhaseMap(double duration, IEnumerable<SyncPoint> markers,
        double otherDuration, IEnumerable<SyncPoint> otherMarkers)
    {
        var a = Validate(duration, markers);
        var b = Validate(otherDuration, otherMarkers);
        var names = a.Select(x => x.Name).Intersect(b.Select(x => x.Name)).ToArray();
        Shared = names;
        period = duration;
        otherPeriod = otherDuration;
        source = new double[names.Length + 1];
        target = new double[source.Length];
        for (int i = 0; i < names.Length; i++)
        {
            source[i] = a.Single(x => x.Name == names[i]).Time;
            double t = b.Single(x => x.Name == names[i]).Time;
            if (i > 0 && t < target[0]) t += otherPeriod;
            if (i > 0 && t <= target[i - 1])
                throw new InvalidDataException("Common sync points differ in cyclic order.");
            target[i] = t;
        }
        source[^1] = source[0] + period;
        target[^1] = target[0] + otherPeriod;
    }

    internal static SyncPoint[] Validate(double duration, IEnumerable<SyncPoint> markers, bool leaf = false)
    {
        if (!double.IsFinite(duration) || duration <= 0)
            throw new ArgumentOutOfRangeException(nameof(duration));
        var points = markers.ToArray();
        if (points.Length > 8) throw new InvalidDataException("More than eight sync points.");
        var names = new HashSet<string>();
        SyncPoint? previous = null;
        foreach (var p in points)
        {
            if (leaf && p == previous) continue;
            if (string.IsNullOrWhiteSpace(p.Name) || !leaf && !names.Add(p.Name))
                throw new InvalidDataException("Missing or repeated sync name: " + p.Name);
            if (!(p.Time >= 0 && (p.Time < duration || leaf && p.Time == duration) && p.Time > (previous?.Time ?? -1)))
                throw new InvalidDataException($"Invalid sync time {p.Time} for {p.Name} (duration {duration}).");
            previous = p;
        }
        return points;
    }

    /// <summary>Destination time, seconds per source second and distance to next knot.</summary>
    public (double Time, double Slope, double Remaining) At(double time)
    {
        if (!double.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
        if (Shared.Count == 0)
            return (time * otherPeriod / period, otherPeriod / period, double.PositiveInfinity);
        double cycle = Math.Floor((time - source[0]) / period);
        double t = time - cycle * period;
        int i = 0;
        while (i + 1 < source.Length && t >= source[i + 1] - 1e-12) i++;
        if (i == source.Length - 1) { i = 0; cycle++; t -= period; }
        double slope = (target[i + 1] - target[i]) / (source[i + 1] - source[i]);
        return (target[i] + (t - source[i]) * slope + cycle * otherPeriod, slope, source[i + 1] - t);
    }

    /// <summary>
    /// Initial cyclic parent sync info, two positive-frequency inputs at
    /// unit speed (AE 60046). Its origin is the last common source marker.
    /// In the multi-marker case Havok represents that knot at the end.
    /// </summary>
    public (double Duration, double Local, SyncPoint[] Points) Parent(double time, double weight)
    {
        if (!(weight >= 0 && weight <= 1)) throw new ArgumentOutOfRangeException(nameof(weight));
        double Mix(double a, double b) => a * (1 - weight) + b * weight;
        double duration = Mix(period, otherPeriod);
        var points = new SyncPoint[Shared.Count];
        double from = 0, to = 0;
        if (points.Length > 0)
        {
            from = source[^2];
            to = target[^2];
            for (int i = 0; i < points.Length; i++)
                points[i] = new(Shared[i], points.Length == 1 ? 0 :
                    duration + Mix(source[i] - from, target[i] - to));
        }
        double local = Mix(time - from, At(time).Time - to);
        return (duration, local - duration * Math.Floor(local / duration), points);
    }
}
