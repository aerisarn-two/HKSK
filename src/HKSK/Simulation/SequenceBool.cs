namespace HKSK.Simulation;

public readonly record struct SequenceBoolKey(float Time, bool Value);
public enum SequenceBoolMode { Step, Timeline }

/// <summary>Persistent NiBoolInterpolator or NiBoolTimelineInterpolator.
/// A null pose represents the unset byte (2), distinct from false.</summary>
public sealed class SequenceBool
{
    private readonly SequenceBoolKey[] keys;
    private readonly SequenceBoolMode mode;
    public float LastTime { get; private set; } = float.MinValue;
    public bool? Value { get; private set; }
    public int Index { get; private set; }
    public int PreviousIndex { get; private set; }
    public bool PreviousRaw { get; private set; }

    public SequenceBool(bool? pose, SequenceBoolMode mode, IReadOnlyList<SequenceBoolKey> keys)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        Value = pose;
        this.mode = mode;
        this.keys = [.. keys];
    }

    public bool? Sample(float time)
    {
        if (!float.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
        if (time == LastTime) return Value;
        if (keys.Length > 0)
        {
            if (mode == SequenceBoolMode.Timeline) PreviousIndex = Index;
            bool raw = Step(time);
            Value = raw;
            if (mode == SequenceBoolMode.Timeline)
            {
                // F763DE compares the unmodified endpoints, not the last
                // returned pulse. A backward seek scans across the seam.
                if (raw == PreviousRaw && Index != PreviousIndex)
                {
                    int end = Index < PreviousIndex ? keys.Length + Index : Index;
                    for (int i = PreviousIndex + 1; i < end; i++)
                        if (keys[i % keys.Length].Value != raw)
                        {
                            Value = !raw;
                            break;
                        }
                }
                PreviousRaw = raw;
            }
        }
        if (Value.HasValue) LastTime = time;
        return Value;
    }

    internal float? SampleNumber(float time) => Sample(time) switch { true => 1, false => 0, null => null };

    private bool Step(float time)
    {
        // F8FE00 stores the left interval even when F920C0 returns its
        // right endpoint. Equal timestamps use fraction one.
        if (keys.Length == 1 || time == float.MinValue) return keys[0].Value;
        if (time < keys[Index].Time) Index = 0;
        while (Index + 1 < keys.Length && time > keys[Index + 1].Time) Index++;
        var a = keys[Index];
        if (Index + 1 == keys.Length) return a.Value;
        var b = keys[Index + 1];
        return b.Time == a.Time || (time - a.Time) / (b.Time - a.Time) >= 1 ? b.Value : a.Value;
    }
}
