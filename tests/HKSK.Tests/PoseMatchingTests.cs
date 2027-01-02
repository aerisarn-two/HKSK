using System.Numerics;
using HKFBX.Hkx;
using HKFBX.Model;
using HKSK.Engine;
using HKSK.Havok;
using HKSK.Simulation;
using HKX2;
using Xunit;

namespace HKSK.Tests;

public sealed class PoseMatchingTests
{
    private static readonly MatchPoints A = new(new(-2.375f, -8.125f, 6.125f),
        new(8, 6.625f, 1.5f), new(-1.625f, -.125f, 2.5f));
    private static readonly MatchPoints B = new(new(-8.875f, 1.875f, 7.75f),
        new(-4.5f, -7.25f, -7.625f), new(-2.5f, -.375f, -9));

    private static hkbPoseMatchingGenerator Node() => new()
    {
        m_worldFromModelRotation = Quaternion.Identity, m_minSwitchTimeNoError = .125f,
        m_blendSpeed = 1, m_startPlayingEventId = 13, m_startMatchingEventId = 11,
        m_indexOfSyncMasterChild = -1, m_otherBoneIndex = 2, m_anotherBoneIndex = 1,
        m_children = new[] { "left", "right" }.Select(name => new hkbBlenderGeneratorChild
            { m_generator = new hkbClipGenerator { m_name = name }, m_worldFromModelWeight = 1 }).ToList()
    };

    [Fact]
    public void StrictDelayDependsOnTheUnclampedErrorAndTheFirstBetterFrameDoesNotCount()
    {
        var m = new PoseMatcher(Node(), Vector3.UnitZ, [A, B], A);
        Assert.Equal(-1, m.Best);
        for (int i = 0; i < 3; i++) m.Update(.0625f, B, default);
        Assert.Equal(-1.1920929e-7f, m.Error);
        Assert.Equal(.125f, m.TimeSinceBetter);
        Assert.Equal(0, m.Current);
        m.Update(.0625f, B, default);
        Assert.Equal(1, m.Current);
        Assert.Equal([.9375f, .0625f], m.Weights.ToArray());
    }

    [CorpusFact]
    public void WolfMatchersApplyTheCharacterMaskOnlyToLiveOverlayPoses()
    {
        var path = Corpus.Path_("actors", "canine", "character assets wolf", "skeleton.hkx");
        var rig = HkxAnimationFile.ReadSkeleton(path);
        var mapper = new RagdollMapper(HavokFile.Load(path).All<hkaSkeletonMapper>()
            .Single(m => m.m_mapping.m_skeletonA!.m_bones.Count == rig.Count).m_mapping);
        var file = HavokFile.Load(Corpus.Path_("actors", "canine", "behaviors wolf", "wolfbehavior.hkx"));
        var properties = Properties.Of(HavokFile.Load(Corpus.Path_("actors", "canine", "characters wolf", "wolf.hkx"))
            .First<hkbCharacterData>());
        var words = Variables.Of(file.First<hkbBehaviorGraph>());
        var rest = rig.Bones.Select(b => b.ReferencePose).ToArray();
        var bodies = new RagdollInput(mapper, Vector3.UnitZ, new(
            mapper.Map(rest).Select((t, i) => (t, i)).ToDictionary(x => x.i, x => x.t.Translation),
            new Dictionary<int, Vector3> { [0] = Vector3.Zero }));
        var matchers = file.All<hkbPoseMatchingGenerator>().ToArray();
        Assert.Equal(2, matchers.Length);
        foreach (var matcher in matchers)
        {
            var alternatives = matcher.m_children.Select(c => Assert.IsType<hkbBlenderGenerator>(c.m_generator)).ToArray();
            var face = Assert.IsType<hkbClipGenerator>(alternatives[0].m_children[1].m_generator);
            Assert.Same(face, alternatives[1].m_children[1].m_generator);
            // Dense controls on the stock rig make every masked bone observable.
            MotionClip Resolve(hkbClipGenerator clip)
            {
                var pose = rest.Select(t => t with { Translation = ReferenceEquals(face, clip) ?
                    new Vector3(2, 0, 0) : Vector3.Zero }).ToArray();
                return new(clip.m_name, rig, new()
                {
                    Duration = 1, TrackCount = rig.Count, FrameCount = 2, FrameDuration = 1,
                    Transforms = [.. pose, .. pose]
                }, loop: false, start: clip.m_startTime);
            }
            var player = BlenderPlayer.FromGenerator(matcher, words, Resolve, bodies, properties);
            var prepared = mapper.Candidate((Resolve((hkbClipGenerator)alternatives[0].m_children[0].m_generator!), 1),
                (Resolve(face), 1));
            var points = MatchPoints.Read(matcher, prepared.Select(t => t.Translation).ToArray());
            var expected = new PoseMatcher(matcher, Vector3.UnitZ, [points, points], points);
            Assert.Equal(expected.Keys.ToArray(), player.Matcher!.Keys.ToArray());
            var pose = player.Current.Pose.Local;
            Assert.Equal(50, pose.Length);
            for (int i = 0; i < pose.Length; i++)
                Assert.Equal(i is >= 31 and <= 33 or >= 38 ? Vector3.UnitX : Vector3.Zero, pose[i].Translation);
            Assert.Null(alternatives[0].m_children[1].m_boneWeights);
        }
    }

