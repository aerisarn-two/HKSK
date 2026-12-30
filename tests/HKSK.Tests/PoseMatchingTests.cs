using System.Numerics;
using HKFBX.Model;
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
        var play = player.StepMatching(.0625f, A, default, [13]);
        Assert.All(play.Updates, u => Assert.Equal(0, u.Seconds));
        player.StepMatching(.0625f, A, default, []);
        var frozen = player.StepMatching(.0625f, B, default, [11]);
        Assert.Equal(new BlenderDelta(1, 0), Assert.Single(frozen.Seeks));
        Assert.Equal([.125f, .125f], frozen.Elapsed);
        Assert.Equal([.125, 0], frozen.Pose.Clocks.Select(c => c.Local));
    }
}
