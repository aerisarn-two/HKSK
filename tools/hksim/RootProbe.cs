using HKSK.Havok;
using HKSK.Model;
using HKSK.Simulation;
using HKX2;

/// <summary>Exercise the character's actual root. A managed smoke test,
/// independent of both packfile inventory and native equivalence checks.</summary>
internal static class RootProbe
{
    private const int Frames = 30;
    private const float Delta = 1f/30;
    private const uint Seed = 0;
    private static readonly float[] FootCloneScratch = [0,0,0,0];
    private enum Stage { Load, Activate, Step, Complete }
    private sealed record Root(string? File, string? Machine, int References, int Wildcards);
    private sealed record Attempt(Stage Stage, int Frames, int Clips, string? Initial,
        string? Error = null, string? Reason = null);

    public static object Run(string meshes)
    {
        var cache = SkyrimCache.Load(meshes);
        var speeds = Path.Combine(meshes,SkyrimCache.SpeedDataFileName);
        if (cache.SpeedData == null) throw new FileNotFoundException("Missing speed cache.",speeds);
        var projects = cache.AnimationData.Projects.Where(p => p.Block.HasAnimationCache).Select(p =>
        {
            var direct = Probe(p.Stem,false,out var root);
            var wrapper = Probe(p.Stem,true,out var second);
            if (root != second) throw new InvalidDataException($"Root changed between probes for {p.Stem}.");
            return new { project = p.Stem, root, direct, wrapper };
        }).ToArray();
        if (projects.Length == 0) throw new InvalidDataException("No actor projects in AnimationData.");
        return new
        {
            scope = "Managed actor root startup; saved defaults, no external events or scene services",
            nativeComparison = false, fullGraph = false, frames = Frames, delta = Delta, randomState = Seed,
            footCloneScratch = FootCloneScratch,
            actors = projects.Length, direct = projects.Count(p => p.direct.Stage == Stage.Complete),
            wrapper = projects.Count(p => p.wrapper.Stage == Stage.Complete), projects
        };

        Attempt Probe(string name, bool wrapper, out Root? root)
        {
            root = null;
            var stage = Stage.Load;
            int frames = 0;
            string? initial = null;
            Dictionary<string,MotionClip> clips = [];
            try
            {
                // Reload for each route: no shared mutable graph or clock state.
                var actor = cache.OpenActor(name) ?? throw new InvalidDataException("Missing actor.");
                var project = new SkyrimProject(actor);
                var machine = actor.Graph.Root as hkbStateMachine;
                root = new(actor.Graph.RootFile?.Name,machine?.m_name,
                    machine == null ? 0 : HavokVisitor.Visit(machine).Count(s => s.Node is hkbBehaviorReferenceGenerator),
                    machine?.m_wildcardTransitions?.m_transitions.Count ?? 0);
                stage = Stage.Activate;
                var (player,_) = project.Machine(null,[],clips,Seed,speeds,
                    activation: wrapper ? GraphActivation.Skyrim : GraphActivation.Havok, footCloneScratch: FootCloneScratch);
                initial = player.InitialGenerator;
                stage = Stage.Step;
                for (; frames < Frames; frames++)
                {
                    var frame = wrapper ? player.StepWrapper(Delta) : player.Step(Delta,[]);
                    if (frame.Pose.Model.Length != project.Rig.Count || frame.Pose.Model.Any(m =>
                        !float.IsFinite(m.Translation.LengthSquared()) || !float.IsFinite(m.GetDeterminant())))
                        throw new InvalidDataException("Incomplete or nonfinite model pose.");
                }
                return new(Stage.Complete,frames,clips.Count,initial);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException
                or ArgumentException or InvalidDataException)
            {
                return new(stage,frames,clips.Count,initial,ex.GetType().Name,ex.Message);
            }
        }
    }
}