    [CorpusFact]
    public void WolfFaceUsesSparseDeltasAndResumesAtTheCroppedHeadAfterCompletion()
    {
        var path = Corpus.Path_("actors", "canine", "character assets wolf", "skeleton.hkx");
        var rig = HkxAnimationFile.ReadSkeleton(path);
        var mapper = new RagdollMapper(HavokFile.Load(path).All<hkaSkeletonMapper>()
            .Single(m => m.m_mapping.m_skeletonA!.m_bones.Count == rig.Count).m_mapping);
        var file = HavokFile.Load(Corpus.Path_("actors", "canine", "behaviors wolf", "wolfbehavior.hkx"));
        var properties = Properties.Of(HavokFile.Load(Corpus.Path_("actors", "canine", "characters wolf", "wolf.hkx"))
            .First<hkbCharacterData>());
        var words = Variables.Of(file.First<hkbBehaviorGraph>());
        MotionClip Resolve(hkbClipGenerator clip)
        {
            var name = clip.m_animationName.Split('\\').Last().ToLowerInvariant();
            var dense = UncompressedAnimation.Read(Corpus.Path_("actors", "canine", "animations", name),
                out _, out _, out var binding);
            Assert.Null(dense);
            return MotionClip.FromSpline(clip.m_name, rig, binding!, false, clip.m_startTime)
                .WithCrop(clip.m_cropStartAmountLocalTime, clip.m_cropEndAmountLocalTime);
        }
        var face = Resolve(file.All<hkbClipGenerator>().Single(c => c.m_name == "Wolf face offset"));
        Assert.True(face.Additive);
        Assert.Equal(0, face.Start);
        Assert.Equal(.1666667f, face.CropStart);
        var overlay = face.Generate(face.CropStart, BoneTransform.Identity, BoneTransform.Identity);
        Assert.Equal([31, 32, 33, .. Enumerable.Range(38, 12)], Enumerable.Range(0, rig.Count).Where(overlay.Has));
        Assert.Throws<NotSupportedException>(() => new MotionPlayer(face));
        Assert.Throws<NotSupportedException>(() => mapper.Candidate(face));
        var clip = Resolve(file.All<hkbClipGenerator>().Single(c => c.m_name == "GetUpLeft"));
        var edited = clip.WithPlayback(.1713f, .75, []);
        Assert.Same(clip.Spline, edited.Spline);
        var raw = edited.Generate(edited.Start, BoneTransform.Identity, BoneTransform.Identity);
        var frame = new MotionPlayer(edited, nativeClocks: true).Snapshot();
        Assert.Equal(raw.Local, frame.Local);
        Assert.Contains(frame.Local, t => Math.Abs(t.Rotation.LengthSquared()-1) > .00001f);
        Assert.All(frame.Publish(rig).Local, t => Assert.InRange(t.Rotation.LengthSquared(), .999999f, 1.000001f));
        var bodies = new RagdollInput(mapper, Vector3.UnitZ, new(
            new Dictionary<int, Vector3> { [0] = new(.2f, -19, 11), [11] = new(28, -37, 11), [10] = new(29, -30, 3) },
            new Dictionary<int, Vector3> { [0] = new(.25f, 0, 0) }));
        foreach (var matcher in file.All<hkbPoseMatchingGenerator>())
        {
            var player = BlenderPlayer.FromGenerator(matcher, words, Resolve, bodies, properties);
            double FaceTime() => player.Current.Pose.Clocks.Single(c => c.Clip == face.Name).Local;
            Assert.Equal(face.CropStart, FaceTime());
            player.StepEvents(1f/30, [66], int.Parse);
            for (int i = 0; i < 10; i++) player.StepEvents(1f/30, [], int.Parse);
            Assert.Equal(face.Duration, FaceTime());
            player.StepEvents(1f/30, [64], int.Parse);
            Assert.Equal(face.CropStart, FaceTime());
            player.StepEvents(1f/30, [66], int.Parse);
            player.StepEvents(1f/30, [], int.Parse);
            Assert.Equal(.20000003278255463, FaceTime());
        }
    }

