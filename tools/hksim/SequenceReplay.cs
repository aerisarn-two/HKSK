using System.Text.Json.Serialization;
using HKFBX.Model;
using HKSK.Behavior;
using HKSK.Engine;
using HKSK.Havok;
using HKSK.Simulation;
using HKX2;

/// <summary>Object behaviors without an actor AnimationData block.</summary>
internal static class SequenceReplay
{
    public sealed record Controller(float End, float Start = 0, float Frequency = 1, bool Loop = false, SequenceTextKey[]? Keys = null)
    {
        internal SequenceController Create(string name, SequenceFloatBlock[]? blocks = null, SequenceBoolBlock[]? bools = null,
            SequencePointBlock[]? points = null, SequenceTransformBlock[]? transforms = null) =>
            new(name, Start, End, Frequency, Loop, Keys ?? [])
            { FloatBlocks = blocks ?? [], BoolBlocks = bools ?? [], PointBlocks = points ?? [], TransformBlocks = transforms ?? [] };
    }
    public sealed record ParticleContext(SequenceParticleView View, uint? Limit = null, uint External = 0,
        Dictionary<int, SequenceParticleView>? Overrides = null);
    public sealed record Plan(int Frames, Dictionary<string, Controller>? Controllers = null, int Hz = 30,
        Dictionary<string, double>? Variables = null, Dictionary<int, Dictionary<string, double>>? VariableFrames = null,
        Dictionary<int, string[]>? Events = null, uint RandomState = 0, TransitionEvents? DefaultEvents = null,
        RangeInputs? RangeCloneScratch = null, bool SampleFloats = false, bool BlendFloats = false, bool BlendBools = false,
        bool WriteBools = false, bool BlendPoints = false, bool WriteShaders = false,
        Dictionary<int, SequenceUvBank>? UvBanks = null, bool SceneVisits = false, float[]? SceneTimes = null,
        bool WriteTransforms = false, uint[]? WorldCounters = null, bool WriteBounds = false, bool WriteScalars = false,
        SequenceParticleFrame[]? ParticleFrames = null, int[]? VolumeDraws = null, bool ParticleUpdates = false,
        bool ParticleLife = false, uint? SceneSeed = null, float[][]? ParentWorlds = null, SequenceWind[]? Wind = null,
        ParticleContext[]? ParticleContexts = null, bool ParticleLighting = false);
    private enum Operation { Open, Missing, Sample, Stop }
    private sealed record FloatSample(int Block, int Controller, string Target, int Index, float? Value);
    private sealed record Call(Operation Operation, string Sequence, float? Time = null, float? Weight = null,
        SequenceClock? Clock = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FloatSample[]? Floats = null);

    internal sealed class Summary
    {
        public int Frames { get; set; }
        public List<string> Opens { get; } = [];
        public List<string> Missing { get; } = [];
        public int Samples { get; set; }
        public int Exports { get; set; }
        public int Clocks { get; set; }
    }

