using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    static SupportCurvedWork NewCurvedWork()
    {
        var work = new SupportCurvedWork();
        work.Begin();
        return work;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "PhysicsParity")]
    public void CurvedWorkRefusesBeforePublishingEitherSpan(bool diagnostics) =>
        JoltCurvedWorkRefusesBeforePublishingEitherSpan(diagnostics);

    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void CertifiedCurvedStrataFitTheCumulativeQueryCeiling()
    {
        string[] strata = ["sphere-apex", "sphere-flank", "sphere-axis-tangent", "sphere-disc-tangent",
            "capsule-zero", "capsule-upright", "capsule-horizontal", "capsule-horizontal-yaw", "capsule-end-tangent",
            "capsule-inverted", "capsule-end", "capsule-seam", "capsule-core-line", "capsule-axis-tangent",
            "capsule-compound", "cylinder-upright", "cylinder-horizontal", "cylinder-horizontal-yaw",
            "cylinder-negative-horizontal", "cylinder-ring", "cylinder-finite-end", "cylinder-finite-end-yaw",
            "cylinder-axis-tangent", "cylinder-disc-tangent", "cylinder-cap-tangent", "cylinder-inverted",
            "cylinder-compound", "cylinder-inverted-compound", "hidden-sphere", "hidden-capsule-zero",
            "hidden-capsule-upright", "hidden-capsule-horizontal", "hidden-cylinder-upright", "hidden-cylinder-horizontal",
            "tilted-side", "tilted-cap", "tilted-round", "slope-below", "slope-boundary", "slope-above", "below-band", "maximum-raw"];
        long[] totals = new long[7];
        long maximum = 0;
        string maximumRow = "";
        foreach (string row in strata)
        {
            using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
            var request = Request();
            if (row == "maximum-raw")
                for (int i = 0; i < 256; i++) world.AddStatic(new SphereShape(0.25f), Pose.At(new(0, -0.25f, 0)));
            else if (row == "below-band")
            {
                world.AddStatic(new SphereShape(0.25f), Pose.At(new(0, -0.2505f, 0)));
                request = Request(lower: 0);
            }
            else if (row.StartsWith("tilted-", StringComparison.Ordinal) || row.StartsWith("slope-", StringComparison.Ordinal))
            {
                float angle = row == "slope-below" ? MathF.BitDecrement(MathF.PI / 4) :
                    row == "slope-above" ? MathF.BitIncrement(MathF.PI / 4) :
                    row == "slope-boundary" ? MathF.PI / 4 : MathF.PI / 6;
                PhysicsShape shape = row == "tilted-round" ? new CapsuleShape(0.3f, 2) : new CylinderShape(0.3f, 2);
                world.AddStatic(shape, new(new(0, -0.25f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle)));
                request = Request(z: 0.1f, lower: -2, upper: 2, cosine: row.StartsWith("slope-", StringComparison.Ordinal) ? 0.70710677f : 0.4f);
                if (row == "tilted-cap") request = request with { Axis = new(0.35f, 0.1f) };
            }
            else
            {
                var fixture = CurvedQueryRow(row);
                world.AddStatic(fixture.Shape, fixture.Pose);
                request = fixture.Request;
            }
            using var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
            var observations = new System.Collections.Generic.List<SupportCurvedWorkObservation>();
            var prior = SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true) with { CurvedWork = observations.Add });
            bool observePasses = row == "below-band";
            var sourcePasses = new System.Collections.Generic.List<int>();
            int passes = 0;
            Action<ContactAllocationPhase, bool>? priorPhase = null;
            if (observePasses)
                priorPhase = ContactAllocationDiagnostics.Exchange((phase, entering) =>
                {
                    if (entering && phase == ContactAllocationPhase.SupportCurved) passes++;
                });
            world.ObserveFootprintForTests = new((_, entering, completion) =>
            {
                if (entering) return;
                observations.Add(completion!.Value.CurvedWork);
                if (!observePasses) return;
                sourcePasses.Add(passes);
                passes = 0;
            });
            try
            {
                var result = SupportFootprintEquivalence.AssertMatchesReference(Capability(world), lease, request, row);
                Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
                Assert.Equal(2, observations.Count);
                if (row == "maximum-raw")
                {
                    Assert.Equal(256, result.Members);
                    Assert.Equal(512, result.Witnesses);
                }
                if (row == "sphere-apex")
                {
                    Assert.Equal(SupportProposalStatus.Contact, result.AxisVerdict.Status);
                    Assert.Equal(SupportProposalStatus.Contact, result.FootVerdict.Status);
                }
                if (row == "below-band")
                {
                    Assert.Equal(new[] { 2, 2 }, sourcePasses);
                    Assert.Equal(0, result.Members);
                }
                foreach (var observation in observations)
                {
                    Assert.Equal(CapsuleFeatureStatus.Complete, observation.FootprintStatus);
                    Assert.Equal(SupportCurvedWorkFailure.None, observation.Failure);
                    Assert.InRange(observation.Consumed, 1, 1048576);
                    Assert.Equal(observation.Consumed, SupportCurvedWorkTests.Sum(observation));
                    totals[0] += observation.New; totals[1] += observation.Sign; totals[2] += observation.Split;
                    totals[3] += observation.Compile; totals[4] += observation.RootCells;
                    totals[5] += observation.Refine; totals[6] += observation.AdmissionCells;
                    if (observation.Consumed > maximum) { maximum = observation.Consumed; maximumRow = row; }
                    _output.WriteLine($"curved-work {row} {observation}");
                }
            }
            finally
            {
                if (observePasses) ContactAllocationDiagnostics.SetObserver(priorPhase);
                SupportQueryDiagnostics.Exchange(prior);
            }
            if (row == "below-band") CheckBoundedBelowBandRead(world, lease, request);
        }
        _output.WriteLine($"curved-work totals New={totals[0]} Sign={totals[1]} Split={totals[2]} Compile={totals[3]} RootCell={totals[4]} Refine={totals[5]} AdmissionCell={totals[6]} maximum={maximum} row={maximumRow}");
    }

    void CheckBoundedBelowBandRead(JoltPhysicsWorld world, IPhysicsQueryLease lease, SupportFootprintRequest request)
    {
        // This limit admits the first pass and exhausts the second.
        const int limit = 352;
        var members = MemberSentinels(SupportFootprintResult.MaximumElements);
        var expectedMembers = members.ToArray();
        var joins = Enumerable.Repeat(73UL, members.Length * SupportFootprintResult.JoinWordsFor(members.Length)).ToArray();
        var expectedJoins = joins.ToArray();
        int curvedPasses = 0;
        var prior = ContactAllocationDiagnostics.Exchange((phase, entering) =>
        {
            if (entering && phase == ContactAllocationPhase.SupportCurved) curvedPasses++;
        });

        SupportFootprintResult result;
        SupportCurvedWorkObservation work;
        try
        {
            var loan = new JoltPhysicsWorld.FootprintLoanIdentity(limit);
            result = world.QueryFootprintWithWorkspaceForTests(null, lease, request, members, joins,
                QueryFilter.StaticsOnly, loan, out var completed);
            work = completed.CurvedWork;
        }
        finally { ContactAllocationDiagnostics.SetObserver(prior); }

        _output.WriteLine($"below-band bounded passes={curvedPasses} status={result.Status} {work}");
        Assert.Equal(2, curvedPasses);
        Assert.Equal(CapsuleFeatureStatus.Unsupported, result.Status);
        Assert.Equal(SupportCurvedWorkFailure.WorkLimit, work.Failure);
        Assert.Equal(limit, work.Limit);
        Assert.Equal(limit, work.Consumed);
        Assert.Equal(0, result.Members);
        Assert.Equal(0, result.Witnesses);
        Assert.Equal(expectedMembers, members);
        Assert.Equal(expectedJoins, joins);
    }

    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void CurvedWorkObserverRestoresNestedScopesAndKeepsCallbackQueriesIndependent() =>
        JoltCurvedWorkObserverRestoresNestedScopes();

    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void CurvedWorkConcurrentObserversAndOwnersStayIndependent() =>
        JoltCurvedWorkConcurrentObserversStayIndependent();

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void CurvedWorkStorageFailureDiscardsARetainedPrefix(int failure)
    {
        var reason = (SupportCurvedWorkFailure)failure;
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var shape = new SphereShape(0.25f);
        var pose = Pose.At(new(0, -0.25f, 0));
        StaticHandle owner = world.AddStatic(shape, pose);
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(world).AcquireQueryReadLease();
        var collector = new SupportFootprintProof();
        Assert.True(collector.Begin(Request()));
        var map = SupportFootprintSourceFixture.Map(pose);
        Assert.Equal(CapsuleFeatureStatus.Complete,
            SupportCurvedGeometry.Leaf(SupportCurvedShape.Sphere, shape.Radius, 0, pose.Position, 0, map, collector.Curves));
        Assert.Equal(CapsuleFeatureStatus.Complete, collector.CollectSource(owner));
        Assert.Equal(1, collector.MemberCountForTests);
        var work = collector.CurvedWorkForTests;
        work.Fail(reason);
        var members = MemberSentinels(260);
        var before = (SupportFootprintMember[])members.Clone();
        var joins = Enumerable.Repeat(73UL, 1300).ToArray();
        var result = collector.Commit(world, lease, members, joins, false);
        Assert.Equal(CapsuleFeatureStatus.Unsupported, result.Status);
        Assert.Equal(0, result.Members);
        Assert.Equal(0, result.Witnesses);
        Assert.Equal(before, members);
        Assert.All(joins, word => Assert.Equal(73UL, word));
        Assert.Equal(reason, collector.CurvedWork.Failure);
    }
}
