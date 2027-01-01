using HKSK.Model;
using HKSK.Simulation;
using HKX2;

/// <summary>Independent runs of the character-selected root with immediate Skyrim notifications.</summary>
internal static class EventProbe
{
    public sealed record Plan(Schedule[] Schedules, string[]? Projects = null, bool Ground = true);
    public sealed record Schedule(string Name, int Frames, Dictionary<int,string[]> Events);
    private enum Stage { Load, Activate, Resolve, Notify, Step, Validate, Complete }
    private sealed record Visit(string Machine, int LocalId, int? Target, string? Effect);
    private sealed record Delivery(int Frame, string Name, int Id, Visit[] Visits, GlobalDispatch? Global)
    {
        public bool Transition => Global != null || Visits.Any(v => v.Target.HasValue);
    }
    private sealed record State(string Machine, int Id, string Name, string Active, string Pending);
    private sealed record Snapshot(int Frame, List<State> States, ClockSample[] Clocks);
    private sealed class Result(string project, string schedule, bool ground)
    {
        public string Project => project;
        public string Schedule => schedule;
        public Stage Stage { get; set; }
        public int Frames { get; set; }
        public string? Event { get; set; }
        public string? Error { get; set; }
        public string? Reason { get; set; }
        public int Clips { get; set; }
        public int ClockSamples { get; set; }
        public int PumpDeliveries { get; set; }
        public List<Delivery> Notifications { get; } = [];
        public List<Snapshot> Changes { get; } = [];
        public Snapshot? Last { get; set; }
        public RootProbe.Queries? Scene { get; } = ground ? new() : null;
    }

    public static object Run(string meshes, Plan plan)
    {
        if (plan.Schedules is not { Length: > 0 } || plan.Schedules.Any(s => s == null ||
            string.IsNullOrWhiteSpace(s.Name) || s.Frames <= 0 || s.Events is not { Count: > 0 } ||
            s.Events.Any(e => e.Key < 0 || e.Key >= s.Frames || e.Value is not { Length: > 0 } ||
                e.Value.Any(string.IsNullOrWhiteSpace))) ||
            plan.Schedules.Select(s => s.Name).Distinct().Count() != plan.Schedules.Length)
            throw new InvalidDataException("Expected unique schedules with nonempty, in-range notifications.");
        var cache = SkyrimCache.Load(meshes);
        var speeds = Path.Combine(meshes,SkyrimCache.SpeedDataFileName);
        if (cache.SpeedData == null) throw new FileNotFoundException("Missing speed cache.",speeds);
        var projects = cache.AnimationData.Projects.Where(p => p.Block.HasAnimationCache).Select(p => p.Stem).ToArray();
        if (plan.Projects is { } selected)
        {
            if (selected.Length == 0 || selected.Distinct().Count() != selected.Length || selected.Except(projects).Any())
                throw new InvalidDataException("Expected unique AnimationData project names.");
            projects = selected;
        }
        if (projects.Length == 0) throw new InvalidDataException("No actor projects in AnimationData.");
        var runs = projects.SelectMany(p => plan.Schedules.Select(s => Probe(p,s))).ToArray();
        return new
        {
            scope = "Managed Skyrim wrapper; saved defaults, immediate named events before zero-based updates",
            nativeComparison = false, fullGraph = false, delta = RootProbe.Delta, randomState = RootProbe.Seed,
            footCloneScratch = RootProbe.FootCloneScratch, plan, actors = projects.Length,
            completed = runs.Count(r => r.Stage == Stage.Complete),
            missing = runs.Count(r => r.Stage == Stage.Resolve),
            transitioned = runs.Count(r => r.Notifications.Any(d => d.Transition)), runs
        };

        Result Probe(string name, Schedule schedule)
        {
            var result = new Result(name,schedule.Name,plan.Ground);
            Dictionary<string,MotionClip> clips = [];
            try
            {
                var actor = cache.OpenActor(name) ?? throw new InvalidDataException("Missing actor.");
                var project = new SkyrimProject(actor);
                var root = actor.Graph.Root as hkbStateMachine ?? throw new NotSupportedException("Expected a root machine.");
                result.Stage = Stage.Activate;
                var (player,_) = project.Machine(null,[],clips,RootProbe.Seed,speeds,activation: GraphActivation.Skyrim,
                    footCloneScratch: RootProbe.FootCloneScratch,castFootRay: result.Scene?.FootQuery(),
                    limbScene: result.Scene == null ? null : result.Scene.Batch);
                for (int i = 0; i < schedule.Frames; i++)
                {
                    if (schedule.Events.TryGetValue(i,out var events))
                        foreach (var e in events)
                        {
                            result.Event = e;
                            result.Stage = Stage.Resolve;
                            int id = project.EventId(e);
                            result.Stage = Stage.Notify;
                            var d = player.Notify(id);
                            List<Visit> visits = [];
                            void VisitChildren(ChildDispatch? child)
                            {
                                while (child is { } c)
                                {
                                    VisitChildren(c.Child);
                                    visits.Add(new(c.Machine,c.LocalEventId,c.TargetState,c.Effect));
                                    child = c.Sibling;
                                }
                            }
                            VisitChildren(d.Child);
                            if (!d.SkippedRoot) visits.Add(new(root.m_name,d.EventId,d.TargetState,d.Effect));
                            result.Notifications.Add(new(i,e,id,visits.ToArray(),d.Global));
                            result.Event = null;
                        }
                    result.Stage = Stage.Step;
                    var frame = player.StepWrapper(RootProbe.Delta);
                    result.PumpDeliveries += frame.After.Length;
                    if (result.Scene != null) result.Scene.LimbWrites += frame.Limbs.Count(l => l.WrotePose);
                    result.Stage = Stage.Validate;
                    RootProbe.Validate(frame.Pose,project.Rig.Count);
                    var runtime = player.Runtime;
                    List<State> states = [new(root.m_name,runtime.Current.m_stateId,runtime.Current.m_name,
                        string.Join(',',runtime.ActiveTargets),string.Join(',',runtime.PendingTargets))];
                    void Collect(NestedState? node)
                    {
                        while (node != null)
                        {
                            states.Add(new(node.Machine,node.Id,node.State,string.Join(',',node.Active),string.Join(',',node.Pending)));
                            Collect(node.Child);
                            node = node.Sibling;
                        }
                    }
                    Collect(player.Nested);
                    var snapshot = new Snapshot(i,states,frame.Pose.Clocks);
                    if (result.Last == null || !states.SequenceEqual(result.Last.States)) result.Changes.Add(snapshot);
                    result.Last = snapshot;
                    result.ClockSamples += frame.Pose.Clocks.Length;
                    result.Frames++;
                }
                result.Stage = Stage.Complete;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException
                or ArgumentException or InvalidDataException)
            {
                result.Error = ex.GetType().Name;
                result.Reason = ex.Message;
            }
            result.Clips = clips.Count;
            return result;
        }
    }
}
