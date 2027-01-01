using HKSK.Havok;
using HKSK.Model;
using HKSK.Simulation;
using HKX2;

/// <summary>Exercise the character's actual root. A managed smoke test,
/// independent of both packfile inventory and native equivalence checks.</summary>
internal static class RootProbe
{
    private const int Frames = 30;
    internal const float Delta = 1f/30;
    internal const uint Seed = 0;
    internal static readonly float[] FootCloneScratch = [0,0,0,0];
    private enum Stage { Load, Activate, Step, Complete }
    private sealed record Root(string? File, string? Machine, int References, int Wildcards);
    private sealed record Attempt(Stage Stage, int Frames, int Clips, string? Initial,
        string? Error = null, string? Reason = null, Queries? Scene = null);

    internal sealed class Queries
    {
        private const uint Actor = (1u << 16) | (uint)CollisionLayer.Biped;
        private const uint Ground = (2u << 16) | (uint)CollisionLayer.Static;
        private readonly SkyrimCollisionFilter filter = new();
        private readonly ProxyTriangle surface = new(new(-128,-128,0), new(128,-128,0), new(0,128,0));
        public int FootRays { get; private set; }
        public int FootHits { get; private set; }
        public int LimbBatches { get; private set; }
        public int LimbRays { get; private set; }
        public int LimbHits { get; private set; }
        public int LimbWrites { get; set; }

        private FootRayHit? Cast(FootRay ray) => filter.Allows(ray.Filter!.Value, Ground)
            ? ProxyRay.Triangle(ray, surface) : null;

        public Func<FootRay, FootRayHit?> FootQuery()
        {
            var scene = new FootRayScene(0, Actor, null, Cast) { CollisionFilter = filter };
            var caster = new SkyrimFootCaster(() => scene);
            return ray =>
            {
                FootRays++;
                var hit = caster.Cast(ray);
                if (hit != null) FootHits++;
                return hit;
            };
        }

        public LimbBatch Batch(SweepBounds bounds)
        {
            LimbBatches++;
            bool overlaps = bounds.Min.Z <= 0 && bounds.Max.Z >= 0;
            return new(Actor, filter, ray =>
            {
                LimbRays++;
                var hit = overlaps ? Cast(ray) : null;
                if (hit != null) LimbHits++;
                return hit;
            });
        }
    }

    internal static void Validate(PoseFrame pose, int bones)
    {
        if (pose.Model.Length != bones || pose.Model.Any(m =>
            !float.IsFinite(m.Translation.LengthSquared()) || !float.IsFinite(m.GetDeterminant())))
            throw new InvalidDataException("Incomplete or nonfinite model pose.");
        if (pose.Clocks.Any(c => !double.IsFinite(c.Local) || !double.IsFinite(c.Weight) || !double.IsFinite(c.Rate)))
            throw new InvalidDataException("Nonfinite clip clock.");
    }

    public static object Run(string meshes, bool ground = false)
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
            scope = ground ? "Managed actor root startup; saved defaults, no external events, static ground triangle at Z=0" :
                "Managed actor root startup; saved defaults, no external events or scene services",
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
            var queries = ground ? new Queries() : null;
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
                    activation: wrapper ? GraphActivation.Skyrim : GraphActivation.Havok, footCloneScratch: FootCloneScratch,
                    castFootRay: queries?.FootQuery(), limbScene: queries == null ? null : queries.Batch);
                initial = player.InitialGenerator;
                stage = Stage.Step;
                for (; frames < Frames; frames++)
                {
                    var frame = wrapper ? player.StepWrapper(Delta) : player.Step(Delta,[]);
                    if (queries != null) queries.LimbWrites += frame.Limbs.Count(l => l.WrotePose);
                    Validate(frame.Pose,project.Rig.Count);
                }
                return new(Stage.Complete,frames,clips.Count,initial,Scene: queries);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException
                or ArgumentException or InvalidDataException)
            {
                return new(stage,frames,clips.Count,initial,ex.GetType().Name,ex.Message,queries);
            }
        }
    }
}