    public static object Run(string path, Plan plan, NifScene? sceneSource = null, Summary? summary = null)
    {
        if (plan.Controllers == null && sceneSource == null || plan.Frames < 1 || plan.Hz is < 1 or > 1000 ||
            plan.Events?.Any(p => (uint)p.Key >= plan.Frames || p.Value == null) == true ||
            plan.VariableFrames?.Any(p => (uint)p.Key >= plan.Frames || p.Value == null) == true ||
            plan.UvBanks?.Any(p => !plan.WriteShaders || (uint)p.Key >= plan.Frames || !Enum.IsDefined(p.Value)) == true)
            throw new InvalidDataException("Supply controllers, positive frames, valid hz and in-range inputs.");
        var file = HavokFile.Load(Path.GetFullPath(path));
        var project = file.First<hkbProjectData>() is { } data ? new SkyrimProject(new ProjectFile(file, data)) : null;
        var editor = project?.Editor ?? new GraphEditor(file);
        if (editor.Graph.m_rootGenerator is not hkbStateMachine root)
            throw new NotSupportedException("Expected a state machine root.");
        List<Call> calls = [];
        bool blendBools = plan.BlendBools || plan.WriteBools || plan.ParticleFrames != null;
        bool blendFloats = plan.BlendFloats || plan.WriteShaders || plan.WriteScalars;
        bool blendPoints = plan.BlendPoints || plan.WriteShaders;
        if ((plan.SampleFloats || blendFloats || blendBools || blendPoints) && sceneSource == null)
            throw new InvalidDataException("Controller interpolation requires a NIF.");
        if (plan.WriteTransforms && (!plan.SceneVisits || sceneSource?.TransformModel == null))
            throw new InvalidDataException("Transform writes require a NIF and sceneVisits.");
        if (plan.WorldCounters is { } counters && (!plan.WriteTransforms || counters.Length != plan.Frames))
            throw new InvalidDataException("Supply writeTransforms and one world counter per frame.");
        if (plan.ParentWorlds is { } parents && (plan.WorldCounters == null || parents.Length != plan.Frames))
            throw new InvalidDataException("Supply worldCounters and one external parent transform per frame.");
        var parentWorlds = plan.ParentWorlds?.Select(NifWorld.Parent).ToArray();
        if (plan.WriteBounds && plan.WorldCounters == null)
            throw new InvalidDataException("Scene bounds require worldCounters.");
        if (plan.VolumeDraws != null && (plan.ParticleFrames == null || plan.WorldCounters == null))
            throw new InvalidDataException("Volume births require particleFrames and worldCounters.");
        if (plan.ParticleUpdates && (plan.ParticleFrames == null || !plan.WriteTransforms))
            throw new InvalidDataException("Particle updates require particleFrames and writeTransforms.");
        if (plan.ParticleLife && (!plan.ParticleUpdates || !plan.WriteBounds || plan.VolumeDraws == null))
            throw new InvalidDataException("Particle simulation requires particleUpdates, writeBounds and volumeDraws.");
        if (plan.ParticleLighting && !plan.ParticleLife)
            throw new InvalidDataException("Particle lighting requires particleLife.");
        if (plan.ParticleContexts is { } contexts && (!plan.ParticleLife || contexts.Length != plan.Frames ||
            contexts.Any(c => c == null || !float.IsFinite(c.View.Distance) ||
                c.Overrides?.Values.Any(v => !float.IsFinite(v.Distance)) == true)))
            throw new InvalidDataException("Supply particleLife and one finite particle view per frame.");
        if (plan.Wind is { } wind && (!plan.ParticleLife || wind.Length != plan.Frames ||
            wind.Any(w => !float.IsFinite(w.Speed) || !float.IsFinite(w.Angle))))
            throw new InvalidDataException("Supply particleLife and finite wind speed and angle per frame.");
        if (plan.WriteScalars && !plan.SceneVisits)
            throw new InvalidDataException("Scalar target writes require sceneVisits.");
        if (plan.ParticleFrames is { } systems && (!plan.WriteScalars || plan.SceneTimes == null ||
            systems.Length != plan.Frames || systems.Any(s => !float.IsFinite(s.Time) ||
                !float.IsFinite(s.Scale) || !float.IsFinite(s.PreviousScale) || s.Scale <= 0 || s.PreviousScale < 0)))
            throw new InvalidDataException("Supply writeScalars, sceneTimes and one valid particle frame per visit.");
        if (plan.SceneVisits && (sceneSource?.Hierarchy == null ||
            !(plan.WriteBools || plan.WriteShaders || plan.WriteTransforms || plan.WriteScalars)))
            throw new InvalidDataException("Scene visits require a NIF with a manager and enabled target writes.");
        if (plan.SceneTimes is { } times && (!plan.SceneVisits || times.Length != plan.Frames || times.Any(t => !float.IsFinite(t))))
            throw new InvalidDataException("Supply one finite manager timestamp per scene visit.");
        Dictionary<SequenceController, NifFloat[]> blocks = [];
        Dictionary<int, SequenceFloat> curves = [];
        // Raw diagnostics sample every input, including dormant weights.
        // Keep their cursors separate from the actual blend evaluation.
        Dictionary<int, SequenceFloat> sources = [];
        Dictionary<int, SequenceFloatBlend> blends = [];
        Dictionary<int, SequenceBool> boolSources = [];
        Dictionary<int, SequenceBoolBlend> boolBlends = [];
        Dictionary<int, SequencePoint> pointSources = [];
        Dictionary<int, SequencePointBlend> pointBlends = [];
        SequencePointBlock LinkPoint(NifPoint block)
        {
            if (block.Blend is not int id)
                throw new NotSupportedException($"Expected a manager-controlled point blend for block {block.Block}.");
            if (!pointBlends.TryGetValue(id, out var blend)) pointBlends.Add(id, blend = new());
            if (!pointSources.TryGetValue(block.Block, out var curve)) pointSources.Add(block.Block, curve = block.Create());
            return new(blend, curve, block.Priority);
        }
        SequenceBoolBlock LinkBool(NifBool block)
        {
            if (block.Blend is not int id)
                throw new NotSupportedException($"Expected a manager-controlled boolean blend for block {block.Block}.");
            if (!boolBlends.TryGetValue(id, out var blend)) boolBlends.Add(id, blend = new());
            if (!boolSources.TryGetValue(block.Block, out var curve)) boolSources.Add(block.Block, curve = block.Create());
            return new(blend, curve, block.Priority);
        }
        SequenceFloatBlock Link(NifFloat block)
        {
            if (block.Blend is not int id)
                throw new NotSupportedException($"Expected a manager-controlled float blend for block {block.Block}.");
            if (!blends.TryGetValue(id, out var blend)) blends.Add(id, blend = new());
            if (!sources.TryGetValue(block.Block, out var curve)) sources.Add(block.Block, curve = block.Create());
            return new(blend, curve, block.Priority);
        }
        var transforms = plan.WriteTransforms ? sceneSource!.CreateTransforms() : null;
        var world = plan.WorldCounters == null ? null :
            new NifWorld(sceneSource!.TransformModel!, sceneSource.Hierarchy!, transforms);
        List<object> worldTrace = [];
        var bounds = plan.WriteBounds ? new NifBounds(sceneSource!.TransformModel!, sceneSource.Hierarchy!, world!) : null;
        List<object> boundTrace = [];
        SequenceController Create(NifScene.Entry entry)
        {
            var c = entry.Data.Create(entry.Name, blendFloats ? entry.Floats.Select(Link).ToArray() : null,
                blendBools ? entry.Bools.Select(LinkBool).ToArray() : null,
                blendPoints ? entry.Points.Select(LinkPoint).ToArray() : null, transforms?.Blocks(entry.Block));
            if (plan.SampleFloats)
            {
                blocks.Add(c, entry.Floats);
                foreach (var block in entry.Floats)
                    if (!curves.ContainsKey(block.Block)) curves.Add(block.Block, block.Create());
            }
            return c;
        }
        var controllers = sceneSource != null ? sceneSource.Controllers.Select(Create) :
            plan.Controllers!.Select(pair => pair.Value?.Create(pair.Key)
                ?? throw new InvalidDataException($"Missing controller data for {pair.Key}."));
        var scene = new SequenceScene(controllers, editor.Strings.m_eventNames);
        SequenceBinding? Open(string name, float delta)
        {
            if (scene.Open(name, delta) is not { } binding)
            {
                summary?.Missing.Add(name);
                calls.Add(new(Operation.Missing, name, delta));
                return null;
            }
            calls.Add(new(Operation.Open, name, delta));
            summary?.Opens.Add(name);
            var controller = scene.Find(name)!;
            return binding with
            {
                Sample = (time, weight) =>
                {
                    binding.Sample!(time, weight);
                    var samples = controller.Active && blocks.TryGetValue(controller, out var inputs) ?
                        inputs.Select(block =>
                        {
                            var curve = curves[block.Block];
                            var value = curve.Sample(controller.Clock.Local);
                            return new FloatSample(block.Block, block.Controller, block.Target, curve.Index, value);
                        }).ToArray() : null;
                    calls.Add(new(Operation.Sample, name, time, weight, controller.Clock, samples));
                },
                Stop = () => { binding.Stop!(); calls.Add(new(Operation.Stop, name)); }
            };
        }
        var rig = project?.Rig ?? new Skeleton { Name = "object", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MachinePlayer player;
        Variables words;
        if (project != null)
            (player, words) = project.Machine(null, plan.Variables ?? [], [], plan.RandomState,
                activation: GraphActivation.Skyrim, sequences: new(Open), defaultEvents: plan.DefaultEvents,
                rangeCloneScratch: plan.RangeCloneScratch);
        else
        {
            words = Variables.Of(editor.Graph);
            words.Space.RandomState = plan.RandomState;
            foreach (var (name, value) in plan.Variables ?? []) SkyrimProject.SetInput(words, name, value);
            player = new MachinePlayer(root, words,
                clip => throw new NotSupportedException($"Supply the object project to bind {clip.m_name}."),
                editor.EventIndex, plan.DefaultEvents ?? TransitionEvents.Default, activation: GraphActivation.Skyrim,
                characterRig: rig, sequences: new(Open),
                rangeCloneScratch: plan.RangeCloneScratch is { } scratch ? _ => scratch : null);
        }
        var initial = player.Sequences.ToArray();
        List<object> trace = [];
        List<object>? blendTrace = blendFloats || blendBools || blendPoints || plan.WriteTransforms ? [] : null;
        List<object> transformTrace = [];
        var targets = plan.WriteBools ? new NifBoolWrites(sceneSource!.BoolTargets) : null;
        var shaders = plan.WriteShaders ? new NifShaderWrites(sceneSource!.ShaderTargets) : null;
        var scalars = plan.WriteScalars ? new NifScalarWrites(sceneSource!.ScalarTargets) : null;
        List<object> scalarTrace = [];
        var draws = plan.VolumeDraws == null ? null : new NifParticleDraws(plan.VolumeDraws);
        var life = plan.ParticleLife ? new NifParticleLife(sceneSource!.Hierarchy!, bounds!, world!, draws!, targets,
            plan.SceneSeed is uint seed ? new SceneRandom(seed) : null, plan.Wind, plan.ParticleLighting) : null;
        var volumes = draws == null ? null : new NifVolumes(sceneSource!, world!, draws, life);
        var updates = plan.ParticleUpdates ? new NifParticleUpdates(sceneSource!, life) : null;
        List<object> updateTrace = [];
        var emitters = plan.ParticleFrames == null ? null : new NifEmitterVisits(sceneSource!.Emitters, sources, boolSources, volumes, updates);
        List<object> emitterTrace = [];
        var bank = SequenceUvBank.Second;
        List<object> targetTrace = [];
        List<object> shaderTrace = [];
        var hierarchy = sceneSource?.Hierarchy?.Create();
        List<object> sceneTrace = [];
        List<object> managerTrace = [];
        for (int i = 0; i < plan.Frames; i++)
        {
            calls.Clear();
            List<DispatchResult> notifications = [];
            if (plan.VariableFrames?.TryGetValue(i, out var inputs) == true)
                foreach (var (name, value) in inputs) SkyrimProject.SetInput(words, name, value);
            if (plan.Events?.TryGetValue(i, out var external) == true)
                foreach (var name in external)
                {
                    int id = editor.EventIndex(name);
                    if (id < 0) throw new InvalidDataException($"Unknown graph event {name}.");
                    notifications.Add(player.Notify(id));
                }
            var frame = player.StepWrapper(1f / plan.Hz);
            RootProbe.Validate(frame.Pose, rig.Count);
            if (blendTrace != null)
            {
                if (plan.SceneTimes is { } context)
                {
                    // This schedule requires the manager to be the first
                    // root controller, before any target reads its blend.
                    var flags = sceneSource!.ManagerFlags;
                    SequenceManagerVisit[] visits = (flags & NifControllerFlags.Active) != 0
                        ? scene.UpdateManager(context[i]) : [];
                    managerTrace.Add(new { frame = i, time = context[i], flags = (ushort)flags, visits });
                }
                List<object> values = [];
                Dictionary<int, float?> numbers = [];
                foreach (var (block, blend) in blends)
                {
                    if (blend.Count == 0) continue;
                    // Emitter visits inspect the winning slot directly. A
                    // diagnostic weighted sample would change its cursor.
                    if (emitters?.Select(block, blend, values) == true) continue;
                    var value = blend.Sample();
                    numbers.Add(block, value);
                    values.Add(new { block, inputs = blend.Count, value });
                }
                Dictionary<int, bool?> results = [];
                foreach (var (block, blend) in boolBlends)
                {
                    if (blend.Count == 0) continue;
                    if (emitters?.Select(block, blend, values) == true) continue;
                    var value = blend.Sample();
                    results.Add(block, value);
                    values.Add(new { block, inputs = blend.Count, value });
                }
                Dictionary<int, System.Numerics.Vector3?> points = [];
                foreach (var (block, blend) in pointBlends)
                {
                    if (blend.Count == 0) continue;
                    var point = blend.Sample();
                    points.Add(block, point);
                    float[]? value = point is { } p ? [p.X, p.Y, p.Z] : null;
                    values.Add(new { block, inputs = blend.Count, value });
                }
                blendTrace.Add(new { frame = i, values });
                if (plan.UvBanks?.TryGetValue(i, out var next) == true) bank = next;
                if (hierarchy != null)
                {
                    List<int> callsInOrder = [], culled = [];
                    void Dispatch(SequenceObject owner, int id, ref SequenceUpdateFlags flags)
                    {
                        callsInOrder.Add(id);
                        transforms?.Apply(id);
                        targets?.Apply(owner, id, results, ref flags);
                        shaders?.Apply(id, bank, numbers, points);
                        scalars?.Apply(id, numbers);
                        emitters?.Apply(id, plan.SceneTimes![i], plan.ParticleFrames![i], scalars!, blends, boolBlends);
                        updates?.Apply(id, plan.SceneTimes![i], scalars!);
                    }
                    uint counter = plan.WorldCounters?[i] ?? 0;
                    life?.BeginFrame(i, plan.ParticleContexts?[i]);
                    if (world != null) world.ParentWorld = parentWorlds?[i];
                    var output = hierarchy.Update(SequenceUpdateFlags.Controllers, Dispatch,
                        (node, hidden) => { if (hidden) culled.Add(node.Id); },
                        world == null ? null : (node, parent, flags) => world.Update(node, parent, flags, counter),
                        bounds == null ? null : bounds.Update);
                    life?.EndFrame();
                    if (world != null) worldTrace.Add(world.Finish(i, counter));
                    if (bounds != null) boundTrace.Add(bounds.Finish(i, parentWorlds == null ? null : sceneSource!.Hierarchy!.Root));
                    if (plan.SceneTimes != null && (callsInOrder.Count == 0 || callsInOrder[0] != sceneSource!.Manager))
                        throw new NotSupportedException("Timed manager must be the first root controller.");
                    sceneTrace.Add(new { frame = i, output = (uint)output, calls = callsInOrder, culled });
                }
                else
                {
                    var flags = SequenceUpdateFlags.None;
                    if (targets != null)
                        foreach (var t in sceneSource!.BoolTargets) targets.Apply(null, t.Controller, results, ref flags);
                    if (shaders != null)
                        foreach (var t in sceneSource!.ShaderTargets) shaders.Apply(t.Controller, bank, numbers, points);
                }
                if (targets != null) targetTrace.Add(targets.Finish(i));
                if (shaders != null) shaderTrace.Add(shaders.Finish(i, bank));
                if (scalars != null) scalarTrace.Add(scalars.Finish(i));
                if (emitters != null) emitterTrace.Add(emitters.Finish(i, plan.ParticleFrames![i]));
                if (updates != null) updateTrace.Add(updates.Finish(i));
                if (transforms != null) transformTrace.Add(transforms.Finish(i));
            }
            if (summary != null)
            {
                summary.Frames++;
                summary.Samples += calls.Count(c => c.Operation == Operation.Sample);
                summary.Exports += frame.WrapperExports.Count();
                summary.Clocks += frame.Pose.Clocks.Length;
                continue;
            }
            var state = player.Runtime.Current;
            trace.Add(new { frame = i, id = state.m_stateId, state = state.m_name, active = player.Sequences.ToArray(),
                notifications, frame.NestedUpdates, frame.RangeUpdates,
                clips = player.ActiveClocks.Select(c => new { c.Clip, c.Local }).ToArray(),
                exports = frame.WrapperExports.Select(e => new { name = editor.Strings.m_eventNames[e.EventId], e.Payload }).ToArray(),
                calls = calls.ToArray(), passes = frame.WrapperPasses.Select(batch => batch.Select(e => new
                {
                    name = editor.Strings.m_eventNames[e.EventId], e.Payload, e.TargetState, e.Child
                }).ToArray()).ToArray() });
        }
        string scope = hierarchy != null ? "Downward controller pass with selected manager-controlled targets after graph publication"
                : shaders != null ? "Post-step shader fields and optional boolean targets on supplied controller visits"
                : targets != null ? "Post-step visibility and particle modifier activation on supplied controller visits"
                : sceneSource != null ? "NIF sequence clocks and text keys with object graph assets; no target writes"
                : project == null ? "Object behavior with supplied sequence controllers and a single reference bone"
                : "Object project with supplied sequence controllers and character assets";
        if (blendTrace != null)
            return new { scope, fullGraph = false, sceneSource, bones = rig.Count, initial, trace, blendTrace,
                boolTargets = sceneSource!.BoolTargets, targetTrace,
                shaderTargets = sceneSource.ShaderTargets, shaderTrace,
                scalarTargets = sceneSource.ScalarTargets, scalarTrace,
                emitters = sceneSource.Emitters, emitterTrace, volumeSource = volumes?.Source,
                updateSource = updates?.Source, updateTrace, particleExclusions = life?.Excluded,
                plan.SceneSeed, windTrace = life?.WindTrace, budgetTrace = life?.BudgetTrace, lightingTrace = life?.LightingTrace,
                hierarchy = sceneSource.Hierarchy?.SourceData, sceneTrace, managerTrace,
                transformSource = transforms?.Source, transformTrace,
                worldSource = world?.Source, worldTrace,
                boundSource = bounds?.Source, boundTrace,
                pointStreams = sceneSource.Controllers.SelectMany(c => c.Points.Select(p => p.Stream(c.Block))),
                floatStreams = sceneSource.Controllers.SelectMany(c => c.Floats.Where(_ => blendFloats).Select(f => f.Stream(c.Block))),
                boolStreams = sceneSource.Controllers.SelectMany(c => c.Bools.Select(b => new
                    { sequence = c.Block, b.Block, b.Blend, b.Priority, b.Mode, b.Pose, b.Keys })) };
        return new { scope, fullGraph = false, sceneSource, bones = rig.Count, initial, trace };
    }
}
