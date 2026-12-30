using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Locomotion.Contacts;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Physics.SupportFootprintTests;
using StaticHandle = KhaozEngine.Physics.StaticHandle;

namespace KhaozEngine.Tests.Physics;

/// <summary>The support footprint tests that read allocation counters, so they run alone. The others stay in <see cref="SupportFootprintTests"/>.</summary>
[Collection("AllocSensitive")]
public partial class SupportFootprintAllocationTests
{
    readonly ITestOutputHelper _output;

    public SupportFootprintAllocationTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void PolygonMaximumUsesVertexEdgeAndDiscExtrema()
    {
        SupportFootprintRequest request = Request();
        Vector3[][] rows =
        [
            [new(0.05f, 0.05f, 0), new(0.1f, 0.1f, 0), new(0.05f, 0.05f, 0.05f)],
            [new(-0.3f, -0.3f, 0.1f), new(0.3f, 0.3f, 0.1f), new(-0.3f, -0.3f, 0.3f)],
            [new(-0.3f, -0.3f, -0.3f), new(0.3f, 0.3f, -0.3f),
                new(0.3f, 0.3f, 0.3f), new(-0.3f, -0.3f, 0.3f)],
            [new(-0.3f, 0.1f, -0.3f), new(0.3f, 0.1f, -0.3f),
                new(0.3f, 0.1f, 0.3f), new(-0.3f, 0.1f, 0.3f)],
        ];
        double[] expected = [0.1f, Math.Sqrt((double)request.Radius * request.Radius - (double)0.1f * 0.1f),
            request.Radius, 0.1f];
        for (int i = 0; i < rows.Length; i++)
        {
            SupportPolygon polygon = Polygon(rows[i], out OracleFace face);
            FootprintOracleMember oracle = SupportFootprintOracle.Polygon(face, request)!;
            Assert.Equal(GeometrySign.Positive, SupportFootprintPolygon.Measure(polygon, request, out var member));
            CheckMaximum(member, oracle);
            Assert.True(member.DiscHeightLower <= expected[i]);
            Assert.True(member.DiscHeightUpper >= expected[i]);
            Assert.Equal(member, Measure(polygon, request));
        }
        SupportPolygon flatCut = Polygon([new(-0.3f, 0.1f, -0.3f), new(0.3f, 0.1f, -0.3f),
            new(-0.3f, 0.1f, 0.3f)], out OracleFace flatFace);
        SupportFootprintMember flat = Measure(flatCut, request);
        CheckMaximum(flat, SupportFootprintOracle.Polygon(flatFace, request)!);
        Assert.Equal(new Vector3(0, 0.1f, 0), flat.First.Position);
        Assert.Equal(0, flat.First.PositionErrorMetres);

        // A represented tangent vertex and the next float on either side keep closed-disc membership.
        request = Request(radius: 0.25f, cosine: 1);
        foreach (float x in new[] { MathF.BitDecrement(0.25f), 0.25f, MathF.BitIncrement(0.25f) })
        {
            SupportPolygon polygon = Polygon([new(x, 0.1f, 0), new(x + 0.05f, 0.1f, -0.05f),
                new(x + 0.05f, 0.1f, 0.05f)], out OracleFace face);
            FootprintOracleMember oracle = SupportFootprintOracle.Polygon(face, request)!;
            SupportFootprintMember member = Measure(polygon, request);
            Assert.Equal(x <= 0.25f, member.HasDiscMaximum);
            if (member.HasDiscMaximum) CheckMaximum(member, oracle);
            else Assert.Equal(0, member.WitnessCount);
        }
        // Tangency in an edge interior exercises the zero discriminant fallback.
        SupportPolygon tangent = Polygon([new(0.25f, 0.1f, -0.5f), new(0.25f, 0.1f, 0.5f),
            new(0.5f, 0.1f, 0.5f)], out OracleFace tangentFace);
        FootprintOracleMember tangentReference = SupportFootprintOracle.Polygon(tangentFace, request)!;
        CheckMaximum(Measure(tangent, request), tangentReference);
        // The warmed kernel has no per-query storage, including with predicate counters enabled.
        SupportQueryDiagnostics.Enable(true);
        try
        {
            Measure(tangent, request);
            SupportQueryDiagnostics.Reset();
            GeometrySign measured = default;
            long allocated = AllocationMeasurement.Measure($"{nameof(PolygonMaximumUsesVertexEdgeAndDiscExtrema)} diagnostics enabled", () =>
                measured = SupportFootprintPolygon.Measure(tangent, request, out _));
            Assert.Equal(GeometrySign.Positive, measured);
            Assert.Equal(0, allocated);
            SupportQueryCounts counts = SupportQueryDiagnostics.Snapshot();
            Assert.Equal(1, counts.Polygons);
            Assert.True(counts.Extrema > 0);
        }
        finally { SupportQueryDiagnostics.Enable(false); }
        long disabledBytes = AllocationMeasurement.Measure($"{nameof(PolygonMaximumUsesVertexEdgeAndDiscExtrema)} diagnostics disabled", () =>
            SupportFootprintPolygon.Measure(tangent, request, out _));
        Assert.Equal(0, disabledBytes);
    }

