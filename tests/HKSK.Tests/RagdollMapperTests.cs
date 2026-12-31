using System.Numerics;
using HKFBX.Model;
using HKSK.Simulation;
using HKX2;
using Xunit;

namespace HKSK.Tests;

public sealed class RagdollMapperTests
{
    [Fact]
    public void RepeatedTargetsUseFileOrderAndLockedOffsetsFollowTheMappedParent()
    {
        static Matrix4x4 Qs(float x) => new(x, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0);
        var data = new hkaSkeletonMapperData
        {
            m_skeletonA = new() { m_parentIndices = [-1, 0] },
            m_skeletonB = new()
            {
                m_parentIndices = [-1, 0, 1],
                m_bones = [new(), new() { m_lockTranslation = true }, new() { m_lockTranslation = true }],
                m_referencePose = [Qs(0), Qs(3), Qs(4)]
            },
            m_simpleMappings =
            [
                new() { m_boneA = 0, m_boneB = 0, m_aFromBTransform = Qs(123) },
                new() { m_boneA = 1, m_boneB = 0, m_aFromBTransform = Qs(2) },
                new() { m_boneA = 0, m_boneB = 1, m_aFromBTransform = Qs(55) }
            ],
            m_unmappedBones = [2], m_keepUnmappedLocal = true
        };
        var result = new RagdollMapper(data).Map([
            new(new(1, 0, 0), new(0, 0, 1, 0), new(3, 3, 3)),
            new(new(2, 0, 0), Quaternion.Identity, Vector3.One)
        ]);
        Assert.Equal([-3f, -6f, -10f], result.Select(t => t.Translation.X));
        Assert.All(result, t => Assert.Equal(new Vector3(3), t.Scale));
    }

    [Fact]
    public void ChainAimsInteriorLinksWithoutOverwritingTheMappedEndOrSideBranch()
    {
        static Matrix4x4 Qs(float x) => new(x, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0);
        var data = new hkaSkeletonMapperData
        {
            m_skeletonA = new() { m_parentIndices = [-1, 0] },
            m_skeletonB = new()
            {
                m_parentIndices = [-1, 0, 0, 2],
                m_bones = [new(), new(), new(), new()],
                m_referencePose = [Qs(0), Qs(7), Qs(2), Qs(3)]
            },
            m_simpleMappings = [new() { m_boneA = 1, m_boneB = 3, m_aFromBTransform = Qs(4) }],
            m_chainMappings = [new() { m_startBoneA = 0, m_endBoneA = 1, m_startBoneB = 0, m_endBoneB = 3,
                m_startAFromBTransform = Qs(0), m_endAFromBTransform = Qs(0) }]
        };
        var result = new RagdollMapper(data).Map([BoneTransform.Identity,
            BoneTransform.Identity with { Translation = new(0, 9, 0) }]);
        Assert.Equal(new Vector3(7, 0, 0), result[1].Translation);
        Assert.True(Vector3.Distance(new(0, 2, 0), result[2].Translation) < 1e-6f);
        Assert.Equal(new Vector3(4, 9, 0), result[3].Translation);
        data.m_chainMappings[0].m_startBoneB = 1;
        Assert.Throws<NotSupportedException>(() => new RagdollMapper(data));
    }
}
