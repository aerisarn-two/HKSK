using HKFBX.Model;
using HKX2;

namespace HKSK.Simulation;

/// <summary>One appended character binding slot (BE49BB). The source is
/// the ordinary animation binding, not another synchronized actor's slot.</summary>
public sealed class SynchronizedSlot(Skeleton rig, string? prefix)
{
    public SynchronizedBinding? Binding { get; private set; }
    public hkaAnimationBinding? Source { get; private set; }
    public IReadOnlyList<ClipTrigger> Annotations { get; private set; } = [];

    // BBC660 creates the map and resolves all annotations only once. An
    // existing binding replaces just its animation pointer at BBC78B.
    public void Attach(hkaAnimationBinding source, Func<string, int> lookup)
    {
        var animation = source.m_animation ?? throw new InvalidDataException("Missing synchronized animation.");
        if (Binding == null)
        {
            var binding = new SynchronizedBinding(rig.Bones.Select(b => b.Name).ToArray(),
                animation.m_annotationTracks.Select(t => t.m_trackName).ToArray(),
                animation.m_numberOfTransformTracks, source.m_transformTrackToBoneIndices.Count, prefix);
            List<ClipTrigger> annotations = [];
            foreach (var track in animation.m_annotationTracks)
                foreach (var item in track.m_annotations)
                {
                    var tag = Resolve(item.m_time, item.m_text, prefix, lookup);
                    if (tag.EventId >= 0) annotations.Add(tag);
                }
            Binding = binding;
            Annotations = annotations.AsReadOnly();
        }
        else if (Binding.TransformCount != animation.m_numberOfTransformTracks)
            throw new NotSupportedException("Changing synchronized track count on a retained binding.");
        Source = source;
    }

    // BBC7C0 clears the animation, not the binding or its annotation array.
    public void Detach() => Source = null;

    // BBD0EC, BBD19C: unlike the mark, an empty prefix also selects NPC.
    // Require a strictly longer string and preserve nonmatching names.
    public static ClipTrigger Resolve(float time, string text, string? prefix, Func<string, int> lookup)
    {
        if (string.IsNullOrEmpty(prefix)) prefix = "NPC";
        if (text.Length > prefix.Length && text.StartsWith(prefix, StringComparison.Ordinal))
            text = text[prefix.Length..];
        return ClipTriggers.ResolveAnnotation(time, text, lookup);
    }

    public (ClipTrigger Trigger, float SyncTime)[] Triggers(hkbClipGenerator child)
    {
        if (Source == null) throw new InvalidOperationException("Detached synchronized slot.");
        return ClipTriggers.Merge(child, Source.m_animation!.m_duration, Annotations);
    }
}
