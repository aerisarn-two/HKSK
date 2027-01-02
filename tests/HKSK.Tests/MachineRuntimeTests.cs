using System.Numerics;
using HKFBX.Hkx;
using HKSK.Engine;
using HKSK.Havok;
using HKSK.Simulation;
using HKFBX.Model;
using HKX2;
using Xunit;
using Edge = HKX2.hkbStateMachineTransitionInfo;

namespace HKSK.Tests;

public sealed class MachineRuntimeTests
{
    private static hkbStateMachine Machine(params Edge[] local) => new()
    {
        m_maxSimultaneousTransitions = 3, m_syncVariableIndex = -1,
        m_eventToSendWhenStateOrTransitionChanges = new() { m_id = 90 },
        m_returnToPreviousStateEventId = -1, m_randomTransitionEventId = -1,
        m_transitionToNextHigherStateEventId = -1, m_transitionToNextLowerStateEventId = -1,
        m_states = Enumerable.Range(0, 3).Select(i => new hkbStateMachineStateInfo
        {
            m_stateId = i, m_enable = true, m_generator = new hkbClipGenerator(),
            m_transitions = i == 0 ? new() { m_transitions = local } : null,
            m_enterNotifyEvents = new() { m_events = [new() { m_id = 20 + i }] },
            m_exitNotifyEvents = new() { m_events = [new() { m_id = 30 + i }] }
        }).ToArray()
    };

    [Fact]
    public void ClipInventoryCountsOrdinaryIdentitiesEvenAfterAPrivateFirstVisit()
    {
        var shared = new hkbClipGenerator { m_name = "same" };
        var other = new hkbClipGenerator { m_name = "same" };
        var root = Machine();
        root.m_states[0].m_generator = new BSSynchronizedClipGenerator { m_pClipGenerator = shared };
        root.m_states[1].m_generator = new BSOffsetAnimationGenerator
            { m_pDefaultGenerator = other, m_pOffsetClipGenerator = new hkbClipGenerator() };
        root.m_states[2].m_generator = new hkbManualSelectorGenerator { m_generators = [shared, other, shared] };
        var inventory = new MachineDescriptors(root).OrdinaryClips;
        Assert.Collection(inventory, c => Assert.Same(other, c), c => Assert.Same(shared, c));
    }

    [Fact]
    public void ObjectSequencePublishesDistinctKeyPayloadsAndStopsWhenItsStateRetires()
    {
        var rig = new Skeleton { Name = "object", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var graph = Machine(new Edge { m_eventId = 2, m_toStateId = 1 });
        graph.m_states[0].m_generator = new BGSGamebryoSequenceGenerator { m_name = "object", m_pSequence = "open" };
        graph.m_states[1].m_generator = new hkbReferencePoseGenerator();
        int opens = 0, stops = 0;
        SequenceService service = new((name, delta) =>
        {
            Assert.Equal("open", name);
            Assert.Equal(0, delta);
            opens++;
            return new(0, 1, 1, true,
                [new(0, "1"), new(0, "1"), new(0, "1", ""), new(0, "1", ""), new(.125f, "2")],
                Stop: () => stops++);
        });
        var player = new MachinePlayer(graph, Variables.Empty, _ => throw new InvalidOperationException(), int.Parse,
            activation: GraphActivation.Skyrim, characterRig: rig, sequences: service);
        Assert.True(Assert.Single(player.Sequences).Delayed);
        Assert.Empty(player.StepWrapper(0).WrapperPasses);
        var batch = Assert.Single(player.StepWrapper(.125f).WrapperPasses);
        Assert.Equal(new string?[] { null, "", "" }, batch.Select(e => e.Payload));
        Assert.Equal(0, stops);
        Assert.Equal(1, player.StepWrapper(.125f).WrapperPasses[0][0].TargetState);
        Assert.Empty(player.Sequences);
        Assert.Equal((1, 1), (opens, stops));
    }

    [Fact]
    public void EmbeddedMotionComposesWithTheAbsoluteCharacterFrameOnlyOnGeneration()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        AnimatedReference reference = new(1, Vector3.UnitZ, [default, new(8, 0, 0, 0)]);
        MachinePlayer player = new(Machine(), Variables.Empty, _ => new("clip", rig, new()
        {
            Duration = 1, TrackCount = 1, FrameDuration = 1, FrameCount = 2,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }, reference: reference), int.Parse);
        GraphManager manager = new(new GraphBinding(player, []));
        GraphFrame frame = new(.03125f, new Vector3(900, 0, 0), 80);
        var start = new BoneTransform(new(5, 0, 0), new(0, 0, 1, 0), Vector3.One);
        var first = manager.Step(0, new GraphInput(frame, start)).Publications[0];
        Assert.Equal(4.75f, first.Output!.World.Character.Translation.X);
        Assert.Equal(.25f, first.BufferedRoot.Extracted.Translation.X);
        var predicted = manager.Step(0, new GraphInput(frame)).Publications[0];
        Assert.Equal(2.75f, predicted.BufferedRoot.World.Translation.X);
        var reused = manager.Step(0, new GraphInput(frame)).Publications[0];
        Assert.Null(reused.Update);
        Assert.Equal(predicted.BufferedRoot, reused.BufferedRoot);
        Assert.Equal(-.25f, reused.Output!.World.Event.Translation.X);
    }