    private static RagdollMapper IdentityMapper()
    {
        var identity = new Matrix4x4(0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0);
        return new RagdollMapper(new()
        {
            m_skeletonA = new() { m_parentIndices = [-1, -1, -1] },
            m_skeletonB = new() { m_parentIndices = [-1, -1, -1], m_bones = [new(), new(), new()],
                m_referencePose = [identity, identity, identity] },
            m_simpleMappings = Enumerable.Range(0, 3).Select(i => new hkaSkeletonMapperDataSimpleMapping
                { m_boneA = (short)i, m_boneB = (short)i, m_aFromBTransform = identity }).ToArray()
        });
    }

    [Fact]
    public void RecoveryFillsTheFinalMaskAfterComposingPartialCandidates()
    {
        var rest = BoneTransform.Identity with { Translation = new(0, 10, 0) };
        var rig = new Skeleton { Name = "partial", Bones = Enumerable.Range(0, 3)
            .Select(i => new Bone(i.ToString(), -1, rest)).ToArray() };
        MotionClip Clip(short[] map, float y, bool additive = false) => new("candidate", rig, new()
        {
            Duration = 1, FrameCount = 2, FrameDuration = 1, TrackCount = map.Length, TrackToBone = map,
            Transforms = Enumerable.Repeat(rest with { Translation = new(0, y, 0) }, map.Length * 2).ToArray()
        }, additive: additive);
        var mapper = IdentityMapper();
        var body = Clip([1], 6);
        var dense = Clip([0, 1, 2], 4, true);
        var sparse = Clip([1, 2], 4, true);
        Assert.Equal([10f, 6f, 10f], mapper.Candidate(body).Select(b => b.Translation.Y));
        Assert.Equal([10f, 8f, 10f], mapper.Candidate((body, 1), (dense, .5f)).Select(b => b.Translation.Y));
        Assert.Equal([10f, 8f, 12f], mapper.Candidate((body, 1), (sparse, .5f)).Select(b => b.Translation.Y));
    }

