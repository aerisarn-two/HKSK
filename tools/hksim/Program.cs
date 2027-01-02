using System.Text.Json;
using System.Text.Json.Serialization;
using HKSK.Engine;
using HKSK.Simulation;

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    Converters = { new JsonStringEnumConverter() }
};
if (args is ["--verify-native"]) return NativeComparison.Run();
if (args is ["--verify-trees"]) return NativeTreeComparison.Verify();
if (args is ["--verify-graphs"]) return NativeComparison.VerifyGraphs();
if (args is ["--sample-descriptors", var descriptorMeshes])
{
    foreach (var row in DescriptorProbe.Sample(descriptorMeshes)) Console.WriteLine(JsonSerializer.Serialize(row, json));
    return 0;
}
if (args is ["--sample-resident-animations" or "--sample-animation-requests"])
{
    var rows = args[0] == "--sample-animation-requests" ? SynchronizedProbe.Requests() : SynchronizedProbe.Resident();
    foreach (var row in rows) Console.WriteLine(JsonSerializer.Serialize(row, json));
    return 0;
}
if (args is ["--sample-sync-graphs" or "--sample-sync-wrappers"])
{
    foreach (var row in SynchronizedProbe.Graphs(args[0] == "--sample-sync-wrappers"))
        Console.WriteLine(JsonSerializer.Serialize(row, json));
    return 0;
}
if (args is ["--probe-sync-states", var stateMeshes])
{
    foreach (var row in SynchronizedProbe.States(stateMeshes)) Console.WriteLine(JsonSerializer.Serialize(row, json));
    return 0;
}
if (args is ["--sample-sync-slots", var slotMeshes])
{
    foreach (var row in SynchronizedProbe.Slots(slotMeshes)) Console.WriteLine(JsonSerializer.Serialize(row, json));
    return 0;
}
if (args is ["--sample-sync-players"])
{
    foreach (var row in SynchronizedProbe.Players()) Console.WriteLine(JsonSerializer.Serialize(row, json));
    return 0;
}
if (args is ["--sample-sync-bindings", var syncMeshes])
{
    foreach (var row in SynchronizedProbe.Bindings(syncMeshes)) Console.WriteLine(JsonSerializer.Serialize(row, json));
    return 0;
}
if (args is ["--sample-sync-events", var eventMeshes])
{
    foreach (var row in SynchronizedProbe.Events(eventMeshes)) Console.WriteLine(JsonSerializer.Serialize(row, json));
    return 0;
}
if (args is ["--sample-particle-children"])
{
    foreach (var row in ParticleProbe.MeshChildren()) Console.WriteLine(JsonSerializer.Serialize(row, json));
    return 0;
}
if (args is ["--sample-particle-mesh"])
{
    foreach (var row in ParticleProbe.MeshSamples()) Console.WriteLine(JsonSerializer.Serialize(row, json));
    return 0;
}
if (args is ["--sample-scene-random"])
{
    foreach (var row in ParticleProbe.RandomStreams()) Console.WriteLine(JsonSerializer.Serialize(row, json));
    return 0;
}
if (args is ["--sample-particle-life" or "--sample-particle-feedback" or "--sample-particle-rotation"
    or "--sample-particle-atlas" or "--sample-particle-gravity" or "--sample-particle-drag" or "--sample-particle-bomb"
    or "--sample-particle-inherit" or "--sample-particle-recycle" or "--sample-particle-wind" or "--sample-particle-colliders"
    or "--sample-particle-strips" or "--sample-particle-spawns" or "--sample-particle-gaps"])
{
    var schedule = Enum.Parse<ParticleProbe.Schedule>(args[0]["--sample-particle-".Length..], ignoreCase: true);
    foreach (var row in ParticleProbe.Life(schedule))
        Console.WriteLine(JsonSerializer.Serialize(row, json));
    return 0;
}
if (args is ["--sample-particle-births"])
{
    foreach (var row in ParticleProbe.Controls()) Console.WriteLine(JsonSerializer.Serialize(row, json));
    return 0;
}
if (args is ["--sample-world-history"])
{
    foreach (var row in NifWorld.Controls()) Console.WriteLine(JsonSerializer.Serialize(row, json));
    return 0;
}
if (args is ["--verify-tagfiles", var tagMeshes])
{
    NativeTagfileComparison.Run(tagMeshes);
    return 0;
}
if (args is ["--verify-splines"]) return NativeComparison.Splines();
if (args is ["--verify-bank", var directory]) return NativeComparison.Bank(directory);
if (args is ["--verify-foot-bank"]) return NativeComparison.FootBank();
if (args.Length != 3 && args is not ["--probe-coverage", _, _, ..] &&
    args is not ["--measure-skin" or "--check-bank" or "--probe-roots" or "--probe-objects"
        or "--sample-nif-floats" or "--sample-nif-bools" or "--sample-nif-points" or "--sample-nif-visits"
        or "--sample-nif-transforms" or "--sample-nif-paths" or "--sample-nif-appearance", _])
{
    Console.Error.WriteLine("hksim <motion bank | HBT_Sample_Project directory | Project.hkx> <case.json> <report.json>");
    Console.Error.WriteLine("hksim --check-bank <directory>");
    Console.Error.WriteLine("hksim --verify-trees < trees.json");
    Console.Error.WriteLine("hksim --verify-graphs < graphs.json");
    Console.Error.WriteLine("hksim --probe-roots <extracted meshes> [--ground] > roots.json");
    Console.Error.WriteLine("hksim --sample-sync-events <extracted meshes> > sync-events.jsonl");
    Console.Error.WriteLine("hksim --sample-sync-bindings <extracted meshes> > sync-bindings.jsonl");
    Console.Error.WriteLine("hksim --sample-sync-players > sync-players.jsonl");
    Console.Error.WriteLine("hksim --sample-sync-slots <extracted meshes> > sync-slots.jsonl");
    Console.Error.WriteLine("hksim --sample-sync-graphs > sync-graphs.jsonl");
    Console.Error.WriteLine("hksim --sample-sync-wrappers > sync-wrappers.jsonl");
    Console.Error.WriteLine("hksim --sample-resident-animations > resident.jsonl");
    Console.Error.WriteLine("hksim --sample-animation-requests > requests.jsonl");
    Console.Error.WriteLine("hksim --sample-descriptors <extracted meshes> > descriptors.jsonl");
    Console.Error.WriteLine("hksim --probe-sync-states <extracted meshes> > sync-states.jsonl");
    Console.Error.WriteLine("hksim --probe-events <extracted meshes> <plan.json> > events.json");
    Console.Error.WriteLine("hksim --probe-coverage <extracted meshes> <plan.json> [more plans...] > coverage.json");
    Console.Error.WriteLine("hksim --play-sequences <behavior.hkx | object-project.hkx> <plan.json> > sequences.json");
    Console.Error.WriteLine("hksim --play-nif <extracted meshes> <model.nif> < plan.json > sequences.json");
    Console.Error.WriteLine("hksim --probe-nifs <extracted meshes> <model directory> > scenes.json");
    Console.Error.WriteLine("hksim --sample-nifs <extracted meshes> <model directory> > samples.json");
    Console.Error.WriteLine("hksim --sample-nif-controllers <extracted meshes> <model directory> > controllers.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-managers <extracted meshes> <model directory> > managers.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-locals <extracted meshes> <model directory> > locals.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-worlds <extracted meshes> <model directory> > worlds.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-bounds <extracted meshes> <model directory> > bounds.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-scalars <extracted meshes> <model directory> > scalars.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-emitters <extracted meshes> <model directory> > emitters.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-volumes <extracted meshes> <model directory> > volumes.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-updates <extracted meshes> <model directory> > updates.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-particles <extracted meshes> <model directory> > particles.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-moving <extracted meshes> <model directory> > moving.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-budgets <extracted meshes> <model directory> > budgets.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-lighting <extracted meshes> <model directory> > lighting.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-appearance <model directory> > appearance.jsonl");
    Console.Error.WriteLine("hksim --sample-world-history > history.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-births > births.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-life > life.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-feedback > feedback.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-rotation > rotation.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-atlas > atlas.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-gravity > gravity.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-drag > drag.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-bomb > bomb.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-inherit > inherit.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-recycle > recycle.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-wind > wind.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-colliders > colliders.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-strips > strips.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-spawns > spawns.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-gaps > gaps.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-mesh > mesh.jsonl");
    Console.Error.WriteLine("hksim --sample-particle-children > children.jsonl");
    Console.Error.WriteLine("hksim --sample-scene-random > random.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-floats <model directory> > floats.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-bools <model directory> > bools.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-points <model directory> > points.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-visits <model directory> > visits.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-transforms <model directory> > transforms.jsonl");
    Console.Error.WriteLine("hksim --sample-nif-paths <model directory> > paths.jsonl");
    Console.Error.WriteLine("hksim --verify-tagfiles <extracted meshes> < native-tagfiles.jsonl");
    Console.Error.WriteLine("hksim --probe-objects <extracted meshes> > objects.json");
    Console.Error.WriteLine("hksim --compare-hle <extracted meshes> <stream.jsonl> < inputs.json");
    Console.Error.WriteLine("hksim --measure-skin <case.json> < capture.json");
    return 2;
}

