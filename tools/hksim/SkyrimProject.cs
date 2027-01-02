using HKFBX.Model;
using HKSK.Behavior;
using HKSK.Cache;
using HKSK.Engine;
using HKSK.Fbx;
using HKSK.Havok;
using HKSK.Model;
using HKSK.Simulation;
using HKX2;

internal sealed class SkyrimProject
{
    private readonly AnimationDataProject? animationData;
    private readonly CharacterFile character;
    private readonly BehaviorGraph files;
    private readonly string stem;
    private readonly string folder;
    private readonly GraphEditor graph;
    private readonly Dictionary<hkbBehaviorGraph, string> behaviorNames = new(ReferenceEqualityComparer.Instance);
    private readonly IHavokObject[] nodes;
    private BehaviorLinks? links;
    private BoneMirror? mirror;
    public Skeleton Rig { get; }
    public List<string> Bindings { get; } = [];
    public HashSet<string> Additive { get; } = [];
    public Dictionary<string, (string Behavior, string CacheName, MovementBinding Binding)> Sources { get; } = [];
    internal Dictionary<string, hkbClipGenerator>? TraceControls { get; init; }
    public TransitionEvents DefaultEvents { get; }
    internal GraphEditor Editor => graph;
    private readonly Dictionary<string, float> values = [];
    private readonly HashSet<string> used = [];
    private bool resolve;

