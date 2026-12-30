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
    public static float Seek(MotionClip clip, float fraction)
    {
        float rate = (float)clip.Rate;
        float duration = clip.Animation.Duration;
        float frequency = 1 / (duration * (1 / rate));
        return SeekSeconds(clip, (1 / frequency) * fraction);
    }

    public static float SeekSeconds(MotionClip clip, float seconds, float? rate = null, float? start = null)
    {
        float duration = clip.Animation.Duration;
        float local = (rate ?? (float)clip.Rate) * seconds + (start ?? (float)clip.Start);
        if (local > duration) local -= MathF.Floor(local / duration) * duration;
        return Math.Max(0, local);
    }

    public static GraphClock From(MotionClip clip, float time, IReadOnlyCollection<string>? markers = null,
        float? rate = null, float? start = null)
    {
        float speed = Math.Max(.001f, rate ?? (float)clip.Rate);
        float scale = 1 / speed;
        float duration = clip.Animation.Duration * scale;
        float local = (time - (start ?? (float)clip.Start)) * scale;
        if (local < 0) local += duration;
        local = Math.Min(duration, local);
        SyncPoint[] points = clip.Points.Count == 0 ? [] : clip.Points
            .Where(p => markers == null || markers.Contains(p.Name))
            .Select(p => new SyncPoint(p.Name, (float)p.Time * scale)).ToArray();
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
        int a = Array.FindIndex(Points, p => p.Name == left);
        int b = Array.FindIndex(Points, p => p.Name == right);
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
        if (children.Any(c => c.Frequency == 0)) return Inactive;
        var a = children[0];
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
        foreach (float w in weights) sum += w;
        if (sum == 0) return Inactive;
        float frequency;
        if (shared.Length < 2)
        {
            float duration = 0;
            for (int j = 0; j < children.Length; j++) duration += weights[j] / children[j].Frequency;
            frequency = Math.Max(threshold, sum) / duration;
            if (shared.Length == 1) shared[0] = new(shared[0].Name, 0);
        }
        else
        {
            float length = 0;
            float Segment(GraphClock c, int i)
            {
                string name = shared[i].Name, last = shared[i == 0 ? shared.Length - 1 : i - 1].Name;
                float t = c.At(Array.FindIndex(c.Points, p => p.Name == name));
                float start = c.At(Array.FindIndex(c.Points, p => p.Name == last));
                return (t > start ? t : c.Period + t) - start;
            }
            for (int i = 0; i < shared.Length; i++)
            {
                float segment = 0;
                for (int j = 0; j < children.Length; j++)
                    if (weights[j] > 0) segment += Segment(children[j], i) * weights[j];
                length += segment * (1 / sum);
                shared[i] = new(shared[i].Name, length);
            }
            frequency = 1 / length;
        }
        var parent = new GraphClock(frequency, 0, true, shared);
        return parent with { Local = parent.Decode(phase) };
    }
}
