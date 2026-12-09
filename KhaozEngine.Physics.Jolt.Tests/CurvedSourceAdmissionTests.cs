using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class CurvedSourceAdmissionTests
{
    const int Sentinel = -2;

    [Theory, Trait("Category", "Native")]
    [InlineData("enclosed", 0f, false)]
    [InlineData("non-binary32", 0f, false)]
    [InlineData("mismatched", 0f, false)]
    [InlineData("mismatched", 100f, false)]
    [InlineData("matching", 100f, true)]
    [Trait("Issue", "2053")]
    public void CurvedSourceAdmissionPrecedesBothSupportQueries(string source, float centerX, bool expectedAdmitted)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        long generation = lease.GeometryGeneration;
        var selection = new PhysicsSelection(generation, SourceWorld: world);
        var y = new FeaturePoint(FeatureNumber.Exact(0), source switch
        {
            "enclosed" => FeatureNumber.Enclosed(GeometryInterval.Enclose(0.99, 1.01)),
            "non-binary32" => FeatureNumber.Exact(1 + Math.ScaleB(1, -40)),
            _ => FeatureNumber.Exact(1)
        }, FeatureNumber.Exact(0));
        var representedY = source == "mismatched" ? FeaturePoint.Exact(new Vector3(0, 0.99f, 0)) : y;
        var x = FeaturePoint.Exact(Vector3.UnitX);
        var z = FeaturePoint.Exact(Vector3.UnitZ);
        var center = new Vector3(centerX, 0, 0);
        var map = InstalledPoseOperator.CreateForTests(x, y, z, center, x, representedY, z);
        Assert.True(map.IsResolved);
        InstalledColliderLeaf leaf = new(1, 0, 3, Pose.At(center), new SphereShape(0.5f), default,
            center - new Vector3(2), center + new Vector3(2), 0, true) { ExactMap = map };
        bool admitted = PhysicsEvidenceSnapshot.TryCreate(generation, [leaf], [new(leaf.LogicalBodyId, leaf.LeafId, leaf.ShapeRevision)], out var snapshot, world);
        var input = new PhysicsProofInput(snapshot, selection);
        var expectedStatus = expectedAdmitted ? CapsuleFeatureStatus.Complete : CapsuleFeatureStatus.Unresolved;

        var probe = new CapsuleShape(0.25f, 0);
        var pose = Pose.At(new(0, 0.75f, 0));
        int[] candidates = [Sentinel];
        var elementSentinel = new SupportElement { ElementId = 42 };
        SupportElement[] elements = [elementSentinel];
        ulong[] joins = [ulong.MaxValue];
        var neighborhood = PhysicsProofQueries.QuerySupportNeighborhood(input, probe, pose,
            0.001f, elements, joins, candidates, new SupportNeighborhoodProof(), new CapsuleFeatureCaptureScratch());
        Assert.Equal(expectedStatus, neighborhood.Status);
        Assert.Equal([elementSentinel], elements);
        Assert.Equal([ulong.MaxValue], joins);

        var proposal = new SupportFootprintProposal(probe, pose, 1);
        var request = new SupportFootprintRequest(Vector2.Zero, probe.Radius, 0.49, 0.51, 0.8f, 0.0001f, proposal, proposal);
        var memberSentinel = new SupportFootprintMember { ElementId = 42 };
        SupportFootprintMember[] members = [memberSentinel];
        var proof = new SupportFootprintProof();
        var footprintStatus = PhysicsProofQueries.CollectSupportFootprint(input, request,
            members, joins, candidates, proof, new CapsuleFeatureCaptureScratch());
        Assert.Equal(expectedStatus, footprintStatus);
        if (expectedAdmitted)
        {
            var result = proof.Commit(world, lease, members, joins, certificationJoins: false);
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            Assert.Same(lease, result.Lease);
            Assert.Same(world, result.SourceWorld);
            Assert.Equal(generation, result.GeometryGeneration);
            Assert.Equal(0, result.Members);
            Assert.Equal(0, result.Witnesses);
            Assert.Equal(0, result.RequiredElements);
            Assert.Equal(0, result.JoinWordsPerRow);
            Assert.Equal(SupportProposalStatus.Miss, result.AxisVerdict.Status);
            Assert.Equal(SupportProposalStatus.Miss, result.FootVerdict.Status);
        }
        Assert.Equal([memberSentinel], members);
        Assert.Equal([ulong.MaxValue], joins);
        Assert.Equal([Sentinel], candidates);
        Assert.Equal(expectedAdmitted, admitted);
    }
}
