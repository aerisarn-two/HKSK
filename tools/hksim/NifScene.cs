using HKSK.Engine;
using HKSK.Havok;
using HKSK.Simulation;
using HKX2;
using NIFSharp;

[Flags]
internal enum NifControllerFlags : ushort
{
    Loop = 0, Clamp = 2 << 1, CycleMask = 3 << 1, Active = 1 << 3, ManagerControlled = 1 << 5, ComputeTime = 1 << 6
}

/// <summary>Bind the project and controller manager attached to one SE scene root.</summary>
internal sealed record NifScene(string Project, int? Manager, NifScene.Entry[] Controllers)
{
    internal NifBoolTarget[] BoolTargets { get; init; } = [];
    internal NifShaderTarget[] ShaderTargets { get; init; } = [];
    internal NifScalarTarget[] ScalarTargets { get; init; } = [];
    internal NifEmitter[] Emitters { get; init; } = [];
    internal NifHierarchy? Hierarchy { get; init; }
    internal NifModel? TransformModel { get; init; }
    internal NifControllerFlags ManagerFlags { get; init; }
    internal sealed record Entry(int Block, string Name, SequenceReplay.Controller Data)
    {
        internal NifFloat[] Floats { get; init; } = [];
        internal NifBool[] Bools { get; init; } = [];
        internal NifPoint[] Points { get; init; } = [];
    }
    private static readonly Lazy<NifXmlDatabase> Schema = new(NifXmlDatabase.LoadEmbedded);
    private enum Cycle : uint { Loop, Reverse, Clamp }

    internal static NifScene Load(string path, SequenceReplay.Plan plan) =>
        Read(NifModel.Load(path, Schema.Value), floats: plan.SampleFloats || plan.BlendFloats,
            bools: plan.BlendBools, writes: plan.WriteBools, points: plan.BlendPoints, shaders: plan.WriteShaders,
            visits: plan.SceneVisits, transforms: plan.WriteTransforms, scalars: plan.WriteScalars,
            emitters: plan.ParticleFrames != null);

    internal NifTransformWrites? CreateTransforms()
    {
        if (TransformModel is not { } model || Manager == null) return null;
        var root = model.GetRefArray(model.Footer, "Roots").Single();
        NifItem? multi = null;
        for (var c = model.GetRef(root, "Controller"); c != null; c = model.GetRef(c, "Next Controller"))
            if (c.Name == "NiMultiTargetTransformController")
            {
                if (multi != null) throw new NotSupportedException("Multiple root transform controllers.");
                multi = c;
            }
        if (multi != null) return new(model, this, multi);
        if (Controllers.Any(e => model.FindItem(model.Blocks[e.Block], "Controlled Blocks")?.Children
            .Any(s => model.GetString(s, "Controller Type") == "NiTransformController") == true))
            throw new NotSupportedException("Missing root transform controller.");
        return null;
    }

