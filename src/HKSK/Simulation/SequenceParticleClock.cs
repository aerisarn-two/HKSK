namespace HKSK.Simulation;

/// <summary>NiPSysUpdateCtlr slot 39. Its input timestamp and published
/// particle-system time are independent of the emitter's local clock.</summary>
public sealed class SequenceParticleClock(float frequency = 1, float phase = 0)
{
    public float StartTime { get; private set; } = float.MinValue;
    public float LastTime { get; private set; } = float.MinValue;
    public float Accumulated { get; private set; }
    public float ScaledTime { get; private set; } = float.MinValue;

    // FA27F0 scans for the first emitter and tests its cycle, not this
    // controller's forced clamp. A long gap consumes only the input time.
    // A changed input can still produce no slot 56 call.
    public bool Advance(float time, float? loopingLifeSpan, bool enabled = true, bool force = false)
    {
        if (LastTime != float.MinValue && loopingLifeSpan is float life && time - LastTime > life)
            LastTime = time;
        if (!enabled || (!force && LastTime == time)) return false;
        if (StartTime == float.MinValue) StartTime = time;
        Accumulated += (LastTime == float.MinValue ? time : time - LastTime) * frequency;
        LastTime = time;
        float scaled = Math.Clamp(Accumulated + phase, float.MinValue, float.MaxValue);
        if (!force && scaled == ScaledTime) return false;
        ScaledTime = scaled;
        return true;
    }
}