    [Theory]
    [InlineData(FootprintPartition.Boxes)]
    [InlineData(FootprintPartition.Hulls)]
    [InlineData(FootprintPartition.Compound)]
    [InlineData(FootprintPartition.Mesh)]
    public void WarmFootprintQueryAllocatesNothing(FootprintPartition partition)
    {
        using var scene = SupportFootprintScenes.HiddenCrate(partition);
        using var lease = scene.AcquireQueryReadLease();
        var request = Request();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var capability = Capability(scene.Physics);
        SupportQueryDiagnostics.Enable(true);
        try
        {
            using var region = SupportAllocationRegion.Start();
            long coldBefore = GC.GetAllocatedBytesForCurrentThread();
            var cold = capability.QuerySupportFootprint(lease, request, members, joins);
            long coldBytes = GC.GetAllocatedBytesForCurrentThread() - coldBefore;
            Assert.Equal(CapsuleFeatureStatus.Complete, cold.Status);
            SupportQueryDiagnostics.Reset();
            long before = GC.GetAllocatedBytesForCurrentThread();
            var result = capability.QuerySupportFootprint(lease, request, members, joins);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            region.Dispose();
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            Assert.Equal(0, allocated);
            Assert.Equal(2, SupportQueryDiagnostics.Snapshot().Proposals);
            Assert.Equal(1, SupportQueryDiagnostics.Snapshot().Volumes);
            _output.WriteLine($"{partition} coldBytes={coldBytes} warmBytes={allocated} members={result.Members}");
        }
        finally { SupportQueryDiagnostics.Enable(false); }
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
        using var lease = scene.AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var capability = Capability(scene.Physics);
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

    [Fact]
    public void WarmBelowBandTraversalAllocatesNothing()
    {
        using var scene = new SupportFootprintScene();
        scene.Install(RelevanceFan(300, -0.4005f), Pose.Identity);
        using IPhysicsQueryLease lease = scene.AcquireQueryReadLease();
        var request = Request(lower: -(double)0.4f);
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        IPhysicsSupportFootprint capability = Capability(scene.Physics);
        Assert.Equal(CapsuleFeatureStatus.Complete, capability.QuerySupportFootprint(lease, request, members, joins).Status);
        SupportFootprintResult warm = default;
        long bytes = AllocationMeasurement.Measure(nameof(WarmBelowBandTraversalAllocatesNothing), () =>
            warm = capability.QuerySupportFootprint(lease, request, members, joins));
        Assert.Equal(CapsuleFeatureStatus.Complete, warm.Status);
        Assert.Equal(0, warm.Members);
        Assert.Equal(0, bytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WarmRotatedSourceFallbackAllocatesNothing(bool general)
    {
        using var scene = new SupportFootprintScene();
        Vector3 Local(float x, float z) => new(x, general ? 0.25f * x + 0.125f * z : 0, z);
        Quaternion rotation = general ? Quaternion.CreateFromYawPitchRoll(0.3f, 0.2f, 0.65f) :
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.65f);
        scene.Install(new TriangleMeshShape([Local(-2, -2), Local(2, -2), Local(2, 2), Local(-2, 2)],
            [0, 1, 2, 0, 2, 3]), new(new(0, 0.125f, 0), rotation));
        using var lease = scene.AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var request = Request();
        var capability = Capability(scene.Physics);
        SupportQueryDiagnostics.Enable(true);
        try
        {
            using var region = SupportAllocationRegion.Start();
            long coldBefore = GC.GetAllocatedBytesForCurrentThread();
            var cold = capability.QuerySupportFootprint(lease, request, members, joins);
            long coldBytes = GC.GetAllocatedBytesForCurrentThread() - coldBefore;
            Assert.Equal(CapsuleFeatureStatus.Complete, cold.Status);
            SupportQueryDiagnostics.Reset();
            long before = GC.GetAllocatedBytesForCurrentThread();
            var result = capability.QuerySupportFootprint(lease, request, members, joins);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            region.Dispose();
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            Assert.Equal(0, bytes);
            Assert.True(SupportQueryDiagnostics.Snapshot().ExactFallbacks > 0);
            _output.WriteLine($"Rotated source fallback general={general} coldBytes={coldBytes} warmBytes={bytes} exactFallbacks={SupportQueryDiagnostics.Snapshot().ExactFallbacks}");
        }
        finally { SupportQueryDiagnostics.Enable(false); }
    }

    [Fact]
    public void WarmSourceStrataAllocateNothing()
    {
        using var diagnostics = new SourceDiagnosticScope();
        float s = 262145f / 1048576f;
        Vector3 Local(float x, float z) => new(3 * x + 4 * z, z, x);
        Vector3[] vertices = [Local(-s, 7 * s), Local(7 * s, s), Local(-8 * s, -8 * s)];
        var pose = new Pose(Vector3.Zero, new Quaternion(0.5f, 0.5f, 0.5f, 0.5f));
        var request = Request(radius: 5 * s, upper: 7);
        var polygon = SourceTriangle(default, vertices, pose);
        Assert.Equal(GeometrySign.Positive, SupportFootprintPolygon.Measure(polygon, request, out _));
        Assert.Equal(GeometrySign.Positive, SupportFootprintProposalGeometry.Lowest(polygon, request.FootProposal, out _));
        SupportQueryDiagnostics.Reset();
        GeometrySign footprint = default, contact = default;
        long bytes = AllocationMeasurement.Measure(nameof(WarmSourceStrataAllocateNothing), () =>
        {
            footprint = SupportFootprintPolygon.Measure(polygon, request, out _);
            contact = SupportFootprintProposalGeometry.Lowest(polygon, request.FootProposal, out _);
        });
        Assert.Equal(GeometrySign.Positive, footprint);
        Assert.Equal(GeometrySign.Positive, contact);
        Assert.Equal(0, bytes);
        _output.WriteLine($"Point-map source strata warmBytes={bytes}");
        AssertSourceFallbacks();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WarmRepresentedSourceInteriorKeepsScratchBounded(bool general)
    {
        using var diagnostics = new SourceDiagnosticScope();
        Vector3 Local(float x, float z) => new(x, 0.25f * x + 0.125f * z, z);
        Quaternion rotation = general ? Quaternion.CreateFromYawPitchRoll(0.3f, 0.2f, 0.65f) :
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.65f);
        var request = Request();
        var polygon = SourceTriangle(default, [Local(-2, -2), Local(2, 2), Local(2, -2)], new(new(0, 0.125f, 0), rotation));
        var map = polygon.SourceMap;
        var represented = InstalledPoseOracle.Represented(rotation);
        Assert.Equal(represented.X, InstalledPoseOracle.V.From(map.X));
        Assert.Equal(represented.Y, InstalledPoseOracle.V.From(map.Y));
        Assert.Equal(represented.Z, InstalledPoseOracle.V.From(map.Z));
        var axis = FeaturePoint.Exact(Vector3.Zero);
        var radius = FeatureNumber.Exact(request.Radius);
        // Include cold sparse terms and the structural scratch inspection before the warm window.
        using var region = SupportAllocationRegion.Start(totalSize: 16 * 1024 * 1024);
        long coldBefore = GC.GetAllocatedBytesForCurrentThread();
        GeometrySign cold = polygon.SourcePredicates.Interior(polygon, 1, axis, radius, -1, spatial: true);
        long coldBytes = GC.GetAllocatedBytesForCurrentThread() - coldBefore;
        Assert.Equal(GeometrySign.Positive, cold);
        var constants = polygon.SourcePredicates.MapDegreesForTests;
        Assert.Equal(9, constants.Count);
        Assert.All(constants, degree => Assert.Equal(0, degree));
        long payload = SourceScratchPayload(polygon.SourcePredicates);
        _output.WriteLine($"Represented source constants={constants.Count} coldBytes={coldBytes} scratchPayloadBytes={payload}");
        Assert.True(payload < 4 * 1024 * 1024, $"Retained source scratch is {payload} bytes");
        SupportQueryDiagnostics.Reset();
        var recorder = new SupportCostAttributionTests.PhaseRecorder(false);
        ContactAllocationDiagnostics.SetObserver(recorder.Observe);
        GeometrySign warm;
        long warmBytes;
        try
        {
            recorder.Reset();
            long warmBefore = GC.GetAllocatedBytesForCurrentThread();
            using (ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportExtrema))
                warm = polygon.SourcePredicates.Interior(polygon, 1, axis, radius, -1, spatial: true);
            warmBytes = GC.GetAllocatedBytesForCurrentThread() - warmBefore;
            region.Dispose();
        }
        finally { ContactAllocationDiagnostics.SetObserver(null); }
        Assert.Equal(0, recorder.Depth);
        Assert.Equal(warmBytes, recorder.Bytes.Sum());
        Assert.All(recorder.Rows(), phase => Assert.Equal(0, phase.Collections));
        Assert.Equal(GeometrySign.Positive, warm);
        Assert.Equal(0, warmBytes);
        AssertSourceFallbacks();
        Assert.Equal(payload, SourceScratchPayload(polygon.SourcePredicates));
        _output.WriteLine($"Represented source constants={constants.Count} warmBytes={warmBytes}");
    }

    static long SourceScratchPayload(object scratch) =>
        SupportCostScratch.Visit(scratch, new HashSet<object>(ReferenceEqualityComparer.Instance));

    [Fact]
    public void WarmBatchedSourceIncidenceAndResolutionAllocateNothing()
    {
        Pose pose = new(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.37f));
        SupportPolygon?[] polygons =
        [
            IncidencePolygon([Vector3.Zero, new(1, 0, 0), new(1, 0, 1)], pose, 1),
            IncidencePolygon([Vector3.Zero, new(-1, 0, 0), new(-1, 0, 1)], pose, 2),
        ];
        var incidence = new SupportSourceIncidence();
        var kernel = new SupportSegmentPolygon();
        incidence.Build(polygons);
        Assert.Equal(GeometrySign.Positive,
            SupportNeighborhoodJoins.Joined(polygons[0]!, polygons[1]!, 0.0001f, kernel, incidence, 0, 1));
        GeometrySign joined = default;
        long bytes = AllocationMeasurement.Measure(nameof(WarmBatchedSourceIncidenceAndResolutionAllocateNothing), () =>
        {
            incidence.Build(polygons);
            joined = SupportNeighborhoodJoins.Joined(polygons[0]!, polygons[1]!, 0.0001f, kernel, incidence, 0, 1);
        });
        Assert.Equal(GeometrySign.Positive, joined);
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void RepresentedExactInstallsKeepReferenceBits()
    {
        foreach (Quaternion rotation in new[] { Quaternion.Identity, new(0, 1, 0, 0), new(0.5f, 0.5f, 0.5f, 0.5f) })
        {
            using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
            StaticHandle owner = world.AddStatic(new BoxShape(Vector3.One), new(new(0, -1, 0), rotation));
            var request = Request();
            using (var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease())
            {
                SupportFootprintEquivalence.AssertMatchesReference(Capability(world), lease, request, "cold");
                SupportFootprintEquivalence.AssertMatchesReference(Capability(world), lease, request, "warm");
                SupportFootprintEquivalence.AssertMatchesReference(Capability(world), lease, Request(x: 0.125f), "interleaved");
                SupportFootprintEquivalence.AssertMatchesReference(Capability(world), lease, request, "after interleave");
                var members = new SupportFootprintMember[256];
                var joins = new ulong[1024];
                var capability = Capability(world);
                capability.QuerySupportFootprint(lease, request, members, joins);
                long warmAllocatedBytes = AllocationMeasurement.Measure(nameof(RepresentedExactInstallsKeepReferenceBits),
                    () => capability.QuerySupportFootprint(lease, request, members, joins));
                Assert.Equal(0, warmAllocatedBytes);
            }
            world.RemoveStatic(owner);
            world.AddStatic(new BoxShape(Vector3.One), new(new(0, -1, 0), rotation));
            using var rebuilt = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
            SupportFootprintEquivalence.AssertMatchesReference(Capability(world), rebuilt, request, "rebuilt");
        }
    }

    [Theory]
    [InlineData(-0.125f)]
    [InlineData(0.125f)]
    public void WarmJoltMeshFootprintAcrossACoplanarSeamMatchesTheReference(float x)
    {
        using var scene = new SupportFootprintScene();
        var mesh = new TriangleMeshShape([new(-1, 0, -1), new(1, 0, -1), new(-1, 0, 1), new(1, 0, 1)],
            [0, 1, 2, 1, 3, 2]);
        StaticHandle owner = SupportFootprintSourceFixture.InstallPolyhedron(scene, mesh, Pose.Identity);
        using var lease = scene.AcquireQueryReadLease();
        var query = new FootSupportQuery(new(x, 0), 0, 0.2f, 0.4f, 0.4f, 0.8f);
        var request = FootSupport.DescribeFootprint(query);
        var footprint = Capability(scene.Physics);
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var cold = SupportFootprintEquivalence.AssertMatchesReference(footprint, lease, request);
        Assert.Equal(CapsuleFeatureStatus.Complete, cold.Status);
        Assert.Equal(2, cold.Members);
        var expected = SupportFootprintEquivalence.AssertMatchesReference(Find);
        Assert.Equal(SupportStatus.Walkable, expected.Status);
        Assert.Equal(owner, expected.Static);
        Assert.Equal(0, expected.Height);
        var captured = footprint.QuerySupportFootprint(lease, request, members, joins);
        Assert.Equal(cold, captured);
        Assert.Equal(new[] { 0, 1 }, members.Take(captured.Members).Select(member => member.ElementId));
        Assert.Equal(2UL, joins[0]);
        Assert.Equal(1UL, joins[captured.JoinWordsPerRow]);

        int recaptures = 0;
        var prior = ContactAllocationDiagnostics.Exchange((phase, entering) =>
        {
            if (entering && phase == ContactAllocationPhase.RepresentedSupportCapture) recaptures++;
        });
        try
        {
            SupportSample warm = default;
            long allocated = AllocationMeasurement.Measure(nameof(WarmJoltMeshFootprintAcrossACoplanarSeamMatchesTheReference), () =>
                warm = Find());
            SupportFootprintEquivalence.AssertSame(expected, warm);
            Assert.Equal(0, allocated);
            Assert.Equal(0, recaptures);
        }
        finally { ContactAllocationDiagnostics.SetObserver(prior); }

        SupportSample Find() => FootSupport.Find(null, scene.Physics, lease, query);
    }

    [Theory]
    [InlineData("flat box")]
    [InlineData("flat hull")]
    [InlineData("stairs box")]
    public void WarmFindWithWorldFormAllocatesNothing(string name)
    {
        using var scene = new WorldFormScene(CostRows().Single(row => row.Name == name));
        using IPhysicsQueryLease lease = scene.AcquireLease();
        SupportSample cold = default;
        Assert.True(CountRepresentedCaptures(() => cold = scene.Find(lease)) > 0);
        Assert.Equal(0, CountRepresentedCaptures(() => SupportFootprintEquivalence.AssertSame(cold, scene.Find(lease))));
        SupportSample warm = default;
        long bytes = 0;
        int captures = CountRepresentedCaptures(() =>
            bytes = AllocationMeasurement.Measure($"{nameof(WarmFindWithWorldFormAllocatesNothing)} {name}", () =>
                warm = scene.Find(lease)));
        Assert.Equal(0, bytes);
        Assert.Equal(0, captures);
        SupportFootprintEquivalence.AssertSame(cold, warm);
    }
}