    private static NifScene Read(NifModel model, bool floats = false, bool bools = false, bool writes = false,
        bool points = false, bool shaders = false, bool visits = false, bool transforms = false, bool scalars = false,
        bool emitters = false)
    {
        if (model.Version != 0x14020007 || model.BSVersion is not (83 or 100))
            throw new NotSupportedException($"Expected a Skyrim NIF, got {model.Version:X8}/{model.BSVersion}.");
        var root = model.GetRefArray(model.Footer, "Roots").Single();
        var extra = model.GetRefArray(root, "Extra Data List").SingleOrDefault(b => b.Name == "BSBehaviorGraphExtraData")
            ?? throw new InvalidDataException("No behavior project on the scene root.");
        string project = model.GetString(extra, "Behaviour Graph File");
        if (string.IsNullOrWhiteSpace(project)) throw new InvalidDataException("Empty behavior project path.");
        // EEB7A0 follows the controller chain, not every manager in the file.
        HashSet<NifItem> seen = [];
        var manager = model.GetRef(root, "Controller");
        while (manager != null && !model.BlockInherits(manager, "NiControllerManager"))
        {
            if (!seen.Add(manager)) throw new InvalidDataException("Cyclic NiTimeController chain.");
            manager = model.GetRef(manager, "Next Controller");
        }
        if (manager == null) return new(project, null, []);

        float Number(NifItem block, string field) => model.FindItem(block, field)?.Value.ToFloat()
            ?? throw new InvalidDataException($"Missing {block.Name}.{field}.");
        List<Entry> controllers = [];
        HashSet<NifItem> linked = [];
        foreach (var sequence in model.GetRefArray(manager, "Controller Sequences"))
        {
            if (!linked.Add(sequence)) continue;
            if (!model.BlockInherits(sequence, "NiControllerSequence") || model.GetRef(sequence, "Manager") != manager)
                throw new InvalidDataException($"Invalid controller sequence at block {model.IndexOf(sequence)}.");
            var cycle = (Cycle)model.GetUInt(sequence, "Cycle Type");
            if (!Enum.IsDefined(cycle)) throw new InvalidDataException($"Unknown cycle type {cycle}.");
            var keys = model.GetRef(sequence, "Text Keys");
            SequenceTextKey[] text = keys == null ? [] : model.FindItem(keys, "Text Keys")?.Children
                .Select(k => new SequenceTextKey(Number(k, "Time"), model.GetString(k, "Value"))).ToArray()
                ?? throw new InvalidDataException("Missing NiTextKeyExtraData array.");
            controllers.Add(new(model.IndexOf(sequence), model.GetName(sequence),
                new(Number(sequence, "Stop Time"), Number(sequence, "Start Time"),
                    Number(sequence, "Frequency"), cycle == Cycle.Loop, text))
                {
                    Floats = floats || shaders || scalars ? NifFloat.Read(model, sequence) : [],
                    Bools = bools || writes || emitters ? NifBool.Read(model, sequence) : [],
                    Points = points || shaders ? NifPoint.Read(model, sequence) : []
                });
        }
        var hierarchy = visits ? new NifHierarchy(model) : null;
        var scheduled = hierarchy?.Attached();
        return new(project, model.IndexOf(manager), [.. controllers])
        {
            Hierarchy = hierarchy,
            Emitters = emitters && scheduled != null ? NifEmitter.Read(model, controllers, scheduled).ToArray() : [],
            TransformModel = transforms ? model : null,
            ManagerFlags = (NifControllerFlags)checked((ushort)model.GetUInt(manager, "Flags")),
            BoolTargets = writes ? NifBoolTarget.Read(model, controllers.SelectMany(c => c.Bools)
                .Where(b => scheduled == null || scheduled.Contains(b.Controller))).ToArray() : [],
            ScalarTargets = scalars ? NifScalarTarget.Read(model, controllers.SelectMany(c => c.Floats)
                .Where(b => scheduled == null || scheduled.Contains(b.Controller))).ToArray() : [],
            ShaderTargets = shaders ? NifShaderTarget.Read(model, controllers, scheduled).ToArray() : []
        };
    }

    internal object Play(string meshes, SequenceReplay.Plan plan, SequenceReplay.Summary? summary = null)
    {
        if (plan.Controllers != null) throw new InvalidDataException("The NIF supplies the controllers.");
        return SequenceReplay.Run(ProjectPath(meshes), plan, this, summary);
    }

    private string ProjectPath(string meshes) => HavokPath.ResolveGraphResource(meshes, Project)
        ?? throw new FileNotFoundException($"Missing project: {Project}.");