try
{
    if (args is ["--sample-nif-floats" or "--sample-nif-bools" or "--sample-nif-points" or "--sample-nif-visits"
        or "--sample-nif-transforms" or "--sample-nif-paths" or "--sample-nif-appearance", var models])
    {
        var probes = args[0] switch
        {
            "--sample-nif-bools" => NifScene.BoolProbes(models),
            "--sample-nif-points" => NifScene.PointProbes(models),
            "--sample-nif-visits" => NifScene.VisitProbes(models),
            "--sample-nif-appearance" => NifParticleAppearance.Probe(models),
            "--sample-nif-transforms" or "--sample-nif-paths" => NifScene.TransformProbes(models, args[0] == "--sample-nif-paths"),
            _ => NifScene.FloatProbes(models)
        };
        foreach (var row in probes)
            Console.WriteLine(JsonSerializer.Serialize(row, json));
        return 0;
    }
    if (args is ["--sample-nif-controllers" or "--sample-nif-managers" or "--sample-nif-locals"
        or "--sample-nif-worlds" or "--sample-nif-bounds" or "--sample-nif-scalars" or "--sample-nif-emitters"
        or "--sample-nif-volumes" or "--sample-nif-updates" or "--sample-nif-particles" or "--sample-nif-moving"
        or "--sample-nif-budgets" or "--sample-nif-lighting",
        var controllerMeshes, var controllerDirectory])
    {
        var stage = Enum.Parse<NifScene.ProbeStage>(args[0]["--sample-nif-".Length..], ignoreCase: true);
        foreach (var row in NifScene.ControllerProbes(controllerMeshes, controllerDirectory, stage))
            Console.WriteLine(JsonSerializer.Serialize(row, json));
        return 0;
    }
    if (args is ["--probe-nifs" or "--sample-nifs", var hkxDirectory, var nifDirectory])
    {
        Console.WriteLine(JsonSerializer.Serialize(NifScene.Probe(hkxDirectory, nifDirectory, args[0] == "--sample-nifs"), json));
        return 0;
    }
    if (args is ["--play-nif", var hkxMeshes, var modelPath])
    {
        var playback = JsonSerializer.Deserialize<SequenceReplay.Plan>(Console.OpenStandardInput(), json)
            ?? throw new InvalidDataException("Expected a sequence playback plan.");
        Console.WriteLine(JsonSerializer.Serialize(NifScene.Load(modelPath, playback).Play(hkxMeshes, playback), json));
        return 0;
    }
    if (args is ["--probe-objects", var objectMeshes])
    {
        Console.WriteLine(JsonSerializer.Serialize(ObjectProbe.Run(objectMeshes), json));
        return 0;
    }
    if (args is ["--play-sequences", var behaviorPath, var sequencePlan])
    {
        var playback = JsonSerializer.Deserialize<SequenceReplay.Plan>(File.ReadAllText(sequencePlan), json)
            ?? throw new InvalidDataException("Expected a sequence playback plan.");
        Console.WriteLine(JsonSerializer.Serialize(SequenceReplay.Run(behaviorPath, playback), json));
        return 0;
    }
    if (args is ["--compare-hle",var assets,var recording])
    {
        var inputs = JsonSerializer.Deserialize<HleReplay.Inputs>(Console.OpenStandardInput(),json)
            ?? throw new InvalidDataException("Expected a replay input plan.");
        Console.WriteLine(JsonSerializer.Serialize(HleReplay.Compare(assets,recording,inputs),json));
        return 0;
    }
    if (args is ["--probe-coverage", var coverageMeshes, _, ..])
    {
        var eventCoverage = new EventCoverage();
        foreach (var path in args.Skip(2))
        {
            var eventPlan = JsonSerializer.Deserialize<EventProbe.Plan>(File.ReadAllText(path),json)
                ?? throw new InvalidDataException("Expected an event probe plan.");
            EventProbe.Run(coverageMeshes,eventPlan,eventCoverage);
        }
        Console.WriteLine(JsonSerializer.Serialize(eventCoverage.Report(),json));
        return 0;
    }
    if (args is ["--probe-events",var meshes, var planFile])
    {
        var probes = JsonSerializer.Deserialize<EventProbe.Plan>(File.ReadAllText(planFile),json)
            ?? throw new InvalidDataException("Expected an event probe plan.");
        Console.WriteLine(JsonSerializer.Serialize(EventProbe.Run(meshes,probes),json));
        return 0;
    }
    if (args[0] == "--probe-roots")
    {
        if (args.Length == 3 && args[2] != "--ground") throw new InvalidDataException("Expected --ground.");
        Console.WriteLine(JsonSerializer.Serialize(RootProbe.Run(args[1], args.Length == 3),json));
        return 0;
    }
    if (args is ["--check-bank", var dir])
    {
        var input = new MotionBank(dir);
        int keys = input.Names.Sum(n => input.Read(n).Animation.FrameCount);
        Console.WriteLine($"{input.Digest}: {input.Rig.Count} bones, {input.Names.Count()} clips, {keys} frames");
        return 0;
    }
    var plan = JsonSerializer.Deserialize<Scenario>(File.ReadAllText(args[1]), json)!;
    if (args is ["--measure-skin", _])
    {
        MaterialTrack.Replay(plan.Skin ?? throw new InvalidDataException("Specify skin."), json);
        return 0;
    }
    if (plan.Changes == null || string.IsNullOrEmpty(plan.Initial))
        throw new InvalidDataException("Specify initial and changes (use [] for event replay).");
    if (plan.IsolateStateGenerator != null && (plan.Machine == null || plan.Events == null || plan.Subtree))
        throw new InvalidDataException("isolateStateGenerator requires machine event replay.");
    if (plan.SynchronizedSymbols.HasValue && plan.Events == null)
        throw new InvalidDataException("synchronizedSymbols requires machine event replay.");
    if (plan.InitialTime.HasValue && (plan.Phases != 1 || plan.Events != null || plan.Blend != null ||
        plan.Mix != null || plan.Subtree))
        throw new InvalidDataException("initialTime requires a single directed source phase.");
    if (plan.Hz is < 1 or > 1000 || plan.Frames < 1 || plan.Phases < 1 || plan.DestinationPhases < 1 ||
        plan.Changes.Any(c => c.Frame < 0 || c.Frame >= plan.Frames) ||
        plan.Controls.Keys.Any(f => f < 0 || f >= plan.Frames) ||
        !plan.Changes.Select(c => c.Frame).SequenceEqual(plan.Changes.Select(c => c.Frame).Order()) ||
        (plan.Trace && (plan.Phases != 1 || plan.DestinationPhases != 1)))
        throw new InvalidDataException("Invalid time grid, unsorted changes or trace with multiple phases.");

    LegacySample? sample = null;
    SkyrimProject? project = null;
    MotionBank? bank = null;
    if (File.Exists(Path.Combine(args[0], "bank.json"))) bank = new(args[0]);
    else if (Directory.Exists(args[0])) sample = new(args[0]);
    else project = new(args[0], plan.Cache ?? throw new InvalidDataException("Specify cache."), plan.Behavior);
    var clips = new Dictionary<string, MotionClip>();
    MachinePlayer? machine = null;
    BlenderPlayer? savedBlender = null;
    Variables? words = null;
    Dictionary<int, int[]> events = [];
    RagdollInput? ragdoll = null;
    Dictionary<int, RagdollSample> samplesByRow = [];
    if (plan.Ragdoll is { } bodyRows)
    {
        if (project == null || !plan.Trace || !bodyRows.ContainsKey(0) ||
            bodyRows.Any(p => p.Key < 0 || p.Key > plan.Frames || p.Value == null) ||
            plan.Events == null || plan.Events.Any(p => p.Key < 0 || p.Key >= plan.Frames || p.Value == null) ||
            plan.Subtree == (plan.Machine != null))
            throw new InvalidDataException("Supply ragdoll row 0, events and trace for one saved subtree or machine.");
        samplesByRow = bodyRows.ToDictionary(p => p.Key, p => p.Value.Read());
        ragdoll = project.Ragdoll(samplesByRow[0]);
        if (samplesByRow.Values.Any(s => s.Positions.Keys.Concat(s.Velocities.Keys)
            .Any(i => (uint)i >= ragdoll.Mapper.TargetCount)))
            throw new InvalidDataException("Ragdoll bone index outside the destination skeleton.");
        if (plan.Subtree)
        {
            events = plan.Events.ToDictionary(p => p.Key, p => p.Value.Select(project.EventId).ToArray());
            plan = plan with { VariableFrames = plan.VariableFrames ?? [] };
        }
    }
    if (plan.Contacts != null && (plan.Events == null || plan.Subtree ||
        plan.Contacts.Any(p => p.Key < 0 || p.Key >= plan.Frames || p.Value == null)))
        throw new InvalidDataException("Contacts require in-range steps in a saved machine replay.");
    if (plan.RandomState.HasValue && (plan.Events == null || plan.Subtree))
        throw new InvalidDataException("randomState requires machine event replay.");
    if (plan.FootPlaneZ.HasValue && (plan.Events == null || plan.Subtree))
        throw new InvalidDataException("footPlaneZ requires machine event replay.");
    if (plan.FootCloneScratch != null && (plan.Events == null || plan.Subtree))
        throw new InvalidDataException("footCloneScratch requires machine event replay.");
    if (plan.VectorFrames != null && (plan.Events == null || plan.Subtree ||
        plan.VectorFrames.Any(p => p.Key < 0 || p.Key >= plan.Frames || p.Value == null)))
        throw new InvalidDataException("vectorFrames requires in-range steps in a saved machine replay.");
    if (plan.FootDriver != null && (plan.Events == null || plan.Subtree ||
        plan.FootDriver.Any(p => p.Key < 0 || p.Key >= plan.Frames || p.Value == null)))
        throw new InvalidDataException("footDriver requires in-range steps in a saved machine replay.");
    if ((plan.SpeedCache != null || plan.PassThroughSpeed) &&
        (plan.Events == null || plan.Subtree || plan.SpeedCache != null && plan.PassThroughSpeed))
        throw new InvalidDataException("Use either speedCache or passThroughSpeed with machine event replay.");
    if (plan.VariableFrames != null && (plan.Events == null || plan.Subtree))
    {
        if (project == null || !plan.Subtree || plan.Machine != null ||
            plan.Mix != null || plan.Blend != null || plan.Capacity != null || plan.Changes.Length != 0 ||
            plan.Phases != 1 || plan.DestinationPhases != 1 || plan.Compare.Length != 0 ||
            plan.NativeClocks == false || plan.Controls.Count != 0 || plan.Inputs.Count != 0 ||
            plan.VariableFrames.Any(p => p.Key < 0 || p.Key >= plan.Frames || p.Value == null))
            throw new InvalidDataException("variableFrames requires a saved blender or selector, in-range inputs and no directed overrides.");
        (savedBlender, words) = project.LiveSubtree(plan.Initial, plan.Variables, clips, ragdoll);
        if (plan.Events != null && ragdoll == null)
        {
            if (!savedBlender.HasCyclicTransition || !plan.Trace ||
                plan.Events.Any(p => p.Key < 0 || p.Key >= plan.Frames || p.Value == null))
                throw new InvalidDataException("Subtree events require a cyclic transition, trace and in-range events.");
            events = plan.Events.ToDictionary(p => p.Key, p => p.Value.Select(project.EventId).ToArray());
        }
        var namesUsed = savedBlender.VariableIndices.Select(words.NameOf).ToHashSet();
        foreach (var key in plan.Variables.Keys.Concat(plan.VariableFrames.Values.SelectMany(v => v.Keys)))
            if (!namesUsed.Contains(key)) throw new InvalidDataException($"Unused live variable: {key}");
    }
    else if (plan.Events != null)
    {
        if (project == null || plan.Machine == null || plan.Capacity != null || !plan.Trace ||
            plan.Subtree || plan.Mix != null || plan.Blend != null || plan.Changes.Length != 0 ||
            plan.Controls.Count != 0 || plan.Inputs.Count != 0 || plan.Compare.Length != 0 ||
            plan.NativeClocks == false || plan.Events.Any(p => p.Key < 0 || p.Key >= plan.Frames || p.Value == null))
            throw new InvalidDataException("Event replay requires a saved machine, trace, in-range events and no directed overrides.");
        FootRayHit? Plane(FootRay ray)
        {
            float t = (ray.From.Z - plan.FootPlaneZ!.Value) / (ray.From.Z - ray.To.Z);
            return t is >= 0 and <= 1 ? new(t, System.Numerics.Vector3.UnitZ) : null;
        }
        (machine, words) = project.Machine(plan.Machine, plan.Variables, clips, plan.RandomState,
            plan.SpeedCache, plan.PassThroughSpeed, ragdoll, plan.FootPlaneZ.HasValue ? Plane : null, plan.IsolateStateGenerator,
            footCloneScratch: plan.FootCloneScratch, synchronizedSymbols: plan.SynchronizedSymbols);
        if (plan.VectorFrames != null)
            foreach (var values in plan.VectorFrames.Values)
                foreach (var (name, value) in values)
                    if (words.IndexOf(name) < 0 || words.TypeOf(words.IndexOf(name)) != HKX2.VariableType.VARIABLE_TYPE_VECTOR4 ||
                        value is not { Length: 4 } || !value.All(float.IsFinite))
                        throw new InvalidDataException($"Expected a graph VECTOR4 and four finite components for {name}.");
        if (plan.Initial != machine.InitialGenerator)
            throw new InvalidDataException($"Expected initial generator {plan.Initial}, machine selected {machine.InitialGenerator}.");
        if (plan.VariableFrames != null)
            foreach (var (frame, values) in plan.VariableFrames)
            {
                if (frame < 0 || frame >= plan.Frames || values == null)
                    throw new InvalidDataException($"Invalid variable frame {frame}.");
            }
        events = plan.Events.ToDictionary(p => p.Key, p => p.Value.Select(project.EventId).ToArray());
    }
    else if (plan.Subtree)
    {
        if (project == null || plan.Mix != null || plan.Inputs.Count != 0 || plan.Controls.Count != 0)
            throw new InvalidDataException("A saved subtree requires a Skyrim project and fixed variables only.");
        plan = plan with { Mix = project.Subtree(plan.Initial, plan.Variables) };
    }
    else if (plan.Variables.Count > 0) throw new InvalidDataException("variables requires subtree or events.");
    var live = plan.Mix?.Live;
    bool livePlayback = live != null || savedBlender != null;
    if (live == null && plan.Controls.Values.Any(c => c.Parameter.HasValue))
        throw new InvalidDataException("A blend parameter requires mix.live.");
    if (live != null && (plan.NativeClocks == false || plan.Mix!.SubtractLast ||
        plan.Mix.Children.Any(c => c.Group != null || c.Additive) ||
        plan.Controls.Values.Any(c => c.Rates.Count > 0)))
        throw new NotSupportedException("Live blender replay requires direct clips with original blend hints, fixed rates and native clocks.");
    int capacity = plan.Subtree || live != null ? 32 : plan.Capacity ?? sample?.Capacity ?? project?.Capacity(plan.Machine ??
        throw new InvalidDataException("Specify machine or capacity.")) ?? 32;
    var rig = bank?.Rig ?? sample?.Rig ?? project!.Rig;
    var names = rig.Bones.Select(b => b.Name).ToArray();
    var material = plan.Skin == null ? null : new Material(plan.Skin, names);
    int[] Indices(string[] bones) => bones.Select(name =>
        Enumerable.Range(0, rig.Count).Single(i => names[i] == name)).ToArray();
    int[] supports = Indices(plan.Supports);
    if (supports.Length > 0 && plan.ContactZ == null)
        throw new InvalidDataException("Provide contactZ in asset units.");
    var required = savedBlender != null || machine != null ? clips.Keys : plan.Changes.Select(c => c.To).Prepend(plan.Initial);
    if (plan.Blend != null) required = required.Append(plan.Blend.Other);
    var slots = new Dictionary<string, string>();
    bool slotChanges = plan.Mix != null && plan.Changes.Length > 0;
    if (plan.Mix == null && plan.Changes.Any(c => c.Slot != null))
        throw new InvalidDataException("A change slot requires a fixed mix.");
    if (plan.Mix is { } group)
    {
        var leaves = group.Leaves().ToArray();
        if (leaves.Length == 0 || (!plan.Subtree && leaves[0].Clip != plan.Initial) ||
            leaves.Select(c => c.Clip).Distinct().Count() != leaves.Length ||
            plan.Blend != null || plan.Phases != 1 || plan.DestinationPhases != 1 || plan.Compare.Length != 0 ||
            plan.Controls.Values.Any(c => c.Weight.HasValue))
            throw new InvalidDataException("A mix requires distinct active clips starting with initial and one phase.");
        if (slotChanges && (livePlayback || plan.Subtree || plan.NativeClocks == false))
            throw new InvalidDataException("Slot changes require an explicit fixed mix and native clocks.");
        foreach (var leaf in leaves) slots.Add(leaf.Clip, leaf.Clip);
        foreach (var c in plan.Changes)
        {
            if (c.Slot == null || !leaves.Any(l => l.Clip == c.Slot) ||
                slots.TryGetValue(c.To, out var owner) && owner != c.Slot)
                throw new InvalidDataException("Each mix change needs an original slot name and a destination exclusive to that slot.");
            slots[c.To] = c.Slot;
        }
        required = slots.Keys;
    }
    else if (plan.Controls.Values.Any(c => c.Weights != null))
        throw new InvalidDataException("weights requires a mix.");
    foreach (string name in required.Distinct().Where(n => !clips.ContainsKey(n)))
    {
        var clip = bank?.Read(name) ?? sample?.Read(name) ?? project!.Read(name);
        var edit = plan.Inputs.GetValueOrDefault(name);
        if (edit is { Detect: not null, Points: not null } ||
            (edit?.DetectSkin == true && (edit.Detect != null || edit.Points != null)))
            throw new InvalidDataException("Specify only one of detect, detectSkin or points.");
        int samples = Math.Max(240, clip.FrameCount);
        var points = edit?.Points ?? clip.Points;
        if (edit?.Detect is { } detect)
            points = Continuity.Touchdowns(clip, Indices(detect), plan.ContactZ ??
                throw new InvalidDataException("Detection requires contactZ."), samples);
        if (edit?.DetectSkin == true)
        {
            if (material == null) throw new InvalidDataException("Detection requires skin.");
            var groups = material.Groups.Keys.ToArray();
            points = Continuity.Touchdowns(clip, groups, (pose, i) =>
                material.Groups[groups[i]].Min(v => v.Position(pose.Model, pose.Root).Z), material.Contact, samples);
        }
        clips.Add(name, edit == null ? clip : clip.WithPlayback(edit.Start ?? clip.Start, edit.Rate ?? clip.Rate, points));
    }
    project?.CheckVariables();
    if (machine == null && savedBlender == null && plan.Mix == null && project?.Additive.Count > 0)
        throw new NotSupportedException("An additive clip requires a normal base in a mixer.");
    if (plan.Inputs.Keys.Concat(plan.Controls.Values.SelectMany(c => c.Rates.Keys)).Except(clips.Keys).Any())
        throw new InvalidDataException("Unused clip override.");
    Fade? Resolve(Change change)
    {
        if ((change.Cut ? 1 : 0) + (change.Effect != null ? 1 : 0) + (change.Fade != null ? 1 : 0) != 1)
            throw new InvalidDataException("Specify exactly one of cut, effect or fade.");
        if (change.Cut) return null;
        var fade = change.Fade ?? (sample != null
            ? change.Effect == "sample" ? sample.Effect : throw new InvalidDataException(change.Effect)
            : project?.Effect(change.Effect!) ?? throw new InvalidDataException("A motion bank needs a resolved fade."));
        return fade;
    }
    var changes = plan.Changes.Select(c => new { c.Frame, c.To, c.Slot, c.TargetState, Fade = Resolve(c) }).ToArray();
    // A reference pose can start the graph without any playing control.
    var source = savedBlender != null || machine != null ? clips.Values.FirstOrDefault() :
        clips[plan.Mix?.Leaves().First().Clip ?? plan.Initial];
    MotionClip Source() => source ?? throw new InvalidDataException("A directed phase requires a source clip.");
    bool nativeClocks = plan.NativeClocks ?? (plan.Blend == null && (changes.Length == 0 || plan.Agent != null || slotChanges));
    if (nativeClocks && plan.Blend != null)
        throw new NotSupportedException("Continuous blend playback requires analytical clocks.");
    if (plan.Agent != null && (!nativeClocks || !plan.Trace || sample != null ||
        plan.Agent.Scale <= 0 || plan.Agent.Lag < 0))
        throw new InvalidDataException("Agent trace requires native clocks, a bank or HKX, positive scale and nonnegative lag.");
    var coverage = new
    {
        scope = plan.IsolateStateGenerator != null ? "isolated state generator replay" :
            livePlayback ? "blender tree replay" : machine == null ? "directed pre-IK kinematics" : "machine subtree event replay",
        fullGraph = false, nativeClocks, savedSubtree = plan.Subtree,
        agentRequest = plan.Agent != null,
        defaultEvents = project?.DefaultEvents ?? TransitionEvents.Default,
        excluded = new[] { savedBlender != null ? "parent graph, external variable producers and event consumers" :
            live != null ? "parent graph, variable binding and event consumers" :
            machine == null ? "graph scheduling and event acceptance" :
            "other machines, other modifiers, external event pumps and global routes outside direct machine chains", "controller and collisions",
            "scene IK and terrain", "AI and packages" },
        assumptions = new List<string>()
    };
    if (machine != null)
    {
        if (plan.IsolateStateGenerator is int id)
            coverage.assumptions.Add($"Synthetic one-state host for {plan.Machine}/{id}; saved parent transitions, notifications, listeners and bindings excluded");
        if (plan.SynchronizedSymbols is bool mapped)
            coverage.assumptions.Add($"Synchronized participants use immediate acquisition, ready fallback scene and symbol mapper present={mapped}");
        coverage.assumptions.Add("AE 58510 two queue passes, isolated machine subtree with direct clips or blender/selector trees");
        coverage.assumptions.Add("State-local timers, expressions, counters, rising edges, exit events and BSIsActive modifiers; cloned lists and gates; graph bindings and character BOOL enables");
        coverage.assumptions.Add("Scalar interpolation at update; one current-pose generation after both event passes for damping, twists, character turns and Bethesda look-at");
        coverage.assumptions.Add("Ragdoll tracks per wrapper and after transitions; reference character pose without scene writeback");
        coverage.assumptions.Add("Contact callbacks before the first event pass; synchronous registration, no scene collision detection");
        if (plan.FootPlaneZ.HasValue)
            coverage.assumptions.Add($"Foot modifier queries intersect a fixed plane at Z={plan.FootPlaneZ}; all filters accepted");
        if (plan.FootDriver != null)
            coverage.assumptions.Add("Foot controls read externally supplied scene-driver feedback on the listed steps");
        coverage.assumptions.Add("Fresh clip starts from stored settings; condition expressions evaluated by HKSK");
        if (plan.SpeedCache != null) coverage.assumptions.Add($"SpeedData project lookup: {plan.SpeedCache}");
        if (plan.PassThroughSpeed) coverage.assumptions.Add("Speed sampler passes goalSpeed through");
    }
    if (project != null)
    {
        coverage.assumptions.Add("AnimationData by clip name and remapped cache key; actor movement policy supplied externally");
        if (project.Bindings.Count != 0) coverage.assumptions.Add("clip bindings require caller resolution");
    }
    if (ragdoll != null)
        coverage.assumptions.Add("External ragdoll samples held until replaced; mapped activation poses; no physics integration");
    if (plan.Agent != null)
    {
        coverage.assumptions.Add("Agent requests use pre-step control time plus dt minus lag; not applied to the material trajectory");
        if (plan.Agent.Tweener?.Arbiter is { } route)
        {
            if (route.Commands.Keys.Any(i => i < 0 || i >= plan.Frames))
                throw new InvalidDataException("Arbiter command outside the simulation.");
            coverage.assumptions.Add("One active animation tweener on an unsynced, unmounted NPC; supplied handler commands and controller pitch, no translation veto or collision feedback");
        }
        if (bank != null) coverage.assumptions.Add("Dense candidate movement blocks at every bank key, including time zero");
    }
    if (!nativeClocks) coverage.assumptions.Add("Analytical clock crossings, not native trigger queue order");
    if (changes.Length > 1)
        coverage.assumptions.Add("caller-selected transition chain; no event arbitration or activation scheduling");
    if (changes.Length > 1 && changes.Any(c => c.TargetState == null))
        coverage.assumptions.Add("missing targetState IDs treated as distinct on retirement");
    if (savedBlender != null) coverage.assumptions.Add("AE blender/selector tree with graph-local scalar inputs copied at each node");
    else if (live != null) coverage.assumptions.Add("AE blender root; externally supplied controls, previous active children update first");
    else if (plan.Mix != null) coverage.assumptions.Add("fixed active children with independent clocks; weights are resolved, not normalized");
    if (slotChanges) coverage.assumptions.Add("changed mixer slots use state-machine clock aliasing and caller-selected transitions");
    if (machine == null && (plan.Blend != null || clips.Values.Any(c => c.Rate != 1) ||
        plan.Controls.Values.Any(c => c.Rates.Count > 0)))
        coverage.assumptions.Add("playback rates and continuous blend clock schedule supplied by caller");
    if (plan.RequireFullGraph)
        throw new NotSupportedException("Full graph verification unavailable: " + string.Join(", ", coverage.excluded));
    if (plan.ScanMarkers && (changes.Length != 1 || changes[0].Fade == null ||
        !plan.Compare.Contains(Timing.Markers) || plan.Blend != null))
        throw new InvalidDataException("Marker scans require one fade and Markers in compare.");
    if (plan.Blend != null && (changes.Length != 0 || plan.Phases != 1))
        throw new InvalidDataException("Use one phase and no changes with a continuous blender.");
    if (plan.DestinationPhases > 1 && (changes.Length != 1 || changes[0].Fade == null ||
        !clips[changes[0].To].Loop || changes[0].To == Source().Name ||
        (plan.Compare.Length == 0 ? changes[0].Fade!.Timing != Timing.Independent :
            plan.Compare.Any(t => t != Timing.Independent))))
        throw new InvalidDataException("Destination phase sweep requires one independent fade to another loop.");
    if (plan.Phases > 1 && !Source().Loop) throw new InvalidDataException("Expected a cyclic source for phase sweep.");
    var runs = new List<object>();
    var trace = new List<object>();
    bool matched = false;
    var watch = System.Diagnostics.Stopwatch.StartNew();
    IEnumerable<string[]?> Selections(Timing? t)
    {
        if (plan.ScanMarkers && t == Timing.Markers)
            return PhaseMap.CompatibleSubsets(Source(), clips[changes[0].To]);
        return [null];
    }
    foreach (var timing in plan.Compare.Length == 0 ? new Timing?[] { null } : plan.Compare.Cast<Timing?>())
    foreach (var markers in Selections(timing))
    for (int phase = 0; phase < plan.Phases; phase++)
    for (int target = 0; target < plan.DestinationPhases; target++)
    {
        static double Phase(MotionClip c, int i, int count) => c.CropStart + i * (double)c.PlayDuration / count;
        double? initialTime = plan.Phases == 1 ? plan.InitialTime : Phase(Source(), phase, plan.Phases);
        double? start = source == null ? null : initialTime ?? (nativeClocks && (source.Cropped || source.EnforcedDuration != 0 ||
            source.Rate < 0 || source.PingPong != PingPongMode.Off) ? new ClipClock(source).Local : source.Start);
        double? entry = plan.DestinationPhases == 1 ? null : Phase(clips[changes[0].To], target, plan.DestinationPhases);
        MotionPlayer Slot(MotionClip c) => MotionPlayer.ForMixer(c, nativeClocks: nativeClocks,
            capacity: capacity, defaultEvents: coverage.defaultEvents, machineClock: changes.Any(change => change.Slot == c.Name));
        var player = machine != null || livePlayback ? null : plan.Blend is { } mix
            ? MotionPlayer.Blend(Source(), clips[mix.Other], mix.Weight, timing ?? mix.Timing, mix.Master)
            : plan.Mix != null ? Slot(Source())
            : new MotionPlayer(Source(), initialTime, capacity, nativeClocks)
                { DefaultEvents = coverage.defaultEvents };
        var players = new Dictionary<string, MotionPlayer>();
        if (player != null) players.Add(Source().Name, player);
        MotionMixer? mixer = null;
        MotionMixer Build(MixPlan mixPlan)
        {
            if (mixPlan.Live != null) throw new NotSupportedException("Nested live blender.");
            var children = mixPlan.Children.Select(c =>
            {
                if (c.Group != null)
                    return new MixerInput(null, c.Weight, c.WorldWeight, c.Mask, c.Additive, Build(c.Group));
                if (!players.ContainsKey(c.Clip)) players[c.Clip] = Slot(clips[c.Clip]);
                return new MixerInput(players[c.Clip], c.Weight, c.WorldWeight, c.Mask, c.Additive);
            }).ToArray();
            return new MotionMixer(children, mixPlan.ReferenceThreshold, mixPlan.SubtractLast);
        }
        BlenderPlayer? blender = savedBlender;
        if (live != null)
            blender = new(plan.Mix!.Children.Select(c =>
                new BlenderChild(clips[c.Clip], c.Weight, c.WorldWeight, c.Mask)).ToArray(),
                live.Flags, live.Parameter, live.Master, live.Minimum, live.Maximum, plan.Mix.ReferenceThreshold);
        else if (plan.Mix != null) mixer = Build(plan.Mix);
        var caches = plan.Agent == null || machine != null ? null : clips.Values.ToDictionary(c => c,
            c => bank == null ? c.Cache : new CacheSampler(c.Animation.RootMotion, false, false));
        object? request = null;
        var tweener = plan.Agent?.Tweener == null ? null : new AnimationTweener();
        var arbitration = plan.Agent?.Tweener?.Arbiter;
        var actorAngles = arbitration?.Angles() ?? default;
        var arbiter = arbitration == null ? null : new MovementArbiter(default, actorAngles);
        MovementCommand command = default;
        var pose = machine?.Snapshot() ?? blender?.Current.Pose ?? mixer?.Snapshot() ?? player!.Snapshot();
        bool publish = machine == null && clips.Values.Any(c => c.Spline != null || c.TrackCount < rig.Count);
        if (publish) pose = pose.Publish(rig);
        MachineFrame? step = null;
        object Dispatch(DispatchResult[]? batch) => (batch ?? []).Select(e => new
        {
            name = project!.EventName(e.EventId), e.EventId, e.Payload, e.SkippedRoot, e.TargetState, e.Effect, e.Child,
            e.Global, e.GlobalCondition, e.GlobalAttempts
        }).ToArray();
        var measure = new Continuity(pose, plan.ContactZ);
        var track = material == null ? null : new MaterialTrack(material);
        int next = 0, depth = 0;
        for (int frame = 0; frame <= plan.Frames; frame++)
        {
            if (ragdoll != null && !matched)
                matched = step?.GetUps.Length > 0 || (machine?.Matches ?? blender!.Matches).Any();
            track?.Add(pose.Model, pose.Root, frame);
            if (plan.Trace)
                trace.Add(new
                {
                    timing, markers, frame, pose.Time, pose.Clocks, pose.Crossings, request,
                    blender = blender?.Current is { } b ? new
                    {
                        b.Active, b.Weights, b.Elapsed, b.Activated, b.Deactivated, b.Updates, b.Seeks,
                        b.Frequency, b.SyncTime, b.Rates, b.Starts, b.Order, b.Nodes, blender.Inputs, blender.Cyclic
                    } : null,
                    machine = machine == null ? null : new
                    {
                        id = machine.Runtime.Current.m_stateId, state = machine.Runtime.Current.m_name,
                        machine.Runtime.PreviousId, machine.Runtime.TimeInState,
                        matches = machine.Matches.ToArray(),
                        cyclicTransitions = machine.CyclicTransitions.ToArray(),
                        active = machine.Runtime.ActiveTargets.ToArray(), ages = machine.Runtime.ActiveAges.ToArray(),
                        durations = machine.Runtime.ActiveDurations.ToArray(),
                        remaining = machine.Runtime.ActiveRemaining.ToArray(),
                        startFractions = machine.Runtime.ActiveStartFractions.ToArray(),
                        controls = machine.ActiveControls.ToArray(),
                        participants = machine.Participants.Select(p => new { name = p.Node.m_name, p.Local, p.Fraction,
                            p.AtMark, p.AllAtMarks, p.AllInScene }).ToArray(),
                        clipUpdates = step?.ClipUpdates, effectSteps = step?.EffectSteps, seeks = step?.Seeks,
                        activated = step?.Activated, deactivated = step?.Deactivated,
                        timers = step?.Timers, writes = step?.Writes ?? machine.InitialWrites,
                        machineWrites = step?.MachineWrites ?? machine.InitialMachineWrites,
                        modifierEvents = step?.ModifierEvents, expressions = step?.Expressions ?? machine.InitialExpressions,
                        enables = step?.Enables ?? machine.InitialEnables,
                        signals = step?.Signals ?? machine.InitialSignals, edges = step?.Edges,
                        speedWrites = step?.SpeedWrites ?? machine.InitialSpeedWrites,
                        dampingWrites = step?.DampingWrites ?? machine.InitialDampingWrites,
                        dampingWritesBeforeGenerate = step?.DampingWritesBeforeGenerate,
                        vectorDampingWritesBeforeGenerate = step?.VectorDampingWritesBeforeGenerate,
                        vectorDampingWrites = (step?.VectorDampingWrites ?? machine.InitialVectorDampingWrites).Select(w => new
                        {
                            w.Modifier, w.Pass, w.Variable, value = Quad(w.Value),
                            rawVector = w.RawVector is { } raw ? Quad(raw) : null,
                            errorSum = Quad(w.ErrorSum), previousError = Quad(w.PreviousError)
                        }),
                        interpolationWrites = step?.InterpolationWrites ?? machine.InitialInterpolationWrites,
                        timeStepWrites = step?.TimeStepWrites ?? machine.InitialTimeStepWrites,
                        twists = step?.Twists ?? [],
                        turns = (step?.Turns ?? []).Select(t => new { t.Modifier, t.Radians, world = Transform(t.World) }),
                        limbs = step?.Limbs ?? [],
                        looks = (step?.Looks ?? []).Select(l => new
                        {
                            l.Modifier, l.Delta, l.Tracking, l.Valid, l.Outside, l.Raised,
                            target = Quad(l.Target),
                            camera = l.Camera is { } camera ? XYZ(camera) : null
                        }),
                        feet = (step?.Feet ?? []).Select(f => new
                        {
                            f.Modifier, f.Delta, f.Offset, f.Limits, f.InputTrack, f.Result.Error, f.Result.Legs,
                            errorTranslation = XYZ(f.Result.ErrorTranslation),
                            groundRotation = new[] { f.Result.GroundRotation.X, f.Result.GroundRotation.Y,
                                f.Result.GroundRotation.Z, f.Result.GroundRotation.W },
                            supportHistory = f.Result.SupportHistory.Select(XYZ),
                            world = Transform(f.Result.World),
                            queries = f.Queries.Select(q => new
                            {
                                from = XYZ(q.Ray.From), to = XYZ(q.Ray.To), q.Ray.Filter,
                                fraction = q.Hit?.Fraction, normal = q.Hit is { } hit ? XYZ(hit.Normal) : null
                            })
                        }),
                        footWriters = (step?.FootWriters ?? []).Select(w => new
                        {
                            w.Generator, w.Modifier, w.Track,
                            legs = w.Legs.Select(l => new
                            {
                                groundPosition = new[] { l.GroundPosition.X, l.GroundPosition.Y, l.GroundPosition.Z, l.GroundPosition.W },
                                l.VerticalError, l.Hit, l.Planted
                            })
                        }),
                        finalFootTrack = step?.FinalFootTrack,
                        drives = step?.Drives ?? [], finalDrives = step?.FinalDrives,
                        contacts = step?.Contacts ?? [],
                        getUps = (step?.GetUps ?? []).Select(g => new
                        {
                            g.Modifier, g.Elapsed, g.Pending, initialAlignment = Transform(g.InitialAlignment),
                            world = Transform(g.World)
                        }),
                        randomState = words!.Space.RandomState,
                        machine.Nested, nestedUpdates = step?.NestedUpdates, nestedLifetimes = step?.NestedLifetimes,
                        destinationElapsed = step?.DestinationElapsed, destinationEchoes = step?.DestinationEchoes,
                        pending = machine.Runtime.PendingTargets.ToArray(),
                        before = Dispatch(step?.Before), initiatedOnUpdate = step?.InitiatedOnUpdate,
                        after = Dispatch(step?.After), queued = step?.Queued.Select(project!.EventName).ToArray(),
                        pendingEvents = step?.PendingEvents
                    },
                    worldFromIdentity = Transform(pose.WorldFromIdentity), extracted = Transform(pose.Extracted),
                    root = Matrix(pose.Root), model = pose.Model.Select(Matrix).ToArray()
                });
            if (frame == plan.Frames) break;
            if (ragdoll != null && samplesByRow.TryGetValue(frame + 1, out var sampleRow))
                ragdoll.Sample = sampleRow;
            if (plan.VariableFrames?.TryGetValue(frame, out var writes) == true)
                foreach (var (key, value) in writes) SkyrimProject.SetInput(words!, key, value);
            if (plan.VectorFrames?.TryGetValue(frame, out var vectors) == true)
                foreach (var (key, v) in vectors) words!.SetVector(words.IndexOf(key), new(v[0], v[1], v[2], v[3]));
            if (machine != null)
            {
                float dt = 1f / plan.Hz;
                step = machine.Step(dt, events.GetValueOrDefault(frame) ?? [],
                    plan.Agent == null ? null : dt - plan.Agent.Lag,
                    contacts: plan.Contacts?.GetValueOrDefault(frame)?.Select(c => c.Read()).ToArray(),
                    footDriver: plan.FootDriver?.GetValueOrDefault(frame)?.Select(l => l.Read()).ToArray());
                depth = Math.Max(depth, step.PeakDepth);
            }
            while (next < changes.Length && changes[next].Frame == frame)
            {
                var change = changes[next++];
                var fade = change.Fade;
                if (timing.HasValue && fade != null) fade = fade with { Timing = timing.Value };
                var owner = change.Slot == null ? player! : players[change.Slot];
                owner.Transition(clips[change.To], fade, markers, entry, change.TargetState);
                depth = Math.Max(depth, owner.ActiveTransitions);
            }
            if (plan.Controls.TryGetValue(frame, out var control) && blender == null)
            {
                if (control.Weight.HasValue) player!.SetBlendWeight(control.Weight.Value);
                if (control.Weights != null) mixer!.SetWeights(control.Weights);
                foreach (var (name, rate) in control.Rates)
                    (mixer == null ? player! : players[slots[name]]).SetRate(clips[name], rate);
            }
            if (plan.Agent is { } agent)
            {
                float dt = 1f / plan.Hz, offset = dt - agent.Lag;
                var stack = step?.Entries ?? blender?.Collect(c => caches![c], offset) ??
                    mixer?.CollectClips(c => caches![c], offset) ?? player!.Collect(c => caches![c], offset);
                var motion = tweener?.Step(stack, dt, agent.Scale, agent.Tweener!.Pitch,
                    agent.Tweener.ApplyPitch, agent.Tweener.AnimationDriven);
                object? actor = null;
                if (arbiter != null)
                {
                    if (arbitration!.Commands.TryGetValue(frame, out var change)) command = change.Read();
                    var npc = arbiter.Step(dt, actorAngles, command, motion!.Value);
                    actorAngles = npc.Angles;
                    actor = new { angles = XYZ(npc.Angles), displacement = XYZ(npc.Displacement),
                        direction = XYZ(npc.Selected.Direction), npc.Selected.Speed, angularRate = XYZ(npc.Selected.AngularRate),
                        animationVelocity = XYZ(arbiter.AnimationVelocity), arbiter.AnimationYawRate };
                }
                var r = motion?.Request ?? AnimationMovement.Request(stack.Select(e => e.Motion).ToArray(), dt, agent.Scale);
                request = new AgentRequest(r.Available, r.TotalWeight, XYZ(r.Translation), XYZ(r.Angles),
                    stack.Select(e => new { e.Clip, e.PoseWeight, e.Motion.LocalTime, e.Motion.Rate,
                        e.Motion.Weight, e.Motion.Mirrored, resolved = e.Motion.Cache != null }),
                    motion is { } m ? new { transform = Matrix(m.Transform), m.RetainMotion, m.AnimationDrivenMotion } : null, actor);
            }
            pose = (ragdoll != null || blender?.HasCyclicTransition == true) && blender != null ?
                blender.StepEvents(1f / plan.Hz, events.GetValueOrDefault(frame) ?? [], project!.EventId).Pose :
                step?.Pose ?? blender?.Step(1f / plan.Hz, control?.Parameter, control?.Weights).Pose ??
                mixer?.Step(1d / plan.Hz) ?? player!.Step(1d / plan.Hz);
            if (publish) pose = pose.Publish(rig);
            measure.Add(pose);
        }
        object Worst(Func<JointPeaks, Peak> metric, IEnumerable<int> indices)
        {
            int bone = indices.MaxBy(i => metric(measure.Bones[i]).Value);
            var peak = metric(measure.Bones[bone]);
            return new { bone = names[bone], peak.Frame, peak.Value };
        }
        var all = Enumerable.Range(0, rig.Count);
        int lowSteps = supports.Sum(i => measure.Bones[i].LowSteps);
        runs.Add(new
        {
            timing, markers, start, entry, depth, measure.Steps, lowSteps,
            lowTravelXY = lowSteps == 0 ? null : Worst(b => b.LowTravelXY, supports.Where(i => measure.Bones[i].LowSteps > 0)),
            modelStep = Worst(b => b.ModelStep, all), worldStep = Worst(b => b.WorldStep, all),
            acceleration = Worst(b => b.WorldAcceleration, all), angularSpeed = Worst(b => b.AngularSpeed, all),
            angularAcceleration = Worst(b => b.AngularAcceleration, all),
            joints = plan.Phases == 1 ? measure.Bones : null, skin = track?.Results
        });
    }
    watch.Stop();
    if (ragdoll != null && !matched) throw new InvalidDataException("No pose matcher or get-up modifier became active.");
    if (runs.Count == 0) throw new InvalidDataException("No matching marker subsets.");
    var report = new
    {
        model = livePlayback ? "HKSK blender kinematics v1; pre-IK, no controller" :
            machine == null ? "HKSK directed kinematics v2; pre-IK, no controller" :
            "HKSK machine kinematics v1; pre-IK, no controller", coverage,
        source = args[0], bankDigest = bank?.Digest, capacity, plan, changes, bindingsNotEvaluated = project?.Bindings,
        bones = names, parents = rig.Bones.Select(b => b.ParentIndex),
        clips = clips.Values.Select(c => new { c.Name, c.Duration, c.Start, c.Rate, c.Loop, c.PingPong, c.Mirrored, c.Points,
            c.FrameCount, c.RootMotion.HasMovement, embeddedReference = c.Reference != null, c.Extraction,
            spline = c.Spline != null, transformTracks = c.TrackCount, c.CropStart, c.CropEnd, c.EnforcedDuration,
            behavior = project?.Sources[c.Name].Behavior, cacheName = project?.Sources[c.Name].CacheName,
            cacheIndex = project?.Sources[c.Name].Binding.CacheIndex, denseIndex = project?.Sources[c.Name].Binding.DenseIndex,
            additive = project?.Additive.Contains(c.Name) == true }),
        simulationMs = watch.Elapsed.TotalMilliseconds, runs, trace
    };
    using var output = new FileStream(args[2], FileMode.CreateNew);
    JsonSerializer.Serialize(output, report, json);
    Console.WriteLine($"{rig.Count} bones, {runs.Count} runs x {plan.Frames} steps in {watch.Elapsed.TotalMilliseconds:F1} ms -> {args[2]}");
    Console.Error.WriteLine(coverage.scope + ". Excluded: " + string.Join(", ", coverage.excluded));
    foreach (string assumption in coverage.assumptions) Console.Error.WriteLine(assumption);
    return 0;
}
catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException
    or ArgumentException or InvalidDataException or JsonException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