    private static ActorProject Open(string path, string cache)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        var data = AnimationDataFile.Load(cache).Projects.Single(p =>
            p.Stem.Equals(stem, StringComparison.OrdinalIgnoreCase));
        return ActorProject.Open(data, projectHkx: Path.GetFullPath(path));
    }

    public SkyrimProject(string path, string cache, string? behavior) : this(Open(path,cache),behavior) { }

    public SkyrimProject(ActorProject actor, string? behavior = null)
    {
        animationData = actor.Data;
        files = actor.Graph;
        stem = actor.Name;
        folder = actor.Folder ?? throw new InvalidDataException("Missing project file.");
        DefaultEvents = (TransitionEvents)actor.ProjectFile!.Data.m_defaultEventMode;
        character = actor.Character ?? throw new InvalidDataException("Missing character.");
        Rig = HavokFile.ReadSkeleton(Resolve(character.RigName));
        var selected = (behavior == null ? files.RootFile : files.Files.SingleOrDefault(b =>
            Path.GetFileName(b.File.Path).Equals(behavior, StringComparison.OrdinalIgnoreCase))) ??
            throw new InvalidDataException($"Behavior {behavior} is not loaded by {stem}. Loaded files: " +
                string.Join(", ", files.Files.Select(b => Path.GetFileName(b.File.Path))));
        graph = new GraphEditor(selected.File);
        foreach (var behaviorFile in files.Files)
            if (behaviorFile.File.First<hkbBehaviorGraph>() is { } owner)
                behaviorNames.Add(owner, Path.GetFileName(behaviorFile.File.Path));
        nodes = graph.Reachable().ToArray();
    }

    // Object projects do not have a clip/movement block. Follow the actual
    // project -> character -> graph links even for duplicate project stems.
    internal SkyrimProject(ProjectFile file)
    {
        stem = Path.GetFileNameWithoutExtension(file.File.Path);
        folder = file.Folder;
        DefaultEvents = (TransitionEvents)file.Data.m_defaultEventMode;
        if (file.CharacterFiles.Count != 1)
            throw new NotSupportedException($"Expected one character, found {file.CharacterFiles.Count}.");
        string Resource(string stored) =>
            HavokPath.ResolveGraphResource(folder, stored) ?? throw new FileNotFoundException(stored);
        character = CharacterFile.Load(Resource(file.CharacterFiles[0]));
        Rig = HavokFile.ReadSkeleton(Resource(character.RigName));
        var behavior = BehaviorFile.Load(Resource(character.BehaviorFilename));
        graph = new(behavior.File);
        files = BehaviorGraph.Read([behavior], character.BehaviorFilename);
        behaviorNames.Add(graph.Graph, Path.GetFileName(behavior.File.Path));
        nodes = graph.Reachable().ToArray();
    }

    private string Resolve(string stored) =>
        HavokPath.Resolve(folder, stored) ?? throw new FileNotFoundException(stored);

    public int Capacity(string machine) =>
        nodes.OfType<hkbStateMachine>().Single(m => m.m_name == machine).m_maxSimultaneousTransitions;

    public int EventId(string name)
    {
        int id = links?.EventId(name) ?? graph.EventIndex(name);
        return id >= 0 ? id : throw new InvalidDataException($"Unknown graph event: {name}");
    }

    public string EventName(int id) => links != null ? links.EventName(id) : (uint)id < graph.Strings.m_eventNames.Count ?
        graph.Strings.m_eventNames[id] : throw new InvalidDataException($"Invalid event ID: {id}");

    public RagdollInput Ragdoll(RagdollSample initial)
    {
        if (character.Data.m_scale != 1 || string.IsNullOrEmpty(character.RagdollName))
            throw new NotSupportedException("Pose matching requires unit character scale and a ragdoll file.");
        var file = HavokFile.Load(Resolve(character.RagdollName));
        var skeleton = file.All<hkaRagdollInstance>().Single().m_skeleton ??
            throw new InvalidDataException("Missing ragdoll skeleton.");
        var mapping = file.All<hkaSkeletonMapper>().Select(m => m.m_mapping).Single(m =>
            ReferenceEquals(m.m_skeletonB, skeleton) && m.m_skeletonA != null &&
            m.m_skeletonA.m_bones.Select(b => b.m_name).SequenceEqual(Rig.Bones.Select(b => b.Name)));
        var up = character.Data.m_modelUpMS;
        return new(new(mapping), new(up.X, up.Y, up.Z), initial);
    }

    public static void SetInput(Variables words, string name, double value)
    {
        int index = words.IndexOf(name);
        if (index < 0) throw new InvalidDataException($"Unknown graph input: {name}.");
        var type = words.TypeOf(index);
        if (type == VariableType.VARIABLE_TYPE_REAL && float.IsFinite((float)value))
            words.Set(index, (float)value);
        else if (type is >= VariableType.VARIABLE_TYPE_BOOL and <= VariableType.VARIABLE_TYPE_INT32 &&
                 value is >= int.MinValue and <= int.MaxValue && value == Math.Truncate(value))
            words.Set(index, (int)value);
        else throw new InvalidDataException($"Invalid graph input {name} ({type}): {value}.");
    }

    private Variables InitialWords(Dictionary<string, double> initial)
    {
        var variables = Variables.Of(graph.Graph);
        foreach (var (key, value) in initial) SetInput(variables, key, value);
        return variables;
    }

    private MotionClip DirectClip(hkbClipGenerator g, Dictionary<string, MotionClip> clips, bool liveInputs = false)
    {
        RequirePaths(g, liveInputs ? ["playbackSpeed", "startTime", "userControlledTimeFraction"] : []);
        var clip = Read(g, liveInputs);
        if (Additive.Contains(clip.Name) && !(liveInputs && clip.Additive))
            throw new NotSupportedException($"Additive clip without base: {g.m_name}.");
        clips.Add(clip.Name, clip);
        TraceControls?.Add(clip.Name, g);
        return clip;
    }

    public (MachinePlayer Player, Variables Words) Machine(string? name, Dictionary<string, double> initial,
        Dictionary<string, MotionClip> clips, uint? randomState = null, string? speedCache = null,
        bool passThroughSpeed = false, RagdollInput? ragdoll = null, Func<FootRay, FootRayHit?>? castFootRay = null,
        int? isolateStateGenerator = null, GraphActivation activation = GraphActivation.Havok,
        float[]? footCloneScratch = null, LimbScene? limbScene = null, SequenceService? sequences = null,
        TransitionEvents? defaultEvents = null, RangeInputs? rangeCloneScratch = null,
        bool? synchronizedSymbols = null, Func<BSSynchronizedClipGenerator, SynchronizedScene?>? scene = null,
        BoneTransform? characterWorld = null)
    {
        var machine = name == null ? graph.Graph.m_rootGenerator as hkbStateMachine ??
            throw new NotSupportedException("Expected a root state machine.") :
            nodes.OfType<hkbStateMachine>().Single(m => m.m_name == name);
        if (isolateStateGenerator is int id)
        {
            var state = machine.m_states.SingleOrDefault(s => s.m_stateId == id);
            if (state?.m_generator == null || !state.m_enable || state.m_generator is BSiStateTaggingGenerator)
                throw new InvalidDataException($"Expected an enabled, untagged generator on {name}/{id}.");
            // A one-state host supplies the usual machine clock traversal.
            // Do not edit the saved parent or import its policy or callbacks.
            machine = new hkbStateMachine
            {
                m_name = $"Isolated:{name}", m_startStateId = id, m_syncVariableIndex = -1,
                m_maxSimultaneousTransitions = 1, m_eventToSendWhenStateOrTransitionChanges = new() { m_id = -1 },
                m_returnToPreviousStateEventId = -1, m_randomTransitionEventId = -1,
                m_transitionToNextHigherStateEventId = -1, m_transitionToNextLowerStateEventId = -1,
                m_states = [new() { m_stateId = id, m_name = state.m_name, m_enable = true, m_generator = state.m_generator }]
            };
        }
        if (HavokVisitor.Visit(machine).Any(s => s.Node is hkbBehaviorReferenceGenerator))
        {
            if (isolateStateGenerator != null)
                throw new NotSupportedException("An isolated state generator must be local to its behavior file.");
            links = new(graph.Graph, path => files.Resolve(path)?.File.First<hkbBehaviorGraph>());
        }
        var variables = links?.Words ?? Variables.Of(graph.Graph);
        foreach (var (key, value) in initial) SetInput(variables, key, value);
        variables.Space.RandomState = randomState;
        SpeedProjectBlock? speeds = speedCache != null ? SpeedDataFile.Load(speedCache).Block(stem) ?? new()
            : passThroughSpeed ? new() : null;
        int? bones = ragdoll?.Mapper.TargetCount;
        int[]? bodyMap = null;
        bool listeners = links?.HasContactListeners ?? nodes.Any(n => n is BSRagdollContactListenerModifier);
        if (listeners || bones == null && nodes.Any(n => n is hkbKeyframeBonesModifier or hkbRigidBodyRagdollControlsModifier
                or hkbPoweredRagdollControlsModifier))
        {
            string path = character.RagdollName;
            if (string.IsNullOrEmpty(path)) bones = 0;
            else if (HavokPath.Resolve(folder, path) is { } file)
            {
                var instance = HavokFile.Load(file).All<hkaRagdollInstance>().SingleOrDefault();
                bones = instance?.m_skeleton?.m_bones.Count ?? 0;
                if (listeners && instance != null)
                {
                    // Resolve pointer identity, including repeated body slots.
                    var slots = new Dictionary<hkpRigidBody, int>(ReferenceEqualityComparer.Instance);
                    var ids = instance.m_rigidBodies.Select((body, index) =>
                    {
                        if (body == null) return -1;
                        slots.TryAdd(body, index);
                        return slots[body];
                    }).ToArray();
                    bodyMap = instance.m_boneToRigidBodyMap.Select(i => i < 0 ? -1 :
                        i < ids.Length ? ids[i] : throw new InvalidDataException($"Invalid ragdoll body {i}.")).ToArray();
                }
            }
        }
        if (footCloneScratch != null && (footCloneScratch.Length != 4 || !footCloneScratch.All(float.IsFinite)))
            throw new InvalidDataException("Expected four finite footCloneScratch components.");
        var upAxis = character.Data.m_modelUpMS;
        return (new(machine, variables, g => DirectClip(g, clips), EventId, defaultEvents ?? DefaultEvents,
            g => DirectClip(g, clips, liveInputs: true), Properties.Of(character.Data),
            speeds: speeds, ragdoll: ragdoll, ragdollBoneCount: bones, ragdollBodyMap: bodyMap,
            castFootRay: castFootRay, footAxes: FootAxes.FromCharacter(character.Data), links: links,
            modelUp: new(upAxis.X, upAxis.Y, upAxis.Z), activation: activation,
            footCloneScratch: footCloneScratch == null ? null : _ => new(footCloneScratch), limbScene: limbScene,
            characterRig: Rig, sequences: sequences, synchronized: synchronizedSymbols is bool mapped ?
                Synchronize(mapped, clips, scene, characterWorld) : null,
            rangeCloneScratch: rangeCloneScratch is { } scratch ? _ => scratch : null), variables);
    }

    public Fade Effect(string name)
    {
        var effects = nodes.OfType<hkbBlendingTransitionEffect>().Where(e => e.m_name == name).ToArray();
        if (effects.Any(e => e.m_variableBindingSet?.m_bindings.Count > 0))
            throw new NotSupportedException($"Provide a resolved effect for bound transition {name}.");
        return effects.Select(Fade.FromEffect).Distinct().Single();
    }

    public (BlenderPlayer Player, Variables Words) LiveSubtree(string name, Dictionary<string, double> initial,
        Dictionary<string, MotionClip> clips, RagdollInput? ragdoll = null)
    {
        var root = nodes.OfType<hkbGenerator>().Single(b =>
            b is hkbBlenderGenerator or hkbManualSelectorGenerator or BSCyclicBlendTransitionGenerator or BSBoneSwitchGenerator
                or hkbReferencePoseGenerator &&
            b.m_name == name);
        var variables = InitialWords(initial);
        var player = BlenderPlayer.FromGenerator(root, variables, g => DirectClip(g, clips, liveInputs: true),
            ragdoll, Properties.Of(character.Data), characterRig: Rig);
        return (player, variables);
    }

    private float Value(hkbBindable node, string path, float stored)
    {
        var binding = node.m_variableBindingSet?.m_bindings.SingleOrDefault(b => b.m_memberPath == path);
        if (!resolve || binding == null) return stored;
        if (binding.m_bindingType != (sbyte)BindingType.BINDING_TYPE_VARIABLE || binding.m_bitIndex != -1)
            throw new NotSupportedException($"Expected a scalar variable for {path}.");
        var variable = graph.Strings.m_variableNames[binding.m_variableIndex];
        used.Add(variable);
        return values.TryGetValue(variable, out float value) && float.IsFinite(value) ? value :
            throw new InvalidDataException($"Missing variable {variable} for {path}.");
    }

    private static void RequirePaths(hkbBindable? node, params string[] paths)
    {
        foreach (var b in node?.m_variableBindingSet?.m_bindings ?? [])
            if (!paths.Contains(b.m_memberPath))
                throw new NotSupportedException($"Unsupported binding {node!.GetType().Name}.{b.m_memberPath}.");
    }

    public MixPlan Subtree(string name, Dictionary<string, double> variables)
    {
        resolve = true;
        foreach (var pair in variables) values.Add(pair.Key, (float)pair.Value);
        HashSet<hkbGenerator> seen = new(ReferenceEqualityComparer.Instance);
        MixPlan Visit(hkbBlenderGenerator b)
        {
            if (b is hkbPoseMatchingGenerator)
                throw new NotSupportedException($"Pose matching is not a fixed blender: {b.m_name}.");
            if (!seen.Add(b)) throw new NotSupportedException($"Shared or cyclic generator {b.m_name}.");
            if ((b.m_flags & ~(4 | 8 | 16 | 32)) != 0 || b.m_children.Count == 0)
                throw new NotSupportedException($"Expected an independent blender: {b.m_name}, flags {b.m_flags}.");
            RequirePaths(b, "blendParameter", "referencePoseWeightThreshold");
            var keys = b.m_children.Select(c => Value(c, "weight", c.m_weight)).ToArray();
            bool cyclic = (b.m_flags & 32) != 0;
            var weights = (b.m_flags & 16) != 0
                ? GeneratorBlend.Parametric(keys, Value(b, "blendParameter", b.m_blendParameter),
                    cyclic ? b.m_minCyclicBlendParameter : null, cyclic ? b.m_maxCyclicBlendParameter : null)
                : keys.Select(k => GeneratorBlend.Weight(k, (b.m_flags & 4) != 0)).ToArray();
            List<MixItem> active = [];
            for (int i = 0; i < keys.Length; i++)
            {
                var c = b.m_children[i];
                RequirePaths(c, "weight", "worldFromModelWeight");
                if (weights[i] == 0 && b.m_indexOfSyncMasterChild != i && (b.m_flags & 8) == 0)
                {
                    if (b.m_subtractLastChild && i == keys.Length - 1)
                        throw new NotSupportedException($"Inactive subtractive child in {b.m_name}.");
                    continue;
                }
                RequirePaths(c.m_boneWeights);
                var g = c.m_generator ?? throw new InvalidDataException("Null blend child.");
                var group = g is hkbBlenderGenerator child ? Visit(child) : null;
                if (group == null && (g is not hkbClipGenerator || !seen.Add(g)))
                    throw new NotSupportedException($"Shared or unsupported generator {g.m_name}: {g.GetType().Name}.");
                active.Add(new(g.m_name, weights[i], Value(c, "worldFromModelWeight", c.m_worldFromModelWeight),
                    c.m_boneWeights?.m_boneWeights.ToArray(), Group: group));
            }
            if (active.Count == 0) throw new NotSupportedException($"No active children in {b.m_name}.");
            return new(active.ToArray(), Value(b, "referencePoseWeightThreshold", b.m_referencePoseWeightThreshold),
                b.m_subtractLastChild);
        }
        return Visit(nodes.OfType<hkbBlenderGenerator>().Single(b => b.m_name == name));
    }

    public void CheckVariables()
    {
        var unused = values.Keys.Except(used).ToArray();
        if (unused.Length != 0) throw new InvalidDataException($"Unused variables: {string.Join(", ", unused)}");
    }

    public MotionClip Read(string name, bool liveInputs = false) =>
        Read(nodes.OfType<hkbClipGenerator>().Single(c => c.m_name == name), liveInputs);

    private SynchronizedService Synchronize(bool mapped, Dictionary<string, MotionClip> clips,
        Func<BSSynchronizedClipGenerator, SynchronizedScene?>? scene = null,
        BoneTransform? characterWorld = null)
    {
        Dictionary<BSSynchronizedClipGenerator, (MotionClip Clip, BoneTransform Mark)> bindings =
            new(ReferenceEqualityComparer.Instance);
        SynchronizedSource ResolvePrivate(BSSynchronizedClipGenerator node)
        {
            if (!bindings.TryGetValue(node, out var saved))
            {
                if (node.m_pClipGenerator is not hkbClipGenerator child || node.m_sAnimationBindingIndex != -1)
                    throw new NotSupportedException($"Expected an unlinked synchronized node: {node.m_name}.");
                var slot = new SynchronizedSlot(Rig, node.m_SyncAnimPrefix);
                var clip = Read(child, false, slot);
                saved = (clip, slot.Binding!.StartMark(clip.Spline!));
                clips.Add(clip.Name, clip);
                bindings.Add(node, saved);
            }
            return new(saved.Clip, saved.Mark, scene?.Invoke(node));
        }
        return new(links?.EventNames ?? graph.Strings.m_eventNames.ToArray(), mapped, ResolvePrivate)
            { Character = characterWorld ?? BoneTransform.Identity };
    }

    private MotionClip Read(hkbClipGenerator g, bool liveInputs, SynchronizedSlot? slot = null)
    {
        var owner = links?.Owner(g) ?? graph.Graph;
        var data = owner.m_data ?? throw new InvalidDataException($"Missing graph data on {g.m_name}.");
        string behavior = behaviorNames[owner];
        // Distinct saved generators can have the same AnimationData key.
        // Only disambiguate their trace labels, never their cache lookup.
        string name = g.m_name;
        if (Sources.ContainsKey(name))
        {
            string qualified = $"{name}@{behavior}";
            name = qualified;
            for (int i = 2; Sources.ContainsKey(name); i++) name = $"{qualified}#{i}";
        }
        var events = data.m_stringData!.m_eventNames;
        bool supportedMode = g.m_mode is 0 or 1 or 3 || liveInputs && g.m_mode == 2;
        bool cropped = g.m_cropStartAmountLocalTime != 0 || g.m_cropEndAmountLocalTime != 0;
        if (!supportedMode || (g.m_flags & ~(1 | 4 | 8 | 16 | 32 | (g.m_mode == 3 ? 2 : 0))) != 0)
            throw new NotSupportedException($"Unsupported clip playback settings on {name}.");
        if (resolve) RequirePaths(g, "startTime", "playbackSpeed");
        else if (!liveInputs) foreach (var b in g.m_variableBindingSet?.m_bindings ?? [])
            Bindings.Add($"{name}.{b.m_memberPath}");
        var animation = UncompressedAnimation.Read(Resolve(g.m_animationName), out var hint, out var embedded, out var spline);
        float duration = animation?.Duration ?? spline?.m_animation?.m_duration ??
            throw new NotSupportedException($"Expected a dense or bound spline animation: {name}.");
        if (!(duration > 0)) throw new InvalidDataException($"Empty clip: {name}.");
        AnimatedReference? reference = embedded switch
        {
            null => null,
            hkaDefaultAnimatedReferenceFrame f => new(f.m_duration, new(f.m_up.X, f.m_up.Y, f.m_up.Z),
                f.m_referenceFrameSamples),
            _ => throw new NotSupportedException($"Unsupported embedded motion on {name}.")
        };
        if (hint == 1) Additive.Add(name);
        else if (hint != 0) throw new NotSupportedException($"Unsupported blend hint {hint} on {name}.");
        MovementBinding binding = new(-1, -1, null);
        if (slot != null)
        {
            if (spline == null) throw new NotSupportedException($"Expected a synchronized spline on {name}.");
            slot.Attach(spline, events.IndexOf);
        }
        if (animationData != null)
        {
            // The agent looks up the clip name, even if the animation path points elsewhere.
            var entry = animationData.Block.Clips.SingleOrDefault(c => c.Name == g.m_name)
                ?? throw new InvalidDataException($"Missing cache entry: {g.m_name}.");
            binding = AnimationMovement.Resolve(animationData, entry);
        }
        Sources.Add(name, (behavior, g.m_name, binding));
        var movement = binding.Movement;
        List<SyncPoint> points = [];
        List<Cue> cues = [];
        var annotations = animation != null ? animation.Annotations.SelectMany(a => a.Events) :
            spline!.m_animation!.m_annotationTracks.SelectMany(a => a.m_annotations)
                .Select(a => new AnimationEvent(a.m_time, a.m_text ?? ""));
        foreach (var (t, syncTime) in slot?.Triggers(g) ?? ClipTriggers.ResolveAnnotations(g, duration,
                     annotations.Select(a => (a.Time, a.Text)), events.IndexOf))
        {
            string tag = events[t.EventId];
            uint flags = data.m_eventInfos[t.EventId].m_flags;
            if ((flags & 2) != 0) points.Add(new(tag, syncTime));
            cues.Add(t.Cue(tag) with { Silent = (flags & 1) != 0 });
        }
        var cache = movement == null ? null : CacheSampler.FromBlock(movement);
        var start = Value(g, "startTime", g.m_startTime);
        var speed = Value(g, "playbackSpeed", g.m_playbackSpeed);
        var markers = points.OrderBy(p => p.Time);
        var clip = spline != null
            ? MotionClip.FromSpline(name, Rig, spline, g.m_mode == 1, cropped ? 0 : start, speed, markers, cues,
                cache, reference, movement.ToFbx(), fillMissing: (g.m_flags & 8) != 0, enforcedDuration: g.m_enforcedDuration,
                synchronized: slot?.Binding)
            : new MotionClip(name, Rig, animation! with { RootMotion = movement.ToFbx() }, g.m_mode == 1,
                cropped ? 0 : start, speed, markers, cues, cache, reference, g.m_enforcedDuration,
                fillMissing: (g.m_flags & 8) != 0, additive: hint == 1);
        if ((g.m_flags & 4) != 0)
            clip = clip.WithMirror(mirror ??= new(Rig, character.Data.m_mirroredSkeletonInfo ??
                throw new InvalidDataException($"Missing mirror settings on {name}.")));
        if (g.m_mode == 3) clip = clip.WithPingPong((g.m_flags & 2) != 0 ? PingPongMode.OneLeg : PingPongMode.RoundTrip);
        if ((g.m_flags & 33) != 0)
            clip = clip.WithExtraction((g.m_flags & 32) != 0 ? ExtractionMode.Ignore : ExtractionMode.ContinueAtEnd);
        return cropped ? clip.WithCrop(g.m_cropStartAmountLocalTime, g.m_cropEndAmountLocalTime, start) : clip;
    }
}
