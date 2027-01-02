using HKX2;

namespace HKSK.Simulation;

/// <summary>One trigger in graph event space, after resolving its clip-local time.</summary>
public readonly record struct ClipTrigger(int EventId, float Time, bool Acyclic, bool Annotation)
{
    public string? Payload { get; init; }
    internal object? PayloadSource { get; init; }
    public Cue Cue(string name) => new(name, Time, Acyclic) { Payload = Payload, PayloadSource = PayloadSource };
}

/// <summary>AE 59252 activation, with annotations already resolved to graph event IDs.</summary>
public static class ClipTriggers
{
    public static ClipTrigger[] Resolve(hkbClipGenerator clip, float assetDuration,
        IEnumerable<(float Time, int EventId)> annotations) =>
        ResolveWithSync(clip, assetDuration, annotations).Select(item => item.Trigger).ToArray();

    // AE8F8C resolves markers against the trimmed asset, whereas AEA6A2
    // and AE9F59 use the enforced duration for sorting and event delivery.
    public static (ClipTrigger Trigger, float SyncTime)[] ResolveWithSync(hkbClipGenerator clip, float assetDuration,
        IEnumerable<(float Time, int EventId)> annotations) =>
        Merge(clip, assetDuration, annotations.Select(a => new ClipTrigger(a.EventId, a.Time, false, true)));

    /// <summary>BE5756 prefers the whole symbol. Only on a miss does
    /// B2B5E0 split at the first period and require a nonempty suffix.</summary>
    public static (ClipTrigger Trigger, float SyncTime)[] ResolveAnnotations(hkbClipGenerator clip, float assetDuration,
        IEnumerable<(float Time, string Text)> annotations, Func<string, int> lookup)
    {
        return Merge(clip, assetDuration, annotations.Select(a => ResolveAnnotation(a.Time, a.Text, lookup)));
    }

    internal static ClipTrigger ResolveAnnotation(float time, string text, Func<string, int> lookup)
    {
        int id = lookup(text);
        int dot = text.IndexOf('.');
        if (id >= 0 || dot < 0 || dot == text.Length - 1)
            return new(id, time, false, true);
        return new(lookup(text[..dot]), time, false, true)
            { Payload = text[(dot + 1)..], PayloadSource = new object() };
    }

    internal static (ClipTrigger Trigger, float SyncTime)[] Merge(hkbClipGenerator clip, float assetDuration,
        IEnumerable<ClipTrigger> annotations)
    {
        float head = clip.m_cropStartAmountLocalTime;
        float play = assetDuration - (head + clip.m_cropEndAmountLocalTime);
        float duration = clip.m_enforcedDuration > 0 ? clip.m_enforcedDuration : play;
        if (!(head >= 0 && clip.m_cropEndAmountLocalTime >= 0 && play > 0 && float.IsFinite(play) &&
              clip.m_enforcedDuration >= 0 && float.IsFinite(duration)))
            throw new InvalidDataException($"Invalid trim or enforced duration on {clip.m_name}.");
        List<(ClipTrigger Trigger, float SyncTime)> triggers = [];
        foreach (var t in clip.m_triggers?.m_triggers ?? [])
        {
            if (t.m_isAnnotation) throw new NotSupportedException($"Runtime trigger in saved clip {clip.m_name}.");
            float At(float end) => t.m_acyclic ? t.m_localTime :
                Math.Clamp(t.m_relativeToEndOfClip ? t.m_localTime + end : t.m_localTime, 0, end);
            triggers.Add((new(t.m_event.m_id, At(duration), t.m_acyclic, false)
                { Payload = GraphEvents.Payload(t.m_event), PayloadSource = t.m_event.m_payload }, At(play)));
        }
        // AE7D25 bypasses just the slot annotations. AE7E1C runs on
        // the fresh control before AEB420 installs the trim. An annotation
        // beyond the tail can survive and fire at single-play completion.
        if ((clip.m_flags & 16) == 0)
            foreach (var annotation in annotations)
            {
                float local = annotation.Time - head;
                if (local >= 0 && local <= assetDuration && annotation.EventId >= 0)
                    triggers.Add((annotation with { Time = Math.Min(local, duration) }, Math.Min(local, play)));
            }
        // AEA660 sorts by resolved time, retaining duplicates and tie order.
        return triggers.OrderBy(t => t.Trigger.Time).ToArray();
    }
}
