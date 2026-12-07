using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Tests.Locomotion.Contacts;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    public static IEnumerable<object[]> YawCrateRows() => PhysicsBackendWorlds.WithBackends(
        new object[][] { new object[] { FootprintPartition.Boxes }, new object[] { FootprintPartition.Hulls },
            new object[] { FootprintPartition.Mesh } });

    [Theory, MemberData(nameof(YawCrateRows)), Trait("Category", "PhysicsParity")]
    public void YawRotatedCrateEdgeKeepsVerticalWallsInCompleteQuery(FootprintPartition partition, bool candidate)
    {
        using var diagnostics = new SourceDiagnosticScope();
        using var scene = new SupportFootprintScene(candidate);
        Vector3 axis = InstallYawCrate(scene, partition);
        var request = Request(x: axis.X, z: axis.Z);
        using var lease = scene.AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
        CheckQueryOracle(scene, request, result, members, joins);
        Assert.Equal(SupportProposalStatus.Contact, result.FootVerdict.Status);
        Assert.Contains(members.Take(result.Members), m => !m.HasDiscMaximum);
        Assert.Contains(members.Take(result.Members), m => m.HasDiscMaximum && m.DiscHeightLower <= 0.25 && m.DiscHeightUpper >= 0.25);
        Assert.Equal(!candidate, scene.Physics is BepuPhysicsWorld);
        if (candidate) return;
        var walls = CapturedPolygons(scene, request).Where(p =>
        {
            OracleFace face = scene.Faces.Single(f => f.Static == p.Static && f.ElementId == p.ElementId);
            return SupportFootprintExactOracle.Normal(SupportFootprintExactOracle.Vertices(face)).Y == InstalledPoseOracle.R.Zero;
        }).ToArray();
        Assert.NotEmpty(walls);
        foreach (SupportPolygon wall in walls)
        {
            SupportQueryDiagnostics.Reset();
            Assert.Equal(GeometrySign.Negative, SupportFootprintProposalGeometry.Lowest(wall, request.FootProposal, out _));
            Assert.Equal(GeometrySign.Zero, wall.SourcePredicates.NormalComponent(wall, 1));
            Assert.Equal(GeometrySign.Zero, wall.Orientation);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProposalInteriorKeepsEveryDecidedFastEdge(bool boundary)
    {
        using var diagnostics = new SourceDiagnosticScope();
        using var scene = new SupportFootprintScene(candidate: false);
        scene.Install(new TriangleMeshShape([new(-2, 0, -2), new(2, 0, -2), new(2, 0, 2)], [0, 1, 2]),
            new(new(0, 0.125f, 0), Quaternion.CreateFromAxisAngle(boundary ? Vector3.UnitY : Vector3.UnitZ, 0.65f)));
        var request = Request();
        var polygon = Assert.Single(CapturedMesh(scene, request));
        var axis = FeaturePoint.Exact(Vector3.Zero);
        var radius = FeatureNumber.Exact(request.Radius);
        FeatureNumber length = FeatureNumber.Enclosed(FeaturePoint.Dot(polygon.Normal, polygon.Normal).Bounds.Sqrt());
        FeatureNumber scale = radius.Divide(length);
        FeatureNumber x = axis.X.Subtract(polygon.Normal.X.Multiply(scale, exactZeroProducts: true));
        FeatureNumber z = axis.Z.Subtract(polygon.Normal.Z.Multiply(scale, exactZeroProducts: true));
        FeaturePoint first = polygon.Vertices[0];
        FeatureNumber y = first.Y.Add(polygon.Normal.X.Multiply(first.X.Subtract(x), exactZeroProducts: true)
            .Add(polygon.Normal.Z.Multiply(first.Z.Subtract(z), exactZeroProducts: true)).Divide(polygon.Normal.Y));
        var point = new FeaturePoint(x, y, z);
        for (int i = 0; i < polygon.Edges.Length; i++)
            Assert.Equal(boundary && i == 0 ? GeometrySign.Zero : GeometrySign.Positive, polygon.EdgeSide(point, i));
        Assert.Equal(boundary ? GeometrySign.Zero : GeometrySign.Positive,
            polygon.SourcePredicates.ProposalInterior(polygon, point, axis, radius));
        Assert.Equal(0, SupportQueryDiagnostics.Snapshot().ExactFallbacks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WarmRepresentedSourceInteriorKeepsScratchBounded(bool general)
    {
        using var diagnostics = new SourceDiagnosticScope();
        using var scene = new SupportFootprintScene(candidate: false);
        Vector3 Local(float x, float z) => new(x, 0.25f * x + 0.125f * z, z);
        Quaternion rotation = general ? Quaternion.CreateFromYawPitchRoll(0.3f, 0.2f, 0.65f) :
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.65f);
        scene.Install(new TriangleMeshShape([Local(-2, -2), Local(2, -2), Local(2, 2)], [0, 1, 2]),
            new(new(0, 0.125f, 0), rotation));
        var request = Request();
        var polygon = Assert.Single(CapturedMesh(scene, request));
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

    static void AssertSourceFallbacks() => Assert.True(SupportQueryDiagnostics.Snapshot().ExactFallbacks > 0);

    sealed class SourceDiagnosticScope : IDisposable
    {
        internal SourceDiagnosticScope() { SupportQueryDiagnostics.Enable(true); SupportQueryDiagnostics.Reset(); }
        public void Dispose() => SupportQueryDiagnostics.Enable(false);
    }
}