    [Fact]
    public void AttachedRagdollRetainsInputWithoutOverwritingStoredMovementOnReuse()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MachinePlayer player = new(Machine(), Variables.Empty, _ => new("clip", rig, new()
        {
            Duration = 1, TrackCount = 1, FrameDuration = 1, FrameCount = 2,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }, reference: new(1, Vector3.UnitZ, [default, new(8, 0, 0, 0)])), int.Parse);
        GraphManager manager = new(new GraphBinding(player, []));
        GraphFrame frame = new(.03125f, new Vector3(900, 0, 0), 80)
            { Ragdoll = new(true, true, true, true, true) };
        var start = BoneTransform.Identity with { Translation = new(7, 0, 0) };
        int calls = 0;
        GraphInput input = new(frame) { TransformSink = _ => calls++ };
        manager.Step(0, input with { Character = start });
        var prediction = manager.Step(0, input).Publications[0];
        var held = manager.Step(0, input with { SuppressEvents = true });
        var p = Assert.Single(held.Publications);
        Assert.True(prediction.RegisterRagdoll);
        Assert.False(p.RegisterRagdoll);
        Assert.Null(p.Update);
        Assert.Null(p.Output);
        Assert.Equal(0, calls);
        Assert.Equal(start, manager.Character(0));
        SyncedMotion prior = new(new(1, 2, 3), default);
        Assert.Equal(prior, prior.Receive(held, [true], default));
        var resumed = manager.Step(0, input with { Frame = frame with { Ragdoll = default } }).Publications[0];
        Assert.Null(resumed.Update);
        Assert.Equal(prediction.BufferedRoot, resumed.BufferedRoot);
        Assert.Equal(1, calls);
        Assert.Equal(p.Weights.X, resumed.Weights.Y);
        Assert.True(resumed.Output!.World.Event.Translation.X > 0);
    }

    [Fact]
    public void MovementTypePersistsUntilTheSelectedNameChangesEvenWithoutAListener()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var words = Variables.Of(("iState", 0f));
        MachinePlayer player = new(Machine(), words, _ => new("clip", rig, new()
        {
            Duration = 1, TrackCount = 1, FrameDuration = 1, FrameCount = 2,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        MovementProfile walk = new("Walk", new(default, default, new(5, 20), default, new(1, 2), 3), default);
        MovementTypeRuntime types = new([walk], new(2, 100, 0, 0, 0, HasMessageInterface: false));
        GraphManager manager = new(new GraphBinding(player, []) { MovementNames = ["Walk", "Walk"] })
            { MovementTypes = types };
        MovementTypeVisit Step() => Assert.Single(manager.Step(0, new GraphInput(new(.03f, null, 0))).MovementVisits);
        var start = Step();
        Assert.True(start.Stored);
        Assert.Null(start.Message);
        types.Input = types.Input with { SpeedMult = 50, HasMessageInterface = true };
        words.Space.Set("iState", 1);
        Assert.False(Step().Stored);
        words.Space.Set("iState", -1);
        var change = Step().Message!.Value;
        Assert.Equal(new Vector2(10, 40), change.Previous.Speeds.Forward);
        Assert.Equal(walk.Speeds.Rotation, change.Previous.Speeds.Rotation);
        Assert.Equal(MovementProfile.Empty, change.Next);
    }

    [Fact]
    public void MissingManagerConsumesOneShotForceBeforeAttachment()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MachinePlayer player = new(Machine(), Variables.Empty, _ => new("clip", rig, new()
        {
            Duration = 1, TrackCount = 1, FrameDuration = 1, FrameCount = 2,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        GraphManager manager = new(new GraphBinding(player, []));
        NpcActions queue = new(new Dictionary<string, IReadOnlyList<ActionIdle?>>(), _ => null);
        queue.Enqueue([97]);
        ActorChannels channels = new(registered: []);
        NpcGraphUpdate Run(uint flags, GraphManager? owner) => manager.StepNpc(
            default(ActorUpdateInput) with { Flags = flags }, new(owner, null, null, false), queue, channels,
            new(default, 0, .03125f), 0, [new(new(.03125f, null, 0, Force: true))]);
        var first = Run(1 << 17, null);
        Assert.True(first.Prepared.Force);
        Assert.Null(first.Frame);
        Assert.Null(Run(first.Prepared.NextFlags, manager).Frame);
        Assert.Equal([97], queue.Pending);
        var attached = Run(1 << 8, manager);
        Assert.Empty(queue.Pending);
        Assert.Empty(attached.Frame!.Graphs.Publications[0].Output!.Pose.Local);
    }

    [Fact]
    public void ActorCallbackDrainsOldAndNewActionsAfterCopyBeforeTheFirstClipUpdate()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var words = Variables.Of(("Speed", 0f));
        MachinePlayer player = new(Machine(new Edge { m_eventId = 1, m_toStateId = 1 }), words,
            _ => new("clip", rig, new()
            {
                Duration = 1, TrackCount = 1, FrameDuration = 1, FrameCount = 2,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity]
            }), int.Parse);
        GraphManager manager = new(new GraphBinding(player, ["Stop", "Start"]));
        ActionActor actor = new(manager, "root", null, false);
        NpcActions actions = new(new Dictionary<string, IReadOnlyList<ActionIdle?>>
        {
            ["root"] = [new("Start"), new("Stop")]
        }, id => id-97, _ => words.Real(0) == 12);
        actions.Enqueue([98]);
        ActorChannels channels = new(registered: ["Speed"]);
        ActorGraphFrame? Run(bool enabled) => manager.StepNpc(enabled, actor, actions, channels,
            new(new(default, 12, default), 0, .03125f), 0, [new(new(.03125f, null, 0))]);
        Assert.Null(Run(false));
        Assert.Equal([98], actions.Pending);
        var frame = Run(true)!;
        Assert.Equal([98, 97], frame.ActionResults.Select(r => r.Id));
        Assert.True(frame.ActionResults[1].Success);
        Assert.Equal([20, 30, 21, 90], frame.Graphs.Updates[0]!.After.Select(e => e.EventId));
        Assert.Empty(actions.Pending);
    }

    [Fact]
    public void RejectedChannelActionsWriteSyncButOnlyConsumedIdlesExcludeLaterRequests()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var words = Variables.Of(("iSyncIdleLocomotion", 0f));
        MachinePlayer player = new(Machine(new Edge { m_eventId = 1, m_toStateId = 1 }), words,
            _ => new("clip", rig, new()
            {
                Duration = 1, TrackCount = 1, FrameDuration = 1, FrameCount = 2,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity]
            }), int.Parse);
        ActionActor actor = new(new(new GraphBinding(player, ["Stop", "Start"])), null, "female.hkx", true);
        ActionIdle start = new("Start", 3);
        ActionIdle stop = new("Stop", 5, start);
        NpcActions actions = new(new Dictionary<string, IReadOnlyList<ActionIdle?>> { ["female.hkx"] = [stop] },
            id => id == 99 ? null : 0);
        actions.Enqueue([97, 99]);
        var results = actions.Drain(actor, result =>
        {
            if (result.Success) actions.Enqueue([98]);
        });
        Assert.Equal([97, 98], results.Select(r => r.Id));
        Assert.True(results[0].Success);
        Assert.Same(stop, results[1].Idle);
        Assert.False(results[1].Success);
        Assert.Equal(new IdleDelay(start, 3), Assert.Single(actions.Delays));
        Assert.Equal(0, words.Word(0));
        Assert.Empty(actions.Pending);
        actions.Enqueue([97]);
        var denied = Assert.Single(actions.Drain(actor with { State = new(Knock: 1) }));
        Assert.Equal(2, denied.Completions);
        Assert.Equal(1, words.Word(0));
    }

    [Fact]
    public void NamedDispatchChangesTheStateImmediatelyButPreservesTheNotificationQueue()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var root = Machine(new Edge { m_eventId = 1, m_toStateId = 1 });
        MachinePlayer player = new(root, Variables.Empty, _ => new("clip", rig, new()
        {
            Duration = 1, TrackCount = 1, FrameDuration = 1, FrameCount = 2,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        GraphManager manager = new(new GraphBinding(player, ["Unused", "Go"]));
        Assert.Equal(0, manager.Notify("Missing"));
        Assert.Equal(0, manager.Notify("Unused"));
        Assert.Equal(1, manager.Notify("Go"));
        Assert.Equal(1, player.Runtime.Current.m_stateId);
        Assert.Equal(0, manager.Notify("Go"));
        Assert.Equal([20, 30, 21], player.PendingEvents.Select(e => e.EventId));
        var first = manager.Step(0, new GraphInput(new(.03125f, null, 0)));
        Assert.Equal([20, 30, 21, 90], first.Updates[0]!.After.Select(e => e.EventId));
        Assert.Empty(player.PendingEvents);
    }

    [Fact]
    public void ActorForceBypassesTheEnableBitButNotTheManagerLookup()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var words = Variables.Of(("Speed", 0));
        MachinePlayer player = new(Machine(), words, _ => new("clip", rig, new()
        {
            Duration = 1, TrackCount = 1, FrameDuration = 1, FrameCount = 2,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        GraphManager manager = new(new GraphBinding(player, []));
        var getter = new ActorGraphWords(words.Space, 1);
        var channels = manager.BindActorChannels(getter, 2);
        ActorChannelInput input = new(new(default, 10, default), 0, .1f);
        GraphInput normal = new(new(.03125f, null, 0));
        GraphInput forced = new(normal.Frame with { Force = true });
        Assert.Null(manager.StepActor(false, true, channels, input, 0, [normal]));
        Assert.Null(manager.StepActor(true, false, channels, input, 0, [forced]));
        Assert.Equal(0, channels.History.Speed);
        Assert.Equal(0, getter.Read("Speed"));
        var first = manager.StepActor(false, true, channels, input, 0, [forced])!;
        Assert.Equal([97], first.Channels.Actions);
        Assert.Equal(BitConverter.SingleToInt32Bits(5), getter.Read("Speed"));
        Assert.Equal(.03125f, first.Graphs.Publications[0].Update);
    }

    [Fact]
    public void ActorChannelRegistrationUsesBothProjectsButOnlyTheAttachedGetterForSeeds()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        GraphBinding Bind(Variables words) => new(new(Machine(), words, _ => new("clip", rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse), []);
        var a = Variables.Of(("Speed", 8), ("Direction", .5f));
        var b = Variables.Of(("Speed", 7), ("TurnDelta", 17));
        GraphManager manager = new(Bind(a), Bind(b));
        var channels = manager.BindActorChannels(new(a.Space, 1), 2);
        Assert.Equal(["Speed", "Direction", "TurnDelta"], channels.Registered.ToArray());
        Assert.Equal(new ChannelHistory(8, .5f, 0), channels.History);
        var frame = channels.Sample(new(default, 0, .1f, Freeze: true));
        GraphInput input = new(new(.03125f, null, 0));
        manager.StepWithChannels(1, frame.Channels, null, input, input);
        Assert.Equal(4, a.Real(0));
        Assert.Equal(4, b.Real(0));
        Assert.Equal(0, b.Real(1));
        Assert.False(a.Space.Has("TurnDelta"));
    }

    [Fact]
    public void ManagerExportsTheSelectedQueueByPayloadIdentityToEverySubscriber()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        GraphBinding Bind(string name)
        {
            var root = Machine();
            var shared = new hkbStringEventPayload { m_data = "Left" };
            root.m_states[0].m_enterNotifyEvents = new() { m_events = [
                new() { m_id = 0, m_payload = shared }, new() { m_id = 0 },
                new() { m_id = 0, m_payload = shared }, new() { m_id = 0 },
                new() { m_id = 0, m_payload = new hkbStringEventPayload { m_data = "Left" } },
                new() { m_id = 1 }
            ] };
            return new(new(root, Variables.Empty, _ => new(name, rig, new() { Duration = 1,
                TrackCount = 1, FrameCount = 2, FrameDuration = 1,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity] }), int.Parse), [name]);
        }
        GraphManager manager = new(Bind("A"), Bind("B"));
        GraphInput input = new(new(.03125f, null, 0));
        var result = manager.Step(1, input, input);
        Assert.Equal([0, 0, 0, 1], result.Updates[0]!.After.Select(e => e.EventId));
        Assert.Equal([0, 0, 0, 1, 1, 1], result.Deliveries.Select(e => e.Recipient));
        Assert.All(result.Deliveries, e => Assert.Equal("B", e.Name));
        Assert.Equal(["Left", "", "Left", "Left", "", "Left"], result.Deliveries.Select(e => e.Payload));
        Assert.Empty(manager.Step(0, input, input).Deliveries);
    }

    [Fact]
    public void WrapperUpdatesBeforeEntryEventsAndDropsOnlyTheSixthBatch()
    {
        var root = Machine();
        for (int i = 0; i < root.m_states.Count; i++)
        {
            var state = root.m_states[i];
            state.m_generator.m_name = i.ToString();
            state.m_transitions = new() { m_transitions = [new() { m_eventId = 20+i, m_toStateId = (i+1)%3 }] };
        }
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, Variables.Empty, g => new(g.m_name, rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity] }), int.Parse);
        var entry = player.StepWrapper(.0625f);
        Assert.Equal("0", Assert.Single(entry.ClipUpdates).Clip);
        Assert.Equal(5, entry.WrapperPasses.Length);
        Assert.Equal([31, 22], entry.DiscardedEvents.Select(e => e.EventId));
        Assert.Empty(entry.Queued);
        Assert.Equal(2, player.Runtime.Current.m_stateId);
        var next = player.StepWrapper(0);
        Assert.Equal(90, Assert.Single(next.After).EventId);
        Assert.Equal("2", Assert.Single(next.ClipUpdates).Clip);
        Assert.Equal(0, player.DirectHorizon.Local);
    }

    [Fact]
    public void DormantGlobalWinnerForcesEntryOnlyOnceAndKeepsItsOwnEffectOnATie()
    {
        var root = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .5f } });
        var child = Machine(new Edge { m_eventId = 2, m_toStateId = 2 });
        root.m_states[1].m_generator = child;
        child.m_wildcardTransitions = new()
        {
            m_transitions = [
                new() { m_eventId = 7, m_toStateId = 1, m_priority = -1, m_flags = 0x500 },
                new() { m_eventId = 7, m_toStateId = 0, m_flags = 0x500 },
                new() { m_eventId = 7, m_toStateId = 2, m_flags = 0x500 }]
        };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, Variables.Of(), g => new("clip", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity] }), int.Parse);
        var entry = player.Step(.0625f, [7]);
        Assert.Equal(0, Assert.Single(entry.NestedLifetimes).EntryIndex);
        Assert.Equal(0, player.Runtime.ActiveCount);
        player.Step(.0625f, [2, 7]);
        Assert.Equal(2, player.Nested!.Id);
    }

    [Fact]
    public void DormantGlobalTestsOnlyThePriorityWinnerEvenWhenLocalConditionsAreDisabled()
    {
        var root = Machine();
        var child = Machine();
        root.m_states[1].m_generator = child;
        child.m_wildcardTransitions = new() { m_transitions = [
            new() { m_eventId = 7, m_toStateId = 1, m_flags = 0x500 },
            new() { m_eventId = 7, m_toStateId = 2, m_flags = 0x500, m_priority = 1,
                m_condition = new hkbExpressionCondition { m_expression = "speed > 10" } }
        ] };
        var words = Variables.Of(("speed", 10f));
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, words, _ => new("clip", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 1, FrameDuration = 1,
                Transforms = [BoneTransform.Identity] }), int.Parse);
        var blocked = player.Step(.0625f, [7]).Before[^1];
        Assert.False(blocked.GlobalCondition);
        Assert.Null(blocked.Global);
        Assert.Null(player.Nested);
        words.Set(0, 11f);
        var accepted = player.Step(.0625f, [7, 7]).Before;
        Assert.True(accepted[^2].GlobalCondition);
        Assert.Null(accepted[^1].GlobalCondition);
        Assert.Equal(2, player.Nested!.Id);
    }

    [Fact]
    public void CompetingGlobalCutsLeaveAnUnvisitedEntryForTheNextActivation()
    {
        var root = Machine(new Edge { m_eventId = 1, m_toStateId = 1 });
        root.m_states[2].m_transitions = new() { m_transitions = [new() { m_eventId = 3, m_toStateId = 0 }] };
        for (int i = 1; i <= 2; i++)
        {
            var child = Machine();
            child.m_name = $"child{i}";
            child.m_wildcardTransitions = new() { m_transitions = [new()
                { m_eventId = 7, m_toStateId = i, m_flags = 0x500, m_priority = (short)(2-i) }] };
            root.m_states[i].m_generator = child;
        }
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, Variables.Of(), _ => new("clip", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 1, FrameDuration = 1,
                Transforms = [BoneTransform.Identity] }), int.Parse);
        var step = player.Step(.0625f, [7]);
        Assert.Equal(["child1", "child2"], step.Before[^1].GlobalAttempts!.Select(a => a.Owner));
        Assert.Equal("child2", Assert.Single(step.NestedLifetimes).Machine);
        Assert.Equal(2, player.Nested!.Id);
        player.Step(.0625f, [3, 1]);
        Assert.Equal("child1", player.Nested!.Machine);
        Assert.Equal(1, player.Nested.Id);
    }

    [Fact]
    public void CompetingGlobalEffectsKeepSeparateLiveParentAndOwnerDurations()
    {
        static hkbBlendingTransitionEffect Effect(int index) => new()
        {
            m_variableBindingSet = new() { m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_memberPath = "duration", m_variableIndex = index, m_bitIndex = -1 }] }
        };
        var root = Machine();
        root.m_states[1].m_transitions = new() { m_transitions = [new()
            { m_eventId = 4, m_toStateId = 2, m_priority = 1, m_transition = Effect(1) }] };
        var shared = Effect(0);
        for (int i = 1; i <= 2; i++)
        {
            var child = Machine();
            child.m_wildcardTransitions = new() { m_transitions = [new()
                { m_eventId = 7, m_toStateId = 1, m_flags = 0xf00, m_transition = shared }] };
            root.m_states[i].m_generator = child;
        }
        var words = Variables.Of(("owner", .25f), ("parent", .375f));
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, words, _ => new("clip", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 1, FrameDuration = 1,
                Transforms = [BoneTransform.Identity] }), int.Parse);
        player.Step(.0625f, [7]);
        Assert.Equal([.25f, .375f], player.Runtime.ActiveDurations);
        words.Set(0, .1875f);
        player.Step(.0625f, []);
        Assert.Equal([.0625f, .25f], player.Runtime.ActiveRemaining);
        player.Step(.0625f, []);
        Assert.Equal([2], player.Runtime.ActiveTargets);
        Assert.Equal(0, shared.m_duration);
    }

    [Fact]
    public void CompetingSpellsPublishSharedCastingOnlyOnceAndReleaseItAfterBothRetire()
    {
        var root = Machine();
        root.m_states[0].m_generator = Machine();
        root.m_states[2].m_transitions = new() { m_transitions = [new()
            { m_eventId = 8, m_toStateId = 0, m_transition = new hkbBlendingTransitionEffect { m_duration = .125f } }] };
        var casting = new BSIsActiveModifier
        {
            m_enable = true, m_userData = 2, m_variableBindingSet = new() { m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_memberPath = "bIsActive0", m_bitIndex = -1, m_variableIndex = 0 }] }
        };
        for (int i = 1; i <= 2; i++)
        {
            var child = Machine();
            child.m_wildcardTransitions = new() { m_transitions = [new()
                { m_eventId = 7, m_toStateId = i, m_flags = 0xd00,
                    m_transition = new hkbBlendingTransitionEffect { m_duration = .125f } }] };
            root.m_states[i].m_generator = new hkbModifierGenerator { m_modifier = casting, m_generator = child };
        }
        var words = Variables.Of(new hkbBehaviorGraph
            { m_data = new() { m_variableInfos = [new() { m_type = (sbyte)VariableType.VARIABLE_TYPE_BOOL }] } });
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, words, _ => new("clip", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 1, FrameDuration = 1,
                Transforms = [BoneTransform.Identity] }), int.Parse);
        Assert.Equal([ModifierPass.Activate, ModifierPass.Update], player.Step(.0625f, [7]).Writes.Select(w => w.Pass));
        Assert.Equal(ModifierPass.Update, Assert.Single(player.Step(.0625f, []).Writes).Pass);
        player.Step(.0625f, [8]);
        Assert.True(words.Bool(0));
        Assert.Equal([ModifierPass.Update, ModifierPass.Deactivate], player.Step(.0625f, []).Writes.Select(w => w.Pass));
        Assert.False(words.Bool(0));
    }

    [Fact]
    public void DormantEntryBypassesInitiationButLocalReturnWaitsForTheChildUpdate()
    {
        var root = Machine();
        var child = Machine(new Edge { m_eventId = 2, m_toStateId = 1 });
        root.m_states[1].m_generator = child;
        child.m_wildcardTransitions = new() { m_transitions = [new()
        {
            m_eventId = 7, m_toStateId = 0, m_flags = 0xd02,
            m_initiateInterval = new() { m_enterEventId = 8, m_exitEventId = 9 }
        }] };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, Variables.Of(), g => new(g == child.m_states[0].m_generator ? "a" : "b", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 1, FrameDuration = 1,
                Transforms = [BoneTransform.Identity] }), int.Parse);
        List<int> slots = [];
        player.Descriptors[child].UpdatingState += slots.Add;
        player.Step(.0625f, [7]);
        Assert.Equal(0, player.Nested!.Id);
        player.Step(.0625f, [2, 7]);
        Assert.Equal(1, player.Nested!.Id);
        Assert.Equal([0], player.Nested.Pending);
        var result = player.Step(.0625f, [8]);
        Assert.Equal([0, 1, 1], slots); // the pending target becomes current after this update
        Assert.Equal("b", Assert.Single(result.ClipUpdates).Clip);
        Assert.Equal(("a", 0f), Assert.Single(player.ActiveClocks));
        Assert.Empty(player.Nested!.Pending);
        Assert.Equal(0, player.Nested.TimeInState);
        Assert.Equal([31, 20, 90], result.After.Select(e => e.EventId));
    }

    [Fact]
    public void DormantSiblingCanInterruptProtectedFadeAndKeepItsOwnProtection()
    {
        var blend = new hkbBlendingTransitionEffect { m_duration = .25f, m_eventMode = 1 };
        var root = Machine(new Edge { m_eventId = 1, m_toStateId = 1, m_priority = 5,
            m_flags = 4, m_transition = blend });
        root.m_states[1].m_generator = Machine();
        root.m_states[1].m_transitions = new() { m_transitions = [new()
            { m_eventId = 4, m_toStateId = 2, m_priority = 2, m_transition = blend }] };
        root.m_states[2].m_transitions = new() { m_transitions = [new()
            { m_eventId = 3, m_toStateId = 0, m_priority = 10 }] };
        var sibling = Machine();
        root.m_states[2].m_generator = sibling;
        sibling.m_wildcardTransitions = new() { m_transitions = [new()
            { m_eventId = 7, m_toStateId = 1, m_priority = -1, m_flags = 0xd04 }] };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, Variables.Of(), _ => new("clip", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 1, FrameDuration = 1,
                Transforms = [BoneTransform.Identity] }), int.Parse);
        player.Step(.0625f, [1]);
        player.Step(.0625f, [7]);
        Assert.Equal([1, 2], player.Runtime.ActiveTargets);
        player.Step(.0625f, [3]);
        Assert.Equal(2, player.Runtime.Current.m_stateId);
        player.Step(.125f, []);
        player.Step(.0625f, [3]);
        Assert.Equal(0, player.Runtime.Current.m_stateId);
    }

    [Fact]
    public void EventlessGlobalDoesNotPollItsGuardInEitherQueuePass()
    {
        var root = Machine(new Edge { m_eventId = 1, m_toStateId = 1 });
        var child = Machine();
        root.m_states[1].m_generator = child;
        child.m_wildcardTransitions = new() { m_transitions = [new()
            { m_eventId = -1, m_toStateId = 2, m_flags = 0xc00,
                m_condition = new hkbExpressionCondition { m_expression = "rand01() >= 0" } }] };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var words = Variables.Of();
        words.Space.RandomState = 37;
        var player = new MachinePlayer(root, words, _ => new("clip", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 1, FrameDuration = 1,
                Transforms = [BoneTransform.Identity] }), int.Parse);
        player.Step(.0625f, []);
        Assert.Null(player.Nested);
        player.Step(.0625f, [1]);
        player.Step(.0625f, [7]);
        Assert.Equal(0, player.Nested!.Id);
        Assert.Equal(37u, words.Space.RandomState);
    }

    [Fact]
    public void ParentBlendLookupIgnoresEventIdButHonorsItsOwnGateAndCondition()
    {
        var root = Machine(new Edge { m_eventId = 1, m_toStateId = 1, m_priority = 1, m_flags = 1,
            m_triggerInterval = new() { m_enterEventId = 44, m_exitEventId = 45 },
            m_condition = new hkbExpressionCondition { m_expression = "speed > 10" },
            m_transition = new hkbBlendingTransitionEffect { m_name = "parent", m_duration = .125f } });
        var child = Machine();
        root.m_states[1].m_generator = child;
        root.m_states[1].m_transitions = new() { m_transitions = [new() { m_eventId = 8, m_toStateId = 0 }] };
        child.m_wildcardTransitions = new() { m_transitions = [new()
            { m_eventId = 7, m_toStateId = 1, m_flags = 0x500 }] };
        var words = Variables.Of(("speed", 0f));
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, words, _ => new("clip", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 1, FrameDuration = 1,
                Transforms = [BoneTransform.Identity] }), int.Parse);
        Assert.Null(player.Step(.0625f, [44, 7]).Before[^1].Global!.Value.Effect);
        words.Set(0, 20f);
        Assert.Null(player.Step(.0625f, [8, 44, 45, 7]).Before[^1].Global!.Value.Effect);
        Assert.Equal("parent", player.Step(.0625f, [8, 44, 7]).Before[^1].Global!.Value.Effect);
    }

    [Fact]
    public void ParentEffectOverrideKeepsBothGlobalAndNestedDestinationIds()
    {
        var root = Machine(new Edge { m_eventId = 1, m_toStateId = 1, m_priority = 1,
            m_transition = new hkbBlendingTransitionEffect { m_name = "parent", m_duration = .25f } });
        var owner = Machine();
        var child = Machine();
        root.m_states[1].m_generator = owner;
        owner.m_states[2].m_generator = child;
        child.m_states[1].m_stateId = 31;
        owner.m_wildcardTransitions = new() { m_transitions = [new()
            { m_eventId = 7, m_toStateId = 2, m_toNestedStateId = 31, m_flags = 0x2d00 }] };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, Variables.Of(), _ => new("clip", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 1, FrameDuration = 1,
                Transforms = [BoneTransform.Identity] }), int.Parse);
        var step = player.Step(.0625f, [7]);
        Assert.Equal("parent", step.Before[^1].Global!.Value.Effect);
        Assert.Equal([2, 1], step.NestedLifetimes.Select(l => l.EntryIndex));
        Assert.Equal(31, player.Nested!.Child!.Id);
    }

    [Fact]
    public void DormantGlobalStopsAtTheFirstLiveAncestorAndConsumesEachIndexOnce()
    {
        var root = Machine();
        var parent = Machine();
        var owner = Machine();
        root.m_name = "root";
        parent.m_name = "parent";
        owner.m_name = "owner";
        root.m_states[1].m_generator = parent;
        parent.m_states[2].m_generator = owner;
        parent.m_states[2].m_stateId = 12;
        parent.m_states[2].m_transitions = new() { m_transitions = [new() { m_eventId = 8, m_toStateId = 0 }] };
        owner.m_wildcardTransitions = new() { m_transitions = [new() { m_eventId = 7, m_toStateId = 1, m_flags = 0x500 }] };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, Variables.Of(), g => new("clip", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity] }), int.Parse);
        var first = player.Step(.0625f, [7, 7]);
        Assert.Equal(new GlobalDispatch("owner", "root", 1, null), first.Before[^2].Global);
        Assert.Null(first.Before[^1].Global);
        Assert.Equal([2, 1], first.NestedLifetimes.Select(l => l.EntryIndex));
        Assert.Equal(12, player.Nested!.Id);
        var second = player.Step(.0625f, [8, 7]);
        Assert.Equal(new GlobalDispatch("owner", "parent", 12, null), second.Before[^1].Global);
        Assert.Null(second.Before[^1].TargetState);
        Assert.Equal(1, player.Nested!.Child!.Id);
        Assert.Equal(.125f, player.Runtime.TimeInState);
    }

    [Fact]
    public void IndependentMachineAndClipRecordsAdvanceInDescriptorOrder()
    {
        var root = Machine();
        var a = Machine();
        var b = Machine();
        a.m_name = "left";
        b.m_name = "right";
        a.m_states[0].m_generator!.m_name = "a";
        b.m_states[0].m_generator!.m_name = "b";
        root.m_states[0].m_generator = new hkbBlenderGenerator
        {
            m_indexOfSyncMasterChild = -1,
            m_children = [new() { m_generator = new hkbClipGenerator { m_name = "base" }, m_weight = 1, m_worldFromModelWeight = 1 },
                          new() { m_generator = a, m_weight = .5f },
                          new() { m_generator = new hkbClipGenerator { m_name = "overlay" }, m_weight = 1 },
                          new() { m_generator = b, m_weight = 1 }]
        };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        string[] names = ["base", "a", "overlay", "b"];
        var player = new MachinePlayer(root, Variables.Empty, g => new(g.m_name, rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity] }, cues: [new(g.m_name, .03)]),
            n => Array.IndexOf(names,n) + 60, activation: GraphActivation.Skyrim);
        Assert.Empty(player.PendingEvents);
        var frame = player.StepWrapper(.0625f);
        Assert.Equal(names, frame.ClipUpdates.Select(u => u.Clip));
        Assert.Equal(names, player.ActiveClocks.Select(c => c.Clip));
        Assert.Equal([60, 61, 62, 63], frame.After.Select(d => d.EventId));
        Assert.Equal(["left", "right"], frame.NestedUpdates.Select(u => u.Machine));
        player.StepWrapper(0);
        Assert.All(player.ActiveClocks, c => Assert.Equal(.0625f,c.Local));
    }

    [Fact]
    public void OffsetProviderRetriesOnlyOnUpdateAndReleasesAcquiredSlotsOnExit()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MotionClip Clip(string name, bool additive) => new(name, rig, new()
        {
            Duration = 1, FrameDuration = 1, FrameCount = 2, TrackCount = 1,
            Transforms = [BoneTransform.Identity, new(Vector3.UnitX, Quaternion.Identity, Vector3.One)]
        }, additive: additive);
        var adjustment = Clip("private", true);
        var root = Machine();
        var words = Variables.Of(("slot", 0f));
        var basis = new hkbClipGenerator { m_name = "basis" };
        var asset = new hkbClipGenerator { m_name = "private" };
        root.m_states[0].m_generator = new hkbManualSelectorGenerator
        {
            m_variableBindingSet = new() { m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_memberPath = "selectedGeneratorIndex", m_bitIndex = -1 }] },
            m_generators = [new BSOffsetAnimationGenerator { m_pDefaultGenerator = basis,
                m_pOffsetClipGenerator = asset, m_fOffsetRangeEnd = 1 }, basis]
        };
        int requests = 0, releases = 0, lookups = 0;
        var player = new MachinePlayer(root, words, c =>
        {
            Assert.Same(basis, c);
            return Clip("basis", false);
        }, int.Parse, offsetBinding: c =>
        {
            Assert.Same(asset, c);
            return new(() => ++lookups == 1 ? null : adjustment, () => ++requests == 2, () => releases++);
        });
        Assert.Equal(0, player.Snapshot().Local[0].Translation.X);
        Assert.Equal((1, 0, 0), (requests, lookups, releases));
        Assert.Equal(.125f, player.StepWrapper(.125f).Pose.Local[0].Translation.X);
        Assert.Equal(1.25f, player.StepWrapper(.125f).Pose.Local[0].Translation.X);
        Assert.Equal(1.25f, player.Snapshot().Local[0].Translation.X);
        words.Set(0, 1f);
        Assert.Equal(.375f, player.StepWrapper(.125f).Pose.Local[0].Translation.X);
        Assert.Equal((2, 2, 1), (requests, lookups, releases));
        words.Set(0, 0f);
        player.StepWrapper(.125f);
        words.Set(0, 1f);
        player.StepWrapper(.125f);
        Assert.Equal((4, 2, 1), (requests, lookups, releases));
        Assert.Equal("basis", Assert.Single(player.ActiveClocks).Clip);
    }

    [Fact]
    public void OffsetSelectorRetainsOneMachineAndResamplesOnReactivation()
    {
        var words = Variables.Of(("slot", 0f), ("adjust", 0f));
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var child = Machine();
        child.m_states[0].m_generator!.m_name = "base";
        var offset = new BSOffsetAnimationGenerator
        {
            m_pDefaultGenerator = child, m_pOffsetClipGenerator = new hkbClipGenerator { m_name = "asset" },
            m_fOffsetRangeEnd = 1, m_variableBindingSet = new() { m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_memberPath = "fOffsetVariable", m_variableIndex = 1, m_bitIndex = -1 }] }
        };
        var root = Machine();
        root.m_states[0].m_generator = new hkbManualSelectorGenerator
        {
            m_variableBindingSet = new() { m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_memberPath = "selectedGeneratorIndex", m_bitIndex = -1 }] },
            m_generators = [offset, child, new BSBoneSwitchGenerator
            {
                m_pDefaultGenerator = child,
                m_ChildrenA = [new() { m_pGenerator = offset, m_spBoneWeight = new() { m_boneWeights = [1] } }]
            }]
        };
        var player = new MachinePlayer(root, words, c => new(c.m_name, rig, new()
        {
            Duration = 1, FrameDuration = .25f, FrameCount = 5, TrackCount = 1,
            Transforms = Enumerable.Range(0, 5).Select(i => new BoneTransform(
                (c.m_name == "asset" ? i : 10) * Vector3.UnitX, Quaternion.Identity, Vector3.One)).ToArray()
        }, additive: c.m_name == "asset"), int.Parse);
        int step = 0;
        foreach (var (slot, value, x) in new[] { (0, .125f, 11f), (1, .125f, 10f),
                     (0, .125f, 11.375f), (2, .5f, 12.5f), (1, .5f, 10f) })
        {
            words.Set(0, (float)slot);
            words.Set(1, value);
            var frame = player.StepWrapper(.125f);
            Assert.Empty(frame.NestedLifetimes);
            Assert.Equal("base", Assert.Single(frame.ClipUpdates).Clip);
            Assert.Equal(++step*.125f, Assert.Single(player.ActiveClocks).Local);
            Assert.Equal(x, frame.Pose.Local[0].Translation.X);
            Assert.Equal(x, player.Snapshot().Local[0].Translation.X);
        }
    }

    [Fact]
    public void VariableClipMembershipKeepsWrappedMachineAndItsClock()
    {
        var words = Variables.Of(("weight", 0f));
        var child = Machine();
        child.m_states[0].m_generator!.m_name = "base";
        var root = Machine();
        root.m_states[0].m_generator = new hkbBlenderGenerator
        {
            m_indexOfSyncMasterChild = -1,
            m_children = [new()
            {
                m_generator = new hkbClipGenerator { m_name = "layer" }, m_weight = 1,
                m_variableBindingSet = new() { m_indexOfBindingToEnable = -1,
                    m_bindings = [new() { m_memberPath = "weight", m_bitIndex = -1 }] }
            }, new()
            {
                m_weight = 1, m_worldFromModelWeight = 1,
                m_generator = new hkbModifierGenerator { m_generator = child,
                    m_modifier = new hkbModifierList { m_enable = true } }
            }]
        };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, words, c => new(c.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        for (int step = 1; step <= 4; step++)
        {
            words.Set(0, step == 3 ? 0f : .75f);
            var frame = player.StepWrapper(.125f);
            Assert.Empty(frame.NestedLifetimes);
            Assert.Equal(step is 2 or 3 ? new[] { "layer", "base" } : ["base"], frame.ClipUpdates.Select(c => c.Clip));
            Assert.Equal(step*.125f, player.ActiveClocks.Single(c => c.Clip == "base").Local);
        }
        Assert.Equal(0, player.ActiveClocks.Single(c => c.Clip == "layer").Local);
    }

    [Fact]
    public void MixedFadeTransfersOnlyTheCommonMachineWhenItsIndexChanges()
    {
        var root = Machine(new Edge { m_eventId = 7, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .25f } });
        var shared = Machine();
        var outgoing = Machine();
        shared.m_name = "shared";
        outgoing.m_name = "outgoing";
        shared.m_states[0].m_generator!.m_name = "kept";
        outgoing.m_states[0].m_generator!.m_name = "retired";
        static hkbBlenderGenerator Mix(params hkbGenerator[] children) => new()
        {
            m_indexOfSyncMasterChild = -1,
            m_children = children.Select(g => new hkbBlenderGeneratorChild
                { m_generator = g, m_weight = 1, m_worldFromModelWeight = 1 }).ToArray()
        };
        root.m_states[0].m_generator = Mix(shared, outgoing, new hkbClipGenerator { m_name = "old" });
        root.m_states[1].m_generator = Mix(new hkbClipGenerator { m_name = "new" }, shared,
            new hkbClipGenerator { m_name = "base" });
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, Variables.Empty, c => new(c.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        player.Step(.125f, []);
        var fade = player.Step(.125f, [7]);
        Assert.Equal(["new", "kept", "base", "retired", "old"], fade.ClipUpdates.Select(u => u.Clip));
        Assert.Equal(["shared", "outgoing"], fade.NestedUpdates.Select(u => u.Machine));
        Assert.DoesNotContain(fade.NestedLifetimes, l => l.Machine == "shared");
        player.Step(.125f, []);
        var stable = player.Step(.125f, []);
        Assert.Equal(["new", "kept", "base"], player.ActiveClocks.Select(c => c.Clip));
        Assert.Equal(.5f, player.ActiveClocks.Single(c => c.Clip == "kept").Local);
        Assert.Equal("shared", Assert.Single(stable.NestedUpdates).Machine);
    }

    [Fact]
    public void ParallelMachinesUseTheLastDescriptorForEntryAndTheFirstForTiming()
    {
        var root = Machine(new Edge { m_eventId = 7, m_toStateId = 1, m_flags = 8192, m_toNestedStateId = 2 });
        var upper = Machine();
        var lower = Machine();
        upper.m_name = "upper";
        lower.m_name = "lower";
        root.m_states[1].m_generator = new hkbBlenderGenerator
        {
            m_flags = 1, m_indexOfSyncMasterChild = 0,
            m_children = [new() { m_generator = upper, m_weight = 1 },
                          new() { m_generator = lower, m_weight = 1, m_worldFromModelWeight = 1 }]
        };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MotionClip Resolve(hkbClipGenerator clip)
        {
            bool slow = ReferenceEquals(clip, lower.m_states[2].m_generator);
            float duration = slow ? 2 : 1;
            return new(slow ? "lower2" : "other", rig, new()
            {
                Duration = duration, TrackCount = 1, FrameCount = 2, FrameDuration = duration,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity]
            });
        }
        var player = new MachinePlayer(root, Variables.Of(), Resolve, int.Parse);
        var frame = player.Step(.125f, [7], predictionOffset: 0);
        Assert.Equal(0, player.Nested!.Id);
        Assert.Equal(2, player.Nested.Sibling!.Id);
        Assert.Equal("lower2", Assert.Single(frame.Seeks).Clip);
        Assert.Equal(new[] { .125f, .25f }, frame.NestedUpdates.Select(u => u.Delta));
        Assert.Equal(new[] { 0f, 1f }, frame.Entries.Select(e => e.Motion.Weight));
    }

    [Fact]
    public void BodyAndCameraShareOneChangingChildAndRetireItOnce()
    {
        var root = Machine(new Edge { m_eventId = 8, m_toStateId = 1 });
        var body = Machine();
        var camera = Machine();
        var common = Machine(new Edge { m_eventId = 7, m_toStateId = 1 });
        body.m_name = "body";
        camera.m_name = "camera";
        common.m_name = "common";
        body.m_states[0].m_generator = camera.m_states[0].m_generator = common;
        root.m_states[0].m_generator = new BSBoneSwitchGenerator
        {
            m_pDefaultGenerator = body,
            m_ChildrenA = [new() { m_pGenerator = camera, m_spBoneWeight = new() { m_boneWeights = [1] } }]
        };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, Variables.Of(), clip => new(
            clip == common.m_states[1].m_generator ? "changed" : "other", rig, new()
            {
                Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity]
            }), int.Parse);
        var step = player.Step(.125f, [7], predictionOffset: 0);
        Assert.Equal(["common", "body", "camera"], step.NestedUpdates.Select(u => u.Machine));
        Assert.Equal("changed", Assert.Single(step.ClipUpdates).Clip);
        Assert.Equal(1, Assert.Single(step.Entries).Motion.Weight);
        Assert.Equal(.125, Assert.Single(step.Pose.Clocks).Local);
        var exit = player.Step(.125f, [8]);
        Assert.Equal(["common", "body", "camera"], exit.NestedLifetimes.Select(l => l.Machine));
        Assert.Equal("changed", Assert.Single(exit.Deactivated));
    }

    [Fact]
    public void SharedMachineAdvancesOnceAndKeepsPlayingWhenTheTurnPathLeaves()
    {
        var root = Machine();
        var upper = Machine();
        var lower = Machine(new Edge { m_eventId = 7, m_toStateId = 1 });
        lower.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = upper, m_modifier = new hkbRotateCharacterModifier
            {
                m_enable = true, m_axisOfRotation = Vector4.UnitZ, m_degreesPerSecond = 90, m_speedMultiplier = 1
            }
        };
        root.m_states[0].m_generator = new hkbBlenderGenerator
        {
            m_flags = 1, m_indexOfSyncMasterChild = 0,
            m_children = [new() { m_generator = upper, m_weight = 1 },
                          new() { m_generator = lower, m_weight = 1, m_worldFromModelWeight = 1 }]
        };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, Variables.Of(), clip => new(
            ReferenceEquals(clip, upper.m_states[0].m_generator) ? "shared" : "other", rig, new()
            {
                Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity]
            }), int.Parse);
        var first = player.Step(.125f, [], predictionOffset: 0);
        Assert.Equal("shared", Assert.Single(first.ClipUpdates).Clip);
        Assert.Single(first.Entries);
        Assert.Equal(MathF.PI / 16, Assert.Single(first.Turns).Radians);
        Assert.True(first.Pose.WorldFromIdentity!.Value.Rotation.Z > 0);
        var next = player.Step(.125f, [7]);
        Assert.Empty(next.Deactivated);
        Assert.Empty(next.Turns);
        Assert.Equal(.25f, player.ActiveClocks.Single(c => c.Clip == "shared").Local);
        Assert.Equal(Quaternion.Identity, next.Pose.WorldFromIdentity!.Value.Rotation);
    }

    [Fact]
    public void SelectorFinishesTheOldMachineUpdateBeforeConsumingTheOtherMachinesEntry()
    {
        var root = Machine(new Edge { m_eventId = 7, m_toStateId = 1, m_flags = 8192, m_toNestedStateId = 2 });
        var first = Machine();
        var second = Machine();
        first.m_name = "first";
        second.m_name = "second";
        root.m_states[1].m_generator = new hkbManualSelectorGenerator
        {
            m_generators = [first, second],
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_bitIndex = -1, m_memberPath = "selectedGeneratorIndex", m_variableIndex = 0 }]
            }
        };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var words = Variables.Of(("slot", 0f));
        var player = new MachinePlayer(root, words, clip => new(
            ReferenceEquals(clip, second.m_states[2].m_generator) ? "forced" : "other", rig, new()
            {
                Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity]
            }), int.Parse);
        Assert.Null(Assert.Single(player.Step(.125f, [7]).NestedLifetimes).EntryIndex);
        words.Set(0, 1f);
        var switched = player.Step(.125f, []);
        Assert.Equal("first", Assert.Single(switched.NestedUpdates).Machine);
        Assert.Equal(new[] { new NestedLifetime("second", true, 2), new NestedLifetime("first", false, null) },
            switched.NestedLifetimes);
        Assert.Equal(("forced", 0f), Assert.Single(player.ActiveClocks));
        words.Set(0, 0f);
        player.Step(.125f, []);
        words.Set(0, 1f);
        player.Step(.125f, []);
        Assert.Equal(0, player.Nested!.Id);
    }

    [Fact]
    public void BypassingAndReenteringTheTurnMachinePreservesBothHandControls()
    {
        var root = Machine();
        var turn = Machine();
        var left = new hkbClipGenerator { m_name = "left" };
        var right = new hkbClipGenerator { m_name = "right" };
        var hands = new hkbManualSelectorGenerator
        {
            m_generators = [new BSBoneSwitchGenerator
            {
                m_pDefaultGenerator = right,
                m_ChildrenA = [new() { m_pGenerator = left, m_spBoneWeight = new() { m_boneWeights = [1] } }]
            }]
        };
        turn.m_states[0].m_generator = hands;
        root.m_states[0].m_generator = new hkbManualSelectorGenerator
        {
            m_generators = [turn, hands],
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_bitIndex = -1, m_memberPath = "selectedGeneratorIndex", m_variableIndex = 0 }]
            }
        };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var words = Variables.Of(("slot", 0f));
        var player = new MachinePlayer(root, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, new(Vector3.UnitX, Quaternion.Identity, Vector3.One)]
        }, rate: g == left ? 2 : 1, cues: g == left ? [new("42", .625)] : []), int.Parse);
        player.Step(.125f, []);
        foreach (int slot in new[] { 1, 0 })
        {
            words.Set(0, (float)slot);
            var step = player.Step(.125f, [], predictionOffset: 0);
            Assert.Equal(slot == 0, Assert.Single(step.NestedLifetimes).Entering);
            Assert.Empty(step.Activated);
            Assert.Empty(step.Deactivated);
            Assert.Equal(["right", "left"], step.ClipUpdates.Select(u => u.Clip));
            Assert.Equal([1f, 0f], step.Entries.Select(e => e.Motion.Weight));
            Assert.Equal(slot == 1 ? .5f : .75f, step.Pose.Local[0].Translation.X);
            Assert.Equal(slot == 0, step.After.Any(e => e.EventId == 42));
        }
        Assert.Equal([.375f, .75f], player.ActiveControls.Select(c => c.Elapsed));
    }

    [Fact]
    public void DirectionalAttackSeeksInReverseAndRetiresAfterTheNewArmsPublish()
    {
        static hkbStateMachine Arm(string name)
        {
            var arm = Machine();
            arm.m_name = name;
            arm.m_states = [arm.m_states[0]];
            arm.m_states[0].m_generator = new hkbClipGenerator { m_name = name };
            arm.m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_memberPath = "isActive", m_bitIndex = -1, m_variableIndex = 2 }]
            };
            return arm;
        }
        static hkbVariableBindingSet Input(int index) => new()
        {
            m_indexOfBindingToEnable = -1,
            m_bindings = [new() { m_memberPath = "blendParameter", m_bitIndex = -1, m_variableIndex = index }]
        };
        var directions = new hkbBlenderGenerator
        {
            m_flags = 49, m_indexOfSyncMasterChild = -1, m_maxCyclicBlendParameter = 1,
            m_variableBindingSet = Input(1),
            m_children = [
                new() { m_generator = Arm("forward"), m_worldFromModelWeight = 1 },
                new() { m_generator = Arm("left"), m_weight = .75f, m_worldFromModelWeight = 1 },
                new() { m_generator = Arm("right"), m_weight = .25f, m_worldFromModelWeight = 1 }
            ]
        };
        var root = Machine();
        root.m_states[0].m_generator = new hkbBlenderGenerator
        {
            m_flags = 17, m_indexOfSyncMasterChild = -1, m_variableBindingSet = Input(0),
            m_children = [
                new() { m_generator = Arm("standing"), m_worldFromModelWeight = 1 },
                new() { m_generator = directions, m_weight = 1, m_worldFromModelWeight = 1 }
            ]
        };
        var words = Variables.Of(new hkbBehaviorGraph
        {
            m_data = new() { m_variableInfos = [new() { m_type = 4 }, new() { m_type = 4 }, new() { m_type = 0 }] }
        });
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        words.Set(0, 1f);
        words.Set(1, .5f);
        var change = player.Step(.125f, []);
        Assert.Equal("standing", Assert.Single(change.ClipUpdates).Clip);
        Assert.Equal(["left", "right"], change.Activated);
        Assert.Equal(["left", "right", "right", "left"], change.Seeks.Select(s => s.Clip));
        Assert.Equal([.125f, .125f], player.ActiveClocks.Select(c => c.Local));
        Assert.Equal([1, 1, 1, 0], change.MachineWrites.Select(w => w.Value));
        Assert.False(words.Bool(2));
        var next = player.Step(.125f, []);
        Assert.Equal(["left", "right"], next.ClipUpdates.Select(u => u.Clip));
        Assert.Empty(next.Seeks);
        Assert.True(words.Bool(2));
    }

    [Fact]
    public void CueBypassesLatchWithoutRestartingTheSharedAttackMachine()
    {
        var root = Machine(new Edge { m_eventId = 7, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_selfTransitionMode = 1 } });
        var attack = Machine();
        attack.m_states[0].m_generator = new hkbClipGenerator { m_name = "attack" };
        var pair = new hkbBlenderGenerator
        {
            m_indexOfSyncMasterChild = -1,
            m_children = [
                new() { m_generator = attack, m_weight = 1, m_worldFromModelWeight = 1 },
                new() { m_generator = new hkbClipGenerator { m_name = "walk" }, m_weight = 1, m_worldFromModelWeight = 1 }
            ]
        };
        var split = new hkbBlenderGenerator
        {
            m_flags = 17, m_indexOfSyncMasterChild = -1, m_blendParameter = .375f,
            m_children = [
                new() { m_generator = attack, m_worldFromModelWeight = 1 },
                new() { m_generator = pair, m_weight = 1, m_worldFromModelWeight = 1 }
            ]
        };
        root.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = split, m_modifier = new BSIsActiveModifier
            {
                m_enable = true, m_userData = 2, m_variableBindingSet = new()
                {
                    m_indexOfBindingToEnable = -1,
                    m_bindings = [new() { m_memberPath = "bIsActive0", m_bitIndex = -1, m_variableIndex = 0 }]
                }
            }
        };
        root.m_states[1].m_generator = split;
        var words = Variables.Of(new hkbBehaviorGraph
        {
            m_data = new() { m_variableInfos = [new() { m_type = (sbyte)VariableType.VARIABLE_TYPE_BOOL }] }
        });
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }, cues: g.m_name == "attack" ? [new("7", .2), new("8", .3)] : []), int.Parse, TransitionEvents.IgnoreFrom);
        player.Step(.125f, []);
        var hit = player.Step(.125f, []);
        Assert.Equal(1, Assert.Single(hit.After.Where(e => e.EventId == 7)).TargetState);
        Assert.Equal(1, player.Runtime.ActiveCount);
        Assert.True(words.Bool(0));
        Assert.Empty(hit.NestedLifetimes);
        Assert.Equal([0f, 0f], player.Collect(0).Select(c => c.Motion.Weight));
        var next = player.Step(.125f, []);
        Assert.Equal([true, false], next.Writes.Select(w => w.Value));
        Assert.Single(next.After.Where(e => e.EventId == 8));
        Assert.Empty(next.NestedLifetimes);
        Assert.Equal(["attack", "walk"], next.ClipUpdates.Select(u => u.Clip));
        Assert.Equal([.375f, .375f], player.ActiveControls.Select(c => c.Local));
        Assert.Equal([.625f, .375f], player.Collect(0).Select(c => c.Motion.Weight));
    }

    [Fact]
    public void AContinuingMachineKeepsItsForcedIndexUntilBlendReentry()
    {
        var root = Machine(
            new Edge { m_eventId = 7, m_toStateId = 0, m_toNestedStateId = 2, m_flags = 0x2100,
                m_transition = new hkbBlendingTransitionEffect { m_selfTransitionMode = 1, m_duration = .5f } },
            new Edge { m_eventId = 8, m_toStateId = 0,
                m_transition = new hkbBlendingTransitionEffect { m_selfTransitionMode = 3, m_duration = .5f } });
        var child = Machine(new Edge { m_eventId = 9, m_toStateId = 2 });
        child.m_selfTransitionMode = 1;
        root.m_states[0].m_generator = child;
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, Variables.Of(), g => new(g == child.m_states[0].m_generator ? "old" : "new", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity] }), int.Parse);
        player.Step(.125f, []);
        var keep = player.Step(.125f, [7]);
        Assert.Null(Assert.Single(keep.NestedUpdates).EntryIndex);
        Assert.Equal(0, player.Nested!.Id);
        Assert.Equal(.25f, Assert.Single(player.ActiveControls).Local);
        var restart = player.Step(.125f, [8]);
        Assert.Empty(restart.NestedLifetimes);
        Assert.Equal(2, Assert.Single(restart.NestedUpdates).EntryIndex);
        Assert.Equal("old", Assert.Single(restart.ClipUpdates).Clip);
        Assert.Equal("new", Assert.Single(restart.Activated));
        Assert.Equal(0f, Assert.Single(player.ActiveControls).Local);
        Assert.Equal(2, player.Nested!.Id);
        Assert.Null(Assert.Single(player.Step(.125f, []).NestedUpdates).EntryIndex);
    }

    [Fact]
    public void CueChangesStateBeforePublishingTheNextMachineOutput()
    {
        var root = Machine(new Edge { m_eventId = 7, m_toStateId = 1 });
        root.m_selfTransitionMode = 2;
        root.m_variableBindingSet = new()
        {
            m_indexOfBindingToEnable = -1,
            m_bindings = [new() { m_memberPath = "currentStateId", m_variableIndex = 0, m_bitIndex = -1 }]
        };
        var words = Variables.Of(new hkbBehaviorGraph
        {
            m_data = new()
            {
                m_stringData = new() { m_variableNames = ["state"] },
                m_variableInfos = [new() { m_type = 3 }]
            }
        });
        words.Set(0, -1);
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, words, g => new(g == root.m_states[0].m_generator ? "a" : "b", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity] }, cues: [new("7", .125)]), int.Parse);
        Assert.Equal(0, Assert.Single(player.InitialMachineWrites).Value);
        var step = player.Step(.25f, []);
        Assert.Equal(1, player.Runtime.Current.m_stateId);
        Assert.Equal(0, Assert.Single(step.MachineWrites).Value);
        Assert.Equal(0, words.Word(0));
        Assert.Equal(1, Assert.Single(player.Step(.0625f, []).MachineWrites).Value);
        Assert.Equal(1, words.Word(0));
    }

    [Fact]
    public void LinkedWildcardBindsTimingInTheMachineThatPlaysTheEffect()
    {
        var root = Machine();
        var child = Machine();
        child.m_states[1].m_transitions = new() { m_transitions = [new() { m_eventId = 2, m_toStateId = 0 }] };
        root.m_states[1].m_generator = new hkbBehaviorReferenceGenerator { m_behaviorName = "child.hkx" };
        child.m_wildcardTransitions = new() { m_transitions = [new()
        {
            m_eventId = 7, m_toStateId = 1, m_flags = 0xd00,
            m_transition = new hkbBlendingTransitionEffect { m_duration = 1, m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_memberPath = "duration", m_variableIndex = 0, m_bitIndex = -1 }]
            } }
        }] };
        static hkbBehaviorGraph File(hkbStateMachine machine, string[] variables) => new()
        {
            m_rootGenerator = machine, m_data = new()
            {
                m_stringData = new() { m_eventNames = Enumerable.Range(0, 91).Select(i => $"event{i}").ToArray(),
                    m_variableNames = variables },
                m_variableInfos = [new() { m_type = 4 }, new() { m_type = 4 }]
            }
        };
        var links = new BehaviorLinks(File(root, ["fast", "slow"]), _ => File(child, ["slow", "fast"]));
        links.Words.Set(0, .125f);
        links.Words.Set(1, .5f);
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, links.Words, _ => new("clip", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 1, FrameDuration = 1,
                Transforms = [BoneTransform.Identity] }), links.EventId, links: links);
        player.Step(.0625f, [7]);
        Assert.Equal(.125f, Assert.Single(player.Runtime.ActiveDurations));
        player.Step(.125f, []);
        player.Step(.0625f, [2, 7]);
        Assert.Equal(.5f, Assert.Single(player.Runtime.Nested!.ActiveDurations));
    }

    [Fact]
    public void LinkedChildAcceptsPrivateEventsAndSharesTheParentsRateByName()
    {
        var root = Machine(new Edge { m_eventId = 7, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .5f } });
        var child = Machine(new Edge { m_eventId = 1, m_toStateId = 1 });
        child.m_states[1].m_exitNotifyEvents!.m_events[0].m_id = 1;
        child.m_states[1].m_exitNotifyEvents!.m_events[0].m_payload = new hkbStringEventPayload { m_data = "child exit" };
        root.m_states[0].m_generator = new hkbBehaviorReferenceGenerator { m_behaviorName = "child.hkx" };
        var destination = (hkbClipGenerator)child.m_states[1].m_generator!;
        destination.m_variableBindingSet = new()
        {
            m_indexOfBindingToEnable = -1,
            m_bindings = [new() { m_memberPath = "playbackSpeed", m_variableIndex = 1, m_bitIndex = -1 }]
        };
        static hkbBehaviorGraph File(hkbStateMachine machine, string[] variables, string second) => new()
        {
            m_rootGenerator = machine, m_data = new()
            {
                m_stringData = new()
                {
                    m_eventNames = Enumerable.Range(0, 91).Select(i => i == 1 ? second : $"event{i}").ToArray(),
                    m_variableNames = variables
                },
                m_variableInfos = [new() { m_type = 4 }, new() { m_type = 4 }]
            }
        };
        var links = new BehaviorLinks(File(root, ["speed", "unused"], "parentOnly"),
            path => path == "child.hkx" ? File(child, ["unused", "speed"], "childOnly") : null);
        links.Words.Set(0, .5f);
        links.Words.Set(1, 2f);
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(root, links.Words, g => new(ReferenceEquals(g, destination) ? "b" : "a", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity] }), links.EventId, links: links);
        var first = player.Step(.125f, [links.EventId("parentOnly")]);
        Assert.Null(first.Before.Last().Child);
        Assert.Equal(0, player.Nested!.Id);
        var entry = player.Step(.125f, [links.EventId("childOnly")]).Before.Last();
        Assert.True(entry.SkippedRoot);
        Assert.Equal(1, entry.Child!.Value.LocalEventId);
        Assert.Equal(1, player.Nested!.Id);
        Assert.Equal(("b", .0625f), Assert.Single(player.ActiveClocks));
        var exit = player.Step(.125f, [7]);
        Assert.Equal(new[] { 30, links.EventId("childOnly"), 21, 90 }, exit.After.Select(e => e.EventId));
        Assert.True(exit.After[1].SkippedRoot);
        Assert.Equal("child exit", exit.After[1].Payload);
        Assert.Equal(1, exit.After[1].Child!.Value.LocalEventId);
    }

    [Fact]
    public void RandomEntryAndDispatchShareTheGraphDrawAndKeepFileOrder()
    {
        var graph = Machine();
        graph.m_startStateMode = 2;
        graph.m_randomTransitionEventId = 16;
        graph.m_states[0].m_stateId = 3;
        foreach (var state in graph.m_states) state.m_probability = 1;
        graph.m_wildcardTransitions = new() { m_transitions = new[] { 1, 2, 3 }.Select(id =>
            new Edge { m_eventId = 17, m_toStateId = id, m_flags = 2816 }).ToArray() };
        var words = Variables.Of();
        Assert.Throws<NotSupportedException>(() => new MachineRuntime(graph, words));
        words.Space.RandomState = 37;
        var runtime = new MachineRuntime(graph, words);
        Assert.Equal(3, runtime.Current.m_stateId);
        Assert.Null(runtime.Dispatch(15));
        Assert.Equal(1075491648u, words.Space.RandomState);
        Assert.Equal(new[] { 2, 1, 1, 1, 1, 1 },
            Enumerable.Range(0, 6).Select(_ => runtime.Dispatch(16)!.m_toStateId));
        Assert.Equal(1254543302u, words.Space.RandomState);
    }

    [Fact]
    public void ShortenedDurationChangesPoseBeforeRetiringTheEffect()
    {
        var effect = new hkbBlendingTransitionEffect
        {
            m_duration = .75f,
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_memberPath = "duration", m_variableIndex = 0, m_bitIndex = -1 }]
            }
        };
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1, m_transition = effect });
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var words = Variables.Of(("blend", .5f));
        var player = new MachinePlayer(graph, words, g => new(g == graph.m_states[0].m_generator ? "a" : "b", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity] }), int.Parse);
        player.Step(.0625f, [1]);
        words.Set(0, .0625f);
        var step = player.Step(.0625f, []);
        Assert.Equal(.125f, Assert.Single(player.Runtime.ActiveAges));
        Assert.Equal(.0625f, Assert.Single(player.Runtime.ActiveDurations));
        Assert.Equal(1, step.Pose.Clocks.Single(c => c.Clip == "b").Weight);
        words.Set(0, .5f);
        Assert.Equal("a", Assert.Single(player.Step(.0625f, []).Deactivated));
        Assert.Equal(.75f, effect.m_duration);
    }

    [Fact]
    public void DestinationFractionIsCopiedLiveButSeeksOnlyAtAgeZero()
    {
        var effect = new hkbBlendingTransitionEffect
        {
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [
                    new() { m_memberPath = "toGeneratorStartTimeFraction", m_variableIndex = 0, m_bitIndex = -1 },
                    new() { m_memberPath = "duration", m_variableIndex = 1, m_bitIndex = -1 }]
            }
        };
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1, m_transition = effect });
        graph.m_states[1].m_transitions = new() { m_transitions =
            [new Edge { m_eventId = 2, m_toStateId = 2, m_transition = effect }] };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var words = Variables.Of(("fraction", .25f), ("blend", .5f));
        var player = new MachinePlayer(graph, words, g => new(graph.m_states.Single(s => s.m_generator == g).m_stateId.ToString(),
            rig, new() { Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity] }, rate: 2), int.Parse);
        var first = player.Step(.0625f, [1, 2]);
        Assert.Equal([new ClipSeek("1", .125f), new ClipSeek("1", .125f), new ClipSeek("2", .125f)], first.Seeks);
        words.Set(0, .875f);
        var second = player.Step(.0625f, []);
        Assert.Empty(second.Seeks);
        Assert.Equal([.875f, .875f], player.Runtime.ActiveStartFractions);
        Assert.Equal(.5f, player.ActiveClocks.Single(c => c.Clip == "2").Local);
        Assert.Equal(0, effect.m_toGeneratorStartTimeFraction);
    }

    [Theory]
    [InlineData(1, .125f, .1875f)]
    [InlineData(2, .125f, .0625f)]
    [InlineData(2, .5f, .1875f)]
    public void SourceDeadlineUsesThePublishedClockInsteadOfTheAssetDuration(int mode, float duration, float remaining)
    {
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = duration, m_endMode = (sbyte)mode } });
        Assert.Throws<NotSupportedException>(() => new MachineRuntime(graph, Variables.Empty));
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(graph, Variables.Empty, g => new(g == graph.m_states[0].m_generator ? "a" : "b", rig,
            new() { Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity] }, loop: false, rate: 2), int.Parse);
        player.Step(.25f, []);
        player.Step(.0625f, [1]);
        Assert.Equal(remaining, Assert.Single(player.Runtime.ActiveRemaining));
        Assert.Equal("a", Assert.Single(player.Step(remaining, []).Deactivated));
    }

    [Fact]
    public void ReadinessBeatsPriorityOnlyAcrossLists()
    {
        var waiting = new Edge { m_eventId = 1, m_toStateId = 1, m_priority = 5, m_flags = 2,
            m_initiateInterval = new() { m_enterEventId = 7, m_exitEventId = 8 } };
        var ready = new Edge { m_eventId = 1, m_toStateId = 2 };
        var same = new MachineRuntime(Machine(waiting, ready), Variables.Empty);
        Assert.Null(same.Dispatch(1));
        Assert.Null(same.Dispatch(7));
        Assert.Null(same.Dispatch(1));
        Assert.Same(waiting, same.Update(.1f));
        Assert.Equal(0, same.TimeInState);

        var graph = Machine(waiting);
        graph.m_wildcardTransitions = new() { m_transitions =
            [new() { m_eventId = 1, m_toStateId = 2, m_flags = 2048 }] };
        var split = new MachineRuntime(graph, Variables.Empty);
        Assert.Equal(2, split.Dispatch(1)!.m_toStateId);
        Assert.Equal(0, split.PendingCount);
    }

    [Fact]
    public void RepeatedEventsSeeTheNewStateAndLiveVariables()
    {
        var vars = Variables.Of(("Speed", 0));
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_condition = new hkbExpressionCondition { m_expression = "Speed > 10" } });
        graph.m_states[1].m_transitions = new() { m_transitions = [new() { m_eventId = 1, m_toStateId = 2 }] };
        var runtime = new MachineRuntime(graph, vars);
        Assert.Null(runtime.Dispatch(1));
        vars.Set("Speed", 20);
        runtime.Dispatch(1);
        runtime.Dispatch(1);
        runtime.Update(.1f);
        List<int> events = [];
        while (runtime.TryDequeue(out int id)) events.Add(id);
        Assert.Equal([20, 30, 21, 31, 22, 90], events);
        Assert.Equal(1, runtime.PreviousId);
        Assert.Equal(2, runtime.Current.m_stateId);
    }

    [Fact]
    public void ParentGuardSeesTheNewChildStateBeforeActivatingItsClip()
    {
        var enter = new Edge { m_eventId = 1, m_toStateId = 1, m_flags = 8192, m_toNestedStateId = 32 };
        var parent = Machine(enter);
        parent.m_states[0].m_generator!.m_name = "standing";
        parent.m_states[2].m_generator!.m_name = "moving";
        var child = Machine();
        child.m_name = "postures";
        child.m_states[1].m_stateId = 22;
        child.m_states[1].m_generator!.m_name = "belly";
        child.m_states[2].m_stateId = 32;
        child.m_states[2].m_generator!.m_name = "side";
        child.m_states[2].m_transitions = new() { m_transitions = [new() { m_eventId = 2, m_toStateId = 22 }] };
        parent.m_states[1].m_generator = child;
        parent.m_states[1].m_transitions = new() { m_transitions = [new()
            { m_eventId = 2, m_toStateId = 2, m_flags = 4096, m_fromNestedStateId = 22 }] };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(parent, Variables.Empty, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        var first = player.Step(.1f, [1]);
        Assert.Equal(2, Assert.Single(first.NestedLifetimes).EntryIndex);
        Assert.Equal(32, player.Nested!.Id);
        Assert.Equal("side", Assert.Single(first.Activated));
        var second = player.Step(.1f, [2]);
        var dispatch = Assert.Single(second.Before);
        Assert.Equal(22, dispatch.Child!.Value.TargetState);
        Assert.Equal(2, dispatch.TargetState);
        Assert.Equal("moving", Assert.Single(second.Activated));
        Assert.Equal("side", Assert.Single(second.Deactivated));
        Assert.Equal([32, 21, 31, 22, 31, 90], second.After.Select(e => e.EventId));
        Assert.Null(player.Nested);
        Assert.Throws<NotSupportedException>(() => new MachineRuntime(parent, Variables.Empty));
    }

    [Fact]
    public void SharedArmAdvancesOnceAndSurvivesAHandoffWithoutRestarting()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = 1 } });
        var words = Variables.Of(("a", 0f), ("b", 0f));
        var shared = new hkbClipGenerator { m_name = "shared" };
        for (int i = 0; i < 2; i++)
            graph.m_states[i].m_generator = new hkbBlenderGenerator
            {
                m_flags = 16, m_indexOfSyncMasterChild = -1,
                m_variableBindingSet = new()
                {
                    m_indexOfBindingToEnable = -1,
                    m_bindings = [new() { m_memberPath = "blendParameter", m_variableIndex = i, m_bitIndex = -1 }]
                },
                m_children = [
                    new() { m_weight = 0, m_worldFromModelWeight = 1, m_generator = new hkbClipGenerator { m_name = $"private{i}" } },
                    new() { m_weight = 1, m_worldFromModelWeight = 1, m_generator = shared }
                ]
            };
        var player = new MachinePlayer(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        Assert.Equal(["private1"], player.Step(.1f, [1]).Activated);
        words.Set(1, .5f);
        Assert.Equal(["shared"], player.Step(.1f, []).Activated);
        words.Set(0, .5f);
        var joined = player.Step(.1f, []);
        Assert.Empty(joined.Activated);
        Assert.Equal(.1f, player.ActiveClocks.Single(c => c.Clip == "shared").Local);
        var overlap = player.Step(.1f, [], 0);
        Assert.Single(overlap.ClipUpdates, e => e.Clip == "shared");
        Assert.Single(overlap.Entries, e => e.Clip == "shared");
        Assert.Equal(2, overlap.Pose.Clocks.Count(c => c.Clip == "shared" && c.Local == .2f));
        words.Set(1, 0f);
        Assert.Empty(player.Step(.1f, []).Deactivated);
        words.Set(0, 0f);
        words.Set(1, .5f);
        var transfer = player.Step(.1f, []);
        Assert.Empty(transfer.Activated);
        Assert.Empty(transfer.Deactivated);
        Assert.Equal(.4f, player.ActiveClocks.Single(c => c.Clip == "shared").Local);
    }

    [Fact]
    public void ReturningToALiveBlenderRewindsItsLeavesButKeepsItsWrapperAndOldPose()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .5f, m_blendCurve = 1 } });
        graph.m_states[1].m_transitions = new() { m_transitions = [new() { m_eventId = 2, m_toStateId = 0,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .5f, m_blendCurve = 1 } }] };
        graph.m_states[1].m_generator = new hkbClipGenerator { m_name = "rest" };
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_modifier = new hkbTimerModifier { m_enable = true, m_name = "alarm",
                m_alarmTimeSeconds = .3f, m_alarmEvent = new() { m_id = 60 } },
            m_generator = new hkbBlenderGenerator
            {
                m_flags = 16, m_indexOfSyncMasterChild = -1, m_blendParameter = .5f,
                m_children = [
                    new() { m_weight = 0, m_worldFromModelWeight = 1, m_generator = new hkbClipGenerator { m_name = "left" } },
                    new() { m_weight = 1, m_worldFromModelWeight = 1, m_generator = new hkbClipGenerator { m_name = "right" } }
                ]
            }
        };
        var player = new MachinePlayer(graph, Variables.Empty, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity with
                { Translation = g.m_name == "rest" ? Vector3.Zero : Vector3.UnitX }]
        }), int.Parse);
        player.Step(.125f, []);
        player.Step(.125f, [1]);
        var frame = player.Step(.125f, [2], 0);
        Assert.Empty(frame.Activated);
        Assert.Equal(.375f, Assert.Single(frame.Timers).Elapsed);
        Assert.Single(frame.After, e => e.EventId == 60);
        Assert.Equal(["left", "right", "rest"], frame.Entries.Select(e => e.Clip));
        Assert.Equal(5, frame.Pose.Clocks.Length);
        var left = Assert.Single(player.ActiveControls, c => c.Clip == "left");
        Assert.Equal(.125f, left.Elapsed);
        Assert.Equal(new PoseEcho(.25f, .75f, -2), Assert.Single(left.Echoes));
        // Both paths use the same echo-weighted pose (x=.3125).
        Assert.Equal(.3125f * (.5f * .75f + .25f), frame.Pose.Local[0].Translation.X);
        var done = player.Step(.375f, []);
        Assert.Equal(["rest"], done.Deactivated);
        Assert.Equal(.75f, Assert.Single(done.Timers).Elapsed);
        Assert.All(player.ActiveControls, c => Assert.Empty(c.Echoes));
    }

    [Fact]
    public void SharedSynchronizedGroupRetainsItsTimerAndSeeksOnlyNewChildren()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .5f } });
        var group = new hkbBlenderGenerator
        {
            m_flags = 17, m_indexOfSyncMasterChild = -1,
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_memberPath = "blendParameter", m_variableIndex = 0, m_bitIndex = -1 }]
            },
            m_children = [
                new() { m_weight = 0, m_worldFromModelWeight = 1, m_generator = new hkbModifierGenerator
                {
                    m_generator = new hkbClipGenerator { m_name = "walk" },
                    m_modifier = new hkbTimerModifier { m_enable = true, m_name = "alarm",
                        m_alarmTimeSeconds = .2f, m_alarmEvent = new() { m_id = 60 } }
                } },
                new() { m_weight = 1, m_worldFromModelWeight = 1, m_generator = new hkbClipGenerator { m_name = "trot" } }
            ]
        };
        for (int i = 0; i < 2; i++)
            graph.m_states[i].m_generator = new hkbBlenderGenerator
            {
                m_flags = 16, m_indexOfSyncMasterChild = -1, m_blendParameter = .5f,
                m_children = [
                    new() { m_weight = 0, m_worldFromModelWeight = 1, m_generator = new hkbClipGenerator { m_name = $"private{i}" } },
                    new() { m_weight = 1, m_worldFromModelWeight = 1, m_generator = group }
                ]
            };
        var words = Variables.Of(("pace", 0f));
        var player = new MachinePlayer(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        player.Step(.125f, []);
        words.Set(0, .5f);
        var entry = player.Step(.125f, [1]);
        Assert.Equal(.25f, Assert.Single(entry.Timers).Elapsed);
        Assert.Single(entry.After, e => e.EventId == 60);
        Assert.Equal("trot", Assert.Single(entry.Seeks).Clip);
        Assert.Equal(["private1", "trot"], entry.Activated);
        Assert.Equal(2, entry.Pose.Clocks.Count(c => c.Clip == "trot" && c.Local == .25f));
        Assert.Equal(["private1", "walk", "trot", "private0"],
            player.Step(.125f, []).ClipUpdates.Select(c => c.Clip));
        var retired = player.Step(.25f, []);
        Assert.Equal(["private0"], retired.Deactivated);
        Assert.Equal(.625f, Assert.Single(retired.Timers).Elapsed);
    }

    [Fact]
    public void ControlledClipReversesAcrossRegularCuesWithoutCompletingOrAdvancingElapsed()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var graph = Machine();
        var words = Variables.Of(("fraction", 1f));
        graph.m_states[0].m_generator = new hkbClipGenerator
        {
            m_mode = 2,
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_memberPath = "userControlledTimeFraction", m_variableIndex = 0, m_bitIndex = -1 }]
            }
        };
        var player = new MachinePlayer(graph, words, _ => new("scrub", rig, new()
        {
            Duration = 2, TrackCount = 1, FrameCount = 2, FrameDuration = 2,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity with { Translation = new(0, 0, 8) }]
        }, loop: false, cues: [new("41", .5), new("42", 1), new("43", 2), new("44", 0, true)]), int.Parse);
        Assert.Equal(8, player.Snapshot().Local[0].Translation.Z);
        words.Set(0, .25f);
        var reverse = player.Step(.1f, []);
        Assert.Equal([41, 42], reverse.After.Select(e => e.EventId));
        Assert.Equal(2, reverse.Pose.Local[0].Translation.Z);
        Assert.Equal(0f, reverse.DestinationElapsed);
        Assert.Empty(player.Step(.1f, []).After);
        words.Set(0, 2f);
        Assert.Equal([41, 42], player.Step(.1f, []).After.Select(e => e.EventId));
    }

    [Fact]
    public void SynchronizedEntryDoesNotScrubFromTheSoughtPose()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .5f, m_flags = 2, m_eventMode = 1 } });
        graph.m_states[0].m_generator = new hkbClipGenerator { m_name = "source" };
        graph.m_states[1].m_generator = new hkbClipGenerator
        {
            m_name = "scrub", m_mode = 2, m_userControlledTimeFraction = .25f
        };
        var player = new MachinePlayer(graph, Variables.Empty, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }, loop: false, cues: g.m_mode == 2 ? [new("41", .5)] : []), int.Parse);
        player.Step(.75f, []);
        var entry = player.Step(.125f, [1]);
        Assert.Equal(new ClipSeek("scrub", .75f), Assert.Single(entry.Seeks));
        Assert.DoesNotContain(entry.After, e => e.EventId == 41);
        var control = Assert.Single(player.ActiveControls, c => c.Clip == "scrub");
        Assert.Equal(.25f, control.Local);
        Assert.Equal(0f, control.Elapsed);
        Assert.False(control.Finished);
    }

    [Fact]
    public void ArmAlarmFollowsItsOwnCueAndPrecedesTheNextClipEvenOnRetirement()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var graph = Machine();
        var words = Variables.Of(("mix", .5f));
        graph.m_states[0].m_generator = new hkbBlenderGenerator
        {
            m_flags = 16, m_indexOfSyncMasterChild = -1,
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_memberPath = "blendParameter", m_variableIndex = 0, m_bitIndex = -1 }]
            },
            m_children = [
                new() { m_weight = 0, m_worldFromModelWeight = 1, m_generator = new hkbModifierGenerator
                {
                    m_generator = new hkbClipGenerator { m_name = "41" },
                    m_modifier = new hkbTimerModifier { m_enable = true, m_alarmTimeSeconds = .05f, m_alarmEvent = new() { m_id = 42 } }
                } },
                new() { m_weight = 1, m_worldFromModelWeight = 1, m_generator = new hkbClipGenerator { m_name = "43" } }
            ]
        };
        var player = new MachinePlayer(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }, cues: [new(g.m_name, 0)]), int.Parse);
        words.Set(0, 1f);
        var retired = player.Step(.1f, []);
        Assert.Equal([41, 42, 43], retired.After.Select(e => e.EventId));
        Assert.Equal(["41"], retired.Deactivated);
        words.Set(0, .5f);
        Assert.Empty(player.Step(.1f, []).Timers);
        Assert.Equal([41, 42], player.Step(.1f, []).After.Select(e => e.EventId));
    }

    [Fact]
    public void FadingMachinesRebuildDestinationFirstAndBlendDistinctChildPoses()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .5f, m_eventMode = 1 } });
        foreach (var (index, name) in new[] { (0, "source"), (1, "destination") })
        {
            var inner = Machine(new Edge { m_eventId = 2, m_toStateId = 1 });
            inner.m_name = name;
            inner.m_states[0].m_generator!.m_name = name + "0";
            inner.m_states[1].m_generator!.m_name = name + "1";
            graph.m_states[index].m_generator = inner;
        }
        var player = new MachinePlayer(graph, Variables.Empty, g =>
        {
            float z = g.m_name switch { "source1" => 2, "destination1" => 8, _ => 0 };
            var key = BoneTransform.Identity with { Translation = new(0, 0, z) };
            return new(g.m_name, rig, new()
            {
                Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1, Transforms = [key, key]
            });
        }, int.Parse);
        player.Step(.125f, [1]);
        var step = player.Step(.125f, [2]);
        var delivery = Assert.Single(step.Before).Child!.Value;
        Assert.Equal("destination", delivery.Machine);
        Assert.Equal("source", delivery.Sibling!.Value.Machine);
        Assert.Equal(["destination1", "source1"], step.Activated);
        Assert.Equal(["destination0", "source0"], step.Deactivated);
        Assert.Equal(5, step.Pose.Local[0].Translation.Z);
        Assert.Equal("source", player.Nested!.Sibling!.Machine);
        var end = player.Step(.25f, []);
        Assert.Equal(["source1"], end.Deactivated);
        Assert.Null(player.Nested!.Sibling);
        Assert.Equal(8, end.Pose.Local[0].Translation.Z);
    }

    [Fact]
    public void DirectClipVisitorReadsPublishedSpeedWhileTheNextUpdateCopiesLiveWords()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var words = Variables.Of(("rate", .5f), ("start", .25f));
        var graph = Machine();
        graph.m_states[0].m_generator = new hkbClipGenerator
        {
            m_name = "rest",
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [
                    new() { m_memberPath = "playbackSpeed", m_variableIndex = 0, m_bitIndex = -1 },
                    new() { m_memberPath = "startTime", m_variableIndex = 1, m_bitIndex = -1 }
                ]
            }
        };
        var player = new MachinePlayer(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        words.Set(0, 2f);
        words.Set(1, .125f);
        var step = player.Step(.125f, [], 0);
        var input = Assert.Single(step.Entries).Motion;
        Assert.Equal(.5f, input.Rate);
        Assert.Equal(.25f, input.LocalTime);
        var output = Assert.Single(player.Collect(0)).Motion;
        Assert.Equal(2, output.Rate);
        Assert.Equal(.5f, output.LocalTime);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InterruptedArmRetainsTheChangeByteOnlyOnTheOriginalMachine(bool cloned)
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var words = Variables.Of(("mix", 0f));
        var graph = Machine();
        var child = Machine(new Edge { m_eventId = 12, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .35f } });
        child.m_eventToSendWhenStateOrTransitionChanges.m_id = 97;
        graph.m_states[0].m_generator = new hkbBlenderGenerator
        {
            m_flags = 16, m_indexOfSyncMasterChild = -1,
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_memberPath = "blendParameter", m_variableIndex = 0, m_bitIndex = -1 }]
            },
            m_children = [
                new() { m_generator = child, m_weight = 0, m_worldFromModelWeight = 1 },
                new() { m_generator = new hkbClipGenerator(), m_weight = 1, m_worldFromModelWeight = 1 }
            ]
        };
        var player = new MachinePlayer(graph, words, _ => new("clip", rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse, cloneModifiers: cloned);
        player.Step(.1f, [12]);
        words.Set(0, 1f);
        player.Step(.1f, []);
        words.Set(0, 0f);
        var entered = player.Step(.1f, []);
        Assert.DoesNotContain(entered.After, e => e.EventId == 97);
        Assert.Equal(cloned ? 0 : 1, player.Step(.1f, []).After.Count(e => e.EventId == 97));
        Assert.Empty(player.Step(.1f, []).After);
    }

    [Fact]
    public void InactiveBlenderArmConsumesForcedEntryOnlyOnceAndContributesItsOwnPose()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var words = Variables.Of(("mix", 1f));
        var graph = Machine(new Edge { m_eventId = 12, m_toStateId = 1, m_flags = 8192, m_toNestedStateId = 2 });
        var inner = Machine();
        inner.m_states[0].m_generator!.m_name = "rest";
        inner.m_states[2].m_generator!.m_name = "reach";
        graph.m_states[1].m_generator = new hkbBlenderGenerator
        {
            m_flags = 16, m_indexOfSyncMasterChild = -1,
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_memberPath = "blendParameter", m_variableIndex = 0, m_bitIndex = -1 }]
            },
            m_children = [
                new() { m_generator = inner, m_weight = 0, m_worldFromModelWeight = 1 },
                new() { m_generator = new hkbClipGenerator { m_name = "walk" }, m_weight = 1, m_worldFromModelWeight = 1 }
            ]
        };
        var player = new MachinePlayer(graph, words, g =>
        {
            float z = g.m_name switch { "reach" => 8, "walk" => 4, _ => 0 };
            var key = BoneTransform.Identity with { Translation = new(0, 0, z) };
            return new(g.m_name, rig, new()
            {
                Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1, Transforms = [key, key]
            });
        }, int.Parse);
        Assert.Empty(player.Step(.1f, [12]).NestedLifetimes);
        words.Set(0, .25f);
        var first = player.Step(.1f, []);
        Assert.Equal(2, Assert.Single(first.NestedLifetimes).EntryIndex);
        Assert.Equal(7, first.Pose.Local[0].Translation.Z);
        Assert.Equal(0, first.Pose.Clocks[0].Local);
        words.Set(0, 1f);
        Assert.Equal(["reach"], player.Step(.1f, []).Deactivated);
        words.Set(0, .25f);
        var second = player.Step(.1f, []);
        Assert.Null(Assert.Single(second.NestedLifetimes).EntryIndex);
        Assert.Equal(1, second.Pose.Local[0].Translation.Z);
    }

    [Fact]
    public void CueRebuildsGrandchildPoseBeforePublicationAndCutsRetireInsideOut()
    {
        var root = Machine(new Edge { m_eventId = 15, m_toStateId = 1 });
        var child = Machine();
        var grand = Machine(new Edge { m_eventId = 16, m_toStateId = 1 });
        root.m_states[0].m_generator = child;
        child.m_name = "motion";
        child.m_states[0].m_generator = grand;
        grand.m_name = "posture";
        grand.m_states[0].m_generator!.m_name = "sit";
        grand.m_states[1].m_generator!.m_name = "stand";
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MotionClip Resolve(hkbClipGenerator clip)
        {
            var key = BoneTransform.Identity with { Translation = clip.m_name == "stand" ? Vector3.UnitZ : Vector3.Zero };
            return new(clip.m_name, rig, new()
            {
                Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1, Transforms = [key, key]
            }, cues: clip.m_name == "sit" ? [new("16", .05)] : []);
        }
        var player = new MachinePlayer(root, Variables.Empty, Resolve, int.Parse);
        var frame = player.Step(.1f, []);
        Assert.Equal(1, frame.After.Single(e => e.EventId == 16).Child?.Child?.TargetState);
        Assert.Equal(1, player.Nested!.Child!.Id);
        Assert.Equal(Vector3.UnitZ, frame.Pose.Local[0].Translation);
        Assert.Equal(["posture", "motion"], player.Step(.1f, [15]).NestedLifetimes.Select(l => l.Machine));
        grand.m_states[0].m_generator = root;
        Assert.Throws<NotSupportedException>(() => new MachinePlayer(root, Variables.Empty, Resolve, int.Parse));
    }

    [Fact]
    public void SynchronizedNestedEdgesRebuildOncePerEventAndSeekBothLiveChildren()
    {
        static Edge Blend(int id, int target) => new() { m_eventId = id, m_toStateId = target,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .25f, m_flags = 2, m_eventMode = 1 } };
        var parent = Machine(Blend(1, 1));
        var child = Machine(Blend(2, 1));
        parent.m_states[0].m_generator!.m_name = "standing";
        parent.m_states[1].m_generator = child;
        child.m_states[0].m_generator!.m_name = "walk";
        child.m_states[1].m_generator!.m_name = "trot";
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MotionClip Resolve(hkbClipGenerator g)
        {
            var (duration, rate, start, marker) = g.m_name switch
            {
                "walk" => (1.2f, .75f, .125f, .81f),
                "trot" => (1.375f, 1.3f, .2f, .928125f),
                _ => (1f, 1f, 0f, .675f)
            };
            return new(g.m_name, rig, new()
            {
                Duration = duration, TrackCount = 1, FrameCount = 2, FrameDuration = duration,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity]
            }, loop: true, start: start, rate: rate, points: [new("0", .125), new("1", marker)]);
        }
        var player = new MachinePlayer(parent, Variables.Empty, Resolve, int.Parse);
        player.Step(1f / 30, []);
        var step = player.Step(1f / 30, [1, 2]);
        // AE 58357: outer entry, inner entry, then the still age-zero
        // parent repositions the inner source and destination in order.
        Assert.Equal(["walk", "trot", "walk", "trot"], step.Seeks.Select(s => s.Clip));
        Assert.Equal([.026790142f, .006543994f, .026790261f, .006543994f], step.Seeks.Select(s => s.SyncSeconds));
        Assert.Equal(.05086422f, Assert.Single(step.NestedUpdates).Delta);
        Assert.Equal([.0325855f, .05086422f, .03333354f], step.ClipUpdates.Select(u => u.Delta));
    }

    [Fact]
    public void ChildEffectUsesTheSelectorArmsPublishedClocksAfterOuterSeek()
    {
        static Edge Blend(int id) => new() { m_eventId = id, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .25f, m_flags = 2, m_eventMode = 1 } };
        var parent = Machine(Blend(1));
        var child = Machine(Blend(2));
        parent.m_states[0].m_generator!.m_name = "standing";
        parent.m_states[1].m_generator = child;
        static hkbClipGenerator Clip(string name) => new() { m_name = name };
        child.m_states[0].m_generator = new hkbManualSelectorGenerator
        {
            m_selectedGeneratorIndex = 1, m_generators = [Clip("unused1"), Clip("walk")]
        };
        child.m_states[1].m_generator = new hkbManualSelectorGenerator
        {
            m_selectedGeneratorIndex = 0, m_generators = [Clip("trot"), Clip("unused2")]
        };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MotionClip Resolve(hkbClipGenerator g)
        {
            var (duration, rate, start) = g.m_name switch
            {
                "walk" => (.875f, 1.1f, 0f),
                "trot" => (1.375f, 1.3f, .2f),
                _ => (1f, 1f, 0f)
            };
            return new(g.m_name, rig, new()
            {
                Duration = duration, TrackCount = 1, FrameCount = 2, FrameDuration = duration,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity]
            }, loop: true, start: start, rate: rate, points: [new("0", .125)]);
        }
        var player = new MachinePlayer(parent, Variables.Empty, Resolve, int.Parse);
        player.Step(1f / 30, []);
        player.Step(1f / 30, []);
        var step = player.Step(1f / 30, [1, 2]);
        Assert.Equal(["walk", "trot"], step.Activated);
        Assert.Equal(["walk", "trot", "walk", "trot"], step.Seeks.Select(s => s.Clip));
        Assert.Equal([.035256624f, .026515186f, .0333333f], step.ClipUpdates.Select(u => u.Delta));
    }

    [Fact]
    public void ParentWriterPreservesChildFadeFractionsAndChildGateRoutesItsAlarm()
    {
        var child = Machine(new Edge { m_eventId = 12, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = 1, m_blendCurve = 1 } });
        child.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_name = "free", m_generator = new hkbModifierGenerator
            {
                m_generator = new hkbClipGenerator { m_name = "old" },
                m_modifier = new hkbEventDrivenModifier
                {
                    m_enable = true, m_activateEventId = 7, m_deactivateEventId = 8,
                    m_modifier = new hkbTimerModifier { m_enable = true, m_alarmTimeSeconds = .125f,
                        m_alarmEvent = new() { m_id = 12 } }
                }
            },
            m_modifier = new hkbPoweredRagdollControlsModifier { m_enable = true,
                m_controlData = new() { m_maxForce = 50 }, m_worldFromModelModeData = new() { m_mode = 4 } }
        };
        child.m_states[1].m_generator = new hkbModifierGenerator
        {
            m_name = "return", m_generator = new hkbClipGenerator { m_name = "new" },
            m_modifier = new hkbRigidBodyRagdollControlsModifier { m_enable = true,
                m_controlData = new() { m_durationToBlend = .5f, m_keyFrameHierarchyControlData = new() } }
        };
        var parent = Machine();
        parent.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_name = "mask", m_generator = child,
            m_modifier = new hkbKeyframeBonesModifier { m_enable = true,
                m_keyframedBonesList = new() { m_boneIndices = [0] } }
        };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(parent, Variables.Empty, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse, ragdollBoneCount: 1);
        Assert.Empty(player.Step(.25f, []).Timers);
        var eventStep = player.Step(.25f, [7]);
        Assert.Equal(12, Assert.Single(eventStep.Timers).Alarm);
        Assert.Contains(eventStep.After, e => e.EventId == 12 && e.Child?.TargetState == 1);
        var step = player.Step(.25f, [8],
            characterPose: [BoneTransform.Identity with { Translation = 8 * Vector3.UnitX }]);
        Assert.Empty(step.Timers);
        Assert.Equal(["return", "free", "mask"], step.Drives.Select(d => d.Generator));
        Assert.Equal(new DriveFractions(.25f, .25f, 0, .75f, 1, 0), step.FinalDrives!.Fractions);
        Assert.Equal(6, step.Pose.Local[0].Translation.X);
    }

    [Fact]
    public void TwoGatesShareOneAssignmentAndKeepTheirMembershipAcrossACut()
    {
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1 });
        var writer = new hkbEvaluateExpressionModifier
        {
            m_enable = true, m_name = "count",
            m_expressions = new() { m_expressionsData = [new() { m_expression = "n = n + 1" }] }
        };
        var list = new hkbModifierList { m_enable = true, m_modifiers = [
            new hkbEventDrivenModifier { m_enable = true, m_modifier = writer,
                m_activateEventId = 7, m_deactivateEventId = 9 },
            new hkbEventDrivenModifier { m_enable = true, m_modifier = writer,
                m_activateEventId = 8, m_deactivateEventId = 10 }
        ] };
        foreach (var state in graph.m_states.Take(2))
            state.m_generator = new hkbModifierGenerator { m_modifier = list, m_generator = state.m_generator };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var words = Variables.Of(("n", 0f));
        var player = new MachinePlayer(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        Assert.Single(player.Step(.1f, [7, 8]).Expressions);
        Assert.Single(player.Step(.1f, [1, 9]).Expressions);
        Assert.Equal(1, player.Runtime.Current.m_stateId);
        Assert.Empty(player.Step(.1f, [10]).Expressions);
        Assert.Equal(2f, words.Real(0));
    }

    [Fact]
    public void OneShotExitWritesAfterDestinationEntryAndOnlyAtSourceRetirement()
    {
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .25f } });
        hkbEvaluateExpressionModifier Write(string name, string text) => new()
        {
            m_enable = true, m_name = name,
            m_expressions = new() { m_expressionsData = [new() { m_expression = text }] }
        };
        for (int i = 0; i < 2; i++)
            graph.m_states[i].m_generator = new hkbModifierGenerator
            {
                m_generator = new hkbClipGenerator { m_name = $"clip{i}" },
                m_modifier = new BSModifyOnceModifier
                {
                    m_enable = true,
                    m_pOnActivateModifier = Write($"enter{i}", $"n = n + {i+1}"),
                    m_pOnDeactivateModifier = Write($"exit{i}", "n = n * 10")
                }
            };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var words = Variables.Of(("n", 0f));
        var player = new MachinePlayer(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        Assert.Equal("enter0", Assert.Single(player.InitialExpressions).Modifier);
        Assert.Empty(player.Step(.125f, []).Expressions);
        Assert.Equal("enter1", Assert.Single(player.Step(.125f, [1]).Expressions).Modifier);
        Assert.Equal(3, words.Real(0));
        Assert.Equal("exit0", Assert.Single(player.Step(.125f, []).Expressions).Modifier);
        Assert.Empty(player.Step(.125f, []).Expressions);
        Assert.Equal(30, words.Real(0));
    }

    [Fact]
    public void ExpressionEventsTestPositiveValuesAndReadEarlierAssignmentsInTheSamePass()
    {
        var graph = Machine(new Edge { m_eventId = 2, m_toStateId = 1 });
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "rest" },
            m_modifier = new hkbEvaluateExpressionModifier
            {
                m_enable = true, m_name = "drive",
                m_expressions = new() { m_expressionsData =
                [
                    new() { m_expression = "driven = speed" },
                    new() { m_expression = "start if speed", m_eventMode = 2 },
                    new() { m_expression = "mark if driven", m_eventMode = 2 }
                ] }
            }
        };
        var words = Variables.Of(new hkbBehaviorGraph
        {
            m_data = new()
            {
                m_stringData = new() { m_variableNames = ["speed", "driven"], m_eventNames = ["none", "mark", "start"] },
                m_variableInfos = [new() { m_type = 4 }, new() { m_type = 0 }]
            }
        });
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        words.Set(0, -.25f);
        var first = player.Step(.1f, []);
        Assert.True(words.Bool(1));
        Assert.Equal([1], first.After.Select(e => e.EventId));
        Assert.Empty(player.Step(.1f, []).After);
        words.Set(0, .25f);
        var next = player.Step(.1f, []);
        Assert.Equal(2, Assert.Single(next.After).EventId);
        Assert.Equal(1, player.Runtime.Current.m_stateId);
    }

    [Fact]
    public void ChildAlarmStartsParentExitButTheOwnerWritesUntilRetirement()
    {
        var parent = Machine(new Edge { m_eventId = 1, m_toStateId = 1, m_flags = 8192, m_toNestedStateId = 2 });
        var child = Machine();
        child.m_states[2].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "sleep" },
            m_modifier = new hkbTimerModifier
            {
                m_enable = true, m_alarmTimeSeconds = .125f, m_alarmEvent = new() { m_id = 7 }
            }
        };
        parent.m_states[1].m_generator = new hkbModifierGenerator
        {
            m_generator = child,
            m_modifier = new BSIsActiveModifier
            {
                m_enable = true, m_variableBindingSet = new()
                {
                    m_indexOfBindingToEnable = -1,
                    m_bindings = [new() { m_memberPath = "bIsActive0", m_bitIndex = -1, m_variableIndex = 0 }]
                }
            }
        };
        parent.m_states[1].m_transitions = new() { m_transitions = [new()
        {
            m_toStateId = 0, m_eventId = 7, m_transition = new hkbBlendingTransitionEffect { m_duration = .25f }
        }] };
        var words = Variables.Of(new hkbBehaviorGraph
        {
            m_data = new() { m_variableInfos = [new() { m_type = (sbyte)VariableType.VARIABLE_TYPE_BOOL }] }
        });
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(parent, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        Assert.Null(Assert.Single(player.Step(.125f, [1]).Timers).Alarm);
        var wake = player.Step(.125f, []);
        Assert.Equal(7, Assert.Single(wake.Timers).Alarm);
        Assert.Equal(0, player.Runtime.Current.m_stateId);
        Assert.Equal(2, player.Nested!.Id);
        Assert.True(words.Bool(0));
        player.Step(.125f, []);
        var retired = player.Step(.125f, []);
        Assert.Equal([true, false], retired.Writes.Select(w => w.Value));
        Assert.False(words.Bool(0));
        Assert.Null(player.Nested);
    }

    [Fact]
    public void TimerWaitsAtEqualityAndDispatchesAfterTheClipInPassTwo()
    {
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1 });
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "wait" },
            m_modifier = new hkbTimerModifier
            {
                m_enable = true, m_name = "timeout", m_alarmTimeSeconds = .125f, m_alarmEvent = new() { m_id = 1 }
            }
        };
        graph.m_states[1].m_generator!.m_name = "next";
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(graph, Variables.Empty, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }, cues: [new("7", .125)]), int.Parse);
        Assert.Null(Assert.Single(player.Step(.125f, []).Timers).Alarm);
        var step = player.Step(.125f, [], 0);
        Assert.Equal([7, 1], step.After.Select(d => d.EventId));
        Assert.Equal("wait", Assert.Single(step.Entries).Clip);
        Assert.Equal("next", Assert.Single(step.Pose.Clocks).Clip);
        Assert.Equal(0, step.DestinationElapsed);
        Assert.Empty(player.Step(.125f, []).Timers);
    }

    [Fact]
    public void CastingEdgesRememberLeafDisableButRearmWhenTheGateRecreatesTheClone()
    {
        var graph = Machine();
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "idle" },
            m_modifier = new hkbEventDrivenModifier
            {
                m_enable = true, m_activeByDefault = true, m_activateEventId = 7, m_deactivateEventId = 8,
                m_modifier = new BSEventOnFalseToTrueModifier
                {
                    m_enable = true, m_bEnableEvent1 = true, m_bEnableEvent2 = true,
                    m_EventToSend1 = new() { m_id = 40 }, m_EventToSend2 = new() { m_id = 41 },
                    m_EventToSend3 = new() { m_id = -1 },
                    m_variableBindingSet = new()
                    {
                        m_indexOfBindingToEnable = 2,
                        m_bindings =
                        [
                            new() { m_memberPath = "bVariableToTest1", m_bitIndex = -1, m_variableIndex = 0 },
                            new() { m_memberPath = "bVariableToTest2", m_bitIndex = -1, m_variableIndex = 1 },
                            new() { m_memberPath = "enable", m_bitIndex = -1, m_variableIndex = 2 }
                        ]
                    }
                }
            }
        };
        var words = Variables.Of(new hkbBehaviorGraph
        {
            m_data = new() { m_variableInfos = Enumerable.Range(0, 3).Select(_ =>
                new hkbVariableInfo { m_type = (sbyte)VariableType.VARIABLE_TYPE_BOOL }).ToArray() }
        });
        for (int i = 0; i < 3; i++) words.Set(i, 1);
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        Assert.Equal([40, 41], player.Step(.125f, []).After.Select(e => e.EventId));
        words.Set(2, 0);
        Assert.Empty(player.Step(.125f, []).Edges);
        words.Set(2, 1);
        var resumed = player.Step(.125f, []);
        Assert.Empty(resumed.After);
        Assert.True(resumed.Edges[0].Previous);
        var reopened = player.Step(.125f, [8, 7]);
        Assert.Equal([40, 41], reopened.After.Select(e => e.EventId));
        Assert.False(reopened.Edges[0].Previous);
        Assert.Equal(.5f, reopened.DestinationElapsed);
    }

    [Fact]
    public void CounterKeepsItsActivationStanceAndDefersTheFootstepPayload()
    {
        var graph = Machine();
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator(),
            m_modifier = new BSEventEveryNEventsModifier
            {
                m_enable = true, m_eventToCheckFor = new() { m_id = 5 },
                m_eventToSend = new() { m_id = 4, m_payload = new hkbStringEventPayload { m_data = "growl" } },
                m_minimumNumberOfEventsBeforeSend = 1, m_numberOfEventsBeforeSend = 1,
                m_variableBindingSet = new() { m_indexOfBindingToEnable = 0,
                    m_bindings = [new() { m_bitIndex = -1, m_memberPath = "enable", m_variableIndex = 0 }] }
            }
        };
        var words = Variables.Of(new hkbBehaviorGraph
        {
            m_data = new() { m_variableInfos = [new() { m_type = (sbyte)VariableType.VARIABLE_TYPE_INT32 }] }
        });
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MachinePlayer Open() => new(graph, words, _ => new("walk", rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }, cues: [new("5", .125)]), int.Parse);
        words.Set(0, 256);
        var active = Open();
        words.Set(0, 0);
        var inactive = Open();
        var step = active.Step(.25f, []);
        Assert.Equal(new GraphEvent(4, "growl"), Assert.Single(step.PendingEvents));
        Assert.Equal("growl", Assert.Single(active.Step(.25f, []).Before).Payload);
        words.Set(0, 1);
        Assert.Empty(inactive.Step(.25f, []).PendingEvents);
    }

    [Fact]
    public void RandomIdleCounterHonorsRepeatedEventsAndExitFollowsTheRetirementNotice()
    {
        var graph = Machine(new Edge
        {
            m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .125f }
        });
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "idle" },
            m_modifier = new hkbModifierList
            {
                m_enable = true,
                m_modifiers =
                [
                    new BSEventEveryNEventsModifier
                    {
                        m_enable = true, m_name = "cycle", m_eventToCheckFor = new() { m_id = 5 },
                        m_eventToSend = new() { m_id = 1 }, m_numberOfEventsBeforeSend = 3,
                        m_minimumNumberOfEventsBeforeSend = 1, m_randomizeNumberOfEvents = true
                    },
                    new BSEventOnDeactivateModifier
                    {
                        m_enable = true, m_name = "done", m_event = new() { m_id = 7 }
                    }
                ]
            }
        };
        var words = Variables.Of();
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MachinePlayer Open() => new(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        Assert.Throws<NotSupportedException>(Open);
        words.Space.RandomState = 0;
        var player = Open();
        Assert.Equal(3, Assert.Single(player.InitialSignals).Threshold);
        var transition = player.Step(.125f, [5, 5, 9, 5]);
        Assert.Equal([1, 2, 0], transition.Signals.Select(s => s.Seen!.Value));
        Assert.Equal(1, transition.Signals.Last().Threshold);
        Assert.Equal(1196435762u, words.Space.RandomState);
        Assert.Equal(1, Assert.Single(transition.After).TargetState);
        Assert.Equal([30, 21], transition.Queued);
        var retirement = player.Step(.125f, []);
        Assert.Equal([90, 7], retirement.After.Select(e => e.EventId));
        Assert.Equal(7, Assert.Single(retirement.Signals).Raised);
    }

    [Fact]
    public void ClonedListSamplesOnEntryWhileAnInPlaceListCanStartUpdatingLater()
    {
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1 });
        graph.m_states[1].m_transitions = new() { m_transitions = [new() { m_eventId = 2, m_toStateId = 0 }] };
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "loop" },
            m_modifier = new hkbModifierList
            {
                m_enable = true, m_name = "group",
                m_variableBindingSet = new()
                {
                    m_indexOfBindingToEnable = 0,
                    m_bindings = [new() { m_memberPath = "enable", m_bitIndex = -1, m_variableIndex = 0 }]
                },
                m_modifiers = [new hkbTimerModifier
                {
                    m_enable = true, m_name = "timer", m_alarmTimeSeconds = .125f, m_alarmEvent = new() { m_id = 7 }
                }]
            }
        };
        var words = Variables.Of(new hkbBehaviorGraph
            { m_data = new() { m_variableInfos = [new() { m_type = 0 }] } });
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MotionClip Resolve(hkbClipGenerator g) => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        });
        var clone = new MachinePlayer(graph, words, Resolve, int.Parse);
        words.Set(0, 1);
        Assert.Empty(clone.Step(.125f, []).Timers);
        Assert.Empty(clone.Step(.125f, []).Enables);
        clone.Step(.125f, [1]);
        var entered = clone.Step(.125f, [2]);
        Assert.True(entered.Enables.First().Enabled);
        Assert.Equal(.125f, Assert.Single(entered.Timers).Elapsed);
        words.Set(0, 0);
        Assert.Equal(7, Assert.Single(clone.Step(.125f, []).After).EventId);

        var player = new MachinePlayer(graph, words, Resolve, int.Parse, cloneModifiers: false);
        Assert.Empty(player.Step(.125f, []).Timers);
        words.Set(0, 1);
        Assert.Empty(player.Step(.125f, []).Timers);
        words.Set(0, 0);
        var running = player.Step(.125f, []);
        Assert.Empty(running.Enables);
        Assert.Equal(.125f, Assert.Single(running.Timers).Elapsed);
        Assert.Equal(7, Assert.Single(player.Step(.125f, []).After).EventId);
        player.Step(.125f, [1]);
        var reentry = player.Step(.125f, [2]);
        Assert.False(reentry.Enables.First().Enabled);
        Assert.Empty(reentry.Timers);
        words.Set(0, 1);
        var skipped = player.Step(.125f, []);
        Assert.Empty(skipped.Enables);
        Assert.Empty(skipped.Timers);
    }

    [Fact]
    public void CharacterListUsesGraphNameAndCopiesOnlyOnCloneActivation()
    {
        var graph = Machine();
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "loop" },
            m_modifier = new hkbModifierList
            {
                m_enable = false, m_name = "deer",
                m_variableBindingSet = new()
                {
                    m_indexOfBindingToEnable = 0,
                    m_bindings = [new()
                    {
                        m_memberPath = "enable", m_bitIndex = -1, m_variableIndex = 0,
                        m_bindingType = (sbyte)BindingType.BINDING_TYPE_CHARACTER_PROPERTY
                    }]
                },
                m_modifiers = [new hkbTimerModifier
                {
                    m_enable = true, m_name = "timer", m_alarmTimeSeconds = .125f, m_alarmEvent = new() { m_id = 7 }
                }]
            }
        };
        var words = Variables.Of(new hkbBehaviorGraph
        {
            m_data = new()
            {
                m_characterPropertyInfos = [new() { m_type = 0 }],
                m_stringData = new() { m_characterPropertyNames = ["IsDeer"] }
            }
        });
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var properties = Properties.Of(new hkbCharacterData
        {
            m_stringData = new() { m_characterPropertyNames = ["IsBear", "IsDeer"] },
            m_characterPropertyInfos = [new() { m_type = 0 }, new() { m_type = 0 }],
            m_characterPropertyValues = new() { m_wordVariableValues = [new(), new() { m_value = 1 }] }
        });
        MachinePlayer Open(Properties values) => new(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse, properties: values);
        Assert.Throws<NotSupportedException>(() => Open(Properties.Empty));
        var player = Open(properties);
        Assert.True(player.InitialEnables.First().Enabled);
        Assert.Empty(player.Step(.125f, []).Enables);
        var second = player.Step(.125f, []);
        Assert.Empty(second.Enables);
        Assert.Equal(7, Assert.Single(second.After).EventId);
        Assert.Equal(player.InitialEnables, Open(properties).InitialEnables);
    }

    [Fact]
    public void BoundEnableUsesCachedValueForEventsAndRearmsTheWholeExpressionArray()
    {
        var graph = Machine();
        var node = new hkbEvaluateExpressionModifier
        {
            m_name = "signals", m_enable = true,
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = 0,
                m_bindings = [new() { m_memberPath = "enable", m_bitIndex = -1, m_variableIndex = 0 }]
            },
            m_expressions = new() { m_expressionsData =
            [
                new() { m_expression = "enabled = 0" },
                new() { m_expression = "once if 1", m_eventMode = 0 },
                new() { m_expression = "rise if 1", m_eventMode = 2 }
            ] }
        };
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "loop" }, m_modifier = node
        };
        var words = Variables.Of(new hkbBehaviorGraph
        {
            m_data = new()
            {
                m_variableInfos = [new() { m_type = 0 }],
                m_stringData = new() { m_variableNames = ["enabled"], m_eventNames = ["once", "rise"] }
            }
        });
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        Assert.False(player.InitialEnables.Last().Enabled);
        words.Set(0, 1);
        var first = player.Step(.125f, [7]);
        Assert.Equal([EnableOperation.Deactivate, EnableOperation.Copy, EnableOperation.Activate],
            first.Enables.Select(e => e.Operation));
        Assert.Equal([0, 1], first.After.Select(e => e.EventId));
        Assert.False(words.Bool(0));
        Assert.Empty(player.Step(.125f, []).Expressions);
        words.Set(0, 1);
        var resumed = player.Step(.125f, []);
        Assert.Equal([0, 1], resumed.After.Select(e => e.EventId));
        Assert.Equal(.375f, resumed.DestinationElapsed);
        Assert.True(node.m_enable);
    }

    [Fact]
    public void RepeatedGateEventsRearmTheTimerWithoutRewindingTheClip()
    {
        var graph = Machine();
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "loop" },
            m_modifier = new hkbEventDrivenModifier
            {
                m_enable = true, m_name = "window", m_activateEventId = 7, m_deactivateEventId = 7,
                m_modifier = new hkbTimerModifier
                {
                    m_enable = true, m_name = "timeout", m_alarmTimeSeconds = .125f, m_alarmEvent = new() { m_id = 7 }
                }
            }
        };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(graph, Variables.Empty, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }, cues: [new("7", 0)]), int.Parse);
        var open = player.Step(.125f, []);
        Assert.Empty(open.Timers);
        Assert.Equal(7, Assert.Single(open.After).EventId);
        Assert.Equal(.125f, Assert.Single(player.Step(.125f, []).Timers).Elapsed);
        var restart = player.Step(.125f, [7, 7]);
        Assert.Equal([false, true], restart.ModifierEvents.Select(e => e.Active));
        Assert.Equal(.125f, Assert.Single(restart.Timers).Elapsed);
        Assert.Equal(.375f, restart.DestinationElapsed);
        var close = player.Step(.125f, []);
        Assert.Equal(7, Assert.Single(close.Timers).Alarm);
        Assert.False(Assert.Single(close.ModifierEvents).Active);
        Assert.Empty(player.Step(.125f, []).Timers);
    }

    [Theory]
    [InlineData(false, true, 2)]
    [InlineData(true, true, 2)]
    [InlineData(false, true, 0)]
    [InlineData(true, true, 0)]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 0)]
    public void LatchGenerationCanRestoreTheWordAfterAnotherLatchRetires(bool shared, bool cloned, int flags)
    {
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .25f } });
        var words = Variables.Of(new hkbBehaviorGraph
        {
            m_data = new() { m_variableInfos = [new() { m_type = (sbyte)VariableType.VARIABLE_TYPE_BOOL }] }
        });
        foreach (var state in graph.m_states)
            state.m_generator = new hkbModifierGenerator
            {
                m_generator = new hkbClipGenerator { m_name = state.m_stateId.ToString() },
                m_modifier = new BSIsActiveModifier
                {
                    m_enable = true, m_userData = (ulong)flags, m_name = $"flag{state.m_stateId}",
                    m_variableBindingSet = new()
                    {
                        m_indexOfBindingToEnable = -1,
                        m_bindings = [new() { m_memberPath = "bIsActive0", m_bitIndex = -1, m_variableIndex = 0 }]
                    }
                }
            };
        if (shared)
            ((hkbModifierGenerator)graph.m_states[1].m_generator!).m_modifier =
                ((hkbModifierGenerator)graph.m_states[0].m_generator!).m_modifier;
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse, cloneModifiers: cloned);
        Assert.True(words.Bool(0));
        var first = player.Step(.125f, [1]);
        var last = player.Step(.125f, []);
        bool repeats = cloned && flags == 0;
        Assert.Equal(flags == 2 ? 0 : shared && !cloned ? 1 : 2,
            first.Writes.Count(w => w.Pass == ModifierPass.Generate));
        Assert.Equal(repeats ? 1 : 0, last.Writes.Count(w => w.Pass == ModifierPass.Generate));
        if (shared)
        {
            Assert.Single(first.Writes, w => w.Pass == ModifierPass.Update);
            Assert.Single(last.Writes, w => w.Pass == ModifierPass.Update);
            Assert.True(words.Bool(0));
            return;
        }
        Assert.Equal(["flag1", "flag0", "flag0"], last.Writes.Take(3).Select(w => w.Modifier));
        Assert.Equal([true, true, false], last.Writes.Take(3).Select(w => w.Value));
        Assert.Equal(repeats, words.Bool(0));
        player.Step(.125f, []);
        Assert.True(words.Bool(0));
    }

    [Fact]
    public void CueDrivenSynchronizedTransitionSeeksTheWholeDestinationBeforeDrawing()
    {
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_flags = 2, m_duration = .5f } });
        graph.m_states[0].m_generator!.m_name = "source";
        graph.m_states[1].m_generator = new hkbBlenderGenerator
        {
            m_name = "pair", m_flags = 17, m_indexOfSyncMasterChild = -1, m_blendParameter = .5f,
            m_children = [
                new() { m_weight = 0, m_worldFromModelWeight = 1, m_generator = new hkbClipGenerator { m_name = "short" } },
                new() { m_weight = 1, m_worldFromModelWeight = 1, m_generator = new hkbClipGenerator { m_name = "long" } }
            ]
        };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MotionClip Resolve(hkbClipGenerator g)
        {
            float duration = g.m_name == "long" ? 2 : 1;
            return new(g.m_name, rig, new()
            {
                Duration = duration, TrackCount = 1, FrameCount = 2, FrameDuration = duration,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity]
            }, cues: g.m_name == "source" ? [new("1", .125)] : []);
        }
        var player = new MachinePlayer(graph, Variables.Empty, Resolve, int.Parse);
        var step = player.Step(.25f, [], 0);
        Assert.Equal("source", Assert.Single(step.Entries).Clip);
        Assert.Null(step.DestinationElapsed);
        Assert.Equal([new ClipSeek("short", 0), new("long", 0), new("long", .5f), new("short", .25f)], step.Seeks);
        Assert.Equal([.25, .25, .5], step.Pose.Clocks.Select(c => c.Local));
        Assert.Equal([.25f, .5f, .25f], player.Collect(0).Select(c => c.Motion.LocalTime));
        Assert.Equal([.125f, .25f, .125f], player.Step(.125f, []).ClipUpdates.Select(c => c.Delta));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PoweredToRigidUsesLiveCharacterThenCapturesNextUpdateForTheEffect(bool machineArm)
    {
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = 1, m_blendCurve = 1 } });
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "free" },
            m_modifier = new hkbPoweredRagdollControlsModifier { m_enable = true,
                m_controlData = new() { m_maxForce = 50 }, m_worldFromModelModeData = new() { m_mode = 4 } }
        };
        graph.m_states[1].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "return" },
            m_modifier = new hkbRigidBodyRagdollControlsModifier { m_enable = true,
                m_controlData = new() { m_durationToBlend = .5f, m_keyFrameHierarchyControlData = new() } }
        };
        if (machineArm)
        {
            var parent = Machine();
            parent.m_states[0].m_generator = new hkbBlenderGenerator
            {
                m_flags = 16, m_indexOfSyncMasterChild = -1, m_blendParameter = .25f,
                m_children = [
                    new() { m_weight = 0, m_worldFromModelWeight = 1, m_generator = graph },
                    new() { m_weight = 1, m_worldFromModelWeight = 0, m_generator = new hkbModifierGenerator
                    {
                        m_generator = new hkbClipGenerator { m_name = "masked" },
                        m_modifier = new hkbKeyframeBonesModifier
                        {
                            m_enable = true, m_keyframedBonesList = new() { m_boneIndices = [0] }
                        }
                    }, m_boneWeights = new() { m_boneWeights = [0] } }
                ]
            };
            graph = parent;
        }
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(graph, Variables.Empty, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse, ragdollBoneCount: 1);
        foreach (var (position, expected, weight) in new[] { (8, 6, .25f), (12, 6, .5f), (16, 3, .75f) })
        {
            var frame = player.Step(.25f, position == 8 ? [1] : [],
                characterPose: [BoneTransform.Identity with { Translation = position * Vector3.UnitX }]);
            Assert.Equal(50, frame.Drives[1].Powered![0]!.MaxForce);
            Assert.Equal(!machineArm, frame.FinalDrives!.ReplacedSourcePose);
            Assert.Null(frame.FinalDrives.Powered);
            float w = machineArm ? .75f : 1;
            Assert.Equal(new DriveFractions(weight*w, weight*w, 0, (1-weight)*w, 1-w, 0), frame.FinalDrives.Fractions);
            if (machineArm) Assert.Equal([1f], frame.FinalDrives.Keyframed!);
            Assert.Equal(expected, frame.Pose.Local[0].Translation.X);
            Assert.Equal(frame.Pose.Local, player.Snapshot().Local);
        }
        var done = player.Step(.25f, []);
        Assert.False(done.FinalDrives!.ReplacedSourcePose);
        Assert.Null(done.FinalDrives.WorldFromModel);
        Assert.Equal(Vector3.Zero, done.Pose.Local[0].Translation);
    }

    [Fact]
    public void SharedMaskWritesBothFadeOutputsButLiveKeyframeRowsRemainExclusive()
    {
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = 1, m_blendCurve = 1 } });
        var mask = new hkbKeyframeBonesModifier
        {
            m_enable = true, m_keyframedBonesList = new() { m_boneIndices = [1] }
        };
        foreach (var state in graph.m_states)
            state.m_generator = new hkbModifierGenerator
            {
                m_name = $"wrapper{state.m_stateId}", m_generator = state.m_generator,
                m_modifier = new hkbModifierList { m_enable = true, m_modifiers = [mask] }
            };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MachinePlayer Create() => new(graph, Variables.Empty, g => new("clip", rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse, ragdollBoneCount: 2);
        var player = Create();
        var step = player.Step(.25f, [1]);
        Assert.Equal(["wrapper1", "wrapper0"], step.Drives.Select(d => d.Generator));
        Assert.NotSame(step.Drives[0].Keyframed, step.Drives[1].Keyframed);
        Assert.Equal([0f, 1f], step.FinalDrives!.Keyframed!);
        Assert.Equal(1, step.FinalDrives.Fractions.Keyframed);
        Assert.Equal("wrapper1", Assert.Single(player.Step(.75f, []).Drives).Generator);
        mask.m_keyframeInfo = [new() { m_boneIndex = 1, m_isValid = true }];
        Assert.Throws<NotSupportedException>(() => Create().Step(.25f, [1]));
    }

    [Fact]
    public void OuterDriveInheritsTheInnerPaletteWithoutChangingItsTrace()
    {
        var graph = Machine();
        hkbModifierGenerator Drive(string name, float force, short[] indices, hkbGenerator child) => new()
        {
            m_name = name, m_generator = child,
            m_modifier = new hkbPoweredRagdollControlsModifier
            {
                m_enable = true, m_controlData = new() { m_maxForce = force },
                m_bones = new() { m_boneIndices = indices }, m_worldFromModelModeData = new() { m_mode = 3 }
            }
        };
        var baseDrive = Drive("base", 10, [], new hkbClipGenerator { m_name = "rest" });
        var overrideDrive = Drive("override", 0, [1], baseDrive);
        graph.m_states[0].m_generator = overrideDrive;
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MachinePlayer Create() => new(graph, Variables.Empty, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse, ragdollBoneCount: 3);
        var frame = Create().Step(.1f, []);
        Assert.Equal(["base", "override"], frame.Drives.Select(d => d.Generator));
        Assert.Equal([10f, 10f, 10f], frame.Drives[0].Powered!.Select(d => d!.MaxForce));
        Assert.Equal([10f, 0f, 10f], frame.FinalDrives!.Powered!.Select(d => d!.MaxForce));
        baseDrive.m_generator = overrideDrive;
        Assert.Throws<InvalidDataException>(() => Create());
    }

    [Fact]
    public void DrivePaletteHolesAdvanceTheWeightCursorButNotTheDataCursor()
    {
        static RagdollControls Drive(float force, params short[] indices) => RagdollControls.Generate(5,
            [new hkbPoweredRagdollControlsModifier { m_enable = true, m_bones = new() { m_boneIndices = indices },
                m_controlData = new() { m_maxForce = force } }]);
        var result = RagdollControls.Transition(Drive(2, 0, 4), Drive(4, 2), .25f)!;
        // AEC8AA consumes .75, .25, .75 on slots 0, 1 and 2. Slot 4
        // retains the raw accumulated value.
        Assert.Equal([2f, null, 4f/3, null, 1.5f], result.Powered!.Select(v => v?.MaxForce));
    }

    [Fact]
    public void SiblingGatesSwitchDriveAndTimerInTheSameEventPass()
    {
        static hkbModifier Drive(float force) => new hkbPoweredRagdollControlsModifier
        {
            m_enable = true, m_controlData = new() { m_maxForce = force }
        };
        var graph = Machine();
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "rest" },
            m_modifier = new hkbModifierList { m_enable = true, m_modifiers = [
                new hkbEventDrivenModifier { m_enable = true, m_activeByDefault = true, m_name = "free",
                    m_activateEventId = -1, m_deactivateEventId = 70, m_modifier = Drive(0) },
                new hkbEventDrivenModifier { m_enable = true, m_name = "matching",
                    m_activateEventId = 70, m_deactivateEventId = -1,
                    m_modifier = new hkbModifierList { m_enable = true, m_modifiers = [
                        Drive(200), new hkbTimerModifier { m_enable = true, m_alarmTimeSeconds = .125f,
                            m_alarmEvent = new() { m_id = 13 } }
                    ] } }
            ] }
        };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(graph, Variables.Empty, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse, ragdollBoneCount: 1);
        var free = player.Step(.125f, []);
        Assert.Empty(free.Timers);
        Assert.Equal(0, Assert.Single(free.Drives).Powered![0]!.MaxForce);
        var switched = player.Step(.125f, [70]);
        Assert.Equal(["free", "matching"], switched.ModifierEvents.Select(e => e.Modifier));
        Assert.Equal(200, Assert.Single(switched.Drives).Powered![0]!.MaxForce);
        Assert.Null(Assert.Single(switched.Timers).Alarm);
        Assert.Equal(13, Assert.Single(player.Step(.125f, [70]).After).EventId);
    }

    [Fact]
    public void ContactCallbacksUseBodyIdentityAndOnlyReachTheExistingClone()
    {
        var graph = Machine(new Edge { m_eventId = 11, m_toStateId = 1 });
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "fall" },
            m_modifier = new hkbEventDrivenModifier
            {
                m_enable = true, m_activeByDefault = true, m_activateEventId = 7, m_deactivateEventId = 8,
                m_modifier = new BSRagdollContactListenerModifier
                {
                    m_enable = true, m_name = "listen", m_contactEvent = new() { m_id = 11 },
                    m_bones = new() { m_boneIndices = [2, 1, 0] }
                }
            }
        };
        graph.m_states[1].m_generator!.m_name = "physics";
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(graph, Variables.Empty, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse, ragdollBodyMap: [1, -1, 2, 1, 0]);
        var hit = new RagdollContact(0, -1, -.25f);
        Assert.Throws<InvalidDataException>(() => player.Step(.1f, [], contacts: [hit, new(1, -1, -1)]));
        var ignored = player.Step(.1f, [], contacts: [new(2, 3, -1), new(-1, 0, 0), new(4, -1, -1)]);
        Assert.Equal([2, 1], Assert.Single(ignored.Contacts).Bodies);
        Assert.False(ignored.Contacts[0].Hit);
        var reopened = player.Step(.1f, [8, 7], contacts: [hit]);
        Assert.False(Assert.Single(reopened.Contacts).Hit);
        var collision = player.Step(.1f, [], contacts: [hit, hit, new(4, 2, -.25f)]);
        Assert.Equal(11, Assert.Single(collision.Contacts).Raised);
        Assert.Equal(1, Assert.Single(collision.After, e => e.EventId == 11).TargetState);
        Assert.Empty(player.Step(.1f, [], contacts: [hit]).Contacts);
    }

    [Fact]
    public void AdditiveControlsPreserveUnsetLanesAndCanExceedUnitFraction()
    {
        static ModifierTracks Arm(short bone, float gain) => new(
            RagdollControls.Generate(3, [new hkbKeyframeBonesModifier
            {
                m_enable = true, m_keyframedBonesList = new() { m_boneIndices = [bone] }
            }]), new(Enumerable.Repeat(gain, 12).ToArray(), 1));
        var a = Arm(0, .5f);
        var b = Arm(1, .75f);
        var mixed = ModifierTracks.Blend([(b, .25f), (a, .5f)], additive: [true, false]);
        Assert.Equal(1.25f, mixed.Foot!.Fraction);
        Assert.Equal(.6875f, mixed.Foot.Gains[0]);
        Assert.Equal([1f, .25f, 0f], mixed.Drives!.Keyframed!);

        var deltas = ModifierTracks.Blend([(a, .5f), (b, .25f)], additive: [true, true]);
        Assert.Equal([.5f, .75f, 3.40282e38f], deltas.Drives!.Keyframed!);
        var parent = ModifierTracks.Blend([(deltas, .5f), (Arm(2, 0), .25f)]);
        Assert.Equal(1, parent.Drives!.Keyframed![2]);
    }

    [Fact]
    public void DifferenceScalesPositiveTrackDataAndItsParentSkipsNegativeFractions()
    {
        static ModifierTracks Foot(float gain, float fraction) =>
            new(null, new(Enumerable.Repeat(gain, 12).ToArray(), fraction));
        var a = Foot(.75f, 1);
        var b = Foot(.25f, .5f);
        var delta = ModifierTracks.Blend([(a, .5f), (b, .25f)], subtractLast: true);
        Assert.Equal(.5f, delta.Foot!.Fraction);
        Assert.Equal(.125f, delta.Foot.Gains[0]);
        var inverse = ModifierTracks.Blend([(b, .5f), (a, .25f)], subtractLast: true);
        Assert.Equal(-.5f, inverse.Foot!.Fraction);
        Assert.Equal(-.5f, inverse.Foot.Gains[0]);
        var parent = ModifierTracks.Blend([(a, .25f), (inverse, .5f)], additive: [false, true]);
        Assert.Equal(1, parent.Foot!.Fraction);
        Assert.Equal(.75f, parent.Foot.Gains[0]);
    }

    [Fact]
    public void KeyframeActivationResetsSparseTargetsWithoutChangingTheMaskOrSavedRows()
    {
        var key = new hkbKeyframeBonesModifier
        {
            m_enable = true, m_keyframedBonesList = new() { m_boneIndices = [1] },
            m_keyframeInfo = [new() { m_boneIndex = 0, m_isValid = true, m_keyframedRotation = Quaternion.Identity }]
        };
        var saved = RagdollControls.Generate(2, [key], activate: true);
        Assert.Null(saved.Targets);
        Assert.Equal([0f, 1f], saved.Keyframed!);
        Assert.True(key.m_keyframeInfo[0].m_isValid);
        Assert.Equal(0, Assert.Single(RagdollControls.Generate(2, [key]).Targets!).Bone);
        Assert.Empty(RagdollControls.Generate(2, [key, key]).Targets!);
        var live = new ModifierTracks(RagdollControls.Generate(2, [key]), null);
        var mask = new ModifierTracks(saved, new FootControlTrack(Enumerable.Repeat(.5f, 12).ToArray(), 1));
        var blended = ModifierTracks.Blend([(mask, .75f), (live, .25f)]);
        Assert.Equal(.25f, blended.Drives!.Fractions.Targets);
        Assert.Equal(Quaternion.Identity, Assert.Single(blended.Drives.Targets!).Rotation);
        Assert.Equal(.75f, blended.Foot!.Fraction);
        Assert.Equal(.5f, blended.Foot.Gains[0]);
        Assert.Throws<NotSupportedException>(() => ModifierTracks.Blend([(live, .5f), (live, .5f)]));
    }

    [Fact]
    public void RagdollDrivesArePrivateToEachSurvivingGeneratorAndEachGeneration()
    {
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .25f } });
        for (short i = 0; i < 2; i++)
            graph.m_states[i].m_generator = new hkbModifierGenerator
            {
                m_name = $"branch{i}", m_generator = new hkbClipGenerator { m_name = $"clip{i}" },
                m_modifier = new hkbModifierList { m_enable = true, m_modifiers = [
                    new hkbKeyframeBonesModifier { m_enable = true, m_keyframedBonesList = new() { m_boneIndices = [i] } },
                    new hkbPoweredRagdollControlsModifier { m_enable = true, m_controlData = new() { m_maxForce = 200 * i },
                        m_bones = new() { m_boneIndices = [i] } }
                ] }
            };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MotionClip Resolve(hkbClipGenerator g) => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        });
        Assert.Throws<NotSupportedException>(() => new MachinePlayer(graph, Variables.Empty, Resolve, int.Parse));
        var player = new MachinePlayer(graph, Variables.Empty, Resolve, int.Parse, ragdollBoneCount: 2);
        var both = player.Step(.125f, [1]).Drives;
        Assert.Equal(["branch1", "branch0"], both.Select(t => t.Generator));
        Assert.Equal([0f, 1f], both[0].Keyframed!);
        Assert.Equal(200, both[0].Powered![1]!.MaxForce);
        Assert.Null(both[0].Powered![0]);
        Assert.Equal(0, both[1].Powered![0]!.MaxForce);
        Assert.Empty(player.Step(.125f, [], generateModifiers: false).Drives);
        var current = Assert.Single(player.Step(.125f, []).Drives);
        Assert.NotSame(both[0], current);
        Assert.Equal([1f, 0f], both[1].Keyframed!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChildFootTrackReachesOuterSolverBeforeASecondWriterOverridesIt(bool machineArm)
    {
        var rig = new Skeleton { Name = "leg", Bones = [
            new Bone("root", -1, BoneTransform.Identity), new Bone("hip", 0, BoneTransform.Identity),
            new Bone("knee", 1, BoneTransform.Identity), new Bone("ankle", 2, BoneTransform.Identity)] };
        BoneTransform At(float y, float z) => BoneTransform.Identity with { Translation = new(0, y, z) };
        static hkbFootIkControlsModifier Writer(string name, float gain) => new()
        {
            m_enable = true, m_name = name, m_controlData = new() { m_gains = new() { m_onOffGain = gain } }
        };
        var child = Machine(new Edge { m_eventId = 12, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = 1, m_blendCurve = 1 } });
        child.m_states[0].m_generator = new hkbClipGenerator { m_name = "rest" };
        child.m_states[1].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "reach" }, m_modifier = Writer("inner", 1)
        };
        hkbGenerator source = child;
        if (machineArm)
            source = new hkbBlenderGenerator
            {
                m_flags = 16, m_indexOfSyncMasterChild = -1, m_blendParameter = .25f,
                m_children = [
                    new() { m_weight = 0, m_worldFromModelWeight = 1, m_generator = child },
                    new() { m_weight = 1, m_worldFromModelWeight = 0, m_generator = new hkbModifierGenerator
                    {
                        m_modifier = Writer("arm", .5f), m_generator = new hkbClipGenerator { m_name = "other" }
                    } }
                ]
            };
        var graph = Machine();
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = source,
            m_modifier = new hkbModifierList { m_enable = true, m_modifiers = [
                new hkbFootIkModifier
                {
                    m_enable = true, m_name = "probe", m_useTrackData = true,
                    m_raycastDistanceUp = 16, m_raycastDistanceDown = 12,
                    m_legs = [new()
                    {
                        m_hipIndex = 1, m_kneeIndex = 2, m_ankleIndex = 3, m_kneeAxisLS = Vector4.UnitX,
                        m_footPlantedAnkleHeightMS = 10, m_footRaisedAnkleHeightMS = 16,
                        m_minAnkleHeightMS = -10, m_maxAnkleHeightMS = 60,
                        m_maxKneeAngleDegrees = 179, m_maxAnkleAngleDegrees = 60, m_ungroundedEvent = new() { m_id = -1 }
                    }]
                }, Writer("outer", .25f)] }
        };
        var player = new MachinePlayer(graph, Variables.Empty, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 4, FrameCount = 1, FrameDuration = 1,
            Transforms = [At(0, 0), At(0, 22), At(4, -9), At(-4, -7)]
        }), int.Parse, castFootRay: _ => null);
        var first = player.Step(.1f, []);
        var initial = Assert.Single(first.Feet);
        if (machineArm)
        {
            Assert.Equal(.25f, initial.InputTrack!.Fraction);
            Assert.Equal(.5f, initial.InputTrack.Gains[0]);
            Assert.Single(initial.Queries);
        }
        else
        {
            Assert.Null(initial.InputTrack);
            Assert.Empty(initial.Queries);
        }
        var fade = player.Step(.25f, [12]);
        Assert.Equal(machineArm ? ["inner", "arm", "outer"] : new[] { "inner", "outer" },
            fade.FootWriters.Select(s => s.Modifier));
        var probe = Assert.Single(fade.Feet);
        Assert.Single(probe.Queries);
        Assert.Equal(machineArm ? .4375f : .25f, probe.InputTrack!.Fraction);
        Assert.Equal(machineArm ? .875f : 1, probe.InputTrack.Gains[0]);
        Assert.Equal(1, fade.FinalFootTrack!.Fraction);
        Assert.Equal(.25f, fade.FinalFootTrack.Gains[0]);
        Assert.Null(player.Step(.25f, [], generateModifiers: false).FinalFootTrack);
        Assert.Equal(machineArm ? .8125f : .75f, Assert.Single(player.Step(.25f, []).Feet).InputTrack!.Fraction);
        Assert.Equal(machineArm ? .4375f : .25f, probe.InputTrack.Fraction);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FootQueriesRunOncePerGenerationAndMissEventsReadThePreviousResult(bool privateArm)
    {
        var rig = new Skeleton { Name = "leg", Bones = [
            new Bone("root", -1, BoneTransform.Identity), new Bone("hip", 0, BoneTransform.Identity),
            new Bone("knee", 1, BoneTransform.Identity), new Bone("ankle", 2, BoneTransform.Identity)] };
        BoneTransform At(float y, float z) => BoneTransform.Identity with { Translation = new(0, y, z) };
        var graph = Machine();
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "stand" },
            m_modifier = new hkbFootIkModifier
            {
                m_enable = true, m_name = "foot", m_raycastDistanceUp = 16, m_raycastDistanceDown = 12,
                m_gains = new() { m_onOffGain = 1, m_ankleOrientationGain = 1, m_worldFromModelFeedbackGain = 1 },
                m_legs = [new()
                {
                    m_hipIndex = 1, m_kneeIndex = 2, m_ankleIndex = 3, m_kneeAxisLS = Vector4.UnitX,
                    m_footPlantedAnkleHeightMS = 10, m_footRaisedAnkleHeightMS = 16,
                    m_minAnkleHeightMS = -10, m_maxAnkleHeightMS = 60,
                    m_maxKneeAngleDegrees = 179, m_maxAnkleAngleDegrees = 60,
                    m_ungroundedEvent = new() { m_id = 71, m_payload = new hkbStringEventPayload { m_data = "paw" } }
                }],
                m_variableBindingSet = new()
                {
                    m_indexOfBindingToEnable = -1,
                    m_bindings = [
                        new() { m_memberPath = "verticalOffset", m_variableIndex = 0, m_bitIndex = -1 },
                        new() { m_memberPath = "errorOut", m_variableIndex = 1, m_bitIndex = -1 },
                        new() { m_memberPath = "legs:0/verticalError", m_variableIndex = 2, m_bitIndex = -1 }]
                }
            }
        };
        if (privateArm)
            graph.m_states[0].m_generator = new hkbBlenderGenerator
            {
                m_indexOfSyncMasterChild = -1,
                m_children = [
                    new() { m_generator = new hkbClipGenerator { m_name = "base" }, m_weight = 1, m_worldFromModelWeight = 1 },
                    new() { m_generator = graph.m_states[0].m_generator, m_weight = 1, m_worldFromModelWeight = 0,
                        m_boneWeights = new() { m_boneWeights = [0, 0, 0, 0] } }
                ]
            };
        var words = Variables.Of(("shift", 1), ("previous", -1), ("current", -1));
        int rays = 0;
        var player = new MachinePlayer(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 4, FrameCount = 1, FrameDuration = 1,
            Transforms = [At(0, 0), At(0, 22), At(4, -9), At(-4, -7)]
        }), int.Parse, castFootRay: _ => ++rays == 1 ? new(.5f, Vector3.UnitZ) : null);
        Assert.Equal(0f, words.Real(2));
        var first = player.Step(.1f, []);
        Assert.Equal(privateArm ? 0 : 1, first.Pose.Local[0].Translation.Z);
        Assert.Equal(9f, words.Real(2));
        Assert.Equal(0f, words.Real(1));
        Assert.Equal(first.Pose.Local, player.Snapshot().Local);
        Assert.Equal(1, rays);
        var miss = player.Step(.1f, []);
        Assert.Empty(miss.After);
        Assert.Equal(9f, words.Real(1));
        Assert.Equal(9f, Assert.Single(miss.Feet).Result.World.Translation.Z);
        Assert.Equal(privateArm ? 0f : 9f, miss.Pose.WorldFromIdentity!.Value.Translation.Z);
        Assert.Equal(0f, words.Real(2));
        var skipped = Assert.Single(player.Step(.1f, [], generateModifiers: false).After);
        Assert.Equal((71, "paw"), (skipped.EventId, skipped.Payload));
        Assert.Equal(2, rays);
        Assert.Equal(skipped, Assert.Single(player.Step(.1f, []).After));
        Assert.True(Assert.Single(first.Feet).Result.Legs[0].Hit);
    }

    [Fact]
    public void LimbContactRotatesOnlyThePivotAndRetainsHistoryAcrossRefusedBatches()
    {
        var tip = BoneTransform.Identity with { Translation = new(0, -70, 0) };
        var rig = new Skeleton { Name = "tail", Bones = [new Bone("pivot", -1, BoneTransform.Identity), new Bone("tip", 0, tip)] };
        var machine = Machine();
        machine.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "rest" },
            m_modifier = new BSLimbIKModifier { m_enable = true, m_endBoneIndex = 1, m_gain = .25f,
                m_limitAngleDegrees = 90, m_castOffset = 1, m_boneRadius = .5f }
        };
        var filter = new SkyrimCollisionFilter();
        var sphere = FootRayShape.Sphere(1, Matrix4x4.Identity, .35f);
        int batches = 0, casts = 0;
        var player = new MachinePlayer(machine, Variables.Empty, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 2, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, tip, BoneTransform.Identity, tip]
        }), int.Parse, limbScene: bounds =>
        {
            Assert.True(bounds.Min.Y < -1 && bounds.Max.Y == 0);
            if (++batches == 2) return null;
            return new(0x12340008, filter, ray =>
            {
                casts++;
                Assert.Equal(0x1234002bu, ray.Filter);
                var center = new Vector3(0, -1, -.2f);
                return batches == 1 ? sphere.Cast(ray with { From = ray.From-center, To = ray.To-center }) : null;
            });
        });
        var hit = player.StepWrapper(1f/30).Pose;
        Assert.True(hit.Local[0].Rotation.X < 0);
        Assert.Equal(tip, hit.Local[1]);
        Assert.Equal(hit.Local, player.Snapshot().Local);
        Assert.Equal(1, batches);
        Assert.Equal(Quaternion.Identity, player.StepWrapper(1f/30).Pose.Local[0].Rotation);
        float recovering = player.StepWrapper(1f/30).Pose.Local[0].Rotation.X;
        Assert.True(recovering > hit.Local[0].Rotation.X && recovering < 0);
        Assert.Equal(4, casts);
    }

    [Fact]
    public void LookAtUsesQuadTargetsAndQueuesItsThresholdCrossingAfterGeneration()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("head", -1, BoneTransform.Identity)] };
        var machine = Machine();
        var saved = new BSLookAtModifier
        {
            m_name = "gaze", m_enable = true, m_lookAtTarget = true,
            m_bones = [new() { m_index = 0, m_enabled = true, m_fwdAxisLS = Vector4.UnitY, m_limitAngleDegrees = 90 }],
            m_limitAngleDegrees = 50, m_limitAngleThresholdDegrees = 20,
            m_onGain = 1, m_offGain = 1, m_targetOutOfLimitEvent = new()
                { m_id = 42, m_payload = new hkbStringEventPayload { m_data = "turn" } },
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_memberPath = "targetLocation", m_variableIndex = 0, m_bitIndex = -1 },
                    new() { m_memberPath = "targetOutsideLimits", m_variableIndex = 1, m_bitIndex = -1 }]
            }
        };
        machine.m_states[0].m_generator = new hkbModifierGenerator
            { m_generator = new hkbClipGenerator { m_name = "idle" }, m_modifier = saved };
        var graph = new hkbBehaviorGraph
        {
            m_data = new()
            {
                m_variableInfos = [new() { m_type = 7 }, new() { m_type = 0 }],
                m_variableInitialValues = new()
                {
                    m_wordVariableValues = [new() { m_value = 1 }, new()],
                    m_quadVariableValues = [Vector4.UnitX, new(1, 1, 0, 5)]
                }
            }
        };
        var words = Variables.Of(graph);
        var player = new MachinePlayer(machine, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        var first = player.Step(1f / 30, []);
        Assert.False(words.Bool(1));
        Assert.True(Vector3.Distance(Vector3.Normalize(new Vector3(1, 1, 0)),
            Vector3.Transform(Vector3.UnitY, first.Pose.Local[0].Rotation)) < 1e-6f);
        words.SetVector(0, -Vector4.UnitY);
        Assert.Equal(first.Pose.Local, player.Snapshot().Local);
        Assert.Empty(player.Step(1f / 30, [], generateModifiers: false).Looks);
        Assert.False(words.Bool(1));
        var outside = player.Step(1f / 30, []);
        Assert.True(words.Bool(1));
        Assert.Contains(new GraphEvent(42, "turn"), outside.PendingEvents);
        Assert.DoesNotContain(outside.After, e => e.EventId == 42);
        words.SetVector(0, new(2, 1, 0, 0));
        var band = player.Step(1f / 30, []);
        Assert.Contains(band.Before, e => e.EventId == 42 && e.Payload == "turn");
        Assert.True(Assert.Single(band.Looks).Outside);
        Assert.DoesNotContain(42, band.Queued);
        words.SetVector(0, Vector4.UnitY);
        Assert.False(Assert.Single(player.Step(1f / 30, []).Looks).Outside);
        Assert.Equal(new Vector4(1, 1, 0, 5), Variables.Of(graph).Vector(0));
        Assert.Equal(Vector4.Zero, saved.m_targetLocation);
    }

    [Theory]
    [InlineData(true, false, 7f)]
    [InlineData(false, false, 12f)]
    [InlineData(true, true, 14f)]
    [InlineData(false, true, 12f)]
    public void OnlyAnActiveTwistMakesMissingBonesContributeToTheParent(bool active, bool additive, float expected)
    {
        var rest = BoneTransform.Identity with { Translation = new(0, 2, 0) };
        var rig = new Skeleton { Name = "test", Bones = [
            new Bone("spine", -1, BoneTransform.Identity), new Bone("head", 0, rest)] };
        var machine = Machine();
        machine.m_states[0].m_generator = new hkbBlenderGenerator
        {
            m_indexOfSyncMasterChild = -1,
            m_children = [
                new() { m_generator = new hkbClipGenerator { m_name = "head" }, m_weight = 1 },
                new() { m_generator = new hkbModifierGenerator
                {
                    m_generator = new hkbClipGenerator { m_name = "spine" },
                    m_modifier = new hkbTwistModifier
                    {
                        m_enable = true, m_axisOfRotation = Vector4.UnitZ, m_twistAngle = 0,
                        m_startBoneIndex = (short)(active ? 0 : -1), m_endBoneIndex = 0, m_isAdditive = true
                    }
                }, m_weight = 1 }
            ]
        };
        var player = new MachinePlayer(machine, Variables.Of(("angle", 0)), g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 1, FrameDuration = 1,
            TrackToBone = [(short)(g.m_name == "head" ? 1 : 0)],
            Transforms = [rest with { Translation = new(0, 12, 0) }]
        }, additive: additive && g.m_name == "spine"), int.Parse);
        Assert.Equal(expected, player.Step(1f / 30, []).Pose.Local[1].Translation.Y);
        Assert.Equal(expected, player.Snapshot().Local[1].Translation.Y);
        Assert.Equal(12, player.Step(1f / 30, [], generateModifiers: false).Pose.Local[1].Translation.Y);
    }

    [Fact]
    public void ModelTwistTurnsTheHeadAroundWorldUpInAnIdentityModelWithoutAccumulatingSnapshots()
    {
        var rig = new Skeleton { Name = "test", Bones = [
            new Bone("spine", -1, BoneTransform.Identity), new Bone("neck", 0, BoneTransform.Identity),
            new Bone("head", 1, BoneTransform.Identity), new Bone("nose", 2, BoneTransform.Identity)] };
        var spine = BoneTransform.Identity with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2) };
        var nose = BoneTransform.Identity with { Translation = Vector3.UnitX };
        var machine = Machine();
        machine.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "look" },
            m_modifier = new hkbTwistModifier
            {
                m_name = "yaw", m_enable = true, m_axisOfRotation = Vector4.UnitZ,
                m_startBoneIndex = 1, m_endBoneIndex = 2, m_isAdditive = true,
                m_variableBindingSet = new()
                {
                    m_indexOfBindingToEnable = -1,
                    m_bindings = [new() { m_memberPath = "twistAngle", m_variableIndex = 0, m_bitIndex = -1 }]
                }
            }
        };
        var words = Variables.Of(("angle", 90f));
        var player = new MachinePlayer(machine, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 4, FrameCount = 2, FrameDuration = 1,
            Transforms = [spine, BoneTransform.Identity, BoneTransform.Identity, nose,
                          spine, BoneTransform.Identity, BoneTransform.Identity, nose]
        }), int.Parse);
        var frame = player.Step(1f / 30, []);
        Assert.Equal(90f, Assert.Single(frame.Twists).Degrees);
        Assert.True(Vector3.Distance(Vector3.UnitY, frame.Pose.Model[3].Translation) < 1e-6f);
        Assert.Equal(BoneTransform.Identity, frame.Pose.Extracted);
        words.Set(0, -90f);
        Assert.Equal(frame.Pose.Local, player.Snapshot().Local);
        var skipped = player.Step(1f / 30, [], generateModifiers: false);
        Assert.Empty(skipped.Twists);
        Assert.Equal(Vector3.UnitX, skipped.Pose.Model[3].Translation);
        Assert.True(Vector3.Distance(-Vector3.UnitY, player.Step(1f / 30, []).Pose.Model[3].Translation) < 1e-6f);
    }

    [Fact]
    public void InterpolationUsesTheMappedUpdateStepAndReadsFeedbackFromTheGraph()
    {
        var graph = Machine(new Edge
        {
            m_eventId = 1, m_toStateId = 1, m_transition = new hkbBlendingTransitionEffect { m_duration = .25f }
        });
        var words = Variables.Of(("CastBlendDamped", .5f), ("CastBlend", 1f), ("CastBlendGain", .25f));
        foreach (var state in graph.m_states)
            state.m_generator = new hkbModifierGenerator
            {
                m_generator = new hkbClipGenerator { m_name = $"clip{state.m_stateId}" },
                m_modifier = new BSInterpValueModifier
                {
                    m_name = $"cast{state.m_stateId}", m_enable = true, m_userData = 2,
                    m_variableBindingSet = new()
                    {
                        m_indexOfBindingToEnable = -1,
                        m_bindings =
                        [
                            new() { m_memberPath = "source", m_bitIndex = -1, m_variableIndex = 0 },
                            new() { m_memberPath = "target", m_bitIndex = -1, m_variableIndex = 1 },
                            new() { m_memberPath = "result", m_bitIndex = -1, m_variableIndex = 0 },
                            new() { m_memberPath = "gain", m_bitIndex = -1, m_variableIndex = 2 }
                        ]
                    }
                }
            };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        Assert.Equal(0, Assert.Single(player.InitialInterpolationWrites).Value);
        Assert.Equal(.125f, Assert.Single(player.Step(1f / 60, [], generateModifiers: false).InterpolationWrites).Value);
        var fade = player.Step(1f / 30, [1]);
        Assert.Equal(["cast1", "cast1", "cast0"], fade.InterpolationWrites.Select(w => w.Modifier));
        Assert.Equal([0, .25f, .4375f], fade.InterpolationWrites.Select(w => w.Value));
        Assert.Equal(.25f, fade.InterpolationWrites[2].Input!.Value.Source);
        words.Set(2, -1f);
        player.Step(1f / 30, []);
        Assert.Equal(.4375f, words.Real(0));
        words.Set(2, 3f);
        player.Step(1f / 30, []);
        Assert.Equal(1, words.Real(0));
    }

    [Fact]
    public void VectorDampingPublishesAllLanesAndDeactivatesInsideGeneration()
    {
        var graph = Machine();
        var raw = new Vector4(2, -4, 6, -8);
        var words = Variables.Of(new hkbBehaviorGraph
        {
            m_data = new()
            {
                m_variableInfos = [new() { m_type = 7 }, new() { m_type = 7 }, new() { m_type = 0 }],
                m_variableInitialValues = new()
                {
                    m_wordVariableValues = [new() { m_value = 2 }, new(), new() { m_value = 1 }],
                    m_quadVariableValues = [Vector4.One, Vector4.UnitY, raw]
                }
            }
        });
        var filter = new hkbDampingModifier
        {
            m_name = "filter", m_enable = true, m_enableVectorDamping = true, m_kP = .5f,
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = 0,
                m_bindings = [
                    new() { m_memberPath = "enable", m_variableIndex = 2, m_bitIndex = -1 },
                    new() { m_memberPath = "rawVector", m_variableIndex = 0, m_bitIndex = -1 },
                    new() { m_memberPath = "dampedVector", m_variableIndex = 1, m_bitIndex = -1 }
                ]
            }
        };
        graph.m_states[0].m_generator = new hkbModifierGenerator
            { m_generator = new hkbClipGenerator { m_name = "idle" }, m_modifier = filter };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var player = new MachinePlayer(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        Assert.Equal(Vector4.Zero, words.Vector(1));
        player.Step(.1f, []);
        Assert.Equal(raw * .5f, words.Vector(1));
        words.Set(2, 0);
        Assert.Empty(player.Step(.1f, [], generateModifiers: false).VectorDampingWrites);
        var disabled = player.Step(.1f, []);
        Assert.Equal(0, disabled.VectorDampingWritesBeforeGenerate);
        Assert.Equal(ModifierPass.Deactivate, Assert.Single(disabled.VectorDampingWrites).Pass);
        words.Set(2, 1);
        words.SetVector(0, -raw);
        var sample = Assert.Single(player.Step(.01f, []).VectorDampingWrites);
        Assert.Equal(-raw, sample.ErrorSum);
        Assert.Equal(-raw * .5f, words.Vector(1));
        Assert.Equal(-raw, words.Vector(0));
    }

    [Fact]
    public void SteeringAdvancesPerCurrentPoseAfterUpdateAndResetsOnGateReentry()
    {
        var graph = Machine();
        var words = Variables.Of(("TurnDelta", 45f), ("TurnDeltaDamped", -1f));
        var steering = new hkbDampingModifier
        {
            m_name = "Steering", m_enable = true, m_enableScalarDamping = true,
            m_kP = .2f, m_kI = .015f, m_kD = -.1f, m_dampedValue = 11,
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings =
                [
                    new() { m_memberPath = "rawValue", m_bitIndex = -1, m_variableIndex = 0 },
                    new() { m_memberPath = "dampedValue", m_bitIndex = -1, m_variableIndex = 1 }
                ]
            }
        };
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_generator = new hkbClipGenerator { m_name = "idle" },
            m_modifier = new hkbEventDrivenModifier
            {
                m_enable = true, m_activeByDefault = true, m_activateEventId = 7, m_deactivateEventId = 8,
                m_modifier = steering
            }
        };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MachinePlayer Player() => new(graph, words, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }), int.Parse);
        var player = Player();
        Assert.Equal(0, Assert.Single(player.InitialDampingWrites).Value);
        Assert.Empty(player.Step(.1f, [], generateModifiers: false).DampingWrites);
        var first = player.Step(1f / 60, [], predictionOffset: .03f);
        Assert.Equal(0, first.DampingWritesBeforeGenerate);
        Assert.Equal(new DampingWrite("Steering", ModifierPass.Generate, "TurnDeltaDamped",
            5.175f, 45, 45, 45), Assert.Single(first.DampingWrites));
        for (int i = 1; i < 10; i++) player.Step(1f / 30, []);
        Assert.Equal(51.434925f, words.Real(1));
        var reopened = player.Step(.05f, [8, 7]);
        Assert.Equal(2, reopened.DampingWritesBeforeGenerate);
        Assert.Equal([51.434925f, 0, 5.175f], reopened.DampingWrites.Select(w => w.Value));
        Assert.Equal(11, steering.m_dampedValue);
        steering.m_enableVectorDamping = true;
        Assert.Throws<NotSupportedException>(() => Player());
    }

    [Fact]
    public void WrappedLadderReadsPreviousSpeedBeforeItsSamplerPublishesTheNextOne()
    {
        var graph = Machine();
        var vars = Variables.Of(("Speed", .75f), ("SpeedSampled", .25f));
        var sampler = new BSSpeedSamplerModifier
        {
            m_enable = true, m_name = "sampler", m_state = 7, m_direction = .5f,
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [
                    new() { m_bitIndex = -1, m_memberPath = "goalSpeed", m_variableIndex = 0 },
                    new() { m_bitIndex = -1, m_memberPath = "speedOut", m_variableIndex = 1 }
                ]
            }
        };
        graph.m_states[0].m_generator = new hkbModifierGenerator
        {
            m_modifier = sampler,
            m_generator = new hkbBlenderGenerator
            {
                m_name = "ladder", m_flags = 16, m_indexOfSyncMasterChild = -1,
                m_variableBindingSet = new()
                {
                    m_indexOfBindingToEnable = -1,
                    m_bindings = [new() { m_bitIndex = -1, m_memberPath = "blendParameter", m_variableIndex = 1 }]
                },
                m_children = [
                    new() { m_weight = 0, m_worldFromModelWeight = 1, m_generator = new hkbClipGenerator { m_name = "walk" } },
                    new() { m_weight = 1, m_worldFromModelWeight = 1, m_generator = new hkbClipGenerator { m_name = "run" } }
                ]
            }
        };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MotionClip Resolve(hkbClipGenerator g) => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        });
        Assert.Throws<NotSupportedException>(() => new MachinePlayer(graph, vars, Resolve, int.Parse));
        var player = new MachinePlayer(graph, vars, Resolve, int.Parse, speeds: new()
        {
            Entries = [new() { Key = 7, Records = [new() { Direction = .5f, Points = [new(1, 2)] }] }]
        });
        Assert.Equal(0, Assert.Single(player.InitialSpeedWrites).Value);
        var first = player.Step(.0625f, []);
        Assert.Equal(["walk", "run"], first.ClipUpdates.Select(u => u.Clip));
        Assert.Equal("walk", Assert.Single(first.Pose.Clocks).Clip);
        Assert.Equal(.375f, vars.Real(1));
        vars.Set(0, .25f);
        var second = player.Step(.0625f, []);
        Assert.Equal([.625f, .375f], player.Collect(0).Select(c => c.PoseWeight));
        Assert.Equal(.125f, Assert.Single(second.SpeedWrites).Value);
        Assert.Equal(0, sampler.m_speedOut);
    }

    [Fact]
    public void RetiringBlenderUpdatesOldLeavesWithoutActivatingNewOnes()
    {
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .25f } });
        var vars = Variables.Of(("steer", 0));
        graph.m_states[0].m_generator = new hkbBlenderGenerator
        {
            m_name = "steering", m_flags = 17, m_indexOfSyncMasterChild = -1,
            m_variableBindingSet = new()
            {
                m_indexOfBindingToEnable = -1,
                m_bindings = [new() { m_bitIndex = -1, m_memberPath = "blendParameter", m_variableIndex = 0 }]
            },
            m_children = [
                new() { m_weight = 0, m_worldFromModelWeight = .5f, m_generator = new hkbClipGenerator { m_name = "left" } },
                new() { m_weight = 1, m_worldFromModelWeight = 1, m_generator = new hkbClipGenerator { m_name = "right" } }
            ]
        };
        graph.m_states[1].m_generator!.m_name = "stop";
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MotionClip Resolve(hkbClipGenerator g)
        {
            var pose = BoneTransform.Identity with { Translation = new(g.m_name == "left" ? 6 : 0, 0, 0) };
            return new(g.m_name, rig, new()
            {
                Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1, Transforms = [pose, pose]
            }, cues: g.m_name == "left" ? [new("7", .2)] : []);
        }
        var player = new MachinePlayer(graph, vars, Resolve, int.Parse);
        var entry = player.Step(.125f, [1], .125f);
        Assert.Equal(3, entry.Pose.Local[0].Translation.X);
        Assert.Equal(["stop", "left"], entry.Entries.Select(e => e.Clip));
        Assert.Equal([.5f, .25f], entry.Entries.Select(e => e.Motion.Weight));
        vars.Set("steer", 1);
        var last = player.Step(.125f, []);
        Assert.Equal(["stop", "left"], last.ClipUpdates.Select(u => u.Clip));
        Assert.Contains(last.After, e => e.EventId == 7);
        Assert.Empty(last.Activated);
        Assert.Equal(["left"], last.Deactivated);
        Assert.Equal("stop", Assert.Single(last.Pose.Clocks).Clip);
        Assert.Equal(0, last.Pose.Local[0].Translation.X);
    }

    [Fact]
    public void MaskedBranchDoesNotFadeAnUnauthoredBoneTowardReference()
    {
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity),
            new Bone("arm", 0, BoneTransform.Identity)] };
        var machine = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .5f } });
        machine.m_states[0].m_generator = new hkbBlenderGenerator
        {
            m_name = "masked", m_indexOfSyncMasterChild = -1,
            m_children = [new() { m_generator = new hkbClipGenerator { m_name = "root only" },
                m_weight = 1, m_worldFromModelWeight = 1, m_boneWeights = new() { m_boneWeights = [1, 0] } },
                new() { m_generator = new hkbClipGenerator { m_name = "inactive" }, m_weight = 0 }]
        };
        machine.m_states[1].m_generator!.m_name = "full";
        var player = new MachinePlayer(machine, Variables.Empty, g =>
        {
            var value = BoneTransform.Identity with { Translation = new(g.m_name == "full" ? 8 : 2, 0, 0) };
            return new(g.m_name, rig, new() { Duration = 1, TrackCount = 2, FrameCount = 2,
                FrameDuration = 1, Transforms = [value, value, value, value] });
        }, int.Parse);
        Assert.Equal(0, player.Snapshot().Local[1].Translation.X);
        var first = player.Step(.25f, [1]);
        Assert.Equal(5, first.Pose.Local[0].Translation.X);
        Assert.Equal(8, first.Pose.Local[1].Translation.X);
        Assert.Equal(first.Pose.Local, player.Snapshot().Local);
    }

    [CorpusFact]
    public void SparseClipSurvivesNestedMachineUntilTheOuterEffectChoosesItsBones()
    {
        var rig = HkxAnimationFile.ReadSkeleton(Corpus.Path_("actors", "dlc02", "riekling", "character assets", "skeleton.hkx"));
        MotionClip Load(string name)
        {
            var path = Corpus.Path_("actors", "dlc02", "riekling", "animations", name+".hkx");
            UncompressedAnimation.Read(path, out _, out _, out var binding);
            return MotionClip.FromSpline(name, rig, binding!, loop: false);
        }
        var lip = Load("lip_dst");
        var body = Load("mt_bleedout_end");
        var child = Machine();
        child.m_name = "mouth";
        child.m_states[0].m_generator!.m_name = lip.Name;
        var parent = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .5f } });
        parent.m_states[0].m_generator = child;
        parent.m_states[1].m_generator!.m_name = body.Name;
        var player = new MachinePlayer(parent, Variables.Empty, g => g.m_name == lip.Name ? lip : body, int.Parse);
        var start = player.Snapshot();
        var frame = player.Step(.125f, [1]).Pose;
        var full = new MotionPlayer(body, nativeClocks: true).Step(.125f).Publish(rig);
        Assert.NotEqual(start.Local[1], full.Local[1]);
        for (int i = 0; i < rig.Count; i++)
            if (i != 75) Assert.Equal(full.Local[i], frame.Local[i]);
        Assert.NotEqual(full.Local[75], frame.Local[75]);
    }

    [Fact]
    public void InterruptedSyncUsesThePreviousEffectAsAClock()
    {
        var player = Interrupted(2, false);
        var step = player.Step(1f / 30, []);
        Assert.Equal([.033596836f, .03333334f], step.EffectSteps);
        Assert.Equal(["2", "1", "0"], step.ClipUpdates.Select(u => u.Clip));
        Assert.Equal([.029644266f, .059288532f, .029644266f], step.ClipUpdates.Select(u => u.Delta));
        Assert.Equal([.10026351f, .06666668f], player.Runtime.ActiveAges);
    }

    [Theory]
    [InlineData(true, .31798673f)]
    [InlineData(false, 1f / 30)]
    public void RecoveringFromAnIndependentSourceNeedsANewMarkerCount(bool marked, float destinationStep)
    {
        var player = Interrupted(0, marked);
        for (int i = 3; i < 15; i++) player.Step(1f / 30, []);
        Assert.Equal([2], player.Runtime.ActiveTargets);
        var step = player.Step(1f / 30, []);
        Assert.Equal("2", step.ClipUpdates[0].Clip);
        Assert.Equal(destinationStep, step.ClipUpdates[0].Delta);
    }

    private static MachinePlayer Interrupted(ushort flags, bool marked)
    {
        Edge EdgeTo(int target, ushort mode) => new() { m_eventId = 1, m_toStateId = target,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .5f, m_flags = mode } };
        var graph = Machine(EdgeTo(1, flags));
        graph.m_states[1].m_transitions = new() { m_transitions = [EdgeTo(2, 2)] };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        for (int i = 0; i < 3; i++) graph.m_states[i].m_generator!.m_name = i.ToString();
        MotionClip Resolve(hkbClipGenerator g)
        {
            bool middle = g.m_name == "1";
            float duration = marked ? middle ? 1.5f : 1.2f : middle ? 2 : 1;
            return new(g.m_name, rig, new()
            {
                Duration = duration, TrackCount = 1, FrameCount = 2, FrameDuration = duration,
                Transforms = [BoneTransform.Identity, BoneTransform.Identity]
            }, rate: !marked ? 1 : middle ? 1.2f : .75f, points: !marked ? [] :
                middle ? [new("A", .1), new("B", .9)] : [new("A", .1), new("C", .2), new("B", .8)]);
        }
        var player = new MachinePlayer(graph, Variables.Empty, Resolve, int.Parse);
        player.Step(1f / 30, [1]);
        if (flags == 0) player.Step(1f / 30, []);
        player.Step(1f / 30, [1]);
        return player;
    }

    [Fact]
    public void ReturningToAFadingClipKeepsOneControlButBothPosePaths()
    {
        var fade = new hkbBlendingTransitionEffect { m_duration = .5f };
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1, m_transition = fade });
        graph.m_states[1].m_transitions = new() { m_transitions = [
            new() { m_eventId = 2, m_toStateId = 0, m_transition = fade }] };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MotionClip Resolve(hkbClipGenerator node)
        {
            bool a = node == graph.m_states[0].m_generator;
            var pose = BoneTransform.Identity with { Translation = new Vector3(a ? 0 : 1, 0, 0) };
            return new(a ? "A" : "B", rig, new()
            {
                Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1, Transforms = [pose, pose]
            }, loop: true);
        }
        var player = new MachinePlayer(graph, Variables.Empty, Resolve, int.Parse);
        player.Step(.125f, []);
        player.Step(.125f, [1]);
        var step = player.Step(.125f, [2], predictionOffset: .125f);
        Assert.Empty(step.Activated);
        Assert.Empty(step.Deactivated);
        Assert.Equal(["A", "B"], step.ClipUpdates.Select(u => u.Clip));
        Assert.Equal([.375, .25], player.ActiveClocks.Select(c => (double)c.Local));
        // A -> B has reached 1/2, then (A -> B) -> A has reached 5/32.
        Assert.Equal(27f / 64, step.Pose.Local[0].Translation.X);
        Assert.Equal([5f / 32, 27f / 64], step.Entries.Select(e => e.Motion.Weight));
        Assert.Empty(player.Step(.25f, []).Deactivated);
        Assert.Equal(["B"], player.Step(.125f, []).Deactivated);
    }

    [Fact]
    public void MissingVariablesAndTimedGatesCannotSilentlyPass()
    {
        var edge = new Edge { m_eventId = 1, m_toStateId = 1,
            m_condition = new hkbExpressionCondition { m_expression = "Missing > 10" } };
        var runtime = new MachineRuntime(Machine(edge), Variables.Empty);
        Assert.Throws<NotSupportedException>(() => runtime.Dispatch(1));
        var timed = new Edge { m_eventId = 1, m_toStateId = 1, m_flags = 1,
            m_triggerInterval = new() { m_enterEventId = -1, m_exitEventId = -1, m_enterTime = .2f } };
        Assert.Throws<NotSupportedException>(() => new MachineRuntime(Machine(timed), Variables.Empty));
    }

    [Theory]
    [InlineData(Reentry.Reset, .1f)]
    [InlineData(Reentry.Blend, .099999994f)]
    public void SharedTriggerReentryCopiesTheSyncRecordButUsesOneControl(Reentry mode, float delta)
    {
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect
            {
                m_duration = .5f, m_selfTransitionMode = (sbyte)mode, m_flags = 2,
                m_toGeneratorStartTimeFraction = .35f, m_eventMode = (sbyte)TransitionEvents.IgnoreTo
            } });
        graph.m_states[1].m_generator = graph.m_states[0].m_generator;
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        var clip = new MotionClip("shared", rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }, loop: false, points: [new("A", .15), new("B", .75)], cues: [new("restart", .22)]);
        var player = new MachinePlayer(graph, Variables.Empty, _ => clip, _ => 1);
        player.Step(.1f, []);
        player.Step(.1f, []);
        var restart = player.Step(.1f, []);
        Assert.Equal(0, Assert.Single(restart.Pose.Clocks).Local);
        Assert.Equal([0f], player.Runtime.ActiveAges);
        Assert.Equal(mode == Reentry.Reset, restart.Activated.Length == 1);
        Assert.Equal(mode == Reentry.Blend, restart.DestinationEchoes.Length == 1);
        var step = player.Step(.1f, [], .1f);
        Assert.Equal(delta, Assert.Single(step.EffectSteps));
        Assert.Equal(delta, Assert.Single(step.ClipUpdates).Delta);
        Assert.Equal(1, Assert.Single(step.Entries).Motion.Weight);
        Assert.Empty(player.Runtime.ActiveTargets);
    }

    [Theory]
    [InlineData(TransitionEvents.Both, 2)]
    [InlineData(TransitionEvents.IgnoreFrom, 2)]
    [InlineData(TransitionEvents.IgnoreTo, 1)]
    public void ChildTriggersRespectTheEffectAndDispatchAfterTheClockStep(TransitionEvents mode, int expected)
    {
        var graph = Machine(new Edge { m_eventId = 1, m_toStateId = 1,
            m_transition = new hkbBlendingTransitionEffect { m_duration = .5f } });
        graph.m_states[1].m_transitions = new() { m_transitions = [new() { m_eventId = 3, m_toStateId = 2 }] };
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        for (int i = 0; i < 3; i++) graph.m_states[i].m_generator!.m_name = i.ToString();
        MotionClip Resolve(hkbClipGenerator g) => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1,
            Transforms = [BoneTransform.Identity, BoneTransform.Identity]
        }, cues: [new(g.m_name, 0)]);
        var player = new MachinePlayer(graph, Variables.Empty, Resolve, s => int.Parse(s) + 2, mode);
        var result = player.Step(.125f, [1], .125f);
        Assert.Equal([20, 1], result.Before.Select(e => e.EventId));
        int[] delivered = mode switch
        {
            TransitionEvents.Both => [30, 21, 3, 2, 90],
            TransitionEvents.IgnoreFrom => [30, 21, 3, 90],
            _ => [30, 21, 2, 90]
        };
        Assert.Equal(delivered,
            result.After.Select(e => e.EventId));
        Assert.Equal(["1", "0"], result.Entries.Select(e => e.Clip));
        Assert.Equal(expected, player.Runtime.Current.m_stateId);
        Assert.Equal(mode == TransitionEvents.Both ? 2 : 1, result.Pose.Crossings.Count(c => !c.Suppressed));
        if (expected == 2)
        {
            Assert.Equal([31, 22], result.Queued);
            Assert.Equal(0, Assert.Single(result.Pose.Clocks).Local);
            Assert.Equal([31, 22], player.Step(.125f, []).Before.Select(e => e.EventId));
        }
    }
}
