using HKSK.Havok;
using HKFBX.Model;
using HKSK.Model;
using HKSK.Simulation;
using HKX2;

internal static class SynchronizedProbe
{
    internal static int[] Raw(BoneTransform t) => ParticleProbe.Words(t.Translation.X, t.Translation.Y, t.Translation.Z,
        t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W, t.Scale.X, t.Scale.Y, t.Scale.Z);

    internal static IEnumerable<object> Bindings(string meshes)
    {
        foreach (string? prefix in new string?[] { null, "2_", "B", "missing", "" })
        foreach (int original in new[] { 0, 3, 12 })
        {
            string[] bones = ["A", "B", "B", "c"], tracks = ["B", "2_", "2_A", "NPC", "BA", "A", "A", "C", "2_c"];
            var binding = new SynchronizedBinding(bones, tracks, tracks.Length, original, prefix);
            yield return new { bones, tracks, prefix, original, transforms = tracks.Length, binding.MarkTrack, binding.TrackToBone };
        }
        var cache = SkyrimCache.Load(meshes);
        foreach (var entry in cache.AnimationData.Projects.Where(p => p.Block.HasAnimationCache))
        {
            var actor = cache.OpenActor(entry.Stem)!;
            var nodes = actor.Graph.Files.SelectMany(f => f.File.All<BSSynchronizedClipGenerator>()).ToArray();
            if (nodes.Length == 0) continue;
            var rig = new SkyrimProject(actor).Rig;
            var bones = rig.Bones.Select(b => b.Name).ToArray();
            foreach (var group in nodes.GroupBy(n => (n.m_SyncAnimPrefix, ((hkbClipGenerator)n.m_pClipGenerator!).m_animationName)))
            {
                var (prefix, name) = group.Key;
                string? path = HavokPath.Resolve(actor.Folder!, name);
                if (path == null)
                {
                    yield return new { project = actor.Name, name, missing = true, nodes = group.Count() };
                    continue;
                }
                var saved = HavokFile.Load(path).All<hkaAnimationBinding>().Single();
                var animation = (hkaSplineCompressedAnimation)saved.m_animation!;
                int transforms = animation.m_numberOfTransformTracks, original = saved.m_transformTrackToBoneIndices.Count;
                var tracks = animation.m_annotationTracks.Select(t => t.m_trackName).ToArray();
                var binding = new SynchronizedBinding(bones, tracks, transforms, original, prefix);
                var clip = MotionClip.FromSpline(name, rig, saved, synchronized: binding);
                var mark = Raw(binding.StartMark(clip.Spline!));
                List<object> frames = [];
                foreach (float time in new[] { 0, animation.m_duration * .41f, animation.m_duration })
                {
                    GeneratorPose output;
                    try { output = clip.Generate(time, BoneTransform.Identity, BoneTransform.Identity); }
                    catch (InvalidDataException ex) when (ex.Message.StartsWith("Invalid spline transform", StringComparison.Ordinal))
                    {
                        frames.Add(new { time, rejected = ex.Message });
                        continue;
                    }
                    frames.Add(new { time, output = output.Local.Select(Raw),
                        valid = Enumerable.Range(0, rig.Count).Where(output.Has), dense = output.Valid == null });
                }
                yield return new { project = actor.Name, name, nodes = group.Count(), bones, tracks, prefix, original,
                    transforms, binding.MarkTrack, binding.TrackToBone, mark, asset = Path.GetRelativePath(meshes, path), frames };
            }
        }
    }

    internal static IEnumerable<object> Events(string meshes)
    {
        string[] names = ["NPCStart", "NPC", "PairEnd", "Start", "NPCPairEnd", "npcStart", "pairEnd",
            "NPCmissing", "Start", "NPCNPCStart", "ActorStart", "A", "Actor", "ActorA", "PairEnd"];
        foreach (string? prefix in new string?[] { null, "", "NPC", "Actor", "npc", "Pair" })
            yield return Sample(null, names, prefix, 1);
        foreach (var path in Directory.EnumerateFiles(meshes, "*.hkx", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (File.ReadAllBytes(path).AsSpan().IndexOf("BSSynchronizedClipGenerator"u8) < 0) continue;
            var file = HavokFile.Load(path);
            var graph = file.First<hkbBehaviorGraph>() ?? throw new InvalidDataException(path);
            foreach (var group in file.All<BSSynchronizedClipGenerator>().GroupBy(g => g.m_SyncAnimPrefix))
                yield return Sample(Path.GetRelativePath(meshes, path), graph.m_data!.m_stringData!.m_eventNames.ToArray(),
                    group.Key, group.Count());
        }
    }

    private static object Sample(string? path, IReadOnlyList<string> names, string? prefix, int nodes)
    {
        var map = new SynchronizedEvents(names, prefix);
        int[] ids = Enumerable.Range(0, names.Count).ToArray();
        List<object> cases = [];
        foreach (int previous in new[] { 0, 3, names.Count })
        foreach (bool mapped in new[] { false, true })
        {
            var queue = new Queue<GraphEvent>(ids.Select(i => new GraphEvent(i, i.ToString())));
            map.Filter(queue, previous, mapped);
            cases.Add(new { previous, mapped, output = queue.Select(e => new[] { e.EventId, int.Parse(e.Payload!) }) });
        }
        return new { path, nodes, names, prefix, targets = ids.Select(map.Target), cases };
    }
}
