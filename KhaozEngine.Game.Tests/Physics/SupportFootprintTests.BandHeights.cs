using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using Xunit;
using R = KhaozEngine.Tests.Physics.InstalledPoseOracle.R;
using V = KhaozEngine.Tests.Physics.InstalledPoseOracle.V;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    public static IEnumerable<object[]> YawCratePartitions() => PhysicsBackendWorlds.WithBackends(
        [[FootprintPartition.Boxes], [FootprintPartition.Hulls], [FootprintPartition.Mesh]]);

    [Theory, MemberData(nameof(YawCratePartitions))]
    [Trait("Category", "PhysicsParity")]
    public void YawCrateAtInclusiveBandUpperMatchesOracle(FootprintPartition partition, bool candidate)
    {
        using var diagnostics = new SourceDiagnosticScope();
        using var scene = new SupportFootprintScene(candidate);
        Vector3 axis = InstallYawCrate(scene, partition);
        var request = Request(x: axis.X, z: axis.Z, upper: 0.25);
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
        CheckQueryOracle(scene, request, result, members, joins);
        Assert.Equal(SupportProposalStatus.Contact, result.AxisVerdict.Status);
        Assert.Equal(SupportProposalStatus.Contact, result.FootVerdict.Status);
        Assert.Equal(0.25, result.AxisVerdict.LowestLower);
        Assert.Equal(0.25, result.AxisVerdict.LowestUpper);
        Assert.Equal(0.25, result.FootVerdict.LowestLower);
        Assert.Equal(0.25, result.FootVerdict.LowestUpper);
        if (!candidate) AssertSourceFallbacks();
    }

    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void YawCrateAtInclusiveBandLowerMatchesOracle(bool candidate)
    {
        using var diagnostics = new SourceDiagnosticScope();
        using var scene = new SupportFootprintScene(candidate);
        Vector3 axis = InstallYawCrate(scene, FootprintPartition.Boxes);
        var request = Request(x: axis.X, z: axis.Z, lower: 0.25);
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
        CheckQueryOracle(scene, request, result, members, joins);
        Assert.Equal(0.25, result.FootVerdict.LowestLower);
        Assert.Equal(0.25, result.FootVerdict.LowestUpper);
        if (!candidate) AssertSourceFallbacks();
    }

    public static IEnumerable<object[]> CrateOrders() => PhysicsBackendWorlds.WithBackends([[false], [true]]);

    [Theory, MemberData(nameof(CrateOrders))]
    [Trait("Category", "PhysicsParity")]
    public void HorizontalBandFallbackRetainsEveryContactMaximum(bool lowerFirst, bool candidate)
    {
        using var diagnostics = new SourceDiagnosticScope();
        using var scene = new SupportFootprintScene(candidate);
        Vector3 axis = InstallYawCrate(scene, FootprintPartition.Boxes, lowerFirst ? 0.24995f : 0.25f);
        InstallYawCrate(scene, FootprintPartition.Boxes, lowerFirst ? 0.25f : 0.24995f);
        var request = Request(x: axis.X, z: axis.Z, upper: 0.25);
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
        CheckQueryOracle(scene, request, result, members, joins);
        Assert.True(members.Take(result.Members).Count(m => m.HasDiscMaximum && m.ProposalMask == 3) >= 2);
        Assert.Equal(0.25, result.AxisVerdict.LowestLower);
        Assert.Equal(0.25, result.AxisVerdict.LowestUpper);
        Assert.Equal(0.25, result.FootVerdict.LowestLower);
        Assert.Equal(0.25, result.FootVerdict.LowestUpper);
        if (!candidate) AssertSourceFallbacks();
    }

    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void YawCrateJustAboveBandKeepsCertifiedRefusal(bool candidate)
    {
        using var diagnostics = new SourceDiagnosticScope();
        using var scene = new SupportFootprintScene(candidate);
        float top = MathF.BitIncrement(0.25f);
        Vector3 axis = InstallYawCrate(scene, FootprintPartition.Boxes, top);
        var request = Request(x: axis.X, z: axis.Z, upper: 0.25);
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
        CheckQueryOracle(scene, request, result, members, joins);
        Assert.True(result.AxisVerdict.LowestLower > request.BandUpper);
        Assert.True(result.FootVerdict.LowestLower > request.BandUpper);
        Assert.Equal(SupportStatus.Refused, FootSupport.Find(null, null, scene.Physics, lease,
            new(new(axis.X, axis.Z), 0, request.Radius, 0.25f, 0.4f, request.CosMaxSlope)).Status);
        if (!candidate) AssertSourceFallbacks();
    }

    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void RepresentedSourceContactBandMatchesIndependentRationalVerdict(bool candidate)
    {
        using var diagnostics = new SourceDiagnosticScope();
        using var scene = new SupportFootprintScene(candidate);
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.65f);
        var mesh = new TriangleMeshShape([new(-2, 0, -2), new(2, 0, -2), new(2, 0, 2), new(-2, 0, 2)],
            [0, 1, 2, 0, 2, 3]);
        var pose = new Pose(new(0, 0.125f, 0), rotation);
        if (candidate) SupportFootprintSourceFixture.InstallPolyhedron(scene, mesh, pose);
        else scene.Install(mesh, pose);
        var real = InstalledPoseOracle.Real(rotation);
        var represented = InstalledPoseOracle.Represented(rotation);
        R xx = real.X.X < represented.X.X ? real.X.X : represented.X.X;
        R yLow = real.X.Y < represented.X.Y ? real.X.Y : represented.X.Y;
        R yHigh = real.X.Y > represented.X.Y ? real.X.Y : represented.X.Y;
        if (!candidate)
        {
            Assert.True(BepuInstalledPose.TryCreate(new BepuPhysics.RigidPose(pose.Position, rotation), out var legacy));
            Assert.Equal(R.From(legacy.X.X.Bounds.Lower), xx);
            Assert.Equal(R.From(legacy.X.Y.Bounds.Lower), yLow);
            Assert.Equal(R.From(legacy.X.Y.Bounds.Upper), yHigh);
        }
        OracleFace Sample(R xy)
        {
            V Transform(float x, float z) => new(xx * R.From(x), xy * R.From(x) + R.From(0.125), R.From(z));
            V[] exact = [Transform(-2, -2), Transform(-2, 2), Transform(2, 2), Transform(2, -2)];
            return new(default, 0, exact.Select(v => new OracleVector(SupportFootprintExactOracle.AsDouble(v.X),
                SupportFootprintExactOracle.AsDouble(v.Y), SupportFootprintExactOracle.AsDouble(v.Z))).ToArray())
            { ExactVertices = exact };
        }
        var low = SupportFootprintExactOracle.Contact(Sample(yLow), Request().FootProposal)!.Value;
        var high = SupportFootprintExactOracle.Contact(Sample(yHigh), Request().FootProposal)!.Value;
        double boundary = SupportFootprintExactOracle.AsDouble((low.Upper + high.Lower) / new R(2, 1));
        Assert.True(low.Upper < R.From(boundary));
        Assert.True(high.Lower > R.From(boundary));
        var request = Request(upper: boundary);
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        var members = MemberSentinels(256);
        var before = (SupportFootprintMember[])members.Clone();
        var joins = Enumerable.Repeat(79UL, 1024).ToArray();
        var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
        CheckQueryOracle(scene, request, result, members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.Equal(SupportProposalStatus.Contact, result.FootVerdict.Status);
        Assert.Equal(before.Skip(result.Members), members.Skip(result.Members));
        Assert.All(joins.Skip(result.Members * result.JoinWordsPerRow), word => Assert.Equal(79UL, word));
    }

    [Theory]
    [InlineData(FootprintPartition.Boxes)]
    [InlineData(FootprintPartition.Hulls)]
    [InlineData(FootprintPartition.Mesh)]
    public void WarmYawCrateBandFallbackAllocatesNothing(FootprintPartition partition)
    {
        using var diagnostics = new SourceDiagnosticScope();
        using var scene = new SupportFootprintScene();
        Vector3 axis = InstallYawCrate(scene, partition);
        var request = Request(x: axis.X, z: axis.Z, upper: 0.25);
        using var lease = scene.World.AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var capability = Capability(scene.World);
        using var region = KhaozEngine.Tests.Locomotion.Contacts.SupportAllocationRegion.Start();
        Assert.Equal(CapsuleFeatureStatus.Complete,
            capability.QuerySupportFootprint(lease, request, members, joins).Status);
        SupportQueryDiagnostics.Reset();
        var phases = new KhaozEngine.Tests.Locomotion.Contacts.SupportCostAttributionTests.PhaseRecorder(false);
        ContactAllocationDiagnostics.SetObserver(phases.Observe);
        phases.Reset();
        long before = GC.GetAllocatedBytesForCurrentThread();
        SupportFootprintResult result;
        try
        {
            using var route = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.Route);
            result = capability.QuerySupportFootprint(lease, request, members, joins);
        }
        finally { ContactAllocationDiagnostics.SetObserver(null); }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        region.Dispose();
        foreach (var phase in phases.Rows()) _output.WriteLine($"{phase}");
        Assert.Equal(bytes, phases.Bytes.Sum());
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.Equal(0.25, result.FootVerdict.LowestUpper);
        Assert.Equal(0, bytes);
        AssertSourceFallbacks();
        _output.WriteLine($"Yaw crate band partition={partition} warmBytes={bytes} exactFallbacks={SupportQueryDiagnostics.Snapshot().ExactFallbacks}");
    }

    static Vector3 InstallYawCrate(SupportFootprintScene scene, FootprintPartition partition, float top = 0.25f)
    {
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.65f);
        Vector3[] corners = [new(-0.25f, -0.125f, -0.25f), new(0.25f, -0.125f, -0.25f),
            new(-0.25f, 0.125f, -0.25f), new(0.25f, 0.125f, -0.25f), new(-0.25f, -0.125f, 0.25f),
            new(0.25f, -0.125f, 0.25f), new(-0.25f, 0.125f, 0.25f), new(0.25f, 0.125f, 0.25f)];
        PhysicsShape shape = partition switch
        {
            FootprintPartition.Boxes => new BoxShape(new(0.25f, 0.125f, 0.25f)),
            FootprintPartition.Hulls => new ConvexHullShape(corners),
            // The wall's first triangle has horizontal and diagonal edges from vertex A.
            _ => new TriangleMeshShape(corners, [2, 3, 7, 2, 7, 6, 0, 4, 6, 0, 6, 2]),
        };
        var pose = new Pose(new(0, top - 0.125f, 0), rotation);
        if (scene.Physics is BepuPhysicsWorld) scene.Install(shape, pose);
        else SupportFootprintSourceFixture.InstallPolyhedron(scene, shape, pose);
        return Vector3.Transform(new Vector3(-0.2f, 0, 0), rotation);
    }
}
