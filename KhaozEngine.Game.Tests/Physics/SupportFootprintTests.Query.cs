using System;
using System.Linq;
using System.Numerics;
using System.Collections.Generic;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    public static IEnumerable<object[]> ColumnPartitions() =>
        [[FootprintPartition.Boxes], [FootprintPartition.Hulls], [FootprintPartition.Compound], [FootprintPartition.Mesh]];

    [Theory, Trait("Category", "NativePhysics")]
    [MemberData(nameof(ColumnPartitions))]
    public void CompleteColumnFindsCrateAcrossPartitions(FootprintPartition partition)
    {
        foreach (bool reverse in new[] { false, true })
            foreach (float slope in new[] { 50f, 60f, 70f })
            {
                using var scene = SupportFootprintScenes.HiddenCrate(partition, reverse, slope);
                scene.Install(new BoxShape(new(0.025f, 0.025f, 0.05f)), Pose.At(new(-0.08f, 0.025f, 0)));
                SupportFootprintRequest request = Request();
                using IPhysicsQueryLease lease = ((IPhysicsQueryLeaseSource)scene.Physics).AcquireQueryReadLease();
                SupportFootprintMember[] members = MemberSentinels(256);
                var joins = Enumerable.Repeat(0xDEADBEEFUL, 1024).ToArray();
                SupportFootprintResult result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
                CheckQueryOracle(scene, request, result, members, joins);
                Assert.Contains(members.Take(result.Members), member =>
                    member.Static == scene.Crate && member.HasDiscMaximum && member.Normal.Y > request.CosMaxSlope &&
                    ContainsAuthoredCrateTop(scene, member));
                Assert.Equal(SupportProposalStatus.Contact, result.AxisVerdict.Status);
                Assert.Equal(SupportProposalStatus.Contact, result.FootVerdict.Status);
                Assert.Contains(members.Take(result.Members), m => (m.ProposalMask & 1) != 0);
                Assert.Contains(members.Take(result.Members), m => (m.ProposalMask & 2) != 0);
                Assert.Equal(MemberSentinels(256 - result.Members), members.Skip(result.Members).ToArray());
                Assert.All(joins.Skip(result.Members * result.JoinWordsPerRow), word => Assert.Equal(0xDEADBEEFUL, word));
            }
    }

    static bool ContainsAuthoredCrateTop(SupportFootprintScene scene, SupportFootprintMember member)
    {
        double installationError = scene.CapturedFaces.Single(face => face.Face.Static == member.Static &&
            face.Face.ElementId == member.ElementId).InstallationErrorMetres;
        return member.DiscHeightLower - installationError <= 0.1f &&
            member.DiscHeightUpper + installationError >= 0.1f;
    }

    [Fact]
    public void RemoteWholePolygonJoinsAndRingCapsMatchOracle()
    {
        using var scene = new SupportFootprintScene();
        StaticHandle leftOwner = scene.Install(new TriangleMeshShape([new(-0.001f, -0.0001f, -0.1f), new(0, 0, 3),
            new(-0.001f, -0.0001f, 0.1f)], [0, 1, 2]), Pose.Identity);
        StaticHandle remoteOwner = scene.Install(new TriangleMeshShape([new(0, 0, 0.20004f), new(0.1f, -0.01f, 0.20004f),
            new(0, 0, 3)], [0, 1, 2]), Pose.Identity);
        // A remote face with an in-band axis plane is excluded by its actual column height.
        scene.Install(new TriangleMeshShape([new(0.15f, 3.1f, -0.1f), new(0.25f, 3.25f, -0.1f),
            new(0.25f, 3.25f, 0.1f)], [0, 1, 2]), Pose.Identity);
        SupportFootprintRequest request = Request(x: 0.05f);
        using IPhysicsQueryLease lease = ((IPhysicsQueryLeaseSource)scene.Physics).AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        SupportFootprintResult result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
        CheckQueryOracle(scene, request, result, members, joins);
        Assert.Contains(members.Take(result.Members), m => !m.HasDiscMaximum && m.WitnessCount == 0);
        OracleFace leftFace = Assert.Single(scene.Faces, face => face.Static == leftOwner);
        OracleFace remoteFace = Assert.Single(scene.Faces, face => face.Static == remoteOwner);
        int left = Array.FindIndex(members, 0, result.Members, m => m.Static == leftOwner && m.ElementId == leftFace.ElementId);
        int remote = Array.FindIndex(members, 0, result.Members, m => m.Static == remoteOwner && m.ElementId == remoteFace.ElementId);
        Assert.True(left >= 0 && remote >= 0);
        Assert.True((joins[left * result.JoinWordsPerRow + remote / 64] & (1UL << (remote % 64))) != 0);
    }

    public static IEnumerable<object[]> CapacityRows() =>
        [[96], [256], [257], [300]];

    [Theory, Trait("Category", "NativePhysics")]
    [MemberData(nameof(CapacityRows))]
    public void RawCapacityPublishesAtomically(int count)
    {
        using var scene = SupportFootprintScenes.Fan(count);
        using IPhysicsQueryLease lease = ((IPhysicsQueryLeaseSource)scene.Physics).AcquireQueryReadLease();
        SupportFootprintMember[] members = MemberSentinels(256), before = (SupportFootprintMember[])members.Clone();
        ulong[] joins = Enumerable.Repeat(0xDEADBEEFUL, 1024).ToArray(), beforeJoins = (ulong[])joins.Clone();
        SupportQueryDiagnostics.Enable(true);
        try
        {
            SupportQueryDiagnostics.Reset();
            SupportFootprintResult result = Capability(scene.Physics).QuerySupportFootprint(lease, Request(), members, joins);
            if (count <= 256)
            {
                Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
                Assert.Equal(count, result.Members);
                Assert.Equal(SupportFootprintResult.JoinWordsFor(count), result.JoinWordsPerRow);
                Assert.Equal(count, members.Take(result.Members).Select(m => (m.Static, m.ElementId)).Distinct().Count());
            }
            else
            {
                Assert.Equal(CapsuleFeatureStatus.CapacityExceeded, result.Status);
                Assert.True(result.RequiredElements >= 257);
                if (count == 257) Assert.Equal(257, result.RequiredElements);
                Assert.Equal(before, members);
                Assert.Equal(beforeJoins, joins);
                Assert.Equal(1, SupportQueryDiagnostics.Snapshot().CapacityExceeded);
            }
            Assert.Equal(2, SupportQueryDiagnostics.Snapshot().Proposals);
            Assert.Equal(1, SupportQueryDiagnostics.Snapshot().Volumes);
        }
        finally { SupportQueryDiagnostics.Enable(false); }
    }

    public static IEnumerable<object[]> CurvedCompoundRows() => [[0f], [10f]];

    [Theory, Trait("Category", "NativePhysics")]
    [MemberData(nameof(CurvedCompoundRows))]
    public void CurvedCompoundLeafPublishesBesidePolygon(float curveX)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(new CompoundShape([new(new BoxShape(new(2, 1, 2)), Pose.At(new(0, -1, 0))),
            new(new SphereShape(0.1f), Pose.At(new(curveX, 0, 0)))]), Pose.Identity);
        using IPhysicsQueryLease lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        SupportFootprintMember[] members = MemberSentinels(256);
        ulong[] joins = Enumerable.Repeat(77UL, 1024).ToArray();
        SupportFootprintResult result = Capability(world).QuerySupportFootprint(lease, Request(), members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.Equal(curveX == 0 ? 2 : 1, result.Members);
        Assert.Equal(SupportElementKind.Polygon, members[0].Kind);
        if (curveX == 0)
        {
            Assert.Equal(SupportElementKind.Tangent, members[1].Kind);
            Assert.Equal(SupportNeighborhoodOracle.TangentLeafStride, members[1].ElementId);
            Assert.Equal(2, members[1].WitnessCount);
        }
    }

    [Fact, Trait("Category", "NativePhysics")]
    public void FootprintAuthenticatesBeforeCallingForeignLease()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        using var view = world.CreateQueryViewExcludingStatics([]);
        var foreign = new ForeignFootprintLease();
        foreach (IPhysicsWorld receiver in new IPhysicsWorld[] { world, view })
        {
            var members = MemberSentinels(1);
            var before = (SupportFootprintMember[])members.Clone();
            var joins = new[] { 99UL };
            Assert.Throws<ArgumentException>(() => Capability(receiver).QuerySupportFootprint(foreign, Request(), members, joins));
            Assert.Equal(before, members);
            Assert.Equal(99UL, joins[0]);
        }
    }

    [Fact, Trait("Category", "NativePhysics")]
    public void FootprintSelectionLifecycleAndShortSpansAreAtomic()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var reads = (IPhysicsQueryLeaseSource)world;
        StaticHandle floor = world.AddStatic(new BoxShape(new(2, 1, 2)), Pose.At(new(0, -1, 0)));
        using var view = world.CreateQueryViewExcludingStatics([]);
        using var excluded = world.CreateQueryViewExcludingStatics([floor]);
        using IPhysicsQueryLease lease = reads.AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        IPhysicsSupportFootprint selected = Capability(view);
        SupportFootprintResult result = selected.QuerySupportFootprint(lease, Request(), members, joins);
        Assert.Equal(1, result.Members);
        Assert.Same(view, result.QueryWorld);
        Assert.Same(world, result.SourceWorld);
        selected.AssertFootprintCurrent(result, lease);
        AssertWrongEvidence(() => Capability(world).AssertFootprintCurrent(result, lease), PhysicsEvidenceCurrentnessFailure.WrongReceiver);
        AssertWrongEvidence(() => Capability(excluded).AssertFootprintCurrent(result, lease), PhysicsEvidenceCurrentnessFailure.WrongReceiver);
        SupportFootprintResult empty = Capability(excluded).QuerySupportFootprint(lease, Request(), members, joins);
        Assert.Equal(0, empty.Members);
        Assert.Equal(SupportProposalStatus.Miss, empty.FootVerdict.Status);
        var refusalMembers = MemberSentinels(256);
        var refusalJoins = Enumerable.Repeat(0xDEADBEEFUL, 1024).ToArray();
        var wrongThreadMembers = refusalMembers.ToArray();
        var wrongThreadJoins = refusalJoins.ToArray();
        BoundedThread.Start(() => Assert.ThrowsAny<InvalidOperationException>(
            () => selected.QuerySupportFootprint(lease, Request(), wrongThreadMembers, wrongThreadJoins))).Join();
        var shortJoins = Enumerable.Repeat(0xDEADBEEFUL, 129).ToArray();
        var shortJoinMembers = MemberSentinels(65);
        Assert.Throws<ArgumentException>(() => selected.QuerySupportFootprint(lease, Request(), shortJoinMembers, shortJoins));
        Assert.Equal(MemberSentinels(65), shortJoinMembers);
        Assert.All(shortJoins, word => Assert.Equal(0xDEADBEEFUL, word));
        ulong[] unusedJoin = [17];
        Assert.Equal(CapsuleFeatureStatus.CapacityExceeded, selected.QuerySupportFootprint(lease, Request(), [], unusedJoin).Status);
        Assert.Equal(17UL, unusedJoin[0]);
        lease.Dispose();
        using (IPhysicsQueryLease next = reads.AcquireQueryReadLease())
        {
            Assert.Equal(result.GeometryGeneration, next.GeometryGeneration);
            AssertWrongEvidence(() => selected.AssertFootprintCurrent(result, next), PhysicsEvidenceCurrentnessFailure.WrongLease);
            var untouchedMembers = MemberSentinels(256);
            var untouchedJoins = Enumerable.Repeat(0xDEADBEEFUL, 1024).ToArray();
            Assert.ThrowsAny<InvalidOperationException>(() => selected.QuerySupportFootprint(lease, Request(), untouchedMembers, untouchedJoins));
            Assert.Equal(MemberSentinels(256), untouchedMembers);
            Assert.All(untouchedJoins, word => Assert.Equal(0xDEADBEEFUL, word));
        }
        world.RemoveStatic(floor);
        world.AddStatic(new BoxShape(new(2, 1, 2)), Pose.At(new(0, -0.9f, 0)));
        world.Rebase(new(10, 0, 20));
        using (IPhysicsQueryLease next = reads.AcquireQueryReadLease())
        {
            SupportFootprintResult moved = selected.QuerySupportFootprint(next, Request(x: -10, z: -20), members, joins);
            Assert.Equal(CapsuleFeatureStatus.Complete, moved.Status);
            Assert.Equal(new Vector3(10, 0, 20), moved.Origin);
            Assert.InRange(members[0].DiscHeightLower, 0.099999, 0.100001);
        }
        world.AddStatic(new BoxShape(new(2, 1, 2)), Pose.At(new(-10, -0.9f, -20)));
        using (IPhysicsQueryLease next = reads.AcquireQueryReadLease())
        {
            var request = Request(x: -10, z: -20);
            var complete = selected.QuerySupportFootprint(next, request, members, joins);
            Assert.Equal(CapsuleFeatureStatus.Complete, complete.Status);
            Assert.Equal(2, complete.Members);

            var sentinelMembers = MemberSentinels(256);
            var expectedMembers = sentinelMembers.ToArray();
            var sentinelJoins = Enumerable.Repeat(73UL, 1024).ToArray();
            var expectedJoins = sentinelJoins.ToArray();
            var invalid = selected.QuerySupportFootprint(next, request with { Radius = float.NaN }, sentinelMembers, sentinelJoins);
            Assert.Equal(CapsuleFeatureStatus.Unsupported, invalid.Status);
            Assert.Equal(expectedMembers, sentinelMembers);
            Assert.Equal(expectedJoins, sentinelJoins);

            var shortResult = selected.QuerySupportFootprint(next, request,
                sentinelMembers.AsSpan(0, complete.Members - 1), sentinelJoins);
            Assert.Equal(CapsuleFeatureStatus.CapacityExceeded, shortResult.Status);
            Assert.Equal(complete.Members, shortResult.RequiredElements);
            Assert.Equal(expectedMembers, sentinelMembers);
            Assert.Equal(expectedJoins, sentinelJoins);
        }

        view.Dispose();
        using IPhysicsQueryLease final = reads.AcquireQueryReadLease();
        var disposedViewMembers = refusalMembers.ToArray();
        var disposedViewJoins = refusalJoins.ToArray();
        Assert.Throws<ObjectDisposedException>(
            () => selected.QuerySupportFootprint(final, Request(), disposedViewMembers, disposedViewJoins));
        Assert.Multiple(
            () => Assert.Equal(refusalMembers, wrongThreadMembers),
            () => Assert.Equal(refusalJoins, wrongThreadJoins),
            () => Assert.Equal(refusalMembers, disposedViewMembers),
            () => Assert.Equal(refusalJoins, disposedViewJoins));

        void AssertWrongEvidence(Action check, PhysicsEvidenceCurrentnessFailure reason)
        {
            Assert.Equal(reason, Assert.Throws<PhysicsEvidenceCurrentnessException>(check).Reason);
        }
    }

    internal static IPhysicsSupportFootprint Capability(IPhysicsWorld world) => Assert.IsAssignableFrom<IPhysicsSupportFootprint>(world);

    internal static SupportFootprintMember[] MemberSentinels(int count) => Enumerable.Repeat(new SupportFootprintMember(
        new StaticHandle(987), SupportElementKind.Polygon, 654, Vector3.One, 0, Vector3.UnitY, 0,
        1, true, 321, 321, 3, 0, default, default), count).ToArray();

    internal static void CheckQueryOracle(SupportFootprintScene scene, SupportFootprintRequest request,
        SupportFootprintResult result, SupportFootprintMember[] members, ulong[] joins)
    {
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        var oracle = Members(scene, request);
        Assert.Equal(oracle.Count, result.Members);
        for (int i = 0; i < result.Members; i++)
        {
            Assert.Equal(oracle[i].Static, members[i].Static);
            Assert.Equal(oracle[i].ElementId, members[i].ElementId);
            if (oracle[i].Normal.Y > 0 && oracle[i].HasDiscMaximum) CheckMaximum(members[i], oracle[i]);
            else Assert.False(members[i].HasDiscMaximum);
            if (oracle[i].PlaneBounds is { } plane) CheckPublishedPlane(members[i], request, plane);
            for (int j = 0; j < result.Members; j++)
                Assert.Equal(i != j && SupportFootprintOracle.Joined(oracle[i].Face!, oracle[j].Face!, request.ContactBand),
                    (joins[i * result.JoinWordsPerRow + j / 64] & (1UL << (j % 64))) != 0);
        }
        foreach (int index in new[] { 0, 1 })
        {
            var verdict = index == 0 ? result.AxisVerdict : result.FootVerdict;
            if (verdict.Status != SupportProposalStatus.Contact) continue;
            var proposal = index == 0 ? request.AxisProposal : request.FootProposal;
            var references = Enumerable.Range(0, result.Members)
                .Where(i => (members[i].ProposalMask & (1 << index)) != 0)
                .Select(i => SupportFootprintExactOracle.Contact(oracle[i].Face!, proposal))
                .Where(r => r is not null).Select(r => r!.Value).ToArray();
            Assert.NotEmpty(references);
            var reference = new SupportFootprintExactOracle.Bounds(
                references.Select(r => r.Lower).Aggregate((a, b) => a > b ? a : b),
                references.Select(r => r.Upper).Aggregate((a, b) => a > b ? a : b));
            ContainsReference(GeometryInterval.Enclose(verdict.LowestLower, verdict.LowestUpper), reference);
        }
    }

    sealed class ForeignFootprintLease : IPhysicsQueryLease
    {
        public IPhysicsWorld SourceWorld => throw new InvalidOperationException();
        public Vector3 Origin => throw new InvalidOperationException();
        public long GeometryGeneration => throw new InvalidOperationException();
        public void AssertCurrent() => throw new InvalidOperationException();
        public void Dispose() => throw new InvalidOperationException();
    }
}