    // Visit even dormant saved generators. Each starts with a fresh scene,
    // so the native comparison needs no synthetic parent state or event pump.
    private object Sample(string meshes)
    {
        var file = HavokFile.Load(ProjectPath(meshes));
        var project = new SkyrimProject(new ProjectFile(file, file.First<hkbProjectData>()
            ?? throw new InvalidDataException("Expected an object project.")));
        var editor = project.Editor;
        var names = editor.Strings.m_eventNames;
        List<object> probes = [];
        foreach (var node in editor.Reachable().OfType<BGSGamebryoSequenceGenerator>())
        {
            var scene = new SequenceScene(Controllers.Select(c => c.Data.Create(c.Name)), names);
            var words = Variables.Of(editor.Graph);
            SequenceBinding? binding = null;
            var player = BlenderPlayer.FromGenerator(node, words, _ => throw new InvalidOperationException(),
                characterRig: project.Rig, sequences: new((name, dt) => binding = scene.Open(name, dt)));
            List<object> steps = [];
            void Step(float delta, float percent)
            {
                // fPercent is the member path; the bound word has a graph-specific name.
                foreach (int index in player.Bindings!.Indices) words.Set(index, percent);
                var frame = player.Step(delta);
                var state = player.Sequences.Single();
                var clock = scene.Find(state.Name)?.Clock;
                steps.Add(new { delta, percent = player.Inputs.Parameter, state.Time, state.Bound, clock,
                    events = frame.Pose.Crossings.Select(c => new { id = editor.EventIndex(c.Event), c.Payload }).ToArray() });
            }
            Step(1f / 30, -.25f);
            float period = binding == null ? 1 : (binding.End - binding.Start) / binding.Frequency;
            Step(period * .25f, .25f);
            Step(period * .5f, .75f);
            Step(period * .25f, 1.25f);
            Step(period * 1.5f, .5f);
            probes.Add(new { name = node.m_pSequence, mode = node.m_eBlendModeFunction, steps,
                resolved = binding?.Keys.Select(k => new { k.Time, id = editor.EventIndex(k.Event), k.Payload }).ToArray() ?? [] });
        }
        return new { names, controllers = Controllers, probes };
    }

    internal static IEnumerable<(string Path, byte[] Bytes)> Scenes(string directory)
    {
        foreach (string path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                     .Where(p => p.EndsWith(".nif", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.AsSpan().IndexOf("BSBehaviorGraphExtraData"u8) >= 0 &&
                bytes.AsSpan().IndexOf("NiControllerManager"u8) >= 0)
                yield return (Path.GetRelativePath(directory, path), bytes);
        }
    }

    internal static IEnumerable<object> FloatProbes(string directory)
    {
        // The shipped scenes have no step floats and very few TBC curves.
        // Include asymmetric, nonuniform controls independent of the corpus.
        SequenceFloatKey[] control = [new(.25f, -.3f, Tension: .25f, Bias: .125f, Continuity: -.5f),
            new(.375f, .4f, Tension: -.5f, Bias: -.3f, Continuity: .2f), new(1, .9f), new(2, -.8f)];
        foreach (var mode in Enum.GetValues<SequenceFloatMode>())
            yield return new NifFloat(-1, -1, "", float.MinValue, mode, mode == SequenceFloatMode.Pose ? [] : control)
                .Probe("<control>", -1, 0, 2);
        foreach (var (relative, bytes) in Scenes(directory))
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var scene = Read(NifModel.Load(stream, Schema.Value), floats: true);
            foreach (var entry in scene.Controllers)
                foreach (var block in entry.Floats)
                    yield return block.Probe(relative, entry.Block, entry.Data.Start, entry.Data.End);
        }
    }

