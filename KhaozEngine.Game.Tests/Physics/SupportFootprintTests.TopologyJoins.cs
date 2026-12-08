using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Locomotion.Contacts;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    [Fact]
    public void SameLeafSharedEdgeJoinsByTopology()
    {
        using var counters = new WorldFormCounters();
        using var scene = new WorldFormScene(CostRows().Single(row => row.Name == "stairs box"));
        SupportQueryDiagnostics.Reset();
        Footprint cold = Raw(scene, armed: false);
        SupportQueryCounts coldCounts = SupportQueryDiagnostics.Snapshot();
        SupportQueryDiagnostics.Reset();
        Footprint warm = Raw(scene, armed: false);
        SupportQueryCounts warmCounts = SupportQueryDiagnostics.Snapshot();
        SupportQueryDiagnostics.Reset();
        Footprint reference;
        using (SupportReferenceEvaluation.Begin()) reference = Raw(scene, armed: false);
        SupportQueryCounts referenceCounts = SupportQueryDiagnostics.Snapshot();

        Assert.Equal(cold.Text, warm.Text);
        Assert.Equal(reference.Text, warm.Text);
        Assert.Equal(referenceCounts.JoinsProved, warmCounts.JoinsProved);
        Assert.Equal(referenceCounts.JoinPairs, warmCounts.JoinPairs);
        Assert.Equal(referenceCounts.JoinsPruned, warmCounts.JoinsPruned);
        Assert.Equal(0, referenceCounts.TopologyJoins);
        Assert.Equal(coldCounts, warmCounts);

        int sameLeafSharedEdges = 0;
        for (int first = 0; first < warm.Result.Members; first++)
            for (int second = first + 1; second < warm.Result.Members; second++)
            {
                var a = warm.Members[first];
                var b = warm.Members[second];
                if (a.Static != b.Static || a.ElementId / SupportPolygons.FaceStride != b.ElementId / SupportPolygons.FaceStride)
                    continue;
                OracleFace faceA = scene.Installed.Faces.Single(face => face.Static == a.Static && face.ElementId == a.ElementId);
                OracleFace faceB = scene.Installed.Faces.Single(face => face.Static == b.Static && face.ElementId == b.ElementId);
                if (faceA.ExactVertices!.Intersect(faceB.ExactVertices!).Count() != 2) continue;
                bool expected = SupportFootprintOracle.Joined(faceA, faceB, FootSupport.DescribeFootprint(scene.Query).ContactBand);
                Assert.Equal(expected, warm.Joined(first, second));
                if (expected) sameLeafSharedEdges++;
            }
        Assert.True(sameLeafSharedEdges > 0);

        scene.Checked("stairs box warm", out _);
        scene.CheckedFootprint("stairs box raw members");
        scene.CheckedSubstep("stairs box substep");
        foreach (SupportCostRow row in CostRows())
        {
            using var other = new WorldFormScene(row);
            other.CheckedFootprint($"{row.Name} cold raw members");
            other.CheckedFootprint($"{row.Name} warm raw members");
            other.Checked($"{row.Name} warm", out _);
        }
    }

    [Fact]
    public void DifferentStaticsStillJoinGeometrically()
    {
        using var counters = new WorldFormCounters();
        using var scene = new SupportFootprintScene();
        // Two box statics whose top faces meet along the edge x = 0 and whose facing sides coincide.
        StaticHandle left = scene.Install(new BoxShape(new(0.5f, 0.5f, 0.5f)), Pose.At(new(-0.5f, -0.5f, 0)));
        StaticHandle right = scene.Install(new BoxShape(new(0.5f, 0.5f, 0.5f)), Pose.At(new(0.5f, -0.5f, 0)));
        IPhysicsSupportFootprint footprint = Capability(scene.Physics);
        SupportFootprintRequest request = Request();
        using IPhysicsQueryLease lease = scene.AcquireQueryReadLease();
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[1024];

        SupportQueryDiagnostics.Reset();
        footprint.QuerySupportFootprint(lease, request, members, joins);
        SupportQueryCounts cold = SupportQueryDiagnostics.Snapshot();
        SupportQueryDiagnostics.Reset();
        SupportFootprintResult result = footprint.QuerySupportFootprint(lease, request, members, joins);
        SupportQueryCounts warm = SupportQueryDiagnostics.Snapshot();
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        int stride = result.JoinWordsPerRow, sameStatic = 0, crossStatic = 0;
        bool topsJoined = false;
        for (int first = 0; first < result.Members; first++)
            for (int second = first + 1; second < result.Members; second++)
            {
                if ((joins[first * stride + second / 64] & (1UL << (second % 64))) == 0) continue;
                if (members[first].Static == members[second].Static) sameStatic++;
                else
                {
                    crossStatic++;
                    topsJoined |= members[first].Static == left && members[second].Static == right &&
                        IsTop(scene, members[first]) && IsTop(scene, members[second]);
                }
            }
        Assert.True(topsJoined, "The two top faces meeting along x = 0 are not joined.");
        Assert.True(crossStatic > 0 && sameStatic > 0, $"{sameStatic} same-static and {crossStatic} cross-static joins.");
        Assert.Equal(0, warm.TopologyJoins);
        Assert.Equal(sameStatic + crossStatic, warm.JoinsProved);
        Assert.Equal(cold with { WorldFormBuilds = 0 }, warm);

        SupportQueryDiagnostics.Reset();
        using (SupportReferenceEvaluation.Begin()) footprint.QuerySupportFootprint(lease, request, members, joins);
        SupportQueryCounts reference = SupportQueryDiagnostics.Snapshot();
        Assert.Equal(0, reference.TopologyJoins);
        Assert.Equal(sameStatic + crossStatic, reference.JoinsProved);
        SupportFootprintEquivalence.AssertMatchesReference(footprint, lease, request, "two touching boxes");
    }

    [Fact]
    public void DifferentLeavesOfOneCompoundStillJoinGeometrically()
    {
        using var counters = new WorldFormCounters();
        using var scene = new SupportFootprintScene();
        // One compound whose two box children have top faces meeting along the edge x = 0 and coincident facing
        // sides. The children are separate leaves of one world form, so no captured edge links them.
        StaticHandle owner = scene.Install(new CompoundShape([
            new(new BoxShape(new(0.5f, 0.5f, 0.5f)), Pose.At(new(-0.5f, -0.5f, 0))),
            new(new BoxShape(new(0.5f, 0.5f, 0.5f)), Pose.At(new(0.5f, -0.5f, 0)))]), Pose.Identity);
        IPhysicsSupportFootprint footprint = Capability(scene.Physics);
        SupportFootprintRequest request = Request();
        using IPhysicsQueryLease lease = scene.AcquireQueryReadLease();
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[1024];

        SupportQueryDiagnostics.Reset();
        footprint.QuerySupportFootprint(lease, request, members, joins);
        SupportQueryCounts cold = SupportQueryDiagnostics.Snapshot();
        SupportQueryDiagnostics.Reset();
        SupportFootprintResult result = footprint.QuerySupportFootprint(lease, request, members, joins);
        SupportQueryCounts warm = SupportQueryDiagnostics.Snapshot();
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        int stride = result.JoinWordsPerRow, sameLeaf = 0, crossLeaf = 0;
        bool topsJoined = false;
        for (int first = 0; first < result.Members; first++)
            for (int second = first + 1; second < result.Members; second++)
            {
                if ((joins[first * stride + second / 64] & (1UL << (second % 64))) == 0) continue;
                Assert.Equal(owner, members[first].Static);
                Assert.Equal(owner, members[second].Static);
                int firstLeaf = members[first].ElementId / SupportPolygons.FaceStride;
                int secondLeaf = members[second].ElementId / SupportPolygons.FaceStride;
                if (firstLeaf == secondLeaf) sameLeaf++;
                else
                {
                    crossLeaf++;
                    topsJoined |= IsTop(scene, members[first]) && IsTop(scene, members[second]);
                }
            }
        Assert.True(topsJoined, "The two top faces meeting along x = 0 are not joined.");
        Assert.True(crossLeaf > 0 && sameLeaf > 0, $"{sameLeaf} same-leaf and {crossLeaf} cross-leaf joins.");
        Assert.Equal(0, warm.TopologyJoins);
        Assert.Equal(sameLeaf + crossLeaf, warm.JoinsProved);
        Assert.Equal(cold with { WorldFormBuilds = 0 }, warm);

        SupportQueryDiagnostics.Reset();
        using (SupportReferenceEvaluation.Begin()) footprint.QuerySupportFootprint(lease, request, members, joins);
        SupportQueryCounts reference = SupportQueryDiagnostics.Snapshot();
        Assert.Equal(0, reference.TopologyJoins);
        Assert.Equal(sameLeaf + crossLeaf, reference.JoinsProved);
        SupportFootprintEquivalence.AssertMatchesReference(footprint, lease, request, "two touching compound boxes");
    }

    static bool IsTop(SupportFootprintScene scene, in SupportFootprintMember member)
    {
        StaticHandle owner = member.Static;
        int element = member.ElementId;
        OracleFace face = scene.Faces.Single(f => f.Static == owner && f.ElementId == element);
        return face.Vertices.All(v => v.Y == 0);
    }
}