    [Fact]
    public void GetUpUsesAccumulatedUpdateTimeAndOnlyAlignsTheWorldTrackOnFirstGeneration()
    {
        var rig = new Skeleton { Name = "test", Bones = Enumerable.Range(0, 3)
            .Select(i => new Bone(i.ToString(), -1, BoneTransform.Identity)).ToArray() };
        var offset = new Vector3(3, -4, 7);
        var bodies = new RagdollInput(IdentityMapper(), Vector3.UnitZ, new(
            new Dictionary<int, Vector3> { [0] = offset, [1] = offset + Vector3.UnitZ, [2] = offset - Vector3.UnitX },
            new Dictionary<int, Vector3>()));
        var graph = new hkbStateMachine
        {
            m_syncVariableIndex = -1, m_maxSimultaneousTransitions = 1,
            m_eventToSendWhenStateOrTransitionChanges = new() { m_id = -1 },
            m_returnToPreviousStateEventId = -1, m_randomTransitionEventId = -1,
            m_transitionToNextHigherStateEventId = -1, m_transitionToNextLowerStateEventId = -1,
            m_states = [new() { m_enable = true, m_generator = new hkbModifierGenerator
            {
                m_generator = new hkbClipGenerator { m_name = "rest" },
                m_modifier = new hkbGetUpModifier { m_enable = true, m_groundNormal = Vector4.UnitZ,
                    m_duration = 1, m_alignWithGroundDuration = .25f, m_otherBoneIndex = 1, m_anotherBoneIndex = 2 }
            } }]
        };
        var pose = new[] { Vector3.Zero, Vector3.UnitZ, -Vector3.UnitX }
            .Select(t => BoneTransform.Identity with { Translation = t }).ToArray();
        var player = new MachinePlayer(graph, Variables.Empty, g => new(g.m_name, rig, new()
        {
            Duration = 1, TrackCount = 3, FrameCount = 2, FrameDuration = 1, Transforms = [.. pose, .. pose]
        }), int.Parse, ragdoll: bodies);
        Assert.Empty(player.Step(.0625f, [], generateModifiers: false).GetUps);
        var step = player.Step(.0625f, []);
        var call = Assert.Single(step.GetUps);
        Assert.Equal(.125f, call.Pending);
        Assert.Equal(offset, call.InitialAlignment!.Value.Translation);
        Assert.Equal(call.World, player.Snapshot().WorldFromIdentity);
        Assert.Equal(BoneTransform.Identity, step.Pose.Extracted);
        Assert.Equal(pose, step.Pose.Local);
        var next = player.Step(.0625f, []);
        Assert.Null(Assert.Single(next.GetUps).InitialAlignment);
        Assert.Equal(BoneTransform.Identity, next.Pose.WorldFromIdentity);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(.375f)]
    public void CueFromPlayingClipRequestsASeekOnTheFollowingSyncPass(float start)
    {
        var rig = new Skeleton { Name = "test", Bones = Enumerable.Range(0, 3)
            .Select(i => new Bone(i.ToString(), -1, BoneTransform.Identity)).ToArray() };
        var bodies = new RagdollInput(IdentityMapper(), Vector3.UnitZ, new(
            new Dictionary<int, Vector3> { [0] = B.Root, [1] = B.Another, [2] = B.Other },
            new Dictionary<int, Vector3> { [0] = Vector3.Zero }));
        MotionClip Resolve(hkbClipGenerator clip)
        {
            var p = clip.m_name == "left" ? A : B;
            var pose = new[] { p.Other, p.Root, p.Another }.Select(t => BoneTransform.Identity with { Translation = t });
            return new(clip.m_name, rig, new()
            {
                Duration = 1, TrackCount = 3, FrameCount = 2, FrameDuration = 1,
                TrackToBone = [2, 0, 1], Transforms = [.. pose, .. pose]
            }, loop: false, start: start, cues: [new("Ragdoll", start + .025f)]);
        }
        var node = Node();
        Assert.Throws<NotSupportedException>(() => BlenderPlayer.FromGenerator(node, Variables.Of(), Resolve));
        var player = BlenderPlayer.FromGenerator(node, Variables.Of(), Resolve, bodies);
        Assert.Equal("right", player.Matches.Single().Clip);
        player.StepEvents(.0625f, [13], _ => 11);
        var cue = player.StepEvents(.0625f, [], _ => 11);
        Assert.True(cue.Nodes[^1].Match!.ResetPending);
        Assert.Empty(cue.Seeks);
        var reset = player.StepEvents(.0625f, [], _ => 11);
        Assert.Equal(new BlenderDelta(1, 0), Assert.Single(reset.Seeks));
        Assert.Equal(.125f, Assert.Single(reset.Elapsed));
        Assert.Equal(start, Assert.Single(reset.Pose.Clocks).Local);
        Assert.True(cue.Nodes[^1].Match!.ResetPending);
        Assert.False(reset.Nodes[^1].Match!.ResetPending);
    }

