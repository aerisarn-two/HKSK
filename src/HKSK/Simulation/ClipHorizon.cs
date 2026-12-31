namespace HKSK.Simulation;

/// <summary>One resolved active clip at BE03D0. Local is the raw control
/// time, speed is the generator's playbackSpeed, and cues use resolved
/// event times. This estimates a scheduling limit, not cue delivery.</summary>
public readonly record struct ClipHorizon(float Local, float Speed, float PlayDuration,
    float EnforcedDuration, bool Loop, bool Returning, IReadOnlyList<Cue> Cues)
{
    public float Deadline()
    {
        if (!float.IsFinite(Local) || !float.IsFinite(Speed) || !float.IsFinite(PlayDuration) ||
            !(EnforcedDuration >= 0 && float.IsFinite(EnforcedDuration)) || Loop && Returning)
            throw new InvalidDataException("Invalid control for graph scheduling.");
        if (Cues.Count == 0) return float.MaxValue;
        // BE04D6 divides the saved speed first, unlike ControlRate. It
        // leaves Local in asset seconds even for trims and enforced duration.
        float speed = EnforcedDuration > 0 ? (Speed / EnforcedDuration) * PlayDuration : Speed;
        float duration = EnforcedDuration > 0 ? EnforcedDuration : PlayDuration;
        if (Returning) speed = -speed;
        if (speed == 0 || duration <= 0) return float.MaxValue;
        float first = float.MaxValue, next = float.MaxValue;
        float last = float.MinValue, prior = float.MinValue;
        foreach (var cue in Cues)
        {
            float time = (float)cue.Time;
            if (!float.IsFinite(time)) throw new InvalidDataException("Invalid cue time.");
            if (!cue.Once) time = Math.Clamp(time, 0, duration);
            if (time < Local)
            {
                first = Math.Min(first, time);
                prior = Math.Max(prior, time);
            }
            else
            {
                next = Math.Min(next, time);
                last = Math.Max(last, time);
            }
        }
        float local = Local;
        if (speed < 0)
        {
            local = duration - local;
            first = duration - last;
            next = duration - prior;
            speed = -speed;
        }
        float inverse = 1 / speed;
        if (!Loop) return (Math.Min(next, duration) - local) * inverse;
        return Math.Min((next - local) * inverse, ((duration - local) + first) * inverse);
    }

    /// <summary>Minimum over active clips. An empty set gives FLT_MAX.</summary>
    public static float Earliest(IEnumerable<ClipHorizon> active)
    {
        float result = float.MaxValue;
        foreach (var clip in active) result = Math.Min(result, clip.Deadline());
        return result;
    }
}
