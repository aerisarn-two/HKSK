namespace HKSK.Simulation;

/// <summary>AE 58383. A state machine aliases its direct child's sync info.
/// Even this identity mapping performs the float phase round trip.</summary>
internal readonly record struct GraphClock(float Frequency, float Local, bool Loop, SyncPoint[] Points)
{
    public static GraphClock Inactive => new(0, 0, false, []);
    public float Period => 1 / Frequency;
    private float At(int i) => (float)Points[i].Time;
    private readonly record struct Phase(string? Left, string? Right, float Fraction);

    // Independent destination seek: B1BF8D -> ACDFE0 -> AE90A0.
    // The effect supplies sync seconds, not an absolute animation time.
    public static (float Time, bool Returning) SeekSeconds(MotionClip clip, float seconds, float? rate = null, float? start = null)
    {
        bool roundTrip = clip.PingPong == PingPongMode.RoundTrip;
        float duration = roundTrip ? 2 * clip.PlayDuration : clip.PlayDuration;
        float speed = rate ?? (float)clip.Rate;
        float local = MathF.Abs(clip.ControlRate(speed)) * seconds + clip.ControlStart(start ?? (float)clip.Start);
        if (local > duration) local -= MathF.Floor(local / duration) * duration;
        local = Math.Max(0, local);
        bool returning = roundTrip && local > duration * .5f;
        if (returning) local = duration - local;
        if (speed < 0) local = duration - local;
        if (roundTrip && local > clip.PlayDuration)
            throw new NotSupportedException($"Reverse round-trip seek outside the asset on {clip.Name}.");
        return (local + clip.CropStart, returning);
    }

    public static GraphClock From(MotionClip clip, float time, IReadOnlyCollection<string>? markers = null,
        float? rate = null, float? start = null, bool returning = false)
    {
        float speed = rate ?? (float)clip.Rate;
        if (speed == 0) return Inactive;
        float scale = 1 / MathF.Abs(clip.ControlRate(speed));
        float duration = clip.PlayDuration * scale;
        float local = (time - clip.CropStart - clip.ControlStart(start ?? (float)clip.Start)) * scale;
        if (local < 0) local += duration;
        // AE8E80 doubles the duration after fixing the local origin.
        if (clip.PingPong == PingPongMode.RoundTrip) duration *= 2;
        if ((speed < 0) != returning) local = duration - local;
        local = Math.Min(duration, local);
        // AE8F03 uses the saved/bound speed, not AEA5C0's control rate.
        float markerScale = 1 / MathF.Abs(speed);
        SyncPoint[] points = clip.Points.Count == 0 ? [] : clip.Points
            .Where(p => markers == null || markers.Contains(p.Name))
            .Select(p => new SyncPoint(p.Name, (float)p.Time * markerScale)).ToArray();
        return new(1 / duration, local, clip.Loop, points);
    }

    public float ChildStep(GraphClock child, float dt)
    {
        // AD0FF6–AD1148: either missing frequency passes the incoming step through.
        if (Frequency == 0 || child.Frequency == 0) return dt;
        float period = Period;
        float cycles = dt >= period ? MathF.Floor(dt / period) : 0;
        float target = dt - cycles * period + Local;
        if (target > period)
        {
            target -= MathF.Floor(target / period) * period;
            if (target >= Local) target = Local - .00001f;
        }
        float mapped = child.Decode(Encode(target));
        if (mapped < child.Local) mapped += child.Period;
        return mapped + cycles * child.Period - child.Local;
    }

    // 58544. A marker exactly at the target closes the preceding interval.
    private Phase Encode(float target)
    {
        int count = Points.Length;
        if (count == 0) return new(null, null, Math.Clamp(target * Frequency, 0, 1));
        if (Loop && count == 1)
            return new(Points[0].Name, Points[0].Name,
                Math.Clamp(((target < At(0) ? target + Period : target) - At(0)) * Frequency, 0, 1));
        int next = 0;
        while (next < count && At(next) < target) next++;
        if (!Loop && next == 0 && At(0) == 0)
        {
            if (count == 1) return new(null, null, 0);
            next++;
        }
        float start = next == 0 ? Loop ? At(count - 1) - Period : 0 : At(next - 1);
        float end = next == count ? Loop ? At(0) + Period : Period : At(next);
        return new(next > 0 ? Points[next - 1].Name : Loop ? Points[^1].Name : null,
            next < count ? Points[next].Name : Loop ? Points[0].Name : null,
            Math.Clamp((target - start) / (end - start), 0, 1));
    }

    // 58546. The seam epsilon applies only to intervals wrapping in the child.
    private float Decode(Phase phase)
    {
        var (left, right, t) = phase;
        if (left == null && right == null) return t / Frequency;
        // ADC926/ADC9C4/ADC960 stop at the first hit for a head, tail
        // or same-ID cycle. ADCA46 scans both distinct IDs to the end.
        bool pair = left != null && right != null && left != right;
        var points = Points;
        int Find(string? name) => pair ? Array.FindLastIndex(points, p => p.Name == name)
                                      : Array.FindIndex(points, p => p.Name == name);
        int a = Find(left), b = Find(right);
        if ((left != null && a < 0) || (right != null && b < 0))
            throw new InvalidDataException("Missing shared sync point.");
        float start = a < 0 ? 0 : At(a);
        float end = b < 0 ? Period : At(b);
        if (a < 0 || b < 0 || a < b) return start + t * (end - start);
        float result = start + t * (a == b ? Period : end + Period - start);
        return result + .00001f < Period ? result : Math.Clamp(result - Period, 0, Period);
    }

    public float MapTo(GraphClock child) => child.Decode(Encode(Local));

    public GraphClock Advanced(float step)
    {
        float time = Local + step;
        if (Frequency != 0 && time > Period) time -= (int)(time / Period) * Period;
        return this with { Local = time };
    }

    // 60046 uses the source phase on entry and the advanced *previous parent*
    // on subsequent frames. Interpolate segment lengths, then accumulate them.
    public static GraphClock Blend(GraphClock[] children, ReadOnlySpan<float> weights, GraphClock? previous,
        float threshold = 0)
    {
        var a = children[0];
        // B266C0 counts membership once per child but emits every matching
        // occurrence in the first child's order, including repeated IDs.
        var shared = a.Points.Where(p => children.All(c => c.Points.Any(q => p.Name == q.Name))).ToArray();
        GraphClock origin = previous is { } old && old.Points.Length == shared.Length
            ? old : a with { Points = shared };
        // B2686D–B268A4: after a zero-frequency interruption, a change in
        // common marker count is what makes the source the phase donor again.
        if (origin.Frequency == 0) return Inactive;
        // 58545 keeps the donor's order but only the currently shared IDs.
        if (origin.Points.Any(p => !shared.Any(q => q.Name == p.Name)))
            origin = origin with { Points = origin.Points.Where(p => shared.Any(q => q.Name == p.Name)).ToArray() };
        var phase = origin.Encode(origin.Local);
        float sum = 0;
        for (int j = 0; j < children.Length; j++)
            if (children[j].Frequency != 0) sum += weights[j];
        // B2687D copies the donor's cyclic bit only on initialization or
        // a marker-count change. With the previous parent it stays latched.
        bool segmented = shared.Length > (origin.Loop ? 1 : 0);
        if (sum == 0)
        {
            if (segmented)
                throw new NotSupportedException("Zero timing weight with shared marker segments produces a nonfinite clock.");
            return Inactive;
        }
        float frequency;
        if (!segmented)
        {
            float duration = 0;
            // B26D21 skips a zero-frequency child, not its siblings.
            for (int j = 0; j < children.Length; j++)
                if (children[j].Frequency != 0) duration += weights[j] / children[j].Frequency;
            frequency = Math.Max(threshold, sum) / duration;
            if (shared.Length == 1) shared[0] = new(shared[0].Name, 0);
        }
        else
        {
            // B269B3 starts at the first occurrence of the last shared ID.
            // B26A01 walks forward, wrapping as often as the order requires.
            Span<float> segments = stackalloc float[shared.Length];
            segments.Clear();
            float tail = 0;
            string last = shared[^1].Name;
            for (int j = 0; j < children.Length; j++)
            {
                if (weights[j] <= 0) continue;
                var c = children[j];
                int cursor = Array.FindIndex(c.Points, p => p.Name == last);
                if (!origin.Loop) tail += (c.Period - c.At(cursor)) * weights[j];
                for (int i = 0; i < shared.Length; i++)
                {
                    float start = c.At(cursor);
                    if (shared.Length > 1)
                    {
                        do cursor = (cursor + 1) % c.Points.Length;
                        while (c.Points[cursor].Name != shared[i].Name);
                    }
                    float t = c.At(cursor);
                    float segment = !origin.Loop && i == 0 ? t : (t > start ? t : c.Period + t) - start;
                    segments[i] += segment * weights[j];
                }
            }
            float length = 0;
            for (int i = 0; i < shared.Length; i++)
            {
                length += segments[i] * (1 / sum);
                shared[i] = new(shared[i].Name, length);
            }
            // B26B91 divides rather than multiplying by the reciprocal.
            if (!origin.Loop) length += tail / sum;
            frequency = 1 / length;
        }
        var parent = new GraphClock(frequency, 0, origin.Loop, shared);
        return parent with { Local = parent.Decode(phase) };
    }
}
