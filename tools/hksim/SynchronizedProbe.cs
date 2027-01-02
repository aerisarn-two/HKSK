using HKSK.Havok;
using HKFBX.Model;
using HKSK.Model;
using System.Numerics;
using HKSK.Simulation;
using HKSK.Engine;
using HKX2;

internal static class SynchronizedProbe
{
    internal static int[] Raw(BoneTransform t) => ParticleProbe.Words(t.Translation.X, t.Translation.Y, t.Translation.Z,
        t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W, t.Scale.X, t.Scale.Y, t.Scale.Z);

    private sealed class Scene(List<string> calls) : SynchronizedScene
    {
        public bool Ready, Present;
        public override void Enter(SynchronizedClipPlayer actor) => calls.Add("enter");
        public override bool AllAtMarks { get { calls.Add("marks"); return Ready; } }
        public override bool AllInScene { get { calls.Add("present"); return Present; } }
        public override float Prediction(float offset) { calls.Add("prediction"); return offset * .5f; }
        public override void Interrupted(SynchronizedClipPlayer actor) => calls.Add("interrupt");
        public override void Leave(SynchronizedClipPlayer actor) => calls.Add("leave");
    }

    internal static IEnumerable<object> Graphs(bool wrapper)
    {
        var rig = new Skeleton { Name = "scene", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var names = Enumerable.Range(0, 100).Select(i => $"event{i}").ToArray();
        names[5] = "NPCStart";
        names[6] = "2_Start";
        names[7] = "Start";
        names[8] = "PairEnd";
        names[9] = "NPCPairEnd";
        names[10] = "2_PairEnd";
        names[21] = "NPCNotice";
        names[22] = "Notice";
        int[] ids = wrapper ? [6, 1] : [5, 6, 7, 8, 9, 10];
        float[] times = wrapper ? [.0625f, .3125f] : [0, .0625f, .125f, .25f, .375f, .5f];
        for (int seed = 0; seed < (wrapper ? 72 : 288); seed++)
        {
            string? prefix = seed % 2 == 0 ? null : "2_";
            bool mapped = wrapper || (seed & 2) != 0, root = (seed & 4) != 0;
            int layout = seed / 8 % 3, mode = seed / 24 % 3;
            float seconds = mode == 0 ? 0 : wrapper ? .125f : .25f;
            int eventMode = wrapper ? 1 : mode == 1 ? 2 : 3;
            int[] route = !wrapper ? [1, 1, 1, 1] : seconds > 0 ? [1, 8, 3, 4] : [1, 8, 1, 1];
            int exit = seed % 144 < 72 ? 12 : 3;
            int delay = wrapper ? ((seed & 2) != 0 ? 2 : 0) : seed < 144 ? 0 : 2;
            var annotations = (seed < 144 ? Array.Empty<string>() :
                new[] { "NPCStart", "2_Start", "NPCPairEnd", "2_PairEnd", "NPCNPCStart.Sound", "2_2_Start.Sound" })
                .Select((text, i) => new { time = times[i], text }).ToArray();
            var clips = Enumerable.Range(0, 4).Select(i => new hkbClipGenerator { m_name = $"clip{i}" }).ToArray();
            var node = new BSSynchronizedClipGenerator { m_name = "participant", m_pClipGenerator = clips[1],
                m_SyncAnimPrefix = prefix!, m_fMarkErrorThreshold = .125f, m_bReorientSupportChar = true,
                m_bApplyMotionFromRoot = root, m_fGetToMarkTime = .125f };
            hkbGenerator group = layout switch
            {
                0 => node,
                1 => new hkbManualSelectorGenerator { m_name = "select", m_generators = [node, clips[3]] },
                _ => new hkbBlenderGenerator { m_name = "blend", m_indexOfSyncMasterChild = -1,
                    m_children = [new() { m_generator = node, m_weight = .375f, m_worldFromModelWeight = 1 },
                        new() { m_generator = clips[3], m_weight = 1, m_worldFromModelWeight = 1 }] }
            };
            var machine = new hkbStateMachine
            {
                m_syncVariableIndex = -1, m_returnToPreviousStateEventId = 11, m_randomTransitionEventId = -1,
                m_transitionToNextHigherStateEventId = -1, m_transitionToNextLowerStateEventId = -1,
                m_eventToSendWhenStateOrTransitionChanges = new() { m_id = 99 }, m_maxSimultaneousTransitions = 3,
                m_states = Enumerable.Range(0, 4).Select(i => new hkbStateMachineStateInfo
                {
                    m_stateId = i, m_enable = true, m_generator = i == 1 ? group : clips[i],
                    m_enterNotifyEvents = new() { m_events = [new() { m_id = 20+i }, new() { m_id = 40+i }] },
                    m_exitNotifyEvents = new() { m_events = [new() { m_id = 30+i }, new() { m_id = 50+i }] },
                    m_transitions = new() { m_transitions = [new() { m_toStateId = (i+1)%4, m_eventId = route[i],
                        m_transition = seconds == 0 ? null : new hkbBlendingTransitionEffect
                            { m_duration = seconds, m_eventMode = (sbyte)eventMode } }] }
                }).ToArray()
            };
            MotionClip Resolve(hkbClipGenerator saved)
            {
                int index = Array.IndexOf(clips, saved);
                var key = BoneTransform.Identity with { Translation = new(index, 0, 0) };
                var cues = ids.Select((id,i) => new Cue(names[wrapper && index == 1 ? (i == 0 ? 6 : 8) :
                    id + (wrapper && seconds > 0 ? index : 0)], times[i]));
                if (index == 1) cues = cues.Concat(annotations.Select(a =>
                    SynchronizedSlot.Resolve(a.time, a.text, prefix, name => Array.IndexOf(names, name)))
                    .Where(t => t.EventId >= 0).Select(t => t.Cue(names[t.EventId]))).OrderBy(c => c.Time);
                return new(saved.m_name, rig, new SampledAnimation { FrameCount = 2, FrameDuration = 1, Duration = 1,
                    TrackCount = 1, Transforms = [key, key with { Translation = new(index+1, 0, 0) }] }, false,
                    cues: cues);
            }
            List<string> calls = [];
            var scene = new Scene(calls);
            int retries = 0;
            var service = new SynchronizedService(names, mapped, _ => new(Resolve(clips[1]), BoneTransform.Identity,
                scene, new(() => { calls.Add("acquire"); retries = 0; return delay == 0; }, () => { calls.Add("retry"); return ++retries >= delay; },
                    () => calls.Add("release"))))
                { PendingOutput = _ => new(BoneTransform.Identity, BoneTransform.Identity, [BoneTransform.Identity]) };
            var player = new MachinePlayer(machine, Variables.Empty, Resolve, s => Array.IndexOf(names, s),
                characterRig: rig, synchronized: service, cloneModifiers: !wrapper,
                activation: wrapper ? GraphActivation.Skyrim : GraphActivation.Havok);
            List<object> frames = [];
            if (wrapper)
            {
                var manager = new GraphManager(new GraphBinding(player, names));
                float distance = mode == 2 ? 900 : seed % 2 == 0 ? 0 : 530;
                const float dt = .03125f;
                for (int i = 0; i < 72; i++)
                {
                    calls.Clear();
                    scene.Ready = i % 11 != 2;
                    scene.Present = i % 13 != 5;
                    bool force = i % 17 == 4;
                    BoneTransform? input = i % 23 == 0 ? new(new(i*.25f, 4, -2), new(0, .6f, 0, .8f), Vector3.One) : null;
                    var result = manager.Step(0, new GraphInput(new(dt, new Vector3(distance, 0, 0), 80, Force: force), input));
                    var p = result.Publications[0];
                    var update = result.Updates[0];
                    var d = p.Output!.World.Event;
                    var live = player.Participants.SingleOrDefault();
                    int[]? mark = live == null ? null : [BitConverter.SingleToInt32Bits(live.Fraction),
                        live.AtMark ? 1 : 0, live.AllInScene ? 1 : 0, live.AllAtMarks ? 1 : 0];
                    frames.Add(new { force, input = input.HasValue ? Raw(input.Value) : null, scene.Ready, scene.Present,
                        calls = calls.ToArray(), state = player.Runtime.Current.m_stateId,
                        passes = (update?.WrapperPasses ?? []).Select(batch => batch.Select(e => e.EventId)),
                        discarded = (update?.DiscardedEvents ?? []).Select(e => e.EventId),
                        elapsed = p.Update, local = live?.Local, mark,
                        output = Raw(p.BufferedRoot.World), extracted = Raw(p.BufferedRoot.Extracted),
                        bone = Raw(p.BufferedLocals.Span[0]), character = Raw(manager.Character(0)),
                        published = Raw(p.CharacterLocals.Span[0]),
                        sink = ParticleProbe.Words(d.M11, d.M21, d.M31, d.M12, d.M22, d.M32,
                            d.M13, d.M23, d.M33, d.M41, d.M42, d.M43) });
                }
                yield return new { seed, layout, seconds, mode = eventMode, names, ids, times, prefix, mapped, root,
                    delay, annotations, frames, distance, dt, route };
                continue;
            }
            for (int i = 0; i < exit+7; i++)
            {
                calls.Clear();
                scene.Ready = i != 2 && i != 5;
                scene.Present = i != 4;
                int[] input = i == 1 || i == exit ? [1] : [];
                float delta = i == 4 ? 0 : .0625f;
                var step = player.Step(delta, input);
                var participant = player.Participants.SingleOrDefault();
                frames.Add(new { input, delta, scene.Ready, scene.Present, calls = calls.ToArray(),
                    state = player.Runtime.Current.m_stateId, before = step.Before.Select(e => e.EventId),
                    after = step.After.Select(e => e.EventId), payloads = step.Before.Concat(step.After).Select(e => e.Payload),
                    step.Queued, local = participant?.Local,
                    deadline = player.Deadline(),
                    clocks = player.ActiveClocks.Select(c => new { c.Clip, c.Local }).ToArray(),
                    entries = player.Collect(.025f).Select(c => new { c.Clip, words = ParticleProbe.Words(
                        c.Motion.Rate, c.PoseWeight, c.Motion.Weight, c.Motion.LocalTime) }).ToArray(),
                    bone = Raw(step.Pose.Local[0]), output = Raw(step.Pose.WorldFromIdentity!.Value) });
            }
            yield return new { seed, layout, seconds, mode = eventMode, names, ids, times, prefix, mapped, root,
                delay, annotations, frames };
        }
    }

    internal static IEnumerable<object> States(string meshes)
    {
        var cache = SkyrimCache.Load(meshes);
        foreach (var entry in cache.AnimationData.Projects.Where(p => p.Block.HasAnimationCache))
        {
            var actor = cache.OpenActor(entry.Stem)!;
            foreach (var file in actor.Graph.Files)
            {
                if (!file.File.All<BSSynchronizedClipGenerator>().Any()) continue;
                string behavior = Path.GetFileName(file.File.Path);
                var project = new SkyrimProject(actor, behavior);
                foreach (var machine in file.File.All<hkbStateMachine>())
                foreach (var state in machine.m_states)
                {
                    var generator = state.m_generator;
                    while (generator is hkbModifierGenerator wrapper) generator = wrapper.m_generator;
                    if (generator is not BSSynchronizedClipGenerator sync) continue;
                    int steps = 0, crossings = 0, deliveries = 0;
                    int? cacheIndex = null;
                    string? error = null;
                    try
                    {
                        var (player, _) = project.Machine(machine.m_name, [], [], 0, isolateStateGenerator: state.m_stateId,
                            synchronizedSymbols: true, activation: GraphActivation.Skyrim);
                        var manager = new GraphManager(new GraphBinding(player, project.Editor.Strings.m_eventNames.ToArray()));
                        for (; steps < 30; steps++)
                        {
                            var frame = manager.Step(0, new GraphInput(new(1f/30, null, 0, Force: true)));
                            var update = frame.Updates[0]!;
                            var visit = player.Collect(.025f).Single();
                            cacheIndex = project.Sources[visit.Clip].Binding.CacheIndex;
                            if (player.Participants.Single().Node != sync || player.ActiveControls.Any() ||
                                visit.Motion.LocalTime != player.Participants.Single().Local + .025f || update.Pose.Clocks.Length != 0)
                                throw new InvalidDataException("Unexpected synchronized membership.");
                            crossings += update.Pose.Crossings.Count;
                            deliveries += frame.Deliveries.Length;
                        }
                    }
                    catch (Exception ex) when (ex is NotSupportedException or InvalidDataException or FileNotFoundException)
                    {
                        error = ex.Message;
                    }
                    yield return new { project = actor.Name, behavior, machine = machine.m_name, id = state.m_stateId,
                        generator = state.m_generator!.m_name, steps, crossings, deliveries, cacheIndex, error };
                }
            }
        }
    }

    internal static IEnumerable<object> Players()
    {
        string[] names = ["NPCStart", "Start", "PairEnd", "other", "2_Start", "NPCother", "2_other"];
        int[] ids = [0, 4, 3, 5, 6, 2];
        float[] times = [0, .0625f, .125f, .25f, .375f, .5f];
        var rig = new Skeleton { Name = "scene", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        BoneTransform[] keys = [new(new(1, 2, 3), new(.5f, -.5f, .5f, .5f), new(1, 2, 1)),
            new(new(3, -2, 1), Quaternion.Identity, new(1, 1, .25f))];
        var start = new BoneTransform(new(1, 2, -3), new(0, .6f, 0, .8f), new(1, 2, 1));
        var initial = new GeneratorPose(start, BoneTransform.Identity, [default], Valid: [false]);
        for (int seed = 0; seed < 384; seed++)
        {
            bool mapped = (seed & 1) != 0, reorient = (seed & 2) != 0, root = (seed & 4) != 0;
            bool loop = (seed & 8) != 0, negative = (seed & 16) != 0;
            int delay = new[] { 0, 2, 12 }[seed / 32 % 3];
            bool motion = seed >= 192;
            int length = seed % 192 >= 96 ? 3 : motion ? 15 : 12;
            string? prefix = seed % 3 == 0 ? null : "2_";
            float duration = new[] { 0, .25f, .43f }[seed % 3];
            const float tolerance = .125f;
            var end = new BoneTransform(new(4, -1, 2), new(0, 0, negative ? -.8f : .8f, negative ? -.6f : .6f), new(.5f, 1, 1));
            Vector4[] samples = [new(0, 0, 0, 0), new(1, .5f, -2, .5f), new(-3, 5, 1, 1)];
            float speed = motion && negative ? -1.5f : 1;
            var clip = new MotionClip("private", rig, new SampledAnimation { FrameCount = 2, FrameDuration = 1,
                Duration = 1, TrackCount = 1, Transforms = keys }, loop,
                rate: speed, cues: ids.Select((id,i) => new Cue(names[id], times[i])),
                reference: motion ? new(1, Vector3.UnitZ, samples) : null);
            if (motion && mapped) clip = clip.WithExtraction(ExtractionMode.ContinueAtEnd);
            var node = new BSSynchronizedClipGenerator { m_pClipGenerator = new hkbClipGenerator { m_mode = (sbyte)(loop ? 1 : 0) },
                m_SyncAnimPrefix = prefix!, m_fGetToMarkTime = duration, m_fMarkErrorThreshold = tolerance,
                m_bReorientSupportChar = reorient, m_bApplyMotionFromRoot = root, m_sAnimationBindingIndex = 0 };
            List<string> calls = [];
            var scene = new Scene(calls);
            int retries = 0;
            var player = new SynchronizedClipPlayer(node, clip, start, BoneTransform.Identity, names, mapped, scene,
                new(() => { calls.Add("acquire"); return delay == 0; },
                    () => { calls.Add("retry"); return ++retries >= delay; }, () => calls.Add("release")));
            var entered = calls.ToArray();
            player.End = end;
            List<object> frames = [];
            for (int i = 0; i < length; i++)
            {
                calls.Clear();
                float delta = i switch { 0 or 6 => 0, 2 or 3 => .0625f, 8 => .5f, _ => .125f };
                var world = i switch
                {
                    2 or 3 => end with { Translation = end.Translation + new Vector3(.126f, 0, 0) },
                    4 => end with { Rotation = start.Rotation },
                    5 => end with { Scale = start.Scale },
                    6 or 7 => end with { Translation = end.Translation + new Vector3(tolerance), Rotation = -end.Rotation },
                    _ => start
                };
                scene.Present = i != 0 && i != 9;
                scene.Ready = i != 1 && i != 5 && i != 7;
                int[] before = i % 3 == 2 ? [0, 3] : [];
                Queue<GraphEvent> fifo = new(before.Select(id => new GraphEvent(id)));
                player.Update(delta, world, fifo);
                float offset = motion ? i switch { 10 => -.125f, 11 => 0, 12 => 1.5f, _ => .25f } : 0;
                var pose = player.Generate(world, initial, offset);
                frames.Add(new { delta, offset, world = Raw(world), scene.Present, scene.Ready, before, calls = calls.ToArray(),
                    player.Local, player.Fraction, player.AtMark, player.AllInScene, player.AllAtMarks,
                    events = fifo.Select(e => e.EventId).ToArray(), output = Raw(pose.World), extracted = Raw(pose.Extracted),
                    bone = Raw(pose.Local[0]), valid = pose.Has(0), dense = pose.Valid == null });
            }
            calls.Clear();
            player.Deactivate();
            yield return new { seed, names, ids, times, prefix, duration, tolerance, delay, mapped, loop, reorient, root,
                speed, motion, samples = samples.Select(v => new[] { v.X, v.Y, v.Z, v.W }),
                keys = keys.Select(Raw), start = Raw(start), end = Raw(end), entered, frames, exit = calls };
        }
    }

    private enum RequestAction { Acquire, Retry, Release }

    internal static IEnumerable<object> Requests()
    {
        for (int seed = 0; seed < 96; seed++)
        {
            var random = new Random(seed);
            var keys = Enumerable.Range(0, 9).Select(i => new AnimationKey(75, 43, (uint)i)).ToArray();
            var loads = new int[keys.Length];
            var handles = keys.Select((_, i) => new ResidentAnimation(() => { loads[i]++; return null; })).ToArray();
            bool complete = false;
            int refused = seed % 4 == 0 ? 2 : -1;
            List<int> starts = [];
            var queue = new AnimationRequests(key =>
            {
                starts.Add((int)key.Third);
                return key.Third == refused ? null : handles[key.Third];
            }, _ => complete);
            var provider = new AnimationProvider(keys, [], [], _ => -1, queue);
            var indices = Enumerable.Range(0, keys.Length).SelectMany(i => Enumerable.Repeat(i, 1+random.Next(4))).ToArray();
            random.Shuffle(indices);
            var uses = new AnimationUse[indices.Length];
            List<object> frames = [];
            static int[] Transfer(AnimationTransfer t) => [(int)t.Entry.Key.Third, t.Users];
            void Visit(int clip, RequestAction action, bool finish = false)
            {
                starts.Clear();
                complete = finish;
                int index = indices[clip];
                if (action == RequestAction.Acquire) uses[clip] = provider.Acquire(index);
                else if (action == RequestAction.Retry) uses[clip] = provider.Retry(index);
                else
                {
                    provider.Release(index, uses[clip]);
                    uses[clip] = AnimationUse.None;
                }
                frames.Add(new { action, clip, index, finish, starts = starts.ToArray(), use = (int)uses[clip],
                    waiting = queue.Waiting.Select(r => new[] { (int)r.Key.Third, r.Users }).ToArray(),
                    active = queue.Active is { } active ? Transfer(active) : null,
                    ready = queue.Ready.Select(Transfer).ToArray(), loads = loads.ToArray(),
                    counts = Enumerable.Range(0, keys.Length).Select(provider.Count).ToArray() });
            }
            for (int i = 0; i < indices.Length; i++) Visit(i, RequestAction.Acquire);
            var order = Enumerable.Range(0, indices.Length).ToArray();
            random.Shuffle(order);
            foreach (int i in order.Take(indices.Length / 3)) Visit(i, RequestAction.Release);
            for (int round = 0; round < 3; round++)
            {
                foreach (int i in order)
                    if (uses[i] == AnimationUse.Pending)
                        Visit(i, RequestAction.Retry, random.Next(3) != 0);
                if (round == 0)
                    foreach (int i in order.Where(i => uses[i] == AnimationUse.None)) Visit(i, RequestAction.Acquire);
            }
            foreach (int i in order) Visit(i, RequestAction.Release);
            yield return new { seed, refused, frames };
        }
    }

    internal static IEnumerable<object> Resident()
    {
        var rig = new Skeleton { Name = "scene", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        foreach (int index in new[] { 0, 1, 31, 32, 63, 64 })
        foreach (int missing in new[] { 0, 1, 2 })
        foreach (bool empty in new[] { false, true })
        {
            var keys = new AnimationKey[index+1];
            var key = keys[index] = empty ? default : new(0xf2345678, 0xabcd, (uint)index);
            int[] loads = [0, 0];
            var bindings = Enumerable.Range(0, 2).Select(_ => new hkaAnimationBinding
                { m_animation = new hkaSplineCompressedAnimation { m_numberOfTransformTracks = 1 } }).ToArray();
            var handles = Enumerable.Range(0, 2).Select(i => new ResidentAnimation(() =>
            {
                loads[i]++;
                return i == 0 && missing == 1 ? null : new(i == 0 && missing == 2 ? null : bindings[i]);
            })).ToArray();
            AnimationEntry[] resident = [new(key with { Third = key.Third+1 }, handles[1]),
                new(key, handles[0]), new(key, handles[1])];
            SynchronizedSlot[] slots = [new(rig, null), new(rig, "2_")];
            var provider = new AnimationProvider(keys, resident, slots, _ => -1);
            var uses = new Dictionary<int, AnimationUse>();
            List<object> frames = [];
            int BindingIndex(hkaAnimationBinding? binding) =>
                Array.FindIndex(bindings, candidate => ReferenceEquals(candidate, binding));
            void Visit(int clip, int slot, int resource)
            {
                int target = slot < 0 ? -1 : keys.Length + slot;
                if (resource >= 0)
                {
                    resident[1] = new(key, handles[resource]);
                    uses[clip] = provider.Acquire(index, target);
                }
                else
                {
                    provider.Release(index, uses.GetValueOrDefault(clip), target);
                    uses[clip] = AnimationUse.None;
                }
                frames.Add(new { clip, slot, resource, use = (int)uses[clip], loads = loads.ToArray(),
                    count = provider.Count(index), seen = provider.Seen(index),
                    owner = Array.IndexOf(handles, provider.Owner(index)), binding = BindingIndex(provider.Binding(index)),
                    counters = slots.Select((_, i) => (int)provider.PrivateCount(keys.Length+i)).ToArray(),
                    attached = slots.Select(s => BindingIndex(s.Source)).ToArray(),
                    retained = slots.Select(s => s.Binding != null).ToArray() });
            }
            Visit(0, 0, 0);
            Visit(1, 0, 0);
            Visit(2, 1, 0);
            Visit(3, -1, 0);
            Visit(1, 0, -1);
            Visit(2, 1, -1);
            Visit(0, 0, -1);
            Visit(3, -1, -1);
            Visit(0, 0, 1);
            Visit(1, 1, 0); // conflicting resident handle
            Visit(1, 1, -1);
            Visit(2, 1, 1);
            Visit(0, 0, -1);
            Visit(2, 1, -1);
            if (index == 0 && !empty && missing == 0)
            {
                for (int i = 0; i < 256; i++) Visit(i, 0, 0);
                for (int i = 0; i < 256; i++) Visit(i, 0, -1);
            }
            yield return new { index, missing, key, frames };
        }
    }

    internal static IEnumerable<object> Slots(string meshes)
    {
        string[] names = ["NPC", "Start", "NPCStart", "Hit", "Hit.Full", "2_Hit", "PairEnd", "2_", "other"];
        string[] tests = ["NPC", "NPCStart", "Hit", "NPCHit.Full", "NPCHit.My.Sound", "2_Hit.Full", "2_Hit.Other",
            "2_Hit", "npcStart", "PairEnd", "other.", "NPCMissing.foo", "2_", "NPCStart", "Hit.My.Sound"];
        var rig = new Skeleton { Name = "scene", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        foreach (var prefix in new string?[] { null, "", "2_", "NPC", "N" })
        {
            var source = new hkaAnimationBinding { m_animation = new hkaSplineCompressedAnimation
            {
                m_numberOfTransformTracks = 2,
                m_annotationTracks = [new() { m_trackName = "root", m_annotations = tests.Select((text,i) =>
                    new hkaAnnotationTrackAnnotation { m_text = text, m_time = (i%5)*.25f }).ToList() },
                    new() { m_trackName = "2_root" }]
            } };
            yield return Slot(rig, source, prefix, names, null);
        }
        var cache = SkyrimCache.Load(meshes);
        foreach (var entry in cache.AnimationData.Projects.Where(p => p.Block.HasAnimationCache))
        {
            var actor = cache.OpenActor(entry.Stem)!;
            var project = new SkyrimProject(actor);
            foreach (var file in actor.Graph.Files)
            {
                var graph = file.File.First<hkbBehaviorGraph>()!;
                foreach (var g in file.File.All<BSSynchronizedClipGenerator>())
                {
                    var child = (hkbClipGenerator)g.m_pClipGenerator!;
                    string? path = HavokPath.Resolve(actor.Folder!, child.m_animationName);
                    if (path == null) continue;
                    var source = HavokFile.Load(path).All<hkaAnimationBinding>().Single();
                    yield return Slot(project.Rig, source, g.m_SyncAnimPrefix, graph.m_data!.m_stringData!.m_eventNames.ToArray(),
                        Path.GetRelativePath(meshes, path));
                }
            }
        }
    }

    private static object Slot(Skeleton rig, hkaAnimationBinding source, string? prefix, string[] names, string? path)
    {
        var slot = new SynchronizedSlot(rig, prefix);
        List<string> requests = [];
        slot.Attach(source, text => { requests.Add(text); return Array.IndexOf(names, text); });
        var tags = slot.Annotations;
        var binding = slot.Binding!;
        slot.Detach();
        slot.Attach(source, _ => throw new InvalidDataException("Unexpected repeat annotation lookup."));
        if (slot.Binding != binding || slot.Annotations != tags) throw new InvalidDataException("Lost binding slot.");
        return new { path, prefix, names, requests, bones = rig.Bones.Select(b => b.Name),
            tracks = source.m_animation!.m_annotationTracks.Select(t => new { name = t.m_trackName,
                entries = t.m_annotations.Select(a => new { time = a.m_time, text = a.m_text }) }),
            binding.TransformCount, binding.TrackToBone, tags = tags.Select(t => new { t.Time, t.EventId, t.Payload }) };
    }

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
