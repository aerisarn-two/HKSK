namespace HKSK.Simulation;

/// <summary>Particle system state at a controller visit, independent of graph time.</summary>
public readonly record struct SequenceParticleFrame(float Time, float Scale = 1, float PreviousScale = 1,
    float? RateScratch = null);
public sealed record SequenceEmission(float Time, float[] Ages);

/// <summary>Manager-controlled NiPSysEmitterCtlr through the call to emitter slot 42.
/// One instance per controller, not per sequence or particle system.</summary>
public sealed class SequenceEmitter(float start, float stop, float frequency, float phase, bool loop)
{
    public const int DefaultBirthLimit = 15; // +20CF408
    public float LastTime { get; private set; } = float.MinValue;
    public float Accumulated { get; private set; }
    public float ScaledTime { get; private set; } = float.MinValue;
    public float Previous { get; private set; } = float.MinValue;
    public bool Active { get; private set; }
    public float Fraction { get; private set; }
    public SequenceFloat? Source { get; private set; }
    public bool UsedScratch { get; private set; }
    private float? rateWord;

    // F9AAF0 resets the emitter cursor on a backward scene timestamp,
    // even if the controller itself will not run. EF86D0 advances a
    // separate frequency/phase clock from the scene context.
    public void Update(float time, bool enabled, float lifeSpan, SequenceParticleFrame system,
        SequenceFloatBlend birthRate, SequenceBoolBlend visibility, Action<SequenceEmission> emit,
        ushort limit = DefaultBirthLimit)
    {
        UsedScratch = false;
        rateWord = system.RateScratch;
        if (time < LastTime) Previous = float.MinValue;
        ScaledTime = float.MinValue;
        if (loop && LastTime != float.MinValue && time - LastTime > lifeSpan) LastTime = time;
        if (!enabled || LastTime == time) return;
        Accumulated += (LastTime == float.MinValue ? time : time - LastTime) * frequency;
        LastTime = time;
        float scaled = Accumulated + phase;
        if (loop)
        {
            float span = stop - start;
            scaled = span == 0 ? start : (scaled - start) % span + start;
            if (scaled < start) scaled += span;
        }
        ScaledTime = Math.Clamp(scaled, start, stop);
        if (ScaledTime == float.MinValue) return;

        var gate = visibility.Dominant();
        var rate = birthRate.Dominant();
        if (gate == null || rate == null)
        {
            Source = null;
            return;
        }
        var (curve, local) = rate.Value;
        var (control, gateTime) = gate.Value;
        if (gateTime == float.MinValue && local == float.MinValue) local = ScaledTime;
        if (Source != curve)
        {
            Source = curve;
            Previous = local;
            Active = control.Sample(local) ?? Active;
            return;
        }
        if (control.Keys.IsEmpty)
        {
            if (control.Sample(0) == true) ConstantGate(curve, local, system, emit, limit);
        }
        else KeyedGate(control, curve, local, system, emit, limit);
    }

    private void ConstantGate(SequenceFloat curve, float time, SequenceParticleFrame system,
        Action<SequenceEmission> emit, ushort limit)
    {
        float old = Previous;
        Previous = time;
        if (curve.Keys.IsEmpty)
        {
            if (old > time) old = 0;
            if (curve.Sample(0) is float rate)
                Request(system.Time + (time - old), time, old, 0, time, rate, system, emit, limit);
            return;
        }
        float first = curve.Keys[0].Time, last = curve.Keys[^1].Time, tail = 0;
        if (old > time)
        {
            tail = last - old;
            Request(system.Time + tail, last, old, first, last, Rate(curve, old + tail * .5f), system, emit, limit);
            old = first;
        }
        float delta = time - old;
        Request(system.Time + delta + tail, time, old, first, time, Rate(curve, old + delta * .5f), system, emit, limit);
    }

    // F9B0E7 and F9B5A1 ignore AL. An invalid extrapolation can leave the
    // output word untouched, notably after F9AB06 reset the previous time.
    private float Rate(SequenceFloat curve, float time)
    {
        if (curve.Sample(time) is float value)
        {
            rateWord = value;
            return value;
        }
        UsedScratch = true;
        return rateWord ?? throw new InvalidDataException("Supply emitter rate scratch after an invalid sample.");
    }

    // F9B19B uses a private step cursor and scans runs of true keys. A
    // wrapped interval has a strict upper test when looking past the seam.
    private void KeyedGate(SequenceBool control, SequenceFloat curve, float time, SequenceParticleFrame system,
        Action<SequenceEmission> emit, ushort limit)
    {
        var keys = control.Keys;
        float old = Previous;
        bool active = Active;
        int index = 0;
        Active = control.Step(time, ref index);
        Previous = time;
        if (old == float.MinValue) return;
        const int maxRuns = 20;
        for (int run = 0; run < maxRuns; run++)
        {
            bool wrap = old > time;
            int i = 0;
            if (active)
            {
                i = keys.Length;
                while (i > 0 && (keys[i-1].Time > old || keys[i-1].Value)) i--;
            }
            else
            {
                while (i < keys.Length && (!keys[i].Value || keys[i].Time <= old || !wrap && keys[i].Time > time)) i++;
                if (i == keys.Length && wrap)
                {
                    i = 0;
                    while (i < keys.Length && (!keys[i].Value || keys[i].Time >= time)) i++;
                }
            }
            if (i == keys.Length) return;
            float begin = keys[i].Time;
            while (i < keys.Length && keys[i].Value) i++;
            float end = keys[Math.Min(i, keys.Length - 1)].Time;
            float upper = end, from = old, to = time, sample = time;
            if (wrap)
            {
                if (end > old) to = keys[^1].Time;
                else
                {
                    from = keys[0].Time;
                    upper = MathF.Min(end, time);
                }
                sample = begin + (upper - begin) * .5f;
            }
            else if (end < time)
            {
                to = end;
                sample = begin + (end - begin) * .5f;
            }
            float clock = system.Time;
            if (wrap) clock += stop - start;
            Request(clock + time - old, to, from, begin, upper, Rate(curve, sample), system, emit, limit);
            if (time <= end) break;
            old = to;
            active = control.Step(old, ref index);
        }
    }

    // F9BCF0 accumulates only the fractional part, then narrows the
    // integer count to a word before applying the per-request ceiling.
    private void Request(float clock, float to, float from, float begin, float end, float rate,
        SequenceParticleFrame system, Action<SequenceEmission> emit, ushort limit)
    {
        if (!(rate > 0 && begin < end && to > begin && from < end)) return;
        float scaledRate = system.Scale * rate;
        float high = scaledRate * (MathF.Min(to, end) - begin);
        float low = system.PreviousScale * rate * (from < begin ? 0 : from - begin);
        float difference = high - low;
        float amount = difference > 0 ? difference : 0; // MAXSS selects zero for unordered inputs.
        float whole = MathF.Floor(amount);
        Fraction += amount - whole;
        if (Fraction >= 1)
        {
            if (system.Scale > 0 && system.PreviousScale > 0) whole++;
            Fraction--;
        }
        // CVTTSS2SI returns INT_MIN (low word zero) on overflow.
        int count = whole >= 2147483648f ? 0 : Math.Min(unchecked((ushort)(int)whole), limit);
        var ages = new float[count];
        float period = 1 / scaledRate;
        for (int i = 0; i < count; i++) ages[i] = i * period;
        emit(new(clock, ages));
    }
}