    internal static IEnumerable<object> BoolProbes(string directory)
    {
        SequenceBoolKey[] pulse = [new(0, false), new(.25f, true), new(.5f, false), new(1, false)];
        foreach (var mode in Enum.GetValues<SequenceBoolMode>())
            foreach (SequenceBoolKey[] keys in new SequenceBoolKey[][] { [], [new(.5f, true)], pulse,
                         [new(.25f, false), new(.25f, true), new(.5f, false)] })
                yield return new NifBool(-1, -1, null, 0, mode, null, keys).Probe("<control>", -1, 0, 1);
        foreach (var (relative, bytes) in Scenes(directory))
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var scene = Read(NifModel.Load(stream, Schema.Value), bools: true);
            foreach (var entry in scene.Controllers)
                foreach (var block in entry.Bools)
                    yield return block.Probe(relative, entry.Block, entry.Data.Start, entry.Data.End);
        }
    }

    internal static IEnumerable<object> TransformProbes(string directory, bool paths)
    {
        foreach (var control in paths ? NifTransform.PathControls() : NifTransform.Controls()) yield return control;
        foreach (var (relative, bytes) in Scenes(directory))
        {
            if (paths && bytes.AsSpan().IndexOf("NiPathInterpolator"u8) < 0) continue;
            using var stream = new MemoryStream(bytes, writable: false);
            var model = NifModel.Load(stream, Schema.Value);
            foreach (var entry in Read(model).Controllers)
            {
                var slots = model.FindItem(model.Blocks[entry.Block], "Controlled Blocks")
                    ?? throw new InvalidDataException("Missing controlled blocks.");
                foreach (var slot in slots.Children)
                    if (model.GetRef(slot, "Interpolator") is { } source &&
                        source.Name == (paths ? "NiPathInterpolator" : "NiTransformInterpolator"))
                    {
                        var reader = new NifTransform(model, source);
                        yield return paths ? reader.PathProbe(relative, entry) : reader.Probe(relative, entry);
                    }
            }
        }
    }

    internal static IEnumerable<object> VisitProbes(string directory)
    {
        foreach (var (relative, bytes) in Scenes(directory))
        {
            using var stream = new MemoryStream(bytes, writable: false);
            yield return new NifHierarchy(NifModel.Load(stream, Schema.Value)).Probe(relative);
        }
    }

    internal static IEnumerable<object> PointProbes(string directory)
    {
        SequencePointKey[] control = [
            new(.25f, new(-.7f, .8f, .125f), Backward: new(.2f, -.3f, 4), Bias: .25f),
            new(.375f, new(.2f, .1f, 2), new(1, .2f, .3f), Tension: .3f, Continuity: -.7f),
            new(1, new(1.7f, -.1f, 6), Bias: -.3f), new(2, new(-3, 5, 1), Backward: new(.125f, -.5f, 3))];
        foreach (var mode in Enum.GetValues<SequenceFloatMode>())
            yield return new NifPoint(-1, -1, null, 0, new(float.MinValue), mode,
                mode == SequenceFloatMode.Pose ? [] : control).Probe("<control>", -1, 0, 2);
        foreach (var (relative, bytes) in Scenes(directory))
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var scene = Read(NifModel.Load(stream, Schema.Value), points: true);
            foreach (var entry in scene.Controllers)
                foreach (var block in entry.Points)
                    yield return block.Probe(relative, entry.Block, entry.Data.Start, entry.Data.End);
        }
    }

    internal enum ProbeStage { Controllers, Managers, Locals, Worlds, Bounds, Scalars, Emitters, Volumes, Updates, Particles, Moving, Budgets, Lighting }

    // Stream one independent scene at a time; large managers can have hundreds
    // of controllers and a single failing asset must not erase the other rows.
    internal static IEnumerable<object> ControllerProbes(string meshes, string directory, ProbeStage stage)
    {
        bool transforms = stage >= ProbeStage.Locals;
        // Independent context timestamps, including a hold, a seek and
        // a jump well past the end of most controllers.
        float[]? times = stage >= ProbeStage.Managers ? Enumerable.Range(0, 30).Select(i => i switch
        {
            7 => .25f, 8 => .25f, 9 => -.125f, 18 => 35.5f, _ => (i + 1) / 24f
        }).ToArray() : null;
        uint[]? counters = stage >= ProbeStage.Worlds ? Enumerable.Range(0, 30).Select(i => i switch
        {
            7 or 8 => 6u, 9 => 3u, 18 => uint.MaxValue, 19 => 1u, 20 => 0u, _ => (uint)i
        }).ToArray() : null;
        var random = new Random(0x4127);
        var plan = new SequenceReplay.Plan(30, WriteBools: true, WriteShaders: true, SceneVisits: true, SceneTimes: times,
            ParticleUpdates: stage >= ProbeStage.Updates,
            ParticleLife: stage >= ProbeStage.Particles,
            Wind: stage >= ProbeStage.Particles ? Enumerable.Range(0, 30)
                .Select(i => new SequenceWind(i % 6 * .16f, (i - 14) * .29f)).ToArray() : null,
            ParticleLighting: stage == ProbeStage.Lighting,
            ParticleContexts: stage >= ProbeStage.Budgets ? Enumerable.Range(0, 30).Select(i =>
                new SequenceReplay.ParticleContext(new((i % 7) * .046f, i % 9 == 4),
                    i % 6 == 2 ? null : i % 6 == 3 ? 0u : i % 6 == 1 ? 8u : 750u,
                    i % 6 == 5 ? 900u : 0u)).ToArray() : null,
            ParentWorlds: stage >= ProbeStage.Moving ? Enumerable.Range(0, 30).Select(i =>
            {
                var (s, c) = MathF.SinCos(i * .037f);
                return new float[] { c, -s, 0, s, c, 0, 0, 0, 1, i * .45f, i * i * -.021f, i % 4, .9f + .01f * i };
            }).ToArray() : null,
            SceneSeed: stage >= ProbeStage.Particles ? 0x85e2a41fu : null,
            VolumeDraws: stage >= ProbeStage.Volumes ? Enumerable.Range(0, 65536).Select(_ => random.Next(32768)).ToArray() : null,
            WriteTransforms: transforms, WorldCounters: counters, WriteBounds: stage >= ProbeStage.Bounds,
            WriteScalars: stage >= ProbeStage.Scalars, ParticleFrames: stage >= ProbeStage.Emitters ?
                Enumerable.Range(0, 30).Select(i => new SequenceParticleFrame(i / 30f,
                    i is 11 or 12 ? .625f : 1, i is 12 or 13 ? .625f : 1,
                    RateScratch: i % 2 == 0 ? 0 : 13.25f)).ToArray() : null);
        foreach (var (relative, bytes) in Scenes(directory))
        {
            object? report = null;
            string? error = null;
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var scene = Read(NifModel.Load(stream, Schema.Value), writes: true, shaders: true, visits: true,
                    transforms: transforms, scalars: plan.WriteScalars, emitters: plan.ParticleFrames != null);
                report = scene.Play(meshes, plan);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException
                or ArgumentException or InvalidDataException)
            {
                error = ex.Message;
            }
            yield return new { path = relative, report, error };
        }
    }

    internal static object Probe(string meshes, string directory, bool isolate)
    {
        const int frames = 30;
        List<object> scenes = [];
        int complete = 0;
        foreach (var (relative, bytes) in Scenes(directory))
        {
            NifScene? scene = null;
            object? samples = null;
            SequenceReplay.Summary summary = new();
            string? error = null;
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                scene = Read(NifModel.Load(stream, Schema.Value));
                if (isolate) samples = scene.Sample(meshes);
                else scene.Play(meshes, new(frames), summary);
                complete++;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException
                or ArgumentException or InvalidDataException)
            {
                error = ex.Message;
            }
            if (isolate)
            {
                scenes.Add(new { path = relative, scene?.Project, samples, error });
                continue;
            }
            scenes.Add(new { path = relative, scene?.Project, scene?.Manager,
                controllers = scene?.Controllers.Length, keys = scene?.Controllers.Sum(c => c.Data.Keys!.Length),
                summary, error });
        }
        if (scenes.Count == 0) throw new InvalidDataException("No NIFs with behavior and manager blocks found.");
        if (isolate) return new { scope = "Isolated saved sequence nodes with NIF inputs", fullGraph = false, complete, scenes };
        return new { scope = "SE NIF controller clocks, text keys and object graph startup; no target interpolation",
            fullGraph = false, nativeComparison = false, frames, hz = 30, complete, scenes };
    }
}
