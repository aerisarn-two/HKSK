using HKSK.Cache;
using HKSK.Havok;
using HKSK.Model;
using HKSK.Simulation;
using HKX2;

/// <summary>One attempt per on-disk object project, including projects
/// absent from AnimationData and distinct files sharing the same stem.</summary>
internal static class ObjectProbe
{
    private const int Frames = 30;
    private enum Stage { Load, Activate, Step, Validate, Complete }
    private sealed record Attempt(string Path, bool Listed)
    {
        public Stage Stage { get; set; }
        public string? Behavior { get; set; }
        public int Bones { get; set; }
        public int Clips { get; set; }
        public int Opens { get; set; }
        public int Samples { get; set; }
        public int Clocks { get; set; }
        public int Frames { get; set; }
        public string? Error { get; set; }
    }

    internal static object Run(string meshes)
    {
        meshes = Path.GetFullPath(meshes);
        var data = AnimationDataFile.Load(Path.Combine(meshes, SkyrimCache.AnimationDataFileName));
        var actors = data.Projects.Where(p => p.Block.HasAnimationCache).Select(p => p.Stem)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var listed = data.Projects.Where(p => !p.Block.HasAnimationCache).Select(p => p.Stem)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<Attempt> projects = [];
        foreach (var path in Directory.EnumerateFiles(meshes, "*", SearchOption.AllDirectories)
                     .Where(p => p.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase) ||
                                 p.EndsWith(".hkt", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            string stem = Path.GetFileNameWithoutExtension(path);
            if (actors.Contains(stem) || File.ReadAllBytes(path).AsSpan().IndexOf("hkbProjectData"u8) < 0) continue;
            var result = new Attempt(Path.GetRelativePath(meshes, path), listed.Contains(stem));
            Dictionary<string, MotionClip> clips = [];
            try
            {
                var file = HavokFile.Load(path);
                if (file.First<hkbProjectData>() is not { } settings) continue;
                var project = new SkyrimProject(new ProjectFile(file, settings));
                result.Behavior = Path.GetRelativePath(meshes, project.Editor.File.Path);
                result.Bones = project.Rig.Count;
                result.Stage = Stage.Activate;
                SequenceService service = new((_, _) =>
                {
                    result.Opens++;
                    return new(0, 1, 1, false, [], (_, _) => result.Samples++);
                });
                var (player, _) = project.Machine(null, [], clips, RootProbe.Seed,
                    activation: GraphActivation.Skyrim, sequences: service);
                for (; result.Frames < Frames; result.Frames++)
                {
                    result.Stage = Stage.Step;
                    var frame = player.StepWrapper(RootProbe.Delta);
                    result.Stage = Stage.Validate;
                    RootProbe.Validate(frame.Pose, result.Bones);
                    result.Clocks += frame.Pose.Clocks.Length;
                }
                result.Stage = Stage.Complete;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException
                or ArgumentException or InvalidDataException)
            {
                result.Error = ex.Message;
            }
            result.Clips = clips.Count;
            projects.Add(result);
        }
        if (projects.Count == 0) throw new InvalidDataException("No object projects found.");
        return new { scope = "Object graph startup; saved defaults, one-second nonlooping controllers without text keys",
            nativeComparison = false, fullGraph = false, frames = Frames, delta = RootProbe.Delta, randomState = RootProbe.Seed,
            objects = projects.Count, complete = projects.Count(p => p.Stage == Stage.Complete), projects };
    }
}
