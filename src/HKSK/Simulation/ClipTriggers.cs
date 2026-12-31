using HKX2;

namespace HKSK.Simulation;

/// <summary>One trigger in graph event space, after resolving its clip-local time.</summary>
public readonly record struct ClipTrigger(int EventId, float Time, bool Acyclic, bool Annotation);

/// <summary>AE 59252 activation, with annotations already resolved to graph event IDs.</summary>
public static class ClipTriggers
{
    public static ClipTrigger[] Resolve(hkbClipGenerator clip, float assetDuration,
        IEnumerable<(float Time, int EventId)> annotations)
    {
        float head = clip.m_cropStartAmountLocalTime;
        float duration = assetDuration - (head + clip.m_cropEndAmountLocalTime);
        if (!(head >= 0 && clip.m_cropEndAmountLocalTime >= 0 && duration > 0 && float.IsFinite(duration)) ||
            clip.m_enforcedDuration != 0)
            throw new NotSupportedException($"Invalid trim or enforced duration on {clip.m_name}.");
        List<ClipTrigger> triggers = [];
        foreach (var t in clip.m_triggers?.m_triggers ?? [])
        {
            if (t.m_isAnnotation) throw new NotSupportedException($"Runtime trigger in saved clip {clip.m_name}.");
            float time = t.m_localTime;
            if (!t.m_acyclic)
            {
                if (t.m_relativeToEndOfClip) time += duration;
                time = Math.Clamp(time, 0, duration);
            }
            triggers.Add(new(t.m_event.m_id, time, t.m_acyclic, false));
        }
        // AE7D25 bypasses just the slot annotations. AE7E1C runs on
        // the fresh control before AEB420 installs the trim. An annotation
        // beyond the tail can survive and fire at single-play completion.
        if ((clip.m_flags & 16) == 0)
            foreach (var (time, id) in annotations)
            {
                float local = time - head;
                if (local >= 0 && local <= assetDuration && id >= 0)
                    triggers.Add(new(id, Math.Min(local, duration), false, true));
            }
        // AEA660 sorts by resolved time, retaining duplicates and tie order.
        return triggers.OrderBy(t => t.Time).ToArray();
    }
}