// Row vectors. Translation follows the three rows of the linear transform.
static float[] XYZ(System.Numerics.Vector3 v) => [v.X, v.Y, v.Z];
static float[] Quad(System.Numerics.Vector4 v) => [v.X, v.Y, v.Z, v.W];

static float[] Matrix(System.Numerics.Matrix4x4 m) =>
    [m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33, m.M41, m.M42, m.M43];

static float[]? Transform(HKFBX.Model.BoneTransform? value) => value is { } t ?
    [t.Translation.X, t.Translation.Y, t.Translation.Z, t.Rotation.X, t.Rotation.Y, t.Rotation.Z,
        t.Rotation.W, t.Scale.X, t.Scale.Y, t.Scale.Z] : null;

internal sealed record Scenario(string Initial, int Frames, Change[] Changes, int Hz = 30,
    int Phases = 1, bool Trace = false, int? Capacity = null, string? Cache = null,
    string? Behavior = null, string? Machine = null, float? ContactZ = null)
{
    public Timing[] Compare { get; init; } = [];
    public bool ScanMarkers { get; init; }
    public int DestinationPhases { get; init; } = 1;
    public Blender? Blend { get; init; }
    public MixPlan? Mix { get; init; }
    public bool Subtree { get; init; }
    public int? IsolateStateGenerator { get; init; }
    public bool? SynchronizedSymbols { get; init; }
    public Dictionary<int, string[]>? Events { get; init; }
    public Dictionary<int, BodyInput>? Ragdoll { get; init; }
    public Dictionary<int, ContactInput[]>? Contacts { get; init; }
    public float? FootPlaneZ { get; init; }
    public float[]? FootCloneScratch { get; init; }
    public Dictionary<int, FootDriverInput[]>? FootDriver { get; init; }
    public uint? RandomState { get; init; }
    public string? SpeedCache { get; init; }
    public bool PassThroughSpeed { get; init; }
    public Dictionary<int, Dictionary<string, double>>? VariableFrames { get; init; }
    public Dictionary<int, Dictionary<string, float[]>>? VectorFrames { get; init; }
    public Dictionary<string, double> Variables { get; init; } = [];
    public bool? NativeClocks { get; init; }
    public double? InitialTime { get; init; }
    public AgentPlan? Agent { get; init; }
    public bool RequireFullGraph { get; init; }
    public Dictionary<int, Control> Controls { get; init; } = [];
    public Surface? Skin { get; init; }
    public string[] Supports { get; init; } = [];
    public Dictionary<string, Input> Inputs { get; init; } = [];
}
internal readonly record struct FootDriverInput([property: JsonRequired] float[] GroundPosition,
    [property: JsonRequired] float VerticalError, [property: JsonRequired] bool Hit, [property: JsonRequired] bool Planted)
{
    public LegFeedback Read() => GroundPosition is [var x, var y, var z, var w] && GroundPosition.All(float.IsFinite)
        && float.IsFinite(VerticalError) ? new(new(x, y, z, w), VerticalError, Hit, Planted)
        : throw new InvalidDataException("Expected four finite groundPosition components and a finite verticalError.");
}
internal readonly record struct ContactInput([property: JsonRequired] int A, [property: JsonRequired] int B,
    [property: JsonRequired] float Distance)
{
    public RagdollContact Read() => new(A, B, Distance);
}
internal sealed record BodyInput(Dictionary<int, float[]> Positions, Dictionary<int, float[]> Velocities)
{
    public RagdollSample Read()
    {
        static System.Numerics.Vector3 Vector(float[] a) => a is [var x, var y, var z] && a.All(float.IsFinite)
            ? new(x, y, z) : throw new InvalidDataException("Expected finite ragdoll XYZ triples.");
        if (Positions == null || Velocities == null)
            throw new InvalidDataException("Each ragdoll sample needs positions and velocities by bone index.");
        return new(Positions.ToDictionary(p => p.Key, p => Vector(p.Value)),
            Velocities.ToDictionary(p => p.Key, p => Vector(p.Value)));
    }
}
internal sealed record Change(int Frame, string To, string? Effect = null, Fade? Fade = null, bool Cut = false,
    int? TargetState = null, string? Slot = null);
