using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Locomotion.Contacts;
using Xunit;
using static KhaozEngine.Tests.Physics.SupportFootprintTests;
using B = KhaozEngine.Tests.Physics.SupportFootprintExactOracle.Bounds;
using Proof = KhaozEngine.Tests.Physics.SupportFootprintCurvedProofOracle;
using R = KhaozEngine.Tests.Physics.InstalledPoseOracle.R;
using StaticHandle = KhaozEngine.Physics.StaticHandle;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintAllocationTests
{
    [Theory]
    [InlineData("sphere")]
    [InlineData("capsule-upright")]
    [InlineData("capsule-horizontal")]
    [InlineData("cylinder-upright")]
    [InlineData("cylinder-horizontal")]
    [InlineData("cylinder-yaw")]
    public void CurvedProposalTopAtBandEqualityIsSourceCertified(string shape)
    {
        using var diagnostics = new SourceDiagnosticScope();
        using var scene = new SupportFootprintScene();
        bool cylinder = shape.StartsWith("cylinder", StringComparison.Ordinal);
        PhysicsShape geometry = cylinder ? new CylinderShape(0.25f, 1) :
            shape == "sphere" ? new SphereShape(0.25f) : new CapsuleShape(0.25f, 1);
        Pose pose = shape.EndsWith("horizontal", StringComparison.Ordinal) ?
            new(new(0, -0.25f, cylinder ? -0.5f : 0), new(0.5f, 0.5f, 0.5f, 0.5f)) :
            shape.EndsWith("yaw", StringComparison.Ordinal) ? new(new(0.3f, -0.25f, -0.4f), new(0.5f, 0.1f, 0.5f, 0.7f)) :
            Pose.At(new(0, cylinder ? -1 : shape == "sphere" ? -0.25f : -0.75f, 0));
        StaticHandle owner = scene.InstallCurvedFixture(geometry, pose);
        var centre = scene.CurvedParts(owner)[0].Centre.Middle;
        var request = Request(x: (float)centre.X, z: (float)centre.Z, upper: 0, cosine: 1);
        using var lease = scene.AcquireQueryReadLease();
        var members = new SupportFootprintMember[256]; var joins = new ulong[1024];
        var capability = Capability(scene.Physics);
        using var region = SupportAllocationRegion.Start(totalSize: 16 * 1024 * 1024);
        long coldBefore = GC.GetAllocatedBytesForCurrentThread();
        var cold = capability.QuerySupportFootprint(lease, request, members, joins);
        long coldBytes = GC.GetAllocatedBytesForCurrentThread() - coldBefore;
        Assert.Equal(CapsuleFeatureStatus.Complete, cold.Status);
        Assert.Equal(SupportProposalStatus.Contact, cold.FootVerdict.Status);
        Assert.Equal(0, cold.FootVerdict.LowestLower);
        Assert.Equal(0, cold.FootVerdict.LowestUpper);
        Assert.Equal(0, cold.AxisVerdict.LowestLower);
        Assert.Equal(0, cold.AxisVerdict.LowestUpper);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var warm = capability.QuerySupportFootprint(lease, request, members, joins);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        _output.WriteLine($"Curved proposal {shape} coldBytes={coldBytes} warmBytes={bytes}");
        region.Dispose();
        Assert.Equal(CapsuleFeatureStatus.Complete, warm.Status);
        Assert.Equal(0, bytes);
        if (shape != "cylinder-upright") AssertSourceFallbacks();
    }

    [Theory]
    [InlineData("sphere-apex")]
    [InlineData("sphere-flank")]
    [InlineData("sphere-axis-tangent")]
    [InlineData("sphere-disc-tangent")]
    [InlineData("capsule-zero")]
    [InlineData("capsule-upright")]
    [InlineData("capsule-horizontal")]
    [InlineData("capsule-horizontal-yaw")]
    [InlineData("capsule-end-tangent")]
    [InlineData("capsule-inverted")]
    [InlineData("capsule-end")]
    [InlineData("capsule-seam")]
    [InlineData("capsule-core-line")]
    [InlineData("capsule-axis-tangent")]
    [InlineData("capsule-compound")]
    [InlineData("cylinder-upright")]
    [InlineData("cylinder-horizontal")]
    [InlineData("cylinder-horizontal-yaw")]
    [InlineData("cylinder-negative-horizontal")]
    [InlineData("cylinder-ring")]
    [InlineData("cylinder-finite-end")]
    [InlineData("cylinder-finite-end-yaw")]
    [InlineData("cylinder-axis-tangent")]
    [InlineData("cylinder-disc-tangent")]
    [InlineData("cylinder-cap-tangent")]
    [InlineData("cylinder-inverted")]
    [InlineData("cylinder-compound")]
    [InlineData("cylinder-inverted-compound")]
    [InlineData("hidden-sphere")]
    [InlineData("hidden-capsule-zero")]
    [InlineData("hidden-capsule-upright")]
    [InlineData("hidden-capsule-horizontal")]
    [InlineData("hidden-cylinder-upright")]
    [InlineData("hidden-cylinder-horizontal")]
    public void CurvedFootprintMatchesAllProvedPoseStrata(string stratum)
    {
        using var scene = new SupportFootprintScene();
        (PhysicsShape shape, Pose pose, SupportFootprintRequest request) = CurvedQueryRow(stratum);
        StaticHandle owner = scene.InstallCurvedFixture(shape, pose);
        Proof.InstalledPart[] parts = scene.CurvedParts(owner).ToArray();
        FootprintOracleMember[] expected = parts.Select(p => SupportFootprintOracle.Curved(p.Tangent, request))
            .OfType<FootprintOracleMember>().OrderBy(p => p.ElementId).ToArray();
        Assert.NotEmpty(expected);
        if (stratum.StartsWith("hidden-", StringComparison.Ordinal))
        {
            Quaternion tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 3);
            StaticHandle wedge = scene.Install(new BoxShape(new(0.1f, 0.1f, 0.3f)),
                new(new Vector3(0.2f, 0.25f, 0) + Vector3.Transform(new Vector3(0, -0.1f, 0), tilt), tilt));
            Assert.True(scene.Physics.SweepCapsule(request.FootProposal.Probe, request.FootProposal.Start,
                -Vector3.UnitY, request.FootProposal.Distance, out SweepHit hit));
            Assert.Equal(wedge, hit.Body);
        }

        using IPhysicsQueryLease lease = scene.AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        SupportFootprintResult result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
        var coldMembers = (SupportFootprintMember[])members.Clone();
        var coldJoins = (ulong[])joins.Clone();
        SupportFootprintResult warm = default;
        long allocated = AllocationMeasurement.Measure($"{nameof(CurvedFootprintMatchesAllProvedPoseStrata)} {stratum}", () =>
            warm = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins));
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        SupportFootprintMember[] actual = coldMembers.Take(result.Members).Where(m => m.Static == owner).ToArray();
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < actual.Length; i++)
        {
            SupportFootprintMember member = actual[i];
            FootprintOracleMember reference = expected[i];
            var part = parts.Single(p => p.Tangent.ElementId == member.ElementId);
            Assert.Equal(reference.Static, member.Static);
            Assert.Equal(reference.ElementId, member.ElementId);
            Assert.Equal(SupportElementKind.Tangent, member.Kind);
            Assert.Equal(reference.HasDiscMaximum, member.HasDiscMaximum);
            Assert.InRange(member.WitnessCount, 0, 2);
            bool tilted = part.Half != R.Zero && (part.Axis.Y.Lower != R.Zero || part.Axis.Y.Upper != R.Zero) &&
                (part.Axis.X.Lower != R.Zero || part.Axis.X.Upper != R.Zero ||
                    part.Axis.Z.Lower != R.Zero || part.Axis.Z.Upper != R.Zero);
            if (tilted) CheckTiltedMember(member, reference, part, request);
            else CheckClosedFormMember(member, part, request);
            int index = Array.FindIndex(coldMembers, 0, result.Members,
                m => m.Static == member.Static && m.ElementId == member.ElementId);
            for (int j = 0; j < result.Members; j++)
                Assert.Equal(0UL, coldJoins[index * result.JoinWordsPerRow + j / 64] & (1UL << (j % 64)));
        }
        Assert.Equal(coldMembers.Take(result.Members).Sum(m => m.WitnessCount), result.Witnesses);
        if (stratum == "cylinder-upright")
            Assert.InRange(0.5, actual.Single(m => m.ElementId == 1).DiscHeightLower,
                actual.Single(m => m.ElementId == 1).DiscHeightUpper);
        if (stratum == "cylinder-horizontal")
        {
            SupportFootprintMember side = actual.Single(m => m.ElementId == 0);
            double top = (double)0.3f + 0.3f;
            Assert.InRange(top, side.DiscHeightLower, side.DiscHeightUpper);
        }

        Assert.Equal(CapsuleFeatureStatus.Complete, warm.Status);
        Assert.Equal(0, allocated);
    }

    [Theory]
    [InlineData(256)]
    [InlineData(257)]
    public void CurvedRawCapacityUsesTwoSlots(int count)
    {
        using var scene = new SupportFootprintScene();
        for (int i = 0; i < count; i++)
            scene.Install(new SphereShape(0.25f), Pose.At(new(0, -0.25f, 0)));
        using IPhysicsQueryLease lease = scene.AcquireQueryReadLease();
        SupportFootprintMember[] members = MemberSentinels(256), before = (SupportFootprintMember[])members.Clone();
        ulong[] joins = Enumerable.Repeat(0xDEADBEEFUL, 1024).ToArray(), beforeJoins = (ulong[])joins.Clone();
        var request = Request();
        SupportFootprintResult result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
        if (count == 256)
        {
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            Assert.Equal(256, result.Members);
            Assert.Equal(512, result.Witnesses);
            Assert.All(members, m =>
            {
                Assert.Equal(0, m.ElementId);
                Assert.Equal(2, m.WitnessCount);
                Assert.Equal(SupportWitnessRole.Axis, m.First.Role);
                Assert.Equal(SupportWitnessRole.Footprint, m.Second.Role);
            });
            Assert.Equal(256, members.Select(m => m.Static).Distinct().Count());
            Assert.All(joins, word => Assert.Equal(0UL, word));
            SupportFootprintResult warm = default;
            long bytes = AllocationMeasurement.Measure(nameof(CurvedRawCapacityUsesTwoSlots), () =>
                warm = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins));
            Assert.Equal(CapsuleFeatureStatus.Complete, warm.Status);
            Assert.Equal(512, warm.Witnesses);
            Assert.Equal(0, bytes);
        }
        else
        {
            Assert.Equal(CapsuleFeatureStatus.CapacityExceeded, result.Status);
            Assert.Equal(257, result.RequiredElements);
            Assert.Equal(0, result.Members);
            Assert.Equal(0, result.Witnesses);
            Assert.Equal(before, members);
            Assert.Equal(beforeJoins, joins);
        }
    }

    static void CheckClosedFormMember(SupportFootprintMember member, Proof.InstalledPart part, SupportFootprintRequest request)
    {
        var exact = SupportFootprintClosedFormOracle.Measure(part, request);
        Assert.Equal(exact.Witnesses.Count, member.WitnessCount);
        if (exact.Maximum is { } maximum)
            ContainsCurvedBounds(member.DiscHeightLower, member.DiscHeightUpper, maximum);
        for (int role = 0; role < member.WitnessCount; role++)
        {
            SupportFootprintWitness witness = role == 0 ? member.First : member.Second;
            var attained = exact.Witnesses[role];
            Assert.Equal(attained.Role, witness.Role);
            ContainsCurvedVector(witness.Position, witness.PositionErrorMetres, attained.Position);
            ContainsCurvedVector(witness.Normal, witness.NormalError, attained.Normal);
            Assert.True(R.From(witness.UpwardLower) <= attained.Normal.Y.Lower);
            if (attained.Contribution is { } contribution)
                ContainsCurvedContribution(witness, request, contribution);
        }
    }

    static void ContainsCurvedContribution(SupportFootprintWitness witness, in SupportFootprintRequest request, B reference)
    {
        B Component(float value, float error) => new(R.From(value) - R.From(error), R.From(value) + R.From(error));
        B px = Component(witness.Position.X, witness.PositionErrorMetres), py = Component(witness.Position.Y, witness.PositionErrorMetres);
        B pz = Component(witness.Position.Z, witness.PositionErrorMetres), nx = Component(witness.Normal.X, witness.NormalError);
        B ny = Component(witness.Normal.Y, witness.NormalError), nz = Component(witness.Normal.Z, witness.NormalError);
        if (ny.Lower <= R.Zero) return;
        B plane = py + (nx * (px - (B)R.From(request.Axis.X)) + nz * (pz - (B)R.From(request.Axis.Y))) / ny;
        var contribution = new B(py.Lower < plane.Lower ? py.Lower : plane.Lower,
            py.Upper < plane.Upper ? py.Upper : plane.Upper);
        Assert.True(contribution.Lower <= reference.Lower && contribution.Upper >= reference.Upper);
    }

    [Fact]
    public void CurvedCollectionHasItsOwnPhase()
    {
        SupportQueryDiagnostics.Enable(true);
        var recorder = new SupportCostAttributionTests.PhaseRecorder(false);
        ContactAllocationDiagnostics.SetObserver(recorder.Observe);
        SupportCostSample sample;
        try
        {
            sample = new SupportCostSampler(false) { BeforeWarm = recorder.Reset, IsolateAllocations = true }
                .Measure(CostRows().Single(row => row.Name == "sphere"), "Find")[0];
        }
        finally
        {
            ContactAllocationDiagnostics.SetObserver(null);
            SupportQueryDiagnostics.Enable(false);
        }
        Assert.True(sample.GeometryMatchesOracle);
        Assert.Equal(0, recorder.Depth);
        Assert.Equal(0, sample.WarmBytes);
        Assert.Equal(sample.WarmBytes, recorder.Bytes.Sum());
        // The sphere's contact kernel runs once per contact proposal, nested inside its curved collection.
        Assert.Contains(recorder.Rows(), row => row.Phase == "SupportCurved" && row.Calls > 0);
        Assert.Contains(recorder.Rows(), row => row.Phase == "SupportCurvedContact" && row.Calls > 0);
    }

    [Fact]
    [Trait("Category", "NativePhysics")]
    public void CurvedWorkObserverRestoresNestedScopesAndKeepsCallbackQueriesIndependent() =>
        JoltCurvedWorkObserverRestoresNestedScopes();

    static void JoltCurvedWorkObserverRestoresNestedScopes()
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(new SphereShape(0.25f), Pose.At(new(0, -0.25f, 0)));
        using var lease = world.AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var nestedMembers = new SupportFootprintMember[256];
        var nestedJoins = new ulong[1024];
        JoltFootprintCompletion? outer = null, inner = null;
        var request = Request();
        var nestedObserver = new JoltFootprintObserver((_, entering, completion) =>
        {
            if (!entering) inner = completion;
        });
        var observer = new JoltFootprintObserver((_, entering, completion) =>
        {
            if (entering) return;
            outer = completion;
            var enclosing = world.ObserveFootprintForTests;
            world.ObserveFootprintForTests = nestedObserver;
            try
            {
                Assert.Equal(CapsuleFeatureStatus.Complete,
                    world.QuerySupportFootprint(lease, request, nestedMembers, nestedJoins).Status);
            }
            finally { world.ObserveFootprintForTests = enclosing; }
        });
        world.ObserveFootprintForTests = observer;
        var result = world.QuerySupportFootprint(lease, request, members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        var observed = Assert.IsType<JoltFootprintCompletion>(outer);
        Assert.Equal(observed, inner);
        Assert.True(observed.CurvedWork.Consumed > 0);
        Assert.Same(observer, world.ObserveFootprintForTests);
        Assert.Equal(members.Take(result.Members), nestedMembers.Take(result.Members));
        Assert.Equal(joins.Take(result.Members * result.JoinWordsPerRow),
            nestedJoins.Take(result.Members * result.JoinWordsPerRow));

        world.ObserveFootprintForTests = nestedObserver;
        world.QuerySupportFootprint(lease, request, members, joins);
        long bytes = AllocationMeasurement.Measure(nameof(JoltCurvedWorkObserverRestoresNestedScopes), () =>
            world.QuerySupportFootprint(lease, request, members, joins));
        Assert.Equal(0, bytes);
        Assert.Equal(observed, inner);
    }

    public static IEnumerable<object[]> CylinderEndAdmissionRows() =>
        [[0xbf333332u], [0xbf333333u], [0xbf333334u]];

    [Theory, MemberData(nameof(CylinderEndAdmissionRows)), Trait("Category", "NativePhysics")]
    public void CylinderEndTangencyHasAnAttainedFiniteAdmissionWitness(uint bits)
    {
        float x = BitConverter.Int32BitsToSingle(unchecked((int)bits));
        var interior = ContactFollowupEndWorkTests.Observe(false, -0.25f);
        var row = ContactFollowupEndWorkTests.Observe(false, x);
        _output.WriteLine($"interior x=-0.25 {interior.Work}");
        long bound = 10L * ContactFollowupEndWorkTests.PreAdmissionWitnessInteriorConsumed;
        _output.WriteLine($"cylinder bits={bits:x8} {row.Work} bound={bound}");
        foreach (bool capsule in new[] { false, true })
            AssertCylinderAdmissionPayload(capsule, x);
        Assert.Equal(SupportStatus.Walkable, interior.Sample.Status);
        Assert.Equal(ContactFollowupEndWorkTests.EndStatus(x), row.Sample.Status);
        Assert.Equal(CapsuleFeatureStatus.Complete, row.Work.FootprintStatus);
        Assert.Equal(SupportCurvedWorkFailure.None, row.Work.Failure);
        Assert.Equal(CapsuleFeatureStatus.Complete, interior.Work.FootprintStatus);
        Assert.Equal(SupportCurvedWorkFailure.None, interior.Work.Failure);
        long interiorBound = ContactFollowupEndWorkTests.JoltInteriorConsumed;
        Assert.InRange(interior.Work.Consumed, 1, interiorBound);
        Assert.True(row.Work.Consumed <= bound, $"seam {row.Work.Consumed} exceeds fixed interior bound {bound}");
    }

    [Fact]
    [Trait("Category", "NativePhysics")]
    public void CylinderAdmissionWitnessKeepsTheInteriorPublicResult()
    {
        AssertCylinderAdmissionPayload(false, -0.25f);
        Assert.Equal(SupportStatus.Walkable, ContactFollowupEndWorkTests.Observe(false, -0.25f).Sample.Status);
    }

    void AssertCylinderAdmissionPayload(bool capsule, float axis)
    {
        string bits = CylinderAdmissionSnapshot.Read(capsule, axis);
        Assert.Equal(bits, CylinderAdmissionSnapshot.Read(capsule, axis));
        _output.WriteLine($"Jolt capsule {capsule}, axis {axis:R}, SHA256 {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(bits)))}");
    }
}
