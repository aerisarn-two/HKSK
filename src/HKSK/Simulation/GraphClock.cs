namespace HKSK.Simulation;

/// <summary>AE 58383. A state machine aliases its direct child's sync info.
/// Even this identity mapping performs the float phase round trip.</summary>
internal static class GraphClock
{
    // Independent destination seek: B1BF8D -> ACDFE0 -> AE90A0.
    // The effect supplies sync seconds, not an absolute animation time.
    public static float Seek(MotionClip clip, float fraction)
    {
        float rate = (float)clip.Rate;
        float duration = clip.Animation.Duration;
        float frequency = 1 / (duration * (1 / rate));
        float local = rate * ((1 / frequency) * fraction) + (float)clip.Start;
        if (local > duration) local -= MathF.Floor(local / duration) * duration;
        return Math.Max(0, local);
    }

    public static float ChildStep(MotionClip clip, ClipClock clock, float dt)
    {
        float speed = Math.Max(.001f, (float)clip.Rate);
        float scale = 1 / speed;
        float duration = clip.Animation.Duration * scale;
        float local = (clock.Local - (float)clip.Start) * scale;
        if (local < 0) local += duration;
        local = Math.Min(duration, local);
        float frequency = 1 / duration;
        float period = 1 / frequency;
        float cycles = dt >= period ? MathF.Floor(dt / period) : 0;
        float target = dt - cycles * period + local;
        if (target > period)
        {
            target -= MathF.Floor(target / period) * period;
            if (target >= local) target = local - .00001f;
        }
        float mapped = RoundTrip(clip, target, frequency, period, scale);
        if (mapped < local) mapped += period;
        return mapped + cycles * period - local;
    }

    // 58544 -> 58546. A marker exactly at the target closes the preceding interval.
    private static float RoundTrip(MotionClip clip, float target, float frequency, float period, float scale)
    {
        var points = clip.Points;
        if (points.Count == 0) return Math.Clamp(target * frequency, 0, 1) / frequency;
        float At(int i) => (float)points[i].Time * scale;
        int next = 0;
        while (next < points.Count && At(next) < target) next++;
        if (!clip.Loop && next == 0 && At(0) == 0)
        {
            if (points.Count == 1) return 0;
            next++;
        }
        bool seam = clip.Loop && (next == 0 || next == points.Count);
        float start = next == 0 ? seam ? At(points.Count - 1) - period : 0 : At(next - 1);
        float end = next == points.Count ? seam ? At(0) + period : period : At(next);
        float fraction = clip.Loop && points.Count == 1
            ? ((target < At(0) ? target + period : target) - At(0)) * frequency
            : (target - start) / (end - start);
        fraction = Math.Clamp(fraction, 0, 1);
        if (!seam) return start + fraction * (end - start);
        float last = At(points.Count - 1);
        float result = last + fraction * (points.Count == 1 ? period : At(0) + period - last);
        return result + .00001f < period ? result : Math.Clamp(result - period, 0, period);
    }
}