    [Fact]
    public void MatcherScoresOneBlendedPoseAndSeeksItsLeavesInReverseOrder()
    {
        var rig = new Skeleton { Name = "test", Bones = Enumerable.Range(0, 3)
            .Select(i => new Bone(i.ToString(), -1, BoneTransform.Identity)).ToArray() };
        MotionClip Resolve(hkbClipGenerator clip)
        {
            var p = clip.m_name == "overlay" ? B : A;
            var pose = new[] { p.Root, p.Another, p.Other }.Select(t => BoneTransform.Identity with { Translation = t });
            return new(clip.m_name, rig, new()
            {
                Duration = 1, TrackCount = 3, FrameCount = 2, FrameDuration = 1, Transforms = [.. pose, .. pose]
            }, loop: false, start: clip.m_startTime);
        }
        var node = Node();
        node.m_children[1].m_generator = new hkbBlenderGenerator
        {
            m_name = "mixture", m_indexOfSyncMasterChild = -1,
            m_children = [
                new() { m_generator = new hkbClipGenerator { m_name = "base" }, m_weight = .25f, m_worldFromModelWeight = 1 },
                new() { m_generator = new hkbClipGenerator { m_name = "overlay", m_startTime = .375f }, m_weight = .75f }
            ]
        };
        static Vector3 Mix(Vector3 a, Vector3 b) => .25f * a + .75f * b;
        var bodies = new RagdollInput(IdentityMapper(), Vector3.UnitZ, new(
            new Dictionary<int, Vector3> { [0] = Mix(A.Root, B.Root), [1] = Mix(A.Another, B.Another),
                [2] = Mix(A.Other, B.Other) }, new Dictionary<int, Vector3> { [0] = Vector3.Zero }));
        var player = BlenderPlayer.FromGenerator(node, Variables.Of(), Resolve, bodies);
        Assert.Equal("mixture", Assert.Single(player.Matches).Clip);
        Assert.Equal(Mix(A.Root, B.Root), player.Current.Pose.Local[0].Translation);
        player.StepEvents(.0625f, [13], int.Parse);
        player.StepEvents(.0625f, [], int.Parse);
        var reset = player.StepEvents(.0625f, [11], int.Parse);
        Assert.Equal([2, 1], reset.Seeks.Select(s => s.Child));
        Assert.Equal([0, .375], reset.Pose.Clocks.Select(s => s.Local));
        Assert.Equal([.125f, .125f], reset.Elapsed);
        Assert.Equal([.25f, 0f], player.Collect(_ => null, 0).Select(c => c.Motion.Weight));

        // Only the overlay reaches its endpoint. The matching seek sets
        // local time back but cannot make that completed control play again.
        player.StepEvents(.125f, [13], int.Parse);
        player.StepEvents(.625f, [], int.Parse);
        player.StepEvents(.125f, [11], int.Parse);
        player.StepEvents(.125f, [13], int.Parse);
        var resumed = player.StepEvents(.125f, [], int.Parse);
        Assert.Equal([.125, .375], resumed.Pose.Clocks.Select(s => s.Local));
        Assert.Equal([1f, 1f], resumed.Elapsed);
    }

