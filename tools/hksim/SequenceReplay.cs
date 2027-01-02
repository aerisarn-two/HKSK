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
            SequencePointBlock[]? points = null) => new(name, Start, End, Frequency, Loop, Keys ?? [])
            { FloatBlocks = blocks ?? [], BoolBlocks = bools ?? [], PointBlocks = points ?? [] };
    }
    public sealed record Plan(int Frames, Dictionary<string, Controller>? Controllers = null, int Hz = 30,
        Dictionary<string, double>? Variables = null, Dictionary<int, Dictionary<string, double>>? VariableFrames = null,
        Dictionary<int, string[]>? Events = null, uint RandomState = 0, TransitionEvents? DefaultEvents = null,
        RangeInputs? RangeCloneScratch = null, bool SampleFloats = false, bool BlendFloats = false, bool BlendBools = false,
        bool WriteBools = false, bool BlendPoints = false);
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
            plan.VariableFrames?.Any(p => (uint)p.Key >= plan.Frames || p.Value == null) == true)
            throw new InvalidDataException("Supply controllers, positive frames, valid hz and in-range inputs.");
        var file = HavokFile.Load(Path.GetFullPath(path));
        var project = file.First<hkbProjectData>() is { } data ? new SkyrimProject(new ProjectFile(file, data)) : null;
        var editor = project?.Editor ?? new GraphEditor(file);
        if (editor.Graph.m_rootGenerator is not hkbStateMachine root)
            throw new NotSupportedException("Expected a state machine root.");
        List<Call> calls = [];
        bool blendBools = plan.BlendBools || plan.WriteBools;
        if ((plan.SampleFloats || plan.BlendFloats || blendBools || plan.BlendPoints) && sceneSource == null)
            throw new InvalidDataException("Controller interpolation requires a NIF.");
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
        SequenceController Create(NifScene.Entry entry)
        {
            var c = entry.Data.Create(entry.Name, plan.BlendFloats ? entry.Floats.Select(Link).ToArray() : null,
                blendBools ? entry.Bools.Select(LinkBool).ToArray() : null,
                plan.BlendPoints ? entry.Points.Select(LinkPoint).ToArray() : null);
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
        List<object>? blendTrace = plan.BlendFloats || blendBools || plan.BlendPoints ? [] : null;
        var targets = plan.WriteBools ? new NifBoolWrites(sceneSource!.BoolTargets) : null;
        List<object> targetTrace = [];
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
                var values = blends.Where(b => b.Value.Count > 0)
                    .Select(b => new { block = b.Key, inputs = b.Value.Count, value = (object?)b.Value.Sample() }).ToList();
                Dictionary<int, bool?> results = [];
                foreach (var (block, blend) in boolBlends)
                {
                    if (blend.Count == 0) continue;
                    var value = blend.Sample();
                    results.Add(block, value);
                    values.Add(new { block, inputs = blend.Count, value = (object?)value });
                }
                foreach (var (block, blend) in pointBlends)
                {
                    if (blend.Count == 0) continue;
                    float[]? value = blend.Sample() is { } p ? [p.X, p.Y, p.Z] : null;
                    values.Add(new { block, inputs = blend.Count, value = (object?)value });
                }
                blendTrace.Add(new { frame = i, values });
                if (targets != null) targetTrace.Add(targets.Visit(i, results));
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
        string scope = targets != null ? "Post-step visibility and particle modifier activation on supplied controller visits"
                : sceneSource != null ? "NIF sequence clocks and text keys with object graph assets; no target writes"
                : project == null ? "Object behavior with supplied sequence controllers and a single reference bone"
                : "Object project with supplied sequence controllers and character assets";
        if (blendTrace != null)
            return new { scope, fullGraph = false, sceneSource, bones = rig.Count, initial, trace, blendTrace,
                boolTargets = sceneSource!.BoolTargets, targetTrace,
                pointStreams = sceneSource.Controllers.SelectMany(c => c.Points.Select(p => p.Stream(c.Block))),
                floatStreams = sceneSource.Controllers.SelectMany(c => c.Floats.Where(_ => plan.BlendFloats).Select(f => f.Stream(c.Block))),
                boolStreams = sceneSource.Controllers.SelectMany(c => c.Bools.Select(b => new
                    { sequence = c.Block, b.Block, b.Blend, b.Priority, b.Mode, b.Pose, b.Keys })) };
        return new { scope, fullGraph = false, sceneSource, bones = rig.Count, initial, trace };
    }
}