internal sealed record Input(double? Start = null, double? Rate = null, SyncPoint[]? Points = null,
    string[]? Detect = null, bool DetectSkin = false);
internal sealed record Blender(string Other, double Weight, Timing Timing = Timing.Independent, int Master = -1);
internal sealed record AgentPlan(float Scale = 1, float Lag = 0, TweenerPlan? Tweener = null);
internal sealed record TweenerPlan(float? Pitch = null, bool ApplyPitch = true, bool AnimationDriven = true,
    ArbiterPlan? Arbiter = null);
internal sealed record ArbiterPlan(float[]? InitialAngles = null)
{
    public Dictionary<int, HandlerPlan> Commands { get; init; } = [];
    public System.Numerics.Vector3 Angles() => HandlerPlan.Vector(InitialAngles);
}
internal sealed record HandlerPlan(float[]? Direction = null, float Speed = 0, float[]? AngularRate = null)
{
    public static System.Numerics.Vector3 Vector(float[]? v) => v switch
    {
        null => default,
        [var x, var y, var z] => new(x, y, z),
        _ => throw new InvalidDataException("Expected three arbiter components.")
    };
    public MovementCommand Read() => new(Vector(Direction), Speed, Vector(AngularRate));
}
internal sealed record AgentRequest(bool Available, float TotalWeight, float[] Xyz, float[] Angles, object Entries,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? Tweener,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? Actor);
internal sealed record LiveBlender(int Flags, float Parameter = 0, int Master = -1, float Minimum = -1, float Maximum = 1);
internal sealed record MixPlan(MixItem[] Children, float ReferenceThreshold = 0, bool SubtractLast = false,
    LiveBlender? Live = null)
{
    public IEnumerable<MixItem> Leaves() => Children.SelectMany(c => c.Group?.Leaves() ?? [c]);
}
internal sealed record MixItem(string Clip, float Weight, float WorldWeight = 1, float[]? Mask = null,
    bool Additive = false, MixPlan? Group = null);
internal sealed record Control(double? Weight = null)
{
    public float? Parameter { get; init; }
    public float[]? Weights { get; init; }
    public Dictionary<string, double> Rates { get; init; } = [];
}