    [Fact]
    public void RepeatedCandidateKeepsOneControlAndEachSlotsMask()
    {
        var node = Node();
        node.m_children[1].m_generator = node.m_children[0].m_generator;
        node.m_children[0].m_boneWeights = new() { m_boneWeights = [1, 0] };
        node.m_children[1].m_boneWeights = new() { m_boneWeights = [0, 1] };
        var rig = new Skeleton { Name = "test", Bones = [
            new Bone("root", -1, BoneTransform.Identity), new Bone("tip", 0, BoneTransform.Identity)] };
        var t = BoneTransform.Identity with { Translation = Vector3.UnitX };
        int loads = 0;
        MotionClip Resolve(hkbClipGenerator clip)
        {
            loads++;
            return new(clip.m_name, rig, new()
            {
                Duration = 1, TrackCount = 2, FrameCount = 2, FrameDuration = 1, Transforms = [t, t, t, t]
            }, loop: false);
        }
        // Supply distinct query keys to exercise both incoming slots.
        var player = BlenderPlayer.FromPoseMatching(node, Resolve, Vector3.UnitZ, [A, B], A);
        Assert.Equal(1, loads);
        Assert.Equal([true, false], player.Current.Pose.Valid);
        player.StepMatching(.25f, B, default, []);
        var crossed = player.StepMatching(.25f, B, default, []);
        Assert.Equal([.75f, .25f], player.Matcher!.Weights.ToArray());
        Assert.Equal(1f, Assert.Single(crossed.Weights));
        Assert.All(crossed.Pose.Local, local => Assert.Equal(Vector3.UnitX, local.Translation));
        Assert.Single(crossed.Updates);
        Assert.Single(player.Collect(_ => null, 0));
        var settled = player.StepMatching(.75f, B, default, []);
        Assert.Equal([false, true], settled.Pose.Valid);
        Assert.Empty(settled.Activated);
        Assert.Empty(settled.Deactivated);
    }

    [Fact]
    public void MatchingFreezesTheNextUpdateAndSeeksOnlyTheCurrentClipWithoutRewindingElapsed()
    {
        var node = Node();
        node.m_minSpeedToSwitch = .2f;
        var rig = new Skeleton { Name = "test", Bones = [new Bone("root", -1, BoneTransform.Identity)] };
        MotionClip Resolve(hkbClipGenerator g)
        {
            var t = BoneTransform.Identity with { Translation = g.m_name == "left" ? default : Vector3.UnitX };
            return new(g.m_name, rig, new()
            {
                Duration = 1, TrackCount = 1, FrameCount = 2, FrameDuration = 1, Transforms = [t, t]
            }, loop: false);
        }
        var player = BlenderPlayer.FromPoseMatching(node, Resolve, Vector3.UnitZ, [A, B], A);
        for (int i = 0; i < 5; i++) player.StepMatching(.0625f, B, default, []);
        Assert.Equal(0, player.Matcher!.Current);
        var switched = player.StepMatching(.0625f, B, new(0, .2f, 0), []);
        Assert.Equal(1, player.Matcher.Current);
        Assert.Equal(.0625f, switched.Pose.Local[0].Translation.X);
        Assert.Equal([.9375f, .0625f], switched.Weights);
        Assert.All(player.Collect(_ => null, .025f), entry =>
        {
            Assert.Equal(1, entry.PoseWeight);
            Assert.Equal(1, entry.Motion.Weight);
            Assert.Equal(.025f, entry.Motion.LocalTime);
        });
        var play = player.StepMatching(.0625f, A, default, [13]);
        Assert.All(play.Updates, u => Assert.Equal(0, u.Seconds));
        player.StepMatching(.0625f, A, default, []);
        var frozen = player.StepMatching(.0625f, B, default, [11]);
        Assert.Equal(new BlenderDelta(1, 0), Assert.Single(frozen.Seeks));
        Assert.Equal([.125f, .125f], frozen.Elapsed);
        Assert.Equal([.125, 0], frozen.Pose.Clocks.Select(c => c.Local));
    }
}
